using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Live Chroma Key Editor window with Foreground/Background pickers,
    /// click-to-sample Eyedropper, presets, tolerance/smoothness/spill sliders, and crop controls.
    /// </summary>
    public sealed class ChromaKeyEditorWindow : Window
    {
        private readonly ExtraSourceConfig _cfg;
        private readonly Func<double, double, string> _sampleFgColor;
        private readonly Action _onChanged;

        private bool _pickMode = false;
        private readonly System.Windows.Controls.Border _keySwatch;
        private readonly System.Windows.Controls.TextBlock _txtKeyHex;
        private readonly System.Windows.Controls.Button _btnPick;
        private readonly System.Windows.Controls.Image _previewImg;

        public ChromaKeyEditorWindow(
            ExtraSourceConfig cfg,
            List<string> sourceKeys,
            WriteableBitmap livePreviewBmp,
            Func<double, double, string> sampleFgColor,
            Action onChanged)
        {
            _cfg = cfg;
            _sampleFgColor = sampleFgColor;
            _onChanged = onChanged;

            Title = $"{cfg.Name} - Chroma Key Editor";
            Width = 760;
            Height = 600;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(18, 22, 32));
            Foreground = Brushes.White;

            var root = new Grid { Margin = new Thickness(12) };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270) });

            // Left: Live Preview + Eyedropper
            var leftStack = new StackPanel();
            var prevBorder = new Border
            {
                Background = Brushes.Black,
                BorderBrush = new SolidColorBrush(Color.FromRgb(59, 77, 112)),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(6),
                ClipToBounds = true
            };
            _previewImg = new System.Windows.Controls.Image
            {
                Source = livePreviewBmp,
                Stretch = Stretch.Uniform,
                Height = 260,
                Cursor = Cursors.Cross
            };
            _previewImg.MouseLeftButtonDown += PreviewImg_MouseLeftButtonDown;
            prevBorder.Child = _previewImg;
            leftStack.Children.Add(prevBorder);

            var tipTxt = new TextBlock
            {
                Text = "Tip: Click 'Pick Color from FG' then click anywhere on the preview to sample your green/blue screen.",
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 10)
            };
            leftStack.Children.Add(tipTxt);

            // Source Pickers
            var srcCard = MakeCard();
            var srcStack = new StackPanel();
            srcStack.Children.Add(MakeHeader("SOURCES"));

            var cmbFg = new ComboBox { Height = 26, FontSize = 11.5, Margin = new Thickness(0, 0, 0, 8) };
            cmbFg.Items.Add("(None)");
            foreach (var k in sourceKeys) cmbFg.Items.Add(k);
            cmbFg.SelectedItem = string.IsNullOrWhiteSpace(cfg.ChromaFgSource) ? "(None)" : cfg.ChromaFgSource;
            if (cmbFg.SelectedIndex < 0) cmbFg.SelectedIndex = 0;
            cmbFg.SelectionChanged += (_, __) =>
            {
                cfg.ChromaFgSource = cmbFg.SelectedIndex <= 0 ? "" : (cmbFg.SelectedItem?.ToString() ?? "");
                _onChanged();
            };
            srcStack.Children.Add(MakeLabel("Foreground (Person / Subject):"));
            srcStack.Children.Add(cmbFg);

            var bgRow = new Grid();
            bgRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bgRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            bgRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var cmbBg = new ComboBox { Height = 26, FontSize = 11.5 };
            cmbBg.Items.Add("Solid Color");
            foreach (var k in sourceKeys) cmbBg.Items.Add(k);
            cmbBg.SelectedItem = string.IsNullOrWhiteSpace(cfg.ChromaBgSource) ? "Solid Color" : cfg.ChromaBgSource;
            if (cmbBg.SelectedIndex < 0) cmbBg.SelectedIndex = 0;
            cmbBg.SelectionChanged += (_, __) =>
            {
                cfg.ChromaBgSource = cmbBg.SelectedItem?.ToString() ?? "Solid Color";
                _onChanged();
            };

            var btnBgColor = new Button
            {
                Content = "BG Color",
                Height = 26,
                Padding = new Thickness(8, 2, 8, 2),
                Background = new SolidColorBrush(Color.FromRgb(37, 46, 66)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(59, 77, 112)),
                FontSize = 11,
                Cursor = Cursors.Hand
            };
            btnBgColor.Click += (_, __) =>
            {
                ChromaKeyProcessor.ParseHexRgb(cfg.ChromaBgHex, out byte r, out byte g, out byte b);
                using var dlg = new System.Windows.Forms.ColorDialog
                {
                    FullOpen = true,
                    Color = System.Drawing.Color.FromArgb(r, g, b)
                };
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    cfg.ChromaBgHex = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
                    _onChanged();
                }
            };
            Grid.SetColumn(cmbBg, 0);
            Grid.SetColumn(btnBgColor, 2);
            bgRow.Children.Add(cmbBg);
            bgRow.Children.Add(btnBgColor);
            srcStack.Children.Add(MakeLabel("Background (Studio / Graphic):"));
            srcStack.Children.Add(bgRow);

            var cmbAudioFollow = new ComboBox { Height = 26, FontSize = 11.5, Margin = new Thickness(0, 6, 0, 0) };
            cmbAudioFollow.Items.Add("Foreground");
            cmbAudioFollow.Items.Add("Background");
            cmbAudioFollow.Items.Add("Both");
            cmbAudioFollow.Items.Add("None");
            cmbAudioFollow.SelectedItem = string.IsNullOrWhiteSpace(cfg.ChromaAudioFollow) ? "Foreground" : cfg.ChromaAudioFollow;
            if (cmbAudioFollow.SelectedIndex < 0) cmbAudioFollow.SelectedIndex = 0;
            cmbAudioFollow.SelectionChanged += (_, __) =>
            {
                cfg.ChromaAudioFollow = cmbAudioFollow.SelectedItem?.ToString() ?? "Foreground";
                _onChanged();
            };
            srcStack.Children.Add(MakeLabel("Audio Follow (AFV):"));
            srcStack.Children.Add(cmbAudioFollow);

            srcCard.Child = srcStack;
            leftStack.Children.Add(srcCard);

            Grid.SetColumn(leftStack, 0);
            root.Children.Add(leftStack);

            // Right: Key Color + Sliders + Crop
            var rightScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var rightStack = new StackPanel();

            var keyCard = MakeCard();
            var keyStack = new StackPanel();
            keyStack.Children.Add(MakeHeader("KEY COLOR"));

            var swatchRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            _keySwatch = new Border
            {
                Width = 28,
                Height = 22,
                CornerRadius = new CornerRadius(4),
                BorderBrush = Brushes.White,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 8, 0)
            };
            _txtKeyHex = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.Bold, FontSize = 12 };
            swatchRow.Children.Add(_keySwatch);
            swatchRow.Children.Add(_txtKeyHex);
            keyStack.Children.Add(swatchRow);

            var presetRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            presetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            presetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            presetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            presetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            presetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var btnGreen = MakeSmallBtn("Green", Color.FromRgb(22, 101, 52));
            btnGreen.Click += (_, __) => { cfg.ChromaKeyHex = "#00B140"; RefreshKeySwatch(); _onChanged(); };
            var btnBlue = MakeSmallBtn("Blue", Color.FromRgb(30, 64, 175));
            btnBlue.Click += (_, __) => { cfg.ChromaKeyHex = "#0047BB"; RefreshKeySwatch(); _onChanged(); };
            var btnCustom = MakeSmallBtn("Custom...", Color.FromRgb(51, 65, 85));
            btnCustom.Click += (_, __) =>
            {
                ChromaKeyProcessor.ParseHexRgb(cfg.ChromaKeyHex, out byte r, out byte g, out byte b);
                using var dlg = new System.Windows.Forms.ColorDialog
                {
                    FullOpen = true,
                    Color = System.Drawing.Color.FromArgb(r, g, b)
                };
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    cfg.ChromaKeyHex = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
                    RefreshKeySwatch();
                    _onChanged();
                }
            };
            Grid.SetColumn(btnGreen, 0);
            Grid.SetColumn(btnBlue, 2);
            Grid.SetColumn(btnCustom, 4);
            presetRow.Children.Add(btnGreen);
            presetRow.Children.Add(btnBlue);
            presetRow.Children.Add(btnCustom);
            keyStack.Children.Add(presetRow);

            _btnPick = MakeSmallBtn("🎯 Pick Color from Preview", Color.FromRgb(180, 83, 9));
            _btnPick.Height = 26;
            _btnPick.Click += (_, __) =>
            {
                _pickMode = !_pickMode;
                _btnPick.Content = _pickMode ? "🎯 Click on Preview Now..." : "🎯 Pick Color from Preview";
                _btnPick.Background = new SolidColorBrush(_pickMode ? Color.FromRgb(217, 119, 6) : Color.FromRgb(180, 83, 9));
            };
            keyStack.Children.Add(_btnPick);
            keyCard.Child = keyStack;
            rightStack.Children.Add(keyCard);

            // Keying sliders
            var tuneCard = MakeCard();
            var tuneStack = new StackPanel();
            tuneStack.Children.Add(MakeHeader("KEYING & SPILL"));
            var sldSim = AddSlider(tuneStack, "Similarity (Tolerance)", 0.02, 0.70, cfg.ChromaSimilarity, v => { cfg.ChromaSimilarity = v; _onChanged(); }, v => $"{Math.Round(v * 100)}%");
            var sldSmooth = AddSlider(tuneStack, "Edge Smoothness", 0.00, 0.35, cfg.ChromaSmoothness, v => { cfg.ChromaSmoothness = v; _onChanged(); }, v => $"{Math.Round(v * 100)}%");
            var sldSpill = AddSlider(tuneStack, "Spill Suppression", 0.00, 1.00, cfg.ChromaSpill, v => { cfg.ChromaSpill = v; _onChanged(); }, v => $"{Math.Round(v * 100)}%");
            var sldWrap = AddSlider(tuneStack, "Edge Light-Wrap", 0.00, 1.00, cfg.ChromaLightWrap, v => { cfg.ChromaLightWrap = v; _onChanged(); }, v => $"{Math.Round(v * 100)}%");

            // 3rd Layer: Optional Foreground News Desk PNG
            var deskRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            var btnClearDesk = new Button
            {
                Content = "✕",
                Width = 24,
                Height = 24,
                Margin = new Thickness(4, 0, 0, 0),
                Background = new SolidColorBrush(Color.FromRgb(127, 29, 29)),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Clear Foreground Desk PNG"
            };
            var btnDesk = new Button
            {
                Content = string.IsNullOrWhiteSpace(cfg.ChromaFgOverlayPath)
                    ? "🖥 Foreground Desk PNG..."
                    : $"🖥 {System.IO.Path.GetFileName(cfg.ChromaFgOverlayPath)}",
                Height = 24,
                Background = new SolidColorBrush(Color.FromRgb(30, 58, 138)),
                Foreground = Brushes.White,
                FontSize = 10.5,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Optional transparent 1920x1080 PNG layered in front of keyed talent (e.g., Virtual News Desk)"
            };
            btnDesk.Click += (_, __) =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Select Transparent Foreground Desk / Overlay PNG",
                    Filter = "PNG Images (*.png)|*.png|All Files (*.*)|*.*"
                };
                if (dlg.ShowDialog(this) == true)
                {
                    cfg.ChromaFgOverlayPath = dlg.FileName;
                    btnDesk.Content = $"🖥 {System.IO.Path.GetFileName(cfg.ChromaFgOverlayPath)}";
                    _onChanged();
                }
            };
            btnClearDesk.Click += (_, __) =>
            {
                cfg.ChromaFgOverlayPath = "";
                btnDesk.Content = "🖥 Foreground Desk PNG...";
                _onChanged();
            };
            DockPanel.SetDock(btnClearDesk, Dock.Right);
            deskRow.Children.Add(btnClearDesk);
            deskRow.Children.Add(btnDesk);
            tuneStack.Children.Add(deskRow);

            tuneCard.Child = tuneStack;
            rightStack.Children.Add(tuneCard);

            // Crop sliders
            var cropCard = MakeCard();
            var cropStack = new StackPanel();
            cropStack.Children.Add(MakeHeader("GARBAGE MATTE (CROP)"));
            var sldCL = AddSlider(cropStack, "Crop Left", 0, 45, cfg.ChromaCropLeft, v => { cfg.ChromaCropLeft = v; _onChanged(); }, v => $"{v:F0}%");
            var sldCR = AddSlider(cropStack, "Crop Right", 0, 45, cfg.ChromaCropRight, v => { cfg.ChromaCropRight = v; _onChanged(); }, v => $"{v:F0}%");
            var sldCT = AddSlider(cropStack, "Crop Top", 0, 45, cfg.ChromaCropTop, v => { cfg.ChromaCropTop = v; _onChanged(); }, v => $"{v:F0}%");
            var sldCB = AddSlider(cropStack, "Crop Bottom", 0, 45, cfg.ChromaCropBottom, v => { cfg.ChromaCropBottom = v; _onChanged(); }, v => $"{v:F0}%");
            cropCard.Child = cropStack;
            rightStack.Children.Add(cropCard);

            var footerRow = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            footerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var btnReset = MakeSmallBtn("Reset", Color.FromRgb(71, 85, 105));
            btnReset.Height = 28;
            btnReset.Click += (_, __) =>
            {
                cfg.ChromaKeyHex = "#00B140";
                cfg.ChromaSimilarity = 0.28; sldSim.Value = 0.28;
                cfg.ChromaSmoothness = 0.10; sldSmooth.Value = 0.10;
                cfg.ChromaSpill = 0.65; sldSpill.Value = 0.65;
                cfg.ChromaLightWrap = 0.0; sldWrap.Value = 0.0;
                cfg.ChromaFgOverlayPath = ""; btnDesk.Content = "🖥 Foreground Desk PNG...";
                cfg.ChromaCropLeft = 0; sldCL.Value = 0;
                cfg.ChromaCropRight = 0; sldCR.Value = 0;
                cfg.ChromaCropTop = 0; sldCT.Value = 0;
                cfg.ChromaCropBottom = 0; sldCB.Value = 0;
                RefreshKeySwatch();
                _onChanged();
            };
            var btnDone = MakeSmallBtn("Done", Color.FromRgb(21, 101, 192));
            btnDone.Height = 28;
            btnDone.Click += (_, __) => Close();
            Grid.SetColumn(btnReset, 0);
            Grid.SetColumn(btnDone, 2);
            footerRow.Children.Add(btnReset);
            footerRow.Children.Add(btnDone);
            rightStack.Children.Add(footerRow);

            rightScroll.Content = rightStack;
            Grid.SetColumn(rightScroll, 2);
            root.Children.Add(rightScroll);

            Content = root;
            RefreshKeySwatch();
        }

        private void PreviewImg_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!_pickMode) return;
            var pos = e.GetPosition(_previewImg);
            double w = _previewImg.ActualWidth;
            double h = _previewImg.ActualHeight;
            if (w <= 0 || h <= 0) return;

            double nx = Math.Clamp(pos.X / w, 0.0, 1.0);
            double ny = Math.Clamp(pos.Y / h, 0.0, 1.0);
            string sampled = _sampleFgColor(nx, ny);
            _cfg.ChromaKeyHex = sampled;
            RefreshKeySwatch();
            _onChanged();

            _pickMode = false;
            _btnPick.Content = "🎯 Pick Color from Preview";
            _btnPick.Background = new SolidColorBrush(Color.FromRgb(180, 83, 9));
        }

        private void RefreshKeySwatch()
        {
            ChromaKeyProcessor.ParseHexRgb(_cfg.ChromaKeyHex, out byte r, out byte g, out byte b);
            _keySwatch.Background = new SolidColorBrush(Color.FromRgb(r, g, b));
            _txtKeyHex.Text = _cfg.ChromaKeyHex;
        }

        private static Border MakeCard() => new()
        {
            Background = new SolidColorBrush(Color.FromRgb(26, 32, 46)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(47, 61, 90)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10),
            Margin = new Thickness(0, 0, 0, 8)
        };

        private static TextBlock MakeHeader(string text) => new()
        {
            Text = text,
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253)),
            Margin = new Thickness(0, 0, 0, 6)
        };

        private static TextBlock MakeLabel(string text) => new()
        {
            Text = text,
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
            Margin = new Thickness(0, 0, 0, 3)
        };

        private static Button MakeSmallBtn(string text, System.Windows.Media.Color bg) => new()
        {
            Content = text,
            Height = 24,
            Background = new SolidColorBrush(bg),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Cursor = Cursors.Hand,
            Focusable = false
        };

        private static Slider AddSlider(Panel parent, string label, double min, double max, double val, Action<double> onSet, Func<double, string> fmt)
        {
            var hdr = new Grid { Margin = new Thickness(0, 2, 0, 0) };
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var lbl = new TextBlock { Text = label, FontSize = 10.5, Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)) };
            var valTxt = new TextBlock { Text = fmt(val), FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253)) };
            Grid.SetColumn(lbl, 0);
            Grid.SetColumn(valTxt, 1);
            hdr.Children.Add(lbl);
            hdr.Children.Add(valTxt);
            parent.Children.Add(hdr);

            var sld = new Slider
            {
                Minimum = min,
                Maximum = max,
                Value = Math.Clamp(val, min, max),
                SmallChange = (max - min) / 50.0,
                LargeChange = (max - min) / 10.0,
                Margin = new Thickness(0, 0, 0, 4)
            };
            sld.ValueChanged += (_, e) =>
            {
                valTxt.Text = fmt(e.NewValue);
                onSet(e.NewValue);
            };
            parent.Children.Add(sld);
            return sld;
        }
    }
}
