using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Instant 1080p Still-Store / Frame Grabber window. Captures crisp 1920x1080 PNG stills from PGM
    /// into %AppData%\DecklinkSwitcher\Stills and lets operators browse, copy, open, or send stills to a Slide Deck.
    /// </summary>
    public sealed class StillStoreWindow : Window
    {
        public static string StillsFolderPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "DecklinkSwitcher",
            "Stills");

        private readonly Func<string?> _grabStillPng;
        private readonly Action<string>? _sendToSlideDeck;
        private readonly WrapPanel _gallery;
        private readonly TextBlock _txtStatus;

        public StillStoreWindow(Func<string?> grabStillPng, Action<string>? sendToSlideDeck = null)
        {
            _grabStillPng = grabStillPng;
            _sendToSlideDeck = sendToSlideDeck;

            Title = "📸 Instant Still-Store / Frame Grabber";
            Width = 820;
            Height = 560;
            MinWidth = 620;
            MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(15, 20, 30));
            Foreground = System.Windows.Media.Brushes.White;

            var root = new DockPanel { Margin = new Thickness(12) };

            var topBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            Button MakeBtn(string label, byte r, byte g, byte b, RoutedEventHandler onClick)
            {
                var btn = new Button
                {
                    Content = label,
                    Height = 30,
                    Padding = new Thickness(12, 0, 12, 0),
                    Margin = new Thickness(0, 0, 8, 4),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b)),
                    Foreground = System.Windows.Media.Brushes.White,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand
                };
                btn.Click += onClick;
                return btn;
            }

            topBar.Children.Add(MakeBtn("📸 Grab PGM Still (1080p PNG)", 22, 163, 74, (_, __) => GrabNow()));
            topBar.Children.Add(MakeBtn("📑 Open Stills in Slide Deck", 14, 116, 144, (_, __) =>
            {
                Directory.CreateDirectory(StillsFolderPath);
                _sendToSlideDeck?.Invoke(StillsFolderPath);
            }));
            topBar.Children.Add(MakeBtn("📁 Open Folder", 51, 65, 85, (_, __) =>
            {
                Directory.CreateDirectory(StillsFolderPath);
                try { Process.Start(new ProcessStartInfo(StillsFolderPath) { UseShellExecute = true }); } catch { }
            }));
            topBar.Children.Add(MakeBtn("↻ Refresh", 51, 65, 85, (_, __) => ReloadGallery()));

            _txtStatus = new TextBlock
            {
                Text = "Ready — click Grab PGM Still to snapshot live Program output.",
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11,
                Margin = new Thickness(6, 0, 0, 4)
            };
            topBar.Children.Add(_txtStatus);

            DockPanel.SetDock(topBar, Dock.Top);
            root.Children.Add(topBar);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(11, 15, 24)),
                Padding = new Thickness(8)
            };
            _gallery = new WrapPanel { Orientation = Orientation.Horizontal };
            scroll.Content = _gallery;
            root.Children.Add(new Border
            {
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(42, 52, 74)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Child = scroll
            });

            Content = root;
            ReloadGallery();
        }

        public void GrabNow()
        {
            string? path = _grabStillPng();
            if (!string.IsNullOrWhiteSpace(path))
            {
                _txtStatus.Text = $"Saved: {Path.GetFileName(path)}";
                ReloadGallery();
            }
            else
            {
                _txtStatus.Text = "No active PGM frame available to capture.";
            }
        }

        public static unsafe string? SaveUyvy1080AsPng(byte[]? uyvy1080)
        {
            if (uyvy1080 == null || uyvy1080.Length < 1920 * 1080 * 2) return null;
            Directory.CreateDirectory(StillsFolderPath);
            string filePath = Path.Combine(StillsFolderPath, $"Still_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");

            byte[] bgra = new byte[1920 * 1080 * 4];
            SourceManager.ConvertUyvy1080ToBgra1080(uyvy1080, bgra);

            using var bmp = new Bitmap(1920, 1080, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new Rectangle(0, 0, 1920, 1080), ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try { System.Runtime.InteropServices.Marshal.Copy(bgra, 0, data.Scan0, bgra.Length); }
            finally { bmp.UnlockBits(data); }
            bmp.Save(filePath, ImageFormat.Png);
            return filePath;
        }

        private void ReloadGallery()
        {
            _gallery.Children.Clear();
            Directory.CreateDirectory(StillsFolderPath);
            var files = Directory.EnumerateFiles(StillsFolderPath, "*.png")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Take(60)
                .ToList();

            if (files.Count == 0)
            {
                _gallery.Children.Add(new TextBlock
                {
                    Text = "No stills captured yet. Click '📸 Grab PGM Still' above.",
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                    Margin = new Thickness(12),
                    FontSize = 12
                });
                return;
            }

            foreach (var f in files)
            {
                string filePath = f;
                var card = new Border
                {
                    Width = 182,
                    Margin = new Thickness(5),
                    Padding = new Thickness(6),
                    CornerRadius = new CornerRadius(6),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 29, 44)),
                    BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(45, 58, 84)),
                    BorderThickness = new Thickness(1)
                };
                var sp = new StackPanel();
                var img = new System.Windows.Controls.Image
                {
                    Width = 168,
                    Height = 95,
                    Stretch = Stretch.Uniform,
                    Cursor = Cursors.Hand,
                    ToolTip = "Double-click to open full size"
                };
                try
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.DecodePixelWidth = 240;
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.UriSource = new Uri(filePath);
                    bi.EndInit();
                    bi.Freeze();
                    img.Source = bi;
                }
                catch { }
                img.MouseLeftButtonDown += (_, e) =>
                {
                    if (e.ClickCount == 2)
                    {
                        try { Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true }); } catch { }
                    }
                };
                sp.Children.Add(img);
                sp.Children.Add(new TextBlock
                {
                    Text = Path.GetFileName(filePath),
                    FontSize = 10,
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(203, 213, 225)),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 4, 0, 4)
                });
                var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                var btnCopy = new Button
                {
                    Content = "Copy",
                    Height = 20,
                    Padding = new Thickness(6, 0, 6, 0),
                    FontSize = 9.5,
                    Margin = new Thickness(0, 0, 4, 0),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand
                };
                btnCopy.Click += (_, __) => { try { Clipboard.SetText(filePath); _txtStatus.Text = "Copied path to clipboard."; } catch { } };
                var btnDel = new Button
                {
                    Content = "✕",
                    Width = 22,
                    Height = 20,
                    FontSize = 9.5,
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(127, 29, 29)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand
                };
                btnDel.Click += (_, __) => { try { File.Delete(filePath); ReloadGallery(); } catch { } };
                actions.Children.Add(btnCopy);
                actions.Children.Add(btnDel);
                sp.Children.Add(actions);

                card.Child = sp;
                _gallery.Children.Add(card);
            }
        }
    }
}
