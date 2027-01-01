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
        private DateTime? _recordStartUtc;
        private DateTime? _isoRecordStartUtc;
        private DateTime? _streamStartUtc;
        private DateTime? _stream2StartUtc;
        private DateTime? _fbStartUtc;
        private DateTime? _srtStartUtc;
        private DateTime? _ndiStartUtc;
        private DateTime? _vcamStartUtc;
        private System.Windows.Threading.DispatcherTimer? _telemetryTimer;
        private bool _ftbBlinkPhase = false;
        private bool _deckLinkSettingsExpanded = true;
        private bool _dskOverlaysBarExpanded = true;
        private bool _cgLogoTabsExpanded = true;
        private bool _toolsToolbarExpanded = true;
        private readonly System.Collections.Generic.HashSet<string> _hiddenOutputKeys = new(StringComparer.OrdinalIgnoreCase);

        internal void SetDeckLinkSettingsExpanded(bool expanded, bool save = true)
        {
            _deckLinkSettingsExpanded = expanded;
            if (PnlDeckLinkSettingsBody != null)
                PnlDeckLinkSettingsBody.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            if (BtnToggleDeckLinkSettings != null)
                BtnToggleDeckLinkSettings.Content = expanded ? "▾" : "▸";
            if (save) SaveCurrentSettings();
        }

        private void BtnToggleDeckLinkSettings_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            SetDeckLinkSettingsExpanded(!_deckLinkSettingsExpanded, save: true);
        }

        internal void SetDskOverlaysBarExpanded(bool expanded, bool save = true)
        {
            _dskOverlaysBarExpanded = expanded;
            if (PnlDskOverlaysBarBody != null)
                PnlDskOverlaysBarBody.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            if (BtnToggleDskOverlaysBar != null)
                BtnToggleDskOverlaysBar.Content = expanded ? "▾" : "▸";
            if (TxtDskOverlaysBarHeader != null)
                TxtDskOverlaysBarHeader.Text = expanded
                    ? "✦ DSK OVERLAYS"
                    : "✦ DSK OVERLAYS  (Ticker · Breaking · Clock · L3RD · Scoreboard · PiP · EQ · Draw · QR · Credits · LIVE · Location)";
            if (save) SaveCurrentSettings();
        }

        private void BtnToggleDskOverlaysBar_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            SetDskOverlaysBarExpanded(!_dskOverlaysBarExpanded, save: true);
        }

        internal void SetCgLogoTabsExpanded(bool expanded, bool save = true)
        {
            _cgLogoTabsExpanded = expanded;
            if (PnlCgLogoTabsBody != null)
                PnlCgLogoTabsBody.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            if (BtnExpandCgLogoTabs != null)
                BtnExpandCgLogoTabs.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
            if (save) SaveCurrentSettings();
        }

        private void BtnToggleCgLogoTabs_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            SetCgLogoTabsExpanded(!_cgLogoTabsExpanded, save: true);
        }

        internal void SetToolsToolbarExpanded(bool expanded, bool save = true)
        {
            _toolsToolbarExpanded = expanded;
            if (PnlToolsToolbar != null)
                PnlToolsToolbar.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            if (BtnToggleToolsToolbar != null)
                BtnToggleToolsToolbar.Content = expanded ? "▾" : "▸";
            if (save) SaveCurrentSettings();
        }

        private SystemHealthWindow? _systemHealthWindow;

        private void BtnSystemHealth_Click(object sender, RoutedEventArgs e)
        {
            if (_systemHealthWindow != null && _systemHealthWindow.IsLoaded)
            {
                BringWindowToFront(_systemHealthWindow);
                return;
            }
            _systemHealthWindow = new SystemHealthWindow(() =>
            {
                double cpu = 0;
                try { if (_cpuCounter != null) cpu = _cpuCounter.NextValue(); } catch { }
                int activeInputs = DynamicInputs.Count(d => d.Device != null && d.Device.HasValidSignal);
                int activeDsks = DskLayerOrderManager.DefaultOrder.Count(IsDskLayerGroupLive);
                return new HealthSnapshot
                {
                    CpuPercent = cpu,
                    ActivePgmSource = TxtPgmActiveSource?.Text ?? ActiveInputName ?? "Idle",
                    OutputFormatLabel = CmbOutputFormat?.SelectedItem?.ToString() ?? $"1080p{OutputVideoTiming.Current.RoundedFps}",
                    AudioLevelL = AudioOutputL?.Value ?? 0,
                    AudioLevelR = AudioOutputR?.Value ?? 0,
                    RecordDirectory = TxtRecordingDirectory?.Text?.Trim() ?? "",
                    ActiveInputsCount = activeInputs,
                    TotalInputsCount = DynamicInputs.Count,
                    ActiveDskCount = activeDsks,
                    WebRemoteRunning = _webRemoteServer?.IsRunning == true,
                    WebRemotePort = _webRemoteServer?.Port ?? 25000,
                    DeckLinkOutActive = CmbOutput?.SelectedItem is DeckLinkDeviceInfo d && !string.IsNullOrWhiteSpace(d.DisplayName) && !d.DisplayName.StartsWith("None", StringComparison.OrdinalIgnoreCase)
                };
            });
            _systemHealthWindow.Owner = this;
            _systemHealthWindow.Closed += (_, __) => _systemHealthWindow = null;
            _systemHealthWindow.Show();
        }

        private void BtnToggleToolsToolbar_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            SetToolsToolbarExpanded(!_toolsToolbarExpanded, save: true);
        }

        private System.Collections.Generic.List<(Border Card, string Key, string Title)> GetAllRemovableOutputCards()
        {
            var list = new System.Collections.Generic.List<(Border, string, string)>();
            void addCard(Border? b, string? explicitKey = null)
            {
                if (b == null) return;
                string title = FindFirstTextBlockText(b) ?? explicitKey ?? "Output";
                string key = !string.IsNullOrWhiteSpace(explicitKey) ? explicitKey : title;
                list.Add((b, key, title));
            }

            addCard(CardWebRemote, "WEB REMOTE & TALLY");
            addCard(CardVirtualCam, "VIRTUAL CAMERA");
            addCard(CardInstantReplay, "INSTANT REPLAY");

            if (OutputsCardsPanel != null)
            {
                foreach (var child in OutputsCardsPanel.Children)
                {
                    if (child is Border card)
                    {
                        addCard(card);
                    }
                }
            }
            return list;
        }

        private static string? FindFirstTextBlockText(DependencyObject root)
        {
            int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            if (count == 0 && root is Border b && b.Child != null)
                return FindFirstTextBlockText(b.Child);
            if (count == 0 && root is Panel p)
            {
                foreach (UIElement c in p.Children)
                {
                    if (c is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text)) return tb.Text.Trim();
                    var nested = FindFirstTextBlockText(c);
                    if (!string.IsNullOrWhiteSpace(nested)) return nested;
                }
                return null;
            }
            for (int i = 0; i < count; i++)
            {
                var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (c is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text)) return tb.Text.Trim();
                var nested = FindFirstTextBlockText(c);
                if (!string.IsNullOrWhiteSpace(nested)) return nested;
            }
            return null;
        }

        internal void InitializeOutputCardRemoveButtons()
        {
            foreach (var (card, key, title) in GetAllRemovableOutputCards())
            {
                if (!(card.Child is Grid existingHost && Equals(existingHost.Tag, "OutputCardHost")))
                {
                    var inner = card.Child;
                    card.Child = null;
                    var host = new Grid { Tag = "OutputCardHost" };
                    if (inner != null)
                    {
                        // Give header row right clearance so ● OFFLINE status never overlaps the ✕ button
                        if (inner is StackPanel sp && sp.Children.Count > 0 && sp.Children[0] is FrameworkElement hdr)
                        {
                            var m = hdr.Margin;
                            hdr.Margin = new Thickness(m.Left, m.Top, Math.Max(m.Right, 24), m.Bottom);
                        }
                        host.Children.Add(inner);
                    }

                    string capturedKey = key;
                    string capturedTitle = title;
                    Border capturedCard = card;
                    var btnRemove = new Button
                    {
                        Tag = "OutputRemoveBtn",
                        Content = "✕",
                        Width = 19,
                        Height = 19,
                        Padding = new Thickness(0),
                        FontSize = 9.5,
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
                        ToolTip = $"Remove '{title}' (re-add anytime from + Add Output)"
                    };
                    btnRemove.Click += (_, ev) =>
                    {
                        ev.Handled = true;
                        _hiddenOutputKeys.Add(capturedKey);
                        capturedCard.Visibility = Visibility.Collapsed;
                        UpdateAddOutputButtonLabel();
                        SaveCurrentSettings();
                        if (TxtStatus != null)
                            TxtStatus.Text = $"Removed '{capturedTitle}' (re-add from + Add Output)";
                    };
                    host.Children.Add(btnRemove);
                    card.Child = host;
                }

                card.Visibility = _hiddenOutputKeys.Contains(key) ? Visibility.Collapsed : Visibility.Visible;
            }
            UpdateAddOutputButtonLabel();
        }

        private void UpdateAddOutputButtonLabel()
        {
            var allCards = GetAllRemovableOutputCards();
            if (BtnAddOutputMenu != null)
            {
                int hiddenCount = allCards.Count(x => x.Card.Visibility != Visibility.Visible);
                BtnAddOutputMenu.Content = hiddenCount > 0 ? $"+ Add Output ({hiddenCount}) ▾" : "+ Add Output ▾";
            }
            if (PnlStreamResilienceOptions != null)
            {
                bool anyStreamCardVisible = allCards.Any(x =>
                    x.Card.Visibility == Visibility.Visible &&
                    (x.Key.Contains("YOUTUBE", StringComparison.OrdinalIgnoreCase) ||
                     x.Key.Contains("FACEBOOK", StringComparison.OrdinalIgnoreCase) ||
                     x.Key.Contains("SRT OUTPUT", StringComparison.OrdinalIgnoreCase)));
                PnlStreamResilienceOptions.Visibility = anyStreamCardVisible ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void BtnAddOutputMenu_Click(object sender, RoutedEventArgs e)
        {
            if (BtnAddOutputMenu?.ContextMenu == null) return;
            var menu = BtnAddOutputMenu.ContextMenu;
            menu.Items.Clear();

            var darkBg = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(29, 34, 48));
            var accentFg = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(147, 197, 253));
            var hiddenCards = GetAllRemovableOutputCards().Where(x => x.Card.Visibility != Visibility.Visible).ToList();

            if (hiddenCards.Count == 0)
            {
                menu.Items.Add(new MenuItem
                {
                    Header = "All outputs are visible",
                    IsEnabled = false,
                    Background = darkBg,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184))
                });
            }
            else
            {
                menu.Items.Add(new MenuItem
                {
                    Header = $"— RESTORE OUTPUTS ({hiddenCards.Count}) —",
                    IsEnabled = false,
                    FontSize = 10,
                    FontWeight = FontWeights.Bold,
                    Background = darkBg,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184))
                });

                foreach (var (card, key, title) in hiddenCards)
                {
                    var capturedCard = card;
                    var capturedKey = key;
                    var capturedTitle = title;
                    var item = new MenuItem
                    {
                        Header = "↩  " + capturedTitle,
                        Background = darkBg,
                        Foreground = System.Windows.Media.Brushes.White
                    };
                    item.Click += (_, __) =>
                    {
                        _hiddenOutputKeys.Remove(capturedKey);
                        capturedCard.Visibility = Visibility.Visible;
                        UpdateAddOutputButtonLabel();
                        SaveCurrentSettings();
                        if (TxtStatus != null) TxtStatus.Text = $"Restored '{capturedTitle}'";
                    };
                    menu.Items.Add(item);
                }

                if (hiddenCards.Count > 1)
                {
                    menu.Items.Add(new Separator());
                    var restoreAll = new MenuItem
                    {
                        Header = "↩  Restore All Outputs",
                        FontWeight = FontWeights.SemiBold,
                        Background = darkBg,
                        Foreground = accentFg
                    };
                    restoreAll.Click += (_, __) =>
                    {
                        foreach (var (card, key, _) in hiddenCards)
                        {
                            _hiddenOutputKeys.Remove(key);
                            card.Visibility = Visibility.Visible;
                        }
                        UpdateAddOutputButtonLabel();
                        SaveCurrentSettings();
                        if (TxtStatus != null) TxtStatus.Text = "Restored all output cards.";
                    };
                    menu.Items.Add(restoreAll);
                }
            }

            menu.PlacementTarget = BtnAddOutputMenu;
            menu.IsOpen = true;
        }

        private void EnsureTelemetryTimer()
        {
            if (_telemetryTimer != null) return;
            _telemetryTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(500)
            };
            _telemetryTimer.Tick += TelemetryTimer_Tick;
            _telemetryTimer.Start();
        }

        private void TelemetryTimer_Tick(object? sender, EventArgs e)
        {
            if (LclRecorder.IsRecording)
            {
                _recordStartUtc ??= DateTime.UtcNow;
                var elapsed = DateTime.UtcNow - _recordStartUtc.Value;
                if (BtnRecord != null) BtnRecord.Content = $"■ STOP REC  {elapsed:hh\\:mm\\:ss}";
            }
            else if (_recordStartUtc.HasValue)
            {
                _recordStartUtc = null;
                ApplyOutputButtonStyle(BtnRecord, false, "STOP RECORDING", "START RECORDING");
                UpdateRecordingModeUiState();
            }
            UpdateRecordCardTelemetry();

            if (IsoRecorder.IsRecording)
            {
                _isoRecordStartUtc ??= DateTime.UtcNow;
                var elapsed = DateTime.UtcNow - _isoRecordStartUtc.Value;
                if (BtnIsoRecord != null) BtnIsoRecord.Content = $"■ STOP ISO  {elapsed:hh\\:mm\\:ss}";
            }
            else if (_isoRecordStartUtc.HasValue)
            {
                _isoRecordStartUtc = null;
                ApplyOutputButtonStyle(BtnIsoRecord, false, "STOP ISO REC", "START ISO REC");
                UpdateIsoUiLockedState();
            }
            UpdateIsoRecordCardTelemetry();

            if (YtStreamer.IsStreaming)
            {
                _streamStartUtc ??= DateTime.UtcNow;
                var elapsed = DateTime.UtcNow - _streamStartUtc.Value;
                if (BtnStream != null) BtnStream.Content = $"■ STOP STREAM  {elapsed:hh\\:mm\\:ss}";
            }
            else if (_streamStartUtc.HasValue)
            {
                _streamStartUtc = null;
                ApplyOutputButtonStyle(BtnStream, false, "STOP STREAM", "START STREAM");
            }
            UpdateStreamCardTelemetry(YtStreamer, TxtStreamStatus, TxtStreamTelemetry);

            if (YtStreamer2.IsStreaming)
            {
                _stream2StartUtc ??= DateTime.UtcNow;
                var elapsed = DateTime.UtcNow - _stream2StartUtc.Value;
                if (BtnStream2 != null) BtnStream2.Content = $"■ STOP STREAM 2  {elapsed:hh\\:mm\\:ss}";
            }
            else if (_stream2StartUtc.HasValue)
            {
                _stream2StartUtc = null;
                ApplyOutputButtonStyle(BtnStream2, false, "STOP STREAM 2", "START STREAM 2");
            }
            UpdateStreamCardTelemetry(YtStreamer2, TxtStream2Status, TxtStream2Telemetry);

            if (FbStreamer.IsStreaming)
            {
                _fbStartUtc ??= DateTime.UtcNow;
                var elapsed = DateTime.UtcNow - _fbStartUtc.Value;
                if (BtnFbStream != null) BtnFbStream.Content = $"■ STOP FB STREAM  {elapsed:hh\\:mm\\:ss}";
            }
            else if (_fbStartUtc.HasValue)
            {
                _fbStartUtc = null;
                ApplyOutputButtonStyle(BtnFbStream, false, "STOP FB STREAM", "START FB STREAM");
            }
            UpdateStreamCardTelemetry(FbStreamer, TxtFbStreamStatus, TxtFbStreamTelemetry);

            if (SrtOut.IsStreaming)
            {
                _srtStartUtc ??= DateTime.UtcNow;
                var elapsed = DateTime.UtcNow - _srtStartUtc.Value;
                if (BtnSrt != null) BtnSrt.Content = $"■ STOP SRT  {elapsed:hh\\:mm\\:ss}";
            }
            else if (_srtStartUtc.HasValue)
            {
                _srtStartUtc = null;
                UpdateSrtUiState(false);
            }
            UpdateSrtOutCardTelemetry();

            if (NdiOut.IsRunning)
            {
                _ndiStartUtc ??= DateTime.UtcNow;
                var elapsed = DateTime.UtcNow - _ndiStartUtc.Value;
                if (BtnNdi != null) BtnNdi.Content = $"■ STOP NDI  {elapsed:hh\\:mm\\:ss}";
            }
            else if (_ndiStartUtc.HasValue)
            {
                _ndiStartUtc = null;
                ApplyOutputButtonStyle(BtnNdi, false, "STOP NDI", "START NDI");
            }

            if (VirtualCamOut.IsRunning)
            {
                _vcamStartUtc ??= DateTime.UtcNow;
                var elapsed = DateTime.UtcNow - _vcamStartUtc.Value;
                if (BtnVirtualCam != null) BtnVirtualCam.Content = $"■ STOP VIRTUAL CAM  {elapsed:hh\\:mm\\:ss}";
            }
            else if (_vcamStartUtc.HasValue)
            {
                _vcamStartUtc = null;
                ApplyOutputButtonStyle(BtnVirtualCam, false, "STOP VIRTUAL CAM", "START VIRTUAL CAM");
                if (TxtVirtualCamStatus != null)
                {
                    TxtVirtualCamStatus.Text = "● OFFLINE";
                    TxtVirtualCamStatus.Foreground = System.Windows.Media.Brushes.Gray;
                }
            }

            UpdateFtbButtonState(toggleBlink: true);
            UpdateReplayTelemetry();
        }

        private void ChkStreamResilience_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            bool autoRec = ChkStreamAutoReconnect?.IsChecked == true;
            bool abr = ChkStreamAdaptiveBitrate?.IsChecked == true;

            YtStreamer.AutoReconnectEnabled = autoRec;
            YtStreamer2.AutoReconnectEnabled = autoRec;
            FbStreamer.AutoReconnectEnabled = autoRec;
            SrtOut.AutoReconnectEnabled = autoRec;

            YtStreamer.AdaptiveBitrateEnabled = abr;
            YtStreamer2.AdaptiveBitrateEnabled = abr;
            FbStreamer.AdaptiveBitrateEnabled = abr;
            SrtOut.AdaptiveBitrateEnabled = abr;

            var settings = AppSettings.Load();
            settings.StreamAutoReconnect = autoRec;
            settings.StreamAdaptiveBitrate = abr;
            settings.Save();
        }

        private bool _updatingHardwareEncoderUi = false;

        private void InitializeHardwareEncoderUi(string? savedMode)
        {
            string mode = string.IsNullOrWhiteSpace(savedMode) ? "Auto" : savedMode.Trim();
            HardwareEncoderManager.PreferredMode = mode;

            _updatingHardwareEncoderUi = true;
            try
            {
                if (CmbHardwareEncoder != null)
                {
                    int match = 0;
                    for (int i = 0; i < CmbHardwareEncoder.Items.Count; i++)
                    {
                        if (CmbHardwareEncoder.Items[i] is System.Windows.Controls.ComboBoxItem cbi &&
                            string.Equals(cbi.Tag?.ToString(), mode, StringComparison.OrdinalIgnoreCase))
                        {
                            match = i;
                            break;
                        }
                    }
                    CmbHardwareEncoder.SelectedIndex = match;
                }
            }
            finally { _updatingHardwareEncoderUi = false; }

            HardwareEncoderManager.ProbeFinished += () => Dispatcher.BeginInvoke(RefreshHardwareEncoderStatusUi);
            HardwareEncoderManager.SessionsChanged += () => Dispatcher.BeginInvoke(RefreshHardwareEncoderStatusUi);
            _ = HardwareEncoderManager.ProbeAsync();
            RefreshHardwareEncoderStatusUi();
        }

        private void RefreshHardwareEncoderStatusUi()
        {
            if (TxtHardwareEncoderStatus == null) return;
            TxtHardwareEncoderStatus.Text = HardwareEncoderManager.GetStatusBadgeText();
            string eff = HardwareEncoderManager.GetEffectiveEncoder();
            TxtHardwareEncoderStatus.Foreground = new System.Windows.Media.SolidColorBrush(
                !HardwareEncoderManager.ProbeCompleted && !string.Equals(HardwareEncoderManager.PreferredMode, "CPU", StringComparison.OrdinalIgnoreCase)
                    ? System.Windows.Media.Color.FromRgb(251, 191, 36)
                    : eff != "CPU"
                        ? System.Windows.Media.Color.FromRgb(74, 222, 128)
                        : System.Windows.Media.Color.FromRgb(148, 163, 184));
        }

        private void CmbHardwareEncoder_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_updatingHardwareEncoderUi || CmbHardwareEncoder?.SelectedItem is not System.Windows.Controls.ComboBoxItem cbi)
                return;
            string mode = cbi.Tag?.ToString() ?? "Auto";
            HardwareEncoderManager.PreferredMode = mode;
            RefreshHardwareEncoderStatusUi();
            if (IsLoaded && !_isLoadingSettings)
            {
                var settings = AppSettings.Load();
                settings.HardwareEncoderMode = mode;
                settings.Save();
            }
        }

        private void RefreshShowProfileButtonLabel(string? profileName = null)
        {
            if (BtnShowProfiles == null) return;
            string name = string.IsNullOrWhiteSpace(profileName)
                ? (AppSettings.Load().ActiveShowProfileName ?? "Default")
                : profileName.Trim();
            if (string.IsNullOrWhiteSpace(name)) name = "Default";
            BtnShowProfiles.Content = $"🎬 Show: {name} ▾";
        }

        private void BtnShowProfiles_Click(object sender, RoutedEventArgs e)
        {
            var cm = new System.Windows.Controls.ContextMenu
            {
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 29, 44)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248))
            };

            string activeName = AppSettings.Load().ActiveShowProfileName ?? "Default";
            var profiles = ShowProfileManager.ListProfiles();
            var liveOutputs = GetActiveLiveOutputs();
            bool isLive = liveOutputs.Count > 0;

            if (isLive)
            {
                cm.Items.Add(new System.Windows.Controls.MenuItem
                {
                    Header = $"⛔ LIVE ({string.Join(", ", liveOutputs)}) — Stop outputs to switch shows",
                    IsEnabled = false,
                    FontWeight = FontWeights.Bold,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 113, 113))
                });
                cm.Items.Add(new System.Windows.Controls.Separator());
            }

            if (profiles.Count == 0)
            {
                cm.Items.Add(new System.Windows.Controls.MenuItem { Header = "(No saved shows yet)", IsEnabled = false });
            }
            else
            {
                foreach (var p in profiles)
                {
                    var captured = p;
                    bool isCur = string.Equals(p.Name, activeName, StringComparison.OrdinalIgnoreCase);
                    var mi = new System.Windows.Controls.MenuItem
                    {
                        Header = isCur ? $"● {p.Name} (Active)" : $"   {p.Name}",
                        FontWeight = isCur ? FontWeights.Bold : FontWeights.Normal,
                        IsEnabled = !isLive
                    };
                    mi.Click += (_, __) => SwitchToShowProfile(captured.FolderName);
                    cm.Items.Add(mi);
                }
            }

            cm.Items.Add(new System.Windows.Controls.Separator());

            var miSaveCur = new System.Windows.Controls.MenuItem { Header = $"💾 Save Current Show ('{activeName}')" };
            miSaveCur.Click += (_, __) =>
            {
                SaveCurrentSettings();
                ShowProfileManager.SaveProfile(activeName);
                RefreshShowProfileButtonLabel(activeName);
                if (TxtStatus != null) TxtStatus.Text = $"Saved show profile '{activeName}'.";
            };
            cm.Items.Add(miSaveCur);

            var miManage = new System.Windows.Controls.MenuItem { Header = "⚙ Manage Shows (New / Rename / Export / Import)..." };
            miManage.Click += (_, __) => OpenShowProfileManager();
            cm.Items.Add(miManage);

            cm.PlacementTarget = BtnShowProfiles;
            cm.IsOpen = true;
        }

        private System.Collections.Generic.List<string> GetActiveLiveOutputs()
        {
            var active = new System.Collections.Generic.List<string>();
            if (LclRecorder.IsRecording) active.Add("PGM Recording");
            if (IsoRecorder.IsRecording) active.Add("ISO Recording");
            if (YtStreamer.IsStreaming) active.Add("YouTube 1");
            if (YtStreamer2.IsStreaming) active.Add("YouTube 2");
            if (FbStreamer.IsStreaming) active.Add("Facebook Live");
            if (SrtOut.IsStreaming) active.Add("SRT Stream");
            if (UdpOut.IsStreaming) active.Add("UDP Multicast");
            if (HlsOut.IsStreaming) active.Add("HLS Stream");
            if (ReplayEngine.IsBuffering) active.Add("Replay Buffer");
            return active;
        }

        private void OpenShowProfileManager()
        {
            var dlg = new ShowProfileManagerWindow(this, SaveCurrentSettings, SwitchToShowProfile, GetActiveLiveOutputs);
            dlg.ShowDialog();
            RefreshShowProfileButtonLabel();
        }

        private void SwitchToShowProfile(string folderName)
        {
            var liveOutputs = GetActiveLiveOutputs();
            if (liveOutputs.Count > 0)
            {
                string list = string.Join("\n  • ", liveOutputs);
                System.Windows.MessageBox.Show(this,
                    $"Cannot switch Show Profiles while live outputs are active:\n\n  • {list}\n\nPlease stop all active recordings, streams, and replay buffers first so you don't go off-air or corrupt a recording.",
                    "Show Profile Switch Blocked (On Air)",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                Log($"[ShowProfile] Blocked switch to '{folderName}' while live: {string.Join(", ", liveOutputs)}");
                return;
            }

            // Save current settings before taking safety backup inside LoadProfileToActiveConfig
            SaveCurrentSettings();

            if (!ShowProfileManager.LoadProfileToActiveConfig(folderName, out string loadedName, out string err))
            {
                System.Windows.MessageBox.Show(this, $"Could not load show profile:\n{err}", "Show Profiles", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            RefreshShowProfileButtonLabel(loadedName);
            Log($"[ShowProfile] Switching studio to '{loadedName}' — relaunching cleanly...");

            try
            {
                OutputManager.StopAllOutputs();
            }
            catch { }

            string? exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath) && System.IO.File.Exists(exePath))
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = exePath,
                        UseShellExecute = true
                    });
                }
                catch { }
            }
            Application.Current.Shutdown();
        }

        private void UpdateStreamCardTelemetry(YouTubeStreamer streamer, System.Windows.Controls.TextBlock? statusBadge, System.Windows.Controls.TextBlock? telemetryText)
        {
            string? abrTag = streamer.AdaptiveBitrateEnabled ? $"ABR {streamer.TargetBitrateKbps}k" : null;
            UpdateFfmpegCardTelemetry(
                streamer.ConnectionState, streamer.CurrentFps, streamer.CurrentBitrateKbps, streamer.CurrentSpeed,
                abrTag, streamer.LastError,
                activeState: "LIVE", activeBadgeText: "● LIVE", connectingState: "CONNECTING",
                connectingBadgeText: "● CONNECTING", connectingText: $"Connecting ({streamer.TargetBitrateKbps}k)...",
                statusBadge, telemetryText);
        }

        private void UpdateSrtOutCardTelemetry()
        {
            string? abrTag = SrtOut.AdaptiveBitrateEnabled ? $"ABR {SrtOut.TargetBitrateKbps}k" : null;
            UpdateFfmpegCardTelemetry(
                SrtOut.ConnectionState, SrtOut.CurrentFps, SrtOut.CurrentBitrateKbps, SrtOut.CurrentSpeed,
                abrTag, SrtOut.LastError,
                activeState: "LIVE", activeBadgeText: "● LIVE", connectingState: "CONNECTING",
                connectingBadgeText: "● CONNECTING", connectingText: $"Connecting SRT ({SrtOut.TargetBitrateKbps}k)...",
                TxtSrtOutStatus, TxtSrtOutTelemetry);
        }

        private void UpdateRecordCardTelemetry()
        {
            UpdateFfmpegCardTelemetry(
                LclRecorder.ConnectionState, LclRecorder.CurrentFps, LclRecorder.CurrentBitrateKbps, LclRecorder.CurrentSpeed,
                LclRecorder.CurrentSizeText, LclRecorder.LastError,
                activeState: "RECORDING", activeBadgeText: "● REC", connectingState: "STARTING",
                connectingBadgeText: "● STARTING", connectingText: "Starting recorder...",
                TxtRecordStatus, TxtRecordTelemetry);
        }

        private void UpdateIsoRecordCardTelemetry()
        {
            UpdateFfmpegCardTelemetry(
                IsoRecorder.ConnectionState, IsoRecorder.CurrentFps, IsoRecorder.CurrentBitrateKbps, IsoRecorder.CurrentSpeed,
                IsoRecorder.CurrentSizeText, IsoRecorder.LastError,
                activeState: "RECORDING", activeBadgeText: "● ISO REC", connectingState: "STARTING",
                connectingBadgeText: "● STARTING", connectingText: "Starting ISO recorder...",
                TxtIsoRecordStatus, TxtIsoRecordTelemetry);
        }

        private bool IsIsoIntervalRecordingModeSelected()
        {
            string mode = (CmbIsoRecordingMode?.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Infinite Record";
            return string.Equals(mode, "Interval Record", StringComparison.OrdinalIgnoreCase);
        }

        private void CmbIsoRecordingMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            UpdateIsoUiLockedState();
            if (!_isLoadingSettings) SaveCurrentSettings();
        }

        private void TxtIsoRecordingIntervalSec_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!IsLoaded || _isLoadingSettings) return;
            SaveCurrentSettings();
        }

        private void UpdateIsoUiLockedState()
        {
            bool rec = IsoRecorder.IsRecording;
            bool isInterval = IsIsoIntervalRecordingModeSelected();
            if (CmbIsoSource != null) CmbIsoSource.IsEnabled = !rec;
            if (CmbIsoAudio != null) CmbIsoAudio.IsEnabled = !rec;
            if (CmbIsoProfile != null) CmbIsoProfile.IsEnabled = !rec;
            if (TxtIsoDirectory != null) TxtIsoDirectory.IsEnabled = !rec;
            if (BtnBrowseIsoDir != null) BtnBrowseIsoDir.IsEnabled = !rec;
            if (PnlIsoRecordingInterval != null)
                PnlIsoRecordingInterval.Visibility = isInterval ? Visibility.Visible : Visibility.Collapsed;
            if (CmbIsoRecordingMode != null) CmbIsoRecordingMode.IsEnabled = !rec;
            if (TxtIsoRecordingIntervalSec != null) TxtIsoRecordingIntervalSec.IsEnabled = !rec && isInterval;
        }

        private void CmbIsoSource_DropDownOpened(object? sender, EventArgs e)
        {
            if (CmbIsoSource == null) return;
            string current = CmbIsoSource.SelectedItem?.ToString() ?? IsoRecordingSourceKey;
            CmbIsoSource.Items.Clear();
            CmbIsoSource.Items.Add(OutputManager.CleanFeedSourceKey);
            foreach (var s in BuildIsoSelectableSourceList())
            {
                if (!string.IsNullOrWhiteSpace(s))
                    CmbIsoSource.Items.Add(s);
            }
            CmbIsoSource.SelectedItem = current;
            if (CmbIsoSource.SelectedIndex < 0 && CmbIsoSource.Items.Count > 0)
                CmbIsoSource.SelectedIndex = 0;
        }

        private void CmbIsoAudio_DropDownOpened(object? sender, EventArgs e)
        {
            if (CmbIsoAudio == null) return;
            string current = CmbIsoAudio.SelectedItem?.ToString() ?? IsoRecordingAudioKey;
            CmbIsoAudio.Items.Clear();
            CmbIsoAudio.Items.Add("Follow Video Source");
            CmbIsoAudio.Items.Add("PGM Audio");
            CmbIsoAudio.Items.Add("Microphone");
            CmbIsoAudio.Items.Add("System Audio");
            CmbIsoAudio.Items.Add("None");
            foreach (var s in BuildCompositeSourceList())
            {
                if (!string.IsNullOrWhiteSpace(s) &&
                    !string.Equals(s, "Color Bars", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(s, "Matte", StringComparison.OrdinalIgnoreCase))
                    CmbIsoAudio.Items.Add(s);
            }
            CmbIsoAudio.SelectedItem = current;
            if (CmbIsoAudio.SelectedIndex < 0)
                CmbIsoAudio.SelectedIndex = 0;
        }

        private void BtnBrowseIsoDir_Click(object sender, RoutedEventArgs e)
        {
            using var dlg = new System.Windows.Forms.FolderBrowserDialog();
            if (System.IO.Directory.Exists(TxtIsoDirectory?.Text))
                dlg.SelectedPath = TxtIsoDirectory.Text;
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && TxtIsoDirectory != null)
            {
                TxtIsoDirectory.Text = dlg.SelectedPath;
                SaveCurrentSettings();
            }
        }

        private RecordingProfileDefinition ApplyMp4LowBitrateOverride(RecordingProfileDefinition profile)
        {
            if (profile.DisplayName == "MP4 Low Bitrate" &&
                CmbMp4LowBitrate?.SelectedItem is ComboBoxItem brItem &&
                brItem.Tag is string brTag &&
                !string.IsNullOrWhiteSpace(brTag))
            {
                int kbps = int.TryParse(brTag.TrimEnd('k', 'K'), out int parsedK) ? parsedK : 2000;
                string rateArgs = $"-b:v {kbps}k -maxrate {kbps}k -bufsize {kbps * 2}k";
                string customOpts = profile.OutputOptions.Replace("-crf 24", rateArgs, StringComparison.OrdinalIgnoreCase);
                return new RecordingProfileDefinition(
                    profile.DisplayName,
                    profile.ContainerExtension,
                    customOpts,
                    profile.VideoFilter,
                    $"{profile.FileNameSuffix}_{kbps}k",
                    profile.UseDualMonoAudio);
            }
            return profile;
        }

        private void BtnIsoRecord_Click(object sender, RoutedEventArgs e)
        {
            if (IsoRecorder.IsRecording)
            {
                IsoRecorder.Stop();
                _isoRecordStartUtc = null;
                ApplyOutputButtonStyle(BtnIsoRecord, false, "STOP ISO REC", "START ISO REC");
                UpdateIsoUiLockedState();
                TxtStatus.Text = "ISO recording stopped.";
            }
            else if (CmbIsoProfile?.SelectedItem is RecordingProfileDefinition profile)
            {
                string dir = string.IsNullOrWhiteSpace(TxtIsoDirectory?.Text) ? TxtRecordingDirectory.Text : TxtIsoDirectory.Text.Trim();
                if (string.IsNullOrWhiteSpace(dir)) { System.Windows.MessageBox.Show("Please enter an ISO recording directory."); return; }
                if (!System.IO.Directory.Exists(dir))
                {
                    try { System.IO.Directory.CreateDirectory(dir); }
                    catch { System.Windows.MessageBox.Show("Invalid ISO recording directory."); return; }
                }

                bool intervalMode = IsIsoIntervalRecordingModeSelected();
                int intervalSec = 60;
                if (intervalMode)
                {
                    if (!int.TryParse(TxtIsoRecordingIntervalSec?.Text.Trim(), out intervalSec) || intervalSec < 1)
                    {
                        System.Windows.MessageBox.Show("Please enter a valid ISO recording interval in seconds (1 or more).");
                        return;
                    }
                }

                string src = CmbIsoSource?.SelectedItem?.ToString() ?? "Input 1";
                string aud = CmbIsoAudio?.SelectedItem?.ToString() ?? "Follow Video Source";
                IsoRecordingSourceKey = src;
                IsoRecordingAudioKey = aud;
                CallReturnBridge.ResolveCustomReturnUyvy1080 = ResolveIsoOrReturnUyvy1080;

                string safeName = string.Concat(src.Select(c => char.IsLetterOrDigit(c) ? c : '_')).Trim('_');
                if (string.IsNullOrEmpty(safeName)) safeName = "Source";
                SaveCurrentSettings();
                UpdatePgmPreviewSynthetic();
                RecordingProfileDefinition effectiveIsoProfile = OutputVideoTiming.Current.AdaptRecordingProfile(ApplyMp4LowBitrateOverride(profile));
                IsoRecorder.Start(effectiveIsoProfile, dir, 1920, 1080, OutputVideoTiming.Current.Fps, intervalMode: intervalMode, intervalSeconds: intervalSec, filePrefixOverride: $"ISO_{safeName}");
                _isoRecordStartUtc = DateTime.UtcNow;
                EnsureTelemetryTimer();
                ApplyOutputButtonStyle(BtnIsoRecord, true, "■ STOP ISO  00:00:00", "START ISO REC");
                UpdateIsoUiLockedState();
                TxtStatus.Text = intervalMode
                    ? $"ISO interval recording started ({src}, {intervalSec}s clips)..."
                    : $"ISO infinite recording started ({src})...";
            }
        }

        private static void UpdateFfmpegCardTelemetry(
            string state,
            double fps,
            double bitrateKbps,
            double speed,
            string? sizeText,
            string? lastError,
            string activeState,
            string activeBadgeText,
            string connectingState,
            string connectingBadgeText,
            string connectingText,
            System.Windows.Controls.TextBlock? statusBadge,
            System.Windows.Controls.TextBlock? telemetryText)
        {
            if (statusBadge != null)
            {
                statusBadge.Text = state == activeState ? activeBadgeText
                    : state == "RECONNECTING" ? "● RECONNECTING"
                    : state == connectingState ? connectingBadgeText
                    : state == "ERROR" ? "● ERROR"
                    : "● OFFLINE";

                var color = state == activeState ? System.Windows.Media.Color.FromRgb(34, 197, 94)
                    : (state == connectingState || state == "RECONNECTING") ? System.Windows.Media.Color.FromRgb(245, 158, 11)
                    : state == "ERROR" ? System.Windows.Media.Color.FromRgb(239, 68, 68)
                    : System.Windows.Media.Color.FromRgb(156, 163, 175);

                statusBadge.Foreground = new System.Windows.Media.SolidColorBrush(color);
            }

            if (telemetryText != null)
            {
                if (state == activeState)
                {
                    string fpsStr = fps > 0 ? $"{fps:0.0} fps" : "-- fps";
                    string brStr = bitrateKbps > 0 ? $"{bitrateKbps:0} kbps" : "-- kbps";
                    string spdStr = speed > 0 ? $"  •  {speed:0.00}x" : "";
                    string szStr = !string.IsNullOrWhiteSpace(sizeText) ? $"  •  {sizeText}" : "";
                    telemetryText.Text = $"{fpsStr}  •  {brStr}{spdStr}{szStr}";
                    telemetryText.ToolTip = null;
                }
                else if (state == "RECONNECTING")
                {
                    string msg = string.IsNullOrWhiteSpace(lastError) ? "Reconnecting..." : lastError;
                    telemetryText.Text = msg;
                    telemetryText.ToolTip = msg;
                }
                else if (state == connectingState)
                {
                    telemetryText.Text = connectingText;
                    telemetryText.ToolTip = null;
                }
                else if (state == "ERROR")
                {
                    string err = string.IsNullOrWhiteSpace(lastError) ? "FFmpeg error" : lastError;
                    telemetryText.Text = err;
                    telemetryText.ToolTip = err;
                }
                else
                {
                    telemetryText.Text = "-- fps  •  -- kbps";
                    telemetryText.ToolTip = null;
                }
            }
        }

        private void UpdateFtbButtonState(bool toggleBlink)
        {
            if (PgmFtbBlackOverlay != null)
            {
                PgmFtbBlackOverlay.Opacity = GetFtbLevel();
            }
            if (BtnFtb == null) return;
            if (IsFtbActive || _isFtbFading)
            {
                if (toggleBlink) _ftbBlinkPhase = !_ftbBlinkPhase;
                BtnFtb.Content = IsFtbActive ? "FTB (ON)" : "FTB";
                BtnFtb.Background = _ftbBlinkPhase
                    ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(211, 47, 47))
                    : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(127, 0, 0));
                BtnFtb.Foreground = System.Windows.Media.Brushes.White;
            }
            else
            {
                _ftbBlinkPhase = false;
                BtnFtb.Content = "FTB";
                BtnFtb.Background = (System.Windows.Media.Brush)FindResource("ButtonAltBg");
                BtnFtb.Foreground = (System.Windows.Media.Brush)FindResource("TextPrimary");
            }
        }

        private void BtnFtb_Click(object sender, RoutedEventArgs e)
        {
            ToggleFtb();
            EnsureTelemetryTimer();
            _ftbBlinkPhase = true;
            UpdateFtbButtonState(toggleBlink: false);
            AsRunLogger.RecordEvent("FTB", "Program", IsFtbActive ? "ON" : "OFF");
            Log(IsFtbActive ? "Fade to Black (FTB) ON" : "Fade to Black (FTB) OFF");
        }

        private void BtnBrowseRecordingDir_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog();
            if (dialog.ShowDialog() == true)
            {
                TxtRecordingDirectory.Text = dialog.FolderName;
                SaveCurrentSettings();
            }
        }
        
        private bool IsIntervalRecordingModeSelected()
        {
            string mode = (CmbRecordingMode?.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Infinite Record";
            return string.Equals(mode, "Interval Record", StringComparison.OrdinalIgnoreCase);
        }

        private void UpdateRecordingModeUiState()
        {
            bool isInterval = IsIntervalRecordingModeSelected();
            bool isRec = LclRecorder?.IsRecording == true;
            if (PnlRecordingInterval != null)
                PnlRecordingInterval.Visibility = isInterval ? Visibility.Visible : Visibility.Collapsed;
            if (CmbRecordingMode != null)
                CmbRecordingMode.IsEnabled = !isRec;
            if (TxtRecordingIntervalSec != null)
                TxtRecordingIntervalSec.IsEnabled = !isRec && isInterval;
            UpdateMp4LowBitrateUiState();
        }

        private void UpdateMp4LowBitrateUiState()
        {
            bool isMp4Low = (CmbRecordingProfile?.SelectedItem as RecordingProfileDefinition)?.DisplayName == "MP4 Low Bitrate";
            bool isRec = LclRecorder?.IsRecording == true;
            if (PnlMp4LowBitrate != null)
                PnlMp4LowBitrate.Visibility = isMp4Low ? Visibility.Visible : Visibility.Collapsed;
            if (CmbMp4LowBitrate != null)
                CmbMp4LowBitrate.IsEnabled = !isRec;
        }

        private void CmbRecordingProfile_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateMp4LowBitrateUiState();
            if (!IsLoaded || _isLoadingSettings) return;
            SaveCurrentSettings();
        }

        private void CmbMp4LowBitrate_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded || _isLoadingSettings) return;
            SaveCurrentSettings();
        }

        private void CmbRecordingMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            UpdateRecordingModeUiState();
            SaveCurrentSettings();
        }

        private void TxtRecordingIntervalSec_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!IsLoaded || _isLoadingSettings) return;
            SaveCurrentSettings();
        }

        private void BtnRecord_Click(object sender, RoutedEventArgs e)
        {
            if (LclRecorder.IsRecording)
            {
                LclRecorder.Stop();
                _recordStartUtc = null;
                ApplyOutputButtonStyle(BtnRecord, false, "STOP RECORDING", "START RECORDING");
                UpdateRecordingModeUiState();
                TxtStatus.Text = "Recording stopped.";
            }
            else
            {
                if (CmbRecordingProfile.SelectedItem is RecordingProfileDefinition profile)
                {
                    string dir = TxtRecordingDirectory.Text;
                    if (string.IsNullOrWhiteSpace(dir)) { System.Windows.MessageBox.Show("Please enter a recording directory."); return; }
                    if (!System.IO.Directory.Exists(dir))
                    {
                        try { System.IO.Directory.CreateDirectory(dir); }
                        catch { System.Windows.MessageBox.Show("Invalid recording directory."); return; }
                    }

                    bool intervalMode = IsIntervalRecordingModeSelected();
                    int intervalSec = 60;
                    if (intervalMode)
                    {
                        if (!int.TryParse(TxtRecordingIntervalSec?.Text.Trim(), out intervalSec) || intervalSec < 1)
                        {
                            System.Windows.MessageBox.Show("Please enter a valid recording interval in seconds (1 or more).");
                            return;
                        }
                    }

                    SaveCurrentSettings();
                    UpdatePgmPreviewSynthetic();
                    RecordingProfileDefinition effectiveProfile = OutputVideoTiming.Current.AdaptRecordingProfile(ApplyMp4LowBitrateOverride(profile));
                    LclRecorder.Start(effectiveProfile, dir, 1920, 1080, OutputVideoTiming.Current.Fps, intervalMode, intervalSec);
                    _recordStartUtc = DateTime.UtcNow;
                    EnsureTelemetryTimer();
                    ApplyOutputButtonStyle(BtnRecord, true, "■ STOP REC  00:00:00", "START RECORDING");
                    UpdateRecordingModeUiState();
                    TxtStatus.Text = intervalMode ? $"Interval recording started ({intervalSec}s clips)..." : "Infinite recording started...";
                }
            }
        }
        
        private void BtnStream_Click(object sender, RoutedEventArgs e)
        {
            if (YtStreamer.IsStreaming)
            {
                YtStreamer.Stop();
                _streamStartUtc = null;
                ApplyOutputButtonStyle(BtnStream, false, "STOP STREAM", "START STREAM");
                UpdateStreamCardTelemetry(YtStreamer, TxtStreamStatus, TxtStreamTelemetry);
                TxtStatus.Text = "Streaming stopped.";
            }
            else
            {
                if (string.IsNullOrWhiteSpace(TxtStreamKey.Text))
                {
                    System.Windows.MessageBox.Show("Please enter a YouTube Stream Key.");
                    return;
                }
                
                string ytServer = string.IsNullOrWhiteSpace(TxtStreamServerUrl?.Text)
                    ? "rtmp://a.rtmp.youtube.com/live2/"
                    : TxtStreamServerUrl.Text.Trim();
                if (!ytServer.EndsWith("/")) ytServer += "/";

                // Save it immediately so it is persistent
                var settings = AppSettings.Load();
                settings.YouTubeServerUrl = ytServer;
                settings.YouTubeStreamKey = TxtStreamKey.Text;
                settings.Save();
                
                _streamStartUtc = DateTime.UtcNow;
                EnsureTelemetryTimer();
                ApplyOutputButtonStyle(BtnStream, true, "■ STOP STREAM  00:00:00", "START STREAM");
                TxtStatus.Text = "Streaming started...";
                // Seed the latest PGM frame immediately (synchronous) so stream loop has data right away
                UpdatePgmPreviewSynthetic();
                YtStreamer.Start(TxtStreamKey.Text, 1920, 1080, OutputVideoTiming.Current.Fps, ytServer);
                UpdateStreamCardTelemetry(YtStreamer, TxtStreamStatus, TxtStreamTelemetry);
                
            }
        }

        private void CmbYt2Source_DropDownOpened(object? sender, EventArgs e)
        {
            if (CmbYt2Source == null) return;
            string current = CmbYt2Source.SelectedItem?.ToString() ?? Yt2SourceKey;
            CmbYt2Source.Items.Clear();
            CmbYt2Source.Items.Add("PGM");
            CmbYt2Source.Items.Add(OutputManager.CleanFeedSourceKey);
            foreach (var s in BuildIsoSelectableSourceList())
            {
                if (!CmbYt2Source.Items.Contains(s))
                    CmbYt2Source.Items.Add(s);
            }
            CmbYt2Source.SelectedItem = current;
            if (CmbYt2Source.SelectedIndex < 0 && CmbYt2Source.Items.Count > 0)
                CmbYt2Source.SelectedIndex = 0;
        }

        private void CmbYt2Source_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbYt2Source?.SelectedItem is string s && !string.IsNullOrWhiteSpace(s))
                Yt2SourceKey = s;
            if (!IsLoaded || _isLoadingSettings) return;
            SaveCurrentSettings();
        }

        private void CmbYt2Audio_DropDownOpened(object? sender, EventArgs e)
        {
            if (CmbYt2Audio == null) return;
            string current = CmbYt2Audio.SelectedItem?.ToString() ?? Yt2AudioKey;
            CmbYt2Audio.Items.Clear();
            CmbYt2Audio.Items.Add("Follow Video Source");
            CmbYt2Audio.Items.Add("PGM Audio");
            CmbYt2Audio.Items.Add("Microphone");
            CmbYt2Audio.Items.Add("System Audio");
            CmbYt2Audio.Items.Add("None");
            foreach (var s in BuildCompositeSourceList())
            {
                if (!CmbYt2Audio.Items.Contains(s))
                    CmbYt2Audio.Items.Add(s);
            }
            CmbYt2Audio.SelectedItem = current;
            if (CmbYt2Audio.SelectedIndex < 0)
                CmbYt2Audio.SelectedIndex = 0;
        }

        private void CmbYt2Audio_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbYt2Audio?.SelectedItem is string s && !string.IsNullOrWhiteSpace(s))
                Yt2AudioKey = s;
            if (!IsLoaded || _isLoadingSettings) return;
            SaveCurrentSettings();
        }

        private void BtnStream2_Click(object sender, RoutedEventArgs e)
        {
            if (YtStreamer2.IsStreaming)
            {
                YtStreamer2.Stop();
                _stream2StartUtc = null;
                ApplyOutputButtonStyle(BtnStream2, false, "STOP STREAM 2", "START STREAM 2");
                UpdateStreamCardTelemetry(YtStreamer2, TxtStream2Status, TxtStream2Telemetry);
                TxtStatus.Text = "YouTube Stream 2 stopped.";
            }
            else
            {
                if (string.IsNullOrWhiteSpace(TxtStreamKey2.Text))
                {
                    System.Windows.MessageBox.Show("Please enter a YouTube Stream Key 2.");
                    return;
                }

                string ytServer2 = string.IsNullOrWhiteSpace(TxtStreamServerUrl2?.Text)
                    ? "rtmp://a.rtmp.youtube.com/live2/"
                    : TxtStreamServerUrl2.Text.Trim();
                if (!ytServer2.EndsWith("/")) ytServer2 += "/";

                Yt2SourceKey = CmbYt2Source?.SelectedItem?.ToString() ?? "PGM";
                Yt2AudioKey = CmbYt2Audio?.SelectedItem?.ToString() ?? "Follow Video Source";
                CallReturnBridge.ResolveCustomReturnUyvy1080 = ResolveIsoOrReturnUyvy1080;

                var settings = AppSettings.Load();
                settings.YouTubeServerUrl2 = ytServer2;
                settings.YouTubeStreamKey2 = TxtStreamKey2.Text.Trim();
                settings.YouTube2Source = Yt2SourceKey;
                settings.YouTube2Audio = Yt2AudioKey;
                settings.Save();

                _stream2StartUtc = DateTime.UtcNow;
                EnsureTelemetryTimer();
                ApplyOutputButtonStyle(BtnStream2, true, "■ STOP STREAM 2  00:00:00", "START STREAM 2");
                TxtStatus.Text = "YouTube Stream 2 started...";
                UpdatePgmPreviewSynthetic();
                YtStreamer2.Start(TxtStreamKey2.Text.Trim(), 1920, 1080, OutputVideoTiming.Current.Fps, ytServer2);
                UpdateStreamCardTelemetry(YtStreamer2, TxtStream2Status, TxtStream2Telemetry);
            }
        }

        private void BtnFbStream_Click(object sender, RoutedEventArgs e)
        {
            if (FbStreamer.IsStreaming)
            {
                FbStreamer.Stop();
                _fbStartUtc = null;
                ApplyOutputButtonStyle(BtnFbStream, false, "STOP FB STREAM", "START FB STREAM");
                UpdateStreamCardTelemetry(FbStreamer, TxtFbStreamStatus, TxtFbStreamTelemetry);
                TxtStatus.Text = "Facebook streaming stopped.";
            }
            else
            {
                if (string.IsNullOrWhiteSpace(TxtFbStreamKey.Text))
                {
                    System.Windows.MessageBox.Show("Please enter a Facebook Stream Key.");
                    return;
                }

                string fbServer = string.IsNullOrWhiteSpace(TxtFbServerUrl?.Text)
                    ? "rtmps://live-api-s.facebook.com:443/rtmp/"
                    : TxtFbServerUrl.Text.Trim();
                if (!fbServer.EndsWith("/")) fbServer += "/";

                var settings = AppSettings.Load();
                settings.FacebookServerUrl = fbServer;
                settings.FacebookStreamKey = TxtFbStreamKey.Text.Trim();
                settings.Save();

                _fbStartUtc = DateTime.UtcNow;
                EnsureTelemetryTimer();
                ApplyOutputButtonStyle(BtnFbStream, true, "■ STOP FB STREAM  00:00:00", "START FB STREAM");
                TxtStatus.Text = "Facebook streaming started...";
                UpdatePgmPreviewSynthetic();
                FbStreamer.Start(TxtFbStreamKey.Text.Trim(), 1920, 1080, OutputVideoTiming.Current.Fps, fbServer);
                UpdateStreamCardTelemetry(FbStreamer, TxtFbStreamStatus, TxtFbStreamTelemetry);
            }
        }

        public static volatile bool DeckLinkFillKeyMode = false;

        private void ChkDeckLinkFillKey_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            bool enabled = ChkDeckLinkFillKey?.IsChecked == true;
            DeckLinkFillKeyMode = enabled;

            var settings = AppSettings.Load();
            settings.DeckLinkFillKeyMode = enabled;
            settings.Save();

            if (_activeOutput != null)
            {
                bool ok = _activeOutput.SetFillKeyMode(enabled);
                if (enabled && !ok)
                {
                    TxtStatus.Text = "DeckLink card does not support External Fill+Key; using normal PGM output.";
                    return;
                }
            }
            TxtStatus.Text = enabled
                ? "DeckLink SDI Fill + Key (CG Alpha) enabled."
                : "DeckLink SDI Fill + Key disabled (normal PGM output).";
        }

        private void ChkRecCleanFeed_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            bool enabled = ChkRecCleanFeed?.IsChecked == true;
            OutputManager.RecordCleanFeed = enabled;

            var settings = AppSettings.Load();
            settings.RecordCleanFeed = enabled;
            settings.Save();

            TxtStatus.Text = enabled
                ? "Local Recording: Clean Feed (No DSK Overlays) enabled."
                : "Local Recording: Normal PGM (with DSK overlays).";
        }

        private void ChkNdiCleanFeed_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            bool enabled = ChkNdiCleanFeed?.IsChecked == true;
            OutputManager.NdiCleanFeed = enabled;
            if (enabled && ChkNdiFillKey?.IsChecked == true)
            {
                ChkNdiFillKey.IsChecked = false;
                NdiOut.FillKeyAlphaMode = false;
            }

            var settings = AppSettings.Load();
            settings.NdiCleanFeed = enabled;
            if (enabled) settings.NdiFillKeyMode = false;
            settings.Save();

            TxtStatus.Text = enabled
                ? "NDI Output: Clean Feed (No DSK Overlays) enabled."
                : "NDI Output: Normal PGM (with DSK overlays).";
        }

        private void ChkNdiFillKey_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            bool enabled = ChkNdiFillKey?.IsChecked == true;
            NdiOut.FillKeyAlphaMode = enabled;
            if (enabled && ChkNdiCleanFeed?.IsChecked == true)
            {
                ChkNdiCleanFeed.IsChecked = false;
                OutputManager.NdiCleanFeed = false;
            }

            var settings = AppSettings.Load();
            settings.NdiFillKeyMode = enabled;
            if (enabled) settings.NdiCleanFeed = false;
            settings.Save();

            TxtStatus.Text = enabled
                ? "NDI Fill + Key (BGRA Alpha CG) enabled."
                : "NDI Fill + Key disabled (normal PGM UYVY).";
        }

        private void BtnNdi_Click(object sender, RoutedEventArgs e)
        {
            if (NdiOut.IsRunning)
            {
                NdiOut.Stop();
                _ndiStartUtc = null;
                ApplyOutputButtonStyle(BtnNdi, false, "STOP NDI", "START NDI");
                TxtStatus.Text = "NDI output stopped.";
            }
            else
            {
                string streamName = TxtNdiName.Text.Trim();
                if (string.IsNullOrWhiteSpace(streamName))
                {
                    streamName = "DeckLink Switcher - Program";
                    TxtNdiName.Text = streamName;
                }

                var settings = AppSettings.Load();
                settings.NdiStreamName = streamName;
                settings.Save();

                UpdatePgmPreviewSynthetic();
                bool started = NdiOut.Start(streamName, 1920, 1080, OutputVideoTiming.Current.Fps);
                if (started)
                {
                    _ndiStartUtc = DateTime.UtcNow;
                    EnsureTelemetryTimer();
                    ApplyOutputButtonStyle(BtnNdi, true, "■ STOP NDI  00:00:00", "START NDI");
                    TxtStatus.Text = $"NDI output started: {streamName}";
                }
                else
                {
                    System.Windows.MessageBox.Show("Failed to initialize NDI output. Ensure Processing.NDI.Lib.x64.dll is present.", "NDI Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void ChkVirtualCamMirror_Changed(object sender, RoutedEventArgs e)
        {
            VirtualCamOut.MirrorHorizontal = ChkVirtualCamMirror?.IsChecked == true;
        }

        private void BtnVirtualCam_Click(object sender, RoutedEventArgs e)
        {
            if (VirtualCamOut.IsRunning)
            {
                VirtualCamOut.Stop();
                _vcamStartUtc = null;
                ApplyOutputButtonStyle(BtnVirtualCam, false, "STOP VIRTUAL CAM", "START VIRTUAL CAM");
                if (TxtVirtualCamStatus != null)
                {
                    TxtVirtualCamStatus.Text = "● OFFLINE";
                    TxtVirtualCamStatus.Foreground = System.Windows.Media.Brushes.Gray;
                }
                TxtStatus.Text = "Virtual Camera output stopped.";
            }
            else
            {
                UpdatePgmPreviewSynthetic();
                bool started = VirtualCamOut.Start(1920, 1080, OutputVideoTiming.Current.RoundedFps);
                if (started)
                {
                    _vcamStartUtc = DateTime.UtcNow;
                    EnsureTelemetryTimer();
                    ApplyOutputButtonStyle(BtnVirtualCam, true, "■ STOP VIRTUAL CAM  00:00:00", "START VIRTUAL CAM");
                    if (TxtVirtualCamStatus != null)
                    {
                        TxtVirtualCamStatus.Text = "● LIVE";
                        TxtVirtualCamStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(46, 204, 113));
                    }
                    TxtStatus.Text = "Virtual Camera started (select \"DeckLink Switcher Virtual Camera\" in Zoom/Teams/Meet).";
                }
                else
                {
                    string details = string.IsNullOrWhiteSpace(VirtualCamOut.LastError) ? "" : $"\n\nDetails: {VirtualCamOut.LastError}";
                    System.Windows.MessageBox.Show(
                        "Failed to initialize Virtual Camera shared memory.\n\nIf OBS Studio's Virtual Camera is currently running, please stop it in OBS first and try again." + details,
                        "Virtual Camera Error",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
        }

        private static string GetLanIPv4()
        {
            try
            {
                foreach (var ip in System.Net.Dns.GetHostEntry(System.Net.Dns.GetHostName()).AddressList)
                {
                    if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(ip))
                        return ip.ToString();
                }
            }
            catch { }
            return "localhost";
        }

        private void BtnSpout_Click(object sender, RoutedEventArgs e)
        {
            if (SpoutOut.IsRunning)
            {
                SpoutOut.Stop();
                ApplyOutputButtonStyle(BtnSpout, false, "STOP SPOUT2", "START SPOUT2");
                if (TxtSpoutName != null) TxtSpoutName.IsEnabled = true;
                TxtStatus.Text = "Spout2 output stopped.";
                return;
            }
            UpdatePgmPreviewSynthetic();
            if (SpoutOut.Start(TxtSpoutName.Text.Trim(), 1920, 1080))
            {
                ApplyOutputButtonStyle(BtnSpout, true, "■ STOP SPOUT2", "START SPOUT2");
                TxtSpoutName.IsEnabled = false;
                TxtStatus.Text = $"Spout2 sender \"{SpoutOut.SenderName}\" started.";
                SaveCurrentSettings();
            }
            else
            {
                System.Windows.MessageBox.Show("Failed to start Spout2 sender.\n\n" + SpoutOut.LastError, "Spout2 Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ChkOmtFillKeyAlpha_Changed(object sender, RoutedEventArgs e)
        {
            bool enabled = ChkOmtFillKeyAlpha?.IsChecked == true;
            OmtOut.FillKeyAlphaMode = enabled;
            if (enabled && ChkOmtCleanFeed?.IsChecked == true)
            {
                ChkOmtCleanFeed.IsChecked = false;
                OutputManager.OmtCleanFeed = false;
            }
        }

        private void ChkOmtCleanFeed_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            bool enabled = ChkOmtCleanFeed?.IsChecked == true;
            OutputManager.OmtCleanFeed = enabled;
            if (enabled && ChkOmtFillKeyAlpha?.IsChecked == true)
            {
                ChkOmtFillKeyAlpha.IsChecked = false;
                OmtOut.FillKeyAlphaMode = false;
            }

            var settings = AppSettings.Load();
            settings.OmtCleanFeed = enabled;
            settings.Save();

            TxtStatus.Text = enabled
                ? "OMT Output: Clean Feed (PGM without DSK overlays)"
                : "OMT Output: Program (with DSK overlays)";
        }

        private void BtnOmtOut_Click(object sender, RoutedEventArgs e)
        {
            if (OmtOut.IsRunning)
            {
                OmtOut.Stop();
                ApplyOutputButtonStyle(BtnOmtOut, false, "STOP OMT", "START OMT");
                if (TxtOmtName != null) TxtOmtName.IsEnabled = true;
                if (CmbOmtQuality != null) CmbOmtQuality.IsEnabled = true;
                TxtStatus.Text = "OMT output stopped.";
                return;
            }
            UpdatePgmPreviewSynthetic();
            OmtOut.OnLog = Log;
            OmtOut.FillKeyAlphaMode = ChkOmtFillKeyAlpha?.IsChecked == true;
            string q = (CmbOmtQuality?.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Default";
            if (OmtOut.Start(TxtOmtName.Text.Trim(), q))
            {
                ApplyOutputButtonStyle(BtnOmtOut, true, "■ STOP OMT", "START OMT");
                if (TxtOmtName != null) TxtOmtName.IsEnabled = false;
                if (CmbOmtQuality != null) CmbOmtQuality.IsEnabled = false;
                TxtStatus.Text = $"OMT sender \"{OmtOut.SenderName}\" started ({OmtOut.QualityName}).";
            }
            else
            {
                System.Windows.MessageBox.Show("Failed to start OMT sender.\n\n" + OmtOut.LastError, "OMT Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private System.Windows.Threading.DispatcherTimer? _fsOutTelemetryTimer;
        private long _fsOutLastFrames = 0;
        private long _fsOutLastTick = 0;

        private void StartFsOutTelemetry()
        {
            _fsOutLastFrames = FrameServerOut.FramesSent;
            _fsOutLastTick = Environment.TickCount64;
            _fsOutTelemetryTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _fsOutTelemetryTimer.Tick -= OnFsOutTelemetryTick;
            _fsOutTelemetryTimer.Tick += OnFsOutTelemetryTick;
            _fsOutTelemetryTimer.Start();
            OnFsOutTelemetryTick(null, EventArgs.Empty);
        }

        private void StopFsOutTelemetry()
        {
            _fsOutTelemetryTimer?.Stop();
            if (TxtFsOutTelemetry != null)
            {
                TxtFsOutTelemetry.Text = "OFFLINE • 1920×1080 BGRA";
                TxtFsOutTelemetry.Foreground = (System.Windows.Media.Brush)FindResource("TextDim");
            }
        }

        private void OnFsOutTelemetryTick(object? sender, EventArgs e)
        {
            if (TxtFsOutTelemetry == null) return;
            if (!FrameServerOut.IsRunning) { StopFsOutTelemetry(); return; }
            long now = Environment.TickCount64;
            long frames = FrameServerOut.FramesSent;
            double dtSec = Math.Max(0.25, (now - _fsOutLastTick) / 1000.0);
            double fps = Math.Max(0, (frames - _fsOutLastFrames) / dtSec);
            _fsOutLastFrames = frames;
            _fsOutLastTick = now;
            string mode = FrameServerOut.FillKeyAlphaMode ? "Fill+Key Alpha" : (OutputManager.FrameServerCleanFeed ? "Clean Feed" : "PGM");
            TxtFsOutTelemetry.Text = $"● LIVE ({mode}) • 1920×1080 • {fps:0.0} fps • {frames:N0} fr";
            TxtFsOutTelemetry.Foreground = System.Windows.Media.Brushes.LimeGreen;
        }

        private void ChkFsOutFillKeyAlpha_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            bool enabled = ChkFsOutFillKeyAlpha?.IsChecked == true;
            FrameServerOut.FillKeyAlphaMode = enabled;
            if (enabled && ChkFsOutCleanFeed?.IsChecked == true)
            {
                ChkFsOutCleanFeed.IsChecked = false;
                OutputManager.FrameServerCleanFeed = false;
            }
            SaveCurrentSettings();
            TxtStatus.Text = enabled
                ? "FrameServer Output: Fill + Key (BGRA Alpha CG Only)"
                : "FrameServer Output: Program Video";
        }

        private void ChkFsOutCleanFeed_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            bool enabled = ChkFsOutCleanFeed?.IsChecked == true;
            OutputManager.FrameServerCleanFeed = enabled;
            if (enabled && ChkFsOutFillKeyAlpha?.IsChecked == true)
            {
                ChkFsOutFillKeyAlpha.IsChecked = false;
                FrameServerOut.FillKeyAlphaMode = false;
            }
            SaveCurrentSettings();
            TxtStatus.Text = enabled
                ? "FrameServer Output: Clean Feed (PGM without DSK overlays)"
                : "FrameServer Output: Program (with DSK overlays)";
        }

        private void BtnFsOut_Click(object sender, RoutedEventArgs e)
        {
            if (FrameServerOut.IsRunning)
            {
                FrameServerOut.Stop();
                StopFsOutTelemetry();
                ApplyOutputButtonStyle(BtnFsOut, false, "STOP FRAMESERVER", "START FRAMESERVER");
                if (CmbFsOutChannel != null) CmbFsOutChannel.IsEnabled = true;
                TxtStatus.Text = "FrameServer output stopped.";
                return;
            }
            UpdatePgmPreviewSynthetic();
            FrameServerOut.OnLog = Log;
            FrameServerOut.FillKeyAlphaMode = ChkFsOutFillKeyAlpha?.IsChecked == true;
            OutputManager.FrameServerCleanFeed = ChkFsOutCleanFeed?.IsChecked == true;
            string ch = CmbFsOutChannel?.Text?.Trim() ?? FrameServerChannels.Defaults[1];
            SaveCurrentSettings();
            if (FrameServerOut.Start(ch, (short)Math.Clamp(OutputVideoTiming.Current.RoundedFps, 25, 60)))
            {
                ApplyOutputButtonStyle(BtnFsOut, true, "■ STOP FRAMESERVER", "START FRAMESERVER");
                if (CmbFsOutChannel != null) CmbFsOutChannel.IsEnabled = false;
                StartFsOutTelemetry();
                TxtStatus.Text = $"FrameServer output started on '{FrameServerOut.ChannelName}'.";
            }
            else
            {
                System.Windows.MessageBox.Show("Failed to start FrameServer output.\n\n" + FrameServerOut.LastError, "FrameServer Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnUdp_Click(object sender, RoutedEventArgs e)
        {
            if (UdpOut.IsStreaming)
            {
                UdpOut.Stop();
                ApplyOutputButtonStyle(BtnUdp, false, "STOP UDP", "START UDP");
                if (TxtUdpUrl != null) TxtUdpUrl.IsEnabled = true;
                TxtStatus.Text = "UDP output stopped.";
                return;
            }
            string url = TxtUdpUrl.Text.Trim();
            if (!url.StartsWith("udp://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("rtp://", StringComparison.OrdinalIgnoreCase))
            {
                System.Windows.MessageBox.Show("URL must start with udp:// (e.g. udp://239.255.0.1:5000?pkt_size=1316)", "UDP Output", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            UpdatePgmPreviewSynthetic();
            UdpOut.Start(url, 1920, 1080, OutputVideoTiming.Current.RoundedFps);
            if (UdpOut.IsStreaming)
            {
                ApplyOutputButtonStyle(BtnUdp, true, "■ STOP UDP", "START UDP");
                TxtUdpUrl.IsEnabled = false;
                TxtStatus.Text = $"UDP output started: {url}";
                SaveCurrentSettings();
            }
            else
            {
                System.Windows.MessageBox.Show("Failed to start UDP output.\n\n" + UdpOut.LastError, "UDP Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnHls_Click(object sender, RoutedEventArgs e)
        {
            if (HlsOut.IsStreaming)
            {
                HlsOut.Stop();
                ApplyOutputButtonStyle(BtnHls, false, "STOP HLS STREAM", "START HLS STREAM");
                if (TxtHlsPort != null) TxtHlsPort.IsEnabled = true;
                if (TxtHlsUrl != null) TxtHlsUrl.Text = "Start stream to view URL";
                TxtStatus.Text = "HLS stream stopped.";
                return;
            }
            int port = int.TryParse(TxtHlsPort.Text.Trim(), out int p) && p > 0 && p < 65536 ? p : 25100;
            UpdatePgmPreviewSynthetic();
            if (HlsOut.Start(port, 1920, 1080, OutputVideoTiming.Current.RoundedFps))
            {
                string ip = GetLanIPv4();
                ApplyOutputButtonStyle(BtnHls, true, "■ STOP HLS STREAM", "START HLS STREAM");
                TxtHlsPort.IsEnabled = false;
                TxtHlsUrl.Text = $"http://{ip}:{port}/stream.m3u8";
                TxtStatus.Text = $"HLS stream started: http://{ip}:{port}/stream.m3u8 (Player: http://{ip}:{port}/)";
                SaveCurrentSettings();
            }
            else
            {
                System.Windows.MessageBox.Show("Failed to start HLS stream.\n\n" + HlsOut.LastError, "HLS Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void UpdateReplayTelemetry()
        {
            if (TxtReplayStatus == null) return;
            if (ReplayEngine.IsPlaying)
            {
                TxtReplayStatus.Text = ReplayEngine.IsPaused ? $"⏸ PAUSED {ReplayEngine.CurrentRate:0.##}×" : $"● REPLAY {ReplayEngine.CurrentRate:0.##}×";
                TxtReplayStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248));
            }
            else if (ReplayEngine.IsBuffering)
            {
                TxtReplayStatus.Text = $"● REC {ReplayEngine.BufferedSeconds}s";
                TxtReplayStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(46, 204, 113));
            }
            else
            {
                TxtReplayStatus.Text = "● OFF";
                TxtReplayStatus.Foreground = System.Windows.Media.Brushes.Gray;
            }
        }

        private void CmbReplaySource_DropDownOpened(object? sender, EventArgs e)
        {
            if (CmbReplaySource == null) return;
            string current = CmbReplaySource.SelectedItem?.ToString() ?? ReplaySourceKey;
            CmbReplaySource.Items.Clear();
            foreach (var s in BuildCompositeSourceList())
            {
                if (!string.IsNullOrWhiteSpace(s))
                    CmbReplaySource.Items.Add(s);
            }
            CmbReplaySource.SelectedItem = current;
            if (CmbReplaySource.SelectedIndex < 0 && CmbReplaySource.Items.Count > 0)
                CmbReplaySource.SelectedIndex = 0;
        }

        private void CmbReplaySource_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbReplaySource?.SelectedItem is string s && !string.IsNullOrWhiteSpace(s) && s != ReplaySourceKey)
            {
                ReplaySourceKey = s;
                var settings = AppSettings.Load();
                settings.InstantReplaySource = s;
                settings.Save();
            }
        }

        private void BtnReplayBuffer_Click(object sender, RoutedEventArgs e)
        {
            if (ReplayEngine.IsBuffering)
            {
                ReplayEngine.StopBuffer();
                ApplyOutputButtonStyle(BtnReplayBuffer, false, "STOP BUFFER", "ARM BUFFER");
                if (CmbReplaySource != null) CmbReplaySource.IsEnabled = true;
                TxtStatus.Text = "Instant Replay buffer stopped.";
            }
            else
            {
                if (CmbReplaySource?.SelectedItem is string s && !string.IsNullOrWhiteSpace(s))
                    ReplaySourceKey = s;
                ReplayEngine.StartBuffer();
                EnsureTelemetryTimer();
                ApplyOutputButtonStyle(BtnReplayBuffer, true, "STOP BUFFER", "ARM BUFFER");
                if (CmbReplaySource != null) CmbReplaySource.IsEnabled = false;
                TxtStatus.Text = $"Instant Replay buffer armed on {ReplaySourceKey}.";
            }
            UpdateReplayTelemetry();
        }

        private void TriggerReplaySeconds(int secondsBack)
        {
            if (!ReplayEngine.IsBuffering && ReplayEngine.BufferedSeconds == 0)
            {
                TxtStatus.Text = "Arm Instant Replay buffer first!";
                return;
            }
            if (ReplayEngine.TriggerReplay(secondsBack, ReplayEngine.CurrentRate))
            {
                ActivateReplayOnPgm();
                EnsureTelemetryTimer();
                UpdateReplayTelemetry();
                TxtStatus.Text = $"Instant Replay: -{secondsBack}s @ {ReplayEngine.CurrentRate:0.##}×";
            }
            else
            {
                TxtStatus.Text = "Replay buffer needs at least 2 seconds of video.";
            }
        }

        private void BtnReplay2_Click(object sender, RoutedEventArgs e) => TriggerReplaySeconds(2);
        private void BtnReplay5_Click(object sender, RoutedEventArgs e) => TriggerReplaySeconds(5);
        private void BtnReplay10_Click(object sender, RoutedEventArgs e) => TriggerReplaySeconds(10);
        private void BtnReplay20_Click(object sender, RoutedEventArgs e) => TriggerReplaySeconds(20);
        private void BtnReplay30_Click(object sender, RoutedEventArgs e) => TriggerReplaySeconds(30);

        private void SetReplaySpeedUi(float rate)
        {
            ReplayEngine.SetRate(rate);
            var activeBg = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(3, 105, 161));
            var inactiveBg = (System.Windows.Media.Brush)FindResource("ButtonAltBg");
            if (BtnReplaySpeed100 != null) BtnReplaySpeed100.Background = Math.Abs(rate - 1.0f) < 0.05f ? activeBg : inactiveBg;
            if (BtnReplaySpeed75 != null) BtnReplaySpeed75.Background = Math.Abs(rate - 0.75f) < 0.05f ? activeBg : inactiveBg;
            if (BtnReplaySpeed50 != null) BtnReplaySpeed50.Background = Math.Abs(rate - 0.5f) < 0.05f ? activeBg : inactiveBg;
            if (BtnReplaySpeed25 != null) BtnReplaySpeed25.Background = Math.Abs(rate - 0.25f) < 0.05f ? activeBg : inactiveBg;
            UpdateReplayTelemetry();
        }

        private void BtnReplaySpeed100_Click(object sender, RoutedEventArgs e) => SetReplaySpeedUi(1.0f);
        private void BtnReplaySpeed75_Click(object sender, RoutedEventArgs e) => SetReplaySpeedUi(0.75f);
        private void BtnReplaySpeed50_Click(object sender, RoutedEventArgs e) => SetReplaySpeedUi(0.5f);
        private void BtnReplaySpeed25_Click(object sender, RoutedEventArgs e) => SetReplaySpeedUi(0.25f);

        private void BtnReplayPause_Click(object sender, RoutedEventArgs e)
        {
            ReplayEngine.TogglePause();
            UpdateReplayTelemetry();
        }

        private void BtnReplayStop_Click(object sender, RoutedEventArgs e)
        {
            ReplayEngine.StopReplay();
            if (_activeSourceType == 12) RestorePreReplaySource();
            UpdateReplayTelemetry();
            TxtStatus.Text = "Instant Replay stopped — returned to live.";
        }

        private void ChkReplayAutoReturn_Changed(object sender, RoutedEventArgs e)
        {
            ReplayEngine.AutoReturnToLive = ChkReplayAutoReturn?.IsChecked == true;
        }

        private void ChkReplayLoop_Changed(object sender, RoutedEventArgs e)
        {
            ReplayEngine.LoopReplay = ChkReplayLoop?.IsChecked == true;
        }

        private void ChkReplayMotionFlow_Changed(object sender, RoutedEventArgs e)
        {
            ReplayEngine.MotionFlowInterpolation = ChkReplayMotionFlow?.IsChecked == true;
            SaveCurrentSettings();
        }

        private bool _isUpdatingSrtUrl = false;

        private string BuildSrtUrl()
        {
            string mode = (CmbSrtMode?.SelectedItem as ComboBoxItem)?.Content?.ToString()?.ToLowerInvariant() ?? "caller";
            string host = TxtSrtHost?.Text?.Trim() ?? "127.0.0.1";
            if (string.IsNullOrWhiteSpace(host))
            {
                host = mode == "listener" ? "0.0.0.0" : "127.0.0.1";
            }
            else if (mode == "listener" && (host == "127.0.0.1" || host == "localhost"))
            {
                host = "0.0.0.0";
            }

            if (!int.TryParse(TxtSrtPort?.Text?.Trim(), out int port) || port <= 0)
            {
                port = 9000;
            }

            if (!int.TryParse(TxtSrtLatency?.Text?.Trim(), out int latencyMs) || latencyMs < 0)
            {
                latencyMs = 200;
            }
            long latencyUs = (long)latencyMs * 1000;

            var queryParams = new List<string>
            {
                $"mode={mode}",
                $"latency={latencyUs}"
            };

            string streamId = TxtSrtStreamId?.Text?.Trim() ?? "";
            if (!string.IsNullOrWhiteSpace(streamId))
            {
                queryParams.Add($"streamid={Uri.EscapeDataString(streamId)}");
            }

            string passphrase = TxtSrtPassphrase?.Text ?? "";
            if (!string.IsNullOrWhiteSpace(passphrase))
            {
                queryParams.Add($"passphrase={Uri.EscapeDataString(passphrase)}");
                queryParams.Add("pbkeylen=16");
            }

            return $"srt://{host}:{port}?{string.Join("&", queryParams)}";
        }

        private void UpdateGeneratedSrtUrl()
        {
            if (_isUpdatingSrtUrl || TxtSrtUrl == null || CmbSrtMode == null || TxtSrtHost == null || TxtSrtPort == null || TxtSrtLatency == null) return;
            _isUpdatingSrtUrl = true;
            try
            {
                TxtSrtUrl.Text = BuildSrtUrl();
            }
            finally
            {
                _isUpdatingSrtUrl = false;
            }
        }

        private void CmbSrtMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbSrtMode == null || TxtSrtHost == null || LblSrtHost == null) return;
            string mode = (CmbSrtMode.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Caller";
            if (mode == "Listener")
            {
                LblSrtHost.Text = "Listen IP (0.0.0.0 for any interface):";
                if (TxtSrtHost.Text == "127.0.0.1" || string.IsNullOrWhiteSpace(TxtSrtHost.Text))
                {
                    TxtSrtHost.Text = "0.0.0.0";
                }
            }
            else
            {
                LblSrtHost.Text = "Host / IP (Caller Mode):";
                if (TxtSrtHost.Text == "0.0.0.0")
                {
                    TxtSrtHost.Text = "127.0.0.1";
                }
            }
            UpdateGeneratedSrtUrl();
        }

        private void SrtInput_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateGeneratedSrtUrl();
        }

        private void BtnSrt_Click(object sender, RoutedEventArgs e)
        {
            if (SrtOut.IsStreaming)
            {
                SrtOut.Stop();
                _srtStartUtc = null;
                UpdateSrtUiState(false);
                TxtStatus.Text = "SRT streaming stopped.";
            }
            else
            {
                string srtUrl = TxtSrtUrl?.Text?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(srtUrl))
                {
                    srtUrl = BuildSrtUrl();
                    if (TxtSrtUrl != null) TxtSrtUrl.Text = srtUrl;
                }

                if (!srtUrl.StartsWith("srt://", StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show("Please enter a valid SRT URL starting with 'srt://'.", "Invalid SRT URL", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                SaveCurrentSettings();

                UpdatePgmPreviewSynthetic();
                SrtOut.Start(srtUrl, 1920, 1080, OutputVideoTiming.Current.Fps);
                if (SrtOut.IsStreaming)
                {
                    _srtStartUtc = DateTime.UtcNow;
                    EnsureTelemetryTimer();
                    UpdateSrtUiState(true);
                    TxtStatus.Text = $"SRT streaming started: {srtUrl}";
                }
                else
                {
                    UpdateSrtUiState(false);
                    TxtStatus.Text = "Failed to start SRT output. Check logs.";
                }
            }
        }

        private void ApplyOutputButtonStyle(System.Windows.Controls.Button? btn, bool isActive, string activeText, string inactiveText)
        {
            if (btn == null) return;
            btn.Content = isActive ? activeText : inactiveText;
            btn.Background = isActive
                ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xd3, 0x2f, 0x2f))
                : (System.Windows.Media.Brush)FindResource("SourceButtonBg");
            btn.Foreground = isActive
                ? System.Windows.Media.Brushes.White
                : (System.Windows.Media.Brush)FindResource("SourceButtonText");
        }

        private void UpdateSrtUiState(bool isStreaming)
        {
            ApplyOutputButtonStyle(BtnSrt, isStreaming, "STOP SRT", "START SRT");
        }

        public static void Log(string message)
        {
            try
            {
                string logLine = $"{DateTime.Now:HH:mm:ss.fff} - {message}";
                File.AppendAllText(_logFilePath, logLine + Environment.NewLine);
            }
            catch { }
        }


        private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.F11)
            {
                e.Handled = true;
                ToggleFullscreenPreview();
                return;
            }
            if (e.Key == System.Windows.Input.Key.F12)
            {
                e.Handled = true;
                ToggleMultiviewer();
                return;
            }
            if ((System.Windows.Input.Keyboard.Modifiers & (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Alt))
                == (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Alt))
            {
                if (e.Key == System.Windows.Input.Key.Right && _dataSourceWindow != null && _dataSourceWindow.IsVisible)
                {
                    e.Handled = true;
                    _dataSourceWindow.StepNext();
                    return;
                }
                if (e.Key == System.Windows.Input.Key.Left && _dataSourceWindow != null && _dataSourceWindow.IsVisible)
                {
                    e.Handled = true;
                    _dataSourceWindow.StepPrevious();
                    return;
                }
            }

            if (ChkNumericShortcuts != null && ChkNumericShortcuts.IsChecked != true)
                return;

            // Do not hijack numeric keys while typing in any TextBox / PasswordBox
            if (System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase ||
                System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.PasswordBox)
            {
                return;
            }

            if (System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.None)
                return;

            if (e.Key == System.Windows.Input.Key.Space && _isPvwModeEnabled)
            {
                e.Handled = true;
                ExecutePvwTake(forceCut: false);
                return;
            }

            if (ChkNumericShortcuts != null && ChkNumericShortcuts.IsChecked != true)
                return;

            int sourceNum = e.Key switch
            {
                System.Windows.Input.Key.D1 or System.Windows.Input.Key.NumPad1 => 1,
                System.Windows.Input.Key.D2 or System.Windows.Input.Key.NumPad2 => 2,
                System.Windows.Input.Key.D3 or System.Windows.Input.Key.NumPad3 => 3,
                System.Windows.Input.Key.D4 or System.Windows.Input.Key.NumPad4 => 4,
                System.Windows.Input.Key.D5 or System.Windows.Input.Key.NumPad5 => 5,
                System.Windows.Input.Key.D6 or System.Windows.Input.Key.NumPad6 => 6,
                System.Windows.Input.Key.D7 or System.Windows.Input.Key.NumPad7 => 7,
                System.Windows.Input.Key.D8 or System.Windows.Input.Key.NumPad8 => 8,
                System.Windows.Input.Key.D9 or System.Windows.Input.Key.NumPad9 => 9,
                System.Windows.Input.Key.D0 or System.Windows.Input.Key.NumPad0 => 10,
                _ => 0
            };

            if (sourceNum > 0 && SwitchToSourceByNumber(sourceNum))
            {
                e.Handled = true;
            }
        }

        private void PgmPreviewGrid_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                e.Handled = true;
                ToggleFullscreenPreview();
            }
        }

        private void BtnFullscreenPreview_Click(object sender, RoutedEventArgs e)
        {
            ToggleFullscreenPreview();
        }

        private AsRunLogWindow? _asRunLogWindow;
        private SoundboardWindow? _soundboardWindow;
        private TeleprompterEditorWindow? _teleprompterWindow;
        private DataSourceWindow? _dataSourceWindow;
        private ColorGradeWindow? _colorGradeWindow;
        private RecordingsBrowserServer? _recordingsBrowserServer;

        internal void EnsureRecordingsBrowserStarted()
        {
            if (_recordingsBrowserServer != null && _recordingsBrowserServer.IsRunning) return;
            _recordingsBrowserServer?.Dispose();
            _recordingsBrowserServer = new RecordingsBrowserServer(
                getDirectories: () =>
                {
                    var dirs = new System.Collections.Generic.List<(string Dir, string DefaultKind)>();
                    string mainDir = "";
                    string isoDir = "";
                    try
                    {
                        Dispatcher.Invoke(() =>
                        {
                            mainDir = TxtRecordingDirectory?.Text?.Trim() ?? "";
                            isoDir = TxtIsoDirectory?.Text?.Trim() ?? "";
                        });
                    }
                    catch { }
                    if (string.IsNullOrWhiteSpace(mainDir))
                        mainDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "DecklinkSwitcher");
                    dirs.Add((mainDir, "PGM"));
                    if (!string.IsNullOrWhiteSpace(isoDir) && !string.Equals(isoDir, mainDir, StringComparison.OrdinalIgnoreCase))
                        dirs.Add((isoDir, "ISO"));
                    return dirs;
                },
                getLiveStatus: () => new
                {
                    pgmRec = LclRecorder.IsRecording,
                    pgmSize = LclRecorder.CurrentSizeText,
                    isoRec = IsoRecorder.IsRecording,
                    isoSource = IsoRecordingSourceKey
                },
                port: 25200)
            {
                OnLog = Log
            };
            _recordingsBrowserServer.Start();
        }

        private void BtnOpenRecordingsBrowser_Click(object sender, RoutedEventArgs e)
        {
            EnsureRecordingsBrowserStarted();
            string url = _recordingsBrowserServer?.LocalUrl ?? "http://localhost:25200/";
            string lanUrl = _recordingsBrowserServer?.GetLanUrl() ?? url;
            TxtStatus.Text = $"Recordings Browser: {lanUrl}";
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch { }
        }

        private void BtnDataSource_Click(object sender, RoutedEventArgs e)
        {
            if (_dataSourceWindow != null && _dataSourceWindow.IsVisible)
            {
                BringWindowToFront(_dataSourceWindow);
                return;
            }
            _dataSourceWindow = new DataSourceWindow(this)
            {
                Owner = this
            };
            _dataSourceWindow.Closed += (_, __) => _dataSourceWindow = null;
            _dataSourceWindow.Show();
        }

        private void BtnColorGrade_Click(object sender, RoutedEventArgs e)
        {
            if (_colorGradeWindow != null && _colorGradeWindow.IsVisible)
            {
                BringWindowToFront(_colorGradeWindow);
                return;
            }
            _colorGradeWindow = new ColorGradeWindow(
                () =>
                {
                    var list = new System.Collections.Generic.List<string>();
                    list.Add(ColorGradeEngine.PgmMasterKey);
                    foreach (var d in DynamicInputs) list.Add(d.DisplayName);
                    foreach (var w in DynamicWebcams) list.Add(w.DisplayName);
                    foreach (var s in DynamicScreens) list.Add(s.DisplayName);
                    list.Add("Local Media");
                    list.Add("NDI Source");
                    list.Add("YouTube Live");
                    list.Add("SRT Input");
                    list.Add("HTML / Web");
                    list.Add("Color Bars");
                    list.Add("Matte Color");
                    if (!string.IsNullOrWhiteSpace(ActiveColorGradeSourceKey) && !list.Contains(ActiveColorGradeSourceKey))
                        list.Insert(0, ActiveColorGradeSourceKey);
                    return list;
                },
                ActiveColorGradeSourceKey,
                SaveCurrentSettings)
            {
                Owner = this
            };
            _colorGradeWindow.Closed += (_, __) => _colorGradeWindow = null;
            _colorGradeWindow.Show();
        }

        private void BtnTeleprompter_Click(object sender, RoutedEventArgs e)
        {
            if (_teleprompterWindow != null && _teleprompterWindow.IsVisible)
            {
                BringWindowToFront(_teleprompterWindow);
                return;
            }
            _teleprompterWindow = new TeleprompterEditorWindow(SaveCurrentSettings) { Owner = this };
            _teleprompterWindow.Closed += (_, __) => _teleprompterWindow = null;
            _teleprompterWindow.Show();
        }

        private void BtnSoundboard_Click(object sender, RoutedEventArgs e)
        {
            if (_soundboardWindow != null && _soundboardWindow.IsVisible)
            {
                BringWindowToFront(_soundboardWindow);
                return;
            }
            _soundboardWindow = new SoundboardWindow(Soundboard, SaveCurrentSettings) { Owner = this };
            _soundboardWindow.Closed += (_, __) => _soundboardWindow = null;
            _soundboardWindow.Show();
        }

        private void BtnAsRunLog_Click(object sender, RoutedEventArgs e)
        {
            if (_asRunLogWindow != null && _asRunLogWindow.IsVisible)
            {
                BringWindowToFront(_asRunLogWindow);
                return;
            }
            _asRunLogWindow = new AsRunLogWindow { Owner = this };
            _asRunLogWindow.Closed += (_, __) => _asRunLogWindow = null;
            _asRunLogWindow.Show();
        }

        private MultiviewerWindow? _multiviewerWindow;

        private void BtnMultiviewer_Click(object sender, RoutedEventArgs e) => ToggleMultiviewer();

        public void ToggleMultiviewer()
        {
            if (_multiviewerWindow != null && _multiviewerWindow.IsLoaded)
            {
                _multiviewerWindow.Close();
                return;
            }

            var screens = System.Windows.Forms.Screen.AllScreens;
            var secondary = screens.FirstOrDefault(s => !s.Primary);
            bool hasSecondary = secondary != null;

            var mv = new MultiviewerWindow(this, startFullscreen: hasSecondary);
            _multiviewerWindow = mv;
            mv.Closed += (_, __) =>
            {
                if (ReferenceEquals(_multiviewerWindow, mv))
                    _multiviewerWindow = null;
                if (BtnMultiviewer != null)
                {
                    BtnMultiviewer.Background = (System.Windows.Media.Brush)FindResource("ButtonAltBg");
                    BtnMultiviewer.Content = "☷ Multiview";
                }
            };

            if (hasSecondary && secondary != null)
            {
                var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
                double dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
                double dpiY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
                mv.WindowStartupLocation = WindowStartupLocation.Manual;
                mv.Left = secondary.Bounds.Left / dpiX;
                mv.Top = secondary.Bounds.Top / dpiY;
                mv.Width = secondary.Bounds.Width / dpiX;
                mv.Height = secondary.Bounds.Height / dpiY;
            }

            mv.Show();
            if (hasSecondary) mv.WindowState = WindowState.Maximized;

            if (BtnMultiviewer != null)
            {
                BtnMultiviewer.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(21, 128, 61));
                BtnMultiviewer.Content = "✕ Multiview";
            }
        }

        public void ToggleFullscreenPreview()
        {
            if (_fullscreenWindow != null && _fullscreenWindow.IsLoaded)
            {
                CloseFullscreenPreview();
                return;
            }

            OpenFullscreenPreview();
        }

        public void OpenFullscreenPreview()
        {
            if (_fullscreenWindow != null && _fullscreenWindow.IsLoaded)
            {
                _fullscreenWindow.Activate();
                return;
            }

            var screens = System.Windows.Forms.Screen.AllScreens;
            // Prefer secondary monitor; if none found, open on current/primary monitor
            var targetScreen = screens.FirstOrDefault(s => !s.Primary) ?? System.Windows.Forms.Screen.PrimaryScreen ?? screens[0];

            var wnd = new FullscreenPreviewWindow();
            _fullscreenWindow = wnd;

            Interlocked.Exchange(ref _fullscreenFramePending, 0);
            _bmpFullscreenOutput = new System.Windows.Media.Imaging.WriteableBitmap(1920, 1080, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);

            byte[]? seedUyvy = null;
            if (_activeSourceType == 9) seedUyvy = LatestCompositeUyvy;
            else if (_activeSourceType == 10) seedUyvy = LatestExtraSourceUyvy;
            else if (_activeSourceType == 8) seedUyvy = LatestNdiUyvy;
            else if (_activeSourceType == 7) seedUyvy = LatestHtmlSourceUyvy;
            else if (_activeSourceType == 6) seedUyvy = LatestYouTubeUyvy;
            else if (_activeSourceType == 11) seedUyvy = LatestSrtUyvy;
            else if (_activeSourceType == 12) seedUyvy = LatestReplayUyvy;
            else if (_activeSourceType == 13) seedUyvy = LatestSpout2Uyvy;
            else if (_activeSourceType == 14) seedUyvy = LatestOmtUyvy;
            else if (_activeSourceType == 1 || _activeSourceType == 2) seedUyvy = BuildSyntheticUyvy1080(_activeSourceType);

            if (seedUyvy != null && seedUyvy.Length == 1920 * 1080 * 2)
            {
                byte[] seedCopy;
                lock (_pgmLock) { seedCopy = (byte[])seedUyvy.Clone(); }
                if (_fullscreenBgraBuffer == null || _fullscreenBgraBuffer.Length != 1920 * 1080 * 4)
                    _fullscreenBgraBuffer = new byte[1920 * 1080 * 4];
                ConvertUyvy1080ToBgra1080(seedCopy, _fullscreenBgraBuffer);
                _bmpFullscreenOutput.WritePixels(new Int32Rect(0, 0, 1920, 1080), _fullscreenBgraBuffer, 1920 * 4, 0);
            }
            else if ((_activeSourceType == 0 || _activeSourceType == 3 || _activeSourceType == 4 || _activeSourceType == 5) &&
                     _latestPgmFrame != null && _latestPgmFrame.Length == 1920 * 1080 * 4)
            {
                _bmpFullscreenOutput.WritePixels(new Int32Rect(0, 0, 1920, 1080), _latestPgmFrame, 1920 * 4, 0);
            }
            IsFullscreenPreviewActive = true;

            // Connect 1920x1080 composited output (already includes NDI, HTML, and Logo 1080p overlays)
            wnd.FsPreviewOutput.Source = _bmpFullscreenOutput;

            wnd.Closed += (s, e) =>
            {
                if (ReferenceEquals(_fullscreenWindow, wnd))
                {
                    _fullscreenWindow = null;
                    IsFullscreenPreviewActive = false;
                    _bmpFullscreenOutput = null;
                }
                UpdateFullscreenButton();
            };

            // Position window on target display using DPI scale
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
            double dpiX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double dpiY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

            wnd.WindowStartupLocation = WindowStartupLocation.Manual;
            wnd.Left = (targetScreen.Bounds.Left + 50) / dpiX;
            wnd.Top = (targetScreen.Bounds.Top + 50) / dpiY;
            wnd.Width = Math.Max(480, (targetScreen.Bounds.Width - 100) / dpiX);
            wnd.Height = Math.Max(270, (targetScreen.Bounds.Height - 100) / dpiY);

            wnd.Show();
            wnd.WindowState = WindowState.Maximized;

            UpdateFullscreenButton();
            Log($"Fullscreen preview (1920x1080) opened on {targetScreen.DeviceName} ({targetScreen.Bounds.Width}x{targetScreen.Bounds.Height}).");
        }

        public void CloseFullscreenPreview()
        {
            var wnd = _fullscreenWindow;
            _fullscreenWindow = null;
            IsFullscreenPreviewActive = false;
            _bmpFullscreenOutput = null;
            if (wnd != null && wnd.IsLoaded)
            {
                wnd.Close();
            }
            UpdateFullscreenButton();
        }

        private void UpdateFullscreenButton()
        {
            if (BtnFullscreenPreview != null)
            {
                bool isOpen = _fullscreenWindow != null && _fullscreenWindow.IsLoaded;
                BtnFullscreenPreview.Content = isOpen ? "✕ Exit Fullscreen" : "⛶ Fullscreen Preview";
                BtnFullscreenPreview.Background = isOpen
                    ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(198, 40, 40))
                    : (System.Windows.Media.Brush)FindResource("ButtonAltBg");
            }
        }


        private bool _updatingAuxUi = false;
        private volatile (int Number, string Name)[] _cachedAuxMultiviewCells = Array.Empty<(int, string)>();

        private void RefreshAuxMultiviewGridCache()
        {
            var cells = GetMultiviewerSourceCells();
            var arr = new (int Number, string Name)[cells.Count];
            for (int i = 0; i < cells.Count; i++)
                arr[i] = (cells[i].Number, cells[i].Name);
            _cachedAuxMultiviewCells = arr;
        }

        private void InitializeAuxOutputSelectors(System.Collections.Generic.List<DeckLinkDeviceInfo> devices, string[] outFormats, AppSettings settings)
        {
            _updatingAuxUi = true;
            try
            {
                void SetupSlot(
                    System.Windows.Controls.ComboBox? cmbDev,
                    System.Windows.Controls.ComboBox? cmbFmt,
                    System.Windows.Controls.ComboBox? cmbSrc,
                    string savedDev,
                    string savedFmt,
                    string savedSrc,
                    DeckLinkAuxOutput aux)
                {
                    if (cmbDev != null)
                    {
                        cmbDev.ItemsSource = new System.Collections.Generic.List<DeckLinkDeviceInfo>(devices);
                        int idx = !string.IsNullOrWhiteSpace(savedDev) ? devices.FindIndex(d => d.DisplayName == savedDev) : -1;
                        cmbDev.SelectedIndex = idx >= 0 ? idx : 0;
                    }
                    if (cmbFmt != null)
                    {
                        cmbFmt.ItemsSource = outFormats;
                        string fmt = string.IsNullOrWhiteSpace(savedFmt) ? "1080i 50" : savedFmt;
                        cmbFmt.SelectedItem = Array.IndexOf(outFormats, fmt) >= 0 ? fmt : "1080i 50";
                    }
                    if (cmbSrc != null)
                    {
                        string src = string.IsNullOrWhiteSpace(savedSrc) ? DeckLinkAuxOutputManager.SourcePgm : savedSrc;
                        aux.SourceKey = src;
                        PopulateAuxSourceCombo(cmbSrc, src);
                    }
                }

                SetupSlot(CmbAux1Device, CmbAux1Format, CmbAux1Source, settings.Aux1Device, settings.Aux1Format, settings.Aux1Source, DeckLinkAuxOutputManager.Aux1);
                SetupSlot(CmbAux2Device, CmbAux2Format, CmbAux2Source, settings.Aux2Device, settings.Aux2Format, settings.Aux2Source, DeckLinkAuxOutputManager.Aux2);
            }
            finally { _updatingAuxUi = false; }

            DeckLinkAuxOutputManager.MultiviewInfoProvider = GetAuxMultiviewInfo;
        }

        private void PopulateAuxSourceCombo(System.Windows.Controls.ComboBox cmb, string current)
        {
            cmb.Items.Clear();
            cmb.Items.Add(DeckLinkAuxOutputManager.SourcePgm);
            cmb.Items.Add(OutputManager.CleanFeedSourceKey);
            cmb.Items.Add(DeckLinkAuxOutputManager.SourceMultiviewer);
            var srcs = BuildIsoSelectableSourceList();
            foreach (var s in srcs)
            {
                if (!string.IsNullOrWhiteSpace(s))
                    cmb.Items.Add(s);
            }
            cmb.SelectedItem = current;
            if (cmb.SelectedIndex < 0 && cmb.Items.Count > 0)
                cmb.SelectedIndex = 0;
        }

        private string ResolveActiveSourceDisplayName(int srcType, DeckLinkDevice? dl, ScreenInputViewModel? scr, WebcamInputViewModel? cam, string? compSceneId, DynamicExtraSource? extra)
        {
            return srcType switch
            {
                0 => DynamicInputs.FirstOrDefault(d => d.Device == dl)?.DisplayName ?? dl?._roleName ?? "",
                1 => "Color Bars",
                2 => "Matte Color",
                3 => "Local Video",
                4 => scr?.DisplayName ?? "Screen",
                5 => cam?.DisplayName ?? "Webcam",
                6 => "YouTube Live",
                7 => "HTML / Web",
                8 => "NDI Source",
                9 => !string.IsNullOrEmpty(compSceneId)
                        ? (_extraCompositeScenes.FirstOrDefault(s => string.Equals(s.Config.Id, compSceneId, StringComparison.OrdinalIgnoreCase))?.Config.Name ?? "Multi-Box")
                        : "Multi-Box",
                10 => extra?.Config.Name ?? "",
                11 => "SRT Input",
                12 => "Instant Replay",
                13 => "Spout2 Input",
                14 => "OMT Input",
                _ => ""
            };
        }

        private (string PgmName, string PvwName, (int Number, string Name)[] GridCells) GetAuxMultiviewInfo()
        {
            string pgm = ResolveActiveSourceDisplayName(_activeSourceType, _activeInput, _activeScreen, _activeWebcam, _activeCompositeSceneId, _activeExtraSource);
            string pvw = _isPvwModeEnabled
                ? ResolveActiveSourceDisplayName(_pvwSourceType, _pvwInput, _pvwScreen, _pvwWebcam, _pvwCompositeSceneId, _pvwExtraSource)
                : "";
            var cells = _cachedAuxMultiviewCells;
            return (pgm, pvw, cells);
        }

        private void CmbAux1Source_DropDownOpened(object? sender, EventArgs e)
        {
            if (CmbAux1Source == null) return;
            _updatingAuxUi = true;
            try { PopulateAuxSourceCombo(CmbAux1Source, CmbAux1Source.SelectedItem?.ToString() ?? DeckLinkAuxOutputManager.Aux1.SourceKey); }
            finally { _updatingAuxUi = false; }
        }

        private void CmbAux2Source_DropDownOpened(object? sender, EventArgs e)
        {
            if (CmbAux2Source == null) return;
            _updatingAuxUi = true;
            try { PopulateAuxSourceCombo(CmbAux2Source, CmbAux2Source.SelectedItem?.ToString() ?? DeckLinkAuxOutputManager.Aux2.SourceKey); }
            finally { _updatingAuxUi = false; }
        }

        private void CmbAux1Source_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_updatingAuxUi || CmbAux1Source?.SelectedItem is not string src) return;
            DeckLinkAuxOutputManager.Aux1.SourceKey = src;
            CallReturnBridge.ResolveCustomReturnUyvy1080 = ResolveIsoOrReturnUyvy1080;
            if (IsLoaded && !_isLoadingSettings) SaveCurrentSettings();
            if (DeckLinkAuxOutputManager.Aux1.IsRunning && TxtStatus != null)
                TxtStatus.Text = $"AUX 1 switched live to: {src}";
        }

        private void CmbAux2Source_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_updatingAuxUi || CmbAux2Source?.SelectedItem is not string src) return;
            DeckLinkAuxOutputManager.Aux2.SourceKey = src;
            CallReturnBridge.ResolveCustomReturnUyvy1080 = ResolveIsoOrReturnUyvy1080;
            if (IsLoaded && !_isLoadingSettings) SaveCurrentSettings();
            if (DeckLinkAuxOutputManager.Aux2.IsRunning && TxtStatus != null)
                TxtStatus.Text = $"AUX 2 switched live to: {src}";
        }

        private void BtnAux1Start_Click(object sender, RoutedEventArgs e)
            => ToggleAuxOutputSlot(DeckLinkAuxOutputManager.Aux1, CmbAux1Device, CmbAux1Format, CmbAux1Source, BtnAux1Start);

        private void BtnAux2Start_Click(object sender, RoutedEventArgs e)
            => ToggleAuxOutputSlot(DeckLinkAuxOutputManager.Aux2, CmbAux2Device, CmbAux2Format, CmbAux2Source, BtnAux2Start);

        private void ToggleAuxOutputSlot(
            DeckLinkAuxOutput aux,
            System.Windows.Controls.ComboBox? cmbDev,
            System.Windows.Controls.ComboBox? cmbFmt,
            System.Windows.Controls.ComboBox? cmbSrc,
            System.Windows.Controls.Button? btn)
        {
            if (aux.IsRunning)
            {
                aux.Stop();
                if (cmbDev != null) cmbDev.IsEnabled = true;
                if (cmbFmt != null) cmbFmt.IsEnabled = true;
                if (btn != null) ApplyOutputButtonStyle(btn, false, $"■ STOP {aux.Label}", $"START {aux.Label}");
                if (TxtStatus != null) TxtStatus.Text = $"{aux.Label} stopped.";
                return;
            }

            if (cmbDev?.SelectedItem is not DeckLinkDeviceInfo dev || dev.Index < 0)
            {
                System.Windows.MessageBox.Show($"Please select a spare DeckLink output port for {aux.Label}.", aux.Label, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (CmbOutput?.SelectedItem is DeckLinkDeviceInfo pgmOut && pgmOut.Index == dev.Index && _activeOutput != null)
            {
                System.Windows.MessageBox.Show($"'{dev.DisplayName}' is already in use by Primary PGM Output. Select a different DeckLink port.", aux.Label, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (DeckLinkAuxOutputManager.IsDeviceIndexInUse(dev.Index, excludeSlot: aux.SlotIndex))
            {
                System.Windows.MessageBox.Show($"'{dev.DisplayName}' is already in use by another Aux output.", aux.Label, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string fmtStr = cmbFmt?.SelectedItem?.ToString() ?? "1080i 50";
            string srcKey = cmbSrc?.SelectedItem?.ToString() ?? DeckLinkAuxOutputManager.SourcePgm;
            RefreshAuxMultiviewGridCache();
            CallReturnBridge.ResolveCustomReturnUyvy1080 = ResolveIsoOrReturnUyvy1080;
            DeckLinkAuxOutputManager.MultiviewInfoProvider = GetAuxMultiviewInfo;

            if (!aux.Start(dev.Index, dev.DisplayName, ParseDisplayMode(fmtStr), srcKey, out string err))
            {
                System.Windows.MessageBox.Show($"Failed to start {aux.Label} on '{dev.DisplayName}':\n{err}", aux.Label, MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            if (cmbDev != null) cmbDev.IsEnabled = false;
            if (cmbFmt != null) cmbFmt.IsEnabled = false;
            if (btn != null) ApplyOutputButtonStyle(btn, true, $"■ STOP {aux.Label}", $"START {aux.Label}");
            SaveCurrentSettings();
            if (TxtStatus != null) TxtStatus.Text = $"{aux.Label} live on {dev.DisplayName} ({fmtStr}) ← {srcKey}";
        }

        public static void OutputProgramAudioAndVideo(IntPtr modifiedAudioBuffer, uint audioSampleCount, byte[] uyvyBytes, bool writeSystemAudio = true)
            => OutputManager.OutputProgramAudioAndVideo(modifiedAudioBuffer, audioSampleCount, uyvyBytes, writeSystemAudio);

        public static void PushFullscreenPreviewFrame(byte[]? uyvyBytes)
            => OutputManager.PushFullscreenPreviewFrame(uyvyBytes);

    }
}
