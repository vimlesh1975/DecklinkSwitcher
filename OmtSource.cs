using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using libomtnet;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Open Media Transport (OMT) network receiver using libomtnet + libvmx.
    /// Discovers OMT sources on the LAN (including DecklinkSwitcher's own OMT Output),
    /// receives video + audio, outputs 1920x1080 UYVY + 480x270 BGRA preview, and pushes PCM to MainWindow.
    /// </summary>
    public sealed class OmtSource : IDisposable
    {
        private readonly object _lock = new object();
        private CancellationTokenSource? _cts;
        private Task? _workerTask;
        private volatile bool _isRunning;
        private volatile bool _isStreaming;
        private string _address = "";

        private readonly byte[] _uyvy1080 = new byte[1920 * 1080 * 2];
        private readonly byte[] _previewBgra480 = new byte[480 * 270 * 4];

        public string AudioChannelName { get; set; } = "OMT";
        public float AudioLevel { get; set; } = 1.0f;
        public bool IsRunning => _isRunning;
        public bool IsStreaming => _isStreaming;
        public string ActiveAddress => _address;

        public Action<byte[]>? OnPreviewBufferUpdated;
        public Action<byte[]>? OnUyvy1080Updated;
        public Action<double, double>? OnAudioLevelArrived;
        public Action<string, bool, bool>? OnStatusChanged;
        public Action<string>? OnLog;

        public static List<string> FindSources(Action<string>? log = null)
        {
            var results = new List<string>();
            try
            {
                var discovery = OMTDiscovery.GetInstance();
                string[]? addrs = discovery?.GetAddresses();
                if (addrs != null)
                {
                    foreach (var a in addrs)
                    {
                        if (!string.IsNullOrWhiteSpace(a) && !results.Contains(a))
                            results.Add(a);
                    }
                }
                results.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                log?.Invoke($"[OMT Input] Discovery error: {ex.Message}");
            }
            return results;
        }

        public bool Start(string address)
        {
            if (string.IsNullOrWhiteSpace(address)) return false;

            Stop();

            lock (_lock)
            {
                _address = address.Trim();
                _cts = new CancellationTokenSource();
                _isRunning = true;
                _isStreaming = false;
                var token = _cts.Token;
                string target = _address;

                OnStatusChanged?.Invoke("CONNECTING...", false, false);
                OnLog?.Invoke($"[OMT Input] Connecting to \"{target}\"...");

                _workerTask = Task.Factory.StartNew(() => ReceiveLoop(target, token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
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
                _isStreaming = false;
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

        private unsafe void ReceiveLoop(string address, CancellationToken token)
        {
            OMTReceive? recv = null;
            bool wasLive = false;
            int lastW = 0, lastH = 0;

            try
            {
                recv = new OMTReceive(
                    address,
                    OMTFrameType.Video | OMTFrameType.Audio,
                    OMTPreferredVideoFormat.UYVY,
                    OMTReceiveFlags.None);

                OMTMediaFrame frame = default;
                while (!token.IsCancellationRequested && _isRunning)
                {
                    bool gotFrame = recv.Receive(OMTFrameType.Video | OMTFrameType.Audio, 250, ref frame);
                    if (!gotFrame)
                    {
                        if (wasLive && !recv.IsConnected())
                        {
                            wasLive = false;
                            _isStreaming = false;
                            OnStatusChanged?.Invoke("WAITING...", false, false);
                        }
                        continue;
                    }

                    if (frame.Type == OMTFrameType.Video && frame.Data != IntPtr.Zero && frame.Width > 0 && frame.Height > 0)
                    {
                        HandleVideo(frame);
                        if (!wasLive || frame.Width != lastW || frame.Height != lastH)
                        {
                            wasLive = true;
                            _isStreaming = true;
                            lastW = frame.Width;
                            lastH = frame.Height;
                            OnStatusChanged?.Invoke($"LIVE {lastW}x{lastH}", true, false);
                            OnLog?.Invoke($"[OMT Input] Receiving \"{address}\" ({lastW}x{lastH}, codec={(OMTCodec)frame.Codec})");
                        }
                    }
                    else if (frame.Type == OMTFrameType.Audio && frame.Data != IntPtr.Zero && frame.SamplesPerChannel > 0 && frame.Channels > 0)
                    {
                        HandleAudio(frame);
                    }
                }
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    OnStatusChanged?.Invoke("ERROR", false, true);
                    OnLog?.Invoke($"[OMT Input] Error: {ex.Message}");
                }
            }
            finally
            {
                _isStreaming = false;
                try { recv?.Dispose(); } catch { }
            }
        }

        private unsafe void HandleVideo(OMTMediaFrame frame)
        {
            int w = frame.Width;
            int h = frame.Height;
            int stride = frame.Stride > 0 ? frame.Stride : w * 2;
            var codec = (OMTCodec)frame.Codec;

            if (codec == OMTCodec.UYVY || codec == OMTCodec.UYVA)
            {
                fixed (byte* dstUyvy = _uyvy1080)
                {
                    if (w == 1920 && h == 1080 && stride == 1920 * 2)
                    {
                        Buffer.MemoryCopy((void*)frame.Data, dstUyvy, _uyvy1080.Length, _uyvy1080.Length);
                    }
                    else
                    {
                        DeckLinkDevice.ScaleUyvyTo1080Uyvy((byte*)frame.Data, w, h, stride, dstUyvy, 1920 * 2);
                    }

                    fixed (byte* dstPrev = _previewBgra480)
                    {
                        DeckLinkDevice.ConvertUYVYToBGRA_Downsampled((IntPtr)dstUyvy, 1920, 1080, 1920 * 2, (IntPtr)dstPrev, 480, 270, 480 * 4);
                    }
                }
            }
            else if (codec == OMTCodec.BGRA)
            {
                int bgraStride = frame.Stride > 0 ? frame.Stride : w * 4;
                byte* srcBase = (byte*)frame.Data;
                fixed (byte* dstPrev = _previewBgra480)
                {
                    for (int y = 0; y < 270; y++)
                    {
                        int sy = (y * h) / 270;
                        byte* srcRow = srcBase + sy * bgraStride;
                        byte* dstRow = dstPrev + y * 480 * 4;
                        for (int x = 0; x < 480; x++)
                        {
                            int sx = (x * w) / 480;
                            byte* sp = srcRow + sx * 4;
                            byte* dp = dstRow + x * 4;
                            dp[0] = sp[0]; dp[1] = sp[1]; dp[2] = sp[2]; dp[3] = 255;
                        }
                    }
                }
                fixed (byte* dstUyvy = _uyvy1080)
                {
                    IntPtr pSrc = frame.Data;
                    IntPtr pDst = (IntPtr)dstUyvy;
                    Parallel.For(0, 1080, MainWindow.Parallel4, y =>
                    {
                        int sy = (y * h) / 1080;
                        byte* srcRow = (byte*)pSrc + sy * bgraStride;
                        uint* dstRow32 = (uint*)((byte*)pDst + y * 1920 * 2);
                        for (int p = 0; p < 960; p++)
                        {
                            byte* sp1 = srcRow + ((p * 2) * w / 1920) * 4;
                            byte* sp2 = srcRow + ((p * 2 + 1) * w / 1920) * 4;
                            int b1 = sp1[0], g1 = sp1[1], r1 = sp1[2];
                            int b2 = sp2[0], g2 = sp2[1], r2 = sp2[2];
                            int rAvg = (r1 + r2) >> 1, gAvg = (g1 + g2) >> 1, bAvg = (b1 + b2) >> 1;
                            int Y1 = Math.Clamp(((66 * r1 + 129 * g1 + 25 * b1 + 128) >> 8) + 16, 16, 235);
                            int U1 = Math.Clamp(((-38 * rAvg - 74 * gAvg + 112 * bAvg + 128) >> 8) + 128, 16, 240);
                            int V1 = Math.Clamp(((112 * rAvg - 94 * gAvg - 18 * bAvg + 128) >> 8) + 128, 16, 240);
                            int Y2 = Math.Clamp(((66 * r2 + 129 * g2 + 25 * b2 + 128) >> 8) + 16, 16, 235);
                            dstRow32[p] = (uint)(U1 | (Y1 << 8) | (V1 << 16) | (Y2 << 24));
                        }
                    });
                }
            }
            else
            {
                return;
            }

            OnUyvy1080Updated?.Invoke(_uyvy1080);
            OnPreviewBufferUpdated?.Invoke(_previewBgra480);
        }

        private unsafe void HandleAudio(OMTMediaFrame frame)
        {
            int samples = frame.SamplesPerChannel;
            int channels = frame.Channels;
            float* src = (float*)frame.Data;
            float* chL = src;
            float* chR = channels >= 2 ? src + samples : src;

            short[] packet = new short[samples * 2];
            int maxL = 0, maxR = 0;

            for (int i = 0; i < samples; i++)
            {
                int l = (int)(chL[i] * 32767.0f);
                int r = (int)(chR[i] * 32767.0f);
                if (l > 32767) l = 32767; else if (l < -32768) l = -32768;
                if (r > 32767) r = 32767; else if (r < -32768) r = -32768;
                packet[i * 2] = (short)l;
                packet[i * 2 + 1] = (short)r;
                int absL = l < 0 ? -l : l;
                int absR = r < 0 ? -r : r;
                if (absL > maxL) maxL = absL;
                if (absR > maxR) maxR = absR;
            }

            MainWindow.PushAudioPacket(AudioChannelName, packet);
            OnAudioLevelArrived?.Invoke(maxL / 32768.0 * 100.0, maxR / 32768.0 * 100.0);
        }

        public void Dispose() => Stop();
    }
}

