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
        private readonly CheckBox _chkMotionBlur;
        private readonly TextBox _txtDuration;
        private readonly TextBox _txtHold;
        private readonly TextBox _txtLoopStart;
        private readonly ComboBox _cmbEasing;
        private readonly TextBlock _txtTimecode;
        private readonly ToggleButton _btnSnap;
        private readonly Button _btnZoom;
        private readonly StackPanel _trackLabels;
        private readonly ScrollViewer _trackHScroll;
        private readonly Canvas _trackCanvas;

        private bool _isExpanded;
        private bool _isPlaying;
        private double _playheadMs;
        private long _playLastTick;
        private readonly DispatcherTimer _playTimer;

        private CgElement? _selectedKfElement;
        private CgKeyframe? _selectedKf;
        private (string ElementId, string PropTrack)? _selectedPropTrack;
        private bool _draggingPlayhead;
        private bool _draggingKf;
        private bool _draggingHold;
        private bool _draggingLoopStart;
        private bool _draggingSpan;
        private CgElement? _dragSpanElement;
        private double _dragSpanStartMs;
        private List<(CgKeyframe Kf, int OrigTimeMs)> _dragSpanOrigTimes = new();
        private bool _draggingResize;
        private double _resizeStartY;
        private double _resizeStartH;
        private double _zoomLevel = 1.0; // 1x, 2x, 4x
        private bool _updatingControls;
        private readonly HashSet<string> _collapsedElementIds = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(int ElementIdx, string? PropTrack)> _visualRows = new();

        private const double SubRowH = 18.0;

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

            Focusable = true;
            PreviewKeyDown += (_, e) =>
            {
                if ((e.Key == Key.Delete || e.Key == Key.Back) && _selectedPropTrack.HasValue)
                {
                    if (Keyboard.FocusedElement is TextBox) return;
                    DeleteSelectedPropTrack();
                    e.Handled = true;
                }
            };

            var stack = new StackPanel();

            // Subtle top drag-resize handle (visible when expanded)
            var resizeGrip = new Border
            {
                Height = 5,
                Margin = new Thickness(0, -3, 0, 2),
                Background = Brushes.Transparent,
                Cursor = Cursors.SizeNS,
                ToolTip = "Drag up/down to resize timeline height"
            };
            resizeGrip.MouseLeftButtonDown += (_, e) =>
            {
                if (!_isExpanded) return;
                _draggingResize = true;
                _resizeStartY = e.GetPosition(Window.GetWindow(this)).Y;
                _resizeStartH = _bodyGrid.Height;
                resizeGrip.CaptureMouse();
                e.Handled = true;
            };
            resizeGrip.MouseMove += (_, e) =>
            {
                if (!_draggingResize) return;
                double curY = e.GetPosition(Window.GetWindow(this)).Y;
                double dy = _resizeStartY - curY; // dragging up increases height
                _bodyGrid.Height = Math.Clamp(_resizeStartH + dy, 120, 420);
            };
            resizeGrip.MouseLeftButtonUp += (_, __) =>
            {
                if (!_draggingResize) return;
                _draggingResize = false;
                resizeGrip.ReleaseMouseCapture();
            };
            stack.Children.Add(resizeGrip);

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
            toolbar.Children.Add(MakeBtn("◀K", 51, 65, 85, (_, __) => JumpToAdjacentKeyframe(-1), "Jump to previous keyframe"));
            toolbar.Children.Add(MakeBtn("-1f", 45, 55, 72, (_, __) => SeekTo(_playheadMs - 40), "Step 1 frame backward (-40ms)"));
            _btnPlay = MakeBtn("▶ Play", 22, 163, 74, (_, __) => TogglePlay(), "Play / Pause timeline preview");
            toolbar.Children.Add(_btnPlay);
            toolbar.Children.Add(MakeBtn("+1f", 45, 55, 72, (_, __) => SeekTo(_playheadMs + 40), "Step 1 frame forward (+40ms)"));
            toolbar.Children.Add(MakeBtn("K▶", 51, 65, 85, (_, __) => JumpToAdjacentKeyframe(1), "Jump to next keyframe"));
            toolbar.Children.Add(MakeBtn("■", 51, 65, 85, (_, __) => StopPlayback(), "Stop & return to edit pose"));

            toolbar.Children.Add(MakeBtn("◆ +Key", 37, 99, 235, (_, __) => AddKeyframeAtPlayhead(), "Insert/update keyframe for selected element at playhead"));
            toolbar.Children.Add(MakeBtn("✕ -Key", 127, 29, 29, (_, __) => DeleteSelectedKeyframe(), "Delete selected keyframe (or keyframe at playhead)"));
            var btnPreset = MakeBtn("✨ Preset ▾", 124, 58, 237, (_, __) => { }, "Apply a 1-click broadcast IN + HOLD + OUT motion preset to the selected element");
            btnPreset.Click += (_, __) => ShowMotionPresetMenu(btnPreset);
            toolbar.Children.Add(btnPreset);
            toolbar.Children.Add(MakeBtn("⚡ Stagger", 14, 116, 144, (_, __) => StaggerAllLayers(120), "Auto-stagger all animated layers by +120ms bottom-to-top"));
            toolbar.Children.Add(MakeBtn("🔁 LoopIn", 5, 150, 105, (_, __) => SetLoopStartAtPlayhead(), "Set green Hold-Loop start at playhead: plays IN once (0→LoopIn), loops LoopIn→Hold while ON AIR, plays Hold→End on OFF AIR"));
            toolbar.Children.Add(MakeBtn("📍 Hold", 126, 34, 206, (_, __) => SetHoldAtPlayhead(), "Set purple Hold marker at current playhead (or drag purple flag on ruler)"));
            toolbar.Children.Add(MakeBtn("🗑 Clear", 71, 85, 105, (_, __) => ClearAllKeyframesOnPage(), "Clear all timeline keyframes on this page and use standard page animation"));
            toolbar.Children.Add(MakeBtn("📋 Copy", 51, 65, 85, (_, __) => CopySelectedElementKeyframes(), "Copy keyframes from selected element"));
            toolbar.Children.Add(MakeBtn("📌 Paste", 14, 116, 144, (_, __) => PasteKeyframesToSelectedElement(), "Paste copied keyframes onto selected element (preserves relative motion)"));
            toolbar.Children.Add(MakeBtn("◀ -100", 51, 65, 85, (_, __) => ShiftSelectedElementKeyframes(-100), "Shift all keyframes on selected element 100ms earlier"));
            toolbar.Children.Add(MakeBtn("▶ +100", 51, 65, 85, (_, __) => ShiftSelectedElementKeyframes(100), "Shift all keyframes on selected element 100ms later"));

            _btnAutoKey = new ToggleButton
            {
                Content = "● Auto-Key", Height = 22, Padding = new Thickness(7, 0, 7, 0), Margin = new Thickness(0, 0, 4, 2),
                Background = new SolidColorBrush(Color.FromRgb(51, 65, 85)), Foreground = Brushes.White,
                FontSize = 10, FontWeight = FontWeights.Bold, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                ToolTip = "When ON, moving/resizing an element on canvas automatically records a keyframe at playhead"
            };
            _btnAutoKey.Checked += (_, __) => _btnAutoKey.Background = new SolidColorBrush(Color.FromRgb(185, 28, 28));
            _btnAutoKey.Unchecked += (_, __) => _btnAutoKey.Background = new SolidColorBrush(Color.FromRgb(51, 65, 85));
            toolbar.Children.Add(_btnAutoKey);

            _btnSnap = new ToggleButton
            {
                Content = "🧲 Snap", IsChecked = true, Height = 22, Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(0, 0, 4, 2),
                Background = new SolidColorBrush(Color.FromRgb(30, 64, 175)), Foreground = Brushes.White,
                FontSize = 10, FontWeight = FontWeights.SemiBold, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                ToolTip = "Snap dragged keyframes to 50ms grid (turn OFF for 10ms fine control)"
            };
            _btnSnap.Checked += (_, __) => _btnSnap.Background = new SolidColorBrush(Color.FromRgb(30, 64, 175));
            _btnSnap.Unchecked += (_, __) => _btnSnap.Background = new SolidColorBrush(Color.FromRgb(51, 65, 85));
            toolbar.Children.Add(_btnSnap);

            _btnZoom = MakeBtn("🔍 1×", 51, 65, 85, (_, __) => CycleZoom(), "Cycle timeline zoom: 1× → 2× → 4×");
            toolbar.Children.Add(_btnZoom);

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

            toolbar.Children.Add(new TextBlock { Text = "LoopIn:", FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 3, 2) });
            _txtLoopStart = MakeNumBox("0", 44);
            _txtLoopStart.ToolTip = "0 = static hold. Set e.g. 600ms (< Hold) to play IN once (0→600ms), loop 600ms→Hold while ON AIR, then play Hold→End on OFF AIR.";
            _txtLoopStart.LostFocus += (_, __) => ApplyPageTimelineSettings();
            toolbar.Children.Add(_txtLoopStart);

            _chkLoop = new CheckBox { Content = "Loop", Foreground = Brushes.LightGray, FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 2) };
            _chkLoop.Checked += (_, __) => ApplyPageTimelineSettings();
            _chkLoop.Unchecked += (_, __) => ApplyPageTimelineSettings();
            toolbar.Children.Add(_chkLoop);

            _chkMotionBlur = new CheckBox
            {
                Content = "💨 Blur", IsChecked = true, Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252)),
                FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 8, 2),
                ToolTip = "Adaptive sub-frame motion blur on fast slides, wipes, and keyframe moves (zero CPU cost when slow/static)"
            };
            _chkMotionBlur.Checked += (_, __) => ApplyPageTimelineSettings();
            _chkMotionBlur.Unchecked += (_, __) => ApplyPageTimelineSettings();
            toolbar.Children.Add(_chkMotionBlur);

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
            trackGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(175) });
            trackGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _trackLabels = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
            Grid.SetColumn(_trackLabels, 0);
            trackGrid.Children.Add(_trackLabels);

            _trackCanvas = new Canvas
            {
                Background = new SolidColorBrush(Color.FromRgb(14, 19, 30)),
                ClipToBounds = true,
                MinHeight = 110,
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            _trackCanvas.MouseLeftButtonDown += TrackCanvas_MouseDown;
            _trackCanvas.MouseMove += TrackCanvas_MouseMove;
            _trackCanvas.MouseLeftButtonUp += TrackCanvas_MouseUp;
            _trackCanvas.MouseRightButtonUp += TrackCanvas_MouseRightButtonUp;

            _trackHScroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _trackCanvas
            };
            _trackHScroll.SizeChanged += (_, __) => RedrawTracks();
            Grid.SetColumn(_trackHScroll, 1);
            trackGrid.Children.Add(_trackHScroll);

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

        public void PausePlayback()
        {
            if (!_isPlaying) return;
            _isPlaying = false;
            _playTimer.Stop();
            _btnPlay.Content = "▶ Play";
            _btnPlay.Background = new SolidColorBrush(Color.FromRgb(22, 163, 74));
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

        public void UpsertKeyframeAtPlayhead(CgElement? el)
        {
            if (el == null) return;
            string easing = _cmbEasing.SelectedItem?.ToString() ?? "EaseInOutCubic";
            _selectedKfElement = el;
            _selectedKf = LocalCgTimeline.AddOrUpdateKeyframe(el, (int)Math.Round(_playheadMs), easing);
            RedrawTracks();
            UpdateHeaderSummary();
        }

        public void RecordAutoKeyIfEnabled(CgElement? el)
        {
            if (!AutoKeyEnabled || el == null) return;
            UpsertKeyframeAtPlayhead(el);
        }

        public void Refresh()
        {
            var page = _getPage();
            _updatingControls = true;
            _txtDuration.Text = Math.Max(500, page.TimelineDurationMs).ToString();
            _txtHold.Text = Math.Max(0, page.TimelineHoldMs).ToString();
            _txtLoopStart.Text = Math.Max(0, page.TimelineLoopStartMs).ToString();
            _chkLoop.IsChecked = page.TimelineLoop;
            _chkMotionBlur.IsChecked = page.TimelineMotionBlur;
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
                bool hasHoldLoop = page.TimelineHoldMs > 0 && page.TimelineLoopStartMs > 0 && page.TimelineLoopStartMs < page.TimelineHoldMs;
                string holdInfo = hasHoldLoop
                    ? $" • Loop {page.TimelineLoopStartMs / 1000.0:0.#}→{page.TimelineHoldMs / 1000.0:0.#}s"
                    : (page.TimelineHoldMs > 0 ? $" • Hold @{page.TimelineHoldMs / 1000.0:0.#}s" : "");
                _txtHeaderSummary.Text = totalKfs > 0
                    ? $"🎬 TIMELINE ANIMATION  •  {totalKfs} keyframe{(totalKfs == 1 ? "" : "s")} ({page.TimelineDurationMs / 1000.0:0.#}s{holdInfo})"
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
            int loopStart = int.TryParse(_txtLoopStart.Text.Trim(), out int ls) ? Math.Clamp(ls, 0, Math.Max(0, hold - 100)) : 0;
            if (hold <= 0) loopStart = 0;
            page.TimelineDurationMs = dur;
            page.TimelineHoldMs = hold;
            page.TimelineLoopStartMs = loopStart;
            page.TimelineLoop = _chkLoop.IsChecked == true;
            page.TimelineMotionBlur = _chkMotionBlur.IsChecked == true;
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

            double prevMs = _playheadMs;
            _playheadMs += dt;

            // Preview Hold-Loop region when Loop is checked (plays IN once, loops LoopIn..Hold; scrubbing past Hold still previews OUT)
            int hold = page.TimelineHoldMs > 0 && page.TimelineHoldMs < dur ? page.TimelineHoldMs : 0;
            int loopStart = (hold > 0 && page.TimelineLoopStartMs > 0 && page.TimelineLoopStartMs < hold) ? page.TimelineLoopStartMs : 0;
            if (page.TimelineLoop && loopStart > 0 && prevMs <= hold && _playheadMs >= hold)
            {
                double loopSpan = Math.Max(50.0, hold - loopStart);
                _playheadMs = loopStart + ((_playheadMs - loopStart) % loopSpan);
            }
            else if (_playheadMs >= dur)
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
            _onScrubTimeMs(_playheadMs);
            Refresh();
        }

        private void DeleteSelectedPropTrack()
        {
            if (!_selectedPropTrack.HasValue) return;
            var (elId, prop) = _selectedPropTrack.Value;
            var page = _getPage();
            var el = page.Elements.FirstOrDefault(e => string.Equals(e.Id, elId, StringComparison.OrdinalIgnoreCase));
            if (el != null)
                ClearPropTrackAnimation(el, prop);
        }

        private static CgKeyframe DetachPropKeyframe(CgElement el, CgKeyframe kf, string prop)
        {
            var affected = kf.GetAffectedProps();
            if (affected.Count <= 1 && kf.AffectsProp(prop))
            {
                kf.Props = prop;
                return kf;
            }
            var remaining = affected.Where(p => !p.Equals(prop, StringComparison.OrdinalIgnoreCase)).ToList();
            if (remaining.Count == 0)
            {
                kf.Props = prop;
                return kf;
            }
            var split = kf.Clone();
            split.Props = prop;
            kf.SetAffectedProps(remaining);
            el.Keyframes.Add(split);
            el.Keyframes.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
            return split;
        }

        private void ClearPropTrackAnimation(CgElement el, string propTrack)
        {
            if (el.Keyframes == null || el.Keyframes.Count == 0) return;
            var page = _getPage();

            foreach (var k in el.Keyframes.ToList())
            {
                if (!k.AffectsProp(propTrack)) continue;
                var remaining = k.GetAffectedProps()
                    .Where(p => !p.Equals(propTrack, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (remaining.Count == 0)
                {
                    el.Keyframes.Remove(k);
                    if (_selectedKf == k) _selectedKf = null;
                }
                else
                {
                    k.SetAffectedProps(remaining);
                }
            }

            // If no remaining parameter varies across its keyframes, clear keyframes cleanly
            if (el.Keyframes.Count > 0)
            {
                bool anyRemainingAnim = false;
                foreach (var p in CgKeyframe.AllPropKeys)
                {
                    var pk = el.Keyframes.Where(k => k.AffectsProp(p)).ToList();
                    if (pk.Count < 2) continue;
                    var k0 = pk[0];
                    bool varies = p switch
                    {
                        "Pos" => pk.Any(k => Math.Abs(k.X - k0.X) > 0.2 || Math.Abs(k.Y - k0.Y) > 0.2),
                        "Size" => pk.Any(k => Math.Abs(k.W - k0.W) > 0.2 || Math.Abs(k.H - k0.H) > 0.2),
                        "Rot" => pk.Any(k => Math.Abs(k.RotationDeg - k0.RotationDeg) > 0.1),
                        "Op" => pk.Any(k => Math.Abs(k.Opacity - k0.Opacity) > 0.01),
                        _ => false
                    };
                    if (varies) { anyRemainingAnim = true; break; }
                }
                if (!anyRemainingAnim && el.Keyframes.Count >= 2)
                {
                    el.Keyframes.Clear();
                    if (_selectedKfElement == el) _selectedKf = null;
                }
            }

            if (_selectedPropTrack.HasValue && _selectedPropTrack.Value.ElementId == el.Id && _selectedPropTrack.Value.PropTrack == propTrack)
                _selectedPropTrack = null;

            if (!page.HasTimeline) StopPlayback();
            _onKeyframesMutated();
            Refresh();
        }

        private void DeleteSelectedKeyframe()
        {
            if (_selectedKf == null && _selectedPropTrack.HasValue)
            {
                DeleteSelectedPropTrack();
                return;
            }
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

        public void ClearKeyframeSelection()
        {
            _selectedKf = null;
            _selectedKfElement = null;
            _selectedPropTrack = null;
            StopPlayback();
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

            List<CgKeyframe> targets;
            if (_selectedPropTrack.HasValue && string.Equals(_selectedPropTrack.Value.ElementId, el.Id, StringComparison.OrdinalIgnoreCase))
            {
                string prop = _selectedPropTrack.Value.PropTrack;
                targets = el.Keyframes.Where(k => k.AffectsProp(prop)).ToList()
                    .Select(k => DetachPropKeyframe(el, k, prop))
                    .ToList();
            }
            else
            {
                targets = el.Keyframes;
            }

            foreach (var k in targets)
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

        private void CycleZoom()
        {
            _zoomLevel = _zoomLevel < 1.5 ? 2.0 : (_zoomLevel < 3.0 ? 4.0 : 1.0);
            _btnZoom.Content = $"🔍 {_zoomLevel:0}×";
            RedrawTracks();
        }

        private void JumpToAdjacentKeyframe(int dir)
        {
            var page = _getPage();
            var el = _getSelectedElement();
            IEnumerable<int> times = (el?.HasKeyframes == true)
                ? el.Keyframes.Select(k => k.TimeMs)
                : page.Elements.Where(e => e.HasKeyframes).SelectMany(e => e.Keyframes.Select(k => k.TimeMs));
            var sorted = times.Distinct().OrderBy(t => t).ToList();
            if (sorted.Count == 0) return;
            if (dir < 0)
            {
                var prev = sorted.Where(t => t < _playheadMs - 5).LastOrDefault(-1);
                SeekTo(prev >= 0 ? prev : sorted[0]);
            }
            else
            {
                var next = sorted.Where(t => t > _playheadMs + 5).FirstOrDefault(-1);
                SeekTo(next >= 0 ? next : sorted[^1]);
            }
        }

        private void SetHoldAtPlayhead()
        {
            var page = _getPage();
            int dur = Math.Max(500, page.TimelineDurationMs);
            int target = (int)Math.Round(_playheadMs / 25.0) * 25;
            page.TimelineHoldMs = (target <= 50 || target >= dur - 50) ? 0 : target;
            if (page.TimelineHoldMs <= 0 || page.TimelineLoopStartMs >= page.TimelineHoldMs)
                page.TimelineLoopStartMs = 0;
            _onKeyframesMutated();
            Refresh();
        }

        private void SetLoopStartAtPlayhead()
        {
            var page = _getPage();
            int dur = Math.Max(500, page.TimelineDurationMs);
            int target = (int)Math.Round(_playheadMs / 25.0) * 25;
            if (target <= 50 || target >= dur - 150)
            {
                page.TimelineLoopStartMs = 0;
            }
            else
            {
                page.TimelineLoopStartMs = target;
                if (page.TimelineHoldMs <= target + 100 || page.TimelineHoldMs >= dur)
                    page.TimelineHoldMs = Math.Clamp(Math.Max(target + 600, dur - 500), target + 100, dur - 100);
            }
            _onKeyframesMutated();
            Refresh();
        }

        private void StaggerAllLayers(int stepMs)
        {
            var page = _getPage();
            var animated = page.Elements.Where(e => e.HasKeyframes).ToList();
            if (animated.Count < 2) return;
            int maxT = page.TimelineDurationMs;
            for (int i = 0; i < animated.Count; i++)
            {
                var el = animated[i];
                int minT = el.Keyframes.Min(k => k.TimeMs);
                int shift = (i * stepMs) - minT;
                foreach (var k in el.Keyframes)
                {
                    k.TimeMs = Math.Max(0, k.TimeMs + shift);
                    if (k.TimeMs > maxT) maxT = k.TimeMs;
                }
                el.Keyframes.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
            }
            if (maxT > page.TimelineDurationMs)
                page.TimelineDurationMs = Math.Min(60000, maxT + 200);
            _onKeyframesMutated();
            Refresh();
        }

        private void ShowMotionPresetMenu(Button anchor)
        {
            var page = _getPage();
            var el = _getSelectedElement();
            if (el == null && page.Elements.Count > 0)
            {
                _selectElementIndex(page.Elements.Count - 1);
                el = _getSelectedElement() ?? page.Elements[^1];
            }

            var cm = new ContextMenu
            {
                PlacementTarget = anchor,
                Placement = PlacementMode.Bottom
            };

            if (el == null)
            {
                cm.Items.Add(new MenuItem { Header = "(Add an element to the page first)", IsEnabled = false });
                cm.IsOpen = true;
                return;
            }

            void AddPreset(string label, Action apply)
            {
                var mi = new MenuItem { Header = label };
                mi.Click += (_, __) => apply();
                cm.Items.Add(mi);
            }

            AddPreset("→ Slide In Left → Hold → Slide Out", () => ApplyMotionPreset(el, "SlideLeft"));
            AddPreset("↑ Slide In Bottom → Hold → Slide Out", () => ApplyMotionPreset(el, "SlideUp"));
            AddPreset("⚡ Pop / Bounce In → Hold → Fade Out", () => ApplyMotionPreset(el, "BouncePop"));
            AddPreset("◐ Fade In → Hold → Fade Out", () => ApplyMotionPreset(el, "FadeInOut"));
            AddPreset("↻ Tilt / Zoom In → Hold → Zoom Out", () => ApplyMotionPreset(el, "TiltZoom"));
            AddPreset("🔁 Slide In → Pulse Loop → Slide Out", () => ApplyMotionPreset(el, "SlidePulseHoldOut"));
            AddPreset("💓 Breathing Pulse Loop", () => ApplyMotionPreset(el, "PulseLoop"));

            cm.IsOpen = true;
        }

        private void ApplyMotionPreset(CgElement el, string preset)
        {
            var page = _getPage();
            int dur = Math.Max(2000, page.TimelineDurationMs);
            page.TimelineDurationMs = dur;
            int inEnd = Math.Min(700, dur / 4);
            int outStart = Math.Max(inEnd + 400, dur - 600);
            if (preset != "PulseLoop" && page.TimelineHoldMs <= 0)
                page.TimelineHoldMs = outStart;

            CgKeyframe MakeKf(int t, double x, double y, double w, double h, double rot, double op, string ease) => new()
            {
                TimeMs = t, X = Math.Round(x, 1), Y = Math.Round(y, 1),
                W = Math.Round(Math.Max(8, w), 1), H = Math.Round(Math.Max(8, h), 1),
                RotationDeg = Math.Round(rot, 1), Opacity = Math.Clamp(op, 0, 1), Easing = ease
            };

            double x = el.X, y = el.Y, w = el.W, h = el.H, rot = el.RotationDeg, op = Math.Clamp(el.Opacity, 0.05, 1.0);
            el.Keyframes = preset switch
            {
                "SlideLeft" => new List<CgKeyframe>
                {
                    MakeKf(0, x - 360, y, w, h, rot, 0.0, "EaseOutCubic"),
                    MakeKf(inEnd, x, y, w, h, rot, op, "EaseOutCubic"),
                    MakeKf(outStart, x, y, w, h, rot, op, "Linear"),
                    MakeKf(dur, x - 360, y, w, h, rot, 0.0, "EaseInCubic")
                },
                "SlideUp" => new List<CgKeyframe>
                {
                    MakeKf(0, x, y + 180, w, h, rot, 0.0, "EaseOutCubic"),
                    MakeKf(inEnd, x, y, w, h, rot, op, "EaseOutCubic"),
                    MakeKf(outStart, x, y, w, h, rot, op, "Linear"),
                    MakeKf(dur, x, y + 180, w, h, rot, 0.0, "EaseInCubic")
                },
                "BouncePop" => new List<CgKeyframe>
                {
                    MakeKf(0, x + w * 0.18, y + h * 0.18, w * 0.64, h * 0.64, rot, 0.0, "EaseOutBack"),
                    MakeKf(inEnd, x, y, w, h, rot, op, "EaseOutBack"),
                    MakeKf(outStart, x, y, w, h, rot, op, "Linear"),
                    MakeKf(dur, x, y, w, h, rot, 0.0, "EaseInCubic")
                },
                "TiltZoom" => new List<CgKeyframe>
                {
                    MakeKf(0, x + w * 0.15, y + h * 0.15, w * 0.70, h * 0.70, rot - 12, 0.0, "EaseOutBack"),
                    MakeKf(inEnd, x, y, w, h, rot, op, "EaseOutBack"),
                    MakeKf(outStart, x, y, w, h, rot, op, "Linear"),
                    MakeKf(dur, x + w * 0.15, y + h * 0.15, w * 0.70, h * 0.70, rot + 8, 0.0, "EaseInCubic")
                },
                "SlidePulseHoldOut" => new List<CgKeyframe>
                {
                    MakeKf(0, x - 340, y, w, h, rot, 0.0, "EaseOutCubic"),
                    MakeKf(inEnd, x, y, w, h, rot, op, "EaseOutCubic"),
                    MakeKf((inEnd + outStart) / 2, x - w * 0.03, y - h * 0.03, w * 1.06, h * 1.06, rot, Math.Max(0.35, op * 0.72), "EaseInOutCubic"),
                    MakeKf(outStart, x, y, w, h, rot, op, "EaseInOutCubic"),
                    MakeKf(dur, x - 340, y, w, h, rot, 0.0, "EaseInCubic")
                },
                "PulseLoop" => new List<CgKeyframe>
                {
                    MakeKf(0, x, y, w, h, rot, op, "EaseInOutCubic"),
                    MakeKf(dur / 2, x - w * 0.03, y - h * 0.03, w * 1.06, h * 1.06, rot, op, "EaseInOutCubic"),
                    MakeKf(dur, x, y, w, h, rot, op, "EaseInOutCubic")
                },
                _ => new List<CgKeyframe> // FadeInOut
                {
                    MakeKf(0, x, y, w, h, rot, 0.0, "EaseOutCubic"),
                    MakeKf(inEnd, x, y, w, h, rot, op, "EaseOutCubic"),
                    MakeKf(outStart, x, y, w, h, rot, op, "Linear"),
                    MakeKf(dur, x, y, w, h, rot, 0.0, "EaseInCubic")
                }
            };
            if (preset == "PulseLoop") page.TimelineLoop = true;
            if (preset == "SlidePulseHoldOut")
            {
                page.TimelineLoopStartMs = inEnd;
                page.TimelineHoldMs = outStart;
                page.TimelineLoop = true;
            }
            _selectedKfElement = el;
            _selectedKf = el.Keyframes.FirstOrDefault();
            _onKeyframesMutated();
            Refresh();
            StartPlaybackFromZero();
        }

        private void ReverseElementKeyframes(CgElement el)
        {
            if (el.Keyframes == null || el.Keyframes.Count < 2) return;
            int minT = el.Keyframes.Min(k => k.TimeMs);
            int maxT = el.Keyframes.Max(k => k.TimeMs);
            foreach (var k in el.Keyframes)
                k.TimeMs = minT + (maxT - k.TimeMs);
            el.Keyframes.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
            _onKeyframesMutated();
            Refresh();
        }

        private static List<string> GetAnimatedPropTracks(CgElement el)
        {
            var props = new List<string>();
            if (!el.HasKeyframes) return props;
            var kfs = el.Keyframes;

            foreach (var prop in CgKeyframe.AllPropKeys)
            {
                var pk = kfs.Where(k => k.AffectsProp(prop)).ToList();
                if (pk.Count == 0) continue;

                bool hasExplicitSingle = pk.Any(k => !string.IsNullOrWhiteSpace(k.Props) && k.GetAffectedProps().Count == 1);
                if (hasExplicitSingle)
                {
                    props.Add(prop);
                    continue;
                }

                if (pk.Count >= 2)
                {
                    var k0 = pk[0];
                    bool anim = prop switch
                    {
                        "Pos" => pk.Any(k => Math.Abs(k.X - k0.X) > 0.2 || Math.Abs(k.Y - k0.Y) > 0.2),
                        "Size" => pk.Any(k => Math.Abs(k.W - k0.W) > 0.2 || Math.Abs(k.H - k0.H) > 0.2),
                        "Rot" => pk.Any(k => Math.Abs(k.RotationDeg - k0.RotationDeg) > 0.1),
                        "Op" => pk.Any(k => Math.Abs(k.Opacity - k0.Opacity) > 0.01),
                        _ => false
                    };
                    if (anim) props.Add(prop);
                }
            }

            if (props.Count == 0)
            {
                if (kfs.Count == 1 && string.IsNullOrWhiteSpace(kfs[0].Props))
                {
                    props.Add("Pos");
                    props.Add("Op");
                }
                else
                {
                    var firstProps = kfs[0].GetAffectedProps();
                    props.Add(firstProps.Count > 0 ? firstProps[0] : "Pos");
                }
            }
            return props;
        }

        private static (string Label, Color Accent) GetPropTrackMeta(string propKey) => propKey switch
        {
            "Pos" => ("↳ Position (X, Y)", Color.FromRgb(56, 189, 248)),
            "Size" => ("↳ Size (W × H)", Color.FromRgb(52, 211, 153)),
            "Rot" => ("↳ Rotation (°)", Color.FromRgb(251, 191, 36)),
            "Op" => ("↳ Opacity (%)", Color.FromRgb(192, 132, 252)),
            _ => ("↳ Property", Color.FromRgb(148, 163, 184))
        };

        private static string FormatKfPropTooltip(CgKeyframe kf, string? propKey) => propKey switch
        {
            "Pos" => $"{kf.TimeMs / 1000.0:0.00}s • Position: ({kf.X:0}, {kf.Y:0}) • {kf.Easing}\nDrag to move ONLY Position timing",
            "Size" => $"{kf.TimeMs / 1000.0:0.00}s • Size: {kf.W:0} × {kf.H:0} • {kf.Easing}\nDrag to move ONLY Size timing",
            "Rot" => $"{kf.TimeMs / 1000.0:0.00}s • Rotation: {kf.RotationDeg:0.#}° • {kf.Easing}\nDrag to move ONLY Rotation timing",
            "Op" => $"{kf.TimeMs / 1000.0:0.00}s • Opacity: {Math.Round(kf.Opacity * 100)}% • {kf.Easing}\nDrag to move ONLY Opacity timing",
            _ => $"{kf.TimeMs / 1000.0:0.00}s{(string.IsNullOrWhiteSpace(kf.Props) ? "" : $" [{kf.Props}]")} • Pos({kf.X:0},{kf.Y:0}) Size({kf.W:0}×{kf.H:0}) Rot({kf.RotationDeg:0.#}°) Op({Math.Round(kf.Opacity * 100)}%) • {kf.Easing}"
        };

        private int HitTestVisualRow(double y)
        {
            if (y < RulerH) return -1;
            double curY = RulerH;
            for (int i = 0; i < _visualRows.Count; i++)
            {
                double h = _visualRows[i].PropTrack == null ? RowH : SubRowH;
                if (y >= curY && y < curY + h) return i;
                curY += h;
            }
            return -1;
        }

        private void RedrawTracks()
        {
            var page = _getPage();
            int dur = Math.Max(500, page.TimelineDurationMs);
            double viewportW = Math.Max(200, _trackHScroll.ActualWidth > 20 ? _trackHScroll.ActualWidth - 4 : _trackCanvas.ActualWidth);
            double w = Math.Max(viewportW, viewportW * _zoomLevel);
            _trackCanvas.Width = w;

            // Build flat list of visual rows (element rows + expanded animated parameter sub-rows)
            _visualRows.Clear();
            double totalRowsH = 0;
            for (int i = page.Elements.Count - 1; i >= 0; i--)
            {
                var el = page.Elements[i];
                _visualRows.Add((i, null));
                totalRowsH += RowH;
                if (el.HasKeyframes && !_collapsedElementIds.Contains(el.Id))
                {
                    foreach (var prop in GetAnimatedPropTracks(el))
                    {
                        _visualRows.Add((i, prop));
                        totalRowsH += SubRowH;
                    }
                }
            }

            double totalH = Math.Max(110, RulerH + totalRowsH + 8);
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
                    Text = "LAYERS / PARAMETERS",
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

            // Hold-Loop region shading + draggable emerald LOOP flag (when LoopStartMs < HoldMs)
            if (page.TimelineHoldMs > 0 && page.TimelineHoldMs < dur && page.TimelineLoopStartMs > 0 && page.TimelineLoopStartMs < page.TimelineHoldMs)
            {
                double lx = (page.TimelineLoopStartMs / (double)dur) * (w - 16) + 8;
                double hx = (page.TimelineHoldMs / (double)dur) * (w - 16) + 8;

                var loopBand = new Rectangle
                {
                    Width = Math.Max(2, hx - lx),
                    Height = Math.Max(0, totalH - RulerH),
                    Fill = new SolidColorBrush(Color.FromArgb(24, 16, 185, 129)),
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(loopBand, lx);
                Canvas.SetTop(loopBand, RulerH);
                _trackCanvas.Children.Add(loopBand);

                var loopRulerBar = new Rectangle
                {
                    Width = Math.Max(2, hx - lx),
                    Height = 3,
                    Fill = new SolidColorBrush(Color.FromRgb(16, 185, 129)),
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(loopRulerBar, lx);
                Canvas.SetTop(loopRulerBar, RulerH - 3);
                _trackCanvas.Children.Add(loopRulerBar);

                var loopLine = new Line
                {
                    X1 = lx, Y1 = 0, X2 = lx, Y2 = totalH,
                    Stroke = new SolidColorBrush(Color.FromRgb(52, 211, 153)),
                    StrokeThickness = 1.6,
                    StrokeDashArray = new DoubleCollection { 4, 2 },
                    IsHitTestVisible = false
                };
                _trackCanvas.Children.Add(loopLine);

                var loopFlag = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(5, 150, 105)),
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(4, 0, 4, 0),
                    Height = 14,
                    Cursor = Cursors.SizeWE,
                    ToolTip = $"Hold-Loop Start ({page.TimelineLoopStartMs / 1000.0:0.00}s → {page.TimelineHoldMs / 1000.0:0.00}s) — drag left/right to adjust",
                    Child = new TextBlock { Text = "LOOP", FontSize = 8, FontWeight = FontWeights.Black, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center }
                };
                Canvas.SetLeft(loopFlag, lx - 14);
                Canvas.SetTop(loopFlag, 2);
                _trackCanvas.Children.Add(loopFlag);
            }

            // Hold point marker line + draggable purple flag on ruler
            if (page.TimelineHoldMs > 0 && page.TimelineHoldMs < dur)
            {
                double hx = (page.TimelineHoldMs / (double)dur) * (w - 16) + 8;
                var holdLine = new Line
                {
                    X1 = hx, Y1 = 0, X2 = hx, Y2 = totalH,
                    Stroke = new SolidColorBrush(Color.FromRgb(192, 132, 252)),
                    StrokeThickness = 1.8,
                    StrokeDashArray = new DoubleCollection { 4, 2 },
                    IsHitTestVisible = false
                };
                _trackCanvas.Children.Add(holdLine);

                var holdFlag = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(147, 51, 234)),
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(4, 0, 4, 0),
                    Height = 14,
                    Cursor = Cursors.SizeWE,
                    ToolTip = $"Hold point ({page.TimelineHoldMs / 1000.0:0.00}s) — drag left/right to adjust",
                    Child = new TextBlock { Text = "HOLD", FontSize = 8, FontWeight = FontWeights.Black, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center }
                };
                Canvas.SetLeft(holdFlag, hx - 14);
                Canvas.SetTop(holdFlag, 2);
                _trackCanvas.Children.Add(holdFlag);
            }

            var selEl = _getSelectedElement();
            double ry = RulerH;
            for (int vr = 0; vr < _visualRows.Count; vr++)
            {
                var (elIdx, propTrack) = _visualRows[vr];
                var el = page.Elements[elIdx];
                bool isSel = el == selEl;
                bool isSub = propTrack != null;
                double rowH = isSub ? SubRowH : RowH;

                if (!isSub)
                {
                    var animProps = GetAnimatedPropTracks(el);
                    bool isCollapsed = _collapsedElementIds.Contains(el.Id);

                    var labelDock = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
                    if (el.HasKeyframes)
                    {
                        var chev = new TextBlock
                        {
                            Text = isCollapsed ? "▸" : "▾",
                            Width = 13,
                            FontSize = 10,
                            FontWeight = FontWeights.Bold,
                            Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252)),
                            VerticalAlignment = VerticalAlignment.Center,
                            Cursor = Cursors.Hand,
                            ToolTip = isCollapsed ? "Expand animated parameters" : "Collapse animated parameters"
                        };
                        string capturedId = el.Id;
                        chev.MouseLeftButtonDown += (_, ev) =>
                        {
                            ev.Handled = true;
                            if (_collapsedElementIds.Contains(capturedId)) _collapsedElementIds.Remove(capturedId);
                            else _collapsedElementIds.Add(capturedId);
                            RedrawTracks();
                        };
                        DockPanel.SetDock(chev, Dock.Left);
                        labelDock.Children.Add(chev);
                    }

                    if (el.HasKeyframes && isCollapsed && animProps.Count > 0)
                    {
                        var summary = new TextBlock
                        {
                            Text = string.Join("·", animProps),
                            FontSize = 8.5,
                            Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(4, 0, 0, 0)
                        };
                        DockPanel.SetDock(summary, Dock.Right);
                        labelDock.Children.Add(summary);
                    }

                    labelDock.Children.Add(new TextBlock
                    {
                        Text = el.Name, FontSize = 10, FontWeight = isSel ? FontWeights.Bold : FontWeights.Normal,
                        Foreground = Brushes.White,
                        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
                    });

                    var lblBtn = new Border
                    {
                        Height = rowH,
                        Padding = new Thickness(5, 0, 5, 0),
                        Background = new SolidColorBrush(isSel ? Color.FromRgb(30, 58, 138) : (vr % 2 == 0 ? Color.FromRgb(16, 22, 34) : Color.FromRgb(13, 18, 28))),
                        BorderBrush = new SolidColorBrush(Color.FromRgb(32, 42, 62)),
                        BorderThickness = new Thickness(0, 0, 1, 1),
                        Cursor = Cursors.Hand,
                        Child = labelDock
                    };
                    int capturedIdx = elIdx;
                    lblBtn.MouseLeftButtonDown += (_, __) =>
                    {
                        _selectedPropTrack = null;
                        _selectElementIndex(capturedIdx);
                        RedrawTracks();
                    };
                    _trackLabels.Children.Add(lblBtn);

                    // Element lane background
                    var lane = new Rectangle
                    {
                        Width = w, Height = rowH,
                        Fill = new SolidColorBrush(isSel ? Color.FromArgb(45, 59, 130, 246) : (vr % 2 == 0 ? Color.FromRgb(16, 22, 34) : Color.FromRgb(13, 18, 28)))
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
                                Width = Math.Max(4, x1 - x0), Height = 9, RadiusX = 3, RadiusY = 3,
                                Fill = new SolidColorBrush(isSel ? Color.FromArgb(185, 56, 189, 248) : Color.FromArgb(135, 56, 189, 248)),
                                Stroke = new SolidColorBrush(Color.FromArgb(160, 186, 230, 253)),
                                StrokeThickness = 0.8,
                                Cursor = Cursors.SizeAll,
                                ToolTip = $"Drag left/right to shift all keyframes on '{el.Name}'"
                            };
                            Canvas.SetLeft(bar, x0);
                            Canvas.SetTop(bar, ry + rowH * 0.5 - 4.5);
                            _trackCanvas.Children.Add(bar);
                        }

                        foreach (var kf in el.Keyframes)
                        {
                            double kx = (kf.TimeMs / (double)dur) * (w - 16) + 8;
                            double ky = ry + rowH * 0.5;
                            bool kfSel = kf == _selectedKf;
                            var diamond = new Polygon
                            {
                                Points = new PointCollection { new Point(0, -6), new Point(6, 0), new Point(0, 6), new Point(-6, 0) },
                                Fill = new SolidColorBrush(kfSel ? Color.FromRgb(250, 204, 21) : Color.FromRgb(56, 189, 248)),
                                Stroke = Brushes.White,
                                StrokeThickness = kfSel ? 1.5 : 0.8,
                                Cursor = Cursors.SizeWE,
                                ToolTip = FormatKfPropTooltip(kf, null)
                            };
                            Canvas.SetLeft(diamond, kx);
                            Canvas.SetTop(diamond, ky);
                            _trackCanvas.Children.Add(diamond);
                        }
                    }
                }
                else
                {
                    var (propLabel, accent) = GetPropTrackMeta(propTrack!);
                    bool isPropSel = _selectedPropTrack.HasValue &&
                                     string.Equals(_selectedPropTrack.Value.ElementId, el.Id, StringComparison.OrdinalIgnoreCase) &&
                                     string.Equals(_selectedPropTrack.Value.PropTrack, propTrack, StringComparison.OrdinalIgnoreCase);

                    var subDock = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
                    var btnDelProp = new Button
                    {
                        Content = "✕",
                        Width = 15,
                        Height = 14,
                        Padding = new Thickness(0),
                        FontSize = 8.5,
                        FontWeight = FontWeights.Bold,
                        Background = new SolidColorBrush(isPropSel ? Color.FromRgb(185, 28, 28) : Color.FromRgb(30, 41, 59)),
                        Foreground = Brushes.White,
                        BorderThickness = new Thickness(0),
                        Cursor = Cursors.Hand,
                        VerticalAlignment = VerticalAlignment.Center,
                        ToolTip = $"Delete {propLabel.Replace("↳ ", "")} animation (keeps other parameters animated)"
                    };
                    var capturedElForDel = el;
                    string capturedPropForDel = propTrack!;
                    btnDelProp.Click += (_, ev) =>
                    {
                        ev.Handled = true;
                        ClearPropTrackAnimation(capturedElForDel, capturedPropForDel);
                    };
                    DockPanel.SetDock(btnDelProp, Dock.Right);
                    subDock.Children.Add(btnDelProp);

                    subDock.Children.Add(new TextBlock
                    {
                        Text = propLabel,
                        FontSize = 9.2,
                        FontWeight = isPropSel ? FontWeights.Bold : FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(isPropSel ? Colors.White : accent),
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });

                    var subLbl = new Border
                    {
                        Height = rowH,
                        Padding = new Thickness(14, 0, 3, 0),
                        Background = new SolidColorBrush(isPropSel ? Color.FromArgb(95, accent.R, accent.G, accent.B) : Color.FromRgb(10, 14, 23)),
                        BorderBrush = new SolidColorBrush(isPropSel ? accent : Color.FromRgb(26, 34, 52)),
                        BorderThickness = new Thickness(isPropSel ? 2 : 0, 0, 1, 1),
                        Cursor = Cursors.Hand,
                        ToolTip = "Click to select this parameter sub-track (press Delete or click ✕ to remove its animation)",
                        Child = subDock
                    };
                    int capturedIdx = elIdx;
                    string capturedElId = el.Id;
                    string capturedProp = propTrack!;
                    subLbl.MouseLeftButtonDown += (_, __) =>
                    {
                        _selectedKf = null;
                        _selectedPropTrack = (capturedElId, capturedProp);
                        _selectElementIndex(capturedIdx);
                        Focus();
                        RedrawTracks();
                    };
                    _trackLabels.Children.Add(subLbl);

                    var subLane = new Rectangle
                    {
                        Width = w, Height = rowH,
                        Fill = new SolidColorBrush(isPropSel
                            ? Color.FromArgb(60, accent.R, accent.G, accent.B)
                            : (isSel ? Color.FromArgb(24, accent.R, accent.G, accent.B) : Color.FromRgb(10, 14, 23)))
                    };
                    Canvas.SetTop(subLane, ry);
                    _trackCanvas.Children.Add(subLane);

                    var propKfs = el.Keyframes.Where(k => k.AffectsProp(propTrack!)).OrderBy(k => k.TimeMs).ToList();
                    if (propKfs.Count >= 2)
                    {
                        double x0 = (propKfs[0].TimeMs / (double)dur) * (w - 16) + 8;
                        double x1 = (propKfs[propKfs.Count - 1].TimeMs / (double)dur) * (w - 16) + 8;
                        var subBar = new Rectangle
                        {
                            Width = Math.Max(4, x1 - x0), Height = 5, RadiusX = 2, RadiusY = 2,
                            Fill = new SolidColorBrush(Color.FromArgb(175, accent.R, accent.G, accent.B)),
                            Cursor = Cursors.SizeAll,
                            ToolTip = $"Drag left/right to shift ONLY {propLabel.Replace("↳ ", "")} timing"
                        };
                        Canvas.SetLeft(subBar, x0);
                        Canvas.SetTop(subBar, ry + rowH * 0.5 - 2.5);
                        _trackCanvas.Children.Add(subBar);
                    }

                    foreach (var kf in propKfs)
                    {
                        double kx = (kf.TimeMs / (double)dur) * (w - 16) + 8;
                        double ky = ry + rowH * 0.5;
                        bool kfSel = kf == _selectedKf;
                        var diamond = new Polygon
                        {
                            Points = new PointCollection { new Point(0, -4.5), new Point(4.5, 0), new Point(0, 4.5), new Point(-4.5, 0) },
                            Fill = new SolidColorBrush(kfSel ? Color.FromRgb(250, 204, 21) : accent),
                            Stroke = Brushes.White,
                            StrokeThickness = kfSel ? 1.3 : 0.6,
                            Cursor = Cursors.SizeWE,
                            ToolTip = FormatKfPropTooltip(kf, propTrack)
                        };
                        Canvas.SetLeft(diamond, kx);
                        Canvas.SetTop(diamond, ky);
                        _trackCanvas.Children.Add(diamond);
                    }
                }

                ry += rowH;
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

            // Check if user clicked the draggable emerald LOOP flag or purple HOLD marker on the ruler
            if (pt.Y < RulerH && page.TimelineHoldMs > 0 && page.TimelineHoldMs < dur)
            {
                if (page.TimelineLoopStartMs > 0 && page.TimelineLoopStartMs < page.TimelineHoldMs)
                {
                    double lx = (page.TimelineLoopStartMs / (double)dur) * (w - 16) + 8;
                    if (Math.Abs(pt.X - lx) <= 16)
                    {
                        _draggingLoopStart = true;
                        _trackCanvas.CaptureMouse();
                        return;
                    }
                }
                double hx = (page.TimelineHoldMs / (double)dur) * (w - 16) + 8;
                if (Math.Abs(pt.X - hx) <= 16)
                {
                    _draggingHold = true;
                    _trackCanvas.CaptureMouse();
                    return;
                }
            }

            // Check if user clicked a keyframe diamond (works on both main element row & parameter sub-rows)
            int hitVisualRow = HitTestVisualRow(pt.Y);
            if (hitVisualRow >= 0)
            {
                var (elIdx, hitPropTrack) = _visualRows[hitVisualRow];
                if (elIdx >= 0 && elIdx < page.Elements.Count)
                {
                    var el = page.Elements[elIdx];
                    _selectedPropTrack = hitPropTrack != null ? (el.Id, hitPropTrack) : null;
                    _selectElementIndex(elIdx);
                    Focus();
                    var rowKfs = hitPropTrack != null
                        ? el.Keyframes.Where(k => k.AffectsProp(hitPropTrack)).OrderBy(k => k.TimeMs).ToList()
                        : el.Keyframes;

                    foreach (var kf in rowKfs)
                    {
                        double kx = (kf.TimeMs / (double)dur) * (w - 16) + 8;
                        if (Math.Abs(pt.X - kx) <= 8)
                        {
                            var activeKf = hitPropTrack != null ? DetachPropKeyframe(el, kf, hitPropTrack) : kf;
                            _selectedKfElement = el;
                            _selectedKf = activeKf;
                            _updatingControls = true;
                            _cmbEasing.SelectedItem = _cmbEasing.Items.Contains(activeKf.Easing) ? activeKf.Easing : "EaseInOutCubic";
                            _updatingControls = false;
                            _draggingKf = true;
                            _trackCanvas.CaptureMouse();
                            SeekTo(activeKf.TimeMs);
                            return;
                        }
                    }
                    _selectedKf = null;

                    // Drag-shift span bar: sub-track shifts ONLY that parameter; main row shifts ALL keyframes together
                    if (rowKfs.Count >= 2)
                    {
                        double x0 = (rowKfs[0].TimeMs / (double)dur) * (w - 16) + 8;
                        double x1 = (rowKfs[rowKfs.Count - 1].TimeMs / (double)dur) * (w - 16) + 8;
                        if (pt.X >= x0 - 4 && pt.X <= x1 + 4)
                        {
                            var dragKfs = hitPropTrack != null
                                ? rowKfs.Select(k => DetachPropKeyframe(el, k, hitPropTrack)).ToList()
                                : el.Keyframes.ToList();
                            _draggingSpan = true;
                            _dragSpanElement = el;
                            _dragSpanStartMs = XToMs(pt.X);
                            _dragSpanOrigTimes = dragKfs.Select(k => (k, k.TimeMs)).ToList();
                            _trackCanvas.CaptureMouse();
                            RedrawTracks();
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
            if (!_draggingPlayhead && !_draggingKf && !_draggingHold && !_draggingLoopStart && !_draggingSpan) return;
            var pt = e.GetPosition(_trackCanvas);
            double ms = XToMs(pt.X);
            double snapStep = _btnSnap.IsChecked == true ? 50.0 : 10.0;

            if (_draggingSpan && _dragSpanElement != null && _dragSpanOrigTimes.Count > 0)
            {
                int minOrig = _dragSpanOrigTimes.Min(x => x.OrigTimeMs);
                int rawDelta = (int)(Math.Round((ms - _dragSpanStartMs) / snapStep) * snapStep);
                int clampedDelta = Math.Max(-minOrig, rawDelta); // never shift earliest keyframe below 0ms
                var page = _getPage();
                int maxT = page.TimelineDurationMs;
                foreach (var (kf, origT) in _dragSpanOrigTimes)
                {
                    int nextT = Math.Clamp(origT + clampedDelta, 0, 60000);
                    kf.TimeMs = nextT;
                    if (nextT > maxT) maxT = nextT;
                }
                if (maxT > page.TimelineDurationMs)
                {
                    page.TimelineDurationMs = Math.Min(60000, maxT);
                    _updatingControls = true;
                    _txtDuration.Text = page.TimelineDurationMs.ToString();
                    _updatingControls = false;
                }
                _dragSpanElement.Keyframes.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
                _onScrubTimeMs(_playheadMs);
                UpdateHeaderSummary();
                RedrawTracks();
            }
            else if (_draggingLoopStart)
            {
                var page = _getPage();
                int maxLoopStart = Math.Max(100, page.TimelineHoldMs - 100);
                page.TimelineLoopStartMs = Math.Clamp((int)(Math.Round(ms / snapStep) * snapStep), 50, maxLoopStart);
                _updatingControls = true;
                _txtLoopStart.Text = page.TimelineLoopStartMs.ToString();
                _updatingControls = false;
                UpdateHeaderSummary();
                RedrawTracks();
            }
            else if (_draggingHold)
            {
                var page = _getPage();
                int dur = Math.Max(500, page.TimelineDurationMs);
                int minHold = page.TimelineLoopStartMs > 0 ? Math.Min(dur - 100, page.TimelineLoopStartMs + 100) : 100;
                page.TimelineHoldMs = Math.Clamp((int)(Math.Round(ms / snapStep) * snapStep), minHold, dur - 100);
                _updatingControls = true;
                _txtHold.Text = page.TimelineHoldMs.ToString();
                _updatingControls = false;
                UpdateHeaderSummary();
                RedrawTracks();
            }
            else if (_draggingKf && _selectedKf != null && _selectedKfElement != null)
            {
                _selectedKf.TimeMs = Math.Max(0, (int)(Math.Round(ms / snapStep) * snapStep));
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
            if (!_draggingPlayhead && !_draggingKf && !_draggingHold && !_draggingLoopStart && !_draggingSpan) return;
            bool mutated = _draggingKf || _draggingHold || _draggingLoopStart || _draggingSpan;
            _draggingPlayhead = false;
            _draggingKf = false;
            _draggingHold = false;
            _draggingLoopStart = false;
            _draggingSpan = false;
            _dragSpanElement = null;
            _dragSpanOrigTimes.Clear();
            _trackCanvas.ReleaseMouseCapture();
            if (mutated) _onKeyframesMutated();
        }

        private void TrackCanvas_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            var pt = e.GetPosition(_trackCanvas);
            var page = _getPage();
            int dur = Math.Max(500, page.TimelineDurationMs);
            double w = Math.Max(200, _trackCanvas.ActualWidth);
            double clickMs = XToMs(pt.X);
            int snappedMs = (int)(Math.Round(clickMs / (_btnSnap.IsChecked == true ? 50.0 : 10.0)) * (_btnSnap.IsChecked == true ? 50.0 : 10.0));

            var cm = new ContextMenu();
            void AddItem(string header, Action act)
            {
                var mi = new MenuItem { Header = header };
                mi.Click += (_, __) => act();
                cm.Items.Add(mi);
            }

            if (pt.Y < RulerH)
            {
                AddItem($"🔁 Set Hold-Loop Start at {snappedMs / 1000.0:0.00}s", () =>
                {
                    int ls = Math.Clamp(snappedMs, 50, Math.Max(50, dur - 200));
                    page.TimelineLoopStartMs = ls;
                    if (page.TimelineHoldMs <= ls + 100 || page.TimelineHoldMs >= dur)
                        page.TimelineHoldMs = Math.Clamp(Math.Max(ls + 600, dur - 500), ls + 100, dur - 100);
                    _onKeyframesMutated();
                    Refresh();
                });
                if (page.TimelineLoopStartMs > 0)
                {
                    AddItem("✕ Clear Hold-Loop Start", () =>
                    {
                        page.TimelineLoopStartMs = 0;
                        _onKeyframesMutated();
                        Refresh();
                    });
                }
                cm.Items.Add(new Separator());
                AddItem($"📍 Set Hold Marker at {snappedMs / 1000.0:0.00}s", () =>
                {
                    page.TimelineHoldMs = Math.Clamp(snappedMs, 100, dur - 100);
                    if (page.TimelineLoopStartMs >= page.TimelineHoldMs)
                        page.TimelineLoopStartMs = 0;
                    _onKeyframesMutated();
                    Refresh();
                });
                if (page.TimelineHoldMs > 0)
                {
                    AddItem("✕ Clear Hold Marker", () =>
                    {
                        page.TimelineHoldMs = 0;
                        page.TimelineLoopStartMs = 0;
                        _onKeyframesMutated();
                        Refresh();
                    });
                }
                cm.IsOpen = true;
                e.Handled = true;
                return;
            }

            int hitVisualRow = HitTestVisualRow(pt.Y);
            if (hitVisualRow < 0) return;
            var (elIdx, hitPropTrack) = _visualRows[hitVisualRow];
            if (elIdx < 0 || elIdx >= page.Elements.Count) return;

            var el = page.Elements[elIdx];
            _selectedPropTrack = hitPropTrack != null ? (el.Id, hitPropTrack) : null;
            _selectElementIndex(elIdx);

            var rowKfs = hitPropTrack != null
                ? el.Keyframes.Where(k => k.AffectsProp(hitPropTrack)).OrderBy(k => k.TimeMs).ToList()
                : el.Keyframes;

            CgKeyframe? hitKf = null;
            foreach (var kf in rowKfs)
            {
                double kx = (kf.TimeMs / (double)dur) * (w - 16) + 8;
                if (Math.Abs(pt.X - kx) <= 9) { hitKf = kf; break; }
            }

            string? cleanPropName = hitPropTrack != null ? GetPropTrackMeta(hitPropTrack).Label.Replace("↳ ", "") : null;
            if (hitPropTrack != null && cleanPropName != null)
            {
                AddItem($"✕ Delete '{cleanPropName}' Sub-Timeline", () => ClearPropTrackAnimation(el, hitPropTrack));
                cm.Items.Add(new Separator());
            }

            if (hitKf != null)
            {
                _selectedKfElement = el;
                _selectedKf = hitKf;
                AddItem(hitPropTrack != null ? $"⧉ Duplicate '{cleanPropName}' Keyframe (+250ms)" : "⧉ Duplicate Keyframe (+250ms)", () =>
                {
                    var dup = hitKf.Clone();
                    if (hitPropTrack != null) dup.Props = hitPropTrack;
                    dup.TimeMs = Math.Min(60000, hitKf.TimeMs + 250);
                    el.Keyframes.Add(dup);
                    el.Keyframes.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
                    if (dup.TimeMs > page.TimelineDurationMs) page.TimelineDurationMs = dup.TimeMs;
                    _selectedKf = dup;
                    _onKeyframesMutated();
                    Refresh();
                });
                var easeMenu = new MenuItem { Header = hitPropTrack != null ? $"〰 Change '{cleanPropName}' Easing" : "〰 Change Easing" };
                foreach (var ez in CgPage.EasingTypes)
                {
                    string ezCopy = ez;
                    var sub = new MenuItem { Header = (hitKf.Easing == ezCopy ? "✓ " : "   ") + ezCopy };
                    sub.Click += (_, __) =>
                    {
                        var targetKf = hitPropTrack != null ? DetachPropKeyframe(el, hitKf, hitPropTrack) : hitKf;
                        targetKf.Easing = ezCopy;
                        _selectedKf = targetKf;
                        _onKeyframesMutated();
                        Refresh();
                    };
                    easeMenu.Items.Add(sub);
                }
                cm.Items.Add(easeMenu);
                AddItem("⇄ Reverse / Mirror Element Keyframes", () => ReverseElementKeyframes(el));
                cm.Items.Add(new Separator());
                AddItem(hitPropTrack != null ? $"✕ Delete '{cleanPropName}' Keyframe" : "✕ Delete Keyframe", () =>
                {
                    if (hitPropTrack != null)
                    {
                        var remaining = hitKf.GetAffectedProps()
                            .Where(p => !p.Equals(hitPropTrack, StringComparison.OrdinalIgnoreCase))
                            .ToList();
                        if (remaining.Count == 0) el.Keyframes.Remove(hitKf);
                        else hitKf.SetAffectedProps(remaining);
                    }
                    else
                    {
                        el.Keyframes.Remove(hitKf);
                    }
                    _selectedKf = null;
                    if (!page.HasTimeline) StopPlayback();
                    _onKeyframesMutated();
                    Refresh();
                });
            }
            else
            {
                if (hitPropTrack != null && cleanPropName != null)
                {
                    AddItem($"◆ Add '{cleanPropName}' Keyframe at {snappedMs / 1000.0:0.00}s", () =>
                    {
                        string easing = _cmbEasing.SelectedItem?.ToString() ?? "EaseInOutCubic";
                        _selectedKfElement = el;
                        _selectedKf = LocalCgTimeline.AddOrUpdatePropKeyframe(el, hitPropTrack, snappedMs, easing);
                        _onKeyframesMutated();
                        SeekTo(snappedMs);
                        Refresh();
                    });
                }
                AddItem($"◆ Add Full Keyframe at {snappedMs / 1000.0:0.00}s", () =>
                {
                    SeekTo(snappedMs);
                    AddKeyframeAtPlayhead();
                });
                if (_copiedKeyframes != null && _copiedKeyframes.Count > 0)
                    AddItem("📌 Paste Keyframes", PasteKeyframesToSelectedElement);
                if (el.HasKeyframes)
                {
                    AddItem("⇄ Reverse / Mirror Element Keyframes", () => ReverseElementKeyframes(el));
                    cm.Items.Add(new Separator());
                    AddItem($"🗑 Clear Keyframes on '{el.Name}'", () =>
                    {
                        el.Keyframes.Clear();
                        if (!page.HasTimeline) StopPlayback();
                        _onKeyframesMutated();
                        Refresh();
                    });
                }
            }

            cm.IsOpen = true;
            e.Handled = true;
        }
    }
}
