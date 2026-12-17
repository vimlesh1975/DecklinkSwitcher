using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Pure C# ISO/IEC 18004 QR Code encoder (Versions 1-8, ECC Level M, Byte mode)
    /// and broadcast DSK card renderer.
    /// </summary>
    internal static class QrMatrixEncoder
    {
        // (Version -> [totalCodewords, ecPerBlock, numBlocks, alignmentCenter])
        private static readonly int[][] VersionTable =
        {
            new[] { 0, 0, 0, 0 },        // unused
            new[] { 26, 10, 1, 0 },      // V1 (21x21, 16 data bytes)
            new[] { 44, 16, 1, 18 },     // V2 (25x25, 28 data bytes)
            new[] { 70, 26, 1, 22 },     // V3 (29x29, 44 data bytes)
            new[] { 100, 18, 2, 26 },    // V4 (33x33, 64 data bytes)
            new[] { 134, 24, 2, 30 },    // V5 (37x37, 86 data bytes)
            new[] { 172, 16, 4, 34 },    // V6 (41x41, 108 data bytes)
            new[] { 196, 18, 4, 22 },    // V7 (45x45, 124 data bytes, align 6,22,38)
            new[] { 242, 22, 4, 24 },    // V8 (49x49, 154 data bytes, align 6,24,42)
        };

        private static readonly byte[] GfExp = new byte[512];
        private static readonly byte[] GfLog = new byte[256];

        static QrMatrixEncoder()
        {
            int x = 1;
            for (int i = 0; i < 255; i++)
            {
                GfExp[i] = (byte)x;
                GfLog[x] = (byte)i;
                x <<= 1;
                if ((x & 0x100) != 0) x ^= 0x11D;
            }
            for (int i = 255; i < 512; i++) GfExp[i] = GfExp[i - 255];
        }

        private static byte GfMul(byte a, byte b) => (a == 0 || b == 0) ? (byte)0 : GfExp[GfLog[a] + GfLog[b]];

        private static byte[] BuildRsGenerator(int degree)
        {
            byte[] gen = { 1 };
            for (int i = 0; i < degree; i++)
            {
                byte[] next = new byte[gen.Length + 1];
                byte factor = GfExp[i];
                for (int j = 0; j < gen.Length; j++)
                {
                    next[j] ^= gen[j];
                    next[j + 1] ^= GfMul(gen[j], factor);
                }
                gen = next;
            }
            return gen;
        }

        private static byte[] ComputeRsEcc(byte[] data, int ecCount)
        {
            byte[] gen = BuildRsGenerator(ecCount);
            byte[] rem = new byte[ecCount];
            foreach (byte b in data)
            {
                byte factor = (byte)(b ^ rem[0]);
                Array.Copy(rem, 1, rem, 0, ecCount - 1);
                rem[ecCount - 1] = 0;
                if (factor != 0)
                {
                    for (int i = 0; i < ecCount; i++)
                        rem[i] ^= GfMul(gen[i + 1], factor);
                }
            }
            return rem;
        }

        public static bool[,] Encode(string text)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(string.IsNullOrEmpty(text) ? "https://github.com/vimlesh1975/DecklinkSwitcher" : text);
            int ver = 1;
            for (; ver <= 8; ver++)
            {
                int dataCap = VersionTable[ver][0] - VersionTable[ver][1] * VersionTable[ver][2];
                if (utf8.Length + 2 <= dataCap) break;
            }
            if (ver > 8)
            {
                ver = 8;
                int maxLen = (VersionTable[8][0] - VersionTable[8][1] * VersionTable[8][2]) - 2;
                Array.Resize(ref utf8, maxLen);
            }

            int totalCw = VersionTable[ver][0];
            int ecPerBlock = VersionTable[ver][1];
            int numBlocks = VersionTable[ver][2];
            int dataCwTotal = totalCw - ecPerBlock * numBlocks;

            // Encode bit stream: Mode 0100 (Byte), 8-bit length, payload, terminator, pad
            var bits = new List<int>(dataCwTotal * 8);
            void AppendBits(int val, int len)
            {
                for (int i = len - 1; i >= 0; i--) bits.Add((val >> i) & 1);
            }
            AppendBits(0b0100, 4);
            AppendBits(utf8.Length, 8);
            foreach (byte b in utf8) AppendBits(b, 8);
            int remBits = dataCwTotal * 8 - bits.Count;
            if (remBits > 0) AppendBits(0, Math.Min(4, remBits));
            while (bits.Count % 8 != 0) bits.Add(0);

            var dataBytes = new byte[dataCwTotal];
            int byteCount = bits.Count / 8;
            for (int i = 0; i < byteCount; i++)
            {
                int v = 0;
                for (int b = 0; b < 8; b++) v = (v << 1) | bits[i * 8 + b];
                dataBytes[i] = (byte)v;
            }
            for (int i = byteCount; i < dataCwTotal; i++)
                dataBytes[i] = ((i - byteCount) % 2 == 0) ? (byte)0xEC : (byte)0x11;

            // Split into blocks & compute RS ECC
            int shortBlocks = numBlocks - (dataCwTotal % numBlocks);
            int shortLen = dataCwTotal / numBlocks;
            var dataBlocks = new byte[numBlocks][];
            var ecBlocks = new byte[numBlocks][];
            int offset = 0;
            for (int b = 0; b < numBlocks; b++)
            {
                int len = shortLen + (b >= shortBlocks ? 1 : 0);
                dataBlocks[b] = new byte[len];
                Array.Copy(dataBytes, offset, dataBlocks[b], 0, len);
                offset += len;
                ecBlocks[b] = ComputeRsEcc(dataBlocks[b], ecPerBlock);
            }

            // Interleave data & ECC codewords
            var finalBytes = new List<byte>(totalCw);
            int maxDataLen = shortLen + (dataCwTotal % numBlocks > 0 ? 1 : 0);
            for (int i = 0; i < maxDataLen; i++)
                for (int b = 0; b < numBlocks; b++)
                    if (i < dataBlocks[b].Length) finalBytes.Add(dataBlocks[b][i]);
            for (int i = 0; i < ecPerBlock; i++)
                for (int b = 0; b < numBlocks; b++)
                    finalBytes.Add(ecBlocks[b][i]);

            int size = ver * 4 + 17;
            bool[,] bestModules = new bool[size, size];
            int bestPenalty = int.MaxValue;

            for (int mask = 0; mask < 8; mask++)
            {
                bool[,] m = new bool[size, size];
                bool[,] isFunc = new bool[size, size];

                DrawFunctionPatterns(m, isFunc, ver, size);
                PlaceDataBits(m, isFunc, finalBytes, size);
                ApplyMask(m, isFunc, mask, size);
                DrawFormatInfo(m, isFunc, mask, size);

                int pen = ComputePenalty(m, size);
                if (pen < bestPenalty)
                {
                    bestPenalty = pen;
                    bestModules = m;
                }
            }

            return bestModules;
        }

        private static void SetFunc(bool[,] m, bool[,] isFunc, int x, int y, bool dark)
        {
            if (x < 0 || y < 0 || x >= m.GetLength(0) || y >= m.GetLength(0)) return;
            m[y, x] = dark;
            isFunc[y, x] = true;
        }

        private static void DrawFinder(bool[,] m, bool[,] isFunc, int cx, int cy, int size)
        {
            for (int dy = -4; dy <= 4; dy++)
            {
                for (int dx = -4; dx <= 4; dx++)
                {
                    int x = cx + dx, y = cy + dy;
                    if (x < 0 || y < 0 || x >= size || y >= size) continue;
                    int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    SetFunc(m, isFunc, x, y, dist != 2 && dist != 4);
                }
            }
        }

        private static void DrawAlignment(bool[,] m, bool[,] isFunc, int cx, int cy)
        {
            for (int dy = -2; dy <= 2; dy++)
                for (int dx = -2; dx <= 2; dx++)
                    SetFunc(m, isFunc, cx + dx, cy + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
        }

        private static void DrawFunctionPatterns(bool[,] m, bool[,] isFunc, int ver, int size)
        {
            DrawFinder(m, isFunc, 3, 3, size);
            DrawFinder(m, isFunc, size - 4, 3, size);
            DrawFinder(m, isFunc, 3, size - 4, size);

            for (int i = 8; i < size - 8; i++)
            {
                SetFunc(m, isFunc, i, 6, i % 2 == 0);
                SetFunc(m, isFunc, 6, i, i % 2 == 0);
            }

            if (ver >= 2 && ver <= 6)
            {
                int c = VersionTable[ver][3];
                DrawAlignment(m, isFunc, c, c);
            }
            else if (ver >= 7)
            {
                int mid = VersionTable[ver][3];
                int[] pos = { 6, mid, size - 7 };
                foreach (int py in pos)
                    foreach (int px in pos)
                        if (!isFunc[py, px]) DrawAlignment(m, isFunc, px, py);
            }

            SetFunc(m, isFunc, 8, size - 8, true); // Dark module
            for (int i = 0; i < 9; i++)
            {
                if (!isFunc[8, i]) isFunc[8, i] = true;
                if (!isFunc[i, 8]) isFunc[i, 8] = true;
            }
            for (int i = size - 8; i < size; i++)
            {
                if (!isFunc[8, i]) isFunc[8, i] = true;
                if (!isFunc[i, 8]) isFunc[i, 8] = true;
            }
            if (ver >= 7)
            {
                for (int i = 0; i < 6; i++)
                    for (int j = 0; j < 3; j++)
                    {
                        isFunc[i, size - 11 + j] = true;
                        isFunc[size - 11 + j, i] = true;
                    }
            }
        }

        private static void PlaceDataBits(bool[,] m, bool[,] isFunc, List<byte> data, int size)
        {
            int bitIdx = 0;
            int totalBits = data.Count * 8;
            for (int right = size - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5;
                for (int vert = 0; vert < size; vert++)
                {
                    for (int j = 0; j < 2; j++)
                    {
                        int x = right - j;
                        bool upward = ((right + 1) & 2) == 0;
                        int y = upward ? size - 1 - vert : vert;
                        if (!isFunc[y, x] && bitIdx < totalBits)
                        {
                            m[y, x] = ((data[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1) != 0;
                            bitIdx++;
                        }
                    }
                }
            }
        }

        private static void ApplyMask(bool[,] m, bool[,] isFunc, int mask, int size)
        {
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    if (isFunc[y, x]) continue;
                    bool inv = mask switch
                    {
                        0 => (x + y) % 2 == 0,
                        1 => y % 2 == 0,
                        2 => x % 3 == 0,
                        3 => (x + y) % 3 == 0,
                        4 => (x / 3 + y / 2) % 2 == 0,
                        5 => x * y % 2 + x * y % 3 == 0,
                        6 => (x * y % 2 + x * y % 3) % 2 == 0,
                        7 => ((x + y) % 2 + x * y % 3) % 2 == 0,
                        _ => false
                    };
                    if (inv) m[y, x] = !m[y, x];
                }
            }
        }

        private static void DrawFormatInfo(bool[,] m, bool[,] isFunc, int mask, int size)
        {
            // ECC Level M = 00
            int data = (0b00 << 3) | mask;
            int rem = data;
            for (int i = 0; i < 10; i++) rem = (rem << 1) ^ (((rem >> 9) & 1) * 0x537);
            int bits = ((data << 10) | rem) ^ 0x5412;

            for (int i = 0; i <= 5; i++) SetFunc(m, isFunc, 8, i, ((bits >> i) & 1) != 0);
            SetFunc(m, isFunc, 8, 7, ((bits >> 6) & 1) != 0);
            SetFunc(m, isFunc, 8, 8, ((bits >> 7) & 1) != 0);
            SetFunc(m, isFunc, 7, 8, ((bits >> 8) & 1) != 0);
            for (int i = 9; i < 15; i++) SetFunc(m, isFunc, 14 - i, 8, ((bits >> i) & 1) != 0);

            for (int i = 0; i < 8; i++) SetFunc(m, isFunc, size - 1 - i, 8, ((bits >> i) & 1) != 0);
            for (int i = 8; i < 15; i++) SetFunc(m, isFunc, 8, size - 15 + i, ((bits >> i) & 1) != 0);
        }

        private static int ComputePenalty(bool[,] m, int size)
        {
            int pen = 0;
            for (int y = 0; y < size; y++)
            {
                int run = 1;
                for (int x = 1; x < size; x++)
                {
                    if (m[y, x] == m[y, x - 1]) run++;
                    else { if (run >= 5) pen += 3 + (run - 5); run = 1; }
                }
                if (run >= 5) pen += 3 + (run - 5);
            }
            for (int x = 0; x < size; x++)
            {
                int run = 1;
                for (int y = 1; y < size; y++)
                {
                    if (m[y, x] == m[y - 1, x]) run++;
                    else { if (run >= 5) pen += 3 + (run - 5); run = 1; }
                }
                if (run >= 5) pen += 3 + (run - 5);
            }
            for (int y = 0; y < size - 1; y++)
                for (int x = 0; x < size - 1; x++)
                    if (m[y, x] == m[y, x + 1] && m[y, x] == m[y + 1, x] && m[y, x] == m[y + 1, x + 1])
                        pen += 3;
            return pen;
        }
    }

    internal static class QrOverlayRenderer
    {
        public static MainWindow.PreparedClockPill RenderQrCard(string urlText, string labelText, double scalePercent, string bgHex, string textHex)
        {
            bool[,] modules = QrMatrixEncoder.Encode(urlText);
            int modCount = modules.GetLength(0);

            double scale = Math.Clamp(scalePercent, 50.0, 150.0) / 100.0;
            int qrInnerPx = (int)Math.Round(210 * scale);
            int cellPx = Math.Max(2, qrInnerPx / (modCount + 4));
            int qrBoxPx = cellPx * (modCount + 4); // 2-module quiet zone on each side
            int pad = (int)Math.Round(16 * scale);

            bool hasLabel = !string.IsNullOrWhiteSpace(labelText);
            int topH = hasLabel ? (int)Math.Round(34 * scale) : 0;
            string shortUrl = (urlText ?? "").Replace("https://", "").Replace("http://", "");
            if (shortUrl.Length > 26) shortUrl = shortUrl.Substring(0, 24) + "…";
            int botH = !string.IsNullOrWhiteSpace(shortUrl) ? (int)Math.Round(26 * scale) : 0;

            int w = ((qrBoxPx + pad * 2) + 1) & ~1;
            int h = Math.Max(40, qrBoxPx + pad * 2 + topH + botH);

            Color bgCol = ParseColor(bgHex, Color.FromArgb(240, 15, 23, 42));
            Color txtCol = ParseColor(textHex, Color.White);

            using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (var path = RoundedRect(new RectangleF(1, 1, w - 2, h - 2), (float)(14 * scale)))
                using (var br = new SolidBrush(Color.FromArgb(235, bgCol.R, bgCol.G, bgCol.B)))
                using (var pen = new Pen(Color.FromArgb(160, 148, 163, 184), 2f))
                {
                    g.FillPath(br, path);
                    g.DrawPath(pen, path);
                }

                if (hasLabel)
                {
                    using var font = new Font("Segoe UI", (float)(15.5 * scale), FontStyle.Bold, GraphicsUnit.Pixel);
                    using var br = new SolidBrush(txtCol);
                    var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString(labelText.Trim(), font, br, new RectangleF(4, pad * 0.5f, w - 8, topH), sf);
                }

                int qrX = (w - qrBoxPx) / 2;
                int qrY = pad + topH;
                using (var whiteBr = new SolidBrush(Color.White))
                {
                    g.FillRectangle(whiteBr, qrX, qrY, qrBoxPx, qrBoxPx);
                }
                using (var darkBr = new SolidBrush(Color.Black))
                {
                    for (int my = 0; my < modCount; my++)
                    {
                        for (int mx = 0; mx < modCount; mx++)
                        {
                            if (modules[my, mx])
                                g.FillRectangle(darkBr, qrX + (mx + 2) * cellPx, qrY + (my + 2) * cellPx, cellPx, cellPx);
                        }
                    }
                }

                if (botH > 0)
                {
                    using var font = new Font("Segoe UI", (float)(12.5 * scale), FontStyle.Regular, GraphicsUnit.Pixel);
                    using var br = new SolidBrush(Color.FromArgb(220, txtCol.R, txtCol.G, txtCol.B));
                    var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString(shortUrl, font, br, new RectangleF(6, qrY + qrBoxPx + 4, w - 12, botH), sf);
                }
            }

            var bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            byte[] bgra = new byte[w * h * 4];
            try { Marshal.Copy(bd.Scan0, bgra, 0, bgra.Length); }
            finally { bmp.UnlockBits(bd); }

            int total = w * h;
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

            int pw = Math.Max(2, w / 4);
            int ph = Math.Max(2, h / 4);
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

            return new MainWindow.PreparedClockPill
            {
                Width = w,
                Height = h,
                Y = yArr,
                U = uArr,
                V = vArr,
                A = aArr,
                PreviewBgra = prevBgra,
                PreviewWidth = pw,
                PreviewHeight = ph
            };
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
