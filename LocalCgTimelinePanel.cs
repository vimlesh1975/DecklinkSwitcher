using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;
using Rectangle = System.Windows.Shapes.Rectangle;
using Point = System.Windows.Point;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Collapsible keyframe timeline dock for LocalCgDesignerWindow.
    /// Starts collapsed by default so existing CG workflow is completely undisturbed.
    /// </summary>
    public sealed class LocalCgTimelinePanel : Border
    {
        private readonly Func<CgPage> _getPage;
        private readonly Func<CgElement?> _getSelectedElement;
        private readonly Action<int> _selectElementIndex;
        private readonly Action<double?> _onScrubTimeMs; // null = exit scrub / normal edit mode
        private readonly Action _onKeyframesMutated;

        private readonly Button _btnExpand;
        private readonly TextBlock _txtHeaderSummary;
        private readonly Grid _bodyGrid;
        private readonly Button _btnPlay;
        private readonly ToggleButton _btnAutoKey;
        private readonly CheckBox _chkLoop;
        private readonly TextBox _txtDuration;
        private readonly TextBox _txtHold;
        private readonly ComboBox _cmbEasing;
        private readonly TextBlock _txtTimecode;
        private readonly StackPanel _trackLabels;
        private readonly Canvas _trackCanvas;

        private bool _isExpanded;
        private bool _isPlaying;
        private double _playheadMs;
        private long _playLastTick;
        private readonly DispatcherTimer _playTimer;

        private CgElement? _selectedKfElement;
        private CgKeyframe? _selectedKf;
        private bool _draggingPlayhead;
        private bool _draggingKf;
        private bool _updatingControls;

        private static List<CgKeyframe>? _copiedKeyframes;
        private static double _copiedBaseX, _copiedBaseY, _copiedBaseW = 100, _copiedBaseH = 100;

        private const double RulerH = 22.0;
        private const double RowH = 22.0;

        public bool IsExpanded => _isExpanded;
        public bool IsPlaying => _isPlaying;
        public bool AutoKeyEnabled => _isExpanded && _btnAutoKey.IsChecked == true;
        public double PlayheadMs => _playheadMs;

        public LocalCgTimelinePanel(
            Func<CgPage> getPage,
            Func<CgElement?> getSelectedElement,
            Action<int> selectElementIndex,
            Action<double?> onScrubTimeMs,
            Action onKeyframesMutated)
        {
            _getPage = getPage;
            _getSelectedElement = getSelectedElement;
            _selectElementIndex = selectElementIndex;
            _onScrubTimeMs = onScrubTimeMs;
            _onKeyframesMutated = onKeyframesMutated;

            Background = new SolidColorBrush(Color.FromRgb(18, 24, 38));
            BorderBrush = new SolidColorBrush(Color.FromRgb(56, 72, 102));
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(6);
            Padding = new Thickness(6, 4, 6, 4);
            Margin = new Thickness(0, 6, 0, 0);

            var stack = new StackPanel();

            // Collapsible header bar (always visible, thin when collapsed)
            var header = new DockPanel { Cursor = Cursors.Hand, Background = Brushes.Transparent };
            _btnExpand = new Button
            {
                Content = "▸",
                Width = 22, Height = 18, Padding = new Thickness(0),
                FontSize = 11, FontWeight = FontWeights.Bold,
                Background = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
                Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253)),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            _btnExpand.Click += (_, e) => { e.Handled = true; ToggleExpanded(); };
            DockPanel.SetDock(_btnExpand, Dock.Right);
            header.Children.Add(_btnExpand);

            _txtHeaderSummary = new TextBlock
            {
                Text = "🎬 TIMELINE ANIMATION  (collapsed — click to open keyframe editor)",
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253)),
                VerticalAlignment = VerticalAlignment.Center
            };
            header.Children.Add(_txtHeaderSummary);
            header.MouseLeftButtonUp += (_, __) => ToggleExpanded();
            stack.Children.Add(header);

            // Body (collapsed by default)
            _bodyGrid = new Grid { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0), Height = 172 };
            _bodyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _bodyGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // Transport + Keyframe controls bar
            var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 5), VerticalAlignment = VerticalAlignment.Center };
            Button MakeBtn(string text, byte r, byte g, byte b, RoutedEventHandler click, string? tip = null)
            {
                var btn = new Button
                {
                    Content = text, Height = 22, Padding = new Thickness(7, 0, 7, 0), Margin = new Thickness(0, 0, 4, 2),
                    Background = new SolidColorBrush(Color.FromRgb(r, g, b)),
                    Foreground = Brushes.White, FontSize = 10, FontWeight = FontWeights.SemiBold,
                    BorderThickness = new Thickness(0), Cursor = Cursors.Hand, ToolTip = tip
                };
                btn.Click += click;
                return btn;
            }

            toolbar.Children.Add(MakeBtn("⏮", 51, 65, 85, (_, __) => SeekTo(0), "Jump to 0.00s"));
            _btnPlay = MakeBtn("▶ Play", 22, 163, 74, (_, __) => TogglePlay(), "Play / Pause timeline preview");
            toolbar.Children.Add(_btnPlay);
            toolbar.Children.Add(MakeBtn("■", 51, 65, 85, (_, __) => StopPlayback(), "Stop & return to edit pose"));

            toolbar.Children.Add(MakeBtn("◆ +Key", 37, 99, 235, (_, __) => AddKeyframeAtPlayhead(), "Insert/update keyframe for selected element at playhead"));
            toolbar.Children.Add(MakeBtn("✕ -Key", 127, 29, 29, (_, __) => DeleteSelectedKeyframe(), "Delete selected keyframe (or keyframe at playhead)"));
            toolbar.Children.Add(MakeBtn("🗑 Clear", 71, 85, 105, (_, __) => ClearAllKeyframesOnPage(), "Clear all timeline keyframes on this page and use standard page animation"));
            toolbar.Children.Add(MakeBtn("📋 Copy", 51, 65, 85, (_, __) => CopySelectedElementKeyframes(), "Copy keyframes from selected element"));
            toolbar.Children.Add(MakeBtn("📌 Paste", 14, 116, 144, (_, __) => PasteKeyframesToSelectedElement(), "Paste copied keyframes onto selected element (preserves relative motion)"));
            toolbar.Children.Add(MakeBtn("◀ -100", 51, 65, 85, (_, __) => ShiftSelectedElementKeyframes(-100), "Shift all keyframes on selected element 100ms earlier"));
            toolbar.Children.Add(MakeBtn("▶ +100", 51, 65, 85, (_, __) => ShiftSelectedElementKeyframes(100), "Shift all keyframes on selected element 100ms later"));

            _btnAutoKey = new ToggleButton
            {
                Content = "● Auto-Key", Height = 22, Padding = new Thickness(7, 0, 7, 0), Margin = new Thickness(0, 0, 6, 2),
                Background = new SolidColorBrush(Color.FromRgb(51, 65, 85)), Foreground = Brushes.White,
                FontSize = 10, FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                ToolTip = "When ON, moving/resizing an element on canvas automatically records a keyframe at playhead"
            };
            _btnAutoKey.Checked += (_, __) => _btnAutoKey.Background = new SolidColorBrush(Color.FromRgb(185, 28, 28));
            _btnAutoKey.Unchecked += (_, __) => _btnAutoKey.Background = new SolidColorBrush(Color.FromRgb(51, 65, 85));
            toolbar.Children.Add(_btnAutoKey);

            _cmbEasing = new ComboBox { Width = 106, Height = 22, FontSize = 10, Margin = new Thickness(0, 0, 6, 2), ToolTip = "Easing curve for selected/new keyframe" };
            foreach (var ez in CgPage.EasingTypes) _cmbEasing.Items.Add(ez);
            _cmbEasing.SelectedItem = "EaseInOutCubic";
            _cmbEasing.SelectionChanged += (_, __) =>
            {
                if (_updatingControls || _selectedKf == null) return;
                _selectedKf.Easing = _cmbEasing.SelectedItem?.ToString() ?? "EaseInOutCubic";
                _onKeyframesMutated();
            };
            toolbar.Children.Add(_cmbEasing);

            toolbar.Children.Add(new TextBlock { Text = "Dur(ms):", FontSize = 10, Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 3, 2) });
            _txtDuration = MakeNumBox("5000", 48);
            _txtDuration.LostFocus += (_, __) => ApplyPageTimelineSettings();
            toolbar.Children.Add(_txtDuration);

            toolbar.Children.Add(new TextBlock { Text = "Hold(ms):", FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(192, 132, 252)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 3, 2) });
            _txtHold = MakeNumBox("0", 46);
            _txtHold.ToolTip = "0 = no hold. Set e.g. 1500ms so ON AIR plays 0→1500ms, holds, and OFF AIR plays 1500ms→End.";
            _txtHold.LostFocus += (_, __) => ApplyPageTimelineSettings();
            toolbar.Children.Add(_txtHold);

            _chkLoop = new CheckBox { Content = "Loop", Foreground = Brushes.LightGray, FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 8, 2) };
            _chkLoop.Checked += (_, __) => ApplyPageTimelineSettings();
            _chkLoop.Unchecked += (_, __) => ApplyPageTimelineSettings();
            toolbar.Children.Add(_chkLoop);

            _txtTimecode = new TextBlock
            {
                Text = "0.00s / 5.00s",
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 2)
            };
            toolbar.Children.Add(_txtTimecode);

            Grid.SetRow(toolbar, 0);
            _bodyGrid.Children.Add(toolbar);

            // Track area: left labels + right interactive keyframe canvas
            var trackScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Background = new SolidColorBrush(Color.FromRgb(11, 15, 24))
            };
            var trackGrid = new Grid();
            trackGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
            trackGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _trackLabels = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
            Grid.SetColumn(_trackLabels, 0);
            trackGrid.Children.Add(_trackLabels);

            _trackCanvas = new Canvas
            {
                Background = new SolidColorBrush(Color.FromRgb(14, 19, 30)),
                ClipToBounds = true,
                MinHeight = 110,
                VerticalAlignment = VerticalAlignment.Top
            };
            _trackCanvas.SizeChanged += (_, __) => RedrawTracks();
            _trackCanvas.MouseLeftButtonDown += TrackCanvas_MouseDown;
            _trackCanvas.MouseMove += TrackCanvas_MouseMove;
            _trackCanvas.MouseLeftButtonUp += TrackCanvas_MouseUp;
            Grid.SetColumn(_trackCanvas, 1);
            trackGrid.Children.Add(_trackCanvas);

            trackScroll.Content = trackGrid;
            var trackBorder = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(42, 52, 74)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Child = trackScroll
            };
            Grid.SetRow(trackBorder, 1);
            _bodyGrid.Children.Add(trackBorder);

            stack.Children.Add(_bodyGrid);
            Child = stack;

            _playTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _playTimer.Tick += PlayTimer_Tick;
        }

        private static TextBox MakeNumBox(string text, double width) => new()
        {
            Text = text, Width = width, Height = 22, FontSize = 10,
            Background = new SolidColorBrush(Color.FromRgb(12, 16, 25)), Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
            VerticalContentAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 2, 2)
        };

        public void ToggleExpanded()
        {
            _isExpanded = !_isExpanded;
            _bodyGrid.Visibility = _isExpanded ? Visibility.Visible : Visibility.Collapsed;
            _btnExpand.Content = _isExpanded ? "▾" : "▸";
            if (!_isExpanded) StopPlayback();
            Refresh();
        }

        public void StopPlayback()
        {
            _isPlaying = false;
            _playTimer.Stop();
            _btnPlay.Content = "▶ Play";
            _btnPlay.Background = new SolidColorBrush(Color.FromRgb(22, 163, 74));
            _onScrubTimeMs(null);
        }

        public void StartPlaybackFromZero()
        {
            _playheadMs = 0;
            _isPlaying = true;
            _playLastTick = Environment.TickCount64;
            _btnPlay.Content = "⏸ Pause";
            _btnPlay.Background = new SolidColorBrush(Color.FromRgb(217, 119, 6));
            _onScrubTimeMs(0);
            Refresh();
            _playTimer.Start();
        }

        public void RecordAutoKeyIfEnabled(CgElement? el)
        {
            if (!AutoKeyEnabled || el == null) return;
            string easing = _cmbEasing.SelectedItem?.ToString() ?? "EaseInOutCubic";
            _selectedKfElement = el;
            _selectedKf = LocalCgTimeline.AddOrUpdateKeyframe(el, (int)Math.Round(_playheadMs), easing);
            RedrawTracks();
            UpdateHeaderSummary();
        }

        public void Refresh()
        {
            var page = _getPage();
            _updatingControls = true;
            _txtDuration.Text = Math.Max(500, page.TimelineDurationMs).ToString();
            _txtHold.Text = Math.Max(0, page.TimelineHoldMs).ToString();
            _chkLoop.IsChecked = page.TimelineLoop;
            _playheadMs = Math.Clamp(_playheadMs, 0, Math.Max(500, page.TimelineDurationMs));
            _txtTimecode.Text = $"{_playheadMs / 1000.0:0.00}s / {Math.Max(500, page.TimelineDurationMs) / 1000.0:0.00}s";
            _updatingControls = false;

            UpdateHeaderSummary();
            if (_isExpanded) RedrawTracks();
        }

        private void UpdateHeaderSummary()
        {
            var page = _getPage();
            int totalKfs = page.Elements.Sum(e => e.Keyframes?.Count ?? 0);
            if (_isExpanded)
            {
                _txtHeaderSummary.Text = totalKfs > 0
                    ? $"🎬 TIMELINE ANIMATION  •  {totalKfs} keyframe{(totalKfs == 1 ? "" : "s")} ({page.TimelineDurationMs / 1000.0:0.#}s{(page.TimelineHoldMs > 0 ? $" • Hold @{page.TimelineHoldMs / 1000.0:0.#}s" : "")})"
                    : "🎬 TIMELINE ANIMATION  •  Click '◆ +Key' to add keyframes for the selected element";
            }
            else
            {
                _txtHeaderSummary.Text = totalKfs > 0
                    ? $"🎬 TIMELINE ANIMATION  •  {totalKfs} keyframes active  (click to expand)"
                    : "🎬 TIMELINE ANIMATION  (collapsed — click to open keyframe editor)";
            }
        }

        private void ApplyPageTimelineSettings()
        {
            if (_updatingControls) return;
            var page = _getPage();
            int dur = int.TryParse(_txtDuration.Text.Trim(), out int d) ? Math.Clamp(d, 500, 60000) : 5000;
            int hold = int.TryParse(_txtHold.Text.Trim(), out int h) ? Math.Clamp(h, 0, dur - 100) : 0;
            page.TimelineDurationMs = dur;
            page.TimelineHoldMs = hold;
            page.TimelineLoop = _chkLoop.IsChecked == true;
            _playheadMs = Math.Clamp(_playheadMs, 0, dur);
            _onKeyframesMutated();
            Refresh();
        }

        private void TogglePlay()
        {
            if (_isPlaying)
            {
                _isPlaying = false;
                _playTimer.Stop();
                _btnPlay.Content = "▶ Play";
                _btnPlay.Background = new SolidColorBrush(Color.FromRgb(22, 163, 74));
                return;
            }
            var page = _getPage();
            if (_playheadMs >= Math.Max(500, page.TimelineDurationMs) - 20)
                _playheadMs = 0;
            _isPlaying = true;
            _playLastTick = Environment.TickCount64;
            _btnPlay.Content = "⏸ Pause";
            _btnPlay.Background = new SolidColorBrush(Color.FromRgb(217, 119, 6));
            _playTimer.Start();
        }

        private void PlayTimer_Tick(object? sender, EventArgs e)
        {
            var page = _getPage();
            int dur = Math.Max(500, page.TimelineDurationMs);
            long now = Environment.TickCount64;
            double dt = Math.Clamp(now - _playLastTick, 1, 200);
            _playLastTick = now;

            _playheadMs += dt;
            if (_playheadMs >= dur)
            {
                if (page.TimelineLoop)
                    _playheadMs %= dur;
                else
                {
                    _playheadMs = dur;
                    TogglePlay();
                }
            }
            _txtTimecode.Text = $"{_playheadMs / 1000.0:0.00}s / {dur / 1000.0:0.00}s";
            _onScrubTimeMs(_playheadMs);
            RedrawTracks();
        }

        private void SeekTo(double ms)
        {
            var page = _getPage();
            int dur = Math.Max(500, page.TimelineDurationMs);
            _playheadMs = Math.Clamp(ms, 0, dur);
            _txtTimecode.Text = $"{_playheadMs / 1000.0:0.00}s / {dur / 1000.0:0.00}s";
            _onScrubTimeMs(_playheadMs);
            RedrawTracks();
        }

        private void AddKeyframeAtPlayhead()
        {
            var el = _getSelectedElement();
            if (el == null) return;
            string easing = _cmbEasing.SelectedItem?.ToString() ?? "EaseInOutCubic";
            _selectedKfElement = el;
            _selectedKf = LocalCgTimeline.AddOrUpdateKeyframe(el, (int)Math.Round(_playheadMs), easing);
            _onKeyframesMutated();
            Refresh();
        }

        private void DeleteSelectedKeyframe()
        {
            var page = _getPage();
            if (_selectedKfElement != null && _selectedKf != null)
            {
                _selectedKfElement.Keyframes.Remove(_selectedKf);
                _selectedKf = null;
            }
            else
            {
                var el = _getSelectedElement();
                if (el?.Keyframes != null && el.Keyframes.Count > 0)
                {
                    var near = el.Keyframes.OrderBy(k => Math.Abs(k.TimeMs - _playheadMs)).FirstOrDefault();
                    if (near != null && Math.Abs(near.TimeMs - _playheadMs) <= 150)
                        el.Keyframes.Remove(near);
                }
            }
            if (!page.HasTimeline) StopPlayback();
            _onKeyframesMutated();
            Refresh();
        }

        private void ClearAllKeyframesOnPage()
        {
            var page = _getPage();
            foreach (var el in page.Elements)
                el.Keyframes?.Clear();
            _selectedKfElement = null;
            _selectedKf = null;
            StopPlayback();
            _onKeyframesMutated();
            Refresh();
        }

        private void CopySelectedElementKeyframes()
        {
            var el = _getSelectedElement();
            if (el?.Keyframes == null || el.Keyframes.Count == 0) return;
            _copiedKeyframes = el.Keyframes.Select(k => k.Clone()).ToList();
            _copiedBaseX = el.X;
            _copiedBaseY = el.Y;
            _copiedBaseW = Math.Max(8.0, el.W);
            _copiedBaseH = Math.Max(8.0, el.H);
            _txtHeaderSummary.Text = $"🎬 TIMELINE ANIMATION  •  Copied {_copiedKeyframes.Count} keyframes from '{el.Name}'";
        }

        private void PasteKeyframesToSelectedElement()
        {
            var el = _getSelectedElement();
            if (el == null || _copiedKeyframes == null || _copiedKeyframes.Count == 0) return;
            el.Keyframes = _copiedKeyframes.Select(k =>
            {
                var c = k.Clone();
                c.X = Math.Round(el.X + (k.X - _copiedBaseX), 1);
                c.Y = Math.Round(el.Y + (k.Y - _copiedBaseY), 1);
                c.W = Math.Round(Math.Max(8.0, el.W * (k.W / _copiedBaseW)), 1);
                c.H = Math.Round(Math.Max(8.0, el.H * (k.H / _copiedBaseH)), 1);
                return c;
            }).ToList();
            el.Keyframes.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
            _selectedKfElement = el;
            _selectedKf = el.Keyframes.FirstOrDefault();
            _onKeyframesMutated();
            Refresh();
        }

        private void ShiftSelectedElementKeyframes(int deltaMs)
        {
            var el = _getSelectedElement();
            if (el?.Keyframes == null || el.Keyframes.Count == 0) return;
            var page = _getPage();
            int maxT = page.TimelineDurationMs;
            foreach (var k in el.Keyframes)
            {
                k.TimeMs = Math.Max(0, k.TimeMs + deltaMs);
                if (k.TimeMs > maxT) maxT = k.TimeMs;
            }
            if (maxT > page.TimelineDurationMs)
                page.TimelineDurationMs = Math.Min(60000, maxT);
            el.Keyframes.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
            _onKeyframesMutated();
            Refresh();
        }

        private void RedrawTracks()
        {
            var page = _getPage();
            int dur = Math.Max(500, page.TimelineDurationMs);
            double w = Math.Max(200, _trackCanvas.ActualWidth);
            int rows = page.Elements.Count;
            double totalH = Math.Max(110, RulerH + rows * RowH + 8);
            _trackCanvas.Height = totalH;

            _trackLabels.Children.Clear();
            _trackCanvas.Children.Clear();

            // Left ruler header spacer (exact RulerH height so every label aligns 1:1 with its track lane)
            _trackLabels.Children.Add(new Border
            {
                Height = RulerH,
                Padding = new Thickness(6, 0, 4, 0),
                Background = new SolidColorBrush(Color.FromRgb(22, 30, 46)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(32, 42, 62)),
                BorderThickness = new Thickness(0, 0, 1, 1),
                Child = new TextBlock
                {
                    Text = "LAYERS",
                    FontSize = 9,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                    VerticalAlignment = VerticalAlignment.Center
                }
            });

            // Ruler background & tick marks
            var rulerBg = new Rectangle { Width = w, Height = RulerH, Fill = new SolidColorBrush(Color.FromRgb(22, 30, 46)) };
            _trackCanvas.Children.Add(rulerBg);

            double stepMs = dur <= 3000 ? 500 : (dur <= 12000 ? 1000 : 2000);
            for (double t = 0; t <= dur; t += stepMs)
            {
                double x = (t / dur) * (w - 16) + 8;
                var tick = new Line { X1 = x, Y1 = 12, X2 = x, Y2 = totalH, Stroke = new SolidColorBrush(Color.FromArgb(45, 148, 163, 184)), StrokeThickness = 1 };
                _trackCanvas.Children.Add(tick);
                var lbl = new TextBlock { Text = $"{t / 1000.0:0.#}s", FontSize = 9, Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)) };
                Canvas.SetLeft(lbl, x + 2);
                Canvas.SetTop(lbl, 3);
                _trackCanvas.Children.Add(lbl);
            }

            // Hold point marker line
            if (page.TimelineHoldMs > 0 && page.TimelineHoldMs < dur)
            {
                double hx = (page.TimelineHoldMs / (double)dur) * (w - 16) + 8;
                var holdLine = new Line
                {
                    X1 = hx, Y1 = 0, X2 = hx, Y2 = totalH,
                    Stroke = new SolidColorBrush(Color.FromRgb(192, 132, 252)),
                    StrokeThickness = 1.8,
                    StrokeDashArray = new DoubleCollection { 4, 2 }
                };
                _trackCanvas.Children.Add(holdLine);
            }

            var selEl = _getSelectedElement();
            for (int row = 0; row < rows; row++)
            {
                int elIdx = rows - 1 - row; // top-most layer first
                var el = page.Elements[elIdx];
                double ry = RulerH + row * RowH;
                bool isSel = el == selEl;

                // Left label
                var lblBtn = new Border
                {
                    Height = RowH,
                    Padding = new Thickness(6, 0, 4, 0),
                    Background = new SolidColorBrush(isSel ? Color.FromRgb(30, 58, 138) : (row % 2 == 0 ? Color.FromRgb(16, 22, 34) : Color.FromRgb(13, 18, 28))),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(32, 42, 62)),
                    BorderThickness = new Thickness(0, 0, 1, 1),
                    Cursor = Cursors.Hand,
                    Child = new TextBlock
                    {
                        Text = el.Name, FontSize = 10, Foreground = Brushes.White,
                        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
                    }
                };
                int capturedIdx = elIdx;
                lblBtn.MouseLeftButtonDown += (_, __) => _selectElementIndex(capturedIdx);
                _trackLabels.Children.Add(lblBtn);

                // Row lane background
                var lane = new Rectangle
                {
                    Width = w, Height = RowH,
                    Fill = new SolidColorBrush(isSel ? Color.FromArgb(45, 59, 130, 246) : (row % 2 == 0 ? Color.FromRgb(16, 22, 34) : Color.FromRgb(13, 18, 28)))
                };
                Canvas.SetTop(lane, ry);
                _trackCanvas.Children.Add(lane);

                // Keyframe span bar & diamonds
                if (el.HasKeyframes)
                {
                    if (el.Keyframes.Count >= 2)
                    {
                        double x0 = (el.Keyframes[0].TimeMs / (double)dur) * (w - 16) + 8;
                        double x1 = (el.Keyframes[el.Keyframes.Count - 1].TimeMs / (double)dur) * (w - 16) + 8;
                        var bar = new Rectangle
                        {
                            Width = Math.Max(4, x1 - x0), Height = 5, RadiusX = 2, RadiusY = 2,
                            Fill = new SolidColorBrush(Color.FromArgb(140, 56, 189, 248))
                        };
                        Canvas.SetLeft(bar, x0);
                        Canvas.SetTop(bar, ry + RowH * 0.5 - 2.5);
                        _trackCanvas.Children.Add(bar);
                    }

                    foreach (var kf in el.Keyframes)
                    {
                        double kx = (kf.TimeMs / (double)dur) * (w - 16) + 8;
                        double ky = ry + RowH * 0.5;
                        bool kfSel = kf == _selectedKf;
                        var diamond = new Polygon
                        {
                            Points = new PointCollection { new Point(0, -6), new Point(6, 0), new Point(0, 6), new Point(-6, 0) },
                            Fill = new SolidColorBrush(kfSel ? Color.FromRgb(250, 204, 21) : Color.FromRgb(56, 189, 248)),
                            Stroke = Brushes.White,
                            StrokeThickness = kfSel ? 1.5 : 0.8,
                            Cursor = Cursors.SizeWE
                        };
                        Canvas.SetLeft(diamond, kx);
                        Canvas.SetTop(diamond, ky);
                        _trackCanvas.Children.Add(diamond);
                    }
                }
            }

            // Red Playhead needle
            double px = (_playheadMs / dur) * (w - 16) + 8;
            var head = new Polygon
            {
                Points = new PointCollection { new Point(-6, 0), new Point(6, 0), new Point(0, 10) },
                Fill = new SolidColorBrush(Color.FromRgb(239, 68, 68))
            };
            Canvas.SetLeft(head, px);
            Canvas.SetTop(head, 0);
            _trackCanvas.Children.Add(head);

            var needle = new Line
            {
                X1 = px, Y1 = 8, X2 = px, Y2 = totalH,
                Stroke = new SolidColorBrush(Color.FromRgb(239, 68, 68)),
                StrokeThickness = 1.6,
                IsHitTestVisible = false
            };
            _trackCanvas.Children.Add(needle);
        }

        private double XToMs(double x)
        {
            var page = _getPage();
            int dur = Math.Max(500, page.TimelineDurationMs);
            double w = Math.Max(200, _trackCanvas.ActualWidth);
            double frac = Math.Clamp((x - 8.0) / Math.Max(1.0, w - 16.0), 0.0, 1.0);
            return frac * dur;
        }

        private void TrackCanvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            var pt = e.GetPosition(_trackCanvas);
            var page = _getPage();
            int dur = Math.Max(500, page.TimelineDurationMs);
            double w = Math.Max(200, _trackCanvas.ActualWidth);

            // Check if user clicked a keyframe diamond
            if (pt.Y >= RulerH)
            {
                int row = (int)((pt.Y - RulerH) / RowH);
                int elIdx = page.Elements.Count - 1 - row;
                if (elIdx >= 0 && elIdx < page.Elements.Count)
                {
                    var el = page.Elements[elIdx];
                    _selectElementIndex(elIdx);
                    foreach (var kf in el.Keyframes)
                    {
                        double kx = (kf.TimeMs / (double)dur) * (w - 16) + 8;
                        if (Math.Abs(pt.X - kx) <= 8)
                        {
                            _selectedKfElement = el;
                            _selectedKf = kf;
                            _updatingControls = true;
                            _cmbEasing.SelectedItem = _cmbEasing.Items.Contains(kf.Easing) ? kf.Easing : "EaseInOutCubic";
                            _updatingControls = false;
                            _draggingKf = true;
                            _trackCanvas.CaptureMouse();
                            SeekTo(kf.TimeMs);
                            return;
                        }
                    }
                }
            }

            _draggingPlayhead = true;
            _trackCanvas.CaptureMouse();
            SeekTo(XToMs(pt.X));
        }

        private void TrackCanvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_draggingPlayhead && !_draggingKf) return;
            var pt = e.GetPosition(_trackCanvas);
            double ms = XToMs(pt.X);

            if (_draggingKf && _selectedKf != null && _selectedKfElement != null)
            {
                _selectedKf.TimeMs = Math.Max(0, (int)Math.Round(ms / 25.0) * 25);
                _selectedKfElement.Keyframes.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
                SeekTo(_selectedKf.TimeMs);
            }
            else if (_draggingPlayhead)
            {
                SeekTo(ms);
            }
        }

        private void TrackCanvas_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_draggingPlayhead && !_draggingKf) return;
            bool mutated = _draggingKf;
            _draggingPlayhead = false;
            _draggingKf = false;
            _trackCanvas.ReleaseMouseCapture();
            if (mutated) _onKeyframesMutated();
        }
    }
}
