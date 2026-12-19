using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using LibVLCSharp.Shared;

namespace DecklinkSwitcher
{
    public class VlcMediaSource : IDisposable
    {
        private LibVLC _libVlc;
        private MediaPlayer _mediaPlayer;
        private IntPtr _videoBuffer;
        private int _width = 1920;
        private int _height = 1080;
        
        private readonly ConcurrentQueue<(long Pts, short[] Samples)> _pacedAudioQueue = new();
        private CancellationTokenSource? _audioPacerCts;
        private Task? _audioPacerTask;

        [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
        private static extern long libvlc_clock();

        // Delegate matches ScheduleCustomFrame inside DeckLinkDevice
        public Action<IntPtr, int, int, int, IntPtr, uint> OnVideoAndAudioArrived;
        public Action<byte[]> OnPreviewBufferUpdated;
        public Action<double, double> OnAudioLevelArrived;
        public event Action? OnMediaEnded;
        
        public float AudioLevel { get; set; } = 1.0f;
        public string AudioChannelName { get; set; } = "Media";

        private IntPtr _previewBuffer;
        private IntPtr _audioFormatPtr;

        private LibVLCSharp.Shared.MediaPlayer.LibVLCVideoLockCb _lockVideoCb;
        private LibVLCSharp.Shared.MediaPlayer.LibVLCVideoUnlockCb _unlockVideoCb;
        private LibVLCSharp.Shared.MediaPlayer.LibVLCVideoDisplayCb _displayVideoCb;

        private LibVLCSharp.Shared.MediaPlayer.LibVLCAudioPlayCb _playAudioCb;
        private LibVLCSharp.Shared.MediaPlayer.LibVLCAudioPauseCb _pauseAudioCb;
        private LibVLCSharp.Shared.MediaPlayer.LibVLCAudioResumeCb _resumeAudioCb;
        private LibVLCSharp.Shared.MediaPlayer.LibVLCAudioFlushCb _flushAudioCb;
        private LibVLCSharp.Shared.MediaPlayer.LibVLCAudioDrainCb _drainAudioCb;

        public VlcMediaSource()
        {
            _videoBuffer = Marshal.AllocCoTaskMem(_width * _height * 2); // UYVY
            _previewBuffer = Marshal.AllocCoTaskMem(480 * 270 * 4); // BGRA

            Core.Initialize();
            _libVlc = new LibVLC("--avcodec-hw=none", "--avcodec-threads=2", "--avcodec-fast", "--swscale-mode=0", "--file-caching=1000");
            _mediaPlayer = new MediaPlayer(_libVlc);
            
            _audioFormatPtr = Marshal.AllocCoTaskMem(4);
            byte[] fmt = System.Text.Encoding.ASCII.GetBytes("S16N");
            Marshal.Copy(fmt, 0, _audioFormatPtr, 4);
            
            _mediaPlayer.SetVideoFormat("UYVY", (uint)_width, (uint)_height, (uint)(_width * 2));
            
            _lockVideoCb = new LibVLCSharp.Shared.MediaPlayer.LibVLCVideoLockCb(LockVideo);
            _unlockVideoCb = new LibVLCSharp.Shared.MediaPlayer.LibVLCVideoUnlockCb(UnlockVideo);
            _displayVideoCb = new LibVLCSharp.Shared.MediaPlayer.LibVLCVideoDisplayCb(DisplayVideo);
            _mediaPlayer.SetVideoCallbacks(_lockVideoCb, _unlockVideoCb, _displayVideoCb);
            
            _mediaPlayer.SetAudioFormat("S16N", 48000, 2);
            
            _playAudioCb = new LibVLCSharp.Shared.MediaPlayer.LibVLCAudioPlayCb(PlayAudio);
            _pauseAudioCb = new LibVLCSharp.Shared.MediaPlayer.LibVLCAudioPauseCb(PauseAudio);
            _resumeAudioCb = new LibVLCSharp.Shared.MediaPlayer.LibVLCAudioResumeCb(ResumeAudio);
            _flushAudioCb = new LibVLCSharp.Shared.MediaPlayer.LibVLCAudioFlushCb(FlushAudio);
            _drainAudioCb = new LibVLCSharp.Shared.MediaPlayer.LibVLCAudioDrainCb(DrainAudio);
            _mediaPlayer.SetAudioCallbacks(_playAudioCb, _pauseAudioCb, _resumeAudioCb, _flushAudioCb, _drainAudioCb);
            _mediaPlayer.EndReached += (_, __) => { IsPaused = true; ClearBufferedAudio(); OnMediaEnded?.Invoke(); };
            _mediaPlayer.Buffering += (_, e) => { if (e.Cache < 100f) MainWindow.Log($"[Media] Buffering: {e.Cache:F0}%"); };
            _mediaPlayer.EncounteredError += (_, __) => MainWindow.Log("[Media] LibVLC encountered playback error");
            StartAudioPacer();
        }

        private void StartAudioPacer()
        {
            _audioPacerCts?.Cancel();
            _audioPacerCts = new CancellationTokenSource();
            var ct = _audioPacerCts.Token;
            _audioPacerTask = Task.Run(() =>
            {
                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        bool pushedAny = false;
                        int sleepMs = 5;
                        while (_pacedAudioQueue.TryPeek(out var item))
                        {
                            if (DecklinkSwitcher.MainWindow.GetAudioFifoPendingMs(AudioChannelName) >= 80)
                            {
                                sleepMs = 10;
                                break;
                            }

                            long delayUs = item.Pts - libvlc_clock();
                            if (delayUs < -120_000)
                            {
                                // Drop stale audio buffered during startup/lag so A/V stays locked
                                _pacedAudioQueue.TryDequeue(out _);
                                continue;
                            }
                            if (delayUs > 80_000)
                            {
                                sleepMs = Math.Clamp((int)((delayUs - 60_000) / 1000), 2, 15);
                                break;
                            }

                            if (_pacedAudioQueue.TryDequeue(out var ready))
                            {
                                if (!IsPaused && !_pauseOnNextFrame)
                                {
                                    DecklinkSwitcher.MainWindow.PushAudioPacket(AudioChannelName, ready.Samples);
                                    int maxL = 0, maxR = 0;
                                    for (int i = 0; i < ready.Samples.Length; i += 2)
                                    {
                                        int l = Math.Abs((int)ready.Samples[i]);
                                        int r = Math.Abs((int)ready.Samples[i + 1]);
                                        if (l > maxL) maxL = l;
                                        if (r > maxR) maxR = r;
                                    }
                                    OnAudioLevelArrived?.Invoke((maxL / 32768.0) * 100.0, (maxR / 32768.0) * 100.0);
                                    pushedAny = true;
                                }
                            }
                        }

                        if (!pushedAny)
                            Thread.Sleep(sleepMs);
                    }
                    catch { Thread.Sleep(5); }
                }
            }, ct);
        }

        private bool _pauseOnNextFrame = false;
        private bool _resetPosOnCue = true;
        private long _pendingSeekMs = 0;
        public bool IsPaused { get; private set; } = true;
        public bool HasActiveMedia => _mediaPlayer != null &&
            (_mediaPlayer.State == VLCState.Playing ||
             _mediaPlayer.State == VLCState.Paused ||
             _mediaPlayer.State == VLCState.Opening ||
             _mediaPlayer.State == VLCState.Buffering);
        public string DebugState => _mediaPlayer?.State.ToString() ?? "null";

        private static bool IsImageFile(string filePath)
        {
            string ext = System.IO.Path.GetExtension(filePath).ToLowerInvariant();
            return ext == ".jpg" || ext == ".jpeg" || ext == ".png" || ext == ".bmp" ||
                   ext == ".webp" || ext == ".gif" || ext == ".tif" || ext == ".tiff";
        }

        public void Play(string filePath, bool loop, long startTimeMs = 0)
        {
            _pauseOnNextFrame = false;
            _resetPosOnCue = true;
            _pendingSeekMs = startTimeMs > 0 ? startTimeMs : 0;
            IsPaused = false;
            ClearBufferedAudio();
            using (var media = new Media(_libVlc, filePath, FromType.FromPath))
            {
                if (loop) media.AddOption(":input-repeat=65535"); // Loop indefinitely

                if (IsImageFile(filePath))
                {
                    _pendingSeekMs = 0;
                    media.AddOption(loop ? ":image-duration=-1" : ":image-duration=5");
                }
                
                _mediaPlayer.Play(media);
            }
        }

        public void Cue(string filePath, bool loop, long startTimeMs = 0)
        {
            _pauseOnNextFrame = true;
            _resetPosOnCue = startTimeMs <= 0;
            _pendingSeekMs = 0;
            IsPaused = true;
            ClearBufferedAudio();
            using (var media = new Media(_libVlc, filePath, FromType.FromPath))
            {
                if (loop) media.AddOption(":input-repeat=65535");
                if (startTimeMs > 0)
                {
                    string secStr = (startTimeMs / 1000.0).ToString("F3", System.Globalization.CultureInfo.InvariantCulture);
                    media.AddOption($":start-time={secStr}");
                }

                if (IsImageFile(filePath))
                {
                    media.AddOption(loop ? ":image-duration=-1" : ":image-duration=5");
                }
                
                _mediaPlayer.Play(media);
            }
        }
        
        public void Stop()
        {
            _pendingSeekMs = 0;
            IsPaused = true;
            _mediaPlayer.Stop();
            ClearBufferedAudio();
        }

        public void Pause()
        {
            IsPaused = true;
            _mediaPlayer.SetPause(true);
            ClearBufferedAudio();
        }

        public void Resume()
        {
            IsPaused = false;
            _mediaPlayer.SetPause(false);
        }

        private void ClearBufferedAudio()
        {
            while (_pacedAudioQueue.TryDequeue(out _)) { }
            OnAudioLevelArrived?.Invoke(0, 0);
            DecklinkSwitcher.MainWindow.ClearAudioFifo(AudioChannelName);
        }

        public float Position
        {
            get => _mediaPlayer.Position;
            set => _mediaPlayer.Position = value;
        }

        public long Time
        {
            get => _mediaPlayer.Time;
            set => _mediaPlayer.Time = value;
        }

        public long Length
        {
            get => _mediaPlayer.Length;
        }



        private IntPtr LockVideo(IntPtr opaque, IntPtr planes)
        {
            Marshal.WriteIntPtr(planes, _videoBuffer);
            return _videoBuffer;
        }

        private void UnlockVideo(IntPtr opaque, IntPtr picture, IntPtr planes)
        {
        }

        private int _lastPreviewTicks = 0;

        private void DisplayVideo(IntPtr opaque, IntPtr picture)
        {
            long seekTarget = Interlocked.Exchange(ref _pendingSeekMs, 0);
            if (seekTarget > 0)
            {
                ClearBufferedAudio();
                System.Threading.Tasks.Task.Run(() =>
                {
                    try { _mediaPlayer.Time = seekTarget; } catch { }
                });
            }

            if (_pauseOnNextFrame)
            {
                _pauseOnNextFrame = false;
                bool resetPos = _resetPosOnCue;
                _resetPosOnCue = true;
                IsPaused = true;
                ClearBufferedAudio();
                System.Threading.Tasks.Task.Run(() => {
                    _mediaPlayer.SetPause(true);
                    if (resetPos) _mediaPlayer.Position = 0;
                });
            }

            try
            {
                OnVideoAndAudioArrived?.Invoke(_videoBuffer, _width, _height, _width * 2, IntPtr.Zero, 0);
            }
            catch { }

            if (Environment.TickCount - _lastPreviewTicks > 200)
            {
                _lastPreviewTicks = Environment.TickCount;
                unsafe 
                {
                    DeckLinkDevice.ConvertUYVYToBGRA_Downsampled(_videoBuffer, _width, _height, _width * 2, _previewBuffer, 480, 270, 480 * 4);
                }
                byte[] bufferCopy = new byte[480 * 270 * 4];
                Marshal.Copy(_previewBuffer, bufferCopy, 0, bufferCopy.Length);
                OnPreviewBufferUpdated?.Invoke(bufferCopy);
            }
        }



        private void PlayAudio(IntPtr data, IntPtr samples, uint count, long pts)
        {
            if (samples == IntPtr.Zero || count == 0 || IsPaused || _pauseOnNextFrame) return;

            int totalSamples = (int)count * 2;
            short[] arr = new short[totalSamples];
            Marshal.Copy(samples, arr, 0, totalSamples);

            const int chunkSamples = 3840; // 40ms stereo @ 48kHz
            if (totalSamples <= chunkSamples)
            {
                _pacedAudioQueue.Enqueue((pts, arr));
            }
            else
            {
                for (int offset = 0; offset < totalSamples; offset += chunkSamples)
                {
                    int len = Math.Min(chunkSamples, totalSamples - offset);
                    short[] slice = new short[len];
                    Array.Copy(arr, offset, slice, 0, len);
                    long slicePts = pts + (long)((offset / 2.0) * 1_000_000.0 / 48000.0);
                    _pacedAudioQueue.Enqueue((slicePts, slice));
                }
            }
        }

        private void PauseAudio(IntPtr data, long pts) => ClearBufferedAudio();
        private void ResumeAudio(IntPtr data, long pts) {}
        private void FlushAudio(IntPtr data, long pts) => ClearBufferedAudio();
        private void DrainAudio(IntPtr data) {}

        public void Dispose()
        {
            _audioPacerCts?.Cancel();
            Stop();
            _mediaPlayer.Dispose();
            _libVlc.Dispose();
            Marshal.FreeCoTaskMem(_videoBuffer);
            Marshal.FreeCoTaskMem(_previewBuffer);
            Marshal.FreeCoTaskMem(_audioFormatPtr);
        }
    }
}
