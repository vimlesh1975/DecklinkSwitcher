using System;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Threading;
using Microsoft.Win32;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Feeds DecklinkSwitcher's composited 1080p UYVY PGM frame into DecklinkSwitcher's own
    /// DirectShow Virtual Camera filter ("DeckLink Switcher Virtual Camera") via its isolated
    /// "DecklinkSwitcherVC" shared memory IPC (triple-buffered 1920x1080 NV12).
    /// Completely independent of OBS Studio.
    /// </summary>
    public class VirtualCamSender : IDisposable
    {
        private const string SharedMemoryName = "DecklinkSwitcherVC";
        public const string DefaultFriendlyName = "DeckLink Switcher Virtual Camera";
        private const string VideoCaptureCategoryClsid = "{860BB310-5D01-11D0-BD3B-00A0C911CE86}";
        private const string VirtualCamClsid = "{D3C7B101-4E5A-4B29-9F1A-7C8E2B104001}";
        private static readonly byte[] DirectShowFilterData =
        {
            0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x20, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x30, 0x70, 0x69, 0x33, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x30, 0x74, 0x79, 0x33, 0x00, 0x00, 0x00, 0x00,
            0x38, 0x00, 0x00, 0x00, 0x48, 0x00, 0x00, 0x00, 0x76, 0x69, 0x64, 0x73, 0x00, 0x00, 0x10, 0x00,
            0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71, 0x4E, 0x56, 0x31, 0x32, 0x00, 0x00, 0x10, 0x00,
            0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71
        };
        private const uint QueueStateInvalid = 0;
        private const uint QueueStateStarting = 1;
        private const uint QueueStateReady = 2;
        private const uint QueueStateStopping = 3;

        private const int HeaderSize = 96;      // sizeof(queue_header) aligned to 32 bytes
        private const int FrameHeaderSize = 32; // sizeof(frame_header) aligned to 32 bytes

        private readonly object _lock = new object();
        private MemoryMappedFile? _mmf;
        private MemoryMappedViewAccessor? _view;
        private int _width = 1920;
        private int _height = 1080;
        private uint _writeIdx;
        private uint[] _offsets = new uint[3];
        private long _startTimestamp;
        private volatile bool _isRunning;

        public bool IsRunning => _isRunning;
        public string LastError { get; private set; } = "";
        public volatile bool MirrorHorizontal = false;
        public Action<string>? OnLog;

        public bool Start(int width = 1920, int height = 1080, int fps = 25)
        {
            lock (_lock)
            {
                if (_isRunning) return true;

                try
                {
                    LastError = "";
                    EnsureFriendlyName(DefaultFriendlyName);
                    _width = width;
                    _height = height;

                    int nv12Size = Align32(width * height * 3 / 2);
                    int slotSize = FrameHeaderSize + nv12Size;
                    long totalSize = HeaderSize + (long)slotSize * 3;

                    try
                    {
                        _mmf = MemoryMappedFile.CreateOrOpen(SharedMemoryName, totalSize, MemoryMappedFileAccess.ReadWrite);
                    }
                    catch
                    {
                        _mmf = MemoryMappedFile.OpenExisting(SharedMemoryName, MemoryMappedFileRights.ReadWrite);
                    }
                    _view = _mmf.CreateViewAccessor(0, totalSize, MemoryMappedFileAccess.ReadWrite);

                    _offsets[0] = (uint)HeaderSize;
                    _offsets[1] = (uint)(HeaderSize + slotSize);
                    _offsets[2] = (uint)(HeaderSize + slotSize * 2);
                    _writeIdx = 0;
                    _startTimestamp = Stopwatch.GetTimestamp();

                    ulong interval100Ns = (ulong)(10_000_000L / Math.Max(1, fps));

                    _view.Write(8, QueueStateStarting); // state
                    _view.Write(0, 0u);               // write_idx
                    _view.Write(4, 0u);               // read_idx
                    _view.Write(12, _offsets[0]);
                    _view.Write(16, _offsets[1]);
                    _view.Write(20, _offsets[2]);
                    _view.Write(24, 0u);              // type = 0 (video)
                    _view.Write(28, (uint)width);     // cx
                    _view.Write(32, (uint)height);    // cy
                    _view.Write(36, 0u);              // padding
                    _view.Write(40, interval100Ns);   // interval (100ns units)
                    for (int off = 48; off < HeaderSize; off += 4)
                        _view.Write(off, 0u);

                    Thread.MemoryBarrier();
                    _view.Write(8, QueueStateReady);

                    int uyvyLen = width * height * 2;
                    _uyvyRing = new[] { new byte[uyvyLen], new byte[uyvyLen] };
                    _latestUyvySlot = null;
                    _framePending = 0;
                    _droppedFrames = 0;
                    _workerCts = new CancellationTokenSource();
                    _frameSignal.Reset();
                    _isRunning = true;
                    _workerTask = Task.Run(() => WorkerLoop(_workerCts.Token), _workerCts.Token);
                    OnLog?.Invoke($"[VirtualCam] Started ({width}x{height} @ {fps}fps NV12 -> {DefaultFriendlyName})");
                    return true;
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    OnLog?.Invoke($"[VirtualCam] Start failed: {ex.Message}");
                    CleanupLocked();
                    return false;
                }
            }
        }

        private byte[][]? _uyvyRing;
        private int _uyvyRingIdx;
        private volatile byte[]? _latestUyvySlot;
        private int _framePending;
        private long _droppedFrames;
        public long DroppedFrames => Interlocked.Read(ref _droppedFrames);
        private readonly AutoResetEvent _frameSignal = new(false);
        private CancellationTokenSource? _workerCts;
        private Task? _workerTask;

        public void PushFrame(byte[] uyvyBytes)
        {
            if (!_isRunning || uyvyBytes == null) return;

            int expectedUyvyLen = _width * _height * 2;
            if (uyvyBytes.Length < expectedUyvyLen || _uyvyRing == null) return;

            if (Interlocked.Exchange(ref _framePending, 1) == 1)
            {
                Interlocked.Increment(ref _droppedFrames);
            }

            byte[] slot = _uyvyRing[_uyvyRingIdx++ & 1];
            Buffer.BlockCopy(uyvyBytes, 0, slot, 0, expectedUyvyLen);
            _latestUyvySlot = slot;
            _frameSignal.Set();
        }

        private void WorkerLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _isRunning)
            {
                if (!_frameSignal.WaitOne(100)) continue;
                if (ct.IsCancellationRequested || !_isRunning) break;

                Interlocked.Exchange(ref _framePending, 0);
                byte[]? uyvyBytes = _latestUyvySlot;
                if (uyvyBytes == null) continue;

                lock (_lock)
                {
                    if (!_isRunning || _view == null) return;

                    try
                    {
                        uint nextIdx = _writeIdx + 1;
                        uint slotOffset = _offsets[nextIdx % 3];

                        long elapsedTicks = Stopwatch.GetTimestamp() - _startTimestamp;
                        ulong timestamp100Ns = (ulong)((double)elapsedTicks * 10_000_000.0 / Stopwatch.Frequency);
                        _view.Write(slotOffset, timestamp100Ns);

                        unsafe
                        {
                            byte* dstBase = null;
                            _view.SafeMemoryMappedViewHandle.AcquirePointer(ref dstBase);
                            try
                            {
                                byte* dstY = dstBase + slotOffset + FrameHeaderSize;
                                byte* dstUV = dstY + (_width * _height);

                                fixed (byte* srcBase = uyvyBytes)
                                {
                                    ConvertUyvyToNv12(srcBase, dstY, dstUV, _width, _height, MirrorHorizontal);
                                }
                            }
                            finally
                            {
                                _view.SafeMemoryMappedViewHandle.ReleasePointer();
                            }
                        }

                        Thread.MemoryBarrier();
                        _writeIdx = nextIdx;
                        _view.Write(0, _writeIdx);
                    }
                    catch (Exception ex)
                    {
                        OnLog?.Invoke($"[VirtualCam] Frame push error: {ex.Message}");
                    }
                }
            }
        }

        private static unsafe void ConvertUyvyToNv12(byte* src, byte* dstY, byte* dstUV, int width, int height, bool mirrorHorizontal)
        {
            int srcStride = width * 2;
            int halfHeight = height / 2;
            int halfWidth = width / 2;

            for (int rowPair = 0; rowPair < halfHeight; rowPair++)
            {
                byte* s0 = src + (rowPair * 2) * srcStride;
                byte* s1 = s0 + srcStride;
                byte* y0 = dstY + (rowPair * 2) * width;
                byte* y1 = y0 + width;
                byte* uv = dstUV + rowPair * width;

                for (int pair = 0; pair < halfWidth; pair++)
                {
                    int si = pair * 4;
                    int dstPair = mirrorHorizontal ? (halfWidth - 1 - pair) : pair;
                    int yi = dstPair * 2;

                    byte u0 = s0[si];
                    byte v0 = s0[si + 2];
                    byte u1 = s1[si];
                    byte v1 = s1[si + 2];

                    if (mirrorHorizontal)
                    {
                        y0[yi] = s0[si + 3];
                        y0[yi + 1] = s0[si + 1];
                        y1[yi] = s1[si + 3];
                        y1[yi + 1] = s1[si + 1];
                    }
                    else
                    {
                        y0[yi] = s0[si + 1];
                        y0[yi + 1] = s0[si + 3];
                        y1[yi] = s1[si + 1];
                        y1[yi + 1] = s1[si + 3];
                    }

                    uv[yi] = (byte)((u0 + u1 + 1) >> 1);
                    uv[yi + 1] = (byte)((v0 + v1 + 1) >> 1);
                }
            }
        }

        public void Stop()
        {
            _isRunning = false;
            try { _workerCts?.Cancel(); } catch { }
            try { _frameSignal.Set(); } catch { }
            try { _workerTask?.Wait(500); } catch { }
            try { _workerCts?.Dispose(); } catch { }
            _workerCts = null;
            _workerTask = null;

            lock (_lock)
            {
                if (_mmf == null) return;
                try
                {
                    _view?.Write(8, QueueStateStopping);
                    Thread.MemoryBarrier();
                }
                catch { }

                CleanupLocked();
                OnLog?.Invoke("[VirtualCam] Stopped.");
            }
        }

        private void CleanupLocked()
        {
            _isRunning = false;
            try { _view?.Dispose(); } catch { }
            _view = null;
            try { _mmf?.Dispose(); } catch { }
            _mmf = null;
        }

        public static void EnsureFriendlyName(string friendlyName = DefaultFriendlyName)
        {
            string baseDir = AppContext.BaseDirectory;
            GrantAppPackageReadExecute(System.IO.Path.Combine(baseDir, "placeholder.png"));
            EnsureModuleRegistered(System.IO.Path.Combine(baseDir, "DecklinkSwitcherVirtualCamera64.dll"), RegistryView.Registry64, friendlyName);
            EnsureModuleRegistered(System.IO.Path.Combine(baseDir, "DecklinkSwitcherVirtualCamera32.dll"), RegistryView.Registry32, friendlyName);
        }

        private static void EnsureModuleRegistered(string dllPath, RegistryView view, string friendlyName)
        {
            if (!System.IO.File.Exists(dllPath)) return;
            GrantAppPackageReadExecute(dllPath);
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using (var clsidKey = hklm.CreateSubKey($@"SOFTWARE\Classes\CLSID\{VirtualCamClsid}", writable: true))
                {
                    clsidKey?.SetValue(null, friendlyName, RegistryValueKind.String);
                }
                using (var inprocKey = hklm.CreateSubKey($@"SOFTWARE\Classes\CLSID\{VirtualCamClsid}\InprocServer32", writable: true))
                {
                    inprocKey?.SetValue(null, dllPath, RegistryValueKind.String);
                    inprocKey?.SetValue("ThreadingModel", "Both", RegistryValueKind.String);
                }
                using (var instKey = hklm.CreateSubKey($@"SOFTWARE\Classes\CLSID\{VideoCaptureCategoryClsid}\Instance\{VirtualCamClsid}", writable: true))
                {
                    instKey?.SetValue("FriendlyName", friendlyName, RegistryValueKind.String);
                    instKey?.SetValue("CLSID", VirtualCamClsid, RegistryValueKind.String);
                    instKey?.SetValue("FilterData", DirectShowFilterData, RegistryValueKind.Binary);
                }
            }
            catch { }
        }

        private static void GrantAppPackageReadExecute(string filePath)
        {
            if (!System.IO.File.Exists(filePath)) return;
            try
            {
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = "icacls.exe",
                    Arguments = $"\"{filePath}\" /grant *S-1-15-2-1:(RX) /Q",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                p?.WaitForExit(2000);
            }
            catch { }
        }

        private static int Align32(int size) => (size + 31) & ~31;

        public void Dispose()
        {
            Stop();
        }
    }
}

