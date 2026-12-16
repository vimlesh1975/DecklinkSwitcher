using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DecklinkSwitcher
{
    public enum VisualizerStyle
    {
        SpectrumBars = 0,
        MirrorWaveform = 1,
        RadioPill = 2
    }

    public sealed class AudioVisualizerEngine
    {
        public const int BandCount = 24;
        private readonly object _lock = new object();
        private readonly object _renderLock = new object();
        private readonly float[] _bands = new float[BandCount];
        private readonly float[] _peaks = new float[BandCount];
        private readonly float[] _barFreqsHz =
        {
            60, 90, 125, 175, 230, 300, 390, 500,
            640, 820, 1050, 1350, 1700, 2150, 2700, 3400,
            4200, 5200, 6400, 7800, 9400, 11200, 13200, 15500
        };
        private readonly float[] _cosStep = new float[BandCount];

        // Reusable UYVY overlay box
        private byte[]? _boxY;
        private byte[]? _boxU;
        private byte[]? _boxV;
        private byte[]? _boxA;
        private int _boxX;
        private int _boxYPos;
        private int _boxW;
        private int _boxH;

        private Bitmap? _bmp;
        private Graphics? _g;
        private byte[]? _rawBgra;
        private byte[]? _previewBgra480;
        private long _lastRenderTick;

        public volatile bool IsEnabled;
        public VisualizerStyle Style = VisualizerStyle.SpectrumBars;
        public string LabelText = "LIVE AUDIO";
        public string PrimaryColorHex = "#38BDF8";
        public double PosXPercent = 50.0;
        public double PosYPercent = 88.0;
        public double ScalePercent = 100.0;
        public double SensitivityPercent = 130.0;
        public double OpacityPercent = 92.0;

        public AudioVisualizerEngine()
        {
            for (int b = 0; b < BandCount; b++)
            {
                _cosStep[b] = (float)(2.0 * Math.Cos(2.0 * Math.PI * _barFreqsHz[b] / 48000.0));
            }
        }

        public void PushMixedPcm(int[] mixed, int totalSamples)
        {
            if (!IsEnabled || mixed == null || totalSamples < 64) return;

            // Analyze up to 256 mono-summed samples (stride 2 -> fast Goertzel, < 0.05 ms)
            int frames = Math.Min(256, totalSamples / 2);
            float sens = (float)(Math.Clamp(SensitivityPercent, 30, 300) / 100.0);

            lock (_lock)
            {
                for (int b = 0; b < BandCount; b++)
                {
                    float coeff = _cosStep[b];
                    float q0 = 0f, q1 = 0f, q2 = 0f;
                    for (int n = 0; n < frames; n++)
                    {
                        float sample = (mixed[n * 2] + mixed[n * 2 + 1]) * (0.5f / 32768f);
                        q0 = coeff * q1 - q2 + sample;
                        q2 = q1;
                        q1 = q0;
                    }
                    float mag = (float)Math.Sqrt(Math.Max(0f, q1 * q1 + q2 * q2 - q1 * q2 * coeff)) / (frames * 0.35f);
                    // Slight high-frequency tilt so treble bars dance alongside bass
                    float tilt = 1.0f + (b / (float)BandCount) * 1.4f;
                    float level = Math.Clamp((float)Math.Pow(mag * tilt * sens, 0.72), 0f, 1f);

                    if (level > _bands[b])
                        _bands[b] = _bands[b] * 0.35f + level * 0.65f;
                    else
                        _bands[b] = _bands[b] * 0.76f + level * 0.24f;

                    if (_bands[b] >= _peaks[b])
                        _peaks[b] = _bands[b];
                    else
                        _peaks[b] = Math.Max(0f, _peaks[b] - 0.018f);
                }
            }
        }

        public void EnsureRendered(bool force = false)
        {
            if (!IsEnabled) return;
            lock (_renderLock)
            {
                EnsureRenderedLocked(force);
            }
        }

        private void EnsureRenderedLocked(bool force)
        {
            if (!IsEnabled) return;
            long now = Environment.TickCount64;
            if (!force && now - _lastRenderTick < 32) return;
            _lastRenderTick = now;

            double scale = Math.Clamp(ScalePercent, 40, 220) / 100.0;
            int w = ((int)Math.Round(640 * scale)) & ~1;
            int h = ((int)Math.Round(120 * scale)) & ~1;
            w = Math.Clamp(w, 240, 1600);
            h = Math.Clamp(h, 64, 420);

            int cx = (int)Math.Round(1920 * Math.Clamp(PosXPercent, 0, 100) / 100.0);
            int cy = (int)Math.Round(1080 * Math.Clamp(PosYPercent, 0, 100) / 100.0);
            int bx = Math.Clamp(cx - w / 2, 0, 1920 - w) & ~1;
            int by = Math.Clamp(cy - h / 2, 0, 1080 - h);

            float[] bandsCopy = new float[BandCount];
            float[] peaksCopy = new float[BandCount];
            lock (_lock)
            {
                Array.Copy(_bands, bandsCopy, BandCount);
                Array.Copy(_peaks, peaksCopy, BandCount);
            }

            if (_bmp == null || _bmp.Width != w || _bmp.Height != h)
            {
                _g?.Dispose();
                _bmp?.Dispose();
                _bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                _g = Graphics.FromImage(_bmp);
                _g.SmoothingMode = SmoothingMode.AntiAlias;
                _g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                _rawBgra = new byte[w * h * 4];
            }

            _g!.Clear(Color.Transparent);

            Color primary = ParseColor(PrimaryColorHex, Color.FromArgb(56, 189, 248));
            int globalAlpha = (int)Math.Round(255 * Math.Clamp(OpacityPercent, 10, 100) / 100.0);

            if (Style == VisualizerStyle.RadioPill)
            {
                using var bgBrush = new SolidBrush(Color.FromArgb((int)(globalAlpha * 0.82), 12, 18, 30));
                using var borderPen = new Pen(Color.FromArgb(globalAlpha, primary), Math.Max(1.5f, (float)(2.2 * scale)));
                using var path = RoundedRect(new RectangleF(2, 2, w - 4, h - 4), (float)(16 * scale));
                _g.FillPath(bgBrush, path);
                _g.DrawPath(borderPen, path);

                float labelW = string.IsNullOrWhiteSpace(LabelText) ? 0f : (float)(175 * scale);
                if (labelW > 0)
                {
                    using var dotBrush = new SolidBrush(Color.FromArgb(globalAlpha, 239, 68, 68));
                    float dotR = (float)(10 * scale);
                    _g.FillEllipse(dotBrush, (float)(18 * scale), (h - dotR) / 2f, dotR, dotR);

                    using var font = new Font("Segoe UI", (float)(18 * scale), FontStyle.Bold, GraphicsUnit.Pixel);
                    using var txtBrush = new SolidBrush(Color.FromArgb(globalAlpha, 248, 250, 252));
                    using var sf = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
                    _g.DrawString(LabelText.Trim(), font, txtBrush, new RectangleF((float)(36 * scale), 0, labelW - (float)(32 * scale), h), sf);
                }

                DrawBars(_g, bandsCopy, peaksCopy, primary, globalAlpha, labelW + (float)(14 * scale), (float)(16 * scale), w - labelW - (float)(32 * scale), h - (float)(32 * scale), mirror: false);
            }
            else if (Style == VisualizerStyle.MirrorWaveform)
            {
                DrawBars(_g, bandsCopy, peaksCopy, primary, globalAlpha, 8, 8, w - 16, h - 16, mirror: true);
            }
            else
            {
                DrawBars(_g, bandsCopy, peaksCopy, primary, globalAlpha, 8, 8, w - 16, h - 16, mirror: false);
            }

            var bd = _bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int row = 0; row < h; row++)
                    Marshal.Copy(IntPtr.Add(bd.Scan0, row * bd.Stride), _rawBgra!, row * w * 4, w * 4);
            }
            finally
            {
                _bmp.UnlockBits(bd);
            }

            BakeUyvyBox(_rawBgra!, w, h, bx, by);
        }

        private static void DrawBars(Graphics g, float[] bands, float[] peaks, Color primary, int alpha, float x0, float y0, float areaW, float areaH, bool mirror)
        {
            if (areaW < 20 || areaH < 10) return;
            float step = areaW / BandCount;
            float barW = Math.Max(3f, step * 0.68f);

            using var barBrush = new LinearGradientBrush(
                new PointF(0, y0 + areaH),
                new PointF(0, y0),
                Color.FromArgb(alpha, primary),
                Color.FromArgb(alpha, Math.Min(255, primary.R + 70), Math.Min(255, primary.G + 70), Math.Min(255, primary.B + 70)));
            using var peakBrush = new SolidBrush(Color.FromArgb(alpha, 255, 255, 255));

            for (int i = 0; i < BandCount; i++)
            {
                float x = x0 + i * step + (step - barW) * 0.5f;
                float val = Math.Max(0.04f, bands[i]);

                if (mirror)
                {
                    float barH = Math.Max(4f, val * areaH);
                    float y = y0 + (areaH - barH) * 0.5f;
                    g.FillRectangle(barBrush, x, y, barW, barH);
                }
                else
                {
                    float barH = Math.Max(3f, val * (areaH - 4));
                    float y = y0 + areaH - barH;
                    g.FillRectangle(barBrush, x, y, barW, barH);

                    float py = y0 + areaH - Math.Max(3f, peaks[i] * (areaH - 4)) - 3f;
                    g.FillRectangle(peakBrush, x, Math.Max(y0, py), barW, 2.5f);
                }
            }
        }

        private void BakeUyvyBox(byte[] bgra, int w, int h, int bx, int by)
        {
            int count = w * h;
            if (_boxY == null || _boxY.Length != count)
            {
                _boxY = new byte[count];
                _boxU = new byte[count];
                _boxV = new byte[count];
                _boxA = new byte[count];
            }

            for (int i = 0; i < count; i++)
            {
                int si = i * 4;
                byte a = bgra[si + 3];
                _boxA![i] = a;
                if (a == 0) continue;

                byte b = bgra[si];
                byte g = bgra[si + 1];
                byte r = bgra[si + 2];

                int y = ((66 * r + 129 * g + 25 * b + 128) >> 8) + 16;
                int u = ((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128;
                int v = ((112 * r - 94 * g - 18 * b + 128) >> 8) + 128;

                _boxY![i] = (byte)Math.Clamp(y, 16, 235);
                _boxU![i] = (byte)Math.Clamp(u, 16, 240);
                _boxV![i] = (byte)Math.Clamp(v, 16, 240);
            }

            // Also build 480x270 preview slice
            if (_previewBgra480 == null || _previewBgra480.Length != 480 * 270 * 4)
                _previewBgra480 = new byte[480 * 270 * 4];
            Array.Clear(_previewBgra480, 0, _previewBgra480.Length);

            int pStartX = bx / 4;
            int pStartY = by / 4;
            int pw = Math.Max(1, w / 4);
            int ph = Math.Max(1, h / 4);
            for (int py = 0; py < ph && (pStartY + py) < 270; py++)
            {
                int sy = Math.Min(h - 1, py * 4);
                for (int px = 0; px < pw && (pStartX + px) < 480; px++)
                {
                    int sx = Math.Min(w - 1, px * 4);
                    int srcIdx = (sy * w + sx) * 4;
                    int dstIdx = ((pStartY + py) * 480 + (pStartX + px)) * 4;
                    _previewBgra480[dstIdx] = bgra[srcIdx];
                    _previewBgra480[dstIdx + 1] = bgra[srcIdx + 1];
                    _previewBgra480[dstIdx + 2] = bgra[srcIdx + 2];
                    _previewBgra480[dstIdx + 3] = bgra[srcIdx + 3];
                }
            }

            _boxX = bx;
            _boxYPos = by;
            _boxW = w;
            _boxH = h;
        }

        public unsafe void BlendOntoUyvy1080(byte* uyvyBuffer)
        {
            if (!IsEnabled || uyvyBuffer == null) return;

            lock (_renderLock)
            {
                EnsureRenderedLocked(false);

                byte[]? yArr = _boxY;
                byte[]? uArr = _boxU;
                byte[]? vArr = _boxV;
                byte[]? aArr = _boxA;
                int bx = _boxX, by = _boxYPos, bw = _boxW, bh = _boxH;
                if (yArr == null || uArr == null || vArr == null || aArr == null || bw <= 0 || bh <= 0) return;
                if (bx < 0 || bx + bw > 1920 || yArr.Length < bw * bh || aArr.Length < bw * bh) return;

                for (int row = 0; row < bh; row++)
                {
                    int dy = by + row;
                    if (dy < 0 || dy >= 1080) continue;
                    byte* dstRow = uyvyBuffer + dy * 1920 * 2 + bx * 2;
                    int srcRow = row * bw;

                    for (int col = 0; col < bw; col += 2)
                    {
                        int i0 = srcRow + col;
                        int i1 = i0 + 1;
                        byte a0 = aArr[i0];
                        byte a1 = aArr[i1];
                        if ((a0 | a1) == 0) continue;

                        int di = col * 2;
                        byte bgU = dstRow[di];
                        byte bgY0 = dstRow[di + 1];
                        byte bgV = dstRow[di + 2];
                        byte bgY1 = dstRow[di + 3];

                        if (a0 == 255)
                            dstRow[di + 1] = yArr[i0];
                        else if (a0 > 0)
                            dstRow[di + 1] = (byte)((yArr[i0] * a0 + bgY0 * (255 - a0)) / 255);

                        if (a1 == 255)
                            dstRow[di + 3] = yArr[i1];
                        else if (a1 > 0)
                            dstRow[di + 3] = (byte)((yArr[i1] * a1 + bgY1 * (255 - a1)) / 255);

                        int aAvg = (a0 + a1) >> 1;
                        if (aAvg == 255)
                        {
                            dstRow[di] = (byte)((uArr[i0] + uArr[i1]) >> 1);
                            dstRow[di + 2] = (byte)((vArr[i0] + vArr[i1]) >> 1);
                        }
                        else if (aAvg > 0)
                        {
                            int fgU = (uArr[i0] + uArr[i1]) >> 1;
                            int fgV = (vArr[i0] + vArr[i1]) >> 1;
                            dstRow[di] = (byte)((fgU * aAvg + bgU * (255 - aAvg)) / 255);
                            dstRow[di + 2] = (byte)((fgV * aAvg + bgV * (255 - aAvg)) / 255);
                        }
                    }
                }
            }
        }

        public unsafe void BlendOntoBgra1080(byte* bgraBuffer)
        {
            if (!IsEnabled || bgraBuffer == null) return;

            lock (_renderLock)
            {
                EnsureRenderedLocked(false);

                byte[]? yArr = _boxY;
                byte[]? uArr = _boxU;
                byte[]? vArr = _boxV;
                byte[]? aArr = _boxA;
                int bx = _boxX, by = _boxYPos, bw = _boxW, bh = _boxH;
                if (yArr == null || uArr == null || vArr == null || aArr == null || bw <= 0 || bh <= 0) return;
                if (bx < 0 || bx + bw > 1920 || yArr.Length < bw * bh || aArr.Length < bw * bh) return;

                for (int row = 0; row < bh; row++)
                {
                    int dy = by + row;
                    if (dy < 0 || dy >= 1080) continue;
                    byte* dstRow = bgraBuffer + dy * 1920 * 4 + bx * 4;
                    int srcRow = row * bw;

                    for (int col = 0; col < bw; col++)
                    {
                        int idx = srcRow + col;
                        byte a = aArr[idx];
                        if (a == 0) continue;

                        int y = yArr[idx] - 16;
                        int u = uArr[idx] - 128;
                        int v = vArr[idx] - 128;
                        int c = 298 * y;
                        int r = (c + 409 * v + 128) >> 8;
                        int g = (c - 100 * u - 208 * v + 128) >> 8;
                        int b = (c + 516 * u + 128) >> 8;

                        byte sb = (byte)(b < 0 ? 0 : (b > 255 ? 255 : b));
                        byte sg = (byte)(g < 0 ? 0 : (g > 255 ? 255 : g));
                        byte sr = (byte)(r < 0 ? 0 : (r > 255 ? 255 : r));

                        int di = col * 4;
                        byte dstA = dstRow[di + 3];
                        if (dstA == 0 || a == 255)
                        {
                            dstRow[di + 0] = sb;
                            dstRow[di + 1] = sg;
                            dstRow[di + 2] = sr;
                            dstRow[di + 3] = a;
                        }
                        else
                        {
                            int invA = 255 - a;
                            int outA = a + ((dstA * invA + 127) / 255);
                            if (outA > 0)
                            {
                                dstRow[di + 0] = (byte)((sb * a * 255 + dstRow[di + 0] * dstA * invA) / (outA * 255));
                                dstRow[di + 1] = (byte)((sg * a * 255 + dstRow[di + 1] * dstA * invA) / (outA * 255));
                                dstRow[di + 2] = (byte)((sr * a * 255 + dstRow[di + 2] * dstA * invA) / (outA * 255));
                                dstRow[di + 3] = (byte)outA;
                            }
                        }
                    }
                }
            }
        }

        public byte[]? GetPreviewBgra480()
        {
            if (!IsEnabled) return null;
            lock (_renderLock)
            {
                EnsureRenderedLocked(false);
                if (_previewBgra480 == null) return null;
                byte[] copy = new byte[_previewBgra480.Length];
                Buffer.BlockCopy(_previewBgra480, 0, copy, 0, copy.Length);
                return copy;
            }
        }

        private static GraphicsPath RoundedRect(RectangleF bounds, float radius)
        {
            float d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static Color ParseColor(string? hex, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(hex)) return fallback;
            try { return ColorTranslator.FromHtml(hex.Trim()); }
            catch { return fallback; }
        }
    }
}

