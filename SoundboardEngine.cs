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
        public int FadeOutRemaining { get; set; } = 0;
        public bool PendingRestart { get; set; } = false;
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
        private bool _isMicSpeechActive = false;
        private double _duckHoldRemainingSec = 0.0;
        private const int FadeOutTotalSamples = 1920; // 20 ms at 48 kHz stereo

        public event Action? OnStateChanged;

        public SoundboardEngine()
        {
            string[] defaultNames =
            {
                "Intro Jingle", "Applause", "Breaking Sting", "Whoosh",
                "Music Bed", "Buzzer", "Bell / Ding", "Sponsor",
                "Countdown", "Success", "Alert", "Outro"
            };
            string[] defaultColors =
            {
                "#2563EB", "#16A34A", "#DC2626", "#D97706",
                "#7C3AED", "#0891B2", "#DB2777", "#0D9488",
                "#4F46E5", "#059669", "#E11D48", "#334155"
            };
            for (int i = 0; i < PadCount; i++)
            {
                _pads[i] = new SoundboardPadRuntime
                {
                    Config = new SoundboardPadConfig
                    {
                        Name = defaultNames[i],
                        ColorHex = defaultColors[i],
                        Loop = (i == 4) // Music Bed loops by default
                    },
                    Pcm48kStereo = GenerateDefaultPadAudio(i)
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
            pcm ??= GenerateDefaultPadAudio(index);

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

                if (pad.Config.Loop && pad.IsPlaying && pad.FadeOutRemaining == 0)
                {
                    pad.PendingRestart = false;
                    pad.FadeOutRemaining = FadeOutTotalSamples;
                }
                else if (pad.IsPlaying && pad.FadeOutRemaining == 0)
                {
                    // Retrigger: 20 ms de-click fade-out before restarting from 0
                    pad.PendingRestart = true;
                    pad.FadeOutRemaining = FadeOutTotalSamples;
                }
                else
                {
                    pad.PendingRestart = false;
                    pad.FadeOutRemaining = 0;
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
                var pad = _pads[index];
                if (pad.IsPlaying && pad.FadeOutRemaining == 0)
                {
                    pad.PendingRestart = false;
                    pad.FadeOutRemaining = FadeOutTotalSamples;
                }
            }
            OnStateChanged?.Invoke();
        }

        public void StopAll()
        {
            lock (_lock)
            {
                for (int i = 0; i < PadCount; i++)
                {
                    var pad = _pads[i];
                    if (pad.IsPlaying && pad.FadeOutRemaining == 0)
                    {
                        pad.PendingRestart = false;
                        pad.FadeOutRemaining = FadeOutTotalSamples;
                    }
                }
            }
            OnStateChanged?.Invoke();
        }

        public void UpdateDuckRamp(double micDb, out float startGain, out float endGain)
        {
            lock (_lock)
            {
                long now = Stopwatch.GetTimestamp();
                double dt = Math.Clamp((now - _lastDuckTick) / (double)Stopwatch.Frequency, 0.0, 0.15);
                _lastDuckTick = now;

                // Hysteresis: trigger above -40 dB, release only below -48 dB
                if (!_isMicSpeechActive && micDb >= -40.0)
                    _isMicSpeechActive = true;
                else if (_isMicSpeechActive && micDb < -48.0)
                    _isMicSpeechActive = false;

                bool padActive = false;
                for (int i = 0; i < PadCount; i++)
                {
                    if (_pads[i].IsPlaying) { padActive = true; break; }
                }

                bool triggerActive = AutoDuckEnabled && ((DuckOnMic && _isMicSpeechActive) || (DuckOnPad && padActive));
                if (triggerActive)
                {
                    _duckHoldRemainingSec = 0.40; // 400 ms hold between sentences
                }
                else if (_duckHoldRemainingSec > 0.0)
                {
                    _duckHoldRemainingSec = Math.Max(0.0, _duckHoldRemainingSec - dt);
                }

                bool shouldDuck = AutoDuckEnabled && (triggerActive || _duckHoldRemainingSec > 0.0);
                float target = shouldDuck ? Math.Clamp(DuckTargetLevel, 0.05f, 1.0f) : 1.0f;

                startGain = _currentDuckGain;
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
                endGain = _currentDuckGain;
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
                                pad.FadeOutRemaining = 0;
                                pad.PendingRestart = false;
                                cur = 0;
                                anyFinished = true;
                                break;
                            }
                        }

                        float fadeMul = 1.0f;
                        if (pad.FadeOutRemaining > 0)
                        {
                            fadeMul = pad.FadeOutRemaining / (float)FadeOutTotalSamples;
                            pad.FadeOutRemaining--;
                            if (pad.FadeOutRemaining == 0)
                            {
                                if (pad.PendingRestart)
                                {
                                    pad.PendingRestart = false;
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
                        }

                        mixed[i] += (int)(pcm[cur++] * gain * fadeMul);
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

        private static short[] GenerateDefaultPadAudio(int index)
        {
            const int sr = 48000;
            double dur = index switch
            {
                0 => 1.8, // Intro Jingle
                1 => 2.4, // Applause
                2 => 1.3, // Breaking Sting
                3 => 0.8, // Whoosh
                4 => 4.0, // Music Bed (loop)
                5 => 0.7, // Buzzer
                6 => 1.2, // Bell / Ding
                7 => 1.1, // Sponsor
                8 => 1.5, // Countdown
                9 => 0.9, // Success
                10 => 1.1, // Alert
                _ => 1.5  // Outro
            };
            int frames = (int)(sr * dur);
            short[] pcm = new short[frames * 2];
            var rng = new Random(1000 + index * 37);
            double lp = 0.0, lp2 = 0.0;

            for (int n = 0; n < frames; n++)
            {
                double t = n / (double)sr;
                double sL = 0.0, sR = 0.0;

                switch (index)
                {
                    case 0: // Intro Jingle: C5 -> E5 -> G5 -> C6
                    {
                        double[] notes = { 523.25, 659.25, 783.99, 1046.50 };
                        for (int k = 0; k < notes.Length; k++)
                        {
                            double nt = t - k * 0.22;
                            if (nt < 0) continue;
                            double env = Math.Min(1.0, nt / 0.015) * Math.Exp(-nt * 2.8);
                            double w = Math.Sin(2 * Math.PI * notes[k] * nt) + 0.3 * Math.Sin(2 * Math.PI * notes[k] * 2 * nt);
                            sL += w * env * 0.28;
                            sR += w * env * 0.28;
                        }
                        break;
                    }
                    case 1: // Applause (filtered noise + clap envelope)
                    {
                        double env = Math.Sin(Math.PI * Math.Min(1.0, t / dur));
                        double burst = 0.65 + 0.35 * Math.Sin(2 * Math.PI * 11.0 * t);
                        double white = (rng.NextDouble() * 2.0 - 1.0);
                        lp += 0.22 * (white - lp);
                        lp2 += 0.19 * (white - lp2);
                        double clap = (rng.NextDouble() < 0.008) ? 0.6 : 0.0;
                        sL = (lp * 0.6 + clap) * env * burst * 0.45;
                        sR = (lp2 * 0.6 + clap) * env * burst * 0.45;
                        break;
                    }
                    case 2: // Breaking Sting: punchy D4+A4 -> G4+D5
                    {
                        double env = Math.Min(1.0, t / 0.01) * Math.Exp(-t * 2.6);
                        double hit = (t < 0.35)
                            ? Math.Sin(2 * Math.PI * 293.66 * t) + 0.7 * Math.Sin(2 * Math.PI * 440.0 * t)
                            : Math.Sin(2 * Math.PI * 392.0 * t) + 0.7 * Math.Sin(2 * Math.PI * 587.33 * t);
                        double sub = Math.Sin(2 * Math.PI * (90.0 * Math.Exp(-t * 6.0) + 45.0) * t) * Math.Exp(-t * 6.0);
                        double v = (hit * 0.25 + sub * 0.45) * env;
                        sL = v; sR = v;
                        break;
                    }
                    case 3: // Whoosh
                    {
                        double env = Math.Sin(Math.PI * (t / dur));
                        double white = rng.NextDouble() * 2.0 - 1.0;
                        double cutoff = 0.04 + 0.35 * env;
                        lp += cutoff * (white - lp);
                        double tone = Math.Sin(2 * Math.PI * (140 + 600 * env) * t) * 0.25;
                        sL = (lp * 0.7 + tone) * env * 0.75;
                        sR = (lp * 0.7 - tone * 0.5) * env * 0.75;
                        break;
                    }
                    case 4: // Music Bed (seamless 4s loop: Cmaj7 -> Am7)
                    {
                        double[] chord = t < 2.0
                            ? new[] { 261.63, 329.63, 392.00, 493.88 }
                            : new[] { 220.00, 261.63, 329.63, 392.00 };
                        double pulse = 0.75 + 0.25 * Math.Sin(2 * Math.PI * 2.0 * t);
                        double crossfade = (t % 2.0 < 0.05) ? ((t % 2.0) / 0.05) : ((t % 2.0 > 1.95) ? ((2.0 - (t % 2.0)) / 0.05) : 1.0);
                        double v = 0.0;
                        foreach (double f in chord) v += Math.Sin(2 * Math.PI * f * t);
                        v = (v / chord.Length) * 0.32 * pulse * crossfade;
                        sL = v; sR = v * 0.96;
                        break;
                    }
                    case 5: // Buzzer
                    {
                        double env = Math.Min(1.0, t / 0.015) * Math.Min(1.0, (dur - t) / 0.05);
                        double saw1 = 2.0 * ((t * 140.0) % 1.0) - 1.0;
                        double saw2 = 2.0 * ((t * 210.0) % 1.0) - 1.0;
                        double v = (saw1 * 0.5 + saw2 * 0.35) * env * 0.30;
                        sL = v; sR = v;
                        break;
                    }
                    case 6: // Bell / Ding
                    {
                        double env = Math.Min(1.0, t / 0.004) * Math.Exp(-t * 3.8);
                        double v = (Math.Sin(2 * Math.PI * 1318.5 * t) + 0.45 * Math.Sin(2 * Math.PI * 2637.0 * t)) * env * 0.35;
                        sL = v; sR = v;
                        break;
                    }
                    case 7: // Sponsor: G4 -> B4 -> D5
                    {
                        double[] notes = { 392.00, 493.88, 587.33 };
                        for (int k = 0; k < notes.Length; k++)
                        {
                            double nt = t - k * 0.16;
                            if (nt < 0) continue;
                            double env = Math.Min(1.0, nt / 0.01) * Math.Exp(-nt * 3.6);
                            double v = Math.Sin(2 * Math.PI * notes[k] * nt) * env * 0.30;
                            sL += v; sR += v;
                        }
                        break;
                    }
                    case 8: // Countdown pips (3x 1kHz)
                    {
                        double seg = t % 0.5;
                        if (seg < 0.12)
                        {
                            double env = Math.Min(1.0, seg / 0.008) * Math.Min(1.0, (0.12 - seg) / 0.02);
                            double v = Math.Sin(2 * Math.PI * 1000.0 * seg) * env * 0.38;
                            sL = v; sR = v;
                        }
                        break;
                    }
                    case 9: // Success: C5 -> G5
                    {
                        double f = t < 0.18 ? 523.25 : 783.99;
                        double nt = t < 0.18 ? t : (t - 0.18);
                        double env = Math.Min(1.0, nt / 0.008) * Math.Exp(-nt * 4.5);
                        double v = Math.Sin(2 * Math.PI * f * nt) * env * 0.35;
                        sL = v; sR = v;
                        break;
                    }
                    case 10: // Alert: dual-tone 880/660
                    {
                        double f = ((int)(t / 0.18) % 2 == 0) ? 880.0 : 660.0;
                        double env = Math.Min(1.0, t / 0.01) * Math.Min(1.0, (dur - t) / 0.05);
                        double v = Math.Sin(2 * Math.PI * f * t) * env * 0.28;
                        sL = v; sR = v;
                        break;
                    }
                    default: // Outro: G5 -> E5 -> C5
                    {
                        double[] notes = { 783.99, 659.25, 523.25 };
                        for (int k = 0; k < notes.Length; k++)
                        {
                            double nt = t - k * 0.22;
                            if (nt < 0) continue;
                            double env = Math.Min(1.0, nt / 0.015) * Math.Exp(-nt * 2.5);
                            double v = Math.Sin(2 * Math.PI * notes[k] * nt) * env * 0.28;
                            sL += v; sR += v;
                        }
                        break;
                    }
                }

                pcm[n * 2] = (short)Math.Clamp(Math.Round(sL * 32767.0), -32768, 32767);
                pcm[n * 2 + 1] = (short)Math.Clamp(Math.Round(sR * 32767.0), -32768, 32767);
            }
            return pcm;
        }
    }
}

