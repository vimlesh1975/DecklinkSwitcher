using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Dedicated video compositor responsible for rendering active DSK/CG overlays,
    /// Fade-to-Black (FTB), and UYVY/BGRA pixel blending onto 1920x1080 buffers.
    /// </summary>
    internal static class ProgramCompositor
    {
        private static byte[]? _fillKeyBgraBuffer;
        private static readonly object _fillKeyRenderLock = new object();

        public static volatile bool IsFtbActive = false;
        public static volatile bool IsFtbFading = false;
        private static long _ftbStartTicks = 0;
        private static double _ftbStartLevel = 0.0;

        public static void ToggleFtb()
        {
            double current = GetFtbLevel();
            _ftbStartLevel = current;
            _ftbStartTicks = Stopwatch.GetTimestamp();
            IsFtbActive = !IsFtbActive;
            IsFtbFading = true;
        }

        public static double GetFtbLevel()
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
            if (startX + boxW > 1920) startX = (1920 - boxW) & ~1;
            if (startY + boxH > 1080) startY = 1080 - boxH;

            fixed (byte* pY = yArr)
            fixed (byte* pU = uArr)
            fixed (byte* pV = vArr)
            fixed (byte* pA = aArr)
            {
                for (int ly = 0; ly < boxH; ly++)
                {
                    byte* dstRow = uyvyBuffer + ((startY + ly) * 1920 + startX) * 2;
                    int rowIdx = ly * boxW;
                    for (int lx = 0; lx + 1 < boxW; lx += 2)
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
            if (startX + boxW > 1920) startX = (1920 - boxW) & ~1;
            if (startY + boxH > 1080) startY = 1080 - boxH;

            fixed (byte* pY = yArr, pU = uArr, pV = vArr, pA = aArr)
            {
                for (int ly = 0; ly < boxH; ly++)
                {
                    byte* dstRow = bgraBuffer + ((startY + ly) * 1920 + startX) * 4;
                    int rowIdx = ly * boxW;
                    for (int lx = 0; lx < boxW; lx++)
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

        public static void RenderOverlaysBgra1080(IntPtr destBgra)
        {
            if (destBgra == IntPtr.Zero) return;
            byte[] buf = RenderOverlaysBgra1080();
            Marshal.Copy(buf, 0, destBgra, buf.Length);
        }

        public static unsafe byte[] RenderOverlaysBgra1080()
        {
            lock (_fillKeyRenderLock)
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
        }
    }
}

