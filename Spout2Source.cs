using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Zero-dependency Spout2 receiver using Vortice.Direct3D11 shared textures + Spout2 shared-memory IPC.
    /// Discovers active Spout2 senders on this PC (OBS, Resolume, TouchDesigner, Unity, vMix, etc.)
    /// and outputs 1920x1080 UYVY for PGM/Recording/Streaming + 480x270 BGRA for preview.
    /// </summary>
    public sealed class Spout2Source : IDisposable
    {
        private const string SenderNamesMapName = "SpoutSenderNames";
        private const string SenderNamesMutexName = "SpoutSenderNames_mutex";
        private const int MaxSenders = 100;
        private const int SenderNameLen = 256;
        private const int SharedTexInfoSize = 280;

        private readonly object _lock = new object();
        private CancellationTokenSource? _cts;
        private Task? _workerTask;
        private volatile bool _isRunning;
        private volatile bool _isLive;
        private string _senderName = "";

        private readonly byte[] _previewBgra480 = new byte[480 * 270 * 4];
        private readonly byte[] _uyvy1080 = new byte[1920 * 1080 * 2];

        public bool IsRunning => _isRunning;
        public bool IsLive => _isLive;
        public string ActiveSenderName => _senderName;

        public Action<byte[]>? OnPreviewBufferUpdated;
        public Action<byte[]>? OnUyvy1080Updated;
        public Action<string, bool, bool>? OnStatusChanged;
        public Action<string>? OnLog;

        /// <summary>
        /// Enumerates active Spout2 senders registered in the global SpoutSenderNames memory map.
        /// </summary>
        public static List<string> GetAvailableSenders(string? excludeSenderName = null)
        {
            var results = new List<string>();
            try
            {
                using var namesMmf = MemoryMappedFile.OpenExisting(SenderNamesMapName, MemoryMappedFileRights.Read);
                using var namesView = namesMmf.CreateViewAccessor(0, MaxSenders * SenderNameLen, MemoryMappedFileAccess.Read);

                Mutex? namesMutex = null;
                bool acquired = false;
                try
                {
                    namesMutex = new Mutex(false, SenderNamesMutexName);
                    acquired = namesMutex.WaitOne(300);
                }
                catch { }

                try
                {
                    byte[] slot = new byte[SenderNameLen];
                    for (int i = 0; i < MaxSenders; i++)
                    {
                        namesView.ReadArray(i * SenderNameLen, slot, 0, SenderNameLen);
                        int nul = Array.IndexOf(slot, (byte)0);
                        string name = Encoding.ASCII.GetString(slot, 0, nul >= 0 ? nul : SenderNameLen).Trim();
                        if (string.IsNullOrEmpty(name)) continue;
                        if (!string.IsNullOrEmpty(excludeSenderName) &&
                            string.Equals(name, excludeSenderName, StringComparison.OrdinalIgnoreCase))
                            continue;

                        // Verify the sender's SharedTextureInfo map is still live
                        if (TryReadSenderInfo(name, out uint handle, out uint w, out uint h, out _) &&
                            handle != 0 && w > 0 && h > 0)
                        {
                            if (!results.Contains(name))
                                results.Add(name);
                        }
                    }
                }
                finally
                {
                    if (acquired) try { namesMutex?.ReleaseMutex(); } catch { }
                    try { namesMutex?.Dispose(); } catch { }
                }
            }
            catch (FileNotFoundException)
            {
                // No Spout2 senders active yet
            }
            catch { }

            return results;
        }

        private static bool TryReadSenderInfo(string senderName, out uint shareHandle, out uint width, out uint height, out uint format)
        {
            shareHandle = 0;
            width = 0;
            height = 0;
            format = 0;
            try
            {
                using var mmf = MemoryMappedFile.OpenExisting(senderName, MemoryMappedFileRights.Read);
                using var view = mmf.CreateViewAccessor(0, SharedTexInfoSize, MemoryMappedFileAccess.Read);
                shareHandle = view.ReadUInt32(0);
                width = view.ReadUInt32(4);
                height = view.ReadUInt32(8);
                format = view.ReadUInt32(12);
                return shareHandle != 0 && width > 0 && height > 0;
            }
            catch
            {
                return false;
            }
        }

        public bool Start(string senderName)
        {
            if (string.IsNullOrWhiteSpace(senderName))
                return false;

            Stop();

            lock (_lock)
            {
                _senderName = senderName.Trim();
                _cts = new CancellationTokenSource();
                _isRunning = true;
                _isLive = false;
                var token = _cts.Token;
                string target = _senderName;

                OnStatusChanged?.Invoke("CONNECTING...", false, false);
                OnLog?.Invoke($"[Spout2 Input] Connecting to \"{target}\"...");

                _workerTask = Task.Factory.StartNew(() => CaptureLoop(target, token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                return true;
            }
        }

        public void Stop()
        {
            CancellationTokenSource? cts;
            Task? worker;
            lock (_lock)
            {
                _isRunning = false;
                _isLive = false;
                cts = _cts;
                worker = _workerTask;
                _cts = null;
                _workerTask = null;
            }

            try { cts?.Cancel(); } catch { }
            try { worker?.Wait(1000); } catch { }
            try { cts?.Dispose(); } catch { }

            OnStatusChanged?.Invoke("OFFLINE", false, false);
        }

        private unsafe void CaptureLoop(string senderName, CancellationToken token)
        {
            ID3D11Device? device = null;
            ID3D11Device1? device1 = null;
            ID3D11DeviceContext? context = null;
            ID3D11Texture2D? sharedTex = null;
            ID3D11Texture2D? stagingTex = null;
            Mutex? senderMutex = null;

            uint curHandle = 0;
            int curW = 0;
            int curH = 0;
            Format curFmt = Format.Unknown;
            bool wasLive = false;

            try
            {
                D3D11.D3D11CreateDevice(
                    null,
                    DriverType.Hardware,
                    DeviceCreationFlags.BgraSupport,
                    new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 },
                    out device,
                    out context);

                if (device == null || context == null)
                {
                    OnStatusChanged?.Invoke("D3D11 ERR", false, true);
                    OnLog?.Invoke("[Spout2 Input] Failed to create D3D11 device.");
                    return;
                }
                device1 = device.QueryInterfaceOrNull<ID3D11Device1>();

                try { senderMutex = new Mutex(false, senderName + "_mutex"); } catch { }

                double ticksPerFrame = (double)Stopwatch.Frequency / 25.0;
                double nextTick = Stopwatch.GetTimestamp();

                while (!token.IsCancellationRequested && _isRunning)
                {
                    try
                    {
                        if (!TryReadSenderInfo(senderName, out uint handle, out uint w, out uint h, out uint fmtCode))
                        {
                            if (wasLive)
                            {
                                wasLive = false;
                                _isLive = false;
                                curHandle = 0;
                                sharedTex?.Dispose(); sharedTex = null;
                                stagingTex?.Dispose(); stagingTex = null;
                                OnStatusChanged?.Invoke("WAITING...", false, false);
                            }
                            Thread.Sleep(250);
                            nextTick = Stopwatch.GetTimestamp();
                            continue;
                        }

                        if (handle != curHandle || (int)w != curW || (int)h != curH || sharedTex == null || stagingTex == null)
                        {
                            sharedTex?.Dispose(); sharedTex = null;
                            stagingTex?.Dispose(); stagingTex = null;

                            IntPtr hPtr = new IntPtr(unchecked((long)(ulong)handle));
                            try { sharedTex = device.OpenSharedResource<ID3D11Texture2D>(hPtr); }
                            catch { sharedTex = null; }

                            if (sharedTex == null && device1 != null)
                            {
                                try { sharedTex = device1.OpenSharedResource1<ID3D11Texture2D>(hPtr); }
                                catch { sharedTex = null; }
                            }

                            if (sharedTex == null)
                            {
                                if (wasLive)
                                {
                                    wasLive = false;
                                    _isLive = false;
                                    OnStatusChanged?.Invoke("OPEN ERR", false, true);
                                }
                                Thread.Sleep(250);
                                nextTick = Stopwatch.GetTimestamp();
                                continue;
                            }

                            var desc = sharedTex.Description;
                            curHandle = handle;
                            curW = (int)desc.Width;
                            curH = (int)desc.Height;
                            curFmt = desc.Format;

                            var stagingDesc = new Texture2DDescription
                            {
                                Width = desc.Width,
                                Height = desc.Height,
                                MipLevels = 1,
                                ArraySize = 1,
                                Format = desc.Format,
                                SampleDescription = new SampleDescription(1, 0),
                                Usage = ResourceUsage.Staging,
                                BindFlags = BindFlags.None,
                                CPUAccessFlags = CpuAccessFlags.Read,
                                MiscFlags = ResourceOptionFlags.None
                            };
                            stagingTex = device.CreateTexture2D(stagingDesc);

                            wasLive = true;
                            _isLive = true;
                            OnStatusChanged?.Invoke($"LIVE {curW}x{curH}", true, false);
                            OnLog?.Invoke($"[Spout2 Input] Connected to \"{senderName}\" ({curW}x{curH}, {curFmt})");
                        }

                        bool mutexAcquired = false;
                        try
                        {
                            if (senderMutex != null)
                            {
                                try { mutexAcquired = senderMutex.WaitOne(10); }
                                catch (AbandonedMutexException) { mutexAcquired = true; }
                            }
                            context.CopyResource(stagingTex, sharedTex);
                        }
                        finally
                        {
                            if (mutexAcquired) try { senderMutex?.ReleaseMutex(); } catch { }
                        }

                        var mapped = context.Map(stagingTex, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                        try
                        {
                            bool isRgba = curFmt == Format.R8G8B8A8_UNorm || curFmt == Format.R8G8B8A8_UNorm_SRgb;
                            ConvertSurfaceToOutputs((byte*)mapped.DataPointer, curW, curH, (int)mapped.RowPitch, isRgba);
                        }
                        finally
                        {
                            context.Unmap(stagingTex, 0);
                        }

                        OnUyvy1080Updated?.Invoke(_uyvy1080);
                        OnPreviewBufferUpdated?.Invoke(_previewBgra480);
                    }
                    catch (Exception ex)
                    {
                        if (wasLive)
                        {
                            wasLive = false;
                            _isLive = false;
                            OnStatusChanged?.Invoke("LOST", false, true);
                            OnLog?.Invoke($"[Spout2 Input] Capture error: {ex.Message}");
                        }
                        curHandle = 0;
                        try { sharedTex?.Dispose(); } catch { }
                        sharedTex = null;
                        try { stagingTex?.Dispose(); } catch { }
                        stagingTex = null;
                        Thread.Sleep(250);
                        nextTick = Stopwatch.GetTimestamp();
                        continue;
                    }

                    nextTick += ticksPerFrame;
                    long now = Stopwatch.GetTimestamp();
                    if (now - nextTick > Stopwatch.Frequency * 0.5)
                        nextTick = now;

                    while (!token.IsCancellationRequested && _isRunning)
                    {
                        long remaining = (long)nextTick - Stopwatch.GetTimestamp();
                        if (remaining <= 0) break;
                        double remainingMs = remaining * 1000.0 / Stopwatch.Frequency;
                        if (remainingMs > 16.5) Thread.Sleep(1);
                        else if (remainingMs > 0.5) Thread.Yield();
                        else Thread.SpinWait(50);
                    }
                }
            }
            catch (Exception ex)
            {
                OnStatusChanged?.Invoke("ERROR", false, true);
                OnLog?.Invoke($"[Spout2 Input] Fatal error: {ex.Message}");
            }
            finally
            {
                _isLive = false;
                try { senderMutex?.Dispose(); } catch { }
                try { stagingTex?.Dispose(); } catch { }
                try { sharedTex?.Dispose(); } catch { }
                try { device1?.Dispose(); } catch { }
                try { context?.Dispose(); } catch { }
                try { device?.Dispose(); } catch { }
            }
        }

        private unsafe void ConvertSurfaceToOutputs(byte* srcBase, int srcW, int srcH, int srcPitch, bool isRgba)
        {
            // 1. Downsample to 480x270 BGRA preview
            fixed (byte* dstPrev = _previewBgra480)
            {
                for (int y = 0; y < 270; y++)
                {
                    int sy = (y * srcH) / 270;
                    byte* srcRow = srcBase + sy * srcPitch;
                    byte* dstRow = dstPrev + y * 480 * 4;
                    for (int x = 0; x < 480; x++)
                    {
                        int sx = (x * srcW) / 480;
                        byte* sp = srcRow + sx * 4;
                        byte* dp = dstRow + x * 4;
                        if (isRgba)
                        {
                            dp[0] = sp[2]; // B
                            dp[1] = sp[1]; // G
                            dp[2] = sp[0]; // R
                            dp[3] = 255;
                        }
                        else
                        {
                            dp[0] = sp[0]; // B
                            dp[1] = sp[1]; // G
                            dp[2] = sp[2]; // R
                            dp[3] = 255;
                        }
                    }
                }
            }

            // 2. Convert & scale to 1920x1080 UYVY
            fixed (byte* dstUyvy = _uyvy1080)
            {
                IntPtr pSrc = (IntPtr)srcBase;
                IntPtr pDst = (IntPtr)dstUyvy;
                Parallel.For(0, 1080, MainWindow.Parallel4, y =>
                {
                    int sy = (y * srcH) / 1080;
                    byte* srcRow = (byte*)pSrc + sy * srcPitch;
                    uint* dstRow32 = (uint*)((byte*)pDst + y * 1920 * 2);

                    for (int p = 0; p < 960; p++)
                    {
                        int sx1 = ((p * 2) * srcW) / 1920;
                        int sx2 = ((p * 2 + 1) * srcW) / 1920;
                        byte* sp1 = srcRow + sx1 * 4;
                        byte* sp2 = srcRow + sx2 * 4;

                        int b1, g1, r1, b2, g2, r2;
                        if (isRgba)
                        {
                            r1 = sp1[0]; g1 = sp1[1]; b1 = sp1[2];
                            r2 = sp2[0]; g2 = sp2[1]; b2 = sp2[2];
                        }
                        else
                        {
                            b1 = sp1[0]; g1 = sp1[1]; r1 = sp1[2];
                            b2 = sp2[0]; g2 = sp2[1]; r2 = sp2[2];
                        }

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

        public void Dispose() => Stop();
    }
}

