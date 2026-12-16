using System;
using System.Runtime.InteropServices;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Dedicated video compositor responsible for rendering active DSK/CG overlays
    /// onto 1920x1080 BGRA (Alpha Fill+Key) and UYVY program buffers.
    /// </summary>
    internal static class ProgramCompositor
    {
        private static byte[]? _fillKeyBgraBuffer;
        private static readonly object _fillKeyRenderLock = new object();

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

