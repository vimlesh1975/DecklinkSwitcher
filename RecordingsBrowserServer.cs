using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MediaInfo;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Embedded LAN Web Browser for recorded PGM and ISO files (default port 25200),
    /// modeled after FfmpegRecorder's RecordingWebServer: live recording status,
    /// search/filter/sort, cached FFmpeg thumbnails, MediaInfo inspection, downloads,
    /// HTTP Range streaming for MP4/MOV/WebM, and on-the-fly fragmented-MP4 streaming for MXF/TS.
    /// </summary>
    public sealed class RecordingsBrowserServer : IDisposable
    {
        private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".mxf", ".ts", ".mov", ".mkv", ".avi", ".flv", ".webm", ".mpg", ".mpeg"
        };

        private sealed class CachedMediaMeta
        {
            public long SizeBytes { get; init; }
            public DateTime ModifiedUtc { get; init; }
            public double DurationSeconds { get; init; }
            public string Container { get; init; } = "";
            public string VideoCodec { get; init; } = "";
            public int Width { get; init; }
            public int Height { get; init; }
            public string FrameRate { get; init; } = "";
            public int AudioTrackCount { get; init; }
            public string AudioCodec { get; init; } = "";
        }

        private sealed class RecordedFileEntry
        {
            public string Id { get; init; } = "";
            public string FileName { get; init; } = "";
            public string FilePath { get; init; } = "";
            public string Kind { get; init; } = "PGM"; // "PGM" or "ISO"
            public string SourceName { get; init; } = "PGM";
            public string ProfileName { get; init; } = "-";
            public string FolderName { get; init; } = "";
            public string Extension { get; init; } = "";
            public long SizeBytes { get; init; }
            public string SizeText { get; init; } = "";
            public DateTime ModifiedUtc { get; init; }
            public string ModifiedLocal { get; init; } = "";
            public double DurationSeconds { get; init; }
            public string Container { get; init; } = "";
            public string VideoCodec { get; init; } = "";
            public int Width { get; init; }
            public int Height { get; init; }
            public string FrameRate { get; init; } = "";
            public int AudioTrackCount { get; init; }
            public string AudioCodec { get; init; } = "";
        }

        private readonly Func<List<(string Dir, string DefaultKind)>> _getDirectories;
        private readonly Func<object> _getLiveStatus;
        private readonly string _thumbCacheDir;
        private readonly SemaphoreSlim _thumbSem = new(2, 2);
        private readonly ConcurrentDictionary<string, RecordedFileEntry> _fileMap = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, CachedMediaMeta> _metaCache = new(StringComparer.OrdinalIgnoreCase);

        private TcpListener? _listener;
        private CancellationTokenSource? _cts;

        public int Port { get; private set; } = 25200;
        public bool IsRunning { get; private set; }
        public Action<string>? OnLog;

        public RecordingsBrowserServer(
            Func<List<(string Dir, string DefaultKind)>> getDirectories,
            Func<object> getLiveStatus,
            int port = 25200)
        {
            _getDirectories = getDirectories;
            _getLiveStatus = getLiveStatus;
            Port = port > 0 ? port : 25200;
            _thumbCacheDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "DecklinkSwitcher",
                "thumbnails");
        }

        public string LocalUrl => $"http://localhost:{Port}/";

        public string GetLanUrl()
        {
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                            return $"http://{ua.Address}:{Port}/";
                    }
                }
            }
            catch { }
            return LocalUrl;
        }

        public bool Start()
        {
            if (IsRunning) return true;
            try
            {
                _cts = new CancellationTokenSource();
                _listener = new TcpListener(IPAddress.Any, Port);
                _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _listener.Start();
                IsRunning = true;
                Task.Run(() => AcceptLoopAsync(_cts.Token), _cts.Token);
                OnLog?.Invoke($"[RecordingsBrowser] Started on {GetLanUrl()} (local: {LocalUrl})");
                return true;
            }
            catch (Exception ex)
            {
                OnLog?.Invoke($"[RecordingsBrowser] Failed to start on port {Port}: {ex.Message}");
                Stop();
                return false;
            }
        }

        public void Stop()
        {
            IsRunning = false;
            try { _cts?.Cancel(); } catch { }
            try { _listener?.Stop(); } catch { }
            _listener = null;
        }

        public void Dispose() => Stop();

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _listener != null)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                    _ = Task.Run(() => HandleClientAsync(client, ct), ct);
                }
                catch { break; }
            }
        }

        private List<RecordedFileEntry> ScanFiles()
        {
            var list = new List<RecordedFileEntry>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var dirs = _getDirectories();
            foreach (var (dir, defaultKind) in dirs)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                try
                {
                    foreach (var fp in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
                    {
                        if (!seenPaths.Add(fp)) continue;
                        string ext = Path.GetExtension(fp);
                        if (!VideoExtensions.Contains(ext)) continue;

                        FileInfo fi;
                        try { fi = new FileInfo(fp); } catch { continue; }
                        if (!fi.Exists || fi.Length <= 0) continue;

                        string fileName = fi.Name;
                        bool isIso = fileName.StartsWith("ISO_", StringComparison.OrdinalIgnoreCase);
                        string kind = isIso ? "ISO" : defaultKind;
                        string sourceName = kind;
                        string profileName = ext.TrimStart('.').ToUpperInvariant();

                        // Extract friendly source/profile from DecklinkSwitcher naming conventions
                        string stem = Path.GetFileNameWithoutExtension(fileName);
                        if (isIso)
                        {
                            // e.g. ISO_YouTube_XDCAM_HD422_21122026_102344 -> source "ISO YouTube", profile "XDCAM HD422"
                            var m = Regex.Match(stem, @"^ISO_([^_]+)(?:_(.+?))?(?:_\d{8}_\d{6})?$", RegexOptions.IgnoreCase);
                            if (m.Success)
                            {
                                sourceName = $"ISO · {m.Groups[1].Value}";
                                if (m.Groups[2].Success && !string.IsNullOrWhiteSpace(m.Groups[2].Value))
                                    profileName = m.Groups[2].Value.Replace('_', ' ');
                            }
                        }
                        else
                        {
                            // e.g. MP4_Low_21122026_102356 -> profile "MP4 Low"
                            var m = Regex.Match(stem, @"^(.+?)_\d{8}_\d{6}$");
                            if (m.Success && !string.IsNullOrWhiteSpace(m.Groups[1].Value))
                                profileName = m.Groups[1].Value.Replace('_', ' ');
                        }

                        var meta = GetOrReadMediaMeta(fp, fi.Length, fi.LastWriteTimeUtc);
                        string id = ComputeFileId(fp);
                        var entry = new RecordedFileEntry
                        {
                            Id = id,
                            FileName = fileName,
                            FilePath = fp,
                            Kind = kind,
                            SourceName = sourceName,
                            ProfileName = profileName,
                            FolderName = fi.Directory?.Name ?? "",
                            Extension = ext.TrimStart('.').ToUpperInvariant(),
                            SizeBytes = fi.Length,
                            SizeText = FormatSize(fi.Length),
                            ModifiedUtc = fi.LastWriteTimeUtc,
                            ModifiedLocal = fi.LastWriteTime.ToString("dd-MMM-yyyy HH:mm:ss", CultureInfo.InvariantCulture),
                            DurationSeconds = meta.DurationSeconds,
                            Container = meta.Container,
                            VideoCodec = meta.VideoCodec,
                            Width = meta.Width,
                            Height = meta.Height,
                            FrameRate = meta.FrameRate,
                            AudioTrackCount = meta.AudioTrackCount,
                            AudioCodec = meta.AudioCodec
                        };
                        _fileMap[id] = entry;
                        list.Add(entry);
                    }
                }
                catch { }
            }

            return list;
        }

        private CachedMediaMeta GetOrReadMediaMeta(string filePath, long sizeBytes, DateTime modifiedUtc)
        {
            if (_metaCache.TryGetValue(filePath, out var cached)
                && cached.SizeBytes == sizeBytes
                && cached.ModifiedUtc == modifiedUtc)
            {
                return cached;
            }

            double durationSec = 0;
            string container = "";
            string videoCodec = "";
            int width = 0;
            int height = 0;
            string frameRate = "";
            string audioCodec = "";
            var audioSections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                var media = new MediaInfoWrapper(filePath, null);
                if (media.Duration > 0)
                    durationSec = media.Duration / 1000.0;

                string text = media.Text ?? "";
                if (!string.IsNullOrWhiteSpace(text))
                {
                    string section = "General";
                    foreach (var rawLine in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
                    {
                        var line = rawLine.TrimEnd();
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        int sep = line.IndexOf(" : ", StringComparison.Ordinal);
                        if (sep < 0)
                        {
                            section = line.Trim();
                            continue;
                        }
                        string prop = line.Substring(0, sep).Trim();
                        string val = line.Substring(sep + 3).Trim();
                        if (string.IsNullOrWhiteSpace(val)) continue;

                        if (section.Equals("General", StringComparison.OrdinalIgnoreCase))
                        {
                            if (prop.Equals("Format", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(container))
                                container = val;
                            else if (prop.Equals("Duration", StringComparison.OrdinalIgnoreCase) && durationSec <= 0)
                                durationSec = ParseDurationSeconds(val);
                        }
                        else if (section.StartsWith("Video", StringComparison.OrdinalIgnoreCase))
                        {
                            if (prop.Equals("Format", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(videoCodec))
                                videoCodec = val;
                            else if (prop.Equals("Width", StringComparison.OrdinalIgnoreCase) && width <= 0)
                                width = ParseDigits(val);
                            else if (prop.Equals("Height", StringComparison.OrdinalIgnoreCase) && height <= 0)
                                height = ParseDigits(val);
                            else if (prop.Equals("Frame rate", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(frameRate))
                                frameRate = val;
                            else if (prop.Equals("Duration", StringComparison.OrdinalIgnoreCase) && durationSec <= 0)
                                durationSec = ParseDurationSeconds(val);
                        }
                        else if (section.StartsWith("Audio", StringComparison.OrdinalIgnoreCase))
                        {
                            audioSections.Add(section);
                            if (prop.Equals("Format", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(audioCodec))
                                audioCodec = val;
                        }
                    }
                }
            }
            catch { }

            var meta = new CachedMediaMeta
            {
                SizeBytes = sizeBytes,
                ModifiedUtc = modifiedUtc,
                DurationSeconds = durationSec,
                Container = container,
                VideoCodec = videoCodec,
                Width = width,
                Height = height,
                FrameRate = frameRate,
                AudioTrackCount = audioSections.Count,
                AudioCodec = audioCodec
            };
            _metaCache[filePath] = meta;
            return meta;
        }

        private static int ParseDigits(string value)
        {
            string digits = new string(value.Where(char.IsDigit).ToArray());
            return int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0;
        }

        private static double ParseDurationSeconds(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return 0;
            double total = 0;
            var mh = Regex.Match(value, @"(\d+)\s*h", RegexOptions.IgnoreCase);
            var mm = Regex.Match(value, @"(\d+)\s*min", RegexOptions.IgnoreCase);
            var ms = Regex.Match(value, @"(\d+)\s*s(?!\w)", RegexOptions.IgnoreCase);
            var mms = Regex.Match(value, @"(\d+)\s*ms", RegexOptions.IgnoreCase);
            if (mh.Success) total += int.Parse(mh.Groups[1].Value, CultureInfo.InvariantCulture) * 3600.0;
            if (mm.Success) total += int.Parse(mm.Groups[1].Value, CultureInfo.InvariantCulture) * 60.0;
            if (ms.Success) total += int.Parse(ms.Groups[1].Value, CultureInfo.InvariantCulture);
            if (mms.Success) total += int.Parse(mms.Groups[1].Value, CultureInfo.InvariantCulture) / 1000.0;
            if (total > 0) return total;
            return TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var ts) ? ts.TotalSeconds : 0;
        }

        private static string ComputeFileId(string path)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant()));
            return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
        }

        private static string FormatSize(long bytes)
        {
            if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024 * 1024):0.00} GB";
            if (bytes >= 1024L * 1024) return $"{bytes / (1024.0 * 1024):0.1} MB";
            if (bytes >= 1024L) return $"{bytes / 1024.0:0.0} KB";
            return $"{bytes} B";
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
        {
            try
            {
                using (client)
                {
                    client.NoDelay = true;
                    using var stream = client.GetStream();
                    stream.ReadTimeout = 10000;
                    stream.WriteTimeout = 30000;

                    using var reader = new StreamReader(stream, Encoding.Latin1, false, 4096, leaveOpen: true);
                    string? requestLine = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(requestLine)) return;

                    string? rangeHeader = null;
                    string? hdr;
                    while (!string.IsNullOrEmpty(hdr = await reader.ReadLineAsync(ct).ConfigureAwait(false)))
                    {
                        if (hdr.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))
                            rangeHeader = hdr.Substring(6).Trim();
                    }

                    string[] parts = requestLine.Split(' ');
                    if (parts.Length < 2) return;
                    string method = parts[0].ToUpperInvariant();
                    string rawTarget = parts[1];
                    int qIdx = rawTarget.IndexOf('?');
                    string path = qIdx >= 0 ? rawTarget.Substring(0, qIdx) : rawTarget;
                    string query = qIdx >= 0 ? rawTarget.Substring(qIdx + 1) : "";

                    if (path == "/" || path == "/index.html")
                    {
                        await SendBytesAsync(stream, "200 OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(BuildWebUiHtml()), method == "HEAD", ct);
                        return;
                    }

                    if (path == "/api/status")
                    {
                        var payload = new { channels = _getLiveStatus(), lanUrl = GetLanUrl(), serverTime = DateTime.Now.ToString("HH:mm:ss") };
                        string json = JsonSerializer.Serialize(payload);
                        await SendBytesAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json), method == "HEAD", ct);
                        return;
                    }

                    if (path == "/api/files")
                    {
                        var files = ScanFiles();
                        string search = ParseQuery(query, "search");
                        string source = ParseQuery(query, "source");
                        string profile = ParseQuery(query, "profile");
                        string fromStr = ParseQuery(query, "from");
                        string toStr = ParseQuery(query, "to");
                        string sort = ParseQuery(query, "sort");
                        string dir = ParseQuery(query, "dir");
                        int limit = int.TryParse(ParseQuery(query, "limit"), out int l) && l > 0 ? Math.Clamp(l, 1, 200) : 50;
                        int offset = int.TryParse(ParseQuery(query, "offset"), out int o) && o >= 0 ? o : 0;

                        var allSources = files.Select(f => f.SourceName).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s).ToList();
                        var allProfiles = files.Select(f => f.ProfileName).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s).ToList();

                        IEnumerable<RecordedFileEntry> q = files;
                        if (!string.IsNullOrWhiteSpace(source))
                            q = q.Where(f => string.Equals(f.SourceName, source, StringComparison.OrdinalIgnoreCase));
                        if (!string.IsNullOrWhiteSpace(profile))
                            q = q.Where(f => string.Equals(f.ProfileName, profile, StringComparison.OrdinalIgnoreCase));
                        if (!string.IsNullOrWhiteSpace(search))
                            q = q.Where(f => f.FileName.Contains(search, StringComparison.OrdinalIgnoreCase)
                                          || f.SourceName.Contains(search, StringComparison.OrdinalIgnoreCase)
                                          || f.ProfileName.Contains(search, StringComparison.OrdinalIgnoreCase)
                                          || f.VideoCodec.Contains(search, StringComparison.OrdinalIgnoreCase)
                                          || f.AudioCodec.Contains(search, StringComparison.OrdinalIgnoreCase));
                        if (DateTime.TryParse(fromStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var fromDt))
                            q = q.Where(f => f.ModifiedUtc >= fromDt.ToUniversalTime());
                        if (DateTime.TryParse(toStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var toDt))
                            q = q.Where(f => f.ModifiedUtc <= toDt.Date.AddDays(1).AddTicks(-1).ToUniversalTime());

                        bool asc = string.Equals(dir, "asc", StringComparison.OrdinalIgnoreCase);
                        q = sort switch
                        {
                            "filename" => asc ? q.OrderBy(f => f.FileName, StringComparer.OrdinalIgnoreCase) : q.OrderByDescending(f => f.FileName, StringComparer.OrdinalIgnoreCase),
                            "size" => asc ? q.OrderBy(f => f.SizeBytes) : q.OrderByDescending(f => f.SizeBytes),
                            "duration" => asc ? q.OrderBy(f => f.DurationSeconds) : q.OrderByDescending(f => f.DurationSeconds),
                            _ => asc ? q.OrderBy(f => f.ModifiedUtc) : q.OrderByDescending(f => f.ModifiedUtc)
                        };

                        var filtered = q.ToList();
                        var pageItems = filtered.Skip(offset).Take(limit).ToList();
                        string json = JsonSerializer.Serialize(new
                        {
                            totalCount = filtered.Count,
                            sources = allSources,
                            profiles = allProfiles,
                            items = pageItems
                        });
                        await SendBytesAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json), method == "HEAD", ct);
                        return;
                    }

                    // Routes: /api/files/{id}/thumbnail | mediainfo | download | stream
                    if (path.StartsWith("/api/files/", StringComparison.OrdinalIgnoreCase))
                    {
                        var segs = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
                        if (segs.Length == 4)
                        {
                            string id = segs[2];
                            string action = segs[3].ToLowerInvariant();
                            if (!_fileMap.TryGetValue(id, out var entry) || !File.Exists(entry.FilePath))
                            {
                                ScanFiles();
                                if (!_fileMap.TryGetValue(id, out entry) || !File.Exists(entry.FilePath))
                                {
                                    await SendBytesAsync(stream, "404 Not Found", "text/plain", Encoding.ASCII.GetBytes("File not found"), false, ct);
                                    return;
                                }
                            }

                            if (action == "thumbnail")
                            {
                                await ServeThumbnailAsync(stream, entry, ct);
                                return;
                            }
                            if (action == "mediainfo")
                            {
                                string infoJson = await ReadMediaInfoJsonAsync(entry, ct);
                                await SendBytesAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(infoJson), false, ct);
                                return;
                            }
                            if (action == "download")
                            {
                                await ServeFileRangeAsync(stream, entry.FilePath, GetMimeType(entry.FilePath), rangeHeader, attachmentName: entry.FileName, headOnly: method == "HEAD", ct);
                                return;
                            }
                            if (action == "stream")
                            {
                                string ext = Path.GetExtension(entry.FilePath).ToLowerInvariant();
                                if (ext is ".mp4" or ".webm" or ".mov")
                                {
                                    await ServeFileRangeAsync(stream, entry.FilePath, GetMimeType(entry.FilePath), rangeHeader, attachmentName: null, headOnly: method == "HEAD", ct);
                                }
                                else
                                {
                                    double startSec = double.TryParse(ParseQuery(query, "start"), NumberStyles.Float, CultureInfo.InvariantCulture, out double st) && st > 0 ? st : 0;
                                    await StreamTranscodedMp4Async(stream, entry.FilePath, startSec, ct);
                                }
                                return;
                            }
                        }
                    }

                    await SendBytesAsync(stream, "404 Not Found", "text/plain", Encoding.ASCII.GetBytes("Not Found"), false, ct);
                }
            }
            catch { }
        }

        private async Task ServeThumbnailAsync(NetworkStream stream, RecordedFileEntry entry, CancellationToken ct)
        {
            Directory.CreateDirectory(_thumbCacheDir);
            string cachePath = Path.Combine(_thumbCacheDir, $"{entry.Id}.jpg");

            bool cacheValid = false;
            try
            {
                if (File.Exists(cachePath))
                {
                    var ci = new FileInfo(cachePath);
                    if (ci.Length > 0 && ci.LastWriteTimeUtc >= entry.ModifiedUtc) cacheValid = true;
                }
            }
            catch { }

            if (!cacheValid)
            {
                string ffmpegPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
                if (File.Exists(ffmpegPath))
                {
                    bool acquired = await _thumbSem.WaitAsync(TimeSpan.FromSeconds(12), ct);
                    if (acquired)
                    {
                        try
                        {
                            if (!File.Exists(cachePath) || new FileInfo(cachePath).LastWriteTimeUtc < entry.ModifiedUtc)
                            {
                                string args = $"-hide_banner -loglevel error -y -ss 2.0 -i \"{entry.FilePath}\" -frames:v 1 -vf \"scale=320:-2\" -q:v 5 \"{cachePath}\"";
                                await RunProcessShortAsync(ffmpegPath, args, 10000, ct);
                                if (!File.Exists(cachePath) || new FileInfo(cachePath).Length == 0)
                                {
                                    args = $"-hide_banner -loglevel error -y -i \"{entry.FilePath}\" -frames:v 1 -vf \"scale=320:-2\" -q:v 5 \"{cachePath}\"";
                                    await RunProcessShortAsync(ffmpegPath, args, 10000, ct);
                                }
                            }
                        }
                        finally { _thumbSem.Release(); }
                    }
                }
            }

            if (File.Exists(cachePath) && new FileInfo(cachePath).Length > 0)
            {
                byte[] jpg = await File.ReadAllBytesAsync(cachePath, ct);
                await SendBytesAsync(stream, "200 OK", "image/jpeg", jpg, false, ct, "Cache-Control: public, max-age=3600\r\n");
            }
            else
            {
                await SendBytesAsync(stream, "404 Not Found", "text/plain", Array.Empty<byte>(), false, ct);
            }
        }

        private static async Task<string> ReadMediaInfoJsonAsync(RecordedFileEntry entry, CancellationToken ct)
        {
            var rows = new List<object>();
            string rawText = "";

            try
            {
                var fi = new FileInfo(entry.FilePath);
                rows.Add(new { section = "File", property = "Name", value = fi.Name });
                rows.Add(new { section = "File", property = "Folder", value = fi.DirectoryName ?? "" });
                rows.Add(new { section = "File", property = "Source", value = entry.Kind });
                rows.Add(new { section = "File", property = "Size", value = $"{entry.SizeText} ({fi.Length:N0} bytes)" });
                rows.Add(new { section = "File", property = "Modified", value = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) });

                await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    var media = new MediaInfoWrapper(entry.FilePath, null);
                    rawText = media.Text ?? "";

                    if (!string.IsNullOrWhiteSpace(rawText))
                    {
                        string section = "General";
                        var lines = rawText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                        foreach (var rawLine in lines)
                        {
                            var line = rawLine.TrimEnd();
                            if (string.IsNullOrWhiteSpace(line)) continue;

                            int sepIdx = line.IndexOf(" : ", StringComparison.Ordinal);
                            if (sepIdx < 0)
                            {
                                section = line.Trim();
                                continue;
                            }

                            string prop = line.Substring(0, sepIdx).Trim();
                            string val = line.Substring(sepIdx + 3).Trim();
                            if (prop.Length == 0 && val.Length == 0) continue;
                            rows.Add(new { section, property = prop, value = val });
                        }
                    }
                    else if (!media.Success)
                    {
                        rows.Add(new { section = "MediaInfo", property = "Error", value = "MediaInfo could not read this file." });
                    }
                }, ct);
            }
            catch (Exception ex)
            {
                rows.Add(new { section = "MediaInfo", property = "Error", value = ex.Message });
            }

            return JsonSerializer.Serialize(new
            {
                fileName = entry.FileName,
                rawText,
                rows
            });
        }

        private static async Task ServeFileRangeAsync(NetworkStream stream, string filePath, string contentType, string? rangeHeader, string? attachmentName, bool headOnly, CancellationToken ct)
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, useAsync: true);
            long totalLen = fs.Length;
            long start = 0;
            long end = totalLen - 1;
            bool isPartial = false;

            if (!string.IsNullOrWhiteSpace(rangeHeader) && rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            {
                string spec = rangeHeader.Substring(6).Split(',')[0].Trim();
                var dash = spec.Split('-');
                if (dash.Length == 2)
                {
                    if (long.TryParse(dash[0], out long s)) start = Math.Clamp(s, 0, Math.Max(0, totalLen - 1));
                    if (long.TryParse(dash[1], out long e)) end = Math.Clamp(e, start, Math.Max(0, totalLen - 1));
                    isPartial = true;
                }
            }

            long contentLen = Math.Max(0, end - start + 1);
            var sb = new StringBuilder();
            sb.Append(isPartial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
            sb.Append($"Content-Type: {contentType}\r\n");
            sb.Append($"Content-Length: {contentLen}\r\n");
            sb.Append("Accept-Ranges: bytes\r\n");
            if (isPartial) sb.Append($"Content-Range: bytes {start}-{end}/{totalLen}\r\n");
            if (!string.IsNullOrWhiteSpace(attachmentName))
                sb.Append($"Content-Disposition: attachment; filename=\"{attachmentName.Replace("\"", "")}\"\r\n");
            sb.Append("Connection: close\r\n\r\n");

            byte[] hdrBytes = Encoding.ASCII.GetBytes(sb.ToString());
            await stream.WriteAsync(hdrBytes, 0, hdrBytes.Length, ct);
            if (headOnly || contentLen == 0) return;

            fs.Seek(start, SeekOrigin.Begin);
            byte[] buf = new byte[65536];
            long remaining = contentLen;
            while (remaining > 0 && !ct.IsCancellationRequested)
            {
                int toRead = (int)Math.Min(buf.Length, remaining);
                int n = await fs.ReadAsync(buf, 0, toRead, ct);
                if (n <= 0) break;
                await stream.WriteAsync(buf, 0, n, ct);
                remaining -= n;
            }
            await stream.FlushAsync(ct);
        }

        private static async Task StreamTranscodedMp4Async(NetworkStream stream, string filePath, double startSeconds, CancellationToken ct)
        {
            string ffmpegPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
            if (!File.Exists(ffmpegPath))
            {
                await SendBytesAsync(stream, "500 Internal Server Error", "text/plain", Encoding.ASCII.GetBytes("ffmpeg.exe not found"), false, ct);
                return;
            }

            string hdr =
                "HTTP/1.1 200 OK\r\n" +
                "Content-Type: video/mp4\r\n" +
                "Cache-Control: no-cache\r\n" +
                "Connection: close\r\n\r\n";
            byte[] hdrBytes = Encoding.ASCII.GetBytes(hdr);
            await stream.WriteAsync(hdrBytes, 0, hdrBytes.Length, ct);

            string ssArg = startSeconds > 0.05 ? $"-ss {startSeconds.ToString("0.###", CultureInfo.InvariantCulture)} " : "";
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = $"-hide_banner -loglevel error {ssArg}-i \"{filePath}\" -map 0:v:0 -map 0:a:0? -vf \"scale='min(1280,iw)':-2\" -c:v libx264 -preset ultrafast -tune zerolatency -crf 23 -pix_fmt yuv420p -c:a aac -b:a 128k -ac 2 -movflags frag_keyframe+empty_moov+default_base_moof -f mp4 pipe:1",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var proc = Process.Start(psi);
            if (proc == null) return;

            try
            {
                await proc.StandardOutput.BaseStream.CopyToAsync(stream, 65536, ct);
            }
            catch { }
            finally
            {
                try { if (!proc.HasExited) proc.Kill(true); } catch { }
            }
        }

        private static async Task RunProcessShortAsync(string fileName, string args, int timeoutMs, CancellationToken ct)
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) return;
            using var tcts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            tcts.CancelAfter(timeoutMs);
            try { await proc.WaitForExitAsync(tcts.Token); }
            catch { try { if (!proc.HasExited) proc.Kill(true); } catch { } }
        }

        private static async Task SendBytesAsync(NetworkStream stream, string status, string contentType, byte[] body, bool headOnly, CancellationToken ct, string extraHeaders = "")
        {
            string hdr =
                $"HTTP/1.1 {status}\r\n" +
                $"Content-Type: {contentType}\r\n" +
                $"Content-Length: {body.Length}\r\n" +
                $"Access-Control-Allow-Origin: *\r\n" +
                extraHeaders +
                "Connection: close\r\n\r\n";
            byte[] hdrBytes = Encoding.ASCII.GetBytes(hdr);
            await stream.WriteAsync(hdrBytes, 0, hdrBytes.Length, ct);
            if (!headOnly && body.Length > 0)
                await stream.WriteAsync(body, 0, body.Length, ct);
            await stream.FlushAsync(ct);
        }

        private static string ParseQuery(string query, string key)
        {
            if (string.IsNullOrEmpty(query)) return "";
            foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.IndexOf('=');
                if (eq > 0 && string.Equals(part.Substring(0, eq), key, StringComparison.OrdinalIgnoreCase))
                    return Uri.UnescapeDataString(part.Substring(eq + 1).Replace('+', ' '));
            }
            return "";
        }

        private static string GetMimeType(string filePath) => Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".mp4" => "video/mp4",
            ".webm" => "video/webm",
            ".mov" => "video/quicktime",
            ".ts" => "video/mp2t",
            ".mxf" => "application/mxf",
            ".mkv" => "video/x-matroska",
            _ => "application/octet-stream"
        };

        private static string BuildWebUiHtml() => @"<!DOCTYPE html>
<html lang=""en"">
<head>
<meta charset=""utf-8"">
<meta name=""viewport"" content=""width=device-width,initial-scale=1"">
<title>DeckLink Switcher — Media Catalog</title>
<style>
  :root { --bg:#121417; --surface:#1b1f24; --surface2:#222830; --border:#2e3540; --text:#e8edf2; --muted:#9aa4b2; --accent:#3b82f6; --danger:#ef4444; }
  * { box-sizing:border-box; }
  body { margin:0; background:var(--bg); color:var(--text); font-family:'Segoe UI',Arial,sans-serif; font-size:13px; }
  header { background:var(--surface); border-bottom:1px solid var(--border); padding:12px 20px; display:flex; align-items:center; justify-content:space-between; gap:12px; position:sticky; top:0; z-index:20; }
  header h1 { margin:0; font-size:16px; font-weight:700; }
  .header-meta { display:flex; align-items:center; gap:12px; color:var(--muted); font-size:13px; }
  main { max-width:1600px; margin:0 auto; padding:16px 20px; }
  .live-bar { display:flex; flex-wrap:wrap; gap:10px; margin-bottom:14px; }
  .chan-pill { display:flex; align-items:center; gap:8px; background:var(--surface); border:1px solid var(--border); border-radius:8px; padding:6px 12px; font-size:12px; }
  .chan-pill.rec { border-color:var(--danger); background:#2a1416; }
  .dot { width:9px; height:9px; border-radius:50%; background:#64748b; display:inline-block; }
  .dot.rec { background:#ef4444; box-shadow:0 0 8px #ef4444; }
  .filters { display:flex; flex-wrap:wrap; align-items:flex-end; gap:10px; background:var(--surface); border:1px solid var(--border); border-radius:8px; padding:12px; margin-bottom:14px; }
  .field { display:flex; flex-direction:column; gap:4px; }
  .field label { font-size:11px; text-transform:uppercase; color:var(--muted); letter-spacing:.4px; }
  input, select, button { height:32px; border-radius:6px; border:1px solid var(--border); font-size:13px; padding:0 10px; background:var(--surface2); color:var(--text); }
  button { cursor:pointer; font-weight:600; }
  button.primary { background:var(--accent); border-color:var(--accent); color:#fff; }
  button:disabled { opacity:.45; cursor:default; }
  .table-wrap { background:var(--surface); border:1px solid var(--border); border-radius:8px; overflow-x:auto; }
  table { width:100%; border-collapse:collapse; }
  th, td { padding:8px 10px; border-bottom:1px solid var(--border); text-align:left; vertical-align:middle; }
  td:nth-child(2) { word-break:break-word; min-width:160px; }
  th { background:var(--surface2); color:var(--muted); font-size:11px; text-transform:uppercase; letter-spacing:.4px; white-space:nowrap; }
  th:last-child, td:last-child { position:sticky; right:0; background:var(--surface); box-shadow:-6px 0 10px rgba(0,0,0,.22); white-space:nowrap; }
  th:last-child { background:var(--surface2); }
  tr:hover td { background:rgba(255,255,255,.03); }
  tr:hover td:last-child { background:#222832; }
  .thumb-cell { width:106px; padding:6px 10px; }
  .thumb-box { width:96px; height:54px; border-radius:4px; overflow:hidden; background:#0b0d10; border:1px solid var(--border); display:flex; align-items:center; justify-content:center; cursor:pointer; }
  .thumb-box img { width:100%; height:100%; object-fit:cover; display:block; }
  .thumb-fallback { font-size:11px; color:var(--muted); }
  .badge { display:inline-block; padding:2px 9px; border-radius:999px; background:rgba(59,130,246,.18); font-size:11px; font-weight:600; color:#93c5fd; white-space:nowrap; }
  .badge.iso { background:rgba(250,204,21,.16); color:#fde047; }
  .actions { white-space:nowrap; }
  .actions button, .actions a { display:inline-flex; align-items:center; justify-content:center; height:28px; padding:0 10px; margin-right:5px; border-radius:5px; font-size:12px; font-weight:600; text-decoration:none; border:1px solid var(--border); background:var(--surface2); color:var(--text); cursor:pointer; }
  .actions button:hover, .actions a:hover { border-color:var(--accent); }
  .empty { text-align:center; padding:28px; color:var(--muted); }
  .pager { display:flex; justify-content:space-between; align-items:center; margin-top:12px; color:var(--muted); font-size:12px; }
  .modal-backdrop { position:fixed; inset:0; background:rgba(0,0,0,.78); display:none; align-items:center; justify-content:center; z-index:50; padding:16px; }
  .modal-backdrop.open { display:flex; }
  .modal { background:var(--surface); border:1px solid var(--border); border-radius:10px; width:min(1000px,96vw); max-height:92vh; display:flex; flex-direction:column; overflow:hidden; }
  .modal-header { display:flex; justify-content:space-between; align-items:center; padding:12px 16px; border-bottom:1px solid var(--border); }
  .modal-body { padding:14px 16px; overflow:auto; }
  video { width:100%; max-height:66vh; background:#000; border-radius:6px; }
  .seek-bar { margin-top:10px; display:flex; align-items:center; gap:10px; flex-wrap:wrap; background:var(--surface2); padding:8px 12px; border-radius:6px; }
  .seek-bar input[type=range] { flex:1; min-width:180px; height:auto; padding:0; border:none; background:transparent; }
  .mi-table { width:100%; border-collapse:collapse; font-size:12px; }
  .mi-table th, .mi-table td { padding:5px 8px; border-bottom:1px solid var(--border); white-space:normal; word-break:break-word; }
  .mi-table td:first-child { color:#60a5fa; font-weight:600; width:130px; white-space:nowrap; }
  .mi-table td:nth-child(2) { color:var(--muted); width:210px; }
  .mi-sec-row td { background:var(--surface2); color:#93c5fd; font-weight:700; text-transform:uppercase; font-size:11px; letter-spacing:.5px; padding:6px 8px; }
  .mi-raw { margin:0; padding:12px; background:#0d1014; border:1px solid var(--border); border-radius:6px; font-family:Consolas,'Courier New',monospace; font-size:12px; line-height:1.45; white-space:pre-wrap; color:#dbe4ef; }
  .mi-tabs { display:flex; gap:6px; align-items:center; }
  .mi-tabs button { height:26px; font-size:12px; padding:0 10px; }
  .mi-tabs button.active { background:var(--accent); border-color:var(--accent); color:#fff; }
</style>
</head>
<body>
<header>
  <h1>DeckLink Switcher &mdash; Media Catalog</h1>
  <div class=""header-meta"">
    <span id=""lanLabel"" style=""color:#60a5fa""></span>
    <span id=""totalLabel"">0 clips</span>
    <button id=""rescanBtn"" class=""primary"" onclick=""loadFiles()"">Rescan Disk</button>
  </div>
</header>
<main>
  <div id=""liveBar"" class=""live-bar""></div>
  <div class=""filters"">
    <div class=""field"">
      <label>Search</label>
      <input id=""searchInput"" type=""text"" placeholder=""Filename, codec..."" style=""width:210px"" />
    </div>
    <div class=""field"">
      <label>Source</label>
      <select id=""sourceSelect""><option value="""">All Sources</option></select>
    </div>
    <div class=""field"">
      <label>Profile</label>
      <select id=""profileSelect""><option value="""">All Profiles</option></select>
    </div>
    <div class=""field"">
      <label>From</label>
      <input id=""fromInput"" type=""date"" />
    </div>
    <div class=""field"">
      <label>To</label>
      <input id=""toInput"" type=""date"" />
    </div>
    <div class=""field"">
      <label>Sort</label>
      <select id=""sortSelect"">
        <option value=""recordedAt:desc"">Newest first</option>
        <option value=""recordedAt:asc"">Oldest first</option>
        <option value=""size:desc"">Largest first</option>
        <option value=""duration:desc"">Longest first</option>
        <option value=""filename:asc"">Filename A-Z</option>
      </select>
    </div>
    <button class=""primary"" onclick=""resetAndLoad()"">Filter</button>
    <button onclick=""clearFilters()"">Reset</button>
  </div>

  <div class=""table-wrap"">
    <table>
      <thead>
        <tr>
          <th>Thumb</th>
          <th>File</th>
          <th>Source</th>
          <th>Profile</th>
          <th>Recorded</th>
          <th>Duration</th>
          <th>Video</th>
          <th>Audio</th>
          <th>Size</th>
          <th>Actions</th>
        </tr>
      </thead>
      <tbody id=""filesBody"">
        <tr><td colspan=""10"" class=""empty"">Loading...</td></tr>
      </tbody>
    </table>
  </div>

  <div class=""pager"">
    <span id=""pageInfo""></span>
    <div style=""display:flex;gap:8px;"">
      <button id=""prevBtn"" onclick=""changePage(-1)"">Previous</button>
      <button id=""nextBtn"" onclick=""changePage(1)"">Next</button>
    </div>
  </div>
</main>

<div id=""playerBackdrop"" class=""modal-backdrop"" onclick=""if(event.target===this)closePlayer()"">
  <div class=""modal"">
    <div class=""modal-header"">
      <strong id=""playerTitle"">Playback</strong>
      <button onclick=""closePlayer()"">Close</button>
    </div>
    <div class=""modal-body"">
      <video id=""videoEl"" controls autoplay playsinline></video>
      <div id=""seekPanel"" class=""seek-bar"" style=""display:none;"">
        <span style=""color:var(--muted);font-size:12px;"">Live transcode for browser playback. Jump to time:</span>
        <input id=""seekSlider"" type=""range"" min=""0"" max=""100"" value=""0"" oninput=""updateSeekLabel()"" />
        <span id=""seekTimeLabel"" style=""font-variant-numeric:tabular-nums;"">00:00</span>
        <button class=""primary"" onclick=""jumpToSeek()"">Jump</button>
      </div>
    </div>
  </div>
</div>

<div id=""infoBackdrop"" class=""modal-backdrop"" onclick=""if(event.target===this)closeInfo()"">
  <div class=""modal"" style=""max-width:920px"">
    <div class=""modal-header"">
      <strong id=""infoTitle"">MediaInfo</strong>
      <div class=""mi-tabs"">
        <button id=""miTabTable"" class=""active"" onclick=""setInfoMode('table')"">Sheet</button>
        <button id=""miTabText"" onclick=""setInfoMode('text')"">Text</button>
        <button id=""miCopyBtn"" onclick=""copyInfoText()"">Copy</button>
        <button onclick=""closeInfo()"">Close</button>
      </div>
    </div>
    <div class=""modal-body"" id=""infoBody"">Loading...</div>
  </div>
</div>

<script>
const pageSize = 50;
let currentOffset = 0;
let currentTotal = 0;
let currentPlayItem = null;
let loadedItemsById = {};

function fmtDuration(sec) {
  if (!sec || sec <= 0) return '-';
  const s = Math.floor(sec % 60);
  const m = Math.floor((sec / 60) % 60);
  const h = Math.floor(sec / 3600);
  const pad = n => String(n).padStart(2, '0');
  return h > 0 ? `${pad(h)}:${pad(m)}:${pad(s)}` : `${pad(m)}:${pad(s)}`;
}

function esc(s) {
  return String(s ?? '').replace(/[&<>""']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','""':'&quot;',""'"":'&#39;'}[c]));
}

function populateSelect(id, values, allLabel) {
  const el = document.getElementById(id);
  const prev = el.value;
  el.innerHTML = `<option value="""">${allLabel}</option>` + values.map(v => `<option value=""${esc(v)}"">${esc(v)}</option>`).join('');
  if (values.includes(prev)) el.value = prev;
}

async function pollStatus() {
  try {
    const r = await fetch('/api/status', { cache:'no-store' });
    const d = await r.json();
    const c = d.channels || {};
    if (d.lanUrl) document.getElementById('lanLabel').textContent = d.lanUrl;
    const bar = document.getElementById('liveBar');
    bar.innerHTML = `
      <div class=""chan-pill ${c.pgmRec ? 'rec' : ''}"">
        <span class=""dot ${c.pgmRec ? 'rec' : ''}""></span>
        <strong>PGM REC</strong>
        <span>${c.pgmRec ? 'Recording ' + esc(c.pgmSize || '') : 'Idle'}</span>
      </div>
      <div class=""chan-pill ${c.isoRec ? 'rec' : ''}"">
        <span class=""dot ${c.isoRec ? 'rec' : ''}""></span>
        <strong>ISO REC</strong>
        <span>${c.isoRec ? 'Recording ' + esc(c.isoSource || '') : 'Idle'}</span>
      </div>`;
  } catch {}
}

async function loadFiles() {
  const [sort, dir] = document.getElementById('sortSelect').value.split(':');
  const params = new URLSearchParams({
    search: document.getElementById('searchInput').value.trim(),
    source: document.getElementById('sourceSelect').value,
    profile: document.getElementById('profileSelect').value,
    from: document.getElementById('fromInput').value,
    to: document.getElementById('toInput').value,
    sort, dir,
    limit: String(pageSize),
    offset: String(currentOffset)
  });

  const res = await fetch('/api/files?' + params.toString(), { cache:'no-store' });
  const data = await res.json();
  currentTotal = data.totalCount || 0;
  document.getElementById('totalLabel').textContent = `${currentTotal} clip${currentTotal === 1 ? '' : 's'}`;

  populateSelect('sourceSelect', data.sources || [], 'All Sources');
  populateSelect('profileSelect', data.profiles || [], 'All Profiles');

  const tbody = document.getElementById('filesBody');
  const items = data.items || [];
  loadedItemsById = {};
  if (!items.length) {
    tbody.innerHTML = '<tr><td colspan=""10"" class=""empty"">No recorded files found.</td></tr>';
  } else {
    tbody.innerHTML = items.map(item => {
      loadedItemsById[item.Id] = item;
      const dt = item.ModifiedUtc ? new Date(item.ModifiedUtc).toLocaleString() : (item.ModifiedLocal || '-');
      const resText = item.Width && item.Height ? `${item.Width}x${item.Height}` : '';
      const vidText = [item.VideoCodec, resText, item.FrameRate].filter(Boolean).join(' · ') || item.Container || item.Extension || '-';
      const audText = item.AudioTrackCount > 0 ? `${item.AudioTrackCount}ch ${item.AudioCodec || ''}`.trim() : '-';
      return `<tr>
        <td class=""thumb-cell"">
          <div class=""thumb-box"" onclick=""openPlayerById('${item.Id}')"">
            <img src=""/api/files/${item.Id}/thumbnail"" loading=""lazy"" onerror=""this.parentElement.innerHTML='<span class=thumb-fallback>No preview</span>'"" />
          </div>
        </td>
        <td><strong>${esc(item.FileName)}</strong></td>
        <td><span class=""badge ${item.Kind === 'ISO' ? 'iso' : ''}"">${esc(item.SourceName || item.Kind)}</span></td>
        <td>${esc(item.ProfileName || '-')}</td>
        <td>${esc(dt)}</td>
        <td>${fmtDuration(item.DurationSeconds)}</td>
        <td>${esc(vidText)}</td>
        <td>${esc(audText)}</td>
        <td>${esc(item.SizeText)}</td>
        <td class=""actions"">
          <button onclick=""openPlayerById('${item.Id}')"">Play</button>
          <button onclick=""openInfoById('${item.Id}')"">Info</button>
          <a href=""/api/files/${item.Id}/download"">Download</a>
        </td>
      </tr>`;
    }).join('');
  }

  const start = currentTotal === 0 ? 0 : currentOffset + 1;
  const end = Math.min(currentOffset + items.length, currentTotal);
  document.getElementById('pageInfo').textContent = `Showing ${start}-${end} of ${currentTotal}`;
  document.getElementById('prevBtn').disabled = currentOffset <= 0;
  document.getElementById('nextBtn').disabled = currentOffset + pageSize >= currentTotal;
}

function resetAndLoad() { currentOffset = 0; loadFiles(); }
function clearFilters() {
  document.getElementById('searchInput').value = '';
  document.getElementById('sourceSelect').value = '';
  document.getElementById('profileSelect').value = '';
  document.getElementById('fromInput').value = '';
  document.getElementById('toInput').value = '';
  resetAndLoad();
}
function changePage(dir) {
  currentOffset = Math.max(0, currentOffset + dir * pageSize);
  loadFiles();
}

function openPlayerById(id) {
  const item = loadedItemsById[id];
  if (!item) return;
  currentPlayItem = item;
  document.getElementById('playerTitle').textContent = item.FileName;
  const v = document.getElementById('videoEl');
  const lower = (item.FileName || '').toLowerCase();
  const isNative = lower.endsWith('.mp4') || lower.endsWith('.webm') || lower.endsWith('.mov');
  const seekPanel = document.getElementById('seekPanel');
  const slider = document.getElementById('seekSlider');
  if (!isNative && item.DurationSeconds > 1) {
    seekPanel.style.display = 'flex';
    slider.max = Math.max(1, Math.floor(item.DurationSeconds - 1));
    slider.value = 0;
    updateSeekLabel();
  } else {
    seekPanel.style.display = 'none';
  }
  v.src = `/api/files/${item.Id}/stream`;
  document.getElementById('playerBackdrop').classList.add('open');
}
function updateSeekLabel() {
  const sec = Number(document.getElementById('seekSlider').value || 0);
  document.getElementById('seekTimeLabel').textContent = fmtDuration(sec);
}
function jumpToSeek() {
  if (!currentPlayItem) return;
  const sec = Number(document.getElementById('seekSlider').value || 0);
  const v = document.getElementById('videoEl');
  v.src = `/api/files/${currentPlayItem.Id}/stream?start=${sec}`;
  v.play().catch(() => {});
}
function closePlayer() {
  const v = document.getElementById('videoEl');
  v.pause(); v.removeAttribute('src'); v.load();
  currentPlayItem = null;
  document.getElementById('playerBackdrop').classList.remove('open');
}
function openInfoById(id) {
  const item = loadedItemsById[id];
  if (!item) return;
  openInfo(item.Id, item.FileName);
}

let currentInfoData = null;
let currentInfoMode = 'table';

function setInfoMode(mode) {
  currentInfoMode = mode;
  document.getElementById('miTabTable').classList.toggle('active', mode === 'table');
  document.getElementById('miTabText').classList.toggle('active', mode === 'text');
  renderInfoBody();
}

function renderInfoBody() {
  const body = document.getElementById('infoBody');
  if (!currentInfoData) return;
  if (currentInfoMode === 'text') {
    const txt = (currentInfoData.rawText || '').trim();
    if (txt) {
      body.innerHTML = `<pre class=""mi-raw"">${esc(txt)}</pre>`;
    } else {
      const lines = [];
      let lastSec = '';
      for (const r of (currentInfoData.rows || [])) {
        if (r.section !== lastSec) { if (lines.length) lines.push(''); lines.push(r.section); lastSec = r.section; }
        lines.push(`${(r.property || '').padEnd(32, ' ')} : ${r.value || ''}`);
      }
      body.innerHTML = `<pre class=""mi-raw"">${esc(lines.join('\n'))}</pre>`;
    }
    return;
  }
  const rows = currentInfoData.rows || [];
  if (!rows.length) {
    body.innerHTML = '<div class=""empty"">No MediaInfo available.</div>';
    return;
  }
  body.innerHTML = `<table class=""mi-table""><thead><tr><th>Section</th><th>Property</th><th>Value</th></tr></thead><tbody>` +
    rows.map(r => `<tr><td>${esc(r.section)}</td><td>${esc(r.property)}</td><td>${esc(r.value)}</td></tr>`).join('') +
    `</tbody></table>`;
}

function copyInfoText() {
  if (!currentInfoData) return;
  let txt = (currentInfoData.rawText || '').trim();
  if (!txt) {
    txt = (currentInfoData.rows || []).map(r => `${r.section} | ${r.property}: ${r.value}`).join('\n');
  }
  if (navigator.clipboard) navigator.clipboard.writeText(txt).catch(() => {});
  const btn = document.getElementById('miCopyBtn');
  btn.textContent = 'Copied';
  setTimeout(() => btn.textContent = 'Copy', 1200);
}

async function openInfo(id, name) {
  document.getElementById('infoTitle').textContent = `MediaInfo — ${name}`;
  document.getElementById('infoBody').innerHTML = 'Loading...';
  currentInfoData = null;
  document.getElementById('infoBackdrop').classList.add('open');
  const r = await fetch(`/api/files/${id}/mediainfo`);
  currentInfoData = await r.json();
  renderInfoBody();
}
function closeInfo() { document.getElementById('infoBackdrop').classList.remove('open'); }

document.getElementById('searchInput').addEventListener('keydown', e => { if (e.key === 'Enter') resetAndLoad(); });
pollStatus();
loadFiles();
setInterval(pollStatus, 3000);
</script>
</body>
</html>";
    }
}

