using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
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

        private static readonly int[] _uyvyRowLut = BuildRowLut();
        private static readonly int[] _uyvyColLut = BuildColLut();
        private static int[] BuildRowLut() { var t = new int[1080]; for (int y = 0; y < 1080; y++) t[y] = Math.Min((int)(y * 270.0f / 1080f), 269); return t; }
        private static int[] BuildColLut() { var t = new int[1920]; for (int x = 0; x < 1920; x++) t[x] = Math.Min((int)(x * 480.0f / 1920f), 479); return t; }

        public static unsafe void ConvertUyvy1080ToBgra480(byte[] uyvy, byte[] bgra480)
        {
            if (uyvy == null || bgra480 == null || uyvy.Length < 1920 * 1080 * 2 || bgra480.Length < 480 * 270 * 4) return;
            fixed (byte* srcBase = uyvy)
            fixed (byte* dstBase = bgra480)
            {
                for (int y = 0; y < 270; y++)
                {
                    byte* srcRow = srcBase + (y * 4) * (1920 * 2);
                    byte* dstRow = dstBase + y * (480 * 4);
                    for (int x = 0; x < 480; x++)
                    {
                        byte* p = srcRow + (x * 4) * 2;
                        int u = p[0] - 128;
                        int y0 = p[1] - 16;
                        int v = p[2] - 128;
                        int c = 298 * y0;
                        int r = (c + 409 * v + 128) >> 8;
                        int g = (c - 100 * u - 208 * v + 128) >> 8;
                        int b = (c + 516 * u + 128) >> 8;
                        int di = x * 4;
                        dstRow[di] = (byte)(b < 0 ? 0 : (b > 255 ? 255 : b));
                        dstRow[di + 1] = (byte)(g < 0 ? 0 : (g > 255 ? 255 : g));
                        dstRow[di + 2] = (byte)(r < 0 ? 0 : (r > 255 ? 255 : r));
                        dstRow[di + 3] = 255;
                    }
                }
            }
        }

        public static byte[] ConvertBgraToUyvy1080(byte[] bgra)
        {
            const int srcW = 480, dstW = 1920, dstH = 1080;
            byte[] uyvy = new byte[dstH * dstW * 2];
            Parallel.For(0, dstH, MainWindow.Parallel4, y =>
            {
                int srcY = _uyvyRowLut[y];
                int dstRow = y * dstW * 2;
                int srcRow = srcY * srcW * 4;
                for (int x = 0; x < dstW; x += 2)
                {
                    int o1 = srcRow + _uyvyColLut[x] * 4;
                    byte b1 = bgra[o1], g1 = bgra[o1 + 1], r1 = bgra[o1 + 2];
                    int o2 = srcRow + _uyvyColLut[x + 1] * 4;
                    byte b2 = bgra[o2], g2 = bgra[o2 + 1], r2 = bgra[o2 + 2];
                    int Y1 = ((66 * r1 + 129 * g1 + 25 * b1 + 128) >> 8) + 16, U1 = ((-38 * r1 - 74 * g1 + 112 * b1 + 128) >> 8) + 128, V1 = ((112 * r1 - 94 * g1 - 18 * b1 + 128) >> 8) + 128, Y2 = ((66 * r2 + 129 * g2 + 25 * b2 + 128) >> 8) + 16;
                    if (Y1 < 16) Y1 = 16; else if (Y1 > 235) Y1 = 235;
                    if (Y2 < 16) Y2 = 16; else if (Y2 > 235) Y2 = 235;
                    if (U1 < 16) U1 = 16; else if (U1 > 240) U1 = 240;
                    if (V1 < 16) V1 = 16; else if (V1 > 240) V1 = 240;
                    int d = dstRow + x * 2;
                    uyvy[d] = (byte)U1; uyvy[d + 1] = (byte)Y1; uyvy[d + 2] = (byte)V1; uyvy[d + 3] = (byte)Y2;
                }
            });
            return uyvy;
        }

        public static byte[] ConvertBgra1080ToUyvy1080(byte[] bgra)
        {
            byte[] uyvy = new byte[1080 * 1920 * 2];
            ConvertBgra1080ToUyvy1080(bgra, uyvy);
            return uyvy;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public static unsafe void ConvertBgra1080ToUyvy1080(byte[] bgra, byte[] uyvy)
        {
            const int dstW = 1920, dstH = 1080;
            fixed (byte* pBgra = bgra)
            fixed (byte* pUyvy = uyvy)
            {
                IntPtr ptrBgra = (IntPtr)pBgra;
                IntPtr ptrUyvy = (IntPtr)pUyvy;
                Parallel.For(0, dstH, MainWindow.Parallel4, y =>
                {
                    uint* srcRow32 = (uint*)((byte*)ptrBgra + y * (dstW * 4));
                    uint* dstRow32 = (uint*)((byte*)ptrUyvy + y * (dstW * 2));
                    int pairs = dstW >> 1;
                    for (int p = 0; p < pairs; p++)
                    {
                        uint px1 = srcRow32[p * 2];
                        uint px2 = srcRow32[p * 2 + 1];

                        int b1 = (int)(px1 & 0xFF);
                        int g1 = (int)((px1 >> 8) & 0xFF);
                        int r1 = (int)((px1 >> 16) & 0xFF);

                        int b2 = (int)(px2 & 0xFF);
                        int g2 = (int)((px2 >> 8) & 0xFF);
                        int r2 = (int)((px2 >> 16) & 0xFF);

                        int rAvg = (r1 + r2) >> 1;
                        int gAvg = (g1 + g2) >> 1;
                        int bAvg = (b1 + b2) >> 1;

                        int Y1 = ((66 * r1 + 129 * g1 + 25 * b1 + 128) >> 8) + 16;
                        int U1 = ((-38 * rAvg - 74 * gAvg + 112 * bAvg + 128) >> 8) + 128;
                        int V1 = ((112 * rAvg - 94 * gAvg - 18 * bAvg + 128) >> 8) + 128;
                        int Y2 = ((66 * r2 + 129 * g2 + 25 * b2 + 128) >> 8) + 16;

                        if (Y1 < 16) Y1 = 16; else if (Y1 > 235) Y1 = 235;
                        if (Y2 < 16) Y2 = 16; else if (Y2 > 235) Y2 = 235;
                        if (U1 < 16) U1 = 16; else if (U1 > 240) U1 = 240;
                        if (V1 < 16) V1 = 16; else if (V1 > 240) V1 = 240;

                        dstRow32[p] = (uint)(U1 | (Y1 << 8) | (V1 << 16) | (Y2 << 24));
                    }
                });
            }
        }

        public static void WaitUntilNextFrameTick(long nextTick, CancellationToken token = default)
        {
            while (!token.IsCancellationRequested)
            {
                long remaining = nextTick - Stopwatch.GetTimestamp();
                if (remaining <= 0) break;
                double remainingMs = remaining * 1000.0 / Stopwatch.Frequency;
                if (remainingMs > 2.5)
                {
                    int sleepMs = Math.Max(1, (int)(remainingMs - 1.5));
                    Thread.Sleep(sleepMs);
                }
                else if (remainingMs > 0.8)
                {
                    Thread.Sleep(1);
                }
                else
                {
                    Thread.Yield();
                }
            }
        }

        public static void RefreshCompositeFrame(MainWindow main, bool updatePgmPreview)
        {
            string? activeId = main._activeCompositeSceneId;
            MainWindow.DynamicCompositeScene? activeExtra = null;
            if (!string.IsNullOrEmpty(activeId))
            {
                for (int i = 0; i < MainWindow._extraCompositeScenes.Count; i++)
                {
                    if (MainWindow._extraCompositeScenes[i].Config.Id == activeId)
                    {
                        activeExtra = MainWindow._extraCompositeScenes[i];
                        break;
                    }
                }
            }

            if (activeExtra != null)
            {
                main.RefreshCompositeScene(activeExtra.Config.Layers, activeExtra.Config.BackgroundHex, activeExtra.PreviewBmp, true, updatePgmPreview);
            }
            else
            {
                main.RefreshCompositeScene(MainWindow.CompositeLayers, MainWindow.CompositeBackgroundHex, main._bmpComposite, main._activeSourceType == 9 || string.IsNullOrEmpty(activeId), updatePgmPreview && activeId == null);
            }

            if (MainWindow._isCompositeEditorOpen && !string.IsNullOrEmpty(MainWindow._editingCompositeSceneId) && MainWindow._editingCompositeSceneId != activeId)
            {
                for (int i = 0; i < MainWindow._extraCompositeScenes.Count; i++)
                {
                    var sc = MainWindow._extraCompositeScenes[i];
                    if (sc.Config.Id == MainWindow._editingCompositeSceneId)
                    {
                        main.RefreshCompositeScene(sc.Config.Layers, sc.Config.BackgroundHex, sc.PreviewBmp, false, false);
                        break;
                    }
                }
            }
            else if (MainWindow._isCompositeEditorOpen && MainWindow._editingCompositeSceneId == null && activeExtra != null)
            {
                main.RefreshCompositeScene(MainWindow.CompositeLayers, MainWindow.CompositeBackgroundHex, main._bmpComposite, false, false);
            }

            if (!updatePgmPreview)
            {
                for (int i = 0; i < MainWindow._extraCompositeScenes.Count; i++)
                {
                    var sc = MainWindow._extraCompositeScenes[i];
                    if (sc != activeExtra)
                        main.RefreshCompositeScene(sc.Config.Layers, sc.Config.BackgroundHex, sc.PreviewBmp, false, false);
                }
            }
        }

        public static void RefreshChromaKeySingle(MainWindow main, MainWindow.DynamicExtraSource extra, bool isPgm)
        {
            byte[]? fg = string.IsNullOrWhiteSpace(extra.Config.ChromaFgSource)
                ? null
                : main.ResolveCompositeSourceUyvy1080(extra.Config.ChromaFgSource);
            byte[]? bg = (string.IsNullOrWhiteSpace(extra.Config.ChromaBgSource) ||
                          string.Equals(extra.Config.ChromaBgSource, "Solid Color", StringComparison.OrdinalIgnoreCase))
                ? null
                : main.ResolveCompositeSourceUyvy1080(extra.Config.ChromaBgSource);

            ChromaKeyProcessor.Composite(fg, bg, extra.Uyvy1080, extra.Preview480, extra.Config);
            extra.HasFrame = true;

            if (isPgm)
            {
                lock (MainWindow._pgmLock)
                {
                    if (MainWindow.LatestExtraSourceUyvy == null || MainWindow.LatestExtraSourceUyvy.Length != 1920 * 1080 * 2)
                        MainWindow.LatestExtraSourceUyvy = new byte[1920 * 1080 * 2];
                    Buffer.BlockCopy(extra.Uyvy1080, 0, MainWindow.LatestExtraSourceUyvy, 0, extra.Uyvy1080.Length);
                }
            }

            byte[] prevCopy = new byte[extra.Preview480.Length];
            Buffer.BlockCopy(extra.Preview480, 0, prevCopy, 0, prevCopy.Length);
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                extra.PreviewBitmap.WritePixels(new Int32Rect(0, 0, 480, 270), prevCopy, 480 * 4, 0);
                if (isPgm && main._activeSourceType == 10 && MainWindow._activeExtraSource == extra)
                {
                    main.WritePgmPreviewFrame(prevCopy);
                }
            });
        }

        public static void RefreshInputRoiSingle(MainWindow main, MainWindow.DynamicExtraSource extra, bool isPgm)
        {
            byte[]? src = string.IsNullOrWhiteSpace(extra.Config.RoiSource)
                ? null
                : main.ResolveCompositeSourceUyvy1080(extra.Config.RoiSource);

            InputRoiProcessor.Render(src, extra.Uyvy1080, extra.Preview480, extra.Config);
            extra.HasFrame = true;

            if (isPgm)
            {
                lock (MainWindow._pgmLock)
                {
                    if (MainWindow.LatestExtraSourceUyvy == null || MainWindow.LatestExtraSourceUyvy.Length != 1920 * 1080 * 2)
                        MainWindow.LatestExtraSourceUyvy = new byte[1920 * 1080 * 2];
                    Buffer.BlockCopy(extra.Uyvy1080, 0, MainWindow.LatestExtraSourceUyvy, 0, extra.Uyvy1080.Length);
                }
            }

            byte[] prevCopy = new byte[extra.Preview480.Length];
            Buffer.BlockCopy(extra.Preview480, 0, prevCopy, 0, prevCopy.Length);
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                extra.PreviewBitmap.WritePixels(new Int32Rect(0, 0, 480, 270), prevCopy, 480 * 4, 0);
                if (isPgm && main._activeSourceType == 10 && MainWindow._activeExtraSource == extra)
                {
                    main.WritePgmPreviewFrame(prevCopy);
                }
            });
        }

        private static byte[]? _cachedSynthPreview480;
        private static int _lastSynthPreviewType = -1;
        private static int _lastSynthMatteRgb = -1;
        private static long _lastSynthPushTick = 0;

        public static void UpdatePgmPreviewSynthetic(MainWindow main, bool forceRedraw = false)
        {
            if (main._activeSourceType == 0 || main._bmpOutput == null) return;

            int srcType = main._activeSourceType;
            if (srcType == 3 || srcType == 4 || srcType == 5 || srcType == 6 || srcType == 7 || srcType == 8 || srcType == 11 || srcType == 12 || srcType == 13 || srcType == 14)
            {
                _lastSynthPreviewType = srcType;
                return;
            }

            if (srcType == 1 || srcType == 2)
            {
                int matteRgb = (MainWindow.MatteR << 16) | (MainWindow.MatteG << 8) | MainWindow.MatteB;
                long nowTick = Environment.TickCount64;
                // Static Color Bars / Matte don't need 25-60fps redraws; skip unless changed or forced (or 1s heartbeat)
                if (!forceRedraw && _lastSynthPreviewType == srcType &&
                    (srcType != 2 || _lastSynthMatteRgb == matteRgb) &&
                    (nowTick - _lastSynthPushTick) < 1000)
                {
                    return;
                }
                _lastSynthPreviewType = srcType;
                _lastSynthMatteRgb = matteRgb;
                _lastSynthPushTick = nowTick;
            }
            else if (srcType == 10)
            {
                var ex = MainWindow._activeExtraSource;
                if (ex == null || (ex.Config.Kind != "SlideDeck" && ex.Config.Kind != "Matte" && ex.Config.Kind != "CountdownSlate"))
                    return;
                _lastSynthPreviewType = srcType;
            }
            else
            {
                return;
            }

            _cachedSynthPreview480 ??= new byte[480 * 270 * 4];
            byte[] pixels = _cachedSynthPreview480;

            if (srcType == 2)
            {
                byte r = MainWindow.MatteR, g = MainWindow.MatteG, b = MainWindow.MatteB;

                for (int i = 0; i < pixels.Length; i += 4)
                {
                    pixels[i] = b;
                    pixels[i + 1] = g;
                    pixels[i + 2] = r;
                    pixels[i + 3] = 255;
                }
            }
            else if (srcType == 10)
            {
                var ex = MainWindow._activeExtraSource;
                if (ex == null) return;
                Buffer.BlockCopy(ex.Preview480, 0, pixels, 0, Math.Min(ex.Preview480.Length, pixels.Length));
            }
            else if (srcType == 1)
            {
                byte[,] colors = new byte[8, 3] {
                    { 255, 255, 255 },
                    { 0, 255, 255 },
                    { 255, 255, 0 },
                    { 0, 255, 0 },
                    { 255, 0, 255 },
                    { 0, 0, 255 },
                    { 255, 0, 0 },
                    { 0, 0, 0 }
                };

                for (int y = 0; y < 270; y++)
                {
                    for (int x = 0; x < 480; x++)
                    {
                        int barIndex = (x * 8) / 480;
                        int offset = (y * 480 + x) * 4;
                        pixels[offset] = colors[barIndex, 0];
                        pixels[offset + 1] = colors[barIndex, 1];
                        pixels[offset + 2] = colors[barIndex, 2];
                        pixels[offset + 3] = 255;
                    }
                }
            }

            Application.Current.Dispatcher.BeginInvoke(() =>
            {
                if (main._bmpOutput != null)
                {
                    main.WritePgmPreviewFrame(pixels);
                }
            });
        }
    }
}

