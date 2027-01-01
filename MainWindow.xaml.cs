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
    public partial class MainWindow : Window
    {
        public static System.Collections.ObjectModel.ObservableCollection<DeckLinkInputViewModel> DynamicInputs { get; } = new();
        public static System.Collections.ObjectModel.ObservableCollection<ScreenInputViewModel> DynamicScreens { get; } = new();
        public static System.Collections.ObjectModel.ObservableCollection<WebcamInputViewModel> DynamicWebcams { get; } = new();
        public System.Collections.ObjectModel.ObservableCollection<InputSelectionViewModel> InputSelectors { get; } = new();

        public static void SetActiveSource(int type, string name, DeckLinkDevice device)
        {
            var window = (MainWindow)Application.Current.MainWindow;
            if (type == 0 && (device == null || !device.HasValidSignal))
            {
                window.WarnSourceUnavailable(name, "No Signal");
                return;
            }
            if (window.HandlePvwCueIfEnabled(type, name, device: device))
                return;
            if (window._activeSourceType != type || window._activeInput != device)
            {
                BeginMixIfEnabled();
            }
            window._activeSourceType = type;
            ActiveSourceType = type;
            window._activeInput = device;
            window._activeScreen = null;
            window._activeWebcam = null;
            ActiveInputName = name;
            window.UpdateProgramSourceFlags();
            
            if (device != null || type != 0)
                Log($"Switched to {name}");
            else
            {
                Log($"Switched to {name} (None)");
                window.ClearPgmPreview();
            }
        }


        private DeckLinkDevice _activeInput;
        private DeckLinkDevice _activeOutput;
        

        internal System.Windows.Media.Imaging.WriteableBitmap _bmpOutput;
        private System.Windows.Media.Imaging.WriteableBitmap _bmpColorBars;
        private System.Windows.Media.Imaging.WriteableBitmap _bmpMatte;
        private System.Windows.Media.Imaging.WriteableBitmap _bmpMedia;
        private System.Windows.Media.Imaging.WriteableBitmap _bmpYouTube;
        private System.Windows.Media.Imaging.WriteableBitmap _bmpSrt;
        private System.Windows.Media.Imaging.WriteableBitmap _bmpNdi;
        private NdiSource _ndiSource = new NdiSource();
        public static float NdiAudioLevel = 1.0f;
        public static AudioState StateNdi = AudioState.AFV;
        internal static byte[]? LatestNdiUyvy = new byte[1920 * 1080 * 2];

        private System.Windows.Media.Imaging.WriteableBitmap _bmpSpout2;
        private Spout2Source _spout2Source = new Spout2Source();
        internal static byte[]? LatestSpout2Uyvy = new byte[1920 * 1080 * 2];

        private System.Windows.Media.Imaging.WriteableBitmap _bmpOmt;
        private OmtSource _omtSource = new OmtSource();
        public static float OmtAudioLevel = 1.0f;
        public static AudioState StateOmt = AudioState.AFV;
        internal static byte[]? LatestOmtUyvy = new byte[1920 * 1080 * 2];
        private System.Windows.Media.Imaging.WriteableBitmap _bmpHtmlSource;
        private System.Windows.Media.Imaging.WriteableBitmap _bmpHtmlOverlay;
        private System.Windows.Media.Imaging.WriteableBitmap _bmpNdiOverlay;
        private System.Windows.Media.Imaging.WriteableBitmap _bmpOmtOverlay;
        private System.Windows.Media.Imaging.WriteableBitmap _bmpFsOverlay;
        internal System.Windows.Media.Imaging.WriteableBitmap _bmpComposite;
        private NdiOverlaySource _ndiOverlaySource = new NdiOverlaySource();
        public static volatile bool IsNdiOverlayEnabled = false;
        internal static volatile PreparedHtmlOverlayFrame? CurrentNdiOverlay = null;
        public static double NdiOverlayOpacityPercent = 100.0;
        private OmtOverlaySource _omtOverlaySource = new OmtOverlaySource();
        public static volatile bool IsOmtOverlayEnabled = false;
        internal static volatile PreparedHtmlOverlayFrame? CurrentOmtOverlay = null;
        public static double OmtOverlayOpacityPercent = 100.0;
        private FrameServerOverlaySource _fsOverlaySource = new FrameServerOverlaySource();
        public static volatile bool IsFsOverlayEnabled = false;
        internal static volatile PreparedHtmlOverlayFrame? CurrentFsOverlay = null;
        public static double FsOverlayOpacityPercent = 100.0;
        private ScreenInputViewModel? _activeScreen;
        private WebcamInputViewModel? _activeWebcam;
        private SystemAudioSource _systemAudioSource = new();
        public static float SystemAudioLevel = 1.0f;
        public static AudioState StateSystemAudio = AudioState.AFV;
        private FullscreenPreviewWindow? _fullscreenWindow;
        public static volatile bool IsFullscreenPreviewActive = false;
        internal static System.Windows.Media.Imaging.WriteableBitmap? _bmpFullscreenOutput;
        internal static System.Windows.Media.Imaging.WriteableBitmap? FullscreenBitmap => _bmpFullscreenOutput;
        internal static byte[]? _fullscreenBgraBuffer;
        internal static int _fullscreenFramePending = 0;
        
        private VlcMediaSource _mediaSource;
        private YouTubeSource _youtubeSource;
        private SrtSource _srtSource;
        private HtmlBrowserSource _htmlSource;
        private HtmlBrowserSource _htmlOverlaySource;
        public static float YouTubeAudioLevel = 1.0f;
        public static float SrtAudioLevel = 1.0f;
        public static AudioState StateYouTube = AudioState.AFV;
        public static AudioState StateSrt = AudioState.AFV;
        public static AudioState StateHtml = AudioState.AFV;
        private WebRemoteServer? _webRemoteServer;
        private VoiceCommandController? _voiceController;
        private long _lastWebRemoteFrameTick = 0;
        private string _pendingRestoreSourceId = "";
        private System.Collections.Generic.List<LocalAudioInput> _activeMics = new();
        private LocalAudioInput? _mainMicInput;
        private CancellationTokenSource? _syntheticCts;
        public static YouTubeStreamer YtStreamer => OutputManager.YtStreamer;
        public static YouTubeStreamer YtStreamer2 => OutputManager.YtStreamer2;
        public static YouTubeStreamer FbStreamer => OutputManager.FbStreamer;
        public static LocalRecorder LclRecorder => OutputManager.LclRecorder;
        public static LocalRecorder IsoRecorder => OutputManager.IsoRecorder;
        public static volatile string IsoRecordingSourceKey = "Input 1";
        public static volatile string IsoRecordingAudioKey = "Follow Video Source";
        public static volatile string Yt2SourceKey = "PGM";
        public static volatile string Yt2AudioKey = "Follow Video Source";
        public static bool IsYt2IsoMode => !string.Equals(Yt2SourceKey, "PGM", StringComparison.OrdinalIgnoreCase);
        public static NdiSender NdiOut => OutputManager.NdiOut;
        public static VirtualCamSender VirtualCamOut => OutputManager.VirtualCamOut;
        public static Spout2Sender SpoutOut => OutputManager.SpoutOut;
        public static OmtSender OmtOut => OutputManager.OmtOut;
        public static FrameServerSender FrameServerOut => OutputManager.FrameServerOut;
        public static UdpMulticastStreamer UdpOut => OutputManager.UdpOut;
        public static HlsBrowserStreamer HlsOut => OutputManager.HlsOut;
        public static InstantReplayEngine ReplayEngine => OutputManager.ReplayEngine;
        public static AudioVisualizerEngine VisualizerEngine = new AudioVisualizerEngine();
        public static TelestratorEngine Telestrator = new TelestratorEngine();
        public static SoundboardEngine Soundboard = new SoundboardEngine();
        public static volatile string ReplaySourceKey = "Input 1";
        public static SrtStreamer SrtOut => OutputManager.SrtOut;
        
        // Latest PGM frame (BGRA 1920x1080 or 480x270) — updated by all PGM sources, read by streaming loop
        internal static byte[]? _latestPgmFrame = null;
        internal static long _lastMediaFrameTick = 0;
        internal static byte[]? LatestYouTubeUyvy = new byte[1920 * 1080 * 2];
        internal static byte[]? LatestSrtUyvy = new byte[1920 * 1080 * 2];
        internal static byte[]? LatestHtmlSourceUyvy = new byte[1920 * 1080 * 2];
        internal static byte[]? LatestReplayUyvy = new byte[1920 * 1080 * 2];
        internal static readonly ParallelOptions Parallel4 = new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) };
        internal static readonly object _pgmLock = new object();
        private static CancellationTokenSource? _streamLoopCts;

        internal sealed class PreparedLogoOverlay
        {
            public int Width { get; init; }
            public int Height { get; init; }
            public byte[] Y { get; init; } = Array.Empty<byte>();
            public byte[] U { get; init; } = Array.Empty<byte>();
            public byte[] V { get; init; } = Array.Empty<byte>();
            public byte[] A { get; init; } = Array.Empty<byte>();
        }

        private string _logoFilePath = "";
        private System.Drawing.Bitmap? _rawLogoBitmap = null;
        private System.Drawing.Bitmap[]? _rawLogoSequence = null;
        private System.Windows.Media.Imaging.BitmapSource? _logoPreviewImageSource = null;
        private System.Windows.Media.Imaging.BitmapSource[]? _logoPreviewSequence = null;
        private System.Windows.Threading.DispatcherTimer? _logoPreviewTimer = null;
        private bool _isUpdatingLogoUi = false;
        private bool _isLoadingSettings = true;

        public static volatile bool IsLogoOverlayEnabled = false;
        internal static volatile PreparedLogoOverlay? CurrentLogoOverlay = null;
        internal static volatile PreparedLogoOverlay[]? CurrentLogoSequence = null;
        public static volatile int LogoSequenceFps = 25;
        internal static long LogoSequenceStartMs = Environment.TickCount64;
        public static double LogoSizePercent = 15.0;
        public static double LogoOpacityPercent = 100.0;
        public static double LogoXPercent = 96.0;
        public static double LogoYPercent = 4.0;

        public static volatile bool IsHtmlOverlayEnabled = false;
        internal static volatile PreparedHtmlOverlayFrame? CurrentHtmlOverlay = null;
        public static double HtmlOverlayOpacityPercent = 100.0;


        private static string _logFilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "decklinkswitcher_log.txt");

        private System.Windows.Threading.DispatcherTimer _seekTimer;
        private bool _isDraggingSeek = false;
        private System.Diagnostics.PerformanceCounter _cpuCounter;

        private System.Windows.Point _dragStartPoint;
        private FrameworkElement? _potentialDragTile;
        private FrameworkElement? _draggedTile;
        private bool _isDragging = false;
        private System.Windows.Threading.DispatcherTimer _autoScrollTimer;
        private double _scrollDelta = 0;

        public MainWindow()
        {
            Log("=========================================");
            Log("Application Started");
            try
            {
                InitializeComponent();
                try
                {
                    string exeName = System.IO.Path.GetFileName(Environment.ProcessPath ?? System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName ?? "DecklinkSwitcher.exe");
                    this.Title = exeName;
                }
                catch { }
                ((App)Application.Current).SetTheme(true);
                Task.Run(() => 
                {
                    try
                    {
                        var counter = new System.Diagnostics.PerformanceCounter("Processor", "% Processor Time", "_Total");
                        counter.NextValue();
                        _cpuCounter = counter;
                    }
                    catch (Exception ex)
                    {
                        Log("PerformanceCounter init error: " + ex.ToString());
                    }
                });
            }
            catch (Exception ex)
            {
                Log("InitializeComponent error: " + ex.ToString());
            }
            
            _bmpColorBars = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            _bmpMatte = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            _bmpMedia = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            _bmpYouTube = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            _bmpSrt = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            _bmpHtmlSource = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            _bmpHtmlOverlay = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            _bmpNdiOverlay = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            _bmpOmtOverlay = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            _bmpFsOverlay = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            _bmpComposite = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            PreviewColorBars.Source = _bmpColorBars;
            PreviewMatte.Source = _bmpMatte;
            PreviewMedia.Source = _bmpMedia;
            PreviewYouTube.Source = _bmpYouTube;
            PreviewSrt.Source = _bmpSrt;
            if (PreviewComposite != null) PreviewComposite.Source = _bmpComposite;
            _bmpNdi = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            PreviewNdi.Source = _bmpNdi;
            SetupNdiSource();
            _bmpSpout2 = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            PreviewSpout2.Source = _bmpSpout2;
            SetupSpout2Source();
            _bmpOmt = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            PreviewOmt.Source = _bmpOmt;
            SetupOmtSource();
            Loaded += async (s, e) => { try { await RefreshNdiSourcesAsync(); await RefreshNdiOverlaySourcesAsync(); await RefreshSpout2SourcesAsync(); await RefreshOmtSourcesAsync(); await RefreshOmtOverlaySourcesAsync(); } catch { } };
            PreviewHtmlSource.Source = _bmpHtmlSource;
            PreviewHtmlOverlay.Source = _bmpHtmlOverlay;
            if (PreviewHtmlOverlayDedicated != null) PreviewHtmlOverlayDedicated.Source = _bmpHtmlOverlay;
            if (PreviewNdiOverlay != null) PreviewNdiOverlay.Source = _bmpNdiOverlay;
            if (PreviewNdiOverlayDedicated != null) PreviewNdiOverlayDedicated.Source = _bmpNdiOverlay;
            SetupNdiOverlaySource();
            if (PreviewOmtOverlay != null) PreviewOmtOverlay.Source = _bmpOmtOverlay;
            if (PreviewOmtOverlayDedicated != null) PreviewOmtOverlayDedicated.Source = _bmpOmtOverlay;
            SetupOmtOverlaySource();
            if (PreviewFsOverlay != null) PreviewFsOverlay.Source = _bmpFsOverlay;
            if (PreviewFsOverlayDedicated != null) PreviewFsOverlayDedicated.Source = _bmpFsOverlay;
            SetupFsOverlaySource();
            
            try
            {
                _mediaSource = new VlcMediaSource();
                _mediaSource.OnMediaEnded += HandleMediaEnded;
                _mediaSource.OnVideoAndAudioArrived = (vBuf, w, h, rb, aBuf, aCount) => {
                    if (vBuf != IntPtr.Zero && (_activeSourceType == 3 || IsSourceUsedInComposite("Media")))
                    {
                        var compBuf = LatestMediaCompositeUyvy ??= new byte[1920 * 1080 * 2];
                        lock (_pgmLock)
                        {
                            unsafe
                            {
                                fixed (byte* dst = compBuf)
                                {
                                    if (w == 1920 && h == 1080 && rb == 1920 * 2)
                                        Buffer.MemoryCopy((void*)vBuf, dst, 1920 * 1080 * 2, 1920 * 1080 * 2);
                                    else
                                        DeckLinkDevice.ScaleUyvyTo1080Uyvy((byte*)vBuf, w, h, rb, dst, 1920 * 2);
                                }
                            }
                        }
                    }
                    if (_activeSourceType == 3)
                    {
                        Interlocked.Exchange(ref _lastMediaFrameTick, Environment.TickCount64);
                    }
                };
                _mediaSource.OnPreviewBufferUpdated = (buf) => {
                    Application.Current.Dispatcher.BeginInvoke(() => {
                        _bmpMedia.WritePixels(new System.Windows.Int32Rect(0, 0, 480, 270), ColorGradeEngine.ApplyToBgra480OrOriginal("Media", buf), 480 * 4, 0);
                        if (_activeSourceType == 3)
                        {
                            WritePgmPreviewFrame(buf);
                            
                        }
                    });
                };
                _mediaSource.OnAudioLevelArrived = (l, r) => {
                    Application.Current.Dispatcher.BeginInvoke(() => {
                        double mediaL = l * _mediaSource.AudioLevel;
                        double mediaR = r * _mediaSource.AudioLevel;
                        AudioBarMediaL.Value = mediaL; AudioBarMediaR.Value = mediaR;
                        if (_activeSourceType == 3) 
                        { 
                            AudioOutputL.Value = mediaL * PgmAudioLevel; 
                            AudioOutputR.Value = mediaR * PgmAudioLevel; 
                        }
                    });
                };
            }
            catch (Exception ex)
            {
            }

            try
            {
                _youtubeSource = new YouTubeSource();
                _youtubeSource.OnPreviewBufferUpdated = (buf) => {
                    Application.Current.Dispatcher.BeginInvoke(() => {
                        _bmpYouTube.WritePixels(new System.Windows.Int32Rect(0, 0, 480, 270), ColorGradeEngine.ApplyToBgra480OrOriginal("YouTube", buf), 480 * 4, 0);
                        if (_activeSourceType == 6)
                        {
                            WritePgmPreviewFrame(buf);
                        }
                    });
                };
                _youtubeSource.OnAudioLevelArrived = (l, r) => {
                    Application.Current.Dispatcher.BeginInvoke(() => {
                        double ytL = l * _youtubeSource.AudioLevel;
                        double ytR = r * _youtubeSource.AudioLevel;
                        AudioBarYTL.Value = ytL; AudioBarYTR.Value = ytR;
                        if (_activeSourceType == 6)
                        {
                            AudioOutputL.Value = ytL * PgmAudioLevel;
                            AudioOutputR.Value = ytR * PgmAudioLevel;
                        }
                    });
                };
                _youtubeSource.OnStatusChanged = (status, isLive, isError) => {
                    Application.Current.Dispatcher.BeginInvoke(() => {
                        TxtYouTubeStatus.Text = status;
                        if (isError)
                        {
                            TxtYouTubeStatus.Foreground = System.Windows.Media.Brushes.IndianRed;
                            TxtYouTubeStatusIcon.Foreground = System.Windows.Media.Brushes.IndianRed;
                            PnlYouTubeStatusOverlay.Visibility = Visibility.Visible;
                            BtnConnectYouTube.IsEnabled = true;
                            BtnDisconnectYouTube.IsEnabled = false;
                        }
                        else if (isLive)
                        {
                            TxtYouTubeStatus.Foreground = System.Windows.Media.Brushes.LimeGreen;
                            TxtYouTubeStatusIcon.Foreground = System.Windows.Media.Brushes.LimeGreen;
                            PnlYouTubeStatusOverlay.Visibility = Visibility.Collapsed;
                            BtnConnectYouTube.IsEnabled = false;
                            BtnDisconnectYouTube.IsEnabled = true;
                        }
                        else
                        {
                            TxtYouTubeStatus.Foreground = (System.Windows.Media.Brush)FindResource("TextDim");
                            TxtYouTubeStatusIcon.Foreground = System.Windows.Media.Brushes.Red;
                            PnlYouTubeStatusOverlay.Visibility = Visibility.Visible;
                            BtnConnectYouTube.IsEnabled = true;
                            BtnDisconnectYouTube.IsEnabled = false;
                        }
                    });
                };
            }
            catch (Exception ex)
            {
            }

            try
            {
                _srtSource = new SrtSource();
                _srtSource.OnPreviewBufferUpdated = (buf) => {
                    Application.Current.Dispatcher.BeginInvoke(() => {
                        _bmpSrt.WritePixels(new System.Windows.Int32Rect(0, 0, 480, 270), ColorGradeEngine.ApplyToBgra480OrOriginal("SRT", buf), 480 * 4, 0);
                        if (_activeSourceType == 11)
                        {
                            WritePgmPreviewFrame(buf);
                        }
                    });
                };
                _srtSource.OnUyvy1080Frame = (ptr, len) => {
                    lock (_pgmLock)
                    {
                        if (LatestSrtUyvy == null || LatestSrtUyvy.Length != 1920 * 1080 * 2)
                            LatestSrtUyvy = new byte[1920 * 1080 * 2];
                        System.Runtime.InteropServices.Marshal.Copy(ptr, LatestSrtUyvy, 0, Math.Min(len, LatestSrtUyvy.Length));
                    }
                };
                _srtSource.OnAudioLevelArrived = (l, r) => {
                    Application.Current.Dispatcher.BeginInvoke(() => {
                        double srtL = l * _srtSource.AudioLevel;
                        double srtR = r * _srtSource.AudioLevel;
                        AudioBarSrtL.Value = srtL; AudioBarSrtR.Value = srtR;
                        if (_activeSourceType == 11)
                        {
                            AudioOutputL.Value = srtL * PgmAudioLevel;
                            AudioOutputR.Value = srtR * PgmAudioLevel;
                        }
                    });
                };
                _srtSource.OnStatusChanged = (status, isLive, isError) => {
                    Application.Current.Dispatcher.BeginInvoke(() => {
                        TxtSrtStatus.Text = status;
                        if (isError)
                        {
                            TxtSrtStatus.Foreground = System.Windows.Media.Brushes.IndianRed;
                            TxtSrtStatusIcon.Foreground = System.Windows.Media.Brushes.IndianRed;
                            PnlSrtStatusOverlay.Visibility = Visibility.Visible;
                            BtnConnectSrt.IsEnabled = true;
                            BtnDisconnectSrt.IsEnabled = false;
                        }
                        else if (isLive)
                        {
                            TxtSrtStatus.Foreground = System.Windows.Media.Brushes.LimeGreen;
                            TxtSrtStatusIcon.Foreground = System.Windows.Media.Brushes.LimeGreen;
                            PnlSrtStatusOverlay.Visibility = Visibility.Collapsed;
                            BtnConnectSrt.IsEnabled = false;
                            BtnDisconnectSrt.IsEnabled = true;
                        }
                        else
                        {
                            TxtSrtStatus.Foreground = (System.Windows.Media.Brush)FindResource("TextDim");
                            TxtSrtStatusIcon.Foreground = System.Windows.Media.Color.FromRgb(56, 189, 248) is var c ? new System.Windows.Media.SolidColorBrush(c) : System.Windows.Media.Brushes.DeepSkyBlue;
                            PnlSrtStatusOverlay.Visibility = Visibility.Visible;
                            BtnConnectSrt.IsEnabled = true;
                            BtnDisconnectSrt.IsEnabled = false;
                        }
                    });
                };
            }
            catch { }

            try
            {
                _htmlSource = new HtmlBrowserSource(false, "Source");
                _htmlSource.OnPreviewBufferUpdated = (buf) => {
                    Application.Current.Dispatcher.BeginInvoke(() => {
                        _bmpHtmlSource.WritePixels(new System.Windows.Int32Rect(0, 0, 480, 270), ColorGradeEngine.ApplyToBgra480OrOriginal("HTML", buf), 480 * 4, 0);
                        if (_activeSourceType == 7)
                        {
                            WritePgmPreviewFrame(buf);
                        }
                    });
                };
                _htmlSource.OnStatusChanged = (status, isLive, isError) => {
                    Application.Current.Dispatcher.BeginInvoke(() => {
                        TxtHtmlStatus.Text = status;
                        if (isError)
                        {
                            TxtHtmlStatus.Foreground = System.Windows.Media.Brushes.IndianRed;
                            PnlHtmlStatusOverlay.Visibility = Visibility.Visible;
                            BtnConnectHtmlSource.IsEnabled = true;
                            BtnDisconnectHtmlSource.IsEnabled = false;
                        }
                        else if (isLive)
                        {
                            TxtHtmlStatus.Foreground = System.Windows.Media.Brushes.LimeGreen;
                            PnlHtmlStatusOverlay.Visibility = Visibility.Collapsed;
                            BtnConnectHtmlSource.IsEnabled = true;
                            BtnDisconnectHtmlSource.IsEnabled = true;
                            UpdateHtmlSourceMuteState();
                        }
                        else
                        {
                            TxtHtmlStatus.Foreground = (System.Windows.Media.Brush)FindResource("TextDim");
                            PnlHtmlStatusOverlay.Visibility = Visibility.Visible;
                            BtnConnectHtmlSource.IsEnabled = true;
                            BtnDisconnectHtmlSource.IsEnabled = _htmlSource.IsRunning;
                        }
                    });
                };

                _htmlOverlaySource = new HtmlBrowserSource(true, "Overlay");
                _htmlOverlaySource.OnOverlayFrameUpdated = (frame) => {
                    CurrentHtmlOverlay = frame;
                };
                _htmlOverlaySource.OnPreviewBufferUpdated = (buf) => {
                    Application.Current.Dispatcher.BeginInvoke(() => {
                        _bmpHtmlOverlay.WritePixels(new System.Windows.Int32Rect(0, 0, 480, 270), buf, 480 * 4, 0);
                        if (TxtHtmlOverlayPreviewPlaceholder != null && TxtHtmlOverlayPreviewPlaceholder.Visibility != Visibility.Collapsed)
                            TxtHtmlOverlayPreviewPlaceholder.Visibility = Visibility.Collapsed;
                    });
                };
                _htmlOverlaySource.OnStatusChanged = (status, isLive, isError) => {
                    Application.Current.Dispatcher.BeginInvoke(() => {
                        if (TxtHtmlOverlayStatus != null)
                        {
                            TxtHtmlOverlayStatus.Text = "Status: " + status;
                            TxtHtmlOverlayStatus.Foreground = isError
                                ? System.Windows.Media.Brushes.IndianRed
                                : (isLive ? System.Windows.Media.Brushes.LimeGreen : (System.Windows.Media.Brush)FindResource("TextDim"));
                        }
                        if (!isLive && TxtHtmlOverlayPreviewPlaceholder != null)
                            TxtHtmlOverlayPreviewPlaceholder.Visibility = Visibility.Visible;
                    });
                };
            }
            catch (Exception ex)
            {
            }

            SystemAudioPlayer.Init();

            _seekTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _seekTimer.Tick += SeekTimer_Tick;
            _seekTimer.Start();

            SwitcherScrollViewer.PreviewMouseLeftButtonDown += SwitcherPanel_PreviewMouseLeftButtonDown;
            SwitcherScrollViewer.PreviewMouseMove += SwitcherPanel_PreviewMouseMove;
            SwitcherScrollViewer.PreviewMouseLeftButtonUp += SwitcherPanel_PreviewMouseLeftButtonUp;

            SwitcherPanel.DragOver += SwitcherPanel_DragOver;
            SwitcherPanel.Drop += SwitcherPanel_Drop;
            SwitcherPanel.GiveFeedback += SwitcherPanel_GiveFeedback;

            SwitcherScrollViewer.DragOver += SwitcherPanel_DragOver;
            SwitcherScrollViewer.Drop += SwitcherPanel_Drop;

            _autoScrollTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            _autoScrollTimer.Tick += AutoScrollTimer_Tick;

            this.Loaded += MainWindow_Loaded;
            this.Closing += MainWindow_Closing;
            InitPopupWindowManager();
        }

        private static bool _popupManagerInitialized;

        private void InitPopupWindowManager()
        {
            if (_popupManagerInitialized) return;
            _popupManagerInitialized = true;

            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) =>
            {
                if (s is not Window win || win == this) return;
                if (win is SplashWindow || win is FullscreenPreviewWindow || win is ScreenRegionPickerWindow) return;

                // Keep modal dialogs owned; detach modeless tool/editor popups so each gets its own taskbar entry
                // and can be individually minimized/restored without fighting MainWindow Z-order.
                if (!System.Windows.Interop.ComponentDispatcher.IsThreadModal && win.Owner == this)
                {
                    try
                    {
                        win.Owner = null;
                        win.ShowInTaskbar = true;
                        if (win.Icon == null && this.Icon != null) win.Icon = this.Icon;
                    }
                    catch { }
                }

                win.Closed -= OnPopupWindowChanged;
                win.Closed += OnPopupWindowChanged;
                win.StateChanged -= OnPopupWindowChanged;
                win.StateChanged += OnPopupWindowChanged;
                UpdateOpenWindowsBadge();
            }));
        }

        private void OnPopupWindowChanged(object? sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(UpdateOpenWindowsBadge);
        }

        internal static void BringWindowToFront(Window? win)
        {
            if (win == null || !win.IsLoaded) return;
            if (win.WindowState == WindowState.Minimized)
                win.WindowState = WindowState.Normal;
            if (!win.IsVisible)
                win.Show();
            win.Activate();
            bool prevTop = win.Topmost;
            win.Topmost = true;
            win.Topmost = prevTop;
            win.Focus();
        }

        private System.Collections.Generic.List<Window> GetOpenPopupWindows()
        {
            var list = new System.Collections.Generic.List<Window>();
            if (Application.Current == null) return list;
            foreach (Window w in Application.Current.Windows)
            {
                if (w == this || w is SplashWindow || w is ScreenRegionPickerWindow) continue;
                if (!w.IsLoaded) continue;
                list.Add(w);
            }
            return list;
        }

        private void UpdateOpenWindowsBadge()
        {
            if (BtnOpenWindowsMenu == null) return;
            var popups = GetOpenPopupWindows();
            int minCount = popups.Count(w => w.WindowState == WindowState.Minimized);
            BtnOpenWindowsMenu.Content = popups.Count > 0
                ? (minCount > 0 ? $"🪟 Windows ({popups.Count} • {minCount} min)" : $"🪟 Windows ({popups.Count})")
                : "🪟 Windows";
        }

        private void BtnOpenWindowsMenu_Click(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu
            {
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 28, 42)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 77, 112))
            };

            var popups = GetOpenPopupWindows();
            if (popups.Count == 0)
            {
                menu.Items.Add(new MenuItem { Header = "(No popup windows open)", IsEnabled = false });
            }
            else
            {
                foreach (var w in popups)
                {
                    var target = w;
                    string stateTag = target.WindowState == WindowState.Minimized ? "  [Minimized]" : "";
                    string title = string.IsNullOrWhiteSpace(target.Title) ? target.GetType().Name : target.Title;
                    var item = new MenuItem { Header = $"{title}{stateTag}" };
                    item.Click += (_, __) => BringWindowToFront(target);
                    menu.Items.Add(item);
                }

                menu.Items.Add(new Separator());

                var miRestoreAll = new MenuItem { Header = "⬆ Restore All Popups" };
                miRestoreAll.Click += (_, __) =>
                {
                    foreach (var w in GetOpenPopupWindows()) BringWindowToFront(w);
                    UpdateOpenWindowsBadge();
                };
                menu.Items.Add(miRestoreAll);

                var miMinAll = new MenuItem { Header = "⬇ Minimize All Popups" };
                miMinAll.Click += (_, __) =>
                {
                    foreach (var w in GetOpenPopupWindows()) w.WindowState = WindowState.Minimized;
                    UpdateOpenWindowsBadge();
                };
                menu.Items.Add(miMinAll);

                var miCloseAll = new MenuItem { Header = "✕ Close All Popups" };
                miCloseAll.Click += (_, __) =>
                {
                    foreach (var w in GetOpenPopupWindows()) { try { w.Close(); } catch { } }
                    UpdateOpenWindowsBadge();
                };
                menu.Items.Add(miCloseAll);
            }

            menu.PlacementTarget = BtnOpenWindowsMenu;
            menu.IsOpen = true;
        }

        public void SaveCurrentSettings()
        {
            if (_isLoadingSettings) return;
            try
            {
                var settings = AppSettings.Load();
                
                // Safe dispatch in case called from non-UI thread
                Application.Current.Dispatcher.Invoke(() =>
                {
                    if (this.WindowState == System.Windows.WindowState.Maximized)
                    {
                        var rb = this.RestoreBounds;
                        if (!rb.IsEmpty && double.IsFinite(rb.Width) && double.IsFinite(rb.Height) && rb.Width > 0 && rb.Height > 0)
                        {
                            settings.WindowWidth = rb.Width;
                            settings.WindowHeight = rb.Height;
                        }
                        if (!rb.IsEmpty && double.IsFinite(rb.Left) && double.IsFinite(rb.Top))
                        {
                            settings.WindowLeft = rb.Left;
                            settings.WindowTop = rb.Top;
                        }
                        settings.WindowMaximized = true;
                    }
                    else
                    {
                        if (double.IsFinite(this.Width) && this.Width > 0) settings.WindowWidth = this.Width;
                        if (double.IsFinite(this.Height) && this.Height > 0) settings.WindowHeight = this.Height;
                        if (double.IsFinite(this.Left)) settings.WindowLeft = this.Left;
                        if (double.IsFinite(this.Top)) settings.WindowTop = this.Top;
                        settings.WindowMaximized = false;
                    }
                    if (CmbOutput.SelectedItem is DeckLinkDeviceInfo dout) settings.OutputDevice = dout.DisplayName;
                    if (CmbOutputFormat?.SelectedItem is string outFmt) settings.OutputVideoFormat = outFmt;
                    if (CmbAux1Device?.SelectedItem is DeckLinkDeviceInfo a1d) settings.Aux1Device = a1d.DisplayName;
                    if (CmbAux1Format?.SelectedItem is string a1f) settings.Aux1Format = a1f;
                    if (CmbAux1Source?.SelectedItem is string a1s) settings.Aux1Source = a1s;
                    if (CmbAux2Device?.SelectedItem is DeckLinkDeviceInfo a2d) settings.Aux2Device = a2d.DisplayName;
                    if (CmbAux2Format?.SelectedItem is string a2f) settings.Aux2Format = a2f;
                    if (CmbAux2Source?.SelectedItem is string a2s) settings.Aux2Source = a2s;
                    foreach (var selector in InputSelectors)
                    {
                        if (selector.SelectedDevice != null)
                            settings.InputDevices[selector.Label] = selector.SelectedDevice.DisplayName;
                        else
                            settings.InputDevices[selector.Label] = "";

                        settings.InputVideoFormats[selector.Label] = selector.SelectedFormat;
                    }
                    
                    settings.AudioLevelPgm = SldPgmAudio.Value;
                    AudioDspManager.SaveToSettings(settings);
                    settings.AudioLevelColorBars = SldColorBarsAudio.Value;
                    settings.AudioLevelMedia = SldMediaAudio.Value;
                    settings.MatteColorHex = $"#{MatteR:X2}{MatteG:X2}{MatteB:X2}";
                    settings.SystemAudioMonitorEnabled = ChkSystemAudioOut.IsChecked == true;
                    if (ChkNumericShortcuts != null)
                        settings.NumericShortcutsEnabled = ChkNumericShortcuts.IsChecked == true;
                    if (ChkPvwMode != null)
                        settings.PvwBusModeEnabled = ChkPvwMode.IsChecked == true;
                    settings.LoopMediaEnabled = ChkLoopMedia.IsChecked == true;
                    
                    settings.AudioStateColorBars = (AudioState)CmbAudioStateColorBars.SelectedIndex;
                    settings.AudioStateMedia = (AudioState)CmbAudioStateMedia.SelectedIndex;
                    if (CmbAudioStateYouTube != null && CmbAudioStateYouTube.SelectedIndex >= 0)
                        settings.AudioStateYouTube = (AudioState)CmbAudioStateYouTube.SelectedIndex;
                    if (SldYouTubeAudio != null) settings.AudioLevelYouTube = SldYouTubeAudio.Value;
                    if (CmbAudioStateSrt != null && CmbAudioStateSrt.SelectedIndex >= 0)
                        settings.AudioStateSrt = (AudioState)CmbAudioStateSrt.SelectedIndex;
                    if (SldSrtAudio != null) settings.AudioLevelSrt = SldSrtAudio.Value;
                    if (SldNdiAudio != null) settings.AudioLevelNdi = SldNdiAudio.Value;
                    if (CmbAudioStateNdi != null && CmbAudioStateNdi.SelectedIndex >= 0)
                        settings.AudioStateNdi = (AudioState)CmbAudioStateNdi.SelectedIndex;
                    settings.NdiSourceName = (CmbNdiSources?.SelectedItem as NdiSourceInfo)?.Name ?? _pendingNdiSourceName ?? settings.NdiSourceName;
                    if (ChkInvertDeckLinkR != null) settings.InvertDeckLinkRightChannel = ChkInvertDeckLinkR.IsChecked == true;
                    settings.SelectedTransitionType = ActiveTransitionType;
                    settings.MixTransitionEnabled = IsMixEnabled;
                    settings.StingerSequenceFolder = StingerFolderPath;
                    settings.StingerAudioPath = StingerAudioPath;
                    settings.StingerCutPoint = StingerCutPoint;
                    settings.WipeBorderWidth = WipeBorderWidth;
                    settings.WipeBorderColorHex = $"#{WipeBorderR:X2}{WipeBorderG:X2}{WipeBorderB:X2}";
                    settings.MixDurationSeconds = MixDurationSeconds;
                    settings.CompositeLayers = CompositeLayers;
                    settings.CompositeBackgroundHex = CompositeBackgroundHex;
                    settings.QrUrlText = QrUrlText;
                    settings.QrLabelText = QrLabelText;
                    settings.QrXPercent = QrXPercent;
                    settings.QrYPercent = QrYPercent;
                    settings.QrScalePercent = QrScalePercent;
                    settings.QrOpacityPercent = QrOpacityPercent;
                    settings.LiveBadgeText = LiveBadgeText;
                    settings.LiveShowDot = LiveShowDot;
                    settings.LiveXPercent = LiveXPercent;
                    settings.LiveYPercent = LiveYPercent;
                    settings.LiveScalePercent = LiveScalePercent;
                    settings.LiveOpacityPercent = LiveOpacityPercent;
                    settings.LiveBgColorHex = LiveBgColorHex;
                    settings.LiveTextColorHex = LiveTextColorHex;
                    settings.LocationBandText = LocationBandText;
                    settings.LocationShowPin = LocationShowPin;
                    settings.LocationXPercent = LocationXPercent;
                    settings.LocationYPercent = LocationYPercent;
                    settings.LocationScalePercent = LocationScalePercent;
                    settings.LocationOpacityPercent = LocationOpacityPercent;
                    settings.LocationBgColorHex = LocationBgColorHex;
                    settings.LocationAccentColorHex = LocationAccentColorHex;
                    settings.LocationTextColorHex = LocationTextColorHex;
                    settings.CreditsText = CreditsText;
                    settings.CreditsSpeedPx = CreditsSpeedPx;
                    settings.CreditsFontSize = CreditsFontSize;
                    settings.CreditsWidthPercent = CreditsWidthPercent;
                    settings.CreditsOpacityPercent = CreditsOpacityPercent;
                    settings.CreditsLoop = CreditsLoop;
                    settings.CreditsBgColorHex = CreditsBgColorHex;
                    settings.CreditsTextColorHex = CreditsTextColorHex;
                    settings.CreditsAlignment = CreditsAlignment;
                    settings.CreditsFontFamily = CreditsFontFamily;
                    settings.CreditsTransparentBg = CreditsTransparentBg;
                    settings.SoundboardAutoDuckEnabled = Soundboard.AutoDuckEnabled;
                    settings.SoundboardDuckOnMic = Soundboard.DuckOnMic;
                    settings.SoundboardDuckOnPad = Soundboard.DuckOnPad;
                    settings.SoundboardDuckLevelPercent = Soundboard.DuckTargetLevel * 100.0;
                    settings.SoundboardPads = Soundboard.ExportConfigs();
                    settings.TeleprompterScript = TeleprompterState.ScriptText;
                    settings.TeleprompterSpeedPx = TeleprompterState.SpeedPx;
                    settings.TeleprompterFontSizePx = TeleprompterState.FontSizePx;
                    settings.TeleprompterMirrorH = TeleprompterState.MirrorHorizontal;
                    settings.TeleprompterAlignment = TeleprompterState.TextAlignment;
                    settings.TeleprompterWidthPercent = TeleprompterState.WidthPercent;
                    settings.TeleprompterOpacityPercent = TeleprompterState.OpacityPercent;
                    settings.TeleprompterBgColorHex = TeleprompterState.BgColorHex;
                    settings.TeleprompterTextColorHex = TeleprompterState.TextColorHex;
                    settings.TeleprompterFontFamily = TeleprompterState.FontFamily;
                    settings.TeleprompterTransparentBg = TeleprompterState.TransparentBg;
                    settings.DataSourcePathOrUrl = DataSourcePathOrUrl;
                    settings.DataSourceAutoRefreshSec = DataSourceAutoRefreshSec;
                    settings.CaptionsInputMode = CaptionsInputMode;
                    settings.CaptionsLanguageCulture = CaptionsLanguageCulture;
                    settings.CaptionsTranslateTo = CaptionsTranslateTo;
                    settings.CaptionsBilingual = CaptionsBilingual;
                    settings.CaptionsYPercent = CaptionsYPercent;
                    settings.CaptionsFontSize = CaptionsFontSize;
                    settings.CaptionsOpacityPercent = CaptionsOpacityPercent;
                    settings.CaptionsAutoClearSec = CaptionsAutoClearSec;
                    settings.CaptionsTextColorHex = CaptionsTextColorHex;
                    settings.CaptionsBgColorHex = CaptionsBgColorHex;
                    settings.ReplayMotionFlow = ReplayEngine.MotionFlowInterpolation;
                    settings.SourceColorGrades = ColorGradeEngine.ExportAll();
                    settings.PgmColorGradeAfterDsk = ColorGradeEngine.PgmAfterDsk;
                    settings.ExtraCompositeScenes = new System.Collections.Generic.List<CompositeSceneConfig>();
                    foreach (var sc in _extraCompositeScenes)
                        settings.ExtraCompositeScenes.Add(sc.Config);
                    settings.ExtraSources = new System.Collections.Generic.List<ExtraSourceConfig>();
                    foreach (var extra in GetExtraSourcesSnapshot())
                    {
                        if (extra.Config.Kind == "Media" && extra.MediaSrc != null)
                        {
                            if (!extra.MediaSrc.HasActiveMedia)
                            {
                                extra.Config.MediaPlayState = "Stopped";
                                extra.Config.MediaTimeMs = 0;
                            }
                            else
                            {
                                extra.Config.MediaPlayState = extra.MediaSrc.IsPaused ? "Paused" : "Playing";
                                extra.Config.MediaTimeMs = Math.Max(0, extra.MediaSrc.Time);
                            }
                        }
                        settings.ExtraSources.Add(extra.Config);
                    }
                    if (TxtYouTubeUrl != null) settings.YouTubeSourceUrl = TxtYouTubeUrl.Text.Trim();
                    if (TxtSrtSourceUrl != null) settings.SrtSourceUrl = TxtSrtSourceUrl.Text.Trim();
                    if (CmbSrtSourceMode?.SelectedItem is System.Windows.Controls.ComboBoxItem srtSrcModeItem)
                        settings.SrtSourceMode = srtSrcModeItem.Content?.ToString() ?? "Caller";
                    if (TxtSrtSourceHost != null) settings.SrtSourceHost = TxtSrtSourceHost.Text.Trim();
                    if (TxtSrtSourcePort != null && int.TryParse(TxtSrtSourcePort.Text.Trim(), out int srtSrcPort))
                        settings.SrtSourcePort = srtSrcPort;
                    if (TxtSrtSourceLatency != null && int.TryParse(TxtSrtSourceLatency.Text.Trim(), out int srtSrcLat))
                        settings.SrtSourceLatencyMs = srtSrcLat;
                    if (TxtSrtSourceStreamId != null) settings.SrtSourceStreamId = TxtSrtSourceStreamId.Text.Trim();
                    if (TxtSrtSourcePassphrase != null) settings.SrtSourcePassphrase = TxtSrtSourcePassphrase.Text;
                    if (SldSystemAudio != null) settings.AudioLevelSystemAudio = SldSystemAudio.Value;
                    if (CmbAudioStateSystemAudio != null && CmbAudioStateSystemAudio.SelectedIndex >= 0)
                        settings.AudioStateSystemAudio = (AudioState)CmbAudioStateSystemAudio.SelectedIndex;
                    if (CmbSystemAudioDevice != null && CmbSystemAudioDevice.SelectedItem is RenderDeviceInfo rdi)
                        settings.SelectedSystemAudioDevice = rdi.DeviceId;
                    if (SldMicAudio != null) settings.AudioLevelMic = SldMicAudio.Value;
                    if (CmbAudioStateMic != null && CmbAudioStateMic.SelectedIndex >= 0)
                        settings.AudioStateMic = CmbAudioStateMic.SelectedIndex == 1 ? AudioState.OFF : AudioState.ON;
                    if (CmbMicDevice != null && CmbMicDevice.SelectedItem is MicDeviceInfo mdi)
                        settings.SelectedMicDevice = mdi.DeviceNumber < 0 ? "NONE" : (mdi.DeviceId ?? "");
                    
                    foreach (var input in DynamicInputs)
                    {
                        settings.InputAudioLevels[input.DisplayName] = input.AudioLevel;
                        settings.InputAudioStates[input.DisplayName] = input.State;
                    }

                    settings.MicLevels.Clear();
                    foreach (var kvp in DynamicMicLevels) settings.MicLevels[kvp.Key] = kvp.Value;
                    settings.MicStates.Clear();
                    foreach (var kvp in DynamicMicStates) settings.MicStates[kvp.Key] = kvp.Value;

                    settings.WebcamAudioDevices ??= new System.Collections.Generic.Dictionary<string, string>();
                    for (int i = 0; i < DynamicWebcams.Count; i++)
                    {
                        var cam = DynamicWebcams[i];
                        string key = "Webcam_" + i;
                        settings.MicLevels[key] = cam.AudioLevel;
                        settings.MicStates[key] = cam.State;
                        if (!string.IsNullOrWhiteSpace(cam.DeviceName))
                            settings.WebcamAudioDevices[cam.DeviceName] = cam.SelectedAudioDeviceId;
                    }
                    
                    if (TxtStreamServerUrl != null) settings.YouTubeServerUrl = TxtStreamServerUrl.Text.Trim();
                    settings.YouTubeStreamKey = TxtStreamKey.Text;
                    if (TxtStreamServerUrl2 != null) settings.YouTubeServerUrl2 = TxtStreamServerUrl2.Text.Trim();
                    if (TxtStreamKey2 != null) settings.YouTubeStreamKey2 = TxtStreamKey2.Text.Trim();
                    if (TxtFbServerUrl != null) settings.FacebookServerUrl = TxtFbServerUrl.Text.Trim();
                    if (TxtFbStreamKey != null) settings.FacebookStreamKey = TxtFbStreamKey.Text.Trim();
                    settings.SelectedRecordingProfile = (CmbRecordingProfile.SelectedItem as RecordingProfileDefinition)?.DisplayName ?? "MP4 High Quality";
                    if (CmbMp4LowBitrate?.SelectedItem is ComboBoxItem mp4LowBrItem)
                        settings.Mp4LowBitrate = mp4LowBrItem.Content?.ToString() ?? "Auto (CRF 24)";
                    settings.RecordingDirectory = TxtRecordingDirectory.Text;
                    if (CmbIsoSource?.SelectedItem != null) settings.IsoRecordingSource = CmbIsoSource.SelectedItem.ToString() ?? "Input 1";
                    if (CmbYt2Source?.SelectedItem != null) settings.YouTube2Source = CmbYt2Source.SelectedItem.ToString() ?? "PGM";
                    if (CmbYt2Audio?.SelectedItem != null) settings.YouTube2Audio = CmbYt2Audio.SelectedItem.ToString() ?? "Follow Video Source";
                    settings.InstantReplaySource = CmbReplaySource?.SelectedItem?.ToString() ?? ReplaySourceKey;
                    if (TxtSpoutName != null) settings.SpoutSenderName = TxtSpoutName.Text.Trim();
                    if (TxtUdpUrl != null) settings.UdpOutputUrl = TxtUdpUrl.Text.Trim();
                    if (TxtHlsPort != null && int.TryParse(TxtHlsPort.Text.Trim(), out int hlsP) && hlsP > 0) settings.HlsPort = hlsP;
                    settings.VisualizerEnabled = VisualizerEngine.IsEnabled;
                    settings.VisualizerStyle = (int)VisualizerEngine.Style;
                    settings.VisualizerLabel = VisualizerEngine.LabelText;
                    settings.VisualizerColorHex = VisualizerEngine.PrimaryColorHex;
                    settings.VisualizerPosXPercent = VisualizerEngine.PosXPercent;
                    settings.VisualizerPosYPercent = VisualizerEngine.PosYPercent;
                    settings.VisualizerScalePercent = VisualizerEngine.ScalePercent;
                    settings.VisualizerSensitivityPercent = VisualizerEngine.SensitivityPercent;
                    settings.VisualizerOpacityPercent = VisualizerEngine.OpacityPercent;
                    if (CmbIsoAudio?.SelectedItem != null) settings.IsoRecordingAudio = CmbIsoAudio.SelectedItem.ToString() ?? "Follow Video Source";
                    if (CmbIsoProfile?.SelectedItem is RecordingProfileDefinition isoProf) settings.IsoRecordingProfile = isoProf.DisplayName;
                    if (TxtIsoDirectory != null) settings.IsoRecordingDirectory = TxtIsoDirectory.Text.Trim();
                    if (CmbIsoRecordingMode != null)
                        settings.IsoRecordingMode = (CmbIsoRecordingMode.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Infinite Record";
                    if (TxtIsoRecordingIntervalSec != null && int.TryParse(TxtIsoRecordingIntervalSec.Text.Trim(), out int isoRecInt) && isoRecInt > 0)
                        settings.IsoRecordingIntervalSeconds = isoRecInt;
                    if (CmbRecordingMode != null)
                        settings.RecordingMode = (CmbRecordingMode.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Infinite Record";
                    if (TxtRecordingIntervalSec != null && int.TryParse(TxtRecordingIntervalSec.Text.Trim(), out int recInt) && recInt > 0)
                        settings.RecordingIntervalSeconds = recInt;

                    if (CmbSrtMode != null) settings.SrtMode = (CmbSrtMode.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Caller";
                    if (TxtSrtHost != null) settings.SrtHost = TxtSrtHost.Text.Trim();
                    if (TxtSrtPort != null && int.TryParse(TxtSrtPort.Text.Trim(), out int sp) && sp > 0) settings.SrtPort = sp;
                    if (TxtSrtLatency != null && int.TryParse(TxtSrtLatency.Text.Trim(), out int sl) && sl >= 0) settings.SrtLatencyMs = sl;
                    if (TxtSrtPassphrase != null) settings.SrtPassphrase = TxtSrtPassphrase.Text;
                    if (TxtSrtStreamId != null) settings.SrtStreamId = TxtSrtStreamId.Text;
                    if (TxtSrtUrl != null) settings.SrtUrl = TxtSrtUrl.Text.Trim();
                    settings.WebRemoteEnabled = _webRemoteServer != null && _webRemoteServer.IsRunning;
                    if (TxtWebRemotePort != null && int.TryParse(TxtWebRemotePort.Text.Trim(), out int wrPort))
                        settings.WebRemotePort = Math.Clamp(wrPort, 1024, 65535);

                    settings.LogoFilePath = _logoFilePath ?? "";
                    settings.LogoOverlayEnabled = IsLogoOverlayEnabled;
                    SaveFillKeyDskSettings(settings);
                    settings.DskLayerOrder = new System.Collections.Generic.List<string>(DskLayerOrderManager.CurrentOrder);
                    if (CmbLogoPosition?.SelectedItem is ComboBoxItem logoPosItem)
                        settings.LogoPositionPreset = logoPosItem.Content?.ToString() ?? "Top-Right";
                    if (SldLogoSize != null) settings.LogoSizePercent = SldLogoSize.Value;
                    if (SldLogoOpacity != null) settings.LogoOpacityPercent = SldLogoOpacity.Value;
                    if (SldLogoX != null) settings.LogoXPercent = SldLogoX.Value;
                    if (SldLogoY != null) settings.LogoYPercent = SldLogoY.Value;
                    settings.LogoSequenceFps = LogoSequenceFps;
                    settings.LastMediaFile = _lastMediaFile ?? "";
                    settings.MediaPlaylist = new System.Collections.Generic.List<string>(_mediaPlaylist);
                    settings.MediaPlaylistIndex = _mediaPlaylistIndex;
                    settings.MediaPlaylistAutoAdvance = _mediaPlaylistAutoAdvance;
                    if (ChkLoopMedia != null) settings.MediaLoop = ChkLoopMedia.IsChecked == true;
                    if (_mediaSource == null || !_mediaSource.HasActiveMedia)
                    {
                        settings.LastMediaPlayState = "Stopped";
                        settings.LastMediaTimeMs = 0;
                        settings.LastMediaPosition = 0f;
                    }
                    else
                    {
                        settings.LastMediaPlayState = _isMediaPaused ? "Paused" : "Playing";
                        settings.LastMediaTimeMs = Math.Max(0, _mediaSource.Time);
                        settings.LastMediaPosition = Math.Clamp(_mediaSource.Position, 0f, 1f);
                    }
                    string activeSrcId = GetActiveSourceIdentifier();
                    if (!string.IsNullOrEmpty(activeSrcId))
                        settings.LastActiveSourceId = activeSrcId;
                    else if (!string.IsNullOrEmpty(_pendingRestoreSourceId))
                        settings.LastActiveSourceId = _pendingRestoreSourceId;

                    if (TxtHtmlSourceUrl != null) settings.HtmlSourceUrl = TxtHtmlSourceUrl.Text.Trim();
                    if (CmbAudioStateHtml != null && CmbAudioStateHtml.SelectedIndex >= 0)
                        settings.AudioStateHtml = (AudioState)CmbAudioStateHtml.SelectedIndex;
                    if (TxtHtmlOverlayUrl != null) settings.HtmlOverlayUrl = TxtHtmlOverlayUrl.Text.Trim();
                    settings.HtmlOverlayEnabled = IsHtmlOverlayEnabled;
                    if (SldHtmlOverlayOpacity != null) settings.HtmlOverlayOpacityPercent = SldHtmlOverlayOpacity.Value;

                    settings.NdiOverlaySourceName = (CmbNdiOverlaySources?.SelectedItem as NdiSourceInfo)?.Name ?? _pendingNdiOverlaySourceName ?? settings.NdiOverlaySourceName;
                    settings.NdiOverlayEnabled = IsNdiOverlayEnabled;
                    if (SldNdiOverlayOpacity != null) settings.NdiOverlayOpacityPercent = SldNdiOverlayOpacity.Value;

                    settings.TickerText = TickerText;
                    settings.TickerSpeedPx = TickerSpeedPx;
                    settings.TickerFontSize = TickerFontSize;
                    settings.TickerYPercent = TickerYPercent;
                    settings.TickerOpacityPercent = TickerOpacityPercent;
                    settings.TickerBgColorHex = TickerBgColorHex;
                    settings.TickerTextColorHex = TickerTextColorHex;
                    settings.TickerEnabled = IsTickerOverlayEnabled;
                    settings.TickerItems = _tickerItems
                        .Select(i => new TickerItemConfig { IsSelected = i.IsSelected, Text = i.Text ?? "" })
                        .ToList();

                    settings.BreakingNewsBadgeText = BreakingNewsBadgeText;
                    settings.BreakingNewsBadgeColorHex = BreakingNewsBadgeColorHex;
                    settings.BreakingNewsBgColorHex = BreakingNewsBgColorHex;
                    settings.BreakingNewsTextColorHex = BreakingNewsTextColorHex;
                    settings.BreakingNewsHoldSeconds = BreakingNewsHoldSeconds;
                    settings.BreakingNewsFontSize = BreakingNewsFontSize;
                    settings.BreakingNewsYPercent = BreakingNewsYPercent;
                    settings.BreakingNewsOpacityPercent = BreakingNewsOpacityPercent;
                    settings.BreakingNewsEnabled = IsBreakingNewsEnabled;
                    settings.BreakingNewsItems = _breakingNewsItems
                        .Select(i => new TickerItemConfig { IsSelected = i.IsSelected, Text = i.Text ?? "" })
                        .ToList();

                    settings.ClockEnabled = IsClockOverlayEnabled;
                    settings.ClockShowTime = ClockShowTime;
                    settings.ClockShowDate = ClockShowDate;
                    settings.ClockShowDay = ClockShowDay;
                    settings.ClockTimeFormat = ClockTimeFormat;
                    settings.ClockDateFormat = ClockDateFormat;
                    settings.ClockDayFormat = ClockDayFormat;
                    settings.ClockHoldSeconds = ClockHoldSeconds;
                    settings.ClockFontSize = ClockFontSize;
                    settings.ClockXPercent = ClockXPercent;
                    settings.ClockYPercent = ClockYPercent;
                    settings.ClockOpacityPercent = ClockOpacityPercent;
                    settings.ClockBgColorHex = ClockBgColorHex;
                    settings.ClockTextColorHex = ClockTextColorHex;

                    settings.LowerThirdEnabled = IsLowerThirdOverlayEnabled;
                    settings.LowerThirdTitle = LowerThirdTitle;
                    settings.LowerThirdSubtitle = LowerThirdSubtitle;
                    settings.ClockTimerMode = ClockTimerMode;
                    settings.ClockTimerStartSeconds = ClockTimerStartSeconds;
                    settings.LowerThirdAccentColorHex = LowerThirdAccentColorHex;
                    settings.LowerThirdBgColorHex = LowerThirdBgColorHex;
                    settings.LowerThirdTextColorHex = LowerThirdTextColorHex;
                    settings.LowerThirdXPercent = LowerThirdXPercent;
                    settings.LowerThirdYPercent = LowerThirdYPercent;
                    settings.LowerThirdScalePercent = LowerThirdScalePercent;
                    settings.LowerThirdOpacityPercent = LowerThirdOpacityPercent;
                    settings.LowerThirdAutoHideSeconds = LowerThirdAutoHideSeconds;
                    settings.AutoLowerThirdOnCut = AutoLowerThirdOnCut;
                    settings.ActiveSpeakerGlowEnabled = CompositeSceneCompositor.ActiveSpeakerGlowEnabled;
                    settings.LowerThirdPresets = LowerThirdPresets
                        .Select(p => new LowerThirdPresetConfig { Title = p.Title ?? "", Subtitle = p.Subtitle ?? "", LinkedSource = p.LinkedSource ?? "" })
                        .ToList();
                    settings.LowerThirdSinglePresets = new System.Collections.Generic.List<string>(LowerThirdSinglePresets);

                    settings.ScoreboardEnabled = IsScoreboardOverlayEnabled;
                    settings.ScoreboardTeamAName = ScoreboardTeamAName;
                    settings.ScoreboardTeamAColorHex = ScoreboardTeamAColorHex;
                    settings.ScoreboardTeamAScore = ScoreboardTeamAScore;
                    settings.ScoreboardTeamBName = ScoreboardTeamBName;
                    settings.ScoreboardTeamBColorHex = ScoreboardTeamBColorHex;
                    settings.ScoreboardBgColorHex = ScoreboardBgColorHex;
                    settings.ScoreboardTextColorHex = ScoreboardTextColorHex;
                    settings.ScoreboardTeamBScore = ScoreboardTeamBScore;
                    settings.ScoreboardPeriod = ScoreboardPeriod;
                    settings.ScoreboardClockSeconds = ScoreboardClockSeconds;
                    settings.ScoreboardClockStartSeconds = ScoreboardClockStartSeconds;
                    settings.ScoreboardClockCountDown = ScoreboardClockCountDown;
                    settings.ScoreboardShowClock = ScoreboardShowClock;
                    settings.ScoreboardXPercent = ScoreboardXPercent;
                    settings.ScoreboardYPercent = ScoreboardYPercent;
                    settings.ScoreboardScalePercent = ScoreboardScalePercent;
                    settings.ScoreboardOpacityPercent = ScoreboardOpacityPercent;

                    settings.PipOverlayEnabled = IsPipOverlayEnabled;
                    settings.PipSource = PipSource;
                    settings.PipSizePercent = PipSizePercent;
                    settings.PipXPercent = PipXPercent;
                    settings.PipYPercent = PipYPercent;
                    settings.PipBorderPx = PipBorderPx;
                    settings.PipBorderColorHex = PipBorderColorHex;
                    settings.PipCropLeft = PipCropLeft;
                    settings.PipCropRight = PipCropRight;
                    settings.PipCropTop = PipCropTop;
                    settings.PipCropBottom = PipCropBottom;
                    settings.PipOpacityPercent = PipOpacityPercent;
                    settings.ClockTextColorHex = ClockTextColorHex;

                    settings.SourceOrder = SwitcherPanel.Children
                        .OfType<FrameworkElement>()
                        .Select(GetTileIdentifier)
                        .Where(id => !string.IsNullOrEmpty(id))
                        .ToList();
                    settings.HiddenSourceKeys = _hiddenSourceKeys.ToList();
                    settings.HiddenOutputKeys = _hiddenOutputKeys.ToList();
                    settings.DeckLinkSettingsExpanded = _deckLinkSettingsExpanded;
                    settings.DskOverlaysBarExpanded = _dskOverlaysBarExpanded;
                    settings.CgLogoTabsExpanded = _cgLogoTabsExpanded;
                    if (TabCgLogoOverlays != null && TabCgLogoOverlays.SelectedIndex >= 0)
                        settings.CgOverlayActiveTabIndex = TabCgLogoOverlays.SelectedIndex;
                    settings.ToolsToolbarExpanded = _toolsToolbarExpanded;
                    if (CmbFsOverlayChannels != null && !string.IsNullOrWhiteSpace(CmbFsOverlayChannels.Text))
                        settings.FsOverlayChannel = CmbFsOverlayChannels.Text.Trim();
                    settings.FsOverlayOpacityPercent = FsOverlayOpacityPercent;
                    if (CmbFsOutChannel != null && !string.IsNullOrWhiteSpace(CmbFsOutChannel.Text))
                        settings.FsOutChannel = CmbFsOutChannel.Text.Trim();
                    settings.FsOutFillKeyAlpha = ChkFsOutFillKeyAlpha?.IsChecked == true;
                    settings.FsOutCleanFeed = OutputManager.FrameServerCleanFeed;
                });
                
                settings.Save();
            }
            catch { }
        }

        private void TabCgLogoOverlays_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded || _isLoadingSettings || !ReferenceEquals(e.OriginalSource, TabCgLogoOverlays)) return;
            SaveCurrentSettings();
        }

        private bool _isClosingStarted = false;

        private void BtnVoiceControl_Click(object sender, RoutedEventArgs e)
        {
            SetVoiceControlEnabled(!(_voiceController?.IsListening == true), showPopupOnError: true);
        }

        internal bool SetVoiceControlEnabled(bool enable, bool showPopupOnError = false)
        {
            if (_voiceController == null)
            {
                _voiceController = new VoiceCommandController();
                _voiceController.LogMessage += msg => Log(msg);
                _voiceController.CommandRecognized += (actionKey, text, confidence) =>
                {
                    Dispatcher.BeginInvoke(() => HandleVoiceCommand(actionKey, text, confidence));
                };
            }

            if (!enable)
            {
                _voiceController.Stop();
                UpdateVoiceButtonUi(false);
                TxtStatus.Text = "Voice commands OFF.";
                return false;
            }

            bool started = _voiceController.Start();
            UpdateVoiceButtonUi(started);
            if (started)
            {
                TxtStatus.Text = "Voice commands ON (say e.g. 'Take 1', 'Take 2').";
            }
            else
            {
                TxtStatus.Text = $"Voice failed: {_voiceController.LastError}";
                if (showPopupOnError)
                    System.Windows.MessageBox.Show($"Could not start Voice Commands:\n{_voiceController.LastError}", "Voice Commands", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            return started;
        }

        private void UpdateVoiceButtonUi(bool isOn)
        {
            if (BtnVoiceControl == null) return;
            BtnVoiceControl.Content = isOn ? "🎤 Voice ON" : "🎤 Voice";
            BtnVoiceControl.Background = isOn
                ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(46, 125, 50))
                : (System.Windows.Media.Brush)FindResource("ButtonAltBg");
        }

        private void ExecuteWithVoiceTransition(string verb, Action switchAction)
        {
            TransitionType prevType = ActiveTransitionType;
            bool prevMix = IsMixEnabled;
            bool overrideTransition = verb == "cut" || verb == "mix" || verb == "wipe" || verb == "stinger";

            try
            {
                if (overrideTransition)
                {
                    bool isCurrentlyWipe = prevType == TransitionType.WipeLR || prevType == TransitionType.WipeRL ||
                                           prevType == TransitionType.WipeTB || prevType == TransitionType.WipeBT;
                    TransitionType targetType = verb switch
                    {
                        "cut" => TransitionType.Cut,
                        "mix" => TransitionType.Mix,
                        "wipe" => isCurrentlyWipe ? prevType : TransitionType.WipeLR,
                        "stinger" => TransitionType.Stinger,
                        _ => prevType
                    };
                    ActiveTransitionType = targetType;
                    IsMixEnabled = targetType != TransitionType.Cut;
                }

                switchAction();

                // If PVW bus mode is enabled, also take/auto the newly cued source to PGM
                if (ChkPvwMode?.IsChecked == true && (overrideTransition || verb == "take"))
                {
                    if (verb == "cut")
                        BtnPvwTake_Click(this, new RoutedEventArgs());
                    else
                        BtnPvwAuto_Click(this, new RoutedEventArgs());
                }
            }
            finally
            {
                if (overrideTransition)
                {
                    ActiveTransitionType = prevType;
                    IsMixEnabled = prevMix;
                }
            }
        }

        private void HandleVoiceCommand(string actionKey, string recognizedText, float confidence)
        {
            string verb = "take";
            string target = actionKey;

            int pipeIdx = actionKey.IndexOf('|');
            if (pipeIdx > 0)
            {
                verb = actionKey.Substring(0, pipeIdx);
                target = actionKey.Substring(pipeIdx + 1);
            }
            else if (actionKey.StartsWith("take:", StringComparison.Ordinal) ||
                     actionKey.StartsWith("cut:", StringComparison.Ordinal) ||
                     actionKey.StartsWith("mix:", StringComparison.Ordinal) ||
                     actionKey.StartsWith("wipe:", StringComparison.Ordinal) ||
                     actionKey.StartsWith("stinger:", StringComparison.Ordinal))
            {
                int colonIdx = actionKey.IndexOf(':');
                verb = actionKey.Substring(0, colonIdx);
                if (int.TryParse(actionKey.Substring(colonIdx + 1), out int sourceNum))
                {
                    bool ok = false;
                    ExecuteWithVoiceTransition(verb, () => ok = SwitchToSourceByNumber(sourceNum));
                    if (ok)
                        TxtStatus.Text = $"Voice: \"{recognizedText}\" ({confidence:P0}) -> {verb.ToUpperInvariant()} Source {sourceNum}";
                    else
                        TxtStatus.Text = $"Voice: Source {sourceNum} not available.";
                }
                return;
            }

            switch (target)
            {
                case "source:media":
                    ExecuteWithVoiceTransition(verb, () => BtnMedia_Click(this, new RoutedEventArgs()));
                    break;
                case "source:screen":
                    if (DynamicScreens.Count > 0) ExecuteWithVoiceTransition(verb, () => SwitchToScreen(DynamicScreens[0]));
                    break;
                case "source:webcam":
                    if (DynamicWebcams.Count > 0) ExecuteWithVoiceTransition(verb, () => SwitchToWebcam(DynamicWebcams[0]));
                    break;
                case "source:colorbars":
                    ExecuteWithVoiceTransition(verb, () => BtnColorBars_Click(this, new RoutedEventArgs()));
                    break;
                case "source:matte":
                    ExecuteWithVoiceTransition(verb, () => BtnMatte_Click(this, new RoutedEventArgs()));
                    break;
                case "source:youtube":
                    ExecuteWithVoiceTransition(verb, () => BtnYouTube_Click(this, new RoutedEventArgs()));
                    break;
                case "source:ndi":
                    ExecuteWithVoiceTransition(verb, () => BtnNdiSource_Click(this, new RoutedEventArgs()));
                    break;
                case "source:srt":
                    ExecuteWithVoiceTransition(verb, () => BtnSrtSource_Click(this, new RoutedEventArgs()));
                    break;
                case "source:spout2":
                    ExecuteWithVoiceTransition(verb, () => BtnSpout2Source_Click(this, new RoutedEventArgs()));
                    break;
                case "source:omt":
                    ExecuteWithVoiceTransition(verb, () => BtnOmtSource_Click(this, new RoutedEventArgs()));
                    break;
                case "source:html":
                    ExecuteWithVoiceTransition(verb, () => BtnHtmlSource_Click(this, new RoutedEventArgs()));
                    break;
                case "source:composite":
                    ExecuteWithVoiceTransition(verb, () => BtnComposite_Click(this, new RoutedEventArgs()));
                    break;
                case "action:auto":
                    BtnPvwAuto_Click(this, new RoutedEventArgs());
                    break;
                case "action:pvw_take":
                    BtnPvwTake_Click(this, new RoutedEventArgs());
                    break;
                case "action:ftb":
                    BtnFtb_Click(this, new RoutedEventArgs());
                    break;
                case "action:rec_start":
                    if (!LclRecorder.IsRecording) BtnRecord_Click(this, new RoutedEventArgs());
                    break;
                case "action:rec_stop":
                    if (LclRecorder.IsRecording) BtnRecord_Click(this, new RoutedEventArgs());
                    break;
            }

            TxtStatus.Text = $"Voice: \"{recognizedText}\" ({confidence:P0})";
        }

        private void MainWindow_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_isClosingStarted)
            {
                e.Cancel = true;
                return;
            }
            _isClosingStarted = true;

            Log("Application closing. Releasing DeckLink resources...");
            
            CloseFullscreenPreview();

            // Save Settings
            SaveCurrentSettings();

            _seekTimer?.Stop();
            _logoPreviewTimer?.Stop();

            // Hide the window immediately so it doesn't freeze on screen, and show closing splash
            this.Hide();
            e.Cancel = true;

            var closingSplash = new SplashWindow(
                "● SHUTTING DOWN",
                "Closing DeckLink Switcher...",
                "Stopping active streams & recordings...");
            closingSplash.Show();

            // Run cleanup in parallel with strict time bounds so shutdown finishes in ~1-2s
            // while still flushing active recordings and releasing DeckLink hardware cleanly.
            Task.Run(async () =>
            {
                _syntheticCts?.Cancel();

                // Phase 1: Critical graceful stops (recordings must finalize moov/trailer; DeckLink hardware release)
                var criticalTasks = new List<Task>();
                if (LclRecorder.IsRecording) criticalTasks.Add(Task.Run(() => { try { LclRecorder.Stop(); } catch { } }));
                if (IsoRecorder.IsRecording) criticalTasks.Add(Task.Run(() => { try { IsoRecorder.Stop(); } catch { } }));
                if (YtStreamer.IsStreaming) criticalTasks.Add(Task.Run(() => { try { YtStreamer.Stop(); } catch { } }));
                if (YtStreamer2.IsStreaming) criticalTasks.Add(Task.Run(() => { try { YtStreamer2.Stop(); } catch { } }));
                if (FbStreamer.IsStreaming) criticalTasks.Add(Task.Run(() => { try { FbStreamer.Stop(); } catch { } }));
                if (SrtOut.IsStreaming) criticalTasks.Add(Task.Run(() => { try { SrtOut.Stop(); } catch { } }));
                if (NdiOut.IsRunning) criticalTasks.Add(Task.Run(() => { try { NdiOut.Stop(); } catch { } }));
                if (OmtOut.IsRunning) criticalTasks.Add(Task.Run(() => { try { OmtOut.Stop(); } catch { } }));
                if (VirtualCamOut.IsRunning) criticalTasks.Add(Task.Run(() => { try { VirtualCamOut.Stop(); } catch { } }));
                criticalTasks.Add(Task.Run(() => { try { SpoutOut.Stop(); } catch { } }));
                criticalTasks.Add(Task.Run(() => { try { UdpOut.Stop(); } catch { } }));
                criticalTasks.Add(Task.Run(() => { try { HlsOut.Dispose(); } catch { } }));
                criticalTasks.Add(Task.Run(() => { try { ReplayEngine.Dispose(); } catch { } }));
                criticalTasks.Add(Task.Run(() =>
                {
                    foreach (var input in DynamicInputs)
                        try { input.Device?.StopCapture(); } catch { }
                    StopFillKeyDskDedicatedDevices();
                    try { _activeOutput?.StopPlayback(); } catch { }
                }));

                if (criticalTasks.Count > 0)
                    await Task.WhenAny(Task.WhenAll(criticalTasks), Task.Delay(2500));

                closingSplash.SetStatus("Shutting down media, browser & audio engines...");

                // Phase 2: Parallel non-critical teardown with 1.5s hard cap
                var teardownTasks = new List<Task>
                {
                    Task.Run(() => { foreach (var cam in DynamicWebcams) try { cam.Source?.Dispose(); } catch { } }),
                    Task.Run(() => { foreach (var scr in DynamicScreens) try { scr.Context?.Dispose(); } catch { } }),
                    Task.Run(() => { try { _mediaSource?.Dispose(); } catch { } }),
                    Task.Run(() => { try { _youtubeSource?.Dispose(); } catch { } }),
                    Task.Run(() => { try { _srtSource?.Dispose(); } catch { } }),
                    Task.Run(() => { try { _ndiSource?.Dispose(); } catch { } try { _ndiOverlaySource?.Dispose(); } catch { } }),
                    Task.Run(() => { try { _spout2Source?.Dispose(); } catch { } }),
                    Task.Run(() => { try { _omtSource?.Dispose(); } catch { } try { _omtOverlaySource?.Dispose(); } catch { } try { _fsOverlaySource?.Dispose(); } catch { } }),
                    Task.Run(() => { try { _htmlSource?.Dispose(); } catch { } try { _htmlOverlaySource?.Dispose(); } catch { } try { HtmlBrowserSource.ShutdownCef(); } catch { } }),
                    Task.Run(() => { try { DisposeExtraSources(); } catch { } }),
                    Task.Run(() => { try { _webRemoteServer?.Dispose(); } catch { } try { _recordingsBrowserServer?.Dispose(); } catch { } }),
                    Task.Run(() => { try { _voiceController?.Dispose(); } catch { } try { CaptionsEngine.Dispose(); } catch { } }),
                    Task.Run(() =>
                    {
                        try { _systemAudioSource?.Dispose(); } catch { }
                        try { _mainMicInput?.Dispose(); } catch { }
                        foreach (var mic in _activeMics) { try { mic.Dispose(); } catch { } }
                        try { SystemAudioPlayer.Shutdown(); } catch { }
                    })
                };

                await Task.WhenAny(Task.WhenAll(teardownTasks), Task.Delay(1500));

                try { timeEndPeriod(1); } catch { }
                Log("Resources released.");
                try { Dispatcher.BeginInvoke(() => { try { closingSplash.Close(); } catch { } }); } catch { }
                await Task.Delay(50);
                Environment.Exit(0);
            });
        }

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint uMilliseconds);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint uMilliseconds);

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                try { timeBeginPeriod(1); } catch { }
                StartDesktopCaptureLoop();
                Log("Window loaded. Discovering hardware...");
                
                UpdateMiniPreviewsSynthetic();
                
                var screens = System.Windows.Forms.Screen.AllScreens;
                DynamicScreens.Clear();
                for (int i = 0; i < screens.Length; i++)
                {
                    var scr = screens[i];
                    string name = screens.Length == 1 ? "Desktop" : $"Screen {i + 1}";
                    var vm = new ScreenInputViewModel(i, name, scr);
                    vm.PreviewBitmap = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                    DynamicScreens.Add(vm);

                    var template = (DataTemplate)FindResource("ScreenTileTemplate");
                    var tile = (UIElement)template.LoadContent();
                    if (tile is FrameworkElement fe) fe.DataContext = vm;
                    SwitcherPanel.Children.Add(tile);
                }
                if (DynamicScreens.Count > 0 && _activeScreen == null)
                {
                    _activeScreen = DynamicScreens[0];
                }
                
                List<DeckLinkDeviceInfo> devices = new List<DeckLinkDeviceInfo>();
                devices.Add(new DeckLinkDeviceInfo { DisplayName = "None", Index = -1 });

                Log("Discovering devices in background...");
                App.StartupSplash?.SetStatus("Discovering DeckLink, audio & webcam devices...");
                int physicalCount = 0;
                var micDevices = new System.Collections.Generic.List<MicDeviceInfo>();
                var webcamDevices = new System.Collections.Generic.List<WebcamDeviceInfo>();
                
                await Task.Run(() => 
                {
                    IDeckLinkIterator deckLinkIterator = null;
                    try
                    {
                        deckLinkIterator = new CDeckLinkIterator();
                    }
                    catch (Exception ex)
                    {
                        Log("Failed to create DeckLinkIterator: " + ex.ToString());
                    }

                    if (deckLinkIterator != null)
                    {
                        while (true)
                        {
                            try
                            {
                                deckLinkIterator.Next(out IDeckLink deckLink);
                                if (deckLink == null) break;

                                deckLink.GetModelName(out string modelName);
                                string uniqueName = $"{modelName} (Port {physicalCount + 1})";
                                devices.Add(new DeckLinkDeviceInfo { DisplayName = uniqueName, Index = physicalCount });
                                physicalCount++;
                            }
                            catch (Exception ex)
                            {
                                Log("Error enumerating DeckLink device: " + ex.Message);
                                break;
                            }
                        }
                    }
                    
                    micDevices.AddRange(LocalAudioInput.GetDevices());
                    webcamDevices.AddRange(WebcamSource.GetDevices());
                });

                if (physicalCount == 0)
                {
                    Log("No physical DeckLink devices found. 'None' option is available.");
                    TxtStatus.Text = "No hardware detected. 'None' available.";
                }
                else
                {
                    Log($"Found {physicalCount} physical DeckLink device(s).");
                    TxtStatus.Text = "Ready to assign.";
                }

                CmbOutput.ItemsSource = new List<DeckLinkDeviceInfo>(devices);
                _detectedDeckLinkPorts = devices.Where(d => d.Index >= 0).ToList();
                RefreshFillKeyDskSources();
                SyncFillKeyDskDedicatedHardware();

                var settings = AppSettings.Load();
                
                if (settings.WindowWidth > 0 && !double.IsNaN(settings.WindowWidth)) this.Width = settings.WindowWidth;
                if (settings.WindowHeight > 0 && !double.IsNaN(settings.WindowHeight)) this.Height = settings.WindowHeight;
                if (!double.IsNaN(settings.WindowLeft)) this.Left = settings.WindowLeft;
                if (!double.IsNaN(settings.WindowTop)) this.Top = settings.WindowTop;
                if (settings.WindowMaximized) this.WindowState = System.Windows.WindowState.Maximized;

                int FindDeviceIndex(string name, int defaultIndex)
                {
                    if (string.IsNullOrEmpty(name)) return defaultIndex < devices.Count ? defaultIndex : 0;
                    var idx = devices.FindIndex(d => d.DisplayName == name);
                    return idx >= 0 ? idx : (defaultIndex < devices.Count ? defaultIndex : 0);
                }

                if (physicalCount > 0)
                {
                    CmbOutput.SelectedIndex = FindDeviceIndex(settings.OutputDevice, 1);
                }
                else
                {
                    CmbOutput.SelectedIndex = 0;
                }
                
                CmbOutput.SelectionChanged += (s, e) => { if (IsLoaded) BtnApplySettings.IsEnabled = true; };

                if (CmbOutputFormat != null)
                {
                    string[] outFormats =
                    {
                        "1080i 50",
                        "1080i 59.94",
                        "1080p 25",
                        "1080p 29.97",
                        "1080p 30",
                        "1080p 50",
                        "1080p 59.94",
                        "1080p 60",
                        "720p 50",
                        "720p 59.94",
                        "PAL (576i 50)",
                        "NTSC (486i 59.94)"
                    };
                    CmbOutputFormat.ItemsSource = outFormats;
                    string savedOutFmt = string.IsNullOrWhiteSpace(settings.OutputVideoFormat) ? "1080i 50" : settings.OutputVideoFormat;
                    CmbOutputFormat.SelectedItem = Array.IndexOf(outFormats, savedOutFmt) >= 0 ? savedOutFmt : "1080i 50";
                    OutputVideoTiming.SetFormat(CmbOutputFormat.SelectedItem?.ToString());
                    CmbOutputFormat.SelectionChanged += (s, e) => { if (IsLoaded) BtnApplySettings.IsEnabled = true; };
                    InitializeAuxOutputSelectors(devices, outFormats, settings);
                }
                
                InputSelectorsControl.ItemsSource = InputSelectors;
                InputSelectors.Clear();
                int numInputs = Math.Max(0, physicalCount - 1);
                if (numInputs == 0) numInputs = 1; // Default to at least 1 selector if there are cards
                
                var availableDevices = new System.Collections.ObjectModel.ObservableCollection<DeckLinkDeviceInfo>(devices);
                for (int i = 0; i < numInputs; i++)
                {
                    string label = "IN" + (i + 1);
                    var vm = new InputSelectionViewModel { Label = label, AvailableDevices = availableDevices };
                    
                    int defaultIndex = 0;
                    if (physicalCount > i + 2) defaultIndex = i + 2; // e.g. Input 1 gets device 2, Input 2 gets device 3 (device 1 is output)
                    
                    if (settings.InputDevices.ContainsKey(label))
                    {
                        vm.SelectedDevice = availableDevices[FindDeviceIndex(settings.InputDevices[label], defaultIndex)];
                    }
                    else
                    {
                        vm.SelectedDevice = availableDevices[defaultIndex];
                    }

                    if (settings.InputVideoFormats.ContainsKey(label) && vm.AvailableFormats.Contains(settings.InputVideoFormats[label]))
                    {
                        vm.SelectedFormat = settings.InputVideoFormats[label];
                    }

                    vm.PropertyChanged += (s, e) => { 
                        if (IsLoaded && (e.PropertyName == nameof(InputSelectionViewModel.SelectedDevice) || e.PropertyName == nameof(InputSelectionViewModel.SelectedFormat))) 
                            BtnApplySettings.IsEnabled = true; 
                    };
                    InputSelectors.Add(vm);
                }
                SldPgmAudio.Value = settings.AudioLevelPgm;
                SldColorBarsAudio.Value = settings.AudioLevelColorBars;
                SldMediaAudio.Value = settings.AudioLevelMedia;
                
                if (!string.IsNullOrWhiteSpace(settings.MatteColorHex))
                {
                    SetMatteColorHex(settings.MatteColorHex);
                }
                else
                {
                    string[] legacyHex = { "#000000", "#FFFFFF", "#FF0000", "#00FF00", "#0000FF", "#FFFF00", "#00FFFF", "#FF00FF" };
                    int idx = Math.Clamp(settings.MatteColorIndex, 0, legacyHex.Length - 1);
                    SetMatteColorHex(legacyHex[idx]);
                }
                ChkSystemAudioOut.IsChecked = settings.SystemAudioMonitorEnabled;
                if (ChkNumericShortcuts != null)
                    ChkNumericShortcuts.IsChecked = settings.NumericShortcutsEnabled;
                if (ChkPvwMode != null)
                {
                    ChkPvwMode.IsChecked = settings.PvwBusModeEnabled;
                    _isPvwModeEnabled = settings.PvwBusModeEnabled;
                }
                CueSourceToPvw(1, "Color Bars");
                ChkLoopMedia.IsChecked = settings.LoopMediaEnabled;
                CmbAudioStateColorBars.SelectedIndex = (int)settings.AudioStateColorBars;
                CmbAudioStateMedia.SelectedIndex = (int)settings.AudioStateMedia;
                if (!string.IsNullOrEmpty(settings.YouTubeSourceUrl))
                    TxtYouTubeUrl.Text = settings.YouTubeSourceUrl;
                SldYouTubeAudio.Value = settings.AudioLevelYouTube;
                YouTubeAudioLevel = (float)settings.AudioLevelYouTube;
                CmbAudioStateYouTube.SelectedIndex = (int)settings.AudioStateYouTube;
                StateYouTube = settings.AudioStateYouTube;
                _isUpdatingSrtSourceUrl = true;
                try
                {
                    if (CmbSrtSourceMode != null)
                        CmbSrtSourceMode.SelectedIndex = string.Equals(settings.SrtSourceMode, "Listener", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                    if (TxtSrtSourceHost != null) TxtSrtSourceHost.Text = string.IsNullOrWhiteSpace(settings.SrtSourceHost) ? "127.0.0.1" : settings.SrtSourceHost;
                    if (TxtSrtSourcePort != null) TxtSrtSourcePort.Text = (settings.SrtSourcePort > 0 ? settings.SrtSourcePort : 9000).ToString();
                    if (TxtSrtSourceLatency != null) TxtSrtSourceLatency.Text = Math.Max(0, settings.SrtSourceLatencyMs).ToString();
                    if (TxtSrtSourceStreamId != null) TxtSrtSourceStreamId.Text = settings.SrtSourceStreamId ?? "";
                    if (TxtSrtSourcePassphrase != null) TxtSrtSourcePassphrase.Text = settings.SrtSourcePassphrase ?? "";
                    if (LblSrtSourceHost != null)
                        LblSrtSourceHost.Text = string.Equals(settings.SrtSourceMode, "Listener", StringComparison.OrdinalIgnoreCase)
                            ? "Listen IP (0.0.0.0 for any):"
                            : "Host / IP (Caller Mode):";
                    if (TxtSrtSourceUrl != null)
                    {
                        TxtSrtSourceUrl.Text = !string.IsNullOrEmpty(settings.SrtSourceUrl)
                            ? settings.SrtSourceUrl
                            : SrtSource.BuildSrtUrl(settings.SrtSourceMode, settings.SrtSourceHost, settings.SrtSourcePort, settings.SrtSourceLatencyMs, settings.SrtSourceStreamId ?? "", settings.SrtSourcePassphrase ?? "");
                    }
                }
                finally { _isUpdatingSrtSourceUrl = false; }
                SldSrtAudio.Value = settings.AudioLevelSrt;
                SrtAudioLevel = (float)settings.AudioLevelSrt;
                CmbAudioStateSrt.SelectedIndex = (int)settings.AudioStateSrt;
                StateSrt = settings.AudioStateSrt;
                SldNdiAudio.Value = settings.AudioLevelNdi;
                NdiAudioLevel = (float)settings.AudioLevelNdi;
                CmbAudioStateNdi.SelectedIndex = (int)settings.AudioStateNdi;
                StateNdi = settings.AudioStateNdi;
                _pendingNdiSourceName = settings.NdiSourceName;
                InvertDeckLinkRight = settings.InvertDeckLinkRightChannel;
                if (ChkInvertDeckLinkR != null) ChkInvertDeckLinkR.IsChecked = settings.InvertDeckLinkRightChannel;
                StingerCutPoint = Math.Clamp(settings.StingerCutPoint > 0 ? settings.StingerCutPoint : 0.5, 0.05, 0.95);
                if (CmbStingerCutPoint != null)
                {
                    foreach (ComboBoxItem item in CmbStingerCutPoint.Items)
                    {
                        if (double.TryParse(item.Tag?.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double cp) && Math.Abs(cp - StingerCutPoint) < 0.03)
                        {
                            CmbStingerCutPoint.SelectedItem = item;
                            break;
                        }
                    }
                }
                if (!string.IsNullOrWhiteSpace(settings.StingerAudioPath) && File.Exists(settings.StingerAudioPath))
                {
                    LoadStingerAudioFile(settings.StingerAudioPath);
                }
                if (!string.IsNullOrWhiteSpace(settings.StingerSequenceFolder))
                {
                    LoadStingerSource(settings.StingerSequenceFolder);
                }

                var loadedTransition = settings.SelectedTransitionType;
                if (loadedTransition == TransitionType.Cut && settings.MixTransitionEnabled)
                    loadedTransition = TransitionType.Mix;
                ActiveTransitionType = loadedTransition;
                IsMixEnabled = loadedTransition != TransitionType.Cut;
                WipeBorderWidth = Math.Clamp(settings.WipeBorderWidth, 0, 64);
                SetWipeBorderColorHex(string.IsNullOrWhiteSpace(settings.WipeBorderColorHex) ? "#FFFFFF" : settings.WipeBorderColorHex);
                if (CmbWipeBorderWidth != null)
                {
                    string bwTag = WipeBorderWidth.ToString();
                    foreach (ComboBoxItem item in CmbWipeBorderWidth.Items)
                    {
                        if (string.Equals(item.Tag?.ToString(), bwTag, StringComparison.OrdinalIgnoreCase))
                        {
                            CmbWipeBorderWidth.SelectedItem = item;
                            break;
                        }
                    }
                }
                if (PnlWipeBorder != null)
                {
                    bool isWipe = loadedTransition == TransitionType.WipeLR || loadedTransition == TransitionType.WipeRL ||
                                  loadedTransition == TransitionType.WipeTB || loadedTransition == TransitionType.WipeBT ||
                                  loadedTransition == TransitionType.BoxOut;
                    PnlWipeBorder.Visibility = isWipe ? Visibility.Visible : Visibility.Collapsed;
                }
                if (PnlStingerControls != null)
                    PnlStingerControls.Visibility = loadedTransition == TransitionType.Stinger ? Visibility.Visible : Visibility.Collapsed;
                if (CmbTransitionType != null)
                {
                    string targetTag = loadedTransition.ToString();
                    foreach (ComboBoxItem item in CmbTransitionType.Items)
                    {
                        if (string.Equals(item.Tag?.ToString(), targetTag, StringComparison.OrdinalIgnoreCase))
                        {
                            CmbTransitionType.SelectedItem = item;
                            break;
                        }
                    }
                }
                MixDurationSeconds = Math.Clamp(settings.MixDurationSeconds > 0 ? settings.MixDurationSeconds : 0.5, 0.1, 10.0);
                if (TxtMixDuration != null) TxtMixDuration.Text = MixDurationSeconds.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

                if (settings.CompositeLayers != null && settings.CompositeLayers.Count > 0)
                {
                    CompositeLayers = settings.CompositeLayers;
                }
                if (!string.IsNullOrWhiteSpace(settings.CompositeBackgroundHex))
                {
                    CompositeBackgroundHex = settings.CompositeBackgroundHex;
                }
                if (!string.IsNullOrWhiteSpace(settings.QrUrlText)) QrUrlText = settings.QrUrlText;
                if (settings.QrLabelText != null) QrLabelText = settings.QrLabelText;
                QrXPercent = Math.Clamp(settings.QrXPercent, 0.0, 100.0);
                QrYPercent = Math.Clamp(settings.QrYPercent, 0.0, 100.0);
                QrScalePercent = Math.Clamp(settings.QrScalePercent, 50.0, 150.0);
                QrOpacityPercent = Math.Clamp(settings.QrOpacityPercent, 20.0, 100.0);
                RefreshQrOverlayContent(save: false);
                if (!string.IsNullOrWhiteSpace(settings.LiveBadgeText)) LiveBadgeText = settings.LiveBadgeText;
                LiveShowDot = settings.LiveShowDot;
                LiveXPercent = Math.Clamp(settings.LiveXPercent, 0.0, 100.0);
                LiveYPercent = Math.Clamp(settings.LiveYPercent, 0.0, 100.0);
                LiveScalePercent = Math.Clamp(settings.LiveScalePercent, 50.0, 250.0);
                LiveOpacityPercent = Math.Clamp(settings.LiveOpacityPercent, 20.0, 100.0);
                if (!string.IsNullOrWhiteSpace(settings.LiveBgColorHex)) LiveBgColorHex = settings.LiveBgColorHex;
                if (!string.IsNullOrWhiteSpace(settings.LiveTextColorHex)) LiveTextColorHex = settings.LiveTextColorHex;
                RefreshLiveOverlayContent(save: false);
                if (!string.IsNullOrWhiteSpace(settings.LocationBandText)) LocationBandText = settings.LocationBandText;
                LocationShowPin = settings.LocationShowPin;
                LocationXPercent = Math.Clamp(settings.LocationXPercent, 0.0, 100.0);
                LocationYPercent = Math.Clamp(settings.LocationYPercent, 0.0, 100.0);
                LocationScalePercent = Math.Clamp(settings.LocationScalePercent, 50.0, 250.0);
                LocationOpacityPercent = Math.Clamp(settings.LocationOpacityPercent, 20.0, 100.0);
                if (!string.IsNullOrWhiteSpace(settings.LocationBgColorHex)) LocationBgColorHex = settings.LocationBgColorHex;
                if (!string.IsNullOrWhiteSpace(settings.LocationAccentColorHex)) LocationAccentColorHex = settings.LocationAccentColorHex;
                if (!string.IsNullOrWhiteSpace(settings.LocationTextColorHex)) LocationTextColorHex = settings.LocationTextColorHex;
                RefreshLocationOverlayContent(save: false);
                if (!string.IsNullOrWhiteSpace(settings.CreditsText)) CreditsText = settings.CreditsText;
                CreditsSpeedPx = Math.Clamp(settings.CreditsSpeedPx, 10.0, 400.0);
                CreditsFontSize = Math.Clamp(settings.CreditsFontSize, 20.0, 72.0);
                CreditsWidthPercent = Math.Clamp(settings.CreditsWidthPercent, 40.0, 100.0);
                CreditsOpacityPercent = Math.Clamp(settings.CreditsOpacityPercent, 0.0, 100.0);
                CreditsLoop = settings.CreditsLoop;
                if (!string.IsNullOrWhiteSpace(settings.CreditsBgColorHex)) CreditsBgColorHex = settings.CreditsBgColorHex;
                if (!string.IsNullOrWhiteSpace(settings.CreditsTextColorHex)) CreditsTextColorHex = settings.CreditsTextColorHex;
                if (!string.IsNullOrWhiteSpace(settings.CreditsAlignment)) CreditsAlignment = settings.CreditsAlignment;
                if (!string.IsNullOrWhiteSpace(settings.CreditsFontFamily)) CreditsFontFamily = settings.CreditsFontFamily;
                CreditsTransparentBg = settings.CreditsTransparentBg;
                RefreshCreditsOverlayContent(save: false);
                Soundboard.AutoDuckEnabled = settings.SoundboardAutoDuckEnabled;
                Soundboard.DuckOnMic = settings.SoundboardDuckOnMic;
                Soundboard.DuckOnPad = settings.SoundboardDuckOnPad;
                Soundboard.DuckTargetLevel = (float)Math.Clamp(settings.SoundboardDuckLevelPercent / 100.0, 0.05, 1.0);
                Soundboard.LoadConfigs(settings.SoundboardPads);
                if (!string.IsNullOrWhiteSpace(settings.TeleprompterScript)) TeleprompterState.ScriptText = settings.TeleprompterScript;
                TeleprompterState.SpeedPx = settings.TeleprompterSpeedPx;
                TeleprompterState.FontSizePx = settings.TeleprompterFontSizePx;
                TeleprompterState.MirrorHorizontal = settings.TeleprompterMirrorH;
                if (!string.IsNullOrWhiteSpace(settings.TeleprompterAlignment)) TeleprompterState.TextAlignment = settings.TeleprompterAlignment;
                TeleprompterState.WidthPercent = settings.TeleprompterWidthPercent;
                TeleprompterState.OpacityPercent = settings.TeleprompterOpacityPercent;
                if (!string.IsNullOrWhiteSpace(settings.TeleprompterBgColorHex)) TeleprompterState.BgColorHex = settings.TeleprompterBgColorHex;
                if (!string.IsNullOrWhiteSpace(settings.TeleprompterTextColorHex)) TeleprompterState.TextColorHex = settings.TeleprompterTextColorHex;
                if (!string.IsNullOrWhiteSpace(settings.TeleprompterFontFamily)) TeleprompterState.FontFamily = settings.TeleprompterFontFamily;
                TeleprompterState.TransparentBg = settings.TeleprompterTransparentBg;
                DataSourcePathOrUrl = settings.DataSourcePathOrUrl ?? "";
                DataSourceAutoRefreshSec = Math.Max(0, settings.DataSourceAutoRefreshSec);
                if (!string.IsNullOrWhiteSpace(settings.CaptionsInputMode)) CaptionsInputMode = settings.CaptionsInputMode;
                CaptionsLanguageCulture = settings.CaptionsLanguageCulture ?? "";
                CaptionsTranslateTo = string.IsNullOrWhiteSpace(settings.CaptionsTranslateTo) ? "off" : settings.CaptionsTranslateTo;
                CaptionsBilingual = settings.CaptionsBilingual;
                CaptionsEngine.TranslateToCode = CaptionsTranslateTo;
                CaptionsEngine.BilingualMode = CaptionsBilingual;
                CaptionsYPercent = Math.Clamp(settings.CaptionsYPercent, 10.0, 98.0);
                CaptionsFontSize = Math.Clamp(settings.CaptionsFontSize, 22.0, 48.0);
                CaptionsOpacityPercent = Math.Clamp(settings.CaptionsOpacityPercent, 25.0, 100.0);
                CaptionsAutoClearSec = Math.Clamp(settings.CaptionsAutoClearSec, 0.0, 15.0);
                if (!string.IsNullOrWhiteSpace(settings.CaptionsTextColorHex)) CaptionsTextColorHex = settings.CaptionsTextColorHex;
                if (!string.IsNullOrWhiteSpace(settings.CaptionsBgColorHex)) CaptionsBgColorHex = settings.CaptionsBgColorHex;
                InitializeCaptionsEngine();
                EnsureTeleprompterPreviewHook();
                EnsureRecordingsBrowserStarted();
                ReplayEngine.MotionFlowInterpolation = settings.ReplayMotionFlow;
                if (ChkReplayMotionFlow != null) ChkReplayMotionFlow.IsChecked = settings.ReplayMotionFlow;
                ColorGradeEngine.LoadAll(settings.SourceColorGrades);
                ColorGradeEngine.PgmAfterDsk = settings.PgmColorGradeAfterDsk;
                if (settings.ExtraCompositeScenes != null && settings.ExtraCompositeScenes.Count > 0)
                {
                    foreach (var scCfg in settings.ExtraCompositeScenes)
                    {
                        AddDynamicCompositeScene(scCfg);
                    }
                }
                if (settings.ExtraSources != null && settings.ExtraSources.Count > 0)
                {
                    foreach (var exCfg in settings.ExtraSources)
                    {
                        AddDynamicExtraSource(exCfg);
                    }
                }
                SyncCompositeSourceFlags();

                // System Audio Setup
                var renderDevices = SystemAudioSource.GetRenderDevices();
                CmbSystemAudioDevice.ItemsSource = renderDevices;
                int sysDevIdx = renderDevices.FindIndex(d => d.DeviceId == settings.SelectedSystemAudioDevice);
                CmbSystemAudioDevice.SelectedIndex = sysDevIdx >= 0 ? sysDevIdx : 0;

                SldSystemAudio.Value = settings.AudioLevelSystemAudio;
                SystemAudioLevel = (float)settings.AudioLevelSystemAudio;
                CmbAudioStateSystemAudio.SelectedIndex = (int)settings.AudioStateSystemAudio;
                StateSystemAudio = settings.AudioStateSystemAudio;

                _systemAudioSource.OnAudioLevelArrived = (l, r) =>
                {
                    Application.Current.Dispatcher.BeginInvoke(() =>
                    {
                        double levelL = l * SystemAudioLevel;
                        double levelR = r * SystemAudioLevel;
                        AudioBarSysL.Value = levelL;
                        AudioBarSysR.Value = levelR;

                        bool isSysAudioActive = (StateSystemAudio == AudioState.ON) || (StateSystemAudio == AudioState.AFV && _activeSourceType == 4);
                        if (isSysAudioActive && _activeSourceType == 4)
                        {
                            AudioOutputL.Value = levelL * PgmAudioLevel;
                            AudioOutputR.Value = levelR * PgmAudioLevel;
                        }
                    });
                };

                string? initSysDevId = (CmbSystemAudioDevice.SelectedItem as RenderDeviceInfo)?.DeviceId;
                _systemAudioSource.Start(initSysDevId);
                
                // Populate hidden source keys BEFORE webcam initialization so hidden webcams don't auto-start hardware
                _hiddenSourceKeys.Clear();
                if (settings.HiddenSourceKeys != null)
                {
                    foreach (var k in settings.HiddenSourceKeys)
                    {
                        if (!string.IsNullOrWhiteSpace(k)) _hiddenSourceKeys.Add(k);
                    }
                }

                // Dynamic Webcams
                DynamicWebcams.Clear();
                var linkedMicDeviceIds = new System.Collections.Generic.HashSet<string>();

                for (int i = 0; i < webcamDevices.Count; i++)
                {
                    var devInfo = webcamDevices[i];
                    string displayName = webcamDevices.Count == 1 ? "Webcam" : $"Webcam {i + 1}";
                    var vm = new WebcamInputViewModel(displayName, devInfo.Name, i);
                    vm.PreviewBitmap = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);

                    string levelKey = "Webcam_" + i;
                    if (settings.MicLevels.ContainsKey(levelKey)) vm.AudioLevel = settings.MicLevels[levelKey];
                    if (settings.MicStates.ContainsKey(levelKey)) vm.AudioStateIndex = (int)settings.MicStates[levelKey];

                    var src = new WebcamSource();
                    vm.Source = src;
                    vm.Descriptor = devInfo.Descriptor;

                    src.OnPreviewBufferUpdated = (buf) =>
                    {
                        Application.Current.Dispatcher.BeginInvoke(() =>
                        {
                            vm.PreviewBitmap.WritePixels(new System.Windows.Int32Rect(0, 0, 480, 270), ColorGradeEngine.ApplyToBgra480OrOriginal(vm.DisplayName, buf), 480 * 4, 0);
                            if (_activeSourceType == 5 && _activeWebcam == vm && _bmpOutput != null)
                            {
                                WritePgmPreviewFrame(buf);
                            }
                        });
                    };

                    src.OnPgmBufferUpdated = (buf1080) =>
                    {
                        if (_activeSourceType == 5 && _activeWebcam == vm)
                        {
                            lock (_pgmLock)
                            {
                                if (_latestPgmFrame == null || _latestPgmFrame.Length != 1920 * 1080 * 4)
                                    _latestPgmFrame = new byte[1920 * 1080 * 4];
                                Array.Copy(buf1080, _latestPgmFrame, _latestPgmFrame.Length);
                            }
                        }
                    };

                    src.OnAudioLevelArrived = (l, r) =>
                    {
                        Application.Current.Dispatcher.BeginInvoke(() =>
                        {
                            vm.AudioL = (int)l;
                            vm.AudioR = (int)r;
                        });
                    };

                    if (devInfo.Descriptor != null && !_hiddenSourceKeys.Contains("Webcam:" + displayName))
                    {
                        _ = src.StartAsync(devInfo.Descriptor);
                    }
                    else if (_hiddenSourceKeys.Contains("Webcam:" + displayName))
                    {
                        vm.IsHidden = true;
                    }

                    vm.AvailableAudioDevices = micDevices;
                    string? savedMicId = (settings.WebcamAudioDevices != null && settings.WebcamAudioDevices.TryGetValue(devInfo.Name, out var sId))
                        ? sId
                        : null;
                    string? linkedMic = null;
                    if (!string.IsNullOrWhiteSpace(savedMicId))
                    {
                        if (!string.Equals(savedMicId, "NONE", StringComparison.OrdinalIgnoreCase) &&
                            micDevices.Any(m => string.Equals(m.DeviceId, savedMicId, StringComparison.OrdinalIgnoreCase)))
                        {
                            linkedMic = savedMicId;
                        }
                    }
                    else
                    {
                        linkedMic = FindWebcamAudioDevice(devInfo.Name, micDevices, linkedMicDeviceIds);
                    }

                    vm.SetInitialAudioDeviceId(linkedMic ?? "NONE");
                    if (!string.IsNullOrEmpty(linkedMic))
                    {
                        linkedMicDeviceIds.Add(linkedMic);
                        src.StartAudio(linkedMic, displayName);
                    }

                    DynamicWebcams.Add(vm);

                    var template = (DataTemplate)FindResource("WebcamTileTemplate");
                    var tile = (UIElement)template.LoadContent();
                    if (tile is FrameworkElement fe) fe.DataContext = vm;
                    SwitcherPanel.Children.Add(tile);
                }

                if (DynamicWebcams.Count > 0 && _activeWebcam == null)
                {
                    _activeWebcam = DynamicWebcams[0];
                }

                _activeMics.Clear();
                if (CmbMicDevice != null)
                {
                    _isRefreshingMicList = true;
                    try
                    {
                        CmbMicDevice.ItemsSource = micDevices;
                        int micIdx = -1;
                        if (string.Equals(settings.SelectedMicDevice, "NONE", StringComparison.OrdinalIgnoreCase))
                        {
                            micIdx = 0;
                        }
                        else if (!string.IsNullOrEmpty(settings.SelectedMicDevice))
                        {
                            micIdx = micDevices.FindIndex(d => d.DeviceNumber >= 0 && d.DeviceId == settings.SelectedMicDevice);
                        }
                        else
                        {
                            micIdx = micDevices.FindIndex(d => d.DeviceNumber >= 0 && !linkedMicDeviceIds.Contains(d.DeviceId));
                        }
                        CmbMicDevice.SelectedIndex = micIdx >= 0 ? micIdx : 0;
                    }
                    finally
                    {
                        _isRefreshingMicList = false;
                    }
                }

                double micLevel = settings.AudioLevelMic;
                AudioState micState = settings.AudioStateMic == AudioState.OFF ? AudioState.OFF : AudioState.ON;
                DynamicMicLevels["MainMic"] = (float)micLevel;
                DynamicMicStates["MainMic"] = micState;
                if (SldMicAudio != null) SldMicAudio.Value = micLevel;
                if (CmbAudioStateMic != null) CmbAudioStateMic.SelectedIndex = micState == AudioState.OFF ? 1 : 0;

                var initMic = CmbMicDevice?.SelectedItem as MicDeviceInfo;
                string? initMicDevId = (initMic != null && initMic.DeviceNumber >= 0) ? initMic.DeviceId : null;
                StartSelectedMic(initMicDevId);
                
                if (TxtStreamServerUrl != null) TxtStreamServerUrl.Text = string.IsNullOrWhiteSpace(settings.YouTubeServerUrl) ? "rtmp://a.rtmp.youtube.com/live2/" : settings.YouTubeServerUrl;
                TxtStreamKey.Text = settings.YouTubeStreamKey;
                YtStreamer.OnLog = Log;
                if (TxtStreamServerUrl2 != null) TxtStreamServerUrl2.Text = string.IsNullOrWhiteSpace(settings.YouTubeServerUrl2) ? "rtmp://a.rtmp.youtube.com/live2/" : settings.YouTubeServerUrl2;
                if (TxtStreamKey2 != null) TxtStreamKey2.Text = settings.YouTubeStreamKey2 ?? "";
                YtStreamer2.OnLog = Log;
                if (TxtFbServerUrl != null) TxtFbServerUrl.Text = string.IsNullOrWhiteSpace(settings.FacebookServerUrl) ? "rtmps://live-api-s.facebook.com:443/rtmp/" : settings.FacebookServerUrl;
                if (TxtFbStreamKey != null) TxtFbStreamKey.Text = settings.FacebookStreamKey ?? "";
                FbStreamer.OnLog = Log;
                LclRecorder.OnLog = Log;
                IsoRecorder.OnLog = Log;
                NdiOut.OnLog = Log;
                VirtualCamOut.OnLog = Log;
                Task.Run(() => VirtualCamSender.EnsureFriendlyName());
                ReplayEngine.OnLog = Log;
                SpoutOut.OnLog = Log;
                UdpOut.OnLog = Log;
                HlsOut.OnLog = Log;
                UdpOut.OnStateChanged = (on) => Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    if (!on) { ApplyOutputButtonStyle(BtnUdp, false, "STOP UDP", "START UDP"); if (TxtUdpUrl != null) TxtUdpUrl.IsEnabled = true; }
                });
                HlsOut.OnStateChanged = (on) => Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    if (!on) { ApplyOutputButtonStyle(BtnHls, false, "STOP HLS STREAM", "START HLS STREAM"); if (TxtHlsPort != null) TxtHlsPort.IsEnabled = true; }
                });
                if (TxtSpoutName != null) TxtSpoutName.Text = string.IsNullOrWhiteSpace(settings.SpoutSenderName) ? "DeckLink Switcher PGM" : settings.SpoutSenderName;
                if (TxtUdpUrl != null) TxtUdpUrl.Text = string.IsNullOrWhiteSpace(settings.UdpOutputUrl) ? "udp://239.255.0.1:5000?pkt_size=1316" : settings.UdpOutputUrl;
                if (TxtHlsPort != null) TxtHlsPort.Text = (settings.HlsPort > 0 ? settings.HlsPort : 25100).ToString();
                VisualizerEngine.Style = (VisualizerStyle)Math.Clamp(settings.VisualizerStyle, 0, 2);
                VisualizerEngine.LabelText = settings.VisualizerLabel ?? "LIVE AUDIO";
                VisualizerEngine.PrimaryColorHex = string.IsNullOrWhiteSpace(settings.VisualizerColorHex) ? "#38BDF8" : settings.VisualizerColorHex;
                VisualizerEngine.PosXPercent = Math.Clamp(settings.VisualizerPosXPercent, 0, 100);
                VisualizerEngine.PosYPercent = Math.Clamp(settings.VisualizerPosYPercent, 0, 100);
                VisualizerEngine.ScalePercent = Math.Clamp(settings.VisualizerScalePercent > 0 ? settings.VisualizerScalePercent : 100, 40, 200);
                VisualizerEngine.SensitivityPercent = Math.Clamp(settings.VisualizerSensitivityPercent > 0 ? settings.VisualizerSensitivityPercent : 130, 40, 260);
                VisualizerEngine.OpacityPercent = Math.Clamp(settings.VisualizerOpacityPercent > 0 ? settings.VisualizerOpacityPercent : 92, 20, 100);
                SetVisualizerOverlayActiveState(settings.VisualizerEnabled);
                byte[]? replayPreviewBgra = null;
                ReplayEngine.OnVideoFrame = (uyvy) =>
                {
                    if (uyvy == null || LatestReplayUyvy == null) return;
                    lock (_pgmLock)
                    {
                        Buffer.BlockCopy(uyvy, 0, LatestReplayUyvy, 0, Math.Min(uyvy.Length, LatestReplayUyvy.Length));
                    }
                    if (_activeSourceType == 12)
                    {
                        replayPreviewBgra ??= new byte[480 * 270 * 4];
                        ConvertUyvy1080ToBgra480(uyvy, replayPreviewBgra);
                        var frameCopy = (byte[])replayPreviewBgra.Clone();
                        Application.Current?.Dispatcher.BeginInvoke(() => WritePgmPreviewFrame(frameCopy));
                    }
                };
                ReplayEngine.OnReplayEnded = () =>
                {
                    Application.Current?.Dispatcher.BeginInvoke(() =>
                    {
                        if (ReplayEngine.AutoReturnToLive && _activeSourceType == 12)
                        {
                            RestorePreReplaySource();
                            TxtStatus.Text = "Instant Replay finished — returned to live.";
                        }
                        UpdateReplayTelemetry();
                    });
                };
                SrtOut.OnLog = Log;
                SrtOut.OnStateChanged = (isStreaming) => Application.Current.Dispatcher.BeginInvoke(() => UpdateSrtUiState(isStreaming));
                TxtNdiName.Text = string.IsNullOrWhiteSpace(settings.NdiStreamName) ? "DeckLink Switcher - Program" : settings.NdiStreamName;
                DeckLinkFillKeyMode = settings.DeckLinkFillKeyMode;
                NdiOut.FillKeyAlphaMode = settings.NdiFillKeyMode;
                OutputManager.RecordCleanFeed = settings.RecordCleanFeed;
                OutputManager.NdiCleanFeed = settings.NdiCleanFeed && !settings.NdiFillKeyMode;
                OutputManager.OmtCleanFeed = settings.OmtCleanFeed;
                OutputManager.FrameServerCleanFeed = settings.FsOutCleanFeed && !settings.FsOutFillKeyAlpha;
                FrameServerOut.FillKeyAlphaMode = settings.FsOutFillKeyAlpha;
                FsOverlayOpacityPercent = Math.Clamp(settings.FsOverlayOpacityPercent > 0 ? settings.FsOverlayOpacityPercent : 100.0, 10.0, 100.0);
                if (CmbFsOverlayChannels != null && !string.IsNullOrWhiteSpace(settings.FsOverlayChannel))
                    CmbFsOverlayChannels.Text = settings.FsOverlayChannel;
                if (SldFsOverlayOpacity != null) SldFsOverlayOpacity.Value = FsOverlayOpacityPercent;
                if (TxtFsOverlayOpacityVal != null) TxtFsOverlayOpacityVal.Text = $"{(int)Math.Round(FsOverlayOpacityPercent)}%";
                if (CmbFsOutChannel != null && !string.IsNullOrWhiteSpace(settings.FsOutChannel))
                    CmbFsOutChannel.Text = settings.FsOutChannel;
                if (ChkFsOutFillKeyAlpha != null) ChkFsOutFillKeyAlpha.IsChecked = settings.FsOutFillKeyAlpha;
                if (ChkFsOutCleanFeed != null) ChkFsOutCleanFeed.IsChecked = OutputManager.FrameServerCleanFeed;
                CompositeSceneCompositor.ActiveSpeakerGlowEnabled = settings.ActiveSpeakerGlowEnabled;
                InitializeLocalCg();
                LoadFillKeyDskSettings(settings);
                DskLayerOrderManager.SetOrder(settings.DskLayerOrder);
                ApplyDskLayerOrderToPgmPreview();
                if (ChkDeckLinkFillKey != null) ChkDeckLinkFillKey.IsChecked = settings.DeckLinkFillKeyMode;
                if (ChkNdiFillKey != null) ChkNdiFillKey.IsChecked = settings.NdiFillKeyMode;
                if (ChkRecCleanFeed != null) ChkRecCleanFeed.IsChecked = settings.RecordCleanFeed;
                if (ChkNdiCleanFeed != null) ChkNdiCleanFeed.IsChecked = OutputManager.NdiCleanFeed;
                if (ChkOmtCleanFeed != null) ChkOmtCleanFeed.IsChecked = OutputManager.OmtCleanFeed;
                YtStreamer.AutoReconnectEnabled = settings.StreamAutoReconnect;
                YtStreamer2.AutoReconnectEnabled = settings.StreamAutoReconnect;
                FbStreamer.AutoReconnectEnabled = settings.StreamAutoReconnect;
                SrtOut.AutoReconnectEnabled = settings.StreamAutoReconnect;
                YtStreamer.AdaptiveBitrateEnabled = settings.StreamAdaptiveBitrate;
                YtStreamer2.AdaptiveBitrateEnabled = settings.StreamAdaptiveBitrate;
                FbStreamer.AdaptiveBitrateEnabled = settings.StreamAdaptiveBitrate;
                SrtOut.AdaptiveBitrateEnabled = settings.StreamAdaptiveBitrate;
                if (ChkStreamAutoReconnect != null) ChkStreamAutoReconnect.IsChecked = settings.StreamAutoReconnect;
                if (ChkStreamAdaptiveBitrate != null) ChkStreamAdaptiveBitrate.IsChecked = settings.StreamAdaptiveBitrate;
                InitializeHardwareEncoderUi(settings.HardwareEncoderMode);
                RefreshShowProfileButtonLabel(settings.ActiveShowProfileName);
                AudioDspManager.LoadFromSettings(settings);

                // Initialize SRT UI
                _isUpdatingSrtUrl = true;
                try
                {
                    if (CmbSrtMode != null)
                    {
                        foreach (ComboBoxItem item in CmbSrtMode.Items)
                        {
                            if (string.Equals(item.Content?.ToString(), settings.SrtMode, StringComparison.OrdinalIgnoreCase))
                            {
                                CmbSrtMode.SelectedItem = item;
                                break;
                            }
                        }
                    }
                    if (TxtSrtHost != null) TxtSrtHost.Text = string.IsNullOrWhiteSpace(settings.SrtHost) ? "127.0.0.1" : settings.SrtHost;
                    if (TxtSrtPort != null) TxtSrtPort.Text = settings.SrtPort > 0 ? settings.SrtPort.ToString() : "9000";
                    if (TxtSrtLatency != null) TxtSrtLatency.Text = settings.SrtLatencyMs >= 0 ? settings.SrtLatencyMs.ToString() : "200";
                    if (TxtSrtPassphrase != null) TxtSrtPassphrase.Text = settings.SrtPassphrase ?? "";
                    if (TxtSrtStreamId != null) TxtSrtStreamId.Text = settings.SrtStreamId ?? "";
                    if (TxtSrtUrl != null)
                    {
                        TxtSrtUrl.Text = !string.IsNullOrWhiteSpace(settings.SrtUrl) ? settings.SrtUrl : BuildSrtUrl();
                    }
                }
                finally
                {
                    _isUpdatingSrtUrl = false;
                }

                if (TxtWebRemotePort != null)
                    TxtWebRemotePort.Text = (settings.WebRemotePort >= 1024 && settings.WebRemotePort <= 65535 ? settings.WebRemotePort : 25000).ToString();
                if (settings.WebRemoteEnabled)
                    StartWebRemote();
                
                // Initialize recording profiles
                var profiles = new[]
                {
                    new RecordingProfileDefinition("XDCAM HD422", ".mxf", "-c:v mpeg2video -pix_fmt yuv422p -b:v 50000k -minrate 50000k -maxrate 50000k -bufsize 17825792 -rc_init_occupancy 17825792 -g 12 -bf 2 -flags +ildct+ilme -top 1 -qmin 1 -qmax 12 -dc 10 -intra_vlc 1 -color_primaries bt709 -color_trc bt709 -colorspace bt709 -c:a pcm_s16le -ar 48000 -ac 2", null, "XDCAM_HD422"),
                    new RecordingProfileDefinition("XDCAM Sony Compatible", ".mxf", "-c:v mpeg2video -pix_fmt yuv422p -b:v 50000k -minrate 50000k -maxrate 50000k -bufsize 17825792 -rc_init_occupancy 17825792 -g 12 -bf 2 -mpv_flags +strict_gop -sc_threshold 1000000000 -flags +ildct+ilme -top 1 -qmin 1 -qmax 12 -dc 10 -intra_vlc 1 -non_linear_quant 1 -tag:v xd5c -c:a pcm_s24le -ar 48000 -signal_standard smpte274m", null, "xdcamhd422_sony_compatible", useDualMonoAudio: true),
                    new RecordingProfileDefinition("MP4 High Quality", ".mp4", "-c:v libx264 -preset veryfast -crf 18 -pix_fmt yuv420p -profile:v high -c:a aac -b:a 192k -ar 48000 -ac 2", null, "MP4_High"),
                    new RecordingProfileDefinition("MP4 Low Bitrate", ".mp4", "-c:v libx264 -preset veryfast -crf 24 -pix_fmt yuv420p -profile:v high -c:a aac -b:a 128k -ar 48000 -ac 2", null, "MP4_Low"),
                    new RecordingProfileDefinition("TS H.264 High Quality", ".ts", "-c:v libx264 -preset veryfast -crf 20 -pix_fmt yuv420p -profile:v high -c:a aac -b:a 192k -ar 48000 -ac 2", null, "TS_H264_High"),
                    new RecordingProfileDefinition("TS H.264 Low Bitrate", ".ts", "-c:v libx264 -preset veryfast -crf 25 -pix_fmt yuv420p -profile:v high -c:a aac -b:a 128k -ar 48000 -ac 2", null, "TS_H264_Low"),
                    new RecordingProfileDefinition("TS MPEG-2 4:2:2 50M", ".ts", "-c:v mpeg2video -pix_fmt yuv422p -b:v 50000k -minrate 50000k -maxrate 50000k -bufsize 17825792 -g 12 -bf 2 -flags +ildct+ilme -top 1 -qmin 1 -qmax 12 -dc 10 -intra_vlc 1 -color_primaries bt709 -color_trc bt709 -colorspace bt709 -c:a mp2 -b:a 384k -ar 48000 -ac 2", null, "TS_MPEG2_50M"),
                    new RecordingProfileDefinition("ProRes Proxy (Small)", ".mov", "-c:v prores_ks -profile:v 0 -pix_fmt yuv422p10le -vendor apl0 -bits_per_mb 400 -c:a pcm_s16le -ar 48000", null, "ProRes_Proxy"),
                    new RecordingProfileDefinition("ProRes LT (Light)", ".mov", "-c:v prores_ks -profile:v 1 -pix_fmt yuv422p10le -vendor apl0 -bits_per_mb 1000 -c:a pcm_s16le -ar 48000", null, "ProRes_LT"),
                    new RecordingProfileDefinition("ProRes 422 (Medium)", ".mov", "-c:v prores_ks -profile:v 2 -pix_fmt yuv422p10le -vendor apl0 -bits_per_mb 1600 -c:a pcm_s16le -ar 48000", null, "ProRes_422"),
                    new RecordingProfileDefinition("ProRes 422 HQ (High)", ".mov", "-c:v prores_ks -profile:v 3 -pix_fmt yuv422p10le -vendor apl0 -bits_per_mb 2400 -c:a pcm_s16le -ar 48000", null, "ProRes_422_HQ"),
                    new RecordingProfileDefinition("MP4 4K H.264 (NVENC)", ".mp4", "-c:v h264_nvenc -preset p4 -cq 22 -pix_fmt yuv420p -r 25 -c:a aac -b:a 256k -ar 48000 -ac 2", null, "4K_H264_NVENC"),
                    new RecordingProfileDefinition("MP4 4K HEVC (NVENC)", ".mp4", "-c:v hevc_nvenc -preset p4 -cq 24 -pix_fmt yuv420p -r 25 -c:a aac -b:a 256k -ar 48000 -ac 2", null, "4K_HEVC_NVENC"),
                    new RecordingProfileDefinition("MP4 4K H.264 (CPU)", ".mp4", "-c:v libx264 -preset veryfast -crf 20 -pix_fmt yuv420p -profile:v high -r 25 -c:a aac -b:a 256k -ar 48000 -ac 2", null, "4K_H264_CPU"),
                    new RecordingProfileDefinition("MP4 4K HEVC (CPU)", ".mp4", "-c:v libx265 -preset veryfast -crf 24 -pix_fmt yuv420p -r 25 -c:a aac -b:a 256k -ar 48000 -ac 2", null, "4K_HEVC_CPU"),
                    new RecordingProfileDefinition("ProRes 4K 422", ".mov", "-c:v prores_ks -profile:v 2 -pix_fmt yuv422p10le -vendor apl0 -bits_per_mb 1600 -c:a pcm_s16le -ar 48000", null, "ProRes_4K_422"),
                    new RecordingProfileDefinition("ProRes 4K 422 HQ", ".mov", "-c:v prores_ks -profile:v 3 -pix_fmt yuv422p10le -vendor apl0 -bits_per_mb 2400 -c:a pcm_s16le -ar 48000", null, "ProRes_4K_422_HQ"),
                    new RecordingProfileDefinition("DNxHD 36 (Proxy)", ".mxf", "-c:v dnxhd -b:v 36M -pix_fmt yuv422p -c:a pcm_s16le -ar 48000", null, "DNxHD_36"),
                    new RecordingProfileDefinition("DNxHD 120 (Standard)", ".mxf", "-c:v dnxhd -b:v 120M -pix_fmt yuv422p -c:a pcm_s16le -ar 48000", null, "DNxHD_120"),
                    new RecordingProfileDefinition("DNxHD 185 (High)", ".mxf", "-c:v dnxhd -b:v 185M -pix_fmt yuv422p -c:a pcm_s16le -ar 48000", null, "DNxHD_185"),
                    new RecordingProfileDefinition("DNxHD 185x (10-bit)", ".mxf", "-c:v dnxhd -b:v 185M -pix_fmt yuv422p10le -c:a pcm_s16le -ar 48000", null, "DNxHD_185x")
                };

                foreach (var p in profiles)
                {
                    CmbRecordingProfile.Items.Add(p);
                    CmbIsoProfile?.Items.Add(p);
                    if (p.DisplayName == settings.SelectedRecordingProfile ||
                        p.FileNameSuffix == settings.SelectedRecordingProfile ||
                        (p.DisplayName == "XDCAM Sony Compatible" && settings.SelectedRecordingProfile == "xdcamhd422_sony_compatible"))
                    {
                        CmbRecordingProfile.SelectedItem = p;
                    }
                    if (CmbIsoProfile != null && (p.DisplayName == settings.IsoRecordingProfile || p.FileNameSuffix == settings.IsoRecordingProfile))
                    {
                        CmbIsoProfile.SelectedItem = p;
                    }
                }
                if (CmbRecordingProfile.SelectedIndex == -1 && CmbRecordingProfile.Items.Count > 0)
                {
                    CmbRecordingProfile.SelectedIndex = 0;
                }
                if (CmbMp4LowBitrate != null)
                {
                    string savedBr = string.IsNullOrWhiteSpace(settings.Mp4LowBitrate) ? "Auto (CRF 24)" : settings.Mp4LowBitrate;
                    foreach (ComboBoxItem item in CmbMp4LowBitrate.Items)
                    {
                        if (string.Equals(item.Content?.ToString(), savedBr, StringComparison.OrdinalIgnoreCase))
                        {
                            CmbMp4LowBitrate.SelectedItem = item;
                            break;
                        }
                    }
                }
                UpdateMp4LowBitrateUiState();
                if (CmbIsoProfile != null && CmbIsoProfile.SelectedIndex == -1 && CmbIsoProfile.Items.Count > 0)
                {
                    CmbIsoProfile.SelectedIndex = 0;
                }
                
                TxtRecordingDirectory.Text = settings.RecordingDirectory;
                if (TxtIsoDirectory != null)
                {
                    TxtIsoDirectory.Text = string.IsNullOrWhiteSpace(settings.IsoRecordingDirectory)
                        ? settings.RecordingDirectory
                        : settings.IsoRecordingDirectory;
                }
                IsoRecordingSourceKey = string.IsNullOrWhiteSpace(settings.IsoRecordingSource) ? "Input 1" : settings.IsoRecordingSource;
                IsoRecordingAudioKey = string.IsNullOrWhiteSpace(settings.IsoRecordingAudio) ? "Follow Video Source" : settings.IsoRecordingAudio;
                if (CmbIsoSource != null)
                {
                    CmbIsoSource_DropDownOpened(null, EventArgs.Empty);
                    CmbIsoSource.SelectedItem = IsoRecordingSourceKey;
                    if (CmbIsoSource.SelectedIndex < 0 && CmbIsoSource.Items.Count > 0) CmbIsoSource.SelectedIndex = 0;
                }
                if (CmbIsoAudio != null)
                {
                    CmbIsoAudio_DropDownOpened(null, EventArgs.Empty);
                    CmbIsoAudio.SelectedItem = IsoRecordingAudioKey;
                    if (CmbIsoAudio.SelectedIndex < 0 && CmbIsoAudio.Items.Count > 0) CmbIsoAudio.SelectedIndex = 0;
                }
                Yt2SourceKey = string.IsNullOrWhiteSpace(settings.YouTube2Source) ? "PGM" : settings.YouTube2Source;
                Yt2AudioKey = string.IsNullOrWhiteSpace(settings.YouTube2Audio) ? "Follow Video Source" : settings.YouTube2Audio;
                if (CmbYt2Source != null)
                {
                    CmbYt2Source_DropDownOpened(null, EventArgs.Empty);
                    CmbYt2Source.SelectedItem = Yt2SourceKey;
                    if (CmbYt2Source.SelectedIndex < 0 && CmbYt2Source.Items.Count > 0) CmbYt2Source.SelectedIndex = 0;
                }
                if (CmbYt2Audio != null)
                {
                    CmbYt2Audio_DropDownOpened(null, EventArgs.Empty);
                    CmbYt2Audio.SelectedItem = Yt2AudioKey;
                    if (CmbYt2Audio.SelectedIndex < 0 && CmbYt2Audio.Items.Count > 0) CmbYt2Audio.SelectedIndex = 0;
                }
                ReplaySourceKey = string.IsNullOrWhiteSpace(settings.InstantReplaySource) ? "Input 1" : settings.InstantReplaySource;
                if (CmbReplaySource != null)
                {
                    CmbReplaySource_DropDownOpened(null, EventArgs.Empty);
                    CmbReplaySource.SelectedItem = ReplaySourceKey;
                    if (CmbReplaySource.SelectedIndex < 0 && CmbReplaySource.Items.Count > 0) CmbReplaySource.SelectedIndex = 0;
                }

                if (TxtIsoRecordingIntervalSec != null)
                {
                    TxtIsoRecordingIntervalSec.Text = Math.Max(1, settings.IsoRecordingIntervalSeconds > 0 ? settings.IsoRecordingIntervalSeconds : 60).ToString();
                }
                if (CmbIsoRecordingMode != null)
                {
                    string isoModeText = string.IsNullOrWhiteSpace(settings.IsoRecordingMode) ? "Infinite Record" : settings.IsoRecordingMode;
                    foreach (ComboBoxItem item in CmbIsoRecordingMode.Items)
                    {
                        if (string.Equals(item.Content?.ToString(), isoModeText, StringComparison.OrdinalIgnoreCase))
                        {
                            CmbIsoRecordingMode.SelectedItem = item;
                            break;
                        }
                    }
                }
                UpdateIsoUiLockedState();

                if (TxtRecordingIntervalSec != null)
                {
                    TxtRecordingIntervalSec.Text = Math.Max(1, settings.RecordingIntervalSeconds > 0 ? settings.RecordingIntervalSeconds : 60).ToString();
                }
                if (CmbRecordingMode != null)
                {
                    string modeText = string.IsNullOrWhiteSpace(settings.RecordingMode) ? "Infinite Record" : settings.RecordingMode;
                    foreach (ComboBoxItem item in CmbRecordingMode.Items)
                    {
                        if (string.Equals(item.Content?.ToString(), modeText, StringComparison.OrdinalIgnoreCase))
                        {
                            CmbRecordingMode.SelectedItem = item;
                            break;
                        }
                    }
                }
                UpdateRecordingModeUiState();

                // Restore PGM Logo Overlay settings
                _isUpdatingLogoUi = true;
                try
                {
                    LogoSizePercent = settings.LogoSizePercent > 0 ? Math.Clamp(settings.LogoSizePercent, 3.0, 50.0) : 15.0;
                    LogoOpacityPercent = settings.LogoOpacityPercent > 0 ? Math.Clamp(settings.LogoOpacityPercent, 10.0, 100.0) : 100.0;
                    LogoXPercent = Math.Clamp(settings.LogoXPercent, 0.0, 100.0);
                    LogoYPercent = Math.Clamp(settings.LogoYPercent, 0.0, 100.0);

                    if (SldLogoSize != null) SldLogoSize.Value = LogoSizePercent;
                    if (TxtLogoSizeVal != null) TxtLogoSizeVal.Text = $"{(int)Math.Round(LogoSizePercent)}%";
                    if (SldLogoOpacity != null) SldLogoOpacity.Value = LogoOpacityPercent;
                    if (TxtLogoOpacityVal != null) TxtLogoOpacityVal.Text = $"{(int)Math.Round(LogoOpacityPercent)}%";
                    if (SldLogoX != null) SldLogoX.Value = LogoXPercent;
                    if (TxtLogoXVal != null) TxtLogoXVal.Text = $"{(int)Math.Round(LogoXPercent)}%";
                    if (SldLogoY != null) SldLogoY.Value = LogoYPercent;
                    if (TxtLogoYVal != null) TxtLogoYVal.Text = $"{(int)Math.Round(LogoYPercent)}%";

                    if (CmbLogoPosition != null && !string.IsNullOrWhiteSpace(settings.LogoPositionPreset))
                    {
                        foreach (ComboBoxItem item in CmbLogoPosition.Items)
                        {
                            if (string.Equals(item.Content?.ToString(), settings.LogoPositionPreset, StringComparison.OrdinalIgnoreCase))
                            {
                                CmbLogoPosition.SelectedItem = item;
                                break;
                            }
                        }
                    }

                    LogoSequenceFps = Math.Clamp(settings.LogoSequenceFps > 0 ? settings.LogoSequenceFps : 25, 1, 120);
                    if (CmbLogoSeqFps != null)
                    {
                        string fpsText = LogoSequenceFps.ToString();
                        foreach (ComboBoxItem item in CmbLogoSeqFps.Items)
                        {
                            if (string.Equals(item.Content?.ToString(), fpsText, StringComparison.Ordinal))
                            {
                                CmbLogoSeqFps.SelectedItem = item;
                                break;
                            }
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(settings.LogoFilePath) && (File.Exists(settings.LogoFilePath) || Directory.Exists(settings.LogoFilePath)))
                    {
                        LoadLogoFromFile(settings.LogoFilePath);
                    }

                    SetLogoOverlayActiveState(settings.LogoOverlayEnabled && CurrentLogoOverlay != null);

                    if (ChkLoopMedia != null) ChkLoopMedia.IsChecked = settings.MediaLoop;
                    _mediaPlaylist.Clear();
                    if (settings.MediaPlaylist != null)
                    {
                        foreach (var p in settings.MediaPlaylist)
                            if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) _mediaPlaylist.Add(p);
                    }
                    _mediaPlaylistAutoAdvance = settings.MediaPlaylistAutoAdvance;
                    _mediaPlaylistIndex = (_mediaPlaylist.Count > 0)
                        ? Math.Clamp(settings.MediaPlaylistIndex, 0, _mediaPlaylist.Count - 1)
                        : 0;
                    UpdateMediaPlaylistUi();

                    if (!string.IsNullOrWhiteSpace(settings.LastMediaFile) && File.Exists(settings.LastMediaFile))
                    {
                        _lastMediaFile = settings.LastMediaFile;
                        long resumeMs = Math.Max(0, settings.LastMediaTimeMs);
                        if (string.Equals(settings.LastMediaPlayState, "Stopped", StringComparison.OrdinalIgnoreCase))
                        {
                            _isMediaPaused = false;
                            UpdateMediaPauseButton();
                        }
                        else if (string.Equals(settings.LastMediaPlayState, "Playing", StringComparison.OrdinalIgnoreCase))
                        {
                            _isMediaPaused = false;
                            UpdateMediaPauseButton();
                            _mediaSource?.Play(_lastMediaFile, ShouldLoopSingleClip(), resumeMs);
                        }
                        else
                        {
                            _isMediaPaused = true;
                            UpdateMediaPauseButton();
                            _mediaSource?.Cue(_lastMediaFile, ShouldLoopSingleClip(), resumeMs);
                        }
                    }

                    if (!string.IsNullOrEmpty(settings.HtmlSourceUrl) && TxtHtmlSourceUrl != null)
                        TxtHtmlSourceUrl.Text = settings.HtmlSourceUrl;
                    if (CmbAudioStateHtml != null)
                        CmbAudioStateHtml.SelectedIndex = (int)settings.AudioStateHtml;
                    StateHtml = settings.AudioStateHtml;

                    if (!string.IsNullOrEmpty(settings.HtmlOverlayUrl) && TxtHtmlOverlayUrl != null)
                        TxtHtmlOverlayUrl.Text = settings.HtmlOverlayUrl;
                    _pendingHtmlOverlayEnabled = settings.HtmlOverlayEnabled;
                    HtmlOverlayOpacityPercent = settings.HtmlOverlayOpacityPercent > 0 ? Math.Clamp(settings.HtmlOverlayOpacityPercent, 10.0, 100.0) : 100.0;
                    if (SldHtmlOverlayOpacity != null) SldHtmlOverlayOpacity.Value = HtmlOverlayOpacityPercent;
                    if (TxtHtmlOverlayOpacityVal != null) TxtHtmlOverlayOpacityVal.Text = $"{(int)Math.Round(HtmlOverlayOpacityPercent)}%";
                    SetHtmlOverlayActiveState(false);

                    _pendingNdiOverlaySourceName = settings.NdiOverlaySourceName;
                    NdiOverlayOpacityPercent = settings.NdiOverlayOpacityPercent > 0 ? Math.Clamp(settings.NdiOverlayOpacityPercent, 10.0, 100.0) : 100.0;
                    if (SldNdiOverlayOpacity != null) SldNdiOverlayOpacity.Value = NdiOverlayOpacityPercent;
                    if (TxtNdiOverlayOpacityVal != null) TxtNdiOverlayOpacityVal.Text = $"{(int)Math.Round(NdiOverlayOpacityPercent)}%";
                    SetNdiOverlayActiveState(false);

                    TickerText = string.IsNullOrEmpty(settings.TickerText) ? "BREAKING NEWS  •  Welcome to the live broadcast  •  " : settings.TickerText;
                    TickerSpeedPx = Math.Clamp(settings.TickerSpeedPx > 0 ? settings.TickerSpeedPx : 140.0, 40.0, 360.0);
                    TickerFontSize = Math.Clamp(settings.TickerFontSize > 0 ? settings.TickerFontSize : 32.0, 20.0, 60.0);
                    TickerYPercent = Math.Clamp(settings.TickerYPercent, 0.0, 100.0);
                    TickerOpacityPercent = Math.Clamp(settings.TickerOpacityPercent > 0 ? settings.TickerOpacityPercent : 90.0, 20.0, 100.0);
                    TickerBgColorHex = string.IsNullOrWhiteSpace(settings.TickerBgColorHex) ? "#0F172A" : settings.TickerBgColorHex;
                    TickerTextColorHex = string.IsNullOrWhiteSpace(settings.TickerTextColorHex) ? "#FFFFFF" : settings.TickerTextColorHex;

                    _tickerItems.Clear();
                    if (settings.TickerItems != null && settings.TickerItems.Count > 0)
                    {
                        foreach (var item in settings.TickerItems)
                            _tickerItems.Add(new TickerItemRow { IsSelected = item.IsSelected, Text = item.Text ?? "" });
                    }
                    else
                    {
                        _tickerItems.Add(new TickerItemRow { IsSelected = true, Text = "BREAKING NEWS" });
                        _tickerItems.Add(new TickerItemRow { IsSelected = true, Text = "Welcome to the live broadcast" });
                    }

                    SyncTickerTextFromGrid(saveSettings: false);
                    SetTickerOverlayActiveState(settings.TickerEnabled);

                    BreakingNewsBadgeText = string.IsNullOrWhiteSpace(settings.BreakingNewsBadgeText) ? "BREAKING NEWS" : settings.BreakingNewsBadgeText;
                    BreakingNewsBadgeColorHex = string.IsNullOrWhiteSpace(settings.BreakingNewsBadgeColorHex) ? "#DC2626" : settings.BreakingNewsBadgeColorHex;
                    BreakingNewsBgColorHex = string.IsNullOrWhiteSpace(settings.BreakingNewsBgColorHex) ? "#0F172A" : settings.BreakingNewsBgColorHex;
                    BreakingNewsTextColorHex = string.IsNullOrWhiteSpace(settings.BreakingNewsTextColorHex) ? "#FFFFFF" : settings.BreakingNewsTextColorHex;
                    BreakingNewsHoldSeconds = Math.Clamp(settings.BreakingNewsHoldSeconds > 0 ? settings.BreakingNewsHoldSeconds : 5.0, 2.0, 20.0);
                    BreakingNewsFontSize = Math.Clamp(settings.BreakingNewsFontSize > 0 ? settings.BreakingNewsFontSize : 30.0, 20.0, 60.0);
                    BreakingNewsYPercent = Math.Clamp(settings.BreakingNewsYPercent, 0.0, 100.0);
                    BreakingNewsOpacityPercent = Math.Clamp(settings.BreakingNewsOpacityPercent > 0 ? settings.BreakingNewsOpacityPercent : 95.0, 20.0, 100.0);

                    _breakingNewsItems.Clear();
                    if (settings.BreakingNewsItems != null && settings.BreakingNewsItems.Count > 0)
                    {
                        foreach (var item in settings.BreakingNewsItems)
                            _breakingNewsItems.Add(new TickerItemRow { IsSelected = item.IsSelected, Text = item.Text ?? "" });
                    }
                    else
                    {
                        _breakingNewsItems.Add(new TickerItemRow { IsSelected = true, Text = "Major live broadcast update in progress" });
                    }
                    SyncBreakingNewsFromGrid(saveSettings: false);
                    SetBreakingNewsActiveState(settings.BreakingNewsEnabled);

                    ClockShowTime = settings.ClockShowTime;
                    ClockShowDate = settings.ClockShowDate;
                    ClockShowDay = settings.ClockShowDay;
                    ClockTimeFormat = string.IsNullOrWhiteSpace(settings.ClockTimeFormat) ? "hh:mm:ss tt" : settings.ClockTimeFormat;
                    ClockDateFormat = string.IsNullOrWhiteSpace(settings.ClockDateFormat) ? "dd MMM yyyy" : settings.ClockDateFormat;
                    ClockDayFormat = string.IsNullOrWhiteSpace(settings.ClockDayFormat) ? "dddd" : settings.ClockDayFormat;
                    ClockHoldSeconds = Math.Clamp(settings.ClockHoldSeconds > 0 ? settings.ClockHoldSeconds : 3.0, 1.0, 15.0);
                    ClockFontSize = Math.Clamp(settings.ClockFontSize > 0 ? settings.ClockFontSize : 26.0, 18.0, 56.0);
                    ClockXPercent = Math.Clamp(settings.ClockXPercent, 0.0, 100.0);
                    ClockYPercent = Math.Clamp(settings.ClockYPercent, 0.0, 100.0);
                    ClockOpacityPercent = Math.Clamp(settings.ClockOpacityPercent > 0 ? settings.ClockOpacityPercent : 90.0, 20.0, 100.0);
                    ClockBgColorHex = string.IsNullOrWhiteSpace(settings.ClockBgColorHex) ? "#0F172A" : settings.ClockBgColorHex;
                    ClockTextColorHex = string.IsNullOrWhiteSpace(settings.ClockTextColorHex) ? "#FFFFFF" : settings.ClockTextColorHex;
                    RefreshClockOverlayContent(save: false);
                    SetClockOverlayActiveState(settings.ClockEnabled);

                    LowerThirdTitle = settings.LowerThirdTitle ?? "John Doe";
                    LowerThirdSubtitle = settings.LowerThirdSubtitle ?? "Guest Speaker";
                    ClockTimerMode = string.IsNullOrWhiteSpace(settings.ClockTimerMode) ? "Clock" : settings.ClockTimerMode;
                    ClockTimerStartSeconds = Math.Max(0, settings.ClockTimerStartSeconds);
                    ClockTimerSeconds = ClockTimerMode == "CountDown" ? ClockTimerStartSeconds : 0;
                    LowerThirdAccentColorHex = string.IsNullOrWhiteSpace(settings.LowerThirdAccentColorHex) ? "#2563EB" : settings.LowerThirdAccentColorHex;
                    LowerThirdBgColorHex = string.IsNullOrWhiteSpace(settings.LowerThirdBgColorHex) ? "#0F172A" : settings.LowerThirdBgColorHex;
                    LowerThirdTextColorHex = string.IsNullOrWhiteSpace(settings.LowerThirdTextColorHex) ? "#FFFFFF" : settings.LowerThirdTextColorHex;
                    LowerThirdXPercent = Math.Clamp(settings.LowerThirdXPercent, 0.0, 100.0);
                    LowerThirdYPercent = Math.Clamp(settings.LowerThirdYPercent, 0.0, 100.0);
                    LowerThirdScalePercent = Math.Clamp(settings.LowerThirdScalePercent > 0 ? settings.LowerThirdScalePercent : 100.0, 60.0, 150.0);
                    LowerThirdOpacityPercent = Math.Clamp(settings.LowerThirdOpacityPercent > 0 ? settings.LowerThirdOpacityPercent : 92.0, 20.0, 100.0);
                    LowerThirdAutoHideSeconds = Math.Clamp(settings.LowerThirdAutoHideSeconds, 0.0, 30.0);
                    AutoLowerThirdOnCut = settings.AutoLowerThirdOnCut;
                    LowerThirdPresets.Clear();
                    if (settings.LowerThirdPresets != null)
                    {
                        foreach (var p in settings.LowerThirdPresets)
                            LowerThirdPresets.Add(new LowerThirdPresetConfig { Title = p.Title ?? "", Subtitle = p.Subtitle ?? "", LinkedSource = p.LinkedSource ?? "" });
                    }
                    if (settings.LowerThirdSinglePresets != null && settings.LowerThirdSinglePresets.Count > 0)
                    {
                        LowerThirdSinglePresets.Clear();
                        LowerThirdSinglePresets.AddRange(settings.LowerThirdSinglePresets);
                    }
                    RefreshLowerThirdOverlayContent(save: false);
                    SetLowerThirdOverlayActiveState(settings.LowerThirdEnabled);

                    ScoreboardTeamAName = string.IsNullOrWhiteSpace(settings.ScoreboardTeamAName) ? "HOME" : settings.ScoreboardTeamAName;
                    ScoreboardTeamAColorHex = string.IsNullOrWhiteSpace(settings.ScoreboardTeamAColorHex) ? "#DC2626" : settings.ScoreboardTeamAColorHex;
                    ScoreboardTeamAScore = Math.Max(0, settings.ScoreboardTeamAScore);
                    ScoreboardTeamBName = string.IsNullOrWhiteSpace(settings.ScoreboardTeamBName) ? "AWAY" : settings.ScoreboardTeamBName;
                    ScoreboardTeamBColorHex = string.IsNullOrWhiteSpace(settings.ScoreboardTeamBColorHex) ? "#2563EB" : settings.ScoreboardTeamBColorHex;
                    ScoreboardBgColorHex = string.IsNullOrWhiteSpace(settings.ScoreboardBgColorHex) ? "#0F172A" : settings.ScoreboardBgColorHex;
                    ScoreboardTextColorHex = string.IsNullOrWhiteSpace(settings.ScoreboardTextColorHex) ? "#FFFFFF" : settings.ScoreboardTextColorHex;
                    ScoreboardTeamBScore = Math.Max(0, settings.ScoreboardTeamBScore);
                    ScoreboardPeriod = settings.ScoreboardPeriod ?? "1ST";
                    ScoreboardClockStartSeconds = Math.Clamp(settings.ScoreboardClockStartSeconds, 0, 35999);
                    ScoreboardClockSeconds = Math.Clamp(settings.ScoreboardClockSeconds, 0, 35999);
                    ScoreboardClockCountDown = settings.ScoreboardClockCountDown;
                    ScoreboardShowClock = settings.ScoreboardShowClock;
                    ScoreboardXPercent = Math.Clamp(settings.ScoreboardXPercent, 0.0, 100.0);
                    ScoreboardYPercent = Math.Clamp(settings.ScoreboardYPercent, 0.0, 100.0);
                    ScoreboardScalePercent = Math.Clamp(settings.ScoreboardScalePercent > 0 ? settings.ScoreboardScalePercent : 100.0, 60.0, 150.0);
                    ScoreboardOpacityPercent = Math.Clamp(settings.ScoreboardOpacityPercent > 0 ? settings.ScoreboardOpacityPercent : 92.0, 20.0, 100.0);
                    RefreshScoreboardOverlayContent(save: false);
                    SetScoreboardOverlayActiveState(settings.ScoreboardEnabled);

                    PipSource = settings.PipSource ?? "";
                    PipSizePercent = Math.Clamp(settings.PipSizePercent > 0 ? settings.PipSizePercent : 28.0, 12.0, 50.0);
                    PipXPercent = Math.Clamp(settings.PipXPercent, 0.0, 100.0);
                    PipYPercent = Math.Clamp(settings.PipYPercent, 0.0, 100.0);
                    PipBorderPx = Math.Clamp(settings.PipBorderPx, 0.0, 12.0);
                    PipBorderColorHex = string.IsNullOrWhiteSpace(settings.PipBorderColorHex) ? "#FFFFFF" : settings.PipBorderColorHex;
                    PipCropLeft = Math.Clamp(settings.PipCropLeft, 0.0, 45.0);
                    PipCropRight = Math.Clamp(settings.PipCropRight, 0.0, 45.0);
                    PipCropTop = Math.Clamp(settings.PipCropTop, 0.0, 45.0);
                    PipCropBottom = Math.Clamp(settings.PipCropBottom, 0.0, 45.0);
                    PipOpacityPercent = Math.Clamp(settings.PipOpacityPercent > 0 ? settings.PipOpacityPercent : 100.0, 20.0, 100.0);
                    RefreshPipOverlayContent(save: false);
                    SetPipOverlayActiveState(settings.PipOverlayEnabled);
                }
                finally
                {
                    _isUpdatingLogoUi = false;
                }
                
                _hiddenSourceKeys.Clear();
                if (settings.HiddenSourceKeys != null)
                {
                    foreach (var k in settings.HiddenSourceKeys)
                    {
                        if (!string.IsNullOrWhiteSpace(k)) _hiddenSourceKeys.Add(k);
                    }
                }
                _hiddenOutputKeys.Clear();
                if (settings.HiddenOutputKeys != null)
                {
                    foreach (var k in settings.HiddenOutputKeys)
                    {
                        if (!string.IsNullOrWhiteSpace(k)) _hiddenOutputKeys.Add(k);
                    }
                }
                SetDeckLinkSettingsExpanded(settings.DeckLinkSettingsExpanded, save: false);
                SetDskOverlaysBarExpanded(settings.DskOverlaysBarExpanded, save: false);
                SetCgLogoTabsExpanded(settings.CgLogoTabsExpanded, save: false);
                if (TabCgLogoOverlays != null && TabCgLogoOverlays.Items.Count > 0)
                    TabCgLogoOverlays.SelectedIndex = Math.Clamp(settings.CgOverlayActiveTabIndex, 0, TabCgLogoOverlays.Items.Count - 1);
                SetToolsToolbarExpanded(settings.ToolsToolbarExpanded, save: false);
                InitializeOutputCardRemoveButtons();

                ApplySavedSourceOrder();
                ApplySavedHiddenSources();
                _pendingRestoreSourceId = settings.LastActiveSourceId ?? "";

                TxtStatus.Text = "Ready to assign.";
                Log("MainWindow_Loaded completed successfully.");
            }
            catch (Exception ex)
            {
                Log("MainWindow_Loaded error: " + ex.ToString());
            }
            finally
            {
                _isLoadingSettings = false;
                App.CloseStartupSplash();
            }

            // Auto-start switcher with saved DeckLink I/O (or software-only None) without requiring a manual click
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (CmbOutput?.SelectedItem is DeckLinkDeviceInfo)
                {
                    BtnApplySettings_Click(this, new RoutedEventArgs());
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);

            _ = AutoStartSavedSourcesAsync();
        }

        private async Task AutoStartSavedSourcesAsync()
        {
            var tasks = new List<Task>();

            string htmlUrl = TxtHtmlSourceUrl?.Text?.Trim() ?? string.Empty;
            if (_htmlSource != null && !string.IsNullOrEmpty(htmlUrl) && !_hiddenSourceKeys.Contains("TileHtmlSource"))
            {
                tasks.Add(StartHtmlSourceAtStartupAsync(htmlUrl));
            }

            string htmlOverlayUrl = TxtHtmlOverlayUrl?.Text?.Trim() ?? string.Empty;
            if (_htmlOverlaySource != null && !string.IsNullOrEmpty(htmlOverlayUrl))
            {
                bool restoreOverlayEnabled = _pendingHtmlOverlayEnabled;
                tasks.Add(StartHtmlOverlayAtStartupAsync(htmlOverlayUrl, restoreOverlayEnabled));
            }

            string youtubeUrl = TxtYouTubeUrl?.Text?.Trim() ?? string.Empty;
            if (_youtubeSource != null && !string.IsNullOrEmpty(youtubeUrl) && !_hiddenSourceKeys.Contains("TileYouTube"))
            {
                tasks.Add(StartYouTubeAtStartupAsync(youtubeUrl));
            }

            if (tasks.Count > 0)
            {
                await Task.WhenAll(tasks);
            }
        }

        private async Task StartHtmlSourceAtStartupAsync(string url)
        {
            try
            {
                if (BtnDisconnectHtmlSource != null) BtnDisconnectHtmlSource.IsEnabled = true;
                await _htmlSource!.StartAsync(url);
                UpdateHtmlSourceMuteState();
                Log($"Auto-started HTML Source: {url}");
            }
            catch (Exception ex)
            {
                Log($"Auto-start HTML Source error: {ex.Message}");
            }
        }

        private async Task StartHtmlOverlayAtStartupAsync(string url, bool restoreEnabled)
        {
            try
            {
                await _htmlOverlaySource!.StartAsync(url);
                SetHtmlOverlayActiveState(restoreEnabled);
                Log($"Auto-started HTML Overlay: {url} (enabled={restoreEnabled})");
            }
            catch (Exception ex)
            {
                Log($"Auto-start HTML Overlay error: {ex.Message}");
            }
        }

        private async Task StartYouTubeAtStartupAsync(string url)
        {
            try
            {
                if (BtnConnectYouTube != null) BtnConnectYouTube.IsEnabled = false;
                if (BtnDisconnectYouTube != null) BtnDisconnectYouTube.IsEnabled = true;
                await _youtubeSource!.StartAsync(url);
                Log($"Auto-started YouTube Source: {url}");
            }
            catch (Exception ex)
            {
                Log($"Auto-start YouTube Source error: {ex.Message}");
            }
        }

        private void BtnApplySettings_Click(object sender, RoutedEventArgs e)
        {
            BtnApplySettings.IsEnabled = false;
            var outInfo = CmbOutput.SelectedItem as DeckLinkDeviceInfo;


            if (outInfo == null)
            {
                TxtStatus.Text = "Please select an Output option (or None).";
                BtnApplySettings.IsEnabled = true;
                return;
            }

            // Stop synthetic timer & snapshot existing DeckLink devices for clean MTA teardown
            _syntheticCts?.Cancel();
            var oldOutput = _activeOutput;
            var oldInputDevices = new System.Collections.Generic.List<DeckLinkDevice>();
            foreach (var input in DynamicInputs)
            {
                if (input.Device != null) oldInputDevices.Add(input.Device);
            }

            _activeOutput = null;
            _activeInput = null;
            DynamicInputs.Clear();
            
            for (int i = SwitcherPanel.Children.Count - 1; i >= 0; i--)
            {
                if ((SwitcherPanel.Children[i] as FrameworkElement)?.DataContext is DeckLinkInputViewModel)
                {
                    SwitcherPanel.Children.RemoveAt(i);
                }
            }
            
            _bmpOutput = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            PreviewOutput.Source = _bmpOutput;

            SwitcherPanel.IsEnabled = false;
            CmbOutput.IsEnabled = false;
            if (CmbOutputFormat != null) CmbOutputFormat.IsEnabled = false;
            InputSelectorsControl.IsEnabled = false;
            BtnApplySettings.IsEnabled = false;
            TxtStatus.Text = "Re-initializing DeckLink...";
            string selectedOutputFormat = CmbOutputFormat?.SelectedItem?.ToString() ?? "1080i 50";
            OutputVideoTiming.SetFormat(selectedOutputFormat);
            
            var selectedInputs = new System.Collections.Generic.List<SelectedInputConfig>();
            foreach (var selector in InputSelectors)
            {
                selectedInputs.Add(new SelectedInputConfig { Device = selector.SelectedDevice, Format = selector.SelectedFormat });
            }

            Thread mtaThread = new Thread(() =>
            {
                try
                {
                    try { oldOutput?.StopPlayback(); } catch { }
                    foreach (var dev in oldInputDevices)
                    {
                        try { dev.StopCapture(); } catch { }
                    }
                    oldOutput = null;
                    oldInputDevices.Clear();
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    Thread.Sleep(120);

                    InitializeDynamicRouting(outInfo, selectedInputs, _bmpOutput, selectedOutputFormat);
                }
                catch (Exception ex)
                {
                    Log($"MTA Init Error: {ex.Message}");
                    Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        SwitcherPanel.IsEnabled = true;
                        CmbOutput.IsEnabled = true;
                        if (CmbOutputFormat != null) CmbOutputFormat.IsEnabled = true;
                        InputSelectorsControl.IsEnabled = true;
                        BtnApplySettings.IsEnabled = true;
                        TxtStatus.Text = "Error: " + ex.Message;
                    }));
                }
            });
            mtaThread.SetApartmentState(ApartmentState.MTA);
            mtaThread.IsBackground = true;
            mtaThread.Start();
            
            SaveCurrentSettings();
        }


        private void ChkSystemAudioOut_Checked(object sender, RoutedEventArgs e)
        {
            SystemAudioPlayer.IsEnabled = true;
            if (IsLoaded) SaveCurrentSettings();
        }

        private void ChkNumericShortcuts_Changed(object sender, RoutedEventArgs e)
        {
            if (IsLoaded) SaveCurrentSettings();
        }

        private void ChkSystemAudioOut_Unchecked(object sender, RoutedEventArgs e)
        {
            SystemAudioPlayer.IsEnabled = false;
            if (IsLoaded) SaveCurrentSettings();
        }
        
        public static volatile bool InvertDeckLinkRight = false;

        private void ChkInvertDeckLinkR_Changed(object sender, RoutedEventArgs e)
        {
            InvertDeckLinkRight = ChkInvertDeckLinkR.IsChecked == true;
            if (IsLoaded) SaveCurrentSettings();
        }

        private void CmbTransitionType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbTransitionType?.SelectedItem is ComboBoxItem item &&
                Enum.TryParse<TransitionType>(item.Tag?.ToString(), true, out var parsed))
            {
                ActiveTransitionType = parsed;
                IsMixEnabled = parsed != TransitionType.Cut;
            }
            else
            {
                ActiveTransitionType = TransitionType.Cut;
                IsMixEnabled = false;
            }

            if (PnlStingerControls != null)
            {
                PnlStingerControls.Visibility = ActiveTransitionType == TransitionType.Stinger
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (PnlWipeBorder != null)
            {
                bool isWipe = ActiveTransitionType == TransitionType.WipeLR || ActiveTransitionType == TransitionType.WipeRL ||
                              ActiveTransitionType == TransitionType.WipeTB || ActiveTransitionType == TransitionType.WipeBT ||
                              ActiveTransitionType == TransitionType.BoxOut;
                PnlWipeBorder.Visibility = isWipe ? Visibility.Visible : Visibility.Collapsed;
            }

            if (IsLoaded && !_isLoadingSettings)
            {
                if (ActiveTransitionType == TransitionType.Stinger && (StingerFrames1080 == null || StingerFrames1080.Length == 0))
                {
                    BtnStingerFolder_Click(sender, e);
                }
                SaveCurrentSettings();
            }
        }

        private void BtnWipeBorderColor_Click(object sender, RoutedEventArgs e)
        {
            using var dlg = new System.Windows.Forms.ColorDialog
            {
                FullOpen = true,
                Color = System.Drawing.Color.FromArgb(WipeBorderR, WipeBorderG, WipeBorderB)
            };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                SetWipeBorderColor(dlg.Color.R, dlg.Color.G, dlg.Color.B);
                if (IsLoaded && !_isLoadingSettings) SaveCurrentSettings();
            }
        }

        private void CmbWipeBorderWidth_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbWipeBorderWidth?.SelectedItem is ComboBoxItem item &&
                int.TryParse(item.Tag?.ToString(), out int px))
            {
                WipeBorderWidth = Math.Clamp(px, 0, 64);
                if (IsLoaded && !_isLoadingSettings) SaveCurrentSettings();
            }
        }

        private void BtnStingerFolder_Click(object sender, RoutedEventArgs e)
        {
            if (BtnStingerFolder?.ContextMenu != null)
            {
                BtnStingerFolder.ContextMenu.PlacementTarget = BtnStingerFolder;
                BtnStingerFolder.ContextMenu.IsOpen = true;
            }
        }

        private void MenuLoadStingerVideo_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select Stinger Video (ProRes 4444 .mov, VP9 .webm, .gif, .mp4)",
                Filter = "Stinger Video (*.mov;*.webm;*.gif;*.mp4;*.mkv;*.avi)|*.mov;*.webm;*.gif;*.mp4;*.mkv;*.avi|All Files (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FileName))
            {
                if (LoadStingerVideoFile(dlg.FileName))
                    SaveCurrentSettings();
                else
                    MessageBox.Show("Failed to decode stinger video frames.", "Stinger Video", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void MenuGenerateStinger_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new StingerGeneratorWindow { Owner = this };
            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.GeneratedFolderPath))
            {
                if (LoadStingerSequenceFolder(dlg.GeneratedFolderPath))
                {
                    if (CmbTransitionType != null)
                    {
                        foreach (ComboBoxItem item in CmbTransitionType.Items)
                        {
                            if (string.Equals(item.Tag?.ToString(), "Stinger", StringComparison.OrdinalIgnoreCase))
                            {
                                CmbTransitionType.SelectedItem = item;
                                break;
                            }
                        }
                    }
                    SaveCurrentSettings();
                }
            }
        }

        private void MenuLoadStingerFolder_Click(object sender, RoutedEventArgs e)
        {
            using var dlg = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Select folder containing Stinger PNG image sequence",
                UseDescriptionForTitle = true,
                SelectedPath = Directory.Exists(StingerFolderPath) ? StingerFolderPath : ""
            };

            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
            {
                if (LoadStingerSequenceFolder(dlg.SelectedPath))
                    SaveCurrentSettings();
                else
                    MessageBox.Show("No valid image files (.png, .bmp, .tif, .jpg) were found in the selected folder.",
                        "Stinger Sequence", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void MenuLoadStingerAudio_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select Stinger Whoosh / Sound Effect",
                Filter = "Audio Files (*.wav;*.mp3;*.aac;*.m4a;*.ogg)|*.wav;*.mp3;*.aac;*.m4a;*.ogg|All Files (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FileName))
            {
                if (LoadStingerAudioFile(dlg.FileName))
                    SaveCurrentSettings();
                else
                    MessageBox.Show("Failed to decode audio file.", "Stinger Audio", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void MenuClearStingerAudio_Click(object sender, RoutedEventArgs e)
        {
            ClearStingerAudio();
            SaveCurrentSettings();
            TxtStatus.Text = "Stinger audio whoosh removed.";
        }

        private void CmbStingerCutPoint_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbStingerCutPoint?.SelectedItem is ComboBoxItem item &&
                double.TryParse(item.Tag?.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double cp))
            {
                StingerCutPoint = Math.Clamp(cp, 0.05, 0.95);
                SaveCurrentSettings();
            }
        }

        private void StepMixDuration(double delta)
        {
            double next = Math.Round(Math.Clamp(MixDurationSeconds + delta, 0.1, 10.0), 2);
            MixDurationSeconds = next;
            if (TxtMixDuration != null)
                TxtMixDuration.Text = next.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            if (IsLoaded && !_isLoadingSettings) SaveCurrentSettings();
        }

        private void BtnMixDurationUp_Click(object sender, RoutedEventArgs e) => StepMixDuration(0.1);
        private void BtnMixDurationDown_Click(object sender, RoutedEventArgs e) => StepMixDuration(-0.1);

        private void TxtMixDuration_PreviewTextInput(object sender, System.Windows.Input.TextCompositionEventArgs e)
        {
            foreach (char c in e.Text)
            {
                if (!char.IsDigit(c) && c != '.')
                {
                    e.Handled = true;
                    return;
                }
            }
        }

        private void TxtMixDuration_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Up)
            {
                StepMixDuration(0.1);
                e.Handled = true;
            }
            else if (e.Key == System.Windows.Input.Key.Down)
            {
                StepMixDuration(-0.1);
                e.Handled = true;
            }
        }

        private void TxtMixDuration_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!IsLoaded || _isLoadingSettings || TxtMixDuration == null) return;
            if (double.TryParse(TxtMixDuration.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double val) && val > 0)
            {
                MixDurationSeconds = Math.Clamp(val, 0.1, 10.0);
            }
        }

        private void TxtMixDuration_LostFocus(object sender, RoutedEventArgs e)
        {
            if (TxtMixDuration == null) return;
            if (double.TryParse(TxtMixDuration.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double val) && val > 0)
            {
                MixDurationSeconds = Math.Clamp(val, 0.1, 10.0);
            }
            TxtMixDuration.Text = MixDurationSeconds.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            if (IsLoaded && !_isLoadingSettings) SaveCurrentSettings();
        }


        private void ChkDarkMode_Checked(object sender, RoutedEventArgs e)
        {
            if (Application.Current is App app) app.SetTheme(true);
            UpdateProgramSourceFlags();
        }

        private void ChkDarkMode_Unchecked(object sender, RoutedEventArgs e)
        {
            if (Application.Current is App app) app.SetTheme(false);
            UpdateProgramSourceFlags();
        }


        protected override void OnClosed(EventArgs e)
        {
            try { DisposeExtraSources(); } catch { }
            try { NdiOut.Stop(); } catch { }
            try { VirtualCamOut.Stop(); } catch { }
            try { SpoutOut.Stop(); } catch { }
            try { UdpOut.Stop(); } catch { }
            try { HlsOut.Dispose(); } catch { }
            try { ReplayEngine.Dispose(); } catch { }
            try { SrtOut.Stop(); } catch { }
            foreach (var w in GetOpenPopupWindows())
            {
                try { w.Close(); } catch { }
            }
            base.OnClosed(e);
        }
    }
}
