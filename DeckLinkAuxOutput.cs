using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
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

        public static Func<(string PgmName, string PvwName, (int Number, string Name)[] GridCells)>? MultiviewInfoProvider;

        private static byte[]? _mvBufferA;
        private static byte[]? _mvBufferB;
        private static int _mvFlip;
        private static int _mvRendering;

        // Cached ATEM-style Multiviewer HUD (re-baked only on clock second / tally / badge / source change)
        private static string _mvHudSignature = "";
        private static byte[]? _mvHudUyvy;
        private static byte[]? _mvHudAlpha;
        private static bool[]? _mvHudRowActive;
        private static double _mvVuL;
        private static double _mvVuR;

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
                    multiviewUyvy ??= RenderMultiviewerUyvy1080(pgmUyvy, sharedAud);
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

        private static void UpdateMultiviewAudioMeters(byte[]? sharedAud)
        {
            double peakL = 0, peakR = 0;
            if (sharedAud != null && sharedAud.Length >= 4)
            {
                int frames = sharedAud.Length / 4;
                int stride = Math.Max(1, frames / 240);
                for (int i = 0; i < frames; i += stride)
                {
                    int off = i * 4;
                    short l = (short)(sharedAud[off] | (sharedAud[off + 1] << 8));
                    short r = (short)(sharedAud[off + 2] | (sharedAud[off + 3] << 8));
                    double al = Math.Abs(l == short.MinValue ? 32767 : (int)l) / 32768.0;
                    double ar = Math.Abs(r == short.MinValue ? 32767 : (int)r) / 32768.0;
                    if (al > peakL) peakL = al;
                    if (ar > peakR) peakR = ar;
                }
            }
            // Convert linear peak to perceptual dB scale (0..1)
            double dbL = peakL > 0.0001 ? Math.Clamp((20.0 * Math.Log10(peakL) + 60.0) / 60.0, 0.0, 1.0) : 0.0;
            double dbR = peakR > 0.0001 ? Math.Clamp((20.0 * Math.Log10(peakR) + 60.0) / 60.0, 0.0, 1.0) : 0.0;
            _mvVuL = dbL >= _mvVuL ? dbL : _mvVuL * 0.86 + dbL * 0.14;
            _mvVuR = dbR >= _mvVuR ? dbR : _mvVuR * 0.86 + dbR * 0.14;
        }

        private static void EnsureMultiviewHudBaked(string pgmName, string pvwName, (int Number, string Name)[] grid)
        {
            string clockStr = DateTime.Now.ToString("HH:mm:ss");
            bool bRec = MainWindow.LclRecorder?.IsRecording == true;
            bool bIso = MainWindow.IsoRecorder?.IsRecording == true;
            bool bYt1 = MainWindow.YtStreamer?.IsStreaming == true;
            bool bYt2 = MainWindow.YtStreamer2?.IsStreaming == true;
            bool bFb = MainWindow.FbStreamer?.IsStreaming == true;
            bool bNdi = MainWindow.NdiOut?.IsRunning == true;
            bool bOmt = MainWindow.OmtOut?.IsRunning == true;
            bool bSrt = MainWindow.SrtOut?.IsStreaming == true;
            int badgeMask = (bRec ? 1 : 0) | (bIso ? 2 : 0) | (bYt1 ? 4 : 0) | (bYt2 ? 8 : 0)
                          | (bFb ? 16 : 0) | (bNdi ? 32 : 0) | (bOmt ? 64 : 0) | (bSrt ? 128 : 0);

            var sbSig = new System.Text.StringBuilder(256);
            sbSig.Append(clockStr).Append('|').Append(pgmName).Append('|').Append(pvwName).Append('|').Append(badgeMask).Append('|').Append(grid.Length);
            for (int i = 0; i < grid.Length; i++) sbSig.Append('|').Append(grid[i].Number).Append(':').Append(grid[i].Name);
            string sig = sbSig.ToString();
            if (string.Equals(sig, _mvHudSignature, StringComparison.Ordinal) && _mvHudUyvy != null)
                return;
            _mvHudSignature = sig;

            using var bmp = new Bitmap(1920, 1080, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                // 1. HEADER BAR (y = 0..42)
                using (var hdrBg = new SolidBrush(Color.FromArgb(245, 10, 13, 20)))
                    g.FillRectangle(hdrBg, 0, 0, 1920, 42);
                using (var titleFont = new Font("Segoe UI", 17f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var titleBr = new SolidBrush(Color.FromArgb(147, 197, 253)))
                    g.DrawString("DECKLINK SWITCHER  •  MULTIVIEWER", titleFont, titleBr, 18, 10);

                // Center output status badges
                var badges = new (string Label, bool Active)[]
                {
                    ("REC", bRec), ("ISO", bIso), ("YT1", bYt1), ("YT2", bYt2),
                    ("FB", bFb), ("NDI", bNdi), ("OMT", bOmt), ("SRT", bSrt)
                };
                using (var badgeFont = new Font("Segoe UI", 13.5f, FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    float bx = 660f;
                    foreach (var (lbl, active) in badges)
                    {
                        float bw = lbl.Length * 11f + 22f;
                        var br = new RectangleF(bx, 8f, bw, 26f);
                        using (var fill = new SolidBrush(active ? Color.FromArgb(185, 28, 28) : Color.FromArgb(24, 30, 44)))
                            g.FillRectangle(fill, br);
                        using (var pen = new Pen(active ? Color.FromArgb(248, 113, 113) : Color.FromArgb(51, 65, 85), 1.2f))
                            g.DrawRectangle(pen, br.X, br.Y, br.Width, br.Height);
                        using (var tb = new SolidBrush(active ? Color.White : Color.FromArgb(148, 163, 184)))
                        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                            g.DrawString(lbl, badgeFont, tb, br, sf);
                        bx += bw + 8f;
                    }
                }

                // Right live clock
                using (var clkFont = new Font("Segoe UI", 21f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var clkBr = new SolidBrush(Color.White))
                using (var sfR = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
                    g.DrawString(clockStr, clkFont, clkBr, new RectangleF(1620, 4, 284, 34), sfR);

                // Find #numbers for PVW and PGM
                string pvwDisplay = string.IsNullOrWhiteSpace(pvwName) ? "Color Bars" : pvwName;
                string pgmDisplay = string.IsNullOrWhiteSpace(pgmName) ? "Color Bars" : pgmName;
                for (int i = 0; i < grid.Length; i++)
                {
                    if (!string.IsNullOrWhiteSpace(pvwName) && string.Equals(grid[i].Name, pvwName, StringComparison.OrdinalIgnoreCase))
                        pvwDisplay = $"#{grid[i].Number}  {grid[i].Name}";
                    if (!string.IsNullOrWhiteSpace(pgmName) && string.Equals(grid[i].Name, pgmName, StringComparison.OrdinalIgnoreCase))
                        pgmDisplay = $"#{grid[i].Number}  {grid[i].Name}";
                }

                // 2. PVW FOOTER BAR (x=20..948, y=514..544) & PGM FOOTER BAR (x=972..1864, y=514..544)
                void DrawTopFooter(int fx, int fw, string tag, string srcLabel, Color tagCol, Color bgCol)
                {
                    using (var bg = new SolidBrush(bgCol))
                        g.FillRectangle(bg, fx, 514, fw, 32);
                    using (var fTag = new Font("Segoe UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var brTag = new SolidBrush(tagCol))
                        g.DrawString(tag, fTag, brTag, fx + 12, 520);
                    using (var fName = new Font("Segoe UI", 16f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var brName = new SolidBrush(Color.White))
                    using (var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                        g.DrawString(srcLabel, fName, brName, new RectangleF(fx + 162, 519, fw - 174, 24), sf);
                }

                DrawTopFooter(20, 928, "PREVIEW (PVW)", pvwDisplay, Color.FromArgb(34, 197, 94), Color.FromArgb(245, 20, 83, 45));
                DrawTopFooter(972, 892, "PROGRAM (PGM)", pgmDisplay, Color.FromArgb(248, 113, 113), Color.FromArgb(245, 127, 29, 29));

                // L / R meter labels at bottom of meter column
                using (var mFont = new Font("Segoe UI", 12f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var mBr = new SolidBrush(Color.FromArgb(148, 163, 184)))
                {
                    g.DrawString("L", mFont, mBr, 1877, 531);
                    g.DrawString("R", mFont, mBr, 1894, 531);
                }

                // 3. DYNAMIC BOTTOM SOURCE GRID (exact same cols/rows layout as MultiviewerWindow!)
                int count = grid.Length;
                if (count > 0)
                {
                    int cols = count <= 4 ? Math.Max(1, count) : (count <= 8 ? 4 : (count <= 10 ? 5 : 6));
                    int rows = Math.Max(1, (int)Math.Ceiling(count / (double)cols));
                    int gapX = 12, gapY = 10;
                    int gridX = 16, gridY = 560, gridW = 1888, gridH = 508;
                    int cellW = ((gridW - gapX * (cols - 1)) / cols) & ~1;
                    int cellH = (gridH - gapY * (rows - 1)) / rows;
                    int footerH = Math.Clamp(cellH / 8, 22, 30);

                    using var numFont = new Font("Segoe UI", footerH >= 26 ? 14f : 12.5f, FontStyle.Bold, GraphicsUnit.Pixel);
                    using var cellFont = new Font("Segoe UI", footerH >= 26 ? 14f : 12.5f, FontStyle.Bold, GraphicsUnit.Pixel);
                    using var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    using var sfCell = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

                    for (int i = 0; i < count; i++)
                    {
                        int col = i % cols;
                        int row = i / cols;
                        int tx = (gridX + col * (cellW + gapX)) & ~1;
                        int ty = gridY + row * (cellH + gapY);
                        int fy = ty + cellH - 4 - footerH;
                        string srcName = grid[i].Name;
                        int srcNum = grid[i].Number;

                        bool isPgm = !string.IsNullOrWhiteSpace(srcName) && string.Equals(srcName, pgmName, StringComparison.OrdinalIgnoreCase);
                        bool isPvw = !isPgm && !string.IsNullOrWhiteSpace(srcName) && string.Equals(srcName, pvwName, StringComparison.OrdinalIgnoreCase);

                        using (var fBg = new SolidBrush(Color.FromArgb(245, 15, 23, 42)))
                            g.FillRectangle(fBg, tx + 4, fy, cellW - 8, footerH);

                        Color badgeBg = isPgm ? Color.FromArgb(220, 38, 38) : isPvw ? Color.FromArgb(22, 163, 74) : Color.FromArgb(51, 65, 85);
                        var numRect = new RectangleF(tx + 8, fy + 3, 28, footerH - 6);
                        using (var nb = new SolidBrush(badgeBg))
                            g.FillRectangle(nb, numRect);
                        using (var wb = new SolidBrush(Color.White))
                            g.DrawString(srcNum.ToString(), numFont, wb, numRect, sfCenter);

                        using (var lb = new SolidBrush(isPgm ? Color.FromArgb(254, 202, 202) : isPvw ? Color.FromArgb(187, 247, 208) : Color.White))
                            g.DrawString(srcName, cellFont, lb, new RectangleF(tx + 42, fy, Math.Max(20, cellW - 50), footerH), sfCell);
                    }
                }
            }

            // Pre-bake HUD BGRA -> UYVY + Alpha + active-row bitmap (only ~145 active scanlines!)
            _mvHudUyvy ??= new byte[1920 * 1080 * 2];
            _mvHudAlpha ??= new byte[1920 * 1080];
            _mvHudRowActive ??= new bool[1080];

            var rect = new Rectangle(0, 0, 1920, 1080);
            var bd = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                unsafe
                {
                    byte* src = (byte*)bd.Scan0;
                    int stride = bd.Stride;
                    fixed (byte* dstU = _mvHudUyvy)
                    fixed (byte* dstA = _mvHudAlpha)
                    {
                        for (int y = 0; y < 1080; y++)
                        {
                            byte* sRow = src + y * stride;
                            byte* uRow = dstU + y * 1920 * 2;
                            byte* aRow = dstA + y * 1920;
                            bool rowHas = false;

                            for (int x = 0; x < 1920; x += 2)
                            {
                                byte a0 = sRow[x * 4 + 3];
                                byte a1 = sRow[(x + 1) * 4 + 3];
                                aRow[x] = a0;
                                aRow[x + 1] = a1;
                                if ((a0 | a1) == 0) continue;
                                rowHas = true;

                                int b0 = sRow[x * 4], g0 = sRow[x * 4 + 1], r0 = sRow[x * 4 + 2];
                                int b1 = sRow[(x + 1) * 4], g1 = sRow[(x + 1) * 4 + 1], r1 = sRow[(x + 1) * 4 + 2];

                                int y0 = ((66 * r0 + 129 * g0 + 25 * b0 + 128) >> 8) + 16;
                                int y1 = ((66 * r1 + 129 * g1 + 25 * b1 + 128) >> 8) + 16;
                                int ra = (r0 + r1) >> 1, ga = (g0 + g1) >> 1, ba = (b0 + b1) >> 1;
                                int u = ((-38 * ra - 74 * ga + 112 * ba + 128) >> 8) + 128;
                                int v = ((112 * ra - 94 * ga - 18 * ba + 128) >> 8) + 128;

                                int uOff = x * 2;
                                uRow[uOff] = (byte)Math.Clamp(u, 16, 240);
                                uRow[uOff + 1] = (byte)Math.Clamp(y0, 16, 235);
                                uRow[uOff + 2] = (byte)Math.Clamp(v, 16, 240);
                                uRow[uOff + 3] = (byte)Math.Clamp(y1, 16, 235);
                            }
                            _mvHudRowActive[y] = rowHas;
                        }
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
        }

        private static unsafe void DrawAudioMeterBarUyvy(byte* dst1080, int x, int yTop, int width, int height, double level01)
        {
            x &= ~1;
            width &= ~1;
            int macW = width / 2;
            const int dstRowBytes = 1920 * 2;
            int litH = (int)Math.Round(Math.Clamp(level01, 0.0, 1.0) * height);
            int litTop = yTop + (height - litH);

            uint bgMac = 128u | (26u << 8) | (128u << 16) | (26u << 24);
            uint greenMac = 72u | (156u << 8) | (52u << 16) | (156u << 24);
            uint yellowMac = 36u | (205u << 8) | (146u << 16) | (205u << 24);
            uint redMac = 90u | (92u << 8) | (240u << 16) | (92u << 24);

            for (int y = yTop; y < yTop + height; y++)
            {
                uint* row = (uint*)(dst1080 + y * dstRowBytes + x * 2);
                uint mac = bgMac;
                if (y >= litTop && ((y - yTop) % 5) != 0) // segmented LED meter look
                {
                    double frac = 1.0 - (y - yTop) / (double)height;
                    mac = frac > 0.85 ? redMac : (frac > 0.65 ? yellowMac : greenMac);
                }
                for (int m = 0; m < macW; m++) row[m] = mac;
            }
        }

        private static byte[]? RenderMultiviewerUyvy1080(byte[]? pgmUyvy, byte[]? sharedAud)
        {
            if (Interlocked.CompareExchange(ref _mvRendering, 1, 0) != 0)
                return (_mvFlip & 1) == 0 ? _mvBufferA : _mvBufferB;

            try
            {
                UpdateMultiviewAudioMeters(sharedAud);

                int len = 1920 * 1080 * 2;
                _mvBufferA ??= new byte[len];
                _mvBufferB ??= new byte[len];
                byte[] dst = ((_mvFlip++) & 1) == 0 ? _mvBufferA : _mvBufferB;

                var info = MultiviewInfoProvider?.Invoke() ?? ("", "", Array.Empty<(int, string)>());
                var grid = info.GridCells ?? Array.Empty<(int, string)>();
                EnsureMultiviewHudBaked(info.PgmName, info.PvwName, grid);

                byte[]? pvwUyvy = !string.IsNullOrWhiteSpace(info.PvwName)
                    ? CallReturnBridge.ResolveCustomReturnUyvy1080?.Invoke(info.PvwName)
                    : null;

                unsafe
                {
                    fixed (byte* dPtr = dst)
                    {
                        // Fill deep ATEM slate background (U=128, Y=18, V=128, Y=18)
                        uint bgMac = (128u) | (18u << 8) | (128u << 16) | (18u << 24);
                        uint* d32 = (uint*)dPtr;
                        int totalMac = (1920 * 1080) / 2;
                        for (int i = 0; i < totalMac; i++) d32[i] = bgMac;

                        // Top-Left: PVW (936x502 at 16, 46, footer=32px below video) with Green border
                        BlitUyvyTile(pvwUyvy ?? pgmUyvy, dPtr, 16, 46, 936, 502, borderColor: 2, footerH: 32);
                        // Top-Right: PGM (900x502 at 968, 46, footer=32px below video) with Red border
                        BlitUyvyTile(pgmUyvy, dPtr, 968, 46, 900, 502, borderColor: 1, footerH: 32);

                        // Live stereo L/R VU meters right next to PGM (x=1876..1904, y=50..526)
                        DrawAudioMeterBarUyvy(dPtr, 1876, 50, 12, 476, _mvVuL);
                        DrawAudioMeterBarUyvy(dPtr, 1892, 50, 12, 476, _mvVuR);

                        // Dynamic Bottom Source Grid (exact same visible sources & cols/rows as MultiviewerWindow)
                        int count = grid.Length;
                        if (count > 0)
                        {
                            int cols = count <= 4 ? Math.Max(1, count) : (count <= 8 ? 4 : (count <= 10 ? 5 : 6));
                            int rows = Math.Max(1, (int)Math.Ceiling(count / (double)cols));
                            int gapX = 12, gapY = 10;
                            int gridX = 16, gridY = 560, gridW = 1888, gridH = 508;
                            int cellW = ((gridW - gapX * (cols - 1)) / cols) & ~1;
                            int cellH = (gridH - gapY * (rows - 1)) / rows;
                            int footerH = Math.Clamp(cellH / 8, 22, 30);

                            for (int i = 0; i < count; i++)
                            {
                                int col = i % cols;
                                int row = i / cols;
                                int tx = (gridX + col * (cellW + gapX)) & ~1;
                                int ty = gridY + row * (cellH + gapY);
                                string srcName = grid[i].Name;
                                byte[]? srcUyvy = !string.IsNullOrWhiteSpace(srcName)
                                    ? CallReturnBridge.ResolveCustomReturnUyvy1080?.Invoke(srcName)
                                    : null;
                                int border = 0; // slate
                                if (!string.IsNullOrWhiteSpace(srcName))
                                {
                                    if (string.Equals(srcName, info.PgmName, StringComparison.OrdinalIgnoreCase)) border = 1; // red
                                    else if (string.Equals(srcName, info.PvwName, StringComparison.OrdinalIgnoreCase)) border = 2; // green
                                }
                                BlitUyvyTile(srcUyvy, dPtr, tx, ty, cellW, cellH, border, footerH);
                            }
                        }

                        // Blend cached ATEM HUD (only ~145 active scanlines -> <0.25ms)
                        if (_mvHudUyvy != null && _mvHudAlpha != null && _mvHudRowActive != null)
                        {
                            fixed (byte* hUyvy = _mvHudUyvy)
                            fixed (byte* hAlpha = _mvHudAlpha)
                            {
                                for (int y = 0; y < 1080; y++)
                                {
                                    if (!_mvHudRowActive[y]) continue;
                                    byte* dRow = dPtr + y * 1920 * 2;
                                    byte* sRow = hUyvy + y * 1920 * 2;
                                    byte* aRow = hAlpha + y * 1920;

                                    for (int x = 0; x < 1920; x += 2)
                                    {
                                        int a0 = aRow[x];
                                        int a1 = aRow[x + 1];
                                        if ((a0 | a1) == 0) continue;

                                        int off = x * 2;
                                        if (a0 == 255 && a1 == 255)
                                        {
                                            *(uint*)(dRow + off) = *(uint*)(sRow + off);
                                        }
                                        else
                                        {
                                            int am = (a0 + a1) >> 1;
                                            int invM = 255 - am;
                                            int inv0 = 255 - a0;
                                            int inv1 = 255 - a1;
                                            dRow[off] = (byte)((sRow[off] * am + dRow[off] * invM) >> 8);
                                            dRow[off + 1] = (byte)((sRow[off + 1] * a0 + dRow[off + 1] * inv0) >> 8);
                                            dRow[off + 2] = (byte)((sRow[off + 2] * am + dRow[off + 2] * invM) >> 8);
                                            dRow[off + 3] = (byte)((sRow[off + 3] * a1 + dRow[off + 3] * inv1) >> 8);
                                        }
                                    }
                                }
                            }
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

        private static unsafe void BlitUyvyTile(byte[]? srcUyvy, byte* dst1080, int dx, int dy, int dw, int dh, int borderColor, int footerH = 0)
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
            int ih = dh - b * 2 - footerH;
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

