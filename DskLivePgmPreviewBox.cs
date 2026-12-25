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
    /// Reusable 16:9 Live PGM + Draft DSK preview header that attaches cleanly to any DSK editor window.
    /// Shows Live PGM (including all active DSKs) underneath the editor's draft graphic even while OFF AIR.
    /// </summary>
    public sealed class DskLivePgmPreviewBox : Border
    {
        private readonly MainWindow _main;
        private readonly string _dskKey;
        private readonly CheckBox _chkLivePgm;
        private readonly CheckBox _chkSafeGuides;
        private readonly Button _btnOnOff;
        private readonly Button _btnCollapse;
        private readonly TextBlock _txtBadge;
        private readonly Border _previewHost;
        private readonly System.Windows.Controls.Image _imgLivePgm;
        private readonly System.Windows.Controls.Image _imgDraftDsk;
        private readonly Canvas _safeGuides;
        private DispatcherTimer? _timer;

        public DskLivePgmPreviewBox(MainWindow main, string dskKey)
        {
            _main = main;
            _dskKey = dskKey;

            Background = new SolidColorBrush(Color.FromRgb(15, 23, 42));
            BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85));
            BorderThickness = new Thickness(0, 0, 0, 1);
            Padding = new Thickness(10, 6, 10, 8);

            var stack = new StackPanel();

            // Header bar
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };

            _btnCollapse = new Button
            {
                Content = "▾",
                Width = 22,
                Height = 20,
                Padding = new Thickness(0),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Background = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
                Foreground = Brushes.LightGray,
                BorderBrush = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "Collapse / expand Live PGM preview"
            };
            _btnCollapse.Click += (_, __) =>
            {
                bool vis = _previewHost.Visibility == Visibility.Visible;
                _previewHost.Visibility = vis ? Visibility.Collapsed : Visibility.Visible;
                _btnCollapse.Content = vis ? "▸" : "▾";
            };
            DockPanel.SetDock(_btnCollapse, Dock.Right);
            header.Children.Add(_btnCollapse);

            _txtBadge = new TextBlock
            {
                Text = "DRAFT (OFF AIR)",
                FontSize = 9.5,
                FontWeight = FontWeights.Black,
                Foreground = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            DockPanel.SetDock(_txtBadge, Dock.Right);
            header.Children.Add(_txtBadge);

            var leftChecks = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            _btnOnOff = new Button
            {
                Content = "OFF",
                Height = 24,
                MinWidth = 96,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 10, 0),
                FontSize = 11,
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
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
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
                Content = "⊞ Safe",
                IsChecked = false,
                Foreground = Brushes.LightGray,
                FontSize = 10.5,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Show Action-Safe (90%) and Title-Safe (80%) broadcast guides"
            };
            _chkSafeGuides.Checked += (_, __) => _safeGuides.Visibility = Visibility.Visible;
            _chkSafeGuides.Unchecked += (_, __) => _safeGuides.Visibility = Visibility.Collapsed;
            leftChecks.Children.Add(_chkSafeGuides);

            header.Children.Add(leftChecks);
            stack.Children.Add(header);

            // 16:9 Preview Canvas (320x180 viewing a 480x270 internal grid)
            var grid = new Grid
            {
                Width = 480,
                Height = 270,
                Background = new SolidColorBrush(Color.FromRgb(10, 14, 22)),
                ClipToBounds = true
            };

            _imgLivePgm = new System.Windows.Controls.Image
            {
                Width = 480,
                Height = 270,
                Stretch = Stretch.Uniform,
                IsHitTestVisible = false
            };
            RenderOptions.SetBitmapScalingMode(_imgLivePgm, BitmapScalingMode.LowQuality);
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
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            var actionSafe = new Rectangle
            {
                Width = 432,
                Height = 242,
                Stroke = new SolidColorBrush(Color.FromArgb(165, 250, 204, 21)),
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
                Stroke = new SolidColorBrush(Color.FromArgb(165, 56, 189, 248)),
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 3, 3 }
            };
            Canvas.SetLeft(titleSafe, 48);
            Canvas.SetTop(titleSafe, 27);
            _safeGuides.Children.Add(titleSafe);
            grid.Children.Add(_safeGuides);

            var vb = new Viewbox
            {
                Width = 320,
                Height = 180,
                Stretch = Stretch.Uniform,
                Child = grid
            };

            _previewHost = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(30, 58, 138)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Background = Brushes.Black,
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = vb
            };
            stack.Children.Add(_previewHost);
            Child = stack;

            Loaded += (_, __) => StartTimer();
            Unloaded += (_, __) => StopTimer();
        }

        private void StartTimer()
        {
            if (_timer == null)
            {
                _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(110) };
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
            if (_previewHost.Visibility != Visibility.Visible) return;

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

            var dock = new DockPanel();
            var preview = new DskLivePgmPreviewBox(main, dskKey);
            DockPanel.SetDock(preview, Dock.Top);
            dock.Children.Add(preview);
            dock.Children.Add(existingContent);
            wnd.Content = dock;

            double maxH = SystemParameters.WorkArea.Height - 36;
            if (!double.IsNaN(wnd.Height) && wnd.Height > 0)
                wnd.Height = Math.Min(maxH, wnd.Height + 218);
            if (!double.IsNaN(wnd.MinHeight) && wnd.MinHeight > 0)
                wnd.MinHeight = Math.Min(maxH, wnd.MinHeight + 180);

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

