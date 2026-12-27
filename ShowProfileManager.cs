using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace DecklinkSwitcher
{
    public sealed class ShowProfileMeta
    {
        public string Name { get; set; } = "Default";
        public string Notes { get; set; } = "";
        public DateTime SavedUtc { get; set; } = DateTime.UtcNow;
        public string FolderName { get; set; } = "";
    }

    /// <summary>
    /// Saves, loads, renames, exports, and imports complete studio Show Profiles
    /// bundling AppSettings (sources, Multi-Box, audio mix, outputs), Local CG pages, and Brand Kits.
    /// </summary>
    public static class ShowProfileManager
    {
        public static string AppDataRoot => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DecklinkSwitcher");

        public static string ProfilesRoot => Path.Combine(AppDataRoot, "ShowProfiles");

        private static readonly string[] BundledFiles =
        {
            "decklink_switcher_settings.json",
            "local_cg_pages.json",
            "local_cg_brand_kits.json"
        };

        public static string MakeSafeFolderName(string name)
        {
            string trimmed = (name ?? "").Trim();
            if (string.IsNullOrEmpty(trimmed)) trimmed = "Show";
            var invalid = Path.GetInvalidFileNameChars();
            string cleaned = new string(trimmed.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim('.', ' ');
            return string.IsNullOrEmpty(cleaned) ? "Show" : cleaned;
        }

        public static List<ShowProfileMeta> ListProfiles()
        {
            var list = new List<ShowProfileMeta>();
            try
            {
                if (!Directory.Exists(ProfilesRoot)) return list;
                foreach (var dir in Directory.GetDirectories(ProfilesRoot))
                {
                    string folderName = Path.GetFileName(dir);
                    if (folderName.StartsWith("_", StringComparison.Ordinal)) continue; // skip internal backup folder
                    string metaPath = Path.Combine(dir, "profile.json");
                    ShowProfileMeta? meta = null;
                    if (File.Exists(metaPath))
                    {
                        try { meta = JsonSerializer.Deserialize<ShowProfileMeta>(File.ReadAllText(metaPath)); } catch { }
                    }
                    meta ??= new ShowProfileMeta
                    {
                        Name = folderName,
                        SavedUtc = Directory.GetLastWriteTimeUtc(dir)
                    };
                    meta.FolderName = folderName;
                    if (string.IsNullOrWhiteSpace(meta.Name)) meta.Name = folderName;
                    list.Add(meta);
                }
            }
            catch { }
            return list.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static ShowProfileMeta SaveProfile(string displayName, string notes = "", string? existingFolderName = null)
        {
            Directory.CreateDirectory(ProfilesRoot);
            string name = string.IsNullOrWhiteSpace(displayName) ? "Untitled Show" : displayName.Trim();
            string folder = !string.IsNullOrWhiteSpace(existingFolderName)
                ? existingFolderName
                : MakeSafeFolderName(name);
            string targetDir = Path.Combine(ProfilesRoot, folder);
            Directory.CreateDirectory(targetDir);

            // Persist active profile name inside settings before snapshotting
            var settings = AppSettings.Load();
            settings.ActiveShowProfileName = name;
            settings.Save();

            foreach (var file in BundledFiles)
            {
                string src = Path.Combine(AppDataRoot, file);
                string dst = Path.Combine(targetDir, file);
                if (File.Exists(src))
                    File.Copy(src, dst, overwrite: true);
            }

            var meta = new ShowProfileMeta
            {
                Name = name,
                Notes = notes ?? "",
                SavedUtc = DateTime.UtcNow,
                FolderName = folder
            };
            File.WriteAllText(Path.Combine(targetDir, "profile.json"),
                JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true }));
            return meta;
        }

        public static bool LoadProfileToActiveConfig(string folderName, out string loadedName, out string error)
        {
            loadedName = folderName;
            error = "";
            string srcDir = Path.Combine(ProfilesRoot, folderName);
            if (!Directory.Exists(srcDir))
            {
                error = "Show profile folder was not found.";
                return false;
            }

            try
            {
                // Safety backup of current live config before overwriting
                string backupDir = Path.Combine(ProfilesRoot, "_LastBeforeSwitch");
                Directory.CreateDirectory(backupDir);
                foreach (var file in BundledFiles)
                {
                    string cur = Path.Combine(AppDataRoot, file);
                    if (File.Exists(cur))
                        File.Copy(cur, Path.Combine(backupDir, file), overwrite: true);
                }

                string metaPath = Path.Combine(srcDir, "profile.json");
                if (File.Exists(metaPath))
                {
                    try
                    {
                        var meta = JsonSerializer.Deserialize<ShowProfileMeta>(File.ReadAllText(metaPath));
                        if (meta != null && !string.IsNullOrWhiteSpace(meta.Name))
                            loadedName = meta.Name;
                    }
                    catch { }
                }

                Directory.CreateDirectory(AppDataRoot);
                foreach (var file in BundledFiles)
                {
                    string src = Path.Combine(srcDir, file);
                    string dst = Path.Combine(AppDataRoot, file);
                    if (File.Exists(src))
                    {
                        string tmp = dst + ".tmp";
                        File.Copy(src, tmp, overwrite: true);
                        if (File.Exists(dst))
                            File.Replace(tmp, dst, dst + ".bak", ignoreMetadataErrors: true);
                        else
                            File.Move(tmp, dst);
                    }
                }

                var loadedSettings = AppSettings.Load();
                loadedSettings.ActiveShowProfileName = loadedName;
                loadedSettings.Save();
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static void DeleteProfile(string folderName)
        {
            string dir = Path.Combine(ProfilesRoot, folderName);
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }

        public static ShowProfileMeta? RenameProfile(string folderName, string newDisplayName)
        {
            string dir = Path.Combine(ProfilesRoot, folderName);
            if (!Directory.Exists(dir) || string.IsNullOrWhiteSpace(newDisplayName)) return null;
            string metaPath = Path.Combine(dir, "profile.json");
            ShowProfileMeta meta = File.Exists(metaPath)
                ? (JsonSerializer.Deserialize<ShowProfileMeta>(File.ReadAllText(metaPath)) ?? new ShowProfileMeta())
                : new ShowProfileMeta();
            meta.Name = newDisplayName.Trim();
            meta.FolderName = folderName;
            File.WriteAllText(metaPath, JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true }));
            return meta;
        }

        public static void ExportProfileZip(string folderName, string zipPath)
        {
            string dir = Path.Combine(ProfilesRoot, folderName);
            if (!Directory.Exists(dir)) throw new DirectoryNotFoundException("Show profile folder not found.");
            if (File.Exists(zipPath)) File.Delete(zipPath);
            ZipFile.CreateFromDirectory(dir, zipPath, CompressionLevel.Optimal, includeBaseDirectory: false);
        }

        public static ShowProfileMeta ImportProfileZip(string zipPath)
        {
            Directory.CreateDirectory(ProfilesRoot);
            string tempDir = Path.Combine(ProfilesRoot, "_import_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                ZipFile.ExtractToDirectory(zipPath, tempDir);
                string metaPath = Path.Combine(tempDir, "profile.json");
                ShowProfileMeta meta = File.Exists(metaPath)
                    ? (JsonSerializer.Deserialize<ShowProfileMeta>(File.ReadAllText(metaPath)) ?? new ShowProfileMeta())
                    : new ShowProfileMeta { Name = Path.GetFileNameWithoutExtension(zipPath) };

                if (string.IsNullOrWhiteSpace(meta.Name))
                    meta.Name = Path.GetFileNameWithoutExtension(zipPath);

                string folder = MakeSafeFolderName(meta.Name);
                string destDir = Path.Combine(ProfilesRoot, folder);
                if (Directory.Exists(destDir))
                {
                    folder = folder + "_" + DateTime.Now.ToString("HHmmss");
                    destDir = Path.Combine(ProfilesRoot, folder);
                }
                Directory.Move(tempDir, destDir);
                meta.FolderName = folder;
                File.WriteAllText(Path.Combine(destDir, "profile.json"),
                    JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true }));
                return meta;
            }
            catch
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
                throw;
            }
        }
    }

    public sealed class ShowProfileManagerWindow : Window
    {
        private readonly Action _saveCurrentAppSettings;
        private readonly Action<string> _switchToProfileFolder;
        private readonly Func<List<string>> _getActiveLiveOutputs;
        private readonly ListBox _lstProfiles;
        private readonly TextBox _tbName;
        private readonly TextBox _tbNotes;
        private List<ShowProfileMeta> _profiles = new();

        public ShowProfileManagerWindow(Window owner, Action saveCurrentAppSettings, Action<string> switchToProfileFolder, Func<List<string>>? getActiveLiveOutputs = null)
        {
            Owner = owner;
            _saveCurrentAppSettings = saveCurrentAppSettings;
            _switchToProfileFolder = switchToProfileFolder;
            _getActiveLiveOutputs = getActiveLiveOutputs ?? (() => new List<string>());

            Title = "🎬 Show Profiles — Studio Setup Manager";
            Width = 560;
            Height = 460;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            Background = new SolidColorBrush(Color.FromRgb(16, 22, 34));
            Foreground = Brushes.White;

            var root = new DockPanel { Margin = new Thickness(14) };

            var desc = new TextBlock
            {
                Text = "Save and switch complete studio setups (DeckLink I/O, sources, Multi-Box scenes, Brand Kit, Local CG pages, audio mix, and output settings).",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            };
            DockPanel.SetDock(desc, Dock.Top);
            root.Children.Add(desc);

            var activeLive = _getActiveLiveOutputs();
            bool isLive = activeLive.Count > 0;
            if (isLive)
            {
                var liveBanner = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(127, 29, 29)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(239, 68, 68)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 0, 0, 10),
                    Child = new TextBlock
                    {
                        Text = $"⛔ ON AIR GUARD: Loading a Show Profile is disabled while live ({string.Join(", ", activeLive)}). You can still save, update, export, or import shows.",
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = Brushes.White,
                        TextWrapping = TextWrapping.Wrap
                    }
                };
                DockPanel.SetDock(liveBanner, Dock.Top);
                root.Children.Add(liveBanner);
            }

            // Save New Show row
            var saveCard = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(23, 31, 48)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var saveStack = new StackPanel();
            var nameRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            nameRow.Children.Add(new TextBlock { Text = "Show Name:", Width = 84, VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Foreground = Brushes.LightGray });
            var btnSaveNew = MakeBtn("💾 Save Current As", 37, 99, 235, () =>
            {
                string name = _tbName.Text.Trim();
                if (string.IsNullOrWhiteSpace(name))
                {
                    MessageBox.Show(this, "Enter a show name (e.g. News, Podcast, Sports).", "Show Profiles", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                _saveCurrentAppSettings();
                ShowProfileManager.SaveProfile(name, _tbNotes.Text.Trim());
                RefreshList();
            });
            DockPanel.SetDock(btnSaveNew, Dock.Right);
            nameRow.Children.Add(btnSaveNew);
            _tbName = new TextBox
            {
                Height = 26, FontSize = 11.5, Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(0, 0, 6, 0),
                Background = new SolidColorBrush(Color.FromRgb(12, 16, 25)), Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
                Text = AppSettings.Load().ActiveShowProfileName
            };
            nameRow.Children.Add(_tbName);
            saveStack.Children.Add(nameRow);

            var notesRow = new DockPanel();
            notesRow.Children.Add(new TextBlock { Text = "Notes:", Width = 84, VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Foreground = Brushes.LightGray });
            _tbNotes = new TextBox
            {
                Height = 24, FontSize = 11, Padding = new Thickness(6, 2, 6, 2),
                Background = new SolidColorBrush(Color.FromRgb(12, 16, 25)), Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85))
            };
            notesRow.Children.Add(_tbNotes);
            saveStack.Children.Add(notesRow);
            saveCard.Child = saveStack;
            DockPanel.SetDock(saveCard, Dock.Top);
            root.Children.Add(saveCard);

            // Bottom action buttons
            var bottomBar = new WrapPanel { Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            var btnLoad = MakeBtn("▶ Load & Switch Show", 22, 163, 74, LoadSelected);
            if (isLive)
            {
                btnLoad.IsEnabled = false;
                btnLoad.Opacity = 0.45;
                btnLoad.ToolTip = $"Disabled while live: {string.Join(", ", activeLive)}";
            }
            bottomBar.Children.Add(btnLoad);
            bottomBar.Children.Add(MakeBtn("↻ Update Selected", 14, 116, 144, () =>
            {
                var sel = GetSelected();
                if (sel == null) return;
                _saveCurrentAppSettings();
                ShowProfileManager.SaveProfile(sel.Name, string.IsNullOrWhiteSpace(_tbNotes.Text) ? sel.Notes : _tbNotes.Text.Trim(), sel.FolderName);
                RefreshList();
            }));
            bottomBar.Children.Add(MakeBtn("📦 Export .zip", 51, 65, 85, () =>
            {
                var sel = GetSelected();
                if (sel == null) return;
                var sfd = new Microsoft.Win32.SaveFileDialog
                {
                    FileName = $"{ShowProfileManager.MakeSafeFolderName(sel.Name)}.dlshow.zip",
                    Filter = "DecklinkSwitcher Show Bundle (*.dlshow.zip)|*.dlshow.zip|ZIP Files (*.zip)|*.zip"
                };
                if (sfd.ShowDialog(this) == true)
                {
                    ShowProfileManager.ExportProfileZip(sel.FolderName, sfd.FileName);
                    MessageBox.Show(this, $"Exported '{sel.Name}' to:\n{sfd.FileName}", "Show Exported", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }));
            bottomBar.Children.Add(MakeBtn("📂 Import .zip", 51, 65, 85, () =>
            {
                var ofd = new Microsoft.Win32.OpenFileDialog
                {
                    Filter = "DecklinkSwitcher Show Bundle (*.dlshow.zip;*.zip)|*.dlshow.zip;*.zip|All Files (*.*)|*.*"
                };
                if (ofd.ShowDialog(this) == true)
                {
                    try
                    {
                        ShowProfileManager.ImportProfileZip(ofd.FileName);
                        RefreshList();
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(this, $"Import failed:\n{ex.Message}", "Import Show", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
            }));
            bottomBar.Children.Add(MakeBtn("✕ Delete", 153, 27, 27, () =>
            {
                var sel = GetSelected();
                if (sel == null) return;
                if (MessageBox.Show(this, $"Delete show profile '{sel.Name}'?", "Delete Show", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    return;
                ShowProfileManager.DeleteProfile(sel.FolderName);
                RefreshList();
            }));
            bottomBar.Children.Add(MakeBtn("Close", 71, 85, 105, () => Close()));
            DockPanel.SetDock(bottomBar, Dock.Bottom);
            root.Children.Add(bottomBar);

            // Profile list
            _lstProfiles = new ListBox
            {
                Background = new SolidColorBrush(Color.FromRgb(12, 16, 25)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                FontSize = 12
            };
            _lstProfiles.SelectionChanged += (_, __) =>
            {
                var sel = GetSelected();
                if (sel != null)
                {
                    _tbName.Text = sel.Name;
                    _tbNotes.Text = sel.Notes;
                }
            };
            _lstProfiles.MouseDoubleClick += (_, __) => LoadSelected();
            root.Children.Add(_lstProfiles);

            Content = root;
            RefreshList();
        }

        private ShowProfileMeta? GetSelected()
            => (_lstProfiles.SelectedIndex >= 0 && _lstProfiles.SelectedIndex < _profiles.Count)
                ? _profiles[_lstProfiles.SelectedIndex]
                : null;

        private void LoadSelected()
        {
            var sel = GetSelected();
            if (sel == null) return;
            var live = _getActiveLiveOutputs();
            if (live.Count > 0)
            {
                MessageBox.Show(this,
                    $"Cannot switch Show Profiles while live outputs are active:\n\n  • {string.Join("\n  • ", live)}\n\nStop all active streams, recordings, and replay buffers first.",
                    "Show Profile Switch Blocked (On Air)",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }
            Close();
            _switchToProfileFolder(sel.FolderName);
        }

        private void RefreshList()
        {
            _profiles = ShowProfileManager.ListProfiles();
            string active = AppSettings.Load().ActiveShowProfileName ?? "";
            _lstProfiles.Items.Clear();
            foreach (var p in _profiles)
            {
                bool isActive = string.Equals(p.Name, active, StringComparison.OrdinalIgnoreCase);
                string notePart = string.IsNullOrWhiteSpace(p.Notes) ? "" : $"  —  {p.Notes}";
                string stamp = p.SavedUtc.ToLocalTime().ToString("dd MMM HH:mm");
                _lstProfiles.Items.Add(new ListBoxItem
                {
                    Content = $"{(isActive ? "● " : "   ")}{p.Name}   ({stamp}){notePart}",
                    FontWeight = isActive ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = isActive ? new SolidColorBrush(Color.FromRgb(74, 222, 128)) : Brushes.White,
                    Padding = new Thickness(6, 5, 6, 5)
                });
            }
        }

        private static Button MakeBtn(string text, byte r, byte g, byte b, Action click)
        {
            var btn = new Button
            {
                Content = text,
                Height = 28,
                Padding = new Thickness(9, 0, 9, 0),
                Margin = new Thickness(0, 0, 5, 4),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Background = new SolidColorBrush(Color.FromRgb(r, g, b)),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            btn.Click += (_, __) => click();
            return btn;
        }
    }
}

