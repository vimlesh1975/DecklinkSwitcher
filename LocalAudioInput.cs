using System;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace DecklinkSwitcher
{
    public class LocalAudioInput : IDisposable
    {
        private static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new Guid("00000003-0000-0010-8000-00aa00389b71");

        private MMDeviceEnumerator _deviceEnumerator;
        private MMDevice _device;
        private WasapiCapture? _capture;
        private string _packetKey;
        private bool _isDisposed = false;

        public Action<double, double>? OnAudioLevelArrived;

        public LocalAudioInput(string deviceId, string packetKey)
        {
            _packetKey = packetKey;
            _deviceEnumerator = new MMDeviceEnumerator();
            _device = _deviceEnumerator.GetDevice(deviceId);
            _capture = new WasapiCapture(_device, false, 50);
            _capture.DataAvailable += (s, e) =>
            {
                try
                {
                    if (e.BytesRecorded > 0)
                        ProcessBuffer(e.Buffer, e.BytesRecorded);
                }
                catch (Exception ex)
                {
                    MainWindow.Log("Mic ProcessBuffer error: " + ex.Message);
                }
            };
            _capture.RecordingStopped += (s, e) =>
            {
                if (e.Exception != null && !_isDisposed)
                {
                    MainWindow.Log("Mic Capture error: " + e.Exception.Message);
                }
            };
        }

        public void Start()
        {
            try
            {
                if (_capture == null) return;
                var wf = _capture.WaveFormat;
                _capture.StartRecording();
                MainWindow.Log($"Mic '{_device.FriendlyName}' started ({wf.SampleRate}Hz, {wf.Channels}ch, {wf.BitsPerSample}-bit, {wf.Encoding})");
            }
            catch (Exception ex)
            {
                MainWindow.Log("Mic Start error: " + ex.Message);
            }
        }

        public void Stop()
        {
            try
            {
                _capture?.StopRecording();
            }
            catch { }
        }

        private void ProcessBuffer(byte[] buffer, int bytesRecorded)
        {
            if (bytesRecorded <= 0 || _capture == null) return;

            var wf = _capture.WaveFormat;
            int channels = wf.Channels;
            int sampleRate = wf.SampleRate;
            int bitsPerSample = wf.BitsPerSample;

            bool isFloat = wf.Encoding == WaveFormatEncoding.IeeeFloat;
            if (!isFloat && wf is WaveFormatExtensible wfe)
            {
                isFloat = (wfe.SubFormat == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT);
            }

            int bytesPerSample = bitsPerSample / 8;
            if (bytesPerSample <= 0 || channels <= 0) return;
            int frameSize = channels * bytesPerSample;
            int inFrameCount = bytesRecorded / frameSize;
            if (inFrameCount <= 0) return;

            float[] intermediate = new float[inFrameCount * 2];
            for (int i = 0; i < inFrameCount; i++)
            {
                int frameOffset = i * frameSize;
                float l = 0f;
                float r = 0f;

                if (isFloat && bytesPerSample == 4)
                {
                    l = BitConverter.ToSingle(buffer, frameOffset);
                    r = channels > 1 ? BitConverter.ToSingle(buffer, frameOffset + 4) : l;
                }
                else if (bytesPerSample == 2)
                {
                    short sl = BitConverter.ToInt16(buffer, frameOffset);
                    short sr = channels > 1 ? BitConverter.ToInt16(buffer, frameOffset + 2) : sl;
                    l = sl / 32768.0f;
                    r = sr / 32768.0f;
                }
                else if (bytesPerSample == 3)
                {
                    int s24L = (buffer[frameOffset + 2] << 24) | (buffer[frameOffset + 1] << 16) | (buffer[frameOffset] << 8);
                    int s24R = channels > 1
                        ? (buffer[frameOffset + 5] << 24) | (buffer[frameOffset + 4] << 16) | (buffer[frameOffset + 3] << 8)
                        : s24L;
                    l = s24L / 2147483648.0f;
                    r = s24R / 2147483648.0f;
                }
                else if (!isFloat && bytesPerSample == 4)
                {
                    int s32L = BitConverter.ToInt32(buffer, frameOffset);
                    int s32R = channels > 1 ? BitConverter.ToInt32(buffer, frameOffset + 4) : s32L;
                    l = s32L / 2147483648.0f;
                    r = s32R / 2147483648.0f;
                }

                intermediate[i * 2] = l;
                intermediate[i * 2 + 1] = r;
            }

            short[] outPcm;
            if (sampleRate == 48000)
            {
                outPcm = new short[inFrameCount * 2];
                for (int i = 0; i < outPcm.Length; i++)
                {
                    outPcm[i] = (short)Math.Clamp(intermediate[i] * 32767.0f, short.MinValue, short.MaxValue);
                }
            }
            else
            {
                double ratio = 48000.0 / sampleRate;
                int outFrameCount = (int)Math.Round(inFrameCount * ratio);
                if (outFrameCount <= 0) return;
                outPcm = new short[outFrameCount * 2];
                for (int i = 0; i < outFrameCount; i++)
                {
                    double srcIdx = i / ratio;
                    int idx0 = Math.Min((int)srcIdx, inFrameCount - 1);
                    int idx1 = Math.Min(idx0 + 1, inFrameCount - 1);
                    double frac = srcIdx - idx0;

                    float l = (float)(intermediate[idx0 * 2] * (1.0 - frac) + intermediate[idx1 * 2] * frac);
                    float r = (float)(intermediate[idx0 * 2 + 1] * (1.0 - frac) + intermediate[idx1 * 2 + 1] * frac);

                    outPcm[i * 2] = (short)Math.Clamp(l * 32767.0f, short.MinValue, short.MaxValue);
                    outPcm[i * 2 + 1] = (short)Math.Clamp(r * 32767.0f, short.MinValue, short.MaxValue);
                }
            }

            DecklinkSwitcher.MainWindow.PushAudioPacket(_packetKey, outPcm);

            int maxL = 0;
            int maxR = 0;
            for (int i = 0; i < outPcm.Length; i += 2)
            {
                int l = Math.Abs((int)outPcm[i]);
                int r = Math.Abs((int)outPcm[i + 1]);
                if (l > maxL) maxL = l;
                if (r > maxR) maxR = r;
            }
            double volL = (maxL / 32768.0) * 100.0;
            double volR = (maxR / 32768.0) * 100.0;
            OnAudioLevelArrived?.Invoke(volL, volR);
        }

        public void Dispose()
        {
            _isDisposed = true;
            Stop();
            _capture?.Dispose();
            _capture = null;
            _device?.Dispose();
            _deviceEnumerator?.Dispose();
        }

        public static System.Collections.Generic.List<MicDeviceInfo> GetDevices()
        {
            var list = new System.Collections.Generic.List<MicDeviceInfo>();
            list.Add(new MicDeviceInfo { DeviceNumber = -1, Name = "None" });

            MMDeviceEnumerator? enumerator = null;
            try
            {
                enumerator = new MMDeviceEnumerator();
                var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
                for (int i = 0; i < devices.Count; i++)
                {
                    var device = devices[i];
                    string name = device.FriendlyName;
                    if (name.IndexOf("DeckLink", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("Blackmagic", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("NDI Webcam Audio", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        continue;
                    }

                    list.Add(new MicDeviceInfo { DeviceNumber = i, Name = name, DeviceId = device.ID });
                }
            }
            catch { }
            enumerator?.Dispose();
            return list;
        }
    }

    public class MicDeviceInfo
    {
        public int DeviceNumber { get; set; }
        public string Name { get; set; } = "";
        public string DeviceId { get; set; } = "";
    }
}
