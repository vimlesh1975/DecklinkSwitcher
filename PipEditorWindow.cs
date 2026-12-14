using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Dedicated editor window for the Quick PiP (Picture-in-Picture) DSK overlay.
    /// </summary>
    public class PipEditorWindow : Window
    {
        private readonly MainWindow _main;
        private readonly ComboBox _cmbSource;
        private readonly Button _btnBorderColor;
        private readonly Button _btnToggle;
        private readonly Slider _sldX;
        private readonly Slider _sldY;
        private readonly TextBlock _txtXVal;
        private readonly TextBlock _txtYVal;
        private bool _isInitializing = true;

        public PipEditorWindow(MainWindow main, IEnumerable<string> sources)
        {
            _main = main;
            Title = "Quick PiP Overlay DSK Editor";
            Width = 540;
            Height = 560;
            MinWidth = 480;
            MinHeight = 500;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Owner = main;
            Background = new SolidColorBrush(Color.FromRgb(18, 22, 33));
            Foreground = Brushes.White;

            var root = new StackPanel { Margin = new Thickness(12) };

            // SOURCE & PRESETS CARD
            var srcCard = CreateCard();
            srcCard.Margin = new Thickness(0, 0, 0, 10);
            var srcStack = new StackPanel();
            srcStack.Children.Add(new TextBlock { Text = "PiP SOURCE & POSITION", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253)), Margin = new Thickness(0, 0, 0, 8) });

            var srcRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            srcRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
            srcRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            srcRow.Children.Add(new TextBlock { Text = "Source:", FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)), VerticalAlignment = VerticalAlignment.Center });

            _cmbSource = new ComboBox { Height = 28, FontSize = 12 };
            foreach (var s in sources)
            {
                if (!string.IsNullOrWhiteSpace(s)) _cmbSource.Items.Add(s);
            }
            if (!string.IsNullOrWhiteSpace(MainWindow.PipSource))
                _cmbSource.SelectedItem = MainWindow.PipSource;
            if (_cmbSource.SelectedIndex < 0 && _cmbSource.Items.Count > 0)
                _cmbSource.SelectedIndex = 0;
            _cmbSource.SelectionChanged += (_, __) =>
            {
                if (_isInitializing || _cmbSource.SelectedItem == null) return;
                MainWindow.PipSource = _cmbSource.SelectedItem.ToString() ?? "";
                _main.RefreshPipOverlayContent(save: true);
            };
            Grid.SetColumn(_cmbSource, 1);
            srcRow.Children.Add(_cmbSource);
            srcStack.Children.Add(srcRow);

            var presetRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            foreach (var (lbl, x, y) in new[] { ("Bottom-Right", 96.0, 94.0), ("Bottom-Left", 4.0, 94.0), ("Top-Right", 96.0, 6.0), ("Top-Left", 4.0, 6.0) })
            {
                var b = CreateSmallButton(lbl, Color.FromRgb(51, 65, 85));
                b.Margin = new Thickness(0, 0, 6, 0);
                b.Click += (_, __) => SetPosition(x, y);
                presetRow.Children.Add(b);
            }
            srcStack.Children.Add(presetRow);

            AddSliderRow(srcStack, "Size:", 12, 50, MainWindow.PipSizePercent, v => $"{v:0}%", v => { MainWindow.PipSizePercent = v; _main.RefreshPipOverlayContent(save: true); });
            (_sldX, _txtXVal) = AddSliderRow(srcStack, "Pos X:", 0, 100, MainWindow.PipXPercent, v => $"{v:0}%", v => { MainWindow.PipXPercent = v; _main.RefreshPipOverlayContent(save: true); });
            (_sldY, _txtYVal) = AddSliderRow(srcStack, "Pos Y:", 0, 100, MainWindow.PipYPercent, v => $"{v:0}%", v => { MainWindow.PipYPercent = v; _main.RefreshPipOverlayContent(save: true); });
            AddSliderRow(srcStack, "Opacity:", 20, 100, MainWindow.PipOpacityPercent, v => $"{v:0}%", v => { MainWindow.PipOpacityPercent = v; _main.RefreshPipOverlayContent(save: true); });

            var borderRow = new Grid { Margin = new Thickness(0, 2, 0, 0) };
            borderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            borderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            borderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var borderHost = new StackPanel();
            AddSliderRow(borderHost, "Border:", 0, 10, MainWindow.PipBorderPx, v => $"{v:0}px", v => { MainWindow.PipBorderPx = Math.Round(v); _main.RefreshPipOverlayContent(save: true); });
            Grid.SetColumn(borderHost, 0);
            borderRow.Children.Add(borderHost);

            _btnBorderColor = CreateColorButton("Border Color", MainWindow.PipBorderColorHex);
            _btnBorderColor.Click += (_, __) => PickBorderColor();
            Grid.SetColumn(_btnBorderColor, 2);
            borderRow.Children.Add(_btnBorderColor);
            srcStack.Children.Add(borderRow);

            srcCard.Child = srcStack;
            root.Children.Add(srcCard);

            // CROP CARD
            var cropCard = CreateCard();
            cropCard.Margin = new Thickness(0, 0, 0, 10);
            var cropStack = new StackPanel();
            cropStack.Children.Add(new TextBlock { Text = "CROP EDGES (IN-PLACE)", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253)), Margin = new Thickness(0, 0, 0, 6) });
            AddSliderRow(cropStack, "Crop L:", 0, 45, MainWindow.PipCropLeft, v => $"{v:0}%", v => { MainWindow.PipCropLeft = v; _main.RefreshPipOverlayContent(save: true); });
            AddSliderRow(cropStack, "Crop R:", 0, 45, MainWindow.PipCropRight, v => $"{v:0}%", v => { MainWindow.PipCropRight = v; _main.RefreshPipOverlayContent(save: true); });
            AddSliderRow(cropStack, "Crop T:", 0, 45, MainWindow.PipCropTop, v => $"{v:0}%", v => { MainWindow.PipCropTop = v; _main.RefreshPipOverlayContent(save: true); });
            AddSliderRow(cropStack, "Crop B:", 0, 45, MainWindow.PipCropBottom, v => $"{v:0}%", v => { MainWindow.PipCropBottom = v; _main.RefreshPipOverlayContent(save: true); });
            cropCard.Child = cropStack;
            root.Children.Add(cropCard);

            // BOTTOM BAR
            var bottomBar = new Grid();
            bottomBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottomBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _btnToggle = new Button
            {
                Width = 150,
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
                if (string.IsNullOrWhiteSpace(MainWindow.PipSource) && _cmbSource.SelectedItem != null)
                    MainWindow.PipSource = _cmbSource.SelectedItem.ToString() ?? "";
                _main.SetPipOverlayActiveState(!MainWindow.IsPipOverlayEnabled);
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

        private void SetPosition(double x, double y)
        {
            _isInitializing = true;
            _sldX.Value = x;
            _sldY.Value = y;
            _txtXVal.Text = $"{x:0}%";
            _txtYVal.Text = $"{y:0}%";
            _isInitializing = false;
            MainWindow.PipXPercent = x;
            MainWindow.PipYPercent = y;
            _main.RefreshPipOverlayContent(save: true);
        }

        private void PickBorderColor()
        {
            using var dlg = new System.Windows.Forms.ColorDialog();
            try
            {
                var c = (Color)ColorConverter.ConvertFromString(MainWindow.PipBorderColorHex);
                dlg.Color = System.Drawing.Color.FromArgb(c.A, c.R, c.G, c.B);
            }
            catch { }
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                MainWindow.PipBorderColorHex = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
                _btnBorderColor.Background = new SolidColorBrush(Color.FromRgb(dlg.Color.R, dlg.Color.G, dlg.Color.B));
                double lum = 0.299 * dlg.Color.R + 0.587 * dlg.Color.G + 0.114 * dlg.Color.B;
                _btnBorderColor.Foreground = lum > 150 ? Brushes.Black : Brushes.White;
                _main.RefreshPipOverlayContent(save: true);
            }
        }

        public void RefreshToggleButton()
        {
            bool on = MainWindow.IsPipOverlayEnabled;
            _btnToggle.Content = on ? "PiP: ON" : "PiP: OFF";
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
            Color c = Colors.White;
            try { c = (Color)ColorConverter.ConvertFromString(hex); } catch { }
            double lum = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
            return new Button
            {
                Content = label,
                Height = 26,
                Padding = new Thickness(10, 2, 10, 2),
                Background = new SolidColorBrush(c),
                Foreground = lum > 150 ? Brushes.Black : Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
                BorderThickness = new Thickness(1),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Cursor = System.Windows.Input.Cursors.Hand
            };
        }

        private (Slider, TextBlock) AddSliderRow(StackPanel parent, string label, double min, double max, double val, Func<double, string> fmt, Action<double> onChanged)
        {
            var g = new Grid { Margin = new Thickness(0, 2, 0, 3) };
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

