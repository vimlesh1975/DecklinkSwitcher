using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Dedicated editor window for the Downstream Keyer (DSK) Sports Scoreboard &amp; Game Clock overlay.
    /// </summary>
    public class ScoreboardEditorWindow : Window
    {
        private readonly MainWindow _main;
        private readonly TextBox _txtTeamA;
        private readonly TextBox _txtTeamB;
        private readonly TextBlock _txtScoreA;
        private readonly TextBlock _txtScoreB;
        private readonly Button _btnColorA;
        private readonly Button _btnColorB;
        private readonly TextBox _txtPeriod;
        private readonly TextBox _txtClockSet;
        private readonly TextBlock _txtClockLive;
        private readonly Button _btnClockStartPause;
        private readonly CheckBox _chkShowClock;
        private readonly CheckBox _chkCountDown;
        private readonly Slider _sldX;
        private readonly Slider _sldY;
        private readonly TextBlock _txtXVal;
        private readonly TextBlock _txtYVal;
        private readonly Button _btnToggle;
        private bool _isInitializing = true;

        public ScoreboardEditorWindow(MainWindow main)
        {
            _main = main;
            Title = "Scoreboard & Game Clock DSK Editor";
            Width = 650;
            Height = 560;
            MinWidth = 580;
            MinHeight = 500;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Owner = main;
            Background = new SolidColorBrush(Color.FromRgb(18, 22, 33));
            Foreground = Brushes.White;

            var root = new StackPanel { Margin = new Thickness(12) };

            // TEAMS GRID
            var teamsGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            teamsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            teamsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            teamsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            (_txtTeamA, _txtScoreA, _btnColorA) = BuildTeamCard(teamsGrid, 0, "TEAM A (HOME)", true);
            (_txtTeamB, _txtScoreB, _btnColorB) = BuildTeamCard(teamsGrid, 2, "TEAM B (AWAY)", false);
            root.Children.Add(teamsGrid);

            // QUICK TEAM ACTIONS
            var teamActions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) };
            var btnSwap = CreateSmallButton("⇄ Swap Sides", Color.FromRgb(51, 65, 85));
            btnSwap.Click += (_, __) => SwapTeams();
            var btnResetScores = CreateSmallButton("↺ Reset Scores (0–0)", Color.FromRgb(153, 27, 27));
            btnResetScores.Margin = new Thickness(8, 0, 0, 0);
            btnResetScores.Click += (_, __) =>
            {
                MainWindow.ScoreboardTeamAScore = 0;
                MainWindow.ScoreboardTeamBScore = 0;
                RefreshScoreTexts();
                _main.RefreshScoreboardOverlayContent(save: true);
            };
            teamActions.Children.Add(btnSwap);
            teamActions.Children.Add(btnResetScores);
            root.Children.Add(teamActions);

            // PERIOD & GAME CLOCK CARD
            var clockCard = CreateCard();
            clockCard.Margin = new Thickness(0, 0, 0, 10);
            var clockStack = new StackPanel();
            clockStack.Children.Add(new TextBlock { Text = "PERIOD & GAME CLOCK", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253)), Margin = new Thickness(0, 0, 0, 8) });

            var periodRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            periodRow.Children.Add(new TextBlock { Text = "Period / Half:", FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            _txtPeriod = new TextBox
            {
                Text = MainWindow.ScoreboardPeriod,
                Width = 90,
                Height = 26,
                FontSize = 12,
                Padding = new Thickness(6, 3, 6, 3),
                Background = new SolidColorBrush(Color.FromRgb(15, 20, 30)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85))
            };
            _txtPeriod.TextChanged += (_, __) =>
            {
                if (_isInitializing) return;
                MainWindow.ScoreboardPeriod = _txtPeriod.Text ?? "";
                _main.RefreshScoreboardOverlayContent(save: true);
            };
            periodRow.Children.Add(_txtPeriod);
            foreach (var p in new[] { "1ST", "2ND", "3RD", "4TH", "HT", "FT" })
            {
                var pBtn = CreateSmallButton(p, Color.FromRgb(51, 65, 85));
                pBtn.Margin = new Thickness(4, 0, 0, 0);
                pBtn.Click += (_, __) => _txtPeriod.Text = p;
                periodRow.Children.Add(pBtn);
            }
            clockStack.Children.Add(periodRow);

            var clkRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _txtClockLive = new TextBlock
            {
                Text = MainWindow.FormatScoreboardClock(MainWindow.ScoreboardClockSeconds),
                FontSize = 22,
                FontWeight = FontWeights.Black,
                Foreground = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
                Width = 86,
                VerticalAlignment = VerticalAlignment.Center
            };
            clkRow.Children.Add(_txtClockLive);

            _btnClockStartPause = CreateSmallButton(MainWindow.IsScoreboardClockRunning ? "⏸ Pause" : "▶ Start",
                MainWindow.IsScoreboardClockRunning ? Color.FromRgb(180, 83, 9) : Color.FromRgb(22, 163, 74));
            _btnClockStartPause.Width = 86;
            _btnClockStartPause.Click += (_, __) =>
            {
                _main.ToggleScoreboardClockRunning();
                RefreshClockControls();
            };
            clkRow.Children.Add(_btnClockStartPause);

            var btnClockReset = CreateSmallButton("↺ Reset", Color.FromRgb(51, 65, 85));
            btnClockReset.Margin = new Thickness(6, 0, 0, 0);
            btnClockReset.Click += (_, __) =>
            {
                _main.ResetScoreboardClock();
                RefreshClockControls();
            };
            clkRow.Children.Add(btnClockReset);

            _txtClockSet = new TextBox
            {
                Text = MainWindow.FormatScoreboardClock(MainWindow.ScoreboardClockStartSeconds),
                Width = 58,
                Height = 26,
                FontSize = 11.5,
                Margin = new Thickness(10, 0, 0, 0),
                Padding = new Thickness(4, 3, 4, 3),
                Background = new SolidColorBrush(Color.FromRgb(15, 20, 30)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                ToolTip = "MM:SS or seconds"
            };
            clkRow.Children.Add(_txtClockSet);

            var btnApplyClock = CreateSmallButton("Set", Color.FromRgb(37, 99, 235));
            btnApplyClock.Margin = new Thickness(4, 0, 0, 0);
            btnApplyClock.Click += (_, __) => ApplyClockTime();
            clkRow.Children.Add(btnApplyClock);

            _chkCountDown = new CheckBox
            {
                Content = "Count Down",
                IsChecked = MainWindow.ScoreboardClockCountDown,
                Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                FontSize = 11,
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _chkCountDown.Checked += (_, __) => { MainWindow.ScoreboardClockCountDown = true; _main.SaveCurrentSettings(); };
            _chkCountDown.Unchecked += (_, __) => { MainWindow.ScoreboardClockCountDown = false; _main.SaveCurrentSettings(); };
            clkRow.Children.Add(_chkCountDown);

            _chkShowClock = new CheckBox
            {
                Content = "Show",
                IsChecked = MainWindow.ScoreboardShowClock,
                Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                FontSize = 11,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _chkShowClock.Checked += (_, __) => { MainWindow.ScoreboardShowClock = true; _main.RefreshScoreboardOverlayContent(save: true); };
            _chkShowClock.Unchecked += (_, __) => { MainWindow.ScoreboardShowClock = false; _main.RefreshScoreboardOverlayContent(save: true); };
            clkRow.Children.Add(_chkShowClock);

            clockStack.Children.Add(clkRow);
            clockCard.Child = clockStack;
            root.Children.Add(clockCard);

            // POSITION & STYLE CARD
            var styleCard = CreateCard();
            styleCard.Margin = new Thickness(0, 0, 0, 10);
            var styleStack = new StackPanel();
            var posRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            foreach (var (lbl, x, y) in new[] { ("Top-Left", 4.0, 5.0), ("Top-Center", 50.0, 5.0), ("Top-Right", 96.0, 5.0), ("Bottom-Center", 50.0, 88.0) })
            {
                var b = CreateSmallButton(lbl, Color.FromRgb(51, 65, 85));
                b.Margin = new Thickness(0, 0, 6, 0);
                b.Click += (_, __) => SetPosition(x, y);
                posRow.Children.Add(b);
            }
            var btnBgColor = CreateColorButton("Bg Color", MainWindow.ScoreboardBgColorHex);
            btnBgColor.Margin = new Thickness(6, 0, 0, 0);
            btnBgColor.Click += (_, __) => PickColor(ref MainWindow.ScoreboardBgColorHex, btnBgColor);
            posRow.Children.Add(btnBgColor);
            var btnTextColor = CreateColorButton("Text Color", MainWindow.ScoreboardTextColorHex);
            btnTextColor.Margin = new Thickness(6, 0, 0, 0);
            btnTextColor.Click += (_, __) => PickColor(ref MainWindow.ScoreboardTextColorHex, btnTextColor);
            posRow.Children.Add(btnTextColor);
            styleStack.Children.Add(posRow);
            (_sldX, _txtXVal) = AddSliderRow(styleStack, "Pos X:", 0, 100, MainWindow.ScoreboardXPercent, v => $"{v:0}%", v => { MainWindow.ScoreboardXPercent = v; _main.RefreshScoreboardOverlayContent(save: true); });
            (_sldY, _txtYVal) = AddSliderRow(styleStack, "Pos Y:", 0, 100, MainWindow.ScoreboardYPercent, v => $"{v:0}%", v => { MainWindow.ScoreboardYPercent = v; _main.RefreshScoreboardOverlayContent(save: true); });
            AddSliderRow(styleStack, "Scale:", 60, 150, MainWindow.ScoreboardScalePercent, v => $"{v:0}%", v => { MainWindow.ScoreboardScalePercent = v; _main.RefreshScoreboardOverlayContent(save: true); });
            AddSliderRow(styleStack, "Opacity:", 20, 100, MainWindow.ScoreboardOpacityPercent, v => $"{v:0}%", v => { MainWindow.ScoreboardOpacityPercent = v; _main.RefreshScoreboardOverlayContent(save: true); });
            styleCard.Child = styleStack;
            root.Children.Add(styleCard);

            // BOTTOM BAR
            var bottomBar = new Grid();
            bottomBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottomBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _btnToggle = new Button
            {
                Width = 180,
                Height = 32,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            _btnToggle.Click += (_, __) =>
            {
                _main.SetScoreboardOverlayActiveState(!MainWindow.IsScoreboardOverlayEnabled);
                _main.SaveCurrentSettings();
            };
            var btnClose = CreateSmallButton("Close", Color.FromRgb(51, 65, 85));
            btnClose.Width = 90;
            btnClose.Height = 32;
            btnClose.Click += (_, __) => Close();
            Grid.SetColumn(_btnToggle, 0);
            Grid.SetColumn(btnClose, 1);
            bottomBar.Children.Add(_btnToggle);
            bottomBar.Children.Add(btnClose);
            root.Children.Add(bottomBar);

            Content = root;
            _isInitializing = false;
            RefreshToggleButton();
        }

        private (TextBox, TextBlock, Button) BuildTeamCard(Grid parent, int col, string header, bool isTeamA)
        {
            var card = CreateCard();
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = header, FontSize = 11, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253)), Margin = new Thickness(0, 0, 0, 6) });

            var nameRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var txtName = new TextBox
            {
                Text = isTeamA ? MainWindow.ScoreboardTeamAName : MainWindow.ScoreboardTeamBName,
                Height = 26,
                FontSize = 12,
                Padding = new Thickness(6, 3, 6, 3),
                Background = new SolidColorBrush(Color.FromRgb(15, 20, 30)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85))
            };
            txtName.TextChanged += (_, __) =>
            {
                if (_isInitializing) return;
                if (isTeamA) MainWindow.ScoreboardTeamAName = txtName.Text ?? "";
                else MainWindow.ScoreboardTeamBName = txtName.Text ?? "";
                _main.RefreshScoreboardOverlayContent(save: true);
            };
            var btnColor = CreateColorButton("Color", isTeamA ? MainWindow.ScoreboardTeamAColorHex : MainWindow.ScoreboardTeamBColorHex);
            btnColor.Click += (_, __) =>
            {
                if (isTeamA) PickColor(ref MainWindow.ScoreboardTeamAColorHex, btnColor);
                else PickColor(ref MainWindow.ScoreboardTeamBColorHex, btnColor);
            };
            Grid.SetColumn(txtName, 0);
            Grid.SetColumn(btnColor, 2);
            nameRow.Children.Add(txtName);
            nameRow.Children.Add(btnColor);
            sp.Children.Add(nameRow);

            var txtScore = new TextBlock
            {
                Text = (isTeamA ? MainWindow.ScoreboardTeamAScore : MainWindow.ScoreboardTeamBScore).ToString(),
                FontSize = 30,
                FontWeight = FontWeights.Black,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 6)
            };
            sp.Children.Add(txtScore);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (int delta in new[] { -1, 1, 2, 3 })
            {
                var b = CreateSmallButton(delta > 0 ? $"+{delta}" : delta.ToString(), delta > 0 ? Color.FromRgb(37, 99, 235) : Color.FromRgb(100, 116, 139));
                b.Width = 44;
                b.Margin = new Thickness(2, 0, 2, 0);
                b.Click += (_, __) =>
                {
                    if (isTeamA) MainWindow.ScoreboardTeamAScore = Math.Max(0, MainWindow.ScoreboardTeamAScore + delta);
                    else MainWindow.ScoreboardTeamBScore = Math.Max(0, MainWindow.ScoreboardTeamBScore + delta);
                    RefreshScoreTexts();
                    _main.RefreshScoreboardOverlayContent(save: true);
                };
                btnRow.Children.Add(b);
            }
            sp.Children.Add(btnRow);

            card.Child = sp;
            Grid.SetColumn(card, col);
            parent.Children.Add(card);
            return (txtName, txtScore, btnColor);
        }

        private void SwapTeams()
        {
            (MainWindow.ScoreboardTeamAName, MainWindow.ScoreboardTeamBName) = (MainWindow.ScoreboardTeamBName, MainWindow.ScoreboardTeamAName);
            (MainWindow.ScoreboardTeamAColorHex, MainWindow.ScoreboardTeamBColorHex) = (MainWindow.ScoreboardTeamBColorHex, MainWindow.ScoreboardTeamAColorHex);
            (MainWindow.ScoreboardTeamAScore, MainWindow.ScoreboardTeamBScore) = (MainWindow.ScoreboardTeamBScore, MainWindow.ScoreboardTeamAScore);

            _isInitializing = true;
            _txtTeamA.Text = MainWindow.ScoreboardTeamAName;
            _txtTeamB.Text = MainWindow.ScoreboardTeamBName;
            ApplyButtonColor(_btnColorA, MainWindow.ScoreboardTeamAColorHex);
            ApplyButtonColor(_btnColorB, MainWindow.ScoreboardTeamBColorHex);
            _isInitializing = false;
            RefreshScoreTexts();
            _main.RefreshScoreboardOverlayContent(save: true);
        }

        private void ApplyClockTime()
        {
            string raw = (_txtClockSet.Text ?? "").Trim();
            int secs = MainWindow.ScoreboardClockStartSeconds;
            if (raw.Contains(':'))
            {
                var parts = raw.Split(':');
                if (parts.Length == 2 && int.TryParse(parts[0], out int m) && int.TryParse(parts[1], out int s))
                    secs = Math.Clamp(m * 60 + s, 0, 35999);
            }
            else if (int.TryParse(raw, out int total))
            {
                secs = Math.Clamp(total, 0, 35999);
            }
            MainWindow.ScoreboardClockStartSeconds = secs;
            MainWindow.ScoreboardClockSeconds = secs;
            RefreshClockControls();
            _main.RefreshScoreboardOverlayContent(save: true);
        }

        public void RefreshClockControls()
        {
            _txtClockLive.Text = MainWindow.FormatScoreboardClock(MainWindow.ScoreboardClockSeconds);
            bool run = MainWindow.IsScoreboardClockRunning;
            _btnClockStartPause.Content = run ? "⏸ Pause" : "▶ Start";
            _btnClockStartPause.Background = new SolidColorBrush(run ? Color.FromRgb(180, 83, 9) : Color.FromRgb(22, 163, 74));
        }

        private void RefreshScoreTexts()
        {
            _txtScoreA.Text = MainWindow.ScoreboardTeamAScore.ToString();
            _txtScoreB.Text = MainWindow.ScoreboardTeamBScore.ToString();
        }

        private void SetPosition(double x, double y)
        {
            _isInitializing = true;
            _sldX.Value = x;
            _sldY.Value = y;
            _txtXVal.Text = $"{x:0}%";
            _txtYVal.Text = $"{y:0}%";
            _isInitializing = false;
            MainWindow.ScoreboardXPercent = x;
            MainWindow.ScoreboardYPercent = y;
            _main.RefreshScoreboardOverlayContent(save: true);
        }

        private void PickColor(ref string hexTarget, Button btn)
        {
            using var dlg = new System.Windows.Forms.ColorDialog();
            try
            {
                var c = (Color)ColorConverter.ConvertFromString(hexTarget);
                dlg.Color = System.Drawing.Color.FromArgb(c.A, c.R, c.G, c.B);
            }
            catch { }
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                hexTarget = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
                ApplyButtonColor(btn, hexTarget);
                _main.RefreshScoreboardOverlayContent(save: true);
            }
        }

        private static void ApplyButtonColor(Button btn, string hex)
        {
            Color c = Color.FromRgb(37, 99, 235);
            try { c = (Color)ColorConverter.ConvertFromString(hex); } catch { }
            double lum = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
            btn.Background = new SolidColorBrush(c);
            btn.Foreground = lum > 150 ? Brushes.Black : Brushes.White;
        }

        public void RefreshToggleButton()
        {
            bool on = MainWindow.IsScoreboardOverlayEnabled;
            _btnToggle.Content = on ? "SCOREBOARD: ON" : "SCOREBOARD: OFF";
            _btnToggle.Background = new SolidColorBrush(on ? Color.FromRgb(46, 125, 50) : Color.FromRgb(66, 66, 66));
        }

        private static Border CreateCard() => new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(27, 34, 50)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(47, 58, 82)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10)
        };

        private static Button CreateSmallButton(string text, Color bg) => new Button
        {
            Content = text,
            Height = 26,
            Padding = new Thickness(10, 2, 10, 2),
            Background = new SolidColorBrush(bg),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Cursor = System.Windows.Input.Cursors.Hand
        };

        private static Button CreateColorButton(string label, string hex)
        {
            var btn = new Button
            {
                Content = label,
                Height = 26,
                Padding = new Thickness(10, 2, 10, 2),
                BorderBrush = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
                BorderThickness = new Thickness(1),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            ApplyButtonColor(btn, hex);
            return btn;
        }

        private (Slider, TextBlock) AddSliderRow(StackPanel parent, string label, double min, double max, double val, Func<double, string> fmt, Action<double> onChanged)
        {
            var g = new Grid { Margin = new Thickness(0, 2, 0, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });

            var lbl = new TextBlock { Text = label, FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)), VerticalAlignment = VerticalAlignment.Center };
            var txt = new TextBlock { Text = fmt(val), FontSize = 11, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            var sld = new Slider { Minimum = min, Maximum = max, Value = val, VerticalAlignment = VerticalAlignment.Center };
            sld.ValueChanged += (_, __) =>
            {
                txt.Text = fmt(sld.Value);
                if (!_isInitializing) onChanged(sld.Value);
            };
            Grid.SetColumn(lbl, 0);
            Grid.SetColumn(sld, 1);
            Grid.SetColumn(txt, 2);
            g.Children.Add(lbl);
            g.Children.Add(sld);
            g.Children.Add(txt);
            parent.Children.Add(g);
            return (sld, txt);
        }
    }
}

