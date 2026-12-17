using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Point = System.Windows.Point;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Interactive Live Telestrator Draw Pad window showing a live 16:9 PGM preview
    /// underneath a mouse/pen/touch drawing canvas.
    /// </summary>
    public sealed class TelestratorWindow : Window
    {
        private readonly TelestratorEngine _engine;
        private readonly Func<ImageSource?> _getPgmPreviewSource;
        private readonly Action _onAirToggled;
        private readonly System.Windows.Controls.Image _bgImage;
        private readonly System.Windows.Controls.Image _committedOverlayImage;
        private readonly Canvas _liveDragCanvas;
        private readonly DispatcherTimer _refreshTimer;
        private readonly Button _btnOnAir;
        private System.Windows.Media.Imaging.WriteableBitmap? _bmpOverlay480;

        private bool _isDrawing = false;
        private SpotlightZoomMode _activePointerEffect = SpotlightZoomMode.Off;
        private readonly List<(float X, float Y)> _currentPts = new();
        private UIElement? _activeShape;

        public TelestratorWindow(
            TelestratorEngine engine,
            Func<ImageSource?> getPgmPreviewSource,
            Action onAirToggled)
        {
            _engine = engine;
            _getPgmPreviewSource = getPgmPreviewSource;
            _onAirToggled = onAirToggled;

            Title = "Live Telestrator — Draw on Program (PGM)";
            Width = 920;
            Height = 620;
            MinWidth = 680;
            MinHeight = 460;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(18, 22, 32));
            Foreground = Brushes.White;

            var root = new Grid { Margin = new Thickness(10) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Toolbar
            var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8), VerticalAlignment = VerticalAlignment.Center };

            _btnOnAir = new Button
            {
                Content = _engine.IsEnabled ? "ON AIR: ON" : "ON AIR: OFF",
                Height = 30,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 8, 4),
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                Background = new SolidColorBrush(_engine.IsEnabled ? Color.FromRgb(22, 163, 74) : Color.FromRgb(66, 66, 66)),
                Cursor = Cursors.Hand
            };
            _btnOnAir.Click += (_, __) =>
            {
                _engine.IsEnabled = !_engine.IsEnabled;
                RefreshOnAirButton();
                _onAirToggled?.Invoke();
            };
            toolbar.Children.Add(_btnOnAir);

            var toolButtons = new Dictionary<TelestratorTool, Button>();
            var spotButtons = new Dictionary<SpotlightZoomMode, Button>();

            void UpdateToolHighlights()
            {
                foreach (var kv in toolButtons)
                    kv.Value.Background = new SolidColorBrush(_activePointerEffect == SpotlightZoomMode.Off && kv.Key == _engine.ActiveTool ? Color.FromRgb(37, 99, 235) : Color.FromRgb(45, 55, 72));
                foreach (var kv in spotButtons)
                    kv.Value.Background = new SolidColorBrush(kv.Key == _activePointerEffect ? Color.FromRgb(217, 119, 6) : Color.FromRgb(45, 55, 72));
            }

            void AddToolBtn(TelestratorTool tool, string label)
            {
                var btn = new Button
                {
                    Content = label,
                    Height = 30,
                    Padding = new Thickness(8, 0, 8, 0),
                    Margin = new Thickness(0, 0, 4, 4),
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White,
                    Cursor = Cursors.Hand
                };
                btn.Click += (_, __) =>
                {
                    _activePointerEffect = SpotlightZoomMode.Off;
                    _engine.ActiveTool = tool;
                    UpdateToolHighlights();
                };
                toolButtons[tool] = btn;
                toolbar.Children.Add(btn);
            }

            void AddSpotBtn(SpotlightZoomMode mode, string label, string tip)
            {
                var btn = new Button
                {
                    Content = label,
                    Height = 30,
                    Padding = new Thickness(8, 0, 8, 0),
                    Margin = new Thickness(0, 0, 4, 4),
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White,
                    Cursor = Cursors.Hand,
                    ToolTip = tip
                };
                btn.Click += (_, __) =>
                {
                    _activePointerEffect = (_activePointerEffect == mode) ? SpotlightZoomMode.Off : mode;
                    UpdateToolHighlights();
                };
                spotButtons[mode] = btn;
                toolbar.Children.Add(btn);
            }

            AddToolBtn(TelestratorTool.Pen, "✏ Pen");
            AddToolBtn(TelestratorTool.Arrow, "↗ Arrow");
            AddToolBtn(TelestratorTool.Circle, "◯ Circle");
            AddToolBtn(TelestratorTool.Underline, "＿ Underline");
            AddToolBtn(TelestratorTool.Highlighter, "🖍 Highlight");
            AddSpotBtn(SpotlightZoomMode.Spotlight, "🔦 Spot", "Click & hold on PGM to spotlight a region; release to return");
            AddSpotBtn(SpotlightZoomMode.Magnifier, "🔍 Loupe", "Click & hold on PGM for a 2.2x circular magnifier; release to return");
            AddSpotBtn(SpotlightZoomMode.ZoomIn, "🔎 Zoom", "Click & hold on PGM to smoothly zoom in; release to return");
            UpdateToolHighlights();

            // Colors
            string[] colors = { "#FF2D2D", "#FACC15", "#22D3EE", "#4ADE80", "#FFFFFF", "#FB923C" };
            var colorPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 8, 4), VerticalAlignment = VerticalAlignment.Center };
            foreach (var hex in colors)
            {
                var col = (Color)ColorConverter.ConvertFromString(hex);
                var cBtn = new Button
                {
                    Width = 24,
                    Height = 24,
                    Margin = new Thickness(2, 0, 2, 0),
                    Background = new SolidColorBrush(col),
                    BorderBrush = Brushes.White,
                    BorderThickness = new Thickness(string.Equals(hex, _engine.ActiveColorHex, StringComparison.OrdinalIgnoreCase) ? 2 : 0.5),
                    Cursor = Cursors.Hand,
                    Tag = hex
                };
                cBtn.Click += (s, _) =>
                {
                    _engine.ActiveColorHex = hex;
                    foreach (Button b in colorPanel.Children)
                        b.BorderThickness = new Thickness(string.Equals(b.Tag?.ToString(), hex, StringComparison.OrdinalIgnoreCase) ? 2 : 0.5);
                };
                colorPanel.Children.Add(cBtn);
            }
            toolbar.Children.Add(colorPanel);

            // Fade selector
            toolbar.Children.Add(new TextBlock { Text = "Fade:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 4), Foreground = Brushes.LightGray });
            var cmbFade = new ComboBox { Width = 84, Height = 28, Margin = new Thickness(0, 0, 8, 4) };
            cmbFade.Items.Add(new ComboBoxItem { Content = "Hold", Tag = 0.0 });
            cmbFade.Items.Add(new ComboBoxItem { Content = "2 sec", Tag = 2.0 });
            cmbFade.Items.Add(new ComboBoxItem { Content = "4 sec", Tag = 4.0 });
            cmbFade.Items.Add(new ComboBoxItem { Content = "6 sec", Tag = 6.0 });
            cmbFade.Items.Add(new ComboBoxItem { Content = "10 sec", Tag = 10.0 });
            cmbFade.SelectedIndex = 2;
            cmbFade.SelectionChanged += (_, __) =>
            {
                if (cmbFade.SelectedItem is ComboBoxItem item && item.Tag is double sec)
                    _engine.ActiveFadeSeconds = sec;
            };
            toolbar.Children.Add(cmbFade);

            var btnUndo = new Button { Content = "↶ Undo", Height = 30, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 4, 4), Background = new SolidColorBrush(Color.FromRgb(55, 65, 81)), Foreground = Brushes.White, Cursor = Cursors.Hand };
            btnUndo.Click += (_, __) => _engine.Undo();
            toolbar.Children.Add(btnUndo);

            var btnClear = new Button { Content = "🗑 Clear", Height = 30, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 0, 4), Background = new SolidColorBrush(Color.FromRgb(185, 28, 28)), Foreground = Brushes.White, Cursor = Cursors.Hand };
            btnClear.Click += (_, __) => _engine.Clear();
            toolbar.Children.Add(btnClear);

            Grid.SetRow(toolbar, 0);
            root.Children.Add(toolbar);

            // 16:9 Draw Surface over live PGM
            var surfaceBorder = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(59, 130, 246)),
                BorderThickness = new Thickness(2),
                Background = Brushes.Black
            };
            var viewbox = new Viewbox { Stretch = Stretch.Uniform };
            var stage = new Grid { Width = 960, Height = 540, ClipToBounds = true, Cursor = Cursors.Cross };

            _bgImage = new System.Windows.Controls.Image { Width = 960, Height = 540, Stretch = Stretch.Uniform, IsHitTestVisible = false };
            _committedOverlayImage = new System.Windows.Controls.Image { Width = 960, Height = 540, Stretch = Stretch.Fill, IsHitTestVisible = false };
            _liveDragCanvas = new Canvas { Width = 960, Height = 540, Background = Brushes.Transparent };

            _liveDragCanvas.MouseLeftButtonDown += Canvas_MouseDown;
            _liveDragCanvas.MouseMove += Canvas_MouseMove;
            _liveDragCanvas.MouseLeftButtonUp += Canvas_MouseUp;
            _liveDragCanvas.LostMouseCapture += (_, __) => FinishStroke();

            stage.Children.Add(_bgImage);
            stage.Children.Add(_committedOverlayImage);
            stage.Children.Add(_liveDragCanvas);
            viewbox.Child = stage;
            surfaceBorder.Child = viewbox;

            Grid.SetRow(surfaceBorder, 1);
            root.Children.Add(surfaceBorder);

            var hint = new TextBlock
            {
                Text = "Draw with mouse, pen, or touchscreen. Tablet/phone browser drawing is also available in Web Remote → ✏️ Draw tab.",
                Foreground = Brushes.Gray,
                FontSize = 11,
                Margin = new Thickness(0, 6, 0, 0)
            };
            Grid.SetRow(hint, 2);
            root.Children.Add(hint);

            Content = root;

            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            _refreshTimer.Tick += (_, __) => RefreshCanvas();
            _refreshTimer.Start();
            Closed += (_, __) => _refreshTimer.Stop();
        }

        public void RefreshOnAirButton()
        {
            _btnOnAir.Content = _engine.IsEnabled ? "ON AIR: ON" : "ON AIR: OFF";
            _btnOnAir.Background = new SolidColorBrush(_engine.IsEnabled ? Color.FromRgb(22, 163, 74) : Color.FromRgb(66, 66, 66));
        }

        private void RefreshCanvas()
        {
            var pgmSrc = _getPgmPreviewSource?.Invoke();
            if (pgmSrc != null && !ReferenceEquals(_bgImage.Source, pgmSrc))
                _bgImage.Source = pgmSrc;

            byte[]? ov = _engine.GetPreviewBgra480();
            if (ov == null)
            {
                _committedOverlayImage.Visibility = Visibility.Collapsed;
            }
            else
            {
                _bmpOverlay480 ??= new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, PixelFormats.Bgra32, null);
                _bmpOverlay480.WritePixels(new Int32Rect(0, 0, 480, 270), ov, 480 * 4, 0);
                _committedOverlayImage.Source = _bmpOverlay480;
                _committedOverlayImage.Visibility = Visibility.Visible;
            }
        }

        private void Canvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            Point p = e.GetPosition(_liveDragCanvas);
            float nx = Math.Clamp((float)(p.X / 960.0), 0f, 1f);
            float ny = Math.Clamp((float)(p.Y / 540.0), 0f, 1f);

            if (_activePointerEffect != SpotlightZoomMode.Off)
            {
                _isDrawing = true;
                ProgramCompositor.SetSpotlightTarget(_activePointerEffect, nx, ny, true);
                _liveDragCanvas.CaptureMouse();
                return;
            }

            if (!_engine.IsEnabled)
            {
                _engine.IsEnabled = true;
                RefreshOnAirButton();
                _onAirToggled?.Invoke();
            }

            _isDrawing = true;
            _currentPts.Clear();
            _currentPts.Add((nx, ny));
            _liveDragCanvas.CaptureMouse();
            UpdatePreviewShape();
        }

        private void Canvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_isDrawing) return;
            Point p = e.GetPosition(_liveDragCanvas);
            float nx = Math.Clamp((float)(p.X / 960.0), 0f, 1f);
            float ny = Math.Clamp((float)(p.Y / 540.0), 0f, 1f);

            if (_activePointerEffect != SpotlightZoomMode.Off)
            {
                ProgramCompositor.SetSpotlightTarget(_activePointerEffect, nx, ny, true);
                return;
            }

            if (_engine.ActiveTool == TelestratorTool.Pen || _engine.ActiveTool == TelestratorTool.Highlighter)
            {
                _currentPts.Add((nx, ny));
            }
            else
            {
                if (_currentPts.Count == 1) _currentPts.Add((nx, ny));
                else _currentPts[_currentPts.Count - 1] = (nx, ny);
            }
            UpdatePreviewShape();
        }

        private void Canvas_MouseUp(object sender, MouseButtonEventArgs e)
        {
            FinishStroke();
        }

        private void FinishStroke()
        {
            if (!_isDrawing) return;
            _isDrawing = false;
            try { _liveDragCanvas.ReleaseMouseCapture(); } catch { }
            _liveDragCanvas.Children.Clear();
            _activeShape = null;

            if (_activePointerEffect != SpotlightZoomMode.Off)
            {
                ProgramCompositor.SetSpotlightTarget(_activePointerEffect, 0.5f, 0.5f, false);
                return;
            }

            if (_currentPts.Count > 0)
            {
                _engine.AddStroke(new TelestratorStroke
                {
                    Tool = _engine.ActiveTool,
                    ColorHex = _engine.ActiveColorHex,
                    Thickness = _engine.ActiveThickness,
                    FadeSeconds = _engine.ActiveFadeSeconds,
                    CreatedTick = Stopwatch.GetTimestamp(),
                    Points = new List<(float X, float Y)>(_currentPts)
                });
            }
            _currentPts.Clear();
        }

        private void UpdatePreviewShape()
        {
            _liveDragCanvas.Children.Clear();
            if (_currentPts.Count == 0) return;

            var col = (Color)ColorConverter.ConvertFromString(_engine.ActiveColorHex);
            if (_engine.ActiveTool == TelestratorTool.Highlighter) col.A = 128;
            var brush = new SolidColorBrush(col);
            double strokeW = _engine.ActiveThickness * 0.5;
            if (_engine.ActiveTool == TelestratorTool.Highlighter) strokeW *= 2.4;

            if (_engine.ActiveTool == TelestratorTool.Pen || _engine.ActiveTool == TelestratorTool.Highlighter)
            {
                var poly = new Polyline
                {
                    Stroke = brush,
                    StrokeThickness = strokeW,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round
                };
                foreach (var pt in _currentPts)
                    poly.Points.Add(new Point(pt.X * 960.0, pt.Y * 540.0));
                _activeShape = poly;
                _liveDragCanvas.Children.Add(poly);
            }
            else if (_engine.ActiveTool == TelestratorTool.Circle && _currentPts.Count >= 2)
            {
                var p0 = _currentPts[0];
                var p1 = _currentPts[^1];
                var el = new Ellipse
                {
                    Stroke = brush,
                    StrokeThickness = strokeW,
                    Width = Math.Max(4, Math.Abs(p1.X - p0.X) * 960.0),
                    Height = Math.Max(4, Math.Abs(p1.Y - p0.Y) * 540.0)
                };
                Canvas.SetLeft(el, Math.Min(p0.X, p1.X) * 960.0);
                Canvas.SetTop(el, Math.Min(p0.Y, p1.Y) * 540.0);
                _liveDragCanvas.Children.Add(el);
            }
            else if ((_engine.ActiveTool == TelestratorTool.Underline || _engine.ActiveTool == TelestratorTool.Arrow) && _currentPts.Count >= 2)
            {
                var p0 = _currentPts[0];
                var p1 = _currentPts[^1];
                var line = new Line
                {
                    Stroke = brush,
                    StrokeThickness = strokeW,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    X1 = p0.X * 960.0,
                    Y1 = p0.Y * 540.0,
                    X2 = p1.X * 960.0,
                    Y2 = (_engine.ActiveTool == TelestratorTool.Underline ? p0.Y : p1.Y) * 540.0
                };
                _liveDragCanvas.Children.Add(line);
            }
        }
    }
}
