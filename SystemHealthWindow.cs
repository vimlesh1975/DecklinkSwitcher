using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;
using Brush = System.Windows.Media.Brush;
using FontFamily = System.Windows.Media.FontFamily;

namespace DecklinkSwitcher
{
    public sealed class HealthSnapshot
    {
        public double CpuPercent { get; init; }
        public string ActivePgmSource { get; init; } = "-";
        public string OutputFormatLabel { get; init; } = "1080p25";
        public double AudioLevelL { get; init; } // 0..100
        public double AudioLevelR { get; init; } // 0..100
        public string RecordDirectory { get; init; } = "";
        public int ActiveInputsCount { get; init; }
        public int TotalInputsCount { get; init; }
        public int ActiveDskCount { get; init; }
        public bool WebRemoteRunning { get; init; }
        public int WebRemotePort { get; init; }
        public bool DeckLinkOutActive { get; init; }
    }

    /// <summary>
    /// Live System Health & Broadcast Telemetry HUD (CPU, RAM, Disk & Est. Record Time,
    /// Output FPS / Bitrate / Frame Drops, Stereo Audio Peak/Clip Monitor, and Always-on-Top mode).
    /// </summary>
    public sealed class SystemHealthWindow : Window
    {
        private readonly Func<HealthSnapshot> _getSnapshot;
        private readonly DispatcherTimer _timer;
        private readonly DateTime _openedUtc = DateTime.UtcNow;

        private readonly TextBlock _txtHeaderStatus;
        private readonly TextBlock _txtCpuVal;
        private readonly ProgressBar _barCpu;
        private readonly TextBlock _txtRamVal;
        private readonly ProgressBar _barRam;
        private readonly TextBlock _txtDiskVal;
        private readonly ProgressBar _barDisk;
        private readonly TextBlock _txtRecEst;
        private readonly TextBlock _txtProcMeta;

        private readonly ProgressBar _barAudL;
        private readonly ProgressBar _barAudR;
        private readonly TextBlock _txtAudPeak;
        private readonly TextBlock _txtAudClips;

        private readonly StackPanel _pnlOutputs;
        private readonly TextBlock _txtSummaryFooter;

        private double _peakL, _peakR;
        private int _clipCount;
        private long _lastFsFrames;
        private long _lastFsTick;

        public SystemHealthWindow(Func<HealthSnapshot> getSnapshot)
        {
            _getSnapshot = getSnapshot;

            Title = "📈 System Health & Broadcast Telemetry HUD";
            Width = 660;
            Height = 560;
            MinWidth = 520;
            MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(13, 17, 26));
            Foreground = Brushes.White;

            var root = new DockPanel { Margin = new Thickness(10) };

            // TOP BAR
            var topBar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var btnReset = new Button
            {
                Content = "↺ Reset Peaks",
                Height = 26, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(6, 0, 0, 0),
                Background = new SolidColorBrush(Color.FromRgb(51, 65, 85)), Foreground = Brushes.White,
                FontSize = 11, FontWeight = FontWeights.SemiBold, BorderThickness = new Thickness(0), Cursor = Cursors.Hand
            };
            btnReset.Click += (_, __) => { _peakL = 0; _peakR = 0; _clipCount = 0; TickRefresh(); };
            DockPanel.SetDock(btnReset, Dock.Right);
            topBar.Children.Add(btnReset);

            var chkTop = new ToggleButton
            {
                Content = "📌 Pin On Top",
                Height = 26, Padding = new Thickness(10, 0, 10, 0),
                Background = new SolidColorBrush(Color.FromRgb(30, 41, 59)), Foreground = Brushes.White,
                FontSize = 11, FontWeight = FontWeights.SemiBold, BorderThickness = new Thickness(0), Cursor = Cursors.Hand
            };
            chkTop.Checked += (_, __) => { Topmost = true; chkTop.Background = new SolidColorBrush(Color.FromRgb(14, 116, 144)); };
            chkTop.Unchecked += (_, __) => { Topmost = false; chkTop.Background = new SolidColorBrush(Color.FromRgb(30, 41, 59)); };
            DockPanel.SetDock(chkTop, Dock.Right);
            topBar.Children.Add(chkTop);

            _txtHeaderStatus = new TextBlock
            {
                Text = "● BROADCAST HEALTH  •  1080p25",
                FontSize = 13, FontWeight = FontWeights.Black,
                Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252)),
                VerticalAlignment = VerticalAlignment.Center
            };
            topBar.Children.Add(_txtHeaderStatus);
            DockPanel.SetDock(topBar, Dock.Top);
            root.Children.Add(topBar);

            // FOOTER
            _txtSummaryFooter = new TextBlock
            {
                Text = "Ready",
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                Margin = new Thickness(2, 6, 2, 0)
            };
            DockPanel.SetDock(_txtSummaryFooter, Dock.Bottom);
            root.Children.Add(_txtSummaryFooter);

            // MAIN SCROLLABLE BODY
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var mainStack = new StackPanel();

            // 1. SYSTEM RESOURCES (CPU, RAM, DISK)
            var sysGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            sysGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sysGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            sysGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sysGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            sysGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });

            var cpuCard = MakeMetricCard("CPU LOAD", out _txtCpuVal, out _barCpu, out _txtProcMeta);
            Grid.SetColumn(cpuCard, 0);
            sysGrid.Children.Add(cpuCard);

            var ramCard = MakeMetricCard("APP MEMORY", out _txtRamVal, out _barRam, out _);
            Grid.SetColumn(ramCard, 2);
            sysGrid.Children.Add(ramCard);

            var diskCard = MakeMetricCard("RECORD DISK", out _txtDiskVal, out _barDisk, out _txtRecEst);
            Grid.SetColumn(diskCard, 4);
            sysGrid.Children.Add(diskCard);

            mainStack.Children.Add(sysGrid);

            // 2. AUDIO BUS PEAK & CLIP MONITOR
            var audCard = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(20, 27, 42)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(45, 58, 84)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 8)
            };
            var audStack = new StackPanel();
            var audHdr = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            _txtAudClips = new TextBlock { Text = "Clips: 0", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(74, 222, 128)) };
            DockPanel.SetDock(_txtAudClips, Dock.Right);
            audHdr.Children.Add(_txtAudClips);
            _txtAudPeak = new TextBlock { Text = "Peak: -∞ dBFS", FontSize = 11, FontFamily = new FontFamily("Consolas"), Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253)), Margin = new Thickness(0, 0, 12, 0) };
            DockPanel.SetDock(_txtAudPeak, Dock.Right);
            audHdr.Children.Add(_txtAudPeak);
            audHdr.Children.Add(new TextBlock { Text = "🎚 PGM AUDIO BUS", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252)) });
            audStack.Children.Add(audHdr);

            _barAudL = MakeMeterRow(audStack, "L");
            _barAudR = MakeMeterRow(audStack, "R");
            audCard.Child = audStack;
            mainStack.Children.Add(audCard);

            // 3. LIVE OUTPUTS & FRAME DROP TELEMETRY
            var outCard = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(20, 27, 42)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(45, 58, 84)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8)
            };
            var outWrap = new StackPanel();
            outWrap.Children.Add(new TextBlock
            {
                Text = "📡 BROADCAST OUTPUTS & FRAME TELEMETRY",
                FontSize = 11, FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252)),
                Margin = new Thickness(0, 0, 0, 6)
            });
            _pnlOutputs = new StackPanel();
            outWrap.Children.Add(_pnlOutputs);
            outCard.Child = outWrap;
            mainStack.Children.Add(outCard);

            scroll.Content = mainStack;
            root.Children.Add(scroll);
            Content = root;

            _lastFsFrames = OutputManager.FrameServerOut.FramesSent;
            _lastFsTick = Environment.TickCount64;

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _timer.Tick += (_, __) => TickRefresh();
            Loaded += (_, __) => { TickRefresh(); _timer.Start(); };
            Closed += (_, __) => _timer.Stop();
        }

        private static Border MakeMetricCard(string title, out TextBlock valTb, out ProgressBar bar, out TextBlock subTb)
        {
            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(20, 27, 42)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(45, 58, 84)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8)
            };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title, FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)) });
            valTb = new TextBlock { Text = "--", FontSize = 17, FontWeight = FontWeights.Black, FontFamily = new FontFamily("Consolas"), Foreground = Brushes.White, Margin = new Thickness(0, 2, 0, 4) };
            sp.Children.Add(valTb);
            bar = new ProgressBar { Height = 6, Minimum = 0, Maximum = 100, Background = new SolidColorBrush(Color.FromRgb(15, 23, 42)), Foreground = new SolidColorBrush(Color.FromRgb(56, 189, 248)), BorderThickness = new Thickness(0) };
            sp.Children.Add(bar);
            subTb = new TextBlock { Text = "", FontSize = 9.5, Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)), Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            sp.Children.Add(subTb);
            card.Child = sp;
            return card;
        }

        private static ProgressBar MakeMeterRow(StackPanel parent, string ch)
        {
            var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(new TextBlock { Text = ch, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center });
            var pb = new ProgressBar
            {
                Height = 9, Minimum = 0, Maximum = 100,
                Background = new SolidColorBrush(Color.FromRgb(11, 15, 25)),
                Foreground = new SolidColorBrush(Color.FromRgb(34, 197, 94)),
                BorderThickness = new Thickness(0)
            };
            Grid.SetColumn(pb, 1);
            g.Children.Add(pb);
            parent.Children.Add(g);
            return pb;
        }

        private void TickRefresh()
        {
            try
            {
                var snap = _getSnapshot();
                _txtHeaderStatus.Text = $"● {snap.ActivePgmSource}  •  {snap.OutputFormatLabel}";

                // CPU
                double cpu = Math.Clamp(snap.CpuPercent, 0, 100);
                _txtCpuVal.Text = $"{cpu:0.0}%";
                _barCpu.Value = cpu;
                _barCpu.Foreground = LevelBrush(cpu, 65, 85);

                // RAM & Process
                using var proc = Process.GetCurrentProcess();
                double wsMb = proc.WorkingSet64 / (1024.0 * 1024.0);
                double gcMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
                _txtRamVal.Text = $"{wsMb:0} MB";
                _barRam.Value = Math.Clamp(wsMb / 4096.0 * 100.0, 2, 100);
                _barRam.Foreground = LevelBrush(wsMb, 2000, 3200);
                _txtProcMeta.Text = $"GC: {gcMb:0} MB • {proc.Threads.Count} threads";

                // Disk Space + Est. Record Time
                string recDir = string.IsNullOrWhiteSpace(snap.RecordDirectory)
                    ? Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
                    : snap.RecordDirectory;
                try
                {
                    string rootPath = Path.GetPathRoot(Path.GetFullPath(recDir)) ?? "C:\\";
                    var di = new DriveInfo(rootPath);
                    if (di.IsReady)
                    {
                        double freeGb = di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                        double totalGb = Math.Max(1.0, di.TotalSize / (1024.0 * 1024.0 * 1024.0));
                        double usedPct = Math.Clamp((1.0 - freeGb / totalGb) * 100.0, 0, 100);
                        _txtDiskVal.Text = $"{freeGb:0.0} GB";
                        _barDisk.Value = usedPct;
                        _barDisk.Foreground = freeGb < 5 ? Brushes.IndianRed : (freeGb < 20 ? Brushes.Orange : new SolidColorBrush(Color.FromRgb(34, 197, 94)));

                        double kbps = OutputManager.LclRecorder.IsRecording && OutputManager.LclRecorder.CurrentBitrateKbps > 100
                            ? OutputManager.LclRecorder.CurrentBitrateKbps
                            : 12000.0; // default 12 Mbps estimate
                        double bytesPerSec = (kbps * 1000.0) / 8.0;
                        double remSec = di.AvailableFreeSpace / Math.Max(1.0, bytesPerSec);
                        var ts = TimeSpan.FromSeconds(Math.Min(remSec, 359999));
                        _txtRecEst.Text = $"{rootPath} free • Est. {(int)ts.TotalHours:00}h {ts.Minutes:00}m @ {kbps / 1000.0:0.0} Mbps";
                    }
                }
                catch
                {
                    _txtDiskVal.Text = "N/A";
                    _txtRecEst.Text = "";
                }

                // Audio Bus
                double l = Math.Clamp(snap.AudioLevelL, 0, 100);
                double r = Math.Clamp(snap.AudioLevelR, 0, 100);
                _barAudL.Value = l;
                _barAudR.Value = r;
                _barAudL.Foreground = LevelBrush(l, 78, 94);
                _barAudR.Foreground = LevelBrush(r, 78, 94);
                if (l > _peakL) _peakL = l;
                if (r > _peakR) _peakR = r;
                if (l >= 98 || r >= 98) _clipCount++;

                double peakMax = Math.Max(_peakL, _peakR);
                string dbTxt = peakMax <= 0.5 ? "-∞ dBFS" : $"{20.0 * Math.Log10(peakMax / 100.0):0.0} dBFS";
                _txtAudPeak.Text = $"Peak: {dbTxt}";
                _txtAudClips.Text = _clipCount > 0 ? $"⚠ Clips: {_clipCount}" : "Clips: 0";
                _txtAudClips.Foreground = _clipCount > 0 ? Brushes.IndianRed : new SolidColorBrush(Color.FromRgb(74, 222, 128));

                // Outputs Table
                _pnlOutputs.Children.Clear();

                long nowTick = Environment.TickCount64;
                long fsFrames = OutputManager.FrameServerOut.FramesSent;
                double fsFps = OutputManager.FrameServerOut.IsRunning
                    ? Math.Max(0, (fsFrames - _lastFsFrames) / Math.Max(0.25, (nowTick - _lastFsTick) / 1000.0))
                    : 0;
                _lastFsFrames = fsFrames;
                _lastFsTick = nowTick;

                AddOutputRow("DeckLink SDI Output", snap.DeckLinkOutActive, snap.DeckLinkOutActive ? $"LIVE • {snap.OutputFormatLabel}" : "Software Mode / Idle");
                AddOutputRow("Local Recording", OutputManager.LclRecorder.IsRecording,
                    OutputManager.LclRecorder.IsRecording
                        ? $"● REC • {OutputManager.LclRecorder.CurrentFps:0.0} fps • {OutputManager.LclRecorder.CurrentBitrateKbps:0} kbps{(OutputManager.RecordCleanFeed ? " • Clean" : "")}"
                        : "Idle");
                AddOutputRow("ISO Recording", OutputManager.IsoRecorder.IsRecording,
                    OutputManager.IsoRecorder.IsRecording
                        ? $"● REC ({MainWindow.IsoRecordingSourceKey}) • {OutputManager.IsoRecorder.CurrentFps:0.0} fps • {OutputManager.IsoRecorder.CurrentBitrateKbps:0} kbps"
                        : "Idle");
                AddOutputRow("YouTube Stream 1", OutputManager.YtStreamer.IsStreaming,
                    OutputManager.YtStreamer.IsStreaming
                        ? $"● LIVE • {OutputManager.YtStreamer.CurrentFps:0.0} fps • {OutputManager.YtStreamer.CurrentBitrateKbps:0} / {OutputManager.YtStreamer.TargetBitrateKbps} kbps"
                        : "Offline");
                AddOutputRow("YouTube Stream 2", OutputManager.YtStreamer2.IsStreaming,
                    OutputManager.YtStreamer2.IsStreaming
                        ? $"● LIVE • {OutputManager.YtStreamer2.CurrentFps:0.0} fps • {OutputManager.YtStreamer2.CurrentBitrateKbps:0} kbps"
                        : "Offline");
                AddOutputRow("Facebook Live", OutputManager.FbStreamer.IsStreaming,
                    OutputManager.FbStreamer.IsStreaming
                        ? $"● LIVE • {OutputManager.FbStreamer.CurrentFps:0.0} fps • {OutputManager.FbStreamer.CurrentBitrateKbps:0} kbps"
                        : "Offline");
                AddOutputRow("SRT Output", OutputManager.SrtOut.IsStreaming,
                    OutputManager.SrtOut.IsStreaming
                        ? $"● LIVE • {OutputManager.SrtOut.CurrentFps:0.0} fps • {OutputManager.SrtOut.CurrentBitrateKbps:0} kbps"
                        : "Offline");
                AddOutputRow("NDI Output", OutputManager.NdiOut.IsRunning,
                    OutputManager.NdiOut.IsRunning
                        ? $"● LIVE • {(OutputManager.NdiOut.FillKeyAlphaMode ? "Fill+Key Alpha" : (OutputManager.NdiCleanFeed ? "Clean Feed" : "PGM"))}"
                        : "Offline");
                AddOutputRow("OMT Output", OutputManager.OmtOut.IsRunning,
                    OutputManager.OmtOut.IsRunning
                        ? $"● LIVE ({OutputManager.OmtOut.QualityName}) • Drop V:{OutputManager.OmtOut.DroppedVideoFrames} A:{OutputManager.OmtOut.DroppedAudioPackets}"
                        : "Offline",
                    warn: OutputManager.OmtOut.IsRunning && (OutputManager.OmtOut.DroppedVideoFrames > 0 || OutputManager.OmtOut.DroppedAudioPackets > 0));
                AddOutputRow("wTVision R3 FrameServer Out", OutputManager.FrameServerOut.IsRunning,
                    OutputManager.FrameServerOut.IsRunning
                        ? $"● LIVE ({OutputManager.FrameServerOut.ChannelName}) • {fsFps:0.0} fps • {fsFrames:N0} fr"
                        : "Offline");
                AddOutputRow("Virtual Cam / Spout2 / UDP / HLS",
                    OutputManager.VirtualCamOut.IsRunning || OutputManager.SpoutOut.IsRunning || OutputManager.UdpOut.IsStreaming || OutputManager.HlsOut.IsStreaming,
                    BuildMiscOutputsText());
                AddOutputRow("Web Remote & Tally", snap.WebRemoteRunning,
                    snap.WebRemoteRunning ? $"● LISTENING on port {snap.WebRemotePort}" : "Stopped");

                var up = DateTime.UtcNow - _openedUtc;
                _txtSummaryFooter.Text = $"Hardware Signals: {snap.ActiveInputsCount}/{snap.TotalInputsCount}  •  Active DSKs/CGs: {snap.ActiveDskCount}  •  HUD Uptime: {up:hh\\:mm\\:ss}";
            }
            catch { }
        }

        private static string BuildMiscOutputsText()
        {
            var active = new List<string>();
            if (OutputManager.VirtualCamOut.IsRunning) active.Add("VCam");
            if (OutputManager.SpoutOut.IsRunning) active.Add("Spout2");
            if (OutputManager.UdpOut.IsStreaming) active.Add("UDP");
            if (OutputManager.HlsOut.IsStreaming) active.Add("HLS");
            if (DeckLinkAuxOutputManager.HasAnyRunning()) active.Add("DeckLink Aux");
            return active.Count > 0 ? "● LIVE: " + string.Join(", ", active) : "All Idle";
        }

        private void AddOutputRow(string name, bool isActive, string detail, bool warn = false)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(195) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var dotColor = !isActive
                ? Color.FromRgb(100, 116, 139)
                : (warn ? Color.FromRgb(251, 191, 36) : Color.FromRgb(74, 222, 128));

            var lbl = new TextBlock
            {
                Text = name,
                FontSize = 11,
                FontWeight = isActive ? FontWeights.Bold : FontWeights.Normal,
                Foreground = isActive ? Brushes.White : new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                VerticalAlignment = VerticalAlignment.Center
            };
            var val = new TextBlock
            {
                Text = detail,
                FontSize = 10.5,
                FontFamily = new FontFamily("Consolas"),
                Foreground = new SolidColorBrush(dotColor),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(lbl, 0);
            Grid.SetColumn(val, 1);
            row.Children.Add(lbl);
            row.Children.Add(val);
            _pnlOutputs.Children.Add(row);
        }

        private static Brush LevelBrush(double val, double warnAt, double critAt)
        {
            if (val >= critAt) return Brushes.IndianRed;
            if (val >= warnAt) return new SolidColorBrush(Color.FromRgb(245, 158, 11));
            return new SolidColorBrush(Color.FromRgb(34, 197, 94));
        }
    }
}
