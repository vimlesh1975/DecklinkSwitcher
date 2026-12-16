using System;
using DeckLinkAPI;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Bridges DeckLinkAPI.Interop (16.4+) with older Desktop Video drivers (14.2.1 - 15.x)
    /// by falling back to the versioned COM interfaces (_v15_3_1, _v14_2_1) embedded in DeckLinkAPI.Interop.dll.
    /// </summary>
    internal sealed class DeckLinkInputCompat
    {
        private readonly IDeckLinkInput? _v16;
        private readonly IDeckLinkInput_v15_3_1? _v15;
        private readonly IDeckLinkInput_v14_2_1? _v14;

        private DeckLinkInputCompat(IDeckLinkInput? v16, IDeckLinkInput_v15_3_1? v15, IDeckLinkInput_v14_2_1? v14)
        {
            _v16 = v16;
            _v15 = v15;
            _v14 = v14;
        }

        public static DeckLinkInputCompat? TryWrap(IDeckLink? deckLink)
        {
            if (deckLink == null) return null;
            if (deckLink is IDeckLinkInput v16) return new DeckLinkInputCompat(v16, null, null);
            if (deckLink is IDeckLinkInput_v15_3_1 v15) return new DeckLinkInputCompat(null, v15, null);
            if (deckLink is IDeckLinkInput_v14_2_1 v14) return new DeckLinkInputCompat(null, null, v14);
            return null;
        }

        public string DriverInterfaceVersion => _v16 != null ? "16.x" : (_v15 != null ? "15.x" : "14.2.1");

        public void SetCallback(DeckLinkDevice? callback)
        {
            if (_v16 != null) _v16.SetCallback(callback);
            else if (_v15 != null) _v15.SetCallback(callback);
            else _v14?.SetCallback(callback);
        }

        public void EnableVideoInput(_BMDDisplayMode displayMode, _BMDPixelFormat pixelFormat, _BMDVideoInputFlags flags)
        {
            if (_v16 != null) _v16.EnableVideoInput(displayMode, pixelFormat, flags);
            else if (_v15 != null) _v15.EnableVideoInput(displayMode, pixelFormat, flags);
            else _v14?.EnableVideoInput(displayMode, pixelFormat, flags);
        }

        public void EnableAudioInput(_BMDAudioSampleRate sampleRate, _BMDAudioSampleType sampleType, uint channelCount)
        {
            if (_v16 != null) _v16.EnableAudioInput(sampleRate, sampleType, channelCount);
            else if (_v15 != null) _v15.EnableAudioInput(sampleRate, sampleType, channelCount);
            else _v14?.EnableAudioInput(sampleRate, sampleType, channelCount);
        }

        public void StartStreams()
        {
            if (_v16 != null) _v16.StartStreams();
            else if (_v15 != null) _v15.StartStreams();
            else _v14?.StartStreams();
        }

        public void StopStreams()
        {
            if (_v16 != null) _v16.StopStreams();
            else if (_v15 != null) _v15.StopStreams();
            else _v14?.StopStreams();
        }

        public void PauseStreams()
        {
            if (_v16 != null) _v16.PauseStreams();
            else if (_v15 != null) _v15.PauseStreams();
            else _v14?.PauseStreams();
        }

        public void FlushStreams()
        {
            if (_v16 != null) _v16.FlushStreams();
            else if (_v15 != null) _v15.FlushStreams();
            else _v14?.FlushStreams();
        }

        public void DisableVideoInput()
        {
            if (_v16 != null) _v16.DisableVideoInput();
            else if (_v15 != null) _v15.DisableVideoInput();
            else _v14?.DisableVideoInput();
        }

        public void DisableAudioInput()
        {
            if (_v16 != null) _v16.DisableAudioInput();
            else if (_v15 != null) _v15.DisableAudioInput();
            else _v14?.DisableAudioInput();
        }
    }

    internal sealed class DeckLinkOutputCompat
    {
        private readonly IDeckLinkOutput? _v16;
        private readonly IDeckLinkOutput_v15_3_1? _v15;
        private readonly IDeckLinkOutput_v14_2_1? _v14;

        private DeckLinkOutputCompat(IDeckLinkOutput? v16, IDeckLinkOutput_v15_3_1? v15, IDeckLinkOutput_v14_2_1? v14)
        {
            _v16 = v16;
            _v15 = v15;
            _v14 = v14;
        }

        public static DeckLinkOutputCompat? TryWrap(IDeckLink? deckLink)
        {
            if (deckLink == null) return null;
            if (deckLink is IDeckLinkOutput v16) return new DeckLinkOutputCompat(v16, null, null);
            if (deckLink is IDeckLinkOutput_v15_3_1 v15) return new DeckLinkOutputCompat(null, v15, null);
            if (deckLink is IDeckLinkOutput_v14_2_1 v14) return new DeckLinkOutputCompat(null, null, v14);
            return null;
        }

        public string DriverInterfaceVersion => _v16 != null ? "16.x" : (_v15 != null ? "15.x" : "14.2.1");

        public void EnableVideoOutput(_BMDDisplayMode displayMode, _BMDVideoOutputFlags flags)
        {
            if (_v16 != null) _v16.EnableVideoOutput(displayMode, flags);
            else if (_v15 != null) _v15.EnableVideoOutput(displayMode, flags);
            else _v14?.EnableVideoOutput(displayMode, flags);
        }

        public void DisableVideoOutput()
        {
            if (_v16 != null) _v16.DisableVideoOutput();
            else if (_v15 != null) _v15.DisableVideoOutput();
            else _v14?.DisableVideoOutput();
        }

        public void EnableAudioOutput(_BMDAudioSampleRate sampleRate, _BMDAudioSampleType sampleType, uint channelCount, _BMDAudioOutputStreamType streamType)
        {
            if (_v16 != null) _v16.EnableAudioOutput(sampleRate, sampleType, channelCount, streamType);
            else if (_v15 != null) _v15.EnableAudioOutput(sampleRate, sampleType, channelCount, streamType);
            else _v14?.EnableAudioOutput(sampleRate, sampleType, channelCount, streamType);
        }

        public void DisableAudioOutput()
        {
            if (_v16 != null) _v16.DisableAudioOutput();
            else if (_v15 != null) _v15.DisableAudioOutput();
            else _v14?.DisableAudioOutput();
        }

        public void CreateVideoFrame(int width, int height, int rowBytes, _BMDPixelFormat pixelFormat, _BMDFrameFlags flags, out object? outFrame)
        {
            if (_v16 != null)
            {
                _v16.CreateVideoFrame(width, height, rowBytes, pixelFormat, flags, out var f16);
                outFrame = f16;
            }
            else if (_v15 != null)
            {
                IDeckLinkMutableVideoFrame f15 = null!;
                _v15.CreateVideoFrame(width, height, rowBytes, pixelFormat, flags, ref f15);
                outFrame = f15;
            }
            else if (_v14 != null)
            {
                _v14.CreateVideoFrame(width, height, rowBytes, pixelFormat, flags, out var f14);
                outFrame = f14;
            }
            else
            {
                outFrame = null;
            }
        }

        public void DisplayVideoFrameSync(object frame)
        {
            if (_v16 != null) _v16.DisplayVideoFrameSync((IDeckLinkVideoFrame)frame);
            else if (_v15 != null) _v15.DisplayVideoFrameSync((IDeckLinkVideoFrame)frame);
            else _v14?.DisplayVideoFrameSync((IDeckLinkVideoFrame_v14_2_1)frame);
        }

        public void WriteAudioSamplesSync(IntPtr buffer, uint sampleFrameCount, out uint sampleFramesWritten)
        {
            if (_v16 != null) _v16.WriteAudioSamplesSync(buffer, sampleFrameCount, out sampleFramesWritten);
            else if (_v15 != null)
            {
                sampleFramesWritten = 0;
                _v15.WriteAudioSamplesSync(buffer, sampleFrameCount, ref sampleFramesWritten);
            }
            else if (_v14 != null)
            {
                _v14.WriteAudioSamplesSync(buffer, sampleFrameCount, out sampleFramesWritten);
            }
            else sampleFramesWritten = 0;
        }
    }

    internal static class DeckLinkFrameCompat
    {
        public static int GetWidth(object frame) =>
            frame is IDeckLinkVideoFrame f16 ? f16.GetWidth() :
            frame is IDeckLinkVideoFrame_v14_2_1 f14 ? f14.GetWidth() : 0;

        public static int GetHeight(object frame) =>
            frame is IDeckLinkVideoFrame f16 ? f16.GetHeight() :
            frame is IDeckLinkVideoFrame_v14_2_1 f14 ? f14.GetHeight() : 0;

        public static int GetRowBytes(object frame) =>
            frame is IDeckLinkVideoFrame f16 ? f16.GetRowBytes() :
            frame is IDeckLinkVideoFrame_v14_2_1 f14 ? f14.GetRowBytes() : 0;

        public static _BMDPixelFormat GetPixelFormat(object frame) =>
            frame is IDeckLinkVideoFrame f16 ? f16.GetPixelFormat() :
            frame is IDeckLinkVideoFrame_v14_2_1 f14 ? f14.GetPixelFormat() : _BMDPixelFormat.bmdFormat8BitYUV;

        public static _BMDFrameFlags GetFlags(object frame) =>
            frame is IDeckLinkVideoFrame f16 ? f16.GetFlags() :
            frame is IDeckLinkVideoFrame_v14_2_1 f14 ? f14.GetFlags() : _BMDFrameFlags.bmdFrameFlagDefault;

        public static bool IsBufferSupported(object? frame) =>
            frame is IDeckLinkVideoBuffer || frame is IDeckLinkVideoBuffer_v15_3_1 || frame is IDeckLinkVideoFrame_v14_2_1;

        public static void StartAccess(object frame, _BMDBufferAccessFlags flags)
        {
            if (frame is IDeckLinkVideoBuffer b16) b16.StartAccess(flags);
            else if (frame is IDeckLinkVideoBuffer_v15_3_1 b15) b15.StartAccess(flags);
        }

        public static void EndAccess(object frame, _BMDBufferAccessFlags flags)
        {
            if (frame is IDeckLinkVideoBuffer b16) b16.EndAccess(flags);
            else if (frame is IDeckLinkVideoBuffer_v15_3_1 b15) b15.EndAccess(flags);
        }

        public static void GetBytes(object frame, out IntPtr buffer)
        {
            if (frame is IDeckLinkVideoBuffer b16) b16.GetBytes(out buffer);
            else if (frame is IDeckLinkVideoBuffer_v15_3_1 b15)
            {
                buffer = IntPtr.Zero;
                b15.GetBytes(ref buffer);
            }
            else if (frame is IDeckLinkVideoFrame_v14_2_1 f14)
            {
                f14.GetBytes(out buffer);
            }
            else buffer = IntPtr.Zero;
        }
    }

    internal sealed class DeckLinkKeyerCompat
    {
        private readonly IDeckLinkKeyer? _keyer;

        private DeckLinkKeyerCompat(IDeckLinkKeyer keyer)
        {
            _keyer = keyer;
        }

        public static DeckLinkKeyerCompat? TryWrap(IDeckLink? deckLink)
        {
            if (deckLink is IDeckLinkKeyer keyer) return new DeckLinkKeyerCompat(keyer);
            return null;
        }

        public void Enable(int isExternal) => _keyer?.Enable(isExternal);
        public void SetLevel(byte level) => _keyer?.SetLevel(level);
        public void Disable() => _keyer?.Disable();
    }
}
