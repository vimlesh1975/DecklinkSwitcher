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
    }
}
