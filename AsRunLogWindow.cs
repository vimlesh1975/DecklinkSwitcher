using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace DecklinkSwitcher
{
    public sealed class AsRunLogWindow : Window
    {
        private readonly ObservableCollection<AsRunEntry> _rows = new();
        private readonly DataGrid _grid;

        public AsRunLogWindow()
        {
            Title = "As-Run Broadcast Log";
            Width = 960;
            Height = 560;
            MinWidth = 700;
            MinHeight = 380;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(18, 22, 32));
            Foreground = Brushes.White;

            var root = new Grid { Margin = new Thickness(12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            bar.Children.Add(new TextBlock
            {
                Text = "📋 AS-RUN LOG (Auto-Recorded)",
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 16, 0)
            });

            Button MakeBtn(string text, Color bg, RoutedEventHandler click)
            {
                var b = new Button
                {
                    Content = text,
                    Height = 28,
                    Padding = new Thickness(10, 0, 10, 0),
                    Margin = new Thickness(0, 0, 8, 0),
                    Background = new System.Windows.Media.SolidColorBrush(bg),
                    Foreground = Brushes.White,
                    FontWeight = FontWeights.SemiBold,
                    Cursor = Cursors.Hand
                };
                b.Click += click;
                return b;
            }

            bar.Children.Add(MakeBtn("Export CSV...", Color.FromRgb(37, 99, 235), (_, __) =>
            {
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "Export As-Run Log CSV",
                    Filter = "CSV Files (*.csv)|*.csv",
                    FileName = $"asrun_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.csv"
                };
                if (dlg.ShowDialog() == true)
                {
                    AsRunLogger.ExportCsv(dlg.FileName);
                }
            }));

            bar.Children.Add(MakeBtn("Open Log Folder", Color.FromRgb(55, 65, 81), (_, __) =>
            {
                try
                {
                    Directory.CreateDirectory(AsRunLogger.LogDirectory);
                    Process.Start(new ProcessStartInfo { FileName = AsRunLogger.LogDirectory, UseShellExecute = true });
                }
                catch { }
            }));

            bar.Children.Add(MakeBtn("Clear View", Color.FromRgb(153, 27, 27), (_, __) =>
            {
                AsRunLogger.ClearInMemory();
                _rows.Clear();
            }));

            Grid.SetRow(bar, 0);
            root.Children.Add(bar);

            _grid = new DataGrid
            {
                ItemsSource = _rows,
                AutoGenerateColumns = false,
                IsReadOnly = true,
                CanUserAddRows = false,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                Background = new System.Windows.Media.SolidColorBrush(Color.FromRgb(15, 23, 42)),
                RowBackground = new System.Windows.Media.SolidColorBrush(Color.FromRgb(22, 29, 46)),
                AlternatingRowBackground = new System.Windows.Media.SolidColorBrush(Color.FromRgb(28, 37, 58)),
                Foreground = Brushes.White,
                BorderBrush = new System.Windows.Media.SolidColorBrush(Color.FromRgb(71, 85, 105)),
                FontSize = 12
            };

            void AddCol(string header, string binding, double width)
            {
                _grid.Columns.Add(new DataGridTextColumn
                {
                    Header = header,
                    Binding = new Binding(binding),
                    Width = width
                });
            }

            AddCol("Time", nameof(AsRunEntry.TimeText), 100);
            AddCol("Event", nameof(AsRunEntry.EventType), 95);
            AddCol("Source / Target", nameof(AsRunEntry.Source), 210);
            AddCol("Transition / State", nameof(AsRunEntry.Transition), 140);
            AddCol("Duration", nameof(AsRunEntry.DurationText), 95);
            AddCol("Active Graphics", nameof(AsRunEntry.ActiveGraphics), 220);
            AddCol("Details", nameof(AsRunEntry.Details), 160);

            Grid.SetRow(_grid, 1);
            root.Children.Add(_grid);

            var footer = new TextBlock
            {
                Text = $"Daily CSV logs auto-saved in: {AsRunLogger.LogDirectory}",
                Foreground = Brushes.Gray,
                FontSize = 11,
                Margin = new Thickness(0, 8, 0, 0)
            };
            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            Content = root;

            foreach (var e in AsRunLogger.GetSnapshot()) _rows.Add(e);
            if (_rows.Count > 0) _grid.ScrollIntoView(_rows[_rows.Count - 1]);

            AsRunLogger.OnEntryAdded += OnEntryAdded;
            Closed += (_, __) => AsRunLogger.OnEntryAdded -= OnEntryAdded;
        }

        private void OnEntryAdded(AsRunEntry entry)
        {
            Dispatcher.BeginInvoke(() =>
            {
                _rows.Add(entry);
                _grid.Items.Refresh();
                _grid.ScrollIntoView(entry);
            });
        }
    }
}

