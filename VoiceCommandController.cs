using System;
using System.Collections.Generic;
using System.Globalization;
using System.Speech.Recognition;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Offline Windows Speech Recognition controller for direct switcher voice commands
    /// (e.g. "take 1", "take 2", "cut 3", "take media", "fade to black").
    /// </summary>
    public sealed class VoiceCommandController : IDisposable
    {
        private SpeechRecognitionEngine? _engine;
        private readonly object _lock = new object();
        private bool _disposed = false;

        public bool IsListening { get; private set; }
        public float MinConfidence { get; set; } = 0.45f;
        public string LastError { get; private set; } = "";

        public event Action<string, string, float>? CommandRecognized;
        public event Action<string>? LogMessage;

        private static readonly (string Word, string Value)[] NumberChoices =
        {
            ("1", "1"), ("one", "1"),
            ("2", "2"), ("two", "2"),
            ("3", "3"), ("three", "3"),
            ("4", "4"), ("four", "4"),
            ("5", "5"), ("five", "5"),
            ("6", "6"), ("six", "6"),
            ("7", "7"), ("seven", "7"),
            ("8", "8"), ("eight", "8"),
            ("9", "9"), ("nine", "9"),
            ("10", "10"), ("ten", "10"),
            ("11", "11"), ("eleven", "11"),
            ("12", "12"), ("twelve", "12"),
            ("13", "13"), ("thirteen", "13"),
            ("14", "14"), ("fourteen", "14"),
            ("15", "15"), ("fifteen", "15"),
            ("16", "16"), ("sixteen", "16"),
            ("17", "17"), ("seventeen", "17"),
            ("18", "18"), ("eighteen", "18"),
            ("19", "19"), ("nineteen", "19"),
            ("20", "20"), ("twenty", "20")
        };

        private static readonly (string Phrase, string ActionKey)[] NamedSourceChoices =
        {
            ("media", "source:media"),
            ("screen", "source:screen"),
            ("desktop", "source:screen"),
            ("webcam", "source:webcam"),
            ("color bars", "source:colorbars"),
            ("bars", "source:colorbars"),
            ("matte", "source:matte"),
            ("youtube", "source:youtube"),
            ("ndi", "source:ndi"),
            ("srt", "source:srt"),
            ("spout", "source:spout2"),
            ("spout two", "source:spout2"),
            ("omt", "source:omt"),
            ("html", "source:html"),
            ("web", "source:html"),
            ("composite", "source:composite"),
            ("multibox", "source:composite")
        };

        public bool Start()
        {
            lock (_lock)
            {
                if (_disposed) return false;
                if (IsListening) return true;

                LastError = "";
                try
                {
                    var engine = CreateEngine();
                    engine.LoadGrammar(BuildCommandGrammar(engine.RecognizerInfo.Culture));
                    engine.EndSilenceTimeout = TimeSpan.FromMilliseconds(150);
                    engine.EndSilenceTimeoutAmbiguous = TimeSpan.FromMilliseconds(250);
                    engine.SetInputToDefaultAudioDevice();
                    engine.SpeechRecognized += Engine_SpeechRecognized;
                    engine.SpeechRecognitionRejected += Engine_SpeechRecognitionRejected;
                    engine.RecognizeAsync(RecognizeMode.Multiple);

                    _engine = engine;
                    IsListening = true;
                    LogMessage?.Invoke($"Voice commands started ({engine.RecognizerInfo.Culture.Name}).");
                    return true;
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    LogMessage?.Invoke($"Voice commands failed to start: {ex.Message}");
                    StopInternal();
                    return false;
                }
            }
        }

        public void Stop()
        {
            lock (_lock)
            {
                if (!IsListening && _engine == null) return;
                StopInternal();
                LogMessage?.Invoke("Voice commands stopped.");
            }
        }

        private void StopInternal()
        {
            IsListening = false;
            if (_engine != null)
            {
                try { _engine.SpeechRecognized -= Engine_SpeechRecognized; } catch { }
                try { _engine.SpeechRecognitionRejected -= Engine_SpeechRecognitionRejected; } catch { }
                try { _engine.RecognizeAsyncCancel(); } catch { }
                try { _engine.Dispose(); } catch { }
                _engine = null;
            }
        }

        private static SpeechRecognitionEngine CreateEngine()
        {
            foreach (var info in SpeechRecognitionEngine.InstalledRecognizers())
            {
                if (info.Culture.TwoLetterISOLanguageName.Equals("en", StringComparison.OrdinalIgnoreCase))
                    return new SpeechRecognitionEngine(info);
            }

            var all = SpeechRecognitionEngine.InstalledRecognizers();
            if (all.Count > 0)
                return new SpeechRecognitionEngine(all[0]);

            throw new InvalidOperationException("No Windows Speech Recognition engine is installed.");
        }

        private static Grammar BuildCommandGrammar(CultureInfo culture)
        {
            var topChoices = new Choices();

            // Numbered commands with explicit verb/transition:
            // "take 2", "cut 2", "mix 2", "dissolve 2", "fade 2", "wipe 2", "stinger 2", "input 2", "camera 2"
            var verbChoices = new Choices(
                new SemanticResultValue("take", "take"),
                new SemanticResultValue("input", "take"),
                new SemanticResultValue("camera", "take"),
                new SemanticResultValue("cut", "cut"),
                new SemanticResultValue("mix", "mix"),
                new SemanticResultValue("dissolve", "mix"),
                new SemanticResultValue("fade", "mix"),
                new SemanticResultValue("wipe", "wipe"),
                new SemanticResultValue("stinger", "stinger")
            );
            var numbers = new Choices();
            foreach (var (word, val) in NumberChoices)
            {
                numbers.Add(new SemanticResultValue(word, val));
            }
            var numberedBuilder = new GrammarBuilder { Culture = culture };
            numberedBuilder.Append(new SemanticResultKey("verb", verbChoices));
            numberedBuilder.Append(new SemanticResultKey("num", numbers));
            topChoices.Add(numberedBuilder);

            // Named source commands: "take media", "cut screen", "mix media", "wipe screen", "stinger camera", etc.
            var namedSources = new Choices();
            foreach (var (phrase, key) in NamedSourceChoices)
            {
                namedSources.Add(new SemanticResultValue(phrase, key));
            }
            var namedBuilder = new GrammarBuilder { Culture = culture };
            namedBuilder.Append(new SemanticResultKey("verb", new Choices(
                new SemanticResultValue("take", "take"),
                new SemanticResultValue("cut", "cut"),
                new SemanticResultValue("mix", "mix"),
                new SemanticResultValue("dissolve", "mix"),
                new SemanticResultValue("fade", "mix"),
                new SemanticResultValue("wipe", "wipe"),
                new SemanticResultValue("stinger", "stinger")
            )));
            namedBuilder.Append(new SemanticResultKey("cmd", namedSources));
            topChoices.Add(namedBuilder);

            // Direct action commands
            var actions = new Choices(
                new SemanticResultValue("auto", "action:auto"),
                new SemanticResultValue("take preview", "action:pvw_take"),
                new SemanticResultValue("fade to black", "action:ftb"),
                new SemanticResultValue("start recording", "action:rec_start"),
                new SemanticResultValue("stop recording", "action:rec_stop")
            );
            var actionBuilder = new GrammarBuilder { Culture = culture };
            actionBuilder.Append(new SemanticResultKey("cmd", actions));
            topChoices.Add(actionBuilder);

            var root = new GrammarBuilder(topChoices) { Culture = culture };
            return new Grammar(root) { Name = "DecklinkSwitcherVoiceCommands" };
        }

        private void Engine_SpeechRecognized(object? sender, SpeechRecognizedEventArgs e)
        {
            if (e.Result == null) return;
            float confidence = e.Result.Confidence;
            string text = e.Result.Text ?? "";

            if (confidence < MinConfidence)
            {
                LogMessage?.Invoke($"Voice ignored (low confidence {confidence:P0}): \"{text}\"");
                return;
            }

            if (e.Result.Semantics == null) return;

            string? actionKey = null;
            if (e.Result.Semantics.ContainsKey("verb") && e.Result.Semantics.ContainsKey("num"))
            {
                string verb = e.Result.Semantics["verb"].Value?.ToString() ?? "take";
                string num = e.Result.Semantics["num"].Value?.ToString() ?? "";
                if (!string.IsNullOrEmpty(num))
                    actionKey = $"{verb}:{num}";
            }
            else if (e.Result.Semantics.ContainsKey("verb") && e.Result.Semantics.ContainsKey("cmd"))
            {
                string verb = e.Result.Semantics["verb"].Value?.ToString() ?? "take";
                string cmd = e.Result.Semantics["cmd"].Value?.ToString() ?? "";
                if (!string.IsNullOrEmpty(cmd))
                    actionKey = verb == "take" ? cmd : $"{verb}|{cmd}";
            }
            else if (e.Result.Semantics.ContainsKey("cmd"))
            {
                actionKey = e.Result.Semantics["cmd"].Value?.ToString();
            }

            if (!string.IsNullOrEmpty(actionKey))
            {
                LogMessage?.Invoke($"Voice command: \"{text}\" ({confidence:P0})");
                CommandRecognized?.Invoke(actionKey, text, confidence);
            }
        }

        private void Engine_SpeechRecognitionRejected(object? sender, SpeechRecognitionRejectedEventArgs e)
        {
            // Ignore rejected background speech silently to avoid log spam.
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                StopInternal();
            }
        }
    }
}

