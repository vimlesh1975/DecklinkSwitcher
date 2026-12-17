using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DecklinkSwitcher
{
    public enum TelestratorTool
    {
        Pen = 0,
        Arrow = 1,
        Circle = 2,
        Underline = 3,
        Highlighter = 4
    }

    public sealed class TelestratorStroke
    {
        public TelestratorTool Tool { get; set; } = TelestratorTool.Pen;
        public string ColorHex { get; set; } = "#FF2D2D";
        public float Thickness { get; set; } = 8f; // in 1080p pixels
        public List<(float X, float Y)> Points { get; set; } = new(); // normalized 0..1
        public long CreatedTick { get; set; } = Stopwatch.GetTimestamp();
        public double FadeSeconds { get; set; } = 4.0; // <= 0 means Hold forever
    }

    /// <summary>
    /// Thread-safe Live Telestrator DSK engine.
    /// Stores normalized strokes from desktop Draw Pad or Web Remote touch canvas,
    /// rasterizes to 1920x1080 YUVA + 480x270 BGRA with smooth auto-fade,
    /// and composites onto both UYVY PGM and BGRA Alpha Fill+Key buffers.
    /// </summary>
    public sealed class TelestratorEngine
    {
        public volatile bool IsEnabled = false;
        public TelestratorTool ActiveTool = TelestratorTool.Pen;
        public string ActiveColorHex = "#FF2D2D";
        public float ActiveThickness = 8f;
        public double ActiveFadeSeconds = 4.0;

        private readonly object _lock = new object();
        private readonly List<TelestratorStroke> _strokes = new();
        private bool _dirty = true;
        private bool _hasVisiblePixels = false;

        private Bitmap? _bmp1080;
        private Graphics? _g1080;
        private byte[]? _bgra1080;
        private byte[]? _y1080;
        private byte[]? _u1080;
        private byte[]? _v1080;
        private byte[]? _a1080;
        private byte[]? _previewBgra480;

        public Action? OnChanged;

        public int StrokeCount
        {
            get { lock (_lock) return _strokes.Count; }
        }

        public void AddStroke(TelestratorStroke stroke)
        {
            if (stroke == null || stroke.Points.Count == 0) return;
            lock (_lock)
            {
                _strokes.Add(stroke);
                _dirty = true;
            }
            OnChanged?.Invoke();
        }

        public void Undo()
        {
            lock (_lock)
            {
                if (_strokes.Count > 0)
                {
                    _strokes.RemoveAt(_strokes.Count - 1);
                    _dirty = true;
                }
            }
            OnChanged?.Invoke();
        }

        public void Clear()
        {
            lock (_lock)
            {
                if (_strokes.Count > 0 || _hasVisiblePixels)
                {
                    _strokes.Clear();
                    _dirty = true;
                    _hasVisiblePixels = false;
                }
            }
            OnChanged?.Invoke();
        }

        private void EnsureBuffersLocked()
        {
            const int len = 1920 * 1080;
            if (_bmp1080 == null)
            {
                _bmp1080 = new Bitmap(1920, 1080, PixelFormat.Format32bppArgb);
                _g1080 = Graphics.FromImage(_bmp1080);
                _g1080.SmoothingMode = SmoothingMode.AntiAlias;
                _g1080.CompositingQuality = CompositingQuality.HighQuality;
            }
            _bgra1080 ??= new byte[len * 4];
            _y1080 ??= new byte[len];
            _u1080 ??= new byte[len];
            _v1080 ??= new byte[len];
            _a1080 ??= new byte[len];
            _previewBgra480 ??= new byte[480 * 270 * 4];
        }

        private bool UpdateRasterLocked()
        {
            long now = Stopwatch.GetTimestamp();
            double freq = Stopwatch.Frequency;

            bool anyFading = false;
            bool removedAny = false;
            for (int i = _strokes.Count - 1; i >= 0; i--)
            {
                var s = _strokes[i];
                if (s.FadeSeconds > 0)
                {
                    double age = (now - s.CreatedTick) / freq;
                    if (age >= s.FadeSeconds)
                    {
                        _strokes.RemoveAt(i);
                        removedAny = true;
                        continue;
                    }
                    double fadeStart = Math.Max(0.0, s.FadeSeconds - 0.65);
                    if (age >= fadeStart)
                    {
                        anyFading = true;
                    }
                }
            }

            if (removedAny) _dirty = true;
            if (!_dirty && !anyFading)
            {
                return _hasVisiblePixels;
            }

            _dirty = false;
            if (_strokes.Count == 0)
            {
                _hasVisiblePixels = false;
                if (_previewBgra480 != null) Array.Clear(_previewBgra480, 0, _previewBgra480.Length);
                return false;
            }

            EnsureBuffersLocked();
            _g1080!.Clear(Color.Transparent);

            for (int i = 0; i < _strokes.Count; i++)
            {
                var s = _strokes[i];
                double alphaMul = 1.0;
                if (s.FadeSeconds > 0)
                {
                    double age = (now - s.CreatedTick) / freq;
                    double fadeStart = Math.Max(0.0, s.FadeSeconds - 0.65);
                    if (age > fadeStart)
                    {
                        alphaMul = Math.Clamp(1.0 - (age - fadeStart) / Math.Max(0.05, s.FadeSeconds - fadeStart), 0.0, 1.0);
                    }
                }
                if (alphaMul <= 0.01) continue;

                Color baseCol = ParseColor(s.ColorHex, Color.Red);
                int baseAlpha = s.Tool == TelestratorTool.Highlighter ? 115 : 255;
                int aByte = Math.Clamp((int)Math.Round(baseAlpha * alphaMul), 1, 255);
                Color col = Color.FromArgb(aByte, baseCol.R, baseCol.G, baseCol.B);
                float width = Math.Clamp(s.Thickness, 2f, 40f);
                if (s.Tool == TelestratorTool.Highlighter) width *= 2.4f;

                DrawStroke(_g1080, s, col, width);
            }

            var bd = _bmp1080!.LockBits(new Rectangle(0, 0, 1920, 1080), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                Marshal.Copy(bd.Scan0, _bgra1080!, 0, _bgra1080!.Length);
            }
            finally
            {
                _bmp1080.UnlockBits(bd);
            }

            ConvertBgraToYuvaAndPreview(_bgra1080!, _y1080!, _u1080!, _v1080!, _a1080!, _previewBgra480!);
            _hasVisiblePixels = true;
            return true;
        }

        private static void DrawStroke(Graphics g, TelestratorStroke s, Color col, float width)
        {
            if (s.Points.Count == 0) return;

            if (s.Tool == TelestratorTool.Pen || s.Tool == TelestratorTool.Highlighter)
            {
                using var pen = new Pen(col, width)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };
                if (s.Points.Count == 1)
                {
                    var p = s.Points[0];
                    using var br = new SolidBrush(col);
                    float r = width * 0.5f;
                    g.FillEllipse(br, p.X * 1920f - r, p.Y * 1080f - r, width, width);
                    return;
                }
                var pts = new PointF[s.Points.Count];
                for (int i = 0; i < pts.Length; i++)
                    pts[i] = new PointF(s.Points[i].X * 1920f, s.Points[i].Y * 1080f);
                g.DrawLines(pen, pts);
            }
            else if (s.Tool == TelestratorTool.Circle)
            {
                var p0 = s.Points[0];
                var p1 = s.Points[s.Points.Count - 1];
                float x = Math.Min(p0.X, p1.X) * 1920f;
                float y = Math.Min(p0.Y, p1.Y) * 1080f;
                float w = Math.Max(8f, Math.Abs(p1.X - p0.X) * 1920f);
                float h = Math.Max(8f, Math.Abs(p1.Y - p0.Y) * 1080f);
                using var pen = new Pen(col, width);
                g.DrawEllipse(pen, x, y, w, h);
            }
            else if (s.Tool == TelestratorTool.Underline)
            {
                var p0 = s.Points[0];
                var p1 = s.Points[s.Points.Count - 1];
                float y = p0.Y * 1080f;
                using var pen = new Pen(col, width) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(pen, p0.X * 1920f, y, p1.X * 1920f, y);
            }
            else if (s.Tool == TelestratorTool.Arrow)
            {
                var p0 = s.Points[0];
                var p1 = s.Points[s.Points.Count - 1];
                float x1 = p0.X * 1920f, y1 = p0.Y * 1080f;
                float x2 = p1.X * 1920f, y2 = p1.Y * 1080f;
                using var pen = new Pen(col, width) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(pen, x1, y1, x2, y2);

                double angle = Math.Atan2(y2 - y1, x2 - x1);
                float headLen = Math.Max(22f, width * 3.4f);
                double spread = Math.PI / 6.5;
                PointF a1 = new PointF(
                    (float)(x2 - headLen * Math.Cos(angle - spread)),
                    (float)(y2 - headLen * Math.Sin(angle - spread)));
                PointF a2 = new PointF(
                    (float)(x2 - headLen * Math.Cos(angle + spread)),
                    (float)(y2 - headLen * Math.Sin(angle + spread)));
                g.DrawLine(pen, x2, y2, a1.X, a1.Y);
                g.DrawLine(pen, x2, y2, a2.X, a2.Y);
            }
        }

        private static unsafe void ConvertBgraToYuvaAndPreview(byte[] bgra, byte[] yArr, byte[] uArr, byte[] vArr, byte[] aArr, byte[] preview480)
        {
            fixed (byte* pBgra = bgra, pY = yArr, pU = uArr, pV = vArr, pA = aArr, pPrev = preview480)
            {
                const int total = 1920 * 1080;
                for (int i = 0; i < total; i++)
                {
                    int off = i * 4;
                    byte a = pBgra[off + 3];
                    pA[i] = a;
                    if (a == 0) continue;
                    byte b = pBgra[off];
                    byte g = pBgra[off + 1];
                    byte r = pBgra[off + 2];
                    int yv = ((66 * r + 129 * g + 25 * b + 128) >> 8) + 16;
                    int uv = ((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128;
                    int vv = ((112 * r - 94 * g - 18 * b + 128) >> 8) + 128;
                    pY[i] = (byte)(yv < 16 ? 16 : (yv > 235 ? 235 : yv));
                    pU[i] = (byte)(uv < 16 ? 16 : (uv > 240 ? 240 : uv));
                    pV[i] = (byte)(vv < 16 ? 16 : (vv > 240 ? 240 : vv));
                }

                for (int py = 0; py < 270; py++)
                {
                    byte* srcRow = pBgra + (py * 4) * (1920 * 4);
                    byte* dstRow = pPrev + py * (480 * 4);
                    for (int px = 0; px < 480; px++)
                    {
                        byte* s = srcRow + (px * 4) * 4;
                        byte* d = dstRow + px * 4;
                        d[0] = s[0];
                        d[1] = s[1];
                        d[2] = s[2];
                        d[3] = s[3];
                    }
                }
            }
        }

        public unsafe void BlendOntoUyvy1080(byte* uyvyBuffer)
        {
            if (!IsEnabled || uyvyBuffer == null) return;
            lock (_lock)
            {
                if (!UpdateRasterLocked()) return;
                ProgramCompositor.BlendPreparedRegionUyvy(uyvyBuffer, 0, 0, 1920, 1080, _y1080!, _u1080!, _v1080!, _a1080!, 100.0);
            }
        }

        public unsafe void BlendOntoBgra1080(byte* bgraBuffer)
        {
            if (!IsEnabled || bgraBuffer == null) return;
            lock (_lock)
            {
                if (!UpdateRasterLocked()) return;
                ProgramCompositor.BlendPreparedRegionBgra(bgraBuffer, 0, 0, 1920, 1080, _y1080!, _u1080!, _v1080!, _a1080!, 100.0);
            }
        }

        public byte[]? GetPreviewBgra480()
        {
            if (!IsEnabled) return null;
            lock (_lock)
            {
                if (!UpdateRasterLocked() || _previewBgra480 == null) return null;
                byte[] copy = new byte[_previewBgra480.Length];
                Buffer.BlockCopy(_previewBgra480, 0, copy, 0, copy.Length);
                return copy;
            }
        }

        private static Color ParseColor(string? hex, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(hex)) return fallback;
            try { return ColorTranslator.FromHtml(hex.Trim()); }
            catch { return fallback; }
        }
    }
}

