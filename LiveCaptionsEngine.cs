using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Thread-safe blocking ring-buffer Stream feeding 16 kHz 16-bit mono PCM into System.Speech.
    /// </summary>
    internal sealed class PcmRingAudioStream : Stream
    {
        private readonly byte[] _buf;
        private int _readPos;
        private int _writePos;
        private int _count;
        private readonly object _lock = new();
        private volatile bool _closed;

        public PcmRingAudioStream(int capacityBytes = 16000 * 2 * 4) // 4 seconds @ 16kHz mono 16-bit
        {
            _buf = new byte[capacityBytes];
        }

        public void WritePcm(byte[] data, int offset, int count)
        {
            if (_closed || count <= 0) return;
            lock (_lock)
            {
                if (_closed) return;
                for (int i = 0; i < count; i++)
                {
                    _buf[_writePos] = data[offset + i];
                    _writePos = (_writePos + 1) % _buf.Length;
                    if (_count < _buf.Length)
                        _count++;
                    else
                        _readPos = (_readPos + 1) % _buf.Length; // overwrite oldest
                }
                Monitor.PulseAll(_lock);
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            lock (_lock)
            {
                while (_count == 0 && !_closed)
                {
                    Monitor.Wait(_lock, 100);
                }
                if (_closed && _count == 0) return 0;

                int toRead = Math.Min(count, _count);
                for (int i = 0; i < toRead; i++)
                {
                    buffer[offset + i] = _buf[_readPos];
                    _readPos = (_readPos + 1) % _buf.Length;
                }
                _count -= toRead;
                return toRead;
            }
        }

        public override void Close()
        {
            lock (_lock)
            {
                _closed = true;
                Monitor.PulseAll(_lock);
            }
            base.Close();
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => 0;
        public override void SetLength(long value) { }
        public override void Write(byte[] buffer, int offset, int count) => WritePcm(buffer, offset, count);
    }

    public sealed class CaptionLanguageOption
    {
        public string CultureName { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public override string ToString() => DisplayName;
    }

    /// <summary>
    /// Real-time speech-to-text Live Captions engine powered by Windows Speech Recognition (offline).
    /// Supports Default Microphone or live PGM Program Audio (48kHz stereo -> 16kHz mono downmix).
    /// </summary>
    public sealed class LiveCaptionsEngine : IDisposable
    {
        private readonly object _lock = new();
        private SpeechRecognitionEngine? _engine;
        private PcmRingAudioStream? _pgmStream;
        private readonly List<(DateTime Utc, string Text)> _transcript = new();
        private string _committedTail = "";
        private string _liveHypothesis = "";
        private long _lastSpeechTick = Stopwatch.GetTimestamp();

        public bool IsListening { get; private set; }
        public string InputMode { get; set; } = "Microphone"; // "Microphone" or "PGM Audio"
        public string CultureName { get; set; } = "";
        public string CurrentDisplayText { get; private set; } = "";
        public string LastError { get; private set; } = "";

        public event Action<string>? OnCaptionChanged;
        public event Action<bool, string>? OnStateChanged;

        public static List<CaptionLanguageOption> ListInstalledLanguages()
        {
            var list = new List<CaptionLanguageOption>();
            try
            {
                foreach (var info in SpeechRecognitionEngine.InstalledRecognizers())
                {
                    list.Add(new CaptionLanguageOption
                    {
                        CultureName = info.Culture.Name,
                        DisplayName = $"{info.Culture.DisplayName} [{info.Culture.Name}]"
                    });
                }
            }
            catch { }
            return list;
        }

        public bool Start(string inputMode, string cultureName = "")
        {
            Stop();
            InputMode = string.IsNullOrWhiteSpace(inputMode) ? "Microphone" : inputMode;
            CultureName = (cultureName ?? "").Trim();
            LastError = "";

            lock (_lock)
            {
                try
                {
                    _engine = CreateRecognizer(CultureName);
                    CultureName = _engine.RecognizerInfo.Culture.Name;
                    _engine.LoadGrammar(new DictationGrammar());
                    _engine.InitialSilenceTimeout = TimeSpan.Zero;
                    _engine.BabbleTimeout = TimeSpan.Zero;
                    _engine.EndSilenceTimeout = TimeSpan.FromMilliseconds(450);
                    _engine.EndSilenceTimeoutAmbiguous = TimeSpan.FromMilliseconds(600);

                    if (string.Equals(InputMode, "PGM Audio", StringComparison.OrdinalIgnoreCase))
                    {
                        _pgmStream = new PcmRingAudioStream();
                        var fmt = new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono);
                        _engine.SetInputToAudioStream(_pgmStream, fmt);
                    }
                    else
                    {
                        _engine.SetInputToDefaultAudioDevice();
                    }

                    _engine.SpeechHypothesized += Engine_SpeechHypothesized;
                    _engine.SpeechRecognized += Engine_SpeechRecognized;
                    _engine.RecognizeAsync(RecognizeMode.Multiple);

                    IsListening = true;
                    _lastSpeechTick = Stopwatch.GetTimestamp();
                    OnStateChanged?.Invoke(true, $"Listening ({InputMode} • {CultureName})");
                    return true;
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    CleanupLocked();
                    OnStateChanged?.Invoke(false, "Error: " + ex.Message);
                    return false;
                }
            }
        }

        private static SpeechRecognitionEngine CreateRecognizer(string preferredCulture)
        {
            var all = SpeechRecognitionEngine.InstalledRecognizers();
            if (!string.IsNullOrWhiteSpace(preferredCulture))
            {
                foreach (var info in all)
                {
                    if (string.Equals(info.Culture.Name, preferredCulture, StringComparison.OrdinalIgnoreCase))
                        return new SpeechRecognitionEngine(info);
                }
            }
            foreach (var info in all)
            {
                if (info.Culture.Name.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                    return new SpeechRecognitionEngine(info);
            }
            if (all.Count > 0) return new SpeechRecognitionEngine(all[0]);
            throw new InvalidOperationException("No Windows Speech Recognition engine is installed.");
        }

        /// <summary>
        /// Feeds 48 kHz 16-bit interleaved stereo PCM from PGM audio mixer into the 16 kHz mono recognizer.
        /// Zero overhead when not listening in PGM Audio mode.
        /// </summary>
        public unsafe void FeedPgmAudio48kStereo(IntPtr interleavedStereoPtr, int sampleFrames)
        {
            if (!IsListening || _pgmStream == null || interleavedStereoPtr == IntPtr.Zero || sampleFrames < 3)
                return;

            // Decimate 48 kHz -> 16 kHz (3:1) and average L+R to mono
            int outSamples = sampleFrames / 3;
            byte[] mono16k = new byte[outSamples * 2];
            short* src = (short*)interleavedStereoPtr;
            int outIdx = 0;
            for (int f = 0; f + 2 < sampleFrames && outIdx < outSamples; f += 3)
            {
                int sum = src[f * 2] + src[f * 2 + 1]
                        + src[(f + 1) * 2] + src[(f + 1) * 2 + 1]
                        + src[(f + 2) * 2] + src[(f + 2) * 2 + 1];
                short s = (short)Math.Clamp(sum / 6, -32768, 32767);
                mono16k[outIdx * 2] = (byte)(s & 0xFF);
                mono16k[outIdx * 2 + 1] = (byte)((s >> 8) & 0xFF);
                outIdx++;
            }
            _pgmStream.WritePcm(mono16k, 0, outIdx * 2);
        }

        private void Engine_SpeechHypothesized(object? sender, SpeechHypothesizedEventArgs e)
        {
            string txt = e.Result?.Text?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(txt)) return;
            lock (_lock)
            {
                _liveHypothesis = txt;
                _lastSpeechTick = Stopwatch.GetTimestamp();
                RebuildDisplayTextLocked();
            }
            OnCaptionChanged?.Invoke(CurrentDisplayText);
        }

        private void Engine_SpeechRecognized(object? sender, SpeechRecognizedEventArgs e)
        {
            string txt = e.Result?.Text?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(txt)) return;
            lock (_lock)
            {
                _liveHypothesis = "";
                _committedTail = string.IsNullOrWhiteSpace(_committedTail) ? txt : (_committedTail + " " + txt);
                if (_committedTail.Length > 140)
                    _committedTail = _committedTail.Substring(_committedTail.Length - 140).TrimStart();
                _transcript.Add((DateTime.UtcNow, txt));
                _lastSpeechTick = Stopwatch.GetTimestamp();
                RebuildDisplayTextLocked();
            }
            OnCaptionChanged?.Invoke(CurrentDisplayText);
        }

        private void RebuildDisplayTextLocked()
        {
            string combined = string.IsNullOrWhiteSpace(_liveHypothesis)
                ? _committedTail
                : (string.IsNullOrWhiteSpace(_committedTail) ? _liveHypothesis : _committedTail + " " + _liveHypothesis);

            CurrentDisplayText = FormatTwoBroadcastLines(combined, 54);
        }

        private static string FormatTwoBroadcastLines(string text, int maxCharsPerLine)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            var words = text.Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            var lines = new List<string>();
            var cur = new StringBuilder();
            foreach (var w in words)
            {
                if (cur.Length > 0 && cur.Length + 1 + w.Length > maxCharsPerLine)
                {
                    lines.Add(cur.ToString());
                    cur.Clear();
                }
                if (cur.Length > 0) cur.Append(' ');
                cur.Append(w);
            }
            if (cur.Length > 0) lines.Add(cur.ToString());

            if (lines.Count <= 2) return string.Join("\n", lines);
            return lines[lines.Count - 2] + "\n" + lines[lines.Count - 1];
        }

        public bool CheckAutoClear(double timeoutSeconds)
        {
            if (timeoutSeconds <= 0) return false;
            bool cleared = false;
            lock (_lock)
            {
                if (!string.IsNullOrEmpty(CurrentDisplayText))
                {
                    double idle = (Stopwatch.GetTimestamp() - _lastSpeechTick) / (double)Stopwatch.Frequency;
                    if (idle >= timeoutSeconds)
                    {
                        _committedTail = "";
                        _liveHypothesis = "";
                        CurrentDisplayText = "";
                        cleared = true;
                    }
                }
            }
            if (cleared) OnCaptionChanged?.Invoke("");
            return cleared;
        }

        public void ClearNow()
        {
            lock (_lock)
            {
                _committedTail = "";
                _liveHypothesis = "";
                CurrentDisplayText = "";
            }
            OnCaptionChanged?.Invoke("");
        }

        public string ExportTranscriptText()
        {
            lock (_lock)
            {
                var sb = new StringBuilder();
                foreach (var (utc, txt) in _transcript)
                    sb.AppendLine($"[{utc.ToLocalTime():HH:mm:ss}] {txt}");
                return sb.ToString();
            }
        }

        public void Stop()
        {
            bool wasListening;
            lock (_lock)
            {
                wasListening = IsListening;
                IsListening = false;
                CleanupLocked();
            }
            if (wasListening) OnStateChanged?.Invoke(false, "Stopped");
        }

        private void CleanupLocked()
        {
            try { _pgmStream?.Close(); } catch { }
            try { _pgmStream?.Dispose(); } catch { }
            _pgmStream = null;

            if (_engine != null)
            {
                try { _engine.SpeechHypothesized -= Engine_SpeechHypothesized; } catch { }
                try { _engine.SpeechRecognized -= Engine_SpeechRecognized; } catch { }
                try { _engine.RecognizeAsyncCancel(); } catch { }
                try { _engine.Dispose(); } catch { }
                _engine = null;
            }
        }

        public void Dispose() => Stop();
    }

    public sealed class LiveCaptionsEditorWindow : Window
    {
        private readonly MainWindow _main;
        private readonly Button _btnListen;
        private readonly Button _btnOnAir;
        private readonly ComboBox _cmbSource;
        private readonly ComboBox _cmbLang;
        private readonly TextBlock _txtStatus;
        private readonly TextBox _txtLivePreview;
        private bool _loading = true;

        public LiveCaptionsEditorWindow(MainWindow main)
        {
            _main = main;

            Title = "Live Captions — Real-Time Speech-to-Text (CC)";
            Width = 560;
            Height = 575;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(18, 22, 32));
            Foreground = Brushes.White;

            var root = new StackPanel { Margin = new Thickness(14) };

            // Top row: Source + Listen + On Air + Clear
            var topBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 10), VerticalAlignment = VerticalAlignment.Center };
            topBar.Children.Add(new TextBlock { Text = "Audio Input:", Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 4) });

            _cmbSource = new ComboBox { Width = 132, Height = 28, Margin = new Thickness(0, 0, 8, 4) };
            _cmbSource.Items.Add("Microphone");
            _cmbSource.Items.Add("PGM Audio");
            _cmbSource.SelectedItem = MainWindow.CaptionsInputMode;
            if (_cmbSource.SelectedIndex < 0) _cmbSource.SelectedIndex = 0;
            _cmbSource.SelectionChanged += (_, __) =>
            {
                if (_loading) return;
                MainWindow.CaptionsInputMode = _cmbSource.SelectedItem?.ToString() ?? "Microphone";
                _main.SaveCurrentSettings();
                if (MainWindow.CaptionsEngine.IsListening)
                    MainWindow.CaptionsEngine.Start(MainWindow.CaptionsInputMode, MainWindow.CaptionsLanguageCulture);
            };
            topBar.Children.Add(_cmbSource);

            _btnListen = new Button { Height = 28, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 4), Foreground = Brushes.White, FontWeight = FontWeights.Bold, Cursor = Cursors.Hand };
            _btnListen.Click += (_, __) =>
            {
                if (MainWindow.CaptionsEngine.IsListening)
                    MainWindow.CaptionsEngine.Stop();
                else
                {
                    MainWindow.CaptionsInputMode = _cmbSource.SelectedItem?.ToString() ?? "Microphone";
                    if (_cmbLang.SelectedItem is CaptionLanguageOption opt)
                        MainWindow.CaptionsLanguageCulture = opt.CultureName;
                    if (MainWindow.CaptionsEngine.Start(MainWindow.CaptionsInputMode, MainWindow.CaptionsLanguageCulture))
                        _main.SetCaptionsOverlayActiveState(true);
                }
                RefreshButtons();
            };
            topBar.Children.Add(_btnListen);

            _btnOnAir = new Button { Height = 28, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 4), Foreground = Brushes.White, FontWeight = FontWeights.Bold, Cursor = Cursors.Hand };
            _btnOnAir.Click += (_, __) =>
            {
                _main.SetCaptionsOverlayActiveState(!MainWindow.IsCaptionsOverlayEnabled);
                RefreshButtons();
            };
            topBar.Children.Add(_btnOnAir);

            var btnClear = new Button { Content = "Clear", Height = 28, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 0, 4), Background = new SolidColorBrush(Color.FromRgb(71, 85, 105)), Foreground = Brushes.White, Cursor = Cursors.Hand };
            btnClear.Click += (_, __) => MainWindow.CaptionsEngine.ClearNow();
            topBar.Children.Add(btnClear);

            root.Children.Add(topBar);

            // Language selector row
            var langRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            langRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            langRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            langRow.Children.Add(new TextBlock { Text = "Speech Language:", Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });

            _cmbLang = new ComboBox
            {
                Height = 26,
                ToolTip = "Installed Windows Speech Recognition languages. Add more in Windows Settings → Time & Language → Speech."
            };
            var langs = LiveCaptionsEngine.ListInstalledLanguages();
            foreach (var l in langs) _cmbLang.Items.Add(l);
            var matchedLang = langs.Find(l => string.Equals(l.CultureName, MainWindow.CaptionsLanguageCulture, StringComparison.OrdinalIgnoreCase));
            if (matchedLang != null) _cmbLang.SelectedItem = matchedLang;
            else if (_cmbLang.Items.Count > 0) _cmbLang.SelectedIndex = 0;

            _cmbLang.SelectionChanged += (_, __) =>
            {
                if (_loading || _cmbLang.SelectedItem is not CaptionLanguageOption opt) return;
                MainWindow.CaptionsLanguageCulture = opt.CultureName;
                _main.SaveCurrentSettings();
                if (MainWindow.CaptionsEngine.IsListening)
                    MainWindow.CaptionsEngine.Start(MainWindow.CaptionsInputMode, MainWindow.CaptionsLanguageCulture);
            };
            Grid.SetColumn(_cmbLang, 1);
            langRow.Children.Add(_cmbLang);
            root.Children.Add(langRow);

            _txtStatus = new TextBlock
            {
                Text = MainWindow.CaptionsEngine.IsListening ? $"Listening ({MainWindow.CaptionsEngine.InputMode})" : "Idle — click Start STT to begin real-time captions.",
                Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253)),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 0, 8)
            };
            root.Children.Add(_txtStatus);

            root.Children.Add(new TextBlock { Text = "Live Caption Text (editable / manual override):", Foreground = Brushes.LightGray, FontSize = 11, Margin = new Thickness(0, 0, 0, 4) });
            _txtLivePreview = new TextBox
            {
                Text = MainWindow.CaptionsCurrentText,
                Height = 76,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Background = new SolidColorBrush(Color.FromRgb(10, 14, 22)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 0, 12)
            };
            _txtLivePreview.TextChanged += (_, __) =>
            {
                if (_loading) return;
                MainWindow.CaptionsCurrentText = _txtLivePreview.Text ?? "";
                _main.RefreshCaptionsOverlayContent(save: false);
            };
            root.Children.Add(_txtLivePreview);

            LiveLocationUiHelper.AddSliderRow(root, "Position Y (%)", 10, 98, MainWindow.CaptionsYPercent, "%", v => { if (!_loading) { MainWindow.CaptionsYPercent = v; _main.RefreshCaptionsOverlayContent(save: true); } });
            LiveLocationUiHelper.AddSliderRow(root, "Font Size (px)", 22, 48, MainWindow.CaptionsFontSize, " px", v => { if (!_loading) { MainWindow.CaptionsFontSize = v; _main.RefreshCaptionsOverlayContent(save: true); } });
            LiveLocationUiHelper.AddSliderRow(root, "Opacity (%)", 25, 100, MainWindow.CaptionsOpacityPercent, "%", v => { if (!_loading) { MainWindow.CaptionsOpacityPercent = v; _main.RefreshCaptionsOverlayContent(save: true); } });
            LiveLocationUiHelper.AddSliderRow(root, "Auto-Clear (sec)", 0, 15, MainWindow.CaptionsAutoClearSec, "s", v => { if (!_loading) { MainWindow.CaptionsAutoClearSec = v; _main.SaveCurrentSettings(); } });

            root.Children.Add(new Separator { Margin = new Thickness(0, 4, 0, 10), Background = new SolidColorBrush(Color.FromRgb(51, 65, 85)) });

            LiveLocationUiHelper.AddColorRow(root, "Text Color", MainWindow.CaptionsTextColorHex, new[]
            {
                ("White", "#FFFFFF"), ("Yellow", "#FACC15"), ("Cyan", "#38BDF8"), ("Green", "#4ADE80")
            }, hex => { if (!_loading) { MainWindow.CaptionsTextColorHex = hex; _main.RefreshCaptionsOverlayContent(save: true); } });

            LiveLocationUiHelper.AddColorRow(root, "Background", MainWindow.CaptionsBgColorHex, new[]
            {
                ("Black", "#000000"), ("Slate", "#0F172A"), ("Navy", "#1E3A8A")
            }, hex => { if (!_loading) { MainWindow.CaptionsBgColorHex = hex; _main.RefreshCaptionsOverlayContent(save: true); } });

            var bot = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            bot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var btnExport = new Button { Content = "💾 Export Transcript (.txt)", Height = 30, Padding = new Thickness(12, 0, 12, 0), Background = new SolidColorBrush(Color.FromRgb(30, 64, 175)), Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Left, Cursor = Cursors.Hand };
            btnExport.Click += (_, __) =>
            {
                var dlg = new Microsoft.Win32.SaveFileDialog { Title = "Export Live Captions Transcript", Filter = "Text Files (*.txt)|*.txt", FileName = $"captions_{DateTime.Now:yyyyMMdd_HHmmss}.txt" };
                if (dlg.ShowDialog() == true)
                {
                    File.WriteAllText(dlg.FileName, MainWindow.CaptionsEngine.ExportTranscriptText(), Encoding.UTF8);
                    _txtStatus.Text = "Transcript exported: " + Path.GetFileName(dlg.FileName);
                }
            };
            Grid.SetColumn(btnExport, 0);
            bot.Children.Add(btnExport);

            var btnClose = new Button { Content = "Close", Width = 86, Height = 30, Background = new SolidColorBrush(Color.FromRgb(51, 65, 85)), Foreground = Brushes.White, Cursor = Cursors.Hand };
            btnClose.Click += (_, __) => Close();
            Grid.SetColumn(btnClose, 1);
            bot.Children.Add(btnClose);
            root.Children.Add(bot);

            Content = root;
            _loading = false;
            RefreshButtons();
        }

        public void UpdateLiveText(string text)
        {
            _loading = true;
            _txtLivePreview.Text = text;
            _loading = false;
        }

        public void UpdateStatus(string status)
        {
            _txtStatus.Text = status;
            RefreshButtons();
        }

        public void RefreshButtons()
        {
            bool listening = MainWindow.CaptionsEngine.IsListening;
            _btnListen.Content = listening ? "■ Stop STT" : "🎤 Start STT";
            _btnListen.Background = new SolidColorBrush(listening ? Color.FromRgb(220, 38, 38) : Color.FromRgb(37, 99, 235));

            bool onAir = MainWindow.IsCaptionsOverlayEnabled;
            _btnOnAir.Content = onAir ? "CC: ON AIR" : "CC: OFF";
            _btnOnAir.Background = new SolidColorBrush(onAir ? Color.FromRgb(22, 163, 74) : Color.FromRgb(55, 65, 81));
        }
    }
}
