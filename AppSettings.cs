using System;
using System.IO;
using System.Text.Json;

namespace DecklinkSwitcher
{
    public enum AudioState { AFV, ON, OFF }
    public enum TransitionType { Cut, Mix, WipeLR, WipeRL, WipeTB, WipeBT, BoxOut, Stinger, Merge }

    public class AppSettings
    {
        public double WindowWidth { get; set; } = 1200;
        public double WindowHeight { get; set; } = 700;
        public double WindowLeft { get; set; } = double.NaN;
        public double WindowTop { get; set; } = double.NaN;
        public bool WindowMaximized { get; set; } = false;
        
        public string OutputDevice { get; set; } = "";
        public string OutputVideoFormat { get; set; } = "1080i 50";
        public string Aux1Device { get; set; } = "";
        public string Aux1Format { get; set; } = "1080i 50";
        public string Aux1Source { get; set; } = "PGM";
        public string Aux2Device { get; set; } = "";
        public string Aux2Format { get; set; } = "1080i 50";
        public string Aux2Source { get; set; } = "Multiviewer";
        public System.Collections.Generic.Dictionary<string, string> InputDevices { get; set; } = new();
        public System.Collections.Generic.Dictionary<string, string> InputVideoFormats { get; set; } = new();
        public System.Collections.Generic.Dictionary<string, double> InputAudioLevels { get; set; } = new();
        public string YouTubeServerUrl { get; set; } = "rtmp://a.rtmp.youtube.com/live2/";
        public string YouTubeStreamKey { get; set; } = "";
        public string YouTubeServerUrl2 { get; set; } = "rtmp://a.rtmp.youtube.com/live2/";
        public string YouTubeStreamKey2 { get; set; } = "";
        public string FacebookServerUrl { get; set; } = "rtmps://live-api-s.facebook.com:443/rtmp/";
        public string FacebookStreamKey { get; set; } = "";
        public string NdiStreamName { get; set; } = "DeckLink Switcher - Program";
        public string QrUrlText { get; set; } = "https://github.com/vimlesh1975/DecklinkSwitcher";
        public string QrLabelText { get; set; } = "SCAN FOR LINK";
        public double QrXPercent { get; set; } = 96.0;
        public double QrYPercent { get; set; } = 86.0;
        public double QrScalePercent { get; set; } = 100.0;
        public double QrOpacityPercent { get; set; } = 100.0;
        public string CreditsText { get; set; } = CreditsRollRenderer.DefaultCreditsText;
        public double CreditsSpeedPx { get; set; } = 75.0;
        public double CreditsFontSize { get; set; } = 36.0;
        public double CreditsWidthPercent { get; set; } = 70.0;
        public double CreditsOpacityPercent { get; set; } = 90.0;
        public bool CreditsLoop { get; set; } = true;
        public string CreditsBgColorHex { get; set; } = "#0F172A";
        public string CreditsTextColorHex { get; set; } = "#FFFFFF";
        public string CreditsAlignment { get; set; } = "Center";
        public string CreditsFontFamily { get; set; } = "Segoe UI";
        public bool CreditsTransparentBg { get; set; } = false;
        public bool SoundboardAutoDuckEnabled { get; set; } = true;
        public bool SoundboardDuckOnMic { get; set; } = true;
        public bool SoundboardDuckOnPad { get; set; } = true;
        public double SoundboardDuckLevelPercent { get; set; } = 25.0;
        public System.Collections.Generic.List<SoundboardPadConfig> SoundboardPads { get; set; } = new();
        public string TeleprompterScript { get; set; } = TeleprompterState.DefaultScript;
        public double TeleprompterSpeedPx { get; set; } = 65.0;
        public double TeleprompterFontSizePx { get; set; } = 52.0;
        public bool TeleprompterMirrorH { get; set; } = false;
        public string TeleprompterAlignment { get; set; } = "Center";
        public double TeleprompterWidthPercent { get; set; } = 85.0;
        public double TeleprompterOpacityPercent { get; set; } = 90.0;
        public string TeleprompterBgColorHex { get; set; } = "#0F172A";
        public string TeleprompterTextColorHex { get; set; } = "#FFFFFF";
        public string TeleprompterFontFamily { get; set; } = "Segoe UI";
        public bool TeleprompterTransparentBg { get; set; } = false;
        public bool ReplayMotionFlow { get; set; } = true;
        public System.Collections.Generic.Dictionary<string, ColorGradeConfig> SourceColorGrades { get; set; } = new();
        public bool PgmColorGradeAfterDsk { get; set; } = true;
        public bool DeckLinkFillKeyMode { get; set; } = false;
        public bool NdiFillKeyMode { get; set; } = false;
        public string FillKeyDskFillSource { get; set; } = "";
        public string FillKeyDskKeySource { get; set; } = "";
        public bool FillKeyDskPreMultiplied { get; set; } = true;
        public bool FillKeyDskInvertKey { get; set; } = false;
        public double FillKeyDskClip { get; set; } = 0.0;
        public double FillKeyDskGain { get; set; } = 0.0;
        public double FillKeyDskOpacity { get; set; } = 100.0;
        public System.Collections.Generic.List<string> DskLayerOrder { get; set; } = new();
        public bool RecordCleanFeed { get; set; } = false;
        public bool NdiCleanFeed { get; set; } = false;
        public bool OmtCleanFeed { get; set; } = false;
        public string FsOverlayChannel { get; set; } = "FrameServer R3 output (2)";
        public double FsOverlayOpacityPercent { get; set; } = 100.0;
        public string FsOutChannel { get; set; } = "FrameServer R3 output (2)";
        public bool FsOutFillKeyAlpha { get; set; } = false;
        public bool FsOutCleanFeed { get; set; } = false;
        public bool ActiveSpeakerGlowEnabled { get; set; } = true;
        public bool AutoLowerThirdOnCut { get; set; } = true;
        public bool StreamAutoReconnect { get; set; } = true;
        public bool StreamAdaptiveBitrate { get; set; } = true;
        public string HardwareEncoderMode { get; set; } = "Auto";
        public string ActiveShowProfileName { get; set; } = "Default";
        public System.Collections.Generic.Dictionary<string, ChannelAudioDspConfig> ChannelAudioDsp { get; set; } = new();
        public MasterAudioDspConfig MasterAudioDsp { get; set; } = new();
        public string DataSourcePathOrUrl { get; set; } = "";
        public int DataSourceAutoRefreshSec { get; set; } = 0;
        public string CaptionsInputMode { get; set; } = "Microphone";
        public string CaptionsLanguageCulture { get; set; } = "";
        public string CaptionsTranslateTo { get; set; } = "off";
        public bool CaptionsBilingual { get; set; } = false;
        public double CaptionsYPercent { get; set; } = 91.0;
        public double CaptionsFontSize { get; set; } = 32.0;
        public double CaptionsOpacityPercent { get; set; } = 88.0;
        public double CaptionsAutoClearSec { get; set; } = 6.0;
        public string CaptionsTextColorHex { get; set; } = "#FFFFFF";
        public string CaptionsBgColorHex { get; set; } = "#000000";
        public string SrtMode { get; set; } = "Caller";
        public string SrtHost { get; set; } = "127.0.0.1";
        public int SrtPort { get; set; } = 9000;
        public int SrtLatencyMs { get; set; } = 200;
        public string SrtPassphrase { get; set; } = "";
        public string SrtStreamId { get; set; } = "";
        public string SrtUrl { get; set; } = "";
        public double AudioLevelPgm { get; set; } = 1.0;
        public double AudioLevelColorBars { get; set; } = 1.0;
        public double AudioLevelMedia { get; set; } = 1.0;
        
        public string SelectedRecordingProfile { get; set; } = "MP4 High Quality";
        public string Mp4LowBitrate { get; set; } = "Auto (CRF 24)";
        public string RecordingDirectory { get; set; } = "";
        public string RecordingMode { get; set; } = "Infinite Record";
        public int RecordingIntervalSeconds { get; set; } = 60;
        
        public string SelectedWebcam { get; set; } = "";
        public double AudioLevelWebcam { get; set; } = 1.0;
        public AudioState AudioStateWebcam { get; set; } = AudioState.AFV;
        
        public System.Collections.Generic.Dictionary<string, AudioState> InputAudioStates { get; set; } = new();
        public AudioState AudioStateColorBars { get; set; } = AudioState.AFV;
        public AudioState AudioStateMedia { get; set; } = AudioState.AFV;
        public double AudioLevelSystemAudio { get; set; } = 1.0;
        public AudioState AudioStateSystemAudio { get; set; } = AudioState.AFV;
        public string SelectedSystemAudioDevice { get; set; } = "";
        public double AudioLevelMic { get; set; } = 1.0;
        public AudioState AudioStateMic { get; set; } = AudioState.ON;
        public string SelectedMicDevice { get; set; } = "";
        
        public string YouTubeSourceUrl { get; set; } = "";
        public double AudioLevelYouTube { get; set; } = 1.0;
        public AudioState AudioStateYouTube { get; set; } = AudioState.AFV;
        public string SrtSourceUrl { get; set; } = "";
        public string SrtSourceMode { get; set; } = "Caller";
        public string SrtSourceHost { get; set; } = "127.0.0.1";
        public int SrtSourcePort { get; set; } = 9000;
        public int SrtSourceLatencyMs { get; set; } = 200;
        public string SrtSourcePassphrase { get; set; } = "";
        public string SrtSourceStreamId { get; set; } = "";
        public double AudioLevelSrt { get; set; } = 1.0;
        public AudioState AudioStateSrt { get; set; } = AudioState.AFV;
        public int YouTubeAudioDelayMs { get; set; } = 200;
        public bool InvertDeckLinkRightChannel { get; set; } = false;
        public bool MixTransitionEnabled { get; set; } = false;
        public TransitionType SelectedTransitionType { get; set; } = TransitionType.Cut;
        public string StingerSequenceFolder { get; set; } = "";
        public string StingerAudioPath { get; set; } = "";
        public double StingerCutPoint { get; set; } = 0.5;
        public int WipeBorderWidth { get; set; } = 8;
        public string WipeBorderColorHex { get; set; } = "#FFFFFF";
        public double MixDurationSeconds { get; set; } = 0.5;
        public string NdiSourceName { get; set; } = "";
        public double AudioLevelNdi { get; set; } = 1.0;
        public AudioState AudioStateNdi { get; set; } = AudioState.AFV;
        
        public System.Collections.Generic.Dictionary<string, double> MicLevels { get; set; } = new();
        public System.Collections.Generic.Dictionary<string, AudioState> MicStates { get; set; } = new();
        
        public int MatteColorIndex { get; set; } = 4;
        public string MatteColorHex { get; set; } = "#0000FF";
        
        public bool SystemAudioMonitorEnabled { get; set; } = false;
        public bool NumericShortcutsEnabled { get; set; } = true;
        public bool PvwBusModeEnabled { get; set; } = true;
        public bool LoopMediaEnabled { get; set; } = false;
        public System.Collections.Generic.List<string> SourceOrder { get; set; } = new();
        public System.Collections.Generic.List<string> HiddenSourceKeys { get; set; } = new();
        public System.Collections.Generic.List<string> HiddenOutputKeys { get; set; } = new();
        public System.Collections.Generic.Dictionary<string, string> WebcamAudioDevices { get; set; } = new();
        public bool DeckLinkSettingsExpanded { get; set; } = true;
        public bool DskOverlaysBarExpanded { get; set; } = true;
        public bool CgLogoTabsExpanded { get; set; } = true;
        public int CgOverlayActiveTabIndex { get; set; } = 3;
        public bool ToolsToolbarExpanded { get; set; } = true;

        public string LogoFilePath { get; set; } = "";
        public string LastMediaFile { get; set; } = "";
        public bool MediaLoop { get; set; } = false;
        public string LastMediaPlayState { get; set; } = "Paused";
        public long LastMediaTimeMs { get; set; } = 0;
        public float LastMediaPosition { get; set; } = 0f;
        public string LastActiveSourceId { get; set; } = "";
        public System.Collections.Generic.List<string> MediaPlaylist { get; set; } = new();
        public int MediaPlaylistIndex { get; set; } = 0;
        public bool MediaPlaylistAutoAdvance { get; set; } = true;
        public bool LogoOverlayEnabled { get; set; } = false;
        public string LogoPositionPreset { get; set; } = "Top-Right";
        public double LogoSizePercent { get; set; } = 15.0;
        public double LogoOpacityPercent { get; set; } = 100.0;
        public double LogoXPercent { get; set; } = 96.0;
        public double LogoYPercent { get; set; } = 4.0;
        public int LogoSequenceFps { get; set; } = 25;

        public string HtmlSourceUrl { get; set; } = "";
        public AudioState AudioStateHtml { get; set; } = AudioState.AFV;

        public string HtmlOverlayUrl { get; set; } = "";
        public bool HtmlOverlayEnabled { get; set; } = false;
        public double HtmlOverlayOpacityPercent { get; set; } = 100.0;

        public string NdiOverlaySourceName { get; set; } = "";
        public bool NdiOverlayEnabled { get; set; } = false;
        public double NdiOverlayOpacityPercent { get; set; } = 100.0;

        public string TickerText { get; set; } = "BREAKING NEWS  •  Welcome to the live broadcast  •  ";
        public double TickerSpeedPx { get; set; } = 140.0;
        public double TickerFontSize { get; set; } = 32.0;
        public double TickerYPercent { get; set; } = 93.0;
        public double TickerOpacityPercent { get; set; } = 90.0;
        public string TickerBgColorHex { get; set; } = "#0F172A";
        public string TickerTextColorHex { get; set; } = "#FFFFFF";
        public bool TickerEnabled { get; set; } = false;
        public System.Collections.Generic.List<TickerItemConfig> TickerItems { get; set; } = new();

        public string BreakingNewsBadgeText { get; set; } = "BREAKING NEWS";
        public string BreakingNewsBadgeColorHex { get; set; } = "#DC2626";
        public string BreakingNewsBgColorHex { get; set; } = "#0F172A";
        public string BreakingNewsTextColorHex { get; set; } = "#FFFFFF";
        public double BreakingNewsHoldSeconds { get; set; } = 5.0;
        public double BreakingNewsFontSize { get; set; } = 30.0;
        public double BreakingNewsYPercent { get; set; } = 82.0;
        public double BreakingNewsOpacityPercent { get; set; } = 95.0;
        public bool BreakingNewsEnabled { get; set; } = false;
        public System.Collections.Generic.List<TickerItemConfig> BreakingNewsItems { get; set; } = new();

        public bool ClockEnabled { get; set; } = false;
        public bool ClockShowTime { get; set; } = true;
        public bool ClockShowDate { get; set; } = true;
        public bool ClockShowDay { get; set; } = true;
        public string ClockTimeFormat { get; set; } = "hh:mm:ss tt";
        public string ClockDateFormat { get; set; } = "dd MMM yyyy";
        public string ClockDayFormat { get; set; } = "dddd";
        public double ClockHoldSeconds { get; set; } = 3.0;
        public double ClockFontSize { get; set; } = 26.0;
        public double ClockXPercent { get; set; } = 96.0;
        public double ClockYPercent { get; set; } = 5.0;
        public double ClockOpacityPercent { get; set; } = 90.0;
        public string ClockBgColorHex { get; set; } = "#0F172A";
        public string ClockTextColorHex { get; set; } = "#FFFFFF";

        public bool LowerThirdEnabled { get; set; } = false;
        public string LowerThirdTitle { get; set; } = "John Doe";
        public string LowerThirdSubtitle { get; set; } = "Guest Speaker";
        public string LowerThirdAccentColorHex { get; set; } = "#2563EB";
        public string LowerThirdBgColorHex { get; set; } = "#0F172A";
        public string LowerThirdTextColorHex { get; set; } = "#FFFFFF";
        public double LowerThirdXPercent { get; set; } = 4.0;
        public double LowerThirdYPercent { get; set; } = 84.0;
        public double LowerThirdScalePercent { get; set; } = 100.0;
        public double LowerThirdOpacityPercent { get; set; } = 92.0;
        public string ClockTimerMode { get; set; } = "Clock";
        public int ClockTimerStartSeconds { get; set; } = 300;
        public string LiveBadgeText { get; set; } = "LIVE";
        public bool LiveShowDot { get; set; } = true;
        public double LiveXPercent { get; set; } = 4.0;
        public double LiveYPercent { get; set; } = 5.0;
        public double LiveScalePercent { get; set; } = 100.0;
        public double LiveOpacityPercent { get; set; } = 95.0;
        public string LiveBgColorHex { get; set; } = "#DC2626";
        public string LiveTextColorHex { get; set; } = "#FFFFFF";
        public string LocationBandText { get; set; } = "NEW DELHI";
        public bool LocationShowPin { get; set; } = true;
        public double LocationXPercent { get; set; } = 13.0;
        public double LocationYPercent { get; set; } = 5.0;
        public double LocationScalePercent { get; set; } = 100.0;
        public double LocationOpacityPercent { get; set; } = 90.0;
        public string LocationBgColorHex { get; set; } = "#0F172A";
        public string LocationAccentColorHex { get; set; } = "#38BDF8";
        public string LocationTextColorHex { get; set; } = "#FFFFFF";
        public double LowerThirdAutoHideSeconds { get; set; } = 0.0;
        public System.Collections.Generic.List<LowerThirdPresetConfig> LowerThirdPresets { get; set; } = new();
        public System.Collections.Generic.List<string> LowerThirdSinglePresets { get; set; } = new()
        {
            "LIVE REPORT",
            "EXCLUSIVE",
            "BREAKING UPDATE",
            "Q&A SESSION"
        };

        public bool ScoreboardEnabled { get; set; } = false;
        public string ScoreboardTeamAName { get; set; } = "HOME";
        public string ScoreboardTeamAColorHex { get; set; } = "#DC2626";
        public int ScoreboardTeamAScore { get; set; } = 0;
        public string ScoreboardTeamBName { get; set; } = "AWAY";
        public string ScoreboardTeamBColorHex { get; set; } = "#2563EB";
        public string ScoreboardBgColorHex { get; set; } = "#0F172A";
        public string ScoreboardTextColorHex { get; set; } = "#FFFFFF";
        public int ScoreboardTeamBScore { get; set; } = 0;
        public string ScoreboardPeriod { get; set; } = "1ST";
        public int ScoreboardClockSeconds { get; set; } = 600;
        public int ScoreboardClockStartSeconds { get; set; } = 600;
        public bool ScoreboardClockCountDown { get; set; } = true;
        public bool ScoreboardShowClock { get; set; } = true;
        public double ScoreboardXPercent { get; set; } = 4.0;
        public double ScoreboardYPercent { get; set; } = 5.0;
        public double ScoreboardScalePercent { get; set; } = 100.0;
        public double ScoreboardOpacityPercent { get; set; } = 92.0;

        public string IsoRecordingSource { get; set; } = "Input 1";
        public string YouTube2Source { get; set; } = "PGM";
        public string YouTube2Audio { get; set; } = "Follow Video Source";
        public string InstantReplaySource { get; set; } = "Input 1";
        public string SpoutSenderName { get; set; } = "DeckLink Switcher PGM";
        public string UdpOutputUrl { get; set; } = "udp://239.255.0.1:5000?pkt_size=1316";
        public int HlsPort { get; set; } = 25100;
        public bool VisualizerEnabled { get; set; } = false;
        public int VisualizerStyle { get; set; } = 0;
        public string VisualizerLabel { get; set; } = "LIVE AUDIO";
        public string VisualizerColorHex { get; set; } = "#38BDF8";
        public double VisualizerPosXPercent { get; set; } = 50.0;
        public double VisualizerPosYPercent { get; set; } = 88.0;
        public double VisualizerScalePercent { get; set; } = 100.0;
        public double VisualizerSensitivityPercent { get; set; } = 130.0;
        public double VisualizerOpacityPercent { get; set; } = 92.0;
        public string IsoRecordingAudio { get; set; } = "Follow Video Source";
        public string IsoRecordingProfile { get; set; } = "MP4 High Quality";
        public string IsoRecordingDirectory { get; set; } = "";
        public string IsoRecordingMode { get; set; } = "Infinite Record";
        public int IsoRecordingIntervalSeconds { get; set; } = 60;

        public bool PipOverlayEnabled { get; set; } = false;
        public string PipSource { get; set; } = "";
        public double PipSizePercent { get; set; } = 28.0;
        public double PipXPercent { get; set; } = 96.0;
        public double PipYPercent { get; set; } = 94.0;
        public double PipBorderPx { get; set; } = 3.0;
        public string PipBorderColorHex { get; set; } = "#FFFFFF";
        public double PipCropLeft { get; set; } = 0.0;
        public double PipCropRight { get; set; } = 0.0;
        public double PipCropTop { get; set; } = 0.0;
        public double PipCropBottom { get; set; } = 0.0;
        public double PipOpacityPercent { get; set; } = 100.0;

        public System.Collections.Generic.List<CompositeLayerConfig> CompositeLayers { get; set; } = new();
        public string CompositeBackgroundHex { get; set; } = "#000000";
        public System.Collections.Generic.List<CompositeSceneConfig> ExtraCompositeScenes { get; set; } = new();
        public bool WebRemoteEnabled { get; set; } = false;
        public int WebRemotePort { get; set; } = 25000;
        public System.Collections.Generic.List<ExtraSourceConfig> ExtraSources { get; set; } = new();
        
        private static string GetSettingsPath()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string appFolder = Path.Combine(appData, "DecklinkSwitcher");
            if (!Directory.Exists(appFolder))
            {
                Directory.CreateDirectory(appFolder);
            }
            return Path.Combine(appFolder, "decklink_switcher_settings.json");
        }

        public static AppSettings Load()
        {
            string path = GetSettingsPath();
            if (File.Exists(path))
            {
                try
                {
                    string json = File.ReadAllText(path);
                    var settings = JsonSerializer.Deserialize<AppSettings>(json);
                    if (settings != null) return settings;
                }
                catch { }
            }
            return new AppSettings();
        }

        private static readonly object _saveLock = new object();

        public void Save()
        {
            lock (_saveLock)
            {
                try
                {
                    if (!double.IsFinite(WindowWidth) || WindowWidth <= 0) WindowWidth = 1280;
                    if (!double.IsFinite(WindowHeight) || WindowHeight <= 0) WindowHeight = 800;
                    if (!double.IsFinite(WindowLeft)) WindowLeft = 0;
                    if (!double.IsFinite(WindowTop)) WindowTop = 0;

                    string path = GetSettingsPath();
                    string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
                    string tmp = path + ".tmp";
                    File.WriteAllText(tmp, json);
                    File.Move(tmp, path, overwrite: true);
                }
                catch { }
            }
        }
    }

    public class ExtraSourceConfig
    {
        public string Id { get; set; } = "";
        public string Kind { get; set; } = "Matte"; // "Matte", "Html", "YouTube"
        public string Name { get; set; } = "";
        public string ColorHex { get; set; } = "#0055AA";
        public string Url { get; set; } = "";
        public double AudioLevel { get; set; } = 0.0;
        public string AudioState { get; set; } = "AFV";
        public int Fps { get; set; } = 30;
        public int AudioDelayMs { get; set; } = 0;
        public string SrtMode { get; set; } = "Caller";
        public string SrtHost { get; set; } = "127.0.0.1";
        public int SrtPort { get; set; } = 9000;
        public int SrtLatencyMs { get; set; } = 200;
        public string SrtStreamId { get; set; } = "";
        public string SrtPassphrase { get; set; } = "";
        public string CallReturnSource { get; set; } = "PGM";
        public string CallReturnAudioSource { get; set; } = "Mix-Minus";

        // Media settings (when Kind == "Media")
        public bool MediaLoop { get; set; } = true;
        public string MediaPlayState { get; set; } = "Paused";
        public long MediaTimeMs { get; set; } = 0;
        public System.Collections.Generic.List<string> MediaPlaylist { get; set; } = new();
        public int MediaPlaylistIndex { get; set; } = 0;
        public bool MediaPlaylistAutoAdvance { get; set; } = true;

        // Chroma Key settings (when Kind == "ChromaKey")
        public string ChromaFgSource { get; set; } = "";
        public string ChromaBgSource { get; set; } = "Color Bars";
        public string ChromaAudioFollow { get; set; } = "Foreground"; // "Foreground", "Background", "Both", "None"
        public string ChromaBgHex { get; set; } = "#0000FF";
        public string ChromaKeyHex { get; set; } = "#00B140";
        public double ChromaSimilarity { get; set; } = 0.28;
        public double ChromaSmoothness { get; set; } = 0.10;
        public double ChromaSpill { get; set; } = 0.65;
        public double ChromaLightWrap { get; set; } = 0.0;
        public string ChromaFgOverlayPath { get; set; } = "";
        public double ChromaCropLeft { get; set; } = 0.0;
        public double ChromaCropRight { get; set; } = 0.0;
        public double ChromaCropTop { get; set; } = 0.0;
        public double ChromaCropBottom { get; set; } = 0.0;

        // Screen Region (Desktop ROI) settings (when Kind == "ScreenRegion")
        public int RoiScreenX { get; set; } = 100;
        public int RoiScreenY { get; set; } = 100;
        public int RoiScreenW { get; set; } = 960;
        public int RoiScreenH { get; set; } = 540;
        public bool RoiCaptureCursor { get; set; } = false;
        public bool RoiKeepAspect { get; set; } = true;

        // Input / Camera ROI (Digital Zoom) settings (when Kind == "InputRoi")
        public string RoiSource { get; set; } = "Input 1";
        public double RoiXPercent { get; set; } = 25.0;
        public double RoiYPercent { get; set; } = 25.0;
        public double RoiWPercent { get; set; } = 50.0;
        public double RoiHPercent { get; set; } = 50.0;
        public bool RoiLockAspect { get; set; } = true;

        // Slide Deck (PDF / Image Folder) settings (when Kind == "SlideDeck")
        public string SlideDeckPath { get; set; } = "";
        public int SlideIndex { get; set; } = 0;
        public bool SlideFillMode { get; set; } = false;
        public bool SlideLoop { get; set; } = true;
        public bool SlideAutoAdvance { get; set; } = false;
        public int SlideIntervalSeconds { get; set; } = 10;

        // Countdown Slate settings (when Kind == "CountdownSlate")
        public string CountdownHeading { get; set; } = "STARTING SOON";
        public string CountdownSubtitle { get; set; } = "We'll be live shortly — thank you for watching";
        public bool CountdownUseClock { get; set; } = false;
        public string CountdownTargetClock { get; set; } = "19:00";
        public int CountdownDurationSec { get; set; } = 300;
        public string CountdownAccentHex { get; set; } = "#38BDF8";
        public string CountdownLogoPath { get; set; } = "";
        public string CountdownAutoTakeSource { get; set; } = "(None)";
    }

    public class TickerItemConfig
    {
        public bool IsSelected { get; set; } = true;
        public string Text { get; set; } = "";
    }

    public class LowerThirdPresetConfig
    {
        public string Title { get; set; } = "";
        public string Subtitle { get; set; } = "";
        public string LinkedSource { get; set; } = "";
    }
}
