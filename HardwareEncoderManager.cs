using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Probes and manages hardware H.264 GPU encoders (NVIDIA NVENC, Intel QSV, AMD AMF)
    /// with concurrent NVENC session tracking and automatic per-stream fallback to CPU libx264
    /// across Recording, ISO, RTMP, SRT, UDP, HLS, and Replay.
    /// </summary>
    public static class HardwareEncoderManager
    {
        public static volatile string PreferredMode = "Auto"; // "Auto", "NVENC", "QSV", "AMF", "CPU"
        public static volatile bool ProbeCompleted = false;
        public static volatile bool HasNvenc = false;
        public static volatile bool HasQsv = false;
        public static volatile bool HasAmf = false;

        /// <summary>
        /// Tracks currently running hardware encoder sessions (especially NVIDIA GeForce NVENC limits).
        /// </summary>
        private static int _activeNvencSessions;
        private static int _activeQsvSessions;
        private static int _activeAmfSessions;
        private static int _activeCpuFallbackStreams;

        /// <summary>
        /// Optional soft cap learned dynamically when FFmpeg reports an NVENC session limit error
        /// while other NVENC sessions are active (0 = unknown / no limit hit yet).
        /// </summary>
        private static volatile int _detectedNvencSessionCap = 0;

        public static int ActiveNvencSessions => Volatile.Read(ref _activeNvencSessions);
        public static int ActiveCpuFallbackStreams => Volatile.Read(ref _activeCpuFallbackStreams);

        public static event Action? ProbeFinished;
        public static event Action? SessionsChanged;

        private static readonly object _probeLock = new();
        private static Task? _probeTask;

        public sealed class EncoderLease : IDisposable
        {
            public string Encoder { get; }
            public bool IsHardware => Encoder is "NVENC" or "QSV" or "AMF";
            public bool IsCpuFallback { get; }
            public string StreamName { get; }
            private int _disposed;

            internal EncoderLease(string encoder, bool isCpuFallback, string streamName)
            {
                Encoder = encoder;
                IsCpuFallback = isCpuFallback;
                StreamName = streamName;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                ReleaseLease(Encoder, IsCpuFallback);
            }
        }

        public static EncoderLease AcquireForStream(string streamName, bool forceCpuFallback = false)
        {
            string desired = forceCpuFallback ? "CPU" : GetEffectiveEncoder();
            bool isFallback = forceCpuFallback && !string.Equals(GetEffectiveEncoder(), "CPU", StringComparison.OrdinalIgnoreCase);

            // If we already hit an NVENC session limit at N active sessions, proactively fall back this new stream to CPU
            if (desired == "NVENC")
            {
                int cap = _detectedNvencSessionCap;
                int current = Volatile.Read(ref _activeNvencSessions);
                if (cap > 0 && current >= cap)
                {
                    MainWindow.Log($"[GPU Encoder] [{streamName}] Active NVENC sessions ({current}) reached detected GPU session limit ({cap}) — using CPU libx264 for this stream.");
                    desired = "CPU";
                    isFallback = true;
                }
            }

            if (desired == "NVENC") Interlocked.Increment(ref _activeNvencSessions);
            else if (desired == "QSV") Interlocked.Increment(ref _activeQsvSessions);
            else if (desired == "AMF") Interlocked.Increment(ref _activeAmfSessions);
            if (isFallback) Interlocked.Increment(ref _activeCpuFallbackStreams);

            NotifySessionsChanged();
            return new EncoderLease(desired, isFallback, streamName);
        }

        private static void ReleaseLease(string encoder, bool isCpuFallback)
        {
            if (encoder == "NVENC")
            {
                int v = Interlocked.Decrement(ref _activeNvencSessions);
                if (v < 0) Interlocked.Exchange(ref _activeNvencSessions, 0);
            }
            else if (encoder == "QSV")
            {
                int v = Interlocked.Decrement(ref _activeQsvSessions);
                if (v < 0) Interlocked.Exchange(ref _activeQsvSessions, 0);
            }
            else if (encoder == "AMF")
            {
                int v = Interlocked.Decrement(ref _activeAmfSessions);
                if (v < 0) Interlocked.Exchange(ref _activeAmfSessions, 0);
            }
            if (isCpuFallback)
            {
                int v = Interlocked.Decrement(ref _activeCpuFallbackStreams);
                if (v < 0) Interlocked.Exchange(ref _activeCpuFallbackStreams, 0);
            }
            NotifySessionsChanged();
        }

        /// <summary>
        /// Called when a stream using a hardware encoder fails at startup (e.g., NVENC session limit exceeded).
        /// Records the learned session cap if other NVENC sessions are currently active.
        /// </summary>
        public static void NotifyHardwareEncoderFailure(string streamName, string encoder, string reason)
        {
            if (string.Equals(encoder, "NVENC", StringComparison.OrdinalIgnoreCase))
            {
                // Other active sessions (excluding the failing one) represent the real GPU session ceiling
                int otherActive = Math.Max(0, Volatile.Read(ref _activeNvencSessions) - 1);
                if (otherActive > 0)
                {
                    int prevCap = _detectedNvencSessionCap;
                    if (prevCap == 0 || otherActive < prevCap)
                    {
                        _detectedNvencSessionCap = otherActive;
                        MainWindow.Log($"[GPU Encoder] Learned NVENC concurrent session limit = {otherActive} after '{streamName}' failed ({reason}).");
                    }
                }
            }
            MainWindow.Log($"[GPU Encoder] [{streamName}] {encoder} init/session failure ({reason}) — falling back to CPU libx264 for this stream.");
        }

        /// <summary>
        /// Detects FFmpeg stderr lines indicating NVENC/QSV/AMF session limits or hardware encoder initialization failure.
        /// </summary>
        public static bool IsHardwareEncoderErrorLine(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return false;
            return line.Contains("OpenEncodeSessionEx failed", StringComparison.OrdinalIgnoreCase)
                || line.Contains("incompatible client key", StringComparison.OrdinalIgnoreCase)
                || line.Contains("No NVENC capable devices", StringComparison.OrdinalIgnoreCase)
                || line.Contains("Cannot load nvcuda", StringComparison.OrdinalIgnoreCase)
                || line.Contains("h264_nvenc", StringComparison.OrdinalIgnoreCase) && (line.Contains("failed", StringComparison.OrdinalIgnoreCase) || line.Contains("error", StringComparison.OrdinalIgnoreCase) || line.Contains("out of memory", StringComparison.OrdinalIgnoreCase))
                || line.Contains("nvenc", StringComparison.OrdinalIgnoreCase) && (line.Contains("out of memory", StringComparison.OrdinalIgnoreCase) || line.Contains("session", StringComparison.OrdinalIgnoreCase) || line.Contains("cannot", StringComparison.OrdinalIgnoreCase))
                || line.Contains("h264_qsv", StringComparison.OrdinalIgnoreCase) && (line.Contains("failed", StringComparison.OrdinalIgnoreCase) || line.Contains("error", StringComparison.OrdinalIgnoreCase))
                || line.Contains("h264_amf", StringComparison.OrdinalIgnoreCase) && (line.Contains("failed", StringComparison.OrdinalIgnoreCase) || line.Contains("error", StringComparison.OrdinalIgnoreCase))
                || line.Contains("Error initializing output stream", StringComparison.OrdinalIgnoreCase);
        }

        private static void NotifySessionsChanged()
        {
            try { SessionsChanged?.Invoke(); } catch { }
        }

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
            if (eff == "CPU") return "CPU (x264)";
            int nv = ActiveNvencSessions;
            int fb = ActiveCpuFallbackStreams;
            if (eff == "NVENC" && (nv > 0 || fb > 0))
            {
                return fb > 0
                    ? $"● GPU: NVENC ({nv}) + {fb} CPU"
                    : $"● GPU: NVENC ({nv} active)";
            }
            return $"● GPU: {eff}";
        }

        public static string BuildStreamingH264Args(int targetKbps, int bufKbps, int gop, bool highProfile = true, string cpuPreset = "superfast", string? encoderOverride = null)
        {
            string prof = highProfile ? "high" : "main";
            string enc = encoderOverride ?? GetEffectiveEncoder();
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

        public static string BuildReplayH264Args(int fps, string? encoderOverride = null)
        {
            string enc = encoderOverride ?? GetEffectiveEncoder();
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
        public static string AdaptRecordingOptions(string options, string? encoderOverride = null)
        {
            if (string.IsNullOrWhiteSpace(options) ||
                !options.Contains("-c:v libx264", StringComparison.OrdinalIgnoreCase))
                return options;

            string enc = encoderOverride ?? GetEffectiveEncoder();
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
