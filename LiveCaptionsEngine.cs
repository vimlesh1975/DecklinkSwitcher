using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NAudio.Wave;
using Whisper.net;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;

namespace DecklinkSwitcher
{
    public sealed class CaptionLanguageOption
    {
        public string Code { get; init; } = "mr";      // Whisper ISO code ("mr", "hi", "en", "auto", ...)
        public string Bcp47 { get; init; } = "mr-IN";  // Browser Web Speech BCP-47 ("mr-IN", "hi-IN", "en-IN", ...)
        public string DisplayName { get; init; } = "";
        public override string ToString() => DisplayName;
    }

    internal sealed class PcmRingAudioStream : Stream
    {
        private readonly byte[] _buf;
        private int _readPos;
        private int _writePos;
        private int _count;
        public static readonly CaptionLanguageOption[] TranslateTargets =
        {
            new() { Code = "off", Bcp47 = "off",   DisplayName = "Off (Original Language)" },
            new() { Code = "en",  Bcp47 = "en",    DisplayName = "English [en]" },
            new() { Code = "mr",  Bcp47 = "mr",    DisplayName = "Marathi (मराठी) [mr]" },
            new() { Code = "hi",  Bcp47 = "hi",    DisplayName = "Hindi (हिन्दी) [hi]" },
            new() { Code = "gu",  Bcp47 = "gu",    DisplayName = "Gujarati (ગુજરાતી) [gu]" },
            new() { Code = "ta",  Bcp47 = "ta",    DisplayName = "Tamil (தமிழ்) [ta]" },
            new() { Code = "te",  Bcp47 = "te",    DisplayName = "Telugu (తెలుగు) [te]" },
            new() { Code = "bn",  Bcp47 = "bn",    DisplayName = "Bengali (বাংলা) [bn]" },
            new() { Code = "kn",  Bcp47 = "kn",    DisplayName = "Kannada (ಕನ್ನಡ) [kn]" },
            new() { Code = "ml",  Bcp47 = "ml",    DisplayName = "Malayalam (മലയാളം) [ml]" },
            new() { Code = "pa",  Bcp47 = "pa",    DisplayName = "Punjabi (ਪੰਜਾਬੀ) [pa]" },
            new() { Code = "ur",  Bcp47 = "ur",    DisplayName = "Urdu (اردو) [ur]" },
            new() { Code = "es",  Bcp47 = "es",    DisplayName = "Spanish [es]" },
            new() { Code = "fr",  Bcp47 = "fr",    DisplayName = "French [fr]" },
            new() { Code = "ar",  Bcp47 = "ar",    DisplayName = "Arabic [ar]" }
        };

        private static readonly HttpClient _translateHttp = new() { Timeout = TimeSpan.FromSeconds(4) };
        private static readonly SemaphoreSlim _whisperGlobalGate = new(1, 1);
        private readonly object _lock = new();
        private volatile bool _closed;

        public PcmRingAudioStream(int capacityBytes = 16000 * 2 * 4)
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
                        _readPos = (_readPos + 1) % _buf.Length;
                }
                Monitor.PulseAll(_lock);
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            lock (_lock)
            {
                while (_count == 0 && !_closed) Monitor.Wait(_lock, 100);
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
            lock (_lock) { _closed = true; Monitor.PulseAll(_lock); }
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

    /// <summary>
    /// Real-time Live Captions engine supporting:
    /// 1) Offline Whisper (Whisper.net — Marathi, Hindi, English &amp; 90+ languages, Mic or PGM Audio)
    /// 2) Browser Web Speech API (Chrome/Edge via Web Remote /captions — instant Marathi/Hindi/English)
    /// 3) Windows Speech Recognition (System.Speech — offline English)
    /// </summary>
    public sealed class LiveCaptionsEngine : IDisposable
    {
        public static readonly CaptionLanguageOption[] SupportedLanguages =
        {
            new() { Code = "mr",   Bcp47 = "mr-IN", DisplayName = "Marathi (मराठी) [mr]" },
            new() { Code = "hi",   Bcp47 = "hi-IN", DisplayName = "Hindi (हिन्दी) [hi]" },
            new() { Code = "en",   Bcp47 = "en-IN", DisplayName = "English (India) [en]" },
            new() { Code = "en",   Bcp47 = "en-US", DisplayName = "English (US) [en-US]" },
            new() { Code = "auto", Bcp47 = "mr-IN", DisplayName = "Auto-Detect (Whisper) [auto]" },
            new() { Code = "gu",   Bcp47 = "gu-IN", DisplayName = "Gujarati (ગુજરાતી) [gu]" },
            new() { Code = "ta",   Bcp47 = "ta-IN", DisplayName = "Tamil (தமிழ்) [ta]" },
            new() { Code = "te",   Bcp47 = "te-IN", DisplayName = "Telugu (తెలుగు) [te]" },
            new() { Code = "bn",   Bcp47 = "bn-IN", DisplayName = "Bengali (বাংলা) [bn]" },
            new() { Code = "kn",   Bcp47 = "kn-IN", DisplayName = "Kannada (ಕನ್ನಡ) [kn]" },
            new() { Code = "ml",   Bcp47 = "ml-IN", DisplayName = "Malayalam (മലയാളം) [ml]" },
            new() { Code = "pa",   Bcp47 = "pa-IN", DisplayName = "Punjabi (ਪੰਜਾਬੀ) [pa]" },
            new() { Code = "ur",   Bcp47 = "ur-IN", DisplayName = "Urdu (اردو) [ur]" }
        };

        public static readonly CaptionLanguageOption[] TranslateTargets =
        {
            new() { Code = "off", Bcp47 = "off",   DisplayName = "Off (Original Language)" },
            new() { Code = "en",  Bcp47 = "en",    DisplayName = "English [en]" },
            new() { Code = "mr",  Bcp47 = "mr",    DisplayName = "Marathi (मराठी) [mr]" },
            new() { Code = "hi",  Bcp47 = "hi",    DisplayName = "Hindi (हिन्दी) [hi]" },
            new() { Code = "gu",  Bcp47 = "gu",    DisplayName = "Gujarati (ગુજરાતી) [gu]" },
            new() { Code = "ta",  Bcp47 = "ta",    DisplayName = "Tamil (தமிழ்) [ta]" },
            new() { Code = "te",  Bcp47 = "te",    DisplayName = "Telugu (తెలుగు) [te]" },
            new() { Code = "bn",  Bcp47 = "bn",    DisplayName = "Bengali (বাংলা) [bn]" },
            new() { Code = "kn",  Bcp47 = "kn",    DisplayName = "Kannada (ಕನ್ನಡ) [kn]" },
            new() { Code = "ml",  Bcp47 = "ml",    DisplayName = "Malayalam (മലയാളം) [ml]" },
            new() { Code = "pa",  Bcp47 = "pa",    DisplayName = "Punjabi (ਪੰਜਾਬੀ) [pa]" },
            new() { Code = "ur",  Bcp47 = "ur",    DisplayName = "Urdu (اردو) [ur]" },
            new() { Code = "es",  Bcp47 = "es",    DisplayName = "Spanish [es]" },
            new() { Code = "fr",  Bcp47 = "fr",    DisplayName = "French [fr]" },
            new() { Code = "ar",  Bcp47 = "ar",    DisplayName = "Arabic [ar]" }
        };

        private static readonly HttpClient _translateHttp = new() { Timeout = TimeSpan.FromSeconds(4) };
        private static readonly SemaphoreSlim _whisperGlobalGate = new(1, 1);
        private readonly object _lock = new();
        private readonly object _whisperAudioLock = new();
        private readonly List<float> _whisperSamples = new();

        private SpeechRecognitionEngine? _sapiEngine;
        private PcmRingAudioStream? _sapiPgmStream;

        private WaveInEvent? _whisperMic;
        private volatile bool _whisperActive;
        private CancellationTokenSource? _whisperCts;

        private readonly List<(DateTime Utc, string Text)> _transcript = new();
        private string _committedTail = "";
        private string _liveHypothesis = "";
        private long _lastSpeechTick = Stopwatch.GetTimestamp();

        public bool IsListening { get; private set; }
        public string EngineMode { get; set; } = "Whisper"; // "Whisper" or "Windows Speech"
        public string InputMode { get; set; } = "Microphone"; // "Microphone" or "PGM Audio"
        public string LanguageCode { get; set; } = "mr";
        public string TranslateToCode { get; set; } = "off"; // "off", "en", "hi", "mr", ...
        public bool BilingualMode { get; set; } = false;
        public string CurrentDisplayText { get; private set; } = "";
        public string LastError { get; private set; } = "";

        public event Action<string>? OnCaptionChanged;
        public event Action<bool, string>? OnStateChanged;

        public static string GetWhisperFolder() => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "whisper");

        public static string? FindWhisperModelPath()
        {
            string dir = GetWhisperFolder();
            string small = Path.Combine(dir, "ggml-small.bin");
            if (File.Exists(small) && new FileInfo(small).Length > 200_000_000) return small;
            string bas = Path.Combine(dir, "ggml-base.bin");
            if (File.Exists(bas) && new FileInfo(bas).Length > 50_000_000) return bas;
            return null;
        }

        public bool Start(string engineMode, string inputMode, string languageCode)
        {
            Stop();
            EngineMode = string.IsNullOrWhiteSpace(engineMode) ? "Whisper" : engineMode;
            InputMode = string.IsNullOrWhiteSpace(inputMode) ? "Microphone" : inputMode;
            LanguageCode = string.IsNullOrWhiteSpace(languageCode) ? "mr" : languageCode.Trim().ToLowerInvariant();
            LastError = "";

            if (string.Equals(EngineMode, "Windows Speech", StringComparison.OrdinalIgnoreCase))
                return StartSapi();

            return StartWhisper();
        }

        private bool StartWhisper()
        {
            string? modelPath = FindWhisperModelPath();
            if (string.IsNullOrWhiteSpace(modelPath))
            {
                LastError = "Whisper model not found in bin\\whisper\\ggml-base.bin";
                OnStateChanged?.Invoke(false, LastError);
                return false;
            }

            lock (_lock)
            {
                try
                {
                    lock (_whisperAudioLock) _whisperSamples.Clear();

                    if (string.Equals(InputMode, "Microphone", StringComparison.OrdinalIgnoreCase))
                    {
                        _whisperMic = new WaveInEvent
                        {
                            WaveFormat = new WaveFormat(16000, 16, 1),
                            BufferMilliseconds = 100
                        };
                        _whisperMic.DataAvailable += (_, e) =>
                        {
                            if (!IsListening || e.BytesRecorded < 2) return;
                            int count = e.BytesRecorded / 2;
                            lock (_whisperAudioLock)
                            {
                                for (int i = 0; i < count; i++)
                                {
                                    short s = BitConverter.ToInt16(e.Buffer, i * 2);
                                    _whisperSamples.Add(s / 32768f);
                                }
                                if (_whisperSamples.Count > 16000 * 10)
                                    _whisperSamples.RemoveRange(0, _whisperSamples.Count - 16000 * 10);
                            }
                        };
                        _whisperMic.StartRecording();
                    }

                    _whisperCts = new CancellationTokenSource();
                    var ct = _whisperCts.Token;
                    _whisperActive = true;
                    IsListening = true;
                    _lastSpeechTick = Stopwatch.GetTimestamp();

                    string langSnap = LanguageCode;
                    string transSnap = TranslateToCode;
                    bool biSnap = BilingualMode;
                    string inpSnap = InputMode;

                    OnStateChanged?.Invoke(true, $"Starting Whisper ({langSnap.ToUpperInvariant()})...");

                    // Serialized via _whisperGlobalGate so two native ggml-cpu-whisper contexts NEVER overlap
                    // and ProcessAsync is NEVER aborted mid-call before native threads exit.
                    Task.Run(() => WhisperWorkerLoop(modelPath, langSnap, transSnap, biSnap, inpSnap, ct));
                    return true;
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    CleanupLocked();
                    OnStateChanged?.Invoke(false, "Whisper error: " + ex.Message);
                    return false;
                }
            }
        }

        private async Task WhisperWorkerLoop(string modelPath, string langCode, string translateTo, bool bilingual, string inputMode, CancellationToken ct)
        {
            const int targetChunkSamples = 16000 * 3; // 3.0 seconds @ 16kHz
            const int minChunkSamples = 16000 * 2;    // 2.0 seconds minimum

            bool gateEntered = false;
            WhisperFactory? factory = null;
            WhisperProcessor? proc = null;

            try
            {
                await _whisperGlobalGate.WaitAsync(ct);
                gateEntered = true;
                if (ct.IsCancellationRequested || !_whisperActive) return;

                factory = WhisperFactory.FromPath(modelPath);
                var builder = factory.CreateBuilder()
                    .WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 2, 4));

                bool whisperNativeToEnglish =
                    string.Equals(translateTo, "en", StringComparison.OrdinalIgnoreCase)
                    && !bilingual
                    && !string.Equals(langCode, "en", StringComparison.OrdinalIgnoreCase);

                if (whisperNativeToEnglish)
                {
                    builder = builder.WithTranslate();
                }
                else if (string.Equals(langCode, "auto", StringComparison.OrdinalIgnoreCase))
                {
                    builder = builder.WithLanguageDetection();
                }
                else
                {
                    builder = builder.WithLanguage(langCode);
                    string? scriptPrompt = GetScriptAnchorPrompt(langCode);
                    if (!string.IsNullOrEmpty(scriptPrompt))
                        builder = builder.WithPrompt(scriptPrompt);
                }

                proc = builder.Build();

                string transTag = string.Equals(translateTo, "off", StringComparison.OrdinalIgnoreCase) ? "" : $" → {translateTo.ToUpperInvariant()}";
                string modelTag = Path.GetFileNameWithoutExtension(modelPath).Replace("ggml-", "");
                OnStateChanged?.Invoke(true, $"Whisper ({modelTag}) • {inputMode} • {langCode.ToUpperInvariant()}{transTag}");

                while (!ct.IsCancellationRequested && _whisperActive)
                {
                    try
                    {
                        await Task.Delay(350, ct);
                        float[]? chunk = null;
                        lock (_whisperAudioLock)
                        {
                            if (_whisperSamples.Count >= targetChunkSamples)
                            {
                                chunk = _whisperSamples.GetRange(0, targetChunkSamples).ToArray();
                                _whisperSamples.RemoveRange(0, targetChunkSamples - (int)(16000 * 0.35));
                            }
                            else if (_whisperSamples.Count >= minChunkSamples)
                            {
                                int tailStart = _whisperSamples.Count - (int)(16000 * 0.4);
                                double tailSum = 0;
                                for (int i = tailStart; i < _whisperSamples.Count; i++) tailSum += _whisperSamples[i] * _whisperSamples[i];
                                double tailRms = Math.Sqrt(tailSum / Math.Max(1, _whisperSamples.Count - tailStart));
                                if (tailRms < 0.008)
                                {
                                    chunk = _whisperSamples.ToArray();
                                    _whisperSamples.Clear();
                                }
                            }
                        }

                        if (chunk == null || chunk.Length == 0) continue;

                        double sumSq = 0;
                        for (int i = 0; i < chunk.Length; i++) sumSq += chunk[i] * chunk[i];
                        double rms = Math.Sqrt(sumSq / chunk.Length);
                        if (rms < 0.007) continue;

                        var sb = new StringBuilder();
                        // CRITICAL: Pass CancellationToken.None so native ggml-cpu-whisper.dll threads
                        // always finish cleanly before proc/factory are disposed.
                        await foreach (var seg in proc.ProcessAsync(chunk, CancellationToken.None))
                        {
                            string t = CleanWhisperText(seg.Text, whisperNativeToEnglish ? "en" : langCode);
                            if (!string.IsNullOrWhiteSpace(t))
                            {
                                if (sb.Length > 0) sb.Append(' ');
                                sb.Append(t);
                            }
                        }

                        if (ct.IsCancellationRequested || !_whisperActive) break;

                        string finalTxt = sb.ToString().Trim();
                        if (!string.IsNullOrWhiteSpace(finalTxt))
                        {
                            PushExternalCaption(finalTxt, isFinal: true, skipOnlineTranslate: whisperNativeToEnglish);
                        }
                    }
                    catch (OperationCanceledException) { break; }
                    catch { }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                LastError = ex.Message;
                OnStateChanged?.Invoke(false, "Whisper error: " + ex.Message);
            }
            finally
            {
                try { proc?.Dispose(); } catch { }
                try { factory?.Dispose(); } catch { }
                if (gateEntered) _whisperGlobalGate.Release();
            }
        }

        private static string? GetScriptAnchorPrompt(string langCode) => langCode.ToLowerInvariant() switch
        {
            "mr" => "नमस्कार, आजच्या ताज्या बातम्या. कृपया मराठी देवनागरी लिपीत लिहा.",
            "hi" => "नमस्कार, आज की ताज़ा खबरें। कृपया हिंदी देवनागरी लिपि में लिखें।",
            "gu" => "નમસ્કાર, આજના તાજા સમાચાર.",
            "ta" => "வணக்கம், இன்றைய முக்கிய செய்திகள்.",
            "te" => "నమస్కారం, నేటి ముఖ్య వార్తలు.",
            "bn" => "নমস্কার, আজকের তাজা খবর।",
            "kn" => "ನಮಸ್ಕಾರ, ಇಂದಿನ ಪ್ರಮುಖ ಸುದ್ದಿಗಳು.",
            "ml" => "നമസ്കാരം, ഇന്നത്തെ പ്രധാന വാർത്തകൾ.",
            "pa" => "ਸਤ ਸ੍ਰੀ ਅਕਾਲ, ਅੱਜ ਦੀਆਂ ਤਾਜ਼ਾ ਖ਼ਬਰਾਂ।",
            _ => null
        };

        private static string CleanWhisperText(string? raw, string langCode)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string t = raw.Trim();
            if (t.StartsWith("[") && t.EndsWith("]")) return "";
            if (t.StartsWith("(") && t.EndsWith(")")) return "";
            if (string.Equals(t, "Thank you.", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(t, "Thanks for watching.", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(t, "Subtitles by", StringComparison.OrdinalIgnoreCase))
                return "";

            // Prevent Perso-Arabic (Urdu) script drift when Marathi or Hindi (Devanagari) is selected
            if (langCode is "mr" or "hi")
            {
                bool hasArabicUrdu = false;
                foreach (char c in t)
                {
                    if ((c >= '\u0600' && c <= '\u06FF') || (c >= '\u0750' && c <= '\u077F') ||
                        (c >= '\uFB50' && c <= '\uFDFF') || (c >= '\uFE70' && c <= '\uFEFF'))
                    {
                        hasArabicUrdu = true;
                        break;
                    }
                }
                if (hasArabicUrdu) return "";
            }
            return t;
        }

        private bool StartSapi()
        {
            lock (_lock)
            {
                try
                {
                    var all = SpeechRecognitionEngine.InstalledRecognizers();
                    if (all.Count == 0)
                        throw new InvalidOperationException("No Windows Speech Recognition engine installed.");

                    RecognizerInfo chosen = all[0];
                    foreach (var info in all)
                    {
                        if (info.Culture.Name.StartsWith(LanguageCode, StringComparison.OrdinalIgnoreCase))
                        {
                            chosen = info;
                            break;
                        }
                    }

                    _sapiEngine = new SpeechRecognitionEngine(chosen);
                    _sapiEngine.LoadGrammar(new DictationGrammar());
                    _sapiEngine.InitialSilenceTimeout = TimeSpan.Zero;
                    _sapiEngine.BabbleTimeout = TimeSpan.Zero;
                    _sapiEngine.EndSilenceTimeout = TimeSpan.FromMilliseconds(450);

                    if (string.Equals(InputMode, "PGM Audio", StringComparison.OrdinalIgnoreCase))
                    {
                        _sapiPgmStream = new PcmRingAudioStream();
                        var fmt = new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono);
                        _sapiEngine.SetInputToAudioStream(_sapiPgmStream, fmt);
                    }
                    else
                    {
                        _sapiEngine.SetInputToDefaultAudioDevice();
                    }

                    _sapiEngine.SpeechHypothesized += (_, e) =>
                    {
                        string txt = e.Result?.Text?.Trim() ?? "";
                        if (!string.IsNullOrWhiteSpace(txt)) PushExternalCaption(txt, isFinal: false);
                    };
                    _sapiEngine.SpeechRecognized += (_, e) =>
                    {
                        string txt = e.Result?.Text?.Trim() ?? "";
                        if (!string.IsNullOrWhiteSpace(txt)) PushExternalCaption(txt, isFinal: true);
                    };
                    _sapiEngine.RecognizeAsync(RecognizeMode.Multiple);

                    IsListening = true;
                    _lastSpeechTick = Stopwatch.GetTimestamp();
                    OnStateChanged?.Invoke(true, $"Windows Speech • {InputMode} • {chosen.Culture.Name}");
                    return true;
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    CleanupLocked();
                    OnStateChanged?.Invoke(false, "SAPI error: " + ex.Message);
                    return false;
                }
            }
        }

        /// <summary>
        /// Feeds 48 kHz 16-bit interleaved stereo PCM from PGM audio mixer into Whisper or SAPI.
        /// Zero overhead when not listening in PGM Audio mode.
        /// </summary>
        public unsafe void FeedPgmAudio48kStereo(IntPtr interleavedStereoPtr, int sampleFrames)
        {
            if (!IsListening || !string.Equals(InputMode, "PGM Audio", StringComparison.OrdinalIgnoreCase)
                || interleavedStereoPtr == IntPtr.Zero || sampleFrames < 3)
                return;

            int outSamples = sampleFrames / 3;
            short* src = (short*)interleavedStereoPtr;

            if (_whisperActive)
            {
                lock (_whisperAudioLock)
                {
                    for (int f = 0; f + 2 < sampleFrames; f += 3)
                    {
                        int sum = src[f * 2] + src[f * 2 + 1]
                                + src[(f + 1) * 2] + src[(f + 1) * 2 + 1]
                                + src[(f + 2) * 2] + src[(f + 2) * 2 + 1];
                        _whisperSamples.Add(Math.Clamp(sum / 6, -32768, 32767) / 32768f);
                    }
                    if (_whisperSamples.Count > 16000 * 10)
                        _whisperSamples.RemoveRange(0, _whisperSamples.Count - 16000 * 10);
                }
                return;
            }

            if (_sapiPgmStream != null)
            {
                byte[] mono16k = new byte[outSamples * 2];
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
                _sapiPgmStream.WritePcm(mono16k, 0, outIdx * 2);
            }
        }

        private static async Task<string?> TranslateOnlineAsync(string text, string sourceLang, string targetLang)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(targetLang) || targetLang == "off")
                return null;

            string sl = string.IsNullOrWhiteSpace(sourceLang) || sourceLang == "auto" ? "auto" : sourceLang.Split('-')[0].ToLowerInvariant();
            string tl = targetLang.Split('-')[0].ToLowerInvariant();
            if (string.Equals(sl, tl, StringComparison.OrdinalIgnoreCase)) return text;

            // 1) Google clients5 endpoint (reliable, rarely rate-limited)
            try
            {
                string url = $"https://clients5.google.com/translate_a/t?client=dict-chrome-ex&sl={Uri.EscapeDataString(sl)}&tl={Uri.EscapeDataString(tl)}&q={Uri.EscapeDataString(text)}";
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
                using var resp = await _translateHttp.SendAsync(req);
                if (resp.IsSuccessStatusCode)
                {
                    string json = await resp.Content.ReadAsStringAsync();
                    using var doc = System.Text.Json.JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    if (root.ValueKind == System.Text.Json.JsonValueKind.Array && root.GetArrayLength() > 0)
                    {
                        var first = root[0];
                        string? res = first.ValueKind == System.Text.Json.JsonValueKind.String
                            ? first.GetString()
                            : (first.ValueKind == System.Text.Json.JsonValueKind.Array && first.GetArrayLength() > 0 && first[0].ValueKind == System.Text.Json.JsonValueKind.String
                                ? first[0].GetString()
                                : null);
                        if (!string.IsNullOrWhiteSpace(res)) return res.Trim();
                    }
                }
            }
            catch { }

            // 2) MyMemory Translation API fallback (free, no key needed)
            try
            {
                string mmSl = sl == "auto" ? "en" : sl;
                if (!string.Equals(mmSl, tl, StringComparison.OrdinalIgnoreCase))
                {
                    string url = $"https://api.mymemory.translated.net/get?q={Uri.EscapeDataString(text)}&langpair={Uri.EscapeDataString(mmSl)}|{Uri.EscapeDataString(tl)}";
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
                    using var resp = await _translateHttp.SendAsync(req);
                    if (resp.IsSuccessStatusCode)
                    {
                        string json = await resp.Content.ReadAsStringAsync();
                        using var doc = System.Text.Json.JsonDocument.Parse(json);
                        if (doc.RootElement.TryGetProperty("responseData", out var rd)
                            && rd.TryGetProperty("translatedText", out var tt))
                        {
                            string? res = tt.GetString()?.Trim();
                            if (!string.IsNullOrWhiteSpace(res) && !res.StartsWith("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase))
                                return res;
                        }
                    }
                }
            }
            catch { }

            // 3) Google gtx endpoint fallback
            try
            {
                string url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl={Uri.EscapeDataString(sl)}&tl={Uri.EscapeDataString(tl)}&dt=t&q={Uri.EscapeDataString(text)}";
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
                using var resp = await _translateHttp.SendAsync(req);
                if (resp.IsSuccessStatusCode)
                {
                    string json = await resp.Content.ReadAsStringAsync();
                    using var doc = System.Text.Json.JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    if (root.ValueKind == System.Text.Json.JsonValueKind.Array && root.GetArrayLength() > 0 && root[0].ValueKind == System.Text.Json.JsonValueKind.Array)
                    {
                        var sb = new StringBuilder();
                        foreach (var part in root[0].EnumerateArray())
                        {
                            if (part.ValueKind == System.Text.Json.JsonValueKind.Array && part.GetArrayLength() > 0)
                            {
                                string? seg = part[0].GetString();
                                if (!string.IsNullOrEmpty(seg)) sb.Append(seg);
                            }
                        }
                        string res = sb.ToString().Trim();
                        if (!string.IsNullOrWhiteSpace(res)) return res;
                    }
                }
            }
            catch { }

            return null;
        }

        /// <summary>
        /// Accepts live captions from Whisper, SAPI, or Browser Web Speech (/api/captions).
        /// </summary>
        public void PushExternalCaption(string text, bool isFinal, bool skipOnlineTranslate = false)
        {
            string txt = (text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(txt)) return;

            string target = (TranslateToCode ?? "off").Trim().ToLowerInvariant();
            bool translationActive = !skipOnlineTranslate && target != "off";

            if (translationActive)
            {
                // In translation-only mode (Bilingual unchecked), never show untranslated interim words on PGM
                if (!isFinal)
                {
                    if (BilingualMode) CommitCaptionText(txt, isFinal: false, rawBilingual: false);
                    return;
                }

                string srcLang = LanguageCode;
                bool bilingual = BilingualMode;
                _ = Task.Run(async () =>
                {
                    string? translated = await TranslateOnlineAsync(txt, srcLang, target);
                    string display = string.IsNullOrWhiteSpace(translated)
                        ? txt
                        : (bilingual ? $"{txt}\n{translated}" : translated);
                    CommitCaptionText(display, isFinal: true, rawBilingual: bilingual && !string.IsNullOrWhiteSpace(translated));
                });
                return;
            }

            CommitCaptionText(txt, isFinal, rawBilingual: false);
        }

        private void CommitCaptionText(string txt, bool isFinal, bool rawBilingual)
        {
            lock (_lock)
            {
                _lastSpeechTick = Stopwatch.GetTimestamp();
                if (rawBilingual)
                {
                    _liveHypothesis = "";
                    _committedTail = txt;
                    _transcript.Add((DateTime.UtcNow, txt.Replace("\n", " | ")));
                    CurrentDisplayText = txt;
                }
                else
                {
                    if (isFinal)
                    {
                        _liveHypothesis = "";
                        _committedTail = string.IsNullOrWhiteSpace(_committedTail) ? txt : (_committedTail + " " + txt);
                        if (_committedTail.Length > 150)
                            _committedTail = _committedTail.Substring(_committedTail.Length - 150).TrimStart();
                        _transcript.Add((DateTime.UtcNow, txt));
                    }
                    else
                    {
                        _liveHypothesis = txt;
                    }
                    RebuildDisplayTextLocked();
                }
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
            _whisperActive = false;
            try { _whisperCts?.Cancel(); } catch { }
            _whisperCts = null;
            try { _whisperMic?.StopRecording(); } catch { }
            try { _whisperMic?.Dispose(); } catch { }
            _whisperMic = null;
            // Note: WhisperProcessor and WhisperFactory are disposed safely inside WhisperWorkerLoop's finally block
            lock (_whisperAudioLock) _whisperSamples.Clear();

            try { _sapiPgmStream?.Close(); } catch { }
            try { _sapiPgmStream?.Dispose(); } catch { }
            _sapiPgmStream = null;
            if (_sapiEngine != null)
            {
                try { _sapiEngine.RecognizeAsyncCancel(); } catch { }
                try { _sapiEngine.Dispose(); } catch { }
                _sapiEngine = null;
            }
        }

        public void Dispose() => Stop();
    }

    public sealed class LiveCaptionsEditorWindow : Window
    {
        private readonly MainWindow _main;
        private readonly Button _btnListen;
        private readonly Button _btnOnAir;
        private readonly ComboBox _cmbEngine;
        private readonly ComboBox _cmbSource;
        private readonly ComboBox _cmbLang;
        private readonly ComboBox _cmbTranslate;
        private readonly CheckBox _chkBilingual;
        private readonly TextBlock _txtStatus;
        private readonly TextBox _txtLivePreview;
        private bool _loading = true;

        public LiveCaptionsEditorWindow(MainWindow main)
        {
            _main = main;

            Title = "Live Captions — Offline Whisper & Browser Speech-to-Text (CC)";
            Width = 620;
            Height = 655;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(18, 22, 32));
            Foreground = Brushes.White;

            var root = new StackPanel { Margin = new Thickness(14) };

            // Row 0: Engine + Audio Input + Start/Stop + On Air + Clear
            var topBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8), VerticalAlignment = VerticalAlignment.Center };

            topBar.Children.Add(new TextBlock { Text = "Engine:", Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 4) });
            _cmbEngine = new ComboBox { Width = 122, Height = 28, Margin = new Thickness(0, 0, 8, 4) };
            _cmbEngine.Items.Add("Whisper");
            _cmbEngine.Items.Add("Windows Speech");
            _cmbEngine.SelectedItem = MainWindow.CaptionsEngine.EngineMode;
            if (_cmbEngine.SelectedIndex < 0) _cmbEngine.SelectedIndex = 0;
            topBar.Children.Add(_cmbEngine);

            topBar.Children.Add(new TextBlock { Text = "Input:", Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 4) });
            _cmbSource = new ComboBox { Width = 110, Height = 28, Margin = new Thickness(0, 0, 8, 4) };
            _cmbSource.Items.Add("Microphone");
            _cmbSource.Items.Add("PGM Audio");
            _cmbSource.SelectedItem = MainWindow.CaptionsInputMode;
            if (_cmbSource.SelectedIndex < 0) _cmbSource.SelectedIndex = 0;
            topBar.Children.Add(_cmbSource);

            _btnListen = new Button { Height = 28, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 4), Foreground = Brushes.White, FontWeight = FontWeights.Bold, Cursor = Cursors.Hand };
            _btnListen.Click += (_, __) =>
            {
                if (MainWindow.CaptionsEngine.IsListening)
                    MainWindow.CaptionsEngine.Stop();
                else
                    StartSelectedEngine();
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

            // Row 1: Language + Browser STT button
            var langRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            langRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            langRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            langRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            langRow.Children.Add(new TextBlock { Text = "Language:", Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });

            _cmbLang = new ComboBox { Height = 26, Margin = new Thickness(0, 0, 8, 0) };
            foreach (var l in LiveCaptionsEngine.SupportedLanguages) _cmbLang.Items.Add(l);
            var matched = Array.Find(LiveCaptionsEngine.SupportedLanguages,
                l => string.Equals(l.Code, MainWindow.CaptionsLanguageCulture, StringComparison.OrdinalIgnoreCase)
                  || string.Equals(l.Bcp47, MainWindow.CaptionsLanguageCulture, StringComparison.OrdinalIgnoreCase));
            _cmbLang.SelectedItem = matched ?? LiveCaptionsEngine.SupportedLanguages[0];
            Grid.SetColumn(_cmbLang, 1);
            langRow.Children.Add(_cmbLang);

            var btnBrowserStt = new Button
            {
                Content = "🌐 Browser STT (Chrome/Edge)",
                Height = 26,
                Padding = new Thickness(9, 0, 9, 0),
                Background = new SolidColorBrush(Color.FromRgb(14, 116, 144)),
                Foreground = Brushes.White,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand,
                ToolTip = "Opens Chrome/Edge Web Speech page (fast Marathi/Hindi/Indian mic captions) streaming straight to PGM"
            };
            btnBrowserStt.Click += (_, __) =>
            {
                string bcp = (_cmbLang.SelectedItem as CaptionLanguageOption)?.Bcp47 ?? "mr-IN";
                _main.OpenBrowserCaptionsPage(bcp);
            };
            Grid.SetColumn(btnBrowserStt, 2);
            langRow.Children.Add(btnBrowserStt);
            root.Children.Add(langRow);

            // Row 1b: Live Translation selector + Bilingual toggle
            var transRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            transRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            transRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            transRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            transRow.Children.Add(new TextBlock { Text = "Translate To:", Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });

            _cmbTranslate = new ComboBox { Height = 26, Margin = new Thickness(0, 0, 10, 0), ToolTip = "Translate captions live into another language (Whisper->English works offline; other pairs translate online)." };
            foreach (var t in LiveCaptionsEngine.TranslateTargets) _cmbTranslate.Items.Add(t);
            var matchedTrans = Array.Find(LiveCaptionsEngine.TranslateTargets, t => string.Equals(t.Code, MainWindow.CaptionsTranslateTo, StringComparison.OrdinalIgnoreCase));
            _cmbTranslate.SelectedItem = matchedTrans ?? LiveCaptionsEngine.TranslateTargets[0];
            Grid.SetColumn(_cmbTranslate, 1);
            transRow.Children.Add(_cmbTranslate);

            _chkBilingual = new CheckBox
            {
                Content = "Bilingual (Orig + Trans)",
                IsChecked = MainWindow.CaptionsBilingual,
                Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253)),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Show Original on Line 1 and Translation on Line 2"
            };
            Grid.SetColumn(_chkBilingual, 2);
            transRow.Children.Add(_chkBilingual);
            root.Children.Add(transRow);

            void RestartIfListening()
            {
                if (_loading) return;
                MainWindow.CaptionsInputMode = _cmbSource.SelectedItem?.ToString() ?? "Microphone";
                if (_cmbLang.SelectedItem is CaptionLanguageOption opt)
                    MainWindow.CaptionsLanguageCulture = opt.Code;
                if (_cmbTranslate.SelectedItem is CaptionLanguageOption topt)
                {
                    MainWindow.CaptionsTranslateTo = topt.Code;
                    MainWindow.CaptionsEngine.TranslateToCode = topt.Code;
                }
                MainWindow.CaptionsBilingual = _chkBilingual.IsChecked == true;
                MainWindow.CaptionsEngine.BilingualMode = MainWindow.CaptionsBilingual;
                MainWindow.CaptionsEngine.ClearNow();
                _main.SaveCurrentSettings();
                if (MainWindow.CaptionsEngine.IsListening)
                    StartSelectedEngine();
            }
            _cmbEngine.SelectionChanged += (_, __) => RestartIfListening();
            _cmbSource.SelectionChanged += (_, __) => RestartIfListening();
            _cmbLang.SelectionChanged += (_, __) => RestartIfListening();
            _cmbTranslate.SelectionChanged += (_, __) => RestartIfListening();
            _chkBilingual.Checked += (_, __) => RestartIfListening();
            _chkBilingual.Unchecked += (_, __) => RestartIfListening();

            string? foundModel = LiveCaptionsEngine.FindWhisperModelPath();
            _txtStatus = new TextBlock
            {
                Text = MainWindow.CaptionsEngine.IsListening
                    ? $"Listening ({MainWindow.CaptionsEngine.EngineMode} • {MainWindow.CaptionsEngine.InputMode} • {MainWindow.CaptionsEngine.LanguageCode.ToUpperInvariant()})"
                    : (foundModel != null
                        ? $"Ready — Whisper model loaded: {Path.GetFileName(foundModel)} (offline Marathi/Hindi/English)."
                        : "Whisper model missing in bin\\whisper\\ — click Download Small Model or use Browser STT."),
                Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253)),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 0, 8),
                TextWrapping = TextWrapping.Wrap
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
                FontFamily = new System.Windows.Media.FontFamily("Nirmala UI, Segoe UI"),
                Background = new SolidColorBrush(Color.FromRgb(10, 14, 22)),
                Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 0, 10)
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

            var bot = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            bot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var btnExport = new Button { Content = "💾 Export (.txt)", Height = 30, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 0), Background = new SolidColorBrush(Color.FromRgb(30, 64, 175)), Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand };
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

            var btnSmallModel = new Button
            {
                Content = "⬇ Download Whisper Small (Better Marathi/Hindi, 466 MB)",
                Height = 30,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 6, 0),
                Background = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                Foreground = Brushes.White,
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Left,
                Cursor = Cursors.Hand
            };
            btnSmallModel.Click += async (_, __) =>
            {
                btnSmallModel.IsEnabled = false;
                _txtStatus.Text = "Downloading ggml-small.bin (~466 MB)... please wait...";
                try
                {
                    string dir = LiveCaptionsEngine.GetWhisperFolder();
                    Directory.CreateDirectory(dir);
                    string dst = Path.Combine(dir, "ggml-small.bin");
                    using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
                    using var resp = await http.GetAsync("https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small.bin", HttpCompletionOption.ResponseHeadersRead);
                    resp.EnsureSuccessStatusCode();
                    await using var src = await resp.Content.ReadAsStreamAsync();
                    await using var fs = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None);
                    await src.CopyToAsync(fs);
                    _txtStatus.Text = "Downloaded ggml-small.bin! Restart STT to use higher-accuracy model.";
                }
                catch (Exception ex)
                {
                    _txtStatus.Text = "Download failed: " + ex.Message;
                }
                finally
                {
                    btnSmallModel.IsEnabled = true;
                }
            };
            Grid.SetColumn(btnSmallModel, 1);
            bot.Children.Add(btnSmallModel);

            var btnClose = new Button { Content = "Close", Width = 80, Height = 30, Background = new SolidColorBrush(Color.FromRgb(51, 65, 85)), Foreground = Brushes.White, Cursor = Cursors.Hand };
            btnClose.Click += (_, __) => Close();
            Grid.SetColumn(btnClose, 2);
            bot.Children.Add(btnClose);
            root.Children.Add(bot);

            Content = root;
            _loading = false;
            RefreshButtons();
        }

        private void StartSelectedEngine()
        {
            string eng = _cmbEngine.SelectedItem?.ToString() ?? "Whisper";
            string inp = _cmbSource.SelectedItem?.ToString() ?? "Microphone";
            string lang = (_cmbLang.SelectedItem as CaptionLanguageOption)?.Code ?? "mr";
            string trans = (_cmbTranslate.SelectedItem as CaptionLanguageOption)?.Code ?? "off";
            bool bilingual = _chkBilingual.IsChecked == true;
            MainWindow.CaptionsInputMode = inp;
            MainWindow.CaptionsLanguageCulture = lang;
            MainWindow.CaptionsTranslateTo = trans;
            MainWindow.CaptionsBilingual = bilingual;
            MainWindow.CaptionsEngine.TranslateToCode = trans;
            MainWindow.CaptionsEngine.BilingualMode = bilingual;
            _main.SaveCurrentSettings();
            if (MainWindow.CaptionsEngine.Start(eng, inp, lang))
                _main.SetCaptionsOverlayActiveState(true);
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
