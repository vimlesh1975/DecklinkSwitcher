using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace DecklinkSwitcher
{
    public sealed class QrEditorWindow : Window
    {
        private readonly Func<bool> _getOnAir;
        private readonly Action<bool> _setOnAir;
        private readonly Action _onChanged;
        private readonly Button _btnOnAir;

        public QrEditorWindow(Func<bool> getOnAir, Action<bool> setOnAir, Action onChanged)
        {
            _getOnAir = getOnAir;
            _setOnAir = setOnAir;
            _onChanged = onChanged;

            Title = "QR Code & Link Overlay Editor";
            Width = 430;
            Height = 470;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(18, 22, 32));
            Foreground = Brushes.White;

            var root = new StackPanel { Margin = new Thickness(14) };

            var hdr = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hdr.Children.Add(new TextBlock { Text = "QR CODE & LINK DSK", FontSize = 14, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });

            _btnOnAir = new Button
            {
                Content = _getOnAir() ? "QR: ON" : "QR: OFF",
                Height = 28,
                Padding = new Thickness(12, 0, 12, 0),
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                Background = new System.Windows.Media.SolidColorBrush(_getOnAir() ? Color.FromRgb(46, 125, 50) : Color.FromRgb(66, 66, 66)),
                Cursor = Cursors.Hand
            };
            _btnOnAir.Click += (_, __) =>
            {
                _setOnAir(!_getOnAir());
                RefreshOnAir();
            };
            Grid.SetColumn(_btnOnAir, 1);
            hdr.Children.Add(_btnOnAir);
            root.Children.Add(hdr);

            root.Children.Add(new TextBlock { Text = "URL or Text (for QR Code):", Foreground = Brushes.LightGray, Margin = new Thickness(0, 0, 0, 4) });
            var txtUrl = new TextBox { Text = MainWindow.QrUrlText, Height = 30, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 0, 10), Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(30, 36, 50)), Foreground = Brushes.White };
            txtUrl.TextChanged += (_, __) => { MainWindow.QrUrlText = txtUrl.Text; _onChanged(); };
            root.Children.Add(txtUrl);

            root.Children.Add(new TextBlock { Text = "Headline Label (above QR):", Foreground = Brushes.LightGray, Margin = new Thickness(0, 0, 0, 4) });
            var txtLabel = new TextBox { Text = MainWindow.QrLabelText, Height = 30, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 0, 12), Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(30, 36, 50)), Foreground = Brushes.White };
            txtLabel.TextChanged += (_, __) => { MainWindow.QrLabelText = txtLabel.Text; _onChanged(); };
            root.Children.Add(txtLabel);

            root.Children.Add(new TextBlock { Text = "Corner Presets:", Foreground = Brushes.LightGray, Margin = new Thickness(0, 0, 0, 6) });
            var cornerRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            void AddCorner(string name, double x, double y)
            {
                var b = new Button { Content = name, Height = 26, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 6, 4), Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(45, 55, 72)), Foreground = Brushes.White, Cursor = Cursors.Hand };
                b.Click += (_, __) => { MainWindow.QrXPercent = x; MainWindow.QrYPercent = y; _onChanged(); };
                cornerRow.Children.Add(b);
            }
            AddCorner("Bottom-Right", 96, 86);
            AddCorner("Bottom-Left", 4, 86);
            AddCorner("Top-Right", 96, 6);
            AddCorner("Top-Left", 4, 6);
            root.Children.Add(cornerRow);

            Slider AddSlider(string label, double min, double max, double val, Action<double> set)
            {
                root.Children.Add(new TextBlock { Text = label, Foreground = Brushes.LightGray, Margin = new Thickness(0, 0, 0, 2) });
                var s = new Slider { Minimum = min, Maximum = max, Value = val, Margin = new Thickness(0, 0, 0, 10) };
                s.ValueChanged += (_, __) => { set(s.Value); _onChanged(); };
                root.Children.Add(s);
                return s;
            }

            AddSlider("Scale (%)", 50, 150, MainWindow.QrScalePercent, v => MainWindow.QrScalePercent = v);
            AddSlider("Opacity (%)", 20, 100, MainWindow.QrOpacityPercent, v => MainWindow.QrOpacityPercent = v);
            AddSlider("Pos X (%)", 0, 100, MainWindow.QrXPercent, v => MainWindow.QrXPercent = v);
            AddSlider("Pos Y (%)", 0, 100, MainWindow.QrYPercent, v => MainWindow.QrYPercent = v);

            Content = root;
        }

        public void RefreshOnAir()
        {
            _btnOnAir.Content = _getOnAir() ? "QR: ON" : "QR: OFF";
            _btnOnAir.Background = new System.Windows.Media.SolidColorBrush(_getOnAir() ? Color.FromRgb(46, 125, 50) : Color.FromRgb(66, 66, 66));
        }
    }
}

