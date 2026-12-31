using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using DeckLinkAPI;

namespace DecklinkSwitcher
{
    public partial class MainWindow : Window
    {
        private static float _pgmAudioLevel = 1.0f;
        public static float PgmAudioLevel { get { return _pgmAudioLevel; } set { _pgmAudioLevel = value; } }

        public static float ColorBarsAudioLevel = 1.0f;
        public static float MediaAudioLevel = 1.0f;
        public static float WebcamAudioLevel = 1.0f;

        public static AudioState StateMedia = AudioState.AFV;
        public static AudioState StateColorBars = AudioState.AFV;
        public static AudioState StateWebcam = AudioState.AFV;
        
        public static System.Collections.Concurrent.ConcurrentDictionary<string, float> DynamicMicLevels = new();
        public static System.Collections.Concurrent.ConcurrentDictionary<string, AudioState> DynamicMicStates = new();
        internal static volatile WebRemoteServer? ActiveWebRemoteServer;
        public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> ActivePflChannels =
            new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        public static void SetChannelPfl(string channelKey, bool enabled)
        {
            if (string.IsNullOrWhiteSpace(channelKey)) return;
            if (enabled) ActivePflChannels[channelKey] = 1;
            else ActivePflChannels.TryRemove(channelKey, out _);
            SystemAudioPlayer.IsPflActive = !ActivePflChannels.IsEmpty;
        }

        private void BtnPfl_Changed(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Primitives.ToggleButton tb && tb.Tag is string key && !string.IsNullOrWhiteSpace(key))
            {
                SetChannelPfl(key, tb.IsChecked == true);
            }
        }
        
        private sealed class AudioFifo
        {
            private const int MaximumBufferedSamples = 19200;
            private readonly Queue<short[]> _packets = new();
            private readonly object _lock = new();
            private int _headOffset;
            private int _count;
            private long _capturedSamples;
            private long _mixedSamples;
            private long _trimmedSamples;
            private long _underrunSamples;

            public void Enqueue(short[] packet)
            {
                lock (_lock)
                {
                    _packets.Enqueue(packet);
                    _count += packet.Length;
                    _capturedSamples += packet.Length;
                    TrimTo(MaximumBufferedSamples);
                }
            }

            public void MixInto(int[] destination, int sampleCount, float level)
            {
                lock (_lock)
                {
                    int destinationIndex = 0;
                    while (destinationIndex < sampleCount && _packets.Count > 0)
                    {
                        short[] packet = _packets.Peek();
                        int packetSamples = Math.Min(sampleCount - destinationIndex, packet.Length - _headOffset);
                        for (int i = 0; i < packetSamples; i++)
                        {
                            destination[destinationIndex + i] += (int)(packet[_headOffset + i] * level);
                        }

                        destinationIndex += packetSamples;
                        _headOffset += packetSamples;
                        _count -= packetSamples;
                        if (_headOffset == packet.Length)
                        {
                            _packets.Dequeue();
                            _headOffset = 0;
                        }
                    }

                    _mixedSamples += destinationIndex;
                    _underrunSamples += sampleCount - destinationIndex;
                }
            }

            public void Drain(int sampleCount)
            {
                lock (_lock)
                {
                    int drained = 0;
                    while (drained < sampleCount && _packets.Count > 0)
                    {
                        short[] packet = _packets.Peek();
                        int packetSamples = Math.Min(sampleCount - drained, packet.Length - _headOffset);
                        drained += packetSamples;
                        _headOffset += packetSamples;
                        _count -= packetSamples;
                        if (_headOffset == packet.Length)
                        {
                            _packets.Dequeue();
                            _headOffset = 0;
                        }
                    }
                }
            }

            public int PendingMilliseconds
            {
                get
                {
                    lock (_lock)
                    {
                        return (int)(_count * 1000.0 / 96000.0);
                    }
                }
            }

            public string GetDiagnostics()
            {
                lock (_lock)
                {
                    double pendingMilliseconds = _count * 1000.0 / 96000.0;
                    return $"pendingMs={pendingMilliseconds:F0}, captured={_capturedSamples}, mixed={_mixedSamples}, trimmed={_trimmedSamples}, underrun={_underrunSamples}";
                }
            }

            private void TrimTo(int maximumCount)
            {
                while (_count > maximumCount && _packets.Count > 0)
                {
                    short[] packet = _packets.Peek();
                    int discard = Math.Min(_count - maximumCount, packet.Length - _headOffset);
                    _headOffset += discard;
                    _count -= discard;
                    _trimmedSamples += discard;
                    if (_headOffset == packet.Length)
                    {
                        _packets.Dequeue();
                        _headOffset = 0;
                    }
                }
            }
        }

        public static readonly BgmPlayerEngine BgmPlayer = new();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, AudioFifo> AudioFifos = new();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> MixerSampleDemand = new();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (float Peak, long TickMs)> _sourceAudioPeaks = new(StringComparer.OrdinalIgnoreCase);

        public static int GetAudioFifoPendingMs(string sourceName)
        {
            return AudioFifos.TryGetValue(sourceName, out var fifo) ? fifo.PendingMilliseconds : 0;
        }

        public static float GetSourceAudioPeak(string? sourceName)
        {
            if (string.IsNullOrWhiteSpace(sourceName)) return 0f;
            if (!_sourceAudioPeaks.TryGetValue(sourceName.Trim(), out var entry)) return 0f;
            long ageMs = Environment.TickCount64 - entry.TickMs;
            if (ageMs > 350) return 0f;
            if (ageMs > 120)
                return Math.Max(0f, entry.Peak * (1f - (ageMs - 120) / 230f));
            return entry.Peak;
        }

        public static void PushAudioPacket(string name, short[] packet)
        {
            var q = AudioFifos.GetOrAdd(name, _ => new AudioFifo());
            q.Enqueue(packet);

            if (packet != null && packet.Length > 0 && !string.IsNullOrWhiteSpace(name))
            {
                int maxAbs = 0;
                int step = Math.Max(1, packet.Length / 128);
                for (int i = 0; i < packet.Length; i += step)
                {
                    int v = packet[i];
                    if (v < 0) v = -v;
                    if (v > maxAbs) maxAbs = v;
                }
                float norm = Math.Clamp(maxAbs / 32768f, 0f, 1f);
                long now = Environment.TickCount64;
                _sourceAudioPeaks.AddOrUpdate(name.Trim(), (norm, now), (_, prev) =>
                {
                    long dt = now - prev.TickMs;
                    float decayed = dt > 250 ? 0f : prev.Peak * 0.72f;
                    return (Math.Max(norm, decayed), now);
                });
            }
        }

        public static void ClearAudioFifo(string name)
        {
            if (AudioFifos.TryGetValue(name, out var q))
            {
                q.Drain(int.MaxValue);
            }
        }

        private AudioMixerWindow? _audioMixerWindow;

        private void BtnAudioMixer_Click(object sender, RoutedEventArgs e)
        {
            if (_audioMixerWindow != null && _audioMixerWindow.IsLoaded)
            {
                BringWindowToFront(_audioMixerWindow);
                return;
            }
            _audioMixerWindow = new AudioMixerWindow(
                BuildAudioMixerChannels,
                () => SldPgmAudio != null ? SldPgmAudio.Value : PgmAudioLevel,
                v => { if (SldPgmAudio != null) SldPgmAudio.Value = v; else PgmAudioLevel = (float)v; },
                () => (AudioOutputL?.Value ?? 0, AudioOutputR?.Value ?? 0),
                () => SystemAudioPlayer.IsEnabled,
                on =>
                {
                    SystemAudioPlayer.IsEnabled = on;
                    if (ChkSystemAudioOut != null) ChkSystemAudioOut.IsChecked = on;
                    SaveCurrentSettings();
                },
                () => TxtPgmActiveSource?.Text ?? "—",
                () => SaveCurrentSettings())
            { Owner = this };
            _audioMixerWindow.Closed += (_, __) => _audioMixerWindow = null;
            _audioMixerWindow.Show();
        }

        private System.Collections.Generic.List<AudioMixerWindow.MixerChannelBinding> BuildAudioMixerChannels()
        {
            var list = new System.Collections.Generic.List<AudioMixerWindow.MixerChannelBinding>();

            // 1. DeckLink Inputs
            foreach (var inp in DynamicInputs)
            {
                var captured = inp;
                list.Add(new AudioMixerWindow.MixerChannelBinding
                {
                    Key = captured.DisplayName,
                    Name = captured.DisplayName,
                    Category = "SDI",
                    PflKey = captured.DisplayName,
                    SupportsAfv = true,
                    GetGain = () => captured.AudioLevel,
                    SetGain = v => captured.AudioLevel = v,
                    GetState = () => captured.State,
                    SetState = st => captured.AudioStateIndex = (int)st,
                    GetMeters = () => (captured.AudioL, captured.AudioR),
                    IsOnAir = () => _activeSourceType == 0 && _activeInput == captured.Device
                });
            }

            // 2. Webcams
            foreach (var cam in DynamicWebcams)
            {
                var captured = cam;
                list.Add(new AudioMixerWindow.MixerChannelBinding
                {
                    Key = captured.DisplayName,
                    Name = captured.DisplayName,
                    Category = "CAM",
                    PflKey = captured.DisplayName,
                    SupportsAfv = true,
                    GetGain = () => captured.AudioLevel,
                    SetGain = v => captured.AudioLevel = v,
                    GetState = () => captured.State,
                    SetState = st => captured.AudioStateIndex = (int)st,
                    GetMeters = () => (captured.AudioL, captured.AudioR),
                    IsOnAir = () => _activeSourceType == 5 && _activeWebcam == captured
                });
            }

            // 3. Built-in Media, YouTube, SRT, NDI, OMT
            list.Add(new AudioMixerWindow.MixerChannelBinding
            {
                Key = "Media", Name = "Local Media", Category = "MEDIA", PflKey = "Media", SupportsAfv = true,
                GetGain = () => SldMediaAudio?.Value ?? MediaAudioLevel,
                SetGain = v => { if (SldMediaAudio != null) SldMediaAudio.Value = v; else MediaAudioLevel = (float)v; },
                GetState = () => StateMedia,
                SetState = st => { StateMedia = st; if (CmbAudioStateMedia != null) CmbAudioStateMedia.SelectedIndex = (int)st; },
                GetMeters = () => (AudioBarMediaL?.Value ?? 0, AudioBarMediaR?.Value ?? 0),
                IsOnAir = () => _activeSourceType == 3
            });

            list.Add(new AudioMixerWindow.MixerChannelBinding
            {
                Key = "YouTube", Name = "YouTube Live", Category = "NET", PflKey = "YouTube", SupportsAfv = true,
                GetGain = () => SldYouTubeAudio?.Value ?? YouTubeAudioLevel,
                SetGain = v => { if (SldYouTubeAudio != null) SldYouTubeAudio.Value = v; else YouTubeAudioLevel = (float)v; },
                GetState = () => StateYouTube,
                SetState = st => { StateYouTube = st; if (CmbAudioStateYouTube != null) CmbAudioStateYouTube.SelectedIndex = (int)st; },
                GetMeters = () => (AudioBarYTL?.Value ?? 0, AudioBarYTR?.Value ?? 0),
                IsOnAir = () => _activeSourceType == 6
            });

            list.Add(new AudioMixerWindow.MixerChannelBinding
            {
                Key = "SRT", Name = "SRT Input", Category = "NET", PflKey = "SRT", SupportsAfv = true,
                GetGain = () => SldSrtAudio?.Value ?? SrtAudioLevel,
                SetGain = v => { if (SldSrtAudio != null) SldSrtAudio.Value = v; else SrtAudioLevel = (float)v; },
                GetState = () => StateSrt,
                SetState = st => { StateSrt = st; if (CmbAudioStateSrt != null) CmbAudioStateSrt.SelectedIndex = (int)st; },
                GetMeters = () => (AudioBarSrtL?.Value ?? 0, AudioBarSrtR?.Value ?? 0),
                IsOnAir = () => _activeSourceType == 11
            });

            list.Add(new AudioMixerWindow.MixerChannelBinding
            {
                Key = "NDI", Name = "NDI Source", Category = "NET", PflKey = "NDI", SupportsAfv = true,
                GetGain = () => SldNdiAudio?.Value ?? NdiAudioLevel,
                SetGain = v => { if (SldNdiAudio != null) SldNdiAudio.Value = v; else NdiAudioLevel = (float)v; },
                GetState = () => StateNdi,
                SetState = st => { StateNdi = st; if (CmbAudioStateNdi != null) CmbAudioStateNdi.SelectedIndex = (int)st; },
                GetMeters = () => (AudioBarNdiL?.Value ?? 0, AudioBarNdiR?.Value ?? 0),
                IsOnAir = () => _activeSourceType == 8
            });

            list.Add(new AudioMixerWindow.MixerChannelBinding
            {
                Key = "OMT", Name = "OMT Source", Category = "NET", PflKey = "OMT", SupportsAfv = true,
                GetGain = () => SldOmtAudio?.Value ?? OmtAudioLevel,
                SetGain = v => { if (SldOmtAudio != null) SldOmtAudio.Value = v; else OmtAudioLevel = (float)v; },
                GetState = () => StateOmt,
                SetState = st => { StateOmt = st; if (CmbAudioStateOmt != null) CmbAudioStateOmt.SelectedIndex = (int)st; },
                GetMeters = () => (AudioBarOmtL?.Value ?? 0, AudioBarOmtR?.Value ?? 0),
                IsOnAir = () => _activeSourceType == 14
            });

            // 4. Dynamic Extra Sources with Audio
            foreach (var extra in GetExtraSourcesSnapshot())
            {
                if (extra.Config.Kind is not ("Media" or "YouTube" or "SRT" or "Ndi" or "Omt" or "Call")) continue;
                var ex = extra;
                string cat = ex.Config.Kind == "Call" ? "CALL" : (ex.Config.Kind == "Media" ? "MEDIA" : "NET");
                list.Add(new AudioMixerWindow.MixerChannelBinding
                {
                    Key = ex.Config.Id,
                    Name = ex.Config.Name,
                    Category = cat,
                    PflKey = ex.Config.Id,
                    SupportsAfv = true,
                    GetGain = () => ex.AudioLevel,
                    SetGain = v => { ex.AudioLevel = v; ex.Config.AudioLevel = v; if (ex.MediaSrc != null) ex.MediaSrc.AudioLevel = (float)v; },
                    GetState = () => ex.AudioState,
                    SetState = st => { ex.AudioState = st; ex.Config.AudioState = st.ToString(); UpdateHtmlSourceMuteState(); },
                    GetMeters = () => { float p = GetSourceAudioPeak(ex.Config.Id) * 100f; return (p, p); },
                    IsOnAir = () => _activeSourceType == 10 && _activeExtraSource == ex
                });
            }

            // 5. System Audio, Microphone, BGM Bed, Color Bars Tone
            list.Add(new AudioMixerWindow.MixerChannelBinding
            {
                Key = "System Audio", Name = "System Audio", Category = "SYS", PflKey = "System Audio", SupportsAfv = true,
                GetGain = () => SldSystemAudio?.Value ?? SystemAudioLevel,
                SetGain = v => { if (SldSystemAudio != null) SldSystemAudio.Value = v; else SystemAudioLevel = (float)v; },
                GetState = () => StateSystemAudio,
                SetState = st => { StateSystemAudio = st; if (CmbAudioStateSystemAudio != null) CmbAudioStateSystemAudio.SelectedIndex = (int)st; },
                GetMeters = () => (AudioBarSysL?.Value ?? 0, AudioBarSysR?.Value ?? 0),
                IsOnAir = () => _activeSourceType == 4
            });

            list.Add(new AudioMixerWindow.MixerChannelBinding
            {
                Key = "MainMic", Name = "Microphone", Category = "MIC", PflKey = "MainMic", SupportsAfv = false,
                GetGain = () => SldMicAudio?.Value ?? (DynamicMicLevels.TryGetValue("MainMic", out float mv) ? mv : 1.0),
                SetGain = v => { if (SldMicAudio != null) SldMicAudio.Value = v; else DynamicMicLevels["MainMic"] = (float)v; },
                GetState = () => DynamicMicStates.TryGetValue("MainMic", out var ms) ? ms : AudioState.ON,
                SetState = st =>
                {
                    var norm = st == AudioState.OFF ? AudioState.OFF : AudioState.ON;
                    DynamicMicStates["MainMic"] = norm;
                    if (CmbAudioStateMic != null) CmbAudioStateMic.SelectedIndex = norm == AudioState.OFF ? 1 : 0;
                },
                GetMeters = () => (AudioBarMicL?.Value ?? 0, AudioBarMicR?.Value ?? 0),
                IsOnAir = () => DynamicMicStates.TryGetValue("MainMic", out var ms) && ms == AudioState.ON
            });

            list.Add(new AudioMixerWindow.MixerChannelBinding
            {
                Key = "BGM", Name = "BGM Bed", Category = "BGM", PflKey = "", SupportsAfv = false, SupportsPfl = false,
                GetGain = () => BgmPlayer.Volume,
                SetGain = v => BgmPlayer.Volume = (float)v,
                GetState = () => BgmPlayer.IsPlaying ? AudioState.ON : AudioState.OFF,
                SetState = st =>
                {
                    if (st == AudioState.ON && !BgmPlayer.IsPlaying) BgmPlayer.PlayPause();
                    else if (st == AudioState.OFF && BgmPlayer.IsPlaying) BgmPlayer.PlayPause();
                },
                GetMeters = () => BgmPlayer.IsPlaying ? (Math.Min(100, BgmPlayer.Volume * 62), Math.Min(100, BgmPlayer.Volume * 62)) : (0, 0),
                IsOnAir = () => BgmPlayer.IsPlaying
            });

            list.Add(new AudioMixerWindow.MixerChannelBinding
            {
                Key = "Color Bars", Name = "Color Bars 1kHz", Category = "TONE", PflKey = "Color Bars", SupportsAfv = true,
                GetGain = () => SldColorBarsAudio?.Value ?? ColorBarsAudioLevel,
                SetGain = v => { if (SldColorBarsAudio != null) SldColorBarsAudio.Value = v; else ColorBarsAudioLevel = (float)v; },
                GetState = () => StateColorBars,
                SetState = st => { StateColorBars = st; if (CmbAudioStateColorBars != null) CmbAudioStateColorBars.SelectedIndex = (int)st; },
                GetMeters = () => (AudioBarCBL?.Value ?? 0, AudioBarCBR?.Value ?? 0),
                IsOnAir = () => _activeSourceType == 1
            });

            return list;
        }

        private void SldPgmAudio_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            PgmAudioLevel = (float)e.NewValue;
        }

        private void SldColorBarsAudio_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            ColorBarsAudioLevel = (float)e.NewValue;
            double val = 50 * ColorBarsAudioLevel; // 50% is 16384 out of 32768
            AudioBarCBL.Value = val;
            AudioBarCBR.Value = val;
            if (_activeSourceType == 1)
            {
                AudioOutputL.Value = val;
                AudioOutputR.Value = val;
            }
        }
        
        private void SldMediaAudio_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (_mediaSource != null) _mediaSource.AudioLevel = (float)e.NewValue; MediaAudioLevel = (float)e.NewValue; }

        private void CmbAudioState_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            StateMedia = (AudioState)CmbAudioStateMedia.SelectedIndex;
            StateColorBars = (AudioState)CmbAudioStateColorBars.SelectedIndex;
            if (CmbAudioStateYouTube != null && CmbAudioStateYouTube.SelectedIndex >= 0)
                StateYouTube = (AudioState)CmbAudioStateYouTube.SelectedIndex;
            if (CmbAudioStateSrt != null && CmbAudioStateSrt.SelectedIndex >= 0)
                StateSrt = (AudioState)CmbAudioStateSrt.SelectedIndex;
            if (CmbAudioStateNdi != null && CmbAudioStateNdi.SelectedIndex >= 0)
                StateNdi = (AudioState)CmbAudioStateNdi.SelectedIndex;
            if (CmbAudioStateOmt != null && CmbAudioStateOmt.SelectedIndex >= 0)
                StateOmt = (AudioState)CmbAudioStateOmt.SelectedIndex;
            if (CmbAudioStateHtml != null && CmbAudioStateHtml.SelectedIndex >= 0)
                StateHtml = (AudioState)CmbAudioStateHtml.SelectedIndex;
            UpdateHtmlSourceMuteState();
            SaveCurrentSettings();
        }

        private void SldSystemAudio_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            SystemAudioLevel = (float)e.NewValue;
            SaveCurrentSettings();
        }

        private void CmbAudioStateSystemAudio_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            StateSystemAudio = (AudioState)CmbAudioStateSystemAudio.SelectedIndex;
            UpdateProgramSourceFlags();
            SaveCurrentSettings();
        }

        private void BtnSystemAudio_Click(object sender, RoutedEventArgs e)
        {
            if (CmbAudioStateSystemAudio.SelectedIndex == 1)
                CmbAudioStateSystemAudio.SelectedIndex = 2; // ON -> OFF
            else
                CmbAudioStateSystemAudio.SelectedIndex = 1; // OFF/AFV -> ON
        }

        private void CmbSystemAudioDevice_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            string? devId = (CmbSystemAudioDevice.SelectedItem as RenderDeviceInfo)?.DeviceId;
            _systemAudioSource.Start(devId);
            SaveCurrentSettings();
        }

        private bool _isRefreshingMicList = false;

        private void SldMicAudio_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            DynamicMicLevels["MainMic"] = (float)e.NewValue;
            if (IsLoaded) SaveCurrentSettings();
        }

        private void CmbAudioStateMic_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            DynamicMicStates["MainMic"] = (CmbAudioStateMic.SelectedIndex == 1) ? AudioState.OFF : AudioState.ON;
            UpdateProgramSourceFlags();
            SaveCurrentSettings();
        }

        private void BtnMicrophone_Click(object sender, RoutedEventArgs e)
        {
            if (CmbAudioStateMic.SelectedIndex == 0)
                CmbAudioStateMic.SelectedIndex = 1; // ON -> OFF
            else
                CmbAudioStateMic.SelectedIndex = 0; // OFF -> ON
        }

        private void CmbMicDevice_DropDownOpened(object? sender, EventArgs e)
        {
            if (CmbMicDevice == null) return;
            string? currentId = (CmbMicDevice.SelectedItem as MicDeviceInfo)?.DeviceId;
            int currentNum = (CmbMicDevice.SelectedItem as MicDeviceInfo)?.DeviceNumber ?? -1;

            _isRefreshingMicList = true;
            try
            {
                var devices = LocalAudioInput.GetDevices();
                CmbMicDevice.ItemsSource = devices;
                int idx = -1;
                if (currentNum >= 0 && !string.IsNullOrEmpty(currentId))
                    idx = devices.FindIndex(d => d.DeviceId == currentId);
                CmbMicDevice.SelectedIndex = idx >= 0 ? idx : 0;
            }
            finally
            {
                _isRefreshingMicList = false;
            }
        }

        private void CmbMicDevice_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (!IsLoaded || _isRefreshingMicList) return;
            var mdi = CmbMicDevice.SelectedItem as MicDeviceInfo;
            string? devId = (mdi != null && mdi.DeviceNumber >= 0) ? mdi.DeviceId : null;
            StartSelectedMic(devId);
            SaveCurrentSettings();
        }

        internal void StartSelectedMic(string? deviceId)
        {
            try
            {
                _mainMicInput?.Dispose();
                _mainMicInput = null;
            }
            catch { }

            if (AudioBarMicL != null) AudioBarMicL.Value = 0;
            if (AudioBarMicR != null) AudioBarMicR.Value = 0;

            if (!string.IsNullOrEmpty(deviceId))
            {
                try
                {
                    var input = new LocalAudioInput(deviceId, "MainMic");
                    input.OnAudioLevelArrived = (l, r) =>
                    {
                        Application.Current?.Dispatcher?.BeginInvoke(() =>
                        {
                            float gain = DynamicMicLevels.TryGetValue("MainMic", out var g) ? g : 1.0f;
                            if (AudioBarMicL != null) AudioBarMicL.Value = Math.Min(100, l * gain);
                            if (AudioBarMicR != null) AudioBarMicR.Value = Math.Min(100, r * gain);
                        });
                    };
                    input.Start();
                    _mainMicInput = input;
                }
                catch (Exception ex)
                {
                    Log($"Failed to start Microphone '{deviceId}': {ex.Message}");
                }
            }

            UpdateProgramSourceFlags();
        }

        private System.Windows.Controls.StackPanel CreateMicPanel(MicDeviceInfo device, string key, double initialLevel, AudioState initialState)
        {
            var pnl = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Vertical, VerticalAlignment = System.Windows.VerticalAlignment.Center };
            var horiz = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, Margin = new System.Windows.Thickness(0, 0, 0, 10) };
            
            var barL = new System.Windows.Controls.ProgressBar { Name = "BarL_" + device.DeviceNumber, Orientation = System.Windows.Controls.Orientation.Vertical, Minimum = 0, Maximum = 100, Width = 10, Height = 100, Margin = new System.Windows.Thickness(0, 0, 5, 0), Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0, 255, 0)), Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 51, 51)) };
            var barR = new System.Windows.Controls.ProgressBar { Name = "BarR_" + device.DeviceNumber, Orientation = System.Windows.Controls.Orientation.Vertical, Minimum = 0, Maximum = 100, Width = 10, Height = 100, Margin = new System.Windows.Thickness(5, 0, 5, 0), Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0, 255, 0)), Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 51, 51)) };
            
            var border = new System.Windows.Controls.Border { Width = 130, Height = 100, Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(17, 17, 17)), BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 51, 51)), BorderThickness = new System.Windows.Thickness(1) };
            var txt = new System.Windows.Controls.TextBlock { Text = "🎙\n" + device.Name, Foreground = System.Windows.Media.Brushes.DarkGray, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = System.Windows.VerticalAlignment.Center, FontWeight = System.Windows.FontWeights.Bold, FontSize = 10, TextAlignment = System.Windows.TextAlignment.Center, TextWrapping = System.Windows.TextWrapping.Wrap };
            border.Child = txt;
            
            var sld = new System.Windows.Controls.Slider { Orientation = System.Windows.Controls.Orientation.Vertical, Height = 84, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, Minimum = 0, Maximum = 1.5, Value = initialLevel, SmallChange = 0.05, LargeChange = 0.1 };
            var lblVol = new System.Windows.Controls.TextBlock
            {
                Text = $"{Math.Round(initialLevel * 100)}%",
                FontSize = 9.5,
                FontWeight = System.Windows.FontWeights.SemiBold,
                Foreground = System.Windows.Media.Brushes.LightGray,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                Margin = new System.Windows.Thickness(0, 2, 0, 0)
            };
            sld.ValueChanged += (s, e) => { DynamicMicLevels[key] = (float)e.NewValue; lblVol.Text = $"{Math.Round(e.NewValue * 100)}%"; };
            var sldStack = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Vertical, VerticalAlignment = System.Windows.VerticalAlignment.Center, Width = 32 };
            sldStack.Children.Add(sld);
            sldStack.Children.Add(lblVol);
            
            horiz.Children.Add(barL);
            horiz.Children.Add(border);
            horiz.Children.Add(barR);
            horiz.Children.Add(sldStack);
            
            var cmb = new System.Windows.Controls.ComboBox { FontSize = 12, Height = 25, Margin = new System.Windows.Thickness(0, 5, 0, 0) };
            cmb.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = "ON" });
            cmb.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = "OFF" });
            cmb.SelectedIndex = (initialState == AudioState.OFF) ? 1 : 0;
            cmb.SelectionChanged += (s, e) => { 
                DynamicMicStates[key] = (cmb.SelectedIndex == 1) ? AudioState.OFF : AudioState.ON; 
                SaveCurrentSettings();
            };

            pnl.Children.Add(horiz);
            pnl.Children.Add(cmb);
            
            RegisterName(barL.Name, barL);
            RegisterName(barR.Name, barR);
            
            return pnl;
        }

        private static double _syntheticAudioPhase = 0;

        public static IntPtr MixAudio(uint audioSampleCount, int activeSourceType, string activeInputName, string caller)
        {
            int totalSamples = (int)audioSampleCount * 2;
            MixerSampleDemand.AddOrUpdate(caller, totalSamples, (_, current) => current + totalSamples);
            int[] mixed = new int[totalSamples];

            float audioMixAlpha = 1.0f;
            bool audioMixRunning = false;
            int prevType = _prevAudioSourceType;
            string prevName = _prevAudioInputName;
            if (_isAudioMixActive)
            {
                double elapsed = (Stopwatch.GetTimestamp() - _audioMixStartTicks) / (double)Stopwatch.Frequency;
                double dur = Math.Clamp(MixDurationSeconds, 0.1, 10.0);
                if (elapsed >= dur)
                {
                    _isAudioMixActive = false;
                }
                else
                {
                    audioMixAlpha = (float)Math.Clamp(elapsed / dur, 0.0, 1.0);
                    audioMixRunning = true;
                }
            }

            var extraSnapshot = GetExtraSourcesSnapshot();
            System.Collections.Generic.HashSet<string>? wantedReturnAudioKeys = null;
            System.Collections.Generic.Dictionary<string, int[]>? returnAudioBuffers = null;

            bool isoActive = IsoRecorder.IsRecording;
            string isoVidKey = IsoRecordingSourceKey;
            string isoAudPref = IsoRecordingAudioKey;
            string? isoAudioChannelKey = null;

            bool yt2IsoActive = YtStreamer2.IsStreaming && IsYt2IsoMode;
            string yt2VidKey = Yt2SourceKey;
            string yt2AudPref = Yt2AudioKey;
            string? yt2AudioChannelKey = null;

            static string ResolveReturnAudioChannelKey(string? uiKey, DynamicExtraSource[] extras)
            {
                if (string.IsNullOrWhiteSpace(uiKey)) return "";
                if (string.Equals(uiKey, "Local Video", StringComparison.OrdinalIgnoreCase) || string.Equals(uiKey, "Media", StringComparison.OrdinalIgnoreCase)) return "Media";
                if (string.Equals(uiKey, "YouTube Live", StringComparison.OrdinalIgnoreCase) || string.Equals(uiKey, "YouTube", StringComparison.OrdinalIgnoreCase)) return "YouTube";
                if (string.Equals(uiKey, "SRT Input", StringComparison.OrdinalIgnoreCase) || string.Equals(uiKey, "SRT", StringComparison.OrdinalIgnoreCase)) return "SRT";
                if (string.Equals(uiKey, "NDI Source", StringComparison.OrdinalIgnoreCase) || string.Equals(uiKey, "NDI", StringComparison.OrdinalIgnoreCase)) return "NDI";
                if (string.Equals(uiKey, "OMT Input", StringComparison.OrdinalIgnoreCase) || string.Equals(uiKey, "OMT", StringComparison.OrdinalIgnoreCase)) return "OMT";
                if (string.Equals(uiKey, "Microphone", StringComparison.OrdinalIgnoreCase)) return "MainMic";
                if (uiKey.StartsWith("Screen", StringComparison.OrdinalIgnoreCase) || string.Equals(uiKey, "System Audio", StringComparison.OrdinalIgnoreCase)) return "System Audio";
                var matchExtra = extras.FirstOrDefault(x => string.Equals(x.Config.Name, uiKey, StringComparison.OrdinalIgnoreCase) || string.Equals(x.Config.Id, uiKey, StringComparison.OrdinalIgnoreCase));
                return matchExtra != null ? matchExtra.Config.Id : uiKey;
            }

            if (isoActive)
            {
                string audChoice = string.Equals(isoAudPref, "Follow Video Source", StringComparison.OrdinalIgnoreCase) ? isoVidKey : isoAudPref;
                if (!string.Equals(audChoice, "None", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(audChoice, "PGM Audio", StringComparison.OrdinalIgnoreCase))
                {
                    isoAudioChannelKey = ResolveReturnAudioChannelKey(audChoice, extraSnapshot);
                    if (!string.IsNullOrEmpty(isoAudioChannelKey))
                    {
                        wantedReturnAudioKeys ??= new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        wantedReturnAudioKeys.Add(isoAudioChannelKey);
                    }
                }
            }

            if (yt2IsoActive)
            {
                string audChoice = string.Equals(yt2AudPref, "Follow Video Source", StringComparison.OrdinalIgnoreCase) ? yt2VidKey : yt2AudPref;
                if (!string.Equals(audChoice, "None", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(audChoice, "PGM Audio", StringComparison.OrdinalIgnoreCase))
                {
                    yt2AudioChannelKey = ResolveReturnAudioChannelKey(audChoice, extraSnapshot);
                    if (!string.IsNullOrEmpty(yt2AudioChannelKey))
                    {
                        wantedReturnAudioKeys ??= new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        wantedReturnAudioKeys.Add(yt2AudioChannelKey);
                    }
                }
            }

            if (CallReturnBridge.HasAnyActivePublisher())
            {
                foreach (var ex in extraSnapshot)
                {
                    if (ex.Config.Kind == "Call" && CallReturnBridge.HasActiveReturnClient(ex.Config.Id))
                    {
                        string audChoice = string.IsNullOrWhiteSpace(ex.Config.CallReturnAudioSource) ? "Mix-Minus" : ex.Config.CallReturnAudioSource;
                        if (string.Equals(audChoice, "Follow Return Video", StringComparison.OrdinalIgnoreCase))
                            audChoice = string.IsNullOrWhiteSpace(ex.Config.CallReturnSource) ? "PGM" : ex.Config.CallReturnSource;

                        if (!string.Equals(audChoice, "Mix-Minus", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(audChoice, "PGM", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(audChoice, "None", StringComparison.OrdinalIgnoreCase))
                        {
                            string chKey = ResolveReturnAudioChannelKey(audChoice, extraSnapshot);
                            if (!string.IsNullOrEmpty(chKey))
                            {
                                wantedReturnAudioKeys ??= new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                                wantedReturnAudioKeys.Add(chKey);
                            }
                        }
                    }
                }
            }

            bool pflActive = !ActivePflChannels.IsEmpty;
            int[]? pflMixed = pflActive ? new int[totalSamples] : null;

            Action<string, float, AudioState, bool, bool> mixSource = (name, level, state, isLocalActive, isPrevActive) =>
            {
                float afvGain;
                if (state == AudioState.ON)
                {
                    afvGain = 1.0f;
                }
                else if (state == AudioState.AFV)
                {
                    afvGain = (isLocalActive ? audioMixAlpha : 0.0f) + (isPrevActive ? (1.0f - audioMixAlpha) : 0.0f);
                    if (afvGain > 1.0f) afvGain = 1.0f;
                }
                else
                {
                    afvGain = 0.0f;
                }

                bool shouldMix = afvGain > 0.0001f;
                bool isPfl = pflMixed != null && ActivePflChannels.ContainsKey(name);

                if (name == "Color Bars")
                {
                    if (!shouldMix && !isPfl) return;
                    double amp = 3277.0 * afvGain;
                    for (int i = 0; i < totalSamples; i += 2)
                    {
                        double sinVal = Math.Sin(_syntheticAudioPhase);
                        if (shouldMix)
                        {
                            // Standard -20 dBFS level (approx 3277 amplitude), ignoring the UI slider
                            short sample = (short)(sinVal * amp);
                            mixed[i] += sample;
                            mixed[i+1] += sample;
                        }
                        if (isPfl)
                        {
                            short pflSample = (short)(sinVal * 3277.0);
                            pflMixed![i] += pflSample;
                            pflMixed![i+1] += pflSample;
                        }
                        _syntheticAudioPhase += 2.0 * Math.PI * 1000.0 / 48000.0;
                        if (_syntheticAudioPhase >= 2.0 * Math.PI) _syntheticAudioPhase -= 2.0 * Math.PI;
                    }
                    return;
                }

                if (AudioFifos.TryGetValue(name, out var q))
                {
                    bool needReturn = wantedReturnAudioKeys != null && wantedReturnAudioKeys.Contains(name);
                    bool hasDsp = AudioDspManager.HasActiveChannelDsp(name, out _);
                    if (needReturn || isPfl || (shouldMix && hasDsp))
                    {
                        int[] rawBuf = new int[totalSamples];
                        q.MixInto(rawBuf, totalSamples, 1.0f);
                        if (hasDsp) AudioDspManager.ProcessChannelInPlace(name, rawBuf, totalSamples);
                        if (needReturn)
                        {
                            int[] retBuf = new int[totalSamples];
                            for (int i = 0; i < totalSamples; i++)
                                retBuf[i] = (int)(rawBuf[i] * level);
                            returnAudioBuffers ??= new System.Collections.Generic.Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
                            returnAudioBuffers[name] = retBuf;
                        }
                        if (shouldMix)
                        {
                            float gain = level * afvGain;
                            for (int i = 0; i < totalSamples; i++)
                                mixed[i] += (int)(rawBuf[i] * gain);
                        }
                        if (isPfl)
                        {
                            for (int i = 0; i < totalSamples; i++)
                                pflMixed![i] += rawBuf[i];
                        }
                    }
                    else if (shouldMix)
                    {
                        q.MixInto(mixed, totalSamples, level * afvGain);
                    }
                    else
                    {
                        q.Drain(totalSamples);
                    }
                }
            };
            ExtraSourceConfig? activeChromaCfg = (activeSourceType == 10)
                ? extraSnapshot.FirstOrDefault(x => x.Config.Id == activeInputName && x.Config.Kind == "ChromaKey")?.Config
                : null;
            ExtraSourceConfig? prevChromaCfg = (audioMixRunning && prevType == 10)
                ? extraSnapshot.FirstOrDefault(x => x.Config.Id == prevName && x.Config.Kind == "ChromaKey")?.Config
                : null;

            static bool MatchesChromaAudio(ExtraSourceConfig? cCfg, string key1, string? key2 = null)
            {
                if (cCfg == null) return false;
                string follow = string.IsNullOrWhiteSpace(cCfg.ChromaAudioFollow) ? "Foreground" : cCfg.ChromaAudioFollow;
                if (string.Equals(follow, "None", StringComparison.OrdinalIgnoreCase)) return false;

                bool checkFg = string.Equals(follow, "Foreground", StringComparison.OrdinalIgnoreCase) || string.Equals(follow, "Both", StringComparison.OrdinalIgnoreCase);
                bool checkBg = string.Equals(follow, "Background", StringComparison.OrdinalIgnoreCase) || string.Equals(follow, "Both", StringComparison.OrdinalIgnoreCase);

                bool match(string target) =>
                    !string.IsNullOrWhiteSpace(target) &&
                    (string.Equals(target, key1, StringComparison.OrdinalIgnoreCase) ||
                     (!string.IsNullOrWhiteSpace(key2) && string.Equals(target, key2, StringComparison.OrdinalIgnoreCase)));

                return (checkFg && match(cCfg.ChromaFgSource)) || (checkBg && match(cCfg.ChromaBgSource));
            }

            // Mix active microphones first so we can measure real mic RMS dBFS for Auto-Ducking hysteresis
            double micSumSq = 0.0;
            int micSampleCount = 0;
            foreach (var kvp in DynamicMicLevels)
            {
                string key = kvp.Key;
                float level = kvp.Value;
                AudioState st = AudioState.ON;
                if (DynamicMicStates.ContainsKey(key)) st = DynamicMicStates[key];
                bool isPfl = pflMixed != null && ActivePflChannels.ContainsKey(key);
                bool shouldMixMic = (st == AudioState.ON);
                bool needRet = wantedReturnAudioKeys != null && wantedReturnAudioKeys.Contains(key);

                if (AudioFifos.TryGetValue(key, out var micQ))
                {
                    if (shouldMixMic || isPfl || needRet)
                    {
                        int[] micBuf = new int[totalSamples];
                        micQ.MixInto(micBuf, totalSamples, 1.0f);
                        AudioDspManager.ProcessChannelInPlace(key, micBuf, totalSamples);
                        if (needRet)
                        {
                            int[] retBuf = new int[totalSamples];
                            for (int i = 0; i < totalSamples; i++) retBuf[i] = (int)(micBuf[i] * level);
                            returnAudioBuffers ??= new System.Collections.Generic.Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
                            returnAudioBuffers[key] = retBuf;
                        }
                        if (shouldMixMic)
                        {
                            for (int i = 0; i < totalSamples; i++)
                            {
                                int s = (int)(micBuf[i] * level);
                                mixed[i] += s;
                                micSumSq += (double)s * s;
                            }
                            micSampleCount += totalSamples;
                        }
                        if (isPfl)
                        {
                            for (int i = 0; i < totalSamples; i++) pflMixed![i] += micBuf[i];
                        }
                    }
                    else
                    {
                        micQ.Drain(totalSamples);
                    }
                }
            }

            double micDb = -100.0;
            if (micSampleCount > 0 && micSumSq > 0.0)
            {
                double rms = Math.Sqrt(micSumSq / micSampleCount);
                micDb = 20.0 * Math.Log10(Math.Max(1e-6, rms / 32768.0));
            }
            Soundboard.UpdateDuckRamp(micDb, out float duckStart, out float duckEnd);

            void mixSourceDucked(string name, float level, AudioState state, bool isActivePgm, bool isPrevPgm)
            {
                if (Math.Abs(duckStart - 1.0f) < 0.001f && Math.Abs(duckEnd - 1.0f) < 0.001f)
                {
                    mixSource(name, level, state, isActivePgm, isPrevPgm);
                    return;
                }
                bool isPfl = pflMixed != null && ActivePflChannels.ContainsKey(name);
                bool needRet = wantedReturnAudioKeys != null && wantedReturnAudioKeys.Contains(name);
                float afvGain = 0.0f;
                if (state == AudioState.ON) afvGain = 1.0f;
                else if (state == AudioState.AFV)
                {
                    afvGain = (isActivePgm ? audioMixAlpha : 0.0f) + (isPrevPgm ? (1.0f - audioMixAlpha) : 0.0f);
                    if (afvGain > 1.0f) afvGain = 1.0f;
                }
                bool shouldMix = afvGain > 0.0001f;

                if (AudioFifos.TryGetValue(name, out var q))
                {
                    if (shouldMix || isPfl || needRet)
                    {
                        int[] rawBuf = new int[totalSamples];
                        q.MixInto(rawBuf, totalSamples, 1.0f);
                        AudioDspManager.ProcessChannelInPlace(name, rawBuf, totalSamples);
                        if (needRet)
                        {
                            int[] retBuf = new int[totalSamples];
                            for (int i = 0; i < totalSamples; i++) retBuf[i] = (int)(rawBuf[i] * level);
                            returnAudioBuffers ??= new System.Collections.Generic.Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
                            returnAudioBuffers[name] = retBuf;
                        }
                        if (shouldMix)
                        {
                            float baseGain = level * afvGain;
                            float rampSpan = duckEnd - duckStart;
                            float invN = totalSamples > 1 ? 1.0f / (totalSamples - 1) : 0f;
                            for (int i = 0; i < totalSamples; i++)
                            {
                                float dg = duckStart + rampSpan * (i * invN);
                                mixed[i] += (int)(rawBuf[i] * baseGain * dg);
                            }
                        }
                        if (isPfl)
                        {
                            for (int i = 0; i < totalSamples; i++) pflMixed![i] += rawBuf[i];
                        }
                    }
                    else
                    {
                        q.Drain(totalSamples);
                    }
                }
            }

            DeckLinkInputViewModel[] inputsSnapshot;
            try { inputsSnapshot = DynamicInputs.ToArray(); } catch { inputsSnapshot = Array.Empty<DeckLinkInputViewModel>(); }
            foreach (var input in inputsSnapshot)
            {
                mixSource(input.DisplayName, (float)input.AudioLevel, input.State,
                    (activeSourceType == 0 && activeInputName == input.DisplayName) || MatchesChromaAudio(activeChromaCfg, input.DisplayName),
                    (audioMixRunning && prevType == 0 && prevName == input.DisplayName) || MatchesChromaAudio(prevChromaCfg, input.DisplayName));
            }
            mixSourceDucked("Media", MediaAudioLevel, StateMedia,
                activeSourceType == 3 || MatchesChromaAudio(activeChromaCfg, "Media", "Local Video"),
                (audioMixRunning && prevType == 3) || MatchesChromaAudio(prevChromaCfg, "Media", "Local Video"));
            mixSource("YouTube", YouTubeAudioLevel, StateYouTube,
                activeSourceType == 6 || MatchesChromaAudio(activeChromaCfg, "YouTube", "YouTube Live"),
                (audioMixRunning && prevType == 6) || MatchesChromaAudio(prevChromaCfg, "YouTube", "YouTube Live"));
            mixSource("SRT", SrtAudioLevel, StateSrt,
                activeSourceType == 11 || MatchesChromaAudio(activeChromaCfg, "SRT", "SRT Input"),
                (audioMixRunning && prevType == 11) || MatchesChromaAudio(prevChromaCfg, "SRT", "SRT Input"));
            mixSource("NDI", NdiAudioLevel, StateNdi,
                activeSourceType == 8 || MatchesChromaAudio(activeChromaCfg, "NDI", "NDI Source"),
                (audioMixRunning && prevType == 8) || MatchesChromaAudio(prevChromaCfg, "NDI", "NDI Source"));
            mixSource("OMT", OmtAudioLevel, StateOmt,
                activeSourceType == 14 || MatchesChromaAudio(activeChromaCfg, "OMT", "OMT Input"),
                (audioMixRunning && prevType == 14) || MatchesChromaAudio(prevChromaCfg, "OMT", "OMT Input"));
            mixSource("Color Bars", ColorBarsAudioLevel, StateColorBars,
                activeSourceType == 1 || MatchesChromaAudio(activeChromaCfg, "Color Bars"),
                (audioMixRunning && prevType == 1) || MatchesChromaAudio(prevChromaCfg, "Color Bars"));
            WebcamInputViewModel[] webcamsSnapshot;
            try { webcamsSnapshot = DynamicWebcams.ToArray(); } catch { webcamsSnapshot = Array.Empty<WebcamInputViewModel>(); }
            foreach (var cam in webcamsSnapshot)
            {
                mixSource(cam.DisplayName, (float)cam.AudioLevel, cam.State,
                    (activeSourceType == 5 && activeInputName == cam.DisplayName) || MatchesChromaAudio(activeChromaCfg, cam.DisplayName),
                    (audioMixRunning && prevType == 5 && prevName == cam.DisplayName) || MatchesChromaAudio(prevChromaCfg, cam.DisplayName));
            }
            mixSourceDucked("System Audio", SystemAudioLevel, StateSystemAudio, activeSourceType == 4, audioMixRunning && prevType == 4);
            System.Collections.Generic.List<(string CallId, int[]? Contrib, string ReturnAudioChoice)>? activeCallReturns = null;
            foreach (var extra in extraSnapshot)
            {
                if (extra.Config.Kind == "YouTube" || extra.Config.Kind == "SRT" || extra.Config.Kind == "Ndi" || extra.Config.Kind == "Omt" || extra.Config.Kind == "Media" || extra.Config.Kind == "Call")
                {
                    bool extraActive = (activeSourceType == 10 && activeInputName == extra.Config.Id) || MatchesChromaAudio(activeChromaCfg, extra.Config.Id, extra.Config.Name);
                    bool extraPrev = (audioMixRunning && prevType == 10 && prevName == extra.Config.Id) || MatchesChromaAudio(prevChromaCfg, extra.Config.Id, extra.Config.Name);
                    if (extra.Config.Kind == "Call" && CallReturnBridge.HasActiveReturnClient(extra.Config.Id))
                    {
                        activeCallReturns ??= new System.Collections.Generic.List<(string, int[]?, string)>();
                        int[]? contrib = null;
                        bool shouldMixCall = extra.AudioState == AudioState.ON ||
                            (extra.AudioState == AudioState.AFV && (extraActive || extraPrev));
                        bool isCallPfl = pflMixed != null && ActivePflChannels.ContainsKey(extra.Config.Id);
                        bool wantCallReturn = wantedReturnAudioKeys != null && wantedReturnAudioKeys.Contains(extra.Config.Id);
                        if ((shouldMixCall || isCallPfl || wantCallReturn) && AudioFifos.TryGetValue(extra.Config.Id, out var callFifo))
                        {
                            int[] rawCall = new int[totalSamples];
                            callFifo.MixInto(rawCall, totalSamples, 1.0f);
                            AudioDspManager.ProcessChannelInPlace(extra.Config.Id, rawCall, totalSamples);
                            if (wantCallReturn)
                            {
                                returnAudioBuffers![extra.Config.Id] = rawCall;
                            }
                            if (shouldMixCall)
                            {
                                float afvGain = extra.AudioState == AudioState.ON
                                    ? 1.0f
                                    : Math.Min(1.0f, (extraActive ? audioMixAlpha : 0.0f) + (extraPrev ? (1.0f - audioMixAlpha) : 0.0f));
                                float callGain = (float)extra.AudioLevel * afvGain;
                                contrib = new int[totalSamples];
                                for (int i = 0; i < totalSamples; i++)
                                {
                                    int c = (int)(rawCall[i] * callGain);
                                    contrib[i] = c;
                                    mixed[i] += c;
                                }
                            }
                            if (isCallPfl)
                            {
                                for (int i = 0; i < totalSamples; i++)
                                    pflMixed![i] += rawCall[i];
                            }
                        }
                        else if (AudioFifos.TryGetValue(extra.Config.Id, out var drainFifo))
                        {
                            drainFifo.Drain(totalSamples);
                        }
                        string audChoice = string.IsNullOrWhiteSpace(extra.Config.CallReturnAudioSource) ? "Mix-Minus" : extra.Config.CallReturnAudioSource;
                        if (string.Equals(audChoice, "Follow Return Video", StringComparison.OrdinalIgnoreCase))
                            audChoice = string.IsNullOrWhiteSpace(extra.Config.CallReturnSource) ? "PGM" : extra.Config.CallReturnSource;
                        activeCallReturns.Add((extra.Config.Id, contrib, audChoice));
                    }
                    else
                    {
                        mixSource(extra.Config.Id, (float)extra.AudioLevel, extra.AudioState,
                            extraActive,
                            extraPrev);
                    }
                }
            }

            Soundboard.MixInto(mixed, totalSamples);
            BgmPlayer.MixInto(mixed, totalSamples, duckStart, duckEnd);

            if (pflMixed != null)
            {
                short[] pflPcm = new short[totalSamples];
                for (int i = 0; i < totalSamples; i++)
                {
                    int s = pflMixed[i];
                    if (s > 32767) s = 32767;
                    else if (s < -32768) s = -32768;
                    pflPcm[i] = (short)s;
                }
                SystemAudioPlayer.WritePflAudio(pflPcm, totalSamples);
            }

            LogAudioDiagnostics();

            float effectivePgmLevel = PgmAudioLevel * (1.0f - (float)GetFtbLevel());
            if (activeCallReturns != null && activeCallReturns.Count > 0)
            {
                short[] retPcm = new short[totalSamples];
                foreach (var (callId, contrib, retAudioChoice) in activeCallReturns)
                {
                    if (string.Equals(retAudioChoice, "None", StringComparison.OrdinalIgnoreCase))
                    {
                        Array.Clear(retPcm, 0, retPcm.Length);
                    }
                    else if (string.Equals(retAudioChoice, "PGM", StringComparison.OrdinalIgnoreCase))
                    {
                        for (int i = 0; i < totalSamples; i++)
                        {
                            float s = mixed[i] * effectivePgmLevel;
                            if (s > 32767f) s = 32767f;
                            else if (s < -32768f) s = -32768f;
                            retPcm[i] = (short)s;
                        }
                    }
                    else if (string.Equals(retAudioChoice, "Mix-Minus", StringComparison.OrdinalIgnoreCase))
                    {
                        for (int i = 0; i < totalSamples; i++)
                        {
                            float s = (mixed[i] - (contrib != null ? contrib[i] : 0)) * effectivePgmLevel;
                            if (s > 32767f) s = 32767f;
                            else if (s < -32768f) s = -32768f;
                            retPcm[i] = (short)s;
                        }
                    }
                    else
                    {
                        string chKey = ResolveReturnAudioChannelKey(retAudioChoice, extraSnapshot);
                        if (returnAudioBuffers != null && !string.IsNullOrEmpty(chKey) && returnAudioBuffers.TryGetValue(chKey, out var customBuf))
                        {
                            for (int i = 0; i < totalSamples; i++)
                            {
                                int s = customBuf[i];
                                if (s > 32767) s = 32767;
                                else if (s < -32768) s = -32768;
                                retPcm[i] = (short)s;
                            }
                        }
                        else
                        {
                            Array.Clear(retPcm, 0, retPcm.Length);
                        }
                    }
                    CallReturnBridge.PushReturnAudio(callId, retPcm, totalSamples);
                }
            }
            int maxL = 0, maxR = 0;
            IntPtr outBuffer = System.Runtime.InteropServices.Marshal.AllocCoTaskMem(totalSamples * 2);
            MixStingerAudioInto(mixed, totalSamples);
            VisualizerEngine.PushMixedPcm(mixed, totalSamples);

            unsafe
            {
                short* dstPtr = (short*)outBuffer.ToPointer();
                AudioDspManager.ProcessMasterToPcm16(mixed, totalSamples, effectivePgmLevel, dstPtr, out maxL, out maxR);
            }
            
            int volL = (maxL * 100) / 32768;
            int volR = (maxR * 100) / 32768;

            if (CaptionsEngine.IsListening)
            {
                CaptionsEngine.FeedPgmAudio48kStereo(outBuffer, totalSamples / 2);
            }

            if (isoActive)
            {
                bool isoIsCleanFeed = string.Equals(isoVidKey, OutputManager.CleanFeedSourceKey, StringComparison.OrdinalIgnoreCase);
                byte[] isoAudBytes = new byte[totalSamples * 2];
                if (string.Equals(isoAudPref, "PGM Audio", StringComparison.OrdinalIgnoreCase)
                    || (isoIsCleanFeed && string.Equals(isoAudPref, "Follow Video Source", StringComparison.OrdinalIgnoreCase)))
                {
                    System.Runtime.InteropServices.Marshal.Copy(outBuffer, isoAudBytes, 0, isoAudBytes.Length);
                }
                else if (!string.IsNullOrEmpty(isoAudioChannelKey) && returnAudioBuffers != null && returnAudioBuffers.TryGetValue(isoAudioChannelKey, out var isoBuf))
                {
                    short[] isoPcm = new short[totalSamples];
                    for (int i = 0; i < totalSamples; i++)
                    {
                        int s = isoBuf[i];
                        if (s > 32767) s = 32767;
                        else if (s < -32768) s = -32768;
                        isoPcm[i] = (short)s;
                    }
                    Buffer.BlockCopy(isoPcm, 0, isoAudBytes, 0, isoAudBytes.Length);
                }

                byte[]? isoUyvy = isoIsCleanFeed
                    ? OutputManager.LatestCleanFeedUyvy
                    : CallReturnBridge.ResolveCustomReturnUyvy1080?.Invoke(isoVidKey);
                if (isoUyvy != null)
                {
                    IsoRecorder.PushFrame(isoAudBytes, isoUyvy);
                }
            }

            if (yt2IsoActive)
            {
                bool yt2IsCleanFeed = string.Equals(yt2VidKey, OutputManager.CleanFeedSourceKey, StringComparison.OrdinalIgnoreCase);
                byte[] yt2AudBytes = new byte[totalSamples * 2];
                if (string.Equals(yt2AudPref, "PGM Audio", StringComparison.OrdinalIgnoreCase)
                    || (yt2IsCleanFeed && string.Equals(yt2AudPref, "Follow Video Source", StringComparison.OrdinalIgnoreCase)))
                {
                    System.Runtime.InteropServices.Marshal.Copy(outBuffer, yt2AudBytes, 0, yt2AudBytes.Length);
                }
                else if (!string.IsNullOrEmpty(yt2AudioChannelKey) && returnAudioBuffers != null && returnAudioBuffers.TryGetValue(yt2AudioChannelKey, out var yt2Buf))
                {
                    short[] yt2Pcm = new short[totalSamples];
                    for (int i = 0; i < totalSamples; i++)
                    {
                        int s = yt2Buf[i];
                        if (s > 32767) s = 32767;
                        else if (s < -32768) s = -32768;
                        yt2Pcm[i] = (short)s;
                    }
                    Buffer.BlockCopy(yt2Pcm, 0, yt2AudBytes, 0, yt2AudBytes.Length);
                }

                byte[]? yt2Uyvy = yt2IsCleanFeed
                    ? OutputManager.LatestCleanFeedUyvy
                    : CallReturnBridge.ResolveCustomReturnUyvy1080?.Invoke(yt2VidKey);
                if (yt2Uyvy != null)
                {
                    YtStreamer2.PushFrame(yt2AudBytes, yt2Uyvy);
                }
            }

            if (ReplayEngine.IsBuffering)
            {
                byte[]? replayUyvy = CallReturnBridge.ResolveCustomReturnUyvy1080?.Invoke(ReplaySourceKey);
                if (replayUyvy != null)
                {
                    ReplayEngine.PushSourceFrame(replayUyvy);
                }
            }

            if (ActiveWebRemoteServer is { IsRunning: true } wr)
            {
                wr.PushPgmAudio(outBuffer, totalSamples, volL, volR);
            }
            
            Application.Current?.Dispatcher?.BeginInvoke(() => {
                if (Application.Current?.MainWindow is MainWindow mw)
                {
                    mw.AudioOutputL.Value = volL;
                    mw.AudioOutputR.Value = volR;
                }
            });
            
            return outBuffer;
        }

        private static long _nextAudioDiagnosticsTick;

        private static void LogAudioDiagnostics()
        {
            long now = Environment.TickCount64;
            long next = Interlocked.Read(ref _nextAudioDiagnosticsTick);
            if (now < next || Interlocked.CompareExchange(ref _nextAudioDiagnosticsTick, now + 2000, next) != next) return;

            foreach (var kvp in AudioFifos)
            {
                if (kvp.Key == "MainMic" || kvp.Key == "Media" || kvp.Key.StartsWith("Mic_", StringComparison.Ordinal))
                {
                    Log($"Audio diagnostic {kvp.Key}: {kvp.Value.GetDiagnostics()}");
                }
            }

            Log("Mixer demand: " + string.Join(", ", MixerSampleDemand.Select(kvp => $"{kvp.Key}={kvp.Value}")));
        }

    }
}
