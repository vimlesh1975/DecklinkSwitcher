using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Dedicated Background Music (BGM) Bed Player producing 48 kHz 16-bit stereo PCM
    /// mixed directly into PGM audio with smooth Fade In / Fade Out, folder loop, shuffle, and Mic Auto-Ducking.
    /// </summary>
    public sealed class BgmPlayerEngine : IDisposable
    {
        private readonly object _lock = new();
        private readonly List<string> _tracks = new();
        private int _currentIndex = -1;
        private short[]? _currentPcm;
        private int _cursor;

        // Preloaded next track for gapless/crossfaded transitions (zero audio-thread stalls)
        private int _preloadedIndex = -1;
        private short[]? _preloadedPcm;
        private int _preloadGen;

        // Outgoing crossfade state (1.5s auto-crossfade at track end / single-track loop, 0.4s on manual skip)
        private short[]? _xfadeOutPcm;
        private int _xfadeOutCursor;
        private int _xfadeRemainingFrames;
        private int _xfadeTotalFrames;
        private const int AutoCrossfadeFrames = 48000 * 3 / 2;   // 1.5s crossfade
        private const int ManualCrossfadeFrames = 48000 * 4 / 10; // 0.4s crossfade

        public bool IsPlaying { get; private set; }
        public bool Loop { get; set; } = true;
        public bool Shuffle { get; set; } = false;
        public bool AutoDuckUnderMic { get; set; } = true;
        public float Volume { get; set; } = 0.45f;

        private float _fadeGain = 1.0f;
        private float _fadeTarget = 1.0f;
        private float _fadeStepPerSample = 0f;
        private bool _pauseAfterFadeOut;
        private readonly Random _rng = new();

        private sealed class BgmPersistedState
        {
            public List<string> Tracks { get; set; } = new();
            public int CurrentIndex { get; set; } = -1;
            public float Volume { get; set; } = 0.45f;
            public bool Loop { get; set; } = true;
            public bool Shuffle { get; set; } = false;
            public bool AutoDuckUnderMic { get; set; } = true;
        }

        private static string StateFilePath
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DecklinkSwitcher");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return Path.Combine(dir, "bgm_playlist.json");
            }
        }

        public BgmPlayerEngine()
        {
            LoadPersistedState();
        }

        public void SaveState()
        {
            try
            {
                BgmPersistedState state;
                lock (_lock)
                {
                    state = new BgmPersistedState
                    {
                        Tracks = _tracks.ToList(),
                        CurrentIndex = _currentIndex,
                        Volume = Volume,
                        Loop = Loop,
                        Shuffle = Shuffle,
                        AutoDuckUnderMic = AutoDuckUnderMic
                    };
                }
                string json = JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(StateFilePath, json);
            }
            catch { }
        }

        private void LoadPersistedState()
        {
            try
            {
                string path = StateFilePath;
                // Migrate legacy file from bin folder if present
                string legacyPath = Path.Combine(AppContext.BaseDirectory, "bgm_playlist.json");
                if (!File.Exists(path) && File.Exists(legacyPath))
                {
                    try { File.Copy(legacyPath, path, overwrite: false); File.Delete(legacyPath); } catch { }
                }
                if (!File.Exists(path)) return;
                string json = File.ReadAllText(path);
                var state = JsonSerializer.Deserialize<BgmPersistedState>(json);
                if (state == null) return;

                lock (_lock)
                {
                    Volume = Math.Clamp(state.Volume, 0f, 1.5f);
                    Loop = state.Loop;
                    Shuffle = state.Shuffle;
                    AutoDuckUnderMic = state.AutoDuckUnderMic;

                    _tracks.Clear();
                    if (state.Tracks != null)
                    {
                        foreach (var f in state.Tracks)
                        {
                            if (!string.IsNullOrWhiteSpace(f) && File.Exists(f) && SupportedExts.Contains(Path.GetExtension(f)))
                                _tracks.Add(f);
                        }
                    }

                    if (_tracks.Count > 0)
                    {
                        _currentIndex = Math.Clamp(state.CurrentIndex, 0, _tracks.Count - 1);
                        LoadTrackLocked(_currentIndex);
                    }
                    else
                    {
                        _currentIndex = -1;
                    }
                }
            }
            catch { }
        }

        public event Action? OnStateChanged;

        private static readonly HashSet<string> SupportedExts = new(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".wav", ".m4a", ".wma", ".aac", ".flac", ".aiff"
        };

        public IReadOnlyList<string> Tracks { get { lock (_lock) return _tracks.ToList(); } }
        public int CurrentIndex { get { lock (_lock) return _currentIndex; } }
        public string CurrentTrackName
        {
            get
            {
                lock (_lock)
                {
                    if (_currentIndex >= 0 && _currentIndex < _tracks.Count)
                        return Path.GetFileName(_tracks[_currentIndex]);
                    return "No Music Loaded";
                }
            }
        }

        public void LoadFolder(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath)) return;
            var files = Directory.EnumerateFiles(folderPath)
                .Where(f => SupportedExts.Contains(Path.GetExtension(f)))
                .OrderBy(Path.GetFileName)
                .ToList();
            if (files.Count == 0) return;

            lock (_lock)
            {
                _tracks.Clear();
                _tracks.AddRange(files);
                _currentIndex = 0;
                LoadTrackLocked(0);
            }
            SaveState();
            OnStateChanged?.Invoke();
        }

        public void AddFiles(IEnumerable<string> files)
        {
            var valid = files.Where(f => File.Exists(f) && SupportedExts.Contains(Path.GetExtension(f))).ToList();
            if (valid.Count == 0) return;
            lock (_lock)
            {
                bool wasEmpty = _tracks.Count == 0;
                _tracks.AddRange(valid);
                if (wasEmpty)
                {
                    _currentIndex = 0;
                    LoadTrackLocked(0);
                }
            }
            SaveState();
            OnStateChanged?.Invoke();
        }

        public void ClearTracks()
        {
            lock (_lock)
            {
                IsPlaying = false;
                _tracks.Clear();
                _currentIndex = -1;
                _currentPcm = null;
                _cursor = 0;
                _preloadedIndex = -1;
                _preloadedPcm = null;
                _preloadGen++;
                _xfadeOutPcm = null;
                _xfadeRemainingFrames = 0;
            }
            SaveState();
            OnStateChanged?.Invoke();
        }

        private void BeginManualCrossfadeOutLocked()
        {
            if (IsPlaying && _currentPcm != null && _cursor + 1 < _currentPcm.Length)
            {
                int availFrames = (_currentPcm.Length - _cursor) / 2;
                int xfade = Math.Min(ManualCrossfadeFrames, availFrames);
                if (xfade > 64)
                {
                    _xfadeOutPcm = _currentPcm;
                    _xfadeOutCursor = _cursor;
                    _xfadeRemainingFrames = xfade;
                    _xfadeTotalFrames = xfade;
                }
            }
        }

        public void SelectTrack(int index, bool autoPlay = true)
        {
            lock (_lock)
            {
                if (index < 0 || index >= _tracks.Count) return;
                BeginManualCrossfadeOutLocked();
                _currentIndex = index;
                LoadTrackLocked(index);
                if (autoPlay)
                {
                    IsPlaying = true;
                    _fadeGain = 1.0f;
                    _fadeTarget = 1.0f;
                    _fadeStepPerSample = 0f;
                    _pauseAfterFadeOut = false;
                }
            }
            SaveState();
            OnStateChanged?.Invoke();
        }

        public void PlayPause()
        {
            lock (_lock)
            {
                if (_tracks.Count == 0) return;
                if (_currentPcm == null && _currentIndex >= 0) LoadTrackLocked(_currentIndex);
                if (IsPlaying && !_pauseAfterFadeOut)
                {
                    // 150ms soft fade-out before pausing (no hard cut/click)
                    _fadeTarget = 0.0f;
                    _fadeStepPerSample = -1.0f / (48000f * 0.15f);
                    _pauseAfterFadeOut = true;
                }
                else
                {
                    IsPlaying = true;
                    _fadeTarget = 1.0f;
                    _fadeGain = Math.Max(_fadeGain, 0.05f);
                    _fadeStepPerSample = 1.0f / (48000f * 0.15f); // 150ms soft start
                    _pauseAfterFadeOut = false;
                }
            }
            OnStateChanged?.Invoke();
        }

        public void FadeIn(float seconds = 2.0f)
        {
            lock (_lock)
            {
                if (_tracks.Count == 0) return;
                if (_currentPcm == null && _currentIndex >= 0) LoadTrackLocked(_currentIndex);
                IsPlaying = true;
                _fadeGain = 0.0f;
                _fadeTarget = 1.0f;
                _fadeStepPerSample = 1.0f / (48000f * Math.Clamp(seconds, 0.2f, 10.0f));
                _pauseAfterFadeOut = false;
            }
            OnStateChanged?.Invoke();
        }

        public void FadeOut(float seconds = 2.0f)
        {
            lock (_lock)
            {
                if (!IsPlaying) return;
                _fadeTarget = 0.0f;
                _fadeStepPerSample = -1.0f / (48000f * Math.Clamp(seconds, 0.2f, 10.0f));
                _pauseAfterFadeOut = true;
            }
            OnStateChanged?.Invoke();
        }

        private int PickNextIndexLocked(bool respectLoop)
        {
            if (_tracks.Count == 0) return -1;
            if (_tracks.Count == 1) return Loop ? 0 : -1;
            if (Shuffle)
            {
                // Never repeat the same track back-to-back in shuffle mode
                int r = _rng.Next(_tracks.Count - 1);
                return r >= _currentIndex ? r + 1 : r;
            }
            int next = _currentIndex + 1;
            if (next >= _tracks.Count)
                return (!respectLoop || Loop) ? 0 : -1;
            return next;
        }

        public void NextTrack()
        {
            lock (_lock)
            {
                if (_tracks.Count == 0) return;
                int next = PickNextIndexLocked(respectLoop: false);
                if (next < 0) return;
                BeginManualCrossfadeOutLocked();
                _currentIndex = next;
                LoadTrackLocked(next);
            }
            SaveState();
            OnStateChanged?.Invoke();
        }

        public void PrevTrack()
        {
            lock (_lock)
            {
                if (_tracks.Count == 0) return;
                int prev = (_currentIndex - 1 + _tracks.Count) % _tracks.Count;
                BeginManualCrossfadeOutLocked();
                _currentIndex = prev;
                LoadTrackLocked(prev);
            }
            SaveState();
            OnStateChanged?.Invoke();
        }

        private int _loadGen;

        private static short[]? DecodeTrackTo48kStereoPcm(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            // Prefer Windows MediaFoundationReader + MediaFoundationResampler (handles VBR MP3, M4A, AAC, WAV, FLAC cleanly without ACM glitches)
            try
            {
                using var mf = new MediaFoundationReader(path);
                var targetFmt = new WaveFormat(48000, 16, 2);
                using var resampler = new MediaFoundationResampler(mf, targetFmt) { ResamplerQuality = 60 };
                // Chunked storage avoids List<byte> resizing + ToArray() 3x peak memory spike
                const int ChunkBytes = 65536;
                var chunks = new List<(byte[] Data, int Len)>(256);
                long totalBytes = 0;
                while (true)
                {
                    byte[] chunk = new byte[ChunkBytes];
                    int filled = 0;
                    while (filled < ChunkBytes)
                    {
                        int r = resampler.Read(chunk.AsSpan(filled, ChunkBytes - filled));
                        if (r <= 0) break;
                        filled += r;
                    }
                    if (filled == 0) break;
                    chunks.Add((chunk, filled));
                    totalBytes += filled;
                }
                int sampleCount = (int)((totalBytes / 4) * 2); // always even (stereo L+R pairs)
                if (sampleCount >= 2)
                {
                    short[] pcm = new short[sampleCount];
                    int dstByteOff = 0;
                    int maxBytes = sampleCount * 2;
                    foreach (var (data, len) in chunks)
                    {
                        int copyBytes = Math.Min(len, maxBytes - dstByteOff);
                        if (copyBytes <= 0) break;
                        Buffer.BlockCopy(data, 0, pcm, dstByteOff, copyBytes);
                        dstByteOff += copyBytes;
                    }
                    return pcm;
                }
            }
            catch { }

            // Fallback: NAudio AudioFileReader + WdlResamplingSampleProvider
            try
            {
                using var reader = new AudioFileReader(path);
                ISampleProvider sp = reader;
                int srcCh = sp.WaveFormat.Channels;
                if (srcCh == 1)
                    sp = new MonoToStereoSampleProvider(sp);
                if (sp.WaveFormat.SampleRate != 48000)
                    sp = new WdlResamplingSampleProvider(sp, 48000);

                int outCh = sp.WaveFormat.Channels;
                float[] buf = new float[8192 - (8192 % Math.Max(2, outCh))];
                var chunks = new List<(short[] Data, int Len)>(256);
                int totalSamples = 0;
                int read;
                while ((read = sp.Read(buf.AsSpan())) > 0)
                {
                    int framesInBuf = read / outCh;
                    if (framesInBuf <= 0) continue;
                    short[] chunk = new short[framesInBuf * 2];
                    int ci = 0;
                    for (int i = 0; i + outCh <= read; i += outCh)
                    {
                        chunk[ci++] = (short)Math.Clamp((int)(buf[i] * 32767f), -32768, 32767);
                        chunk[ci++] = (short)Math.Clamp((int)(buf[i + 1] * 32767f), -32768, 32767);
                    }
                    chunks.Add((chunk, ci));
                    totalSamples += ci;
                }
                if (totalSamples >= 2)
                {
                    short[] pcm = new short[totalSamples];
                    int off = 0;
                    foreach (var (data, len) in chunks)
                    {
                        Array.Copy(data, 0, pcm, off, len);
                        off += len;
                    }
                    return pcm;
                }
                return null;
            }
            catch
            {
                return null;
            }
        }

        private void LoadTrackLocked(int index)
        {
            if (index < 0 || index >= _tracks.Count)
            {
                _currentPcm = null;
                _cursor = 0;
                return;
            }

            // Instant hit if this track was already preloaded in the background
            if (_preloadedIndex == index && _preloadedPcm != null)
            {
                _currentPcm = _preloadedPcm;
                _cursor = 0;
                _preloadedIndex = -1;
                _preloadedPcm = null;
                PreloadNextTrackLocked();
                return;
            }

            _currentPcm = null;
            _cursor = 0;
            string path = _tracks[index];
            int gen = ++_loadGen;
            System.Threading.Tasks.Task.Run(() =>
            {
                short[]? decoded = DecodeTrackTo48kStereoPcm(path);
                lock (_lock)
                {
                    if (_loadGen != gen) return;
                    _currentPcm = decoded;
                    _cursor = 0;
                    PreloadNextTrackLocked();
                }
                OnStateChanged?.Invoke();
            });
        }

        private void PreloadNextTrackLocked()
        {
            if (_tracks.Count <= 1)
            {
                _preloadedIndex = -1;
                _preloadedPcm = null;
                return;
            }
            int nextIdx = PickNextIndexLocked(respectLoop: true);
            if (nextIdx < 0 || nextIdx >= _tracks.Count)
            {
                _preloadedIndex = -1;
                _preloadedPcm = null;
                return;
            }
            if (_preloadedIndex == nextIdx && _preloadedPcm != null) return;

            string path = _tracks[nextIdx];
            int gen = ++_preloadGen;
            _preloadedIndex = nextIdx;
            _preloadedPcm = null;
            System.Threading.Tasks.Task.Run(() =>
            {
                short[]? decoded = DecodeTrackTo48kStereoPcm(path);
                lock (_lock)
                {
                    if (_preloadGen != gen) return;
                    if (_preloadedIndex == nextIdx)
                        _preloadedPcm = decoded;
                }
            });
        }

        public void MixInto(int[] destination, int totalSamples, float duckStart, float duckEnd)
        {
            bool notify = false;
            lock (_lock)
            {
                if (!IsPlaying && _xfadeRemainingFrames <= 0) return;
                if ((_currentPcm == null || _currentPcm.Length < 2) && _xfadeRemainingFrames <= 0) return;

                int frames = totalSamples / 2;
                float vol = Math.Clamp(Volume, 0f, 1.5f);

                for (int f = 0; f < frames; f++)
                {
                    if (_fadeStepPerSample != 0f)
                    {
                        _fadeGain += _fadeStepPerSample;
                        if ((_fadeStepPerSample > 0f && _fadeGain >= _fadeTarget) ||
                            (_fadeStepPerSample < 0f && _fadeGain <= _fadeTarget))
                        {
                            _fadeGain = _fadeTarget;
                            _fadeStepPerSample = 0f;
                            if (_pauseAfterFadeOut && _fadeGain <= 0.001f)
                            {
                                IsPlaying = false;
                                _pauseAfterFadeOut = false;
                                _xfadeOutPcm = null;
                                _xfadeRemainingFrames = 0;
                                notify = true;
                                break;
                            }
                        }
                    }

                    // Check for seamless auto-crossfade near track end (last 1.5s)
                    if (IsPlaying && _currentPcm != null && _xfadeRemainingFrames <= 0)
                    {
                        int remFrames = (_currentPcm.Length - _cursor) / 2;
                        if (remFrames <= AutoCrossfadeFrames && remFrames > 0)
                        {
                            if (_tracks.Count > 1 && _preloadedPcm != null && _preloadedIndex >= 0 && _preloadedIndex < _tracks.Count)
                            {
                                // Seamless crossfade into preloaded next track
                                _xfadeOutPcm = _currentPcm;
                                _xfadeOutCursor = _cursor;
                                _xfadeTotalFrames = remFrames;
                                _xfadeRemainingFrames = remFrames;

                                _currentIndex = _preloadedIndex;
                                _currentPcm = _preloadedPcm;
                                _cursor = 0;
                                _preloadedIndex = -1;
                                _preloadedPcm = null;
                                PreloadNextTrackLocked();
                                notify = true;
                            }
                            else if (_tracks.Count == 1 && Loop && _currentPcm.Length > AutoCrossfadeFrames * 4)
                            {
                                // Smooth single-track loop crossfade (no abrupt restart click)
                                _xfadeOutPcm = _currentPcm;
                                _xfadeOutCursor = _cursor;
                                _xfadeTotalFrames = remFrames;
                                _xfadeRemainingFrames = remFrames;
                                _cursor = 0;
                            }
                        }
                    }

                    if (IsPlaying && _currentPcm != null && _cursor + 1 >= _currentPcm.Length)
                    {
                        if (_tracks.Count > 1)
                        {
                            int next = PickNextIndexLocked(respectLoop: true);
                            if (next < 0) { IsPlaying = false; notify = true; break; }
                            _currentIndex = next;
                            LoadTrackLocked(next);
                            notify = true;
                            if (_currentPcm == null || _currentPcm.Length < 2) break;
                        }
                        else if (Loop)
                        {
                            _cursor = 0;
                        }
                        else
                        {
                            IsPlaying = false;
                            notify = true;
                            break;
                        }
                    }

                    float duck = AutoDuckUnderMic ? (duckStart + (duckEnd - duckStart) * (f / (float)Math.Max(1, frames))) : 1.0f;
                    float g = vol * _fadeGain * duck;
                    int dstIdx = f * 2;

                    float sampleL = 0f, sampleR = 0f;
                    if (_xfadeRemainingFrames > 0 && _xfadeOutPcm != null && _xfadeOutCursor + 1 < _xfadeOutPcm.Length)
                    {
                        float outRatio = _xfadeRemainingFrames / (float)Math.Max(1, _xfadeTotalFrames);
                        float inRatio = 1.0f - outRatio;
                        sampleL += _xfadeOutPcm[_xfadeOutCursor++] * outRatio;
                        sampleR += _xfadeOutPcm[_xfadeOutCursor++] * outRatio;
                        if (IsPlaying && _currentPcm != null && _cursor + 1 < _currentPcm.Length)
                        {
                            sampleL += _currentPcm[_cursor++] * inRatio;
                            sampleR += _currentPcm[_cursor++] * inRatio;
                        }
                        _xfadeRemainingFrames--;
                        if (_xfadeRemainingFrames <= 0)
                            _xfadeOutPcm = null;
                    }
                    else if (IsPlaying && _currentPcm != null && _cursor + 1 < _currentPcm.Length)
                    {
                        sampleL = _currentPcm[_cursor++];
                        sampleR = _currentPcm[_cursor++];
                    }

                    destination[dstIdx] += (int)(sampleL * g);
                    destination[dstIdx + 1] += (int)(sampleR * g);
                }
            }

            if (notify)
            {
                System.Threading.Tasks.Task.Run(() => OnStateChanged?.Invoke());
            }
        }

        public void Dispose()
        {
            SaveState();
            lock (_lock)
            {
                IsPlaying = false;
                _currentPcm = null;
                _preloadedPcm = null;
                _xfadeOutPcm = null;
                _xfadeRemainingFrames = 0;
                _cursor = 0;
            }
        }
    }

    public sealed class BgmPlayerWindow : Window
    {
        private readonly BgmPlayerEngine _bgm;
        private readonly TextBlock _txtNowPlaying;
        private readonly ListBox _lstTracks;
        private readonly Button _btnPlay;
        private readonly TextBlock _txtVol;

        public BgmPlayerWindow(BgmPlayerEngine bgm)
        {
            _bgm = bgm;

            Title = "🎵 Background Music (BGM) Bed Player";
            Width = 520;
            Height = 460;
            MinWidth = 440;
            MinHeight = 360;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(15, 20, 30));
            Foreground = System.Windows.Media.Brushes.White;

            var root = new DockPanel { Margin = new Thickness(12) };

            // Top: Load Folder / Add Files / Clear
            var topBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            Button MakeBtn(string text, byte r, byte g, byte b, RoutedEventHandler onClick)
            {
                var btn = new Button
                {
                    Content = text, Height = 28, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 0),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b)),
                    Foreground = System.Windows.Media.Brushes.White, FontSize = 11, FontWeight = FontWeights.SemiBold,
                    BorderThickness = new Thickness(0), Cursor = Cursors.Hand
                };
                btn.Click += onClick;
                return btn;
            }

            topBar.Children.Add(MakeBtn("📁 Load Music Folder...", 14, 116, 144, (_, __) =>
            {
                using var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = "Select Background Music Folder" };
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK) _bgm.LoadFolder(dlg.SelectedPath);
            }));
            topBar.Children.Add(MakeBtn("+ Add Files...", 37, 99, 235, (_, __) =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Multiselect = true,
                    Filter = "Audio Files (*.mp3;*.wav;*.m4a;*.flac;*.aac)|*.mp3;*.wav;*.m4a;*.flac;*.aac|All Files (*.*)|*.*"
                };
                if (dlg.ShowDialog(this) == true) _bgm.AddFiles(dlg.FileNames);
            }));
            topBar.Children.Add(MakeBtn("🗑 Clear", 127, 29, 29, (_, __) => _bgm.ClearTracks()));
            DockPanel.SetDock(topBar, Dock.Top);
            root.Children.Add(topBar);

            // Bottom: Transport + Fade In/Out + Volume + Ducking
            var controls = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            _txtNowPlaying = new TextBlock
            {
                Text = _bgm.CurrentTrackName,
                FontSize = 13, FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252)),
                Margin = new Thickness(0, 0, 0, 8),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            controls.Children.Add(_txtNowPlaying);

            var transport = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            transport.Children.Add(MakeBtn("⏮", 51, 65, 85, (_, __) => _bgm.PrevTrack()));
            _btnPlay = MakeBtn("▶ Play", 22, 163, 74, (_, __) => _bgm.PlayPause());
            transport.Children.Add(_btnPlay);
            transport.Children.Add(MakeBtn("⏭", 51, 65, 85, (_, __) => _bgm.NextTrack()));
            transport.Children.Add(MakeBtn("📈 Fade In (2s)", 30, 64, 175, (_, __) => _bgm.FadeIn(2.0f)));
            transport.Children.Add(MakeBtn("📉 Fade Out (2s)", 180, 83, 9, (_, __) => _bgm.FadeOut(2.0f)));
            controls.Children.Add(transport);

            var volRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            _txtVol = new TextBlock { Text = $"{Math.Round(_bgm.Volume * 100)}%", Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontSize = 11 };
            DockPanel.SetDock(_txtVol, Dock.Right);
            volRow.Children.Add(_txtVol);
            volRow.Children.Add(new TextBlock { Text = "BGM Level:", Width = 74, VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Foreground = System.Windows.Media.Brushes.LightGray });
            var sldVol = new Slider { Minimum = 0, Maximum = 1.5, Value = _bgm.Volume, VerticalAlignment = VerticalAlignment.Center };
            sldVol.ValueChanged += (_, e) => { _bgm.Volume = (float)e.NewValue; _txtVol.Text = $"{Math.Round(e.NewValue * 100)}%"; };
            sldVol.PreviewMouseLeftButtonUp += (_, __) => _bgm.SaveState();
            volRow.Children.Add(sldVol);
            controls.Children.Add(volRow);

            var optRow = new StackPanel { Orientation = Orientation.Horizontal };
            var chkDuck = new CheckBox { Content = "Auto-Duck under Mic", IsChecked = _bgm.AutoDuckUnderMic, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(110, 231, 183)), Margin = new Thickness(0, 0, 14, 0), FontSize = 11 };
            chkDuck.Checked += (_, __) => { _bgm.AutoDuckUnderMic = true; _bgm.SaveState(); };
            chkDuck.Unchecked += (_, __) => { _bgm.AutoDuckUnderMic = false; _bgm.SaveState(); };
            var chkLoop = new CheckBox { Content = "Loop", IsChecked = _bgm.Loop, Foreground = System.Windows.Media.Brushes.LightGray, Margin = new Thickness(0, 0, 14, 0), FontSize = 11 };
            chkLoop.Checked += (_, __) => { _bgm.Loop = true; _bgm.SaveState(); };
            chkLoop.Unchecked += (_, __) => { _bgm.Loop = false; _bgm.SaveState(); };
            var chkShuffle = new CheckBox { Content = "Shuffle", IsChecked = _bgm.Shuffle, Foreground = System.Windows.Media.Brushes.LightGray, FontSize = 11 };
            chkShuffle.Checked += (_, __) => { _bgm.Shuffle = true; _bgm.SaveState(); };
            chkShuffle.Unchecked += (_, __) => { _bgm.Shuffle = false; _bgm.SaveState(); };
            optRow.Children.Add(chkDuck);
            optRow.Children.Add(chkLoop);
            optRow.Children.Add(chkShuffle);
            controls.Children.Add(optRow);

            DockPanel.SetDock(controls, Dock.Bottom);
            root.Children.Add(controls);

            // Center: Playlist
            _lstTracks = new ListBox
            {
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(11, 15, 24)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(42, 52, 74)),
                FontSize = 11.5
            };
            _lstTracks.MouseDoubleClick += (_, __) =>
            {
                if (_lstTracks.SelectedIndex >= 0) _bgm.SelectTrack(_lstTracks.SelectedIndex, true);
            };
            root.Children.Add(_lstTracks);

            Content = root;
            _bgm.OnStateChanged += OnBgmStateChanged;
            Closed += (_, __) => _bgm.OnStateChanged -= OnBgmStateChanged;
            RefreshUi();
        }

        private void OnBgmStateChanged() => Dispatcher.BeginInvoke(RefreshUi);

        private void RefreshUi()
        {
            _txtNowPlaying.Text = (_bgm.IsPlaying ? "▶ " : "⏸ ") + _bgm.CurrentTrackName;
            _btnPlay.Content = _bgm.IsPlaying ? "⏸ Pause" : "▶ Play";
            _btnPlay.Background = new SolidColorBrush(_bgm.IsPlaying
                ? System.Windows.Media.Color.FromRgb(185, 28, 28)
                : System.Windows.Media.Color.FromRgb(22, 163, 74));

            var tracks = _bgm.Tracks;
            bool listChanged = _lstTracks.Items.Count != tracks.Count;
            if (!listChanged)
            {
                for (int i = 0; i < tracks.Count; i++)
                {
                    if (!string.Equals(_lstTracks.Items[i] as string, $"{i + 1}. {Path.GetFileName(tracks[i])}", StringComparison.Ordinal))
                    {
                        listChanged = true;
                        break;
                    }
                }
            }
            if (listChanged)
            {
                _lstTracks.Items.Clear();
                for (int i = 0; i < tracks.Count; i++)
                    _lstTracks.Items.Add($"{i + 1}. {Path.GetFileName(tracks[i])}");
            }
            if (_bgm.CurrentIndex >= 0 && _bgm.CurrentIndex < _lstTracks.Items.Count)
                _lstTracks.SelectedIndex = _bgm.CurrentIndex;
        }
    }
}
