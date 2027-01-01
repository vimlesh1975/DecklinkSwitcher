using System;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using IPCNamedPipes;
using Wtvision.DataShare;

namespace DecklinkSwitcher
{
    internal static class FrameServerChannels
    {
        public static readonly string[] Defaults =
        {
            "FrameServer R3 output (1)",
            "FrameServer R3 output (2)",
            "FrameServer R3 output (3)",
            "FrameServer R3 output (4)"
        };
    }

    /// <summary>
    /// Receives a wTVision R3 FrameServer shared-memory BGRA+Alpha channel as a zero-latency CG overlay.
    /// </summary>
    public sealed class FrameServerOverlaySource : IDisposable, IIPCEventsCallback
    {
        private const int TargetW = 1920;
        private const int TargetH = 1080;

        private CancellationTokenSource? _cts;
        private Task? _task;
        private IPCServer? _ipcServer;
        private readonly byte[] _previewBgra = new byte[480 * 270 * 4];
        private long _lastPreviewTicks = 0;

        public Action<byte[]>? OnPreviewBufferUpdated;
        public Action<string, bool, bool>? OnStatusChanged;
        public Action<string>? OnLog;
        internal Action<PreparedHtmlOverlayFrame?>? OnOverlayFrameUpdated;

        public bool IsRunning { get; private set; }
        public string CurrentChannel { get; private set; } = "";

        public void Start(string channel)
        {
            Stop();
            if (string.IsNullOrWhiteSpace(channel))
            {
                OnStatusChanged?.Invoke("No channel selected", false, true);
                return;
            }

            CurrentChannel = channel.Trim();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            IsRunning = true;
            OnStatusChanged?.Invoke($"Waiting for '{CurrentChannel}'...", false, false);

            try
            {
                _ipcServer = new IPCServer(CurrentChannel, this, 4, null);
                _ipcServer.Start();
            }
            catch (Exception ex)
            {
                OnLog?.Invoke($"[R3 CG] IPC server note: {ex.Message} (using shared memory)");
            }

            _task = Task.Factory.StartNew(() => ReceiveLoop(CurrentChannel, token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        public void Stop()
        {
            var cts = _cts;
            var task = _task;
            _cts = null;
            _task = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
                try { task?.Wait(1500); } catch { }
                cts.Dispose();
            }
            try { _ipcServer?.Stop(); } catch { }
            _ipcServer = null;

            bool wasRunning = IsRunning;
            IsRunning = false;
            OnOverlayFrameUpdated?.Invoke(null);
            if (wasRunning) OnStatusChanged?.Invoke("OFFLINE", false, false);
        }

        private void ReceiveLoop(string channel, CancellationToken token)
        {
            FrameReaderMemInstance? reader = null;
            FrameFeedMemInvoker? feedInvoker = null;
            try
            {
                reader = new FrameReaderMemInstance(channel);
                while (!token.IsCancellationRequested && !reader.InitFrameDefsMemAccess())
                {
                    Thread.Sleep(200);
                }
                if (token.IsCancellationRequested) return;

                reader.GetImageFrameDefs(out short w, out short h, out short bpp, out short fpsRaw);
                if (w <= 0 || h <= 0)
                {
                    OnStatusChanged?.Invoke($"Invalid defs: {w}x{h}", false, true);
                    return;
                }

                reader.SetupImageFrame(w, h, bpp, true);
                feedInvoker = new FrameFeedMemInvoker();
                feedInvoker.SetupFeed(channel, false);

                OnStatusChanged?.Invoke($"LIVE ({w}x{h})", true, false);
                int byteCount = w * h * Math.Max(4, bpp / 8);
                byte[] managed = new byte[byteCount];
                long lastFrameTick = Environment.TickCount64;
                bool live = true;

                while (!token.IsCancellationRequested)
                {
                    feedInvoker.InvokeFeed();
                    IntPtr ptr = reader.GetNextRawImageFrame();
                    if (ptr != IntPtr.Zero)
                    {
                        try
                        {
                            Marshal.Copy(ptr, managed, 0, byteCount);
                            ProcessBgraFrame(managed, w, h);
                            lastFrameTick = Environment.TickCount64;
                            if (!live)
                            {
                                live = true;
                                OnStatusChanged?.Invoke($"LIVE ({w}x{h})", true, false);
                            }
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(ptr);
                        }
                    }
                    else if (live && Environment.TickCount64 - lastFrameTick > 3000)
                    {
                        live = false;
                        OnStatusChanged?.Invoke("No signal", false, false);
                    }
                    Thread.Sleep(4);
                }
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    OnLog?.Invoke("[R3 CG] Receive error: " + ex.Message);
                    OnStatusChanged?.Invoke("Error", false, true);
                }
            }
            finally
            {
                try { feedInvoker?.Dispose(); } catch { }
                try { reader?.Dispose(); } catch { }
                IsRunning = false;
                OnOverlayFrameUpdated?.Invoke(null);
            }
        }

        private unsafe void ProcessBgraFrame(byte[] bgra, int sw, int sh)
        {
            fixed (byte* src = bgra)
            {
                // 1. Update 480x270 preview (~25fps)
                long now = Environment.TickCount64;
                if (now - _lastPreviewTicks >= 40)
                {
                    _lastPreviewTicks = now;
                    fixed (byte* dstPrev = _previewBgra)
                    {
                        for (int py = 0; py < 270; py++)
                        {
                            int sy = py * sh / 270;
                            byte* sRow = src + (long)sy * sw * 4;
                            byte* dRow = dstPrev + py * 480 * 4;
                            for (int px = 0; px < 480; px++)
                            {
                                int sx = px * sw / 480;
                                int si = sx * 4;
                                int di = px * 4;
                                dRow[di] = sRow[si];
                                dRow[di + 1] = sRow[si + 1];
                                dRow[di + 2] = sRow[si + 2];
                                dRow[di + 3] = sRow[si + 3];
                            }
                        }
                    }
                    OnPreviewBufferUpdated?.Invoke(_previewBgra);
                }

                // 2. Find tight non-transparent bounding box in source coordinates
                int minX = sw, minY = sh, maxX = -1, maxY = -1;
                for (int y = 0; y < sh; y++)
                {
                    byte* row = src + (long)y * sw * 4;
                    for (int x = 0; x < sw; x++)
                    {
                        if (row[x * 4 + 3] > 0)
                        {
                            if (x < minX) minX = x;
                            if (x > maxX) maxX = x;
                            if (y < minY) minY = y;
                            if (y > maxY) maxY = y;
                        }
                    }
                }

                if (maxX < minX || maxY < minY)
                {
                    OnOverlayFrameUpdated?.Invoke(null);
                    return;
                }

                int dstStartX = (minX * TargetW / sw) & ~1;
                int dstEndX = Math.Min(TargetW, ((maxX + 1) * TargetW + sw - 1) / sw);
                dstEndX = (dstEndX + 1) & ~1;
                if (dstEndX > TargetW) dstEndX = TargetW;
                int dstStartY = Math.Clamp(minY * TargetH / sh, 0, TargetH - 1);
                int dstEndY = Math.Clamp(((maxY + 1) * TargetH + sh - 1) / sh, dstStartY + 1, TargetH);

                int rw = dstEndX - dstStartX;
                int rh = dstEndY - dstStartY;
                if (rw <= 0 || rh <= 0)
                {
                    OnOverlayFrameUpdated?.Invoke(null);
                    return;
                }

                int count = rw * rh;
                byte[] yArr = new byte[count];
                byte[] uArr = new byte[count];
                byte[] vArr = new byte[count];
                byte[] aArr = new byte[count];

                fixed (byte* pY = yArr, pU = uArr, pV = vArr, pA = aArr)
                {
                    for (int dy = 0; dy < rh; dy++)
                    {
                        int sy = Math.Clamp((dstStartY + dy) * sh / TargetH, 0, sh - 1);
                        byte* sRow = src + (long)sy * sw * 4;
                        int rowOff = dy * rw;
                        for (int dx = 0; dx < rw; dx++)
                        {
                            int sx = Math.Clamp((dstStartX + dx) * sw / TargetW, 0, sw - 1);
                            int si = sx * 4;
                            byte b = sRow[si];
                            byte g = sRow[si + 1];
                            byte r = sRow[si + 2];
                            byte a = sRow[si + 3];

                            int idx = rowOff + dx;
                            pA[idx] = a;
                            if (a > 0)
                            {
                                pY[idx] = (byte)(((66 * r + 129 * g + 25 * b + 128) >> 8) + 16);
                                pU[idx] = (byte)(((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128);
                                pV[idx] = (byte)(((112 * r - 94 * g - 18 * b + 128) >> 8) + 128);
                            }
                            else
                            {
                                pY[idx] = 16;
                                pU[idx] = 128;
                                pV[idx] = 128;
                            }
                        }
                    }
                }

                OnOverlayFrameUpdated?.Invoke(new PreparedHtmlOverlayFrame
                {
                    StartX = dstStartX,
                    StartY = dstStartY,
                    Width = rw,
                    Height = rh,
                    Y = yArr,
                    U = uArr,
                    V = vArr,
                    A = aArr
                });
            }
        }

        public void OnAsyncConnect(IPCPipeInfo pipeInfo, out object? state)
        {
            state = null;
            try
            {
                byte[] msg = MessageProcessment.ConstructMessage("IDYourself", "DecklinkSwitcher");
                pipeInfo.PipeStream.Write(msg, 0, msg.Length);
                pipeInfo.PipeStream.Flush();
            }
            catch { }
        }
        public void OnAsyncDisconnect(IPCPipeInfo pipeInfo, object? state) { }
        public void OnAsyncClientUpdate(string name, PipeStream pipeStream, IPCData ipcData, object? state, bool isGUI) { }
        public void OnAsyncMessage(IPCPipeInfo pipeInfo, byte[] data, int bytes, object? state) { }

        public void Dispose() => Stop();
    }

    /// <summary>
    /// Receives a wTVision R3 FrameServer shared-memory channel as a full 1920x1080 switcher input source.
    /// </summary>
    public sealed class FrameServerInputSource : IDisposable, IIPCEventsCallback
    {
        private const int TargetW = 1920;
        private const int TargetH = 1080;

        private CancellationTokenSource? _cts;
        private Task? _task;
        private IPCServer? _ipcServer;

        private readonly byte[][] _uyvyBuffers = { new byte[TargetW * TargetH * 2], new byte[TargetW * TargetH * 2] };
        private int _uyvyIdx = 0;
        public volatile byte[]? LatestUyvyFrame;
        private readonly byte[] _previewBgra = new byte[480 * 270 * 4];
        private long _lastPreviewTicks = 0;
        private long _lastFrameTicks = 0;

        public bool IsRunning { get; private set; }
        public bool IsConnected => IsRunning && LatestUyvyFrame != null && (Environment.TickCount64 - Interlocked.Read(ref _lastFrameTicks) < 3000);
        public string ChannelName { get; private set; } = "";

        public Action<byte[]>? OnPreviewBufferUpdated;
        public Action<byte[]>? OnUyvy1080Updated;
        public Action<string, bool>? OnStatusChanged;
        public Action<string>? OnLog;

        public void Start(string channel)
        {
            Stop();
            ChannelName = string.IsNullOrWhiteSpace(channel) ? FrameServerChannels.Defaults[1] : channel.Trim();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            IsRunning = true;
            OnStatusChanged?.Invoke($"Waiting ({ChannelName})", false);

            try
            {
                _ipcServer = new IPCServer(ChannelName, this, 4, null);
                _ipcServer.Start();
            }
            catch { }

            _task = Task.Factory.StartNew(() => ReceiveLoop(ChannelName, token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        public void Stop()
        {
            var cts = _cts;
            var task = _task;
            _cts = null;
            _task = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
                try { task?.Wait(1500); } catch { }
                cts.Dispose();
            }
            try { _ipcServer?.Stop(); } catch { }
            _ipcServer = null;
            IsRunning = false;
            LatestUyvyFrame = null;
            OnStatusChanged?.Invoke("Stopped", false);
        }

        private void ReceiveLoop(string channel, CancellationToken token)
        {
            FrameReaderMemInstance? reader = null;
            FrameFeedMemInvoker? feedInvoker = null;
            try
            {
                reader = new FrameReaderMemInstance(channel);
                while (!token.IsCancellationRequested && !reader.InitFrameDefsMemAccess())
                {
                    Thread.Sleep(200);
                }
                if (token.IsCancellationRequested) return;

                reader.GetImageFrameDefs(out short w, out short h, out short bpp, out short fpsRaw);
                if (w <= 0 || h <= 0)
                {
                    OnStatusChanged?.Invoke($"Invalid {w}x{h}", false);
                    return;
                }

                reader.SetupImageFrame(w, h, bpp, true);
                feedInvoker = new FrameFeedMemInvoker();
                feedInvoker.SetupFeed(channel, false);

                OnStatusChanged?.Invoke($"LIVE {w}x{h}", true);
                int byteCount = w * h * Math.Max(4, bpp / 8);
                byte[] managed = new byte[byteCount];
                bool live = true;

                while (!token.IsCancellationRequested)
                {
                    feedInvoker.InvokeFeed();
                    IntPtr ptr = reader.GetNextRawImageFrame();
                    if (ptr != IntPtr.Zero)
                    {
                        try
                        {
                            Marshal.Copy(ptr, managed, 0, byteCount);
                            ConvertToUyvyAndPreview(managed, w, h);
                            Interlocked.Exchange(ref _lastFrameTicks, Environment.TickCount64);
                            if (!live)
                            {
                                live = true;
                                OnStatusChanged?.Invoke($"LIVE {w}x{h}", true);
                            }
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(ptr);
                        }
                    }
                    else if (live && Environment.TickCount64 - Interlocked.Read(ref _lastFrameTicks) > 3000)
                    {
                        live = false;
                        OnStatusChanged?.Invoke("No signal", false);
                    }
                    Thread.Sleep(4);
                }
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    OnLog?.Invoke($"[FrameServer Source] {channel}: {ex.Message}");
                    OnStatusChanged?.Invoke("Error", false);
                }
            }
            finally
            {
                try { feedInvoker?.Dispose(); } catch { }
                try { reader?.Dispose(); } catch { }
                IsRunning = false;
                LatestUyvyFrame = null;
            }
        }

        private unsafe void ConvertToUyvyAndPreview(byte[] bgra, int sw, int sh)
        {
            byte[] dstUyvy = _uyvyBuffers[_uyvyIdx];
            _uyvyIdx = (_uyvyIdx + 1) & 1;

            fixed (byte* src = bgra, dst = dstUyvy)
            {
                for (int y = 0; y < TargetH; y++)
                {
                    int sy = y * sh / TargetH;
                    byte* sRow = src + (long)sy * sw * 4;
                    byte* dRow = dst + y * TargetW * 2;
                    for (int x = 0; x < TargetW; x += 2)
                    {
                        int sx0 = x * sw / TargetW;
                        int sx1 = (x + 1) * sw / TargetW;
                        int i0 = sx0 * 4;
                        int i1 = sx1 * 4;

                        // Premultiply over black so transparent areas become clean black on switcher tile
                        int a0 = sRow[i0 + 3];
                        int b0 = (sRow[i0] * a0) >> 8;
                        int g0 = (sRow[i0 + 1] * a0) >> 8;
                        int r0 = (sRow[i0 + 2] * a0) >> 8;

                        int a1 = sRow[i1 + 3];
                        int b1 = (sRow[i1] * a1) >> 8;
                        int g1 = (sRow[i1 + 1] * a1) >> 8;
                        int r1 = (sRow[i1 + 2] * a1) >> 8;

                        byte y0 = (byte)(((66 * r0 + 129 * g0 + 25 * b0 + 128) >> 8) + 16);
                        byte y1 = (byte)(((66 * r1 + 129 * g1 + 25 * b1 + 128) >> 8) + 16);
                        int rAvg = (r0 + r1) >> 1;
                        int gAvg = (g0 + g1) >> 1;
                        int bAvg = (b0 + b1) >> 1;
                        byte u = (byte)(((-38 * rAvg - 74 * gAvg + 112 * bAvg + 128) >> 8) + 128);
                        byte v = (byte)(((112 * rAvg - 94 * gAvg - 18 * bAvg + 128) >> 8) + 128);

                        int di = x * 2;
                        dRow[di] = u;
                        dRow[di + 1] = y0;
                        dRow[di + 2] = v;
                        dRow[di + 3] = y1;
                    }
                }

                long now = Environment.TickCount64;
                if (now - _lastPreviewTicks >= 40)
                {
                    _lastPreviewTicks = now;
                    fixed (byte* dstPrev = _previewBgra)
                    {
                        for (int py = 0; py < 270; py++)
                        {
                            int sy = py * sh / 270;
                            byte* sRow = src + (long)sy * sw * 4;
                            byte* dRow = dstPrev + py * 480 * 4;
                            for (int px = 0; px < 480; px++)
                            {
                                int sx = px * sw / 480;
                                int si = sx * 4;
                                int di = px * 4;
                                int a = sRow[si + 3];
                                dRow[di] = (byte)((sRow[si] * a) >> 8);
                                dRow[di + 1] = (byte)((sRow[si + 1] * a) >> 8);
                                dRow[di + 2] = (byte)((sRow[si + 2] * a) >> 8);
                                dRow[di + 3] = 255;
                            }
                        }
                    }
                    OnPreviewBufferUpdated?.Invoke(_previewBgra);
                }
            }

            LatestUyvyFrame = dstUyvy;
            OnUyvy1080Updated?.Invoke(dstUyvy);
        }

        public void OnAsyncConnect(IPCPipeInfo pipeInfo, out object? state)
        {
            state = null;
            try
            {
                byte[] msg = MessageProcessment.ConstructMessage("IDYourself", "DecklinkSwitcher");
                pipeInfo.PipeStream.Write(msg, 0, msg.Length);
                pipeInfo.PipeStream.Flush();
            }
            catch { }
        }
        public void OnAsyncDisconnect(IPCPipeInfo pipeInfo, object? state) { }
        public void OnAsyncClientUpdate(string name, PipeStream pipeStream, IPCData ipcData, object? state, bool isGUI) { }
        public void OnAsyncMessage(IPCPipeInfo pipeInfo, byte[] data, int bytes, object? state) { }

        public void Dispose() => Stop();
    }

    /// <summary>
    /// Publishes DecklinkSwitcher's 1920x1080 PGM (UYVY->BGRA) or Fill+Key (BGRA Alpha CG)
    /// to a wTVision R3 FrameServer shared-memory channel.
    /// </summary>
    public sealed class FrameServerSender : IDisposable, IIPCEventsCallback
    {
        private const int Width = 1920;
        private const int Height = 1080;
        private const int BgraBytes = Width * Height * 4;

        private readonly object _lock = new();
        private FrameCreatorMemInstance? _creator;
        private IPCClient? _ipcClient;
        private IntPtr _unmanagedBgra = IntPtr.Zero;
        private readonly byte[] _managedBgra = new byte[BgraBytes];
        private readonly byte[][] _uyvyRing = { new byte[Width * Height * 2], new byte[Width * Height * 2] };
        private readonly byte[][] _bgraRing = { new byte[BgraBytes], new byte[BgraBytes] };
        private int _ringIdx = 0;
        private volatile byte[]? _pendingUyvy;
        private volatile byte[]? _pendingBgra;
        private readonly AutoResetEvent _signal = new(false);
        private CancellationTokenSource? _cts;
        private Task? _worker;
        private volatile bool _isRunning;
        private long _framesSent;

        public bool IsRunning => _isRunning;
        public long FramesSent => Interlocked.Read(ref _framesSent);
        public volatile bool FillKeyAlphaMode = false;
        public string ChannelName { get; private set; } = FrameServerChannels.Defaults[1];
        public string LastError { get; private set; } = "";
        public Action<string>? OnLog;

        public bool Start(string channel, short fps = 25)
        {
            lock (_lock)
            {
                if (_isRunning) return true;
                try
                {
                    LastError = "";
                    ChannelName = string.IsNullOrWhiteSpace(channel) ? FrameServerChannels.Defaults[1] : channel.Trim();
                    _creator = new FrameCreatorMemInstance(ChannelName);
                    _creator.SetupImageFrame(Width, Height, 32, Math.Clamp(fps, (short)25, (short)60));
                    _creator.RegisterImageSignal();
                    _creator.RegisterImageFeedEvent();

                    try
                    {
                        _ipcClient = new IPCClient(".", ChannelName, this);
                        _ipcClient.Connect(100);
                    }
                    catch { }

                    _unmanagedBgra = Marshal.AllocHGlobal(BgraBytes);
                    Interlocked.Exchange(ref _framesSent, 0);
                    _pendingUyvy = null;
                    _pendingBgra = null;
                    _signal.Reset();
                    _cts = new CancellationTokenSource();
                    var token = _cts.Token;
                    _isRunning = true;
                    _worker = Task.Factory.StartNew(() => WorkerLoop(token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                    OnLog?.Invoke($"[FrameServer Output] Started on '{ChannelName}' (1920x1080 BGRA @ {fps}fps)");
                    return true;
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    OnLog?.Invoke($"[FrameServer Output] Start failed: {ex.Message}");
                    Stop();
                    return false;
                }
            }
        }

        public void PushUyvyFrame(byte[] uyvy1080)
        {
            if (!_isRunning || FillKeyAlphaMode || uyvy1080 == null || uyvy1080.Length < Width * Height * 2) return;
            int idx = Interlocked.Increment(ref _ringIdx) & 1;
            Buffer.BlockCopy(uyvy1080, 0, _uyvyRing[idx], 0, Width * Height * 2);
            _pendingUyvy = _uyvyRing[idx];
            _signal.Set();
        }

        public void PushBgraFrame(byte[] bgra1080)
        {
            if (!_isRunning || !FillKeyAlphaMode || bgra1080 == null || bgra1080.Length < BgraBytes) return;
            int idx = Interlocked.Increment(ref _ringIdx) & 1;
            Buffer.BlockCopy(bgra1080, 0, _bgraRing[idx], 0, BgraBytes);
            _pendingBgra = _bgraRing[idx];
            _signal.Set();
        }

        private unsafe void WorkerLoop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                if (!_signal.WaitOne(50)) continue;
                if (token.IsCancellationRequested) break;

                try
                {
                    var creator = _creator;
                    if (creator == null || _unmanagedBgra == IntPtr.Zero) continue;

                    if (FillKeyAlphaMode)
                    {
                        var bgra = Interlocked.Exchange(ref _pendingBgra, null);
                        if (bgra == null) continue;
                        Marshal.Copy(bgra, 0, _unmanagedBgra, BgraBytes);
                    }
                    else
                    {
                        var uyvy = Interlocked.Exchange(ref _pendingUyvy, null);
                        if (uyvy == null) continue;
                        ConvertUyvyToBgra(uyvy, _managedBgra);
                        Marshal.Copy(_managedBgra, 0, _unmanagedBgra, BgraBytes);
                    }

                    creator.GetVideoFeed(true);
                    creator.WriteOnImageBuffer(_unmanagedBgra, BgraBytes);
                    Interlocked.Increment(ref _framesSent);
                }
                catch (Exception ex)
                {
                    if (!token.IsCancellationRequested)
                        OnLog?.Invoke($"[FrameServer Output] Frame error: {ex.Message}");
                }
            }
        }

        private static unsafe void ConvertUyvyToBgra(byte[] uyvy, byte[] bgra)
        {
            fixed (byte* src = uyvy, dst = bgra)
            {
                int totalPairs = (Width * Height) / 2;
                byte* s = src;
                byte* d = dst;
                for (int i = 0; i < totalPairs; i++)
                {
                    int u = s[0] - 128;
                    int y0 = s[1] - 16;
                    int v = s[2] - 128;
                    int y1 = s[3] - 16;
                    s += 4;

                    int c0 = 298 * y0;
                    int c1 = 298 * y1;
                    int rUv = 409 * v + 128;
                    int gUv = -100 * u - 208 * v + 128;
                    int bUv = 516 * u + 128;

                    d[0] = (byte)Math.Clamp((c0 + bUv) >> 8, 0, 255);
                    d[1] = (byte)Math.Clamp((c0 + gUv) >> 8, 0, 255);
                    d[2] = (byte)Math.Clamp((c0 + rUv) >> 8, 0, 255);
                    d[3] = 255;

                    d[4] = (byte)Math.Clamp((c1 + bUv) >> 8, 0, 255);
                    d[5] = (byte)Math.Clamp((c1 + gUv) >> 8, 0, 255);
                    d[6] = (byte)Math.Clamp((c1 + rUv) >> 8, 0, 255);
                    d[7] = 255;
                    d += 8;
                }
            }
        }

        public void Stop()
        {
            lock (_lock)
            {
                _isRunning = false;
                var cts = _cts;
                var worker = _worker;
                _cts = null;
                _worker = null;
                if (cts != null)
                {
                    try { cts.Cancel(); } catch { }
                    _signal.Set();
                    try { worker?.Wait(1500); } catch { }
                    cts.Dispose();
                }
                if (_unmanagedBgra != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(_unmanagedBgra);
                    _unmanagedBgra = IntPtr.Zero;
                }
                try { _creator?.Dispose(); } catch { }
                _creator = null;
                _ipcClient = null;
            }
        }

        public void OnAsyncConnect(IPCPipeInfo pipeInfo, out object? state) => state = null;
        public void OnAsyncDisconnect(IPCPipeInfo pipeInfo, object? state) { }
        public void OnAsyncClientUpdate(string name, PipeStream pipeStream, IPCData ipcData, object? state, bool isGUI) { }
        public void OnAsyncMessage(IPCPipeInfo pipeInfo, byte[] data, int bytes, object? state)
        {
            string msgType = MessageProcessment.GetMessageType(data, bytes);
            if (msgType == "IDYourself")
            {
                try
                {
                    byte[] reply = MessageProcessment.ConstructMessage("IDReply", "DecklinkSwitcher-PGM");
                    pipeInfo.PipeStream.Write(reply, 0, reply.Length);
                    pipeInfo.PipeStream.Flush();
                }
                catch { }
            }
        }

        public void Dispose()
        {
            Stop();
            _signal.Dispose();
        }
    }
}
