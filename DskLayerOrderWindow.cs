using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;
using Point = System.Windows.Point;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Manages bottom-to-top DSK overlay compositing order across DeckLink UYVY, BGRA, PGM preview, and PVW DSK preview.
    /// Zero allocations on the 50/60 fps render thread via a lock-free volatile array snapshot.
    /// </summary>
    public static class DskLayerOrderManager
    {
        public static readonly string[] WidgetKeys =
        {
            "Breaking",
            "Ticker",
            "Clock",
            "LowerThird",
            "Scoreboard",
            "Live",
            "Location",
            "Captions",
            "Qr",
            "Credits",
            "Teleprompter"
        };

        public static readonly string[] DefaultOrder =
        {
            "PiP",
            "Visualizer",
            "NdiCg",
            "OmtCg",
            "FsCg",
            "HtmlCg",
            "FillKey",
            "Logo",
            "LocalCg",
            "Breaking",
            "Ticker",
            "Clock",
            "LowerThird",
            "Scoreboard",
            "Live",
            "Location",
            "Captions",
            "Qr",
            "Credits",
            "Teleprompter",
            "Telestrator"
        };

        /// <summary>Bottom-to-top draw order (index 0 = bottommost, last = topmost on air).</summary>
        public static volatile string[] CurrentOrder = (string[])DefaultOrder.Clone();

        public static string GetDisplayName(string key) => key switch
        {
            "PiP" => "PiP Overlay",
            "Visualizer" => "Audio Visualizer (EQ)",
            "NdiCg" => "NDI CG Overlay",
            "OmtCg" => "OMT CG Overlay",
            "FsCg" => "R3 FrameServer CG Overlay",
            "HtmlCg" => "HTML CG Overlay",
            "FillKey" => "Fill + Key DSK (DeckLink)",
            "Logo" => "Channel Logo / Bug",
            "LocalCg" => "Local CG Pages",
            "Breaking" => "Breaking News Banner",
            "Ticker" => "Scrolling Ticker Bar",
            "Clock" => "Clock / Timer Pill",
            "LowerThird" => "Lower Third (L3RD)",
            "Scoreboard" => "Sports Scoreboard",
            "Live" => "LIVE Badge",
            "Location" => "Location Band",
            "Captions" => "Live Captions (CC)",
            "Qr" => "QR Code Overlay",
            "Credits" => "Credits Roll DSK",
            "Teleprompter" => "Teleprompter (PGM)",
            "Telestrator" => "Live Telestrator (DRAW)",
            _ => key
        };

        public static string[] Normalize(IEnumerable<string>? saved)
        {
            var result = new List<string>(DefaultOrder.Length);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (saved != null)
            {
                foreach (var item in saved)
                {
                    if (string.IsNullOrWhiteSpace(item)) continue;
                    string trimmed = item.Trim();
                    // Backward compatibility: expand legacy "Widgets" group in-place
                    if (string.Equals(trimmed, "Widgets", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var wk in WidgetKeys)
                            if (seen.Add(wk)) result.Add(wk);
                        continue;
                    }
                    string? canonical = DefaultOrder.FirstOrDefault(k => string.Equals(k, trimmed, StringComparison.OrdinalIgnoreCase));
                    if (canonical != null && seen.Add(canonical))
                        result.Add(canonical);
                }
            }
            foreach (var k in DefaultOrder)
            {
                if (seen.Add(k)) result.Add(k);
            }
            return result.ToArray();
        }

        public static void SetOrder(IEnumerable<string>? orderBottomToTop)
        {
            CurrentOrder = Normalize(orderBottomToTop);
        }
    }

    /// <summary>
    /// Floating live DSK Layer Order / Priority editor (Top = Front / Highest Priority, Bottom = Back).
    /// Supports drag-and-drop reordering, Up/Down/Top/Bottom buttons, live ON AIR indicators, and quick presets.
    /// </summary>
    public sealed class DskLayerOrderWindow : Window
    {
        private readonly Func<string, bool> _isLayerLive;
        private readonly Action _onOrderChanged;
        private readonly ListBox _listBox;
        private readonly DispatcherTimer _tallyTimer;
        private readonly List<string> _topToBottom = new();
        private Point _dragStartPt;
        private int _dragSrcIdx = -1;

        public DskLayerOrderWindow(Window owner, Func<string, bool> isLayerLive, Action onOrderChanged)
        {
            Owner = owner;
            _isLayerLive = isLayerLive;
            _onOrderChanged = onOrderChanged;

            Title = "DSK Layer Order / Priority";
            Width = 520;
            Height = Math.Min(760, SystemParameters.WorkArea.Height - 40);
            MinWidth = 480;
            MinHeight = 520;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            Background = new SolidColorBrush(Color.FromRgb(15, 23, 42));
            Foreground = Brushes.White;

            // Load current order (UI displays Top/Front first, Bottom/Back last)
            _topToBottom.AddRange(DskLayerOrderManager.CurrentOrder.Reverse());

            var root = new DockPanel { Margin = new Thickness(12) };

            var header = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            header.Children.Add(new TextBlock
            {
                Text = "⇅ DSK LAYER ORDER (TOP = FRONT / ON TOP)",
                FontSize = 12, FontWeight = FontWeights.Black,
                Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252))
            });
            header.Children.Add(new TextBlock
            {
                Text = "Drag rows or use buttons to change priority live across SDI, BGRA, PGM & PVW.",
                FontSize = 10.5, Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                Margin = new Thickness(0, 2, 0, 0)
            });
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            // Quick presets bar
            var presetBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            Button MakeBtn(string text, byte r, byte g, byte b, Action click)
            {
                var btn = new Button
                {
                    Content = text, Height = 24, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 5, 4),
                    Background = new SolidColorBrush(Color.FromRgb(r, g, b)), Foreground = Brushes.White,
                    FontSize = 10.5, FontWeight = FontWeights.SemiBold, BorderThickness = new Thickness(0), Cursor = Cursors.Hand
                };
                btn.Click += (_, __) => click();
                return btn;
            }
            presetBar.Children.Add(MakeBtn("↺ Default", 51, 65, 85, () =>
            {
                _topToBottom.Clear();
                _topToBottom.AddRange(DskLayerOrderManager.DefaultOrder.Reverse());
                CommitOrder();
            }));
            presetBar.Children.Add(MakeBtn("★ Logo Always Top", 37, 99, 235, () => MoveKeyToTop("Logo")));
            presetBar.Children.Add(MakeBtn("★ Fill+Key On Top", 124, 58, 237, () => MoveKeyToTop("FillKey")));
            presetBar.Children.Add(MakeBtn("★ Local CG On Top", 14, 116, 144, () => MoveKeyToTop("LocalCg")));
            DockPanel.SetDock(presetBar, Dock.Top);
            root.Children.Add(presetBar);

            // Bottom move controls + Close
            var bottomBar = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var btnClose = MakeBtn("Close", 51, 65, 85, Close);
            btnClose.Width = 72;
            btnClose.Margin = new Thickness(0);
            DockPanel.SetDock(btnClose, Dock.Right);
            bottomBar.Children.Add(btnClose);

            var moveBtns = new StackPanel { Orientation = Orientation.Horizontal };
            moveBtns.Children.Add(MakeBtn("⤒ Top", 30, 64, 175, () => MoveSelectedTo(0)));
            moveBtns.Children.Add(MakeBtn("▲ Up", 51, 65, 85, () => MoveSelectedBy(-1)));
            moveBtns.Children.Add(MakeBtn("▼ Down", 51, 65, 85, () => MoveSelectedBy(1)));
            moveBtns.Children.Add(MakeBtn("⤓ Bottom", 30, 64, 175, () => MoveSelectedTo(_topToBottom.Count - 1)));
            bottomBar.Children.Add(moveBtns);
            DockPanel.SetDock(bottomBar, Dock.Bottom);
            root.Children.Add(bottomBar);

            _listBox = new ListBox
            {
                Background = new SolidColorBrush(Color.FromRgb(11, 15, 25)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                BorderThickness = new Thickness(1),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                AllowDrop = true
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(_listBox, ScrollBarVisibility.Disabled);
            _listBox.PreviewMouseLeftButtonDown += ListBox_PreviewMouseLeftButtonDown;
            _listBox.PreviewMouseMove += ListBox_PreviewMouseMove;
            _listBox.DragOver += (_, e) => { e.Effects = DragDropEffects.Move; e.Handled = true; };
            _listBox.Drop += ListBox_Drop;
            root.Children.Add(_listBox);

            Content = root;
            RebuildList(0);

            _tallyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _tallyTimer.Tick += (_, __) => RefreshTalliesInPlace();
            _tallyTimer.Start();
            Closed += (_, __) => _tallyTimer.Stop();
        }

        private void MoveKeyToTop(string key)
        {
            int idx = _topToBottom.FindIndex(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return;
            string item = _topToBottom[idx];
            _topToBottom.RemoveAt(idx);
            _topToBottom.Insert(0, item);
            CommitOrder(0);
        }

        private void MoveSelectedBy(int delta)
        {
            int idx = _listBox.SelectedIndex;
            if (idx < 0) return;
            int target = Math.Clamp(idx + delta, 0, _topToBottom.Count - 1);
            if (target == idx) return;
            string item = _topToBottom[idx];
            _topToBottom.RemoveAt(idx);
            _topToBottom.Insert(target, item);
            CommitOrder(target);
        }

        private void MoveSelectedTo(int target)
        {
            int idx = _listBox.SelectedIndex;
            if (idx < 0) return;
            target = Math.Clamp(target, 0, _topToBottom.Count - 1);
            if (target == idx) return;
            string item = _topToBottom[idx];
            _topToBottom.RemoveAt(idx);
            _topToBottom.Insert(target, item);
            CommitOrder(target);
        }

        private void CommitOrder(int selectIdx = -1)
        {
            DskLayerOrderManager.SetOrder(_topToBottom.AsEnumerable().Reverse());
            _onOrderChanged();
            RebuildList(selectIdx >= 0 ? selectIdx : _listBox.SelectedIndex);
        }

        private readonly List<(string Key, TextBlock Tally, TextBlock Label)> _rowRefs = new();
        private bool _isDragging;

        private void RefreshTalliesInPlace()
        {
            if (_isDragging) return;
            for (int i = 0; i < _rowRefs.Count; i++)
            {
                var (key, tally, label) = _rowRefs[i];
                bool live = _isLayerLive(key);
                string wantText = live ? "● ON AIR" : "";
                if (tally.Text != wantText) tally.Text = wantText;
                var wantWeight = live ? FontWeights.Bold : FontWeights.SemiBold;
                if (label.FontWeight != wantWeight) label.FontWeight = wantWeight;
            }
        }

        private void RebuildList(int keepSelIdx)
        {
            _listBox.Items.Clear();
            _rowRefs.Clear();
            for (int i = 0; i < _topToBottom.Count; i++)
            {
                string key = _topToBottom[i];
                bool live = _isLayerLive(key);

                var row = new DockPanel { Margin = new Thickness(4, 2, 4, 2) };
                var rank = new TextBlock
                {
                    Text = i == 0 ? "TOP" : (i == _topToBottom.Count - 1 ? "BOT" : $"#{i + 1}"),
                    Width = 34,
                    FontSize = 9.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(i == 0 ? Color.FromRgb(56, 189, 248) : Color.FromRgb(100, 116, 139)),
                    VerticalAlignment = VerticalAlignment.Center
                };
                DockPanel.SetDock(rank, Dock.Left);
                row.Children.Add(rank);

                var tally = new TextBlock
                {
                    Text = live ? "● ON AIR" : "",
                    FontSize = 9.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(Color.FromRgb(74, 222, 128)),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 2, 0)
                };
                DockPanel.SetDock(tally, Dock.Right);
                row.Children.Add(tally);

                var label = new TextBlock
                {
                    Text = "☰  " + DskLayerOrderManager.GetDisplayName(key),
                    FontSize = 11.5,
                    FontWeight = live ? FontWeights.Bold : FontWeights.SemiBold,
                    Foreground = Brushes.White,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                row.Children.Add(label);
                _rowRefs.Add((key, tally, label));

                _listBox.Items.Add(new ListBoxItem { Content = row, Tag = key, Cursor = Cursors.SizeNS });
            }

            if (keepSelIdx >= 0 && keepSelIdx < _listBox.Items.Count)
                _listBox.SelectedIndex = keepSelIdx;
        }

        private void ListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _dragStartPt = e.GetPosition(_listBox);
            _dragSrcIdx = GetItemIndexAtPoint(_dragStartPt);
        }

        private void ListBox_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _dragSrcIdx < 0) return;
            Point cur = e.GetPosition(_listBox);
            if (Math.Abs(cur.Y - _dragStartPt.Y) > 6)
            {
                _isDragging = true;
                try
                {
                    DragDrop.DoDragDrop(_listBox, _dragSrcIdx, DragDropEffects.Move);
                }
                finally
                {
                    _isDragging = false;
                    _dragSrcIdx = -1;
                }
            }
        }

        private void ListBox_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(typeof(int))) return;
            int srcIdx = (int)e.Data.GetData(typeof(int));
            int dstIdx = GetItemIndexAtPoint(e.GetPosition(_listBox));
            if (dstIdx < 0) dstIdx = _topToBottom.Count - 1;
            if (srcIdx < 0 || srcIdx >= _topToBottom.Count || srcIdx == dstIdx) return;

            string item = _topToBottom[srcIdx];
            _topToBottom.RemoveAt(srcIdx);
            _topToBottom.Insert(dstIdx, item);
            CommitOrder(dstIdx);
        }

        private int GetItemIndexAtPoint(Point pt)
        {
            for (int i = 0; i < _listBox.Items.Count; i++)
            {
                if (_listBox.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem lbi)
                {
                    var topLeft = lbi.TranslatePoint(new Point(0, 0), _listBox);
                    if (pt.Y >= topLeft.Y && pt.Y <= topLeft.Y + lbi.ActualHeight)
                        return i;
                }
            }
            return -1;
        }
    }
}

