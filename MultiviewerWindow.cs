using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Image = System.Windows.Controls.Image;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Dedicated ATEM-style Multiviewer output window showing PVW, PGM (with all overlays &amp; L/R meters),
    /// output status badges, live clock, and a numbered live source grid with Red/Green tally borders.
    /// </summary>
    public sealed class MultiviewerWindow : Window
    {
        private readonly MainWindow _main;
        private readonly DispatcherTimer _timer;
        private readonly Image _imgPvw;
        private readonly TextBlock _txtPvwLabel;
        private readonly TextBlock _txtPgmLabel;
        private readonly ProgressBar _meterL;
        private readonly ProgressBar _meterR;
        private readonly StackPanel _badgePanel;
        private readonly TextBlock _txtClock;
        private readonly UniformGrid _sourceGrid;
        private readonly Dictionary<int, (Border Box, Image Img, TextBlock Label, Border NumBadge)> _cellCache = new();
        private bool _isFullscreen;

        public MultiviewerWindow(MainWindow main, bool startFullscreen)
        {
            _main = main;
            _isFullscreen = startFullscreen;

            Title = "DeckLink Switcher — Multiviewer";
            Width = 1280;
            Height = 760;
            MinWidth = 960;
            MinHeight = 580;
            Background = new SolidColorBrush(Color.FromRgb(10, 13, 20));
            Foreground = Brushes.White;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            if (startFullscreen)
            {
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                Topmost = true;
            }

            var root = new Grid { Margin = new Thickness(8) };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.08, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });

            // HEADER STRIP
            var hdr = new Grid();
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleTxt = new TextBlock
            {
                Text = "DECKLINK SWITCHER  •  MULTIVIEWER",
                FontSize = 13,
                FontWeight = FontWeights.Black,
                Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253)),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(titleTxt, 0);
            hdr.Children.Add(titleTxt);

            _badgePanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_badgePanel, 1);
            hdr.Children.Add(_badgePanel);

            var rightHdr = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _txtClock = new TextBlock
            {
                Text = DateTime.Now.ToString("HH:mm:ss"),
                FontSize = 15,
                FontWeight = FontWeights.Black,
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            var hintTxt = new TextBlock
            {
                Text = "Double-click: Fullscreen  |  ESC: Close",
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                VerticalAlignment = VerticalAlignment.Center
            };
            rightHdr.Children.Add(_txtClock);
            rightHdr.Children.Add(hintTxt);
            Grid.SetColumn(rightHdr, 2);
            hdr.Children.Add(rightHdr);

            Grid.SetRow(hdr, 0);
            root.Children.Add(hdr);

            // TOP ROW: PVW | PGM
            var topGrid = new Grid();
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // PVW MONITOR
            _imgPvw = new Image { Stretch = Stretch.Uniform };
            _txtPvwLabel = new TextBlock
            {
                Text = "PREVIEW",
                FontSize = 13,
                FontWeight = FontWeights.Black,
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center
            };
            var pvwBox = BuildMonitorCard("PREVIEW (PVW)", Color.FromRgb(34, 197, 94), Color.FromRgb(20, 83, 45), _imgPvw, _txtPvwLabel);
            pvwBox.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount == 2)
                {
                    e.Handled = true;
                    _main.ExecutePvwTake(forceCut: true);
                }
            };
            Grid.SetColumn(pvwBox, 0);
            topGrid.Children.Add(pvwBox);

            // PGM MONITOR (Live VisualBrush of PgmPreviewGrid + L/R meters)
            var pgmContent = new Grid();
            pgmContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pgmContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            pgmContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });

            var pgmRect = new System.Windows.Shapes.Rectangle
            {
                Fill = new VisualBrush(_main.PgmPreviewGrid) { Stretch = Stretch.Uniform },
                SnapsToDevicePixels = true
            };
            Grid.SetColumn(pgmRect, 0);
            pgmContent.Children.Add(pgmRect);

            var metersGrid = new Grid();
            metersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            metersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
            metersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _meterL = new ProgressBar
            {
                Orientation = Orientation.Vertical,
                Minimum = 0,
                Maximum = 100,
                Foreground = new SolidColorBrush(Color.FromRgb(0, 230, 118)),
                Background = new SolidColorBrush(Color.FromRgb(20, 24, 34))
            };
            _meterR = new ProgressBar
            {
                Orientation = Orientation.Vertical,
                Minimum = 0,
                Maximum = 100,
                Foreground = new SolidColorBrush(Color.FromRgb(0, 230, 118)),
                Background = new SolidColorBrush(Color.FromRgb(20, 24, 34))
            };
            Grid.SetColumn(_meterL, 0);
            Grid.SetColumn(_meterR, 2);
            metersGrid.Children.Add(_meterL);
            metersGrid.Children.Add(_meterR);
            Grid.SetColumn(metersGrid, 2);
            pgmContent.Children.Add(metersGrid);

            _txtPgmLabel = new TextBlock
            {
                Text = "PROGRAM",
                FontSize = 13,
                FontWeight = FontWeights.Black,
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center
            };
            var pgmBox = BuildMonitorCard("PROGRAM (PGM)", Color.FromRgb(239, 68, 68), Color.FromRgb(127, 29, 29), pgmContent, _txtPgmLabel);
            Grid.SetColumn(pgmBox, 2);
            topGrid.Children.Add(pgmBox);

            Grid.SetRow(topGrid, 2);
            root.Children.Add(topGrid);

            // BOTTOM ROW: SOURCE GRID
            _sourceGrid = new UniformGrid { Columns = 5, Rows = 2 };
            Grid.SetRow(_sourceGrid, 4);
            root.Children.Add(_sourceGrid);

            Content = root;

            KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape || e.Key == Key.F12)
                {
                    e.Handled = true;
                    Close();
                }
                else if (e.Key == Key.Space)
                {
                    e.Handled = true;
                    _main.ExecutePvwTake(forceCut: false);
                }
            };

            MouseDoubleClick += (_, e) =>
            {
                if (e.OriginalSource is FrameworkElement fe && fe.DataContext is int) return;
                e.Handled = true;
                ToggleWindowFullscreen();
            };

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _timer.Tick += (_, __) => RefreshState();
            _timer.Start();
            RefreshState();

            Closed += (_, __) => _timer.Stop();
        }

        private void ToggleWindowFullscreen()
        {
            _isFullscreen = !_isFullscreen;
            if (_isFullscreen)
            {
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                WindowState = WindowState.Maximized;
                Topmost = true;
            }
            else
            {
                Topmost = false;
                WindowState = WindowState.Normal;
                WindowStyle = WindowStyle.SingleBorderWindow;
                ResizeMode = ResizeMode.CanResize;
            }
        }

        private static Border BuildMonitorCard(string badge, Color borderCol, Color headerBg, UIElement content, TextBlock labelTxt)
        {
            var outer = new Border
            {
                BorderBrush = new SolidColorBrush(borderCol),
                BorderThickness = new Thickness(2.5),
                CornerRadius = new CornerRadius(6),
                Background = Brushes.Black
            };
            var g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });

            Grid.SetRow(content, 0);
            g.Children.Add(content);

            var bar = new Border
            {
                Background = new SolidColorBrush(headerBg),
                Padding = new Thickness(10, 0, 10, 0)
            };
            var barGrid = new Grid();
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var badgeTxt = new TextBlock
            {
                Text = badge,
                FontSize = 11,
                FontWeight = FontWeights.Black,
                Foreground = new SolidColorBrush(borderCol),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(badgeTxt, 0);
            Grid.SetColumn(labelTxt, 2);
            barGrid.Children.Add(badgeTxt);
            barGrid.Children.Add(labelTxt);
            bar.Child = barGrid;

            Grid.SetRow(bar, 1);
            g.Children.Add(bar);
            outer.Child = g;
            return outer;
        }

        private void RefreshState()
        {
            _txtClock.Text = DateTime.Now.ToString("HH:mm:ss");
            _imgPvw.Source = _main.PreviewPvw?.Source;
            _txtPvwLabel.Text = string.IsNullOrEmpty(_main.TxtPvwSourceNumber?.Text)
                ? (_main.TxtPvwSourceName?.Text ?? "Color Bars")
                : $"{_main.TxtPvwSourceNumber.Text}  {_main.TxtPvwSourceName?.Text}";
            _txtPgmLabel.Text = string.IsNullOrEmpty(_main.TxtPgmSourceNumber?.Text)
                ? (_main.TxtPgmActiveSource?.Text ?? "Color Bars")
                : $"#{_main.TxtPgmSourceNumber.Text}  {_main.TxtPgmActiveSource?.Text}";

            if (_main.AudioOutputL != null) _meterL.Value = _main.AudioOutputL.Value;
            if (_main.AudioOutputR != null) _meterR.Value = _main.AudioOutputR.Value;

            RefreshOutputBadges();
            RefreshSourceGrid();
        }

        private void RefreshOutputBadges()
        {
            _badgePanel.Children.Clear();
            void addBadge(string label, bool active)
            {
                var b = new Border
                {
                    Background = new SolidColorBrush(active ? Color.FromRgb(185, 28, 28) : Color.FromRgb(24, 30, 44)),
                    BorderBrush = new SolidColorBrush(active ? Color.FromRgb(248, 113, 113) : Color.FromRgb(51, 65, 85)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(7, 2, 7, 2),
                    Margin = new Thickness(3, 0, 3, 0),
                    Child = new TextBlock
                    {
                        Text = label,
                        FontSize = 10.5,
                        FontWeight = FontWeights.Bold,
                        Foreground = active ? Brushes.White : new SolidColorBrush(Color.FromRgb(148, 163, 184))
                    }
                };
                _badgePanel.Children.Add(b);
            }

            addBadge("REC", MainWindow.LclRecorder?.IsRecording == true);
            addBadge(MainWindow.IsoRecorder?.IsRecording == true ? $"ISO: {MainWindow.IsoRecordingSourceKey}" : "ISO", MainWindow.IsoRecorder?.IsRecording == true);
            addBadge("YT1", MainWindow.YtStreamer?.IsStreaming == true);
            addBadge("YT2", MainWindow.YtStreamer2?.IsStreaming == true);
            addBadge("FB", MainWindow.FbStreamer?.IsStreaming == true);
            addBadge("NDI", MainWindow.NdiOut?.IsRunning == true);
            addBadge("SRT", MainWindow.SrtOut?.IsStreaming == true);
        }

        private void RefreshSourceGrid()
        {
            var cells = _main.GetMultiviewerSourceCells();
            int count = cells.Count;
            int cols = count <= 4 ? 4 : (count <= 8 ? 4 : (count <= 10 ? 5 : 6));
            int rows = Math.Max(1, (int)Math.Ceiling(count / (double)cols));
            if (_sourceGrid.Columns != cols) _sourceGrid.Columns = cols;
            if (_sourceGrid.Rows != rows) _sourceGrid.Rows = rows;

            if (_sourceGrid.Children.Count != count)
            {
                _sourceGrid.Children.Clear();
                _cellCache.Clear();
                for (int i = 0; i < count; i++)
                {
                    int srcNum = cells[i].Number;
                    var img = new Image { Stretch = Stretch.Uniform };
                    var lbl = new TextBlock
                    {
                        FontSize = 11.5,
                        FontWeight = FontWeights.Bold,
                        Foreground = Brushes.White,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    var numTxt = new TextBlock
                    {
                        FontSize = 11,
                        FontWeight = FontWeights.Black,
                        Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253)),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    var numBadge = new Border
                    {
                        Background = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
                        BorderBrush = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(3),
                        Padding = new Thickness(5, 0, 5, 0),
                        Margin = new Thickness(0, 0, 6, 0),
                        Child = numTxt
                    };

                    var footer = new Border
                    {
                        Background = new SolidColorBrush(Color.FromRgb(20, 26, 38)),
                        Padding = new Thickness(6, 2, 6, 2)
                    };
                    var fg = new Grid();
                    fg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    Grid.SetColumn(numBadge, 0);
                    Grid.SetColumn(lbl, 1);
                    fg.Children.Add(numBadge);
                    fg.Children.Add(lbl);
                    footer.Child = fg;

                    var cellGrid = new Grid();
                    cellGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                    cellGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(24) });
                    Grid.SetRow(img, 0);
                    Grid.SetRow(footer, 1);
                    cellGrid.Children.Add(img);
                    cellGrid.Children.Add(footer);

                    var box = new Border
                    {
                        Margin = new Thickness(3),
                        BorderThickness = new Thickness(2),
                        CornerRadius = new CornerRadius(5),
                        Background = Brushes.Black,
                        Cursor = Cursors.Hand,
                        DataContext = srcNum,
                        Child = cellGrid
                    };
                    box.MouseLeftButtonDown += (_, e) =>
                    {
                        if (box.DataContext is int n)
                        {
                            e.Handled = true;
                            _main.SwitchToSourceByNumber(n);
                        }
                    };

                    _cellCache[i] = (box, img, lbl, numBadge);
                    _sourceGrid.Children.Add(box);
                }
            }

            for (int i = 0; i < count; i++)
            {
                var c = cells[i];
                var (box, img, lbl, numBadge) = _cellCache[i];
                box.DataContext = c.Number;
                if (!ReferenceEquals(img.Source, c.Preview)) img.Source = c.Preview;
                lbl.Text = c.Name;
                if (numBadge.Child is TextBlock nt) nt.Text = c.Number.ToString();

                Color bCol = c.IsPgm
                    ? Color.FromRgb(239, 68, 68)
                    : (c.IsPvw ? Color.FromRgb(34, 197, 94) : Color.FromRgb(42, 52, 74));
                box.BorderBrush = new SolidColorBrush(bCol);
            }
        }
    }
}
