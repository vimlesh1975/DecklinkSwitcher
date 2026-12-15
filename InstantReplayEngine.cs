using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using LibVLCSharp.Shared;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Continuous rolling MPEG-TS ring buffer + LibVLC slow-motion Instant Replay player.
    /// Captures 1080p25 UYVY frames from any source into 1-second GOP-aligned .ts segments (35s rolling)
    /// and plays back the last 10s/20s/30s at 1.0x, 0.5x, or 0.25x speed.
    /// </summary>
    public class InstantReplayEngine : IDisposable
    {
        private const int Width = 1920;
        private const int Height = 1080;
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

        // LibVLC replay playback state
        private readonly object _vlcLock = new object();
        private LibVLC? _libVlc;
        private MediaPlayer? _mediaPlayer;
        private Media? _currentMedia;
        private IntPtr _videoBufferPtr = IntPtr.Zero;
        private byte[]? _managedUyvyFrame;
        private MediaPlayer.LibVLCVideoLockCb? _lockCb;
        private MediaPlayer.LibVLCVideoUnlockCb? _unlockCb;
        private MediaPlayer.LibVLCVideoDisplayCb? _displayCb;
        private string? _activeClipPath;

        public volatile bool IsBuffering;
        public volatile bool IsPlaying;
        public volatile bool IsPaused;
        public volatile bool LoopReplay = false;
        public volatile bool AutoReturnToLive = true;
        public float CurrentRate { get; private set; } = 0.5f;

        public Action<string>? OnLog;
        public Action<byte[]>? OnVideoFrame;
        public Action? OnReplayEnded;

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

                string args =
                    $"-hide_banner -loglevel warning -y " +
                    $"-f rawvideo -pix_fmt uyvy422 -s {Width}x{Height} -r {Fps} -i \"\\\\.\\pipe\\{pipeName}\" " +
                    $"-an -c:v libx264 -preset ultrafast -tune zerolatency -crf 22 " +
                    $"-g {Fps} -keyint_min {Fps} -sc_threshold 0 -pix_fmt yuv420p " +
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
                    if (!string.IsNullOrWhiteSpace(e.Data))
                        OnLog?.Invoke($"[ReplayBuffer] {e.Data}");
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
                                await _videoPipe.WriteAsync(frame, 0, frame.Length, ct);
                            }
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex)
                    {
                        if (IsBuffering) OnLog?.Invoke($"[ReplayBuffer] Pipe error: {ex.Message}");
                    }
                }, ct);

                _feedTask = Task.Run(async () =>
                {
                    try
                    {
                        _pipeConnectedEvent?.Wait(5000, ct);
                        var sw = Stopwatch.StartNew();
                        long frameIdx = 0;
                        double frameMs = 1000.0 / Fps;

                        while (!ct.IsCancellationRequested)
                        {
                            byte[]? latest = _latestSourceFrame;
                            if (latest != null && _pipeConnected && _videoQueue != null)
                            {
                                if (_videoQueue.Count < 25)
                                    _videoQueue.TryAdd(latest);
                            }

                            frameIdx++;
                            double targetMs = frameIdx * frameMs;
                            double sleepMs = targetMs - sw.Elapsed.TotalMilliseconds;
                            if (sleepMs > 1.5)
                                await Task.Delay((int)sleepMs, ct);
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

        public void PushSourceFrame(byte[] uyvy1080)
        {
            if (!IsBuffering || uyvy1080 == null || uyvy1080.Length < Width * Height * 2) return;
            byte[] copy = new byte[Width * Height * 2];
            Buffer.BlockCopy(uyvy1080, 0, copy, 0, copy.Length);
            _latestSourceFrame = copy;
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
            try { _videoQueue?.Dispose(); } catch { }
            _videoQueue = null;
            _latestSourceFrame = null;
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

                // Skip the newest segment (actively written by FFmpeg) if we have more than 1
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

                // Cleanup old replay clips (keep last 4)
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

        private void EnsureVlcInitialized()
        {
            if (_mediaPlayer != null) return;

            Core.Initialize();
            _libVlc = new LibVLC("--avcodec-hw=none", "--avcodec-threads=0", "--avcodec-fast", "--swscale-mode=0", "--file-caching=50", "--no-audio");
            _mediaPlayer = new MediaPlayer(_libVlc);

            int frameBytes = Width * Height * 2;
            _videoBufferPtr = Marshal.AllocCoTaskMem(frameBytes);
            _managedUyvyFrame = new byte[frameBytes];

            _mediaPlayer.SetVideoFormat("UYVY", Width, Height, Width * 2);

            _lockCb = LockVideo;
            _unlockCb = UnlockVideo;
            _displayCb = DisplayVideo;
            _mediaPlayer.SetVideoCallbacks(_lockCb, _unlockCb, _displayCb);

            _mediaPlayer.Playing += (_, __) =>
            {
                try { _mediaPlayer?.SetRate(CurrentRate); } catch { }
            };

            _mediaPlayer.EndReached += (_, __) =>
            {
                if (LoopReplay && !string.IsNullOrEmpty(_activeClipPath) && File.Exists(_activeClipPath))
                {
                    Task.Run(() => StartClipPlayback(_activeClipPath, CurrentRate));
                }
                else
                {
                    IsPlaying = false;
                    IsPaused = false;
                    OnReplayEnded?.Invoke();
                }
            };
        }

        private void StartClipPlayback(string clipPath, float rate)
        {
            lock (_vlcLock)
            {
                EnsureVlcInitialized();
                _activeClipPath = clipPath;
                CurrentRate = Math.Clamp(rate, 0.25f, 2.0f);
                IsPlaying = true;
                IsPaused = false;

                try { _mediaPlayer?.Stop(); } catch { }
                try { _currentMedia?.Dispose(); } catch { }

                _currentMedia = new Media(_libVlc!, clipPath, FromType.FromPath);
                _mediaPlayer!.Play(_currentMedia);
                _mediaPlayer.SetRate(CurrentRate);
            }
        }

        public void SetRate(float rate)
        {
            CurrentRate = Math.Clamp(rate, 0.25f, 2.0f);
            lock (_vlcLock)
            {
                try { _mediaPlayer?.SetRate(CurrentRate); } catch { }
            }
        }

        public void TogglePause()
        {
            lock (_vlcLock)
            {
                if (_mediaPlayer == null || !IsPlaying) return;
                IsPaused = !IsPaused;
                try { _mediaPlayer.SetPause(IsPaused); } catch { }
            }
        }

        public void StopReplay()
        {
            lock (_vlcLock)
            {
                IsPlaying = false;
                IsPaused = false;
                try { _mediaPlayer?.Stop(); } catch { }
            }
        }

        private IntPtr LockVideo(IntPtr opaque, IntPtr planes)
        {
            Marshal.WriteIntPtr(planes, _videoBufferPtr);
            return IntPtr.Zero;
        }

        private void UnlockVideo(IntPtr opaque, IntPtr picture, IntPtr planes) { }

        private void DisplayVideo(IntPtr opaque, IntPtr picture)
        {
            if (_videoBufferPtr == IntPtr.Zero || _managedUyvyFrame == null) return;
            Marshal.Copy(_videoBufferPtr, _managedUyvyFrame, 0, _managedUyvyFrame.Length);
            OnVideoFrame?.Invoke(_managedUyvyFrame);
        }

        public void Dispose()
        {
            StopReplay();
            StopBuffer();
            lock (_vlcLock)
            {
                try { _currentMedia?.Dispose(); } catch { }
                _currentMedia = null;
                try { _mediaPlayer?.Dispose(); } catch { }
                _mediaPlayer = null;
                try { _libVlc?.Dispose(); } catch { }
                _libVlc = null;
                if (_videoBufferPtr != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(_videoBufferPtr);
                    _videoBufferPtr = IntPtr.Zero;
                }
            }
            try
            {
                if (Directory.Exists(_ringDir)) Directory.Delete(_ringDir, true);
                if (Directory.Exists(_clipsDir)) Directory.Delete(_clipsDir, true);
            }
            catch { }
        }
    }
}

