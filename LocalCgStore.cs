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
    public static class LocalCgStore
    {
        private static readonly object _ioLock = new();
        private static bool _loggedRefusal = false;

        public static bool LastLoadFailed { get; private set; }
        public static string LastLoadError { get; private set; } = "";

        public static string StorePath => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DecklinkSwitcher",
            "local_cg_pages.json");

        public static string BackupPath => StorePath + ".bak";

        public static string UserTemplatesPath => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DecklinkSwitcher",
            "local_cg_templates.json");

        public static List<CgPage> LoadUserTemplates()
        {
            lock (_ioLock)
            {
                if (!File.Exists(UserTemplatesPath)) return new List<CgPage>();
                try
                {
                    string raw = File.ReadAllText(UserTemplatesPath);
                    return JsonSerializer.Deserialize<List<CgPage>>(raw) ?? new List<CgPage>();
                }
                catch
                {
                    return new List<CgPage>();
                }
            }
        }

        public static void SaveUserTemplate(CgPage page, string templateName)
        {
            if (page == null || string.IsNullOrWhiteSpace(templateName)) return;
            lock (_ioLock)
            {
                string cleanName = templateName.Trim();
                var list = LoadUserTemplates();
                var copy = page.Clone(cleanName);
                int idx = list.FindIndex(t => string.Equals(t.Name, cleanName, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0) list[idx] = copy;
                else list.Add(copy);
                WriteUserTemplatesLocked(list);
            }
        }

        public static bool DeleteUserTemplate(string templateName)
        {
            if (string.IsNullOrWhiteSpace(templateName)) return false;
            lock (_ioLock)
            {
                var list = LoadUserTemplates();
                int removed = list.RemoveAll(t => string.Equals(t.Name, templateName.Trim(), StringComparison.OrdinalIgnoreCase));
                if (removed > 0) WriteUserTemplatesLocked(list);
                return removed > 0;
            }
        }

        private static void WriteUserTemplatesLocked(List<CgPage> templates)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(UserTemplatesPath)!);
                var json = JsonSerializer.Serialize(templates, new JsonSerializerOptions { WriteIndented = true });
                string tmp = UserTemplatesPath + ".tmp";
                File.WriteAllText(tmp, json);
                if (File.Exists(UserTemplatesPath))
                    File.Replace(tmp, UserTemplatesPath, null, ignoreMetadataErrors: true);
                else
                    File.Move(tmp, UserTemplatesPath);
            }
            catch (Exception ex)
            {
                MainWindow.Log($"[LocalCG] Failed to save user templates: {ex.Message}");
            }
        }

        public static List<CgPage> LoadPages()
        {
            lock (_ioLock)
            {
                LastLoadFailed = false;
                LastLoadError = "";
                _loggedRefusal = false;

                if (!File.Exists(StorePath))
                {
                    if (File.Exists(BackupPath))
                    {
                        var fromBak = TryReadPages(BackupPath, out _);
                        if (fromBak != null) return fromBak;
                    }
                    return CreateDefaultTemplates();
                }

                var pages = TryReadPages(StorePath, out string? primaryErr);
                if (pages != null)
                    return pages;

                // Primary file failed to read/parse: try .bak copy before falling back
                if (File.Exists(BackupPath))
                {
                    var bakPages = TryReadPages(BackupPath, out _);
                    if (bakPages != null)
                    {
                        MainWindow.Log($"[LocalCG] Primary local_cg_pages.json was unreadable ({primaryErr}); recovered {bakPages.Count} page(s) from .bak.");
                        return bakPages;
                    }
                }

                // Both failed: keep defaults in memory, but refuse to overwrite the corrupt file on disk
                LastLoadFailed = true;
                LastLoadError = primaryErr ?? "Corrupt or unreadable local_cg_pages.json";
                MainWindow.Log($"[LocalCG] ERROR: Failed to load {StorePath} ({LastLoadError}). Using defaults in memory and refusing to overwrite the existing file.");
                return CreateDefaultTemplates();
            }
        }

        private static List<CgPage>? TryReadPages(string path, out string? error)
        {
            error = null;
            try
            {
                string raw = File.ReadAllText(path);
                var pages = JsonSerializer.Deserialize<List<CgPage>>(raw);
                if (pages != null && pages.Count > 0) return pages;
                error = "File contained no pages";
                return null;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        public static void SavePages(List<CgPage> pages, bool allowOverwriteCorrupt = false)
        {
            lock (_ioLock)
            {
                if (LastLoadFailed && !allowOverwriteCorrupt)
                {
                    if (!_loggedRefusal)
                    {
                        _loggedRefusal = true;
                        MainWindow.Log($"[LocalCG] Save skipped to protect unreadable file: {StorePath}");
                    }
                    return;
                }

                try
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(StorePath)!);
                    var json = JsonSerializer.Serialize(pages, new JsonSerializerOptions { WriteIndented = true });
                    string tmpPath = StorePath + ".tmp";
                    File.WriteAllText(tmpPath, json);

                    if (File.Exists(StorePath))
                    {
                        File.Replace(tmpPath, StorePath, BackupPath, ignoreMetadataErrors: true);
                    }
                    else
                    {
                        File.Move(tmpPath, StorePath);
                    }

                    LastLoadFailed = false;
                    LastLoadError = "";
                }
                catch (Exception ex)
                {
                    MainWindow.Log($"[LocalCG] SavePages failed: {ex.Message}");
                }
            }
        }

        public static List<CgPage> CreateDefaultTemplates() => new()
        {
            new CgPage
            {
                Name = "News Lower Third",
                AnimationType = "SlideLeft",
                AnimationDurationMs = 450,
                Elements = new List<CgElement>
                {
                    new CgElement { Name = "BG Bar", Kind = "Rect", X = 90, Y = 855, W = 820, H = 132, FillHex = "#0F172A", GradientHex = "#1E293B", CornerRadius = 12, Opacity = 0.92, BorderHex = "#38BDF8", BorderWidth = 2 },
                    new CgElement { Name = "Accent Strip", Kind = "Rect", X = 90, Y = 855, W = 14, H = 132, FillHex = "#38BDF8", CornerRadius = 4, Opacity = 1.0 },
                    new CgElement { Name = "Speaker Name", Kind = "Text", X = 126, Y = 868, W = 760, H = 58, Text = "ALEX RIVERA", FontSize = 44, Bold = true, TextColorHex = "#FFFFFF", FillHex = "", Opacity = 1.0 },
                    new CgElement { Name = "Speaker Role", Kind = "Text", X = 126, Y = 926, W = 760, H = 48, Text = "Senior Broadcast Producer  •  Live Studio A", FontSize = 26, Bold = false, TextColorHex = "#7DD3FC", FillHex = "", Opacity = 1.0 }
                }
            },
            new CgPage
            {
                Name = "Corner LIVE + Clock Bug",
                AnimationType = "SlideDown",
                AnimationDurationMs = 350,
                Elements = new List<CgElement>
                {
                    new CgElement { Name = "LIVE Pill", Kind = "Rect", X = 1600, Y = 58, W = 120, H = 52, FillHex = "#DC2626", CornerRadius = 8, Opacity = 0.96 },
                    new CgElement { Name = "LIVE Text", Kind = "Text", X = 1600, Y = 62, W = 120, H = 44, Text = "● LIVE", FontSize = 26, Bold = true, TextAlign = "Center", TextColorHex = "#FFFFFF", FillHex = "" },
                    new CgElement { Name = "Clock Pill", Kind = "Rect", X = 1726, Y = 58, W = 138, H = 52, FillHex = "#0F172A", CornerRadius = 8, Opacity = 0.90, BorderHex = "#475569", BorderWidth = 1 },
                    new CgElement { Name = "Live Clock", Kind = "Clock", X = 1726, Y = 62, W = 138, H = 44, ClockFormat = "HH:mm:ss", FontFamily = "Consolas", FontSize = 25, Bold = true, TextAlign = "Center", TextColorHex = "#E2E8F0", FillHex = "" }
                }
            },
            new CgPage
            {
                Name = "Full-Width Breaking Banner",
                AnimationType = "WipeLeft",
                AnimationDurationMs = 500,
                Elements = new List<CgElement>
                {
                    new CgElement { Name = "Banner BG", Kind = "Rect", X = 60, Y = 910, W = 1800, H = 104, FillHex = "#0B1120", GradientHex = "#1E293B", CornerRadius = 10, Opacity = 0.94, BorderHex = "#EF4444", BorderWidth = 2 },
                    new CgElement { Name = "Badge BG", Kind = "Rect", X = 60, Y = 910, W = 310, H = 104, FillHex = "#DC2626", GradientHex = "#991B1B", CornerRadius = 10, Opacity = 1.0 },
                    new CgElement { Name = "Badge Label", Kind = "Text", X = 60, Y = 930, W = 310, H = 64, Text = "BREAKING", FontSize = 42, Bold = true, TextAlign = "Center", TextColorHex = "#FFFFFF", FillHex = "" },
                    new CgElement { Name = "Headline", Kind = "Text", X = 394, Y = 930, W = 1440, H = 64, Text = "LIVE COVERAGE CONTINUES FROM MAIN ARENA", FontSize = 40, Bold = true, TextColorHex = "#FFFFFF", FillHex = "" }
                }
            },
            new CgPage
            {
                Name = "Dual Guest Nameplates",
                AnimationType = "SlideUp",
                AnimationDurationMs = 450,
                Elements = new List<CgElement>
                {
                    new CgElement { Name = "Left Pill", Kind = "Rect", X = 80, Y = 900, W = 540, H = 84, FillHex = "#0F172A", CornerRadius = 10, Opacity = 0.90, BorderHex = "#38BDF8", BorderWidth = 2 },
                    new CgElement { Name = "Left Name", Kind = "Text", X = 100, Y = 916, W = 500, H = 52, Text = "HOST — STUDIO", FontSize = 32, Bold = true, TextAlign = "Center", TextColorHex = "#FFFFFF", FillHex = "" },
                    new CgElement { Name = "Right Pill", Kind = "Rect", X = 1300, Y = 900, W = 540, H = 84, FillHex = "#0F172A", CornerRadius = 10, Opacity = 0.90, BorderHex = "#22C55E", BorderWidth = 2 },
                    new CgElement { Name = "Right Name", Kind = "Text", X = 1320, Y = 916, W = 500, H = 52, Text = "GUEST — REMOTE", FontSize = 32, Bold = true, TextAlign = "Center", TextColorHex = "#FFFFFF", FillHex = "" }
                }
            }
        };
    }

}
