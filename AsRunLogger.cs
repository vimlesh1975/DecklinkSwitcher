using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DecklinkSwitcher
{
    public sealed class AsRunEntry
    {
        public DateTime Timestamp { get; set; }
        public string TimeText => Timestamp.ToString("HH:mm:ss.fff");
        public string EventType { get; set; } = "";
        public string Source { get; set; } = "";
        public string Transition { get; set; } = "";
        public string DurationText { get; set; } = "";
        public string ActiveGraphics { get; set; } = "";
        public string Details { get; set; } = "";
    }

    /// <summary>
    /// Automatic broadcast As-Run Logger recording every PGM take, transition,
    /// DSK graphic toggle, FTB, replay, and stream/record event to daily CSV.
    /// </summary>
    internal static class AsRunLogger
    {
        private static readonly object _lock = new object();
        private static readonly List<AsRunEntry> _entries = new();
        private static string _lastProgramSource = "";
        private static AsRunEntry? _lastSwitchEntry;
        private const int MaxInMemoryEntries = 5000;

        public static string LogDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DecklinkSwitcher", "AsRunLogs");

        public static event Action<AsRunEntry>? OnEntryAdded;

        public static List<AsRunEntry> GetSnapshot()
        {
            lock (_lock)
            {
                return new List<AsRunEntry>(_entries);
            }
        }

        public static void ClearInMemory()
        {
            lock (_lock)
            {
                _entries.Clear();
                _lastSwitchEntry = null;
            }
        }

        public static string GetActiveGraphicsSummary()
        {
            var active = new List<string>(12);
            if (MainWindow.IsHtmlOverlayEnabled) active.Add("HTML");
            if (MainWindow.IsNdiOverlayEnabled) active.Add("NDI");
            if (MainWindow.IsLogoOverlayEnabled) active.Add("LOGO");
            if (MainWindow.IsTickerOverlayEnabled) active.Add("TICKER");
            if (MainWindow.IsBreakingNewsEnabled) active.Add("BREAKING");
            if (MainWindow.IsClockOverlayEnabled) active.Add("CLOCK");
            if (MainWindow.IsLowerThirdOverlayEnabled) active.Add("L3RD");
            if (MainWindow.IsScoreboardOverlayEnabled) active.Add("SCORE");
            if (MainWindow.IsPipOverlayEnabled) active.Add("PiP");
            if (MainWindow.VisualizerEngine.IsEnabled) active.Add("EQ");
            if (MainWindow.Telestrator.IsEnabled) active.Add("DRAW");
            if (MainWindow.IsQrOverlayEnabled) active.Add("QR");
            if (MainWindow.IsCreditsOverlayEnabled) active.Add("CREDITS");
            return active.Count > 0 ? string.Join(", ", active) : "None";
        }

        public static void RecordProgramSwitch(string sourceName, string transitionDesc)
        {
            if (string.IsNullOrWhiteSpace(sourceName)) return;
            DateTime now = DateTime.Now;
            AsRunEntry entry;
            lock (_lock)
            {
                if (string.Equals(_lastProgramSource, sourceName, StringComparison.Ordinal))
                    return;

                if (_lastSwitchEntry != null)
                {
                    var span = now - _lastSwitchEntry.Timestamp;
                    if (span.TotalSeconds >= 0)
                        _lastSwitchEntry.DurationText = $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}.{span.Milliseconds / 100}";
                }

                _lastProgramSource = sourceName;
                entry = new AsRunEntry
                {
                    Timestamp = now,
                    EventType = "TAKE",
                    Source = sourceName,
                    Transition = transitionDesc,
                    DurationText = "ON AIR",
                    ActiveGraphics = GetActiveGraphicsSummary(),
                    Details = ""
                };
                _lastSwitchEntry = entry;
                AddEntryLocked(entry);
            }
            OnEntryAdded?.Invoke(entry);
        }

        public static void RecordEvent(string eventType, string source, string transitionOrState = "", string details = "")
        {
            var entry = new AsRunEntry
            {
                Timestamp = DateTime.Now,
                EventType = eventType,
                Source = source,
                Transition = transitionOrState,
                DurationText = "-",
                ActiveGraphics = GetActiveGraphicsSummary(),
                Details = details
            };
            lock (_lock)
            {
                AddEntryLocked(entry);
            }
            OnEntryAdded?.Invoke(entry);
        }

        private static void AddEntryLocked(AsRunEntry entry)
        {
            _entries.Add(entry);
            if (_entries.Count > MaxInMemoryEntries)
                _entries.RemoveAt(0);
            AppendCsvSafe(entry);
        }

        private static void AppendCsvSafe(AsRunEntry e)
        {
            try
            {
                Directory.CreateDirectory(LogDirectory);
                string filePath = Path.Combine(LogDirectory, $"asrun_{e.Timestamp:yyyy-MM-dd}.csv");
                bool needsHeader = !File.Exists(filePath);
                var sb = new StringBuilder();
                if (needsHeader)
                    sb.AppendLine("Timestamp,Event,Source,Transition,Duration,ActiveGraphics,Details");
                sb.Append(Csv(e.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff"))).Append(',')
                  .Append(Csv(e.EventType)).Append(',')
                  .Append(Csv(e.Source)).Append(',')
                  .Append(Csv(e.Transition)).Append(',')
                  .Append(Csv(e.DurationText)).Append(',')
                  .Append(Csv(e.ActiveGraphics)).Append(',')
                  .AppendLine(Csv(e.Details));
                File.AppendAllText(filePath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        public static void ExportCsv(string filePath)
        {
            List<AsRunEntry> snap = GetSnapshot();
            var sb = new StringBuilder();
            sb.AppendLine("Timestamp,Event,Source,Transition,Duration,ActiveGraphics,Details");
            foreach (var e in snap)
            {
                sb.Append(Csv(e.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff"))).Append(',')
                  .Append(Csv(e.EventType)).Append(',')
                  .Append(Csv(e.Source)).Append(',')
                  .Append(Csv(e.Transition)).Append(',')
                  .Append(Csv(e.DurationText)).Append(',')
                  .Append(Csv(e.ActiveGraphics)).Append(',')
                  .AppendLine(Csv(e.Details));
            }
            File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
        }

        private static string Csv(string? s)
        {
            if (string.IsNullOrEmpty(s)) return "\"\"";
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
    }
}

