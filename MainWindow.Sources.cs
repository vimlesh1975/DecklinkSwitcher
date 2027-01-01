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
        internal int _activeSourceType = 0; // 0=Device, 1=ColorBars, 2=Matte, 3=Media, 4=Screen, 5=Webcam, 6=YouTube, 7=HTML, 8=NDI, 9=Multi-Box
        public static int ActiveSourceType = 0;
        public static string ActiveInputName = "";

        internal static byte[]? LatestCompositeUyvy = new byte[1920 * 1080 * 2];
        internal static byte[]? LatestExtraSourceUyvy = new byte[1920 * 1080 * 2];
        internal static byte[]? LatestMediaCompositeUyvy;
        internal static System.Collections.Generic.List<CompositeLayerConfig> CompositeLayers = CompositeSceneCompositor.CreateDefaultLayers();
        internal static string CompositeBackgroundHex = "#000000";
        internal static volatile bool _isCompositeEditorOpen = false;
        internal static string? _editingCompositeSceneId = null;
        internal string? _activeCompositeSceneId = null;

        private static readonly object _extraSourcesLock = new object();
        private static readonly System.Collections.Generic.List<DynamicExtraSource> _extraSources = new();
        internal static DynamicExtraSource? _activeExtraSource = null;

        private static DynamicExtraSource[] GetExtraSourcesSnapshot()
        {
            lock (_extraSourcesLock) return _extraSources.ToArray();
        }

        internal sealed class DynamicExtraSource
        {
            public ExtraSourceConfig Config { get; }
            public System.Windows.Controls.Border TileBorder { get; set; } = null!;
            public System.Windows.Controls.Button CutButton { get; set; } = null!;
            public System.Windows.Media.Imaging.WriteableBitmap PreviewBitmap { get; set; } = null!;
            public byte[] Uyvy1080 { get; } = new byte[1920 * 1080 * 2];
            public byte[] Preview480 { get; } = new byte[480 * 270 * 4];
            public volatile bool HasFrame;
            public double AudioLevel { get; set; }
            public AudioState AudioState { get; set; } = AudioState.AFV;
            public HtmlBrowserSource? HtmlSource { get; set; }
            public CallReturnPublisher? CallReturnPub { get; set; }
            public YouTubeSource? YtSource { get; set; }
            public SrtSource? SrtSrc { get; set; }
            public NdiSource? NdiSrc { get; set; }
            public Spout2Source? Spout2Src { get; set; }
            public OmtSource? OmtSrc { get; set; }
            public FrameServerInputSource? FrameServerSrc { get; set; }
            public DirectShowCameraSource? VirtualCamSrc { get; set; }
            public WindowCaptureSource? WindowCaptureSrc { get; set; }
            public ScreenRegionSource? ScreenRegionSrc { get; set; }
            public SlideDeckSource? SlideDeckSrc { get; set; }
            public SlideDeckBrowserWindow? SlideDeckWindow { get; set; }
            public CountdownSlateSource? CountdownSrc { get; set; }
            public VlcMediaSource? MediaSrc { get; set; }
            public System.Windows.Threading.DispatcherTimer? MediaSeekTimer { get; set; }
            public System.Windows.Controls.TextBlock? StatusText { get; set; }
            public System.Windows.Controls.TextBlock? TitleText { get; set; }
            public System.Windows.Controls.Border? ColorSwatch { get; set; }
            public System.Windows.Controls.Button? StartStopButton { get; set; }
            public bool IsRunning { get; set; }
            public volatile bool IsChromaEditorOpen;
            public volatile bool IsRoiEditorOpen;

            public DynamicExtraSource(ExtraSourceConfig config)
            {
                Config = config;
                AudioLevel = config.AudioLevel;
                AudioState = Enum.TryParse<AudioState>(config.AudioState, true, out var st) ? st : AudioState.AFV;
            }
        }

        internal sealed class DynamicCompositeScene
        {
            public CompositeSceneConfig Config { get; init; } = null!;
            public System.Windows.Media.Imaging.WriteableBitmap PreviewBmp { get; init; } = null!;
            public Border TileBorder { get; init; } = null!;
            public Button CutButton { get; init; } = null!;
        }

        internal static readonly System.Collections.Generic.List<DynamicCompositeScene> _extraCompositeScenes = new();

        private static readonly byte[] _compositeWorkUyvy = new byte[1920 * 1080 * 2];
        private static readonly byte[] _compositePreview480 = new byte[480 * 270 * 4];
        private static readonly System.Collections.Generic.Dictionary<string, byte[]> _compositeScratchPerSource = new();
        private static readonly object _compositeLock = new();
        private static byte[]? _compositeColorBarsUyvy;

        internal static bool IsSourceUsedInComposite(string sourceKey)
        {
            if (string.IsNullOrWhiteSpace(sourceKey)) return false;
            string? altKey = null;
            foreach (var extra in GetExtraSourcesSnapshot())
            {
                if (string.Equals(extra.Config.Id, sourceKey, StringComparison.OrdinalIgnoreCase))
                {
                    altKey = extra.Config.Name;
                    break;
                }
            }
            bool match(string? k) =>
                string.Equals(k, sourceKey, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(altKey) && string.Equals(k, altKey, StringComparison.OrdinalIgnoreCase));

            lock (_compositeLock)
            {
                for (int i = 0; i < CompositeLayers.Count; i++)
                {
                    var l = CompositeLayers[i];
                    if (l.Enabled && match(l.SourceKey))
                        return true;
                }
                for (int s = 0; s < _extraCompositeScenes.Count; s++)
                {
                    var layers = _extraCompositeScenes[s].Config.Layers;
                    for (int i = 0; i < layers.Count; i++)
                    {
                        var l = layers[i];
                        if (l.Enabled && match(l.SourceKey))
                            return true;
                    }
                }
            }
            foreach (var extra in GetExtraSourcesSnapshot())
            {
                if (extra.Config.Kind == "ChromaKey" &&
                    (match(extra.Config.ChromaFgSource) || match(extra.Config.ChromaBgSource)))
                {
                    return true;
                }
                if (extra.Config.Kind == "InputRoi" &&
                    !string.IsNullOrWhiteSpace(extra.Config.RoiSource) &&
                    match(extra.Config.RoiSource))
                {
                    return true;
                }
                if (extra.Config.Kind == "Call" &&
                    !string.IsNullOrWhiteSpace(extra.Config.CallReturnSource) &&
                    !string.Equals(extra.Config.CallReturnSource, "PGM", StringComparison.OrdinalIgnoreCase) &&
                    match(extra.Config.CallReturnSource))
                {
                    return true;
                }
            }
            if (IsPipOverlayEnabled && !string.IsNullOrWhiteSpace(PipSource) && match(PipSource))
            {
                return true;
            }
            if (!string.IsNullOrWhiteSpace(FillKeyDskEngine.FillSource) && match(FillKeyDskEngine.FillSource))
            {
                return true;
            }
            if (!FillKeyDskEngine.IsLumaKeyMode && !string.IsNullOrWhiteSpace(FillKeyDskEngine.KeySource) && match(FillKeyDskEngine.KeySource))
            {
                return true;
            }
            return false;
        }

        internal void SyncCompositeSourceFlags()
        {
            foreach (var input in DynamicInputs)
            {
                if (input.Device != null)
                    input.Device.IsCompositeInput = IsSourceUsedInComposite(input.DisplayName);
            }
        }

        private void ClearPgmPreview()
        {
            if (_bmpOutput == null) return;
            byte[] black = new byte[480 * 270 * 4];
            for (int i = 0; i < black.Length; i += 4)
            {
                black[i] = 0;
                black[i + 1] = 0;
                black[i + 2] = 0;
                black[i + 3] = 255;
            }
            WritePgmPreviewFrame(black);
            AudioOutputL.Value = 0;
            AudioOutputR.Value = 0;
        }



        private void UpdateProgramSourceFlags()
        {
            var defaultBrush = (System.Windows.Media.Brush)FindResource("SourceButtonBg");
            var defaultTextBrush = (System.Windows.Media.Brush)FindResource("SourceButtonText");
            string defaultBgHex = (defaultBrush as System.Windows.Media.SolidColorBrush)?.Color.ToString() ?? "#333344";
            string defaultFgHex = (defaultTextBrush as System.Windows.Media.SolidColorBrush)?.Color.ToString() ?? "#ffffff";

            bool isPvw(int type, DeckLinkDevice? dev = null, ScreenInputViewModel? scr = null, WebcamInputViewModel? cam = null, string? compId = null, DynamicExtraSource? extra = null)
            {
                if (!_isPvwModeEnabled || _pvwSourceType != type) return false;
                return type switch
                {
                    0 => _pvwInput == dev && dev != null,
                    4 => _pvwScreen == scr,
                    5 => _pvwWebcam == cam,
                    9 => _pvwCompositeSceneId == compId,
                    10 => _pvwExtraSource == extra,
                    _ => true
                };
            }

            foreach (var input in DynamicInputs)
            {
                bool isActive = _activeSourceType == 0 && input.Device == _activeInput && _activeInput != null;
                bool pvw = !isActive && isPvw(0, dev: input.Device);
                if (input.Device != null) input.Device.IsProgramSource = isActive;
                input.BgColor = isActive ? "#d32f2f" : (pvw ? "#15803d" : defaultBgHex);
                input.FgColor = (isActive || pvw) ? "#ffffff" : defaultFgHex;
            }

            foreach (var scr in DynamicScreens)
            {
                bool isActive = _activeSourceType == 4 && _activeScreen == scr;
                bool pvw = !isActive && isPvw(4, scr: scr);
                scr.BgColor = isActive ? "#d32f2f" : (pvw ? "#15803d" : defaultBgHex);
                scr.FgColor = (isActive || pvw) ? "#ffffff" : defaultFgHex;
            }
            foreach (var cam in DynamicWebcams)
            {
                bool isActive = _activeSourceType == 5 && _activeWebcam == cam;
                bool pvw = !isActive && isPvw(5, cam: cam);
                cam.BgColor = isActive ? "#d32f2f" : (pvw ? "#15803d" : defaultBgHex);
                cam.FgColor = (isActive || pvw) ? "#ffffff" : defaultFgHex;
            }

            var activeBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xd3, 0x2f, 0x2f));
            var pvwBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x15, 0x80, 0x3d));
            var activeTextBrush = System.Windows.Media.Brushes.White;

            Action<System.Windows.Controls.Button?, bool, bool> applySourceButtonStyle = (btn, isActive, pvw) =>
            {
                if (btn == null) return;
                btn.Background = isActive ? activeBrush : (pvw ? pvwBrush : defaultBrush);
                btn.Foreground = (isActive || pvw) ? activeTextBrush : defaultTextBrush;
            };

            applySourceButtonStyle(BtnColorBars, _activeSourceType == 1, !(_activeSourceType == 1) && isPvw(1));
            applySourceButtonStyle(BtnMatte, _activeSourceType == 2, !(_activeSourceType == 2) && isPvw(2));
            applySourceButtonStyle(BtnMedia, _activeSourceType == 3, !(_activeSourceType == 3) && isPvw(3));
            applySourceButtonStyle(BtnYouTube, _activeSourceType == 6, !(_activeSourceType == 6) && isPvw(6));
            applySourceButtonStyle(BtnSrtSource, _activeSourceType == 11, !(_activeSourceType == 11) && isPvw(11));
            applySourceButtonStyle(BtnNdiSource, _activeSourceType == 8, !(_activeSourceType == 8) && isPvw(8));
            applySourceButtonStyle(BtnSpout2Source, _activeSourceType == 13, !(_activeSourceType == 13) && isPvw(13));
            applySourceButtonStyle(BtnOmtSource, _activeSourceType == 14, !(_activeSourceType == 14) && isPvw(14));
            applySourceButtonStyle(BtnHtmlSource, _activeSourceType == 7, !(_activeSourceType == 7) && isPvw(7));
            applySourceButtonStyle(BtnComposite, _activeSourceType == 9 && _activeCompositeSceneId == null, !(_activeSourceType == 9 && _activeCompositeSceneId == null) && isPvw(9, compId: null));
            foreach (var sc in _extraCompositeScenes)
            {
                bool activeSc = _activeSourceType == 9 && _activeCompositeSceneId == sc.Config.Id;
                applySourceButtonStyle(sc.CutButton, activeSc, !activeSc && isPvw(9, compId: sc.Config.Id));
            }
            foreach (var extra in GetExtraSourcesSnapshot())
            {
                bool activeEx = _activeSourceType == 10 && _activeExtraSource == extra;
                applySourceButtonStyle(extra.CutButton, activeEx, !activeEx && isPvw(10, extra: extra));
            }
            SyncCompositeSourceFlags();

            UpdatePgmActiveSourceLabel();

            bool isSysAudioActive = (StateSystemAudio == AudioState.ON) || (StateSystemAudio == AudioState.AFV && _activeSourceType == 4);
            applySourceButtonStyle(BtnSystemAudio, isSysAudioActive, false);

            bool isMicActive = _mainMicInput != null && (!DynamicMicStates.TryGetValue("MainMic", out var micSt) || micSt == AudioState.ON);
            if (BtnMicrophone != null) applySourceButtonStyle(BtnMicrophone, isMicActive, false);

            ApplyOutputButtonStyle(BtnRecord, LclRecorder?.IsRecording == true, "STOP RECORDING", "START RECORDING");
            ApplyOutputButtonStyle(BtnStream, YtStreamer?.IsStreaming == true, "STOP STREAM", "START STREAM");
            ApplyOutputButtonStyle(BtnStream2, YtStreamer2?.IsStreaming == true, "STOP STREAM 2", "START STREAM 2");
            ApplyOutputButtonStyle(BtnFbStream, FbStreamer?.IsStreaming == true, "STOP FB STREAM", "START FB STREAM");
            ApplyOutputButtonStyle(BtnNdi, NdiOut?.IsRunning == true, "STOP NDI", "START NDI");
            ApplyOutputButtonStyle(BtnVirtualCam, VirtualCamOut?.IsRunning == true, "STOP VIRTUAL CAM", "START VIRTUAL CAM");
            ApplyOutputButtonStyle(BtnSrt, SrtOut?.IsStreaming == true, "STOP SRT", "START SRT");

            UpdateHtmlSourceMuteState();
        }

        public static volatile bool AutoLowerThirdOnCut = true;
        private string _lastPgmNameForAutoL3rd = "";
        private readonly Dictionary<string, long> _autoL3rdCooldownMs = new(StringComparer.OrdinalIgnoreCase);

        private void TryTriggerLinkedLowerThird(string sourceName)
        {
            if (!AutoLowerThirdOnCut || string.IsNullOrWhiteSpace(sourceName)) return;
            if (string.Equals(sourceName, _lastPgmNameForAutoL3rd, StringComparison.OrdinalIgnoreCase)) return;
            _lastPgmNameForAutoL3rd = sourceName;

            LowerThirdPresetConfig? match = null;
            foreach (var p in LowerThirdPresets)
            {
                if (!string.IsNullOrWhiteSpace(p.LinkedSource) &&
                    string.Equals(p.LinkedSource.Trim(), sourceName.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    match = p;
                    break;
                }
            }
            if (match == null) return;

            long now = Environment.TickCount64;
            if (_autoL3rdCooldownMs.TryGetValue(sourceName, out long lastMs) && (now - lastMs) < 15000)
                return;
            _autoL3rdCooldownMs[sourceName] = now;

            LowerThirdTitle = match.Title ?? "";
            LowerThirdSubtitle = match.Subtitle ?? "";
            if (LowerThirdAutoHideSeconds <= 0.1)
                LowerThirdAutoHideSeconds = 5.0;
            RefreshLowerThirdOverlayContent(save: false);
            SetLowerThirdOverlayActiveState(true);
            Log($"[Auto-L3RD] Triggered '{LowerThirdTitle}' for {sourceName}");
        }

        internal void SwitchToSourceByDisplayName(string targetName)
        {
            if (string.IsNullOrWhiteSpace(targetName) || targetName == "(None)") return;
            bool prevBypass = _bypassPvwCue;
            _bypassPvwCue = true;
            try
            {
                var dl = DynamicInputs.FirstOrDefault(i => string.Equals(i.DisplayName, targetName, StringComparison.OrdinalIgnoreCase));
                if (dl != null) { SetActiveSource(0, dl.DisplayName, dl.Device); return; }

                var scr = DynamicScreens.FirstOrDefault(s => string.Equals(s.DisplayName, targetName, StringComparison.OrdinalIgnoreCase));
                if (scr != null) { SwitchToScreen(scr); return; }

                var cam = DynamicWebcams.FirstOrDefault(w => string.Equals(w.DisplayName, targetName, StringComparison.OrdinalIgnoreCase));
                if (cam != null) { SwitchToWebcam(cam); return; }

                var extra = GetExtraSourcesSnapshot().FirstOrDefault(x => string.Equals(x.Config.Name, targetName, StringComparison.OrdinalIgnoreCase));
                if (extra != null) { ActivateExtraSource(extra); return; }

                var comp = _extraCompositeScenes.FirstOrDefault(c => string.Equals(c.Config.Name, targetName, StringComparison.OrdinalIgnoreCase));
                if (comp != null) { comp.CutButton?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); return; }

                if (string.Equals(targetName, "Color Bars", StringComparison.OrdinalIgnoreCase)) BtnColorBars_Click(this, new RoutedEventArgs());
                else if (string.Equals(targetName, "Matte", StringComparison.OrdinalIgnoreCase) || string.Equals(targetName, "Matte Color", StringComparison.OrdinalIgnoreCase)) BtnMatte_Click(this, new RoutedEventArgs());
                else if (string.Equals(targetName, "Media", StringComparison.OrdinalIgnoreCase) || string.Equals(targetName, "Local Media", StringComparison.OrdinalIgnoreCase)) BtnMedia_Click(this, new RoutedEventArgs());
                else if (string.Equals(targetName, "Multi-Box", StringComparison.OrdinalIgnoreCase)) BtnComposite_Click(this, new RoutedEventArgs());
                else if (string.Equals(targetName, "YouTube", StringComparison.OrdinalIgnoreCase)) BtnYouTube_Click(this, new RoutedEventArgs());
                else if (string.Equals(targetName, "HTML", StringComparison.OrdinalIgnoreCase)) BtnHtmlSource_Click(this, new RoutedEventArgs());
                else if (string.Equals(targetName, "NDI", StringComparison.OrdinalIgnoreCase)) BtnNdiSource_Click(this, new RoutedEventArgs());
                else if (string.Equals(targetName, "SRT", StringComparison.OrdinalIgnoreCase)) BtnSrtSource_Click(this, new RoutedEventArgs());
                else if (string.Equals(targetName, "Spout2", StringComparison.OrdinalIgnoreCase)) BtnSpout2Source_Click(this, new RoutedEventArgs());
                else if (string.Equals(targetName, "OMT", StringComparison.OrdinalIgnoreCase)) BtnOmtSource_Click(this, new RoutedEventArgs());
            }
            finally
            {
                _bypassPvwCue = prevBypass;
            }
        }

        private StillStoreWindow? _stillStoreWindow;
        private BgmPlayerWindow? _bgmPlayerWindow;

        private string? GrabCurrentPgmStillPng()
        {
            byte[]? uyvy = null;
            if (_activeSourceType == 9 && LatestCompositeUyvy != null)
            {
                lock (_pgmLock) uyvy = (byte[])LatestCompositeUyvy.Clone();
            }
            else if (_activeSourceType == 10 && LatestExtraSourceUyvy != null)
            {
                lock (_pgmLock) uyvy = (byte[])LatestExtraSourceUyvy.Clone();
            }
            else
            {
                string? key = GetCurrentPgmCompositeSourceKey();
                if (!string.IsNullOrWhiteSpace(key))
                {
                    byte[]? resolved = ResolveCompositeSourceUyvy1080(key);
                    if (resolved != null && resolved.Length >= 1920 * 1080 * 2)
                        uyvy = (byte[])resolved.Clone();
                }
            }
            if (uyvy == null) return null;
            string? path = StillStoreWindow.SaveUyvy1080AsPng(uyvy);
            if (!string.IsNullOrWhiteSpace(path))
                Log($"[Still Store] Saved 1080p PNG: {path}");
            return path;
        }

        private void BtnStillStore_Click(object sender, RoutedEventArgs e)
        {
            if (_stillStoreWindow != null && _stillStoreWindow.IsLoaded)
            {
                BringWindowToFront(_stillStoreWindow);
                return;
            }
            _stillStoreWindow = new StillStoreWindow(
                GrabCurrentPgmStillPng,
                folder =>
                {
                    var existingDeck = GetExtraSourcesSnapshot().FirstOrDefault(x => x.Config.Kind == "SlideDeck" && x.SlideDeckSrc != null);
                    if (existingDeck?.SlideDeckSrc != null)
                    {
                        _ = existingDeck.SlideDeckSrc.LoadFolderAsync(folder, 0);
                        Log($"[Still Store] Loaded Stills folder into {existingDeck.Config.Name}");
                    }
                    else
                    {
                        var cfg = new ExtraSourceConfig
                        {
                            Id = "extra_slides_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                            Kind = "SlideDeck",
                            Name = NextExtraSourceName("Stills Deck"),
                            ColorHex = "#000000",
                            SlideDeckPath = folder,
                            AudioLevel = 0.0,
                            AudioState = "OFF"
                        };
                        AddDynamicExtraSource(cfg);
                        SaveCurrentSettings();
                    }
                })
            { Owner = this };
            _stillStoreWindow.Closed += (_, __) => _stillStoreWindow = null;
            _stillStoreWindow.Show();
        }

        private void BtnBgmPlayer_Click(object sender, RoutedEventArgs e)
        {
            if (_bgmPlayerWindow != null && _bgmPlayerWindow.IsLoaded)
            {
                BringWindowToFront(_bgmPlayerWindow);
                return;
            }
            _bgmPlayerWindow = new BgmPlayerWindow(BgmPlayer) { Owner = this };
            _bgmPlayerWindow.Closed += (_, __) => _bgmPlayerWindow = null;
            _bgmPlayerWindow.Show();
        }

        private void UpdatePgmActiveSourceLabel()
        {
            if (TxtPgmActiveSource == null) return;
            string pgmName = _activeSourceType switch
            {
                0 => DynamicInputs.FirstOrDefault(i => i.Device == _activeInput)?.DisplayName ?? ActiveInputName,
                1 => "Color Bars",
                2 => "Matte Color",
                3 => "Local Media",
                4 => _activeScreen?.DisplayName ?? "Screen",
                5 => _activeWebcam?.DisplayName ?? "Webcam",
                6 => "YouTube Live",
                7 => "HTML / Web",
                8 => "NDI Source",
                9 => _activeCompositeSceneId == null
                    ? "Multi-Box"
                    : (_extraCompositeScenes.FirstOrDefault(s => s.Config.Id == _activeCompositeSceneId)?.Config.Name ?? "Multi-Box"),
                10 => _activeExtraSource?.Config.Name ?? "Extra Source",
                11 => "SRT Input",
                12 => $"Instant Replay ({ReplayEngine.CurrentRate:0.##}×)",
                _ => ActiveInputName
            };
            int? srcNum = GetActiveSourceNumber();
            string finalPgmName = string.IsNullOrWhiteSpace(pgmName) ? "Unknown" : pgmName;
            ActiveColorGradeSourceKey = finalPgmName;
            TxtPgmActiveSource.Text = finalPgmName;
            TryTriggerLinkedLowerThird(finalPgmName);
            string transDesc = ActiveTransitionType == TransitionType.Cut
                ? "Cut"
                : $"{ActiveTransitionType} ({MixDurationSeconds:0.##}s)";
            AsRunLogger.RecordProgramSwitch(srcNum.HasValue ? $"#{srcNum.Value} {finalPgmName}" : finalPgmName, transDesc);
            if (TxtPgmSourceNumber != null)
            {
                TxtPgmSourceNumber.Text = srcNum.HasValue ? srcNum.Value.ToString() : "";
                TxtPgmSourceNumber.Visibility = srcNum.HasValue ? Visibility.Visible : Visibility.Collapsed;
            }

            if (TxtPgmMultiBoxSources != null)
            {
                if (_activeSourceType == 9)
                {
                    var layers = _activeCompositeSceneId == null
                        ? CompositeLayers
                        : _extraCompositeScenes.FirstOrDefault(s => s.Config.Id == _activeCompositeSceneId)?.Config.Layers;
                    var boxNames = layers?
                        .Where(l => l.Enabled && !string.IsNullOrWhiteSpace(l.SourceKey))
                        .Select(l => l.SourceKey.Trim())
                        .ToList();
                    TxtPgmMultiBoxSources.Text = (boxNames != null && boxNames.Count > 0)
                        ? "Boxes: " + string.Join(", ", boxNames)
                        : "Boxes: (none enabled)";
                    TxtPgmMultiBoxSources.Visibility = Visibility.Visible;
                }
                else
                {
                    TxtPgmMultiBoxSources.Text = "";
                    TxtPgmMultiBoxSources.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void UpdateHtmlSourceMuteState()
        {
            if (_htmlSource != null)
            {
                bool shouldPlayAudio = (StateHtml == AudioState.ON) || (StateHtml == AudioState.AFV && _activeSourceType == 7);
                _htmlSource.SetMuted(!shouldPlayAudio);
            }
            foreach (var extra in GetExtraSourcesSnapshot())
            {
                if (extra.HtmlSource != null && string.IsNullOrWhiteSpace(extra.HtmlSource.AudioChannelName))
                {
                    bool play = (extra.AudioState == AudioState.ON) || (extra.AudioState == AudioState.AFV && _activeSourceType == 10 && _activeExtraSource == extra);
                    extra.HtmlSource.SetMuted(!play);
                }
            }
        }

        private void BtnColorBars_Click(object sender, RoutedEventArgs e)
        {
            if (HandlePvwCueIfEnabled(1, "Color Bars")) return;
            if (_activeSourceType != 1) BeginMixIfEnabled();
            _activeSourceType = 1; ActiveSourceType = 1; ActiveInputName = "Color Bars";
            _activeScreen = null; _activeWebcam = null; _activeInput = null;
            UpdateProgramSourceFlags();
            Log("Switched to Color Bars");
            UpdatePgmPreviewSynthetic();
            double val = 50 * ColorBarsAudioLevel * PgmAudioLevel;
            AudioOutputL.Value = val;
            AudioOutputR.Value = val;
        }
        private void PreviewColorBars_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => BtnColorBars_Click(null, null);

        private void BtnMatte_Click(object sender, RoutedEventArgs e)
        {
            if (HandlePvwCueIfEnabled(2, "Matte Color")) return;
            if (_activeSourceType != 2) BeginMixIfEnabled();
            _activeSourceType = 2; ActiveSourceType = 2; ActiveInputName = "Matte";
            _activeScreen = null; _activeWebcam = null; _activeInput = null;
            UpdateProgramSourceFlags();
            Log("Switched to Matte");
            UpdatePgmPreviewSynthetic();
            AudioOutputL.Value = 0;
            AudioOutputR.Value = 0;
        }
        private void PreviewMatte_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => BtnMatte_Click(null, null);

        [ThreadStatic]
        private static Dictionary<string, byte[]>? _tlsCompositeScratchPerSource;

        private byte[]? GetCompositeScratchBuffer(string key)
        {
            var dict = _tlsCompositeScratchPerSource ??= new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            if (!dict.TryGetValue(key, out var buf) || buf.Length != 1920 * 1080 * 2)
            {
                buf = new byte[1920 * 1080 * 2];
                dict[key] = buf;
            }
            return buf;
        }

        internal unsafe byte[]? ResolveCompositeSourceUyvy1080(string sourceKey)
        {
            byte[]? raw = ResolveRawCompositeSourceUyvy1080(sourceKey);
            if (raw == null || raw.Length < 1920 * 1080 * 2 || !ColorGradeEngine.IsAnyActiveFor(sourceKey))
                return raw;

            byte[] dst = GetCompositeScratchBuffer("cg:" + sourceKey)!;
            Buffer.BlockCopy(raw, 0, dst, 0, 1920 * 1080 * 2);
            fixed (byte* ptr = dst)
            {
                ColorGradeEngine.ApplyToUyvy1080(sourceKey, ptr);
            }
            return dst;
        }

        private byte[]? ResolveRawCompositeSourceUyvy1080(string sourceKey)
        {
            foreach (var input in DynamicInputs)
            {
                if (string.Equals(input.DisplayName, sourceKey, StringComparison.OrdinalIgnoreCase))
                    return input.Device?.GetLatestCompositeUyvy1080();
            }

            if (string.Equals(sourceKey, "YouTube", StringComparison.OrdinalIgnoreCase))
                return LatestYouTubeUyvy;
            if (string.Equals(sourceKey, "SRT", StringComparison.OrdinalIgnoreCase))
                return LatestSrtUyvy;
            if (string.Equals(sourceKey, "NDI", StringComparison.OrdinalIgnoreCase))
                return LatestNdiUyvy;
            if (string.Equals(sourceKey, "Spout2", StringComparison.OrdinalIgnoreCase))
                return LatestSpout2Uyvy;
            if (string.Equals(sourceKey, "OMT", StringComparison.OrdinalIgnoreCase))
                return LatestOmtUyvy;
            if (string.Equals(sourceKey, "HTML", StringComparison.OrdinalIgnoreCase))
                return LatestHtmlSourceUyvy;
            if (string.Equals(sourceKey, "Color Bars", StringComparison.OrdinalIgnoreCase))
                return _compositeColorBarsUyvy ??= BuildSyntheticUyvy1080(1);

            if (string.Equals(sourceKey, "Media", StringComparison.OrdinalIgnoreCase))
            {
                return LatestMediaCompositeUyvy;
            }

            foreach (var scr in DynamicScreens)
            {
                if (string.Equals(scr.DisplayName, sourceKey, StringComparison.OrdinalIgnoreCase))
                {
                    var bgra = scr.Context?.Pgm1080Buffer;
                    if (bgra == null || bgra.Length != 1920 * 1080 * 4) return null;
                    var dst = GetCompositeScratchBuffer(scr.DisplayName)!;
                    ConvertBgra1080ToUyvy1080(bgra, dst);
                    return dst;
                }
            }

            foreach (var cam in DynamicWebcams)
            {
                if (string.Equals(cam.DisplayName, sourceKey, StringComparison.OrdinalIgnoreCase))
                {
                    var bgra = cam.Source?.GetLatestPgmPixels();
                    if (bgra == null || bgra.Length != 1920 * 1080 * 4) return null;
                    var dst = GetCompositeScratchBuffer(cam.DisplayName)!;
                    ConvertBgra1080ToUyvy1080(bgra, dst);
                    return dst;
                }
            }

            foreach (var extra in GetExtraSourcesSnapshot())
            {
                if (string.Equals(extra.Config.Name, sourceKey, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(extra.Config.Id, sourceKey, StringComparison.OrdinalIgnoreCase))
                {
                    return extra.HasFrame ? extra.Uyvy1080 : null;
                }
            }

            return null;
        }

        private static readonly object _compositeRenderLock = new object();
        private readonly byte[] _compositeEditWorkUyvy = new byte[1920 * 1080 * 2];
        private readonly byte[] _compositeEditPreview480 = new byte[480 * 270 * 4];

        internal void RefreshCompositeScene(
            System.Collections.Generic.List<CompositeLayerConfig> layers,
            string bgHex,
            System.Windows.Media.Imaging.WriteableBitmap? tileBmp,
            bool writeToPgmOutput,
            bool updatePgmPreview)
        {
            CompositeLayerConfig[] snapshot;
            string renderBgHex = bgHex;
            bool isFlyAnimating = false;
            if (writeToPgmOutput && CompositeFlyAnimator.TryBuildFrame(out var animLayers, out var animBg))
            {
                snapshot = animLayers;
                renderBgHex = animBg;
                isFlyAnimating = true;
            }
            else
            {
                lock (_compositeLock)
                {
                    snapshot = layers.ToArray();
                }
            }

            byte[] workUyvy = writeToPgmOutput ? _compositeWorkUyvy : _compositeEditWorkUyvy;
            byte[] prev480 = writeToPgmOutput ? _compositePreview480 : _compositeEditPreview480;
            byte[] previewCopy;

            lock (_compositeRenderLock)
            {
                CompositeSceneCompositor.CompositeFrame(snapshot, ResolveCompositeSourceUyvy1080, workUyvy, prev480, renderBgHex, ResolveCompositeSourceAudioPeak);

                if (writeToPgmOutput)
                {
                    lock (_pgmLock)
                    {
                        if (LatestCompositeUyvy == null || LatestCompositeUyvy.Length != workUyvy.Length)
                            LatestCompositeUyvy = new byte[workUyvy.Length];
                        Buffer.BlockCopy(workUyvy, 0, LatestCompositeUyvy, 0, workUyvy.Length);
                    }
                }

                previewCopy = (byte[])prev480.Clone();
            }

            Application.Current.Dispatcher.BeginInvoke(() =>
            {
                if (!isFlyAnimating)
                    tileBmp?.WritePixels(new Int32Rect(0, 0, 480, 270), previewCopy, 480 * 4, 0);
                if (updatePgmPreview && _activeSourceType == 9)
                {
                    WritePgmPreviewFrame(previewCopy);
                }
            });
        }

        private void RefreshCompositeFrame(bool updatePgmPreview)
            => SourceManager.RefreshCompositeFrame(this, updatePgmPreview);

        private float ResolveCompositeSourceAudioPeak(string sourceKey)
        {
            if (string.IsNullOrWhiteSpace(sourceKey)) return 0f;
            float direct = GetSourceAudioPeak(sourceKey);
            if (direct > 0.001f) return direct;

            foreach (var input in DynamicInputs)
            {
                if (string.Equals(input.DisplayName, sourceKey, StringComparison.OrdinalIgnoreCase))
                {
                    float p = GetSourceAudioPeak(input.DisplayName);
                    if (p > 0.001f) return p;
                    return (float)Math.Clamp(Math.Max(input.AudioL, input.AudioR) / 100.0, 0.0, 1.0);
                }
            }

            foreach (var extra in GetExtraSourcesSnapshot())
            {
                if (string.Equals(extra.Config.Name, sourceKey, StringComparison.OrdinalIgnoreCase))
                {
                    float p = GetSourceAudioPeak(extra.Config.Id);
                    if (p > 0.001f) return p;
                    if (extra.Config.Kind == "Call")
                        return GetSourceAudioPeak("Call_" + extra.Config.Id);
                    return 0f;
                }
            }

            return 0f;
        }

        private string? GetCurrentPgmCompositeSourceKey()
        {
            return _activeSourceType switch
            {
                0 => DynamicInputs.FirstOrDefault(i => i.Device == _activeInput)?.DisplayName,
                1 => "Color Bars",
                2 => "Matte",
                3 => "Media",
                4 => _activeScreen?.DisplayName,
                5 => _activeWebcam?.DisplayName,
                6 => "YouTube",
                7 => "HTML",
                8 => "NDI",
                10 => _activeExtraSource?.Config.Name,
                11 => "SRT",
                13 => "Spout2",
                14 => "OMT",
                _ => null
            };
        }

        private bool TryBeginCompositeFlyTransition(IReadOnlyList<CompositeLayerConfig> toLayers, string toBgHex)
        {
            if (!IsMixEnabled || ActiveTransitionType != TransitionType.Merge)
                return false;

            IReadOnlyList<CompositeLayerConfig> fromLayers;
            string fromBgHex = "#000000";

            if (_activeSourceType == 9)
            {
                if (CompositeFlyAnimator.TryBuildFrame(out var midLayers, out var midBg))
                {
                    fromLayers = midLayers;
                    fromBgHex = midBg;
                }
                else
                {
                    var curExtra = string.IsNullOrEmpty(_activeCompositeSceneId)
                        ? null
                        : _extraCompositeScenes.FirstOrDefault(s => s.Config.Id == _activeCompositeSceneId);
                    lock (_compositeLock)
                    {
                        fromLayers = CompositeFlyAnimator.CloneLayers(curExtra != null ? curExtra.Config.Layers : CompositeLayers);
                        fromBgHex = curExtra != null ? curExtra.Config.BackgroundHex : CompositeBackgroundHex;
                    }
                }
            }
            else
            {
                string? key = GetCurrentPgmCompositeSourceKey();
                if (string.IsNullOrWhiteSpace(key))
                    return false;

                fromLayers = new List<CompositeLayerConfig>
                {
                    new CompositeLayerConfig
                    {
                        Enabled = true,
                        SourceKey = key,
                        DestXPct = 0,
                        DestYPct = 0,
                        DestWPct = 100,
                        DestHPct = 100,
                        BorderPx = 0
                    }
                };
            }

            List<CompositeLayerConfig> targetCopy;
            lock (_compositeLock)
                targetCopy = CompositeFlyAnimator.CloneLayers(toLayers);

            CompositeFlyAnimator.Start(fromLayers, fromBgHex, targetCopy, toBgHex, MixDurationSeconds);
            BeginAudioCrossfadeOnly();
            return true;
        }

        private void BtnComposite_Click(object? sender, RoutedEventArgs? e)
        {
            if (HandlePvwCueIfEnabled(9, "Multi-Box", compositeSceneId: null)) return;
            bool flyStarted = false;
            if (_activeSourceType != 9 || _activeCompositeSceneId != null)
            {
                flyStarted = TryBeginCompositeFlyTransition(CompositeLayers, CompositeBackgroundHex);
                if (!flyStarted)
                    BeginMixIfEnabled();
            }
            if (flyStarted)
            {
                // Pre-render frame 0 of the fly animation into LatestCompositeUyvy BEFORE flipping ActiveSourceType=9
                RefreshCompositeScene(CompositeLayers, CompositeBackgroundHex, _bmpComposite, true, false);
            }
            _activeCompositeSceneId = null;
            _activeSourceType = 9; ActiveSourceType = 9; ActiveInputName = "Multi-Box";
            _activeScreen = null; _activeWebcam = null; _activeInput = null;
            UpdateProgramSourceFlags();
            Log("Switched to Multi-Box");
            RefreshCompositeFrame(true);
        }
        private void PreviewComposite_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => BtnComposite_Click(null, null);

        private readonly byte[] _isoCompositeWorkUyvy = new byte[1920 * 1080 * 2];
        private readonly byte[] _isoCompositePreview480 = new byte[480 * 270 * 4];

        internal byte[]? ResolveIsoOrReturnUyvy1080(string sourceKey)
        {
            if (string.IsNullOrWhiteSpace(sourceKey)) return null;

            // Normalize display names from SwitcherPanel / Multiviewer to internal compositor keys
            string key = sourceKey.Trim();
            if (string.Equals(key, "Local Video", StringComparison.OrdinalIgnoreCase)) key = "Media";
            else if (string.Equals(key, "YouTube Live", StringComparison.OrdinalIgnoreCase)) key = "YouTube";
            else if (string.Equals(key, "SRT Input", StringComparison.OrdinalIgnoreCase)) key = "SRT";
            else if (string.Equals(key, "HTML / Web", StringComparison.OrdinalIgnoreCase)) key = "HTML";
            else if (string.Equals(key, "NDI Source", StringComparison.OrdinalIgnoreCase)) key = "NDI";
            else if (string.Equals(key, "Spout2 Input", StringComparison.OrdinalIgnoreCase)) key = "Spout2";
            else if (string.Equals(key, "OMT Input", StringComparison.OrdinalIgnoreCase)) key = "OMT";
            else if (string.Equals(key, "Matte Color", StringComparison.OrdinalIgnoreCase)) key = "Matte";

            if (string.Equals(key, "Multi-Box", StringComparison.OrdinalIgnoreCase))
            {
                CompositeLayerConfig[] snapshot;
                lock (_compositeLock) snapshot = CompositeLayers.ToArray();
                lock (_compositeRenderLock)
                {
                    CompositeSceneCompositor.CompositeFrame(snapshot, ResolveCompositeSourceUyvy1080, _isoCompositeWorkUyvy, _isoCompositePreview480, CompositeBackgroundHex);
                    return (byte[])_isoCompositeWorkUyvy.Clone();
                }
            }

            var extraComp = _extraCompositeScenes.FirstOrDefault(s =>
                string.Equals(s.Config.Name, key, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(s.Config.Id, key, StringComparison.OrdinalIgnoreCase));
            if (extraComp != null)
            {
                CompositeLayerConfig[] snapshot;
                lock (_compositeLock) snapshot = extraComp.Config.Layers.ToArray();
                lock (_compositeRenderLock)
                {
                    CompositeSceneCompositor.CompositeFrame(snapshot, ResolveCompositeSourceUyvy1080, _isoCompositeWorkUyvy, _isoCompositePreview480, extraComp.Config.BackgroundHex);
                    return (byte[])_isoCompositeWorkUyvy.Clone();
                }
            }

            return ResolveCompositeSourceUyvy1080(key);
        }

        private System.Collections.Generic.List<string> BuildIsoSelectableSourceList()
        {
            var list = BuildCompositeSourceList();
            if (!list.Contains("Multi-Box")) list.Add("Multi-Box");
            foreach (var sc in _extraCompositeScenes)
            {
                if (!string.IsNullOrWhiteSpace(sc.Config.Name) && !list.Contains(sc.Config.Name))
                    list.Add(sc.Config.Name);
            }
            return list;
        }

        internal System.Collections.Generic.List<string> BuildCompositeSourceList()
        {
            var sources = new System.Collections.Generic.List<string>();
            foreach (var input in DynamicInputs) sources.Add(input.DisplayName);
            foreach (var scr in DynamicScreens) sources.Add(scr.DisplayName);
            foreach (var cam in DynamicWebcams) sources.Add(cam.DisplayName);
            sources.Add("Media");
            sources.Add("YouTube");
            sources.Add("SRT");
            sources.Add("HTML");
            sources.Add("NDI");
            sources.Add("Spout2");
            sources.Add("OMT");
            sources.Add("Color Bars");
            foreach (var extra in GetExtraSourcesSnapshot())
            {
                sources.Add(extra.Config.Name);
            }
            return sources;
        }

        private void OpenCompositeEditor(
            string? sceneId,
            string title,
            System.Collections.Generic.List<CompositeLayerConfig> layers,
            System.Windows.Media.Imaging.WriteableBitmap previewBmp,
            Func<string> getBgHex,
            Action<string> setBgHex)
        {
            var dlg = new CompositeEditorWindow(
                layers,
                BuildCompositeSourceList(),
                previewBmp,
                getBgHex,
                setBgHex,
                () =>
                {
                    SyncCompositeSourceFlags();

            UpdatePgmActiveSourceLabel();
                    if (sceneId == _activeCompositeSceneId)
                        RefreshCompositeFrame(_activeSourceType == 9);
                    else
                        RefreshCompositeScene(layers, getBgHex(), previewBmp, false, false);
                    SaveCurrentSettings();
                },
                beforeLayers =>
                {
                    if (_activeSourceType == 9 && sceneId == _activeCompositeSceneId)
                    {
                        List<CompositeLayerConfig> afterCopy;
                        lock (_compositeLock)
                            afterCopy = CompositeFlyAnimator.CloneLayers(layers);
                        double dur = Math.Max(0.45, MixDurationSeconds);
                        CompositeFlyAnimator.Start(beforeLayers, getBgHex(), afterCopy, getBgHex(), dur);
                    }
                })
            {
                Owner = this,
                Title = title
            };
            _editingCompositeSceneId = sceneId;
            _isCompositeEditorOpen = true;
            try
            {
                dlg.ShowDialog();
            }
            finally
            {
                _isCompositeEditorOpen = false;
                _editingCompositeSceneId = null;
            }
        }

        private void BtnEditComposite_Click(object sender, RoutedEventArgs e)
        {
            OpenCompositeEditor(
                null,
                "Multi-Box / Composite Layout Editor",
                CompositeLayers,
                _bmpComposite,
                () => CompositeBackgroundHex,
                hex => CompositeBackgroundHex = hex);
        }

        private void BtnAddCompositeScene_Click(object sender, RoutedEventArgs e)
        {
            int num = _extraCompositeScenes.Count + 2;
            var cfg = new CompositeSceneConfig
            {
                Id = "S" + DateTime.UtcNow.Ticks,
                Name = $"Multi-Box {num}",
                BackgroundHex = "#000000",
                Layers = CompositeSceneCompositor.CreateDefaultLayers()
            };
            var scene = AddDynamicCompositeScene(cfg);
            SyncCompositeSourceFlags();

            UpdatePgmActiveSourceLabel();
            RefreshCompositeFrame(false);
            SaveCurrentSettings();
            OpenCompositeEditor(
                scene.Config.Id,
                $"{scene.Config.Name} - Layout Editor",
                scene.Config.Layers,
                scene.PreviewBmp,
                () => scene.Config.BackgroundHex,
                hex => scene.Config.BackgroundHex = hex);
        }

        internal DynamicCompositeScene AddDynamicCompositeScene(CompositeSceneConfig cfg)
        {
            if (string.IsNullOrWhiteSpace(cfg.Id)) cfg.Id = "S" + Guid.NewGuid().ToString("N").Substring(0, 8);
            if (cfg.Layers == null || cfg.Layers.Count == 0) cfg.Layers = CompositeSceneCompositor.CreateDefaultLayers();

            var bmp = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);

            var border = new Border
            {
                Name = "TileComposite_" + cfg.Id,
                Style = (Style)FindResource("SourceTilePanel")
            };

            var stack = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };

            var imgBorder = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(0, 0, 0, 10),
                HorizontalAlignment = HorizontalAlignment.Center,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            imgBorder.SetResourceReference(Border.BorderBrushProperty, "ControlBorder");
            imgBorder.SetResourceReference(Border.BackgroundProperty, "ImageBg");
            var img = new System.Windows.Controls.Image
            {
                Source = bmp,
                Stretch = System.Windows.Media.Stretch.Uniform,
                Width = 178,
                Height = 100
            };
            imgBorder.Child = img;
            stack.Children.Add(imgBorder);

            var cutBtn = new Button
            {
                Content = cfg.Name,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Height = 36,
                Margin = new Thickness(0, 0, 0, 8),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            cutBtn.SetResourceReference(Button.BackgroundProperty, "ButtonBg");
            cutBtn.SetResourceReference(Button.ForegroundProperty, "TextPrimary");
            stack.Children.Add(cutBtn);

            var bottomGrid = new Grid();
            bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });

            var editBtn = new Button
            {
                Content = "Edit Layout...",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Height = 26,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"Configure layout for {cfg.Name}"
            };
            editBtn.SetResourceReference(Button.BackgroundProperty, "ButtonAltBg");
            editBtn.SetResourceReference(Button.ForegroundProperty, "TextPrimary");
            Grid.SetColumn(editBtn, 0);
            bottomGrid.Children.Add(editBtn);

            var renBtn = new Button
            {
                Content = "✎",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Height = 26,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"Rename {cfg.Name}"
            };
            renBtn.SetResourceReference(Button.BackgroundProperty, "ButtonAltBg");
            renBtn.SetResourceReference(Button.ForegroundProperty, "TextPrimary");
            Grid.SetColumn(renBtn, 2);
            bottomGrid.Children.Add(renBtn);

            var delBtn = new Button
            {
                Content = "✕",
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Height = 26,
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x8e, 0x24, 0x24)),
                Foreground = System.Windows.Media.Brushes.White,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"Remove {cfg.Name} from source panel"
            };
            Grid.SetColumn(delBtn, 4);
            bottomGrid.Children.Add(delBtn);

            stack.Children.Add(bottomGrid);
            border.Child = stack;

            var scene = new DynamicCompositeScene
            {
                Config = cfg,
                PreviewBmp = bmp,
                TileBorder = border,
                CutButton = cutBtn
            };

            Action activateScene = () =>
            {
                if (HandlePvwCueIfEnabled(9, scene.Config.Name, compositeSceneId: scene.Config.Id)) return;
                bool flyStarted = false;
                if (_activeSourceType != 9 || _activeCompositeSceneId != scene.Config.Id)
                {
                    flyStarted = TryBeginCompositeFlyTransition(scene.Config.Layers, scene.Config.BackgroundHex);
                    if (!flyStarted)
                        BeginMixIfEnabled();
                }
                if (flyStarted)
                {
                    // Pre-render frame 0 of the fly animation into LatestCompositeUyvy BEFORE flipping ActiveSourceType=9
                    RefreshCompositeScene(scene.Config.Layers, scene.Config.BackgroundHex, scene.PreviewBmp, true, false);
                }
                _activeCompositeSceneId = scene.Config.Id;
                _activeSourceType = 9; ActiveSourceType = 9; ActiveInputName = scene.Config.Name;
                _activeScreen = null; _activeWebcam = null; _activeInput = null;
                UpdateProgramSourceFlags();
                Log($"Switched to {scene.Config.Name}");
                RefreshCompositeFrame(true);
            };

            cutBtn.Click += (_, _) => activateScene();
            imgBorder.MouseLeftButtonDown += (_, _) => activateScene();
            renBtn.Click += (_, _) =>
            {
                string? newName = PromptRenameDialog("Rename Multi-Box Scene", scene.Config.Name);
                if (!string.IsNullOrWhiteSpace(newName) && newName != scene.Config.Name)
                {
                    scene.Config.Name = newName;
                    cutBtn.Content = newName;
                    editBtn.ToolTip = $"Configure layout for {newName}";
                    renBtn.ToolTip = $"Rename {newName}";
                    delBtn.ToolTip = $"Remove {newName} from source panel";
                    if (_activeSourceType == 9 && _activeCompositeSceneId == scene.Config.Id)
                        ActiveInputName = newName;
                    SaveCurrentSettings();
                }
            };
            editBtn.Click += (_, _) => OpenCompositeEditor(
                scene.Config.Id,
                $"{scene.Config.Name} - Layout Editor",
                scene.Config.Layers,
                scene.PreviewBmp,
                () => scene.Config.BackgroundHex,
                hex => scene.Config.BackgroundHex = hex);
            delBtn.Click += (_, _) => RemoveDynamicCompositeScene(scene);
            border.Tag = cfg.Id;

            _extraCompositeScenes.Add(scene);

            int insertIdx = SwitcherPanel.Children.IndexOf(TileComposite);
            if (insertIdx >= 0)
            {
                int offset = 1;
                while (insertIdx + offset < SwitcherPanel.Children.Count &&
                       SwitcherPanel.Children[insertIdx + offset] is FrameworkElement fe &&
                       fe.Name.StartsWith("TileComposite_", StringComparison.Ordinal))
                {
                    offset++;
                }
                SwitcherPanel.Children.Insert(insertIdx + offset, border);
            }
            else
            {
                SwitcherPanel.Children.Add(border);
            }

            UpdateSourceNumbers();
            return scene;
        }

        private void RemoveDynamicCompositeScene(DynamicCompositeScene scene)
        {
            if (_activeSourceType == 9 && _activeCompositeSceneId == scene.Config.Id)
            {
                BtnComposite_Click(null, null);
            }
            _extraCompositeScenes.Remove(scene);
            SwitcherPanel.Children.Remove(scene.TileBorder);
            SyncCompositeSourceFlags();
            UpdateSourceNumbers();

            UpdatePgmActiveSourceLabel();
            SaveCurrentSettings();
        }

        private readonly System.Collections.Generic.HashSet<string> _hiddenSourceKeys = new(StringComparer.OrdinalIgnoreCase);

        private bool IsDynamicRemovableTile(FrameworkElement fe)
        {
            if (fe.Tag is string tag &&
                (tag.StartsWith("extra_", StringComparison.OrdinalIgnoreCase) ||
                 tag.StartsWith("comp_", StringComparison.OrdinalIgnoreCase)))
                return true;
            return false;
        }

        private string GetTileFriendlyName(FrameworkElement fe)
        {
            if (fe == TileMedia) return "Local Video";
            if (fe == TileYouTube) return "YouTube Live";
            if (fe == TileSrt) return "SRT Input";
            if (fe == TileNdi) return "NDI Source";
            if (fe == TileSpout2) return "Spout2 Input";
            if (fe == TileOmt) return "OMT Input";
            if (fe == TileHtmlSource) return "HTML / Web";
            if (fe == TileColorBars) return "Color Bars";
            if (fe == TileMatte) return "Matte";
            if (fe == TileComposite) return "Multi-Box Scene";
            if (fe == TileSystemAudio) return "System Audio";
            if (fe == TileMicrophone) return "Microphone";
            if (fe.DataContext is DeckLinkInputViewModel dl) return dl.DisplayName;
            if (fe.DataContext is ScreenInputViewModel scr) return scr.DisplayName;
            if (fe.DataContext is WebcamInputViewModel cam) return cam.DisplayName;
            return !string.IsNullOrEmpty(fe.Name) ? fe.Name : "Source";
        }

        private void PauseBuiltInSourceIfUnused(FrameworkElement fe)
        {
            try
            {
                if (fe.DataContext is ScreenInputViewModel scr)
                {
                    scr.IsHidden = true;
                    return;
                }
                if (fe.DataContext is WebcamInputViewModel cam)
                {
                    cam.IsHidden = true;
                    bool inUse = (_activeSourceType == 5 && _activeWebcam == cam) || IsSourceUsedInComposite(cam.DisplayName);
                    if (!inUse && cam.Source != null) _ = cam.Source.StopAsync();
                    return;
                }
                if (fe == TileYouTube && _activeSourceType != 6 && !IsSourceUsedInComposite("YouTube"))
                {
                    _youtubeSource?.Stop();
                    if (BtnConnectYouTube != null) BtnConnectYouTube.IsEnabled = true;
                    if (BtnDisconnectYouTube != null) BtnDisconnectYouTube.IsEnabled = false;
                }
                else if (fe == TileHtmlSource && _activeSourceType != 7 && !IsSourceUsedInComposite("HTML"))
                {
                    _htmlSource?.Stop();
                    if (BtnDisconnectHtmlSource != null) BtnDisconnectHtmlSource.IsEnabled = false;
                }
                else if (fe == TileNdi && _activeSourceType != 8 && !IsSourceUsedInComposite("NDI"))
                {
                    _ndiSource?.Stop();
                }
                else if (fe == TileSrt && _activeSourceType != 11 && !IsSourceUsedInComposite("SRT"))
                {
                    _srtSource?.Stop();
                }
                else if (fe == TileSpout2 && _activeSourceType != 13 && !IsSourceUsedInComposite("Spout2"))
                {
                    _spout2Source?.Stop();
                }
                else if (fe == TileOmt && _activeSourceType != 14 && !IsSourceUsedInComposite("OMT"))
                {
                    _omtSource?.Stop();
                }
                else if (fe == TileMedia && _activeSourceType != 3 && !IsSourceUsedInComposite("Local Media"))
                {
                    if (_mediaSource != null && _mediaSource.HasActiveMedia) _mediaSource.Pause();
                }
            }
            catch { }
        }

        private void ResumeBuiltInSource(FrameworkElement fe)
        {
            try
            {
                if (fe.DataContext is ScreenInputViewModel scr)
                {
                    scr.IsHidden = false;
                    return;
                }
                if (fe.DataContext is WebcamInputViewModel cam)
                {
                    cam.IsHidden = false;
                    if (cam.Descriptor != null && cam.Source != null && !cam.Source.IsRunning)
                        _ = cam.Source.StartAsync(cam.Descriptor);
                    return;
                }
            }
            catch { }
        }

        private void HideBuiltInSourceTile(FrameworkElement fe)
        {
            string key = GetTileIdentifier(fe);
            if (!string.IsNullOrWhiteSpace(key))
                _hiddenSourceKeys.Add(key);
            fe.Visibility = Visibility.Collapsed;
            PauseBuiltInSourceIfUnused(fe);
            UpdateSourceNumbers();
            SaveCurrentSettings();
            if (TxtStatus != null)
                TxtStatus.Text = $"Removed & paused '{GetTileFriendlyName(fe)}' (re-add anytime from + Add Source)";
        }

        private void RestoreBuiltInSourceTile(FrameworkElement fe)
        {
            string key = GetTileIdentifier(fe);
            if (!string.IsNullOrWhiteSpace(key))
                _hiddenSourceKeys.Remove(key);
            fe.Visibility = Visibility.Visible;
            ResumeBuiltInSource(fe);
            UpdateSourceNumbers();
            SaveCurrentSettings();
            if (TxtStatus != null)
                TxtStatus.Text = $"Restored '{GetTileFriendlyName(fe)}'";
        }

        internal void ApplySavedHiddenSources()
        {
            if (SwitcherPanel == null) return;
            foreach (var fe in SwitcherPanel.Children.OfType<FrameworkElement>())
            {
                if (IsDynamicRemovableTile(fe)) continue;
                string key = GetTileIdentifier(fe);
                if (!string.IsNullOrWhiteSpace(key) && _hiddenSourceKeys.Contains(key))
                {
                    fe.Visibility = Visibility.Collapsed;
                    PauseBuiltInSourceIfUnused(fe);
                }
            }
            UpdateSourceNumbers();
        }

        private void BtnAddSourceMenu_Click(object sender, RoutedEventArgs e)
        {
            if (BtnAddSourceMenu?.ContextMenu != null)
            {
                var menu = BtnAddSourceMenu.ContextMenu;
                for (int i = menu.Items.Count - 1; i >= 0; i--)
                {
                    if (menu.Items[i] is FrameworkElement mi && Equals(mi.Tag, "RestoreHiddenItem"))
                        menu.Items.RemoveAt(i);
                }

                var hiddenTiles = SwitcherPanel?.Children
                    .OfType<FrameworkElement>()
                    .Where(fe => !IsDynamicRemovableTile(fe) && fe.Visibility != Visibility.Visible)
                    .ToList();

                if (hiddenTiles != null && hiddenTiles.Count > 0)
                {
                    var darkBg = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(29, 34, 48));
                    var accentFg = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(147, 197, 253));

                    menu.Items.Add(new System.Windows.Controls.Separator { Tag = "RestoreHiddenItem" });
                    menu.Items.Add(new System.Windows.Controls.MenuItem
                    {
                        Header = $"— RESTORE REMOVED ({hiddenTiles.Count}) —",
                        IsEnabled = false,
                        FontSize = 10,
                        FontWeight = FontWeights.Bold,
                        Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                        Background = darkBg,
                        Tag = "RestoreHiddenItem"
                    });

                    foreach (var tile in hiddenTiles)
                    {
                        var capturedTile = tile;
                        var item = new System.Windows.Controls.MenuItem
                        {
                            Header = "↩  " + GetTileFriendlyName(capturedTile),
                            Background = darkBg,
                            Foreground = System.Windows.Media.Brushes.White,
                            Tag = "RestoreHiddenItem"
                        };
                        item.Click += (_, __) => RestoreBuiltInSourceTile(capturedTile);
                        menu.Items.Add(item);
                    }

                    if (hiddenTiles.Count > 1)
                    {
                        var restoreAll = new System.Windows.Controls.MenuItem
                        {
                            Header = "↩  Restore All Removed Sources",
                            FontWeight = FontWeights.SemiBold,
                            Background = darkBg,
                            Foreground = accentFg,
                            Tag = "RestoreHiddenItem"
                        };
                        restoreAll.Click += (_, __) =>
                        {
                            foreach (var t in hiddenTiles)
                            {
                                string k = GetTileIdentifier(t);
                                if (!string.IsNullOrWhiteSpace(k)) _hiddenSourceKeys.Remove(k);
                                t.Visibility = Visibility.Visible;
                                ResumeBuiltInSource(t);
                            }
                            UpdateSourceNumbers();
                            SaveCurrentSettings();
                            if (TxtStatus != null) TxtStatus.Text = "Restored all removed sources.";
                        };
                        menu.Items.Add(restoreAll);
                    }
                }

                menu.PlacementTarget = BtnAddSourceMenu;
                menu.IsOpen = true;
            }
        }

        private string NextExtraSourceName(string baseLabel)
        {
            var existing = GetExtraSourcesSnapshot();
            int n = 2;
            while (existing.Any(x => string.Equals(x.Config.Name, $"{baseLabel} {n}", StringComparison.OrdinalIgnoreCase)))
                n++;
            return $"{baseLabel} {n}";
        }

        private void MenuAddMatte_Click(object sender, RoutedEventArgs e)
        {
            var cfg = new ExtraSourceConfig
            {
                Id = "extra_matte_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Kind = "Matte",
                Name = NextExtraSourceName("Matte"),
                ColorHex = "#0055AA"
            };
            AddDynamicExtraSource(cfg);
            SaveCurrentSettings();
        }

        private void MenuAddHtml_Click(object sender, RoutedEventArgs e)
        {
            var cfg = new ExtraSourceConfig
            {
                Id = "extra_html_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Kind = "Html",
                Name = NextExtraSourceName("HTML"),
                Url = "https://www.google.com",
                Fps = 25,
                AudioState = "AFV"
            };
            AddDynamicExtraSource(cfg);
            SaveCurrentSettings();
        }

        private void MenuAddVirtualCam_Click(object sender, RoutedEventArgs e)
        {
            var cfg = new ExtraSourceConfig
            {
                Id = "extra_vcam_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Kind = "VirtualCam",
                Name = NextExtraSourceName("Virtual Cam"),
                Url = ""
            };
            AddDynamicExtraSource(cfg);
            SaveCurrentSettings();
        }

        private void MenuAddWindow_Click(object sender, RoutedEventArgs e)
        {
            var cfg = new ExtraSourceConfig
            {
                Id = "extra_win_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Kind = "Window",
                Name = NextExtraSourceName("Window"),
                Url = ""
            };
            AddDynamicExtraSource(cfg);
            SaveCurrentSettings();
        }

        private void MenuAddYouTube_Click(object sender, RoutedEventArgs e)
        {
            var cfg = new ExtraSourceConfig
            {
                Id = "extra_yt_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Kind = "YouTube",
                Name = NextExtraSourceName("YouTube"),
                Url = "",
                AudioLevel = 1.0,
                AudioState = "AFV"
            };
            AddDynamicExtraSource(cfg);
            SaveCurrentSettings();
        }

        private void MenuAddSrt_Click(object sender, RoutedEventArgs e)
        {
            var cfg = new ExtraSourceConfig
            {
                Id = "extra_srt_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Kind = "SRT",
                Name = NextExtraSourceName("SRT"),
                Url = "",
                AudioLevel = 1.0,
                AudioState = "AFV"
            };
            AddDynamicExtraSource(cfg);
            SaveCurrentSettings();
        }

        private void MenuAddSpout2_Click(object sender, RoutedEventArgs e)
        {
            var cfg = new ExtraSourceConfig
            {
                Id = "extra_spout2_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Kind = "Spout2",
                Name = NextExtraSourceName("Spout2"),
                Url = "",
                AudioLevel = 1.0,
                AudioState = "OFF"
            };
            AddDynamicExtraSource(cfg);
            SaveCurrentSettings();
        }

        private void MenuAddOmt_Click(object sender, RoutedEventArgs e)
        {
            var cfg = new ExtraSourceConfig
            {
                Id = "extra_omt_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Kind = "Omt",
                Name = NextExtraSourceName("OMT"),
                Url = "",
                AudioLevel = 1.0,
                AudioState = "AFV"
            };
            AddDynamicExtraSource(cfg);
            SaveCurrentSettings();
        }

        private void MenuAddCall_Click(object sender, RoutedEventArgs e)
        {
            string token = Guid.NewGuid().ToString("N").Substring(0, 8);
            var cfg = new ExtraSourceConfig
            {
                Id = "extra_call_" + token,
                Kind = "Call",
                Name = NextExtraSourceName("Call"),
                Url = $"https://vdo.ninja/?push=guest_{token}&room=dls_{token}&autostart",
                AudioLevel = 1.0,
                AudioState = "AFV"
            };
            AddDynamicExtraSource(cfg);
            SaveCurrentSettings();
        }

        private static string DeriveCallReceiveUrl(string guestOrViewUrl)
        {
            string u = (guestOrViewUrl ?? "").Trim();
            if (string.IsNullOrWhiteSpace(u)) return "";
            if (u.Contains("push=", StringComparison.OrdinalIgnoreCase))
            {
                string viewUrl = System.Text.RegularExpressions.Regex.Replace(
                    u, @"([?&])push=([^&]+)", "$1view=$2",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!viewUrl.Contains("solo", StringComparison.OrdinalIgnoreCase))
                    viewUrl += "&solo";
                if (!viewUrl.Contains("cleanoutput", StringComparison.OrdinalIgnoreCase))
                    viewUrl += "&cleanoutput";
                if (!viewUrl.Contains("autostart", StringComparison.OrdinalIgnoreCase))
                    viewUrl += "&autostart";
                if (!viewUrl.Contains("volume=", StringComparison.OrdinalIgnoreCase))
                    viewUrl += "&volume=100";
                return viewUrl;
            }
            return u;
        }

        private static string DeriveCallReturnPublishUrl(string guestOrViewUrl)
        {
            string u = (guestOrViewUrl ?? "").Trim();
            if (string.IsNullOrWhiteSpace(u) || !u.Contains("room=", StringComparison.OrdinalIgnoreCase))
                return "";
            string retUrl = System.Text.RegularExpressions.Regex.IsMatch(u, @"([?&])push=([^&]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                ? System.Text.RegularExpressions.Regex.Replace(
                    u, @"([?&])push=([^&]+)", "$1push=host_$2",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                : u + (u.Contains('?') ? "&" : "?") + "push=host_" + Guid.NewGuid().ToString("N").Substring(0, 6);

            if (!retUrl.Contains("webcam", StringComparison.OrdinalIgnoreCase))
                retUrl += "&webcam";
            if (!retUrl.Contains("autostart", StringComparison.OrdinalIgnoreCase))
                retUrl += "&autostart";
            if (!retUrl.Contains("cleanoutput", StringComparison.OrdinalIgnoreCase))
                retUrl += "&cleanoutput";
            if (!retUrl.Contains("stereo", StringComparison.OrdinalIgnoreCase))
                retUrl += "&stereo";
            if (!retUrl.Contains("bitrate=", StringComparison.OrdinalIgnoreCase))
                retUrl += "&bitrate=1500";
            if (!retUrl.Contains("audiobitrate=", StringComparison.OrdinalIgnoreCase))
                retUrl += "&audiobitrate=128";
            return retUrl;
        }

        private void MenuAddNdi_Click(object sender, RoutedEventArgs e)
        {
            var cfg = new ExtraSourceConfig
            {
                Id = "extra_ndi_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Kind = "Ndi",
                Name = NextExtraSourceName("NDI"),
                Url = "",
                AudioLevel = 1.0,
                AudioState = "AFV"
            };
            AddDynamicExtraSource(cfg);
            SaveCurrentSettings();
        }

        private void MenuAddMedia_Click(object sender, RoutedEventArgs e)
        {
            var cfg = new ExtraSourceConfig
            {
                Id = "extra_media_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Kind = "Media",
                Name = NextExtraSourceName("Media"),
                Url = "",
                AudioLevel = 1.0,
                AudioState = "AFV"
            };
            AddDynamicExtraSource(cfg);
            SaveCurrentSettings();
        }

        private void MenuAddChromaKey_Click(object sender, RoutedEventArgs e)
        {
            var cfg = new ExtraSourceConfig
            {
                Id = "extra_chroma_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Kind = "ChromaKey",
                Name = NextExtraSourceName("Chroma Key"),
                ChromaFgSource = "",
                ChromaBgSource = "Color Bars",
                ChromaKeyHex = "#00B140",
                AudioLevel = 0.0,
                AudioState = "OFF"
            };
            AddDynamicExtraSource(cfg);
            SyncCompositeSourceFlags();
            SaveCurrentSettings();
        }

        private void MenuAddScreenRegion_Click(object sender, RoutedEventArgs e)
        {
            var cfg = new ExtraSourceConfig
            {
                Id = "extra_sroi_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Kind = "ScreenRegion",
                Name = NextExtraSourceName("Screen ROI"),
                RoiScreenX = 100,
                RoiScreenY = 100,
                RoiScreenW = 960,
                RoiScreenH = 540,
                RoiCaptureCursor = false,
                RoiKeepAspect = true,
                AudioLevel = 0.0,
                AudioState = "OFF"
            };
            AddDynamicExtraSource(cfg);
            SaveCurrentSettings();
        }

        private void MenuAddInputRoi_Click(object sender, RoutedEventArgs e)
        {
            var cfg = new ExtraSourceConfig
            {
                Id = "extra_iroi_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Kind = "InputRoi",
                Name = NextExtraSourceName("Input ROI"),
                RoiSource = "Input 1",
                RoiXPercent = 25.0,
                RoiYPercent = 25.0,
                RoiWPercent = 50.0,
                RoiHPercent = 50.0,
                RoiLockAspect = true,
                AudioLevel = 0.0,
                AudioState = "OFF"
            };
            AddDynamicExtraSource(cfg);
            SyncCompositeSourceFlags();
            SaveCurrentSettings();
        }

        private void MenuAddFrameServer_Click(object sender, RoutedEventArgs e)
        {
            var cfg = new ExtraSourceConfig
            {
                Id = "extra_fs_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Kind = "FrameServer",
                Name = NextExtraSourceName("FrameServer"),
                Url = FrameServerChannels.Defaults[1],
                AudioLevel = 0.0,
                AudioState = "OFF"
            };
            AddDynamicExtraSource(cfg);
            SaveCurrentSettings();
        }

        private void MenuAddSlideDeck_Click(object sender, RoutedEventArgs e)
        {
            var cfg = new ExtraSourceConfig
            {
                Id = "extra_slides_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Kind = "SlideDeck",
                Name = NextExtraSourceName("Slides"),
                ColorHex = "#000000",
                SlideDeckPath = "",
                SlideIndex = 0,
                SlideFillMode = false,
                SlideLoop = true,
                SlideAutoAdvance = false,
                SlideIntervalSeconds = 10,
                AudioLevel = 0.0,
                AudioState = "OFF"
            };
            AddDynamicExtraSource(cfg);
            SaveCurrentSettings();
        }

        private void MenuAddCountdownSlate_Click(object sender, RoutedEventArgs e)
        {
            var cfg = new ExtraSourceConfig
            {
                Id = "extra_cd_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Kind = "CountdownSlate",
                Name = NextExtraSourceName("Countdown"),
                ColorHex = "#0B1120",
                CountdownHeading = "STARTING SOON",
                CountdownSubtitle = "We'll be live shortly — thank you for watching",
                CountdownUseClock = false,
                CountdownTargetClock = "19:00",
                CountdownDurationSec = 300,
                CountdownAccentHex = "#38BDF8",
                CountdownAutoTakeSource = "(None)",
                AudioLevel = 0.0,
                AudioState = "OFF"
            };
            AddDynamicExtraSource(cfg);
            SaveCurrentSettings();
        }

        internal void WarnSourceUnavailable(string sourceName, string reason = "Source is not available")
        {
            string msg = $"{sourceName}: {reason} — stayed on current PGM";
            Log(msg);
            if (TxtStatus != null) TxtStatus.Text = msg;
        }

        private void ActivateExtraSource(DynamicExtraSource extra)
        {
            bool isAvailable = extra.Config.Kind switch
            {
                "YouTube" => extra.YtSource != null && extra.YtSource.IsStreaming,
                "SRT" => extra.SrtSrc != null && extra.SrtSrc.IsStreaming,
                "Ndi" => extra.NdiSrc != null && extra.NdiSrc.IsStreaming,
                "Spout2" => extra.Spout2Src != null && extra.Spout2Src.IsLive,
                "Omt" => extra.OmtSrc != null && extra.OmtSrc.IsStreaming,
                "FrameServer" => extra.FrameServerSrc != null && extra.FrameServerSrc.IsConnected,
                "VirtualCam" => extra.VirtualCamSrc != null && extra.VirtualCamSrc.IsStreaming,
                "Window" => extra.WindowCaptureSrc != null && extra.WindowCaptureSrc.IsStreaming,
                "ScreenRegion" => extra.ScreenRegionSrc != null && extra.ScreenRegionSrc.IsStreaming,
                "SlideDeck" => extra.SlideDeckSrc != null && extra.SlideDeckSrc.HasSlides,
                "Html" or "Call" => extra.HtmlSource != null && extra.HtmlSource.IsRunning,
                "Media" => extra.MediaSrc != null && extra.MediaSrc.HasActiveMedia,
                _ => true // Matte, ChromaKey, InputRoi
            };
            if (!isAvailable)
            {
                WarnSourceUnavailable(extra.Config.Name, "Source is offline");
                return;
            }
            if (HandlePvwCueIfEnabled(10, extra.Config.Name, extraSource: extra)) return;
            if (_activeSourceType != 10 || _activeExtraSource != extra) BeginMixIfEnabled();
            _activeSourceType = 10;
            ActiveSourceType = 10;
            ActiveInputName = extra.Config.Id;
            _activeExtraSource = extra;
            _activeScreen = null;
            _activeWebcam = null;
            _activeInput = null;
            _activeCompositeSceneId = null;

            if (extra.HtmlSource != null)
            {
                var pgmBgra = extra.HtmlSource.GetLatestPgmPixels();
                if (pgmBgra != null && pgmBgra.Length == 1920 * 1080 * 4)
                {
                    ConvertBgra1080ToUyvy1080(pgmBgra, extra.Uyvy1080);
                    extra.HasFrame = true;
                }
            }

            lock (_pgmLock)
            {
                if (LatestExtraSourceUyvy == null || LatestExtraSourceUyvy.Length != 1920 * 1080 * 2)
                    LatestExtraSourceUyvy = new byte[1920 * 1080 * 2];
                Buffer.BlockCopy(extra.Uyvy1080, 0, LatestExtraSourceUyvy, 0, extra.Uyvy1080.Length);
            }
            WritePgmPreviewFrame(extra.Preview480);
            PushFullscreenPreviewFrame(LatestExtraSourceUyvy);
            UpdateProgramSourceFlags();
            Log($"Switched to {extra.Config.Name}");
        }

        private void RefreshChromaKeySingle(DynamicExtraSource extra, bool isPgm)
            => SourceManager.RefreshChromaKeySingle(this, extra, isPgm);

        private void RefreshAllChromaKeyThumbnails(ref int tick, bool force = false)
        {
            foreach (var extra in GetExtraSourcesSnapshot())
            {
                if (extra.Config.Kind != "ChromaKey") continue;
                if (_activeSourceType == 10 && _activeExtraSource == extra) continue;
                if (extra.IsChromaEditorOpen || force)
                {
                    RefreshChromaKeySingle(extra, false);
                }
            }
        }

        private void RefreshAllChromaKeyEditorsOnly()
        {
            foreach (var extra in GetExtraSourcesSnapshot())
            {
                if (extra.Config.Kind == "ChromaKey" && extra.IsChromaEditorOpen)
                {
                    RefreshChromaKeySingle(extra, false);
                }
            }
        }

        private void RefreshInputRoiSingle(DynamicExtraSource extra, bool isPgm)
            => SourceManager.RefreshInputRoiSingle(this, extra, isPgm);

        private void RefreshAllInputRoiThumbnails(bool force = false)
        {
            foreach (var extra in GetExtraSourcesSnapshot())
            {
                if (extra.Config.Kind != "InputRoi") continue;
                if (_activeSourceType == 10 && _activeExtraSource == extra) continue;
                if (extra.IsRoiEditorOpen || force)
                {
                    RefreshInputRoiSingle(extra, false);
                }
            }
        }

        private void RefreshAllInputRoiEditorsOnly()
        {
            foreach (var extra in GetExtraSourcesSnapshot())
            {
                if (extra.Config.Kind == "InputRoi" && extra.IsRoiEditorOpen)
                {
                    RefreshInputRoiSingle(extra, false);
                }
            }
        }

        private void UpdateExtraMatteBuffers(DynamicExtraSource extra)
        {
            CompositeSceneCompositor.FillColorUyvy1080(extra.Uyvy1080, extra.Config.ColorHex);
            extra.HasFrame = true;

            byte r = 0, g = 85, b = 170;
            try
            {
                var c = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(extra.Config.ColorHex);
                r = c.R; g = c.G; b = c.B;
            }
            catch { }

            var buf = extra.Preview480;
            for (int i = 0; i < buf.Length; i += 4)
            {
                buf[i] = b; buf[i + 1] = g; buf[i + 2] = r; buf[i + 3] = 255;
            }
            extra.PreviewBitmap?.WritePixels(new Int32Rect(0, 0, 480, 270), buf, 480 * 4, 0);
            if (extra.ColorSwatch != null)
            {
                extra.ColorSwatch.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
            }
            if (_activeSourceType == 10 && _activeExtraSource == extra)
            {
                lock (_pgmLock)
                {
                    if (LatestExtraSourceUyvy == null || LatestExtraSourceUyvy.Length != 1920 * 1080 * 2)
                        LatestExtraSourceUyvy = new byte[1920 * 1080 * 2];
                    Buffer.BlockCopy(extra.Uyvy1080, 0, LatestExtraSourceUyvy, 0, extra.Uyvy1080.Length);
                }
                WritePgmPreviewFrame(buf);
            }
        }

        private string? PromptRenameDialog(string title, string currentName)
        {
            var dlg = new Window
            {
                Title = title,
                Width = 350,
                SizeToContent = SizeToContent.Height,
                MinHeight = 155,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(24, 28, 38)),
                Foreground = System.Windows.Media.Brushes.White
            };
            var sp = new System.Windows.Controls.StackPanel { Margin = new Thickness(14) };
            sp.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = "Enter new name:",
                FontSize = 12,
                Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(200, 210, 230)),
                Margin = new Thickness(0, 0, 0, 6)
            });
            var tb = new System.Windows.Controls.TextBox
            {
                Text = currentName,
                Height = 28,
                FontSize = 12.5,
                Padding = new Thickness(6, 3, 6, 3),
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(16, 20, 28)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(65, 85, 120)),
                Margin = new Thickness(0, 0, 0, 12)
            };
            tb.SelectAll();
            sp.Children.Add(tb);

            var btnPanel = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnCancel = new System.Windows.Controls.Button
            {
                Content = "Cancel",
                Width = 76,
                Height = 28,
                Margin = new Thickness(0, 0, 8, 0),
                IsCancel = true,
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(55, 65, 81)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            var btnOk = new System.Windows.Controls.Button
            {
                Content = "Save",
                Width = 76,
                Height = 28,
                IsDefault = true,
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(46, 125, 50)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            btnOk.Click += (_, __) => dlg.DialogResult = true;
            btnPanel.Children.Add(btnCancel);
            btnPanel.Children.Add(btnOk);
            sp.Children.Add(btnPanel);
            dlg.Content = sp;
            tb.Focus();

            return dlg.ShowDialog() == true ? tb.Text.Trim() : null;
        }

        private void RenameCompositeSourceKey(string oldName, string newName)
        {
            if (string.IsNullOrWhiteSpace(oldName) || string.IsNullOrWhiteSpace(newName)) return;
            lock (_compositeLock)
            {
                foreach (var l in CompositeLayers)
                {
                    if (string.Equals(l.SourceKey, oldName, StringComparison.OrdinalIgnoreCase))
                        l.SourceKey = newName;
                }
                foreach (var sc in _extraCompositeScenes)
                {
                    foreach (var l in sc.Config.Layers)
                    {
                        if (string.Equals(l.SourceKey, oldName, StringComparison.OrdinalIgnoreCase))
                            l.SourceKey = newName;
                    }
                }
            }
        }

        private DynamicExtraSource AddDynamicExtraSource(ExtraSourceConfig cfg)
        {
            if (string.IsNullOrWhiteSpace(cfg.Id))
                cfg.Id = "extra_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            if (string.IsNullOrWhiteSpace(cfg.Name))
                cfg.Name = NextExtraSourceName(cfg.Kind);

            var extra = new DynamicExtraSource(cfg);
            lock (_extraSourcesLock) _extraSources.Add(extra);

            var bmp = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            extra.PreviewBitmap = bmp;

            var tile = new System.Windows.Controls.Border
            {
                Name = "TileExtra_" + cfg.Id,
                Width = 232,
                Margin = new Thickness(5),
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(29, 34, 48)),
                BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(45, 55, 76)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8)
            };

            var stack = new System.Windows.Controls.StackPanel();

            // Header row: Name + Rename (✎) + Remove (✕)
            var headerGrid = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 6) };
            headerGrid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });

            string icon = cfg.Kind == "Matte" ? "🎨 " : cfg.Kind == "Html" ? "🌐 " : cfg.Kind == "Ndi" || cfg.Kind == "FrameServer" ? "📡 " : cfg.Kind == "VirtualCam" ? "📷 " : cfg.Kind == "Window" ? "🪟 " : cfg.Kind == "ScreenRegion" ? "✂ " : cfg.Kind == "InputRoi" ? "🔍 " : cfg.Kind == "SlideDeck" ? "📑 " : cfg.Kind == "CountdownSlate" ? "⏳ " : cfg.Kind == "Media" ? "🎬 " : cfg.Kind == "ChromaKey" ? "🟩 " : cfg.Kind == "Call" ? "📞 " : "▶ ";
            var titleTxt = new System.Windows.Controls.TextBlock
            {
                Text = icon + cfg.Name,
                Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(220, 232, 255)),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(26, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = "Double-click to rename"
            };
            extra.TitleText = titleTxt;
            Action renameExtra = () =>
            {
                string? newName = PromptRenameDialog("Rename Source", cfg.Name);
                if (!string.IsNullOrWhiteSpace(newName) && newName != cfg.Name)
                {
                    string oldName = cfg.Name;
                    cfg.Name = newName;
                    titleTxt.Text = icon + newName;
                    extra.CutButton.Content = newName.ToUpperInvariant();
                    RenameCompositeSourceKey(oldName, newName);
                    SyncCompositeSourceFlags();

            UpdatePgmActiveSourceLabel();
                    SaveCurrentSettings();
                }
            };
            titleTxt.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) renameExtra(); };
            System.Windows.Controls.Grid.SetColumn(titleTxt, 0);
            headerGrid.Children.Add(titleTxt);

            var btnRename = new System.Windows.Controls.Button
            {
                Content = "✎",
                Width = 20,
                Height = 20,
                Background = System.Windows.Media.Brushes.Transparent,
                Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(160, 170, 190)),
                BorderThickness = new Thickness(0),
                FontSize = 11,
                Cursor = System.Windows.Input.Cursors.Hand,
                Focusable = false,
                ToolTip = "Rename Source"
            };
            btnRename.Click += (_, __) => renameExtra();
            System.Windows.Controls.Grid.SetColumn(btnRename, 1);
            headerGrid.Children.Add(btnRename);

            var btnRemove = new System.Windows.Controls.Button
            {
                Content = "✕",
                Width = 20,
                Height = 20,
                Background = System.Windows.Media.Brushes.Transparent,
                Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(160, 170, 190)),
                BorderThickness = new Thickness(0),
                FontSize = 11,
                Cursor = System.Windows.Input.Cursors.Hand,
                Focusable = false,
                ToolTip = "Remove Source"
            };
            btnRemove.Click += (_, __) => RemoveDynamicExtraSource(extra);
            System.Windows.Controls.Grid.SetColumn(btnRemove, 2);
            headerGrid.Children.Add(btnRemove);
            stack.Children.Add(headerGrid);

            // Preview image
            var previewBorder = new System.Windows.Controls.Border
            {
                Height = 118,
                Background = System.Windows.Media.Brushes.Black,
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(0, 0, 0, 6),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            var img = new System.Windows.Controls.Image
            {
                Source = bmp,
                Stretch = System.Windows.Media.Stretch.Uniform
            };
            previewBorder.Child = img;
            previewBorder.MouseDown += (_, __) => ActivateExtraSource(extra);
            stack.Children.Add(previewBorder);

            // Kind-specific controls
            if (cfg.Kind == "Matte")
            {
                var row = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 6) };
                row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var swatch = new System.Windows.Controls.Border
                {
                    Width = 26,
                    Height = 24,
                    CornerRadius = new CornerRadius(4),
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(80, 95, 120)),
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(0, 0, 6, 0),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = "Pick Color"
                };
                extra.ColorSwatch = swatch;
                swatch.MouseLeftButtonDown += (_, __) =>
                {
                    using var cd = new System.Windows.Forms.ColorDialog();
                    try
                    {
                        var wc = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(cfg.ColorHex);
                        cd.Color = System.Drawing.Color.FromArgb(wc.R, wc.G, wc.B);
                    }
                    catch { }
                    if (cd.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    {
                        cfg.ColorHex = $"#{cd.Color.R:X2}{cd.Color.G:X2}{cd.Color.B:X2}";
                        UpdateExtraMatteBuffers(extra);
                        SaveCurrentSettings();
                    }
                };
                System.Windows.Controls.Grid.SetColumn(swatch, 0);
                row.Children.Add(swatch);

                var btnPick = new System.Windows.Controls.Button
                {
                    Content = "Pick Color",
                    Height = 24,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 46, 66)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 77, 112)),
                    BorderThickness = new Thickness(1),
                    FontSize = 11,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false
                };
                btnPick.Click += (_, __) =>
                {
                    using var cd = new System.Windows.Forms.ColorDialog();
                    try
                    {
                        var wc = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(cfg.ColorHex);
                        cd.Color = System.Drawing.Color.FromArgb(wc.R, wc.G, wc.B);
                    }
                    catch { }
                    if (cd.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    {
                        cfg.ColorHex = $"#{cd.Color.R:X2}{cd.Color.G:X2}{cd.Color.B:X2}";
                        UpdateExtraMatteBuffers(extra);
                        SaveCurrentSettings();
                    }
                };
                System.Windows.Controls.Grid.SetColumn(btnPick, 1);
                row.Children.Add(btnPick);
                stack.Children.Add(row);

                UpdateExtraMatteBuffers(extra);
            }
            else if (cfg.Kind == "Html")
            {
                var htmlSrc = new HtmlBrowserSource(false, cfg.Id) { TargetFps = 60 };
                extra.HtmlSource = htmlSrc;

                htmlSrc.OnPreviewBufferUpdated += bgra480 =>
                {
                    Buffer.BlockCopy(bgra480, 0, extra.Preview480, 0, Math.Min(bgra480.Length, extra.Preview480.Length));
                    Dispatcher.BeginInvoke(() =>
                    {
                        extra.PreviewBitmap.WritePixels(new Int32Rect(0, 0, 480, 270), ColorGradeEngine.ApplyToBgra480OrOriginal(extra.Config.Name, bgra480), 480 * 4, 0);
                        if (_activeSourceType == 10 && _activeExtraSource == extra)
                            WritePgmPreviewFrame(bgra480);
                    });
                };
                htmlSrc.OnUyvy1080Updated += uyvy1080 =>
                {
                    Buffer.BlockCopy(uyvy1080, 0, extra.Uyvy1080, 0, Math.Min(uyvy1080.Length, extra.Uyvy1080.Length));
                    extra.HasFrame = true;
                    if (_activeSourceType == 10 && _activeExtraSource == extra)
                    {
                        lock (_pgmLock)
                        {
                            if (LatestExtraSourceUyvy == null || LatestExtraSourceUyvy.Length != 1920 * 1080 * 2)
                                LatestExtraSourceUyvy = new byte[1920 * 1080 * 2];
                            Buffer.BlockCopy(uyvy1080, 0, LatestExtraSourceUyvy, 0, Math.Min(uyvy1080.Length, LatestExtraSourceUyvy.Length));
                        }
                    }
                };

                var urlBox = new System.Windows.Controls.TextBox
                {
                    Text = cfg.Url ?? "",
                    Height = 24,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(18, 22, 32)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 77, 112)),
                    FontSize = 10.5,
                    Padding = new Thickness(4, 2, 4, 2),
                    Margin = new Thickness(0, 0, 0, 4)
                };
                urlBox.LostFocus += (_, __) => { cfg.Url = urlBox.Text.Trim(); SaveCurrentSettings(); };
                stack.Children.Add(urlBox);

                var ctrlRow = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 4) };
                ctrlRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                ctrlRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
                ctrlRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });

                var btnStart = new System.Windows.Controls.Button
                {
                    Content = "Load",
                    Height = 24,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 46, 66)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 77, 112)),
                    BorderThickness = new Thickness(1),
                    FontSize = 11,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false,
                    Margin = new Thickness(0, 0, 4, 0)
                };
                extra.StartStopButton = btnStart;

                var cmbMute = new System.Windows.Controls.ComboBox
                {
                    Width = 58,
                    Height = 24,
                    FontSize = 10
                };
                cmbMute.Items.Add("AFV");
                cmbMute.Items.Add("ON");
                cmbMute.Items.Add("OFF");
                cmbMute.SelectedIndex = (int)extra.AudioState;
                cmbMute.SelectionChanged += (_, __) =>
                {
                    if (cmbMute.SelectedIndex >= 0)
                    {
                        extra.AudioState = (AudioState)cmbMute.SelectedIndex;
                        cfg.AudioState = extra.AudioState.ToString();
                        UpdateHtmlSourceMuteState();
                        SaveCurrentSettings();
                    }
                };

                btnStart.Click += async (_, __) =>
                {
                    try
                    {
                        if (!extra.IsRunning)
                        {
                            cfg.Url = urlBox.Text.Trim();
                            if (string.IsNullOrWhiteSpace(cfg.Url)) return;
                            extra.IsRunning = true;
                            btnStart.Content = "Stop";
                            SaveCurrentSettings();
                            await htmlSrc.StartAsync(cfg.Url);
                            UpdateHtmlSourceMuteState();
                        }
                        else
                        {
                            extra.IsRunning = false;
                            btnStart.Content = "Load";
                            htmlSrc.Stop();
                        }
                    }
                    catch (Exception ex)
                    {
                        extra.IsRunning = false;
                        btnStart.Content = "Load";
                        Log($"Extra HTML '{cfg.Name}' error: {ex.Message}");
                    }
                };

                System.Windows.Controls.Grid.SetColumn(btnStart, 0);
                System.Windows.Controls.Grid.SetColumn(cmbMute, 1);
                ctrlRow.Children.Add(btnStart);
                ctrlRow.Children.Add(cmbMute);
                stack.Children.Add(ctrlRow);

                var statusTxt = new System.Windows.Controls.TextBlock
                {
                    Text = "Idle",
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(145, 160, 185)),
                    FontSize = 10,
                    Margin = new Thickness(0, 0, 0, 4),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                extra.StatusText = statusTxt;
                htmlSrc.OnStatusChanged += (st, _, __) => Dispatcher.BeginInvoke(() => statusTxt.Text = st);
                stack.Children.Add(statusTxt);
            }
            else if (cfg.Kind == "YouTube" || cfg.Kind == "SRT")
            {
                bool isSrt = cfg.Kind == "SRT";
                YouTubeSource? ytSrc = isSrt ? null : new YouTubeSource { AudioChannelName = cfg.Id };
                SrtSource? srtSrc = isSrt ? new SrtSource { AudioChannelName = cfg.Id } : null;
                extra.YtSource = ytSrc;
                extra.SrtSrc = srtSrc;

                var barL = new System.Windows.Controls.ProgressBar
                {
                    Orientation = System.Windows.Controls.Orientation.Vertical,
                    Minimum = 0,
                    Maximum = 100,
                    Width = 5,
                    Height = 86,
                    Margin = new Thickness(0, 0, 4, 0),
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0, 230, 118)),
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(18, 22, 32))
                };
                var barR = new System.Windows.Controls.ProgressBar
                {
                    Orientation = System.Windows.Controls.Orientation.Vertical,
                    Minimum = 0,
                    Maximum = 100,
                    Width = 5,
                    Height = 86,
                    Margin = new Thickness(4, 0, 4, 0),
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0, 230, 118)),
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(18, 22, 32))
                };
                var sldVol = new System.Windows.Controls.Slider
                {
                    Orientation = System.Windows.Controls.Orientation.Vertical,
                    Height = 72,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Minimum = 0,
                    Maximum = 1.5,
                    Value = extra.AudioLevel > 0 ? extra.AudioLevel : 1.0,
                    SmallChange = 0.05,
                    LargeChange = 0.1,
                    ToolTip = "Audio Gain"
                };
                var txtVol = new System.Windows.Controls.TextBlock
                {
                    Text = $"{Math.Round(sldVol.Value * 100)}%",
                    FontSize = 9,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(160, 170, 190)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 2, 0, 0)
                };
                var volStack = new System.Windows.Controls.StackPanel
                {
                    Orientation = System.Windows.Controls.Orientation.Vertical,
                    VerticalAlignment = VerticalAlignment.Center,
                    Width = 30
                };
                volStack.Children.Add(sldVol);
                volStack.Children.Add(txtVol);
                extra.AudioLevel = sldVol.Value;
                sldVol.ValueChanged += (_, __) =>
                {
                    extra.AudioLevel = sldVol.Value;
                    cfg.AudioLevel = sldVol.Value;
                    txtVol.Text = $"{Math.Round(sldVol.Value * 100)}%";
                    SaveCurrentSettings();
                };

                var overlayIcon = new System.Windows.Controls.TextBlock
                {
                    Text = isSrt ? "📶" : "▶",
                    FontSize = 18,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = new System.Windows.Media.SolidColorBrush(isSrt
                        ? System.Windows.Media.Color.FromRgb(56, 189, 248)
                        : System.Windows.Media.Color.FromRgb(255, 51, 51)),
                    Margin = new Thickness(0, 0, 0, 2)
                };
                var overlayStatus = new System.Windows.Controls.TextBlock
                {
                    Text = "OFFLINE",
                    FontSize = 10,
                    FontWeight = FontWeights.Bold,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(160, 170, 190)),
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                var statusOverlay = new System.Windows.Controls.StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    IsHitTestVisible = false
                };
                statusOverlay.Children.Add(overlayIcon);
                statusOverlay.Children.Add(overlayStatus);

                stack.Children.Remove(previewBorder);
                previewBorder.Child = null;
                previewBorder.Height = 86;
                previewBorder.Width = 152;
                previewBorder.Margin = new Thickness(0);
                var previewGrid = new System.Windows.Controls.Grid();
                previewGrid.Children.Add(img);
                previewGrid.Children.Add(statusOverlay);
                previewBorder.Child = previewGrid;

                var meterRow = new System.Windows.Controls.StackPanel
                {
                    Orientation = System.Windows.Controls.Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 6)
                };
                meterRow.Children.Add(barL);
                meterRow.Children.Add(previewBorder);
                meterRow.Children.Add(barR);
                meterRow.Children.Add(volStack);
                stack.Children.Add(meterRow);

                Action<double, double> onAudio = (vl, vr) =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        barL.Value = Math.Min(100, vl * extra.AudioLevel);
                        barR.Value = Math.Min(100, vr * extra.AudioLevel);
                    });
                };
                Action<byte[]> onPreview = bgra480 =>
                {
                    Buffer.BlockCopy(bgra480, 0, extra.Preview480, 0, Math.Min(bgra480.Length, extra.Preview480.Length));
                    Dispatcher.BeginInvoke(() =>
                    {
                        statusOverlay.Visibility = Visibility.Collapsed;
                        extra.PreviewBitmap.WritePixels(new Int32Rect(0, 0, 480, 270), ColorGradeEngine.ApplyToBgra480OrOriginal(extra.Config.Name, bgra480), 480 * 4, 0);
                        if (_activeSourceType == 10 && _activeExtraSource == extra)
                            WritePgmPreviewFrame(bgra480);
                    });
                };
                Action<IntPtr, int> onUyvy = (ptr, len) =>
                {
                    int copyLen = Math.Min(len, extra.Uyvy1080.Length);
                    System.Runtime.InteropServices.Marshal.Copy(ptr, extra.Uyvy1080, 0, copyLen);
                    extra.HasFrame = true;
                    if (_activeSourceType == 10 && _activeExtraSource == extra)
                    {
                        lock (_pgmLock)
                        {
                            if (LatestExtraSourceUyvy == null || LatestExtraSourceUyvy.Length != 1920 * 1080 * 2)
                                LatestExtraSourceUyvy = new byte[1920 * 1080 * 2];
                            System.Runtime.InteropServices.Marshal.Copy(ptr, LatestExtraSourceUyvy, 0, copyLen);
                        }
                    }
                };
                if (ytSrc != null)
                {
                    ytSrc.OnAudioLevelArrived += onAudio;
                    ytSrc.OnPreviewBufferUpdated += onPreview;
                    ytSrc.OnUyvy1080Frame += onUyvy;
                }
                if (srtSrc != null)
                {
                    srtSrc.OnAudioLevelArrived += onAudio;
                    srtSrc.OnPreviewBufferUpdated += onPreview;
                    srtSrc.OnUyvy1080Frame += onUyvy;
                }

                var urlBox = new System.Windows.Controls.TextBox
                {
                    Text = !string.IsNullOrWhiteSpace(cfg.Url)
                        ? cfg.Url
                        : (isSrt ? SrtSource.BuildSrtUrl(cfg.SrtMode, cfg.SrtHost, cfg.SrtPort, cfg.SrtLatencyMs, cfg.SrtStreamId, cfg.SrtPassphrase) : ""),
                    Height = 24,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(18, 22, 32)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 77, 112)),
                    FontSize = 10.5,
                    Padding = new Thickness(4, 2, 4, 2),
                    Margin = new Thickness(0, 0, 0, 4),
                    ToolTip = isSrt
                        ? "SRT URL (e.g. srt://0.0.0.0:9000?mode=listener&latency=200000)"
                        : "YouTube Live URL (e.g. https://www.youtube.com/watch?v=...)"
                };
                if (isSrt)
                {
                    var srtExp = new System.Windows.Controls.Expander
                    {
                        Header = "SRT Settings",
                        Foreground = System.Windows.Media.Brushes.White,
                        FontSize = 10.5,
                        FontWeight = FontWeights.SemiBold,
                        IsExpanded = false,
                        Margin = new Thickness(0, 0, 0, 4)
                    };
                    var srtPanel = new System.Windows.Controls.StackPanel { Margin = new Thickness(0, 4, 0, 0) };

                    var tbBg = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(18, 22, 32));
                    var tbBr = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 77, 112));
                    var lblFg = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(160, 170, 190));

                    var row1 = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 4) };
                    row1.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row1.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(4) });
                    row1.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    var cmbMode = new System.Windows.Controls.ComboBox { Height = 22, FontSize = 10 };
                    cmbMode.Items.Add("Caller");
                    cmbMode.Items.Add("Listener");
                    cmbMode.SelectedIndex = string.Equals(cfg.SrtMode, "Listener", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                    var modeStack = new System.Windows.Controls.StackPanel();
                    modeStack.Children.Add(new System.Windows.Controls.TextBlock { Text = "Mode:", Foreground = lblFg, FontSize = 9.5 });
                    modeStack.Children.Add(cmbMode);
                    System.Windows.Controls.Grid.SetColumn(modeStack, 0);
                    row1.Children.Add(modeStack);

                    var txtPort = new System.Windows.Controls.TextBox { Text = (cfg.SrtPort > 0 ? cfg.SrtPort : 9000).ToString(), Height = 22, FontSize = 10, Background = tbBg, Foreground = System.Windows.Media.Brushes.White, BorderBrush = tbBr, Padding = new Thickness(3, 1, 3, 1) };
                    var portStack = new System.Windows.Controls.StackPanel();
                    portStack.Children.Add(new System.Windows.Controls.TextBlock { Text = "Port:", Foreground = lblFg, FontSize = 9.5 });
                    portStack.Children.Add(txtPort);
                    System.Windows.Controls.Grid.SetColumn(portStack, 2);
                    row1.Children.Add(portStack);
                    srtPanel.Children.Add(row1);

                    var lblHost = new System.Windows.Controls.TextBlock
                    {
                        Text = cmbMode.SelectedIndex == 1 ? "Listen IP (0.0.0.0):" : "Host / IP:",
                        Foreground = lblFg,
                        FontSize = 9.5
                    };
                    var txtHost = new System.Windows.Controls.TextBox { Text = string.IsNullOrWhiteSpace(cfg.SrtHost) ? "127.0.0.1" : cfg.SrtHost, Height = 22, FontSize = 10, Background = tbBg, Foreground = System.Windows.Media.Brushes.White, BorderBrush = tbBr, Padding = new Thickness(3, 1, 3, 1), Margin = new Thickness(0, 0, 0, 4) };
                    srtPanel.Children.Add(lblHost);
                    srtPanel.Children.Add(txtHost);

                    var row2 = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 4) };
                    row2.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row2.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(4) });
                    row2.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    var txtLatency = new System.Windows.Controls.TextBox { Text = Math.Max(0, cfg.SrtLatencyMs).ToString(), Height = 22, FontSize = 10, Background = tbBg, Foreground = System.Windows.Media.Brushes.White, BorderBrush = tbBr, Padding = new Thickness(3, 1, 3, 1) };
                    var latStack = new System.Windows.Controls.StackPanel();
                    latStack.Children.Add(new System.Windows.Controls.TextBlock { Text = "Latency (ms):", Foreground = lblFg, FontSize = 9.5 });
                    latStack.Children.Add(txtLatency);
                    System.Windows.Controls.Grid.SetColumn(latStack, 0);
                    row2.Children.Add(latStack);

                    var txtStreamId = new System.Windows.Controls.TextBox { Text = cfg.SrtStreamId ?? "", Height = 22, FontSize = 10, Background = tbBg, Foreground = System.Windows.Media.Brushes.White, BorderBrush = tbBr, Padding = new Thickness(3, 1, 3, 1) };
                    var sidStack = new System.Windows.Controls.StackPanel();
                    sidStack.Children.Add(new System.Windows.Controls.TextBlock { Text = "Stream ID:", Foreground = lblFg, FontSize = 9.5 });
                    sidStack.Children.Add(txtStreamId);
                    System.Windows.Controls.Grid.SetColumn(sidStack, 2);
                    row2.Children.Add(sidStack);
                    srtPanel.Children.Add(row2);

                    srtPanel.Children.Add(new System.Windows.Controls.TextBlock { Text = "Passphrase (Optional):", Foreground = lblFg, FontSize = 9.5 });
                    var txtPass = new System.Windows.Controls.TextBox { Text = cfg.SrtPassphrase ?? "", Height = 22, FontSize = 10, Background = tbBg, Foreground = System.Windows.Media.Brushes.White, BorderBrush = tbBr, Padding = new Thickness(3, 1, 3, 1) };
                    srtPanel.Children.Add(txtPass);

                    bool updatingDynSrt = false;
                    void SyncDynSrtUrl()
                    {
                        if (updatingDynSrt) return;
                        updatingDynSrt = true;
                        try
                        {
                            cfg.SrtMode = cmbMode.SelectedIndex == 1 ? "Listener" : "Caller";
                            cfg.SrtHost = txtHost.Text.Trim();
                            cfg.SrtPort = int.TryParse(txtPort.Text.Trim(), out int p) && p > 0 ? p : 9000;
                            cfg.SrtLatencyMs = int.TryParse(txtLatency.Text.Trim(), out int l) && l >= 0 ? l : 200;
                            cfg.SrtStreamId = txtStreamId.Text.Trim();
                            cfg.SrtPassphrase = txtPass.Text;
                            cfg.Url = SrtSource.BuildSrtUrl(cfg.SrtMode, cfg.SrtHost, cfg.SrtPort, cfg.SrtLatencyMs, cfg.SrtStreamId, cfg.SrtPassphrase);
                            urlBox.Text = cfg.Url;
                            SaveCurrentSettings();
                        }
                        finally { updatingDynSrt = false; }
                    }

                    cmbMode.SelectionChanged += (_, __) =>
                    {
                        bool isListener = cmbMode.SelectedIndex == 1;
                        lblHost.Text = isListener ? "Listen IP (0.0.0.0):" : "Host / IP:";
                        if (isListener && (txtHost.Text == "127.0.0.1" || string.IsNullOrWhiteSpace(txtHost.Text)))
                            txtHost.Text = "0.0.0.0";
                        else if (!isListener && txtHost.Text == "0.0.0.0")
                            txtHost.Text = "127.0.0.1";
                        SyncDynSrtUrl();
                    };
                    txtPort.TextChanged += (_, __) => SyncDynSrtUrl();
                    txtHost.TextChanged += (_, __) => SyncDynSrtUrl();
                    txtLatency.TextChanged += (_, __) => SyncDynSrtUrl();
                    txtStreamId.TextChanged += (_, __) => SyncDynSrtUrl();
                    txtPass.TextChanged += (_, __) => SyncDynSrtUrl();

                    srtExp.Content = srtPanel;
                    stack.Children.Add(srtExp);
                }
                urlBox.LostFocus += (_, __) => { cfg.Url = urlBox.Text.Trim(); SaveCurrentSettings(); };
                stack.Children.Add(urlBox);

                var ctrlRow = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 4) };
                ctrlRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                ctrlRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(4) });
                ctrlRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(60) });

                var btnConnect = new System.Windows.Controls.Button
                {
                    Content = "Connect",
                    Height = 24,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(46, 125, 50)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(0),
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false
                };
                var btnStop = new System.Windows.Controls.Button
                {
                    Content = "Stop",
                    Height = 24,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(198, 40, 40)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(0),
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false,
                    IsEnabled = false
                };
                extra.StartStopButton = btnConnect;
                System.Windows.Controls.Grid.SetColumn(btnConnect, 0);
                System.Windows.Controls.Grid.SetColumn(btnStop, 2);
                ctrlRow.Children.Add(btnConnect);
                ctrlRow.Children.Add(btnStop);
                stack.Children.Add(ctrlRow);

                var cmbAudio = new System.Windows.Controls.ComboBox
                {
                    Height = 24,
                    FontSize = 11
                };
                cmbAudio.Items.Add("AFV");
                cmbAudio.Items.Add("ON");
                cmbAudio.Items.Add("OFF");
                cmbAudio.SelectedIndex = (int)extra.AudioState;
                cmbAudio.SelectionChanged += (_, __) =>
                {
                    if (cmbAudio.SelectedIndex >= 0)
                    {
                        extra.AudioState = (AudioState)cmbAudio.SelectedIndex;
                        cfg.AudioState = extra.AudioState.ToString();
                        SaveCurrentSettings();
                    }
                };
                stack.Children.Add(WrapAudioWithPfl(cmbAudio, cfg.Id, 24, new Thickness(0, 0, 0, 4)));

                var statusTxt = new System.Windows.Controls.TextBlock
                {
                    Text = "OFFLINE",
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(145, 160, 185)),
                    FontSize = 10,
                    Margin = new Thickness(0, 0, 0, 4),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                extra.StatusText = statusTxt;
                Action<string, bool, bool> onStreamStatus = (st, isLive, isErr) => Dispatcher.BeginInvoke(() =>
                {
                    statusTxt.Text = st;
                    overlayStatus.Text = st;
                    if (isLive)
                    {
                        statusOverlay.Visibility = Visibility.Collapsed;
                        btnConnect.IsEnabled = false;
                        btnStop.IsEnabled = true;
                    }
                    else if (!extra.IsRunning)
                    {
                        statusOverlay.Visibility = Visibility.Visible;
                        btnConnect.IsEnabled = true;
                        btnStop.IsEnabled = false;
                    }
                    else if (isErr)
                    {
                        extra.IsRunning = false;
                        statusOverlay.Visibility = Visibility.Visible;
                        btnConnect.IsEnabled = true;
                        btnStop.IsEnabled = false;
                    }
                });
                if (ytSrc != null) ytSrc.OnStatusChanged += onStreamStatus;
                if (srtSrc != null) srtSrc.OnStatusChanged += onStreamStatus;
                stack.Children.Add(statusTxt);

                async Task ConnectStreamAsync()
                {
                    cfg.Url = urlBox.Text.Trim();
                    if (string.IsNullOrWhiteSpace(cfg.Url)) return;
                    extra.IsRunning = true;
                    btnConnect.IsEnabled = false;
                    btnStop.IsEnabled = true;
                    overlayStatus.Text = "Connecting...";
                    statusTxt.Text = "Connecting...";
                    SaveCurrentSettings();
                    if (ytSrc != null) await ytSrc.StartAsync(cfg.Url);
                    else if (srtSrc != null) await srtSrc.StartAsync(cfg.Url);
                }

                btnConnect.Click += async (_, __) =>
                {
                    try { await ConnectStreamAsync(); }
                    catch (Exception ex) { Log($"Extra stream '{cfg.Name}' connect error: {ex.Message}"); }
                };
                btnStop.Click += (_, __) =>
                {
                    extra.IsRunning = false;
                    btnConnect.IsEnabled = true;
                    btnStop.IsEnabled = false;
                    barL.Value = 0;
                    barR.Value = 0;
                    statusOverlay.Visibility = Visibility.Visible;
                    overlayStatus.Text = "OFFLINE";
                    ytSrc?.Stop();
                    srtSrc?.Stop();
                };

                // Auto-connect on startup if a URL was saved
                if (!string.IsNullOrWhiteSpace(cfg.Url))
                {
                    Dispatcher.BeginInvoke(async () => await ConnectStreamAsync());
                }
            }
            else if (cfg.Kind == "Call")
            {
                var callSrc = new HtmlBrowserSource(false, cfg.Name)
                {
                    TargetFps = 60,
                    AudioChannelName = cfg.Id
                };
                extra.HtmlSource = callSrc;

                var barL = new System.Windows.Controls.ProgressBar
                {
                    Orientation = System.Windows.Controls.Orientation.Vertical,
                    Minimum = 0, Maximum = 100, Width = 5, Height = 86,
                    Margin = new Thickness(0, 0, 4, 0),
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0, 230, 118)),
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(18, 22, 32))
                };
                var barR = new System.Windows.Controls.ProgressBar
                {
                    Orientation = System.Windows.Controls.Orientation.Vertical,
                    Minimum = 0, Maximum = 100, Width = 5, Height = 86,
                    Margin = new Thickness(4, 0, 4, 0),
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0, 230, 118)),
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(18, 22, 32))
                };
                var sldVol = new System.Windows.Controls.Slider
                {
                    Orientation = System.Windows.Controls.Orientation.Vertical,
                    Height = 72, HorizontalAlignment = HorizontalAlignment.Center,
                    Minimum = 0, Maximum = 1.5,
                    Value = extra.AudioLevel > 0 ? extra.AudioLevel : 1.0,
                    SmallChange = 0.05, LargeChange = 0.1,
                    ToolTip = "Audio Gain"
                };
                var txtVol = new System.Windows.Controls.TextBlock
                {
                    Text = $"{Math.Round(sldVol.Value * 100)}%",
                    FontSize = 9, FontWeight = FontWeights.SemiBold,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(160, 170, 190)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 2, 0, 0)
                };
                var volStack = new System.Windows.Controls.StackPanel
                {
                    Orientation = System.Windows.Controls.Orientation.Vertical,
                    VerticalAlignment = VerticalAlignment.Center,
                    Width = 30
                };
                volStack.Children.Add(sldVol);
                volStack.Children.Add(txtVol);
                extra.AudioLevel = sldVol.Value;
                sldVol.ValueChanged += (_, __) =>
                {
                    extra.AudioLevel = sldVol.Value;
                    cfg.AudioLevel = sldVol.Value;
                    txtVol.Text = $"{Math.Round(sldVol.Value * 100)}%";
                    SaveCurrentSettings();
                };

                var overlayIcon = new System.Windows.Controls.TextBlock
                {
                    Text = "📞", FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)),
                    Margin = new Thickness(0, 0, 0, 2)
                };
                var overlayStatus = new System.Windows.Controls.TextBlock
                {
                    Text = "OFFLINE", FontSize = 10, FontWeight = FontWeights.Bold,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(160, 170, 190)),
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                var statusOverlay = new System.Windows.Controls.StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    IsHitTestVisible = false
                };
                statusOverlay.Children.Add(overlayIcon);
                statusOverlay.Children.Add(overlayStatus);

                stack.Children.Remove(previewBorder);
                previewBorder.Child = null;
                previewBorder.Height = 86;
                previewBorder.Width = 152;
                previewBorder.Margin = new Thickness(0);
                var previewGrid = new System.Windows.Controls.Grid();
                previewGrid.Children.Add(img);
                previewGrid.Children.Add(statusOverlay);
                previewBorder.Child = previewGrid;

                var meterRow = new System.Windows.Controls.StackPanel
                {
                    Orientation = System.Windows.Controls.Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 6)
                };
                meterRow.Children.Add(barL);
                meterRow.Children.Add(previewBorder);
                meterRow.Children.Add(barR);
                meterRow.Children.Add(volStack);
                stack.Children.Add(meterRow);

                callSrc.OnAudioLevelArrived += (vl, vr) =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        double cl = Math.Min(100, vl * extra.AudioLevel);
                        double cr = Math.Min(100, vr * extra.AudioLevel);
                        barL.Value = cl;
                        barR.Value = cr;
                        if (_activeSourceType == 10 && _activeExtraSource == extra)
                        {
                            AudioOutputL.Value = cl * PgmAudioLevel;
                            AudioOutputR.Value = cr * PgmAudioLevel;
                        }
                    });
                };
                callSrc.OnPreviewBufferUpdated += bgra480 =>
                {
                    Buffer.BlockCopy(bgra480, 0, extra.Preview480, 0, Math.Min(bgra480.Length, extra.Preview480.Length));
                    Dispatcher.BeginInvoke(() =>
                    {
                        statusOverlay.Visibility = Visibility.Collapsed;
                        extra.PreviewBitmap.WritePixels(new Int32Rect(0, 0, 480, 270), ColorGradeEngine.ApplyToBgra480OrOriginal(extra.Config.Name, bgra480), 480 * 4, 0);
                        if (_activeSourceType == 10 && _activeExtraSource == extra)
                            WritePgmPreviewFrame(bgra480);
                    });
                };
                callSrc.OnUyvy1080Updated += uyvy1080 =>
                {
                    Buffer.BlockCopy(uyvy1080, 0, extra.Uyvy1080, 0, Math.Min(uyvy1080.Length, extra.Uyvy1080.Length));
                    extra.HasFrame = true;
                    if (_activeSourceType == 10 && _activeExtraSource == extra)
                    {
                        lock (_pgmLock)
                        {
                            if (LatestExtraSourceUyvy == null || LatestExtraSourceUyvy.Length != 1920 * 1080 * 2)
                                LatestExtraSourceUyvy = new byte[1920 * 1080 * 2];
                            Buffer.BlockCopy(uyvy1080, 0, LatestExtraSourceUyvy, 0, Math.Min(uyvy1080.Length, LatestExtraSourceUyvy.Length));
                        }
                    }
                };

                var urlBox = new System.Windows.Controls.TextBox
                {
                    Text = cfg.Url ?? "",
                    Height = 24,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(18, 22, 32)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 77, 112)),
                    FontSize = 10,
                    Padding = new Thickness(4, 2, 4, 2),
                    Margin = new Thickness(0, 0, 0, 4),
                    ToolTip = "Guest Invite Link (send to guest's browser; Connect automatically opens the corresponding studio view)"
                };
                urlBox.LostFocus += (_, __) => { cfg.Url = urlBox.Text.Trim(); SaveCurrentSettings(); };
                stack.Children.Add(urlBox);

                var btnCopy = new System.Windows.Controls.Button
                {
                    Content = "📋 Copy Guest Invite Link",
                    Height = 22,
                    Margin = new Thickness(0, 0, 0, 4),
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(0),
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false
                };
                btnCopy.Click += async (_, __) =>
                {
                    try
                    {
                        System.Windows.Clipboard.SetText(urlBox.Text.Trim());
                        btnCopy.Content = "✓ Copied Guest Link!";
                        await Task.Delay(1500);
                        btnCopy.Content = "📋 Copy Guest Invite Link";
                    }
                    catch { }
                };
                stack.Children.Add(btnCopy);

                var ctrlRow = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 4) };
                ctrlRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                ctrlRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(4) });
                ctrlRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(60) });

                var btnConnect = new System.Windows.Controls.Button
                {
                    Content = "Connect", Height = 24,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(46, 125, 50)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(0),
                    FontSize = 11, FontWeight = FontWeights.Bold,
                    Cursor = System.Windows.Input.Cursors.Hand, Focusable = false
                };
                var btnStop = new System.Windows.Controls.Button
                {
                    Content = "Stop", Height = 24,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(198, 40, 40)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(0),
                    FontSize = 11, FontWeight = FontWeights.Bold,
                    Cursor = System.Windows.Input.Cursors.Hand, Focusable = false,
                    IsEnabled = false
                };
                extra.StartStopButton = btnConnect;
                System.Windows.Controls.Grid.SetColumn(btnConnect, 0);
                System.Windows.Controls.Grid.SetColumn(btnStop, 2);
                ctrlRow.Children.Add(btnConnect);
                ctrlRow.Children.Add(btnStop);
                stack.Children.Add(ctrlRow);

                var cmbAudio = new System.Windows.Controls.ComboBox { Height = 24, FontSize = 11 };
                cmbAudio.Items.Add("AFV");
                cmbAudio.Items.Add("ON");
                cmbAudio.Items.Add("OFF");
                cmbAudio.SelectedIndex = (int)extra.AudioState;
                cmbAudio.SelectionChanged += (_, __) =>
                {
                    if (cmbAudio.SelectedIndex >= 0)
                    {
                        extra.AudioState = (AudioState)cmbAudio.SelectedIndex;
                        cfg.AudioState = extra.AudioState.ToString();
                        SaveCurrentSettings();
                    }
                };
                stack.Children.Add(WrapAudioWithPfl(cmbAudio, cfg.Id, 24, new Thickness(0, 0, 0, 4)));

                CallReturnBridge.ResolveCustomReturnUyvy1080 = ResolveCompositeSourceUyvy1080;
                var retPub = new CallReturnPublisher(cfg.Id)
                {
                    ReturnSourceKey = string.IsNullOrWhiteSpace(cfg.CallReturnSource) ? "PGM" : cfg.CallReturnSource
                };
                extra.CallReturnPub = retPub;
                bool returnFeedEnabled = true;

                var btnReturn = new System.Windows.Controls.Button
                {
                    Content = $"📡 Return Feed: ON ({retPub.ReturnSourceKey} + Mix-Minus)",
                    Height = 22,
                    Margin = new Thickness(0, 0, 0, 4),
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(21, 101, 192)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(0),
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false
                };
                retPub.OnStatusChanged += retSt => Dispatcher.BeginInvoke(() =>
                {
                    string srcLbl = string.IsNullOrWhiteSpace(cfg.CallReturnSource) ? "PGM" : cfg.CallReturnSource;
                    if (!returnFeedEnabled)
                        btnReturn.Content = "📡 Return Feed: OFF";
                    else if (retSt == "RET LIVE")
                        btnReturn.Content = $"📡 Return: LIVE ({srcLbl} + Mix-Minus)";
                    else if (retSt == "RET ERR")
                        btnReturn.Content = "📡 Return: ERROR";
                    else if (retSt == "RET ON")
                        btnReturn.Content = "📡 Return: CONNECTING...";
                    else
                        btnReturn.Content = $"📡 Return Feed: ON ({srcLbl} + Mix-Minus)";
                });
                btnReturn.Click += async (_, __) =>
                {
                    returnFeedEnabled = !returnFeedEnabled;
                    string srcLbl = string.IsNullOrWhiteSpace(cfg.CallReturnSource) ? "PGM" : cfg.CallReturnSource;
                    if (returnFeedEnabled)
                    {
                        btnReturn.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(21, 101, 192));
                        btnReturn.Content = $"📡 Return Feed: ON ({srcLbl} + Mix-Minus)";
                        if (extra.IsRunning)
                        {
                            string retUrl = DeriveCallReturnPublishUrl(urlBox.Text.Trim());
                            if (!string.IsNullOrWhiteSpace(retUrl))
                                await retPub.StartAsync(retUrl);
                        }
                    }
                    else
                    {
                        btnReturn.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(68, 71, 78));
                        btnReturn.Content = "📡 Return Feed: OFF";
                        retPub.Stop();
                    }
                };
                stack.Children.Add(btnReturn);

                var retSrcRow = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 4) };
                retSrcRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
                retSrcRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var lblRetSrc = new System.Windows.Controls.TextBlock
                {
                    Text = "Return Video:",
                    FontSize = 10,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(165, 180, 207)),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0)
                };
                var cmbReturnSource = new System.Windows.Controls.ComboBox
                {
                    Height = 22,
                    FontSize = 10.5
                };
                Action populateReturnSources = () =>
                {
                    string cur = string.IsNullOrWhiteSpace(cfg.CallReturnSource) ? "PGM" : cfg.CallReturnSource;
                    cmbReturnSource.Items.Clear();
                    cmbReturnSource.Items.Add("PGM");
                    foreach (var k in BuildCompositeSourceList())
                    {
                        if (!string.Equals(k, cfg.Name, StringComparison.OrdinalIgnoreCase))
                            cmbReturnSource.Items.Add(k);
                    }
                    cmbReturnSource.SelectedItem = cur;
                    if (cmbReturnSource.SelectedIndex < 0) cmbReturnSource.SelectedIndex = 0;
                };
                populateReturnSources();
                cmbReturnSource.DropDownOpened += (_, __) => populateReturnSources();
                cmbReturnSource.SelectionChanged += (_, __) =>
                {
                    if (cmbReturnSource.SelectedItem == null) return;
                    string chosen = cmbReturnSource.SelectedItem.ToString() ?? "PGM";
                    cfg.CallReturnSource = chosen;
                    retPub.ReturnSourceKey = chosen;
                    SyncCompositeSourceFlags();
                    if (returnFeedEnabled)
                        btnReturn.Content = $"📡 Return Feed: ON ({chosen} + Mix-Minus)";
                    SaveCurrentSettings();
                };
                System.Windows.Controls.Grid.SetColumn(lblRetSrc, 0);
                System.Windows.Controls.Grid.SetColumn(cmbReturnSource, 1);
                retSrcRow.Children.Add(lblRetSrc);
                retSrcRow.Children.Add(cmbReturnSource);
                stack.Children.Add(retSrcRow);

                var retAudRow = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 4) };
                retAudRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
                retAudRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var lblRetAud = new System.Windows.Controls.TextBlock
                {
                    Text = "Return Audio:",
                    FontSize = 10,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(165, 180, 207)),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0)
                };
                var cmbReturnAudio = new System.Windows.Controls.ComboBox
                {
                    Height = 22,
                    FontSize = 10.5
                };
                Action populateReturnAudioSources = () =>
                {
                    string cur = string.IsNullOrWhiteSpace(cfg.CallReturnAudioSource) ? "Mix-Minus" : cfg.CallReturnAudioSource;
                    cmbReturnAudio.Items.Clear();
                    cmbReturnAudio.Items.Add("Mix-Minus");
                    cmbReturnAudio.Items.Add("PGM");
                    cmbReturnAudio.Items.Add("Follow Return Video");
                    cmbReturnAudio.Items.Add("None");
                    cmbReturnAudio.Items.Add("Microphone");
                    cmbReturnAudio.Items.Add("System Audio");
                    foreach (var k in BuildCompositeSourceList())
                    {
                        if (!string.Equals(k, cfg.Name, StringComparison.OrdinalIgnoreCase) &&
                            !cmbReturnAudio.Items.Contains(k))
                            cmbReturnAudio.Items.Add(k);
                    }
                    cmbReturnAudio.SelectedItem = cur;
                    if (cmbReturnAudio.SelectedIndex < 0) cmbReturnAudio.SelectedIndex = 0;
                };
                populateReturnAudioSources();
                cmbReturnAudio.DropDownOpened += (_, __) => populateReturnAudioSources();
                cmbReturnAudio.SelectionChanged += (_, __) =>
                {
                    if (cmbReturnAudio.SelectedItem == null) return;
                    cfg.CallReturnAudioSource = cmbReturnAudio.SelectedItem.ToString() ?? "Mix-Minus";
                    SaveCurrentSettings();
                };
                System.Windows.Controls.Grid.SetColumn(lblRetAud, 0);
                System.Windows.Controls.Grid.SetColumn(cmbReturnAudio, 1);
                retAudRow.Children.Add(lblRetAud);
                retAudRow.Children.Add(cmbReturnAudio);
                stack.Children.Add(retAudRow);

                var statusTxt = new System.Windows.Controls.TextBlock
                {
                    Text = "OFFLINE",
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(145, 160, 185)),
                    FontSize = 10,
                    Margin = new Thickness(0, 0, 0, 4),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                extra.StatusText = statusTxt;
                callSrc.OnStatusChanged += (st, isLive, isErr) => Dispatcher.BeginInvoke(() =>
                {
                    statusTxt.Text = st;
                    overlayStatus.Text = st;
                    if (isLive)
                    {
                        statusOverlay.Visibility = Visibility.Collapsed;
                        btnConnect.IsEnabled = false;
                        btnStop.IsEnabled = true;
                    }
                    else if (!extra.IsRunning || isErr)
                    {
                        extra.IsRunning = false;
                        statusOverlay.Visibility = Visibility.Visible;
                        btnConnect.IsEnabled = true;
                        btnStop.IsEnabled = false;
                    }
                });
                stack.Children.Add(statusTxt);

                btnConnect.Click += async (_, __) =>
                {
                    cfg.Url = urlBox.Text.Trim();
                    string recvUrl = DeriveCallReceiveUrl(cfg.Url);
                    if (string.IsNullOrWhiteSpace(recvUrl)) return;
                    extra.IsRunning = true;
                    btnConnect.IsEnabled = false;
                    btnStop.IsEnabled = true;
                    overlayStatus.Text = "Connecting...";
                    statusTxt.Text = "Connecting...";
                    SaveCurrentSettings();
                    await callSrc.StartAsync(recvUrl);
                    if (returnFeedEnabled)
                    {
                        string retUrl = DeriveCallReturnPublishUrl(cfg.Url);
                        if (!string.IsNullOrWhiteSpace(retUrl))
                            _ = retPub.StartAsync(retUrl);
                    }
                };
                btnStop.Click += (_, __) =>
                {
                    extra.IsRunning = false;
                    btnConnect.IsEnabled = true;
                    btnStop.IsEnabled = false;
                    barL.Value = 0;
                    barR.Value = 0;
                    statusOverlay.Visibility = Visibility.Visible;
                    overlayStatus.Text = "OFFLINE";
                    callSrc.Stop();
                    retPub.Stop();
                };
            }
            else if (cfg.Kind == "Ndi")
            {
                var ndiSrc = new NdiSource
                {
                    AudioChannelName = cfg.Id
                };
                extra.NdiSrc = ndiSrc;

                ndiSrc.OnPreviewBufferUpdated += bgra480 =>
                {
                    Buffer.BlockCopy(bgra480, 0, extra.Preview480, 0, Math.Min(bgra480.Length, extra.Preview480.Length));
                    Dispatcher.BeginInvoke(() =>
                    {
                        extra.PreviewBitmap.WritePixels(new Int32Rect(0, 0, 480, 270), ColorGradeEngine.ApplyToBgra480OrOriginal(extra.Config.Name, bgra480), 480 * 4, 0);
                        if (_activeSourceType == 10 && _activeExtraSource == extra)
                            WritePgmPreviewFrame(bgra480);
                    });
                };
                ndiSrc.OnUyvy1080Updated += uyvy1080 =>
                {
                    Buffer.BlockCopy(uyvy1080, 0, extra.Uyvy1080, 0, Math.Min(uyvy1080.Length, extra.Uyvy1080.Length));
                    extra.HasFrame = true;
                    if (_activeSourceType == 10 && _activeExtraSource == extra)
                    {
                        lock (_pgmLock)
                        {
                            if (LatestExtraSourceUyvy == null || LatestExtraSourceUyvy.Length != 1920 * 1080 * 2)
                                LatestExtraSourceUyvy = new byte[1920 * 1080 * 2];
                            Buffer.BlockCopy(uyvy1080, 0, LatestExtraSourceUyvy, 0, Math.Min(uyvy1080.Length, LatestExtraSourceUyvy.Length));
                        }
                    }
                };

                var srcRow = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 4) };
                srcRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                srcRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });

                var cmbSource = new System.Windows.Controls.ComboBox
                {
                    IsEditable = true,
                    Height = 24,
                    FontSize = 10.5,
                    Text = cfg.Url ?? "",
                    Margin = new Thickness(0, 0, 4, 0)
                };
                if (!string.IsNullOrWhiteSpace(cfg.Url))
                {
                    cmbSource.Items.Add(cfg.Url);
                }
                cmbSource.LostFocus += (_, __) => { cfg.Url = cmbSource.Text.Trim(); SaveCurrentSettings(); };

                var btnScan = new System.Windows.Controls.Button
                {
                    Content = "🔍",
                    Width = 26,
                    Height = 24,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 46, 66)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 77, 112)),
                    BorderThickness = new Thickness(1),
                    FontSize = 11,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false,
                    ToolTip = "Scan NDI Sources"
                };

                System.Windows.Controls.Grid.SetColumn(cmbSource, 0);
                System.Windows.Controls.Grid.SetColumn(btnScan, 1);
                srcRow.Children.Add(cmbSource);
                srcRow.Children.Add(btnScan);
                stack.Children.Add(srcRow);

                var ctrlRow = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 4) };
                ctrlRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                ctrlRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
                ctrlRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });

                var btnStart = new System.Windows.Controls.Button
                {
                    Content = "Connect",
                    Height = 24,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 46, 66)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 77, 112)),
                    BorderThickness = new Thickness(1),
                    FontSize = 11,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false,
                    Margin = new Thickness(0, 0, 4, 0)
                };
                extra.StartStopButton = btnStart;

                var cmbAudio = new System.Windows.Controls.ComboBox
                {
                    Width = 58,
                    Height = 24,
                    FontSize = 10
                };
                cmbAudio.Items.Add("AFV");
                cmbAudio.Items.Add("ON");
                cmbAudio.Items.Add("OFF");
                cmbAudio.SelectedIndex = (int)extra.AudioState;
                cmbAudio.SelectionChanged += (_, __) =>
                {
                    if (cmbAudio.SelectedIndex >= 0)
                    {
                        extra.AudioState = (AudioState)cmbAudio.SelectedIndex;
                        cfg.AudioState = extra.AudioState.ToString();
                        SaveCurrentSettings();
                    }
                };

                var statusTxt = new System.Windows.Controls.TextBlock
                {
                    Text = "Idle",
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(145, 160, 185)),
                    FontSize = 10,
                    Margin = new Thickness(0, 0, 0, 4),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                extra.StatusText = statusTxt;
                ndiSrc.OnStatusChanged += (st, _, __) => Dispatcher.BeginInvoke(() => statusTxt.Text = st);

                btnScan.Click += async (_, __) =>
                {
                    btnScan.IsEnabled = false;
                    statusTxt.Text = "Scanning NDI...";
                    try
                    {
                        var found = await Task.Run(() => NdiSource.FindSources(2000, msg => Log(msg)));
                        string prevText = cmbSource.Text;
                        cmbSource.Items.Clear();
                        foreach (var item in found) cmbSource.Items.Add(item.Name);
                        if (!string.IsNullOrWhiteSpace(prevText)) cmbSource.Text = prevText;
                        else if (found.Count > 0) cmbSource.SelectedIndex = 0;
                        statusTxt.Text = found.Count > 0 ? $"Found {found.Count} source(s)" : "No NDI sources";
                    }
                    finally
                    {
                        btnScan.IsEnabled = true;
                    }
                };

                btnStart.Click += (_, __) =>
                {
                    if (!extra.IsRunning)
                    {
                        cfg.Url = cmbSource.Text.Trim();
                        if (string.IsNullOrWhiteSpace(cfg.Url)) return;
                        extra.IsRunning = true;
                        btnStart.Content = "Stop";
                        SaveCurrentSettings();
                        ndiSrc.Start(new NdiSourceInfo { Name = cfg.Url });
                    }
                    else
                    {
                        extra.IsRunning = false;
                        btnStart.Content = "Connect";
                        ndiSrc.Stop();
                    }
                };

                var btnPflNdi = CreatePflToggleButton(cfg.Id, 24);
                btnPflNdi.Margin = new Thickness(4, 0, 0, 0);
                System.Windows.Controls.Grid.SetColumn(btnStart, 0);
                System.Windows.Controls.Grid.SetColumn(cmbAudio, 1);
                System.Windows.Controls.Grid.SetColumn(btnPflNdi, 2);
                ctrlRow.Children.Add(btnStart);
                ctrlRow.Children.Add(cmbAudio);
                ctrlRow.Children.Add(btnPflNdi);
                stack.Children.Add(ctrlRow);
                stack.Children.Add(statusTxt);
            }
            else if (cfg.Kind == "Spout2")
            {
                var spoutSrc = new Spout2Source();
                extra.Spout2Src = spoutSrc;
                spoutSrc.OnLog = Log;

                spoutSrc.OnPreviewBufferUpdated += bgra480 =>
                {
                    Buffer.BlockCopy(bgra480, 0, extra.Preview480, 0, Math.Min(bgra480.Length, extra.Preview480.Length));
                    Dispatcher.BeginInvoke(() =>
                    {
                        extra.PreviewBitmap.WritePixels(new Int32Rect(0, 0, 480, 270), ColorGradeEngine.ApplyToBgra480OrOriginal(extra.Config.Name, bgra480), 480 * 4, 0);
                        if (_activeSourceType == 10 && _activeExtraSource == extra)
                            WritePgmPreviewFrame(bgra480);
                    });
                };
                spoutSrc.OnUyvy1080Updated += uyvy1080 =>
                {
                    Buffer.BlockCopy(uyvy1080, 0, extra.Uyvy1080, 0, Math.Min(uyvy1080.Length, extra.Uyvy1080.Length));
                    extra.HasFrame = true;
                    if (_activeSourceType == 10 && _activeExtraSource == extra)
                    {
                        lock (_pgmLock)
                        {
                            if (LatestExtraSourceUyvy == null || LatestExtraSourceUyvy.Length != 1920 * 1080 * 2)
                                LatestExtraSourceUyvy = new byte[1920 * 1080 * 2];
                            Buffer.BlockCopy(uyvy1080, 0, LatestExtraSourceUyvy, 0, Math.Min(uyvy1080.Length, LatestExtraSourceUyvy.Length));
                        }
                    }
                };

                var srcRow = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 4) };
                srcRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                srcRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });

                var cmbSource = new System.Windows.Controls.ComboBox
                {
                    IsEditable = true,
                    Height = 24,
                    FontSize = 10.5,
                    Text = cfg.Url ?? "",
                    Margin = new Thickness(0, 0, 4, 0)
                };
                if (!string.IsNullOrWhiteSpace(cfg.Url)) cmbSource.Items.Add(cfg.Url);
                cmbSource.LostFocus += (_, __) => { cfg.Url = cmbSource.Text.Trim(); SaveCurrentSettings(); };

                var btnScan = new System.Windows.Controls.Button
                {
                    Content = "🔍",
                    Width = 26,
                    Height = 24,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 46, 66)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 77, 112)),
                    BorderThickness = new Thickness(1),
                    FontSize = 11,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false,
                    ToolTip = "Scan Spout2 Senders"
                };

                System.Windows.Controls.Grid.SetColumn(cmbSource, 0);
                System.Windows.Controls.Grid.SetColumn(btnScan, 1);
                srcRow.Children.Add(cmbSource);
                srcRow.Children.Add(btnScan);
                stack.Children.Add(srcRow);

                var btnStart = new System.Windows.Controls.Button
                {
                    Content = "Connect",
                    Height = 24,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 46, 66)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 77, 112)),
                    BorderThickness = new Thickness(1),
                    FontSize = 11,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false,
                    Margin = new Thickness(0, 0, 0, 4)
                };
                extra.StartStopButton = btnStart;

                var statusTxt = new System.Windows.Controls.TextBlock
                {
                    Text = "Idle",
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(145, 160, 185)),
                    FontSize = 10,
                    Margin = new Thickness(0, 0, 0, 4),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                extra.StatusText = statusTxt;
                spoutSrc.OnStatusChanged += (st, _, __) => Dispatcher.BeginInvoke(() => statusTxt.Text = st);

                btnScan.Click += async (_, __) =>
                {
                    btnScan.IsEnabled = false;
                    statusTxt.Text = "Scanning Spout2...";
                    try
                    {
                        var found = await Task.Run(() => Spout2Source.GetAvailableSenders());
                        string prevText = cmbSource.Text;
                        cmbSource.Items.Clear();
                        foreach (var item in found) cmbSource.Items.Add(item);
                        if (!string.IsNullOrWhiteSpace(prevText)) cmbSource.Text = prevText;
                        else if (found.Count > 0) cmbSource.SelectedIndex = 0;
                        statusTxt.Text = found.Count > 0 ? $"Found {found.Count} sender(s)" : "No Spout2 senders";
                    }
                    finally { btnScan.IsEnabled = true; }
                };

                btnStart.Click += (_, __) =>
                {
                    if (!extra.IsRunning)
                    {
                        cfg.Url = cmbSource.Text.Trim();
                        if (string.IsNullOrWhiteSpace(cfg.Url)) return;
                        extra.IsRunning = true;
                        btnStart.Content = "Stop";
                        SaveCurrentSettings();
                        spoutSrc.Start(cfg.Url);
                    }
                    else
                    {
                        extra.IsRunning = false;
                        btnStart.Content = "Connect";
                        spoutSrc.Stop();
                    }
                };

                stack.Children.Add(btnStart);
                stack.Children.Add(statusTxt);
            }
            else if (cfg.Kind == "Omt")
            {
                var omtSrc = new OmtSource { AudioChannelName = cfg.Id };
                extra.OmtSrc = omtSrc;
                omtSrc.OnLog = Log;

                omtSrc.OnPreviewBufferUpdated += bgra480 =>
                {
                    Buffer.BlockCopy(bgra480, 0, extra.Preview480, 0, Math.Min(bgra480.Length, extra.Preview480.Length));
                    Dispatcher.BeginInvoke(() =>
                    {
                        extra.PreviewBitmap.WritePixels(new Int32Rect(0, 0, 480, 270), ColorGradeEngine.ApplyToBgra480OrOriginal(extra.Config.Name, bgra480), 480 * 4, 0);
                        if (_activeSourceType == 10 && _activeExtraSource == extra)
                            WritePgmPreviewFrame(bgra480);
                    });
                };
                omtSrc.OnUyvy1080Updated += uyvy1080 =>
                {
                    Buffer.BlockCopy(uyvy1080, 0, extra.Uyvy1080, 0, Math.Min(uyvy1080.Length, extra.Uyvy1080.Length));
                    extra.HasFrame = true;
                    if (_activeSourceType == 10 && _activeExtraSource == extra)
                    {
                        lock (_pgmLock)
                        {
                            if (LatestExtraSourceUyvy == null || LatestExtraSourceUyvy.Length != 1920 * 1080 * 2)
                                LatestExtraSourceUyvy = new byte[1920 * 1080 * 2];
                            Buffer.BlockCopy(uyvy1080, 0, LatestExtraSourceUyvy, 0, Math.Min(uyvy1080.Length, LatestExtraSourceUyvy.Length));
                        }
                    }
                };

                var srcRow = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 4) };
                srcRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                srcRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });

                var cmbSource = new System.Windows.Controls.ComboBox
                {
                    IsEditable = true,
                    Height = 24,
                    FontSize = 10.5,
                    Text = cfg.Url ?? "",
                    Margin = new Thickness(0, 0, 4, 0)
                };
                if (!string.IsNullOrWhiteSpace(cfg.Url)) cmbSource.Items.Add(cfg.Url);
                cmbSource.LostFocus += (_, __) => { cfg.Url = cmbSource.Text.Trim(); SaveCurrentSettings(); };

                var btnScan = new System.Windows.Controls.Button
                {
                    Content = "🔍",
                    Width = 26,
                    Height = 24,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 46, 66)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 77, 112)),
                    BorderThickness = new Thickness(1),
                    FontSize = 11,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false,
                    ToolTip = "Scan OMT Sources"
                };

                System.Windows.Controls.Grid.SetColumn(cmbSource, 0);
                System.Windows.Controls.Grid.SetColumn(btnScan, 1);
                srcRow.Children.Add(cmbSource);
                srcRow.Children.Add(btnScan);
                stack.Children.Add(srcRow);

                var ctrlRow = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 4) };
                ctrlRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                ctrlRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
                ctrlRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });

                var btnStart = new System.Windows.Controls.Button
                {
                    Content = "Connect",
                    Height = 24,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 46, 66)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 77, 112)),
                    BorderThickness = new Thickness(1),
                    FontSize = 11,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false,
                    Margin = new Thickness(0, 0, 4, 0)
                };
                extra.StartStopButton = btnStart;

                var cmbAudio = new System.Windows.Controls.ComboBox { Width = 58, Height = 24, FontSize = 10 };
                cmbAudio.Items.Add("AFV");
                cmbAudio.Items.Add("ON");
                cmbAudio.Items.Add("OFF");
                cmbAudio.SelectedIndex = (int)extra.AudioState;
                cmbAudio.SelectionChanged += (_, __) =>
                {
                    if (cmbAudio.SelectedIndex >= 0)
                    {
                        extra.AudioState = (AudioState)cmbAudio.SelectedIndex;
                        cfg.AudioState = extra.AudioState.ToString();
                        SaveCurrentSettings();
                    }
                };

                var statusTxt = new System.Windows.Controls.TextBlock
                {
                    Text = "Idle",
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(145, 160, 185)),
                    FontSize = 10,
                    Margin = new Thickness(0, 0, 0, 4),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                extra.StatusText = statusTxt;
                omtSrc.OnStatusChanged += (st, _, __) => Dispatcher.BeginInvoke(() => statusTxt.Text = st);

                btnScan.Click += async (_, __) =>
                {
                    btnScan.IsEnabled = false;
                    statusTxt.Text = "Scanning OMT...";
                    try
                    {
                        var found = await Task.Run(() => OmtSource.FindSources(Log));
                        string prevText = cmbSource.Text;
                        cmbSource.Items.Clear();
                        foreach (var item in found) cmbSource.Items.Add(item);
                        if (!string.IsNullOrWhiteSpace(prevText)) cmbSource.Text = prevText;
                        else if (found.Count > 0) cmbSource.SelectedIndex = 0;
                        statusTxt.Text = found.Count > 0 ? $"Found {found.Count} source(s)" : "No OMT sources";
                    }
                    finally { btnScan.IsEnabled = true; }
                };

                btnStart.Click += (_, __) =>
                {
                    if (!extra.IsRunning)
                    {
                        cfg.Url = cmbSource.Text.Trim();
                        if (string.IsNullOrWhiteSpace(cfg.Url)) return;
                        extra.IsRunning = true;
                        btnStart.Content = "Stop";
                        SaveCurrentSettings();
                        omtSrc.Start(cfg.Url);
                    }
                    else
                    {
                        extra.IsRunning = false;
                        btnStart.Content = "Connect";
                        omtSrc.Stop();
                    }
                };

                var btnPflOmt = CreatePflToggleButton(cfg.Id, 24);
                btnPflOmt.Margin = new Thickness(4, 0, 0, 0);
                System.Windows.Controls.Grid.SetColumn(btnStart, 0);
                System.Windows.Controls.Grid.SetColumn(cmbAudio, 1);
                System.Windows.Controls.Grid.SetColumn(btnPflOmt, 2);
                ctrlRow.Children.Add(btnStart);
                ctrlRow.Children.Add(cmbAudio);
                ctrlRow.Children.Add(btnPflOmt);
                stack.Children.Add(ctrlRow);
                stack.Children.Add(statusTxt);
            }
            else if (cfg.Kind == "Media")
            {
                var mediaSrc = new VlcMediaSource { AudioChannelName = cfg.Id };
                extra.MediaSrc = mediaSrc;

                // Audio L/R meters + gain slider row (matches original Media tile)
                var barL = new System.Windows.Controls.ProgressBar
                {
                    Orientation = System.Windows.Controls.Orientation.Vertical,
                    Minimum = 0,
                    Maximum = 100,
                    Width = 5,
                    Height = 86,
                    Margin = new Thickness(0, 0, 4, 0),
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0, 230, 118)),
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(18, 22, 32))
                };
                var barR = new System.Windows.Controls.ProgressBar
                {
                    Orientation = System.Windows.Controls.Orientation.Vertical,
                    Minimum = 0,
                    Maximum = 100,
                    Width = 5,
                    Height = 86,
                    Margin = new Thickness(4, 0, 4, 0),
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0, 230, 118)),
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(18, 22, 32))
                };
                var sldVol = new System.Windows.Controls.Slider
                {
                    Orientation = System.Windows.Controls.Orientation.Vertical,
                    Height = 72,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Minimum = 0,
                    Maximum = 1.5,
                    Value = extra.AudioLevel > 0 ? extra.AudioLevel : 1.0,
                    SmallChange = 0.05,
                    LargeChange = 0.1,
                    ToolTip = "Audio Gain"
                };
                var txtVol = new System.Windows.Controls.TextBlock
                {
                    Text = $"{Math.Round(sldVol.Value * 100)}%",
                    FontSize = 9,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(160, 170, 190)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 2, 0, 0)
                };
                var volStack = new System.Windows.Controls.StackPanel
                {
                    Orientation = System.Windows.Controls.Orientation.Vertical,
                    VerticalAlignment = VerticalAlignment.Center,
                    Width = 30
                };
                volStack.Children.Add(sldVol);
                volStack.Children.Add(txtVol);
                extra.AudioLevel = sldVol.Value;
                sldVol.ValueChanged += (_, __) =>
                {
                    extra.AudioLevel = sldVol.Value;
                    cfg.AudioLevel = sldVol.Value;
                    txtVol.Text = $"{Math.Round(sldVol.Value * 100)}%";
                    SaveCurrentSettings();
                };

                // Replace the simple previewBorder with meter + preview + meter + vol slider
                stack.Children.Remove(previewBorder);
                previewBorder.Height = 86;
                previewBorder.Width = 152;
                previewBorder.Margin = new Thickness(0);

                var previewGrid = new System.Windows.Controls.Grid { Width = 150, Height = 84 };
                var oldPreviewChild = previewBorder.Child;
                previewBorder.Child = null;
                if (oldPreviewChild is FrameworkElement feChild)
                {
                    feChild.Width = 150;
                    feChild.Height = 84;
                    previewGrid.Children.Add(feChild);
                }

                var txtClipBadge = new System.Windows.Controls.TextBlock
                {
                    Text = "1/1",
                    FontSize = 9,
                    FontWeight = FontWeights.Bold,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(147, 197, 253))
                };
                var bdrClipBadge = new System.Windows.Controls.Border
                {
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(180, 15, 23, 42)),
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(4, 1, 4, 1),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(3),
                    Visibility = Visibility.Collapsed,
                    IsHitTestVisible = false,
                    Child = txtClipBadge
                };
                var txtRemBadge = new System.Windows.Controls.TextBlock
                {
                    Text = "-00:00",
                    FontSize = 10,
                    FontWeight = FontWeights.Bold,
                    FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(226, 232, 240))
                };
                var bdrRemBadge = new System.Windows.Controls.Border
                {
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(195, 15, 23, 42)),
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(4, 1, 4, 1),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(3),
                    Visibility = Visibility.Collapsed,
                    IsHitTestVisible = false,
                    Child = txtRemBadge
                };
                previewGrid.Children.Add(bdrClipBadge);
                previewGrid.Children.Add(bdrRemBadge);
                previewBorder.Child = previewGrid;

                var meterRow = new System.Windows.Controls.StackPanel
                {
                    Orientation = System.Windows.Controls.Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 6)
                };
                meterRow.Children.Add(barL);
                meterRow.Children.Add(previewBorder);
                meterRow.Children.Add(barR);
                meterRow.Children.Add(volStack);
                stack.Children.Add(meterRow);

                mediaSrc.OnAudioLevelArrived += (vl, vr) =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        barL.Value = Math.Min(100, vl * extra.AudioLevel);
                        barR.Value = Math.Min(100, vr * extra.AudioLevel);
                    });
                };

                mediaSrc.OnPreviewBufferUpdated += bgra480 =>
                {
                    Buffer.BlockCopy(bgra480, 0, extra.Preview480, 0, Math.Min(bgra480.Length, extra.Preview480.Length));
                    Dispatcher.BeginInvoke(() =>
                    {
                        extra.PreviewBitmap.WritePixels(new Int32Rect(0, 0, 480, 270), ColorGradeEngine.ApplyToBgra480OrOriginal(extra.Config.Name, bgra480), 480 * 4, 0);
                        if (_activeSourceType == 10 && _activeExtraSource == extra)
                            WritePgmPreviewFrame(bgra480);
                    });
                };
                mediaSrc.OnVideoAndAudioArrived += (vBuf, w, h, rb, aBuf, aCount) =>
                {
                    if (vBuf != IntPtr.Zero && w == 1920 && h == 1080)
                    {
                        int len = Math.Min(1920 * 1080 * 2, extra.Uyvy1080.Length);
                        System.Runtime.InteropServices.Marshal.Copy(vBuf, extra.Uyvy1080, 0, len);
                        extra.HasFrame = true;
                        if (_activeSourceType == 10 && _activeExtraSource == extra)
                        {
                            lock (_pgmLock)
                            {
                                if (LatestExtraSourceUyvy == null || LatestExtraSourceUyvy.Length != 1920 * 1080 * 2)
                                    LatestExtraSourceUyvy = new byte[1920 * 1080 * 2];
                                System.Runtime.InteropServices.Marshal.Copy(vBuf, LatestExtraSourceUyvy, 0, len);
                            }
                        }
                    }
                    if (aBuf != IntPtr.Zero && aCount > 0)
                    {
                        short[] pkt = new short[aCount * 2];
                        System.Runtime.InteropServices.Marshal.Copy(aBuf, pkt, 0, pkt.Length);
                        PushAudioPacket(cfg.Id, pkt);
                    }
                };

                var statusTxt = new System.Windows.Controls.TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(cfg.Url) ? "Idle" : System.IO.Path.GetFileName(cfg.Url),
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(145, 160, 185)),
                    FontSize = 10,
                    Margin = new Thickness(0, 0, 0, 4),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                extra.StatusText = statusTxt;

                var chkLoop = new System.Windows.Controls.CheckBox
                {
                    Content = "Loop",
                    IsChecked = cfg.MediaLoop,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(200, 210, 230)),
                    FontSize = 10,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0)
                };
                chkLoop.Checked += (_, __) => { cfg.MediaLoop = true; SaveCurrentSettings(); };
                chkLoop.Unchecked += (_, __) => { cfg.MediaLoop = false; SaveCurrentSettings(); };

                // Row 1: Select File + Stop
                var row1 = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 4) };
                row1.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row1.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(4) });
                row1.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(60) });

                var btnSelectFile = new System.Windows.Controls.Button
                {
                    Content = "Select File",
                    Height = 24,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 46, 66)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 77, 112)),
                    BorderThickness = new Thickness(1),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false
                };
                var btnStop = new System.Windows.Controls.Button
                {
                    Content = "Stop",
                    Height = 24,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(198, 40, 40)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(0),
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false
                };
                System.Windows.Controls.Grid.SetColumn(btnSelectFile, 0);
                System.Windows.Controls.Grid.SetColumn(btnStop, 2);
                row1.Children.Add(btnSelectFile);
                row1.Children.Add(btnStop);
                stack.Children.Add(row1);

                // Row 2: Cue + Pause/Resume toggle
                var row2 = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 4) };
                row2.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row2.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(4) });
                row2.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });

                var btnCue = new System.Windows.Controls.Button
                {
                    Content = "Cue",
                    Height = 24,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 46, 66)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 77, 112)),
                    BorderThickness = new Thickness(1),
                    FontSize = 11,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false
                };
                bool isMediaPaused = false;
                var btnPauseResume = new System.Windows.Controls.Button
                {
                    Content = "Pause",
                    Height = 24,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 46, 66)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 77, 112)),
                    BorderThickness = new Thickness(1),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false
                };
                Action updatePauseResumeBtn = () =>
                {
                    btnPauseResume.Content = isMediaPaused ? "Resume" : "Pause";
                    btnPauseResume.Background = isMediaPaused
                        ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(46, 125, 50))
                        : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 46, 66));
                };
                System.Windows.Controls.Grid.SetColumn(btnCue, 0);
                System.Windows.Controls.Grid.SetColumn(btnPauseResume, 2);
                row2.Children.Add(btnCue);
                row2.Children.Add(btnPauseResume);
                stack.Children.Add(row2);

                // Row 2b: Prev + Playlist (N) + Next
                var rowPlaylist = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 4) };
                rowPlaylist.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(28) });
                rowPlaylist.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(4) });
                rowPlaylist.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowPlaylist.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(4) });
                rowPlaylist.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(28) });

                var btnPrevClip = new System.Windows.Controls.Button
                {
                    Content = "⏮",
                    Height = 22,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 46, 66)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 77, 112)),
                    BorderThickness = new Thickness(1),
                    FontSize = 10.5,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false,
                    ToolTip = "Previous clip in playlist"
                };
                var btnPlaylist = new System.Windows.Controls.Button
                {
                    Content = "Playlist (0)",
                    Height = 22,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 46, 66)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 77, 112)),
                    BorderThickness = new Thickness(1),
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false,
                    ToolTip = "Manage Playlist"
                };
                var btnNextClip = new System.Windows.Controls.Button
                {
                    Content = "⏭",
                    Height = 22,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 46, 66)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 77, 112)),
                    BorderThickness = new Thickness(1),
                    FontSize = 10.5,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false,
                    ToolTip = "Next clip in playlist"
                };
                System.Windows.Controls.Grid.SetColumn(btnPrevClip, 0);
                System.Windows.Controls.Grid.SetColumn(btnPlaylist, 2);
                System.Windows.Controls.Grid.SetColumn(btnNextClip, 4);
                rowPlaylist.Children.Add(btnPrevClip);
                rowPlaylist.Children.Add(btnPlaylist);
                rowPlaylist.Children.Add(btnNextClip);
                stack.Children.Add(rowPlaylist);

                // Row 3: Loop + Seek Slider
                bool isDraggingSeek = false;
                bool isUpdatingSeek = false;
                var sldSeek = new System.Windows.Controls.Slider
                {
                    Minimum = 0,
                    Maximum = 1,
                    SmallChange = 0.01,
                    LargeChange = 0.1,
                    VerticalAlignment = VerticalAlignment.Center
                };
                sldSeek.AddHandler(System.Windows.Controls.Primitives.Thumb.DragStartedEvent,
                    new System.Windows.Controls.Primitives.DragStartedEventHandler((_, __) => isDraggingSeek = true));
                sldSeek.AddHandler(System.Windows.Controls.Primitives.Thumb.DragCompletedEvent,
                    new System.Windows.Controls.Primitives.DragCompletedEventHandler((_, __) =>
                    {
                        isDraggingSeek = false;
                        mediaSrc.Position = (float)sldSeek.Value;
                    }));
                sldSeek.ValueChanged += (_, __) =>
                {
                    if (!isUpdatingSeek && isDraggingSeek)
                        mediaSrc.Position = (float)sldSeek.Value;
                };

                var seekRow = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 4) };
                seekRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
                seekRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                System.Windows.Controls.Grid.SetColumn(chkLoop, 0);
                System.Windows.Controls.Grid.SetColumn(sldSeek, 1);
                seekRow.Children.Add(chkLoop);
                seekRow.Children.Add(sldSeek);
                stack.Children.Add(seekRow);

                var seekTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                seekTimer.Tick += (_, __) =>
                {
                    if (!isDraggingSeek && extra.IsRunning)
                    {
                        isUpdatingSeek = true;
                        sldSeek.Value = Math.Clamp(mediaSrc.Position, 0f, 1f);
                        isUpdatingSeek = false;
                    }
                    if (mediaSrc.HasActiveMedia && mediaSrc.Length > 0)
                    {
                        long remMs = Math.Max(0, mediaSrc.Length - Math.Max(0, mediaSrc.Time));
                        var ts = TimeSpan.FromMilliseconds(remMs);
                        txtRemBadge.Text = ts.TotalHours >= 1
                            ? $"-{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                            : $"-{ts.Minutes:D2}:{ts.Seconds:D2}";
                        txtRemBadge.Foreground = new System.Windows.Media.SolidColorBrush(
                            remMs <= 5000 ? System.Windows.Media.Color.FromRgb(0xef, 0x44, 0x44)
                            : remMs <= 10000 ? System.Windows.Media.Color.FromRgb(0xfa, 0xcc, 0x15)
                            : System.Windows.Media.Color.FromRgb(0xe2, 0xe8, 0xf0));
                        bdrRemBadge.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        bdrRemBadge.Visibility = Visibility.Collapsed;
                    }
                };
                extra.MediaSeekTimer = seekTimer;
                seekTimer.Start();

                // Row 4: Audio State ComboBox (AFV / ON / OFF) + PFL
                var cmbAudio = new System.Windows.Controls.ComboBox
                {
                    Height = 24,
                    FontSize = 11
                };
                cmbAudio.Items.Add("AFV");
                cmbAudio.Items.Add("ON");
                cmbAudio.Items.Add("OFF");
                cmbAudio.SelectedIndex = (int)extra.AudioState;
                cmbAudio.SelectionChanged += (_, __) =>
                {
                    if (cmbAudio.SelectedIndex >= 0)
                    {
                        extra.AudioState = (AudioState)cmbAudio.SelectedIndex;
                        cfg.AudioState = extra.AudioState.ToString();
                        SaveCurrentSettings();
                    }
                };
                stack.Children.Add(WrapAudioWithPfl(cmbAudio, cfg.Id, 24, new Thickness(0, 0, 0, 4)));
                stack.Children.Add(statusTxt);

                cfg.MediaPlaylist ??= new System.Collections.Generic.List<string>();
                cfg.MediaPlaylist.RemoveAll(p => string.IsNullOrWhiteSpace(p) || !System.IO.File.Exists(p));
                if (cfg.MediaPlaylist.Count == 0 && !string.IsNullOrWhiteSpace(cfg.Url) && System.IO.File.Exists(cfg.Url))
                {
                    cfg.MediaPlaylist.Add(cfg.Url);
                    cfg.MediaPlaylistIndex = 0;
                }
                if (cfg.MediaPlaylist.Count > 0)
                {
                    cfg.MediaPlaylistIndex = Math.Clamp(cfg.MediaPlaylistIndex, 0, cfg.MediaPlaylist.Count - 1);
                    cfg.Url = cfg.MediaPlaylist[cfg.MediaPlaylistIndex];
                }

                Func<bool> shouldLoopSingleExtra = () => (chkLoop.IsChecked == true) && cfg.MediaPlaylist.Count <= 1;
                MediaPlaylistWindow? playlistWin = null;

                Action updateExtraPlaylistUi = () =>
                {
                    btnPlaylist.Content = $"Playlist ({cfg.MediaPlaylist.Count})";
                    if (cfg.MediaPlaylist.Count > 1 && cfg.MediaPlaylistIndex >= 0 && cfg.MediaPlaylistIndex < cfg.MediaPlaylist.Count)
                    {
                        txtClipBadge.Text = $"{cfg.MediaPlaylistIndex + 1}/{cfg.MediaPlaylist.Count}";
                        bdrClipBadge.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        bdrClipBadge.Visibility = Visibility.Collapsed;
                    }
                    playlistWin?.RefreshList();
                };

                Action<int, bool> playOrCueExtraIndex = (index, play) =>
                {
                    if (cfg.MediaPlaylist.Count == 0 || index < 0 || index >= cfg.MediaPlaylist.Count) return;
                    cfg.MediaPlaylistIndex = index;
                    cfg.Url = cfg.MediaPlaylist[index];
                    extra.IsRunning = true;
                    if (play)
                    {
                        isMediaPaused = false;
                        cfg.MediaPlayState = "Playing";
                        statusTxt.Text = "Playing: " + System.IO.Path.GetFileName(cfg.Url);
                        mediaSrc.Play(cfg.Url, shouldLoopSingleExtra());
                    }
                    else
                    {
                        isMediaPaused = true;
                        cfg.MediaPlayState = "Paused";
                        statusTxt.Text = "Cued: " + System.IO.Path.GetFileName(cfg.Url);
                        mediaSrc.Cue(cfg.Url, shouldLoopSingleExtra());
                    }
                    updatePauseResumeBtn();
                    updateExtraPlaylistUi();
                    SaveCurrentSettings();
                };

                mediaSrc.OnMediaEnded += () =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (cfg.MediaPlaylist.Count <= 1 || !cfg.MediaPlaylistAutoAdvance)
                        {
                            isMediaPaused = true;
                            updatePauseResumeBtn();
                            return;
                        }
                        int next = cfg.MediaPlaylistIndex + 1;
                        if (next >= cfg.MediaPlaylist.Count)
                        {
                            if (chkLoop.IsChecked == true)
                                next = 0;
                            else
                            {
                                isMediaPaused = true;
                                cfg.MediaPlayState = "Paused";
                                updatePauseResumeBtn();
                                SaveCurrentSettings();
                                return;
                            }
                        }
                        playOrCueExtraIndex(next, true);
                    });
                };

                btnPlaylist.Click += (_, __) =>
                {
                    if (playlistWin != null && playlistWin.IsVisible)
                    {
                        BringWindowToFront(playlistWin);
                        return;
                    }
                    playlistWin = new MediaPlaylistWindow(
                        this,
                        cfg.MediaPlaylist,
                        () => cfg.MediaPlaylistIndex,
                        playOrCueExtraIndex,
                        () => cfg.MediaPlaylistAutoAdvance,
                        v => { cfg.MediaPlaylistAutoAdvance = v; SaveCurrentSettings(); },
                        () => { updateExtraPlaylistUi(); SaveCurrentSettings(); });
                    playlistWin.Closed += (_, __) => playlistWin = null;
                    playlistWin.Show();
                };
                btnPrevClip.Click += (_, __) =>
                {
                    if (cfg.MediaPlaylist.Count == 0) return;
                    int prev = cfg.MediaPlaylistIndex - 1;
                    if (prev < 0) prev = cfg.MediaPlaylist.Count - 1;
                    playOrCueExtraIndex(prev, !isMediaPaused);
                };
                btnNextClip.Click += (_, __) =>
                {
                    if (cfg.MediaPlaylist.Count == 0) return;
                    int next = (cfg.MediaPlaylistIndex + 1) % cfg.MediaPlaylist.Count;
                    playOrCueExtraIndex(next, !isMediaPaused);
                };

                btnSelectFile.Click += (_, __) =>
                {
                    var ofd = new Microsoft.Win32.OpenFileDialog
                    {
                        Filter = "All Files (*.*)|*.*|Media Files|*.mp4;*.mkv;*.mov;*.avi;*.ts;*.mxf;*.webm;*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.gif"
                    };
                    if (ofd.ShowDialog() == true)
                    {
                        cfg.Url = ofd.FileName;
                        if (cfg.MediaPlaylist.Count == 0)
                        {
                            cfg.MediaPlaylist.Add(ofd.FileName);
                            cfg.MediaPlaylistIndex = 0;
                        }
                        else if (cfg.MediaPlaylistIndex >= 0 && cfg.MediaPlaylistIndex < cfg.MediaPlaylist.Count)
                        {
                            cfg.MediaPlaylist[cfg.MediaPlaylistIndex] = ofd.FileName;
                        }
                        extra.IsRunning = true;
                        isMediaPaused = false;
                        cfg.MediaPlayState = "Playing";
                        updatePauseResumeBtn();
                        updateExtraPlaylistUi();
                        statusTxt.Text = "Playing: " + System.IO.Path.GetFileName(cfg.Url);
                        SaveCurrentSettings();
                        mediaSrc.Play(cfg.Url, shouldLoopSingleExtra());
                    }
                };
                btnCue.Click += (_, __) =>
                {
                    if (string.IsNullOrWhiteSpace(cfg.Url) || !System.IO.File.Exists(cfg.Url))
                    {
                        statusTxt.Text = "Select a file first";
                        return;
                    }
                    extra.IsRunning = true;
                    isMediaPaused = true;
                    cfg.MediaPlayState = "Paused";
                    updatePauseResumeBtn();
                    statusTxt.Text = "Cued: " + System.IO.Path.GetFileName(cfg.Url);
                    SaveCurrentSettings();
                    mediaSrc.Cue(cfg.Url, shouldLoopSingleExtra());
                };
                btnPauseResume.Click += (_, __) =>
                {
                    if (!isMediaPaused)
                    {
                        mediaSrc.Pause();
                        isMediaPaused = true;
                        cfg.MediaPlayState = "Paused";
                        statusTxt.Text = "Paused";
                    }
                    else
                    {
                        if (!extra.IsRunning && !string.IsNullOrWhiteSpace(cfg.Url) && System.IO.File.Exists(cfg.Url))
                        {
                            extra.IsRunning = true;
                            mediaSrc.Play(cfg.Url, shouldLoopSingleExtra());
                        }
                        else
                        {
                            mediaSrc.Resume();
                        }
                        isMediaPaused = false;
                        cfg.MediaPlayState = "Playing";
                        statusTxt.Text = string.IsNullOrWhiteSpace(cfg.Url) ? "Playing" : "Playing: " + System.IO.Path.GetFileName(cfg.Url);
                    }
                    updatePauseResumeBtn();
                    SaveCurrentSettings();
                };
                btnStop.Click += (_, __) =>
                {
                    extra.IsRunning = false;
                    isMediaPaused = false;
                    cfg.MediaPlayState = "Stopped";
                    cfg.MediaTimeMs = 0;
                    updatePauseResumeBtn();
                    mediaSrc.Stop();
                    barL.Value = 0;
                    barR.Value = 0;
                    sldSeek.Value = 0;
                    bdrRemBadge.Visibility = Visibility.Collapsed;
                    statusTxt.Text = "Stopped";
                    SaveCurrentSettings();
                };

                updateExtraPlaylistUi();
                if (!string.IsNullOrWhiteSpace(cfg.Url) && System.IO.File.Exists(cfg.Url))
                {
                    long resumeMs = Math.Max(0, cfg.MediaTimeMs);
                    if (string.Equals(cfg.MediaPlayState, "Stopped", StringComparison.OrdinalIgnoreCase))
                    {
                        extra.IsRunning = false;
                        isMediaPaused = false;
                        statusTxt.Text = "Stopped: " + System.IO.Path.GetFileName(cfg.Url);
                    }
                    else if (string.Equals(cfg.MediaPlayState, "Playing", StringComparison.OrdinalIgnoreCase))
                    {
                        extra.IsRunning = true;
                        isMediaPaused = false;
                        statusTxt.Text = "Playing: " + System.IO.Path.GetFileName(cfg.Url);
                        mediaSrc.Play(cfg.Url, shouldLoopSingleExtra(), resumeMs);
                    }
                    else
                    {
                        extra.IsRunning = true;
                        isMediaPaused = true;
                        statusTxt.Text = "Cued: " + System.IO.Path.GetFileName(cfg.Url);
                        mediaSrc.Cue(cfg.Url, shouldLoopSingleExtra(), resumeMs);
                    }
                    updatePauseResumeBtn();
                }
            }
            else if (cfg.Kind == "VirtualCam")
            {
                var vcamSrc = new DirectShowCameraSource();
                extra.VirtualCamSrc = vcamSrc;

                var statusTxt = new System.Windows.Controls.TextBlock
                {
                    Text = "Offline",
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(165, 180, 207)),
                    FontSize = 10,
                    Margin = new Thickness(0, 0, 0, 4),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                extra.StatusText = statusTxt;
                stack.Children.Add(statusTxt);

                var devRow = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 4) };
                devRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                devRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(4) });
                devRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });

                var cmbDev = new System.Windows.Controls.ComboBox
                {
                    Height = 24,
                    FontSize = 10.5
                };
                var btnRefresh = new System.Windows.Controls.Button
                {
                    Content = "↻",
                    Width = 26,
                    Height = 24,
                    FontSize = 11,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(42, 47, 63)),
                    Foreground = System.Windows.Media.Brushes.White,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = "Refresh DirectShow Cameras"
                };
                System.Windows.Controls.Grid.SetColumn(cmbDev, 0);
                System.Windows.Controls.Grid.SetColumn(btnRefresh, 2);
                devRow.Children.Add(cmbDev);
                devRow.Children.Add(btnRefresh);
                stack.Children.Add(devRow);

                var btnConnect = new System.Windows.Controls.Button
                {
                    Content = "Connect",
                    Height = 26,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(29, 78, 216)),
                    Foreground = System.Windows.Media.Brushes.White,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                extra.StartStopButton = btnConnect;
                stack.Children.Add(btnConnect);

                void populateDevices(string? preferred)
                {
                    Task.Run(() => DirectShowCameraSource.ListVideoDevices()).ContinueWith(t =>
                    {
                        var devs = t.IsCompletedSuccessfully ? t.Result : new System.Collections.Generic.List<string>();
                        Dispatcher.BeginInvoke(() =>
                        {
                            cmbDev.Items.Clear();
                            foreach (var d in devs) cmbDev.Items.Add(d);
                            if (!string.IsNullOrWhiteSpace(preferred) && devs.Any(d => string.Equals(d, preferred, StringComparison.OrdinalIgnoreCase)))
                                cmbDev.SelectedItem = devs.First(d => string.Equals(d, preferred, StringComparison.OrdinalIgnoreCase));
                            else if (devs.Any(d => d.IndexOf("OBS Virtual Camera", StringComparison.OrdinalIgnoreCase) >= 0))
                                cmbDev.SelectedItem = devs.First(d => d.IndexOf("OBS Virtual Camera", StringComparison.OrdinalIgnoreCase) >= 0);
                            else if (cmbDev.Items.Count > 0)
                                cmbDev.SelectedIndex = 0;
                        });
                    });
                }

                btnRefresh.Click += (_, __) => populateDevices(cmbDev.SelectedItem as string ?? cfg.Url);

                vcamSrc.OnUyvy1080Frame += (uyvy) =>
                {
                    lock (extra.Uyvy1080)
                    {
                        Buffer.BlockCopy(uyvy, 0, extra.Uyvy1080, 0, Math.Min(uyvy.Length, extra.Uyvy1080.Length));
                    }
                    extra.HasFrame = true;
                    if (_activeSourceType == 10 && _activeExtraSource == extra)
                    {
                        lock (_pgmLock)
                        {
                            LatestExtraSourceUyvy ??= new byte[1920 * 1080 * 2];
                            Buffer.BlockCopy(uyvy, 0, LatestExtraSourceUyvy, 0, Math.Min(uyvy.Length, LatestExtraSourceUyvy.Length));
                        }
                    }
                };
                vcamSrc.OnPreviewBufferUpdated += (prev) =>
                {
                    Buffer.BlockCopy(prev, 0, extra.Preview480, 0, Math.Min(prev.Length, extra.Preview480.Length));
                    Dispatcher.BeginInvoke(() =>
                    {
                        try
                        {
                            extra.PreviewBitmap.WritePixels(new Int32Rect(0, 0, 480, 270), prev, 480 * 4, 0);
                            if (_activeSourceType == 10 && _activeExtraSource == extra)
                                WritePgmPreviewFrame(prev);
                        }
                        catch { }
                    });
                };
                vcamSrc.OnStatusChanged += (st, running) =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        extra.IsRunning = running;
                        statusTxt.Text = st;
                        btnConnect.Content = running ? "Disconnect" : "Connect";
                        btnConnect.Background = running
                            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(185, 28, 28))
                            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(29, 78, 216));
                    });
                };

                btnConnect.Click += (_, __) =>
                {
                    if (vcamSrc.IsStreaming)
                    {
                        vcamSrc.Stop();
                    }
                    else
                    {
                        string dev = (cmbDev.SelectedItem as string)?.Trim() ?? "";
                        if (string.IsNullOrWhiteSpace(dev))
                        {
                            statusTxt.Text = "Select a camera first";
                            return;
                        }
                        cfg.Url = dev;
                        SaveCurrentSettings();
                        vcamSrc.Start(dev);
                    }
                };

                populateDevices(cfg.Url);
                if (!string.IsNullOrWhiteSpace(cfg.Url))
                {
                    vcamSrc.Start(cfg.Url);
                }
            }
            else if (cfg.Kind == "Window")
            {
                var winSrc = new WindowCaptureSource();
                extra.WindowCaptureSrc = winSrc;

                var statusTxt = new System.Windows.Controls.TextBlock
                {
                    Text = "Offline (Select window)",
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(165, 180, 207)),
                    FontSize = 10,
                    Margin = new Thickness(0, 0, 0, 4),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                extra.StatusText = statusTxt;
                stack.Children.Add(statusTxt);

                var winRow = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 4) };
                winRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                winRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(4) });
                winRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });

                var cmbWin = new System.Windows.Controls.ComboBox
                {
                    Height = 24,
                    FontSize = 10.5
                };
                var btnRefresh = new System.Windows.Controls.Button
                {
                    Content = "↻",
                    Width = 26,
                    Height = 24,
                    FontSize = 11,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(42, 47, 63)),
                    Foreground = System.Windows.Media.Brushes.White,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = "Refresh Open Windows"
                };
                System.Windows.Controls.Grid.SetColumn(cmbWin, 0);
                System.Windows.Controls.Grid.SetColumn(btnRefresh, 2);
                winRow.Children.Add(cmbWin);
                winRow.Children.Add(btnRefresh);
                stack.Children.Add(winRow);

                var chkCursor = new System.Windows.Controls.CheckBox
                {
                    Content = "Capture Mouse Cursor",
                    IsChecked = false,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(190, 205, 230)),
                    FontSize = 10,
                    Margin = new Thickness(0, 0, 0, 4),
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                chkCursor.Checked += (_, __) => winSrc.SetCursorVisible(true);
                chkCursor.Unchecked += (_, __) => winSrc.SetCursorVisible(false);
                stack.Children.Add(chkCursor);

                var btnConnect = new System.Windows.Controls.Button
                {
                    Content = "Capture",
                    Height = 26,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(29, 78, 216)),
                    Foreground = System.Windows.Media.Brushes.White,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                extra.StartStopButton = btnConnect;
                stack.Children.Add(btnConnect);

                void populateWindows(string? preferred, bool autoStart)
                {
                    var wins = WindowCaptureSource.ListCapturableWindows();
                    cmbWin.Items.Clear();
                    foreach (var w in wins) cmbWin.Items.Add(w);

                    WindowCaptureTarget? match = null;
                    if (!string.IsNullOrWhiteSpace(preferred))
                    {
                        match = wins.FirstOrDefault(w => string.Equals(w.DisplayName, preferred, StringComparison.OrdinalIgnoreCase))
                             ?? wins.FirstOrDefault(w => !string.IsNullOrWhiteSpace(w.Title) && preferred.Contains(w.Title, StringComparison.OrdinalIgnoreCase))
                             ?? wins.FirstOrDefault(w => !string.IsNullOrWhiteSpace(w.ProcessName) && preferred.Contains($"[{w.ProcessName}]", StringComparison.OrdinalIgnoreCase));
                    }
                    if (match != null)
                    {
                        cmbWin.SelectedItem = match;
                        if (autoStart) winSrc.Start(match.Hwnd, match.DisplayName);
                    }
                    else if (cmbWin.Items.Count > 0)
                    {
                        cmbWin.SelectedIndex = 0;
                    }
                }

                btnRefresh.Click += (_, __) => populateWindows((cmbWin.SelectedItem as WindowCaptureTarget)?.DisplayName ?? cfg.Url, false);
                cmbWin.DropDownOpened += (_, __) => populateWindows((cmbWin.SelectedItem as WindowCaptureTarget)?.DisplayName ?? cfg.Url, false);

                winSrc.OnUyvy1080Frame += (uyvy) =>
                {
                    lock (extra.Uyvy1080)
                    {
                        Buffer.BlockCopy(uyvy, 0, extra.Uyvy1080, 0, Math.Min(uyvy.Length, extra.Uyvy1080.Length));
                    }
                    extra.HasFrame = true;
                    if (_activeSourceType == 10 && _activeExtraSource == extra)
                    {
                        lock (_pgmLock)
                        {
                            LatestExtraSourceUyvy ??= new byte[1920 * 1080 * 2];
                            Buffer.BlockCopy(uyvy, 0, LatestExtraSourceUyvy, 0, Math.Min(uyvy.Length, LatestExtraSourceUyvy.Length));
                        }
                    }
                };
                winSrc.OnPreviewBufferUpdated += (prev) =>
                {
                    Buffer.BlockCopy(prev, 0, extra.Preview480, 0, Math.Min(prev.Length, extra.Preview480.Length));
                    Dispatcher.BeginInvoke(() =>
                    {
                        try
                        {
                            extra.PreviewBitmap.WritePixels(new Int32Rect(0, 0, 480, 270), prev, 480 * 4, 0);
                            if (_activeSourceType == 10 && _activeExtraSource == extra)
                                WritePgmPreviewFrame(prev);
                        }
                        catch { }
                    });
                };
                winSrc.OnStatusChanged += (st, running) =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        extra.IsRunning = running;
                        statusTxt.Text = st;
                        btnConnect.Content = running ? "Stop" : "Capture";
                        btnConnect.Background = running
                            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(185, 28, 28))
                            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(29, 78, 216));
                    });
                };

                btnConnect.Click += (_, __) =>
                {
                    if (winSrc.IsStreaming)
                    {
                        winSrc.Stop();
                    }
                    else
                    {
                        if (cmbWin.SelectedItem is not WindowCaptureTarget target)
                        {
                            statusTxt.Text = "Select a window first";
                            return;
                        }
                        cfg.Url = target.DisplayName;
                        SaveCurrentSettings();
                        winSrc.Start(target.Hwnd, target.DisplayName);
                    }
                };

                populateWindows(cfg.Url, !string.IsNullOrWhiteSpace(cfg.Url));
            }
            else if (cfg.Kind == "ChromaKey")
            {
                var infoTxt = new System.Windows.Controls.TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(cfg.ChromaFgSource)
                        ? "FG: (None) → BG: " + cfg.ChromaBgSource
                        : $"{cfg.ChromaFgSource} → {cfg.ChromaBgSource}",
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(165, 180, 207)),
                    FontSize = 10,
                    Margin = new Thickness(0, 0, 0, 4),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                extra.StatusText = infoTxt;
                stack.Children.Add(infoTxt);

                var btnKeySettings = new System.Windows.Controls.Button
                {
                    Content = "⚙ Chroma Key Settings",
                    Height = 26,
                    Margin = new Thickness(0, 0, 0, 6),
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 101, 52)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(0),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false
                };
                btnKeySettings.Click += (_, __) =>
                {
                    extra.IsChromaEditorOpen = true;
                    try
                    {
                        var dlg = new ChromaKeyEditorWindow(
                            cfg,
                            BuildCompositeSourceList(),
                            extra.PreviewBitmap,
                            (nx, ny) => ChromaKeyProcessor.SampleUyvyColorHex(ResolveCompositeSourceUyvy1080(cfg.ChromaFgSource), nx, ny),
                            () =>
                            {
                                infoTxt.Text = string.IsNullOrWhiteSpace(cfg.ChromaFgSource)
                                    ? "FG: (None) → BG: " + cfg.ChromaBgSource
                                    : $"{cfg.ChromaFgSource} → {cfg.ChromaBgSource}";
                                SyncCompositeSourceFlags();
                                RefreshChromaKeySingle(extra, _activeSourceType == 10 && _activeExtraSource == extra);
                                SaveCurrentSettings();
                            })
                        {
                            Owner = this
                        };
                        dlg.ShowDialog();
                    }
                    finally
                    {
                        extra.IsChromaEditorOpen = false;
                    }
                };
                stack.Children.Add(btnKeySettings);
                RefreshChromaKeySingle(extra, false);
            }
            else if (cfg.Kind == "ScreenRegion")
            {
                var roiSrc = new ScreenRegionSource();
                extra.ScreenRegionSrc = roiSrc;

                var statusTxt = new System.Windows.Controls.TextBlock
                {
                    Text = $"Region: {cfg.RoiScreenW}×{cfg.RoiScreenH} @ ({cfg.RoiScreenX},{cfg.RoiScreenY})",
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(165, 180, 207)),
                    FontSize = 10,
                    Margin = new Thickness(0, 0, 0, 4),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                extra.StatusText = statusTxt;
                stack.Children.Add(statusTxt);

                var optRow = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
                var chkCursor = new System.Windows.Controls.CheckBox
                {
                    Content = "Cursor",
                    IsChecked = cfg.RoiCaptureCursor,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(190, 205, 230)),
                    FontSize = 10,
                    Margin = new Thickness(0, 0, 10, 0),
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                chkCursor.Checked += (_, __) => { cfg.RoiCaptureCursor = true; roiSrc.SetCursorVisible(true); SaveCurrentSettings(); };
                chkCursor.Unchecked += (_, __) => { cfg.RoiCaptureCursor = false; roiSrc.SetCursorVisible(false); SaveCurrentSettings(); };
                var chkAspect = new System.Windows.Controls.CheckBox
                {
                    Content = "Keep Aspect",
                    IsChecked = cfg.RoiKeepAspect,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(190, 205, 230)),
                    FontSize = 10,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                chkAspect.Checked += (_, __) => { cfg.RoiKeepAspect = true; roiSrc.SetKeepAspect(true); SaveCurrentSettings(); };
                chkAspect.Unchecked += (_, __) => { cfg.RoiKeepAspect = false; roiSrc.SetKeepAspect(false); SaveCurrentSettings(); };
                optRow.Children.Add(chkCursor);
                optRow.Children.Add(chkAspect);
                stack.Children.Add(optRow);

                var btnRow = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 6) };
                btnRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                btnRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(4) });
                btnRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var btnSelectRegion = new System.Windows.Controls.Button
                {
                    Content = "✂ Select Area",
                    Height = 26,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(14, 116, 144)),
                    Foreground = System.Windows.Media.Brushes.White,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                var btnCapture = new System.Windows.Controls.Button
                {
                    Content = "Capture",
                    Height = 26,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(29, 78, 216)),
                    Foreground = System.Windows.Media.Brushes.White,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                extra.StartStopButton = btnCapture;
                System.Windows.Controls.Grid.SetColumn(btnSelectRegion, 0);
                System.Windows.Controls.Grid.SetColumn(btnCapture, 2);
                btnRow.Children.Add(btnSelectRegion);
                btnRow.Children.Add(btnCapture);
                stack.Children.Add(btnRow);

                roiSrc.OnUyvy1080Frame += (uyvy) =>
                {
                    lock (extra.Uyvy1080)
                    {
                        Buffer.BlockCopy(uyvy, 0, extra.Uyvy1080, 0, Math.Min(uyvy.Length, extra.Uyvy1080.Length));
                    }
                    extra.HasFrame = true;
                    if (_activeSourceType == 10 && _activeExtraSource == extra)
                    {
                        lock (_pgmLock)
                        {
                            LatestExtraSourceUyvy ??= new byte[1920 * 1080 * 2];
                            Buffer.BlockCopy(uyvy, 0, LatestExtraSourceUyvy, 0, Math.Min(uyvy.Length, LatestExtraSourceUyvy.Length));
                        }
                    }
                };
                roiSrc.OnPreviewBufferUpdated += (prev) =>
                {
                    Buffer.BlockCopy(prev, 0, extra.Preview480, 0, Math.Min(prev.Length, extra.Preview480.Length));
                    Dispatcher.BeginInvoke(() =>
                    {
                        try
                        {
                            extra.PreviewBitmap.WritePixels(new Int32Rect(0, 0, 480, 270), prev, 480 * 4, 0);
                            if (_activeSourceType == 10 && _activeExtraSource == extra)
                                WritePgmPreviewFrame(prev);
                        }
                        catch { }
                    });
                };
                roiSrc.OnStatusChanged += (st, running) =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        extra.IsRunning = running;
                        statusTxt.Text = st;
                        btnCapture.Content = running ? "Stop" : "Capture";
                        btnCapture.Background = running
                            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(185, 28, 28))
                            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(29, 78, 216));
                    });
                };

                btnSelectRegion.Click += (_, __) =>
                {
                    var picker = new ScreenRegionPickerWindow();
                    if (picker.ShowDialog() == true && picker.SelectedRegion is System.Drawing.Rectangle r)
                    {
                        cfg.RoiScreenX = r.X;
                        cfg.RoiScreenY = r.Y;
                        cfg.RoiScreenW = r.Width;
                        cfg.RoiScreenH = r.Height;
                        SaveCurrentSettings();
                        if (roiSrc.IsStreaming)
                            roiSrc.SetRegion(r.X, r.Y, r.Width, r.Height);
                        else
                            roiSrc.Start(r.X, r.Y, r.Width, r.Height, cfg.RoiCaptureCursor, cfg.RoiKeepAspect);
                    }
                };

                btnCapture.Click += (_, __) =>
                {
                    if (roiSrc.IsStreaming)
                        roiSrc.Stop();
                    else
                        roiSrc.Start(cfg.RoiScreenX, cfg.RoiScreenY, cfg.RoiScreenW, cfg.RoiScreenH, cfg.RoiCaptureCursor, cfg.RoiKeepAspect);
                };

                // Auto-start capture with saved region
                roiSrc.Start(cfg.RoiScreenX, cfg.RoiScreenY, cfg.RoiScreenW, cfg.RoiScreenH, cfg.RoiCaptureCursor, cfg.RoiKeepAspect);
            }
            else if (cfg.Kind == "InputRoi")
            {
                string fmtInfo()
                {
                    double zoom = 100.0 / Math.Max(1.0, cfg.RoiWPercent);
                    return $"{(string.IsNullOrWhiteSpace(cfg.RoiSource) ? "(None)" : cfg.RoiSource)}  •  {zoom:0.0}×";
                }
                var infoTxt = new System.Windows.Controls.TextBlock
                {
                    Text = fmtInfo(),
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(165, 180, 207)),
                    FontSize = 10,
                    Margin = new Thickness(0, 0, 0, 4),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                extra.StatusText = infoTxt;
                stack.Children.Add(infoTxt);

                var btnRoiEdit = new System.Windows.Controls.Button
                {
                    Content = "🔍 Edit ROI / Zoom",
                    Height = 26,
                    Margin = new Thickness(0, 0, 0, 6),
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(14, 116, 144)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(0),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Focusable = false
                };
                btnRoiEdit.Click += (_, __) =>
                {
                    extra.IsRoiEditorOpen = true;
                    try
                    {
                        var dlg = new InputRoiEditorWindow(
                            cfg,
                            BuildCompositeSourceList(),
                            ResolveCompositeSourceUyvy1080,
                            () =>
                            {
                                infoTxt.Text = fmtInfo();
                                SyncCompositeSourceFlags();
                                RefreshInputRoiSingle(extra, _activeSourceType == 10 && _activeExtraSource == extra);
                                SaveCurrentSettings();
                            })
                        {
                            Owner = this
                        };
                        dlg.ShowDialog();
                    }
                    finally
                    {
                        extra.IsRoiEditorOpen = false;
                    }
                };
                stack.Children.Add(btnRoiEdit);
                RefreshInputRoiSingle(extra, false);
            }
            else if (cfg.Kind == "FrameServer")
            {
                var fsSrc = new FrameServerInputSource();
                extra.FrameServerSrc = fsSrc;
                fsSrc.OnLog = Log;

                fsSrc.OnPreviewBufferUpdated += bgra480 =>
                {
                    Buffer.BlockCopy(bgra480, 0, extra.Preview480, 0, Math.Min(bgra480.Length, extra.Preview480.Length));
                    Dispatcher.BeginInvoke(() =>
                    {
                        extra.PreviewBitmap.WritePixels(new Int32Rect(0, 0, 480, 270), ColorGradeEngine.ApplyToBgra480OrOriginal(extra.Config.Name, bgra480), 480 * 4, 0);
                        if (_activeSourceType == 10 && _activeExtraSource == extra)
                            WritePgmPreviewFrame(bgra480);
                    });
                };
                fsSrc.OnUyvy1080Updated += uyvy1080 =>
                {
                    Buffer.BlockCopy(uyvy1080, 0, extra.Uyvy1080, 0, Math.Min(uyvy1080.Length, extra.Uyvy1080.Length));
                    extra.HasFrame = true;
                    if (_activeSourceType == 10 && _activeExtraSource == extra)
                    {
                        lock (_pgmLock)
                        {
                            if (LatestExtraSourceUyvy == null || LatestExtraSourceUyvy.Length != 1920 * 1080 * 2)
                                LatestExtraSourceUyvy = new byte[1920 * 1080 * 2];
                            Buffer.BlockCopy(uyvy1080, 0, LatestExtraSourceUyvy, 0, Math.Min(uyvy1080.Length, LatestExtraSourceUyvy.Length));
                        }
                    }
                };

                var cmbCh = new System.Windows.Controls.ComboBox
                {
                    IsEditable = true,
                    Height = 24,
                    FontSize = 10.5,
                    Margin = new Thickness(0, 0, 0, 4),
                    ToolTip = "wTVision R3 FrameServer channel name"
                };
                foreach (var ch in FrameServerChannels.Defaults) cmbCh.Items.Add(ch);
                cmbCh.Text = string.IsNullOrWhiteSpace(cfg.Url) ? FrameServerChannels.Defaults[1] : cfg.Url;
                stack.Children.Add(cmbCh);

                var statusTxt = new System.Windows.Controls.TextBlock
                {
                    Text = "Stopped",
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(165, 180, 207)),
                    FontSize = 10,
                    Margin = new Thickness(0, 0, 0, 4),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                extra.StatusText = statusTxt;
                stack.Children.Add(statusTxt);

                var btnStart = new System.Windows.Controls.Button
                {
                    Content = "Connect",
                    Height = 24,
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(46, 125, 50)),
                    Foreground = System.Windows.Media.Brushes.White,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                extra.StartStopButton = btnStart;

                fsSrc.OnStatusChanged += (st, isLive) =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        statusTxt.Text = st;
                        statusTxt.Foreground = isLive
                            ? System.Windows.Media.Brushes.LimeGreen
                            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(165, 180, 207));
                    });
                };

                btnStart.Click += (_, __) =>
                {
                    if (fsSrc.IsRunning)
                    {
                        fsSrc.Stop();
                        extra.IsRunning = false;
                        btnStart.Content = "Connect";
                        btnStart.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(46, 125, 50));
                    }
                    else
                    {
                        string ch = cmbCh.Text?.Trim() ?? FrameServerChannels.Defaults[1];
                        cfg.Url = ch;
                        SaveCurrentSettings();
                        fsSrc.Start(ch);
                        extra.IsRunning = true;
                        btnStart.Content = "Stop";
                        btnStart.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(198, 40, 40));
                    }
                };
                stack.Children.Add(btnStart);
            }
            else if (cfg.Kind == "SlideDeck")
            {
                var deck = new SlideDeckSource();
                deck.ConfigureOptions(
                    cfg.SlideFillMode,
                    cfg.SlideLoop,
                    cfg.SlideAutoAdvance,
                    cfg.SlideIntervalSeconds <= 0 ? 10 : cfg.SlideIntervalSeconds,
                    string.IsNullOrWhiteSpace(cfg.ColorHex) ? "#000000" : cfg.ColorHex);
                extra.SlideDeckSrc = deck;

                var statusTxt = new System.Windows.Controls.TextBlock
                {
                    Text = "No PDF / Folder loaded",
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(165, 180, 207)),
                    FontSize = 10,
                    Margin = new Thickness(0, 0, 0, 4),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                extra.StatusText = statusTxt;
                stack.Children.Add(statusTxt);

                // Row 1: Prev / Counter / Next
                var navRow = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 4) };
                navRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                navRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(4) });
                navRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
                navRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(4) });
                navRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var btnPrev = new System.Windows.Controls.Button
                {
                    Content = "◀",
                    Height = 24,
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 46, 66)),
                    Foreground = System.Windows.Media.Brushes.White,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = "Previous Slide"
                };
                var txtSlidePos = new System.Windows.Controls.TextBlock
                {
                    Text = "0 / 0",
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(226, 232, 240)),
                    FontSize = 10.5,
                    FontWeight = FontWeights.Bold
                };
                var btnNext = new System.Windows.Controls.Button
                {
                    Content = "▶",
                    Height = 24,
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 163, 74)),
                    Foreground = System.Windows.Media.Brushes.White,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = "Next Slide"
                };
                btnPrev.Click += (_, __) => deck.PrevSlide();
                btnNext.Click += (_, __) => deck.NextSlide();
                System.Windows.Controls.Grid.SetColumn(btnPrev, 0);
                System.Windows.Controls.Grid.SetColumn(txtSlidePos, 2);
                System.Windows.Controls.Grid.SetColumn(btnNext, 4);
                navRow.Children.Add(btnPrev);
                navRow.Children.Add(txtSlidePos);
                navRow.Children.Add(btnNext);
                stack.Children.Add(navRow);

                // Row 2: Open Slides Window + Quick Load PDF/Folder
                var deckRow = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 6) };
                deckRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
                deckRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(4) });
                deckRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var btnOpenDeck = new System.Windows.Controls.Button
                {
                    Content = "📑 Slides...",
                    Height = 24,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(14, 116, 144)),
                    Foreground = System.Windows.Media.Brushes.White,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = "Open Presenter Slide Deck Window (Thumbnails, Next Slide, Auto-Advance)"
                };
                var btnLoadPdf = new System.Windows.Controls.Button
                {
                    Content = "📄 PDF/PPTX",
                    Height = 24,
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(29, 78, 216)),
                    Foreground = System.Windows.Media.Brushes.White,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = "Load a PowerPoint (.pptx/.ppt) or PDF presentation (or use 📑 Slides... for image folders)"
                };
                System.Windows.Controls.Grid.SetColumn(btnOpenDeck, 0);
                System.Windows.Controls.Grid.SetColumn(btnLoadPdf, 2);
                deckRow.Children.Add(btnOpenDeck);
                deckRow.Children.Add(btnLoadPdf);
                stack.Children.Add(deckRow);

                void syncDeckCfg(bool save)
                {
                    cfg.SlideDeckPath = deck.SourcePath;
                    cfg.SlideIndex = deck.CurrentIndex;
                    cfg.SlideFillMode = deck.FillMode;
                    cfg.SlideLoop = deck.Loop;
                    cfg.SlideAutoAdvance = deck.AutoAdvance;
                    cfg.SlideIntervalSeconds = deck.AutoAdvanceSeconds;
                    cfg.ColorHex = deck.BackgroundHex;
                    if (save) SaveCurrentSettings();
                }

                deck.OnUyvy1080Frame += (uyvy) =>
                {
                    lock (extra.Uyvy1080)
                    {
                        Buffer.BlockCopy(uyvy, 0, extra.Uyvy1080, 0, Math.Min(uyvy.Length, extra.Uyvy1080.Length));
                    }
                    extra.HasFrame = true;
                    if (_activeSourceType == 10 && _activeExtraSource == extra)
                    {
                        lock (_pgmLock)
                        {
                            LatestExtraSourceUyvy ??= new byte[1920 * 1080 * 2];
                            Buffer.BlockCopy(uyvy, 0, LatestExtraSourceUyvy, 0, Math.Min(uyvy.Length, LatestExtraSourceUyvy.Length));
                        }
                        PushFullscreenPreviewFrame(LatestExtraSourceUyvy);
                    }
                };

                deck.OnPreviewBufferUpdated += (prev) =>
                {
                    Buffer.BlockCopy(prev, 0, extra.Preview480, 0, Math.Min(prev.Length, extra.Preview480.Length));
                    Dispatcher.BeginInvoke(() =>
                    {
                        try
                        {
                            extra.PreviewBitmap.WritePixels(new Int32Rect(0, 0, 480, 270), ColorGradeEngine.ApplyToBgra480OrOriginal(extra.Config.Name, prev), 480 * 4, 0);
                            if (_activeSourceType == 10 && _activeExtraSource == extra)
                                WritePgmPreviewFrame(prev);
                        }
                        catch { }
                    });
                };

                deck.OnDeckChanged += () =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        extra.IsRunning = deck.HasSlides;
                        txtSlidePos.Text = deck.HasSlides ? $"{deck.CurrentIndex + 1} / {deck.SlideCount}" : "0 / 0";
                        statusTxt.Text = deck.IsLoading
                            ? (string.IsNullOrWhiteSpace(deck.LoadingStatus) ? "Loading slides..." : deck.LoadingStatus)
                            : (deck.HasSlides
                                ? $"{deck.DeckTitle}{(deck.AutoAdvance ? $" • Auto {deck.AutoAdvanceSeconds}s" : "")}"
                                : "No PDF / PPTX / Folder loaded");
                        syncDeckCfg(false);
                    });
                };

                btnOpenDeck.Click += (_, __) =>
                {
                    if (extra.SlideDeckWindow != null && extra.SlideDeckWindow.IsLoaded)
                    {
                        BringWindowToFront(extra.SlideDeckWindow);
                        return;
                    }
                    var win = new SlideDeckBrowserWindow(cfg.Name, deck, () => syncDeckCfg(true))
                    {
                        Owner = this
                    };
                    win.Closed += (_, __) => { extra.SlideDeckWindow = null; syncDeckCfg(true); };
                    extra.SlideDeckWindow = win;
                    win.Show();
                };

                btnLoadPdf.Click += async (_, __) =>
                {
                    try
                    {
                        var dlg = new Microsoft.Win32.OpenFileDialog
                        {
                            Title = "Select PowerPoint (.pptx/.ppt), PDF, or Slide Image",
                            Filter = "Presentations & Images (*.pptx;*.ppt;*.ppsx;*.pdf;*.png;*.jpg;*.jpeg;*.bmp;*.webp)|*.pptx;*.ppt;*.ppsx;*.pdf;*.png;*.jpg;*.jpeg;*.bmp;*.webp|PowerPoint (*.pptx;*.ppt;*.ppsx)|*.pptx;*.ppt;*.ppsx|PDF Files (*.pdf)|*.pdf|All Files (*.*)|*.*"
                        };
                        if (dlg.ShowDialog(this) == true)
                        {
                            bool ok = await deck.LoadPathAsync(dlg.FileName, 0);
                            if (!ok && !string.IsNullOrWhiteSpace(deck.LastError))
                                System.Windows.MessageBox.Show(this, deck.LastError, "Slides Source", MessageBoxButton.OK, MessageBoxImage.Warning);
                            else
                                syncDeckCfg(true);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log($"SlideDeck load error: {ex.Message}");
                    }
                };

                if (!string.IsNullOrWhiteSpace(cfg.SlideDeckPath))
                {
                    _ = deck.LoadPathAsync(cfg.SlideDeckPath, cfg.SlideIndex);
                }
            }
            else if (cfg.Kind == "CountdownSlate")
            {
                var slate = new CountdownSlateSource();
                extra.CountdownSrc = slate;
                extra.IsRunning = true;

                var statusTxt = new System.Windows.Controls.TextBlock
                {
                    Text = "⏳ 05:00  •  STARTING SOON",
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252)),
                    FontSize = 10,
                    Margin = new Thickness(0, 0, 0, 4),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                extra.StatusText = statusTxt;
                stack.Children.Add(statusTxt);

                var btnRow = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 6) };
                btnRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                btnRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(4) });
                btnRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                btnRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(4) });
                btnRow.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });

                var btnRun = new System.Windows.Controls.Button
                {
                    Content = "⏸",
                    Height = 24,
                    FontSize = 11,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 46, 66)),
                    Foreground = System.Windows.Media.Brushes.White,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = "Pause / Resume Countdown"
                };
                var btnReset = new System.Windows.Controls.Button
                {
                    Content = "↺",
                    Height = 24,
                    FontSize = 11,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 46, 66)),
                    Foreground = System.Windows.Media.Brushes.White,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = "Reset Countdown"
                };
                var btnEdit = new System.Windows.Controls.Button
                {
                    Content = "⚙ Edit",
                    Height = 24,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(14, 116, 144)),
                    Foreground = System.Windows.Media.Brushes.White,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                System.Windows.Controls.Grid.SetColumn(btnRun, 0);
                System.Windows.Controls.Grid.SetColumn(btnReset, 2);
                System.Windows.Controls.Grid.SetColumn(btnEdit, 4);
                btnRow.Children.Add(btnRun);
                btnRow.Children.Add(btnReset);
                btnRow.Children.Add(btnEdit);
                stack.Children.Add(btnRow);

                slate.OnUyvy1080Frame += (uyvy) =>
                {
                    lock (extra.Uyvy1080)
                        Buffer.BlockCopy(uyvy, 0, extra.Uyvy1080, 0, Math.Min(uyvy.Length, extra.Uyvy1080.Length));
                    extra.HasFrame = true;
                    if (_activeSourceType == 10 && _activeExtraSource == extra)
                    {
                        lock (_pgmLock)
                        {
                            LatestExtraSourceUyvy ??= new byte[1920 * 1080 * 2];
                            Buffer.BlockCopy(uyvy, 0, LatestExtraSourceUyvy, 0, Math.Min(uyvy.Length, LatestExtraSourceUyvy.Length));
                        }
                    }
                };
                slate.OnPreviewBufferUpdated += (prev) =>
                {
                    Buffer.BlockCopy(prev, 0, extra.Preview480, 0, Math.Min(prev.Length, extra.Preview480.Length));
                    Dispatcher.BeginInvoke(() =>
                    {
                        try
                        {
                            extra.PreviewBitmap.WritePixels(new Int32Rect(0, 0, 480, 270), ColorGradeEngine.ApplyToBgra480OrOriginal(extra.Config.Name, prev), 480 * 4, 0);
                        }
                        catch { }
                    });
                };
                slate.OnStatusChanged += (st) =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        statusTxt.Text = st;
                        btnRun.Content = slate.IsRunning ? "⏸" : "▶";
                    });
                };
                slate.OnCountdownReachedZero += (targetName) =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_activeSourceType == 10 && _activeExtraSource == extra)
                        {
                            SwitchToSourceByDisplayName(targetName);
                            Log($"[Countdown] Reached 00:00 — auto-switched to {targetName}");
                        }
                    });
                };

                btnRun.Click += (_, __) => slate.ToggleRun();
                btnReset.Click += (_, __) => slate.Reset();
                btnEdit.Click += (_, __) =>
                {
                    var dlg = new CountdownSlateEditorWindow(cfg, slate, BuildCompositeSourceList(), SaveCurrentSettings) { Owner = this };
                    dlg.ShowDialog();
                };

                slate.Configure(cfg.CountdownHeading, cfg.CountdownSubtitle, cfg.CountdownUseClock, cfg.CountdownTargetClock,
                    cfg.CountdownDurationSec, cfg.ColorHex, cfg.CountdownAccentHex, cfg.CountdownLogoPath, cfg.CountdownAutoTakeSource, true);
            }

            // Cut / Switch button
            var btnCut = new System.Windows.Controls.Button
            {
                Content = cfg.Name.ToUpperInvariant(),
                Height = 28,
                FontWeight = FontWeights.Bold,
                FontSize = 11,
                Cursor = System.Windows.Input.Cursors.Hand,
                Focusable = false,
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(42, 47, 61)),
                Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(220, 224, 232)),
                BorderThickness = new Thickness(1)
            };
            btnCut.Click += (_, __) => ActivateExtraSource(extra);
            extra.CutButton = btnCut;
            stack.Children.Add(btnCut);

            tile.Tag = cfg.Id;
            tile.Child = stack;
            extra.TileBorder = tile;
            SwitcherPanel.Children.Add(tile);
            UpdateProgramSourceFlags();
            UpdateSourceNumbers();
            return extra;
        }

        private System.Windows.Controls.Primitives.ToggleButton CreatePflToggleButton(string channelKey, double height = 24)
        {
            var tb = new System.Windows.Controls.Primitives.ToggleButton
            {
                Content = "PFL",
                Tag = channelKey,
                Width = 42,
                Height = height,
                IsChecked = ActivePflChannels.ContainsKey(channelKey),
                ToolTip = "Pre-Fader Listen (Monitor locally without affecting PGM)"
            };
            if (TryFindResource("PflToggleStyle") is Style pflStyle)
                tb.Style = pflStyle;
            tb.Checked += BtnPfl_Changed;
            tb.Unchecked += BtnPfl_Changed;
            return tb;
        }

        private System.Windows.Controls.Grid WrapAudioWithPfl(System.Windows.Controls.ComboBox cmbAudio, string channelKey, double height = 24, Thickness? margin = null)
        {
            var row = new System.Windows.Controls.Grid { Margin = margin ?? new Thickness(0) };
            row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(4) });
            row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
            System.Windows.Controls.Grid.SetColumn(cmbAudio, 0);
            var btnPfl = CreatePflToggleButton(channelKey, height);
            System.Windows.Controls.Grid.SetColumn(btnPfl, 2);
            row.Children.Add(cmbAudio);
            row.Children.Add(btnPfl);
            return row;
        }

        private void RemoveDynamicExtraSource(DynamicExtraSource extra)
        {
            SetChannelPfl(extra.Config.Id, false);
            if (_activeSourceType == 10 && _activeExtraSource == extra)
            {
                _activeExtraSource = null;
                BtnColorBars_Click(null, null);
            }
            if (_pvwSourceType == 10 && _pvwExtraSource == extra)
            {
                _pvwExtraSource = null;
                _pvwSourceType = -1;
                if (PreviewPvw != null) PreviewPvw.Source = null;
            }
            lock (_extraSourcesLock) _extraSources.Remove(extra);
            SwitcherPanel.Children.Remove(extra.TileBorder);
            UpdateSourceNumbers();
            try { extra.MediaSeekTimer?.Stop(); } catch { }
            try { extra.HtmlSource?.Dispose(); } catch { }
            try { extra.CallReturnPub?.Dispose(); } catch { }
            try { extra.YtSource?.Dispose(); } catch { }
            try { extra.SrtSrc?.Dispose(); } catch { }
            try { extra.NdiSrc?.Dispose(); } catch { }
            try { extra.Spout2Src?.Dispose(); } catch { }
            try { extra.OmtSrc?.Dispose(); } catch { }
            try { extra.FrameServerSrc?.Dispose(); } catch { }
            try { extra.VirtualCamSrc?.Dispose(); } catch { }
            try { extra.WindowCaptureSrc?.Dispose(); } catch { }
            try { extra.ScreenRegionSrc?.Dispose(); } catch { }
            try { extra.SlideDeckWindow?.Close(); } catch { }
            try { extra.SlideDeckSrc?.Dispose(); } catch { }
            try { extra.CountdownSrc?.Dispose(); } catch { }
            try { extra.MediaSrc?.Dispose(); } catch { }
            SyncCompositeSourceFlags();

            UpdatePgmActiveSourceLabel();
            SaveCurrentSettings();
        }

        private void DisposeExtraSources()
        {
            foreach (var extra in GetExtraSourcesSnapshot())
            {
                try { extra.MediaSeekTimer?.Stop(); } catch { }
                try { extra.HtmlSource?.Dispose(); } catch { }
                try { extra.CallReturnPub?.Dispose(); } catch { }
                try { extra.YtSource?.Dispose(); } catch { }
            try { extra.SrtSrc?.Dispose(); } catch { }
                try { extra.NdiSrc?.Dispose(); } catch { }
            try { extra.Spout2Src?.Dispose(); } catch { }
            try { extra.OmtSrc?.Dispose(); } catch { }
            try { extra.FrameServerSrc?.Dispose(); } catch { }
                try { extra.VirtualCamSrc?.Dispose(); } catch { }
            try { extra.WindowCaptureSrc?.Dispose(); } catch { }
            try { extra.ScreenRegionSrc?.Dispose(); } catch { }
            try { extra.SlideDeckWindow?.Close(); } catch { }
            try { extra.SlideDeckSrc?.Dispose(); } catch { }
            try { extra.CountdownSrc?.Dispose(); } catch { }
                try { extra.MediaSrc?.Dispose(); } catch { }
            }
            CallReturnBridge.Shutdown();
        }

        private void BtnMedia_Click(object sender, RoutedEventArgs e)
        {
            if (_mediaSource == null || !_mediaSource.HasActiveMedia)
            {
                WarnSourceUnavailable("Local Video", "No media loaded");
                return;
            }
            if (HandlePvwCueIfEnabled(3, "Local Video")) return;
            if (_activeSourceType != 3) BeginMixIfEnabled();
            _activeSourceType = 3; ActiveSourceType = 3; ActiveInputName = "Media"; Log("Switched to Local Video");
            _activeScreen = null; _activeWebcam = null; _activeInput = null;
            UpdateProgramSourceFlags();
        }
        private void PreviewMedia_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => BtnMedia_Click(null, null);

        private void BtnYouTube_Click(object sender, RoutedEventArgs e)
        {
            if (_youtubeSource == null || !_youtubeSource.IsStreaming)
            {
                WarnSourceUnavailable("YouTube Live", "Not streaming");
                return;
            }
            if (HandlePvwCueIfEnabled(6, "YouTube Live")) return;
            if (_activeSourceType != 6) BeginMixIfEnabled();
            _activeSourceType = 6; ActiveSourceType = 6; ActiveInputName = "YouTube"; Log("Switched to YouTube Live");
            _activeScreen = null; _activeWebcam = null; _activeInput = null;
            UpdateProgramSourceFlags();

            if (_youtubeSource != null)
            {
                var preview = _youtubeSource.GetLatestPreviewPixels();
                if (preview != null && _bmpOutput != null)
                {
                    WritePgmPreviewFrame(preview);
                }
                var pgm = _youtubeSource.GetLatestPgmPixels();
                if (pgm != null)
                {
                    lock (_pgmLock)
                    {
                        if (_latestPgmFrame == null || _latestPgmFrame.Length != 1920 * 1080 * 4)
                            _latestPgmFrame = new byte[1920 * 1080 * 4];
                        Array.Copy(pgm, _latestPgmFrame, _latestPgmFrame.Length);
                    }
                }
            }
        }
        private void PreviewYouTube_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => BtnYouTube_Click(null, null);

        private void BtnSrtSource_Click(object sender, RoutedEventArgs e)
        {
            if (_srtSource == null || !_srtSource.IsStreaming)
            {
                WarnSourceUnavailable("SRT Source", "Not connected");
                return;
            }
            if (HandlePvwCueIfEnabled(11, "SRT Input")) return;
            if (_activeSourceType != 11) BeginMixIfEnabled();
            _activeSourceType = 11; ActiveSourceType = 11; ActiveInputName = "SRT"; Log("Switched to SRT Input");
            _activeScreen = null; _activeWebcam = null; _activeInput = null;
            UpdateProgramSourceFlags();

            if (_srtSource != null)
            {
                var preview = _srtSource.GetLatestPreviewPixels();
                if (preview != null && _bmpOutput != null)
                {
                    WritePgmPreviewFrame(preview);
                }
                var pgm = _srtSource.GetLatestPgmPixels();
                if (pgm != null)
                {
                    lock (_pgmLock)
                    {
                        if (_latestPgmFrame == null || _latestPgmFrame.Length != 1920 * 1080 * 4)
                            _latestPgmFrame = new byte[1920 * 1080 * 4];
                        Array.Copy(pgm, _latestPgmFrame, _latestPgmFrame.Length);
                    }
                }
            }
        }
        private void PreviewSrt_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => BtnSrtSource_Click(null, null);

        // ---------------- NDI Source ----------------
        private void SetupNdiSource()
        {
            _ndiSource.OnLog = Log;
            _ndiSource.OnPreviewBufferUpdated = (buf) => {
                Application.Current.Dispatcher.BeginInvoke(() => {
                    _bmpNdi.WritePixels(new System.Windows.Int32Rect(0, 0, 480, 270), ColorGradeEngine.ApplyToBgra480OrOriginal("NDI", buf), 480 * 4, 0);
                    if (_activeSourceType == 8)
                    {
                        WritePgmPreviewFrame(buf);
                    }
                });
            };
            _ndiSource.OnAudioLevelArrived = (l, r) => {
                Application.Current.Dispatcher.BeginInvoke(() => {
                    double nL = l * _ndiSource.AudioLevel;
                    double nR = r * _ndiSource.AudioLevel;
                    AudioBarNdiL.Value = nL; AudioBarNdiR.Value = nR;
                    if (_activeSourceType == 8)
                    {
                        AudioOutputL.Value = nL * PgmAudioLevel;
                        AudioOutputR.Value = nR * PgmAudioLevel;
                    }
                });
            };
            _ndiSource.OnStatusChanged = (status, isLive, isError) => {
                Application.Current.Dispatcher.BeginInvoke(() => {
                    TxtNdiStatus.Text = status;
                    if (isError)
                    {
                        TxtNdiStatus.Foreground = System.Windows.Media.Brushes.IndianRed;
                        TxtNdiStatusIcon.Foreground = System.Windows.Media.Brushes.IndianRed;
                        PnlNdiStatusOverlay.Visibility = Visibility.Visible;
                        BtnConnectNdi.IsEnabled = true;
                        BtnDisconnectNdi.IsEnabled = false;
                    }
                    else if (isLive)
                    {
                        TxtNdiStatus.Foreground = System.Windows.Media.Brushes.LimeGreen;
                        TxtNdiStatusIcon.Foreground = System.Windows.Media.Brushes.LimeGreen;
                        PnlNdiStatusOverlay.Visibility = Visibility.Collapsed;
                        BtnConnectNdi.IsEnabled = false;
                        BtnDisconnectNdi.IsEnabled = true;
                    }
                    else
                    {
                        TxtNdiStatus.Foreground = (System.Windows.Media.Brush)FindResource("TextDim");
                        TxtNdiStatusIcon.Foreground = System.Windows.Media.Brushes.MediumOrchid;
                        PnlNdiStatusOverlay.Visibility = Visibility.Visible;
                        // "Connecting..." / "No signal" keep Stop available; OFFLINE re-enables Connect
                        bool offline = status == "OFFLINE";
                        BtnConnectNdi.IsEnabled = offline;
                        BtnDisconnectNdi.IsEnabled = !offline;
                    }
                });
            };
        }

        private void BtnNdiSource_Click(object sender, RoutedEventArgs e)
        {
            if (_ndiSource == null || !_ndiSource.IsStreaming)
            {
                WarnSourceUnavailable("NDI Source", "Not connected");
                _ = AutoConnectNdiAsync();
                return;
            }
            if (HandlePvwCueIfEnabled(8, "NDI Source")) return;
            if (_activeSourceType != 8) BeginMixIfEnabled();
            _activeSourceType = 8; ActiveSourceType = 8; ActiveInputName = "NDI"; Log("Switched to NDI Source");
            _activeScreen = null; _activeWebcam = null; _activeInput = null;
            UpdateProgramSourceFlags();
            _ = AutoConnectNdiAsync();
        }

        private int _preReplaySourceType = 0;
        private string _preReplayInputName = "";
        private DeckLinkDevice? _preReplayInput;
        private ScreenInputViewModel? _preReplayScreen;
        private WebcamInputViewModel? _preReplayWebcam;
        private DynamicExtraSource? _preReplayExtra;
        private string? _preReplayCompositeSceneId;

        internal void ActivateReplayOnPgm()
        {
            if (_activeSourceType != 12)
            {
                _preReplaySourceType = _activeSourceType;
                _preReplayInputName = ActiveInputName;
                _preReplayInput = _activeInput;
                _preReplayScreen = _activeScreen;
                _preReplayWebcam = _activeWebcam;
                _preReplayExtra = _activeExtraSource;
                _preReplayCompositeSceneId = _activeCompositeSceneId;
                BeginMixIfEnabled();
            }
            _activeSourceType = 12;
            ActiveSourceType = 12;
            ActiveInputName = "Instant Replay";
            _activeScreen = null;
            _activeWebcam = null;
            _activeInput = null;
            UpdateProgramSourceFlags();
            UpdatePgmActiveSourceLabel();
            UpdatePgmPreviewSynthetic();
            Log($"[Replay] Returned to live source: {_preReplayInputName} (type={_preReplaySourceType})");
        }

        internal void RestorePreReplaySource()
        {
            if (_activeSourceType != 12) return;
            BeginMixIfEnabled();
            _activeSourceType = _preReplaySourceType;
            ActiveSourceType = _preReplaySourceType;
            ActiveInputName = _preReplayInputName;
            _activeInput = _preReplayInput;
            _activeScreen = _preReplayScreen;
            _activeWebcam = _preReplayWebcam;
            _activeExtraSource = _preReplayExtra;
            _activeCompositeSceneId = _preReplayCompositeSceneId;
            UpdateProgramSourceFlags();
            UpdatePgmActiveSourceLabel();
            UpdatePgmPreviewSynthetic();
            Log($"[Replay] Returned to live source: {_preReplayInputName} (type={_preReplaySourceType})");
        }

        // Scans for sources if needed and connects to the selected / last used one.
        private async Task AutoConnectNdiAsync()
        {
            try
            {
                if (_ndiSource.IsStreaming) return;
                if (CmbNdiSources.Items.Count == 0) await RefreshNdiSourcesAsync();
                if (!_ndiSource.IsStreaming && CmbNdiSources.SelectedItem is NdiSourceInfo)
                    BtnConnectNdi_Click(null, null);
            }
            catch (Exception ex) { Log("NDI auto-connect error: " + ex.Message); }
        }
        private void PreviewNdi_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => BtnNdiSource_Click(null, null);

        private async void BtnRefreshNdi_Click(object sender, RoutedEventArgs e)
        {
            try { await RefreshNdiSourcesAsync(); }
            catch (Exception ex) { Log("NDI refresh click error: " + ex.Message); }
        }

        private async Task RefreshNdiSourcesAsync()
        {
            string? previous = (CmbNdiSources.SelectedItem as NdiSourceInfo)?.Name ?? _pendingNdiSourceName;
            BtnRefreshNdi.IsEnabled = false;
            TxtNdiStatus.Text = "Searching...";
            try
            {
                var sources = await Task.Run(() => NdiSource.FindSources(2000, Log));

                CmbNdiSources.ItemsSource = sources;
                CmbNdiSources.DisplayMemberPath = "Name";
                var match = sources.FirstOrDefault(s => s.Name == previous);
                CmbNdiSources.SelectedItem = match ?? (sources.Count > 0 ? sources[0] : null);
                Log($"NDI: found {sources.Count} source(s)");
                if (!_ndiSource.IsStreaming) TxtNdiStatus.Text = sources.Count > 0 ? "OFFLINE" : "No sources";
            }
            catch (Exception ex)
            {
                Log("NDI refresh error: " + ex.Message);
            }
            finally
            {
                BtnRefreshNdi.IsEnabled = true;
            }
        }

        private string? _pendingNdiSourceName;

        private void BtnConnectNdi_Click(object sender, RoutedEventArgs e)
        {
            if (CmbNdiSources.SelectedItem is not NdiSourceInfo info)
            {
                TxtNdiStatus.Text = "Select a source";
                return;
            }
            _pendingNdiSourceName = info.Name;
            BtnConnectNdi.IsEnabled = false;
            BtnDisconnectNdi.IsEnabled = true;
            _ndiSource.Start(info);
            SaveCurrentSettings();
        }

        private void BtnDisconnectNdi_Click(object sender, RoutedEventArgs e)
        {
            _ndiSource.Stop();
            BtnConnectNdi.IsEnabled = true;
            BtnDisconnectNdi.IsEnabled = false;
        }

        private void SetupSpout2Source()
        {
            _spout2Source.OnLog = Log;
            _spout2Source.OnPreviewBufferUpdated = buf =>
            {
                Application.Current.Dispatcher.BeginInvoke(() =>
                {
                    _bmpSpout2?.WritePixels(new System.Windows.Int32Rect(0, 0, 480, 270), ColorGradeEngine.ApplyToBgra480OrOriginal("Spout2", buf), 480 * 4, 0);
                    if (_activeSourceType == 13)
                        WritePgmPreviewFrame(buf);
                });
            };
            _spout2Source.OnUyvy1080Updated = uyvy =>
            {
                lock (_pgmLock)
                {
                    if (LatestSpout2Uyvy == null || LatestSpout2Uyvy.Length != 1920 * 1080 * 2)
                        LatestSpout2Uyvy = new byte[1920 * 1080 * 2];
                    Buffer.BlockCopy(uyvy, 0, LatestSpout2Uyvy, 0, LatestSpout2Uyvy.Length);
                }
            };
            _spout2Source.OnStatusChanged = (status, isLive, isError) =>
            {
                Application.Current.Dispatcher.BeginInvoke(() =>
                {
                    TxtSpout2Status.Text = status;
                    if (isError)
                    {
                        TxtSpout2Status.Foreground = System.Windows.Media.Brushes.IndianRed;
                        TxtSpout2StatusIcon.Foreground = System.Windows.Media.Brushes.IndianRed;
                        PnlSpout2StatusOverlay.Visibility = Visibility.Visible;
                    }
                    else if (isLive)
                    {
                        TxtSpout2Status.Foreground = System.Windows.Media.Brushes.LimeGreen;
                        TxtSpout2StatusIcon.Foreground = System.Windows.Media.Brushes.LimeGreen;
                        PnlSpout2StatusOverlay.Visibility = Visibility.Collapsed;
                        BtnConnectSpout2.IsEnabled = false;
                        BtnDisconnectSpout2.IsEnabled = true;
                    }
                    else
                    {
                        TxtSpout2Status.Foreground = (System.Windows.Media.Brush)FindResource("TextDim");
                        TxtSpout2StatusIcon.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x26, 0xc6, 0xda));
                        PnlSpout2StatusOverlay.Visibility = Visibility.Visible;
                        if (!_spout2Source.IsRunning)
                        {
                            BtnConnectSpout2.IsEnabled = true;
                            BtnDisconnectSpout2.IsEnabled = false;
                        }
                    }
                });
            };
        }

        private void BtnSpout2Source_Click(object sender, RoutedEventArgs e)
        {
            if (_spout2Source == null || !_spout2Source.IsLive)
            {
                WarnSourceUnavailable("Spout2 Input", "Not connected");
                _ = AutoConnectSpout2Async();
                return;
            }
            if (HandlePvwCueIfEnabled(13, "Spout2 Input")) return;
            if (_activeSourceType != 13) BeginMixIfEnabled();
            _activeSourceType = 13; ActiveSourceType = 13; ActiveInputName = "Spout2"; Log("Switched to Spout2 Input");
            _activeScreen = null; _activeWebcam = null; _activeInput = null;
            UpdateProgramSourceFlags();
        }

        private void PreviewSpout2_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => BtnSpout2Source_Click(null, null);

        private async void BtnRefreshSpout2_Click(object sender, RoutedEventArgs e)
        {
            try { await RefreshSpout2SourcesAsync(); }
            catch (Exception ex) { Log("[Spout2 Input] Refresh click error: " + ex.Message); }
        }

        private async Task RefreshSpout2SourcesAsync()
        {
            string? previous = CmbSpout2Sources?.SelectedItem as string;
            if (BtnRefreshSpout2 != null) BtnRefreshSpout2.IsEnabled = false;
            try
            {
                var senders = await Task.Run(() => Spout2Source.GetAvailableSenders());
                CmbSpout2Sources.ItemsSource = senders;
                var match = senders.FirstOrDefault(s => string.Equals(s, previous, StringComparison.OrdinalIgnoreCase));
                CmbSpout2Sources.SelectedItem = match ?? (senders.Count > 0 ? senders[0] : null);
                Log($"[Spout2 Input] Found {senders.Count} sender(s)");
                if (!_spout2Source.IsRunning)
                    TxtSpout2Status.Text = senders.Count > 0 ? "OFFLINE" : "No senders";
            }
            catch (Exception ex)
            {
                Log($"[Spout2 Input] Refresh error: {ex.Message}");
            }
            finally
            {
                if (BtnRefreshSpout2 != null) BtnRefreshSpout2.IsEnabled = true;
            }
        }

        private async Task AutoConnectSpout2Async()
        {
            try
            {
                if (_spout2Source.IsRunning) return;
                if (CmbSpout2Sources.Items.Count == 0) await RefreshSpout2SourcesAsync();
                if (!_spout2Source.IsRunning && CmbSpout2Sources.SelectedItem is string)
                    BtnConnectSpout2_Click(null, null);
            }
            catch (Exception ex) { Log("[Spout2 Input] Auto-connect error: " + ex.Message); }
        }

        private void BtnConnectSpout2_Click(object sender, RoutedEventArgs e)
        {
            if (CmbSpout2Sources.SelectedItem is not string senderName || string.IsNullOrWhiteSpace(senderName))
            {
                TxtSpout2Status.Text = "Select sender";
                return;
            }
            BtnConnectSpout2.IsEnabled = false;
            BtnDisconnectSpout2.IsEnabled = true;
            _spout2Source.Start(senderName);
        }

        private void BtnDisconnectSpout2_Click(object sender, RoutedEventArgs e)
        {
            _spout2Source.Stop();
            BtnConnectSpout2.IsEnabled = true;
            BtnDisconnectSpout2.IsEnabled = false;
        }

        private void SetupOmtSource()
        {
            _omtSource.OnLog = Log;
            _omtSource.OnPreviewBufferUpdated = buf =>
            {
                Application.Current.Dispatcher.BeginInvoke(() =>
                {
                    _bmpOmt?.WritePixels(new System.Windows.Int32Rect(0, 0, 480, 270), ColorGradeEngine.ApplyToBgra480OrOriginal("OMT", buf), 480 * 4, 0);
                    if (_activeSourceType == 14)
                        WritePgmPreviewFrame(buf);
                });
            };
            _omtSource.OnUyvy1080Updated = uyvy =>
            {
                lock (_pgmLock)
                {
                    if (LatestOmtUyvy == null || LatestOmtUyvy.Length != 1920 * 1080 * 2)
                        LatestOmtUyvy = new byte[1920 * 1080 * 2];
                    Buffer.BlockCopy(uyvy, 0, LatestOmtUyvy, 0, LatestOmtUyvy.Length);
                }
            };
            _omtSource.OnAudioLevelArrived = (l, r) =>
            {
                Application.Current.Dispatcher.BeginInvoke(() =>
                {
                    double omtL = l * OmtAudioLevel;
                    double omtR = r * OmtAudioLevel;
                    AudioBarOmtL.Value = omtL;
                    AudioBarOmtR.Value = omtR;
                    if (_activeSourceType == 14)
                    {
                        AudioOutputL.Value = omtL * PgmAudioLevel;
                        AudioOutputR.Value = omtR * PgmAudioLevel;
                    }
                });
            };
            _omtSource.OnStatusChanged = (status, isLive, isError) =>
            {
                Application.Current.Dispatcher.BeginInvoke(() =>
                {
                    TxtOmtStatus.Text = status;
                    if (isError)
                    {
                        TxtOmtStatus.Foreground = System.Windows.Media.Brushes.IndianRed;
                        TxtOmtStatusIcon.Foreground = System.Windows.Media.Brushes.IndianRed;
                        PnlOmtStatusOverlay.Visibility = Visibility.Visible;
                    }
                    else if (isLive)
                    {
                        TxtOmtStatus.Foreground = System.Windows.Media.Brushes.LimeGreen;
                        TxtOmtStatusIcon.Foreground = System.Windows.Media.Brushes.LimeGreen;
                        PnlOmtStatusOverlay.Visibility = Visibility.Collapsed;
                        BtnConnectOmt.IsEnabled = false;
                        BtnDisconnectOmt.IsEnabled = true;
                    }
                    else
                    {
                        TxtOmtStatus.Foreground = (System.Windows.Media.Brush)FindResource("TextDim");
                        TxtOmtStatusIcon.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xff, 0xa7, 0x26));
                        PnlOmtStatusOverlay.Visibility = Visibility.Visible;
                        if (!_omtSource.IsRunning)
                        {
                            BtnConnectOmt.IsEnabled = true;
                            BtnDisconnectOmt.IsEnabled = false;
                        }
                    }
                });
            };
        }

        private void BtnOmtSource_Click(object sender, RoutedEventArgs e)
        {
            if (_omtSource == null || !_omtSource.IsStreaming)
            {
                WarnSourceUnavailable("OMT Input", "Not connected");
                _ = AutoConnectOmtAsync();
                return;
            }
            if (HandlePvwCueIfEnabled(14, "OMT Input")) return;
            if (_activeSourceType != 14) BeginMixIfEnabled();
            _activeSourceType = 14; ActiveSourceType = 14; ActiveInputName = "OMT"; Log("Switched to OMT Input");
            _activeScreen = null; _activeWebcam = null; _activeInput = null;
            UpdateProgramSourceFlags();
        }

        private void PreviewOmt_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => BtnOmtSource_Click(null, null);

        private async void BtnRefreshOmt_Click(object sender, RoutedEventArgs e)
        {
            try { await RefreshOmtSourcesAsync(); }
            catch (Exception ex) { Log("[OMT Input] Refresh click error: " + ex.Message); }
        }

        private async Task RefreshOmtSourcesAsync()
        {
            string? previous = CmbOmtSources?.SelectedItem as string;
            if (BtnRefreshOmt != null) BtnRefreshOmt.IsEnabled = false;
            try
            {
                var sources = await Task.Run(() => OmtSource.FindSources(Log));
                CmbOmtSources.ItemsSource = sources;
                var match = sources.FirstOrDefault(s => string.Equals(s, previous, StringComparison.OrdinalIgnoreCase));
                CmbOmtSources.SelectedItem = match ?? (sources.Count > 0 ? sources[0] : null);
                Log($"[OMT Input] Found {sources.Count} source(s)");
                if (!_omtSource.IsRunning)
                    TxtOmtStatus.Text = sources.Count > 0 ? "OFFLINE" : "No sources";
            }
            catch (Exception ex)
            {
                Log($"[OMT Input] Refresh error: {ex.Message}");
            }
            finally
            {
                if (BtnRefreshOmt != null) BtnRefreshOmt.IsEnabled = true;
            }
        }

        private async Task AutoConnectOmtAsync()
        {
            try
            {
                if (_omtSource.IsRunning) return;
                if (CmbOmtSources.Items.Count == 0) await RefreshOmtSourcesAsync();
                if (!_omtSource.IsRunning && CmbOmtSources.SelectedItem is string)
                    BtnConnectOmt_Click(null, null);
            }
            catch (Exception ex) { Log("[OMT Input] Auto-connect error: " + ex.Message); }
        }

        private void BtnConnectOmt_Click(object sender, RoutedEventArgs e)
        {
            if (CmbOmtSources.SelectedItem is not string address || string.IsNullOrWhiteSpace(address))
            {
                TxtOmtStatus.Text = "Select source";
                return;
            }
            BtnConnectOmt.IsEnabled = false;
            BtnDisconnectOmt.IsEnabled = true;
            _omtSource.Start(address);
        }

        private void BtnDisconnectOmt_Click(object sender, RoutedEventArgs e)
        {
            _omtSource.Stop();
            BtnConnectOmt.IsEnabled = true;
            BtnDisconnectOmt.IsEnabled = false;
        }

        private void SldOmtAudio_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_omtSource != null) _omtSource.AudioLevel = (float)e.NewValue;
            OmtAudioLevel = (float)e.NewValue;
        }

        private void SldNdiAudio_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_ndiSource != null) _ndiSource.AudioLevel = (float)e.NewValue;
            NdiAudioLevel = (float)e.NewValue;
        }

        private async void BtnConnectYouTube_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_youtubeSource == null)
                {
                    Log("YouTube source is not initialized.");
                    return;
                }
                string url = TxtYouTubeUrl.Text.Trim();
                SaveCurrentSettings();
                BtnConnectYouTube.IsEnabled = false;
                BtnDisconnectYouTube.IsEnabled = true;
                await _youtubeSource.StartAsync(url);
                if (!_youtubeSource.IsStreaming)
                {
                    BtnConnectYouTube.IsEnabled = true;
                    BtnDisconnectYouTube.IsEnabled = false;
                }
            }
            catch (Exception ex)
            {
                BtnConnectYouTube.IsEnabled = true;
                BtnDisconnectYouTube.IsEnabled = false;
                Log($"YouTube connect error: {ex.Message}");
            }
        }

        private void BtnDisconnectYouTube_Click(object sender, RoutedEventArgs e)
        {
            _youtubeSource.Stop();
            BtnConnectYouTube.IsEnabled = true;
            BtnDisconnectYouTube.IsEnabled = false;
        }

        private void SldYouTubeAudio_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_youtubeSource != null) _youtubeSource.AudioLevel = (float)e.NewValue;
            YouTubeAudioLevel = (float)e.NewValue;
        }

        private bool _isUpdatingSrtSourceUrl = false;

        private void UpdateGeneratedSrtSourceUrl()
        {
            if (_isUpdatingSrtSourceUrl || TxtSrtSourceUrl == null || CmbSrtSourceMode == null || TxtSrtSourceHost == null || TxtSrtSourcePort == null || TxtSrtSourceLatency == null)
                return;
            _isUpdatingSrtSourceUrl = true;
            try
            {
                string mode = (CmbSrtSourceMode.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "Caller";
                string host = TxtSrtSourceHost.Text.Trim();
                int port = int.TryParse(TxtSrtSourcePort.Text.Trim(), out int p) && p > 0 ? p : 9000;
                int latency = int.TryParse(TxtSrtSourceLatency.Text.Trim(), out int l) && l >= 0 ? l : 200;
                string streamId = TxtSrtSourceStreamId?.Text?.Trim() ?? "";
                string passphrase = TxtSrtSourcePassphrase?.Text ?? "";
                TxtSrtSourceUrl.Text = SrtSource.BuildSrtUrl(mode, host, port, latency, streamId, passphrase);
            }
            finally { _isUpdatingSrtSourceUrl = false; }
        }

        private void CmbSrtSourceMode_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (CmbSrtSourceMode == null || TxtSrtSourceHost == null || LblSrtSourceHost == null) return;
            string mode = (CmbSrtSourceMode.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "Caller";
            if (mode == "Listener")
            {
                LblSrtSourceHost.Text = "Listen IP (0.0.0.0 for any):";
                if (TxtSrtSourceHost.Text == "127.0.0.1" || string.IsNullOrWhiteSpace(TxtSrtSourceHost.Text))
                    TxtSrtSourceHost.Text = "0.0.0.0";
            }
            else
            {
                LblSrtSourceHost.Text = "Host / IP (Caller Mode):";
                if (TxtSrtSourceHost.Text == "0.0.0.0")
                    TxtSrtSourceHost.Text = "127.0.0.1";
            }
            UpdateGeneratedSrtSourceUrl();
        }

        private void SrtSourceInput_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            UpdateGeneratedSrtSourceUrl();
        }

        private async void BtnConnectSrt_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_srtSource == null)
                {
                    Log("SRT source is not initialized.");
                    return;
                }
                string url = TxtSrtSourceUrl.Text.Trim();
                SaveCurrentSettings();
                BtnConnectSrt.IsEnabled = false;
                BtnDisconnectSrt.IsEnabled = true;
                await _srtSource.StartAsync(url);
            }
            catch (Exception ex)
            {
                BtnConnectSrt.IsEnabled = true;
                BtnDisconnectSrt.IsEnabled = false;
                Log($"SRT source connect error: {ex.Message}");
            }
        }

        private void BtnDisconnectSrt_Click(object sender, RoutedEventArgs e)
        {
            _srtSource.Stop();
            BtnConnectSrt.IsEnabled = true;
            BtnDisconnectSrt.IsEnabled = false;
        }

        private void SldSrtAudio_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_srtSource != null) _srtSource.AudioLevel = (float)e.NewValue;
            SrtAudioLevel = (float)e.NewValue;
        }

        private void BtnHtmlSource_Click(object sender, RoutedEventArgs e)
        {
            if (_htmlSource == null || !_htmlSource.IsRunning)
            {
                WarnSourceUnavailable("HTML / Web", "Not loaded");
                return;
            }
            if (HandlePvwCueIfEnabled(7, "HTML / Web")) return;
            if (_activeSourceType != 7) BeginMixIfEnabled();
            _activeSourceType = 7; ActiveSourceType = 7; ActiveInputName = "HTML"; Log("Switched to HTML / Web Source");
            _activeScreen = null; _activeWebcam = null; _activeInput = null;
            UpdateProgramSourceFlags();

            if (_htmlSource != null)
            {
                var preview = _htmlSource.GetLatestPreviewPixels();
                if (preview != null && _bmpOutput != null)
                {
                    WritePgmPreviewFrame(preview);
                }
                var pgm = _htmlSource.GetLatestPgmPixels();
                if (pgm != null)
                {
                    lock (_pgmLock)
                    {
                        if (_latestPgmFrame == null || _latestPgmFrame.Length != 1920 * 1080 * 4)
                            _latestPgmFrame = new byte[1920 * 1080 * 4];
                        Array.Copy(pgm, _latestPgmFrame, _latestPgmFrame.Length);
                    }
                }
            }
        }
        private void PreviewHtmlSource_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => BtnHtmlSource_Click(null, null);

        private void BtnBrowseHtmlSource_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select Local HTML File",
                Filter = "HTML Files (*.html;*.htm)|*.html;*.htm|All Files (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true)
            {
                TxtHtmlSourceUrl.Text = dlg.FileName;
                SaveCurrentSettings();
            }
        }

        private void TxtHtmlSourceUrl_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                e.Handled = true;
                BtnConnectHtmlSource_Click(sender, e);
            }
        }

        private async void BtnConnectHtmlSource_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_htmlSource == null)
                {
                    Log("HTML source is not initialized.");
                    return;
                }
                string url = TxtHtmlSourceUrl.Text.Trim();
                SaveCurrentSettings();
                BtnDisconnectHtmlSource.IsEnabled = true;
                await _htmlSource.StartAsync(url);
                UpdateHtmlSourceMuteState();
            }
            catch (Exception ex)
            {
                Log($"HTML source connect error: {ex.Message}");
            }
        }

        private void BtnReloadHtmlSource_Click(object sender, RoutedEventArgs e)
        {
            _htmlSource?.Reload();
        }

        private void BtnDisconnectHtmlSource_Click(object sender, RoutedEventArgs e)
        {
            _htmlSource?.Stop();
            BtnConnectHtmlSource.IsEnabled = true;
            BtnDisconnectHtmlSource.IsEnabled = false;
        }

        public void SwitchToScreen(ScreenInputViewModel vm)
        {
            if (HandlePvwCueIfEnabled(4, vm.DisplayName, screen: vm)) return;
            if (_activeSourceType != 4 || _activeScreen != vm) BeginMixIfEnabled();
            _activeSourceType = 4;
            ActiveSourceType = 4;
            _activeScreen = vm;
            _activeWebcam = null;
            _activeInput = null;
            ActiveInputName = vm.DisplayName;
            Log($"Switched to {vm.DisplayName}");
            UpdateProgramSourceFlags();

            if (vm.Context != null && vm.Context.Prev480Buffer != null && _bmpOutput != null)
            {
                WritePgmPreviewFrame(vm.Context.Prev480Buffer);
            }
            if (vm.Context != null && vm.Context.Pgm1080Buffer != null)
            {
                lock (_pgmLock)
                {
                    if (_latestPgmFrame == null || _latestPgmFrame.Length != 1920 * 1080 * 4)
                        _latestPgmFrame = new byte[1920 * 1080 * 4];
                    Array.Copy(vm.Context.Pgm1080Buffer, _latestPgmFrame, _latestPgmFrame.Length);
                }
            }
        }

        public void SwitchToWebcam(WebcamInputViewModel vm)
        {
            if (vm.Source == null || !vm.Source.IsRunning)
            {
                WarnSourceUnavailable(vm.DisplayName, "Webcam not running");
                return;
            }
            if (HandlePvwCueIfEnabled(5, vm.DisplayName, webcam: vm)) return;
            if (_activeSourceType != 5 || _activeWebcam != vm) BeginMixIfEnabled();
            _activeSourceType = 5;
            ActiveSourceType = 5;
            _activeWebcam = vm;
            _activeScreen = null;
            _activeInput = null;
            ActiveInputName = vm.DisplayName;
            Log($"Switched to {vm.DisplayName}");
            UpdateProgramSourceFlags();

            if (vm.Source != null)
            {
                var preview = vm.Source.GetLatestPreviewPixels();
                if (preview != null && _bmpOutput != null)
                {
                    WritePgmPreviewFrame(preview);
                }
                var pgm = vm.Source.GetLatestPgmPixels();
                if (pgm != null)
                {
                    lock (_pgmLock)
                    {
                        if (_latestPgmFrame == null || _latestPgmFrame.Length != 1920 * 1080 * 4)
                            _latestPgmFrame = new byte[1920 * 1080 * 4];
                        Array.Copy(pgm, _latestPgmFrame, _latestPgmFrame.Length);
                    }
                }
            }
        }

        private string? FindWebcamAudioDevice(string webcamName, System.Collections.Generic.List<MicDeviceInfo>? availableMics = null, System.Collections.Generic.HashSet<string>? excludeDeviceIds = null)
        {
            try
            {
                var mics = (availableMics ?? LocalAudioInput.GetDevices())
                    .Where(d => d.DeviceNumber >= 0 &&
                                !string.IsNullOrEmpty(d.Name) &&
                                (excludeDeviceIds == null || !excludeDeviceIds.Contains(d.DeviceId)))
                    .ToList();

                // 1. Direct name substring match
                MicDeviceInfo? bestMatch = mics.FirstOrDefault(d =>
                    d.Name.IndexOf(webcamName, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    webcamName.IndexOf(d.Name, StringComparison.OrdinalIgnoreCase) >= 0);

                // 2. USB HDMI Capture Cards ("USB Video") -> "USB Digital Audio" / "Digital Audio Interface" / "HDMI"
                if (bestMatch == null &&
                    (webcamName.IndexOf("USB Video", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     webcamName.IndexOf("Capture", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     webcamName.IndexOf("HDMI", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    bestMatch = mics.FirstOrDefault(d =>
                        d.Name.IndexOf("Digital Audio", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        d.Name.IndexOf("HDMI", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        d.Name.IndexOf("Capture", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        d.Name.IndexOf("USB Audio", StringComparison.OrdinalIgnoreCase) >= 0);
                }

                // 3. USB2.0 webcams -> "USB2.0" mic
                if (bestMatch == null && webcamName.IndexOf("USB2.0", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    bestMatch = mics.FirstOrDefault(d =>
                        d.Name.IndexOf("USB2.0", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        d.Name.IndexOf("USB 2.0", StringComparison.OrdinalIgnoreCase) >= 0);
                }

                // 4. Distinctive token match
                if (bestMatch == null)
                {
                    string[] tokens = webcamName.Split(new[] { ' ', '_', '-' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (var token in tokens)
                    {
                        if (token.Length >= 3 &&
                            !token.Equals("camera", StringComparison.OrdinalIgnoreCase) &&
                            !token.Equals("video", StringComparison.OrdinalIgnoreCase) &&
                            !token.Equals("usb", StringComparison.OrdinalIgnoreCase) &&
                            !token.Equals("usb2.0", StringComparison.OrdinalIgnoreCase) &&
                            !token.Equals("audio", StringComparison.OrdinalIgnoreCase) &&
                            !token.Equals("device", StringComparison.OrdinalIgnoreCase) &&
                            !token.Equals("webcam", StringComparison.OrdinalIgnoreCase))
                        {
                            bestMatch = mics.FirstOrDefault(d => d.Name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0);
                            if (bestMatch != null) break;
                        }
                    }
                }

                if (bestMatch != null)
                {
                    Log($"[Webcam] Linked audio device {bestMatch.Name} to {webcamName}");
                    return bestMatch.DeviceId;
                }
                else
                {
                    Log($"[Webcam] No matching microphone found for {webcamName} (pick manually in webcam tile dropdown)");
                    return null;
                }
            }
            catch (Exception ex)
            {
                Log($"[Webcam] Audio link error: {ex.Message}");
                return null;
            }
        }

        private string _lastMediaFile = "";
        private readonly System.Collections.Generic.List<string> _mediaPlaylist = new();
        private int _mediaPlaylistIndex = 0;
        private bool _mediaPlaylistAutoAdvance = true;
        private MediaPlaylistWindow? _mediaPlaylistWindow;

        private bool ShouldLoopSingleClip() =>
            (ChkLoopMedia?.IsChecked == true) && _mediaPlaylist.Count <= 1;

        private void UpdateMediaPlaylistUi()
        {
            if (BtnMediaPlaylist != null)
                BtnMediaPlaylist.Content = $"Playlist ({_mediaPlaylist.Count})";

            if (BdrMediaClipLabel != null && TxtMediaClipLabel != null)
            {
                if (_mediaPlaylist.Count > 1 && _mediaPlaylistIndex >= 0 && _mediaPlaylistIndex < _mediaPlaylist.Count)
                {
                    TxtMediaClipLabel.Text = $"{_mediaPlaylistIndex + 1}/{_mediaPlaylist.Count}";
                    BdrMediaClipLabel.Visibility = Visibility.Visible;
                }
                else
                {
                    BdrMediaClipLabel.Visibility = Visibility.Collapsed;
                }
            }
            _mediaPlaylistWindow?.RefreshList();
        }

        private void PlayOrCuePlaylistIndex(int index, bool play)
        {
            if (_mediaPlaylist.Count == 0 || index < 0 || index >= _mediaPlaylist.Count) return;
            _mediaPlaylistIndex = index;
            _lastMediaFile = _mediaPlaylist[index];
            if (_mediaSource != null)
            {
                if (play)
                {
                    _isMediaPaused = false;
                    UpdateMediaPauseButton();
                    _mediaSource.Play(_lastMediaFile, ShouldLoopSingleClip());
                }
                else
                {
                    _isMediaPaused = true;
                    UpdateMediaPauseButton();
                    _mediaSource.Cue(_lastMediaFile, ShouldLoopSingleClip());
                }
            }
            UpdateMediaPlaylistUi();
            SaveCurrentSettings();
        }

        internal void HandleMediaEnded()
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_mediaPlaylist.Count <= 1 || !_mediaPlaylistAutoAdvance)
                {
                    UpdateMediaPauseButton();
                    return;
                }

                int next = _mediaPlaylistIndex + 1;
                if (next >= _mediaPlaylist.Count)
                {
                    if (ChkLoopMedia?.IsChecked == true)
                        next = 0;
                    else
                    {
                        _isMediaPaused = true;
                        UpdateMediaPauseButton();
                        return;
                    }
                }
                PlayOrCuePlaylistIndex(next, true);
            });
        }

        private void BtnMediaPlaylist_Click(object sender, RoutedEventArgs e)
        {
            if (_mediaPlaylistWindow != null && _mediaPlaylistWindow.IsVisible)
            {
                BringWindowToFront(_mediaPlaylistWindow);
                return;
            }
            _mediaPlaylistWindow = new MediaPlaylistWindow(
                this,
                _mediaPlaylist,
                () => _mediaPlaylistIndex,
                PlayOrCuePlaylistIndex,
                () => _mediaPlaylistAutoAdvance,
                v => { _mediaPlaylistAutoAdvance = v; SaveCurrentSettings(); },
                () => { UpdateMediaPlaylistUi(); SaveCurrentSettings(); });
            _mediaPlaylistWindow.Closed += (_, _) => _mediaPlaylistWindow = null;
            _mediaPlaylistWindow.Show();
        }

        private void BtnMediaPrev_Click(object sender, RoutedEventArgs e)
        {
            if (_mediaPlaylist.Count == 0) return;
            int prev = _mediaPlaylistIndex - 1;
            if (prev < 0) prev = _mediaPlaylist.Count - 1;
            PlayOrCuePlaylistIndex(prev, !_isMediaPaused);
        }

        private void BtnMediaNext_Click(object sender, RoutedEventArgs e)
        {
            if (_mediaPlaylist.Count == 0) return;
            int next = (_mediaPlaylistIndex + 1) % _mediaPlaylist.Count;
            PlayOrCuePlaylistIndex(next, !_isMediaPaused);
        }

        private bool _isMediaPaused = false;

        private void UpdateMediaPauseButton()
        {
            if (BtnPauseMedia == null) return;
            BtnPauseMedia.Content = _isMediaPaused ? "Resume" : "Pause";
            if (_isMediaPaused)
            {
                BtnPauseMedia.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(46, 125, 50));
                BtnPauseMedia.Foreground = System.Windows.Media.Brushes.White;
            }
            else
            {
                BtnPauseMedia.SetResourceReference(Button.BackgroundProperty, "ButtonAltBg");
                BtnPauseMedia.SetResourceReference(Button.ForegroundProperty, "TextPrimary");
            }
        }

        private void BtnSelectMedia_Click(object sender, RoutedEventArgs e)
        {
            Microsoft.Win32.OpenFileDialog dlg = new Microsoft.Win32.OpenFileDialog();
            dlg.Filter = "All Files (*.*)|*.*|Video and Image Files|*.mp4;*.mkv;*.avi;*.mov;*.wmv;*.flv;*.webm;*.ts;*.mxf;*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.gif";
            if (dlg.ShowDialog() == true)
            {
                if (_mediaSource != null)
                {
                    _lastMediaFile = dlg.FileName;
                    if (_mediaPlaylist.Count == 0)
                    {
                        _mediaPlaylist.Add(dlg.FileName);
                        _mediaPlaylistIndex = 0;
                    }
                    else if (_mediaPlaylistIndex >= 0 && _mediaPlaylistIndex < _mediaPlaylist.Count)
                    {
                        _mediaPlaylist[_mediaPlaylistIndex] = dlg.FileName;
                    }
                    _isMediaPaused = false;
                    UpdateMediaPauseButton();
                    _mediaSource.Play(dlg.FileName, ShouldLoopSingleClip());
                    UpdateMediaPlaylistUi();
                    SaveCurrentSettings();
                }
                else
                {
                    System.Windows.MessageBox.Show("Media source is not initialized. Please check logs.");
                }
            }
        }

        private void BtnCueMedia_Click(object sender, RoutedEventArgs e)
        {
            if (_mediaSource != null && !string.IsNullOrEmpty(_lastMediaFile))
            {
                _isMediaPaused = true;
                UpdateMediaPauseButton();
                _mediaSource.Cue(_lastMediaFile, ShouldLoopSingleClip());
            }
            else
            {
                System.Windows.MessageBox.Show("No media file selected. Please select a file first.");
            }
        }

        private void BtnPauseMedia_Click(object sender, RoutedEventArgs e)
        {
            if (!_isMediaPaused)
            {
                _mediaSource?.Pause();
                _isMediaPaused = true;
            }
            else
            {
                _mediaSource?.Resume();
                _isMediaPaused = false;
            }
            UpdateMediaPauseButton();
        }

        private void BtnStopMedia_Click(object sender, RoutedEventArgs e)
        {
            _isMediaPaused = false;
            UpdateMediaPauseButton();
            _mediaSource?.Stop();
        }

        private void SeekTimer_Tick(object sender, EventArgs e)
        {
            try
            {
                if (_cpuCounter != null)
                {
                    float cpu = _cpuCounter.NextValue();
                    int cpuInt = (int)Math.Round(cpu);
                    TxtCpuUsage.Text = $"{cpuInt}%";

                    // Color grading: Good (Green < 60%), Warning (Yellow 60% - 84%), Danger (Red >= 85%)
                    if (cpuInt < 60)
                    {
                        TxtCpuUsage.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x00, 0xe6, 0x76)); // Vibrant Green
                    }
                    else if (cpuInt < 85)
                    {
                        TxtCpuUsage.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xff, 0xd6, 0x00)); // Vivid Yellow/Amber
                    }
                    else
                    {
                        TxtCpuUsage.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xff, 0x17, 0x44)); // Bright Red
                    }
                }
            }
            catch { }
            
            if (_mediaSource != null && !_isDraggingSeek)
            {
                float pos = _mediaSource.Position;
                if (pos >= 0 && pos <= 1)
                {
                    SldMediaSeek.Value = pos;
                }
            }

            if (BdrMediaRemaining != null && TxtMediaRemaining != null)
            {
                if (_mediaSource != null && _mediaSource.HasActiveMedia && _mediaSource.Length > 0)
                {
                    long remMs = Math.Max(0, _mediaSource.Length - Math.Max(0, _mediaSource.Time));
                    var ts = TimeSpan.FromMilliseconds(remMs);
                    TxtMediaRemaining.Text = ts.TotalHours >= 1
                        ? $"-{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                        : $"-{ts.Minutes:D2}:{ts.Seconds:D2}";
                    TxtMediaRemaining.Foreground = new System.Windows.Media.SolidColorBrush(
                        remMs <= 5000 ? System.Windows.Media.Color.FromRgb(0xef, 0x44, 0x44)
                        : remMs <= 10000 ? System.Windows.Media.Color.FromRgb(0xfa, 0xcc, 0x15)
                        : System.Windows.Media.Color.FromRgb(0xe2, 0xe8, 0xf0));
                    BdrMediaRemaining.Visibility = Visibility.Visible;
                }
                else
                {
                    BdrMediaRemaining.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void SldMediaSeek_DragStarted(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e)
        {
            _isDraggingSeek = true;
        }

        private void SldMediaSeek_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
        {
            _isDraggingSeek = false;
            if (_mediaSource != null)
            {
                _mediaSource.Position = (float)SldMediaSeek.Value;
            }
        }

        private void SldMediaSeek_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isDraggingSeek && _mediaSource != null)
            {
                _mediaSource.Position = (float)e.NewValue;
            }
        }

        public static byte MatteR = 0;
        public static byte MatteG = 0;
        public static byte MatteB = 255;
        public static byte MatteY = 41;
        public static byte MatteU = 212;
        public static byte MatteV = 114;

        #region Source Tile Drag & Drop and Reordering

        private DependencyObject? GetParentSafe(DependencyObject obj)
        {
            if (obj is System.Windows.Media.Visual || obj is System.Windows.Media.Media3D.Visual3D)
            {
                return System.Windows.Media.VisualTreeHelper.GetParent(obj);
            }
            return System.Windows.LogicalTreeHelper.GetParent(obj);
        }

        private bool IsInteractiveElement(DependencyObject? obj)
        {
            while (obj != null && obj != SwitcherPanel && obj != SwitcherScrollViewer)
            {
                if (obj is System.Windows.Controls.Primitives.Thumb ||
                    obj is System.Windows.Controls.Primitives.Track ||
                    obj is System.Windows.Controls.Primitives.RepeatButton ||
                    obj is System.Windows.Controls.Slider ||
                    obj is System.Windows.Controls.Primitives.ScrollBar ||
                    obj is System.Windows.Controls.ComboBox ||
                    obj is System.Windows.Controls.ComboBoxItem ||
                    obj is System.Windows.Controls.CheckBox ||
                    obj is System.Windows.Controls.TextBox ||
                    obj is System.Windows.Controls.Button)
                {
                    return true;
                }
                obj = GetParentSafe(obj);
            }
            return false;
        }

        private FrameworkElement? GetSourceTileFromElement(DependencyObject? obj)
        {
            while (obj != null && obj != SwitcherPanel && obj != SwitcherScrollViewer)
            {
                if (obj is FrameworkElement fe && SwitcherPanel.Children.Contains(fe))
                {
                    return fe;
                }
                obj = GetParentSafe(obj);
            }
            return null;
        }

        private string GetTileIdentifier(FrameworkElement fe)
        {
            if (fe == TileMedia) return "TileMedia";
            if (fe == TileYouTube) return "TileYouTube";
            if (fe == TileNdi) return "TileNdi";
            if (fe == TileSrt) return "TileSrt";
            if (fe == TileSpout2) return "TileSpout2";
            if (fe == TileOmt) return "TileOmt";
            if (fe == TileHtmlSource) return "TileHtmlSource";
            if (fe == TileColorBars) return "TileColorBars";
            if (fe == TileMatte) return "TileMatte";
            if (fe == TileSystemAudio) return "TileSystemAudio";
            if (fe == TileMicrophone) return "TileMicrophone";

            if (fe.DataContext is DeckLinkInputViewModel dl) return "DeckLink:" + dl.DisplayName;
            if (fe.DataContext is ScreenInputViewModel scr) return "Screen:" + scr.DisplayName;
            if (fe.DataContext is WebcamInputViewModel cam) return "Webcam:" + cam.DisplayName;

            if (fe.Tag is string tag && !string.IsNullOrEmpty(tag)) return "Tag:" + tag;
            if (!string.IsNullOrEmpty(fe.Name)) return fe.Name;

            return fe.GetType().Name + "_" + fe.GetHashCode();
        }

        private void SwitcherPanel_PreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (IsInteractiveElement(e.OriginalSource as DependencyObject))
            {
                _potentialDragTile = null;
                return;
            }

            var tile = GetSourceTileFromElement(e.OriginalSource as DependencyObject);
            if (tile != null)
            {
                _dragStartPoint = e.GetPosition(SwitcherPanel);
                _potentialDragTile = tile;
            }
            else
            {
                _potentialDragTile = null;
            }
        }

        private void SwitcherPanel_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (_potentialDragTile != null && e.LeftButton == System.Windows.Input.MouseButtonState.Pressed && !_isDragging)
            {
                System.Windows.Point pos = e.GetPosition(SwitcherPanel);
                Vector diff = _dragStartPoint - pos;
                if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
                    Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
                {
                    _isDragging = true;
                    _draggedTile = _potentialDragTile;
                    _potentialDragTile = null;

                    _draggedTile.Opacity = 0.55;

                    try
                    {
                        DataObject dragData = new DataObject("DeckLinkSwitcherSourceTile", _draggedTile);
                        DragDrop.DoDragDrop(SwitcherPanel, dragData, DragDropEffects.Move);
                    }
                    catch (Exception ex)
                    {
                        Log("DragDrop error: " + ex.Message);
                    }
                    finally
                    {
                        _autoScrollTimer.Stop();
                        _scrollDelta = 0;
                        if (_draggedTile != null)
                        {
                            _draggedTile.Opacity = 1.0;
                            _draggedTile = null;
                        }
                        _isDragging = false;
                        SaveSourceOrder();
                    }
                }
            }
        }

        private void SwitcherPanel_PreviewMouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            _potentialDragTile = null;
        }

        private void SwitcherPanel_GiveFeedback(object sender, GiveFeedbackEventArgs e)
        {
            e.UseDefaultCursors = false;
            System.Windows.Input.Mouse.SetCursor(System.Windows.Input.Cursors.SizeAll);
            e.Handled = true;
        }

        private void SwitcherPanel_DragOver(object sender, DragEventArgs e)
        {
            if (_draggedTile == null) return;

            e.Effects = DragDropEffects.Move;
            e.Handled = true;

            // Auto-scrolling near top/bottom edges of SwitcherScrollViewer
            System.Windows.Point scrollPos = e.GetPosition(SwitcherScrollViewer);
            double scrollMargin = 50.0;
            if (scrollPos.Y >= 0 && scrollPos.Y < scrollMargin)
            {
                _scrollDelta = -14;
                if (!_autoScrollTimer.IsEnabled) _autoScrollTimer.Start();
            }
            else if (scrollPos.Y > SwitcherScrollViewer.ActualHeight - scrollMargin && scrollPos.Y <= SwitcherScrollViewer.ActualHeight + 40)
            {
                _scrollDelta = 14;
                if (!_autoScrollTimer.IsEnabled) _autoScrollTimer.Start();
            }
            else
            {
                _scrollDelta = 0;
                _autoScrollTimer.Stop();
            }

            // Real-time visual reordering (works reliably even with only 2-3 visible sources, across gaps & edges)
            try
            {
                System.Windows.Point panelPos = e.GetPosition(SwitcherPanel);
                int oldIndex = SwitcherPanel.Children.IndexOf(_draggedTile);
                if (oldIndex < 0) return;

                // If cursor is still inside the dragged tile's current bounds, don't swap (prevents bounce-back)
                if (_draggedTile.Visibility == Visibility.Visible && _draggedTile.ActualWidth > 0 && _draggedTile.ActualHeight > 0)
                {
                    var selfBounds = _draggedTile.TransformToAncestor(SwitcherPanel)
                        .TransformBounds(new System.Windows.Rect(0, 0, _draggedTile.ActualWidth, _draggedTile.ActualHeight));
                    if (selfBounds.Contains(panelPos))
                        return;
                }

                // Collect visible tiles only (skip collapsed/hidden tiles)
                var visibleTiles = new List<(int ChildIndex, FrameworkElement Tile, System.Windows.Rect Bounds)>();
                for (int i = 0; i < SwitcherPanel.Children.Count; i++)
                {
                    if (SwitcherPanel.Children[i] is FrameworkElement fe &&
                        fe.Visibility == Visibility.Visible &&
                        fe.ActualWidth > 0 && fe.ActualHeight > 0)
                    {
                        var bounds = fe.TransformToAncestor(SwitcherPanel)
                            .TransformBounds(new System.Windows.Rect(0, 0, fe.ActualWidth, fe.ActualHeight));
                        visibleTiles.Add((i, fe, bounds));
                    }
                }
                if (visibleTiles.Count < 2) return;

                int targetChildIdx = -1;

                // 1) Direct hit on another visible tile
                foreach (var vt in visibleTiles)
                {
                    if (vt.Tile == _draggedTile) continue;
                    if (vt.Bounds.Contains(panelPos))
                    {
                        targetChildIdx = vt.ChildIndex;
                        break;
                    }
                }

                // 2) Cursor is in a gap or past the left/right edge (very common when only 2-3 sources are visible)
                if (targetChildIdx < 0)
                {
                    double bestDist = double.MaxValue;
                    (int ChildIndex, FrameworkElement Tile, System.Windows.Rect Bounds) nearest = default;
                    bool found = false;
                    foreach (var vt in visibleTiles)
                    {
                        double cx = vt.Bounds.Left + vt.Bounds.Width * 0.5;
                        double cy = vt.Bounds.Top + vt.Bounds.Height * 0.5;
                        double dx = panelPos.X - cx;
                        double dy = panelPos.Y - cy;
                        double d2 = dx * dx + dy * dy;
                        if (d2 < bestDist)
                        {
                            bestDist = d2;
                            nearest = vt;
                            found = true;
                        }
                    }

                    if (found && nearest.Tile != _draggedTile)
                    {
                        double ncx = nearest.Bounds.Left + nearest.Bounds.Width * 0.5;
                        if ((panelPos.X < ncx && oldIndex > nearest.ChildIndex) ||
                            (panelPos.X > ncx && oldIndex < nearest.ChildIndex))
                        {
                            targetChildIdx = nearest.ChildIndex;
                        }
                    }
                }

                if (targetChildIdx >= 0 && targetChildIdx != oldIndex)
                {
                    SwitcherPanel.Children.RemoveAt(oldIndex);
                    SwitcherPanel.Children.Insert(targetChildIdx, _draggedTile);
                    UpdateSourceNumbers();
                }
            }
            catch { }
        }

        private void SwitcherPanel_Drop(object sender, DragEventArgs e)
        {
            _autoScrollTimer.Stop();
            _scrollDelta = 0;
            if (_draggedTile != null)
            {
                _draggedTile.Opacity = 1.0;
                _draggedTile = null;
            }
            _isDragging = false;
            e.Handled = true;
            SaveSourceOrder();
        }

        private void AutoScrollTimer_Tick(object? sender, EventArgs e)
        {
            if (_isDragging && _scrollDelta != 0)
            {
                SwitcherScrollViewer.ScrollToVerticalOffset(SwitcherScrollViewer.VerticalOffset + _scrollDelta);
            }
        }

        public void SaveSourceOrder()
        {
            try
            {
                var settings = AppSettings.Load();
                settings.SourceOrder = SwitcherPanel.Children
                    .OfType<FrameworkElement>()
                    .Select(GetTileIdentifier)
                    .Where(id => !string.IsNullOrEmpty(id))
                    .ToList();
                settings.Save();
            }
            catch (Exception ex)
            {
                Log("SaveSourceOrder error: " + ex.Message);
            }
        }

        public void ApplySavedSourceOrder()
        {
            try
            {
                var settings = AppSettings.Load();
                var order = settings.SourceOrder;
                if (order == null || order.Count == 0) return;

                var currentChildren = SwitcherPanel.Children.Cast<UIElement>().ToList();
                if (currentChildren.Count <= 1) return;

                var childMap = new Dictionary<UIElement, string>();
                foreach (var child in currentChildren)
                {
                    if (child is FrameworkElement fe)
                        childMap[child] = GetTileIdentifier(fe);
                }

                var sorted = currentChildren
                    .Select((element, originalIndex) =>
                    {
                        string id = childMap.TryGetValue(element, out var v) ? v : "";
                        int targetIndex = order.IndexOf(id);
                        return new
                        {
                            Element = element,
                            SortKey = targetIndex >= 0 ? targetIndex : 10000 + originalIndex
                        };
                    })
                    .OrderBy(x => x.SortKey)
                    .Select(x => x.Element)
                    .ToList();

                bool orderChanged = false;
                for (int i = 0; i < currentChildren.Count; i++)
                {
                    if (currentChildren[i] != sorted[i])
                    {
                        orderChanged = true;
                        break;
                    }
                }

                if (orderChanged)
                {
                    SwitcherPanel.Children.Clear();
                    foreach (var el in sorted)
                    {
                        SwitcherPanel.Children.Add(el);
                    }
                }
                UpdateSourceNumbers();
            }
            catch (Exception ex)
            {
                Log("ApplySavedSourceOrder error: " + ex.Message);
            }
        }

        private void UpdateSourceNumbers()
        {
            if (SwitcherPanel == null) return;
            int visibleNum = 0;
            for (int i = 0; i < SwitcherPanel.Children.Count; i++)
            {
                var child = SwitcherPanel.Children[i];
                if (child.Visibility != Visibility.Visible) continue;
                visibleNum++;

                var border = child as System.Windows.Controls.Border;
                if (border == null && child is DependencyObject dobj && System.Windows.Media.VisualTreeHelper.GetChildrenCount(dobj) > 0)
                {
                    border = System.Windows.Media.VisualTreeHelper.GetChild(dobj, 0) as System.Windows.Controls.Border;
                }
                if (border == null) continue;

                string numText = visibleNum.ToString();
                if (border.Child is System.Windows.Controls.Grid existingHost && Equals(existingHost.Tag, "SourceNumHost"))
                {
                    foreach (var c in existingHost.Children)
                    {
                        if (c is System.Windows.Controls.Border b && Equals(b.Tag, "SourceNumBadge") && b.Child is System.Windows.Controls.TextBlock tb)
                        {
                            tb.Text = numText;
                            break;
                        }
                    }
                    continue;
                }

                var inner = border.Child;
                border.Child = null;
                var host = new System.Windows.Controls.Grid { Tag = "SourceNumHost" };
                if (inner != null) host.Children.Add(inner);

                var badgeText = new System.Windows.Controls.TextBlock
                {
                    Text = numText,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(147, 197, 253)),
                    FontSize = 15,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var badge = new System.Windows.Controls.Border
                {
                    Tag = "SourceNumBadge",
                    Child = badgeText,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(220, 15, 23, 42)),
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(71, 85, 105)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(7, 2, 7, 2),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(-2, -2, 0, 0),
                    IsHitTestVisible = false
                };
                host.Children.Add(badge);

                if (child is FrameworkElement feChild && !IsDynamicRemovableTile(feChild))
                {
                    var capturedFe = feChild;
                    var btnRemove = new System.Windows.Controls.Button
                    {
                        Tag = "SourceRemoveBtn",
                        Content = "✕",
                        Width = 20,
                        Height = 20,
                        Padding = new Thickness(0),
                        FontSize = 10,
                        FontWeight = FontWeights.Bold,
                        Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(203, 213, 225)),
                        Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(200, 30, 41, 59)),
                        BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(71, 85, 105)),
                        BorderThickness = new Thickness(1),
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, -2, -2, 0),
                        Cursor = System.Windows.Input.Cursors.Hand,
                        Focusable = false,
                        ToolTip = "Remove source (re-add anytime from + Add Source)"
                    };
                    btnRemove.Click += (_, ev) =>
                    {
                        ev.Handled = true;
                        HideBuiltInSourceTile(capturedFe);
                    };
                    host.Children.Add(btnRemove);
                }

                border.Child = host;
            }
            UpdatePgmActiveSourceLabel();
            if (TxtPvwSourceNumber != null)
            {
                int? pvwNum = FindSourceNumberForSpec(_pvwSourceType, _pvwInput, _pvwScreen, _pvwWebcam, _pvwCompositeSceneId, _pvwExtraSource);
                TxtPvwSourceNumber.Text = pvwNum.HasValue ? $"#{pvwNum.Value}" : "";
            }
            RefreshAuxMultiviewGridCache();
        }

        private int? GetActiveSourceNumber()
        {
            if (SwitcherPanel == null) return null;
            int visibleNum = 0;
            for (int i = 0; i < SwitcherPanel.Children.Count; i++)
            {
                if (SwitcherPanel.Children[i] is not FrameworkElement fe || fe.Visibility != Visibility.Visible) continue;
                visibleNum++;
                bool match = _activeSourceType switch
                {
                    0 => fe.DataContext is DeckLinkInputViewModel dl && dl.Device == _activeInput,
                    1 => fe == TileColorBars,
                    2 => fe == TileMatte,
                    3 => fe == TileMedia,
                    4 => fe.DataContext is ScreenInputViewModel scr && scr == _activeScreen,
                    5 => fe.DataContext is WebcamInputViewModel cam && cam == _activeWebcam,
                    6 => fe == TileYouTube,
                    7 => fe == TileHtmlSource,
                    8 => fe == TileNdi,
                    9 => _activeCompositeSceneId == null
                        ? fe == TileComposite
                        : (fe.Tag is string cid && string.Equals(cid, _activeCompositeSceneId, StringComparison.OrdinalIgnoreCase)),
                    10 => _activeExtraSource != null && fe.Tag is string eid && string.Equals(eid, _activeExtraSource.Config.Id, StringComparison.OrdinalIgnoreCase),
                    11 => fe == TileSrt,
                    13 => fe == TileSpout2,
                    14 => fe == TileOmt,
                    _ => false
                };
                if (match) return visibleNum;
            }
            return null;
        }

        internal string BuildWebRemoteStateJson()
        {
            int? activeNumber = GetActiveSourceNumber();
            string activeName = TxtPgmActiveSource?.Text ?? ActiveInputName ?? "Unknown";
            var sourcesList = new System.Collections.Generic.List<object>();

            if (SwitcherPanel != null)
            {
                int visibleNum = 0;
                for (int i = 0; i < SwitcherPanel.Children.Count; i++)
                {
                    if (SwitcherPanel.Children[i] is not FrameworkElement fe || fe.Visibility != Visibility.Visible) continue;
                    visibleNum++;
                    if (fe == TileSystemAudio || fe == TileMicrophone) continue;

                    int num = visibleNum;
                    string name = $"Source {num}";
                    bool isAvailable = true;

                    if (fe.DataContext is DeckLinkInputViewModel dl)
                    {
                        name = dl.DisplayName;
                        isAvailable = dl.Device != null && dl.Device.HasValidSignal;
                    }
                    else if (fe.DataContext is ScreenInputViewModel scr)
                    {
                        name = scr.DisplayName;
                    }
                    else if (fe.DataContext is WebcamInputViewModel cam)
                    {
                        name = cam.DisplayName;
                        isAvailable = cam.Source != null && cam.Source.IsRunning;
                    }
                    else if (fe == TileMedia) { name = "Local Video"; isAvailable = _mediaSource != null && _mediaSource.HasActiveMedia; }
                    else if (fe == TileColorBars) { name = "Color Bars"; }
                    else if (fe == TileMatte) { name = "Matte"; }
                    else if (fe == TileYouTube) { name = "YouTube Live"; isAvailable = _youtubeSource != null && _youtubeSource.IsStreaming; }
                    else if (fe == TileHtmlSource) { name = "HTML / Web"; isAvailable = _htmlSource != null && _htmlSource.IsRunning; }
                    else if (fe == TileNdi) { name = "NDI Source"; isAvailable = _ndiSource != null && _ndiSource.IsStreaming; }
                    else if (fe == TileSpout2) { name = "Spout2 Input"; isAvailable = _spout2Source != null && _spout2Source.IsLive; }
                    else if (fe == TileOmt) { name = "OMT Input"; isAvailable = _omtSource != null && _omtSource.IsStreaming; }
                    else if (fe == TileSrt) { name = "SRT Input"; isAvailable = _srtSource != null && _srtSource.IsStreaming; }
                    else if (fe == TileComposite) { name = "Multi-Box"; }
                    else if (fe.Tag is string tagId && !string.IsNullOrEmpty(tagId))
                    {
                        var comp = _extraCompositeScenes.FirstOrDefault(s => string.Equals(s.Config.Id, tagId, StringComparison.OrdinalIgnoreCase));
                        if (comp != null)
                        {
                            name = comp.Config.Name;
                        }
                        else
                        {
                            var extra = GetExtraSourcesSnapshot().FirstOrDefault(x => string.Equals(x.Config.Id, tagId, StringComparison.OrdinalIgnoreCase));
                            if (extra == null) continue;
                            name = extra.Config.Name;
                            isAvailable = extra.Config.Kind switch
                            {
                                "YouTube" => extra.YtSource != null && extra.YtSource.IsStreaming,
                                "SRT" => extra.SrtSrc != null && extra.SrtSrc.IsStreaming,
                                "Ndi" => extra.NdiSrc != null && extra.NdiSrc.IsStreaming,
                "Spout2" => extra.Spout2Src != null && extra.Spout2Src.IsLive,
                "Omt" => extra.OmtSrc != null && extra.OmtSrc.IsStreaming,
                "FrameServer" => extra.FrameServerSrc != null && extra.FrameServerSrc.IsConnected,
                                "VirtualCam" => extra.VirtualCamSrc != null && extra.VirtualCamSrc.IsStreaming,
                "Window" => extra.WindowCaptureSrc != null && extra.WindowCaptureSrc.IsStreaming,
                "ScreenRegion" => extra.ScreenRegionSrc != null && extra.ScreenRegionSrc.IsStreaming,
                                "Html" or "Call" => extra.HtmlSource != null && extra.HtmlSource.IsRunning,
                                "Media" => extra.MediaSrc != null && extra.MediaSrc.HasActiveMedia,
                                _ => true
                            };
                        }
                    }
                    else
                    {
                        continue;
                    }

                    sourcesList.Add(new
                    {
                        number = num,
                        name,
                        isActive = activeNumber.HasValue && activeNumber.Value == num,
                        isAvailable
                    });
                }
            }

            var payload = new
            {
                activeNumber,
                activeName,
                audioL = _webRemoteServer?.AudioLevelL ?? 0,
                audioR = _webRemoteServer?.AudioLevelR ?? 0,
                pcVoiceOn = _voiceController?.IsListening == true,
                ftb = ProgramCompositor.IsFtbActive,
                pvwMode = _isPvwModeEnabled,
                transitionType = ActiveTransitionType.ToString(),
                transitionDurationMs = (int)Math.Round(MixDurationSeconds * 1000.0),
                sources = sourcesList,
                overlays = new
                {
                    html = IsHtmlOverlayEnabled,
                    ndi = IsNdiOverlayEnabled,
                    omt = IsOmtOverlayEnabled,
                    r3cg = IsFsOverlayEnabled,
                    logo = IsLogoOverlayEnabled,
                    ticker = IsTickerOverlayEnabled,
                    breaking = IsBreakingNewsEnabled,
                    clock = IsClockOverlayEnabled,
                    lower3rd = IsLowerThirdOverlayEnabled,
                    scoreboard = IsScoreboardOverlayEnabled,
                    pip = IsPipOverlayEnabled,
                    fillkey = FillKeyDskEngine.TargetOn
                },
                outputs = new
                {
                    recording = LclRecorder?.IsRecording == true,
                    isoRecording = IsoRecorder?.IsRecording == true,
                    isoSource = IsoRecordingSourceKey,
                    stream1 = YtStreamer?.IsStreaming == true,
                    stream2 = YtStreamer2?.IsStreaming == true,
                    fb = FbStreamer?.IsStreaming == true,
                    ndi = NdiOut?.IsRunning == true,
                    vcam = VirtualCamOut?.IsRunning == true,
                    srt = SrtOut?.IsStreaming == true,
                    fs = FrameServerOut?.IsRunning == true
                }
            };
            return System.Text.Json.JsonSerializer.Serialize(payload);
        }

        private void BtnWebRemote_Click(object sender, RoutedEventArgs e)
        {
            if (_webRemoteServer != null && _webRemoteServer.IsRunning)
                StopWebRemote();
            else
                StartWebRemote();
            SaveCurrentSettings();
        }

        private void BtnOpenWebRemote_Click(object sender, RoutedEventArgs e)
        {
            if (_webRemoteServer == null || !_webRemoteServer.IsRunning) return;
            string url = $"http://localhost:{_webRemoteServer.Port}/";
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }

        private void StartWebRemote()
        {
            int port = 25000;
            if (TxtWebRemotePort != null && int.TryParse(TxtWebRemotePort.Text.Trim(), out int parsed))
                port = Math.Clamp(parsed, 1024, 65535);

            try
            {
                _webRemoteServer?.Dispose();
                _webRemoteServer = new WebRemoteServer
                {
                    OnLog = Log,
                    GetStateJson = () => Dispatcher.Invoke(BuildWebRemoteStateJson),
                    SwitchSourceByNumber = num => Dispatcher.Invoke(() =>
                    {
                        bool prevBypass = _bypassPvwCue;
                        _bypassPvwCue = true;
                        try { return SwitchToSourceByNumber(num); }
                        finally { _bypassPvwCue = prevBypass; }
                    }),
                    MoveSourceByNumbers = (from, to) => Dispatcher.Invoke(() => MoveSourceByNumber(from, to)),
                    TriggerTake = () => Dispatcher.Invoke(() =>
                    {
                        BtnPvwTake_Click(this, new RoutedEventArgs());
                        return true;
                    }),
                    TriggerAuto = (trType, durMs) => Dispatcher.Invoke(() =>
                    {
                        if (!string.IsNullOrWhiteSpace(trType) && Enum.TryParse<TransitionType>(trType, true, out var parsedType))
                        {
                            ActiveTransitionType = parsedType;
                            IsMixEnabled = parsedType != TransitionType.Cut;
                            if (CmbTransitionType != null)
                            {
                                foreach (var item in CmbTransitionType.Items.OfType<System.Windows.Controls.ComboBoxItem>())
                                {
                                    if (string.Equals(item.Tag?.ToString(), parsedType.ToString(), StringComparison.OrdinalIgnoreCase))
                                    {
                                        CmbTransitionType.SelectedItem = item;
                                        break;
                                    }
                                }
                            }
                        }
                        if (durMs.HasValue && durMs.Value > 0)
                        {
                            MixDurationSeconds = Math.Clamp(durMs.Value / 1000.0, 0.1, 10.0);
                            if (TxtMixDuration != null) TxtMixDuration.Text = MixDurationSeconds.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture);
                        }
                        BtnPvwAuto_Click(this, new RoutedEventArgs());
                        return true;
                    }),
                    ToggleFtb = state => Dispatcher.Invoke(() =>
                    {
                        bool cur = ProgramCompositor.IsFtbActive;
                        bool want = state == "on" ? true : (state == "off" ? false : !cur);
                        if (want != cur) BtnFtb_Click(this, new RoutedEventArgs());
                        return ProgramCompositor.IsFtbActive;
                    }),
                    HandleTransitionCommand = (trType, durMs, pvw) => Dispatcher.Invoke(() =>
                    {
                        bool changed = false;
                        if (!string.IsNullOrWhiteSpace(trType) && Enum.TryParse<TransitionType>(trType, true, out var parsedType))
                        {
                            ActiveTransitionType = parsedType;
                            IsMixEnabled = parsedType != TransitionType.Cut;
                            if (CmbTransitionType != null)
                            {
                                foreach (var item in CmbTransitionType.Items.OfType<System.Windows.Controls.ComboBoxItem>())
                                {
                                    if (string.Equals(item.Tag?.ToString(), parsedType.ToString(), StringComparison.OrdinalIgnoreCase))
                                    {
                                        CmbTransitionType.SelectedItem = item;
                                        break;
                                    }
                                }
                            }
                            changed = true;
                        }
                        if (durMs.HasValue && durMs.Value > 0)
                        {
                            MixDurationSeconds = Math.Clamp(durMs.Value / 1000.0, 0.1, 10.0);
                            if (TxtMixDuration != null) TxtMixDuration.Text = MixDurationSeconds.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture);
                            changed = true;
                        }
                        if (!string.IsNullOrWhiteSpace(pvw) && ChkPvwMode != null)
                        {
                            bool wantPvw = pvw == "on" ? true : (pvw == "off" ? false : !_isPvwModeEnabled);
                            if (ChkPvwMode.IsChecked != wantPvw)
                            {
                                ChkPvwMode.IsChecked = wantPvw;
                                changed = true;
                            }
                        }
                        if (changed) SaveCurrentSettings();
                        return System.Text.Json.JsonSerializer.Serialize(new
                        {
                            ok = true,
                            type = ActiveTransitionType.ToString(),
                            durationMs = (int)Math.Round(MixDurationSeconds * 1000.0),
                            pvwMode = _isPvwModeEnabled,
                            ftb = ProgramCompositor.IsFtbActive
                        });
                    }),
                    CaptureCompositePgm480 = () => Dispatcher.Invoke(CaptureCompositePgmPreviewBgra480),
                    ToggleOverlay = target => Dispatcher.Invoke(() =>
                    {
                        switch (target.ToLowerInvariant())
                        {
                            case "html":
                                BtnToggleHtmlOverlay?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                            case "ndi":
                                BtnToggleNdiOverlay?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                            case "omt":
                                BtnToggleOmtOverlay?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                            case "r3cg":
                                BtnToggleFsOverlay?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                            case "logo":
                                BtnToggleLogo?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                            case "ticker":
                                BtnToggleTicker?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                            case "breaking":
                                BtnToggleBreaking?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                            case "clock":
                                BtnToggleClock?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                            case "lower3rd":
                                BtnToggleLowerThird?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                            case "scoreboard":
                                BtnToggleScoreboard?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                            case "pip":
                                BtnTogglePip?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                            case "fillkey":
                                BtnFillKeyDskCut?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                            case "fillkey_auto":
                                BtnFillKeyDskAuto?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                        }
                    }),
                    ToggleOutput = target => Dispatcher.Invoke(() =>
                    {
                        switch (target.ToLowerInvariant())
                        {
                            case "rec":
                                BtnRecord?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                            case "iso":
                                BtnIsoRecord?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                            case "yt1":
                                BtnStream?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                            case "yt2":
                                BtnStream2?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                            case "fb":
                                BtnFbStream?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                            case "ndi":
                                BtnNdi?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                            case "vcam":
                                BtnVirtualCam?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                            case "srt":
                                BtnSrt?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                            case "fs":
                                BtnFsOut?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                break;
                        }
                    }),
                    TogglePcVoice = action => Dispatcher.Invoke(() =>
                    {
                        bool next = action == "start" ? true : (action == "stop" ? false : !(_voiceController?.IsListening == true));
                        return SetVoiceControlEnabled(next, showPopupOnError: false);
                    }),
                    ExecuteVoiceAction = cmd => Dispatcher.Invoke(() => HandleVoiceCommand(cmd, "Web Voice", 1.0f)),
                    GetLocalCgPagesJson = () => Dispatcher.Invoke(BuildLocalCgPagesJson),
                    ToggleLocalCgPage = (pageRef, state) => Dispatcher.Invoke(() => HandleLocalCgToggleApi(pageRef, state)),
                    ControlLocalCgRow = (pageRef, act, idx, name) => Dispatcher.Invoke(() => HandleLocalCgRowApi(pageRef, act, idx, name)),
                    UpdateLocalCgText = (pageRef, elId, text) => Dispatcher.Invoke(() => HandleLocalCgTextUpdateApi(pageRef, elId, text)),
                    GetAudioMixerJson = () => Dispatcher.Invoke(() =>
                    {
                        var chs = BuildAudioMixerChannels().Select(c =>
                        {
                            var m = c.GetMeters();
                            return new
                            {
                                key = c.Key,
                                name = c.Name,
                                category = c.Category,
                                gain = Math.Round(c.GetGain(), 3),
                                state = c.GetState().ToString(),
                                supportsAfv = c.SupportsAfv,
                                onAir = c.IsOnAir(),
                                l = Math.Round(m.L, 1),
                                r = Math.Round(m.R, 1)
                            };
                        }).ToList();
                        double mg = SldPgmAudio != null ? Math.Round(SldPgmAudio.Value, 3) : 1.0;
                        return System.Text.Json.JsonSerializer.Serialize(new
                        {
                            ok = true,
                            masterGain = mg,
                            masterL = _webRemoteServer?.AudioLevelL ?? 0,
                            masterR = _webRemoteServer?.AudioLevelR ?? 0,
                            channels = chs
                        });
                    }),
                    HandleAudioCommand = (key, gainOpt, stateStr) => Dispatcher.Invoke(() =>
                    {
                        if (string.Equals(key, "MASTER", StringComparison.OrdinalIgnoreCase))
                        {
                            if (gainOpt.HasValue && SldPgmAudio != null)
                                SldPgmAudio.Value = Math.Clamp(gainOpt.Value, 0.0, 2.0);
                            SaveCurrentSettings();
                        }
                        else
                        {
                            var ch = BuildAudioMixerChannels().FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));
                            if (ch != null)
                            {
                                if (gainOpt.HasValue) ch.SetGain(Math.Clamp(gainOpt.Value, 0.0, 2.0));
                                if (!string.IsNullOrWhiteSpace(stateStr) && Enum.TryParse<AudioState>(stateStr, true, out var st))
                                    ch.SetState(st);
                                SaveCurrentSettings();
                            }
                        }
                        return "{\"ok\":true}";
                    }),
                    GetSlidesJson = () => BuildSlideDecksJson(),
                    HandleSlideCommand = (id, act, idx) => Dispatcher.Invoke(() =>
                    {
                        var extra = GetExtraSourcesSnapshot().FirstOrDefault(x => x.Config.Kind == "SlideDeck" && string.Equals(x.Config.Id, id, StringComparison.OrdinalIgnoreCase))
                            ?? GetExtraSourcesSnapshot().FirstOrDefault(x => x.Config.Kind == "SlideDeck");
                        var deck = extra?.SlideDeckSrc;
                        if (deck != null)
                        {
                            if (act == "next") deck.NextSlide();
                            else if (act == "prev") deck.PrevSlide();
                            else if (act == "first") deck.FirstSlide();
                            else if (act == "last") deck.LastSlide();
                            else if (act == "goto") deck.GoToSlide(idx);
                            else if (act == "auto")
                            {
                                deck.SetAutoAdvance(!deck.AutoAdvance);
                                if (extra != null)
                                {
                                    extra.Config.SlideAutoAdvance = deck.AutoAdvance;
                                    SaveCurrentSettings();
                                }
                            }
                        }
                        return BuildSlideDecksJson();
                    }),
                    GetSlideImageAsync = async (id, idx, thumb) =>
                    {
                        var extra = GetExtraSourcesSnapshot().FirstOrDefault(x => x.Config.Kind == "SlideDeck" && string.Equals(x.Config.Id, id, StringComparison.OrdinalIgnoreCase))
                            ?? GetExtraSourcesSnapshot().FirstOrDefault(x => x.Config.Kind == "SlideDeck");
                        if (extra?.SlideDeckSrc == null) return null;
                        return await extra.SlideDeckSrc.GetSlideJpegAsync(idx, thumb).ConfigureAwait(false);
                    }
                };
                _webRemoteServer.Start(port);
                ActiveWebRemoteServer = _webRemoteServer;

                var urls = WebRemoteServer.GetLanUrls(_webRemoteServer.Port);
                if (TxtWebRemoteUrl != null) TxtWebRemoteUrl.Text = string.Join("  |  ", urls);
                if (TxtWebRemoteStatus != null)
                {
                    TxtWebRemoteStatus.Text = " • LIVE";
                    TxtWebRemoteStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x4a, 0xde, 0x80));
                }
                if (BtnWebRemote != null)
                {
                    BtnWebRemote.Content = "STOP REMOTE";
                    BtnWebRemote.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xc6, 0x28, 0x28));
                    BtnWebRemote.Foreground = System.Windows.Media.Brushes.White;
                }
                if (BtnOpenWebRemote != null) BtnOpenWebRemote.IsEnabled = true;
            }
            catch (Exception ex)
            {
                Log($"[WebRemote] Failed to start on port {port}: {ex.Message}");
                if (TxtWebRemoteUrl != null) TxtWebRemoteUrl.Text = $"Error: {ex.Message}";
                StopWebRemote();
            }
        }

        private string BuildSlideDecksJson()
        {
            var decks = new List<object>();
            foreach (var extra in GetExtraSourcesSnapshot())
            {
                if (extra.Config.Kind != "SlideDeck" || extra.SlideDeckSrc == null) continue;
                var d = extra.SlideDeckSrc;
                int nextIdx = d.HasSlides
                    ? (d.CurrentIndex + 1 < d.SlideCount ? d.CurrentIndex + 1 : (d.Loop && d.SlideCount > 1 ? 0 : -1))
                    : -1;
                decks.Add(new
                {
                    id = extra.Config.Id,
                    name = extra.Config.Name,
                    title = d.DeckTitle,
                    index = d.CurrentIndex,
                    count = d.SlideCount,
                    nextIndex = nextIdx,
                    label = d.HasSlides ? d.GetSlideLabel(d.CurrentIndex) : "",
                    autoAdvance = d.AutoAdvance,
                    intervalSec = d.AutoAdvanceSeconds,
                    loop = d.Loop
                });
            }
            return System.Text.Json.JsonSerializer.Serialize(new { decks });
        }

        private void StopWebRemote()
        {
            ActiveWebRemoteServer = null;
            try { _webRemoteServer?.Dispose(); } catch { }
            _webRemoteServer = null;
            if (TxtWebRemoteStatus != null)
            {
                TxtWebRemoteStatus.Text = " • STOPPED";
                TxtWebRemoteStatus.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextDim");
            }
            if (BtnWebRemote != null)
            {
                BtnWebRemote.Content = "START REMOTE";
                BtnWebRemote.SetResourceReference(System.Windows.Controls.Button.BackgroundProperty, "SourceButtonBg");
                BtnWebRemote.SetResourceReference(System.Windows.Controls.Button.ForegroundProperty, "SourceButtonText");
            }
            if (BtnOpenWebRemote != null) BtnOpenWebRemote.IsEnabled = false;
            if (TxtWebRemoteUrl != null && !TxtWebRemoteUrl.Text.StartsWith("Error:", StringComparison.Ordinal))
                TxtWebRemoteUrl.Text = "Start remote to view LAN URL";
        }

        internal string GetActiveSourceIdentifier()
        {
            int? num = GetActiveSourceNumber();
            if (!num.HasValue || SwitcherPanel == null) return "";
            var visibleTiles = SwitcherPanel.Children.OfType<FrameworkElement>().Where(fe => fe.Visibility == Visibility.Visible).ToList();
            int idx = num.Value - 1;
            if (idx < 0 || idx >= visibleTiles.Count) return "";
            return GetTileIdentifier(visibleTiles[idx]);
        }

        internal bool SwitchToSourceByIdentifier(string sourceId)
        {
            if (string.IsNullOrWhiteSpace(sourceId) || SwitcherPanel == null || !SwitcherPanel.IsEnabled) return false;
            var visibleTiles = SwitcherPanel.Children.OfType<FrameworkElement>().Where(fe => fe.Visibility == Visibility.Visible).ToList();
            for (int i = 0; i < visibleTiles.Count; i++)
            {
                if (string.Equals(GetTileIdentifier(visibleTiles[i]), sourceId, StringComparison.OrdinalIgnoreCase))
                {
                    return SwitchToSourceByNumber(i + 1);
                }
            }
            return false;
        }

        internal void StartPendingSourceRestore()
        {
            if (string.IsNullOrWhiteSpace(_pendingRestoreSourceId)) return;
            string targetId = _pendingRestoreSourceId;
            _ = Task.Run(async () =>
            {
                for (int attempt = 0; attempt < 20; attempt++)
                {
                    if (string.IsNullOrWhiteSpace(_pendingRestoreSourceId) ||
                        !string.Equals(_pendingRestoreSourceId, targetId, StringComparison.OrdinalIgnoreCase))
                        return;

                    bool switched = false;
                    try
                    {
                        switched = await Dispatcher.InvokeAsync(() =>
                        {
                            if (string.IsNullOrWhiteSpace(_pendingRestoreSourceId)) return true;
                            bool prevBypass = _bypassPvwCue;
                            _bypassPvwCue = true;
                            bool switchedOk;
                            try { switchedOk = SwitchToSourceByIdentifier(targetId); }
                            finally { _bypassPvwCue = prevBypass; }
                            if (switchedOk)
                            {
                                _pendingRestoreSourceId = "";
                                return true;
                            }
                            return false;
                        });
                    }
                    catch { return; }

                    if (switched) return;
                    await Task.Delay(300).ConfigureAwait(false);
                }
            });
        }

        internal bool MoveSourceByNumber(int fromOneBased, int toOneBased)
        {
            if (SwitcherPanel == null) return false;
            var visibleTiles = SwitcherPanel.Children
                .OfType<FrameworkElement>()
                .Where(c => c.Visibility == Visibility.Visible)
                .ToList();
            int vFrom = fromOneBased - 1;
            int vTo = toOneBased - 1;
            if (vFrom < 0 || vFrom >= visibleTiles.Count) return false;
            if (vTo < 0 || vTo >= visibleTiles.Count) return false;
            if (vFrom == vTo) return true;

            var fromChild = visibleTiles[vFrom];
            var toChild = visibleTiles[vTo];
            int fromIdx = SwitcherPanel.Children.IndexOf(fromChild);
            int toIdx = SwitcherPanel.Children.IndexOf(toChild);
            if (fromIdx < 0 || toIdx < 0 || fromIdx == toIdx) return true;

            SwitcherPanel.Children.RemoveAt(fromIdx);
            SwitcherPanel.Children.Insert(toIdx, fromChild);
            UpdateSourceNumbers();
            SaveSourceOrder();
            return true;
        }

        internal bool SwitchToSourceByNumber(int oneBasedNumber)
        {
            if (SwitcherPanel == null || !SwitcherPanel.IsEnabled || oneBasedNumber < 1) return false;
            var visibleTiles = SwitcherPanel.Children
                .OfType<FrameworkElement>()
                .Where(c => c.Visibility == Visibility.Visible)
                .ToList();
            int idx = oneBasedNumber - 1;
            if (idx < 0 || idx >= visibleTiles.Count) return false;

            FrameworkElement fe = visibleTiles[idx];

            if (fe.DataContext is DeckLinkInputViewModel dl)
            {
                dl.SelectInputCmd?.Execute(null);
                return true;
            }
            if (fe.DataContext is ScreenInputViewModel scr)
            {
                scr.SelectInputCmd?.Execute(null);
                return true;
            }
            if (fe.DataContext is WebcamInputViewModel cam)
            {
                cam.SelectInputCmd?.Execute(null);
                return true;
            }

            if (fe == TileMedia) { BtnMedia_Click(this, new RoutedEventArgs()); return true; }
            if (fe == TileColorBars) { BtnColorBars_Click(this, new RoutedEventArgs()); return true; }
            if (fe == TileMatte) { BtnMatte_Click(this, new RoutedEventArgs()); return true; }
            if (fe == TileYouTube) { BtnYouTube_Click(this, new RoutedEventArgs()); return true; }
            if (fe == TileHtmlSource) { BtnHtmlSource_Click(this, new RoutedEventArgs()); return true; }
            if (fe == TileNdi) { BtnNdiSource_Click(this, new RoutedEventArgs()); return true; }
            if (fe == TileSpout2) { BtnSpout2Source_Click(this, new RoutedEventArgs()); return true; }
            if (fe == TileOmt) { BtnOmtSource_Click(this, new RoutedEventArgs()); return true; }
            if (fe == TileSrt) { BtnSrtSource_Click(this, new RoutedEventArgs()); return true; }
            if (fe == TileComposite) { BtnComposite_Click(this, new RoutedEventArgs()); return true; }

            if (fe.Tag is string tagId && !string.IsNullOrEmpty(tagId))
            {
                var comp = _extraCompositeScenes.FirstOrDefault(s => string.Equals(s.Config.Id, tagId, StringComparison.OrdinalIgnoreCase));
                if (comp?.CutButton != null)
                {
                    comp.CutButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    return true;
                }
                var extra = GetExtraSourcesSnapshot().FirstOrDefault(x => string.Equals(x.Config.Id, tagId, StringComparison.OrdinalIgnoreCase));
                if (extra?.CutButton != null)
                {
                    extra.CutButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    return true;
                }
            }

            return false;
        }

        // ==================== PREVIEW (PVW) BUS ENGINE ====================
        private bool _isPvwModeEnabled = true;
        private bool _bypassPvwCue = false;
        private int _pvwSourceType = 1;
        private DeckLinkDevice? _pvwInput;
        private ScreenInputViewModel? _pvwScreen;
        private WebcamInputViewModel? _pvwWebcam;
        private string? _pvwCompositeSceneId;
        private DynamicExtraSource? _pvwExtraSource;
        private string _pvwSourceName = "Color Bars";

        private bool HandlePvwCueIfEnabled(
            int sourceType,
            string displayName,
            DeckLinkDevice? device = null,
            ScreenInputViewModel? screen = null,
            WebcamInputViewModel? webcam = null,
            string? compositeSceneId = null,
            DynamicExtraSource? extraSource = null)
        {
            if (!_isPvwModeEnabled || _bypassPvwCue) return false;
            CueSourceToPvw(sourceType, displayName, device, screen, webcam, compositeSceneId, extraSource);
            return true;
        }

        private void CueSourceToPvw(
            int sourceType,
            string displayName,
            DeckLinkDevice? device = null,
            ScreenInputViewModel? screen = null,
            WebcamInputViewModel? webcam = null,
            string? compositeSceneId = null,
            DynamicExtraSource? extraSource = null)
        {
            _pvwSourceType = sourceType;
            _pvwInput = device;
            _pvwScreen = screen;
            _pvwWebcam = webcam;
            _pvwCompositeSceneId = compositeSceneId;
            _pvwExtraSource = extraSource;
            _pvwSourceName = string.IsNullOrWhiteSpace(displayName) ? "Source" : displayName;

            if (TxtPvwSourceName != null) TxtPvwSourceName.Text = _pvwSourceName;
            if (TxtPvwSourceNumber != null)
            {
                int? num = FindSourceNumberForSpec(sourceType, device, screen, webcam, compositeSceneId, extraSource);
                TxtPvwSourceNumber.Text = num.HasValue ? $"#{num.Value}" : "";
            }
            if (PreviewPvw != null)
            {
                PreviewPvw.Source = ResolvePvwImageSource(sourceType, device, screen, webcam, compositeSceneId, extraSource);
            }
            UpdateProgramSourceFlags();
        }

        private System.Windows.Media.ImageSource? ResolvePvwImageSource(
            int sourceType,
            DeckLinkDevice? device,
            ScreenInputViewModel? screen,
            WebcamInputViewModel? webcam,
            string? compositeSceneId,
            DynamicExtraSource? extraSource)
        {
            switch (sourceType)
            {
                case 0: return DynamicInputs.FirstOrDefault(i => i.Device == device)?.PreviewBitmap;
                case 1: return PreviewColorBars?.Source;
                case 2: return PreviewMatte?.Source;
                case 3: return PreviewMedia?.Source;
                case 4: return screen?.PreviewBitmap;
                case 5: return webcam?.PreviewBitmap;
                case 6: return PreviewYouTube?.Source;
                case 7: return PreviewHtmlSource?.Source;
                case 8: return PreviewNdi?.Source;
                case 9:
                    if (string.IsNullOrEmpty(compositeSceneId)) return PreviewComposite?.Source;
                    return _extraCompositeScenes.FirstOrDefault(s => s.Config.Id == compositeSceneId)?.PreviewBmp;
                case 10: return extraSource?.PreviewBitmap;
                case 11: return PreviewSrt?.Source;
                case 13: return PreviewSpout2?.Source;
                case 14: return PreviewOmt?.Source;
                default: return null;
            }
        }

        private int? FindSourceNumberForSpec(
            int sourceType,
            DeckLinkDevice? device,
            ScreenInputViewModel? screen,
            WebcamInputViewModel? webcam,
            string? compositeSceneId,
            DynamicExtraSource? extraSource)
        {
            if (SwitcherPanel == null) return null;
            int visibleNum = 0;
            for (int i = 0; i < SwitcherPanel.Children.Count; i++)
            {
                if (SwitcherPanel.Children[i] is not FrameworkElement fe || fe.Visibility != Visibility.Visible) continue;
                visibleNum++;
                bool match = sourceType switch
                {
                    0 => fe.DataContext is DeckLinkInputViewModel dl && dl.Device == device,
                    1 => fe == TileColorBars,
                    2 => fe == TileMatte,
                    3 => fe == TileMedia,
                    4 => fe.DataContext is ScreenInputViewModel sc && sc == screen,
                    5 => fe.DataContext is WebcamInputViewModel wc && wc == webcam,
                    6 => fe == TileYouTube,
                    7 => fe == TileHtmlSource,
                    8 => fe == TileNdi,
                    9 => string.IsNullOrEmpty(compositeSceneId)
                        ? fe == TileComposite
                        : fe.Tag is string tid && tid == compositeSceneId,
                    10 => extraSource != null && fe.Tag is string eid && eid == extraSource.Config.Id,
                    11 => fe == TileSrt,
                    13 => fe == TileSpout2,
                    14 => fe == TileOmt,
                    _ => false
                };
                if (match) return visibleNum;
            }
            return null;
        }

        private void ActivateSpecDirectly(
            int sourceType,
            DeckLinkDevice? device,
            ScreenInputViewModel? screen,
            WebcamInputViewModel? webcam,
            string? compositeSceneId,
            DynamicExtraSource? extraSource)
        {
            bool prev = _bypassPvwCue;
            _bypassPvwCue = true;
            try
            {
                switch (sourceType)
                {
                    case 0:
                        if (device != null) DynamicInputs.FirstOrDefault(i => i.Device == device)?.SelectInputCmd?.Execute(null);
                        break;
                    case 1: BtnColorBars_Click(this, new RoutedEventArgs()); break;
                    case 2: BtnMatte_Click(this, new RoutedEventArgs()); break;
                    case 3: BtnMedia_Click(this, new RoutedEventArgs()); break;
                    case 4: if (screen != null) SwitchToScreen(screen); break;
                    case 5: if (webcam != null) SwitchToWebcam(webcam); break;
                    case 6: BtnYouTube_Click(this, new RoutedEventArgs()); break;
                    case 7: BtnHtmlSource_Click(this, new RoutedEventArgs()); break;
                    case 8: BtnNdiSource_Click(this, new RoutedEventArgs()); break;
                    case 9:
                        if (string.IsNullOrEmpty(compositeSceneId)) BtnComposite_Click(this, new RoutedEventArgs());
                        else _extraCompositeScenes.FirstOrDefault(s => s.Config.Id == compositeSceneId)?.CutButton?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        break;
                    case 10:
                        extraSource?.CutButton?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        break;
                    case 11: BtnSrtSource_Click(this, new RoutedEventArgs()); break;
                    case 13: BtnSpout2Source_Click(this, new RoutedEventArgs()); break;
                    case 14: BtnOmtSource_Click(this, new RoutedEventArgs()); break;
                }
            }
            finally
            {
                _bypassPvwCue = prev;
            }
        }

        internal void ExecutePvwTake(bool forceCut)
        {
            int prevPgmType = _activeSourceType;
            var prevPgmInput = _activeInput;
            var prevPgmScreen = _activeScreen;
            var prevPgmWebcam = _activeWebcam;
            string? prevPgmCompId = _activeCompositeSceneId;
            var prevPgmExtra = _activeExtraSource;
            string prevPgmName = TxtPgmActiveSource?.Text ?? "Color Bars";

            int savedTransIdx = CmbTransitionType != null ? CmbTransitionType.SelectedIndex : 0;
            if (forceCut && CmbTransitionType != null && savedTransIdx != 0)
                CmbTransitionType.SelectedIndex = 0;

            try
            {
                ActivateSpecDirectly(_pvwSourceType, _pvwInput, _pvwScreen, _pvwWebcam, _pvwCompositeSceneId, _pvwExtraSource);
                if (ChkTieDskToTransition?.IsChecked == true && HasStagedPvwDsks())
                {
                    TakeStagedPvwDsksToPgm();
                }
            }
            finally
            {
                if (forceCut && CmbTransitionType != null && CmbTransitionType.SelectedIndex != savedTransIdx)
                    CmbTransitionType.SelectedIndex = savedTransIdx;
            }

            // Broadcast A/B flip-flop: previous PGM moves to PVW
            CueSourceToPvw(prevPgmType, prevPgmName, prevPgmInput, prevPgmScreen, prevPgmWebcam, prevPgmCompId, prevPgmExtra);
        }

        private void BtnPvwTake_Click(object sender, RoutedEventArgs e) => ExecutePvwTake(forceCut: true);
        private void BtnPvwAuto_Click(object sender, RoutedEventArgs e) => ExecutePvwTake(forceCut: false);
        private void PreviewPvw_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                e.Handled = true;
                ExecutePvwTake(forceCut: true);
            }
        }

        internal System.Collections.Generic.List<(int Number, string Name, System.Windows.Media.ImageSource? Preview, bool IsPgm, bool IsPvw)> GetMultiviewerSourceCells()
        {
            var list = new System.Collections.Generic.List<(int, string, System.Windows.Media.ImageSource?, bool, bool)>();
            if (SwitcherPanel == null) return list;

            int visibleNum = 0;
            for (int i = 0; i < SwitcherPanel.Children.Count; i++)
            {
                if (SwitcherPanel.Children[i] is not FrameworkElement fe || fe.Visibility != Visibility.Visible) continue;
                visibleNum++;
                if (fe == TileSystemAudio || fe == TileMicrophone) continue;

                int num = visibleNum;
                string name = "";
                System.Windows.Media.ImageSource? preview = null;
                bool isPgm = false;
                bool isPvw = false;

                if (fe.DataContext is DeckLinkInputViewModel dl)
                {
                    name = dl.DisplayName;
                    preview = dl.PreviewBitmap;
                    isPgm = _activeSourceType == 0 && dl.Device == _activeInput && _activeInput != null;
                    isPvw = !isPgm && _isPvwModeEnabled && _pvwSourceType == 0 && dl.Device == _pvwInput && _pvwInput != null;
                }
                else if (fe.DataContext is ScreenInputViewModel scr)
                {
                    name = scr.DisplayName;
                    preview = scr.PreviewBitmap;
                    isPgm = _activeSourceType == 4 && _activeScreen == scr;
                    isPvw = !isPgm && _isPvwModeEnabled && _pvwSourceType == 4 && _pvwScreen == scr;
                }
                else if (fe.DataContext is WebcamInputViewModel cam)
                {
                    name = cam.DisplayName;
                    preview = cam.PreviewBitmap;
                    isPgm = _activeSourceType == 5 && _activeWebcam == cam;
                    isPvw = !isPgm && _isPvwModeEnabled && _pvwSourceType == 5 && _pvwWebcam == cam;
                }
                else if (fe == TileMedia)
                {
                    name = "Local Video";
                    preview = PreviewMedia?.Source;
                    isPgm = _activeSourceType == 3;
                    isPvw = !isPgm && _isPvwModeEnabled && _pvwSourceType == 3;
                }
                else if (fe == TileYouTube)
                {
                    name = "YouTube Live";
                    preview = PreviewYouTube?.Source;
                    isPgm = _activeSourceType == 6;
                    isPvw = !isPgm && _isPvwModeEnabled && _pvwSourceType == 6;
                }
                else if (fe == TileSrt)
                {
                    name = "SRT Input";
                    preview = PreviewSrt?.Source;
                    isPgm = _activeSourceType == 11;
                    isPvw = !isPgm && _isPvwModeEnabled && _pvwSourceType == 11;
                }
                else if (fe == TileNdi)
                {
                    name = "NDI Source";
                    preview = PreviewNdi?.Source;
                    isPgm = _activeSourceType == 8;
                    isPvw = !isPgm && _isPvwModeEnabled && _pvwSourceType == 8;
                }
                else if (fe == TileSpout2)
                {
                    name = "Spout2 Input";
                    preview = PreviewSpout2?.Source;
                    isPgm = _activeSourceType == 13;
                    isPvw = !isPgm && _isPvwModeEnabled && _pvwSourceType == 13;
                }
                else if (fe == TileOmt)
                {
                    name = "OMT Input";
                    preview = PreviewOmt?.Source;
                    isPgm = _activeSourceType == 14;
                    isPvw = !isPgm && _isPvwModeEnabled && _pvwSourceType == 14;
                }
                else if (fe == TileHtmlSource)
                {
                    name = "HTML / Web";
                    preview = PreviewHtmlSource?.Source;
                    isPgm = _activeSourceType == 7;
                    isPvw = !isPgm && _isPvwModeEnabled && _pvwSourceType == 7;
                }
                else if (fe == TileColorBars)
                {
                    name = "Color Bars";
                    preview = PreviewColorBars?.Source;
                    isPgm = _activeSourceType == 1;
                    isPvw = !isPgm && _isPvwModeEnabled && _pvwSourceType == 1;
                }
                else if (fe == TileMatte)
                {
                    name = "Matte Color";
                    preview = PreviewMatte?.Source;
                    isPgm = _activeSourceType == 2;
                    isPvw = !isPgm && _isPvwModeEnabled && _pvwSourceType == 2;
                }
                else if (fe == TileComposite)
                {
                    name = "Multi-Box";
                    preview = PreviewComposite?.Source;
                    isPgm = _activeSourceType == 9 && _activeCompositeSceneId == null;
                    isPvw = !isPgm && _isPvwModeEnabled && _pvwSourceType == 9 && _pvwCompositeSceneId == null;
                }
                else if (fe.Tag is string tagId && !string.IsNullOrEmpty(tagId))
                {
                    var comp = _extraCompositeScenes.FirstOrDefault(s => string.Equals(s.Config.Id, tagId, StringComparison.OrdinalIgnoreCase));
                    if (comp != null)
                    {
                        name = comp.Config.Name;
                        preview = comp.PreviewBmp;
                        isPgm = _activeSourceType == 9 && _activeCompositeSceneId == comp.Config.Id;
                        isPvw = !isPgm && _isPvwModeEnabled && _pvwSourceType == 9 && _pvwCompositeSceneId == comp.Config.Id;
                    }
                    else
                    {
                        var extra = GetExtraSourcesSnapshot().FirstOrDefault(x => string.Equals(x.Config.Id, tagId, StringComparison.OrdinalIgnoreCase));
                        if (extra != null)
                        {
                            name = extra.Config.Name;
                            preview = extra.PreviewBitmap;
                            isPgm = _activeSourceType == 10 && _activeExtraSource == extra;
                            isPvw = !isPgm && _isPvwModeEnabled && _pvwSourceType == 10 && _pvwExtraSource == extra;
                        }
                    }
                }

                if (!string.IsNullOrEmpty(name))
                    list.Add((num, name, preview, isPgm, isPvw));
            }
            return list;
        }

        private void ChkPvwMode_Changed(object sender, RoutedEventArgs e)
        {
            _isPvwModeEnabled = ChkPvwMode?.IsChecked == true;
            if (BtnPvwTake != null) BtnPvwTake.IsEnabled = _isPvwModeEnabled;
            if (BtnPvwAuto != null) BtnPvwAuto.IsEnabled = _isPvwModeEnabled;
            if (_isPvwModeEnabled && PreviewPvw != null && PreviewPvw.Source == null)
            {
                CueSourceToPvw(_pvwSourceType, _pvwSourceName, _pvwInput, _pvwScreen, _pvwWebcam, _pvwCompositeSceneId, _pvwExtraSource);
            }
            UpdateProgramSourceFlags();
            if (IsLoaded) SaveCurrentSettings();
        }

        #endregion


        private void BtnMatteSwatch_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button btn && btn.Tag is string hex)
            {
                SetMatteColorHex(hex);
            }
        }

        private void BtnMatteCustomColor_Click(object sender, RoutedEventArgs e)
        {
            using var dlg = new System.Windows.Forms.ColorDialog
            {
                FullOpen = true,
                Color = System.Drawing.Color.FromArgb(MatteR, MatteG, MatteB)
            };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                SetMatteColor(dlg.Color.R, dlg.Color.G, dlg.Color.B);
            }
        }

        public void SetMatteColorHex(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return;
            try
            {
                var c = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
                SetMatteColor(c.R, c.G, c.B);
            }
            catch { }
        }

        public void SetMatteColor(byte r, byte g, byte b)
        {
            MatteR = r;
            MatteG = g;
            MatteB = b;

            int y = ((66 * r + 129 * g + 25 * b + 128) >> 8) + 16;
            int u = ((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128;
            int v = ((112 * r - 94 * g - 18 * b + 128) >> 8) + 128;

            MatteY = (byte)Math.Clamp(y, 16, 235);
            MatteU = (byte)Math.Clamp(u, 16, 240);
            MatteV = (byte)Math.Clamp(v, 16, 240);

            UpdateMatteSwatchSelection();
            UpdateMiniPreviewsSynthetic();
            if (_activeSourceType == 2) UpdatePgmPreviewSynthetic();
            if (IsLoaded) SaveCurrentSettings();
        }

        private void UpdateMatteSwatchSelection()
        {
            if (MatteSwatchGrid == null) return;
            string currentHex = $"#{MatteR:X2}{MatteG:X2}{MatteB:X2}";
            bool matchedPreset = false;
            foreach (var child in MatteSwatchGrid.Children)
            {
                if (child is System.Windows.Controls.Button btn && btn.Tag is string tagHex)
                {
                    bool isSelected = string.Equals(tagHex, currentHex, StringComparison.OrdinalIgnoreCase);
                    if (isSelected) matchedPreset = true;
                    btn.BorderThickness = isSelected ? new Thickness(2.5) : new Thickness(1);
                    btn.BorderBrush = isSelected
                        ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0, 229, 255))
                        : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(102, 102, 102));
                }
            }

            if (BtnMatteCustomColor != null)
            {
                if (!matchedPreset)
                {
                    BtnMatteCustomColor.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(MatteR, MatteG, MatteB));
                    BtnMatteCustomColor.Foreground = (MatteR * 0.299 + MatteG * 0.587 + MatteB * 0.114) > 150
                        ? System.Windows.Media.Brushes.Black
                        : System.Windows.Media.Brushes.White;
                    BtnMatteCustomColor.BorderThickness = new Thickness(2.5);
                    BtnMatteCustomColor.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0, 229, 255));
                }
                else
                {
                    BtnMatteCustomColor.Background = (System.Windows.Media.Brush)FindResource("ButtonAltBg");
                    BtnMatteCustomColor.Foreground = (System.Windows.Media.Brush)FindResource("TextPrimary");
                    BtnMatteCustomColor.BorderThickness = new Thickness(1);
                    BtnMatteCustomColor.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(102, 102, 102));
                }
            }
        }

        private static readonly byte[,] SyntheticBarsUyvy = new byte[8, 4] {
            { 128, 235, 128, 235 }, { 44, 210, 171, 210 }, { 156, 170, 44, 170 }, { 74, 145, 84, 145 },
            { 182, 106, 172, 106 }, { 98, 81, 212, 81 }, { 212, 41, 114, 41 }, { 128, 16, 128, 16 }
        };

        /// <summary>Builds a 1080p UYVY frame for Color Bars (1) or Matte (2) for software outputs (NDI/SRT/etc).</summary>
        private static byte[] BuildSyntheticUyvy1080(int sourceType)
        {
            const int w = 1920, h = 1080, rowBytes = w * 2;
            byte[] frame = new byte[rowBytes * h];
            if (sourceType == 2)
            {
                for (int i = 0; i < frame.Length; i += 4)
                {
                    frame[i] = MatteU; frame[i + 1] = MatteY; frame[i + 2] = MatteV; frame[i + 3] = MatteY;
                }
            }
            else
            {
                for (int x = 0; x < w; x += 2)
                {
                    int bar = (x * 8) / w;
                    int o = x * 2;
                    frame[o] = SyntheticBarsUyvy[bar, 0]; frame[o + 1] = SyntheticBarsUyvy[bar, 1];
                    frame[o + 2] = SyntheticBarsUyvy[bar, 2]; frame[o + 3] = SyntheticBarsUyvy[bar, 3];
                }
                for (int y = 1; y < h; y++) Buffer.BlockCopy(frame, 0, frame, y * rowBytes, rowBytes);
            }
            return frame;
        }

        private void UpdatePgmPreviewSynthetic(bool force = true) => SourceManager.UpdatePgmPreviewSynthetic(this, force);


        private void UpdateMiniPreviewsSynthetic()
        {
            // Color Bars (Type 1)
            byte[] cbPixels = new byte[480 * 270 * 4];
            byte[,] colors = new byte[8, 3] {
                { 255, 255, 255 }, { 0, 255, 255 }, { 255, 255, 0 }, { 0, 255, 0 },
                { 255, 0, 255 }, { 0, 0, 255 }, { 255, 0, 0 }, { 0, 0, 0 }
            };
            for (int y = 0; y < 270; y++) {
                for (int x = 0; x < 480; x++) {
                    int barIndex = (x * 8) / 480;
                    int offset = (y * 480 + x) * 4;
                    cbPixels[offset] = colors[barIndex, 0];
                    cbPixels[offset+1] = colors[barIndex, 1];
                    cbPixels[offset+2] = colors[barIndex, 2];
                    cbPixels[offset+3] = 255;
                }
            }
            
            // Matte (Type 2)
            byte[] mPixels = new byte[480 * 270 * 4];
            byte r = MatteR, g = MatteG, b = MatteB;
            for (int i = 0; i < mPixels.Length; i += 4) {
                mPixels[i] = b; mPixels[i+1] = g; mPixels[i+2] = r; mPixels[i+3] = 255;
            }

            // Desktop (Type 4)
            // Desktop preview is updated independently by background thread.

            Application.Current.Dispatcher.BeginInvoke(() => {
                if (_bmpColorBars != null) _bmpColorBars.WritePixels(new System.Windows.Int32Rect(0, 0, 480, 270), cbPixels, 480 * 4, 0);
                if (_bmpMatte != null) _bmpMatte.WritePixels(new System.Windows.Int32Rect(0, 0, 480, 270), mPixels, 480 * 4, 0);
            });
        }



        internal static void ConvertUyvy1080ToBgra480(byte[] uyvy, byte[] bgra480)
            => SourceManager.ConvertUyvy1080ToBgra480(uyvy, bgra480);

        internal static void ConvertUyvy1080ToBgra1080(byte[] uyvy, byte[] bgra)
            => SourceManager.ConvertUyvy1080ToBgra1080(uyvy, bgra);

        internal static byte[] ConvertBgraToUyvy1080(byte[] bgra)
            => SourceManager.ConvertBgraToUyvy1080(bgra);

        internal static byte[] ConvertBgra1080ToUyvy1080(byte[] bgra)
            => SourceManager.ConvertBgra1080ToUyvy1080(bgra);

        internal static void ConvertBgra1080ToUyvy1080(byte[] bgra, byte[] uyvy)
            => SourceManager.ConvertBgra1080ToUyvy1080(bgra, uyvy);

        private static void WaitUntilNextFrameTick(long nextTick, CancellationToken token = default)
            => SourceManager.WaitUntilNextFrameTick(nextTick, token);

        private void StartDesktopCaptureLoop()
        {
            Task.Factory.StartNew(() =>
            {
                double ticksPerFrame = (double)Stopwatch.Frequency / 25.0;
                double nextTick = Stopwatch.GetTimestamp();
                int tickCount = 0;

                while (true)
                {
                    tickCount++;
                    bool updateIdleThumbs = (tickCount % 25) == 0;

                    try
                    {
                        for (int i = 0; i < DynamicScreens.Count; i++)
                        {
                            var vm = DynamicScreens[i];
                            bool isPgmScreen = _activeSourceType == 4 && _activeScreen == vm;
                            bool isCompositeScreen = IsSourceUsedInComposite(vm.DisplayName);
                            if (!isPgmScreen && !isCompositeScreen && (vm.IsHidden || !updateIdleThumbs))
                                continue;

                            var screen = vm.Screen;
                            var ctx = vm.Context;
                            int screenWidth = screen.Bounds.Width;
                            int screenHeight = screen.Bounds.Height;

                            if (ctx.ScreenBmp == null || ctx.ScreenBmp.Width != screenWidth || ctx.ScreenBmp.Height != screenHeight)
                            {
                                ctx.Dispose();
                                ctx.ScreenBmp = new System.Drawing.Bitmap(screenWidth, screenHeight);
                                ctx.ScreenG = System.Drawing.Graphics.FromImage(ctx.ScreenBmp);

                                ctx.Prev480Bmp = new System.Drawing.Bitmap(480, 270);
                                ctx.Prev480G = System.Drawing.Graphics.FromImage(ctx.Prev480Bmp);
                                ctx.Prev480G.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;

                                ctx.Pgm1080Bmp = new System.Drawing.Bitmap(1920, 1080);
                                ctx.Pgm1080G = System.Drawing.Graphics.FromImage(ctx.Pgm1080Bmp);
                                ctx.Pgm1080G.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                            }

                            // Capture screen
                            ctx.ScreenG.CopyFromScreen(screen.Bounds.X, screen.Bounds.Y, 0, 0, ctx.ScreenBmp.Size, System.Drawing.CopyPixelOperation.SourceCopy);

                            // Draw preview (480x270)
                            ctx.Prev480G.Clear(System.Drawing.Color.Black);
                            float prevScale = Math.Min(480f / screenWidth, 270f / screenHeight);
                            int pDrawW = (int)(screenWidth * prevScale);
                            int pDrawH = (int)(screenHeight * prevScale);
                            int pDrawX = (480 - pDrawW) / 2;
                            int pDrawY = (270 - pDrawH) / 2;
                            ctx.Prev480G.DrawImage(ctx.ScreenBmp, pDrawX, pDrawY, pDrawW, pDrawH);

                            var data480 = ctx.Prev480Bmp.LockBits(new System.Drawing.Rectangle(0, 0, 480, 270), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            System.Runtime.InteropServices.Marshal.Copy(data480.Scan0, ctx.Prev480Buffer, 0, ctx.Prev480Buffer.Length);
                            ctx.Prev480Bmp.UnlockBits(data480);

                            Application.Current.Dispatcher.BeginInvoke(() => {
                                vm.PreviewBitmap?.WritePixels(new System.Windows.Int32Rect(0, 0, 480, 270), ColorGradeEngine.ApplyToBgra480OrOriginal(vm.DisplayName, ctx.Prev480Buffer), 480 * 4, 0);
                            });

                            // Populate 1080p buffer when this screen is active on Program Output or used in Multi-Box
                            if (isPgmScreen || isCompositeScreen)
                            {
                                if (screenWidth == 1920 && screenHeight == 1080)
                                {
                                    var dataScreen = ctx.ScreenBmp.LockBits(new System.Drawing.Rectangle(0, 0, 1920, 1080), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                                    System.Runtime.InteropServices.Marshal.Copy(dataScreen.Scan0, ctx.Pgm1080Buffer, 0, ctx.Pgm1080Buffer.Length);
                                    ctx.ScreenBmp.UnlockBits(dataScreen);
                                }
                                else
                                {
                                    ctx.Pgm1080G.Clear(System.Drawing.Color.Black);
                                    float pgmScale = Math.Min(1920f / screenWidth, 1080f / screenHeight);
                                    int gDrawW = (int)(screenWidth * pgmScale);
                                    int gDrawH = (int)(screenHeight * pgmScale);
                                    int gDrawX = (1920 - gDrawW) / 2;
                                    int gDrawY = (1080 - gDrawH) / 2;
                                    ctx.Pgm1080G.DrawImage(ctx.ScreenBmp, gDrawX, gDrawY, gDrawW, gDrawH);

                                    var data1080 = ctx.Pgm1080Bmp.LockBits(new System.Drawing.Rectangle(0, 0, 1920, 1080), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                                    System.Runtime.InteropServices.Marshal.Copy(data1080.Scan0, ctx.Pgm1080Buffer, 0, ctx.Pgm1080Buffer.Length);
                                    ctx.Pgm1080Bmp.UnlockBits(data1080);
                                }

                                if (isPgmScreen)
                                {
                                    lock (_pgmLock)
                                    {
                                        if (_latestPgmFrame == null || _latestPgmFrame.Length != 1920 * 1080 * 4)
                                            _latestPgmFrame = new byte[1920 * 1080 * 4];
                                        Array.Copy(ctx.Pgm1080Buffer, _latestPgmFrame, _latestPgmFrame.Length);
                                    }

                                    Application.Current.Dispatcher.BeginInvoke(() => {
                                        if (_bmpOutput != null)
                                            WritePgmPreviewFrame(ctx.Prev480Buffer);
                                    });
                                }
                            }
                        }
                    }
                    catch { }

                    bool anyActiveScreen = (_activeSourceType == 4 && _activeScreen != null);
                    if (!anyActiveScreen)
                    {
                        for (int si = 0; si < DynamicScreens.Count; si++)
                        {
                            if (IsSourceUsedInComposite(DynamicScreens[si].DisplayName))
                            {
                                anyActiveScreen = true;
                                break;
                            }
                        }
                    }

                    if (!anyActiveScreen)
                    {
                        Thread.Sleep(40);
                        nextTick = Stopwatch.GetTimestamp();
                    }
                    else
                    {
                        nextTick += ticksPerFrame;
                        if (Stopwatch.GetTimestamp() - nextTick > Stopwatch.Frequency * 0.5)
                            nextTick = Stopwatch.GetTimestamp();
                        WaitUntilNextFrameTick((long)nextTick);
                    }
                }
            }, TaskCreationOptions.LongRunning);
        }

        // Pixel conversion helpers moved to SourceManager.cs

        public static _BMDDisplayMode ParseDisplayMode(string formatStr) => SourceManager.ParseDisplayMode(formatStr);

        private static void ScheduleSoftwareDeckLinkFrame(object inputFrame, IDeckLinkAudioInputPacket audioPacket, float inputVolume)
            => SourceManager.ScheduleSoftwareDeckLinkFrame(inputFrame, audioPacket, inputVolume);

        private void InitializeDynamicRouting(DeckLinkDeviceInfo outInfo, System.Collections.Generic.List<SelectedInputConfig> selectedInputs, System.Windows.Media.Imaging.WriteableBitmap bmpOutput, string outputFormat = "1080i 50")
        {
            string? decklinkWarning = null;
            List<IDeckLink> mtaLinks = new List<IDeckLink>();
            try
            {
                IDeckLinkIterator iterator = new CDeckLinkIterator();
                while (true)
                {
                    iterator.Next(out IDeckLink dl);
                    if (dl == null) break;
                    mtaLinks.Add(dl);
                }
            }
            catch (Exception ex)
            {
                Log("MTA CDeckLinkIterator error: " + ex.Message);
                decklinkWarning = "DeckLink driver/COM error — running in Software Mode.";
            }

            IDeckLink GetLink(DeckLinkDeviceInfo info)
            {
                if (info == null || info.Index < 0 || info.Index >= mtaLinks.Count) return null;
                return mtaLinks[info.Index];
            }

            IDeckLink outLink = GetLink(outInfo);
            if (outLink != null)
            {
                try
                {
                    var outDev = new DeckLinkDevice(outLink, "Output");
                    if (outDev.StartPlayback(ParseDisplayMode(outputFormat)))
                    {
                        _activeOutput = outDev;
                    }
                    else
                    {
                        _activeOutput = null;
                        decklinkWarning = "DeckLink Output incompatible with driver — running in Software Mode.";
                    }
                }
                catch (Exception ex)
                {
                    _activeOutput = null;
                    Log("DeckLink Output init COM error: " + ex.Message);
                    decklinkWarning = "DeckLink Output COM error — running in Software Mode.";
                }
            }
            else
            {
                _activeOutput = null;
                Log("No physical output selected (None).");
            }
            
            Application.Current.Dispatcher.Invoke(() => DynamicInputs.Clear());
            _activeInput = null;

            var settings = AppSettings.Load();

            int inputIndex = 1;
            foreach (var inCfg in selectedInputs)
            {
                var roleName = "Input " + inputIndex;
                inputIndex++;
                
                var dl = GetLink(inCfg.Device);
                if (dl == null) continue; // Skip if 'None' or invalid
                
                if (outLink != null && dl == outLink) continue; // Skip output device

                DeckLinkInputViewModel vm = null;
                Application.Current.Dispatcher.Invoke(() => {
                    vm = new DeckLinkInputViewModel(roleName);
                    vm.PreviewBitmap = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                    
                    if (settings.InputAudioLevels.ContainsKey(roleName)) vm.AudioLevel = settings.InputAudioLevels[roleName];
                    if (settings.InputAudioStates.ContainsKey(roleName)) vm.AudioStateIndex = (int)settings.InputAudioStates[roleName];
                    
                    DynamicInputs.Add(vm);
                    
                    var template = (DataTemplate)Application.Current.MainWindow.FindResource("InputTileTemplate");
                    var tile = (UIElement)template.LoadContent();
                    if (tile is FrameworkElement fe) fe.DataContext = vm;
                    
                    var window = (MainWindow)Application.Current.MainWindow;
                    window.SwitcherPanel.Children.Insert(DynamicInputs.Count - 1, tile);
                });

                try
                {
                    var inputDev = new DeckLinkDevice(dl, roleName);
                    vm.Device = inputDev;
                    
                    inputDev.PreviewBitmap = vm.PreviewBitmap;
                    inputDev.OnVideoAndAudioArrived = (frame, audio) => 
                    {
                        if (_activeSourceType == 0 && _activeInput == inputDev)
                        {
                            if (_activeOutput != null)
                            {
                                _activeOutput.ScheduleFrame(frame, audio, inputDev.AudioLevel);
                            }
                            else
                            {
                                ScheduleSoftwareDeckLinkFrame(frame, audio, inputDev.AudioLevel);
                            }
                        }
                    };
                    inputDev.OnPreviewBufferUpdated = (buf) => 
                    { 
                        if (_activeSourceType == 0 && _activeInput == inputDev)
                        {
                            WritePgmPreviewFrame(buf);
                        }
                    };
                    inputDev.OnAudioLevelArrived = (l, r) => { Application.Current.Dispatcher.BeginInvoke(() => { vm.AudioL = l; vm.AudioR = r; }); };

                    string formatStr = inCfg.Format ?? "Auto (Detect)";
                    bool autoDetect = formatStr.StartsWith("Auto");
                    _BMDDisplayMode mode = ParseDisplayMode(formatStr);
                    if (!inputDev.StartCapture(mode, autoDetect))
                    {
                        decklinkWarning ??= $"DeckLink {roleName} failed to start (driver/COM mismatch).";
                    }
                    else if (_activeInput == null)
                    {
                        _activeInput = inputDev;
                        if (_activeSourceType == 0)
                        {
                            ActiveInputName = roleName;
                            Application.Current.Dispatcher.BeginInvoke(new Action(UpdateProgramSourceFlags));
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log($"DeckLink {roleName} init error: {ex.Message}");
                    decklinkWarning ??= $"DeckLink {roleName} COM error — skipped.";
                }
            }

            _syntheticCts?.Cancel();
            _syntheticCts = new CancellationTokenSource();
            var token = _syntheticCts.Token;

            Task.Factory.StartNew(() =>
            {
                var timing = OutputVideoTiming.Current;
                double frameIntervalTicks = (double)Stopwatch.Frequency / timing.Fps;
                double nextFrameTick = Stopwatch.GetTimestamp();
                int compositeThumbTick = 0;
                long synthFrameIdx = 0;
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        if (_activeSourceType == 1 || _activeSourceType == 2 || _activeSourceType == 3 || _activeSourceType == 4 || _activeSourceType == 5 || _activeSourceType == 6 || _activeSourceType == 7 || _activeSourceType == 8 || _activeSourceType == 9 || _activeSourceType == 10 || _activeSourceType == 11 || _activeSourceType == 12 || _activeSourceType == 13 || _activeSourceType == 14)
                        {
                            if (_activeSourceType == 9)
                            {
                                RefreshCompositeFrame(true);
                            }
                            else if (_activeSourceType == 10 && _activeExtraSource?.Config.Kind == "ChromaKey")
                            {
                                RefreshChromaKeySingle(_activeExtraSource, true);
                                RefreshAllChromaKeyThumbnails(ref compositeThumbTick);
                                RefreshAllInputRoiThumbnails();
                            }
                            else if (_activeSourceType == 10 && _activeExtraSource?.Config.Kind == "InputRoi")
                            {
                                RefreshInputRoiSingle(_activeExtraSource, true);
                                RefreshAllInputRoiThumbnails();
                                RefreshAllChromaKeyThumbnails(ref compositeThumbTick);
                            }
                            else
                            {
                                // Keep _latestPgmFrame fresh without redrawing static Color Bars / Matte every frame
                                UpdatePgmPreviewSynthetic(force: false);
                                if (++compositeThumbTick >= 15)
                                {
                                    compositeThumbTick = 0;
                                    RefreshAllChromaKeyThumbnails(ref compositeThumbTick, force: true);
                                    RefreshAllInputRoiThumbnails(force: true);
                                }
                            }

                            if (_activeOutput != null)
                            {
                                _activeOutput.ScheduleSyntheticFrame(_activeSourceType);
                            }
                            else
                            {
                                uint audioSampleCount = OutputVideoTiming.Current.GetAudioSamplesForFrame(synthFrameIdx++);
                                IntPtr modifiedAudioBuffer = MainWindow.MixAudio(audioSampleCount, MainWindow.ActiveSourceType, MainWindow.ActiveInputName, "synthetic-software-output");
                                if (modifiedAudioBuffer != IntPtr.Zero)
                                {
                                    byte[]? uyvyBytes = null;
                                    if (OutputManager.HasAnyActiveVideoOutput())
                                    {
                                        if (_activeSourceType == 6 && LatestYouTubeUyvy != null)
                                        {
                                            lock (MainWindow._pgmLock)
                                            {
                                                uyvyBytes = (byte[])LatestYouTubeUyvy.Clone();
                                            }
                                        }
                                        else if (_activeSourceType == 11 && LatestSrtUyvy != null)
                                        {
                                            lock (MainWindow._pgmLock)
                                            {
                                                uyvyBytes = (byte[])LatestSrtUyvy.Clone();
                                            }
                                        }
                                        else if (_activeSourceType == 12 && LatestReplayUyvy != null)
                                        {
                                            lock (MainWindow._pgmLock)
                                            {
                                                uyvyBytes = (byte[])LatestReplayUyvy.Clone();
                                            }
                                        }
                                        else if (_activeSourceType == 13 && LatestSpout2Uyvy != null)
                                        {
                                            lock (MainWindow._pgmLock)
                                            {
                                                uyvyBytes = (byte[])LatestSpout2Uyvy.Clone();
                                            }
                                        }
                                        else if (_activeSourceType == 14 && LatestOmtUyvy != null)
                                        {
                                            lock (MainWindow._pgmLock)
                                            {
                                                uyvyBytes = (byte[])LatestOmtUyvy.Clone();
                                            }
                                        }
                                        else if (_activeSourceType == 8 && LatestNdiUyvy != null)
                                        {
                                            lock (MainWindow._pgmLock)
                                            {
                                                uyvyBytes = (byte[])LatestNdiUyvy.Clone();
                                            }
                                        }
                                        else if (_activeSourceType == 7 && LatestHtmlSourceUyvy != null)
                                        {
                                            lock (MainWindow._pgmLock)
                                            {
                                                uyvyBytes = (byte[])LatestHtmlSourceUyvy.Clone();
                                            }
                                        }
                                        else if (_activeSourceType == 9 && LatestCompositeUyvy != null)
                                        {
                                            lock (MainWindow._pgmLock)
                                            {
                                                uyvyBytes = (byte[])LatestCompositeUyvy.Clone();
                                            }
                                        }
                                        else if (_activeSourceType == 10 && LatestExtraSourceUyvy != null)
                                        {
                                            lock (MainWindow._pgmLock)
                                            {
                                                uyvyBytes = (byte[])LatestExtraSourceUyvy.Clone();
                                            }
                                        }
                                        else if (_activeSourceType == 3 && LatestMediaCompositeUyvy != null)
                                        {
                                            lock (MainWindow._pgmLock)
                                            {
                                                uyvyBytes = (byte[])LatestMediaCompositeUyvy.Clone();
                                            }
                                        }
                                        else if (_activeSourceType == 1 || _activeSourceType == 2)
                                        {
                                            uyvyBytes = BuildSyntheticUyvy1080(_activeSourceType);
                                        }
                                        else
                                        {
                                            lock (MainWindow._pgmLock)
                                            {
                                                if (_latestPgmFrame != null && _latestPgmFrame.Length == 1920 * 1080 * 4) uyvyBytes = ConvertBgra1080ToUyvy1080(_latestPgmFrame);
                                                else if (_latestPgmFrame != null) uyvyBytes = ConvertBgraToUyvy1080(_latestPgmFrame);
                                            }
                                        }
                                        ApplyLogoOverlayUyvy(uyvyBytes);
                                    }
                                    OutputProgramAudioAndVideo(modifiedAudioBuffer, audioSampleCount, uyvyBytes);
                                    System.Runtime.InteropServices.Marshal.FreeCoTaskMem(modifiedAudioBuffer);
                                }
                            }
                        }
                        else if (_isCompositeEditorOpen || ++compositeThumbTick >= 6)
                        {
                            compositeThumbTick = 0;
                            RefreshCompositeFrame(false);
                            RefreshAllChromaKeyThumbnails(ref compositeThumbTick, force: true);
                            RefreshAllInputRoiThumbnails(force: true);
                        }
                        else
                        {
                            RefreshAllChromaKeyEditorsOnly();
                            RefreshAllInputRoiEditorsOnly();
                        }
                        frameIntervalTicks = (double)Stopwatch.Frequency / OutputVideoTiming.Current.Fps;
                        nextFrameTick += frameIntervalTicks;
                        if (Stopwatch.GetTimestamp() - nextFrameTick > Stopwatch.Frequency * 0.5)
                        {
                            nextFrameTick = Stopwatch.GetTimestamp();
                        }
                        WaitUntilNextFrameTick((long)nextFrameTick, token);
                    }
                    catch (OperationCanceledException) { break; }
                    catch { }
                }
            }, token, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                ApplySavedSourceOrder();
                ApplySavedHiddenSources();
                SwitcherPanel.IsEnabled = true;
                CmbOutput.IsEnabled = true;
                if (CmbOutputFormat != null) CmbOutputFormat.IsEnabled = true;
                InputSelectorsControl.IsEnabled = true;
                BtnApplySettings.IsEnabled = false;
                StartPendingSourceRestore();
                bool hasAnyHardware = _activeOutput != null || DynamicInputs.Count > 0;
                if (!string.IsNullOrEmpty(decklinkWarning))
                {
                    TxtStatus.Text = decklinkWarning;
                }
                else
                {
                    TxtStatus.Text = hasAnyHardware ? "Running!" : "Running (None selected)";
                }
                if (_activeInput == null && _activeSourceType == 0)
                {
                    ClearPgmPreview();
                }
            }));
        }

    }
}
