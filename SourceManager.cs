using System;
using System.Threading.Tasks;
using DeckLinkAPI;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Shared source format parsing and pixel conversion helpers decoupled from the MainWindow UI.
    /// </summary>
    internal static class SourceManager
    {
        public static _BMDDisplayMode ParseDisplayMode(string formatStr)
        {
            if (string.IsNullOrEmpty(formatStr)) return _BMDDisplayMode.bmdModeHD1080i50;
            if (formatStr.Contains("PAL")) return _BMDDisplayMode.bmdModePAL;
            if (formatStr.Contains("NTSC")) return _BMDDisplayMode.bmdModeNTSC;
            if (formatStr.Contains("1080i 59.94")) return _BMDDisplayMode.bmdModeHD1080i5994;
            if (formatStr.Contains("1080p 60")) return _BMDDisplayMode.bmdModeHD1080p6000;
            if (formatStr.Contains("1080p 59.94")) return _BMDDisplayMode.bmdModeHD1080p5994;
            if (formatStr.Contains("1080p 50")) return _BMDDisplayMode.bmdModeHD1080p50;
            if (formatStr.Contains("1080p 30")) return _BMDDisplayMode.bmdModeHD1080p30;
            if (formatStr.Contains("1080p 29.97")) return _BMDDisplayMode.bmdModeHD1080p2997;
            if (formatStr.Contains("1080p")) return _BMDDisplayMode.bmdModeHD1080p25;
            if (formatStr.Contains("720p 59.94")) return _BMDDisplayMode.bmdModeHD720p5994;
            if (formatStr.Contains("720p")) return _BMDDisplayMode.bmdModeHD720p50;
            return _BMDDisplayMode.bmdModeHD1080i50;
        }

        public static unsafe void ConvertUyvy1080ToBgra1080(byte[] uyvy, byte[] bgra)
        {
            const int width = 1920;
            const int height = 1080;
            fixed (byte* srcBase = uyvy)
            fixed (byte* dstBase = bgra)
            {
                byte* pSrcBase = srcBase;
                byte* pDstBase = dstBase;
                Parallel.For(0, height, MainWindow.Parallel4, y =>
                {
                    byte* src = pSrcBase + y * width * 2;
                    byte* dst = pDstBase + y * width * 4;
                    for (int x = 0; x < width; x += 2)
                    {
                        int u = src[0] - 128;
                        int y0 = src[1] - 16;
                        int v = src[2] - 128;
                        int y1 = src[3] - 16;

                        int c0 = 298 * y0;
                        int c1 = 298 * y1;
                        int rDelta = 409 * v + 128;
                        int gDelta = -100 * u - 208 * v + 128;
                        int bDelta = 516 * u + 128;

                        int r0 = (c0 + rDelta) >> 8;
                        int g0 = (c0 + gDelta) >> 8;
                        int b0 = (c0 + bDelta) >> 8;

                        int r1 = (c1 + rDelta) >> 8;
                        int g1 = (c1 + gDelta) >> 8;
                        int b1 = (c1 + bDelta) >> 8;

                        dst[0] = (byte)(b0 < 0 ? 0 : (b0 > 255 ? 255 : b0));
                        dst[1] = (byte)(g0 < 0 ? 0 : (g0 > 255 ? 255 : g0));
                        dst[2] = (byte)(r0 < 0 ? 0 : (r0 > 255 ? 255 : r0));
                        dst[3] = 255;

                        dst[4] = (byte)(b1 < 0 ? 0 : (b1 > 255 ? 255 : b1));
                        dst[5] = (byte)(g1 < 0 ? 0 : (g1 > 255 ? 255 : g1));
                        dst[6] = (byte)(r1 < 0 ? 0 : (r1 > 255 ? 255 : r1));
                        dst[7] = 255;

                        src += 4;
                        dst += 8;
                    }
                });
            }
        }

        private static byte[]? _softwareDeckLinkUyvyBuffer;
        private static readonly object _softwareDeckLinkLock = new object();

        public static void ScheduleSoftwareDeckLinkFrame(object inputFrame, IDeckLinkAudioInputPacket audioPacket, float inputVolume)
        {
            int width = DeckLinkFrameCompat.GetWidth(inputFrame);
            int height = DeckLinkFrameCompat.GetHeight(inputFrame);
            int rowBytes = DeckLinkFrameCompat.GetRowBytes(inputFrame);

            uint audioSampleCount = audioPacket != null ? (uint)audioPacket.GetSampleFrameCount() : 1920;
            IntPtr modifiedAudioBuffer = MainWindow.MixAudio(audioSampleCount, MainWindow.ActiveSourceType, MainWindow.ActiveInputName, "software-decklink-output");

            byte[]? uyvyBytes = null;
            if (OutputManager.HasAnyActiveVideoOutput() || MainWindow.IsMixEnabled || MainWindow.IsFtbActive)
            {
                lock (_softwareDeckLinkLock)
                {
                    if (_softwareDeckLinkUyvyBuffer == null || _softwareDeckLinkUyvyBuffer.Length != 1920 * 1080 * 2)
                    {
                        _softwareDeckLinkUyvyBuffer = new byte[1920 * 1080 * 2];
                    }

                    DeckLinkFrameCompat.StartAccess(inputFrame, _BMDBufferAccessFlags.bmdBufferAccessRead);
                    try
                    {
                        DeckLinkFrameCompat.GetBytes(inputFrame, out IntPtr inputBuffer);
                        unsafe
                        {
                            fixed (byte* dest = _softwareDeckLinkUyvyBuffer)
                            {
                                if (width == 1920 && height == 1080)
                                {
                                    DeckLinkDevice.memcpy((IntPtr)dest, inputBuffer, new UIntPtr(1920 * 1080 * 2));
                                }
                                else
                                {
                                    DeckLinkDevice.ScaleUyvyTo1080Uyvy((byte*)inputBuffer, width, height, rowBytes, dest, 1920 * 2);
                                }
                                MainWindow.ApplyLogoOverlayUyvy(dest);
                            }
                        }
                    }
                    finally
                    {
                        DeckLinkFrameCompat.EndAccess(inputFrame, _BMDBufferAccessFlags.bmdBufferAccessRead);
                    }

                    uyvyBytes = (byte[])_softwareDeckLinkUyvyBuffer.Clone();
                }
            }

            if (modifiedAudioBuffer != IntPtr.Zero)
            {
                OutputManager.OutputProgramAudioAndVideo(modifiedAudioBuffer, audioSampleCount, uyvyBytes, true);
                System.Runtime.InteropServices.Marshal.FreeCoTaskMem(modifiedAudioBuffer);
            }
        }
    }
}

