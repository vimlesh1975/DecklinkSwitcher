using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DecklinkSwitcher
{
    public sealed class CgBrandKit
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N").Substring(0, 8);
        public string Name { get; set; } = "Default Broadcast";
        public string PrimaryHex { get; set; } = "#1D4ED8";
        public string SecondaryHex { get; set; } = "#0F172A";
        public string AccentHex { get; set; } = "#38BDF8";
        public string SurfaceHex { get; set; } = "#1E293B";
        public string TextHex { get; set; } = "#FFFFFF";
        public string HeadingFont { get; set; } = "Segoe UI";
        public string BodyFont { get; set; } = "Segoe UI";
        public string LogoPath { get; set; } = "";

        public CgBrandKit Clone(string? newName = null) => new()
        {
            Id = Guid.NewGuid().ToString("N").Substring(0, 8),
            Name = newName ?? (Name + " Copy"),
            PrimaryHex = PrimaryHex,
            SecondaryHex = SecondaryHex,
            AccentHex = AccentHex,
            SurfaceHex = SurfaceHex,
            TextHex = TextHex,
            HeadingFont = HeadingFont,
            BodyFont = BodyFont,
            LogoPath = LogoPath
        };
    }

    public sealed class CgBrandKitCollection
    {
        public string ActiveKitId { get; set; } = "";
        public List<CgBrandKit> Kits { get; set; } = new();
    }

    public static class LocalCgBrandKitStore
    {
        public static readonly string[] ColorTokens =
        {
            "Brand Primary",
            "Brand Secondary",
            "Brand Accent",
            "Brand Surface",
            "Brand Text"
        };

        public static readonly string[] FontTokens =
        {
            "Brand Heading",
            "Brand Body"
        };

        public const string LogoToken = "Brand Logo";

        private static readonly object _lock = new();
        private static CgBrandKitCollection? _state;

        public static event Action? BrandKitChanged;

        public static string StorePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DecklinkSwitcher",
            "local_cg_brand_kits.json");

        public static string BackupPath => StorePath + ".bak";

        private static void EnsureLoaded()
        {
            lock (_lock)
            {
                if (_state != null) return;
                _state = TryLoad(StorePath) ?? TryLoad(BackupPath) ?? CreateDefaults();
                if (_state.Kits.Count == 0)
                    _state = CreateDefaults();
                if (string.IsNullOrWhiteSpace(_state.ActiveKitId) || !_state.Kits.Any(k => k.Id == _state.ActiveKitId))
                    _state.ActiveKitId = _state.Kits[0].Id;
            }
        }

        private static CgBrandKitCollection? TryLoad(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                string json = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(json)) return null;
                var col = JsonSerializer.Deserialize<CgBrandKitCollection>(json);
                return col != null && col.Kits != null && col.Kits.Count > 0 ? col : null;
            }
            catch { return null; }
        }

        private static CgBrandKitCollection CreateDefaults()
        {
            var broadcast = new CgBrandKit
            {
                Id = "default-broadcast",
                Name = "Broadcast Blue",
                PrimaryHex = "#1D4ED8",
                SecondaryHex = "#0F172A",
                AccentHex = "#38BDF8",
                SurfaceHex = "#1E293B",
                TextHex = "#FFFFFF",
                HeadingFont = "Segoe UI",
                BodyFont = "Segoe UI"
            };
            var news = new CgBrandKit
            {
                Id = "breaking-red",
                Name = "News Red",
                PrimaryHex = "#DC2626",
                SecondaryHex = "#111827",
                AccentHex = "#FACC15",
                SurfaceHex = "#1F2937",
                TextHex = "#FFFFFF",
                HeadingFont = "Impact",
                BodyFont = "Segoe UI"
            };
            var sports = new CgBrandKit
            {
                Id = "sports-gold",
                Name = "Sports Gold",
                PrimaryHex = "#D97706",
                SecondaryHex = "#090D16",
                AccentHex = "#22C55E",
                SurfaceHex = "#182133",
                TextHex = "#F8FAFC",
                HeadingFont = "Arial",
                BodyFont = "Segoe UI"
            };
            return new CgBrandKitCollection
            {
                ActiveKitId = broadcast.Id,
                Kits = new List<CgBrandKit> { broadcast, news, sports }
            };
        }

        public static List<CgBrandKit> GetKits()
        {
            EnsureLoaded();
            lock (_lock) return _state!.Kits;
        }

        public static CgBrandKit ActiveKit
        {
            get
            {
                EnsureLoaded();
                lock (_lock)
                {
                    return _state!.Kits.FirstOrDefault(k => k.Id == _state.ActiveKitId) ?? _state.Kits[0];
                }
            }
        }

        public static void SetActiveKit(string kitId)
        {
            EnsureLoaded();
            lock (_lock)
            {
                if (_state!.Kits.Any(k => k.Id == kitId))
                    _state.ActiveKitId = kitId;
            }
            SaveAndNotify();
        }

        public static void SaveAndNotify()
        {
            EnsureLoaded();
            lock (_lock)
            {
                try
                {
                    string dir = Path.GetDirectoryName(StorePath)!;
                    Directory.CreateDirectory(dir);
                    string json = JsonSerializer.Serialize(_state, new JsonSerializerOptions { WriteIndented = true });
                    string tmp = StorePath + ".tmp";
                    File.WriteAllText(tmp, json);
                    if (File.Exists(StorePath))
                        File.Replace(tmp, StorePath, BackupPath, ignoreMetadataErrors: true);
                    else
                        File.Move(tmp, StorePath);
                }
                catch { }
            }
            try { BrandKitChanged?.Invoke(); } catch { }
        }

        public static string ResolveColor(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return value ?? "";
            string key = value.Trim().TrimStart('@').Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();
            var kit = ActiveKit;
            return key switch
            {
                "brandprimary" => kit.PrimaryHex,
                "brandsecondary" => kit.SecondaryHex,
                "brandaccent" => kit.AccentHex,
                "brandsurface" => kit.SurfaceHex,
                "brandtext" => kit.TextHex,
                _ => value
            };
        }

        public static string ResolveFont(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "Segoe UI";
            string key = value.Trim().TrimStart('@').Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();
            var kit = ActiveKit;
            return key switch
            {
                "brandheading" => string.IsNullOrWhiteSpace(kit.HeadingFont) ? "Segoe UI" : kit.HeadingFont,
                "brandbody" => string.IsNullOrWhiteSpace(kit.BodyFont) ? "Segoe UI" : kit.BodyFont,
                _ => value
            };
        }

        public static string ResolveImage(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return value ?? "";
            string key = value.Trim().TrimStart('@').Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();
            if (key == "brandlogo")
                return ActiveKit.LogoPath ?? "";
            return value;
        }
    }

    public sealed class LocalCgBrandKitDialog : Window
    {
        private readonly ComboBox _cmbKits;
        private readonly TextBox _tbName;
        private readonly Button _btnPrimary;
        private readonly Button _btnSecondary;
        private readonly Button _btnAccent;
        private readonly Button _btnSurface;
        private readonly Button _btnText;
        private readonly ComboBox _cmbHeadingFont;
        private readonly ComboBox _cmbBodyFont;
        private readonly TextBox _tbLogo;
        private bool _updating;

        public LocalCgBrandKitDialog(Window owner)
        {
            Owner = owner;
            Title = "🎨 Brand Kit & Theme Tokens";
            Width = 520;
            Height = 475;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(18, 24, 38));
            Foreground = System.Windows.Media.Brushes.White;

            var root = new StackPanel { Margin = new Thickness(14) };

            root.Children.Add(new TextBlock
            {
                Text = "Define channel colors, fonts, and logo once. Elements referencing tokens (e.g. 'Brand Primary', 'Brand Heading', 'Brand Logo') restyle across all pages instantly when you edit or switch kits.",
                FontSize = 10.5, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10)
            });

            // Kit selector row
            var topRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            topRow.Children.Add(new TextBlock { Text = "Active Kit:", VerticalAlignment = VerticalAlignment.Center, FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 6, 0) });
            _cmbKits = new ComboBox { Width = 190, Height = 26, FontSize = 11.5, Margin = new Thickness(0, 0, 6, 0) };
            _cmbKits.SelectionChanged += (_, __) =>
            {
                if (_updating || _cmbKits.SelectedIndex < 0) return;
                var kits = LocalCgBrandKitStore.GetKits();
                if (_cmbKits.SelectedIndex < kits.Count)
                {
                    LocalCgBrandKitStore.SetActiveKit(kits[_cmbKits.SelectedIndex].Id);
                    SyncFromActive();
                }
            };
            topRow.Children.Add(_cmbKits);

            Button SmallBtn(string txt, byte r, byte g, byte b, Action act)
            {
                var btn = new Button
                {
                    Content = txt, Height = 26, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 4, 0),
                    FontSize = 10.5, Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b)),
                    Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand
                };
                btn.Click += (_, __) => act();
                return btn;
            }

            topRow.Children.Add(SmallBtn("+ New", 37, 99, 235, () =>
            {
                var kits = LocalCgBrandKitStore.GetKits();
                var k = LocalCgBrandKitStore.ActiveKit.Clone($"Channel {kits.Count + 1}");
                kits.Add(k);
                LocalCgBrandKitStore.SetActiveKit(k.Id);
                RefreshKitDropdown();
                SyncFromActive();
            }));
            topRow.Children.Add(SmallBtn("✕ Delete", 153, 27, 27, () =>
            {
                var kits = LocalCgBrandKitStore.GetKits();
                if (kits.Count <= 1) return;
                var cur = LocalCgBrandKitStore.ActiveKit;
                kits.Remove(cur);
                LocalCgBrandKitStore.SetActiveKit(kits[0].Id);
                RefreshKitDropdown();
                SyncFromActive();
            }));
            root.Children.Add(topRow);

            // Kit Name
            var nameRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            nameRow.Children.Add(new TextBlock { Text = "Kit Name:", Width = 115, VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Foreground = System.Windows.Media.Brushes.LightGray });
            _tbName = new TextBox
            {
                Height = 25, FontSize = 11.5, Padding = new Thickness(6, 2, 6, 2),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(12, 16, 25)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85))
            };
            _tbName.TextChanged += (_, __) =>
            {
                if (_updating) return;
                LocalCgBrandKitStore.ActiveKit.Name = _tbName.Text;
                LocalCgBrandKitStore.SaveAndNotify();
                RefreshKitDropdown();
            };
            nameRow.Children.Add(_tbName);
            root.Children.Add(nameRow);

            // Color pickers
            Button AddColorPicker(string label, Func<string> getter, Action<string> setter)
            {
                var dp = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                dp.Children.Add(new TextBlock { Text = label, Width = 115, VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Foreground = System.Windows.Media.Brushes.LightGray });
                var btn = new Button { Height = 24, FontSize = 11, FontWeight = FontWeights.SemiBold, BorderThickness = new Thickness(1), BorderBrush = System.Windows.Media.Brushes.Gray, Cursor = Cursors.Hand };
                btn.Click += (_, __) =>
                {
                    using var cd = new System.Windows.Forms.ColorDialog { FullOpen = true, AnyColor = true };
                    try { cd.Color = ColorTranslator.FromHtml(getter()); } catch { }
                    if (cd.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    {
                        string hex = $"#{cd.Color.R:X2}{cd.Color.G:X2}{cd.Color.B:X2}";
                        setter(hex);
                        LocalCgBrandKitStore.SaveAndNotify();
                        SyncFromActive();
                    }
                };
                dp.Children.Add(btn);
                root.Children.Add(dp);
                return btn;
            }

            _btnPrimary = AddColorPicker("Brand Primary:", () => LocalCgBrandKitStore.ActiveKit.PrimaryHex, v => LocalCgBrandKitStore.ActiveKit.PrimaryHex = v);
            _btnSecondary = AddColorPicker("Brand Secondary:", () => LocalCgBrandKitStore.ActiveKit.SecondaryHex, v => LocalCgBrandKitStore.ActiveKit.SecondaryHex = v);
            _btnAccent = AddColorPicker("Brand Accent:", () => LocalCgBrandKitStore.ActiveKit.AccentHex, v => LocalCgBrandKitStore.ActiveKit.AccentHex = v);
            _btnSurface = AddColorPicker("Brand Surface:", () => LocalCgBrandKitStore.ActiveKit.SurfaceHex, v => LocalCgBrandKitStore.ActiveKit.SurfaceHex = v);
            _btnText = AddColorPicker("Brand Text:", () => LocalCgBrandKitStore.ActiveKit.TextHex, v => LocalCgBrandKitStore.ActiveKit.TextHex = v);

            // Font pickers
            ComboBox AddFontPicker(string label, Action<string> setter)
            {
                var dp = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                dp.Children.Add(new TextBlock { Text = label, Width = 115, VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Foreground = System.Windows.Media.Brushes.LightGray });
                var cmb = new ComboBox { Height = 25, FontSize = 11, IsEditable = true };
                foreach (var f in LocalCgRenderer.InstalledFontNames) cmb.Items.Add(f);
                cmb.SelectionChanged += (_, __) =>
                {
                    if (_updating || cmb.SelectedItem is not string chosen) return;
                    setter(chosen);
                    LocalCgBrandKitStore.SaveAndNotify();
                };
                cmb.LostFocus += (_, __) =>
                {
                    if (_updating || string.IsNullOrWhiteSpace(cmb.Text)) return;
                    setter(cmb.Text.Trim());
                    LocalCgBrandKitStore.SaveAndNotify();
                };
                dp.Children.Add(cmb);
                root.Children.Add(dp);
                return cmb;
            }

            _cmbHeadingFont = AddFontPicker("Brand Heading:", v => LocalCgBrandKitStore.ActiveKit.HeadingFont = v);
            _cmbBodyFont = AddFontPicker("Brand Body:", v => LocalCgBrandKitStore.ActiveKit.BodyFont = v);

            // Brand Logo
            var logoRow = new DockPanel { Margin = new Thickness(0, 2, 0, 12) };
            logoRow.Children.Add(new TextBlock { Text = "Brand Logo:", Width = 115, VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Foreground = System.Windows.Media.Brushes.LightGray });
            var btnBrowseLogo = SmallBtn("Browse...", 51, 65, 85, () =>
            {
                var ofd = new Microsoft.Win32.OpenFileDialog { Filter = "Images (*.png;*.jpg;*.bmp)|*.png;*.jpg;*.bmp|All Files (*.*)|*.*" };
                if (ofd.ShowDialog(this) == true)
                {
                    LocalCgBrandKitStore.ActiveKit.LogoPath = ofd.FileName;
                    _tbLogo.Text = ofd.FileName;
                    LocalCgBrandKitStore.SaveAndNotify();
                }
            });
            DockPanel.SetDock(btnBrowseLogo, Dock.Right);
            logoRow.Children.Add(btnBrowseLogo);
            _tbLogo = new TextBox
            {
                Height = 25, FontSize = 11, Padding = new Thickness(5, 2, 5, 2), Margin = new Thickness(0, 0, 6, 0),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(12, 16, 25)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85))
            };
            _tbLogo.TextChanged += (_, __) =>
            {
                if (_updating) return;
                LocalCgBrandKitStore.ActiveKit.LogoPath = _tbLogo.Text.Trim();
                LocalCgBrandKitStore.SaveAndNotify();
            };
            logoRow.Children.Add(_tbLogo);
            root.Children.Add(logoRow);

            var btnClose = SmallBtn("Done", 22, 101, 52, () => Close());
            btnClose.Width = 90;
            btnClose.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
            root.Children.Add(btnClose);

            Content = root;
            RefreshKitDropdown();
            SyncFromActive();
        }

        private void RefreshKitDropdown()
        {
            _updating = true;
            try
            {
                var kits = LocalCgBrandKitStore.GetKits();
                string activeId = LocalCgBrandKitStore.ActiveKit.Id;
                _cmbKits.Items.Clear();
                int sel = 0;
                for (int i = 0; i < kits.Count; i++)
                {
                    _cmbKits.Items.Add(kits[i].Name);
                    if (kits[i].Id == activeId) sel = i;
                }
                _cmbKits.SelectedIndex = sel;
            }
            finally { _updating = false; }
        }

        private static void PaintSwatch(Button btn, string hex)
        {
            btn.Content = hex;
            try
            {
                var mc = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
                btn.Background = new SolidColorBrush(mc);
                double lum = 0.299 * mc.R + 0.587 * mc.G + 0.114 * mc.B;
                btn.Foreground = lum > 155 ? System.Windows.Media.Brushes.Black : System.Windows.Media.Brushes.White;
            }
            catch
            {
                btn.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59));
                btn.Foreground = System.Windows.Media.Brushes.White;
            }
        }

        private void SyncFromActive()
        {
            _updating = true;
            try
            {
                var k = LocalCgBrandKitStore.ActiveKit;
                _tbName.Text = k.Name;
                PaintSwatch(_btnPrimary, k.PrimaryHex);
                PaintSwatch(_btnSecondary, k.SecondaryHex);
                PaintSwatch(_btnAccent, k.AccentHex);
                PaintSwatch(_btnSurface, k.SurfaceHex);
                PaintSwatch(_btnText, k.TextHex);
                _cmbHeadingFont.Text = k.HeadingFont;
                _cmbBodyFont.Text = k.BodyFont;
                _tbLogo.Text = k.LogoPath;
            }
            finally { _updating = false; }
        }
    }
}

