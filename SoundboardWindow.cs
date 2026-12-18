using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace DecklinkSwitcher
{
    public sealed class SoundboardWindow : Window
    {
        private readonly SoundboardEngine _engine;
        private readonly Action _onSave;
        private readonly Button[] _padButtons = new Button[SoundboardEngine.PadCount];
        private readonly TextBlock _txtDuckMeter;
        private readonly DispatcherTimer _uiTimer;

        public SoundboardWindow(SoundboardEngine engine, Action onSave)
        {
            _engine = engine;
            _onSave = onSave;

            Title = "Soundboard & Auto-Ducking";
            Width = 720;
            Height = 490;
            MinWidth = 560;
            MinHeight = 400;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(18, 22, 32));
            Foreground = Brushes.White;

            var root = new Grid { Margin = new Thickness(12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Top Auto-Ducking bar
            var duckBar = new Border
            {
                Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(26, 32, 48)),
                BorderBrush = new System.Windows.Media.SolidColorBrush(Color.FromRgb(71, 85, 105)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var duckPanel = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };

            var chkDuck = new CheckBox
            {
                Content = "Auto-Duck Music/System Audio",
                IsChecked = _engine.AutoDuckEnabled,
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            chkDuck.Checked += (_, __) => { _engine.AutoDuckEnabled = true; _onSave(); };
            chkDuck.Unchecked += (_, __) => { _engine.AutoDuckEnabled = false; _onSave(); };
            duckPanel.Children.Add(chkDuck);

            var chkMic = new CheckBox
            {
                Content = "On Mic",
                IsChecked = _engine.DuckOnMic,
                Foreground = Brushes.LightGray,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            chkMic.Checked += (_, __) => { _engine.DuckOnMic = true; _onSave(); };
            chkMic.Unchecked += (_, __) => { _engine.DuckOnMic = false; _onSave(); };
            duckPanel.Children.Add(chkMic);

            var chkPad = new CheckBox
            {
                Content = "On Pad",
                IsChecked = _engine.DuckOnPad,
                Foreground = Brushes.LightGray,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            chkPad.Checked += (_, __) => { _engine.DuckOnPad = true; _onSave(); };
            chkPad.Unchecked += (_, __) => { _engine.DuckOnPad = false; _onSave(); };
            duckPanel.Children.Add(chkPad);

            duckPanel.Children.Add(new TextBlock { Text = "Duck Level:", Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            var sldDuck = new Slider { Minimum = 10, Maximum = 75, Value = _engine.DuckTargetLevel * 100.0, Width = 110, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            sldDuck.ValueChanged += (_, __) => { _engine.DuckTargetLevel = (float)(sldDuck.Value / 100.0); _onSave(); };
            duckPanel.Children.Add(sldDuck);

            _txtDuckMeter = new TextBlock { Text = "Music: 100%", Foreground = new System.Windows.Media.SolidColorBrush(Color.FromRgb(74, 222, 128)), FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
            duckPanel.Children.Add(_txtDuckMeter);

            duckBar.Child = duckPanel;
            Grid.SetRow(duckBar, 0);
            root.Children.Add(duckBar);

            // 4x3 Pad Grid
            var grid = new System.Windows.Controls.Primitives.UniformGrid { Rows = 3, Columns = 4 };
            for (int i = 0; i < SoundboardEngine.PadCount; i++)
            {
                int idx = i;
                var btn = new Button
                {
                    Margin = new Thickness(4),
                    Foreground = Brushes.White,
                    FontSize = 13,
                    FontWeight = FontWeights.Bold,
                    Cursor = Cursors.Hand,
                    BorderThickness = new Thickness(2)
                };
                btn.Click += (_, __) =>
                {
                    if (!_engine.HasPadAudio(idx))
                    {
                        EditPad(idx);
                    }
                    else
                    {
                        _engine.TriggerPad(idx);
                        RefreshPads();
                    }
                };
                btn.MouseRightButtonUp += (_, __) => EditPad(idx);
                _padButtons[idx] = btn;
                grid.Children.Add(btn);
            }
            Grid.SetRow(grid, 1);
            root.Children.Add(grid);

            // Bottom bar
            var bot = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            var btnStopAll = new Button
            {
                Content = "■ STOP ALL PADS",
                Height = 32,
                Padding = new Thickness(14, 0, 14, 0),
                Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(185, 28, 28)),
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                Cursor = Cursors.Hand
            };
            btnStopAll.Click += (_, __) => { _engine.StopAll(); RefreshPads(); };
            DockPanel.SetDock(btnStopAll, Dock.Right);
            bot.Children.Add(btnStopAll);

            bot.Children.Add(new TextBlock
            {
                Text = "Left-click a pad to Play/Toggle. Right-click any pad to Load Audio / Rename / Toggle Loop.",
                Foreground = Brushes.Gray,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11.5
            });
            Grid.SetRow(bot, 2);
            root.Children.Add(bot);

            Content = root;
            RefreshPads();

            _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _uiTimer.Tick += (_, __) =>
            {
                int pct = (int)Math.Round(_engine.CurrentDuckGain * 100.0);
                _txtDuckMeter.Text = pct < 98 ? $"Music: {pct}% (DUCKING)" : "Music: 100%";
                _txtDuckMeter.Foreground = new System.Windows.Media.SolidColorBrush(
                    pct < 98 ? Color.FromRgb(250, 204, 21) : Color.FromRgb(74, 222, 128));
                RefreshPads();
            };
            _uiTimer.Start();
            Closed += (_, __) => _uiTimer.Stop();
        }

        private void RefreshPads()
        {
            for (int i = 0; i < SoundboardEngine.PadCount; i++)
            {
                var cfg = _engine.GetPadConfig(i);
                bool hasAudio = _engine.HasPadAudio(i);
                bool playing = _engine.IsPadPlaying(i);

                string status = !hasAudio ? "(Empty — Click to Load)" : (playing ? (cfg.Loop ? "▶ LOOPING" : "▶ PLAYING") : (cfg.Loop ? "↻ Loop Ready" : "Ready"));
                _padButtons[i].Content = $"{cfg.Name}\n{status}";
                Color col;
                try { col = (Color)ColorConverter.ConvertFromString(cfg.ColorHex); }
                catch { col = Color.FromRgb(37, 99, 235); }
                if (!hasAudio) col = Color.FromRgb(45, 55, 72);

                _padButtons[i].Background = new System.Windows.Media.SolidColorBrush(col);
                _padButtons[i].BorderBrush = playing ? Brushes.LimeGreen : new System.Windows.Media.SolidColorBrush(Color.FromRgb(100, 116, 139));
            }
        }

        private void EditPad(int idx)
        {
            var cfg = _engine.GetPadConfig(idx);
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = $"Select Audio File for {cfg.Name}",
                Filter = "Audio Files (*.wav;*.mp3;*.aac;*.m4a;*.wma)|*.wav;*.mp3;*.aac;*.m4a;*.wma|All Files (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true)
            {
                cfg.FilePath = dlg.FileName;
                if (cfg.Name.StartsWith("Pad ", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(cfg.Name))
                    cfg.Name = Path.GetFileNameWithoutExtension(dlg.FileName);
                var res = MessageBox.Show($"Loop \"{cfg.Name}\" continuously (e.g. music bed)?\n\nYes = Loop, No = One-Shot", "Pad Playback Mode", MessageBoxButton.YesNo, MessageBoxImage.Question);
                cfg.Loop = (res == MessageBoxResult.Yes);
                _engine.SetPadConfig(idx, cfg);
                _onSave();
                RefreshPads();
            }
        }
    }
}

