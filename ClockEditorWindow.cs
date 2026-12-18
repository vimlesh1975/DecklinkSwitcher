using System;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Dedicated editor window for the cycling Time / Date / Day broadcast overlay.
    /// </summary>
    public class ClockEditorWindow : Window
    {
        public sealed class ClockSlotRow
        {
            public string Kind { get; set; } = "";
            public bool IsSelected { get; set; } = true;
            public string Format { get; set; } = "";
            public string Sample
            {
                get
                {
                    try { return DateTime.Now.ToString(string.IsNullOrWhiteSpace(Format) ? "HH:mm:ss" : Format); }
                    catch { return "Invalid format"; }
                }
            }
        }

        private readonly MainWindow _main;
        private readonly ObservableCollection<ClockSlotRow> _rows;
        private readonly DataGrid _grid;
        private readonly Button _btnToggle;
        private readonly Button _btnBgColor;
        private readonly Button _btnTextColor;
        private readonly TextBlock _txtHoldVal;
        private readonly TextBlock _txtSizeVal;
        private readonly TextBlock _txtXVal;
        private readonly TextBlock _txtYVal;
        private readonly TextBlock _txtOpacityVal;
        private bool _isInitializing = true;

        public ClockEditorWindow(MainWindow main)
        {
            _main = main;
            _rows = new ObservableCollection<ClockSlotRow>
            {
                new ClockSlotRow { Kind = "Time", IsSelected = MainWindow.ClockShowTime, Format = MainWindow.ClockTimeFormat },
                new ClockSlotRow { Kind = "Date", IsSelected = MainWindow.ClockShowDate, Format = MainWindow.ClockDateFormat },
                new ClockSlotRow { Kind = "Day",  IsSelected = MainWindow.ClockShowDay,  Format = MainWindow.ClockDayFormat }
            };

            Title = "Clock / Timer / Date / Day Overlay Editor";
            Width = 580;
            Height = 470;
            MinWidth = 500;
            MinHeight = 410;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Owner = main;
            Background = new SolidColorBrush(Color.FromRgb(18, 22, 32));
            Foreground = Brushes.White;

            var root = new Grid { Margin = new Thickness(14) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Toolbar
            var toolbar = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            toolbar.Children.Add(new TextBlock
            {
                Text = "Checked items cycle one by one on PGM",
                Foreground = new SolidColorBrush(Color.FromRgb(175, 190, 215)),
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center
            });

            var bgPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            bgPanel.Children.Add(new TextBlock { Text = "Bar:", Foreground = new SolidColorBrush(Color.FromRgb(180, 190, 210)), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
            _btnBgColor = new Button { Width = 26, Height = 26, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "Bar Background Color" };
            ApplySwatchColor(_btnBgColor, MainWindow.ClockBgColorHex, Color.FromRgb(15, 23, 42));
            _btnBgColor.Click += (_, __) => PickBgColor();
            bgPanel.Children.Add(_btnBgColor);
            Grid.SetColumn(bgPanel, 1);
            toolbar.Children.Add(bgPanel);

            var txtPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            txtPanel.Children.Add(new TextBlock { Text = "Text:", Foreground = new SolidColorBrush(Color.FromRgb(180, 190, 210)), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
            _btnTextColor = new Button { Width = 26, Height = 26, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "Text Color" };
            ApplySwatchColor(_btnTextColor, MainWindow.ClockTextColorHex, Colors.White);
            _btnTextColor.Click += (_, __) => PickTextColor();
            txtPanel.Children.Add(_btnTextColor);
            Grid.SetColumn(txtPanel, 2);
            toolbar.Children.Add(txtPanel);

            _btnToggle = CreateBtn("", Color.FromRgb(66, 66, 66));
            _btnToggle.MinWidth = 96;
            RefreshToggleButton();
            _btnToggle.Click += (_, __) =>
            {
                _main.SetClockOverlayActiveState(!MainWindow.IsClockOverlayEnabled);
                _main.SaveCurrentSettings();
                RefreshToggleButton();
            };
            Grid.SetColumn(_btnToggle, 3);
            toolbar.Children.Add(_btnToggle);

            Grid.SetRow(toolbar, 0);
            root.Children.Add(toolbar);

            // DataGrid
            _grid = new DataGrid
            {
                ItemsSource = _rows,
                AutoGenerateColumns = false,
                CanUserAddRows = false,
                CanUserDeleteRows = false,
                CanUserResizeRows = false,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                Background = new SolidColorBrush(Color.FromRgb(14, 17, 25)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(59, 77, 112)),
                BorderThickness = new Thickness(1),
                RowBackground = new SolidColorBrush(Color.FromRgb(18, 22, 32)),
                AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(24, 29, 42)),
                HorizontalGridLinesBrush = new SolidColorBrush(Color.FromRgb(45, 55, 75)),
                FontSize = 12,
                RowHeight = 32
            };

            var headerStyle = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
            headerStyle.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(28, 34, 48))));
            headerStyle.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(185, 198, 220))));
            headerStyle.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
            headerStyle.Setters.Add(new Setter(Control.FontSizeProperty, 11.0));
            headerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 6, 8, 6)));
            headerStyle.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(59, 77, 112))));
            headerStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 0, 1)));
            _grid.ColumnHeaderStyle = headerStyle;

            var checkCol = new DataGridTemplateColumn { Header = "Select", Width = 58 };
            var checkFactory = new FrameworkElementFactory(typeof(CheckBox));
            checkFactory.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding("IsSelected")
            {
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
            });
            checkFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            checkFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            checkFactory.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((_, __) => CommitGridToMain()));
            checkCol.CellTemplate = new DataTemplate { VisualTree = checkFactory };
            _grid.Columns.Add(checkCol);

            var roStyle = new Style(typeof(TextBlock));
            roStyle.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
            roStyle.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(8, 0, 8, 0)));
            roStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty, Brushes.White));

            _grid.Columns.Add(new DataGridTextColumn { Header = "Item", Binding = new Binding("Kind"), IsReadOnly = true, Width = 80, ElementStyle = roStyle });
            _grid.Columns.Add(new DataGridTextColumn
            {
                Header = "Format (double-click to edit)",
                Binding = new Binding("Format") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus },
                Width = new DataGridLength(1, DataGridLengthUnitType.Star),
                ElementStyle = roStyle
            });
            _grid.Columns.Add(new DataGridTextColumn { Header = "Live Sample", Binding = new Binding("Sample"), IsReadOnly = true, Width = 150, ElementStyle = roStyle });

            _grid.CellEditEnding += (_, e) =>
            {
                if (e.EditAction == DataGridEditAction.Commit)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        CommitGridToMain();
                        _grid.Items.Refresh();
                    });
                }
            };

            Grid.SetRow(_grid, 1);
            root.Children.Add(_grid);

            // Timer Mode & Count-Up / Count-Down Controls
            var timerBorder = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(24, 29, 42)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(59, 77, 112)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 8, 0, 0)
            };
            var timerPanel = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            timerPanel.Children.Add(new TextBlock { Text = "Mode:", Foreground = Brushes.LightGray, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });

            var cmbMode = new ComboBox { Width = 128, Height = 26, Margin = new Thickness(0, 0, 8, 0) };
            cmbMode.Items.Add("Clock");
            cmbMode.Items.Add("CountUp");
            cmbMode.Items.Add("CountDown");
            cmbMode.SelectedItem = MainWindow.ClockTimerMode;
            if (cmbMode.SelectedIndex < 0) cmbMode.SelectedIndex = 0;

            var txtStart = new TextBox
            {
                Text = $"{MainWindow.ClockTimerStartSeconds / 60:00}:{MainWindow.ClockTimerStartSeconds % 60:00}",
                Width = 58,
                Height = 26,
                Padding = new Thickness(5, 3, 5, 3),
                Margin = new Thickness(0, 0, 6, 0),
                Background = new SolidColorBrush(Color.FromRgb(15, 20, 30)),
                Foreground = Brushes.White,
                ToolTip = "Count-Down start time (MM:SS)"
            };
            txtStart.TextChanged += (_, __) =>
            {
                var parts = (txtStart.Text ?? "").Split(':');
                if (parts.Length == 2 && int.TryParse(parts[0], out int m) && int.TryParse(parts[1], out int s))
                {
                    MainWindow.ClockTimerStartSeconds = Math.Max(0, m * 60 + s);
                    if (!MainWindow.ClockTimerRunning && MainWindow.ClockTimerMode == "CountDown")
                    {
                        MainWindow.ClockTimerSeconds = MainWindow.ClockTimerStartSeconds;
                        _main.RefreshClockOverlayContent(save: true);
                    }
                }
            };

            var btnTimerStart = new Button
            {
                Content = MainWindow.ClockTimerRunning ? "⏸ Pause" : "▶ Start",
                Height = 26,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 6, 0),
                Background = new SolidColorBrush(MainWindow.ClockTimerRunning ? Color.FromRgb(217, 119, 6) : Color.FromRgb(22, 163, 74)),
                Foreground = Brushes.White,
                FontWeight = FontWeights.SemiBold,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            btnTimerStart.Click += (_, __) =>
            {
                if (MainWindow.ClockTimerMode == "Clock")
                {
                    MainWindow.ClockTimerMode = "CountDown";
                    cmbMode.SelectedItem = "CountDown";
                }
                MainWindow.ClockTimerRunning = !MainWindow.ClockTimerRunning;
                btnTimerStart.Content = MainWindow.ClockTimerRunning ? "⏸ Pause" : "▶ Start";
                btnTimerStart.Background = new SolidColorBrush(MainWindow.ClockTimerRunning ? Color.FromRgb(217, 119, 6) : Color.FromRgb(22, 163, 74));
                _main.RefreshClockOverlayContent(save: true);
            };

            var btnTimerReset = new Button
            {
                Content = "↻ Reset",
                Height = 26,
                Padding = new Thickness(8, 0, 8, 0),
                Background = new SolidColorBrush(Color.FromRgb(55, 65, 81)),
                Foreground = Brushes.White,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            btnTimerReset.Click += (_, __) =>
            {
                MainWindow.ClockTimerRunning = false;
                MainWindow.ClockTimerSeconds = MainWindow.ClockTimerMode == "CountDown" ? MainWindow.ClockTimerStartSeconds : 0;
                btnTimerStart.Content = "▶ Start";
                btnTimerStart.Background = new SolidColorBrush(Color.FromRgb(22, 163, 74));
                _main.RefreshClockOverlayContent(save: true);
            };

            cmbMode.SelectionChanged += (_, __) =>
            {
                if (_isInitializing) return;
                MainWindow.ClockTimerMode = cmbMode.SelectedItem?.ToString() ?? "Clock";
                MainWindow.ClockTimerRunning = false;
                MainWindow.ClockTimerSeconds = MainWindow.ClockTimerMode == "CountDown" ? MainWindow.ClockTimerStartSeconds : 0;
                btnTimerStart.Content = "▶ Start";
                btnTimerStart.Background = new SolidColorBrush(Color.FromRgb(22, 163, 74));
                _main.RefreshClockOverlayContent(save: true);
            };

            timerPanel.Children.Add(cmbMode);
            timerPanel.Children.Add(new TextBlock { Text = "Start:", Foreground = Brushes.LightGray, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
            timerPanel.Children.Add(txtStart);
            timerPanel.Children.Add(btnTimerStart);
            timerPanel.Children.Add(btnTimerReset);
            timerBorder.Child = timerPanel;
            Grid.SetRow(timerBorder, 2);
            root.Children.Add(timerBorder);

            // Sliders
            var slidersBorder = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(24, 29, 42)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(59, 77, 112)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 10, 0, 10)
            };
            var sg = new Grid();
            sg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            sg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            sg.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
            sg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            sg.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
            sg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var sldHold = BuildSliderRow("Hold:", 1, 15, MainWindow.ClockHoldSeconds, $"{MainWindow.ClockHoldSeconds:0.0} s", out _txtHoldVal, v =>
            {
                MainWindow.ClockHoldSeconds = v;
                _txtHoldVal.Text = $"{v:0.0} s";
                if (!_isInitializing) _main.SaveCurrentSettings();
            });
            Grid.SetRow(sldHold, 0); Grid.SetColumn(sldHold, 0); sg.Children.Add(sldHold);

            var sldSize = BuildSliderRow("Font Size:", 18, 56, MainWindow.ClockFontSize, $"{(int)Math.Round(MainWindow.ClockFontSize)} px", out _txtSizeVal, v =>
            {
                MainWindow.ClockFontSize = v;
                _txtSizeVal.Text = $"{(int)Math.Round(v)} px";
                if (!_isInitializing) _main.RefreshClockOverlayContent(save: true);
            });
            Grid.SetRow(sldSize, 0); Grid.SetColumn(sldSize, 2); sg.Children.Add(sldSize);

            var sldX = BuildSliderRow("Pos X:", 0, 100, MainWindow.ClockXPercent, $"{(int)Math.Round(MainWindow.ClockXPercent)}%", out _txtXVal, v =>
            {
                MainWindow.ClockXPercent = v;
                _txtXVal.Text = $"{(int)Math.Round(v)}%";
                if (!_isInitializing) { _main.UpdateClockPreviewElement(); _main.SaveCurrentSettings(); }
            });
            Grid.SetRow(sldX, 2); Grid.SetColumn(sldX, 0); sg.Children.Add(sldX);

            var sldY = BuildSliderRow("Pos Y:", 0, 100, MainWindow.ClockYPercent, $"{(int)Math.Round(MainWindow.ClockYPercent)}%", out _txtYVal, v =>
            {
                MainWindow.ClockYPercent = v;
                _txtYVal.Text = $"{(int)Math.Round(v)}%";
                if (!_isInitializing) { _main.UpdateClockPreviewElement(); _main.SaveCurrentSettings(); }
            });
            Grid.SetRow(sldY, 2); Grid.SetColumn(sldY, 2); sg.Children.Add(sldY);

            var sldOp = BuildSliderRow("Opacity:", 20, 100, MainWindow.ClockOpacityPercent, $"{(int)Math.Round(MainWindow.ClockOpacityPercent)}%", out _txtOpacityVal, v =>
            {
                MainWindow.ClockOpacityPercent = v;
                _txtOpacityVal.Text = $"{(int)Math.Round(v)}%";
                if (!_isInitializing) _main.RefreshClockOverlayContent(save: true);
            });
            Grid.SetRow(sldOp, 4); Grid.SetColumn(sldOp, 0); sg.Children.Add(sldOp);

            slidersBorder.Child = sg;
            Grid.SetRow(slidersBorder, 3);
            root.Children.Add(slidersBorder);

            // Footer
            var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnClose = CreateBtn("Close", Color.FromRgb(55, 65, 81));
            btnClose.MinWidth = 84;
            btnClose.Click += (_, __) => Close();
            footer.Children.Add(btnClose);
            Grid.SetRow(footer, 4);
            root.Children.Add(footer);

            Content = root;
            _isInitializing = false;
        }

        public void RefreshToggleButton()
        {
            bool on = MainWindow.IsClockOverlayEnabled;
            _btnToggle.Content = on ? "CLOCK: ON" : "CLOCK: OFF";
            _btnToggle.Background = new SolidColorBrush(on ? Color.FromRgb(46, 125, 50) : Color.FromRgb(66, 66, 66));
        }

        private void CommitGridToMain()
        {
            MainWindow.ClockShowTime = _rows[0].IsSelected;
            MainWindow.ClockTimeFormat = string.IsNullOrWhiteSpace(_rows[0].Format) ? "hh:mm:ss tt" : _rows[0].Format.Trim();
            MainWindow.ClockShowDate = _rows[1].IsSelected;
            MainWindow.ClockDateFormat = string.IsNullOrWhiteSpace(_rows[1].Format) ? "dd MMM yyyy" : _rows[1].Format.Trim();
            MainWindow.ClockShowDay = _rows[2].IsSelected;
            MainWindow.ClockDayFormat = string.IsNullOrWhiteSpace(_rows[2].Format) ? "dddd" : _rows[2].Format.Trim();
            _main.RefreshClockOverlayContent(save: true);
        }

        private void PickBgColor()
        {
            var cur = ParseDrawingColor(MainWindow.ClockBgColorHex, System.Drawing.Color.FromArgb(255, 15, 23, 42));
            using var dlg = new System.Windows.Forms.ColorDialog { Color = cur, FullOpen = true };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                MainWindow.ClockBgColorHex = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
                _btnBgColor.Background = new SolidColorBrush(Color.FromRgb(dlg.Color.R, dlg.Color.G, dlg.Color.B));
                _main.RefreshClockOverlayContent(save: true);
            }
        }

        private void PickTextColor()
        {
            var cur = ParseDrawingColor(MainWindow.ClockTextColorHex, System.Drawing.Color.White);
            using var dlg = new System.Windows.Forms.ColorDialog { Color = cur, FullOpen = true };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                MainWindow.ClockTextColorHex = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
                _btnTextColor.Background = new SolidColorBrush(Color.FromRgb(dlg.Color.R, dlg.Color.G, dlg.Color.B));
                _main.RefreshClockOverlayContent(save: true);
            }
        }

        private static Button CreateBtn(string text, Color bg) => new()
        {
            Content = text,
            Height = 28,
            Padding = new Thickness(10, 0, 10, 0),
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            Background = new SolidColorBrush(bg),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand
        };

        private static Grid BuildSliderRow(string label, double min, double max, double val, string initialText, out TextBlock valBlock, Action<double> onChanged)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });

            var lbl = new TextBlock { Text = label, Foreground = new SolidColorBrush(Color.FromRgb(180, 190, 210)), FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(lbl, 0); g.Children.Add(lbl);

            var sld = new Slider { Minimum = min, Maximum = max, Value = Math.Clamp(val, min, max), VerticalAlignment = VerticalAlignment.Center };
            sld.ValueChanged += (_, e) => onChanged(e.NewValue);
            Grid.SetColumn(sld, 1); g.Children.Add(sld);

            valBlock = new TextBlock { Text = initialText, Foreground = Brushes.White, FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(valBlock, 2); g.Children.Add(valBlock);
            return g;
        }

        private static void ApplySwatchColor(Button btn, string hex, Color fallback)
        {
            try { btn.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
            catch { btn.Background = new SolidColorBrush(fallback); }
        }

        private static System.Drawing.Color ParseDrawingColor(string hex, System.Drawing.Color fallback)
        {
            try
            {
                var c = (Color)ColorConverter.ConvertFromString(hex);
                return System.Drawing.Color.FromArgb(255, c.R, c.G, c.B);
            }
            catch { return fallback; }
        }
    }
}

