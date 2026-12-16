using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Coordinates program audio/video fan-out across all active output sinks
    /// (Streamers, Recorders, NDI, Virtual Cam, Spout2, Fullscreen, WebRTC Return).
    /// </summary>
    internal static class OutputManager
    {
        private static byte[][]? _ndiBgraRing;
        private static int _ndiBgraRingIdx = 0;

        public static bool HasAnyActiveVideoOutput()
        {
            return MainWindow.YtStreamer.IsStreaming
                || MainWindow.YtStreamer2.IsStreaming
                || MainWindow.FbStreamer.IsStreaming
                || MainWindow.LclRecorder.IsRecording
                || MainWindow.NdiOut.IsRunning
                || MainWindow.VirtualCamOut.IsRunning
                || MainWindow.SpoutOut.IsRunning
                || MainWindow.UdpOut.IsStreaming
                || MainWindow.HlsOut.IsStreaming
                || MainWindow.ReplayEngine.IsBuffering
                || MainWindow.SrtOut.IsStreaming
                || MainWindow.IsFullscreenPreviewActive
                || CallReturnBridge.HasAnyActivePublisher();
        }

        public static void OutputProgramAudioAndVideo(IntPtr modifiedAudioBuffer, uint audioSampleCount, byte[] uyvyBytes, bool writeSystemAudio = true)
        {
            if (modifiedAudioBuffer != IntPtr.Zero && audioSampleCount > 0)
            {
                if (writeSystemAudio) SystemAudioPlayer.WriteAudio(modifiedAudioBuffer, audioSampleCount);
                if (MainWindow.YtStreamer.IsStreaming
                    || MainWindow.YtStreamer2.IsStreaming
                    || MainWindow.FbStreamer.IsStreaming
                    || MainWindow.LclRecorder.IsRecording
                    || MainWindow.NdiOut.IsRunning
                    || MainWindow.SrtOut.IsStreaming
                    || MainWindow.UdpOut.IsStreaming
                    || MainWindow.HlsOut.IsStreaming)
                {
                    byte[] audBytes = new byte[audioSampleCount * 4];
                    Marshal.Copy(modifiedAudioBuffer, audBytes, 0, audBytes.Length);
                    if (MainWindow.YtStreamer.IsStreaming) MainWindow.YtStreamer.PushFrame(audBytes, uyvyBytes);
                    if (MainWindow.YtStreamer2.IsStreaming) MainWindow.YtStreamer2.PushFrame(audBytes, uyvyBytes);
                    if (MainWindow.FbStreamer.IsStreaming) MainWindow.FbStreamer.PushFrame(audBytes, uyvyBytes);
                    if (MainWindow.LclRecorder.IsRecording) MainWindow.LclRecorder.PushFrame(audBytes, uyvyBytes);
                    if (MainWindow.NdiOut.IsRunning)
                    {
                        if (MainWindow.NdiOut.FillKeyAlphaMode)
                        {
                            byte[] srcBgra = ProgramCompositor.RenderOverlaysBgra1080();
                            if (_ndiBgraRing == null)
                            {
                                _ndiBgraRing = new byte[4][];
                                for (int r = 0; r < 4; r++) _ndiBgraRing[r] = new byte[1920 * 1080 * 4];
                            }
                            int idx = (_ndiBgraRingIdx++) & 3;
                            Buffer.BlockCopy(srcBgra, 0, _ndiBgraRing[idx], 0, srcBgra.Length);
                            MainWindow.NdiOut.PushFrame(audBytes, _ndiBgraRing[idx]);
                        }
                        else
                        {
                            MainWindow.NdiOut.PushFrame(audBytes, uyvyBytes);
                        }
                    }
                    if (MainWindow.SrtOut.IsStreaming) MainWindow.SrtOut.PushFrame(audBytes, uyvyBytes);
                    if (MainWindow.UdpOut.IsStreaming) MainWindow.UdpOut.PushFrame(audBytes, uyvyBytes);
                    if (MainWindow.HlsOut.IsStreaming) MainWindow.HlsOut.PushFrame(audBytes, uyvyBytes);
                }
            }

            if (MainWindow.VirtualCamOut.IsRunning && uyvyBytes != null) MainWindow.VirtualCamOut.PushFrame(uyvyBytes);
            if (MainWindow.SpoutOut.IsRunning && uyvyBytes != null) MainWindow.SpoutOut.PushFrame(uyvyBytes);
            PushFullscreenPreviewFrame(uyvyBytes);
        }

        public static void PushFullscreenPreviewFrame(byte[]? uyvyBytes)
        {
            if (uyvyBytes != null && CallReturnBridge.HasAnyActivePublisher())
            {
                CallReturnBridge.UpdatePgmCompositedUyvy1080(uyvyBytes);
            }
            if (MainWindow.IsFullscreenPreviewActive && uyvyBytes != null && uyvyBytes.Length == 1920 * 1080 * 2 && MainWindow.FullscreenBitmap != null)
            {
                if (Interlocked.CompareExchange(ref MainWindow._fullscreenFramePending, 1, 0) == 0)
                {
                    try
                    {
                        if (MainWindow._fullscreenBgraBuffer == null || MainWindow._fullscreenBgraBuffer.Length != 1920 * 1080 * 4)
                            MainWindow._fullscreenBgraBuffer = new byte[1920 * 1080 * 4];

                        SourceManager.ConvertUyvy1080ToBgra1080(uyvyBytes, MainWindow._fullscreenBgraBuffer);

                        Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            try
                            {
                                MainWindow.FullscreenBitmap?.WritePixels(new Int32Rect(0, 0, 1920, 1080), MainWindow._fullscreenBgraBuffer, 1920 * 4, 0);
                            }
                            catch { }
                            finally
                            {
                                Interlocked.Exchange(ref MainWindow._fullscreenFramePending, 0);
                            }
                        }), System.Windows.Threading.DispatcherPriority.Render);
                    }
                    catch
                    {
                        Interlocked.Exchange(ref MainWindow._fullscreenFramePending, 0);
                    }
                }
            }
        }
    }
}

