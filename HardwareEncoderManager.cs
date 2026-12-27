using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Probes and manages hardware H.264 GPU encoders (NVIDIA NVENC, Intel QSV, AMD AMF)
    /// with automatic fallback to CPU libx264 across Recording, ISO, RTMP, SRT, UDP, HLS, and Replay.
    /// </summary>
    public static class HardwareEncoderManager
    {
        public static volatile string PreferredMode = "Auto"; // "Auto", "NVENC", "QSV", "AMF", "CPU"
        public static volatile bool ProbeCompleted = false;
        public static volatile bool HasNvenc = false;
        public static volatile bool HasQsv = false;
        public static volatile bool HasAmf = false;

        public static event Action? ProbeFinished;

        private static readonly object _probeLock = new();
        private static Task? _probeTask;

        public static string ResolveFfmpegPath()
        {
            string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
            return File.Exists(local) ? local : "ffmpeg.exe";
        }

        public static Task ProbeAsync()
        {
            lock (_probeLock)
            {
                if (_probeTask != null) return _probeTask;
                _probeTask = Task.Run(() =>
                {
                    string ffmpeg = ResolveFfmpegPath();
                    HasNvenc = TestEncoder(ffmpeg, "h264_nvenc");
                    HasQsv = TestEncoder(ffmpeg, "h264_qsv");
                    HasAmf = TestEncoder(ffmpeg, "h264_amf");
                    ProbeCompleted = true;

                    var found = new List<string>();
                    if (HasNvenc) found.Add("NVENC");
                    if (HasQsv) found.Add("QSV");
                    if (HasAmf) found.Add("AMF");
                    string detected = found.Count > 0 ? string.Join(", ", found) : "None (CPU libx264 only)";
                    MainWindow.Log($"[GPU Encoder] Probe complete. Available hardware encoders: {detected}. Active: {GetEffectiveEncoder()}.");
                    try { ProbeFinished?.Invoke(); } catch { }
                });
                return _probeTask;
            }
        }

        private static bool TestEncoder(string ffmpegPath, string encoderName)
        {
            try
            {
                using var proc = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = ffmpegPath,
                        Arguments = $"-hide_banner -loglevel error -f lavfi -i color=c=black:s=256x144:r=25 -frames:v 1 -c:v {encoderName} -pix_fmt yuv420p -f null -",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardError = true,
                        RedirectStandardOutput = true
                    }
                };
                if (!proc.Start()) return false;
                if (!proc.WaitForExit(3500))
                {
                    try { proc.Kill(); } catch { }
                    return false;
                }
                return proc.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }

        public static string GetEffectiveEncoder()
        {
            string mode = (PreferredMode ?? "Auto").Trim().ToUpperInvariant();
            if (mode == "CPU") return "CPU";

            if (mode == "NVENC") return HasNvenc ? "NVENC" : "CPU";
            if (mode == "QSV") return HasQsv ? "QSV" : "CPU";
            if (mode == "AMF") return HasAmf ? "AMF" : "CPU";

            // Auto: pick best available hardware encoder
            if (HasNvenc) return "NVENC";
            if (HasQsv) return "QSV";
            if (HasAmf) return "AMF";
            return "CPU";
        }

        public static string GetStatusBadgeText()
        {
            if (!ProbeCompleted && !string.Equals(PreferredMode, "CPU", StringComparison.OrdinalIgnoreCase))
                return "Probing GPU...";
            string eff = GetEffectiveEncoder();
            return eff == "CPU" ? "CPU (x264)" : $"● GPU: {eff}";
        }

        public static string BuildStreamingH264Args(int targetKbps, int bufKbps, int gop, bool highProfile = true, string cpuPreset = "superfast")
        {
            string prof = highProfile ? "high" : "main";
            string enc = GetEffectiveEncoder();
            return enc switch
            {
                "NVENC" =>
                    $"-c:v h264_nvenc -preset p4 -tune ll -rc cbr -profile:v {prof} -b:v {targetKbps}k -maxrate {targetKbps}k -bufsize {bufKbps}k -pix_fmt yuv420p -g {gop} ",
                "QSV" =>
                    $"-c:v h264_qsv -preset veryfast -profile:v {prof} -b:v {targetKbps}k -maxrate {targetKbps}k -bufsize {bufKbps}k -pix_fmt nv12 -g {gop} ",
                "AMF" =>
                    $"-c:v h264_amf -usage ultralowlatency -rc cbr -profile:v {prof} -b:v {targetKbps}k -maxrate {targetKbps}k -bufsize {bufKbps}k -pix_fmt yuv420p -g {gop} ",
                _ =>
                    $"-c:v libx264 -preset {cpuPreset} -tune zerolatency -profile:v {prof} -b:v {targetKbps}k -maxrate {targetKbps}k -bufsize {bufKbps}k -pix_fmt yuv420p -g {gop} -keyint_min {gop} -sc_threshold 0 "
            };
        }

        public static string BuildReplayH264Args(int fps)
        {
            string enc = GetEffectiveEncoder();
            return enc switch
            {
                "NVENC" => $"-an -c:v h264_nvenc -preset p2 -tune ll -rc vbr -cq 22 -g {fps} -pix_fmt yuv420p ",
                "QSV" => $"-an -c:v h264_qsv -preset veryfast -global_quality 22 -g {fps} -pix_fmt nv12 ",
                "AMF" => $"-an -c:v h264_amf -usage ultralowlatency -rc cqp -qp_i 22 -qp_p 22 -g {fps} -pix_fmt yuv420p ",
                _ => $"-an -c:v libx264 -preset ultrafast -tune zerolatency -crf 22 -g {fps} -keyint_min {fps} -sc_threshold 0 -pix_fmt yuv420p "
            };
        }

        private static readonly Regex CrfRegex = new(@"-crf\s+(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex PresetRegex = new(@"-preset\s+\S+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// Converts libx264 recording profile options to the active hardware GPU encoder (NVENC/QSV/AMF).
        /// Non-H.264 profiles (ProRes, XDCAM MPEG-2, DNxHD, HEVC) are returned unchanged.
        /// </summary>
        public static string AdaptRecordingOptions(string options)
        {
            if (string.IsNullOrWhiteSpace(options) ||
                !options.Contains("-c:v libx264", StringComparison.OrdinalIgnoreCase))
                return options;

            string enc = GetEffectiveEncoder();
            if (enc == "CPU") return options;

            string adapted = options;
            var crfMatch = CrfRegex.Match(adapted);
            string qVal = crfMatch.Success ? crfMatch.Groups[1].Value : "20";

            switch (enc)
            {
                case "NVENC":
                    adapted = adapted.Replace("-c:v libx264", "-c:v h264_nvenc", StringComparison.OrdinalIgnoreCase);
                    adapted = PresetRegex.Replace(adapted, "-preset p4");
                    if (crfMatch.Success)
                        adapted = CrfRegex.Replace(adapted, $"-rc vbr -cq {qVal}");
                    return adapted;

                case "QSV":
                    adapted = adapted.Replace("-c:v libx264", "-c:v h264_qsv", StringComparison.OrdinalIgnoreCase);
                    adapted = PresetRegex.Replace(adapted, "-preset veryfast");
                    if (crfMatch.Success)
                        adapted = CrfRegex.Replace(adapted, $"-global_quality {qVal}");
                    adapted = adapted.Replace("-pix_fmt yuv420p", "-pix_fmt nv12", StringComparison.OrdinalIgnoreCase);
                    return adapted;

                case "AMF":
                    adapted = adapted.Replace("-c:v libx264", "-c:v h264_amf", StringComparison.OrdinalIgnoreCase);
                    adapted = PresetRegex.Replace(adapted, "-quality balanced");
                    if (crfMatch.Success)
                        adapted = CrfRegex.Replace(adapted, $"-rc cqp -qp_i {qVal} -qp_p {qVal}");
                    return adapted;

                default:
                    return options;
            }
        }
    }
}

