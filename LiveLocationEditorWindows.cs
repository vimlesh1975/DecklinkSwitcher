using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;

namespace DecklinkSwitcher
{
    internal static class LiveLocationUiHelper
    {
        public static Slider AddSliderRow(StackPanel parent, string label, double min, double max, double val, string suffix, Action<double> onChanged)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });

            var lbl = new TextBlock { Text = label, Foreground = Brushes.LightGray, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
            var txtVal = new TextBlock { Text = $"{Math.Round(val)}{suffix}", Foreground = Brushes.White, FontSize = 11.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            var sld = new Slider { Minimum = min, Maximum = max, Value = val, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
            sld.ValueChanged += (_, e) =>
            {
                txtVal.Text = $"{Math.Round(e.NewValue)}{suffix}";
                onChanged(e.NewValue);
            };

            Grid.SetColumn(lbl, 0);
            Grid.SetColumn(sld, 1);
            Grid.SetColumn(txtVal, 2);
            row.Children.Add(lbl);
            row.Children.Add(sld);
            row.Children.Add(txtVal);
            parent.Children.Add(row);
            return sld;
        }

        public static void AddColorRow(StackPanel parent, string label, string initialHex, (string name, string hex)[] swatches, Action<string> onHexChanged)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            row.Children.Add(new TextBlock { Text = label, Width = 105, Foreground = Brushes.LightGray, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });

            var txtHex = new TextBox
            {
                Text = initialHex,
                Width = 82,
                Height = 24,
                Background = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 0, 6, 0),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 6, 0)
            };
            txtHex.TextChanged += (_, __) => onHexChanged(txtHex.Text.Trim());
            row.Children.Add(txtHex);

            foreach (var (name, hex) in swatches)
            {
                var btn = new Button
                {
                    ToolTip = name,
                    Width = 22,
                    Height = 22,
                    Margin = new Thickness(0, 0, 4, 0),
                    Cursor = Cursors.Hand,
                    BorderBrush = Brushes.Gray,
                    BorderThickness = new Thickness(1)
                };
                try { btn.Background = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!; }
                catch { btn.Background = Brushes.Black; }
                btn.Click += (_, __) => { txtHex.Text = hex; };
                row.Children.Add(btn);
            }

            parent.Children.Add(row);
        }
    }

    public sealed class LiveBadgeEditorWindow : Window
    {
        private readonly Func<bool> _getOnAir;
        private readonly Action<bool> _setOnAir;
        private readonly Action _onChanged;
        private readonly Button _btnToggle;
        private bool _loading = true;

        public LiveBadgeEditorWindow(Func<bool> getOnAir, Action<bool> setOnAir, Action onChanged)
        {
            _getOnAir = getOnAir;
            _setOnAir = setOnAir;
            _onChanged = onChanged;

            Title = "LIVE Badge DSK Editor";
            Width = 460;
            Height = 470;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(18, 22, 32));
            Foreground = Brushes.White;

            var root = new StackPanel { Margin = new Thickness(14) };

            root.Children.Add(new TextBlock { Text = "Badge Text:", Foreground = Brushes.LightGray, FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) });
            var txtBadge = new TextBox
            {
                Text = MainWindow.LiveBadgeText,
                Height = 28,
                Background = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(8, 0, 8, 0),
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 6)
            };
            txtBadge.TextChanged += (_, __) =>
            {
                if (_loading) return;
                MainWindow.LiveBadgeText = txtBadge.Text ?? "";
                _onChanged();
            };
            root.Children.Add(txtBadge);

            var presetRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            foreach (var p in new[] { "LIVE", "ON AIR", "BREAKING", "EXCLUSIVE", "REPLAY" })
            {
                var b = new Button
                {
                    Content = p,
                    Height = 22,
                    Padding = new Thickness(8, 0, 8, 0),
                    Margin = new Thickness(0, 0, 6, 4),
                    Background = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                    Foreground = Brushes.White,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Cursor = Cursors.Hand
                };
                b.Click += (_, __) => { txtBadge.Text = p; };
                presetRow.Children.Add(b);
            }
            root.Children.Add(presetRow);

            var chkDot = new CheckBox
            {
                Content = "Show ● Indicator Dot",
                IsChecked = MainWindow.LiveShowDot,
                Foreground = Brushes.White,
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 12)
            };
            chkDot.Checked += (_, __) => { if (!_loading) { MainWindow.LiveShowDot = true; _onChanged(); } };
            chkDot.Unchecked += (_, __) => { if (!_loading) { MainWindow.LiveShowDot = false; _onChanged(); } };
            root.Children.Add(chkDot);

            LiveLocationUiHelper.AddSliderRow(root, "Position X (%)", 0, 100, MainWindow.LiveXPercent, "%", v => { if (!_loading) { MainWindow.LiveXPercent = v; _onChanged(); } });
            LiveLocationUiHelper.AddSliderRow(root, "Position Y (%)", 0, 100, MainWindow.LiveYPercent, "%", v => { if (!_loading) { MainWindow.LiveYPercent = v; _onChanged(); } });
            LiveLocationUiHelper.AddSliderRow(root, "Size / Scale (%)", 50, 250, MainWindow.LiveScalePercent, "%", v => { if (!_loading) { MainWindow.LiveScalePercent = v; _onChanged(); } });
            LiveLocationUiHelper.AddSliderRow(root, "Opacity (%)", 20, 100, MainWindow.LiveOpacityPercent, "%", v => { if (!_loading) { MainWindow.LiveOpacityPercent = v; _onChanged(); } });

            root.Children.Add(new Separator { Margin = new Thickness(0, 4, 0, 10), Background = new SolidColorBrush(Color.FromRgb(51, 65, 85)) });

            LiveLocationUiHelper.AddColorRow(root, "Background", MainWindow.LiveBgColorHex, new[]
            {
                ("Red", "#DC2626"), ("Crimson", "#B91C1C"), ("Blue", "#2563EB"), ("Orange", "#EA580C"), ("Dark", "#0F172A")
            }, hex => { if (!_loading) { MainWindow.LiveBgColorHex = hex; _onChanged(); } });

            LiveLocationUiHelper.AddColorRow(root, "Text Color", MainWindow.LiveTextColorHex, new[]
            {
                ("White", "#FFFFFF"), ("Yellow", "#FACC15"), ("Black", "#000000")
            }, hex => { if (!_loading) { MainWindow.LiveTextColorHex = hex; _onChanged(); } });

            var bottom = new Grid { Margin = new Thickness(0, 14, 0, 0) };
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _btnToggle = new Button { Height = 34, Padding = new Thickness(14, 0, 14, 0), Foreground = Brushes.White, FontWeight = FontWeights.Bold, Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left };
            _btnToggle.Click += (_, __) => _setOnAir(!_getOnAir());
            Grid.SetColumn(_btnToggle, 0);
            bottom.Children.Add(_btnToggle);

            var btnClose = new Button { Content = "Close", Width = 90, Height = 34, Background = new SolidColorBrush(Color.FromRgb(51, 65, 85)), Foreground = Brushes.White, Cursor = Cursors.Hand };
            btnClose.Click += (_, __) => Close();
            Grid.SetColumn(btnClose, 1);
            bottom.Children.Add(btnClose);

            root.Children.Add(bottom);
            Content = root;
            _loading = false;
            RefreshOnAir();
        }

        public void RefreshOnAir()
        {
            bool on = _getOnAir();
            _btnToggle.Content = on ? "LIVE DSK: ON AIR" : "LIVE DSK: OFF";
            _btnToggle.Background = new SolidColorBrush(on ? Color.FromRgb(220, 38, 38) : Color.FromRgb(55, 65, 81));
        }
    }

    public sealed class LocationBandEditorWindow : Window
    {
        private readonly Func<bool> _getOnAir;
        private readonly Action<bool> _setOnAir;
        private readonly Action _onChanged;
        private readonly Button _btnToggle;
        private bool _loading = true;

        public LocationBandEditorWindow(Func<bool> getOnAir, Action<bool> setOnAir, Action onChanged)
        {
            _getOnAir = getOnAir;
            _setOnAir = setOnAir;
            _onChanged = onChanged;

            Title = "Location Band DSK Editor";
            Width = 460;
            Height = 515;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(18, 22, 32));
            Foreground = Brushes.White;

            var root = new StackPanel { Margin = new Thickness(14) };

            root.Children.Add(new TextBlock { Text = "Location Text:", Foreground = Brushes.LightGray, FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) });
            var txtLoc = new TextBox
            {
                Text = MainWindow.LocationBandText,
                Height = 28,
                Background = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(8, 0, 8, 0),
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 6)
            };
            txtLoc.TextChanged += (_, __) =>
            {
                if (_loading) return;
                MainWindow.LocationBandText = txtLoc.Text ?? "";
                _onChanged();
            };
            root.Children.Add(txtLoc);

            var presetRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            foreach (var p in new[] { "NEW DELHI", "MUMBAI", "BENGALURU", "STUDIO 1", "LONDON", "NEW YORK" })
            {
                var b = new Button
                {
                    Content = p,
                    Height = 22,
                    Padding = new Thickness(8, 0, 8, 0),
                    Margin = new Thickness(0, 0, 6, 4),
                    Background = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                    Foreground = Brushes.White,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Cursor = Cursors.Hand
                };
                b.Click += (_, __) => { txtLoc.Text = p; };
                presetRow.Children.Add(b);
            }
            root.Children.Add(presetRow);

            var chkPin = new CheckBox
            {
                Content = "Show 📍 Location Pin Icon",
                IsChecked = MainWindow.LocationShowPin,
                Foreground = Brushes.White,
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 12)
            };
            chkPin.Checked += (_, __) => { if (!_loading) { MainWindow.LocationShowPin = true; _onChanged(); } };
            chkPin.Unchecked += (_, __) => { if (!_loading) { MainWindow.LocationShowPin = false; _onChanged(); } };
            root.Children.Add(chkPin);

            LiveLocationUiHelper.AddSliderRow(root, "Position X (%)", 0, 100, MainWindow.LocationXPercent, "%", v => { if (!_loading) { MainWindow.LocationXPercent = v; _onChanged(); } });
            LiveLocationUiHelper.AddSliderRow(root, "Position Y (%)", 0, 100, MainWindow.LocationYPercent, "%", v => { if (!_loading) { MainWindow.LocationYPercent = v; _onChanged(); } });
            LiveLocationUiHelper.AddSliderRow(root, "Size / Scale (%)", 50, 250, MainWindow.LocationScalePercent, "%", v => { if (!_loading) { MainWindow.LocationScalePercent = v; _onChanged(); } });
            LiveLocationUiHelper.AddSliderRow(root, "Opacity (%)", 20, 100, MainWindow.LocationOpacityPercent, "%", v => { if (!_loading) { MainWindow.LocationOpacityPercent = v; _onChanged(); } });

            root.Children.Add(new Separator { Margin = new Thickness(0, 4, 0, 10), Background = new SolidColorBrush(Color.FromRgb(51, 65, 85)) });

            LiveLocationUiHelper.AddColorRow(root, "Background", MainWindow.LocationBgColorHex, new[]
            {
                ("Slate", "#0F172A"), ("Navy", "#1E3A8A"), ("Red", "#991B1B"), ("Black", "#111827")
            }, hex => { if (!_loading) { MainWindow.LocationBgColorHex = hex; _onChanged(); } });

            LiveLocationUiHelper.AddColorRow(root, "Accent Bar", MainWindow.LocationAccentColorHex, new[]
            {
                ("Sky", "#38BDF8"), ("Red", "#EF4444"), ("Gold", "#FACC15"), ("Green", "#22C55E")
            }, hex => { if (!_loading) { MainWindow.LocationAccentColorHex = hex; _onChanged(); } });

            LiveLocationUiHelper.AddColorRow(root, "Text Color", MainWindow.LocationTextColorHex, new[]
            {
                ("White", "#FFFFFF"), ("Yellow", "#FDE047"), ("Cyan", "#BAE6FD")
            }, hex => { if (!_loading) { MainWindow.LocationTextColorHex = hex; _onChanged(); } });

            var bottom = new Grid { Margin = new Thickness(0, 14, 0, 0) };
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _btnToggle = new Button { Height = 34, Padding = new Thickness(14, 0, 14, 0), Foreground = Brushes.White, FontWeight = FontWeights.Bold, Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left };
            _btnToggle.Click += (_, __) => _setOnAir(!_getOnAir());
            Grid.SetColumn(_btnToggle, 0);
            bottom.Children.Add(_btnToggle);

            var btnClose = new Button { Content = "Close", Width = 90, Height = 34, Background = new SolidColorBrush(Color.FromRgb(51, 65, 85)), Foreground = Brushes.White, Cursor = Cursors.Hand };
            btnClose.Click += (_, __) => Close();
            Grid.SetColumn(btnClose, 1);
            bottom.Children.Add(btnClose);

            root.Children.Add(bottom);
            Content = root;
            _loading = false;
            RefreshOnAir();
        }

        public void RefreshOnAir()
        {
            bool on = _getOnAir();
            _btnToggle.Content = on ? "LOCATION DSK: ON AIR" : "LOCATION DSK: OFF";
            _btnToggle.Background = new SolidColorBrush(on ? Color.FromRgb(46, 125, 50) : Color.FromRgb(55, 65, 81));
        }
    }
}

