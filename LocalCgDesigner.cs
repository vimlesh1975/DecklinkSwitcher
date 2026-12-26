using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace DecklinkSwitcher
{
    public sealed class CgElement
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N").Substring(0, 8);
        public string Name { get; set; } = "Element";
        public string Kind { get; set; } = "Text"; // "Rect", "Ellipse", "Line", "Text", "Image", "Clock"
        public bool Visible { get; set; } = true;
        public string VisibleWhenColumn { get; set; } = ""; // hide element when this data column is empty
        public string GroupId { get; set; } = ""; // optional group id for grouped selection/movement

        // 1920x1080 design coordinates
        public double X { get; set; } = 120;
        public double Y { get; set; } = 820;
        public double W { get; set; } = 720;
        public double H { get; set; } = 110;
        public double RotationDeg { get; set; } = 0; // -360..360 degrees around element center

        // Text / Clock
        public string Text { get; set; } = "Broadcast Headline";
        public string ClockFormat { get; set; } = "HH:mm:ss";
        public string FontFamily { get; set; } = "Segoe UI";
        public double FontSize { get; set; } = 44;
        public bool Bold { get; set; } = true;
        public bool Italic { get; set; } = false;
        public string TextAlign { get; set; } = "Left"; // "Left", "Center", "Right"
        public string VerticalAlign { get; set; } = "Middle"; // "Top", "Middle", "Bottom"
        public string TextColorHex { get; set; } = "#FFFFFF";
        public string OutlineColorHex { get; set; } = "#000000";
        public double OutlineWidth { get; set; } = 0; // 0 = no outline
        public bool DropShadow { get; set; } = true;
        public double ShadowOffsetX { get; set; } = 3;
        public double ShadowOffsetY { get; set; } = 3;
        public double ShadowBlur { get; set; } = 0; // 0..12 px soft shadow
        public double LetterSpacing { get; set; } = 0; // extra px between characters
        public bool ShrinkToFit { get; set; } = false;
        public double MinFontSize { get; set; } = 16;
        public bool AutoSizeBackground { get; set; } = false;
        public double BgPadX { get; set; } = 24;
        public double BgPadY { get; set; } = 10;

        // Fill / Border / Shape
        public string FillHex { get; set; } = "#0F172A";
        public string GradientHex { get; set; } = ""; // optional gradient end color
        public string BorderHex { get; set; } = "#38BDF8";
        public double BorderWidth { get; set; } = 0;
        public double CornerRadius { get; set; } = 10;
        public double Opacity { get; set; } = 1.0; // 0..1

        // Flare / Sheen / Glow effects on boxes & shapes
        public static readonly string[] FlareEffectTypes =
        {
            "None",
            "Sheen",
            "DualSheen",
            "EdgeGlint",
            "CornerSparkle",
            "PulseGlow",
            "OuterGlow",
            "NeonBorder",
            "ShimmerWave"
        };
        public string FlareEffect { get; set; } = "None";
        public string FlareColorHex { get; set; } = "#FFFFFF";
        public double FlareIntervalSec { get; set; } = 4.0; // seconds per cycle (1..30)
        public double FlareIntensity { get; set; } = 0.75; // 0.1..1.0

        public bool HasFlare => !string.IsNullOrWhiteSpace(FlareEffect) &&
                                !string.Equals(FlareEffect, "None", StringComparison.OrdinalIgnoreCase);

        public bool IsContinuousFlare =>
            string.Equals(FlareEffect, "PulseGlow", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(FlareEffect, "OuterGlow", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(FlareEffect, "NeonBorder", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(FlareEffect, "ShimmerWave", StringComparison.OrdinalIgnoreCase);

        public bool NeedsOuterFlarePad =>
            string.Equals(FlareEffect, "EdgeGlint", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(FlareEffect, "OuterGlow", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(FlareEffect, "NeonBorder", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(FlareEffect, "CornerSparkle", StringComparison.OrdinalIgnoreCase);

        // Image
        public string ImagePath { get; set; } = "";

        // Countdown / Stopwatch Timer & ProgressBar
        public int TimerDurationSec { get; set; } = 300; // default 5:00
        public bool TimerCountUp { get; set; } = false;  // false = Countdown, true = Count-up Stopwatch
        public bool TimerRunning { get; set; } = true;
        public long TimerAnchorUtcTicks { get; set; } = 0; // UTC ticks when started/reset
        public double ProgressPercent { get; set; } = 65;  // 0..100 for ProgressBar
        public bool ProgressShowPercent { get; set; } = true;

        // Per-element animation & loop
        public static readonly string[] ElementAnimationTypes =
        {
            "Page", "None", "Fade", "SlideLeft", "SlideRight", "SlideUp", "SlideDown", "WipeLeft", "WipeRight", "ZoomIn"
        };
        public static readonly string[] ElementOutAnimationTypes =
        {
            "Same", "None", "Fade", "SlideLeft", "SlideRight", "SlideUp", "SlideDown", "WipeLeft", "WipeRight", "ZoomIn"
        };
        public static readonly string[] ElementEasingTypes =
        {
            "Page", "EaseOutCubic", "Linear", "EaseInCubic", "EaseInOutCubic", "EaseOutBack", "EaseOutBounce"
        };
        public string AnimationType { get; set; } = "Page"; // "Page" = inherit page animation
        public string AnimationOutType { get; set; } = "Same"; // "Same" = mirror AnimationType
        public string EasingType { get; set; } = "Page"; // "Page" = inherit page easing
        public int AnimationDurationMs { get; set; } = 450;
        public int AnimationDelayMs { get; set; } = 0; // staggered entrance delay (ms)
        public double LoopIntervalSec { get; set; } = 0; // 0 = no loop, >0 = animate out & back in every N seconds
        public bool StayStaticOnRoller { get; set; } = false; // on Roller pages, keep this element pinned instead of scrolling

        public string[] GetTextSlides()
        {
            if (string.IsNullOrEmpty(Text)) return new[] { "" };
            var parts = Text.Split(new[] { "\r\n---\r\n", "\n---\n", "\r\n---", "\n---", "---\r\n", "---\n" }, StringSplitOptions.None);
            if (parts.Length <= 1) return new[] { Text };
            var cleaned = parts.Select(p => p.Trim()).Where(p => p.Length > 0).ToArray();
            return cleaned.Length > 0 ? cleaned : new[] { Text };
        }

        public CgElement Clone()
        {
            var c = (CgElement)MemberwiseClone();
            c.Id = Guid.NewGuid().ToString("N").Substring(0, 8);
            return c;
        }
    }

    public sealed class CgPage
    {
        public static readonly string[] AnimationTypes =
        {
            "None", "Fade", "SlideLeft", "SlideRight", "SlideUp", "SlideDown", "WipeLeft", "WipeRight", "ZoomIn"
        };
        public static readonly string[] OutAnimationTypes =
        {
            "Same", "None", "Fade", "SlideLeft", "SlideRight", "SlideUp", "SlideDown", "WipeLeft", "WipeRight", "ZoomIn"
        };
        public static readonly string[] EasingTypes =
        {
            "EaseOutCubic", "Linear", "EaseInCubic", "EaseInOutCubic", "EaseOutBack", "EaseOutBounce"
        };

        public string Id { get; set; } = Guid.NewGuid().ToString("N").Substring(0, 8);
        public string Name { get; set; } = "Untitled CG";
        public string PageType { get; set; } = "Standard"; // "Standard", "Roller", "Crawl"
        public double RollerSpeedPxPerSec { get; set; } = 90; // 20..400 px/sec
        public int RollerHeightPx { get; set; } = 2160; // 1080..12000 px tall canvas for Roller pages
        public int CrawlWidthPx { get; set; } = 3840; // 1920..16000 px wide canvas for Crawl pages
        public bool RollerLoop { get; set; } = false;
        public string AnimationType { get; set; } = "SlideLeft";
        public string AnimationOutType { get; set; } = "Same";
        public string EasingType { get; set; } = "EaseOutCubic";
        public int AnimationDurationMs { get; set; } = 450;
        public string DataSourcePathOrUrl { get; set; } = ""; // optional CSV file path or Google Sheet URL
        public int DataRowIndex { get; set; } = 0;
        public double DataAutoAdvanceSec { get; set; } = 0; // 0 = off, >0 = auto-step row every N seconds when on air
        public int DataRefreshIntervalSec { get; set; } = 0; // 0 = manual only, >0 = auto-refresh data source every N seconds
        public List<CgElement> Elements { get; set; } = new();

        public bool IsRoller => string.Equals(PageType, "Roller", StringComparison.OrdinalIgnoreCase);
        public bool IsCrawl => string.Equals(PageType, "Crawl", StringComparison.OrdinalIgnoreCase);
        public bool IsScrollingPage => IsRoller || IsCrawl;
        public bool HasLiveClock => Elements.Any(e => e.Visible && (
            string.Equals(e.Kind, "Clock", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(e.Kind, "Timer", StringComparison.OrdinalIgnoreCase)));
        public bool HasPerElementAnimation => !IsScrollingPage && Elements.Any(e => e.Visible && (
            (!string.IsNullOrWhiteSpace(e.AnimationType) && !string.Equals(e.AnimationType, "Page", StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrWhiteSpace(e.AnimationOutType) && !string.Equals(e.AnimationOutType, "Same", StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrWhiteSpace(e.EasingType) && !string.Equals(e.EasingType, "Page", StringComparison.OrdinalIgnoreCase))
            || e.AnimationDelayMs > 0
            || e.LoopIntervalSec > 0.1));

        public bool HasAnimatedGif => Elements.Any(e =>
            e.Visible &&
            string.Equals(e.Kind, "Image", StringComparison.OrdinalIgnoreCase) &&
            LocalCgGifDecoder.IsAnimatedGif(LocalCgBrandKitStore.ResolveImage(LocalCgDataBinder.ResolveText(this, e.ImagePath ?? ""))));
        public bool HasFlareEffect => !IsScrollingPage && Elements.Any(e => e.Visible && e.HasFlare);

        public CgPage Clone(string? newName = null) => new()
        {
            Id = Guid.NewGuid().ToString("N").Substring(0, 8),
            Name = newName ?? (Name + " Copy"),
            PageType = PageType,
            RollerSpeedPxPerSec = RollerSpeedPxPerSec,
            RollerHeightPx = RollerHeightPx,
            CrawlWidthPx = CrawlWidthPx,
            RollerLoop = RollerLoop,
            AnimationType = AnimationType,
            AnimationOutType = AnimationOutType,
            EasingType = EasingType,
            AnimationDurationMs = AnimationDurationMs,
            DataSourcePathOrUrl = DataSourcePathOrUrl,
            DataRowIndex = DataRowIndex,
            DataAutoAdvanceSec = DataAutoAdvanceSec,
            DataRefreshIntervalSec = DataRefreshIntervalSec,
            Elements = Elements.Select(e => e.Clone()).ToList()
        };
    }

    public sealed class DecodedGif
    {
        public Bitmap[] Frames { get; init; } = Array.Empty<Bitmap>();
        public int[] DelaysMs { get; init; } = Array.Empty<int>();
        public int TotalDurationMs { get; init; }
    }

    public static class LocalCgGifDecoder
    {
        private static readonly object _lock = new();
        private static readonly Dictionary<string, (long Stamp, DecodedGif? Gif)> _cache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Queue<string> _order = new();
        private const int MaxCachedGifs = 12;
        private const int MaxGifFrames = 60;
        private const int MaxGifDim = 720;

        public static bool IsAnimatedGif(string? resolvedPathOrUrl)
        {
            var g = TryGetAnimatedGif(resolvedPathOrUrl);
            return g != null && g.Frames.Length > 1;
        }

        public static int GetFrameIndexAtTime(DecodedGif gif, long nowTicks)
        {
            if (gif.Frames.Length <= 1 || gif.TotalDurationMs <= 0) return 0;
            long ms = (long)((nowTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency) % gif.TotalDurationMs);
            if (ms < 0) ms += gif.TotalDurationMs;
            int acc = 0;
            for (int i = 0; i < gif.DelaysMs.Length; i++)
            {
                acc += gif.DelaysMs[i];
                if (ms < acc) return i;
            }
            return gif.Frames.Length - 1;
        }

        public static DecodedGif? TryGetAnimatedGif(string? resolvedPathOrUrl)
        {
            if (string.IsNullOrWhiteSpace(resolvedPathOrUrl)) return null;
            bool isUrl = resolvedPathOrUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                         resolvedPathOrUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

            // Fast extension pre-check for local files to avoid opening PNG/JPG/BMP
            if (!isUrl)
            {
                if (!resolvedPathOrUrl.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)) return null;
                if (!File.Exists(resolvedPathOrUrl)) return null;
            }

            long stamp = 0;
            if (!isUrl)
            {
                try { stamp = File.GetLastWriteTimeUtc(resolvedPathOrUrl).Ticks; }
                catch { return null; }
            }

            lock (_lock)
            {
                if (_cache.TryGetValue(resolvedPathOrUrl, out var hit) && hit.Stamp == stamp)
                    return hit.Gif;
            }

            DecodedGif? decoded = null;
            try
            {
                byte[]? bytes = isUrl
                    ? LocalCgDataBinder.GetOrFetchImageBytes(resolvedPathOrUrl)
                    : File.ReadAllBytes(resolvedPathOrUrl);
                if (bytes != null && bytes.Length > 6 && bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F')
                {
                    using var ms = new MemoryStream(bytes);
                    using var img = System.Drawing.Image.FromStream(ms);
                    var dim = new FrameDimension(img.FrameDimensionsList[0]);
                    int rawCount = img.GetFrameCount(dim);
                    if (rawCount > 1)
                    {
                        byte[]? delayBytes = null;
                        try
                        {
                            var prop = img.GetPropertyItem(0x5100); // PropertyTagFrameDelay
                            delayBytes = prop?.Value;
                        }
                        catch { }

                        // Subsample evenly if GIF has more than MaxGifFrames while preserving exact timing
                        int step = rawCount > MaxGifFrames ? (int)Math.Ceiling(rawCount / (double)MaxGifFrames) : 1;
                        int outCount = (rawCount + step - 1) / step;

                        int outW = img.Width;
                        int outH = img.Height;
                        if (outW > MaxGifDim || outH > MaxGifDim)
                        {
                            double scale = Math.Min(MaxGifDim / (double)outW, MaxGifDim / (double)outH);
                            outW = Math.Max(2, (int)Math.Round(outW * scale));
                            outH = Math.Max(2, (int)Math.Round(outH * scale));
                        }

                        var delays = new int[outCount];
                        var frames = new Bitmap[outCount];
                        int totalMs = 0;

                        for (int oi = 0; oi < outCount; oi++)
                        {
                            int srcStart = oi * step;
                            int srcEnd = Math.Min(rawCount, srcStart + step);
                            int combinedDelay = 0;
                            for (int si = srcStart; si < srcEnd; si++)
                            {
                                int dMs = 100;
                                if (delayBytes != null && (si * 4 + 3) < delayBytes.Length)
                                {
                                    int centisec = BitConverter.ToInt32(delayBytes, si * 4);
                                    dMs = centisec <= 1 ? 100 : Math.Clamp(centisec * 10, 20, 10000);
                                }
                                combinedDelay += dMs;
                            }
                            delays[oi] = Math.Clamp(combinedDelay, 20, 10000);
                            totalMs += delays[oi];

                            img.SelectActiveFrame(dim, srcStart);
                            var frameBmp = new Bitmap(outW, outH, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            using (var fg = Graphics.FromImage(frameBmp))
                            {
                                fg.Clear(System.Drawing.Color.Transparent);
                                fg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                                fg.DrawImage(img, 0, 0, outW, outH);
                            }
                            frames[oi] = frameBmp;
                        }

                        decoded = new DecodedGif
                        {
                            Frames = frames,
                            DelaysMs = delays,
                            TotalDurationMs = Math.Max(20, totalMs)
                        };
                    }
                }
            }
            catch
            {
                decoded = null;
            }

            lock (_lock)
            {
                if (_cache.TryGetValue(resolvedPathOrUrl, out var old) && old.Gif != null)
                {
                    foreach (var f in old.Gif.Frames) { try { f.Dispose(); } catch { } }
                }
                else
                {
                    _order.Enqueue(resolvedPathOrUrl);
                    while (_order.Count > MaxCachedGifs)
                    {
                        string evict = _order.Dequeue();
                        if (_cache.TryGetValue(evict, out var ev) && ev.Gif != null)
                        {
                            foreach (var f in ev.Gif.Frames) { try { f.Dispose(); } catch { } }
                        }
                        _cache.Remove(evict);
                    }
                }
                _cache[resolvedPathOrUrl] = (stamp, decoded);
            }

            return decoded;
        }
    }

    public sealed class CgDataTable
    {
        public string Source { get; init; } = "";
        public List<string> Headers { get; init; } = new();
        public List<Dictionary<string, string>> Rows { get; init; } = new();
    }

    public enum CgDataStatus
    {
        Unloaded,
        Loading,
        Online,
        Offline
    }

    public static class LocalCgDataBinder
    {
        private sealed class CacheEntry
        {
            public CgDataTable? Table; // Last good rows (preserved when a refresh fails)
            public CgDataStatus Status = CgDataStatus.Unloaded;
            public string LastError = "";
            public DateTime NextRetryUtc = DateTime.MinValue;
            public Task<CgDataTable?>? InFlightTask;
        }

        private static readonly object _cacheLock = new();
        private static readonly Dictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly System.Net.Http.HttpClient _http = CreateHttpClient();
        private static readonly TimeSpan FailureRetryBackoff = TimeSpan.FromSeconds(30);

        private static System.Net.Http.HttpClient CreateHttpClient()
        {
            var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "DecklinkSwitcher/1.0");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, text/csv, text/plain, */*");
            return client;
        }

        /// <summary>
        /// Raised on a thread-pool thread whenever an async load/refresh completes (success or failure).
        /// </summary>
        public static event Action<string>? DataUpdated;

        public static string NormalizeGoogleSheetCsvUrl(string input)
        {
            string s = (input ?? "").Trim();
            if (s.StartsWith("http", StringComparison.OrdinalIgnoreCase) &&
                s.Contains("docs.google.com/spreadsheets/d/", StringComparison.OrdinalIgnoreCase) &&
                !s.Contains("output=csv", StringComparison.OrdinalIgnoreCase) &&
                !s.Contains("format=csv", StringComparison.OrdinalIgnoreCase))
            {
                int idx = s.IndexOf("/d/", StringComparison.OrdinalIgnoreCase);
                if (idx > 0)
                {
                    int start = idx + 3;
                    int end = s.IndexOf('/', start);
                    string id = end > start ? s.Substring(start, end - start) : s.Substring(start);
                    string gid = "";
                    int gidIdx = s.IndexOf("gid=", StringComparison.OrdinalIgnoreCase);
                    if (gidIdx > 0)
                    {
                        string tail = s.Substring(gidIdx + 4);
                        gid = "&gid=" + new string(tail.TakeWhile(char.IsDigit).ToArray());
                    }
                    return $"https://docs.google.com/spreadsheets/d/{id}/export?format=csv{gid}";
                }
            }
            return s;
        }

        public static CgDataStatus GetStatus(string? source, out string lastError)
        {
            lastError = "";
            if (string.IsNullOrWhiteSpace(source)) return CgDataStatus.Unloaded;
            lock (_cacheLock)
            {
                if (_cache.TryGetValue(source.Trim(), out var entry))
                {
                    lastError = entry.LastError;
                    return entry.Status;
                }
            }
            return CgDataStatus.Unloaded;
        }

        public static CgDataTable? GetCached(string? source)
        {
            if (string.IsNullOrWhiteSpace(source)) return null;
            lock (_cacheLock)
            {
                return _cache.TryGetValue(source.Trim(), out var entry) ? entry.Table : null;
            }
        }

        /// <summary>
        /// Triggers an asynchronous load in the background without blocking the caller.
        /// Respects the 30-second retry backoff after failures unless forceReload is true.
        /// </summary>
        public static void TriggerLoadInBackground(string? source, bool forceReload = false)
        {
            if (string.IsNullOrWhiteSpace(source)) return;
            _ = EnsureLoadedAsync(source, forceReload);
        }

        /// <summary>
        /// Asynchronously loads or refreshes the data source. Keeps the last good rows on failure,
        /// backs off for 30 seconds after a failure before auto-retrying, and notifies DataUpdated.
        /// </summary>
        public static Task<CgDataTable?> EnsureLoadedAsync(string? source, bool forceReload = false, bool respectOfflineBackoff = false)
        {
            if (string.IsNullOrWhiteSpace(source))
                return Task.FromResult<CgDataTable?>(null);

            string key = source.Trim();
            CacheEntry entry;
            lock (_cacheLock)
            {
                if (!_cache.TryGetValue(key, out entry!))
                {
                    entry = new CacheEntry();
                    _cache[key] = entry;
                }

                if (entry.InFlightTask != null)
                    return entry.InFlightTask;

                if (!forceReload)
                {
                    if (entry.Status == CgDataStatus.Online && entry.Table != null)
                        return Task.FromResult<CgDataTable?>(entry.Table);

                    if (entry.Status == CgDataStatus.Offline && DateTime.UtcNow < entry.NextRetryUtc)
                        return Task.FromResult<CgDataTable?>(entry.Table);
                }
                else if (respectOfflineBackoff && entry.Status == CgDataStatus.Offline && DateTime.UtcNow < entry.NextRetryUtc)
                {
                    return Task.FromResult<CgDataTable?>(entry.Table);
                }

                if (entry.Table == null)
                    entry.Status = CgDataStatus.Loading;

                entry.InFlightTask = LoadCoreAsync(key, entry);
                return entry.InFlightTask;
            }
        }

        private static async Task<CgDataTable?> LoadCoreAsync(string key, CacheEntry entry)
        {
            try
            {
                string rawText;
                if (key.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    string url = NormalizeGoogleSheetCsvUrl(key);
                    rawText = await _http.GetStringAsync(url).ConfigureAwait(false);
                }
                else if (File.Exists(key))
                {
                    rawText = await File.ReadAllTextAsync(key).ConfigureAwait(false);
                }
                else
                {
                    throw new FileNotFoundException("Data file not found.", key);
                }

                var table = TryParseJson(key, rawText, out var jsonTable) ? jsonTable! : ParseCsv(key, rawText);
                lock (_cacheLock)
                {
                    entry.Table = table;
                    entry.Status = CgDataStatus.Online;
                    entry.LastError = "";
                    entry.NextRetryUtc = DateTime.MinValue;
                    entry.InFlightTask = null;
                }
                try { DataUpdated?.Invoke(key); } catch { }
                return table;
            }
            catch (Exception ex)
            {
                CgDataTable? lastGood;
                lock (_cacheLock)
                {
                    // Preserve entry.Table (last good rows) on failure and wait 30s before auto-retrying
                    entry.Status = CgDataStatus.Offline;
                    entry.LastError = ex.Message;
                    entry.NextRetryUtc = DateTime.UtcNow + FailureRetryBackoff;
                    entry.InFlightTask = null;
                    lastGood = entry.Table;
                }
                try { DataUpdated?.Invoke(key); } catch { }
                return lastGood;
            }
        }

        private static readonly System.Text.RegularExpressions.Regex PlaceholderRegex =
            new(@"\{\{([^{}|]+?)(?:\|([^{}]*))?\}\}", System.Text.RegularExpressions.RegexOptions.Compiled);

        private sealed class ImageCacheEntry
        {
            public byte[]? Bytes;
            public DateTime NextRetryUtc = DateTime.MinValue;
            public bool InFlight = false;
        }
        private static readonly Dictionary<string, ImageCacheEntry> _imageCache = new(StringComparer.OrdinalIgnoreCase);

        public static byte[]? GetOrFetchImageBytes(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            string key = url.Trim();
            ImageCacheEntry entry;
            lock (_cacheLock)
            {
                if (!_imageCache.TryGetValue(key, out entry!))
                {
                    entry = new ImageCacheEntry();
                    _imageCache[key] = entry;
                }
                if (entry.Bytes != null) return entry.Bytes;
                if (entry.InFlight || DateTime.UtcNow < entry.NextRetryUtc) return null;
                entry.InFlight = true;
            }

            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    byte[] data = await _http.GetByteArrayAsync(key).ConfigureAwait(false);
                    lock (_cacheLock)
                    {
                        entry.Bytes = data;
                        entry.NextRetryUtc = DateTime.MinValue;
                        entry.InFlight = false;
                    }
                    try { DataUpdated?.Invoke(key); } catch { }
                }
                catch
                {
                    lock (_cacheLock)
                    {
                        entry.NextRetryUtc = DateTime.UtcNow + FailureRetryBackoff;
                        entry.InFlight = false;
                    }
                }
            });
            return null;
        }

        private static readonly System.Text.RegularExpressions.Regex DotIndexRegex =
            new(@"\.(\d+)(?=\.|$)", System.Text.RegularExpressions.RegexOptions.Compiled);

        private static string NormalizeFieldPath(string? raw)
        {
            string s = (raw ?? "").Trim();
            if (s.StartsWith("$.")) s = s.Substring(2);
            else if (s.StartsWith("$[")) s = s.Substring(1);
            // Allow both candidates.0.name and candidates[0].name to resolve to the same key
            if (s.Contains('.'))
                s = DotIndexRegex.Replace(s, "[$1]");
            return s;
        }

        private static bool TryGetRowValue(Dictionary<string, string> row, string rawCol, out string value)
        {
            string col = rawCol.Trim();
            string norm = NormalizeFieldPath(col);
            foreach (var kv in row)
            {
                string k = kv.Key?.Trim() ?? "";
                if (string.Equals(k, col, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(k, norm, StringComparison.OrdinalIgnoreCase))
                {
                    value = kv.Value;
                    return true;
                }
            }
            value = "";
            return false;
        }

        public static bool IsColumnNonEmpty(CgPage? page, string? columnName)
        {
            if (page == null || string.IsNullOrWhiteSpace(columnName)) return true;
            if (string.IsNullOrWhiteSpace(page.DataSourcePathOrUrl)) return true;
            var table = GetCached(page.DataSourcePathOrUrl);
            TriggerLoadInBackground(page.DataSourcePathOrUrl);
            if (table == null || table.Rows.Count == 0) return false;
            int rowIdx = Math.Clamp(page.DataRowIndex, 0, table.Rows.Count - 1);
            string col = columnName.Trim().Trim('{', '}').Trim();
            return TryGetRowValue(table.Rows[rowIdx], col, out var val) && !string.IsNullOrWhiteSpace(val);
        }

        public static List<string> FindMissingColumns(CgPage? page, string? text)
        {
            var missing = new List<string>();
            if (page == null || string.IsNullOrWhiteSpace(page.DataSourcePathOrUrl) || string.IsNullOrEmpty(text) || !text.Contains("{{"))
                return missing;

            var table = GetCached(page.DataSourcePathOrUrl);
            if (table == null || table.Headers.Count == 0) return missing;

            var headerSet = new HashSet<string>(table.Headers.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h.Trim()), StringComparer.OrdinalIgnoreCase);
            foreach (System.Text.RegularExpressions.Match m in PlaceholderRegex.Matches(text))
            {
                string col = m.Groups[1].Value.Trim();
                string norm = NormalizeFieldPath(col);
                if (!string.IsNullOrEmpty(col) && !headerSet.Contains(col) && !headerSet.Contains(norm) && !missing.Contains(col, StringComparer.OrdinalIgnoreCase))
                    missing.Add(col);
            }
            return missing;
        }

        public static string ResolveText(CgPage? page, string text)
        {
            if (page == null || string.IsNullOrEmpty(text) || !text.Contains("{{"))
                return text;

            if (string.IsNullOrWhiteSpace(page.DataSourcePathOrUrl))
            {
                // Still honor {{Name|default}} / strip raw {{Name}} so raw placeholders never go on air
                return PlaceholderRegex.Replace(text, m => m.Groups[2].Success ? m.Groups[2].Value : "");
            }

            var table = GetCached(page.DataSourcePathOrUrl);
            TriggerLoadInBackground(page.DataSourcePathOrUrl);

            Dictionary<string, string>? row = null;
            if (table != null && table.Rows.Count > 0)
            {
                int rowIdx = Math.Clamp(page.DataRowIndex, 0, table.Rows.Count - 1);
                row = table.Rows[rowIdx];
            }

            return PlaceholderRegex.Replace(text, m =>
            {
                string col = m.Groups[1].Value.Trim();
                string defVal = m.Groups[2].Success ? m.Groups[2].Value : "";
                if (row != null && TryGetRowValue(row, col, out var val))
                    return !string.IsNullOrEmpty(val) ? val : defVal;
                return defVal;
            });
        }

        private static bool TryParseJson(string source, string rawText, out CgDataTable? table)
        {
            table = null;
            if (string.IsNullOrWhiteSpace(rawText)) return false;
            string trimmed = rawText.TrimStart();
            if (!trimmed.StartsWith("{") && !trimmed.StartsWith("["))
                return false;

            try
            {
                using var doc = JsonDocument.Parse(rawText);
                var headers = new List<string>();
                var headerSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var rows = new List<Dictionary<string, string>>();

                void AddHeader(string key)
                {
                    if (!string.IsNullOrWhiteSpace(key) && headerSet.Add(key))
                        headers.Add(key);
                }

                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    FlattenJsonElement(doc.RootElement, "", row, 0, 500);
                    foreach (var k in row.Keys) AddHeader(k);
                    if (row.Count > 0) rows.Add(row);
                }
                else if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (item.ValueKind == JsonValueKind.Object || item.ValueKind == JsonValueKind.Array)
                        {
                            FlattenJsonElement(item, "", row, 0, 500);
                        }
                        else
                        {
                            row["value"] = JsonScalarToString(item);
                        }
                        foreach (var k in row.Keys) AddHeader(k);
                        rows.Add(row);
                    }
                }
                else
                {
                    return false;
                }

                table = new CgDataTable { Source = source, Headers = headers, Rows = rows };
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string JsonScalarToString(JsonElement el) => el.ValueKind switch
        {
            JsonValueKind.String => el.GetString() ?? "",
            JsonValueKind.Number => el.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null => "",
            _ => el.GetRawText()
        };

        private static void FlattenJsonElement(JsonElement el, string prefix, Dictionary<string, string> target, int depth, int maxFields)
        {
            if (depth > 10 || target.Count >= maxFields) return;

            switch (el.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var prop in el.EnumerateObject())
                    {
                        if (target.Count >= maxFields) break;
                        string key = string.IsNullOrEmpty(prefix) ? prop.Name : $"{prefix}.{prop.Name}";
                        FlattenJsonElement(prop.Value, key, target, depth + 1, maxFields);
                    }
                    break;

                case JsonValueKind.Array:
                    int idx = 0;
                    foreach (var item in el.EnumerateArray())
                    {
                        if (target.Count >= maxFields) break;
                        string key = string.IsNullOrEmpty(prefix) ? $"[{idx}]" : $"{prefix}[{idx}]";
                        FlattenJsonElement(item, key, target, depth + 1, maxFields);
                        idx++;
                    }
                    break;

                default:
                    if (!string.IsNullOrEmpty(prefix))
                        target[prefix] = JsonScalarToString(el);
                    break;
            }
        }

        private static CgDataTable ParseCsv(string source, string csv)
        {
            var rowsRaw = new List<List<string>>();
            var curRow = new List<string>();
            var sb = new System.Text.StringBuilder();
            bool inQuotes = false;

            for (int i = 0; i < csv.Length; i++)
            {
                char ch = csv[i];
                if (inQuotes)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < csv.Length && csv[i + 1] == '"') { sb.Append('"'); i++; }
                        else inQuotes = false;
                    }
                    else sb.Append(ch);
                }
                else
                {
                    if (ch == '"') inQuotes = true;
                    else if (ch == ',') { curRow.Add(sb.ToString()); sb.Clear(); }
                    else if (ch == '\r') { }
                    else if (ch == '\n')
                    {
                        curRow.Add(sb.ToString()); sb.Clear();
                        if (curRow.Any(c => !string.IsNullOrWhiteSpace(c))) rowsRaw.Add(curRow);
                        curRow = new List<string>();
                    }
                    else sb.Append(ch);
                }
            }
            curRow.Add(sb.ToString());
            if (curRow.Any(c => !string.IsNullOrWhiteSpace(c))) rowsRaw.Add(curRow);

            var headers = new List<string>();
            var dictRows = new List<Dictionary<string, string>>();
            if (rowsRaw.Count > 0)
            {
                foreach (var h in rowsRaw[0]) headers.Add(h.Trim().TrimStart('\uFEFF'));
                for (int r = 1; r < rowsRaw.Count; r++)
                {
                    var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int c = 0; c < headers.Count; c++)
                        d[headers[c]] = c < rowsRaw[r].Count ? rowsRaw[r][c].Trim() : "";
                    dictRows.Add(d);
                }
            }
            return new CgDataTable { Source = source, Headers = headers, Rows = dictRows };
        }
    }

    public static class LocalCgStore
    {
        private static readonly object _ioLock = new();
        private static bool _loggedRefusal = false;

        public static bool LastLoadFailed { get; private set; }
        public static string LastLoadError { get; private set; } = "";

        public static string StorePath => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DecklinkSwitcher",
            "local_cg_pages.json");

        public static string BackupPath => StorePath + ".bak";

        public static List<CgPage> LoadPages()
        {
            lock (_ioLock)
            {
                LastLoadFailed = false;
                LastLoadError = "";
                _loggedRefusal = false;

                if (!File.Exists(StorePath))
                {
                    if (File.Exists(BackupPath))
                    {
                        var fromBak = TryReadPages(BackupPath, out _);
                        if (fromBak != null) return fromBak;
                    }
                    return CreateDefaultTemplates();
                }

                var pages = TryReadPages(StorePath, out string? primaryErr);
                if (pages != null)
                    return pages;

                // Primary file failed to read/parse: try .bak copy before falling back
                if (File.Exists(BackupPath))
                {
                    var bakPages = TryReadPages(BackupPath, out _);
                    if (bakPages != null)
                    {
                        MainWindow.Log($"[LocalCG] Primary local_cg_pages.json was unreadable ({primaryErr}); recovered {bakPages.Count} page(s) from .bak.");
                        return bakPages;
                    }
                }

                // Both failed: keep defaults in memory, but refuse to overwrite the corrupt file on disk
                LastLoadFailed = true;
                LastLoadError = primaryErr ?? "Corrupt or unreadable local_cg_pages.json";
                MainWindow.Log($"[LocalCG] ERROR: Failed to load {StorePath} ({LastLoadError}). Using defaults in memory and refusing to overwrite the existing file.");
                return CreateDefaultTemplates();
            }
        }

        private static List<CgPage>? TryReadPages(string path, out string? error)
        {
            error = null;
            try
            {
                string raw = File.ReadAllText(path);
                var pages = JsonSerializer.Deserialize<List<CgPage>>(raw);
                if (pages != null && pages.Count > 0) return pages;
                error = "File contained no pages";
                return null;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        public static void SavePages(List<CgPage> pages, bool allowOverwriteCorrupt = false)
        {
            lock (_ioLock)
            {
                if (LastLoadFailed && !allowOverwriteCorrupt)
                {
                    if (!_loggedRefusal)
                    {
                        _loggedRefusal = true;
                        MainWindow.Log($"[LocalCG] Save skipped to protect unreadable file: {StorePath}");
                    }
                    return;
                }

                try
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(StorePath)!);
                    var json = JsonSerializer.Serialize(pages, new JsonSerializerOptions { WriteIndented = true });
                    string tmpPath = StorePath + ".tmp";
                    File.WriteAllText(tmpPath, json);

                    if (File.Exists(StorePath))
                    {
                        File.Replace(tmpPath, StorePath, BackupPath, ignoreMetadataErrors: true);
                    }
                    else
                    {
                        File.Move(tmpPath, StorePath);
                    }

                    LastLoadFailed = false;
                    LastLoadError = "";
                }
                catch (Exception ex)
                {
                    MainWindow.Log($"[LocalCG] SavePages failed: {ex.Message}");
                }
            }
        }

        public static List<CgPage> CreateDefaultTemplates() => new()
        {
            new CgPage
            {
                Name = "News Lower Third",
                AnimationType = "SlideLeft",
                AnimationDurationMs = 450,
                Elements = new List<CgElement>
                {
                    new CgElement { Name = "BG Bar", Kind = "Rect", X = 90, Y = 855, W = 820, H = 132, FillHex = "#0F172A", GradientHex = "#1E293B", CornerRadius = 12, Opacity = 0.92, BorderHex = "#38BDF8", BorderWidth = 2 },
                    new CgElement { Name = "Accent Strip", Kind = "Rect", X = 90, Y = 855, W = 14, H = 132, FillHex = "#38BDF8", CornerRadius = 4, Opacity = 1.0 },
                    new CgElement { Name = "Speaker Name", Kind = "Text", X = 126, Y = 868, W = 760, H = 58, Text = "ALEX RIVERA", FontSize = 44, Bold = true, TextColorHex = "#FFFFFF", FillHex = "", Opacity = 1.0 },
                    new CgElement { Name = "Speaker Role", Kind = "Text", X = 126, Y = 926, W = 760, H = 48, Text = "Senior Broadcast Producer  •  Live Studio A", FontSize = 26, Bold = false, TextColorHex = "#7DD3FC", FillHex = "", Opacity = 1.0 }
                }
            },
            new CgPage
            {
                Name = "Corner LIVE + Clock Bug",
                AnimationType = "SlideDown",
                AnimationDurationMs = 350,
                Elements = new List<CgElement>
                {
                    new CgElement { Name = "LIVE Pill", Kind = "Rect", X = 1600, Y = 58, W = 120, H = 52, FillHex = "#DC2626", CornerRadius = 8, Opacity = 0.96 },
                    new CgElement { Name = "LIVE Text", Kind = "Text", X = 1600, Y = 62, W = 120, H = 44, Text = "● LIVE", FontSize = 26, Bold = true, TextAlign = "Center", TextColorHex = "#FFFFFF", FillHex = "" },
                    new CgElement { Name = "Clock Pill", Kind = "Rect", X = 1726, Y = 58, W = 138, H = 52, FillHex = "#0F172A", CornerRadius = 8, Opacity = 0.90, BorderHex = "#475569", BorderWidth = 1 },
                    new CgElement { Name = "Live Clock", Kind = "Clock", X = 1726, Y = 62, W = 138, H = 44, ClockFormat = "HH:mm:ss", FontFamily = "Consolas", FontSize = 25, Bold = true, TextAlign = "Center", TextColorHex = "#E2E8F0", FillHex = "" }
                }
            },
            new CgPage
            {
                Name = "Full-Width Breaking Banner",
                AnimationType = "WipeLeft",
                AnimationDurationMs = 500,
                Elements = new List<CgElement>
                {
                    new CgElement { Name = "Banner BG", Kind = "Rect", X = 60, Y = 910, W = 1800, H = 104, FillHex = "#0B1120", GradientHex = "#1E293B", CornerRadius = 10, Opacity = 0.94, BorderHex = "#EF4444", BorderWidth = 2 },
                    new CgElement { Name = "Badge BG", Kind = "Rect", X = 60, Y = 910, W = 310, H = 104, FillHex = "#DC2626", GradientHex = "#991B1B", CornerRadius = 10, Opacity = 1.0 },
                    new CgElement { Name = "Badge Label", Kind = "Text", X = 60, Y = 930, W = 310, H = 64, Text = "BREAKING", FontSize = 42, Bold = true, TextAlign = "Center", TextColorHex = "#FFFFFF", FillHex = "" },
                    new CgElement { Name = "Headline", Kind = "Text", X = 394, Y = 930, W = 1440, H = 64, Text = "LIVE COVERAGE CONTINUES FROM MAIN ARENA", FontSize = 40, Bold = true, TextColorHex = "#FFFFFF", FillHex = "" }
                }
            },
            new CgPage
            {
                Name = "Dual Guest Nameplates",
                AnimationType = "SlideUp",
                AnimationDurationMs = 450,
                Elements = new List<CgElement>
                {
                    new CgElement { Name = "Left Pill", Kind = "Rect", X = 80, Y = 900, W = 540, H = 84, FillHex = "#0F172A", CornerRadius = 10, Opacity = 0.90, BorderHex = "#38BDF8", BorderWidth = 2 },
                    new CgElement { Name = "Left Name", Kind = "Text", X = 100, Y = 916, W = 500, H = 52, Text = "HOST — STUDIO", FontSize = 32, Bold = true, TextAlign = "Center", TextColorHex = "#FFFFFF", FillHex = "" },
                    new CgElement { Name = "Right Pill", Kind = "Rect", X = 1300, Y = 900, W = 540, H = 84, FillHex = "#0F172A", CornerRadius = 10, Opacity = 0.90, BorderHex = "#22C55E", BorderWidth = 2 },
                    new CgElement { Name = "Right Name", Kind = "Text", X = 1320, Y = 916, W = 500, H = 52, Text = "GUEST — REMOTE", FontSize = 32, Bold = true, TextAlign = "Center", TextColorHex = "#FFFFFF", FillHex = "" }
                }
            }
        };
    }

    public static class LocalCgRenderer
    {
        private static string[]? _installedFontNames;
        public static string[] InstalledFontNames
        {
            get
            {
                if (_installedFontNames != null) return _installedFontNames;
                try
                {
                    using var ifc = new System.Drawing.Text.InstalledFontCollection();
                    _installedFontNames = ifc.Families
                        .Select(f => f.Name)
                        .Where(n => !string.IsNullOrWhiteSpace(n))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                }
                catch
                {
                    _installedFontNames = new[] { "Segoe UI", "Nirmala UI", "Arial", "Impact", "Consolas", "Georgia", "Verdana" };
                }
                return _installedFontNames;
            }
        }

        public static Bitmap RenderPage1080(CgPage page)
        {
            var bmp = new Bitmap(1920, 1080, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.Clear(System.Drawing.Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            foreach (var el in page.Elements)
            {
                if (!el.Visible) continue;
                string? firstSlide = string.Equals(el.Kind, "Text", StringComparison.OrdinalIgnoreCase)
                    ? LocalCgDataBinder.ResolveText(page, el.GetTextSlides()[0])
                    : null;
                DrawElement(g, el, 0f, 0f, firstSlide, null, page);
            }

            return bmp;
        }

        private static RectangleF ComputeAutoSizedRect(Graphics g, CgElement el, string? resolvedText, float? overrideHeight)
        {
            float baseX = (float)el.X;
            float baseY = (float)el.Y;
            float baseW = Math.Max(4f, (float)el.W);
            float baseH = Math.Max(4f, overrideHeight ?? (float)el.H);
            if (!el.AutoSizeBackground ||
                (!string.Equals(el.Kind, "Text", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(el.Kind, "Clock", StringComparison.OrdinalIgnoreCase)))
                return new RectangleF(baseX, baseY, baseW, baseH);

            string content = string.Equals(el.Kind, "Clock", StringComparison.OrdinalIgnoreCase)
                ? FormatClock(el.ClockFormat)
                : (resolvedText ?? el.Text ?? "");
            if (string.IsNullOrWhiteSpace(content))
                return new RectangleF(baseX, baseY, baseW, baseH);

            var style = System.Drawing.FontStyle.Regular;
            if (el.Bold) style |= System.Drawing.FontStyle.Bold;
            if (el.Italic) style |= System.Drawing.FontStyle.Italic;
            float fontSize = (float)Math.Clamp(el.FontSize, 10, 260);
            string fam = LocalCgBrandKitStore.ResolveFont(el.FontFamily);
            float padX = (float)Math.Clamp(el.BgPadX, 0, 200);
            float padY = (float)Math.Clamp(el.BgPadY, 0, 120);

            try
            {
                using var font = new Font(fam, fontSize, style, GraphicsUnit.Pixel);
                bool isSingleLine = !content.Contains('\n') && !content.Contains('\r');
                SizeF sz;
                if (isSingleLine)
                {
                    using var sfMeasure = new StringFormat(StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces);
                    sz = g.MeasureString(content, font, int.MaxValue, sfMeasure);
                    if (Math.Abs(el.LetterSpacing) > 0.1)
                        sz.Width += (float)(Math.Max(0, content.Length - 1) * el.LetterSpacing);
                }
                else
                {
                    using var sf = new StringFormat(StringFormatFlags.MeasureTrailingSpaces) { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near };
                    sz = g.MeasureString(content, font, 1880, sf);
                }

                float outlineExtra = el.OutlineWidth > 0.2 ? (float)(el.OutlineWidth * 2.0) : 0f;
                float bgW = Math.Clamp((float)Math.Ceiling(sz.Width) + padX * 2f + outlineExtra + 8f, 24f, 16000f);
                float bgH = Math.Clamp((float)Math.Ceiling(sz.Height) + padY * 2f + outlineExtra + 4f, 24f, 12000f);

                float newX = el.TextAlign switch
                {
                    "Center" => baseX + (baseW - bgW) * 0.5f,
                    "Right" => baseX + (baseW - bgW),
                    _ => baseX
                };
                float newY = el.VerticalAlign switch
                {
                    "Top" => baseY,
                    "Bottom" => baseY + (baseH - bgH),
                    _ => baseY + (baseH - bgH) * 0.5f
                };
                return new RectangleF(newX, newY, bgW, bgH);
            }
            catch
            {
                return new RectangleF(baseX, baseY, baseW, baseH);
            }
        }

        public static (Bitmap Bitmap, int OriginX, int OriginY) RenderSingleElementTight(CgElement el, string? overrideText = null, CgPage? page = null, int gifFrameIndex = -1, double? flarePhaseOverride = null)
        {
            string? resolved = overrideText != null && page != null ? LocalCgDataBinder.ResolveText(page, overrideText) : overrideText;
            RectangleF bounds = new((float)el.X, (float)el.Y, Math.Max(8f, (float)el.W), Math.Max(8f, (float)el.H));
            if (el.AutoSizeBackground && (string.Equals(el.Kind, "Text", StringComparison.OrdinalIgnoreCase) || string.Equals(el.Kind, "Clock", StringComparison.OrdinalIgnoreCase)))
            {
                using var tmp = new Bitmap(8, 8, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using var tg = Graphics.FromImage(tmp);
                tg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                bounds = ComputeAutoSizedRect(tg, el, resolved, null);
            }

            if (Math.Abs(el.RotationDeg) > 0.05)
            {
                double rad = el.RotationDeg * Math.PI / 180.0;
                double cos = Math.Abs(Math.Cos(rad));
                double sin = Math.Abs(Math.Sin(rad));
                float newW = (float)(bounds.Width * cos + bounds.Height * sin);
                float newH = (float)(bounds.Width * sin + bounds.Height * cos);
                float cx = bounds.X + bounds.Width * 0.5f;
                float cy = bounds.Y + bounds.Height * 0.5f;
                bounds = new RectangleF(cx - newW * 0.5f, cy - newH * 0.5f, newW, newH);
            }

            int shadowPad = el.DropShadow ? (int)Math.Ceiling(Math.Max(Math.Abs(el.ShadowOffsetX), Math.Abs(el.ShadowOffsetY)) + el.ShadowBlur) : 0;
            int flarePad = el.NeedsOuterFlarePad ? 34 : 0;
            int pad = Math.Max(14, Math.Max(flarePad, (int)Math.Ceiling(Math.Max(el.BorderWidth, el.OutlineWidth * 2)) + shadowPad + 8));
            int ox = Math.Clamp((int)Math.Floor(bounds.X) - pad, 0, 1916);
            int oy = Math.Clamp((int)Math.Floor(bounds.Y) - pad, 0, 1076);
            ox &= ~1; // keep even for UYVY chroma alignment
            int right = Math.Clamp((int)Math.Ceiling(bounds.Right) + pad, ox + 4, 1920);
            int bottom = Math.Clamp((int)Math.Ceiling(bounds.Bottom) + pad, oy + 4, 1080);
            int bw = Math.Max(4, (right - ox) & ~1);
            int bh = Math.Max(4, bottom - oy);

            var bmp = new Bitmap(bw, bh, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.Clear(System.Drawing.Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            DrawElement(g, el, -ox, -oy, resolved, null, page, gifFrameIndex, flarePhaseOverride);
            return (bmp, ox, oy);
        }

        public static Bitmap RenderRollerStrip(CgPage page)
        {
            // Measure full height needed so long multiline end-credit lists never clip (excludes static pinned elements)
            var measuredHeights = new Dictionary<string, float>();
            double maxBottom = Math.Clamp(page.RollerHeightPx > 0 ? page.RollerHeightPx : 1080, 1080, 12000);

            using (var tmpBmp = new Bitmap(16, 16, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (var mg = Graphics.FromImage(tmpBmp))
            {
                mg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                foreach (var el in page.Elements)
                {
                    if (!el.Visible || el.StayStaticOnRoller) continue;
                    double effectiveH = Math.Max(8.0, el.H);
                    if (string.Equals(el.Kind, "Text", StringComparison.OrdinalIgnoreCase))
                    {
                        string content = LocalCgDataBinder.ResolveText(page, el.Text ?? "");
                        if (!string.IsNullOrWhiteSpace(content))
                        {
                            var style = System.Drawing.FontStyle.Regular;
                            if (el.Bold) style |= System.Drawing.FontStyle.Bold;
                            if (el.Italic) style |= System.Drawing.FontStyle.Italic;
                            float fontSize = (float)Math.Clamp(el.FontSize, 10, 260);
                            string fam = LocalCgBrandKitStore.ResolveFont(el.FontFamily);
                            try
                            {
                                using var font = new Font(fam, fontSize, style, GraphicsUnit.Pixel);
                                using var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near };
                                var sz = mg.MeasureString(content, font, (int)Math.Max(32, el.W), sf);
                                effectiveH = Math.Max(effectiveH, sz.Height + 28.0);
                            }
                            catch { }
                        }
                        measuredHeights[el.Id] = (float)effectiveH;
                    }
                    double bottom = el.Y + effectiveH + 60.0;
                    if (bottom > maxBottom) maxBottom = bottom;
                }
            }

            int totalH = Math.Clamp((int)Math.Ceiling(maxBottom), 1080, 12000);
            var bmp = new Bitmap(1920, totalH, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.Clear(System.Drawing.Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            foreach (var el in page.Elements)
            {
                if (!el.Visible || el.StayStaticOnRoller) continue;
                string? resolved = string.Equals(el.Kind, "Text", StringComparison.OrdinalIgnoreCase)
                    ? LocalCgDataBinder.ResolveText(page, el.Text ?? "")
                    : null;
                float? ovH = measuredHeights.TryGetValue(el.Id, out float mh) ? mh : null;
                DrawElement(g, el, 0f, 0f, resolved, ovH, page);
            }

            return bmp;
        }

        public static (Bitmap? BackStatic1080, Bitmap? FrontStatic1080) RenderRollerStaticLayers(CgPage page)
        {
            int firstScrollIdx = -1;
            for (int i = 0; i < page.Elements.Count; i++)
            {
                var el = page.Elements[i];
                if (el.Visible && !el.StayStaticOnRoller)
                {
                    firstScrollIdx = i;
                    break;
                }
            }

            var backElems = new List<CgElement>();
            var frontElems = new List<CgElement>();
            for (int i = 0; i < page.Elements.Count; i++)
            {
                var el = page.Elements[i];
                if (!el.Visible || !el.StayStaticOnRoller) continue;
                if (firstScrollIdx >= 0 && i < firstScrollIdx)
                    backElems.Add(el);
                else
                    frontElems.Add(el);
            }

            Bitmap? RenderSubset(List<CgElement> list)
            {
                if (list.Count == 0) return null;
                var bmp = new Bitmap(1920, 1080, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using var g = Graphics.FromImage(bmp);
                g.Clear(System.Drawing.Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                foreach (var el in list)
                {
                    string? resolved = string.Equals(el.Kind, "Text", StringComparison.OrdinalIgnoreCase)
                        ? LocalCgDataBinder.ResolveText(page, el.GetTextSlides()[0])
                        : null;
                    DrawElement(g, el, 0f, 0f, resolved, null, page);
                }
                return bmp;
            }

            return (RenderSubset(backElems), RenderSubset(frontElems));
        }

        public static Bitmap RenderCrawlStrip(CgPage page)
        {
            double maxRight = Math.Clamp(page.CrawlWidthPx > 0 ? page.CrawlWidthPx : 3840, 1920, 16000);
            foreach (var el in page.Elements)
            {
                if (!el.Visible || el.StayStaticOnRoller) continue;
                double r = el.X + Math.Max(8.0, el.W) + 60.0;
                if (r > maxRight) maxRight = r;
            }

            int totalW = Math.Clamp(((int)Math.Ceiling(maxRight) + 1) & ~1, 1920, 16000);
            var bmp = new Bitmap(totalW, 1080, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.Clear(System.Drawing.Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            foreach (var el in page.Elements)
            {
                if (!el.Visible || el.StayStaticOnRoller) continue;
                string? resolved = string.Equals(el.Kind, "Text", StringComparison.OrdinalIgnoreCase)
                    ? LocalCgDataBinder.ResolveText(page, el.Text ?? "")
                    : null;
                DrawElement(g, el, 0f, 0f, resolved, null, page);
            }
            return bmp;
        }

        private static double ResolveLiveFlarePhase(CgElement el)
        {
            if (!el.HasFlare) return -1.0;
            double cycleSec = Math.Clamp(el.FlareIntervalSec > 0 ? el.FlareIntervalSec : 4.0, 1.0, 30.0);
            double nowSec = System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
            double inCycle = nowSec % cycleSec;
            if (el.IsContinuousFlare)
                return inCycle / cycleSec;
            double sweepSec = Math.Min(0.95, cycleSec * 0.65);
            if (inCycle > sweepSec) return -1.0;
            return inCycle / sweepSec;
        }

        private static void DrawFlareOverlay(Graphics g, CgElement el, GraphicsPath clipPath, RectangleF rect, double? flarePhaseOverride, int baseAlpha)
        {
            if (!el.HasFlare || rect.Width < 8f || rect.Height < 8f) return;
            double phase = flarePhaseOverride ?? ResolveLiveFlarePhase(el);
            if (phase < 0.0 || phase > 1.0) return;

            double intensity = Math.Clamp(el.FlareIntensity > 0 ? el.FlareIntensity : 0.75, 0.1, 1.0);
            float effAlpha = (float)(intensity * (baseAlpha / 255.0));
            if (effAlpha <= 0.01f) return;

            string flareHex = LocalCgBrandKitStore.ResolveColor(string.IsNullOrWhiteSpace(el.FlareColorHex) ? "#FFFFFF" : el.FlareColorHex);
            var fc = ParseColor(flareHex, System.Drawing.Color.White, 255);

            if (string.Equals(el.FlareEffect, "Sheen", StringComparison.OrdinalIgnoreCase))
            {
                var st = g.Save();
                try
                {
                    g.SetClip(clipPath, CombineMode.Intersect);
                    // Smooth ease-in-out sweep
                    double t = phase < 0.5 ? 2.0 * phase * phase : 1.0 - Math.Pow(-2.0 * phase + 2.0, 2.0) / 2.0;
                    float bandW = Math.Clamp(rect.Width * 0.26f, 44f, 240f);
                    float skew = Math.Min(rect.Height * 0.45f, 90f);
                    float startX = rect.Left - bandW - skew;
                    float endX = rect.Right + bandW + skew;
                    float cx = (float)(startX + (endX - startX) * t);

                    // Tilted parallelogram for diagonal light sheen
                    var pts = new[]
                    {
                        new PointF(cx - bandW * 0.5f + skew, rect.Top - 4f),
                        new PointF(cx + bandW * 0.5f + skew, rect.Top - 4f),
                        new PointF(cx + bandW * 0.5f - skew, rect.Bottom + 4f),
                        new PointF(cx - bandW * 0.5f - skew, rect.Bottom + 4f)
                    };
                    var pStart = new PointF(cx - bandW * 0.52f, rect.Top + rect.Height * 0.5f);
                    var pEnd = new PointF(cx + bandW * 0.52f, rect.Top + rect.Height * 0.5f);
                    using var br = new System.Drawing.Drawing2D.LinearGradientBrush(pStart, pEnd, System.Drawing.Color.Transparent, System.Drawing.Color.Transparent);
                    var cb = new ColorBlend(5)
                    {
                        Positions = new[] { 0f, 0.34f, 0.50f, 0.66f, 1f },
                        Colors = new[]
                        {
                            System.Drawing.Color.FromArgb(0, fc.R, fc.G, fc.B),
                            System.Drawing.Color.FromArgb((int)(85 * effAlpha), fc.R, fc.G, fc.B),
                            System.Drawing.Color.FromArgb((int)(225 * effAlpha), fc.R, fc.G, fc.B),
                            System.Drawing.Color.FromArgb((int)(85 * effAlpha), fc.R, fc.G, fc.B),
                            System.Drawing.Color.FromArgb(0, fc.R, fc.G, fc.B)
                        }
                    };
                    br.InterpolationColors = cb;
                    g.FillPolygon(br, pts);

                    // Crisp narrow specular core highlight
                    float coreW = Math.Max(8f, bandW * 0.16f);
                    var corePts = new[]
                    {
                        new PointF(cx - coreW * 0.5f + skew, rect.Top - 4f),
                        new PointF(cx + coreW * 0.5f + skew, rect.Top - 4f),
                        new PointF(cx + coreW * 0.5f - skew, rect.Bottom + 4f),
                        new PointF(cx - coreW * 0.5f - skew, rect.Bottom + 4f)
                    };
                    using var coreBr = new SolidBrush(System.Drawing.Color.FromArgb((int)(110 * effAlpha), 255, 255, 255));
                    g.FillPolygon(coreBr, corePts);
                }
                finally { g.Restore(st); }
            }
            else if (string.Equals(el.FlareEffect, "EdgeGlint", StringComparison.OrdinalIgnoreCase))
            {
                double env = Math.Sin(phase * Math.PI); // 0 -> 1 -> 0 smooth fade at ends
                float a = (float)(effAlpha * env);
                if (a <= 0.01f) return;

                float margin = Math.Min(rect.Width * 0.06f, 24f);
                float gx = (float)(rect.Left + margin + (rect.Width - margin * 2f) * phase);
                float gy = rect.Top + 1.0f;

                // 1. Wide thin horizontal edge streak along top border
                float streakW = Math.Clamp(rect.Width * 0.45f, 80f, 380f);
                var streakRect = new RectangleF(gx - streakW * 0.5f, gy - 2.5f, streakW, 5f);
                using (var sBr = new System.Drawing.Drawing2D.LinearGradientBrush(streakRect, System.Drawing.Color.Transparent, System.Drawing.Color.Transparent, LinearGradientMode.Horizontal))
                {
                    sBr.InterpolationColors = new ColorBlend(3)
                    {
                        Positions = new[] { 0f, 0.5f, 1f },
                        Colors = new[]
                        {
                            System.Drawing.Color.FromArgb(0, fc.R, fc.G, fc.B),
                            System.Drawing.Color.FromArgb((int)(235 * a), fc.R, fc.G, fc.B),
                            System.Drawing.Color.FromArgb(0, fc.R, fc.G, fc.B)
                        }
                    };
                    g.FillRectangle(sBr, streakRect);
                }

                // 2. Soft radial hotspot glow
                float glowR = Math.Clamp(Math.Min(rect.Height * 0.55f, 34f), 14f, 34f);
                using (var gp = new GraphicsPath())
                {
                    gp.AddEllipse(gx - glowR, gy - glowR, glowR * 2f, glowR * 2f);
                    using var pgb = new PathGradientBrush(gp)
                    {
                        CenterPoint = new PointF(gx, gy),
                        CenterColor = System.Drawing.Color.FromArgb((int)(220 * a), 255, 255, 255),
                        SurroundColors = new[] { System.Drawing.Color.FromArgb(0, fc.R, fc.G, fc.B) }
                    };
                    g.FillPath(pgb, gp);
                }

                // 3. Crisp 4-point broadcast star flare
                float starH = glowR * 0.9f;
                var vRect = new RectangleF(gx - 1.5f, gy - starH, 3f, starH * 2f);
                using (var vBr = new System.Drawing.Drawing2D.LinearGradientBrush(vRect, System.Drawing.Color.Transparent, System.Drawing.Color.Transparent, LinearGradientMode.Vertical))
                {
                    vBr.InterpolationColors = new ColorBlend(3)
                    {
                        Positions = new[] { 0f, 0.5f, 1f },
                        Colors = new[]
                        {
                            System.Drawing.Color.FromArgb(0, 255, 255, 255),
                            System.Drawing.Color.FromArgb((int)(240 * a), 255, 255, 255),
                            System.Drawing.Color.FromArgb(0, 255, 255, 255)
                        }
                    };
                    g.FillRectangle(vBr, vRect);
                }

                // 4. Subtle counter-moving bottom edge glint
                float bx = (float)(rect.Right - margin - (rect.Width - margin * 2f) * phase);
                float by = rect.Bottom - 1.0f;
                float bStreakW = streakW * 0.7f;
                var bRect = new RectangleF(bx - bStreakW * 0.5f, by - 2f, bStreakW, 4f);
                using (var bBr = new System.Drawing.Drawing2D.LinearGradientBrush(bRect, System.Drawing.Color.Transparent, System.Drawing.Color.Transparent, LinearGradientMode.Horizontal))
                {
                    bBr.InterpolationColors = new ColorBlend(3)
                    {
                        Positions = new[] { 0f, 0.5f, 1f },
                        Colors = new[]
                        {
                            System.Drawing.Color.FromArgb(0, fc.R, fc.G, fc.B),
                            System.Drawing.Color.FromArgb((int)(145 * a), fc.R, fc.G, fc.B),
                            System.Drawing.Color.FromArgb(0, fc.R, fc.G, fc.B)
                        }
                    };
                    g.FillRectangle(bBr, bRect);
                }
            }
            else if (string.Equals(el.FlareEffect, "PulseGlow", StringComparison.OrdinalIgnoreCase))
            {
                double env = 0.5 - 0.5 * Math.Cos(phase * 2.0 * Math.PI);
                float a = (float)(effAlpha * env);
                if (a <= 0.01f) return;

                var st = g.Save();
                try
                {
                    g.SetClip(clipPath, CombineMode.Intersect);
                    using var pgb = new PathGradientBrush(clipPath)
                    {
                        CenterPoint = new PointF(rect.Left + rect.Width * 0.5f, rect.Top + rect.Height * 0.35f),
                        CenterColor = System.Drawing.Color.FromArgb((int)(130 * a), fc.R, fc.G, fc.B),
                        SurroundColors = new[] { System.Drawing.Color.FromArgb(0, fc.R, fc.G, fc.B) }
                    };
                    g.FillPath(pgb, clipPath);
                    using var glowPen = new System.Drawing.Pen(System.Drawing.Color.FromArgb((int)(160 * a), fc.R, fc.G, fc.B), 3f);
                    g.DrawPath(glowPen, clipPath);
                }
                finally { g.Restore(st); }
            }
            else if (string.Equals(el.FlareEffect, "OuterGlow", StringComparison.OrdinalIgnoreCase))
            {
                // Soft neon outer halo radiating outside the box (gently breathing)
                double env = 0.45 + 0.55 * (0.5 - 0.5 * Math.Cos(phase * 2.0 * Math.PI));
                float a = (float)(effAlpha * env);
                if (a <= 0.01f) return;

                var st = g.Save();
                try
                {
                    // Draw layered soft expanded outlines outside the shape for a smooth Gaussian-like neon halo
                    float cr = (float)Math.Clamp(el.CornerRadius, 0, Math.Min(rect.Width, rect.Height) / 2f);
                    bool isEllipse = string.Equals(el.Kind, "Ellipse", StringComparison.OrdinalIgnoreCase);
                    int layers = 7;
                    for (int i = layers; i >= 1; i--)
                    {
                        float spread = i * 3.8f;
                        float frac = 1f - (i - 1) / (float)layers;
                        int layerAlpha = Math.Clamp((int)(62 * a * frac * frac), 2, 255);
                        var expRect = new RectangleF(rect.X - spread * 0.5f, rect.Y - spread * 0.5f, rect.Width + spread, rect.Height + spread);
                        using var pen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(layerAlpha, fc.R, fc.G, fc.B), spread * 0.55f)
                        {
                            LineJoin = LineJoin.Round
                        };
                        if (isEllipse)
                            g.DrawEllipse(pen, expRect);
                        else
                        {
                            using var ep = BuildRoundedRectPath(expRect, cr + spread * 0.35f);
                            g.DrawPath(pen, ep);
                        }
                    }
                    // Crisp bright inner-edge rim
                    using var rimPen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(Math.Clamp((int)(210 * a), 0, 255), 255, 255, 255), 1.8f);
                    g.DrawPath(rimPen, clipPath);
                }
                finally { g.Restore(st); }
            }
            else if (string.Equals(el.FlareEffect, "NeonBorder", StringComparison.OrdinalIgnoreCase))
            {
                // Chasing glowing light beam running around the perimeter of the box
                float a = effAlpha;
                float perim = 2f * (rect.Width + rect.Height);
                if (perim < 16f) return;

                PointF PointAtPerimeter(float dist)
                {
                    dist = ((dist % perim) + perim) % perim;
                    if (dist <= rect.Width) return new PointF(rect.Left + dist, rect.Top);
                    dist -= rect.Width;
                    if (dist <= rect.Height) return new PointF(rect.Right, rect.Top + dist);
                    dist -= rect.Height;
                    if (dist <= rect.Width) return new PointF(rect.Right - dist, rect.Bottom);
                    dist -= rect.Width;
                    return new PointF(rect.Left, rect.Bottom - dist);
                }

                // Subtle constant neon halo on full border
                using (var baseGlow = new System.Drawing.Pen(System.Drawing.Color.FromArgb((int)(55 * a), fc.R, fc.G, fc.B), 6f) { LineJoin = LineJoin.Round })
                    g.DrawPath(baseGlow, clipPath);

                // Two opposite chasing energy comets
                float head1 = (float)(phase * perim);
                float head2 = head1 + perim * 0.5f;
                float tailLen = Math.Clamp(perim * 0.22f, 60f, 320f);
                int segs = 14;

                foreach (float head in new[] { head1, head2 })
                {
                    for (int s = 0; s < segs; s++)
                    {
                        float f0 = s / (float)segs;
                        float f1 = (s + 1) / (float)segs;
                        var p0 = PointAtPerimeter(head - f0 * tailLen);
                        var p1 = PointAtPerimeter(head - f1 * tailLen);
                        float segStrength = (1f - f0) * (1f - f0);
                        int glowA = Math.Clamp((int)(140 * a * segStrength), 0, 255);
                        int coreA = Math.Clamp((int)(245 * a * segStrength), 0, 255);
                        using (var pGlow = new System.Drawing.Pen(System.Drawing.Color.FromArgb(glowA, fc.R, fc.G, fc.B), 9f * (0.4f + 0.6f * (1f - f0))) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            g.DrawLine(pGlow, p0, p1);
                        using (var pCore = new System.Drawing.Pen(System.Drawing.Color.FromArgb(coreA, 255, 255, 255), 2.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            g.DrawLine(pCore, p0, p1);
                    }
                    // Bright hotspot at comet head
                    var hp = PointAtPerimeter(head);
                    float hr = 14f;
                    using var hgp = new GraphicsPath();
                    hgp.AddEllipse(hp.X - hr, hp.Y - hr, hr * 2f, hr * 2f);
                    using var hbr = new PathGradientBrush(hgp)
                    {
                        CenterPoint = hp,
                        CenterColor = System.Drawing.Color.FromArgb((int)(230 * a), 255, 255, 255),
                        SurroundColors = new[] { System.Drawing.Color.FromArgb(0, fc.R, fc.G, fc.B) }
                    };
                    g.FillPath(hbr, hgp);
                }
            }
            else if (string.Equals(el.FlareEffect, "DualSheen", StringComparison.OrdinalIgnoreCase))
            {
                // Twin diagonal glossy sweeps (wide main beam + crisp trailing secondary beam)
                var st = g.Save();
                try
                {
                    g.SetClip(clipPath, CombineMode.Intersect);
                    double t = phase < 0.5 ? 2.0 * phase * phase : 1.0 - Math.Pow(-2.0 * phase + 2.0, 2.0) / 2.0;
                    float bandW = Math.Clamp(rect.Width * 0.22f, 38f, 200f);
                    float skew = Math.Min(rect.Height * 0.45f, 90f);
                    float startX = rect.Left - bandW * 2.2f - skew;
                    float endX = rect.Right + bandW * 2.2f + skew;
                    float cx1 = (float)(startX + (endX - startX) * t);
                    float cx2 = cx1 - bandW * 0.85f;

                    void DrawBand(float cx, float bw, float mult)
                    {
                        var pts = new[]
                        {
                            new PointF(cx - bw * 0.5f + skew, rect.Top - 4f),
                            new PointF(cx + bw * 0.5f + skew, rect.Top - 4f),
                            new PointF(cx + bw * 0.5f - skew, rect.Bottom + 4f),
                            new PointF(cx - bw * 0.5f - skew, rect.Bottom + 4f)
                        };
                        var pStart = new PointF(cx - bw * 0.52f, rect.Top + rect.Height * 0.5f);
                        var pEnd = new PointF(cx + bw * 0.52f, rect.Top + rect.Height * 0.5f);
                        using var br = new System.Drawing.Drawing2D.LinearGradientBrush(pStart, pEnd, System.Drawing.Color.Transparent, System.Drawing.Color.Transparent);
                        br.InterpolationColors = new ColorBlend(3)
                        {
                            Positions = new[] { 0f, 0.5f, 1f },
                            Colors = new[]
                            {
                                System.Drawing.Color.FromArgb(0, fc.R, fc.G, fc.B),
                                System.Drawing.Color.FromArgb(Math.Clamp((int)(230 * effAlpha * mult), 0, 255), fc.R, fc.G, fc.B),
                                System.Drawing.Color.FromArgb(0, fc.R, fc.G, fc.B)
                            }
                        };
                        g.FillPolygon(br, pts);
                    }

                    DrawBand(cx1, bandW, 1.0f);
                    DrawBand(cx2, bandW * 0.42f, 0.85f);
                }
                finally { g.Restore(st); }
            }
            else if (string.Equals(el.FlareEffect, "CornerSparkle", StringComparison.OrdinalIgnoreCase))
            {
                // Twinkling 4-point star flares at top-left and bottom-right corners
                void DrawStar(float sx, float sy, double localPhase, float maxR)
                {
                    if (localPhase <= 0.0 || localPhase >= 1.0) return;
                    double env = Math.Sin(localPhase * Math.PI);
                    float a = (float)(effAlpha * env);
                    float r = (float)(maxR * (0.45 + 0.55 * env));
                    if (a <= 0.01f || r < 4f) return;

                    using (var gp = new GraphicsPath())
                    {
                        gp.AddEllipse(sx - r * 0.7f, sy - r * 0.7f, r * 1.4f, r * 1.4f);
                        using var pgb = new PathGradientBrush(gp)
                        {
                            CenterPoint = new PointF(sx, sy),
                            CenterColor = System.Drawing.Color.FromArgb((int)(230 * a), 255, 255, 255),
                            SurroundColors = new[] { System.Drawing.Color.FromArgb(0, fc.R, fc.G, fc.B) }
                        };
                        g.FillPath(pgb, gp);
                    }

                    // Horizontal & vertical star rays
                    var hRect = new RectangleF(sx - r * 1.35f, sy - 2f, r * 2.7f, 4f);
                    using (var hBr = new System.Drawing.Drawing2D.LinearGradientBrush(hRect, System.Drawing.Color.Transparent, System.Drawing.Color.Transparent, LinearGradientMode.Horizontal))
                    {
                        hBr.InterpolationColors = new ColorBlend(3)
                        {
                            Positions = new[] { 0f, 0.5f, 1f },
                            Colors = new[] { System.Drawing.Color.FromArgb(0, fc.R, fc.G, fc.B), System.Drawing.Color.FromArgb((int)(245 * a), 255, 255, 255), System.Drawing.Color.FromArgb(0, fc.R, fc.G, fc.B) }
                        };
                        g.FillRectangle(hBr, hRect);
                    }
                    var vRect = new RectangleF(sx - 2f, sy - r * 1.1f, 4f, r * 2.2f);
                    using (var vBr = new System.Drawing.Drawing2D.LinearGradientBrush(vRect, System.Drawing.Color.Transparent, System.Drawing.Color.Transparent, LinearGradientMode.Vertical))
                    {
                        vBr.InterpolationColors = new ColorBlend(3)
                        {
                            Positions = new[] { 0f, 0.5f, 1f },
                            Colors = new[] { System.Drawing.Color.FromArgb(0, fc.R, fc.G, fc.B), System.Drawing.Color.FromArgb((int)(245 * a), 255, 255, 255), System.Drawing.Color.FromArgb(0, fc.R, fc.G, fc.B) }
                        };
                        g.FillRectangle(vBr, vRect);
                    }
                }

                float inset = Math.Min((float)el.CornerRadius * 0.35f, 10f);
                float maxR = Math.Clamp(Math.Min(rect.Height * 0.5f, 30f), 16f, 30f);
                DrawStar(rect.Left + inset + 2f, rect.Top + inset + 2f, phase / 0.72, maxR);
                DrawStar(rect.Right - inset - 2f, rect.Bottom - inset - 2f, (phase - 0.28) / 0.72, maxR * 0.85f);
            }
            else if (string.Equals(el.FlareEffect, "ShimmerWave", StringComparison.OrdinalIgnoreCase))
            {
                // Soft luminous horizontal wave gliding continuously across the box
                var st = g.Save();
                try
                {
                    g.SetClip(clipPath, CombineMode.Intersect);
                    float waveW = Math.Clamp(rect.Width * 0.65f, 120f, 640f);
                    float cx = (float)(rect.Left - waveW * 0.5f + (rect.Width + waveW) * phase);
                    float cy = rect.Top + rect.Height * 0.5f;
                    float ry = Math.Max(rect.Height * 0.85f, 40f);
                    using var gp = new GraphicsPath();
                    gp.AddEllipse(cx - waveW * 0.5f, cy - ry, waveW, ry * 2f);
                    using var pgb = new PathGradientBrush(gp)
                    {
                        CenterPoint = new PointF(cx, cy),
                        CenterColor = System.Drawing.Color.FromArgb((int)(145 * effAlpha), fc.R, fc.G, fc.B),
                        SurroundColors = new[] { System.Drawing.Color.FromArgb(0, fc.R, fc.G, fc.B) }
                    };
                    g.FillPath(pgb, gp);
                }
                finally { g.Restore(st); }
            }
        }

        private static void DrawElement(Graphics g, CgElement el, float offsetX, float offsetY, string? overrideText, float? overrideHeight = null, CgPage? page = null, int gifFrameIndex = -1, double? flarePhaseOverride = null)
        {
            if (page != null && !string.IsNullOrWhiteSpace(el.VisibleWhenColumn) && !LocalCgDataBinder.IsColumnNonEmpty(page, el.VisibleWhenColumn))
                return;

            float x = (float)el.X + offsetX;
            float y = (float)el.Y + offsetY;
            float w = Math.Max(4f, (float)el.W);
            float h = Math.Max(4f, overrideHeight ?? (float)el.H);
            int alpha = Math.Clamp((int)Math.Round(Math.Clamp(el.Opacity, 0.0, 1.0) * 255.0), 0, 255);
            if (alpha <= 0) return;

            string fillHex = LocalCgBrandKitStore.ResolveColor(page != null ? LocalCgDataBinder.ResolveText(page, el.FillHex ?? "") : (el.FillHex ?? ""));
            string gradHex = LocalCgBrandKitStore.ResolveColor(page != null ? LocalCgDataBinder.ResolveText(page, el.GradientHex ?? "") : (el.GradientHex ?? ""));
            string borderHex = LocalCgBrandKitStore.ResolveColor(page != null ? LocalCgDataBinder.ResolveText(page, el.BorderHex ?? "") : (el.BorderHex ?? ""));
            string textHex = LocalCgBrandKitStore.ResolveColor(page != null ? LocalCgDataBinder.ResolveText(page, el.TextColorHex ?? "") : (el.TextColorHex ?? ""));
            string outlineHex = LocalCgBrandKitStore.ResolveColor(page != null ? LocalCgDataBinder.ResolveText(page, el.OutlineColorHex ?? "") : (el.OutlineColorHex ?? ""));

            var rect = new RectangleF(x, y, w, h);
            if (el.AutoSizeBackground &&
                (string.Equals(el.Kind, "Text", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(el.Kind, "Clock", StringComparison.OrdinalIgnoreCase)))
            {
                var autoR = ComputeAutoSizedRect(g, el, overrideText, overrideHeight);
                x = autoR.X + offsetX;
                y = autoR.Y + offsetY;
                w = autoR.Width;
                h = autoR.Height;
                rect = new RectangleF(x, y, w, h);
            }

            GraphicsState? rotState = null;
            if (Math.Abs(el.RotationDeg) > 0.05)
            {
                rotState = g.Save();
                float cx = x + w * 0.5f;
                float cy = y + h * 0.5f;
                g.TranslateTransform(cx, cy);
                g.RotateTransform((float)el.RotationDeg);
                g.TranslateTransform(-cx, -cy);
            }
            try
            {
            if (string.Equals(el.Kind, "Ellipse", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(fillHex))
                {
                    var c1 = ParseColor(fillHex, System.Drawing.Color.FromArgb(15, 23, 42), alpha);
                    if (!string.IsNullOrWhiteSpace(gradHex))
                    {
                        var c2 = ParseColor(gradHex, c1, alpha);
                        using var brush = new System.Drawing.Drawing2D.LinearGradientBrush(rect, c1, c2, LinearGradientMode.Horizontal);
                        g.FillEllipse(brush, rect);
                    }
                    else
                    {
                        using var brush = new SolidBrush(c1);
                        g.FillEllipse(brush, rect);
                    }
                }
                if (el.BorderWidth > 0.2 && !string.IsNullOrWhiteSpace(borderHex))
                {
                    var bc = ParseColor(borderHex, System.Drawing.Color.White, alpha);
                    using var pen = new System.Drawing.Pen(bc, (float)Math.Clamp(el.BorderWidth, 0.5, 20));
                    g.DrawEllipse(pen, rect);
                }
                if (el.HasFlare)
                {
                    using var ep = new GraphicsPath();
                    ep.AddEllipse(rect);
                    DrawFlareOverlay(g, el, ep, rect, flarePhaseOverride, alpha);
                }
                return;
            }

            if (string.Equals(el.Kind, "Line", StringComparison.OrdinalIgnoreCase))
            {
                string lineColor = !string.IsNullOrWhiteSpace(fillHex) ? fillHex : borderHex;
                var lc = ParseColor(lineColor, System.Drawing.Color.FromArgb(56, 189, 248), alpha);
                float thick = (float)Math.Clamp(el.BorderWidth > 0.2 ? el.BorderWidth : Math.Min(h, 24f), 1.0, 40.0);
                using var pen = new System.Drawing.Pen(lc, thick) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(pen, x, y + h * 0.5f, x + w, y + h * 0.5f);
                return;
            }

            if (string.Equals(el.Kind, "Triangle", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(el.Kind, "Star", StringComparison.OrdinalIgnoreCase))
            {
                using var shapePath = new GraphicsPath();
                if (string.Equals(el.Kind, "Triangle", StringComparison.OrdinalIgnoreCase))
                {
                    shapePath.AddPolygon(new[]
                    {
                        new PointF(x + w * 0.5f, y),
                        new PointF(x + w, y + h),
                        new PointF(x, y + h)
                    });
                }
                else
                {
                    // 5-point broadcast star
                    var pts = new PointF[10];
                    float cxS = x + w * 0.5f, cyS = y + h * 0.5f;
                    float rxOuter = w * 0.5f, ryOuter = h * 0.5f;
                    float rxInner = rxOuter * 0.40f, ryInner = ryOuter * 0.40f;
                    for (int i = 0; i < 10; i++)
                    {
                        double ang = -Math.PI * 0.5 + i * Math.PI / 5.0;
                        float rx = (i % 2 == 0) ? rxOuter : rxInner;
                        float ry = (i % 2 == 0) ? ryOuter : ryInner;
                        pts[i] = new PointF(cxS + (float)(Math.Cos(ang) * rx), cyS + (float)(Math.Sin(ang) * ry));
                    }
                    shapePath.AddPolygon(pts);
                }

                if (!string.IsNullOrWhiteSpace(fillHex))
                {
                    var c1 = ParseColor(fillHex, System.Drawing.Color.FromArgb(245, 158, 11), alpha);
                    if (!string.IsNullOrWhiteSpace(gradHex))
                    {
                        var c2 = ParseColor(gradHex, c1, alpha);
                        using var brush = new System.Drawing.Drawing2D.LinearGradientBrush(rect, c1, c2, LinearGradientMode.Horizontal);
                        g.FillPath(brush, shapePath);
                    }
                    else
                    {
                        using var brush = new SolidBrush(c1);
                        g.FillPath(brush, shapePath);
                    }
                }
                if (el.BorderWidth > 0.2 && !string.IsNullOrWhiteSpace(borderHex))
                {
                    var bc = ParseColor(borderHex, System.Drawing.Color.White, alpha);
                    using var pen = new System.Drawing.Pen(bc, (float)Math.Clamp(el.BorderWidth, 0.5, 20)) { LineJoin = LineJoin.Round };
                    g.DrawPath(pen, shapePath);
                }
                if (el.HasFlare)
                    DrawFlareOverlay(g, el, shapePath, rect, flarePhaseOverride, alpha);
                return;
            }

            if (string.Equals(el.Kind, "ProgressBar", StringComparison.OrdinalIgnoreCase))
            {
                double pct = Math.Clamp(el.ProgressPercent, 0, 100);
                if (!string.IsNullOrWhiteSpace(el.Text))
                {
                    string resolvedPct = page != null ? LocalCgDataBinder.ResolveText(page, el.Text) : el.Text;
                    string cleaned = resolvedPct.Replace("%", "").Trim();
                    if (double.TryParse(cleaned, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double parsedPct))
                        pct = Math.Clamp(parsedPct, 0, 100);
                }

                float cr = (float)Math.Clamp(el.CornerRadius, 0, Math.Min(w, h) / 2f);
                using var trackPath = BuildRoundedRectPath(rect, cr);
                var trackCol = ParseColor(string.IsNullOrWhiteSpace(fillHex) ? "#1E293B" : fillHex, System.Drawing.Color.FromArgb(30, 41, 59), alpha);
                using (var trackBr = new SolidBrush(trackCol))
                    g.FillPath(trackBr, trackPath);

                float fillW = (float)(w * (pct / 100.0));
                if (fillW > 2f)
                {
                    var fillRect = new RectangleF(x, y, fillW, h);
                    using var fillPath = BuildRoundedRectPath(fillRect, Math.Min(cr, fillW * 0.5f));
                    var barC1 = ParseColor(string.IsNullOrWhiteSpace(borderHex) ? "#22C55E" : borderHex, System.Drawing.Color.FromArgb(34, 197, 94), alpha);
                    if (!string.IsNullOrWhiteSpace(gradHex))
                    {
                        var barC2 = ParseColor(gradHex, barC1, alpha);
                        using var barBr = new System.Drawing.Drawing2D.LinearGradientBrush(fillRect, barC1, barC2, LinearGradientMode.Horizontal);
                        g.FillPath(barBr, fillPath);
                    }
                    else
                    {
                        using var barBr = new SolidBrush(barC1);
                        g.FillPath(barBr, fillPath);
                    }
                    if (el.HasFlare)
                        DrawFlareOverlay(g, el, fillPath, fillRect, flarePhaseOverride, alpha);
                }

                if (el.BorderWidth > 0.2 && !string.IsNullOrWhiteSpace(borderHex))
                {
                    var bc = ParseColor(borderHex, System.Drawing.Color.White, alpha);
                    using var pen = new System.Drawing.Pen(bc, (float)Math.Clamp(el.BorderWidth, 0.5, 20));
                    g.DrawPath(pen, trackPath);
                }

                if (el.ProgressShowPercent)
                {
                    string lbl = $"{Math.Round(pct)}%";
                    float fsz = (float)Math.Clamp(Math.Min(el.FontSize > 0 ? el.FontSize : 24, h * 0.68f), 10, 120);
                    string fam = LocalCgBrandKitStore.ResolveFont(el.FontFamily);
                    using var fnt = new Font(fam, fsz, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
                    using var sfP = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    var tc = ParseColor(textHex, System.Drawing.Color.White, alpha);
                    using var tb = new SolidBrush(tc);
                    g.DrawString(lbl, fnt, tb, rect, sfP);
                }
                return;
            }

            if (string.Equals(el.Kind, "Rect", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(el.Kind, "Badge", StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(fillHex) && (el.Kind == "Text" || el.Kind == "Clock" || el.Kind == "Timer")))
            {
                if (!string.IsNullOrWhiteSpace(fillHex) || (el.BorderWidth > 0.2 && !string.IsNullOrWhiteSpace(borderHex)))
                {
                    using var path = BuildRoundedRectPath(rect, (float)Math.Clamp(el.CornerRadius, 0, Math.Min(w, h) / 2f));
                    if (!string.IsNullOrWhiteSpace(fillHex))
                    {
                        var c1 = ParseColor(fillHex, System.Drawing.Color.FromArgb(15, 23, 42), alpha);
                        if (!string.IsNullOrWhiteSpace(gradHex))
                        {
                            var c2 = ParseColor(gradHex, c1, alpha);
                            using var brush = new System.Drawing.Drawing2D.LinearGradientBrush(rect, c1, c2, LinearGradientMode.Horizontal);
                            g.FillPath(brush, path);
                        }
                        else
                        {
                            using var brush = new SolidBrush(c1);
                            g.FillPath(brush, path);
                        }
                    }
                    if (el.BorderWidth > 0.2 && !string.IsNullOrWhiteSpace(borderHex))
                    {
                        var bc = ParseColor(borderHex, System.Drawing.Color.White, alpha);
                        using var pen = new System.Drawing.Pen(bc, (float)Math.Clamp(el.BorderWidth, 0.5, 20));
                        g.DrawPath(pen, path);
                    }
                    if (el.HasFlare)
                    {
                        DrawFlareOverlay(g, el, path, rect, flarePhaseOverride, alpha);
                    }
                }
            }

            if (string.Equals(el.Kind, "Image", StringComparison.OrdinalIgnoreCase))
            {
                string resolvedImg = LocalCgBrandKitStore.ResolveImage(page != null ? LocalCgDataBinder.ResolveText(page, el.ImagePath ?? "") : (el.ImagePath ?? ""));
                if (!string.IsNullOrWhiteSpace(resolvedImg))
                {
                    try
                    {
                        var animGif = LocalCgGifDecoder.TryGetAnimatedGif(resolvedImg);
                        if (animGif != null && animGif.Frames.Length > 1)
                        {
                            int fi = gifFrameIndex >= 0
                                ? (gifFrameIndex % animGif.Frames.Length)
                                : LocalCgGifDecoder.GetFrameIndexAtTime(animGif, System.Diagnostics.Stopwatch.GetTimestamp());
                            var frameBmp = animGif.Frames[fi];
                            using var attrs = new ImageAttributes();
                            var cm = new ColorMatrix { Matrix33 = (float)Math.Clamp(el.Opacity, 0.0, 1.0) };
                            attrs.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                            lock (animGif)
                            {
                                g.DrawImage(frameBmp,
                                    new System.Drawing.Rectangle((int)x, (int)y, (int)w, (int)h),
                                    0, 0, frameBmp.Width, frameBmp.Height,
                                    GraphicsUnit.Pixel, attrs);
                            }
                        }
                        else
                        {
                            Bitmap? img = null;
                            if (resolvedImg.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                resolvedImg.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                            {
                                byte[]? bytes = LocalCgDataBinder.GetOrFetchImageBytes(resolvedImg);
                                if (bytes != null && bytes.Length > 0)
                                {
                                    using var ms = new MemoryStream(bytes);
                                    img = new Bitmap(ms);
                                }
                            }
                            else if (File.Exists(resolvedImg))
                            {
                                byte[] bytes = File.ReadAllBytes(resolvedImg);
                                using var ms = new MemoryStream(bytes);
                                img = new Bitmap(ms);
                            }

                            if (img != null)
                            {
                                using (img)
                                using (var attrs = new ImageAttributes())
                                {
                                    var cm = new ColorMatrix { Matrix33 = (float)Math.Clamp(el.Opacity, 0.0, 1.0) };
                                    attrs.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                                    g.DrawImage(img,
                                        new System.Drawing.Rectangle((int)x, (int)y, (int)w, (int)h),
                                        0, 0, img.Width, img.Height,
                                        GraphicsUnit.Pixel, attrs);
                                }
                            }
                        }
                    }
                    catch { }
                }
            }
            else if (string.Equals(el.Kind, "Text", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(el.Kind, "Clock", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(el.Kind, "Timer", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(el.Kind, "Badge", StringComparison.OrdinalIgnoreCase))
            {
                string content = string.Equals(el.Kind, "Clock", StringComparison.OrdinalIgnoreCase)
                    ? FormatClock(el.ClockFormat)
                    : string.Equals(el.Kind, "Timer", StringComparison.OrdinalIgnoreCase)
                        ? FormatTimer(el)
                        : (overrideText ?? el.Text ?? "");

                // For Badge elements, draw a glowing indicator dot on the left and offset text cleanly
                if (string.Equals(el.Kind, "Badge", StringComparison.OrdinalIgnoreCase))
                {
                    float dotD = Math.Clamp(h * 0.34f, 8f, 24f);
                    float dotPad = Math.Max(12f, h * 0.28f);
                    float dotX = x + dotPad;
                    float dotY = y + (h - dotD) * 0.5f;
                    var dotCol = ParseColor(textHex, System.Drawing.Color.White, alpha);
                    using (var dotGlow = new SolidBrush(System.Drawing.Color.FromArgb(alpha / 3, dotCol.R, dotCol.G, dotCol.B)))
                        g.FillEllipse(dotGlow, dotX - 4f, dotY - 4f, dotD + 8f, dotD + 8f);
                    using (var dotBr = new SolidBrush(dotCol))
                        g.FillEllipse(dotBr, dotX, dotY, dotD, dotD);
                    float textLeft = dotPad + dotD + Math.Max(8f, h * 0.18f);
                    rect = new RectangleF(x + textLeft, y, Math.Max(8f, w - textLeft - 8f), h);
                }

                if (!string.IsNullOrWhiteSpace(content))
                {
                    var style = System.Drawing.FontStyle.Regular;
                    if (el.Bold) style |= System.Drawing.FontStyle.Bold;
                    if (el.Italic) style |= System.Drawing.FontStyle.Italic;
                    float fontSize = (float)Math.Clamp(el.FontSize, 10, 260);
                    string fam = LocalCgBrandKitStore.ResolveFont(el.FontFamily);
                    if (el.AutoSizeBackground)
                    {
                        float padX = (float)Math.Clamp(el.BgPadX, 0, 200);
                        float padY = (float)Math.Clamp(el.BgPadY, 0, 120);
                        rect = new RectangleF(x + padX, y + padY, Math.Max(4f, w - padX * 2f), Math.Max(4f, h - padY * 2f));
                    }

                    bool autoSingleLine = el.AutoSizeBackground && !content.Contains('\n') && !content.Contains('\r');
                    using var sf = new StringFormat(autoSingleLine ? StringFormatFlags.NoWrap : 0)
                    {
                        Alignment = el.TextAlign switch
                        {
                            "Center" => StringAlignment.Center,
                            "Right" => StringAlignment.Far,
                            _ => StringAlignment.Near
                        },
                        LineAlignment = el.VerticalAlign switch
                        {
                            "Top" => StringAlignment.Near,
                            "Bottom" => StringAlignment.Far,
                            _ => StringAlignment.Center
                        },
                        Trimming = el.AutoSizeBackground ? StringTrimming.None : StringTrimming.EllipsisCharacter
                    };

                    if (el.ShrinkToFit && !el.AutoSizeBackground)
                    {
                        float minSz = (float)Math.Clamp(el.MinFontSize, 8, fontSize);
                        bool isSingleLine = !content.Contains('\n') && !content.Contains('\r');
                        using var sfFit = new StringFormat(StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces);
                        while (fontSize > minSz)
                        {
                            using var testFont = new Font(fam, fontSize, style, GraphicsUnit.Pixel);
                            var sz = isSingleLine
                                ? g.MeasureString(content, testFont, int.MaxValue, sfFit)
                                : g.MeasureString(content, testFont, (int)Math.Max(16f, w), sf);
                            float extraTrack = isSingleLine && Math.Abs(el.LetterSpacing) > 0.1
                                ? (float)(Math.Max(0, content.Length - 1) * el.LetterSpacing)
                                : 0f;
                            if ((sz.Width + extraTrack) <= w && sz.Height <= h)
                                break;
                            fontSize = Math.Max(minSz, fontSize - 1.5f);
                        }
                    }

                    using var font = new Font(fam, fontSize, style, GraphicsUnit.Pixel);
                    float shOx = (float)Math.Clamp(el.ShadowOffsetX, -30, 30);
                    float shOy = (float)Math.Clamp(el.ShadowOffsetY, -30, 30);
                    float shBlur = (float)Math.Clamp(el.ShadowBlur, 0, 12);
                    var tc = ParseColor(textHex, System.Drawing.Color.White, alpha);

                    if (Math.Abs(el.LetterSpacing) > 0.1 && !content.Contains('\n') && !content.Contains('\r'))
                    {
                        DrawTrackedLine(g, content, font, rect, el.TextAlign, el.VerticalAlign, (float)el.LetterSpacing, tc, alpha, el.DropShadow, shOx, shOy, shBlur);
                    }
                    else if (el.OutlineWidth > 0.2)
                    {
                        using var ff = new System.Drawing.FontFamily(fam);
                        using var path = new GraphicsPath();
                        path.AddString(content, ff, (int)style, fontSize, rect, sf);
                        if (el.DropShadow)
                        {
                            int passes = shBlur > 0.5f ? 4 : 1;
                            int shAlpha = Math.Max(10, (alpha * 2 / 3) / passes);
                            for (int p = 0; p < passes; p++)
                            {
                                float dx = passes == 1 ? shOx : shOx + (p == 0 ? -shBlur * 0.5f : p == 1 ? shBlur * 0.5f : 0f);
                                float dy = passes == 1 ? shOy : shOy + (p == 2 ? -shBlur * 0.5f : p == 3 ? shBlur * 0.5f : 0f);
                                using var shPath = (GraphicsPath)path.Clone();
                                using var m = new System.Drawing.Drawing2D.Matrix();
                                m.Translate(dx, dy);
                                shPath.Transform(m);
                                using var shPen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(shAlpha, 0, 0, 0), (float)Math.Clamp(el.OutlineWidth * 2.0 + shBlur * 0.5, 1.0, 28.0)) { LineJoin = LineJoin.Round };
                                g.DrawPath(shPen, shPath);
                                using var shBrush = new SolidBrush(System.Drawing.Color.FromArgb(shAlpha, 0, 0, 0));
                                g.FillPath(shBrush, shPath);
                            }
                        }
                        var oc = ParseColor(outlineHex, System.Drawing.Color.Black, alpha);
                        using var outPen = new System.Drawing.Pen(oc, (float)Math.Clamp(el.OutlineWidth * 2.0, 1.0, 24.0)) { LineJoin = LineJoin.Round };
                        g.DrawPath(outPen, path);
                        using var tb = new SolidBrush(tc);
                        g.FillPath(tb, path);
                    }
                    else
                    {
                        if (el.DropShadow)
                        {
                            if (shBlur > 0.5f)
                            {
                                int shAlpha = Math.Max(12, alpha / 6);
                                using var sh = new SolidBrush(System.Drawing.Color.FromArgb(shAlpha, 0, 0, 0));
                                float rBlur = shBlur * 0.6f;
                                g.DrawString(content, font, sh, new RectangleF(x + shOx - rBlur, y + shOy, w, h), sf);
                                g.DrawString(content, font, sh, new RectangleF(x + shOx + rBlur, y + shOy, w, h), sf);
                                g.DrawString(content, font, sh, new RectangleF(x + shOx, y + shOy - rBlur, w, h), sf);
                                g.DrawString(content, font, sh, new RectangleF(x + shOx, y + shOy + rBlur, w, h), sf);
                            }
                            else
                            {
                                using var sh = new SolidBrush(System.Drawing.Color.FromArgb(alpha * 2 / 3, 0, 0, 0));
                                g.DrawString(content, font, sh, new RectangleF(x + shOx, y + shOy, w, h), sf);
                            }
                        }

                        using var tb = new SolidBrush(tc);
                        g.DrawString(content, font, tb, rect, sf);
                    }
                }
            }
            }
            finally
            {
                if (rotState != null) g.Restore(rotState);
            }
        }

        private static void DrawTrackedLine(Graphics g, string text, Font font, RectangleF rect, string hAlign, string vAlign, float spacing, System.Drawing.Color color, int alpha, bool dropShadow, float shOx, float shOy, float shBlur)
        {
            using var fmt = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.MeasureTrailingSpaces };
            float[] widths = new float[text.Length];
            float totalW = 0f;
            for (int i = 0; i < text.Length; i++)
            {
                string ch = text[i].ToString();
                float cw = g.MeasureString(ch, font, int.MaxValue, fmt).Width;
                widths[i] = cw;
                totalW += cw + (i < text.Length - 1 ? spacing : 0f);
            }
            float lineH = font.GetHeight(g);
            float startX = hAlign switch
            {
                "Center" => rect.X + (rect.Width - totalW) * 0.5f,
                "Right" => rect.Right - totalW,
                _ => rect.X
            };
            float startY = vAlign switch
            {
                "Top" => rect.Y,
                "Bottom" => rect.Bottom - lineH,
                _ => rect.Y + (rect.Height - lineH) * 0.5f
            };

            if (dropShadow)
            {
                int shAlpha = shBlur > 0.5f ? Math.Max(14, alpha / 4) : alpha * 2 / 3;
                using var shBrush = new SolidBrush(System.Drawing.Color.FromArgb(shAlpha, 0, 0, 0));
                float cx = startX;
                for (int i = 0; i < text.Length; i++)
                {
                    g.DrawString(text[i].ToString(), font, shBrush, cx + shOx, startY + shOy, fmt);
                    cx += widths[i] + spacing;
                }
            }

            using var brush = new SolidBrush(color);
            float curX = startX;
            for (int i = 0; i < text.Length; i++)
            {
                g.DrawString(text[i].ToString(), font, brush, curX, startY, fmt);
                curX += widths[i] + spacing;
            }
        }

        public static Bitmap RenderPageScaled(CgPage page, int width, int height, int designHeight = 1080, int designWidth = 1920)
        {
            var bmp = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.Clear(System.Drawing.Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.ScaleTransform(width / (float)Math.Max(1920, designWidth), height / (float)Math.Max(1080, designHeight));

            foreach (var el in page.Elements)
            {
                if (!el.Visible) continue;
                string? firstSlide = string.Equals(el.Kind, "Text", StringComparison.OrdinalIgnoreCase)
                    ? LocalCgDataBinder.ResolveText(page, el.GetTextSlides()[0])
                    : null;
                DrawElement(g, el, 0f, 0f, firstSlide, null, page);
            }

            return bmp;
        }

        public static BitmapSource ToWpfBitmapSource(Bitmap bmp)
        {
            var rect = new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height);
            var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                var bs = BitmapSource.Create(
                    bmp.Width,
                    bmp.Height,
                    96,
                    96,
                    PixelFormats.Bgra32,
                    null,
                    data.Scan0,
                    data.Stride * bmp.Height,
                    data.Stride);
                bs.Freeze();
                return bs;
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        private static string FormatClock(string fmt)
        {
            try { return DateTime.Now.ToString(string.IsNullOrWhiteSpace(fmt) ? "HH:mm:ss" : fmt); }
            catch { return DateTime.Now.ToString("HH:mm:ss"); }
        }

        private static string FormatTimer(CgElement el)
        {
            int dur = Math.Clamp(el.TimerDurationSec, 0, 86400);
            if (el.TimerAnchorUtcTicks <= 0)
                el.TimerAnchorUtcTicks = DateTime.UtcNow.Ticks;

            int displaySec;
            if (el.TimerCountUp)
            {
                int elapsed = el.TimerRunning
                    ? Math.Max(0, (int)((DateTime.UtcNow.Ticks - el.TimerAnchorUtcTicks) / TimeSpan.TicksPerSecond))
                    : dur;
                displaySec = elapsed;
            }
            else
            {
                int remaining = el.TimerRunning
                    ? Math.Max(0, dur - (int)((DateTime.UtcNow.Ticks - el.TimerAnchorUtcTicks) / TimeSpan.TicksPerSecond))
                    : dur;
                displaySec = remaining;
            }

            var ts = TimeSpan.FromSeconds(displaySec);
            return ts.TotalHours >= 1.0
                ? $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}"
                : $"{ts.Minutes:00}:{ts.Seconds:00}";
        }

        private static System.Drawing.Color ParseColor(string? hex, System.Drawing.Color fallback, int alpha)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(hex)) return System.Drawing.Color.FromArgb(alpha, fallback);
                var c = ColorTranslator.FromHtml(hex.Trim());
                return System.Drawing.Color.FromArgb(alpha, c.R, c.G, c.B);
            }
            catch { return System.Drawing.Color.FromArgb(alpha, fallback); }
        }

        private static GraphicsPath BuildRoundedRectPath(RectangleF bounds, float radius)
        {
            var path = new GraphicsPath();
            if (radius <= 0.5f)
            {
                path.AddRectangle(bounds);
                return path;
            }
            float d = radius * 2f;
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    /// <summary>
    /// Full interactive 16:9 Local CG Designer window with drag/resize canvas, layers, properties inspector,
    /// safe-area guides, templates, JSON save/load, and live-on-air updates.
    /// </summary>
    public sealed class LocalCgDesignerWindow : Window
    {
        private const double CanvasW = 864.0; // 1920 * 0.45
        private const double CanvasH = 486.0; // 1080 * 0.45
        private const double Scale = CanvasW / 1920.0;

        private readonly List<CgPage> _pages;
        private int _pageIndex;
        private string? _currentShowFilePath;
        private int _selectedElementIdx = -1;
        private readonly HashSet<int> _selectedIndices = new();
        private readonly List<(int Index, double OrigX, double OrigY)> _dragOrigins = new();
        private readonly Func<string, bool> _getPageOnAir;
        private readonly Func<int> _getOnAirCount;
        private readonly Action<string, bool> _setPageOnAir;
        private readonly Action _clearAllOnAir;
        private readonly Action<CgPage, int> _onPageChanged;
        private readonly Func<BitmapSource?>? _getLivePgmPreview;
        private readonly Func<string, bool>? _getRollerPaused;
        private readonly Action<string>? _toggleRollerPause;
        private readonly Action<string>? _restartRoller;

        private readonly ComboBox _cmbPages;
        private readonly ComboBox _cmbPageType;
        private readonly ComboBox _cmbAnimType;
        private readonly TextBox _txtAnimMs;
        private readonly StackPanel _pnlStandardAnim;
        private readonly StackPanel _pnlRollerControls;
        private readonly TextBox _txtRollerSpeed;
        private readonly StackPanel _pnlRollerHeightBox;
        private readonly TextBox _txtRollerHeight;
        private readonly StackPanel _pnlCrawlWidthBox;
        private readonly TextBox _txtCrawlWidth;
        private readonly CheckBox _chkRollerLoop;
        private readonly Button _btnRollerPause;
        private readonly Button _btnRollerRestart;
        private bool _testRollerPaused;
        private long _testRollerPausedAtTicks;
        private long _testRollerPausedAccumTicks;
        private System.Windows.Threading.DispatcherTimer? _testAnimTimer;
        private System.Windows.Threading.DispatcherTimer? _liveCommitTimer;
        private System.Windows.Threading.DispatcherTimer? _livePgmTimer;
        private bool _previewRenderQueued;
        private readonly Button _btnOnAir;
        private readonly Button _btnAllOff;
        private readonly Button _btnUndo;
        private readonly Button _btnRedo;
        private readonly CheckBox _chkSafeGuides;
        private readonly CheckBox _chkLivePgm;
        private readonly ListBox _lstLayers;
        private readonly Border _canvasHolder;
        private readonly Viewbox _canvasViewbox;
        private readonly ScrollViewer _canvasScroll;
        private readonly Grid _stage;
        private readonly System.Windows.Controls.Image _imgLiveBg;
        private readonly System.Windows.Controls.Image _imgRollerTestBack;
        private readonly System.Windows.Controls.Image _imgRender;
        private readonly System.Windows.Controls.Image _imgRollerTestFront;
        private readonly Canvas _overlayCanvas;

        private int EffectiveDesignWidth => CurrentPage.IsCrawl
            ? Math.Clamp(CurrentPage.CrawlWidthPx > 0 ? CurrentPage.CrawlWidthPx : 3840, 1920, 16000)
            : 1920;
        private int EffectiveDesignHeight => CurrentPage.IsRoller
            ? Math.Clamp(CurrentPage.RollerHeightPx > 0 ? CurrentPage.RollerHeightPx : 2160, 1080, 12000)
            : 1080;
        private double EffectiveCanvasW => EffectiveDesignWidth * Scale;
        private double EffectiveCanvasH => EffectiveDesignHeight * Scale;
        private readonly StackPanel _inspectorPanel;
        private readonly StackPanel _pnlPageThumbs;
        private readonly Dictionary<string, BitmapSource> _pageThumbCache = new();
        private readonly Dictionary<string, System.Windows.Controls.Image> _pageThumbImages = new();
        private System.Windows.Point _thumbDragStart;
        private int _thumbDragSourceIdx = -1;
        private System.Windows.Point _layerDragStart;
        private int _layerDragSourceIdx = -1;
        private ListBoxItem? _layerDragHoveredItem;

        // Undo / Redo & Clipboard
        private readonly Stack<string> _undoStack = new();
        private readonly Stack<string> _redoStack = new();
        private string _lastSavedUndoState = "";
        private static List<CgElement> _elementClipboard = new();

        // Smart snap guides (1920x1080 coords, null when inactive)
        private double? _snapGuideX;
        private double? _snapGuideY;

        // Drag / resize / marquee state
        private bool _isDragging;
        private bool _isResizing;
        private bool _isMarqueeSelecting;
        private System.Windows.Point _dragStart;
        private System.Windows.Point _marqueeStart;
        private System.Windows.Point _marqueeCurrent;
        private readonly HashSet<int> _marqueeBaseSelection = new();
        private double _origW, _origH;
        private System.Windows.Threading.DispatcherTimer? _gifPreviewTimer;
        private bool _updatingUi;

        private CgPage CurrentPage => _pages[Math.Clamp(_pageIndex, 0, _pages.Count - 1)];
        private CgElement? SelectedElement => (_selectedElementIdx >= 0 && _selectedElementIdx < CurrentPage.Elements.Count)
            ? CurrentPage.Elements[_selectedElementIdx]
            : null;

        public LocalCgDesignerWindow(
            List<CgPage> pages,
            int activePageIndex,
            Func<string, bool> getPageOnAir,
            Func<int> getOnAirCount,
            Action<string, bool> setPageOnAir,
            Action clearAllOnAir,
            Action<CgPage, int> onPageChanged,
            Func<BitmapSource?>? getLivePgmPreview = null,
            Func<string, bool>? getRollerPaused = null,
            Action<string>? toggleRollerPause = null,
            Action<string>? restartRoller = null)
        {
            _pages = pages;
            _pageIndex = Math.Clamp(activePageIndex, 0, Math.Max(0, pages.Count - 1));
            _getPageOnAir = getPageOnAir;
            _getOnAirCount = getOnAirCount;
            _setPageOnAir = setPageOnAir;
            _clearAllOnAir = clearAllOnAir;
            _onPageChanged = onPageChanged;
            _getLivePgmPreview = getLivePgmPreview;
            _getRollerPaused = getRollerPaused;
            _toggleRollerPause = toggleRollerPause;
            _restartRoller = restartRoller;

            Title = "🎨 Local CG Designer (1920×1080 Alpha Overlay)";
            Width = 1360;
            Height = 720;
            MinWidth = 1140;
            MinHeight = 620;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(14, 18, 28));
            Foreground = System.Windows.Media.Brushes.White;

            var root = new DockPanel { Margin = new Thickness(10) };

            // TOP BAR: Fixed top-left ON AIR / All Off buttons + wrapping toolbar on the right
            var topBarDock = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var topBar = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            Button Btn(string label, byte r, byte g, byte b, RoutedEventHandler click, string? tip = null)
            {
                var btn = new Button
                {
                    Content = label, Height = 28, Padding = new Thickness(9, 0, 9, 0), Margin = new Thickness(0, 0, 5, 4),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b)),
                    Foreground = System.Windows.Media.Brushes.White, FontSize = 11, FontWeight = FontWeights.SemiBold,
                    BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                    ToolTip = tip
                };
                btn.Click += click;
                return btn;
            }

            var fixedLeftAirPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 0, 8, 0)
            };
            _btnOnAir = Btn("PAGE: OFF", 66, 66, 66, (_, __) =>
            {
                bool cur = _getPageOnAir(CurrentPage.Id);
                _setPageOnAir(CurrentPage.Id, !cur);
                RefreshPageDropdown();
                UpdateOnAirButton();
            }, "Toggle current CG page ON or OFF air on PGM");
            _btnOnAir.FontWeight = FontWeights.Black;
            fixedLeftAirPanel.Children.Add(_btnOnAir);

            _btnAllOff = Btn("✕ All Off", 153, 27, 27, (_, __) =>
            {
                _clearAllOnAir();
                RefreshPageDropdown();
                UpdateOnAirButton();
            }, "Take all ON AIR CG pages off air");
            fixedLeftAirPanel.Children.Add(_btnAllOff);

            DockPanel.SetDock(fixedLeftAirPanel, Dock.Left);
            topBarDock.Children.Add(fixedLeftAirPanel);

            topBar.Children.Add(new TextBlock { Text = "CG Page:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 4), FontWeight = FontWeights.Bold, FontSize = 11.5 });
            _cmbPages = new ComboBox { Width = 195, Height = 28, Margin = new Thickness(0, 0, 6, 4), FontSize = 11.5 };
            _cmbPages.SelectionChanged += (_, __) =>
            {
                if (_updatingUi || _cmbPages.SelectedIndex < 0) return;
                _pageIndex = _cmbPages.SelectedIndex;
                _selectedElementIdx = CurrentPage.Elements.Count > 0 ? 0 : -1;
                _selectedIndices.Clear();
                if (_selectedElementIdx >= 0) _selectedIndices.Add(_selectedElementIdx);
                UpdateOnAirButton();
                RefreshAll(true);
            };
            topBar.Children.Add(_cmbPages);

            topBar.Children.Add(Btn("✎ Rename", 51, 65, 85, (_, __) => RenameCurrentPage(), "Rename the current CG page"));
            topBar.Children.Add(Btn("+ New Page", 37, 99, 235, (_, __) => CreateNewPage(), "Create a new standard 1920×1080 CG page"));
            topBar.Children.Add(Btn("+ New Roller", 14, 116, 144, (_, __) => CreateNewRollerPage(), "Create a new vertical scrolling End Credits Roller page"));
            topBar.Children.Add(Btn("+ New Crawl", 124, 58, 237, (_, __) => CreateNewCrawlPage(), "Create a new horizontal scrolling End Credits Crawl page"));
            topBar.Children.Add(Btn("⧉ Duplicate", 51, 65, 85, (_, __) => DuplicatePage(), "Duplicate the current CG page"));
            topBar.Children.Add(Btn("✕ Delete", 127, 29, 29, (_, __) => DeletePage(), "Delete the current CG page"));
            topBar.Children.Add(Btn("📄 New File", 51, 65, 85, (_, __) => NewShowFile(), "Start a new CG show file"));
            topBar.Children.Add(Btn("📂 Open", 51, 65, 85, (_, __) => ImportJson(), "Open a saved CG show file (.json)"));
            topBar.Children.Add(Btn("💾 Save", 37, 99, 235, (_, __) => SaveShowFile(), "Save the current CG show file (Ctrl+S)"));
            topBar.Children.Add(Btn("💾 Save As...", 14, 116, 144, (_, __) => SaveShowFileAs(), "Save the CG show to a new .json file"));
            topBar.Children.Add(Btn("🖼 Export PNG", 51, 65, 85, (_, __) => ExportPng(), "Export the current page as a transparent 1920×1080 PNG"));
            topBar.Children.Add(Btn("📐 Import SVG", 14, 116, 144, (_, __) => ImportSvgFile(), "Import an SVG graphic (Figma / Illustrator) as editable shapes and text"));
            topBar.Children.Add(Btn("🎨 Brand Kit", 162, 28, 175, (_, __) => new LocalCgBrandKitDialog(this).ShowDialog(), "Manage channel Brand Kits (shared colors, fonts, and logo tokens)"));
            topBar.Children.Add(Btn("📊 Data...", 124, 58, 237, (_, __) => OpenDataBindingDialog(), "Link this page to a CSV file, Google Sheet, or live JSON URL"));

            _btnUndo = Btn("↶ Undo", 51, 65, 85, (_, __) => PerformUndo(), "Undo last edit (Ctrl+Z)");
            topBar.Children.Add(_btnUndo);

            _btnRedo = Btn("↷ Redo", 51, 65, 85, (_, __) => PerformRedo(), "Redo undone edit (Ctrl+Y)");
            topBar.Children.Add(_btnRedo);

            topBar.Children.Add(new TextBlock { Text = "Type:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 4), FontWeight = FontWeights.SemiBold, FontSize = 11, Foreground = System.Windows.Media.Brushes.LightGray });
            _cmbPageType = new ComboBox { Width = 88, Height = 28, Margin = new Thickness(0, 0, 5, 4), FontSize = 11, ToolTip = "Standard = static/animated page, Roller = vertical credits, Crawl = horizontal scrolling credits" };
            _cmbPageType.Items.Add("Standard");
            _cmbPageType.Items.Add("Roller");
            _cmbPageType.Items.Add("Crawl");
            _cmbPageType.SelectionChanged += (_, __) =>
            {
                if (_updatingUi || _cmbPageType.SelectedItem == null) return;
                CurrentPage.PageType = _cmbPageType.SelectedItem.ToString() ?? "Standard";
                SyncPageTypeControls();
                RefreshAll(true);
            };
            topBar.Children.Add(_cmbPageType);

            _pnlStandardAnim = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _pnlStandardAnim.Children.Add(new TextBlock { Text = "Anim:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 4, 4), FontWeight = FontWeights.SemiBold, FontSize = 11, Foreground = System.Windows.Media.Brushes.LightGray });
            _cmbAnimType = new ComboBox { Width = 100, Height = 28, Margin = new Thickness(0, 0, 4, 4), FontSize = 11 };
            foreach (var at in CgPage.AnimationTypes) _cmbAnimType.Items.Add(at);
            _cmbAnimType.SelectionChanged += (_, __) =>
            {
                if (_updatingUi || _cmbAnimType.SelectedItem == null) return;
                CurrentPage.AnimationType = _cmbAnimType.SelectedItem.ToString() ?? "SlideLeft";
                LocalCgStore.SavePages(_pages);
                _onPageChanged(CurrentPage, _pageIndex);
            };
            _pnlStandardAnim.Children.Add(_cmbAnimType);

            var animMsBox = CreateNumericBox(450, 150, 2000, 50, v =>
            {
                if (_updatingUi) return;
                CurrentPage.AnimationDurationMs = Math.Clamp((int)Math.Round(v), 150, 2000);
                ScheduleLiveCommit();
            }, out _txtAnimMs, width: 66, height: 28, tooltip: "Animation duration in milliseconds (150 - 2000)", onScrubCommit: FlushLiveCommit);
            animMsBox.Margin = new Thickness(0, 0, 4, 4);
            _pnlStandardAnim.Children.Add(animMsBox);
            _pnlStandardAnim.Children.Add(new TextBlock { Text = "ms", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 4), FontSize = 10.5, Foreground = System.Windows.Media.Brushes.Gray });
            topBar.Children.Add(_pnlStandardAnim);

            _pnlRollerControls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
            var lblRollerSpeed = new TextBlock { Text = "Speed:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 4, 4), FontWeight = FontWeights.SemiBold, FontSize = 11, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252)) };
            _pnlRollerControls.Children.Add(lblRollerSpeed);
            var rollerSpeedBox = CreateNumericBox(90, 20, 400, 10, v =>
            {
                if (_updatingUi) return;
                CurrentPage.RollerSpeedPxPerSec = Math.Clamp(v, 20, 400);
                ScheduleLiveCommit();
            }, out _txtRollerSpeed, width: 64, height: 28, tooltip: "Scroll speed in pixels per second (20 - 400)", scrubLabel: lblRollerSpeed, onScrubCommit: FlushLiveCommit);
            rollerSpeedBox.Margin = new Thickness(0, 0, 4, 4);
            _pnlRollerControls.Children.Add(rollerSpeedBox);
            _pnlRollerControls.Children.Add(new TextBlock { Text = "px/s", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 4), FontSize = 10.5, Foreground = System.Windows.Media.Brushes.Gray });

            _pnlRollerHeightBox = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var lblRollerHeight = new TextBlock { Text = "Height:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 4), FontWeight = FontWeights.SemiBold, FontSize = 11, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252)) };
            _pnlRollerHeightBox.Children.Add(lblRollerHeight);
            var rollerHeightBox = CreateNumericBox(2160, 1080, 12000, 270, v =>
            {
                if (_updatingUi) return;
                CurrentPage.RollerHeightPx = Math.Clamp((int)Math.Round(v), 1080, 12000);
                UpdateCanvasDimensions();
                QueueFastPreviewRender();
                RedrawSelectionOverlay();
                ScheduleLiveCommit();
            }, out _txtRollerHeight, width: 72, height: 28, tooltip: "Vertical canvas height in pixels (1080 = 1 screen, 2160 = 2 screens, 3240 = 3 screens, up to 12000)", scrubLabel: lblRollerHeight, onScrubCommit: FlushLiveCommit);
            rollerHeightBox.Margin = new Thickness(0, 0, 4, 4);
            _pnlRollerHeightBox.Children.Add(rollerHeightBox);
            _pnlRollerHeightBox.Children.Add(new TextBlock { Text = "px", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 4), FontSize = 10.5, Foreground = System.Windows.Media.Brushes.Gray });
            _pnlRollerControls.Children.Add(_pnlRollerHeightBox);

            _pnlCrawlWidthBox = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
            var lblCrawlWidth = new TextBlock { Text = "Width:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 4), FontWeight = FontWeights.SemiBold, FontSize = 11, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(196, 181, 253)) };
            _pnlCrawlWidthBox.Children.Add(lblCrawlWidth);
            var crawlWidthBox = CreateNumericBox(3840, 1920, 16000, 480, v =>
            {
                if (_updatingUi) return;
                CurrentPage.CrawlWidthPx = Math.Clamp((int)Math.Round(v), 1920, 16000);
                UpdateCanvasDimensions();
                QueueFastPreviewRender();
                RedrawSelectionOverlay();
                ScheduleLiveCommit();
            }, out _txtCrawlWidth, width: 72, height: 28, tooltip: "Horizontal canvas width in pixels (1920 = 1 screen, 3840 = 2 screens, 5760 = 3 screens, up to 16000)", scrubLabel: lblCrawlWidth, onScrubCommit: FlushLiveCommit);
            crawlWidthBox.Margin = new Thickness(0, 0, 4, 4);
            _pnlCrawlWidthBox.Children.Add(crawlWidthBox);
            _pnlCrawlWidthBox.Children.Add(new TextBlock { Text = "px", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 4), FontSize = 10.5, Foreground = System.Windows.Media.Brushes.Gray });
            _pnlRollerControls.Children.Add(_pnlCrawlWidthBox);
            _chkRollerLoop = new CheckBox
            {
                Content = "Loop", IsChecked = false, Foreground = System.Windows.Media.Brushes.LightGray,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 4), FontSize = 11,
                ToolTip = "Loop end credits continuously from bottom to top"
            };
            _chkRollerLoop.Checked += (_, __) => { if (_updatingUi) return; CurrentPage.RollerLoop = true; LocalCgStore.SavePages(_pages); _onPageChanged(CurrentPage, _pageIndex); };
            _chkRollerLoop.Unchecked += (_, __) => { if (_updatingUi) return; CurrentPage.RollerLoop = false; LocalCgStore.SavePages(_pages); _onPageChanged(CurrentPage, _pageIndex); };
            _pnlRollerControls.Children.Add(_chkRollerLoop);

            _btnRollerPause = Btn("⏸ Pause", 217, 119, 6, (_, __) =>
            {
                if (_testAnimTimer != null && _testAnimTimer.IsEnabled && CurrentPage.IsScrollingPage)
                {
                    long now = System.Diagnostics.Stopwatch.GetTimestamp();
                    if (!_testRollerPaused) { _testRollerPausedAtTicks = now; _testRollerPaused = true; }
                    else { _testRollerPausedAccumTicks += Math.Max(0, now - _testRollerPausedAtTicks); _testRollerPaused = false; }
                    UpdateOnAirButton();
                    return;
                }
                _toggleRollerPause?.Invoke(CurrentPage.Id);
                UpdateOnAirButton();
            });
            _btnRollerPause.ToolTip = "Pause or Resume Roller (live on-air or test preview)";
            _pnlRollerControls.Children.Add(_btnRollerPause);

            _btnRollerRestart = Btn("↺ Restart", 51, 65, 85, (_, __) =>
            {
                _restartRoller?.Invoke(CurrentPage.Id);
                UpdateOnAirButton();
            });
            _btnRollerRestart.ToolTip = "Restart live Roller from bottom";
            _pnlRollerControls.Children.Add(_btnRollerRestart);

            topBar.Children.Add(_pnlRollerControls);

            topBar.Children.Add(Btn("▶ Test", 22, 101, 52, (_, __) => RunTestAnimation(), "Preview page entrance/exit or roller animation on the canvas"));

            _chkSafeGuides = new CheckBox
            {
                Content = "Safe Guides", IsChecked = true, Foreground = System.Windows.Media.Brushes.LightGray,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 4), FontSize = 11
            };
            _chkSafeGuides.Checked += (_, __) => RedrawSelectionOverlay();
            _chkSafeGuides.Unchecked += (_, __) => RedrawSelectionOverlay();
            topBar.Children.Add(_chkSafeGuides);

            _chkLivePgm = new CheckBox
            {
                Content = "📺 Live PGM", IsChecked = false, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252)),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 4), FontSize = 11,
                ToolTip = "Show live PGM video behind the CG canvas for exact positioning"
            };
            _chkLivePgm.Checked += (_, __) => SetLivePgmBackgroundEnabled(true);
            _chkLivePgm.Unchecked += (_, __) => SetLivePgmBackgroundEnabled(false);
            topBar.Children.Add(_chkLivePgm);

            topBarDock.Children.Add(topBar);
            DockPanel.SetDock(topBarDock, Dock.Top);
            root.Children.Add(topBarDock);

            // MAIN 3-COLUMN WORKSPACE
            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(205) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });

            // LEFT: Add Elements + Layers
            var leftCard = new Border { Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 29, 44)), CornerRadius = new CornerRadius(6), Padding = new Thickness(8) };
            var leftDock = new DockPanel();
            var addStack = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            addStack.Children.Add(Btn("+ Text", 29, 78, 216, (_, __) => AddElement("Text"), "Add a Text element (supports {{Field}} data placeholders and --- slides)"));
            addStack.Children.Add(Btn("+ Box", 14, 116, 144, (_, __) => AddElement("Rect"), "Add a Rectangle / Rounded Box shape"));
            addStack.Children.Add(Btn("+ Ellipse", 14, 116, 144, (_, __) => AddElement("Ellipse"), "Add a Circle / Ellipse shape"));
            addStack.Children.Add(Btn("+ Triangle", 14, 116, 144, (_, __) => AddElement("Triangle"), "Add a Triangle / Pointer shape (rotatable)"));
            addStack.Children.Add(Btn("+ Star", 180, 83, 9, (_, __) => AddElement("Star"), "Add a 5-point broadcast Star shape"));
            addStack.Children.Add(Btn("+ Line", 14, 116, 144, (_, __) => AddElement("Line"), "Add a horizontal Line / Divider"));
            addStack.Children.Add(Btn("+ Badge", 185, 28, 28, (_, __) => AddElement("Badge"), "Add a TV Live Badge pill (e.g. ● LIVE, BREAKING)"));
            addStack.Children.Add(Btn("+ Bar", 21, 128, 61, (_, __) => AddElement("ProgressBar"), "Add a Progress / Poll Meter bar (0-100%, supports {{Field}})"));
            addStack.Children.Add(Btn("+ Image", 124, 58, 237, (_, __) => AddImageElement(), "Add an Image / Animated GIF / Logo element"));
            addStack.Children.Add(Btn("+ Clock", 217, 119, 6, (_, __) => AddElement("Clock"), "Add a live ticking Clock element"));
            addStack.Children.Add(Btn("+ Timer", 217, 119, 6, (_, __) => AddElement("Timer"), "Add a live Countdown / Stopwatch Timer element"));
            DockPanel.SetDock(addStack, Dock.Top);
            leftDock.Children.Add(addStack);

            var alignStack = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            alignStack.Children.Add(Btn("⫷L", 51, 65, 85, (_, __) => AlignSelected("Left"), "Align Left edges (selected elements or to canvas)"));
            alignStack.Children.Add(Btn("⫼C", 51, 65, 85, (_, __) => AlignSelected("CenterH"), "Align Horizontal Centers"));
            alignStack.Children.Add(Btn("⫸R", 51, 65, 85, (_, __) => AlignSelected("Right"), "Align Right edges"));
            alignStack.Children.Add(Btn("⫯T", 51, 65, 85, (_, __) => AlignSelected("Top"), "Align Top edges"));
            alignStack.Children.Add(Btn("⫰M", 51, 65, 85, (_, __) => AlignSelected("CenterV"), "Align Vertical Middles"));
            alignStack.Children.Add(Btn("⫱B", 51, 65, 85, (_, __) => AlignSelected("Bottom"), "Align Bottom edges"));
            alignStack.Children.Add(Btn("⇔H", 71, 85, 105, (_, __) => DistributeSelected(true), "Distribute evenly Horizontally (3+ selected)"));
            alignStack.Children.Add(Btn("⇕V", 71, 85, 105, (_, __) => DistributeSelected(false), "Distribute evenly Vertically (3+ selected)"));
            alignStack.Children.Add(Btn("⊞Grp", 30, 64, 175, (_, __) => GroupSelectedElements(), "Group selected elements together (Ctrl+G)"));
            alignStack.Children.Add(Btn("⊟Ung", 71, 85, 105, (_, __) => UngroupSelectedElements(), "Ungroup selected elements (Ctrl+Shift+G)"));
            DockPanel.SetDock(alignStack, Dock.Top);
            leftDock.Children.Add(alignStack);

            var layerBtns = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            layerBtns.Children.Add(Btn("All", 14, 116, 144, (_, __) => SelectAllElements(), "Select all elements on this page (Ctrl+A)"));
            layerBtns.Children.Add(Btn("▲", 51, 65, 85, (_, __) => MoveLayer(1), "Bring selected layer forward (up in Z-order)"));
            layerBtns.Children.Add(Btn("▼", 51, 65, 85, (_, __) => MoveLayer(-1), "Send selected layer backward (down in Z-order)"));
            layerBtns.Children.Add(Btn("⧉", 51, 65, 85, (_, __) => DuplicateLayer(), "Duplicate selected element(s) (Ctrl+D)"));
            layerBtns.Children.Add(Btn("👁", 51, 65, 85, (_, __) => ToggleLayerVisibility(), "Show / hide selected element(s)"));
            layerBtns.Children.Add(Btn("✕", 127, 29, 29, (_, __) => DeleteLayer(), "Delete selected element(s) (Del)"));
            DockPanel.SetDock(layerBtns, Dock.Bottom);
            leftDock.Children.Add(layerBtns);

            _lstLayers = new ListBox
            {
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(12, 16, 25)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(45, 58, 84)),
                FontSize = 11.5,
                SelectionMode = SelectionMode.Extended,
                AllowDrop = true,
                ToolTip = "Drag layers up or down to rearrange Z-order (Ctrl/Shift+Click to multi-select)"
            };
            _lstLayers.PreviewMouseLeftButtonDown += Layers_PreviewMouseLeftButtonDown;
            _lstLayers.PreviewMouseMove += Layers_PreviewMouseMove;
            _lstLayers.DragOver += Layers_DragOver;
            _lstLayers.DragLeave += Layers_DragLeave;
            _lstLayers.Drop += Layers_Drop;
            _lstLayers.SelectionChanged += (_, __) =>
            {
                if (_updatingUi) return;
                _selectedIndices.Clear();
                foreach (var obj in _lstLayers.SelectedItems)
                {
                    if (obj is ListBoxItem lbi && lbi.Tag is int idx && idx >= 0 && idx < CurrentPage.Elements.Count)
                    {
                        _selectedIndices.Add(idx);
                        string gid = CurrentPage.Elements[idx].GroupId;
                        if (!string.IsNullOrWhiteSpace(gid))
                        {
                            for (int gi = 0; gi < CurrentPage.Elements.Count; gi++)
                                if (string.Equals(CurrentPage.Elements[gi].GroupId, gid, StringComparison.Ordinal))
                                    _selectedIndices.Add(gi);
                        }
                    }
                }
                _selectedElementIdx = _selectedIndices.Count > 0 ? _selectedIndices.OrderByDescending(i => i).First() : -1;
                // Highlight all groupmates in the list box too
                _updatingUi = true;
                foreach (var obj in _lstLayers.Items)
                {
                    if (obj is ListBoxItem lbi && lbi.Tag is int idx)
                        lbi.IsSelected = _selectedIndices.Contains(idx);
                }
                _updatingUi = false;
                RedrawSelectionOverlay();
                BuildInspector();
            };
            _lstLayers.PreviewMouseRightButtonDown += Layers_MouseRightButtonDown;
            leftDock.Children.Add(_lstLayers);
            leftCard.Child = leftDock;
            Grid.SetColumn(leftCard, 0);
            body.Children.Add(leftCard);

            // CENTER: Interactive 16:9 Canvas (or tall vertically-scrollable canvas for Roller pages)
            _canvasHolder = new Border
            {
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(10, 13, 20)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(45, 58, 84)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6)
            };
            _canvasViewbox = new Viewbox { Stretch = Stretch.Uniform, Margin = new Thickness(8) };
            _canvasScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(8)
            };
            _stage = new Grid { Width = CanvasW, Height = CanvasH, ClipToBounds = true, Background = BuildCheckerBrush(), HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
            _imgLiveBg = new System.Windows.Controls.Image { Width = CanvasW, Height = CanvasH, Stretch = Stretch.Fill, IsHitTestVisible = false, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Top };
            _imgRollerTestBack = new System.Windows.Controls.Image { Width = CanvasW, Height = CanvasH, Stretch = Stretch.Fill, IsHitTestVisible = false, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Top };
            _imgRender = new System.Windows.Controls.Image { Width = CanvasW, Height = CanvasH, Stretch = Stretch.Fill, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Top };
            _imgRollerTestFront = new System.Windows.Controls.Image { Width = CanvasW, Height = CanvasH, Stretch = Stretch.Fill, IsHitTestVisible = false, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Top };
            _overlayCanvas = new Canvas { Width = CanvasW, Height = CanvasH, Background = System.Windows.Media.Brushes.Transparent, VerticalAlignment = VerticalAlignment.Top };
            _overlayCanvas.MouseLeftButtonDown += Canvas_MouseDown;
            _overlayCanvas.MouseMove += Canvas_MouseMove;
            _overlayCanvas.MouseLeftButtonUp += Canvas_MouseUp;
            _overlayCanvas.MouseRightButtonUp += Canvas_MouseRightButtonUp;
            _stage.Children.Add(_imgLiveBg);
            _stage.Children.Add(_imgRollerTestBack);
            _stage.Children.Add(_imgRender);
            _stage.Children.Add(_imgRollerTestFront);
            _stage.Children.Add(_overlayCanvas);
            _canvasViewbox.Child = _stage;
            _canvasHolder.Child = _canvasViewbox;
            Grid.SetColumn(_canvasHolder, 2);
            body.Children.Add(_canvasHolder);

            // RIGHT: Properties Inspector
            var rightCard = new Border { Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 29, 44)), CornerRadius = new CornerRadius(6), Padding = new Thickness(10) };
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            _inspectorPanel = new StackPanel();
            scroll.Content = _inspectorPanel;
            rightCard.Child = scroll;
            Grid.SetColumn(rightCard, 4);
            body.Children.Add(rightCard);

            // BOTTOM: Visual Page Thumbnail Strip (single-click to select, double-click to toggle ON AIR)
            var thumbCard = new Border
            {
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(18, 24, 38)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(45, 58, 84)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 5, 6, 5),
                Margin = new Thickness(0, 8, 0, 0),
                Height = 114
            };
            var thumbScroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            _pnlPageThumbs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            thumbScroll.Content = _pnlPageThumbs;
            thumbCard.Child = thumbScroll;
            DockPanel.SetDock(thumbCard, Dock.Bottom);
            root.Children.Add(thumbCard);

            root.Children.Add(body);
            Content = root;

            PreviewKeyDown += OnDesignerKeyDown;
            Action onBrandKitChanged = () => Dispatcher.BeginInvoke(() =>
            {
                _pageThumbCache.Clear();
                RefreshAll(false);
            });
            LocalCgBrandKitStore.BrandKitChanged += onBrandKitChanged;
            Closed += (_, __) =>
            {
                LocalCgBrandKitStore.BrandKitChanged -= onBrandKitChanged;
                _livePgmTimer?.Stop();
                _testAnimTimer?.Stop();
                _liveCommitTimer?.Stop();
                _gifPreviewTimer?.Stop();
            };
            _lastSavedUndoState = CaptureUndoStateJson();
            UpdateUndoRedoButtons();
            RefreshPageDropdown();
            _selectedElementIdx = CurrentPage.Elements.Count > 0 ? CurrentPage.Elements.Count - 1 : -1;
            UpdateOnAirButton();
            RefreshAll(false);
        }

        private string CaptureUndoStateJson()
        {
            return JsonSerializer.Serialize(_pages);
        }

        private void PushUndoSnapshot()
        {
            try
            {
                string snap = CaptureUndoStateJson();
                if (snap == _lastSavedUndoState) return;
                if (!string.IsNullOrEmpty(_lastSavedUndoState))
                {
                    _undoStack.Push(_lastSavedUndoState);
                    if (_undoStack.Count > 50)
                    {
                        var trimmed = _undoStack.Take(50).Reverse().ToList();
                        _undoStack.Clear();
                        foreach (var s in trimmed) _undoStack.Push(s);
                    }
                }
                _lastSavedUndoState = snap;
                _redoStack.Clear();
                UpdateUndoRedoButtons();
            }
            catch { }
        }

        private void PerformUndo()
        {
            if (_undoStack.Count == 0) return;
            try
            {
                string cur = CaptureUndoStateJson();
                _redoStack.Push(cur);
                string prev = _undoStack.Pop();
                RestoreFromSnapshot(prev);
                _lastSavedUndoState = prev;
                UpdateUndoRedoButtons();
            }
            catch { }
        }

        private void PerformRedo()
        {
            if (_redoStack.Count == 0) return;
            try
            {
                string cur = CaptureUndoStateJson();
                _undoStack.Push(cur);
                string next = _redoStack.Pop();
                RestoreFromSnapshot(next);
                _lastSavedUndoState = next;
                UpdateUndoRedoButtons();
            }
            catch { }
        }

        private void RestoreFromSnapshot(string json)
        {
            var restored = JsonSerializer.Deserialize<List<CgPage>>(json);
            if (restored == null || restored.Count == 0) return;
            _pages.Clear();
            _pages.AddRange(restored);
            _pageIndex = Math.Clamp(_pageIndex, 0, _pages.Count - 1);
            _selectedIndices.Clear();
            _selectedElementIdx = CurrentPage.Elements.Count > 0 ? Math.Min(Math.Max(0, _selectedElementIdx), CurrentPage.Elements.Count - 1) : -1;
            if (_selectedElementIdx >= 0) _selectedIndices.Add(_selectedElementIdx);
            RefreshPageDropdown();
            RefreshAll(true, recordUndo: false);
        }

        private void UpdateUndoRedoButtons()
        {
            if (_btnUndo != null) _btnUndo.Opacity = _undoStack.Count > 0 ? 1.0 : 0.45;
            if (_btnRedo != null) _btnRedo.Opacity = _redoStack.Count > 0 ? 1.0 : 0.45;
        }

        private void SetLivePgmBackgroundEnabled(bool enabled)
        {
            if (!enabled)
            {
                _livePgmTimer?.Stop();
                _imgLiveBg.Visibility = Visibility.Collapsed;
                _imgLiveBg.Source = null;
                return;
            }
            _imgLiveBg.Visibility = Visibility.Visible;
            if (_livePgmTimer == null)
            {
                _livePgmTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(66) };
                _livePgmTimer.Tick += (_, __) =>
                {
                    try
                    {
                        var src = _getLivePgmPreview?.Invoke();
                        if (src != null) _imgLiveBg.Source = src;
                    }
                    catch { }
                };
            }
            try
            {
                var src = _getLivePgmPreview?.Invoke();
                if (src != null) _imgLiveBg.Source = src;
            }
            catch { }
            _livePgmTimer.Start();
        }

        private static DrawingBrush BuildCheckerBrush()
        {
            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(new SolidColorBrush(System.Windows.Media.Color.FromRgb(26, 30, 42)), null, new RectangleGeometry(new Rect(0, 0, 24, 24))));
            group.Children.Add(new GeometryDrawing(new SolidColorBrush(System.Windows.Media.Color.FromRgb(36, 42, 58)), null, new RectangleGeometry(new Rect(0, 0, 12, 12))));
            group.Children.Add(new GeometryDrawing(new SolidColorBrush(System.Windows.Media.Color.FromRgb(36, 42, 58)), null, new RectangleGeometry(new Rect(12, 12, 12, 12))));
            return new DrawingBrush(group) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 24, 24), ViewportUnits = BrushMappingMode.Absolute };
        }

        public void SyncExternalOnAirState()
        {
            RefreshPageDropdown();
            UpdateOnAirButton();
            RefreshPageThumbnailStrip(rebuildActiveThumb: false);
        }

        private void UpdateOnAirButton()
        {
            bool on = _getPageOnAir(CurrentPage.Id);
            int total = _getOnAirCount();
            string extra = total > 1 || (!on && total > 0) ? $" ({total} live)" : "";
            _btnOnAir.Content = on ? $"● PAGE: ON AIR{extra}" : $"PAGE: OFF{extra}";
            _btnOnAir.Background = new SolidColorBrush(on
                ? System.Windows.Media.Color.FromRgb(46, 125, 50)
                : System.Windows.Media.Color.FromRgb(66, 66, 66));
            _btnAllOff.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_btnRollerPause != null)
            {
                bool testRunning = _testAnimTimer != null && _testAnimTimer.IsEnabled && CurrentPage.IsScrollingPage;
                bool paused = testRunning ? _testRollerPaused : (_getRollerPaused?.Invoke(CurrentPage.Id) ?? false);
                _btnRollerPause.Content = paused ? "▶ Resume" : "⏸ Pause";
                _btnRollerPause.Background = new SolidColorBrush(paused
                    ? System.Windows.Media.Color.FromRgb(22, 163, 74)
                    : System.Windows.Media.Color.FromRgb(217, 119, 6));
            }
        }

        private void RefreshPageDropdown()
        {
            _updatingUi = true;
            _cmbPages.Items.Clear();
            foreach (var p in _pages)
            {
                bool live = _getPageOnAir(p.Id);
                _cmbPages.Items.Add(live ? $"● {p.Name}" : p.Name);
            }
            _cmbPages.SelectedIndex = Math.Clamp(_pageIndex, 0, Math.Max(0, _pages.Count - 1));
            _updatingUi = false;
        }

        private void RefreshAll(bool notifyLive, bool recordUndo = true)
        {
            _updatingUi = true;
            _selectedIndices.RemoveWhere(i => i < 0 || i >= CurrentPage.Elements.Count);
            if (_selectedIndices.Count == 0 && _selectedElementIdx >= 0 && _selectedElementIdx < CurrentPage.Elements.Count)
                _selectedIndices.Add(_selectedElementIdx);
            _lstLayers.Items.Clear();
            for (int i = CurrentPage.Elements.Count - 1; i >= 0; i--)
            {
                var el = CurrentPage.Elements[i];
                string icon = el.Kind switch
                {
                    "Rect" => "▭",
                    "Ellipse" => "◯",
                    "Triangle" => "▲",
                    "Star" => "★",
                    "Line" => "━",
                    "Badge" => "●",
                    "ProgressBar" => "▬",
                    "Image" => "🖼",
                    "Clock" => "🕒",
                    "Timer" => "⏱",
                    _ => "T"
                };
                string pin = (CurrentPage.IsScrollingPage && el.StayStaticOnRoller) ? "  📌" : "";
                string grp = string.IsNullOrWhiteSpace(el.GroupId) ? "" : "  ⊞";
                string vis = el.Visible ? "" : " (hidden)";
                _lstLayers.Items.Add(new ListBoxItem
                {
                    Content = $"{icon}  {el.Name}{grp}{pin}{vis}",
                    Tag = i,
                    IsSelected = _selectedIndices.Contains(i)
                });
            }
            if (_cmbPageType != null)
                _cmbPageType.SelectedItem = CurrentPage.IsRoller ? "Roller" : CurrentPage.IsCrawl ? "Crawl" : "Standard";
            if (_txtRollerSpeed != null)
                _txtRollerSpeed.Text = ((int)Math.Round(Math.Clamp(CurrentPage.RollerSpeedPxPerSec > 0 ? CurrentPage.RollerSpeedPxPerSec : 90, 20, 400))).ToString();
            if (_txtRollerHeight != null)
                _txtRollerHeight.Text = Math.Clamp(CurrentPage.RollerHeightPx > 0 ? CurrentPage.RollerHeightPx : 2160, 1080, 12000).ToString();
            if (_txtCrawlWidth != null)
                _txtCrawlWidth.Text = Math.Clamp(CurrentPage.CrawlWidthPx > 0 ? CurrentPage.CrawlWidthPx : 3840, 1920, 16000).ToString();
            if (_chkRollerLoop != null)
                _chkRollerLoop.IsChecked = CurrentPage.RollerLoop;
            SyncPageTypeControls();
            if (_cmbAnimType != null)
                _cmbAnimType.SelectedItem = CgPage.AnimationTypes.Contains(CurrentPage.AnimationType) ? CurrentPage.AnimationType : "SlideLeft";
            if (_txtAnimMs != null)
                _txtAnimMs.Text = Math.Clamp(CurrentPage.AnimationDurationMs > 0 ? CurrentPage.AnimationDurationMs : 450, 150, 2000).ToString();
            _updatingUi = false;

            RenderCanvasPreview();
            RedrawSelectionOverlay();
            BuildInspector();
            SyncGifPreviewTimer();

            if (notifyLive)
            {
                if (recordUndo) PushUndoSnapshot();
                LocalCgStore.SavePages(_pages);
                _onPageChanged(CurrentPage, _pageIndex);
            }
            RefreshPageThumbnailStrip(rebuildActiveThumb: true);
        }

        private void UpdateActivePageThumbInPlace()
        {
            if (_pnlPageThumbs == null || _pages.Count == 0) return;
            var cur = CurrentPage;
            if (_pageThumbImages.TryGetValue(cur.Id, out var img))
            {
                using var tbmp = LocalCgRenderer.RenderPageScaled(cur, 192, 108);
                var src = LocalCgRenderer.ToWpfBitmapSource(tbmp);
                _pageThumbCache[cur.Id] = src;
                img.Source = src;
            }
        }

        private void RefreshPageThumbnailStrip(bool rebuildActiveThumb)
        {
            if (_pnlPageThumbs == null) return;
            if (rebuildActiveThumb && _pages.Count > 0)
            {
                var cur = CurrentPage;
                using var tbmp = LocalCgRenderer.RenderPageScaled(cur, 192, 108);
                _pageThumbCache[cur.Id] = LocalCgRenderer.ToWpfBitmapSource(tbmp);
            }

            _pnlPageThumbs.Children.Clear();
            _pageThumbImages.Clear();
            var checker = BuildCheckerBrush();
            for (int i = 0; i < _pages.Count; i++)
            {
                int pageIdx = i;
                var p = _pages[i];
                bool isSelected = pageIdx == _pageIndex;
                bool isLive = _getPageOnAir(p.Id);

                if (!_pageThumbCache.TryGetValue(p.Id, out var thumbSrc))
                {
                    using var tbmp = LocalCgRenderer.RenderPageScaled(p, 192, 108);
                    thumbSrc = LocalCgRenderer.ToWpfBitmapSource(tbmp);
                    _pageThumbCache[p.Id] = thumbSrc;
                }

                var defaultBorderBrush = new SolidColorBrush(isLive
                    ? System.Windows.Media.Color.FromRgb(34, 197, 94)
                    : isSelected
                        ? System.Windows.Media.Color.FromRgb(56, 189, 248)
                        : System.Windows.Media.Color.FromRgb(51, 65, 85));

                var card = new Border
                {
                    Width = 148,
                    Margin = new Thickness(0, 0, 7, 0),
                    Padding = new Thickness(3),
                    CornerRadius = new CornerRadius(5),
                    Background = new SolidColorBrush(isSelected
                        ? System.Windows.Media.Color.FromRgb(30, 41, 59)
                        : System.Windows.Media.Color.FromRgb(15, 20, 32)),
                    BorderBrush = defaultBorderBrush,
                    BorderThickness = new Thickness(isSelected || isLive ? 2 : 1),
                    Cursor = Cursors.Hand,
                    AllowDrop = true,
                    ToolTip = $"{p.Name}\nClick to edit • Double-click to toggle ON/OFF AIR • Drag to reorder"
                };

                var sp = new StackPanel();
                var imgGrid = new Grid { Width = 138, Height = 76, Background = checker, ClipToBounds = true };
                var thumbImg = new System.Windows.Controls.Image { Source = thumbSrc, Stretch = Stretch.Uniform };
                _pageThumbImages[p.Id] = thumbImg;
                imgGrid.Children.Add(thumbImg);

                if (isLive)
                {
                    imgGrid.Children.Add(new Border
                    {
                        Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(220, 22, 163, 74)),
                        CornerRadius = new CornerRadius(3),
                        Padding = new Thickness(4, 1, 4, 1),
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(3),
                        Child = new TextBlock { Text = "● LIVE", FontSize = 8.5, FontWeight = FontWeights.Black, Foreground = System.Windows.Media.Brushes.White }
                    });
                }
                if (p.IsRoller || p.IsCrawl)
                {
                    imgGrid.Children.Add(new Border
                    {
                        Background = new SolidColorBrush(p.IsCrawl
                            ? System.Windows.Media.Color.FromArgb(215, 124, 58, 237)
                            : System.Windows.Media.Color.FromArgb(215, 14, 116, 144)),
                        CornerRadius = new CornerRadius(3),
                        Padding = new Thickness(4, 1, 4, 1),
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(3),
                        Child = new TextBlock { Text = p.IsCrawl ? "↔ CRAWL" : "🎞 ROLL", FontSize = 8, FontWeight = FontWeights.Bold, Foreground = System.Windows.Media.Brushes.White }
                    });
                }

                sp.Children.Add(imgGrid);
                sp.Children.Add(new TextBlock
                {
                    Text = $"{pageIdx + 1}. {p.Name}",
                    FontSize = 9.5,
                    FontWeight = isSelected ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = isSelected ? System.Windows.Media.Brushes.White : System.Windows.Media.Brushes.LightGray,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(2, 2, 2, 0)
                });
                card.Child = sp;

                card.MouseLeftButtonDown += (_, e) =>
                {
                    _thumbDragStart = e.GetPosition(this);
                    _thumbDragSourceIdx = pageIdx;
                    if (e.ClickCount >= 2)
                    {
                        _thumbDragSourceIdx = -1;
                        _pageIndex = pageIdx;
                        _setPageOnAir(p.Id, !_getPageOnAir(p.Id));
                        RefreshPageDropdown();
                        UpdateOnAirButton();
                        RefreshAll(false);
                        return;
                    }
                    if (_pageIndex != pageIdx)
                    {
                        _pageIndex = pageIdx;
                        _selectedElementIdx = CurrentPage.Elements.Count > 0 ? 0 : -1;
                        _selectedIndices.Clear();
                        if (_selectedElementIdx >= 0) _selectedIndices.Add(_selectedElementIdx);
                        RefreshPageDropdown();
                        UpdateOnAirButton();
                        RefreshAll(true, recordUndo: false);
                    }
                };
                card.MouseMove += (_, e) =>
                {
                    if (e.LeftButton != MouseButtonState.Pressed || _thumbDragSourceIdx != pageIdx) return;
                    var pos = e.GetPosition(this);
                    if (Math.Abs(pos.X - _thumbDragStart.X) > 8 || Math.Abs(pos.Y - _thumbDragStart.Y) > 8)
                    {
                        int srcIdx = _thumbDragSourceIdx;
                        _thumbDragSourceIdx = -1;
                        DragDrop.DoDragDrop(card, new DataObject("LocalCgPageIndex", srcIdx), DragDropEffects.Move);
                    }
                };
                card.DragOver += (_, e) =>
                {
                    if (e.Data.GetDataPresent("LocalCgPageIndex"))
                    {
                        e.Effects = DragDropEffects.Move;
                        card.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(250, 204, 21));
                    }
                    else e.Effects = DragDropEffects.None;
                    e.Handled = true;
                };
                card.DragLeave += (_, __) => card.BorderBrush = defaultBorderBrush;
                card.Drop += (_, e) =>
                {
                    card.BorderBrush = defaultBorderBrush;
                    if (!e.Data.GetDataPresent("LocalCgPageIndex")) return;
                    int srcIdx = (int)e.Data.GetData("LocalCgPageIndex");
                    int dstIdx = pageIdx;
                    if (srcIdx < 0 || srcIdx >= _pages.Count || dstIdx < 0 || dstIdx >= _pages.Count || srcIdx == dstIdx) return;
                    var moved = _pages[srcIdx];
                    _pages.RemoveAt(srcIdx);
                    _pages.Insert(dstIdx, moved);
                    _pageIndex = dstIdx;
                    RefreshPageDropdown();
                    UpdateOnAirButton();
                    RefreshAll(true);
                    e.Handled = true;
                };
                _pnlPageThumbs.Children.Add(card);
            }
        }

        private void UpdateCanvasDimensions(bool force16x9Test = false)
        {
            if (_stage == null || _canvasHolder == null) return;
            bool scrollable = CurrentPage.IsScrollingPage && !force16x9Test;
            double cw = scrollable ? EffectiveCanvasW : CanvasW;
            double ch = scrollable ? EffectiveCanvasH : CanvasH;

            if (scrollable)
            {
                if (!ReferenceEquals(_canvasHolder.Child, _canvasScroll))
                {
                    _canvasViewbox.Child = null;
                    _canvasScroll.Content = _stage;
                    _canvasHolder.Child = _canvasScroll;
                }
                _stage.HorizontalAlignment = CurrentPage.IsCrawl ? System.Windows.HorizontalAlignment.Left : System.Windows.HorizontalAlignment.Center;
            }
            else
            {
                if (!ReferenceEquals(_canvasHolder.Child, _canvasViewbox))
                {
                    _canvasScroll.Content = null;
                    _canvasViewbox.Child = _stage;
                    _canvasHolder.Child = _canvasViewbox;
                }
                _stage.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
            }

            _stage.Width = cw;
            _stage.Height = ch;
            _overlayCanvas.Width = cw;
            _overlayCanvas.Height = ch;
            if (!force16x9Test)
            {
                _imgRender.Width = cw;
                _imgRender.Height = ch;
            }
        }

        private void SyncGifPreviewTimer()
        {
            bool needLiveAnim = _pages.Count > 0 && (CurrentPage.HasAnimatedGif || CurrentPage.HasFlareEffect);
            if (needLiveAnim)
            {
                if (_gifPreviewTimer == null)
                {
                    _gifPreviewTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
                    _gifPreviewTimer.Tick += (_, __) =>
                    {
                        if ((_testAnimTimer != null && _testAnimTimer.IsEnabled) || _isDragging || _isResizing || _isMarqueeSelecting) return;
                        if (_pages.Count == 0 || (!CurrentPage.HasAnimatedGif && !CurrentPage.HasFlareEffect))
                        {
                            _gifPreviewTimer?.Stop();
                            return;
                        }
                        QueueFastPreviewRender();
                    };
                }
                if (!_gifPreviewTimer.IsEnabled) _gifPreviewTimer.Start();
            }
            else
            {
                _gifPreviewTimer?.Stop();
            }
        }

        private void RenderCanvasPreview()
        {
            int dw = EffectiveDesignWidth;
            int dh = EffectiveDesignHeight;
            int cw = Math.Max((int)CanvasW, (int)Math.Round(dw * Scale));
            int ch = Math.Max((int)CanvasH, (int)Math.Round(dh * Scale));
            using var bmp = LocalCgRenderer.RenderPageScaled(CurrentPage, cw, ch, dh, dw);
            _imgRender.Source = LocalCgRenderer.ToWpfBitmapSource(bmp);
        }

        private void QueueFastPreviewRender()
        {
            if (_previewRenderQueued) return;
            _previewRenderQueued = true;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, new Action(() =>
            {
                _previewRenderQueued = false;
                RenderCanvasPreview();
            }));
        }

        private void ScheduleLiveCommit()
        {
            if (_liveCommitTimer == null)
            {
                _liveCommitTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
                _liveCommitTimer.Tick += (_, __) => FlushLiveCommit();
            }
            _liveCommitTimer.Stop();
            _liveCommitTimer.Start();
        }

        private void FlushLiveCommit()
        {
            if (_liveCommitTimer != null && _liveCommitTimer.IsEnabled)
                _liveCommitTimer.Stop();
            PushUndoSnapshot();
            LocalCgStore.SavePages(_pages);
            _onPageChanged(CurrentPage, _pageIndex);
            UpdateActivePageThumbInPlace();
        }

        private void SyncPageTypeControls()
        {
            bool scrolling = CurrentPage.IsScrollingPage;
            if (_pnlStandardAnim != null) _pnlStandardAnim.Visibility = scrolling ? Visibility.Collapsed : Visibility.Visible;
            if (_pnlRollerControls != null) _pnlRollerControls.Visibility = scrolling ? Visibility.Visible : Visibility.Collapsed;
            if (_pnlRollerHeightBox != null) _pnlRollerHeightBox.Visibility = CurrentPage.IsRoller ? Visibility.Visible : Visibility.Collapsed;
            if (_pnlCrawlWidthBox != null) _pnlCrawlWidthBox.Visibility = CurrentPage.IsCrawl ? Visibility.Visible : Visibility.Collapsed;
            UpdateCanvasDimensions();
        }

        private void RunTestAnimation()
        {
            if (_testAnimTimer != null && _testAnimTimer.IsEnabled)
            {
                _testAnimTimer.Stop();
                _imgRender.Opacity = 1.0;
                _imgRender.RenderTransform = Transform.Identity;
                _imgRender.Clip = null;
                _imgRender.Width = CanvasW;
                _imgRender.Height = CanvasH;
                _imgRender.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
                _imgRender.VerticalAlignment = VerticalAlignment.Stretch;
                _imgRollerTestBack.Visibility = Visibility.Collapsed;
                _imgRollerTestFront.Visibility = Visibility.Collapsed;
                UpdateCanvasDimensions(force16x9Test: false);
                RenderCanvasPreview();
                return;
            }

            if (CurrentPage.IsCrawl)
            {
                UpdateCanvasDimensions(force16x9Test: true);
                var (backBmp, frontBmp) = LocalCgRenderer.RenderRollerStaticLayers(CurrentPage);
                if (backBmp != null) { using (backBmp) _imgRollerTestBack.Source = LocalCgRenderer.ToWpfBitmapSource(backBmp); _imgRollerTestBack.Visibility = Visibility.Visible; }
                else _imgRollerTestBack.Visibility = Visibility.Collapsed;
                if (frontBmp != null) { using (frontBmp) _imgRollerTestFront.Source = LocalCgRenderer.ToWpfBitmapSource(frontBmp); _imgRollerTestFront.Visibility = Visibility.Visible; }
                else _imgRollerTestFront.Visibility = Visibility.Collapsed;

                using var stripBmp = LocalCgRenderer.RenderCrawlStrip(CurrentPage);
                int stripW = stripBmp.Width;
                _imgRender.Source = LocalCgRenderer.ToWpfBitmapSource(stripBmp);
                _imgRender.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
                _imgRender.VerticalAlignment = VerticalAlignment.Top;
                _imgRender.Width = stripW * Scale;
                _imgRender.Height = CanvasH;
                _imgRender.Opacity = 1.0;
                _imgRender.Clip = null;

                double speed = Math.Clamp(CurrentPage.RollerSpeedPxPerSec > 0 ? CurrentPage.RollerSpeedPxPerSec : 90, 20, 400);
                double travel = 1920.0 + stripW;
                _testRollerPaused = false;
                _testRollerPausedAtTicks = 0;
                _testRollerPausedAccumTicks = 0;
                long crawlStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                _testAnimTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
                _testAnimTimer.Tick += (_, __) =>
                {
                    long now = System.Diagnostics.Stopwatch.GetTimestamp();
                    long effNow = _testRollerPaused ? _testRollerPausedAtTicks : now;
                    double elapsedSec = Math.Max(0.0, (effNow - crawlStartTicks - _testRollerPausedAccumTicks) / (double)System.Diagnostics.Stopwatch.Frequency);
                    double dist = elapsedSec * speed;
                    if (dist >= travel)
                    {
                        if (CurrentPage.RollerLoop)
                        {
                            dist %= travel;
                        }
                        else
                        {
                            _testAnimTimer?.Stop();
                            _imgRender.RenderTransform = Transform.Identity;
                            _imgRender.Width = CanvasW;
                            _imgRender.Height = CanvasH;
                            _imgRender.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
                            _imgRender.VerticalAlignment = VerticalAlignment.Stretch;
                            _imgRollerTestBack.Visibility = Visibility.Collapsed;
                            _imgRollerTestFront.Visibility = Visibility.Collapsed;
                            UpdateCanvasDimensions(force16x9Test: false);
                            RenderCanvasPreview();
                            return;
                        }
                    }
                    double offsetX = (1920.0 - dist) * Scale;
                    _imgRender.RenderTransform = new TranslateTransform(offsetX, 0);
                };
                _testAnimTimer.Start();
                return;
            }

            if (CurrentPage.IsRoller)
            {
                UpdateCanvasDimensions(force16x9Test: true);
                var (backBmp, frontBmp) = LocalCgRenderer.RenderRollerStaticLayers(CurrentPage);
                if (backBmp != null) { using (backBmp) _imgRollerTestBack.Source = LocalCgRenderer.ToWpfBitmapSource(backBmp); _imgRollerTestBack.Visibility = Visibility.Visible; }
                else _imgRollerTestBack.Visibility = Visibility.Collapsed;
                if (frontBmp != null) { using (frontBmp) _imgRollerTestFront.Source = LocalCgRenderer.ToWpfBitmapSource(frontBmp); _imgRollerTestFront.Visibility = Visibility.Visible; }
                else _imgRollerTestFront.Visibility = Visibility.Collapsed;

                using var stripBmp = LocalCgRenderer.RenderRollerStrip(CurrentPage);
                int stripH = stripBmp.Height;
                _imgRender.Source = LocalCgRenderer.ToWpfBitmapSource(stripBmp);
                _imgRender.VerticalAlignment = VerticalAlignment.Top;
                _imgRender.Height = stripH * Scale;
                _imgRender.Opacity = 1.0;
                _imgRender.Clip = null;

                double speed = Math.Clamp(CurrentPage.RollerSpeedPxPerSec > 0 ? CurrentPage.RollerSpeedPxPerSec : 90, 20, 400);
                double travel = 1080.0 + stripH;
                _testRollerPaused = false;
                _testRollerPausedAtTicks = 0;
                _testRollerPausedAccumTicks = 0;
                long rollerStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                _testAnimTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
                _testAnimTimer.Tick += (_, __) =>
                {
                    long now = System.Diagnostics.Stopwatch.GetTimestamp();
                    long effNow = _testRollerPaused ? _testRollerPausedAtTicks : now;
                    double elapsedSec = Math.Max(0.0, (effNow - rollerStartTicks - _testRollerPausedAccumTicks) / (double)System.Diagnostics.Stopwatch.Frequency);
                    double dist = elapsedSec * speed;
                    if (dist >= travel)
                    {
                        if (CurrentPage.RollerLoop)
                        {
                            dist %= travel;
                        }
                        else
                        {
                            _testAnimTimer?.Stop();
                            _imgRender.RenderTransform = Transform.Identity;
                            _imgRender.Height = CanvasH;
                            _imgRender.VerticalAlignment = VerticalAlignment.Stretch;
                            _imgRollerTestBack.Visibility = Visibility.Collapsed;
                            _imgRollerTestFront.Visibility = Visibility.Collapsed;
                            UpdateCanvasDimensions(force16x9Test: false);
                            RenderCanvasPreview();
                            return;
                        }
                    }
                    double offsetY = (1080.0 - dist) * Scale;
                    _imgRender.RenderTransform = new TranslateTransform(0, offsetY);
                };
                _testAnimTimer.Start();
                return;
            }

            string anim = CurrentPage.AnimationType ?? "SlideLeft";
            int durMs = Math.Clamp(CurrentPage.AnimationDurationMs > 0 ? CurrentPage.AnimationDurationMs : 450, 150, 2000);
            if (string.Equals(anim, "None", StringComparison.OrdinalIgnoreCase))
            {
                _imgRender.Opacity = 1.0;
                _imgRender.RenderTransform = Transform.Identity;
                _imgRender.Clip = null;
                return;
            }

            long startTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            _testAnimTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _testAnimTimer.Tick += (_, __) =>
            {
                double elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - startTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                double t = Math.Clamp(elapsedMs / durMs, 0.0, 1.0);
                double p = 1.0 - Math.Pow(1.0 - t, 3.0); // cubic ease-out

                _imgRender.Opacity = 1.0;
                _imgRender.RenderTransform = Transform.Identity;
                _imgRender.Clip = null;

                switch (anim)
                {
                    case "Fade":
                        _imgRender.Opacity = p;
                        break;
                    case "SlideLeft":
                        _imgRender.Opacity = p;
                        _imgRender.RenderTransform = new TranslateTransform(-(1.0 - p) * (CanvasW * 0.25), 0);
                        break;
                    case "SlideRight":
                        _imgRender.Opacity = p;
                        _imgRender.RenderTransform = new TranslateTransform((1.0 - p) * (CanvasW * 0.25), 0);
                        break;
                    case "SlideUp":
                        _imgRender.Opacity = p;
                        _imgRender.RenderTransform = new TranslateTransform(0, (1.0 - p) * (CanvasH * 0.25));
                        break;
                    case "SlideDown":
                        _imgRender.Opacity = p;
                        _imgRender.RenderTransform = new TranslateTransform(0, -(1.0 - p) * (CanvasH * 0.25));
                        break;
                    case "WipeLeft":
                        _imgRender.Clip = new RectangleGeometry(new Rect(0, 0, CanvasW * p, CanvasH));
                        break;
                    case "WipeRight":
                        double w = CanvasW * p;
                        _imgRender.Clip = new RectangleGeometry(new Rect(CanvasW - w, 0, w, CanvasH));
                        break;
                    case "ZoomIn":
                        double sc = 0.82 + 0.18 * p;
                        _imgRender.Opacity = p;
                        _imgRender.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
                        _imgRender.RenderTransform = new ScaleTransform(sc, sc);
                        break;
                }

                if (t >= 1.0)
                {
                    _testAnimTimer?.Stop();
                    _imgRender.Opacity = 1.0;
                    _imgRender.RenderTransform = Transform.Identity;
                    _imgRender.Clip = null;
                }
            };
            _testAnimTimer.Start();
        }

        private void SelectAllElements()
        {
            _selectedIndices.Clear();
            for (int i = 0; i < CurrentPage.Elements.Count; i++)
                _selectedIndices.Add(i);
            _selectedElementIdx = CurrentPage.Elements.Count > 0 ? 0 : -1;
            RefreshAll(false);
        }

        private void RedrawSelectionOverlay()
        {
            _overlayCanvas.Children.Clear();

            if (_chkSafeGuides.IsChecked == true)
            {
                // Action Safe (90%) & Title Safe (80%) on Screen 1
                DrawSafeRect(0.05, System.Windows.Media.Color.FromArgb(70, 148, 163, 184));
                DrawSafeRect(0.10, System.Windows.Media.Color.FromArgb(95, 56, 189, 248));
            }

            if (CurrentPage.IsRoller)
            {
                // Draw horizontal screen-height markers every 1080 px down the tall Roller canvas
                int dh = EffectiveDesignHeight;
                for (int sy = 1080; sy < dh; sy += 1080)
                {
                    double cy = sy * Scale;
                    var sepLine = new System.Windows.Shapes.Line
                    {
                        X1 = 0, Y1 = cy, X2 = CanvasW, Y2 = cy,
                        Stroke = new SolidColorBrush(System.Windows.Media.Color.FromArgb(140, 56, 189, 248)),
                        StrokeThickness = 1,
                        StrokeDashArray = new DoubleCollection { 6, 4 },
                        IsHitTestVisible = false
                    };
                    _overlayCanvas.Children.Add(sepLine);
                    var lbl = new TextBlock
                    {
                        Text = $"Screen {(sy / 1080) + 1} (Y={sy})",
                        FontSize = 9.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(System.Windows.Media.Color.FromArgb(190, 125, 211, 252)),
                        IsHitTestVisible = false
                    };
                    Canvas.SetLeft(lbl, 8);
                    Canvas.SetTop(lbl, cy + 3);
                    _overlayCanvas.Children.Add(lbl);
                }
            }
            else if (CurrentPage.IsCrawl)
            {
                // Draw vertical screen-width markers every 1920 px across the wide Crawl canvas
                int dw = EffectiveDesignWidth;
                for (int sx = 1920; sx < dw; sx += 1920)
                {
                    double cx = sx * Scale;
                    var sepLine = new System.Windows.Shapes.Line
                    {
                        X1 = cx, Y1 = 0, X2 = cx, Y2 = CanvasH,
                        Stroke = new SolidColorBrush(System.Windows.Media.Color.FromArgb(140, 196, 181, 253)),
                        StrokeThickness = 1,
                        StrokeDashArray = new DoubleCollection { 6, 4 },
                        IsHitTestVisible = false
                    };
                    _overlayCanvas.Children.Add(sepLine);
                    var lbl = new TextBlock
                    {
                        Text = $"Screen {(sx / 1920) + 1} (X={sx})",
                        FontSize = 9.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(System.Windows.Media.Color.FromArgb(190, 196, 181, 253)),
                        IsHitTestVisible = false
                    };
                    Canvas.SetLeft(lbl, cx + 6);
                    Canvas.SetTop(lbl, 8);
                    _overlayCanvas.Children.Add(lbl);
                }
            }

            // Ensure _selectedIndices stays in sync with _selectedElementIdx
            _selectedIndices.RemoveWhere(i => i < 0 || i >= CurrentPage.Elements.Count);
            if (_selectedIndices.Count == 0 && _selectedElementIdx >= 0 && _selectedElementIdx < CurrentPage.Elements.Count)
                _selectedIndices.Add(_selectedElementIdx);

            if (_selectedIndices.Count == 0) return;

            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (int idx in _selectedIndices)
            {
                var el = CurrentPage.Elements[idx];
                double rx = el.X * Scale;
                double ry = el.Y * Scale;
                double rw = Math.Max(8, el.W * Scale);
                double rh = Math.Max(8, el.H * Scale);

                if (rx < minX) minX = rx;
                if (ry < minY) minY = ry;
                if (rx + rw > maxX) maxX = rx + rw;
                if (ry + rh > maxY) maxY = ry + rh;

                var selRect = new System.Windows.Shapes.Rectangle
                {
                    Width = rw, Height = rh,
                    Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)),
                    StrokeThickness = _selectedIndices.Count > 1 ? 1.2 : 1.8,
                    StrokeDashArray = new DoubleCollection { 4, 2 },
                    IsHitTestVisible = false
                };
                if (Math.Abs(el.RotationDeg) > 0.05)
                    selRect.RenderTransform = new RotateTransform(el.RotationDeg, rw * 0.5, rh * 0.5);
                Canvas.SetLeft(selRect, rx);
                Canvas.SetTop(selRect, ry);
                _overlayCanvas.Children.Add(selRect);
            }

            if (_selectedIndices.Count > 1)
            {
                // Group bounding box (gold) showing all elements move together
                var grpRect = new System.Windows.Shapes.Rectangle
                {
                    Width = Math.Max(8, maxX - minX + 6),
                    Height = Math.Max(8, maxY - minY + 6),
                    Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(250, 204, 21)),
                    StrokeThickness = 2.0,
                    StrokeDashArray = new DoubleCollection { 6, 3 },
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(grpRect, minX - 3);
                Canvas.SetTop(grpRect, minY - 3);
                _overlayCanvas.Children.Add(grpRect);
            }
            else if (SelectedElement is CgElement single)
            {
                double rx = single.X * Scale;
                double ry = single.Y * Scale;
                double rw = Math.Max(8, single.W * Scale);
                double rh = Math.Max(8, single.H * Scale);
                var handle = new System.Windows.Shapes.Rectangle
                {
                    Width = 10, Height = 10,
                    Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)),
                    Stroke = System.Windows.Media.Brushes.White,
                    StrokeThickness = 1,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(handle, rx + rw - 5);
                Canvas.SetTop(handle, ry + rh - 5);
                _overlayCanvas.Children.Add(handle);
            }

            if (_snapGuideX.HasValue)
            {
                var lineX = new System.Windows.Shapes.Line
                {
                    X1 = _snapGuideX.Value * Scale, Y1 = 0,
                    X2 = _snapGuideX.Value * Scale, Y2 = CanvasH,
                    Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(244, 114, 182)),
                    StrokeThickness = 1.2,
                    StrokeDashArray = new DoubleCollection { 4, 2 },
                    IsHitTestVisible = false
                };
                _overlayCanvas.Children.Add(lineX);
            }
            if (_snapGuideY.HasValue)
            {
                var lineY = new System.Windows.Shapes.Line
                {
                    X1 = 0, Y1 = _snapGuideY.Value * Scale,
                    X2 = CanvasW, Y2 = _snapGuideY.Value * Scale,
                    Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(244, 114, 182)),
                    StrokeThickness = 1.2,
                    StrokeDashArray = new DoubleCollection { 4, 2 },
                    IsHitTestVisible = false
                };
                _overlayCanvas.Children.Add(lineY);
            }

            if (_isMarqueeSelecting)
            {
                double mx = Math.Min(_marqueeStart.X, _marqueeCurrent.X);
                double my = Math.Min(_marqueeStart.Y, _marqueeCurrent.Y);
                double mw = Math.Abs(_marqueeCurrent.X - _marqueeStart.X);
                double mh = Math.Abs(_marqueeCurrent.Y - _marqueeStart.Y);
                if (mw > 1 || mh > 1)
                {
                    var marquee = new System.Windows.Shapes.Rectangle
                    {
                        Width = Math.Max(2, mw),
                        Height = Math.Max(2, mh),
                        Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(45, 56, 189, 248)),
                        Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)),
                        StrokeThickness = 1.5,
                        StrokeDashArray = new DoubleCollection { 4, 2 },
                        IsHitTestVisible = false
                    };
                    Canvas.SetLeft(marquee, mx);
                    Canvas.SetTop(marquee, my);
                    _overlayCanvas.Children.Add(marquee);
                }
            }
        }

        private void DrawSafeRect(double marginFrac, System.Windows.Media.Color color)
        {
            var r = new System.Windows.Shapes.Rectangle
            {
                Width = CanvasW * (1.0 - 2 * marginFrac),
                Height = CanvasH * (1.0 - 2 * marginFrac),
                Stroke = new SolidColorBrush(color),
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 5, 5 },
                IsHitTestVisible = false
            };
            Canvas.SetLeft(r, CanvasW * marginFrac);
            Canvas.SetTop(r, CanvasH * marginFrac);
            _overlayCanvas.Children.Add(r);
        }

        private void Canvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            var pt = e.GetPosition(_overlayCanvas);
            bool toggleMod = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;

            // Check resize handle when a single element is selected
            if (_selectedIndices.Count <= 1 && SelectedElement is CgElement sel)
            {
                double hx = (sel.X + sel.W) * Scale;
                double hy = (sel.Y + sel.H) * Scale;
                if (Math.Abs(pt.X - hx) <= 10 && Math.Abs(pt.Y - hy) <= 10)
                {
                    _isResizing = true;
                    _dragStart = pt;
                    _origW = sel.W; _origH = sel.H;
                    _overlayCanvas.CaptureMouse();
                    return;
                }
            }

            // Hit-test topmost visible element
            double px1080 = pt.X / Scale;
            double py1080 = pt.Y / Scale;
            int hit = -1;
            for (int i = CurrentPage.Elements.Count - 1; i >= 0; i--)
            {
                var el = CurrentPage.Elements[i];
                if (!el.Visible) continue;
                if (px1080 >= el.X && px1080 <= el.X + el.W && py1080 >= el.Y && py1080 <= el.Y + el.H)
                {
                    hit = i;
                    break;
                }
            }

            // If multiple elements are already selected and user clicks anywhere inside their group box (without Ctrl/Shift), drag all of them!
            bool clickedInsideGroup = false;
            if (!toggleMod && _selectedIndices.Count > 1)
            {
                double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                foreach (int idx in _selectedIndices)
                {
                    if (idx < 0 || idx >= CurrentPage.Elements.Count) continue;
                    var el = CurrentPage.Elements[idx];
                    if (el.X < minX) minX = el.X;
                    if (el.Y < minY) minY = el.Y;
                    if (el.X + el.W > maxX) maxX = el.X + el.W;
                    if (el.Y + el.H > maxY) maxY = el.Y + el.H;
                }
                if ((hit >= 0 && _selectedIndices.Contains(hit)) ||
                    (px1080 >= minX && px1080 <= maxX && py1080 >= minY && py1080 <= maxY))
                {
                    clickedInsideGroup = true;
                }
            }

            if (toggleMod && hit >= 0)
            {
                string hitGid = CurrentPage.Elements[hit].GroupId;
                bool removing = _selectedIndices.Contains(hit);
                if (!string.IsNullOrWhiteSpace(hitGid))
                {
                    for (int gi = 0; gi < CurrentPage.Elements.Count; gi++)
                    {
                        if (string.Equals(CurrentPage.Elements[gi].GroupId, hitGid, StringComparison.Ordinal))
                        {
                            if (removing) _selectedIndices.Remove(gi);
                            else _selectedIndices.Add(gi);
                        }
                    }
                }
                else
                {
                    if (removing) _selectedIndices.Remove(hit);
                    else _selectedIndices.Add(hit);
                }
                _selectedElementIdx = _selectedIndices.Count > 0 ? _selectedIndices.OrderByDescending(i => i).First() : -1;
                RefreshAll(false);
                return;
            }

            // Clicking empty canvas starts a rubber-band marquee drag to multi-select items
            if (hit < 0 && !clickedInsideGroup)
            {
                _isMarqueeSelecting = true;
                _marqueeStart = pt;
                _marqueeCurrent = pt;
                _marqueeBaseSelection.Clear();
                if (toggleMod)
                {
                    foreach (int idx in _selectedIndices) _marqueeBaseSelection.Add(idx);
                }
                else
                {
                    _selectedIndices.Clear();
                    _selectedElementIdx = -1;
                }
                _overlayCanvas.CaptureMouse();
                RedrawSelectionOverlay();
                return;
            }

            if (!clickedInsideGroup)
            {
                _selectedIndices.Clear();
                _selectedElementIdx = hit;
                if (hit >= 0)
                {
                    _selectedIndices.Add(hit);
                    string gid = CurrentPage.Elements[hit].GroupId;
                    if (!string.IsNullOrWhiteSpace(gid))
                    {
                        for (int gi = 0; gi < CurrentPage.Elements.Count; gi++)
                        {
                            if (string.Equals(CurrentPage.Elements[gi].GroupId, gid, StringComparison.Ordinal))
                                _selectedIndices.Add(gi);
                        }
                    }
                }
            }

            if (_selectedIndices.Count > 0)
            {
                _isDragging = true;
                _dragStart = pt;
                _dragOrigins.Clear();
                foreach (int idx in _selectedIndices)
                {
                    if (idx >= 0 && idx < CurrentPage.Elements.Count)
                    {
                        var el = CurrentPage.Elements[idx];
                        _dragOrigins.Add((idx, el.X, el.Y));
                    }
                }
                _overlayCanvas.CaptureMouse();
            }
            RefreshAll(false);
        }

        private void Canvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_isDragging && !_isResizing && !_isMarqueeSelecting) return;

            var pt = e.GetPosition(_overlayCanvas);

            if (_snapGuideX.HasValue)
            {
                var lineX = new System.Windows.Shapes.Line
                {
                    X1 = _snapGuideX.Value * Scale, Y1 = 0,
                    X2 = _snapGuideX.Value * Scale, Y2 = CanvasH,
                    Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(244, 114, 182)),
                    StrokeThickness = 1.2,
                    StrokeDashArray = new DoubleCollection { 4, 2 },
                    IsHitTestVisible = false
                };
                _overlayCanvas.Children.Add(lineX);
            }
            if (_snapGuideY.HasValue)
            {
                var lineY = new System.Windows.Shapes.Line
                {
                    X1 = 0, Y1 = _snapGuideY.Value * Scale,
                    X2 = CanvasW, Y2 = _snapGuideY.Value * Scale,
                    Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(244, 114, 182)),
                    StrokeThickness = 1.2,
                    StrokeDashArray = new DoubleCollection { 4, 2 },
                    IsHitTestVisible = false
                };
                _overlayCanvas.Children.Add(lineY);
            }

            if (_isMarqueeSelecting)
            {
                _marqueeCurrent = pt;
                double rx1 = Math.Min(_marqueeStart.X, _marqueeCurrent.X) / Scale;
                double ry1 = Math.Min(_marqueeStart.Y, _marqueeCurrent.Y) / Scale;
                double rx2 = Math.Max(_marqueeStart.X, _marqueeCurrent.X) / Scale;
                double ry2 = Math.Max(_marqueeStart.Y, _marqueeCurrent.Y) / Scale;

                _selectedIndices.Clear();
                foreach (int idx in _marqueeBaseSelection) _selectedIndices.Add(idx);
                for (int i = 0; i < CurrentPage.Elements.Count; i++)
                {
                    var el = CurrentPage.Elements[i];
                    if (!el.Visible) continue;
                    bool overlaps = el.X < rx2 && (el.X + el.W) > rx1 && el.Y < ry2 && (el.Y + el.H) > ry1;
                    if (overlaps) _selectedIndices.Add(i);
                }
                _selectedElementIdx = _selectedIndices.Count > 0 ? _selectedIndices.OrderByDescending(i => i).First() : -1;
                RedrawSelectionOverlay();
                return;
            }

            double dx = (pt.X - _dragStart.X) / Scale;
            double dy = (pt.Y - _dragStart.Y) / Scale;

            if (_isDragging)
            {
                _snapGuideX = null;
                _snapGuideY = null;
                bool bypassSnap = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;

                double snapDx = dx;
                double snapDy = dy;

                if (!bypassSnap && _dragOrigins.Count > 0)
                {
                    // Compute dragged group bounding box at raw (dx, dy)
                    double gMinX = double.MaxValue, gMinY = double.MaxValue, gMaxX = double.MinValue, gMaxY = double.MinValue;
                    var draggedSet = new HashSet<int>();
                    foreach (var (idx, ox, oy) in _dragOrigins)
                    {
                        if (idx < 0 || idx >= CurrentPage.Elements.Count) continue;
                        draggedSet.Add(idx);
                        var el = CurrentPage.Elements[idx];
                        double nx = ox + dx, ny = oy + dy;
                        if (nx < gMinX) gMinX = nx;
                        if (ny < gMinY) gMinY = ny;
                        if (nx + el.W > gMaxX) gMaxX = nx + el.W;
                        if (ny + el.H > gMaxY) gMaxY = ny + el.H;
                    }
                    double gMidX = (gMinX + gMaxX) * 0.5;
                    double gMidY = (gMinY + gMaxY) * 0.5;

                    // Collect snap targets (canvas center, safe guides, and unselected elements' edges & centers)
                    var xTargets = new List<double> { 960.0, 96.0, 1824.0, 192.0, 1728.0 };
                    var yTargets = new List<double> { 540.0, 54.0, 1026.0, 108.0, 972.0 };
                    for (int i = 0; i < CurrentPage.Elements.Count; i++)
                    {
                        if (draggedSet.Contains(i)) continue;
                        var other = CurrentPage.Elements[i];
                        if (!other.Visible) continue;
                        xTargets.Add(other.X);
                        xTargets.Add(other.X + other.W * 0.5);
                        xTargets.Add(other.X + other.W);
                        yTargets.Add(other.Y);
                        yTargets.Add(other.Y + other.H * 0.5);
                        yTargets.Add(other.Y + other.H);
                    }

                    const double snapThreshold = 10.0;
                    double bestXDist = snapThreshold + 1;
                    foreach (double tx in xTargets)
                    {
                        foreach (double edge in new[] { gMinX, gMidX, gMaxX })
                        {
                            double dist = Math.Abs(tx - edge);
                            if (dist < bestXDist)
                            {
                                bestXDist = dist;
                                snapDx = dx + (tx - edge);
                                _snapGuideX = tx;
                            }
                        }
                    }

                    double bestYDist = snapThreshold + 1;
                    foreach (double ty in yTargets)
                    {
                        foreach (double edge in new[] { gMinY, gMidY, gMaxY })
                        {
                            double dist = Math.Abs(ty - edge);
                            if (dist < bestYDist)
                            {
                                bestYDist = dist;
                                snapDy = dy + (ty - edge);
                                _snapGuideY = ty;
                            }
                        }
                    }
                }

                int maxDesignW = EffectiveDesignWidth;
                int maxDesignH = EffectiveDesignHeight;
                foreach (var (idx, ox, oy) in _dragOrigins)
                {
                    if (idx < 0 || idx >= CurrentPage.Elements.Count) continue;
                    var el = CurrentPage.Elements[idx];
                    el.X = Math.Round(Math.Clamp(ox + snapDx, -el.W + 20, maxDesignW - 20));
                    el.Y = Math.Round(Math.Clamp(oy + snapDy, -el.H + 20, maxDesignH - 20));
                }
            }
            else if (_isResizing && SelectedElement is CgElement el)
            {
                el.W = Math.Round(Math.Clamp(_origW + dx, 20, EffectiveDesignWidth));
                el.H = Math.Round(Math.Clamp(_origH + dy, 16, EffectiveDesignHeight));
            }

            RenderCanvasPreview();
            RedrawSelectionOverlay();
        }

        private void Canvas_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_snapGuideX.HasValue)
            {
                var lineX = new System.Windows.Shapes.Line
                {
                    X1 = _snapGuideX.Value * Scale, Y1 = 0,
                    X2 = _snapGuideX.Value * Scale, Y2 = CanvasH,
                    Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(244, 114, 182)),
                    StrokeThickness = 1.2,
                    StrokeDashArray = new DoubleCollection { 4, 2 },
                    IsHitTestVisible = false
                };
                _overlayCanvas.Children.Add(lineX);
            }
            if (_snapGuideY.HasValue)
            {
                var lineY = new System.Windows.Shapes.Line
                {
                    X1 = 0, Y1 = _snapGuideY.Value * Scale,
                    X2 = CanvasW, Y2 = _snapGuideY.Value * Scale,
                    Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(244, 114, 182)),
                    StrokeThickness = 1.2,
                    StrokeDashArray = new DoubleCollection { 4, 2 },
                    IsHitTestVisible = false
                };
                _overlayCanvas.Children.Add(lineY);
            }

            if (_isMarqueeSelecting)
            {
                _isMarqueeSelecting = false;
                _marqueeBaseSelection.Clear();
                _overlayCanvas.ReleaseMouseCapture();
                RefreshAll(false);
                return;
            }
            if (!_isDragging && !_isResizing) return;
            _isDragging = false;
            _isResizing = false;
            _snapGuideX = null;
            _snapGuideY = null;
            _dragOrigins.Clear();
            _overlayCanvas.ReleaseMouseCapture();
            RefreshAll(true);
        }

        private static ListBoxItem? FindLayerListBoxItem(DependencyObject? dep)
        {
            while (dep != null && dep is not ListBoxItem)
                dep = VisualTreeHelper.GetParent(dep);
            return dep as ListBoxItem;
        }

        private void ClearLayerDragHighlight()
        {
            if (_layerDragHoveredItem != null)
            {
                _layerDragHoveredItem.BorderBrush = System.Windows.Media.Brushes.Transparent;
                _layerDragHoveredItem.BorderThickness = new Thickness(0);
                _layerDragHoveredItem = null;
            }
        }

        private void Layers_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var item = FindLayerListBoxItem(e.OriginalSource as DependencyObject);
            if (item != null && item.Tag is int elemIdx && elemIdx >= 0 && elemIdx < CurrentPage.Elements.Count)
            {
                _layerDragStart = e.GetPosition(this);
                _layerDragSourceIdx = elemIdx;
            }
            else
            {
                _layerDragSourceIdx = -1;
            }
        }

        private void Layers_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _layerDragSourceIdx < 0) return;
            var pos = e.GetPosition(this);
            if (Math.Abs(pos.Y - _layerDragStart.Y) > 6 || Math.Abs(pos.X - _layerDragStart.X) > 6)
            {
                int srcIdx = _layerDragSourceIdx;
                _layerDragSourceIdx = -1;
                DragDrop.DoDragDrop(_lstLayers, new DataObject("LocalCgElementIndex", srcIdx), DragDropEffects.Move);
                ClearLayerDragHighlight();
            }
        }

        private void Layers_DragOver(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent("LocalCgElementIndex"))
            {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }
            e.Effects = DragDropEffects.Move;
            var item = FindLayerListBoxItem(e.OriginalSource as DependencyObject);
            if (!ReferenceEquals(item, _layerDragHoveredItem))
            {
                ClearLayerDragHighlight();
                if (item != null)
                {
                    item.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(250, 204, 21));
                    item.BorderThickness = new Thickness(0, 2, 0, 2);
                    _layerDragHoveredItem = item;
                }
            }
            e.Handled = true;
        }

        private void Layers_DragLeave(object sender, DragEventArgs e)
        {
            ClearLayerDragHighlight();
        }

        private void Layers_Drop(object sender, DragEventArgs e)
        {
            ClearLayerDragHighlight();
            if (!e.Data.GetDataPresent("LocalCgElementIndex")) return;
            int srcIdx = (int)e.Data.GetData("LocalCgElementIndex");
            if (srcIdx < 0 || srcIdx >= CurrentPage.Elements.Count) return;

            var targetItem = FindLayerListBoxItem(e.OriginalSource as DependencyObject);
            int dstIdx = (targetItem != null && targetItem.Tag is int ti) ? ti : 0;
            dstIdx = Math.Clamp(dstIdx, 0, CurrentPage.Elements.Count - 1);
            if (srcIdx == dstIdx) return;

            var moved = CurrentPage.Elements[srcIdx];
            CurrentPage.Elements.RemoveAt(srcIdx);
            CurrentPage.Elements.Insert(dstIdx, moved);
            _selectedElementIdx = dstIdx;
            _selectedIndices.Clear();
            _selectedIndices.Add(dstIdx);
            RefreshAll(true);
            e.Handled = true;
        }

        private void Layers_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            DependencyObject? dep = e.OriginalSource as DependencyObject;
            while (dep != null && dep is not ListBoxItem)
                dep = VisualTreeHelper.GetParent(dep);

            if (dep is ListBoxItem item && item.Tag is int elemIdx && elemIdx >= 0 && elemIdx < CurrentPage.Elements.Count)
            {
                if (!_selectedIndices.Contains(elemIdx))
                {
                    _selectedIndices.Clear();
                    _selectedIndices.Add(elemIdx);
                    _selectedElementIdx = elemIdx;
                    RefreshAll(false);
                }
                e.Handled = true;
                ShowItemContextMenu(hasItem: _selectedIndices.Count > 0);
                return;
            }
            e.Handled = true;
            ShowItemContextMenu(hasItem: false);
        }

        private void Canvas_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            var pt = e.GetPosition(_overlayCanvas);
            double px1080 = pt.X / Scale;
            double py1080 = pt.Y / Scale;

            int hit = -1;
            for (int i = CurrentPage.Elements.Count - 1; i >= 0; i--)
            {
                var el = CurrentPage.Elements[i];
                if (!el.Visible) continue;
                if (px1080 >= el.X && px1080 <= el.X + el.W && py1080 >= el.Y && py1080 <= el.Y + el.H)
                {
                    hit = i;
                    break;
                }
            }

            bool insideGroup = false;
            if (_selectedIndices.Count > 1)
            {
                double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                foreach (int idx in _selectedIndices)
                {
                    if (idx < 0 || idx >= CurrentPage.Elements.Count) continue;
                    var el = CurrentPage.Elements[idx];
                    if (el.X < minX) minX = el.X;
                    if (el.Y < minY) minY = el.Y;
                    if (el.X + el.W > maxX) maxX = el.X + el.W;
                    if (el.Y + el.H > maxY) maxY = el.Y + el.H;
                }
                if ((hit >= 0 && _selectedIndices.Contains(hit)) ||
                    (px1080 >= minX && px1080 <= maxX && py1080 >= minY && py1080 <= maxY))
                {
                    insideGroup = true;
                }
            }

            if (!insideGroup)
            {
                _selectedIndices.Clear();
                _selectedElementIdx = hit;
                if (hit >= 0) _selectedIndices.Add(hit);
                RefreshAll(false);
            }

            e.Handled = true;
            ShowItemContextMenu(hasItem: _selectedIndices.Count > 0 || _selectedElementIdx >= 0);
        }

        private void ShowItemContextMenu(bool hasItem)
        {
            var bg = new SolidColorBrush(System.Windows.Media.Color.FromRgb(29, 34, 48));
            var border = new SolidColorBrush(System.Windows.Media.Color.FromRgb(71, 85, 105));
            var fg = System.Windows.Media.Brushes.White;
            var redFg = new SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 113, 113));

            var cm = new ContextMenu
            {
                Background = bg,
                Foreground = fg,
                BorderBrush = border,
                BorderThickness = new Thickness(1)
            };

            MenuItem AddMi(string header, Action click, System.Windows.Media.Brush? customFg = null)
            {
                var mi = new MenuItem
                {
                    Header = header,
                    Background = bg,
                    Foreground = customFg ?? fg,
                    FontSize = 11.5
                };
                mi.Click += (_, __) => click();
                cm.Items.Add(mi);
                return mi;
            }

            void AddSep() => cm.Items.Add(new Separator { Background = border, Margin = new Thickness(4, 2, 4, 2) });

            if (hasItem)
            {
                int selCount = Math.Max(_selectedIndices.Count, _selectedElementIdx >= 0 ? 1 : 0);
                string suffix = selCount > 1 ? $" ({selCount} items)" : "";

                AddMi($"📋  Copy{suffix} (Ctrl+C)", CopySelectedElements);
                if (_elementClipboard.Count > 0)
                    AddMi($"📌  Paste ({_elementClipboard.Count}) (Ctrl+V)", PasteElements);
                AddMi($"⧉  Duplicate{suffix}", DuplicateLayer);
                string visLabel = (SelectedElement != null && !SelectedElement.Visible) ? "👁  Show" : "👁  Hide";
                AddMi(selCount > 1 ? $"👁  Toggle Visibility{suffix}" : visLabel, ToggleLayerVisibility);

                if (selCount == 1)
                {
                    AddSep();
                    AddMi("⤒  Bring to Front", BringLayerToFront);
                    AddMi("▲  Bring Forward", () => MoveLayer(1));
                    AddMi("▼  Send Backward", () => MoveLayer(-1));
                    AddMi("⤓  Send to Back", SendLayerToBack);
                }

                AddSep();
                AddMi($"⇔  Center Horizontally{suffix}", CenterSelectionHorizontally);
                AddMi($"⇕  Center Vertically{suffix}", CenterSelectionVertically);

                if (selCount >= 2)
                {
                    AddSep();
                    AddMi("⊞  Group Selected (Ctrl+G)", GroupSelectedElements);
                }
                if (_selectedIndices.Any(i => i >= 0 && i < CurrentPage.Elements.Count && !string.IsNullOrWhiteSpace(CurrentPage.Elements[i].GroupId)))
                {
                    AddMi("⊟  Ungroup (Ctrl+Shift+G)", UngroupSelectedElements);
                }

                if (selCount >= 2)
                {
                    AddSep();
                    AddMi("⫷  Align Left Edges", () => AlignSelection("Left"));
                    AddMi("⫿  Align Horizontal Centers", () => AlignSelection("CenterH"));
                    AddMi("⫸  Align Right Edges", () => AlignSelection("Right"));
                    AddMi("⤒  Align Top Edges", () => AlignSelection("Top"));
                    AddMi("═  Align Vertical Middles", () => AlignSelection("MiddleV"));
                    AddMi("⤓  Align Bottom Edges", () => AlignSelection("Bottom"));
                    if (selCount >= 3)
                    {
                        AddMi("↔  Distribute Horizontally", () => DistributeSelection(horizontal: true));
                        AddMi("↕  Distribute Vertically", () => DistributeSelection(horizontal: false));
                    }
                }

                AddSep();
                AddMi("☑  Select All (Ctrl+A)", SelectAllElements);
                AddMi($"✕  Delete{suffix}", DeleteLayer, redFg);
            }
            else
            {
                if (_elementClipboard.Count > 0)
                {
                    AddMi($"📌  Paste ({_elementClipboard.Count}) (Ctrl+V)", PasteElements);
                    AddSep();
                }
                AddMi("+  Add Text", () => AddElement("Text"));
                AddMi("+  Add Box", () => AddElement("Rect"));
                AddMi("+  Add Ellipse", () => AddElement("Ellipse"));
                AddMi("+  Add Triangle", () => AddElement("Triangle"));
                AddMi("+  Add Star", () => AddElement("Star"));
                AddMi("+  Add Live Badge", () => AddElement("Badge"));
                AddMi("+  Add Progress Bar", () => AddElement("ProgressBar"));
                AddMi("+  Add Image / GIF...", AddImageElement);
                AddMi("+  Add Clock", () => AddElement("Clock"));
                AddMi("+  Add Timer", () => AddElement("Timer"));
                AddSep();
                AddMi("☑  Select All (Ctrl+A)", SelectAllElements);
                AddMi("▶  Test Animation", RunTestAnimation);
            }

            cm.PlacementTarget = this;
            cm.IsOpen = true;
        }

        private void BringLayerToFront()
        {
            int idx = _selectedElementIdx;
            if (idx < 0 || idx >= CurrentPage.Elements.Count - 1) return;
            var item = CurrentPage.Elements[idx];
            CurrentPage.Elements.RemoveAt(idx);
            CurrentPage.Elements.Add(item);
            _selectedElementIdx = CurrentPage.Elements.Count - 1;
            _selectedIndices.Clear();
            _selectedIndices.Add(_selectedElementIdx);
            RefreshAll(true);
        }

        private void SendLayerToBack()
        {
            int idx = _selectedElementIdx;
            if (idx <= 0 || idx >= CurrentPage.Elements.Count) return;
            var item = CurrentPage.Elements[idx];
            CurrentPage.Elements.RemoveAt(idx);
            CurrentPage.Elements.Insert(0, item);
            _selectedElementIdx = 0;
            _selectedIndices.Clear();
            _selectedIndices.Add(0);
            RefreshAll(true);
        }

        private void CenterSelectionHorizontally()
        {
            var indices = GetEffectiveSelectionIndices();
            if (indices.Count == 0) return;
            double minX = indices.Min(i => CurrentPage.Elements[i].X);
            double maxX = indices.Max(i => CurrentPage.Elements[i].X + CurrentPage.Elements[i].W);
            double dx = Math.Round((1920.0 - (maxX - minX)) / 2.0 - minX);
            foreach (int i in indices) CurrentPage.Elements[i].X += dx;
            RefreshAll(true);
        }

        private void CenterSelectionVertically()
        {
            var indices = GetEffectiveSelectionIndices();
            if (indices.Count == 0) return;
            double minY = indices.Min(i => CurrentPage.Elements[i].Y);
            double maxY = indices.Max(i => CurrentPage.Elements[i].Y + CurrentPage.Elements[i].H);
            double dy = Math.Round((1080.0 - (maxY - minY)) / 2.0 - minY);
            foreach (int i in indices) CurrentPage.Elements[i].Y += dy;
            RefreshAll(true);
        }

        private List<int> GetEffectiveSelectionIndices()
        {
            _selectedIndices.RemoveWhere(i => i < 0 || i >= CurrentPage.Elements.Count);
            if (_selectedIndices.Count == 0 && _selectedElementIdx >= 0 && _selectedElementIdx < CurrentPage.Elements.Count)
                _selectedIndices.Add(_selectedElementIdx);
            return _selectedIndices.OrderBy(i => i).ToList();
        }

        private void CopySelectedElements()
        {
            var indices = GetEffectiveSelectionIndices();
            if (indices.Count == 0) return;
            _elementClipboard = indices.Select(i => CurrentPage.Elements[i].Clone()).ToList();
        }

        private void PasteElements()
        {
            if (_elementClipboard.Count == 0) return;
            _selectedIndices.Clear();
            foreach (var src in _elementClipboard)
            {
                var copy = src.Clone();
                copy.X = Math.Clamp(copy.X + 24, 0, 1900);
                copy.Y = Math.Clamp(copy.Y + 24, 0, 1060);
                CurrentPage.Elements.Add(copy);
                _selectedIndices.Add(CurrentPage.Elements.Count - 1);
            }
            _selectedElementIdx = CurrentPage.Elements.Count - 1;
            RefreshAll(true);
        }

        private void AlignSelection(string mode)
        {
            var indices = GetEffectiveSelectionIndices();
            if (indices.Count < 2) return;
            double minX = indices.Min(i => CurrentPage.Elements[i].X);
            double maxX = indices.Max(i => CurrentPage.Elements[i].X + CurrentPage.Elements[i].W);
            double midX = (minX + maxX) * 0.5;
            double minY = indices.Min(i => CurrentPage.Elements[i].Y);
            double maxY = indices.Max(i => CurrentPage.Elements[i].Y + CurrentPage.Elements[i].H);
            double midY = (minY + maxY) * 0.5;

            foreach (int i in indices)
            {
                var el = CurrentPage.Elements[i];
                switch (mode)
                {
                    case "Left": el.X = Math.Round(minX); break;
                    case "CenterH": el.X = Math.Round(midX - el.W * 0.5); break;
                    case "Right": el.X = Math.Round(maxX - el.W); break;
                    case "Top": el.Y = Math.Round(minY); break;
                    case "MiddleV": el.Y = Math.Round(midY - el.H * 0.5); break;
                    case "Bottom": el.Y = Math.Round(maxY - el.H); break;
                }
            }
            RefreshAll(true);
        }

        private void DistributeSelection(bool horizontal)
        {
            var indices = GetEffectiveSelectionIndices();
            if (indices.Count < 3) return;
            if (horizontal)
            {
                var sorted = indices.OrderBy(i => CurrentPage.Elements[i].X).ToList();
                double first = CurrentPage.Elements[sorted[0]].X;
                double last = CurrentPage.Elements[sorted[^1]].X;
                double step = (last - first) / (sorted.Count - 1);
                for (int k = 1; k < sorted.Count - 1; k++)
                    CurrentPage.Elements[sorted[k]].X = Math.Round(first + step * k);
            }
            else
            {
                var sorted = indices.OrderBy(i => CurrentPage.Elements[i].Y).ToList();
                double first = CurrentPage.Elements[sorted[0]].Y;
                double last = CurrentPage.Elements[sorted[^1]].Y;
                double step = (last - first) / (sorted.Count - 1);
                for (int k = 1; k < sorted.Count - 1; k++)
                    CurrentPage.Elements[sorted[k]].Y = Math.Round(first + step * k);
            }
            RefreshAll(true);
        }

        private void OpenDataBindingDialog()
        {
            var dlg = new Window
            {
                Title = $"📊 Data Binding (CSV / Google Sheet / JSON URL) — {CurrentPage.Name}",
                Width = 580,
                Height = 400,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.CanResize,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 29, 44)),
                Foreground = System.Windows.Media.Brushes.White
            };

            var sp = new StackPanel { Margin = new Thickness(14) };
            sp.Children.Add(new TextBlock
            {
                Text = "CSV / JSON File Path, Google Sheet URL, or Live JSON API URL:",
                FontSize = 11.5, Foreground = System.Windows.Media.Brushes.LightGray, Margin = new Thickness(0, 0, 0, 5)
            });

            var pathRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var btnBrowse = new Button
            {
                Content = "Browse File...", Width = 96, Height = 26, Margin = new Thickness(6, 0, 0, 0),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
                Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand
            };
            DockPanel.SetDock(btnBrowse, Dock.Right);
            var tbSource = new TextBox
            {
                Text = CurrentPage.DataSourcePathOrUrl ?? "", Height = 26, FontSize = 11.5, Padding = new Thickness(6, 3, 6, 3),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(12, 16, 25)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248))
            };
            btnBrowse.Click += (_, __) =>
            {
                var ofd = new Microsoft.Win32.OpenFileDialog { Filter = "CSV & JSON Files (*.csv;*.json)|*.csv;*.json|CSV Files (*.csv)|*.csv|JSON Files (*.json)|*.json|All Files (*.*)|*.*" };
                if (ofd.ShowDialog(dlg) == true) tbSource.Text = ofd.FileName;
            };
            pathRow.Children.Add(btnBrowse);
            pathRow.Children.Add(tbSource);
            sp.Children.Add(pathRow);

            var txtStatus = new TextBox
            {
                Text = "Use {{Field}} or JSON paths like {{current.temperature_2m}}, {{rates.INR}}, {{candidates[0].votes}}, or {{path|default}}.",
                FontSize = 10.5, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252)),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(15, 23, 42)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
                IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Height = 120, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 0, 8)
            };
            sp.Children.Add(txtStatus);

            var rowNav = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            var lblRow = new TextBlock { Text = "Row: 0 / 0", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0), FontSize = 11.5, FontWeight = FontWeights.Bold };
            Button NavBtn(string txt, Action act)
            {
                var b = new Button
                {
                    Content = txt, Height = 26, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 0),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235)),
                    Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand
                };
                b.Click += (_, __) => act();
                return b;
            }

            async void ReloadTable(bool force)
            {
                CurrentPage.DataSourcePathOrUrl = tbSource.Text.Trim();
                if (string.IsNullOrWhiteSpace(CurrentPage.DataSourcePathOrUrl))
                {
                    lblRow.Text = "Row: 0 / 0";
                    txtStatus.Text = "Data source cleared. Link a CSV file, Google Sheet, or JSON API URL to bind {{Field}} placeholders.";
                    RefreshAll(true);
                    return;
                }

                txtStatus.Text = "Loading data source...";
                var tbl = await LocalCgDataBinder.EnsureLoadedAsync(CurrentPage.DataSourcePathOrUrl, forceReload: force);
                var st = LocalCgDataBinder.GetStatus(CurrentPage.DataSourcePathOrUrl, out string err);

                if (tbl == null || tbl.Rows.Count == 0)
                {
                    lblRow.Text = "Row: 0 / 0";
                    txtStatus.Text = st == CgDataStatus.Offline
                        ? $"Data offline ({err}). Check file path, JSON URL, or Google Sheet sharing; auto-retry in 30s."
                        : "Could not load CSV / Sheet / JSON URL (check path, JSON format, or sharing permissions).";
                }
                else
                {
                    CurrentPage.DataRowIndex = Math.Clamp(CurrentPage.DataRowIndex, 0, tbl.Rows.Count - 1);
                    lblRow.Text = $"Row: {CurrentPage.DataRowIndex + 1} / {tbl.Rows.Count}";
                    string cols = string.Join("  ", tbl.Headers.Select(h => $"{{{{{h}}}}}"));
                    var pageMissing = CurrentPage.Elements
                        .Where(e => string.Equals(e.Kind, "Text", StringComparison.OrdinalIgnoreCase))
                        .SelectMany(e => LocalCgDataBinder.FindMissingColumns(CurrentPage, e.Text))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    string warnLine = pageMissing.Count > 0
                        ? $"\n⚠ Missing field(s) on this page: {string.Join(", ", pageMissing.Select(c => "{{" + c + "}}"))}"
                        : "";
                    txtStatus.Text = st == CgDataStatus.Offline
                        ? $"⚠ Data offline — keeping {tbl.Rows.Count} cached row(s) ({err}).\nPlaceholders: {cols}{warnLine}"
                        : $"Loaded {tbl.Rows.Count} row(s), {tbl.Headers.Count} field(s). Copy any placeholder below (or use {{{{path|default}}}}):\n{cols}{warnLine}";
                }
                RefreshAll(true);
            }

            rowNav.Children.Add(NavBtn("⟳ Load / Refresh", () => ReloadTable(true)));
            rowNav.Children.Add(NavBtn("◀ Prev Row", () =>
            {
                var tbl = LocalCgDataBinder.GetCached(CurrentPage.DataSourcePathOrUrl);
                if (tbl == null || tbl.Rows.Count == 0) return;
                CurrentPage.DataRowIndex = (CurrentPage.DataRowIndex - 1 + tbl.Rows.Count) % tbl.Rows.Count;
                lblRow.Text = $"Row: {CurrentPage.DataRowIndex + 1} / {tbl.Rows.Count}";
                RefreshAll(true);
            }));
            rowNav.Children.Add(lblRow);
            rowNav.Children.Add(NavBtn("Next Row ▶", () =>
            {
                var tbl = LocalCgDataBinder.GetCached(CurrentPage.DataSourcePathOrUrl);
                if (tbl == null || tbl.Rows.Count == 0) return;
                CurrentPage.DataRowIndex = (CurrentPage.DataRowIndex + 1) % tbl.Rows.Count;
                lblRow.Text = $"Row: {CurrentPage.DataRowIndex + 1} / {tbl.Rows.Count}";
                RefreshAll(true);
            }));
            sp.Children.Add(rowNav);

            var refreshRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            refreshRow.Children.Add(new TextBlock
            {
                Text = "Auto-Refresh Interval:", VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11, Foreground = System.Windows.Media.Brushes.LightGray, Margin = new Thickness(0, 0, 8, 0)
            });
            var cmbRefresh = new ComboBox { Width = 140, Height = 24, FontSize = 11 };
            int[] intervals = { 0, 5, 10, 30, 60 };
            int selRefreshIdx = 0;
            for (int i = 0; i < intervals.Length; i++)
            {
                int iv = intervals[i];
                cmbRefresh.Items.Add(new ComboBoxItem { Content = iv == 0 ? "Off (Manual)" : $"Every {iv}s", Tag = iv });
                if (CurrentPage.DataRefreshIntervalSec == iv) selRefreshIdx = i;
            }
            cmbRefresh.SelectedIndex = selRefreshIdx;
            cmbRefresh.SelectionChanged += (_, __) =>
            {
                if (cmbRefresh.SelectedItem is ComboBoxItem cbi && cbi.Tag is int sec)
                    CurrentPage.DataRefreshIntervalSec = sec;
            };
            refreshRow.Children.Add(cmbRefresh);
            sp.Children.Add(refreshRow);

            var bottomRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var btnClear = new Button
            {
                Content = "Unlink Sheet", Width = 94, Height = 28, Margin = new Thickness(0, 0, 8, 0),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(127, 29, 29)),
                Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand
            };
            btnClear.Click += (_, __) => { tbSource.Text = ""; CurrentPage.DataRowIndex = 0; ReloadTable(false); };
            var btnClose = new Button
            {
                Content = "Done", Width = 80, Height = 28,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 101, 52)),
                Foreground = System.Windows.Media.Brushes.White, FontWeight = FontWeights.SemiBold, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                IsDefault = true
            };
            btnClose.Click += (_, __) => dlg.Close();
            bottomRow.Children.Add(btnClear);
            bottomRow.Children.Add(btnClose);
            sp.Children.Add(bottomRow);
            dlg.Content = sp;

            if (!string.IsNullOrWhiteSpace(CurrentPage.DataSourcePathOrUrl))
                ReloadTable(false);

            dlg.ShowDialog();
        }

        private void OnDesignerKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.FocusedElement is TextBox) return;

            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (ctrl && e.Key == Key.Z) { PerformUndo(); e.Handled = true; return; }
            if (ctrl && e.Key == Key.Y) { PerformRedo(); e.Handled = true; return; }
            if (ctrl && e.Key == Key.C) { CopySelectedElements(); e.Handled = true; return; }
            if (ctrl && e.Key == Key.V) { PasteElements(); e.Handled = true; return; }
            if (ctrl && e.Key == Key.A)
            {
                SelectAllElements();
                e.Handled = true;
                return;
            }
            if (ctrl && e.Key == Key.S)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) SaveShowFileAs();
                else SaveShowFile();
                e.Handled = true;
                return;
            }
            if (ctrl && e.Key == Key.G)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) UngroupSelectedElements();
                else GroupSelectedElements();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.F2)
            {
                RenameCurrentPage();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape)
            {
                _selectedIndices.Clear();
                _selectedElementIdx = -1;
                RedrawSelectionOverlay();
                BuildInspector();
                e.Handled = true;
                return;
            }

            _selectedIndices.RemoveWhere(i => i < 0 || i >= CurrentPage.Elements.Count);
            if (_selectedIndices.Count == 0 && _selectedElementIdx >= 0 && _selectedElementIdx < CurrentPage.Elements.Count)
                _selectedIndices.Add(_selectedElementIdx);
            if (_selectedIndices.Count == 0) return;

            double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 10 : 1;
            switch (e.Key)
            {
                case Key.Left:
                    foreach (int i in _selectedIndices) CurrentPage.Elements[i].X -= step;
                    RefreshAll(true); e.Handled = true; break;
                case Key.Right:
                    foreach (int i in _selectedIndices) CurrentPage.Elements[i].X += step;
                    RefreshAll(true); e.Handled = true; break;
                case Key.Up:
                    foreach (int i in _selectedIndices) CurrentPage.Elements[i].Y -= step;
                    RefreshAll(true); e.Handled = true; break;
                case Key.Down:
                    foreach (int i in _selectedIndices) CurrentPage.Elements[i].Y += step;
                    RefreshAll(true); e.Handled = true; break;
                case Key.Delete:
                    DeleteLayer(); e.Handled = true; break;
            }
        }

        private Border CreateNumericBox(double initialVal, double min, double max, double step, Action<double> onChange, out TextBox textBox, double width = 0, double height = 24, string? tooltip = null, UIElement? scrubLabel = null, Action? onScrubCommit = null)
        {
            string? tip = string.IsNullOrWhiteSpace(tooltip) ? null : tooltip;
            var border = new Border
            {
                Height = height,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(12, 16, 25)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                ToolTip = tip
            };
            if (width > 0) border.Width = width;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });

            bool internalUpdate = false;
            var tb = new TextBox
            {
                Text = ((int)Math.Round(initialVal)).ToString(),
                FontSize = 11,
                Padding = new Thickness(4, 0, 2, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = System.Windows.HorizontalAlignment.Right,
                Background = System.Windows.Media.Brushes.Transparent,
                Foreground = System.Windows.Media.Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.SizeWE
            };
            textBox = tb;

            double lastCommittedVal = Math.Clamp(Math.Round(initialVal), min, max);
            void setValue(double target)
            {
                double next = Math.Clamp(Math.Round(target), min, max);
                if (Math.Abs(next - lastCommittedVal) < 0.0001) return;
                lastCommittedVal = next;
                internalUpdate = true;
                tb.Text = ((int)next).ToString();
                internalUpdate = false;
                onChange(next);
            }

            void applyDelta(double delta)
            {
                double cur = double.TryParse(tb.Text.Trim(), out double parsed) ? parsed : initialVal;
                setValue(cur + delta);
            }

            // Left/Right horizontal drag scrubbing (Photoshop / After Effects style)
            bool scrubArmed = false;
            bool scrubActive = false;
            System.Windows.Point scrubStartPt = default;
            double scrubStartVal = initialVal;
            IInputElement? scrubCaptor = null;

            void StartScrub(UIElement targetEl, MouseButtonEventArgs e, bool immediate)
            {
                scrubArmed = true;
                scrubActive = immediate;
                scrubStartPt = e.GetPosition(this);
                scrubStartVal = double.TryParse(tb.Text.Trim(), out double parsed) ? parsed : initialVal;
                scrubCaptor = targetEl;
                if (immediate)
                {
                    targetEl.CaptureMouse();
                    e.Handled = true;
                }
            }

            void MoveScrub(UIElement targetEl, MouseEventArgs e)
            {
                if (!scrubArmed || e.LeftButton != MouseButtonState.Pressed) return;
                var pt = e.GetPosition(this);
                double dx = pt.X - scrubStartPt.X;
                if (!scrubActive)
                {
                    if (Math.Abs(dx) < 4.0) return;
                    scrubActive = true;
                    targetEl.CaptureMouse();
                }
                double mult = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 5.0 : 1.0;
                double deltaSteps = Math.Truncate(dx / 3.0);
                setValue(scrubStartVal + deltaSteps * step * mult);
                e.Handled = true;
            }

            void EndScrub(UIElement targetEl, MouseButtonEventArgs e)
            {
                if (!scrubArmed) return;
                bool wasScrubbing = scrubActive;
                scrubArmed = false;
                scrubActive = false;
                if (scrubCaptor != null && Mouse.Captured == scrubCaptor)
                    targetEl.ReleaseMouseCapture();
                scrubCaptor = null;
                if (wasScrubbing)
                {
                    onScrubCommit?.Invoke();
                    e.Handled = true;
                }
            }

            tb.PreviewMouseLeftButtonDown += (_, e) => StartScrub(tb, e, immediate: false);
            tb.PreviewMouseMove += (_, e) => MoveScrub(tb, e);
            tb.PreviewMouseLeftButtonUp += (_, e) => EndScrub(tb, e);

            if (scrubLabel != null)
            {
                if (scrubLabel is FrameworkElement fe)
                {
                    fe.Cursor = Cursors.SizeWE;
                    fe.ToolTip = tip;
                }
                scrubLabel.MouseLeftButtonDown += (_, e) => StartScrub(scrubLabel, e, immediate: true);
                scrubLabel.MouseMove += (_, e) => MoveScrub(scrubLabel, e);
                scrubLabel.MouseLeftButtonUp += (_, e) => EndScrub(scrubLabel, e);
            }

            tb.PreviewTextInput += (_, e) =>
            {
                foreach (char ch in e.Text)
                {
                    if (!char.IsDigit(ch) && !(ch == '-' && min < 0))
                    {
                        e.Handled = true;
                        return;
                    }
                }
            };
            tb.TextChanged += (_, __) =>
            {
                if (internalUpdate) return;
                if (double.TryParse(tb.Text.Trim(), out double parsed))
                {
                    double clamped = Math.Clamp(parsed, min, max);
                    if (Math.Abs(clamped - lastCommittedVal) < 0.0001) return;
                    lastCommittedVal = clamped;
                    onChange(clamped);
                }
            };
            tb.PreviewKeyDown += (_, e) =>
            {
                double mult = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 5.0 : 1.0;
                if (e.Key == Key.Up) { applyDelta(step * mult); e.Handled = true; }
                else if (e.Key == Key.Down) { applyDelta(-step * mult); e.Handled = true; }
            };
            border.PreviewMouseWheel += (_, e) =>
            {
                double mult = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 5.0 : 1.0;
                applyDelta(e.Delta > 0 ? step * mult : -step * mult);
                e.Handled = true;
            };

            var btnGrid = new Grid();
            btnGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            btnGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var btnUp = new Button
            {
                Content = "▲",
                FontSize = 6.5,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59)),
                Foreground = System.Windows.Media.Brushes.LightGray,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
                BorderThickness = new Thickness(1, 0, 0, 0.5),
                Cursor = Cursors.Hand,
                Focusable = false
            };
            btnUp.Click += (_, __) => applyDelta(step * ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 5.0 : 1.0));

            var btnDown = new Button
            {
                Content = "▼",
                FontSize = 6.5,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59)),
                Foreground = System.Windows.Media.Brushes.LightGray,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
                BorderThickness = new Thickness(1, 0.5, 0, 0),
                Cursor = Cursors.Hand,
                Focusable = false
            };
            btnDown.Click += (_, __) => applyDelta(-step * ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 5.0 : 1.0));

            Grid.SetRow(btnUp, 0);
            Grid.SetRow(btnDown, 1);
            btnGrid.Children.Add(btnUp);
            btnGrid.Children.Add(btnDown);

            Grid.SetColumn(tb, 0);
            Grid.SetColumn(btnGrid, 1);
            grid.Children.Add(tb);
            grid.Children.Add(btnGrid);
            border.Child = grid;
            return border;
        }

        private void BuildInspector()
        {
            _inspectorPanel.Children.Clear();

            void AddHeader(string t) => _inspectorPanel.Children.Add(new TextBlock
            {
                Text = t, FontSize = 10.5, FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252)),
                Margin = new Thickness(0, 6, 0, 4)
            });

            // Always show Page Name editor at the top of the Inspector
            AddHeader("PAGE");
            var pageNameRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            pageNameRow.Children.Add(new TextBlock { Text = "Page Name:", Width = 72, VerticalAlignment = VerticalAlignment.Center, FontSize = 10.5, Foreground = System.Windows.Media.Brushes.LightGray });
            var tbPageName = new TextBox
            {
                Text = CurrentPage.Name, Height = 24, FontSize = 11, Padding = new Thickness(4, 2, 4, 2),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(12, 16, 25)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85))
            };
            tbPageName.TextChanged += (_, __) =>
            {
                string updated = tbPageName.Text;
                if (string.IsNullOrWhiteSpace(updated)) return;
                CurrentPage.Name = updated.Trim();
                RefreshPageDropdown();
                LocalCgStore.SavePages(_pages);
                _onPageChanged(CurrentPage, _pageIndex);
            };
            pageNameRow.Children.Add(tbPageName);
            _inspectorPanel.Children.Add(pageNameRow);

            var el = SelectedElement;
            if (el == null)
            {
                _inspectorPanel.Children.Add(new TextBlock
                {
                    Text = "Select an element on the canvas or add one from the left panel.",
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                    FontSize = 11.5
                });
                return;
            }

            TextBox AddTextRow(string lbl, string val, Action<string> onChange)
            {
                var dp = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
                dp.Children.Add(new TextBlock { Text = lbl, Width = 72, VerticalAlignment = VerticalAlignment.Center, FontSize = 10.5, Foreground = System.Windows.Media.Brushes.LightGray });
                var tb = new TextBox
                {
                    Text = val, Height = 24, FontSize = 11, Padding = new Thickness(4, 2, 4, 2),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(12, 16, 25)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85))
                };
                tb.TextChanged += (_, __) => { onChange(tb.Text); QueueFastPreviewRender(); RedrawSelectionOverlay(); ScheduleLiveCommit(); };
                dp.Children.Add(tb);
                _inspectorPanel.Children.Add(dp);
                return tb;
            }

            void AddNumericRow(string lbl, double val, double min, double max, double step, Action<double> onChange, string? tooltip = null)
            {
                var dp = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
                var lblTb = new TextBlock { Text = lbl, Width = 72, VerticalAlignment = VerticalAlignment.Center, FontSize = 10.5, Foreground = System.Windows.Media.Brushes.LightGray };
                dp.Children.Add(lblTb);
                var numBox = CreateNumericBox(val, min, max, step, d =>
                {
                    onChange(d);
                    QueueFastPreviewRender();
                    RedrawSelectionOverlay();
                    ScheduleLiveCommit();
                }, out _, height: 24, tooltip: tooltip, scrubLabel: lblTb, onScrubCommit: FlushLiveCommit);
                dp.Children.Add(numBox);
                _inspectorPanel.Children.Add(dp);
            }

            void AddColorRow(string lbl, string curHex, Action<string> onPick, bool allowClear = false)
            {
                var dp = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
                dp.Children.Add(new TextBlock { Text = lbl, Width = 72, VerticalAlignment = VerticalAlignment.Center, FontSize = 10.5, Foreground = System.Windows.Media.Brushes.LightGray });
                if (allowClear)
                {
                    var clr = new Button { Content = "✕", Width = 22, Height = 22, Margin = new Thickness(3, 0, 0, 0), Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(71, 85, 105)), Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, ToolTip = "Clear color" };
                    clr.Click += (_, __) => { onPick(""); RefreshAll(true); };
                    DockPanel.SetDock(clr, Dock.Right);
                    dp.Children.Add(clr);
                }

                var btnEye = new Button
                {
                    Content = "💧",
                    Width = 24,
                    Height = 22,
                    Margin = new Thickness(3, 0, 0, 0),
                    FontSize = 11,
                    Padding = new Thickness(0),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 58, 138)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    ToolTip = "Pick color from anywhere on screen (Eyedropper)"
                };
                btnEye.Click += (_, __) =>
                {
                    string? picked = PickScreenColor();
                    if (!string.IsNullOrWhiteSpace(picked))
                    {
                        onPick(picked);
                        RefreshAll(true);
                    }
                };
                DockPanel.SetDock(btnEye, Dock.Right);
                dp.Children.Add(btnEye);

                var btnToken = new Button
                {
                    Content = "🎨",
                    Width = 24,
                    Height = 22,
                    Margin = new Thickness(3, 0, 0, 0),
                    FontSize = 11,
                    Padding = new Thickness(0),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(126, 34, 206)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    ToolTip = "Assign Brand Kit color token"
                };
                btnToken.Click += (_, __) =>
                {
                    var cm = new ContextMenu();
                    foreach (var tok in LocalCgBrandKitStore.ColorTokens)
                    {
                        string t = tok;
                        string hex = LocalCgBrandKitStore.ResolveColor(t);
                        var mi = new MenuItem { Header = $"{t} ({hex})" };
                        mi.Click += (_, ___) => { onPick(t); RefreshAll(true); };
                        cm.Items.Add(mi);
                    }
                    cm.PlacementTarget = btnToken;
                    cm.IsOpen = true;
                };
                DockPanel.SetDock(btnToken, Dock.Right);
                dp.Children.Add(btnToken);

                var btn = new Button
                {
                    Content = string.IsNullOrWhiteSpace(curHex) ? "(None)" : curHex,
                    Height = 22, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(1), BorderBrush = System.Windows.Media.Brushes.Gray, Cursor = Cursors.Hand,
                    ToolTip = "Click to open full color spectrum picker"
                };
                string resolvedSwatch = LocalCgBrandKitStore.ResolveColor(curHex);
                try
                {
                    if (string.IsNullOrWhiteSpace(resolvedSwatch))
                    {
                        btn.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59));
                    }
                    else
                    {
                        var mc = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(resolvedSwatch);
                        btn.Background = new SolidColorBrush(mc);
                        double lum = 0.299 * mc.R + 0.587 * mc.G + 0.114 * mc.B;
                        btn.Foreground = lum > 155 ? System.Windows.Media.Brushes.Black : System.Windows.Media.Brushes.White;
                    }
                }
                catch { btn.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59)); }
                btn.Click += (_, __) =>
                {
                    using var cd = new System.Windows.Forms.ColorDialog { FullOpen = true, AnyColor = true };
                    try { if (!string.IsNullOrWhiteSpace(resolvedSwatch)) cd.Color = ColorTranslator.FromHtml(resolvedSwatch); } catch { }
                    if (cd.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    {
                        string hex = $"#{cd.Color.R:X2}{cd.Color.G:X2}{cd.Color.B:X2}";
                        onPick(hex);
                        RefreshAll(true);
                    }
                };
                dp.Children.Add(btn);
                _inspectorPanel.Children.Add(dp);
            }

            AddHeader($"ELEMENT ({el.Kind.ToUpperInvariant()})");
            AddTextRow("Name:", el.Name, v => el.Name = v);

            if (el.Kind == "Text")
            {
                _inspectorPanel.Children.Add(new TextBlock
                {
                    Text = "Text (Enter = new line, --- = next loop):",
                    FontSize = 10.5,
                    Foreground = System.Windows.Media.Brushes.LightGray,
                    Margin = new Thickness(0, 0, 0, 3)
                });
                var tbMulti = new TextBox
                {
                    Text = el.Text,
                    Height = 82,
                    FontSize = 11.5,
                    Padding = new Thickness(5, 4, 5, 4),
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalContentAlignment = VerticalAlignment.Top,
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(12, 16, 25)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                var txtPlaceholderWarn = new TextBlock
                {
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(251, 191, 36)),
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, -2, 0, 6),
                    Visibility = Visibility.Collapsed
                };
                void UpdatePlaceholderWarning(string txt)
                {
                    var missing = LocalCgDataBinder.FindMissingColumns(CurrentPage, txt);
                    if (missing.Count > 0)
                    {
                        txtPlaceholderWarn.Text = "⚠ Unknown column(s): " + string.Join(", ", missing.Select(c => "{{" + c + "}}")) + " (prints empty unless {{Col|default}} is used)";
                        txtPlaceholderWarn.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        txtPlaceholderWarn.Visibility = Visibility.Collapsed;
                    }
                }
                UpdatePlaceholderWarning(el.Text ?? "");
                tbMulti.TextChanged += (_, __) =>
                {
                    el.Text = tbMulti.Text;
                    UpdatePlaceholderWarning(el.Text);
                    QueueFastPreviewRender();
                    RedrawSelectionOverlay();
                    ScheduleLiveCommit();
                };
                _inspectorPanel.Children.Add(tbMulti);
                _inspectorPanel.Children.Add(txtPlaceholderWarn);
            }
            else if (el.Kind == "Clock")
                AddTextRow("Format:", el.ClockFormat, v => el.ClockFormat = v);
            else if (el.Kind == "Badge")
                AddTextRow("Badge Txt:", el.Text, v => el.Text = v);
            else if (el.Kind == "Timer")
            {
                AddNumericRow("Seconds:", el.TimerDurationSec, 0, 86400, 10, d =>
                {
                    el.TimerDurationSec = Math.Clamp((int)Math.Round(d), 0, 86400);
                    el.TimerAnchorUtcTicks = DateTime.UtcNow.Ticks;
                }, "Starting duration in seconds (e.g. 300 = 05:00)");
                var chkUp = new CheckBox { Content = "Count Up (Stopwatch)", IsChecked = el.TimerCountUp, Foreground = System.Windows.Media.Brushes.LightGray, FontSize = 11, Margin = new Thickness(0, 0, 0, 5) };
                chkUp.Checked += (_, __) => { el.TimerCountUp = true; el.TimerAnchorUtcTicks = DateTime.UtcNow.Ticks; RefreshAll(true); };
                chkUp.Unchecked += (_, __) => { el.TimerCountUp = false; el.TimerAnchorUtcTicks = DateTime.UtcNow.Ticks; RefreshAll(true); };
                _inspectorPanel.Children.Add(chkUp);
                var timerBtnRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
                var btnTimerToggle = new Button
                {
                    Content = el.TimerRunning ? "⏸ Pause" : "▶ Start",
                    Height = 24, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 4, 0),
                    FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                    Background = new SolidColorBrush(el.TimerRunning ? System.Windows.Media.Color.FromRgb(217, 119, 6) : System.Windows.Media.Color.FromRgb(22, 163, 74)),
                    ToolTip = "Start or pause this live timer"
                };
                btnTimerToggle.Click += (_, __) =>
                {
                    el.TimerRunning = !el.TimerRunning;
                    if (el.TimerRunning) el.TimerAnchorUtcTicks = DateTime.UtcNow.Ticks;
                    RefreshAll(true);
                };
                var btnTimerReset = new Button
                {
                    Content = "↺ Reset",
                    Height = 24, Padding = new Thickness(8, 0, 8, 0),
                    FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
                    ToolTip = "Reset timer back to starting duration"
                };
                btnTimerReset.Click += (_, __) =>
                {
                    el.TimerAnchorUtcTicks = DateTime.UtcNow.Ticks;
                    RefreshAll(true);
                };
                timerBtnRow.Children.Add(btnTimerToggle);
                timerBtnRow.Children.Add(btnTimerReset);
                _inspectorPanel.Children.Add(timerBtnRow);
            }
            else if (el.Kind == "ProgressBar")
            {
                AddNumericRow("Value %:", el.ProgressPercent, 0, 100, 5, d => el.ProgressPercent = Math.Clamp(d, 0, 100), "Filled progress bar percentage (0% – 100%)");
                AddTextRow("Data Col:", el.Text, v => el.Text = v);
                var chkPct = new CheckBox { Content = "Show Percentage Label", IsChecked = el.ProgressShowPercent, Foreground = System.Windows.Media.Brushes.LightGray, FontSize = 11, Margin = new Thickness(0, 0, 0, 5) };
                chkPct.Checked += (_, __) => { el.ProgressShowPercent = true; RefreshAll(true); };
                chkPct.Unchecked += (_, __) => { el.ProgressShowPercent = false; RefreshAll(true); };
                _inspectorPanel.Children.Add(chkPct);
            }
            else if (el.Kind == "Image")
            {
                AddTextRow("Img/URL:", el.ImagePath, v => el.ImagePath = v);
                var btnImg = new Button
                {
                    Content = string.IsNullOrWhiteSpace(el.ImagePath) ? "🖼 Browse Image..." : $"🖼 {System.IO.Path.GetFileName(el.ImagePath)}",
                    Height = 26, Margin = new Thickness(0, 0, 0, 6),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235)),
                    Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                    ToolTip = "Pick a local PNG, JPG, GIF (animated supported), or BMP image file"
                };
                btnImg.Click += (_, __) =>
                {
                    var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Images (*.png;*.jpg;*.jpeg;*.gif;*.bmp)|*.png;*.jpg;*.jpeg;*.gif;*.bmp|All Files (*.*)|*.*" };
                    if (dlg.ShowDialog(this) == true) { el.ImagePath = dlg.FileName; RefreshAll(true); }
                };
                _inspectorPanel.Children.Add(btnImg);
                var btnBrandLogo = new Button
                {
                    Content = "🎨 Use Brand Logo Token",
                    Height = 24, Margin = new Thickness(0, 0, 0, 6), FontSize = 10.5,
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(126, 34, 206)),
                    Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                    ToolTip = "Bind this image to the active Brand Kit's logo (updates automatically when switching kits)"
                };
                btnBrandLogo.Click += (_, __) => { el.ImagePath = LocalCgBrandKitStore.LogoToken; RefreshAll(true); };
                _inspectorPanel.Children.Add(btnBrandLogo);
            }

            if (_selectedIndices.Count >= 2)
            {
                AddHeader($"ALIGN / DISTRIBUTE ({_selectedIndices.Count} ITEMS)");
                var alignGrid1 = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
                void AddAlignBtn(string label, string tip, Action act)
                {
                    var ab = new Button
                    {
                        Content = label, Height = 22, Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(0, 0, 3, 3),
                        FontSize = 10, Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
                        Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, ToolTip = tip
                    };
                    ab.Click += (_, __) => act();
                    alignGrid1.Children.Add(ab);
                }
                AddAlignBtn("⫷ L", "Align Left Edges", () => AlignSelection("Left"));
                AddAlignBtn("⫿ C", "Align Horizontal Centers", () => AlignSelection("CenterH"));
                AddAlignBtn("⫸ R", "Align Right Edges", () => AlignSelection("Right"));
                AddAlignBtn("⤒ T", "Align Top Edges", () => AlignSelection("Top"));
                AddAlignBtn("═ M", "Align Vertical Middles", () => AlignSelection("MiddleV"));
                AddAlignBtn("⤓ B", "Align Bottom Edges", () => AlignSelection("Bottom"));
                if (_selectedIndices.Count >= 3)
                {
                    AddAlignBtn("↔ Dist H", "Distribute Horizontally", () => DistributeSelection(true));
                    AddAlignBtn("↕ Dist V", "Distribute Vertically", () => DistributeSelection(false));
                }
                _inspectorPanel.Children.Add(alignGrid1);
            }

            if (el.Kind == "Text" || el.Kind == "Clock" || el.Kind == "Timer" || el.Kind == "Badge")
            {
                AddHeader("TYPOGRAPHY");
                var cmbFont = new ComboBox
                {
                    Height = 24, FontSize = 11, Margin = new Thickness(0, 0, 0, 5),
                    IsEditable = true, IsTextSearchEnabled = true,
                    ToolTip = "All installed Windows fonts (type to search, e.g., Nirmala UI, Mangal, Arial)"
                };
                foreach (var ft in LocalCgBrandKitStore.FontTokens) cmbFont.Items.Add(ft);
                foreach (var f in LocalCgRenderer.InstalledFontNames) cmbFont.Items.Add(f);
                cmbFont.Text = string.IsNullOrWhiteSpace(el.FontFamily) ? "Segoe UI" : el.FontFamily;
                cmbFont.SelectionChanged += (_, __) =>
                {
                    if (cmbFont.SelectedItem is string chosen && !string.IsNullOrWhiteSpace(chosen))
                    {
                        el.FontFamily = chosen;
                        RefreshAll(true);
                    }
                };
                cmbFont.LostFocus += (_, __) =>
                {
                    if (!string.IsNullOrWhiteSpace(cmbFont.Text) && cmbFont.Text != el.FontFamily)
                    {
                        el.FontFamily = cmbFont.Text.Trim();
                        RefreshAll(true);
                    }
                };
                _inspectorPanel.Children.Add(cmbFont);

                bool syncingFontSize = false;
                Slider? sldFontSize = null;
                TextBox? tbFontSize = null;

                var fontSizeRow = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
                var lblFontSize = new TextBlock { Text = "Font Size:", Width = 72, VerticalAlignment = VerticalAlignment.Center, FontSize = 10.5, Foreground = System.Windows.Media.Brushes.LightGray };
                fontSizeRow.Children.Add(lblFontSize);
                var fontSizeNum = CreateNumericBox(el.FontSize, 10, 260, 2, d =>
                {
                    if (syncingFontSize) return;
                    syncingFontSize = true;
                    el.FontSize = d;
                    if (sldFontSize != null) sldFontSize.Value = Math.Clamp(d, 10, 260);
                    QueueFastPreviewRender();
                    RedrawSelectionOverlay();
                    ScheduleLiveCommit();
                    syncingFontSize = false;
                }, out tbFontSize, height: 24, tooltip: "Text font size in pixels (10 – 260)", scrubLabel: lblFontSize, onScrubCommit: FlushLiveCommit);
                fontSizeRow.Children.Add(fontSizeNum);
                _inspectorPanel.Children.Add(fontSizeRow);

                sldFontSize = new Slider
                {
                    Minimum = 10,
                    Maximum = 260,
                    Value = Math.Clamp(el.FontSize, 10, 260),
                    SmallChange = 1,
                    LargeChange = 8,
                    TickFrequency = 1,
                    IsSnapToTickEnabled = true,
                    IsMoveToPointEnabled = true,
                    Margin = new Thickness(0, 0, 0, 6)
                };
                sldFontSize.ValueChanged += (_, e) =>
                {
                    if (syncingFontSize) return;
                    syncingFontSize = true;
                    double v = Math.Round(e.NewValue);
                    el.FontSize = v;
                    if (tbFontSize != null) tbFontSize.Text = ((int)v).ToString();
                    QueueFastPreviewRender();
                    ScheduleLiveCommit();
                    syncingFontSize = false;
                };
                sldFontSize.PreviewMouseLeftButtonUp += (_, __) => FlushLiveCommit();
                sldFontSize.LostMouseCapture += (_, __) => FlushLiveCommit();
                _inspectorPanel.Children.Add(sldFontSize);
                AddColorRow("Text Color:", el.TextColorHex, h => el.TextColorHex = h);
                AddColorRow("Outline:", el.OutlineColorHex, h => el.OutlineColorHex = h);
                AddNumericRow("Outline px:", el.OutlineWidth, 0, 12, 1, d => el.OutlineWidth = Math.Clamp(d, 0, 12), "Text stroke/outline thickness in pixels (0 = no outline)");

                var alignRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
                foreach (var al in new[] { "Left", "Center", "Right" })
                {
                    string a = al;
                    var b = new Button { Content = a, Width = 54, Height = 22, Margin = new Thickness(0, 0, 4, 0), FontSize = 10, Background = new SolidColorBrush(el.TextAlign == a ? System.Windows.Media.Color.FromRgb(37, 99, 235) : System.Windows.Media.Color.FromRgb(51, 65, 85)), Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, ToolTip = $"Horizontal text alignment: {a}" };
                    b.Click += (_, __) => { el.TextAlign = a; RefreshAll(true); };
                    alignRow.Children.Add(b);
                }
                _inspectorPanel.Children.Add(alignRow);

                var vAlignRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
                string curVAlign = string.IsNullOrWhiteSpace(el.VerticalAlign) ? "Middle" : el.VerticalAlign;
                foreach (var val in new[] { "Top", "Middle", "Bottom" })
                {
                    string va = val;
                    var b = new Button { Content = va, Width = 54, Height = 22, Margin = new Thickness(0, 0, 4, 0), FontSize = 10, Background = new SolidColorBrush(curVAlign == va ? System.Windows.Media.Color.FromRgb(37, 99, 235) : System.Windows.Media.Color.FromRgb(51, 65, 85)), Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, ToolTip = $"Vertical text alignment: {va}" };
                    b.Click += (_, __) => { el.VerticalAlign = va; RefreshAll(true); };
                    vAlignRow.Children.Add(b);
                }
                _inspectorPanel.Children.Add(vAlignRow);

                var chkBold = new CheckBox { Content = "Bold", IsChecked = el.Bold, Foreground = System.Windows.Media.Brushes.LightGray, FontSize = 11, Margin = new Thickness(0, 0, 0, 4) };
                chkBold.Checked += (_, __) => { el.Bold = true; RefreshAll(true); };
                chkBold.Unchecked += (_, __) => { el.Bold = false; RefreshAll(true); };
                _inspectorPanel.Children.Add(chkBold);

                var chkShadow = new CheckBox { Content = "Drop Shadow", IsChecked = el.DropShadow, Foreground = System.Windows.Media.Brushes.LightGray, FontSize = 11, Margin = new Thickness(0, 0, 0, 4) };
                chkShadow.Checked += (_, __) => { el.DropShadow = true; RefreshAll(true); };
                chkShadow.Unchecked += (_, __) => { el.DropShadow = false; RefreshAll(true); };
                _inspectorPanel.Children.Add(chkShadow);

                AddNumericRow("Shadow X:", el.ShadowOffsetX, -30, 30, 1, d => el.ShadowOffsetX = d, "Horizontal drop-shadow offset in pixels (negative = left, positive = right)");
                AddNumericRow("Shadow Y:", el.ShadowOffsetY, -30, 30, 1, d => el.ShadowOffsetY = d, "Vertical drop-shadow offset in pixels (negative = up, positive = down)");
                AddNumericRow("Shad Blur:", el.ShadowBlur, 0, 12, 1, d => el.ShadowBlur = d, "Drop-shadow softness / blur radius in pixels (0 = sharp)");
                AddNumericRow("Tracking:", el.LetterSpacing, -5, 40, 1, d => el.LetterSpacing = d, "Extra spacing between letters in pixels (single-line text)");

                var chkShrink = new CheckBox { Content = "Shrink-to-Fit", IsChecked = el.ShrinkToFit, Foreground = System.Windows.Media.Brushes.LightGray, FontSize = 11, Margin = new Thickness(0, 2, 0, 4) };
                chkShrink.Checked += (_, __) => { el.ShrinkToFit = true; RefreshAll(true); };
                chkShrink.Unchecked += (_, __) => { el.ShrinkToFit = false; RefreshAll(true); };
                _inspectorPanel.Children.Add(chkShrink);
                AddNumericRow("Min Size:", el.MinFontSize > 0 ? el.MinFontSize : 16, 8, 120, 2, d => el.MinFontSize = d, "Smallest font size allowed when Shrink-to-Fit reduces long text");

                var chkAutoBg = new CheckBox { Content = "Auto-Size Background", IsChecked = el.AutoSizeBackground, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252)), FontSize = 11, Margin = new Thickness(0, 4, 0, 4), ToolTip = "Automatically grow or shrink this element's background pill/bar to fit its text" };
                chkAutoBg.Checked += (_, __) => { el.AutoSizeBackground = true; RefreshAll(true); };
                chkAutoBg.Unchecked += (_, __) => { el.AutoSizeBackground = false; RefreshAll(true); };
                _inspectorPanel.Children.Add(chkAutoBg);
                AddNumericRow("Bg Pad X:", el.BgPadX, 0, 200, 4, d => el.BgPadX = d, "Left & right padding (px) around text when Auto-Size Background is enabled");
                AddNumericRow("Bg Pad Y:", el.BgPadY, 0, 120, 2, d => el.BgPadY = d, "Top & bottom padding (px) around text when Auto-Size Background is enabled");
            }

            AddHeader("DATA VISIBILITY");
            AddTextRow("Show If:", el.VisibleWhenColumn, v => el.VisibleWhenColumn = v);

            AddHeader("APPEARANCE");
            AddColorRow("Fill:", el.FillHex, h => el.FillHex = h, allowClear: true);
            AddColorRow("Gradient:", el.GradientHex, h => el.GradientHex = h, allowClear: true);
            AddColorRow("Border:", el.BorderHex, h => el.BorderHex = h, allowClear: true);
            AddNumericRow("Border px:", el.BorderWidth, 0, 20, 1, d => el.BorderWidth = d, "Element box border thickness in pixels (0 = no border)");
            AddNumericRow("Radius px:", el.CornerRadius, 0, 80, 2, d => el.CornerRadius = d, "Corner rounding radius in pixels (0 = sharp square corners)");

            var txtOpLabel = new TextBlock { Text = $"Opacity ({Math.Round(el.Opacity * 100)}%):", FontSize = 10.5, Foreground = System.Windows.Media.Brushes.LightGray };
            var sldOp = new Slider { Minimum = 0.05, Maximum = 1.0, Value = el.Opacity, IsMoveToPointEnabled = true, Margin = new Thickness(0, 2, 0, 6) };
            sldOp.ValueChanged += (_, e) =>
            {
                el.Opacity = e.NewValue;
                txtOpLabel.Text = $"Opacity ({Math.Round(el.Opacity * 100)}%):";
                QueueFastPreviewRender();
                ScheduleLiveCommit();
            };
            sldOp.PreviewMouseLeftButtonUp += (_, __) => FlushLiveCommit();
            sldOp.LostMouseCapture += (_, __) => FlushLiveCommit();
            _inspectorPanel.Children.Add(txtOpLabel);
            _inspectorPanel.Children.Add(sldOp);

            if (el.Kind == "Rect" || el.Kind == "Ellipse" || el.Kind == "Triangle" || el.Kind == "Star" || el.Kind == "Badge" || el.Kind == "ProgressBar" || el.Kind == "Text" || el.Kind == "Clock" || el.Kind == "Timer")
            {
                AddHeader("FLARE / SHEEN");
                var flareRow = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
                flareRow.Children.Add(new TextBlock { Text = "Flare:", Width = 72, VerticalAlignment = VerticalAlignment.Center, FontSize = 10.5, Foreground = System.Windows.Media.Brushes.LightGray });
                var cmbFlare = new ComboBox { Height = 24, FontSize = 11, ToolTip = "Animated broadcast flare/glow on this box (Sheen, DualSheen, EdgeGlint, CornerSparkle, PulseGlow, OuterGlow, NeonBorder, ShimmerWave)" };
                foreach (var ft in CgElement.FlareEffectTypes) cmbFlare.Items.Add(ft);
                string curFlare = string.IsNullOrWhiteSpace(el.FlareEffect) ? "None" : el.FlareEffect;
                cmbFlare.SelectedItem = cmbFlare.Items.Contains(curFlare) ? curFlare : "None";
                cmbFlare.SelectionChanged += (_, __) =>
                {
                    el.FlareEffect = cmbFlare.SelectedItem?.ToString() ?? "None";
                    RefreshAll(true);
                };
                flareRow.Children.Add(cmbFlare);
                _inspectorPanel.Children.Add(flareRow);

                if (el.HasFlare)
                {
                    AddColorRow("Flare Col:", string.IsNullOrWhiteSpace(el.FlareColorHex) ? "#FFFFFF" : el.FlareColorHex, h => el.FlareColorHex = h);
                    AddNumericRow("Every (s):", el.FlareIntervalSec > 0 ? el.FlareIntervalSec : 4, 1, 30, 1, d => el.FlareIntervalSec = Math.Clamp(d, 1, 30), "Seconds between each flare sweep (1 – 30s)");
                    AddNumericRow("Bright %:", Math.Round((el.FlareIntensity > 0 ? el.FlareIntensity : 0.75) * 100.0), 10, 100, 5, d => el.FlareIntensity = Math.Clamp(d / 100.0, 0.1, 1.0), "Brightness / intensity of the flare effect (10% – 100%)");
                }
            }

            int maxW = EffectiveDesignWidth;
            int maxH = EffectiveDesignHeight;
            AddHeader($"GEOMETRY ({maxW}×{maxH})");
            AddNumericRow("X:", el.X, -1920, maxW, 5, d => el.X = d, "Horizontal position on canvas in pixels (left edge)");
            AddNumericRow("Y:", el.Y, -1080, maxH, 5, d => el.Y = d, "Vertical position on canvas in pixels (top edge)");
            AddNumericRow("Width:", el.W, 16, maxW, 10, d => el.W = Math.Max(16, d), "Element width in pixels");
            AddNumericRow("Height:", el.H, 16, maxH, 10, d => el.H = Math.Max(16, d), "Element height in pixels");
            AddNumericRow("Rotate °:", el.RotationDeg, -360, 360, 1, d => el.RotationDeg = Math.Clamp(d, -360, 360), "Element rotation angle in degrees (-360° to +360° clockwise)");

            if (CurrentPage.IsScrollingPage)
            {
                AddHeader(CurrentPage.IsCrawl ? "CRAWL BEHAVIOR" : "ROLLER BEHAVIOR");
                var chkStatic = new CheckBox
                {
                    Content = "📌 Keep Static (Don't Scroll)",
                    IsChecked = el.StayStaticOnRoller,
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252)),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 0, 0, 3),
                    ToolTip = "Pin this element in place while the rest of the page scrolls"
                };
                chkStatic.Checked += (_, __) => { el.StayStaticOnRoller = true; RefreshAll(true); };
                chkStatic.Unchecked += (_, __) => { el.StayStaticOnRoller = false; RefreshAll(true); };
                _inspectorPanel.Children.Add(chkStatic);
                _inspectorPanel.Children.Add(new TextBlock
                {
                    Text = "Tip: Place static layers below scrolling items to sit behind credits, or above to stay in front (e.g. logo/badge).",
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 9.5,
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                    Margin = new Thickness(0, 0, 0, 6)
                });
            }

            AddHeader("ANIMATION (PER ELEMENT)");
            var animRow = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            animRow.Children.Add(new TextBlock { Text = "Anim:", Width = 72, VerticalAlignment = VerticalAlignment.Center, FontSize = 10.5, Foreground = System.Windows.Media.Brushes.LightGray });
            var cmbElAnim = new ComboBox { Height = 24, FontSize = 11, ToolTip = "'Page' follows page animation, 'None' stays steady, or choose an independent animation for this element" };
            foreach (var at in CgElement.ElementAnimationTypes) cmbElAnim.Items.Add(at);
            string curElAnim = string.IsNullOrWhiteSpace(el.AnimationType) ? "Page" : el.AnimationType;
            cmbElAnim.SelectedItem = cmbElAnim.Items.Contains(curElAnim) ? curElAnim : "Page";
            cmbElAnim.SelectionChanged += (_, __) =>
            {
                el.AnimationType = cmbElAnim.SelectedItem?.ToString() ?? "Page";
                LocalCgStore.SavePages(_pages);
                _onPageChanged(CurrentPage, _pageIndex);
            };
            animRow.Children.Add(cmbElAnim);
            _inspectorPanel.Children.Add(animRow);

            var outRow = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            outRow.Children.Add(new TextBlock { Text = "Anim Out:", Width = 72, VerticalAlignment = VerticalAlignment.Center, FontSize = 10.5, Foreground = System.Windows.Media.Brushes.LightGray });
            var cmbElOut = new ComboBox { Height = 24, FontSize = 11 };
            foreach (var at in CgElement.ElementOutAnimationTypes) cmbElOut.Items.Add(at);
            string curElOut = string.IsNullOrWhiteSpace(el.AnimationOutType) ? "Same" : el.AnimationOutType;
            cmbElOut.SelectedItem = cmbElOut.Items.Contains(curElOut) ? curElOut : "Same";
            cmbElOut.SelectionChanged += (_, __) =>
            {
                el.AnimationOutType = cmbElOut.SelectedItem?.ToString() ?? "Same";
                LocalCgStore.SavePages(_pages);
                _onPageChanged(CurrentPage, _pageIndex);
            };
            outRow.Children.Add(cmbElOut);
            _inspectorPanel.Children.Add(outRow);

            var easeRow = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            easeRow.Children.Add(new TextBlock { Text = "Easing:", Width = 72, VerticalAlignment = VerticalAlignment.Center, FontSize = 10.5, Foreground = System.Windows.Media.Brushes.LightGray });
            var cmbElEase = new ComboBox { Height = 24, FontSize = 11 };
            foreach (var et in CgElement.ElementEasingTypes) cmbElEase.Items.Add(et);
            string curElEase = string.IsNullOrWhiteSpace(el.EasingType) ? "Page" : el.EasingType;
            cmbElEase.SelectedItem = cmbElEase.Items.Contains(curElEase) ? curElEase : "Page";
            cmbElEase.SelectionChanged += (_, __) =>
            {
                el.EasingType = cmbElEase.SelectedItem?.ToString() ?? "Page";
                LocalCgStore.SavePages(_pages);
                _onPageChanged(CurrentPage, _pageIndex);
            };
            easeRow.Children.Add(cmbElEase);
            _inspectorPanel.Children.Add(easeRow);

            AddNumericRow("Dur ms:", el.AnimationDurationMs > 0 ? el.AnimationDurationMs : 450, 150, 2000, 50, d => el.AnimationDurationMs = Math.Clamp((int)Math.Round(d), 150, 2000), "Duration of this element's entrance/exit animation in milliseconds");
            AddNumericRow("Delay ms:", el.AnimationDelayMs, 0, 5000, 50, d => el.AnimationDelayMs = Math.Clamp((int)Math.Round(d), 0, 5000), "Stagger delay in milliseconds before this element starts animating in");
            AddNumericRow("Loop (s):", el.LoopIntervalSec, 0, 60, 1, d => el.LoopIntervalSec = Math.Clamp(d, 0, 60), "Re-animate this element every N seconds (0 = stay steady; use --- in Text to cycle lines)");
            _inspectorPanel.Children.Add(new TextBlock
            {
                Text = "Loop = 0: steady. Loop = 5: re-animates every 5s (use --- in Text to cycle lines).",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 9.5,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                Margin = new Thickness(0, 0, 0, 6)
            });
        }

        private string? PickScreenColor()
        {
            var bounds = System.Windows.Forms.SystemInformation.VirtualScreen;
            if (bounds.Width <= 0 || bounds.Height <= 0) return null;

            using var screenBmp = new Bitmap(bounds.Width, bounds.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screenBmp))
            {
                g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
            }

            string? pickedHex = null;
            var wpfSource = LocalCgRenderer.ToWpfBitmapSource(screenBmp);

            var overlay = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                Left = SystemParameters.VirtualScreenLeft,
                Top = SystemParameters.VirtualScreenTop,
                Width = SystemParameters.VirtualScreenWidth,
                Height = SystemParameters.VirtualScreenHeight,
                Cursor = Cursors.Cross,
                Background = System.Windows.Media.Brushes.Black
            };

            var rootCanvas = new Canvas();
            var bgImg = new System.Windows.Controls.Image
            {
                Source = wpfSource,
                Width = overlay.Width,
                Height = overlay.Height,
                Stretch = Stretch.Fill,
                IsHitTestVisible = false
            };
            rootCanvas.Children.Add(bgImg);

            var swatch = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(3),
                BorderBrush = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 6, 0)
            };
            var lblHex = new TextBlock
            {
                Text = "#FFFFFF", Foreground = System.Windows.Media.Brushes.White,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 12, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center
            };
            var hint = new TextBlock
            {
                Text = "  Click to pick • Esc cancel", Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                FontSize = 10, VerticalAlignment = VerticalAlignment.Center
            };
            var badgeRow = new StackPanel { Orientation = Orientation.Horizontal };
            badgeRow.Children.Add(swatch);
            badgeRow.Children.Add(lblHex);
            badgeRow.Children.Add(hint);

            var badge = new Border
            {
                Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(230, 15, 23, 42)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)),
                BorderThickness = new Thickness(1.2),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 5, 8, 5),
                Child = badgeRow,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            rootCanvas.Children.Add(badge);

            System.Drawing.Color SampleAt(System.Windows.Point pt)
            {
                int px = Math.Clamp((int)Math.Round(pt.X / Math.Max(1.0, overlay.Width) * (screenBmp.Width - 1)), 0, screenBmp.Width - 1);
                int py = Math.Clamp((int)Math.Round(pt.Y / Math.Max(1.0, overlay.Height) * (screenBmp.Height - 1)), 0, screenBmp.Height - 1);
                return screenBmp.GetPixel(px, py);
            }

            overlay.MouseMove += (_, e) =>
            {
                var pt = e.GetPosition(rootCanvas);
                var c = SampleAt(pt);
                string hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
                swatch.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(c.R, c.G, c.B));
                lblHex.Text = hex;
                double bx = pt.X + 18;
                double by = pt.Y + 18;
                if (bx + 260 > overlay.Width) bx = pt.X - 270;
                if (by + 44 > overlay.Height) by = pt.Y - 48;
                Canvas.SetLeft(badge, Math.Max(4, bx));
                Canvas.SetTop(badge, Math.Max(4, by));
                badge.Visibility = Visibility.Visible;
            };
            overlay.MouseLeftButtonDown += (_, e) =>
            {
                var c = SampleAt(e.GetPosition(rootCanvas));
                pickedHex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
                overlay.DialogResult = true;
            };
            overlay.MouseRightButtonDown += (_, __) => overlay.DialogResult = false;
            overlay.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) overlay.DialogResult = false; };

            overlay.Content = rootCanvas;
            overlay.ShowDialog();
            return pickedHex;
        }

        private void AlignSelected(string mode)
        {
            var indices = _selectedIndices.Where(i => i >= 0 && i < CurrentPage.Elements.Count).ToList();
            if (indices.Count == 0 && _selectedElementIdx >= 0 && _selectedElementIdx < CurrentPage.Elements.Count)
                indices.Add(_selectedElementIdx);
            if (indices.Count == 0) return;

            var els = indices.Select(i => CurrentPage.Elements[i]).ToList();
            bool single = els.Count == 1;
            double refLeft = single ? 0 : els.Min(e => e.X);
            double refRight = single ? 1920 : els.Max(e => e.X + e.W);
            double refTop = single ? 0 : els.Min(e => e.Y);
            double refBottom = single ? 1080 : els.Max(e => e.Y + e.H);

            foreach (var e in els)
            {
                switch (mode)
                {
                    case "Left": e.X = refLeft; break;
                    case "CenterH": e.X = refLeft + ((refRight - refLeft) - e.W) * 0.5; break;
                    case "Right": e.X = refRight - e.W; break;
                    case "Top": e.Y = refTop; break;
                    case "CenterV": e.Y = refTop + ((refBottom - refTop) - e.H) * 0.5; break;
                    case "Bottom": e.Y = refBottom - e.H; break;
                }
            }
            RefreshAll(true);
        }

        private void DistributeSelected(bool horizontal)
        {
            var indices = _selectedIndices.Where(i => i >= 0 && i < CurrentPage.Elements.Count).ToList();
            if (indices.Count < 3) return;

            var els = indices.Select(i => CurrentPage.Elements[i]).ToList();
            if (horizontal)
            {
                els = els.OrderBy(e => e.X).ToList();
                double minX = els.First().X;
                double maxRight = els.Last().X + els.Last().W;
                double totalW = els.Sum(e => e.W);
                double gap = (maxRight - minX - totalW) / (els.Count - 1);
                double cur = minX;
                foreach (var e in els) { e.X = cur; cur += e.W + gap; }
            }
            else
            {
                els = els.OrderBy(e => e.Y).ToList();
                double minY = els.First().Y;
                double maxBottom = els.Last().Y + els.Last().H;
                double totalH = els.Sum(e => e.H);
                double gap = (maxBottom - minY - totalH) / (els.Count - 1);
                double cur = minY;
                foreach (var e in els) { e.Y = cur; cur += e.H + gap; }
            }
            RefreshAll(true);
        }

        private void GroupSelectedElements()
        {
            var indices = _selectedIndices.Where(i => i >= 0 && i < CurrentPage.Elements.Count).ToList();
            if (indices.Count < 2) return;
            string gid = "grp_" + Guid.NewGuid().ToString("N").Substring(0, 6);
            foreach (int i in indices) CurrentPage.Elements[i].GroupId = gid;
            RefreshAll(true);
        }

        private void UngroupSelectedElements()
        {
            var indices = _selectedIndices.Where(i => i >= 0 && i < CurrentPage.Elements.Count).ToList();
            if (indices.Count == 0 && _selectedElementIdx >= 0 && _selectedElementIdx < CurrentPage.Elements.Count)
                indices.Add(_selectedElementIdx);
            foreach (int i in indices) CurrentPage.Elements[i].GroupId = "";
            RefreshAll(true);
        }

        private void AddElement(string kind)
        {
            bool isShape = kind == "Rect" || kind == "Ellipse" || kind == "Triangle" || kind == "Star";
            double spawnX = CurrentPage.IsCrawl && _canvasScroll != null
                ? Math.Round(Math.Clamp((_canvasScroll.HorizontalOffset / Scale) + 200.0, 40, Math.Max(40, EffectiveDesignWidth - 260)))
                : 200;
            double spawnY = CurrentPage.IsRoller && _canvasScroll != null
                ? Math.Round(Math.Clamp((_canvasScroll.VerticalOffset / Scale) + 200.0, 40, Math.Max(40, EffectiveDesignHeight - 140)))
                : 400;
            var el = new CgElement
            {
                Kind = kind,
                Name = $"{kind} {CurrentPage.Elements.Count + 1}",
                X = spawnX,
                Y = spawnY,
                W = kind switch
                {
                    "Clock" or "Timer" => 260,
                    "Badge" => 170,
                    "Ellipse" or "Triangle" or "Star" => 180,
                    "ProgressBar" => 460,
                    _ => 520
                },
                H = kind switch
                {
                    "Line" => 12,
                    "Badge" => 52,
                    "ProgressBar" => 42,
                    "Ellipse" or "Triangle" or "Star" => 180,
                    "Rect" => 120,
                    _ => 80
                },
                Text = kind == "Text" ? "New Title Text" : (kind == "Badge" ? "LIVE" : ""),
                FillHex = kind switch
                {
                    "Badge" => "#DC2626",
                    "Star" => "#F59E0B",
                    "Triangle" => "#0284C7",
                    "ProgressBar" => "#1E293B",
                    "Line" => "#38BDF8",
                    "Timer" => "#0F172A",
                    _ => isShape ? "#1E293B" : ""
                },
                GradientHex = kind == "Badge" ? "#991B1B" : (kind == "ProgressBar" ? "#38BDF8" : ""),
                BorderHex = kind == "ProgressBar" ? "#22C55E" : "#38BDF8",
                BorderWidth = isShape ? 2 : (kind == "Line" ? 4 : 0),
                CornerRadius = kind == "Badge" ? 26 : (kind == "ProgressBar" ? 18 : 10),
                FontSize = kind == "Badge" ? 26 : (kind == "ProgressBar" ? 22 : 42),
                TextAlign = kind == "Badge" ? "Left" : "Left",
                TimerAnchorUtcTicks = kind == "Timer" ? DateTime.UtcNow.Ticks : 0
            };
            CurrentPage.Elements.Add(el);
            _selectedElementIdx = CurrentPage.Elements.Count - 1;
            _selectedIndices.Clear();
            _selectedIndices.Add(_selectedElementIdx);
            RefreshAll(true);
        }

        private void AddImageElement()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Images (*.png;*.jpg;*.jpeg;*.gif;*.bmp)|*.png;*.jpg;*.jpeg;*.gif;*.bmp|All Files (*.*)|*.*" };
            if (dlg.ShowDialog(this) != true) return;
            var el = new CgElement
            {
                Kind = "Image",
                Name = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName),
                ImagePath = dlg.FileName,
                X = 120, Y = 80, W = 320, H = 180,
                FillHex = ""
            };
            CurrentPage.Elements.Add(el);
            _selectedElementIdx = CurrentPage.Elements.Count - 1;
            RefreshAll(true);
        }

        private void MoveLayer(int delta)
        {
            int idx = _selectedElementIdx;
            int next = idx + delta;
            if (idx < 0 || next < 0 || next >= CurrentPage.Elements.Count) return;
            var item = CurrentPage.Elements[idx];
            CurrentPage.Elements.RemoveAt(idx);
            CurrentPage.Elements.Insert(next, item);
            _selectedElementIdx = next;
            RefreshAll(true);
        }

        private void DuplicateLayer()
        {
            var indices = GetEffectiveSelectionIndices();
            if (indices.Count == 0) return;
            _selectedIndices.Clear();
            foreach (int i in indices)
            {
                var copy = CurrentPage.Elements[i].Clone();
                copy.Name += " Copy";
                copy.X += 24; copy.Y += 24;
                CurrentPage.Elements.Add(copy);
                _selectedIndices.Add(CurrentPage.Elements.Count - 1);
            }
            _selectedElementIdx = CurrentPage.Elements.Count - 1;
            RefreshAll(true);
        }

        private void ToggleLayerVisibility()
        {
            var indices = GetEffectiveSelectionIndices();
            if (indices.Count == 0) return;
            foreach (int i in indices)
                CurrentPage.Elements[i].Visible = !CurrentPage.Elements[i].Visible;
            RefreshAll(true);
        }

        private void DeleteLayer()
        {
            var indices = GetEffectiveSelectionIndices();
            if (indices.Count == 0) return;
            for (int k = indices.Count - 1; k >= 0; k--)
                CurrentPage.Elements.RemoveAt(indices[k]);
            _selectedIndices.Clear();
            _selectedElementIdx = Math.Min(indices[0], CurrentPage.Elements.Count - 1);
            if (_selectedElementIdx >= 0) _selectedIndices.Add(_selectedElementIdx);
            RefreshAll(true);
        }

        private string? PromptForPageName(string dialogTitle, string defaultName)
        {
            var dlg = new Window
            {
                Title = dialogTitle,
                Width = 380,
                Height = 148,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 29, 44)),
                Foreground = System.Windows.Media.Brushes.White
            };

            var sp = new StackPanel { Margin = new Thickness(14) };
            sp.Children.Add(new TextBlock
            {
                Text = "Enter CG Page Name:",
                FontSize = 12,
                Foreground = System.Windows.Media.Brushes.LightGray,
                Margin = new Thickness(0, 0, 0, 6)
            });

            var tb = new TextBox
            {
                Text = defaultName,
                Height = 28,
                FontSize = 12.5,
                Padding = new Thickness(6, 3, 6, 3),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(12, 16, 25)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248))
            };
            sp.Children.Add(tb);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var btnCancel = new Button
            {
                Content = "Cancel", Width = 78, Height = 28, Margin = new Thickness(0, 0, 8, 0),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
                Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                IsCancel = true
            };
            var btnOk = new Button
            {
                Content = "OK", Width = 78, Height = 28,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235)),
                Foreground = System.Windows.Media.Brushes.White, FontWeight = FontWeights.SemiBold, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                IsDefault = true
            };
            btnOk.Click += (_, __) =>
            {
                if (!string.IsNullOrWhiteSpace(tb.Text))
                    dlg.DialogResult = true;
            };
            btnRow.Children.Add(btnCancel);
            btnRow.Children.Add(btnOk);
            sp.Children.Add(btnRow);
            dlg.Content = sp;

            dlg.Loaded += (_, __) => { tb.Focus(); tb.SelectAll(); };
            return dlg.ShowDialog() == true ? tb.Text.Trim() : null;
        }

        private void RenameCurrentPage()
        {
            string? newName = PromptForPageName("Rename CG Page", CurrentPage.Name);
            if (string.IsNullOrWhiteSpace(newName)) return;
            CurrentPage.Name = newName;
            RefreshPageDropdown();
            RefreshAll(true);
        }

        private void CreateNewPage()
        {
            string? pageName = PromptForPageName("New CG Page", $"CG Page {_pages.Count + 1}");
            if (string.IsNullOrWhiteSpace(pageName)) return;
            var page = new CgPage { Name = pageName };
            _pages.Add(page);
            _pageIndex = _pages.Count - 1;
            _selectedIndices.Clear();
            _selectedElementIdx = -1;
            RefreshPageDropdown();
            RefreshAll(true);
        }

        private void CreateNewRollerPage()
        {
            string? pageName = PromptForPageName("New End Credits Roller Page", $"End Credits {_pages.Count + 1}");
            if (string.IsNullOrWhiteSpace(pageName)) return;
            var page = new CgPage
            {
                Name = pageName,
                PageType = "Roller",
                RollerSpeedPxPerSec = 90,
                RollerLoop = false,
                Elements = new List<CgElement>
                {
                    new CgElement
                    {
                        Name = "Credits Header",
                        Kind = "Text",
                        X = 260, Y = 40, W = 1400, H = 90,
                        Text = "END CREDITS",
                        FontFamily = "Segoe UI", FontSize = 62, Bold = true,
                        TextAlign = "Center", VerticalAlign = "Top",
                        TextColorHex = "#38BDF8", OutlineColorHex = "#000000", OutlineWidth = 2,
                        FillHex = "", DropShadow = true
                    },
                    new CgElement
                    {
                        Name = "Divider Bar",
                        Kind = "Rect",
                        X = 560, Y = 140, W = 800, H = 6,
                        FillHex = "#38BDF8", CornerRadius = 3, Opacity = 0.9
                    },
                    new CgElement
                    {
                        Name = "Credits Roll Body",
                        Kind = "Text",
                        X = 260, Y = 180, W = 1400, H = 840,
                        Text = "PRODUCED BY\nStudio Broadcast Team\n\nDIRECTED BY\nAlex Rivera\n\nTECHNICAL DIRECTOR\nSam Patel\n\nCAMERA OPERATORS\nCamera 1 — Priya Sharma\nCamera 2 — Rohan Kulkarni\nCamera 3 — Maya Nair\n\nGRAPHICS & CG\nDecklinkSwitcher Live CG\n\nAUDIO ENGINEER\nVikram Joshi\n\nTHANK YOU FOR WATCHING",
                        FontFamily = "Segoe UI", FontSize = 40, Bold = true,
                        TextAlign = "Center", VerticalAlign = "Top",
                        TextColorHex = "#FFFFFF", OutlineColorHex = "#000000", OutlineWidth = 2,
                        FillHex = "", DropShadow = true
                    }
                }
            };
            _pages.Add(page);
            _pageIndex = _pages.Count - 1;
            _selectedIndices.Clear();
            _selectedElementIdx = page.Elements.Count - 1;
            _selectedIndices.Add(_selectedElementIdx);
            RefreshPageDropdown();
            RefreshAll(true);
        }

        private void CreateNewCrawlPage()
        {
            string? pageName = PromptForPageName("New Horizontal Credits Crawl Page", $"Credits Crawl {_pages.Count + 1}");
            if (string.IsNullOrWhiteSpace(pageName)) return;
            var page = new CgPage
            {
                Name = pageName,
                PageType = "Crawl",
                RollerSpeedPxPerSec = 140,
                CrawlWidthPx = 3840,
                RollerLoop = true,
                Elements = new List<CgElement>
                {
                    new CgElement
                    {
                        Name = "Crawl BG Strip (Static)",
                        Kind = "Rect",
                        X = 0, Y = 940, W = 1920, H = 90,
                        FillHex = "#0F172A", GradientHex = "#1E293B",
                        BorderHex = "#38BDF8", BorderWidth = 2, CornerRadius = 0, Opacity = 0.92,
                        StayStaticOnRoller = true
                    },
                    new CgElement
                    {
                        Name = "Crawling Credits Text",
                        Kind = "Text",
                        X = 40, Y = 950, W = 3760, H = 70,
                        Text = "PRODUCED BY: Studio Broadcast Team   •   DIRECTED BY: Alex Rivera   •   TECHNICAL DIRECTOR: Sam Patel   •   CAMERAS: Priya Sharma, Rohan Kulkarni, Maya Nair   •   AUDIO: Vikram Joshi   •   THANK YOU FOR WATCHING",
                        FontFamily = "Segoe UI", FontSize = 36, Bold = true,
                        TextAlign = "Left", VerticalAlign = "Middle",
                        TextColorHex = "#FFFFFF", OutlineColorHex = "#000000", OutlineWidth = 1,
                        FillHex = "", DropShadow = true,
                        StayStaticOnRoller = false
                    },
                    new CgElement
                    {
                        Name = "Left Badge BG (Static)",
                        Kind = "Rect",
                        X = 0, Y = 940, W = 250, H = 90,
                        FillHex = "#0E7490", GradientHex = "#155E75",
                        CornerRadius = 0, Opacity = 1.0,
                        StayStaticOnRoller = true
                    },
                    new CgElement
                    {
                        Name = "Left Badge Label (Static)",
                        Kind = "Text",
                        X = 0, Y = 946, W = 250, H = 78,
                        Text = "CREDITS",
                        FontFamily = "Segoe UI", FontSize = 34, Bold = true,
                        TextAlign = "Center", VerticalAlign = "Middle",
                        TextColorHex = "#FFFFFF", FillHex = "", DropShadow = true,
                        StayStaticOnRoller = true
                    }
                }
            };
            _pages.Add(page);
            _pageIndex = _pages.Count - 1;
            _selectedIndices.Clear();
            _selectedElementIdx = 1;
            _selectedIndices.Add(_selectedElementIdx);
            RefreshPageDropdown();
            RefreshAll(true);
        }

        private void DuplicatePage()
        {
            var copy = CurrentPage.Clone();
            _pages.Add(copy);
            _pageIndex = _pages.Count - 1;
            _selectedElementIdx = copy.Elements.Count - 1;
            RefreshPageDropdown();
            RefreshAll(true);
        }

        private void DeletePage()
        {
            if (_pages.Count <= 1) return;
            _pages.RemoveAt(_pageIndex);
            _pageIndex = Math.Clamp(_pageIndex, 0, _pages.Count - 1);
            _selectedElementIdx = CurrentPage.Elements.Count - 1;
            RefreshPageDropdown();
            RefreshAll(true);
        }

        private void ImportSvgFile()
        {
            var ofd = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Import SVG (Figma / Illustrator)",
                Filter = "SVG Files (*.svg)|*.svg|All Files (*.*)|*.*"
            };
            if (ofd.ShowDialog(this) != true) return;
            try
            {
                var imported = LocalCgSvgImporter.ImportFile(ofd.FileName);
                if (imported.Count == 0)
                {
                    MessageBox.Show(this, "No editable shapes or text were found in this SVG file.", "Import SVG", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                int startIdx = CurrentPage.Elements.Count;
                CurrentPage.Elements.AddRange(imported);
                _selectedIndices.Clear();
                for (int i = startIdx; i < CurrentPage.Elements.Count; i++)
                    _selectedIndices.Add(i);
                _selectedElementIdx = CurrentPage.Elements.Count - 1;
                RefreshAll(true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not import SVG:\n{ex.Message}", "Import SVG", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ExportPng()
        {
            var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "PNG Image (*.png)|*.png", FileName = $"{CurrentPage.Name}.png" };
            if (dlg.ShowDialog(this) != true) return;
            using var bmp = LocalCgRenderer.RenderPage1080(CurrentPage);
            bmp.Save(dlg.FileName, ImageFormat.Png);
        }

        private void UpdateDesignerTitle()
        {
            string fileLabel = string.IsNullOrWhiteSpace(_currentShowFilePath)
                ? "Unsaved Show"
                : System.IO.Path.GetFileName(_currentShowFilePath);
            Title = $"Local CG Designer (1920×1080) — {fileLabel}";
        }

        private void NewShowFile()
        {
            var confirm = MessageBox.Show(
                this,
                "Start a new blank CG show file?\nAny unsaved changes to the current pages will be replaced.",
                "New CG Show File",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            _currentShowFilePath = null;
            _pages.Clear();
            _pages.Add(new CgPage { Name = "CG Page 1", AnimationType = "SlideLeft", AnimationDurationMs = 450 });
            _pageIndex = 0;
            _selectedIndices.Clear();
            _selectedElementIdx = -1;
            UpdateDesignerTitle();
            RefreshPageDropdown();
            RefreshAll(true);
        }

        private void SaveShowFile()
        {
            if (string.IsNullOrWhiteSpace(_currentShowFilePath))
            {
                SaveShowFileAs();
                return;
            }
            try
            {
                File.WriteAllText(_currentShowFilePath, JsonSerializer.Serialize(_pages, new JsonSerializerOptions { WriteIndented = true }));
                LocalCgStore.SavePages(_pages);
                UpdateDesignerTitle();
                MessageBox.Show(this, $"Saved all {_pages.Count} CG page(s) to:\n{_currentShowFilePath}", "Local CG Designer", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Failed to save file: {ex.Message}", "Local CG Designer", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void SaveShowFileAs()
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save CG Show As (All Pages)",
                Filter = "CG Show — All Pages (*.cgshow.json)|*.cgshow.json|JSON (*.json)|*.json",
                FileName = string.IsNullOrWhiteSpace(_currentShowFilePath)
                    ? $"LocalCG_Show_{DateTime.Now:yyyyMMdd_HHmm}.cgshow.json"
                    : System.IO.Path.GetFileName(_currentShowFilePath)
            };
            if (!string.IsNullOrWhiteSpace(_currentShowFilePath))
            {
                string? dir = System.IO.Path.GetDirectoryName(_currentShowFilePath);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;
            }
            if (dlg.ShowDialog(this) != true) return;
            _currentShowFilePath = dlg.FileName;
            File.WriteAllText(_currentShowFilePath, JsonSerializer.Serialize(_pages, new JsonSerializerOptions { WriteIndented = true }));
            LocalCgStore.SavePages(_pages);
            UpdateDesignerTitle();
            MessageBox.Show(this, $"Saved all {_pages.Count} CG page(s) to:\n{_currentShowFilePath}", "Local CG Designer", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void ImportJson()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Open CG Show (All Pages) or Import Single CG Page",
                Filter = "CG Files (*.cgshow.json;*.cg.json;*.json)|*.cgshow.json;*.cg.json;*.json|All Files (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                string raw = File.ReadAllText(dlg.FileName).Trim();
                if (raw.StartsWith("["))
                {
                    var loadedList = JsonSerializer.Deserialize<List<CgPage>>(raw);
                    if (loadedList == null || loadedList.Count == 0)
                    {
                        MessageBox.Show(this, "No CG pages found in this file.", "Local CG Designer");
                        return;
                    }

                    var choice = MessageBox.Show(
                        this,
                        $"Found {loadedList.Count} CG page(s) in file.\n\n• Click YES to replace all current pages with this saved show.\n• Click NO to append these pages to your current list.\n• Click CANCEL to abort.",
                        "Open CG Show",
                        MessageBoxButton.YesNoCancel,
                        MessageBoxImage.Question);

                    if (choice == MessageBoxResult.Cancel) return;
                    if (choice == MessageBoxResult.Yes)
                    {
                        _pages.Clear();
                        _pages.AddRange(loadedList);
                        _pageIndex = 0;
                        _currentShowFilePath = dlg.FileName;
                        UpdateDesignerTitle();
                    }
                    else
                    {
                        _pages.AddRange(loadedList);
                        _pageIndex = _pages.Count - loadedList.Count;
                    }
                    _selectedIndices.Clear();
                    _selectedElementIdx = CurrentPage.Elements.Count > 0 ? 0 : -1;
                    if (_selectedElementIdx >= 0) _selectedIndices.Add(_selectedElementIdx);
                    RefreshPageDropdown();
                    RefreshAll(true);
                    return;
                }

                var loaded = JsonSerializer.Deserialize<CgPage>(raw);
                if (loaded != null)
                {
                    _pages.Add(loaded);
                    _pageIndex = _pages.Count - 1;
                    _selectedIndices.Clear();
                    _selectedElementIdx = loaded.Elements.Count - 1;
                    if (_selectedElementIdx >= 0) _selectedIndices.Add(_selectedElementIdx);
                    RefreshPageDropdown();
                    RefreshAll(true);
                }
            }
            catch (Exception ex) { MessageBox.Show(this, $"Failed to load CG JSON: {ex.Message}", "Local CG Designer"); }
        }
    }
}
