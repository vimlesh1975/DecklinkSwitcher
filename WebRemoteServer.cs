using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DecklinkSwitcher
{
    public sealed class WebRemoteServer : IDisposable
    {
        private TcpListener? _listener;
        private CancellationTokenSource? _cts;
        private Task? _acceptTask;
        private X509Certificate2? _serverCert;
        private readonly object _frameLock = new();
        private readonly byte[] _pgmBgra480 = new byte[480 * 270 * 4];
        private volatile bool _hasFrame = false;

        private readonly object _audioLock = new();
        private readonly List<(long Seq, byte[] Pcm)> _audioChunks = new();
        private long _audioSeq = 0;
        public volatile int AudioLevelL;
        public volatile int AudioLevelR;

        public Func<string>? GetStateJson { get; set; }
        public Func<int, bool>? SwitchSourceByNumber { get; set; }
        public Func<int, int, bool>? MoveSourceByNumbers { get; set; }
        public Func<bool>? TriggerTake { get; set; }
        public Func<string?, int?, bool>? TriggerAuto { get; set; }
        public Func<string?, bool>? ToggleFtb { get; set; }
        public Func<string?, int?, string?, string>? HandleTransitionCommand { get; set; }
        public Action<string>? ToggleOverlay { get; set; }
        public Action<string>? ToggleOutput { get; set; }
        public Func<string, bool>? TogglePcVoice { get; set; }
        public Action<string>? ExecuteVoiceAction { get; set; }
        public Func<string>? GetLocalCgPagesJson { get; set; }
        public Func<string, string, string>? ToggleLocalCgPage { get; set; }
        public Func<string, string, int, string, string>? ControlLocalCgRow { get; set; }
        public Func<string, string, string, string>? UpdateLocalCgText { get; set; }
        public Func<string>? GetAudioMixerJson { get; set; }
        public Func<string, double?, string?, string>? HandleAudioCommand { get; set; }
        public Func<string>? GetSlidesJson { get; set; }
        public Func<string, string, int, string>? HandleSlideCommand { get; set; }
        public Func<string, int, bool, Task<byte[]?>>? GetSlideImageAsync { get; set; }
        public Func<byte[]?>? CaptureCompositePgm480 { get; set; }
        public Action<string>? OnLog { get; set; }
        private long _lastCompositeCaptureTick = 0;

        public bool IsRunning => _listener != null && _cts != null && !_cts.IsCancellationRequested;
        public int Port { get; private set; } = 25000;

        public void Start(int port)
        {
            Stop();
            Port = Math.Clamp(port, 1024, 65535);
            try { _serverCert = GetOrCreateSelfSignedCert(); }
            catch (Exception ex) { OnLog?.Invoke($"[WebRemote] HTTPS cert init warning (HTTP still active): {ex.Message}"); _serverCert = null; }
            _cts = new CancellationTokenSource();
            _listener = new TcpListener(IPAddress.Any, Port);
            _listener.Start();
            var ct = _cts.Token;
            _acceptTask = Task.Run(() => AcceptLoopAsync(ct), ct);
            OnLog?.Invoke($"[WebRemote] Started on port {Port} ({(_serverCert != null ? "HTTP + HTTPS" : "HTTP")})");
        }

        public void Stop()
        {
            try { _cts?.Cancel(); } catch { }
            try { _listener?.Stop(); } catch { }
            _listener = null;
            _cts?.Dispose();
            _cts = null;
            _acceptTask = null;
            try { _serverCert?.Dispose(); } catch { }
            _serverCert = null;
        }

        private static X509Certificate2 GetOrCreateSelfSignedCert()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DecklinkSwitcher");
            Directory.CreateDirectory(dir);
            string pfxPath = Path.Combine(dir, "webremote.pfx");
            const string pfxPass = "decklink";

            if (File.Exists(pfxPath))
            {
                try
                {
                    var existing = X509CertificateLoader.LoadPkcs12FromFile(pfxPath, pfxPass, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
                    if (existing.NotAfter.ToUniversalTime() > DateTime.UtcNow.AddDays(7))
                        return existing;
                    existing.Dispose();
                }
                catch { }
            }

            using var rsa = RSA.Create(2048);
            var req = new CertificateRequest("CN=DecklinkSwitcher WebRemote", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
            req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
            req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));

            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName("localhost");
            if (!string.IsNullOrWhiteSpace(Environment.MachineName))
                san.AddDnsName(Environment.MachineName);
            san.AddIpAddress(IPAddress.Loopback);
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                            san.AddIpAddress(ua.Address);
                    }
                }
            }
            catch { }
            req.CertificateExtensions.Add(san.Build());

            using var created = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
            byte[] pfxBytes = created.Export(X509ContentType.Pfx, pfxPass);
            File.WriteAllBytes(pfxPath, pfxBytes);
            return X509CertificateLoader.LoadPkcs12(pfxBytes, pfxPass, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
        }

        public void UpdatePgmFrame(byte[] bgra480)
        {
            if (!IsRunning || bgra480 == null || bgra480.Length < _pgmBgra480.Length) return;
            lock (_frameLock)
            {
                Buffer.BlockCopy(bgra480, 0, _pgmBgra480, 0, _pgmBgra480.Length);
                _hasFrame = true;
            }
        }

        public void PushPgmAudio(IntPtr pcmInt16Ptr, int totalSamples, int volL, int volR)
        {
            if (!IsRunning || pcmInt16Ptr == IntPtr.Zero || totalSamples <= 0) return;
            AudioLevelL = volL;
            AudioLevelR = volR;
            byte[] bytes = new byte[totalSamples * 2];
            Marshal.Copy(pcmInt16Ptr, bytes, 0, bytes.Length);
            lock (_audioLock)
            {
                _audioSeq++;
                _audioChunks.Add((_audioSeq, bytes));
                while (_audioChunks.Count > 50)
                    _audioChunks.RemoveAt(0);
            }
        }

        private (long LatestSeq, byte[] PcmBytes) GetAudioSince(long sinceSeq)
        {
            lock (_audioLock)
            {
                long latest = _audioSeq;
                if (_audioChunks.Count == 0 || sinceSeq >= latest)
                    return (latest, Array.Empty<byte>());

                // If client is new or fell > ~240ms behind, only send recent ~120ms to keep latency low
                var selected = sinceSeq <= 0 || (latest - sinceSeq) > 10
                    ? _audioChunks.Skip(Math.Max(0, _audioChunks.Count - 3)).ToList()
                    : _audioChunks.Where(c => c.Seq > sinceSeq).ToList();

                if (selected.Count == 0) return (latest, Array.Empty<byte>());
                int totalLen = selected.Sum(c => c.Pcm.Length);
                byte[] combined = new byte[totalLen];
                int offset = 0;
                foreach (var c in selected)
                {
                    Buffer.BlockCopy(c.Pcm, 0, combined, offset, c.Pcm.Length);
                    offset += c.Pcm.Length;
                }
                return (latest, combined);
            }
        }

        public static List<string> GetLanUrls(int port)
        {
            var urls = new List<string>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var ipProps = ni.GetIPProperties();
                    foreach (var ua in ipProps.UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                        {
                            urls.Add($"https://{ua.Address}:{port}/");
                        }
                    }
                }
            }
            catch { }
            if (urls.Count == 0)
                urls.Add($"https://localhost:{port}/");
            return urls;
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _listener != null)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                    _ = Task.Run(() => HandleClientAsync(client, ct), ct);
                }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch { }
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 5000;
                    client.SendTimeout = 5000;
                    Stream stream = client.GetStream();
                    if (_serverCert != null)
                    {
                        byte[] peekBuf = new byte[1];
                        int peeked = await client.Client.ReceiveAsync(peekBuf, SocketFlags.Peek, ct).ConfigureAwait(false);
                        if (peeked == 1 && peekBuf[0] == 0x16)
                        {
                            var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
                            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                            {
                                ServerCertificate = _serverCert,
                                ClientCertificateRequired = false,
                                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
                            }, ct).ConfigureAwait(false);
                            stream = ssl;
                        }
                    }
                    await using var _ = stream;
                    using var reader = new StreamReader(stream, Encoding.Latin1, false, 4096, leaveOpen: true);

                    string? requestLine = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(requestLine)) return;

                    // Drain headers and capture Content-Length
                    string? line;
                    int contentLength = 0;
                    while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync(ct).ConfigureAwait(false)))
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        {
                            int.TryParse(line.Substring(15).Trim(), out contentLength);
                        }
                    }

                    string body = "";
                    if (contentLength > 0 && contentLength <= 65536)
                    {
                        char[] buf = new char[contentLength];
                        int readTotal = 0;
                        while (readTotal < contentLength)
                        {
                            int r = await reader.ReadAsync(buf, readTotal, contentLength - readTotal).ConfigureAwait(false);
                            if (r <= 0) break;
                            readTotal += r;
                        }
                        byte[] rawBytes = Encoding.Latin1.GetBytes(buf, 0, readTotal);
                        body = Encoding.UTF8.GetString(rawBytes);
                    }

                    var parts = requestLine.Split(' ');
                    if (parts.Length < 2) return;
                    string method = parts[0].ToUpperInvariant();
                    string rawTarget = parts[1];

                    string path = rawTarget;
                    string query = "";
                    int qIdx = rawTarget.IndexOf('?');
                    if (qIdx >= 0)
                    {
                        path = rawTarget.Substring(0, qIdx);
                        query = rawTarget.Substring(qIdx + 1);
                    }

                    if (path == "/" || path == "/index.html")
                    {
                        await SendResponseAsync(stream, "200 OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(HtmlPage), ct).ConfigureAwait(false);
                    }
                    else if (path == "/captions")
                    {
                        await SendResponseAsync(stream, "200 OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(CaptionsHtmlPage), ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/captions")
                    {
                        string text = !string.IsNullOrWhiteSpace(body) ? body : ParseQueryString(query, "text");
                        bool isFinal = ParseQueryString(query, "final") == "1";
                        if (ParseQueryString(query, "clear") == "1")
                        {
                            MainWindow.CaptionsEngine.ClearNow();
                        }
                        else if (!string.IsNullOrWhiteSpace(text))
                        {
                            MainWindow.CaptionsEngine.PushExternalCaption(text, isFinal);
                        }
                        await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"ok\":true}"), ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/state")
                    {
                        string json = GetStateJson?.Invoke() ?? "{}";
                        await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json), ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/pgm.jpg")
                    {
                        byte[] jpg = EncodePgmJpeg();
                        await SendResponseAsync(stream, "200 OK", "image/jpeg", jpg, ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/audio")
                    {
                        long since = long.TryParse(ParseQueryString(query, "since"), out long s) ? s : 0;
                        var (latestSeq, pcm) = GetAudioSince(since);
                        await SendResponseAsync(stream, "200 OK", "application/octet-stream", pcm, ct, $"X-Audio-Seq: {latestSeq}\r\nAccess-Control-Expose-Headers: X-Audio-Seq\r\n").ConfigureAwait(false);
                    }
                    else if (path == "/api/switch" && (method == "POST" || method == "GET"))
                    {
                        int num = ParseQueryInt(query, "num", -1);
                        bool ok = num > 0 && (SwitchSourceByNumber?.Invoke(num) ?? false);
                        string resp = ok ? "{\"ok\":true}" : "{\"ok\":false}";
                        await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(resp), ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/reorder" && (method == "POST" || method == "GET"))
                    {
                        int fromNum = ParseQueryInt(query, "from", -1);
                        int toNum = ParseQueryInt(query, "to", -1);
                        bool ok = fromNum > 0 && toNum > 0 && (MoveSourceByNumbers?.Invoke(fromNum, toNum) ?? false);
                        string resp = ok ? "{\"ok\":true}" : "{\"ok\":false}";
                        await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(resp), ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/overlay" && (method == "POST" || method == "GET"))
                    {
                        string target = ParseQueryString(query, "target");
                        if (!string.IsNullOrEmpty(target))
                            ToggleOverlay?.Invoke(target);
                        await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"ok\":true}"), ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/teleprompter")
                    {
                        if (method == "POST")
                        {
                            string act = ParseQueryString(query, "act").ToLowerInvariant();
                            if (act == "toggle") TeleprompterState.IsPlaying = !TeleprompterState.IsPlaying;
                            else if (act == "play") TeleprompterState.IsPlaying = true;
                            else if (act == "pause") TeleprompterState.IsPlaying = false;
                            else if (act == "top") TeleprompterState.TriggerResetToTop();
                            else if (act == "mirror") TeleprompterState.MirrorHorizontal = !TeleprompterState.MirrorHorizontal;
                            else if (act == "pgm") TeleprompterState.ShowOnPgm = !TeleprompterState.ShowOnPgm;
                            else if (act == "align")
                            {
                                string v = ParseQueryString(query, "val");
                                if (!string.IsNullOrWhiteSpace(v)) TeleprompterState.TextAlignment = v;
                                else TeleprompterState.TextAlignment = TeleprompterState.TextAlignment == "Center" ? "Left" : (TeleprompterState.TextAlignment == "Left" ? "Right" : "Center");
                            }
                            else if (act == "speed")
                            {
                                double delta = double.TryParse(ParseQueryString(query, "delta"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : 0;
                                TeleprompterState.SpeedPx += delta;
                            }
                            else if (act == "font")
                            {
                                double delta = double.TryParse(ParseQueryString(query, "delta"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : 0;
                                TeleprompterState.FontSizePx += delta;
                            }
                        }
                        await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(TeleprompterState.ToJson()), ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/output" && (method == "POST" || method == "GET"))
                    {
                        string target = ParseQueryString(query, "target");
                        if (!string.IsNullOrEmpty(target))
                            ToggleOutput?.Invoke(target);
                        await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"ok\":true}"), ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/slides")
                    {
                        string json;
                        if (method == "POST")
                        {
                            string id = ParseQueryString(query, "id");
                            string act = ParseQueryString(query, "act").ToLowerInvariant();
                            int idx = ParseQueryInt(query, "index", 0);
                            json = HandleSlideCommand?.Invoke(id, act, idx) ?? "{\"decks\":[]}";
                        }
                        else
                        {
                            json = GetSlidesJson?.Invoke() ?? "{\"decks\":[]}";
                        }
                        await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json), ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/slides/img")
                    {
                        string id = ParseQueryString(query, "id");
                        int idx = ParseQueryInt(query, "index", 0);
                        bool thumb = ParseQueryInt(query, "thumb", 0) != 0;
                        byte[]? jpg = GetSlideImageAsync != null ? await GetSlideImageAsync(id, idx, thumb).ConfigureAwait(false) : null;
                        if (jpg != null && jpg.Length > 0)
                            await SendResponseAsync(stream, "200 OK", "image/jpeg", jpg, ct).ConfigureAwait(false);
                        else
                            await SendResponseAsync(stream, "404 Not Found", "text/plain", Encoding.UTF8.GetBytes("No slide image"), ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/voice" && (method == "POST" || method == "GET"))
                    {
                        string action = ParseQueryString(query, "action").ToLowerInvariant();
                        string cmd = ParseQueryString(query, "cmd");
                        if (!string.IsNullOrEmpty(cmd))
                        {
                            ExecuteVoiceAction?.Invoke(cmd);
                            await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"ok\":true}"), ct).ConfigureAwait(false);
                        }
                        else
                        {
                            bool isOn = TogglePcVoice?.Invoke(string.IsNullOrEmpty(action) ? "toggle" : action) ?? false;
                            string resp = $"{{\"ok\":true,\"pcVoiceOn\":{(isOn ? "true" : "false")}}}";
                            await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(resp), ct).ConfigureAwait(false);
                        }
                    }
                    else if (path == "/api/localcg/pages")
                    {
                        string resp = GetLocalCgPagesJson?.Invoke() ?? "{\"ok\":false}";
                        await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(resp), ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/localcg/toggle" && (method == "POST" || method == "GET"))
                    {
                        string pageRef = ParseQueryString(query, "page");
                        string state = ParseQueryString(query, "state");
                        string resp = ToggleLocalCgPage?.Invoke(pageRef, state) ?? "{\"ok\":false}";
                        await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(resp), ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/localcg/row" && (method == "POST" || method == "GET"))
                    {
                        string pageRef = ParseQueryString(query, "page");
                        string act = ParseQueryString(query, "action");
                        int idx = ParseQueryInt(query, "index", -1);
                        string name = ParseQueryString(query, "name");
                        string resp = ControlLocalCgRow?.Invoke(pageRef, act, idx, name) ?? "{\"ok\":false}";
                        await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(resp), ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/localcg/text" && method == "POST")
                    {
                        string pageRef = ParseQueryString(query, "page");
                        string elId = ParseQueryString(query, "el");
                        string text = body;
                        try
                        {
                            using var doc = System.Text.Json.JsonDocument.Parse(body);
                            var root = doc.RootElement;
                            if (root.TryGetProperty("page", out var pEl)) pageRef = pEl.GetString() ?? pageRef;
                            if (root.TryGetProperty("el", out var eEl)) elId = eEl.GetString() ?? elId;
                            if (root.TryGetProperty("text", out var tEl)) text = tEl.GetString() ?? "";
                        }
                        catch { }
                        string resp = UpdateLocalCgText?.Invoke(pageRef, elId, text) ?? "{\"ok\":false}";
                        await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(resp), ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/audiomixer")
                    {
                        if (method == "POST")
                        {
                            string key = ParseQueryString(query, "key");
                            string gainStr = ParseQueryString(query, "gain");
                            string stStr = ParseQueryString(query, "state");
                            double? gainVal = double.TryParse(gainStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double gv) ? gv : (double?)null;
                            HandleAudioCommand?.Invoke(key, gainVal, stStr);
                        }
                        string resp = GetAudioMixerJson?.Invoke() ?? "{\"ok\":false,\"channels\":[]}";
                        await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(resp), ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/telestrator/stroke" && method == "POST")
                    {
                        bool ok = TryAddTelestratorStrokeJson(body);
                        await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(ok ? "{\"ok\":true}" : "{\"ok\":false}"), ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/telestrator/action" && (method == "POST" || method == "GET"))
                    {
                        string act = ParseQueryString(query, "act").ToLowerInvariant();
                        bool resultOn = MainWindow.Telestrator.IsEnabled;
                        if (act == "undo") MainWindow.Telestrator.Undo();
                        else if (act == "clear") MainWindow.Telestrator.Clear();
                        else if (act == "toggle" || act == "on" || act == "off")
                        {
                            resultOn = act == "on" ? true : (act == "off" ? false : !MainWindow.Telestrator.IsEnabled);
                            bool next = resultOn;
                            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                            {
                                (System.Windows.Application.Current?.MainWindow as MainWindow)?.SetTelestratorActiveState(next);
                            });
                        }
                        string resp = $"{{\"ok\":true,\"on\":{(resultOn ? "true" : "false")}}}";
                        await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(resp), ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/telestrator/spotlight" && (method == "POST" || method == "GET"))
                    {
                        int modeInt = ParseQueryInt(query, "mode", 0);
                        float x = float.TryParse(ParseQueryString(query, "x"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float px) ? px : 0.5f;
                        float y = float.TryParse(ParseQueryString(query, "y"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float py) ? py : 0.5f;
                        bool pressed = ParseQueryInt(query, "pressed", 0) == 1;
                        var sMode = Enum.IsDefined(typeof(SpotlightZoomMode), modeInt) ? (SpotlightZoomMode)modeInt : SpotlightZoomMode.Off;
                        ProgramCompositor.SetSpotlightTarget(sMode, x, y, pressed);
                        await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"ok\":true}"), ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/take" && (method == "POST" || method == "GET"))
                    {
                        bool ok = TriggerTake?.Invoke() ?? false;
                        await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(ok ? "{\"ok\":true}" : "{\"ok\":false}"), ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/auto" && (method == "POST" || method == "GET"))
                    {
                        string trType = ParseQueryString(query, "type");
                        int durMs = ParseQueryInt(query, "durationMs", -1);
                        if (durMs < 0 && double.TryParse(ParseQueryString(query, "duration"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double dSec) && dSec > 0)
                            durMs = (int)Math.Round(dSec * 1000.0);
                        bool ok = TriggerAuto?.Invoke(string.IsNullOrWhiteSpace(trType) ? null : trType, durMs > 0 ? durMs : null) ?? false;
                        await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(ok ? "{\"ok\":true}" : "{\"ok\":false}"), ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/ftb" && (method == "POST" || method == "GET"))
                    {
                        string st = ParseQueryString(query, "state").ToLowerInvariant();
                        bool ftbOn = ToggleFtb?.Invoke(string.IsNullOrWhiteSpace(st) ? "toggle" : st) ?? ProgramCompositor.IsFtbActive;
                        string resp = $"{{\"ok\":true,\"ftb\":{(ftbOn ? "true" : "false")}}}";
                        await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(resp), ct).ConfigureAwait(false);
                    }
                    else if (path == "/api/transition" && (method == "POST" || method == "GET"))
                    {
                        string trType = ParseQueryString(query, "type");
                        int durMs = ParseQueryInt(query, "durationMs", -1);
                        if (durMs < 0 && double.TryParse(ParseQueryString(query, "duration"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double dSec) && dSec > 0)
                            durMs = (int)Math.Round(dSec * 1000.0);
                        string pvw = ParseQueryString(query, "pvw").ToLowerInvariant();
                        string resp = HandleTransitionCommand?.Invoke(
                            string.IsNullOrWhiteSpace(trType) ? null : trType,
                            durMs > 0 ? durMs : null,
                            string.IsNullOrWhiteSpace(pvw) ? null : pvw) ?? "{\"ok\":false}";
                        await SendResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(resp), ct).ConfigureAwait(false);
                    }
                    else
                    {
                        await SendResponseAsync(stream, "404 Not Found", "text/plain", Encoding.ASCII.GetBytes("Not Found"), ct).ConfigureAwait(false);
                    }
                }
                catch { }
            }
        }

        private static bool TryAddTelestratorStrokeJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return false;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                var root = doc.RootElement;
                int toolInt = root.TryGetProperty("tool", out var tEl) && tEl.TryGetInt32(out int ti) ? ti : 0;
                string color = root.TryGetProperty("color", out var cEl) ? (cEl.GetString() ?? "#FF2D2D") : "#FF2D2D";
                float width = root.TryGetProperty("width", out var wEl) && wEl.TryGetDouble(out double wd) ? (float)wd : 8f;
                double fade = root.TryGetProperty("fade", out var fEl) && fEl.TryGetDouble(out double fd) ? fd : 4.0;

                var pts = new System.Collections.Generic.List<(float X, float Y)>();
                if (root.TryGetProperty("pts", out var ptsEl) && ptsEl.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    foreach (var p in ptsEl.EnumerateArray())
                    {
                        if (p.ValueKind == System.Text.Json.JsonValueKind.Array && p.GetArrayLength() >= 2)
                        {
                            float x = Math.Clamp((float)p[0].GetDouble(), 0f, 1f);
                            float y = Math.Clamp((float)p[1].GetDouble(), 0f, 1f);
                            pts.Add((x, y));
                        }
                    }
                }
                if (pts.Count == 0) return false;

                if (!MainWindow.Telestrator.IsEnabled)
                {
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                    {
                        (System.Windows.Application.Current?.MainWindow as MainWindow)?.SetTelestratorActiveState(true);
                    });
                }

                MainWindow.Telestrator.AddStroke(new TelestratorStroke
                {
                    Tool = Enum.IsDefined(typeof(TelestratorTool), toolInt) ? (TelestratorTool)toolInt : TelestratorTool.Pen,
                    ColorHex = color,
                    Thickness = Math.Clamp(width, 2f, 40f),
                    FadeSeconds = Math.Clamp(fade, 0.0, 60.0),
                    Points = pts
                });
                return true;
            }
            catch { return false; }
        }

        private byte[] EncodePgmJpeg()
        {
            long now = Environment.TickCount64;
            if (CaptureCompositePgm480 != null && now - Interlocked.Read(ref _lastCompositeCaptureTick) >= 120)
            {
                Interlocked.Exchange(ref _lastCompositeCaptureTick, now);
                try
                {
                    var captured = CaptureCompositePgm480();
                    if (captured != null && captured.Length >= _pgmBgra480.Length)
                    {
                        lock (_frameLock)
                        {
                            Buffer.BlockCopy(captured, 0, _pgmBgra480, 0, _pgmBgra480.Length);
                            _hasFrame = true;
                        }
                    }
                }
                catch { }
            }

            byte[] local = new byte[480 * 270 * 4];
            lock (_frameLock)
            {
                if (_hasFrame)
                    Buffer.BlockCopy(_pgmBgra480, 0, local, 0, local.Length);
            }

            using var bmp = new Bitmap(480, 270, PixelFormat.Format32bppArgb);
            var rect = new Rectangle(0, 0, 480, 270);
            var data = bmp.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                Marshal.Copy(local, 0, data.Scan0, local.Length);
            }
            finally
            {
                bmp.UnlockBits(data);
            }

            using var ms = new MemoryStream();
            var jpgEncoder = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
            if (jpgEncoder != null)
            {
                using var ep = new EncoderParameters(1);
                ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 70L);
                bmp.Save(ms, jpgEncoder, ep);
            }
            else
            {
                bmp.Save(ms, ImageFormat.Jpeg);
            }
            return ms.ToArray();
        }

        private static async Task SendResponseAsync(Stream stream, string status, string contentType, byte[] body, CancellationToken ct, string extraHeaders = "")
        {
            string headers =
                $"HTTP/1.1 {status}\r\n" +
                $"Content-Type: {contentType}\r\n" +
                $"Content-Length: {body.Length}\r\n" +
                "Cache-Control: no-store, no-cache, must-revalidate\r\n" +
                "Access-Control-Allow-Origin: *\r\n" +
                extraHeaders +
                "Connection: close\r\n\r\n";
            byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
            await stream.WriteAsync(headerBytes, 0, headerBytes.Length, ct).ConfigureAwait(false);
            await stream.WriteAsync(body, 0, body.Length, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }

        private static int ParseQueryInt(string query, string key, int defaultValue)
        {
            string val = ParseQueryString(query, key);
            return int.TryParse(val, out int parsed) ? parsed : defaultValue;
        }

        private static string ParseQueryString(string query, string key)
        {
            if (string.IsNullOrEmpty(query)) return "";
            foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0 && string.Equals(pair.Substring(0, eq), key, StringComparison.OrdinalIgnoreCase))
                    return Uri.UnescapeDataString(pair.Substring(eq + 1));
            }
            return "";
        }

        public void Dispose() => Stop();

        private const string HtmlPage = @"<!DOCTYPE html>
<html lang=""en"">
<head>
<meta charset=""utf-8"">
<meta name=""viewport"" content=""width=device-width,initial-scale=1,maximum-scale=1,user-scalable=no"">
<title>DeckLink Switcher — Web Remote &amp; Tally</title>
<style>
  :root { --bg:#0d111a; --card:#161c2a; --border:#2a344a; --text:#e5ecf6; --dim:#8b9bb4; --red:#dc2626; --green:#16a34a; --blue:#2563eb; }
  * { box-sizing:border-box; margin:0; padding:0; font-family:system-ui,-apple-system,Segoe UI,Roboto,sans-serif; }
  body { background:var(--bg); color:var(--text); min-height:100vh; display:flex; flex-direction:column; }
  .topbar { display:flex; align-items:center; justify-content:space-between; gap:8px; padding:10px 14px; background:#111622; border-bottom:1px solid var(--border); flex-wrap:wrap; }
  .onair { display:flex; align-items:center; gap:10px; background:#231215; border:1.5px solid var(--red); border-radius:8px; padding:6px 12px; }
  .dot { width:10px; height:10px; border-radius:50%; background:#ef4444; box-shadow:0 0 8px #ef4444; }
  .pgm-num { font-size:22px; font-weight:900; color:#93c5fd; }
  .pgm-name { font-size:15px; font-weight:700; }
  .tabs { display:flex; gap:6px; }
  .tab { background:var(--card); color:var(--text); border:1px solid var(--border); border-radius:8px; padding:8px 14px; font-weight:700; cursor:pointer; }
  .tab.active { background:var(--blue); border-color:#3b82f6; }
  .badges { display:flex; gap:6px; flex-wrap:wrap; }
  .badge { font-size:11px; font-weight:800; padding:4px 8px; border-radius:6px; background:#1e2638; color:var(--dim); border:1px solid var(--border); cursor:pointer; font-family:inherit; }
  .badge:hover { border-color:#60a5fa; color:var(--text); }
  .badge.live { background:#7f1d1d; color:#fecaca; border-color:#ef4444; }
  .main { padding:14px; flex:1; display:flex; flex-direction:column; gap:14px; max-width:1200px; width:100%; margin:0 auto; }
  .preview-wrap { position:sticky; top:4px; z-index:20; display:flex; flex-direction:column; align-items:center; gap:6px; background:var(--card); border:1px solid var(--border); border-radius:10px; padding:10px; box-shadow:0 8px 20px rgba(0,0,0,0.65); }
  .preview-wrap img { width:100%; max-width:480px; aspect-ratio:16/9; background:#000; border-radius:6px; object-fit:contain; border:1px solid #2b354b; }
  @media (max-width:720px) {
    .main { padding:8px; gap:10px; }
    .preview-wrap { top:0; padding:6px 8px; gap:4px; }
    .preview-wrap img { max-height:28vh; }
  }
  .grid { display:grid; grid-template-columns:repeat(auto-fill,minmax(145px,1fr)); gap:10px; }
  .src-btn { position:relative; background:var(--card); border:2px solid var(--border); border-radius:10px; padding:14px 10px; color:var(--text); cursor:pointer; text-align:center; display:flex; flex-direction:column; align-items:center; justify-content:center; min-height:84px; transition:transform .06s; user-select:none; -webkit-tap-highlight-color:transparent; }
  .src-btn:active { transform:scale(0.97); }
  .src-btn.active { background:#7f1d1d; border-color:#ef4444; box-shadow:0 0 14px rgba(239,68,68,.35); }
  .src-btn.offline { opacity:0.45; }
  .src-num { position:absolute; top:6px; left:8px; font-size:14px; font-weight:900; color:#93c5fd; background:#0f172a; border:1px solid #475569; border-radius:5px; padding:1px 7px; }
  .src-name { font-size:14px; font-weight:700; margin-top:14px; word-break:break-word; }
  .src-status { font-size:10px; color:var(--dim); margin-top:4px; text-transform:uppercase; }
  .overlays { display:flex; gap:8px; flex-wrap:wrap; }
  .ov-btn { flex:1; min-width:110px; padding:10px; border-radius:8px; border:1px solid var(--border); background:var(--card); color:var(--text); font-weight:700; cursor:pointer; }
  .ov-btn.on { background:#14532d; border-color:#22c55e; color:#dcfce7; }
  .meters { display:flex; align-items:center; gap:4px; }
  .mbar { width:7px; height:24px; background:#0b0f18; border:1px solid var(--border); border-radius:3px; overflow:hidden; display:flex; align-items:flex-end; }
  .mfill { width:100%; background:#22c55e; height:0%; transition:height 0.08s linear; }
  .audio-btn { background:var(--card); color:var(--text); border:1px solid var(--border); border-radius:8px; padding:8px 12px; font-weight:700; cursor:pointer; }
  .audio-btn.on { background:#14532d; border-color:#22c55e; color:#dcfce7; }
  .reorg-btn { background:var(--card); color:var(--text); border:1px solid var(--border); border-radius:8px; padding:6px 12px; font-weight:700; cursor:pointer; font-size:12px; }
  .reorg-btn.on { background:#1e3a8a; border-color:#3b82f6; color:#dbeafe; }
  .move-bar { display:none; gap:6px; margin-top:8px; }
  .rearranging .move-bar { display:flex; }
  .rearranging .src-btn { touch-action:none; cursor:grab; }
  .src-btn.dragging { opacity:0.55; transform:scale(0.96); border-color:#60a5fa; }
  .src-btn.drop-target { border-color:#38bdf8; box-shadow:0 0 0 2px #38bdf8 inset; }
  .mv-btn { background:#1e293b; color:#e2e8f0; border:1px solid #475569; border-radius:6px; padding:4px 10px; font-weight:800; cursor:pointer; font-size:12px; }
  .tally-view { display:flex; flex:1; flex-direction:column; align-items:center; justify-content:center; border-radius:14px; padding:24px; text-align:center; border:3px solid var(--border); background:#111622; min-height:70vh; }
  .tally-view.onair-tally { background:#b91c1c; border-color:#fca5a5; color:#fff; }
  .tally-state { font-size:48px; font-weight:900; letter-spacing:2px; margin:12px 0; }
  .tally-src { font-size:26px; font-weight:700; opacity:0.95; }
  select { background:#0f172a; color:var(--text); border:1px solid var(--border); border-radius:8px; padding:8px 12px; font-size:15px; font-weight:700; }
</style>
</head>
<body>
  <div class=""topbar"">
    <div class=""onair"">
      <div class=""dot""></div>
      <span class=""pgm-num"" id=""pgmNum"">#-</span>
      <span class=""pgm-name"" id=""pgmName"">Connecting...</span>
      <div class=""meters"" title=""PGM Audio Level"">
        <div class=""mbar""><div class=""mfill"" id=""mL""></div></div>
        <div class=""mbar""><div class=""mfill"" id=""mR""></div></div>
      </div>
    </div>
    <div class=""badges"" id=""outBadges"">
      <button class=""badge"" id=""out_rec"" onclick=""toggleOutput('rec')"">REC</button>
      <button class=""badge"" id=""out_iso"" onclick=""toggleOutput('iso')"">ISO</button>
      <button class=""badge"" id=""out_yt1"" onclick=""toggleOutput('yt1')"">YT1</button>
      <button class=""badge"" id=""out_yt2"" onclick=""toggleOutput('yt2')"">YT2</button>
      <button class=""badge"" id=""out_fb"" onclick=""toggleOutput('fb')"">FB</button>
      <button class=""badge"" id=""out_ndi"" onclick=""toggleOutput('ndi')"">NDI</button>
      <button class=""badge"" id=""out_vcam"" onclick=""toggleOutput('vcam')"">VCAM</button>
      <button class=""badge"" id=""out_srt"" onclick=""toggleOutput('srt')"">SRT</button>
      <button class=""badge"" id=""out_fs"" onclick=""toggleOutput('fs')"">FS OUT</button>
    </div>
    <div class=""tabs"">
      <button class=""audio-btn"" id=""btnAudio"" onclick=""togglePgmAudio()"">🔇 Audio: OFF</button>
      <button class=""audio-btn"" id=""btnPcVoice"" onclick=""togglePcVoice()"" title=""Toggle switcher PC microphone voice commands"">🎤 PC Voice: OFF</button>
      <button class=""audio-btn"" id=""btnWebVoice"" onclick=""toggleWebVoice()"" title=""Use this browser/phone microphone (requires localhost or HTTPS)"">🎙 Mic: OFF</button>
      <button class=""tab active"" id=""tabSwitcher"" onclick=""setMode('switcher')"">🎛 Switcher</button>
      <button class=""tab"" id=""tabCg"" onclick=""setMode('cg')"">🎨 CG</button>
      <button class=""tab"" id=""tabAudio"" onclick=""setMode('audio')"">🎚 Audio</button>
      <button class=""tab"" id=""tabDraw"" onclick=""setMode('draw')"">✏️ Draw</button>
      <button class=""tab"" id=""tabPrompter"" onclick=""setMode('prompter')"">📜 Prompter</button>
      <button class=""tab"" id=""tabSlides"" onclick=""setMode('slides')"">📑 Slides</button>
      <button class=""tab"" id=""tabTally"" onclick=""setMode('tally')"">🔴 Tally</button>
    </div>
  </div>

  <div class=""main"" id=""switcherView"">
    <div class=""preview-wrap"">
      <div style=""display:flex;justify-content:space-between;width:100%;max-width:480px;align-items:center;font-size:12px;color:var(--dim);"">
        <span>PGM LIVE PREVIEW</span>
        <label style=""cursor:pointer;""><input type=""checkbox"" id=""chkPreview"" checked> Live Image</label>
      </div>
      <img id=""pgmImg"" alt=""PGM Preview"">
    </div>

    <div class=""overlays"" id=""transBar"">
      <button class=""ov-btn"" style=""background:#b91c1c;border-color:#f87171;color:#fff;"" onclick=""apiPost('/api/take')"">✂ CUT</button>
      <button class=""ov-btn"" style=""background:#1d4ed8;border-color:#60a5fa;color:#fff;"" onclick=""apiPost('/api/auto')"">▶ AUTO</button>
      <button class=""ov-btn"" id=""btnFtb"" onclick=""apiPost('/api/ftb')"">■ FTB: OFF</button>
      <select id=""selTransType"" onchange=""setTransType(this.value)"" style=""flex:1;min-width:120px;"">
        <option value=""Cut"">Cut</option>
        <option value=""Mix"">Mix / Dissolve</option>
        <option value=""WipeLR"">Wipe L→R</option>
        <option value=""WipeRL"">Wipe R→L</option>
        <option value=""WipeTB"">Wipe T→B</option>
        <option value=""WipeBT"">Wipe B→T</option>
        <option value=""BoxOut"">Box Out</option>
        <option value=""Stinger"">Stinger</option>
        <option value=""Merge"">Merge (Fly)</option>
      </select>
    </div>

    <div class=""overlays"" id=""overlayBar"">
      <button class=""ov-btn"" id=""ov_html"" onclick=""toggleOverlay('html')"">HTML CG: OFF</button>
      <button class=""ov-btn"" id=""ov_ndi"" onclick=""toggleOverlay('ndi')"">NDI CG: OFF</button>
      <button class=""ov-btn"" id=""ov_omt"" onclick=""toggleOverlay('omt')"">OMT CG: OFF</button>
      <button class=""ov-btn"" id=""ov_r3cg"" onclick=""toggleOverlay('r3cg')"">R3 CG: OFF</button>
      <button class=""ov-btn"" id=""ov_logo"" onclick=""toggleOverlay('logo')"">LOGO: OFF</button>
      <button class=""ov-btn"" id=""ov_ticker"" onclick=""toggleOverlay('ticker')"">TICKER: OFF</button>
      <button class=""ov-btn"" id=""ov_breaking"" onclick=""toggleOverlay('breaking')"">BREAKING: OFF</button>
      <button class=""ov-btn"" id=""ov_clock"" onclick=""toggleOverlay('clock')"">CLOCK: OFF</button>
      <button class=""ov-btn"" id=""ov_lower3rd"" onclick=""toggleOverlay('lower3rd')"">L3RD: OFF</button>
      <button class=""ov-btn"" id=""ov_scoreboard"" onclick=""toggleOverlay('scoreboard')"">SCORE: OFF</button>
      <button class=""ov-btn"" id=""ov_pip"" onclick=""toggleOverlay('pip')"">PiP: OFF</button>
      <button class=""ov-btn"" id=""ov_fillkey"" onclick=""toggleOverlay('fillkey')"">FILL+KEY: OFF</button>
      <button class=""ov-btn"" id=""ov_fillkey_auto"" onclick=""toggleOverlay('fillkey_auto')"">F+K AUTO</button>
    </div>
    <div style=""display:flex;justify-content:flex-end;align-items:center;gap:8px;"">
      <button class=""reorg-btn"" id=""btnRearrange"" onclick=""toggleRearrange()"">⇅ Rearrange Sources</button>
    </div>
    <div class=""grid"" id=""sourceGrid""></div>
  </div>

  <div class=""main"" id=""cgWrapper"" style=""display:none;"">
    <div style=""display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;background:var(--card);border:1px solid var(--border);border-radius:10px;padding:10px;"">
      <div style=""font-size:14px;font-weight:800;color:#7dd3fc;"">🎨 CG PAGES <span id=""cgOnAirBadge"" style=""margin-left:8px;font-size:12px;color:#4ade80;""></span></div>
      <button onclick=""cgClearAll()"" style=""background:#b91c1c;color:#fff;border:none;border-radius:8px;padding:8px 14px;font-weight:800;cursor:pointer;"">🗑 CLEAR ALL CG</button>
    </div>
    <div id=""cgGrid"" style=""display:grid;grid-template-columns:repeat(auto-fill,minmax(260px,1fr));gap:10px;""></div>
  </div>

  <div class=""main"" id=""audioWrapper"" style=""display:none;"">
    <div style=""background:var(--card);border:2px solid #2563eb;border-radius:12px;padding:12px;display:flex;flex-direction:column;gap:8px;"">
      <div style=""display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:8px;"">
        <span style=""font-size:14px;font-weight:900;color:#93c5fd;"">🎚 MASTER PGM BUS</span>
        <div style=""display:flex;gap:6px;align-items:center;"">
          <span id=""masterGainLbl"" style=""font-family:Consolas,monospace;font-size:13px;font-weight:800;color:#e2e8f0;"">100%</span>
          <button class=""reorg-btn"" onclick=""setAudio('MASTER', 1.0, null)"">100%</button>
          <button class=""reorg-btn"" style=""background:#991b1b;color:#fff;"" onclick=""setAudio('MASTER', 0.0, null)"">Mute</button>
        </div>
      </div>
      <div style=""height:8px;background:#0f172a;border-radius:4px;overflow:hidden;""><div id=""masterVuBar"" style=""height:100%;width:0%;background:linear-gradient(90deg,#22c55e,#eab308,#ef4444);transition:width 0.08s;""></div></div>
      <input type=""range"" id=""masterSlider"" min=""0"" max=""2"" step=""0.02"" value=""1"" oninput=""onMasterSliderInput(this.value)"" style=""width:100%;accent-color:#38bdf8;"">
    </div>
    <div id=""audioGrid"" style=""display:grid;grid-template-columns:repeat(auto-fill,minmax(235px,1fr));gap:10px;""></div>
  </div>

  <div class=""main"" id=""drawWrapper"" style=""display:none;"">
    <div style=""display:flex;flex-wrap:wrap;gap:6px;align-items:center;background:var(--card);border:1px solid var(--border);border-radius:10px;padding:8px;"">
      <button class=""ov-btn"" id=""btnDrawOnAir"" onclick=""drawAction('toggle')"">DRAW: ON/OFF</button>
      <button class=""tab active"" id=""dt0"" onclick=""setDrawTool(0)"">✏ Pen</button>
      <button class=""tab"" id=""dt1"" onclick=""setDrawTool(1)"">↗ Arrow</button>
      <button class=""tab"" id=""dt2"" onclick=""setDrawTool(2)"">◯ Circle</button>
      <button class=""tab"" id=""dt3"" onclick=""setDrawTool(3)"">＿ Line</button>
      <button class=""tab"" id=""dt4"" onclick=""setDrawTool(4)"">🖍 Hi</button>
      <button class=""tab"" id=""ds1"" onclick=""setSpotTool(1)"">🔦 Spot</button>
      <button class=""tab"" id=""ds2"" onclick=""setSpotTool(2)"">🔍 Loupe</button>
      <button class=""tab"" id=""ds3"" onclick=""setSpotTool(3)"">🔎 Zoom</button>
      <select id=""drawColor"" style=""background:#0f172a;color:#fff;border:1px solid var(--border);border-radius:6px;padding:5px;"">
        <option value=""#FF2D2D"">Red</option>
        <option value=""#FACC15"">Yellow</option>
        <option value=""#22D3EE"">Cyan</option>
        <option value=""#4ADE80"">Green</option>
        <option value=""#FFFFFF"">White</option>
      </select>
      <select id=""drawFade"" style=""background:#0f172a;color:#fff;border:1px solid var(--border);border-radius:6px;padding:5px;"">
        <option value=""0"">Hold</option>
        <option value=""2"">Fade 2s</option>
        <option value=""4"" selected>Fade 4s</option>
        <option value=""6"">Fade 6s</option>
      </select>
      <button class=""reorg-btn"" onclick=""drawAction('undo')"">↶ Undo</button>
      <button class=""reorg-btn"" style=""background:#b91c1c;color:#fff;"" onclick=""drawAction('clear')"">🗑 Clear</button>
    </div>
    <div style=""position:relative;width:100%;max-width:720px;margin:0 auto;aspect-ratio:16/9;background:#000;border:2px solid #3b82f6;border-radius:10px;overflow:hidden;"">
      <img id=""drawPgmImg"" style=""width:100%;height:100%;object-fit:contain;display:block;pointer-events:none;user-select:none;"">
      <canvas id=""drawCanvas"" width=""960"" height=""540"" style=""position:absolute;inset:0;width:100%;height:100%;touch-action:none;cursor:crosshair;""></canvas>
    </div>
  </div>

  <div class=""main"" id=""prompterWrapper"" style=""display:none;"">
    <div style=""display:flex;flex-wrap:wrap;gap:6px;align-items:center;background:var(--card);border:1px solid var(--border);border-radius:10px;padding:8px;"">
      <button class=""ov-btn"" id=""btnPromptPlay"" onclick=""promptCmd('toggle')"">▶ Play</button>
      <button class=""reorg-btn"" onclick=""promptCmd('top')"">⏮ Top</button>
      <button class=""ov-btn"" id=""btnPromptMirror"" onclick=""promptCmd('mirror')"">🪞 Mirror H</button>
      <button class=""ov-btn"" id=""btnPromptPgm"" onclick=""promptCmd('pgm')"">📺 On PGM</button>
      <button class=""reorg-btn"" id=""btnPromptAlign"" onclick=""promptCmd('align')"">Align: Center</button>
      <button class=""reorg-btn"" onclick=""promptCmd('speed&delta=-10')"">Speed -</button>
      <span id=""lblPromptSpeed"" style=""font-size:12px;color:var(--dim);font-weight:700;"">65 px/s</span>
      <button class=""reorg-btn"" onclick=""promptCmd('speed&delta=10')"">Speed +</button>
      <button class=""reorg-btn"" onclick=""promptCmd('font&delta=-4')"">A-</button>
      <button class=""reorg-btn"" onclick=""promptCmd('font&delta=4')"">A+</button>
      <button class=""reorg-btn"" onclick=""togglePromptFs()"">⛶ Fullscreen</button>
    </div>
    <div id=""promptStage"" style=""position:relative;flex:1;min-height:68vh;background:#000;border:2px solid var(--border);border-radius:12px;overflow:hidden;"">
      <div style=""position:absolute;left:0;right:0;top:38%;height:68px;border-top:2px solid rgba(59,130,246,0.55);border-bottom:2px solid rgba(59,130,246,0.55);background:rgba(59,130,246,0.08);pointer-events:none;z-index:2;""></div>
      <div id=""promptScrollBox"" style=""position:absolute;inset:0;overflow-y:auto;padding:38vh 8% 55vh 8%;scrollbar-width:none;"">
        <div id=""promptTextEl"" style=""color:#fff;font-weight:700;line-height:1.45;white-space:pre-wrap;text-align:center;""></div>
      </div>
    </div>
  </div>

  <div class=""main"" id=""slidesWrapper"" style=""display:none;"">
    <div style=""display:flex;flex-wrap:wrap;gap:8px;align-items:center;justify-content:space-between;background:var(--card);border:1px solid var(--border);border-radius:10px;padding:10px;"">
      <div style=""display:flex;align-items:center;gap:8px;flex-wrap:wrap;"">
        <label style=""font-size:12px;color:var(--dim);font-weight:700;"">Deck:</label>
        <select id=""slideDeckSel"" onchange=""onSlideDeckChanged()"" style=""background:#0f172a;color:#fff;border:1px solid var(--border);border-radius:6px;padding:6px 10px;font-weight:700;""></select>
        <span id=""slideCounterLbl"" style=""font-size:14px;font-weight:800;color:#93c5fd;"">No Slide Deck</span>
      </div>
      <div style=""display:flex;gap:6px;flex-wrap:wrap;"">
        <button class=""reorg-btn"" onclick=""slideCmd('first')"">⏮ First</button>
        <button class=""reorg-btn"" onclick=""slideCmd('last')"">Last ⏭</button>
        <button class=""ov-btn"" id=""btnSlideAuto"" onclick=""slideCmd('auto')"">Auto: OFF</button>
      </div>
    </div>
    <div style=""display:grid;grid-template-columns:repeat(auto-fit,minmax(260px,1fr));gap:12px;"">
      <div style=""background:var(--card);border:2px solid #3b82f6;border-radius:10px;padding:8px;display:flex;flex-direction:column;gap:6px;"">
        <div style=""font-size:11px;font-weight:800;color:#93c5fd;"">CURRENT SLIDE</div>
        <img id=""slideCurImg"" style=""width:100%;aspect-ratio:16/9;background:#000;border-radius:6px;object-fit:contain;"">
      </div>
      <div style=""background:var(--card);border:1px solid var(--border);border-radius:10px;padding:8px;display:flex;flex-direction:column;gap:6px;cursor:pointer;"" onclick=""slideCmd('next')"">
        <div id=""slideNextLbl"" style=""font-size:11px;font-weight:800;color:var(--dim);"">NEXT SLIDE (tap to advance)</div>
        <img id=""slideNextImg"" style=""width:100%;aspect-ratio:16/9;background:#000;border-radius:6px;object-fit:contain;"">
      </div>
    </div>
    <div style=""display:grid;grid-template-columns:1fr 1.35fr;gap:12px;"">
      <button onclick=""slideCmd('prev')"" style=""background:#1d4ed8;color:#fff;border:none;border-radius:12px;padding:22px 12px;font-size:20px;font-weight:900;cursor:pointer;touch-action:manipulation;"">◀ PREV</button>
      <button onclick=""slideCmd('next')"" style=""background:#16a34a;color:#fff;border:none;border-radius:12px;padding:22px 12px;font-size:20px;font-weight:900;cursor:pointer;touch-action:manipulation;"">NEXT ▶</button>
    </div>
  </div>

  <div class=""main"" id=""tallyWrapper"" style=""display:none;"">
    <div style=""display:flex;align-items:center;justify-content:center;gap:10px;"">
      <label for=""tallySelect"" style=""font-weight:700;"">Monitor Source:</label>
      <select id=""tallySelect"" onchange=""localStorage.setItem('tallyNum', this.value); render();""></select>
    </div>
    <div class=""tally-view"" id=""tallyBox"">
      <div id=""tallyNumBig"" style=""font-size:72px;font-weight:900;"">#1</div>
      <div class=""tally-state"" id=""tallyStateText"">STANDBY</div>
      <div class=""tally-src"" id=""tallySrcName"">-</div>
    </div>
  </div>

<script>
let lastState = null;
let mode = localStorage.getItem('remoteMode') || 'switcher';

function setMode(m) {
  mode = m;
  localStorage.setItem('remoteMode', m);
  document.getElementById('switcherView').style.display = m === 'switcher' ? 'flex' : 'none';
  document.getElementById('cgWrapper').style.display = m === 'cg' ? 'flex' : 'none';
  document.getElementById('audioWrapper').style.display = m === 'audio' ? 'flex' : 'none';
  document.getElementById('drawWrapper').style.display = m === 'draw' ? 'flex' : 'none';
  document.getElementById('prompterWrapper').style.display = m === 'prompter' ? 'flex' : 'none';
  document.getElementById('slidesWrapper').style.display = m === 'slides' ? 'flex' : 'none';
  document.getElementById('tallyWrapper').style.display = m === 'tally' ? 'flex' : 'none';
  document.getElementById('tabSwitcher').classList.toggle('active', m === 'switcher');
  document.getElementById('tabCg').classList.toggle('active', m === 'cg');
  document.getElementById('tabAudio').classList.toggle('active', m === 'audio');
  document.getElementById('tabDraw').classList.toggle('active', m === 'draw');
  document.getElementById('tabPrompter').classList.toggle('active', m === 'prompter');
  document.getElementById('tabSlides').classList.toggle('active', m === 'slides');
  document.getElementById('tabTally').classList.toggle('active', m === 'tally');
  if (m === 'cg') pollCg();
  if (m === 'audio') pollAudio();
  if (m === 'prompter') pollPrompter();
  if (m === 'slides') pollSlides();
  render();
}

let rearrangeMode = false;
let dragSourceNum = null;
let dragStartX = 0;
let dragStartY = 0;
let dragMoved = false;
let dropTargetNum = null;

function toggleRearrange() {
  rearrangeMode = !rearrangeMode;
  document.getElementById('btnRearrange').classList.toggle('on', rearrangeMode);
  document.getElementById('sourceGrid').classList.toggle('rearranging', rearrangeMode);
  document.getElementById('sourceGrid').dataset.sig = '';
  render();
}

function clearDragVisuals() {
  document.querySelectorAll('.src-btn.dragging, .src-btn.drop-target').forEach(el => {
    el.classList.remove('dragging', 'drop-target');
  });
}

function onTilePointerDown(num, ev) {
  if (!rearrangeMode) return;
  if (ev.target && ev.target.closest && ev.target.closest('.mv-btn')) return;
  dragSourceNum = num;
  dropTargetNum = null;
  dragStartX = ev.clientX;
  dragStartY = ev.clientY;
  dragMoved = false;
  const el = document.getElementById('src_' + num);
  if (el) el.classList.add('dragging');
}

window.addEventListener('pointermove', ev => {
  if (!rearrangeMode || !dragSourceNum) return;
  if (!dragMoved && Math.hypot(ev.clientX - dragStartX, ev.clientY - dragStartY) > 6) {
    dragMoved = true;
  }
  if (!dragMoved) return;
  const hit = document.elementFromPoint(ev.clientX, ev.clientY);
  const card = hit && hit.closest ? hit.closest('.src-btn') : null;
  document.querySelectorAll('.src-btn.drop-target').forEach(el => el.classList.remove('drop-target'));
  if (card && card.id && card.id.startsWith('src_')) {
    const targetNum = parseInt(card.id.substring(4), 10);
    if (targetNum && targetNum !== dragSourceNum) {
      dropTargetNum = targetNum;
      card.classList.add('drop-target');
      return;
    }
  }
  dropTargetNum = null;
});

window.addEventListener('pointerup', () => {
  if (!dragSourceNum) return;
  const fromNum = dragSourceNum;
  const toNum = dropTargetNum;
  const moved = dragMoved;
  dragSourceNum = null;
  dropTargetNum = null;
  dragMoved = false;
  clearDragVisuals();
  if (moved && fromNum && toNum && fromNum !== toNum) {
    moveSource(fromNum, toNum);
  }
});

window.addEventListener('pointercancel', () => {
  dragSourceNum = null;
  dropTargetNum = null;
  dragMoved = false;
  clearDragVisuals();
});

async function moveSource(fromNum, toNum, ev) {
  if (ev) ev.stopPropagation();
  if (!fromNum || !toNum || fromNum === toNum) return;
  try {
    await fetch(`/api/reorder?from=${fromNum}&to=${toNum}`, { method: 'POST' });
    await pollState();
  } catch (e) {}
}

async function apiPost(url) {
  try {
    await fetch(url, { method: 'POST' });
    await pollState();
  } catch (e) {}
}

async function setTransType(t) {
  try {
    await fetch('/api/transition?type=' + encodeURIComponent(t), { method: 'POST' });
    await pollState();
  } catch (e) {}
}

async function switchSource(num) {
  if (rearrangeMode) return;
  try {
    await fetch('/api/switch?num=' + num, { method: 'POST' });
    await pollState();
  } catch (e) {}
}

async function toggleOverlay(target) {
  try {
    await fetch('/api/overlay?target=' + encodeURIComponent(target), { method: 'POST' });
    await pollState();
  } catch (e) {}
}

async function toggleOutput(target) {
  const el = document.getElementById('out_' + target);
  const isLive = el && el.dataset.live === '1';
  const lbl = (el && el.dataset.label) || target.toUpperCase();
  if (isLive && !confirm('Stop ' + lbl + '?')) return;
  try {
    await fetch('/api/output?target=' + encodeURIComponent(target), { method: 'POST' });
    await pollState();
  } catch (e) {}
}

async function togglePcVoice() {
  try {
    await fetch('/api/voice?action=toggle', { method: 'POST' });
    await pollState();
  } catch (e) {}
}

let webSpeechRec = null;
let webSpeechActive = false;
let lastWebVoiceKey = '';
let lastWebVoiceTime = 0;
const VOICE_NUM_WORDS = {
  one:1, won:1, two:2, to:2, too:2, three:3, tree:3, four:4, fore:4, five:5, six:6, seven:7, eight:8, ate:8, nine:9, ten:10,
  eleven:11, twelve:12, thirteen:13, fourteen:14, fifteen:15, sixteen:16, seventeen:17, eighteen:18, nineteen:19, twenty:20
};
const VOICE_NAMED = {
  'media':'source:media', 'screen':'source:screen', 'desktop':'source:screen', 'webcam':'source:webcam',
  'color bars':'source:colorbars', 'bars':'source:colorbars', 'matte':'source:matte', 'youtube':'source:youtube',
  'ndi':'source:ndi', 'srt':'source:srt', 'spout':'source:spout2', 'spout 2':'source:spout2', 'spout2':'source:spout2', 'omt':'source:omt', 'html':'source:html', 'web':'source:html',
  'composite':'source:composite', 'multibox':'source:composite'
};

function updateWebVoiceBtn(label) {
  const b = document.getElementById('btnWebVoice');
  if (!b) return;
  b.classList.toggle('on', webSpeechActive);
  b.textContent = label || (webSpeechActive ? '🎙 Mic: ON' : '🎙 Mic: OFF');
}

function canFireWebVoice(key) {
  const now = Date.now();
  if (key === lastWebVoiceKey && (now - lastWebVoiceTime) < 1100) return false;
  lastWebVoiceKey = key;
  lastWebVoiceTime = now;
  return true;
}

function handleWebVoicePhrase(raw, resultIdx) {
  const t = (raw || '').toLowerCase().replace(/[^a-z0-9\s]/g, ' ').replace(/\s+/g, ' ').trim();
  if (!t) return;
  if (t.includes('fade to black')) {
    if (!canFireWebVoice(resultIdx + ':ftb')) return;
    fetch('/api/voice?cmd=action:ftb', { method: 'POST' });
    return;
  }
  if (t.includes('start recording')) {
    if (!canFireWebVoice(resultIdx + ':rec_start')) return;
    fetch('/api/voice?cmd=action:rec_start', { method: 'POST' });
    return;
  }
  if (t.includes('stop recording')) {
    if (!canFireWebVoice(resultIdx + ':rec_stop')) return;
    fetch('/api/voice?cmd=action:rec_stop', { method: 'POST' });
    return;
  }

  const mNum = t.match(/\b(?:take|cut|input|camera)\s+(\d+|one|won|two|to|too|three|tree|four|fore|five|six|seven|eight|ate|nine|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen|twenty)\b/);
  if (mNum) {
    const token = mNum[1];
    const num = /^\d+$/.test(token) ? parseInt(token, 10) : VOICE_NUM_WORDS[token];
    if (num >= 1 && num <= 20) {
      if (!canFireWebVoice(resultIdx + ':num:' + num)) return;
      updateWebVoiceBtn('🎙 ""' + mNum[0] + '""');
      switchSource(num);
      return;
    }
  }
  for (const [phrase, cmd] of Object.entries(VOICE_NAMED)) {
    if (t.includes('take ' + phrase) || t.includes('cut ' + phrase)) {
      if (!canFireWebVoice(resultIdx + ':' + cmd)) return;
      updateWebVoiceBtn('🎙 ""' + phrase + '""');
      fetch('/api/voice?cmd=' + encodeURIComponent(cmd), { method: 'POST' }).then(() => pollState());
      return;
    }
  }
}

function toggleWebVoice() {
  const SR = window.SpeechRecognition || window.webkitSpeechRecognition;
  if (!SR) {
    alert('Browser SpeechRecognition is not supported in this browser (use Chrome/Edge on localhost or HTTPS, or use PC Voice).');
    return;
  }
  if (webSpeechActive && webSpeechRec) {
    webSpeechActive = false;
    try { webSpeechRec.stop(); } catch (e) {}
    webSpeechRec = null;
    updateWebVoiceBtn();
    return;
  }
  if (!window.isSecureContext && location.hostname !== 'localhost' && location.hostname !== '127.0.0.1') {
    alert('Browser mic requires HTTPS or localhost. On LAN http://, use the ""PC Voice"" button instead (or enable chrome://flags/#unsafely-treat-insecure-origin-as-secure).');
    return;
  }
  try {
    webSpeechRec = new SR();
    webSpeechRec.lang = 'en-US';
    webSpeechRec.continuous = true;
    webSpeechRec.interimResults = true;
    webSpeechRec.onresult = (ev) => {
      for (let i = ev.resultIndex; i < ev.results.length; i++) {
        if (ev.results[i][0]) {
          handleWebVoicePhrase(ev.results[i][0].transcript, i);
        }
      }
    };
    webSpeechRec.onerror = (ev) => {
      if (ev.error === 'not-allowed' || ev.error === 'service-not-allowed') {
        webSpeechActive = false;
        updateWebVoiceBtn('🎙 Blocked');
      }
    };
    webSpeechRec.onend = () => {
      if (webSpeechActive && webSpeechRec) {
        setTimeout(() => {
          if (webSpeechActive && webSpeechRec) {
            try { webSpeechRec.start(); } catch (e) { webSpeechActive = false; updateWebVoiceBtn(); }
          }
        }, 100);
      }
    };
    webSpeechActive = true;
    webSpeechRec.start();
    updateWebVoiceBtn();
  } catch (e) {
    webSpeechActive = false;
    updateWebVoiceBtn();
  }
}

function render() {
  if (!lastState) return;
  document.getElementById('pgmNum').textContent = lastState.activeNumber ? ('#' + lastState.activeNumber) : '#-';
  document.getElementById('pgmName').textContent = lastState.activeName || 'Unknown';
  document.getElementById('mL').style.height = Math.min(100, Math.max(0, lastState.audioL || 0)) + '%';
  document.getElementById('mR').style.height = Math.min(100, Math.max(0, lastState.audioR || 0)) + '%';

  const bPcV = document.getElementById('btnPcVoice');
  if (bPcV) {
    const vOn = !!lastState.pcVoiceOn;
    bPcV.classList.toggle('on', vOn);
    bPcV.textContent = vOn ? '🎤 PC Voice: ON' : '🎤 PC Voice: OFF';
  }

  const o = lastState.outputs || {};
  const outDefs = [
    ['out_rec', 'REC', o.recording],
    ['out_iso', o.isoRecording && o.isoSource ? ('ISO: ' + o.isoSource) : 'ISO', o.isoRecording],
    ['out_yt1', 'YT1', o.stream1],
    ['out_yt2', 'YT2', o.stream2],
    ['out_fb', 'FB', o.fb],
    ['out_ndi', 'NDI', o.ndi],
    ['out_vcam', 'VCAM', o.vcam],
    ['out_srt', 'SRT', o.srt],
    ['out_fs', 'FS OUT', o.fs]
  ];
  for (const [id, lbl, on] of outDefs) {
    const el = document.getElementById(id);
    if (!el) continue;
    el.classList.toggle('live', !!on);
    el.dataset.live = on ? '1' : '0';
    el.dataset.label = lbl;
    const txt = (on ? '■ ' : '') + lbl;
    if (el.textContent !== txt) el.textContent = txt;
    el.title = on ? ('Click to Stop ' + lbl) : ('Click to Start ' + lbl);
  }

  const bFtb = document.getElementById('btnFtb');
  if (bFtb) {
    const fOn = !!lastState.ftb;
    bFtb.classList.toggle('on', fOn);
    bFtb.style.background = fOn ? '#dc2626' : '';
    bFtb.textContent = fOn ? '● FTB: ON' : '■ FTB: OFF';
  }
  const selTr = document.getElementById('selTransType');
  if (selTr && lastState.transitionType && document.activeElement !== selTr) {
    selTr.value = lastState.transitionType;
  }

  const ov = lastState.overlays || {};
  const ovDefs = [
    ['ov_html', 'HTML CG', ov.html],
    ['ov_ndi', 'NDI CG', ov.ndi],
    ['ov_omt', 'OMT CG', ov.omt],
    ['ov_r3cg', 'R3 CG', ov.r3cg],
    ['ov_logo', 'LOGO', ov.logo],
    ['ov_ticker', 'TICKER', ov.ticker],
    ['ov_breaking', 'BREAKING', ov.breaking],
    ['ov_clock', 'CLOCK', ov.clock],
    ['ov_lower3rd', 'L3RD', ov.lower3rd],
    ['ov_scoreboard', 'SCORE', ov.scoreboard],
    ['ov_pip', 'PiP', ov.pip],
    ['ov_fillkey', 'FILL+KEY', ov.fillkey]
  ];
  const fkAutoBtn = document.getElementById('ov_fillkey_auto');
  if (fkAutoBtn) {
    fkAutoBtn.classList.toggle('on', !!ov.fillkey);
    fkAutoBtn.textContent = ov.fillkey ? 'F+K AUTO OFF' : 'F+K AUTO ON';
  }
  for (const [id, label, on] of ovDefs) {
    const b = document.getElementById(id);
    if (b) {
      b.classList.toggle('on', !!on);
      b.textContent = `${label}: ${on ? 'ON' : 'OFF'}`;
    }
  }

  const sources = lastState.sources || [];
  const grid = document.getElementById('sourceGrid');
  const sig = (rearrangeMode ? 'R:' : 'N:') + sources.map(s => `${s.number}:${s.name}`).join('|');
  if (grid.dataset.sig !== sig) {
    grid.dataset.sig = sig;
    grid.innerHTML = sources.map((s, idx) => {
      const prevNum = idx > 0 ? sources[idx - 1].number : 0;
      const nextNum = idx < sources.length - 1 ? sources[idx + 1].number : 0;
      const dragAttrs = rearrangeMode
        ? `onpointerdown=""onTilePointerDown(${s.number}, event)""`
        : '';
      return `<div class=""src-btn"" id=""src_${s.number}"" ${dragAttrs} onclick=""switchSource(${s.number})"">` +
        `<span class=""src-num"">${s.number}</span>` +
        `<span class=""src-name"">${escapeHtml(s.name)}</span>` +
        `<span class=""src-status"" id=""src_st_${s.number}"">READY</span>` +
        `<div class=""move-bar"">` +
          `<button class=""mv-btn"" ${prevNum ? '' : 'disabled style=""opacity:0.35""'} onclick=""moveSource(${s.number}, ${prevNum}, event)"">◀</button>` +
          `<button class=""mv-btn"" ${nextNum ? '' : 'disabled style=""opacity:0.35""'} onclick=""moveSource(${s.number}, ${nextNum}, event)"">▶</button>` +
        `</div>` +
      `</div>`;
    }).join('');
  }
  for (const s of sources) {
    const btn = document.getElementById('src_' + s.number);
    const st = document.getElementById('src_st_' + s.number);
    if (btn) {
      btn.classList.toggle('active', !!s.isActive);
      btn.classList.toggle('offline', !s.isAvailable);
    }
    if (st) {
      st.textContent = s.isActive ? 'ON AIR' : (s.isAvailable ? 'READY' : 'OFFLINE');
    }
  }

  const sel = document.getElementById('tallySelect');
  const savedNum = parseInt(localStorage.getItem('tallyNum') || '1', 10);
  if (sel.options.length !== sources.length) {
    sel.innerHTML = sources.map(s => `<option value=""${s.number}"">#${s.number} — ${escapeHtml(s.name)}</option>`).join('');
    if (sources.some(s => s.number === savedNum)) sel.value = String(savedNum);
  }
  const watchNum = parseInt(sel.value || '1', 10);
  const watched = sources.find(s => s.number === watchNum);
  const isOnAir = watched ? watched.isActive : (lastState.activeNumber === watchNum);
  const box = document.getElementById('tallyBox');
  box.classList.toggle('onair-tally', !!isOnAir);
  document.getElementById('tallyNumBig').textContent = '#' + watchNum;
  document.getElementById('tallyStateText').textContent = isOnAir ? 'ON AIR' : 'STANDBY';
  document.getElementById('tallySrcName').textContent = watched ? watched.name : 'Unknown';
}

function escapeHtml(t) {
  return String(t || '').replace(/[&<>""']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','""':'&quot;',""'"":'&#39;'}[c]));
}

async function pollState() {
  try {
    const r = await fetch('/api/state', { cache: 'no-store' });
    if (r.ok) {
      lastState = await r.json();
      render();
    }
  } catch (e) {}
}

let audioCtx = null;
let audioEnabled = false;
let audioSeq = 0;
let nextAudioTime = 0;
let audioPolling = false;

async function togglePgmAudio() {
  const btn = document.getElementById('btnAudio');
  if (!audioEnabled) {
    const AC = window.AudioContext || window.webkitAudioContext;
    if (!audioCtx) audioCtx = new AC({ sampleRate: 48000 });
    if (audioCtx.state === 'suspended') await audioCtx.resume();
    audioEnabled = true;
    audioSeq = 0;
    nextAudioTime = audioCtx.currentTime + 0.08;
    btn.textContent = '🔊 Audio: ON';
    btn.classList.add('on');
    pumpAudio();
  } else {
    audioEnabled = false;
    btn.textContent = '🔇 Audio: OFF';
    btn.classList.remove('on');
  }
}

async function pumpAudio() {
  if (!audioEnabled || audioPolling) return;
  audioPolling = true;
  try {
    while (audioEnabled) {
      const r = await fetch('/api/audio?since=' + audioSeq, { cache: 'no-store' });
      if (!r.ok) { await new Promise(res => setTimeout(res, 60)); continue; }
      const seqHdr = parseInt(r.headers.get('X-Audio-Seq') || '0', 10);
      if (seqHdr > 0) audioSeq = seqHdr;
      const buf = await r.arrayBuffer();
      if (buf.byteLength >= 4 && audioCtx) {
        const i16 = new Int16Array(buf);
        const frames = Math.floor(i16.length / 2);
        const ab = audioCtx.createBuffer(2, frames, 48000);
        const chL = ab.getChannelData(0);
        const chR = ab.getChannelData(1);
        for (let i = 0; i < frames; i++) {
          chL[i] = i16[i * 2] / 32768.0;
          chR[i] = i16[i * 2 + 1] / 32768.0;
        }
        const now = audioCtx.currentTime;
        if (nextAudioTime < now + 0.01 || nextAudioTime > now + 0.30) {
          nextAudioTime = now + 0.08;
        }
        const src = audioCtx.createBufferSource();
        src.buffer = ab;
        src.connect(audioCtx.destination);
        src.start(nextAudioTime);
        nextAudioTime += frames / 48000.0;
      }
      await new Promise(res => setTimeout(res, 35));
    }
  } catch (e) {
    if (audioEnabled) setTimeout(pumpAudio, 250);
  } finally {
    audioPolling = false;
  }
}

setMode(mode);
pollState();
setInterval(pollState, 350);
setInterval(() => {
  if (mode === 'switcher' && document.getElementById('chkPreview').checked) {
    document.getElementById('pgmImg').src = '/api/pgm.jpg?t=' + Date.now();
  } else if (mode === 'draw') {
    document.getElementById('drawPgmImg').src = '/api/pgm.jpg?t=' + Date.now();
  }
}, 250);

let drawTool = 0;
let spotTool = 0;
let drawing = false;
let drawPts = [];
let lastSpotSend = 0;
function setDrawTool(t) {
  spotTool = 0;
  drawTool = t;
  for (let i = 0; i <= 4; i++) document.getElementById('dt' + i).classList.toggle('active', i === t);
  for (let i = 1; i <= 3; i++) document.getElementById('ds' + i).classList.toggle('active', false);
}
function setSpotTool(m) {
  spotTool = (spotTool === m) ? 0 : m;
  for (let i = 0; i <= 4; i++) document.getElementById('dt' + i).classList.toggle('active', spotTool === 0 && i === drawTool);
  for (let i = 1; i <= 3; i++) document.getElementById('ds' + i).classList.toggle('active', spotTool === i);
}
function sendSpot(pt, pressed) {
  fetch('/api/telestrator/spotlight?mode=' + spotTool + '&x=' + pt[0].toFixed(4) + '&y=' + pt[1].toFixed(4) + '&pressed=' + (pressed ? 1 : 0), { method: 'POST' }).catch(()=>{});
}
async function drawAction(act) {
  try { await fetch('/api/telestrator/action?act=' + encodeURIComponent(act), { method: 'POST' }); } catch {}
}
const dCanvas = document.getElementById('drawCanvas');
const dCtx = dCanvas.getContext('2d');
function getCanvasNorm(ev) {
  const r = dCanvas.getBoundingClientRect();
  return [Math.max(0, Math.min(1, (ev.clientX - r.left) / r.width)), Math.max(0, Math.min(1, (ev.clientY - r.top) / r.height))];
}
function redrawTempCanvas() {
  dCtx.clearRect(0, 0, dCanvas.width, dCanvas.height);
  if (drawPts.length === 0) return;
  const col = document.getElementById('drawColor').value;
  dCtx.strokeStyle = col;
  dCtx.lineWidth = drawTool === 4 ? 14 : 6;
  dCtx.lineCap = 'round';
  dCtx.lineJoin = 'round';
  dCtx.globalAlpha = drawTool === 4 ? 0.5 : 1.0;
  dCtx.beginPath();
  if (drawTool === 0 || drawTool === 4) {
    dCtx.moveTo(drawPts[0][0] * 960, drawPts[0][1] * 540);
    for (let i = 1; i < drawPts.length; i++) dCtx.lineTo(drawPts[i][0] * 960, drawPts[i][1] * 540);
  } else if (drawPts.length >= 2) {
    const p0 = drawPts[0], p1 = drawPts[drawPts.length - 1];
    if (drawTool === 2) {
      dCtx.ellipse(((p0[0] + p1[0]) / 2) * 960, ((p0[1] + p1[1]) / 2) * 540, Math.abs(p1[0] - p0[0]) * 480, Math.abs(p1[1] - p0[1]) * 270, 0, 0, Math.PI * 2);
    } else {
      dCtx.moveTo(p0[0] * 960, p0[1] * 540);
      dCtx.lineTo(p1[0] * 960, (drawTool === 3 ? p0[1] : p1[1]) * 540);
    }
  }
  dCtx.stroke();
  dCtx.globalAlpha = 1.0;
}
dCanvas.addEventListener('pointerdown', ev => {
  dCanvas.setPointerCapture(ev.pointerId);
  drawing = true;
  const pt = getCanvasNorm(ev);
  if (spotTool > 0) {
    lastSpotSend = Date.now();
    sendSpot(pt, true);
    return;
  }
  drawPts = [pt];
  redrawTempCanvas();
});
dCanvas.addEventListener('pointermove', ev => {
  if (!drawing) return;
  const pt = getCanvasNorm(ev);
  if (spotTool > 0) {
    const now = Date.now();
    if (now - lastSpotSend >= 45) {
      lastSpotSend = now;
      sendSpot(pt, true);
    }
    return;
  }
  if (drawTool === 0 || drawTool === 4) drawPts.push(pt);
  else if (drawPts.length === 1) drawPts.push(pt);
  else drawPts[drawPts.length - 1] = pt;
  redrawTempCanvas();
});
async function endDraw() {
  if (!drawing) return;
  drawing = false;
  if (spotTool > 0) {
    sendSpot([0.5, 0.5], false);
    return;
  }
  dCtx.clearRect(0, 0, dCanvas.width, dCanvas.height);
  if (drawPts.length > 0) {
    const payload = {
      tool: drawTool,
      color: document.getElementById('drawColor').value,
      width: 8,
      fade: parseFloat(document.getElementById('drawFade').value || '4'),
      pts: drawPts
    };
    drawPts = [];
    try { await fetch('/api/telestrator/stroke', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload) }); } catch {}
  }
}
dCanvas.addEventListener('pointerup', endDraw);
dCanvas.addEventListener('pointercancel', endDraw);

let promptState = { script: '', speed: 65, fontSize: 52, mirror: false, playing: false, resetSeq: 0 };
let lastPromptResetSeq = 0;
let lastPromptFrame = performance.now();
function applyPromptState(st) {
  promptState = st;
  const txtEl = document.getElementById('promptTextEl');
  const box = document.getElementById('promptScrollBox');
  if (txtEl.textContent !== st.script) txtEl.textContent = st.script || '';
  txtEl.style.fontSize = (st.fontSize || 52) + 'px';
  txtEl.style.textAlign = (st.align || 'Center').toLowerCase();
  txtEl.style.transform = st.mirror ? 'scaleX(-1)' : 'none';
  const ab = document.getElementById('btnPromptAlign');
  if (ab) ab.textContent = 'Align: ' + (st.align || 'Center');
  document.getElementById('lblPromptSpeed').textContent = Math.round(st.speed || 65) + ' px/s';
  const pb = document.getElementById('btnPromptPlay');
  pb.textContent = st.playing ? '⏸ Pause' : '▶ Play';
  pb.classList.toggle('on', !!st.playing);
  const mb = document.getElementById('btnPromptMirror');
  mb.classList.toggle('on', !!st.mirror);
  const pgmb = document.getElementById('btnPromptPgm');
  if (pgmb) pgmb.classList.toggle('on', !!st.showOnPgm);
  if (st.resetSeq !== lastPromptResetSeq) {
    lastPromptResetSeq = st.resetSeq;
    box.scrollTop = 0;
  }
}
async function pollPrompter() {
  if (mode !== 'prompter') return;
  try {
    const r = await fetch('/api/teleprompter', { cache: 'no-store' });
    if (r.ok) applyPromptState(await r.json());
  } catch {}
}
async function promptCmd(act) {
  try {
    const r = await fetch('/api/teleprompter?act=' + act, { method: 'POST' });
    if (r.ok) applyPromptState(await r.json());
  } catch {}
}
function togglePromptFs() {
  const el = document.getElementById('promptStage');
  if (!document.fullscreenElement) el.requestFullscreen?.().catch(()=>{});
  else document.exitFullscreen?.().catch(()=>{});
}
function stepPrompter(now) {
  const dt = Math.min(0.1, (now - lastPromptFrame) / 1000);
  lastPromptFrame = now;
  if (mode === 'prompter' && promptState.playing) {
    const box = document.getElementById('promptScrollBox');
    box.scrollTop += (promptState.speed || 65) * dt;
  }
  requestAnimationFrame(stepPrompter);
}
requestAnimationFrame(stepPrompter);
setInterval(pollPrompter, 500);
window.addEventListener('keydown', ev => {
  if (mode !== 'prompter') return;
  if (ev.code === 'Space') { ev.preventDefault(); promptCmd('toggle'); }
  else if (ev.code === 'ArrowUp') { ev.preventDefault(); promptCmd('speed&delta=10'); }
  else if (ev.code === 'ArrowDown') { ev.preventDefault(); promptCmd('speed&delta=-10'); }
  else if (ev.code === 'Home') { ev.preventDefault(); promptCmd('top'); }
  else if (ev.key === 'm' || ev.key === 'M') { ev.preventDefault(); promptCmd('mirror'); }
  else if (ev.code === 'PageDown') { ev.preventDefault(); document.getElementById('promptScrollBox').scrollTop += 180; }
  else if (ev.code === 'PageUp') { ev.preventDefault(); document.getElementById('promptScrollBox').scrollTop -= 180; }
});

let slidesState = null;
let selectedSlideDeckId = localStorage.getItem('selectedSlideDeckId') || '';
let lastSlideImgKey = '';

function onSlideDeckChanged() {
  selectedSlideDeckId = document.getElementById('slideDeckSel').value;
  localStorage.setItem('selectedSlideDeckId', selectedSlideDeckId);
  lastSlideImgKey = '';
  renderSlides();
}

function renderSlides() {
  const sel = document.getElementById('slideDeckSel');
  const lbl = document.getElementById('slideCounterLbl');
  const btnAuto = document.getElementById('btnSlideAuto');
  const curImg = document.getElementById('slideCurImg');
  const nextImg = document.getElementById('slideNextImg');
  const nextLbl = document.getElementById('slideNextLbl');
  const decks = (slidesState && slidesState.decks) ? slidesState.decks : [];

  const prevIds = Array.from(sel.options).map(o => o.value).join('|');
  const newIds = decks.map(d => d.id).join('|');
  if (prevIds !== newIds) {
    sel.innerHTML = '';
    decks.forEach(d => {
      const opt = document.createElement('option');
      opt.value = d.id;
      opt.textContent = d.name + (d.title ? ' — ' + d.title : '');
      sel.appendChild(opt);
    });
  }
  if (!decks.length) {
    lbl.textContent = 'No Slide Deck added (use + Add Source → Slide Deck)';
    btnAuto.textContent = 'Auto: OFF';
    btnAuto.classList.remove('on');
    curImg.removeAttribute('src');
    nextImg.removeAttribute('src');
    nextLbl.textContent = 'NEXT SLIDE';
    return;
  }
  let deck = decks.find(d => d.id === selectedSlideDeckId) || decks[0];
  selectedSlideDeckId = deck.id;
  if (sel.value !== deck.id) sel.value = deck.id;

  lbl.textContent = deck.count > 0 ? (`Slide ${deck.index + 1} / ${deck.count}` + (deck.label ? ` — ${deck.label}` : '')) : 'No PDF / Folder loaded';
  btnAuto.textContent = deck.autoAdvance ? `Auto: ON (${deck.intervalSec}s)` : 'Auto: OFF';
  btnAuto.classList.toggle('on', !!deck.autoAdvance);

  const imgKey = `${deck.id}|${deck.index}|${deck.count}|${deck.nextIndex}`;
  if (imgKey !== lastSlideImgKey) {
    lastSlideImgKey = imgKey;
    if (deck.count > 0) {
      curImg.src = `/api/slides/img?id=${encodeURIComponent(deck.id)}&index=${deck.index}&t=${Date.now()}`;
      if (deck.nextIndex >= 0) {
        nextLbl.textContent = `NEXT SLIDE (${deck.nextIndex + 1} / ${deck.count})`;
        nextImg.src = `/api/slides/img?id=${encodeURIComponent(deck.id)}&index=${deck.nextIndex}&t=${Date.now()}`;
      } else {
        nextLbl.textContent = 'END OF DECK';
        nextImg.removeAttribute('src');
      }
    } else {
      curImg.removeAttribute('src');
      nextImg.removeAttribute('src');
      nextLbl.textContent = 'NEXT SLIDE';
    }
  }
}

async function pollSlides() {
  if (mode !== 'slides') return;
  try {
    const r = await fetch('/api/slides');
    slidesState = await r.json();
    renderSlides();
  } catch (e) {}
}

async function slideCmd(act, index) {
  if (!selectedSlideDeckId) return;
  try {
    let url = `/api/slides?id=${encodeURIComponent(selectedSlideDeckId)}&act=${encodeURIComponent(act)}`;
    if (typeof index === 'number') url += `&index=${index}`;
    const r = await fetch(url, { method: 'POST' });
    slidesState = await r.json();
    renderSlides();
  } catch (e) {}
}

setInterval(pollSlides, 800);

// ==================== WEB REMOTE CG TAB ====================
let cgState = null;
function escHtml(s) { return String(s || '').replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;').replace(/""/g,'&quot;'); }

async function pollCg() {
  if (mode !== 'cg') return;
  if (document.activeElement && document.activeElement.classList.contains('cg-txt-inp')) return;
  try {
    const r = await fetch('/api/localcg/pages', { cache: 'no-store' });
    cgState = await r.json();
    renderCg();
  } catch (e) {}
}

function renderCg() {
  const grid = document.getElementById('cgGrid');
  const badge = document.getElementById('cgOnAirBadge');
  if (!grid || !cgState || !cgState.pages) return;
  const onCnt = cgState.onAirCount || 0;
  badge.textContent = onCnt > 0 ? `● ${onCnt} ON AIR` : 'All OFF';
  badge.style.color = onCnt > 0 ? '#4ade80' : '#94a3b8';

  grid.innerHTML = cgState.pages.map(p => {
    const on = !!p.onAir;
    const tl = p.hasTimeline ? `<span style=""font-size:10px;background:#1e3a8a;color:#93c5fd;padding:2px 6px;border-radius:4px;margin-left:6px;"">🎬 Timeline</span>` : '';
    const dataRow = p.hasData ? `<div style=""display:flex;align-items:center;gap:6px;margin-top:6px;"">
      <button class=""reorg-btn"" onclick=""cgRow('${escHtml(p.id)}','prev')"">◀</button>
      <span style=""font-size:11px;color:#94a3b8;flex:1;text-align:center;"">Row ${p.rowIndex + 1} / ${p.rowCount}</span>
      <button class=""reorg-btn"" onclick=""cgRow('${escHtml(p.id)}','next')"">▶</button>
    </div>` : '';
    const txts = (p.texts || []).slice(0, 3).map(t => `<div style=""display:flex;gap:4px;margin-top:5px;"">
      <input class=""cg-txt-inp"" id=""cgtx_${escHtml(p.id)}_${escHtml(t.id)}"" value=""${escHtml(t.text)}"" placeholder=""${escHtml(t.name)}"" style=""flex:1;min-width:0;background:#0b1120;color:#fff;border:1px solid #334155;border-radius:5px;padding:4px 6px;font-size:11px;"">
      <button class=""reorg-btn"" onclick=""cgSaveText('${escHtml(p.id)}','${escHtml(t.id)}')"">Set</button>
    </div>`).join('');
    return `<div style=""background:var(--card);border:2px solid ${on ? '#22c55e' : 'var(--border)'};border-radius:10px;padding:10px;display:flex;flex-direction:column;gap:6px;"">
      <div style=""display:flex;justify-content:space-between;align-items:center;gap:6px;"">
        <div style=""font-size:13px;font-weight:800;color:#fff;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;"">${p.index}. ${escHtml(p.name)}${tl}</div>
      </div>
      <button onclick=""cgToggle('${escHtml(p.id)}')"" style=""width:100%;padding:10px;border:none;border-radius:8px;font-size:13px;font-weight:900;cursor:pointer;color:#fff;background:${on ? '#16a34a' : '#334155'};"">${on ? '● ON AIR (Tap to Take OFF)' : 'TAKE ON AIR'}</button>
      ${dataRow}${txts}
    </div>`;
  }).join('');
}

async function cgToggle(id) {
  try {
    await fetch(`/api/localcg/toggle?page=${encodeURIComponent(id)}&state=toggle`, { method: 'POST' });
    pollCg();
  } catch (e) {}
}
async function cgClearAll() {
  try {
    await fetch('/api/localcg/toggle?page=__all__&state=off', { method: 'POST' });
    pollCg();
  } catch (e) {}
}
async function cgRow(id, act) {
  try {
    await fetch(`/api/localcg/row?page=${encodeURIComponent(id)}&action=${encodeURIComponent(act)}`, { method: 'POST' });
    pollCg();
  } catch (e) {}
}
async function cgSaveText(pageId, elId) {
  const inp = document.getElementById(`cgtx_${pageId}_${elId}`);
  if (!inp) return;
  try {
    await fetch('/api/localcg/text', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ page: pageId, el: elId, text: inp.value }) });
    inp.blur();
    pollCg();
  } catch (e) {}
}
setInterval(pollCg, 1200);

// ==================== WEB REMOTE AUDIO MIXER TAB ====================
let audioState = null;
let audioDraggingKey = null;

async function pollAudio() {
  if (mode !== 'audio') return;
  try {
    const r = await fetch('/api/audiomixer', { cache: 'no-store' });
    audioState = await r.json();
    renderAudio();
  } catch (e) {}
}

function renderAudio() {
  if (!audioState) return;
  const mVu = Math.min(100, Math.max(audioState.masterL || 0, audioState.masterR || 0));
  const mBar = document.getElementById('masterVuBar');
  if (mBar) mBar.style.width = mVu + '%';
  if (audioDraggingKey !== 'MASTER') {
    const ms = document.getElementById('masterSlider');
    const ml = document.getElementById('masterGainLbl');
    if (ms) ms.value = audioState.masterGain ?? 1.0;
    if (ml) ml.textContent = Math.round((audioState.masterGain ?? 1.0) * 100) + '%';
  }

  const grid = document.getElementById('audioGrid');
  if (!grid || !audioState.channels) return;
  if (audioDraggingKey && audioDraggingKey !== 'MASTER') return;

  grid.innerHTML = audioState.channels.map(c => {
    const pct = Math.round((c.gain ?? 1.0) * 100);
    const vu = Math.min(100, Math.max(c.l || 0, c.r || 0));
    const st = (c.state || 'OFF').toUpperCase();
    const dot = c.onAir ? '#22c55e' : '#475569';
    const afvBtn = c.supportsAfv ? `<button onclick=""setAudio('${escHtml(c.key)}',null,'AFV')"" style=""flex:1;padding:6px 0;border:none;border-radius:6px;font-size:11px;font-weight:800;cursor:pointer;color:#fff;background:${st==='AFV'?'#d97706':'#334155'};"">AFV</button>` : '';
    return `<div style=""background:var(--card);border:1px solid ${c.onAir ? '#22c55e' : 'var(--border)'};border-radius:10px;padding:10px;display:flex;flex-direction:column;gap:6px;"">
      <div style=""display:flex;justify-content:space-between;align-items:center;gap:6px;"">
        <span style=""font-size:12px;font-weight:800;color:#fff;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;""><span style=""color:${dot};"">●</span> ${escHtml(c.name)}</span>
        <span id=""albl_${escHtml(c.key)}"" style=""font-family:Consolas,monospace;font-size:11px;color:#93c5fd;font-weight:700;"">${pct}%</span>
      </div>
      <div style=""height:6px;background:#0f172a;border-radius:3px;overflow:hidden;""><div style=""height:100%;width:${vu}%;background:linear-gradient(90deg,#22c55e,#eab308,#ef4444);""></div></div>
      <input type=""range"" min=""0"" max=""2"" step=""0.02"" value=""${c.gain}"" onpointerdown=""audioDraggingKey='${escHtml(c.key)}'"" onpointerup=""audioDraggingKey=null"" oninput=""onChanSlider('${escHtml(c.key)}',this.value)"" style=""width:100%;accent-color:#38bdf8;"">
      <div style=""display:flex;gap:5px;"">
        <button onclick=""setAudio('${escHtml(c.key)}',null,'ON')"" style=""flex:1;padding:6px 0;border:none;border-radius:6px;font-size:11px;font-weight:800;cursor:pointer;color:#fff;background:${st==='ON'?'#16a34a':'#334155'};"">ON</button>
        ${afvBtn}
        <button onclick=""setAudio('${escHtml(c.key)}',null,'OFF')"" style=""flex:1;padding:6px 0;border:none;border-radius:6px;font-size:11px;font-weight:800;cursor:pointer;color:#fff;background:${st==='OFF'?'#b91c1c':'#334155'};"">OFF</button>
      </div>
    </div>`;
  }).join('');
}

let audioDebounce = null;
function onMasterSliderInput(v) {
  audioDraggingKey = 'MASTER';
  const ml = document.getElementById('masterGainLbl');
  if (ml) ml.textContent = Math.round(v * 100) + '%';
  clearTimeout(audioDebounce);
  audioDebounce = setTimeout(() => { setAudio('MASTER', parseFloat(v), null); audioDraggingKey = null; }, 60);
}
function onChanSlider(key, v) {
  const lbl = document.getElementById('albl_' + key);
  if (lbl) lbl.textContent = Math.round(v * 100) + '%';
  clearTimeout(audioDebounce);
  audioDebounce = setTimeout(() => { setAudio(key, parseFloat(v), null); }, 60);
}
async function setAudio(key, gain, state) {
  try {
    let url = `/api/audiomixer?key=${encodeURIComponent(key)}`;
    if (gain !== null && gain !== undefined) url += `&gain=${gain}`;
    if (state) url += `&state=${encodeURIComponent(state)}`;
    const r = await fetch(url, { method: 'POST' });
    audioState = await r.json();
    renderAudio();
  } catch (e) {}
}
setInterval(pollAudio, 350);
window.addEventListener('keydown', ev => {
  if (mode !== 'slides') return;
  if (ev.code === 'ArrowRight' || ev.code === 'PageDown' || ev.code === 'Space') { ev.preventDefault(); slideCmd('next'); }
  else if (ev.code === 'ArrowLeft' || ev.code === 'PageUp') { ev.preventDefault(); slideCmd('prev'); }
  else if (ev.code === 'Home') { ev.preventDefault(); slideCmd('first'); }
  else if (ev.code === 'End') { ev.preventDefault(); slideCmd('last'); }
});
</script>
</body>
</html>";

        private const string CaptionsHtmlPage = @"<!DOCTYPE html>
<html lang=""en"">
<head>
<meta charset=""utf-8"">
<meta name=""viewport"" content=""width=device-width,initial-scale=1"">
<title>DeckLink Switcher — Live Browser Captions (STT)</title>
<style>
  body { margin:0; padding:20px; background:#0b1120; color:#f1f5f9; font-family:'Nirmala UI','Segoe UI',Arial,sans-serif; max-width:760px; margin:auto; }
  h2 { color:#38bdf8; margin:0 0 12px; }
  .bar { display:flex; flex-wrap:wrap; gap:10px; align-items:center; margin-bottom:14px; }
  select, button { height:38px; border-radius:6px; border:1px solid #334155; font-size:14px; padding:0 12px; }
  select { background:#1e293b; color:#fff; }
  button { cursor:pointer; font-weight:700; color:#fff; background:#2563eb; border:none; }
  button.stop { background:#dc2626; }
  button.sec { background:#475569; }
  #status { font-size:13px; color:#93c5fd; margin-bottom:12px; }
  #box { min-height:110px; background:#000; border:1px solid #334155; border-radius:8px; padding:16px; font-size:24px; line-height:1.4; text-align:center; }
  #interim { color:#facc15; }
  .hint { margin-top:14px; font-size:12px; color:#94a3b8; }
</style>
</head>
<body>
  <h2>💬 Live Browser Speech-to-Text → PGM Captions</h2>
  <div class=""bar"">
    <select id=""lang"">
      <option value=""mr-IN"">Marathi (मराठी) [mr-IN]</option>
      <option value=""hi-IN"">Hindi (हिन्दी) [hi-IN]</option>
      <option value=""en-IN"">English (India) [en-IN]</option>
      <option value=""en-US"">English (US) [en-US]</option>
      <option value=""gu-IN"">Gujarati (ગુજરાતી) [gu-IN]</option>
      <option value=""ta-IN"">Tamil (தமிழ்) [ta-IN]</option>
      <option value=""te-IN"">Telugu (తెలుగు) [te-IN]</option>
      <option value=""bn-IN"">Bengali (বাংলা) [bn-IN]</option>
      <option value=""kn-IN"">Kannada (ಕನ್ನಡ) [kn-IN]</option>
      <option value=""ml-IN"">Malayalam (മലയാളം) [ml-IN]</option>
      <option value=""pa-IN"">Punjabi (ਪੰਜਾਬੀ) [pa-IN]</option>
      <option value=""ur-IN"">Urdu (اردو) [ur-IN]</option>
    </select>
    <button id=""btnToggle"">🎤 Start Listening</button>
    <button id=""btnClear"" class=""sec"">Clear PGM</button>
  </div>
  <div id=""status"">Ready — select language (e.g. Marathi) and click Start Listening in Chrome or Edge.</div>
  <div id=""box""><span id=""finalTxt""></span> <span id=""interim""></span></div>
  <div class=""hint"">Keep this tab open while speaking. All recognized speech is sent live to DeckLink Switcher PGM Captions.</div>
<script>
const params = new URLSearchParams(location.search);
const langSel = document.getElementById('lang');
if (params.get('lang')) langSel.value = params.get('lang');
const btnToggle = document.getElementById('btnToggle');
const statusEl = document.getElementById('status');
const finalEl = document.getElementById('finalTxt');
const interimEl = document.getElementById('interim');

const SR = window.SpeechRecognition || window.webkitSpeechRecognition;
let rec = null, running = false;

async function pushCaption(text, isFinal) {
  try {
    await fetch('/api/captions?final=' + (isFinal ? '1' : '0'), {
      method: 'POST',
      headers: { 'Content-Type': 'text/plain; charset=utf-8' },
      body: text
    });
  } catch (e) {}
}

document.getElementById('btnClear').onclick = async () => {
  finalEl.textContent = ''; interimEl.textContent = '';
  await fetch('/api/captions?clear=1', { method: 'POST' });
};

function startRec() {
  if (!SR) { statusEl.textContent = 'Web Speech API not supported in this browser. Please open in Chrome or Edge.'; return; }
  rec = new SR();
  rec.lang = langSel.value;
  rec.continuous = true;
  rec.interimResults = true;
  rec.onstart = () => { running = true; btnToggle.textContent = '■ Stop Listening'; btnToggle.classList.add('stop'); statusEl.textContent = 'Listening (' + rec.lang + ') — streaming live to PGM...'; };
  rec.onerror = (e) => { statusEl.textContent = 'Speech error: ' + e.error; };
  rec.onend = () => { if (running) { try { rec.start(); } catch {} } };
  rec.onresult = (ev) => {
    let interim = '';
    for (let i = ev.resultIndex; i < ev.results.length; i++) {
      const t = ev.results[i][0].transcript;
      if (ev.results[i].isFinal) {
        finalEl.textContent = t;
        interimEl.textContent = '';
        pushCaption(t, true);
      } else {
        interim += t;
      }
    }
    if (interim) {
      interimEl.textContent = interim;
      pushCaption(interim, false);
    }
  };
  rec.start();
}

function stopRec() {
  running = false;
  if (rec) { try { rec.stop(); } catch {} rec = null; }
  btnToggle.textContent = '🎤 Start Listening';
  btnToggle.classList.remove('stop');
  statusEl.textContent = 'Stopped.';
}

btnToggle.onclick = () => running ? stopRec() : startRec();
langSel.onchange = () => { if (running) { stopRec(); startRec(); } };
</script>
</body>
</html>";
    }
}

