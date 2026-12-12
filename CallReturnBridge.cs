using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using CefSharp;
using CefSharp.OffScreen;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Streams scaled Program (PGM) video (JPEG) and per-call Mix-Minus 48kHz stereo PCM audio
    /// directly into hidden CefSharp VDO.Ninja return-feed publishers via ExecuteJavaScriptAsync,
    /// avoiding Chromium localhost WebSocket / Local Network Access restrictions.
    /// </summary>
    internal static class CallReturnBridge
    {
        private static readonly object _pumpLock = new();
        private static volatile bool _running;
        private static CancellationTokenSource? _cts;

        private static readonly ConcurrentDictionary<string, CallReturnPublisher> _publishers = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object _frame640Lock = new();
        private static readonly byte[] _latestPgm640 = new byte[640 * 360 * 4];
        private static volatile bool _hasPgm640;
        private static long _lastUyvyConvertTick;

        public static Func<string, byte[]?>? ResolveCustomReturnUyvy1080 { get; set; }

        public static bool HasAnyActivePublisher() => !_publishers.IsEmpty;

        private static unsafe void ConvertUyvy1080ToBgra640(byte[] uyvy1080, byte[] dst640)
        {
            fixed (byte* pSrc = uyvy1080)
            fixed (byte* pDst = dst640)
            {
                const int srcStride = 1920 * 2;
                int dstIdx = 0;
                for (int dy = 0; dy < 360; dy++)
                {
                    byte* row = pSrc + (dy * 3) * srcStride;
                    for (int dx = 0; dx < 640; dx++)
                    {
                        int sx = dx * 3;
                        int pairBase = (sx & ~1) * 2;
                        int u = row[pairBase] - 128;
                        int v = row[pairBase + 2] - 128;
                        int y = ((sx & 1) == 0 ? row[pairBase + 1] : row[pairBase + 3]) - 16;
                        if (y < 0) y = 0;

                        int c = 298 * y;
                        int r = (c + 409 * v + 128) >> 8;
                        int g = (c - 100 * u - 208 * v + 128) >> 8;
                        int b = (c + 516 * u + 128) >> 8;

                        pDst[dstIdx++] = (byte)(b < 0 ? 0 : (b > 255 ? 255 : b));
                        pDst[dstIdx++] = (byte)(g < 0 ? 0 : (g > 255 ? 255 : g));
                        pDst[dstIdx++] = (byte)(r < 0 ? 0 : (r > 255 ? 255 : r));
                        pDst[dstIdx++] = 255;
                    }
                }
            }
        }

        public static void UpdatePgmCompositedUyvy1080(byte[] uyvy1080)
        {
            if (_publishers.IsEmpty || uyvy1080 == null || uyvy1080.Length < 1920 * 1080 * 2) return;
            long now = Environment.TickCount64;
            if (now - Interlocked.Read(ref _lastUyvyConvertTick) < 28) return;
            Interlocked.Exchange(ref _lastUyvyConvertTick, now);

            lock (_frame640Lock)
            {
                ConvertUyvy1080ToBgra640(uyvy1080, _latestPgm640);
                _hasPgm640 = true;
            }
        }

        public static void RegisterPublisher(string callId, CallReturnPublisher pub)
        {
            _publishers[callId] = pub;
            EnsurePumpStarted();
        }

        public static void UnregisterPublisher(string callId, CallReturnPublisher pub)
        {
            if (_publishers.TryGetValue(callId, out var current) && ReferenceEquals(current, pub))
            {
                _publishers.TryRemove(callId, out _);
            }
        }

        private static void EnsurePumpStarted()
        {
            lock (_pumpLock)
            {
                if (_running) return;
                _cts = new CancellationTokenSource();
                _running = true;
                var ct = _cts.Token;
                _ = Task.Run(() => VideoPumpLoopAsync(ct), ct);
                MainWindow.Log("[CallReturnBridge] Started direct PGM return video pump");
            }
        }

        public static void Shutdown()
        {
            lock (_pumpLock)
            {
                _running = false;
                try { _cts?.Cancel(); } catch { }
                _publishers.Clear();
            }
        }

        public static bool HasActiveReturnClient(string callId)
        {
            return _publishers.TryGetValue(callId, out var p) && p.IsReady;
        }

        public static void PushReturnAudio(string callId, short[] stereoPcm, int sampleCount)
        {
            if (!_running || sampleCount <= 0) return;
            if (!_publishers.TryGetValue(callId, out var pub) || !pub.IsReady) return;

            byte[] bytes = new byte[sampleCount * 2];
            Buffer.BlockCopy(stereoPcm, 0, bytes, 0, bytes.Length);
            string b64 = Convert.ToBase64String(bytes);
            pub.PushAudioBase64(b64);
        }

        private static async Task VideoPumpLoopAsync(CancellationToken ct)
        {
            const int targetW = 640;
            const int targetH = 360;

            using var dstBmp = new Bitmap(targetW, targetH, PixelFormat.Format32bppRgb);

            ImageCodecInfo? jpegCodec = null;
            foreach (var c in ImageCodecInfo.GetImageEncoders())
            {
                if (c.MimeType == "image/jpeg") { jpegCodec = c; break; }
            }
            using var encParams = new EncoderParameters(1);
            encParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 68L);

            using var ms = new MemoryStream(65536);
            byte[] local640 = new byte[targetW * targetH * 4];
            byte[] custom640 = new byte[targetW * targetH * 4];
            var tickCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            string EncodeBgra640ToJpegBase64(byte[]? bgra640)
            {
                if (bgra640 != null)
                {
                    var rect = new Rectangle(0, 0, targetW, targetH);
                    var bd = dstBmp.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                    try
                    {
                        Marshal.Copy(bgra640, 0, bd.Scan0, bgra640.Length);
                    }
                    finally
                    {
                        dstBmp.UnlockBits(bd);
                    }
                }
                else
                {
                    using var g = Graphics.FromImage(dstBmp);
                    g.Clear(Color.FromArgb(18, 22, 30));
                }

                ms.Position = 0;
                ms.SetLength(0);
                if (jpegCodec != null)
                    dstBmp.Save(ms, jpegCodec, encParams);
                else
                    dstBmp.Save(ms, ImageFormat.Jpeg);

                return Convert.ToBase64String(ms.GetBuffer(), 0, (int)ms.Length);
            }

            while (!ct.IsCancellationRequested && _running)
            {
                try
                {
                    if (_publishers.IsEmpty)
                    {
                        await Task.Delay(200, ct);
                        continue;
                    }

                    tickCache.Clear();

                    foreach (var kvp in _publishers)
                    {
                        var pub = kvp.Value;
                        if (!pub.IsReady) continue;

                        string srcKey = string.IsNullOrWhiteSpace(pub.ReturnSourceKey) ? "PGM" : pub.ReturnSourceKey;
                        if (!tickCache.TryGetValue(srcKey, out string? b64))
                        {
                            if (string.Equals(srcKey, "PGM", StringComparison.OrdinalIgnoreCase))
                            {
                                bool gotFrame = false;
                                if (_hasPgm640)
                                {
                                    lock (_frame640Lock)
                                    {
                                        Buffer.BlockCopy(_latestPgm640, 0, local640, 0, local640.Length);
                                        gotFrame = true;
                                    }
                                }
                                b64 = EncodeBgra640ToJpegBase64(gotFrame ? local640 : null);
                            }
                            else
                            {
                                byte[]? customUyvy = ResolveCustomReturnUyvy1080?.Invoke(srcKey);
                                if (customUyvy != null && customUyvy.Length >= 1920 * 1080 * 2)
                                {
                                    ConvertUyvy1080ToBgra640(customUyvy, custom640);
                                    b64 = EncodeBgra640ToJpegBase64(custom640);
                                }
                                else
                                {
                                    b64 = EncodeBgra640ToJpegBase64(null);
                                }
                            }
                            tickCache[srcKey] = b64;
                        }
                        pub.PushVideoBase64(b64);
                    }

                    await Task.Delay(33, ct); // ~30 fps
                }
                catch (OperationCanceledException) { break; }
                catch { await Task.Delay(100, ct); }
            }
        }

        public static string BuildVirtualMediaScript()
        {
            return @"
(function() {
    if (window.__dlsReturnInstalled) return;
    window.__dlsReturnInstalled = true;
    console.log('[dlsReturn] installed (direct bridge)');

    const W = 1280, H = 720;
    const canvas = document.createElement('canvas');
    canvas.width = W;
    canvas.height = H;
    const ctx = canvas.getContext('2d');
    ctx.fillStyle = '#12161e';
    ctx.fillRect(0, 0, W, H);

    // Keep canvas ticking before first frame so captureStream emits frames immediately
    let hasVideoFrame = false;
    setInterval(function() {
        if (!hasVideoFrame) {
            ctx.fillStyle = '#12161e';
            ctx.fillRect(0, 0, 2, 2);
        }
    }, 100);

    let decoding = false;
    window.__dlsPushVideo = function(b64) {
        if (decoding) return;
        decoding = true;
        const bin = atob(b64);
        const u8 = new Uint8Array(bin.length);
        for (let i = 0; i < bin.length; i++) u8[i] = bin.charCodeAt(i);
        const blob = new Blob([u8], { type: 'image/jpeg' });
        createImageBitmap(blob).then(function(bmp) {
            hasVideoFrame = true;
            ctx.drawImage(bmp, 0, 0, W, H);
            bmp.close();
            decoding = false;
        }).catch(function() { decoding = false; });
    };

    let audioCtx = null;
    let audioDest = null;
    let ringL = new Float32Array(48000);
    let ringR = new Float32Array(48000);
    let rWrite = 0, rRead = 0, rCount = 0;

    function ensureAudioGraph() {
        if (audioCtx) {
            if (audioCtx.state === 'suspended') audioCtx.resume().catch(function(){});
            return audioDest.stream;
        }
        const AC = window.AudioContext || window.webkitAudioContext;
        audioCtx = new AC({ sampleRate: 48000 });
        audioDest = audioCtx.createMediaStreamDestination();

        const proc = audioCtx.createScriptProcessor(1024, 0, 2);
        proc.onaudioprocess = function(ev) {
            const outL = ev.outputBuffer.getChannelData(0);
            const outR = ev.outputBuffer.getChannelData(1);
            const n = outL.length;
            const avail = Math.min(n, rCount);
            for (let i = 0; i < avail; i++) {
                outL[i] = ringL[rRead];
                outR[i] = ringR[rRead];
                rRead = (rRead + 1) % 48000;
            }
            rCount -= avail;
            for (let i = avail; i < n; i++) {
                outL[i] = 0;
                outR[i] = 0;
            }
        };
        proc.connect(audioDest);
        window.__dlsKeepAliveProc = proc;
        return audioDest.stream;
    }

    window.__dlsPushAudio = function(b64) {
        const bin = atob(b64);
        const u8 = new Uint8Array(bin.length);
        for (let i = 0; i < bin.length; i++) u8[i] = bin.charCodeAt(i);
        const i16 = new Int16Array(u8.buffer);
        const frames = i16.length >> 1;
        if (rCount > 9600) {
            const drop = rCount - 4800;
            rRead = (rRead + drop) % 48000;
            rCount -= drop;
        }
        for (let i = 0; i < frames; i++) {
            if (rCount < 48000) {
                ringL[rWrite] = i16[i * 2] / 32768.0;
                ringR[rWrite] = i16[i * 2 + 1] / 32768.0;
                rWrite = (rWrite + 1) % 48000;
                rCount++;
            }
        }
    };

    const vStream = canvas.captureStream(30);
    const md = navigator.mediaDevices || {};
    md.enumerateDevices = async function() {
        return [
            { deviceId: 'dls-pgm-video', kind: 'videoinput', label: 'DecklinkSwitcher Program', groupId: 'dls' },
            { deviceId: 'dls-mix-minus', kind: 'audioinput', label: 'DecklinkSwitcher Mix-Minus', groupId: 'dls' }
        ];
    };
    md.getUserMedia = async function(constraints) {
        console.log('[dlsReturn] getUserMedia called', JSON.stringify(constraints || {}));
        const tracks = [];
        if (!constraints || constraints.video) {
            const vt = vStream.getVideoTracks()[0];
            if (vt) tracks.push(vt);
        }
        if (!constraints || constraints.audio) {
            const aStream = ensureAudioGraph();
            const at = aStream.getAudioTracks()[0];
            if (at) tracks.push(at);
        }
        return new MediaStream(tracks);
    };
    if (!navigator.mediaDevices) {
        Object.defineProperty(navigator, 'mediaDevices', { value: md, configurable: true });
    }
})();";
        }
    }

    /// <summary>
    /// Hidden CefSharp OffScreen browser that publishes Program Video + Mix-Minus Audio
    /// back into the VDO.Ninja call room as the host return feed.
    /// </summary>
    internal sealed class CallReturnPublisher : IDisposable
    {
        private readonly string _callId;
        public volatile string ReturnSourceKey = "PGM";
        private ChromiumWebBrowser? _browser;
        private volatile bool _isDisposed;
        private volatile bool _isRunning;
        private volatile bool _isLoaded;
        private int _videoBusy;

        public Action<string>? OnStatusChanged;
        public bool IsReady => _isRunning && !_isDisposed && _isLoaded && _browser != null && !_browser.IsDisposed;

        public CallReturnPublisher(string callId)
        {
            _callId = callId;
        }

        public void PushVideoBase64(string b64)
        {
            if (!IsReady) return;
            if (Interlocked.CompareExchange(ref _videoBusy, 1, 0) != 0) return;
            try
            {
                _browser?.ExecuteScriptAsync($"if(window.__dlsPushVideo)window.__dlsPushVideo('{b64}');");
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _videoBusy, 0);
            }
        }

        public void PushAudioBase64(string b64)
        {
            if (!IsReady) return;
            try
            {
                _browser?.ExecuteScriptAsync($"if(window.__dlsPushAudio)window.__dlsPushAudio('{b64}');");
            }
            catch { }
        }

        public async Task StartAsync(string returnPublishUrl)
        {
            if (_isDisposed || string.IsNullOrWhiteSpace(returnPublishUrl)) return;
            Stop();
            _isRunning = true;
            _isLoaded = false;

            if (!HtmlBrowserSource.EnsureCefInitializedStatic($"Return_{_callId}"))
            {
                OnStatusChanged?.Invoke("RET ERR");
                return;
            }

            try
            {
                var browserSettings = new BrowserSettings
                {
                    WindowlessFrameRate = 30
                };

                var browser = new ChromiumWebBrowser("about:blank", browserSettings, requestContext: null, automaticallyCreateBrowser: false)
                {
                    Size = new Size(1280, 720)
                };

                var initTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                browser.BrowserInitialized += (_, __) => initTcs.TrySetResult(true);

                var windowInfo = new WindowInfo();
                windowInfo.SetAsWindowless(IntPtr.Zero);
                browser.CreateBrowser(windowInfo, browserSettings);
                if (browser.IsBrowserInitialized) initTcs.TrySetResult(true);

                await initTcs.Task;
                if (!_isRunning || _isDisposed) { browser.Dispose(); return; }

                browser.GetBrowserHost()?.SetAudioMuted(true);

                string script = CallReturnBridge.BuildVirtualMediaScript();

                browser.ConsoleMessage += (_, e) =>
                {
                    if (e.Message.Contains("dlsReturn", StringComparison.OrdinalIgnoreCase) || e.Level == LogSeverity.Error)
                    {
                        MainWindow.Log($"[CallReturnPublisher:{_callId}] console: {e.Message}");
                    }
                };

                browser.FrameLoadStart += (_, e) =>
                {
                    if (!_isRunning || !e.Frame.IsMain) return;
                    if (e.Url.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return;
                    e.Frame.ExecuteJavaScriptAsync(script);
                };

                browser.FrameLoadEnd += (_, e) =>
                {
                    if (!_isRunning || !e.Frame.IsMain) return;
                    if (e.Url.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return;
                    e.Frame.ExecuteJavaScriptAsync(script);
                    _isLoaded = true;
                    CallReturnBridge.RegisterPublisher(_callId, this);
                    OnStatusChanged?.Invoke("RET LIVE");
                };

                _browser = browser;
                browser.Load(returnPublishUrl);
                OnStatusChanged?.Invoke("RET ON");
            }
            catch (Exception ex)
            {
                MainWindow.Log($"[CallReturnPublisher:{_callId}] Start error: {ex.Message}");
                OnStatusChanged?.Invoke("RET ERR");
            }
        }

        public void Stop()
        {
            _isRunning = false;
            _isLoaded = false;
            CallReturnBridge.UnregisterPublisher(_callId, this);
            var b = _browser;
            _browser = null;
            if (b != null)
            {
                try { b.Dispose(); } catch { }
            }
            OnStatusChanged?.Invoke("RET OFF");
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            Stop();
        }
    }
}
