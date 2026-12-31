using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace DecklinkSwitcher
{
    public enum SpotlightZoomMode
    {
        Off = 0,
        Spotlight = 1,
        Magnifier = 2,
        ZoomIn = 3
    }

    /// <summary>
    /// Dedicated video compositor responsible for rendering active DSK/CG overlays,
    /// Fade-to-Black (FTB), Spotlight/Magnifier/Zoom-In, and UYVY/BGRA pixel blending onto 1920x1080 buffers.
    /// </summary>
    internal static class ProgramCompositor
    {
        private static byte[]? _fillKeyBgraBuffer;
        private static readonly object _fillKeyRenderLock = new object();

        public static volatile bool IsFtbActive = false;
        public static volatile bool IsFtbFading = false;
        private static readonly object _ftbLock = new object();
        private static long _ftbStartTicks = 0;
        private static double _ftbStartLevel = 0.0;

        public static void ToggleFtb()
        {
            lock (_ftbLock)
            {
                double current = GetFtbLevelLocked();
                _ftbStartLevel = current;
                _ftbStartTicks = Stopwatch.GetTimestamp();
                IsFtbActive = !IsFtbActive;
                IsFtbFading = true;
            }
        }

        public static double GetFtbLevel()
        {
            lock (_ftbLock)
            {
                return GetFtbLevelLocked();
            }
        }

        private static double GetFtbLevelLocked()
        {
            double target = IsFtbActive ? 1.0 : 0.0;
            if (!IsFtbFading) return target;

            double elapsed = (Stopwatch.GetTimestamp() - _ftbStartTicks) / (double)Stopwatch.Frequency;
            double dur = Math.Clamp(MainWindow.MixDurationSeconds, 0.1, 10.0);
            double t = Math.Clamp(elapsed / dur, 0.0, 1.0);
            if (t >= 1.0)
            {
                IsFtbFading = false;
                return target;
            }
            return _ftbStartLevel + (target - _ftbStartLevel) * t;
        }

        public static unsafe void FillUyvySpan(byte* dst, int evenPixelCount, uint uyvyPattern)
        {
            uint* p32 = (uint*)dst;
            int pairs = evenPixelCount >> 1;
            for (int i = 0; i < pairs; i++)
            {
                p32[i] = uyvyPattern;
            }
        }

        public static unsafe void ApplyFtbUyvy(byte* uyvyBuffer)
        {
            double ftb = GetFtbLevel();
            if (ftb <= 0.001) return;

            const int width = 1920;
            const int height = 1080;
            const int rowBytes = width * 2;

            if (ftb >= 0.999)
            {
                const uint blackUyvy = 0x10801080;
                Parallel.For(0, height, y =>
                {
                    FillUyvySpan(uyvyBuffer + y * rowBytes, width, blackUyvy);
                });
                return;
            }

            int keep = Math.Clamp((int)Math.Round((1.0 - ftb) * 256.0), 0, 256);
            Parallel.For(0, height, y =>
            {
                byte* row = uyvyBuffer + y * rowBytes;
                for (int x = 0; x < rowBytes; x += 4)
                {
                    row[x + 0] = (byte)(128 + (((row[x + 0] - 128) * keep) >> 8));
                    row[x + 1] = (byte)(16  + (((row[x + 1] - 16)  * keep) >> 8));
                    row[x + 2] = (byte)(128 + (((row[x + 2] - 128) * keep) >> 8));
                    row[x + 3] = (byte)(16  + (((row[x + 3] - 16)  * keep) >> 8));
                }
            });
        }

        public static unsafe void BlendPreparedRegionUyvy(byte* uyvyBuffer, int startX, int startY, int boxW, int boxH, byte[] yArr, byte[] uArr, byte[] vArr, byte[] aArr, double opacityPercent)
        {
            if (boxW <= 0 || boxH <= 0) return;
            int opacityScale = (int)Math.Round(Math.Clamp(opacityPercent, 0.0, 100.0) * 255.0 / 100.0);
            if (opacityScale <= 0) return;

            startX &= ~1;
            if (startX < 0) startX = 0;
            if (startY < 0) startY = 0;
            if (boxW > 1920)
            {
                startX = 0;
            }
            else if (startX + boxW > 1920)
            {
                startX = Math.Max(0, (1920 - boxW) & ~1);
            }
            if (boxH > 1080)
            {
                startY = 0;
            }
            else if (startY + boxH > 1080)
            {
                startY = Math.Max(0, 1080 - boxH);
            }
            int copyW = Math.Min(boxW, 1920 - startX);
            int copyH = Math.Min(boxH, 1080 - startY);
            if (copyW <= 1 || copyH <= 0) return;

            fixed (byte* pY = yArr)
            fixed (byte* pU = uArr)
            fixed (byte* pV = vArr)
            fixed (byte* pA = aArr)
            {
                for (int ly = 0; ly < copyH; ly++)
                {
                    byte* dstRow = uyvyBuffer + ((startY + ly) * 1920 + startX) * 2;
                    int rowIdx = ly * boxW;
                    for (int lx = 0; lx + 1 < copyW; lx += 2)
                    {
                        int idx0 = rowIdx + lx;
                        int idx1 = idx0 + 1;
                        int a0 = (pA[idx0] * opacityScale + 127) / 255;
                        int a1 = (pA[idx1] * opacityScale + 127) / 255;
                        if ((a0 | a1) == 0) continue;

                        int d = lx * 2;
                        if (a0 > 0)
                        {
                            dstRow[d + 1] = (byte)((pY[idx0] * a0 + dstRow[d + 1] * (255 - a0) + 127) / 255);
                        }
                        if (a1 > 0)
                        {
                            dstRow[d + 3] = (byte)((pY[idx1] * a1 + dstRow[d + 3] * (255 - a1) + 127) / 255);
                        }

                        int wSum = pA[idx0] + pA[idx1];
                        int uLogo, vLogo;
                        if (wSum > 0)
                        {
                            uLogo = (pU[idx0] * pA[idx0] + pU[idx1] * pA[idx1]) / wSum;
                            vLogo = (pV[idx0] * pA[idx0] + pV[idx1] * pA[idx1]) / wSum;
                        }
                        else
                        {
                            uLogo = 128; vLogo = 128;
                        }
                        int aChroma = (a0 + a1 + 2 * Math.Max(a0, a1)) >> 2;
                        if (aChroma > 0)
                        {
                            dstRow[d + 0] = (byte)((uLogo * aChroma + dstRow[d + 0] * (255 - aChroma) + 127) / 255);
                            dstRow[d + 2] = (byte)((vLogo * aChroma + dstRow[d + 2] * (255 - aChroma) + 127) / 255);
                        }
                    }
                }
            }
        }

        public static unsafe void BlendYuvPixelOntoBgra(byte* dstPixel, byte yVal, byte uVal, byte vVal, int a)
        {
            if (a <= 0) return;
            if (a > 255) a = 255;

            int y = yVal - 16;
            int u = uVal - 128;
            int v = vVal - 128;
            int c = 298 * y;
            int r = (c + 409 * v + 128) >> 8;
            int g = (c - 100 * u - 208 * v + 128) >> 8;
            int b = (c + 516 * u + 128) >> 8;

            byte sb = (byte)(b < 0 ? 0 : (b > 255 ? 255 : b));
            byte sg = (byte)(g < 0 ? 0 : (g > 255 ? 255 : g));
            byte sr = (byte)(r < 0 ? 0 : (r > 255 ? 255 : r));

            byte dstA = dstPixel[3];
            if (dstA == 0 || a == 255)
            {
                dstPixel[0] = sb;
                dstPixel[1] = sg;
                dstPixel[2] = sr;
                dstPixel[3] = (byte)a;
            }
            else
            {
                int invA = 255 - a;
                int outA = a + ((dstA * invA + 127) / 255);
                if (outA > 0)
                {
                    dstPixel[0] = (byte)((sb * a * 255 + dstPixel[0] * dstA * invA) / (outA * 255));
                    dstPixel[1] = (byte)((sg * a * 255 + dstPixel[1] * dstA * invA) / (outA * 255));
                    dstPixel[2] = (byte)((sr * a * 255 + dstPixel[2] * dstA * invA) / (outA * 255));
                    dstPixel[3] = (byte)outA;
                }
            }
        }

        public static unsafe void BlendPreparedRegionBgra(
            byte* bgraBuffer,
            int startX,
            int startY,
            int boxW,
            int boxH,
            byte[] yArr,
            byte[] uArr,
            byte[] vArr,
            byte[] aArr,
            double opacityPercent)
        {
            if (boxW <= 0 || boxH <= 0) return;
            int opacityScale = (int)Math.Round(Math.Clamp(opacityPercent, 0.0, 100.0) * 255.0 / 100.0);
            if (opacityScale <= 0) return;

            startX &= ~1;
            if (startX < 0) startX = 0;
            if (startY < 0) startY = 0;
            if (boxW > 1920)
            {
                startX = 0;
            }
            else if (startX + boxW > 1920)
            {
                startX = Math.Max(0, (1920 - boxW) & ~1);
            }
            if (boxH > 1080)
            {
                startY = 0;
            }
            else if (startY + boxH > 1080)
            {
                startY = Math.Max(0, 1080 - boxH);
            }
            int copyW = Math.Min(boxW, 1920 - startX);
            int copyH = Math.Min(boxH, 1080 - startY);
            if (copyW <= 0 || copyH <= 0) return;

            fixed (byte* pY = yArr, pU = uArr, pV = vArr, pA = aArr)
            {
                for (int ly = 0; ly < copyH; ly++)
                {
                    byte* dstRow = bgraBuffer + ((startY + ly) * 1920 + startX) * 4;
                    int rowIdx = ly * boxW;
                    for (int lx = 0; lx < copyW; lx++)
                    {
                        int idx = rowIdx + lx;
                        int a = (pA[idx] * opacityScale + 127) / 255;
                        if (a > 0)
                        {
                            BlendYuvPixelOntoBgra(dstRow + lx * 4, pY[idx], pU[idx], pV[idx], a);
                        }
                    }
                }
            }
        }

        public static unsafe void RenderOverlaysBgra1080(IntPtr destBgra)
        {
            if (destBgra == IntPtr.Zero) return;
            lock (_fillKeyRenderLock)
            {
                byte[] buf = RenderOverlaysBgra1080Locked();
                Marshal.Copy(buf, 0, destBgra, buf.Length);
            }
        }

        public static unsafe void RenderOverlaysBgra1080Copy(byte[] destBgra)
        {
            if (destBgra == null || destBgra.Length < 1920 * 1080 * 4) return;
            lock (_fillKeyRenderLock)
            {
                byte[] buf = RenderOverlaysBgra1080Locked();
                Buffer.BlockCopy(buf, 0, destBgra, 0, buf.Length);
            }
        }

        public static unsafe byte[] RenderOverlaysBgra1080()
        {
            lock (_fillKeyRenderLock)
            {
                byte[] buf = RenderOverlaysBgra1080Locked();
                byte[] copy = new byte[buf.Length];
                Buffer.BlockCopy(buf, 0, copy, 0, buf.Length);
                return copy;
            }
        }

        private static unsafe byte[] RenderOverlaysBgra1080Locked()
        {
            const int byteCount = 1920 * 1080 * 4;
            if (_fillKeyBgraBuffer == null || _fillKeyBgraBuffer.Length != byteCount)
                _fillKeyBgraBuffer = new byte[byteCount];
            else
                Array.Clear(_fillKeyBgraBuffer, 0, byteCount);

            fixed (byte* bgraPtr = _fillKeyBgraBuffer)
            {
                MainWindow.CompositeActiveOverlaysOntoBgra(bgraPtr);
            }

            return _fillKeyBgraBuffer;
        }

        public static unsafe void ApplyUyvyTransition1080(byte* pFrom, byte* uyvyBuffer, double progress, TransitionType type)
        {
            const int width = 1920;
            const int height = 1080;
            const int rowBytes = width * 2;
            int bw = MainWindow.WipeBorderWidth > 0 ? Math.Max(2, MainWindow.WipeBorderWidth & ~1) : 0;
            uint borderUyvy = (uint)(MainWindow.WipeBorderU | (MainWindow.WipeBorderY << 8) | (MainWindow.WipeBorderV << 16) | (MainWindow.WipeBorderY << 24));

            switch (type)
            {
                case TransitionType.WipeLR:
                {
                    int splitX = Math.Clamp((int)Math.Round(width * progress), 0, width) & ~1;
                    int splitBytes = splitX * 2;
                    int copyBytes = rowBytes - splitBytes;
                    int bx1 = Math.Max(0, splitX - bw / 2) & ~1;
                    int bx2 = Math.Min(width, bx1 + bw) & ~1;
                    int bPixels = bx2 - bx1;
                    Parallel.For(0, height, y =>
                    {
                        int rowBase = y * rowBytes;
                        if (copyBytes > 0)
                            Buffer.MemoryCopy(pFrom + rowBase + splitBytes, uyvyBuffer + rowBase + splitBytes, copyBytes, copyBytes);
                        if (bw > 0 && bPixels > 0)
                            FillUyvySpan(uyvyBuffer + rowBase + bx1 * 2, bPixels, borderUyvy);
                    });
                    break;
                }
                case TransitionType.WipeRL:
                {
                    int splitX = Math.Clamp((int)Math.Round(width * (1.0 - progress)), 0, width) & ~1;
                    int copyBytes = splitX * 2;
                    int bx1 = Math.Max(0, splitX - bw / 2) & ~1;
                    int bx2 = Math.Min(width, bx1 + bw) & ~1;
                    int bPixels = bx2 - bx1;
                    Parallel.For(0, height, y =>
                    {
                        int rowBase = y * rowBytes;
                        if (copyBytes > 0)
                            Buffer.MemoryCopy(pFrom + rowBase, uyvyBuffer + rowBase, copyBytes, copyBytes);
                        if (bw > 0 && bPixels > 0)
                            FillUyvySpan(uyvyBuffer + rowBase + bx1 * 2, bPixels, borderUyvy);
                    });
                    break;
                }
                case TransitionType.WipeTB:
                {
                    int splitY = Math.Clamp((int)Math.Round(height * progress), 0, height);
                    int copyBytes = (height - splitY) * rowBytes;
                    if (copyBytes > 0)
                    {
                        int offset = splitY * rowBytes;
                        Buffer.MemoryCopy(pFrom + offset, uyvyBuffer + offset, copyBytes, copyBytes);
                    }
                    if (bw > 0)
                    {
                        int by1 = Math.Max(0, splitY - bw / 2);
                        int by2 = Math.Min(height, by1 + bw);
                        for (int y = by1; y < by2; y++)
                            FillUyvySpan(uyvyBuffer + y * rowBytes, width, borderUyvy);
                    }
                    break;
                }
                case TransitionType.WipeBT:
                {
                    int splitY = Math.Clamp((int)Math.Round(height * (1.0 - progress)), 0, height);
                    int copyBytes = splitY * rowBytes;
                    if (copyBytes > 0)
                    {
                        Buffer.MemoryCopy(pFrom, uyvyBuffer, copyBytes, copyBytes);
                    }
                    if (bw > 0)
                    {
                        int by1 = Math.Max(0, splitY - bw / 2);
                        int by2 = Math.Min(height, by1 + bw);
                        for (int y = by1; y < by2; y++)
                            FillUyvySpan(uyvyBuffer + y * rowBytes, width, borderUyvy);
                    }
                    break;
                }
                case TransitionType.BoxOut:
                {
                    int halfW = Math.Clamp((int)Math.Round((width / 2.0) * progress), 0, width / 2) & ~1;
                    int halfH = Math.Clamp((int)Math.Round((height / 2.0) * progress), 0, height / 2);
                    int x1 = width / 2 - halfW;
                    int x2 = width / 2 + halfW;
                    int x1Bytes = x1 * 2;
                    int x2Bytes = x2 * 2;
                    int rightBytes = rowBytes - x2Bytes;
                    int y1 = height / 2 - halfH;
                    int y2 = height / 2 + halfH;
                    int outerX1 = Math.Max(0, x1 - bw) & ~1;
                    int outerX2 = Math.Min(width, x2 + bw) & ~1;
                    int outerY1 = Math.Max(0, y1 - bw);
                    int outerY2 = Math.Min(height, y2 + bw);
                    Parallel.For(0, height, y =>
                    {
                        int rowOffset = y * rowBytes;
                        if (y < y1 || y >= y2)
                        {
                            Buffer.MemoryCopy(pFrom + rowOffset, uyvyBuffer + rowOffset, rowBytes, rowBytes);
                            if (bw > 0 && y >= outerY1 && y < outerY2 && outerX2 > outerX1)
                            {
                                FillUyvySpan(uyvyBuffer + rowOffset + outerX1 * 2, outerX2 - outerX1, borderUyvy);
                            }
                        }
                        else
                        {
                            if (x1Bytes > 0) Buffer.MemoryCopy(pFrom + rowOffset, uyvyBuffer + rowOffset, x1Bytes, x1Bytes);
                            if (rightBytes > 0) Buffer.MemoryCopy(pFrom + rowOffset + x2Bytes, uyvyBuffer + rowOffset + x2Bytes, rightBytes, rightBytes);
                            if (bw > 0)
                            {
                                if (x1 > outerX1) FillUyvySpan(uyvyBuffer + rowOffset + outerX1 * 2, x1 - outerX1, borderUyvy);
                                if (outerX2 > x2) FillUyvySpan(uyvyBuffer + rowOffset + x2 * 2, outerX2 - x2, borderUyvy);
                            }
                        }
                    });
                    break;
                }
                case TransitionType.Stinger:
                {
                    var frames = MainWindow.StingerFrames1080;
                    if (frames != null && frames.Length > 0)
                    {
                        if (progress < MainWindow.StingerCutPoint)
                        {
                            Buffer.MemoryCopy(pFrom, uyvyBuffer, 1920 * 1080 * 2, 1920 * 1080 * 2);
                        }

                        int idx = Math.Clamp((int)(progress * frames.Length), 0, frames.Length - 1);
                        var ov = frames[idx];
                        BlendPreparedRegionUyvy(uyvyBuffer, 0, 0, ov.Width, ov.Height, ov.Y, ov.U, ov.V, ov.A, 100.0);
                    }
                    else
                    {
                        goto default;
                    }
                    break;
                }
                default: // Mix
                {
                    int alpha = Math.Clamp((int)Math.Round(progress * 256.0), 0, 256);
                    int invAlpha = 256 - alpha;
                    Parallel.For(0, height, y =>
                    {
                        byte* dst = uyvyBuffer + y * rowBytes;
                        byte* srcA = pFrom + y * rowBytes;
                        for (int i = 0; i < rowBytes; i++)
                        {
                            dst[i] = (byte)((srcA[i] * invAlpha + dst[i] * alpha) >> 8);
                        }
                    });
                    break;
                }
            }
        }

        public static void RgbToYuvBt709(byte r, byte g, byte b, out byte y, out byte u, out byte v)
        {
            int yv = (int)Math.Round(16.0 + 0.1826 * r + 0.6142 * g + 0.0620 * b);
            int uv = (int)Math.Round(128.0 - 0.1006 * r - 0.3386 * g + 0.4392 * b);
            int vv = (int)Math.Round(128.0 + 0.4392 * r - 0.3989 * g - 0.0403 * b);
            y = (byte)Math.Clamp(yv, 16, 235);
            u = (byte)Math.Clamp(uv, 16, 240);
            v = (byte)Math.Clamp(vv, 16, 240);
        }

        public static unsafe void BlendTickerUyvy(byte* uyvyBuffer)
        {
            var strip = MainWindow._currentTickerStrip;
            if (strip == null || strip.StripWidth <= 0 || strip.BarHeight <= 0) return;

            int barH = Math.Min(1080, strip.BarHeight);
            int stripW = strip.StripWidth;
            int startY = (int)Math.Round((1080 - barH) * (Math.Clamp(MainWindow.TickerYPercent, 0.0, 100.0) / 100.0));
            startY = Math.Clamp(startY, 0, 1080 - barH);

            double elapsed = (Stopwatch.GetTimestamp() - MainWindow._tickerStartTick) / (double)Stopwatch.Frequency;
            int scrollX = (int)(elapsed * Math.Max(10.0, MainWindow.TickerSpeedPx)) % stripW;
            if (scrollX < 0) scrollX += stripW;

            fixed (byte* pY = strip.Y, pU = strip.U, pV = strip.V, pA = strip.A)
            {
                for (int y = 0; y < barH; y++)
                {
                    byte* dstRow = uyvyBuffer + ((startY + y) * 1920 * 2);
                    int srcRowOffset = y * stripW;
                    for (int x = 0; x < 1920; x += 2)
                    {
                        int sx0 = scrollX + x;
                        if (sx0 >= stripW) sx0 -= stripW;
                        int sx1 = sx0 + 1;
                        if (sx1 >= stripW) sx1 -= stripW;

                        int sIdx0 = srcRowOffset + sx0;
                        int sIdx1 = srcRowOffset + sx1;
                        int a0 = pA[sIdx0];
                        int a1 = pA[sIdx1];
                        if ((a0 | a1) == 0) continue;

                        byte* d = dstRow + (x * 2);
                        int inv0 = 255 - a0;
                        int inv1 = 255 - a1;

                        d[1] = (byte)((d[1] * inv0 + pY[sIdx0] * a0 + 127) / 255);
                        d[3] = (byte)((d[3] * inv1 + pY[sIdx1] * a1 + 127) / 255);

                        int wSum = a0 + a1;
                        int uAvg = (pU[sIdx0] * a0 + pU[sIdx1] * a1) / wSum;
                        int vAvg = (pV[sIdx0] * a0 + pV[sIdx1] * a1) / wSum;
                        int aChroma = (a0 + a1 + 2 * Math.Max(a0, a1)) >> 2;
                        int invC = 255 - aChroma;
                        d[0] = (byte)((d[0] * invC + uAvg * aChroma + 127) / 255);
                        d[2] = (byte)((d[2] * invC + vAvg * aChroma + 127) / 255);
                    }
                }
            }
        }

        public static unsafe void BlendTickerBgra(byte* bgraBuffer)
        {
            var strip = MainWindow._currentTickerStrip;
            if (strip == null || strip.StripWidth <= 0 || strip.BarHeight <= 0) return;

            int barH = Math.Min(1080, strip.BarHeight);
            int stripW = strip.StripWidth;
            int startY = (int)Math.Round((1080 - barH) * (Math.Clamp(MainWindow.TickerYPercent, 0.0, 100.0) / 100.0));
            startY = Math.Clamp(startY, 0, 1080 - barH);

            double elapsed = (Stopwatch.GetTimestamp() - MainWindow._tickerStartTick) / (double)Stopwatch.Frequency;
            int scrollX = (int)(elapsed * Math.Max(10.0, MainWindow.TickerSpeedPx)) % stripW;
            if (scrollX < 0) scrollX += stripW;

            fixed (byte* pY = strip.Y, pU = strip.U, pV = strip.V, pA = strip.A)
            {
                for (int y = 0; y < barH; y++)
                {
                    byte* dstRow = bgraBuffer + (startY + y) * 1920 * 4;
                    int srcRowOffset = y * stripW;
                    for (int x = 0; x < 1920; x++)
                    {
                        int sx = scrollX + x;
                        if (sx >= stripW) sx -= stripW;
                        int idx = srcRowOffset + sx;
                        byte a = pA[idx];
                        if (a > 0)
                        {
                            BlendYuvPixelOntoBgra(dstRow + x * 4, pY[idx], pU[idx], pV[idx], a);
                        }
                    }
                }
            }
        }

        public static unsafe void BlendBreakingNewsUyvy(byte* uyvyBuffer)
        {
            MainWindow.GetActiveBreakingSlide(out var slide, out double wipe);
            if (slide == null) return;

            int revealW = (int)(slide.Width * wipe) & ~1;
            if (revealW <= 0) return;

            int startY = (int)Math.Round((1080 - slide.Height) * (Math.Clamp(MainWindow.BreakingNewsYPercent, 0.0, 100.0) / 100.0));
            startY = Math.Clamp(startY, 0, 1080 - slide.Height);

            fixed (byte* pY = slide.Y, pU = slide.U, pV = slide.V, pA = slide.A)
            {
                for (int y = 0; y < slide.Height; y++)
                {
                    byte* dstRow = uyvyBuffer + ((startY + y) * 1920 * 2) + (slide.StartX * 2);
                    int srcRow = y * slide.Width;
                    for (int x = 0; x < revealW; x += 2)
                    {
                        int sIdx0 = srcRow + x;
                        int sIdx1 = sIdx0 + 1;
                        int a0 = pA[sIdx0];
                        int a1 = pA[sIdx1];
                        if ((a0 | a1) == 0) continue;

                        byte* d = dstRow + (x * 2);
                        int inv0 = 255 - a0;
                        int inv1 = 255 - a1;

                        d[1] = (byte)((d[1] * inv0 + pY[sIdx0] * a0 + 127) / 255);
                        d[3] = (byte)((d[3] * inv1 + pY[sIdx1] * a1 + 127) / 255);

                        int wSum = a0 + a1;
                        int uAvg = (pU[sIdx0] * a0 + pU[sIdx1] * a1) / wSum;
                        int vAvg = (pV[sIdx0] * a0 + pV[sIdx1] * a1) / wSum;
                        int aChroma = (a0 + a1 + 2 * Math.Max(a0, a1)) >> 2;
                        int invC = 255 - aChroma;
                        d[0] = (byte)((d[0] * invC + uAvg * aChroma + 127) / 255);
                        d[2] = (byte)((d[2] * invC + vAvg * aChroma + 127) / 255);
                    }
                }
            }
        }

        public static unsafe void BlendBreakingNewsBgra(byte* bgraBuffer)
        {
            MainWindow.GetActiveBreakingSlide(out var slide, out double wipe);
            if (slide == null) return;

            int revealW = (int)(slide.Width * wipe) & ~1;
            if (revealW <= 0) return;

            int startY = (int)Math.Round((1080 - slide.Height) * (Math.Clamp(MainWindow.BreakingNewsYPercent, 0.0, 100.0) / 100.0));
            startY = Math.Clamp(startY, 0, 1080 - slide.Height);

            fixed (byte* pY = slide.Y, pU = slide.U, pV = slide.V, pA = slide.A)
            {
                for (int y = 0; y < slide.Height; y++)
                {
                    byte* dstRow = bgraBuffer + ((startY + y) * 1920 + slide.StartX) * 4;
                    int srcRow = y * slide.Width;
                    for (int x = 0; x < revealW; x++)
                    {
                        int idx = srcRow + x;
                        byte a = pA[idx];
                        if (a > 0)
                        {
                            BlendYuvPixelOntoBgra(dstRow + x * 4, pY[idx], pU[idx], pV[idx], a);
                        }
                    }
                }
            }
        }

        public static unsafe void BlendClockOverlayUyvy(byte* uyvyBuffer)
        {
            var pill = MainWindow._currentClockPill;
            if (pill == null || pill.Width <= 0 || pill.Height <= 0) return;

            int startX = (int)Math.Round((1920 - pill.Width) * (Math.Clamp(MainWindow.ClockXPercent, 0.0, 100.0) / 100.0));
            int startY = (int)Math.Round((1080 - pill.Height) * (Math.Clamp(MainWindow.ClockYPercent, 0.0, 100.0) / 100.0));
            BlendPreparedRegionUyvy(uyvyBuffer, startX, startY, pill.Width, pill.Height, pill.Y, pill.U, pill.V, pill.A, 100.0);
        }

        public static unsafe void BlendClockOverlayBgra(byte* bgraBuffer)
        {
            var pill = MainWindow._currentClockPill;
            if (pill == null || pill.Width <= 0 || pill.Height <= 0) return;

            int startX = (int)Math.Round((1920 - pill.Width) * (Math.Clamp(MainWindow.ClockXPercent, 0.0, 100.0) / 100.0));
            int startY = (int)Math.Round((1080 - pill.Height) * (Math.Clamp(MainWindow.ClockYPercent, 0.0, 100.0) / 100.0));
            BlendPreparedRegionBgra(bgraBuffer, startX, startY, pill.Width, pill.Height, pill.Y, pill.U, pill.V, pill.A, 100.0);
        }

        private static void ComputePillEntrance(int width, int height, double xPct, double yPct, long shownTicks, out int startX, out int startY, out double opacityPct)
        {
            int targetX = (int)Math.Round((1920 - width) * (Math.Clamp(xPct, 0.0, 100.0) / 100.0));
            int targetY = (int)Math.Round((1080 - height) * (Math.Clamp(yPct, 0.0, 100.0) / 100.0));
            startX = targetX;
            startY = targetY;
            opacityPct = 100.0;

            if (shownTicks <= 0 || !MainWindow.DskAnimationsEnabled) return;
            double elapsed = (Stopwatch.GetTimestamp() - shownTicks) / (double)Stopwatch.Frequency;
            const double animDuration = 0.32;
            if (elapsed < 0 || elapsed >= animDuration) return;

            double u = Math.Clamp(elapsed / animDuration, 0.0, 1.0);
            double ease = 1.0 - Math.Pow(1.0 - u, 3.0); // cubic ease-out
            double remain = 1.0 - ease;
            opacityPct = Math.Clamp(ease * 100.0, 5.0, 100.0);

            if (xPct <= 35.0)
                startX = targetX - (int)Math.Round(90.0 * remain);
            else if (xPct >= 65.0)
                startX = targetX + (int)Math.Round(90.0 * remain);
            else if (yPct >= 50.0)
                startY = targetY + (int)Math.Round(56.0 * remain);
            else
                startY = targetY - (int)Math.Round(56.0 * remain);
        }

        public static unsafe void BlendPositionedPillUyvy(byte* uyvyBuffer, MainWindow.PreparedClockPill? pill, double xPct, double yPct, long shownTicks = 0)
        {
            if (pill == null || pill.Width <= 0 || pill.Height <= 0) return;
            ComputePillEntrance(pill.Width, pill.Height, xPct, yPct, shownTicks, out int startX, out int startY, out double opacityPct);
            BlendPreparedRegionUyvy(uyvyBuffer, startX, startY, pill.Width, pill.Height, pill.Y, pill.U, pill.V, pill.A, opacityPct);
        }

        public static unsafe void BlendPositionedPillBgra(byte* bgraBuffer, MainWindow.PreparedClockPill? pill, double xPct, double yPct, long shownTicks = 0)
        {
            if (pill == null || pill.Width <= 0 || pill.Height <= 0) return;
            ComputePillEntrance(pill.Width, pill.Height, xPct, yPct, shownTicks, out int startX, out int startY, out double opacityPct);
            BlendPreparedRegionBgra(bgraBuffer, startX, startY, pill.Width, pill.Height, pill.Y, pill.U, pill.V, pill.A, opacityPct);
        }

        public static unsafe void BlendPipOverlayUyvy(byte* uyvyBuffer)
        {
            if (string.IsNullOrWhiteSpace(MainWindow.PipSource)) return;
            byte[]? srcUyvy = CallReturnBridge.ResolveCustomReturnUyvy1080?.Invoke(MainWindow.PipSource);
            if (srcUyvy == null || srcUyvy.Length < 1920 * 1080 * 2) return;

            double sizePct = Math.Clamp(MainWindow.PipSizePercent, 12.0, 50.0) / 100.0;
            int cropL = (int)Math.Round(1920 * Math.Clamp(MainWindow.PipCropLeft, 0.0, 45.0) / 100.0) & ~1;
            int cropR = (int)Math.Round(1920 * Math.Clamp(MainWindow.PipCropRight, 0.0, 45.0) / 100.0) & ~1;
            int cropT = (int)Math.Round(1080 * Math.Clamp(MainWindow.PipCropTop, 0.0, 45.0) / 100.0);
            int cropB = (int)Math.Round(1080 * Math.Clamp(MainWindow.PipCropBottom, 0.0, 45.0) / 100.0);
            int srcW = Math.Max(32, 1920 - cropL - cropR) & ~1;
            int srcH = Math.Max(32, 1080 - cropT - cropB);

            int dstH = Math.Clamp((int)Math.Round(1080 * sizePct), 64, 540);
            int dstW = Math.Clamp((int)Math.Round(dstH * (srcW / (double)srcH)), 64, 960) & ~1;
            int dstX = (int)Math.Round((1920 - dstW) * (Math.Clamp(MainWindow.PipXPercent, 0.0, 100.0) / 100.0)) & ~1;
            int dstY = (int)Math.Round((1080 - dstH) * (Math.Clamp(MainWindow.PipYPercent, 0.0, 100.0) / 100.0));
            dstX = Math.Clamp(dstX, 0, 1920 - dstW) & ~1;
            dstY = Math.Clamp(dstY, 0, 1080 - dstH);

            int border = (int)Math.Clamp(Math.Round(MainWindow.PipBorderPx), 0, 12);
            var bCol = MainWindow.ParseMediaColor(MainWindow.PipBorderColorHex, System.Windows.Media.Colors.White);
            RgbToYuvBt709(bCol.R, bCol.G, bCol.B, out byte brY, out byte brU, out byte brV);
            int alpha = (int)Math.Clamp(Math.Round(256.0 * Math.Clamp(MainWindow.PipOpacityPercent, 20.0, 100.0) / 100.0), 1, 256);
            int invAlpha = 256 - alpha;

            fixed (byte* srcPtr = srcUyvy)
            {
                for (int y = 0; y < dstH; y++)
                {
                    int outY = dstY + y;
                    byte* dstRow = uyvyBuffer + outY * 3840 + dstX * 2;
                    bool isVertBorder = border > 0 && (y < border || y >= dstH - border);
                    int sy = cropT + (y * srcH) / dstH;
                    byte* srcRow = srcPtr + sy * 3840;

                    for (int x = 0; x < dstW; x += 2)
                    {
                        bool isBorder = isVertBorder || (border > 0 && (x < border || x >= dstW - border));
                        byte sU, sY0, sV, sY1;
                        if (isBorder)
                        {
                            sU = brU; sY0 = brY; sV = brV; sY1 = brY;
                        }
                        else
                        {
                            int sx = (cropL + (x * srcW) / dstW) & ~1;
                            int sOff = sx * 2;
                            sU = srcRow[sOff];
                            sY0 = srcRow[sOff + 1];
                            sV = srcRow[sOff + 2];
                            sY1 = srcRow[sOff + 3];
                        }

                        int dOff = x * 2;
                        if (alpha >= 256)
                        {
                            dstRow[dOff] = sU;
                            dstRow[dOff + 1] = sY0;
                            dstRow[dOff + 2] = sV;
                            dstRow[dOff + 3] = sY1;
                        }
                        else
                        {
                            dstRow[dOff] = (byte)((dstRow[dOff] * invAlpha + sU * alpha) >> 8);
                            dstRow[dOff + 1] = (byte)((dstRow[dOff + 1] * invAlpha + sY0 * alpha) >> 8);
                            dstRow[dOff + 2] = (byte)((dstRow[dOff + 2] * invAlpha + sV * alpha) >> 8);
                            dstRow[dOff + 3] = (byte)((dstRow[dOff + 3] * invAlpha + sY1 * alpha) >> 8);
                        }
                    }
                }
            }
        }

        // ==================== SPOTLIGHT, MAGNIFIER & ZOOM-IN ====================
        private static readonly object _spotLock = new object();
        private static SpotlightZoomMode _spotMode = SpotlightZoomMode.Off;
        private static bool _spotPressed = false;
        private static float _spotX = 0.5f;
        private static float _spotY = 0.5f;
        private static float _spotZoom = 2.2f;
        private static float _spotRadiusNorm = 0.14f;
        private static double _spotLevel = 0.0;
        private static long _spotLastTick = Stopwatch.GetTimestamp();
        private static byte[]? _zoomScratchUyvy;
        private static byte[]? _zoomScratchBgra480;

        public static bool IsSpotlightZoomActive
        {
            get
            {
                lock (_spotLock)
                {
                    return _spotMode != SpotlightZoomMode.Off && (_spotPressed || _spotLevel > 0.004);
                }
            }
        }

        public static void SetSpotlightTarget(SpotlightZoomMode mode, float nx, float ny, bool isPressed, float zoomFactor = 2.2f, float radiusNorm = 0.14f)
        {
            lock (_spotLock)
            {
                UpdateSpotlightLevelLocked();
                _spotMode = mode;
                _spotX = Math.Clamp(nx, 0f, 1f);
                _spotY = Math.Clamp(ny, 0f, 1f);
                _spotPressed = isPressed;
                _spotZoom = Math.Clamp(zoomFactor, 1.3f, 4.0f);
                _spotRadiusNorm = Math.Clamp(radiusNorm, 0.06f, 0.35f);
            }
        }

        private static double UpdateSpotlightLevelLocked()
        {
            long now = Stopwatch.GetTimestamp();
            double dt = Math.Clamp((now - _spotLastTick) / (double)Stopwatch.Frequency, 0.0, 0.15);
            _spotLastTick = now;

            const double speed = 4.8; // ~210ms smooth ease
            if (_spotPressed && _spotMode != SpotlightZoomMode.Off)
                _spotLevel = Math.Min(1.0, _spotLevel + dt * speed);
            else
                _spotLevel = Math.Max(0.0, _spotLevel - dt * speed);

            // Smoothstep
            double t = _spotLevel;
            return t * t * (3.0 - 2.0 * t);
        }

        private static void SnapshotSpotlightState(out SpotlightZoomMode mode, out double eased, out float cx, out float cy, out float zoom, out float radNorm)
        {
            lock (_spotLock)
            {
                eased = UpdateSpotlightLevelLocked();
                mode = _spotMode;
                cx = _spotX;
                cy = _spotY;
                zoom = _spotZoom;
                radNorm = _spotRadiusNorm;
            }
        }

        public static unsafe void ApplySpotlightZoomUyvy(byte* uyvyBuffer)
        {
            if (uyvyBuffer == null) return;
            SnapshotSpotlightState(out var mode, out double eased, out float nx, out float ny, out float maxZoom, out float radNorm);
            if (mode == SpotlightZoomMode.Off || eased <= 0.004) return;

            const int width = 1920;
            const int height = 1080;
            const int rowBytes = width * 2;
            int cx = (int)Math.Round(nx * width);
            int cy = (int)Math.Round(ny * height);

            if (mode == SpotlightZoomMode.Spotlight)
            {
                float radius = radNorm * height;
                float feather = 38f;
                float rInner = Math.Max(10f, radius - feather);
                float rOuter = radius + feather;
                float rInnerSq = rInner * rInner;
                float rOuterSq = rOuter * rOuter;
                int minDimKeep = Math.Clamp((int)Math.Round((1.0 - 0.72 * eased) * 256.0), 40, 256);

                Parallel.For(0, height, y =>
                {
                    byte* row = uyvyBuffer + y * rowBytes;
                    float dy = y - cy;
                    float dySq = dy * dy;
                    for (int x = 0; x < width; x += 2)
                    {
                        float dx = x - cx;
                        float dSq = dx * dx + dySq;
                        if (dSq <= rInnerSq) continue;

                        int keep;
                        if (dSq >= rOuterSq)
                        {
                            keep = minDimKeep;
                        }
                        else
                        {
                            float d = MathF.Sqrt(dSq);
                            float f = Math.Clamp((d - rInner) / (rOuter - rInner), 0f, 1f);
                            keep = (int)(256 - (256 - minDimKeep) * f);
                        }

                        int off = x * 2;
                        row[off + 0] = (byte)(128 + (((row[off + 0] - 128) * keep) >> 8));
                        row[off + 1] = (byte)(16 + (((row[off + 1] - 16) * keep) >> 8));
                        row[off + 2] = (byte)(128 + (((row[off + 2] - 128) * keep) >> 8));
                        row[off + 3] = (byte)(16 + (((row[off + 3] - 16) * keep) >> 8));
                    }
                });
                return;
            }

            if (_zoomScratchUyvy == null || _zoomScratchUyvy.Length != width * height * 2)
                _zoomScratchUyvy = new byte[width * height * 2];

            fixed (byte* scratchPtr = _zoomScratchUyvy)
            {
                Buffer.MemoryCopy(uyvyBuffer, scratchPtr, _zoomScratchUyvy.Length, _zoomScratchUyvy.Length);
                byte* srcBase = scratchPtr;

                if (mode == SpotlightZoomMode.ZoomIn)
                {
                    double z = 1.0 + (maxZoom - 1.0) * eased;
                    double srcW = width / z;
                    double srcH = height / z;
                    double x0 = Math.Clamp(nx * width - srcW * 0.5, 0.0, width - srcW);
                    double y0 = Math.Clamp(ny * height - srcH * 0.5, 0.0, height - srcH);

                    Parallel.For(0, height, y =>
                    {
                        int sy = Math.Clamp((int)(y0 + (y * srcH) / height), 0, height - 1);
                        byte* sRow = srcBase + sy * rowBytes;
                        byte* dRow = uyvyBuffer + y * rowBytes;
                        for (int x = 0; x < width; x += 2)
                        {
                            int sx = Math.Clamp(((int)(x0 + (x * srcW) / width)) & ~1, 0, width - 2);
                            int sOff = sx * 2;
                            int dOff = x * 2;
                            dRow[dOff + 0] = sRow[sOff + 0];
                            dRow[dOff + 1] = sRow[sOff + 1];
                            dRow[dOff + 2] = sRow[sOff + 2];
                            dRow[dOff + 3] = sRow[sOff + 3];
                        }
                    });
                }
                else if (mode == SpotlightZoomMode.Magnifier)
                {
                    double z = 1.0 + (maxZoom - 1.0) * eased;
                    int r = (int)Math.Round(radNorm * height * eased);
                    if (r < 8) return;
                    int rOuter = r + 5;
                    int rSq = r * r;
                    int rOuterSq = rOuter * rOuter;
                    int yStart = Math.Max(0, cy - rOuter);
                    int yEnd = Math.Min(height - 1, cy + rOuter);
                    int xStart = Math.Max(0, (cx - rOuter) & ~1);
                    int xEnd = Math.Min(width - 2, (cx + rOuter) & ~1);

                    for (int y = yStart; y <= yEnd; y++)
                    {
                        int dy = y - cy;
                        int dySq = dy * dy;
                        int sy = Math.Clamp((int)Math.Round(cy + dy / z), 0, height - 1);
                        byte* sRow = srcBase + sy * rowBytes;
                        byte* dRow = uyvyBuffer + y * rowBytes;

                        for (int x = xStart; x <= xEnd; x += 2)
                        {
                            int dx = x - cx;
                            int dSq = dx * dx + dySq;
                            if (dSq > rOuterSq) continue;

                            int dOff = x * 2;
                            if (dSq >= rSq)
                            {
                                // Crisp white loupe ring
                                dRow[dOff + 0] = 128;
                                dRow[dOff + 1] = 235;
                                dRow[dOff + 2] = 128;
                                dRow[dOff + 3] = 235;
                            }
                            else
                            {
                                int sx = Math.Clamp(((int)Math.Round(cx + dx / z)) & ~1, 0, width - 2);
                                int sOff = sx * 2;
                                dRow[dOff + 0] = sRow[sOff + 0];
                                dRow[dOff + 1] = sRow[sOff + 1];
                                dRow[dOff + 2] = sRow[sOff + 2];
                                dRow[dOff + 3] = sRow[sOff + 3];
                            }
                        }
                    }
                }
            }
        }

        private static readonly object _zoomBgraLock = new object();

        public static unsafe byte[] ApplySpotlightZoomBgra480(byte[] bgra480)
        {
            SnapshotSpotlightState(out var mode, out double eased, out float nx, out float ny, out float maxZoom, out float radNorm);
            if (mode == SpotlightZoomMode.Off || eased <= 0.004) return bgra480;

            const int width = 480;
            const int height = 270;
            const int len = width * height * 4;
            byte[] result = new byte[len];
            lock (_zoomBgraLock)
            {
                if (_zoomScratchBgra480 == null || _zoomScratchBgra480.Length != len)
                    _zoomScratchBgra480 = new byte[len];
                Buffer.BlockCopy(bgra480, 0, _zoomScratchBgra480, 0, len);

                int cx = (int)Math.Round(nx * width);
                int cy = (int)Math.Round(ny * height);

                fixed (byte* srcBase = bgra480, dstBase = _zoomScratchBgra480)
                {
                if (mode == SpotlightZoomMode.Spotlight)
                {
                    float radius = radNorm * height;
                    float feather = 10f;
                    float rInner = Math.Max(3f, radius - feather);
                    float rOuter = radius + feather;
                    float rInnerSq = rInner * rInner;
                    float rOuterSq = rOuter * rOuter;
                    int minKeep = Math.Clamp((int)Math.Round((1.0 - 0.72 * eased) * 256.0), 40, 256);

                    for (int y = 0; y < height; y++)
                    {
                        float dy = y - cy;
                        float dySq = dy * dy;
                        byte* row = dstBase + y * width * 4;
                        for (int x = 0; x < width; x++)
                        {
                            float dx = x - cx;
                            float dSq = dx * dx + dySq;
                            if (dSq <= rInnerSq) continue;

                            int keep = dSq >= rOuterSq
                                ? minKeep
                                : (int)(256 - (256 - minKeep) * Math.Clamp((MathF.Sqrt(dSq) - rInner) / (rOuter - rInner), 0f, 1f));
                            int off = x * 4;
                            row[off + 0] = (byte)((row[off + 0] * keep) >> 8);
                            row[off + 1] = (byte)((row[off + 1] * keep) >> 8);
                            row[off + 2] = (byte)((row[off + 2] * keep) >> 8);
                        }
                    }
                }
                else if (mode == SpotlightZoomMode.ZoomIn)
                {
                    double z = 1.0 + (maxZoom - 1.0) * eased;
                    double srcW = width / z;
                    double srcH = height / z;
                    double x0 = Math.Clamp(nx * width - srcW * 0.5, 0.0, width - srcW);
                    double y0 = Math.Clamp(ny * height - srcH * 0.5, 0.0, height - srcH);

                    for (int y = 0; y < height; y++)
                    {
                        int sy = Math.Clamp((int)(y0 + (y * srcH) / height), 0, height - 1);
                        uint* sRow = (uint*)(srcBase + sy * width * 4);
                        uint* dRow = (uint*)(dstBase + y * width * 4);
                        for (int x = 0; x < width; x++)
                        {
                            int sx = Math.Clamp((int)(x0 + (x * srcW) / width), 0, width - 1);
                            dRow[x] = sRow[sx];
                        }
                    }
                }
                else if (mode == SpotlightZoomMode.Magnifier)
                {
                    double z = 1.0 + (maxZoom - 1.0) * eased;
                    int r = (int)Math.Round(radNorm * height * eased);
                    if (r >= 2)
                    {
                        int rOuter = r + 2;
                        int rSq = r * r;
                        int rOuterSq = rOuter * rOuter;
                        int yStart = Math.Max(0, cy - rOuter);
                        int yEnd = Math.Min(height - 1, cy + rOuter);
                        int xStart = Math.Max(0, cx - rOuter);
                        int xEnd = Math.Min(width - 1, cx + rOuter);

                        for (int y = yStart; y <= yEnd; y++)
                        {
                            int dy = y - cy;
                            int dySq = dy * dy;
                            int sy = Math.Clamp((int)Math.Round(cy + dy / z), 0, height - 1);
                            uint* sRow = (uint*)(srcBase + sy * width * 4);
                            uint* dRow = (uint*)(dstBase + y * width * 4);
                            for (int x = xStart; x <= xEnd; x++)
                            {
                                int dx = x - cx;
                                int dSq = dx * dx + dySq;
                                if (dSq > rOuterSq) continue;
                                if (dSq >= rSq)
                                {
                                    dRow[x] = 0xFFFFFFFFu;
                                }
                                else
                                {
                                    int sx = Math.Clamp((int)Math.Round(cx + dx / z), 0, width - 1);
                                    dRow[x] = sRow[sx];
                                }
                            }
                        }
                    }
                }
                }
                Buffer.BlockCopy(_zoomScratchBgra480, 0, result, 0, len);
            }
            return result;
        }

        public static unsafe void BlendCreditsUyvy(byte* uyvyBuffer)
        {
            var roll = MainWindow._currentCreditsRoll;
            if (roll == null || roll.Width <= 0 || roll.Height <= 0) return;

            int span = 1080 + roll.Height;
            double offsetPx = MainWindow.GetCreditsOffsetPx(roll.Height);
            if (!MainWindow.CreditsLoop && offsetPx >= span)
                return;

            int screenTopY = (int)Math.Round(1080.0 - offsetPx);
            int opacityScale = (int)Math.Round(Math.Clamp(MainWindow.CreditsOpacityPercent, 0.0, 100.0) * 255.0 / 100.0);
            if (opacityScale <= 0) return;

            int yStart = Math.Max(0, screenTopY);
            int yEnd = Math.Min(1080, screenTopY + roll.Height);
            if (yStart >= yEnd) return;

            fixed (byte* pY = roll.Y, pU = roll.U, pV = roll.V, pA = roll.A)
            {
                for (int sy = yStart; sy < yEnd; sy++)
                {
                    int ry = sy - screenTopY;
                    int srcRow = ry * roll.Width;
                    byte* dstRow = uyvyBuffer + (sy * 1920 + roll.StartX) * 2;
                    for (int lx = 0; lx + 1 < roll.Width; lx += 2)
                    {
                        int idx0 = srcRow + lx;
                        int idx1 = idx0 + 1;
                        int a0 = (pA[idx0] * opacityScale + 127) / 255;
                        int a1 = (pA[idx1] * opacityScale + 127) / 255;
                        if ((a0 | a1) == 0) continue;

                        int d = lx * 2;
                        if (a0 > 0) dstRow[d + 1] = (byte)((pY[idx0] * a0 + dstRow[d + 1] * (255 - a0) + 127) / 255);
                        if (a1 > 0) dstRow[d + 3] = (byte)((pY[idx1] * a1 + dstRow[d + 3] * (255 - a1) + 127) / 255);

                        int wSum = pA[idx0] + pA[idx1];
                        int uAvg = wSum > 0 ? (pU[idx0] * pA[idx0] + pU[idx1] * pA[idx1]) / wSum : 128;
                        int vAvg = wSum > 0 ? (pV[idx0] * pA[idx0] + pV[idx1] * pA[idx1]) / wSum : 128;
                        int aC = (a0 + a1 + 2 * Math.Max(a0, a1)) >> 2;
                        if (aC > 0)
                        {
                            dstRow[d + 0] = (byte)((uAvg * aC + dstRow[d + 0] * (255 - aC) + 127) / 255);
                            dstRow[d + 2] = (byte)((vAvg * aC + dstRow[d + 2] * (255 - aC) + 127) / 255);
                        }
                    }
                }
            }
        }

        public static unsafe void BlendCreditsBgra(byte* bgraBuffer)
        {
            var roll = MainWindow._currentCreditsRoll;
            if (roll == null || roll.Width <= 0 || roll.Height <= 0) return;

            int span = 1080 + roll.Height;
            double offsetPx = MainWindow.GetCreditsOffsetPx(roll.Height);
            if (!MainWindow.CreditsLoop && offsetPx >= span)
                return;

            int screenTopY = (int)Math.Round(1080.0 - offsetPx);
            int opacityScale = (int)Math.Round(Math.Clamp(MainWindow.CreditsOpacityPercent, 0.0, 100.0) * 255.0 / 100.0);
            if (opacityScale <= 0) return;

            int yStart = Math.Max(0, screenTopY);
            int yEnd = Math.Min(1080, screenTopY + roll.Height);
            if (yStart >= yEnd) return;

            fixed (byte* pY = roll.Y, pU = roll.U, pV = roll.V, pA = roll.A)
            {
                for (int sy = yStart; sy < yEnd; sy++)
                {
                    int ry = sy - screenTopY;
                    int srcRow = ry * roll.Width;
                    byte* dstRow = bgraBuffer + (sy * 1920 + roll.StartX) * 4;
                    for (int lx = 0; lx < roll.Width; lx++)
                    {
                        int idx = srcRow + lx;
                        int a = (pA[idx] * opacityScale + 127) / 255;
                        if (a > 0)
                            BlendYuvPixelOntoBgra(dstRow + lx * 4, pY[idx], pU[idx], pV[idx], a);
                    }
                }
            }
        }

        public static unsafe void BlendTeleprompterUyvy(byte* uyvyBuffer)
        {
            var (roll, offsetPx) = TeleprompterState.GetPgmRenderState();
            if (roll == null || roll.Width <= 0 || roll.Height <= 0) return;

            int opScale = (int)Math.Round(Math.Clamp(TeleprompterState.OpacityPercent, 0.0, 100.0) * 2.55);
            if (opScale <= 0) return;
            bool mirror = TeleprompterState.MirrorHorizontal;

            int screenTopY = (int)Math.Round(120.0 - offsetPx);
            int yStart = Math.Max(0, screenTopY);
            int yEnd = Math.Min(1080, screenTopY + roll.Height);
            if (yStart >= yEnd) return;

            fixed (byte* pY = roll.Y, pU = roll.U, pV = roll.V, pA = roll.A)
            {
                for (int sy = yStart; sy < yEnd; sy++)
                {
                    int srcRow = (sy - screenTopY) * roll.Width;
                    byte* dstRow = uyvyBuffer + (sy * 1920 + roll.StartX) * 2;
                    for (int lx = 0; lx + 1 < roll.Width; lx += 2)
                    {
                        int idx0 = mirror ? (srcRow + (roll.Width - 1 - lx)) : (srcRow + lx);
                        int idx1 = mirror ? (srcRow + (roll.Width - 2 - lx)) : (srcRow + lx + 1);
                        int a0 = (pA[idx0] * opScale) / 255;
                        int a1 = (pA[idx1] * opScale) / 255;
                        if ((a0 | a1) == 0) continue;

                        int d = lx * 2;
                        if (a0 > 0) dstRow[d + 1] = (byte)((pY[idx0] * a0 + dstRow[d + 1] * (255 - a0) + 127) / 255);
                        if (a1 > 0) dstRow[d + 3] = (byte)((pY[idx1] * a1 + dstRow[d + 3] * (255 - a1) + 127) / 255);

                        int wSum = a0 + a1;
                        int uAvg = wSum > 0 ? (pU[idx0] * a0 + pU[idx1] * a1) / wSum : 128;
                        int vAvg = wSum > 0 ? (pV[idx0] * a0 + pV[idx1] * a1) / wSum : 128;
                        int aC = (a0 + a1 + 2 * Math.Max(a0, a1)) >> 2;
                        if (aC > 0)
                        {
                            dstRow[d + 0] = (byte)((uAvg * aC + dstRow[d + 0] * (255 - aC) + 127) / 255);
                            dstRow[d + 2] = (byte)((vAvg * aC + dstRow[d + 2] * (255 - aC) + 127) / 255);
                        }
                    }
                }
            }
        }

        public static unsafe void BlendTeleprompterBgra(byte* bgraBuffer)
        {
            var (roll, offsetPx) = TeleprompterState.GetPgmRenderState();
            if (roll == null || roll.Width <= 0 || roll.Height <= 0) return;

            int opScale = (int)Math.Round(Math.Clamp(TeleprompterState.OpacityPercent, 0.0, 100.0) * 2.55);
            if (opScale <= 0) return;
            bool mirror = TeleprompterState.MirrorHorizontal;

            int screenTopY = (int)Math.Round(120.0 - offsetPx);
            int yStart = Math.Max(0, screenTopY);
            int yEnd = Math.Min(1080, screenTopY + roll.Height);
            if (yStart >= yEnd) return;

            fixed (byte* pY = roll.Y, pU = roll.U, pV = roll.V, pA = roll.A)
            {
                for (int sy = yStart; sy < yEnd; sy++)
                {
                    int srcRow = (sy - screenTopY) * roll.Width;
                    byte* dstRow = bgraBuffer + (sy * 1920 + roll.StartX) * 4;
                    for (int lx = 0; lx < roll.Width; lx++)
                    {
                        int idx = mirror ? (srcRow + (roll.Width - 1 - lx)) : (srcRow + lx);
                        byte a = (byte)((pA[idx] * opScale) / 255);
                        if (a > 0)
                            BlendYuvPixelOntoBgra(dstRow + lx * 4, pY[idx], pU[idx], pV[idx], a);
                    }
                }
            }
        }
    }
}

