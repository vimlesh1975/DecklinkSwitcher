using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace DecklinkSwitcher
{
    public sealed class ColorGradeWindow : Window
    {
        private readonly Func<List<string>> _getSourceKeys;
        private readonly Action _onChanged;
        private readonly ComboBox _cmbSource;
        private readonly CheckBox _chkEnabled;
        private readonly CheckBox _chkPgmAfterDsk;
        private readonly Slider _sldLift, _sldGamma, _sldGain, _sldSat, _sldTemp, _sldLutMix;
        private readonly TextBlock _txtLutFile;
        private ColorGradeConfig _cfg = new();
        private bool _loading = false;

        public ColorGradeWindow(Func<List<string>> getSourceKeys, string initialSourceKey, Action onChanged)
        {
            _getSourceKeys = getSourceKeys;
            _onChanged = onChanged;

            Title = "Color Correction & .cube LUT (Per-Input & PGM Master)";
            Width = 460;
            Height = 585;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(18, 22, 32));
            Foreground = Brushes.White;

            var root = new StackPanel { Margin = new Thickness(14) };

            root.Children.Add(new TextBlock { Text = "Select Source to Grade:", Foreground = Brushes.LightGray, Margin = new Thickness(0, 0, 0, 4) });
            _cmbSource = new ComboBox { Height = 30, Margin = new Thickness(0, 0, 0, 10) };
            var keys = _getSourceKeys();
            foreach (var k in keys) _cmbSource.Items.Add(k);
            if (!string.IsNullOrWhiteSpace(initialSourceKey) && keys.Contains(initialSourceKey))
                _cmbSource.SelectedItem = initialSourceKey;
            else if (_cmbSource.Items.Count > 0)
                _cmbSource.SelectedIndex = 0;
            _cmbSource.SelectionChanged += (_, __) => LoadSelectedSource();
            root.Children.Add(_cmbSource);

            _chkEnabled = new CheckBox
            {
                Content = "Enable Color Correction / LUT for this Source",
                Foreground = new System.Windows.Media.SolidColorBrush(Color.FromRgb(74, 222, 128)),
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 12)
            };
            _chkEnabled.Checked += (_, __) => ApplyUi();
            _chkEnabled.Unchecked += (_, __) => ApplyUi();
            root.Children.Add(_chkEnabled);

            _chkPgmAfterDsk = new CheckBox
            {
                Content = "PGM Stage: Apply After DSK Overlays (unchecked = Before DSK)",
                IsChecked = ColorGradeEngine.PgmAfterDsk,
                Foreground = new System.Windows.Media.SolidColorBrush(Color.FromRgb(147, 197, 253)),
                FontSize = 11.5,
                Margin = new Thickness(0, -4, 0, 10)
            };
            _chkPgmAfterDsk.Checked += (_, __) => { if (!_loading) { ColorGradeEngine.PgmAfterDsk = true; _onChanged(); } };
            _chkPgmAfterDsk.Unchecked += (_, __) => { if (!_loading) { ColorGradeEngine.PgmAfterDsk = false; _onChanged(); } };
            root.Children.Add(_chkPgmAfterDsk);

            Slider MakeSlider(string label, double min, double max, double defVal)
            {
                root.Children.Add(new TextBlock { Text = label, Foreground = Brushes.LightGray, Margin = new Thickness(0, 0, 0, 2) });
                var s = new Slider { Minimum = min, Maximum = max, Value = defVal, Margin = new Thickness(0, 0, 0, 8) };
                s.ValueChanged += (_, __) => ApplyUi();
                root.Children.Add(s);
                return s;
            }

            _sldLift = MakeSlider("Lift (Shadows: -0.5 to +0.5)", -0.5, 0.5, 0.0);
            _sldGamma = MakeSlider("Gamma (Midtones: 0.4 to 2.2)", 0.4, 2.2, 1.0);
            _sldGain = MakeSlider("Gain (Highlights: 0.4 to 2.0)", 0.4, 2.0, 1.0);
            _sldSat = MakeSlider("Saturation (0% to 200%)", 0.0, 2.0, 1.0);
            _sldTemp = MakeSlider("Temperature (Cool -1.0 to Warm +1.0)", -1.0, 1.0, 0.0);

            root.Children.Add(new TextBlock { Text = "3D LUT (.cube):", Foreground = Brushes.LightGray, Margin = new Thickness(0, 4, 0, 4) });
            var lutRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            lutRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            lutRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            lutRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _txtLutFile = new TextBlock { Text = "(None)", Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            lutRow.Children.Add(_txtLutFile);

            var btnBrowseLut = new Button { Content = "Load .cube...", Height = 26, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(6, 0, 4, 0), Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(37, 99, 235)), Foreground = Brushes.White, Cursor = Cursors.Hand };
            btnBrowseLut.Click += (_, __) =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Select 3D LUT (.cube)",
                    Filter = "3D LUT Files (*.cube)|*.cube|All Files (*.*)|*.*"
                };
                if (dlg.ShowDialog() == true)
                {
                    _cfg.CubeLutPath = dlg.FileName;
                    _txtLutFile.Text = Path.GetFileName(dlg.FileName);
                    if (!_chkEnabled.IsChecked == true) _chkEnabled.IsChecked = true;
                    ApplyUi();
                }
            };
            Grid.SetColumn(btnBrowseLut, 1);
            lutRow.Children.Add(btnBrowseLut);

            var btnClearLut = new Button { Content = "✕", Height = 26, Width = 28, Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(185, 28, 28)), Foreground = Brushes.White, Cursor = Cursors.Hand };
            btnClearLut.Click += (_, __) =>
            {
                _cfg.CubeLutPath = "";
                _txtLutFile.Text = "(None)";
                ApplyUi();
            };
            Grid.SetColumn(btnClearLut, 2);
            lutRow.Children.Add(btnClearLut);
            root.Children.Add(lutRow);

            _sldLutMix = MakeSlider("LUT Intensity (0% to 100%)", 0.0, 1.0, 1.0);

            var btnReset = new Button
            {
                Content = "Reset Current Source Grade",
                Height = 30,
                Margin = new Thickness(0, 6, 0, 0),
                Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(55, 65, 81)),
                Foreground = Brushes.White,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand
            };
            btnReset.Click += (_, __) =>
            {
                string key = _cmbSource.SelectedItem?.ToString() ?? "";
                if (string.IsNullOrEmpty(key)) return;
                ColorGradeEngine.SetConfig(key, new ColorGradeConfig());
                LoadSelectedSource();
                _onChanged();
            };
            root.Children.Add(btnReset);

            Content = root;
            LoadSelectedSource();
        }

        private void LoadSelectedSource()
        {
            string key = _cmbSource.SelectedItem?.ToString() ?? "";
            _loading = true;
            _chkPgmAfterDsk.Visibility = string.Equals(key, ColorGradeEngine.PgmMasterKey, StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible
                : Visibility.Collapsed;
            _chkPgmAfterDsk.IsChecked = ColorGradeEngine.PgmAfterDsk;
            _cfg = ColorGradeEngine.GetConfig(key);
            _chkEnabled.IsChecked = _cfg.Enabled;
            _sldLift.Value = _cfg.Lift;
            _sldGamma.Value = _cfg.Gamma;
            _sldGain.Value = _cfg.Gain;
            _sldSat.Value = _cfg.Saturation;
            _sldTemp.Value = _cfg.Temperature;
            _sldLutMix.Value = _cfg.CubeLutIntensity;
            _txtLutFile.Text = string.IsNullOrWhiteSpace(_cfg.CubeLutPath) ? "(None)" : Path.GetFileName(_cfg.CubeLutPath);
            _loading = false;
        }

        private void ApplyUi()
        {
            if (_loading) return;
            string key = _cmbSource.SelectedItem?.ToString() ?? "";
            if (string.IsNullOrEmpty(key)) return;

            _cfg.Enabled = _chkEnabled.IsChecked == true;
            _cfg.Lift = _sldLift.Value;
            _cfg.Gamma = _sldGamma.Value;
            _cfg.Gain = _sldGain.Value;
            _cfg.Saturation = _sldSat.Value;
            _cfg.Temperature = _sldTemp.Value;
            _cfg.CubeLutIntensity = _sldLutMix.Value;

            ColorGradeEngine.SetConfig(key, _cfg);
            _onChanged();
        }
    }
}

