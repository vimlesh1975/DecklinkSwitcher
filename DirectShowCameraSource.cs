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
    /// Captures any DirectShow virtual camera or video capture device (such as "OBS Virtual Camera")
    /// via FFmpeg dshow, outputting 1920x1080 UYVY frames for PGM/Composite/ChromaKey and 480x270 BGRA for preview.
    /// </summary>
    public class DirectShowCameraSource : IDisposable
    {
        private const int Width = 1920;
        private const int Height = 1080;
        private const int FrameBytes = Width * Height * 2;
        private static readonly Regex DeviceRegex = new(@"\[dshow @ [^\]]+\]\s+""([^""]+)""\s+\((video|audio,\s*video)\)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly object _lock = new object();
        private Process? _ffmpegProc;
        private CancellationTokenSource? _cts;
        private volatile bool _isStreaming;

        public bool IsStreaming => _isStreaming;
        public string CurrentDeviceName { get; private set; } = "";

        public event Action<byte[]>? OnUyvy1080Frame;
        public event Action<byte[]>? OnPreviewBufferUpdated;
        public event Action<string, bool>? OnStatusChanged;

        public static List<string> ListVideoDevices()
        {
            var results = new List<string>();
            try
            {
                string ffmpegPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
                if (!File.Exists(ffmpegPath)) ffmpegPath = "ffmpeg.exe";

                using var proc = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = ffmpegPath,
                        Arguments = "-hide_banner -list_devices true -f dshow -i dummy",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardError = true,
                        RedirectStandardOutput = true
                    }
                };
                proc.Start();
                string stderr = proc.StandardError.ReadToEnd();
                proc.WaitForExit(4000);

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (Match m in DeviceRegex.Matches(stderr))
                {
                    string name = m.Groups[1].Value.Trim();
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    // Exclude DeckLink Switcher's own Virtual Camera (prevents feedback loop) and Blackmagic WDM duplicates
                    if (name.IndexOf("DeckLink Switcher Virtual Camera", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (name.IndexOf("Blackmagic WDM", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (seen.Add(name))
                        results.Add(name);
                }
            }
            catch (Exception ex)
            {
                MainWindow.Log($"[VirtualCamInput] Device enumeration error: {ex.Message}");
            }
            return results;
        }

        public void Start(string deviceName)
        {
            if (string.IsNullOrWhiteSpace(deviceName)) return;
            Stop();

            lock (_lock)
            {
                CurrentDeviceName = deviceName;
                _cts = new CancellationTokenSource();
                var ct = _cts.Token;
                _isStreaming = true;
                OnStatusChanged?.Invoke("Connecting...", true);

                Task.Run(() => CaptureLoop(deviceName, ct), ct);
            }
        }

        private void CaptureLoop(string deviceName, CancellationToken ct)
        {
            string ffmpegPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
            if (!File.Exists(ffmpegPath)) ffmpegPath = "ffmpeg.exe";

            string escaped = deviceName.Replace("\"", "\\\"");
            string args =
                $"-hide_banner -loglevel warning -f dshow -rtbufsize 100M -i video=\"{escaped}\" " +
                $"-vf \"scale={Width}:{Height}:force_original_aspect_ratio=decrease,pad={Width}:{Height}:(ow-iw)/2:(oh-ih)/2\" " +
                $"-r 25 -f rawvideo -pix_fmt uyvy422 -";

            Process? proc = null;
            try
            {
                proc = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = ffmpegPath,
                        Arguments = args,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    }
                };
                proc.ErrorDataReceived += (_, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data))
                        MainWindow.Log($"[VirtualCamInput:{deviceName}] {e.Data}");
                };

                lock (_lock) { _ffmpegProc = proc; }
                proc.Start();
                proc.BeginErrorReadLine();

                var stream = proc.StandardOutput.BaseStream;
                byte[] frame = new byte[FrameBytes];
                byte[] previewBgra = new byte[480 * 270 * 4];
                bool gotFirstFrame = false;

                while (!ct.IsCancellationRequested)
                {
                    int read = 0;
                    while (read < FrameBytes)
                    {
                        int n = stream.Read(frame, read, FrameBytes - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    if (read < FrameBytes) break;

                    if (!gotFirstFrame)
                    {
                        gotFirstFrame = true;
                        OnStatusChanged?.Invoke($"LIVE ({deviceName})", true);
                    }

                    OnUyvy1080Frame?.Invoke(frame);
                    MainWindow.ConvertUyvy1080ToBgra480(frame, previewBgra);
                    byte[] prevCopy = new byte[previewBgra.Length];
                    Buffer.BlockCopy(previewBgra, 0, prevCopy, 0, prevCopy.Length);
                    OnPreviewBufferUpdated?.Invoke(prevCopy);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                MainWindow.Log($"[VirtualCamInput:{deviceName}] Error: {ex.Message}");
            }
            finally
            {
                try { if (proc != null && !proc.HasExited) proc.Kill(true); } catch { }
                try { proc?.Dispose(); } catch { }
                lock (_lock)
                {
                    if (_ffmpegProc == proc) _ffmpegProc = null;
                    _isStreaming = false;
                }
                OnStatusChanged?.Invoke("Offline", false);
            }
        }

        public void Stop()
        {
            CancellationTokenSource? cts;
            Process? proc;
            lock (_lock)
            {
                _isStreaming = false;
                cts = _cts;
                _cts = null;
                proc = _ffmpegProc;
                _ffmpegProc = null;
            }
            try { cts?.Cancel(); } catch { }
            try { if (proc != null && !proc.HasExited) proc.Kill(true); } catch { }
            try { proc?.Dispose(); } catch { }
            try { cts?.Dispose(); } catch { }
            OnStatusChanged?.Invoke("Offline", false);
        }

        public void Dispose()
        {
            Stop();
        }
    }
}

