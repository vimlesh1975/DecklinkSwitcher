using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;

namespace DecklinkSwitcher
{
    public sealed class SpreadsheetRowItem
    {
        public int RowNumber { get; set; }
        public string Title { get; set; } = "";
        public string Subtitle { get; set; } = "";
        public string Ticker { get; set; } = "";
        public string Location { get; set; } = "";
    }

    internal static class SpreadsheetDataLoader
    {
        private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };

        public static string NormalizeGoogleSheetUrl(string input)
        {
            string url = (input ?? "").Trim();
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return url;

            // Convert standard Google Sheets URL to direct CSV export URL
            // e.g. https://docs.google.com/spreadsheets/d/<ID>/edit#gid=12345
            var m = Regex.Match(url, @"docs\.google\.com/spreadsheets/d/([a-zA-Z0-9_-]+)", RegexOptions.IgnoreCase);
            if (m.Success && !url.Contains("format=csv", StringComparison.OrdinalIgnoreCase) && !url.Contains("output=csv", StringComparison.OrdinalIgnoreCase))
            {
                string id = m.Groups[1].Value;
                var gidMatch = Regex.Match(url, @"[#&?]gid=(\d+)");
                string gidParam = gidMatch.Success ? $"&gid={gidMatch.Groups[1].Value}" : "";
                return $"https://docs.google.com/spreadsheets/d/{id}/export?format=csv{gidParam}";
            }
            return url;
        }

        public static async Task<List<SpreadsheetRowItem>> LoadAsync(string pathOrUrl)
        {
            string src = (pathOrUrl ?? "").Trim();
            if (string.IsNullOrWhiteSpace(src))
                throw new InvalidOperationException("Enter a CSV file path or Google Sheet URL.");

            string csvText;
            if (src.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                string fetchUrl = NormalizeGoogleSheetUrl(src);
                csvText = await _http.GetStringAsync(fetchUrl);
            }
            else
            {
                if (!File.Exists(src))
                    throw new FileNotFoundException("CSV file not found.", src);
                using var fs = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                csvText = await sr.ReadToEndAsync();
            }

            return ParseCsv(csvText);
        }

        public static List<SpreadsheetRowItem> ParseCsv(string csvText)
        {
            var rawRows = ParseRawCsvRows(csvText ?? "");
            var items = new List<SpreadsheetRowItem>();
            if (rawRows.Count == 0) return items;

            // Detect header row if column names look like headers
            int titleCol = 0, subCol = 1, tickerCol = 2, locCol = 3;
            int startRow = 0;

            var first = rawRows[0];
            bool hasHeader = first.Any(c =>
            {
                string h = c.Trim().ToLowerInvariant();
                return h is "title" or "name" or "speaker" or "line1" or "line 1"
                    or "subtitle" or "role" or "designation" or "line2" or "line 2"
                    or "ticker" or "headline" or "news" or "breaking"
                    or "location" or "city" or "place";
            });

            if (hasHeader)
            {
                startRow = 1;
                titleCol = -1; subCol = -1; tickerCol = -1; locCol = -1;
                for (int i = 0; i < first.Count; i++)
                {
                    string h = first[i].Trim().ToLowerInvariant();
                    if (titleCol < 0 && (h is "title" or "name" or "speaker" or "line1" or "line 1" or "heading"))
                        titleCol = i;
                    else if (subCol < 0 && (h is "subtitle" or "role" or "designation" or "line2" or "line 2" or "description"))
                        subCol = i;
                    else if (tickerCol < 0 && (h is "ticker" or "headline" or "news" or "breaking" or "scroll"))
                        tickerCol = i;
                    else if (locCol < 0 && (h is "location" or "city" or "place"))
                        locCol = i;
                }
                if (titleCol < 0) titleCol = 0;
                if (subCol < 0 && first.Count > 1 && titleCol != 1) subCol = 1;
            }

            int num = 1;
            for (int r = startRow; r < rawRows.Count; r++)
            {
                var cols = rawRows[r];
                string Get(int idx) => (idx >= 0 && idx < cols.Count) ? cols[idx].Trim() : "";

                string t = Get(titleCol);
                string s = Get(subCol);
                string tk = Get(tickerCol);
                string loc = Get(locCol);

                if (string.IsNullOrWhiteSpace(t) && string.IsNullOrWhiteSpace(s) && string.IsNullOrWhiteSpace(tk) && string.IsNullOrWhiteSpace(loc))
                    continue;

                items.Add(new SpreadsheetRowItem
                {
                    RowNumber = num++,
                    Title = t,
                    Subtitle = s,
                    Ticker = string.IsNullOrWhiteSpace(tk) ? (string.IsNullOrWhiteSpace(s) ? t : $"{t} — {s}") : tk,
                    Location = loc
                });
            }

            return items;
        }

        private static List<List<string>> ParseRawCsvRows(string text)
        {
            var rows = new List<List<string>>();
            var row = new List<string>();
            var field = new StringBuilder();
            bool inQuotes = false;

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"')
                        {
                            field.Append('"');
                            i++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        field.Append(c);
                    }
                }
                else
                {
                    if (c == '"')
                    {
                        inQuotes = true;
                    }
                    else if (c == ',')
                    {
                        row.Add(field.ToString());
                        field.Clear();
                    }
                    else if (c == '\r' || c == '\n')
                    {
                        if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                        row.Add(field.ToString());
                        field.Clear();
                        rows.Add(row);
                        row = new List<string>();
                    }
                    else
                    {
                        field.Append(c);
                    }
                }
            }

            if (field.Length > 0 || row.Count > 0)
            {
                row.Add(field.ToString());
                rows.Add(row);
            }

            return rows;
        }
    }

    public sealed class DataSourceWindow : Window
    {
        private readonly MainWindow _main;
        private readonly TextBox _txtSource;
        private readonly ComboBox _cmbRefresh;
        private readonly TextBlock _txtStatus;
        private readonly DataGrid _grid;
        private readonly CheckBox _chkDriveL3;
        private readonly CheckBox _chkAutoShowL3;
        private readonly CheckBox _chkDriveLoc;
        private readonly CheckBox _chkClickIsLive;
        private readonly ObservableCollection<SpreadsheetRowItem> _rows = new();
        private readonly DispatcherTimer _refreshTimer = new();
        private bool _suppressSelectionPush;

        public DataSourceWindow(MainWindow main)
        {
            _main = main;

            Title = "Spreadsheet-Driven Graphics (CSV / Google Sheets)";
            Width = 860;
            Height = 600;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(18, 22, 32));
            Foreground = Brushes.White;

            var root = new Grid { Margin = new Thickness(14) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Source bar
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Step & Target controls
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // DataGrid
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Bottom bulk push & status

            // ROW 0: CSV / Google Sheets source bar
            var srcGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            srcGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            srcGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            srcGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            srcGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            srcGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            srcGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            srcGrid.Children.Add(new TextBlock { Text = "CSV / Sheet URL:", Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });

            _txtSource = new TextBox
            {
                Text = MainWindow.DataSourcePathOrUrl,
                Height = 28,
                Background = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 0, 6, 0),
                Margin = new Thickness(0, 0, 6, 0),
                ToolTip = "Paste a local .csv file path or a public Google Sheets share URL"
            };
            Grid.SetColumn(_txtSource, 1);
            srcGrid.Children.Add(_txtSource);

            Button MakeBtn(string text, Color bg, Action click, string tip = "")
            {
                var b = new Button
                {
                    Content = text,
                    Height = 28,
                    Padding = new Thickness(9, 0, 9, 0),
                    Margin = new Thickness(0, 0, 5, 0),
                    Background = new SolidColorBrush(bg),
                    Foreground = Brushes.White,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Cursor = Cursors.Hand,
                    ToolTip = string.IsNullOrEmpty(tip) ? null : tip
                };
                b.Click += (_, __) => click();
                return b;
            }

            var btnBrowse = MakeBtn("📂 CSV...", Color.FromRgb(51, 65, 85), BrowseCsv, "Open a local CSV file");
            Grid.SetColumn(btnBrowse, 2);
            srcGrid.Children.Add(btnBrowse);

            var btnSample = MakeBtn("📝 Sample", Color.FromRgb(71, 85, 105), CreateSampleCsv, "Create and load a sample CSV template");
            Grid.SetColumn(btnSample, 3);
            srcGrid.Children.Add(btnSample);

            var btnSync = MakeBtn("↻ Sync Now", Color.FromRgb(37, 99, 235), () => _ = SyncDataAsync(), "Reload rows from CSV or Google Sheet");
            Grid.SetColumn(btnSync, 4);
            srcGrid.Children.Add(btnSync);

            _cmbRefresh = new ComboBox { Width = 84, Height = 28, ToolTip = "Auto-refresh interval" };
            _cmbRefresh.Items.Add(new ComboBoxItem { Content = "Auto: Off", Tag = 0 });
            _cmbRefresh.Items.Add(new ComboBoxItem { Content = "Auto: 5s", Tag = 5 });
            _cmbRefresh.Items.Add(new ComboBoxItem { Content = "Auto: 10s", Tag = 10 });
            _cmbRefresh.Items.Add(new ComboBoxItem { Content = "Auto: 30s", Tag = 30 });
            SelectRefreshCombo(MainWindow.DataSourceAutoRefreshSec);
            _cmbRefresh.SelectionChanged += (_, __) => ApplyRefreshTimer();
            Grid.SetColumn(_cmbRefresh, 5);
            srcGrid.Children.Add(_cmbRefresh);

            Grid.SetRow(srcGrid, 0);
            root.Children.Add(srcGrid);

            // ROW 1: Operator stepping controls & target toggles
            var ctrlBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8), VerticalAlignment = VerticalAlignment.Center };

            ctrlBar.Children.Add(MakeBtn("⏮ Prev (PgUp)", Color.FromRgb(30, 64, 175), StepPrevious, "Step to previous row and push (PageUp / Ctrl+Alt+Left)"));
            ctrlBar.Children.Add(MakeBtn("⏭ Next (PgDn)", Color.FromRgb(22, 163, 74), StepNext, "Step to next row and push (PageDown / Ctrl+Alt+Right)"));
            ctrlBar.Children.Add(MakeBtn("▶ Push Row", Color.FromRgb(217, 119, 6), PushSelectedRow, "Push currently selected row to active targets"));
            ctrlBar.Children.Add(MakeBtn("■ Hide L3RD", Color.FromRgb(185, 28, 28), HideLowerThird, "Turn OFF Lower Third DSK"));
            ctrlBar.Children.Add(MakeBtn("■ Stop All", Color.FromRgb(127, 29, 29), StopAllDataGraphics, "Turn OFF Lower Third, Location, Ticker, Breaking News, and Full-Screen List"));

            _chkDriveL3 = new CheckBox { Content = "Drive Lower Third", IsChecked = true, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 10, 0) };
            _chkAutoShowL3 = new CheckBox { Content = "Auto-Show L3RD", IsChecked = true, Foreground = new SolidColorBrush(Color.FromRgb(74, 222, 128)), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            _chkDriveLoc = new CheckBox { Content = "Drive Location", IsChecked = true, Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            _chkClickIsLive = new CheckBox { Content = "Click Row = Push", IsChecked = true, Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center };

            ctrlBar.Children.Add(_chkDriveL3);
            ctrlBar.Children.Add(_chkAutoShowL3);
            ctrlBar.Children.Add(_chkDriveLoc);
            ctrlBar.Children.Add(_chkClickIsLive);

            Grid.SetRow(ctrlBar, 1);
            root.Children.Add(ctrlBar);

            // ROW 2: DataGrid
            _grid = new DataGrid
            {
                ItemsSource = _rows,
                AutoGenerateColumns = false,
                CanUserAddRows = false,
                CanUserDeleteRows = false,
                IsReadOnly = true,
                SelectionMode = DataGridSelectionMode.Single,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                Background = new SolidColorBrush(Color.FromRgb(24, 30, 44)),
                Foreground = Brushes.White,
                RowBackground = new SolidColorBrush(Color.FromRgb(28, 35, 52)),
                AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(22, 28, 42)),
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                HorizontalGridLinesBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
                Margin = new Thickness(0, 0, 0, 10)
            };
            _grid.Columns.Add(new DataGridTextColumn { Header = "#", Binding = new Binding("RowNumber"), Width = 40 });
            _grid.Columns.Add(new DataGridTextColumn { Header = "Title (Line 1)", Binding = new Binding("Title"), Width = new DataGridLength(1.2, DataGridLengthUnitType.Star) });
            _grid.Columns.Add(new DataGridTextColumn { Header = "Subtitle (Line 2)", Binding = new Binding("Subtitle"), Width = new DataGridLength(1.2, DataGridLengthUnitType.Star) });
            _grid.Columns.Add(new DataGridTextColumn { Header = "Ticker / Headline", Binding = new Binding("Ticker"), Width = new DataGridLength(1.6, DataGridLengthUnitType.Star) });
            _grid.Columns.Add(new DataGridTextColumn { Header = "Location", Binding = new Binding("Location"), Width = 110 });

            _grid.SelectionChanged += (_, __) =>
            {
                if (_suppressSelectionPush) return;
                if (_chkClickIsLive.IsChecked == true) PushSelectedRow();
            };

            Grid.SetRow(_grid, 2);
            root.Children.Add(_grid);

            // ROW 3: Bulk push to Ticker / Breaking / Full-Screen List + Status
            var botGrid = new Grid();
            botGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            botGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var bulkPanel = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            bulkPanel.Children.Add(MakeBtn("📤 Push All → Ticker", Color.FromRgb(14, 116, 144), PushAllToTicker, "Replace Ticker items with all rows' Ticker/Headline column"));
            bulkPanel.Children.Add(MakeBtn("📤 Push All → Breaking", Color.FromRgb(185, 28, 28), PushAllToBreaking, "Replace Breaking News slides with all rows' Ticker/Headline column"));
            bulkPanel.Children.Add(MakeBtn("📤 Push All → Full-Screen List", Color.FromRgb(109, 40, 217), PushAllToCreditsList, "Format all rows into the Vertical Credits / Full-Screen List DSK"));
            Grid.SetColumn(bulkPanel, 0);
            botGrid.Children.Add(bulkPanel);

            _txtStatus = new TextBlock
            {
                Text = "Ready — open a CSV or paste a public Google Sheet URL.",
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(10, 0, 0, 0)
            };
            Grid.SetColumn(_txtStatus, 1);
            botGrid.Children.Add(_txtStatus);

            Grid.SetRow(botGrid, 3);
            root.Children.Add(botGrid);

            Content = root;

            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.PageDown || ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key == Key.Right))
                {
                    StepNext();
                    e.Handled = true;
                }
                else if (e.Key == Key.PageUp || ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key == Key.Left))
                {
                    StepPrevious();
                    e.Handled = true;
                }
            };

            _refreshTimer.Tick += async (_, __) => await SyncDataAsync(silent: true);
            Closed += (_, __) => _refreshTimer.Stop();

            ApplyRefreshTimer();
            if (string.IsNullOrWhiteSpace(_txtSource.Text))
            {
                string defaultCsv = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sample_graphics.csv");
                if (File.Exists(defaultCsv))
                    _txtSource.Text = defaultCsv;
            }
            if (!string.IsNullOrWhiteSpace(_txtSource.Text))
                _ = SyncDataAsync(silent: true);
        }

        private void SelectRefreshCombo(int sec)
        {
            foreach (ComboBoxItem item in _cmbRefresh.Items)
            {
                if (item.Tag is int v && v == sec)
                {
                    _cmbRefresh.SelectedItem = item;
                    return;
                }
            }
            _cmbRefresh.SelectedIndex = 0;
        }

        private void ApplyRefreshTimer()
        {
            _refreshTimer.Stop();
            int sec = (_cmbRefresh.SelectedItem as ComboBoxItem)?.Tag is int v ? v : 0;
            MainWindow.DataSourceAutoRefreshSec = sec;
            _main.SaveCurrentSettings();
            if (sec > 0)
            {
                _refreshTimer.Interval = TimeSpan.FromSeconds(sec);
                _refreshTimer.Start();
            }
        }

        private void BrowseCsv()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select Spreadsheet CSV File",
                Filter = "CSV Files (*.csv)|*.csv|All Files (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true)
            {
                _txtSource.Text = dlg.FileName;
                _ = SyncDataAsync();
            }
        }

        private void CreateSampleCsv()
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save Sample Graphics CSV",
                Filter = "CSV Files (*.csv)|*.csv",
                FileName = "broadcast_graphics.csv"
            };
            if (dlg.ShowDialog() == true)
            {
                string sample =
                    "Title,Subtitle,Ticker,Location\r\n" +
                    "Dr. Rajesh Sharma,Chief Economist,Budget 2026: Key highlights and live market reaction,NEW DELHI\r\n" +
                    "Priya Nair,Senior Correspondent,Live updates from the press briefing at Parliament House,NEW DELHI\r\n" +
                    "Amit Verma,Sports Analyst,Match preview: Pitch report and playing XI announced,MUMBAI\r\n" +
                    "LIVE REPORT,,Breaking updates coming in every minute — stay tuned,STUDIO 1\r\n";
                File.WriteAllText(dlg.FileName, sample, Encoding.UTF8);
                _txtSource.Text = dlg.FileName;
                _ = SyncDataAsync();
            }
        }

        public async Task SyncDataAsync(bool silent = false)
        {
            string src = _txtSource.Text.Trim();
            if (string.IsNullOrWhiteSpace(src)) return;

            MainWindow.DataSourcePathOrUrl = src;
            _main.SaveCurrentSettings();

            if (!silent) _txtStatus.Text = "Syncing...";
            try
            {
                var loaded = await SpreadsheetDataLoader.LoadAsync(src);
                int prevIdx = _grid.SelectedIndex;

                _suppressSelectionPush = true;
                try
                {
                    _rows.Clear();
                    foreach (var item in loaded) _rows.Add(item);
                    if (_rows.Count > 0)
                        _grid.SelectedIndex = Math.Clamp(prevIdx >= 0 ? prevIdx : 0, 0, _rows.Count - 1);
                }
                finally
                {
                    _suppressSelectionPush = false;
                }

                _txtStatus.Text = $"Synced {_rows.Count} row(s) at {DateTime.Now:HH:mm:ss}";
            }
            catch (Exception ex)
            {
                _txtStatus.Text = "Sync error: " + ex.Message;
            }
        }

        public void StepNext()
        {
            if (_rows.Count == 0) return;
            int next = (_grid.SelectedIndex + 1) % _rows.Count;
            _suppressSelectionPush = true;
            _grid.SelectedIndex = next;
            _grid.ScrollIntoView(_rows[next]);
            _suppressSelectionPush = false;
            PushSelectedRow();
        }

        public void StepPrevious()
        {
            if (_rows.Count == 0) return;
            int prev = _grid.SelectedIndex <= 0 ? _rows.Count - 1 : _grid.SelectedIndex - 1;
            _suppressSelectionPush = true;
            _grid.SelectedIndex = prev;
            _grid.ScrollIntoView(_rows[prev]);
            _suppressSelectionPush = false;
            PushSelectedRow();
        }

        public void PushSelectedRow()
        {
            if (_grid.SelectedItem is not SpreadsheetRowItem row) return;

            if (_chkDriveL3.IsChecked == true && !string.IsNullOrWhiteSpace(row.Title))
            {
                MainWindow.LowerThirdTitle = row.Title;
                MainWindow.LowerThirdSubtitle = row.Subtitle;
                _main.RefreshLowerThirdOverlayContent(save: false);
                if (_chkAutoShowL3.IsChecked == true)
                    _main.SetLowerThirdOverlayActiveState(true);
            }

            if (_chkDriveLoc.IsChecked == true && !string.IsNullOrWhiteSpace(row.Location))
            {
                MainWindow.LocationBandText = row.Location;
                _main.RefreshLocationOverlayContent(save: false);
            }

            _txtStatus.Text = $"Pushed Row #{row.RowNumber}: {row.Title}";
        }

        private void HideLowerThird()
        {
            _main.SetLowerThirdOverlayActiveState(false);
            _main.SaveCurrentSettings();
            _txtStatus.Text = "Lower Third hidden (OFF).";
        }

        private void StopAllDataGraphics()
        {
            _main.SetLowerThirdOverlayActiveState(false);
            _main.SetLocationOverlayActiveState(false);
            _main.SetTickerOverlayActiveState(false);
            _main.SetBreakingNewsActiveState(false);
            _main.SetCreditsOverlayActiveState(false);
            _main.SaveCurrentSettings();
            _txtStatus.Text = "All spreadsheet-driven graphics stopped (OFF).";
        }

        private void PushAllToTicker()
        {
            var lines = _rows.Select(r => r.Ticker).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            if (lines.Count == 0) { _txtStatus.Text = "No ticker lines found."; return; }
            _main.ApplyDataRowsToTicker(lines, autoEnable: true);
            _txtStatus.Text = $"Pushed {lines.Count} row(s) to Ticker (ON AIR).";
        }

        private void PushAllToBreaking()
        {
            var lines = _rows.Select(r => r.Ticker).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            if (lines.Count == 0) { _txtStatus.Text = "No headline lines found."; return; }
            _main.ApplyDataRowsToBreakingNews(lines, autoEnable: true);
            _txtStatus.Text = $"Pushed {lines.Count} row(s) to Breaking News (ON AIR).";
        }

        private void PushAllToCreditsList()
        {
            if (_rows.Count == 0) { _txtStatus.Text = "No rows to push."; return; }
            var sb = new StringBuilder();
            foreach (var r in _rows)
            {
                if (!string.IsNullOrWhiteSpace(r.Title)) sb.AppendLine(r.Title);
                if (!string.IsNullOrWhiteSpace(r.Subtitle)) sb.AppendLine(r.Subtitle);
                sb.AppendLine();
            }
            MainWindow.CreditsText = sb.ToString().TrimEnd();
            _main.RefreshCreditsOverlayContent(save: true);
            _main.SetCreditsOverlayActiveState(true);
            _txtStatus.Text = $"Pushed {_rows.Count} row(s) to Full-Screen List / Credits (ON AIR).";
        }
    }
}

