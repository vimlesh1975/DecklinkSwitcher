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
        public const string DefaultScript = @"The National Sports Awards, presented by the Union Ministry of Sports, were distributed by President Ram Nath Kovind at Rashtrapati Bhavan. Cricketer Virat Kohli and weightlifter Mirabai Chanu were honored with the Rajiv Gandhi Khel Ratna Award.

Satyadev Prasad (archery), Bharatkumar Chhetri (hockey), Boby Aloysius (athletics), and Dattatray Chougule (wrestling) were honored with the Dhyan Chand Award.

A total of eight coaches received the Dronacharya Award, while 20 sportspersons were recipients of the Arjuna Award. Asian Games medalists shooter Rahi Sarnobat, athletes Neeraj Chopra and Hima Das, along with cricketer Smriti Mandhana and tennis player Rohan Bopanna, were honored with the Arjuna Award. Six women naval officers who circumnavigated the globe aboard the vessel INSV Tarini were also felicitated by the President on this occasion. Union Sports Minister Rajyavardhan Singh Rathore and several other dignitaries attended the award ceremony.

PM-Bhopal/OT
Prime Minister Narendra Modi has asserted that vote-bank politics is hollowing out the country like termites, and the BJP's objective is to save the nation from the damage caused by it. He was speaking yesterday at the 'Mahakumbh' program of BJP workers in Bhopal, Madhya Pradesh. On this occasion, the Prime Minister strongly criticized the Congress, stating that the Congress culture has caused immense harm to the country. He said that while the BJP focuses on increasing cooperation with states and strengthening the federal structure, the Congress discriminates against states. Responding to the false propaganda spread by the Congress, the PM took a jibe, saying that the more mud they sling, the stronger the lotus will bloom. He also alleged that besides forming alliances with various parties in the country, the Congress is now seeking help from foreign countries as well.

Trump-India/OTR
US President Donald Trump has praised India, stating that it is a largely free society that has succeeded in lifting millions of people out of poverty into the middle class. He was speaking yesterday at the 73rd session of the United Nations General Assembly. During his address, Trump strongly criticized Iran and defended his decision to withdraw from the Iran nuclear deal. He also alleged that Iran is spreading chaos in the Middle East.

Himachal IIT Students Rescue/OT
Around 50 students from IIT Roorkee, who were stranded due to heavy snowfall in the mountainous region of Lahaul in Himachal Pradesh, have been rescued by Air Force helicopters. These students had gone to the area for trekking. All of them have been shifted to an Army relief camp. There are reports that around 500 people, including some foreign tourists, are stranded in Lahaul. However, Air Force officials informed that all of them are safe and efforts are underway to bring them back with the help of Air Force helicopters.

Supreme Court Hearing/OT
The Supreme Court is set to hear several important cases today. The court is likely to deliver its verdict on petitions challenging the constitutional validity of the Aadhaar card. The petitioners have claimed that the Aadhaar card violates their right to privacy. Earlier, on May 10, the court had reserved its judgment on this matter. Whether Aadhaar is mandatory for bank accounts, government schemes, and mobile operators will become clear after the court's decision. The Supreme Court will also deliver its verdict regarding reservation in promotions.

Rafale-Javadekar/File
Union Minister Prakash Javadekar has stated that to further strengthen the Indian Air Force, the current BJP government is firm on the Rafale aircraft purchase deal and will complete the transaction. He was speaking at a press conference in Mumbai yesterday. Javadekar termed the allegations and behavior of Congress President Rahul Gandhi regarding this deal as shameful. Questioning the language used by Rahul Gandhi against the Prime Minister, he asked what words could describe such conduct, stating that Gandhi's language does not fit within the bounds of decency. Javadekar alleged that in the Rafale deal, the Congress wanted to bring in Sanjay Bhandari, a close associate of Robert Vadra, and that is why they stalled the deal in 2012.";

        private static readonly object _lock = new object();
        private static string _scriptText = DefaultScript;
        private static double _speedPx = 65.0;
        private static double _fontSizePx = 52.0;
        private static bool _mirrorH = false;
        private static string _textAlignment = "Center";
        private static bool _isPlaying = false;
        private static bool _showOnPgm = false;
        private static long _resetSeq = 0;
        public static Action? OnPgmStateChanged;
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

        public static string TextAlignment
        {
            get { lock (_lock) return _textAlignment; }
            set
            {
                lock (_lock)
                {
                    _textAlignment = string.IsNullOrWhiteSpace(value) ? "Center" : value;
                    _pgmDirty = true;
                }
            }
        }

        public static bool IsPlaying
        {
            get { lock (_lock) return _isPlaying; }
            set { lock (_lock) { _isPlaying = value; _pgmLastTick = Stopwatch.GetTimestamp(); } }
        }

        public static bool ShowOnPgm
        {
            get { lock (_lock) return _showOnPgm; }
            set
            {
                lock (_lock) { _showOnPgm = value; if (value) _pgmDirty = true; _pgmLastTick = Stopwatch.GetTimestamp(); }
                OnPgmStateChanged?.Invoke();
            }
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
                    _pgmRoll = CreditsRollRenderer.Render(_scriptText, _fontSizePx, 85.0, "#0F172A", "#FFFFFF", _textAlignment, "Segoe UI", false);
                }
                long now = Stopwatch.GetTimestamp();
                double dt = Math.Clamp((now - _pgmLastTick) / (double)Stopwatch.Frequency, 0.0, 0.25);
                _pgmLastTick = now;
                if (_isPlaying && _pgmRoll != null)
                {
                    int span = Math.Max(1, _pgmRoll.Height + 120);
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
                    align = _textAlignment,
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

            bar.Children.Add(new TextBlock { Text = "Align:", Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 4) });
            var cmbAlign = new ComboBox { Width = 80, Height = 28, Margin = new Thickness(0, 0, 4, 4) };
            cmbAlign.Items.Add("Left");
            cmbAlign.Items.Add("Center");
            cmbAlign.Items.Add("Right");
            cmbAlign.SelectedItem = TeleprompterState.TextAlignment;
            if (cmbAlign.SelectedIndex < 0) cmbAlign.SelectedIndex = 1;
            cmbAlign.SelectionChanged += (_, __) =>
            {
                TeleprompterState.TextAlignment = cmbAlign.SelectedItem?.ToString() ?? "Center";
                _onSave();
            };
            bar.Children.Add(cmbAlign);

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

