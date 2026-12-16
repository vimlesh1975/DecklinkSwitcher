using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;

namespace DecklinkSwitcher
{
    public class VisualizerEditorWindow : Window
    {
        private readonly AudioVisualizerEngine _engine;
        private readonly Action _onChanged;
        private readonly Func<bool> _getLive;
        private readonly Action<bool> _setLive;

        private readonly ComboBox _cmbStyle;
        private readonly TextBox _txtLabel;
        private readonly Slider _sldX;
        private readonly Slider _sldY;
        private readonly Slider _sldScale;
        private readonly Slider _sldSens;
        private readonly Slider _sldOpacity;
        private readonly Button _btnToggle;
        private bool _updating;

        public VisualizerEditorWindow(AudioVisualizerEngine engine, Func<bool> getLive, Action<bool> setLive, Action onChanged)
        {
            _engine = engine;
            _getLive = getLive;
            _setLive = setLive;
            _onChanged = onChanged;

            Title = "Audio Visualizer DSK Editor (Radio / Podcast)";
            Width = 440;
            Height = 470;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(18, 22, 33));
            Foreground = Brushes.White;
            ResizeMode = ResizeMode.NoResize;

            var root = new StackPanel { Margin = new Thickness(16) };

            root.Children.Add(new TextBlock
            {
                Text = "AUDIO VISUALIZER DSK",
                FontSize = 15,
                FontWeight = FontWeights.Black,
                Foreground = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
                Margin = new Thickness(0, 0, 0, 12)
            });

            // Style
            var styleRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            styleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(105) });
            styleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            styleRow.Children.Add(MakeLabel("Style:"));
            _cmbStyle = new ComboBox { Height = 28, FontSize = 12 };
            _cmbStyle.Items.Add("Spectrum Bars");
            _cmbStyle.Items.Add("Mirror Waveform");
            _cmbStyle.Items.Add("Radio Pill");
            _cmbStyle.SelectedIndex = (int)_engine.Style;
            _cmbStyle.SelectionChanged += (_, __) =>
            {
                if (_updating) return;
                _engine.Style = (VisualizerStyle)Math.Max(0, _cmbStyle.SelectedIndex);
                Notify();
            };
            Grid.SetColumn(_cmbStyle, 1);
            styleRow.Children.Add(_cmbStyle);
            root.Children.Add(styleRow);

            // Label
            var lblRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            lblRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(105) });
            lblRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            lblRow.Children.Add(MakeLabel("Radio Label:"));
            _txtLabel = new TextBox
            {
                Text = _engine.LabelText,
                Height = 28,
                FontSize = 12,
                Background = new SolidColorBrush(Color.FromRgb(30, 36, 54)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(64, 78, 108)),
                Padding = new Thickness(6, 3, 6, 3)
            };
            _txtLabel.TextChanged += (_, __) => { if (!_updating) { _engine.LabelText = _txtLabel.Text; Notify(); } };
            Grid.SetColumn(_txtLabel, 1);
            lblRow.Children.Add(_txtLabel);
            root.Children.Add(lblRow);

            // Color Presets
            var colorRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 10) };
            colorRow.Children.Add(new TextBlock { Text = "Bar Color:", Width = 105, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(180, 195, 220)) });
            foreach (var hex in new[] { "#38BDF8", "#22C55E", "#F59E0B", "#EF4444", "#A855F7", "#FFFFFF" })
            {
                var btn = new Button
                {
                    Width = 28,
                    Height = 24,
                    Margin = new Thickness(0, 0, 6, 0),
                    Background = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!,
                    BorderBrush = Brushes.White,
                    BorderThickness = new Thickness(1),
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                string c = hex;
                btn.Click += (_, __) => { _engine.PrimaryColorHex = c; Notify(); };
                colorRow.Children.Add(btn);
            }
            root.Children.Add(colorRow);

            // Position Presets
            var presetRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            foreach (var (name, px, py) in new[]
            {
                ("Bottom-Ctr", 50.0, 88.0),
                ("Bottom-L", 22.0, 88.0),
                ("Bottom-R", 78.0, 88.0),
                ("Top-Ctr", 50.0, 14.0),
                ("Center", 50.0, 50.0)
            })
            {
                var b = new Button
                {
                    Content = name,
                    Height = 25,
                    Padding = new Thickness(8, 0, 8, 0),
                    Margin = new Thickness(0, 0, 5, 0),
                    FontSize = 10.5,
                    Background = new SolidColorBrush(Color.FromRgb(42, 50, 72)),
                    Foreground = Brushes.White,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                double x = px, y = py;
                b.Click += (_, __) =>
                {
                    _updating = true;
                    _engine.PosXPercent = x;
                    _engine.PosYPercent = y;
                    _sldX!.Value = x;
                    _sldY!.Value = y;
                    _updating = false;
                    Notify();
                };
                presetRow.Children.Add(b);
            }
            root.Children.Add(presetRow);

            _sldX = AddSliderRow(root, "Position X:", 0, 100, _engine.PosXPercent, v => { _engine.PosXPercent = v; Notify(); });
            _sldY = AddSliderRow(root, "Position Y:", 0, 100, _engine.PosYPercent, v => { _engine.PosYPercent = v; Notify(); });
            _sldScale = AddSliderRow(root, "Scale (%):", 40, 200, _engine.ScalePercent, v => { _engine.ScalePercent = v; Notify(); });
            _sldSens = AddSliderRow(root, "Sensitivity:", 40, 260, _engine.SensitivityPercent, v => { _engine.SensitivityPercent = v; Notify(); });
            _sldOpacity = AddSliderRow(root, "Opacity (%):", 20, 100, _engine.OpacityPercent, v => { _engine.OpacityPercent = v; Notify(); });

            _btnToggle = new Button
            {
                Height = 36,
                Margin = new Thickness(0, 12, 0, 0),
                FontSize = 12,
                FontWeight = FontWeights.Black,
                Foreground = Brushes.White,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            _btnToggle.Click += (_, __) =>
            {
                _setLive(!_getLive());
                RefreshToggleBtn();
            };
            RefreshToggleBtn();
            root.Children.Add(_btnToggle);

            Content = root;
        }

        private void RefreshToggleBtn()
        {
            bool live = _getLive();
            _btnToggle.Content = live ? "VISUALIZER: ON (Click to Turn OFF)" : "VISUALIZER: OFF (Click to Turn ON)";
            _btnToggle.Background = new SolidColorBrush(live ? Color.FromRgb(22, 163, 74) : Color.FromRgb(75, 85, 99));
        }

        private static TextBlock MakeLabel(string text) => new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(180, 195, 220))
        };

        private Slider AddSliderRow(StackPanel parent, string label, double min, double max, double val, Action<double> onVal)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(105) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(MakeLabel(label));
            var s = new Slider { Minimum = min, Maximum = max, Value = val, VerticalAlignment = VerticalAlignment.Center };
            s.ValueChanged += (_, __) => { if (!_updating) onVal(s.Value); };
            Grid.SetColumn(s, 1);
            g.Children.Add(s);
            parent.Children.Add(g);
            return s;
        }

        private void Notify()
        {
            _engine.EnsureRendered(true);
            _onChanged();
        }
    }
}
