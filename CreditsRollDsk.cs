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
        public const string DefaultCreditsText = @"Overall In-charge
MUKESH SHARMA

Producers
Ravi Deep
Sandeep Sood

Assistant in Production
Vijay Bhingarde
Yohan Samuel
Falgun Limbachiye
Priti Sawant

Presenters
Milind Wagle
Akshay Maurya
Mona Pahuja
Charu Priya

Commentator (Marathi)
Prasanna Sant

Show Co-ordinators
Shrikala Hattangady
Prajyoti Manda
Sandhya Pujari
Santoshi Pawar

Audio-Video Clips
Vishwajit Walunje
Amit Agarkar
Yogesh Chavan
Shivaji Gangawane

Editors
Mrutyunjay Wadhwane
Siddhesh Chindarkar
Bhushan Gandhi

Graphics and Captions
Vimlesh Kumar
Sachin Binaram

Acknowledgements
MIT Group of Institution, Pune

Director of Photography
R.N. S. Reddy

Camera
Pradeep Chakravorthy
N. Venkata Raman
Vijay Sharma
Chindananda Murthy
Sridhar Raj  Urs
Arun Wilson
B.M. Rajshekar
Venkata Raghavan
K.S. Ravidra
Maruti Rao

Jib Cameramen
Bhagesh Sharma
Pankaj Sharma
Deepak Jhadavkar

Video Asst.
Nirmal Sahoo
Sushant Bansode


ENG Teams
VM
V.R. Kulkarni

CCU
Rajendra Deshmukh
Shankar Renuse
Vilas Nanijkar

Audio
Jayesh Wavhal (OB Van)
Sadanand Pednekar(Stadium/Commmentator)

EVS
Vijay Hadap
Peter Mahindraraj

VTR
Manoj Shelake

OB Maintenance
Nitin Patravale

Technicians
Dinesh Kolhatkar
L V Gavade

Helpers
Shailesh Waghdhare
Prakash Kharade

Technical Director
V. Muppudathi

Producers
Vidut Shah
Ashwani Kumar
Sanjay Karnik
Pradeep Chakraworthy
Sridhar Raj urs

Sound
Hemant Ramarao

Lighting Asstt.
Sanjay
Sripad
Shashi

Drivers
Iqbal Sangrar
Dilip Girase
Kishor Pawaskar
Prakash Surve
Narayan Shetty
Mayur Kadam
Sanjay Gabaji
Nandkumar Mistry

First Draw
Thailand v/s Egypt
Japan v/ Korea
Indonesia V/s Srilanka
Vietnam v/s Hongkong
India-(Nirma) v/s Russian
Malaysia v/s India (VJTI)
Egypt v/s Fiji
Korea V/s Mongolia
Srilanka v/s Nepal
Honkong v/s Bangladesh
Russia v/s Iran
Indai VJTI v/s Kazakhstan
Fiji v/s Thailand
Mongolia v/s Japan
Nepal V/s Indonesia
Bangladesh v/s vietnam
Iran v/s India (Nirma)
kazakhstan V/s Malaysia

Bangladesh
Chittagong University of Engineering and Technology

Egypt
Helwan University

Fiji
University of the South Pacific

Hong Kong
Hong Kong University of Science and Technology

India
Nirma University
Veermata Jijabai Technological Institute

Indonesia
Institut Teknologi Sepuluh Nopember

Iran
Bahonar University

Japan
Nagoya Institute of Technology

Kazakhstan
International IT University

Rep of Korea
Kwangwoon University

Malaysia
Universiti Teknologi Malaysia

Mongolia
Mongolian University of Science and Technology

Nepal
Tribhuvan University (IOE)

Russia
Don State Technical University

Sri Lanka
University of Peradeniya

Thailand
Dhurakijpundit University

Vietnam
Lac Hong University";

        public static PreparedCreditsRoll Render(
            string text,
            double fontSizePx,
            double widthPercent,
            string bgHex,
            string textHex,
            string alignment = "Center",
            string fontFamily = "Segoe UI",
            bool transparentBg = false)
        {
            string raw = string.IsNullOrWhiteSpace(text)
                ? DefaultCreditsText.Replace("\r\n", "\n")
                : text.Replace("\r\n", "\n");
            string[] lines = raw.Split('\n');

            int boxW = Math.Clamp((int)Math.Round(1920 * Math.Clamp(widthPercent, 40.0, 100.0) / 100.0), 400, 1920) & ~1;
            int startX = ((1920 - boxW) / 2) & ~1;
            float fontPx = (float)Math.Clamp(fontSizePx, 20.0, 120.0);
            int minLineH = (int)Math.Ceiling(fontPx * 1.45f);
            int padV = 40;

            System.Drawing.Color bgCol = ParseColor(bgHex, System.Drawing.Color.FromArgb(15, 23, 42));
            System.Drawing.Color txtCol = ParseColor(textHex, System.Drawing.Color.White);
            string fam = string.IsNullOrWhiteSpace(fontFamily) ? "Segoe UI" : fontFamily;

            using var font = new Font(fam, fontPx, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
            var sf = new StringFormat
            {
                Alignment = alignment.Equals("Left", StringComparison.OrdinalIgnoreCase)
                    ? StringAlignment.Near
                    : (alignment.Equals("Right", StringComparison.OrdinalIgnoreCase) ? StringAlignment.Far : StringAlignment.Center),
                LineAlignment = StringAlignment.Near
            };

            var lineRects = new (string Text, float Y, float H)[lines.Length];
            float curY = padV;
            using (var measureBmp = new Bitmap(16, 16, PixelFormat.Format32bppArgb))
            using (var mg = Graphics.FromImage(measureBmp))
            {
                for (int i = 0; i < lines.Length; i++)
                {
                    string ln = lines[i].Trim();
                    if (string.IsNullOrEmpty(ln))
                    {
                        lineRects[i] = ("", curY, minLineH * 0.65f);
                        curY += minLineH * 0.65f;
                    }
                    else
                    {
                        SizeF sz = mg.MeasureString(ln, font, boxW - 48, sf);
                        float h = Math.Max(minLineH, sz.Height + 10f);
                        lineRects[i] = (ln, curY, h);
                        curY += h;
                    }
                }
            }
            int totalH = Math.Clamp((int)Math.Ceiling(curY + padV), 64, 30000);

            using var bmp = new Bitmap(boxW, totalH, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.Clear(transparentBg
                    ? System.Drawing.Color.Transparent
                    : System.Drawing.Color.FromArgb(200, bgCol.R, bgCol.G, bgCol.B));

                using var br = new SolidBrush(txtCol);
                using var shadowBr = new SolidBrush(System.Drawing.Color.FromArgb(165, 0, 0, 0));

                for (int i = 0; i < lineRects.Length; i++)
                {
                    var (ln, ly, lh) = lineRects[i];
                    if (string.IsNullOrEmpty(ln) || ly >= totalH) continue;
                    if (transparentBg)
                        g.DrawString(ln, font, shadowBr, new RectangleF(26, ly + 2, boxW - 48, lh), sf);
                    g.DrawString(ln, font, br, new RectangleF(24, ly, boxW - 48, lh), sf);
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
            Width = 540;
            Height = 660;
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

            var styleRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8), VerticalAlignment = VerticalAlignment.Center };

            Button MakeColorBtn(string label, string currentHex, Action<string> onPick)
            {
                Color c;
                try { c = (Color)System.Windows.Media.ColorConverter.ConvertFromString(currentHex); }
                catch { c = System.Windows.Media.Colors.White; }
                var b = new Button
                {
                    Content = label,
                    Height = 26,
                    Padding = new Thickness(8, 0, 8, 0),
                    Margin = new Thickness(0, 0, 6, 4),
                    Background = new System.Windows.Media.SolidColorBrush(c),
                    Foreground = (c.R * 0.299 + c.G * 0.587 + c.B * 0.114) > 150 ? Brushes.Black : Brushes.White,
                    FontWeight = FontWeights.SemiBold,
                    Cursor = Cursors.Hand
                };
                b.Click += (_, __) =>
                {
                    using var dlg = new System.Windows.Forms.ColorDialog { FullOpen = true };
                    if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    {
                        string hex = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
                        var nc = Color.FromRgb(dlg.Color.R, dlg.Color.G, dlg.Color.B);
                        b.Background = new System.Windows.Media.SolidColorBrush(nc);
                        b.Foreground = (nc.R * 0.299 + nc.G * 0.587 + nc.B * 0.114) > 150 ? Brushes.Black : Brushes.White;
                        onPick(hex);
                        _onChanged();
                    }
                };
                return b;
            }

            styleRow.Children.Add(MakeColorBtn("Font Color", MainWindow.CreditsTextColorHex, h => MainWindow.CreditsTextColorHex = h));
            styleRow.Children.Add(MakeColorBtn("Bg Color", MainWindow.CreditsBgColorHex, h => MainWindow.CreditsBgColorHex = h));

            var chkTransBg = new CheckBox
            {
                Content = "Transparent Bg",
                IsChecked = MainWindow.CreditsTransparentBg,
                Foreground = Brushes.LightGray,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 8, 4)
            };
            chkTransBg.Checked += (_, __) => { MainWindow.CreditsTransparentBg = true; _onChanged(); };
            chkTransBg.Unchecked += (_, __) => { MainWindow.CreditsTransparentBg = false; _onChanged(); };
            styleRow.Children.Add(chkTransBg);

            var cmbAlign = new ComboBox { Width = 80, Height = 26, Margin = new Thickness(0, 0, 6, 4) };
            cmbAlign.Items.Add("Center");
            cmbAlign.Items.Add("Left");
            cmbAlign.Items.Add("Right");
            cmbAlign.SelectedItem = MainWindow.CreditsAlignment;
            cmbAlign.SelectionChanged += (_, __) =>
            {
                MainWindow.CreditsAlignment = cmbAlign.SelectedItem?.ToString() ?? "Center";
                _onChanged();
            };
            styleRow.Children.Add(cmbAlign);

            var cmbFont = new ComboBox { Width = 105, Height = 26, Margin = new Thickness(0, 0, 0, 4) };
            foreach (var f in new[] { "Segoe UI", "Arial", "Consolas", "Georgia", "Impact", "Verdana" })
                cmbFont.Items.Add(f);
            cmbFont.SelectedItem = MainWindow.CreditsFontFamily;
            if (cmbFont.SelectedIndex < 0) cmbFont.SelectedIndex = 0;
            cmbFont.SelectionChanged += (_, __) =>
            {
                MainWindow.CreditsFontFamily = cmbFont.SelectedItem?.ToString() ?? "Segoe UI";
                _onChanged();
            };
            styleRow.Children.Add(cmbFont);
            controls.Children.Add(styleRow);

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

