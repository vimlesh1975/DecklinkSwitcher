using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;
using Brush = System.Windows.Media.Brush;
using FontFamily = System.Windows.Media.FontFamily;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Dedicated ATEM-style broadcast Audio Mixer Console window featuring vertical channel strips,
    /// stereo segmented L/R VU meters with peak hold, long-throw faders with dB readout,
    /// illuminated ON / AFV / OFF / PFL buttons, and a pinned MASTER (PGM) bus strip.
    /// </summary>
    public sealed class AudioMixerWindow : Window
    {
        public sealed class MixerChannelBinding
        {
            public string Key { get; init; } = "";
            public string Name { get; init; } = "";
            public string Category { get; init; } = "INPUT";
            public string PflKey { get; init; } = "";
            public bool SupportsAfv { get; init; } = true;
            public bool SupportsPfl { get; init; } = true;
            public Func<double> GetGain { get; init; } = () => 1.0;
            public Action<double> SetGain { get; init; } = _ => { };
            public Func<AudioState> GetState { get; init; } = () => AudioState.AFV;
            public Action<AudioState> SetState { get; init; } = _ => { };
            public Func<(double L, double R)> GetMeters { get; init; } = () => (0, 0);
            public Func<bool> IsOnAir { get; init; } = () => false;
        }

        private sealed class StripUi
        {
            public MixerChannelBinding Binding = null!;
            public Border TallyLed = null!;
            public TextBlock TxtDb = null!;
            public Slider Fader = null!;
            public Button BtnOn = null!;
            public Button? BtnAfv;
            public Button BtnOff = null!;
            public Button BtnDsp = null!;
            public ToggleButton? BtnPfl;
            public VuMeterControl MeterL = null!;
            public VuMeterControl MeterR = null!;
            public Border ClipLed = null!;
            public bool Updating;
        }

        private readonly Func<List<MixerChannelBinding>> _buildChannels;
        private readonly Func<double> _getMasterGain;
        private readonly Action<double> _setMasterGain;
        private readonly Func<(double L, double R)> _getMasterMeters;
        private readonly Func<bool> _getMonitorEnabled;
        private readonly Action<bool> _setMonitorEnabled;
        private readonly Func<string> _getActivePgmName;
        private readonly Action _onPersist;

        private readonly StackPanel _stripRack;
        private readonly List<StripUi> _strips = new();
        private readonly TextBlock _txtPgmInfo;
        private readonly Button _btnClearPfl;
        private readonly ToggleButton _btnMonitor;
        private readonly ToggleButton _btnAutoDuck;
        private readonly ToggleButton _btnDim;

        // Master strip controls
        private readonly VuMeterControl _masterMeterL;
        private readonly VuMeterControl _masterMeterR;
        private readonly Slider _masterFader;
        private readonly TextBlock _txtMasterDb;
        private readonly Border _masterClipLed;
        private readonly Button _btnMasterDsp;
        private readonly ProgressBar _masterGrBar;
        private readonly TextBlock _txtMasterGr;
        private bool _updatingMaster;
        private double _preDimGain = 1.0;
        private bool _isDimmed;

        private readonly DispatcherTimer _meterTimer;

        public AudioMixerWindow(
            Func<List<MixerChannelBinding>> buildChannels,
            Func<double> getMasterGain,
            Action<double> setMasterGain,
            Func<(double L, double R)> getMasterMeters,
            Func<bool> getMonitorEnabled,
            Action<bool> setMonitorEnabled,
            Func<string> getActivePgmName,
            Action onPersist)
        {
            _buildChannels = buildChannels;
            _getMasterGain = getMasterGain;
            _setMasterGain = setMasterGain;
            _getMasterMeters = getMasterMeters;
            _getMonitorEnabled = getMonitorEnabled;
            _setMonitorEnabled = setMonitorEnabled;
            _getActivePgmName = getActivePgmName;
            _onPersist = onPersist;

            Title = "🎚 Audio Mixer Console (ATEM Style)";
            Width = 1280;
            Height = 620;
            MinWidth = 860;
            MinHeight = 520;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(17, 20, 28));
            Foreground = Brushes.White;

            var root = new DockPanel { Margin = new Thickness(10) };

            // TOP CONSOLE BAR
            var topBar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var leftTitle = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            leftTitle.Children.Add(new TextBlock
            {
                Text = "🎚 AUDIO MIXER CONSOLE",
                FontSize = 15,
                FontWeight = FontWeights.Black,
                Foreground = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                VerticalAlignment = VerticalAlignment.Center
            });
            _txtPgmInfo = new TextBlock
            {
                Text = "  •  PGM: —",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(248, 113, 113)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            leftTitle.Children.Add(_txtPgmInfo);
            DockPanel.SetDock(leftTitle, Dock.Left);
            topBar.Children.Add(leftTitle);

            var topActions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Button MakeTopBtn(string text, byte r, byte g, byte b, RoutedEventHandler onClick, string? tip = null)
            {
                var btn = new Button
                {
                    Content = text,
                    Height = 28,
                    Padding = new Thickness(10, 0, 10, 0),
                    Margin = new Thickness(6, 0, 0, 0),
                    Background = new SolidColorBrush(Color.FromRgb(r, g, b)),
                    Foreground = Brushes.White,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    ToolTip = tip
                };
                btn.Click += onClick;
                return btn;
            }

            _btnAutoDuck = new ToggleButton
            {
                Content = "Auto-Ducking",
                Height = 28,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(6, 0, 0, 0),
                IsChecked = MainWindow.Soundboard.AutoDuckEnabled,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Automatically duck music/system audio when a microphone speaks"
            };
            _btnAutoDuck.Checked += (_, __) => { MainWindow.Soundboard.AutoDuckEnabled = true; MainWindow.BgmPlayer.AutoDuckUnderMic = true; StyleToggle(_btnAutoDuck, true, Color.FromRgb(14, 116, 144)); };
            _btnAutoDuck.Unchecked += (_, __) => { MainWindow.Soundboard.AutoDuckEnabled = false; MainWindow.BgmPlayer.AutoDuckUnderMic = false; StyleToggle(_btnAutoDuck, false, Color.FromRgb(14, 116, 144)); };
            StyleToggle(_btnAutoDuck, _btnAutoDuck.IsChecked == true, Color.FromRgb(14, 116, 144));
            topActions.Children.Add(_btnAutoDuck);

            _btnClearPfl = MakeTopBtn("Clear PFL", 180, 83, 9, (_, __) => ClearAllPfl(), "Turn off all PFL (Pre-Fader Listen) solos");
            topActions.Children.Add(_btnClearPfl);
            topActions.Children.Add(MakeTopBtn("Reset 0 dB", 51, 65, 85, (_, __) => ResetAllUnity(), "Snap all channel faders to 0.0 dB (unity)"));
            topActions.Children.Add(MakeTopBtn("↻ Refresh", 37, 99, 235, (_, __) => RebuildStrips(), "Reload dynamic sources into mixer console"));

            DockPanel.SetDock(topActions, Dock.Right);
            topBar.Children.Add(topActions);

            DockPanel.SetDock(topBar, Dock.Top);
            root.Children.Add(topBar);

            // PINNED RIGHT: MASTER (PGM) STRIP
            var masterBorder = new Border
            {
                Width = 176,
                Margin = new Thickness(10, 0, 0, 0),
                Padding = new Thickness(10, 10, 10, 10),
                Background = new SolidColorBrush(Color.FromRgb(26, 31, 44)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(220, 38, 38)),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(8)
            };
            var masterDock = new DockPanel();

            var masterHeader = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            var mhTop = new DockPanel();
            _masterClipLed = new Border
            {
                Width = 38,
                Height = 16,
                CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(Color.FromRgb(45, 52, 68)),
                Cursor = Cursors.Hand,
                ToolTip = "Peak Clip Indicator (click to reset)",
                Child = new TextBlock { Text = "CLIP", FontSize = 9, FontWeight = FontWeights.Black, Foreground = Brushes.LightGray, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            _masterClipLed.MouseLeftButtonDown += (_, __) =>
            {
                _masterClipLed.Background = new SolidColorBrush(Color.FromRgb(45, 52, 68));
                _masterMeterL.ResetPeakHold();
                _masterMeterR.ResetPeakHold();
            };
            DockPanel.SetDock(_masterClipLed, Dock.Right);
            mhTop.Children.Add(_masterClipLed);
            mhTop.Children.Add(new TextBlock
            {
                Text = "MASTER PGM",
                FontSize = 12,
                FontWeight = FontWeights.Black,
                Foreground = new SolidColorBrush(Color.FromRgb(248, 113, 113)),
                VerticalAlignment = VerticalAlignment.Center
            });
            masterHeader.Children.Add(mhTop);
            masterHeader.Children.Add(new TextBlock
            {
                Text = "PROGRAM STEREO BUS",
                FontSize = 9,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                Margin = new Thickness(0, 2, 0, 0)
            });
            DockPanel.SetDock(masterHeader, Dock.Top);
            masterDock.Children.Add(masterHeader);

            // Master bottom controls
            var masterBottom = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            _txtMasterDb = new TextBlock
            {
                Text = FormatDb(_getMasterGain()),
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                FontFamily = new FontFamily("Consolas"),
                Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 6),
                Cursor = Cursors.Hand,
                ToolTip = "Click to snap Master to 0.0 dB"
            };
            _txtMasterDb.MouseLeftButtonDown += (_, __) => { _masterFader.Value = 1.0; };
            masterBottom.Children.Add(_txtMasterDb);

            _btnDim = new ToggleButton
            {
                Content = "DIM (-15 dB)",
                Height = 26,
                Margin = new Thickness(0, 0, 0, 5),
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            _btnDim.Checked += (_, __) =>
            {
                _preDimGain = _getMasterGain();
                _isDimmed = true;
                _masterFader.Value = Math.Clamp(_preDimGain * 0.18, 0.0, 1.5);
                StyleToggle(_btnDim, true, Color.FromRgb(217, 119, 6));
            };
            _btnDim.Unchecked += (_, __) =>
            {
                _isDimmed = false;
                _masterFader.Value = Math.Clamp(_preDimGain, 0.0, 1.5);
                StyleToggle(_btnDim, false, Color.FromRgb(217, 119, 6));
            };
            StyleToggle(_btnDim, false, Color.FromRgb(217, 119, 6));
            masterBottom.Children.Add(_btnDim);

            // Master Bus DSP (Compressor + Limiter) button + compact GR meter
            _btnMasterDsp = new Button
            {
                Content = "🛡 MASTER DSP",
                Height = 26,
                Margin = new Thickness(0, 0, 0, 4),
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Open Master Bus Broadcast Compressor & Brickwall Limiter"
            };
            _btnMasterDsp.Click += (_, __) =>
            {
                var dlg = new MasterAudioDspWindow(_onPersist) { Owner = this };
                dlg.ShowDialog();
                RefreshMasterDspButton();
            };
            RefreshMasterDspButton();
            masterBottom.Children.Add(_btnMasterDsp);

            var grRow = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            _txtMasterGr = new TextBlock
            {
                Text = "GR 0.0",
                FontSize = 8.5,
                FontFamily = new FontFamily("Consolas"),
                Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36)),
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(_txtMasterGr, Dock.Left);
            grRow.Children.Add(_txtMasterGr);
            _masterGrBar = new ProgressBar
            {
                Minimum = 0,
                Maximum = 18,
                Height = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
                Foreground = new SolidColorBrush(Color.FromRgb(245, 158, 11)),
                BorderThickness = new Thickness(0),
                ToolTip = "Master Bus Gain Reduction (dB)"
            };
            grRow.Children.Add(_masterGrBar);
            masterBottom.Children.Add(grRow);

            _btnMonitor = new ToggleButton
            {
                Content = "🔊 PC MONITOR",
                Height = 28,
                IsChecked = _getMonitorEnabled(),
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            _btnMonitor.Checked += (_, __) => { _setMonitorEnabled(true); StyleToggle(_btnMonitor, true, Color.FromRgb(22, 163, 74)); };
            _btnMonitor.Unchecked += (_, __) => { _setMonitorEnabled(false); StyleToggle(_btnMonitor, false, Color.FromRgb(22, 163, 74)); };
            StyleToggle(_btnMonitor, _btnMonitor.IsChecked == true, Color.FromRgb(22, 163, 74));
            masterBottom.Children.Add(_btnMonitor);

            DockPanel.SetDock(masterBottom, Dock.Bottom);
            masterDock.Children.Add(masterBottom);

            // Master center: Fader + Wide Stereo VU Meters + dB scale
            var masterMid = new Grid();
            masterMid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            masterMid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            masterMid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            masterMid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            masterMid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });

            _masterFader = new Slider
            {
                Orientation = Orientation.Vertical,
                Minimum = 0.0,
                Maximum = 1.5,
                Value = Math.Clamp(_getMasterGain(), 0.0, 1.5),
                TickFrequency = 0.25,
                TickPlacement = TickPlacement.Both,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 4)
            };
            _masterFader.ValueChanged += (_, e) =>
            {
                if (_updatingMaster) return;
                _setMasterGain(e.NewValue);
                _txtMasterDb.Text = FormatDb(e.NewValue);
            };
            _masterFader.MouseDoubleClick += (_, __) => _masterFader.Value = 1.0;
            Grid.SetColumn(_masterFader, 0);
            masterMid.Children.Add(_masterFader);

            var dbScale = BuildDbScale();
            Grid.SetColumn(dbScale, 1);
            masterMid.Children.Add(dbScale);

            _masterMeterL = new VuMeterControl { Width = 18 };
            _masterMeterR = new VuMeterControl { Width = 18 };
            Grid.SetColumn(_masterMeterL, 2);
            Grid.SetColumn(_masterMeterR, 4);
            masterMid.Children.Add(_masterMeterL);
            masterMid.Children.Add(_masterMeterR);

            masterDock.Children.Add(masterMid);
            masterBorder.Child = masterDock;

            DockPanel.SetDock(masterBorder, Dock.Right);
            root.Children.Add(masterBorder);

            // LEFT/CENTER: HORIZONTAL SCROLLABLE CHANNEL STRIP RACK
            var rackScroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Background = new SolidColorBrush(Color.FromRgb(12, 15, 22)),
                Padding = new Thickness(6)
            };
            _stripRack = new StackPanel { Orientation = Orientation.Horizontal };
            rackScroll.Content = _stripRack;

            root.Children.Add(new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(42, 52, 74)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Child = rackScroll
            });

            Content = root;

            RebuildStrips();

            _meterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _meterTimer.Tick += MeterTimer_Tick;
            _meterTimer.Start();

            Closed += (_, __) => _meterTimer.Stop();
        }

        public void RebuildStrips()
        {
            _stripRack.Children.Clear();
            _strips.Clear();

            var channels = _buildChannels();
            foreach (var ch in channels)
            {
                var strip = BuildChannelStrip(ch);
                _strips.Add(strip);
            }
        }

        private StripUi BuildChannelStrip(MixerChannelBinding ch)
        {
            var ui = new StripUi { Binding = ch };

            var card = new Border
            {
                Width = 114,
                Margin = new Thickness(0, 0, 6, 0),
                Padding = new Thickness(7, 8, 7, 8),
                Background = new SolidColorBrush(Color.FromRgb(25, 31, 45)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(47, 58, 82)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7)
            };

            var dock = new DockPanel();

            // Header: Tally LED + Name + Category + Clip
            var header = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
            var topRow = new DockPanel();
            ui.TallyLed = new Border
            {
                Width = 10,
                Height = 10,
                CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(Color.FromRgb(55, 65, 81)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0)
            };
            DockPanel.SetDock(ui.TallyLed, Dock.Left);
            topRow.Children.Add(ui.TallyLed);

            ui.ClipLed = new Border
            {
                Width = 10,
                Height = 10,
                CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(Color.FromRgb(40, 46, 60)),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                ToolTip = "Clip indicator (click to clear)"
            };
            ui.ClipLed.MouseLeftButtonDown += (_, __) =>
            {
                ui.ClipLed.Background = new SolidColorBrush(Color.FromRgb(40, 46, 60));
                ui.MeterL.ResetPeakHold();
                ui.MeterR.ResetPeakHold();
            };
            DockPanel.SetDock(ui.ClipLed, Dock.Right);
            topRow.Children.Add(ui.ClipLed);

            topRow.Children.Add(new TextBlock
            {
                Text = ch.Category,
                FontSize = 8.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252)),
                VerticalAlignment = VerticalAlignment.Center
            });
            header.Children.Add(topRow);

            header.Children.Add(new TextBlock
            {
                Text = ch.Name,
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 3, 0, 0),
                ToolTip = ch.Name
            });
            DockPanel.SetDock(header, Dock.Top);
            dock.Children.Add(header);

            // Bottom: dB Readout + ATEM ON / AFV / OFF + PFL
            var bottom = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            ui.TxtDb = new TextBlock
            {
                Text = FormatDb(ch.GetGain()),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                FontFamily = new FontFamily("Consolas"),
                Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 5),
                Cursor = Cursors.Hand,
                ToolTip = "Click to snap to 0.0 dB (unity)"
            };
            ui.TxtDb.MouseLeftButtonDown += (_, __) => { ui.Fader.Value = 1.0; };
            bottom.Children.Add(ui.TxtDb);

            // Mode buttons (ON / AFV / OFF)
            var modeGrid = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            if (ch.SupportsAfv)
            {
                modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
                modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
                modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }
            else
            {
                modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
                modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }

            Button MakeModeBtn(string text, AudioState state)
            {
                var b = new Button
                {
                    Content = text,
                    Height = 24,
                    FontSize = 9.5,
                    FontWeight = FontWeights.Black,
                    Foreground = Brushes.White,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand
                };
                b.Click += (_, __) =>
                {
                    ch.SetState(state);
                    RefreshModeButtons(ui);
                RefreshChannelDspButton(ui);
                    _onPersist();
                };
                return b;
            }

            ui.BtnOn = MakeModeBtn("ON", AudioState.ON);
            ui.BtnOff = MakeModeBtn("OFF", AudioState.OFF);
            Grid.SetColumn(ui.BtnOn, 0);
            modeGrid.Children.Add(ui.BtnOn);

            if (ch.SupportsAfv)
            {
                ui.BtnAfv = MakeModeBtn("AFV", AudioState.AFV);
                Grid.SetColumn(ui.BtnAfv, 2);
                Grid.SetColumn(ui.BtnOff, 4);
                modeGrid.Children.Add(ui.BtnAfv);
                modeGrid.Children.Add(ui.BtnOff);
            }
            else
            {
                Grid.SetColumn(ui.BtnOff, 2);
                modeGrid.Children.Add(ui.BtnOff);
            }
            bottom.Children.Add(modeGrid);

            ui.BtnDsp = new Button
            {
                Content = "DSP",
                Height = 20,
                Margin = new Thickness(0, 0, 0, 4),
                FontSize = 9,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Per-channel Audio Delay (0-500 ms), Noise Gate & Compressor"
            };
            ui.BtnDsp.Click += (_, __) =>
            {
                var dlg = new ChannelAudioDspWindow(ch.Key, ch.Name, _onPersist) { Owner = this };
                dlg.ShowDialog();
                RefreshChannelDspButton(ui);
            };
            RefreshChannelDspButton(ui);
            bottom.Children.Add(ui.BtnDsp);

            if (ch.SupportsPfl && !string.IsNullOrWhiteSpace(ch.PflKey))
            {
                ui.BtnPfl = new ToggleButton
                {
                    Content = "PFL SOLO",
                    Height = 22,
                    FontSize = 9.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    IsChecked = MainWindow.ActivePflChannels.ContainsKey(ch.PflKey)
                };
                ui.BtnPfl.Checked += (_, __) => { MainWindow.SetChannelPfl(ch.PflKey, true); StyleToggle(ui.BtnPfl, true, Color.FromRgb(217, 119, 6)); };
                ui.BtnPfl.Unchecked += (_, __) => { MainWindow.SetChannelPfl(ch.PflKey, false); StyleToggle(ui.BtnPfl, false, Color.FromRgb(217, 119, 6)); };
                StyleToggle(ui.BtnPfl, ui.BtnPfl.IsChecked == true, Color.FromRgb(217, 119, 6));
                bottom.Children.Add(ui.BtnPfl);
            }
            else
            {
                bottom.Children.Add(new Border { Height = 22 });
            }

            DockPanel.SetDock(bottom, Dock.Bottom);
            dock.Children.Add(bottom);

            // Center: Fader + Stereo VU Meters
            var mid = new Grid();
            mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(13) });
            mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
            mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(13) });

            ui.Fader = new Slider
            {
                Orientation = Orientation.Vertical,
                Minimum = 0.0,
                Maximum = 1.5,
                Value = Math.Clamp(ch.GetGain(), 0.0, 1.5),
                TickFrequency = 0.25,
                TickPlacement = TickPlacement.TopLeft,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 4)
            };
            ui.Fader.ValueChanged += (_, e) =>
            {
                if (ui.Updating) return;
                ch.SetGain(e.NewValue);
                ui.TxtDb.Text = FormatDb(e.NewValue);
            };
            ui.Fader.MouseDoubleClick += (_, __) => ui.Fader.Value = 1.0;
            Grid.SetColumn(ui.Fader, 0);
            mid.Children.Add(ui.Fader);

            ui.MeterL = new VuMeterControl { Width = 11 };
            ui.MeterR = new VuMeterControl { Width = 11 };
            Grid.SetColumn(ui.MeterL, 1);
            Grid.SetColumn(ui.MeterR, 3);
            mid.Children.Add(ui.MeterL);
            mid.Children.Add(ui.MeterR);

            dock.Children.Add(mid);
            card.Child = dock;
            _stripRack.Children.Add(card);

            RefreshModeButtons(ui);
            return ui;
        }

        private void MeterTimer_Tick(object? sender, EventArgs e)
        {
            _txtPgmInfo.Text = $"  •  PGM: {_getActivePgmName()}";
            int pflCount = MainWindow.ActivePflChannels.Count;
            _btnClearPfl.Content = pflCount > 0 ? $"Clear PFL ({pflCount})" : "Clear PFL";
            _btnClearPfl.Background = new SolidColorBrush(pflCount > 0
                ? Color.FromRgb(217, 119, 6)
                : Color.FromRgb(55, 65, 81));

            // Master bus
            var (ml, mr) = _getMasterMeters();
            _masterMeterL.SetLevel(ml);
            _masterMeterR.SetLevel(mr);
            if (ml >= 98 || mr >= 98)
                _masterClipLed.Background = new SolidColorBrush(Color.FromRgb(220, 38, 38));

            float masterGr = AudioDspManager.MasterProcessor.GainReductionDb;
            _masterGrBar.Value = Math.Clamp(masterGr, 0, 18);
            _txtMasterGr.Text = masterGr >= 0.1f ? $"GR -{masterGr:0.0}" : "GR 0.0";
            RefreshMasterDspButton();

            if (!_isDimmed)
            {
                double mg = Math.Clamp(_getMasterGain(), 0.0, 1.5);
                if (Math.Abs(_masterFader.Value - mg) > 0.015)
                {
                    _updatingMaster = true;
                    _masterFader.Value = mg;
                    _txtMasterDb.Text = FormatDb(mg);
                    _updatingMaster = false;
                }
            }

            // Channel strips
            foreach (var ui in _strips)
            {
                var (l, r) = ui.Binding.GetMeters();
                ui.MeterL.SetLevel(l);
                ui.MeterR.SetLevel(r);
                if (l >= 98 || r >= 98)
                    ui.ClipLed.Background = new SolidColorBrush(Color.FromRgb(220, 38, 38));

                double g = Math.Clamp(ui.Binding.GetGain(), 0.0, 1.5);
                if (Math.Abs(ui.Fader.Value - g) > 0.015)
                {
                    ui.Updating = true;
                    ui.Fader.Value = g;
                    ui.TxtDb.Text = FormatDb(g);
                    ui.Updating = false;
                }

                RefreshModeButtons(ui);
                RefreshChannelDspButton(ui);

                if (ui.BtnPfl != null && !string.IsNullOrWhiteSpace(ui.Binding.PflKey))
                {
                    bool pfl = MainWindow.ActivePflChannels.ContainsKey(ui.Binding.PflKey);
                    if (ui.BtnPfl.IsChecked != pfl)
                    {
                        ui.BtnPfl.IsChecked = pfl;
                        StyleToggle(ui.BtnPfl, pfl, Color.FromRgb(217, 119, 6));
                    }
                }
            }
        }

        private static void RefreshModeButtons(StripUi ui)
        {
            var st = ui.Binding.GetState();
            bool onAir = ui.Binding.IsOnAir();

            ui.BtnOn.Background = new SolidColorBrush(st == AudioState.ON ? Color.FromRgb(22, 163, 74) : Color.FromRgb(45, 52, 68));
            if (ui.BtnAfv != null)
                ui.BtnAfv.Background = new SolidColorBrush(st == AudioState.AFV ? Color.FromRgb(217, 119, 6) : Color.FromRgb(45, 52, 68));
            ui.BtnOff.Background = new SolidColorBrush(st == AudioState.OFF ? Color.FromRgb(185, 28, 28) : Color.FromRgb(45, 52, 68));

            bool isLiveAudio = st == AudioState.ON || (st == AudioState.AFV && onAir);
            ui.TallyLed.Background = new SolidColorBrush(isLiveAudio
                ? (onAir ? Color.FromRgb(239, 68, 68) : Color.FromRgb(34, 197, 94))
                : (st == AudioState.AFV ? Color.FromRgb(245, 158, 11) : Color.FromRgb(55, 65, 81)));
        }

        private void ClearAllPfl()
        {
            MainWindow.ActivePflChannels.Clear();
            SystemAudioPlayer.IsPflActive = false;
            foreach (var ui in _strips)
            {
                if (ui.BtnPfl != null)
                {
                    ui.BtnPfl.IsChecked = false;
                    StyleToggle(ui.BtnPfl, false, Color.FromRgb(217, 119, 6));
                }
            }
        }

        private void ResetAllUnity()
        {
            foreach (var ui in _strips)
                ui.Fader.Value = 1.0;
            _masterFader.Value = 1.0;
            _onPersist();
        }

        private static void StyleToggle(ToggleButton tb, bool active, Color activeColor)
        {
            tb.Background = new SolidColorBrush(active ? activeColor : Color.FromRgb(51, 65, 85));
        }

        private void RefreshMasterDspButton()
        {
            var cfg = AudioDspManager.MasterConfig;
            bool active = cfg.HasAnyActive;
            _btnMasterDsp.Content = cfg.CompEnabled && cfg.LimiterEnabled
                ? "🛡 COMP + LIM"
                : (cfg.LimiterEnabled ? $"🛡 LIM {cfg.LimiterCeilingDb:0.0}dB" : (cfg.CompEnabled ? "🎚 MASTER COMP" : "🛡 MASTER DSP"));
            _btnMasterDsp.Background = new SolidColorBrush(active ? Color.FromRgb(14, 116, 144) : Color.FromRgb(51, 65, 85));
        }

        private static void RefreshChannelDspButton(StripUi ui)
        {
            bool active = AudioDspManager.HasActiveChannelDsp(ui.Binding.Key, out int delayMs);
            ui.BtnDsp.Content = delayMs > 0 ? $"DSP · {delayMs}ms" : (active ? "DSP · ON" : "DSP");
            ui.BtnDsp.Background = new SolidColorBrush(active
                ? (delayMs > 0 ? Color.FromRgb(180, 83, 9) : Color.FromRgb(14, 116, 144))
                : Color.FromRgb(45, 52, 68));
        }

        private static string FormatDb(double gain)
        {
            if (gain <= 0.005) return "-∞ dB";
            double db = 20.0 * Math.Log10(gain);
            return db >= 0 ? $"+{db:0.0} dB" : $"{db:0.0} dB";
        }

        private static Grid BuildDbScale()
        {
            var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            string[] marks = { "+3", "0", "-6", "-12", "-20", "-40", "-∞" };
            for (int i = 0; i < marks.Length; i++)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                var tb = new TextBlock
                {
                    Text = marks[i],
                    FontSize = 8.5,
                    FontFamily = new FontFamily("Consolas"),
                    Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = i == 0 ? VerticalAlignment.Top : (i == marks.Length - 1 ? VerticalAlignment.Bottom : VerticalAlignment.Center),
                    Margin = new Thickness(0, 0, 3, 0)
                };
                Grid.SetRow(tb, i);
                g.Children.Add(tb);
            }
            return g;
        }

        /// <summary>
        /// High-contrast vertical segmented broadcast VU meter with peak hold.
        /// </summary>
        private sealed class VuMeterControl : FrameworkElement
        {
            private double _level; // 0..100
            private double _peakHold;
            private long _peakHoldTick;

            private static readonly SolidColorBrush BgBrush = new(Color.FromRgb(12, 16, 24));
            private static readonly SolidColorBrush OffBrush = new(Color.FromRgb(28, 35, 50));
            private static readonly SolidColorBrush GreenBrush = new(Color.FromRgb(34, 197, 94));
            private static readonly SolidColorBrush YellowBrush = new(Color.FromRgb(250, 204, 21));
            private static readonly SolidColorBrush RedBrush = new(Color.FromRgb(239, 68, 68));
            private static readonly SolidColorBrush HoldBrush = new(Color.FromRgb(248, 250, 252));

            public void SetLevel(double pct)
            {
                double clamped = Math.Clamp(pct, 0.0, 100.0);
                // Smooth ballistic falloff
                _level = clamped >= _level ? clamped : Math.Max(clamped, _level - 4.5);

                long now = Environment.TickCount64;
                if (_level >= _peakHold)
                {
                    _peakHold = _level;
                    _peakHoldTick = now;
                }
                else if (now - _peakHoldTick > 1100)
                {
                    _peakHold = Math.Max(_level, _peakHold - 2.2);
                }
                InvalidateVisual();
            }

            public void ResetPeakHold()
            {
                _peakHold = _level;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext dc)
            {
                double w = ActualWidth;
                double h = ActualHeight;
                if (w <= 1 || h <= 4) return;

                dc.DrawRectangle(BgBrush, null, new Rect(0, 0, w, h));

                const int segs = 28;
                double gap = 1.5;
                double segH = (h - gap * (segs + 1)) / segs;
                if (segH < 1.5) return;

                int litCount = (int)Math.Round((_level / 100.0) * segs);
                int holdIdx = (int)Math.Round((_peakHold / 100.0) * segs) - 1;

                for (int i = 0; i < segs; i++)
                {
                    double y = h - gap - (i + 1) * segH - i * gap;
                    Brush b;
                    if (i < litCount)
                    {
                        double frac = (i + 1) / (double)segs;
                        b = frac > 0.88 ? RedBrush : (frac > 0.68 ? YellowBrush : GreenBrush);
                    }
                    else if (i == holdIdx && _peakHold > 2.0)
                    {
                        b = HoldBrush;
                    }
                    else
                    {
                        b = OffBrush;
                    }
                    dc.DrawRectangle(b, null, new Rect(1, y, Math.Max(1, w - 2), segH));
                }
            }
        }
    }
}
