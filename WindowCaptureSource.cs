using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace DecklinkSwitcher
{
    public sealed class WindowCaptureTarget
    {
        public IntPtr Hwnd { get; init; }
        public string Title { get; init; } = "";
        public string ProcessName { get; init; } = "";
        public string DisplayName => string.IsNullOrWhiteSpace(ProcessName) ? Title : $"{Title} [{ProcessName}]";
        public override string ToString() => DisplayName;
    }

    /// <summary>
    /// Single-window capture powered by Windows Graphics Capture (WGC) + Direct3D11.
    /// Captures a single application window's own compositor surface even when covered by
    /// other windows or OS notifications, and scales/letterboxes cleanly to 1920x1080 UYVY.
    /// </summary>
    public sealed class WindowCaptureSource : IDisposable
    {
        [ComImport]
        [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IGraphicsCaptureItemInterop
        {
            IntPtr CreateForWindow(IntPtr window, [In] ref Guid iid);
            IntPtr CreateForMonitor(IntPtr monitor, [In] ref Guid iid);
        }

        [ComImport]
        [Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDirect3DDxgiInterfaceAccess
        {
            IntPtr GetInterface([In] ref Guid iid);
        }

        [DllImport("d3d11.dll", EntryPoint = "CreateDirect3D11DeviceFromDXGIDevice", SetLastError = true, ExactSpelling = true)]
        private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int DWMWA_CLOAKED = 14;

        private static readonly Guid IID_IGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        private static readonly Guid IID_ID3D11Texture2D = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

        private readonly object _lock = new();
        private ID3D11Device? _d3dDevice;
        private ID3D11DeviceContext? _d3dContext;
        private IDirect3DDevice? _winrtDevice;
        private GraphicsCaptureItem? _item;
        private Direct3D11CaptureFramePool? _framePool;
        private GraphicsCaptureSession? _session;
        private ID3D11Texture2D? _stagingTex;
        private int _stagingW;
        private int _stagingH;
        private SizeInt32 _lastSize;

        private readonly byte[] _uyvy1080 = new byte[1920 * 1080 * 2];
        private readonly byte[] _preview480 = new byte[480 * 270 * 4];
        private long _lastPreviewTick;
        private long _lastFrameTick;

        public bool IsStreaming { get; private set; }
        public bool CaptureCursor { get; set; } = false;
        public IntPtr CurrentHwnd { get; private set; }
        public string CurrentTitle { get; private set; } = "";

        public event Action<byte[]>? OnUyvy1080Frame;
        public event Action<byte[]>? OnPreviewBufferUpdated;
        public event Action<string, bool>? OnStatusChanged;

        public static List<WindowCaptureTarget> ListCapturableWindows()
        {
            var results = new List<WindowCaptureTarget>();
            int selfPid = Process.GetCurrentProcess().Id;

            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd)) return true;

                int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
                if ((exStyle & WS_EX_TOOLWINDOW) != 0) return true;

                int len = GetWindowTextLength(hwnd);
                if (len <= 0) return true;

                if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                    return true;

                if (GetWindowRect(hwnd, out var rc))
                {
                    int w = rc.Right - rc.Left;
                    int h = rc.Bottom - rc.Top;
                    if (w < 64 || h < 64) return true;
                }

                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == selfPid) return true;

                var sb = new StringBuilder(len + 1);
                GetWindowText(hwnd, sb, sb.Capacity);
                string title = sb.ToString().Trim();
                if (string.IsNullOrWhiteSpace(title)) return true;

                string procName = "";
                try
                {
                    using var p = Process.GetProcessById((int)pid);
                    procName = p.ProcessName;
                }
                catch { }

                results.Add(new WindowCaptureTarget
                {
                    Hwnd = hwnd,
                    Title = title,
                    ProcessName = procName
                });
                return true;
            }, IntPtr.Zero);

            results.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            return results;
        }

        public bool Start(IntPtr hwnd, string displayTitle = "")
        {
            Stop();
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
            {
                OnStatusChanged?.Invoke("Window not found", false);
                return false;
            }

            if (!GraphicsCaptureSession.IsSupported())
            {
                OnStatusChanged?.Invoke("WGC not supported on this OS", false);
                return false;
            }

            lock (_lock)
            {
                try
                {
                    var hr = D3D11.D3D11CreateDevice(
                        null,
                        DriverType.Hardware,
                        DeviceCreationFlags.BgraSupport,
                        null!,
                        out _d3dDevice,
                        out _d3dContext);
                    if (hr.Failure || _d3dDevice == null || _d3dContext == null)
                    {
                        OnStatusChanged?.Invoke("D3D11 init failed", false);
                        CleanupLocked();
                        return false;
                    }

                    using var dxgiDevice = _d3dDevice.QueryInterface<IDXGIDevice>();
                    int d3dHr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out IntPtr winrtDevPtr);
                    if (d3dHr < 0 || winrtDevPtr == IntPtr.Zero)
                    {
                        OnStatusChanged?.Invoke("WinRT D3D bridge failed", false);
                        CleanupLocked();
                        return false;
                    }

                    try
                    {
                        _winrtDevice = MarshalInspectable<IDirect3DDevice>.FromAbi(winrtDevPtr);
                    }
                    finally
                    {
                        Marshal.Release(winrtDevPtr);
                    }

                    var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
                    Guid itemIid = IID_IGraphicsCaptureItem;
                    IntPtr itemPtr = interop.CreateForWindow(hwnd, ref itemIid);
                    if (itemPtr == IntPtr.Zero)
                    {
                        OnStatusChanged?.Invoke("Cannot capture this window", false);
                        CleanupLocked();
                        return false;
                    }

                    try
                    {
                        _item = GraphicsCaptureItem.FromAbi(itemPtr);
                    }
                    finally
                    {
                        Marshal.Release(itemPtr);
                    }

                    _lastSize = _item.Size;
                    if (_lastSize.Width <= 0 || _lastSize.Height <= 0)
                        _lastSize = new SizeInt32 { Width = 1280, Height = 720 };

                    _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                        _winrtDevice,
                        DirectXPixelFormat.B8G8R8A8UIntNormalized,
                        2,
                        _lastSize);

                    _framePool.FrameArrived += OnFrameArrived;
                    _item.Closed += OnItemClosed;

                    _session = _framePool.CreateCaptureSession(_item);
                    try { _session.IsCursorCaptureEnabled = CaptureCursor; } catch { }
                    try { _session.GetType().GetProperty("IsBorderRequired")?.SetValue(_session, false); } catch { }
                    _session.StartCapture();

                    CurrentHwnd = hwnd;
                    CurrentTitle = string.IsNullOrWhiteSpace(displayTitle) ? _item.DisplayName : displayTitle;
                    IsStreaming = true;
                    OnStatusChanged?.Invoke($"LIVE: {CurrentTitle}", true);
                    return true;
                }
                catch (Exception ex)
                {
                    CleanupLocked();
                    OnStatusChanged?.Invoke("WGC error: " + ex.Message, false);
                    return false;
                }
            }
        }

        public void SetCursorVisible(bool visible)
        {
            CaptureCursor = visible;
            lock (_lock)
            {
                try { if (_session != null) _session.IsCursorCaptureEnabled = visible; } catch { }
            }
        }

        private void OnItemClosed(GraphicsCaptureItem sender, object args)
        {
            Stop();
            OnStatusChanged?.Invoke("Window closed", false);
        }

        private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
        {
            // Pace to ~25-30 fps max to avoid unnecessary CPU work on 144Hz games/browsers
            long now = Stopwatch.GetTimestamp();
            double elapsedMs = (now - Interlocked.Read(ref _lastFrameTick)) * 1000.0 / Stopwatch.Frequency;

            using var frame = sender.TryGetNextFrame();
            if (frame == null) return;
            if (elapsedMs < 32.0) return;
            Interlocked.Exchange(ref _lastFrameTick, now);

            lock (_lock)
            {
                if (!IsStreaming || _d3dDevice == null || _d3dContext == null || _framePool == null || _winrtDevice == null)
                    return;

                var contentSize = frame.ContentSize;
                if (contentSize.Width <= 0 || contentSize.Height <= 0) return;

                if (contentSize.Width != _lastSize.Width || contentSize.Height != _lastSize.Height)
                {
                    _lastSize = contentSize;
                    try
                    {
                        _framePool.Recreate(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _lastSize);
                    }
                    catch { }
                    return;
                }

                try
                {
                    var access = frame.Surface.As<IDirect3DDxgiInterfaceAccess>();
                    Guid texIid = IID_ID3D11Texture2D;
                    IntPtr texPtr = access.GetInterface(ref texIid);
                    if (texPtr == IntPtr.Zero) return;

                    using var srcTex = new ID3D11Texture2D(texPtr);
                    var desc = srcTex.Description;
                    int srcW = Math.Min((int)desc.Width, contentSize.Width);
                    int srcH = Math.Min((int)desc.Height, contentSize.Height);
                    if (srcW <= 1 || srcH <= 1) return;

                    if (_stagingTex == null || _stagingW != (int)desc.Width || _stagingH != (int)desc.Height)
                    {
                        _stagingTex?.Dispose();
                        var stDesc = new Texture2DDescription
                        {
                            Width = desc.Width,
                            Height = desc.Height,
                            MipLevels = 1,
                            ArraySize = 1,
                            Format = desc.Format,
                            SampleDescription = new SampleDescription(1, 0),
                            Usage = ResourceUsage.Staging,
                            BindFlags = BindFlags.None,
                            CPUAccessFlags = CpuAccessFlags.Read,
                            MiscFlags = ResourceOptionFlags.None
                        };
                        _stagingTex = _d3dDevice.CreateTexture2D(stDesc);
                        _stagingW = (int)desc.Width;
                        _stagingH = (int)desc.Height;
                    }

                    _d3dContext.CopyResource(_stagingTex, srcTex);
                    var mapped = _d3dContext.Map(_stagingTex, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                    try
                    {
                        ConvertBgraToLetterboxedUyvy1080(mapped.DataPointer, (int)mapped.RowPitch, srcW, srcH, _uyvy1080);

                        bool doPreview = (now - _lastPreviewTick) * 1000.0 / Stopwatch.Frequency >= 100.0;
                        if (doPreview)
                        {
                            _lastPreviewTick = now;
                            ConvertBgraToLetterboxedPreview480(mapped.DataPointer, (int)mapped.RowPitch, srcW, srcH, _preview480);
                        }

                        OnUyvy1080Frame?.Invoke(_uyvy1080);
                        if (doPreview) OnPreviewBufferUpdated?.Invoke(_preview480);
                    }
                    finally
                    {
                        _d3dContext.Unmap(_stagingTex, 0);
                    }
                }
                catch { }
            }
        }

        private static unsafe void ConvertBgraToLetterboxedUyvy1080(IntPtr srcPtr, int srcStride, int srcW, int srcH, byte[] dstUyvy)
        {
            const int dstW = 1920;
            const int dstH = 1080;

            double scale = Math.Min((double)dstW / srcW, (double)dstH / srcH);
            int fitW = ((int)Math.Round(srcW * scale)) & ~1;
            int fitH = Math.Clamp((int)Math.Round(srcH * scale), 2, dstH);
            if (fitW < 2) fitW = 2;
            if (fitW > dstW) fitW = dstW;

            int offX = ((dstW - fitW) / 2) & ~1;
            int offY = (dstH - fitH) / 2;

            byte* srcBase = (byte*)srcPtr;
            fixed (byte* dstBase = dstUyvy)
            {
                // Fill black letterbox background (UYVY black = 128, 16, 128, 16 -> 0x10801080)
                uint* dstU32 = (uint*)dstBase;
                int totalPairs = (dstW * dstH) / 2;
                for (int i = 0; i < totalPairs; i++) dstU32[i] = 0x10801080u;

                for (int y = 0; y < fitH; y++)
                {
                    int sy = (int)((long)y * srcH / fitH);
                    if (sy >= srcH) sy = srcH - 1;
                    byte* sRow = srcBase + sy * srcStride;
                    byte* dRow = dstBase + ((offY + y) * dstW + offX) * 2;

                    for (int x = 0; x < fitW; x += 2)
                    {
                        int sx0 = (int)((long)x * srcW / fitW);
                        int sx1 = (int)((long)(x + 1) * srcW / fitW);
                        if (sx0 >= srcW) sx0 = srcW - 1;
                        if (sx1 >= srcW) sx1 = srcW - 1;

                        int p0 = sx0 * 4;
                        int b0 = sRow[p0], g0 = sRow[p0 + 1], r0 = sRow[p0 + 2];
                        int p1 = sx1 * 4;
                        int b1 = sRow[p1], g1 = sRow[p1 + 1], r1 = sRow[p1 + 2];

                        int y0 = ((66 * r0 + 129 * g0 + 25 * b0 + 128) >> 8) + 16;
                        int y1 = ((66 * r1 + 129 * g1 + 25 * b1 + 128) >> 8) + 16;
                        int rAvg = (r0 + r1) >> 1;
                        int gAvg = (g0 + g1) >> 1;
                        int bAvg = (b0 + b1) >> 1;
                        int u = ((-38 * rAvg - 74 * gAvg + 112 * bAvg + 128) >> 8) + 128;
                        int v = ((112 * rAvg - 94 * gAvg - 18 * bAvg + 128) >> 8) + 128;

                        int d = x * 2;
                        dRow[d] = (byte)(u < 16 ? 16 : (u > 240 ? 240 : u));
                        dRow[d + 1] = (byte)(y0 < 16 ? 16 : (y0 > 235 ? 235 : y0));
                        dRow[d + 2] = (byte)(v < 16 ? 16 : (v > 240 ? 240 : v));
                        dRow[d + 3] = (byte)(y1 < 16 ? 16 : (y1 > 235 ? 235 : y1));
                    }
                }
            }
        }

        private static unsafe void ConvertBgraToLetterboxedPreview480(IntPtr srcPtr, int srcStride, int srcW, int srcH, byte[] dstBgra)
        {
            const int dstW = 480;
            const int dstH = 270;

            double scale = Math.Min((double)dstW / srcW, (double)dstH / srcH);
            int fitW = Math.Clamp((int)Math.Round(srcW * scale), 2, dstW);
            int fitH = Math.Clamp((int)Math.Round(srcH * scale), 2, dstH);
            int offX = (dstW - fitW) / 2;
            int offY = (dstH - fitH) / 2;

            byte* srcBase = (byte*)srcPtr;
            fixed (byte* dstBase = dstBgra)
            {
                uint* dstU32 = (uint*)dstBase;
                int total = dstW * dstH;
                for (int i = 0; i < total; i++) dstU32[i] = 0xFF000000u;

                for (int y = 0; y < fitH; y++)
                {
                    int sy = (int)((long)y * srcH / fitH);
                    if (sy >= srcH) sy = srcH - 1;
                    byte* sRow = srcBase + sy * srcStride;
                    byte* dRow = dstBase + ((offY + y) * dstW + offX) * 4;

                    for (int x = 0; x < fitW; x++)
                    {
                        int sx = (int)((long)x * srcW / fitW);
                        if (sx >= srcW) sx = srcW - 1;
                        int sp = sx * 4;
                        int dp = x * 4;
                        dRow[dp] = sRow[sp];
                        dRow[dp + 1] = sRow[sp + 1];
                        dRow[dp + 2] = sRow[sp + 2];
                        dRow[dp + 3] = 255;
                    }
                }
            }
        }

        public void Stop()
        {
            bool wasStreaming;
            lock (_lock)
            {
                wasStreaming = IsStreaming;
                IsStreaming = false;
                CleanupLocked();
            }
            if (wasStreaming) OnStatusChanged?.Invoke("Offline", false);
        }

        private void CleanupLocked()
        {
            try { if (_framePool != null) _framePool.FrameArrived -= OnFrameArrived; } catch { }
            try { if (_item != null) _item.Closed -= OnItemClosed; } catch { }
            try { _session?.Dispose(); } catch { }
            _session = null;
            try { _framePool?.Dispose(); } catch { }
            _framePool = null;
            _item = null;
            try { _stagingTex?.Dispose(); } catch { }
            _stagingTex = null;
            _stagingW = 0;
            _stagingH = 0;
            try { _winrtDevice?.Dispose(); } catch { }
            _winrtDevice = null;
            try { _d3dContext?.Dispose(); } catch { }
            _d3dContext = null;
            try { _d3dDevice?.Dispose(); } catch { }
            _d3dDevice = null;
        }

        public void Dispose() => Stop();
    }
}

