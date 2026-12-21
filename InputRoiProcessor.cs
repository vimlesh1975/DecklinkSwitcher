using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Crops a Region of Interest (ROI / digital zoom) from any 1920x1080 UYVY switcher source
    /// and scales it to full-frame 1920x1080 UYVY + 480x270 BGRA preview.
    /// </summary>
    internal static class InputRoiProcessor
    {
        public static unsafe void Render(byte[]? srcUyvy1080, byte[] dstUyvy1080, byte[] dstPreview480, ExtraSourceConfig cfg)
        {
            if (srcUyvy1080 == null || srcUyvy1080.Length < 1920 * 1080 * 2)
            {
                // Fill broadcast black in UYVY (U=128, Y=16, V=128, Y=16)
                fixed (byte* d = dstUyvy1080)
                {
                    uint* d32 = (uint*)d;
                    uint blackPair = 0x10801080u;
                    int pairs = (1920 * 1080) >> 1;
                    for (int i = 0; i < pairs; i++) d32[i] = blackPair;
                }
                Array.Clear(dstPreview480, 0, dstPreview480.Length);
                return;
            }

            double xPct = Math.Clamp(cfg.RoiXPercent, 0.0, 95.0);
            double yPct = Math.Clamp(cfg.RoiYPercent, 0.0, 95.0);
            double wPct = Math.Clamp(cfg.RoiWPercent, 5.0, 100.0 - xPct);
            double hPct = Math.Clamp(cfg.RoiHPercent, 5.0, 100.0 - yPct);

            double srcX0 = xPct * 0.01 * 1920.0;
            double srcY0 = yPct * 0.01 * 1080.0;
            double srcW = Math.Max(32.0, wPct * 0.01 * 1920.0);
            double srcH = Math.Max(18.0, hPct * 0.01 * 1080.0);

            double stepX = srcW / 1920.0;
            double stepY = srcH / 1080.0;

            fixed (byte* sBase = srcUyvy1080, dBase = dstUyvy1080, pBase = dstPreview480)
            {
                for (int y = 0; y < 1080; y++)
                {
                    int sy = (int)(srcY0 + y * stepY);
                    if (sy < 0) sy = 0; else if (sy > 1079) sy = 1079;
                    byte* sRow = sBase + sy * 1920 * 2;
                    byte* dRow = dBase + y * 1920 * 2;

                    for (int x = 0; x < 1920; x += 2)
                    {
                        int sx0 = (int)(srcX0 + x * stepX);
                        if (sx0 < 0) sx0 = 0; else if (sx0 > 1919) sx0 = 1919;
                        int sx1 = (int)(srcX0 + (x + 1) * stepX);
                        if (sx1 < 0) sx1 = 0; else if (sx1 > 1919) sx1 = 1919;

                        int pair0 = (sx0 & ~1) * 2;
                        int pair1 = (sx1 & ~1) * 2;

                        byte u = sRow[pair0];
                        byte y0 = sRow[pair0 + ((sx0 & 1) == 0 ? 1 : 3)];
                        byte v = sRow[pair0 + 2];
                        byte y1 = sRow[pair1 + ((sx1 & 1) == 0 ? 1 : 3)];

                        int di = x * 2;
                        dRow[di] = u;
                        dRow[di + 1] = y0;
                        dRow[di + 2] = v;
                        dRow[di + 3] = y1;
                    }

                    if ((y & 3) == 0)
                    {
                        int py = y >> 2;
                        byte* pRow = pBase + py * 480 * 4;
                        for (int px = 0; px < 480; px++)
                        {
                            int di = (px << 2) * 2;
                            int u = dRow[di] - 128;
                            int yv = dRow[di + 1] - 16;
                            int v = dRow[di + 2] - 128;

                            int c = 298 * yv;
                            int r = (c + 409 * v + 128) >> 8;
                            int g = (c - 100 * u - 208 * v + 128) >> 8;
                            int b = (c + 516 * u + 128) >> 8;

                            int pi = px * 4;
                            pRow[pi] = (byte)(b < 0 ? 0 : (b > 255 ? 255 : b));
                            pRow[pi + 1] = (byte)(g < 0 ? 0 : (g > 255 ? 255 : g));
                            pRow[pi + 2] = (byte)(r < 0 ? 0 : (r > 255 ? 255 : r));
                            pRow[pi + 3] = 255;
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Interactive visual ROI / Digital Zoom editor for an Input ROI extra source.
    /// Shows the live full-frame source with a draggable/resizable crop box + sliders & presets.
    /// </summary>
    public sealed class InputRoiEditorWindow : Window
    {
        private readonly ExtraSourceConfig _cfg;
        private readonly Func<string, byte[]?> _resolveSourceUyvy;
        private readonly Action _onChanged;

        private readonly WriteableBitmap _fullPreviewBmp = new WriteableBitmap(480, 270, 96, 96, PixelFormats.Bgra32, null);
        private readonly byte[] _fullPreviewBuf = new byte[480 * 270 * 4];
        private readonly DispatcherTimer _previewTimer;

        private readonly Canvas _overlayCanvas;
        private readonly System.Windows.Shapes.Rectangle _roiBox;
        private readonly System.Windows.Shapes.Rectangle _resizeHandle;
        private readonly TextBlock _lblCoords;

        private readonly Slider _sldX;
        private readonly Slider _sldY;
        private readonly Slider _sldW;
        private readonly Slider _sldH;
        private readonly CheckBox _chkLockAspect;
        private bool _updatingUi;

        // Drag state: 0=none, 1=move, 2=resizeBR
        private int _dragMode;
        private System.Windows.Point _dragStart;
        private double _startX, _startY, _startW, _startH;

        private const double CanvasW = 560;
        private const double CanvasH = 315;

        public InputRoiEditorWindow(
            ExtraSourceConfig cfg,
            List<string> availableSources,
            Func<string, byte[]?> resolveSourceUyvy,
            Action onChanged)
        {
            _cfg = cfg;
            _resolveSourceUyvy = resolveSourceUyvy;
            _onChanged = onChanged;

            Title = $"Input ROI / Digital Zoom — {cfg.Name}";
            Width = 900;
            Height = 520;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(18, 21, 28));
            Foreground = System.Windows.Media.Brushes.White;
            ResizeMode = ResizeMode.NoResize;

            var root = new Grid { Margin = new Thickness(14) };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(CanvasW + 8) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // Left: Live full-frame preview with interactive ROI box
            var leftStack = new StackPanel();
            leftStack.Children.Add(new TextBlock
            {
                Text = "DRAG BOX TO PAN  •  DRAG CORNER HANDLE TO ZOOM / RESIZE",
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                Margin = new Thickness(0, 0, 0, 6)
            });

            var previewBorder = new Border
            {
                Width = CanvasW + 2,
                Height = CanvasH + 2,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
                BorderThickness = new Thickness(1),
                Background = System.Windows.Media.Brushes.Black
            };

            var previewGrid = new Grid { Width = CanvasW, Height = CanvasH };
            previewGrid.Children.Add(new System.Windows.Controls.Image { Source = _fullPreviewBmp, Stretch = Stretch.Fill });

            _overlayCanvas = new Canvas { Width = CanvasW, Height = CanvasH, Background = System.Windows.Media.Brushes.Transparent };
            _roiBox = new System.Windows.Shapes.Rectangle
            {
                Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)),
                StrokeThickness = 2.5,
                Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(45, 56, 189, 248)),
                Cursor = System.Windows.Input.Cursors.SizeAll
            };
            _resizeHandle = new System.Windows.Shapes.Rectangle
            {
                Width = 14,
                Height = 14,
                Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)),
                Stroke = System.Windows.Media.Brushes.White,
                StrokeThickness = 1.5,
                Cursor = System.Windows.Input.Cursors.SizeNWSE
            };
            _overlayCanvas.Children.Add(_roiBox);
            _overlayCanvas.Children.Add(_resizeHandle);

            _roiBox.MouseLeftButtonDown += (s, e) =>
            {
                _dragMode = 1;
                _dragStart = e.GetPosition(_overlayCanvas);
                _startX = _cfg.RoiXPercent; _startY = _cfg.RoiYPercent;
                _startW = _cfg.RoiWPercent; _startH = _cfg.RoiHPercent;
                _overlayCanvas.CaptureMouse();
                e.Handled = true;
            };
            _resizeHandle.MouseLeftButtonDown += (s, e) =>
            {
                _dragMode = 2;
                _dragStart = e.GetPosition(_overlayCanvas);
                _startX = _cfg.RoiXPercent; _startY = _cfg.RoiYPercent;
                _startW = _cfg.RoiWPercent; _startH = _cfg.RoiHPercent;
                _overlayCanvas.CaptureMouse();
                e.Handled = true;
            };
            _overlayCanvas.MouseMove += OnCanvasMouseMove;
            _overlayCanvas.MouseLeftButtonUp += (_, __) =>
            {
                if (_dragMode != 0)
                {
                    _dragMode = 0;
                    _overlayCanvas.ReleaseMouseCapture();
                    _onChanged();
                }
            };

            previewGrid.Children.Add(_overlayCanvas);
            previewBorder.Child = previewGrid;
            leftStack.Children.Add(previewBorder);

            _lblCoords = new TextBlock
            {
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(147, 197, 253)),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 8, 0, 8)
            };
            leftStack.Children.Add(_lblCoords);

            // Quick presets row
            var presetRow = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
            void addPreset(string label, double x, double y, double w, double h)
            {
                var b = new Button
                {
                    Content = label,
                    Height = 26,
                    Padding = new Thickness(9, 0, 9, 0),
                    Margin = new Thickness(0, 0, 6, 6),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(35, 42, 56)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(60, 72, 92)),
                    FontSize = 11,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                b.Click += (_, __) =>
                {
                    _cfg.RoiXPercent = x;
                    _cfg.RoiYPercent = y;
                    _cfg.RoiWPercent = w;
                    _cfg.RoiHPercent = h;
                    SyncUiFromConfig();
                    _onChanged();
                };
                presetRow.Children.Add(b);
            }
            addPreset("Full (1×)", 0, 0, 100, 100);
            addPreset("Center 2×", 25, 25, 50, 50);
            addPreset("Center 3×", 33.3, 33.3, 33.4, 33.4);
            addPreset("Left Half", 0, 25, 50, 50);
            addPreset("Right Half", 50, 25, 50, 50);
            addPreset("Top-Left", 0, 0, 50, 50);
            addPreset("Top-Right", 50, 0, 50, 50);
            addPreset("Bottom-Left", 0, 50, 50, 50);
            addPreset("Bottom-Right", 50, 50, 50, 50);
            leftStack.Children.Add(presetRow);

            Grid.SetColumn(leftStack, 0);
            root.Children.Add(leftStack);

            // Right: Source selector + Sliders
            var rightStack = new StackPanel();
            rightStack.Children.Add(new TextBlock
            {
                Text = "SOURCE INPUT",
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                Margin = new Thickness(0, 0, 0, 4)
            });

            var cmbSrc = new ComboBox { Height = 28, FontSize = 12, Margin = new Thickness(0, 0, 0, 12) };
            foreach (var s in availableSources)
            {
                if (!string.Equals(s, cfg.Name, StringComparison.OrdinalIgnoreCase))
                    cmbSrc.Items.Add(s);
            }
            if (!string.IsNullOrWhiteSpace(cfg.RoiSource) && cmbSrc.Items.Contains(cfg.RoiSource))
                cmbSrc.SelectedItem = cfg.RoiSource;
            else if (cmbSrc.Items.Count > 0)
            {
                cmbSrc.SelectedIndex = 0;
                cfg.RoiSource = cmbSrc.SelectedItem?.ToString() ?? "";
            }
            cmbSrc.SelectionChanged += (_, __) =>
            {
                if (cmbSrc.SelectedItem is string s)
                {
                    _cfg.RoiSource = s;
                    _onChanged();
                    RefreshFullSourcePreview();
                }
            };
            rightStack.Children.Add(cmbSrc);

            _chkLockAspect = new CheckBox
            {
                Content = "Lock 16:9 Aspect Ratio",
                IsChecked = cfg.RoiLockAspect,
                Foreground = System.Windows.Media.Brushes.White,
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 12)
            };
            _chkLockAspect.Checked += (_, __) => { _cfg.RoiLockAspect = true; EnforceAspectAndBounds(); SyncUiFromConfig(); _onChanged(); };
            _chkLockAspect.Unchecked += (_, __) => { _cfg.RoiLockAspect = false; _onChanged(); };
            rightStack.Children.Add(_chkLockAspect);

            Slider addSlider(string label, double min, double max, double val, Action<double> setter)
            {
                var hdr = new DockPanel { Margin = new Thickness(0, 4, 0, 2) };
                var lbl = new TextBlock { Text = label, FontSize = 11.5, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(203, 213, 225)) };
                var valTxt = new TextBlock { Text = $"{val:0.0}%", FontSize = 11.5, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(147, 197, 253)), HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
                DockPanel.SetDock(valTxt, Dock.Right);
                hdr.Children.Add(valTxt);
                hdr.Children.Add(lbl);
                rightStack.Children.Add(hdr);

                var sld = new Slider { Minimum = min, Maximum = max, Value = val, Margin = new Thickness(0, 0, 0, 6) };
                sld.ValueChanged += (_, e) =>
                {
                    valTxt.Text = $"{e.NewValue:0.0}%";
                    if (_updatingUi) return;
                    setter(e.NewValue);
                    EnforceAspectAndBounds();
                    SyncUiFromConfig();
                    _onChanged();
                };
                rightStack.Children.Add(sld);
                return sld;
            }

            _sldX = addSlider("Left (X %)", 0, 95, cfg.RoiXPercent, v => _cfg.RoiXPercent = v);
            _sldY = addSlider("Top (Y %)", 0, 95, cfg.RoiYPercent, v => _cfg.RoiYPercent = v);
            _sldW = addSlider("Width (%)", 10, 100, cfg.RoiWPercent, v =>
            {
                _cfg.RoiWPercent = v;
                if (_cfg.RoiLockAspect) _cfg.RoiHPercent = v;
            });
            _sldH = addSlider("Height (%)", 10, 100, cfg.RoiHPercent, v =>
            {
                _cfg.RoiHPercent = v;
                if (_cfg.RoiLockAspect) _cfg.RoiWPercent = v;
            });

            var btnClose = new Button
            {
                Content = "Done",
                Height = 32,
                Margin = new Thickness(0, 16, 0, 0),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderThickness = new Thickness(0),
                FontWeight = FontWeights.Bold,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            btnClose.Click += (_, __) => Close();
            rightStack.Children.Add(btnClose);

            Grid.SetColumn(rightStack, 2);
            root.Children.Add(rightStack);
            Content = root;

            EnforceAspectAndBounds();
            SyncUiFromConfig();
            RefreshFullSourcePreview();

            _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(66) };
            _previewTimer.Tick += (_, __) => RefreshFullSourcePreview();
            _previewTimer.Start();
            Closed += (_, __) => _previewTimer.Stop();
        }

        private void OnCanvasMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (_dragMode == 0) return;
            var cur = e.GetPosition(_overlayCanvas);
            double dxPct = (cur.X - _dragStart.X) / CanvasW * 100.0;
            double dyPct = (cur.Y - _dragStart.Y) / CanvasH * 100.0;

            if (_dragMode == 1)
            {
                _cfg.RoiXPercent = Math.Clamp(_startX + dxPct, 0, 100.0 - _cfg.RoiWPercent);
                _cfg.RoiYPercent = Math.Clamp(_startY + dyPct, 0, 100.0 - _cfg.RoiHPercent);
            }
            else if (_dragMode == 2)
            {
                double newW = Math.Clamp(_startW + dxPct, 10.0, 100.0 - _startX);
                double newH = _cfg.RoiLockAspect
                    ? Math.Min(newW, 100.0 - _startY)
                    : Math.Clamp(_startH + dyPct, 10.0, 100.0 - _startY);
                if (_cfg.RoiLockAspect) newW = newH;
                _cfg.RoiWPercent = Math.Max(10.0, newW);
                _cfg.RoiHPercent = Math.Max(10.0, newH);
            }

            EnforceAspectAndBounds();
            SyncUiFromConfig();
            _onChanged();
        }

        private void EnforceAspectAndBounds()
        {
            _cfg.RoiWPercent = Math.Clamp(_cfg.RoiWPercent, 10.0, 100.0);
            _cfg.RoiHPercent = _cfg.RoiLockAspect ? _cfg.RoiWPercent : Math.Clamp(_cfg.RoiHPercent, 10.0, 100.0);
            _cfg.RoiXPercent = Math.Clamp(_cfg.RoiXPercent, 0.0, 100.0 - _cfg.RoiWPercent);
            _cfg.RoiYPercent = Math.Clamp(_cfg.RoiYPercent, 0.0, 100.0 - _cfg.RoiHPercent);
        }

        private void SyncUiFromConfig()
        {
            _updatingUi = true;
            try
            {
                _sldX.Value = _cfg.RoiXPercent;
                _sldY.Value = _cfg.RoiYPercent;
                _sldW.Value = _cfg.RoiWPercent;
                _sldH.Value = _cfg.RoiHPercent;

                double bx = _cfg.RoiXPercent * 0.01 * CanvasW;
                double by = _cfg.RoiYPercent * 0.01 * CanvasH;
                double bw = _cfg.RoiWPercent * 0.01 * CanvasW;
                double bh = _cfg.RoiHPercent * 0.01 * CanvasH;

                Canvas.SetLeft(_roiBox, bx);
                Canvas.SetTop(_roiBox, by);
                _roiBox.Width = Math.Max(8, bw);
                _roiBox.Height = Math.Max(8, bh);

                Canvas.SetLeft(_resizeHandle, bx + bw - 7);
                Canvas.SetTop(_resizeHandle, by + bh - 7);

                int px = (int)Math.Round(_cfg.RoiXPercent * 19.2);
                int py = (int)Math.Round(_cfg.RoiYPercent * 10.8);
                int pw = (int)Math.Round(_cfg.RoiWPercent * 19.2);
                int ph = (int)Math.Round(_cfg.RoiHPercent * 10.8);
                double zoom = 100.0 / Math.Max(1.0, _cfg.RoiWPercent);
                _lblCoords.Text = $"Region: {pw}×{ph} px @ ({px}, {py})   •   Zoom: {zoom:0.00}×";
            }
            finally
            {
                _updatingUi = false;
            }
        }

        private unsafe void RefreshFullSourcePreview()
        {
            if (string.IsNullOrWhiteSpace(_cfg.RoiSource)) return;
            var uyvy = _resolveSourceUyvy(_cfg.RoiSource);
            if (uyvy == null || uyvy.Length < 1920 * 1080 * 2) return;

            fixed (byte* s = uyvy, p = _fullPreviewBuf)
            {
                for (int py = 0; py < 270; py++)
                {
                    byte* sRow = s + (py << 2) * 1920 * 2;
                    byte* pRow = p + py * 480 * 4;
                    for (int px = 0; px < 480; px++)
                    {
                        int si = (px << 2) * 2;
                        int u = sRow[si] - 128;
                        int yv = sRow[si + 1] - 16;
                        int v = sRow[si + 2] - 128;
                        int c = 298 * yv;
                        int r = (c + 409 * v + 128) >> 8;
                        int g = (c - 100 * u - 208 * v + 128) >> 8;
                        int b = (c + 516 * u + 128) >> 8;
                        int pi = px * 4;
                        pRow[pi] = (byte)(b < 0 ? 0 : (b > 255 ? 255 : b));
                        pRow[pi + 1] = (byte)(g < 0 ? 0 : (g > 255 ? 255 : g));
                        pRow[pi + 2] = (byte)(r < 0 ? 0 : (r > 255 ? 255 : r));
                        pRow[pi + 3] = 255;
                    }
                }
            }
            _fullPreviewBmp.WritePixels(new Int32Rect(0, 0, 480, 270), _fullPreviewBuf, 480 * 4, 0);
        }
    }
}

