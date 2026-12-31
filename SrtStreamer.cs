using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DecklinkSwitcher
{
    public class SrtStreamer
    {
        private Process? _ffmpegProcess;
        private NamedPipeServerStream? _videoPipe;
        private NamedPipeServerStream? _audioPipe;
        
        private BlockingCollection<byte[]> _videoQueue = new BlockingCollection<byte[]>(30);
        private BlockingCollection<byte[]> _audioQueue = new BlockingCollection<byte[]>(200);
        
        private CancellationTokenSource? _cts;
        private CancellationTokenSource? _lifecycleCts;
        private Task? _videoTask;
        private Task? _audioTask;
        private Task? _feedTask;

        private static readonly int[] AbrLadderKbps = { 6800, 4800, 3200, 2000, 1200 };
        private static readonly int[] ReconnectBackoffSec = { 1, 2, 5, 10 };
        public const int MaxReconnectAttempts = 10;
        private int _abrIndex = 0;
        private int _badSamples = 0;
        private int _goodSamples = 0;
        private DateTime _stableSinceUtc = DateTime.UtcNow;
        private DateTime _lastAbrChangeUtc = DateTime.MinValue;
        private volatile bool _isRestartingForAbr = false;
        private readonly object _sessionLock = new();
        private string _lastSrtUrl = "";

        public string StreamLabel { get; set; } = "SRT";
        public int MinBitrateKbps { get; set; } = 1200;
        public int MaxBitrateKbps { get; set; } = 6800;
        public bool IsStreaming { get; private set; }
        public string ConnectionState { get; private set; } = "OFFLINE";
        public double CurrentFps { get; private set; }
        public double CurrentBitrateKbps { get; private set; }
        public double CurrentSpeed { get; private set; }
        public string LastError { get; private set; } = "";
        public bool AdaptiveBitrateEnabled { get; set; } = true;
        public bool AutoReconnectEnabled { get; set; } = true;
        public int TargetBitrateKbps => Math.Clamp(AbrLadderKbps[Math.Clamp(_abrIndex, 0, AbrLadderKbps.Length - 1)], MinBitrateKbps, MaxBitrateKbps);
        public int ReconnectAttempt { get; private set; }

        private volatile bool _manualStop = false;
        private static readonly Regex FpsRegex = new(@"fps=\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.Compiled);
        private static readonly Regex BitrateRegex = new(@"bitrate=\s*([0-9]+(?:\.[0-9]+)?)kbits/s", RegexOptions.Compiled);
        private static readonly Regex SpeedRegex = new(@"speed=\s*([0-9]+(?:\.[0-9]+)?)x", RegexOptions.Compiled);
        
        public Action<string>? OnLog;
        public Action<bool>? OnStateChanged;
        
        public int Width = 1920;
        public int Height = 1080;
        public int Framerate = 25; 
        
        // Latest valid video frame (atomically swapped on PushFrame) for steady CFR pacing
        private volatile byte[]? _latestVideoFrame;
        private HardwareEncoderManager.EncoderLease? _encoderLease;
        private volatile bool _forceCpuFallback = false;
        private volatile bool _hwErrorSeen = false;
        private DateTime _sessionStartUtc = DateTime.MinValue;
        
        private static string ResolveFfmpegPath()
        {
            string baseDirFfmpeg = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
            if (File.Exists(baseDirFfmpeg)) return baseDirFfmpeg;
            
            string projectBinFfmpeg = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "win-x64", "ffmpeg.exe");
            if (File.Exists(projectBinFfmpeg)) return projectBinFfmpeg;

            return "ffmpeg.exe";
        }

        private double _exactFps = 25.0;
        private readonly byte[]?[] _videoRing = new byte[2][];
        private int _videoRingIdx = 0;
        private long _lastAudioPushTicks = 0;

        private static string FormatFfmpegFps(double fps)
        {
            if (Math.Abs(fps - 29.97) < 0.02) return "30000/1001";
            if (Math.Abs(fps - 59.94) < 0.03) return "60000/1001";
            if (Math.Abs(fps - 23.976) < 0.02) return "24000/1001";
            return fps.ToString("0.###", CultureInfo.InvariantCulture);
        }

        public void Start(string srtUrl, int width, int height, double fps)
        {
            if (IsStreaming) return;

            Width = width;
            Height = height;
            _exactFps = (fps > 1.0 && fps <= 120.0) ? fps : 25.0;
            Framerate = (int)Math.Round(_exactFps);
            if (Framerate <= 0) Framerate = 25;
            _lastSrtUrl = srtUrl ?? "";
            _latestVideoFrame = null;
            _lastAudioPushTicks = 0;
            _manualStop = false;
            _isRestartingForAbr = false;
            _forceCpuFallback = false;
            _abrIndex = 0;
            _badSamples = 0;
            _goodSamples = 0;
            ReconnectAttempt = 0;
            _lastAbrChangeUtc = DateTime.UtcNow;

            try { _lifecycleCts?.Cancel(); } catch { }
            try { _lifecycleCts?.Dispose(); } catch { }
            _lifecycleCts = new CancellationTokenSource();
            IsStreaming = true;
            ConnectionState = "CONNECTING";
            CurrentFps = 0;
            CurrentBitrateKbps = 0;
            CurrentSpeed = 0;
            LastError = "";
            OnStateChanged?.Invoke(true);

            LaunchFfmpegSession();
        }

        private void LaunchFfmpegSession()
        {
            lock (_sessionLock)
            {
                if (_manualStop || !IsStreaming) return;

                CleanupFfmpegOnlyLocked();

                _cts = new CancellationTokenSource();
                _videoQueue = new BlockingCollection<byte[]>(30);
                _audioQueue = new BlockingCollection<byte[]>(200);
                _badSamples = 0;
                _goodSamples = 0;
                _lastAbrChangeUtc = DateTime.UtcNow;

                string uniqueId = Guid.NewGuid().ToString("N");
                string videoPipeName = "decklink_srt_video_" + uniqueId;
                string audioPipeName = "decklink_srt_audio_" + uniqueId;

                int pipeBuf = 4 * 1024 * 1024;
                _videoPipe = new NamedPipeServerStream(videoPipeName, PipeDirection.Out, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, pipeBuf, pipeBuf);
                _audioPipe = new NamedPipeServerStream(audioPipeName, PipeDirection.Out, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 192000, 192000);

                string ffmpegPath = ResolveFfmpegPath();
                string videoPipePath = $@"\\.\pipe\{videoPipeName}";
                string audioPipePath = $@"\\.\pipe\{audioPipeName}";

                int targetKbps = TargetBitrateKbps;
                int bufKbps = targetKbps * 2;
                _hwErrorSeen = false;
                _sessionStartUtc = DateTime.UtcNow;
                var lease = HardwareEncoderManager.AcquireForStream(StreamLabel, _forceCpuFallback);
                _encoderLease = lease;
                string encArgs = HardwareEncoderManager.BuildStreamingH264Args(targetKbps, bufKbps, Framerate * 2, highProfile: true, cpuPreset: "ultrafast", encoderOverride: lease.Encoder);
                string fpsArg = FormatFfmpegFps(_exactFps);
                string args = $"-y " +
                              $"-f rawvideo -vcodec rawvideo -pix_fmt uyvy422 -s {Width}x{Height} -r {fpsArg} -thread_queue_size 1024 -probesize 32 -analyzeduration 0 -i \"{videoPipePath}\" " +
                              $"-f s16le -ac 2 -ar 48000 -thread_queue_size 1024 -probesize 32 -analyzeduration 0 -i \"{audioPipePath}\" " +
                              encArgs +
                              $"-c:a aac -b:a 192k -ar 48000 -ac 2 " +
                              $"-f mpegts -flush_packets 1 -fflags +nobuffer+flush_packets \"{_lastSrtUrl}\"";

                OnLog?.Invoke($"FFmpeg SRT ({targetKbps}k) args: {args}");

                _ffmpegProcess = new Process();
                var currentProcess = _ffmpegProcess;
                currentProcess.StartInfo.FileName = ffmpegPath;
                currentProcess.StartInfo.Arguments = args;
                currentProcess.StartInfo.UseShellExecute = false;
                currentProcess.StartInfo.CreateNoWindow = true;
                currentProcess.StartInfo.RedirectStandardError = true;
                currentProcess.StartInfo.RedirectStandardInput = true;

                currentProcess.ErrorDataReceived += (s, e) => {
                    if (e.Data == null) return;
                    if (HardwareEncoderManager.IsHardwareEncoderErrorLine(e.Data))
                        _hwErrorSeen = true;
                    ParseFfmpegTelemetry(e.Data);
                    OnLog?.Invoke("FFmpeg SRT: " + e.Data);
                };

                currentProcess.EnableRaisingEvents = true;
                currentProcess.Exited += (s, e) => {
                    int code = -1;
                    try { code = currentProcess.ExitCode; } catch { }
                    OnLog?.Invoke($"FFmpeg SRT process exited with code {code}");
                    bool shouldHandle;
                    lock (_sessionLock)
                    {
                        shouldHandle = (_ffmpegProcess == currentProcess) && !_manualStop && !_isRestartingForAbr;
                    }
                    if (!shouldHandle) return;

                    bool earlyHwFail = code != 0 && lease.IsHardware && !_forceCpuFallback &&
                                       (_hwErrorSeen || (DateTime.UtcNow - _sessionStartUtc).TotalSeconds < 6.0 && CurrentFps <= 0);
                    if (earlyHwFail)
                    {
                        HardwareEncoderManager.NotifyHardwareEncoderFailure(StreamLabel, lease.Encoder, _hwErrorSeen ? "NVENC/HW encoder error" : $"early exit code {code}");
                    }
                    try { lease.Dispose(); } catch { }

                    CurrentFps = 0;
                    CurrentBitrateKbps = 0;
                    CurrentSpeed = 0;

                    if (_manualStop || _isRestartingForAbr)
                        return;

                    if (earlyHwFail && IsStreaming)
                    {
                        _forceCpuFallback = true;
                        ConnectionState = "CONNECTING";
                        LastError = $"{lease.Encoder} busy/failed — switching to CPU x264";
                        Task.Run(() => LaunchFfmpegSession());
                        return;
                    }

                    if (AutoReconnectEnabled && IsStreaming)
                    {
                        ScheduleAutoReconnect(code);
                    }
                    else
                    {
                        IsStreaming = false;
                        ConnectionState = code == 0 ? "OFFLINE" : "ERROR";
                        if (ConnectionState == "ERROR" && string.IsNullOrEmpty(LastError))
                            LastError = $"Exited (code {code})";
                        OnStateChanged?.Invoke(false);
                    }
                };

                try
                {
                    currentProcess.Start();
                    currentProcess.BeginErrorReadLine();
                }
                catch (Exception ex)
                {
                    OnLog?.Invoke("Failed to start FFmpeg for SRT: " + ex.Message);
                    LastError = ex.Message;
                    CleanupFfmpegOnlyLocked();
                    if (AutoReconnectEnabled && !_manualStop)
                    {
                        ScheduleAutoReconnect(-1);
                    }
                    else
                    {
                        IsStreaming = false;
                        ConnectionState = "ERROR";
                        OnStateChanged?.Invoke(false);
                    }
                    return;
                }

                var ct = _cts.Token;
                var sessionVideoPipe = _videoPipe!;
                var sessionAudioPipe = _audioPipe!;
                var sessionVideoQueue = _videoQueue;
                var sessionAudioQueue = _audioQueue;
                _videoTask = Task.Run(() => VideoPipeWorker(sessionVideoPipe, sessionVideoQueue, ct));
                _audioTask = Task.Run(() => AudioPipeWorker(sessionAudioPipe, sessionAudioQueue, ct));
                _feedTask = Task.Run(() => PacerWorker(sessionVideoQueue, sessionAudioQueue, ct));

                OnLog?.Invoke($"SRT streaming started ({targetKbps} kbps). {Width}x{Height} @ {Framerate}fps -> {_lastSrtUrl}");
            }
        }

        private void ScheduleAutoReconnect(int exitCode)
        {
            var token = _lifecycleCts?.Token ?? CancellationToken.None;
            if (ReconnectAttempt >= MaxReconnectAttempts)
            {
                IsStreaming = false;
                ConnectionState = "ERROR";
                LastError = $"Reconnect limit ({MaxReconnectAttempts}) reached (code {exitCode})";
                OnLog?.Invoke($"[{StreamLabel}] {LastError}");
                AsRunLogger.RecordEvent("STREAM", StreamLabel, "RECONNECT_FAILED", LastError);
                OnStateChanged?.Invoke(false);
                return;
            }

            int delaySec = ReconnectBackoffSec[Math.Min(ReconnectAttempt, ReconnectBackoffSec.Length - 1)];
            ReconnectAttempt++;
            int oldKbps = TargetBitrateKbps;
            if (AdaptiveBitrateEnabled && _abrIndex < AbrLadderKbps.Length - 1 && AbrLadderKbps[_abrIndex + 1] >= MinBitrateKbps)
            {
                _abrIndex++;
            }
            int newKbps = TargetBitrateKbps;
            ConnectionState = "RECONNECTING";
            LastError = $"Retry {ReconnectAttempt}/{MaxReconnectAttempts} in {delaySec}s @ {newKbps}k (code {exitCode})";
            OnLog?.Invoke($"[{StreamLabel}] {LastError}");
            AsRunLogger.RecordEvent("STREAM", StreamLabel, "RECONNECT", $"Attempt {ReconnectAttempt}/{MaxReconnectAttempts} in {delaySec}s ({oldKbps}k -> {newKbps}k, exit {exitCode})");

            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(delaySec), token);
                    if (_manualStop || !IsStreaming || token.IsCancellationRequested) return;
                    ConnectionState = "CONNECTING";
                    LaunchFfmpegSession();
                }
                catch { }
            }, token);
        }

        private void TriggerAbrRestart(int oldKbps, string reason)
        {
            if (_manualStop || !IsStreaming || _isRestartingForAbr) return;
            _isRestartingForAbr = true;
            int nextKbps = TargetBitrateKbps;
            string detail = $"{oldKbps}k -> {nextKbps}k ({reason})";
            OnLog?.Invoke($"[{StreamLabel} ABR] {detail}");
            AsRunLogger.RecordEvent("STREAM", StreamLabel, "ABR", detail);
            ConnectionState = "CONNECTING";

            var token = _lifecycleCts?.Token ?? CancellationToken.None;
            Task.Run(() =>
            {
                try
                {
                    if (_manualStop || !IsStreaming || token.IsCancellationRequested) return;
                    LaunchFfmpegSession();
                }
                finally
                {
                    _isRestartingForAbr = false;
                }
            }, token);
        }

        private void CleanupFfmpegOnlyLocked()
        {
            try { _cts?.Cancel(); } catch { }
            try
            {
                if (_ffmpegProcess != null && !_ffmpegProcess.HasExited)
                {
                    try { _ffmpegProcess.StandardInput.WriteLine("q"); } catch { }
                    _ffmpegProcess.WaitForExit(1500);
                    if (!_ffmpegProcess.HasExited) _ffmpegProcess.Kill();
                }
            }
            catch { }
            try { _ffmpegProcess?.Dispose(); } catch { }
            _ffmpegProcess = null;
            try { _encoderLease?.Dispose(); } catch { }
            _encoderLease = null;
            try { _videoPipe?.Dispose(); } catch { }
            try { _audioPipe?.Dispose(); } catch { }
            _videoPipe = null;
            _audioPipe = null;
            try { _cts?.Dispose(); } catch { }
            _cts = null;
        }

        public void Stop()
        {
            if (!IsStreaming && ConnectionState == "OFFLINE") return;
            _manualStop = true;
            _isRestartingForAbr = false;
            try { _lifecycleCts?.Cancel(); } catch { }
            try { _lifecycleCts?.Dispose(); } catch { }
            _lifecycleCts = null;

            lock (_sessionLock)
            {
                CleanupFfmpegOnlyLocked();
            }

            IsStreaming = false;
            ConnectionState = "OFFLINE";
            CurrentFps = 0;
            CurrentBitrateKbps = 0;
            CurrentSpeed = 0;
            ReconnectAttempt = 0;

            OnStateChanged?.Invoke(false);
            OnLog?.Invoke("SRT streaming stopped.");
        }

        private void ParseFfmpegTelemetry(string line)
        {
            if (line.Contains("frame=") && line.Contains("fps="))
            {
                var fpsMatch = FpsRegex.Match(line);
                if (fpsMatch.Success && double.TryParse(fpsMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedFps))
                    CurrentFps = parsedFps;

                var brMatch = BitrateRegex.Match(line);
                if (brMatch.Success && double.TryParse(brMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedBr))
                    CurrentBitrateKbps = parsedBr;

                var spdMatch = SpeedRegex.Match(line);
                if (spdMatch.Success && double.TryParse(spdMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedSpd))
                    CurrentSpeed = parsedSpd;

                if (IsStreaming && !_manualStop)
                {
                    ConnectionState = "LIVE";
                    EvaluateAdaptiveBitrate();
                }
                return;
            }

            if (line.Contains("Error opening output", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("Connection refused", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("Connection timed out", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("Input/output error", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("I/O error", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("Broken pipe", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("Conversion failed", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("Could not write header", StringComparison.OrdinalIgnoreCase))
            {
                ConnectionState = "ERROR";
                LastError = line.Trim();
            }
        }

        private void EvaluateAdaptiveBitrate()
        {
            if (!AdaptiveBitrateEnabled || _isRestartingForAbr || _manualStop) return;
            DateTime now = DateTime.UtcNow;
            if ((now - _lastAbrChangeUtc).TotalSeconds < 15.0) return;

            bool congested = (CurrentSpeed > 0 && CurrentSpeed < 0.88)
                          || _videoQueue.Count >= 12
                          || (CurrentFps > 0 && CurrentFps < Framerate * 0.85);

            if (congested)
            {
                _badSamples++;
                _goodSamples = 0;
                _stableSinceUtc = now;
                if (_badSamples >= 4 && _abrIndex < AbrLadderKbps.Length - 1 && AbrLadderKbps[_abrIndex + 1] >= MinBitrateKbps)
                {
                    int oldKbps = TargetBitrateKbps;
                    _abrIndex++;
                    TriggerAbrRestart(oldKbps, $"congestion speed={CurrentSpeed:0.00}x q={_videoQueue.Count}");
                }
                return;
            }

            _badSamples = Math.Max(0, _badSamples - 1);
            if (ReconnectAttempt > 0 && _goodSamples >= 3)
            {
                AsRunLogger.RecordEvent("STREAM", StreamLabel, "RECONNECTED", $"Live @ {TargetBitrateKbps}k after {ReconnectAttempt} retry(s)");
                ReconnectAttempt = 0;
            }

            bool healthy = CurrentSpeed >= 0.98 && _videoQueue.Count <= 3 && CurrentFps >= Framerate * 0.96;
            if (healthy)
            {
                if (_goodSamples == 0) _stableSinceUtc = now;
                _goodSamples++;
                // Hysteresis: require >= 25 seconds of continuous healthy link before stepping bitrate back up
                if (_abrIndex > 0 && AbrLadderKbps[_abrIndex - 1] <= MaxBitrateKbps && _goodSamples >= 20 && (now - _stableSinceUtc).TotalSeconds >= 25.0)
                {
                    int oldKbps = TargetBitrateKbps;
                    _abrIndex--;
                    TriggerAbrRestart(oldKbps, $"stable 25s speed={CurrentSpeed:0.00}x");
                }
            }
            else
            {
                _goodSamples = 0;
                _stableSinceUtc = now;
            }
        }

        public void UpdateDimensions(int width, int height)
        {
            if (Width != width || Height != height)
            {
                OnLog?.Invoke($"SRT frame size changed: {Width}x{Height} -> {width}x{height}. Restart stream to apply new resolution.");
                Width = width;
                Height = height;
            }
        }

        public void PushFrame(byte[]? audio, byte[]? video)
        {
            if (!IsStreaming) return;

            if (video != null)
            {
                int slot = (_videoRingIdx++) & 1;
                byte[]? buf = _videoRing[slot];
                if (buf == null || buf.Length != video.Length)
                {
                    buf = new byte[video.Length];
                    _videoRing[slot] = buf;
                }
                Buffer.BlockCopy(video, 0, buf, 0, video.Length);
                _latestVideoFrame = buf;
            }

            if (audio != null && _audioQueue.Count < _audioQueue.BoundedCapacity - 4)
            {
                Interlocked.Exchange(ref _lastAudioPushTicks, Stopwatch.GetTimestamp());
                try { _audioQueue.TryAdd(audio, 0); } catch { }
            }
        }

        // Generates steady CFR video (repeating the latest valid frame or black) and fills
        // audio gaps with silence so FFmpeg always receives exact real-time framerate.
        private void PacerWorker(BlockingCollection<byte[]> videoQueue, BlockingCollection<byte[]> audioQueue, CancellationToken token)
        {
            double fps = _exactFps > 1.0 ? _exactFps : Math.Max(1, Framerate);
            int audioSamplesPerFrame = (int)Math.Round(48000.0 / fps);
            int frameSize = Width * Height * 2; // UYVY is 2 bytes per pixel
            
            // Black UYVY frame: U=128, Y=16, V=128, Y=16
            byte[] blackFrame = new byte[frameSize];
            for (int i = 0; i < frameSize; i += 4)
            {
                blackFrame[i + 0] = 128; // U
                blackFrame[i + 1] = 16;  // Y1
                blackFrame[i + 2] = 128; // V
                blackFrame[i + 3] = 16;  // Y2
            }
            
            // Silent audio
            byte[] silentAudio = new byte[audioSamplesPerFrame * 4]; // 2ch, 16-bit
            
            OnLog?.Invoke($"SRT CFR pacer started ({fps:0.##} fps).");

            double ticksPerFrame = (double)Stopwatch.Frequency / fps;
            double nextTick = Stopwatch.GetTimestamp();

            while (!token.IsCancellationRequested && IsStreaming)
            {
                long now = Stopwatch.GetTimestamp();
                if (now - nextTick > Stopwatch.Frequency * 0.5)
                {
                    nextTick = now;
                }

                byte[] vFrame = _latestVideoFrame ?? blackFrame;
                if (videoQueue.Count < 15)
                {
                    try { videoQueue.TryAdd(vFrame, 0); } catch { }
                }

                long lastAud = Interlocked.Read(ref _lastAudioPushTicks);
                bool audioStarved = lastAud == 0 || (now - lastAud) > (long)(ticksPerFrame * 2.5);
                if (audioQueue.Count == 0 && audioStarved)
                {
                    try { audioQueue.TryAdd(silentAudio, 0); } catch { }
                }

                nextTick += ticksPerFrame;
                SourceManager.WaitUntilNextFrameTick((long)nextTick, token);
            }
        }

        private async Task VideoPipeWorker(NamedPipeServerStream videoPipe, BlockingCollection<byte[]> videoQueue, CancellationToken token)
        {
            try
            {
                OnLog?.Invoke("SRT Video pipe: waiting for FFmpeg...");
                await videoPipe.WaitForConnectionAsync(token);
                OnLog?.Invoke("SRT Video pipe: connected.");
                while (videoQueue.TryTake(out _)) { }
                while (!token.IsCancellationRequested)
                {
                    byte[] frame = videoQueue.Take(token);
                    await videoPipe.WriteAsync(frame, 0, frame.Length, token);
                }
            }
            catch { }
        }

        private async Task AudioPipeWorker(NamedPipeServerStream audioPipe, BlockingCollection<byte[]> audioQueue, CancellationToken token)
        {
            try
            {
                OnLog?.Invoke("SRT Audio pipe: waiting for FFmpeg...");
                await audioPipe.WaitForConnectionAsync(token);
                OnLog?.Invoke("SRT Audio pipe: connected.");
                while (audioQueue.TryTake(out _)) { }
                while (!token.IsCancellationRequested)
                {
                    byte[] frame = audioQueue.Take(token);
                    await audioPipe.WriteAsync(frame, 0, frame.Length, token);
                }
            }
            catch { }
        }
    }
}
