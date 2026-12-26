using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DecklinkSwitcher
{
    public class CompositeLayerConfig
    {
        public bool Enabled { get; set; } = false;
        public string SourceKey { get; set; } = "";
        public double DestXPct { get; set; } = 0;
        public double DestYPct { get; set; } = 0;
        public double DestWPct { get; set; } = 50;
        public double DestHPct { get; set; } = 50;
        public double CropLeftPct { get; set; } = 0;
        public double CropTopPct { get; set; } = 0;
        public double CropRightPct { get; set; } = 0;
        public double CropBottomPct { get; set; } = 0;
        public int BorderPx { get; set; } = 2;
        public string Label { get; set; } = "";
        public static readonly string[] MaskShapeTypes = { "None", "Circle", "RoundedRect", "Slanted", "SoftEdge", "CustomPNG" };
        public string MaskShape { get; set; } = "None";
        public string MaskImagePath { get; set; } = "";
    }

    public class CompositeSceneConfig
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "Scene";
        public string BackgroundHex { get; set; } = "#000000";
        public List<CompositeLayerConfig> Layers { get; set; } = new();
    }

    internal static class CompositeSceneCompositor
    {
        public const int Width = 1920;
        public const int Height = 1080;
        public const int UyvyBytes = Width * Height * 2;
        public const int Preview480Bytes = 480 * 270 * 4;
        public static volatile bool ActiveSpeakerGlowEnabled = true;

        private static readonly object _maskCacheLock = new();
        private static readonly Dictionary<string, (long Stamp, byte[] Alpha)> _layerMaskCache = new(StringComparer.OrdinalIgnoreCase);

        private static byte[]? GetOrBuildLayerMaskAlpha(string? maskShape, string? maskImagePath, int w, int h)
        {
            if (string.IsNullOrWhiteSpace(maskShape) || string.Equals(maskShape, "None", StringComparison.OrdinalIgnoreCase) || w < 2 || h < 2)
                return null;

            bool isPng = string.Equals(maskShape, "CustomPNG", StringComparison.OrdinalIgnoreCase);
            long stamp = 0;
            if (isPng)
            {
                if (string.IsNullOrWhiteSpace(maskImagePath) || !System.IO.File.Exists(maskImagePath)) return null;
                try { stamp = System.IO.File.GetLastWriteTimeUtc(maskImagePath).Ticks; } catch { return null; }
            }

            string key = $"{maskShape}|{maskImagePath ?? ""}|{w}x{h}";
            lock (_maskCacheLock)
            {
                if (_layerMaskCache.TryGetValue(key, out var hit) && hit.Stamp == stamp)
                    return hit.Alpha;
            }

            byte[]? alpha = new byte[w * h];
            if (isPng)
            {
                try
                {
                    byte[] raw = System.IO.File.ReadAllBytes(maskImagePath!);
                    using var ms = new System.IO.MemoryStream(raw);
                    using var src = new System.Drawing.Bitmap(ms);
                    using var scaled = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    using (var sg = System.Drawing.Graphics.FromImage(scaled))
                    {
                        sg.Clear(System.Drawing.Color.Transparent);
                        sg.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                        sg.DrawImage(src, 0, 0, w, h);
                    }
                    var bd = scaled.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    try
                    {
                        unsafe
                        {
                            byte* p = (byte*)bd.Scan0;
                            bool hasTrans = false;
                            for (int y = 0; y < h && !hasTrans; y += Math.Max(1, h / 16))
                            {
                                byte* row = p + y * bd.Stride;
                                for (int x = 0; x < w; x += Math.Max(1, w / 16))
                                    if (row[x * 4 + 3] < 250) { hasTrans = true; break; }
                            }
                            for (int y = 0; y < h; y++)
                            {
                                byte* row = p + y * bd.Stride;
                                int off = y * w;
                                for (int x = 0; x < w; x++)
                                {
                                    alpha[off + x] = hasTrans
                                        ? row[x * 4 + 3]
                                        : (byte)Math.Clamp((row[x * 4 + 2] * 77 + row[x * 4 + 1] * 150 + row[x * 4] * 29) >> 8, 0, 255);
                                }
                            }
                        }
                    }
                    finally { scaled.UnlockBits(bd); }
                }
                catch { alpha = null; }
            }
            else if (string.Equals(maskShape, "SoftEdge", StringComparison.OrdinalIgnoreCase))
            {
                float featherX = Math.Max(12f, w * 0.12f);
                float featherY = Math.Max(12f, h * 0.12f);
                for (int y = 0; y < h; y++)
                {
                    float fy = Math.Min(1f, Math.Min((y + 0.5f) / featherY, (h - y - 0.5f) / featherY));
                    int off = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        float fx = Math.Min(1f, Math.Min((x + 0.5f) / featherX, (w - x - 0.5f) / featherX));
                        float f = Math.Clamp(fx * fy, 0f, 1f);
                        // Smoothstep
                        f = f * f * (3f - 2f * f);
                        alpha[off + x] = (byte)Math.Round(f * 255f);
                    }
                }
            }
            else
            {
                // Vector shape mask (Circle, RoundedRect, Slanted) rendered anti-aliased with GDI+
                using var mb = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (var mg = System.Drawing.Graphics.FromImage(mb))
                {
                    mg.Clear(System.Drawing.Color.Transparent);
                    mg.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    using var wb = new System.Drawing.SolidBrush(System.Drawing.Color.White);
                    if (string.Equals(maskShape, "Circle", StringComparison.OrdinalIgnoreCase))
                    {
                        mg.FillEllipse(wb, 1, 1, w - 2, h - 2);
                    }
                    else if (string.Equals(maskShape, "Slanted", StringComparison.OrdinalIgnoreCase))
                    {
                        float slant = Math.Min(w * 0.12f, h * 0.30f);
                        mg.FillPolygon(wb, new[]
                        {
                            new System.Drawing.PointF(slant, 0),
                            new System.Drawing.PointF(w, 0),
                            new System.Drawing.PointF(w - slant, h),
                            new System.Drawing.PointF(0, h)
                        });
                    }
                    else // RoundedRect
                    {
                        float r = Math.Clamp(Math.Min(w, h) * 0.12f, 8f, 90f);
                        float d = r * 2f;
                        using var rp = new System.Drawing.Drawing2D.GraphicsPath();
                        rp.AddArc(0, 0, d, d, 180, 90);
                        rp.AddArc(w - d, 0, d, d, 270, 90);
                        rp.AddArc(w - d, h - d, d, d, 0, 90);
                        rp.AddArc(0, h - d, d, d, 90, 90);
                        rp.CloseFigure();
                        mg.FillPath(wb, rp);
                    }
                }
                var bd = mb.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                try
                {
                    unsafe
                    {
                        byte* p = (byte*)bd.Scan0;
                        for (int y = 0; y < h; y++)
                        {
                            byte* row = p + y * bd.Stride;
                            int off = y * w;
                            for (int x = 0; x < w; x++)
                                alpha[off + x] = row[x * 4 + 3];
                        }
                    }
                }
                finally { mb.UnlockBits(bd); }
            }

            if (alpha != null)
            {
                lock (_maskCacheLock)
                {
                    if (_layerMaskCache.Count > 24) _layerMaskCache.Clear();
                    _layerMaskCache[key] = (stamp, alpha);
                }
            }
            return alpha;
        }

        public static List<CompositeLayerConfig> CreateDefaultLayers()
        {
            return new List<CompositeLayerConfig>
            {
                new CompositeLayerConfig { Enabled = true, SourceKey = "Input 1", DestXPct = 0, DestYPct = 10, DestWPct = 50, DestHPct = 80, BorderPx = 2 },
                new CompositeLayerConfig { Enabled = true, SourceKey = "Input 2", DestXPct = 50, DestYPct = 10, DestWPct = 50, DestHPct = 80, BorderPx = 2 },
                new CompositeLayerConfig { Enabled = false, SourceKey = "", DestXPct = 0, DestYPct = 50, DestWPct = 50, DestHPct = 50, BorderPx = 2 },
                new CompositeLayerConfig { Enabled = false, SourceKey = "", DestXPct = 50, DestYPct = 50, DestWPct = 50, DestHPct = 50, BorderPx = 2 }
            };
        }

        public static unsafe void FillColorUyvy1080(byte[] uyvy, string? hexColor)
        {
            byte r = 0, g = 0, b = 0;
            if (!string.IsNullOrWhiteSpace(hexColor))
            {
                string h = hexColor.Trim().TrimStart('#');
                if (h.Length == 6 &&
                    byte.TryParse(h.AsSpan(0, 2), System.Globalization.NumberStyles.HexNumber, null, out byte pr) &&
                    byte.TryParse(h.AsSpan(2, 2), System.Globalization.NumberStyles.HexNumber, null, out byte pg) &&
                    byte.TryParse(h.AsSpan(4, 2), System.Globalization.NumberStyles.HexNumber, null, out byte pb))
                {
                    r = pr; g = pg; b = pb;
                }
            }

            int yVal = Math.Clamp(((66 * r + 129 * g + 25 * b + 128) >> 8) + 16, 16, 235);
            int uVal = Math.Clamp(((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128, 16, 240);
            int vVal = Math.Clamp(((112 * r - 94 * g - 18 * b + 128) >> 8) + 128, 16, 240);
            uint macro = (uint)(uVal | (yVal << 8) | (vVal << 16) | (yVal << 24));

            fixed (byte* p = uyvy)
            {
                uint* p32 = (uint*)p;
                int count = uyvy.Length >> 2;
                for (int i = 0; i < count; i++)
                    p32[i] = macro;
            }
        }

        public static unsafe void CompositeFrame(
            IReadOnlyList<CompositeLayerConfig> layers,
            Func<string, byte[]?> resolveSourceUyvy1080,
            byte[] outUyvy1080,
            byte[] outPreview480,
            string? backgroundHex = "#000000",
            Func<string, float>? getSourceAudioPeak = null)
        {
            FillColorUyvy1080(outUyvy1080, backgroundHex);

            fixed (byte* pDstBase = outUyvy1080)
            {
                byte* dstPtr = pDstBase;
                const int strideBytes = Width * 2;

                for (int li = 0; li < layers.Count; li++)
                {
                    var layer = layers[li];
                    if (!layer.Enabled || string.IsNullOrWhiteSpace(layer.SourceKey)) continue;

                    byte[]? srcUyvy = resolveSourceUyvy1080(layer.SourceKey);
                    if (srcUyvy == null || srcUyvy.Length < UyvyBytes) continue;

                    double cropL = Math.Clamp(layer.CropLeftPct, 0, 98);
                    double cropR = Math.Clamp(layer.CropRightPct, 0, Math.Max(0, 98 - cropL));
                    double cropT = Math.Clamp(layer.CropTopPct, 0, 98);
                    double cropB = Math.Clamp(layer.CropBottomPct, 0, Math.Max(0, 98 - cropT));

                    int dstX = ((int)Math.Round(Width * (Math.Clamp(layer.DestXPct, -200, 200) / 100.0))) & ~1;
                    int dstY = (int)Math.Round(Height * (Math.Clamp(layer.DestYPct, -200, 200) / 100.0));
                    int dstW = ((int)Math.Round(Width * (Math.Clamp(layer.DestWPct, 1, 200) / 100.0))) & ~1;
                    int dstH = (int)Math.Round(Height * (Math.Clamp(layer.DestHPct, 1, 200) / 100.0));
                    if (dstW < 2 || dstH < 2) continue;

                    // Crop masks the frame within the box without stretching, leaving cropped-out areas blank.
                    int rawVisX = dstX + (((int)Math.Round(dstW * (cropL / 100.0))) & ~1);
                    int rawVisEndX = dstX + (((int)Math.Round(dstW * (1.0 - cropR / 100.0))) & ~1);
                    int rawVisY = dstY + (int)Math.Round(dstH * (cropT / 100.0));
                    int rawVisEndY = dstY + (int)Math.Round(dstH * (1.0 - cropB / 100.0));

                    if (rawVisEndX <= 0 || rawVisX >= Width || rawVisEndY <= 0 || rawVisY >= Height) continue;

                    int visX = Math.Clamp(rawVisX, 0, Width - 2) & ~1;
                    int visEndX = Math.Clamp(rawVisEndX, visX + 2, Width) & ~1;
                    int visY = Math.Clamp(rawVisY, 0, Height - 2);
                    int visEndY = Math.Clamp(rawVisEndY, visY + 2, Height);
                    int visW = visEndX - visX;
                    int visH = visEndY - visY;
                    if (visW < 2 || visH < 2) continue;

                    int border = Math.Clamp(layer.BorderPx, 0, 12);
                    float speakerPeak = (ActiveSpeakerGlowEnabled && getSourceAudioPeak != null)
                        ? Math.Clamp(getSourceAudioPeak(layer.SourceKey), 0f, 1f)
                        : 0f;
                    bool isSpeaking = speakerPeak > 0.055f;
                    int effectiveBorder = isSpeaking ? Math.Clamp(Math.Max(border, 2) + 3, 4, 14) : border;
                    // Bright broadcast cyan-emerald glow when speaking (U=168, Y=205, V=62, Y=205), else crisp white
                    uint borderMacro = isSpeaking ? 0xCD3ECDA8u : 0xEB80EB80u;
                    int meterBarW = isSpeaking ? (Math.Clamp((int)Math.Round(visW * Math.Min(1.0, speakerPeak * 1.45)), 8, visW) & ~1) : 0;

                    byte[]? maskAlpha = GetOrBuildLayerMaskAlpha(layer.MaskShape, layer.MaskImagePath, visW, visH);

                    fixed (byte* pSrcBase = srcUyvy)
                    fixed (byte* pMaskBase = maskAlpha)
                    {
                        byte* srcPtr = pSrcBase;
                        byte* maskPtr = pMaskBase;
                        int capDstX = dstX, capDstY = dstY, capDstW = dstW, capDstH = dstH;
                        int capVisX = visX, capVisY = visY, capVisW = visW, capVisH = visH;
                        int capBorder = maskPtr != null ? 0 : effectiveBorder;
                        uint capBorderMacro = borderMacro;
                        int capMeterW = meterBarW;

                        Parallel.For(0, capVisH, MainWindow.Parallel4, vy =>
                        {
                            int boxY = (capVisY - capDstY) + vy;
                            int sy = Math.Clamp((boxY * Height) / capDstH, 0, Height - 1);
                            byte* sRow = srcPtr + sy * strideBytes;
                            byte* dRow = dstPtr + (capVisY + vy) * strideBytes + capVisX * 2;

                            if (maskPtr != null)
                            {
                                byte* mRow = maskPtr + vy * capVisW;
                                int boxXOff = capVisX - capDstX;
                                for (int dx = 0; dx < capVisW; dx += 2)
                                {
                                    int a0 = mRow[dx];
                                    int a1 = mRow[dx + 1];
                                    if ((a0 | a1) == 0) continue;

                                    int sx0 = Math.Clamp(((boxXOff + dx) * Width) / capDstW, 0, Width - 1);
                                    int sx1 = Math.Clamp(((boxXOff + dx + 1) * Width) / capDstW, 0, Width - 1);
                                    int mp0 = (sx0 >> 1) << 2;
                                    int mp1 = (sx1 >> 1) << 2;
                                    byte su = sRow[mp0 + 0];
                                    byte sy0 = sRow[mp0 + ((sx0 & 1) == 0 ? 1 : 3)];
                                    byte sv = sRow[mp0 + 2];
                                    byte sy1 = sRow[mp1 + ((sx1 & 1) == 0 ? 1 : 3)];

                                    int dOff = dx * 2;
                                    if (a0 == 255 && a1 == 255)
                                    {
                                        dRow[dOff + 0] = su;
                                        dRow[dOff + 1] = sy0;
                                        dRow[dOff + 2] = sv;
                                        dRow[dOff + 3] = sy1;
                                    }
                                    else
                                    {
                                        int am = (a0 + a1) >> 1;
                                        int invM = 255 - am;
                                        int inv0 = 255 - a0;
                                        int inv1 = 255 - a1;
                                        dRow[dOff + 0] = (byte)((su * am + dRow[dOff + 0] * invM) >> 8);
                                        dRow[dOff + 1] = (byte)((sy0 * a0 + dRow[dOff + 1] * inv0) >> 8);
                                        dRow[dOff + 2] = (byte)((sv * am + dRow[dOff + 2] * invM) >> 8);
                                        dRow[dOff + 3] = (byte)((sy1 * a1 + dRow[dOff + 3] * inv1) >> 8);
                                    }
                                }
                                return;
                            }

                            bool isBorderRow = capBorder > 0 && (vy < capBorder || vy >= capVisH - capBorder);
                            if (isBorderRow)
                            {
                                uint* dRow32 = (uint*)dRow;
                                int pairs = capVisW >> 1;
                                for (int p = 0; p < pairs; p++)
                                    dRow32[p] = capBorderMacro;
                                return;
                            }

                            // Active-speaker live VU strip right above bottom border
                            if (capMeterW > 0 && vy >= capVisH - capBorder - 5 && vy < capVisH - capBorder)
                            {
                                uint* dRow32 = (uint*)dRow;
                                int meterPairs = capMeterW >> 1;
                                for (int p = 0; p < meterPairs; p++)
                                    dRow32[p] = 0xD244D278u; // Vibrant emerald green VU bar
                            }

                            int boxXOffset = capVisX - capDstX;
                            for (int dx = 0; dx < capVisW; dx += 2)
                            {
                                if (capBorder > 0 && (dx < capBorder || dx >= capVisW - capBorder))
                                {
                                    *(uint*)(dRow + dx * 2) = capBorderMacro;
                                    continue;
                                }
                                if (capMeterW > 0 && vy >= capVisH - capBorder - 5 && vy < capVisH - capBorder && dx < capMeterW)
                                    continue;

                                int sx0 = Math.Clamp(((boxXOffset + dx) * Width) / capDstW, 0, Width - 1);
                                int sx1 = Math.Clamp(((boxXOffset + dx + 1) * Width) / capDstW, 0, Width - 1);
                                int mp0 = (sx0 >> 1) << 2;
                                int mp1 = (sx1 >> 1) << 2;

                                dRow[dx * 2 + 0] = sRow[mp0 + 0];
                                dRow[dx * 2 + 1] = sRow[mp0 + ((sx0 & 1) == 0 ? 1 : 3)];
                                dRow[dx * 2 + 2] = sRow[mp0 + 2];
                                dRow[dx * 2 + 3] = sRow[mp1 + ((sx1 & 1) == 0 ? 1 : 3)];
                            }
                        });
                    }

                    if (!string.IsNullOrWhiteSpace(layer.Label))
                    {
                        BlendLabelUyvy(dstPtr, strideBytes, visX, visY, visW, visH, border, layer.Label.Trim());
                    }
                }

                fixed (byte* pPrev = outPreview480)
                {
                    DeckLinkDevice.ConvertUYVYToBGRA_Downsampled((IntPtr)dstPtr, Width, Height, strideBytes, (IntPtr)pPrev, 480, 270, 480 * 4);
                }
            }
        }

        private sealed class CachedLabel
        {
            public int Width;
            public int Height;
            public byte[] BgY = Array.Empty<byte>();
            public byte[] BgU = Array.Empty<byte>();
            public byte[] BgV = Array.Empty<byte>();
            public byte[] BgA = Array.Empty<byte>();
            public byte[] TextA = Array.Empty<byte>();
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, CachedLabel> _labelCache = new();

        private static CachedLabel GetOrBuildLabel(string text, int maxW)
        {
            int cappedMaxW = Math.Max(60, Math.Min(maxW, 900)) & ~1;
            string key = $"{cappedMaxW}|{text}";
            return _labelCache.GetOrAdd(key, _ =>
            {
                using var measureBmp = new System.Drawing.Bitmap(16, 16, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using var measureG = System.Drawing.Graphics.FromImage(measureBmp);
                using var font = new System.Drawing.Font("Segoe UI", 18f, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Point);
                var sz = measureG.MeasureString(text, font);

                int padL = 16, padR = 14, padY = 6;
                int w = (Math.Clamp((int)Math.Ceiling(sz.Width) + padL + padR, 60, cappedMaxW) + 1) & ~1;
                int h = Math.Clamp((int)Math.Ceiling(sz.Height) + padY * 2, 28, 56);
                int total = w * h;

                var bgY = new byte[total];
                var bgU = new byte[total];
                var bgV = new byte[total];
                var bgA = new byte[total];
                var textA = new byte[total];

                // 1. Render background pill + cyan accent bar (stays visible)
                using (var bgBmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    using (var g = System.Drawing.Graphics.FromImage(bgBmp))
                    {
                        g.Clear(System.Drawing.Color.Transparent);
                        using var bgBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(215, 16, 22, 34));
                        g.FillRectangle(bgBrush, 0, 0, w, h);
                        using var accentBrush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, 56, 189, 248));
                        g.FillRectangle(accentBrush, 0, 0, 5, h);
                    }
                    var data = bgBmp.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    try
                    {
                        unsafe
                        {
                            byte* p = (byte*)data.Scan0;
                            for (int py = 0; py < h; py++)
                            {
                                byte* row = p + py * data.Stride;
                                for (int px = 0; px < w; px++)
                                {
                                    byte b = row[px * 4 + 0], gr = row[px * 4 + 1], r = row[px * 4 + 2], a = row[px * 4 + 3];
                                    int idx = py * w + px;
                                    bgA[idx] = a;
                                    bgY[idx] = (byte)Math.Clamp(((66 * r + 129 * gr + 25 * b + 128) >> 8) + 16, 16, 235);
                                    bgU[idx] = (byte)Math.Clamp(((-38 * r - 74 * gr + 112 * b + 128) >> 8) + 128, 16, 240);
                                    bgV[idx] = (byte)Math.Clamp(((112 * r - 94 * gr - 18 * b + 128) >> 8) + 128, 16, 240);
                                }
                            }
                        }
                    }
                    finally { bgBmp.UnlockBits(data); }
                }

                // 2. Render text-only alpha mask (wipes in/out independently)
                using (var txtBmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    using (var g = System.Drawing.Graphics.FromImage(txtBmp))
                    {
                        g.Clear(System.Drawing.Color.Transparent);
                        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                        using var sf = new System.Drawing.StringFormat { Trimming = System.Drawing.StringTrimming.EllipsisCharacter, FormatFlags = System.Drawing.StringFormatFlags.NoWrap };
                        var textRect = new System.Drawing.RectangleF(12, padY - 1, w - 20, h - padY * 2 + 4);
                        g.DrawString(text, font, System.Drawing.Brushes.White, textRect, sf);
                    }
                    var data = txtBmp.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    try
                    {
                        unsafe
                        {
                            byte* p = (byte*)data.Scan0;
                            for (int py = 0; py < h; py++)
                            {
                                byte* row = p + py * data.Stride;
                                for (int px = 0; px < w; px++)
                                {
                                    textA[py * w + px] = row[px * 4 + 3];
                                }
                            }
                        }
                    }
                    finally { txtBmp.UnlockBits(data); }
                }

                if (_labelCache.Count > 64) _labelCache.Clear();
                return new CachedLabel { Width = w, Height = h, BgY = bgY, BgU = bgU, BgV = bgV, BgA = bgA, TextA = textA };
            });
        }

        private static unsafe void BlendLabelUyvy(byte* dstPtr, int strideBytes, int visX, int visY, int visW, int visH, int border, string label)
        {
            int availW = visW - border * 2 - 20;
            int availH = visH - border * 2 - 16;
            if (availW < 60 || availH < 28) return;

            // Support multiple captions separated by "$$", cycling one by one every 5 seconds
            string[] parts = label.Split(new[] { "$$" }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0) return;

            double totalSec = (double)System.Diagnostics.Stopwatch.GetTimestamp() / System.Diagnostics.Stopwatch.Frequency;
            int slotIndex = (int)(totalSec / 5.0) % parts.Length;
            double t = totalSec % 5.0;
            string activeText = parts[slotIndex];

            var lbl = GetOrBuildLabel(activeText, availW);

            // Background pill stays fixed; only text wipes in (0.00-0.55s) and wipes out (4.45-5.00s)
            double revealFrac;
            if (t < 0.55)
            {
                double p = t / 0.55;
                revealFrac = 1.0 - (1.0 - p) * (1.0 - p) * (1.0 - p);
            }
            else if (t > 4.45)
            {
                double p = (t - 4.45) / 0.55;
                revealFrac = 1.0 - (p * p * p);
            }
            else
            {
                revealFrac = 1.0;
            }

            int lx = (visX + border + 12) & ~1;
            int ly = visY + visH - border - lbl.Height - 12;
            int minLx = (visX + border + 2) & ~1;
            int maxRx = (visX + visW - border - 2) & ~1;
            if (ly < 0 || ly + lbl.Height > Height) return;

            int startPx = lx < minLx ? (minLx - lx) : 0;
            int endPx = Math.Min(lbl.Width, maxRx - lx);
            if (endPx <= startPx + 1) return;

            int textRevealEnd = Math.Min(endPx, ((int)Math.Round(lbl.Width * revealFrac)) & ~1);

            for (int py = 0; py < lbl.Height; py++)
            {
                byte* dRow = dstPtr + (ly + py) * strideBytes + lx * 2;
                int sOff = py * lbl.Width;
                for (int px = startPx; px < endPx; px += 2)
                {
                    int i0 = sOff + px;
                    int i1 = i0 + 1;

                    // 1. Always composite the background pill + cyan accent bar
                    int ba0 = lbl.BgA[i0];
                    int ba1 = lbl.BgA[i1];
                    int by0 = lbl.BgY[i0];
                    int by1 = lbl.BgY[i1];
                    int bu = (lbl.BgU[i0] + lbl.BgU[i1]) >> 1;
                    int bv = (lbl.BgV[i0] + lbl.BgV[i1]) >> 1;

                    int dOff = px * 2;
                    int curU = dRow[dOff + 0];
                    int curY0 = dRow[dOff + 1];
                    int curV = dRow[dOff + 2];
                    int curY1 = dRow[dOff + 3];

                    if ((ba0 | ba1) != 0)
                    {
                        int baAvg = (ba0 + ba1) >> 1;
                        int invAvg = 255 - baAvg;
                        curU = (curU * invAvg + bu * baAvg) / 255;
                        curV = (curV * invAvg + bv * baAvg) / 255;
                        curY0 = (curY0 * (255 - ba0) + by0 * ba0) / 255;
                        curY1 = (curY1 * (255 - ba1) + by1 * ba1) / 255;
                    }

                    // 2. Wipe-reveal white text (Y=235, U=128, V=128) only up to textRevealEnd
                    if (px < textRevealEnd)
                    {
                        int edgeFade = (revealFrac < 0.999 && textRevealEnd - px <= 8)
                            ? Math.Max(32, ((textRevealEnd - px) * 256) / 8)
                            : 256;
                        int ta0 = (lbl.TextA[i0] * edgeFade) >> 8;
                        int ta1 = (lbl.TextA[i1] * edgeFade) >> 8;
                        if ((ta0 | ta1) != 0)
                        {
                            int taAvg = (ta0 + ta1) >> 1;
                            int invTa = 255 - taAvg;
                            curU = (curU * invTa + 128 * taAvg) / 255;
                            curV = (curV * invTa + 128 * taAvg) / 255;
                            curY0 = (curY0 * (255 - ta0) + 235 * ta0) / 255;
                            curY1 = (curY1 * (255 - ta1) + 235 * ta1) / 255;
                        }
                    }

                    dRow[dOff + 0] = (byte)curU;
                    dRow[dOff + 1] = (byte)curY0;
                    dRow[dOff + 2] = (byte)curV;
                    dRow[dOff + 3] = (byte)curY1;
                }
            }
        }
    }

    /// <summary>
    /// Smoothly animates Multi-Box / Composite layers between layouts (ATEM SuperSource Fly / vMix Merge style).
    /// Matching sources glide, resize, and morph crops in place; entering/exiting boxes fly cleanly from/to screen edges.
    /// </summary>
    internal static class CompositeFlyAnimator
    {
        private sealed class AnimatedPair
        {
            public CompositeLayerConfig From = null!;
            public CompositeLayerConfig To = null!;
            public bool IsExiting;
        }

        private static readonly object _lock = new();
        private static List<AnimatedPair>? _pairs;
        private static string _fromBg = "#000000";
        private static string _toBg = "#000000";
        private static long _startTicks;
        private static double _durationSec = 0.6;
        private static volatile bool _active;

        public static bool IsActive => _active;

        public static CompositeLayerConfig CloneLayer(CompositeLayerConfig l) => new()
        {
            Enabled = l.Enabled,
            SourceKey = l.SourceKey,
            DestXPct = l.DestXPct,
            DestYPct = l.DestYPct,
            DestWPct = l.DestWPct,
            DestHPct = l.DestHPct,
            CropLeftPct = l.CropLeftPct,
            CropTopPct = l.CropTopPct,
            CropRightPct = l.CropRightPct,
            CropBottomPct = l.CropBottomPct,
            BorderPx = l.BorderPx,
            Label = l.Label,
            MaskShape = l.MaskShape,
            MaskImagePath = l.MaskImagePath
        };

        public static List<CompositeLayerConfig> CloneLayers(IReadOnlyList<CompositeLayerConfig> src)
        {
            var list = new List<CompositeLayerConfig>(src.Count);
            for (int i = 0; i < src.Count; i++) list.Add(CloneLayer(src[i]));
            return list;
        }

        public static void Stop()
        {
            lock (_lock)
            {
                _active = false;
                _pairs = null;
            }
        }

        public static void Start(
            IReadOnlyList<CompositeLayerConfig> fromLayers,
            string? fromBgHex,
            IReadOnlyList<CompositeLayerConfig> toLayers,
            string? toBgHex,
            double durationSeconds)
        {
            double dur = Math.Clamp(durationSeconds, 0.15, 10.0);

            var activeFrom = new List<CompositeLayerConfig>();
            for (int i = 0; i < fromLayers.Count; i++)
                if (fromLayers[i].Enabled && !string.IsNullOrWhiteSpace(fromLayers[i].SourceKey))
                    activeFrom.Add(CloneLayer(fromLayers[i]));

            var activeTo = new List<CompositeLayerConfig>();
            for (int i = 0; i < toLayers.Count; i++)
                if (toLayers[i].Enabled && !string.IsNullOrWhiteSpace(toLayers[i].SourceKey))
                    activeTo.Add(CloneLayer(toLayers[i]));

            if (activeFrom.Count == 0 && activeTo.Count == 0)
            {
                Stop();
                return;
            }

            var usedFrom = new bool[activeFrom.Count];
            var exiting = new List<AnimatedPair>();
            var enteringOrMoving = new List<AnimatedPair>();

            for (int ti = 0; ti < activeTo.Count; ti++)
            {
                var to = activeTo[ti];
                int matchIdx = -1;
                for (int fi = 0; fi < activeFrom.Count; fi++)
                {
                    if (!usedFrom[fi] && string.Equals(activeFrom[fi].SourceKey.Trim(), to.SourceKey.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        matchIdx = fi;
                        break;
                    }
                }

                if (matchIdx >= 0)
                {
                    usedFrom[matchIdx] = true;
                    enteringOrMoving.Add(new AnimatedPair { From = activeFrom[matchIdx], To = to, IsExiting = false });
                }
                else
                {
                    var offStart = MakeOffscreenTwin(to);
                    enteringOrMoving.Add(new AnimatedPair { From = offStart, To = to, IsExiting = false });
                }
            }

            for (int fi = 0; fi < activeFrom.Count; fi++)
            {
                if (usedFrom[fi]) continue;
                var from = activeFrom[fi];
                exiting.Add(new AnimatedPair { From = from, To = MakeOffscreenTwin(from), IsExiting = true });
            }

            // Draw exiting boxes underneath incoming/moving boxes
            var pairs = new List<AnimatedPair>(exiting.Count + enteringOrMoving.Count);
            pairs.AddRange(exiting);
            pairs.AddRange(enteringOrMoving);

            lock (_lock)
            {
                _pairs = pairs;
                _fromBg = string.IsNullOrWhiteSpace(fromBgHex) ? "#000000" : fromBgHex;
                _toBg = string.IsNullOrWhiteSpace(toBgHex) ? "#000000" : toBgHex;
                _durationSec = dur;
                _startTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                _active = true;
            }
        }

        private static CompositeLayerConfig MakeOffscreenTwin(CompositeLayerConfig layer)
        {
            var twin = CloneLayer(layer);
            double cx = layer.DestXPct + layer.DestWPct * 0.5;
            double cy = layer.DestYPct + layer.DestHPct * 0.5;
            double distLeft = cx;
            double distRight = 100.0 - cx;
            double distTop = cy;
            double distBottom = 100.0 - cy;
            double minDist = Math.Min(Math.Min(distLeft, distRight), Math.Min(distTop, distBottom));

            if (minDist == distLeft)
                twin.DestXPct = -layer.DestWPct - 2.0;
            else if (minDist == distRight)
                twin.DestXPct = 102.0;
            else if (minDist == distTop)
                twin.DestYPct = -layer.DestHPct - 2.0;
            else
                twin.DestYPct = 102.0;

            return twin;
        }

        private static double EaseInOutCubic(double t)
            => t < 0.5 ? 4.0 * t * t * t : 1.0 - Math.Pow(-2.0 * t + 2.0, 3.0) / 2.0;

        private static double Lerp(double a, double b, double t) => a + (b - a) * t;

        private static string LerpHex(string hexA, string hexB, double t)
        {
            ParseHex(hexA, out byte r1, out byte g1, out byte b1);
            ParseHex(hexB, out byte r2, out byte g2, out byte b2);
            byte r = (byte)Math.Clamp((int)Math.Round(Lerp(r1, r2, t)), 0, 255);
            byte g = (byte)Math.Clamp((int)Math.Round(Lerp(g1, g2, t)), 0, 255);
            byte b = (byte)Math.Clamp((int)Math.Round(Lerp(b1, b2, t)), 0, 255);
            return $"#{r:X2}{g:X2}{b:X2}";
        }

        private static void ParseHex(string? hex, out byte r, out byte g, out byte b)
        {
            r = g = b = 0;
            if (string.IsNullOrWhiteSpace(hex)) return;
            string h = hex.Trim().TrimStart('#');
            if (h.Length == 6 &&
                byte.TryParse(h.AsSpan(0, 2), System.Globalization.NumberStyles.HexNumber, null, out byte pr) &&
                byte.TryParse(h.AsSpan(2, 2), System.Globalization.NumberStyles.HexNumber, null, out byte pg) &&
                byte.TryParse(h.AsSpan(4, 2), System.Globalization.NumberStyles.HexNumber, null, out byte pb))
            {
                r = pr; g = pg; b = pb;
            }
        }

        public static bool TryBuildFrame(out CompositeLayerConfig[] animatedLayers, out string animatedBgHex)
        {
            lock (_lock)
            {
                if (!_active || _pairs == null)
                {
                    animatedLayers = Array.Empty<CompositeLayerConfig>();
                    animatedBgHex = "#000000";
                    return false;
                }

                double elapsed = (System.Diagnostics.Stopwatch.GetTimestamp() - _startTicks) / (double)System.Diagnostics.Stopwatch.Frequency;
                if (elapsed >= _durationSec)
                {
                    _active = false;
                    _pairs = null;
                    animatedLayers = Array.Empty<CompositeLayerConfig>();
                    animatedBgHex = _toBg;
                    return false;
                }

                double t = EaseInOutCubic(Math.Clamp(elapsed / _durationSec, 0.0, 1.0));
                animatedLayers = new CompositeLayerConfig[_pairs.Count];
                for (int i = 0; i < _pairs.Count; i++)
                {
                    var p = _pairs[i];
                    animatedLayers[i] = new CompositeLayerConfig
                    {
                        Enabled = true,
                        SourceKey = p.To.SourceKey,
                        DestXPct = Lerp(p.From.DestXPct, p.To.DestXPct, t),
                        DestYPct = Lerp(p.From.DestYPct, p.To.DestYPct, t),
                        DestWPct = Lerp(p.From.DestWPct, p.To.DestWPct, t),
                        DestHPct = Lerp(p.From.DestHPct, p.To.DestHPct, t),
                        CropLeftPct = Lerp(p.From.CropLeftPct, p.To.CropLeftPct, t),
                        CropTopPct = Lerp(p.From.CropTopPct, p.To.CropTopPct, t),
                        CropRightPct = Lerp(p.From.CropRightPct, p.To.CropRightPct, t),
                        CropBottomPct = Lerp(p.From.CropBottomPct, p.To.CropBottomPct, t),
                        BorderPx = (int)Math.Round(Lerp(p.From.BorderPx, p.To.BorderPx, t)),
                        Label = p.IsExiting ? p.From.Label : p.To.Label,
                        MaskShape = p.IsExiting ? p.From.MaskShape : p.To.MaskShape,
                        MaskImagePath = p.IsExiting ? p.From.MaskImagePath : p.To.MaskImagePath
                    };
                }
                animatedBgHex = LerpHex(_fromBg, _toBg, t);
                return true;
            }
        }
    }
}

