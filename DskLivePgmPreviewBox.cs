using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Reusable large 16:9 Live PGM + Draft DSK preview pane placed on the LEFT of every DSK editor,
    /// with the editor controls on the RIGHT (matching Local CG Designer's large live preview workflow).
    /// </summary>
    public sealed class DskLivePgmPreviewBox : Border
    {
        private readonly MainWindow _main;
        private readonly string _dskKey;
        private readonly CheckBox _chkLivePgm;
        private readonly CheckBox _chkSafeGuides;
        private readonly Button _btnOnOff;
        private readonly TextBlock _txtBadge;
        private readonly System.Windows.Controls.Image _imgLivePgm;
        private readonly System.Windows.Controls.Image _imgDraftDsk;
        private readonly Canvas _safeGuides;
        private DispatcherTimer? _timer;

        public DskLivePgmPreviewBox(MainWindow main, string dskKey)
        {
            _main = main;
            _dskKey = dskKey;

            Background = new SolidColorBrush(Color.FromRgb(12, 17, 28));
            BorderBrush = new SolidColorBrush(Color.FromRgb(45, 58, 84));
            BorderThickness = new Thickness(0, 0, 1, 0);
            Padding = new Thickness(12, 10, 12, 12);

            var root = new DockPanel();

            // Top bar: fixed top-left ON/OFF button + Live PGM + Safe Guides + ON AIR badge
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };

            _txtBadge = new TextBlock
            {
                Text = "DRAFT (OFF AIR)",
                FontSize = 10,
                FontWeight = FontWeights.Black,
                Foreground = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            DockPanel.SetDock(_txtBadge, Dock.Right);
            header.Children.Add(_txtBadge);

            var leftChecks = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };

            _btnOnOff = new Button
            {
                Content = "OFF",
                Height = 28,
                MinWidth = 104,
                Padding = new Thickness(12, 0, 12, 0),
                Margin = new Thickness(0, 0, 12, 2),
                FontSize = 11.5,
                FontWeight = FontWeights.Black,
                Background = new SolidColorBrush(Color.FromRgb(66, 66, 66)),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "Toggle this DSK On / Off Air"
            };
            _btnOnOff.Click += (_, __) =>
            {
                _main.ToggleDskKeyOnAir(_dskKey);
                RefreshFrame();
            };
            leftChecks.Children.Add(_btnOnOff);

            _chkLivePgm = new CheckBox
            {
                Content = "📺 Live PGM",
                IsChecked = true,
                Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252)),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 2),
                ToolTip = "Show live PGM video + all active DSKs behind this graphic"
            };
            _chkLivePgm.Checked += (_, __) => RefreshFrame();
            _chkLivePgm.Unchecked += (_, __) =>
            {
                _imgLivePgm.Source = null;
                RefreshFrame();
            };
            leftChecks.Children.Add(_chkLivePgm);

            _chkSafeGuides = new CheckBox
            {
                Content = "⊞ Safe Guides",
                IsChecked = true,
                Foreground = Brushes.LightGray,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 2),
                ToolTip = "Show Action-Safe (90%) and Title-Safe (80%) broadcast guides"
            };
            _chkSafeGuides.Checked += (_, __) => _safeGuides.Visibility = Visibility.Visible;
            _chkSafeGuides.Unchecked += (_, __) => _safeGuides.Visibility = Visibility.Collapsed;
            leftChecks.Children.Add(_chkSafeGuides);

            header.Children.Add(leftChecks);
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            // Large responsive 16:9 Live PGM + Draft DSK canvas
            var grid = new Grid
            {
                Width = 480,
                Height = 270,
                Background = new SolidColorBrush(Color.FromRgb(8, 12, 20)),
                ClipToBounds = true
            };

            _imgLivePgm = new System.Windows.Controls.Image
            {
                Width = 480,
                Height = 270,
                Stretch = Stretch.Uniform,
                IsHitTestVisible = false
            };
            RenderOptions.SetBitmapScalingMode(_imgLivePgm, BitmapScalingMode.HighQuality);
            grid.Children.Add(_imgLivePgm);

            _imgDraftDsk = new System.Windows.Controls.Image
            {
                Width = 480,
                Height = 270,
                Stretch = Stretch.Fill,
                IsHitTestVisible = false
            };
            RenderOptions.SetBitmapScalingMode(_imgDraftDsk, BitmapScalingMode.HighQuality);
            grid.Children.Add(_imgDraftDsk);

            _safeGuides = new Canvas
            {
                Width = 480,
                Height = 270,
                Visibility = Visibility.Visible,
                IsHitTestVisible = false
            };
            var actionSafe = new Rectangle
            {
                Width = 432,
                Height = 242,
                Stroke = new SolidColorBrush(Color.FromArgb(150, 250, 204, 21)),
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 4, 3 }
            };
            Canvas.SetLeft(actionSafe, 24);
            Canvas.SetTop(actionSafe, 14);
            _safeGuides.Children.Add(actionSafe);

            var titleSafe = new Rectangle
            {
                Width = 384,
                Height = 216,
                Stroke = new SolidColorBrush(Color.FromArgb(150, 56, 189, 248)),
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 3, 3 }
            };
            Canvas.SetLeft(titleSafe, 48);
            Canvas.SetTop(titleSafe, 27);
            _safeGuides.Children.Add(titleSafe);
            grid.Children.Add(_safeGuides);

            var vb = new Viewbox
            {
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                Child = grid
            };

            var previewFrame = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(30, 58, 138)),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(6),
                Background = Brushes.Black,
                Padding = new Thickness(2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = vb
            };
            root.Children.Add(previewFrame);

            Child = root;

            Loaded += (_, __) => StartTimer();
            Unloaded += (_, __) => StopTimer();
        }

        private void StartTimer()
        {
            if (_timer == null)
            {
                _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                _timer.Tick += (_, __) => RefreshFrame();
            }
            if (!_timer.IsEnabled) _timer.Start();
            RefreshFrame();
        }

        private void StopTimer()
        {
            if (_timer != null)
            {
                _timer.Stop();
                _timer = null;
            }
        }

        private void RefreshFrame()
        {
            bool isOnAir = _main.IsDskKeyOnAir(_dskKey);
            _btnOnOff.Content = isOnAir ? $"● {_dskKey.ToUpperInvariant()}: ON" : $"{_dskKey.ToUpperInvariant()}: OFF";
            _btnOnOff.Background = new SolidColorBrush(isOnAir
                ? Color.FromRgb(22, 163, 74)
                : Color.FromRgb(66, 66, 66));
            _txtBadge.Text = isOnAir ? "● ON AIR" : "DRAFT (OFF AIR)";
            _txtBadge.Foreground = new SolidColorBrush(isOnAir
                ? Color.FromRgb(239, 68, 68)
                : Color.FromRgb(56, 189, 248));

            bool showLive = _chkLivePgm.IsChecked == true;
            if (showLive)
                _imgLivePgm.Source = _main.CapturePgmWithDskPreviewBitmap();
            else
                _imgLivePgm.Source = null;

            // If Live PGM is ON and this DSK is already ON AIR, Live PGM already includes it (avoid double alpha)
            if (showLive && isOnAir)
            {
                _imgDraftDsk.Visibility = Visibility.Collapsed;
            }
            else
            {
                var draft = _main.RenderSingleDskDraftOverlay480(_dskKey);
                _imgDraftDsk.Source = draft;
                _imgDraftDsk.Visibility = draft != null ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        public static void Attach(Window wnd, MainWindow main, string dskKey)
        {
            if (wnd.Content is not UIElement existingContent) return;
            wnd.Content = null;

            HideDuplicateToggleButtons(existingContent);

            double origW = (!double.IsNaN(wnd.Width) && wnd.Width > 0) ? wnd.Width : 520;
            double origH = (!double.IsNaN(wnd.Height) && wnd.Height > 0) ? wnd.Height : 540;
            double maxW = SystemParameters.WorkArea.Width - 40;
            double maxH = SystemParameters.WorkArea.Height - 40;

            // Keep editor comfortably sized on the right, and give a large responsive Live PGM pane on the left
            double rightColW = Math.Clamp(origW, 420, Math.Min(680, maxW * 0.48));
            double desiredLeftW = Math.Max(640, Math.Min(820, maxW - rightColW - 20));
            double newW = Math.Min(maxW, desiredLeftW + rightColW + 10);
            double newH = Math.Min(maxH, Math.Max(origH, 540));

            var splitGrid = new Grid();
            splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 380 });
            splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(rightColW), MinWidth = 360 });

            var preview = new DskLivePgmPreviewBox(main, dskKey);
            Grid.SetColumn(preview, 0);
            splitGrid.Children.Add(preview);

            var splitter = new GridSplitter
            {
                Width = 6,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Background = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
                Cursor = System.Windows.Input.Cursors.SizeWE
            };
            Grid.SetColumn(splitter, 1);
            splitGrid.Children.Add(splitter);

            Grid.SetColumn(existingContent, 2);
            splitGrid.Children.Add(existingContent);

            wnd.Content = splitGrid;
            wnd.ResizeMode = ResizeMode.CanResize;
            wnd.Width = newW;
            wnd.Height = newH;
            wnd.MinWidth = Math.Min(newW, 920);
            wnd.MinHeight = Math.Min(newH, 460);

            wnd.Closed += (_, __) => preview.StopTimer();
        }

        private static void HideDuplicateToggleButtons(DependencyObject? node)
        {
            if (node == null) return;
            if (node is Button btn && btn.Content is string s &&
                (s.Contains(": ON", StringComparison.OrdinalIgnoreCase) || s.Contains(": OFF", StringComparison.OrdinalIgnoreCase)))
            {
                btn.Visibility = Visibility.Collapsed;
                return;
            }
            foreach (var child in LogicalTreeHelper.GetChildren(node))
            {
                if (child is DependencyObject dep)
                    HideDuplicateToggleButtons(dep);
            }
        }
    }
}
