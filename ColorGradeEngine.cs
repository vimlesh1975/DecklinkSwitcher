using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;

namespace DecklinkSwitcher
{
    public sealed class ColorGradeConfig
    {
        public bool Enabled { get; set; } = false;
        public double Lift { get; set; } = 0.0;        // -0.5 .. +0.5
        public double Gamma { get; set; } = 1.0;       //  0.4 ..  2.2
        public double Gain { get; set; } = 1.0;        //  0.4 ..  2.0
        public double Saturation { get; set; } = 1.0;  //  0.0 ..  2.0
        public double Temperature { get; set; } = 0.0; // -1.0 .. +1.0
        public string CubeLutPath { get; set; } = "";
        public double CubeLutIntensity { get; set; } = 1.0; // 0.0 .. 1.0

        public ColorGradeConfig Clone() => new()
        {
            Enabled = Enabled,
            Lift = Lift,
            Gamma = Gamma,
            Gain = Gain,
            Saturation = Saturation,
            Temperature = Temperature,
            CubeLutPath = CubeLutPath,
            CubeLutIntensity = CubeLutIntensity
        };
    }

    internal sealed class CubeLut3D
    {
        public int Size { get; }
        public float[] Data { get; } // Size^3 * 3 (R,G,B)

        public CubeLut3D(int size, float[] data)
        {
            Size = size;
            Data = data;
        }

        public static CubeLut3D? TryLoad(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            try
            {
                int size = 0;
                var vals = new List<float>(33 * 33 * 33 * 3);
                foreach (string rawLine in File.ReadLines(path))
                {
                    string line = rawLine.Trim();
                    if (line.Length == 0 || line.StartsWith('#')) continue;
                    if (line.StartsWith("TITLE", StringComparison.OrdinalIgnoreCase) ||
                        line.StartsWith("DOMAIN_MIN", StringComparison.OrdinalIgnoreCase) ||
                        line.StartsWith("DOMAIN_MAX", StringComparison.OrdinalIgnoreCase) ||
                        line.StartsWith("LUT_1D_SIZE", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (line.StartsWith("LUT_3D_SIZE", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 2 && int.TryParse(parts[1], out int s)) size = s;
                        continue;
                    }

                    var nums = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (nums.Length >= 3 &&
                        float.TryParse(nums[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float r) &&
                        float.TryParse(nums[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float g) &&
                        float.TryParse(nums[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float b))
                    {
                        vals.Add(Math.Clamp(r, 0f, 1f));
                        vals.Add(Math.Clamp(g, 0f, 1f));
                        vals.Add(Math.Clamp(b, 0f, 1f));
                    }
                }

                if (size < 2 || vals.Count < size * size * size * 3) return null;
                return new CubeLut3D(size, vals.ToArray());
            }
            catch
            {
                return null;
            }
        }

        public void SampleTrilinear(float r, float g, float b, out float outR, out float outG, out float outB)
        {
            int n = Size;
            float fr = Math.Clamp(r, 0f, 1f) * (n - 1);
            float fg = Math.Clamp(g, 0f, 1f) * (n - 1);
            float fb = Math.Clamp(b, 0f, 1f) * (n - 1);

            int r0 = Math.Min((int)fr, n - 2), r1 = r0 + 1;
            int g0 = Math.Min((int)fg, n - 2), g1 = g0 + 1;
            int b0 = Math.Min((int)fb, n - 2), b1 = b0 + 1;

            float dr = fr - r0, dg = fg - g0, db = fb - b0;

            // .cube order: R fastest, then G, then B
            int Idx(int ri, int gi, int bi) => ((bi * n + gi) * n + ri) * 3;

            float Lerp(float c0, float c1, float t) => c0 + (c1 - c0) * t;

            int i000 = Idx(r0, g0, b0), i100 = Idx(r1, g0, b0);
            int i010 = Idx(r0, g1, b0), i110 = Idx(r1, g1, b0);
            int i001 = Idx(r0, g0, b1), i101 = Idx(r1, g0, b1);
            int i011 = Idx(r0, g1, b1), i111 = Idx(r1, g1, b1);

            outR = Lerp(Lerp(Lerp(Data[i000], Data[i100], dr), Lerp(Data[i010], Data[i110], dr), dg),
                        Lerp(Lerp(Data[i001], Data[i101], dr), Lerp(Data[i011], Data[i111], dr), dg), db);
            outG = Lerp(Lerp(Lerp(Data[i000 + 1], Data[i100 + 1], dr), Lerp(Data[i010 + 1], Data[i110 + 1], dr), dg),
                        Lerp(Lerp(Data[i001 + 1], Data[i101 + 1], dr), Lerp(Data[i011 + 1], Data[i111 + 1], dr), dg), db);
            outB = Lerp(Lerp(Lerp(Data[i000 + 2], Data[i100 + 2], dr), Lerp(Data[i010 + 2], Data[i110 + 2], dr), dg),
                        Lerp(Lerp(Data[i001 + 2], Data[i101 + 2], dr), Lerp(Data[i011 + 2], Data[i111 + 2], dr), dg), db);
        }
    }

    /// <summary>
    /// Real-time per-source Color Corrector (Lift/Gamma/Gain, Saturation, Temperature)
    /// and .cube 3D LUT processor using a pre-baked 32x32x32 YUV-to-YUV L2-cache table.
    /// </summary>
    internal static class ColorGradeEngine
    {
        public const string PgmMasterKey = "PGM (Master)";
        public static volatile bool PgmAfterDsk = true;

        private sealed class CompiledGrade
        {
            public ColorGradeConfig Config = new();
            // 32x32x32 YUV->YUV packed as (Y | U<<8 | V<<16)
            public uint[]? Table3D;
            // 32x32x32 RGB->RGB packed as (B | G<<8 | R<<16) for fast BGRA preview
            public uint[]? TableRgb3D;
        }

        private static readonly ConcurrentDictionary<string, CompiledGrade> _grades = new(StringComparer.OrdinalIgnoreCase);

        private static string NormalizeKey(string? sourceKey)
        {
            if (string.IsNullOrWhiteSpace(sourceKey)) return "";
            string k = sourceKey.Trim();
            if (string.Equals(k, "Local Media", StringComparison.OrdinalIgnoreCase) || string.Equals(k, "Local Video", StringComparison.OrdinalIgnoreCase)) return "Media";
            if (string.Equals(k, "YouTube Live", StringComparison.OrdinalIgnoreCase)) return "YouTube";
            if (string.Equals(k, "NDI Source", StringComparison.OrdinalIgnoreCase)) return "NDI";
            if (string.Equals(k, "SRT Input", StringComparison.OrdinalIgnoreCase)) return "SRT";
            if (string.Equals(k, "HTML / Web", StringComparison.OrdinalIgnoreCase)) return "HTML";
            if (string.Equals(k, "Spout2 Input", StringComparison.OrdinalIgnoreCase)) return "Spout2";
            if (string.Equals(k, "OMT Input", StringComparison.OrdinalIgnoreCase)) return "OMT";
            if (string.Equals(k, "Matte Color", StringComparison.OrdinalIgnoreCase)) return "Matte";
            return k;
        }

        public static ColorGradeConfig GetConfig(string sourceKey)
        {
            string key = NormalizeKey(sourceKey);
            if (string.IsNullOrEmpty(key)) return new ColorGradeConfig();
            return _grades.TryGetValue(key, out var g) ? g.Config.Clone() : new ColorGradeConfig();
        }

        public static bool IsAnyActiveFor(string? sourceKey)
        {
            string key = NormalizeKey(sourceKey);
            if (string.IsNullOrEmpty(key)) return false;
            return _grades.TryGetValue(key, out var g) && g.Config.Enabled && g.Table3D != null;
        }

        public static void SetConfig(string sourceKey, ColorGradeConfig cfg)
        {
            string key = NormalizeKey(sourceKey);
            if (string.IsNullOrEmpty(key) || cfg == null) return;
            var clone = cfg.Clone();
            uint[]? yuvTable = clone.Enabled ? BakeYuvTable32(clone) : null;
            uint[]? rgbTable = clone.Enabled ? BakeRgbTable32(clone) : null;
            _grades[key] = new CompiledGrade { Config = clone, Table3D = yuvTable, TableRgb3D = rgbTable };
        }

        public static Dictionary<string, ColorGradeConfig> ExportAll()
        {
            var dict = new Dictionary<string, ColorGradeConfig>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _grades)
            {
                dict[kv.Key] = kv.Value.Config.Clone();
            }
            return dict;
        }

        public static void LoadAll(Dictionary<string, ColorGradeConfig>? dict)
        {
            if (dict == null) return;
            foreach (var kv in dict)
            {
                if (kv.Value != null) SetConfig(kv.Key, kv.Value);
            }
        }

        private static uint[] BakeYuvTable32(ColorGradeConfig cfg)
        {
            CubeLut3D? lut = CubeLut3D.TryLoad(cfg.CubeLutPath);
            float lutMix = (float)Math.Clamp(cfg.CubeLutIntensity, 0.0, 1.0);
            float lift = (float)Math.Clamp(cfg.Lift, -0.5, 0.5);
            float gammaInv = (float)(1.0 / Math.Clamp(cfg.Gamma, 0.4, 2.2));
            float gain = (float)Math.Clamp(cfg.Gain, 0.4, 2.0);
            float sat = (float)Math.Clamp(cfg.Saturation, 0.0, 2.0);
            float temp = (float)Math.Clamp(cfg.Temperature, -1.0, 1.0);

            // Pre-bake 32x32x32 YUV->YUV table (32,768 entries = 128 KB)
            uint[] table = new uint[32 * 32 * 32];
            for (int yi = 0; yi < 32; yi++)
            {
                float yIn = ((yi * 8 + 4) - 16f) / 219f;
                for (int ui = 0; ui < 32; ui++)
                {
                    float uIn = ((ui * 8 + 4) - 128f) / 224f;
                    for (int vi = 0; vi < 32; vi++)
                    {
                        float vIn = ((vi * 8 + 4) - 128f) / 224f;

                        // BT.709 YUV -> RGB
                        float r = yIn + 1.5748f * vIn;
                        float g = yIn - 0.1873f * uIn - 0.4681f * vIn;
                        float b = yIn + 1.8556f * uIn;

                        // 1. Optional .cube 3D LUT first (Log -> Rec.709)
                        if (lut != null && lutMix > 0.001f)
                        {
                            lut.SampleTrilinear(r, g, b, out float lr, out float lg, out float lb);
                            r = r + (lr - r) * lutMix;
                            g = g + (lg - g) * lutMix;
                            b = b + (lb - b) * lutMix;
                        }

                        // 2. White Balance Temperature (warm/cool)
                        if (Math.Abs(temp) > 0.001f)
                        {
                            r *= (1.0f + temp * 0.18f);
                            b *= (1.0f - temp * 0.18f);
                        }

                        // 3. Lift / Gain / Gamma
                        r = Math.Clamp(r * gain + lift, 0f, 1f);
                        g = Math.Clamp(g * gain + lift, 0f, 1f);
                        b = Math.Clamp(b * gain + lift, 0f, 1f);

                        if (Math.Abs(gammaInv - 1.0f) > 0.002f)
                        {
                            r = MathF.Pow(r, gammaInv);
                            g = MathF.Pow(g, gammaInv);
                            b = MathF.Pow(b, gammaInv);
                        }

                        // 4. Saturation
                        if (Math.Abs(sat - 1.0f) > 0.002f)
                        {
                            float luma = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                            r = Math.Clamp(luma + (r - luma) * sat, 0f, 1f);
                            g = Math.Clamp(luma + (g - luma) * sat, 0f, 1f);
                            b = Math.Clamp(luma + (b - luma) * sat, 0f, 1f);
                        }

                        // RGB -> BT.709 UYVY
                        int yOut = Math.Clamp((int)Math.Round(16f + (0.2126f * r + 0.7152f * g + 0.0722f * b) * 219f), 16, 235);
                        int uOut = Math.Clamp((int)Math.Round(128f + (-0.1146f * r - 0.3854f * g + 0.5000f * b) * 224f), 16, 240);
                        int vOut = Math.Clamp((int)Math.Round(128f + (0.5000f * r - 0.4542f * g - 0.0458f * b) * 224f), 16, 240);

                        table[(yi << 10) | (ui << 5) | vi] = (uint)(yOut | (uOut << 8) | (vOut << 16));
                    }
                }
            }
            return table;
        }

        private static uint[] BakeRgbTable32(ColorGradeConfig cfg)
        {
            CubeLut3D? lut = CubeLut3D.TryLoad(cfg.CubeLutPath);
            float lutMix = (float)Math.Clamp(cfg.CubeLutIntensity, 0.0, 1.0);
            float lift = (float)Math.Clamp(cfg.Lift, -0.5, 0.5);
            float gammaInv = (float)(1.0 / Math.Clamp(cfg.Gamma, 0.4, 2.2));
            float gain = (float)Math.Clamp(cfg.Gain, 0.4, 2.0);
            float sat = (float)Math.Clamp(cfg.Saturation, 0.0, 2.0);
            float temp = (float)Math.Clamp(cfg.Temperature, -1.0, 1.0);

            uint[] table = new uint[32 * 32 * 32];
            for (int ri = 0; ri < 32; ri++)
            {
                float rIn = (ri * 8 + 4) / 255f;
                for (int gi = 0; gi < 32; gi++)
                {
                    float gIn = (gi * 8 + 4) / 255f;
                    for (int bi = 0; bi < 32; bi++)
                    {
                        float bIn = (bi * 8 + 4) / 255f;
                        float r = rIn, g = gIn, b = bIn;

                        if (lut != null && lutMix > 0.001f)
                        {
                            lut.SampleTrilinear(r, g, b, out float lr, out float lg, out float lb);
                            r = r + (lr - r) * lutMix;
                            g = g + (lg - g) * lutMix;
                            b = b + (lb - b) * lutMix;
                        }

                        if (Math.Abs(temp) > 0.001f)
                        {
                            r *= (1.0f + temp * 0.18f);
                            b *= (1.0f - temp * 0.18f);
                        }

                        r = Math.Clamp(r * gain + lift, 0f, 1f);
                        g = Math.Clamp(g * gain + lift, 0f, 1f);
                        b = Math.Clamp(b * gain + lift, 0f, 1f);

                        if (Math.Abs(gammaInv - 1.0f) > 0.002f)
                        {
                            r = MathF.Pow(r, gammaInv);
                            g = MathF.Pow(g, gammaInv);
                            b = MathF.Pow(b, gammaInv);
                        }

                        if (Math.Abs(sat - 1.0f) > 0.002f)
                        {
                            float luma = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                            r = Math.Clamp(luma + (r - luma) * sat, 0f, 1f);
                            g = Math.Clamp(luma + (g - luma) * sat, 0f, 1f);
                            b = Math.Clamp(luma + (b - luma) * sat, 0f, 1f);
                        }

                        int rOut = Math.Clamp((int)Math.Round(r * 255f), 0, 255);
                        int gOut = Math.Clamp((int)Math.Round(g * 255f), 0, 255);
                        int bOut = Math.Clamp((int)Math.Round(b * 255f), 0, 255);
                        table[(ri << 10) | (gi << 5) | bi] = (uint)(bOut | (gOut << 8) | (rOut << 16));
                    }
                }
            }
            return table;
        }

        public static byte[] ApplyToBgra480OrOriginal(string? sourceKey, byte[] bgra480)
        {
            if (bgra480 == null || bgra480.Length < 480 * 270 * 4 || !IsAnyActiveFor(sourceKey))
                return bgra480!;
            byte[] dst = new byte[480 * 270 * 4];
            ApplyToBgra480(sourceKey, bgra480, dst);
            return dst;
        }

        public static unsafe void ApplyToBgra480(string? sourceKey, byte[] srcBgra480, byte[] dstBgra480)
        {
            string key = NormalizeKey(sourceKey);
            if (string.IsNullOrEmpty(key) || srcBgra480 == null || dstBgra480 == null || srcBgra480.Length < 480 * 270 * 4 || dstBgra480.Length < 480 * 270 * 4)
                return;
            if (!_grades.TryGetValue(key, out var grade) || !grade.Config.Enabled || grade.TableRgb3D == null)
                return;

            uint[] table = grade.TableRgb3D;
            const int pixelCount = 480 * 270;
            fixed (byte* pSrc = srcBgra480)
            fixed (byte* pDst = dstBgra480)
            {
                for (int i = 0; i < pixelCount; i++)
                {
                    int off = i * 4;
                    int bi = pSrc[off] >> 3;
                    int gi = (pSrc[off + 1] >> 3) << 5;
                    int ri = (pSrc[off + 2] >> 3) << 10;
                    uint packed = table[ri | gi | bi];
                    pDst[off] = (byte)(packed & 0xFF);
                    pDst[off + 1] = (byte)((packed >> 8) & 0xFF);
                    pDst[off + 2] = (byte)((packed >> 16) & 0xFF);
                    pDst[off + 3] = pSrc[off + 3];
                }
            }
        }

        public static unsafe void ApplyToUyvy1080(string? sourceKey, byte* uyvyBuffer)
        {
            string key = NormalizeKey(sourceKey);
            if (uyvyBuffer == null || string.IsNullOrEmpty(key)) return;
            if (!_grades.TryGetValue(key, out var grade) || !grade.Config.Enabled || grade.Table3D == null)
                return;

            uint[] table = grade.Table3D;
            const int width = 1920;
            const int height = 1080;
            const int rowBytes = width * 2;

            Parallel.For(0, height, MainWindow.Parallel4, y =>
            {
                byte* row = uyvyBuffer + y * rowBytes;
                for (int x = 0; x < rowBytes; x += 4)
                {
                    int uIdx = (row[x + 0] >> 3) << 5;
                    int y0Idx = (row[x + 1] >> 3) << 10;
                    int vIdx = row[x + 2] >> 3;
                    int y1Idx = (row[x + 3] >> 3) << 10;

                    uint p0 = table[y0Idx | uIdx | vIdx];
                    uint p1 = table[y1Idx | uIdx | vIdx];

                    row[x + 1] = (byte)(p0 & 0xFF);
                    row[x + 3] = (byte)(p1 & 0xFF);
                    row[x + 0] = (byte)((((p0 >> 8) & 0xFF) + ((p1 >> 8) & 0xFF)) >> 1);
                    row[x + 2] = (byte)((((p0 >> 16) & 0xFF) + ((p1 >> 16) & 0xFF)) >> 1);
                }
            });
        }
    }
}

