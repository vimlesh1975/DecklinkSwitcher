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
        public static readonly YouTubeStreamer YtStreamer = new YouTubeStreamer { StreamLabel = "YouTube 1" };
        public static readonly YouTubeStreamer YtStreamer2 = new YouTubeStreamer { StreamLabel = "YouTube 2" };
        public static readonly YouTubeStreamer FbStreamer = new YouTubeStreamer { StreamLabel = "Facebook" };
        public static readonly LocalRecorder LclRecorder = new LocalRecorder();
        public static readonly LocalRecorder IsoRecorder = new LocalRecorder();
        public static readonly NdiSender NdiOut = new NdiSender();
        public static readonly VirtualCamSender VirtualCamOut = new VirtualCamSender();
        public static readonly Spout2Sender SpoutOut = new Spout2Sender();
        public static readonly OmtSender OmtOut = new OmtSender();
        public static readonly FrameServerSender FrameServerOut = new FrameServerSender();
        public static readonly UdpMulticastStreamer UdpOut = new UdpMulticastStreamer();
        public static readonly HlsBrowserStreamer HlsOut = new HlsBrowserStreamer();
        public static readonly InstantReplayEngine ReplayEngine = new InstantReplayEngine();
        public static readonly SrtStreamer SrtOut = new SrtStreamer();

        public const string CleanFeedSourceKey = "Clean Feed (PGM No DSK)";
        public static volatile bool RecordCleanFeed = false;
        public static volatile bool NdiCleanFeed = false;
        public static volatile bool OmtCleanFeed = false;
        public static volatile bool FrameServerCleanFeed = false;
        private static byte[]? _cleanFeedUyvy;
        public static volatile byte[]? LatestCleanFeedUyvy;

        private static byte[][]? _ndiBgraRing;
        private static int _ndiBgraRingIdx = 0;
        private static byte[][]? _omtBgraRing;
        private static int _omtBgraRingIdx = 0;
        private static byte[]? _fsBgraScratch;
        private static byte[]? _fullscreenUyvyScratch;

        public static bool NeedsCleanFeedSnapshot()
        {
            return (MainWindow.LclRecorder.IsRecording && RecordCleanFeed)
                || (MainWindow.NdiOut.IsRunning && !MainWindow.NdiOut.FillKeyAlphaMode && NdiCleanFeed)
                || (MainWindow.OmtOut.IsRunning && !MainWindow.OmtOut.FillKeyAlphaMode && OmtCleanFeed)
                || (FrameServerOut.IsRunning && !FrameServerOut.FillKeyAlphaMode && FrameServerCleanFeed)
                || (MainWindow.IsoRecorder.IsRecording && string.Equals(MainWindow.IsoRecordingSourceKey, CleanFeedSourceKey, StringComparison.OrdinalIgnoreCase))
                || (MainWindow.YtStreamer2.IsStreaming && string.Equals(MainWindow.Yt2SourceKey, CleanFeedSourceKey, StringComparison.OrdinalIgnoreCase))
                || DeckLinkAuxOutputManager.NeedsCleanFeed();
        }

        public static unsafe void CaptureCleanFeedSnapshot(byte* uyvyBuffer)
        {
            if (uyvyBuffer == null || !NeedsCleanFeedSnapshot()) return;
            int len = 1920 * 1080 * 2;
            if (_cleanFeedUyvy == null || _cleanFeedUyvy.Length != len)
                _cleanFeedUyvy = new byte[len];
            fixed (byte* dst = _cleanFeedUyvy)
            {
                Buffer.MemoryCopy(uyvyBuffer, dst, len, len);
                ProgramCompositor.ApplyFtbUyvy(dst);
            }
            LatestCleanFeedUyvy = _cleanFeedUyvy;
        }

        public static void StopAllOutputs()
        {
            try { YtStreamer.Stop(); } catch { }
            try { YtStreamer2.Stop(); } catch { }
            try { FbStreamer.Stop(); } catch { }
            try { LclRecorder.Stop(); } catch { }
            try { IsoRecorder.Stop(); } catch { }
            try { SrtOut.Stop(); } catch { }
            try { NdiOut.Stop(); } catch { }
            try { VirtualCamOut.Stop(); } catch { }
            try { SpoutOut.Stop(); } catch { }
            try { OmtOut.Stop(); } catch { }
            try { FrameServerOut.Stop(); } catch { }
            try { UdpOut.Stop(); } catch { }
            try { HlsOut.Stop(); } catch { }
            try { DeckLinkAuxOutputManager.StopAll(); } catch { }
            try { ReplayEngine.Dispose(); } catch { }
        }

        public static bool HasAnyActiveVideoOutput()
        {
            return MainWindow.YtStreamer.IsStreaming
                || MainWindow.YtStreamer2.IsStreaming
                || MainWindow.FbStreamer.IsStreaming
                || MainWindow.LclRecorder.IsRecording
                || MainWindow.NdiOut.IsRunning
                || MainWindow.VirtualCamOut.IsRunning
                || MainWindow.SpoutOut.IsRunning
                || MainWindow.OmtOut.IsRunning
                || FrameServerOut.IsRunning
                || MainWindow.UdpOut.IsStreaming
                || MainWindow.HlsOut.IsStreaming
                || MainWindow.ReplayEngine.IsBuffering
                || MainWindow.SrtOut.IsStreaming
                || MainWindow.IsFullscreenPreviewActive
                || DeckLinkAuxOutputManager.HasAnyRunning()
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
                    || MainWindow.OmtOut.IsRunning
                || FrameServerOut.IsRunning
                    || MainWindow.SrtOut.IsStreaming
                    || MainWindow.UdpOut.IsStreaming
                    || MainWindow.HlsOut.IsStreaming)
                {
                    byte[] audBytes = new byte[audioSampleCount * 4];
                    Marshal.Copy(modifiedAudioBuffer, audBytes, 0, audBytes.Length);
                    if (MainWindow.YtStreamer.IsStreaming) MainWindow.YtStreamer.PushFrame(audBytes, uyvyBytes);
                    if (MainWindow.YtStreamer2.IsStreaming && !MainWindow.IsYt2IsoMode) MainWindow.YtStreamer2.PushFrame(audBytes, uyvyBytes);
                    if (MainWindow.FbStreamer.IsStreaming) MainWindow.FbStreamer.PushFrame(audBytes, uyvyBytes);
                    if (MainWindow.LclRecorder.IsRecording)
                    {
                        byte[] recFrame = (RecordCleanFeed && LatestCleanFeedUyvy != null) ? LatestCleanFeedUyvy : uyvyBytes;
                        MainWindow.LclRecorder.PushFrame(audBytes, recFrame);
                    }
                    if (MainWindow.NdiOut.IsRunning)
                    {
                        if (MainWindow.NdiOut.FillKeyAlphaMode)
                        {
                            if (_ndiBgraRing == null)
                            {
                                _ndiBgraRing = new byte[4][];
                                for (int r = 0; r < 4; r++) _ndiBgraRing[r] = new byte[1920 * 1080 * 4];
                            }
                            int idx = (_ndiBgraRingIdx++) & 3;
                            ProgramCompositor.RenderOverlaysBgra1080Copy(_ndiBgraRing[idx]);
                            MainWindow.NdiOut.PushFrame(audBytes, _ndiBgraRing[idx]);
                        }
                        else
                        {
                            byte[] ndiFrame = (NdiCleanFeed && LatestCleanFeedUyvy != null) ? LatestCleanFeedUyvy : uyvyBytes;
                            MainWindow.NdiOut.PushFrame(audBytes, ndiFrame);
                        }
                    }
                    if (MainWindow.OmtOut.IsRunning)
                    {
                        if (MainWindow.OmtOut.FillKeyAlphaMode)
                        {
                            if (_omtBgraRing == null)
                            {
                                _omtBgraRing = new byte[4][];
                                for (int r = 0; r < 4; r++) _omtBgraRing[r] = new byte[1920 * 1080 * 4];
                            }
                            int idx = (_omtBgraRingIdx++) & 3;
                            ProgramCompositor.RenderOverlaysBgra1080Copy(_omtBgraRing[idx]);
                            MainWindow.OmtOut.PushFrame(audBytes, _omtBgraRing[idx]);
                        }
                        else
                        {
                            byte[] omtFrame = (OmtCleanFeed && LatestCleanFeedUyvy != null) ? LatestCleanFeedUyvy : uyvyBytes;
                            MainWindow.OmtOut.PushFrame(audBytes, omtFrame);
                        }
                    }
                    if (MainWindow.SrtOut.IsStreaming) MainWindow.SrtOut.PushFrame(audBytes, uyvyBytes);
                    if (MainWindow.UdpOut.IsStreaming) MainWindow.UdpOut.PushFrame(audBytes, uyvyBytes);
                    if (MainWindow.HlsOut.IsStreaming) MainWindow.HlsOut.PushFrame(audBytes, uyvyBytes);
                }
            }

            if (MainWindow.VirtualCamOut.IsRunning && uyvyBytes != null) MainWindow.VirtualCamOut.PushFrame(uyvyBytes);
            if (MainWindow.SpoutOut.IsRunning && uyvyBytes != null) MainWindow.SpoutOut.PushFrame(uyvyBytes);
            if (FrameServerOut.IsRunning)
            {
                if (FrameServerOut.FillKeyAlphaMode)
                {
                    _fsBgraScratch ??= new byte[1920 * 1080 * 4];
                    ProgramCompositor.RenderOverlaysBgra1080Copy(_fsBgraScratch);
                    FrameServerOut.PushBgraFrame(_fsBgraScratch);
                }
                else if (uyvyBytes != null)
                {
                    byte[] fsFrame = (FrameServerCleanFeed && LatestCleanFeedUyvy != null) ? LatestCleanFeedUyvy : uyvyBytes;
                    FrameServerOut.PushUyvyFrame(fsFrame);
                }
            }
            if (DeckLinkAuxOutputManager.HasAnyRunning() && uyvyBytes != null)
                DeckLinkAuxOutputManager.PushProgramTick(uyvyBytes, modifiedAudioBuffer, audioSampleCount);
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
                        if (_fullscreenUyvyScratch == null || _fullscreenUyvyScratch.Length != uyvyBytes.Length)
                            _fullscreenUyvyScratch = new byte[uyvyBytes.Length];
                        Buffer.BlockCopy(uyvyBytes, 0, _fullscreenUyvyScratch, 0, uyvyBytes.Length);

                        System.Threading.Tasks.Task.Run(() =>
                        {
                            try
                            {
                                if (MainWindow._fullscreenBgraBuffer == null || MainWindow._fullscreenBgraBuffer.Length != 1920 * 1080 * 4)
                                    MainWindow._fullscreenBgraBuffer = new byte[1920 * 1080 * 4];

                                SourceManager.ConvertUyvy1080ToBgra1080(_fullscreenUyvyScratch, MainWindow._fullscreenBgraBuffer);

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
                        });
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

