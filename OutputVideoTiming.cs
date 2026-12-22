using System;
using System.Text.RegularExpressions;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Central timing & format specification derived from the selected Output Video Format
    /// (e.g. "1080i 50", "1080i 59.94", "1080p 25", "1080p 29.97", "1080p 50", "1080p 59.94", "1080p 60", "720p 50/59.94", "PAL", "NTSC").
    /// Ensures the main frame loop, DeckLink synthetic scheduling, NDI/OMT/VirtualCam, streams, and recording profiles
    /// stay 100% sample-accurate across both PAL (50 Hz) and NTSC (59.94/60 Hz) regions.
    /// </summary>
    public sealed class OutputVideoTiming
    {
        public string FormatName { get; }
        public int FpsNum { get; }
        public int FpsDen { get; }
        public double Fps => (double)FpsNum / FpsDen;
        public int RoundedFps => (int)Math.Round(Fps);
        public bool IsInterlaced { get; }
        public bool Is720p { get; }
        public bool IsSd { get; }
        public bool IsNtscFamily { get; }
        public string FfmpegRateArg { get; }

        // Exact 5-frame audio sample cadences at 48 kHz for fractional NTSC rates
        // 48000 * 1001 / 30000 = 1601.6 -> [1602, 1601, 1602, 1601, 1602] (sum = 8008 / 5)
        private static readonly uint[] Cadence2997 = { 1602, 1601, 1602, 1601, 1602 };
        // 48000 * 1001 / 60000 = 800.8  -> [801, 801, 800, 801, 801] (sum = 4004 / 5)
        private static readonly uint[] Cadence5994 = { 801, 801, 800, 801, 801 };

        private static volatile OutputVideoTiming _current = Parse("1080i 50");
        public static OutputVideoTiming Current => _current;

        private OutputVideoTiming(
            string formatName,
            int fpsNum,
            int fpsDen,
            bool isInterlaced,
            bool is720p,
            bool isSd,
            bool isNtscFamily,
            string ffmpegRateArg)
        {
            FormatName = formatName;
            FpsNum = fpsNum;
            FpsDen = fpsDen;
            IsInterlaced = isInterlaced;
            Is720p = is720p;
            IsSd = isSd;
            IsNtscFamily = isNtscFamily;
            FfmpegRateArg = ffmpegRateArg;
        }

        public static OutputVideoTiming SetFormat(string? formatName)
        {
            var parsed = Parse(formatName);
            _current = parsed;
            return parsed;
        }

        public static OutputVideoTiming Parse(string? formatName)
        {
            string fmt = (formatName ?? "1080i 50").Trim();
            return fmt switch
            {
                "1080i 59.94" => new OutputVideoTiming(fmt, 30000, 1001, isInterlaced: true,  is720p: false, isSd: false, isNtscFamily: true,  ffmpegRateArg: "30000/1001"),
                "1080p 25"    => new OutputVideoTiming(fmt, 25000, 1000, isInterlaced: false, is720p: false, isSd: false, isNtscFamily: false, ffmpegRateArg: "25"),
                "1080p 29.97" => new OutputVideoTiming(fmt, 30000, 1001, isInterlaced: false, is720p: false, isSd: false, isNtscFamily: true,  ffmpegRateArg: "30000/1001"),
                "1080p 30"    => new OutputVideoTiming(fmt, 30000, 1000, isInterlaced: false, is720p: false, isSd: false, isNtscFamily: true,  ffmpegRateArg: "30"),
                "1080p 50"    => new OutputVideoTiming(fmt, 50000, 1000, isInterlaced: false, is720p: false, isSd: false, isNtscFamily: false, ffmpegRateArg: "50"),
                "1080p 59.94" => new OutputVideoTiming(fmt, 60000, 1001, isInterlaced: false, is720p: false, isSd: false, isNtscFamily: true,  ffmpegRateArg: "60000/1001"),
                "1080p 60"    => new OutputVideoTiming(fmt, 60000, 1000, isInterlaced: false, is720p: false, isSd: false, isNtscFamily: true,  ffmpegRateArg: "60"),
                "720p 50"     => new OutputVideoTiming(fmt, 50000, 1000, isInterlaced: false, is720p: true,  isSd: false, isNtscFamily: false, ffmpegRateArg: "50"),
                "720p 59.94"  => new OutputVideoTiming(fmt, 60000, 1001, isInterlaced: false, is720p: true,  isSd: false, isNtscFamily: true,  ffmpegRateArg: "60000/1001"),
                "PAL"         => new OutputVideoTiming(fmt, 25000, 1000, isInterlaced: true,  is720p: false, isSd: true,  isNtscFamily: false, ffmpegRateArg: "25"),
                "NTSC"        => new OutputVideoTiming(fmt, 30000, 1001, isInterlaced: true,  is720p: false, isSd: true,  isNtscFamily: true,  ffmpegRateArg: "30000/1001"),
                _             => new OutputVideoTiming("1080i 50", 25000, 1000, isInterlaced: true, is720p: false, isSd: false, isNtscFamily: false, ffmpegRateArg: "25"),
            };
        }

        /// <summary>
        /// Returns the exact number of 48 kHz stereo audio samples for the given sequential frame index.
        /// At 25 fps returns 1920; at 50 fps returns 960; at 30 fps returns 1600; at 60 fps returns 800;
        /// at 29.97 / 59.94 uses the broadcast 5-frame cadence so audio never drifts.
        /// </summary>
        public uint GetAudioSamplesForFrame(long frameIndex)
        {
            if (FpsNum == 25000 && FpsDen == 1000) return 1920;
            if (FpsNum == 50000 && FpsDen == 1000) return 960;
            if (FpsNum == 30000 && FpsDen == 1000) return 1600;
            if (FpsNum == 60000 && FpsDen == 1000) return 800;
            int mod = (int)((frameIndex % 5 + 5) % 5);
            if (FpsNum == 30000 && FpsDen == 1001) return Cadence2997[mod];
            if (FpsNum == 60000 && FpsDen == 1001) return Cadence5994[mod];
            return (uint)Math.Max(160, Math.Round(48000.0 * FpsDen / FpsNum));
        }

        /// <summary>
        /// Adapts broadcast-strict FFmpeg recording profiles (XDCAM HD422, TS MPEG-2 50M, DNxHD, 4K MP4)
        /// for non-25fps output modes while leaving 1080i 50 / 1080p 25 profiles completely unchanged.
        /// </summary>
        public RecordingProfileDefinition AdaptRecordingProfile(RecordingProfileDefinition profile)
        {
            // Exact 25 fps PAL HD: preserve all existing battle-tested flags untouched
            if (FpsNum == 25000 && FpsDen == 1000 && !Is720p && !IsSd)
                return profile;

            string opts = profile.OutputOptions ?? "";
            string? vf = profile.VideoFilter;

            // 1) 4K MP4 profiles with hardcoded "-r 25" -> follow active output rate
            if (opts.Contains("-r 25", StringComparison.OrdinalIgnoreCase))
            {
                opts = Regex.Replace(opts, @"-r\s+25\b", $"-r {FfmpegRateArg}", RegexOptions.IgnoreCase);
            }

            // 2) XDCAM HD422 / Sony Compatible / TS MPEG-2 50M
            if (opts.Contains("-c:v mpeg2video", StringComparison.OrdinalIgnoreCase))
            {
                if (Is720p)
                {
                    // Progressive 720p50 / 720p59.94 XDCAM
                    opts = opts.Replace("-flags +ildct+ilme -top 1", "", StringComparison.OrdinalIgnoreCase);
                    opts = opts.Replace("-g 12", IsNtscFamily ? "-g 15" : "-g 12", StringComparison.OrdinalIgnoreCase);
                    opts = opts.Replace("-tag:v xd5c", IsNtscFamily ? "-tag:v xd54" : "-tag:v xd55", StringComparison.OrdinalIgnoreCase);
                    vf = AppendFilter(vf, "scale=1280:720");
                }
                else if (Fps >= 49.0)
                {
                    // 1080p50 -> interlace to broadcast 1080i50 (25 fps); 1080p59.94/60 -> 1080i59.94 (29.97 fps)
                    string targetRate = IsNtscFamily ? "30000/1001" : "25";
                    vf = AppendFilter(vf, "tinterlace=interleave_top,setfield=tff");
                    opts = $"-r {targetRate} " + opts;
                    if (IsNtscFamily)
                    {
                        opts = opts.Replace("-g 12", "-g 15", StringComparison.OrdinalIgnoreCase);
                        opts = opts.Replace("-tag:v xd5c", "-tag:v xd5b", StringComparison.OrdinalIgnoreCase);
                    }
                }
                else if (IsNtscFamily)
                {
                    // 1080i59.94 / 1080p29.97 / 1080p30 -> NTSC XDCAM 29.97i
                    opts = opts.Replace("-g 12", "-g 15", StringComparison.OrdinalIgnoreCase);
                    opts = opts.Replace("-tag:v xd5c", "-tag:v xd5b", StringComparison.OrdinalIgnoreCase);
                    if (FpsDen == 1000) opts = "-r 30000/1001 " + opts;
                }
            }
            // 3) Avid DNxHD -> NTSC bitrate mapping at 29.97/30, or DNxHR for 50p/59.94p/60p/720p/SD
            else if (opts.Contains("-c:v dnxhd", StringComparison.OrdinalIgnoreCase))
            {
                if (Fps >= 49.0 || Is720p || IsSd)
                {
                    bool is10Bit = opts.Contains("yuv422p10le", StringComparison.OrdinalIgnoreCase);
                    string dnxhrProfile =
                        opts.Contains("-b:v 36M", StringComparison.OrdinalIgnoreCase) ? "dnxhr_lb" :
                        opts.Contains("-b:v 120M", StringComparison.OrdinalIgnoreCase) ? "dnxhr_sq" :
                        is10Bit ? "dnxhr_hqx" : "dnxhr_hq";
                    opts = Regex.Replace(opts, @"-b:v\s+\d+M", $"-profile:v {dnxhrProfile}", RegexOptions.IgnoreCase);
                }
                else if (IsNtscFamily)
                {
                    opts = opts.Replace("-b:v 36M", "-b:v 45M", StringComparison.OrdinalIgnoreCase);
                    opts = opts.Replace("-b:v 120M", "-b:v 145M", StringComparison.OrdinalIgnoreCase);
                    opts = opts.Replace("-b:v 185M", "-b:v 220M", StringComparison.OrdinalIgnoreCase);
                }
            }

            return new RecordingProfileDefinition(
                profile.DisplayName,
                profile.ContainerExtension,
                opts.Trim(),
                vf,
                profile.FileNameSuffix,
                profile.UseDualMonoAudio);
        }

        private static string AppendFilter(string? existing, string extra)
        {
            if (string.IsNullOrWhiteSpace(existing)) return extra;
            return existing.Trim() + "," + extra;
        }
    }
}

