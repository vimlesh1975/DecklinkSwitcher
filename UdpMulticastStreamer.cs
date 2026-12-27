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
    /// <summary>
    /// Streams DecklinkSwitcher's composited 1080p25 UYVY + 48kHz stereo PCM PGM output
    /// as an H.264/AAC MPEG-TS stream over UDP Unicast or Multicast (e.g. udp://239.255.0.1:5000?pkt_size=1316).
    /// </summary>
    public class UdpMulticastStreamer : IDisposable
    {
        private Process? _ffmpegProcess;
        private NamedPipeServerStream? _videoPipe;
        private NamedPipeServerStream? _audioPipe;

        private BlockingCollection<byte[]> _videoQueue = new BlockingCollection<byte[]>(30);
        private BlockingCollection<byte[]> _audioQueue = new BlockingCollection<byte[]>(200);

        private CancellationTokenSource? _cts;
        private Task? _videoTask;
        private Task? _audioTask;
        private Task? _feedTask;

        public bool IsStreaming { get; private set; }
        public string ConnectionState { get; private set; } = "OFFLINE";
        public double CurrentFps { get; private set; }
        public double CurrentBitrateKbps { get; private set; }
        public double CurrentSpeed { get; private set; }
        public string LastError { get; private set; } = "";

        private volatile bool _manualStop = false;
        private static readonly Regex FpsRegex = new(@"fps=\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.Compiled);
        private static readonly Regex BitrateRegex = new(@"bitrate=\s*([0-9]+(?:\.[0-9]+)?)kbits/s", RegexOptions.Compiled);
        private static readonly Regex SpeedRegex = new(@"speed=\s*([0-9]+(?:\.[0-9]+)?)x", RegexOptions.Compiled);

        public Action<string>? OnLog;
        public Action<bool>? OnStateChanged;

        private int _width = 1920;
        private int _height = 1080;
        private int _fps = 25;
        private volatile byte[]? _latestVideoFrame;
        private HardwareEncoderManager.EncoderLease? _encoderLease;
        private volatile bool _forceCpuFallback = false;
        private volatile bool _hwErrorSeen = false;
        private DateTime _sessionStartUtc = DateTime.MinValue;
        private string _lastUdpUrl = "";
        private int _lastBitrateKbps = 6000;

        public void Start(string udpUrl, int width = 1920, int height = 1080, int fps = 25, int bitrateKbps = 6000)
        {
            _forceCpuFallback = false;
            StartInternal(udpUrl, width, height, fps, bitrateKbps);
        }

        private void StartInternal(string udpUrl, int width, int height, int fps, int bitrateKbps)
        {
            if (IsStreaming) return;

            _lastUdpUrl = udpUrl;
            _lastBitrateKbps = bitrateKbps;
            _width = width;
            _height = height;
            _fps = Math.Max(1, fps);
            _latestVideoFrame = null;
            _manualStop = false;
            ConnectionState = "STARTING";
            CurrentFps = 0;
            CurrentBitrateKbps = 0;
            CurrentSpeed = 0;
            LastError = "";

            _cts = new CancellationTokenSource();
            _videoQueue = new BlockingCollection<byte[]>(30);
            _audioQueue = new BlockingCollection<byte[]>(200);

            string uniqueId = Guid.NewGuid().ToString("N");
            string videoPipeName = "decklink_udp_video_" + uniqueId;
            string audioPipeName = "decklink_udp_audio_" + uniqueId;

            int pipeBuf = 4 * 1024 * 1024;
            _videoPipe = new NamedPipeServerStream(videoPipeName, PipeDirection.Out, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, pipeBuf, pipeBuf);
            _audioPipe = new NamedPipeServerStream(audioPipeName, PipeDirection.Out, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 192000, 192000);

            string ffmpegPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
            if (!File.Exists(ffmpegPath)) ffmpegPath = "ffmpeg.exe";

            _hwErrorSeen = false;
            _sessionStartUtc = DateTime.UtcNow;
            var lease = HardwareEncoderManager.AcquireForStream("UDP Multicast", _forceCpuFallback);
            _encoderLease = lease;
            string encArgs = HardwareEncoderManager.BuildStreamingH264Args(bitrateKbps, bitrateKbps * 2, _fps * 2, highProfile: true, cpuPreset: "ultrafast", encoderOverride: lease.Encoder);
            string args =
                $"-hide_banner -loglevel warning -stats " +
                $"-f rawvideo -pix_fmt uyvy422 -s {_width}x{_height} -r {_fps} -i \"\\\\.\\pipe\\{videoPipeName}\" " +
                $"-f s16le -ar 48000 -ac 2 -i \"\\\\.\\pipe\\{audioPipeName}\" " +
                encArgs +
                $"-c:a aac -b:a 160k -ar 48000 " +
                $"-f mpegts \"{udpUrl}\"";

            try
            {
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
                    var fpsM = FpsRegex.Match(e.Data);
                    if (fpsM.Success && double.TryParse(fpsM.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double f))
                        CurrentFps = f;
                    var brM = BitrateRegex.Match(e.Data);
                    if (brM.Success && double.TryParse(brM.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double br))
                        CurrentBitrateKbps = br;
                    var spM = SpeedRegex.Match(e.Data);
                    if (spM.Success && double.TryParse(spM.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double sp))
                        CurrentSpeed = sp;

                    if (fpsM.Success) ConnectionState = "LIVE";
                    else if (e.Data.Contains("Error", StringComparison.OrdinalIgnoreCase))
                    {
                        LastError = e.Data;
                        OnLog?.Invoke($"[UDP] {e.Data}");
                    }
                };

                _ffmpegProcess.Exited += (_, __) =>
                {
                    int code = -1;
                    try { code = _ffmpegProcess?.ExitCode ?? -1; } catch { }
                    bool earlyHwFail = !_manualStop && code != 0 && lease.IsHardware && !_forceCpuFallback &&
                                       (_hwErrorSeen || (DateTime.UtcNow - _sessionStartUtc).TotalSeconds < 6.0 && CurrentFps <= 0);
                    if (earlyHwFail)
                        HardwareEncoderManager.NotifyHardwareEncoderFailure("UDP Multicast", lease.Encoder, _hwErrorSeen ? "NVENC/HW encoder error" : $"early exit code {code}");
                    lease.Dispose();

                    if (earlyHwFail)
                    {
                        _forceCpuFallback = true;
                        Stop();
                        _manualStop = false;
                        Task.Run(() => StartInternal(_lastUdpUrl, _width, _height, _fps, _lastBitrateKbps));
                        return;
                    }

                    if (!_manualStop)
                    {
                        ConnectionState = "ERROR";
                        OnLog?.Invoke("[UDP] FFmpeg exited unexpectedly.");
                    }
                    Stop();
                };

                _ffmpegProcess.Start();
                _ffmpegProcess.BeginErrorReadLine();
                IsStreaming = true;
                OnStateChanged?.Invoke(true);
                OnLog?.Invoke($"[UDP] Streaming MPEG-TS -> {udpUrl}");

                var ct = _cts.Token;
                _videoTask = Task.Run(async () =>
                {
                    try
                    {
                        await _videoPipe.WaitForConnectionAsync(ct);
                        while (!ct.IsCancellationRequested)
                        {
                            if (_videoQueue.TryTake(out byte[]? frame, 100, ct))
                                await _videoPipe.WriteAsync(frame, 0, frame.Length, ct);
                        }
                    }
                    catch { }
                }, ct);

                _audioTask = Task.Run(async () =>
                {
                    try
                    {
                        await _audioPipe.WaitForConnectionAsync(ct);
                        while (!ct.IsCancellationRequested)
                        {
                            if (_audioQueue.TryTake(out byte[]? aud, 100, ct))
                                await _audioPipe.WriteAsync(aud, 0, aud.Length, ct);
                        }
                    }
                    catch { }
                }, ct);

                _feedTask = Task.Run(async () =>
                {
                    var sw = Stopwatch.StartNew();
                    long idx = 0;
                    double frameMs = 1000.0 / _fps;
                    while (!ct.IsCancellationRequested)
                    {
                        byte[]? latest = _latestVideoFrame;
                        if (latest != null && _videoQueue.Count < 25)
                            _videoQueue.TryAdd(latest);
                        idx++;
                        double sleep = idx * frameMs - sw.Elapsed.TotalMilliseconds;
                        if (sleep > 1.5)
                            await Task.Delay((int)sleep, ct);
                    }
                }, ct);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                OnLog?.Invoke($"[UDP] Start failed: {ex.Message}");
                Stop();
            }
        }

        private byte[][]? _videoRing;
        private int _videoRingIdx;
        public long DroppedFrames => Interlocked.Read(ref _droppedFrames);
        private long _droppedFrames;

        public void PushFrame(byte[] audioBytes, byte[] uyvyBytes)
        {
            if (!IsStreaming) return;
            int expectedLen = _width * _height * 2;
            if (uyvyBytes != null && uyvyBytes.Length >= expectedLen)
            {
                if (_videoRing == null || _videoRing[0].Length != expectedLen)
                    _videoRing = new[] { new byte[expectedLen], new byte[expectedLen] };
                byte[] slot = _videoRing[_videoRingIdx++ & 1];
                Buffer.BlockCopy(uyvyBytes, 0, slot, 0, expectedLen);
                _latestVideoFrame = slot;
            }
            if (audioBytes != null && audioBytes.Length > 0)
            {
                if (_audioQueue.Count < 180)
                    _audioQueue.TryAdd(audioBytes);
                else
                    Interlocked.Increment(ref _droppedFrames);
            }
        }

        public void Stop()
        {
            _manualStop = true;
            IsStreaming = false;
            ConnectionState = "OFFLINE";
            try { _cts?.Cancel(); } catch { }
            try { _videoPipe?.Dispose(); } catch { }
            _videoPipe = null;
            try { _audioPipe?.Dispose(); } catch { }
            _audioPipe = null;
            try { if (_ffmpegProcess != null && !_ffmpegProcess.HasExited) _ffmpegProcess.Kill(true); } catch { }
            try { _ffmpegProcess?.Dispose(); } catch { }
            _ffmpegProcess = null;
            try { _encoderLease?.Dispose(); } catch { }
            _encoderLease = null;
            OnStateChanged?.Invoke(false);
        }

        public void Dispose() => Stop();
    }
}

