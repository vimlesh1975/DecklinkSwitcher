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
        public bool UpperCase { get; set; } = false;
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

        // Image & Freeform Polygon/SVG path vertices ("x0,y0;x1,y1;..." normalized 0..1)
        public string ImagePath { get; set; } = "";
        public string PathPoints { get; set; } = "";

        // Element Masking (vector shape clip or custom grayscale/alpha PNG mask)
        public static readonly string[] MaskShapeTypes =
        {
            "None", "Circle", "RoundedRect", "Slanted", "Triangle", "Star", "Diamond", "CustomPNG"
        };
        public string MaskShape { get; set; } = "None";
        public string MaskImagePath { get; set; } = "";
        public bool HasMask => !string.IsNullOrWhiteSpace(MaskShape) &&
                               !string.Equals(MaskShape, "None", StringComparison.OrdinalIgnoreCase);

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

        // Multi-Page step assignment: -1 = Shared (visible on all steps), 0..N-1 = specific step
        public int StepIndex { get; set; } = -1;

        // Optional keyframe timeline (empty = standard In/Out animation workflow untouched)
        public List<CgKeyframe> Keyframes { get; set; } = new();
        public bool HasKeyframes => Keyframes != null && Keyframes.Count > 0;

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
            c.Keyframes = Keyframes != null ? Keyframes.Select(k => k.Clone()).ToList() : new List<CgKeyframe>();
            return c;
        }
    }

    public sealed class CgKeyframe
    {
        public static readonly string[] AllPropKeys = { "Pos", "Size", "Rot", "Op" };

        public int TimeMs { get; set; } = 0;
        public double X { get; set; }
        public double Y { get; set; }
        public double W { get; set; }
        public double H { get; set; }
        public double RotationDeg { get; set; }
        public double Opacity { get; set; } = 1.0;
        public string Easing { get; set; } = "EaseInOutCubic";
        /// <summary>
        /// Null/empty = all properties ("Pos,Size,Rot,Op") for full backward compatibility.
        /// Comma-separated subset (e.g. "Op" or "Pos,Size") enables independent per-parameter timing.
        /// </summary>
        public string? Props { get; set; }

        public bool AffectsProp(string prop)
        {
            if (string.IsNullOrWhiteSpace(Props)) return true;
            ReadOnlySpan<char> span = Props.AsSpan();
            ReadOnlySpan<char> target = prop.AsSpan();
            while (span.Length > 0)
            {
                int comma = span.IndexOf(',');
                ReadOnlySpan<char> token = (comma >= 0 ? span.Slice(0, comma) : span).Trim();
                if (token.Equals(target, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (comma < 0) break;
                span = span.Slice(comma + 1);
            }
            return false;
        }

        public List<string> GetAffectedProps()
        {
            if (string.IsNullOrWhiteSpace(Props)) return new List<string>(AllPropKeys);
            return Props.Split(',').Select(p => p.Trim()).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        public void SetAffectedProps(IEnumerable<string> props)
        {
            var list = props.Select(p => p.Trim()).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (list.Count >= AllPropKeys.Length && AllPropKeys.All(k => list.Any(x => x.Equals(k, StringComparison.OrdinalIgnoreCase))))
                Props = null;
            else
                Props = string.Join(",", list);
        }

        public CgKeyframe Clone() => (CgKeyframe)MemberwiseClone();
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
        public string PageType { get; set; } = "Standard"; // "Standard", "Roller", "Crawl", "MultiPage"
        public int MultiPageStepCount { get; set; } = 3; // 2..10 steps when PageType == "MultiPage"
        public int ActiveStepIndex { get; set; } = 0; // 0-based active step when PageType == "MultiPage"
        public List<string> StepNames { get; set; } = new();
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
        public int TimelineDurationMs { get; set; } = 5000; // total timeline length in ms
        public int TimelineHoldMs { get; set; } = 0; // 0 = no hold; >0 = play 0..HoldMs on IN, HoldMs..Duration on OUT
        public int TimelineLoopStartMs { get; set; } = 0; // >0 & <HoldMs: play 0..LoopStartMs IN once, loop LoopStartMs..HoldMs while ON AIR, play HoldMs..End on OUT
        public bool TimelineLoop { get; set; } = false;
        public bool TimelineMotionBlur { get; set; } = true; // adaptive sub-frame motion blur for fast slides/wipes/keyframes
        public List<CgElement> Elements { get; set; } = new();

        public bool IsRoller => string.Equals(PageType, "Roller", StringComparison.OrdinalIgnoreCase);
        public bool IsCrawl => string.Equals(PageType, "Crawl", StringComparison.OrdinalIgnoreCase);
        public bool IsMultiPage => string.Equals(PageType, "MultiPage", StringComparison.OrdinalIgnoreCase);
        public bool IsScrollingPage => IsRoller || IsCrawl;
        public string GetStepLabel(int stepIdx)
        {
            if (StepNames != null && stepIdx >= 0 && stepIdx < StepNames.Count && !string.IsNullOrWhiteSpace(StepNames[stepIdx]))
                return StepNames[stepIdx];
            return $"Step {stepIdx + 1}";
        }
        public bool HasLiveClock => Elements.Any(e => e.Visible && (
            string.Equals(e.Kind, "Clock", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(e.Kind, "Timer", StringComparison.OrdinalIgnoreCase)));
        public bool HasPerElementAnimation => IsMultiPage || (!IsScrollingPage && Elements.Any(e => e.Visible && (
            (!string.IsNullOrWhiteSpace(e.AnimationType) && !string.Equals(e.AnimationType, "Page", StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrWhiteSpace(e.AnimationOutType) && !string.Equals(e.AnimationOutType, "Same", StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrWhiteSpace(e.EasingType) && !string.Equals(e.EasingType, "Page", StringComparison.OrdinalIgnoreCase))
            || e.AnimationDelayMs > 0
            || e.LoopIntervalSec > 0.1)));

        public bool HasAnimatedGif => Elements.Any(e =>
            e.Visible &&
            string.Equals(e.Kind, "Image", StringComparison.OrdinalIgnoreCase) &&
            LocalCgGifDecoder.IsAnimatedGif(LocalCgBrandKitStore.ResolveImage(LocalCgDataBinder.ResolveText(this, e.ImagePath ?? ""))));
        public bool HasFlareEffect => !IsScrollingPage && Elements.Any(e => e.Visible && e.HasFlare);
        public bool HasTimeline => !IsScrollingPage && Elements.Any(e => e.Visible && e.Keyframes != null && e.Keyframes.Count >= 2);

        public CgPage Clone(string? newName = null) => new()
        {
            Id = Guid.NewGuid().ToString("N").Substring(0, 8),
            Name = newName ?? (Name + " Copy"),
            PageType = PageType,
            MultiPageStepCount = MultiPageStepCount,
            ActiveStepIndex = ActiveStepIndex,
            StepNames = StepNames != null ? new List<string>(StepNames) : new List<string>(),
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
            TimelineDurationMs = TimelineDurationMs,
            TimelineHoldMs = TimelineHoldMs,
            TimelineLoopStartMs = TimelineLoopStartMs,
            TimelineLoop = TimelineLoop,
            TimelineMotionBlur = TimelineMotionBlur,
            Elements = Elements.Select(e => e.Clone()).ToList()
        };
    }

    public sealed class DecodedGif
    {
        public Bitmap[] Frames { get; init; } = Array.Empty<Bitmap>();
        public int[] DelaysMs { get; init; } = Array.Empty<int>();
        public int TotalDurationMs { get; init; }
        public bool IsDisposed { get; set; }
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
                // Remote URL download still in flight: do not cache null permanently
                if (isUrl && bytes == null) return null;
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

            static void DisposeGifSafely(DecodedGif gif)
            {
                lock (gif)
                {
                    if (gif.IsDisposed) return;
                    gif.IsDisposed = true;
                    foreach (var f in gif.Frames) { try { f.Dispose(); } catch { } }
                }
            }

            lock (_lock)
            {
                if (_cache.TryGetValue(resolvedPathOrUrl, out var old) && old.Gif != null)
                {
                    DisposeGifSafely(old.Gif);
                }
                else
                {
                    _order.Enqueue(resolvedPathOrUrl);
                    while (_order.Count > MaxCachedGifs)
                    {
                        string evict = _order.Dequeue();
                        if (_cache.TryGetValue(evict, out var ev) && ev.Gif != null)
                        {
                            DisposeGifSafely(ev.Gif);
                        }
                        _cache.Remove(evict);
                    }
                }
                _cache[resolvedPathOrUrl] = (stamp, decoded);
            }

            return decoded;
        }
    }

}
