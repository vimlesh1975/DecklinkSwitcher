using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;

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
        private static double _widthPercent = 85.0;
        private static double _opacityPercent = 90.0;
        private static string _bgColorHex = "#0F172A";
        private static string _textColorHex = "#FFFFFF";
        private static string _fontFamily = "Segoe UI";
        private static bool _transparentBg = false;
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

        public static double WidthPercent
        {
            get { lock (_lock) return _widthPercent; }
            set { lock (_lock) { _widthPercent = Math.Clamp(value, 40.0, 100.0); _pgmDirty = true; } }
        }

        public static double OpacityPercent
        {
            get { lock (_lock) return _opacityPercent; }
            set { lock (_lock) _opacityPercent = Math.Clamp(value, 20.0, 100.0); }
        }

        public static string BgColorHex
        {
            get { lock (_lock) return _bgColorHex; }
            set { lock (_lock) { _bgColorHex = string.IsNullOrWhiteSpace(value) ? "#0F172A" : value.Trim(); _pgmDirty = true; } }
        }

        public static string TextColorHex
        {
            get { lock (_lock) return _textColorHex; }
            set { lock (_lock) { _textColorHex = string.IsNullOrWhiteSpace(value) ? "#FFFFFF" : value.Trim(); _pgmDirty = true; } }
        }

        public static string FontFamily
        {
            get { lock (_lock) return _fontFamily; }
            set { lock (_lock) { _fontFamily = string.IsNullOrWhiteSpace(value) ? "Segoe UI" : value.Trim(); _pgmDirty = true; } }
        }

        public static bool TransparentBg
        {
            get { lock (_lock) return _transparentBg; }
            set { lock (_lock) { _transparentBg = value; _pgmDirty = true; } }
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

        public static void NudgeOffset(double deltaPx)
        {
            lock (_lock)
            {
                double maxSpan = (_pgmRoll?.Height ?? 1080) + 120;
                _pgmOffsetPx = Math.Clamp(_pgmOffsetPx + deltaPx, 0.0, Math.Max(1.0, maxSpan));
                _pgmLastTick = Stopwatch.GetTimestamp();
            }
        }

        public static void SetProgressFraction(double frac)
        {
            lock (_lock)
            {
                double maxSpan = (_pgmRoll?.Height ?? 1080) + 120;
                _pgmOffsetPx = Math.Clamp(frac, 0.0, 1.0) * Math.Max(1.0, maxSpan);
                _pgmLastTick = Stopwatch.GetTimestamp();
            }
        }

        public static double GetProgressFraction()
        {
            lock (_lock)
            {
                double maxSpan = (_pgmRoll?.Height ?? 1080) + 120;
                return Math.Clamp(_pgmOffsetPx / Math.Max(1.0, maxSpan), 0.0, 1.0);
            }
        }

        internal static (PreparedCreditsRoll? Roll, double OffsetPx) GetPgmRenderState()
        {
            lock (_lock)
            {
                if (!_showOnPgm) return (null, 0.0);
                if (_pgmDirty || _pgmRoll == null)
                {
                    _pgmDirty = false;
                    _pgmRoll = CreditsRollRenderer.Render(_scriptText, _fontSizePx, _widthPercent, _bgColorHex, _textColorHex, _textAlignment, _fontFamily, _transparentBg);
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
        private readonly Slider _sldSpeed;
        private readonly TextBlock _txtStats;

        public TeleprompterEditorWindow(Action onSave)
        {
            _onSave = onSave;

            Title = "Operator Teleprompter — Script & Broadcast Control";
            Width = 740;
            Height = 680;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(18, 22, 32));
            Foreground = Brushes.White;

            var root = new Grid { Margin = new Thickness(14) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Transport bar
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Style bar
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Script
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Sliders

            // ROW 0: Transport, File I/O & Stats
            var transportBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8), VerticalAlignment = VerticalAlignment.Center };

            _btnPlay = new Button
            {
                Content = TeleprompterState.IsPlaying ? "⏸ Pause" : "▶ Play",
                Height = 30,
                Padding = new Thickness(12, 0, 12, 0),
                Margin = new Thickness(0, 0, 6, 4),
                Background = new SolidColorBrush(TeleprompterState.IsPlaying ? Color.FromRgb(217, 119, 6) : Color.FromRgb(22, 163, 74)),
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                Cursor = Cursors.Hand
            };
            _btnPlay.Click += (_, __) => TogglePlay();
            transportBar.Children.Add(_btnPlay);

            Button MakeToolBtn(string label, Color bg, Action click, string tip = "")
            {
                var b = new Button
                {
                    Content = label,
                    Height = 30,
                    Padding = new Thickness(9, 0, 9, 0),
                    Margin = new Thickness(0, 0, 5, 4),
                    Background = new SolidColorBrush(bg),
                    Foreground = Brushes.White,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Cursor = Cursors.Hand,
                    ToolTip = string.IsNullOrEmpty(tip) ? null : tip
                };
                b.Click += (_, __) => click();
                return b;
            }

            transportBar.Children.Add(MakeToolBtn("⏮ Top", Color.FromRgb(37, 99, 235), () => TeleprompterState.TriggerResetToTop(), "Reset script to top (Ctrl+Home)"));
            transportBar.Children.Add(MakeToolBtn("⏪ -150", Color.FromRgb(51, 65, 85), () => TeleprompterState.NudgeOffset(-150), "Step back a few lines"));
            transportBar.Children.Add(MakeToolBtn("⏩ +150", Color.FromRgb(51, 65, 85), () => TeleprompterState.NudgeOffset(150), "Step forward a few lines"));

            var txtScript = new TextBox
            {
                Text = TeleprompterState.ScriptText,
                AcceptsReturn = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 14,
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 10),
                Background = new SolidColorBrush(Color.FromRgb(26, 32, 48)),
                Foreground = Brushes.White
            };

            transportBar.Children.Add(MakeToolBtn("📂 Load .txt", Color.FromRgb(30, 64, 175), () =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Load Teleprompter Script", Filter = "Text Files (*.txt)|*.txt|All Files (*.*)|*.*" };
                if (dlg.ShowDialog() == true)
                {
                    try { txtScript.Text = File.ReadAllText(dlg.FileName); } catch { }
                }
            }));
            transportBar.Children.Add(MakeToolBtn("💾 Save .txt", Color.FromRgb(51, 65, 85), () =>
            {
                var dlg = new Microsoft.Win32.SaveFileDialog { Title = "Save Teleprompter Script", Filter = "Text Files (*.txt)|*.txt", FileName = "teleprompter_script.txt" };
                if (dlg.ShowDialog() == true)
                {
                    try { File.WriteAllText(dlg.FileName, txtScript.Text ?? ""); } catch { }
                }
            }));

            _txtStats = new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253)),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 4)
            };
            transportBar.Children.Add(_txtStats);

            Grid.SetRow(transportBar, 0);
            root.Children.Add(transportBar);

            // ROW 1: PGM Toggle, Mirror, Transparent BG, Align, Font, Colors
            var styleBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8), VerticalAlignment = VerticalAlignment.Center };

            var chkPgm = new CheckBox
            {
                Content = "Show on PGM",
                IsChecked = TeleprompterState.ShowOnPgm,
                Foreground = new SolidColorBrush(Color.FromRgb(248, 113, 113)),
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 4)
            };
            chkPgm.Checked += (_, __) => { TeleprompterState.ShowOnPgm = true; };
            chkPgm.Unchecked += (_, __) => { TeleprompterState.ShowOnPgm = false; };
            styleBar.Children.Add(chkPgm);

            var chkMirror = new CheckBox
            {
                Content = "Mirror H (Glass)",
                IsChecked = TeleprompterState.MirrorHorizontal,
                Foreground = Brushes.LightGray,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 4)
            };
            chkMirror.Checked += (_, __) => { TeleprompterState.MirrorHorizontal = true; _onSave(); };
            chkMirror.Unchecked += (_, __) => { TeleprompterState.MirrorHorizontal = false; _onSave(); };
            styleBar.Children.Add(chkMirror);

            var chkTrans = new CheckBox
            {
                Content = "Transparent BG",
                IsChecked = TeleprompterState.TransparentBg,
                Foreground = Brushes.LightGray,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 4)
            };
            chkTrans.Checked += (_, __) => { TeleprompterState.TransparentBg = true; _onSave(); };
            chkTrans.Unchecked += (_, __) => { TeleprompterState.TransparentBg = false; _onSave(); };
            styleBar.Children.Add(chkTrans);

            styleBar.Children.Add(new TextBlock { Text = "Align:", Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 4) });
            var cmbAlign = new ComboBox { Width = 78, Height = 26, Margin = new Thickness(0, 0, 10, 4) };
            foreach (var a in new[] { "Left", "Center", "Right" }) cmbAlign.Items.Add(a);
            cmbAlign.SelectedItem = TeleprompterState.TextAlignment;
            if (cmbAlign.SelectedIndex < 0) cmbAlign.SelectedIndex = 1;
            cmbAlign.SelectionChanged += (_, __) => { TeleprompterState.TextAlignment = cmbAlign.SelectedItem?.ToString() ?? "Center"; _onSave(); };
            styleBar.Children.Add(cmbAlign);

            styleBar.Children.Add(new TextBlock { Text = "Font:", Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 4) });
            var cmbFont = new ComboBox { Width = 108, Height = 26, Margin = new Thickness(0, 0, 10, 4) };
            foreach (var f in new[] { "Segoe UI", "Arial", "Calibri", "Consolas", "Georgia", "Nirmala UI" }) cmbFont.Items.Add(f);
            cmbFont.SelectedItem = TeleprompterState.FontFamily;
            if (cmbFont.SelectedIndex < 0) cmbFont.SelectedIndex = 0;
            cmbFont.SelectionChanged += (_, __) => { TeleprompterState.FontFamily = cmbFont.SelectedItem?.ToString() ?? "Segoe UI"; _onSave(); };
            styleBar.Children.Add(cmbFont);

            void AddSwatches(string lbl, (string name, string hex)[] swatches, Action<string> apply)
            {
                styleBar.Children.Add(new TextBlock { Text = lbl, Foreground = Brushes.LightGray, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 4) });
                foreach (var (name, hex) in swatches)
                {
                    var sw = new Button
                    {
                        ToolTip = $"{lbl} {name} ({hex})",
                        Width = 18,
                        Height = 18,
                        Margin = new Thickness(0, 0, 3, 4),
                        Cursor = Cursors.Hand,
                        BorderBrush = Brushes.Gray,
                        BorderThickness = new Thickness(1)
                    };
                    try { sw.Background = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!; }
                    catch { sw.Background = Brushes.Black; }
                    sw.Click += (_, __) => { apply(hex); _onSave(); };
                    styleBar.Children.Add(sw);
                }
                styleBar.Children.Add(new Border { Width = 8 });
            }

            AddSwatches("Text:", new[] { ("White", "#FFFFFF"), ("Yellow", "#FACC15"), ("Green", "#4ADE80"), ("Cyan", "#38BDF8") }, h => TeleprompterState.TextColorHex = h);
            AddSwatches("BG:", new[] { ("Slate", "#0F172A"), ("Black", "#000000"), ("Navy", "#1E3A8A"), ("Chroma Green", "#00B140") }, h => TeleprompterState.BgColorHex = h);

            Grid.SetRow(styleBar, 1);
            root.Children.Add(styleBar);

            // ROW 2: Script TextBox
            txtScript.TextChanged += (_, __) =>
            {
                TeleprompterState.ScriptText = txtScript.Text;
                UpdateStats(txtScript.Text);
                _onSave();
            };
            UpdateStats(txtScript.Text);
            Grid.SetRow(txtScript, 2);
            root.Children.Add(txtScript);

            // ROW 3: Sliders & Quick Speed Presets
            var bot = new StackPanel();

            Slider AddSliderRow(string label, double min, double max, double val, string suffix, Action<double> set, Action<StackPanel>? addExtras = null)
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 5) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(135) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var lbl = new TextBlock { Text = label, Foreground = Brushes.LightGray, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
                var txtVal = new TextBlock { Text = $"{Math.Round(val)}{suffix}", Foreground = Brushes.White, FontSize = 11.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
                var s = new Slider { Minimum = min, Maximum = max, Value = val, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
                s.ValueChanged += (_, e) =>
                {
                    txtVal.Text = $"{Math.Round(e.NewValue)}{suffix}";
                    set(e.NewValue);
                    _onSave();
                };

                Grid.SetColumn(lbl, 0);
                Grid.SetColumn(s, 1);
                Grid.SetColumn(txtVal, 2);
                row.Children.Add(lbl);
                row.Children.Add(s);
                row.Children.Add(txtVal);

                if (addExtras != null)
                {
                    var extras = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    addExtras(extras);
                    Grid.SetColumn(extras, 3);
                    row.Children.Add(extras);
                }

                bot.Children.Add(row);
                return s;
            }

            _sldSpeed = AddSliderRow("Scroll Speed", 10, 260, TeleprompterState.SpeedPx, " px/s", v => TeleprompterState.SpeedPx = v, extras =>
            {
                foreach (var (lbl, sp) in new[] { ("Slow", 40.0), ("Med", 75.0), ("Fast", 130.0) })
                {
                    var pb = new Button
                    {
                        Content = lbl,
                        Height = 20,
                        Padding = new Thickness(6, 0, 6, 0),
                        Margin = new Thickness(3, 0, 0, 0),
                        FontSize = 10,
                        Background = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                        Foreground = Brushes.White,
                        Cursor = Cursors.Hand
                    };
                    pb.Click += (_, __) => { _sldSpeed.Value = sp; };
                    extras.Children.Add(pb);
                }
            });

            AddSliderRow("Font Size", 24, 110, TeleprompterState.FontSizePx, " px", v => TeleprompterState.FontSizePx = v);
            AddSliderRow("Overlay Width", 40, 100, TeleprompterState.WidthPercent, "%", v => TeleprompterState.WidthPercent = v);
            AddSliderRow("Opacity", 20, 100, TeleprompterState.OpacityPercent, "%", v => TeleprompterState.OpacityPercent = v);
            AddSliderRow("Scroll Position", 0, 100, TeleprompterState.GetProgressFraction() * 100.0, "%", v => TeleprompterState.SetProgressFraction(v / 100.0));

            bot.Children.Add(new TextBlock
            {
                Text = "Shortcuts here: F5=Play/Pause, Ctrl+↑/↓=Speed, Ctrl+Home=Top  •  Web Remote → 📜 Prompter: Space=Play/Pause, ↑/↓=Speed, Home=Top, M=Mirror.",
                Foreground = Brushes.Gray,
                FontSize = 11,
                Margin = new Thickness(0, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });

            Grid.SetRow(bot, 3);
            root.Children.Add(bot);

            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.F5) { TogglePlay(); e.Handled = true; }
                else if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key == Key.Up) { _sldSpeed.Value = Math.Min(260, _sldSpeed.Value + 10); e.Handled = true; }
                else if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key == Key.Down) { _sldSpeed.Value = Math.Max(10, _sldSpeed.Value - 10); e.Handled = true; }
                else if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key == Key.Home) { TeleprompterState.TriggerResetToTop(); e.Handled = true; }
            };

            Content = root;
        }

        private void TogglePlay()
        {
            TeleprompterState.IsPlaying = !TeleprompterState.IsPlaying;
            RefreshPlayButton();
        }

        private void UpdateStats(string? text)
        {
            int words = string.IsNullOrWhiteSpace(text)
                ? 0
                : text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Length;
            int totalSec = (int)Math.Round(words / 2.5); // ~150 wpm broadcast reading pace
            int mins = totalSec / 60;
            int secs = totalSec % 60;
            _txtStats.Text = $"{words} words • ~{mins}m {secs:D2}s";
        }

        private void RefreshPlayButton()
        {
            _btnPlay.Content = TeleprompterState.IsPlaying ? "⏸ Pause" : "▶ Play";
            _btnPlay.Background = new SolidColorBrush(
                TeleprompterState.IsPlaying ? Color.FromRgb(217, 119, 6) : Color.FromRgb(22, 163, 74));
        }
    }
}
