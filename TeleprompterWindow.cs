using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace DecklinkSwitcher
{
    internal static class TeleprompterState
    {
        public const string DefaultScript =
            "WELCOME TO THE LIVE BROADCAST.\n\n" +
            "Today we are covering all the latest updates live from our studio.\n\n" +
            "[CUE: ROLL VT / STINGER]\n\n" +
            "Let's welcome our guests and begin the discussion.\n\n" +
            "Stay tuned — we will be right back after this short break.";

        private static readonly object _lock = new object();
        private static string _scriptText = DefaultScript;
        private static double _speedPx = 65.0;
        private static double _fontSizePx = 52.0;
        private static bool _mirrorH = false;
        private static bool _isPlaying = false;
        private static bool _showOnPgm = false;
        private static long _resetSeq = 0;
        private static PreparedCreditsRoll? _pgmRoll;
        private static bool _pgmDirty = true;
        private static double _pgmOffsetPx = 0.0;
        private static long _pgmLastTick = Stopwatch.GetTimestamp();

        public static string ScriptText
        {
            get { lock (_lock) return _scriptText; }
            set { lock (_lock) { _scriptText = value ?? ""; _pgmDirty = true; } }
        }

        public static double SpeedPx
        {
            get { lock (_lock) return _speedPx; }
            set { lock (_lock) _speedPx = Math.Clamp(value, 10.0, 300.0); }
        }

        public static double FontSizePx
        {
            get { lock (_lock) return _fontSizePx; }
            set { lock (_lock) { _fontSizePx = Math.Clamp(value, 20.0, 120.0); _pgmDirty = true; } }
        }

        public static bool MirrorHorizontal
        {
            get { lock (_lock) return _mirrorH; }
            set { lock (_lock) _mirrorH = value; }
        }

        public static bool IsPlaying
        {
            get { lock (_lock) return _isPlaying; }
            set { lock (_lock) { _isPlaying = value; _pgmLastTick = Stopwatch.GetTimestamp(); } }
        }

        public static bool ShowOnPgm
        {
            get { lock (_lock) return _showOnPgm; }
            set { lock (_lock) { _showOnPgm = value; if (value) _pgmDirty = true; _pgmLastTick = Stopwatch.GetTimestamp(); } }
        }

        public static long ResetSeq => Interlocked.Read(ref _resetSeq);

        public static void TriggerResetToTop()
        {
            lock (_lock) { _pgmOffsetPx = 0.0; _pgmLastTick = Stopwatch.GetTimestamp(); }
            Interlocked.Increment(ref _resetSeq);
        }

        internal static (PreparedCreditsRoll? Roll, double OffsetPx) GetPgmRenderState()
        {
            lock (_lock)
            {
                if (!_showOnPgm) return (null, 0.0);
                if (_pgmDirty || _pgmRoll == null)
                {
                    _pgmDirty = false;
                    _pgmRoll = CreditsRollRenderer.Render(_scriptText, _fontSizePx, 85.0, "#0F172A", "#FFFFFF", "Center", "Segoe UI", false);
                }
                long now = Stopwatch.GetTimestamp();
                double dt = Math.Clamp((now - _pgmLastTick) / (double)Stopwatch.Frequency, 0.0, 0.25);
                _pgmLastTick = now;
                if (_isPlaying && _pgmRoll != null)
                {
                    int span = 1080 + _pgmRoll.Height;
                    _pgmOffsetPx = (_pgmOffsetPx + _speedPx * dt) % span;
                }
                return (_pgmRoll, _pgmOffsetPx);
            }
        }

        public static string ToJson()
        {
            lock (_lock)
            {
                var obj = new
                {
                    script = _scriptText,
                    speed = _speedPx,
                    fontSize = _fontSizePx,
                    mirror = _mirrorH,
                    playing = _isPlaying,
                    showOnPgm = _showOnPgm,
                    resetSeq = Interlocked.Read(ref _resetSeq)
                };
                return System.Text.Json.JsonSerializer.Serialize(obj);
            }
        }
    }

    public sealed class TeleprompterEditorWindow : Window
    {
        private readonly Action _onSave;
        private readonly Button _btnPlay;

        public TeleprompterEditorWindow(Action onSave)
        {
            _onSave = onSave;

            Title = "Operator Teleprompter — Script & Remote Control";
            Width = 620;
            Height = 560;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(18, 22, 32));
            Foreground = Brushes.White;

            var root = new Grid { Margin = new Thickness(14) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 10), VerticalAlignment = VerticalAlignment.Center };

            _btnPlay = new Button
            {
                Content = TeleprompterState.IsPlaying ? "⏸ Pause" : "▶ Play",
                Height = 30,
                Padding = new Thickness(12, 0, 12, 0),
                Margin = new Thickness(0, 0, 6, 4),
                Background = new System.Windows.Media.SolidColorBrush(TeleprompterState.IsPlaying ? Color.FromRgb(217, 119, 6) : Color.FromRgb(22, 163, 74)),
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                Cursor = Cursors.Hand
            };
            _btnPlay.Click += (_, __) =>
            {
                TeleprompterState.IsPlaying = !TeleprompterState.IsPlaying;
                RefreshPlayButton();
            };
            bar.Children.Add(_btnPlay);

            var btnTop = new Button
            {
                Content = "⏮ Top",
                Height = 30,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 8, 4),
                Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(37, 99, 235)),
                Foreground = Brushes.White,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand
            };
            btnTop.Click += (_, __) => TeleprompterState.TriggerResetToTop();
            bar.Children.Add(btnTop);

            var chkMirror = new CheckBox
            {
                Content = "Mirror H (Glass Prompter)",
                IsChecked = TeleprompterState.MirrorHorizontal,
                Foreground = Brushes.LightGray,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 4)
            };
            chkMirror.Checked += (_, __) => { TeleprompterState.MirrorHorizontal = true; _onSave(); };
            chkMirror.Unchecked += (_, __) => { TeleprompterState.MirrorHorizontal = false; _onSave(); };
            bar.Children.Add(chkMirror);

            var chkPgm = new CheckBox
            {
                Content = "Show on PGM",
                IsChecked = TeleprompterState.ShowOnPgm,
                Foreground = new System.Windows.Media.SolidColorBrush(Color.FromRgb(248, 113, 113)),
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 4)
            };
            chkPgm.Checked += (_, __) => { TeleprompterState.ShowOnPgm = true; };
            chkPgm.Unchecked += (_, __) => { TeleprompterState.ShowOnPgm = false; };
            bar.Children.Add(chkPgm);

            Grid.SetRow(bar, 0);
            root.Children.Add(bar);

            var txtScript = new TextBox
            {
                Text = TeleprompterState.ScriptText,
                AcceptsReturn = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 14,
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 10),
                Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(26, 32, 48)),
                Foreground = Brushes.White
            };
            txtScript.TextChanged += (_, __) =>
            {
                TeleprompterState.ScriptText = txtScript.Text;
                _onSave();
            };
            Grid.SetRow(txtScript, 1);
            root.Children.Add(txtScript);

            var bot = new StackPanel();
            void AddSlider(string label, double min, double max, double val, Action<double> set)
            {
                bot.Children.Add(new TextBlock { Text = label, Foreground = Brushes.LightGray, Margin = new Thickness(0, 0, 0, 2) });
                var s = new Slider { Minimum = min, Maximum = max, Value = val, Margin = new Thickness(0, 0, 0, 8) };
                s.ValueChanged += (_, __) => { set(s.Value); _onSave(); };
                bot.Children.Add(s);
            }

            AddSlider("Scroll Speed (px/sec)", 10, 260, TeleprompterState.SpeedPx, v => TeleprompterState.SpeedPx = v);
            AddSlider("Font Size (px)", 24, 110, TeleprompterState.FontSizePx, v => TeleprompterState.FontSizePx = v);

            bot.Children.Add(new TextBlock
            {
                Text = "Open Web Remote on any tablet/phone → 📜 Prompter tab. Keyboard/Foot Pedal: Space=Play/Pause, ↑/↓=Speed, Home=Top, M=Mirror.",
                Foreground = Brushes.Gray,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap
            });

            Grid.SetRow(bot, 2);
            root.Children.Add(bot);

            Content = root;
        }

        private void RefreshPlayButton()
        {
            _btnPlay.Content = TeleprompterState.IsPlaying ? "⏸ Pause" : "▶ Play";
            _btnPlay.Background = new System.Windows.Media.SolidColorBrush(
                TeleprompterState.IsPlaying ? Color.FromRgb(217, 119, 6) : Color.FromRgb(22, 163, 74));
        }
    }
}

