using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Native zero-dependency Adobe Photoshop (.psd) importer for Local CG Designer.
    /// Reads 8-bit and 16-bit RGB / Grayscale PSD files (raw &amp; PackBits RLE), preserves layer order,
    /// bounding boxes, opacity, visibility, Unicode layer names, Photoshop text layers (TySh),
    /// and falls back to the merged composite image for flattened PSDs.
    /// </summary>
    public static class LocalCgPsdImporter
    {
        private sealed class PsdChannelInfo
        {
            public short Id;
            public long DataLength;
        }

        private sealed class PsdLayerRecord
        {
            public int Top, Left, Bottom, Right;
            public int Width => Math.Max(0, Right - Left);
            public int Height => Math.Max(0, Bottom - Top);
            public List<PsdChannelInfo> Channels = new();
            public byte Opacity = 255;
            public byte Flags;
            public string Name = "Layer";
            public bool IsGroupMarker;
            public string? ExtractedText;
            public bool IsVisible => (Flags & 0x02) == 0;
        }

        public static List<CgElement> ImportFile(string psdPath, bool importTextLayersAsEditableText = true)
        {
            if (string.IsNullOrWhiteSpace(psdPath) || !File.Exists(psdPath))
                throw new FileNotFoundException("PSD file not found.", psdPath);

            using var fs = new FileStream(psdPath, FileMode.Open, FileAccess.Read, FileShare.Read);

            // 1. Header (26 bytes)
            string sig = ReadAscii(fs, 4);
            if (sig != "8BPS")
                throw new InvalidDataException("Not a valid Photoshop PSD file (missing 8BPS header).");

            ushort version = ReadUInt16BE(fs);
            if (version != 1)
                throw new NotSupportedException($"PSD version {version} (PSB Large Document) is not supported; save as standard .psd.");

            Skip(fs, 6); // reserved
            ushort numDocChannels = ReadUInt16BE(fs);
            int docHeight = ReadInt32BE(fs);
            int docWidth = ReadInt32BE(fs);
            ushort depth = ReadUInt16BE(fs);
            ushort colorMode = ReadUInt16BE(fs);

            if (docWidth <= 0 || docHeight <= 0 || docWidth > 16384 || docHeight > 16384)
                throw new InvalidDataException($"Unsupported PSD dimensions: {docWidth}x{docHeight}.");
            if (depth != 8 && depth != 16)
                throw new NotSupportedException($"Unsupported PSD bit depth ({depth}-bit). Convert to 8-bit or 16-bit RGB in Photoshop.");
            if (colorMode != 3 && colorMode != 1)
                throw new NotSupportedException($"Unsupported PSD color mode ({colorMode}). Convert to RGB (Image → Mode → RGB Color) in Photoshop.");

            // Scale document uniformly to fit 1920x1080 canvas
            double scale = (docWidth == 1920 && docHeight == 1080)
                ? 1.0
                : Math.Min(1920.0 / docWidth, 1080.0 / docHeight);
            double offsetX = (1920.0 - docWidth * scale) * 0.5;
            double offsetY = (1080.0 - docHeight * scale) * 0.5;

            // Output folder for extracted layer PNGs
            string safeBase = string.Concat(Path.GetFileNameWithoutExtension(psdPath)
                .Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'));
            if (string.IsNullOrWhiteSpace(safeBase)) safeBase = "psd";
            if (safeBase.Length > 24) safeBase = safeBase.Substring(0, 24);
            string outDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "DecklinkSwitcher",
                "PsdImports",
                $"{safeBase}_{DateTime.Now:yyyyMMdd_HHmmss}");

            // 2. Color Mode Data Section
            uint colorModeLen = ReadUInt32BE(fs);
            Skip(fs, colorModeLen);

            // 3. Image Resources Section
            uint imgResLen = ReadUInt32BE(fs);
            Skip(fs, imgResLen);

            // 4. Layer and Mask Information Section
            uint layerAndMaskLen = ReadUInt32BE(fs);
            long layerAndMaskEnd = fs.Position + layerAndMaskLen;

            var elements = new List<CgElement>();

            if (layerAndMaskLen > 4)
            {
                uint layerInfoLen = ReadUInt32BE(fs);
                if (layerInfoLen > 2 && fs.Position + layerInfoLen <= layerAndMaskEnd)
                {
                    short rawLayerCount = ReadInt16BE(fs);
                    int layerCount = Math.Abs((int)rawLayerCount);
                    var records = new List<PsdLayerRecord>(layerCount);

                    for (int i = 0; i < layerCount; i++)
                    {
                        var rec = ReadLayerRecord(fs);
                        records.Add(rec);
                    }

                    Directory.CreateDirectory(outDir);
                    int pngIndex = 1;

                    for (int i = 0; i < records.Count; i++)
                    {
                        var rec = records[i];
                        var channelPixels = new Dictionary<short, byte[]>();

                        foreach (var ch in rec.Channels)
                        {
                            long chStart = fs.Position;
                            long chEnd = chStart + ch.DataLength;
                            bool wantChannel = !rec.IsGroupMarker && rec.Width > 0 && rec.Height > 0 &&
                                               (ch.Id == 0 || ch.Id == 1 || ch.Id == 2 || ch.Id == -1);
                            if (wantChannel && ch.DataLength >= 2)
                            {
                                try
                                {
                                    byte[]? decoded = DecodeChannelData(fs, rec.Width, rec.Height, depth, chEnd);
                                    if (decoded != null)
                                        channelPixels[ch.Id] = decoded;
                                }
                                catch { }
                            }
                            if (fs.Position != chEnd)
                                fs.Seek(chEnd, SeekOrigin.Begin);
                        }

                        if (rec.IsGroupMarker || rec.Width <= 0 || rec.Height <= 0)
                            continue;

                        // Ensure we actually have visible pixel data
                        if (!channelPixels.ContainsKey(0))
                            continue;

                        double elX = Math.Round(offsetX + rec.Left * scale, 1);
                        double elY = Math.Round(offsetY + rec.Top * scale, 1);
                        double elW = Math.Max(4.0, Math.Round(rec.Width * scale, 1));
                        double elH = Math.Max(4.0, Math.Round(rec.Height * scale, 1));
                        double op = Math.Round(Math.Clamp(rec.Opacity / 255.0, 0.0, 1.0), 3);

                        if (importTextLayersAsEditableText && !string.IsNullOrWhiteSpace(rec.ExtractedText))
                        {
                            string txt = rec.ExtractedText.TrimEnd('\r', '\n');
                            string sampledHex = SampleDominantTextColorHex(channelPixels, rec.Width, rec.Height, colorMode);
                            int lineCount = Math.Max(1, txt.Split('\n').Length);
                            double estFontSize = Math.Clamp((elH / lineCount) * 0.82, 14.0, 220.0);

                            elements.Add(new CgElement
                            {
                                Kind = "Text",
                                Name = string.IsNullOrWhiteSpace(rec.Name) ? $"Text {pngIndex}" : rec.Name,
                                Text = txt,
                                X = elX,
                                Y = elY,
                                W = Math.Max(elW + 16, 40),
                                H = Math.Max(elH + 8, 24),
                                FontFamily = "Segoe UI",
                                FontSize = Math.Round(estFontSize, 1),
                                Bold = true,
                                TextColorHex = sampledHex,
                                FillHex = "",
                                BorderWidth = 0,
                                DropShadow = false,
                                Opacity = op,
                                Visible = rec.IsVisible
                            });
                            pngIndex++;
                            continue;
                        }

                        // Save cropped transparent PNG for raster / shape / smart-object layer
                        string safeLayerName = string.Concat((rec.Name ?? "layer")
                            .Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'));
                        if (string.IsNullOrWhiteSpace(safeLayerName)) safeLayerName = "layer";
                        if (safeLayerName.Length > 24) safeLayerName = safeLayerName.Substring(0, 24);
                        string pngPath = Path.Combine(outDir, $"layer_{pngIndex:D3}_{safeLayerName}.png");

                        if (SaveChannelsAsPng(channelPixels, rec.Width, rec.Height, colorMode, pngPath))
                        {
                            elements.Add(new CgElement
                            {
                                Kind = "Image",
                                Name = string.IsNullOrWhiteSpace(rec.Name) ? $"Layer {pngIndex}" : rec.Name,
                                ImagePath = pngPath,
                                X = elX,
                                Y = elY,
                                W = elW,
                                H = elH,
                                FillHex = "",
                                BorderWidth = 0,
                                DropShadow = false,
                                Opacity = op,
                                Visible = rec.IsVisible
                            });
                            pngIndex++;
                        }
                    }
                }
            }

            // Seek to end of Layer and Mask section
            if (fs.Position != layerAndMaskEnd && layerAndMaskEnd <= fs.Length)
                fs.Seek(layerAndMaskEnd, SeekOrigin.Begin);

            // 5. Fallback for flattened PSDs (no layer records): decode merged Image Data section
            if (elements.Count == 0 && fs.Position + 2 < fs.Length)
            {
                Directory.CreateDirectory(outDir);
                string mergedPath = Path.Combine(outDir, "merged_composite.png");
                if (DecodeMergedImageDataToPng(fs, docWidth, docHeight, numDocChannels, depth, colorMode, mergedPath))
                {
                    elements.Add(new CgElement
                    {
                        Kind = "Image",
                        Name = Path.GetFileNameWithoutExtension(psdPath),
                        ImagePath = mergedPath,
                        X = Math.Round(offsetX, 1),
                        Y = Math.Round(offsetY, 1),
                        W = Math.Round(docWidth * scale, 1),
                        H = Math.Round(docHeight * scale, 1),
                        FillHex = "",
                        BorderWidth = 0,
                        DropShadow = false,
                        Opacity = 1.0,
                        Visible = true
                    });
                }
            }

            return elements;
        }

        private static PsdLayerRecord ReadLayerRecord(Stream fs)
        {
            var rec = new PsdLayerRecord
            {
                Top = ReadInt32BE(fs),
                Left = ReadInt32BE(fs),
                Bottom = ReadInt32BE(fs),
                Right = ReadInt32BE(fs)
            };

            ushort chCount = ReadUInt16BE(fs);
            for (int c = 0; c < chCount; c++)
            {
                short chId = ReadInt16BE(fs);
                uint chLen = ReadUInt32BE(fs);
                rec.Channels.Add(new PsdChannelInfo { Id = chId, DataLength = chLen });
            }

            Skip(fs, 4); // blend mode sig "8BIM"
            Skip(fs, 4); // blend mode key
            rec.Opacity = (byte)Math.Max(0, fs.ReadByte());
            fs.ReadByte(); // clipping
            rec.Flags = (byte)Math.Max(0, fs.ReadByte());
            fs.ReadByte(); // filler

            uint extraLen = ReadUInt32BE(fs);
            long extraEnd = fs.Position + extraLen;

            if (extraLen >= 8)
            {
                // Layer mask data
                uint maskLen = ReadUInt32BE(fs);
                Skip(fs, maskLen);

                // Layer blending ranges
                uint rangesLen = ReadUInt32BE(fs);
                Skip(fs, rangesLen);

                // Pascal layer name padded to multiple of 4
                int nameLen = Math.Max(0, fs.ReadByte());
                byte[] nameBytes = ReadExact(fs, nameLen);
                rec.Name = Encoding.Latin1.GetString(nameBytes).Trim();
                int paddedNameTotal = ((nameLen + 1) + 3) & ~3;
                int padSkip = paddedNameTotal - (nameLen + 1);
                if (padSkip > 0) Skip(fs, padSkip);

                // Additional Layer Information tagged blocks
                while (fs.Position + 12 <= extraEnd)
                {
                    string tagSig = ReadAscii(fs, 4);
                    if (tagSig != "8BIM" && tagSig != "8B64")
                        break;

                    string key = ReadAscii(fs, 4);
                    uint blockLen = ReadUInt32BE(fs);
                    long blockStart = fs.Position;
                    long blockEnd = Math.Min(extraEnd, blockStart + blockLen);

                    if (key == "luni" && blockLen >= 4)
                    {
                        uint charCount = ReadUInt32BE(fs);
                        long byteLen = charCount * 2L;
                        if (charCount > 0 && byteLen <= blockLen - 4)
                        {
                            byte[] uni = ReadExact(fs, (int)byteLen);
                            string uName = Encoding.BigEndianUnicode.GetString(uni).TrimEnd('\0').Trim();
                            if (!string.IsNullOrEmpty(uName))
                                rec.Name = uName;
                        }
                    }
                    else if ((key == "lsct" || key == "lsdk") && blockLen >= 4)
                    {
                        uint divType = ReadUInt32BE(fs);
                        // 1 = open folder, 2 = closed folder, 3 = bounding section divider
                        if (divType == 1 || divType == 2 || divType == 3)
                            rec.IsGroupMarker = true;
                    }
                    else if (key == "TySh" && blockLen > 20 && blockLen < 4 * 1024 * 1024)
                    {
                        byte[] tyData = ReadExact(fs, (int)blockLen);
                        string? extracted = TryExtractTextFromTySh(tyData);
                        if (!string.IsNullOrWhiteSpace(extracted))
                            rec.ExtractedText = extracted;
                    }

                    // Advance to even/aligned end of tagged block
                    long alignedEnd = blockStart + ((blockLen + 1) & ~1L);
                    if (alignedEnd > extraEnd) alignedEnd = blockEnd;
                    if (fs.Position != alignedEnd)
                        fs.Seek(alignedEnd, SeekOrigin.Begin);
                }
            }

            if (fs.Position != extraEnd)
                fs.Seek(extraEnd, SeekOrigin.Begin);

            return rec;
        }

        /// <summary>
        /// Extracts the UTF-16BE string from the Photoshop Type Tool (TySh) Action Descriptor "Txt " key.
        /// </summary>
        private static string? TryExtractTextFromTySh(byte[] data)
        {
            // Look for ASCII marker: "Txt " followed by "TEXT" followed by 4-byte BE char count + UTF-16BE chars
            for (int i = 0; i + 12 < data.Length; i++)
            {
                if (data[i] == (byte)'T' && data[i + 1] == (byte)'x' && data[i + 2] == (byte)'t' && data[i + 3] == (byte)' ' &&
                    data[i + 4] == (byte)'T' && data[i + 5] == (byte)'E' && data[i + 6] == (byte)'X' && data[i + 7] == (byte)'T')
                {
                    int charCount = (data[i + 8] << 24) | (data[i + 9] << 16) | (data[i + 10] << 8) | data[i + 11];
                    int byteCount = charCount * 2;
                    if (charCount > 0 && charCount < 65536 && i + 12 + byteCount <= data.Length)
                    {
                        string raw = Encoding.BigEndianUnicode.GetString(data, i + 12, byteCount);
                        return raw.TrimEnd('\0').Replace('\r', '\n');
                    }
                }
            }
            return null;
        }

        private static byte[]? DecodeChannelData(Stream fs, int width, int height, ushort depth, long chEnd)
        {
            ushort compression = ReadUInt16BE(fs);
            int bytesPerSample = depth == 16 ? 2 : 1;
            int rowBytes = width * bytesPerSample;
            byte[] out8 = new byte[width * height];

            if (compression == 0) // Raw
            {
                byte[] row = new byte[rowBytes];
                for (int y = 0; y < height; y++)
                {
                    if (fs.Position + rowBytes > chEnd) break;
                    int read = fs.Read(row, 0, rowBytes);
                    if (read < rowBytes) break;
                    int dstRow = y * width;
                    if (bytesPerSample == 1)
                        Buffer.BlockCopy(row, 0, out8, dstRow, width);
                    else
                        for (int x = 0; x < width; x++) out8[dstRow + x] = row[x * 2]; // MSB of 16-bit BE
                }
                return out8;
            }
            else if (compression == 1) // PackBits RLE
            {
                ushort[] rowLens = new ushort[height];
                for (int y = 0; y < height; y++)
                    rowLens[y] = ReadUInt16BE(fs);

                byte[] decodedRow = new byte[rowBytes];
                for (int y = 0; y < height; y++)
                {
                    int compLen = rowLens[y];
                    if (compLen <= 0 || fs.Position + compLen > chEnd) continue;
                    byte[] comp = ReadExact(fs, compLen);
                    DecodePackBitsRow(comp, decodedRow);
                    int dstRow = y * width;
                    if (bytesPerSample == 1)
                        Buffer.BlockCopy(decodedRow, 0, out8, dstRow, width);
                    else
                        for (int x = 0; x < width; x++) out8[dstRow + x] = decodedRow[x * 2];
                }
                return out8;
            }

            return null;
        }

        private static void DecodePackBitsRow(byte[] src, byte[] dst)
        {
            int si = 0, di = 0;
            int sLen = src.Length, dLen = dst.Length;
            while (si < sLen && di < dLen)
            {
                sbyte n = unchecked((sbyte)src[si++]);
                if (n >= 0)
                {
                    int count = n + 1;
                    int copy = Math.Min(count, Math.Min(sLen - si, dLen - di));
                    Buffer.BlockCopy(src, si, dst, di, copy);
                    si += count;
                    di += copy;
                }
                else if (n != -128)
                {
                    int count = 1 - n;
                    if (si >= sLen) break;
                    byte val = src[si++];
                    int fill = Math.Min(count, dLen - di);
                    for (int k = 0; k < fill; k++) dst[di++] = val;
                }
            }
        }

        private static string SampleDominantTextColorHex(Dictionary<short, byte[]> channels, int w, int h, ushort colorMode)
        {
            if (!channels.TryGetValue(0, out var rCh)) return "#FFFFFF";
            channels.TryGetValue(1, out var gCh);
            channels.TryGetValue(2, out var bCh);
            channels.TryGetValue(-1, out var aCh);
            if (colorMode == 1) { gCh = rCh; bCh = rCh; }

            long sumR = 0, sumG = 0, sumB = 0, count = 0;
            int total = w * h;
            int step = Math.Max(1, total / 4096);
            for (int i = 0; i < total; i += step)
            {
                byte a = aCh != null ? aCh[i] : (byte)255;
                if (a < 180) continue;
                sumR += rCh[i];
                sumG += gCh != null ? gCh[i] : rCh[i];
                sumB += bCh != null ? bCh[i] : rCh[i];
                count++;
            }
            if (count == 0) return "#FFFFFF";
            return $"#{(byte)(sumR / count):X2}{(byte)(sumG / count):X2}{(byte)(sumB / count):X2}";
        }

        private static bool SaveChannelsAsPng(Dictionary<short, byte[]> channels, int w, int h, ushort colorMode, string pngPath)
        {
            if (!channels.TryGetValue(0, out var rCh)) return false;
            channels.TryGetValue(1, out var gCh);
            channels.TryGetValue(2, out var bCh);
            channels.TryGetValue(-1, out var aCh);
            if (colorMode == 1) { gCh = rCh; bCh = rCh; }

            int total = w * h;
            bool anyOpaque = false;
            byte[] bgra = new byte[total * 4];
            for (int i = 0; i < total; i++)
            {
                byte a = aCh != null ? aCh[i] : (byte)255;
                if (a > 0) anyOpaque = true;
                int o = i * 4;
                bgra[o + 0] = bCh != null ? bCh[i] : rCh[i];
                bgra[o + 1] = gCh != null ? gCh[i] : rCh[i];
                bgra[o + 2] = rCh[i];
                bgra[o + 3] = a;
            }
            if (!anyOpaque) return false;

            using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                Marshal.Copy(bgra, 0, bd.Scan0, bgra.Length);
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
            bmp.Save(pngPath, ImageFormat.Png);
            return true;
        }

        private static bool DecodeMergedImageDataToPng(Stream fs, int w, int h, ushort numChannels, ushort depth, ushort colorMode, string pngPath)
        {
            try
            {
                ushort compression = ReadUInt16BE(fs);
                int bytesPerSample = depth == 16 ? 2 : 1;
                int rowBytes = w * bytesPerSample;
                int chToRead = Math.Min((int)numChannels, colorMode == 1 ? 2 : 4);
                var channels = new Dictionary<short, byte[]>();

                ushort[,]? rleRowLens = null;
                if (compression == 1)
                {
                    rleRowLens = new ushort[numChannels, h];
                    for (int c = 0; c < numChannels; c++)
                        for (int y = 0; y < h; y++)
                            rleRowLens[c, y] = ReadUInt16BE(fs);
                }
                else if (compression != 0)
                {
                    return false;
                }

                byte[] rowBuf = new byte[rowBytes];
                for (int c = 0; c < chToRead; c++)
                {
                    byte[] ch8 = new byte[w * h];
                    for (int y = 0; y < h; y++)
                    {
                        if (compression == 0)
                        {
                            if (fs.Read(rowBuf, 0, rowBytes) < rowBytes) break;
                        }
                        else
                        {
                            int compLen = rleRowLens![c, y];
                            byte[] comp = ReadExact(fs, compLen);
                            DecodePackBitsRow(comp, rowBuf);
                        }
                        int dstRow = y * w;
                        if (bytesPerSample == 1)
                            Buffer.BlockCopy(rowBuf, 0, ch8, dstRow, w);
                        else
                            for (int x = 0; x < w; x++) ch8[dstRow + x] = rowBuf[x * 2];
                    }
                    short chId = (colorMode == 1 && c == 1) || (colorMode == 3 && c == 3) ? (short)-1 : (short)c;
                    channels[chId] = ch8;
                }

                return SaveChannelsAsPng(channels, w, h, colorMode, pngPath);
            }
            catch
            {
                return false;
            }
        }

        private static string ReadAscii(Stream s, int count) => Encoding.ASCII.GetString(ReadExact(s, count));

        private static byte[] ReadExact(Stream s, int count)
        {
            if (count <= 0) return Array.Empty<byte>();
            byte[] buf = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                int r = s.Read(buf, offset, count - offset);
                if (r <= 0) throw new EndOfStreamException("Unexpected end of PSD file.");
                offset += r;
            }
            return buf;
        }

        private static ushort ReadUInt16BE(Stream s)
        {
            byte[] b = ReadExact(s, 2);
            return (ushort)((b[0] << 8) | b[1]);
        }

        private static short ReadInt16BE(Stream s) => unchecked((short)ReadUInt16BE(s));

        private static uint ReadUInt32BE(Stream s)
        {
            byte[] b = ReadExact(s, 4);
            return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        }

        private static int ReadInt32BE(Stream s) => unchecked((int)ReadUInt32BE(s));

        private static void Skip(Stream s, long count)
        {
            if (count > 0) s.Seek(count, SeekOrigin.Current);
        }
    }
}

