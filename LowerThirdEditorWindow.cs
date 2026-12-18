using System;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Dedicated editor window for the Downstream Keyer (DSK) Lower Thirds overlay.
    /// </summary>
    public class LowerThirdEditorWindow : Window
    {
        public sealed class LowerThirdPresetRow
        {
            public string Title { get; set; } = "";
            public string Subtitle { get; set; } = "";
            public string Display => string.IsNullOrWhiteSpace(Subtitle) ? Title : $"{Title}  —  {Subtitle}";
        }

        private readonly MainWindow _main;
        private readonly ObservableCollection<LowerThirdPresetRow> _presets;
        private readonly ObservableCollection<string> _singlePresets;
        private readonly ListBox _lstPresets;
        private readonly ListBox _lstSinglePresets;
        private readonly TabControl _presetTabs;
        private readonly TextBox _txtTitle;
        private readonly TextBox _txtSubtitle;
        private readonly CheckBox _chkOneLine;
        private readonly CheckBox _chkAutoShowOnSelect;
        private readonly Button _btnAccentColor;
        private readonly Button _btnBgColor;
        private readonly Button _btnTextColor;
        private readonly Button _btnToggle;
        private readonly TextBlock _txtXVal;
        private readonly TextBlock _txtYVal;
        private readonly TextBlock _txtScaleVal;
        private readonly TextBlock _txtOpacityVal;
        private readonly TextBlock _txtAutoHideVal;
        private readonly Slider _sldX;
        private readonly Slider _sldY;
        private bool _isInitializing = true;

        public LowerThirdEditorWindow(MainWindow main)
        {
            _main = main;
            _presets = new ObservableCollection<LowerThirdPresetRow>();
            foreach (var p in MainWindow.LowerThirdPresets)
            {
                _presets.Add(new LowerThirdPresetRow { Title = p.Title ?? "", Subtitle = p.Subtitle ?? "" });
            }
            _singlePresets = new ObservableCollection<string>(MainWindow.LowerThirdSinglePresets);

            Title = "Lower Thirds DSK Editor";
            Width = 940;
            Height = 640;
            MinWidth = 800;
            MinHeight = 560;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Owner = main;
            Background = new SolidColorBrush(Color.FromRgb(18, 22, 33));
            Foreground = Brushes.White;

            var root = new Grid { Margin = new Thickness(12) };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var mainCols = new Grid();
            mainCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(430) });
            mainCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            mainCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(mainCols, 0);
            root.Children.Add(mainCols);

            // LEFT: Presets list
            var presetCard = CreateCard();
            var presetGrid = new Grid();
            presetGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            presetGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
            presetGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            presetGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
            presetGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            presetGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
            presetGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var lblPresets = new TextBlock { Text = "SPEAKER / LOWER 3RD PRESETS", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253)) };
            Grid.SetRow(lblPresets, 0);
            presetGrid.Children.Add(lblPresets);

            _lstPresets = new ListBox
            {
                ItemsSource = _presets,
                DisplayMemberPath = "Display",
                Background = new SolidColorBrush(Color.FromRgb(15, 20, 30)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                FontSize = 12.5
            };
            _lstPresets.SelectionChanged += LstPresets_SelectionChanged;

            _lstSinglePresets = new ListBox
            {
                ItemsSource = _singlePresets,
                Background = new SolidColorBrush(Color.FromRgb(15, 20, 30)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                FontSize = 12.5
            };
            _lstSinglePresets.SelectionChanged += LstSinglePresets_SelectionChanged;

            _presetTabs = new TabControl
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0)
            };
            _presetTabs.Items.Add(new TabItem { Header = "2-Line Presets", Content = _lstPresets });
            _presetTabs.Items.Add(new TabItem { Header = "1-Line Presets", Content = _lstSinglePresets });
            Grid.SetRow(_presetTabs, 2);
            presetGrid.Children.Add(_presetTabs);

            _chkAutoShowOnSelect = new CheckBox
            {
                Content = "Show on Air when preset clicked",
                IsChecked = true,
                Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                FontSize = 11
            };
            Grid.SetRow(_chkAutoShowOnSelect, 4);
            presetGrid.Children.Add(_chkAutoShowOnSelect);

            var presetBtns = new StackPanel { Orientation = Orientation.Horizontal };
            var btnAdd = CreateSmallButton("+ Add", Color.FromRgb(37, 99, 235));
            btnAdd.Padding = new Thickness(7, 2, 7, 2);
            btnAdd.ToolTip = "Add current Title & Subtitle as a new preset";
            btnAdd.Click += (_, __) => AddCurrentAsPreset();
            var btnUpdate = CreateSmallButton("Save", Color.FromRgb(22, 163, 74));
            btnUpdate.Padding = new Thickness(7, 2, 7, 2);
            btnUpdate.Margin = new Thickness(4, 0, 0, 0);
            btnUpdate.ToolTip = "Save Title & Subtitle changes to the selected preset";
            btnUpdate.Click += (_, __) => UpdateSelectedPreset();
            var btnUp = CreateSmallButton("▲", Color.FromRgb(51, 65, 85));
            btnUp.Padding = new Thickness(6, 2, 6, 2);
            btnUp.Margin = new Thickness(4, 0, 0, 0);
            btnUp.Click += (_, __) => MovePreset(-1);
            var btnDn = CreateSmallButton("▼", Color.FromRgb(51, 65, 85));
            btnDn.Padding = new Thickness(6, 2, 6, 2);
            btnDn.Margin = new Thickness(4, 0, 0, 0);
            btnDn.Click += (_, __) => MovePreset(1);
            var btnDel = CreateSmallButton("✕", Color.FromRgb(185, 28, 28));
            btnDel.Padding = new Thickness(6, 2, 6, 2);
            btnDel.Margin = new Thickness(4, 0, 0, 0);
            btnDel.Click += (_, __) => DeleteSelectedPreset();
            presetBtns.Children.Add(btnAdd);
            presetBtns.Children.Add(btnUpdate);
            presetBtns.Children.Add(btnUp);
            presetBtns.Children.Add(btnDn);
            presetBtns.Children.Add(btnDel);
            Grid.SetRow(presetBtns, 6);
            presetGrid.Children.Add(presetBtns);

            presetCard.Child = presetGrid;
            Grid.SetColumn(presetCard, 0);
            mainCols.Children.Add(presetCard);

            // RIGHT: Live text & styling
            var editCard = CreateCard();
            var editStack = new StackPanel();

            editStack.Children.Add(new TextBlock { Text = "LIVE LOWER THIRD CONTENT", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253)), Margin = new Thickness(0, 0, 0, 8) });

            _chkOneLine = new CheckBox
            {
                Content = "One-Line Mode (Single-line pill)",
                IsChecked = string.IsNullOrWhiteSpace(MainWindow.LowerThirdSubtitle),
                Foreground = new SolidColorBrush(Color.FromRgb(74, 222, 128)),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 8),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            _chkOneLine.Checked += (_, __) => { _txtSubtitle.IsEnabled = false; _txtSubtitle.Opacity = 0.45; ApplyLiveText(); };
            _chkOneLine.Unchecked += (_, __) => { _txtSubtitle.IsEnabled = true; _txtSubtitle.Opacity = 1.0; ApplyLiveText(); };
            editStack.Children.Add(_chkOneLine);

            editStack.Children.Add(new TextBlock { Text = "Title (Line 1):", FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)), Margin = new Thickness(0, 0, 0, 3) });
            _txtTitle = new TextBox
            {
                Text = MainWindow.LowerThirdTitle,
                Height = 32,
                FontSize = 13,
                Padding = new Thickness(8, 5, 8, 5),
                Background = new SolidColorBrush(Color.FromRgb(15, 20, 30)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                Margin = new Thickness(0, 0, 0, 8)
            };
            _txtTitle.TextChanged += (_, __) => ApplyLiveText();
            editStack.Children.Add(_txtTitle);

            editStack.Children.Add(new TextBlock { Text = "Subtitle / Designation (Line 2):", FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)), Margin = new Thickness(0, 0, 0, 3) });
            _txtSubtitle = new TextBox
            {
                Text = MainWindow.LowerThirdSubtitle,
                Height = 32,
                FontSize = 13,
                Padding = new Thickness(8, 5, 8, 5),
                Background = new SolidColorBrush(Color.FromRgb(15, 20, 30)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                Margin = new Thickness(0, 0, 0, 10)
            };
            _txtSubtitle.TextChanged += (_, __) => ApplyLiveText();
            if (_chkOneLine.IsChecked == true)
            {
                _txtSubtitle.IsEnabled = false;
                _txtSubtitle.Opacity = 0.45;
            }
            editStack.Children.Add(_txtSubtitle);

            // LIVE Badge & Location Band
            var badgeRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            badgeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            badgeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            badgeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var chkLive = new CheckBox
            {
                Content = "🔴 LIVE",
                IsChecked = MainWindow.LowerThirdShowLive,
                Foreground = new SolidColorBrush(Color.FromRgb(248, 113, 113)),
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            chkLive.Checked += (_, __) => { MainWindow.LowerThirdShowLive = true; _main.RefreshLowerThirdOverlayContent(save: true); };
            chkLive.Unchecked += (_, __) => { MainWindow.LowerThirdShowLive = false; _main.RefreshLowerThirdOverlayContent(save: true); };
            badgeRow.Children.Add(chkLive);

            var chkLoc = new CheckBox
            {
                Content = "📍 Location:",
                IsChecked = MainWindow.LowerThirdShowLocation,
                Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            chkLoc.Checked += (_, __) => { MainWindow.LowerThirdShowLocation = true; _main.RefreshLowerThirdOverlayContent(save: true); };
            chkLoc.Unchecked += (_, __) => { MainWindow.LowerThirdShowLocation = false; _main.RefreshLowerThirdOverlayContent(save: true); };
            Grid.SetColumn(chkLoc, 1);
            badgeRow.Children.Add(chkLoc);

            var txtLoc = new TextBox
            {
                Text = MainWindow.LowerThirdLocationText,
                Height = 28,
                FontSize = 12,
                Padding = new Thickness(6, 4, 6, 4),
                Background = new SolidColorBrush(Color.FromRgb(15, 20, 30)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85))
            };
            txtLoc.TextChanged += (_, __) =>
            {
                if (_isInitializing) return;
                MainWindow.LowerThirdLocationText = txtLoc.Text ?? "";
                _main.RefreshLowerThirdOverlayContent(save: true);
            };
            Grid.SetColumn(txtLoc, 2);
            badgeRow.Children.Add(txtLoc);
            editStack.Children.Add(badgeRow);

            // Colors
            var colorRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            _btnAccentColor = CreateColorButton("Accent", MainWindow.LowerThirdAccentColorHex);
            _btnAccentColor.Click += (_, __) => PickColor(ref MainWindow.LowerThirdAccentColorHex, _btnAccentColor);
            _btnBgColor = CreateColorButton("Background", MainWindow.LowerThirdBgColorHex);
            _btnBgColor.Margin = new Thickness(6, 0, 0, 0);
            _btnBgColor.Click += (_, __) => PickColor(ref MainWindow.LowerThirdBgColorHex, _btnBgColor);
            _btnTextColor = CreateColorButton("Text", MainWindow.LowerThirdTextColorHex);
            _btnTextColor.Margin = new Thickness(6, 0, 0, 0);
            _btnTextColor.Click += (_, __) => PickColor(ref MainWindow.LowerThirdTextColorHex, _btnTextColor);
            colorRow.Children.Add(_btnAccentColor);
            colorRow.Children.Add(_btnBgColor);
            colorRow.Children.Add(_btnTextColor);
            editStack.Children.Add(colorRow);

            // Position presets
            var posRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            var btnPosL = CreateSmallButton("Bottom-Left", Color.FromRgb(51, 65, 85));
            btnPosL.Click += (_, __) => SetPositionPreset(4, 84);
            var btnPosC = CreateSmallButton("Bottom-Center", Color.FromRgb(51, 65, 85));
            btnPosC.Margin = new Thickness(6, 0, 0, 0);
            btnPosC.Click += (_, __) => SetPositionPreset(50, 84);
            var btnPosR = CreateSmallButton("Bottom-Right", Color.FromRgb(51, 65, 85));
            btnPosR.Margin = new Thickness(6, 0, 0, 0);
            btnPosR.Click += (_, __) => SetPositionPreset(96, 84);
            posRow.Children.Add(btnPosL);
            posRow.Children.Add(btnPosC);
            posRow.Children.Add(btnPosR);
            editStack.Children.Add(posRow);

            // Sliders
            (_sldX, _txtXVal) = AddSliderRow(editStack, "Pos X:", 0, 100, MainWindow.LowerThirdXPercent, v => $"{v:0}%", v =>
            {
                MainWindow.LowerThirdXPercent = v;
                _main.RefreshLowerThirdOverlayContent(save: true);
            });
            (_sldY, _txtYVal) = AddSliderRow(editStack, "Pos Y:", 0, 100, MainWindow.LowerThirdYPercent, v => $"{v:0}%", v =>
            {
                MainWindow.LowerThirdYPercent = v;
                _main.RefreshLowerThirdOverlayContent(save: true);
            });
            (_, _txtScaleVal) = AddSliderRow(editStack, "Scale:", 60, 150, MainWindow.LowerThirdScalePercent, v => $"{v:0}%", v =>
            {
                MainWindow.LowerThirdScalePercent = v;
                _main.RefreshLowerThirdOverlayContent(save: true);
            });
            (_, _txtOpacityVal) = AddSliderRow(editStack, "Opacity:", 20, 100, MainWindow.LowerThirdOpacityPercent, v => $"{v:0}%", v =>
            {
                MainWindow.LowerThirdOpacityPercent = v;
                _main.RefreshLowerThirdOverlayContent(save: true);
            });
            (_, _txtAutoHideVal) = AddSliderRow(editStack, "Auto-Hide:", 0, 30, MainWindow.LowerThirdAutoHideSeconds, v => v < 0.5 ? "Off" : $"{v:0}s", v =>
            {
                MainWindow.LowerThirdAutoHideSeconds = v < 0.5 ? 0.0 : Math.Round(v);
                _main.SaveCurrentSettings();
            });

            editCard.Child = editStack;
            Grid.SetColumn(editCard, 2);
            mainCols.Children.Add(editCard);

            // BOTTOM BAR
            var bottomBar = new Grid();
            bottomBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottomBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _btnToggle = new Button
            {
                Width = 170,
                Height = 32,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            _btnToggle.Click += (_, __) =>
            {
                _main.SetLowerThirdOverlayActiveState(!MainWindow.IsLowerThirdOverlayEnabled);
                _main.SaveCurrentSettings();
            };
            var btnClose = CreateSmallButton("Close", Color.FromRgb(51, 65, 85));
            btnClose.Width = 90;
            btnClose.Height = 32;
            btnClose.Click += (_, __) => Close();
            Grid.SetColumn(_btnToggle, 0);
            Grid.SetColumn(btnClose, 1);
            bottomBar.Children.Add(_btnToggle);
            bottomBar.Children.Add(btnClose);
            Grid.SetRow(bottomBar, 2);
            root.Children.Add(bottomBar);

            Content = root;
            _isInitializing = false;
            RefreshToggleButton();
        }

        private void ApplyLiveText()
        {
            if (_isInitializing) return;
            MainWindow.LowerThirdTitle = _txtTitle.Text ?? "";
            MainWindow.LowerThirdSubtitle = (_chkOneLine.IsChecked == true) ? "" : (_txtSubtitle.Text ?? "");
            _main.RefreshLowerThirdOverlayContent(save: true);
        }

        private void LstPresets_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing || _lstPresets.SelectedItem is not LowerThirdPresetRow row) return;
            _isInitializing = true;
            _txtTitle.Text = row.Title;
            _txtSubtitle.Text = row.Subtitle;
            bool isOneLine = string.IsNullOrWhiteSpace(row.Subtitle);
            _chkOneLine.IsChecked = isOneLine;
            _txtSubtitle.IsEnabled = !isOneLine;
            _txtSubtitle.Opacity = isOneLine ? 0.45 : 1.0;
            _isInitializing = false;

            MainWindow.LowerThirdTitle = row.Title;
            MainWindow.LowerThirdSubtitle = isOneLine ? "" : row.Subtitle;
            _main.RefreshLowerThirdOverlayContent(save: true);
            if (_chkAutoShowOnSelect.IsChecked == true)
            {
                _main.SetLowerThirdOverlayActiveState(true);
                _main.SaveCurrentSettings();
            }
        }

        private void LstSinglePresets_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing || _lstSinglePresets.SelectedItem is not string title) return;
            _isInitializing = true;
            _txtTitle.Text = title;
            _chkOneLine.IsChecked = true;
            _txtSubtitle.IsEnabled = false;
            _txtSubtitle.Opacity = 0.45;
            _isInitializing = false;

            MainWindow.LowerThirdTitle = title;
            MainWindow.LowerThirdSubtitle = "";
            _main.RefreshLowerThirdOverlayContent(save: true);
            if (_chkAutoShowOnSelect.IsChecked == true)
            {
                _main.SetLowerThirdOverlayActiveState(true);
                _main.SaveCurrentSettings();
            }
        }

        private bool IsSingleLineTabActive => _presetTabs.SelectedIndex == 1;

        private void AddCurrentAsPreset()
        {
            string title = (_txtTitle.Text ?? "").Trim();
            if (IsSingleLineTabActive)
            {
                if (string.IsNullOrEmpty(title)) return;
                _singlePresets.Add(title);
                _lstSinglePresets.SelectedIndex = _singlePresets.Count - 1;
                SyncPresetsToMain();
                return;
            }
            string sub = (_txtSubtitle.Text ?? "").Trim();
            if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(sub)) return;
            _presets.Add(new LowerThirdPresetRow { Title = title, Subtitle = sub });
            _lstPresets.SelectedIndex = _presets.Count - 1;
            SyncPresetsToMain();
        }

        private void UpdateSelectedPreset()
        {
            string title = (_txtTitle.Text ?? "").Trim();
            if (IsSingleLineTabActive)
            {
                int sIdx = _lstSinglePresets.SelectedIndex;
                if (sIdx < 0 || sIdx >= _singlePresets.Count || string.IsNullOrEmpty(title)) return;
                _isInitializing = true;
                _singlePresets[sIdx] = title;
                _lstSinglePresets.SelectedIndex = sIdx;
                _isInitializing = false;
                SyncPresetsToMain();
                return;
            }
            int idx = _lstPresets.SelectedIndex;
            if (idx < 0 || idx >= _presets.Count) return;
            string sub = (_txtSubtitle.Text ?? "").Trim();
            if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(sub)) return;
            _isInitializing = true;
            _presets[idx] = new LowerThirdPresetRow { Title = title, Subtitle = sub };
            _lstPresets.SelectedIndex = idx;
            _isInitializing = false;
            SyncPresetsToMain();
        }

        private void MovePreset(int delta)
        {
            if (IsSingleLineTabActive)
            {
                int sIdx = _lstSinglePresets.SelectedIndex;
                int sTarget = sIdx + delta;
                if (sIdx < 0 || sTarget < 0 || sTarget >= _singlePresets.Count) return;
                var sItem = _singlePresets[sIdx];
                _singlePresets.RemoveAt(sIdx);
                _singlePresets.Insert(sTarget, sItem);
                _lstSinglePresets.SelectedIndex = sTarget;
                SyncPresetsToMain();
                return;
            }
            int idx = _lstPresets.SelectedIndex;
            int target = idx + delta;
            if (idx < 0 || target < 0 || target >= _presets.Count) return;
            var item = _presets[idx];
            _presets.RemoveAt(idx);
            _presets.Insert(target, item);
            _lstPresets.SelectedIndex = target;
            SyncPresetsToMain();
        }

        private void DeleteSelectedPreset()
        {
            if (IsSingleLineTabActive)
            {
                int sIdx = _lstSinglePresets.SelectedIndex;
                if (sIdx < 0 || sIdx >= _singlePresets.Count) return;
                _singlePresets.RemoveAt(sIdx);
                SyncPresetsToMain();
                return;
            }
            int idx = _lstPresets.SelectedIndex;
            if (idx < 0 || idx >= _presets.Count) return;
            _presets.RemoveAt(idx);
            SyncPresetsToMain();
        }

        private void SyncPresetsToMain()
        {
            MainWindow.LowerThirdPresets.Clear();
            foreach (var r in _presets)
                MainWindow.LowerThirdPresets.Add(new LowerThirdPresetConfig { Title = r.Title, Subtitle = r.Subtitle });
            MainWindow.LowerThirdSinglePresets.Clear();
            foreach (var s in _singlePresets)
                MainWindow.LowerThirdSinglePresets.Add(s);
            _main.SaveCurrentSettings();
        }

        private void SetPositionPreset(double x, double y)
        {
            _isInitializing = true;
            _sldX.Value = x;
            _sldY.Value = y;
            _txtXVal.Text = $"{x:0}%";
            _txtYVal.Text = $"{y:0}%";
            _isInitializing = false;
            MainWindow.LowerThirdXPercent = x;
            MainWindow.LowerThirdYPercent = y;
            _main.RefreshLowerThirdOverlayContent(save: true);
        }

        private void PickColor(ref string hexTarget, Button btn)
        {
            using var dlg = new System.Windows.Forms.ColorDialog();
            try
            {
                var c = (Color)ColorConverter.ConvertFromString(hexTarget);
                dlg.Color = System.Drawing.Color.FromArgb(c.A, c.R, c.G, c.B);
            }
            catch { }
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                hexTarget = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
                btn.Background = new SolidColorBrush(Color.FromRgb(dlg.Color.R, dlg.Color.G, dlg.Color.B));
                _main.RefreshLowerThirdOverlayContent(save: true);
            }
        }

        public void RefreshToggleButton()
        {
            bool on = MainWindow.IsLowerThirdOverlayEnabled;
            _btnToggle.Content = on ? "LOWER 3RD: ON" : "LOWER 3RD: OFF";
            _btnToggle.Background = new SolidColorBrush(on ? Color.FromRgb(46, 125, 50) : Color.FromRgb(66, 66, 66));
        }

        private static Border CreateCard() => new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(27, 34, 50)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(47, 58, 82)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10)
        };

        private static Button CreateSmallButton(string text, Color bg) => new Button
        {
            Content = text,
            Height = 26,
            Padding = new Thickness(10, 2, 10, 2),
            Background = new SolidColorBrush(bg),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Cursor = System.Windows.Input.Cursors.Hand
        };

        private static Button CreateColorButton(string label, string hex)
        {
            Color c = Color.FromRgb(15, 23, 42);
            try { c = (Color)ColorConverter.ConvertFromString(hex); } catch { }
            double lum = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
            return new Button
            {
                Content = label,
                Height = 26,
                Padding = new Thickness(10, 2, 10, 2),
                Background = new SolidColorBrush(c),
                Foreground = lum > 150 ? Brushes.Black : Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
                BorderThickness = new Thickness(1),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Cursor = System.Windows.Input.Cursors.Hand
            };
        }

        private (Slider, TextBlock) AddSliderRow(StackPanel parent, string label, double min, double max, double val, Func<double, string> fmt, Action<double> onChanged)
        {
            var g = new Grid { Margin = new Thickness(0, 2, 0, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });

            var lbl = new TextBlock { Text = label, FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)), VerticalAlignment = VerticalAlignment.Center };
            var txt = new TextBlock { Text = fmt(val), FontSize = 11, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            var sld = new Slider { Minimum = min, Maximum = max, Value = val, VerticalAlignment = VerticalAlignment.Center };
            sld.ValueChanged += (_, __) =>
            {
                txt.Text = fmt(sld.Value);
                if (!_isInitializing) onChanged(sld.Value);
            };
            Grid.SetColumn(lbl, 0);
            Grid.SetColumn(sld, 1);
            Grid.SetColumn(txt, 2);
            g.Children.Add(lbl);
            g.Children.Add(sld);
            g.Children.Add(txt);
            parent.Children.Add(g);
            return (sld, txt);
        }
    }
}

