using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Built-in procedural broadcast Stinger generator creating alpha-channel 1920x1080 PNG sequences
    /// (Diagonal Swish, Double Bar Wipe, Center Burst) with custom brand colors and optional title text.
    /// </summary>
    public sealed class StingerGeneratorWindow : Window
    {
        public string? GeneratedFolderPath { get; private set; }

        private readonly ComboBox _cmbStyle;
        private readonly TextBox _txtTitle;
        private readonly TextBox _txtFrames;
        private string _primaryHex = "#1D4ED8";
        private string _accentHex = "#38BDF8";
        private readonly Border _swatchPrimary;
        private readonly Border _swatchAccent;
        private readonly Button _btnGenerate;
        private readonly TextBlock _txtStatus;

        public StingerGeneratorWindow()
        {
            Title = "✨ Procedural Brand Wipe Stinger Generator";
            Width = 430;
            Height = 320;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(17, 24, 39));
            Foreground = System.Windows.Media.Brushes.White;

            var root = new StackPanel { Margin = new Thickness(16) };

            root.Children.Add(new TextBlock
            {
                Text = "Generate a crisp 1080p alpha wipe stinger — no external video needed.",
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 0, 12)
            });

            // Style
            var styleRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            styleRow.Children.Add(MakeLabel("Motion Style:", 110));
            _cmbStyle = new ComboBox { Height = 26, FontSize = 11.5 };
            _cmbStyle.Items.Add("Diagonal Broadcast Swish");
            _cmbStyle.Items.Add("Double Bar Wipe");
            _cmbStyle.Items.Add("Center Split Burst");
            _cmbStyle.SelectedIndex = 0;
            styleRow.Children.Add(_cmbStyle);
            root.Children.Add(styleRow);

            // Title text
            var titleRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            titleRow.Children.Add(MakeLabel("Center Text:", 110));
            _txtTitle = new TextBox
            {
                Text = "LIVE",
                Height = 26,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(71, 85, 105)),
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 0, 6, 0)
            };
            titleRow.Children.Add(_txtTitle);
            root.Children.Add(titleRow);

            // Colors
            var colorRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            colorRow.Children.Add(MakeLabel("Brand Colors:", 110));
            _swatchPrimary = MakeColorSwatch(_primaryHex, hex => _primaryHex = hex);
            var lblP = new TextBlock { Text = "Primary", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 14, 0), FontSize = 11, Foreground = System.Windows.Media.Brushes.LightGray };
            _swatchAccent = MakeColorSwatch(_accentHex, hex => _accentHex = hex);
            var lblA = new TextBlock { Text = "Accent", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), FontSize = 11, Foreground = System.Windows.Media.Brushes.LightGray };
            colorRow.Children.Add(_swatchPrimary);
            colorRow.Children.Add(lblP);
            colorRow.Children.Add(_swatchAccent);
            colorRow.Children.Add(lblA);
            root.Children.Add(colorRow);

            // Frames
            var frameRow = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
            frameRow.Children.Add(MakeLabel("Frame Count:", 110));
            _txtFrames = new TextBox
            {
                Text = "24",
                Width = 60,
                Height = 26,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(71, 85, 105)),
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
            frameRow.Children.Add(_txtFrames);
            root.Children.Add(frameRow);

            _txtStatus = new TextBlock
            {
                Text = "Ready (Cut-Point recommended: 50%)",
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252)),
                FontSize = 11,
                Margin = new Thickness(0, 0, 0, 10)
            };
            root.Children.Add(_txtStatus);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnCancel = new Button
            {
                Content = "Cancel",
                Width = 84,
                Height = 30,
                Margin = new Thickness(0, 0, 8, 0),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            btnCancel.Click += (_, __) => { DialogResult = false; Close(); };

            _btnGenerate = new Button
            {
                Content = "✨ Generate & Load",
                Width = 148,
                Height = 30,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235)),
                Foreground = System.Windows.Media.Brushes.White,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            _btnGenerate.Click += async (_, __) => await GenerateAsync();

            btnRow.Children.Add(btnCancel);
            btnRow.Children.Add(_btnGenerate);
            root.Children.Add(btnRow);

            Content = root;
        }

        private static TextBlock MakeLabel(string text, double width) => new()
        {
            Text = text,
            Width = width,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(203, 213, 225))
        };

        private Border MakeColorSwatch(string initialHex, Action<string> onPick)
        {
            var b = new Border
            {
                Width = 30,
                Height = 24,
                CornerRadius = new CornerRadius(4),
                BorderBrush = System.Windows.Media.Brushes.LightGray,
                BorderThickness = new Thickness(1),
                Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(initialHex)),
                Cursor = Cursors.Hand
            };
            string cur = initialHex;
            b.MouseLeftButtonDown += (_, __) =>
            {
                using var cd = new System.Windows.Forms.ColorDialog();
                try { cd.Color = ColorTranslator.FromHtml(cur); } catch { }
                if (cd.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    cur = $"#{cd.Color.R:X2}{cd.Color.G:X2}{cd.Color.B:X2}";
                    b.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(cd.Color.R, cd.Color.G, cd.Color.B));
                    onPick(cur);
                }
            };
            return b;
        }

        private async Task GenerateAsync()
        {
            _btnGenerate.IsEnabled = false;
            int style = _cmbStyle.SelectedIndex;
            string title = _txtTitle.Text?.Trim() ?? "";
            int frames = int.TryParse(_txtFrames.Text?.Trim(), out int f) ? Math.Clamp(f, 12, 60) : 24;
            var cPrimary = ColorTranslator.FromHtml(_primaryHex);
            var cAccent = ColorTranslator.FromHtml(_accentHex);

            string styleSlug = style switch
            {
                0 => "DiagonalSwish",
                1 => "DoubleBar",
                _ => "CenterSplit"
            };
            string rawLabel = string.IsNullOrWhiteSpace(title) ? styleSlug : title;
            string safeLabel = string.Concat(rawLabel.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'));
            if (string.IsNullOrWhiteSpace(safeLabel)) safeLabel = styleSlug;
            if (safeLabel.Length > 24) safeLabel = safeLabel.Substring(0, 24);
            string subFolder = $"{safeLabel}_{DateTime.Now:yyyyMMdd_HHmmss}";

            string folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "DecklinkSwitcher",
                "GeneratedStingers",
                subFolder);

            _txtStatus.Text = $"Rendering {frames} HD alpha frames...";

            try
            {
                await Task.Run(() =>
                {
                    Directory.CreateDirectory(folder);

                    using var font = new Font("Segoe UI", 118f, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
                    using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

                    for (int i = 0; i < frames; i++)
                    {
                        double t = frames <= 1 ? 0.5 : i / (double)(frames - 1);
                        using var bmp = new Bitmap(1920, 1080, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        using (var g = Graphics.FromImage(bmp))
                        {
                            g.Clear(System.Drawing.Color.Transparent);
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

                            if (style == 0) // Diagonal Broadcast Swish
                            {
                                float leadX = (float)(-550 + t * 4400);
                                float bandW = 2400f;
                                float skew = 340f;

                                // Outer accent stripe
                                using var accBrush = new SolidBrush(cAccent);
                                g.FillPolygon(accBrush, new[]
                                {
                                    new PointF(leadX - bandW - 90, 0),
                                    new PointF(leadX + 90, 0),
                                    new PointF(leadX + 90 - skew, 1080),
                                    new PointF(leadX - bandW - 90 - skew, 1080)
                                });

                                // Core primary gradient wipe
                                using var primBrush = new System.Drawing.Drawing2D.LinearGradientBrush(new PointF(0, 0), new PointF(1920, 1080), cPrimary, ControlPaintDark(cPrimary));
                                g.FillPolygon(primBrush, new[]
                                {
                                    new PointF(leadX - bandW, 0),
                                    new PointF(leadX, 0),
                                    new PointF(leadX - skew, 1080),
                                    new PointF(leadX - bandW - skew, 1080)
                                });
                            }
                            else if (style == 1) // Double Bar Wipe
                            {
                                double coverage = t <= 0.5 ? EaseInOut(t * 2.0) : EaseInOut((1.0 - t) * 2.0);
                                float h = (float)(560.0 * coverage);
                                if (h > 1f)
                                {
                                    using var primBrush = new SolidBrush(cPrimary);
                                    using var accBrush = new SolidBrush(cAccent);
                                    g.FillRectangle(primBrush, 0, 0, 1920, h);
                                    g.FillRectangle(accBrush, 0, h - 18, 1920, 18);
                                    g.FillRectangle(primBrush, 0, 1080 - h, 1920, h);
                                    g.FillRectangle(accBrush, 0, 1080 - h, 1920, 18);
                                }
                            }
                            else // Center Split Burst
                            {
                                double coverage = t <= 0.5 ? EaseInOut(t * 2.0) : EaseInOut((1.0 - t) * 2.0);
                                float w = (float)(1020.0 * coverage);
                                if (w > 1f)
                                {
                                    using var primBrush = new SolidBrush(cPrimary);
                                    using var accBrush = new SolidBrush(cAccent);
                                    g.FillRectangle(primBrush, 0, 0, w, 1080);
                                    g.FillRectangle(accBrush, w - 22, 0, 22, 1080);
                                    g.FillRectangle(primBrush, 1920 - w, 0, w, 1080);
                                    g.FillRectangle(accBrush, 1920 - w, 0, 22, 1080);
                                }
                            }

                            // Center Brand Title during peak coverage (t in 0.25..0.75)
                            if (!string.IsNullOrWhiteSpace(title) && t >= 0.22 && t <= 0.78)
                            {
                                double alphaF = 1.0 - Math.Abs(t - 0.5) / 0.28;
                                int alpha = Math.Clamp((int)Math.Round(alphaF * 255.0), 0, 255);
                                using var shadow = new SolidBrush(System.Drawing.Color.FromArgb(alpha / 2, 0, 0, 0));
                                using var white = new SolidBrush(System.Drawing.Color.FromArgb(alpha, 255, 255, 255));
                                g.DrawString(title, font, shadow, new RectangleF(6, 6, 1920, 1080), sf);
                                g.DrawString(title, font, white, new RectangleF(0, 0, 1920, 1080), sf);
                            }
                        }

                        bmp.Save(Path.Combine(folder, $"stinger_{i:D3}.png"), System.Drawing.Imaging.ImageFormat.Png);
                    }
                });

                GeneratedFolderPath = folder;
                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                _txtStatus.Text = $"Error: {ex.Message}";
                _btnGenerate.IsEnabled = true;
            }
        }

        private static double EaseInOut(double t) => t < 0.5 ? 2 * t * t : 1 - Math.Pow(-2 * t + 2, 2) / 2;

        private static System.Drawing.Color ControlPaintDark(System.Drawing.Color c)
            => System.Drawing.Color.FromArgb(c.A, (int)(c.R * 0.55), (int)(c.G * 0.55), (int)(c.B * 0.55));
    }
}
