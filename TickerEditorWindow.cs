using System;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Dedicated window for editing horizontal scroll ticker rows (with per-row selection checkboxes),
    /// colors, speed, font size, vertical position, and opacity.
    /// </summary>
    public class TickerEditorWindow : Window
    {
        private readonly MainWindow _main;
        private readonly ObservableCollection<MainWindow.TickerItemRow> _items;
        private readonly bool _isBreakingNews;
        private readonly DataGrid _grid;
        private readonly Button _btnToggle;
        private readonly Button _btnBgColor;
        private readonly Button _btnTextColor;
        private readonly Button? _btnBadgeColor;
        private readonly TextBlock _txtSpeedVal;
        private readonly TextBlock _txtSizeVal;
        private readonly TextBlock _txtYVal;
        private readonly TextBlock _txtOpacityVal;
        private readonly TextBox _txtFeedUrl;
        private readonly TextBlock _txtFeedStatus;
        private readonly CheckBox _chkFeedAuto;
        private System.Windows.Threading.DispatcherTimer? _feedTimer;
        private static readonly System.Net.Http.HttpClient _feedHttp = new() { Timeout = TimeSpan.FromSeconds(10) };
        private bool _isInitializing = true;

        public TickerEditorWindow(MainWindow main, ObservableCollection<MainWindow.TickerItemRow> items, bool isBreakingNews = false)
        {
            _main = main;
            _items = items;
            _isBreakingNews = isBreakingNews;

            Title = isBreakingNews ? "Breaking News Overlay Editor" : "Ticker / Horizontal Scroll Editor";
            Width = isBreakingNews ? 720 : 650;
            Height = 470;
            MinWidth = 560;
            MinHeight = 360;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Owner = main;
            Background = new SolidColorBrush(Color.FromRgb(18, 22, 32));
            Foreground = Brushes.White;

            var root = new Grid { Margin = new Thickness(14) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Row 0: Toolbar
            var toolbar = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var btnAdd = CreateToolbarButton("+ Add Row", Color.FromRgb(37, 99, 235));
            btnAdd.Click += (_, __) => AddRow();
            Grid.SetColumn(btnAdd, 0);
            toolbar.Children.Add(btnAdd);

            var btnUp = CreateToolbarButton("▲ Up", Color.FromRgb(51, 65, 85));
            btnUp.Margin = new Thickness(6, 0, 0, 0);
            btnUp.Click += (_, __) => MoveSelectedRow(-1);
            Grid.SetColumn(btnUp, 1);
            toolbar.Children.Add(btnUp);

            var btnDown = CreateToolbarButton("▼ Down", Color.FromRgb(51, 65, 85));
            btnDown.Margin = new Thickness(6, 0, 0, 0);
            btnDown.Click += (_, __) => MoveSelectedRow(1);
            Grid.SetColumn(btnDown, 2);
            toolbar.Children.Add(btnDown);

            if (isBreakingNews)
            {
                var badgeHost = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 8, 0) };
                badgeHost.Children.Add(new TextBlock { Text = "Badge:", Foreground = new SolidColorBrush(Color.FromRgb(180, 190, 210)), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
                var txtBadge = new TextBox
                {
                    Text = MainWindow.BreakingNewsBadgeText,
                    Width = 115,
                    Height = 26,
                    FontSize = 11,
                    Padding = new Thickness(5, 3, 5, 3),
                    Background = new SolidColorBrush(Color.FromRgb(14, 17, 25)),
                    Foreground = Brushes.White,
                    BorderBrush = new SolidColorBrush(Color.FromRgb(59, 77, 112))
                };
                txtBadge.TextChanged += (_, __) =>
                {
                    MainWindow.BreakingNewsBadgeText = txtBadge.Text;
                    if (!_isInitializing) RefreshOverlayContent(save: true);
                };
                badgeHost.Children.Add(txtBadge);
                _btnBadgeColor = new Button { Width = 26, Height = 26, Margin = new Thickness(4, 0, 0, 0), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "Badge Color" };
                ApplySwatchColor(_btnBadgeColor, MainWindow.BreakingNewsBadgeColorHex, Color.FromRgb(220, 38, 38));
                _btnBadgeColor.Click += (_, __) => PickBadgeColor();
                badgeHost.Children.Add(_btnBadgeColor);
                Grid.SetColumn(badgeHost, 4);
                toolbar.Children.Add(badgeHost);
            }

            var bgPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            bgPanel.Children.Add(new TextBlock { Text = "Bar:", Foreground = new SolidColorBrush(Color.FromRgb(180, 190, 210)), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
            _btnBgColor = new Button { Width = 26, Height = 26, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "Bar Background Color" };
            ApplySwatchColor(_btnBgColor, isBreakingNews ? MainWindow.BreakingNewsBgColorHex : MainWindow.TickerBgColorHex, Color.FromRgb(15, 23, 42));
            _btnBgColor.Click += (_, __) => PickBgColor();
            bgPanel.Children.Add(_btnBgColor);
            Grid.SetColumn(bgPanel, 5);
            toolbar.Children.Add(bgPanel);

            var txtPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            txtPanel.Children.Add(new TextBlock { Text = "Text:", Foreground = new SolidColorBrush(Color.FromRgb(180, 190, 210)), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
            _btnTextColor = new Button { Width = 26, Height = 26, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand, ToolTip = "Text Color" };
            ApplySwatchColor(_btnTextColor, isBreakingNews ? MainWindow.BreakingNewsTextColorHex : MainWindow.TickerTextColorHex, Colors.White);
            _btnTextColor.Click += (_, __) => PickTextColor();
            txtPanel.Children.Add(_btnTextColor);
            Grid.SetColumn(txtPanel, 6);
            toolbar.Children.Add(txtPanel);

            _btnToggle = CreateToolbarButton("", Color.FromRgb(66, 66, 66));
            _btnToggle.MinWidth = 104;
            RefreshToggleButton();
            _btnToggle.Click += (_, __) =>
            {
                if (_isBreakingNews)
                    _main.SetBreakingNewsActiveState(!MainWindow.IsBreakingNewsEnabled);
                else
                    _main.SetTickerOverlayActiveState(!MainWindow.IsTickerOverlayEnabled);
                _main.SaveCurrentSettings();
                RefreshToggleButton();
            };
            Grid.SetColumn(_btnToggle, 7);
            toolbar.Children.Add(_btnToggle);

            Grid.SetRow(toolbar, 0);
            root.Children.Add(toolbar);

            // Row 1: DataGrid
            _grid = new DataGrid
            {
                ItemsSource = _items,
                AutoGenerateColumns = false,
                CanUserAddRows = false,
                CanUserDeleteRows = false,
                CanUserResizeRows = false,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                Background = new SolidColorBrush(Color.FromRgb(14, 17, 25)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(59, 77, 112)),
                BorderThickness = new Thickness(1),
                RowBackground = new SolidColorBrush(Color.FromRgb(18, 22, 32)),
                AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(24, 29, 42)),
                HorizontalGridLinesBrush = new SolidColorBrush(Color.FromRgb(45, 55, 75)),
                FontSize = 12,
                RowHeight = 30
            };

            var headerStyle = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
            headerStyle.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromRgb(28, 34, 48))));
            headerStyle.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(185, 198, 220))));
            headerStyle.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
            headerStyle.Setters.Add(new Setter(Control.FontSizeProperty, 11.0));
            headerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 6, 8, 6)));
            headerStyle.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(Color.FromRgb(59, 77, 112))));
            headerStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 0, 1)));
            _grid.ColumnHeaderStyle = headerStyle;

            // Checkbox column
            var checkCol = new DataGridTemplateColumn { Header = "Select", Width = 58 };
            var checkFactory = new FrameworkElementFactory(typeof(CheckBox));
            checkFactory.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding("IsSelected")
            {
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
            });
            checkFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            checkFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            checkFactory.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((_, __) =>
            {
                SyncGrid();
            }));
            checkCol.CellTemplate = new DataTemplate { VisualTree = checkFactory };
            _grid.Columns.Add(checkCol);

            // Text column
            var textElemStyle = new Style(typeof(TextBlock));
            textElemStyle.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
            textElemStyle.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(6, 0, 6, 0)));
            textElemStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty, Brushes.White));
            var textCol = new DataGridTextColumn
            {
                Header = isBreakingNews
                    ? "Breaking News Headline (double-click cell to type / edit)"
                    : "Ticker Content (double-click cell to type / edit)",
                Binding = new Binding("Text") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus },
                Width = new DataGridLength(1, DataGridLengthUnitType.Star),
                ElementStyle = textElemStyle
            };
            _grid.Columns.Add(textCol);

            // Remove button column
            var delCol = new DataGridTemplateColumn { Header = "", Width = 40 };
            var delFactory = new FrameworkElementFactory(typeof(Button));
            delFactory.SetValue(ContentControl.ContentProperty, "✕");
            delFactory.SetValue(FrameworkElement.WidthProperty, 24.0);
            delFactory.SetValue(FrameworkElement.HeightProperty, 22.0);
            delFactory.SetValue(Control.PaddingProperty, new Thickness(0));
            delFactory.SetValue(Control.BackgroundProperty, Brushes.Transparent);
            delFactory.SetValue(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(239, 68, 68)));
            delFactory.SetValue(Control.BorderThicknessProperty, new Thickness(0));
            delFactory.SetValue(Control.FontWeightProperty, FontWeights.Bold);
            delFactory.SetValue(FrameworkElement.CursorProperty, System.Windows.Input.Cursors.Hand);
            delFactory.SetValue(FrameworkElement.ToolTipProperty, "Remove row");
            delFactory.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((s, __) =>
            {
                if (s is FrameworkElement fe && fe.DataContext is MainWindow.TickerItemRow row)
                {
                    _items.Remove(row);
                    SyncGrid();
                }
            }));
            delCol.CellTemplate = new DataTemplate { VisualTree = delFactory };
            _grid.Columns.Add(delCol);

            _grid.CellEditEnding += (_, e) =>
            {
                if (e.EditAction == DataGridEditAction.Commit)
                {
                    Dispatcher.BeginInvoke(() => SyncGrid());
                }
            };

            Grid.SetRow(_grid, 1);
            root.Children.Add(_grid);

            // Row 2: Style Sliders
            var slidersBorder = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(24, 29, 42)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(59, 77, 112)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 10, 0, 10)
            };
            var slidersGrid = new Grid();
            slidersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            slidersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            slidersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            slidersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            slidersGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
            slidersGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var sldSpeed = isBreakingNews
                ? BuildSliderRow("Hold:", 2, 20, MainWindow.BreakingNewsHoldSeconds, $"{MainWindow.BreakingNewsHoldSeconds:0.0} s", out _txtSpeedVal, v =>
                {
                    MainWindow.BreakingNewsHoldSeconds = v;
                    _txtSpeedVal.Text = $"{v:0.0} s";
                    if (!_isInitializing) _main.SaveCurrentSettings();
                })
                : BuildSliderRow("Speed:", 40, 360, MainWindow.TickerSpeedPx, $"{(int)Math.Round(MainWindow.TickerSpeedPx)} px/s", out _txtSpeedVal, v =>
                {
                    MainWindow.TickerSpeedPx = v;
                    _txtSpeedVal.Text = $"{(int)Math.Round(v)} px/s";
                    if (!_isInitializing) _main.SaveCurrentSettings();
                });
            Grid.SetRow(sldSpeed, 0); Grid.SetColumn(sldSpeed, 0);
            slidersGrid.Children.Add(sldSpeed);

            double initSize = isBreakingNews ? MainWindow.BreakingNewsFontSize : MainWindow.TickerFontSize;
            var sldSize = BuildSliderRow("Font Size:", 20, 60, initSize, $"{(int)Math.Round(initSize)} px", out _txtSizeVal, v =>
            {
                if (_isBreakingNews) MainWindow.BreakingNewsFontSize = v;
                else MainWindow.TickerFontSize = v;
                _txtSizeVal.Text = $"{(int)Math.Round(v)} px";
                if (!_isInitializing) RefreshOverlayContent(save: true);
            });
            Grid.SetRow(sldSize, 0); Grid.SetColumn(sldSize, 2);
            slidersGrid.Children.Add(sldSize);

            double initY = isBreakingNews ? MainWindow.BreakingNewsYPercent : MainWindow.TickerYPercent;
            var sldY = BuildSliderRow("Pos Y:", 0, 100, initY, $"{(int)Math.Round(initY)}%", out _txtYVal, v =>
            {
                if (_isBreakingNews) MainWindow.BreakingNewsYPercent = v;
                else MainWindow.TickerYPercent = v;
                _txtYVal.Text = $"{(int)Math.Round(v)}%";
                if (!_isInitializing)
                {
                    if (_isBreakingNews) _main.UpdateBreakingNewsPreviewElement();
                    else _main.UpdateTickerPreviewElement();
                    _main.SaveCurrentSettings();
                }
            });
            Grid.SetRow(sldY, 2); Grid.SetColumn(sldY, 0);
            slidersGrid.Children.Add(sldY);

            double initOp = isBreakingNews ? MainWindow.BreakingNewsOpacityPercent : MainWindow.TickerOpacityPercent;
            var sldOp = BuildSliderRow("Opacity:", 20, 100, initOp, $"{(int)Math.Round(initOp)}%", out _txtOpacityVal, v =>
            {
                if (_isBreakingNews) MainWindow.BreakingNewsOpacityPercent = v;
                else MainWindow.TickerOpacityPercent = v;
                _txtOpacityVal.Text = $"{(int)Math.Round(v)}%";
                if (!_isInitializing) RefreshOverlayContent(save: true);
            });
            Grid.SetRow(sldOp, 2); Grid.SetColumn(sldOp, 2);
            slidersGrid.Children.Add(sldOp);

            slidersBorder.Child = slidersGrid;
            Grid.SetRow(slidersBorder, 2);
            root.Children.Add(slidersBorder);

            // Row 3: Live RSS / JSON Feed bar
            var feedBorder = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(24, 31, 46)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(47, 58, 82)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var feedStack = new StackPanel();
            var feedRow = new DockPanel();
            var btnFetchFeed = CreateToolbarButton("🌐 Fetch Feed", Color.FromRgb(14, 116, 144));
            btnFetchFeed.Margin = new Thickness(6, 0, 0, 0);
            btnFetchFeed.Click += async (_, __) => await FetchLiveFeedAsync();
            DockPanel.SetDock(btnFetchFeed, Dock.Right);

            _chkFeedAuto = new CheckBox
            {
                Content = "Auto 60s",
                Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252)),
                FontSize = 10.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            _chkFeedAuto.Checked += (_, __) => StartFeedTimer();
            _chkFeedAuto.Unchecked += (_, __) => StopFeedTimer();
            DockPanel.SetDock(_chkFeedAuto, Dock.Right);

            feedRow.Children.Add(btnFetchFeed);
            feedRow.Children.Add(_chkFeedAuto);
            feedRow.Children.Add(new TextBlock
            {
                Text = "RSS / JSON:",
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                Margin = new Thickness(0, 0, 6, 0)
            });
            _txtFeedUrl = new TextBox
            {
                Height = 26,
                FontSize = 11,
                Background = new SolidColorBrush(Color.FromRgb(15, 20, 30)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 0, 6, 0),
                ToolTip = "Paste any RSS/Atom XML feed or JSON headlines URL (e.g., https://feeds.bbci.co.uk/news/rss.xml)"
            };
            feedRow.Children.Add(_txtFeedUrl);
            feedStack.Children.Add(feedRow);

            _txtFeedStatus = new TextBlock
            {
                Text = "Tip: Paste any RSS / Atom / JSON feed URL to auto-populate headlines.",
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                FontSize = 10,
                Margin = new Thickness(0, 4, 0, 0)
            };
            feedStack.Children.Add(_txtFeedStatus);
            feedBorder.Child = feedStack;
            Grid.SetRow(feedBorder, 3);
            root.Children.Add(feedBorder);

            // Row 4: Footer Close button
            var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnClose = CreateToolbarButton("Close", Color.FromRgb(55, 65, 81));
            btnClose.MinWidth = 84;
            btnClose.Click += (_, __) => Close();
            footer.Children.Add(btnClose);
            Grid.SetRow(footer, 4);
            root.Children.Add(footer);

            Closed += (_, __) => StopFeedTimer();

            Content = root;
            _isInitializing = false;
        }

        private void StartFeedTimer()
        {
            StopFeedTimer();
            _feedTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            _feedTimer.Tick += async (_, __) => await FetchLiveFeedAsync();
            _feedTimer.Start();
            _ = FetchLiveFeedAsync();
        }

        private void StopFeedTimer()
        {
            try { _feedTimer?.Stop(); } catch { }
            _feedTimer = null;
        }

        private async System.Threading.Tasks.Task FetchLiveFeedAsync()
        {
            string url = _txtFeedUrl.Text?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(url))
            {
                _txtFeedStatus.Text = "Enter an RSS/Atom or JSON URL first.";
                return;
            }
            _txtFeedStatus.Text = "Fetching feed...";
            try
            {
                string body = await _feedHttp.GetStringAsync(url);
                var headlines = ParseHeadlines(body);
                if (headlines.Count == 0)
                {
                    _txtFeedStatus.Text = "Fetched, but no headlines (<title> or JSON title/headline/text) found.";
                    return;
                }

                _items.Clear();
                foreach (var h in headlines)
                {
                    _items.Add(new MainWindow.TickerItemRow { IsSelected = true, Text = h });
                }
                SyncGrid();
                _txtFeedStatus.Text = $"Loaded {headlines.Count} headlines at {DateTime.Now:HH:mm:ss}";
            }
            catch (Exception ex)
            {
                _txtFeedStatus.Text = $"Feed error: {ex.Message}";
            }
        }

        private static System.Collections.Generic.List<string> ParseHeadlines(string body)
        {
            var list = new System.Collections.Generic.List<string>();
            string trimmed = body.TrimStart();
            if (trimmed.StartsWith("{") || trimmed.StartsWith("["))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(trimmed);
                void extract(System.Text.Json.JsonElement el)
                {
                    if (list.Count >= 25) return;
                    if (el.ValueKind == System.Text.Json.JsonValueKind.Array)
                    {
                        foreach (var item in el.EnumerateArray()) extract(item);
                    }
                    else if (el.ValueKind == System.Text.Json.JsonValueKind.String)
                    {
                        string s = el.GetString()?.Trim() ?? "";
                        if (s.Length >= 4) list.Add(s);
                    }
                    else if (el.ValueKind == System.Text.Json.JsonValueKind.Object)
                    {
                        foreach (var propName in new[] { "title", "headline", "text", "name", "message" })
                        {
                            if (el.TryGetProperty(propName, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String)
                            {
                                string s = v.GetString()?.Trim() ?? "";
                                if (s.Length >= 4) { list.Add(s); return; }
                            }
                        }
                        foreach (var p in el.EnumerateObject())
                        {
                            if (p.Value.ValueKind == System.Text.Json.JsonValueKind.Array)
                                extract(p.Value);
                        }
                    }
                }
                extract(doc.RootElement);
                return list;
            }

            // RSS 2.0 / Atom XML
            var xdoc = System.Xml.Linq.XDocument.Parse(trimmed);
            foreach (var item in xdoc.Descendants())
            {
                if (list.Count >= 25) break;
                string ln = item.Name.LocalName;
                if (string.Equals(ln, "item", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(ln, "entry", StringComparison.OrdinalIgnoreCase))
                {
                    var titleEl = System.Linq.Enumerable.FirstOrDefault(item.Elements(), e => string.Equals(e.Name.LocalName, "title", StringComparison.OrdinalIgnoreCase));
                    string t = System.Net.WebUtility.HtmlDecode(titleEl?.Value ?? "").Trim();
                    if (!string.IsNullOrWhiteSpace(t))
                        list.Add(t);
                }
            }
            return list;
        }

        public void RefreshToggleButton()
        {
            if (_isBreakingNews)
            {
                bool on = MainWindow.IsBreakingNewsEnabled;
                _btnToggle.Content = on ? "BREAKING: ON" : "BREAKING: OFF";
                _btnToggle.Background = new SolidColorBrush(on ? Color.FromRgb(46, 125, 50) : Color.FromRgb(66, 66, 66));
            }
            else
            {
                bool on = MainWindow.IsTickerOverlayEnabled;
                _btnToggle.Content = on ? "TICKER: ON" : "TICKER: OFF";
                _btnToggle.Background = new SolidColorBrush(on ? Color.FromRgb(46, 125, 50) : Color.FromRgb(66, 66, 66));
            }
        }

        private void SyncGrid()
        {
            if (_isBreakingNews) _main.SyncBreakingNewsFromGrid();
            else _main.SyncTickerTextFromGrid();
        }

        private void RefreshOverlayContent(bool save)
        {
            if (_isBreakingNews)
            {
                _main.RebuildBreakingNewsSlides();
                _main.UpdateBreakingNewsPreviewElement();
            }
            else
            {
                _main.RebuildTickerStrip();
                _main.UpdateTickerPreviewElement();
            }
            if (save) _main.SaveCurrentSettings();
        }

        private void AddRow()
        {
            var row = new MainWindow.TickerItemRow
            {
                IsSelected = true,
                Text = _isBreakingNews ? "Breaking news headline" : "New ticker message"
            };
            _items.Add(row);
            _grid.SelectedItem = row;
            _grid.ScrollIntoView(row);
            SyncGrid();
        }

        private void MoveSelectedRow(int delta)
        {
            if (_grid.SelectedItem is not MainWindow.TickerItemRow row) return;
            int idx = _items.IndexOf(row);
            int target = idx + delta;
            if (idx < 0 || target < 0 || target >= _items.Count) return;
            _items.Move(idx, target);
            _grid.SelectedItem = row;
            SyncGrid();
        }

        private void PickBadgeColor()
        {
            var cur = ParseDrawingColor(MainWindow.BreakingNewsBadgeColorHex, System.Drawing.Color.FromArgb(255, 220, 38, 38));
            using var dlg = new System.Windows.Forms.ColorDialog { Color = cur, FullOpen = true };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                MainWindow.BreakingNewsBadgeColorHex = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
                if (_btnBadgeColor != null)
                    _btnBadgeColor.Background = new SolidColorBrush(Color.FromRgb(dlg.Color.R, dlg.Color.G, dlg.Color.B));
                RefreshOverlayContent(save: true);
            }
        }

        private void PickBgColor()
        {
            string hex = _isBreakingNews ? MainWindow.BreakingNewsBgColorHex : MainWindow.TickerBgColorHex;
            var cur = ParseDrawingColor(hex, System.Drawing.Color.FromArgb(255, 15, 23, 42));
            using var dlg = new System.Windows.Forms.ColorDialog { Color = cur, FullOpen = true };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                string nextHex = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
                if (_isBreakingNews) MainWindow.BreakingNewsBgColorHex = nextHex;
                else MainWindow.TickerBgColorHex = nextHex;
                _btnBgColor.Background = new SolidColorBrush(Color.FromRgb(dlg.Color.R, dlg.Color.G, dlg.Color.B));
                RefreshOverlayContent(save: true);
            }
        }

        private void PickTextColor()
        {
            string hex = _isBreakingNews ? MainWindow.BreakingNewsTextColorHex : MainWindow.TickerTextColorHex;
            var cur = ParseDrawingColor(hex, System.Drawing.Color.White);
            using var dlg = new System.Windows.Forms.ColorDialog { Color = cur, FullOpen = true };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                string nextHex = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
                if (_isBreakingNews) MainWindow.BreakingNewsTextColorHex = nextHex;
                else MainWindow.TickerTextColorHex = nextHex;
                _btnTextColor.Background = new SolidColorBrush(Color.FromRgb(dlg.Color.R, dlg.Color.G, dlg.Color.B));
                RefreshOverlayContent(save: true);
            }
        }

        private static Button CreateToolbarButton(string text, Color bg)
        {
            return new Button
            {
                Content = text,
                Height = 28,
                Padding = new Thickness(10, 0, 10, 0),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Background = new SolidColorBrush(bg),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
        }

        private static Grid BuildSliderRow(string label, double min, double max, double val, string initialText, out TextBlock valBlock, Action<double> onChanged)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });

            var lbl = new TextBlock { Text = label, Foreground = new SolidColorBrush(Color.FromRgb(180, 190, 210)), FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(lbl, 0);
            g.Children.Add(lbl);

            var sld = new Slider { Minimum = min, Maximum = max, Value = Math.Clamp(val, min, max), VerticalAlignment = VerticalAlignment.Center };
            sld.ValueChanged += (_, e) => onChanged(e.NewValue);
            Grid.SetColumn(sld, 1);
            g.Children.Add(sld);

            valBlock = new TextBlock { Text = initialText, Foreground = Brushes.White, FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(valBlock, 2);
            g.Children.Add(valBlock);
            return g;
        }

        private static void ApplySwatchColor(Button btn, string hex, Color fallback)
        {
            try
            {
                var c = (Color)ColorConverter.ConvertFromString(hex);
                btn.Background = new SolidColorBrush(c);
            }
            catch { btn.Background = new SolidColorBrush(fallback); }
        }

        private static System.Drawing.Color ParseDrawingColor(string hex, System.Drawing.Color fallback)
        {
            try
            {
                var c = (Color)ColorConverter.ConvertFromString(hex);
                return System.Drawing.Color.FromArgb(255, c.R, c.G, c.B);
            }
            catch { return fallback; }
        }
    }
}
