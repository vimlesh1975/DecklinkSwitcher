using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace DecklinkSwitcher
{
    internal sealed class PreparedCreditsRoll
    {
        public int Width;
        public int Height;
        public int StartX;
        public byte[] Y = Array.Empty<byte>();
        public byte[] U = Array.Empty<byte>();
        public byte[] V = Array.Empty<byte>();
        public byte[] A = Array.Empty<byte>();
        public byte[] PreviewBgra = Array.Empty<byte>();
        public int PreviewWidth;
        public int PreviewHeight;
    }

    internal static class CreditsRollRenderer
    {
        public static PreparedCreditsRoll Render(
            string text,
            double fontSizePx,
            double widthPercent,
            string bgHex,
            string textHex)
        {
            string raw = string.IsNullOrWhiteSpace(text)
                ? "END CREDITS\n\nPRODUCED BY\nDeckLink Switcher Studio\n\nTHANK YOU FOR WATCHING"
                : text.Replace("\r\n", "\n");
            string[] lines = raw.Split('\n');

            int boxW = Math.Clamp((int)Math.Round(1920 * Math.Clamp(widthPercent, 40.0, 100.0) / 100.0), 400, 1920) & ~1;
            int startX = ((1920 - boxW) / 2) & ~1;
            float fontPx = (float)Math.Clamp(fontSizePx, 20.0, 72.0);
            int lineH = (int)Math.Ceiling(fontPx * 1.45f);
            int padV = 40;
            int totalH = Math.Max(64, lines.Length * lineH + padV * 2);

            System.Drawing.Color bgCol = ParseColor(bgHex, System.Drawing.Color.FromArgb(15, 23, 42));
            System.Drawing.Color txtCol = ParseColor(textHex, System.Drawing.Color.White);

            using var bmp = new Bitmap(boxW, totalH, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.Clear(System.Drawing.Color.FromArgb(200, bgCol.R, bgCol.G, bgCol.B));

                using var font = new Font("Segoe UI", fontPx, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
                using var br = new SolidBrush(txtCol);
                var sf = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center
                };

                for (int i = 0; i < lines.Length; i++)
                {
                    string ln = lines[i].Trim();
                    if (string.IsNullOrEmpty(ln)) continue;
                    g.DrawString(ln, font, br, new RectangleF(24, padV + i * lineH, boxW - 48, lineH), sf);
                }
            }

            var bd = bmp.LockBits(new Rectangle(0, 0, boxW, totalH), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            byte[] bgra = new byte[boxW * totalH * 4];
            try { Marshal.Copy(bd.Scan0, bgra, 0, bgra.Length); }
            finally { bmp.UnlockBits(bd); }

            int total = boxW * totalH;
            byte[] yArr = new byte[total];
            byte[] uArr = new byte[total];
            byte[] vArr = new byte[total];
            byte[] aArr = new byte[total];

            for (int i = 0; i < total; i++)
            {
                int off = i * 4;
                byte a = bgra[off + 3];
                aArr[i] = a;
                if (a == 0) continue;
                byte b = bgra[off];
                byte g = bgra[off + 1];
                byte r = bgra[off + 2];
                int yv = ((66 * r + 129 * g + 25 * b + 128) >> 8) + 16;
                int uv = ((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128;
                int vv = ((112 * r - 94 * g - 18 * b + 128) >> 8) + 128;
                yArr[i] = (byte)(yv < 16 ? 16 : (yv > 235 ? 235 : yv));
                uArr[i] = (byte)(uv < 16 ? 16 : (uv > 240 ? 240 : uv));
                vArr[i] = (byte)(vv < 16 ? 16 : (vv > 240 ? 240 : vv));
            }

            int pw = Math.Max(2, boxW / 4);
            int ph = Math.Max(2, totalH / 4);
            byte[] prevBgra = new byte[pw * ph * 4];
            using var prevBmp = new Bitmap(pw, ph, PixelFormat.Format32bppArgb);
            using (var pg = Graphics.FromImage(prevBmp))
            {
                pg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                pg.DrawImage(bmp, 0, 0, pw, ph);
            }
            var pbd = prevBmp.LockBits(new Rectangle(0, 0, pw, ph), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try { Marshal.Copy(pbd.Scan0, prevBgra, 0, prevBgra.Length); }
            finally { prevBmp.UnlockBits(pbd); }

            return new PreparedCreditsRoll
            {
                Width = boxW,
                Height = totalH,
                StartX = startX,
                Y = yArr,
                U = uArr,
                V = vArr,
                A = aArr,
                PreviewBgra = prevBgra,
                PreviewWidth = pw,
                PreviewHeight = ph
            };
        }

        private static System.Drawing.Color ParseColor(string? hex, System.Drawing.Color fallback)
        {
            if (string.IsNullOrWhiteSpace(hex)) return fallback;
            try { return ColorTranslator.FromHtml(hex.Trim()); }
            catch { return fallback; }
        }
    }

    public sealed class CreditsEditorWindow : Window
    {
        private readonly Func<bool> _getOnAir;
        private readonly Action<bool> _setOnAir;
        private readonly Action _onChanged;
        private readonly Action _onRestart;
        private readonly Func<bool> _getPaused;
        private readonly Action _onTogglePause;
        private readonly Button _btnOnAir;
        private readonly Button _btnPause;

        public CreditsEditorWindow(
            Func<bool> getOnAir,
            Action<bool> setOnAir,
            Action onChanged,
            Action onRestart,
            Func<bool> getPaused,
            Action onTogglePause)
        {
            _getOnAir = getOnAir;
            _setOnAir = setOnAir;
            _onChanged = onChanged;
            _onRestart = onRestart;
            _getPaused = getPaused;
            _onTogglePause = onTogglePause;

            Title = "Vertical Scroll / Credits Caption Editor";
            Width = 520;
            Height = 580;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(18, 22, 32));
            Foreground = Brushes.White;

            var root = new Grid { Margin = new Thickness(14) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var hdr = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hdr.Children.Add(new TextBlock { Text = "VERTICAL CREDITS ROLL DSK", FontSize = 14, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });

            _btnPause = new Button
            {
                Content = _getPaused() ? "▶ Resume" : "⏸ Pause",
                Height = 28,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 6, 0),
                Background = new System.Windows.Media.SolidColorBrush(_getPaused() ? Color.FromRgb(217, 119, 6) : Color.FromRgb(55, 65, 81)),
                Foreground = Brushes.White,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand
            };
            _btnPause.Click += (_, __) => { _onTogglePause(); RefreshPauseButton(); };
            Grid.SetColumn(_btnPause, 1);
            hdr.Children.Add(_btnPause);

            var btnRestart = new Button
            {
                Content = "↻ Restart",
                Height = 28,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 6, 0),
                Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(37, 99, 235)),
                Foreground = Brushes.White,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand
            };
            btnRestart.Click += (_, __) => _onRestart();
            Grid.SetColumn(btnRestart, 2);
            hdr.Children.Add(btnRestart);

            _btnOnAir = new Button
            {
                Content = _getOnAir() ? "CREDITS: ON" : "CREDITS: OFF",
                Height = 28,
                Padding = new Thickness(12, 0, 12, 0),
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                Background = new System.Windows.Media.SolidColorBrush(_getOnAir() ? Color.FromRgb(46, 125, 50) : Color.FromRgb(66, 66, 66)),
                Cursor = Cursors.Hand
            };
            _btnOnAir.Click += (_, __) =>
            {
                _setOnAir(!_getOnAir());
                RefreshOnAir();
            };
            Grid.SetColumn(_btnOnAir, 3);
            hdr.Children.Add(_btnOnAir);
            Grid.SetRow(hdr, 0);
            root.Children.Add(hdr);

            var txtBox = new TextBox
            {
                Text = MainWindow.CreditsText,
                AcceptsReturn = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 0, 10),
                Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(26, 32, 48)),
                Foreground = Brushes.White
            };
            txtBox.TextChanged += (_, __) => { MainWindow.CreditsText = txtBox.Text; _onChanged(); };
            Grid.SetRow(txtBox, 1);
            root.Children.Add(txtBox);

            var controls = new StackPanel();
            var chkLoop = new CheckBox
            {
                Content = "Loop Continuously (uncheck for One-Shot end credits)",
                IsChecked = MainWindow.CreditsLoop,
                Foreground = Brushes.LightGray,
                Margin = new Thickness(0, 0, 0, 8)
            };
            chkLoop.Checked += (_, __) => { MainWindow.CreditsLoop = true; _onChanged(); };
            chkLoop.Unchecked += (_, __) => { MainWindow.CreditsLoop = false; _onChanged(); };
            controls.Children.Add(chkLoop);

            void AddSlider(string label, double min, double max, double val, Action<double> set)
            {
                controls.Children.Add(new TextBlock { Text = label, Foreground = Brushes.LightGray, Margin = new Thickness(0, 0, 0, 2) });
                var s = new Slider { Minimum = min, Maximum = max, Value = val, Margin = new Thickness(0, 0, 0, 8) };
                s.ValueChanged += (_, __) => { set(s.Value); _onChanged(); };
                controls.Children.Add(s);
            }

            AddSlider("Scroll Speed (px/sec)", 30, 240, MainWindow.CreditsSpeedPx, v => MainWindow.CreditsSpeedPx = v);
            AddSlider("Font Size (px)", 22, 68, MainWindow.CreditsFontSize, v => MainWindow.CreditsFontSize = v);
            AddSlider("Box Width (%)", 40, 100, MainWindow.CreditsWidthPercent, v => MainWindow.CreditsWidthPercent = v);
            AddSlider("Opacity (%)", 20, 100, MainWindow.CreditsOpacityPercent, v => MainWindow.CreditsOpacityPercent = v);

            Grid.SetRow(controls, 2);
            root.Children.Add(controls);

            Content = root;
        }

        public void RefreshOnAir()
        {
            _btnOnAir.Content = _getOnAir() ? "CREDITS: ON" : "CREDITS: OFF";
            _btnOnAir.Background = new System.Windows.Media.SolidColorBrush(_getOnAir() ? Color.FromRgb(46, 125, 50) : Color.FromRgb(66, 66, 66));
        }

        public void RefreshPauseButton()
        {
            bool paused = _getPaused();
            _btnPause.Content = paused ? "▶ Resume" : "⏸ Pause";
            _btnPause.Background = new System.Windows.Media.SolidColorBrush(paused ? Color.FromRgb(217, 119, 6) : Color.FromRgb(55, 65, 81));
        }
    }
}

