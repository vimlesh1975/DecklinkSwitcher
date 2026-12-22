using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using libomtnet;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Open Media Transport (OMT) network sender using libomtnet + libvmx.
    /// Streams DecklinkSwitcher's 1920x1080 UYVY PGM video + 48kHz stereo audio over LAN.
    /// </summary>
    public sealed class OmtSender : IDisposable
    {
        private readonly object _lock = new object();
        private OMTSend? _sender;
        private CancellationTokenSource? _cts;
        private Task? _videoWorkerTask;
        private Task? _audioWorkerTask;
        private readonly AutoResetEvent _videoSignal = new(false);
        private readonly AutoResetEvent _audioSignal = new(false);
        private volatile bool _isRunning;
        private long _startTimestampTicks;

        // Pre-allocated 2-slot ring for UYVY frames so PushFrame never shares a mutable buffer with the encoder
        private readonly byte[][] _uyvyRing = { new byte[1920 * 1080 * 2], new byte[1920 * 1080 * 2] };
        private int _uyvyRingIdx;
        private volatile byte[]? _latestVideo;
        private long _latestVideoTimestamp100Ns;
        private int _videoPending = 0;

        private readonly struct StampedAudioPacket
        {
            public readonly byte[] Pcm;
            public readonly long Timestamp100Ns;
            public StampedAudioPacket(byte[] pcm, long ts) { Pcm = pcm; Timestamp100Ns = ts; }
        }
        private readonly ConcurrentQueue<StampedAudioPacket> _audioQueue = new();

        private long _droppedVideoFrames;
        private long _droppedAudioPackets;
        public long DroppedVideoFrames => Interlocked.Read(ref _droppedVideoFrames);
        public long DroppedAudioPackets => Interlocked.Read(ref _droppedAudioPackets);

        public bool IsRunning => _isRunning;
        public volatile bool FillKeyAlphaMode = false;
        public string SenderName { get; private set; } = "DeckLink Switcher PGM";
        public string QualityName { get; private set; } = "Default";
        public string LastError { get; private set; } = "";
        public Action<string>? OnLog;

        private static string SanitizeAscii(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "DeckLink Switcher PGM";
            var sb = new StringBuilder(name.Length);
            foreach (char c in name.Trim())
            {
                sb.Append(c >= 32 && c <= 126 ? c : '_');
            }
            string res = sb.ToString().Trim();
            return string.IsNullOrEmpty(res) ? "DeckLink Switcher PGM" : res;
        }

        public static OMTQuality ParseQuality(string? quality)
        {
            return (quality ?? "Default").Trim().ToLowerInvariant() switch
            {
                "low" => OMTQuality.Low,
                "medium" => OMTQuality.Medium,
                "high" => OMTQuality.High,
                _ => OMTQuality.Default
            };
        }

        public bool Start(string senderName = "DeckLink Switcher PGM", string quality = "Default")
        {
            lock (_lock)
            {
                if (_isRunning) return true;

                try
                {
                    LastError = "";
                    SenderName = SanitizeAscii(senderName);
                    QualityName = string.IsNullOrWhiteSpace(quality) ? "Default" : quality.Trim();
                    OMTQuality omtQuality = ParseQuality(QualityName);

                    _sender = new OMTSend(SenderName, omtQuality);
                    _sender.SetSenderInformation(new OMTSenderInfo("DecklinkSwitcher", "DecklinkSwitcher", "1.0"));

                    while (_audioQueue.TryDequeue(out _)) { }
                    _latestVideo = null;
                    Interlocked.Exchange(ref _videoPending, 0);
                    Interlocked.Exchange(ref _droppedVideoFrames, 0);
                    Interlocked.Exchange(ref _droppedAudioPackets, 0);
                    _startTimestampTicks = Stopwatch.GetTimestamp();
                    _videoSignal.Reset();
                    _audioSignal.Reset();

                    _cts = new CancellationTokenSource();
                    var token = _cts.Token;
                    _isRunning = true;
                    _videoWorkerTask = Task.Factory.StartNew(() => VideoSendLoop(token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                    _audioWorkerTask = Task.Factory.StartNew(() => AudioSendLoop(token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);

                    OnLog?.Invoke($"[OMT Output] Started sender \"{SenderName}\" (Quality={QualityName})");
                    return true;
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    OnLog?.Invoke($"[OMT Output] Start failed: {ex.Message}");
                    CleanupLocked();
                    return false;
                }
            }
        }

        public void PushFrame(byte[]? audioPcm16, byte[]? videoBytes)
        {
            if (!_isRunning) return;

            long ts100Ns = (long)((Stopwatch.GetTimestamp() - _startTimestampTicks) * 10_000_000.0 / Stopwatch.Frequency);

            bool fillKey = FillKeyAlphaMode;
            int expectedLen = fillKey ? (1920 * 1080 * 4) : (1920 * 1080 * 2);
            if (videoBytes != null && videoBytes.Length == expectedLen)
            {
                byte[] videoSlot;
                if (fillKey)
                {
                    // BGRA Fill+Key already arrives from OutputManager's 4-slot _omtBgraRing
                    videoSlot = videoBytes;
                }
                else
                {
                    // Copy UYVY into our private 2-slot ring so the encoder never reads a half-overwritten buffer
                    videoSlot = _uyvyRing[Interlocked.Increment(ref _uyvyRingIdx) & 1];
                    Buffer.BlockCopy(videoBytes, 0, videoSlot, 0, expectedLen);
                }

                if (Interlocked.Exchange(ref _videoPending, 1) == 1)
                    Interlocked.Increment(ref _droppedVideoFrames);

                _latestVideo = videoSlot;
                Interlocked.Exchange(ref _latestVideoTimestamp100Ns, ts100Ns);
                _videoSignal.Set();
            }

            if (audioPcm16 != null && audioPcm16.Length >= 4)
            {
                // Drop oldest packet when full so live audio stays current without a trailing gap
                while (_audioQueue.Count >= 32)
                {
                    if (_audioQueue.TryDequeue(out _))
                        Interlocked.Increment(ref _droppedAudioPackets);
                    else
                        break;
                }
                _audioQueue.Enqueue(new StampedAudioPacket(audioPcm16, ts100Ns));
                _audioSignal.Set();
            }
        }

        private unsafe void VideoSendLoop(CancellationToken token)
        {
            while (!token.IsCancellationRequested && _isRunning)
            {
                if (!_videoSignal.WaitOne(100)) continue;
                if (token.IsCancellationRequested || !_isRunning) break;

                var sender = _sender;
                if (sender == null) break;

                try
                {
                    if (Interlocked.Exchange(ref _videoPending, 0) == 1)
                    {
                        byte[]? vid = _latestVideo;
                        long ts = Interlocked.Read(ref _latestVideoTimestamp100Ns);
                        bool isBgraAlpha = vid != null && vid.Length == 1920 * 1080 * 4;
                        if (vid != null && (isBgraAlpha || vid.Length == 1920 * 1080 * 2))
                        {
                            fixed (byte* pVid = vid)
                            {
                                var vf = new OMTMediaFrame
                                {
                                    Type = OMTFrameType.Video,
                                    Codec = (int)(isBgraAlpha ? OMTCodec.BGRA : OMTCodec.UYVY),
                                    Width = 1920,
                                    Height = 1080,
                                    Stride = isBgraAlpha ? (1920 * 4) : (1920 * 2),
                                    Flags = isBgraAlpha ? OMTVideoFlags.Alpha : OMTVideoFlags.None,
                                    FrameRateN = OutputVideoTiming.Current.FpsNum,
                                    FrameRateD = OutputVideoTiming.Current.FpsDen,
                                    AspectRatio = 16.0f / 9.0f,
                                    ColorSpace = OMTColorSpace.BT709,
                                    Timestamp = ts,
                                    Data = (IntPtr)pVid,
                                    DataLength = vid.Length
                                };
                                sender.Send(vf);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                }
            }
        }

        private unsafe void AudioSendLoop(CancellationToken token)
        {
            float[] planarFloat = new float[48000 * 2];
            while (!token.IsCancellationRequested && _isRunning)
            {
                if (!_audioSignal.WaitOne(100)) continue;
                if (token.IsCancellationRequested || !_isRunning) break;

                var sender = _sender;
                if (sender == null) break;

                try
                {
                    while (_audioQueue.TryDequeue(out var pkt))
                    {
                        if (token.IsCancellationRequested || !_isRunning) break;
                        byte[] pcm = pkt.Pcm;
                        if (pcm == null || pcm.Length < 4) continue;

                        int samplesPerCh = pcm.Length / 4; // stereo 16-bit
                        if (samplesPerCh * 2 > planarFloat.Length)
                            planarFloat = new float[samplesPerCh * 2];

                        fixed (byte* pPcm = pcm)
                        fixed (float* pOut = planarFloat)
                        {
                            short* s = (short*)pPcm;
                            float* chL = pOut;
                            float* chR = pOut + samplesPerCh;
                            const float scale = 1.0f / 32768.0f;
                            for (int i = 0; i < samplesPerCh; i++)
                            {
                                chL[i] = s[i * 2] * scale;
                                chR[i] = s[i * 2 + 1] * scale;
                            }

                            var af = new OMTMediaFrame
                            {
                                Type = OMTFrameType.Audio,
                                Codec = (int)OMTCodec.FPA1,
                                SampleRate = 48000,
                                Channels = 2,
                                SamplesPerChannel = samplesPerCh,
                                Timestamp = pkt.Timestamp100Ns,
                                Data = (IntPtr)pOut,
                                DataLength = samplesPerCh * 2 * sizeof(float)
                            };
                            sender.Send(af);
                        }
                    }
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                }
            }
        }

        public void Stop()
        {
            CancellationTokenSource? cts;
            Task? vWorker;
            Task? aWorker;
            lock (_lock)
            {
                if (!_isRunning && _sender == null) return;
                _isRunning = false;
                cts = _cts;
                vWorker = _videoWorkerTask;
                aWorker = _audioWorkerTask;
                _cts = null;
                _videoWorkerTask = null;
                _audioWorkerTask = null;
            }

            try { cts?.Cancel(); } catch { }
            try { _videoSignal.Set(); } catch { }
            try { _audioSignal.Set(); } catch { }
            try { vWorker?.Wait(1000); } catch { }
            try { aWorker?.Wait(1000); } catch { }
            try { cts?.Dispose(); } catch { }

            lock (_lock)
            {
                CleanupLocked();
                OnLog?.Invoke($"[OMT Output] Stopped sender \"{SenderName}\".");
            }
        }

        private void CleanupLocked()
        {
            _isRunning = false;
            try { _sender?.Dispose(); } catch { }
            _sender = null;
            _latestVideo = null;
            while (_audioQueue.TryDequeue(out _)) { }
        }

        public void Dispose() => Stop();
    }
}
