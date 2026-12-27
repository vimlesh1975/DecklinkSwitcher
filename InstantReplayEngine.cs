using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Continuous rolling MPEG-TS ring buffer + frame-locked FFmpeg raw-UYVY Instant Replay player.
    /// Captures 1080p25 UYVY frames with a high-precision pacer into 1-second GOP-aligned .ts segments
    /// and plays back the last 10s/20s/30s at 1.0x, 0.5x, or 0.25x with smooth 25fps frame blending.
    /// </summary>
    public class InstantReplayEngine : IDisposable
    {
        private const int Width = 1920;
        private const int Height = 1080;
        private const int FrameBytes = Width * Height * 2;
        private const int Fps = 25;
        private const int RingWrapSegments = 35;

        private readonly string _ringDir;
        private readonly string _clipsDir;

        // Ring buffer FFmpeg state
        private Process? _ffmpegProcess;
        private NamedPipeServerStream? _videoPipe;
        private BlockingCollection<byte[]>? _videoQueue;
        private CancellationTokenSource? _bufferCts;
        private Task? _feedTask;
        private volatile byte[]? _latestSourceFrame;
        private volatile bool _pipeConnected;
        private ManualResetEventSlim? _pipeConnectedEvent;

        // Replay playback state
        private readonly object _playLock = new object();
        private Process? _decodeProcess;
        private CancellationTokenSource? _playCts;
        private Task? _playTask;
        private string? _activeClipPath;

        public volatile bool IsBuffering;
        public volatile bool IsPlaying;
        public volatile bool IsPaused;
        public volatile bool LoopReplay = false;
        public volatile bool AutoReturnToLive = true;
        public float CurrentRate { get; private set; } = 0.5f;
        public volatile bool MotionFlowInterpolation = true;

        public Action<string>? OnLog;
        public Action<byte[]>? OnVideoFrame;
        public Action? OnReplayEnded;
        private HardwareEncoderManager.EncoderLease? _encoderLease;
        private volatile bool _forceCpuFallback;
        private volatile bool _hwErrorSeen;
        private DateTime _sessionStartUtc = DateTime.MinValue;

        public InstantReplayEngine()
        {
            string root = Path.Combine(Path.GetTempPath(), "DecklinkSwitcher", "Replay");
            _ringDir = Path.Combine(root, "Ring");
            _clipsDir = Path.Combine(root, "Clips");
            Directory.CreateDirectory(_ringDir);
            Directory.CreateDirectory(_clipsDir);
        }

        public int BufferedSeconds
        {
            get
            {
                if (!IsBuffering || !Directory.Exists(_ringDir)) return 0;
                try
                {
                    int count = Directory.GetFiles(_ringDir, "seg_*.ts").Length;
                    return Math.Max(0, Math.Min(RingWrapSegments - 1, count - 1));
                }
                catch { return 0; }
            }
        }

        public void StartBuffer()
        {
            _forceCpuFallback = false;
            StartBufferInternal();
        }

        private void StartBufferInternal()
        {
            if (IsBuffering) return;

            try
            {
                Directory.CreateDirectory(_ringDir);
                foreach (var old in Directory.GetFiles(_ringDir, "seg_*.ts"))
                {
                    try { File.Delete(old); } catch { }
                }

                _latestSourceFrame = null;
                _pipeConnected = false;
                _pipeConnectedEvent?.Dispose();
                _pipeConnectedEvent = new ManualResetEventSlim(false);
                _bufferCts = new CancellationTokenSource();
                _videoQueue = new BlockingCollection<byte[]>(30);

                string pipeName = "decklink_replay_" + Guid.NewGuid().ToString("N");
                int pipeBuf = 4 * 1024 * 1024;
                _videoPipe = new NamedPipeServerStream(pipeName, PipeDirection.Out, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, pipeBuf, pipeBuf);

                string ffmpegPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
                string segPattern = Path.Combine(_ringDir, "seg_%02d.ts");

                _hwErrorSeen = false;
                _sessionStartUtc = DateTime.UtcNow;
                var lease = HardwareEncoderManager.AcquireForStream("Instant Replay", _forceCpuFallback);
                _encoderLease = lease;
                string args =
                    $"-hide_banner -loglevel warning -y " +
                    $"-f rawvideo -pix_fmt uyvy422 -s {Width}x{Height} -r {Fps} -i \"\\\\.\\pipe\\{pipeName}\" " +
                    HardwareEncoderManager.BuildReplayH264Args(Fps, encoderOverride: lease.Encoder) +
                    $"-f segment -segment_time 1 -segment_wrap {RingWrapSegments} -reset_timestamps 0 \"{segPattern}\"";

                _ffmpegProcess = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = ffmpegPath,
                        Arguments = args,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardError = true
                    },
                    EnableRaisingEvents = true
                };
                _ffmpegProcess.ErrorDataReceived += (_, e) =>
                {
                    if (string.IsNullOrWhiteSpace(e.Data)) return;
                    if (HardwareEncoderManager.IsHardwareEncoderErrorLine(e.Data))
                        _hwErrorSeen = true;
                    OnLog?.Invoke($"[ReplayBuffer] {e.Data}");
                };
                _ffmpegProcess.Exited += (_, __) =>
                {
                    int code = -1;
                    try { code = _ffmpegProcess?.ExitCode ?? -1; } catch { }
                    bool earlyHwFail = IsBuffering && code != 0 && lease.IsHardware && !_forceCpuFallback &&
                                       (_hwErrorSeen || (DateTime.UtcNow - _sessionStartUtc).TotalSeconds < 6.0);
                    if (earlyHwFail)
                        HardwareEncoderManager.NotifyHardwareEncoderFailure("Instant Replay", lease.Encoder, _hwErrorSeen ? "NVENC/HW encoder error" : $"early exit code {code}");
                    lease.Dispose();
                    if (earlyHwFail)
                    {
                        _forceCpuFallback = true;
                        StopBuffer();
                        Task.Run(() => StartBufferInternal());
                    }
                };

                _ffmpegProcess.Start();
                _ffmpegProcess.BeginErrorReadLine();
                IsBuffering = true;

                var ct = _bufferCts.Token;
                Task.Run(async () =>
                {
                    try
                    {
                        await _videoPipe.WaitForConnectionAsync(ct);
                        _pipeConnected = true;
                        _pipeConnectedEvent?.Set();

                        while (!ct.IsCancellationRequested && _videoQueue != null)
                        {
                            if (_videoQueue.TryTake(out byte[]? frame, 100, ct))
                            {
                                try { await _videoPipe.WriteAsync(frame, 0, FrameBytes, ct); }
                                finally { FramePool.Return(frame); }
                            }
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex)
                    {
                        if (IsBuffering) OnLog?.Invoke($"[ReplayBuffer] Pipe error: {ex.Message}");
                    }
                }, ct);

                // Precision 25fps pacer (Stopwatch + hybrid SpinWait) so input frames never jitter
                _feedTask = Task.Run(() =>
                {
                    try
                    {
                        _pipeConnectedEvent?.Wait(5000, ct);
                        var sw = Stopwatch.StartNew();
                        long frameIdx = 0;
                        double frameMs = 1000.0 / Fps;

                        while (!ct.IsCancellationRequested)
                        {
                            if (_hasStageFrame && _pipeConnected && _videoQueue != null && _videoQueue.Count < 25)
                            {
                                byte[] buf = FramePool.Rent(FrameBytes);
                                lock (_stageLock) { Buffer.BlockCopy(_stageFrame, 0, buf, 0, FrameBytes); }
                                if (!_videoQueue.TryAdd(buf)) FramePool.Return(buf);
                            }

                            frameIdx++;
                            WaitUntilMs(sw, frameIdx * frameMs, ct);
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch { }
                }, ct);

                OnLog?.Invoke("[Replay] Rolling buffer armed (35s @ 1080p25).");
            }
            catch (Exception ex)
            {
                OnLog?.Invoke($"[Replay] Failed to start buffer: {ex.Message}");
                StopBuffer();
            }
        }

        private readonly object _stageLock = new object();
        private readonly byte[] _stageFrame = new byte[FrameBytes];
        private volatile bool _hasStageFrame;
        private static readonly System.Buffers.ArrayPool<byte> FramePool = System.Buffers.ArrayPool<byte>.Create(FrameBytes, 48);

        public void PushSourceFrame(byte[] uyvy1080)
        {
            if (!IsBuffering || uyvy1080 == null || uyvy1080.Length < FrameBytes) return;
            lock (_stageLock)
            {
                Buffer.BlockCopy(uyvy1080, 0, _stageFrame, 0, FrameBytes);
                _hasStageFrame = true;
            }
        }

        public void StopBuffer()
        {
            IsBuffering = false;
            try { _bufferCts?.Cancel(); } catch { }
            try { _videoPipe?.Dispose(); } catch { }
            _videoPipe = null;
            try
            {
                if (_ffmpegProcess != null && !_ffmpegProcess.HasExited)
                    _ffmpegProcess.Kill(entireProcessTree: true);
            }
            catch { }
            try { _ffmpegProcess?.Dispose(); } catch { }
            _ffmpegProcess = null;
            try { _encoderLease?.Dispose(); } catch { }
            _encoderLease = null;
            try { _videoQueue?.Dispose(); } catch { }
            _videoQueue = null;
            _hasStageFrame = false;
            OnLog?.Invoke("[Replay] Rolling buffer stopped.");
        }

        public bool TriggerReplay(int secondsBack, float rate = 0.5f)
        {
            if (!Directory.Exists(_ringDir)) return false;

            try
            {
                var files = new DirectoryInfo(_ringDir)
                    .GetFiles("seg_*.ts")
                    .Where(f => f.Length > 0)
                    .OrderBy(f => f.LastWriteTimeUtc)
                    .ToList();

                if (files.Count > 1)
                    files.RemoveAt(files.Count - 1);

                if (files.Count == 0)
                {
                    OnLog?.Invoke("[Replay] No buffered segments ready yet (wait 2-3 seconds after arming).");
                    return false;
                }

                int takeCount = Math.Clamp(secondsBack, 1, files.Count);
                var selected = files.Skip(files.Count - takeCount).ToList();

                Directory.CreateDirectory(_clipsDir);
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
                string listPath = Path.Combine(_clipsDir, $"list_{stamp}.txt");
                string clipPath = Path.Combine(_clipsDir, $"replay_{stamp}.mp4");

                File.WriteAllLines(listPath, selected.Select(f => $"file '{f.FullName.Replace("'", "'\\''")}'"));

                string ffmpegPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
                using (var concatProc = Process.Start(new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    Arguments = $"-hide_banner -loglevel error -y -f concat -safe 0 -i \"{listPath}\" -c copy -fflags +genpts -movflags +faststart \"{clipPath}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                }))
                {
                    concatProc?.WaitForExit(5000);
                }
                try { File.Delete(listPath); } catch { }

                if (!File.Exists(clipPath) || new FileInfo(clipPath).Length == 0)
                {
                    OnLog?.Invoke("[Replay] Failed to assemble replay clip.");
                    return false;
                }

                try
                {
                    var oldClips = new DirectoryInfo(_clipsDir).GetFiles("replay_*.mp4").OrderByDescending(f => f.LastWriteTimeUtc).Skip(4);
                    foreach (var c in oldClips) try { c.Delete(); } catch { }
                }
                catch { }

                StartClipPlayback(clipPath, rate);
                OnLog?.Invoke($"[Replay] Playing last {takeCount}s @ {rate:0.##}x");
                return true;
            }
            catch (Exception ex)
            {
                OnLog?.Invoke($"[Replay] Trigger error: {ex.Message}");
                return false;
            }
        }

        private void StartClipPlayback(string clipPath, float rate)
        {
            StopReplayInternal();

            lock (_playLock)
            {
                _activeClipPath = clipPath;
                CurrentRate = Math.Clamp(rate, 0.25f, 2.0f);
                IsPlaying = true;
                IsPaused = false;
                _playCts = new CancellationTokenSource();
                var ct = _playCts.Token;

                _playTask = Task.Run(() => PlaybackLoop(clipPath, ct), ct);
            }
        }

        private void PlaybackLoop(string clipPath, CancellationToken ct)
        {
            string ffmpegPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
            byte[]? blendBuf1 = new byte[FrameBytes];
            byte[]? blendBuf2 = new byte[FrameBytes];

            try
            {
                do
                {
                    using var decodedQueue = new BlockingCollection<byte[]>(6);
                    using var decCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

                    var proc = new Process
                    {
                        StartInfo = new ProcessStartInfo
                        {
                            FileName = ffmpegPath,
                            Arguments = $"-hide_banner -loglevel error -i \"{clipPath}\" -an -f rawvideo -pix_fmt uyvy422 -s {Width}x{Height} -",
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardOutput = true
                        }
                    };

                    lock (_playLock) { _decodeProcess = proc; }
                    proc.Start();

                    var readerTask = Task.Run(() =>
                    {
                        try
                        {
                            var stream = proc.StandardOutput.BaseStream;
                            while (!decCts.Token.IsCancellationRequested)
                            {
                                byte[] frame = new byte[FrameBytes];
                                int read = 0;
                                while (read < FrameBytes)
                                {
                                    int n = stream.Read(frame, read, FrameBytes - read);
                                    if (n <= 0) break;
                                    read += n;
                                }
                                if (read < FrameBytes) break;
                                decodedQueue.Add(frame, decCts.Token);
                            }
                        }
                        catch { }
                        finally
                        {
                            try { decodedQueue.CompleteAdding(); } catch { }
                        }
                    }, decCts.Token);

                    if (!decodedQueue.TryTake(out byte[]? currFrame, 3000, ct))
                        break;

                    byte[]? nextFrame = null;
                    decodedQueue.TryTake(out nextFrame, 500, ct);

                    var sw = Stopwatch.StartNew();
                    long tick = 0;
                    double tickMs = 1000.0 / Fps; // 40.0 ms per output frame
                    int subStep = 0;

                    while (!ct.IsCancellationRequested)
                    {
                        if (IsPaused)
                        {
                            OnVideoFrame?.Invoke(currFrame);
                            Thread.Sleep(40);
                            sw.Restart();
                            tick = 0;
                            continue;
                        }

                        int subFrames = CurrentRate <= 0.30f ? 4 : (CurrentRate <= 0.75f ? 2 : 1);

                        if (subStep == 0 || nextFrame == null)
                        {
                            OnVideoFrame?.Invoke(currFrame);
                        }
                        else if (subFrames == 2)
                        {
                            if (MotionFlowInterpolation)
                            {
                                EstimateBlockMotion(currFrame, nextFrame);
                                InterpolateMotionUyvy(currFrame, nextFrame, blendBuf1, 0.5f);
                                OnVideoFrame?.Invoke(blendBuf1);
                            }
                            else
                            {
                                BlendUyvy50(currFrame, nextFrame, blendBuf1);
                                OnVideoFrame?.Invoke(blendBuf1);
                            }
                        }
                        else // subFrames == 4 (0.25x): 75/25, 50/50, 25/75
                        {
                            if (MotionFlowInterpolation)
                            {
                                if (subStep == 1) EstimateBlockMotion(currFrame, nextFrame);
                                float t = subStep * 0.25f;
                                InterpolateMotionUyvy(currFrame, nextFrame, blendBuf2, t);
                                OnVideoFrame?.Invoke(blendBuf2);
                            }
                            else if (subStep == 1)
                            {
                                BlendUyvy50(currFrame, nextFrame, blendBuf1);
                                BlendUyvy50(currFrame, blendBuf1, blendBuf2);
                                OnVideoFrame?.Invoke(blendBuf2);
                            }
                            else if (subStep == 2)
                            {
                                BlendUyvy50(currFrame, nextFrame, blendBuf1);
                                OnVideoFrame?.Invoke(blendBuf1);
                            }
                            else
                            {
                                BlendUyvy50(currFrame, nextFrame, blendBuf1);
                                BlendUyvy50(blendBuf1, nextFrame, blendBuf2);
                                OnVideoFrame?.Invoke(blendBuf2);
                            }
                        }

                        subStep++;
                        if (subStep >= subFrames)
                        {
                            subStep = 0;
                            if (nextFrame == null)
                                break;
                            currFrame = nextFrame;
                            if (!decodedQueue.TryTake(out nextFrame, 500, ct))
                                nextFrame = null;
                        }

                        tick++;
                        WaitUntilMs(sw, tick * tickMs, ct);
                    }

                    try { decCts.Cancel(); } catch { }
                    try { if (!proc.HasExited) proc.Kill(true); } catch { }
                    try { proc.Dispose(); } catch { }
                    lock (_playLock) { if (_decodeProcess == proc) _decodeProcess = null; }
                }
                while (LoopReplay && !ct.IsCancellationRequested && File.Exists(clipPath));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                OnLog?.Invoke($"[Replay] Playback error: {ex.Message}");
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    IsPlaying = false;
                    IsPaused = false;
                    OnLog?.Invoke("[Replay] Playback finished.");
                    OnReplayEnded?.Invoke();
                }
            }
        }

        private static void WaitUntilMs(Stopwatch sw, double targetMs, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                double remaining = targetMs - sw.Elapsed.TotalMilliseconds;
                if (remaining <= 0) break;
                if (remaining > 2.5)
                    Thread.Sleep(Math.Max(1, (int)(remaining - 1.5)));
                else if (remaining > 0.8)
                    Thread.Sleep(1);
                else
                    Thread.Yield();
            }
        }

        private const int BlockSize = 16;
        private const int BlocksX = Width / BlockSize;  // 120
        private const int BlocksY = Height / BlockSize; // 67
        private readonly sbyte[] _mvX = new sbyte[BlocksX * BlocksY];
        private readonly sbyte[] _mvY = new sbyte[BlocksX * BlocksY];

        private unsafe void EstimateBlockMotion(byte[] frameA, byte[] frameB)
        {
            const int rowBytes = Width * 2;
            fixed (byte* pA = frameA, pB = frameB)
            fixed (sbyte* pVx = _mvX, pVy = _mvY)
            {
                byte* ptrA = pA;
                byte* ptrB = pB;
                sbyte* vxPtr = pVx;
                sbyte* vyPtr = pVy;

                Parallel.For(0, BlocksY, by =>
                {
                    int y0 = by * BlockSize;
                    for (int bx = 0; bx < BlocksX; bx++)
                    {
                        int x0 = bx * BlockSize;
                        int bIdx = by * BlocksX + bx;

                        int sad0 = ComputeBlockSad4x4(ptrA, ptrB, rowBytes, x0, y0, 0, 0);
                        if (sad0 < 80)
                        {
                            vxPtr[bIdx] = 0;
                            vyPtr[bIdx] = 0;
                            continue;
                        }

                        int bestDx = 0, bestDy = 0, bestSad = sad0;
                        int[] steps = { 8, 4, 2, 1 };
                        foreach (int step in steps)
                        {
                            int curDx = bestDx, curDy = bestDy;
                            for (int dy = -step; dy <= step; dy += step)
                            {
                                for (int dx = -step; dx <= step; dx += step)
                                {
                                    if (dx == 0 && dy == 0) continue;
                                    int candDx = curDx + dx;
                                    int candDy = curDy + dy;
                                    if (candDx < -24 || candDx > 24 || candDy < -24 || candDy > 24) continue;
                                    if (x0 + candDx < 0 || x0 + candDx + BlockSize > Width) continue;
                                    if (y0 + candDy < 0 || y0 + candDy + BlockSize > Height) continue;

                                    int sad = ComputeBlockSad4x4(ptrA, ptrB, rowBytes, x0, y0, candDx, candDy);
                                    if (sad < bestSad)
                                    {
                                        bestSad = sad;
                                        bestDx = candDx;
                                        bestDy = candDy;
                                    }
                                }
                            }
                        }

                        vxPtr[bIdx] = (sbyte)bestDx;
                        vyPtr[bIdx] = (sbyte)bestDy;
                    }
                });
            }
        }

        private static unsafe int ComputeBlockSad4x4(byte* pA, byte* pB, int rowBytes, int x0, int y0, int dx, int dy)
        {
            int sad = 0;
            for (int sy = 2; sy < BlockSize; sy += 4)
            {
                byte* rowA = pA + (y0 + sy) * rowBytes;
                byte* rowB = pB + (y0 + sy + dy) * rowBytes;
                for (int sx = 2; sx < BlockSize; sx += 4)
                {
                    int offA = (x0 + sx) * 2 + 1;
                    int offB = (x0 + sx + dx) * 2 + 1;
                    int diff = rowA[offA] - rowB[offB];
                    sad += diff < 0 ? -diff : diff;
                }
            }
            return sad;
        }

        private unsafe void InterpolateMotionUyvy(byte[] frameA, byte[] frameB, byte[] dst, float t)
        {
            const int rowBytes = Width * 2;
            int wB = Math.Clamp((int)Math.Round(t * 256f), 0, 256);
            int wA = 256 - wB;

            fixed (byte* pA = frameA, pB = frameB, pDst = dst)
            fixed (sbyte* pVx = _mvX, pVy = _mvY)
            {
                byte* ptrA = pA;
                byte* ptrB = pB;
                byte* ptrD = pDst;
                sbyte* vxPtr = pVx;
                sbyte* vyPtr = pVy;

                Parallel.For(0, Height, y =>
                {
                    int by = Math.Min(y / BlockSize, BlocksY - 1);
                    byte* dRow = ptrD + y * rowBytes;

                    for (int bx = 0; bx < BlocksX; bx++)
                    {
                        int bIdx = by * BlocksX + bx;
                        int vx = vxPtr[bIdx];
                        int vy = vyPtr[bIdx];

                        int shiftAx = ((int)Math.Round(t * vx)) & ~1;
                        int shiftAy = (int)Math.Round(t * vy);
                        int shiftBx = ((int)Math.Round((t - 1f) * vx)) & ~1;
                        int shiftBy = (int)Math.Round((t - 1f) * vy);

                        int yA = Math.Clamp(y - shiftAy, 0, Height - 1);
                        int yB = Math.Clamp(y - shiftBy, 0, Height - 1);
                        byte* rowA = ptrA + yA * rowBytes;
                        byte* rowB = ptrB + yB * rowBytes;

                        int xStart = bx * BlockSize;
                        for (int lx = 0; lx < BlockSize; lx += 2)
                        {
                            int x = xStart + lx;
                            int xA = Math.Clamp(x - shiftAx, 0, Width - 2);
                            int xB = Math.Clamp(x - shiftBx, 0, Width - 2);
                            int offA = xA * 2;
                            int offB = xB * 2;
                            int offD = x * 2;

                            dRow[offD + 0] = (byte)((rowA[offA + 0] * wA + rowB[offB + 0] * wB) >> 8);
                            dRow[offD + 1] = (byte)((rowA[offA + 1] * wA + rowB[offB + 1] * wB) >> 8);
                            dRow[offD + 2] = (byte)((rowA[offA + 2] * wA + rowB[offB + 2] * wB) >> 8);
                            dRow[offD + 3] = (byte)((rowA[offA + 3] * wA + rowB[offB + 3] * wB) >> 8);
                        }
                    }
                });
            }
        }

        /// <summary>
        /// Branchless SWAR 50/50 byte average over 8 bytes at a time (UYVY422 safe since U/Y/V are 8-bit unsigned).
        /// </summary>
        private static unsafe void BlendUyvy50(byte[] a, byte[] b, byte[] dst)
        {
            int len = a.Length;
            fixed (byte* pa = a)
            fixed (byte* pb = b)
            fixed (byte* pd = dst)
            {
                ulong* ua = (ulong*)pa;
                ulong* ub = (ulong*)pb;
                ulong* ud = (ulong*)pd;
                int count = len / 8;
                const ulong mask = 0x7F7F7F7F7F7F7F7Ful;
                for (int i = 0; i < count; i++)
                {
                    ulong x = ua[i];
                    ulong y = ub[i];
                    ud[i] = (x & y) + (((x ^ y) >> 1) & mask);
                }
            }
        }

        public void SetRate(float rate)
        {
            CurrentRate = Math.Clamp(rate, 0.25f, 2.0f);
        }

        public void TogglePause()
        {
            if (!IsPlaying) return;
            IsPaused = !IsPaused;
        }

        public void StopReplay()
        {
            StopReplayInternal();
        }

        private void StopReplayInternal()
        {
            IsPlaying = false;
            IsPaused = false;
            try { _playCts?.Cancel(); } catch { }
            lock (_playLock)
            {
                try
                {
                    if (_decodeProcess != null && !_decodeProcess.HasExited)
                        _decodeProcess.Kill(true);
                }
                catch { }
                try { _decodeProcess?.Dispose(); } catch { }
                _decodeProcess = null;
            }
        }

        public void Dispose()
        {
            StopReplayInternal();
            StopBuffer();
            try
            {
                if (Directory.Exists(_ringDir)) Directory.Delete(_ringDir, true);
                if (Directory.Exists(_clipsDir)) Directory.Delete(_clipsDir, true);
            }
            catch { }
        }
    }
}
