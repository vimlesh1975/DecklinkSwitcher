using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Built-in HLS + HTML5 Browser Stream server for PGM video + audio.
    /// Serves a live browser player at http://&lt;LAN-IP&gt;:&lt;Port&gt;/ and an HLS playlist at /stream.m3u8
    /// compatible with VLC, Smart TVs, iOS/Android, Chrome, Edge, and Safari.
    /// </summary>
    public class HlsBrowserStreamer : IDisposable
    {
        private readonly string _hlsDir;
        private Process? _ffmpegProcess;
        private NamedPipeServerStream? _videoPipe;
        private NamedPipeServerStream? _audioPipe;
        private TcpListener? _listener;

        private BlockingCollection<byte[]> _videoQueue = new BlockingCollection<byte[]>(30);
        private BlockingCollection<byte[]> _audioQueue = new BlockingCollection<byte[]>(200);
        private CancellationTokenSource? _cts;
        private volatile byte[]? _latestVideoFrame;
        private volatile bool _manualStop;
        private volatile bool _pipesReady;
        private int _fps = 25;
        private long _totalAudioBytes;
        private long _totalVideoFrames;
        private readonly object _syncLock = new();
        private HardwareEncoderManager.EncoderLease? _encoderLease;
        private volatile bool _forceCpuFallback;
        private volatile bool _hwErrorSeen;
        private DateTime _sessionStartUtc = DateTime.MinValue;
        private int _lastWidth = 1920;
        private int _lastHeight = 1080;

        public bool IsStreaming { get; private set; }
        public int Port { get; private set; } = 25100;
        public string LastError { get; private set; } = "";
        public Action<string>? OnLog;
        public Action<bool>? OnStateChanged;

        public HlsBrowserStreamer()
        {
            _hlsDir = Path.Combine(Path.GetTempPath(), "DecklinkSwitcher", "HlsOut");
        }

        public bool Start(int port = 25100, int width = 1920, int height = 1080, int fps = 25)
        {
            _forceCpuFallback = false;
            return StartInternal(port, width, height, fps);
        }

        private bool StartInternal(int port, int width, int height, int fps)
        {
            if (IsStreaming) return true;

            _lastWidth = width;
            _lastHeight = height;
            Port = port > 0 ? port : 25100;
            _fps = Math.Max(1, fps);
            LastError = "";
            _manualStop = false;
            _pipesReady = false;
            _latestVideoFrame = null;
            _totalAudioBytes = 0;
            _totalVideoFrames = 0;

            try
            {
                Directory.CreateDirectory(_hlsDir);
                foreach (var f in Directory.GetFiles(_hlsDir))
                {
                    try { File.Delete(f); } catch { }
                }

                _cts = new CancellationTokenSource();
                var ct = _cts.Token;

                _listener = new TcpListener(IPAddress.Any, Port);
                _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _listener.Start();

                Task.Run(() => ServeHttpLoop(ct), ct);

                _videoQueue = new BlockingCollection<byte[]>(30);
                _audioQueue = new BlockingCollection<byte[]>(200);

                string uniqueId = Guid.NewGuid().ToString("N");
                string videoPipeName = "decklink_hls_video_" + uniqueId;
                string audioPipeName = "decklink_hls_audio_" + uniqueId;

                int pipeBuf = 4 * 1024 * 1024;
                _videoPipe = new NamedPipeServerStream(videoPipeName, PipeDirection.Out, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, pipeBuf, pipeBuf);
                _audioPipe = new NamedPipeServerStream(audioPipeName, PipeDirection.Out, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 192000, 192000);

                string ffmpegPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
                if (!File.Exists(ffmpegPath)) ffmpegPath = "ffmpeg.exe";

                string m3u8Path = Path.Combine(_hlsDir, "stream.m3u8");
                string segPattern = Path.Combine(_hlsDir, "seg_%05d.ts");

                _hwErrorSeen = false;
                _sessionStartUtc = DateTime.UtcNow;
                var lease = HardwareEncoderManager.AcquireForStream("HLS Stream", _forceCpuFallback);
                _encoderLease = lease;
                string encArgs = HardwareEncoderManager.BuildStreamingH264Args(4500, 9000, fps, highProfile: false, cpuPreset: "ultrafast", encoderOverride: lease.Encoder);
                string args =
                    $"-hide_banner -loglevel warning " +
                    $"-probesize 32 -analyzeduration 0 -thread_queue_size 1024 -f rawvideo -pix_fmt uyvy422 -s {width}x{height} -r {fps} -i \"\\\\.\\pipe\\{videoPipeName}\" " +
                    $"-probesize 32 -analyzeduration 0 -thread_queue_size 1024 -f s16le -ar 48000 -ac 2 -i \"\\\\.\\pipe\\{audioPipeName}\" " +
                    encArgs +
                    $"-c:a aac -b:a 128k -ar 48000 " +
                    $"-f hls -hls_time 1 -hls_list_size 5 -hls_flags delete_segments+omit_endlist+independent_segments " +
                    $"-hls_segment_filename \"{segPattern}\" \"{m3u8Path}\"";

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
                    if (e.Data.Contains("Error", StringComparison.OrdinalIgnoreCase))
                    {
                        LastError = e.Data;
                        OnLog?.Invoke($"[HLS] {e.Data}");
                    }
                };
                _ffmpegProcess.Exited += (_, __) =>
                {
                    int code = -1;
                    try { code = _ffmpegProcess?.ExitCode ?? -1; } catch { }
                    bool earlyHwFail = !_manualStop && code != 0 && lease.IsHardware && !_forceCpuFallback &&
                                       (_hwErrorSeen || (DateTime.UtcNow - _sessionStartUtc).TotalSeconds < 6.0);
                    if (earlyHwFail)
                        HardwareEncoderManager.NotifyHardwareEncoderFailure("HLS Stream", lease.Encoder, _hwErrorSeen ? "NVENC/HW encoder error" : $"early exit code {code}");
                    lease.Dispose();

                    if (earlyHwFail)
                    {
                        _forceCpuFallback = true;
                        Stop();
                        _manualStop = false;
                        Task.Run(() => StartInternal(Port, _lastWidth, _lastHeight, _fps));
                        return;
                    }

                    if (!_manualStop) Stop();
                };

                _ffmpegProcess.Start();
                _ffmpegProcess.BeginErrorReadLine();
                IsStreaming = true;
                OnStateChanged?.Invoke(true);
                OnLog?.Invoke($"[HLS] Browser/HLS Stream started on port {Port} (/stream.m3u8)");

                var vConnTask = _videoPipe.WaitForConnectionAsync(ct);
                var aConnTask = _audioPipe.WaitForConnectionAsync(ct);

                Task.Run(async () =>
                {
                    try
                    {
                        await vConnTask;
                        // Feed probe frames until audioPipe connects so FFmpeg never stalls probing input 0
                        byte[] probeFrame = _latestVideoFrame ?? CreateBlackUyvy1080();
                        while (!ct.IsCancellationRequested && !_pipesReady)
                        {
                            await _videoPipe.WriteAsync(probeFrame, 0, probeFrame.Length, ct);
                            if (!_pipesReady) await Task.Delay(20, ct);
                        }

                        while (!ct.IsCancellationRequested)
                        {
                            if (_videoQueue.TryTake(out byte[]? frame, 100, ct))
                                await _videoPipe.WriteAsync(frame, 0, frame.Length, ct);
                        }
                    }
                    catch { }
                }, ct);

                Task.Run(async () =>
                {
                    try
                    {
                        await aConnTask;
                        while (_videoQueue.TryTake(out _)) { }
                        while (_audioQueue.TryTake(out _)) { }
                        lock (_syncLock)
                        {
                            _totalAudioBytes = 0;
                            _totalVideoFrames = 0;
                            _pipesReady = true;
                        }
                        while (!ct.IsCancellationRequested)
                        {
                            if (_audioQueue.TryTake(out byte[]? aud, 100, ct))
                                await _audioPipe.WriteAsync(aud, 0, aud.Length, ct);
                        }
                    }
                    catch { }
                }, ct);

                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                OnLog?.Invoke($"[HLS] Start failed: {ex.Message}");
                Stop();
                return false;
            }
        }

        private async Task ServeHttpLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _listener != null)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync(ct);
                    _ = Task.Run(() => HandleClientAsync(client), ct);
                }
                catch { break; }
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            try
            {
                using (client)
                {
                    client.NoDelay = true;
                    using var stream = client.GetStream();
                    stream.ReadTimeout = 5000;
                    stream.WriteTimeout = 10000;

                    using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                    string? requestLine = await reader.ReadLineAsync();
                    if (string.IsNullOrWhiteSpace(requestLine)) return;

                    // Drain remaining HTTP headers
                    while (true)
                    {
                        string? hdr = await reader.ReadLineAsync();
                        if (string.IsNullOrEmpty(hdr)) break;
                    }

                    string[] parts = requestLine.Split(' ');
                    string method = parts.Length > 0 ? parts[0].ToUpperInvariant() : "GET";
                    string rawTarget = parts.Length > 1 ? parts[1] : "/";
                    int qIdx = rawTarget.IndexOf('?');
                    string path = qIdx >= 0 ? rawTarget.Substring(0, qIdx) : rawTarget;

                    byte[] body;
                    string contentType;
                    int statusCode = 200;
                    string statusText = "OK";

                    if (path == "/" || path == "/index.html")
                    {
                        body = Encoding.UTF8.GetBytes(BuildPlayerHtml());
                        contentType = "text/html; charset=utf-8";
                    }
                    else
                    {
                        string fileName = Path.GetFileName(path.TrimStart('/'));
                        string fullPath = Path.Combine(_hlsDir, fileName);
                        if (string.IsNullOrEmpty(fileName) || !File.Exists(fullPath))
                        {
                            statusCode = 404;
                            statusText = "Not Found";
                            body = Encoding.ASCII.GetBytes("Not Found");
                            contentType = "text/plain";
                        }
                        else
                        {
                            contentType = fileName.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)
                                ? "application/vnd.apple.mpegurl"
                                : "video/mp2t";
                            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                            body = new byte[fs.Length];
                            int read = 0;
                            while (read < body.Length)
                            {
                                int n = fs.Read(body, read, body.Length - read);
                                if (n <= 0) break;
                                read += n;
                            }
                        }
                    }

                    string headers =
                        $"HTTP/1.1 {statusCode} {statusText}\r\n" +
                        $"Content-Type: {contentType}\r\n" +
                        $"Content-Length: {body.Length}\r\n" +
                        $"Access-Control-Allow-Origin: *\r\n" +
                        $"Cache-Control: no-cache, no-store\r\n" +
                        $"Accept-Ranges: bytes\r\n" +
                        $"Connection: close\r\n\r\n";

                    byte[] hdrBytes = Encoding.ASCII.GetBytes(headers);
                    await stream.WriteAsync(hdrBytes, 0, hdrBytes.Length);
                    if (method != "HEAD" && body.Length > 0)
                        await stream.WriteAsync(body, 0, body.Length);
                    await stream.FlushAsync();
                }
            }
            catch { }
        }

        private static string BuildPlayerHtml() => @"<!DOCTYPE html>
<html>
<head>
<meta charset=""utf-8"">
<meta name=""viewport"" content=""width=device-width,initial-scale=1"">
<title>DeckLink Switcher — Live PGM Stream</title>
<script src=""https://cdn.jsdelivr.net/npm/hls.js@latest""></script>
<style>
  body { margin:0; background:#090d16; color:#e2e8f0; font-family:Segoe UI,Arial,sans-serif; display:flex; flex-direction:column; align-items:center; justify-content:center; min-height:100vh; }
  h2 { margin:12px 0 8px; font-size:16px; letter-spacing:1px; color:#38bdf8; }
  video { width:92vw; max-width:1280px; aspect-ratio:16/9; background:#000; border:1px solid #1e293b; border-radius:8px; }
  .hint { margin:8px 0 14px; font-size:12px; color:#94a3b8; }
</style>
</head>
<body>
  <h2>DECKLINK SWITCHER — LIVE PGM</h2>
  <video id=""v"" controls autoplay muted playsinline></video>
  <div class=""hint"">VLC / Smart TV URL: <code id=""u""></code></div>
  <script>
    const src = location.origin + '/stream.m3u8';
    document.getElementById('u').textContent = src;
    const v = document.getElementById('v');
    if (window.Hls && Hls.isSupported()) {
      const hls = new Hls({ lowLatencyMode: true, backBufferLength: 10 });
      hls.loadSource(src); hls.attachMedia(v);
    } else if (v.canPlayType('application/vnd.apple.mpegurl')) {
      v.src = src;
    }
  </script>
</body>
</html>";

        private static byte[] CreateBlackUyvy1080()
        {
            byte[] buf = new byte[1920 * 1080 * 2];
            for (int i = 0; i < buf.Length; i += 4)
            {
                buf[i] = 128;
                buf[i + 1] = 16;
                buf[i + 2] = 128;
                buf[i + 3] = 16;
            }
            return buf;
        }

        private byte[][]? _videoRing;
        private int _videoRingIdx;
        public long DroppedFrames => Interlocked.Read(ref _droppedFrames);
        private long _droppedFrames;

        public void PushFrame(byte[] audioBytes, byte[] uyvyBytes)
        {
            if (!IsStreaming || !_pipesReady) return;

            byte[]? frameCopy = null;
            const int expectedLen = 1920 * 1080 * 2;
            if (uyvyBytes != null && uyvyBytes.Length >= expectedLen)
            {
                if (_videoRing == null)
                    _videoRing = new[] { new byte[expectedLen], new byte[expectedLen], new byte[expectedLen], new byte[expectedLen] };
                frameCopy = _videoRing[_videoRingIdx++ & 3];
                Buffer.BlockCopy(uyvyBytes, 0, frameCopy, 0, expectedLen);
                _latestVideoFrame = frameCopy;
            }

            if (audioBytes == null || audioBytes.Length == 0) return;

            lock (_syncLock)
            {
                if (!_pipesReady) return;
                byte[]? vFrame = frameCopy ?? _latestVideoFrame;
                if (vFrame == null) return; // Wait until first video frame arrives so A/V start at t=0 together

                // Avoid unbounded drift if FFmpeg stalls temporarily
                if (_audioQueue.Count >= 120 || _videoQueue.Count >= 20)
                {
                    Interlocked.Increment(ref _droppedFrames);
                    return;
                }

                if (_audioQueue.TryAdd(audioBytes))
                {
                    _totalAudioBytes += audioBytes.Length;
                    // 48 kHz * 2 ch * 2 bytes = 192,000 bytes/sec
                    long targetVideoFrames = (_totalAudioBytes * _fps) / 192000;
                    while (_totalVideoFrames < targetVideoFrames)
                    {
                        if (!_videoQueue.TryAdd(vFrame)) break;
                        _totalVideoFrames++;
                    }
                }
            }
        }

        public void Stop()
        {
            _manualStop = true;
            _pipesReady = false;
            IsStreaming = false;
            try { _cts?.Cancel(); } catch { }
            try { _listener?.Stop(); } catch { }
            _listener = null;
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

        public void Dispose()
        {
            Stop();
            try { if (Directory.Exists(_hlsDir)) Directory.Delete(_hlsDir, true); } catch { }
        }
    }
}

