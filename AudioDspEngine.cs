using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Brushes = System.Windows.Media.Brushes;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using VerticalAlignment = System.Windows.VerticalAlignment;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;

namespace DecklinkSwitcher
{
    public sealed class ChannelAudioDspConfig
    {
        public int DelayMs { get; set; } = 0;

        public bool GateEnabled { get; set; } = false;
        public double GateThresholdDb { get; set; } = -42.0;
        public double GateAttackMs { get; set; } = 4.0;
        public double GateHoldMs { get; set; } = 80.0;
        public double GateReleaseMs { get; set; } = 140.0;
        public double GateRangeDb { get; set; } = -45.0;

        public bool CompEnabled { get; set; } = false;
        public double CompThresholdDb { get; set; } = -18.0;
        public double CompRatio { get; set; } = 4.0;
        public double CompAttackMs { get; set; } = 8.0;
        public double CompReleaseMs { get; set; } = 120.0;
        public double CompMakeupDb { get; set; } = 3.0;

        public bool HasAnyActive => DelayMs > 0 || GateEnabled || CompEnabled;

        public ChannelAudioDspConfig Clone() => new()
        {
            DelayMs = DelayMs,
            GateEnabled = GateEnabled,
            GateThresholdDb = GateThresholdDb,
            GateAttackMs = GateAttackMs,
            GateHoldMs = GateHoldMs,
            GateReleaseMs = GateReleaseMs,
            GateRangeDb = GateRangeDb,
            CompEnabled = CompEnabled,
            CompThresholdDb = CompThresholdDb,
            CompRatio = CompRatio,
            CompAttackMs = CompAttackMs,
            CompReleaseMs = CompReleaseMs,
            CompMakeupDb = CompMakeupDb
        };
    }

    public sealed class MasterAudioDspConfig
    {
        public bool CompEnabled { get; set; } = false;
        public double CompThresholdDb { get; set; } = -14.0;
        public double CompRatio { get; set; } = 2.5;
        public double CompAttackMs { get; set; } = 12.0;
        public double CompReleaseMs { get; set; } = 160.0;
        public double CompMakeupDb { get; set; } = 2.0;

        public bool LimiterEnabled { get; set; } = true;
        public double LimiterCeilingDb { get; set; } = -1.0;
        public double LimiterReleaseMs { get; set; } = 60.0;

        public bool HasAnyActive => CompEnabled || LimiterEnabled;

        public MasterAudioDspConfig Clone() => new()
        {
            CompEnabled = CompEnabled,
            CompThresholdDb = CompThresholdDb,
            CompRatio = CompRatio,
            CompAttackMs = CompAttackMs,
            CompReleaseMs = CompReleaseMs,
            CompMakeupDb = CompMakeupDb,
            LimiterEnabled = LimiterEnabled,
            LimiterCeilingDb = LimiterCeilingDb,
            LimiterReleaseMs = LimiterReleaseMs
        };
    }

    /// <summary>
    /// Real-time 48 kHz interleaved stereo DSP processor for a single mixer channel:
    /// Delay (0-500 ms) -> Noise Gate -> Compressor.
    /// Zero heap allocations in the audio callback path.
    /// </summary>
    public sealed class ChannelDspProcessor
    {
        private const int SampleRate = 48000;
        private const int MaxDelayFrames = 24576; // > 500 ms at 48 kHz

        private float[]? _delayRing; // interleaved L/R
        private int _delayWriteFrame;

        // Noise Gate state
        private float _gateGain = 1.0f;
        private int _gateHoldSamples;
        private bool _gateOpen = true;

        // Compressor state
        private float _compEnv;
        private float _lastCompGrDb;

        public bool IsGateOpen => _gateOpen;
        public float GainReductionDb => _lastCompGrDb;

        private bool _delayRingDirty;

        public void Reset()
        {
            if (_delayRing != null) Array.Clear(_delayRing, 0, _delayRing.Length);
            _delayWriteFrame = 0;
            _delayRingDirty = false;
            _gateGain = 1.0f;
            _gateHoldSamples = 0;
            _gateOpen = true;
            _compEnv = 0f;
            _lastCompGrDb = 0f;
        }

        public void ProcessInPlace(int[] stereoSamples, int sampleCount, ChannelAudioDspConfig cfg)
        {
            int delayMs = Math.Clamp(cfg.DelayMs, 0, 500);
            bool gateOn = cfg.GateEnabled;
            bool compOn = cfg.CompEnabled;

            if (delayMs == 0 && _delayRingDirty && _delayRing != null)
            {
                Array.Clear(_delayRing, 0, _delayRing.Length);
                _delayWriteFrame = 0;
                _delayRingDirty = false;
            }

            if (delayMs == 0 && !gateOn && !compOn)
            {
                _gateOpen = true;
                _lastCompGrDb = 0f;
                return;
            }

            // Lazy-allocate delay ring only when delay > 0
            int delayFrames = 0;
            if (delayMs > 0)
            {
                _delayRing ??= new float[MaxDelayFrames * 2];
                _delayRingDirty = true;
                delayFrames = Math.Clamp((int)(delayMs * (SampleRate / 1000.0)), 1, MaxDelayFrames - 1);
            }

            // Precompute gate params
            float gateOpenThresh = 0f, gateCloseThresh = 0f, gateAtk = 0f, gateRel = 0f, gateFloor = 0f;
            int gateHoldMax = 0;
            if (gateOn)
            {
                double threshDb = Math.Clamp(cfg.GateThresholdDb, -80.0, -5.0);
                gateOpenThresh = DbToLin(threshDb);
                gateCloseThresh = DbToLin(threshDb - 2.5); // 2.5 dB hysteresis prevents chatter
                gateAtk = TimeConst(Math.Clamp(cfg.GateAttackMs, 0.5, 100.0));
                gateRel = TimeConst(Math.Clamp(cfg.GateReleaseMs, 10.0, 1000.0));
                gateHoldMax = (int)(Math.Clamp(cfg.GateHoldMs, 0.0, 500.0) * (SampleRate / 1000.0));
                gateFloor = DbToLin(Math.Clamp(cfg.GateRangeDb, -80.0, 0.0));
            }
            else
            {
                _gateOpen = true;
                _gateGain = 1.0f;
            }

            // Precompute compressor params
            float compThreshDb = 0f, compSlope = 0f, compAtk = 0f, compRel = 0f, compMakeupLin = 1f;
            if (compOn)
            {
                compThreshDb = (float)Math.Clamp(cfg.CompThresholdDb, -45.0, 0.0);
                float ratio = (float)Math.Clamp(cfg.CompRatio, 1.0, 20.0);
                compSlope = 1.0f - (1.0f / ratio);
                compAtk = TimeConst(Math.Clamp(cfg.CompAttackMs, 0.5, 100.0));
                compRel = TimeConst(Math.Clamp(cfg.CompReleaseMs, 10.0, 1000.0));
                compMakeupLin = DbToLin(Math.Clamp(cfg.CompMakeupDb, -6.0, 24.0));
            }
            else
            {
                _lastCompGrDb = 0f;
            }

            float maxGrThisBlock = 0f;
            const float inv32768 = 1.0f / 32768.0f;
            int frames = sampleCount >> 1;

            for (int f = 0; f < frames; f++)
            {
                int idx = f << 1;
                float l = stereoSamples[idx] * inv32768;
                float r = stereoSamples[idx + 1] * inv32768;

                // 1. Audio Delay (Lip-Sync)
                if (delayFrames > 0 && _delayRing != null)
                {
                    int wIdx = _delayWriteFrame << 1;
                    _delayRing[wIdx] = l;
                    _delayRing[wIdx + 1] = r;

                    int readFrame = _delayWriteFrame - delayFrames;
                    if (readFrame < 0) readFrame += MaxDelayFrames;
                    int rIdx = readFrame << 1;
                    l = _delayRing[rIdx];
                    r = _delayRing[rIdx + 1];

                    _delayWriteFrame++;
                    if (_delayWriteFrame >= MaxDelayFrames) _delayWriteFrame = 0;
                }

                // 2. Noise Gate
                if (gateOn)
                {
                    float peak = Math.Max(Math.Abs(l), Math.Abs(r));
                    if (peak >= gateOpenThresh)
                    {
                        _gateOpen = true;
                        _gateHoldSamples = gateHoldMax;
                    }
                    else if (_gateOpen && peak < gateCloseThresh)
                    {
                        if (_gateHoldSamples > 0) _gateHoldSamples--;
                        else _gateOpen = false;
                    }

                    float target = _gateOpen ? 1.0f : gateFloor;
                    float coeff = target > _gateGain ? gateAtk : gateRel;
                    _gateGain = target + coeff * (_gateGain - target);
                    l *= _gateGain;
                    r *= _gateGain;
                }

                // 3. Per-Channel Compressor (soft-knee linked stereo)
                if (compOn)
                {
                    float peak = Math.Max(Math.Abs(l), Math.Abs(r));
                    float coeff = peak > _compEnv ? compAtk : compRel;
                    _compEnv = peak + coeff * (_compEnv - peak);

                    float envDb = 20.0f * MathF.Log10(_compEnv + 1e-6f);
                    float over = envDb - compThreshDb;
                    float grDb = 0f;
                    const float knee = 3.0f;
                    if (over > knee * 0.5f)
                    {
                        grDb = over * compSlope;
                    }
                    else if (over > -knee * 0.5f)
                    {
                        float x = over + knee * 0.5f;
                        grDb = (x * x / (2.0f * knee)) * compSlope;
                    }

                    if (grDb > maxGrThisBlock) maxGrThisBlock = grDb;
                    float gain = compMakeupLin * MathF.Pow(10.0f, -grDb * 0.05f);
                    l *= gain;
                    r *= gain;
                }

                stereoSamples[idx] = (int)(l * 32768.0f);
                stereoSamples[idx + 1] = (int)(r * 32768.0f);
            }

            if (compOn)
                _lastCompGrDb = maxGrThisBlock > _lastCompGrDb ? maxGrThisBlock : _lastCompGrDb * 0.85f;
        }

        private static float DbToLin(double db) => (float)Math.Pow(10.0, db / 20.0);
        private static float TimeConst(double ms) => (float)Math.Exp(-1.0 / Math.Max(1.0, ms * (SampleRate / 1000.0)));
    }

    /// <summary>
    /// Real-time 48 kHz stereo Master PGM bus processor:
    /// Broadcast Glue Compressor -> Fast Brickwall True-Peak Limiter.
    /// </summary>
    public sealed class MasterDspProcessor
    {
        private const int SampleRate = 48000;
        private float _compEnv;
        private float _limEnv;
        private float _lastTotalGrDb;

        public float GainReductionDb => _lastTotalGrDb;

        public unsafe void ProcessToPcm16(
            int[] mixed,
            int sampleCount,
            float effectivePgmLevel,
            MasterAudioDspConfig cfg,
            short* dstPtr,
            out int maxL,
            out int maxR)
        {
            maxL = 0;
            maxR = 0;

            bool compOn = cfg.CompEnabled;
            bool limOn = cfg.LimiterEnabled;

            float compThreshDb = (float)Math.Clamp(cfg.CompThresholdDb, -36.0, 0.0);
            float compRatio = (float)Math.Clamp(cfg.CompRatio, 1.0, 12.0);
            float compSlope = 1.0f - (1.0f / compRatio);
            float compAtk = TimeConst(Math.Clamp(cfg.CompAttackMs, 1.0, 100.0));
            float compRel = TimeConst(Math.Clamp(cfg.CompReleaseMs, 20.0, 1000.0));
            float compMakeupLin = DbToLin(Math.Clamp(cfg.CompMakeupDb, -6.0, 18.0));

            float limCeilingLin = DbToLin(Math.Clamp(cfg.LimiterCeilingDb, -6.0, -0.1));
            float limAtk = TimeConst(0.25); // ultra-fast 0.25 ms attack
            float limRel = TimeConst(Math.Clamp(cfg.LimiterReleaseMs, 10.0, 400.0));

            float maxGr = 0f;
            float scale = effectivePgmLevel / 32768.0f;

            for (int i = 0; i < sampleCount; i += 2)
            {
                float l = mixed[i] * scale;
                float r = mixed[i + 1] * scale;
                float totalGrDb = 0f;

                // 1. Broadcast Master Compressor
                if (compOn)
                {
                    float peak = Math.Max(Math.Abs(l), Math.Abs(r));
                    float coeff = peak > _compEnv ? compAtk : compRel;
                    _compEnv = peak + coeff * (_compEnv - peak);

                    float envDb = 20.0f * MathF.Log10(_compEnv + 1e-6f);
                    float over = envDb - compThreshDb;
                    float grDb = 0f;
                    const float knee = 4.0f;
                    if (over > knee * 0.5f)
                        grDb = over * compSlope;
                    else if (over > -knee * 0.5f)
                    {
                        float x = over + knee * 0.5f;
                        grDb = (x * x / (2.0f * knee)) * compSlope;
                    }

                    totalGrDb += grDb;
                    float gain = compMakeupLin * MathF.Pow(10.0f, -grDb * 0.05f);
                    l *= gain;
                    r *= gain;
                }

                // 2. Brickwall Limiter
                if (limOn)
                {
                    float peak = Math.Max(Math.Abs(l), Math.Abs(r));
                    float coeff = peak > _limEnv ? limAtk : limRel;
                    _limEnv = peak + coeff * (_limEnv - peak);

                    float detector = Math.Max(peak, _limEnv);
                    if (detector > limCeilingLin)
                    {
                        float gain = limCeilingLin / detector;
                        float limGrDb = -20.0f * MathF.Log10(Math.Max(gain, 1e-5f));
                        totalGrDb += limGrDb;
                        l *= gain;
                        r *= gain;
                    }

                    // Hard safety clamp at ceiling
                    if (l > limCeilingLin) l = limCeilingLin;
                    else if (l < -limCeilingLin) l = -limCeilingLin;
                    if (r > limCeilingLin) r = limCeilingLin;
                    else if (r < -limCeilingLin) r = -limCeilingLin;
                }

                if (totalGrDb > maxGr) maxGr = totalGrDb;

                int outL = (int)(l * 32767.0f);
                int outR = (int)(r * 32767.0f);
                if (outL > 32767) outL = 32767;
                else if (outL < -32768) outL = -32768;
                if (outR > 32767) outR = 32767;
                else if (outR < -32768) outR = -32768;

                dstPtr[i] = (short)outL;
                dstPtr[i + 1] = (short)outR;

                int absL = outL < 0 ? -outL : outL;
                int absR = outR < 0 ? -outR : outR;
                if (absL > maxL) maxL = absL;
                if (absR > maxR) maxR = absR;
            }

            if (compOn || limOn)
                _lastTotalGrDb = maxGr > _lastTotalGrDb ? maxGr : _lastTotalGrDb * 0.85f;
            else
                _lastTotalGrDb = 0f;
        }

        private static float DbToLin(double db) => (float)Math.Pow(10.0, db / 20.0);
        private static float TimeConst(double ms) => (float)Math.Exp(-1.0 / Math.Max(1.0, ms * (SampleRate / 1000.0)));
    }

    public static class AudioDspManager
    {
        private static readonly ConcurrentDictionary<string, ChannelAudioDspConfig> _configs =
            new(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, ChannelDspProcessor> _processors =
            new(StringComparer.OrdinalIgnoreCase);

        public static MasterAudioDspConfig MasterConfig { get; private set; } = new();
        public static readonly MasterDspProcessor MasterProcessor = new();

        public static ChannelAudioDspConfig GetOrCreateChannelConfig(string channelKey)
        {
            if (string.IsNullOrWhiteSpace(channelKey)) return new ChannelAudioDspConfig();
            return _configs.GetOrAdd(channelKey, _ => new ChannelAudioDspConfig());
        }

        public static bool HasActiveChannelDsp(string channelKey, out int delayMs)
        {
            delayMs = 0;
            if (string.IsNullOrWhiteSpace(channelKey)) return false;
            if (!_configs.TryGetValue(channelKey, out var cfg)) return false;
            delayMs = cfg.DelayMs;
            return cfg.HasAnyActive;
        }

        public static (bool GateOpen, float GrDb) GetChannelTelemetry(string channelKey)
        {
            if (string.IsNullOrWhiteSpace(channelKey)) return (true, 0f);
            if (_processors.TryGetValue(channelKey, out var proc))
                return (proc.IsGateOpen, proc.GainReductionDb);
            return (true, 0f);
        }

        public static void ProcessChannelInPlace(string channelKey, int[] stereoSamples, int sampleCount)
        {
            if (string.IsNullOrWhiteSpace(channelKey)) return;
            if (!_configs.TryGetValue(channelKey, out var cfg) || !cfg.HasAnyActive) return;
            var proc = _processors.GetOrAdd(channelKey, _ => new ChannelDspProcessor());
            proc.ProcessInPlace(stereoSamples, sampleCount, cfg);
        }

        public static unsafe void ProcessMasterToPcm16(
            int[] mixed,
            int sampleCount,
            float effectivePgmLevel,
            short* dstPtr,
            out int maxL,
            out int maxR)
        {
            MasterProcessor.ProcessToPcm16(mixed, sampleCount, effectivePgmLevel, MasterConfig, dstPtr, out maxL, out maxR);
        }

        public static void LoadFromSettings(AppSettings settings)
        {
            _configs.Clear();
            if (settings.ChannelAudioDsp != null)
            {
                foreach (var kv in settings.ChannelAudioDsp)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null)
                        _configs[kv.Key] = kv.Value.Clone();
                }
            }
            MasterConfig = settings.MasterAudioDsp?.Clone() ?? new MasterAudioDspConfig();
        }

        public static void SaveToSettings(AppSettings settings)
        {
            var dict = new Dictionary<string, ChannelAudioDspConfig>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _configs)
            {
                if (kv.Value.HasAnyActive)
                    dict[kv.Key] = kv.Value.Clone();
            }
            settings.ChannelAudioDsp = dict;
            settings.MasterAudioDsp = MasterConfig.Clone();
        }
    }

    /// <summary>
    /// Broadcast-style per-channel Audio DSP editor (Delay, Noise Gate, Compressor).
    /// </summary>
    public sealed class ChannelAudioDspWindow : Window
    {
        private readonly string _channelKey;
        private readonly ChannelAudioDspConfig _cfg;
        private readonly Action _onPersist;
        private readonly DispatcherTimer _meterTimer;

        private readonly Slider _sldDelay;
        private readonly TextBlock _txtDelay;

        private readonly CheckBox _chkGate;
        private readonly Border _gateBadge;
        private readonly TextBlock _txtGateBadge;
        private readonly Slider _sldGateThresh;
        private readonly TextBlock _txtGateThresh;
        private readonly Slider _sldGateRel;
        private readonly TextBlock _txtGateRel;
        private readonly Slider _sldGateRange;
        private readonly TextBlock _txtGateRange;

        private readonly CheckBox _chkComp;
        private readonly Slider _sldCompThresh;
        private readonly TextBlock _txtCompThresh;
        private readonly Slider _sldCompRatio;
        private readonly TextBlock _txtCompRatio;
        private readonly Slider _sldCompMakeup;
        private readonly TextBlock _txtCompMakeup;
        private readonly ProgressBar _barCompGr;
        private readonly TextBlock _txtCompGr;

        private bool _syncing;

        public ChannelAudioDspWindow(string channelKey, string displayName, Action onPersist)
        {
            _channelKey = channelKey;
            _cfg = AudioDspManager.GetOrCreateChannelConfig(channelKey);
            _onPersist = onPersist;

            Title = $"🎛 Channel Audio DSP — {displayName}";
            Width = 460;
            Height = 560;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(17, 20, 28));
            Foreground = Brushes.White;

            var root = new DockPanel { Margin = new Thickness(14) };

            // Header + Presets
            var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            header.Children.Add(new TextBlock
            {
                Text = $"🎛 CHANNEL DSP — {displayName.ToUpperInvariant()}",
                FontSize = 14,
                FontWeight = FontWeights.Black,
                Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252))
            });

            var presetRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            presetRow.Children.Add(MakePresetBtn("Bypass All", 71, 85, 105, () =>
            {
                _cfg.DelayMs = 0; _cfg.GateEnabled = false; _cfg.CompEnabled = false;
                SyncFromConfig(); _onPersist();
            }));
            presetRow.Children.Add(MakePresetBtn("🎙 Voice Mic", 14, 116, 144, () =>
            {
                _cfg.GateEnabled = true; _cfg.GateThresholdDb = -42; _cfg.GateReleaseMs = 140; _cfg.GateRangeDb = -45;
                _cfg.CompEnabled = true; _cfg.CompThresholdDb = -18; _cfg.CompRatio = 4.0; _cfg.CompMakeupDb = 3.5;
                SyncFromConfig(); _onPersist();
            }));
            presetRow.Children.Add(MakePresetBtn("🎧 Podcast", 124, 58, 237, () =>
            {
                _cfg.GateEnabled = true; _cfg.GateThresholdDb = -46; _cfg.GateReleaseMs = 180; _cfg.GateRangeDb = -50;
                _cfg.CompEnabled = true; _cfg.CompThresholdDb = -20; _cfg.CompRatio = 5.0; _cfg.CompMakeupDb = 5.0;
                SyncFromConfig(); _onPersist();
            }));
            presetRow.Children.Add(MakePresetBtn("⏱ Lip-Sync", 217, 119, 6, () =>
            {
                _cfg.GateEnabled = false; _cfg.CompEnabled = false;
                if (_cfg.DelayMs == 0) _cfg.DelayMs = 80;
                SyncFromConfig(); _onPersist();
            }));
            header.Children.Add(presetRow);
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            // Bottom close
            var closeBtn = new Button
            {
                Content = "Done",
                Height = 30,
                Width = 90,
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = new SolidColorBrush(Color.FromRgb(37, 99, 235)),
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Margin = new Thickness(0, 10, 0, 0)
            };
            closeBtn.Click += (_, __) => { _onPersist(); Close(); };
            DockPanel.SetDock(closeBtn, Dock.Bottom);
            root.Children.Add(closeBtn);

            var stack = new StackPanel();

            // 1. AUDIO DELAY (LIP-SYNC)
            var delayCard = MakeCard("⏱ AUDIO DELAY (LIP-SYNC)", Color.FromRgb(245, 158, 11));
            var delayInner = (StackPanel)delayCard.Child;
            (_sldDelay, _txtDelay) = AddSliderRow(delayInner, "Delay", 0, 500, 1, v => $"{(int)Math.Round(v)} ms", v =>
            {
                _cfg.DelayMs = (int)Math.Round(v);
            });
            var delayBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0) };
            delayBtns.Children.Add(MakeSmallBtn("-10 ms", () => { _sldDelay.Value = Math.Max(0, _sldDelay.Value - 10); _onPersist(); }));
            delayBtns.Children.Add(MakeSmallBtn("-1 ms", () => { _sldDelay.Value = Math.Max(0, _sldDelay.Value - 1); _onPersist(); }));
            delayBtns.Children.Add(MakeSmallBtn("0 ms", () => { _sldDelay.Value = 0; _onPersist(); }));
            delayBtns.Children.Add(MakeSmallBtn("+1 ms", () => { _sldDelay.Value = Math.Min(500, _sldDelay.Value + 1); _onPersist(); }));
            delayBtns.Children.Add(MakeSmallBtn("+10 ms", () => { _sldDelay.Value = Math.Min(500, _sldDelay.Value + 10); _onPersist(); }));
            delayInner.Children.Add(delayBtns);
            stack.Children.Add(delayCard);

            // 2. NOISE GATE
            var gateCard = MakeCard("🔇 NOISE GATE (ROOM HISS KILLER)", Color.FromRgb(56, 189, 248));
            var gateInner = (StackPanel)gateCard.Child;
            var gateTop = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            _chkGate = new CheckBox
            {
                Content = "Enable Noise Gate",
                Foreground = Brushes.White,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            _chkGate.Checked += (_, __) => { if (!_syncing) { _cfg.GateEnabled = true; _onPersist(); } };
            _chkGate.Unchecked += (_, __) => { if (!_syncing) { _cfg.GateEnabled = false; _onPersist(); } };
            gateTop.Children.Add(_chkGate);

            _txtGateBadge = new TextBlock { Text = "BYPASS", FontSize = 9.5, FontWeight = FontWeights.Black, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            _gateBadge = new Border { Width = 62, Height = 18, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromRgb(51, 65, 85)), Child = _txtGateBadge };
            DockPanel.SetDock(_gateBadge, Dock.Right);
            gateTop.Children.Add(_gateBadge);
            gateInner.Children.Add(gateTop);

            (_sldGateThresh, _txtGateThresh) = AddSliderRow(gateInner, "Threshold", -80, -10, 1, v => $"{v:0} dB", v => _cfg.GateThresholdDb = v);
            (_sldGateRel, _txtGateRel) = AddSliderRow(gateInner, "Release", 30, 500, 5, v => $"{v:0} ms", v => _cfg.GateReleaseMs = v);
            (_sldGateRange, _txtGateRange) = AddSliderRow(gateInner, "Floor", -80, 0, 1, v => $"{v:0} dB", v => _cfg.GateRangeDb = v);
            stack.Children.Add(gateCard);

            // 3. CHANNEL COMPRESSOR
            var compCard = MakeCard("🎚 CHANNEL COMPRESSOR", Color.FromRgb(168, 85, 247));
            var compInner = (StackPanel)compCard.Child;
            var compTop = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            _chkComp = new CheckBox
            {
                Content = "Enable Compressor",
                Foreground = Brushes.White,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            _chkComp.Checked += (_, __) => { if (!_syncing) { _cfg.CompEnabled = true; _onPersist(); } };
            _chkComp.Unchecked += (_, __) => { if (!_syncing) { _cfg.CompEnabled = false; _onPersist(); } };
            compTop.Children.Add(_chkComp);

            _txtCompGr = new TextBlock { Text = "GR: 0.0 dB", FontSize = 10.5, FontFamily = new FontFamily("Consolas"), Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36)), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(_txtCompGr, Dock.Right);
            compTop.Children.Add(_txtCompGr);
            compInner.Children.Add(compTop);

            _barCompGr = new ProgressBar
            {
                Minimum = 0,
                Maximum = 18,
                Height = 7,
                Margin = new Thickness(0, 0, 0, 6),
                Background = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
                Foreground = new SolidColorBrush(Color.FromRgb(245, 158, 11)),
                BorderThickness = new Thickness(0)
            };
            compInner.Children.Add(_barCompGr);

            (_sldCompThresh, _txtCompThresh) = AddSliderRow(compInner, "Threshold", -40, 0, 0.5, v => $"{v:0.0} dB", v => _cfg.CompThresholdDb = v);
            (_sldCompRatio, _txtCompRatio) = AddSliderRow(compInner, "Ratio", 1.0, 12.0, 0.5, v => $"{v:0.0}:1", v => _cfg.CompRatio = v);
            (_sldCompMakeup, _txtCompMakeup) = AddSliderRow(compInner, "Makeup", 0.0, 18.0, 0.5, v => $"+{v:0.0} dB", v => _cfg.CompMakeupDb = v);
            stack.Children.Add(compCard);

            root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack });
            Content = root;

            SyncFromConfig();

            _meterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            _meterTimer.Tick += (_, __) =>
            {
                var (open, gr) = AudioDspManager.GetChannelTelemetry(_channelKey);
                if (!_cfg.GateEnabled)
                {
                    _txtGateBadge.Text = "BYPASS";
                    _gateBadge.Background = new SolidColorBrush(Color.FromRgb(51, 65, 85));
                }
                else if (open)
                {
                    _txtGateBadge.Text = "OPEN";
                    _gateBadge.Background = new SolidColorBrush(Color.FromRgb(22, 163, 74));
                }
                else
                {
                    _txtGateBadge.Text = "CLOSED";
                    _gateBadge.Background = new SolidColorBrush(Color.FromRgb(185, 28, 28));
                }
                _barCompGr.Value = Math.Clamp(gr, 0, 18);
                _txtCompGr.Text = $"GR: -{gr:0.0} dB";
            };
            _meterTimer.Start();
            Closed += (_, __) => { _meterTimer.Stop(); _onPersist(); };
        }

        private void SyncFromConfig()
        {
            _syncing = true;
            _sldDelay.Value = Math.Clamp(_cfg.DelayMs, 0, 500);
            _txtDelay.Text = $"{_cfg.DelayMs} ms";
            _chkGate.IsChecked = _cfg.GateEnabled;
            _sldGateThresh.Value = Math.Clamp(_cfg.GateThresholdDb, -80, -10);
            _txtGateThresh.Text = $"{_cfg.GateThresholdDb:0} dB";
            _sldGateRel.Value = Math.Clamp(_cfg.GateReleaseMs, 30, 500);
            _txtGateRel.Text = $"{_cfg.GateReleaseMs:0} ms";
            _sldGateRange.Value = Math.Clamp(_cfg.GateRangeDb, -80, 0);
            _txtGateRange.Text = $"{_cfg.GateRangeDb:0} dB";
            _chkComp.IsChecked = _cfg.CompEnabled;
            _sldCompThresh.Value = Math.Clamp(_cfg.CompThresholdDb, -40, 0);
            _txtCompThresh.Text = $"{_cfg.CompThresholdDb:0.0} dB";
            _sldCompRatio.Value = Math.Clamp(_cfg.CompRatio, 1.0, 12.0);
            _txtCompRatio.Text = $"{_cfg.CompRatio:0.0}:1";
            _sldCompMakeup.Value = Math.Clamp(_cfg.CompMakeupDb, 0.0, 18.0);
            _txtCompMakeup.Text = $"+{_cfg.CompMakeupDb:0.0} dB";
            _syncing = false;
        }

        private (Slider, TextBlock) AddSliderRow(StackPanel parent, string label, double min, double max, double step, Func<double, string> fmt, Action<double> onChanged)
        {
            var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });

            var lbl = new TextBlock { Text = label, FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)), VerticalAlignment = VerticalAlignment.Center };
            var valTxt = new TextBlock { FontSize = 11, FontFamily = new FontFamily("Consolas"), Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252)), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            var sld = new Slider { Minimum = min, Maximum = max, SmallChange = step, LargeChange = step * 5, VerticalAlignment = VerticalAlignment.Center };
            sld.ValueChanged += (_, e) =>
            {
                valTxt.Text = fmt(e.NewValue);
                if (!_syncing) onChanged(e.NewValue);
            };
            sld.PreviewMouseLeftButtonUp += (_, __) => _onPersist();

            Grid.SetColumn(lbl, 0);
            Grid.SetColumn(sld, 1);
            Grid.SetColumn(valTxt, 2);
            g.Children.Add(lbl);
            g.Children.Add(sld);
            g.Children.Add(valTxt);
            parent.Children.Add(g);
            return (sld, valTxt);
        }

        private static Border MakeCard(string title, Color accent)
        {
            var inner = new StackPanel();
            inner.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 10.5,
                FontWeight = FontWeights.Black,
                Foreground = new SolidColorBrush(accent),
                Margin = new Thickness(0, 0, 0, 6)
            });
            return new Border
            {
                Margin = new Thickness(0, 0, 0, 10),
                Padding = new Thickness(10),
                Background = new SolidColorBrush(Color.FromRgb(26, 31, 44)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Child = inner
            };
        }

        private static Button MakePresetBtn(string text, byte r, byte g, byte b, Action onClick)
        {
            var btn = new Button
            {
                Content = text,
                Height = 24,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(0, 0, 6, 0),
                Background = new SolidColorBrush(Color.FromRgb(r, g, b)),
                Foreground = Brushes.White,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            btn.Click += (_, __) => onClick();
            return btn;
        }

        private static Button MakeSmallBtn(string text, Action onClick)
        {
            var btn = new Button
            {
                Content = text,
                Height = 22,
                Padding = new Thickness(7, 0, 7, 0),
                Margin = new Thickness(4, 0, 0, 0),
                Background = new SolidColorBrush(Color.FromRgb(45, 55, 72)),
                Foreground = Brushes.White,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            btn.Click += (_, __) => onClick();
            return btn;
        }
    }

    /// <summary>
    /// Broadcast Master Bus DSP editor (Compressor + Brickwall Limiter).
    /// </summary>
    public sealed class MasterAudioDspWindow : Window
    {
        private readonly MasterAudioDspConfig _cfg;
        private readonly Action _onPersist;
        private readonly DispatcherTimer _meterTimer;

        private readonly CheckBox _chkComp;
        private readonly Slider _sldCompThresh;
        private readonly TextBlock _txtCompThresh;
        private readonly Slider _sldCompRatio;
        private readonly TextBlock _txtCompRatio;
        private readonly Slider _sldCompMakeup;
        private readonly TextBlock _txtCompMakeup;

        private readonly CheckBox _chkLim;
        private readonly Slider _sldLimCeil;
        private readonly TextBlock _txtLimCeil;
        private readonly Slider _sldLimRel;
        private readonly TextBlock _txtLimRel;

        private readonly ProgressBar _barGr;
        private readonly TextBlock _txtGr;
        private bool _syncing;

        public MasterAudioDspWindow(Action onPersist)
        {
            _cfg = AudioDspManager.MasterConfig;
            _onPersist = onPersist;

            Title = "🛡 Master PGM Bus DSP (Compressor & Brickwall Limiter)";
            Width = 460;
            Height = 470;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(17, 20, 28));
            Foreground = Brushes.White;

            var root = new DockPanel { Margin = new Thickness(14) };

            var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            header.Children.Add(new TextBlock
            {
                Text = "🛡 MASTER PGM BUS — COMPRESSOR & LIMITER",
                FontSize = 13.5,
                FontWeight = FontWeights.Black,
                Foreground = new SolidColorBrush(Color.FromRgb(248, 113, 113))
            });

            var presetRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            presetRow.Children.Add(MakePresetBtn("Bypass", 71, 85, 105, () =>
            {
                _cfg.CompEnabled = false; _cfg.LimiterEnabled = false;
                SyncFromConfig(); _onPersist();
            }));
            presetRow.Children.Add(MakePresetBtn("🛡 Safety Only", 22, 163, 74, () =>
            {
                _cfg.CompEnabled = false; _cfg.LimiterEnabled = true; _cfg.LimiterCeilingDb = -1.0; _cfg.LimiterReleaseMs = 60;
                SyncFromConfig(); _onPersist();
            }));
            presetRow.Children.Add(MakePresetBtn("📺 Broadcast -1 dB", 37, 99, 235, () =>
            {
                _cfg.CompEnabled = true; _cfg.CompThresholdDb = -14; _cfg.CompRatio = 2.5; _cfg.CompMakeupDb = 2.5;
                _cfg.LimiterEnabled = true; _cfg.LimiterCeilingDb = -1.0; _cfg.LimiterReleaseMs = 60;
                SyncFromConfig(); _onPersist();
            }));
            presetRow.Children.Add(MakePresetBtn("🎙 Podcast Loud", 124, 58, 237, () =>
            {
                _cfg.CompEnabled = true; _cfg.CompThresholdDb = -18; _cfg.CompRatio = 3.5; _cfg.CompMakeupDb = 4.5;
                _cfg.LimiterEnabled = true; _cfg.LimiterCeilingDb = -0.5; _cfg.LimiterReleaseMs = 50;
                SyncFromConfig(); _onPersist();
            }));
            header.Children.Add(presetRow);
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            var closeBtn = new Button
            {
                Content = "Done",
                Height = 30,
                Width = 90,
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = new SolidColorBrush(Color.FromRgb(37, 99, 235)),
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Margin = new Thickness(0, 10, 0, 0)
            };
            closeBtn.Click += (_, __) => { _onPersist(); Close(); };
            DockPanel.SetDock(closeBtn, Dock.Bottom);
            root.Children.Add(closeBtn);

            var stack = new StackPanel();

            // Live Gain Reduction Bar
            var grRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            grRow.Children.Add(new TextBlock { Text = "LIVE GAIN REDUCTION", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)) });
            _txtGr = new TextBlock { Text = "0.0 dB", FontSize = 11, FontFamily = new FontFamily("Consolas"), Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36)) };
            DockPanel.SetDock(_txtGr, Dock.Right);
            grRow.Children.Add(_txtGr);
            stack.Children.Add(grRow);

            _barGr = new ProgressBar
            {
                Minimum = 0,
                Maximum = 18,
                Height = 9,
                Margin = new Thickness(0, 0, 0, 12),
                Background = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
                Foreground = new SolidColorBrush(Color.FromRgb(245, 158, 11)),
                BorderThickness = new Thickness(0)
            };
            stack.Children.Add(_barGr);

            // 1. MASTER COMPRESSOR
            var compCard = MakeCard("🎚 MASTER BROADCAST COMPRESSOR", Color.FromRgb(168, 85, 247));
            var compInner = (StackPanel)compCard.Child;
            _chkComp = new CheckBox { Content = "Enable Master Compressor", Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
            _chkComp.Checked += (_, __) => { if (!_syncing) { _cfg.CompEnabled = true; _onPersist(); } };
            _chkComp.Unchecked += (_, __) => { if (!_syncing) { _cfg.CompEnabled = false; _onPersist(); } };
            compInner.Children.Add(_chkComp);

            (_sldCompThresh, _txtCompThresh) = AddSliderRow(compInner, "Threshold", -30, 0, 0.5, v => $"{v:0.0} dB", v => _cfg.CompThresholdDb = v);
            (_sldCompRatio, _txtCompRatio) = AddSliderRow(compInner, "Ratio", 1.0, 8.0, 0.5, v => $"{v:0.0}:1", v => _cfg.CompRatio = v);
            (_sldCompMakeup, _txtCompMakeup) = AddSliderRow(compInner, "Makeup", 0.0, 12.0, 0.5, v => $"+{v:0.0} dB", v => _cfg.CompMakeupDb = v);
            stack.Children.Add(compCard);

            // 2. BRICKWALL LIMITER
            var limCard = MakeCard("🛡 BRICKWALL TRUE-PEAK LIMITER", Color.FromRgb(239, 68, 68));
            var limInner = (StackPanel)limCard.Child;
            _chkLim = new CheckBox { Content = "Enable Brickwall Limiter (No Clipping)", Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
            _chkLim.Checked += (_, __) => { if (!_syncing) { _cfg.LimiterEnabled = true; _onPersist(); } };
            _chkLim.Unchecked += (_, __) => { if (!_syncing) { _cfg.LimiterEnabled = false; _onPersist(); } };
            limInner.Children.Add(_chkLim);

            (_sldLimCeil, _txtLimCeil) = AddSliderRow(limInner, "Ceiling", -6.0, -0.1, 0.1, v => $"{v:0.0} dBFS", v => _cfg.LimiterCeilingDb = v);
            (_sldLimRel, _txtLimRel) = AddSliderRow(limInner, "Release", 15, 250, 5, v => $"{v:0} ms", v => _cfg.LimiterReleaseMs = v);
            stack.Children.Add(limCard);

            root.Children.Add(stack);
            Content = root;

            SyncFromConfig();

            _meterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            _meterTimer.Tick += (_, __) =>
            {
                float gr = AudioDspManager.MasterProcessor.GainReductionDb;
                _barGr.Value = Math.Clamp(gr, 0, 18);
                _txtGr.Text = $"-{gr:0.0} dB";
            };
            _meterTimer.Start();
            Closed += (_, __) => { _meterTimer.Stop(); _onPersist(); };
        }

        private void SyncFromConfig()
        {
            _syncing = true;
            _chkComp.IsChecked = _cfg.CompEnabled;
            _sldCompThresh.Value = Math.Clamp(_cfg.CompThresholdDb, -30, 0);
            _txtCompThresh.Text = $"{_cfg.CompThresholdDb:0.0} dB";
            _sldCompRatio.Value = Math.Clamp(_cfg.CompRatio, 1.0, 8.0);
            _txtCompRatio.Text = $"{_cfg.CompRatio:0.0}:1";
            _sldCompMakeup.Value = Math.Clamp(_cfg.CompMakeupDb, 0.0, 12.0);
            _txtCompMakeup.Text = $"+{_cfg.CompMakeupDb:0.0} dB";

            _chkLim.IsChecked = _cfg.LimiterEnabled;
            _sldLimCeil.Value = Math.Clamp(_cfg.LimiterCeilingDb, -6.0, -0.1);
            _txtLimCeil.Text = $"{_cfg.LimiterCeilingDb:0.0} dBFS";
            _sldLimRel.Value = Math.Clamp(_cfg.LimiterReleaseMs, 15, 250);
            _txtLimRel.Text = $"{_cfg.LimiterReleaseMs:0} ms";
            _syncing = false;
        }

        private (Slider, TextBlock) AddSliderRow(StackPanel parent, string label, double min, double max, double step, Func<double, string> fmt, Action<double> onChanged)
        {
            var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });

            var lbl = new TextBlock { Text = label, FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)), VerticalAlignment = VerticalAlignment.Center };
            var valTxt = new TextBlock { FontSize = 11, FontFamily = new FontFamily("Consolas"), Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252)), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            var sld = new Slider { Minimum = min, Maximum = max, SmallChange = step, LargeChange = step * 5, VerticalAlignment = VerticalAlignment.Center };
            sld.ValueChanged += (_, e) =>
            {
                valTxt.Text = fmt(e.NewValue);
                if (!_syncing) onChanged(e.NewValue);
            };
            sld.PreviewMouseLeftButtonUp += (_, __) => _onPersist();

            Grid.SetColumn(lbl, 0);
            Grid.SetColumn(sld, 1);
            Grid.SetColumn(valTxt, 2);
            g.Children.Add(lbl);
            g.Children.Add(sld);
            g.Children.Add(valTxt);
            parent.Children.Add(g);
            return (sld, valTxt);
        }

        private static Border MakeCard(string title, Color accent)
        {
            var inner = new StackPanel();
            inner.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 10.5,
                FontWeight = FontWeights.Black,
                Foreground = new SolidColorBrush(accent),
                Margin = new Thickness(0, 0, 0, 6)
            });
            return new Border
            {
                Margin = new Thickness(0, 0, 0, 10),
                Padding = new Thickness(10),
                Background = new SolidColorBrush(Color.FromRgb(26, 31, 44)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Child = inner
            };
        }

        private static Button MakePresetBtn(string text, byte r, byte g, byte b, Action onClick)
        {
            var btn = new Button
            {
                Content = text,
                Height = 24,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(0, 0, 6, 0),
                Background = new SolidColorBrush(Color.FromRgb(r, g, b)),
                Foreground = Brushes.White,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            btn.Click += (_, __) => onClick();
            return btn;
        }
    }
}

