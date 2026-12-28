using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace DecklinkSwitcher
{
    public readonly struct CgElementPose
    {
        public double X { get; init; }
        public double Y { get; init; }
        public double W { get; init; }
        public double H { get; init; }
        public double RotationDeg { get; init; }
        public double Opacity { get; init; }
    }

    /// <summary>
    /// Pure keyframe timeline evaluator for Local CG elements and pages.
    /// Completely inert when an element has no keyframes.
    /// </summary>
    public static class LocalCgTimeline
    {
        public static double EvaluateEasing(double t, string? easing)
        {
            t = Math.Clamp(t, 0.0, 1.0);
            return (easing ?? "EaseInOutCubic") switch
            {
                "Linear" => t,
                "EaseInCubic" => t * t * t,
                "EaseOutCubic" => 1.0 - Math.Pow(1.0 - t, 3.0),
                "EaseOutBack" => 1.0 + 2.70158 * Math.Pow(t - 1.0, 3.0) + 1.70158 * Math.Pow(t - 1.0, 2.0),
                "EaseOutBounce" => EaseOutBounce(t),
                _ => t < 0.5 ? 4.0 * t * t * t : 1.0 - Math.Pow(-2.0 * t + 2.0, 3.0) / 2.0 // EaseInOutCubic
            };
        }

        private static double EaseOutBounce(double x)
        {
            const double n1 = 7.5625, d1 = 2.75;
            if (x < 1.0 / d1) return n1 * x * x;
            if (x < 2.0 / d1) { x -= 1.5 / d1; return n1 * x * x + 0.75; }
            if (x < 2.5 / d1) { x -= 2.25 / d1; return n1 * x * x + 0.9375; }
            x -= 2.625 / d1;
            return n1 * x * x + 0.984375;
        }

        public static CgElementPose EvaluatePose(CgElement el, double timeMs)
        {
            var kfs = el.Keyframes;
            if (kfs == null || kfs.Count == 0)
            {
                return new CgElementPose
                {
                    X = el.X, Y = el.Y, W = el.W, H = el.H,
                    RotationDeg = el.RotationDeg, Opacity = el.Opacity
                };
            }

            if (kfs.Count == 1 || timeMs <= kfs[0].TimeMs)
            {
                var k = kfs[0];
                return new CgElementPose
                {
                    X = k.X, Y = k.Y, W = k.W, H = k.H,
                    RotationDeg = k.RotationDeg, Opacity = Math.Clamp(k.Opacity, 0.0, 1.0)
                };
            }

            var last = kfs[kfs.Count - 1];
            if (timeMs >= last.TimeMs)
            {
                return new CgElementPose
                {
                    X = last.X, Y = last.Y, W = last.W, H = last.H,
                    RotationDeg = last.RotationDeg, Opacity = Math.Clamp(last.Opacity, 0.0, 1.0)
                };
            }

            // Find segment k0 <= timeMs <= k1
            CgKeyframe k0 = kfs[0];
            CgKeyframe k1 = last;
            for (int i = 0; i < kfs.Count - 1; i++)
            {
                if (timeMs >= kfs[i].TimeMs && timeMs <= kfs[i + 1].TimeMs)
                {
                    k0 = kfs[i];
                    k1 = kfs[i + 1];
                    break;
                }
            }

            double span = Math.Max(1.0, k1.TimeMs - k0.TimeMs);
            double u = Math.Clamp((timeMs - k0.TimeMs) / span, 0.0, 1.0);
            double e = EvaluateEasing(u, k1.Easing);

            return new CgElementPose
            {
                X = k0.X + (k1.X - k0.X) * e,
                Y = k0.Y + (k1.Y - k0.Y) * e,
                W = Math.Max(8.0, k0.W + (k1.W - k0.W) * e),
                H = Math.Max(8.0, k0.H + (k1.H - k0.H) * e),
                RotationDeg = k0.RotationDeg + (k1.RotationDeg - k0.RotationDeg) * e,
                Opacity = Math.Clamp(k0.Opacity + (k1.Opacity - k0.Opacity) * e, 0.0, 1.0)
            };
        }

        public static CgKeyframe AddOrUpdateKeyframe(CgElement el, int timeMs, string? easing = null)
        {
            el.Keyframes ??= new List<CgKeyframe>();
            int snapped = Math.Max(0, (int)Math.Round(timeMs / 25.0) * 25);

            var existing = el.Keyframes.FirstOrDefault(k => Math.Abs(k.TimeMs - snapped) <= 25);
            if (existing != null)
            {
                existing.X = Math.Round(el.X, 1);
                existing.Y = Math.Round(el.Y, 1);
                existing.W = Math.Round(el.W, 1);
                existing.H = Math.Round(el.H, 1);
                existing.RotationDeg = Math.Round(el.RotationDeg, 1);
                existing.Opacity = Math.Round(Math.Clamp(el.Opacity, 0.0, 1.0), 3);
                if (!string.IsNullOrWhiteSpace(easing)) existing.Easing = easing;
                return existing;
            }

            var kf = new CgKeyframe
            {
                TimeMs = snapped,
                X = Math.Round(el.X, 1),
                Y = Math.Round(el.Y, 1),
                W = Math.Round(el.W, 1),
                H = Math.Round(el.H, 1),
                RotationDeg = Math.Round(el.RotationDeg, 1),
                Opacity = Math.Round(Math.Clamp(el.Opacity, 0.0, 1.0), 3),
                Easing = string.IsNullOrWhiteSpace(easing) ? "EaseInOutCubic" : easing
            };
            el.Keyframes.Add(kf);
            el.Keyframes.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
            return kf;
        }

        public static CgPage BuildEvaluatedPage(CgPage source, double timeMs)
        {
            var copy = source.Clone(source.Name);
            for (int i = 0; i < copy.Elements.Count; i++)
            {
                var el = copy.Elements[i];
                if (!el.HasKeyframes) continue;
                var pose = EvaluatePose(el, timeMs);
                el.X = pose.X;
                el.Y = pose.Y;
                el.W = pose.W;
                el.H = pose.H;
                el.RotationDeg = pose.RotationDeg;
                el.Opacity = pose.Opacity;
            }
            return copy;
        }

        /// <summary>
        /// Evaluates on-air timeline position in ms, supporting IN (0..HoldMs), HOLD, OUT (HoldMs..DurationMs), and Loop.
        /// </summary>
        public static (double TimeMs, double FadeMultiplier, bool Visible) EvaluateOnAirTime(
            bool targetOn,
            long animStartTicks,
            long nowTicks,
            int durationMs,
            int holdMs,
            bool loop,
            double lastInTimeMs)
        {
            int dur = Math.Max(250, durationMs);
            int hold = holdMs > 0 && holdMs < dur ? holdMs : 0;

            if (targetOn)
            {
                if (animStartTicks == 0)
                    return (hold > 0 ? hold : dur, 1.0, true);

                double elapsedMs = Math.Max(0.0, (nowTicks - animStartTicks) * 1000.0 / Stopwatch.Frequency);
                if (hold > 0)
                    return (Math.Min(elapsedMs, hold), 1.0, true);

                if (loop)
                    return (elapsedMs % dur, 1.0, true);

                return (Math.Min(elapsedMs, dur), 1.0, true);
            }
            else
            {
                if (animStartTicks == 0)
                    return (dur, 0.0, false);

                double offElapsedMs = Math.Max(0.0, (nowTicks - animStartTicks) * 1000.0 / Stopwatch.Frequency);
                if (hold > 0)
                {
                    double outSpan = Math.Max(150.0, dur - hold);
                    double tMs = hold + offElapsedMs;
                    if (tMs >= dur) return (dur, 0.0, false);
                    return (tMs, 1.0, true);
                }

                // No explicit hold point: quick 350ms smooth fade out from current pose
                double fade = 1.0 - Math.Clamp(offElapsedMs / 350.0, 0.0, 1.0);
                return (lastInTimeMs, fade, fade > 0.001);
            }
        }

        private static CgKeyframe Kf(int timeMs, CgElement el, double? x = null, double? y = null, double? op = null, string easing = "EaseOutCubic") => new()
        {
            TimeMs = timeMs,
            X = x ?? el.X,
            Y = y ?? el.Y,
            W = el.W,
            H = el.H,
            RotationDeg = el.RotationDeg,
            Opacity = op ?? el.Opacity,
            Easing = easing
        };

        /// <summary>
        /// Builds ready-to-air keyframed broadcast sample CG pages (IN → HOLD → OUT or Loop).
        /// Resting element geometry is placed at the HOLD pose so thumbnails & edit mode look clean.
        /// </summary>
        public static CgPage CreateSampleAnimatedPage(string templateKey, string pageName)
        {
            switch (templateKey)
            {
                case "LowerThird":
                {
                    var bg = new CgElement
                    {
                        Name = "LT Background Card", Kind = "Rect",
                        X = 96, Y = 852, W = 820, H = 132,
                        FillHex = "#0F172A", GradientHex = "#1E293B",
                        CornerRadius = 12, Opacity = 0.94, BorderHex = "#38BDF8", BorderWidth = 2, DropShadow = true
                    };
                    bg.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, bg, x: -780, op: 0.0, easing: "Linear"),
                        Kf(100, bg, x: -780, op: 0.0, easing: "Linear"),
                        Kf(600, bg, x: 96, op: 0.94, easing: "EaseOutCubic"),
                        Kf(1200, bg, x: 96, op: 0.94, easing: "Linear"),
                        Kf(1850, bg, x: -780, op: 0.0, easing: "EaseInCubic")
                    };

                    var accent = new CgElement
                    {
                        Name = "LT Accent Bar", Kind = "Rect",
                        X = 96, Y = 852, W = 14, H = 132,
                        FillHex = "#38BDF8", CornerRadius = 4, Opacity = 1.0
                    };
                    accent.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, accent, x: -80, op: 0.0, easing: "Linear"),
                        Kf(400, accent, x: 96, op: 1.0, easing: "EaseOutBack"),
                        Kf(1200, accent, x: 96, op: 1.0, easing: "Linear"),
                        Kf(1950, accent, x: -80, op: 0.0, easing: "EaseInCubic")
                    };

                    var nameTxt = new CgElement
                    {
                        Name = "Speaker Name", Kind = "Text",
                        X = 134, Y = 866, W = 750, H = 58,
                        Text = "ALEX RIVERA", FontFamily = "Segoe UI", FontSize = 44, Bold = true,
                        TextColorHex = "#FFFFFF", FillHex = "", Opacity = 1.0, DropShadow = true
                    };
                    nameTxt.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, nameTxt, x: 40, op: 0.0, easing: "Linear"),
                        Kf(250, nameTxt, x: 40, op: 0.0, easing: "Linear"),
                        Kf(750, nameTxt, x: 134, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1200, nameTxt, x: 134, op: 1.0, easing: "Linear"),
                        Kf(1700, nameTxt, x: 40, op: 0.0, easing: "EaseInCubic")
                    };

                    var roleTxt = new CgElement
                    {
                        Name = "Speaker Title", Kind = "Text",
                        X = 134, Y = 926, W = 750, H = 44,
                        Text = "Senior Broadcast Producer  •  Studio A", FontFamily = "Segoe UI", FontSize = 25, Bold = false,
                        TextColorHex = "#7DD3FC", FillHex = "", Opacity = 1.0
                    };
                    roleTxt.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, roleTxt, x: 40, op: 0.0, easing: "Linear"),
                        Kf(380, roleTxt, x: 40, op: 0.0, easing: "Linear"),
                        Kf(900, roleTxt, x: 134, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1200, roleTxt, x: 134, op: 1.0, easing: "Linear"),
                        Kf(1620, roleTxt, x: 40, op: 0.0, easing: "EaseInCubic")
                    };

                    return new CgPage
                    {
                        Name = pageName,
                        TimelineDurationMs = 2000,
                        TimelineHoldMs = 1200,
                        TimelineLoop = false,
                        Elements = new List<CgElement> { bg, accent, nameTxt, roleTxt }
                    };
                }

                case "LocationBand":
                {
                    var locBg = new CgElement
                    {
                        Name = "Location Ribbon", Kind = "Rect",
                        X = 202, Y = 58, W = 370, H = 54,
                        FillHex = "#0F172A", GradientHex = "#1E293B", CornerRadius = 8,
                        BorderHex = "#38BDF8", BorderWidth = 1.5, Opacity = 0.92, DropShadow = true
                    };
                    locBg.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, locBg, x: -380, op: 0.0, easing: "Linear"),
                        Kf(180, locBg, x: -240, op: 0.0, easing: "Linear"),
                        Kf(700, locBg, x: 202, op: 0.92, easing: "EaseOutCubic"),
                        Kf(1100, locBg, x: 202, op: 0.92, easing: "Linear"),
                        Kf(1700, locBg, x: -380, op: 0.0, easing: "EaseInCubic")
                    };

                    var locTxt = new CgElement
                    {
                        Name = "Location Text", Kind = "Text",
                        X = 216, Y = 64, W = 342, H = 42,
                        Text = "📍 NEW DELHI, INDIA", FontFamily = "Segoe UI", FontSize = 24, Bold = true,
                        TextColorHex = "#F8FAFC", FillHex = "", Opacity = 1.0
                    };
                    locTxt.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, locTxt, x: 140, op: 0.0, easing: "Linear"),
                        Kf(350, locTxt, x: 140, op: 0.0, easing: "Linear"),
                        Kf(820, locTxt, x: 216, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1100, locTxt, x: 216, op: 1.0, easing: "Linear"),
                        Kf(1550, locTxt, x: 140, op: 0.0, easing: "EaseInCubic")
                    };

                    var livePill = new CgElement
                    {
                        Name = "LIVE Pill", Kind = "Rect",
                        X = 72, Y = 58, W = 122, H = 54,
                        FillHex = "#DC2626", CornerRadius = 8, Opacity = 0.98, DropShadow = true
                    };
                    livePill.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, livePill, y: -70, op: 0.0, easing: "Linear"),
                        Kf(420, livePill, y: 58, op: 0.98, easing: "EaseOutBack"),
                        Kf(1100, livePill, y: 58, op: 0.98, easing: "Linear"),
                        Kf(1800, livePill, y: -70, op: 0.0, easing: "EaseInCubic")
                    };

                    var liveTxt = new CgElement
                    {
                        Name = "LIVE Label", Kind = "Text",
                        X = 72, Y = 64, W = 122, H = 42,
                        Text = "● LIVE", FontFamily = "Segoe UI", FontSize = 25, Bold = true,
                        TextAlign = "Center", TextColorHex = "#FFFFFF", FillHex = "", Opacity = 1.0
                    };
                    liveTxt.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, liveTxt, y: -64, op: 0.0, easing: "Linear"),
                        Kf(420, liveTxt, y: 64, op: 1.0, easing: "EaseOutBack"),
                        Kf(1100, liveTxt, y: 64, op: 1.0, easing: "Linear"),
                        Kf(1800, liveTxt, y: -64, op: 0.0, easing: "EaseInCubic")
                    };

                    return new CgPage
                    {
                        Name = pageName,
                        TimelineDurationMs = 1850,
                        TimelineHoldMs = 1100,
                        TimelineLoop = false,
                        Elements = new List<CgElement> { locBg, locTxt, livePill, liveTxt }
                    };
                }

                case "LiveCaption":
                {
                    var card = new CgElement
                    {
                        Name = "Caption Backdrop", Kind = "Rect",
                        X = 280, Y = 876, W = 1360, H = 126,
                        FillHex = "#0B1120", GradientHex = "#172033", CornerRadius = 14,
                        BorderHex = "#334155", BorderWidth = 1.5, Opacity = 0.90, DropShadow = true
                    };
                    card.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, card, y: 1060, op: 0.0, easing: "Linear"),
                        Kf(480, card, y: 876, op: 0.90, easing: "EaseOutCubic"),
                        Kf(1000, card, y: 876, op: 0.90, easing: "Linear"),
                        Kf(1600, card, y: 1060, op: 0.0, easing: "EaseInCubic")
                    };

                    var badge = new CgElement
                    {
                        Name = "Caption Badge", Kind = "Rect",
                        X = 310, Y = 852, W = 210, H = 36,
                        FillHex = "#0284C7", CornerRadius = 6, Opacity = 1.0
                    };
                    badge.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, badge, x: 220, op: 0.0, easing: "Linear"),
                        Kf(180, badge, x: 220, op: 0.0, easing: "Linear"),
                        Kf(600, badge, x: 310, op: 1.0, easing: "EaseOutBack"),
                        Kf(1000, badge, x: 310, op: 1.0, easing: "Linear"),
                        Kf(1500, badge, x: 220, op: 0.0, easing: "EaseInCubic")
                    };

                    var badgeTxt = new CgElement
                    {
                        Name = "Caption Tag", Kind = "Text",
                        X = 310, Y = 854, W = 210, H = 32,
                        Text = "LIVE CAPTION", FontFamily = "Segoe UI", FontSize = 19, Bold = true,
                        TextAlign = "Center", TextColorHex = "#FFFFFF", FillHex = "", Opacity = 1.0
                    };
                    badgeTxt.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, badgeTxt, x: 220, op: 0.0, easing: "Linear"),
                        Kf(180, badgeTxt, x: 220, op: 0.0, easing: "Linear"),
                        Kf(600, badgeTxt, x: 310, op: 1.0, easing: "EaseOutBack"),
                        Kf(1000, badgeTxt, x: 310, op: 1.0, easing: "Linear"),
                        Kf(1500, badgeTxt, x: 220, op: 0.0, easing: "EaseInCubic")
                    };

                    var captionTxt = new CgElement
                    {
                        Name = "Caption Body", Kind = "Text",
                        X = 314, Y = 898, W = 1292, H = 90,
                        Text = "Welcome to tonight's live broadcast — we are tracking breaking developments across the region.",
                        FontFamily = "Segoe UI", FontSize = 31, Bold = true,
                        TextAlign = "Center", TextColorHex = "#F8FAFC", FillHex = "", Opacity = 1.0
                    };
                    captionTxt.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, captionTxt, y: 940, op: 0.0, easing: "Linear"),
                        Kf(260, captionTxt, y: 940, op: 0.0, easing: "Linear"),
                        Kf(720, captionTxt, y: 898, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1000, captionTxt, y: 898, op: 1.0, easing: "Linear"),
                        Kf(1480, captionTxt, y: 940, op: 0.0, easing: "EaseInCubic")
                    };

                    return new CgPage
                    {
                        Name = pageName,
                        TimelineDurationMs = 1650,
                        TimelineHoldMs = 1000,
                        TimelineLoop = false,
                        Elements = new List<CgElement> { card, badge, badgeTxt, captionTxt }
                    };
                }

                case "BreakingNews":
                {
                    var bar = new CgElement
                    {
                        Name = "Headline Bar", Kind = "Rect",
                        X = 310, Y = 928, W = 1540, H = 86,
                        FillHex = "#0F172A", GradientHex = "#1E293B", CornerRadius = 8,
                        BorderHex = "#DC2626", BorderWidth = 2, Opacity = 0.95, DropShadow = true
                    };
                    bar.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, bar, x: 1940, op: 0.0, easing: "Linear"),
                        Kf(120, bar, x: 1940, op: 0.0, easing: "Linear"),
                        Kf(680, bar, x: 310, op: 0.95, easing: "EaseOutCubic"),
                        Kf(1100, bar, x: 310, op: 0.95, easing: "Linear"),
                        Kf(1750, bar, y: 1100, op: 0.0, easing: "EaseInCubic")
                    };

                    var tagBg = new CgElement
                    {
                        Name = "BREAKING Tag", Kind = "Rect",
                        X = 70, Y = 928, W = 248, H = 86,
                        FillHex = "#DC2626", GradientHex = "#991B1B", CornerRadius = 8,
                        Opacity = 1.0, DropShadow = true
                    };
                    tagBg.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, tagBg, x: -280, op: 0.0, easing: "Linear"),
                        Kf(450, tagBg, x: 70, op: 1.0, easing: "EaseOutBack"),
                        Kf(1100, tagBg, x: 70, op: 1.0, easing: "Linear"),
                        Kf(1750, tagBg, y: 1100, op: 0.0, easing: "EaseInCubic")
                    };

                    var tagTxt = new CgElement
                    {
                        Name = "BREAKING Label", Kind = "Text",
                        X = 70, Y = 944, W = 248, H = 54,
                        Text = "BREAKING", FontFamily = "Segoe UI", FontSize = 36, Bold = true,
                        TextAlign = "Center", TextColorHex = "#FFFFFF", FillHex = "", Opacity = 1.0
                    };
                    tagTxt.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, tagTxt, x: -280, op: 0.0, easing: "Linear"),
                        Kf(450, tagTxt, x: 70, op: 1.0, easing: "EaseOutBack"),
                        Kf(1100, tagTxt, x: 70, op: 1.0, easing: "Linear"),
                        Kf(1750, tagTxt, y: 1116, op: 0.0, easing: "EaseInCubic")
                    };

                    var headline = new CgElement
                    {
                        Name = "Breaking Headline", Kind = "Text",
                        X = 342, Y = 944, W = 1480, H = 54,
                        Text = "MAJOR ANNOUNCEMENT EXPECTED LIVE FROM SUMMIT FLOOR",
                        FontFamily = "Segoe UI", FontSize = 34, Bold = true,
                        TextColorHex = "#F8FAFC", FillHex = "", Opacity = 1.0
                    };
                    headline.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, headline, x: 460, op: 0.0, easing: "Linear"),
                        Kf(320, headline, x: 460, op: 0.0, easing: "Linear"),
                        Kf(840, headline, x: 342, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1100, headline, x: 342, op: 1.0, easing: "Linear"),
                        Kf(1700, headline, y: 1116, op: 0.0, easing: "EaseInCubic")
                    };

                    return new CgPage
                    {
                        Name = pageName,
                        TimelineDurationMs = 1800,
                        TimelineHoldMs = 1100,
                        TimelineLoop = false,
                        Elements = new List<CgElement> { bar, tagBg, tagTxt, headline }
                    };
                }

                case "LiveClockBug":
                {
                    var liveBg = new CgElement
                    {
                        Name = "LIVE Pill", Kind = "Rect",
                        X = 1584, Y = 54, W = 122, H = 52,
                        FillHex = "#DC2626", CornerRadius = 8, Opacity = 0.96, DropShadow = true
                    };
                    liveBg.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, liveBg, y: -70, op: 0.0, easing: "Linear"),
                        Kf(400, liveBg, y: 54, op: 0.96, easing: "EaseOutBack"),
                        Kf(1000, liveBg, y: 54, op: 0.96, easing: "Linear"),
                        Kf(1550, liveBg, y: -70, op: 0.0, easing: "EaseInCubic")
                    };

                    var liveTxt = new CgElement
                    {
                        Name = "LIVE Text", Kind = "Text",
                        X = 1584, Y = 59, W = 122, H = 42,
                        Text = "● LIVE", FontFamily = "Segoe UI", FontSize = 25, Bold = true,
                        TextAlign = "Center", TextColorHex = "#FFFFFF", FillHex = "", Opacity = 1.0
                    };
                    liveTxt.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, liveTxt, y: -65, op: 0.0, easing: "Linear"),
                        Kf(400, liveTxt, y: 59, op: 1.0, easing: "EaseOutBack"),
                        Kf(1000, liveTxt, y: 59, op: 1.0, easing: "Linear"),
                        Kf(1550, liveTxt, y: -65, op: 0.0, easing: "EaseInCubic")
                    };

                    var clkBg = new CgElement
                    {
                        Name = "Clock Pill", Kind = "Rect",
                        X = 1712, Y = 54, W = 148, H = 52,
                        FillHex = "#0F172A", CornerRadius = 8, BorderHex = "#475569", BorderWidth = 1.5,
                        Opacity = 0.92, DropShadow = true
                    };
                    clkBg.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, clkBg, x: 1940, op: 0.0, easing: "Linear"),
                        Kf(160, clkBg, x: 1940, op: 0.0, easing: "Linear"),
                        Kf(600, clkBg, x: 1712, op: 0.92, easing: "EaseOutCubic"),
                        Kf(1000, clkBg, x: 1712, op: 0.92, easing: "Linear"),
                        Kf(1550, clkBg, x: 1940, op: 0.0, easing: "EaseInCubic")
                    };

                    var clkTxt = new CgElement
                    {
                        Name = "Live Clock", Kind = "Clock",
                        X = 1712, Y = 59, W = 148, H = 42,
                        ClockFormat = "HH:mm:ss", FontFamily = "Consolas", FontSize = 24, Bold = true,
                        TextAlign = "Center", TextColorHex = "#E2E8F0", FillHex = "", Opacity = 1.0
                    };
                    clkTxt.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, clkTxt, x: 1940, op: 0.0, easing: "Linear"),
                        Kf(200, clkTxt, x: 1940, op: 0.0, easing: "Linear"),
                        Kf(640, clkTxt, x: 1712, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1000, clkTxt, x: 1712, op: 1.0, easing: "Linear"),
                        Kf(1550, clkTxt, x: 1940, op: 0.0, easing: "EaseInCubic")
                    };

                    return new CgPage
                    {
                        Name = pageName,
                        TimelineDurationMs = 1600,
                        TimelineHoldMs = 1000,
                        TimelineLoop = false,
                        Elements = new List<CgElement> { liveBg, liveTxt, clkBg, clkTxt }
                    };
                }

                default: // FloatingPromo (Looping)
                {
                    var card = new CgElement
                    {
                        Name = "Promo Pill", Kind = "Rect",
                        X = 1460, Y = 890, W = 390, H = 104,
                        FillHex = "#1E1B4B", GradientHex = "#312E81", CornerRadius = 14,
                        BorderHex = "#A78BFA", BorderWidth = 2, Opacity = 0.94, DropShadow = true
                    };
                    card.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, card, y: 890, op: 0.92, easing: "Linear"),
                        Kf(1800, card, y: 874, op: 1.0, easing: "EaseInOutCubic"),
                        Kf(3600, card, y: 890, op: 0.92, easing: "EaseInOutCubic")
                    };

                    var title = new CgElement
                    {
                        Name = "Promo Title", Kind = "Text",
                        X = 1480, Y = 902, W = 350, H = 42,
                        Text = "★ SUBSCRIBE & FOLLOW", FontFamily = "Segoe UI", FontSize = 24, Bold = true,
                        TextAlign = "Center", TextColorHex = "#FDE047", FillHex = "", Opacity = 1.0
                    };
                    title.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, title, y: 902, op: 0.94, easing: "Linear"),
                        Kf(1800, title, y: 886, op: 1.0, easing: "EaseInOutCubic"),
                        Kf(3600, title, y: 902, op: 0.94, easing: "EaseInOutCubic")
                    };

                    var sub = new CgElement
                    {
                        Name = "Promo Handle", Kind = "Text",
                        X = 1480, Y = 946, W = 350, H = 34,
                        Text = "@LiveStudioBroadcast", FontFamily = "Segoe UI", FontSize = 20, Bold = false,
                        TextAlign = "Center", TextColorHex = "#E0E7FF", FillHex = "", Opacity = 1.0
                    };
                    sub.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, sub, y: 946, op: 0.90, easing: "Linear"),
                        Kf(1800, sub, y: 930, op: 1.0, easing: "EaseInOutCubic"),
                        Kf(3600, sub, y: 946, op: 0.90, easing: "EaseInOutCubic")
                    };

                    return new CgPage
                    {
                        Name = pageName,
                        TimelineDurationMs = 3600,
                        TimelineHoldMs = 0,
                        TimelineLoop = true,
                        Elements = new List<CgElement> { card, title, sub }
                    };
                }
            }
        }
    }
}
