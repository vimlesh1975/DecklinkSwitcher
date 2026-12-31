using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using DeckLinkAPI;

namespace DecklinkSwitcher
{
    public class DeckLinkDevice : IDeckLinkInputCallback, IDeckLinkInputCallback_v14_2_1
    {
        public string _roleName;
        private IDeckLink _deckLink;
        private DeckLinkInputCompat? _deckLinkInput;
        private DeckLinkOutputCompat? _deckLinkOutput;
        private DeckLinkKeyerCompat? _deckLinkKeyer;
        private volatile bool _fillKeyMode;
        private volatile bool _fillKeyHwActive;
        private object? _reusableFillKeyFrame;
        private readonly object _fillKeyLock = new object();
        private bool _isCapturing = false;
        private volatile bool _isPlaying = false;
        private int _frameCount = 0;
        private long _lastValidFrameTick = 0;
        public bool HasValidSignal
        {
            get
            {
                long last = System.Threading.Interlocked.Read(ref _lastValidFrameTick);
                return last != 0 && (Environment.TickCount64 - last) < 2000;
            }
        }
        
        public bool IsProgramSource { get; set; } = false;
        public float AudioLevel { get; set; } = 1.0f;

        public System.Windows.Media.Imaging.WriteableBitmap PreviewBitmap;
        private long _lastPreviewTicks = 0;
        private int _lastAudioMeterTicks = 0;
        private byte[] _previewBuffer = new byte[480 * 270 * 4];
        private byte[] _previewBufferAlt = new byte[480 * 270 * 4];
        private bool _useAltPreviewBuffer = false;

        public Action<object, IDeckLinkAudioInputPacket> OnVideoAndAudioArrived;
        public Action<int, int> OnAudioLevelArrived;
        public Action<byte[]> OnPreviewBufferUpdated;

        public DeckLinkDevice(IDeckLink deckLink, string roleName)
        {
            _roleName = roleName;
            _deckLink = deckLink;
            _deckLinkInput = DeckLinkInputCompat.TryWrap(_deckLink);
            _deckLinkOutput = DeckLinkOutputCompat.TryWrap(_deckLink);
            _deckLinkKeyer = DeckLinkKeyerCompat.TryWrap(_deckLink);
        }

        public bool IsFillKeyMode => _fillKeyMode;

        public bool SetFillKeyMode(bool enabled)
        {
            lock (_fillKeyLock)
            {
                _fillKeyMode = enabled;
                if (!_isPlaying || _deckLinkOutput == null)
                {
                    _fillKeyHwActive = false;
                    return true;
                }

                if (enabled)
                {
                    if (_deckLinkKeyer == null)
                    {
                        _fillKeyHwActive = false;
                        MainWindow.Log($"[{_roleName}] Hardware External Keyer (IDeckLinkKeyer) is not supported by this DeckLink card. Using normal PGM output.");
                        return false;
                    }
                    try
                    {
                        _deckLinkKeyer.Enable(1);
                        _deckLinkKeyer.SetLevel(255);
                        if (_reusableFillKeyFrame == null)
                        {
                            _deckLinkOutput.CreateVideoFrame(1920, 1080, 1920 * 4, _BMDPixelFormat.bmdFormat8BitBGRA, _BMDFrameFlags.bmdFrameFlagDefault, out _reusableFillKeyFrame);
                        }
                        _fillKeyHwActive = _reusableFillKeyFrame != null;
                        MainWindow.Log($"[{_roleName}] DeckLink External Fill+Key ENABLED (bmdFormat8BitBGRA).");
                        return _fillKeyHwActive;
                    }
                    catch (Exception ex)
                    {
                        _fillKeyHwActive = false;
                        MainWindow.Log($"[{_roleName}] Failed to enable External Fill+Key: {ex.Message}");
                        return false;
                    }
                }
                else
                {
                    _fillKeyHwActive = false;
                    try { _deckLinkKeyer?.Disable(); } catch { }
                    MainWindow.Log($"[{_roleName}] DeckLink External Fill+Key DISABLED (normal PGM UYVY).");
                    return true;
                }
            }
        }

        private _BMDDisplayMode _currentDisplayMode = _BMDDisplayMode.bmdModeHD1080i50;
        public _BMDDisplayMode CurrentDisplayMode => _currentDisplayMode;

        private static readonly int[] _palTo1080XMap = BuildPalTo1080XMap();

        private static int[] BuildPalTo1080XMap()
        {
            int[] map = new int[960];
            for (int mp = 0; mp < 960; mp++)
            {
                int x = mp * 2;
                int srcX = (int)((long)x * 720 / 1920);
                if (srcX > 718) srcX = 718;
                map[mp] = (srcX / 2) * 4;
            }
            return map;
        }

        public static unsafe void ScalePalUyvyTo1080Uyvy(byte* src, int srcRowBytes, byte* dest, int destRowBytes)
        {
            Parallel.For(0, 1080, MainWindow.Parallel4, y =>
            {
                int srcY = (y * 576) / 1080;
                byte* srcLine = src + (srcY * srcRowBytes);
                byte* destLine = dest + (y * destRowBytes);

                fixed (int* xMap = _palTo1080XMap)
                {
                    uint* dest32 = (uint*)destLine;
                    for (int mp = 0; mp < 960; mp++)
                    {
                        dest32[mp] = *(uint*)(srcLine + xMap[mp]);
                    }
                }
            });
        }

        public static unsafe void ScaleUyvyTo1080Uyvy(byte* src, int srcW, int srcH, int srcRowBytes, byte* dest, int destRowBytes)
        {
            if (srcW == 720 && srcH == 576)
            {
                ScalePalUyvyTo1080Uyvy(src, srcRowBytes, dest, destRowBytes);
                return;
            }

            Parallel.For(0, 1080, MainWindow.Parallel4, y =>
            {
                int srcY = (y * srcH) / 1080;
                if (srcY >= srcH) srcY = srcH - 1;
                byte* srcLine = src + (srcY * srcRowBytes);
                byte* destLine = dest + (y * destRowBytes);

                uint* dest32 = (uint*)destLine;
                for (int mp = 0; mp < 960; mp++)
                {
                    int x = mp * 2;
                    int srcX = (int)((long)x * srcW / 1920);
                    if (srcX >= srcW - 1) srcX = srcW - 2;
                    dest32[mp] = *(uint*)(srcLine + (srcX / 2) * 4);
                }
            });
        }

        public bool StartCapture(_BMDDisplayMode displayMode = _BMDDisplayMode.bmdModeHD1080i50, bool enableFormatDetection = true)
        {
            if (_isCapturing) return true;
            if (_deckLinkInput == null)
            {
                MainWindow.Log($"[{_roleName}] Device does not support IDeckLinkInput (or driver mismatch).");
                return false;
            }

            _currentDisplayMode = displayMode;
            MainWindow.Log($"[{_roleName}] Starting capture with mode: {displayMode}, autoDetect: {enableFormatDetection}");
            try
            {
                _deckLinkInput.SetCallback(this);

                var flags = enableFormatDetection
                    ? _BMDVideoInputFlags.bmdVideoInputEnableFormatDetection
                    : _BMDVideoInputFlags.bmdVideoInputFlagDefault;

                try
                {
                    _deckLinkInput.EnableVideoInput(displayMode, _BMDPixelFormat.bmdFormat8BitYUV, flags);
                }
                catch (Exception ex)
                {
                    MainWindow.Log($"[{_roleName}] EnableVideoInput with flags {flags} failed: {ex.Message}. Falling back to default flag...");
                    _deckLinkInput.EnableVideoInput(displayMode, _BMDPixelFormat.bmdFormat8BitYUV, _BMDVideoInputFlags.bmdVideoInputFlagDefault);
                }

                _deckLinkInput.EnableAudioInput(_BMDAudioSampleRate.bmdAudioSampleRate48kHz, _BMDAudioSampleType.bmdAudioSampleType16bitInteger, 2);
                _deckLinkInput.StartStreams();
                _isCapturing = true;
                return true;
            }
            catch (Exception ex)
            {
                MainWindow.Log($"[{_roleName}] Capture failed: {ex.Message}");
                return false;
            }
        }

        public void StopCapture()
        {
            if (!_isCapturing) return;
            _isCapturing = false;
            OnVideoAndAudioArrived = null;
            OnPreviewBufferUpdated = null;
            OnAudioLevelArrived = null;
            try { _deckLinkInput?.SetCallback(null); } catch { }
            try { _deckLinkInput?.StopStreams(); } catch { }
            try { _deckLinkInput?.DisableVideoInput(); } catch { }
            try { _deckLinkInput?.DisableAudioInput(); } catch { }
        }

        private int _outWidth = 1920;
        private int _outHeight = 1080;
        private object? _reusableScaledOutputFrame;

        private static (int W, int H) GetDimensionsForMode(_BMDDisplayMode mode) => mode switch
        {
            _BMDDisplayMode.bmdModeHD720p50 or _BMDDisplayMode.bmdModeHD720p5994 or _BMDDisplayMode.bmdModeHD720p60 => (1280, 720),
            _BMDDisplayMode.bmdModePAL or _BMDDisplayMode.bmdModePALp => (720, 576),
            _BMDDisplayMode.bmdModeNTSC or _BMDDisplayMode.bmdModeNTSCp or _BMDDisplayMode.bmdModeNTSC2398 => (720, 486),
            _ => (1920, 1080)
        };

        public bool StartPlayback(_BMDDisplayMode displayMode = _BMDDisplayMode.bmdModeHD1080i50)
        {
            if (_isPlaying) return true;
            if (_deckLinkOutput == null)
            {
                MainWindow.Log($"[{_roleName}] Device does not support IDeckLinkOutput (or driver mismatch).");
                return false;
            }

            (_outWidth, _outHeight) = GetDimensionsForMode(displayMode);
            MainWindow.Log($"[{_roleName}] Starting playback with mode: {displayMode} ({_outWidth}x{_outHeight})");
            try 
            {
                MainWindow.Log($"[{_roleName}] Starting playback ({_deckLinkOutput.DriverInterfaceVersion}) with mode: {displayMode}");
                _deckLinkOutput.EnableVideoOutput(displayMode, _BMDVideoOutputFlags.bmdVideoOutputFlagDefault);
                _deckLinkOutput.EnableAudioOutput(_BMDAudioSampleRate.bmdAudioSampleRate48kHz, _BMDAudioSampleType.bmdAudioSampleType16bitInteger, 2, _BMDAudioOutputStreamType.bmdAudioOutputStreamContinuous);
                // Probe buffer compatibility before committing hardware output
                _deckLinkOutput.CreateVideoFrame(1920, 1080, 1920 * 2, _BMDPixelFormat.bmdFormat8BitYUV, _BMDFrameFlags.bmdFrameFlagDefault, out var probeFrame);
                if (probeFrame != null && !DeckLinkFrameCompat.IsBufferSupported(probeFrame))
                {
                    throw new InvalidCastException("DeckLink driver does not support compatible video frame buffers.");
                }
                _deckLinkAudioTask = Task.Run(DeckLinkAudioOutputWorker);
                _systemAudioTask = Task.Run(SystemAudioOutputWorker);
                _isPlaying = true;
                if (MainWindow.DeckLinkFillKeyMode)
                {
                    SetFillKeyMode(true);
                }
                return true;
            }
            catch (Exception ex)
            {
                MainWindow.Log($"[{_roleName}] Playback failed: {ex.Message}");
                try { _deckLinkOutput?.DisableVideoOutput(); } catch { }
                try { _deckLinkOutput?.DisableAudioOutput(); } catch { }
                return false;
            }
        }

        public void StopPlayback()
        {
            if (!_isPlaying) return;
            _isPlaying = false;
            StopDisplayWorker();
            int waitMs = 0;
            while (Volatile.Read(ref _isDisplaying) != 0 && waitMs < 250)
            {
                Thread.Sleep(10);
                waitMs += 10;
            }
            try { _audioOutputQueue.CompleteAdding(); } catch { }
            try { _systemAudioQueue.CompleteAdding(); } catch { }
            try { _deckLinkAudioTask?.Wait(250); } catch { }
            try { _systemAudioTask?.Wait(250); } catch { }
            lock (_fillKeyLock)
            {
                try { _deckLinkKeyer?.Disable(); } catch { }
                _fillKeyHwActive = false;
                _reusableFillKeyFrame = null;
            }
            try { _deckLinkOutput?.DisableVideoOutput(); } catch { }
            try { _deckLinkOutput?.DisableAudioOutput(); } catch { }
            _reusableOutputFrame = null;
            _reusableScaledOutputFrame = null;
        }

        private void QueueAudioOutput(IntPtr audioBuffer, uint sampleCount)
        {
            if (audioBuffer == IntPtr.Zero || sampleCount == 0 || _audioOutputQueue.IsAddingCompleted) return;

            byte[] data = new byte[checked((int)sampleCount * 4)];
            System.Runtime.InteropServices.Marshal.Copy(audioBuffer, data, 0, data.Length);
            var packet = new PendingAudioPacket { Data = data, SampleCount = sampleCount };
            EnqueueLatest(_audioOutputQueue, packet, ref _deckLinkAudioDrops);
            EnqueueLatest(_systemAudioQueue, packet, ref _systemAudioDrops);

            long now = Environment.TickCount64;
            long next = Interlocked.Read(ref _nextOutputDiagnosticsTick);
            if (now >= next && Interlocked.CompareExchange(ref _nextOutputDiagnosticsTick, now + 2000, next) == next)
            {
                MainWindow.Log($"Output audio diagnostic decklinkDepth={_audioOutputQueue.Count}, decklinkDrops={Interlocked.Read(ref _deckLinkAudioDrops)}, monitorDepth={_systemAudioQueue.Count}, monitorDrops={Interlocked.Read(ref _systemAudioDrops)}, monitorBufferedMs={SystemAudioPlayer.BufferedMilliseconds}");
            }
        }

        private static void EnqueueLatest(System.Collections.Concurrent.BlockingCollection<PendingAudioPacket> queue, PendingAudioPacket packet, ref long dropCount)
        {
            while (!queue.TryAdd(packet))
            {
                if (queue.IsAddingCompleted) return;
                if (queue.TryTake(out _)) Interlocked.Increment(ref dropCount);
            }
        }

        private void DeckLinkAudioOutputWorker()
        {
            foreach (var packet in _audioOutputQueue.GetConsumingEnumerable())
            {
                IntPtr audioBuffer = System.Runtime.InteropServices.Marshal.AllocCoTaskMem(packet.Data.Length);
                try
                {
                    System.Runtime.InteropServices.Marshal.Copy(packet.Data, 0, audioBuffer, packet.Data.Length);
                    try { uint written; _deckLinkOutput.WriteAudioSamplesSync(audioBuffer, packet.SampleCount, out written); } catch { }
                }
                finally { System.Runtime.InteropServices.Marshal.FreeCoTaskMem(audioBuffer); }
            }
        }

        private void SystemAudioOutputWorker()
        {
            foreach (var packet in _systemAudioQueue.GetConsumingEnumerable())
            {
                SystemAudioPlayer.WriteAudio(packet.Data, packet.SampleCount);
            }
        }

        private void DisplayActiveDeckLinkFrame()
        {
            if (!_isPlaying || _deckLinkOutput == null) return;
            lock (_fillKeyLock)
            {
                if (_fillKeyMode && _fillKeyHwActive && _reusableFillKeyFrame != null)
                {
                    try
                    {
                        DeckLinkFrameCompat.StartAccess(_reusableFillKeyFrame, _BMDBufferAccessFlags.bmdBufferAccessWrite);
                        try
                        {
                            DeckLinkFrameCompat.GetBytes(_reusableFillKeyFrame, out IntPtr bgraPtr);
                            MainWindow.RenderOverlaysBgra1080(bgraPtr);
                        }
                        finally
                        {
                            DeckLinkFrameCompat.EndAccess(_reusableFillKeyFrame, _BMDBufferAccessFlags.bmdBufferAccessWrite);
                        }
                        _deckLinkOutput.DisplayVideoFrameSync(_reusableFillKeyFrame);
                        return;
                    }
                    catch { }
                }
            }
            if (_reusableOutputFrame != null)
            {
                if (_outWidth == 1920 && _outHeight == 1080)
                {
                    try { _deckLinkOutput.DisplayVideoFrameSync(_reusableOutputFrame); } catch { }
                }
                else
                {
                    try
                    {
                        if (_reusableScaledOutputFrame == null)
                        {
                            _deckLinkOutput.CreateVideoFrame(_outWidth, _outHeight, _outWidth * 2, _BMDPixelFormat.bmdFormat8BitYUV, _BMDFrameFlags.bmdFrameFlagDefault, out _reusableScaledOutputFrame);
                        }
                        if (_reusableScaledOutputFrame != null)
                        {
                            DeckLinkFrameCompat.StartAccess(_reusableOutputFrame, _BMDBufferAccessFlags.bmdBufferAccessRead);
                            DeckLinkFrameCompat.StartAccess(_reusableScaledOutputFrame, _BMDBufferAccessFlags.bmdBufferAccessWrite);
                            try
                            {
                                DeckLinkFrameCompat.GetBytes(_reusableOutputFrame, out IntPtr srcPtr);
                                DeckLinkFrameCompat.GetBytes(_reusableScaledOutputFrame, out IntPtr dstPtr);
                                unsafe
                                {
                                    ScaleUyvy((byte*)srcPtr, 1920, 1080, 1920 * 2, (byte*)dstPtr, _outWidth, _outHeight, _outWidth * 2);
                                }
                            }
                            finally
                            {
                                DeckLinkFrameCompat.EndAccess(_reusableScaledOutputFrame, _BMDBufferAccessFlags.bmdBufferAccessWrite);
                                DeckLinkFrameCompat.EndAccess(_reusableOutputFrame, _BMDBufferAccessFlags.bmdBufferAccessRead);
                            }
                            _deckLinkOutput.DisplayVideoFrameSync(_reusableScaledOutputFrame);
                        }
                    }
                    catch { }
                }
            }
        }

        private static unsafe void ScaleUyvy(byte* src, int srcW, int srcH, int srcRowBytes, byte* dst, int dstW, int dstH, int dstRowBytes)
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

        private object? _reusableOutputFrame;
        private sealed class PendingAudioPacket
        {
            public byte[] Data { get; init; }
            public uint SampleCount { get; init; }
        }

        private readonly System.Collections.Concurrent.BlockingCollection<PendingAudioPacket> _audioOutputQueue = new(4);
        private readonly System.Collections.Concurrent.BlockingCollection<PendingAudioPacket> _systemAudioQueue = new(4);
        private static long _nextOutputDiagnosticsTick;
        private long _deckLinkAudioDrops;
        private long _systemAudioDrops;
        private Task _deckLinkAudioTask;
        private Task _systemAudioTask;

        [DllImport("msvcrt.dll", EntryPoint = "memcpy", CallingConvention = CallingConvention.Cdecl, SetLastError = false)]
        public static extern IntPtr memcpy(IntPtr dest, IntPtr src, UIntPtr count);

        private int _isDisplaying = 0;
        private readonly ManualResetEventSlim _displayIdleEvent = new(true);
        private long _droppedOutputFrames = 0;
        public long DroppedOutputFrames => Interlocked.Read(ref _droppedOutputFrames);

        private readonly AutoResetEvent _displaySignal = new(false);
        private CancellationTokenSource? _displayWorkerCts;
        private Task? _displayWorkerTask;
        private IntPtr _pendingDisplayAudioPtr;
        private uint _pendingDisplayAudioSamples;

        private void EnsureDisplayWorker()
        {
            if (_displayWorkerTask != null && !_displayWorkerTask.IsCompleted) return;
            _displayWorkerCts = new CancellationTokenSource();
            var ct = _displayWorkerCts.Token;
            _displaySignal.Reset();
            _displayWorkerTask = Task.Run(() => DisplayWorkerLoop(ct), ct);
        }

        private void StopDisplayWorker()
        {
            try { _displayWorkerCts?.Cancel(); } catch { }
            try { _displaySignal.Set(); } catch { }
            try { _displayWorkerTask?.Wait(300); } catch { }
            try { _displayWorkerCts?.Dispose(); } catch { }
            _displayWorkerCts = null;
            _displayWorkerTask = null;
        }

        private void DispatchDisplayAndOutputs(IntPtr modifiedAudioBuffer, uint audioSampleCount)
        {
            EnsureDisplayWorker();
            _pendingDisplayAudioPtr = modifiedAudioBuffer;
            _pendingDisplayAudioSamples = audioSampleCount;
            _displaySignal.Set();
        }

        private void DisplayWorkerLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                if (!_displaySignal.WaitOne(100)) continue;
                if (ct.IsCancellationRequested)
                {
                    IntPtr leftover = Interlocked.Exchange(ref _pendingDisplayAudioPtr, IntPtr.Zero);
                    if (leftover != IntPtr.Zero) System.Runtime.InteropServices.Marshal.FreeCoTaskMem(leftover);
                    break;
                }

                IntPtr audioPtr = Interlocked.Exchange(ref _pendingDisplayAudioPtr, IntPtr.Zero);
                uint sampleCount = _pendingDisplayAudioSamples;
                _pendingDisplayAudioSamples = 0;

                try
                {
                    byte[]? uyvyBytes = null;
                    if (_reusableOutputFrame != null && OutputManager.HasAnyActiveVideoOutput())
                    {
                        int h = DeckLinkFrameCompat.GetHeight(_reusableOutputFrame);
                        int outRowBytes = DeckLinkFrameCompat.GetRowBytes(_reusableOutputFrame);
                        int outLen = outRowBytes * h;
                        if (_scheduleUyvyBuf == null || _scheduleUyvyBuf.Length != outLen)
                            _scheduleUyvyBuf = new byte[outLen];
                        uyvyBytes = _scheduleUyvyBuf;
                        DeckLinkFrameCompat.StartAccess(_reusableOutputFrame, _BMDBufferAccessFlags.bmdBufferAccessRead);
                        try
                        {
                            DeckLinkFrameCompat.GetBytes(_reusableOutputFrame, out IntPtr uyvyPtr);
                            System.Runtime.InteropServices.Marshal.Copy(uyvyPtr, uyvyBytes, 0, uyvyBytes.Length);
                        }
                        finally
                        {
                            DeckLinkFrameCompat.EndAccess(_reusableOutputFrame, _BMDBufferAccessFlags.bmdBufferAccessRead);
                        }
                    }

                    DisplayActiveDeckLinkFrame();
                    // Release _reusableOutputFrame immediately after DisplayVideoFrameSync finishes so the next frame
                    // can begin composing while NDI/OMT/RTMP/Recording dispatch runs (uyvyBytes was already copied).
                    Interlocked.Exchange(ref _isDisplaying, 0);
                    _displayIdleEvent.Set();

                    if (audioPtr != IntPtr.Zero && sampleCount > 0)
                    {
                        MainWindow.OutputProgramAudioAndVideo(audioPtr, sampleCount, uyvyBytes, false);
                    }
                }
                catch (Exception ex)
                {
                    MainWindow.Log($"[{_roleName}] DisplayWorker error: {ex.Message}");
                }
                finally
                {
                    if (audioPtr != IntPtr.Zero)
                    {
                        System.Runtime.InteropServices.Marshal.FreeCoTaskMem(audioPtr);
                    }
                    Interlocked.Exchange(ref _isDisplaying, 0);
                    _displayIdleEvent.Set();
                }
            }
        }

        public void ScheduleFrame(object inputFrame, IDeckLinkAudioInputPacket audioPacket, float inputVolume = 1.0f)
        {
            if (!_isPlaying || _deckLinkOutput == null) return;
            // Acquire processing slot BEFORE mixing or queuing audio so video + audio stay 1:1 atomic
            if (Interlocked.CompareExchange(ref _isDisplaying, 1, 0) == 1)
            {
                Interlocked.Increment(ref _droppedOutputFrames);
                return;
            }
            _displayIdleEvent.Reset();

            IntPtr modifiedAudioBuffer = IntPtr.Zero;
            try
            {
                int width = DeckLinkFrameCompat.GetWidth(inputFrame);
                int height = DeckLinkFrameCompat.GetHeight(inputFrame);
                int rowBytes = DeckLinkFrameCompat.GetRowBytes(inputFrame);

                if (_reusableOutputFrame == null)
                {
                    _deckLinkOutput.CreateVideoFrame(1920, 1080, 1920 * 2, _BMDPixelFormat.bmdFormat8BitYUV, _BMDFrameFlags.bmdFrameFlagDefault, out _reusableOutputFrame);
                }

                uint audioSampleCount = audioPacket != null ? (uint)audioPacket.GetSampleFrameCount() : OutputVideoTiming.Current.GetAudioSamplesForFrame(_syntheticAudioFrameIdx++);
                modifiedAudioBuffer = MainWindow.MixAudio(audioSampleCount, MainWindow.ActiveSourceType, MainWindow.ActiveInputName, "decklink-input-output");
                QueueAudioOutput(modifiedAudioBuffer, audioSampleCount);

                DeckLinkFrameCompat.StartAccess(inputFrame, _BMDBufferAccessFlags.bmdBufferAccessRead);
                try
                {
                    DeckLinkFrameCompat.StartAccess(_reusableOutputFrame!, _BMDBufferAccessFlags.bmdBufferAccessWrite);
                    try
                    {
                        DeckLinkFrameCompat.GetBytes(inputFrame, out IntPtr inputBuffer);
                        DeckLinkFrameCompat.GetBytes(_reusableOutputFrame!, out IntPtr outputBuffer);

                        if (width == 1920 && height == 1080)
                        {
                            UIntPtr size = new UIntPtr(1920 * 1080 * 2);
                            memcpy(outputBuffer, inputBuffer, size);
                        }
                        else
                        {
                            unsafe
                            {
                                ScaleUyvyTo1080Uyvy((byte*)inputBuffer, width, height, rowBytes, (byte*)outputBuffer, 1920 * 2);
                            }
                        }
                        unsafe
                        {
                            MainWindow.ApplyLogoOverlayUyvy((byte*)outputBuffer);
                        }
                    }
                    finally
                    {
                        DeckLinkFrameCompat.EndAccess(_reusableOutputFrame!, _BMDBufferAccessFlags.bmdBufferAccessWrite);
                    }
                }
                finally
                {
                    DeckLinkFrameCompat.EndAccess(inputFrame, _BMDBufferAccessFlags.bmdBufferAccessRead);
                }

                DispatchDisplayAndOutputs(modifiedAudioBuffer, audioSampleCount);
            }
            catch (Exception ex)
            {
                if (modifiedAudioBuffer != IntPtr.Zero) System.Runtime.InteropServices.Marshal.FreeCoTaskMem(modifiedAudioBuffer);
                Interlocked.Exchange(ref _isDisplaying, 0);
                _displayIdleEvent.Set();
                MainWindow.Log($"[{_roleName}] ScheduleFrame error: {ex.Message}");
            }
        }
        
        public void ScheduleCustomFrame(IntPtr inputBuffer, int width, int height, int rowBytes, IntPtr audioBuffer, uint audioSampleCount, float inputVolume = 1.0f)
        {
            if (!_isPlaying || _deckLinkOutput == null) return;
            if (Interlocked.CompareExchange(ref _isDisplaying, 1, 0) == 1)
            {
                Interlocked.Increment(ref _droppedOutputFrames);
                return;
            }
            _displayIdleEvent.Reset();

            IntPtr modifiedAudioBuffer = IntPtr.Zero;
            try
            {
                if (_reusableOutputFrame == null)
                {
                    _deckLinkOutput.CreateVideoFrame(1920, 1080, 1920 * 2, _BMDPixelFormat.bmdFormat8BitYUV, _BMDFrameFlags.bmdFrameFlagDefault, out _reusableOutputFrame);
                }

                uint mixedSampleCount = audioSampleCount > 0 ? audioSampleCount : OutputVideoTiming.Current.GetAudioSamplesForFrame(_syntheticAudioFrameIdx++);
                modifiedAudioBuffer = MainWindow.MixAudio(mixedSampleCount, MainWindow.ActiveSourceType, MainWindow.ActiveInputName, "media-frame-output");
                QueueAudioOutput(modifiedAudioBuffer, mixedSampleCount);

                DeckLinkFrameCompat.StartAccess(_reusableOutputFrame!, _BMDBufferAccessFlags.bmdBufferAccessWrite);
                try
                {
                    DeckLinkFrameCompat.GetBytes(_reusableOutputFrame!, out IntPtr outputBuffer);
                    if (width == 1920 && height == 1080)
                    {
                        UIntPtr size = new UIntPtr(1920 * 1080 * 2);
                        memcpy(outputBuffer, inputBuffer, size);
                    }
                    else
                    {
                        unsafe
                        {
                            ScaleUyvyTo1080Uyvy((byte*)inputBuffer, width, height, rowBytes, (byte*)outputBuffer, 1920 * 2);
                        }
                    }
                    unsafe
                    {
                        MainWindow.ApplyLogoOverlayUyvy((byte*)outputBuffer);
                    }
                }
                finally
                {
                    DeckLinkFrameCompat.EndAccess(_reusableOutputFrame!, _BMDBufferAccessFlags.bmdBufferAccessWrite);
                }

                DispatchDisplayAndOutputs(modifiedAudioBuffer, mixedSampleCount);
            }
            catch (Exception ex)
            {
                if (modifiedAudioBuffer != IntPtr.Zero) System.Runtime.InteropServices.Marshal.FreeCoTaskMem(modifiedAudioBuffer);
                Interlocked.Exchange(ref _isDisplaying, 0);
                _displayIdleEvent.Set();
                MainWindow.Log($"[{_roleName}] ScheduleCustomFrame error: {ex.Message}");
            }
        }

        private double _audioPhase = 0;
        public volatile bool IsCompositeInput = false;
        private byte[]? _latestCompositeUyvy1080;
        private byte[]? _scheduleUyvyBuf;
        private long _syntheticAudioFrameIdx = 0;

        public byte[]? GetLatestCompositeUyvy1080() =>
            System.Threading.Interlocked.Read(ref _lastValidFrameTick) == 0 ? null : _latestCompositeUyvy1080;

        public void ScheduleSyntheticFrame(int sourceType)
        {
            if (!_isPlaying || _deckLinkOutput == null) return;
            // Phase-lock synthetic loop to DeckLink hardware VSync instead of dropping 40ms audio+video chunks
            // when the PC timer fires a few milliseconds before DisplayVideoFrameSync finishes.
            if (Interlocked.CompareExchange(ref _isDisplaying, 1, 0) == 1)
            {
                _displayIdleEvent.Wait(35);
                if (Interlocked.CompareExchange(ref _isDisplaying, 1, 0) == 1)
                {
                    Interlocked.Increment(ref _droppedOutputFrames);
                    return;
                }
            }
            _displayIdleEvent.Reset();

            IntPtr modifiedAudioBuffer = IntPtr.Zero;
            try
            {
                if (_reusableOutputFrame == null)
                {
                    _deckLinkOutput.CreateVideoFrame(1920, 1080, 1920 * 2, _BMDPixelFormat.bmdFormat8BitYUV, _BMDFrameFlags.bmdFrameFlagDefault, out _reusableOutputFrame);
                }

                uint audioSampleCount = OutputVideoTiming.Current.GetAudioSamplesForFrame(_syntheticAudioFrameIdx++);
                modifiedAudioBuffer = MainWindow.MixAudio(audioSampleCount, MainWindow.ActiveSourceType, MainWindow.ActiveInputName, "synthetic-frame-output");
                QueueAudioOutput(modifiedAudioBuffer, audioSampleCount);

                DeckLinkFrameCompat.StartAccess(_reusableOutputFrame!, _BMDBufferAccessFlags.bmdBufferAccessWrite);
            try
            {
                DeckLinkFrameCompat.GetBytes(_reusableOutputFrame!, out IntPtr outputBuffer);
                int width = 1920;
                int height = 1080;
                int rowBytes = 1920 * 2;

                unsafe
                {
                    byte* ptr = (byte*)outputBuffer.ToPointer();
                    bool frameWritten = false;
                    if (sourceType == 2) // Matte
                    {
                        // Matte Color (UYVY)
                        for (int i = 0; i < height * rowBytes; i += 4)
                        {
                            ptr[i] = MainWindow.MatteU; // U
                            ptr[i + 1] = MainWindow.MatteY; // Y
                            ptr[i + 2] = MainWindow.MatteV; // V
                            ptr[i + 3] = MainWindow.MatteY; // Y
                        }
                        frameWritten = true;
                    }
                    else if (sourceType == 1) // Color Bars
                    {
                        // 8 color bars
                        byte[,] colors = new byte[8, 4] {
                            { 128, 235, 128, 235 }, // White
                            { 44, 210, 171, 210 }, // Yellow
                            { 156, 170, 44, 170 }, // Cyan
                            { 74, 145, 84, 145 }, // Green
                            { 182, 106, 172, 106 }, // Magenta
                            { 98, 81, 212, 81 }, // Red
                            { 212, 41, 114, 41 }, // Blue
                            { 128, 16, 128, 16 }  // Black
                        };

                        for (int y = 0; y < height; y++)
                        {
                            byte* rowPtr = ptr + y * rowBytes;
                            for (int x = 0; x < width; x += 2)
                            {
                                int barIndex = (x * 8) / width;
                                int offset = x * 2;
                                rowPtr[offset] = colors[barIndex, 0];
                                rowPtr[offset + 1] = colors[barIndex, 1];
                                rowPtr[offset + 2] = colors[barIndex, 2];
                                rowPtr[offset + 3] = colors[barIndex, 3];
                            }
                        }
                        frameWritten = true;
                    }
                    else if (sourceType == 6) // YouTube direct 1080p UYVY
                    {
                        lock (MainWindow._pgmLock)
                        {
                            if (MainWindow.LatestYouTubeUyvy != null)
                            {
                                System.Runtime.InteropServices.Marshal.Copy(MainWindow.LatestYouTubeUyvy, 0, outputBuffer, MainWindow.LatestYouTubeUyvy.Length);
                                frameWritten = true;
                            }
                        }
                    }
                    else if (sourceType == 11) // SRT direct 1080p UYVY
                    {
                        lock (MainWindow._pgmLock)
                        {
                            if (MainWindow.LatestSrtUyvy != null)
                            {
                                System.Runtime.InteropServices.Marshal.Copy(MainWindow.LatestSrtUyvy, 0, outputBuffer, MainWindow.LatestSrtUyvy.Length);
                                frameWritten = true;
                            }
                        }
                    }
                    else if (sourceType == 12) // Instant Replay direct 1080p UYVY
                    {
                        lock (MainWindow._pgmLock)
                        {
                            if (MainWindow.LatestReplayUyvy != null)
                            {
                                System.Runtime.InteropServices.Marshal.Copy(MainWindow.LatestReplayUyvy, 0, outputBuffer, MainWindow.LatestReplayUyvy.Length);
                                frameWritten = true;
                            }
                        }
                    }
                    else if (sourceType == 13) // Spout2 Input direct 1080p UYVY
                    {
                        lock (MainWindow._pgmLock)
                        {
                            if (MainWindow.LatestSpout2Uyvy != null)
                            {
                                System.Runtime.InteropServices.Marshal.Copy(MainWindow.LatestSpout2Uyvy, 0, outputBuffer, MainWindow.LatestSpout2Uyvy.Length);
                                frameWritten = true;
                            }
                        }
                    }
                    else if (sourceType == 14) // OMT Input direct 1080p UYVY
                    {
                        lock (MainWindow._pgmLock)
                        {
                            if (MainWindow.LatestOmtUyvy != null)
                            {
                                System.Runtime.InteropServices.Marshal.Copy(MainWindow.LatestOmtUyvy, 0, outputBuffer, MainWindow.LatestOmtUyvy.Length);
                                frameWritten = true;
                            }
                        }
                    }
                    else if (sourceType == 8) // NDI source direct 1080p UYVY
                    {
                        lock (MainWindow._pgmLock)
                        {
                            if (MainWindow.LatestNdiUyvy != null)
                            {
                                System.Runtime.InteropServices.Marshal.Copy(MainWindow.LatestNdiUyvy, 0, outputBuffer, MainWindow.LatestNdiUyvy.Length);
                                frameWritten = true;
                            }
                        }
                    }
                    else if (sourceType == 7) // HTML / Web direct 1080p UYVY
                    {
                        lock (MainWindow._pgmLock)
                        {
                            if (MainWindow.LatestHtmlSourceUyvy != null)
                            {
                                System.Runtime.InteropServices.Marshal.Copy(MainWindow.LatestHtmlSourceUyvy, 0, outputBuffer, MainWindow.LatestHtmlSourceUyvy.Length);
                                frameWritten = true;
                            }
                        }
                    }
                    else if (sourceType == 9) // Multi-Box / Composite 1080p UYVY
                    {
                        lock (MainWindow._pgmLock)
                        {
                            if (MainWindow.LatestCompositeUyvy != null)
                            {
                                System.Runtime.InteropServices.Marshal.Copy(MainWindow.LatestCompositeUyvy, 0, outputBuffer, MainWindow.LatestCompositeUyvy.Length);
                                frameWritten = true;
                            }
                        }
                    }
                    else if (sourceType == 10) // Dynamic Extra Source 1080p UYVY
                    {
                        lock (MainWindow._pgmLock)
                        {
                            if (MainWindow.LatestExtraSourceUyvy != null)
                            {
                                System.Runtime.InteropServices.Marshal.Copy(MainWindow.LatestExtraSourceUyvy, 0, outputBuffer, MainWindow.LatestExtraSourceUyvy.Length);
                                frameWritten = true;
                            }
                        }
                    }
                    else if (sourceType == 3) // Paused/Stopped Local Media 1080p UYVY
                    {
                        lock (MainWindow._pgmLock)
                        {
                            if (MainWindow.LatestMediaCompositeUyvy != null)
                            {
                                System.Runtime.InteropServices.Marshal.Copy(MainWindow.LatestMediaCompositeUyvy, 0, outputBuffer, MainWindow.LatestMediaCompositeUyvy.Length);
                                frameWritten = true;
                            }
                        }
                    }
                    else if (sourceType == 4 || sourceType == 5) // Desktop Capture or Webcam
                    {
                        byte[] deskUyvy = null;
                        lock (MainWindow._pgmLock)
                        {
                            if (MainWindow._latestPgmFrame != null)
                            {
                                if (MainWindow._latestPgmFrame.Length == 1920 * 1080 * 4)
                                    deskUyvy = MainWindow.ConvertBgra1080ToUyvy1080(MainWindow._latestPgmFrame);
                                else
                                    deskUyvy = MainWindow.ConvertBgraToUyvy1080(MainWindow._latestPgmFrame);
                            }
                        }
                        if (deskUyvy != null)
                        {
                            System.Runtime.InteropServices.Marshal.Copy(deskUyvy, 0, outputBuffer, deskUyvy.Length);
                            frameWritten = true;
                        }
                    }

                    if (!frameWritten)
                    {
                        ProgramCompositor.FillUyvySpan(ptr, width * height, 0x10801080u);
                    }

                    MainWindow.ApplyLogoOverlayUyvy(ptr);
                }
            }
            finally
            {
                DeckLinkFrameCompat.EndAccess(_reusableOutputFrame!, _BMDBufferAccessFlags.bmdBufferAccessWrite);
            }

                DispatchDisplayAndOutputs(modifiedAudioBuffer, audioSampleCount);
            }
            catch (Exception ex)
            {
                if (modifiedAudioBuffer != IntPtr.Zero) System.Runtime.InteropServices.Marshal.FreeCoTaskMem(modifiedAudioBuffer);
                Interlocked.Exchange(ref _isDisplaying, 0);
                _displayIdleEvent.Set();
                MainWindow.Log($"[{_roleName}] ScheduleSyntheticFrame error: {ex.Message}");
            }
        }

        void IDeckLinkInputCallback.VideoInputFormatChanged(_BMDVideoInputFormatChangedEvents notificationEvents, IDeckLinkDisplayMode newDisplayMode, _BMDDetectedVideoInputFormatFlags detectedSignalFlags) =>
            HandleFormatChanged(notificationEvents, newDisplayMode, detectedSignalFlags);

        void IDeckLinkInputCallback_v14_2_1.VideoInputFormatChanged(_BMDVideoInputFormatChangedEvents notificationEvents, IDeckLinkDisplayMode newDisplayMode, _BMDDetectedVideoInputFormatFlags detectedSignalFlags) =>
            HandleFormatChanged(notificationEvents, newDisplayMode, detectedSignalFlags);

        private void HandleFormatChanged(_BMDVideoInputFormatChangedEvents notificationEvents, IDeckLinkDisplayMode newDisplayMode, _BMDDetectedVideoInputFormatFlags detectedSignalFlags)
        {
            try
            {
                if (newDisplayMode == null) return;

                _BMDDisplayMode mode = newDisplayMode.GetDisplayMode();
                newDisplayMode.GetName(out string modeName);
                MainWindow.Log($"[{_roleName}] Video input format change detected: {modeName} ({mode})");

                if ((notificationEvents & _BMDVideoInputFormatChangedEvents.bmdVideoInputDisplayModeChanged) != 0 && mode != _currentDisplayMode)
                {
                    MainWindow.Log($"[{_roleName}] Renegotiating input stream to {modeName}...");
                    _deckLinkInput.PauseStreams();
                    _deckLinkInput.EnableVideoInput(mode, _BMDPixelFormat.bmdFormat8BitYUV, _BMDVideoInputFlags.bmdVideoInputEnableFormatDetection);
                    _deckLinkInput.FlushStreams();
                    _deckLinkInput.StartStreams();
                    _currentDisplayMode = mode;
                    MainWindow.Log($"[{_roleName}] Successfully updated stream format to {modeName}");
                }
            }
            catch (Exception ex)
            {
                MainWindow.Log($"[{_roleName}] VideoInputFormatChanged error: {ex.Message}");
            }
        }

        void IDeckLinkInputCallback.VideoInputFrameArrived(IDeckLinkVideoInputFrame videoFrame, IDeckLinkAudioInputPacket audioPacket) =>
            HandleFrameArrived(videoFrame, audioPacket);

        void IDeckLinkInputCallback_v14_2_1.VideoInputFrameArrived(IDeckLinkVideoInputFrame_v14_2_1 videoFrame, IDeckLinkAudioInputPacket audioPacket) =>
            HandleFrameArrived(videoFrame, audioPacket);

        private void HandleFrameArrived(object? videoFrame, IDeckLinkAudioInputPacket audioPacket)
        {
            if (videoFrame != null)
            {
                if ((DeckLinkFrameCompat.GetFlags(videoFrame) & _BMDFrameFlags.bmdFrameHasNoInputSource) == _BMDFrameFlags.bmdFrameHasNoInputSource)
                {
                    System.Threading.Interlocked.Exchange(ref _lastValidFrameTick, 0);
                    return; // No signal
                }

                System.Threading.Interlocked.Exchange(ref _lastValidFrameTick, Environment.TickCount64);

                _frameCount++;
                if (_frameCount % 60 == 0)
                {
                    MainWindow.Log($"[{_roleName}] Receiving valid video frames (Count: {_frameCount})...");
                }

                try 
                {
                    bool shouldUpdatePreview = false;
                    bool captureForComposite = IsCompositeInput || MainWindow.ReplayEngine.IsBuffering;
                    if (IsProgramSource || captureForComposite) shouldUpdatePreview = true;
                    else if (PreviewBitmap != null && Environment.TickCount64 - _lastPreviewTicks > 200) shouldUpdatePreview = true;

                    if (shouldUpdatePreview)
                    {
                        _lastPreviewTicks = Environment.TickCount64;
                        
                        int width = DeckLinkFrameCompat.GetWidth(videoFrame);
                        int height = DeckLinkFrameCompat.GetHeight(videoFrame);
                        int srcRowBytes = DeckLinkFrameCompat.GetRowBytes(videoFrame);
                        
                        DeckLinkFrameCompat.StartAccess(videoFrame, _BMDBufferAccessFlags.bmdBufferAccessRead);
                        try
                        {
                            DeckLinkFrameCompat.GetBytes(videoFrame, out IntPtr inputBuffer);

                            if (captureForComposite)
                            {
                                _latestCompositeUyvy1080 ??= new byte[1920 * 1080 * 2];
                                unsafe
                                {
                                    fixed (byte* compPtr = _latestCompositeUyvy1080)
                                    {
                                        if (width == 1920 && height == 1080 && srcRowBytes == 1920 * 2)
                                        {
                                            Buffer.MemoryCopy((void*)inputBuffer, compPtr, 1920 * 1080 * 2, 1920 * 1080 * 2);
                                        }
                                        else
                                        {
                                            ScaleUyvyTo1080Uyvy((byte*)inputBuffer, width, height, srcRowBytes, compPtr, 1920 * 2);
                                        }
                                    }
                                }
                            }
                            
                            if (PreviewBitmap != null || OnPreviewBufferUpdated != null)
                            {
                                byte[] activePrevBuf = _useAltPreviewBuffer ? _previewBufferAlt : _previewBuffer;
                                _useAltPreviewBuffer = !_useAltPreviewBuffer;
                                unsafe
                                {
                                    fixed (byte* dest = activePrevBuf)
                                    {
                                        ConvertUYVYToBGRA_Downsampled(inputBuffer, width, height, srcRowBytes, (IntPtr)dest, 480, 270, 480 * 4);
                                    }
                                }

                                Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                                {
                                    PreviewBitmap?.WritePixels(new Int32Rect(0, 0, 480, 270), ColorGradeEngine.ApplyToBgra480OrOriginal(_roleName, activePrevBuf), 480 * 4, 0);
                                    OnPreviewBufferUpdated?.Invoke(activePrevBuf);
                                }));
                            }
                        }
                        finally
                        {
                            DeckLinkFrameCompat.EndAccess(videoFrame, _BMDBufferAccessFlags.bmdBufferAccessRead);
                        }
                    }

                    if (audioPacket != null)
                    {
                        audioPacket.GetBytes(out IntPtr audioPtr);
                        int sampleCount = (int)audioPacket.GetSampleFrameCount();
                        
                        short[] arr = new short[sampleCount * 2];
                        System.Runtime.InteropServices.Marshal.Copy(audioPtr, arr, 0, sampleCount * 2);
                        if (MainWindow.InvertDeckLinkRight)
                        {
                            for (int i = 1; i < arr.Length; i += 2)
                                arr[i] = arr[i] == short.MinValue ? short.MaxValue : (short)(-arr[i]);
                        }
                        MainWindow.PushAudioPacket(_roleName, arr);

                        int nowAudioTicks = Environment.TickCount;
                        if (OnAudioLevelArrived != null && unchecked(nowAudioTicks - _lastAudioMeterTicks) >= 80) 
                        {
                            _lastAudioMeterTicks = nowAudioTicks;
                            unsafe 
                            {
                                short* samples = (short*)audioPtr.ToPointer();
                                int maxL = 0;
                                int maxR = 0;
                                for (int i = 0; i < sampleCount * 2; i += 2) // 2 channels
                                {
                                    int valL = Math.Abs((int)samples[i]);
                                    int valR = Math.Abs((int)samples[i+1]);
                                    if (valL > maxL) maxL = valL;
                                    if (valR > maxR) maxR = valR;
                                }
                                
                                int volL = (maxL * 100) / 32768;
                                int volR = (maxR * 100) / 32768;
                                OnAudioLevelArrived(volL, volR);
                            }
                        }
                    }

                    OnVideoAndAudioArrived?.Invoke(videoFrame, audioPacket);
                }  
                catch (Exception ex) 
                {
                    MainWindow.Log($"[{_roleName}] Error displaying frame: {ex.Message}\n{ex.StackTrace}");
                }
            }
        }

        public static unsafe void ConvertUYVYToBGRA_Downsampled(IntPtr uyvyBuffer, int width, int height, int srcRowBytes, IntPtr bgraBuffer, int destWidth, int destHeight, int destRowBytes)
        {
            byte* src = (byte*)uyvyBuffer;
            byte* dest = (byte*)bgraBuffer;
            
            float scaleX = (float)width / destWidth;
            float scaleY = (float)height / destHeight;

            for (int y = 0; y < destHeight; y++)
            {
                int srcY = (int)(y * scaleY);
                byte* srcRow = src + srcY * srcRowBytes;
                byte* destRow = dest + y * destRowBytes;
                
                for (int x = 0; x < destWidth; x++)
                {
                    int srcX = (int)(x * scaleX);
                    int macroPixelOffset = (srcX / 2) * 4;
                    
                    byte u = srcRow[macroPixelOffset + 0];
                    byte y_val = srcRow[macroPixelOffset + (srcX % 2 == 0 ? 1 : 3)];
                    byte v = srcRow[macroPixelOffset + 2];
                    
                    int c = y_val - 16;
                    int d = u - 128;
                    int e = v - 128;

                    int r = (298 * c + 409 * e + 128) >> 8;
                    int g = (298 * c - 100 * d - 208 * e + 128) >> 8;
                    int b = (298 * c + 516 * d + 128) >> 8;

                    r = r < 0 ? 0 : (r > 255 ? 255 : r);
                    g = g < 0 ? 0 : (g > 255 ? 255 : g);
                    b = b < 0 ? 0 : (b > 255 ? 255 : b);

                    int destOffset = x * 4;
                    destRow[destOffset + 0] = (byte)b;
                    destRow[destOffset + 1] = (byte)g;
                    destRow[destOffset + 2] = (byte)r;
                    destRow[destOffset + 3] = 255;
                }
            }
        }
    }
}
