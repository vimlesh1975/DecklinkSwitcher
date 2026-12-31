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

        public static bool IsElementVisibleForActiveStep(CgPage page, CgElement el)
        {
            if (page == null || !page.IsMultiPage) return true;
            if (el.StepIndex < 0) return true;
            int stepCount = Math.Clamp(page.MultiPageStepCount, 2, 10);
            int active = Math.Clamp(page.ActiveStepIndex, 0, stepCount - 1);
            return el.StepIndex == active;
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
                if (!IsElementVisibleForActiveStep(page, el)) continue;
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
            if (el.UpperCase && !string.IsNullOrEmpty(content))
                content = content.ToUpperInvariant();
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
            int ox, oy, bw, bh;
            if (el.HasKeyframes)
            {
                ox = ((int)Math.Floor(bounds.X) - pad) & ~1;
                oy = (int)Math.Floor(bounds.Y) - pad;
                int right = (int)Math.Ceiling(bounds.Right) + pad;
                int bottom = (int)Math.Ceiling(bounds.Bottom) + pad;
                bw = Math.Clamp((right - ox + 1) & ~1, 4, 1920);
                bh = Math.Clamp(bottom - oy, 4, 1080);
            }
            else
            {
                ox = Math.Clamp((int)Math.Floor(bounds.X) - pad, 0, 1916);
                oy = Math.Clamp((int)Math.Floor(bounds.Y) - pad, 0, 1076);
                ox &= ~1; // keep even for UYVY chroma alignment
                int right = Math.Clamp((int)Math.Ceiling(bounds.Right) + pad, ox + 4, 1920);
                int bottom = Math.Clamp((int)Math.Ceiling(bounds.Bottom) + pad, oy + 4, 1080);
                bw = Math.Max(4, (right - ox) & ~1);
                bh = Math.Max(4, bottom - oy);
            }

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

        private static GraphicsPath? BuildMaskShapePath(string maskShape, RectangleF rect, double cornerRadius)
        {
            if (string.IsNullOrWhiteSpace(maskShape) ||
                string.Equals(maskShape, "None", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(maskShape, "CustomPNG", StringComparison.OrdinalIgnoreCase))
                return null;

            float x = rect.X, y = rect.Y, w = rect.Width, h = rect.Height;
            var path = new GraphicsPath();
            switch (maskShape)
            {
                case "Circle":
                    path.AddEllipse(rect);
                    return path;
                case "RoundedRect":
                {
                    float r = (float)Math.Clamp(cornerRadius > 0 ? cornerRadius : Math.Min(w, h) * 0.16f, 2f, Math.Min(w, h) * 0.5f);
                    path.Dispose();
                    return BuildRoundedRectPath(rect, r);
                }
                case "Slanted":
                {
                    float slant = Math.Min(w * 0.14f, h * 0.35f);
                    path.AddPolygon(new[]
                    {
                        new PointF(x + slant, y),
                        new PointF(x + w, y),
                        new PointF(x + w - slant, y + h),
                        new PointF(x, y + h)
                    });
                    return path;
                }
                case "Triangle":
                    path.AddPolygon(new[]
                    {
                        new PointF(x + w * 0.5f, y),
                        new PointF(x + w, y + h),
                        new PointF(x, y + h)
                    });
                    return path;
                case "Diamond":
                    path.AddPolygon(new[]
                    {
                        new PointF(x + w * 0.5f, y),
                        new PointF(x + w, y + h * 0.5f),
                        new PointF(x + w * 0.5f, y + h),
                        new PointF(x, y + h * 0.5f)
                    });
                    return path;
                case "Star":
                {
                    var pts = new PointF[10];
                    float cxS = x + w * 0.5f, cyS = y + h * 0.5f;
                    float rxO = w * 0.5f, ryO = h * 0.5f;
                    float rxI = rxO * 0.42f, ryI = ryO * 0.42f;
                    for (int i = 0; i < 10; i++)
                    {
                        double ang = -Math.PI * 0.5 + i * Math.PI / 5.0;
                        float rx = (i % 2 == 0) ? rxO : rxI;
                        float ry = (i % 2 == 0) ? ryO : ryI;
                        pts[i] = new PointF(cxS + (float)(Math.Cos(ang) * rx), cyS + (float)(Math.Sin(ang) * ry));
                    }
                    path.AddPolygon(pts);
                    return path;
                }
                default:
                    path.Dispose();
                    return null;
            }
        }

        private static readonly object _cgMaskCacheLock = new();
        private static readonly Dictionary<string, (long Stamp, byte[] Alpha, int W, int H)> _cgMaskPngCache = new(StringComparer.OrdinalIgnoreCase);

        private static byte[]? LoadMaskAlpha(string maskPath, int w, int h)
        {
            if (string.IsNullOrWhiteSpace(maskPath) || !File.Exists(maskPath) || w < 2 || h < 2) return null;
            long stamp;
            try { stamp = File.GetLastWriteTimeUtc(maskPath).Ticks; } catch { return null; }
            string key = $"{maskPath}|{w}x{h}";
            lock (_cgMaskCacheLock)
            {
                if (_cgMaskPngCache.TryGetValue(key, out var hit) && hit.Stamp == stamp)
                    return hit.Alpha;
            }
            try
            {
                byte[] raw = File.ReadAllBytes(maskPath);
                using var ms = new MemoryStream(raw);
                using var src = new Bitmap(ms);
                using var scaled = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (var sg = Graphics.FromImage(scaled))
                {
                    sg.Clear(System.Drawing.Color.Transparent);
                    sg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    sg.DrawImage(src, 0, 0, w, h);
                }
                var alpha = new byte[w * h];
                var bd = scaled.LockBits(new System.Drawing.Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                try
                {
                    unsafe
                    {
                        byte* p = (byte*)bd.Scan0;
                        // Detect if mask has meaningful transparency or is an opaque grayscale B&W mask
                        bool hasTransparency = false;
                        for (int y = 0; y < h && !hasTransparency; y += Math.Max(1, h / 16))
                        {
                            byte* row = p + y * bd.Stride;
                            for (int x = 0; x < w; x += Math.Max(1, w / 16))
                            {
                                if (row[x * 4 + 3] < 250) { hasTransparency = true; break; }
                            }
                        }
                        for (int y = 0; y < h; y++)
                        {
                            byte* row = p + y * bd.Stride;
                            int dstOff = y * w;
                            for (int x = 0; x < w; x++)
                            {
                                byte a = row[x * 4 + 3];
                                if (hasTransparency)
                                {
                                    alpha[dstOff + x] = a;
                                }
                                else
                                {
                                    // Opaque grayscale mask: white (255) = visible, black (0) = hidden
                                    int lum = (row[x * 4 + 2] * 77 + row[x * 4 + 1] * 150 + row[x * 4] * 29) >> 8;
                                    alpha[dstOff + x] = (byte)Math.Clamp(lum, 0, 255);
                                }
                            }
                        }
                    }
                }
                finally { scaled.UnlockBits(bd); }

                lock (_cgMaskCacheLock)
                {
                    if (_cgMaskPngCache.Count > 24) _cgMaskPngCache.Clear();
                    _cgMaskPngCache[key] = (stamp, alpha, w, h);
                }
                return alpha;
            }
            catch { return null; }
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
            GraphicsPath? vectorMaskPath = null;
            bool isCustomPngMask = string.Equals(el.MaskShape, "CustomPNG", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(el.MaskImagePath);
            if (!isCustomPngMask && el.HasMask)
            {
                vectorMaskPath = BuildMaskShapePath(el.MaskShape, rect, el.CornerRadius);
            }

            if (Math.Abs(el.RotationDeg) > 0.05 || vectorMaskPath != null)
            {
                rotState = g.Save();
                if (Math.Abs(el.RotationDeg) > 0.05)
                {
                    float cx = x + w * 0.5f;
                    float cy = y + h * 0.5f;
                    g.TranslateTransform(cx, cy);
                    g.RotateTransform((float)el.RotationDeg);
                    g.TranslateTransform(-cx, -cy);
                }
                if (vectorMaskPath != null)
                {
                    g.SetClip(vectorMaskPath, CombineMode.Intersect);
                }
            }
            try
            {
            if (isCustomPngMask)
            {
                int mw = Math.Clamp((int)Math.Ceiling(w), 4, 1920);
                int mh = Math.Clamp((int)Math.Ceiling(h), 4, 1080);
                byte[]? maskAlpha = LoadMaskAlpha(el.MaskImagePath, mw, mh);
                if (maskAlpha != null)
                {
                    var unmasked = el.Clone();
                    unmasked.MaskShape = "None";
                    unmasked.RotationDeg = 0;
                    unmasked.X = 0;
                    unmasked.Y = 0;
                    unmasked.W = mw;
                    unmasked.H = mh;
                    using var tmpBmp = new Bitmap(mw, mh, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    using (var tg = Graphics.FromImage(tmpBmp))
                    {
                        tg.Clear(System.Drawing.Color.Transparent);
                        tg.SmoothingMode = SmoothingMode.AntiAlias;
                        tg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        tg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                        DrawElement(tg, unmasked, 0f, 0f, overrideText, overrideHeight, page, gifFrameIndex, flarePhaseOverride);
                    }
                    var bd = tmpBmp.LockBits(new System.Drawing.Rectangle(0, 0, mw, mh), ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    try
                    {
                        unsafe
                        {
                            byte* p = (byte*)bd.Scan0;
                            for (int my = 0; my < mh; my++)
                            {
                                byte* row = p + my * bd.Stride;
                                int mOff = my * mw;
                                for (int mx = 0; mx < mw; mx++)
                                {
                                    int ma = maskAlpha[mOff + mx];
                                    if (ma < 255)
                                        row[mx * 4 + 3] = (byte)((row[mx * 4 + 3] * ma) >> 8);
                                }
                            }
                        }
                    }
                    finally { tmpBmp.UnlockBits(bd); }
                    g.DrawImage(tmpBmp, x, y, w, h);
                    return;
                }
            }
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
                string.Equals(el.Kind, "Star", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(el.Kind, "Polygon", StringComparison.OrdinalIgnoreCase))
            {
                using var shapePath = new GraphicsPath();
                if (string.Equals(el.Kind, "Polygon", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(el.PathPoints))
                {
                    var polyPts = new List<PointF>();
                    foreach (var pair in el.PathPoints.Split(';'))
                    {
                        var xy = pair.Split(',');
                        if (xy.Length == 2 &&
                            float.TryParse(xy[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float nx) &&
                            float.TryParse(xy[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ny))
                        {
                            polyPts.Add(new PointF(x + nx * w, y + ny * h));
                        }
                    }
                    if (polyPts.Count >= 3)
                        shapePath.AddPolygon(polyPts.ToArray());
                    else
                        shapePath.AddRectangle(rect);
                }
                else if (string.Equals(el.Kind, "Triangle", StringComparison.OrdinalIgnoreCase))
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
                            using var attrs = new ImageAttributes();
                            var cm = new ColorMatrix { Matrix33 = (float)Math.Clamp(el.Opacity, 0.0, 1.0) };
                            attrs.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                            lock (animGif)
                            {
                                if (!animGif.IsDisposed && fi >= 0 && fi < animGif.Frames.Length)
                                {
                                    var frameBmp = animGif.Frames[fi];
                                    g.DrawImage(frameBmp,
                                        new System.Drawing.Rectangle((int)x, (int)y, (int)w, (int)h),
                                        0, 0, frameBmp.Width, frameBmp.Height,
                                        GraphicsUnit.Pixel, attrs);
                                }
                            }
                        }
                        else
                        {
                            MemoryStream? imgStream = null;
                            Bitmap? img = null;
                            try
                            {
                                if (resolvedImg.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                    resolvedImg.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                                {
                                    byte[]? bytes = LocalCgDataBinder.GetOrFetchImageBytes(resolvedImg);
                                    if (bytes != null && bytes.Length > 0)
                                    {
                                        imgStream = new MemoryStream(bytes);
                                        img = new Bitmap(imgStream);
                                    }
                                }
                                else if (File.Exists(resolvedImg))
                                {
                                    byte[] bytes = File.ReadAllBytes(resolvedImg);
                                    imgStream = new MemoryStream(bytes);
                                    img = new Bitmap(imgStream);
                                }

                                if (img != null)
                                {
                                    using var attrs = new ImageAttributes();
                                    var cm = new ColorMatrix { Matrix33 = (float)Math.Clamp(el.Opacity, 0.0, 1.0) };
                                    attrs.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                                    g.DrawImage(img,
                                        new System.Drawing.Rectangle((int)x, (int)y, (int)w, (int)h),
                                        0, 0, img.Width, img.Height,
                                        GraphicsUnit.Pixel, attrs);
                                }
                            }
                            finally
                            {
                                img?.Dispose();
                                imgStream?.Dispose();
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
                if (el.UpperCase && !string.IsNullOrEmpty(content))
                    content = content.ToUpperInvariant();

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
                        using var path = new GraphicsPath();
                        path.AddString(content, font.FontFamily, (int)style, fontSize, rect, sf);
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
                                g.DrawString(content, font, sh, new RectangleF(rect.X + shOx - rBlur, rect.Y + shOy, rect.Width, rect.Height), sf);
                                g.DrawString(content, font, sh, new RectangleF(rect.X + shOx + rBlur, rect.Y + shOy, rect.Width, rect.Height), sf);
                                g.DrawString(content, font, sh, new RectangleF(rect.X + shOx, rect.Y + shOy - rBlur, rect.Width, rect.Height), sf);
                                g.DrawString(content, font, sh, new RectangleF(rect.X + shOx, rect.Y + shOy + rBlur, rect.Width, rect.Height), sf);
                            }
                            else
                            {
                                using var sh = new SolidBrush(System.Drawing.Color.FromArgb(alpha * 2 / 3, 0, 0, 0));
                                g.DrawString(content, font, sh, new RectangleF(rect.X + shOx, rect.Y + shOy, rect.Width, rect.Height), sf);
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
                if (vectorMaskPath != null)
                {
                    // Draw optional crisp border around the vector mask shape (e.g. ring around circular avatar photo)
                    if (string.Equals(el.Kind, "Image", StringComparison.OrdinalIgnoreCase) && el.BorderWidth > 0.2 && !string.IsNullOrWhiteSpace(borderHex))
                    {
                        g.ResetClip();
                        var bc = ParseColor(borderHex, System.Drawing.Color.White, alpha);
                        using var pen = new System.Drawing.Pen(bc, (float)Math.Clamp(el.BorderWidth, 0.5, 20)) { LineJoin = LineJoin.Round };
                        g.DrawPath(pen, vectorMaskPath);
                    }
                    vectorMaskPath.Dispose();
                }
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
}
