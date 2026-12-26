using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace DecklinkSwitcher
{
    public sealed class CgDataTable
    {
        public string Source { get; init; } = "";
        public List<string> Headers { get; init; } = new();
        public List<Dictionary<string, string>> Rows { get; init; } = new();
    }

    public enum CgDataStatus
    {
        Unloaded,
        Loading,
        Online,
        Offline
    }

    public static class LocalCgDataBinder
    {
        private sealed class CacheEntry
        {
            public CgDataTable? Table; // Last good rows (preserved when a refresh fails)
            public CgDataStatus Status = CgDataStatus.Unloaded;
            public string LastError = "";
            public DateTime NextRetryUtc = DateTime.MinValue;
            public Task<CgDataTable?>? InFlightTask;
        }

        private static readonly object _cacheLock = new();
        private static readonly Dictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly System.Net.Http.HttpClient _http = CreateHttpClient();
        private static readonly TimeSpan FailureRetryBackoff = TimeSpan.FromSeconds(30);

        private static System.Net.Http.HttpClient CreateHttpClient()
        {
            var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "DecklinkSwitcher/1.0");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, text/csv, text/plain, */*");
            return client;
        }

        /// <summary>
        /// Raised on a thread-pool thread whenever an async load/refresh completes (success or failure).
        /// </summary>
        public static event Action<string>? DataUpdated;

        public static string NormalizeGoogleSheetCsvUrl(string input)
        {
            string s = (input ?? "").Trim();
            if (s.StartsWith("http", StringComparison.OrdinalIgnoreCase) &&
                s.Contains("docs.google.com/spreadsheets/d/", StringComparison.OrdinalIgnoreCase) &&
                !s.Contains("output=csv", StringComparison.OrdinalIgnoreCase) &&
                !s.Contains("format=csv", StringComparison.OrdinalIgnoreCase))
            {
                int idx = s.IndexOf("/d/", StringComparison.OrdinalIgnoreCase);
                if (idx > 0)
                {
                    int start = idx + 3;
                    int end = s.IndexOf('/', start);
                    string id = end > start ? s.Substring(start, end - start) : s.Substring(start);
                    string gid = "";
                    int gidIdx = s.IndexOf("gid=", StringComparison.OrdinalIgnoreCase);
                    if (gidIdx > 0)
                    {
                        string tail = s.Substring(gidIdx + 4);
                        gid = "&gid=" + new string(tail.TakeWhile(char.IsDigit).ToArray());
                    }
                    return $"https://docs.google.com/spreadsheets/d/{id}/export?format=csv{gid}";
                }
            }
            return s;
        }

        public static CgDataStatus GetStatus(string? source, out string lastError)
        {
            lastError = "";
            if (string.IsNullOrWhiteSpace(source)) return CgDataStatus.Unloaded;
            lock (_cacheLock)
            {
                if (_cache.TryGetValue(source.Trim(), out var entry))
                {
                    lastError = entry.LastError;
                    return entry.Status;
                }
            }
            return CgDataStatus.Unloaded;
        }

        public static CgDataTable? GetCached(string? source)
        {
            if (string.IsNullOrWhiteSpace(source)) return null;
            lock (_cacheLock)
            {
                return _cache.TryGetValue(source.Trim(), out var entry) ? entry.Table : null;
            }
        }

        /// <summary>
        /// Triggers an asynchronous load in the background without blocking the caller.
        /// Respects the 30-second retry backoff after failures unless forceReload is true.
        /// </summary>
        public static void TriggerLoadInBackground(string? source, bool forceReload = false)
        {
            if (string.IsNullOrWhiteSpace(source)) return;
            _ = EnsureLoadedAsync(source, forceReload);
        }

        /// <summary>
        /// Asynchronously loads or refreshes the data source. Keeps the last good rows on failure,
        /// backs off for 30 seconds after a failure before auto-retrying, and notifies DataUpdated.
        /// </summary>
        public static Task<CgDataTable?> EnsureLoadedAsync(string? source, bool forceReload = false, bool respectOfflineBackoff = false)
        {
            if (string.IsNullOrWhiteSpace(source))
                return Task.FromResult<CgDataTable?>(null);

            string key = source.Trim();
            CacheEntry entry;
            lock (_cacheLock)
            {
                if (!_cache.TryGetValue(key, out entry!))
                {
                    entry = new CacheEntry();
                    _cache[key] = entry;
                }

                if (entry.InFlightTask != null)
                    return entry.InFlightTask;

                if (!forceReload)
                {
                    if (entry.Status == CgDataStatus.Online && entry.Table != null)
                        return Task.FromResult<CgDataTable?>(entry.Table);

                    if (entry.Status == CgDataStatus.Offline && DateTime.UtcNow < entry.NextRetryUtc)
                        return Task.FromResult<CgDataTable?>(entry.Table);
                }
                else if (respectOfflineBackoff && entry.Status == CgDataStatus.Offline && DateTime.UtcNow < entry.NextRetryUtc)
                {
                    return Task.FromResult<CgDataTable?>(entry.Table);
                }

                if (entry.Table == null)
                    entry.Status = CgDataStatus.Loading;

                entry.InFlightTask = LoadCoreAsync(key, entry);
                return entry.InFlightTask;
            }
        }

        private static async Task<CgDataTable?> LoadCoreAsync(string key, CacheEntry entry)
        {
            try
            {
                string rawText;
                if (key.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    string url = NormalizeGoogleSheetCsvUrl(key);
                    rawText = await _http.GetStringAsync(url).ConfigureAwait(false);
                }
                else if (File.Exists(key))
                {
                    rawText = await File.ReadAllTextAsync(key).ConfigureAwait(false);
                }
                else
                {
                    throw new FileNotFoundException("Data file not found.", key);
                }

                var table = TryParseJson(key, rawText, out var jsonTable) ? jsonTable! : ParseCsv(key, rawText);
                lock (_cacheLock)
                {
                    entry.Table = table;
                    entry.Status = CgDataStatus.Online;
                    entry.LastError = "";
                    entry.NextRetryUtc = DateTime.MinValue;
                    entry.InFlightTask = null;
                }
                try { DataUpdated?.Invoke(key); } catch { }
                return table;
            }
            catch (Exception ex)
            {
                CgDataTable? lastGood;
                lock (_cacheLock)
                {
                    // Preserve entry.Table (last good rows) on failure and wait 30s before auto-retrying
                    entry.Status = CgDataStatus.Offline;
                    entry.LastError = ex.Message;
                    entry.NextRetryUtc = DateTime.UtcNow + FailureRetryBackoff;
                    entry.InFlightTask = null;
                    lastGood = entry.Table;
                }
                try { DataUpdated?.Invoke(key); } catch { }
                return lastGood;
            }
        }

        private static readonly System.Text.RegularExpressions.Regex PlaceholderRegex =
            new(@"\{\{([^{}|]+?)(?:\|([^{}]*))?\}\}", System.Text.RegularExpressions.RegexOptions.Compiled);

        private const int MaxImageDownloadBytes = 10 * 1024 * 1024; // 10 MB cap per remote image
        private const int MaxImageCacheEntries = 64;
        private const long MaxImageCacheTotalBytes = 64L * 1024 * 1024; // 64 MB total LRU budget

        private sealed class ImageCacheEntry
        {
            public byte[]? Bytes;
            public DateTime NextRetryUtc = DateTime.MinValue;
            public long LastAccessTicks = DateTime.UtcNow.Ticks;
            public bool InFlight = false;
        }
        private static readonly Dictionary<string, ImageCacheEntry> _imageCache = new(StringComparer.OrdinalIgnoreCase);

        private static void EvictImageCacheIfNeededLocked()
        {
            long totalBytes = 0;
            int populated = 0;
            foreach (var kv in _imageCache)
            {
                if (kv.Value.Bytes != null)
                {
                    totalBytes += kv.Value.Bytes.Length;
                    populated++;
                }
            }

            while (populated > MaxImageCacheEntries || totalBytes > MaxImageCacheTotalBytes)
            {
                string? oldestKey = null;
                long oldestTicks = long.MaxValue;
                foreach (var kv in _imageCache)
                {
                    if (kv.Value.Bytes != null && !kv.Value.InFlight && kv.Value.LastAccessTicks < oldestTicks)
                    {
                        oldestTicks = kv.Value.LastAccessTicks;
                        oldestKey = kv.Key;
                    }
                }
                if (oldestKey == null) break;
                totalBytes -= _imageCache[oldestKey].Bytes!.Length;
                populated--;
                _imageCache.Remove(oldestKey);
            }
        }

        public static byte[]? GetOrFetchImageBytes(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            string key = url.Trim();
            ImageCacheEntry entry;
            lock (_cacheLock)
            {
                if (!_imageCache.TryGetValue(key, out entry!))
                {
                    entry = new ImageCacheEntry();
                    _imageCache[key] = entry;
                }
                entry.LastAccessTicks = DateTime.UtcNow.Ticks;
                if (entry.Bytes != null) return entry.Bytes;
                if (entry.InFlight || DateTime.UtcNow < entry.NextRetryUtc) return null;
                entry.InFlight = true;
            }

            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    using var resp = await _http.GetAsync(key, System.Net.Http.HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                    resp.EnsureSuccessStatusCode();
                    if (resp.Content.Headers.ContentLength is long contentLen && contentLen > MaxImageDownloadBytes)
                        throw new InvalidOperationException($"Remote image exceeds {MaxImageDownloadBytes / (1024 * 1024)} MB limit.");

                    await using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                    using var ms = new MemoryStream();
                    byte[] buffer = new byte[32768];
                    int read;
                    while ((read = await stream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                    {
                        if (ms.Length + read > MaxImageDownloadBytes)
                            throw new InvalidOperationException($"Remote image exceeds {MaxImageDownloadBytes / (1024 * 1024)} MB limit.");
                        ms.Write(buffer, 0, read);
                    }
                    byte[] data = ms.ToArray();
                    lock (_cacheLock)
                    {
                        entry.Bytes = data;
                        entry.LastAccessTicks = DateTime.UtcNow.Ticks;
                        entry.NextRetryUtc = DateTime.MinValue;
                        entry.InFlight = false;
                        EvictImageCacheIfNeededLocked();
                    }
                    try { DataUpdated?.Invoke(key); } catch { }
                }
                catch
                {
                    lock (_cacheLock)
                    {
                        entry.NextRetryUtc = DateTime.UtcNow + FailureRetryBackoff;
                        entry.InFlight = false;
                    }
                }
            });
            return null;
        }

        private static readonly System.Text.RegularExpressions.Regex DotIndexRegex =
            new(@"\.(\d+)(?=\.|$)", System.Text.RegularExpressions.RegexOptions.Compiled);

        private static string NormalizeFieldPath(string? raw)
        {
            string s = (raw ?? "").Trim();
            if (s.StartsWith("$.")) s = s.Substring(2);
            else if (s.StartsWith("$[")) s = s.Substring(1);
            // Allow both candidates.0.name and candidates[0].name to resolve to the same key
            if (s.Contains('.'))
                s = DotIndexRegex.Replace(s, "[$1]");
            return s;
        }

        private static bool TryGetRowValue(Dictionary<string, string> row, string rawCol, out string value)
        {
            string col = rawCol.Trim();
            string norm = NormalizeFieldPath(col);
            foreach (var kv in row)
            {
                string k = kv.Key?.Trim() ?? "";
                if (string.Equals(k, col, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(k, norm, StringComparison.OrdinalIgnoreCase))
                {
                    value = kv.Value;
                    return true;
                }
            }
            value = "";
            return false;
        }

        public static bool IsColumnNonEmpty(CgPage? page, string? columnName)
        {
            if (page == null || string.IsNullOrWhiteSpace(columnName)) return true;
            if (string.IsNullOrWhiteSpace(page.DataSourcePathOrUrl)) return true;
            var table = GetCached(page.DataSourcePathOrUrl);
            TriggerLoadInBackground(page.DataSourcePathOrUrl);
            if (table == null || table.Rows.Count == 0) return false;
            int rowIdx = Math.Clamp(page.DataRowIndex, 0, table.Rows.Count - 1);
            string col = columnName.Trim().Trim('{', '}').Trim();
            return TryGetRowValue(table.Rows[rowIdx], col, out var val) && !string.IsNullOrWhiteSpace(val);
        }

        public static List<string> FindMissingColumns(CgPage? page, string? text)
        {
            var missing = new List<string>();
            if (page == null || string.IsNullOrWhiteSpace(page.DataSourcePathOrUrl) || string.IsNullOrEmpty(text) || !text.Contains("{{"))
                return missing;

            var table = GetCached(page.DataSourcePathOrUrl);
            if (table == null || table.Headers.Count == 0) return missing;

            var headerSet = new HashSet<string>(table.Headers.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h.Trim()), StringComparer.OrdinalIgnoreCase);
            foreach (System.Text.RegularExpressions.Match m in PlaceholderRegex.Matches(text))
            {
                string col = m.Groups[1].Value.Trim();
                string norm = NormalizeFieldPath(col);
                if (!string.IsNullOrEmpty(col) && !headerSet.Contains(col) && !headerSet.Contains(norm) && !missing.Contains(col, StringComparer.OrdinalIgnoreCase))
                    missing.Add(col);
            }
            return missing;
        }

        public static string ResolveText(CgPage? page, string text)
        {
            if (page == null || string.IsNullOrEmpty(text) || !text.Contains("{{"))
                return text;

            if (string.IsNullOrWhiteSpace(page.DataSourcePathOrUrl))
            {
                // Still honor {{Name|default}} / strip raw {{Name}} so raw placeholders never go on air
                return PlaceholderRegex.Replace(text, m => m.Groups[2].Success ? m.Groups[2].Value : "");
            }

            var table = GetCached(page.DataSourcePathOrUrl);
            TriggerLoadInBackground(page.DataSourcePathOrUrl);

            Dictionary<string, string>? row = null;
            if (table != null && table.Rows.Count > 0)
            {
                int rowIdx = Math.Clamp(page.DataRowIndex, 0, table.Rows.Count - 1);
                row = table.Rows[rowIdx];
            }

            return PlaceholderRegex.Replace(text, m =>
            {
                string col = m.Groups[1].Value.Trim();
                string defVal = m.Groups[2].Success ? m.Groups[2].Value : "";
                if (row != null && TryGetRowValue(row, col, out var val))
                    return !string.IsNullOrEmpty(val) ? val : defVal;
                return defVal;
            });
        }

        private static bool TryParseJson(string source, string rawText, out CgDataTable? table)
        {
            table = null;
            if (string.IsNullOrWhiteSpace(rawText)) return false;
            string trimmed = rawText.TrimStart();
            if (!trimmed.StartsWith("{") && !trimmed.StartsWith("["))
                return false;

            try
            {
                using var doc = JsonDocument.Parse(rawText);
                var headers = new List<string>();
                var headerSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var rows = new List<Dictionary<string, string>>();

                void AddHeader(string key)
                {
                    if (!string.IsNullOrWhiteSpace(key) && headerSet.Add(key))
                        headers.Add(key);
                }

                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    FlattenJsonElement(doc.RootElement, "", row, 0, 500);
                    foreach (var k in row.Keys) AddHeader(k);
                    if (row.Count > 0) rows.Add(row);
                }
                else if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (item.ValueKind == JsonValueKind.Object || item.ValueKind == JsonValueKind.Array)
                        {
                            FlattenJsonElement(item, "", row, 0, 500);
                        }
                        else
                        {
                            row["value"] = JsonScalarToString(item);
                        }
                        foreach (var k in row.Keys) AddHeader(k);
                        rows.Add(row);
                    }
                }
                else
                {
                    return false;
                }

                table = new CgDataTable { Source = source, Headers = headers, Rows = rows };
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string JsonScalarToString(JsonElement el) => el.ValueKind switch
        {
            JsonValueKind.String => el.GetString() ?? "",
            JsonValueKind.Number => el.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null => "",
            _ => el.GetRawText()
        };

        private static void FlattenJsonElement(JsonElement el, string prefix, Dictionary<string, string> target, int depth, int maxFields)
        {
            if (depth > 10 || target.Count >= maxFields) return;

            switch (el.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var prop in el.EnumerateObject())
                    {
                        if (target.Count >= maxFields) break;
                        string key = string.IsNullOrEmpty(prefix) ? prop.Name : $"{prefix}.{prop.Name}";
                        FlattenJsonElement(prop.Value, key, target, depth + 1, maxFields);
                    }
                    break;

                case JsonValueKind.Array:
                    int idx = 0;
                    foreach (var item in el.EnumerateArray())
                    {
                        if (target.Count >= maxFields) break;
                        string key = string.IsNullOrEmpty(prefix) ? $"[{idx}]" : $"{prefix}[{idx}]";
                        FlattenJsonElement(item, key, target, depth + 1, maxFields);
                        idx++;
                    }
                    break;

                default:
                    if (!string.IsNullOrEmpty(prefix))
                        target[prefix] = JsonScalarToString(el);
                    break;
            }
        }

        private static CgDataTable ParseCsv(string source, string csv)
        {
            var rowsRaw = new List<List<string>>();
            var curRow = new List<string>();
            var sb = new System.Text.StringBuilder();
            bool inQuotes = false;

            for (int i = 0; i < csv.Length; i++)
            {
                char ch = csv[i];
                if (inQuotes)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < csv.Length && csv[i + 1] == '"') { sb.Append('"'); i++; }
                        else inQuotes = false;
                    }
                    else sb.Append(ch);
                }
                else
                {
                    if (ch == '"') inQuotes = true;
                    else if (ch == ',') { curRow.Add(sb.ToString()); sb.Clear(); }
                    else if (ch == '\r') { }
                    else if (ch == '\n')
                    {
                        curRow.Add(sb.ToString()); sb.Clear();
                        if (curRow.Any(c => !string.IsNullOrWhiteSpace(c))) rowsRaw.Add(curRow);
                        curRow = new List<string>();
                    }
                    else sb.Append(ch);
                }
            }
            curRow.Add(sb.ToString());
            if (curRow.Any(c => !string.IsNullOrWhiteSpace(c))) rowsRaw.Add(curRow);

            var headers = new List<string>();
            var dictRows = new List<Dictionary<string, string>>();
            if (rowsRaw.Count > 0)
            {
                foreach (var h in rowsRaw[0]) headers.Add(h.Trim().TrimStart('\uFEFF'));
                for (int r = 1; r < rowsRaw.Count; r++)
                {
                    var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int c = 0; c < headers.Count; c++)
                        d[headers[c]] = c < rowsRaw[r].Count ? rowsRaw[r][c].Trim() : "";
                    dictRows.Add(d);
                }
            }
            return new CgDataTable { Source = source, Headers = headers, Rows = dictRows };
        }
    }

}
