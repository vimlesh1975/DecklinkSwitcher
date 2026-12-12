using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace DecklinkSwitcher
{
    public sealed class MediaPlaylistWindow : Window
    {
        private readonly List<string> _playlist;
        private readonly Func<int> _getCurrentIndex;
        private readonly Action<int, bool> _playOrCueIndex;
        private readonly Action<bool> _setAutoAdvance;
        private readonly Func<bool> _getAutoAdvance;
        private readonly Action _onPlaylistChanged;

        private readonly ListBox _listBox;
        private readonly CheckBox _chkAutoAdvance;

        public MediaPlaylistWindow(
            Window owner,
            List<string> playlist,
            Func<int> getCurrentIndex,
            Action<int, bool> playOrCueIndex,
            Func<bool> getAutoAdvance,
            Action<bool> setAutoAdvance,
            Action onPlaylistChanged)
        {
            Owner = owner;
            _playlist = playlist;
            _getCurrentIndex = getCurrentIndex;
            _playOrCueIndex = playOrCueIndex;
            _getAutoAdvance = getAutoAdvance;
            _setAutoAdvance = setAutoAdvance;
            _onPlaylistChanged = onPlaylistChanged;

            Title = "Clip Player Playlist";
            Width = 520;
            Height = 440;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(17, 22, 34));
            Foreground = new SolidColorBrush(Color.FromRgb(226, 232, 240));

            var root = new Grid { Margin = new Thickness(12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var topBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            topBar.Children.Add(MakeBtn("+ Add Clips...", Color.FromRgb(37, 99, 235), AddClips_Click));
            topBar.Children.Add(MakeBtn("▲ Up", Color.FromRgb(51, 65, 85), MoveUp_Click));
            topBar.Children.Add(MakeBtn("▼ Down", Color.FromRgb(51, 65, 85), MoveDown_Click));
            topBar.Children.Add(MakeBtn("Remove", Color.FromRgb(153, 27, 27), Remove_Click));
            topBar.Children.Add(MakeBtn("Clear", Color.FromRgb(71, 85, 105), Clear_Click));
            Grid.SetRow(topBar, 0);
            root.Children.Add(topBar);

            _listBox = new ListBox
            {
                Background = new SolidColorBrush(Color.FromRgb(11, 15, 24)),
                Foreground = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                BorderThickness = new Thickness(1),
                FontSize = 12.5,
                Padding = new Thickness(4)
            };
            _listBox.MouseDoubleClick += (_, _) =>
            {
                if (_listBox.SelectedIndex >= 0)
                {
                    _playOrCueIndex(_listBox.SelectedIndex, true);
                    RefreshList(_listBox.SelectedIndex);
                }
            };
            Grid.SetRow(_listBox, 1);
            root.Children.Add(_listBox);

            var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            _chkAutoAdvance = new CheckBox
            {
                Content = "Auto-Advance to Next Clip",
                IsChecked = _getAutoAdvance(),
                Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                VerticalAlignment = VerticalAlignment.Center
            };
            _chkAutoAdvance.Checked += (_, _) => _setAutoAdvance(true);
            _chkAutoAdvance.Unchecked += (_, _) => _setAutoAdvance(false);
            DockPanel.SetDock(_chkAutoAdvance, Dock.Left);
            bottom.Children.Add(_chkAutoAdvance);

            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            rightBtns.Children.Add(MakeBtn("⏸ Cue Selected", Color.FromRgb(71, 85, 105), (_, _) =>
            {
                if (_listBox.SelectedIndex >= 0)
                {
                    _playOrCueIndex(_listBox.SelectedIndex, false);
                    RefreshList(_listBox.SelectedIndex);
                }
            }));
            rightBtns.Children.Add(MakeBtn("▶ Play Selected", Color.FromRgb(22, 163, 74), (_, _) =>
            {
                if (_listBox.SelectedIndex >= 0)
                {
                    _playOrCueIndex(_listBox.SelectedIndex, true);
                    RefreshList(_listBox.SelectedIndex);
                }
            }));
            bottom.Children.Add(rightBtns);
            Grid.SetRow(bottom, 2);
            root.Children.Add(bottom);

            Content = root;
            RefreshList(_getCurrentIndex());
        }

        private static Button MakeBtn(string text, Color bg, RoutedEventHandler click)
        {
            var b = new Button
            {
                Content = text,
                Background = new SolidColorBrush(bg),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 0, 6, 0),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand
            };
            b.Click += click;
            return b;
        }

        public void RefreshList(int? selectIndex = null)
        {
            int cur = _getCurrentIndex();
            int sel = selectIndex ?? _listBox.SelectedIndex;
            _listBox.Items.Clear();
            for (int i = 0; i < _playlist.Count; i++)
            {
                string marker = (i == cur) ? "▶ " : "   ";
                string name = Path.GetFileName(_playlist[i]);
                _listBox.Items.Add($"{marker}{i + 1}. {name}");
            }
            if (sel >= 0 && sel < _listBox.Items.Count)
                _listBox.SelectedIndex = sel;
        }

        private void AddClips_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Multiselect = true,
                Filter = "All Files (*.*)|*.*|Video and Image Files|*.mp4;*.mkv;*.avi;*.mov;*.wmv;*.flv;*.webm;*.ts;*.mxf;*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.gif"
            };
            if (dlg.ShowDialog() == true && dlg.FileNames.Length > 0)
            {
                _playlist.AddRange(dlg.FileNames);
                _onPlaylistChanged();
                RefreshList(_playlist.Count - 1);
            }
        }

        private void MoveUp_Click(object sender, RoutedEventArgs e)
        {
            int idx = _listBox.SelectedIndex;
            if (idx <= 0) return;
            (_playlist[idx - 1], _playlist[idx]) = (_playlist[idx], _playlist[idx - 1]);
            _onPlaylistChanged();
            RefreshList(idx - 1);
        }

        private void MoveDown_Click(object sender, RoutedEventArgs e)
        {
            int idx = _listBox.SelectedIndex;
            if (idx < 0 || idx >= _playlist.Count - 1) return;
            (_playlist[idx + 1], _playlist[idx]) = (_playlist[idx], _playlist[idx + 1]);
            _onPlaylistChanged();
            RefreshList(idx + 1);
        }

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            int idx = _listBox.SelectedIndex;
            if (idx < 0 || idx >= _playlist.Count) return;
            _playlist.RemoveAt(idx);
            _onPlaylistChanged();
            RefreshList(Math.Min(idx, _playlist.Count - 1));
        }

        private void Clear_Click(object sender, RoutedEventArgs e)
        {
            _playlist.Clear();
            _onPlaylistChanged();
            RefreshList(-1);
        }
    }
}

