using System;
using System.Diagnostics;
using System.Threading;

namespace DecklinkSwitcher
{
    /// <summary>
    /// ATEM-style External Fill + Key Downstream Keyer (DSK).
    /// Composites a live Fill UYVY1080 input using a live Key (Alpha/Luma) UYVY1080 input
    /// onto both DeckLink UYVY1080 and BGRA1080 program outputs with zero per-frame allocations.
    /// </summary>
    public static class FillKeyDskEngine
    {
        public static volatile bool TargetOn = false;
        public static volatile string FillSource = "";
        public static volatile string KeySource = ""; // empty or "(Same as Fill — Luma Key)" = Luma Key from Fill
        public static volatile bool PreMultiplied = true;
        public static volatile bool InvertKey = false;
        public static double ClipPercent = 0.0;    // 0..100 (Linear/Straight key black clip)
        public static double GainPercent = 0.0;    // 0..100 (Linear/Straight key hardness/gain)
        public static double OpacityPercent = 100.0; // 0..100
        public static int AutoFadeMs = 450;

        private static long _animStartTicks = 0;
        private static double _animFromFactor = 0.0;
        private static volatile byte[] _keyAlphaLut = BuildLut(preMultiplied: true, clipPct: 0.0, gainPct: 0.0, invert: false);

        public const string SameAsFillLumaLabel = "(Same as Fill — Luma Key)";

        public static bool IsLumaKeyMode =>
            string.IsNullOrWhiteSpace(KeySource) ||
            string.Equals(KeySource, SameAsFillLumaLabel, StringComparison.OrdinalIgnoreCase);

        public static void RebuildKeyLut()
        {
            _keyAlphaLut = BuildLut(PreMultiplied, ClipPercent, GainPercent, InvertKey);
        }

        private static byte[] BuildLut(bool preMultiplied, double clipPct, double gainPct, bool invert)
        {
            var lut = new byte[256];
            double clip = Math.Clamp(clipPct, 0.0, 99.0) / 100.0;
            double gainSlope = 1.0 / Math.Max(0.02, 1.0 - (Math.Clamp(gainPct, 0.0, 100.0) / 100.0) * 0.98);

            for (int y = 0; y < 256; y++)
            {
                double norm = Math.Clamp((y - 16.0) / 219.0, 0.0, 1.0);
                if (invert) norm = 1.0 - norm;
                double a = preMultiplied ? norm : Math.Clamp((norm - clip) * gainSlope, 0.0, 1.0);
                int av = (int)Math.Round(a * 255.0);
                // Snap tiny broadcast noise floor (<= 2) to 0 for clean fast-skip on transparent areas
                lut[y] = (byte)(av <= 2 ? 0 : (av >= 253 ? 255 : av));
            }
            return lut;
        }

        public static double GetFadeFactor()
        {
            long start = Interlocked.Read(ref _animStartTicks);
            if (start == 0) return TargetOn ? 1.0 : 0.0;
            double elapsedMs = Math.Max(0.0, (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency);
            double t = Math.Clamp(elapsedMs / Math.Max(50.0, AutoFadeMs), 0.0, 1.0);
            // Smooth ease-in-out
            double e = t < 0.5 ? 2.0 * t * t : 1.0 - Math.Pow(-2.0 * t + 2.0, 2.0) / 2.0;
            double target = TargetOn ? 1.0 : 0.0;
            double val = _animFromFactor + (target - _animFromFactor) * e;
            if (t >= 1.0) Interlocked.Exchange(ref _animStartTicks, 0);
            return Math.Clamp(val, 0.0, 1.0);
        }

        public static bool IsActiveOrAnimating()
        {
            if (string.IsNullOrWhiteSpace(FillSource)) return false;
            return TargetOn || Interlocked.Read(ref _animStartTicks) != 0;
        }

        public static void SetCut(bool on)
        {
            TargetOn = on;
            _animFromFactor = on ? 1.0 : 0.0;
            Interlocked.Exchange(ref _animStartTicks, 0);
        }

        public static void TriggerAutoFade(bool? targetOn = null)
        {
            double cur = GetFadeFactor();
            bool next = targetOn ?? !TargetOn;
            _animFromFactor = cur;
            TargetOn = next;
            Interlocked.Exchange(ref _animStartTicks, Stopwatch.GetTimestamp());
        }

        /// <summary>
        /// Blends live 1920x1080 UYVY Fill + Key onto a 1920x1080 UYVY PGM buffer (zero allocations).
        /// </summary>
        public static unsafe void BlendOntoUyvy1080(byte* dstUyvy, byte[]? fillUyvy, byte[]? keyUyvy)
        {
            if (dstUyvy == null || fillUyvy == null || fillUyvy.Length < 1920 * 1080 * 2) return;
            double fade = GetFadeFactor();
            if (fade <= 0.001) return;
            int opScale = (int)Math.Round(Math.Clamp(OpacityPercent, 0.0, 100.0) * fade * 2.55);
            if (opScale <= 0) return;

            var keyBuf = IsLumaKeyMode ? fillUyvy : keyUyvy;
            if (keyBuf == null || keyBuf.Length < 1920 * 1080 * 2) return;
            var lut = _keyAlphaLut;
            bool premul = PreMultiplied;
            const int totalBytes = 1920 * 1080 * 2;

            fixed (byte* pFill = fillUyvy)
            fixed (byte* pKey = keyBuf)
            fixed (byte* pLut = lut)
            {
                if (premul)
                {
                    for (int i = 0; i < totalBytes; i += 4)
                    {
                        int rawA0 = pLut[pKey[i + 1]];
                        int rawA1 = pLut[pKey[i + 3]];
                        if ((rawA0 | rawA1) == 0) continue;

                        int a0 = (rawA0 * opScale + 127) / 255;
                        int a1 = (rawA1 * opScale + 127) / 255;
                        int aAvg = (a0 + a1) >> 1;

                        if (a0 > 0)
                        {
                            int bgY0 = dstUyvy[i + 1] - 16;
                            int fgY0 = pFill[i + 1] - 16;
                            int outY0 = 16 + ((bgY0 * (255 - a0) + fgY0 * opScale) >> 8);
                            dstUyvy[i + 1] = (byte)(outY0 < 16 ? 16 : (outY0 > 235 ? 235 : outY0));
                        }
                        if (a1 > 0)
                        {
                            int bgY1 = dstUyvy[i + 3] - 16;
                            int fgY1 = pFill[i + 3] - 16;
                            int outY1 = 16 + ((bgY1 * (255 - a1) + fgY1 * opScale) >> 8);
                            dstUyvy[i + 3] = (byte)(outY1 < 16 ? 16 : (outY1 > 235 ? 235 : outY1));
                        }
                        if (aAvg > 0)
                        {
                            int invA = 255 - aAvg;
                            int outU = 128 + (((dstUyvy[i] - 128) * invA + (pFill[i] - 128) * opScale) >> 8);
                            int outV = 128 + (((dstUyvy[i + 2] - 128) * invA + (pFill[i + 2] - 128) * opScale) >> 8);
                            dstUyvy[i] = (byte)(outU < 16 ? 16 : (outU > 240 ? 240 : outU));
                            dstUyvy[i + 2] = (byte)(outV < 16 ? 16 : (outV > 240 ? 240 : outV));
                        }
                    }
                }
                else
                {
                    for (int i = 0; i < totalBytes; i += 4)
                    {
                        int rawA0 = pLut[pKey[i + 1]];
                        int rawA1 = pLut[pKey[i + 3]];
                        if ((rawA0 | rawA1) == 0) continue;

                        int a0 = (rawA0 * opScale + 127) / 255;
                        int a1 = (rawA1 * opScale + 127) / 255;
                        int aAvg = (a0 + a1) >> 1;

                        if (a0 > 0)
                            dstUyvy[i + 1] = (byte)((dstUyvy[i + 1] * (255 - a0) + pFill[i + 1] * a0) / 255);
                        if (a1 > 0)
                            dstUyvy[i + 3] = (byte)((dstUyvy[i + 3] * (255 - a1) + pFill[i + 3] * a1) / 255);
                        if (aAvg > 0)
                        {
                            int invA = 255 - aAvg;
                            dstUyvy[i] = (byte)((dstUyvy[i] * invA + pFill[i] * aAvg) / 255);
                            dstUyvy[i + 2] = (byte)((dstUyvy[i + 2] * invA + pFill[i + 2] * aAvg) / 255);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Blends live 1920x1080 UYVY Fill + Key onto a 1920x1080 BGRA buffer (PGM or transparent PVW DSK canvas).
        /// </summary>
        public static unsafe void BlendOntoBgra1080(byte* dstBgra, byte[]? fillUyvy, byte[]? keyUyvy, double? fadeOverride = null)
        {
            if (dstBgra == null || fillUyvy == null || fillUyvy.Length < 1920 * 1080 * 2) return;
            double fade = fadeOverride ?? GetFadeFactor();
            if (fade <= 0.001) return;
            int opScale = (int)Math.Round(Math.Clamp(OpacityPercent, 0.0, 100.0) * fade * 2.55);
            if (opScale <= 0) return;

            var keyBuf = IsLumaKeyMode ? fillUyvy : keyUyvy;
            if (keyBuf == null || keyBuf.Length < 1920 * 1080 * 2) return;
            var lut = _keyAlphaLut;
            bool premul = PreMultiplied;
            const int totalBytes = 1920 * 1080 * 2;

            fixed (byte* pFill = fillUyvy)
            fixed (byte* pKey = keyBuf)
            fixed (byte* pLut = lut)
            {
                int di = 0;
                for (int i = 0; i < totalBytes; i += 4, di += 8)
                {
                    int rawA0 = pLut[pKey[i + 1]];
                    int rawA1 = pLut[pKey[i + 3]];
                    if ((rawA0 | rawA1) == 0) continue;

                    int u = pFill[i] - 128;
                    int v = pFill[i + 2] - 128;
                    int rChroma = (409 * v) >> 8;
                    int gChroma = (100 * u + 208 * v) >> 8;
                    int bChroma = (516 * u) >> 8;

                    if (rawA0 > 0)
                    {
                        int a0 = (rawA0 * opScale + 127) / 255;
                        if (a0 > 0)
                        {
                            int c0 = (298 * (pFill[i + 1] - 16)) >> 8;
                            int fgR = Math.Clamp(c0 + rChroma, 0, 255);
                            int fgG = Math.Clamp(c0 - gChroma, 0, 255);
                            int fgB = Math.Clamp(c0 + bChroma, 0, 255);
                            if (premul && rawA0 > 0 && rawA0 < 255)
                            {
                                fgR = Math.Min(255, (fgR * 255) / rawA0);
                                fgG = Math.Min(255, (fgG * 255) / rawA0);
                                fgB = Math.Min(255, (fgB * 255) / rawA0);
                            }
                            int dstA0 = dstBgra[di + 3];
                            if (dstA0 == 0 || a0 == 255)
                            {
                                dstBgra[di] = (byte)fgB;
                                dstBgra[di + 1] = (byte)fgG;
                                dstBgra[di + 2] = (byte)fgR;
                                dstBgra[di + 3] = (byte)a0;
                            }
                            else
                            {
                                int invA = 255 - a0;
                                int outA = a0 + ((dstA0 * invA + 127) / 255);
                                if (outA > 0)
                                {
                                    dstBgra[di] = (byte)((fgB * a0 * 255 + dstBgra[di] * dstA0 * invA) / (outA * 255));
                                    dstBgra[di + 1] = (byte)((fgG * a0 * 255 + dstBgra[di + 1] * dstA0 * invA) / (outA * 255));
                                    dstBgra[di + 2] = (byte)((fgR * a0 * 255 + dstBgra[di + 2] * dstA0 * invA) / (outA * 255));
                                    dstBgra[di + 3] = (byte)outA;
                                }
                            }
                        }
                    }

                    if (rawA1 > 0)
                    {
                        int a1 = (rawA1 * opScale + 127) / 255;
                        if (a1 > 0)
                        {
                            int c1 = (298 * (pFill[i + 3] - 16)) >> 8;
                            int fgR = Math.Clamp(c1 + rChroma, 0, 255);
                            int fgG = Math.Clamp(c1 - gChroma, 0, 255);
                            int fgB = Math.Clamp(c1 + bChroma, 0, 255);
                            if (premul && rawA1 > 0 && rawA1 < 255)
                            {
                                fgR = Math.Min(255, (fgR * 255) / rawA1);
                                fgG = Math.Min(255, (fgG * 255) / rawA1);
                                fgB = Math.Min(255, (fgB * 255) / rawA1);
                            }
                            int dstA1 = dstBgra[di + 7];
                            if (dstA1 == 0 || a1 == 255)
                            {
                                dstBgra[di + 4] = (byte)fgB;
                                dstBgra[di + 5] = (byte)fgG;
                                dstBgra[di + 6] = (byte)fgR;
                                dstBgra[di + 7] = (byte)a1;
                            }
                            else
                            {
                                int invA = 255 - a1;
                                int outA = a1 + ((dstA1 * invA + 127) / 255);
                                if (outA > 0)
                                {
                                    dstBgra[di + 4] = (byte)((fgB * a1 * 255 + dstBgra[di + 4] * dstA1 * invA) / (outA * 255));
                                    dstBgra[di + 5] = (byte)((fgG * a1 * 255 + dstBgra[di + 5] * dstA1 * invA) / (outA * 255));
                                    dstBgra[di + 6] = (byte)((fgR * a1 * 255 + dstBgra[di + 6] * dstA1 * invA) / (outA * 255));
                                    dstBgra[di + 7] = (byte)outA;
                                }
                            }
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Renders a 480x270 BGRA32 keyed preview (4x downsampled from 1920x1080) for PGM overlay &amp; DSK card preview.
        /// </summary>
        public static unsafe void RenderPreviewBgra480(byte[] dstBgra480, byte[]? fillUyvy, byte[]? keyUyvy, bool withCheckerboard, double opacityScale = 1.0)
        {
            if (dstBgra480 == null || dstBgra480.Length < 480 * 270 * 4) return;
            if (fillUyvy == null || fillUyvy.Length < 1920 * 1080 * 2)
            {
                Array.Clear(dstBgra480, 0, dstBgra480.Length);
                return;
            }

            var keyBuf = IsLumaKeyMode ? fillUyvy : keyUyvy;
            if (keyBuf == null || keyBuf.Length < 1920 * 1080 * 2)
            {
                if (withCheckerboard)
                {
                    fixed (byte* pDst = dstBgra480)
                    {
                        for (int y = 0; y < 270; y++)
                        {
                            int dstRow = y * 480 * 4;
                            for (int x = 0; x < 480; x++)
                            {
                                int dOff = dstRow + x * 4;
                                byte chk = (((x >> 3) ^ (y >> 3)) & 1) == 0 ? (byte)28 : (byte)42;
                                pDst[dOff] = chk; pDst[dOff + 1] = chk; pDst[dOff + 2] = chk; pDst[dOff + 3] = 255;
                            }
                        }
                    }
                }
                else
                {
                    Array.Clear(dstBgra480, 0, dstBgra480.Length);
                }
                return;
            }
            var lut = _keyAlphaLut;
            bool premul = PreMultiplied;
            int opScale = (int)Math.Round(Math.Clamp(OpacityPercent * opacityScale, 0.0, 100.0) * 2.55);

            fixed (byte* pFill = fillUyvy)
            fixed (byte* pKey = keyBuf)
            fixed (byte* pLut = lut)
            fixed (byte* pDst = dstBgra480)
            {
                for (int y = 0; y < 270; y++)
                {
                    int srcRow = (y * 4) * 3840;
                    int dstRow = y * 480 * 4;
                    for (int x = 0; x < 480; x++)
                    {
                        int sOff = srcRow + (x * 4) * 2; // x*4 is always even -> exact UYVY macropixel start
                        int dOff = dstRow + x * 4;
                        int rawA = pLut[pKey[sOff + 1]];
                        int a = (rawA * opScale + 127) / 255;

                        if (a <= 0)
                        {
                            if (withCheckerboard)
                            {
                                byte chk = (((x >> 3) ^ (y >> 3)) & 1) == 0 ? (byte)28 : (byte)42;
                                pDst[dOff] = chk; pDst[dOff + 1] = chk; pDst[dOff + 2] = chk; pDst[dOff + 3] = 255;
                            }
                            else
                            {
                                pDst[dOff] = 0; pDst[dOff + 1] = 0; pDst[dOff + 2] = 0; pDst[dOff + 3] = 0;
                            }
                            continue;
                        }

                        int u = pFill[sOff] - 128;
                        int yv = pFill[sOff + 1] - 16;
                        int v = pFill[sOff + 2] - 128;
                        int c = (298 * yv) >> 8;
                        int r = Math.Clamp(c + ((409 * v) >> 8), 0, 255);
                        int g = Math.Clamp(c - ((100 * u + 208 * v) >> 8), 0, 255);
                        int b = Math.Clamp(c + ((516 * u) >> 8), 0, 255);

                        if (withCheckerboard)
                        {
                            int chk = (((x >> 3) ^ (y >> 3)) & 1) == 0 ? 28 : 42;
                            int invA = 255 - a;
                            if (premul)
                            {
                                pDst[dOff] = (byte)Math.Clamp(((chk * invA + b * opScale) >> 8), 0, 255);
                                pDst[dOff + 1] = (byte)Math.Clamp(((chk * invA + g * opScale) >> 8), 0, 255);
                                pDst[dOff + 2] = (byte)Math.Clamp(((chk * invA + r * opScale) >> 8), 0, 255);
                            }
                            else
                            {
                                pDst[dOff] = (byte)((chk * invA + b * a) / 255);
                                pDst[dOff + 1] = (byte)((chk * invA + g * a) / 255);
                                pDst[dOff + 2] = (byte)((chk * invA + r * a) / 255);
                            }
                            pDst[dOff + 3] = 255;
                        }
                        else
                        {
                            // PixelFormats.Bgra32 expects straight (non-premultiplied) RGB
                            if (premul && rawA > 0 && rawA < 255)
                            {
                                pDst[dOff] = (byte)Math.Min(255, (b * 255) / rawA);
                                pDst[dOff + 1] = (byte)Math.Min(255, (g * 255) / rawA);
                                pDst[dOff + 2] = (byte)Math.Min(255, (r * 255) / rawA);
                            }
                            else
                            {
                                pDst[dOff] = (byte)b;
                                pDst[dOff + 1] = (byte)g;
                                pDst[dOff + 2] = (byte)r;
                            }
                            pDst[dOff + 3] = (byte)a;
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Renders a 240x135 BGRA32 live monitor (8x downsampled from 1920x1080 UYVY)
        /// for inspecting the raw Fill video or processed Key matte separately.
        /// </summary>
        public static unsafe void RenderMonitorBgra240(byte[] dstBgra240, byte[]? uyvy, bool asKeyMatte)
        {
            if (dstBgra240 == null || dstBgra240.Length < 240 * 135 * 4) return;
            if (uyvy == null || uyvy.Length < 1920 * 1080 * 2)
            {
                Array.Clear(dstBgra240, 0, dstBgra240.Length);
                return;
            }

            var lut = _keyAlphaLut;
            fixed (byte* pSrc = uyvy)
            fixed (byte* pLut = lut)
            fixed (byte* pDst = dstBgra240)
            {
                for (int y = 0; y < 135; y++)
                {
                    int srcRow = (y * 8) * 3840;
                    int dstRow = y * 240 * 4;
                    for (int x = 0; x < 240; x++)
                    {
                        int sOff = srcRow + (x * 8) * 2; // x*8 is always even
                        int dOff = dstRow + x * 4;
                        if (asKeyMatte)
                        {
                            byte a = pLut[pSrc[sOff + 1]];
                            pDst[dOff] = a;
                            pDst[dOff + 1] = a;
                            pDst[dOff + 2] = a;
                            pDst[dOff + 3] = 255;
                        }
                        else
                        {
                            int u = pSrc[sOff] - 128;
                            int yv = pSrc[sOff + 1] - 16;
                            int v = pSrc[sOff + 2] - 128;
                            int c = (298 * yv) >> 8;
                            pDst[dOff] = (byte)Math.Clamp(c + ((516 * u) >> 8), 0, 255);
                            pDst[dOff + 1] = (byte)Math.Clamp(c - ((100 * u + 208 * v) >> 8), 0, 255);
                            pDst[dOff + 2] = (byte)Math.Clamp(c + ((409 * v) >> 8), 0, 255);
                            pDst[dOff + 3] = 255;
                        }
                    }
                }
            }
        }
    }
}

