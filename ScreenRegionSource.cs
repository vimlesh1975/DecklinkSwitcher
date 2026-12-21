using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Captures an arbitrary rectangular Region of Interest (ROI) from the Windows virtual desktop
    /// (supporting multi-monitor setups) and outputs 1920x1080 UYVY + 480x270 BGRA preview frames.
    /// </summary>
    public sealed class ScreenRegionSource : IDisposable
    {
        public event Action<byte[]>? OnUyvy1080Frame;
        public event Action<byte[]>? OnPreviewBufferUpdated;
        public event Action<string, bool>? OnStatusChanged;

        public bool IsStreaming => _running;

        private volatile bool _running;
        private CancellationTokenSource? _cts;
        private Task? _captureTask;

        private int _x;
        private int _y;
        private int _w = 960;
        private int _h = 540;
        private volatile bool _captureCursor;
        private volatile bool _keepAspect = true;

        private readonly byte[] _uyvy1080 = new byte[1920 * 1080 * 2];
        private readonly byte[] _preview480 = new byte[480 * 270 * 4];

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x; public int y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct CURSORINFO
        {
            public int cbSize;
            public int flags;
            public IntPtr hCursor;
            public POINT ptScreenPos;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorInfo(ref CURSORINFO pci);

        [DllImport("user32.dll")]
        private static extern bool DrawIcon(IntPtr hDC, int x, int y, IntPtr hIcon);

        private const int CURSOR_SHOWING = 0x00000001;

        public void SetRegion(int x, int y, int width, int height)
        {
            _x = x;
            _y = y;
            _w = Math.Max(16, width);
            _h = Math.Max(16, height);
            if (_running)
                OnStatusChanged?.Invoke($"LIVE {_w}×{_h} @ ({_x},{_y})", true);
        }

        public void SetCursorVisible(bool visible) => _captureCursor = visible;
        public void SetKeepAspect(bool keepAspect) => _keepAspect = keepAspect;

        public void Start(int x, int y, int width, int height, bool captureCursor = false, bool keepAspect = true)
        {
            Stop();
            _x = x;
            _y = y;
            _w = Math.Max(16, width);
            _h = Math.Max(16, height);
            _captureCursor = captureCursor;
            _keepAspect = keepAspect;

            _cts = new CancellationTokenSource();
            _running = true;
            OnStatusChanged?.Invoke($"LIVE {_w}×{_h} @ ({_x},{_y})", true);
            _captureTask = Task.Run(() => CaptureLoop(_cts.Token), _cts.Token);
        }

        public void Stop()
        {
            _running = false;
            try { _cts?.Cancel(); } catch { }
            try { _captureTask?.Wait(800); } catch { }
            try { _cts?.Dispose(); } catch { }
            _cts = null;
            _captureTask = null;
            OnStatusChanged?.Invoke($"Stopped ({_w}×{_h})", false);
        }

        private void CaptureLoop(CancellationToken ct)
        {
            Bitmap? rawBmp = null;
            Bitmap? scaledBmp = null;
            int rawW = 0, rawH = 0;

            try
            {
                scaledBmp = new Bitmap(1920, 1080, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                const int targetIntervalMs = 40; // 25 fps
                var sw = Stopwatch.StartNew();

                while (!ct.IsCancellationRequested && _running)
                {
                    long t0 = sw.ElapsedMilliseconds;
                    int cx = _x, cy = _y, cw = _w, ch = _h;

                    if (rawBmp == null || rawW != cw || rawH != ch)
                    {
                        rawBmp?.Dispose();
                        rawBmp = new Bitmap(cw, ch, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        rawW = cw;
                        rawH = ch;
                    }

                    using (var gRaw = Graphics.FromImage(rawBmp))
                    {
                        gRaw.CopyFromScreen(cx, cy, 0, 0, new System.Drawing.Size(cw, ch), CopyPixelOperation.SourceCopy);

                        if (_captureCursor)
                        {
                            try
                            {
                                var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
                                if (GetCursorInfo(ref ci) && (ci.flags & CURSOR_SHOWING) != 0)
                                {
                                    int curX = ci.ptScreenPos.x - cx;
                                    int curY = ci.ptScreenPos.y - cy;
                                    if (curX >= -32 && curX <= cw + 32 && curY >= -32 && curY <= ch + 32)
                                    {
                                        IntPtr hdc = gRaw.GetHdc();
                                        try { DrawIcon(hdc, curX, curY, ci.hCursor); }
                                        finally { gRaw.ReleaseHdc(hdc); }
                                    }
                                }
                            }
                            catch { }
                        }
                    }

                    using (var gDst = Graphics.FromImage(scaledBmp))
                    {
                        gDst.CompositingMode = CompositingMode.SourceCopy;
                        gDst.InterpolationMode = InterpolationMode.Bilinear;
                        gDst.PixelOffsetMode = PixelOffsetMode.Half;

                        if (_keepAspect)
                        {
                            gDst.Clear(System.Drawing.Color.Black);
                            double srcAspect = (double)cw / ch;
                            double dstAspect = 1920.0 / 1080.0;
                            int dw, dh, dx, dy;
                            if (srcAspect > dstAspect)
                            {
                                dw = 1920;
                                dh = (int)Math.Round(1920.0 / srcAspect);
                                dx = 0;
                                dy = (1080 - dh) / 2;
                            }
                            else
                            {
                                dh = 1080;
                                dw = (int)Math.Round(1080.0 * srcAspect);
                                dx = (1920 - dw) / 2;
                                dy = 0;
                            }
                            gDst.DrawImage(rawBmp, new System.Drawing.Rectangle(dx, dy, dw, dh), new System.Drawing.Rectangle(0, 0, cw, ch), GraphicsUnit.Pixel);
                        }
                        else
                        {
                            gDst.DrawImage(rawBmp, new System.Drawing.Rectangle(0, 0, 1920, 1080), new System.Drawing.Rectangle(0, 0, cw, ch), GraphicsUnit.Pixel);
                        }
                    }

                    var bd = scaledBmp.LockBits(new System.Drawing.Rectangle(0, 0, 1920, 1080), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    try
                    {
                        ConvertBgra1080ToUyvyAndPreview480(bd.Scan0, bd.Stride, _uyvy1080, _preview480);
                    }
                    finally
                    {
                        scaledBmp.UnlockBits(bd);
                    }

                    OnUyvy1080Frame?.Invoke(_uyvy1080);
                    OnPreviewBufferUpdated?.Invoke(_preview480);

                    int elapsed = (int)(sw.ElapsedMilliseconds - t0);
                    int sleep = targetIntervalMs - elapsed;
                    if (sleep > 1) Thread.Sleep(sleep);
                }
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                    OnStatusChanged?.Invoke($"Error: {ex.Message}", false);
            }
            finally
            {
                rawBmp?.Dispose();
                scaledBmp?.Dispose();
                _running = false;
            }
        }

        private static unsafe void ConvertBgra1080ToUyvyAndPreview480(IntPtr srcPtr, int srcStride, byte[] dstUyvy, byte[] dstPrev480)
        {
            byte* srcBase = (byte*)srcPtr;
            fixed (byte* dstU = dstUyvy, dstP = dstPrev480)
            {
                for (int y = 0; y < 1080; y++)
                {
                    byte* sRow = srcBase + y * srcStride;
                    byte* dRow = dstU + y * 1920 * 2;
                    for (int x = 0; x < 1920; x += 2)
                    {
                        int i0 = x * 4;
                        int b0 = sRow[i0], g0 = sRow[i0 + 1], r0 = sRow[i0 + 2];
                        int b1 = sRow[i0 + 4], g1 = sRow[i0 + 5], r1 = sRow[i0 + 6];

                        int y0 = ((66 * r0 + 129 * g0 + 25 * b0 + 128) >> 8) + 16;
                        int y1 = ((66 * r1 + 129 * g1 + 25 * b1 + 128) >> 8) + 16;
                        int rm = (r0 + r1) >> 1, gm = (g0 + g1) >> 1, bm = (b0 + b1) >> 1;
                        int u = ((-38 * rm - 74 * gm + 112 * bm + 128) >> 8) + 128;
                        int v = ((112 * rm - 94 * gm - 18 * bm + 128) >> 8) + 128;

                        int di = x * 2;
                        dRow[di] = (byte)(u < 16 ? 16 : (u > 240 ? 240 : u));
                        dRow[di + 1] = (byte)(y0 < 16 ? 16 : (y0 > 235 ? 235 : y0));
                        dRow[di + 2] = (byte)(v < 16 ? 16 : (v > 240 ? 240 : v));
                        dRow[di + 3] = (byte)(y1 < 16 ? 16 : (y1 > 235 ? 235 : y1));
                    }

                    if ((y & 3) == 0)
                    {
                        int py = y >> 2;
                        byte* pRow = dstP + py * 480 * 4;
                        for (int px = 0; px < 480; px++)
                        {
                            int si = (px << 2) * 4;
                            int pi = px * 4;
                            pRow[pi] = sRow[si];
                            pRow[pi + 1] = sRow[si + 1];
                            pRow[pi + 2] = sRow[si + 2];
                            pRow[pi + 3] = 255;
                        }
                    }
                }
            }
        }

        public void Dispose() => Stop();
    }

    /// <summary>
    /// Fullscreen translucent rubber-band selector spanning the virtual desktop (all monitors)
    /// so the operator can drag a rectangle to pick a Screen Region ROI in physical pixels.
    /// </summary>
    public sealed class ScreenRegionPickerWindow : Window
    {
        public System.Drawing.Rectangle? SelectedRegion { get; private set; }

        private readonly Canvas _canvas;
        private readonly System.Windows.Shapes.Rectangle _selRect;
        private readonly TextBlock _hud;
        private System.Windows.Point _startDip;
        private bool _dragging;

        public ScreenRegionPickerWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(90, 10, 15, 25));
            Topmost = true;
            ShowInTaskbar = false;
            Cursor = System.Windows.Input.Cursors.Cross;

            Left = SystemParameters.VirtualScreenLeft;
            Top = SystemParameters.VirtualScreenTop;
            Width = SystemParameters.VirtualScreenWidth;
            Height = SystemParameters.VirtualScreenHeight;

            _canvas = new Canvas { Background = System.Windows.Media.Brushes.Transparent };
            _selRect = new System.Windows.Shapes.Rectangle
            {
                Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)),
                StrokeThickness = 2.5,
                Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(40, 56, 189, 248)),
                Visibility = Visibility.Collapsed
            };
            _canvas.Children.Add(_selRect);

            var hint = new Border
            {
                Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(220, 15, 23, 42)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14, 8, 14, 8),
                Child = new TextBlock
                {
                    Text = "Click and drag to select Screen Region (ROI)  •  Press ESC to cancel",
                    Foreground = System.Windows.Media.Brushes.White,
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold
                }
            };
            Canvas.SetLeft(hint, Math.Max(20, (SystemParameters.PrimaryScreenWidth - 460) / 2 - Left));
            Canvas.SetTop(hint, 28 - Top);
            _canvas.Children.Add(hint);

            _hud = new TextBlock
            {
                Foreground = System.Windows.Media.Brushes.White,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(215, 15, 23, 42)),
                Padding = new Thickness(6, 3, 6, 3),
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Visibility = Visibility.Collapsed
            };
            _canvas.Children.Add(_hud);

            Content = _canvas;

            MouseLeftButtonDown += OnMouseDown;
            MouseMove += OnMouseMove;
            MouseLeftButtonUp += OnMouseUp;
            KeyDown += (_, e) => { if (e.Key == Key.Escape) { SelectedRegion = null; DialogResult = false; Close(); } };
        }

        private void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            _dragging = true;
            _startDip = e.GetPosition(_canvas);
            _selRect.Visibility = Visibility.Visible;
            _hud.Visibility = Visibility.Visible;
            CaptureMouse();
            UpdateSelection(_startDip);
        }

        private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (!_dragging) return;
            UpdateSelection(e.GetPosition(_canvas));
        }

        private void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            ReleaseMouseCapture();

            var endDip = e.GetPosition(_canvas);
            var rect = ComputePhysicalRect(_startDip, endDip);
            if (rect.Width >= 16 && rect.Height >= 16)
            {
                SelectedRegion = rect;
                DialogResult = true;
            }
            else
            {
                SelectedRegion = null;
                DialogResult = false;
            }
            Close();
        }

        private void UpdateSelection(System.Windows.Point curDip)
        {
            double x = Math.Min(_startDip.X, curDip.X);
            double y = Math.Min(_startDip.Y, curDip.Y);
            double w = Math.Abs(curDip.X - _startDip.X);
            double h = Math.Abs(curDip.Y - _startDip.Y);
            Canvas.SetLeft(_selRect, x);
            Canvas.SetTop(_selRect, y);
            _selRect.Width = w;
            _selRect.Height = h;

            var phys = ComputePhysicalRect(_startDip, curDip);
            _hud.Text = $"{phys.Width} × {phys.Height}  ({phys.X}, {phys.Y})";
            Canvas.SetLeft(_hud, x);
            Canvas.SetTop(_hud, Math.Max(4, y - 26));
        }

        private System.Drawing.Rectangle ComputePhysicalRect(System.Windows.Point a, System.Windows.Point b)
        {
            var p1 = PointToScreen(new System.Windows.Point(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)));
            var p2 = PointToScreen(new System.Windows.Point(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)));
            int x = (int)Math.Round(p1.X);
            int y = (int)Math.Round(p1.Y);
            int w = Math.Max(0, (int)Math.Round(p2.X - p1.X));
            int h = Math.Max(0, (int)Math.Round(p2.Y - p1.Y));
            return new System.Drawing.Rectangle(x, y, w, h);
        }
    }
}

