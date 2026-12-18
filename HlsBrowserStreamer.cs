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
            if (IsStreaming) return true;

            Port = port > 0 ? port : 25100;
            LastError = "";
            _manualStop = false;
            _latestVideoFrame = null;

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

                string args =
                    $"-hide_banner -loglevel warning " +
                    $"-f rawvideo -pix_fmt uyvy422 -s {width}x{height} -r {fps} -i \"\\\\.\\pipe\\{videoPipeName}\" " +
                    $"-f s16le -ar 48000 -ac 2 -i \"\\\\.\\pipe\\{audioPipeName}\" " +
                    $"-c:v libx264 -preset ultrafast -tune zerolatency -profile:v main -level 4.1 -pix_fmt yuv420p " +
                    $"-b:v 4500k -g {fps} -keyint_min {fps} -sc_threshold 0 " +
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
                    if (!string.IsNullOrWhiteSpace(e.Data) && e.Data.Contains("Error", StringComparison.OrdinalIgnoreCase))
                    {
                        LastError = e.Data;
                        OnLog?.Invoke($"[HLS] {e.Data}");
                    }
                };
                _ffmpegProcess.Exited += (_, __) =>
                {
                    if (!_manualStop) Stop();
                };

                _ffmpegProcess.Start();
                _ffmpegProcess.BeginErrorReadLine();
                IsStreaming = true;
                OnStateChanged?.Invoke(true);
                OnLog?.Invoke($"[HLS] Browser/HLS Stream started on port {Port} (/stream.m3u8)");

                Task.Run(async () =>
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

                Task.Run(async () =>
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

                Task.Run(async () =>
                {
                    var sw = Stopwatch.StartNew();
                    long idx = 0;
                    double frameMs = 1000.0 / fps;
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

        public void PushFrame(byte[] audioBytes, byte[] uyvyBytes)
        {
            if (!IsStreaming) return;
            if (uyvyBytes != null && uyvyBytes.Length >= 1920 * 1080 * 2)
            {
                byte[] copy = new byte[1920 * 1080 * 2];
                Buffer.BlockCopy(uyvyBytes, 0, copy, 0, copy.Length);
                _latestVideoFrame = copy;
            }
            if (audioBytes != null && audioBytes.Length > 0 && _audioQueue.Count < 180)
            {
                _audioQueue.TryAdd(audioBytes);
            }
        }

        public void Stop()
        {
            _manualStop = true;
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
            OnStateChanged?.Invoke(false);
        }

        public void Dispose()
        {
            Stop();
            try { if (Directory.Exists(_hlsDir)) Directory.Delete(_hlsDir, true); } catch { }
        }
    }
}

