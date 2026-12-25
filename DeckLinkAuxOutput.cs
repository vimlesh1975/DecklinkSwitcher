using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using DeckLinkAPI;

namespace DecklinkSwitcher
{
    public sealed class DeckLinkAuxOutput
    {
        public int SlotIndex { get; }
        public string Label => $"AUX {SlotIndex + 1}";
        public volatile bool IsRunning;
        public volatile int ActiveDeviceIndex = -1;
        public volatile string ActiveDeviceName = "";
        public volatile string SourceKey = DeckLinkAuxOutputManager.SourcePgm;
        public volatile string LastError = "";

        private Thread? _workerThread;
        private readonly AutoResetEvent _frameSignal = new(false);
        private readonly object _frameLock = new();
        private byte[]? _pendingUyvy1080;
        private readonly ConcurrentQueue<(byte[] Pcm, uint Samples)> _audioQueue = new();
        private volatile bool _stopRequested;
        private _BMDDisplayMode _displayMode = _BMDDisplayMode.bmdModeHD1080i50;
        private int _outW = 1920;
        private int _outH = 1080;

        public DeckLinkAuxOutput(int slotIndex)
        {
            SlotIndex = slotIndex;
        }

        private static (int W, int H) GetDimensionsForMode(_BMDDisplayMode mode) => mode switch
        {
            _BMDDisplayMode.bmdModeHD720p50 or _BMDDisplayMode.bmdModeHD720p5994 or _BMDDisplayMode.bmdModeHD720p60 => (1280, 720),
            _BMDDisplayMode.bmdModePAL or _BMDDisplayMode.bmdModePALp => (720, 576),
            _BMDDisplayMode.bmdModeNTSC or _BMDDisplayMode.bmdModeNTSCp or _BMDDisplayMode.bmdModeNTSC2398 => (720, 486),
            _ => (1920, 1080)
        };

        public bool Start(int deviceIndex, string deviceName, _BMDDisplayMode mode, string sourceKey, out string error)
        {
            error = "";
            if (IsRunning) Stop();
            if (deviceIndex < 0)
            {
                error = "Please select a DeckLink device.";
                LastError = error;
                return false;
            }

            _stopRequested = false;
            _displayMode = mode;
            (_outW, _outH) = GetDimensionsForMode(mode);
            SourceKey = string.IsNullOrWhiteSpace(sourceKey) ? DeckLinkAuxOutputManager.SourcePgm : sourceKey;
            ActiveDeviceIndex = deviceIndex;
            ActiveDeviceName = deviceName;
            LastError = "";

            using var initDone = new ManualResetEventSlim(false);
            bool initOk = false;
            string initErr = "";

            _workerThread = new Thread(() =>
            {
                DeckLinkOutputCompat? dlOut = null;
                object? frameObj = null;
                try
                {
                    IDeckLink? targetLink = null;
                    var iter = new CDeckLinkIterator();
                    int idx = 0;
                    while (true)
                    {
                        iter.Next(out IDeckLink dl);
                        if (dl == null) break;
                        if (idx == deviceIndex) { targetLink = dl; break; }
                        idx++;
                    }
                    if (targetLink == null)
                        throw new InvalidOperationException($"DeckLink device #{deviceIndex} ({deviceName}) not found.");

                    dlOut = DeckLinkOutputCompat.TryWrap(targetLink)
                        ?? throw new InvalidOperationException($"Device '{deviceName}' does not support DeckLink output.");

                    dlOut.EnableVideoOutput(mode, _BMDVideoOutputFlags.bmdVideoOutputFlagDefault);
                    bool audioEnabled = false;
                    try
                    {
                        dlOut.EnableAudioOutput(_BMDAudioSampleRate.bmdAudioSampleRate48kHz, _BMDAudioSampleType.bmdAudioSampleType16bitInteger, 2, _BMDAudioOutputStreamType.bmdAudioOutputStreamContinuous);
                        audioEnabled = true;
                    }
                    catch { }

                    dlOut.CreateVideoFrame(_outW, _outH, _outW * 2, _BMDPixelFormat.bmdFormat8BitYUV, _BMDFrameFlags.bmdFrameFlagDefault, out frameObj);
                    if (frameObj == null || !DeckLinkFrameCompat.IsBufferSupported(frameObj))
                        throw new InvalidOperationException("DeckLink driver does not support compatible UYVY output frame buffers.");

                    IsRunning = true;
                    initOk = true;
                    initDone.Set();
                    MainWindow.Log($"[{Label}] Started on '{deviceName}' ({mode}, {_outW}x{_outH}), source='{SourceKey}'.");

                    byte[]? localUyvy = null;
                    while (!_stopRequested)
                    {
                        _frameSignal.WaitOne(40);
                        if (_stopRequested) break;

                        lock (_frameLock)
                        {
                            if (_pendingUyvy1080 != null)
                            {
                                localUyvy = _pendingUyvy1080;
                                _pendingUyvy1080 = null;
                            }
                        }

                        if (localUyvy != null && localUyvy.Length == 1920 * 1080 * 2)
                        {
                            try
                            {
                                DeckLinkFrameCompat.StartAccess(frameObj, _BMDBufferAccessFlags.bmdBufferAccessWrite);
                                try
                                {
                                    DeckLinkFrameCompat.GetBytes(frameObj, out IntPtr dstPtr);
                                    if (_outW == 1920 && _outH == 1080)
                                    {
                                        Marshal.Copy(localUyvy, 0, dstPtr, localUyvy.Length);
                                    }
                                    else
                                    {
                                        unsafe
                                        {
                                            fixed (byte* srcPtr = localUyvy)
                                            {
                                                ScaleUyvyFast(srcPtr, 1920, 1080, 1920 * 2, (byte*)dstPtr, _outW, _outH, _outW * 2);
                                            }
                                        }
                                    }
                                }
                                finally
                                {
                                    DeckLinkFrameCompat.EndAccess(frameObj, _BMDBufferAccessFlags.bmdBufferAccessWrite);
                                }
                                dlOut.DisplayVideoFrameSync(frameObj);
                            }
                            catch { }
                        }

                        if (audioEnabled)
                        {
                            while (_audioQueue.TryDequeue(out var pkt))
                            {
                                IntPtr abuf = Marshal.AllocCoTaskMem(pkt.Pcm.Length);
                                try
                                {
                                    Marshal.Copy(pkt.Pcm, 0, abuf, pkt.Pcm.Length);
                                    dlOut.WriteAudioSamplesSync(abuf, pkt.Samples, out _);
                                }
                                catch { }
                                finally { Marshal.FreeCoTaskMem(abuf); }
                            }
                        }
                        else
                        {
                            while (_audioQueue.TryDequeue(out _)) { }
                        }
                    }
                }
                catch (Exception ex)
                {
                    initErr = ex.Message;
                    LastError = ex.Message;
                    MainWindow.Log($"[{Label}] Output error on '{deviceName}': {ex.Message}");
                }
                finally
                {
                    IsRunning = false;
                    ActiveDeviceIndex = -1;
                    if (!initDone.IsSet) initDone.Set();
                    try { dlOut?.DisableVideoOutput(); } catch { }
                    try { dlOut?.DisableAudioOutput(); } catch { }
                    while (_audioQueue.TryDequeue(out _)) { }
                    MainWindow.Log($"[{Label}] Stopped.");
                }
            })
            {
                IsBackground = true,
                Name = $"DeckLinkAux_{SlotIndex + 1}"
            };
            _workerThread.SetApartmentState(ApartmentState.MTA);
            _workerThread.Start();

            initDone.Wait(4000);
            if (!initOk)
            {
                error = string.IsNullOrWhiteSpace(initErr) ? "Timed out initializing DeckLink Aux output." : initErr;
                LastError = error;
                Stop();
                return false;
            }
            return true;
        }

        public void Stop()
        {
            _stopRequested = true;
            try { _frameSignal.Set(); } catch { }
            try { _workerThread?.Join(1200); } catch { }
            _workerThread = null;
            IsRunning = false;
            ActiveDeviceIndex = -1;
        }

        public void PushFrame(byte[] uyvy1080, byte[]? audioPcm, uint audioSamples)
        {
            if (!IsRunning || uyvy1080 == null || uyvy1080.Length != 1920 * 1080 * 2) return;
            lock (_frameLock)
            {
                _pendingUyvy1080 = uyvy1080;
            }
            if (audioPcm != null && audioSamples > 0)
            {
                while (_audioQueue.Count >= 4) _audioQueue.TryDequeue(out _);
                _audioQueue.Enqueue((audioPcm, audioSamples));
            }
            try { _frameSignal.Set(); } catch { }
        }

        private static unsafe void ScaleUyvyFast(byte* src, int srcW, int srcH, int srcRowBytes, byte* dst, int dstW, int dstH, int dstRowBytes)
        {
            for (int y = 0; y < dstH; y++)
            {
                int sy = (y * srcH) / dstH;
                byte* sRow = src + sy * srcRowBytes;
                byte* dRow = dst + y * dstRowBytes;
                for (int x = 0; x < dstW; x += 2)
                {
                    int sx0 = ((x * srcW) / dstW) & ~1;
                    int sOff = sx0 * 2;
                    int dOff = x * 2;
                    dRow[dOff + 0] = sRow[sOff + 0];
                    dRow[dOff + 1] = sRow[sOff + 1];
                    dRow[dOff + 2] = sRow[sOff + 2];
                    dRow[dOff + 3] = sRow[sOff + 3];
                }
            }
        }
    }

    public static class DeckLinkAuxOutputManager
    {
        public const string SourcePgm = "PGM";
        public const string SourceMultiviewer = "Multiviewer";

        public static readonly DeckLinkAuxOutput Aux1 = new(0);
        public static readonly DeckLinkAuxOutput Aux2 = new(1);
        public static readonly DeckLinkAuxOutput[] All = { Aux1, Aux2 };

        public static Func<(string PgmName, string PvwName, string[] GridSources)>? MultiviewInfoProvider;

        private static byte[]? _mvBufferA;
        private static byte[]? _mvBufferB;
        private static int _mvFlip;
        private static int _mvRendering;

        public static bool HasAnyRunning() => Aux1.IsRunning || Aux2.IsRunning;

        public static bool NeedsCleanFeed()
        {
            foreach (var aux in All)
            {
                if (aux.IsRunning && string.Equals(aux.SourceKey, OutputManager.CleanFeedSourceKey, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static bool IsDeviceIndexInUse(int deviceIndex, int excludeSlot = -1)
        {
            if (deviceIndex < 0) return false;
            foreach (var aux in All)
            {
                if (aux.SlotIndex != excludeSlot && aux.IsRunning && aux.ActiveDeviceIndex == deviceIndex)
                    return true;
            }
            return false;
        }

        public static void StopAll()
        {
            foreach (var aux in All)
            {
                try { aux.Stop(); } catch { }
            }
        }

        public static void PushProgramTick(byte[]? pgmUyvy, IntPtr audioPtr, uint audioSamples)
        {
            if (!HasAnyRunning()) return;

            byte[]? sharedAud = null;
            if (audioPtr != IntPtr.Zero && audioSamples > 0)
            {
                sharedAud = new byte[checked((int)audioSamples * 4)];
                Marshal.Copy(audioPtr, sharedAud, 0, sharedAud.Length);
            }

            byte[]? multiviewUyvy = null;

            foreach (var aux in All)
            {
                if (!aux.IsRunning) continue;
                string key = aux.SourceKey ?? SourcePgm;
                byte[]? frame = null;

                if (string.Equals(key, SourcePgm, StringComparison.OrdinalIgnoreCase))
                {
                    frame = pgmUyvy;
                }
                else if (string.Equals(key, OutputManager.CleanFeedSourceKey, StringComparison.OrdinalIgnoreCase))
                {
                    frame = OutputManager.LatestCleanFeedUyvy ?? pgmUyvy;
                }
                else if (string.Equals(key, SourceMultiviewer, StringComparison.OrdinalIgnoreCase))
                {
                    multiviewUyvy ??= RenderMultiviewerUyvy1080(pgmUyvy);
                    frame = multiviewUyvy;
                }
                else
                {
                    frame = CallReturnBridge.ResolveCustomReturnUyvy1080?.Invoke(key);
                }

                if (frame != null)
                {
                    aux.PushFrame(frame, sharedAud, audioSamples);
                }
            }
        }

        private static byte[]? RenderMultiviewerUyvy1080(byte[]? pgmUyvy)
        {
            if (Interlocked.CompareExchange(ref _mvRendering, 1, 0) != 0)
                return (_mvFlip & 1) == 0 ? _mvBufferA : _mvBufferB;

            try
            {
                int len = 1920 * 1080 * 2;
                _mvBufferA ??= new byte[len];
                _mvBufferB ??= new byte[len];
                byte[] dst = ((_mvFlip++) & 1) == 0 ? _mvBufferA : _mvBufferB;

                var info = MultiviewInfoProvider?.Invoke() ?? ("", "", Array.Empty<string>());
                byte[]? pvwUyvy = !string.IsNullOrWhiteSpace(info.PvwName)
                    ? CallReturnBridge.ResolveCustomReturnUyvy1080?.Invoke(info.PvwName)
                    : null;

                unsafe
                {
                    fixed (byte* dPtr = dst)
                    {
                        // Fill dark charcoal background (U=128, Y=18, V=128, Y=18)
                        uint bgMac = (128u) | (18u << 8) | (128u << 16) | (18u << 24);
                        uint* d32 = (uint*)dPtr;
                        int totalMac = (1920 * 1080) / 2;
                        for (int i = 0; i < totalMac; i++) d32[i] = bgMac;

                        // Top-Left: PVW (936x524 at 16, 12) with Green border
                        BlitUyvyTile(pvwUyvy ?? pgmUyvy, dPtr, 16, 12, 936, 524, borderColor: 2);
                        // Top-Right: PGM (936x524 at 968, 12) with Red border
                        BlitUyvyTile(pgmUyvy, dPtr, 968, 12, 936, 524, borderColor: 1);

                        // Bottom 2x4 grid: 8 sources (460x252 each)
                        var grid = info.GridSources ?? Array.Empty<string>();
                        for (int i = 0; i < 8; i++)
                        {
                            int col = i % 4;
                            int row = i / 4;
                            int tx = 16 + col * 476;
                            int ty = 550 + row * 262;
                            string srcName = i < grid.Length ? grid[i] : "";
                            byte[]? srcUyvy = !string.IsNullOrWhiteSpace(srcName)
                                ? CallReturnBridge.ResolveCustomReturnUyvy1080?.Invoke(srcName)
                                : null;
                            int border = 0; // slate
                            if (!string.IsNullOrWhiteSpace(srcName))
                            {
                                if (string.Equals(srcName, info.PgmName, StringComparison.OrdinalIgnoreCase)) border = 1; // red
                                else if (string.Equals(srcName, info.PvwName, StringComparison.OrdinalIgnoreCase)) border = 2; // green
                            }
                            BlitUyvyTile(srcUyvy, dPtr, tx, ty, 460, 252, border);
                        }
                    }
                }
                return dst;
            }
            catch
            {
                return pgmUyvy;
            }
            finally
            {
                Volatile.Write(ref _mvRendering, 0);
            }
        }

        private static unsafe void BlitUyvyTile(byte[]? srcUyvy, byte* dst1080, int dx, int dy, int dw, int dh, int borderColor)
        {
            dx &= ~1;
            dw &= ~1;
            const int dstRowBytes = 1920 * 2;
            const int b = 4; // border thickness

            // Border UYVY macro-pixel: 1=Red (Y=81,U=90,V=240), 2=Green (Y=145,U=54,V=34), 0=Slate (Y=55,U=128,V=128)
            uint bMac = borderColor switch
            {
                1 => 90u | (81u << 8) | (240u << 16) | (81u << 24),
                2 => 54u | (145u << 8) | (34u << 16) | (145u << 24),
                _ => 128u | (55u << 8) | (128u << 16) | (55u << 24)
            };

            // Draw border
            for (int y = dy; y < dy + dh; y++)
            {
                uint* dRow = (uint*)(dst1080 + y * dstRowBytes + dx * 2);
                int macW = dw / 2;
                if (y < dy + b || y >= dy + dh - b)
                {
                    for (int m = 0; m < macW; m++) dRow[m] = bMac;
                }
                else
                {
                    for (int m = 0; m < b / 2; m++)
                    {
                        dRow[m] = bMac;
                        dRow[macW - 1 - m] = bMac;
                    }
                }
            }

            int ix = dx + b;
            int iy = dy + b;
            int iw = dw - b * 2;
            int ih = dh - b * 2;
            if (iw <= 2 || ih <= 2) return;

            if (srcUyvy == null || srcUyvy.Length != 1920 * 1080 * 2)
            {
                uint blackMac = 128u | (16u << 8) | (128u << 16) | (16u << 24);
                int macW = iw / 2;
                for (int y = iy; y < iy + ih; y++)
                {
                    uint* dRow = (uint*)(dst1080 + y * dstRowBytes + ix * 2);
                    for (int m = 0; m < macW; m++) dRow[m] = blackMac;
                }
                return;
            }

            fixed (byte* sPtr = srcUyvy)
            {
                int macW = iw / 2;
                for (int y = 0; y < ih; y++)
                {
                    int sy = (y * 1080) / ih;
                    uint* sRow = (uint*)(sPtr + sy * dstRowBytes);
                    uint* dRow = (uint*)(dst1080 + (iy + y) * dstRowBytes + ix * 2);
                    for (int m = 0; m < macW; m++)
                    {
                        int sm = (m * 960) / macW;
                        dRow[m] = sRow[sm];
                    }
                }
            }
        }
    }
}

