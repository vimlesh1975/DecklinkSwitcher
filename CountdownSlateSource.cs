using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Built-in Countdown / "Starting Soon / BRB" Slate source rendering 1920x1080 UYVY + 480x270 BGRA
    /// with duration or wall-clock target countdown, custom branding, optional logo, and Auto-Take on 00:00.
    /// </summary>
    public sealed class CountdownSlateSource : IDisposable
    {
        public event Action<byte[]>? OnUyvy1080Frame;
        public event Action<byte[]>? OnPreviewBufferUpdated;
        public event Action<string>? OnStatusChanged;
        public event Action<string>? OnCountdownReachedZero;

        public string Heading { get; private set; } = "STARTING SOON";
        public string Subtitle { get; private set; } = "We'll be live shortly — thank you for watching";
        public bool UseTargetClock { get; private set; }
        public string TargetClockHHmm { get; private set; } = "19:00";
        public int DurationSeconds { get; private set; } = 300;
        public string BgHex { get; private set; } = "#0B1120";
        public string AccentHex { get; private set; } = "#38BDF8";
        public string LogoPath { get; private set; } = "";
        public string AutoTakeSource { get; private set; } = "(None)";

        public bool IsRunning { get; private set; } = true;
        private double _remainingSeconds = 300;
        private DateTime? _targetDateTime;
        private long _lastTickMs;
        private bool _zeroTriggered;
        private System.Threading.Timer? _timer;
        private Bitmap? _cachedLogo;
        private string _cachedLogoPath = "";
        private readonly object _renderLock = new();
        private volatile bool _disposed;

        public CountdownSlateSource()
        {
            _lastTickMs = Environment.TickCount64;
            _timer = new System.Threading.Timer(_ => Tick(), null, 150, 250);
        }

        public void Configure(
            string heading,
            string subtitle,
            bool useTargetClock,
            string targetClockHHmm,
            int durationSeconds,
            string bgHex,
            string accentHex,
            string logoPath,
            string autoTakeSource,
            bool resetTimer = false)
        {
            lock (_renderLock)
            {
                bool targetChanged = UseTargetClock != useTargetClock ||
                                     !string.Equals(TargetClockHHmm, string.IsNullOrWhiteSpace(targetClockHHmm) ? "19:00" : targetClockHHmm.Trim(), StringComparison.OrdinalIgnoreCase);

                Heading = string.IsNullOrWhiteSpace(heading) ? "STARTING SOON" : heading.Trim();
                Subtitle = subtitle?.Trim() ?? "";
                UseTargetClock = useTargetClock;
                TargetClockHHmm = string.IsNullOrWhiteSpace(targetClockHHmm) ? "19:00" : targetClockHHmm.Trim();
                DurationSeconds = Math.Clamp(durationSeconds, 5, 86400);
                BgHex = string.IsNullOrWhiteSpace(bgHex) ? "#0B1120" : bgHex;
                AccentHex = string.IsNullOrWhiteSpace(accentHex) ? "#38BDF8" : accentHex;
                LogoPath = logoPath ?? "";
                AutoTakeSource = string.IsNullOrWhiteSpace(autoTakeSource) ? "(None)" : autoTakeSource;

                if (resetTimer || targetChanged)
                {
                    _remainingSeconds = DurationSeconds;
                    _zeroTriggered = false;
                    _targetDateTime = UseTargetClock ? ComputeNextTargetDateTime() : null;
                }
                _lastTickMs = Environment.TickCount64;
            }
            RenderNow();
        }

        public void ToggleRun()
        {
            lock (_renderLock)
            {
                IsRunning = !IsRunning;
                _lastTickMs = Environment.TickCount64;
                if (IsRunning && _remainingSeconds <= 0.1 && !UseTargetClock)
                {
                    _remainingSeconds = DurationSeconds;
                    _zeroTriggered = false;
                }
            }
            RenderNow();
        }

        public void Reset()
        {
            lock (_renderLock)
            {
                _remainingSeconds = DurationSeconds;
                _zeroTriggered = false;
                _targetDateTime = UseTargetClock ? ComputeNextTargetDateTime() : null;
                _lastTickMs = Environment.TickCount64;
            }
            RenderNow();
        }

        private void Tick()
        {
            if (_disposed) return;
            bool fireZero = false;
            string autoTarget = "(None)";

            lock (_renderLock)
            {
                long now = Environment.TickCount64;
                double dt = Math.Clamp((now - _lastTickMs) / 1000.0, 0.0, 2.0);
                _lastTickMs = now;

                if (UseTargetClock)
                {
                    if (_zeroTriggered)
                    {
                        // Hold at 00:00 until the operator clicks Reset or reconfigures target time
                        _remainingSeconds = 0.0;
                    }
                    else
                    {
                        _targetDateTime ??= ComputeNextTargetDateTime();
                        double rem = _targetDateTime.HasValue
                            ? Math.Max(0.0, (_targetDateTime.Value - DateTime.Now).TotalSeconds)
                            : 0.0;
                        _remainingSeconds = rem;
                        if (rem <= 0.05)
                        {
                            _remainingSeconds = 0.0;
                            _zeroTriggered = true;
                            fireZero = true;
                            autoTarget = AutoTakeSource;
                        }
                    }
                }
                else if (IsRunning)
                {
                    _remainingSeconds = Math.Max(0.0, _remainingSeconds - dt);
                    if (_remainingSeconds <= 0.05 && !_zeroTriggered)
                    {
                        _zeroTriggered = true;
                        IsRunning = false;
                        fireZero = true;
                        autoTarget = AutoTakeSource;
                    }
                }
            }

            RenderNow();

            if (fireZero && !string.IsNullOrWhiteSpace(autoTarget) && autoTarget != "(None)")
            {
                OnCountdownReachedZero?.Invoke(autoTarget);
            }
        }

        private DateTime? ComputeNextTargetDateTime()
        {
            if (TimeSpan.TryParse(TargetClockHHmm, out var ts))
            {
                var now = DateTime.Now;
                var target = now.Date + ts;
                if (target <= now)
                    target = target.AddDays(1);
                return target;
            }
            return null;
        }

        private Bitmap? GetLogoBitmap()
        {
            if (string.IsNullOrWhiteSpace(LogoPath) || !File.Exists(LogoPath))
            {
                _cachedLogo?.Dispose();
                _cachedLogo = null;
                _cachedLogoPath = "";
                return null;
            }
            if (!string.Equals(_cachedLogoPath, LogoPath, StringComparison.OrdinalIgnoreCase))
            {
                _cachedLogo?.Dispose();
                _cachedLogo = null;
                _cachedLogoPath = LogoPath;
                try { _cachedLogo = new Bitmap(LogoPath); } catch { }
            }
            return _cachedLogo;
        }

        public void RenderNow()
        {
            if (_disposed) return;

            string heading, subtitle, bgHex, accentHex, timeText;
            double progress;
            bool running;
            Bitmap? logo;

            lock (_renderLock)
            {
                heading = Heading;
                subtitle = Subtitle;
                bgHex = BgHex;
                accentHex = AccentHex;
                running = IsRunning || UseTargetClock;
                logo = GetLogoBitmap();

                int secs = (int)Math.Ceiling(_remainingSeconds);
                if (_zeroTriggered && secs <= 0)
                    timeText = "00:00";
                else if (secs >= 3600)
                    timeText = $"{secs / 3600:D2}:{(secs % 3600) / 60:D2}:{secs % 60:D2}";
                else
                    timeText = $"{secs / 60:D2}:{secs % 60:D2}";

                double denom = Math.Max(1.0, UseTargetClock ? 3600.0 : DurationSeconds);
                progress = Math.Clamp(1.0 - (_remainingSeconds / denom), 0.0, 1.0);
            }

            System.Drawing.Color cBg = ParseColor(bgHex, System.Drawing.Color.FromArgb(11, 17, 32));
            System.Drawing.Color cBgDark = System.Drawing.Color.FromArgb(
                Math.Max(0, cBg.R - 14), Math.Max(0, cBg.G - 14), Math.Max(0, cBg.B - 14));
            System.Drawing.Color cAccent = ParseColor(accentHex, System.Drawing.Color.FromArgb(56, 189, 248));

            using var bmp = new Bitmap(1920, 1080, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

                // Subtle broadcast radial/linear gradient background
                using (var bgBrush = new System.Drawing.Drawing2D.LinearGradientBrush(
                    new PointF(0, 0), new PointF(1920, 1080), cBg, cBgDark))
                {
                    g.FillRectangle(bgBrush, 0, 0, 1920, 1080);
                }

                // Top & bottom subtle accent bars
                using (var accBrush = new SolidBrush(cAccent))
                {
                    g.FillRectangle(accBrush, 0, 0, 1920, 8);
                    g.FillRectangle(accBrush, 0, 1072, 1920, 8);
                }

                // Optional Logo at top-center
                int topY = 175;
                if (logo != null)
                {
                    float scale = Math.Min(360f / Math.Max(1, logo.Width), 150f / Math.Max(1, logo.Height));
                    int lw = (int)Math.Round(logo.Width * scale);
                    int lh = (int)Math.Round(logo.Height * scale);
                    g.DrawImage(logo, (1920 - lw) / 2, 72, lw, lh);
                    topY = 250;
                }

                using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

                // Heading
                using (var headFont = new Font("Segoe UI", 64f, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel))
                using (var accBrush = new SolidBrush(cAccent))
                {
                    g.DrawString(heading, headFont, accBrush, new RectangleF(80, topY, 1760, 96), sf);
                }

                // Big Countdown Digits
                using (var timeFont = new Font("Consolas", 230f, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel))
                using (var shadowBrush = new SolidBrush(System.Drawing.Color.FromArgb(130, 0, 0, 0)))
                using (var whiteBrush = new SolidBrush(System.Drawing.Color.White))
                {
                    g.DrawString(timeText, timeFont, shadowBrush, new RectangleF(88, topY + 136, 1760, 290), sf);
                    g.DrawString(timeText, timeFont, whiteBrush, new RectangleF(80, topY + 128, 1760, 290), sf);
                }

                // Progress bar
                int barW = 920;
                int barX = (1920 - barW) / 2;
                int barY = topY + 450;
                using (var trackBrush = new SolidBrush(System.Drawing.Color.FromArgb(55, 255, 255, 255)))
                using (var fillBrush = new SolidBrush(cAccent))
                {
                    g.FillRectangle(trackBrush, barX, barY, barW, 12);
                    g.FillRectangle(fillBrush, barX, barY, (int)Math.Round(barW * progress), 12);
                }

                // Subtitle
                if (!string.IsNullOrWhiteSpace(subtitle))
                {
                    using var subFont = new Font("Segoe UI", 36f, System.Drawing.FontStyle.Regular, GraphicsUnit.Pixel);
                    using var subBrush = new SolidBrush(System.Drawing.Color.FromArgb(215, 226, 232, 240));
                    g.DrawString(subtitle, subFont, subBrush, new RectangleF(120, barY + 48, 1680, 90), sf);
                }
            }

            byte[] uyvy = ConvertBitmap1080ToUyvy(bmp);
            byte[] prev = DownscaleToBgra480(bmp);
            OnUyvy1080Frame?.Invoke(uyvy);
            OnPreviewBufferUpdated?.Invoke(prev);
            OnStatusChanged?.Invoke($"{(running ? "● " : "⏸ ")}{timeText}  •  {heading}");
        }

        private static System.Drawing.Color ParseColor(string hex, System.Drawing.Color fallback)
        {
            try { return ColorTranslator.FromHtml(hex); }
            catch { return fallback; }
        }

        private static unsafe byte[] ConvertBitmap1080ToUyvy(Bitmap bmp)
        {
            byte[] uyvy = new byte[1920 * 1080 * 2];
            var data = bmp.LockBits(new Rectangle(0, 0, 1920, 1080), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                byte* srcBase = (byte*)data.Scan0;
                int stride = data.Stride;
                fixed (byte* dstBase = uyvy)
                {
                    byte* dPtr = dstBase;
                    Parallel.For(0, 1080, MainWindow.Parallel4, y =>
                    {
                        byte* row = srcBase + y * stride;
                        byte* d = dPtr + y * 1920 * 2;
                        for (int x = 0; x < 1920; x += 2)
                        {
                            int b0 = row[0], g0 = row[1], r0 = row[2];
                            int b1 = row[4], g1 = row[5], r1 = row[6];
                            row += 8;

                            int y0 = ((47 * r0 + 157 * g0 + 16 * b0 + 128) >> 8) + 16;
                            int y1 = ((47 * r1 + 157 * g1 + 16 * b1 + 128) >> 8) + 16;
                            int rAvg = (r0 + r1) >> 1, gAvg = (g0 + g1) >> 1, bAvg = (b0 + b1) >> 1;
                            int u = ((-26 * rAvg - 87 * gAvg + 112 * bAvg + 128) >> 8) + 128;
                            int v = ((112 * rAvg - 102 * gAvg - 10 * bAvg + 128) >> 8) + 128;

                            d[0] = (byte)Math.Clamp(u, 16, 240);
                            d[1] = (byte)Math.Clamp(y0, 16, 235);
                            d[2] = (byte)Math.Clamp(v, 16, 240);
                            d[3] = (byte)Math.Clamp(y1, 16, 235);
                            d += 4;
                        }
                    });
                }
            }
            finally { bmp.UnlockBits(data); }
            return uyvy;
        }

        private static byte[] DownscaleToBgra480(Bitmap bmp1080)
        {
            using var prev = new Bitmap(480, 270, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(prev))
            {
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.DrawImage(bmp1080, 0, 0, 480, 270);
            }
            byte[] bgra = new byte[480 * 270 * 4];
            var data = prev.LockBits(new Rectangle(0, 0, 480, 270), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try { Marshal.Copy(data.Scan0, bgra, 0, bgra.Length); }
            finally { prev.UnlockBits(data); }
            return bgra;
        }

        public void Dispose()
        {
            _disposed = true;
            try { _timer?.Dispose(); } catch { }
            _timer = null;
            lock (_renderLock)
            {
                try { _cachedLogo?.Dispose(); } catch { }
                _cachedLogo = null;
            }
        }
    }

    public sealed class CountdownSlateEditorWindow : Window
    {
        public CountdownSlateEditorWindow(
            ExtraSourceConfig cfg,
            CountdownSlateSource slate,
            IReadOnlyList<string> availableSources,
            Action onChanged)
        {
            Title = $"⏳ Countdown Slate — {cfg.Name}";
            Width = 460;
            Height = 450;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(17, 24, 39));
            Foreground = System.Windows.Media.Brushes.White;

            var root = new StackPanel { Margin = new Thickness(16) };

            TextBox MakeBox(string val) => new()
            {
                Text = val,
                Height = 26,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(71, 85, 105)),
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 0, 6, 0)
            };

            DockPanel Row(string label, UIElement ctrl)
            {
                var dp = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
                dp.Children.Add(new TextBlock
                {
                    Text = label,
                    Width = 128,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(203, 213, 225))
                });
                dp.Children.Add(ctrl);
                return dp;
            }

            var txtHead = MakeBox(cfg.CountdownHeading);
            var txtSub = MakeBox(cfg.CountdownSubtitle);
            var chkClock = new CheckBox
            {
                Content = "Count down to Target Wall-Clock Time (HH:mm)",
                IsChecked = cfg.CountdownUseClock,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252)),
                Margin = new Thickness(0, 2, 0, 8),
                FontSize = 11.5
            };
            var txtDur = MakeBox(cfg.CountdownDurationSec.ToString());
            var txtTargetClock = MakeBox(cfg.CountdownTargetClock);

            var cmbAutoTake = new ComboBox { Height = 26, FontSize = 11.5 };
            cmbAutoTake.Items.Add("(None)");
            foreach (var s in availableSources) cmbAutoTake.Items.Add(s);
            cmbAutoTake.SelectedItem = cmbAutoTake.Items.Contains(cfg.CountdownAutoTakeSource) ? cfg.CountdownAutoTakeSource : "(None)";

            var btnLogo = new Button
            {
                Content = string.IsNullOrWhiteSpace(cfg.CountdownLogoPath) ? "🖼 Select Logo PNG..." : $"🖼 {Path.GetFileName(cfg.CountdownLogoPath)}",
                Height = 26,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 58, 138)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            btnLogo.Click += (_, __) =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Images (*.png;*.jpg)|*.png;*.jpg|All Files (*.*)|*.*" };
                if (dlg.ShowDialog(this) == true)
                {
                    cfg.CountdownLogoPath = dlg.FileName;
                    btnLogo.Content = $"🖼 {Path.GetFileName(cfg.CountdownLogoPath)}";
                }
            };

            string bgHex = string.IsNullOrWhiteSpace(cfg.ColorHex) ? "#0B1120" : cfg.ColorHex;
            string accHex = string.IsNullOrWhiteSpace(cfg.CountdownAccentHex) ? "#38BDF8" : cfg.CountdownAccentHex;
            var colorRow = new StackPanel { Orientation = Orientation.Horizontal };
            Border MakeSwatch(string init, Action<string> onPick)
            {
                var b = new Border
                {
                    Width = 30, Height = 24, CornerRadius = new CornerRadius(4),
                    BorderBrush = System.Windows.Media.Brushes.LightGray, BorderThickness = new Thickness(1),
                    Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(init)),
                    Cursor = Cursors.Hand
                };
                string c = init;
                b.MouseLeftButtonDown += (_, __) =>
                {
                    using var cd = new System.Windows.Forms.ColorDialog();
                    try { cd.Color = ColorTranslator.FromHtml(c); } catch { }
                    if (cd.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    {
                        c = $"#{cd.Color.R:X2}{cd.Color.G:X2}{cd.Color.B:X2}";
                        b.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(cd.Color.R, cd.Color.G, cd.Color.B));
                        onPick(c);
                    }
                };
                return b;
            }
            colorRow.Children.Add(MakeSwatch(bgHex, h => bgHex = h));
            colorRow.Children.Add(new TextBlock { Text = "BG", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 14, 0), FontSize = 11 });
            colorRow.Children.Add(MakeSwatch(accHex, h => accHex = h));
            colorRow.Children.Add(new TextBlock { Text = "Accent", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), FontSize = 11 });

            root.Children.Add(Row("Heading:", txtHead));
            root.Children.Add(Row("Subtitle:", txtSub));
            root.Children.Add(chkClock);
            root.Children.Add(Row("Duration (sec):", txtDur));
            root.Children.Add(Row("Target Time (24h):", txtTargetClock));
            root.Children.Add(Row("Auto-Take at 00:00:", cmbAutoTake));
            root.Children.Add(Row("Logo Overlay:", btnLogo));
            root.Children.Add(Row("Colors:", colorRow));

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            var btnReset = new Button
            {
                Content = "↺ Apply & Reset",
                Height = 30,
                Padding = new Thickness(12, 0, 12, 0),
                Margin = new Thickness(0, 0, 8, 0),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(14, 116, 144)),
                Foreground = System.Windows.Media.Brushes.White,
                FontWeight = FontWeights.SemiBold,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            var btnApply = new Button
            {
                Content = "Apply",
                Width = 90,
                Height = 30,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235)),
                Foreground = System.Windows.Media.Brushes.White,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };

            void Save(bool reset)
            {
                cfg.CountdownHeading = txtHead.Text.Trim();
                cfg.CountdownSubtitle = txtSub.Text.Trim();
                cfg.CountdownUseClock = chkClock.IsChecked == true;
                cfg.CountdownDurationSec = int.TryParse(txtDur.Text.Trim(), out int d) ? Math.Clamp(d, 5, 86400) : 300;
                cfg.CountdownTargetClock = txtTargetClock.Text.Trim();
                cfg.CountdownAutoTakeSource = cmbAutoTake.SelectedItem?.ToString() ?? "(None)";
                cfg.ColorHex = bgHex;
                cfg.CountdownAccentHex = accHex;
                slate.Configure(cfg.CountdownHeading, cfg.CountdownSubtitle, cfg.CountdownUseClock, cfg.CountdownTargetClock,
                    cfg.CountdownDurationSec, cfg.ColorHex, cfg.CountdownAccentHex, cfg.CountdownLogoPath, cfg.CountdownAutoTakeSource, reset);
                onChanged();
            }

            btnReset.Click += (_, __) => Save(true);
            btnApply.Click += (_, __) => { Save(false); Close(); };

            btnRow.Children.Add(btnReset);
            btnRow.Children.Add(btnApply);
            root.Children.Add(btnRow);
            Content = root;
        }
    }
}
