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
        public const double MotionBlurShutterMs = 20.0; // 180-deg broadcast shutter at 25 fps
        public const double MotionBlurMinPx = 8.0;      // <8 px per shutter window = 1 sample (zero extra CPU)
        public const double MotionBlurFastPx = 28.0;    // >=28 px per shutter window = 5 samples, else 3 samples

        public static readonly double[] MotionBlurWeights3 = { 0.20, 0.32, 0.48 };
        public static readonly double[] MotionBlurWeights5 = { 0.08, 0.13, 0.19, 0.26, 0.34 };

        public static int GetMotionBlurSampleCount(in CgElementPose prev, in CgElementPose cur)
        {
            double dx = cur.X - prev.X;
            double dy = cur.Y - prev.Y;
            double dispPx = Math.Sqrt(dx * dx + dy * dy);
            double dw = cur.W - prev.W;
            double dh = cur.H - prev.H;
            double sizePx = Math.Sqrt(dw * dw + dh * dh);
            double rotDeg = Math.Abs(cur.RotationDeg - prev.RotationDeg);
            double metric = Math.Max(dispPx, Math.Max(sizePx * 0.6, rotDeg * 4.0));
            if (metric < MotionBlurMinPx) return 1;
            return metric >= MotionBlurFastPx ? 5 : 3;
        }

        public static int GetMotionBlurSampleCount(double dispPx)
        {
            if (dispPx < MotionBlurMinPx) return 1;
            return dispPx >= MotionBlurFastPx ? 5 : 3;
        }

        public static double[] GetMotionBlurWeights(int sampleCount) =>
            sampleCount >= 5 ? MotionBlurWeights5 : MotionBlurWeights3;

        /// <summary>
        /// Exact sequential over-compositing pass opacity so N overlapping samples preserve totalOpPercent.
        /// </summary>
        public static double ComputeMotionBlurPassOpacity(double totalOpPercent, double sampleWeight)
        {
            double a = Math.Clamp(totalOpPercent * 0.01, 0.0, 0.96);
            if (a <= 0.0001) return 0.0;
            double passA = 1.0 - Math.Pow(1.0 - a, sampleWeight);
            return Math.Clamp(passA * 100.0, 0.0, 100.0);
        }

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

        private static (double A, double B) EvalPairTrack(IReadOnlyList<CgKeyframe> kfs, string prop, double timeMs, double defA, double defB, Func<CgKeyframe, (double, double)> pick)
        {
            CgKeyframe? prev = null, next = null, first = null, last = null;
            for (int i = 0; i < kfs.Count; i++)
            {
                var k = kfs[i];
                if (!k.AffectsProp(prop)) continue;
                first ??= k;
                last = k;
                if (k.TimeMs <= timeMs) prev = k;
                if (next == null && k.TimeMs >= timeMs) next = k;
            }
            if (first == null) return (defA, defB);
            if (prev == null || timeMs <= first.TimeMs) return pick(first);
            if (next == null || timeMs >= last!.TimeMs) return pick(last!);
            if (prev == next) return pick(prev);

            double span = Math.Max(1.0, next.TimeMs - prev.TimeMs);
            double u = Math.Clamp((timeMs - prev.TimeMs) / span, 0.0, 1.0);
            double e = EvaluateEasing(u, next.Easing);
            var (a0, b0) = pick(prev);
            var (a1, b1) = pick(next);
            return (a0 + (a1 - a0) * e, b0 + (b1 - b0) * e);
        }

        private static double EvalScalarTrack(IReadOnlyList<CgKeyframe> kfs, string prop, double timeMs, double defVal, Func<CgKeyframe, double> pick)
        {
            CgKeyframe? prev = null, next = null, first = null, last = null;
            for (int i = 0; i < kfs.Count; i++)
            {
                var k = kfs[i];
                if (!k.AffectsProp(prop)) continue;
                first ??= k;
                last = k;
                if (k.TimeMs <= timeMs) prev = k;
                if (next == null && k.TimeMs >= timeMs) next = k;
            }
            if (first == null) return defVal;
            if (prev == null || timeMs <= first.TimeMs) return pick(first);
            if (next == null || timeMs >= last!.TimeMs) return pick(last!);
            if (prev == next) return pick(prev);

            double span = Math.Max(1.0, next.TimeMs - prev.TimeMs);
            double u = Math.Clamp((timeMs - prev.TimeMs) / span, 0.0, 1.0);
            double e = EvaluateEasing(u, next.Easing);
            double v0 = pick(prev);
            double v1 = pick(next);
            return v0 + (v1 - v0) * e;
        }

        public static CgElementPose EvaluatePose(CgElement el, double timeMs) =>
            EvaluatePose(el.Keyframes, el.X, el.Y, el.W, el.H, el.RotationDeg, el.Opacity, timeMs);

        public static CgElementPose EvaluatePose(
            IReadOnlyList<CgKeyframe>? kfs,
            double baseX, double baseY, double baseW, double baseH,
            double baseRotationDeg, double baseOpacity,
            double timeMs)
        {
            if (kfs == null || kfs.Count == 0)
            {
                return new CgElementPose
                {
                    X = baseX, Y = baseY, W = baseW, H = baseH,
                    RotationDeg = baseRotationDeg, Opacity = baseOpacity
                };
            }

            // Fast path when all keyframes are combined poses (no per-parameter overrides)
            bool hasPerProp = false;
            for (int i = 0; i < kfs.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(kfs[i].Props)) { hasPerProp = true; break; }
            }

            if (hasPerProp)
            {
                var (px, py) = EvalPairTrack(kfs, "Pos", timeMs, baseX, baseY, k => (k.X, k.Y));
                var (pw, ph) = EvalPairTrack(kfs, "Size", timeMs, baseW, baseH, k => (k.W, k.H));
                double rot = EvalScalarTrack(kfs, "Rot", timeMs, baseRotationDeg, k => k.RotationDeg);
                double op = EvalScalarTrack(kfs, "Op", timeMs, baseOpacity, k => k.Opacity);
                return new CgElementPose
                {
                    X = px, Y = py, W = Math.Max(8.0, pw), H = Math.Max(8.0, ph),
                    RotationDeg = rot, Opacity = Math.Clamp(op, 0.0, 1.0)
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

            var nearKfs = el.Keyframes.Where(k => Math.Abs(k.TimeMs - snapped) <= 25).ToList();
            CgKeyframe? fullExisting = nearKfs.FirstOrDefault(k => string.IsNullOrWhiteSpace(k.Props));

            // Update any existing keyframes (full or detached per-prop) at this timestamp
            var coveredProps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var existing in nearKfs)
            {
                existing.X = Math.Round(el.X, 1);
                existing.Y = Math.Round(el.Y, 1);
                existing.W = Math.Round(el.W, 1);
                existing.H = Math.Round(el.H, 1);
                existing.RotationDeg = Math.Round(el.RotationDeg, 1);
                existing.Opacity = Math.Round(Math.Clamp(el.Opacity, 0.0, 1.0), 3);
                if (!string.IsNullOrWhiteSpace(easing)) existing.Easing = easing;
                foreach (var p in existing.GetAffectedProps()) coveredProps.Add(p);
            }

            if (fullExisting != null) return fullExisting;
            if (coveredProps.Count >= CgKeyframe.AllPropKeys.Length && nearKfs.Count > 0)
                return nearKfs[0];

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
            if (coveredProps.Count > 0)
            {
                var remaining = CgKeyframe.AllPropKeys.Where(p => !coveredProps.Contains(p)).ToList();
                kf.SetAffectedProps(remaining);
            }
            el.Keyframes.Add(kf);
            el.Keyframes.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
            return kf;
        }

        public static CgKeyframe AddOrUpdatePropKeyframe(CgElement el, string prop, int timeMs, string? easing = null)
        {
            el.Keyframes ??= new List<CgKeyframe>();
            int snapped = Math.Max(0, (int)Math.Round(timeMs / 25.0) * 25);
            var pose = EvaluatePose(el, snapped);

            var existing = el.Keyframes.FirstOrDefault(k => Math.Abs(k.TimeMs - snapped) <= 25 && k.AffectsProp(prop));
            if (existing != null)
            {
                if (!string.IsNullOrWhiteSpace(easing)) existing.Easing = easing;
                return existing;
            }

            var kf = new CgKeyframe
            {
                TimeMs = snapped,
                Props = prop,
                X = Math.Round(pose.X, 1),
                Y = Math.Round(pose.Y, 1),
                W = Math.Round(Math.Max(8.0, pose.W), 1),
                H = Math.Round(Math.Max(8.0, pose.H), 1),
                RotationDeg = Math.Round(pose.RotationDeg, 1),
                Opacity = Math.Round(Math.Clamp(pose.Opacity, 0.0, 1.0), 3),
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
        /// Evaluates on-air timeline position in ms, supporting IN (0..LoopStartMs/HoldMs),
        /// optional Hold-Loop region (LoopStartMs..HoldMs), static HOLD, OUT (HoldMs..DurationMs), and full Loop.
        /// </summary>
        public static (double TimeMs, double FadeMultiplier, bool Visible) EvaluateOnAirTime(
            bool targetOn,
            long animStartTicks,
            long nowTicks,
            int durationMs,
            int holdMs,
            bool loop,
            double lastInTimeMs,
            int loopStartMs = 0)
        {
            int dur = Math.Max(250, durationMs);
            int hold = holdMs > 0 && holdMs < dur ? holdMs : 0;
            int loopStart = (hold > 0 && loopStartMs > 0 && loopStartMs < hold) ? loopStartMs : 0;

            if (targetOn)
            {
                if (animStartTicks == 0)
                    return (hold > 0 ? hold : dur, 1.0, true);

                double elapsedMs = Math.Max(0.0, (nowTicks - animStartTicks) * 1000.0 / Stopwatch.Frequency);
                if (hold > 0)
                {
                    if (loopStart > 0 && elapsedMs > loopStart)
                    {
                        double loopSpan = Math.Max(50.0, hold - loopStart);
                        return (loopStart + ((elapsedMs - loopStart) % loopSpan), 1.0, true);
                    }
                    return (Math.Min(elapsedMs, hold), 1.0, true);
                }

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

                case "DualGuestLT":
                {
                    var lBg = new CgElement
                    {
                        Name = "Left Guest Card", Kind = "Rect",
                        X = 76, Y = 876, W = 540, H = 108,
                        FillHex = "#0F172A", GradientHex = "#1E293B", CornerRadius = 10,
                        BorderHex = "#38BDF8", BorderWidth = 2, Opacity = 0.94, DropShadow = true
                    };
                    lBg.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, lBg, x: -580, op: 0.0, easing: "Linear"),
                        Kf(520, lBg, x: 76, op: 0.94, easing: "EaseOutCubic"),
                        Kf(1100, lBg, x: 76, op: 0.94, easing: "Linear"),
                        Kf(1750, lBg, x: -580, op: 0.0, easing: "EaseInCubic")
                    };

                    var lName = new CgElement
                    {
                        Name = "Left Guest Name", Kind = "Text",
                        X = 100, Y = 886, W = 492, H = 48,
                        Text = "DR. PRIYA SHARMA", FontFamily = "Segoe UI", FontSize = 34, Bold = true,
                        TextColorHex = "#FFFFFF", FillHex = "", Opacity = 1.0
                    };
                    lName.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, lName, x: -520, op: 0.0, easing: "Linear"),
                        Kf(160, lName, x: -520, op: 0.0, easing: "Linear"),
                        Kf(680, lName, x: 100, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1100, lName, x: 100, op: 1.0, easing: "Linear"),
                        Kf(1650, lName, x: -520, op: 0.0, easing: "EaseInCubic")
                    };

                    var lRole = new CgElement
                    {
                        Name = "Left Guest Role", Kind = "Text",
                        X = 100, Y = 936, W = 492, H = 36,
                        Text = "Chief Analyst  •  New Delhi", FontFamily = "Segoe UI", FontSize = 22, Bold = false,
                        TextColorHex = "#7DD3FC", FillHex = "", Opacity = 1.0
                    };
                    lRole.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, lRole, x: -520, op: 0.0, easing: "Linear"),
                        Kf(240, lRole, x: -520, op: 0.0, easing: "Linear"),
                        Kf(760, lRole, x: 100, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1100, lRole, x: 100, op: 1.0, easing: "Linear"),
                        Kf(1600, lRole, x: -520, op: 0.0, easing: "EaseInCubic")
                    };

                    var rBg = new CgElement
                    {
                        Name = "Right Guest Card", Kind = "Rect",
                        X = 1304, Y = 876, W = 540, H = 108,
                        FillHex = "#0F172A", GradientHex = "#1E293B", CornerRadius = 10,
                        BorderHex = "#F59E0B", BorderWidth = 2, Opacity = 0.94, DropShadow = true
                    };
                    rBg.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, rBg, x: 1960, op: 0.0, easing: "Linear"),
                        Kf(520, rBg, x: 1304, op: 0.94, easing: "EaseOutCubic"),
                        Kf(1100, rBg, x: 1304, op: 0.94, easing: "Linear"),
                        Kf(1750, rBg, x: 1960, op: 0.0, easing: "EaseInCubic")
                    };

                    var rName = new CgElement
                    {
                        Name = "Right Guest Name", Kind = "Text",
                        X = 1328, Y = 886, W = 492, H = 48,
                        Text = "ROHAN KULKARNI", FontFamily = "Segoe UI", FontSize = 34, Bold = true,
                        TextAlign = "Right", TextColorHex = "#FFFFFF", FillHex = "", Opacity = 1.0
                    };
                    rName.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, rName, x: 1980, op: 0.0, easing: "Linear"),
                        Kf(160, rName, x: 1980, op: 0.0, easing: "Linear"),
                        Kf(680, rName, x: 1328, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1100, rName, x: 1328, op: 1.0, easing: "Linear"),
                        Kf(1650, rName, x: 1980, op: 0.0, easing: "EaseInCubic")
                    };

                    var rRole = new CgElement
                    {
                        Name = "Right Guest Role", Kind = "Text",
                        X = 1328, Y = 936, W = 492, H = 36,
                        Text = "Technology Editor  •  Mumbai", FontFamily = "Segoe UI", FontSize = 22, Bold = false,
                        TextAlign = "Right", TextColorHex = "#FDE047", FillHex = "", Opacity = 1.0
                    };
                    rRole.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, rRole, x: 1980, op: 0.0, easing: "Linear"),
                        Kf(240, rRole, x: 1980, op: 0.0, easing: "Linear"),
                        Kf(760, rRole, x: 1328, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1100, rRole, x: 1328, op: 1.0, easing: "Linear"),
                        Kf(1600, rRole, x: 1980, op: 0.0, easing: "EaseInCubic")
                    };

                    return new CgPage
                    {
                        Name = pageName,
                        TimelineDurationMs = 1800,
                        TimelineHoldMs = 1100,
                        TimelineLoop = false,
                        Elements = new List<CgElement> { lBg, lName, lRole, rBg, rName, rRole }
                    };
                }

                case "ComingUpNext":
                {
                    var card = new CgElement
                    {
                        Name = "Up Next Card", Kind = "Rect",
                        X = 1260, Y = 864, W = 584, H = 124,
                        FillHex = "#0F172A", GradientHex = "#1E293B", CornerRadius = 12,
                        BorderHex = "#F59E0B", BorderWidth = 2, Opacity = 0.94, DropShadow = true
                    };
                    card.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, card, x: 1960, op: 0.0, easing: "Linear"),
                        Kf(520, card, x: 1260, op: 0.94, easing: "EaseOutCubic"),
                        Kf(1100, card, x: 1260, op: 0.94, easing: "Linear"),
                        Kf(1700, card, x: 1960, op: 0.0, easing: "EaseInCubic")
                    };

                    var tag = new CgElement
                    {
                        Name = "Up Next Pill", Kind = "Rect",
                        X = 1282, Y = 846, W = 216, H = 36,
                        FillHex = "#D97706", CornerRadius = 6, Opacity = 1.0
                    };
                    tag.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, tag, y: 800, op: 0.0, easing: "Linear"),
                        Kf(180, tag, y: 800, op: 0.0, easing: "Linear"),
                        Kf(600, tag, y: 846, op: 1.0, easing: "EaseOutBack"),
                        Kf(1100, tag, y: 846, op: 1.0, easing: "Linear"),
                        Kf(1620, tag, x: 1960, op: 0.0, easing: "EaseInCubic")
                    };

                    var tagTxt = new CgElement
                    {
                        Name = "Up Next Label", Kind = "Text",
                        X = 1282, Y = 848, W = 216, H = 32,
                        Text = "COMING UP NEXT", FontFamily = "Segoe UI", FontSize = 18, Bold = true,
                        TextAlign = "Center", TextColorHex = "#FFFFFF", FillHex = "", Opacity = 1.0
                    };
                    tagTxt.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, tagTxt, y: 802, op: 0.0, easing: "Linear"),
                        Kf(180, tagTxt, y: 802, op: 0.0, easing: "Linear"),
                        Kf(600, tagTxt, y: 848, op: 1.0, easing: "EaseOutBack"),
                        Kf(1100, tagTxt, y: 848, op: 1.0, easing: "Linear"),
                        Kf(1620, tagTxt, x: 1960, op: 0.0, easing: "EaseInCubic")
                    };

                    var body = new CgElement
                    {
                        Name = "Up Next Title", Kind = "Text",
                        X = 1286, Y = 894, W = 534, H = 78,
                        Text = "Exclusive Panel: Future of Live Broadcast Production",
                        FontFamily = "Segoe UI", FontSize = 26, Bold = true,
                        TextColorHex = "#F8FAFC", FillHex = "", Opacity = 1.0
                    };
                    body.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, body, x: 1420, op: 0.0, easing: "Linear"),
                        Kf(260, body, x: 1420, op: 0.0, easing: "Linear"),
                        Kf(740, body, x: 1286, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1100, body, x: 1286, op: 1.0, easing: "Linear"),
                        Kf(1650, body, x: 1960, op: 0.0, easing: "EaseInCubic")
                    };

                    return new CgPage
                    {
                        Name = pageName,
                        TimelineDurationMs = 1750,
                        TimelineHoldMs = 1100,
                        TimelineLoop = false,
                        Elements = new List<CgElement> { card, tag, tagTxt, body }
                    };
                }

                case "QuoteCard":
                {
                    var panel = new CgElement
                    {
                        Name = "Quote Panel", Kind = "Rect",
                        X = 1230, Y = 170, W = 610, H = 560,
                        FillHex = "#0B1120", GradientHex = "#1E293B", CornerRadius = 16,
                        BorderHex = "#38BDF8", BorderWidth = 2, Opacity = 0.94, DropShadow = true
                    };
                    panel.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, panel, x: 1960, op: 0.0, easing: "Linear"),
                        Kf(540, panel, x: 1230, op: 0.94, easing: "EaseOutCubic"),
                        Kf(1150, panel, x: 1230, op: 0.94, easing: "Linear"),
                        Kf(1800, panel, x: 1960, op: 0.0, easing: "EaseInCubic")
                    };

                    var qMark = new CgElement
                    {
                        Name = "Quote Mark", Kind = "Text",
                        X = 1264, Y = 186, W = 120, H = 100,
                        Text = "“", FontFamily = "Georgia", FontSize = 96, Bold = true,
                        TextColorHex = "#38BDF8", FillHex = "", Opacity = 0.9
                    };
                    qMark.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, qMark, y: 120, op: 0.0, easing: "Linear"),
                        Kf(200, qMark, y: 120, op: 0.0, easing: "Linear"),
                        Kf(640, qMark, y: 186, op: 0.9, easing: "EaseOutBack"),
                        Kf(1150, qMark, y: 186, op: 0.9, easing: "Linear"),
                        Kf(1700, qMark, x: 1960, op: 0.0, easing: "EaseInCubic")
                    };

                    var quoteTxt = new CgElement
                    {
                        Name = "Quote Text", Kind = "Text",
                        X = 1272, Y = 290, W = 526, H = 290,
                        Text = "Innovation in live storytelling begins when technology disappears and the story takes center stage.",
                        FontFamily = "Segoe UI", FontSize = 33, Bold = true,
                        TextColorHex = "#FFFFFF", FillHex = "", Opacity = 1.0
                    };
                    quoteTxt.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, quoteTxt, y: 340, op: 0.0, easing: "Linear"),
                        Kf(280, quoteTxt, y: 340, op: 0.0, easing: "Linear"),
                        Kf(780, quoteTxt, y: 290, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1150, quoteTxt, y: 290, op: 1.0, easing: "Linear"),
                        Kf(1720, quoteTxt, x: 1960, op: 0.0, easing: "EaseInCubic")
                    };

                    var author = new CgElement
                    {
                        Name = "Quote Author", Kind = "Text",
                        X = 1272, Y = 620, W = 526, H = 70,
                        Text = "— MAYA NAIR\nExecutive Director, Global Media",
                        FontFamily = "Segoe UI", FontSize = 23, Bold = false,
                        TextColorHex = "#7DD3FC", FillHex = "", Opacity = 1.0
                    };
                    author.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, author, y: 660, op: 0.0, easing: "Linear"),
                        Kf(400, author, y: 660, op: 0.0, easing: "Linear"),
                        Kf(880, author, y: 620, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1150, author, y: 620, op: 1.0, easing: "Linear"),
                        Kf(1720, author, x: 1960, op: 0.0, easing: "EaseInCubic")
                    };

                    return new CgPage
                    {
                        Name = pageName,
                        TimelineDurationMs = 1850,
                        TimelineHoldMs = 1150,
                        TimelineLoop = false,
                        Elements = new List<CgElement> { panel, qMark, quoteTxt, author }
                    };
                }

                case "SportsScorebug":
                {
                    var mainBg = new CgElement
                    {
                        Name = "Scorebug Bar", Kind = "Rect",
                        X = 72, Y = 54, W = 620, H = 64,
                        FillHex = "#0F172A", GradientHex = "#1E293B", CornerRadius = 10,
                        BorderHex = "#475569", BorderWidth = 1.5, Opacity = 0.95, DropShadow = true
                    };
                    mainBg.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, mainBg, y: -90, op: 0.0, easing: "Linear"),
                        Kf(480, mainBg, y: 54, op: 0.95, easing: "EaseOutBack"),
                        Kf(1100, mainBg, y: 54, op: 0.95, easing: "Linear"),
                        Kf(1700, mainBg, y: -90, op: 0.0, easing: "EaseInCubic")
                    };

                    var teamABadge = new CgElement
                    {
                        Name = "Team A Tab", Kind = "Rect",
                        X = 72, Y = 54, W = 132, H = 64,
                        FillHex = "#1D4ED8", CornerRadius = 8, Opacity = 1.0
                    };
                    teamABadge.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, teamABadge, x: -160, op: 0.0, easing: "Linear"),
                        Kf(120, teamABadge, x: -160, op: 0.0, easing: "Linear"),
                        Kf(560, teamABadge, x: 72, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1100, teamABadge, x: 72, op: 1.0, easing: "Linear"),
                        Kf(1700, teamABadge, y: -90, op: 0.0, easing: "EaseInCubic")
                    };

                    var teamATxt = new CgElement
                    {
                        Name = "Team A Name", Kind = "Text",
                        X = 72, Y = 66, W = 132, H = 40,
                        Text = "IND", FontFamily = "Segoe UI", FontSize = 30, Bold = true,
                        TextAlign = "Center", TextColorHex = "#FFFFFF", FillHex = "", Opacity = 1.0
                    };
                    teamATxt.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, teamATxt, x: -160, op: 0.0, easing: "Linear"),
                        Kf(120, teamATxt, x: -160, op: 0.0, easing: "Linear"),
                        Kf(560, teamATxt, x: 72, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1100, teamATxt, x: 72, op: 1.0, easing: "Linear"),
                        Kf(1700, teamATxt, y: -78, op: 0.0, easing: "EaseInCubic")
                    };

                    var scoreTxt = new CgElement
                    {
                        Name = "Score Readout", Kind = "Text",
                        X = 212, Y = 64, W = 152, H = 44,
                        Text = "2  -  1", FontFamily = "Consolas", FontSize = 34, Bold = true,
                        TextAlign = "Center", TextColorHex = "#FDE047", FillHex = "", Opacity = 1.0
                    };
                    scoreTxt.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, scoreTxt, y: -80, op: 0.0, easing: "Linear"),
                        Kf(220, scoreTxt, y: -80, op: 0.0, easing: "Linear"),
                        Kf(640, scoreTxt, y: 64, op: 1.0, easing: "EaseOutBack"),
                        Kf(1100, scoreTxt, y: 64, op: 1.0, easing: "Linear"),
                        Kf(1700, scoreTxt, y: -80, op: 0.0, easing: "EaseInCubic")
                    };

                    var teamBBadge = new CgElement
                    {
                        Name = "Team B Tab", Kind = "Rect",
                        X = 372, Y = 54, W = 132, H = 64,
                        FillHex = "#D97706", CornerRadius = 8, Opacity = 1.0
                    };
                    teamBBadge.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, teamBBadge, y: -90, op: 0.0, easing: "Linear"),
                        Kf(160, teamBBadge, y: -90, op: 0.0, easing: "Linear"),
                        Kf(580, teamBBadge, y: 54, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1100, teamBBadge, y: 54, op: 1.0, easing: "Linear"),
                        Kf(1700, teamBBadge, y: -90, op: 0.0, easing: "EaseInCubic")
                    };

                    var teamBTxt = new CgElement
                    {
                        Name = "Team B Name", Kind = "Text",
                        X = 372, Y = 66, W = 132, H = 40,
                        Text = "AUS", FontFamily = "Segoe UI", FontSize = 30, Bold = true,
                        TextAlign = "Center", TextColorHex = "#FFFFFF", FillHex = "", Opacity = 1.0
                    };
                    teamBTxt.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, teamBTxt, y: -78, op: 0.0, easing: "Linear"),
                        Kf(160, teamBTxt, y: -78, op: 0.0, easing: "Linear"),
                        Kf(580, teamBTxt, y: 66, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1100, teamBTxt, y: 66, op: 1.0, easing: "Linear"),
                        Kf(1700, teamBTxt, y: -78, op: 0.0, easing: "EaseInCubic")
                    };

                    var matchClk = new CgElement
                    {
                        Name = "Match Clock", Kind = "Text",
                        X = 514, Y = 66, W = 166, H = 40,
                        Text = "2ND  64:12", FontFamily = "Consolas", FontSize = 24, Bold = true,
                        TextAlign = "Center", TextColorHex = "#E2E8F0", FillHex = "", Opacity = 1.0
                    };
                    matchClk.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, matchClk, x: 640, op: 0.0, easing: "Linear"),
                        Kf(280, matchClk, x: 640, op: 0.0, easing: "Linear"),
                        Kf(720, matchClk, x: 514, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1100, matchClk, x: 514, op: 1.0, easing: "Linear"),
                        Kf(1700, matchClk, y: -78, op: 0.0, easing: "EaseInCubic")
                    };

                    return new CgPage
                    {
                        Name = pageName,
                        TimelineDurationMs = 1750,
                        TimelineHoldMs = 1100,
                        TimelineLoop = false,
                        Elements = new List<CgElement> { mainBg, teamABadge, teamATxt, scoreTxt, teamBBadge, teamBTxt, matchClk }
                    };
                }

                case "CountdownBanner":
                {
                    var card = new CgElement
                    {
                        Name = "Countdown Card", Kind = "Rect",
                        X = 560, Y = 842, W = 800, H = 148,
                        FillHex = "#0F172A", GradientHex = "#1E1B4B", CornerRadius = 16,
                        BorderHex = "#818CF8", BorderWidth = 2, Opacity = 0.94, DropShadow = true
                    };
                    card.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, card, y: 1100, op: 0.0, easing: "Linear"),
                        Kf(520, card, y: 842, op: 0.94, easing: "EaseOutBack"),
                        Kf(1100, card, y: 842, op: 0.94, easing: "Linear"),
                        Kf(1700, card, y: 1100, op: 0.0, easing: "EaseInCubic")
                    };

                    var lbl = new CgElement
                    {
                        Name = "Event Label", Kind = "Text",
                        X = 590, Y = 858, W = 740, H = 40,
                        Text = "LIVE KEYNOTE STARTS IN", FontFamily = "Segoe UI", FontSize = 24, Bold = true,
                        TextAlign = "Center", TextColorHex = "#A5B4FC", FillHex = "", Opacity = 1.0
                    };
                    lbl.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, lbl, y: 1116, op: 0.0, easing: "Linear"),
                        Kf(180, lbl, y: 920, op: 0.0, easing: "Linear"),
                        Kf(640, lbl, y: 858, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1100, lbl, y: 858, op: 1.0, easing: "Linear"),
                        Kf(1650, lbl, y: 1116, op: 0.0, easing: "EaseInCubic")
                    };

                    var tmr = new CgElement
                    {
                        Name = "Countdown Timer", Kind = "Timer",
                        X = 590, Y = 900, W = 740, H = 76,
                        TimerDurationSec = 300, TimerCountUp = false, TimerRunning = true,
                        FontFamily = "Consolas", FontSize = 62, Bold = true,
                        TextAlign = "Center", TextColorHex = "#FFFFFF", FillHex = "", Opacity = 1.0
                    };
                    tmr.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, tmr, y: 1140, op: 0.0, easing: "Linear"),
                        Kf(260, tmr, y: 960, op: 0.0, easing: "Linear"),
                        Kf(740, tmr, y: 900, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1100, tmr, y: 900, op: 1.0, easing: "Linear"),
                        Kf(1650, tmr, y: 1140, op: 0.0, easing: "EaseInCubic")
                    };

                    return new CgPage
                    {
                        Name = pageName,
                        TimelineDurationMs = 1750,
                        TimelineHoldMs = 1100,
                        TimelineLoop = false,
                        Elements = new List<CgElement> { card, lbl, tmr }
                    };
                }

                case "AwardReveal":
                {
                    var card = new CgElement
                    {
                        Name = "Award Card", Kind = "Rect",
                        X = 460, Y = 816, W = 1000, H = 172,
                        FillHex = "#1C1917", GradientHex = "#451A03", CornerRadius = 16,
                        BorderHex = "#F59E0B", BorderWidth = 3, Opacity = 0.96, DropShadow = true
                    };
                    card.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, card, y: 1120, op: 0.0, easing: "Linear"),
                        Kf(580, card, y: 816, op: 0.96, easing: "EaseOutBack"),
                        Kf(1200, card, y: 816, op: 0.96, easing: "Linear"),
                        Kf(1850, card, y: 1120, op: 0.0, easing: "EaseInCubic")
                    };

                    var badge = new CgElement
                    {
                        Name = "Award Ribbon", Kind = "Rect",
                        X = 780, Y = 792, W = 360, H = 44,
                        FillHex = "#F59E0B", CornerRadius = 22, Opacity = 1.0, DropShadow = true
                    };
                    badge.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, badge, y: 740, op: 0.0, easing: "Linear"),
                        Kf(220, badge, y: 740, op: 0.0, easing: "Linear"),
                        Kf(680, badge, y: 792, op: 1.0, easing: "EaseOutBounce"),
                        Kf(1200, badge, y: 792, op: 1.0, easing: "Linear"),
                        Kf(1800, badge, y: 1100, op: 0.0, easing: "EaseInCubic")
                    };

                    var badgeTxt = new CgElement
                    {
                        Name = "Award Category", Kind = "Text",
                        X = 780, Y = 796, W = 360, H = 36,
                        Text = "🏆  WINNER 2026", FontFamily = "Segoe UI", FontSize = 22, Bold = true,
                        TextAlign = "Center", TextColorHex = "#1C1917", FillHex = "", Opacity = 1.0
                    };
                    badgeTxt.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, badgeTxt, y: 744, op: 0.0, easing: "Linear"),
                        Kf(220, badgeTxt, y: 744, op: 0.0, easing: "Linear"),
                        Kf(680, badgeTxt, y: 796, op: 1.0, easing: "EaseOutBounce"),
                        Kf(1200, badgeTxt, y: 796, op: 1.0, easing: "Linear"),
                        Kf(1800, badgeTxt, y: 1104, op: 0.0, easing: "EaseInCubic")
                    };

                    var winner = new CgElement
                    {
                        Name = "Winner Name", Kind = "Text",
                        X = 490, Y = 852, W = 940, H = 64,
                        Text = "BEST LIVE BROADCAST PRODUCTION", FontFamily = "Segoe UI", FontSize = 42, Bold = true,
                        TextAlign = "Center", TextColorHex = "#FEF08A", FillHex = "", Opacity = 1.0, DropShadow = true
                    };
                    winner.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, winner, y: 900, op: 0.0, easing: "Linear"),
                        Kf(320, winner, y: 900, op: 0.0, easing: "Linear"),
                        Kf(820, winner, y: 852, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1200, winner, y: 852, op: 1.0, easing: "Linear"),
                        Kf(1780, winner, y: 1120, op: 0.0, easing: "EaseInCubic")
                    };

                    var sub = new CgElement
                    {
                        Name = "Winner Subtitle", Kind = "Text",
                        X = 490, Y = 924, W = 940, H = 44,
                        Text = "Studio Vision Team  •  Presented by Global Media Awards",
                        FontFamily = "Segoe UI", FontSize = 24, Bold = false,
                        TextAlign = "Center", TextColorHex = "#FDE68A", FillHex = "", Opacity = 1.0
                    };
                    sub.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, sub, y: 960, op: 0.0, easing: "Linear"),
                        Kf(420, sub, y: 960, op: 0.0, easing: "Linear"),
                        Kf(920, sub, y: 924, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1200, sub, y: 924, op: 1.0, easing: "Linear"),
                        Kf(1760, sub, y: 1140, op: 0.0, easing: "EaseInCubic")
                    };

                    return new CgPage
                    {
                        Name = pageName,
                        TimelineDurationMs = 1900,
                        TimelineHoldMs = 1200,
                        TimelineLoop = false,
                        Elements = new List<CgElement> { card, badge, badgeTxt, winner, sub }
                    };
                }

                case "SocialComment":
                {
                    var card = new CgElement
                    {
                        Name = "Comment Card", Kind = "Rect",
                        X = 80, Y = 770, W = 760, H = 200,
                        FillHex = "#0F172A", GradientHex = "#1E293B", CornerRadius = 16,
                        BorderHex = "#22C55E", BorderWidth = 2, Opacity = 0.94, DropShadow = true
                    };
                    card.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, card, x: -800, op: 0.0, easing: "Linear"),
                        Kf(520, card, x: 80, op: 0.94, easing: "EaseOutBack"),
                        Kf(1100, card, x: 80, op: 0.94, easing: "Linear"),
                        Kf(1700, card, x: -800, op: 0.0, easing: "EaseInCubic")
                    };

                    var handle = new CgElement
                    {
                        Name = "Viewer Handle", Kind = "Text",
                        X = 112, Y = 792, W = 690, H = 44,
                        Text = "💬  @ViewerLive  •  YouTube Chat", FontFamily = "Segoe UI", FontSize = 25, Bold = true,
                        TextColorHex = "#4ADE80", FillHex = "", Opacity = 1.0
                    };
                    handle.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, handle, x: -720, op: 0.0, easing: "Linear"),
                        Kf(180, handle, x: -720, op: 0.0, easing: "Linear"),
                        Kf(680, handle, x: 112, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1100, handle, x: 112, op: 1.0, easing: "Linear"),
                        Kf(1640, handle, x: -720, op: 0.0, easing: "EaseInCubic")
                    };

                    var msg = new CgElement
                    {
                        Name = "Viewer Message", Kind = "Text",
                        X = 112, Y = 844, W = 696, H = 108,
                        Text = "“Amazing coverage tonight! Can you ask the guest what's coming next in 2026?”",
                        FontFamily = "Segoe UI", FontSize = 28, Bold = false,
                        TextColorHex = "#F8FAFC", FillHex = "", Opacity = 1.0
                    };
                    msg.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, msg, y: 880, op: 0.0, easing: "Linear"),
                        Kf(300, msg, y: 880, op: 0.0, easing: "Linear"),
                        Kf(780, msg, y: 844, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1100, msg, y: 844, op: 1.0, easing: "Linear"),
                        Kf(1620, msg, x: -720, op: 0.0, easing: "EaseInCubic")
                    };

                    return new CgPage
                    {
                        Name = pageName,
                        TimelineDurationMs = 1750,
                        TimelineHoldMs = 1100,
                        TimelineLoop = false,
                        Elements = new List<CgElement> { card, handle, msg }
                    };
                }

                case "LivePoll":
                {
                    var card = new CgElement
                    {
                        Name = "Poll Card", Kind = "Rect",
                        X = 1320, Y = 580, W = 520, H = 310,
                        FillHex = "#0F172A", GradientHex = "#1E293B", CornerRadius = 14,
                        BorderHex = "#38BDF8", BorderWidth = 2, Opacity = 0.94, DropShadow = true
                    };
                    card.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, card, x: 1960, op: 0.0, easing: "Linear"),
                        Kf(520, card, x: 1320, op: 0.94, easing: "EaseOutCubic"),
                        Kf(1200, card, x: 1320, op: 0.94, easing: "Linear"),
                        Kf(1800, card, x: 1960, op: 0.0, easing: "EaseInCubic")
                    };

                    var title = new CgElement
                    {
                        Name = "Poll Question", Kind = "Text",
                        X = 1348, Y = 602, W = 464, H = 74,
                        Text = "📊 LIVE AUDIENCE POLL\nWill AI transform live TV?",
                        FontFamily = "Segoe UI", FontSize = 24, Bold = true,
                        TextColorHex = "#FFFFFF", FillHex = "", Opacity = 1.0
                    };
                    title.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, title, x: 1980, op: 0.0, easing: "Linear"),
                        Kf(180, title, x: 1980, op: 0.0, easing: "Linear"),
                        Kf(660, title, x: 1348, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1200, title, x: 1348, op: 1.0, easing: "Linear"),
                        Kf(1750, title, x: 1980, op: 0.0, easing: "EaseInCubic")
                    };

                    var optA = new CgElement
                    {
                        Name = "Option A Bar", Kind = "Rect",
                        X = 1348, Y = 700, W = 350, H = 48,
                        FillHex = "#0284C7", CornerRadius = 8, Opacity = 0.95
                    };
                    optA.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, optA, x: 1960, op: 0.0, easing: "Linear"),
                        Kf(280, optA, x: 1960, op: 0.0, easing: "Linear"),
                        Kf(780, optA, x: 1348, op: 0.95, easing: "EaseOutBack"),
                        Kf(1200, optA, x: 1348, op: 0.95, easing: "Linear"),
                        Kf(1750, optA, x: 1960, op: 0.0, easing: "EaseInCubic")
                    };

                    var optATxt = new CgElement
                    {
                        Name = "Option A Label", Kind = "Text",
                        X = 1362, Y = 708, W = 440, H = 34,
                        Text = "YES — 74%", FontFamily = "Segoe UI", FontSize = 23, Bold = true,
                        TextColorHex = "#FFFFFF", FillHex = "", Opacity = 1.0
                    };
                    optATxt.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, optATxt, x: 1980, op: 0.0, easing: "Linear"),
                        Kf(320, optATxt, x: 1980, op: 0.0, easing: "Linear"),
                        Kf(820, optATxt, x: 1362, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1200, optATxt, x: 1362, op: 1.0, easing: "Linear"),
                        Kf(1750, optATxt, x: 1980, op: 0.0, easing: "EaseInCubic")
                    };

                    var optB = new CgElement
                    {
                        Name = "Option B Bar", Kind = "Rect",
                        X = 1348, Y = 772, W = 180, H = 48,
                        FillHex = "#475569", CornerRadius = 8, Opacity = 0.95
                    };
                    optB.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, optB, x: 1960, op: 0.0, easing: "Linear"),
                        Kf(380, optB, x: 1960, op: 0.0, easing: "Linear"),
                        Kf(880, optB, x: 1348, op: 0.95, easing: "EaseOutBack"),
                        Kf(1200, optB, x: 1348, op: 0.95, easing: "Linear"),
                        Kf(1750, optB, x: 1960, op: 0.0, easing: "EaseInCubic")
                    };

                    var optBTxt = new CgElement
                    {
                        Name = "Option B Label", Kind = "Text",
                        X = 1362, Y = 780, W = 440, H = 34,
                        Text = "NO — 26%", FontFamily = "Segoe UI", FontSize = 23, Bold = true,
                        TextColorHex = "#E2E8F0", FillHex = "", Opacity = 1.0
                    };
                    optBTxt.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, optBTxt, x: 1980, op: 0.0, easing: "Linear"),
                        Kf(420, optBTxt, x: 1980, op: 0.0, easing: "Linear"),
                        Kf(920, optBTxt, x: 1362, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1200, optBTxt, x: 1362, op: 1.0, easing: "Linear"),
                        Kf(1750, optBTxt, x: 1980, op: 0.0, easing: "EaseInCubic")
                    };

                    var votes = new CgElement
                    {
                        Name = "Poll Footer", Kind = "Text",
                        X = 1348, Y = 838, W = 464, H = 32,
                        Text = "12,480 votes  •  Vote in live chat!", FontFamily = "Segoe UI", FontSize = 18, Bold = false,
                        TextColorHex = "#94A3B8", FillHex = "", Opacity = 1.0
                    };
                    votes.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, votes, op: 0.0, easing: "Linear"),
                        Kf(520, votes, op: 0.0, easing: "Linear"),
                        Kf(960, votes, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1200, votes, op: 1.0, easing: "Linear"),
                        Kf(1720, votes, x: 1960, op: 0.0, easing: "EaseInCubic")
                    };

                    return new CgPage
                    {
                        Name = pageName,
                        TimelineDurationMs = 1850,
                        TimelineHoldMs = 1200,
                        TimelineLoop = false,
                        Elements = new List<CgElement> { card, title, optA, optATxt, optB, optBTxt, votes }
                    };
                }

                case "SubscribeBar":
                {
                    var pill = new CgElement
                    {
                        Name = "Subscribe Pill", Kind = "Rect",
                        X = 630, Y = 918, W = 660, H = 78,
                        FillHex = "#0F172A", GradientHex = "#1E293B", CornerRadius = 39,
                        BorderHex = "#EF4444", BorderWidth = 2, Opacity = 0.96, DropShadow = true
                    };
                    pill.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, pill, y: 1100, op: 0.0, easing: "Linear"),
                        Kf(520, pill, y: 918, op: 0.96, easing: "EaseOutBack"),
                        Kf(1100, pill, y: 918, op: 0.96, easing: "Linear"),
                        Kf(1700, pill, y: 1100, op: 0.0, easing: "EaseInCubic")
                    };

                    var btnBg = new CgElement
                    {
                        Name = "Red Subscribe Btn", Kind = "Rect",
                        X = 648, Y = 930, W = 216, H = 54,
                        FillHex = "#DC2626", CornerRadius = 27, Opacity = 1.0
                    };
                    btnBg.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, btnBg, y: 1112, op: 0.0, easing: "Linear"),
                        Kf(140, btnBg, y: 1020, op: 0.0, easing: "Linear"),
                        Kf(600, btnBg, y: 930, op: 1.0, easing: "EaseOutBounce"),
                        Kf(1100, btnBg, y: 930, op: 1.0, easing: "Linear"),
                        Kf(1680, btnBg, y: 1112, op: 0.0, easing: "EaseInCubic")
                    };

                    var btnTxt = new CgElement
                    {
                        Name = "Subscribe Label", Kind = "Text",
                        X = 648, Y = 939, W = 216, H = 36,
                        Text = "▶ SUBSCRIBE", FontFamily = "Segoe UI", FontSize = 23, Bold = true,
                        TextAlign = "Center", TextColorHex = "#FFFFFF", FillHex = "", Opacity = 1.0
                    };
                    btnTxt.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, btnTxt, y: 1120, op: 0.0, easing: "Linear"),
                        Kf(140, btnTxt, y: 1028, op: 0.0, easing: "Linear"),
                        Kf(600, btnTxt, y: 939, op: 1.0, easing: "EaseOutBounce"),
                        Kf(1100, btnTxt, y: 939, op: 1.0, easing: "Linear"),
                        Kf(1680, btnTxt, y: 1120, op: 0.0, easing: "EaseInCubic")
                    };

                    var cta = new CgElement
                    {
                        Name = "Bell CTA Text", Kind = "Text",
                        X = 882, Y = 938, W = 388, H = 40,
                        Text = "🔔  Tap the bell for live alerts!", FontFamily = "Segoe UI", FontSize = 24, Bold = true,
                        TextColorHex = "#F8FAFC", FillHex = "", Opacity = 1.0
                    };
                    cta.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, cta, x: 960, op: 0.0, easing: "Linear"),
                        Kf(280, cta, x: 960, op: 0.0, easing: "Linear"),
                        Kf(740, cta, x: 882, op: 1.0, easing: "EaseOutCubic"),
                        Kf(1100, cta, x: 882, op: 1.0, easing: "Linear"),
                        Kf(1660, cta, y: 1120, op: 0.0, easing: "EaseInCubic")
                    };

                    return new CgPage
                    {
                        Name = pageName,
                        TimelineDurationMs = 1750,
                        TimelineHoldMs = 1100,
                        TimelineLoop = false,
                        Elements = new List<CgElement> { pill, btnBg, btnTxt, cta }
                    };
                }

                case "SponsorBug":
                {
                    var card = new CgElement
                    {
                        Name = "Sponsor Card", Kind = "Rect",
                        X = 72, Y = 924, W = 330, H = 82,
                        FillHex = "#0F172A", GradientHex = "#1E293B", CornerRadius = 12,
                        BorderHex = "#38BDF8", BorderWidth = 1.5, Opacity = 0.90, DropShadow = true
                    };
                    card.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, card, y: 924, op: 0.86, easing: "Linear"),
                        Kf(2000, card, y: 916, op: 0.98, easing: "EaseInOutCubic"),
                        Kf(4000, card, y: 924, op: 0.86, easing: "EaseInOutCubic")
                    };

                    var topLbl = new CgElement
                    {
                        Name = "Presented By", Kind = "Text",
                        X = 90, Y = 932, W = 294, H = 26,
                        Text = "PRESENTED BY", FontFamily = "Segoe UI", FontSize = 14, Bold = true,
                        TextAlign = "Center", TextColorHex = "#7DD3FC", FillHex = "", Opacity = 0.95
                    };
                    topLbl.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, topLbl, y: 932, op: 0.85, easing: "Linear"),
                        Kf(2000, topLbl, y: 924, op: 1.0, easing: "EaseInOutCubic"),
                        Kf(4000, topLbl, y: 932, op: 0.85, easing: "EaseInOutCubic")
                    };

                    var brand = new CgElement
                    {
                        Name = "Sponsor Name", Kind = "Text",
                        X = 90, Y = 956, W = 294, H = 40,
                        Text = "ACME BROADCAST", FontFamily = "Segoe UI", FontSize = 25, Bold = true,
                        TextAlign = "Center", TextColorHex = "#FFFFFF", FillHex = "", Opacity = 1.0
                    };
                    brand.Keyframes = new List<CgKeyframe>
                    {
                        Kf(0, brand, y: 956, op: 0.90, easing: "Linear"),
                        Kf(2000, brand, y: 948, op: 1.0, easing: "EaseInOutCubic"),
                        Kf(4000, brand, y: 956, op: 0.90, easing: "EaseInOutCubic")
                    };

                    return new CgPage
                    {
                        Name = pageName,
                        TimelineDurationMs = 4000,
                        TimelineHoldMs = 0,
                        TimelineLoop = true,
                        Elements = new List<CgElement> { card, topLbl, brand }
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
