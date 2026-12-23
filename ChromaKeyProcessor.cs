using System;
using System.Threading.Tasks;

namespace DecklinkSwitcher
{
    /// <summary>
    /// High-speed unsafe UYVY (1920x1080) Chroma Key compositor with edge feathering,
    /// spill suppression, garbage-matte cropping, and live 480x270 preview generation.
    /// </summary>
    internal static class ChromaKeyProcessor
    {
        public const int Width = 1920;
        public const int Height = 1080;
        public const int UyvyStride = Width * 2;
        public const int PreviewWidth = 480;
        public const int PreviewHeight = 270;

        private static readonly object _overlayCacheLock = new();
        private static string _cachedOverlayPath = "";
        private static byte[]? _cachedOverlayBgra1080;

        private static byte[]? GetOrLoadFgOverlayBgra1080(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            lock (_overlayCacheLock)
            {
                if (string.Equals(_cachedOverlayPath, path, StringComparison.OrdinalIgnoreCase))
                    return _cachedOverlayBgra1080;

                _cachedOverlayPath = path;
                _cachedOverlayBgra1080 = null;
                if (!System.IO.File.Exists(path)) return null;

                try
                {
                    using var src = new System.Drawing.Bitmap(path);
                    using var scaled = new System.Drawing.Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    using (var g = System.Drawing.Graphics.FromImage(scaled))
                    {
                        g.Clear(System.Drawing.Color.Transparent);
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.DrawImage(src, 0, 0, Width, Height);
                    }
                    var buf = new byte[Width * Height * 4];
                    var data = scaled.LockBits(new System.Drawing.Rectangle(0, 0, Width, Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    try { System.Runtime.InteropServices.Marshal.Copy(data.Scan0, buf, 0, buf.Length); }
                    finally { scaled.UnlockBits(data); }
                    _cachedOverlayBgra1080 = buf;
                    return buf;
                }
                catch
                {
                    return null;
                }
            }
        }

        public static void ParseHexRgb(string? hex, out byte r, out byte g, out byte b)
        {
            r = 0; g = 177; b = 64; // Default studio green #00B140
            if (string.IsNullOrWhiteSpace(hex)) return;
            string s = hex.Trim().TrimStart('#');
            if (s.Length == 6 &&
                byte.TryParse(s.Substring(0, 2), System.Globalization.NumberStyles.HexNumber, null, out byte pr) &&
                byte.TryParse(s.Substring(2, 2), System.Globalization.NumberStyles.HexNumber, null, out byte pg) &&
                byte.TryParse(s.Substring(4, 2), System.Globalization.NumberStyles.HexNumber, null, out byte pb))
            {
                r = pr; g = pg; b = pb;
            }
        }

        public static void RgbToYuv(byte r, byte g, byte b, out byte y, out byte u, out byte v)
        {
            int yv = ((66 * r + 129 * g + 25 * b + 128) >> 8) + 16;
            int uv = ((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128;
            int vv = ((112 * r - 94 * g - 18 * b + 128) >> 8) + 128;
            y = (byte)Math.Clamp(yv, 16, 235);
            u = (byte)Math.Clamp(uv, 16, 240);
            v = (byte)Math.Clamp(vv, 16, 240);
        }

        public static string SampleUyvyColorHex(byte[]? uyvy1080, double normX, double normY)
        {
            if (uyvy1080 == null || uyvy1080.Length < Width * Height * 2) return "#00B140";
            int cx = Math.Clamp((int)Math.Round(normX * (Width - 1)), 1, Width - 2);
            int cy = Math.Clamp((int)Math.Round(normY * (Height - 1)), 1, Height - 2);

            int sumY = 0, sumU = 0, sumV = 0, count = 0;
            for (int dy = -1; dy <= 1; dy++)
            {
                int row = (cy + dy) * UyvyStride;
                for (int dx = -1; dx <= 1; dx++)
                {
                    int x = cx + dx;
                    int pair = row + (x & ~1) * 2;
                    sumU += uyvy1080[pair];
                    sumV += uyvy1080[pair + 2];
                    sumY += (x & 1) == 0 ? uyvy1080[pair + 1] : uyvy1080[pair + 3];
                    count++;
                }
            }

            int y = (sumY / count) - 16;
            int u = (sumU / count) - 128;
            int v = (sumV / count) - 128;
            int c = 298 * Math.Max(0, y);
            int r = Math.Clamp((c + 409 * v + 128) >> 8, 0, 255);
            int g = Math.Clamp((c - 100 * u - 208 * v + 128) >> 8, 0, 255);
            int b = Math.Clamp((c + 516 * u + 128) >> 8, 0, 255);
            return $"#{r:X2}{g:X2}{b:X2}";
        }

        public static unsafe void Composite(
            byte[]? fgUyvy,
            byte[]? bgUyvy,
            byte[] dstUyvy,
            byte[]? previewBgra480,
            ExtraSourceConfig cfg)
        {
            ParseHexRgb(cfg.ChromaKeyHex, out byte kr, out byte kg, out byte kb);
            RgbToYuv(kr, kg, kb, out _, out byte keyUByte, out byte keyVByte);
            float keyU = keyUByte;
            float keyV = keyVByte;

            // Normalized chroma direction from neutral (128,128) for spill suppression
            float dirU = keyU - 128f;
            float dirV = keyV - 128f;
            float dirLen = MathF.Sqrt(dirU * dirU + dirV * dirV);
            float normKeyU = dirLen > 1f ? dirU / dirLen : 0f;
            float normKeyV = dirLen > 1f ? dirV / dirLen : 0f;

            float t0 = (float)Math.Clamp(cfg.ChromaSimilarity, 0.02, 0.70) * 160f;
            float t1 = t0 + Math.Max(2f, (float)Math.Clamp(cfg.ChromaSmoothness, 0.0, 0.35) * 140f);
            float invSpan = 1f / (t1 - t0);
            float spillAmt = (float)Math.Clamp(cfg.ChromaSpill, 0.0, 1.0);
            float lightWrapAmt = (float)Math.Clamp(cfg.ChromaLightWrap, 0.0, 1.0);
            byte[]? fgOverlayBgra = GetOrLoadFgOverlayBgra1080(cfg.ChromaFgOverlayPath);

            int cropLeft = (int)Math.Clamp(cfg.ChromaCropLeft / 100.0 * Width, 0, Width - 4) & ~1;
            int cropRight = Width - ((int)Math.Clamp(cfg.ChromaCropRight / 100.0 * Width, 0, Width - 4) & ~1);
            int cropTop = (int)Math.Clamp(cfg.ChromaCropTop / 100.0 * Height, 0, Height - 2);
            int cropBottom = Height - (int)Math.Clamp(cfg.ChromaCropBottom / 100.0 * Height, 0, Height - 2);

            ParseHexRgb(cfg.ChromaBgHex, out byte br, out byte bg, out byte bb);
            RgbToYuv(br, bg, bb, out byte bgY, out byte bgU, out byte bgV);
            uint solidBgPair = (uint)(bgU | (bgY << 8) | (bgV << 16) | (bgY << 24));

            bool hasFg = fgUyvy != null && fgUyvy.Length >= Width * Height * 2;
            bool hasBg = bgUyvy != null && bgUyvy.Length >= Width * Height * 2;

            fixed (byte* pFg = fgUyvy)
            fixed (byte* pBg = bgUyvy)
            fixed (byte* pDst = dstUyvy)
            fixed (byte* pPrev = previewBgra480)
            fixed (byte* pDesk = fgOverlayBgra)
            {
                byte* fgBase = hasFg ? pFg : null;
                byte* bgBase = hasBg ? pBg : null;
                byte* dstBase = pDst;
                byte* prevBase = pPrev;
                byte* deskBase = fgOverlayBgra != null ? pDesk : null;

                Parallel.For(0, Height, MainWindow.Parallel4, y =>
                {
                    byte* dstRow = dstBase + y * UyvyStride;
                    byte* bgRow = bgBase != null ? bgBase + y * UyvyStride : null;
                    byte* fgRow = fgBase != null ? fgBase + y * UyvyStride : null;

                    if (fgRow == null || y < cropTop || y >= cropBottom)
                    {
                        if (bgRow != null)
                        {
                            Buffer.MemoryCopy(bgRow, dstRow, UyvyStride, UyvyStride);
                        }
                        else
                        {
                            uint* p32 = (uint*)dstRow;
                            for (int i = 0; i < Width / 2; i++) p32[i] = solidBgPair;
                        }
                    }
                    else
                    {
                        for (int x = 0; x < Width; x += 2)
                        {
                            int off = x * 2;
                            uint bgPair = bgRow != null ? *(uint*)(bgRow + off) : solidBgPair;

                            if (x < cropLeft || x >= cropRight)
                            {
                                *(uint*)(dstRow + off) = bgPair;
                                continue;
                            }

                            byte fu = fgRow[off];
                            byte fy0 = fgRow[off + 1];
                            byte fv = fgRow[off + 2];
                            byte fy1 = fgRow[off + 3];

                            float du = fu - keyU;
                            float dv = fv - keyV;
                            float dist = MathF.Sqrt(du * du + dv * dv);

                            if (dist <= t0)
                            {
                                *(uint*)(dstRow + off) = bgPair;
                                continue;
                            }

                            int fuOut = fu;
                            int fvOut = fv;

                            // Spill suppression: reduce excess chroma along the key-color vector
                            if (spillAmt > 0.001f && dirLen > 1f)
                            {
                                float cu = fu - 128f;
                                float cv = fv - 128f;
                                float proj = cu * normKeyU + cv * normKeyV;
                                if (proj > 0f)
                                {
                                    float reduce = proj * spillAmt;
                                    fuOut = Math.Clamp((int)(fu - normKeyU * reduce), 16, 240);
                                    fvOut = Math.Clamp((int)(fv - normKeyV * reduce), 16, 240);
                                }
                            }

                            if (dist >= t1)
                            {
                                dstRow[off] = (byte)fuOut;
                                dstRow[off + 1] = fy0;
                                dstRow[off + 2] = (byte)fvOut;
                                dstRow[off + 3] = fy1;
                                continue;
                            }

                            // Feather band blend (+ subtle edge light-wrap from background)
                            int a = Math.Clamp((int)((dist - t0) * invSpan * 256f), 0, 256);
                            int invA = 256 - a;

                            int bu = (int)(bgPair & 0xFF);
                            int by0 = (int)((bgPair >> 8) & 0xFF);
                            int bv = (int)((bgPair >> 16) & 0xFF);
                            int by1 = (int)((bgPair >> 24) & 0xFF);

                            if (lightWrapAmt > 0.01f)
                            {
                                int wrap = Math.Clamp((int)(lightWrapAmt * invA * 0.45f), 0, 128);
                                int invWrap = 256 - wrap;
                                fuOut = (fuOut * invWrap + bu * wrap) >> 8;
                                fvOut = (fvOut * invWrap + bv * wrap) >> 8;
                                fy0 = (byte)((fy0 * invWrap + by0 * wrap) >> 8);
                                fy1 = (byte)((fy1 * invWrap + by1 * wrap) >> 8);
                            }

                            dstRow[off] = (byte)((fuOut * a + bu * invA) >> 8);
                            dstRow[off + 1] = (byte)((fy0 * a + by0 * invA) >> 8);
                            dstRow[off + 2] = (byte)((fvOut * a + bv * invA) >> 8);
                            dstRow[off + 3] = (byte)((fy1 * a + by1 * invA) >> 8);
                        }
                    }

                    // 3rd Layer: Optional Foreground Virtual News Desk / Overlay PNG
                    if (deskBase != null)
                    {
                        byte* dOvrRow = deskBase + y * Width * 4;
                        for (int x = 0; x < Width; x += 2)
                        {
                            int o0 = x * 4;
                            int a0 = dOvrRow[o0 + 3];
                            int a1 = dOvrRow[o0 + 7];
                            if ((a0 | a1) == 0) continue;

                            int off = x * 2;
                            int b0 = dOvrRow[o0], g0 = dOvrRow[o0 + 1], r0 = dOvrRow[o0 + 2];
                            int b1 = dOvrRow[o0 + 4], g1 = dOvrRow[o0 + 5], r1 = dOvrRow[o0 + 6];
                            int oy0 = Math.Clamp(((66 * r0 + 129 * g0 + 25 * b0 + 128) >> 8) + 16, 16, 235);
                            int oy1 = Math.Clamp(((66 * r1 + 129 * g1 + 25 * b1 + 128) >> 8) + 16, 16, 235);
                            int rAvg = (r0 + r1) >> 1, gAvg = (g0 + g1) >> 1, bAvg = (b0 + b1) >> 1;
                            int ou = Math.Clamp(((-38 * rAvg - 74 * gAvg + 112 * bAvg + 128) >> 8) + 128, 16, 240);
                            int ov = Math.Clamp(((112 * rAvg - 94 * gAvg - 18 * bAvg + 128) >> 8) + 128, 16, 240);
                            int aAvg = (a0 + a1) >> 1;

                            dstRow[off] = (byte)((dstRow[off] * (255 - aAvg) + ou * aAvg) / 255);
                            dstRow[off + 1] = (byte)((dstRow[off + 1] * (255 - a0) + oy0 * a0) / 255);
                            dstRow[off + 2] = (byte)((dstRow[off + 2] * (255 - aAvg) + ov * aAvg) / 255);
                            dstRow[off + 3] = (byte)((dstRow[off + 3] * (255 - a1) + oy1 * a1) / 255);
                        }
                    }

                    // Downsample every 4th row into 480x270 BGRA preview
                    if (prevBase != null && (y & 3) == 0)
                    {
                        int py = y >> 2;
                        if (py < PreviewHeight)
                        {
                            byte* prevRow = prevBase + py * PreviewWidth * 4;
                            for (int px = 0; px < PreviewWidth; px++)
                            {
                                int sx = px << 2;
                                int pair = (sx & ~1) * 2;
                                int u = dstRow[pair] - 128;
                                int yv = dstRow[pair + 1] - 16;
                                int v = dstRow[pair + 2] - 128;
                                if (yv < 0) yv = 0;

                                int c = 298 * yv;
                                int r = (c + 409 * v + 128) >> 8;
                                int g = (c - 100 * u - 208 * v + 128) >> 8;
                                int b = (c + 516 * u + 128) >> 8;

                                int po = px * 4;
                                prevRow[po] = (byte)(b < 0 ? 0 : (b > 255 ? 255 : b));
                                prevRow[po + 1] = (byte)(g < 0 ? 0 : (g > 255 ? 255 : g));
                                prevRow[po + 2] = (byte)(r < 0 ? 0 : (r > 255 ? 255 : r));
                                prevRow[po + 3] = 255;
                            }
                        }
                    }
                });
            }
        }
    }
}

