using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace DecklinkSwitcher
{
    public sealed class SoundboardPadConfig
    {
        public string Name { get; set; } = "Pad";
        public string FilePath { get; set; } = "";
        public string ColorHex { get; set; } = "#2563EB";
        public bool Loop { get; set; } = false;
        public double Volume { get; set; } = 1.0;
    }

    internal sealed class SoundboardPadRuntime
    {
        public SoundboardPadConfig Config { get; set; } = new();
        public short[]? Pcm48kStereo { get; set; }
        public int Cursor { get; set; } = 0;
        public bool IsPlaying { get; set; } = false;
    }

    /// <summary>
    /// 12-pad instant Soundboard (48 kHz stereo PCM) with smooth Auto-Ducking
    /// triggered when any Microphone opens or any Soundboard pad plays.
    /// </summary>
    public sealed class SoundboardEngine
    {
        public const int PadCount = 12;

        public volatile bool AutoDuckEnabled = true;
        public volatile bool DuckOnMic = true;
        public volatile bool DuckOnPad = true;
        public float DuckTargetLevel = 0.25f; // 25% (-12 dB)
        public float MasterVolume = 1.0f;

        private readonly object _lock = new object();
        private readonly SoundboardPadRuntime[] _pads = new SoundboardPadRuntime[PadCount];
        private float _currentDuckGain = 1.0f;
        private long _lastDuckTick = Stopwatch.GetTimestamp();

        public event Action? OnStateChanged;

        public SoundboardEngine()
        {
            string[] defaultNames =
            {
                "Intro Jingle", "Applause", "Breaking Sting", "Whoosh",
                "Music Bed", "Buzzer", "Bell / Ding", "Sponsor",
                "Pad 9", "Pad 10", "Pad 11", "Pad 12"
            };
            string[] defaultColors =
            {
                "#2563EB", "#16A34A", "#DC2626", "#D97706",
                "#7C3AED", "#0891B2", "#DB2777", "#0D9488",
                "#475569", "#475569", "#475569", "#475569"
            };
            for (int i = 0; i < PadCount; i++)
            {
                _pads[i] = new SoundboardPadRuntime
                {
                    Config = new SoundboardPadConfig
                    {
                        Name = defaultNames[i],
                        ColorHex = defaultColors[i]
                    }
                };
            }
        }

        public float CurrentDuckGain
        {
            get { lock (_lock) return _currentDuckGain; }
        }

        public bool IsAnyPadPlaying
        {
            get
            {
                lock (_lock)
                {
                    for (int i = 0; i < PadCount; i++)
                        if (_pads[i].IsPlaying) return true;
                    return false;
                }
            }
        }

        public SoundboardPadConfig GetPadConfig(int index)
        {
            lock (_lock)
            {
                var c = _pads[index].Config;
                return new SoundboardPadConfig
                {
                    Name = c.Name,
                    FilePath = c.FilePath,
                    ColorHex = c.ColorHex,
                    Loop = c.Loop,
                    Volume = c.Volume
                };
            }
        }

        public bool IsPadPlaying(int index)
        {
            lock (_lock) return _pads[index].IsPlaying;
        }

        public bool HasPadAudio(int index)
        {
            lock (_lock) return _pads[index].Pcm48kStereo != null && _pads[index].Pcm48kStereo!.Length > 0;
        }

        public List<SoundboardPadConfig> ExportConfigs()
        {
            lock (_lock)
            {
                var list = new List<SoundboardPadConfig>(PadCount);
                for (int i = 0; i < PadCount; i++) list.Add(GetPadConfig(i));
                return list;
            }
        }

        public void LoadConfigs(List<SoundboardPadConfig>? configs)
        {
            if (configs == null) return;
            for (int i = 0; i < Math.Min(PadCount, configs.Count); i++)
            {
                var cfg = configs[i];
                if (cfg == null) continue;
                SetPadConfig(i, cfg);
            }
        }

        public void SetPadConfig(int index, SoundboardPadConfig cfg)
        {
            if (index < 0 || index >= PadCount || cfg == null) return;
            short[]? pcm = null;
            if (!string.IsNullOrWhiteSpace(cfg.FilePath) && File.Exists(cfg.FilePath))
            {
                pcm = DecodeTo48kStereoPcm(cfg.FilePath);
            }

            lock (_lock)
            {
                _pads[index].Config = new SoundboardPadConfig
                {
                    Name = string.IsNullOrWhiteSpace(cfg.Name) ? $"Pad {index + 1}" : cfg.Name.Trim(),
                    FilePath = cfg.FilePath ?? "",
                    ColorHex = string.IsNullOrWhiteSpace(cfg.ColorHex) ? "#2563EB" : cfg.ColorHex,
                    Loop = cfg.Loop,
                    Volume = Math.Clamp(cfg.Volume, 0.0, 1.5)
                };
                _pads[index].Pcm48kStereo = pcm;
                _pads[index].Cursor = 0;
                _pads[index].IsPlaying = false;
            }
            OnStateChanged?.Invoke();
        }

        public void TriggerPad(int index)
        {
            if (index < 0 || index >= PadCount) return;
            lock (_lock)
            {
                var pad = _pads[index];
                if (pad.Pcm48kStereo == null || pad.Pcm48kStereo.Length == 0) return;

                if (pad.Config.Loop && pad.IsPlaying)
                {
                    pad.IsPlaying = false;
                    pad.Cursor = 0;
                }
                else
                {
                    pad.Cursor = 0;
                    pad.IsPlaying = true;
                }
            }
            OnStateChanged?.Invoke();
        }

        public void StopPad(int index)
        {
            if (index < 0 || index >= PadCount) return;
            lock (_lock)
            {
                _pads[index].IsPlaying = false;
                _pads[index].Cursor = 0;
            }
            OnStateChanged?.Invoke();
        }

        public void StopAll()
        {
            lock (_lock)
            {
                for (int i = 0; i < PadCount; i++)
                {
                    _pads[i].IsPlaying = false;
                    _pads[i].Cursor = 0;
                }
            }
            OnStateChanged?.Invoke();
        }

        public float UpdateAndGetDuckGain(bool anyMicOpen)
        {
            lock (_lock)
            {
                long now = Stopwatch.GetTimestamp();
                double dt = Math.Clamp((now - _lastDuckTick) / (double)Stopwatch.Frequency, 0.0, 0.15);
                _lastDuckTick = now;

                bool padActive = false;
                for (int i = 0; i < PadCount; i++)
                {
                    if (_pads[i].IsPlaying) { padActive = true; break; }
                }

                bool shouldDuck = AutoDuckEnabled && ((DuckOnMic && anyMicOpen) || (DuckOnPad && padActive));
                float target = shouldDuck ? Math.Clamp(DuckTargetLevel, 0.05f, 1.0f) : 1.0f;

                if (_currentDuckGain > target)
                {
                    float step = (float)(dt / 0.08); // ~80ms fast duck attack
                    _currentDuckGain = Math.Max(target, _currentDuckGain - step);
                }
                else if (_currentDuckGain < target)
                {
                    float step = (float)(dt / 0.60); // ~600ms smooth recovery
                    _currentDuckGain = Math.Min(target, _currentDuckGain + step);
                }

                return _currentDuckGain;
            }
        }

        public void MixInto(int[] mixed, int totalSamples)
        {
            bool anyFinished = false;
            lock (_lock)
            {
                for (int p = 0; p < PadCount; p++)
                {
                    var pad = _pads[p];
                    if (!pad.IsPlaying || pad.Pcm48kStereo == null || pad.Pcm48kStereo.Length == 0) continue;

                    short[] pcm = pad.Pcm48kStereo;
                    float gain = (float)(pad.Config.Volume * MasterVolume);
                    int cur = pad.Cursor;
                    int len = pcm.Length;

                    for (int i = 0; i < totalSamples; i++)
                    {
                        if (cur >= len)
                        {
                            if (pad.Config.Loop)
                            {
                                cur = 0;
                            }
                            else
                            {
                                pad.IsPlaying = false;
                                cur = 0;
                                anyFinished = true;
                                break;
                            }
                        }
                        mixed[i] += (int)(pcm[cur++] * gain);
                    }
                    pad.Cursor = cur;
                }
            }
            if (anyFinished) OnStateChanged?.Invoke();
        }

        private static short[]? DecodeTo48kStereoPcm(string path)
        {
            try
            {
                using var reader = new AudioFileReader(path);
                ISampleProvider sp = reader;
                if (sp.WaveFormat.Channels == 1)
                    sp = new MonoToStereoSampleProvider(sp);
                if (sp.WaveFormat.SampleRate != 48000)
                    sp = new WdlResamplingSampleProvider(sp, 48000);

                var samples = new List<short>(48000 * 4);
                float[] fbuf = new float[4800 * 2];
                int read;
                while ((read = sp.Read(fbuf.AsSpan())) > 0)
                {
                    for (int i = 0; i < read; i++)
                    {
                        float v = Math.Clamp(fbuf[i], -1f, 1f);
                        samples.Add((short)Math.Round(v * 32767f));
                    }
                }
                return samples.ToArray();
            }
            catch
            {
                return null;
            }
        }
    }
}

