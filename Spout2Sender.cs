using System;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Threading;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Zero-copy GPU Spout2 sender using Vortice.Direct3D11 shared textures + Spout2 shared-memory IPC.
    /// Allows OBS (obs-spout2-plugin), Resolume, TouchDesigner, and any Spout2 receiver on this PC
    /// to ingest DecklinkSwitcher's 1080p PGM feed directly from the GPU.
    /// </summary>
    public class Spout2Sender : IDisposable
    {
        private const string SenderNamesMapName = "SpoutSenderNames";
        private const string SenderNamesMutexName = "SpoutSenderNames_mutex";
        private const int MaxSenders = 100;
        private const int SenderNameLen = 256;
        private const int SharedTexInfoSize = 280; // 4*4 + 256 + 4 + 4 padding

        private readonly object _lock = new object();
        private ID3D11Device? _device;
        private ID3D11DeviceContext? _context;
        private ID3D11Texture2D? _sharedTex;
        private IntPtr _sharedHandle;

        private MemoryMappedFile? _namesMmf;
        private MemoryMappedViewAccessor? _namesView;
        private MemoryMappedFile? _infoMmf;
        private MemoryMappedViewAccessor? _infoView;
        private Mutex? _senderMutex;

        private byte[]? _bgraBuffer;
        private int _width = 1920;
        private int _height = 1080;
        private string _senderName = "DeckLink Switcher PGM";
        private volatile bool _isRunning;

        public bool IsRunning => _isRunning;
        public string SenderName => _senderName;
        public string LastError { get; private set; } = "";
        public Action<string>? OnLog;

        public bool Start(string senderName = "DeckLink Switcher PGM", int width = 1920, int height = 1080)
        {
            lock (_lock)
            {
                if (_isRunning) return true;

                try
                {
                    LastError = "";
                    _senderName = string.IsNullOrWhiteSpace(senderName) ? "DeckLink Switcher PGM" : senderName.Trim();
                    _width = width;
                    _height = height;
                    _bgraBuffer = new byte[_width * _height * 4];

                    D3D11.D3D11CreateDevice(
                        null,
                        DriverType.Hardware,
                        DeviceCreationFlags.BgraSupport,
                        new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 },
                        out _device,
                        out _context);

                    if (_device == null || _context == null)
                        throw new InvalidOperationException("Failed to create D3D11 device.");

                    var texDesc = new Texture2DDescription
                    {
                        Width = (uint)_width,
                        Height = (uint)_height,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = Format.B8G8R8A8_UNorm,
                        SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Default,
                        BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                        CPUAccessFlags = CpuAccessFlags.None,
                        MiscFlags = ResourceOptionFlags.Shared
                    };

                    _sharedTex = _device.CreateTexture2D(texDesc);
                    using (var dxgiRes = _sharedTex.QueryInterface<IDXGIResource>())
                    {
                        _sharedHandle = dxgiRes.SharedHandle;
                    }
                    if (_sharedHandle == IntPtr.Zero)
                        throw new InvalidOperationException("Failed to acquire DXGI shared texture handle.");

                    // 1. Create/open per-sender SharedTextureInfo map + mutex
                    _senderMutex = new Mutex(false, _senderName + "_mutex");
                    _infoMmf = MemoryMappedFile.CreateOrOpen(_senderName, SharedTexInfoSize, MemoryMappedFileAccess.ReadWrite);
                    _infoView = _infoMmf.CreateViewAccessor(0, SharedTexInfoSize, MemoryMappedFileAccess.ReadWrite);

                    _infoView.Write(0, (uint)_sharedHandle.ToInt64());
                    _infoView.Write(4, (uint)_width);
                    _infoView.Write(8, (uint)_height);
                    _infoView.Write(12, (uint)Format.B8G8R8A8_UNorm); // 87
                    _infoView.Write(16, 0u); // usage
                    byte[] descBytes = new byte[256];
                    _infoView.WriteArray(20, descBytes, 0, descBytes.Length);
                    _infoView.Write(276, 1u); // partnerId

                    // 2. Register in global SpoutSenderNames map
                    RegisterSenderName(_senderName);

                    int uyvyLen = _width * _height * 2;
                    _uyvyRing = new[] { new byte[uyvyLen], new byte[uyvyLen] };
                    _latestUyvySlot = null;
                    _framePending = 0;
                    _droppedFrames = 0;
                    _workerCts = new CancellationTokenSource();
                    _frameSignal.Reset();
                    _isRunning = true;
                    _workerTask = Task.Run(() => WorkerLoop(_workerCts.Token), _workerCts.Token);
                    OnLog?.Invoke($"[Spout2] Started sender \"{_senderName}\" ({_width}x{_height}, handle=0x{_sharedHandle.ToInt64():X})");
                    return true;
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    OnLog?.Invoke($"[Spout2] Start failed: {ex.Message}");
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
            int expectedLen = _width * _height * 2;
            if (!_isRunning || uyvyBytes == null || uyvyBytes.Length < expectedLen || _uyvyRing == null) return;

            if (Interlocked.Exchange(ref _framePending, 1) == 1)
                Interlocked.Increment(ref _droppedFrames);

            byte[] slot = _uyvyRing[_uyvyRingIdx++ & 1];
            Buffer.BlockCopy(uyvyBytes, 0, slot, 0, expectedLen);
            _latestUyvySlot = slot;
            _frameSignal.Set();
        }

        private unsafe void WorkerLoop(CancellationToken ct)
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
                    if (!_isRunning || _context == null || _sharedTex == null || _bgraBuffer == null) return;

                    try
                    {
                        MainWindow.ConvertUyvy1080ToBgra1080(uyvyBytes, _bgraBuffer);

                        bool acquired = false;
                        try
                        {
                            acquired = _senderMutex?.WaitOne(5) ?? false;
                            fixed (byte* pBgra = _bgraBuffer)
                            {
                                _context.UpdateSubresource(_sharedTex, 0, null, (IntPtr)pBgra, (uint)(_width * 4), 0);
                                _context.Flush();
                            }
                        }
                        finally
                        {
                            if (acquired) _senderMutex?.ReleaseMutex();
                        }
                    }
                    catch { }
                }
            }
        }

        private void RegisterSenderName(string name)
        {
            using var namesMutex = new Mutex(false, SenderNamesMutexName);
            bool acquired = false;
            try
            {
                acquired = namesMutex.WaitOne(500);
                _namesMmf = MemoryMappedFile.CreateOrOpen(SenderNamesMapName, MaxSenders * SenderNameLen, MemoryMappedFileAccess.ReadWrite);
                _namesView = _namesMmf.CreateViewAccessor(0, MaxSenders * SenderNameLen, MemoryMappedFileAccess.ReadWrite);

                byte[] slot = new byte[SenderNameLen];
                int emptySlot = -1;
                for (int i = 0; i < MaxSenders; i++)
                {
                    _namesView.ReadArray(i * SenderNameLen, slot, 0, SenderNameLen);
                    int nul = Array.IndexOf(slot, (byte)0);
                    string existing = Encoding.ASCII.GetString(slot, 0, nul >= 0 ? nul : SenderNameLen);
                    if (string.Equals(existing, name, StringComparison.Ordinal))
                        return; // already registered
                    if (emptySlot < 0 && string.IsNullOrEmpty(existing))
                        emptySlot = i;
                }

                if (emptySlot >= 0)
                {
                    Array.Clear(slot, 0, slot.Length);
                    byte[] nameBytes = Encoding.ASCII.GetBytes(name);
                    Array.Copy(nameBytes, slot, Math.Min(nameBytes.Length, SenderNameLen - 1));
                    _namesView.WriteArray(emptySlot * SenderNameLen, slot, 0, SenderNameLen);
                }
            }
            catch { }
            finally
            {
                if (acquired) try { namesMutex.ReleaseMutex(); } catch { }
            }
        }

        private void UnregisterSenderName(string name)
        {
            if (_namesView == null) return;
            try
            {
                using var namesMutex = new Mutex(false, SenderNamesMutexName);
                bool acquired = false;
                try
                {
                    acquired = namesMutex.WaitOne(500);
                    byte[] slot = new byte[SenderNameLen];
                    for (int i = 0; i < MaxSenders; i++)
                    {
                        _namesView.ReadArray(i * SenderNameLen, slot, 0, SenderNameLen);
                        int nul = Array.IndexOf(slot, (byte)0);
                        string existing = Encoding.ASCII.GetString(slot, 0, nul >= 0 ? nul : SenderNameLen);
                        if (string.Equals(existing, name, StringComparison.Ordinal))
                        {
                            Array.Clear(slot, 0, slot.Length);
                            _namesView.WriteArray(i * SenderNameLen, slot, 0, SenderNameLen);
                            break;
                        }
                    }
                }
                finally
                {
                    if (acquired) try { namesMutex.ReleaseMutex(); } catch { }
                }
            }
            catch { }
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
                if (_device == null) return;
                UnregisterSenderName(_senderName);
                CleanupLocked();
                OnLog?.Invoke($"[Spout2] Stopped sender \"{_senderName}\".");
            }
        }

        private void CleanupLocked()
        {
            _isRunning = false;
            try { _infoView?.Dispose(); } catch { }
            _infoView = null;
            try { _infoMmf?.Dispose(); } catch { }
            _infoMmf = null;
            try { _namesView?.Dispose(); } catch { }
            _namesView = null;
            try { _namesMmf?.Dispose(); } catch { }
            _namesMmf = null;
            try { _senderMutex?.Dispose(); } catch { }
            _senderMutex = null;
            try { _sharedTex?.Dispose(); } catch { }
            _sharedTex = null;
            try { _context?.Dispose(); } catch { }
            _context = null;
            try { _device?.Dispose(); } catch { }
            _device = null;
            _sharedHandle = IntPtr.Zero;
        }

        public void Dispose() => Stop();
    }
}

