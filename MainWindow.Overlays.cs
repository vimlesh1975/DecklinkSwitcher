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
        private void BtnSelectLogo_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select PGM Logo Image or Video",
                Filter = "Logo Image / Video (*.png;*.webp;*.bmp;*.jpg;*.jpeg;*.gif;*.mp4;*.mov;*.webm;*.mkv;*.avi)|*.png;*.webp;*.bmp;*.jpg;*.jpeg;*.gif;*.mp4;*.mov;*.webm;*.mkv;*.avi|Image Files (*.png;*.webp;*.bmp;*.jpg;*.jpeg;*.gif)|*.png;*.webp;*.bmp;*.jpg;*.jpeg;*.gif|Video Files (*.mp4;*.mov;*.webm;*.mkv;*.avi)|*.mp4;*.mov;*.webm;*.mkv;*.avi|All Files (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true)
            {
                if (LoadLogoFromFile(dlg.FileName))
                {
                    SetLogoOverlayActiveState(true);
                    SaveCurrentSettings();
                }
            }
        }

        private void BtnSelectLogoSeq_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "Select PNG / Image Sequence Folder"
            };
            if (!string.IsNullOrWhiteSpace(_logoFilePath))
            {
                string? initialDir = Directory.Exists(_logoFilePath) ? _logoFilePath : Path.GetDirectoryName(_logoFilePath);
                if (!string.IsNullOrWhiteSpace(initialDir) && Directory.Exists(initialDir))
                    dlg.InitialDirectory = initialDir;
            }
            if (dlg.ShowDialog() == true)
            {
                if (LoadLogoFromFile(dlg.FolderName))
                {
                    SetLogoOverlayActiveState(true);
                    SaveCurrentSettings();
                }
            }
        }

        private void CmbLogoSeqFps_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingLogoUi || !IsLoaded) return;
            if (CmbLogoSeqFps?.SelectedItem is ComboBoxItem item &&
                int.TryParse(item.Content?.ToString(), out int fps))
            {
                LogoSequenceFps = Math.Clamp(fps, 1, 120);
                LogoSequenceStartMs = Environment.TickCount64;
                UpdateLogoPreviewElement();
                SaveCurrentSettings();
            }
        }

        internal static double EvaluateEasing(double t, string? easing)
        {
            t = Math.Clamp(t, 0.0, 1.0);
            return (easing ?? "EaseOutCubic") switch
            {
                "Linear" => t,
                "EaseInCubic" => t * t * t,
                "EaseInOutCubic" => t < 0.5 ? 4.0 * t * t * t : 1.0 - Math.Pow(-2.0 * t + 2.0, 3.0) / 2.0,
                "EaseOutBack" => 1.0 + 2.70158 * Math.Pow(t - 1.0, 3.0) + 1.70158 * Math.Pow(t - 1.0, 2.0),
                "EaseOutBounce" => EvaluateBounceOut(t),
                _ => 1.0 - Math.Pow(1.0 - t, 3.0)
            };
        }

        private static double EvaluateBounceOut(double t)
        {
            const double n1 = 7.5625, d1 = 2.75;
            if (t < 1.0 / d1) return n1 * t * t;
            if (t < 2.0 / d1) { t -= 1.5 / d1; return n1 * t * t + 0.75; }
            if (t < 2.5 / d1) { t -= 2.25 / d1; return n1 * t * t + 0.9375; }
            t -= 2.625 / d1;
            return n1 * t * t + 0.984375;
        }

        // ==================== LOCAL CG DESIGNER OVERLAY (MULTI-PAGE + PER-ELEMENT ANIM) ====================
        internal sealed class LocalCgElementLayer
        {
            public string ElementId = "";
            public int OriginX;
            public int OriginY;
            public int Width;
            public int Height;
            public volatile PreparedLogoOverlay[] SlideOverlays = Array.Empty<PreparedLogoOverlay>();
            public volatile System.Windows.Media.Imaging.BitmapSource[] SlidePreviews = Array.Empty<System.Windows.Media.Imaging.BitmapSource>();
            public volatile int[]? GifFrameDelaysMs;
            public volatile int GifTotalDurationMs;
            public string AnimationType = "Page";
            public string AnimationOutType = "Same";
            public string EasingType = "EaseOutCubic";
            public int AnimationDurationMs = 450;
            public int AnimationDelayMs = 0;
            public double LoopIntervalSec = 0;
            public int StepIndex = -1; // -1 = Shared (all steps), 0..N-1 = specific step in MultiPage
            public string LastRenderSignature = "";
            public CgKeyframe[]? Keyframes;
            public double BaseX;
            public double BaseY;
            public double BaseW = 100.0;
            public double BaseH = 100.0;
            public double BaseRotationDeg = 0.0;
            public double BaseOpacity = 1.0;

            public bool IsAnimatingIn(LocalCgLiveLayer parent) =>
                parent.TargetOn && !(parent.IsMultiPage && StepIndex >= 0 && StepIndex != parent.ActiveStepIndex);

            public string GetEffectiveAnim(bool targetOn)
            {
                if (!targetOn && !string.IsNullOrWhiteSpace(AnimationOutType) && !string.Equals(AnimationOutType, "Same", StringComparison.OrdinalIgnoreCase))
                    return AnimationOutType;
                return AnimationType ?? "None";
            }

            private int ResolveGifFrameIndex(long nowTicks)
            {
                var delays = GifFrameDelaysMs;
                int total = GifTotalDurationMs;
                if (delays == null || delays.Length <= 1 || total <= 0) return 0;
                long ms = (long)((nowTicks * 1000.0 / Stopwatch.Frequency) % total);
                if (ms < 0) ms += total;
                int acc = 0;
                for (int i = 0; i < delays.Length; i++)
                {
                    acc += delays[i];
                    if (ms < acc) return i;
                }
                return delays.Length - 1;
            }

            public (double Progress, int SlideIndex) Evaluate(LocalCgLiveLayer parent, long nowTicks)
            {
                int slideCount = Math.Max(1, SlideOverlays.Length);
                bool isGif = GifFrameDelaysMs != null && GifFrameDelaysMs.Length > 1 && GifTotalDurationMs > 0;
                int gifIdx = isGif ? ResolveGifFrameIndex(nowTicks) : 0;
                bool targetOn = parent.TargetOn;
                string anim = GetEffectiveAnim(targetOn);
                int durMs = Math.Clamp(AnimationDurationMs, 150, 2000);
                double durSec = durMs / 1000.0;
                double delaySec = Math.Clamp(AnimationDelayMs, 0, 5000) / 1000.0;
                long start = Interlocked.Read(ref parent.AnimStartTicks);

                // Multi-Page step routing: Shared elements (StepIndex < 0) stay solid across step switches;
                // active step elements animate IN on step change; previous step elements animate OUT cleanly.
                if (parent.IsMultiPage && StepIndex >= 0)
                {
                    int activeStep = parent.ActiveStepIndex;
                    int prevStep = parent.PrevStepIndex;
                    if (!targetOn)
                    {
                        if (StepIndex != activeStep) return (0.0, gifIdx);
                    }
                    else if (StepIndex != activeStep)
                    {
                        if (StepIndex == prevStep && prevStep != activeStep)
                        {
                            long stepStart = Interlocked.Read(ref parent.StepChangeTicks);
                            string outAnim = GetEffectiveAnim(false);
                            if (stepStart == 0 || string.Equals(outAnim, "None", StringComparison.OrdinalIgnoreCase))
                                return (0.0, gifIdx);
                            double outElapsedMs = (nowTicks - stepStart) * 1000.0 / Stopwatch.Frequency;
                            double outT = Math.Clamp(outElapsedMs / durMs, 0.0, 1.0);
                            double outEased = EvaluateEasing(outT, EasingType);
                            return (Math.Clamp(1.0 - outEased, 0.0, 1.0), gifIdx);
                        }
                        return (0.0, gifIdx);
                    }
                    else
                    {
                        long stepStart = Interlocked.Read(ref parent.StepChangeTicks);
                        if (stepStart > start)
                        {
                            double stepElapsedSec = (nowTicks - stepStart) / (double)Stopwatch.Frequency;
                            double stepDelayed = stepElapsedSec - delaySec;
                            if (stepDelayed <= 0.0) return (0.0, gifIdx);
                            if (string.Equals(anim, "None", StringComparison.OrdinalIgnoreCase)) return (1.0, gifIdx);
                            double stepT = Math.Clamp(stepDelayed / durSec, 0.0, 1.0);
                            return (Math.Clamp(EvaluateEasing(stepT, EasingType), 0.0, 1.0), gifIdx);
                        }
                    }
                }

                if (!targetOn)
                {
                    if (string.Equals(anim, "None", StringComparison.OrdinalIgnoreCase) || start == 0)
                        return (0.0, gifIdx);
                    double elapsedMs = (nowTicks - start) * 1000.0 / Stopwatch.Frequency;
                    double t = Math.Clamp(elapsedMs / durMs, 0.0, 1.0);
                    double eased = EvaluateEasing(t, EasingType);
                    double p = Math.Clamp(parent.AnimFromProgress * (1.0 - eased), 0.0, 1.0);
                    return (p, gifIdx);
                }

                if (start == 0)
                    return (1.0, gifIdx);

                double elapsedSec = (nowTicks - start) / (double)Stopwatch.Frequency;
                double delayedSec = elapsedSec - delaySec;
                if (delayedSec <= 0.0)
                    return (0.0, gifIdx);

                bool hasLoop = LoopIntervalSec >= 1.0;

                if (!hasLoop)
                {
                    if (string.Equals(anim, "None", StringComparison.OrdinalIgnoreCase))
                        return (1.0, gifIdx);
                    double t = Math.Clamp(delayedSec / durSec, 0.0, 1.0);
                    double eased = EvaluateEasing(t, EasingType);
                    return (Math.Clamp(parent.AnimFromProgress + (1.0 - parent.AnimFromProgress) * eased, 0.0, 1.0), gifIdx);
                }

                double effectiveDur = Math.Clamp(durSec, 0.15, Math.Min(2.0, LoopIntervalSec * 0.4));
                if (delayedSec < effectiveDur)
                {
                    if (string.Equals(anim, "None", StringComparison.OrdinalIgnoreCase))
                        return (1.0, gifIdx);
                    double t = Math.Clamp(delayedSec / effectiveDur, 0.0, 1.0);
                    double eased = EvaluateEasing(t, EasingType);
                    return (Math.Clamp(parent.AnimFromProgress + (1.0 - parent.AnimFromProgress) * eased, 0.0, 1.0), gifIdx);
                }

                double tAfterIn = delayedSec - effectiveDur;
                double cycleSec = Math.Max(1.0, LoopIntervalSec);
                int cycleNum = (int)Math.Floor(tAfterIn / cycleSec);
                double inCycle = tAfterIn - cycleNum * cycleSec;
                int slideIdx = isGif ? gifIdx : (cycleNum % slideCount);

                if (cycleNum > 0 && inCycle < effectiveDur)
                {
                    double t = Math.Clamp(inCycle / effectiveDur, 0.0, 1.0);
                    double eased = EvaluateEasing(t, EasingType);
                    return (Math.Clamp(eased, 0.0, 1.0), slideIdx);
                }

                double outStart = cycleSec - effectiveDur;
                if (inCycle >= outStart)
                {
                    double t = Math.Clamp((inCycle - outStart) / effectiveDur, 0.0, 1.0);
                    double eased = EvaluateEasing(t, EasingType);
                    return (Math.Clamp(1.0 - eased, 0.0, 1.0), slideIdx);
                }

                return (1.0, slideIdx);
            }
        }

        internal sealed class LocalCgLiveLayer
        {
            public string PageId = "";
            public string PageName = "";
            public volatile PreparedLogoOverlay? Overlay;
            public System.Windows.Media.Imaging.BitmapSource? PreviewSource;
            public volatile PreparedLogoOverlay? RollerStaticBackOverlay;
            public volatile PreparedLogoOverlay? RollerStaticFrontOverlay;
            public System.Windows.Media.Imaging.BitmapSource? RollerStaticBackPreview;
            public System.Windows.Media.Imaging.BitmapSource? RollerStaticFrontPreview;
            public volatile LocalCgElementLayer[]? Elements; // non-null when page uses per-element animation or loop
            public volatile bool HasAnyLoop;
            public volatile bool HasTimeline;
            public int TimelineDurationMs = 5000;
            public int TimelineHoldMs = 0;
            public int TimelineLoopStartMs = 0;
            public volatile bool TimelineLoop;
            public volatile bool TimelineMotionBlur = true;
            public double TimelineLastInMs;
            public volatile bool IsRoller;
            public volatile bool IsCrawl;
            public volatile bool IsMultiPage;
            public volatile int ActiveStepIndex;
            public volatile int PrevStepIndex = -1;
            public long StepChangeTicks;
            public double RollerSpeedPxPerSec = 90.0;
            public volatile bool RollerLoop;
            public volatile bool RollerPaused;
            public long RollerPausedAtTicks;
            public long RollerAccumulatedPausedTicks;
            public int RollerLastOffsetY = 1080;
            public int CrawlLastOffsetX = 1920;
            public volatile bool TargetOn;
            public volatile string AnimationType = "SlideLeft";
            public volatile string AnimationOutType = "Same";
            public volatile string EasingType = "EaseOutCubic";
            public volatile int AnimationDurationMs = 450;
            public long AnimStartTicks;

            public string GetEffectiveAnim(bool targetOn)
            {
                if (!targetOn && !string.IsNullOrWhiteSpace(AnimationOutType) && !string.Equals(AnimationOutType, "Same", StringComparison.OrdinalIgnoreCase))
                    return AnimationOutType;
                return AnimationType ?? "None";
            }
            public double AnimFromProgress;
            public bool HasLiveClock;

            public (int OffsetY, double OpacityScale, double StaticOpacityScale, bool Visible) EvaluateRoller(long nowTicks)
            {
                var cg = Overlay;
                bool hasStatic = RollerStaticBackOverlay != null || RollerStaticFrontOverlay != null;
                if (cg == null && !hasStatic) return (1080, 0.0, 0.0, false);

                long start = Interlocked.Read(ref AnimStartTicks);
                if (!TargetOn)
                {
                    if (start == 0) return (RollerLastOffsetY, 0.0, 0.0, false);
                    double offElapsedMs = (nowTicks - start) * 1000.0 / Stopwatch.Frequency;
                    double t = Math.Clamp(offElapsedMs / 350.0, 0.0, 1.0);
                    double fade = 1.0 - (1.0 - Math.Pow(1.0 - t, 3.0));
                    return (RollerLastOffsetY, fade, fade, fade > 0.001);
                }

                double staticFadeIn = start == 0 ? 1.0 : Math.Clamp(((nowTicks - start) * 1000.0 / Stopwatch.Frequency) / 350.0, 0.0, 1.0);
                double staticOp = 1.0 - Math.Pow(1.0 - staticFadeIn, 3.0);

                if (cg == null || cg.Height <= 0)
                    return (1080, 0.0, staticOp, hasStatic);

                double speed = Math.Clamp(RollerSpeedPxPerSec > 0 ? RollerSpeedPxPerSec : 90.0, 20.0, 400.0);
                long effectiveNow = RollerPaused ? Interlocked.Read(ref RollerPausedAtTicks) : nowTicks;
                long pausedAccum = Interlocked.Read(ref RollerAccumulatedPausedTicks);
                double elapsedSec = start == 0 ? 0.0 : Math.Max(0.0, (effectiveNow - start - pausedAccum) / (double)Stopwatch.Frequency);
                double travel = 1080.0 + cg.Height;
                double dist = elapsedSec * speed;
                if (dist >= travel)
                {
                    if (RollerLoop)
                        dist %= travel;
                    else
                        return (-cg.Height, 0.0, staticOp, hasStatic);
                }
                int oy = (int)Math.Round(1080.0 - dist);
                RollerLastOffsetY = oy;
                return (oy, 1.0, staticOp, true);
            }

            public (int OffsetX, double OpacityScale, double StaticOpacityScale, bool Visible) EvaluateCrawl(long nowTicks)
            {
                var cg = Overlay;
                bool hasStatic = RollerStaticBackOverlay != null || RollerStaticFrontOverlay != null;
                if (cg == null && !hasStatic) return (1920, 0.0, 0.0, false);

                long start = Interlocked.Read(ref AnimStartTicks);
                if (!TargetOn)
                {
                    if (start == 0) return (CrawlLastOffsetX, 0.0, 0.0, false);
                    double offElapsedMs = (nowTicks - start) * 1000.0 / Stopwatch.Frequency;
                    double t = Math.Clamp(offElapsedMs / 350.0, 0.0, 1.0);
                    double fade = 1.0 - (1.0 - Math.Pow(1.0 - t, 3.0));
                    return (CrawlLastOffsetX, fade, fade, fade > 0.001);
                }

                double staticFadeIn = start == 0 ? 1.0 : Math.Clamp(((nowTicks - start) * 1000.0 / Stopwatch.Frequency) / 350.0, 0.0, 1.0);
                double staticOp = 1.0 - Math.Pow(1.0 - staticFadeIn, 3.0);

                if (cg == null || cg.Width <= 0)
                    return (1920, 0.0, staticOp, hasStatic);

                double speed = Math.Clamp(RollerSpeedPxPerSec > 0 ? RollerSpeedPxPerSec : 120.0, 20.0, 400.0);
                long effectiveNow = RollerPaused ? Interlocked.Read(ref RollerPausedAtTicks) : nowTicks;
                long pausedAccum = Interlocked.Read(ref RollerAccumulatedPausedTicks);
                double elapsedSec = start == 0 ? 0.0 : Math.Max(0.0, (effectiveNow - start - pausedAccum) / (double)Stopwatch.Frequency);
                double travel = 1920.0 + cg.Width;
                double dist = elapsedSec * speed;
                if (dist >= travel)
                {
                    if (RollerLoop)
                        dist %= travel;
                    else
                        return (-cg.Width, 0.0, staticOp, hasStatic);
                }
                int ox = (int)Math.Round(1920.0 - dist);
                CrawlLastOffsetX = ox;
                return (ox, 1.0, staticOp, true);
            }

            public double GetProgress() => GetProgress(Stopwatch.GetTimestamp());

            public double GetProgress(long nowTicks)
            {
                bool targetOn = TargetOn;
                string anim = GetEffectiveAnim(targetOn);
                int durMs = Math.Clamp(AnimationDurationMs, 150, 2000);
                if (string.Equals(anim, "None", StringComparison.OrdinalIgnoreCase))
                    return targetOn ? 1.0 : 0.0;

                long start = Interlocked.Read(ref AnimStartTicks);
                if (start == 0) return targetOn ? 1.0 : 0.0;

                double elapsedMs = Math.Max(0.0, (nowTicks - start) * 1000.0 / Stopwatch.Frequency);
                double t = Math.Clamp(elapsedMs / durMs, 0.0, 1.0);
                double from = AnimFromProgress;
                double target = targetOn ? 1.0 : 0.0;
                double eased = EvaluateEasing(t, EasingType);
                return Math.Clamp(from + (target - from) * eased, 0.0, 1.0);
            }

            public bool IsVisibleOrAnimating(long nowTicks)
            {
                if (IsRoller)
                    return (Overlay != null || RollerStaticBackOverlay != null || RollerStaticFrontOverlay != null) && (TargetOn || EvaluateRoller(nowTicks).Visible);
                if (IsCrawl)
                    return (Overlay != null || RollerStaticBackOverlay != null || RollerStaticFrontOverlay != null) && (TargetOn || EvaluateCrawl(nowTicks).Visible);
                if (HasTimeline)
                {
                    if (Elements == null || Elements.Length == 0) return false;
                    if (TargetOn) return true;
                    var (_, fadeMul, vis) = LocalCgTimeline.EvaluateOnAirTime(
                        false, Interlocked.Read(ref AnimStartTicks), nowTicks,
                        TimelineDurationMs, TimelineHoldMs, TimelineLoop, TimelineLastInMs, TimelineLoopStartMs);
                    return vis && fadeMul > 0.001;
                }
                if (TargetOn) return Overlay != null || (Elements != null && Elements.Length > 0);
                var els = Elements;
                if (els != null && els.Length > 0)
                {
                    for (int i = 0; i < els.Length; i++)
                        if (els[i].Evaluate(this, nowTicks).Progress > 0.001) return true;
                    return false;
                }
                return Overlay != null && GetProgress() > 0.001;
            }
        }

        public static volatile bool IsLocalCgOverlayEnabled = false;
        public static double LocalCgOpacityPercent = 100.0;
        internal static volatile LocalCgLiveLayer[] ActiveLocalCgLayers = Array.Empty<LocalCgLiveLayer>();
        internal static volatile string LocalCgAnimationType = "SlideLeft";
        internal static volatile int LocalCgAnimationDurationMs = 450;
        private readonly Dictionary<string, LocalCgLiveLayer> _localCgLayersById = new();
        private readonly List<string> _localCgLayerOrder = new();
        private readonly Dictionary<string, System.Windows.FrameworkElement> _localCgPreviewVisuals = new();
        private System.Windows.Threading.DispatcherTimer? _localCgPreviewAnimTimer;
        private List<CgPage> _localCgPages = new();
        private int _activeLocalCgPageIndex = 0;
        private LocalCgDesignerWindow? _localCgDesignerWindow;
        private System.Windows.Threading.DispatcherTimer? _localCgClockTimer;
        private bool _updatingLocalCgUi = false;

        internal static bool IsLocalCgActiveOrAnimating()
        {
            var layers = ActiveLocalCgLayers;
            if (layers.Length == 0) return false;
            long now = Stopwatch.GetTimestamp();
            for (int i = 0; i < layers.Length; i++)
            {
                if (layers[i].IsVisibleOrAnimating(now))
                    return true;
            }
            return false;
        }

        private bool IsLocalCgPageOnAir(string pageId)
        {
            return _localCgLayersById.TryGetValue(pageId, out var l) && l.TargetOn;
        }

        private int GetLocalCgOnAirCount()
        {
            int count = 0;
            foreach (var l in _localCgLayersById.Values)
                if (l.TargetOn) count++;
            return count;
        }

        private void PublishActiveLocalCgLayers()
        {
            var list = new List<LocalCgLiveLayer>(_localCgLayerOrder.Count);
            bool anyOn = false;
            long now = Stopwatch.GetTimestamp();
            foreach (string id in _localCgLayerOrder)
            {
                if (_localCgLayersById.TryGetValue(id, out var l))
                {
                    if (l.IsVisibleOrAnimating(now))
                        list.Add(l);
                    if (l.TargetOn) anyOn = true;
                }
            }
            ActiveLocalCgLayers = list.ToArray();
            IsLocalCgOverlayEnabled = anyOn;
        }

        private bool _localCgDataEventSubscribed = false;

        internal void InitializeLocalCg()
        {
            if (!_localCgDataEventSubscribed)
            {
                _localCgDataEventSubscribed = true;
                LocalCgDataBinder.DataUpdated += OnLocalCgDataUpdated;
                LocalCgBrandKitStore.BrandKitChanged += OnLocalCgBrandKitChanged;
            }
            _localCgPages = LocalCgStore.LoadPages();
            if (_localCgPages.Count == 0)
                _localCgPages = LocalCgStore.CreateDefaultTemplates();
            _activeLocalCgPageIndex = Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1);
            if (CmbLocalCgAnim != null && CmbLocalCgAnim.Items.Count == 0)
            {
                foreach (var at in CgPage.AnimationTypes) CmbLocalCgAnim.Items.Add(at);
            }
            RefreshLocalCgDropdown();
            RebuildLocalCgOverlay();
            RefreshLocalCgOnAirUi();
        }

        private void RefreshLocalCgDropdownIfChanged()
        {
            if (CmbLocalCgPages == null) return;
            int targetIdx = _localCgPages.Count > 0 ? Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1) : -1;
            bool same = CmbLocalCgPages.Items.Count == _localCgPages.Count;
            if (same)
            {
                for (int i = 0; i < _localCgPages.Count; i++)
                {
                    var p = _localCgPages[i];
                    string expected = IsLocalCgPageOnAir(p.Id) ? $"● {p.Name}" : p.Name;
                    if (!string.Equals(CmbLocalCgPages.Items[i]?.ToString(), expected, StringComparison.Ordinal))
                    {
                        same = false;
                        break;
                    }
                }
            }
            if (!same)
            {
                RefreshLocalCgDropdown();
                return;
            }
            if (targetIdx >= 0 && CmbLocalCgPages.SelectedIndex != targetIdx)
            {
                _updatingLocalCgUi = true;
                CmbLocalCgPages.SelectedIndex = targetIdx;
                SyncLocalCgAnimUiFromPage(_localCgPages[targetIdx]);
                _updatingLocalCgUi = false;
            }
        }

        private void RefreshLocalCgDropdown()
        {
            if (CmbLocalCgPages == null) return;
            _updatingLocalCgUi = true;
            CmbLocalCgPages.Items.Clear();
            foreach (var p in _localCgPages)
            {
                bool live = IsLocalCgPageOnAir(p.Id);
                CmbLocalCgPages.Items.Add(live ? $"● {p.Name}" : p.Name);
            }
            if (_localCgPages.Count > 0)
            {
                int idx = Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1);
                CmbLocalCgPages.SelectedIndex = idx;
                SyncLocalCgAnimUiFromPage(_localCgPages[idx]);
            }
            _updatingLocalCgUi = false;
        }

        private void SyncLocalCgAnimUiFromPage(CgPage page)
        {
            string anim = string.IsNullOrWhiteSpace(page.AnimationType) ? "SlideLeft" : page.AnimationType;
            int durMs = Math.Clamp(page.AnimationDurationMs > 0 ? page.AnimationDurationMs : 450, 150, 2000);
            LocalCgAnimationType = anim;
            LocalCgAnimationDurationMs = durMs;
            if (_localCgLayersById.TryGetValue(page.Id, out var layer))
            {
                layer.AnimationType = anim;
                layer.AnimationDurationMs = durMs;
            }
            if (CmbLocalCgAnim != null)
                CmbLocalCgAnim.SelectedItem = CgPage.AnimationTypes.Contains(anim) ? anim : "SlideLeft";
            if (TxtLocalCgAnimMs != null)
                TxtLocalCgAnimMs.Text = durMs.ToString();
        }

        private void CmbLocalCgAnim_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingLocalCgUi || _localCgPages.Count == 0 || CmbLocalCgAnim?.SelectedItem == null) return;
            var page = _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)];
            page.AnimationType = CmbLocalCgAnim.SelectedItem.ToString() ?? "SlideLeft";
            LocalCgAnimationType = page.AnimationType;
            if (_localCgLayersById.TryGetValue(page.Id, out var layer))
            {
                layer.AnimationType = page.AnimationType;
                if (layer.Elements != null)
                {
                    foreach (var elLayer in layer.Elements)
                    {
                        var srcEl = page.Elements.FirstOrDefault(x => x.Id == elLayer.ElementId);
                        if (srcEl == null || string.IsNullOrWhiteSpace(srcEl.AnimationType) || string.Equals(srcEl.AnimationType, "Page", StringComparison.OrdinalIgnoreCase))
                            elLayer.AnimationType = page.AnimationType;
                    }
                }
            }
            LocalCgStore.SavePages(_localCgPages);
        }

        private void TxtLocalCgAnimMs_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_updatingLocalCgUi || _localCgPages.Count == 0 || TxtLocalCgAnimMs == null) return;
            if (int.TryParse(TxtLocalCgAnimMs.Text.Trim(), out int ms))
            {
                var page = _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)];
                page.AnimationDurationMs = Math.Clamp(ms, 150, 2000);
                LocalCgAnimationDurationMs = page.AnimationDurationMs;
                if (_localCgLayersById.TryGetValue(page.Id, out var layer))
                {
                    layer.AnimationDurationMs = page.AnimationDurationMs;
                    if (layer.Elements != null)
                    {
                        foreach (var elLayer in layer.Elements)
                        {
                            var srcEl = page.Elements.FirstOrDefault(x => x.Id == elLayer.ElementId);
                            if (srcEl == null || string.IsNullOrWhiteSpace(srcEl.AnimationType) || string.Equals(srcEl.AnimationType, "Page", StringComparison.OrdinalIgnoreCase))
                                elLayer.AnimationDurationMs = page.AnimationDurationMs;
                        }
                    }
                }
                LocalCgStore.SavePages(_localCgPages);
            }
        }

        private void StepLocalCgAnimMs(int delta)
        {
            if (_localCgPages.Count == 0 || TxtLocalCgAnimMs == null) return;
            int cur = int.TryParse(TxtLocalCgAnimMs.Text.Trim(), out int parsed) ? parsed : LocalCgAnimationDurationMs;
            int next = Math.Clamp(cur + delta, 150, 2000);
            TxtLocalCgAnimMs.Text = next.ToString();
        }

        private void BtnLocalCgAnimMsUp_Click(object sender, RoutedEventArgs e) => StepLocalCgAnimMs(50);
        private void BtnLocalCgAnimMsDown_Click(object sender, RoutedEventArgs e) => StepLocalCgAnimMs(-50);

        private readonly Dictionary<string, int> _gifBakeGeneration = new();
        private readonly object _gifBakeGenLock = new();

        private LocalCgLiveLayer RenderAndStorePageLayer(CgPage page)
        {
            if (!_localCgLayersById.TryGetValue(page.Id, out var layer))
            {
                layer = new LocalCgLiveLayer { PageId = page.Id };
                _localCgLayersById[page.Id] = layer;
            }

            string pageAnim = string.IsNullOrWhiteSpace(page.AnimationType) ? "SlideLeft" : page.AnimationType;
            string pageOutAnim = string.IsNullOrWhiteSpace(page.AnimationOutType) ? "Same" : page.AnimationOutType;
            string pageEasing = string.IsNullOrWhiteSpace(page.EasingType) ? "EaseOutCubic" : page.EasingType;
            int pageDurMs = Math.Clamp(page.AnimationDurationMs > 0 ? page.AnimationDurationMs : 450, 150, 2000);

            layer.PageName = page.Name;
            layer.AnimationType = pageAnim;
            layer.AnimationOutType = pageOutAnim;
            layer.EasingType = pageEasing;
            layer.AnimationDurationMs = pageDurMs;
            layer.HasLiveClock = page.HasLiveClock;
            layer.IsMultiPage = page.IsMultiPage;
            layer.ActiveStepIndex = page.IsMultiPage ? Math.Clamp(page.ActiveStepIndex, 0, Math.Max(0, Math.Clamp(page.MultiPageStepCount, 2, 10) - 1)) : 0;

            if (page.IsRoller || page.IsCrawl)
            {
                using var stripBmp = page.IsCrawl
                    ? LocalCgRenderer.RenderCrawlStrip(page)
                    : LocalCgRenderer.RenderRollerStrip(page);
                layer.Overlay = BakePreparedLogoOverlay(stripBmp, stripBmp.Width, stripBmp.Height);
                layer.PreviewSource = LocalCgRenderer.ToWpfBitmapSource(stripBmp);

                var (backBmp, frontBmp) = LocalCgRenderer.RenderRollerStaticLayers(page);
                if (backBmp != null)
                {
                    using (backBmp)
                    {
                        layer.RollerStaticBackOverlay = BakePreparedLogoOverlay(backBmp, 1920, 1080);
                        layer.RollerStaticBackPreview = LocalCgRenderer.ToWpfBitmapSource(backBmp);
                    }
                }
                else
                {
                    layer.RollerStaticBackOverlay = null;
                    layer.RollerStaticBackPreview = null;
                }

                if (frontBmp != null)
                {
                    using (frontBmp)
                    {
                        layer.RollerStaticFrontOverlay = BakePreparedLogoOverlay(frontBmp, 1920, 1080);
                        layer.RollerStaticFrontPreview = LocalCgRenderer.ToWpfBitmapSource(frontBmp);
                    }
                }
                else
                {
                    layer.RollerStaticFrontOverlay = null;
                    layer.RollerStaticFrontPreview = null;
                }

                layer.IsRoller = page.IsRoller;
                layer.IsCrawl = page.IsCrawl;
                layer.RollerSpeedPxPerSec = Math.Clamp(page.RollerSpeedPxPerSec > 0 ? page.RollerSpeedPxPerSec : 90.0, 20.0, 400.0);
                layer.RollerLoop = page.RollerLoop;
                layer.Elements = null;
                layer.HasAnyLoop = true;
                return layer;
            }

            layer.RollerStaticBackOverlay = null;
            layer.RollerStaticFrontOverlay = null;
            layer.RollerStaticBackPreview = null;
            layer.RollerStaticFrontPreview = null;

            layer.IsRoller = false;
            layer.IsCrawl = false;
            layer.HasTimeline = page.HasTimeline;
            layer.TimelineDurationMs = Math.Max(500, page.TimelineDurationMs);
            layer.TimelineHoldMs = Math.Max(0, page.TimelineHoldMs);
            layer.TimelineLoopStartMs = Math.Max(0, page.TimelineLoopStartMs);
            layer.TimelineLoop = page.TimelineLoop;
            layer.TimelineMotionBlur = page.TimelineMotionBlur;

            bool usePerElement = page.HasPerElementAnimation || page.HasTimeline || page.HasLiveClock || page.HasAnimatedGif || page.HasFlareEffect || !string.IsNullOrWhiteSpace(page.DataSourcePathOrUrl);
            if (usePerElement)
            {
                // Skip full 1920x1080 GDI+ render & bake; compositor uses tight per-element overlays directly
                layer.Overlay = null;
                using (var thumbBmp = LocalCgRenderer.RenderPageScaled(page, 480, 270))
                    layer.PreviewSource = LocalCgRenderer.ToWpfBitmapSource(thumbBmp);

                var elemLayers = new List<LocalCgElementLayer>();
                var pendingGifBakes = new List<(LocalCgElementLayer ElemLayer, CgElement SnapshotEl, DecodedGif Gif, PreparedLogoOverlay Frame0Overlay, System.Windows.Media.Imaging.BitmapSource Frame0Preview)>();
                var pendingFlareBakes = new List<(LocalCgElementLayer ElemLayer, CgElement SnapshotEl, string? TextOverride, PreparedLogoOverlay Frame0Overlay, System.Windows.Media.Imaging.BitmapSource Frame0Preview)>();
                int gifBakeGen;
                lock (_gifBakeGenLock)
                {
                    _gifBakeGeneration.TryGetValue(page.Id, out int prevGen);
                    gifBakeGen = prevGen + 1;
                    _gifBakeGeneration[page.Id] = gifBakeGen;
                }
                bool anyLoop = false;
                foreach (var el in page.Elements)
                {
                    if (!el.Visible) continue;
                    string resolvedAnim = (string.IsNullOrWhiteSpace(el.AnimationType) || string.Equals(el.AnimationType, "Page", StringComparison.OrdinalIgnoreCase))
                        ? pageAnim
                        : el.AnimationType;
                    int resolvedDur = (string.IsNullOrWhiteSpace(el.AnimationType) || string.Equals(el.AnimationType, "Page", StringComparison.OrdinalIgnoreCase))
                        ? pageDurMs
                        : Math.Clamp(el.AnimationDurationMs > 0 ? el.AnimationDurationMs : 450, 150, 2000);
                    double loopSec = Math.Clamp(el.LoopIntervalSec, 0, 60);
                    if (loopSec >= 1.0)
                    {
                        anyLoop = true;
                        // If user set Loop > 0 but left Anim = None, default loop animation to Fade so looping is visible
                        if (string.Equals(resolvedAnim, "None", StringComparison.OrdinalIgnoreCase))
                            resolvedAnim = "Fade";
                    }

                    DecodedGif? animGif = null;
                    if (string.Equals(el.Kind, "Image", StringComparison.OrdinalIgnoreCase))
                    {
                        string resolvedImg = LocalCgBrandKitStore.ResolveImage(LocalCgDataBinder.ResolveText(page, el.ImagePath ?? ""));
                        animGif = LocalCgGifDecoder.TryGetAnimatedGif(resolvedImg);
                    }

                    PreparedLogoOverlay[] slideOverlays;
                    System.Windows.Media.Imaging.BitmapSource[] slidePreviews;
                    int ox = 0, oy = 0, bw = 0, bh = 0;

                    var renderEl = el;
                    if (el.HasKeyframes)
                    {
                        renderEl = el.Clone();
                        renderEl.RotationDeg = 0;
                        renderEl.Opacity = 1.0;
                    }
                    double layerBaseRot = el.HasKeyframes ? 0.0 : el.RotationDeg;
                    double layerBaseOp = el.HasKeyframes ? 1.0 : Math.Max(0.05, el.Opacity);

                    if (animGif != null && animGif.Frames.Length > 1)
                    {
                        anyLoop = true;
                        // Bake frame 0 immediately on UI thread (<3ms), then bake remaining frames on background thread
                        var (ebmp0, eox0, eoy0) = LocalCgRenderer.RenderSingleElementTight(renderEl, null, page, gifFrameIndex: 0);
                        PreparedLogoOverlay ov0;
                        System.Windows.Media.Imaging.BitmapSource pv0;
                        using (ebmp0)
                        {
                            ox = eox0; oy = eoy0; bw = ebmp0.Width; bh = ebmp0.Height;
                            ov0 = BakePreparedLogoOverlay(ebmp0, bw, bh);
                            pv0 = LocalCgRenderer.ToWpfBitmapSource(ebmp0);
                        }
                        slideOverlays = new[] { ov0 };
                        slidePreviews = new[] { pv0 };

                        var elemLayer = new LocalCgElementLayer
                        {
                            ElementId = el.Id,
                            OriginX = ox,
                            OriginY = oy,
                            Width = bw,
                            Height = bh,
                            SlideOverlays = slideOverlays,
                            SlidePreviews = slidePreviews,
                            AnimationType = resolvedAnim,
                            AnimationOutType = string.IsNullOrWhiteSpace(el.AnimationOutType) || string.Equals(el.AnimationOutType, "Same", StringComparison.OrdinalIgnoreCase) ? pageOutAnim : el.AnimationOutType,
                            EasingType = string.IsNullOrWhiteSpace(el.EasingType) || string.Equals(el.EasingType, "Page", StringComparison.OrdinalIgnoreCase) ? pageEasing : el.EasingType,
                            AnimationDurationMs = resolvedDur,
                            AnimationDelayMs = Math.Clamp(el.AnimationDelayMs, 0, 5000),
                            LoopIntervalSec = loopSec,
                            StepIndex = el.StepIndex,
                            LastRenderSignature = ComputeElementDataSignature(page, el),
                            Keyframes = el.HasKeyframes ? el.Keyframes.Select(k => k.Clone()).ToArray() : null,
                            BaseX = el.X,
                            BaseY = el.Y,
                            BaseW = Math.Max(8.0, el.W),
                            BaseH = Math.Max(8.0, el.H),
                            BaseRotationDeg = layerBaseRot,
                            BaseOpacity = layerBaseOp
                        };
                        elemLayers.Add(elemLayer);
                        pendingGifBakes.Add((elemLayer, renderEl.Clone(), animGif, ov0, pv0));
                        continue;
                    }
                    else if (el.HasFlare)
                    {
                        anyLoop = true;
                        string? txtOverride = string.Equals(el.Kind, "Text", StringComparison.OrdinalIgnoreCase)
                            ? el.GetTextSlides()[0]
                            : null;
                        // Frame 0 = clean resting frame (no flare) baked immediately (<3ms)
                        var (ebmp0, eox0, eoy0) = LocalCgRenderer.RenderSingleElementTight(renderEl, txtOverride, page, flarePhaseOverride: -1.0);
                        PreparedLogoOverlay ov0;
                        System.Windows.Media.Imaging.BitmapSource pv0;
                        using (ebmp0)
                        {
                            ox = eox0; oy = eoy0; bw = ebmp0.Width; bh = ebmp0.Height;
                            ov0 = BakePreparedLogoOverlay(ebmp0, bw, bh);
                            pv0 = LocalCgRenderer.ToWpfBitmapSource(ebmp0);
                        }
                        var elemLayer = new LocalCgElementLayer
                        {
                            ElementId = el.Id,
                            OriginX = ox,
                            OriginY = oy,
                            Width = bw,
                            Height = bh,
                            SlideOverlays = new[] { ov0 },
                            SlidePreviews = new[] { pv0 },
                            AnimationType = resolvedAnim,
                            AnimationOutType = string.IsNullOrWhiteSpace(el.AnimationOutType) || string.Equals(el.AnimationOutType, "Same", StringComparison.OrdinalIgnoreCase) ? pageOutAnim : el.AnimationOutType,
                            EasingType = string.IsNullOrWhiteSpace(el.EasingType) || string.Equals(el.EasingType, "Page", StringComparison.OrdinalIgnoreCase) ? pageEasing : el.EasingType,
                            AnimationDurationMs = resolvedDur,
                            AnimationDelayMs = Math.Clamp(el.AnimationDelayMs, 0, 5000),
                            LoopIntervalSec = loopSec,
                            StepIndex = el.StepIndex,
                            LastRenderSignature = ComputeElementDataSignature(page, el),
                            Keyframes = el.HasKeyframes ? el.Keyframes.Select(k => k.Clone()).ToArray() : null,
                            BaseX = el.X,
                            BaseY = el.Y,
                            BaseW = Math.Max(8.0, el.W),
                            BaseH = Math.Max(8.0, el.H),
                            BaseRotationDeg = layerBaseRot,
                            BaseOpacity = layerBaseOp
                        };
                        elemLayers.Add(elemLayer);
                        pendingFlareBakes.Add((elemLayer, renderEl.Clone(), txtOverride, ov0, pv0));
                        continue;
                    }
                    else
                    {
                        string[] slides = string.Equals(el.Kind, "Text", StringComparison.OrdinalIgnoreCase)
                            ? el.GetTextSlides()
                            : new[] { "" };

                        slideOverlays = new PreparedLogoOverlay[slides.Length];
                        slidePreviews = new System.Windows.Media.Imaging.BitmapSource[slides.Length];

                        for (int si = 0; si < slides.Length; si++)
                        {
                            string? txtOverride = string.Equals(el.Kind, "Text", StringComparison.OrdinalIgnoreCase) ? slides[si] : null;
                            var (ebmp, eox, eoy) = LocalCgRenderer.RenderSingleElementTight(renderEl, txtOverride, page);
                            using (ebmp)
                            {
                                ox = eox; oy = eoy; bw = ebmp.Width; bh = ebmp.Height;
                                slideOverlays[si] = BakePreparedLogoOverlay(ebmp, bw, bh);
                                slidePreviews[si] = LocalCgRenderer.ToWpfBitmapSource(ebmp);
                            }
                        }
                    }

                    elemLayers.Add(new LocalCgElementLayer
                    {
                        ElementId = el.Id,
                        OriginX = ox,
                        OriginY = oy,
                        Width = bw,
                        Height = bh,
                        SlideOverlays = slideOverlays,
                        SlidePreviews = slidePreviews,
                        AnimationType = resolvedAnim,
                        AnimationOutType = string.IsNullOrWhiteSpace(el.AnimationOutType) || string.Equals(el.AnimationOutType, "Same", StringComparison.OrdinalIgnoreCase) ? pageOutAnim : el.AnimationOutType,
                        EasingType = string.IsNullOrWhiteSpace(el.EasingType) || string.Equals(el.EasingType, "Page", StringComparison.OrdinalIgnoreCase) ? pageEasing : el.EasingType,
                        AnimationDurationMs = resolvedDur,
                        AnimationDelayMs = Math.Clamp(el.AnimationDelayMs, 0, 5000),
                        LoopIntervalSec = loopSec,
                        StepIndex = el.StepIndex,
                        LastRenderSignature = ComputeElementDataSignature(page, el),
                        Keyframes = el.HasKeyframes ? el.Keyframes.Select(k => k.Clone()).ToArray() : null,
                        BaseX = el.X,
                        BaseY = el.Y,
                        BaseW = Math.Max(8.0, el.W),
                        BaseH = Math.Max(8.0, el.H),
                        BaseRotationDeg = layerBaseRot,
                        BaseOpacity = layerBaseOp
                    });
                }
                layer.Elements = elemLayers.ToArray();
                bool hasHoldLoop = page.HasTimeline && page.TimelineHoldMs > 0 && page.TimelineLoopStartMs > 0 && page.TimelineLoopStartMs < page.TimelineHoldMs;
                layer.HasAnyLoop = anyLoop || (page.HasTimeline && (page.TimelineLoop || hasHoldLoop));

                if (pendingGifBakes.Count > 0 || pendingFlareBakes.Count > 0)
                {
                    string bakePageId = page.Id;
                    var pageSnap = page.Clone(page.Name);
                    Task.Run(() =>
                    {
                        foreach (var item in pendingGifBakes)
                        {
                            lock (_gifBakeGenLock)
                            {
                                if (!_gifBakeGeneration.TryGetValue(bakePageId, out int curGen) || curGen != gifBakeGen)
                                    return;
                            }
                            int fc = item.Gif.Frames.Length;
                            var fullOv = new PreparedLogoOverlay[fc];
                            var fullPv = new System.Windows.Media.Imaging.BitmapSource[fc];
                            fullOv[0] = item.Frame0Overlay;
                            fullPv[0] = item.Frame0Preview;
                            for (int fi = 1; fi < fc; fi++)
                            {
                                lock (_gifBakeGenLock)
                                {
                                    if (!_gifBakeGeneration.TryGetValue(bakePageId, out int curGen) || curGen != gifBakeGen)
                                        return;
                                }
                                try
                                {
                                    var (ebmp, _, _) = LocalCgRenderer.RenderSingleElementTight(item.SnapshotEl, null, pageSnap, gifFrameIndex: fi);
                                    using (ebmp)
                                    {
                                        fullOv[fi] = BakePreparedLogoOverlay(ebmp, ebmp.Width, ebmp.Height);
                                        fullPv[fi] = LocalCgRenderer.ToWpfBitmapSource(ebmp);
                                    }
                                }
                                catch
                                {
                                    fullOv[fi] = item.Frame0Overlay;
                                    fullPv[fi] = item.Frame0Preview;
                                }
                            }
                            lock (_gifBakeGenLock)
                            {
                                if (!_gifBakeGeneration.TryGetValue(bakePageId, out int curGen) || curGen != gifBakeGen)
                                    return;
                            }
                            item.ElemLayer.SlideOverlays = fullOv;
                            item.ElemLayer.SlidePreviews = fullPv;
                            item.ElemLayer.GifTotalDurationMs = item.Gif.TotalDurationMs;
                            item.ElemLayer.GifFrameDelaysMs = item.Gif.DelaysMs;
                        }

                        foreach (var item in pendingFlareBakes)
                        {
                            lock (_gifBakeGenLock)
                            {
                                if (!_gifBakeGeneration.TryGetValue(bakePageId, out int curGen) || curGen != gifBakeGen)
                                    return;
                            }
                            double cycleSec = Math.Clamp(item.SnapshotEl.FlareIntervalSec > 0 ? item.SnapshotEl.FlareIntervalSec : 4.0, 1.0, 30.0);
                            bool isContinuous = item.SnapshotEl.IsContinuousFlare;
                            int sweepFrames = isContinuous ? 24 : 20;
                            int totalFrames = isContinuous ? sweepFrames : (sweepFrames + 1); // +1 for rest frame at index 0
                            var fullOv = new PreparedLogoOverlay[totalFrames];
                            var fullPv = new System.Windows.Media.Imaging.BitmapSource[totalFrames];
                            var delays = new int[totalFrames];
                            int totalMs = 0;

                            if (isContinuous)
                            {
                                int stepMs = Math.Max(30, (int)Math.Round((cycleSec * 1000.0) / sweepFrames));
                                for (int fi = 0; fi < sweepFrames; fi++)
                                {
                                    lock (_gifBakeGenLock)
                                    {
                                        if (!_gifBakeGeneration.TryGetValue(bakePageId, out int curGen) || curGen != gifBakeGen)
                                            return;
                                    }
                                    double ph = fi / (double)sweepFrames;
                                    delays[fi] = stepMs;
                                    totalMs += stepMs;
                                    try
                                    {
                                        var (ebmp, _, _) = LocalCgRenderer.RenderSingleElementTight(item.SnapshotEl, item.TextOverride, pageSnap, flarePhaseOverride: ph);
                                        using (ebmp)
                                        {
                                            fullOv[fi] = BakePreparedLogoOverlay(ebmp, ebmp.Width, ebmp.Height);
                                            fullPv[fi] = LocalCgRenderer.ToWpfBitmapSource(ebmp);
                                        }
                                    }
                                    catch
                                    {
                                        fullOv[fi] = item.Frame0Overlay;
                                        fullPv[fi] = item.Frame0Preview;
                                    }
                                }
                            }
                            else
                            {
                                int sweepMs = (int)Math.Round(Math.Min(950.0, cycleSec * 650.0));
                                int stepMs = Math.Max(25, sweepMs / sweepFrames);
                                int restMs = Math.Max(80, (int)Math.Round(cycleSec * 1000.0) - stepMs * sweepFrames);

                                fullOv[0] = item.Frame0Overlay;
                                fullPv[0] = item.Frame0Preview;
                                delays[0] = restMs;
                                totalMs += restMs;

                                for (int fi = 1; fi <= sweepFrames; fi++)
                                {
                                    lock (_gifBakeGenLock)
                                    {
                                        if (!_gifBakeGeneration.TryGetValue(bakePageId, out int curGen) || curGen != gifBakeGen)
                                            return;
                                    }
                                    double ph = (fi - 0.5) / sweepFrames;
                                    delays[fi] = stepMs;
                                    totalMs += stepMs;
                                    try
                                    {
                                        var (ebmp, _, _) = LocalCgRenderer.RenderSingleElementTight(item.SnapshotEl, item.TextOverride, pageSnap, flarePhaseOverride: ph);
                                        using (ebmp)
                                        {
                                            fullOv[fi] = BakePreparedLogoOverlay(ebmp, ebmp.Width, ebmp.Height);
                                            fullPv[fi] = LocalCgRenderer.ToWpfBitmapSource(ebmp);
                                        }
                                    }
                                    catch
                                    {
                                        fullOv[fi] = item.Frame0Overlay;
                                        fullPv[fi] = item.Frame0Preview;
                                    }
                                }
                            }

                            lock (_gifBakeGenLock)
                            {
                                if (!_gifBakeGeneration.TryGetValue(bakePageId, out int curGen) || curGen != gifBakeGen)
                                    return;
                            }
                            item.ElemLayer.SlideOverlays = fullOv;
                            item.ElemLayer.SlidePreviews = fullPv;
                            item.ElemLayer.GifTotalDurationMs = Math.Max(40, totalMs);
                            item.ElemLayer.GifFrameDelaysMs = delays;
                        }

                        Dispatcher.BeginInvoke(() =>
                        {
                            if (layer.TargetOn) StartLocalCgPreviewAnimTimer();
                        });
                    });
                }
            }
            else
            {
                using var bmp = LocalCgRenderer.RenderPage1080(page);
                var overlay = BakePreparedLogoOverlay(bmp, 1920, 1080);
                var wpfSrc = LocalCgRenderer.ToWpfBitmapSource(bmp);
                layer.Overlay = overlay;
                layer.PreviewSource = wpfSrc;

                layer.Elements = null;
                layer.HasAnyLoop = false;
            }
            return layer;
        }

        private void RebuildLocalCgOverlay(bool fromDesignerLiveEdit = false)
        {
            if (_localCgPages.Count == 0) return;
            var page = _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)];
            _updatingLocalCgUi = true;
            SyncLocalCgAnimUiFromPage(page);
            _updatingLocalCgUi = false;

            var layer = RenderAndStorePageLayer(page);
            if (PreviewLocalCgDedicated != null)
            {
                if (page.IsScrollingPage)
                {
                    using var thumbBmp = LocalCgRenderer.RenderPageScaled(page, 480, 270);
                    PreviewLocalCgDedicated.Source = LocalCgRenderer.ToWpfBitmapSource(thumbBmp);
                }
                else
                {
                    PreviewLocalCgDedicated.Source = layer.PreviewSource;
                }
            }

            // Prune deleted pages from live layers
            var validIds = new HashSet<string>(_localCgPages.Select(p => p.Id));
            var stale = _localCgLayersById.Keys.Where(id => !validIds.Contains(id)).ToList();
            foreach (string id in stale)
            {
                _localCgLayersById.Remove(id);
                _localCgLayerOrder.Remove(id);
            }

            PublishActiveLocalCgLayers();
            if (layer.TargetOn && layer.HasAnyLoop)
                StartLocalCgPreviewAnimTimer();
            else
                UpdateLocalCgPreviewVisual();

            if (fromDesignerLiveEdit)
            {
                RefreshLocalCgQuickTextAndDataUi(page);
                UpdateMainCgThumbInPlace(page);
            }
            else
            {
                RefreshLocalCgOnAirUi();
            }
            SyncLocalCgClockTimer();
        }

        private void StartLocalCgPreviewAnimTimer()
        {
            if (_localCgPreviewAnimTimer == null)
            {
                _localCgPreviewAnimTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
                _localCgPreviewAnimTimer.Tick += (_, __) => UpdateLocalCgPreviewVisual();
            }
            if (!_localCgPreviewAnimTimer.IsEnabled)
                _localCgPreviewAnimTimer.Start();
            UpdateLocalCgPreviewVisual();
        }

        private static void ApplyWpfElementAnim(System.Windows.Controls.Image img, string anim, double p, double baseOp, double wPx, double hPx, double slideX, double slideY)
        {
            img.Opacity = baseOp;
            img.RenderTransform = System.Windows.Media.Transform.Identity;
            img.Clip = null;
            if (p >= 0.999 || string.Equals(anim, "None", StringComparison.OrdinalIgnoreCase))
                return;

            switch (anim)
            {
                case "Fade":
                    img.Opacity = baseOp * p;
                    break;
                case "SlideLeft":
                    img.Opacity = baseOp * p;
                    img.RenderTransform = new System.Windows.Media.TranslateTransform(-(1.0 - p) * slideX, 0);
                    break;
                case "SlideRight":
                    img.Opacity = baseOp * p;
                    img.RenderTransform = new System.Windows.Media.TranslateTransform((1.0 - p) * slideX, 0);
                    break;
                case "SlideUp":
                    img.Opacity = baseOp * p;
                    img.RenderTransform = new System.Windows.Media.TranslateTransform(0, (1.0 - p) * slideY);
                    break;
                case "SlideDown":
                    img.Opacity = baseOp * p;
                    img.RenderTransform = new System.Windows.Media.TranslateTransform(0, -(1.0 - p) * slideY);
                    break;
                case "WipeLeft":
                    img.Clip = new System.Windows.Media.RectangleGeometry(new Rect(0, 0, wPx * p, hPx));
                    break;
                case "WipeRight":
                    double rw = wPx * p;
                    img.Clip = new System.Windows.Media.RectangleGeometry(new Rect(wPx - rw, 0, rw, hPx));
                    break;
                case "ZoomIn":
                    double sc = 0.82 + 0.18 * p;
                    img.Opacity = baseOp * p;
                    img.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
                    img.RenderTransform = new System.Windows.Media.ScaleTransform(sc, sc);
                    break;
            }
        }

        private void UpdateLocalCgPreviewVisual()
        {
            if (PreviewLocalCgContainer == null) return;
            double baseOp = Math.Clamp(LocalCgOpacityPercent / 100.0, 0.0, 1.0);
            bool anyAnimating = false;
            long now = Stopwatch.GetTimestamp();

            var activeIds = new HashSet<string>();
            foreach (string id in _localCgLayerOrder)
            {
                if (!_localCgLayersById.TryGetValue(id, out var layer)) continue;
                if (!layer.IsVisibleOrAnimating(now)) continue;

                activeIds.Add(id);
                if (layer.TargetOn && layer.HasAnyLoop)
                    anyAnimating = true;

                if (layer.IsRoller || layer.IsCrawl)
                {
                    int ox = 0, oy = 0;
                    double fadeOp, staticOp;
                    bool visOk;
                    if (layer.IsCrawl)
                        (ox, fadeOp, staticOp, visOk) = layer.EvaluateCrawl(now);
                    else
                        (oy, fadeOp, staticOp, visOk) = layer.EvaluateRoller(now);

                    if (visOk)
                    {
                        anyAnimating = true;
                        if (!_localCgPreviewVisuals.TryGetValue(id, out var rVis) || rVis is not System.Windows.Controls.Canvas rCanvas || rCanvas.Children.Count != 3)
                        {
                            if (rVis != null) PreviewLocalCgContainer.Children.Remove(rVis);
                            rCanvas = new System.Windows.Controls.Canvas { Width = 480, Height = 270, IsHitTestVisible = false, ClipToBounds = true };
                            var rBack = new System.Windows.Controls.Image { Width = 480, Height = 270, Stretch = System.Windows.Media.Stretch.Fill, IsHitTestVisible = false };
                            var rImg = new System.Windows.Controls.Image { Stretch = System.Windows.Media.Stretch.Fill, IsHitTestVisible = false };
                            var rFront = new System.Windows.Controls.Image { Width = 480, Height = 270, Stretch = System.Windows.Media.Stretch.Fill, IsHitTestVisible = false };
                            rCanvas.Children.Add(rBack);
                            rCanvas.Children.Add(rImg);
                            rCanvas.Children.Add(rFront);
                            _localCgPreviewVisuals[id] = rCanvas;
                            PreviewLocalCgContainer.Children.Add(rCanvas);
                        }
                        rCanvas.Visibility = Visibility.Visible;
                        var imgBack = (System.Windows.Controls.Image)rCanvas.Children[0];
                        var imgRoller = (System.Windows.Controls.Image)rCanvas.Children[1];
                        var imgFront = (System.Windows.Controls.Image)rCanvas.Children[2];

                        if (layer.RollerStaticBackPreview != null && staticOp > 0.001)
                        {
                            imgBack.Source = layer.RollerStaticBackPreview;
                            imgBack.Opacity = baseOp * staticOp;
                            imgBack.Visibility = Visibility.Visible;
                        }
                        else imgBack.Visibility = Visibility.Collapsed;

                        if (layer.Overlay != null && fadeOp > 0.001)
                        {
                            imgRoller.Source = layer.PreviewSource;
                            imgRoller.Width = layer.Overlay.Width * 0.25;
                            imgRoller.Height = layer.Overlay.Height * 0.25;
                            imgRoller.Opacity = baseOp * fadeOp;
                            imgRoller.Visibility = Visibility.Visible;
                            System.Windows.Controls.Canvas.SetLeft(imgRoller, ox * 0.25);
                            System.Windows.Controls.Canvas.SetTop(imgRoller, oy * 0.25);
                        }
                        else imgRoller.Visibility = Visibility.Collapsed;

                        if (layer.RollerStaticFrontPreview != null && staticOp > 0.001)
                        {
                            imgFront.Source = layer.RollerStaticFrontPreview;
                            imgFront.Opacity = baseOp * staticOp;
                            imgFront.Visibility = Visibility.Visible;
                        }
                        else imgFront.Visibility = Visibility.Collapsed;
                    }
                    else if (_localCgPreviewVisuals.TryGetValue(id, out var rVisHide))
                    {
                        rVisHide.Visibility = Visibility.Collapsed;
                    }
                    continue;
                }

                var elems = layer.Elements;
                if (elems != null && elems.Length > 0)
                {
                    // Per-element animated canvas
                    if (!_localCgPreviewVisuals.TryGetValue(id, out var vis) || vis is not System.Windows.Controls.Canvas canvas || canvas.Children.Count != elems.Length)
                    {
                        if (vis != null) PreviewLocalCgContainer.Children.Remove(vis);
                        canvas = new System.Windows.Controls.Canvas { Width = 480, Height = 270, IsHitTestVisible = false, ClipToBounds = true };
                        for (int i = 0; i < elems.Length; i++)
                        {
                            var eImg = new System.Windows.Controls.Image { Stretch = System.Windows.Media.Stretch.Fill, IsHitTestVisible = false };
                            canvas.Children.Add(eImg);
                        }
                        _localCgPreviewVisuals[id] = canvas;
                        PreviewLocalCgContainer.Children.Add(canvas);
                    }

                    if (layer.HasTimeline)
                    {
                        var (tMs, fadeMul, visTl) = LocalCgTimeline.EvaluateOnAirTime(
                            layer.TargetOn, Interlocked.Read(ref layer.AnimStartTicks), now,
                            layer.TimelineDurationMs, layer.TimelineHoldMs, layer.TimelineLoop, layer.TimelineLastInMs, layer.TimelineLoopStartMs);
                        if (layer.TargetOn) layer.TimelineLastInMs = tMs;

                        int dur = Math.Max(250, layer.TimelineDurationMs);
                        int hold = layer.TimelineHoldMs > 0 && layer.TimelineHoldMs < dur ? layer.TimelineHoldMs : 0;
                        bool hasHoldLoop = hold > 0 && layer.TimelineLoopStartMs > 0 && layer.TimelineLoopStartMs < hold;
                        double endIn = hold > 0 ? hold : dur;
                        if ((layer.TargetOn && (layer.TimelineLoop || hasHoldLoop || tMs < endIn - 1.0)) || (!layer.TargetOn && visTl))
                            anyAnimating = true;

                        for (int i = 0; i < elems.Length; i++)
                        {
                            var el = elems[i];
                            var eImg = (System.Windows.Controls.Image)canvas.Children[i];
                            if (!visTl || fadeMul <= 0.001)
                            {
                                eImg.Visibility = Visibility.Collapsed;
                                continue;
                            }
                            var (_, slideIdx) = el.Evaluate(layer, now);
                            if (el.LoopIntervalSec >= 1.0 || el.GifFrameDelaysMs != null)
                                anyAnimating = true;

                            double cw = el.Width * 0.25;
                            double ch = el.Height * 0.25;
                            eImg.Width = cw;
                            eImg.Height = ch;
                            eImg.Source = el.SlidePreviews[Math.Clamp(slideIdx, 0, el.SlidePreviews.Length - 1)];
                            eImg.Clip = null;

                            if (el.Keyframes != null && el.Keyframes.Length > 0)
                            {
                                var pose = LocalCgTimeline.EvaluatePose(
                                    el.Keyframes, el.BaseX, el.BaseY, el.BaseW, el.BaseH, el.BaseRotationDeg, el.BaseOpacity, tMs);
                                double effOp = baseOp * Math.Clamp(pose.Opacity / Math.Max(0.05, el.BaseOpacity), 0.0, 1.5) * fadeMul;
                                if (effOp <= 0.001)
                                {
                                    eImg.Visibility = Visibility.Collapsed;
                                    continue;
                                }
                                double scaleX = Math.Clamp(pose.W / Math.Max(8.0, el.BaseW), 0.02, 12.0);
                                double scaleY = Math.Clamp(pose.H / Math.Max(8.0, el.BaseH), 0.02, 12.0);
                                double padX = el.BaseX - el.OriginX;
                                double padY = el.BaseY - el.OriginY;
                                double sw = Math.Max(1.0, el.Width * scaleX * 0.25);
                                double sh = Math.Max(1.0, el.Height * scaleY * 0.25);
                                double sx = pose.X - padX * scaleX;
                                double sy = pose.Y - padY * scaleY;
                                eImg.Width = sw;
                                eImg.Height = sh;
                                System.Windows.Controls.Canvas.SetLeft(eImg, sx * 0.25);
                                System.Windows.Controls.Canvas.SetTop(eImg, sy * 0.25);
                                eImg.Opacity = Math.Clamp(effOp, 0.0, 1.0);
                                double deltaRot = pose.RotationDeg - el.BaseRotationDeg;
                                eImg.RenderTransform = Math.Abs(deltaRot) > 0.05
                                    ? new System.Windows.Media.RotateTransform(deltaRot, sw * 0.5, sh * 0.5)
                                    : System.Windows.Media.Transform.Identity;
                                eImg.Visibility = Visibility.Visible;
                            }
                            else
                            {
                                System.Windows.Controls.Canvas.SetLeft(eImg, el.OriginX * 0.25);
                                System.Windows.Controls.Canvas.SetTop(eImg, el.OriginY * 0.25);
                                eImg.Opacity = Math.Clamp(baseOp * fadeMul, 0.0, 1.0);
                                eImg.RenderTransform = System.Windows.Media.Transform.Identity;
                                eImg.Visibility = Visibility.Visible;
                            }
                        }
                    }
                    else
                    {
                        for (int i = 0; i < elems.Length; i++)
                        {
                            var el = elems[i];
                            var eImg = (System.Windows.Controls.Image)canvas.Children[i];
                            var (p, slideIdx) = el.Evaluate(layer, now);
                            bool elGoingIn = el.IsAnimatingIn(layer);
                            if ((elGoingIn && (p < 0.999 || el.LoopIntervalSec >= 1.0 || el.GifFrameDelaysMs != null)) || (!elGoingIn && p > 0.001))
                                anyAnimating = true;
                            if (p <= 0.001)
                            {
                                eImg.Visibility = Visibility.Collapsed;
                                continue;
                            }
                            double cw = el.Width * 0.25;
                            double ch = el.Height * 0.25;
                            System.Windows.Controls.Canvas.SetLeft(eImg, el.OriginX * 0.25);
                            System.Windows.Controls.Canvas.SetTop(eImg, el.OriginY * 0.25);
                            eImg.Width = cw;
                            eImg.Height = ch;
                            eImg.Source = el.SlidePreviews[Math.Clamp(slideIdx, 0, el.SlidePreviews.Length - 1)];
                            eImg.Visibility = Visibility.Visible;
                            double sx = Math.Min(110.0, cw * 0.6 + 20.0);
                            double sy = Math.Min(70.0, ch * 0.6 + 16.0);
                            ApplyWpfElementAnim(eImg, el.GetEffectiveAnim(elGoingIn), p, baseOp, cw, ch, sx, sy);
                        }
                    }
                }
                else
                {
                    double p = layer.GetProgress();
                    if (!_localCgPreviewVisuals.TryGetValue(id, out var vis) || vis is not System.Windows.Controls.Image img)
                    {
                        if (vis != null) PreviewLocalCgContainer.Children.Remove(vis);
                        img = new System.Windows.Controls.Image
                        {
                            Width = 480,
                            Height = 270,
                            Stretch = System.Windows.Media.Stretch.Fill,
                            IsHitTestVisible = false
                        };
                        _localCgPreviewVisuals[id] = img;
                        PreviewLocalCgContainer.Children.Add(img);
                    }

                    img.Source = layer.PreviewSource;
                    img.Visibility = Visibility.Visible;
                    ApplyWpfElementAnim(img, layer.GetEffectiveAnim(layer.TargetOn), p, baseOp, 480.0, 270.0, 110.0, 70.0);

                    if ((layer.TargetOn && p < 0.999) || (!layer.TargetOn && p > 0.001))
                        anyAnimating = true;
                }
            }

            // Remove finished/inactive preview visuals
            var toRemove = _localCgPreviewVisuals.Keys.Where(id => !activeIds.Contains(id)).ToList();
            foreach (string id in toRemove)
            {
                PreviewLocalCgContainer.Children.Remove(_localCgPreviewVisuals[id]);
                _localCgPreviewVisuals.Remove(id);
            }

            if (!anyAnimating)
            {
                PublishActiveLocalCgLayers();
                _localCgPreviewAnimTimer?.Stop();
            }
        }

        private static unsafe void BlendShiftedRegionUyvy(byte* uyvyBuffer, int offsetX, int offsetY, int w, int h, byte[] yArr, byte[] uArr, byte[] vArr, byte[] aArr, double opacityPercent, int clipXMin = 0, int clipXMax = 1920)
        {
            int opScale = (int)Math.Round(Math.Clamp(opacityPercent, 0.0, 100.0) * 2.55);
            if (opScale <= 0) return;

            offsetX &= ~1;
            int dstY0 = Math.Max(0, offsetY);
            int dstY1 = Math.Min(1080, offsetY + h);
            int dstX0 = Math.Max(Math.Max(0, offsetX), clipXMin) & ~1;
            int dstX1 = Math.Min(Math.Min(1920, offsetX + w), clipXMax) & ~1;
            if (dstY0 >= dstY1 || dstX0 >= dstX1) return;

            fixed (byte* pY = yArr, pU = uArr, pV = vArr, pA = aArr)
            {
                for (int dy = dstY0; dy < dstY1; dy++)
                {
                    int sy = dy - offsetY;
                    byte* dstRow = uyvyBuffer + dy * 1920 * 2;
                    int srcRowOff = sy * w;
                    for (int dx = dstX0; dx + 1 < dstX1; dx += 2)
                    {
                        int sx = dx - offsetX;
                        int i0 = srcRowOff + sx;
                        int a0 = (pA[i0] * opScale) >> 8;
                        int a1 = (pA[i0 + 1] * opScale) >> 8;
                        if ((a0 | a1) == 0) continue;

                        int di = dx * 2;
                        int aAvg = (a0 + a1) >> 1;
                        if (a0 > 0) dstRow[di + 1] = (byte)((dstRow[di + 1] * (255 - a0) + pY[i0] * a0) / 255);
                        if (a1 > 0) dstRow[di + 3] = (byte)((dstRow[di + 3] * (255 - a1) + pY[i0 + 1] * a1) / 255);
                        if (aAvg > 0)
                        {
                            int uSrc = (pU[i0] + pU[i0 + 1]) >> 1;
                            int vSrc = (pV[i0] + pV[i0 + 1]) >> 1;
                            dstRow[di] = (byte)((dstRow[di] * (255 - aAvg) + uSrc * aAvg) / 255);
                            dstRow[di + 2] = (byte)((dstRow[di + 2] * (255 - aAvg) + vSrc * aAvg) / 255);
                        }
                    }
                }
            }
        }

        private static unsafe void BlendShiftedRegionBgra(byte* bgraPtr, int offsetX, int offsetY, int w, int h, byte[] yArr, byte[] uArr, byte[] vArr, byte[] aArr, double opacityPercent, int clipXMin = 0, int clipXMax = 1920)
        {
            int opScale = (int)Math.Round(Math.Clamp(opacityPercent, 0.0, 100.0) * 2.55);
            if (opScale <= 0) return;

            int dstY0 = Math.Max(0, offsetY);
            int dstY1 = Math.Min(1080, offsetY + h);
            int dstX0 = Math.Max(Math.Max(0, offsetX), clipXMin);
            int dstX1 = Math.Min(Math.Min(1920, offsetX + w), clipXMax);
            if (dstY0 >= dstY1 || dstX0 >= dstX1) return;

            fixed (byte* pY = yArr, pU = uArr, pV = vArr, pA = aArr)
            {
                for (int dy = dstY0; dy < dstY1; dy++)
                {
                    int sy = dy - offsetY;
                    byte* dstRow = bgraPtr + dy * 1920 * 4;
                    int srcRowOff = sy * w;
                    for (int dx = dstX0; dx < dstX1; dx++)
                    {
                        int i0 = srcRowOff + (dx - offsetX);
                        int a = (pA[i0] * opScale) >> 8;
                        if (a == 0) continue;

                        int yv = pY[i0] - 16;
                        int u = pU[i0] - 128;
                        int v = pV[i0] - 128;
                        int c = 298 * yv;
                        int r = Math.Clamp((c + 409 * v + 128) >> 8, 0, 255);
                        int g = Math.Clamp((c - 100 * u - 208 * v + 128) >> 8, 0, 255);
                        int b = Math.Clamp((c + 516 * u + 128) >> 8, 0, 255);

                        int di = dx * 4;
                        int invA = 255 - a;
                        dstRow[di]     = (byte)((dstRow[di] * invA + b * a) / 255);
                        dstRow[di + 1] = (byte)((dstRow[di + 1] * invA + g * a) / 255);
                        dstRow[di + 2] = (byte)((dstRow[di + 2] * invA + r * a) / 255);
                        dstRow[di + 3] = (byte)Math.Min(255, dstRow[di + 3] + a);
                    }
                }
            }
        }

        private static unsafe void BlendScaledRegionUyvy(byte* uyvyBuffer, int offsetX, int offsetY, int dstW, int dstH, int srcW, int srcH, byte[] yArr, byte[] uArr, byte[] vArr, byte[] aArr, double opacityPercent)
        {
            if (dstW <= 1 || dstH <= 0 || srcW <= 0 || srcH <= 0) return;
            int opScale = (int)Math.Round(Math.Clamp(opacityPercent, 0.0, 100.0) * 2.55);
            if (opScale <= 0) return;

            int dstY0 = Math.Max(0, offsetY);
            int dstY1 = Math.Min(1080, offsetY + dstH);
            int dstX0 = Math.Max(0, offsetX) & ~1;
            int dstX1 = Math.Min(1920, offsetX + dstW) & ~1;
            if (dstY0 >= dstY1 || dstX0 >= dstX1) return;

            double invX = (double)srcW / dstW;
            double invY = (double)srcH / dstH;
            int maxSx = srcW - 1;
            int maxSy = srcH - 1;

            fixed (byte* pY = yArr, pU = uArr, pV = vArr, pA = aArr)
            {
                for (int dy = dstY0; dy < dstY1; dy++)
                {
                    int sy = Math.Clamp((int)((dy - offsetY) * invY), 0, maxSy);
                    byte* dstRow = uyvyBuffer + dy * 1920 * 2;
                    int srcRowOff = sy * srcW;
                    for (int dx = dstX0; dx + 1 < dstX1; dx += 2)
                    {
                        int sx0 = Math.Clamp((int)((dx - offsetX) * invX), 0, maxSx);
                        int sx1 = Math.Clamp((int)((dx + 1 - offsetX) * invX), 0, maxSx);
                        int i0 = srcRowOff + sx0;
                        int i1 = srcRowOff + sx1;
                        int a0 = (pA[i0] * opScale) >> 8;
                        int a1 = (pA[i1] * opScale) >> 8;
                        if ((a0 | a1) == 0) continue;

                        int di = dx * 2;
                        int aAvg = (a0 + a1) >> 1;
                        if (a0 > 0) dstRow[di + 1] = (byte)((dstRow[di + 1] * (255 - a0) + pY[i0] * a0) / 255);
                        if (a1 > 0) dstRow[di + 3] = (byte)((dstRow[di + 3] * (255 - a1) + pY[i1] * a1) / 255);
                        if (aAvg > 0)
                        {
                            int uSrc = (pU[i0] + pU[i1]) >> 1;
                            int vSrc = (pV[i0] + pV[i1]) >> 1;
                            dstRow[di] = (byte)((dstRow[di] * (255 - aAvg) + uSrc * aAvg) / 255);
                            dstRow[di + 2] = (byte)((dstRow[di + 2] * (255 - aAvg) + vSrc * aAvg) / 255);
                        }
                    }
                }
            }
        }

        private static unsafe void BlendScaledRegionBgra(byte* bgraPtr, int offsetX, int offsetY, int dstW, int dstH, int srcW, int srcH, byte[] yArr, byte[] uArr, byte[] vArr, byte[] aArr, double opacityPercent)
        {
            if (dstW <= 0 || dstH <= 0 || srcW <= 0 || srcH <= 0) return;
            int opScale = (int)Math.Round(Math.Clamp(opacityPercent, 0.0, 100.0) * 2.55);
            if (opScale <= 0) return;

            int dstY0 = Math.Max(0, offsetY);
            int dstY1 = Math.Min(1080, offsetY + dstH);
            int dstX0 = Math.Max(0, offsetX);
            int dstX1 = Math.Min(1920, offsetX + dstW);
            if (dstY0 >= dstY1 || dstX0 >= dstX1) return;

            double invX = (double)srcW / dstW;
            double invY = (double)srcH / dstH;
            int maxSx = srcW - 1;
            int maxSy = srcH - 1;

            fixed (byte* pY = yArr, pU = uArr, pV = vArr, pA = aArr)
            {
                for (int dy = dstY0; dy < dstY1; dy++)
                {
                    int sy = Math.Clamp((int)((dy - offsetY) * invY), 0, maxSy);
                    byte* dstRow = bgraPtr + dy * 1920 * 4;
                    int srcRowOff = sy * srcW;
                    for (int dx = dstX0; dx < dstX1; dx++)
                    {
                        int sx = Math.Clamp((int)((dx - offsetX) * invX), 0, maxSx);
                        int i0 = srcRowOff + sx;
                        int a = (pA[i0] * opScale) >> 8;
                        if (a == 0) continue;

                        int yv = pY[i0] - 16;
                        int u = pU[i0] - 128;
                        int v = pV[i0] - 128;
                        int c = 298 * yv;
                        int r = Math.Clamp((c + 409 * v + 128) >> 8, 0, 255);
                        int g = Math.Clamp((c - 100 * u - 208 * v + 128) >> 8, 0, 255);
                        int b = Math.Clamp((c + 516 * u + 128) >> 8, 0, 255);

                        int di = dx * 4;
                        int invA = 255 - a;
                        dstRow[di]     = (byte)((dstRow[di] * invA + b * a) / 255);
                        dstRow[di + 1] = (byte)((dstRow[di + 1] * invA + g * a) / 255);
                        dstRow[di + 2] = (byte)((dstRow[di + 2] * invA + r * a) / 255);
                        dstRow[di + 3] = (byte)Math.Min(255, dstRow[di + 3] + a);
                    }
                }
            }
        }

        private static unsafe void BlendRotatedScaledRegionUyvy(byte* uyvyBuffer, double offsetX, double offsetY, double dstW, double dstH, double angleDeg, int srcW, int srcH, byte[] yArr, byte[] uArr, byte[] vArr, byte[] aArr, double opacityPercent)
        {
            if (dstW <= 1 || dstH <= 1 || srcW <= 0 || srcH <= 0) return;
            int opScale = (int)Math.Round(Math.Clamp(opacityPercent, 0.0, 100.0) * 2.55);
            if (opScale <= 0) return;

            double cx = offsetX + dstW * 0.5;
            double cy = offsetY + dstH * 0.5;
            double rad = angleDeg * Math.PI / 180.0;
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);
            double halfW = dstW * 0.5;
            double halfH = dstH * 0.5;
            double boundHalfW = Math.Abs(halfW * cos) + Math.Abs(halfH * sin) + 2.0;
            double boundHalfH = Math.Abs(halfW * sin) + Math.Abs(halfH * cos) + 2.0;

            int dstY0 = Math.Max(0, (int)Math.Floor(cy - boundHalfH));
            int dstY1 = Math.Min(1080, (int)Math.Ceiling(cy + boundHalfH));
            int dstX0 = Math.Max(0, (int)Math.Floor(cx - boundHalfW)) & ~1;
            int dstX1 = Math.Min(1920, (int)Math.Ceiling(cx + boundHalfW)) & ~1;
            if (dstY0 >= dstY1 || dstX0 >= dstX1) return;

            double invX = srcW / dstW;
            double invY = srcH / dstH;
            double srcHalfW = srcW * 0.5;
            double srcHalfH = srcH * 0.5;

            fixed (byte* pY = yArr, pU = uArr, pV = vArr, pA = aArr)
            {
                for (int dy = dstY0; dy < dstY1; dy++)
                {
                    double relY = dy - cy;
                    byte* dstRow = uyvyBuffer + dy * 1920 * 2;
                    for (int dx = dstX0; dx + 1 < dstX1; dx += 2)
                    {
                        double relX0 = dx - cx;
                        int sx0 = (int)((relX0 * cos + relY * sin) * invX + srcHalfW);
                        int sy0 = (int)((-relX0 * sin + relY * cos) * invY + srcHalfH);

                        double relX1 = relX0 + 1.0;
                        int sx1 = (int)((relX1 * cos + relY * sin) * invX + srcHalfW);
                        int sy1 = (int)((-relX1 * sin + relY * cos) * invY + srcHalfH);

                        bool in0 = (uint)sx0 < (uint)srcW && (uint)sy0 < (uint)srcH;
                        bool in1 = (uint)sx1 < (uint)srcW && (uint)sy1 < (uint)srcH;
                        if (!in0 && !in1) continue;

                        int i0 = in0 ? (sy0 * srcW + sx0) : 0;
                        int i1 = in1 ? (sy1 * srcW + sx1) : 0;
                        int a0 = in0 ? ((pA[i0] * opScale) >> 8) : 0;
                        int a1 = in1 ? ((pA[i1] * opScale) >> 8) : 0;
                        if ((a0 | a1) == 0) continue;

                        int di = dx * 2;
                        int aAvg = (a0 + a1) >> 1;
                        if (a0 > 0) dstRow[di + 1] = (byte)((dstRow[di + 1] * (255 - a0) + pY[i0] * a0) / 255);
                        if (a1 > 0) dstRow[di + 3] = (byte)((dstRow[di + 3] * (255 - a1) + pY[i1] * a1) / 255);
                        if (aAvg > 0)
                        {
                            int uSrc = (a0 > 0 && a1 > 0) ? ((pU[i0] + pU[i1]) >> 1) : (a0 > 0 ? pU[i0] : pU[i1]);
                            int vSrc = (a0 > 0 && a1 > 0) ? ((pV[i0] + pV[i1]) >> 1) : (a0 > 0 ? pV[i0] : pV[i1]);
                            dstRow[di] = (byte)((dstRow[di] * (255 - aAvg) + uSrc * aAvg) / 255);
                            dstRow[di + 2] = (byte)((dstRow[di + 2] * (255 - aAvg) + vSrc * aAvg) / 255);
                        }
                    }
                }
            }
        }

        private static unsafe void BlendRotatedScaledRegionBgra(byte* bgraPtr, double offsetX, double offsetY, double dstW, double dstH, double angleDeg, int srcW, int srcH, byte[] yArr, byte[] uArr, byte[] vArr, byte[] aArr, double opacityPercent)
        {
            if (dstW <= 1 || dstH <= 1 || srcW <= 0 || srcH <= 0) return;
            int opScale = (int)Math.Round(Math.Clamp(opacityPercent, 0.0, 100.0) * 2.55);
            if (opScale <= 0) return;

            double cx = offsetX + dstW * 0.5;
            double cy = offsetY + dstH * 0.5;
            double rad = angleDeg * Math.PI / 180.0;
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);
            double halfW = dstW * 0.5;
            double halfH = dstH * 0.5;
            double boundHalfW = Math.Abs(halfW * cos) + Math.Abs(halfH * sin) + 2.0;
            double boundHalfH = Math.Abs(halfW * sin) + Math.Abs(halfH * cos) + 2.0;

            int dstY0 = Math.Max(0, (int)Math.Floor(cy - boundHalfH));
            int dstY1 = Math.Min(1080, (int)Math.Ceiling(cy + boundHalfH));
            int dstX0 = Math.Max(0, (int)Math.Floor(cx - boundHalfW));
            int dstX1 = Math.Min(1920, (int)Math.Ceiling(cx + boundHalfW));
            if (dstY0 >= dstY1 || dstX0 >= dstX1) return;

            double invX = srcW / dstW;
            double invY = srcH / dstH;
            double srcHalfW = srcW * 0.5;
            double srcHalfH = srcH * 0.5;

            fixed (byte* pY = yArr, pU = uArr, pV = vArr, pA = aArr)
            {
                for (int dy = dstY0; dy < dstY1; dy++)
                {
                    double relY = dy - cy;
                    byte* dstRow = bgraPtr + dy * 1920 * 4;
                    for (int dx = dstX0; dx < dstX1; dx++)
                    {
                        double relX = dx - cx;
                        int sx = (int)((relX * cos + relY * sin) * invX + srcHalfW);
                        int sy = (int)((-relX * sin + relY * cos) * invY + srcHalfH);
                        if ((uint)sx >= (uint)srcW || (uint)sy >= (uint)srcH) continue;

                        int i0 = sy * srcW + sx;
                        int a = (pA[i0] * opScale) >> 8;
                        if (a == 0) continue;

                        int yv = pY[i0] - 16;
                        int u = pU[i0] - 128;
                        int v = pV[i0] - 128;
                        int c = 298 * yv;
                        int r = Math.Clamp((c + 409 * v + 128) >> 8, 0, 255);
                        int g = Math.Clamp((c - 100 * u - 208 * v + 128) >> 8, 0, 255);
                        int b = Math.Clamp((c + 516 * u + 128) >> 8, 0, 255);

                        int di = dx * 4;
                        int invA = 255 - a;
                        dstRow[di]     = (byte)((dstRow[di] * invA + b * a) / 255);
                        dstRow[di + 1] = (byte)((dstRow[di + 1] * invA + g * a) / 255);
                        dstRow[di + 2] = (byte)((dstRow[di + 2] * invA + r * a) / 255);
                        dstRow[di + 3] = (byte)Math.Min(255, dstRow[di + 3] + a);
                    }
                }
            }
        }

        private static unsafe void BlendLocalCgAnimatedUyvy(byte* uyvyBuffer)
        {
            var layers = ActiveLocalCgLayers;
            for (int i = 0; i < layers.Length; i++)
                BlendSingleLocalCgLayerUyvy(uyvyBuffer, layers[i]);
        }

        private static unsafe void BlendSingleLocalCgLayerUyvy(byte* uyvyBuffer, LocalCgLiveLayer layer)
        {
            if (layer.IsRoller || layer.IsCrawl)
            {
                int ox = 0, oy = 0;
                double fadeOp, staticOp;
                bool vis;
                if (layer.IsCrawl)
                    (ox, fadeOp, staticOp, vis) = layer.EvaluateCrawl(Stopwatch.GetTimestamp());
                else
                    (oy, fadeOp, staticOp, vis) = layer.EvaluateRoller(Stopwatch.GetTimestamp());
                if (!vis) return;
                var backCg = layer.RollerStaticBackOverlay;
                if (backCg != null && staticOp > 0.001)
                    BlendShiftedRegionUyvy(uyvyBuffer, 0, 0, backCg.Width, backCg.Height, backCg.Y, backCg.U, backCg.V, backCg.A, LocalCgOpacityPercent * staticOp);
                var rcg = layer.Overlay;
                if (rcg != null && rcg.Width > 0 && rcg.Height > 0 && fadeOp > 0.001)
                    BlendShiftedRegionUyvy(uyvyBuffer, ox, oy, rcg.Width, rcg.Height, rcg.Y, rcg.U, rcg.V, rcg.A, LocalCgOpacityPercent * fadeOp);
                var frontCg = layer.RollerStaticFrontOverlay;
                if (frontCg != null && staticOp > 0.001)
                    BlendShiftedRegionUyvy(uyvyBuffer, 0, 0, frontCg.Width, frontCg.Height, frontCg.Y, frontCg.U, frontCg.V, frontCg.A, LocalCgOpacityPercent * staticOp);
                return;
            }

            var elems = layer.Elements;
            if (elems != null && elems.Length > 0)
            {
                long now = Stopwatch.GetTimestamp();
                double op = LocalCgOpacityPercent;
                if (layer.HasTimeline)
                {
                    var (tMs, fadeMul, vis) = LocalCgTimeline.EvaluateOnAirTime(
                        layer.TargetOn, Interlocked.Read(ref layer.AnimStartTicks), now,
                        layer.TimelineDurationMs, layer.TimelineHoldMs, layer.TimelineLoop, layer.TimelineLastInMs, layer.TimelineLoopStartMs);
                    if (layer.TargetOn) layer.TimelineLastInMs = tMs;
                    if (!vis || fadeMul <= 0.001) return;

                    for (int i = 0; i < elems.Length; i++)
                    {
                        var el = elems[i];
                        var (_, slideIdx) = el.Evaluate(layer, now);
                        var cg = el.SlideOverlays[Math.Clamp(slideIdx, 0, el.SlideOverlays.Length - 1)];
                        if (cg == null || cg.Width <= 0 || cg.Height <= 0) continue;

                        if (el.Keyframes != null && el.Keyframes.Length > 0)
                        {
                            var poseNow = LocalCgTimeline.EvaluatePose(el.Keyframes, el.BaseX, el.BaseY, el.BaseW, el.BaseH, el.BaseRotationDeg, el.BaseOpacity, tMs);
                            double effOp = op * Math.Clamp(poseNow.Opacity / Math.Max(0.05, el.BaseOpacity), 0.0, 1.5) * fadeMul;
                            if (effOp <= 0.1) continue;

                            int blurSamples = 1;
                            CgElementPose posePrev = poseNow;
                            if (layer.TimelineMotionBlur && tMs > 1.0)
                            {
                                posePrev = LocalCgTimeline.EvaluatePose(el.Keyframes, el.BaseX, el.BaseY, el.BaseW, el.BaseH, el.BaseRotationDeg, el.BaseOpacity, Math.Max(0.0, tMs - LocalCgTimeline.MotionBlurShutterMs));
                                blurSamples = LocalCgTimeline.GetMotionBlurSampleCount(in posePrev, in poseNow);
                            }

                            if (blurSamples > 1)
                            {
                                var weights = LocalCgTimeline.GetMotionBlurWeights(blurSamples);
                                double clampedTotalOp = Math.Clamp(effOp, 0.0, 100.0);
                                for (int s = 0; s < blurSamples; s++)
                                {
                                    double frac = (double)s / (blurSamples - 1);
                                    var sp = s == 0 ? posePrev : (s == blurSamples - 1 ? poseNow : LocalCgTimeline.EvaluatePose(el.Keyframes, el.BaseX, el.BaseY, el.BaseW, el.BaseH, el.BaseRotationDeg, el.BaseOpacity, Math.Max(0.0, tMs - LocalCgTimeline.MotionBlurShutterMs * (1.0 - frac))));
                                    double passOp = LocalCgTimeline.ComputeMotionBlurPassOpacity(clampedTotalOp, weights[s]);
                                    if (passOp > 0.1)
                                        BlendTimelinePoseUyvy(uyvyBuffer, el, cg, in sp, passOp);
                                }
                            }
                            else
                            {
                                BlendTimelinePoseUyvy(uyvyBuffer, el, cg, in poseNow, Math.Clamp(effOp, 0.0, 100.0));
                            }
                        }
                        else
                        {
                            BlendShiftedRegionUyvy(uyvyBuffer, el.OriginX, el.OriginY, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, op * fadeMul);
                        }
                    }
                    return;
                }

                long shutterTicks = (long)(LocalCgTimeline.MotionBlurShutterMs * Stopwatch.Frequency / 1000.0);
                for (int i = 0; i < elems.Length; i++)
                {
                    var el = elems[i];
                    var (p, slideIdx) = el.Evaluate(layer, now);
                    if (p <= 0.001) continue;
                    var cg = el.SlideOverlays[Math.Clamp(slideIdx, 0, el.SlideOverlays.Length - 1)];
                    if (cg == null || cg.Width <= 0 || cg.Height <= 0) continue;
                    double pPrev = (layer.TimelineMotionBlur && p > 0.001 && p < 0.999) ? el.Evaluate(layer, now - shutterTicks).Progress : p;
                    BlendRegionAnimatedUyvy(uyvyBuffer, cg, el.OriginX, el.OriginY, el.GetEffectiveAnim(el.IsAnimatingIn(layer)), p, op, pPrev);
                }
                return;
            }

            var pageCg = layer.Overlay;
            if (pageCg == null || pageCg.Width <= 0 || pageCg.Height <= 0) return;
            long nowPage = Stopwatch.GetTimestamp();
            double pageP = layer.GetProgress(nowPage);
            if (pageP <= 0.001) return;
            long pageShutterTicks = (long)(LocalCgTimeline.MotionBlurShutterMs * Stopwatch.Frequency / 1000.0);
            double pagePPrev = (layer.TimelineMotionBlur && pageP > 0.001 && pageP < 0.999) ? layer.GetProgress(nowPage - pageShutterTicks) : pageP;
            BlendRegionAnimatedUyvy(uyvyBuffer, pageCg, 0, 0, layer.GetEffectiveAnim(layer.TargetOn), pageP, LocalCgOpacityPercent, pagePPrev);
        }

        private static unsafe void BlendTimelinePoseUyvy(byte* uyvyBuffer, LocalCgElementLayer el, PreparedLogoOverlay cg, in CgElementPose pose, double clampedOp)
        {
            double scaleX = Math.Clamp(pose.W / Math.Max(8.0, el.BaseW), 0.02, 12.0);
            double scaleY = Math.Clamp(pose.H / Math.Max(8.0, el.BaseH), 0.02, 12.0);
            double deltaRot = pose.RotationDeg - el.BaseRotationDeg;
            if (Math.Abs(deltaRot) > 0.05)
            {
                double padX = el.BaseX - el.OriginX;
                double padY = el.BaseY - el.OriginY;
                BlendRotatedScaledRegionUyvy(uyvyBuffer, pose.X - padX * scaleX, pose.Y - padY * scaleY, cg.Width * scaleX, cg.Height * scaleY, deltaRot, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, clampedOp);
            }
            else if (Math.Abs(scaleX - 1.0) < 0.004 && Math.Abs(scaleY - 1.0) < 0.004)
            {
                int sx = el.OriginX + (int)Math.Round(pose.X - el.BaseX);
                int sy = el.OriginY + (int)Math.Round(pose.Y - el.BaseY);
                BlendShiftedRegionUyvy(uyvyBuffer, sx, sy, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, clampedOp);
            }
            else
            {
                double padX = el.BaseX - el.OriginX;
                double padY = el.BaseY - el.OriginY;
                int sx = (int)Math.Round(pose.X - padX * scaleX);
                int sy = (int)Math.Round(pose.Y - padY * scaleY);
                int dw = Math.Max(2, (int)Math.Round(cg.Width * scaleX));
                int dh = Math.Max(1, (int)Math.Round(cg.Height * scaleY));
                BlendScaledRegionUyvy(uyvyBuffer, sx, sy, dw, dh, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, clampedOp);
            }
        }

        private static unsafe void BlendRegionAnimatedUyvy(byte* uyvyBuffer, PreparedLogoOverlay cg, int baseX, int baseY, string anim, double p, double op, double pPrev = -1.0)
        {
            if (p >= 0.999 || string.Equals(anim, "None", StringComparison.OrdinalIgnoreCase))
            {
                BlendShiftedRegionUyvy(uyvyBuffer, baseX, baseY, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, op);
                return;
            }

            if (pPrev < 0.0) pPrev = p;
            double slideX = Math.Min(440.0, cg.Width * 0.6 + 80.0);
            double slideY = Math.Min(280.0, cg.Height * 0.6 + 64.0);

            switch (anim)
            {
                case "Fade":
                    BlendShiftedRegionUyvy(uyvyBuffer, baseX, baseY, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, op * p);
                    return;
                case "SlideLeft":
                case "SlideRight":
                case "SlideUp":
                case "SlideDown":
                {
                    bool horiz = anim == "SlideLeft" || anim == "SlideRight";
                    double dispPx = Math.Abs(p - pPrev) * (horiz ? slideX : slideY);
                    int samples = LocalCgTimeline.GetMotionBlurSampleCount(dispPx);
                    if (samples > 1)
                    {
                        var weights = LocalCgTimeline.GetMotionBlurWeights(samples);
                        double totalOp = op * p;
                        for (int s = 0; s < samples; s++)
                        {
                            double sp = pPrev + (p - pPrev) * ((double)s / (samples - 1));
                            int ox = anim == "SlideLeft" ? -(int)Math.Round((1.0 - sp) * slideX) : (anim == "SlideRight" ? (int)Math.Round((1.0 - sp) * slideX) : 0);
                            int oy = anim == "SlideUp" ? (int)Math.Round((1.0 - sp) * slideY) : (anim == "SlideDown" ? -(int)Math.Round((1.0 - sp) * slideY) : 0);
                            double passOp = LocalCgTimeline.ComputeMotionBlurPassOpacity(totalOp, weights[s]);
                            if (passOp > 0.1)
                                BlendShiftedRegionUyvy(uyvyBuffer, baseX + ox, baseY + oy, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, passOp);
                        }
                    }
                    else
                    {
                        int ox = anim == "SlideLeft" ? -(int)Math.Round((1.0 - p) * slideX) : (anim == "SlideRight" ? (int)Math.Round((1.0 - p) * slideX) : 0);
                        int oy = anim == "SlideUp" ? (int)Math.Round((1.0 - p) * slideY) : (anim == "SlideDown" ? -(int)Math.Round((1.0 - p) * slideY) : 0);
                        BlendShiftedRegionUyvy(uyvyBuffer, baseX + ox, baseY + oy, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, op * p);
                    }
                    return;
                }
                case "WipeLeft":
                case "WipeRight":
                {
                    double dispPx = Math.Abs(p - pPrev) * cg.Width;
                    int samples = LocalCgTimeline.GetMotionBlurSampleCount(dispPx);
                    if (samples > 1)
                    {
                        var weights = LocalCgTimeline.GetMotionBlurWeights(samples);
                        for (int s = 0; s < samples; s++)
                        {
                            double sp = pPrev + (p - pPrev) * ((double)s / (samples - 1));
                            double passOp = LocalCgTimeline.ComputeMotionBlurPassOpacity(op, weights[s]);
                            if (passOp <= 0.1) continue;
                            if (anim == "WipeLeft")
                                BlendShiftedRegionUyvy(uyvyBuffer, baseX, baseY, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, passOp, baseX, baseX + (int)Math.Round(cg.Width * sp));
                            else
                                BlendShiftedRegionUyvy(uyvyBuffer, baseX, baseY, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, passOp, baseX + (int)Math.Round(cg.Width * (1.0 - sp)), baseX + cg.Width);
                        }
                    }
                    else if (anim == "WipeLeft")
                        BlendShiftedRegionUyvy(uyvyBuffer, baseX, baseY, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, op, baseX, baseX + (int)Math.Round(cg.Width * p));
                    else
                        BlendShiftedRegionUyvy(uyvyBuffer, baseX, baseY, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, op, baseX + (int)Math.Round(cg.Width * (1.0 - p)), baseX + cg.Width);
                    return;
                }
                case "ZoomIn":
                {
                    double sc = 0.82 + 0.18 * p;
                    double invSc = 1.0 / sc;
                    int opScale = (int)Math.Round(Math.Clamp(op * p, 0.0, 100.0) * 2.55);
                    int w = cg.Width, h = cg.Height;
                    double cx = baseX + w * 0.5, cy = baseY + h * 0.5;
                    int y0 = Math.Max(0, baseY);
                    int y1 = Math.Min(1080, baseY + h);
                    int x0 = Math.Max(0, baseX) & ~1;
                    int x1 = Math.Min(1920, baseX + w) & ~1;
                    fixed (byte* pY = cg.Y, pU = cg.U, pV = cg.V, pA = cg.A)
                    {
                        for (int y = y0; y < y1; y++)
                        {
                            int sy = (int)((y - cy) * invSc + h * 0.5);
                            if (sy < 0 || sy >= h) continue;
                            byte* dstRow = uyvyBuffer + y * 1920 * 2;
                            int rowOff = sy * w;
                            for (int x = x0; x + 1 < x1; x += 2)
                            {
                                int sx0 = (int)((x - cx) * invSc + w * 0.5);
                                int sx1 = (int)((x + 1 - cx) * invSc + w * 0.5);
                                if (sx0 < 0 || sx0 >= w || sx1 < 0 || sx1 >= w) continue;
                                int i0 = rowOff + sx0;
                                int i1 = rowOff + sx1;
                                int a0 = (pA[i0] * opScale) >> 8;
                                int a1 = (pA[i1] * opScale) >> 8;
                                if ((a0 | a1) == 0) continue;
                                int di = x * 2;
                                int aAvg = (a0 + a1) >> 1;
                                if (a0 > 0) dstRow[di + 1] = (byte)((dstRow[di + 1] * (255 - a0) + pY[i0] * a0) / 255);
                                if (a1 > 0) dstRow[di + 3] = (byte)((dstRow[di + 3] * (255 - a1) + pY[i1] * a1) / 255);
                                if (aAvg > 0)
                                {
                                    int uSrc = (pU[i0] + pU[i1]) >> 1;
                                    int vSrc = (pV[i0] + pV[i1]) >> 1;
                                    dstRow[di] = (byte)((dstRow[di] * (255 - aAvg) + uSrc * aAvg) / 255);
                                    dstRow[di + 2] = (byte)((dstRow[di + 2] * (255 - aAvg) + vSrc * aAvg) / 255);
                                }
                            }
                        }
                    }
                    return;
                }
                default:
                    BlendShiftedRegionUyvy(uyvyBuffer, baseX, baseY, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, op * p);
                    return;
            }
        }

        private static unsafe void BlendLocalCgAnimatedBgra(byte* bgraPtr)
        {
            var layers = ActiveLocalCgLayers;
            for (int i = 0; i < layers.Length; i++)
                BlendSingleLocalCgLayerBgra(bgraPtr, layers[i]);
        }

        private static unsafe void BlendSingleLocalCgLayerBgra(byte* bgraPtr, LocalCgLiveLayer layer)
        {
            if (layer.IsRoller || layer.IsCrawl)
            {
                int ox = 0, oy = 0;
                double fadeOp, staticOp;
                bool vis;
                if (layer.IsCrawl)
                    (ox, fadeOp, staticOp, vis) = layer.EvaluateCrawl(Stopwatch.GetTimestamp());
                else
                    (oy, fadeOp, staticOp, vis) = layer.EvaluateRoller(Stopwatch.GetTimestamp());
                if (!vis) return;
                var backCg = layer.RollerStaticBackOverlay;
                if (backCg != null && staticOp > 0.001)
                    BlendShiftedRegionBgra(bgraPtr, 0, 0, backCg.Width, backCg.Height, backCg.Y, backCg.U, backCg.V, backCg.A, LocalCgOpacityPercent * staticOp);
                var rcg = layer.Overlay;
                if (rcg != null && rcg.Width > 0 && rcg.Height > 0 && fadeOp > 0.001)
                    BlendShiftedRegionBgra(bgraPtr, ox, oy, rcg.Width, rcg.Height, rcg.Y, rcg.U, rcg.V, rcg.A, LocalCgOpacityPercent * fadeOp);
                var frontCg = layer.RollerStaticFrontOverlay;
                if (frontCg != null && staticOp > 0.001)
                    BlendShiftedRegionBgra(bgraPtr, 0, 0, frontCg.Width, frontCg.Height, frontCg.Y, frontCg.U, frontCg.V, frontCg.A, LocalCgOpacityPercent * staticOp);
                return;
            }

            var elems = layer.Elements;
            if (elems != null && elems.Length > 0)
            {
                long now = Stopwatch.GetTimestamp();
                double op = LocalCgOpacityPercent;
                if (layer.HasTimeline)
                {
                    var (tMs, fadeMul, vis) = LocalCgTimeline.EvaluateOnAirTime(
                        layer.TargetOn, Interlocked.Read(ref layer.AnimStartTicks), now,
                        layer.TimelineDurationMs, layer.TimelineHoldMs, layer.TimelineLoop, layer.TimelineLastInMs, layer.TimelineLoopStartMs);
                    if (layer.TargetOn) layer.TimelineLastInMs = tMs;
                    if (!vis || fadeMul <= 0.001) return;

                    for (int i = 0; i < elems.Length; i++)
                    {
                        var el = elems[i];
                        var (_, slideIdx) = el.Evaluate(layer, now);
                        var cg = el.SlideOverlays[Math.Clamp(slideIdx, 0, el.SlideOverlays.Length - 1)];
                        if (cg == null || cg.Width <= 0 || cg.Height <= 0) continue;

                        if (el.Keyframes != null && el.Keyframes.Length > 0)
                        {
                            var poseNow = LocalCgTimeline.EvaluatePose(el.Keyframes, el.BaseX, el.BaseY, el.BaseW, el.BaseH, el.BaseRotationDeg, el.BaseOpacity, tMs);
                            double effOp = op * Math.Clamp(poseNow.Opacity / Math.Max(0.05, el.BaseOpacity), 0.0, 1.5) * fadeMul;
                            if (effOp <= 0.1) continue;

                            int blurSamples = 1;
                            CgElementPose posePrev = poseNow;
                            if (layer.TimelineMotionBlur && tMs > 1.0)
                            {
                                posePrev = LocalCgTimeline.EvaluatePose(el.Keyframes, el.BaseX, el.BaseY, el.BaseW, el.BaseH, el.BaseRotationDeg, el.BaseOpacity, Math.Max(0.0, tMs - LocalCgTimeline.MotionBlurShutterMs));
                                blurSamples = LocalCgTimeline.GetMotionBlurSampleCount(in posePrev, in poseNow);
                            }

                            if (blurSamples > 1)
                            {
                                var weights = LocalCgTimeline.GetMotionBlurWeights(blurSamples);
                                double clampedTotalOp = Math.Clamp(effOp, 0.0, 100.0);
                                for (int s = 0; s < blurSamples; s++)
                                {
                                    double frac = (double)s / (blurSamples - 1);
                                    var sp = s == 0 ? posePrev : (s == blurSamples - 1 ? poseNow : LocalCgTimeline.EvaluatePose(el.Keyframes, el.BaseX, el.BaseY, el.BaseW, el.BaseH, el.BaseRotationDeg, el.BaseOpacity, Math.Max(0.0, tMs - LocalCgTimeline.MotionBlurShutterMs * (1.0 - frac))));
                                    double passOp = LocalCgTimeline.ComputeMotionBlurPassOpacity(clampedTotalOp, weights[s]);
                                    if (passOp > 0.1)
                                        BlendTimelinePoseBgra(bgraPtr, el, cg, in sp, passOp);
                                }
                            }
                            else
                            {
                                BlendTimelinePoseBgra(bgraPtr, el, cg, in poseNow, Math.Clamp(effOp, 0.0, 100.0));
                            }
                        }
                        else
                        {
                            BlendShiftedRegionBgra(bgraPtr, el.OriginX, el.OriginY, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, op * fadeMul);
                        }
                    }
                    return;
                }

                long shutterTicks = (long)(LocalCgTimeline.MotionBlurShutterMs * Stopwatch.Frequency / 1000.0);
                for (int i = 0; i < elems.Length; i++)
                {
                    var el = elems[i];
                    var (p, slideIdx) = el.Evaluate(layer, now);
                    if (p <= 0.001) continue;
                    var cg = el.SlideOverlays[Math.Clamp(slideIdx, 0, el.SlideOverlays.Length - 1)];
                    if (cg == null || cg.Width <= 0 || cg.Height <= 0) continue;
                    double pPrev = (layer.TimelineMotionBlur && p > 0.001 && p < 0.999) ? el.Evaluate(layer, now - shutterTicks).Progress : p;
                    BlendRegionAnimatedBgra(bgraPtr, cg, el.OriginX, el.OriginY, el.GetEffectiveAnim(el.IsAnimatingIn(layer)), p, op, pPrev);
                }
                return;
            }

            var pageCg = layer.Overlay;
            if (pageCg == null || pageCg.Width <= 0 || pageCg.Height <= 0) return;
            long nowPage = Stopwatch.GetTimestamp();
            double pageP = layer.GetProgress(nowPage);
            if (pageP <= 0.001) return;
            long pageShutterTicks = (long)(LocalCgTimeline.MotionBlurShutterMs * Stopwatch.Frequency / 1000.0);
            double pagePPrev = (layer.TimelineMotionBlur && pageP > 0.001 && pageP < 0.999) ? layer.GetProgress(nowPage - pageShutterTicks) : pageP;
            BlendRegionAnimatedBgra(bgraPtr, pageCg, 0, 0, layer.GetEffectiveAnim(layer.TargetOn), pageP, LocalCgOpacityPercent, pagePPrev);
        }

        private static unsafe void BlendTimelinePoseBgra(byte* bgraPtr, LocalCgElementLayer el, PreparedLogoOverlay cg, in CgElementPose pose, double clampedOp)
        {
            double scaleX = Math.Clamp(pose.W / Math.Max(8.0, el.BaseW), 0.02, 12.0);
            double scaleY = Math.Clamp(pose.H / Math.Max(8.0, el.BaseH), 0.02, 12.0);
            double deltaRot = pose.RotationDeg - el.BaseRotationDeg;
            if (Math.Abs(deltaRot) > 0.05)
            {
                double padX = el.BaseX - el.OriginX;
                double padY = el.BaseY - el.OriginY;
                BlendRotatedScaledRegionBgra(bgraPtr, pose.X - padX * scaleX, pose.Y - padY * scaleY, cg.Width * scaleX, cg.Height * scaleY, deltaRot, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, clampedOp);
            }
            else if (Math.Abs(scaleX - 1.0) < 0.004 && Math.Abs(scaleY - 1.0) < 0.004)
            {
                int sx = el.OriginX + (int)Math.Round(pose.X - el.BaseX);
                int sy = el.OriginY + (int)Math.Round(pose.Y - el.BaseY);
                BlendShiftedRegionBgra(bgraPtr, sx, sy, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, clampedOp);
            }
            else
            {
                double padX = el.BaseX - el.OriginX;
                double padY = el.BaseY - el.OriginY;
                int sx = (int)Math.Round(pose.X - padX * scaleX);
                int sy = (int)Math.Round(pose.Y - padY * scaleY);
                int dw = Math.Max(1, (int)Math.Round(cg.Width * scaleX));
                int dh = Math.Max(1, (int)Math.Round(cg.Height * scaleY));
                BlendScaledRegionBgra(bgraPtr, sx, sy, dw, dh, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, clampedOp);
            }
        }

        private static unsafe void BlendRegionAnimatedBgra(byte* bgraPtr, PreparedLogoOverlay cg, int baseX, int baseY, string anim, double p, double op, double pPrev = -1.0)
        {
            if (p >= 0.999 || string.Equals(anim, "None", StringComparison.OrdinalIgnoreCase))
            {
                BlendShiftedRegionBgra(bgraPtr, baseX, baseY, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, op);
                return;
            }

            if (pPrev < 0.0) pPrev = p;
            if (anim == "WipeLeft" || anim == "WipeRight")
            {
                double dispPx = Math.Abs(p - pPrev) * cg.Width;
                int samples = LocalCgTimeline.GetMotionBlurSampleCount(dispPx);
                if (samples > 1)
                {
                    var weights = LocalCgTimeline.GetMotionBlurWeights(samples);
                    for (int s = 0; s < samples; s++)
                    {
                        double sp = pPrev + (p - pPrev) * ((double)s / (samples - 1));
                        double passOp = LocalCgTimeline.ComputeMotionBlurPassOpacity(op, weights[s]);
                        if (passOp <= 0.1) continue;
                        if (anim == "WipeLeft")
                            BlendShiftedRegionBgra(bgraPtr, baseX, baseY, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, passOp, baseX, baseX + (int)Math.Round(cg.Width * sp));
                        else
                            BlendShiftedRegionBgra(bgraPtr, baseX, baseY, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, passOp, baseX + (int)Math.Round(cg.Width * (1.0 - sp)), baseX + cg.Width);
                    }
                }
                else if (anim == "WipeLeft")
                    BlendShiftedRegionBgra(bgraPtr, baseX, baseY, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, op, baseX, baseX + (int)Math.Round(cg.Width * p));
                else
                    BlendShiftedRegionBgra(bgraPtr, baseX, baseY, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, op, baseX + (int)Math.Round(cg.Width * (1.0 - p)), baseX + cg.Width);
                return;
            }

            double slideX = Math.Min(440.0, cg.Width * 0.6 + 80.0);
            double slideY = Math.Min(280.0, cg.Height * 0.6 + 64.0);
            if (anim == "SlideLeft" || anim == "SlideRight" || anim == "SlideUp" || anim == "SlideDown")
            {
                bool horiz = anim == "SlideLeft" || anim == "SlideRight";
                double dispPx = Math.Abs(p - pPrev) * (horiz ? slideX : slideY);
                int samples = LocalCgTimeline.GetMotionBlurSampleCount(dispPx);
                if (samples > 1)
                {
                    var weights = LocalCgTimeline.GetMotionBlurWeights(samples);
                    double totalOp = op * p;
                    for (int s = 0; s < samples; s++)
                    {
                        double sp = pPrev + (p - pPrev) * ((double)s / (samples - 1));
                        int ox = anim == "SlideLeft" ? -(int)Math.Round((1.0 - sp) * slideX) : (anim == "SlideRight" ? (int)Math.Round((1.0 - sp) * slideX) : 0);
                        int oy = anim == "SlideUp" ? (int)Math.Round((1.0 - sp) * slideY) : (anim == "SlideDown" ? -(int)Math.Round((1.0 - sp) * slideY) : 0);
                        double passOp = LocalCgTimeline.ComputeMotionBlurPassOpacity(totalOp, weights[s]);
                        if (passOp > 0.1)
                            BlendShiftedRegionBgra(bgraPtr, baseX + ox, baseY + oy, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, passOp);
                    }
                    return;
                }
            }
            int ox0 = 0, oy0 = 0;
            if (anim == "SlideLeft") ox0 = -(int)Math.Round((1.0 - p) * slideX);
            else if (anim == "SlideRight") ox0 = (int)Math.Round((1.0 - p) * slideX);
            else if (anim == "SlideUp") oy0 = (int)Math.Round((1.0 - p) * slideY);
            else if (anim == "SlideDown") oy0 = -(int)Math.Round((1.0 - p) * slideY);
            BlendShiftedRegionBgra(bgraPtr, baseX + ox0, baseY + oy0, cg.Width, cg.Height, cg.Y, cg.U, cg.V, cg.A, op * p);
        }

        private static TimeSpan GetDelayToNextSecondBoundary()
        {
            int ms = 1000 - DateTime.Now.Millisecond + 15;
            if (ms < 25) ms += 1000;
            return TimeSpan.FromMilliseconds(ms);
        }

        private bool RefreshClockElementsOnly(CgPage page, LocalCgLiveLayer layer)
        {
            if (page.IsRoller || layer.Elements == null)
            {
                RenderAndStorePageLayer(page);
                return true;
            }

            bool updated = false;
            var elemLayers = layer.Elements;
            foreach (var el in page.Elements)
            {
                if (!el.Visible || (!string.Equals(el.Kind, "Clock", StringComparison.OrdinalIgnoreCase) &&
                                    !string.Equals(el.Kind, "Timer", StringComparison.OrdinalIgnoreCase))) continue;
                var target = elemLayers.FirstOrDefault(x => x.ElementId == el.Id);
                if (target == null) continue;

                var (ebmp, eox, eoy) = LocalCgRenderer.RenderSingleElementTight(el, null, page);
                using (ebmp)
                {
                    var ov = BakePreparedLogoOverlay(ebmp, ebmp.Width, ebmp.Height);
                    var prev = LocalCgRenderer.ToWpfBitmapSource(ebmp);
                    target.OriginX = eox;
                    target.OriginY = eoy;
                    target.Width = ebmp.Width;
                    target.Height = ebmp.Height;
                    if (target.SlideOverlays != null && target.SlideOverlays.Length > 0)
                        target.SlideOverlays[0] = ov;
                    if (target.SlidePreviews != null && target.SlidePreviews.Length > 0)
                        target.SlidePreviews[0] = prev;
                    updated = true;
                }
            }
            return updated;
        }

        private static string ComputeElementDataSignature(CgPage page, CgElement el)
        {
            bool vis = string.IsNullOrWhiteSpace(el.VisibleWhenColumn) || LocalCgDataBinder.IsColumnNonEmpty(page, el.VisibleWhenColumn);
            if (!vis) return "HIDDEN";

            string fill = LocalCgDataBinder.ResolveText(page, el.FillHex ?? "");
            string grad = LocalCgDataBinder.ResolveText(page, el.GradientHex ?? "");
            string border = LocalCgDataBinder.ResolveText(page, el.BorderHex ?? "");
            string textCol = LocalCgDataBinder.ResolveText(page, el.TextColorHex ?? "");
            string outCol = LocalCgDataBinder.ResolveText(page, el.OutlineColorHex ?? "");

            if (string.Equals(el.Kind, "Text", StringComparison.OrdinalIgnoreCase))
            {
                var slides = el.GetTextSlides();
                var sb = new System.Text.StringBuilder();
                sb.Append("T|").Append(fill).Append('|').Append(grad).Append('|').Append(border).Append('|').Append(textCol).Append('|').Append(outCol);
                for (int i = 0; i < slides.Length; i++)
                    sb.Append('\x1F').Append(LocalCgDataBinder.ResolveText(page, slides[i]));
                return sb.ToString();
            }
            if (string.Equals(el.Kind, "Image", StringComparison.OrdinalIgnoreCase))
            {
                string img = LocalCgDataBinder.ResolveText(page, el.ImagePath ?? "");
                int imgLen = (img.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || img.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    ? (LocalCgDataBinder.GetOrFetchImageBytes(img)?.Length ?? -1)
                    : 0;
                return $"I|{fill}|{grad}|{border}|{img}|{imgLen}";
            }
            return $"{el.Kind}|{fill}|{grad}|{border}|{textCol}|{outCol}";
        }

        private bool RefreshChangedDataElementsOnly(CgPage page, LocalCgLiveLayer layer)
        {
            if (page.IsRoller || layer.Elements == null)
            {
                RenderAndStorePageLayer(page);
                return true;
            }

            int visibleCount = page.Elements.Count(e => e.Visible);
            if (layer.Elements.Length != visibleCount)
            {
                RenderAndStorePageLayer(page);
                return true;
            }

            bool anyChanged = false;
            var elemLayers = layer.Elements;
            foreach (var el in page.Elements)
            {
                if (!el.Visible) continue;
                var target = elemLayers.FirstOrDefault(x => x.ElementId == el.Id);
                if (target == null)
                {
                    RenderAndStorePageLayer(page);
                    return true;
                }

                string sig = ComputeElementDataSignature(page, el);
                if (string.Equals(target.LastRenderSignature, sig, StringComparison.Ordinal))
                    continue;

                string[] slides = string.Equals(el.Kind, "Text", StringComparison.OrdinalIgnoreCase)
                    ? el.GetTextSlides()
                    : new[] { "" };
                var newOverlays = new PreparedLogoOverlay[slides.Length];
                var newPreviews = new System.Windows.Media.Imaging.BitmapSource[slides.Length];
                int ox = target.OriginX, oy = target.OriginY, bw = target.Width, bh = target.Height;

                for (int si = 0; si < slides.Length; si++)
                {
                    string? txtOverride = string.Equals(el.Kind, "Text", StringComparison.OrdinalIgnoreCase) ? slides[si] : null;
                    var (ebmp, eox, eoy) = LocalCgRenderer.RenderSingleElementTight(el, txtOverride, page);
                    using (ebmp)
                    {
                        ox = eox; oy = eoy; bw = ebmp.Width; bh = ebmp.Height;
                        newOverlays[si] = BakePreparedLogoOverlay(ebmp, bw, bh);
                        newPreviews[si] = LocalCgRenderer.ToWpfBitmapSource(ebmp);
                    }
                }

                target.OriginX = ox;
                target.OriginY = oy;
                target.Width = bw;
                target.Height = bh;
                target.SlideOverlays = newOverlays;
                target.SlidePreviews = newPreviews;
                target.LastRenderSignature = sig;
                anyChanged = true;
            }

            if (anyChanged && _localCgPages.Count > 0 &&
                _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)].Id == page.Id)
            {
                using var thumbBmp = LocalCgRenderer.RenderPageScaled(page, 480, 270);
                layer.PreviewSource = LocalCgRenderer.ToWpfBitmapSource(thumbBmp);
                if (PreviewLocalCgDedicated != null)
                    PreviewLocalCgDedicated.Source = layer.PreviewSource;
            }

            return anyChanged;
        }

        private void SyncLocalCgClockTimer()
        {
            bool needClock = false;
            if (_localCgPages.Count > 0 && _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)].HasLiveClock)
                needClock = true;
            if (!needClock)
            {
                foreach (var l in _localCgLayersById.Values)
                    if (l.TargetOn && l.HasLiveClock) { needClock = true; break; }
            }

            if (needClock && _localCgClockTimer == null)
            {
                _localCgClockTimer = new System.Windows.Threading.DispatcherTimer { Interval = GetDelayToNextSecondBoundary() };
                _localCgClockTimer.Tick += (_, __) =>
                {
                    if (_localCgClockTimer != null)
                        _localCgClockTimer.Interval = GetDelayToNextSecondBoundary();

                    if (_localCgPages.Count == 0) return;
                    var selectedPage = _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)];
                    bool updatedAny = false;
                    foreach (var p in _localCgPages)
                    {
                        if (!p.HasLiveClock) continue;
                        if (p.Id == selectedPage.Id || IsLocalCgPageOnAir(p.Id))
                        {
                            if (!_localCgLayersById.TryGetValue(p.Id, out var layer) || layer.Elements == null)
                                layer = RenderAndStorePageLayer(p);
                            else
                                RefreshClockElementsOnly(p, layer);

                            updatedAny = true;
                        }
                    }
                    if (updatedAny)
                    {
                        PublishActiveLocalCgLayers();
                        UpdateLocalCgPreviewVisual();
                    }
                };
                _localCgClockTimer.Start();
            }
            else if (!needClock && _localCgClockTimer != null)
            {
                _localCgClockTimer.Stop();
                _localCgClockTimer = null;
            }
        }

        private void RefreshLocalCgOnAirUi()
        {
            var selectedPage = _localCgPages.Count > 0
                ? _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)]
                : null;
            bool selectedOn = selectedPage != null && IsLocalCgPageOnAir(selectedPage.Id);
            int totalOn = GetLocalCgOnAirCount();

            if (BtnToggleLocalCg != null)
            {
                BtnToggleLocalCg.Content = selectedOn ? "● CG: ON" : "CG: OFF";
                BtnToggleLocalCg.Background = new System.Windows.Media.SolidColorBrush(selectedOn
                    ? System.Windows.Media.Color.FromRgb(0x2e, 0x7d, 0x32)
                    : System.Windows.Media.Color.FromRgb(0x42, 0x42, 0x42));
            }

            if (BdrLocalCgOnAir != null && PnlLocalCgOnAirList != null && TxtLocalCgOnAirHeader != null)
            {
                PnlLocalCgOnAirList.Children.Clear();
                if (totalOn == 0)
                {
                    BdrLocalCgOnAir.Visibility = Visibility.Collapsed;
                }
                else
                {
                    BdrLocalCgOnAir.Visibility = Visibility.Visible;
                    TxtLocalCgOnAirHeader.Text = $"● ON AIR ({totalOn})";
                    foreach (string id in _localCgLayerOrder)
                    {
                        if (!_localCgLayersById.TryGetValue(id, out var l) || !l.TargetOn) continue;
                        string pageId = id;
                        var pill = new System.Windows.Controls.Button
                        {
                            Content = $"● {l.PageName}  ✕",
                            Height = 20,
                            Padding = new Thickness(6, 0, 6, 0),
                            Margin = new Thickness(0, 0, 4, 3),
                            FontSize = 10,
                            FontWeight = FontWeights.SemiBold,
                            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 101, 52)),
                            Foreground = System.Windows.Media.Brushes.White,
                            BorderThickness = new Thickness(0),
                            Cursor = System.Windows.Input.Cursors.Hand,
                            ToolTip = $"Click to take '{l.PageName}' OFF air"
                        };
                        pill.Click += (_, __) => SetLocalCgPageActiveState(pageId, false);
                        PnlLocalCgOnAirList.Children.Add(pill);
                    }
                }
            }

            if (_localCgDesignerWindow != null && _localCgDesignerWindow.IsLoaded)
                _localCgDesignerWindow.SyncExternalOnAirState();

            RefreshLocalCgQuickTextAndDataUi(selectedPage);
            RefreshLocalCgThumbGrid(selectedPage?.Id);
        }

        private string _quickTextBuiltForPageId = "";
        private int _quickTextBuiltElemCount = -1;
        private bool _updatingQuickText = false;
        private readonly Dictionary<string, System.Windows.Media.Imaging.BitmapSource> _mainCgThumbCache = new();
        private readonly Dictionary<string, System.Windows.Controls.Image> _mainCgThumbImages = new();
        private System.Windows.Point _mainCgThumbDragStart;
        private int _mainCgThumbDragSrcIdx = -1;

        private void UpdateMainCgThumbInPlace(CgPage page)
        {
            if (PnlLocalCgThumbGrid == null) return;
            if (_mainCgThumbImages.Count != _localCgPages.Count || !_mainCgThumbImages.TryGetValue(page.Id, out var img))
            {
                RefreshLocalCgThumbGrid(page.Id);
                return;
            }
            using var tbmp = LocalCgRenderer.RenderPageScaled(page, 160, 90);
            var thumbSrc = LocalCgRenderer.ToWpfBitmapSource(tbmp);
            _mainCgThumbCache[page.Id] = thumbSrc;
            img.Source = thumbSrc;
        }

        private void RefreshLocalCgThumbGrid(string? dirtyPageId = null)
        {
            if (PnlLocalCgThumbGrid == null) return;
            if (!string.IsNullOrWhiteSpace(dirtyPageId))
                _mainCgThumbCache.Remove(dirtyPageId);

            PnlLocalCgThumbGrid.Children.Clear();
            _mainCgThumbImages.Clear();
            for (int i = 0; i < _localCgPages.Count; i++)
            {
                int pageIdx = i;
                var p = _localCgPages[i];
                bool isSelected = pageIdx == _activeLocalCgPageIndex;
                bool isLive = IsLocalCgPageOnAir(p.Id);

                if (!_mainCgThumbCache.TryGetValue(p.Id, out var thumbSrc))
                {
                    using var tbmp = LocalCgRenderer.RenderPageScaled(p, 160, 90);
                    thumbSrc = LocalCgRenderer.ToWpfBitmapSource(tbmp);
                    _mainCgThumbCache[p.Id] = thumbSrc;
                }

                var defaultBorder = new System.Windows.Media.SolidColorBrush(isLive
                    ? System.Windows.Media.Color.FromRgb(34, 197, 94)
                    : isSelected
                        ? System.Windows.Media.Color.FromRgb(56, 189, 248)
                        : System.Windows.Media.Color.FromRgb(51, 65, 85));

                var tile = new System.Windows.Controls.Border
                {
                    Width = 104,
                    Margin = new Thickness(0, 0, 5, 5),
                    Padding = new Thickness(2),
                    CornerRadius = new CornerRadius(4),
                    Background = new System.Windows.Media.SolidColorBrush(isSelected
                        ? System.Windows.Media.Color.FromRgb(30, 41, 59)
                        : System.Windows.Media.Color.FromRgb(15, 20, 32)),
                    BorderBrush = defaultBorder,
                    BorderThickness = new Thickness(isSelected || isLive ? 1.8 : 1),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    AllowDrop = true,
                    ToolTip = $"{p.Name}\nClick to select • Double-click to toggle ON/OFF AIR • Drag to reorder"
                };

                var sp = new System.Windows.Controls.StackPanel();
                var imgGrid = new System.Windows.Controls.Grid
                {
                    Width = 98,
                    Height = 55,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 26, 38)),
                    ClipToBounds = true
                };
                var thumbImg = new System.Windows.Controls.Image { Source = thumbSrc, Stretch = System.Windows.Media.Stretch.Uniform };
                _mainCgThumbImages[p.Id] = thumbImg;
                imgGrid.Children.Add(thumbImg);

                if (isLive)
                {
                    imgGrid.Children.Add(new System.Windows.Controls.Border
                    {
                        Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(220, 22, 163, 74)),
                        CornerRadius = new CornerRadius(2),
                        Padding = new Thickness(3, 0, 3, 0),
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(2),
                        Child = new System.Windows.Controls.TextBlock { Text = "● LIVE", FontSize = 7.5, FontWeight = FontWeights.Black, Foreground = System.Windows.Media.Brushes.White }
                    });
                }

                sp.Children.Add(imgGrid);
                sp.Children.Add(new System.Windows.Controls.TextBlock
                {
                    Text = p.Name,
                    FontSize = 9,
                    FontWeight = isSelected ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = isSelected ? System.Windows.Media.Brushes.White : System.Windows.Media.Brushes.LightGray,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(2, 2, 2, 0)
                });
                tile.Child = sp;

                tile.MouseLeftButtonDown += (_, e) =>
                {
                    _mainCgThumbDragStart = e.GetPosition(this);
                    _mainCgThumbDragSrcIdx = pageIdx;
                    _activeLocalCgPageIndex = pageIdx;
                    if (e.ClickCount >= 2)
                    {
                        _mainCgThumbDragSrcIdx = -1;
                        SetLocalCgPageActiveState(p.Id, !IsLocalCgPageOnAir(p.Id));
                        return;
                    }
                    RefreshLocalCgDropdown();
                    RebuildLocalCgOverlay();
                };
                tile.MouseMove += (_, e) =>
                {
                    if (e.LeftButton != System.Windows.Input.MouseButtonState.Pressed || _mainCgThumbDragSrcIdx != pageIdx) return;
                    var pos = e.GetPosition(this);
                    if (Math.Abs(pos.X - _mainCgThumbDragStart.X) > 8 || Math.Abs(pos.Y - _mainCgThumbDragStart.Y) > 8)
                    {
                        int srcIdx = _mainCgThumbDragSrcIdx;
                        _mainCgThumbDragSrcIdx = -1;
                        System.Windows.DragDrop.DoDragDrop(tile, new System.Windows.DataObject("MainLocalCgPageIndex", srcIdx), System.Windows.DragDropEffects.Move);
                    }
                };
                tile.DragOver += (_, e) =>
                {
                    if (e.Data.GetDataPresent("MainLocalCgPageIndex"))
                    {
                        e.Effects = System.Windows.DragDropEffects.Move;
                        tile.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(250, 204, 21));
                    }
                    else e.Effects = System.Windows.DragDropEffects.None;
                    e.Handled = true;
                };
                tile.DragLeave += (_, __) => tile.BorderBrush = defaultBorder;
                tile.Drop += (_, e) =>
                {
                    tile.BorderBrush = defaultBorder;
                    if (!e.Data.GetDataPresent("MainLocalCgPageIndex")) return;
                    int srcIdx = (int)e.Data.GetData("MainLocalCgPageIndex");
                    int dstIdx = pageIdx;
                    if (srcIdx < 0 || srcIdx >= _localCgPages.Count || dstIdx < 0 || dstIdx >= _localCgPages.Count || srcIdx == dstIdx) return;
                    var moved = _localCgPages[srcIdx];
                    _localCgPages.RemoveAt(srcIdx);
                    _localCgPages.Insert(dstIdx, moved);
                    _activeLocalCgPageIndex = dstIdx;
                    LocalCgStore.SavePages(_localCgPages);
                    RefreshLocalCgDropdown();
                    RebuildLocalCgOverlay();
                    e.Handled = true;
                };
                PnlLocalCgThumbGrid.Children.Add(tile);
            }
        }

        private void RefreshLocalCgQuickTextAndDataUi(CgPage? page)
        {
            // Roller / Crawl Pause / Resume / Restart bar
            if (BdrLocalCgRollerControls != null && BtnLocalCgRollerPause != null)
            {
                if (page != null && page.IsScrollingPage)
                {
                    BdrLocalCgRollerControls.Visibility = Visibility.Visible;
                    bool paused = IsLocalCgRollerPaused(page.Id);
                    BtnLocalCgRollerPause.Content = paused ? "▶ Resume" : "⏸ Pause";
                    BtnLocalCgRollerPause.Background = new System.Windows.Media.SolidColorBrush(paused
                        ? System.Windows.Media.Color.FromRgb(22, 163, 74)
                        : System.Windows.Media.Color.FromRgb(217, 119, 6));
                }
                else
                {
                    BdrLocalCgRollerControls.Visibility = Visibility.Collapsed;
                }
            }

            // Multi-Page step controls (only shown when selected page is a Multi-Page)
            if (BdrLocalCgMultiPageControls != null && PnlLocalCgStepButtons != null && TxtLocalCgMultiPagePos != null)
            {
                if (page != null && page.IsMultiPage)
                {
                    int stepCount = Math.Clamp(page.MultiPageStepCount, 2, 10);
                    int activeStep = Math.Clamp(page.ActiveStepIndex, 0, stepCount - 1);
                    BdrLocalCgMultiPageControls.Visibility = Visibility.Visible;
                    TxtLocalCgMultiPagePos.Text = $"{page.GetStepLabel(activeStep)} ({activeStep + 1} / {stepCount})";
                    PnlLocalCgStepButtons.Children.Clear();
                    for (int s = 0; s < stepCount; s++)
                    {
                        int stepIdx = s;
                        bool isCur = stepIdx == activeStep;
                        var btn = new System.Windows.Controls.Button
                        {
                            Content = (stepIdx + 1).ToString(),
                            MinWidth = 24,
                            Height = 22,
                            Padding = new Thickness(5, 0, 5, 0),
                            Margin = new Thickness(2, 1, 2, 1),
                            FontSize = 10.5,
                            FontWeight = isCur ? FontWeights.Black : FontWeights.SemiBold,
                            Background = new System.Windows.Media.SolidColorBrush(isCur
                                ? System.Windows.Media.Color.FromRgb(22, 163, 74)
                                : System.Windows.Media.Color.FromRgb(30, 41, 59)),
                            Foreground = System.Windows.Media.Brushes.White,
                            BorderThickness = new Thickness(0),
                            Cursor = System.Windows.Input.Cursors.Hand,
                            ToolTip = $"Switch to {page.GetStepLabel(stepIdx)}"
                        };
                        btn.Click += (_, __) => SetLocalCgMultiPageStep(page, stepIdx);
                        PnlLocalCgStepButtons.Children.Add(btn);
                    }
                }
                else
                {
                    BdrLocalCgMultiPageControls.Visibility = Visibility.Collapsed;
                }
            }

            // Data row stepper
            if (BdrLocalCgDataRow != null && TxtLocalCgDataRowPos != null)
            {
                if (page == null || string.IsNullOrWhiteSpace(page.DataSourcePathOrUrl))
                {
                    BdrLocalCgDataRow.Visibility = Visibility.Collapsed;
                    if (TxtLocalCgDataStatus != null) TxtLocalCgDataStatus.Visibility = Visibility.Collapsed;
                }
                else
                {
                    var tbl = LocalCgDataBinder.GetCached(page.DataSourcePathOrUrl);
                    LocalCgDataBinder.TriggerLoadInBackground(page.DataSourcePathOrUrl);
                    var dataStatus = LocalCgDataBinder.GetStatus(page.DataSourcePathOrUrl, out string lastErr);
                    BdrLocalCgDataRow.Visibility = Visibility.Visible;
                    int total = tbl?.Rows.Count ?? 0;
                    TxtLocalCgDataRowPos.Text = total > 0 ? $"{Math.Clamp(page.DataRowIndex, 0, total - 1) + 1} / {total}" : "0 / 0";
                    if (TxtLocalCgDataStatus != null)
                    {
                        if (dataStatus == CgDataStatus.Offline)
                        {
                            TxtLocalCgDataStatus.Text = total > 0 ? "⚠ Data offline (cached)" : "⚠ Data offline";
                            TxtLocalCgDataStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 113, 113));
                            TxtLocalCgDataStatus.ToolTip = string.IsNullOrWhiteSpace(lastErr) ? "Could not reach data source (retrying in 30s)" : lastErr;
                            TxtLocalCgDataStatus.Visibility = Visibility.Visible;
                        }
                        else if (dataStatus == CgDataStatus.Loading && total == 0)
                        {
                            TxtLocalCgDataStatus.Text = "Loading sheet...";
                            TxtLocalCgDataStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(251, 191, 36));
                            TxtLocalCgDataStatus.ToolTip = null;
                            TxtLocalCgDataStatus.Visibility = Visibility.Visible;
                        }
                        else
                        {
                            TxtLocalCgDataStatus.Visibility = Visibility.Collapsed;
                        }
                    }

                    // Populate row-jump dropdown & auto-advance field
                    if (CmbLocalCgDataRowJump != null)
                    {
                        _updatingLocalCgRowJump = true;
                        try
                        {
                            string sig = $"{page.Id}:{total}:{tbl?.Headers.FirstOrDefault()}";
                            if (!Equals(CmbLocalCgDataRowJump.Tag, sig))
                            {
                                CmbLocalCgDataRowJump.Items.Clear();
                                if (tbl != null && tbl.Rows.Count > 0)
                                {
                                    string firstCol = tbl.Headers.FirstOrDefault() ?? "";
                                    for (int ri = 0; ri < tbl.Rows.Count; ri++)
                                    {
                                        string lbl = !string.IsNullOrEmpty(firstCol) && tbl.Rows[ri].TryGetValue(firstCol, out var v) && !string.IsNullOrWhiteSpace(v)
                                            ? $"{ri + 1}: {v}"
                                            : $"Row {ri + 1}";
                                        CmbLocalCgDataRowJump.Items.Add(lbl);
                                    }
                                }
                                CmbLocalCgDataRowJump.Tag = sig;
                            }
                            if (total > 0)
                                CmbLocalCgDataRowJump.SelectedIndex = Math.Clamp(page.DataRowIndex, 0, total - 1);
                        }
                        finally { _updatingLocalCgRowJump = false; }
                    }
                    if (TxtLocalCgDataAutoSec != null && !TxtLocalCgDataAutoSec.IsKeyboardFocused)
                    {
                        TxtLocalCgDataAutoSec.Text = page.DataAutoAdvanceSec > 0 ? ((int)Math.Round(page.DataAutoAdvanceSec)).ToString() : "0";
                    }
                    if (CmbLocalCgDataRefresh != null)
                    {
                        _updatingLocalCgDataRefresh = true;
                        try
                        {
                            int targetSec = page.DataRefreshIntervalSec;
                            int matchIdx = 0;
                            for (int i = 0; i < CmbLocalCgDataRefresh.Items.Count; i++)
                            {
                                if (CmbLocalCgDataRefresh.Items[i] is System.Windows.Controls.ComboBoxItem cbi &&
                                    int.TryParse(cbi.Tag?.ToString(), out int sec) && sec == targetSec)
                                {
                                    matchIdx = i;
                                    break;
                                }
                            }
                            CmbLocalCgDataRefresh.SelectedIndex = matchIdx;
                        }
                        finally { _updatingLocalCgDataRefresh = false; }
                    }
                    SyncLocalCgDataAutoAdvanceTimer();
                    SyncLocalCgDataRefreshTimer();
                }
            }

            // Quick Live Text Editor (skip rebuild if user is actively typing inside it for the same page)
            if (PnlLocalCgQuickText == null || _updatingQuickText) return;
            if (page == null)
            {
                PnlLocalCgQuickText.Children.Clear();
                _quickTextBuiltForPageId = "";
                _quickTextBuiltElemCount = -1;
                return;
            }

            var textElems = page.Elements.Where(e => string.Equals(e.Kind, "Text", StringComparison.OrdinalIgnoreCase)).ToList();
            bool sameStructure = _quickTextBuiltForPageId == page.Id && _quickTextBuiltElemCount == textElems.Count;
            if (sameStructure && PnlLocalCgQuickText.IsKeyboardFocusWithin) return;

            _quickTextBuiltForPageId = page.Id;
            _quickTextBuiltElemCount = textElems.Count;
            PnlLocalCgQuickText.Children.Clear();

            if (textElems.Count == 0)
            {
                PnlLocalCgQuickText.Children.Add(new System.Windows.Controls.TextBlock
                {
                    Text = "No text elements on this page.",
                    FontSize = 10,
                    Foreground = System.Windows.Media.Brushes.Gray
                });
                return;
            }

            foreach (var tel in textElems)
            {
                var captured = tel;
                PnlLocalCgQuickText.Children.Add(new System.Windows.Controls.TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(captured.Name) ? "Text" : captured.Name,
                    FontSize = 9.5,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                    Margin = new Thickness(0, 2, 0, 1)
                });
                var tb = new System.Windows.Controls.TextBox
                {
                    Text = captured.Text ?? "",
                    Height = 24,
                    FontSize = 11,
                    Padding = new Thickness(4, 2, 4, 2),
                    Margin = new Thickness(0, 0, 0, 4),
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(15, 23, 42)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85))
                };
                tb.TextChanged += (_, __) =>
                {
                    if (_updatingQuickText) return;
                    _updatingQuickText = true;
                    try
                    {
                        captured.Text = tb.Text;
                        LocalCgStore.SavePages(_localCgPages);
                        RebuildLocalCgOverlay();
                    }
                    finally { _updatingQuickText = false; }
                };
                PnlLocalCgQuickText.Children.Add(tb);
            }
        }

        private bool _updatingLocalCgRowJump = false;
        private bool _updatingLocalCgDataRefresh = false;
        private bool _isAnimatingLocalCgRowChange = false;
        private (CgPage Page, int TargetRowIdx, bool ForceReload)? _pendingLocalCgRowTransition;
        private System.Windows.Threading.DispatcherTimer? _localCgDataAutoTimer;
        private System.Windows.Threading.DispatcherTimer? _localCgDataRefreshTimer;
        private readonly Dictionary<string, DateTime> _localCgNextDataRefreshUtc = new(StringComparer.OrdinalIgnoreCase);

        private void SyncLocalCgDataRefreshTimer()
        {
            var selectedPage = _localCgPages.Count > 0
                ? _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)]
                : null;

            bool anyNeeded = _localCgPages.Any(p =>
                !string.IsNullOrWhiteSpace(p.DataSourcePathOrUrl) &&
                p.DataRefreshIntervalSec > 0 &&
                ((selectedPage != null && p.Id == selectedPage.Id) || IsLocalCgPageOnAir(p.Id)));

            if (anyNeeded)
            {
                if (_localCgDataRefreshTimer == null)
                {
                    _localCgDataRefreshTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                    _localCgDataRefreshTimer.Tick += (_, __) => TickLocalCgDataAutoRefresh();
                    _localCgDataRefreshTimer.Start();
                }
            }
            else if (_localCgDataRefreshTimer != null)
            {
                _localCgDataRefreshTimer.Stop();
                _localCgDataRefreshTimer = null;
                _localCgNextDataRefreshUtc.Clear();
            }
        }

        private void TickLocalCgDataAutoRefresh()
        {
            if (_localCgPages.Count == 0) return;
            var selectedPage = _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)];
            DateTime now = DateTime.UtcNow;

            foreach (var p in _localCgPages)
            {
                if (string.IsNullOrWhiteSpace(p.DataSourcePathOrUrl) || p.DataRefreshIntervalSec <= 0)
                    continue;
                if (p.Id != selectedPage.Id && !IsLocalCgPageOnAir(p.Id))
                    continue;

                string src = p.DataSourcePathOrUrl.Trim();
                int interval = Math.Clamp(p.DataRefreshIntervalSec, 5, 3600);
                if (!_localCgNextDataRefreshUtc.TryGetValue(src, out var nextUtc))
                {
                    _localCgNextDataRefreshUtc[src] = now.AddSeconds(interval);
                    continue;
                }
                if (now >= nextUtc)
                {
                    _localCgNextDataRefreshUtc[src] = now.AddSeconds(interval);
                    _ = LocalCgDataBinder.EnsureLoadedAsync(src, forceReload: true, respectOfflineBackoff: true);
                }
            }
        }

        private void CmbLocalCgDataRefresh_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_updatingLocalCgDataRefresh || _localCgPages.Count == 0 || CmbLocalCgDataRefresh?.SelectedItem is not System.Windows.Controls.ComboBoxItem cbi)
                return;
            if (!int.TryParse(cbi.Tag?.ToString(), out int sec)) sec = 0;
            var page = _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)];
            page.DataRefreshIntervalSec = Math.Clamp(sec, 0, 3600);
            if (!string.IsNullOrWhiteSpace(page.DataSourcePathOrUrl) && sec > 0)
                _localCgNextDataRefreshUtc[page.DataSourcePathOrUrl.Trim()] = DateTime.UtcNow.AddSeconds(sec);
            LocalCgStore.SavePages(_localCgPages);
            SyncLocalCgDataRefreshTimer();
        }

        private void SyncLocalCgDataAutoAdvanceTimer()
        {
            var page = _localCgPages.Count > 0
                ? _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)]
                : null;
            bool need = page != null &&
                        !string.IsNullOrWhiteSpace(page.DataSourcePathOrUrl) &&
                        page.DataAutoAdvanceSec >= 1.0 &&
                        IsLocalCgPageOnAir(page.Id);

            if (need)
            {
                double sec = Math.Clamp(page!.DataAutoAdvanceSec, 1.0, 3600.0);
                if (_localCgDataAutoTimer == null)
                {
                    _localCgDataAutoTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(sec) };
                    _localCgDataAutoTimer.Tick += (_, __) =>
                    {
                        if (_localCgPages.Count == 0) return;
                        var cur = _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)];
                        if (IsLocalCgPageOnAir(cur.Id) && cur.DataAutoAdvanceSec >= 1.0)
                            StepLocalCgDataRow(1);
                    };
                    _localCgDataAutoTimer.Start();
                }
                else if (Math.Abs(_localCgDataAutoTimer.Interval.TotalSeconds - sec) > 0.1)
                {
                    _localCgDataAutoTimer.Interval = TimeSpan.FromSeconds(sec);
                }
            }
            else if (_localCgDataAutoTimer != null)
            {
                _localCgDataAutoTimer.Stop();
                _localCgDataAutoTimer = null;
            }
        }

        private void CmbLocalCgDataRowJump_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_updatingLocalCgRowJump || CmbLocalCgDataRowJump == null || CmbLocalCgDataRowJump.SelectedIndex < 0) return;
            _ = TransitionLocalCgDataRowAsync(CmbLocalCgDataRowJump.SelectedIndex, forceReload: false);
        }

        private void TxtLocalCgDataAutoSec_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (_localCgPages.Count == 0 || TxtLocalCgDataAutoSec == null || !TxtLocalCgDataAutoSec.IsKeyboardFocused) return;
            var page = _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)];
            if (double.TryParse(TxtLocalCgDataAutoSec.Text.Trim(), out double sec))
            {
                page.DataAutoAdvanceSec = Math.Clamp(sec, 0, 3600);
                SyncLocalCgDataAutoAdvanceTimer();
            }
        }

        private void OnLocalCgBrandKitChanged()
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_localCgPages.Count == 0) return;
                foreach (var p in _localCgPages)
                {
                    if (_localCgLayersById.ContainsKey(p.Id) || IsLocalCgPageOnAir(p.Id))
                        RenderAndStorePageLayer(p);
                }
                RebuildLocalCgOverlay();
                RefreshLocalCgOnAirUi();
            });
        }

        private void OnLocalCgDataUpdated(string sourceKey)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_localCgPages.Count == 0) return;
                var selectedPage = _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)];
                bool anyChanged = false;
                bool matchedAny = false;

                foreach (var p in _localCgPages)
                {
                    bool matches = string.Equals(p.DataSourcePathOrUrl?.Trim(), sourceKey, StringComparison.OrdinalIgnoreCase) ||
                                   p.Elements.Any(el => string.Equals(LocalCgDataBinder.ResolveText(p, el.ImagePath ?? "").Trim(), sourceKey, StringComparison.OrdinalIgnoreCase));
                    if (!matches) continue;
                    matchedAny = true;

                    if (p.Id == selectedPage.Id || IsLocalCgPageOnAir(p.Id))
                    {
                        if (_localCgLayersById.TryGetValue(p.Id, out var layer) && layer.Elements != null)
                        {
                            if (RefreshChangedDataElementsOnly(p, layer))
                                anyChanged = true;
                        }
                        else
                        {
                            RenderAndStorePageLayer(p);
                            anyChanged = true;
                        }
                    }
                }

                if (anyChanged)
                {
                    PublishActiveLocalCgLayers();
                    UpdateLocalCgPreviewVisual();
                }
                if (matchedAny)
                    RefreshLocalCgOnAirUi();
            });
        }

        private async void StepLocalCgDataRow(int delta, bool forceReload = false)
        {
            try
            {
                if (_localCgPages.Count == 0) return;
                var page = _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)];
                if (string.IsNullOrWhiteSpace(page.DataSourcePathOrUrl)) return;

                CgDataTable? tbl = !forceReload
                    ? LocalCgDataBinder.GetCached(page.DataSourcePathOrUrl)
                    : null;

                if (tbl == null || forceReload)
                {
                    if (TxtLocalCgDataStatus != null)
                    {
                        TxtLocalCgDataStatus.Text = "Refreshing...";
                        TxtLocalCgDataStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(251, 191, 36));
                        TxtLocalCgDataStatus.Visibility = Visibility.Visible;
                    }
                    tbl = await LocalCgDataBinder.EnsureLoadedAsync(page.DataSourcePathOrUrl, forceReload: forceReload);
                }

                if (tbl == null || tbl.Rows.Count == 0)
                {
                    RebuildLocalCgOverlay();
                    RefreshLocalCgOnAirUi();
                    return;
                }

                int baseIdx = (_pendingLocalCgRowTransition.HasValue && _pendingLocalCgRowTransition.Value.Page.Id == page.Id)
                    ? _pendingLocalCgRowTransition.Value.TargetRowIdx
                    : page.DataRowIndex;
                int nextIdx = (baseIdx + delta + tbl.Rows.Count) % tbl.Rows.Count;
                await TransitionLocalCgDataRowAsync(nextIdx, forceReload: false, pageOverride: page);
            }
            catch (Exception ex)
            {
                Log($"[LocalCG] StepLocalCgDataRow error: {ex.Message}");
                if (TxtLocalCgDataStatus != null)
                {
                    TxtLocalCgDataStatus.Text = "⚠ Data error";
                    TxtLocalCgDataStatus.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 113, 113));
                    TxtLocalCgDataStatus.Visibility = Visibility.Visible;
                }
            }
        }

        private async Task TransitionLocalCgDataRowAsync(int targetRowIdx, bool forceReload, CgPage? pageOverride = null)
        {
            try
            {
                if (_localCgPages.Count == 0) return;
                var page = pageOverride ?? _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)];
                if (string.IsNullOrWhiteSpace(page.DataSourcePathOrUrl)) return;

                // Queue rapid clicks / API calls instead of silently dropping them
                if (_isAnimatingLocalCgRowChange)
                {
                    bool mergedReload = forceReload || (_pendingLocalCgRowTransition?.ForceReload ?? false);
                    _pendingLocalCgRowTransition = (page, targetRowIdx, mergedReload);
                    return;
                }

                var curPage = page;
                int curTarget = targetRowIdx;
                bool curReload = forceReload;

                while (true)
                {
                    var tbl = curReload
                        ? await LocalCgDataBinder.EnsureLoadedAsync(curPage.DataSourcePathOrUrl, forceReload: true)
                        : LocalCgDataBinder.GetCached(curPage.DataSourcePathOrUrl);
                    if (tbl != null && tbl.Rows.Count > 0)
                    {
                        int clamped = Math.Clamp(curTarget, 0, tbl.Rows.Count - 1);
                        bool animateOutIn = IsLocalCgPageOnAir(curPage.Id) &&
                                            !curPage.IsRoller &&
                                            !string.Equals(curPage.AnimationType, "None", StringComparison.OrdinalIgnoreCase) &&
                                            _localCgLayersById.TryGetValue(curPage.Id, out _);

                        if (animateOutIn && _localCgLayersById.TryGetValue(curPage.Id, out var layer))
                        {
                            _isAnimatingLocalCgRowChange = true;
                            try
                            {
                                layer.AnimFromProgress = 1.0;
                                layer.TargetOn = false;
                                Interlocked.Exchange(ref layer.AnimStartTicks, Stopwatch.GetTimestamp());
                                StartLocalCgPreviewAnimTimer();

                                int waitMs = Math.Clamp(layer.AnimationDurationMs, 150, 750);
                                await Task.Delay(waitMs);

                                // If another step was queued during the fade-out, jump straight to the latest target before fading back in
                                if (_pendingLocalCgRowTransition.HasValue && _pendingLocalCgRowTransition.Value.Page.Id == curPage.Id)
                                {
                                    var queued = _pendingLocalCgRowTransition.Value;
                                    _pendingLocalCgRowTransition = null;
                                    clamped = Math.Clamp(queued.TargetRowIdx, 0, tbl.Rows.Count - 1);
                                }

                                curPage.DataRowIndex = clamped;
                                RefreshChangedDataElementsOnly(curPage, layer);

                                layer.AnimFromProgress = 0.0;
                                layer.TargetOn = true;
                                Interlocked.Exchange(ref layer.AnimStartTicks, Stopwatch.GetTimestamp());
                                PublishActiveLocalCgLayers();
                                StartLocalCgPreviewAnimTimer();
                                RefreshLocalCgOnAirUi();
                            }
                            finally
                            {
                                _isAnimatingLocalCgRowChange = false;
                            }
                        }
                        else
                        {
                            curPage.DataRowIndex = clamped;
                            if (_localCgLayersById.TryGetValue(curPage.Id, out var existingLayer) && existingLayer.Elements != null)
                                RefreshChangedDataElementsOnly(curPage, existingLayer);
                            else
                                RenderAndStorePageLayer(curPage);
                            PublishActiveLocalCgLayers();
                            UpdateLocalCgPreviewVisual();
                            RefreshLocalCgOnAirUi();
                        }
                    }

                    if (_pendingLocalCgRowTransition.HasValue)
                    {
                        var next = _pendingLocalCgRowTransition.Value;
                        _pendingLocalCgRowTransition = null;
                        curPage = next.Page;
                        curTarget = next.TargetRowIdx;
                        curReload = next.ForceReload;
                    }
                    else
                    {
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                _isAnimatingLocalCgRowChange = false;
                _pendingLocalCgRowTransition = null;
                Log($"[LocalCG] TransitionLocalCgDataRowAsync error: {ex.Message}");
            }
        }

        private CgPage? FindLocalCgPageByRef(string? pageRef)
        {
            if (_localCgPages.Count == 0) return null;
            if (string.IsNullOrWhiteSpace(pageRef))
                return _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)];
            string r = pageRef.Trim();
            if (int.TryParse(r, out int oneBased) && oneBased >= 1 && oneBased <= _localCgPages.Count)
                return _localCgPages[oneBased - 1];
            return _localCgPages.FirstOrDefault(p => string.Equals(p.Id, r, StringComparison.OrdinalIgnoreCase) ||
                                                     string.Equals(p.Name, r, StringComparison.OrdinalIgnoreCase));
        }

        internal string BuildLocalCgPagesJson()
        {
            var list = _localCgPages.Select((p, idx) =>
            {
                var tbl = LocalCgDataBinder.GetCached(p.DataSourcePathOrUrl);
                var st = LocalCgDataBinder.GetStatus(p.DataSourcePathOrUrl, out _);
                var texts = p.Elements
                    .Where(e => string.Equals(e.Kind, "Text", StringComparison.OrdinalIgnoreCase))
                    .Select(e => new { id = e.Id, name = string.IsNullOrWhiteSpace(e.Name) ? "Text" : e.Name, text = e.Text ?? "" })
                    .ToList();
                return new
                {
                    index = idx + 1,
                    id = p.Id,
                    name = p.Name,
                    onAir = IsLocalCgPageOnAir(p.Id),
                    hasTimeline = p.HasTimeline,
                    hasData = !string.IsNullOrWhiteSpace(p.DataSourcePathOrUrl),
                    dataStatus = st.ToString(),
                    rowIndex = p.DataRowIndex,
                    rowCount = tbl?.Rows.Count ?? 0,
                    texts
                };
            }).ToList();
            return System.Text.Json.JsonSerializer.Serialize(new { ok = true, onAirCount = GetLocalCgOnAirCount(), pages = list });
        }

        internal string HandleLocalCgTextUpdateApi(string? pageRef, string? elId, string? text)
        {
            var page = FindLocalCgPageByRef(pageRef);
            if (page == null) return "{\"ok\":false,\"error\":\"Page not found\"}";
            var el = page.Elements.FirstOrDefault(e => string.Equals(e.Id, elId, StringComparison.OrdinalIgnoreCase))
                  ?? page.Elements.FirstOrDefault(e => string.Equals(e.Kind, "Text", StringComparison.OrdinalIgnoreCase));
            if (el == null) return "{\"ok\":false,\"error\":\"Text element not found\"}";
            el.Text = text ?? "";
            LocalCgStore.SavePages(_localCgPages);
            RenderAndStorePageLayer(page);
            PublishActiveLocalCgLayers();
            UpdateLocalCgPreviewVisual();
            RefreshLocalCgOnAirUi();
            return BuildLocalCgPagesJson();
        }

        internal string HandleLocalCgToggleApi(string? pageRef, string? state)
        {
            if (string.Equals(pageRef, "__all__", StringComparison.OrdinalIgnoreCase))
            {
                ClearAllLocalCgPages();
                return BuildLocalCgPagesJson();
            }
            var page = FindLocalCgPageByRef(pageRef);
            if (page == null) return "{\"ok\":false,\"error\":\"Page not found\"}";
            bool cur = IsLocalCgPageOnAir(page.Id);
            bool next = (state ?? "toggle").Trim().ToLowerInvariant() switch
            {
                "on" or "true" or "1" => true,
                "off" or "false" or "0" => false,
                _ => !cur
            };
            SetLocalCgPageActiveState(page.Id, next);
            SyncLocalCgDataAutoAdvanceTimer();
            return System.Text.Json.JsonSerializer.Serialize(new { ok = true, id = page.Id, name = page.Name, onAir = IsLocalCgPageOnAir(page.Id) });
        }

        internal string HandleLocalCgRowApi(string? pageRef, string? action, int rowIndex, string? rowName)
        {
            var page = FindLocalCgPageByRef(pageRef);
            if (page == null) return "{\"ok\":false,\"error\":\"Page not found\"}";
            if (string.IsNullOrWhiteSpace(page.DataSourcePathOrUrl))
                return "{\"ok\":false,\"error\":\"Page has no linked data source\"}";

            var tbl = LocalCgDataBinder.GetCached(page.DataSourcePathOrUrl);
            string act = (action ?? "next").Trim().ToLowerInvariant();
            if (act == "reload")
            {
                _ = TransitionLocalCgDataRowAsync(page.DataRowIndex, forceReload: true, pageOverride: page);
                return System.Text.Json.JsonSerializer.Serialize(new { ok = true, id = page.Id, action = "reload" });
            }

            if (tbl == null || tbl.Rows.Count == 0)
            {
                LocalCgDataBinder.TriggerLoadInBackground(page.DataSourcePathOrUrl);
                return "{\"ok\":false,\"error\":\"Data not loaded yet\"}";
            }

            int baseRow = (_pendingLocalCgRowTransition.HasValue && _pendingLocalCgRowTransition.Value.Page.Id == page.Id)
                ? _pendingLocalCgRowTransition.Value.TargetRowIdx
                : page.DataRowIndex;
            int target = baseRow;
            if (act == "prev") target = (baseRow - 1 + tbl.Rows.Count) % tbl.Rows.Count;
            else if (act == "next") target = (baseRow + 1) % tbl.Rows.Count;
            else if (act == "jump")
            {
                if (!string.IsNullOrWhiteSpace(rowName))
                {
                    int found = -1;
                    for (int i = 0; i < tbl.Rows.Count; i++)
                    {
                        if (tbl.Rows[i].Values.Any(v => v != null && v.Contains(rowName.Trim(), StringComparison.OrdinalIgnoreCase)))
                        {
                            found = i;
                            break;
                        }
                    }
                    if (found < 0) return "{\"ok\":false,\"error\":\"Row name not found\"}";
                    target = found;
                }
                else if (rowIndex >= 0)
                {
                    target = Math.Clamp(rowIndex, 0, tbl.Rows.Count - 1);
                }
            }

            bool wasBusy = _isAnimatingLocalCgRowChange;
            _ = TransitionLocalCgDataRowAsync(target, forceReload: false, pageOverride: page);
            return System.Text.Json.JsonSerializer.Serialize(new { ok = true, id = page.Id, rowIndex = target, rowCount = tbl.Rows.Count, queued = wasBusy });
        }

        private bool IsLocalCgRollerPaused(string pageId)
        {
            return _localCgLayersById.TryGetValue(pageId, out var l) && l.RollerPaused;
        }

        internal void ToggleLocalCgRollerPause(string pageId)
        {
            if (!_localCgLayersById.TryGetValue(pageId, out var l) || (!l.IsRoller && !l.IsCrawl) || !l.TargetOn) return;
            long now = Stopwatch.GetTimestamp();
            if (!l.RollerPaused)
            {
                Interlocked.Exchange(ref l.RollerPausedAtTicks, now);
                l.RollerPaused = true;
                AsRunLogger.RecordEvent("DSK", $"LOCAL_CG:{l.PageName}", "ROLLER_PAUSE");
            }
            else
            {
                long pausedDur = Math.Max(0, now - Interlocked.Read(ref l.RollerPausedAtTicks));
                Interlocked.Add(ref l.RollerAccumulatedPausedTicks, pausedDur);
                l.RollerPaused = false;
                AsRunLogger.RecordEvent("DSK", $"LOCAL_CG:{l.PageName}", "ROLLER_RESUME");
                StartLocalCgPreviewAnimTimer();
            }
            RefreshLocalCgOnAirUi();
        }

        internal void RestartLocalCgRoller(string pageId)
        {
            if (!_localCgLayersById.TryGetValue(pageId, out var l) || (!l.IsRoller && !l.IsCrawl)) return;
            l.RollerPaused = false;
            Interlocked.Exchange(ref l.RollerPausedAtTicks, 0);
            Interlocked.Exchange(ref l.RollerAccumulatedPausedTicks, 0);
            Interlocked.Exchange(ref l.AnimStartTicks, Stopwatch.GetTimestamp());
            if (!l.TargetOn)
                SetLocalCgPageActiveState(pageId, true);
            else
            {
                RefreshLocalCgOnAirUi();
                StartLocalCgPreviewAnimTimer();
            }
        }

        internal void SetLocalCgMultiPageStep(CgPage page, int targetStep)
        {
            if (page == null || !page.IsMultiPage) return;
            int stepCount = Math.Clamp(page.MultiPageStepCount, 2, 10);
            int nextStep = Math.Clamp(targetStep, 0, stepCount - 1);
            int oldStep = Math.Clamp(page.ActiveStepIndex, 0, stepCount - 1);
            if (nextStep == oldStep) return;

            page.ActiveStepIndex = nextStep;
            if (_localCgLayersById.TryGetValue(page.Id, out var layer))
            {
                layer.PrevStepIndex = oldStep;
                layer.ActiveStepIndex = nextStep;
                Interlocked.Exchange(ref layer.StepChangeTicks, Stopwatch.GetTimestamp());
                if (layer.TargetOn)
                {
                    if (_localCgPreviewAnimTimer == null)
                    {
                        _localCgPreviewAnimTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
                        _localCgPreviewAnimTimer.Tick += (_, __) => UpdateLocalCgPreviewVisual();
                    }
                    if (!_localCgPreviewAnimTimer.IsEnabled)
                        _localCgPreviewAnimTimer.Start();
                    UpdateLocalCgPreviewVisual();
                }
            }
            LocalCgStore.SavePages(_localCgPages);
            RefreshLocalCgQuickTextAndDataUi(page);
            RenderPvwDskOverlayPreview();
            Log($"Local CG Multi-Page '{page.Name}' -> {page.GetStepLabel(nextStep)} ({nextStep + 1}/{stepCount})");
        }

        private void BtnLocalCgMultiPagePrev_Click(object sender, RoutedEventArgs e)
        {
            if (_localCgPages.Count == 0) return;
            var page = _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)];
            if (!page.IsMultiPage) return;
            int stepCount = Math.Clamp(page.MultiPageStepCount, 2, 10);
            int prev = Math.Max(0, page.ActiveStepIndex - 1);
            SetLocalCgMultiPageStep(page, prev);
        }

        private void BtnLocalCgMultiPageNext_Click(object sender, RoutedEventArgs e)
        {
            if (_localCgPages.Count == 0) return;
            var page = _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)];
            if (!page.IsMultiPage) return;
            int stepCount = Math.Clamp(page.MultiPageStepCount, 2, 10);
            int next = Math.Min(stepCount - 1, page.ActiveStepIndex + 1);
            SetLocalCgMultiPageStep(page, next);
        }

        private void BtnLocalCgRollerPause_Click(object sender, RoutedEventArgs e)
        {
            if (_localCgPages.Count == 0) return;
            var page = _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)];
            ToggleLocalCgRollerPause(page.Id);
        }

        private void BtnLocalCgRollerRestart_Click(object sender, RoutedEventArgs e)
        {
            if (_localCgPages.Count == 0) return;
            var page = _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)];
            RestartLocalCgRoller(page.Id);
        }

        private void BtnLocalCgDataPrev_Click(object sender, RoutedEventArgs e) => StepLocalCgDataRow(-1);
        private void BtnLocalCgDataNext_Click(object sender, RoutedEventArgs e) => StepLocalCgDataRow(1);
        private void BtnLocalCgDataReload_Click(object sender, RoutedEventArgs e) => StepLocalCgDataRow(0, forceReload: true);

        internal void SetLocalCgPageActiveState(string pageId, bool enabled)
        {
            var page = _localCgPages.FirstOrDefault(p => p.Id == pageId);
            if (page == null) return;

            if (!_localCgLayersById.TryGetValue(pageId, out var layer) || (layer.Overlay == null && (layer.Elements == null || layer.Elements.Length == 0)))
                layer = RenderAndStorePageLayer(page);

            bool changed = layer.TargetOn != enabled;
            if (changed)
            {
                layer.AnimFromProgress = layer.GetProgress();
                layer.TargetOn = enabled;
                Interlocked.Exchange(ref layer.AnimStartTicks, Stopwatch.GetTimestamp());
                if (enabled)
                {
                    layer.TimelineLastInMs = 0;
                    layer.RollerPaused = false;
                    Interlocked.Exchange(ref layer.RollerPausedAtTicks, 0);
                    Interlocked.Exchange(ref layer.RollerAccumulatedPausedTicks, 0);
                    // Bring newly triggered page to the top of the CG layer stack
                    _localCgLayerOrder.Remove(pageId);
                    _localCgLayerOrder.Add(pageId);
                    // Also re-order WPF preview child so z-order matches PGM output
                    if (_localCgPreviewVisuals.TryGetValue(pageId, out var existingVis) && PreviewLocalCgContainer != null)
                    {
                        PreviewLocalCgContainer.Children.Remove(existingVis);
                        PreviewLocalCgContainer.Children.Add(existingVis);
                    }
                }
                AsRunLogger.RecordEvent("DSK", $"LOCAL_CG:{page.Name}", enabled ? "ON" : "OFF");
            }

            PublishActiveLocalCgLayers();
            RefreshLocalCgDropdown();
            RefreshLocalCgOnAirUi();
            SyncLocalCgClockTimer();
            SyncLocalCgDataRefreshTimer();
            StartLocalCgPreviewAnimTimer();
        }

        internal void ClearAllLocalCgPages()
        {
            bool anyChanged = false;
            foreach (var l in _localCgLayersById.Values)
            {
                if (!l.TargetOn) continue;
                l.AnimFromProgress = l.GetProgress();
                l.TargetOn = false;
                Interlocked.Exchange(ref l.AnimStartTicks, Stopwatch.GetTimestamp());
                anyChanged = true;
            }
            if (anyChanged) AsRunLogger.RecordEvent("DSK", "LOCAL_CG", "ALL_OFF");
            PublishActiveLocalCgLayers();
            RefreshLocalCgDropdown();
            RefreshLocalCgOnAirUi();
            SyncLocalCgClockTimer();
            SyncLocalCgDataRefreshTimer();
            StartLocalCgPreviewAnimTimer();
        }

        internal void SetLocalCgOverlayActiveState(bool enabled)
        {
            if (_localCgPages.Count == 0) return;
            if (!enabled)
            {
                var curPage = _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)];
                SetLocalCgPageActiveState(curPage.Id, false);
                return;
            }
            var page = _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)];
            SetLocalCgPageActiveState(page.Id, true);
        }

        private void CmbLocalCgPages_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingLocalCgUi || CmbLocalCgPages == null || CmbLocalCgPages.SelectedIndex < 0) return;
            _activeLocalCgPageIndex = CmbLocalCgPages.SelectedIndex;
            RebuildLocalCgOverlay();
        }

        private void BtnToggleLocalCg_Click(object sender, RoutedEventArgs e)
        {
            if (_localCgPages.Count == 0) return;
            var page = _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)];
            if (_isDskPvwMode)
            {
                TogglePvwStagedLocalCgPage(page.Id);
                return;
            }
            SetLocalCgPageActiveState(page.Id, !IsLocalCgPageOnAir(page.Id));
        }

        private void BtnLocalCgClearAll_Click(object sender, RoutedEventArgs e)
        {
            ClearAllLocalCgPages();
        }

        private void SldLocalCgOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            LocalCgOpacityPercent = e.NewValue;
            if (TxtLocalCgOpacityVal != null) TxtLocalCgOpacityVal.Text = $"{Math.Round(e.NewValue)}%";
            UpdateLocalCgPreviewVisual();
        }

        internal System.Windows.Media.Imaging.BitmapSource? CapturePgmWithDskPreviewBitmap()
        {
            if (PgmPreviewGrid != null && PgmPreviewGrid.ActualWidth > 0 && PgmPreviewGrid.ActualHeight > 0)
            {
                try
                {
                    var dv = new System.Windows.Media.DrawingVisual();
                    using (var dc = dv.RenderOpen())
                    {
                        var vb = new System.Windows.Media.VisualBrush(PgmPreviewGrid)
                        {
                            Stretch = System.Windows.Media.Stretch.Fill
                        };
                        dc.DrawRectangle(vb, null, new Rect(0, 0, 480, 270));
                    }
                    var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    rtb.Render(dv);
                    rtb.Freeze();
                    return rtb;
                }
                catch { }
            }
            return PreviewOutput?.Source as System.Windows.Media.Imaging.BitmapSource;
        }

        private void BtnOpenLocalCgDesigner_Click(object sender, RoutedEventArgs e)
        {
            if (_localCgPages.Count == 0) InitializeLocalCg();
            if (_localCgDesignerWindow != null && _localCgDesignerWindow.IsLoaded)
            {
                BringWindowToFront(_localCgDesignerWindow);
                return;
            }
            _localCgDesignerWindow = new LocalCgDesignerWindow(
                _localCgPages,
                _activeLocalCgPageIndex,
                pageId => IsLocalCgPageOnAir(pageId),
                () => GetLocalCgOnAirCount(),
                (pageId, on) => SetLocalCgPageActiveState(pageId, on),
                () => ClearAllLocalCgPages(),
                (page, idx) =>
                {
                    _activeLocalCgPageIndex = idx;
                    RefreshLocalCgDropdownIfChanged();
                    RebuildLocalCgOverlay(fromDesignerLiveEdit: true);
                },
                () => CapturePgmWithDskPreviewBitmap(),
                pageId => IsLocalCgRollerPaused(pageId),
                pageId => ToggleLocalCgRollerPause(pageId),
                pageId => RestartLocalCgRoller(pageId))
            { Owner = this };
            _localCgDesignerWindow.Closed += (_, __) => _localCgDesignerWindow = null;
            _localCgDesignerWindow.Show();
        }

        // ==================== CG RUNDOWN / LIVE SEQUENCER ====================
        private readonly List<string> _cgRundownPageIds = new();
        private int _cgRundownActiveIdx = -1;
        private System.Windows.Threading.DispatcherTimer? _cgRundownTimer;

        private void RefreshCgRundownUi()
        {
            if (LstCgRundown == null) return;
            int sel = LstCgRundown.SelectedIndex;
            LstCgRundown.Items.Clear();
            for (int i = 0; i < _cgRundownPageIds.Count; i++)
            {
                string pid = _cgRundownPageIds[i];
                var p = _localCgPages.FirstOrDefault(x => x.Id == pid);
                string name = p?.Name ?? "(deleted)";
                bool onAir = i == _cgRundownActiveIdx && IsLocalCgPageOnAir(pid);
                string prefix = onAir ? "● " : (i == _cgRundownActiveIdx ? "▸ " : "  ");
                LstCgRundown.Items.Add($"{prefix}{i + 1}. {name}");
            }
            if (sel >= 0 && sel < LstCgRundown.Items.Count)
                LstCgRundown.SelectedIndex = sel;
        }

        private void BtnCgRundownAdd_Click(object sender, RoutedEventArgs e)
        {
            if (_localCgPages.Count == 0) return;
            var page = _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)];
            _cgRundownPageIds.Add(page.Id);
            RefreshCgRundownUi();
            if (LstCgRundown != null) LstCgRundown.SelectedIndex = _cgRundownPageIds.Count - 1;
        }

        private void BtnCgRundownUp_Click(object sender, RoutedEventArgs e)
        {
            if (LstCgRundown == null) return;
            int idx = LstCgRundown.SelectedIndex;
            if (idx <= 0 || idx >= _cgRundownPageIds.Count) return;
            (_cgRundownPageIds[idx - 1], _cgRundownPageIds[idx]) = (_cgRundownPageIds[idx], _cgRundownPageIds[idx - 1]);
            if (_cgRundownActiveIdx == idx) _cgRundownActiveIdx = idx - 1;
            else if (_cgRundownActiveIdx == idx - 1) _cgRundownActiveIdx = idx;
            RefreshCgRundownUi();
            LstCgRundown.SelectedIndex = idx - 1;
        }

        private void BtnCgRundownDown_Click(object sender, RoutedEventArgs e)
        {
            if (LstCgRundown == null) return;
            int idx = LstCgRundown.SelectedIndex;
            if (idx < 0 || idx >= _cgRundownPageIds.Count - 1) return;
            (_cgRundownPageIds[idx + 1], _cgRundownPageIds[idx]) = (_cgRundownPageIds[idx], _cgRundownPageIds[idx + 1]);
            if (_cgRundownActiveIdx == idx) _cgRundownActiveIdx = idx + 1;
            else if (_cgRundownActiveIdx == idx + 1) _cgRundownActiveIdx = idx;
            RefreshCgRundownUi();
            LstCgRundown.SelectedIndex = idx + 1;
        }

        private void BtnCgRundownRemove_Click(object sender, RoutedEventArgs e)
        {
            if (LstCgRundown == null) return;
            int idx = LstCgRundown.SelectedIndex;
            if (idx < 0 || idx >= _cgRundownPageIds.Count) return;
            _cgRundownPageIds.RemoveAt(idx);
            if (_cgRundownActiveIdx == idx) _cgRundownActiveIdx = -1;
            else if (_cgRundownActiveIdx > idx) _cgRundownActiveIdx--;
            RefreshCgRundownUi();
        }

        private void BtnCgRundownClear_Click(object sender, RoutedEventArgs e)
        {
            StopCgRundownAutoTimer();
            _cgRundownPageIds.Clear();
            _cgRundownActiveIdx = -1;
            RefreshCgRundownUi();
        }

        private void FireCgRundownStep(int targetIdx)
        {
            if (_cgRundownPageIds.Count == 0) return;
            // Take previous rundown step off air if different
            if (_cgRundownActiveIdx >= 0 && _cgRundownActiveIdx < _cgRundownPageIds.Count)
            {
                string prevId = _cgRundownPageIds[_cgRundownActiveIdx];
                if (prevId != _cgRundownPageIds[targetIdx] && IsLocalCgPageOnAir(prevId))
                    SetLocalCgPageActiveState(prevId, false);
            }

            _cgRundownActiveIdx = targetIdx;
            string pageId = _cgRundownPageIds[targetIdx];
            int pIdx = _localCgPages.FindIndex(p => p.Id == pageId);
            if (pIdx >= 0)
            {
                _activeLocalCgPageIndex = pIdx;
                SetLocalCgPageActiveState(pageId, true);
            }
            RefreshCgRundownUi();
            if (LstCgRundown != null) LstCgRundown.SelectedIndex = targetIdx;
            if (ChkCgRundownAuto?.IsChecked == true)
                StartCgRundownAutoTimer();
        }

        private void BtnCgRundownNext_Click(object sender, RoutedEventArgs e)
        {
            if (_cgRundownPageIds.Count == 0)
            {
                // Auto-populate with all pages if empty so 1-click Take Next works immediately
                foreach (var p in _localCgPages) _cgRundownPageIds.Add(p.Id);
                if (_cgRundownPageIds.Count == 0) return;
            }
            int next = _cgRundownActiveIdx + 1;
            if (next >= _cgRundownPageIds.Count)
            {
                if (ChkCgRundownLoop?.IsChecked == true) next = 0;
                else
                {
                    BtnCgRundownStop_Click(sender, e);
                    return;
                }
            }
            FireCgRundownStep(next);
        }

        private void BtnCgRundownStop_Click(object sender, RoutedEventArgs e)
        {
            StopCgRundownAutoTimer();
            if (ChkCgRundownAuto != null) ChkCgRundownAuto.IsChecked = false;
            if (_cgRundownActiveIdx >= 0 && _cgRundownActiveIdx < _cgRundownPageIds.Count)
                SetLocalCgPageActiveState(_cgRundownPageIds[_cgRundownActiveIdx], false);
            _cgRundownActiveIdx = -1;
            RefreshCgRundownUi();
        }

        private void LstCgRundown_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (LstCgRundown != null && LstCgRundown.SelectedIndex >= 0 && LstCgRundown.SelectedIndex < _cgRundownPageIds.Count)
                FireCgRundownStep(LstCgRundown.SelectedIndex);
        }

        private void ChkCgRundownAuto_Changed(object sender, RoutedEventArgs e)
        {
            if (ChkCgRundownAuto?.IsChecked == true)
                StartCgRundownAutoTimer();
            else
                StopCgRundownAutoTimer();
        }

        private void StartCgRundownAutoTimer()
        {
            int holdSec = int.TryParse(TxtCgRundownHoldSec?.Text?.Trim(), out int s) ? Math.Clamp(s, 2, 120) : 6;
            _cgRundownTimer ??= new System.Windows.Threading.DispatcherTimer();
            _cgRundownTimer.Stop();
            _cgRundownTimer.Interval = TimeSpan.FromSeconds(holdSec);
            _cgRundownTimer.Tick -= OnCgRundownTimerTick;
            _cgRundownTimer.Tick += OnCgRundownTimerTick;
            _cgRundownTimer.Start();
        }

        private void StopCgRundownAutoTimer()
        {
            _cgRundownTimer?.Stop();
        }

        private void OnCgRundownTimerTick(object? sender, EventArgs e)
        {
            if (_cgRundownPageIds.Count == 0 || ChkCgRundownAuto?.IsChecked != true)
            {
                StopCgRundownAutoTimer();
                return;
            }
            int next = _cgRundownActiveIdx + 1;
            if (next >= _cgRundownPageIds.Count)
            {
                if (ChkCgRundownLoop?.IsChecked == true) next = 0;
                else
                {
                    BtnCgRundownStop_Click(this, new RoutedEventArgs());
                    return;
                }
            }
            FireCgRundownStep(next);
        }

        private void BtnToggleLogo_Click(object sender, RoutedEventArgs e)
        {
            if (CurrentLogoOverlay == null && !IsLogoOverlayEnabled)
            {
                BtnSelectLogo_Click(sender, e);
                return;
            }
            if (_isDskPvwMode)
            {
                TogglePvwStagedDsk("Logo");
                return;
            }
            SetLogoOverlayActiveState(!IsLogoOverlayEnabled);
            SaveCurrentSettings();
        }

        private void SetLogoOverlayActiveState(bool enabled)
        {
            IsLogoOverlayEnabled = enabled && CurrentLogoOverlay != null;
            if (IsLogoOverlayEnabled)
                LogoSequenceStartMs = Environment.TickCount64;
            _isUpdatingLogoUi = true;
            try
            {
                if (BtnToggleLogo != null)
                {
                    BtnToggleLogo.Content = IsLogoOverlayEnabled ? "LOGO: ON" : "LOGO: OFF";
                    BtnToggleLogo.Background = IsLogoOverlayEnabled
                        ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2e, 0x7d, 0x32))
                        : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x42, 0x42, 0x42));
                }
            }
            finally
            {
                _isUpdatingLogoUi = false;
            }
            UpdateLogoPreviewElement();
        }

        private static int CompareNaturalFileNames(string? a, string? b)
        {
            string sa = Path.GetFileName(a) ?? "";
            string sb = Path.GetFileName(b) ?? "";
            int ia = 0, ib = 0;
            while (ia < sa.Length && ib < sb.Length)
            {
                if (char.IsDigit(sa[ia]) && char.IsDigit(sb[ib]))
                {
                    int startA = ia, startB = ib;
                    while (ia < sa.Length && char.IsDigit(sa[ia])) ia++;
                    while (ib < sb.Length && char.IsDigit(sb[ib])) ib++;

                    string numA = sa.Substring(startA, ia - startA).TrimStart('0');
                    string numB = sb.Substring(startB, ib - startB).TrimStart('0');
                    if (numA.Length != numB.Length)
                        return numA.Length.CompareTo(numB.Length);
                    int cmpNum = string.Compare(numA, numB, StringComparison.Ordinal);
                    if (cmpNum != 0) return cmpNum;
                    int lenCmp = (ia - startA).CompareTo(ib - startB);
                    if (lenCmp != 0) return lenCmp;
                }
                else
                {
                    int cmpChar = char.ToUpperInvariant(sa[ia]).CompareTo(char.ToUpperInvariant(sb[ib]));
                    if (cmpChar != 0) return cmpChar;
                    ia++;
                    ib++;
                }
            }
            return sa.Length.CompareTo(sb.Length);
        }

        private static (System.Drawing.Bitmap RawBitmap, System.Windows.Media.Imaging.BitmapImage PreviewImage) DecodeLogoImageFile(string filePath)
        {
            byte[] fileBytes = File.ReadAllBytes(filePath);
            using var ms1 = new MemoryStream(fileBytes);
            using var loadedBmp = new System.Drawing.Bitmap(ms1);
            var clonedBmp = new System.Drawing.Bitmap(loadedBmp.Width, loadedBmp.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(clonedBmp))
            {
                g.DrawImage(loadedBmp, 0, 0, loadedBmp.Width, loadedBmp.Height);
            }

            var bmpImg = new System.Windows.Media.Imaging.BitmapImage();
            using (var ms2 = new MemoryStream(fileBytes))
            {
                bmpImg.BeginInit();
                bmpImg.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmpImg.StreamSource = ms2;
                bmpImg.EndInit();
                bmpImg.Freeze();
            }

            return (clonedBmp, bmpImg);
        }

        private static int ReadExactBytes(Stream stream, byte[] buffer, int offset, int count)
        {
            int totalRead = 0;
            while (totalRead < count)
            {
                int n = stream.Read(buffer, offset + totalRead, count - totalRead);
                if (n == 0) break;
                totalRead += n;
            }
            return totalRead;
        }

        private static (System.Drawing.Bitmap[] RawFrames, System.Windows.Media.Imaging.BitmapSource[] PreviewFrames) DecodeLogoVideoFile(string videoPath)
        {
            string ffmpegPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
            if (!File.Exists(ffmpegPath))
                ffmpegPath = "ffmpeg";

            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = $"-hide_banner -loglevel error -i \"{videoPath}\" -vf \"scale='min(480,iw)':-2\" -frames:v 240 -c:v bmp -pix_fmt bgra -f image2pipe -",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start FFmpeg to decode video logo.");
            var stderrTask = proc.StandardError.ReadToEndAsync();
            Stream stdout = proc.StandardOutput.BaseStream;

            var rawFrames = new List<System.Drawing.Bitmap>();
            var previewFrames = new List<System.Windows.Media.Imaging.BitmapSource>();
            byte[] header = new byte[54];

            try
            {
                while (true)
                {
                    int headerRead = ReadExactBytes(stdout, header, 0, 54);
                    if (headerRead == 0) break;
                    if (headerRead < 54)
                        throw new InvalidOperationException("Unexpected end of FFmpeg BMP stream header.");
                    if (header[0] != (byte)'B' || header[1] != (byte)'M')
                        throw new InvalidOperationException("Invalid BMP frame signature from FFmpeg.");

                    int fileSize = BitConverter.ToInt32(header, 2);
                    int dataOffset = BitConverter.ToInt32(header, 10);
                    int width = BitConverter.ToInt32(header, 18);
                    int signedHeight = BitConverter.ToInt32(header, 22);
                    int height = Math.Abs(signedHeight);
                    bool bottomUp = signedHeight > 0;

                    if (width <= 0 || height <= 0 || width > 4096 || height > 4096)
                        throw new InvalidOperationException($"Unsupported decoded video frame size: {width}x{height}");

                    int extraHeader = dataOffset - 54;
                    if (extraHeader > 0)
                    {
                        byte[] skipBuf = new byte[extraHeader];
                        if (ReadExactBytes(stdout, skipBuf, 0, extraHeader) < extraHeader)
                            throw new InvalidOperationException("Unexpected end of FFmpeg BMP extended header.");
                    }

                    int rowStride = (width * 4 + 3) & ~3;
                    int expectedMin = rowStride * height;
                    int pixelDataSize = Math.Max(expectedMin, fileSize - dataOffset);
                    byte[] rawPixels = new byte[pixelDataSize];
                    if (ReadExactBytes(stdout, rawPixels, 0, pixelDataSize) < expectedMin)
                        throw new InvalidOperationException("Unexpected end of FFmpeg BMP pixel data.");

                    int tightStride = width * 4;
                    byte[] topDown = new byte[tightStride * height];
                    for (int y = 0; y < height; y++)
                    {
                        int srcY = bottomUp ? (height - 1 - y) : y;
                        Buffer.BlockCopy(rawPixels, srcY * rowStride, topDown, y * tightStride, tightStride);
                    }

                    var rawBmp = new System.Drawing.Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    var bmpData = rawBmp.LockBits(
                        new System.Drawing.Rectangle(0, 0, width, height),
                        System.Drawing.Imaging.ImageLockMode.WriteOnly,
                        System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    try
                    {
                        Marshal.Copy(topDown, 0, bmpData.Scan0, topDown.Length);
                    }
                    finally
                    {
                        rawBmp.UnlockBits(bmpData);
                    }

                    var previewSrc = System.Windows.Media.Imaging.BitmapSource.Create(
                        width, height, 96, 96,
                        System.Windows.Media.PixelFormats.Bgra32, null, topDown, tightStride);
                    previewSrc.Freeze();

                    rawFrames.Add(rawBmp);
                    previewFrames.Add(previewSrc);
                }
            }
            catch
            {
                foreach (var bmp in rawFrames) bmp.Dispose();
                throw;
            }

            if (!proc.WaitForExit(15000))
            {
                try { proc.Kill(); } catch { }
            }

            string stderr = stderrTask.GetAwaiter().GetResult();
            if (rawFrames.Count == 0)
            {
                string detail = string.IsNullOrWhiteSpace(stderr) ? "No video frames were decoded." : stderr.Trim();
                throw new InvalidOperationException(detail);
            }

            return (rawFrames.ToArray(), previewFrames.ToArray());
        }

        private void DisposeRawLogoResources()
        {
            var seq = _rawLogoSequence;
            _rawLogoSequence = null;
            if (seq != null)
            {
                foreach (var bmp in seq)
                {
                    if (!ReferenceEquals(bmp, _rawLogoBitmap))
                        bmp?.Dispose();
                }
            }
            _rawLogoBitmap?.Dispose();
            _rawLogoBitmap = null;
        }

        private void ApplyDecodedLogoSequence(
            System.Drawing.Bitmap[] rawFrames,
            System.Windows.Media.Imaging.BitmapSource[] previewFrames,
            string path,
            string labelName)
        {
            DisposeRawLogoResources();
            _rawLogoSequence = rawFrames;
            _rawLogoBitmap = _rawLogoSequence[0];
            _logoPreviewSequence = previewFrames;
            _logoPreviewImageSource = _logoPreviewSequence[0];
            _logoFilePath = path;
            LogoSequenceStartMs = Environment.TickCount64;

            if (TxtLogoFileName != null)
            {
                TxtLogoFileName.Text = $"{labelName} ({_rawLogoSequence.Length} frames)";
                TxtLogoFileName.ToolTip = path;
            }

            RebuildPreparedLogo();
        }

        private bool LoadLogoFromFile(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    var supportedExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".bmp", ".jpg", ".jpeg", ".gif" };
                    var frameFiles = Directory.EnumerateFiles(path)
                        .Where(f => supportedExts.Contains(Path.GetExtension(f)))
                        .ToList();
                    frameFiles.Sort(CompareNaturalFileNames);

                    if (frameFiles.Count == 0)
                    {
                        System.Windows.MessageBox.Show("No supported image frames (.png, .bmp, .jpg, .gif) found in the selected folder.", "Sequence Empty", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return false;
                    }

                    var rawFrames = new List<System.Drawing.Bitmap>(frameFiles.Count);
                    var previewFrames = new List<System.Windows.Media.Imaging.BitmapSource>(frameFiles.Count);
                    try
                    {
                        foreach (string frameFile in frameFiles)
                        {
                            var (rawBmp, previewImg) = DecodeLogoImageFile(frameFile);
                            rawFrames.Add(rawBmp);
                            previewFrames.Add(previewImg);
                        }
                    }
                    catch
                    {
                        foreach (var bmp in rawFrames) bmp.Dispose();
                        throw;
                    }

                    string folderName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (string.IsNullOrEmpty(folderName)) folderName = path;
                    ApplyDecodedLogoSequence(rawFrames.ToArray(), previewFrames.ToArray(), path, folderName);
                    return true;
                }

                if (!File.Exists(path)) return false;

                string ext = Path.GetExtension(path);
                if (ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".mov", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".webm", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".mkv", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".avi", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".gif", StringComparison.OrdinalIgnoreCase))
                {
                    var (videoRawFrames, videoPreviewFrames) = DecodeLogoVideoFile(path);
                    ApplyDecodedLogoSequence(videoRawFrames, videoPreviewFrames, path, Path.GetFileName(path));
                    return true;
                }

                var (singleBmp, singlePreview) = DecodeLogoImageFile(path);

                DisposeRawLogoResources();
                _rawLogoBitmap = singleBmp;
                _logoPreviewSequence = null;
                _logoPreviewImageSource = singlePreview;
                _logoFilePath = path;

                if (TxtLogoFileName != null)
                {
                    TxtLogoFileName.Text = Path.GetFileName(path);
                    TxtLogoFileName.ToolTip = path;
                }

                RebuildPreparedLogo();
                return true;
            }
            catch (Exception ex)
            {
                Log("LoadLogoFromFile error: " + ex.Message);
                System.Windows.MessageBox.Show("Failed to load logo media: " + ex.Message, "Logo Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }

        private unsafe PreparedLogoOverlay BakePreparedLogoOverlay(System.Drawing.Bitmap sourceBmp, int w, int h)
        {
            using var scaled = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(scaled))
            {
                g.Clear(System.Drawing.Color.Transparent);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.DrawImage(sourceBmp, new System.Drawing.Rectangle(0, 0, w, h));
            }

            int totalPixels = w * h;
            byte[] yArr = new byte[totalPixels];
            byte[] uArr = new byte[totalPixels];
            byte[] vArr = new byte[totalPixels];
            byte[] aArr = new byte[totalPixels];

            var bmpData = scaled.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                byte* scan0 = (byte*)bmpData.Scan0;
                int stride = bmpData.Stride;
                for (int y = 0; y < h; y++)
                {
                    byte* row = scan0 + y * stride;
                    int rowOffset = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        byte b = row[x * 4 + 0];
                        byte gVal = row[x * 4 + 1];
                        byte r = row[x * 4 + 2];
                        byte a = row[x * 4 + 3];

                        int yVal = ((66 * r + 129 * gVal + 25 * b + 128) >> 8) + 16;
                        int uVal = ((-38 * r - 74 * gVal + 112 * b + 128) >> 8) + 128;
                        int vVal = ((112 * r - 94 * gVal - 18 * b + 128) >> 8) + 128;

                        if (yVal < 16) yVal = 16; else if (yVal > 235) yVal = 235;
                        if (uVal < 16) uVal = 16; else if (uVal > 240) uVal = 240;
                        if (vVal < 16) vVal = 16; else if (vVal > 240) vVal = 240;

                        int idx = rowOffset + x;
                        yArr[idx] = (byte)yVal;
                        uArr[idx] = (byte)uVal;
                        vArr[idx] = (byte)vVal;
                        aArr[idx] = a;
                    }
                }
            }
            finally
            {
                scaled.UnlockBits(bmpData);
            }

            return new PreparedLogoOverlay
            {
                Width = w,
                Height = h,
                Y = yArr,
                U = uArr,
                V = vArr,
                A = aArr
            };
        }

        private void RebuildPreparedLogo()
        {
            if (_rawLogoBitmap == null || _rawLogoBitmap.Width <= 0 || _rawLogoBitmap.Height <= 0)
            {
                CurrentLogoOverlay = null;
                CurrentLogoSequence = null;
                UpdateLogoPreviewElement();
                return;
            }

            int w = Math.Max(2, (int)Math.Round(1920.0 * (Math.Clamp(LogoSizePercent, 3.0, 50.0) / 100.0)));
            if ((w & 1) != 0) w++;
            if (w > 1920) w = 1920;

            int h = Math.Max(2, (int)Math.Round(w * ((double)_rawLogoBitmap.Height / _rawLogoBitmap.Width)));
            if (h > 1080)
            {
                h = 1080;
                w = Math.Max(2, (int)Math.Round(h * ((double)_rawLogoBitmap.Width / _rawLogoBitmap.Height))) & ~1;
            }

            if (_rawLogoSequence != null && _rawLogoSequence.Length > 0)
            {
                var bakedFrames = new PreparedLogoOverlay[_rawLogoSequence.Length];
                for (int i = 0; i < _rawLogoSequence.Length; i++)
                {
                    bakedFrames[i] = BakePreparedLogoOverlay(_rawLogoSequence[i], w, h);
                }
                CurrentLogoSequence = bakedFrames;
                CurrentLogoOverlay = bakedFrames[0];
                LogoSequenceStartMs = Environment.TickCount64;
            }
            else
            {
                CurrentLogoSequence = null;
                CurrentLogoOverlay = BakePreparedLogoOverlay(_rawLogoBitmap, w, h);
            }

            UpdateLogoPreviewElement();
        }

        internal static int GetActiveLogoSequenceIndex(int frameCount)
        {
            if (frameCount <= 1) return 0;
            int fps = Math.Clamp(LogoSequenceFps, 1, 120);
            long elapsedMs = Math.Max(0L, Environment.TickCount64 - LogoSequenceStartMs);
            return (int)((elapsedMs * fps / 1000L) % frameCount);
        }

        internal static PreparedLogoOverlay? GetActiveLogoOverlay()
        {
            var seq = CurrentLogoSequence;
            if (seq != null && seq.Length > 1)
            {
                return seq[GetActiveLogoSequenceIndex(seq.Length)];
            }
            return CurrentLogoOverlay;
        }

        private void UpdateLogoPreviewElement()
        {
            if (PreviewLogoOverlay == null) return;
            var ov = CurrentLogoOverlay;
            if (!IsLogoOverlayEnabled || _logoPreviewImageSource == null || ov == null)
            {
                _logoPreviewTimer?.Stop();
                PreviewLogoOverlay.Visibility = Visibility.Collapsed;
                return;
            }

            double w1080 = ov.Width;
            double h1080 = ov.Height;
            double x1080 = (1920.0 - w1080) * (Math.Clamp(LogoXPercent, 0.0, 100.0) / 100.0);
            double y1080 = (1080.0 - h1080) * (Math.Clamp(LogoYPercent, 0.0, 100.0) / 100.0);

            var previewSeq = _logoPreviewSequence;
            if (previewSeq != null && previewSeq.Length > 1)
            {
                PreviewLogoOverlay.Source = previewSeq[GetActiveLogoSequenceIndex(previewSeq.Length)];
                if (_logoPreviewTimer == null)
                {
                    _logoPreviewTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render);
                    _logoPreviewTimer.Tick += (_, _) =>
                    {
                        var seq = _logoPreviewSequence;
                        if (!IsLogoOverlayEnabled || seq == null || seq.Length <= 1 || PreviewLogoOverlay == null)
                        {
                            _logoPreviewTimer?.Stop();
                            return;
                        }
                        PreviewLogoOverlay.Source = seq[GetActiveLogoSequenceIndex(seq.Length)];
                    };
                }
                _logoPreviewTimer.Interval = TimeSpan.FromMilliseconds(1000.0 / Math.Clamp(LogoSequenceFps, 1, 120));
                if (!_logoPreviewTimer.IsEnabled)
                    _logoPreviewTimer.Start();
            }
            else
            {
                _logoPreviewTimer?.Stop();
                PreviewLogoOverlay.Source = _logoPreviewImageSource;
            }

            PreviewLogoOverlay.Width = w1080 * 0.25;
            PreviewLogoOverlay.Height = h1080 * 0.25;
            System.Windows.Controls.Canvas.SetLeft(PreviewLogoOverlay, x1080 * 0.25);
            System.Windows.Controls.Canvas.SetTop(PreviewLogoOverlay, y1080 * 0.25);
            PreviewLogoOverlay.Opacity = Math.Clamp(LogoOpacityPercent / 100.0, 0.0, 1.0);
            PreviewLogoOverlay.Visibility = Visibility.Visible;
        }

        private void CmbLogoPosition_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingLogoUi || !IsLoaded) return;
            string preset = (CmbLogoPosition.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Top-Right";
            if (preset == "Custom")
            {
                SaveCurrentSettings();
                return;
            }

            double targetX = LogoXPercent;
            double targetY = LogoYPercent;
            switch (preset)
            {
                case "Top-Right":    targetX = 96.0; targetY = 4.0; break;
                case "Top-Left":     targetX = 4.0;  targetY = 4.0; break;
                case "Bottom-Right": targetX = 96.0; targetY = 94.0; break;
                case "Bottom-Left":  targetX = 4.0;  targetY = 94.0; break;
                case "Center":       targetX = 50.0; targetY = 50.0; break;
            }

            _isUpdatingLogoUi = true;
            try
            {
                LogoXPercent = targetX;
                LogoYPercent = targetY;
                if (SldLogoX != null) SldLogoX.Value = targetX;
                if (TxtLogoXVal != null) TxtLogoXVal.Text = $"{(int)Math.Round(targetX)}%";
                if (SldLogoY != null) SldLogoY.Value = targetY;
                if (TxtLogoYVal != null) TxtLogoYVal.Text = $"{(int)Math.Round(targetY)}%";
            }
            finally
            {
                _isUpdatingLogoUi = false;
            }

            UpdateLogoPreviewElement();
            SaveCurrentSettings();
        }

        private void SldLogoSize_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            LogoSizePercent = e.NewValue;
            if (TxtLogoSizeVal != null) TxtLogoSizeVal.Text = $"{(int)Math.Round(e.NewValue)}%";
            if (_isUpdatingLogoUi || !IsLoaded) return;
            RebuildPreparedLogo();
            SaveCurrentSettings();
        }

        private void SldLogoOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            LogoOpacityPercent = e.NewValue;
            if (TxtLogoOpacityVal != null) TxtLogoOpacityVal.Text = $"{(int)Math.Round(e.NewValue)}%";
            if (_isUpdatingLogoUi || !IsLoaded) return;
            UpdateLogoPreviewElement();
            SaveCurrentSettings();
        }

        private void SldLogoPos_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (SldLogoX != null) LogoXPercent = SldLogoX.Value;
            if (SldLogoY != null) LogoYPercent = SldLogoY.Value;
            if (TxtLogoXVal != null) TxtLogoXVal.Text = $"{(int)Math.Round(LogoXPercent)}%";
            if (TxtLogoYVal != null) TxtLogoYVal.Text = $"{(int)Math.Round(LogoYPercent)}%";
            if (_isUpdatingLogoUi || !IsLoaded) return;

            if (CmbLogoPosition != null)
            {
                _isUpdatingLogoUi = true;
                try
                {
                    foreach (ComboBoxItem item in CmbLogoPosition.Items)
                    {
                        if (string.Equals(item.Content?.ToString(), "Custom", StringComparison.OrdinalIgnoreCase))
                        {
                            CmbLogoPosition.SelectedItem = item;
                            break;
                        }
                    }
                }
                finally
                {
                    _isUpdatingLogoUi = false;
                }
            }

            UpdateLogoPreviewElement();
            SaveCurrentSettings();
        }

        private static unsafe void BlendPreparedRegionUyvy(byte* uyvyBuffer, int startX, int startY, int boxW, int boxH, byte[] yArr, byte[] uArr, byte[] vArr, byte[] aArr, double opacityPercent)
            => ProgramCompositor.BlendPreparedRegionUyvy(uyvyBuffer, startX, startY, boxW, boxH, yArr, uArr, vArr, aArr, opacityPercent);

        private static readonly object _mixLock = new();
        public static volatile bool IsMixEnabled = false;
        public static volatile TransitionType ActiveTransitionType = TransitionType.Cut;
        private static volatile TransitionType _runningTransitionType = TransitionType.Mix;
        private static volatile TransitionType _runningPreviewTransitionType = TransitionType.Mix;
        private static volatile bool _isMixActive = false;
        private static long _mixStartTicks = 0;
        public static double MixDurationSeconds = 0.5;
        private static byte[]? _lastCleanUyvy1080;
        private static byte[]? _mixFromUyvy1080;

        private static readonly byte[] _lastCleanPreview480 = new byte[480 * 270 * 4];
        private static readonly byte[] _mixFromPreview480 = new byte[480 * 270 * 4];
        private static readonly byte[] _mixWorkPreview480 = new byte[480 * 270 * 4];
        private static volatile bool _hasLastPreview480 = false;
        private static volatile bool _isPreviewMixActive = false;
        private static long _previewMixStartTicks = 0;

        internal static volatile bool _isAudioMixActive = false;
        internal static long _audioMixStartTicks = 0;
        internal static int _prevAudioSourceType = 0;
        internal static string _prevAudioInputName = "";

        internal static volatile PreparedLogoOverlay[]? StingerFrames1080 = null;
        internal static volatile byte[][]? StingerPreviewFrames480 = null;
        public static string StingerFolderPath = "";
        public static string StingerAudioPath = "";
        public static double StingerCutPoint = 0.5;
        private static volatile short[]? _stingerAudioPcm = null;
        private static int _stingerAudioCursor = int.MaxValue;
        private static readonly object _stingerAudioLock = new object();

        public static void TriggerStingerAudio()
        {
            lock (_stingerAudioLock)
            {
                _stingerAudioCursor = 0;
            }
        }

        public static void MixStingerAudioInto(int[] mixed, int totalSamples)
        {
            short[]? pcm = _stingerAudioPcm;
            if (pcm == null || pcm.Length == 0) return;

            lock (_stingerAudioLock)
            {
                int cursor = _stingerAudioCursor;
                if (cursor >= pcm.Length) return;

                int count = Math.Min(totalSamples, pcm.Length - cursor);
                for (int i = 0; i < count; i++)
                {
                    mixed[i] += pcm[cursor + i];
                }
                _stingerAudioCursor = cursor + count;
            }
        }

        public bool LoadStingerSource(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            if (Directory.Exists(path)) return LoadStingerSequenceFolder(path);
            if (File.Exists(path)) return LoadStingerVideoFile(path);
            return false;
        }

        public bool LoadStingerVideoFile(string videoPath)
        {
            if (string.IsNullOrWhiteSpace(videoPath) || !File.Exists(videoPath)) return false;
            try
            {
                string ffmpegPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
                if (!File.Exists(ffmpegPath)) ffmpegPath = "ffmpeg";

                var psi = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    Arguments = $"-hide_banner -loglevel error -i \"{videoPath}\" -vf \"scale=1920:1080:force_original_aspect_ratio=decrease,pad=1920:1080:(ow-iw)/2:(oh-ih)/2:color=black@0\" -frames:v 300 -c:v bmp -pix_fmt bgra -f image2pipe -",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                var frames1080 = new System.Collections.Generic.List<PreparedLogoOverlay>();
                var frames480 = new System.Collections.Generic.List<byte[]>();

                using (var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start FFmpeg."))
                {
                    var stderrTask = proc.StandardError.ReadToEndAsync();
                    Stream stdout = proc.StandardOutput.BaseStream;
                    byte[] header = new byte[54];

                    while (true)
                    {
                        int headerRead = ReadExactBytes(stdout, header, 0, 54);
                        if (headerRead < 54) break;
                        if (header[0] != (byte)'B' || header[1] != (byte)'M') break;

                        int fileSize = BitConverter.ToInt32(header, 2);
                        int dataOffset = BitConverter.ToInt32(header, 10);
                        int width = BitConverter.ToInt32(header, 18);
                        int signedHeight = BitConverter.ToInt32(header, 22);
                        int height = Math.Abs(signedHeight);
                        bool bottomUp = signedHeight > 0;
                        if (width <= 0 || height <= 0 || width > 4096 || height > 4096) break;

                        int extraHeader = dataOffset - 54;
                        if (extraHeader > 0)
                        {
                            byte[] skipBuf = new byte[extraHeader];
                            if (ReadExactBytes(stdout, skipBuf, 0, extraHeader) < extraHeader) break;
                        }

                        int rowStride = (width * 4 + 3) & ~3;
                        int expectedMin = rowStride * height;
                        int pixelDataSize = Math.Max(expectedMin, fileSize - dataOffset);
                        byte[] rawPixels = new byte[pixelDataSize];
                        if (ReadExactBytes(stdout, rawPixels, 0, pixelDataSize) < expectedMin) break;

                        int tightStride = width * 4;
                        byte[] topDown = new byte[tightStride * height];
                        for (int y = 0; y < height; y++)
                        {
                            int srcY = bottomUp ? (height - 1 - y) : y;
                            Buffer.BlockCopy(rawPixels, srcY * rowStride, topDown, y * tightStride, tightStride);
                        }

                        using var rawBmp = new System.Drawing.Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        var bmpData = rawBmp.LockBits(new System.Drawing.Rectangle(0, 0, width, height), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        try
                        {
                            for (int y = 0; y < height; y++)
                                Marshal.Copy(topDown, y * tightStride, IntPtr.Add(bmpData.Scan0, y * bmpData.Stride), tightStride);
                        }
                        finally { rawBmp.UnlockBits(bmpData); }

                        frames1080.Add(BakePreparedLogoOverlay(rawBmp, 1920, 1080));
                        frames480.Add(BakePreviewBgra480(rawBmp));
                    }

                    proc.WaitForExit(3000);
                }

                if (frames1080.Count == 0)
                {
                    Log($"Stinger video had no readable frames: {videoPath}");
                    return false;
                }

                StingerFrames1080 = frames1080.ToArray();
                StingerPreviewFrames480 = frames480.ToArray();
                StingerFolderPath = videoPath;

                // Extract embedded audio track if present (unless user explicitly loaded a separate whoosh file)
                if (string.IsNullOrWhiteSpace(StingerAudioPath))
                {
                    TryDecodeStingerAudio(videoPath, setPath: false);
                }

                if (BtnStingerFolder != null)
                    BtnStingerFolder.ToolTip = $"Stinger Video: {Path.GetFileName(videoPath)} ({frames1080.Count} frames)";

                Log($"Loaded Stinger video ({frames1080.Count} frames) from {videoPath}");
                return true;
            }
            catch (Exception ex)
            {
                Log($"Failed to load Stinger video: {ex.Message}");
                return false;
            }
        }

        public bool LoadStingerAudioFile(string audioPath)
        {
            if (string.IsNullOrWhiteSpace(audioPath) || !File.Exists(audioPath)) return false;
            return TryDecodeStingerAudio(audioPath, setPath: true);
        }

        public void ClearStingerAudio()
        {
            lock (_stingerAudioLock)
            {
                _stingerAudioPcm = null;
                _stingerAudioCursor = int.MaxValue;
            }
            StingerAudioPath = "";
            Log("[Stinger] Audio whoosh removed.");
        }

        private bool TryDecodeStingerAudio(string mediaPath, bool setPath)
        {
            try
            {
                string ffmpegPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
                if (!File.Exists(ffmpegPath)) ffmpegPath = "ffmpeg";

                var psi = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    Arguments = $"-hide_banner -loglevel error -i \"{mediaPath}\" -vn -f s16le -ar 48000 -ac 2 -t 10 -",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi);
                if (proc == null) return false;
                using var ms = new MemoryStream();
                proc.StandardOutput.BaseStream.CopyTo(ms);
                proc.WaitForExit(3000);

                byte[] raw = ms.ToArray();
                if (raw.Length < 4)
                {
                    if (setPath) Log($"No audio track found in {mediaPath}");
                    return false;
                }

                int sampleCount = raw.Length / 2;
                short[] pcm = new short[sampleCount];
                Buffer.BlockCopy(raw, 0, pcm, 0, sampleCount * 2);
                lock (_stingerAudioLock)
                {
                    _stingerAudioPcm = pcm;
                    _stingerAudioCursor = int.MaxValue;
                }
                if (setPath) StingerAudioPath = mediaPath;
                Log($"Loaded Stinger audio ({sampleCount / 96000.0:F2}s @ 48kHz stereo) from {Path.GetFileName(mediaPath)}");
                return true;
            }
            catch { return false; }
        }

        private static unsafe byte[] BakePreviewBgra480(System.Drawing.Bitmap rawBmp)
        {
            const int w = 480;
            const int h = 270;
            byte[] bgra = new byte[w * h * 4];
            using var scaled = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(scaled))
            {
                g.Clear(System.Drawing.Color.Transparent);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(rawBmp, 0, 0, w, h);
            }
            var rect = new System.Drawing.Rectangle(0, 0, w, h);
            var data = scaled.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                byte* scan0 = (byte*)data.Scan0;
                int stride = data.Stride;
                for (int y = 0; y < h; y++)
                {
                    Marshal.Copy((IntPtr)(scan0 + y * stride), bgra, y * w * 4, w * 4);
                }
            }
            finally
            {
                scaled.UnlockBits(data);
            }
            return bgra;
        }

        public bool LoadStingerSequenceFolder(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
                return false;

            var allowedExt = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                ".png", ".bmp", ".tif", ".tiff", ".jpg", ".jpeg"
            };

            var files = Directory.GetFiles(folderPath)
                .Where(f => allowedExt.Contains(Path.GetExtension(f)))
                .ToArray();
            Array.Sort(files, CompareNaturalFileNames);

            if (files.Length == 0)
            {
                Log($"Stinger folder has no image frames: {folderPath}");
                return false;
            }

            const int maxFrames = 300;
            if (files.Length > maxFrames)
                files = files.Take(maxFrames).ToArray();

            var frames1080 = new PreparedLogoOverlay[files.Length];
            var frames480 = new byte[files.Length][];

            for (int i = 0; i < files.Length; i++)
            {
                using var bmp = new System.Drawing.Bitmap(files[i]);
                frames1080[i] = BakePreparedLogoOverlay(bmp, 1920, 1080);
                frames480[i] = BakePreviewBgra480(bmp);
            }

            StingerFrames1080 = frames1080;
            StingerPreviewFrames480 = frames480;
            StingerFolderPath = folderPath;

            if (BtnStingerFolder != null)
            {
                BtnStingerFolder.ToolTip = $"Stinger Sequence: {folderPath} ({files.Length} frames)";
            }

            Log($"Loaded Stinger sequence ({files.Length} frames) from {folderPath}");
            return true;
        }

        public static int WipeBorderWidth = 8;
        public static byte WipeBorderR = 255;
        public static byte WipeBorderG = 255;
        public static byte WipeBorderB = 255;
        public static byte WipeBorderY = 235;
        public static byte WipeBorderU = 128;
        public static byte WipeBorderV = 128;

        public void SetWipeBorderColorHex(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return;
            try
            {
                var c = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
                SetWipeBorderColor(c.R, c.G, c.B);
            }
            catch { }
        }

        public void SetWipeBorderColor(byte r, byte g, byte b)
        {
            WipeBorderR = r;
            WipeBorderG = g;
            WipeBorderB = b;

            int y = ((66 * r + 129 * g + 25 * b + 128) >> 8) + 16;
            int u = ((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128;
            int v = ((112 * r - 94 * g - 18 * b + 128) >> 8) + 128;

            WipeBorderY = (byte)Math.Clamp(y, 16, 235);
            WipeBorderU = (byte)Math.Clamp(u, 16, 240);
            WipeBorderV = (byte)Math.Clamp(v, 16, 240);

            if (BtnWipeBorderColor != null)
            {
                BtnWipeBorderColor.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
            }
        }

        private static unsafe void FillBgraSpan(byte* dst, int pixelCount, byte b, byte g, byte r)
        {
            for (int i = 0; i < pixelCount; i++)
            {
                dst[i * 4 + 0] = b;
                dst[i * 4 + 1] = g;
                dst[i * 4 + 2] = r;
                dst[i * 4 + 3] = 255;
            }
        }

        public static void BeginAudioCrossfadeOnly()
        {
            if (!IsMixEnabled || ActiveTransitionType == TransitionType.Cut) return;
            lock (_mixLock)
            {
                _isMixActive = false;
                _isPreviewMixActive = false;
                _prevAudioSourceType = ActiveSourceType;
                _prevAudioInputName = ActiveInputName ?? "";
                _audioMixStartTicks = Stopwatch.GetTimestamp();
                _isAudioMixActive = true;
            }
        }

        public static void BeginMixIfEnabled()
        {
            if (!IsMixEnabled || ActiveTransitionType == TransitionType.Cut) return;
            lock (_mixLock)
            {
                long nowTicks = Stopwatch.GetTimestamp();
                TransitionType transition = ActiveTransitionType;
                if (transition == TransitionType.Stinger) TriggerStingerAudio();

                _prevAudioSourceType = ActiveSourceType;
                _prevAudioInputName = ActiveInputName ?? "";
                _audioMixStartTicks = nowTicks;
                _isAudioMixActive = true;

                if (_lastCleanUyvy1080 != null)
                {
                    if (_mixFromUyvy1080 == null || _mixFromUyvy1080.Length != 1920 * 1080 * 2)
                        _mixFromUyvy1080 = new byte[1920 * 1080 * 2];

                    Buffer.BlockCopy(_lastCleanUyvy1080, 0, _mixFromUyvy1080, 0, _mixFromUyvy1080.Length);
                    _runningTransitionType = transition;
                    _mixStartTicks = nowTicks;
                    _isMixActive = true;
                }

                if (_hasLastPreview480)
                {
                    Buffer.BlockCopy(_lastCleanPreview480, 0, _mixFromPreview480, 0, _lastCleanPreview480.Length);
                    _runningPreviewTransitionType = transition;
                    _previewMixStartTicks = nowTicks;
                    _isPreviewMixActive = true;
                }
            }
        }

        private static unsafe void ApplyPreviewTransition480(byte* pFrom, byte* pTo, byte* pOut, double progress, TransitionType type)
        {
            const int width = 480;
            const int height = 270;
            const int rowBytes = width * 4;
            const int totalBytes = rowBytes * height;

            int bw = WipeBorderWidth > 0 ? Math.Max(1, (int)Math.Round(WipeBorderWidth / 4.0)) : 0;
            byte br = WipeBorderR, bg = WipeBorderG, bb = WipeBorderB;

            switch (type)
            {
                case TransitionType.WipeLR:
                {
                    int splitX = Math.Clamp((int)Math.Round(width * progress), 0, width);
                    int splitBytes = splitX * 4;
                    int rightBytes = rowBytes - splitBytes;
                    int bx1 = Math.Max(0, splitX - bw / 2);
                    int bx2 = Math.Min(width, bx1 + bw);
                    int bLen = bx2 - bx1;
                    for (int y = 0; y < height; y++)
                    {
                        int rowOffset = y * rowBytes;
                        if (splitBytes > 0) Buffer.MemoryCopy(pTo + rowOffset, pOut + rowOffset, splitBytes, splitBytes);
                        if (rightBytes > 0) Buffer.MemoryCopy(pFrom + rowOffset + splitBytes, pOut + rowOffset + splitBytes, rightBytes, rightBytes);
                        if (bw > 0 && bLen > 0) FillBgraSpan(pOut + rowOffset + bx1 * 4, bLen, bb, bg, br);
                    }
                    break;
                }
                case TransitionType.WipeRL:
                {
                    int splitX = Math.Clamp((int)Math.Round(width * (1.0 - progress)), 0, width);
                    int splitBytes = splitX * 4;
                    int rightBytes = rowBytes - splitBytes;
                    int bx1 = Math.Max(0, splitX - bw / 2);
                    int bx2 = Math.Min(width, bx1 + bw);
                    int bLen = bx2 - bx1;
                    for (int y = 0; y < height; y++)
                    {
                        int rowOffset = y * rowBytes;
                        if (splitBytes > 0) Buffer.MemoryCopy(pFrom + rowOffset, pOut + rowOffset, splitBytes, splitBytes);
                        if (rightBytes > 0) Buffer.MemoryCopy(pTo + rowOffset + splitBytes, pOut + rowOffset + splitBytes, rightBytes, rightBytes);
                        if (bw > 0 && bLen > 0) FillBgraSpan(pOut + rowOffset + bx1 * 4, bLen, bb, bg, br);
                    }
                    break;
                }
                case TransitionType.WipeTB:
                {
                    int splitY = Math.Clamp((int)Math.Round(height * progress), 0, height);
                    int topBytes = splitY * rowBytes;
                    int bottomBytes = totalBytes - topBytes;
                    if (topBytes > 0) Buffer.MemoryCopy(pTo, pOut, topBytes, topBytes);
                    if (bottomBytes > 0) Buffer.MemoryCopy(pFrom + topBytes, pOut + topBytes, bottomBytes, bottomBytes);
                    if (bw > 0)
                    {
                        int by1 = Math.Max(0, splitY - bw / 2);
                        int by2 = Math.Min(height, by1 + bw);
                        for (int y = by1; y < by2; y++) FillBgraSpan(pOut + y * rowBytes, width, bb, bg, br);
                    }
                    break;
                }
                case TransitionType.WipeBT:
                {
                    int splitY = Math.Clamp((int)Math.Round(height * (1.0 - progress)), 0, height);
                    int topBytes = splitY * rowBytes;
                    int bottomBytes = totalBytes - topBytes;
                    if (topBytes > 0) Buffer.MemoryCopy(pFrom, pOut, topBytes, topBytes);
                    if (bottomBytes > 0) Buffer.MemoryCopy(pTo + topBytes, pOut + topBytes, bottomBytes, bottomBytes);
                    if (bw > 0)
                    {
                        int by1 = Math.Max(0, splitY - bw / 2);
                        int by2 = Math.Min(height, by1 + bw);
                        for (int y = by1; y < by2; y++) FillBgraSpan(pOut + y * rowBytes, width, bb, bg, br);
                    }
                    break;
                }
                case TransitionType.BoxOut:
                {
                    int halfW = Math.Clamp((int)Math.Round((width / 2.0) * progress), 0, width / 2);
                    int halfH = Math.Clamp((int)Math.Round((height / 2.0) * progress), 0, height / 2);
                    int x1 = width / 2 - halfW;
                    int x2 = width / 2 + halfW;
                    int x1Bytes = x1 * 4;
                    int x2Bytes = x2 * 4;
                    int boxBytes = x2Bytes - x1Bytes;
                    int rightBytes = rowBytes - x2Bytes;
                    int y1 = height / 2 - halfH;
                    int y2 = height / 2 + halfH;
                    int outerX1 = Math.Max(0, x1 - bw);
                    int outerX2 = Math.Min(width, x2 + bw);
                    int outerY1 = Math.Max(0, y1 - bw);
                    int outerY2 = Math.Min(height, y2 + bw);
                    for (int y = 0; y < height; y++)
                    {
                        int rowOffset = y * rowBytes;
                        if (y < y1 || y >= y2)
                        {
                            Buffer.MemoryCopy(pFrom + rowOffset, pOut + rowOffset, rowBytes, rowBytes);
                            if (bw > 0 && y >= outerY1 && y < outerY2 && outerX2 > outerX1)
                            {
                                FillBgraSpan(pOut + rowOffset + outerX1 * 4, outerX2 - outerX1, bb, bg, br);
                            }
                        }
                        else
                        {
                            if (x1Bytes > 0) Buffer.MemoryCopy(pFrom + rowOffset, pOut + rowOffset, x1Bytes, x1Bytes);
                            if (boxBytes > 0) Buffer.MemoryCopy(pTo + rowOffset + x1Bytes, pOut + rowOffset + x1Bytes, boxBytes, boxBytes);
                            if (rightBytes > 0) Buffer.MemoryCopy(pFrom + rowOffset + x2Bytes, pOut + rowOffset + x2Bytes, rightBytes, rightBytes);
                            if (bw > 0)
                            {
                                if (x1 > outerX1) FillBgraSpan(pOut + rowOffset + outerX1 * 4, x1 - outerX1, bb, bg, br);
                                if (outerX2 > x2) FillBgraSpan(pOut + rowOffset + x2 * 4, outerX2 - x2, bb, bg, br);
                            }
                        }
                    }
                    break;
                }
                case TransitionType.Stinger:
                {
                    var frames = StingerPreviewFrames480;
                    if (frames != null && frames.Length > 0)
                    {
                        byte* baseBg = (progress < StingerCutPoint) ? pFrom : pTo;
                        Buffer.MemoryCopy(baseBg, pOut, totalBytes, totalBytes);

                        int idx = Math.Clamp((int)(progress * frames.Length), 0, frames.Length - 1);
                        byte[] ovBgra = frames[idx];
                        fixed (byte* pOv = ovBgra)
                        {
                            for (int i = 0; i < totalBytes; i += 4)
                            {
                                int a = pOv[i + 3];
                                if (a == 0) continue;
                                if (a == 255)
                                {
                                    pOut[i] = pOv[i];
                                    pOut[i + 1] = pOv[i + 1];
                                    pOut[i + 2] = pOv[i + 2];
                                }
                                else
                                {
                                    int invA = 255 - a;
                                    pOut[i]     = (byte)((pOut[i]     * invA + pOv[i]     * a + 128) >> 8);
                                    pOut[i + 1] = (byte)((pOut[i + 1] * invA + pOv[i + 1] * a + 128) >> 8);
                                    pOut[i + 2] = (byte)((pOut[i + 2] * invA + pOv[i + 2] * a + 128) >> 8);
                                }
                            }
                        }
                    }
                    else
                    {
                        goto default;
                    }
                    break;
                }
                default: // Mix
                {
                    int alpha = Math.Clamp((int)Math.Round(progress * 256.0), 0, 256);
                    int invAlpha = 256 - alpha;
                    for (int i = 0; i < totalBytes; i++)
                    {
                        pOut[i] = (byte)((pFrom[i] * invAlpha + pTo[i] * alpha + 128) >> 8);
                    }
                    break;
                }
            }
        }

        internal unsafe void WritePgmPreviewFrame(byte[]? bgra480)
        {
            var bmp = _bmpOutput;
            if (bmp == null || bgra480 == null || bgra480.Length < 480 * 270 * 4) return;

            const int len = 480 * 270 * 4;
            byte[] toDraw = bgra480;

            if (IsMixEnabled || _isPreviewMixActive)
            {
                lock (_mixLock)
                {
                    if (_isPreviewMixActive)
                    {
                        double elapsed = (Stopwatch.GetTimestamp() - _previewMixStartTicks) / (double)Stopwatch.Frequency;
                        double dur = Math.Clamp(MixDurationSeconds, 0.1, 10.0);
                        if (elapsed >= dur)
                        {
                            _isPreviewMixActive = false;
                        }
                        else
                        {
                            double progress = Math.Clamp(elapsed / dur, 0.0, 1.0);
                            fixed (byte* pFrom = _mixFromPreview480)
                            fixed (byte* pTo = bgra480)
                            fixed (byte* pOut = _mixWorkPreview480)
                            {
                                ApplyPreviewTransition480(pFrom, pTo, pOut, progress, _runningPreviewTransitionType);
                            }
                            toDraw = _mixWorkPreview480;
                        }
                    }

                    if (IsMixEnabled)
                    {
                        Buffer.BlockCopy(bgra480, 0, _lastCleanPreview480, 0, len);
                        _hasLastPreview480 = true;
                    }
                }
            }

            if (PgmFtbBlackOverlay != null)
            {
                double ftb = GetFtbLevel();
                if (Math.Abs(PgmFtbBlackOverlay.Opacity - ftb) > 0.002)
                {
                    PgmFtbBlackOverlay.Opacity = ftb;
                }
            }

            if (ProgramCompositor.IsSpotlightZoomActive)
            {
                toDraw = ProgramCompositor.ApplySpotlightZoomBgra480(toDraw);
            }

            if (ColorGradeEngine.IsAnyActiveFor(ActiveColorGradeSourceKey))
            {
                _colorGradePreview480 ??= new byte[len];
                ColorGradeEngine.ApplyToBgra480(ActiveColorGradeSourceKey, toDraw, _colorGradePreview480);
                toDraw = _colorGradePreview480;
            }
            if (ColorGradeEngine.IsAnyActiveFor(ColorGradeEngine.PgmMasterKey))
            {
                _colorGradePreview480 ??= new byte[len];
                ColorGradeEngine.ApplyToBgra480(ColorGradeEngine.PgmMasterKey, toDraw, _colorGradePreview480);
                toDraw = _colorGradePreview480;
            }

            bmp.WritePixels(new Int32Rect(0, 0, 480, 270), toDraw, 480 * 4, 0);
        }

        private byte[]? _colorGradePreview480;

        private System.Windows.Media.Imaging.RenderTargetBitmap? _webRemoteRenderBmp;
        private byte[]? _webRemoteCompositeBuffer;

        internal byte[]? CaptureCompositePgmPreviewBgra480()
        {
            if (PgmPreviewGrid == null) return null;
            _webRemoteRenderBmp ??= new System.Windows.Media.Imaging.RenderTargetBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            _webRemoteCompositeBuffer ??= new byte[480 * 270 * 4];
            var dv = new System.Windows.Media.DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var vb = new System.Windows.Media.VisualBrush(PgmPreviewGrid)
                {
                    Stretch = System.Windows.Media.Stretch.Fill
                };
                dc.DrawRectangle(vb, null, new Rect(0, 0, 480, 270));
            }
            _webRemoteRenderBmp.Clear();
            _webRemoteRenderBmp.Render(dv);
            _webRemoteRenderBmp.CopyPixels(_webRemoteCompositeBuffer, 480 * 4, 0);
            return _webRemoteCompositeBuffer;
        }

        private static unsafe void FillUyvySpan(byte* dst, int evenPixelCount, uint uyvyPattern)
            => ProgramCompositor.FillUyvySpan(dst, evenPixelCount, uyvyPattern);

        private static unsafe void ApplyUyvyTransition1080(byte* pFrom, byte* uyvyBuffer, double progress, TransitionType type)
            => ProgramCompositor.ApplyUyvyTransition1080(pFrom, uyvyBuffer, progress, type);

        private static unsafe void ApplyMixTransitionUyvy(byte* uyvyBuffer)
        {
            if (!IsMixEnabled && !_isMixActive) return;

            lock (_mixLock)
            {
                if (_isMixActive)
                {
                    double elapsed = (Stopwatch.GetTimestamp() - _mixStartTicks) / (double)Stopwatch.Frequency;
                    double dur = Math.Clamp(MixDurationSeconds, 0.1, 10.0);
                    if (elapsed >= dur)
                    {
                        _isMixActive = false;
                    }
                    else if (_mixFromUyvy1080 != null)
                    {
                        double progress = Math.Clamp(elapsed / dur, 0.0, 1.0);
                        fixed (byte* fromBase = _mixFromUyvy1080)
                        {
                            ApplyUyvyTransition1080(fromBase, uyvyBuffer, progress, _runningTransitionType);
                        }
                    }
                }

                if (IsMixEnabled)
                {
                    if (_lastCleanUyvy1080 == null || _lastCleanUyvy1080.Length != 1920 * 1080 * 2)
                        _lastCleanUyvy1080 = new byte[1920 * 1080 * 2];

                    fixed (byte* cachePtr = _lastCleanUyvy1080)
                    {
                        Buffer.MemoryCopy(uyvyBuffer, cachePtr, 1920 * 1080 * 2, 1920 * 1080 * 2);
                    }
                }
            }
        }

        public static bool IsFtbActive => ProgramCompositor.IsFtbActive;
        private static bool _isFtbFading => ProgramCompositor.IsFtbFading;

        public static void ToggleFtb() => ProgramCompositor.ToggleFtb();
        public static double GetFtbLevel() => ProgramCompositor.GetFtbLevel();
        private static unsafe void ApplyFtbUyvy(byte* uyvyBuffer) => ProgramCompositor.ApplyFtbUyvy(uyvyBuffer);

        public static volatile string ActiveColorGradeSourceKey = "";

        public static unsafe void ApplyLogoOverlayUyvy(byte* uyvyBuffer)
        {
            if (uyvyBuffer == null) return;

            if (ColorGradeEngine.IsAnyActiveFor(ActiveColorGradeSourceKey))
            {
                ColorGradeEngine.ApplyToUyvy1080(ActiveColorGradeSourceKey, uyvyBuffer);
            }

            ApplyMixTransitionUyvy(uyvyBuffer);

            if (!ColorGradeEngine.PgmAfterDsk && ColorGradeEngine.IsAnyActiveFor(ColorGradeEngine.PgmMasterKey))
            {
                ColorGradeEngine.ApplyToUyvy1080(ColorGradeEngine.PgmMasterKey, uyvyBuffer);
            }

            OutputManager.CaptureCleanFeedSnapshot(uyvyBuffer);

            if (ProgramCompositor.IsSpotlightZoomActive)
            {
                ProgramCompositor.ApplySpotlightZoomUyvy(uyvyBuffer);
            }

            var layerOrder = DskLayerOrderManager.CurrentOrder;
            for (int li = 0; li < layerOrder.Length; li++)
            {
                switch (layerOrder[li])
                {
                    case "PiP":
                        if (IsPipOverlayEnabled) BlendPipOverlayUyvy(uyvyBuffer);
                        break;
                    case "Visualizer":
                        if (VisualizerEngine.IsEnabled) VisualizerEngine.BlendOntoUyvy1080(uyvyBuffer);
                        break;
                    case "NdiCg":
                        if (IsNdiOverlayEnabled)
                        {
                            var ndiOv = CurrentNdiOverlay;
                            if (ndiOv != null)
                                BlendPreparedRegionUyvy(uyvyBuffer, ndiOv.StartX, ndiOv.StartY, ndiOv.Width, ndiOv.Height, ndiOv.Y, ndiOv.U, ndiOv.V, ndiOv.A, NdiOverlayOpacityPercent);
                        }
                        break;
                    case "OmtCg":
                        if (IsOmtOverlayEnabled)
                        {
                            var omtOv = CurrentOmtOverlay;
                            if (omtOv != null)
                                BlendPreparedRegionUyvy(uyvyBuffer, omtOv.StartX, omtOv.StartY, omtOv.Width, omtOv.Height, omtOv.Y, omtOv.U, omtOv.V, omtOv.A, OmtOverlayOpacityPercent);
                        }
                        break;
                    case "FsCg":
                        if (IsFsOverlayEnabled)
                        {
                            var fsOv = CurrentFsOverlay;
                            if (fsOv != null)
                                BlendPreparedRegionUyvy(uyvyBuffer, fsOv.StartX, fsOv.StartY, fsOv.Width, fsOv.Height, fsOv.Y, fsOv.U, fsOv.V, fsOv.A, FsOverlayOpacityPercent);
                        }
                        break;
                    case "HtmlCg":
                        if (IsHtmlOverlayEnabled)
                        {
                            var htmlOv = CurrentHtmlOverlay;
                            if (htmlOv != null)
                                BlendPreparedRegionUyvy(uyvyBuffer, htmlOv.StartX, htmlOv.StartY, htmlOv.Width, htmlOv.Height, htmlOv.Y, htmlOv.U, htmlOv.V, htmlOv.A, HtmlOverlayOpacityPercent);
                        }
                        break;
                    case "FillKey":
                        if (FillKeyDskEngine.IsActiveOrAnimating()) BlendFillKeyDskUyvy(uyvyBuffer);
                        break;
                    case "Logo":
                        if (IsLogoOverlayEnabled)
                        {
                            var ov = GetActiveLogoOverlay();
                            if (ov != null && ov.Width > 0 && ov.Height > 0)
                            {
                                int startX = (int)Math.Round((1920 - ov.Width) * (Math.Clamp(LogoXPercent, 0.0, 100.0) / 100.0));
                                int startY = (int)Math.Round((1080 - ov.Height) * (Math.Clamp(LogoYPercent, 0.0, 100.0) / 100.0));
                                BlendPreparedRegionUyvy(uyvyBuffer, startX, startY, ov.Width, ov.Height, ov.Y, ov.U, ov.V, ov.A, LogoOpacityPercent);
                            }
                        }
                        break;
                    case "LocalCg":
                        if (IsLocalCgActiveOrAnimating()) BlendLocalCgAnimatedUyvy(uyvyBuffer);
                        break;
                    case "Breaking":
                        if (IsBreakingNewsEnabled) BlendBreakingNewsUyvy(uyvyBuffer);
                        break;
                    case "Ticker":
                        if (IsTickerOverlayEnabled) BlendTickerUyvy(uyvyBuffer);
                        break;
                    case "Clock":
                        if (IsClockOverlayEnabled) BlendClockOverlayUyvy(uyvyBuffer);
                        break;
                    case "LowerThird":
                        if (IsLowerThirdOverlayEnabled) BlendPositionedPillUyvy(uyvyBuffer, _currentLowerThirdPill, LowerThirdXPercent, LowerThirdYPercent, _lowerThirdAnimTicks);
                        break;
                    case "Scoreboard":
                        if (IsScoreboardOverlayEnabled) BlendPositionedPillUyvy(uyvyBuffer, _currentScoreboardPill, ScoreboardXPercent, ScoreboardYPercent, _scoreboardAnimTicks);
                        break;
                    case "Live":
                        if (IsLiveOverlayEnabled) BlendPositionedPillUyvy(uyvyBuffer, _currentLivePill, LiveXPercent, LiveYPercent, _liveAnimTicks);
                        break;
                    case "Location":
                        if (IsLocationOverlayEnabled) BlendPositionedPillUyvy(uyvyBuffer, _currentLocationPill, LocationXPercent, LocationYPercent, _locationAnimTicks);
                        break;
                    case "Captions":
                        if (IsCaptionsOverlayEnabled) BlendPositionedPillUyvy(uyvyBuffer, _currentCaptionsPill, 50.0, CaptionsYPercent);
                        break;
                    case "Qr":
                        if (IsQrOverlayEnabled && _currentQrPill != null)
                        {
                            int qx = (int)Math.Round((1920 - _currentQrPill.Width) * (Math.Clamp(QrXPercent, 0.0, 100.0) / 100.0));
                            int qy = (int)Math.Round((1080 - _currentQrPill.Height) * (Math.Clamp(QrYPercent, 0.0, 100.0) / 100.0));
                            BlendPreparedRegionUyvy(uyvyBuffer, qx, qy, _currentQrPill.Width, _currentQrPill.Height, _currentQrPill.Y, _currentQrPill.U, _currentQrPill.V, _currentQrPill.A, QrOpacityPercent);
                        }
                        break;
                    case "Credits":
                        if (IsCreditsOverlayEnabled) ProgramCompositor.BlendCreditsUyvy(uyvyBuffer);
                        break;
                    case "Teleprompter":
                        if (TeleprompterState.ShowOnPgm) ProgramCompositor.BlendTeleprompterUyvy(uyvyBuffer);
                        break;
                    case "Telestrator":
                        if (Telestrator.IsEnabled) Telestrator.BlendOntoUyvy1080(uyvyBuffer);
                        break;
                }
            }

            if (ColorGradeEngine.PgmAfterDsk && ColorGradeEngine.IsAnyActiveFor(ColorGradeEngine.PgmMasterKey))
            {
                ColorGradeEngine.ApplyToUyvy1080(ColorGradeEngine.PgmMasterKey, uyvyBuffer);
            }

            ApplyFtbUyvy(uyvyBuffer);
        }

        public static unsafe void ApplyLogoOverlayUyvy(byte[]? uyvyBytes)
        {
            if ((!IsPipOverlayEnabled && !FillKeyDskEngine.IsActiveOrAnimating() && !VisualizerEngine.IsEnabled && !Telestrator.IsEnabled && !IsQrOverlayEnabled && !IsCreditsOverlayEnabled && !TeleprompterState.ShowOnPgm && !ColorGradeEngine.IsAnyActiveFor(ActiveColorGradeSourceKey) && !ColorGradeEngine.IsAnyActiveFor(ColorGradeEngine.PgmMasterKey) && !OutputManager.NeedsCleanFeedSnapshot() && !ProgramCompositor.IsSpotlightZoomActive && !IsLogoOverlayEnabled && !IsLocalCgActiveOrAnimating() && !IsHtmlOverlayEnabled && !IsNdiOverlayEnabled && !IsOmtOverlayEnabled && !IsFsOverlayEnabled && !IsTickerOverlayEnabled && !IsBreakingNewsEnabled && !IsClockOverlayEnabled && !IsLowerThirdOverlayEnabled && !IsScoreboardOverlayEnabled && !IsLiveOverlayEnabled && !IsLocationOverlayEnabled && !IsCaptionsOverlayEnabled && !IsMixEnabled && !_isMixActive && !IsFtbActive && !_isFtbFading) || uyvyBytes == null || uyvyBytes.Length < 1920 * 1080 * 2) return;
            fixed (byte* ptr = uyvyBytes)
            {
                ApplyLogoOverlayUyvy(ptr);
            }
        }

        private static unsafe void BlendBreakingNewsBgra(byte* bgraBuffer) => ProgramCompositor.BlendBreakingNewsBgra(bgraBuffer);
        private static unsafe void BlendTickerBgra(byte* bgraBuffer) => ProgramCompositor.BlendTickerBgra(bgraBuffer);
        private static unsafe void BlendClockOverlayBgra(byte* bgraBuffer) => ProgramCompositor.BlendClockOverlayBgra(bgraBuffer);
        private static unsafe void BlendPositionedPillBgra(byte* bgraBuffer, PreparedClockPill? pill, double xPct, double yPct, long shownTicks = 0)
            => ProgramCompositor.BlendPositionedPillBgra(bgraBuffer, pill, xPct, yPct, shownTicks);

        private static unsafe void BlendPipOverlayBgra(byte* bgraPtr)
        {
            if (string.IsNullOrWhiteSpace(PipSource)) return;
            byte[]? srcUyvy = CallReturnBridge.ResolveCustomReturnUyvy1080?.Invoke(PipSource);
            if (srcUyvy == null || srcUyvy.Length < 1920 * 1080 * 2) return;

            double sizePct = Math.Clamp(PipSizePercent, 12.0, 50.0) / 100.0;
            int cropL = (int)Math.Round(1920 * Math.Clamp(PipCropLeft, 0.0, 45.0) / 100.0) & ~1;
            int cropR = (int)Math.Round(1920 * Math.Clamp(PipCropRight, 0.0, 45.0) / 100.0) & ~1;
            int cropT = (int)Math.Round(1080 * Math.Clamp(PipCropTop, 0.0, 45.0) / 100.0);
            int cropB = (int)Math.Round(1080 * Math.Clamp(PipCropBottom, 0.0, 45.0) / 100.0);
            int srcW = Math.Max(32, 1920 - cropL - cropR) & ~1;
            int srcH = Math.Max(32, 1080 - cropT - cropB);

            int pw = Math.Clamp((int)Math.Round(1080 * sizePct * (srcW / (double)srcH)) & ~1, 64, 1920);
            int ph = Math.Clamp((int)Math.Round(1080 * sizePct), 36, 1080);
            int startX = Math.Clamp((int)Math.Round((1920 - pw) * (Math.Clamp(PipXPercent, 0.0, 100.0) / 100.0)) & ~1, 0, 1920 - pw);
            int startY = Math.Clamp((int)Math.Round((1080 - ph) * (Math.Clamp(PipYPercent, 0.0, 100.0) / 100.0)), 0, 1080 - ph);
            int border = (int)Math.Round(Math.Clamp(PipBorderPx, 0.0, 20.0));
            var bCol = ParseMediaColor(PipBorderColorHex, System.Windows.Media.Colors.White);
            int opAlpha = Math.Clamp((int)Math.Round(255.0 * Math.Clamp(PipOpacityPercent, 20.0, 100.0) / 100.0), 40, 255);

            fixed (byte* srcPtr = srcUyvy)
            {
                for (int y = 0; y < ph; y++)
                {
                    bool vBorder = border > 0 && (y < border || y >= ph - border);
                    int sy = cropT + (y * srcH) / ph;
                    byte* sRow = srcPtr + sy * 3840;
                    byte* dRow = bgraPtr + ((startY + y) * 1920 + startX) * 4;
                    for (int x = 0; x < pw; x++)
                    {
                        byte* dstPx = dRow + x * 4;
                        byte sb, sg, sr;
                        if (vBorder || (border > 0 && (x < border || x >= pw - border)))
                        {
                            sb = bCol.B; sg = bCol.G; sr = bCol.R;
                        }
                        else
                        {
                            int sx = cropL + (x * srcW) / pw;
                            int pairOff = (sx & ~1) * 2;
                            int u = sRow[pairOff] - 128;
                            int yv = ((sx & 1) == 0 ? sRow[pairOff + 1] : sRow[pairOff + 3]) - 16;
                            int v = sRow[pairOff + 2] - 128;
                            int c = (298 * yv) >> 8;
                            sb = (byte)Math.Clamp(c + ((516 * u) >> 8), 0, 255);
                            sg = (byte)Math.Clamp(c - ((100 * u + 208 * v) >> 8), 0, 255);
                            sr = (byte)Math.Clamp(c + ((409 * v) >> 8), 0, 255);
                        }

                        byte dstA = dstPx[3];
                        if (dstA == 0 || opAlpha == 255)
                        {
                            dstPx[0] = sb; dstPx[1] = sg; dstPx[2] = sr; dstPx[3] = (byte)opAlpha;
                        }
                        else
                        {
                            int invA = 255 - opAlpha;
                            int outA = opAlpha + ((dstA * invA + 127) / 255);
                            if (outA > 0)
                            {
                                dstPx[0] = (byte)((sb * opAlpha * 255 + dstPx[0] * dstA * invA) / (outA * 255));
                                dstPx[1] = (byte)((sg * opAlpha * 255 + dstPx[1] * dstA * invA) / (outA * 255));
                                dstPx[2] = (byte)((sr * opAlpha * 255 + dstPx[2] * dstA * invA) / (outA * 255));
                                dstPx[3] = (byte)outA;
                            }
                        }
                    }
                }
            }
        }

        internal static unsafe void CompositeActiveOverlaysOntoBgra(byte* bgraPtr)
        {
            var layerOrder = DskLayerOrderManager.CurrentOrder;
            for (int li = 0; li < layerOrder.Length; li++)
            {
                switch (layerOrder[li])
                {
                    case "PiP":
                        if (IsPipOverlayEnabled) BlendPipOverlayBgra(bgraPtr);
                        break;
                    case "Visualizer":
                        if (VisualizerEngine.IsEnabled) VisualizerEngine.BlendOntoBgra1080(bgraPtr);
                        break;
                    case "NdiCg":
                        if (IsNdiOverlayEnabled)
                        {
                            var ndiOv = CurrentNdiOverlay;
                            if (ndiOv != null)
                                ProgramCompositor.BlendPreparedRegionBgra(bgraPtr, ndiOv.StartX, ndiOv.StartY, ndiOv.Width, ndiOv.Height, ndiOv.Y, ndiOv.U, ndiOv.V, ndiOv.A, NdiOverlayOpacityPercent);
                        }
                        break;
                    case "OmtCg":
                        if (IsOmtOverlayEnabled)
                        {
                            var omtOv = CurrentOmtOverlay;
                            if (omtOv != null)
                                ProgramCompositor.BlendPreparedRegionBgra(bgraPtr, omtOv.StartX, omtOv.StartY, omtOv.Width, omtOv.Height, omtOv.Y, omtOv.U, omtOv.V, omtOv.A, OmtOverlayOpacityPercent);
                        }
                        break;
                    case "FsCg":
                        if (IsFsOverlayEnabled)
                        {
                            var fsOv = CurrentFsOverlay;
                            if (fsOv != null)
                                ProgramCompositor.BlendPreparedRegionBgra(bgraPtr, fsOv.StartX, fsOv.StartY, fsOv.Width, fsOv.Height, fsOv.Y, fsOv.U, fsOv.V, fsOv.A, FsOverlayOpacityPercent);
                        }
                        break;
                    case "HtmlCg":
                        if (IsHtmlOverlayEnabled)
                        {
                            var htmlOv = CurrentHtmlOverlay;
                            if (htmlOv != null)
                                ProgramCompositor.BlendPreparedRegionBgra(bgraPtr, htmlOv.StartX, htmlOv.StartY, htmlOv.Width, htmlOv.Height, htmlOv.Y, htmlOv.U, htmlOv.V, htmlOv.A, HtmlOverlayOpacityPercent);
                        }
                        break;
                    case "FillKey":
                        if (FillKeyDskEngine.IsActiveOrAnimating()) BlendFillKeyDskBgra(bgraPtr);
                        break;
                    case "Logo":
                        if (IsLogoOverlayEnabled)
                        {
                            var ov = GetActiveLogoOverlay();
                            if (ov != null && ov.Width > 0 && ov.Height > 0)
                            {
                                int startX = (int)Math.Round((1920 - ov.Width) * (Math.Clamp(LogoXPercent, 0.0, 100.0) / 100.0));
                                int startY = (int)Math.Round((1080 - ov.Height) * (Math.Clamp(LogoYPercent, 0.0, 100.0) / 100.0));
                                ProgramCompositor.BlendPreparedRegionBgra(bgraPtr, startX, startY, ov.Width, ov.Height, ov.Y, ov.U, ov.V, ov.A, LogoOpacityPercent);
                            }
                        }
                        break;
                    case "LocalCg":
                        if (IsLocalCgActiveOrAnimating()) BlendLocalCgAnimatedBgra(bgraPtr);
                        break;
                    case "Breaking":
                        if (IsBreakingNewsEnabled) BlendBreakingNewsBgra(bgraPtr);
                        break;
                    case "Ticker":
                        if (IsTickerOverlayEnabled) BlendTickerBgra(bgraPtr);
                        break;
                    case "Clock":
                        if (IsClockOverlayEnabled) BlendClockOverlayBgra(bgraPtr);
                        break;
                    case "LowerThird":
                        if (IsLowerThirdOverlayEnabled) BlendPositionedPillBgra(bgraPtr, _currentLowerThirdPill, LowerThirdXPercent, LowerThirdYPercent, _lowerThirdAnimTicks);
                        break;
                    case "Scoreboard":
                        if (IsScoreboardOverlayEnabled) BlendPositionedPillBgra(bgraPtr, _currentScoreboardPill, ScoreboardXPercent, ScoreboardYPercent, _scoreboardAnimTicks);
                        break;
                    case "Live":
                        if (IsLiveOverlayEnabled) BlendPositionedPillBgra(bgraPtr, _currentLivePill, LiveXPercent, LiveYPercent, _liveAnimTicks);
                        break;
                    case "Location":
                        if (IsLocationOverlayEnabled) BlendPositionedPillBgra(bgraPtr, _currentLocationPill, LocationXPercent, LocationYPercent, _locationAnimTicks);
                        break;
                    case "Captions":
                        if (IsCaptionsOverlayEnabled) BlendPositionedPillBgra(bgraPtr, _currentCaptionsPill, 50.0, CaptionsYPercent);
                        break;
                    case "Qr":
                        if (IsQrOverlayEnabled && _currentQrPill != null)
                        {
                            int qx = (int)Math.Round((1920 - _currentQrPill.Width) * (Math.Clamp(QrXPercent, 0.0, 100.0) / 100.0));
                            int qy = (int)Math.Round((1080 - _currentQrPill.Height) * (Math.Clamp(QrYPercent, 0.0, 100.0) / 100.0));
                            ProgramCompositor.BlendPreparedRegionBgra(bgraPtr, qx, qy, _currentQrPill.Width, _currentQrPill.Height, _currentQrPill.Y, _currentQrPill.U, _currentQrPill.V, _currentQrPill.A, QrOpacityPercent);
                        }
                        break;
                    case "Credits":
                        if (IsCreditsOverlayEnabled) ProgramCompositor.BlendCreditsBgra(bgraPtr);
                        break;
                    case "Teleprompter":
                        if (TeleprompterState.ShowOnPgm) ProgramCompositor.BlendTeleprompterBgra(bgraPtr);
                        break;
                    case "Telestrator":
                        if (Telestrator.IsEnabled) Telestrator.BlendOntoBgra1080(bgraPtr);
                        break;
                }
            }
        }

        public static void RenderOverlaysBgra1080(IntPtr destBgra) => ProgramCompositor.RenderOverlaysBgra1080(destBgra);
        public static byte[] RenderOverlaysBgra1080() => ProgramCompositor.RenderOverlaysBgra1080();

        private void BtnBrowseHtmlOverlay_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select HTML CG Overlay File",
                Filter = "HTML Files (*.html;*.htm)|*.html;*.htm|All Files (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true)
            {
                TxtHtmlOverlayUrl.Text = dlg.FileName;
                SaveCurrentSettings();
            }
        }

        private void TxtHtmlOverlayUrl_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                e.Handled = true;
                BtnConnectHtmlOverlay_Click(sender, e);
            }
        }

        private async void BtnConnectHtmlOverlay_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_htmlOverlaySource == null)
                {
                    Log("HTML Overlay source is not initialized.");
                    return;
                }
                string url = TxtHtmlOverlayUrl.Text.Trim();
                if (string.IsNullOrEmpty(url))
                {
                    BtnBrowseHtmlOverlay_Click(sender, e);
                    url = TxtHtmlOverlayUrl.Text.Trim();
                    if (string.IsNullOrEmpty(url)) return;
                }
                SaveCurrentSettings();
                await _htmlOverlaySource.StartAsync(url);
                SaveCurrentSettings();
            }
            catch (Exception ex)
            {
                Log($"HTML Overlay connect error: {ex.Message}");
            }
        }

        private void BtnReloadHtmlOverlay_Click(object sender, RoutedEventArgs e)
        {
            _htmlOverlaySource?.Reload();
        }

        private void BtnDisconnectHtmlOverlay_Click(object sender, RoutedEventArgs e)
        {
            _htmlOverlaySource?.Stop();
            SetHtmlOverlayActiveState(false);
            SaveCurrentSettings();
        }

        private async void BtnToggleHtmlOverlay_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!IsHtmlOverlayEnabled && (_htmlOverlaySource == null || !_htmlOverlaySource.IsRunning))
                {
                    if (_htmlOverlaySource == null)
                    {
                        Log("HTML Overlay source is not initialized.");
                        return;
                    }
                    string url = TxtHtmlOverlayUrl.Text.Trim();
                    if (!string.IsNullOrEmpty(url))
                    {
                        await _htmlOverlaySource.StartAsync(url);
                    }
                    else
                    {
                        BtnConnectHtmlOverlay_Click(sender, e);
                        return;
                    }
                }
                if (_isDskPvwMode)
                {
                    TogglePvwStagedDsk("Html");
                    return;
                }
                SetHtmlOverlayActiveState(!IsHtmlOverlayEnabled);
                SaveCurrentSettings();
            }
            catch (Exception ex)
            {
                Log($"HTML Overlay toggle error: {ex.Message}");
            }
        }

        private void SetHtmlOverlayActiveState(bool enabled)
        {
            IsHtmlOverlayEnabled = enabled && _htmlOverlaySource != null && _htmlOverlaySource.IsRunning;
            _isUpdatingLogoUi = true;
            try
            {
                if (BtnToggleHtmlOverlay != null)
                {
                    BtnToggleHtmlOverlay.Content = IsHtmlOverlayEnabled ? "CG: ON" : "CG: OFF";
                    BtnToggleHtmlOverlay.Background = IsHtmlOverlayEnabled
                        ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2e, 0x7d, 0x32))
                        : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x42, 0x42, 0x42));
                }
            }
            finally
            {
                _isUpdatingLogoUi = false;
            }
            UpdateHtmlOverlayPreviewElement();
        }

        private void UpdateHtmlOverlayPreviewElement()
        {
            if (PreviewHtmlOverlay == null) return;
            if (!IsHtmlOverlayEnabled)
            {
                PreviewHtmlOverlay.Visibility = Visibility.Collapsed;
                return;
            }
            PreviewHtmlOverlay.Opacity = Math.Clamp(HtmlOverlayOpacityPercent / 100.0, 0.0, 1.0);
            PreviewHtmlOverlay.Visibility = Visibility.Visible;
        }

        private void SldHtmlOverlayOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            HtmlOverlayOpacityPercent = e.NewValue;
            if (TxtHtmlOverlayOpacityVal != null) TxtHtmlOverlayOpacityVal.Text = $"{(int)Math.Round(e.NewValue)}%";
            if (_isUpdatingLogoUi || !IsLoaded) return;
            UpdateHtmlOverlayPreviewElement();
            SaveCurrentSettings();
        }

        // ---------------- NDI CG Overlay Controls ----------------
        private bool _pendingHtmlOverlayEnabled;
        private string? _pendingNdiOverlaySourceName;

        private void SetupNdiOverlaySource()
        {
            _ndiOverlaySource.OnLog = Log;
            _ndiOverlaySource.OnOverlayFrameUpdated = (frame) => {
                CurrentNdiOverlay = frame;
            };
            _ndiOverlaySource.OnPreviewBufferUpdated = (buf) => {
                Application.Current?.Dispatcher?.BeginInvoke(() => {
                    _bmpNdiOverlay.WritePixels(new System.Windows.Int32Rect(0, 0, 480, 270), buf, 480 * 4, 0);
                    if (TxtNdiOverlayPreviewPlaceholder != null && TxtNdiOverlayPreviewPlaceholder.Visibility != Visibility.Collapsed)
                        TxtNdiOverlayPreviewPlaceholder.Visibility = Visibility.Collapsed;
                });
            };
            _ndiOverlaySource.OnStatusChanged = (status, isLive, isError) => {
                Application.Current?.Dispatcher?.BeginInvoke(() => {
                    if (TxtNdiOverlayStatus != null)
                    {
                        TxtNdiOverlayStatus.Text = "Status: " + status;
                        TxtNdiOverlayStatus.Foreground = isError
                            ? System.Windows.Media.Brushes.IndianRed
                            : (isLive ? System.Windows.Media.Brushes.LimeGreen : (System.Windows.Media.Brush)FindResource("TextDim"));
                    }
                    if (!isLive && TxtNdiOverlayPreviewPlaceholder != null)
                        TxtNdiOverlayPreviewPlaceholder.Visibility = Visibility.Visible;

                    bool offline = status == "OFFLINE";
                    BtnConnectNdiOverlay.IsEnabled = offline;
                    BtnDisconnectNdiOverlay.IsEnabled = !offline;
                });
            };
        }

        private async void BtnRefreshNdiOverlay_Click(object sender, RoutedEventArgs e) => await RefreshNdiOverlaySourcesAsync();

        private async Task RefreshNdiOverlaySourcesAsync()
        {
            string? previous = (CmbNdiOverlaySources.SelectedItem as NdiSourceInfo)?.Name ?? _pendingNdiOverlaySourceName;
            BtnRefreshNdiOverlay.IsEnabled = false;
            if (TxtNdiOverlayStatus != null) TxtNdiOverlayStatus.Text = "Status: Searching...";
            try
            {
                var sources = await Task.Run(() => NdiSource.FindSources(2000, Log));

                CmbNdiOverlaySources.ItemsSource = sources;
                CmbNdiOverlaySources.DisplayMemberPath = "Name";
                var match = sources.FirstOrDefault(s => s.Name == previous);
                CmbNdiOverlaySources.SelectedItem = match ?? (sources.Count > 0 ? sources[0] : null);
                Log($"NDI Overlay: found {sources.Count} source(s)");
                if (!_ndiOverlaySource.IsRunning && TxtNdiOverlayStatus != null)
                    TxtNdiOverlayStatus.Text = sources.Count > 0 ? "Status: OFFLINE" : "Status: No sources";
            }
            catch (Exception ex)
            {
                Log("NDI Overlay refresh error: " + ex.Message);
            }
            finally
            {
                BtnRefreshNdiOverlay.IsEnabled = true;
            }
        }

        private void BtnConnectNdiOverlay_Click(object sender, RoutedEventArgs e)
        {
            if (CmbNdiOverlaySources.SelectedItem is not NdiSourceInfo info)
            {
                if (TxtNdiOverlayStatus != null) TxtNdiOverlayStatus.Text = "Status: Select source";
                return;
            }
            _pendingNdiOverlaySourceName = info.Name;
            BtnConnectNdiOverlay.IsEnabled = false;
            BtnDisconnectNdiOverlay.IsEnabled = true;
            _ndiOverlaySource.Start(info.Name, info.Url);
            SaveCurrentSettings();
        }

        private void BtnDisconnectNdiOverlay_Click(object sender, RoutedEventArgs e)
        {
            _ndiOverlaySource.Stop();
            SetNdiOverlayActiveState(false);
            BtnConnectNdiOverlay.IsEnabled = true;
            BtnDisconnectNdiOverlay.IsEnabled = false;
            SaveCurrentSettings();
        }

        private async void BtnToggleNdiOverlay_Click(object sender, RoutedEventArgs e)
        {
            if (!IsNdiOverlayEnabled && !_ndiOverlaySource.IsRunning)
            {
                if (CmbNdiOverlaySources.SelectedItem is NdiSourceInfo)
                {
                    BtnConnectNdiOverlay_Click(sender, e);
                    return;
                }
                else
                {
                    await RefreshNdiOverlaySourcesAsync();
                    if (CmbNdiOverlaySources.SelectedItem is NdiSourceInfo)
                    {
                        BtnConnectNdiOverlay_Click(sender, e);
                        return;
                    }
                }
            }
            if (_isDskPvwMode)
            {
                TogglePvwStagedDsk("Ndi");
                return;
            }
            SetNdiOverlayActiveState(!IsNdiOverlayEnabled);
            SaveCurrentSettings();
        }

        private void SetNdiOverlayActiveState(bool enabled)
        {
            IsNdiOverlayEnabled = enabled && _ndiOverlaySource != null && _ndiOverlaySource.IsRunning;
            _isUpdatingLogoUi = true;
            try
            {
                if (BtnToggleNdiOverlay != null)
                {
                    BtnToggleNdiOverlay.Content = IsNdiOverlayEnabled ? "CG: ON" : "CG: OFF";
                    BtnToggleNdiOverlay.Background = IsNdiOverlayEnabled
                        ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2e, 0x7d, 0x32))
                        : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x42, 0x42, 0x42));
                }
            }
            finally
            {
                _isUpdatingLogoUi = false;
            }
            UpdateNdiOverlayPreviewElement();
        }

        private void UpdateNdiOverlayPreviewElement()
        {
            if (PreviewNdiOverlay == null) return;
            if (!IsNdiOverlayEnabled)
            {
                PreviewNdiOverlay.Visibility = Visibility.Collapsed;
                return;
            }
            PreviewNdiOverlay.Opacity = Math.Clamp(NdiOverlayOpacityPercent / 100.0, 0.0, 1.0);
            PreviewNdiOverlay.Visibility = Visibility.Visible;
        }

        private void SldNdiOverlayOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            NdiOverlayOpacityPercent = e.NewValue;
            if (TxtNdiOverlayOpacityVal != null) TxtNdiOverlayOpacityVal.Text = $"{(int)Math.Round(e.NewValue)}%";
            if (_isUpdatingLogoUi || !IsLoaded) return;
            UpdateNdiOverlayPreviewElement();
            SaveCurrentSettings();
        }

        // ---------------- wTVision R3 FrameServer CG Overlay Controls ----------------
        private void SetupFsOverlaySource()
        {
            _fsOverlaySource.OnLog = Log;
            _fsOverlaySource.OnOverlayFrameUpdated = (frame) => { CurrentFsOverlay = frame; };
            _fsOverlaySource.OnPreviewBufferUpdated = (buf) =>
            {
                Application.Current?.Dispatcher?.BeginInvoke(() =>
                {
                    _bmpFsOverlay.WritePixels(new System.Windows.Int32Rect(0, 0, 480, 270), buf, 480 * 4, 0);
                    if (TxtFsOverlayPreviewPlaceholder != null && TxtFsOverlayPreviewPlaceholder.Visibility != Visibility.Collapsed)
                        TxtFsOverlayPreviewPlaceholder.Visibility = Visibility.Collapsed;
                });
            };
            _fsOverlaySource.OnStatusChanged = (status, isLive, isError) =>
            {
                Application.Current?.Dispatcher?.BeginInvoke(() =>
                {
                    if (TxtFsOverlayStatus != null)
                    {
                        TxtFsOverlayStatus.Text = "Status: " + status;
                        TxtFsOverlayStatus.Foreground = isError
                            ? System.Windows.Media.Brushes.IndianRed
                            : (isLive ? System.Windows.Media.Brushes.LimeGreen : (System.Windows.Media.Brush)FindResource("TextDim"));
                    }
                    if (!isLive && TxtFsOverlayPreviewPlaceholder != null)
                        TxtFsOverlayPreviewPlaceholder.Visibility = Visibility.Visible;

                    bool offline = status == "OFFLINE";
                    if (BtnConnectFsOverlay != null) BtnConnectFsOverlay.IsEnabled = offline;
                    if (BtnDisconnectFsOverlay != null) BtnDisconnectFsOverlay.IsEnabled = !offline;
                });
            };
        }

        private void BtnConnectFsOverlay_Click(object sender, RoutedEventArgs e)
        {
            string ch = CmbFsOverlayChannels?.Text?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(ch)) ch = FrameServerChannels.Defaults[1];
            if (BtnConnectFsOverlay != null) BtnConnectFsOverlay.IsEnabled = false;
            if (BtnDisconnectFsOverlay != null) BtnDisconnectFsOverlay.IsEnabled = true;
            SaveCurrentSettings();
            _fsOverlaySource.Start(ch);
        }

        private void BtnDisconnectFsOverlay_Click(object sender, RoutedEventArgs e)
        {
            _fsOverlaySource.Stop();
            SetFsOverlayActiveState(false);
            if (BtnConnectFsOverlay != null) BtnConnectFsOverlay.IsEnabled = true;
            if (BtnDisconnectFsOverlay != null) BtnDisconnectFsOverlay.IsEnabled = false;
        }

        private void BtnToggleFsOverlay_Click(object sender, RoutedEventArgs e)
        {
            if (!IsFsOverlayEnabled && !_fsOverlaySource.IsRunning)
                BtnConnectFsOverlay_Click(sender, e);
            if (_isDskPvwMode)
            {
                TogglePvwStagedDsk("R3CG");
                return;
            }
            SetFsOverlayActiveState(!IsFsOverlayEnabled);
        }

        private void SetFsOverlayActiveState(bool enabled)
        {
            IsFsOverlayEnabled = enabled && _fsOverlaySource != null && _fsOverlaySource.IsRunning;
            if (BtnToggleFsOverlay != null)
            {
                BtnToggleFsOverlay.Content = IsFsOverlayEnabled ? "CG: ON" : "CG: OFF";
                BtnToggleFsOverlay.Background = IsFsOverlayEnabled
                    ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2e, 0x7d, 0x32))
                    : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x42, 0x42, 0x42));
            }
            UpdateFsOverlayPreviewVisual();
            UpdatePgmPreviewSynthetic();
        }

        private void UpdateFsOverlayPreviewVisual()
        {
            if (PreviewFsOverlay == null) return;
            if (!IsFsOverlayEnabled)
            {
                PreviewFsOverlay.Visibility = Visibility.Collapsed;
                return;
            }
            PreviewFsOverlay.Opacity = Math.Clamp(FsOverlayOpacityPercent / 100.0, 0.0, 1.0);
            PreviewFsOverlay.Visibility = Visibility.Visible;
        }

        private void SldFsOverlayOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            FsOverlayOpacityPercent = e.NewValue;
            if (TxtFsOverlayOpacityVal != null) TxtFsOverlayOpacityVal.Text = $"{(int)Math.Round(e.NewValue)}%";
            UpdateFsOverlayPreviewVisual();
            if (IsLoaded && !_isLoadingSettings) SaveCurrentSettings();
        }

        // ---------------- OMT CG Overlay Controls ----------------
        private void SetupOmtOverlaySource()
        {
            _omtOverlaySource.OnLog = Log;
            _omtOverlaySource.OnOverlayFrameUpdated = (frame) => {
                CurrentOmtOverlay = frame;
            };
            _omtOverlaySource.OnPreviewBufferUpdated = (buf) => {
                Application.Current?.Dispatcher?.BeginInvoke(() => {
                    _bmpOmtOverlay.WritePixels(new System.Windows.Int32Rect(0, 0, 480, 270), buf, 480 * 4, 0);
                    if (TxtOmtOverlayPreviewPlaceholder != null && TxtOmtOverlayPreviewPlaceholder.Visibility != Visibility.Collapsed)
                        TxtOmtOverlayPreviewPlaceholder.Visibility = Visibility.Collapsed;
                });
            };
            _omtOverlaySource.OnStatusChanged = (status, isLive, isError) => {
                Application.Current?.Dispatcher?.BeginInvoke(() => {
                    if (TxtOmtOverlayStatus != null)
                    {
                        TxtOmtOverlayStatus.Text = "Status: " + status;
                        TxtOmtOverlayStatus.Foreground = isError
                            ? System.Windows.Media.Brushes.IndianRed
                            : (isLive ? System.Windows.Media.Brushes.LimeGreen : (System.Windows.Media.Brush)FindResource("TextDim"));
                    }
                    if (!isLive && TxtOmtOverlayPreviewPlaceholder != null)
                        TxtOmtOverlayPreviewPlaceholder.Visibility = Visibility.Visible;

                    bool offline = status == "OFFLINE";
                    if (BtnConnectOmtOverlay != null) BtnConnectOmtOverlay.IsEnabled = offline;
                    if (BtnDisconnectOmtOverlay != null) BtnDisconnectOmtOverlay.IsEnabled = !offline;
                });
            };
        }

        private async void BtnRefreshOmtOverlay_Click(object sender, RoutedEventArgs e) => await RefreshOmtOverlaySourcesAsync();

        private async Task RefreshOmtOverlaySourcesAsync()
        {
            string? previous = CmbOmtOverlaySources?.SelectedItem as string;
            if (BtnRefreshOmtOverlay != null) BtnRefreshOmtOverlay.IsEnabled = false;
            if (TxtOmtOverlayStatus != null) TxtOmtOverlayStatus.Text = "Status: Searching...";
            try
            {
                var sources = await Task.Run(() => OmtSource.FindSources(Log));
                CmbOmtOverlaySources.ItemsSource = sources;
                var match = sources.FirstOrDefault(s => string.Equals(s, previous, StringComparison.OrdinalIgnoreCase));
                CmbOmtOverlaySources.SelectedItem = match ?? (sources.Count > 0 ? sources[0] : null);
                Log($"[OMT CG] Found {sources.Count} source(s)");
                if (!_omtOverlaySource.IsRunning && TxtOmtOverlayStatus != null)
                    TxtOmtOverlayStatus.Text = sources.Count > 0 ? "Status: OFFLINE" : "Status: No sources";
            }
            catch (Exception ex)
            {
                Log("[OMT CG] Refresh error: " + ex.Message);
            }
            finally
            {
                if (BtnRefreshOmtOverlay != null) BtnRefreshOmtOverlay.IsEnabled = true;
            }
        }

        private void BtnConnectOmtOverlay_Click(object sender, RoutedEventArgs e)
        {
            if (CmbOmtOverlaySources.SelectedItem is not string addr || string.IsNullOrWhiteSpace(addr))
            {
                if (TxtOmtOverlayStatus != null) TxtOmtOverlayStatus.Text = "Status: Select source";
                return;
            }
            BtnConnectOmtOverlay.IsEnabled = false;
            BtnDisconnectOmtOverlay.IsEnabled = true;
            _omtOverlaySource.Start(addr);
        }

        private void BtnDisconnectOmtOverlay_Click(object sender, RoutedEventArgs e)
        {
            _omtOverlaySource.Stop();
            SetOmtOverlayActiveState(false);
            BtnConnectOmtOverlay.IsEnabled = true;
            BtnDisconnectOmtOverlay.IsEnabled = false;
        }

        private async void BtnToggleOmtOverlay_Click(object sender, RoutedEventArgs e)
        {
            if (!IsOmtOverlayEnabled && !_omtOverlaySource.IsRunning)
            {
                if (CmbOmtOverlaySources.SelectedItem is string)
                {
                    BtnConnectOmtOverlay_Click(sender, e);
                }
                else
                {
                    await RefreshOmtOverlaySourcesAsync();
                    if (CmbOmtOverlaySources.SelectedItem is string)
                        BtnConnectOmtOverlay_Click(sender, e);
                    else
                        return;
                }
            }
            if (_isDskPvwMode)
            {
                TogglePvwStagedDsk("Omt");
                return;
            }
            SetOmtOverlayActiveState(!IsOmtOverlayEnabled);
        }

        private void SetOmtOverlayActiveState(bool enabled)
        {
            IsOmtOverlayEnabled = enabled && _omtOverlaySource != null && _omtOverlaySource.IsRunning;
            _isUpdatingLogoUi = true;
            try
            {
                if (BtnToggleOmtOverlay != null)
                {
                    BtnToggleOmtOverlay.Content = IsOmtOverlayEnabled ? "CG: ON" : "CG: OFF";
                    BtnToggleOmtOverlay.Background = IsOmtOverlayEnabled
                        ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2e, 0x7d, 0x32))
                        : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x42, 0x42, 0x42));
                }
            }
            finally
            {
                _isUpdatingLogoUi = false;
            }
            UpdateOmtOverlayPreviewElement();
        }

        private void UpdateOmtOverlayPreviewElement()
        {
            if (PreviewOmtOverlay == null) return;
            if (!IsOmtOverlayEnabled)
            {
                PreviewOmtOverlay.Visibility = Visibility.Collapsed;
                return;
            }
            PreviewOmtOverlay.Opacity = Math.Clamp(OmtOverlayOpacityPercent / 100.0, 0.0, 1.0);
            PreviewOmtOverlay.Visibility = Visibility.Visible;
        }

        private void SldOmtOverlayOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            OmtOverlayOpacityPercent = e.NewValue;
            if (TxtOmtOverlayOpacityVal != null) TxtOmtOverlayOpacityVal.Text = $"{(int)Math.Round(e.NewValue)}%";
            if (_isUpdatingLogoUi || !IsLoaded) return;
            UpdateOmtOverlayPreviewElement();
        }

        // ==================== HORIZONTAL SCROLL TICKER OVERLAY ====================
        internal sealed class PreparedTickerStrip
        {
            public int StripWidth;
            public int BarHeight;
            public byte[] Y = Array.Empty<byte>();
            public byte[] U = Array.Empty<byte>();
            public byte[] V = Array.Empty<byte>();
            public byte[] A = Array.Empty<byte>();
            public byte[] PreviewStripBgra = Array.Empty<byte>();
            public int PreviewWidth;
            public int PreviewHeight;
        }

        public static volatile bool IsTickerOverlayEnabled = false;
        public static string TickerText = "BREAKING NEWS  •  Welcome to the live broadcast  •  ";
        public static double TickerSpeedPx = 140.0;
        public static double TickerFontSize = 32.0;
        public static double TickerYPercent = 93.0;
        public static double TickerOpacityPercent = 90.0;
        public static string TickerBgColorHex = "#0F172A";
        public static string TickerTextColorHex = "#FFFFFF";

        internal static volatile PreparedTickerStrip? _currentTickerStrip;
        internal static long _tickerStartTick = Stopwatch.GetTimestamp();
        private System.Windows.Threading.DispatcherTimer? _tickerPreviewTimer;
        private System.Windows.Media.Imaging.WriteableBitmap? _bmpTickerPreview;
        private byte[]? _tickerPreviewFrameBuf;

        private static System.Drawing.Color ParseHexColor(string hex, System.Drawing.Color fallback)
        {
            try
            {
                var c = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
                return System.Drawing.Color.FromArgb(255, c.R, c.G, c.B);
            }
            catch { return fallback; }
        }

        private static void ConvertPbgraToUyvyAlpha(byte[] pbgra, int width, int height, byte[] outY, byte[] outU, byte[] outV, byte[] outA)
        {
            int total = width * height;
            for (int i = 0; i < total; i++)
            {
                int si = i * 4;
                byte a = pbgra[si + 3];
                if (a == 0)
                {
                    outY[i] = 16; outU[i] = 128; outV[i] = 128; outA[i] = 0;
                    continue;
                }
                int b = pbgra[si];
                int g = pbgra[si + 1];
                int r = pbgra[si + 2];
                if (a < 255)
                {
                    b = Math.Min(255, (b * 255 + (a >> 1)) / a);
                    g = Math.Min(255, (g * 255 + (a >> 1)) / a);
                    r = Math.Min(255, (r * 255 + (a >> 1)) / a);
                }

                int yVal = ((66 * r + 129 * g + 25 * b + 128) >> 8) + 16;
                int uVal = ((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128;
                int vVal = ((112 * r - 94 * g - 18 * b + 128) >> 8) + 128;

                outY[i] = (byte)Math.Clamp(yVal, 16, 235);
                outU[i] = (byte)Math.Clamp(uVal, 16, 240);
                outV[i] = (byte)Math.Clamp(vVal, 16, 240);
                outA[i] = a;
            }
        }

        // 1-2-1 vertical broadcast deflicker on planar Y/U/V/A so 1080i DeckLink output has smooth glyph edges
        private static void ApplyVerticalDeflickerPlanar(int width, int height, byte[] yArr, byte[] uArr, byte[] vArr, byte[] aArr)
        {
            if (height < 3 || width <= 0) return;
            byte[] yCopy = (byte[])yArr.Clone();
            byte[] uCopy = (byte[])uArr.Clone();
            byte[] vCopy = (byte[])vArr.Clone();
            byte[] aCopy = (byte[])aArr.Clone();

            for (int y = 1; y < height - 1; y++)
            {
                int rowTop = (y - 1) * width;
                int rowMid = y * width;
                int rowBot = (y + 1) * width;
                for (int x = 0; x < width; x++)
                {
                    int aT = aCopy[rowTop + x];
                    int aM = aCopy[rowMid + x];
                    int aB = aCopy[rowBot + x];
                    int aSum = aT + (aM << 1) + aB;
                    aArr[rowMid + x] = (byte)((aSum + 2) >> 2);
                    if (aSum > 0)
                    {
                        yArr[rowMid + x] = (byte)((yCopy[rowTop + x] * aT + yCopy[rowMid + x] * (aM << 1) + yCopy[rowBot + x] * aB + (aSum >> 1)) / aSum);
                        uArr[rowMid + x] = (byte)((uCopy[rowTop + x] * aT + uCopy[rowMid + x] * (aM << 1) + uCopy[rowBot + x] * aB + (aSum >> 1)) / aSum);
                        vArr[rowMid + x] = (byte)((vCopy[rowTop + x] * aT + vCopy[rowMid + x] * (aM << 1) + vCopy[rowBot + x] * aB + (aSum >> 1)) / aSum);
                    }
                }
            }
        }

        internal static System.Windows.Media.Color ParseMediaColor(string hex, System.Windows.Media.Color fallback)
        {
            try
            {
                return (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
            }
            catch { return fallback; }
        }

        internal void RebuildTickerStrip()
        {
            string text = string.IsNullOrWhiteSpace(TickerText) ? " " : TickerText;
            double fontSize = Math.Clamp(TickerFontSize, 16.0, 72.0);
            int barHeight = Math.Clamp((int)Math.Round(fontSize * 1.7), 40, 130);
            byte bgAlpha = (byte)Math.Clamp((int)Math.Round(255.0 * Math.Clamp(TickerOpacityPercent, 10.0, 100.0) / 100.0), 0, 255);
            var bgColor = ParseMediaColor(TickerBgColorHex, System.Windows.Media.Color.FromRgb(15, 23, 42));
            var txtColor = ParseMediaColor(TickerTextColorHex, System.Windows.Media.Colors.White);

            var typeface = new System.Windows.Media.Typeface(
                new System.Windows.Media.FontFamily("Segoe UI"),
                FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

            var formatted = new System.Windows.Media.FormattedText(
                text,
                System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typeface,
                fontSize,
                new System.Windows.Media.SolidColorBrush(txtColor),
                1.0);

            int stripWidth = Math.Max(1920, (int)Math.Ceiling(formatted.WidthIncludingTrailingWhitespace) + 140);
            stripWidth += stripWidth & 1;

            var strip = new PreparedTickerStrip
            {
                StripWidth = stripWidth,
                BarHeight = barHeight,
                Y = new byte[stripWidth * barHeight],
                U = new byte[stripWidth * barHeight],
                V = new byte[stripWidth * barHeight],
                A = new byte[stripWidth * barHeight]
            };

            var dv = new System.Windows.Media.DrawingVisual();
            System.Windows.Media.TextOptions.SetTextRenderingMode(dv, System.Windows.Media.TextRenderingMode.Grayscale);
            System.Windows.Media.TextOptions.SetTextFormattingMode(dv, System.Windows.Media.TextFormattingMode.Ideal);
            using (var dc = dv.RenderOpen())
            {
                var bgBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(bgAlpha, bgColor.R, bgColor.G, bgColor.B));
                var accentBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(Math.Max(bgAlpha, (byte)220), 239, 68, 68));
                dc.DrawRectangle(bgBrush, null, new Rect(0, 0, stripWidth, barHeight));
                dc.DrawRectangle(accentBrush, null, new Rect(0, 0, stripWidth, 3));
                double textY = (barHeight - formatted.Height) * 0.5;
                dc.DrawText(formatted, new System.Windows.Point(40, textY));
            }

            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(stripWidth, barHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            rtb.Render(dv);
            byte[] pbgra = new byte[stripWidth * barHeight * 4];
            rtb.CopyPixels(pbgra, stripWidth * 4, 0);
            ConvertPbgraToUyvyAlpha(pbgra, stripWidth, barHeight, strip.Y, strip.U, strip.V, strip.A);
            ApplyVerticalDeflickerPlanar(stripWidth, barHeight, strip.Y, strip.U, strip.V, strip.A);

            int pw = Math.Max(480, stripWidth / 4);
            int ph = Math.Max(10, barHeight / 4);
            strip.PreviewWidth = pw;
            strip.PreviewHeight = ph;
            strip.PreviewStripBgra = new byte[pw * ph * 4];
            var pDv = new System.Windows.Media.DrawingVisual();
            System.Windows.Media.RenderOptions.SetBitmapScalingMode(pDv, System.Windows.Media.BitmapScalingMode.HighQuality);
            using (var pdc = pDv.RenderOpen())
            {
                pdc.DrawImage(rtb, new Rect(0, 0, pw, ph));
            }
            var pRtb = new System.Windows.Media.Imaging.RenderTargetBitmap(pw, ph, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            pRtb.Render(pDv);
            pRtb.CopyPixels(strip.PreviewStripBgra, pw * 4, 0);

            _currentTickerStrip = strip;
        }

        private static unsafe void BlendTickerUyvy(byte* uyvyBuffer) => ProgramCompositor.BlendTickerUyvy(uyvyBuffer);

        private void EnsureTickerPreviewTimer()
        {
            if (_tickerPreviewTimer != null) return;
            _tickerPreviewTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(33)
            };
            _tickerPreviewTimer.Tick += (_, __) =>
            {
                UpdateTickerPreviewElement();
                UpdateBreakingNewsPreviewElement();
                UpdateCreditsPreviewElement();
                UpdateTeleprompterPreviewElement();
                if (IsCaptionsOverlayEnabled) CaptionsEngine.CheckAutoClear(CaptionsAutoClearSec);
                UpdateClockPreviewElement();
                TickLowerThirdAndScoreboard();
            };
            _tickerPreviewTimer.Start();
        }

        internal void UpdateTickerPreviewElement()
        {
            if (PreviewTickerOverlay == null) return;
            if (!IsTickerOverlayEnabled)
            {
                PreviewTickerOverlay.Visibility = Visibility.Collapsed;
                return;
            }

            var strip = _currentTickerStrip;
            if (strip == null || strip.PreviewWidth <= 0 || strip.PreviewHeight <= 0)
            {
                PreviewTickerOverlay.Visibility = Visibility.Collapsed;
                return;
            }

            int ph = strip.PreviewHeight;
            int pw = strip.PreviewWidth;
            if (_bmpTickerPreview == null || _bmpTickerPreview.PixelHeight != ph)
            {
                _bmpTickerPreview = new System.Windows.Media.Imaging.WriteableBitmap(480, ph, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                PreviewTickerOverlay.Source = _bmpTickerPreview;
                _tickerPreviewFrameBuf = new byte[480 * ph * 4];
            }

            double elapsed = (Stopwatch.GetTimestamp() - _tickerStartTick) / (double)Stopwatch.Frequency;
            int scrollPx = (int)(elapsed * Math.Max(10.0, TickerSpeedPx) / 4.0) % pw;
            if (scrollPx < 0) scrollPx += pw;

            byte[] dst = _tickerPreviewFrameBuf!;
            byte[] src = strip.PreviewStripBgra;
            int firstPart = Math.Min(480, pw - scrollPx);
            int secondPart = 480 - firstPart;
            for (int y = 0; y < ph; y++)
            {
                int dstRow = y * 480 * 4;
                int srcRow = y * pw * 4;
                Buffer.BlockCopy(src, srcRow + scrollPx * 4, dst, dstRow, firstPart * 4);
                if (secondPart > 0)
                {
                    Buffer.BlockCopy(src, srcRow, dst, dstRow + firstPart * 4, secondPart * 4);
                }
            }

            _bmpTickerPreview.WritePixels(new Int32Rect(0, 0, 480, ph), dst, 480 * 4, 0);
            double topPx = (270.0 - ph) * (Math.Clamp(TickerYPercent, 0.0, 100.0) / 100.0);
            PreviewTickerOverlay.Width = 480;
            PreviewTickerOverlay.Height = ph;
            System.Windows.Controls.Canvas.SetLeft(PreviewTickerOverlay, 0);
            System.Windows.Controls.Canvas.SetTop(PreviewTickerOverlay, topPx);
            PreviewTickerOverlay.Visibility = Visibility.Visible;
        }

        internal void SetTickerOverlayActiveState(bool enabled)
        {
            bool changed = IsTickerOverlayEnabled != enabled;
            IsTickerOverlayEnabled = enabled;
            if (changed) AsRunLogger.RecordEvent("DSK", "TICKER", enabled ? "ON" : "OFF");
            if (enabled)
            {
                _tickerStartTick = Stopwatch.GetTimestamp();
                if (_currentTickerStrip == null) RebuildTickerStrip();
                EnsureTickerPreviewTimer();
            }
            if (BtnToggleTicker != null)
            {
                BtnToggleTicker.Content = enabled ? "TICKER: ON" : "TICKER: OFF";
                BtnToggleTicker.Background = new System.Windows.Media.SolidColorBrush(
                    enabled ? System.Windows.Media.Color.FromRgb(46, 125, 50) : System.Windows.Media.Color.FromRgb(66, 66, 66));
            }
            _tickerEditorWindow?.RefreshToggleButton();
            UpdateTickerPreviewElement();
        }

        private void BtnToggleTicker_Click(object sender, RoutedEventArgs e)
        {
            if (_isDskPvwMode) { TogglePvwStagedDsk("Ticker"); return; }
            SetTickerOverlayActiveState(!IsTickerOverlayEnabled);
            SaveCurrentSettings();
        }

        private TickerEditorWindow? _tickerEditorWindow;

        private void BtnOpenTickerEditor_Click(object sender, RoutedEventArgs e)
        {
            if (_tickerEditorWindow != null && _tickerEditorWindow.IsVisible)
            {
                BringWindowToFront(_tickerEditorWindow);
                return;
            }
            _tickerEditorWindow = new TickerEditorWindow(this, _tickerItems);
            DskLivePgmPreviewBox.Attach(_tickerEditorWindow, this, "Ticker");
            _tickerEditorWindow.Closed += (_, __) => _tickerEditorWindow = null;
            _tickerEditorWindow.Show();
        }

        public sealed class TickerItemRow
        {
            public bool IsSelected { get; set; } = true;
            public string Text { get; set; } = "";
        }

        private readonly System.Collections.ObjectModel.ObservableCollection<TickerItemRow> _tickerItems = new();

        public static string DataSourcePathOrUrl = "";
        public static int DataSourceAutoRefreshSec = 0;

        internal void ApplyDataRowsToTicker(System.Collections.Generic.IEnumerable<string> lines, bool autoEnable = false)
        {
            _tickerItems.Clear();
            foreach (var line in lines)
            {
                if (!string.IsNullOrWhiteSpace(line))
                    _tickerItems.Add(new TickerItemRow { IsSelected = true, Text = line.Trim() });
            }
            SyncTickerTextFromGrid(saveSettings: true);
            if (autoEnable && !IsTickerOverlayEnabled)
                SetTickerOverlayActiveState(true);
        }

        internal void ApplyDataRowsToBreakingNews(System.Collections.Generic.IEnumerable<string> lines, bool autoEnable = false)
        {
            _breakingNewsItems.Clear();
            foreach (var line in lines)
            {
                if (!string.IsNullOrWhiteSpace(line))
                    _breakingNewsItems.Add(new TickerItemRow { IsSelected = true, Text = line.Trim() });
            }
            SyncBreakingNewsFromGrid(saveSettings: true);
            if (autoEnable && !IsBreakingNewsEnabled)
                SetBreakingNewsActiveState(true);
        }

        internal void SyncTickerTextFromGrid(bool saveSettings = true)
        {
            var selected = new System.Collections.Generic.List<string>();
            foreach (var item in _tickerItems)
            {
                if (item.IsSelected && !string.IsNullOrWhiteSpace(item.Text))
                    selected.Add(item.Text.Trim());
            }
            TickerText = selected.Count > 0 ? string.Join("   •   ", selected) + "   •   " : " ";
            if (TxtTickerSummary != null)
            {
                TxtTickerSummary.Text = selected.Count == 1
                    ? "1 item selected"
                    : $"{selected.Count} items selected";
            }
            RebuildTickerStrip();
            UpdateTickerPreviewElement();
            if (saveSettings) SaveCurrentSettings();
        }

        // ==================== BREAKING NEWS OVERLAY ====================
        internal sealed class PreparedBreakingSlide
        {
            public int Width;
            public int Height;
            public int StartX;
            public byte[] Y = Array.Empty<byte>();
            public byte[] U = Array.Empty<byte>();
            public byte[] V = Array.Empty<byte>();
            public byte[] A = Array.Empty<byte>();
            public byte[] PreviewBgra = Array.Empty<byte>();
            public int PreviewWidth;
            public int PreviewHeight;
            public int PreviewStartX;
        }

        public static volatile bool IsBreakingNewsEnabled = false;
        public static string BreakingNewsBadgeText = "BREAKING NEWS";
        public static string BreakingNewsBadgeColorHex = "#DC2626";
        public static string BreakingNewsBgColorHex = "#0F172A";
        public static string BreakingNewsTextColorHex = "#FFFFFF";
        public static double BreakingNewsHoldSeconds = 5.0;
        public static double BreakingNewsFontSize = 30.0;
        public static double BreakingNewsYPercent = 82.0;
        public static double BreakingNewsOpacityPercent = 95.0;

        private static volatile System.Collections.Generic.List<PreparedBreakingSlide> _breakingSlides = new();
        private static long _breakingStartTick = Stopwatch.GetTimestamp();
        private readonly System.Collections.ObjectModel.ObservableCollection<TickerItemRow> _breakingNewsItems = new();
        private TickerEditorWindow? _breakingEditorWindow;
        private System.Windows.Media.Imaging.WriteableBitmap? _bmpBreakingPreview;
        private byte[]? _breakingPreviewFrameBuf;

        internal void RebuildBreakingNewsSlides()
        {
            var activeHeadlines = new System.Collections.Generic.List<string>();
            foreach (var item in _breakingNewsItems)
            {
                if (item.IsSelected && !string.IsNullOrWhiteSpace(item.Text))
                    activeHeadlines.Add(item.Text.Trim());
            }

            double fontSize = Math.Clamp(BreakingNewsFontSize, 16.0, 72.0);
            int barHeight = Math.Clamp((int)Math.Round(fontSize * 1.75), 44, 136);
            int bannerWidth = 1760; // 80px broadcast safe margin left & right
            int startX = 80;
            byte bgAlpha = (byte)Math.Clamp((int)Math.Round(255.0 * Math.Clamp(BreakingNewsOpacityPercent, 10.0, 100.0) / 100.0), 0, 255);
            var badgeColor = ParseMediaColor(BreakingNewsBadgeColorHex, System.Windows.Media.Color.FromRgb(220, 38, 38));
            var bgColor = ParseMediaColor(BreakingNewsBgColorHex, System.Windows.Media.Color.FromRgb(15, 23, 42));
            var txtColor = ParseMediaColor(BreakingNewsTextColorHex, System.Windows.Media.Colors.White);
            string badgeLabel = string.IsNullOrWhiteSpace(BreakingNewsBadgeText) ? "BREAKING NEWS" : BreakingNewsBadgeText.Trim();

            var typeface = new System.Windows.Media.Typeface(
                new System.Windows.Media.FontFamily("Segoe UI"),
                FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

            var badgeFormatted = new System.Windows.Media.FormattedText(
                badgeLabel,
                System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typeface,
                fontSize * 0.85,
                System.Windows.Media.Brushes.White,
                1.0);

            int badgeW = Math.Clamp((int)Math.Ceiling(badgeFormatted.Width) + 40, 160, 460);
            var badgeBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(Math.Max(bgAlpha, (byte)230), badgeColor.R, badgeColor.G, badgeColor.B));
            var bgBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(bgAlpha, bgColor.R, bgColor.G, bgColor.B));
            var txtBrush = new System.Windows.Media.SolidColorBrush(txtColor);

            var newSlides = new System.Collections.Generic.List<PreparedBreakingSlide>();
            foreach (string headline in activeHeadlines)
            {
                var slide = new PreparedBreakingSlide
                {
                    Width = bannerWidth,
                    Height = barHeight,
                    StartX = startX,
                    Y = new byte[bannerWidth * barHeight],
                    U = new byte[bannerWidth * barHeight],
                    V = new byte[bannerWidth * barHeight],
                    A = new byte[bannerWidth * barHeight]
                };

                var headFormatted = new System.Windows.Media.FormattedText(
                    headline,
                    System.Globalization.CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    typeface,
                    fontSize,
                    txtBrush,
                    1.0)
                {
                    MaxTextWidth = Math.Max(100, bannerWidth - badgeW - 44),
                    MaxLineCount = 1,
                    Trimming = TextTrimming.CharacterEllipsis
                };

                var dv = new System.Windows.Media.DrawingVisual();
                System.Windows.Media.TextOptions.SetTextRenderingMode(dv, System.Windows.Media.TextRenderingMode.Grayscale);
                System.Windows.Media.TextOptions.SetTextFormattingMode(dv, System.Windows.Media.TextFormattingMode.Ideal);
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(bgBrush, null, new Rect(0, 0, bannerWidth, barHeight));
                    dc.DrawRectangle(badgeBrush, null, new Rect(0, 0, badgeW, barHeight));
                    dc.DrawRectangle(badgeBrush, null, new Rect(0, barHeight - 3, bannerWidth, 3));

                    double badgeY = (barHeight - badgeFormatted.Height) * 0.5;
                    dc.DrawText(badgeFormatted, new System.Windows.Point(20, badgeY));

                    double headY = (barHeight - headFormatted.Height) * 0.5;
                    dc.DrawText(headFormatted, new System.Windows.Point(badgeW + 22, headY));
                }

                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(bannerWidth, barHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                rtb.Render(dv);
                byte[] pbgra = new byte[bannerWidth * barHeight * 4];
                rtb.CopyPixels(pbgra, bannerWidth * 4, 0);
                ConvertPbgraToUyvyAlpha(pbgra, bannerWidth, barHeight, slide.Y, slide.U, slide.V, slide.A);
                ApplyVerticalDeflickerPlanar(bannerWidth, barHeight, slide.Y, slide.U, slide.V, slide.A);

                int pw = bannerWidth / 2;
                int ph = Math.Max(16, barHeight / 2);
                slide.PreviewWidth = pw;
                slide.PreviewHeight = ph;
                slide.PreviewStartX = startX / 4;
                slide.PreviewBgra = new byte[pw * ph * 4];
                var pDv = new System.Windows.Media.DrawingVisual();
                System.Windows.Media.RenderOptions.SetBitmapScalingMode(pDv, System.Windows.Media.BitmapScalingMode.HighQuality);
                using (var pdc = pDv.RenderOpen())
                {
                    pdc.DrawImage(rtb, new Rect(0, 0, pw, ph));
                }
                var pRtb = new System.Windows.Media.Imaging.RenderTargetBitmap(pw, ph, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                pRtb.Render(pDv);
                pRtb.CopyPixels(slide.PreviewBgra, pw * 4, 0);

                newSlides.Add(slide);
            }

            _breakingSlides = newSlides;
        }

        internal static void GetActiveBreakingSlide(out PreparedBreakingSlide? slide, out double wipeFraction)
        {
            var slides = _breakingSlides;
            if (slides == null || slides.Count == 0)
            {
                slide = null;
                wipeFraction = 1.0;
                return;
            }
            double hold = Math.Clamp(BreakingNewsHoldSeconds, 1.0, 60.0);
            double elapsed = (Stopwatch.GetTimestamp() - _breakingStartTick) / (double)Stopwatch.Frequency;
            if (elapsed < 0) elapsed = 0;
            int idx = (int)(elapsed / hold) % slides.Count;
            double phase = elapsed % hold;
            wipeFraction = Math.Clamp(phase / 0.30, 0.0, 1.0);
            slide = slides[idx];
        }

        private static unsafe void BlendBreakingNewsUyvy(byte* uyvyBuffer) => ProgramCompositor.BlendBreakingNewsUyvy(uyvyBuffer);

        internal void UpdateBreakingNewsPreviewElement()
        {
            if (PreviewBreakingNewsOverlay == null) return;
            if (!IsBreakingNewsEnabled)
            {
                PreviewBreakingNewsOverlay.Visibility = Visibility.Collapsed;
                return;
            }

            GetActiveBreakingSlide(out var slide, out double wipe);
            if (slide == null || slide.PreviewWidth <= 0 || slide.PreviewHeight <= 0)
            {
                PreviewBreakingNewsOverlay.Visibility = Visibility.Collapsed;
                return;
            }

            int pw = slide.PreviewWidth;
            int ph = slide.PreviewHeight;
            if (_bmpBreakingPreview == null || _bmpBreakingPreview.PixelWidth != pw || _bmpBreakingPreview.PixelHeight != ph)
            {
                _bmpBreakingPreview = new System.Windows.Media.Imaging.WriteableBitmap(pw, ph, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                PreviewBreakingNewsOverlay.Source = _bmpBreakingPreview;
                _breakingPreviewFrameBuf = new byte[pw * ph * 4];
            }

            int revealPx = Math.Clamp((int)(pw * wipe), 0, pw);
            byte[] dst = _breakingPreviewFrameBuf!;
            Array.Clear(dst, 0, dst.Length);
            if (revealPx > 0)
            {
                for (int y = 0; y < ph; y++)
                {
                    Buffer.BlockCopy(slide.PreviewBgra, y * pw * 4, dst, y * pw * 4, revealPx * 4);
                }
            }

            _bmpBreakingPreview.WritePixels(new Int32Rect(0, 0, pw, ph), dst, pw * 4, 0);
            double dispW = slide.Width / 4.0;
            double dispH = slide.Height / 4.0;
            double topPx = (270.0 - dispH) * (Math.Clamp(BreakingNewsYPercent, 0.0, 100.0) / 100.0);
            PreviewBreakingNewsOverlay.Width = dispW;
            PreviewBreakingNewsOverlay.Height = dispH;
            System.Windows.Controls.Canvas.SetLeft(PreviewBreakingNewsOverlay, slide.PreviewStartX);
            System.Windows.Controls.Canvas.SetTop(PreviewBreakingNewsOverlay, topPx);
            PreviewBreakingNewsOverlay.Visibility = Visibility.Visible;
        }

        internal void SetBreakingNewsActiveState(bool enabled)
        {
            IsBreakingNewsEnabled = enabled;
            if (enabled)
            {
                _breakingStartTick = Stopwatch.GetTimestamp();
                if (_breakingSlides.Count == 0) RebuildBreakingNewsSlides();
                EnsureTickerPreviewTimer();
            }
            if (BtnToggleBreaking != null)
            {
                BtnToggleBreaking.Content = enabled ? "BREAKING: ON" : "BREAKING: OFF";
                BtnToggleBreaking.Background = new System.Windows.Media.SolidColorBrush(
                    enabled ? System.Windows.Media.Color.FromRgb(46, 125, 50) : System.Windows.Media.Color.FromRgb(66, 66, 66));
            }
            _breakingEditorWindow?.RefreshToggleButton();
            UpdateBreakingNewsPreviewElement();
        }

        private void BtnToggleBreaking_Click(object sender, RoutedEventArgs e)
        {
            if (_isDskPvwMode) { TogglePvwStagedDsk("Breaking"); return; }
            SetBreakingNewsActiveState(!IsBreakingNewsEnabled);
            SaveCurrentSettings();
        }

        private void BtnOpenBreakingEditor_Click(object sender, RoutedEventArgs e)
        {
            if (_breakingEditorWindow != null && _breakingEditorWindow.IsVisible)
            {
                BringWindowToFront(_breakingEditorWindow);
                return;
            }
            _breakingEditorWindow = new TickerEditorWindow(this, _breakingNewsItems, isBreakingNews: true);
            DskLivePgmPreviewBox.Attach(_breakingEditorWindow, this, "Breaking");
            _breakingEditorWindow.Closed += (_, __) => _breakingEditorWindow = null;
            _breakingEditorWindow.Show();
        }

        internal void SyncBreakingNewsFromGrid(bool saveSettings = true)
        {
            int selectedCount = 0;
            foreach (var item in _breakingNewsItems)
            {
                if (item.IsSelected && !string.IsNullOrWhiteSpace(item.Text))
                    selectedCount++;
            }
            if (TxtBreakingSummary != null)
            {
                TxtBreakingSummary.Text = selectedCount == 1
                    ? "1 item selected"
                    : $"{selectedCount} items selected";
            }
            RebuildBreakingNewsSlides();
            UpdateBreakingNewsPreviewElement();
            if (saveSettings) SaveCurrentSettings();
        }

        // ==================== CLOCK / DATE / DAY OVERLAY ====================
        internal sealed class PreparedClockPill
        {
            public int Width;
            public int Height;
            public byte[] Y = Array.Empty<byte>();
            public byte[] U = Array.Empty<byte>();
            public byte[] V = Array.Empty<byte>();
            public byte[] A = Array.Empty<byte>();
            public byte[] PreviewBgra = Array.Empty<byte>();
            public int PreviewWidth;
            public int PreviewHeight;
        }

        public static volatile bool IsClockOverlayEnabled = false;
        public static bool ClockShowTime = true;
        public static bool ClockShowDate = true;
        public static bool ClockShowDay = true;
        public static string ClockTimeFormat = "hh:mm:ss tt";
        public static string ClockDateFormat = "dd MMM yyyy";
        public static string ClockDayFormat = "dddd";
        public static double ClockHoldSeconds = 3.0;
        public static double ClockFontSize = 26.0;
        public static double ClockXPercent = 96.0;
        public static double ClockYPercent = 5.0;
        public static double ClockOpacityPercent = 90.0;
        public static string ClockBgColorHex = "#0F172A";
        public static string ClockTextColorHex = "#FFFFFF";
        public static string ClockTimerMode = "Clock"; // "Clock", "CountUp", "CountDown"
        public static bool ClockTimerRunning = false;
        public static int ClockTimerStartSeconds = 300;
        public static int ClockTimerSeconds = 300;
        private static long _lastClockTimerTick = Stopwatch.GetTimestamp();

        internal static volatile PreparedClockPill? _currentClockPill;
        private static long _clockStartTick = Stopwatch.GetTimestamp();
        private string _lastClockText = "";
        private volatile bool _clockDirty = true;
        private ClockEditorWindow? _clockEditorWindow;
        private System.Windows.Media.Imaging.WriteableBitmap? _bmpClockPreview;

        private string GetCurrentClockDisplayText()
        {
            if (ClockTimerMode == "CountUp" || ClockTimerMode == "CountDown")
            {
                if (ClockTimerRunning)
                {
                    long now = Stopwatch.GetTimestamp();
                    double dt = (now - _lastClockTimerTick) / (double)Stopwatch.Frequency;
                    if (dt >= 1.0)
                    {
                        int steps = (int)dt;
                        _lastClockTimerTick += (long)(steps * Stopwatch.Frequency);
                        if (ClockTimerMode == "CountUp")
                            ClockTimerSeconds += steps;
                        else
                        {
                            ClockTimerSeconds = Math.Max(0, ClockTimerSeconds - steps);
                            if (ClockTimerSeconds == 0) ClockTimerRunning = false;
                        }
                    }
                }
                else
                {
                    _lastClockTimerTick = Stopwatch.GetTimestamp();
                }

                int s = Math.Max(0, ClockTimerSeconds);
                int hrs = s / 3600;
                int mins = (s % 3600) / 60;
                int secs = s % 60;
                return hrs > 0 ? $"{hrs:00}:{mins:00}:{secs:00}" : $"{mins:00}:{secs:00}";
            }

            var formats = new System.Collections.Generic.List<string>(3);
            if (ClockShowTime) formats.Add(string.IsNullOrWhiteSpace(ClockTimeFormat) ? "hh:mm:ss tt" : ClockTimeFormat);
            if (ClockShowDate) formats.Add(string.IsNullOrWhiteSpace(ClockDateFormat) ? "dd MMM yyyy" : ClockDateFormat);
            if (ClockShowDay) formats.Add(string.IsNullOrWhiteSpace(ClockDayFormat) ? "dddd" : ClockDayFormat);
            if (formats.Count == 0) return "";

            double hold = Math.Clamp(ClockHoldSeconds, 1.0, 60.0);
            double elapsed = (Stopwatch.GetTimestamp() - _clockStartTick) / (double)Stopwatch.Frequency;
            if (elapsed < 0) elapsed = 0;
            int idx = (int)(elapsed / hold) % formats.Count;
            try { return DateTime.Now.ToString(formats[idx]); }
            catch { return DateTime.Now.ToString("hh:mm:ss tt"); }
        }

        private void EnsureClockPillUpToDate()
        {
            string text = GetCurrentClockDisplayText();
            if (string.IsNullOrWhiteSpace(text))
            {
                _currentClockPill = null;
                _lastClockText = "";
                return;
            }

            if (!_clockDirty && string.Equals(text, _lastClockText, StringComparison.Ordinal))
                return;

            _clockDirty = false;
            _lastClockText = text;

            double fontSize = Math.Clamp(ClockFontSize, 16.0, 64.0);
            int pillH = Math.Clamp((int)Math.Round(fontSize * 1.65), 36, 110);
            byte bgAlpha = (byte)Math.Clamp((int)Math.Round(255.0 * Math.Clamp(ClockOpacityPercent, 10.0, 100.0) / 100.0), 0, 255);
            var bgColor = ParseMediaColor(ClockBgColorHex, System.Windows.Media.Color.FromRgb(15, 23, 42));
            var txtColor = ParseMediaColor(ClockTextColorHex, System.Windows.Media.Colors.White);

            var typeface = new System.Windows.Media.Typeface(
                new System.Windows.Media.FontFamily("Segoe UI"),
                FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

            var txtBrush = new System.Windows.Media.SolidColorBrush(txtColor);
            var formatted = new System.Windows.Media.FormattedText(
                text,
                System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typeface,
                fontSize,
                txtBrush,
                1.0);

            // Compute fixed pill width from the widest enabled format (using a wide reference date: Wednesday 30 Sep 2026 12:58:58 PM)
            double maxTextWidth = formatted.Width;
            var wideRef = new DateTime(2026, 9, 30, 12, 58, 58);
            var enabledFormats = new System.Collections.Generic.List<string>(3);
            if (ClockShowTime) enabledFormats.Add(string.IsNullOrWhiteSpace(ClockTimeFormat) ? "hh:mm:ss tt" : ClockTimeFormat);
            if (ClockShowDate) enabledFormats.Add(string.IsNullOrWhiteSpace(ClockDateFormat) ? "dd MMM yyyy" : ClockDateFormat);
            if (ClockShowDay) enabledFormats.Add(string.IsNullOrWhiteSpace(ClockDayFormat) ? "dddd" : ClockDayFormat);
            foreach (string fmt in enabledFormats)
            {
                string sample;
                try { sample = wideRef.ToString(fmt); }
                catch { sample = text; }
                var sf = new System.Windows.Media.FormattedText(
                    sample,
                    System.Globalization.CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    typeface,
                    fontSize,
                    txtBrush,
                    1.0);
                if (sf.Width > maxTextWidth) maxTextWidth = sf.Width;
            }

            int pillW = Math.Clamp((int)Math.Ceiling(maxTextWidth) + 44, 180, 900);
            pillW += pillW & 1;

            var pill = new PreparedClockPill
            {
                Width = pillW,
                Height = pillH,
                Y = new byte[pillW * pillH],
                U = new byte[pillW * pillH],
                V = new byte[pillW * pillH],
                A = new byte[pillW * pillH]
            };

            var dv = new System.Windows.Media.DrawingVisual();
            System.Windows.Media.TextOptions.SetTextRenderingMode(dv, System.Windows.Media.TextRenderingMode.Grayscale);
            System.Windows.Media.TextOptions.SetTextFormattingMode(dv, System.Windows.Media.TextFormattingMode.Ideal);
            using (var dc = dv.RenderOpen())
            {
                var bgBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(bgAlpha, bgColor.R, bgColor.G, bgColor.B));
                var accentBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(Math.Max(bgAlpha, (byte)220), 56, 189, 248));
                dc.DrawRoundedRectangle(bgBrush, null, new Rect(0, 0, pillW, pillH), 6, 6);
                dc.DrawRectangle(accentBrush, null, new Rect(0, 4, 4, pillH - 8));
                double textX = Math.Max(14.0, (pillW - formatted.Width) * 0.5 + 2.0);
                double textY = (pillH - formatted.Height) * 0.5;
                dc.DrawText(formatted, new System.Windows.Point(textX, textY));
            }

            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(pillW, pillH, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            rtb.Render(dv);
            byte[] pbgra = new byte[pillW * pillH * 4];
            rtb.CopyPixels(pbgra, pillW * 4, 0);
            ConvertPbgraToUyvyAlpha(pbgra, pillW, pillH, pill.Y, pill.U, pill.V, pill.A);
            ApplyVerticalDeflickerPlanar(pillW, pillH, pill.Y, pill.U, pill.V, pill.A);

            int pw = Math.Max(30, pillW / 2);
            int ph = Math.Max(14, pillH / 2);
            pill.PreviewWidth = pw;
            pill.PreviewHeight = ph;
            pill.PreviewBgra = new byte[pw * ph * 4];
            var pDv = new System.Windows.Media.DrawingVisual();
            System.Windows.Media.RenderOptions.SetBitmapScalingMode(pDv, System.Windows.Media.BitmapScalingMode.HighQuality);
            using (var pdc = pDv.RenderOpen())
            {
                pdc.DrawImage(rtb, new Rect(0, 0, pw, ph));
            }
            var pRtb = new System.Windows.Media.Imaging.RenderTargetBitmap(pw, ph, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            pRtb.Render(pDv);
            pRtb.CopyPixels(pill.PreviewBgra, pw * 4, 0);

            _currentClockPill = pill;
        }

        private static unsafe void BlendClockOverlayUyvy(byte* uyvyBuffer) => ProgramCompositor.BlendClockOverlayUyvy(uyvyBuffer);

        internal void UpdateClockPreviewElement()
        {
            if (PreviewClockOverlay == null) return;
            if (!IsClockOverlayEnabled)
            {
                PreviewClockOverlay.Visibility = Visibility.Collapsed;
                return;
            }

            EnsureClockPillUpToDate();
            var pill = _currentClockPill;
            if (pill == null || pill.PreviewWidth <= 0 || pill.PreviewHeight <= 0)
            {
                PreviewClockOverlay.Visibility = Visibility.Collapsed;
                return;
            }

            int pw = pill.PreviewWidth;
            int ph = pill.PreviewHeight;
            if (_bmpClockPreview == null || _bmpClockPreview.PixelWidth != pw || _bmpClockPreview.PixelHeight != ph)
            {
                _bmpClockPreview = new System.Windows.Media.Imaging.WriteableBitmap(pw, ph, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                PreviewClockOverlay.Source = _bmpClockPreview;
            }

            _bmpClockPreview.WritePixels(new Int32Rect(0, 0, pw, ph), pill.PreviewBgra, pw * 4, 0);
            double dispW = pill.Width / 4.0;
            double dispH = pill.Height / 4.0;
            double leftPx = (480.0 - dispW) * (Math.Clamp(ClockXPercent, 0.0, 100.0) / 100.0);
            double topPx = (270.0 - dispH) * (Math.Clamp(ClockYPercent, 0.0, 100.0) / 100.0);
            PreviewClockOverlay.Width = dispW;
            PreviewClockOverlay.Height = dispH;
            System.Windows.Controls.Canvas.SetLeft(PreviewClockOverlay, leftPx);
            System.Windows.Controls.Canvas.SetTop(PreviewClockOverlay, topPx);
            PreviewClockOverlay.Visibility = Visibility.Visible;
        }

        internal void RefreshClockOverlayContent(bool save)
        {
            _clockDirty = true;
            UpdateClockSummaryText();
            EnsureClockPillUpToDate();
            UpdateClockPreviewElement();
            if (save) SaveCurrentSettings();
        }

        private void UpdateClockSummaryText()
        {
            if (TxtClockSummary == null) return;
            var parts = new System.Collections.Generic.List<string>(3);
            if (ClockShowTime) parts.Add("Time");
            if (ClockShowDate) parts.Add("Date");
            if (ClockShowDay) parts.Add("Day");
            TxtClockSummary.Text = parts.Count > 0 ? string.Join(" • ", parts) : "None selected";
        }

        internal void SetClockOverlayActiveState(bool enabled)
        {
            bool changed = IsClockOverlayEnabled != enabled;
            IsClockOverlayEnabled = enabled;
            if (changed) AsRunLogger.RecordEvent("DSK", "CLOCK", enabled ? "ON" : "OFF");
            if (enabled)
            {
                _clockStartTick = Stopwatch.GetTimestamp();
                _clockDirty = true;
                EnsureClockPillUpToDate();
                EnsureTickerPreviewTimer();
            }
            if (BtnToggleClock != null)
            {
                BtnToggleClock.Content = enabled ? "CLOCK: ON" : "CLOCK: OFF";
                BtnToggleClock.Background = new System.Windows.Media.SolidColorBrush(
                    enabled ? System.Windows.Media.Color.FromRgb(46, 125, 50) : System.Windows.Media.Color.FromRgb(66, 66, 66));
            }
            _clockEditorWindow?.RefreshToggleButton();
            UpdateClockPreviewElement();
        }

        private void BtnToggleClock_Click(object sender, RoutedEventArgs e)
        {
            if (_isDskPvwMode) { TogglePvwStagedDsk("Clock"); return; }
            SetClockOverlayActiveState(!IsClockOverlayEnabled);
            SaveCurrentSettings();
        }

        private void BtnOpenClockEditor_Click(object sender, RoutedEventArgs e)
        {
            if (_clockEditorWindow != null && _clockEditorWindow.IsVisible)
            {
                BringWindowToFront(_clockEditorWindow);
                return;
            }
            _clockEditorWindow = new ClockEditorWindow(this);
            DskLivePgmPreviewBox.Attach(_clockEditorWindow, this, "Clock");
            _clockEditorWindow.Closed += (_, __) => _clockEditorWindow = null;
            _clockEditorWindow.Show();
        }

        // ==================== LOWER THIRDS & SCOREBOARD DSK ====================
        public static volatile bool IsLowerThirdOverlayEnabled = false;
        public static string LowerThirdTitle = "John Doe";
        public static string LowerThirdSubtitle = "Guest Speaker";
        public static string LowerThirdAccentColorHex = "#2563EB";
        public static string LowerThirdBgColorHex = "#0F172A";
        public static string LowerThirdTextColorHex = "#FFFFFF";
        public static double LowerThirdXPercent = 4.0;
        public static double LowerThirdYPercent = 84.0;
        public static double LowerThirdScalePercent = 100.0;
        public static double LowerThirdOpacityPercent = 92.0;
        public static double LowerThirdAutoHideSeconds = 0.0;
        public static readonly System.Collections.Generic.List<LowerThirdPresetConfig> LowerThirdPresets = new();
        public static readonly System.Collections.Generic.List<string> LowerThirdSinglePresets = new()
        {
            "LIVE REPORT",
            "EXCLUSIVE",
            "BREAKING UPDATE",
            "Q&A SESSION"
        };
        private static volatile PreparedClockPill? _currentLowerThirdPill;
        private static long _lowerThirdShownTick = 0;
        private System.Windows.Media.Imaging.WriteableBitmap? _bmpLowerThirdPreview;
        private LowerThirdEditorWindow? _lowerThirdEditorWindow;

        public static volatile bool IsScoreboardOverlayEnabled = false;
        public static string ScoreboardTeamAName = "HOME";
        public static string ScoreboardTeamAColorHex = "#DC2626";
        public static int ScoreboardTeamAScore = 0;
        public static string ScoreboardTeamBName = "AWAY";
        public static string ScoreboardTeamBColorHex = "#2563EB";
        public static string ScoreboardBgColorHex = "#0F172A";
        public static string ScoreboardTextColorHex = "#FFFFFF";
        public static int ScoreboardTeamBScore = 0;
        public static string ScoreboardPeriod = "1ST";
        public static int ScoreboardClockSeconds = 600;
        public static int ScoreboardClockStartSeconds = 600;
        public static bool ScoreboardClockCountDown = true;
        public static bool ScoreboardShowClock = true;
        public static double ScoreboardXPercent = 4.0;
        public static double ScoreboardYPercent = 5.0;
        public static double ScoreboardScalePercent = 100.0;
        public static double ScoreboardOpacityPercent = 92.0;
        public static volatile bool IsScoreboardClockRunning = false;
        private static long _lastScoreboardClockTick = 0;
        private static volatile PreparedClockPill? _currentScoreboardPill;
        private System.Windows.Media.Imaging.WriteableBitmap? _bmpScoreboardPreview;
        private ScoreboardEditorWindow? _scoreboardEditorWindow;

        public static string FormatScoreboardClock(int totalSeconds)
        {
            int s = Math.Max(0, totalSeconds);
            return $"{s / 60:00}:{s % 60:00}";
        }

        private static PreparedClockPill RenderOverlayPill(int width, int height, Action<System.Windows.Media.DrawingContext> draw)
        {
            width = Math.Max(4, width + (width & 1));
            height = Math.Max(4, height + (height & 1));
            var pill = new PreparedClockPill
            {
                Width = width,
                Height = height,
                Y = new byte[width * height],
                U = new byte[width * height],
                V = new byte[width * height],
                A = new byte[width * height]
            };

            var dv = new System.Windows.Media.DrawingVisual();
            System.Windows.Media.TextOptions.SetTextRenderingMode(dv, System.Windows.Media.TextRenderingMode.Grayscale);
            System.Windows.Media.TextOptions.SetTextFormattingMode(dv, System.Windows.Media.TextFormattingMode.Ideal);
            using (var dc = dv.RenderOpen())
            {
                draw(dc);
            }

            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            rtb.Render(dv);
            byte[] pbgra = new byte[width * height * 4];
            rtb.CopyPixels(pbgra, width * 4, 0);
            ConvertPbgraToUyvyAlpha(pbgra, width, height, pill.Y, pill.U, pill.V, pill.A);
            ApplyVerticalDeflickerPlanar(width, height, pill.Y, pill.U, pill.V, pill.A);

            int pw = Math.Max(30, width / 2);
            int ph = Math.Max(14, height / 2);
            pill.PreviewWidth = pw;
            pill.PreviewHeight = ph;
            pill.PreviewBgra = new byte[pw * ph * 4];
            var pDv = new System.Windows.Media.DrawingVisual();
            System.Windows.Media.RenderOptions.SetBitmapScalingMode(pDv, System.Windows.Media.BitmapScalingMode.HighQuality);
            using (var pdc = pDv.RenderOpen())
            {
                pdc.DrawImage(rtb, new Rect(0, 0, pw, ph));
            }
            var pRtb = new System.Windows.Media.Imaging.RenderTargetBitmap(pw, ph, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            pRtb.Render(pDv);
            pRtb.CopyPixels(pill.PreviewBgra, pw * 4, 0);
            return pill;
        }

        public static volatile bool DskAnimationsEnabled = true;
        private static long _lowerThirdAnimTicks = 0;
        private static long _scoreboardAnimTicks = 0;
        private static long _liveAnimTicks = 0;
        private static long _locationAnimTicks = 0;

        private static unsafe void BlendPositionedPillUyvy(byte* uyvyBuffer, PreparedClockPill? pill, double xPct, double yPct, long shownTicks = 0)
            => ProgramCompositor.BlendPositionedPillUyvy(uyvyBuffer, pill, xPct, yPct, shownTicks);

        private static void UpdatePillPreviewImage(
            System.Windows.Controls.Image? img,
            ref System.Windows.Media.Imaging.WriteableBitmap? bmp,
            PreparedClockPill? pill,
            bool enabled,
            double xPct,
            double yPct)
        {
            if (img == null) return;
            if (!enabled || pill == null || pill.PreviewWidth <= 0 || pill.PreviewHeight <= 0)
            {
                img.Visibility = Visibility.Collapsed;
                return;
            }
            int pw = pill.PreviewWidth;
            int ph = pill.PreviewHeight;
            if (bmp == null || bmp.PixelWidth != pw || bmp.PixelHeight != ph)
            {
                bmp = new System.Windows.Media.Imaging.WriteableBitmap(pw, ph, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                img.Source = bmp;
            }
            bmp.WritePixels(new Int32Rect(0, 0, pw, ph), pill.PreviewBgra, pw * 4, 0);
            double dispW = pill.Width / 4.0;
            double dispH = pill.Height / 4.0;
            img.Width = dispW;
            img.Height = dispH;
            System.Windows.Controls.Canvas.SetLeft(img, (480.0 - dispW) * (Math.Clamp(xPct, 0.0, 100.0) / 100.0));
            System.Windows.Controls.Canvas.SetTop(img, (270.0 - dispH) * (Math.Clamp(yPct, 0.0, 100.0) / 100.0));
            img.Visibility = Visibility.Visible;
        }

        private void RebuildLowerThirdPill()
        {
            string title = string.IsNullOrWhiteSpace(LowerThirdTitle) ? " " : LowerThirdTitle.Trim();
            string sub = LowerThirdSubtitle?.Trim() ?? "";
            double scale = Math.Clamp(LowerThirdScalePercent, 60.0, 150.0) / 100.0;
            byte alpha = (byte)Math.Clamp((int)Math.Round(255.0 * Math.Clamp(LowerThirdOpacityPercent, 20.0, 100.0) / 100.0), 40, 255);
            var bgCol = ParseMediaColor(LowerThirdBgColorHex, System.Windows.Media.Color.FromRgb(15, 23, 42));
            var accCol = ParseMediaColor(LowerThirdAccentColorHex, System.Windows.Media.Color.FromRgb(37, 99, 235));
            var txtCol = ParseMediaColor(LowerThirdTextColorHex, System.Windows.Media.Colors.White);

            var tfBold = new System.Windows.Media.Typeface(new System.Windows.Media.FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            var tfNorm = new System.Windows.Media.Typeface(new System.Windows.Media.FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var titleFmt = new System.Windows.Media.FormattedText(title, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tfBold, 32.0 * scale,
                new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(255, txtCol.R, txtCol.G, txtCol.B)), 1.0);
            System.Windows.Media.FormattedText? subFmt = string.IsNullOrWhiteSpace(sub) ? null :
                new System.Windows.Media.FormattedText(sub, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tfNorm, 21.0 * scale,
                    new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(230, txtCol.R, txtCol.G, txtCol.B)), 1.0);

            int padX = (int)Math.Round(24 * scale);
            int accentW = (int)Math.Round(8 * scale);

            double textW = Math.Max(titleFmt.Width, subFmt?.Width ?? 0.0);
            int w = Math.Clamp((int)Math.Ceiling(textW) + padX * 2 + accentW, (int)(320 * scale), 1200);
            int h = Math.Clamp((int)Math.Ceiling(titleFmt.Height + (subFmt != null ? subFmt.Height + 6 * scale : 0) + 22 * scale), (int)(64 * scale), 240);

            _currentLowerThirdPill = RenderOverlayPill(w, h, dc =>
            {
                var bgBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, bgCol.R, bgCol.G, bgCol.B));
                var accBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(Math.Max(alpha, (byte)235), accCol.R, accCol.G, accCol.B));
                dc.DrawRoundedRectangle(bgBrush, null, new Rect(0, 0, w, h), 8 * scale, 8 * scale);
                dc.DrawRoundedRectangle(accBrush, null, new Rect(0, 0, accentW, h), 4 * scale, 4 * scale);
                double tx = accentW + padX * 0.7;
                double ty = subFmt != null ? 10 * scale : (h - titleFmt.Height) * 0.5;
                dc.DrawText(titleFmt, new System.Windows.Point(tx, ty));
                if (subFmt != null)
                    dc.DrawText(subFmt, new System.Windows.Point(tx, ty + titleFmt.Height + 2 * scale));
            });
        }

        internal void RefreshLowerThirdOverlayContent(bool save)
        {
            RebuildLowerThirdPill();
            if (TxtLowerThirdSummary != null)
                TxtLowerThirdSummary.Text = string.IsNullOrWhiteSpace(LowerThirdTitle) ? "Empty" : LowerThirdTitle.Trim();
            UpdatePillPreviewImage(PreviewLowerThirdOverlay, ref _bmpLowerThirdPreview, _currentLowerThirdPill, IsLowerThirdOverlayEnabled, LowerThirdXPercent, LowerThirdYPercent);
            if (save) SaveCurrentSettings();
        }

        internal void SetLowerThirdOverlayActiveState(bool enabled)
        {
            bool changed = IsLowerThirdOverlayEnabled != enabled;
            IsLowerThirdOverlayEnabled = enabled;
            if (changed && enabled) _lowerThirdAnimTicks = Stopwatch.GetTimestamp();
            if (changed) AsRunLogger.RecordEvent("DSK", "LOWER3RD", enabled ? "ON" : "OFF");
            if (enabled)
            {
                _lowerThirdShownTick = Stopwatch.GetTimestamp();
                if (_currentLowerThirdPill == null) RebuildLowerThirdPill();
                EnsureTickerPreviewTimer();
            }
            if (BtnToggleLowerThird != null)
            {
                BtnToggleLowerThird.Content = enabled ? "L3RD: ON" : "L3RD: OFF";
                BtnToggleLowerThird.Background = new System.Windows.Media.SolidColorBrush(
                    enabled ? System.Windows.Media.Color.FromRgb(46, 125, 50) : System.Windows.Media.Color.FromRgb(66, 66, 66));
            }
            _lowerThirdEditorWindow?.RefreshToggleButton();
            UpdatePillPreviewImage(PreviewLowerThirdOverlay, ref _bmpLowerThirdPreview, _currentLowerThirdPill, IsLowerThirdOverlayEnabled, LowerThirdXPercent, LowerThirdYPercent);
        }

        private void BtnToggleLowerThird_Click(object sender, RoutedEventArgs e)
        {
            if (_isDskPvwMode) { TogglePvwStagedDsk("LowerThird"); return; }
            SetLowerThirdOverlayActiveState(!IsLowerThirdOverlayEnabled);
            SaveCurrentSettings();
        }

        private void BtnOpenLowerThirdEditor_Click(object sender, RoutedEventArgs e)
        {
            if (_lowerThirdEditorWindow != null && _lowerThirdEditorWindow.IsVisible)
            {
                BringWindowToFront(_lowerThirdEditorWindow);
                return;
            }
            _lowerThirdEditorWindow = new LowerThirdEditorWindow(this);
            DskLivePgmPreviewBox.Attach(_lowerThirdEditorWindow, this, "LowerThird");
            _lowerThirdEditorWindow.Closed += (_, __) => _lowerThirdEditorWindow = null;
            _lowerThirdEditorWindow.Show();
        }

        private void RebuildScoreboardPill()
        {
            double scale = Math.Clamp(ScoreboardScalePercent, 60.0, 150.0) / 100.0;
            byte alpha = (byte)Math.Clamp((int)Math.Round(255.0 * Math.Clamp(ScoreboardOpacityPercent, 20.0, 100.0) / 100.0), 40, 255);
            var colA = ParseMediaColor(ScoreboardTeamAColorHex, System.Windows.Media.Color.FromRgb(220, 38, 38));
            var colB = ParseMediaColor(ScoreboardTeamBColorHex, System.Windows.Media.Color.FromRgb(37, 99, 235));
            var bgCol = ParseMediaColor(ScoreboardBgColorHex, System.Windows.Media.Color.FromRgb(15, 23, 42));
            var txtCol = ParseMediaColor(ScoreboardTextColorHex, System.Windows.Media.Colors.White);
            var txtBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(255, txtCol.R, txtCol.G, txtCol.B));
            double bgLum = 0.299 * bgCol.R + 0.587 * bgCol.G + 0.114 * bgCol.B;
            var periodColor = bgLum > 150
                ? System.Windows.Media.Color.FromRgb(180, 83, 9)
                : System.Windows.Media.Color.FromRgb(250, 204, 21);

            var tfBold = new System.Windows.Media.Typeface(new System.Windows.Media.FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Black, FontStretches.Normal);
            var tfSemi = new System.Windows.Media.Typeface(new System.Windows.Media.FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

            string nameA = string.IsNullOrWhiteSpace(ScoreboardTeamAName) ? "HOME" : ScoreboardTeamAName.Trim().ToUpperInvariant();
            string nameB = string.IsNullOrWhiteSpace(ScoreboardTeamBName) ? "AWAY" : ScoreboardTeamBName.Trim().ToUpperInvariant();
            string scA = ScoreboardTeamAScore.ToString();
            string scB = ScoreboardTeamBScore.ToString();
            string period = string.IsNullOrWhiteSpace(ScoreboardPeriod) ? "" : ScoreboardPeriod.Trim().ToUpperInvariant();
            string clk = ScoreboardShowClock ? FormatScoreboardClock(ScoreboardClockSeconds) : "";

            var fmtNameA = new System.Windows.Media.FormattedText(nameA, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tfBold, 24.0 * scale, txtBrush, 1.0);
            var fmtNameB = new System.Windows.Media.FormattedText(nameB, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tfBold, 24.0 * scale, txtBrush, 1.0);
            var fmtScA = new System.Windows.Media.FormattedText(scA, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tfBold, 28.0 * scale, txtBrush, 1.0);
            var fmtScB = new System.Windows.Media.FormattedText(scB, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tfBold, 28.0 * scale, txtBrush, 1.0);
            var fmtPer = string.IsNullOrEmpty(period) ? null : new System.Windows.Media.FormattedText(period, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tfSemi, 20.0 * scale, new System.Windows.Media.SolidColorBrush(periodColor), 1.0);
            var fmtClk = string.IsNullOrEmpty(clk) ? null : new System.Windows.Media.FormattedText(clk, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tfBold, 24.0 * scale, txtBrush, 1.0);

            int pad = (int)Math.Round(16 * scale);
            int scoreBoxW = (int)Math.Round(Math.Max(54 * scale, Math.Max(fmtScA.Width, fmtScB.Width) + 22 * scale));
            int teamAW = (int)Math.Round(Math.Max(110 * scale, fmtNameA.Width + pad * 2));
            int teamBW = (int)Math.Round(Math.Max(110 * scale, fmtNameB.Width + pad * 2));
            int centerW = (fmtPer != null || fmtClk != null)
                ? (int)Math.Round(Math.Max(80 * scale, (fmtPer?.Width ?? 0) + (fmtClk?.Width ?? 0) + (fmtPer != null && fmtClk != null ? 36 * scale : 24 * scale)))
                : 0;
            int totalW = teamAW + scoreBoxW * 2 + teamBW + centerW;
            int h = (int)Math.Round(56 * scale);

            _currentScoreboardPill = RenderOverlayPill(totalW, h, dc =>
            {
                var bA = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, colA.R, colA.G, colA.B));
                var bB = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, colB.R, colB.G, colB.B));
                var bScore = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(Math.Max(alpha, (byte)230), bgCol.R, bgCol.G, bgCol.B));
                byte cR = (byte)Math.Clamp(bgLum > 150 ? bgCol.R - 18 : bgCol.R + 15, 0, 255);
                byte cG = (byte)Math.Clamp(bgLum > 150 ? bgCol.G - 18 : bgCol.G + 18, 0, 255);
                byte cB = (byte)Math.Clamp(bgLum > 150 ? bgCol.B - 18 : bgCol.B + 17, 0, 255);
                var bCenter = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, cR, cG, cB));

                double x = 0;
                dc.DrawRectangle(bA, null, new Rect(x, 0, teamAW, h));
                dc.DrawText(fmtNameA, new System.Windows.Point(x + (teamAW - fmtNameA.Width) * 0.5, (h - fmtNameA.Height) * 0.5));
                x += teamAW;

                dc.DrawRectangle(bScore, null, new Rect(x, 0, scoreBoxW, h));
                dc.DrawText(fmtScA, new System.Windows.Point(x + (scoreBoxW - fmtScA.Width) * 0.5, (h - fmtScA.Height) * 0.5));
                x += scoreBoxW;

                dc.DrawRectangle(bScore, null, new Rect(x, 0, scoreBoxW, h));
                dc.DrawText(fmtScB, new System.Windows.Point(x + (scoreBoxW - fmtScB.Width) * 0.5, (h - fmtScB.Height) * 0.5));
                x += scoreBoxW;

                dc.DrawRectangle(bB, null, new Rect(x, 0, teamBW, h));
                dc.DrawText(fmtNameB, new System.Windows.Point(x + (teamBW - fmtNameB.Width) * 0.5, (h - fmtNameB.Height) * 0.5));
                x += teamBW;

                if (centerW > 0)
                {
                    dc.DrawRectangle(bCenter, null, new Rect(x, 0, centerW, h));
                    double cx = x + 12 * scale;
                    if (fmtPer != null)
                    {
                        dc.DrawText(fmtPer, new System.Windows.Point(cx, (h - fmtPer.Height) * 0.5));
                        cx += fmtPer.Width + 12 * scale;
                    }
                    if (fmtClk != null)
                    {
                        dc.DrawText(fmtClk, new System.Windows.Point(cx, (h - fmtClk.Height) * 0.5));
                    }
                }
            });
        }

        internal void RefreshScoreboardOverlayContent(bool save)
        {
            RebuildScoreboardPill();
            if (TxtScoreboardSummary != null)
                TxtScoreboardSummary.Text = $"{ScoreboardTeamAName} {ScoreboardTeamAScore}-{ScoreboardTeamBScore} {ScoreboardTeamBName}";
            UpdatePillPreviewImage(PreviewScoreboardOverlay, ref _bmpScoreboardPreview, _currentScoreboardPill, IsScoreboardOverlayEnabled, ScoreboardXPercent, ScoreboardYPercent);
            if (save) SaveCurrentSettings();
        }

        internal void SetScoreboardOverlayActiveState(bool enabled)
        {
            bool changed = IsScoreboardOverlayEnabled != enabled;
            IsScoreboardOverlayEnabled = enabled;
            if (changed && enabled) _scoreboardAnimTicks = Stopwatch.GetTimestamp();
            if (changed) AsRunLogger.RecordEvent("DSK", "SCOREBOARD", enabled ? "ON" : "OFF");
            if (enabled)
            {
                if (_currentScoreboardPill == null) RebuildScoreboardPill();
                EnsureTickerPreviewTimer();
            }
            if (BtnToggleScoreboard != null)
            {
                BtnToggleScoreboard.Content = enabled ? "SCORE: ON" : "SCORE: OFF";
                BtnToggleScoreboard.Background = new System.Windows.Media.SolidColorBrush(
                    enabled ? System.Windows.Media.Color.FromRgb(46, 125, 50) : System.Windows.Media.Color.FromRgb(66, 66, 66));
            }
            _scoreboardEditorWindow?.RefreshToggleButton();
            UpdatePillPreviewImage(PreviewScoreboardOverlay, ref _bmpScoreboardPreview, _currentScoreboardPill, IsScoreboardOverlayEnabled, ScoreboardXPercent, ScoreboardYPercent);
        }

        internal void ToggleScoreboardClockRunning()
        {
            IsScoreboardClockRunning = !IsScoreboardClockRunning;
            if (IsScoreboardClockRunning)
            {
                _lastScoreboardClockTick = Stopwatch.GetTimestamp();
                EnsureTickerPreviewTimer();
            }
        }

        internal void ResetScoreboardClock()
        {
            IsScoreboardClockRunning = false;
            ScoreboardClockSeconds = ScoreboardClockStartSeconds;
            RefreshScoreboardOverlayContent(save: true);
        }

        private void TickLowerThirdAndScoreboard()
        {
            UpdatePipPreviewElement();
            UpdateFillKeyDskPreviewElement();
            UpdateVisualizerPreviewElement();
            UpdateTelestratorPreviewElement();
            if (IsLowerThirdOverlayEnabled && LowerThirdAutoHideSeconds >= 1.0)
            {
                double elapsed = (Stopwatch.GetTimestamp() - _lowerThirdShownTick) / (double)Stopwatch.Frequency;
                if (elapsed >= LowerThirdAutoHideSeconds)
                {
                    SetLowerThirdOverlayActiveState(false);
                    SaveCurrentSettings();
                }
            }

            if (IsScoreboardClockRunning)
            {
                long now = Stopwatch.GetTimestamp();
                double elapsed = (now - _lastScoreboardClockTick) / (double)Stopwatch.Frequency;
                if (elapsed >= 1.0)
                {
                    _lastScoreboardClockTick = now;
                    if (ScoreboardClockCountDown)
                    {
                        if (ScoreboardClockSeconds > 0) ScoreboardClockSeconds--;
                        if (ScoreboardClockSeconds <= 0) IsScoreboardClockRunning = false;
                    }
                    else
                    {
                        ScoreboardClockSeconds++;
                    }
                    RebuildScoreboardPill();
                    UpdatePillPreviewImage(PreviewScoreboardOverlay, ref _bmpScoreboardPreview, _currentScoreboardPill, IsScoreboardOverlayEnabled, ScoreboardXPercent, ScoreboardYPercent);
                    _scoreboardEditorWindow?.RefreshClockControls();
                }
            }
        }

        private void BtnToggleScoreboard_Click(object sender, RoutedEventArgs e)
        {
            if (_isDskPvwMode) { TogglePvwStagedDsk("Scoreboard"); return; }
            SetScoreboardOverlayActiveState(!IsScoreboardOverlayEnabled);
            SaveCurrentSettings();
        }

        private void BtnOpenScoreboardEditor_Click(object sender, RoutedEventArgs e)
        {
            if (_scoreboardEditorWindow != null && _scoreboardEditorWindow.IsVisible)
            {
                BringWindowToFront(_scoreboardEditorWindow);
                return;
            }
            _scoreboardEditorWindow = new ScoreboardEditorWindow(this);
            DskLivePgmPreviewBox.Attach(_scoreboardEditorWindow, this, "Scoreboard");
            _scoreboardEditorWindow.Closed += (_, __) => _scoreboardEditorWindow = null;
            _scoreboardEditorWindow.Show();
        }

        // ==================== QUICK PiP OVERLAY DSK ====================
        public static volatile bool IsPipOverlayEnabled = false;
        public static string PipSource = "";
        public static double PipSizePercent = 28.0;
        public static double PipXPercent = 96.0;
        public static double PipYPercent = 94.0;
        public static double PipBorderPx = 3.0;
        public static string PipBorderColorHex = "#FFFFFF";
        public static double PipCropLeft = 0.0;
        public static double PipCropRight = 0.0;
        public static double PipCropTop = 0.0;
        public static double PipCropBottom = 0.0;
        public static double PipOpacityPercent = 100.0;
        private System.Windows.Media.Imaging.WriteableBitmap? _bmpPipPreview;
        private byte[]? _pipPreviewBgra;
        private PipEditorWindow? _pipEditorWindow;

        private static void RgbToYuvBt709(byte r, byte g, byte b, out byte y, out byte u, out byte v)
            => ProgramCompositor.RgbToYuvBt709(r, g, b, out y, out u, out v);

        private static unsafe void BlendPipOverlayUyvy(byte* uyvyBuffer) => ProgramCompositor.BlendPipOverlayUyvy(uyvyBuffer);

        private System.Windows.Media.Imaging.WriteableBitmap? _bmpVisualizerPreview;
        private VisualizerEditorWindow? _visualizerEditorWindow;

        internal void SetVisualizerOverlayActiveState(bool enabled)
        {
            bool changed = VisualizerEngine.IsEnabled != enabled;
            VisualizerEngine.IsEnabled = enabled;
            if (changed) AsRunLogger.RecordEvent("DSK", "EQ", enabled ? "ON" : "OFF");
            if (enabled) VisualizerEngine.EnsureRendered(true);
            if (BtnToggleVisualizer != null)
            {
                BtnToggleVisualizer.Content = enabled ? "EQ: ON" : "EQ: OFF";
                BtnToggleVisualizer.Background = new System.Windows.Media.SolidColorBrush(enabled
                    ? System.Windows.Media.Color.FromRgb(46, 125, 50)
                    : System.Windows.Media.Color.FromRgb(66, 66, 66));
            }
            UpdateVisualizerPreviewElement();
            UpdatePgmPreviewSynthetic();
        }

        internal void UpdateVisualizerPreviewElement()
        {
            if (PreviewVisualizerOverlay == null) return;
            if (!VisualizerEngine.IsEnabled)
            {
                PreviewVisualizerOverlay.Visibility = Visibility.Collapsed;
                return;
            }
            byte[]? bgra = VisualizerEngine.GetPreviewBgra480();
            if (bgra == null || bgra.Length < 480 * 270 * 4)
            {
                PreviewVisualizerOverlay.Visibility = Visibility.Collapsed;
                return;
            }
            if (_bmpVisualizerPreview == null)
            {
                _bmpVisualizerPreview = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                PreviewVisualizerOverlay.Source = _bmpVisualizerPreview;
            }
            _bmpVisualizerPreview.WritePixels(new Int32Rect(0, 0, 480, 270), bgra, 480 * 4, 0);
            PreviewVisualizerOverlay.Visibility = Visibility.Visible;
        }

        private void BtnToggleVisualizer_Click(object sender, RoutedEventArgs e)
        {
            if (_isDskPvwMode)
            {
                TogglePvwStagedDsk("Visualizer");
                return;
            }
            SetVisualizerOverlayActiveState(!VisualizerEngine.IsEnabled);
            SaveCurrentSettings();
        }

        private void BtnOpenVisualizerEditor_Click(object sender, RoutedEventArgs e)
        {
            if (_visualizerEditorWindow != null && _visualizerEditorWindow.IsVisible)
            {
                BringWindowToFront(_visualizerEditorWindow);
                return;
            }
            _visualizerEditorWindow = new VisualizerEditorWindow(
                VisualizerEngine,
                () => VisualizerEngine.IsEnabled,
                on => { SetVisualizerOverlayActiveState(on); SaveCurrentSettings(); },
                () => { UpdateVisualizerPreviewElement(); UpdatePgmPreviewSynthetic(); SaveCurrentSettings(); })
            {
                Owner = this
            };
            DskLivePgmPreviewBox.Attach(_visualizerEditorWindow, this, "Visualizer");
            _visualizerEditorWindow.Closed += (_, __) => _visualizerEditorWindow = null;
            _visualizerEditorWindow.Show();
        }

        private TelestratorWindow? _telestratorWindow;
        private System.Windows.Media.Imaging.WriteableBitmap? _bmpTelestratorPreview;

        internal void SetTelestratorActiveState(bool enabled)
        {
            bool changed = Telestrator.IsEnabled != enabled;
            Telestrator.IsEnabled = enabled;
            if (changed) AsRunLogger.RecordEvent("DSK", "DRAW", enabled ? "ON" : "OFF");
            if (BtnToggleTelestrator != null)
            {
                BtnToggleTelestrator.Content = enabled ? "DRAW: ON" : "DRAW: OFF";
                BtnToggleTelestrator.Background = new System.Windows.Media.SolidColorBrush(
                    enabled ? System.Windows.Media.Color.FromRgb(46, 125, 50) : System.Windows.Media.Color.FromRgb(66, 66, 66));
            }
            _telestratorWindow?.RefreshOnAirButton();
            UpdateTelestratorPreviewElement();
        }

        internal void UpdateTelestratorPreviewElement()
        {
            if (PreviewTelestratorOverlay == null) return;
            if (!Telestrator.IsEnabled)
            {
                PreviewTelestratorOverlay.Visibility = Visibility.Collapsed;
                return;
            }
            byte[]? bgra = Telestrator.GetPreviewBgra480();
            if (bgra == null || bgra.Length < 480 * 270 * 4)
            {
                PreviewTelestratorOverlay.Visibility = Visibility.Collapsed;
                return;
            }
            if (_bmpTelestratorPreview == null)
            {
                _bmpTelestratorPreview = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                PreviewTelestratorOverlay.Source = _bmpTelestratorPreview;
            }
            _bmpTelestratorPreview.WritePixels(new Int32Rect(0, 0, 480, 270), bgra, 480 * 4, 0);
            PreviewTelestratorOverlay.Visibility = Visibility.Visible;
        }

        private void BtnToggleTelestrator_Click(object sender, RoutedEventArgs e)
        {
            if (_isDskPvwMode)
            {
                TogglePvwStagedDsk("Telestrator");
                return;
            }
            SetTelestratorActiveState(!Telestrator.IsEnabled);
        }

        private void BtnOpenTelestrator_Click(object sender, RoutedEventArgs e)
        {
            if (_telestratorWindow != null && _telestratorWindow.IsVisible)
            {
                BringWindowToFront(_telestratorWindow);
                return;
            }
            _telestratorWindow = new TelestratorWindow(
                Telestrator,
                () => PreviewOutput?.Source,
                () => SetTelestratorActiveState(Telestrator.IsEnabled))
            {
                Owner = this
            };
            _telestratorWindow.Closed += (_, __) => _telestratorWindow = null;
            _telestratorWindow.Show();
        }

        // ==================== QR CODE & LINK OVERLAY ====================
        public static volatile bool IsQrOverlayEnabled = false;
        public static string QrUrlText = "https://github.com/vimlesh1975/DecklinkSwitcher";
        public static string QrLabelText = "SCAN FOR LINK";
        public static double QrXPercent = 96.0;
        public static double QrYPercent = 86.0;
        public static double QrScalePercent = 100.0;
        public static double QrOpacityPercent = 100.0;
        private static volatile PreparedClockPill? _currentQrPill;
        private System.Windows.Media.Imaging.WriteableBitmap? _bmpQrPreview;
        private QrEditorWindow? _qrEditorWindow;

        internal void RefreshQrOverlayContent(bool save)
        {
            _currentQrPill = QrOverlayRenderer.RenderQrCard(QrUrlText, QrLabelText, QrScalePercent, "#0F172A", "#FFFFFF");
            UpdateQrPreviewElement();
            if (save) SaveCurrentSettings();
        }

        internal void UpdateQrPreviewElement()
        {
            UpdatePillPreviewImage(PreviewQrOverlay, ref _bmpQrPreview, _currentQrPill, IsQrOverlayEnabled, QrXPercent, QrYPercent);
            if (PreviewQrOverlay != null)
                PreviewQrOverlay.Opacity = Math.Clamp(QrOpacityPercent, 0.0, 100.0) / 100.0;
        }

        internal void SetQrOverlayActiveState(bool enabled)
        {
            bool changed = IsQrOverlayEnabled != enabled;
            if (enabled && _currentQrPill == null)
                RefreshQrOverlayContent(save: false);
            IsQrOverlayEnabled = enabled;
            if (changed) AsRunLogger.RecordEvent("DSK", "QR", enabled ? "ON" : "OFF", QrUrlText);
            if (BtnToggleQr != null)
            {
                BtnToggleQr.Content = enabled ? "QR: ON" : "QR: OFF";
                BtnToggleQr.Background = new System.Windows.Media.SolidColorBrush(
                    enabled ? System.Windows.Media.Color.FromRgb(46, 125, 50) : System.Windows.Media.Color.FromRgb(66, 66, 66));
            }
            _qrEditorWindow?.RefreshOnAir();
            UpdateQrPreviewElement();
        }

        private void BtnToggleQr_Click(object sender, RoutedEventArgs e)
        {
            if (_isDskPvwMode) { TogglePvwStagedDsk("Qr"); return; }
            SetQrOverlayActiveState(!IsQrOverlayEnabled);
            SaveCurrentSettings();
        }

        private void BtnOpenQrEditor_Click(object sender, RoutedEventArgs e)
        {
            if (_qrEditorWindow != null && _qrEditorWindow.IsVisible)
            {
                BringWindowToFront(_qrEditorWindow);
                return;
            }
            _qrEditorWindow = new QrEditorWindow(
                () => IsQrOverlayEnabled,
                on => { SetQrOverlayActiveState(on); SaveCurrentSettings(); },
                () => RefreshQrOverlayContent(save: true))
            {
                Owner = this
            };
            DskLivePgmPreviewBox.Attach(_qrEditorWindow, this, "Qr");
            _qrEditorWindow.Closed += (_, __) => _qrEditorWindow = null;
            _qrEditorWindow.Show();
        }

        // ==================== STANDALONE LIVE BADGE & LOCATION BAND DSK ====================
        public static volatile bool IsLiveOverlayEnabled = false;
        public static string LiveBadgeText = "LIVE";
        public static bool LiveShowDot = true;
        public static double LiveXPercent = 4.0;
        public static double LiveYPercent = 5.0;
        public static double LiveScalePercent = 100.0;
        public static double LiveOpacityPercent = 95.0;
        public static string LiveBgColorHex = "#DC2626";
        public static string LiveTextColorHex = "#FFFFFF";
        private static volatile PreparedClockPill? _currentLivePill;
        private System.Windows.Media.Imaging.WriteableBitmap? _bmpLivePreview;
        private LiveBadgeEditorWindow? _liveEditorWindow;

        public static volatile bool IsLocationOverlayEnabled = false;
        public static string LocationBandText = "NEW DELHI";
        public static bool LocationShowPin = true;
        public static double LocationXPercent = 13.0;
        public static double LocationYPercent = 5.0;
        public static double LocationScalePercent = 100.0;
        public static double LocationOpacityPercent = 90.0;
        public static string LocationBgColorHex = "#0F172A";
        public static string LocationAccentColorHex = "#38BDF8";
        public static string LocationTextColorHex = "#FFFFFF";
        private static volatile PreparedClockPill? _currentLocationPill;
        private System.Windows.Media.Imaging.WriteableBitmap? _bmpLocationPreview;
        private LocationBandEditorWindow? _locationEditorWindow;

        internal void RefreshLiveOverlayContent(bool save)
        {
            double scale = Math.Clamp(LiveScalePercent, 50.0, 250.0) / 100.0;
            byte alpha = (byte)Math.Clamp((int)Math.Round(LiveOpacityPercent * 2.55), 0, 255);
            var bgCol = ParseHexColor(LiveBgColorHex, System.Drawing.Color.FromArgb(220, 38, 38));
            var txtCol = ParseHexColor(LiveTextColorHex, System.Drawing.Color.White);

            string text = (LiveShowDot ? "● " : "") + (string.IsNullOrWhiteSpace(LiveBadgeText) ? "LIVE" : LiveBadgeText.Trim().ToUpperInvariant());
            var tf = new System.Windows.Media.Typeface(new System.Windows.Media.FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Black, FontStretches.Normal);
            var fmt = new System.Windows.Media.FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 22.0 * scale, new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, txtCol.R, txtCol.G, txtCol.B)), 1.0);

            int padX = (int)Math.Round(16 * scale);
            int w = Math.Max(40, ((int)Math.Ceiling(fmt.Width) + padX * 2 + 1) & ~1);
            int h = Math.Max(24, (int)Math.Ceiling(fmt.Height + 14 * scale));

            _currentLivePill = RenderOverlayPill(w, h, dc =>
            {
                var bgBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, bgCol.R, bgCol.G, bgCol.B));
                dc.DrawRoundedRectangle(bgBrush, null, new Rect(0, 0, w, h), 6 * scale, 6 * scale);
                dc.DrawText(fmt, new System.Windows.Point((w - fmt.Width) * 0.5, (h - fmt.Height) * 0.5));
            });

            UpdateLivePreviewElement();
            if (save) SaveCurrentSettings();
        }

        internal void UpdateLivePreviewElement()
        {
            UpdatePillPreviewImage(PreviewLiveOverlay, ref _bmpLivePreview, _currentLivePill, IsLiveOverlayEnabled, LiveXPercent, LiveYPercent);
        }

        internal void SetLiveOverlayActiveState(bool enabled)
        {
            bool changed = IsLiveOverlayEnabled != enabled;
            if (enabled && _currentLivePill == null)
                RefreshLiveOverlayContent(save: false);
            IsLiveOverlayEnabled = enabled;
            if (changed && enabled) _liveAnimTicks = Stopwatch.GetTimestamp();
            if (changed) AsRunLogger.RecordEvent("DSK", "LIVE", enabled ? "ON" : "OFF", LiveBadgeText);
            if (BtnToggleLive != null)
            {
                BtnToggleLive.Content = enabled ? "LIVE: ON" : "LIVE: OFF";
                BtnToggleLive.Background = new System.Windows.Media.SolidColorBrush(
                    enabled ? System.Windows.Media.Color.FromRgb(220, 38, 38) : System.Windows.Media.Color.FromRgb(66, 66, 66));
            }
            _liveEditorWindow?.RefreshOnAir();
            UpdateLivePreviewElement();
        }

        private void BtnToggleLive_Click(object sender, RoutedEventArgs e)
        {
            if (_isDskPvwMode) { TogglePvwStagedDsk("Live"); return; }
            SetLiveOverlayActiveState(!IsLiveOverlayEnabled);
            SaveCurrentSettings();
        }

        private void BtnOpenLiveEditor_Click(object sender, RoutedEventArgs e)
        {
            if (_liveEditorWindow != null && _liveEditorWindow.IsVisible)
            {
                BringWindowToFront(_liveEditorWindow);
                return;
            }
            _liveEditorWindow = new LiveBadgeEditorWindow(
                () => IsLiveOverlayEnabled,
                on => { SetLiveOverlayActiveState(on); SaveCurrentSettings(); },
                () => RefreshLiveOverlayContent(save: true))
            {
                Owner = this
            };
            DskLivePgmPreviewBox.Attach(_liveEditorWindow, this, "Live");
            _liveEditorWindow.Closed += (_, __) => _liveEditorWindow = null;
            _liveEditorWindow.Show();
        }

        internal void RefreshLocationOverlayContent(bool save)
        {
            double scale = Math.Clamp(LocationScalePercent, 50.0, 250.0) / 100.0;
            byte alpha = (byte)Math.Clamp((int)Math.Round(LocationOpacityPercent * 2.55), 0, 255);
            var bgCol = ParseHexColor(LocationBgColorHex, System.Drawing.Color.FromArgb(15, 23, 42));
            var accCol = ParseHexColor(LocationAccentColorHex, System.Drawing.Color.FromArgb(56, 189, 248));
            var txtCol = ParseHexColor(LocationTextColorHex, System.Drawing.Color.White);

            string rawLoc = string.IsNullOrWhiteSpace(LocationBandText) ? "LOCATION" : LocationBandText.Trim().ToUpperInvariant();
            string text = (LocationShowPin ? "📍 " : "") + rawLoc;
            var tf = new System.Windows.Media.Typeface(new System.Windows.Media.FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            var fmt = new System.Windows.Media.FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 21.0 * scale, new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, txtCol.R, txtCol.G, txtCol.B)), 1.0);

            int padX = (int)Math.Round(16 * scale);
            int accentW = (int)Math.Round(6 * scale);
            int w = Math.Max(60, ((int)Math.Ceiling(fmt.Width) + padX * 2 + accentW + 1) & ~1);
            int h = Math.Max(24, (int)Math.Ceiling(fmt.Height + 14 * scale));

            _currentLocationPill = RenderOverlayPill(w, h, dc =>
            {
                var bgBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, bgCol.R, bgCol.G, bgCol.B));
                var accBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(Math.Max(alpha, (byte)235), accCol.R, accCol.G, accCol.B));
                dc.DrawRoundedRectangle(bgBrush, null, new Rect(0, 0, w, h), 6 * scale, 6 * scale);
                dc.DrawRoundedRectangle(accBrush, null, new Rect(0, 0, accentW, h), 3 * scale, 3 * scale);
                dc.DrawText(fmt, new System.Windows.Point(accentW + padX, (h - fmt.Height) * 0.5));
            });

            UpdateLocationPreviewElement();
            if (save) SaveCurrentSettings();
        }

        internal void UpdateLocationPreviewElement()
        {
            UpdatePillPreviewImage(PreviewLocationOverlay, ref _bmpLocationPreview, _currentLocationPill, IsLocationOverlayEnabled, LocationXPercent, LocationYPercent);
        }

        internal void SetLocationOverlayActiveState(bool enabled)
        {
            bool changed = IsLocationOverlayEnabled != enabled;
            if (enabled && _currentLocationPill == null)
                RefreshLocationOverlayContent(save: false);
            IsLocationOverlayEnabled = enabled;
            if (changed && enabled) _locationAnimTicks = Stopwatch.GetTimestamp();
            if (changed) AsRunLogger.RecordEvent("DSK", "LOCATION", enabled ? "ON" : "OFF", LocationBandText);
            if (BtnToggleLocation != null)
            {
                BtnToggleLocation.Content = enabled ? "LOC: ON" : "LOC: OFF";
                BtnToggleLocation.Background = new System.Windows.Media.SolidColorBrush(
                    enabled ? System.Windows.Media.Color.FromRgb(46, 125, 50) : System.Windows.Media.Color.FromRgb(66, 66, 66));
            }
            _locationEditorWindow?.RefreshOnAir();
            UpdateLocationPreviewElement();
        }

        private void BtnToggleLocation_Click(object sender, RoutedEventArgs e)
        {
            if (_isDskPvwMode) { TogglePvwStagedDsk("Location"); return; }
            SetLocationOverlayActiveState(!IsLocationOverlayEnabled);
            SaveCurrentSettings();
        }

        private void BtnOpenLocationEditor_Click(object sender, RoutedEventArgs e)
        {
            if (_locationEditorWindow != null && _locationEditorWindow.IsVisible)
            {
                BringWindowToFront(_locationEditorWindow);
                return;
            }
            _locationEditorWindow = new LocationBandEditorWindow(
                () => IsLocationOverlayEnabled,
                on => { SetLocationOverlayActiveState(on); SaveCurrentSettings(); },
                () => RefreshLocationOverlayContent(save: true))
            {
                Owner = this
            };
            DskLivePgmPreviewBox.Attach(_locationEditorWindow, this, "Location");
            _locationEditorWindow.Closed += (_, __) => _locationEditorWindow = null;
            _locationEditorWindow.Show();
        }

        // ==================== LIVE CAPTIONS (REAL-TIME SPEECH-TO-TEXT) ====================
        public static readonly LiveCaptionsEngine CaptionsEngine = new LiveCaptionsEngine();
        public static volatile bool IsCaptionsOverlayEnabled = false;
        public static string CaptionsCurrentText = "";
        public static string CaptionsInputMode = "Microphone";
        public static string CaptionsLanguageCulture = "";
        public static string CaptionsTranslateTo = "off";
        public static bool CaptionsBilingual = false;
        public static double CaptionsYPercent = 91.0;
        public static double CaptionsFontSize = 32.0;
        public static double CaptionsOpacityPercent = 88.0;
        public static double CaptionsAutoClearSec = 6.0;
        public static string CaptionsTextColorHex = "#FFFFFF";
        public static string CaptionsBgColorHex = "#000000";
        private static volatile PreparedClockPill? _currentCaptionsPill;
        private System.Windows.Media.Imaging.WriteableBitmap? _bmpCaptionsPreview;
        private LiveCaptionsEditorWindow? _captionsWindow;

        internal void InitializeCaptionsEngine()
        {
            CaptionsEngine.OnCaptionChanged += txt =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    CaptionsCurrentText = txt ?? "";
                    _captionsWindow?.UpdateLiveText(CaptionsCurrentText);
                    RefreshCaptionsOverlayContent(save: false);
                }));
            };
            CaptionsEngine.OnStateChanged += (listening, status) =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _captionsWindow?.UpdateStatus(status);
                    UpdateCaptionsButtonVisual();
                    if (listening) EnsureTickerPreviewTimer();
                }));
            };
        }

        internal void RefreshCaptionsOverlayContent(bool save)
        {
            string text = (CaptionsCurrentText ?? "").Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                _currentCaptionsPill = null;
                UpdateCaptionsPreviewElement();
                if (save) SaveCurrentSettings();
                return;
            }

            byte alpha = (byte)Math.Clamp((int)Math.Round(CaptionsOpacityPercent * 2.55), 0, 255);
            var bgCol = ParseHexColor(CaptionsBgColorHex, System.Drawing.Color.Black);
            var txtCol = ParseHexColor(CaptionsTextColorHex, System.Drawing.Color.White);
            double fontSize = Math.Clamp(CaptionsFontSize, 22.0, 48.0);

            var tf = new System.Windows.Media.Typeface(new System.Windows.Media.FontFamily("Nirmala UI, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var fmt = new System.Windows.Media.FormattedText(
                text,
                System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                tf,
                fontSize,
                new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(255, txtCol.R, txtCol.G, txtCol.B)),
                1.0)
            {
                TextAlignment = TextAlignment.Center,
                MaxTextWidth = 1520
            };

            int padX = 26;
            int padY = 12;
            int w = Math.Clamp(((int)Math.Ceiling(fmt.Width) + padX * 2 + 1) & ~1, 160, 1600);
            int h = Math.Clamp((int)Math.Ceiling(fmt.Height) + padY * 2, 44, 180);

            _currentCaptionsPill = RenderOverlayPill(w, h, dc =>
            {
                var bgBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, bgCol.R, bgCol.G, bgCol.B));
                dc.DrawRoundedRectangle(bgBrush, null, new Rect(0, 0, w, h), 8, 8);
                dc.DrawText(fmt, new System.Windows.Point((w - fmt.MaxTextWidth) * 0.5, (h - fmt.Height) * 0.5));
            });

            UpdateCaptionsPreviewElement();
            if (save) SaveCurrentSettings();
        }

        internal void UpdateCaptionsPreviewElement()
        {
            UpdatePillPreviewImage(PreviewCaptionsOverlay, ref _bmpCaptionsPreview, _currentCaptionsPill, IsCaptionsOverlayEnabled, 50.0, CaptionsYPercent);
        }

        private void UpdateCaptionsButtonVisual()
        {
            if (BtnCaptions == null) return;
            bool active = IsCaptionsOverlayEnabled || CaptionsEngine.IsListening;
            BtnCaptions.Content = IsCaptionsOverlayEnabled ? "💬 CC ON" : (CaptionsEngine.IsListening ? "💬 CC ●" : "💬 CC");
            BtnCaptions.Background = active
                ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 163, 74))
                : (System.Windows.Media.Brush)FindResource("ButtonAltBg");
        }

        internal void SetCaptionsOverlayActiveState(bool enabled)
        {
            bool changed = IsCaptionsOverlayEnabled != enabled;
            IsCaptionsOverlayEnabled = enabled;
            if (enabled) EnsureTickerPreviewTimer();
            if (changed) AsRunLogger.RecordEvent("DSK", "CAPTIONS", enabled ? "ON" : "OFF", CaptionsInputMode);
            UpdateCaptionsButtonVisual();
            _captionsWindow?.RefreshButtons();
            UpdateCaptionsPreviewElement();
        }

        private void BtnCaptions_Click(object sender, RoutedEventArgs e)
        {
            if (_captionsWindow != null && _captionsWindow.IsVisible)
            {
                BringWindowToFront(_captionsWindow);
                return;
            }
            _captionsWindow = new LiveCaptionsEditorWindow(this)
            {
                Owner = this
            };
            _captionsWindow.Closed += (_, __) => _captionsWindow = null;
            _captionsWindow.Show();
        }

        internal void OpenBrowserCaptionsPage(string bcp47Lang)
        {
            if (_webRemoteServer == null || !_webRemoteServer.IsRunning)
            {
                StartWebRemote();
            }
            SetCaptionsOverlayActiveState(true);
            int activePort = _webRemoteServer?.Port ?? 25000;
            string url = $"http://localhost:{activePort}/captions?lang={Uri.EscapeDataString(bcp47Lang)}";
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch { }
        }

        // ==================== VERTICAL CREDITS ROLL OVERLAY ====================
        public static volatile bool IsCreditsOverlayEnabled = false;
        public static volatile bool IsCreditsPaused = false;
        internal static double _creditsPausedOffsetPx = 0.0;
        public static string CreditsText = CreditsRollRenderer.DefaultCreditsText;
        public static double CreditsSpeedPx = 75.0;
        public static double CreditsFontSize = 36.0;
        public static double CreditsWidthPercent = 70.0;
        public static double CreditsOpacityPercent = 90.0;
        public static bool CreditsLoop = true;
        public static string CreditsBgColorHex = "#0F172A";
        public static string CreditsTextColorHex = "#FFFFFF";
        public static string CreditsAlignment = "Center";
        public static string CreditsFontFamily = "Segoe UI";
        public static bool CreditsTransparentBg = false;
        internal static volatile PreparedCreditsRoll? _currentCreditsRoll;
        internal static long _creditsStartTick = Stopwatch.GetTimestamp();
        private System.Windows.Media.Imaging.WriteableBitmap? _bmpCreditsPreview;
        private CreditsEditorWindow? _creditsEditorWindow;

        internal static double GetCreditsOffsetPx(int rollHeight)
        {
            double speed = Math.Clamp(CreditsSpeedPx, 10.0, 400.0);
            int span = 1080 + Math.Max(1, rollHeight);
            double offsetPx = IsCreditsPaused
                ? _creditsPausedOffsetPx
                : ((Stopwatch.GetTimestamp() - _creditsStartTick) / (double)Stopwatch.Frequency) * speed;
            if (CreditsLoop)
                offsetPx %= span;
            return offsetPx;
        }

        internal void ToggleCreditsPause()
        {
            int h = _currentCreditsRoll?.Height ?? 1080;
            double speed = Math.Clamp(CreditsSpeedPx, 10.0, 400.0);
            if (!IsCreditsPaused)
            {
                _creditsPausedOffsetPx = GetCreditsOffsetPx(h);
                IsCreditsPaused = true;
            }
            else
            {
                _creditsStartTick = Stopwatch.GetTimestamp() - (long)(_creditsPausedOffsetPx / speed * Stopwatch.Frequency);
                IsCreditsPaused = false;
            }
            if (BtnPauseCredits != null)
                BtnPauseCredits.Content = IsCreditsPaused ? "▶" : "⏸";
            _creditsEditorWindow?.RefreshPauseButton();
            UpdateCreditsPreviewElement();
        }

        internal void RefreshCreditsOverlayContent(bool save)
        {
            _currentCreditsRoll = CreditsRollRenderer.Render(
                CreditsText,
                CreditsFontSize,
                CreditsWidthPercent,
                CreditsBgColorHex,
                CreditsTextColorHex,
                CreditsAlignment,
                CreditsFontFamily,
                CreditsTransparentBg);
            UpdateCreditsPreviewElement();
            if (save) SaveCurrentSettings();
        }

        internal void UpdateCreditsPreviewElement()
        {
            if (PreviewCreditsOverlay == null) return;
            var roll = _currentCreditsRoll;
            if (!IsCreditsOverlayEnabled || roll == null || roll.PreviewWidth <= 0 || roll.PreviewHeight <= 0)
            {
                PreviewCreditsOverlay.Visibility = Visibility.Collapsed;
                return;
            }
            if (_bmpCreditsPreview == null || _bmpCreditsPreview.PixelWidth != roll.PreviewWidth || _bmpCreditsPreview.PixelHeight != roll.PreviewHeight)
            {
                _bmpCreditsPreview = new System.Windows.Media.Imaging.WriteableBitmap(roll.PreviewWidth, roll.PreviewHeight, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                PreviewCreditsOverlay.Source = _bmpCreditsPreview;
            }
            _bmpCreditsPreview.WritePixels(new Int32Rect(0, 0, roll.PreviewWidth, roll.PreviewHeight), roll.PreviewBgra, roll.PreviewWidth * 4, 0);

            int span = 1080 + roll.Height;
            double offsetPx = GetCreditsOffsetPx(roll.Height);
            if (!CreditsLoop && offsetPx >= span)
            {
                PreviewCreditsOverlay.Visibility = Visibility.Collapsed;
                return;
            }

            PreviewCreditsOverlay.Width = roll.Width / 4.0;
            PreviewCreditsOverlay.Height = roll.Height / 4.0;
            PreviewCreditsOverlay.Opacity = Math.Clamp(CreditsOpacityPercent, 0.0, 100.0) / 100.0;
            System.Windows.Controls.Canvas.SetLeft(PreviewCreditsOverlay, roll.StartX / 4.0);
            System.Windows.Controls.Canvas.SetTop(PreviewCreditsOverlay, (1080.0 - offsetPx) / 4.0);
            PreviewCreditsOverlay.Visibility = Visibility.Visible;
        }

        private System.Windows.Media.Imaging.WriteableBitmap? _bmpTeleprompterPreview;
        private PreparedCreditsRoll? _lastTeleprompterPreviewRoll;

        internal void EnsureTeleprompterPreviewHook()
        {
            TeleprompterState.OnPgmStateChanged = () =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (TeleprompterState.ShowOnPgm) EnsureTickerPreviewTimer();
                    UpdateTeleprompterPreviewElement();
                }));
            };
        }

        internal void UpdateTeleprompterPreviewElement()
        {
            if (PreviewTeleprompterOverlay == null) return;
            var (roll, offsetPx) = TeleprompterState.GetPgmRenderState();
            if (!TeleprompterState.ShowOnPgm || roll == null || roll.PreviewWidth <= 0 || roll.PreviewHeight <= 0)
            {
                PreviewTeleprompterOverlay.Visibility = Visibility.Collapsed;
                return;
            }
            if (_bmpTeleprompterPreview == null || _bmpTeleprompterPreview.PixelWidth != roll.PreviewWidth || _bmpTeleprompterPreview.PixelHeight != roll.PreviewHeight)
            {
                _bmpTeleprompterPreview = new System.Windows.Media.Imaging.WriteableBitmap(roll.PreviewWidth, roll.PreviewHeight, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                PreviewTeleprompterOverlay.Source = _bmpTeleprompterPreview;
                _lastTeleprompterPreviewRoll = null;
            }
            if (!ReferenceEquals(_lastTeleprompterPreviewRoll, roll))
            {
                _bmpTeleprompterPreview.WritePixels(new Int32Rect(0, 0, roll.PreviewWidth, roll.PreviewHeight), roll.PreviewBgra, roll.PreviewWidth * 4, 0);
                _lastTeleprompterPreviewRoll = roll;
            }

            PreviewTeleprompterOverlay.Width = roll.Width / 4.0;
            PreviewTeleprompterOverlay.Height = roll.Height / 4.0;
            PreviewTeleprompterOverlay.Opacity = Math.Clamp(TeleprompterState.OpacityPercent, 0.0, 100.0) / 100.0;
            PreviewTeleprompterOverlay.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
            PreviewTeleprompterOverlay.RenderTransform = TeleprompterState.MirrorHorizontal
                ? new System.Windows.Media.ScaleTransform(-1, 1)
                : System.Windows.Media.Transform.Identity;
            System.Windows.Controls.Canvas.SetLeft(PreviewTeleprompterOverlay, roll.StartX / 4.0);
            System.Windows.Controls.Canvas.SetTop(PreviewTeleprompterOverlay, (120.0 - offsetPx) / 4.0);
            PreviewTeleprompterOverlay.Visibility = Visibility.Visible;
        }

        internal void SetCreditsOverlayActiveState(bool enabled)
        {
            bool changed = IsCreditsOverlayEnabled != enabled;
            if (enabled)
            {
                _creditsStartTick = Stopwatch.GetTimestamp();
                _creditsPausedOffsetPx = 0.0;
                IsCreditsPaused = false;
                if (BtnPauseCredits != null) BtnPauseCredits.Content = "⏸";
                if (_currentCreditsRoll == null) RefreshCreditsOverlayContent(save: false);
                EnsureTickerPreviewTimer();
            }
            IsCreditsOverlayEnabled = enabled;
            if (changed) AsRunLogger.RecordEvent("DSK", "CREDITS", enabled ? "ON" : "OFF");
            if (BtnToggleCredits != null)
            {
                BtnToggleCredits.Content = enabled ? "CREDITS: ON" : "CREDITS: OFF";
                BtnToggleCredits.Background = new System.Windows.Media.SolidColorBrush(
                    enabled ? System.Windows.Media.Color.FromRgb(46, 125, 50) : System.Windows.Media.Color.FromRgb(66, 66, 66));
            }
            _creditsEditorWindow?.RefreshOnAir();
            UpdateCreditsPreviewElement();
        }

        private void BtnToggleCredits_Click(object sender, RoutedEventArgs e)
        {
            if (_isDskPvwMode) { TogglePvwStagedDsk("Credits"); return; }
            SetCreditsOverlayActiveState(!IsCreditsOverlayEnabled);
            SaveCurrentSettings();
        }

        private void BtnPauseCredits_Click(object sender, RoutedEventArgs e)
        {
            ToggleCreditsPause();
        }

        private void BtnOpenCreditsEditor_Click(object sender, RoutedEventArgs e)
        {
            if (_creditsEditorWindow != null && _creditsEditorWindow.IsVisible)
            {
                BringWindowToFront(_creditsEditorWindow);
                return;
            }
            _creditsEditorWindow = new CreditsEditorWindow(
                () => IsCreditsOverlayEnabled,
                on => { SetCreditsOverlayActiveState(on); SaveCurrentSettings(); },
                () => RefreshCreditsOverlayContent(save: true),
                () =>
                {
                    _creditsStartTick = Stopwatch.GetTimestamp();
                    _creditsPausedOffsetPx = 0.0;
                    IsCreditsPaused = false;
                    if (BtnPauseCredits != null) BtnPauseCredits.Content = "⏸";
                    _creditsEditorWindow?.RefreshPauseButton();
                    UpdateCreditsPreviewElement();
                },
                () => IsCreditsPaused,
                () => ToggleCreditsPause())
            {
                Owner = this
            };
            DskLivePgmPreviewBox.Attach(_creditsEditorWindow, this, "Credits");
            _creditsEditorWindow.Closed += (_, __) => _creditsEditorWindow = null;
            _creditsEditorWindow.Show();
        }

        // ==================== ATEM-STYLE EXTERNAL FILL + KEY DSK (DECKLINK CARD) ====================
        private System.Windows.Media.Imaging.WriteableBitmap? _bmpFillKeyDskPgm;
        private byte[]? _fillKeyDskPgmBgra;
        private System.Windows.Media.Imaging.WriteableBitmap? _bmpFillKeyDskCard;
        private byte[]? _fillKeyDskCardBgra;
        private System.Windows.Media.Imaging.WriteableBitmap? _bmpFillKeyDskFillMon;
        private byte[]? _fillKeyDskFillMonBgra;
        private System.Windows.Media.Imaging.WriteableBitmap? _bmpFillKeyDskKeyMon;
        private byte[]? _fillKeyDskKeyMonBgra;
        private bool _updatingFillKeyDskUi;
        private bool _fillKeyPvwUseAuto;

        private static readonly object _fillKeyHwLock = new();
        private static volatile DeckLinkDevice? _dedicatedFillDevice;
        private static volatile DeckLinkDevice? _dedicatedKeyDevice;
        private static string _dedicatedFillPortName = "";
        private static string _dedicatedKeyPortName = "";
        internal List<DeckLinkDeviceInfo> _detectedDeckLinkPorts = new();

        private const string DeckLinkPortPrefix = "DeckLink: ";

        private static volatile bool _fillKeyHwShuttingDown = false;

        private static byte[]? ResolveFillKeyBuffer(string sourceName, bool isKey)
        {
            if (string.IsNullOrWhiteSpace(sourceName)) return null;
            if (sourceName.StartsWith(DeckLinkPortPrefix, StringComparison.OrdinalIgnoreCase))
            {
                bool sameAsFill = isKey && string.Equals(sourceName, FillKeyDskEngine.FillSource, StringComparison.OrdinalIgnoreCase);
                var dev = (isKey && !sameAsFill) ? _dedicatedKeyDevice : _dedicatedFillDevice;
                return dev?.GetLatestCompositeUyvy1080();
            }
            return CallReturnBridge.ResolveCustomReturnUyvy1080?.Invoke(sourceName);
        }

        private static unsafe void BlendFillKeyDskUyvy(byte* uyvyBuffer)
        {
            string fillSrc = FillKeyDskEngine.FillSource;
            if (string.IsNullOrWhiteSpace(fillSrc)) return;
            byte[]? fillBuf = ResolveFillKeyBuffer(fillSrc, isKey: false);
            if (fillBuf == null) return;
            byte[]? keyBuf = FillKeyDskEngine.IsLumaKeyMode ? fillBuf : ResolveFillKeyBuffer(FillKeyDskEngine.KeySource, isKey: true);
            FillKeyDskEngine.BlendOntoUyvy1080(uyvyBuffer, fillBuf, keyBuf);
        }

        private static unsafe void BlendFillKeyDskBgra(byte* bgraPtr, double? fadeOverride = null)
        {
            string fillSrc = FillKeyDskEngine.FillSource;
            if (string.IsNullOrWhiteSpace(fillSrc)) return;
            byte[]? fillBuf = ResolveFillKeyBuffer(fillSrc, isKey: false);
            if (fillBuf == null) return;
            byte[]? keyBuf = FillKeyDskEngine.IsLumaKeyMode ? fillBuf : ResolveFillKeyBuffer(FillKeyDskEngine.KeySource, isKey: true);
            FillKeyDskEngine.BlendOntoBgra1080(bgraPtr, fillBuf, keyBuf, fadeOverride);
        }

        internal static void StopFillKeyDskDedicatedDevices()
        {
            _fillKeyHwShuttingDown = true;
            lock (_fillKeyHwLock)
            {
                try { _dedicatedFillDevice?.StopCapture(); } catch { }
                try { _dedicatedKeyDevice?.StopCapture(); } catch { }
                _dedicatedFillDevice = null;
                _dedicatedKeyDevice = null;
                _dedicatedFillPortName = "";
                _dedicatedKeyPortName = "";
            }
        }

        private static List<DeckLinkDeviceInfo> EnumeratePhysicalDeckLinkPorts()
        {
            var result = new List<DeckLinkDeviceInfo>();
            try
            {
                IDeckLinkIterator iter = new CDeckLinkIterator();
                int idx = 0;
                while (true)
                {
                    iter.Next(out IDeckLink dl);
                    if (dl == null) break;
                    dl.GetModelName(out string modelName);
                    result.Add(new DeckLinkDeviceInfo { DisplayName = $"{modelName} (Port {idx + 1})", Index = idx });
                    idx++;
                }
            }
            catch { }
            return result;
        }

        internal void SyncFillKeyDskDedicatedHardware()
        {
            if (_fillKeyHwShuttingDown) return;

            // Run COM DeckLink enumeration/open on MTA background thread, reading latest desired ports inside lock
            System.Threading.Tasks.Task.Run(() =>
            {
                lock (_fillKeyHwLock)
                {
                    if (_fillKeyHwShuttingDown) return;

                    string wantFill = FillKeyDskEngine.FillSource ?? "";
                    string wantKey = FillKeyDskEngine.IsLumaKeyMode ? "" : (FillKeyDskEngine.KeySource ?? "");

                    bool needFillHw = wantFill.StartsWith(DeckLinkPortPrefix, StringComparison.OrdinalIgnoreCase);
                    bool needKeyHw = wantKey.StartsWith(DeckLinkPortPrefix, StringComparison.OrdinalIgnoreCase) &&
                                     !string.Equals(wantKey, wantFill, StringComparison.OrdinalIgnoreCase);

                    string targetFillPort = needFillHw ? wantFill.Substring(DeckLinkPortPrefix.Length).Trim() : "";
                    string targetKeyPort = needKeyHw ? wantKey.Substring(DeckLinkPortPrefix.Length).Trim() : "";

                    if (!string.Equals(_dedicatedFillPortName, targetFillPort, StringComparison.OrdinalIgnoreCase))
                    {
                        try { _dedicatedFillDevice?.StopCapture(); } catch { }
                        _dedicatedFillDevice = null;
                        _dedicatedFillPortName = "";

                        if (!string.IsNullOrWhiteSpace(targetFillPort))
                        {
                            _dedicatedFillDevice = OpenDedicatedDeckLinkPort(targetFillPort, "Fill+Key DSK Fill");
                            if (_dedicatedFillDevice != null) _dedicatedFillPortName = targetFillPort;
                        }
                    }

                    if (!string.Equals(_dedicatedKeyPortName, targetKeyPort, StringComparison.OrdinalIgnoreCase))
                    {
                        try { _dedicatedKeyDevice?.StopCapture(); } catch { }
                        _dedicatedKeyDevice = null;
                        _dedicatedKeyPortName = "";

                        if (!string.IsNullOrWhiteSpace(targetKeyPort))
                        {
                            _dedicatedKeyDevice = OpenDedicatedDeckLinkPort(targetKeyPort, "Fill+Key DSK Key");
                            if (_dedicatedKeyDevice != null) _dedicatedKeyPortName = targetKeyPort;
                        }
                    }
                }
            });
        }

        private DeckLinkDevice? OpenDedicatedDeckLinkPort(string portDisplayName, string roleName)
        {
            try
            {
                IDeckLinkIterator iter = new CDeckLinkIterator();
                int idx = 0;
                while (true)
                {
                    iter.Next(out IDeckLink dl);
                    if (dl == null) break;
                    dl.GetModelName(out string modelName);
                    string candidate = $"{modelName} (Port {idx + 1})";
                    if (string.Equals(candidate, portDisplayName, StringComparison.OrdinalIgnoreCase))
                    {
                        var dev = new DeckLinkDevice(dl, roleName);
                        dev.IsCompositeInput = true;
                        if (dev.StartCapture(_BMDDisplayMode.bmdModeHD1080p25, enableFormatDetection: true))
                        {
                            Log($"[{roleName}] Opened DeckLink card port '{candidate}' for Fill+Key DSK.");
                            return dev;
                        }
                        Log($"[{roleName}] Could not start DeckLink port '{candidate}' (may already be in use as PGM Output or Switcher Input — pick its 'Input N' entry if it is a Switcher Input).");
                        return null;
                    }
                    idx++;
                }
            }
            catch (Exception ex)
            {
                Log($"[{roleName}] DeckLink open error on '{portDisplayName}': {ex.Message}");
            }
            return null;
        }

        internal void RefreshFillKeyDskSources()
        {
            if (CmbFillKeyDskFill == null || CmbFillKeyDskKey == null) return;
            _updatingFillKeyDskUi = true;
            try
            {
                if (_detectedDeckLinkPorts.Count == 0)
                    _detectedDeckLinkPorts = EnumeratePhysicalDeckLinkPorts();

                var decklinkChoices = new List<string>();
                // 1. Active Switcher DeckLink inputs (Input 1, Input 2, ...) — zero hardware conflict
                foreach (var inp in DynamicInputs)
                {
                    if (!decklinkChoices.Contains(inp.DisplayName))
                        decklinkChoices.Add(inp.DisplayName);
                }
                // 2. Direct physical DeckLink card ports (for dedicated Fill/Key SDI connectors not on switcher)
                foreach (var port in _detectedDeckLinkPorts)
                {
                    if (port.Index < 0) continue;
                    string label = DeckLinkPortPrefix + port.DisplayName;
                    if (!decklinkChoices.Contains(label))
                        decklinkChoices.Add(label);
                }

                string curFill = FillKeyDskEngine.FillSource;
                string curKey = FillKeyDskEngine.KeySource;

                CmbFillKeyDskFill.Items.Clear();
                CmbFillKeyDskFill.Items.Add("(None)");
                foreach (var s in decklinkChoices) CmbFillKeyDskFill.Items.Add(s);
                if (!string.IsNullOrWhiteSpace(curFill) && !CmbFillKeyDskFill.Items.Contains(curFill))
                    CmbFillKeyDskFill.Items.Add(curFill);
                CmbFillKeyDskFill.SelectedItem = !string.IsNullOrWhiteSpace(curFill) ? curFill : "(None)";

                CmbFillKeyDskKey.Items.Clear();
                CmbFillKeyDskKey.Items.Add(FillKeyDskEngine.SameAsFillLumaLabel);
                foreach (var s in decklinkChoices) CmbFillKeyDskKey.Items.Add(s);
                if (!string.IsNullOrWhiteSpace(curKey) && !CmbFillKeyDskKey.Items.Contains(curKey))
                    CmbFillKeyDskKey.Items.Add(curKey);
                CmbFillKeyDskKey.SelectedItem = !string.IsNullOrWhiteSpace(curKey) ? curKey : FillKeyDskEngine.SameAsFillLumaLabel;
            }
            finally
            {
                _updatingFillKeyDskUi = false;
            }
        }

        internal void LoadFillKeyDskSettings(AppSettings settings)
        {
            FillKeyDskEngine.FillSource = settings.FillKeyDskFillSource ?? "";
            FillKeyDskEngine.KeySource = settings.FillKeyDskKeySource ?? "";
            FillKeyDskEngine.PreMultiplied = settings.FillKeyDskPreMultiplied;
            FillKeyDskEngine.InvertKey = settings.FillKeyDskInvertKey;
            FillKeyDskEngine.ClipPercent = Math.Clamp(settings.FillKeyDskClip, 0.0, 95.0);
            FillKeyDskEngine.GainPercent = Math.Clamp(settings.FillKeyDskGain, 0.0, 100.0);
            FillKeyDskEngine.OpacityPercent = Math.Clamp(settings.FillKeyDskOpacity <= 0 ? 100.0 : settings.FillKeyDskOpacity, 10.0, 100.0);
            FillKeyDskEngine.RebuildKeyLut();

            _updatingFillKeyDskUi = true;
            try
            {
                RefreshFillKeyDskSources();
                if (ChkFillKeyDskPreMul != null) ChkFillKeyDskPreMul.IsChecked = FillKeyDskEngine.PreMultiplied;
                if (ChkFillKeyDskInvert != null) ChkFillKeyDskInvert.IsChecked = FillKeyDskEngine.InvertKey;
                if (SldFillKeyDskClip != null) { SldFillKeyDskClip.Value = FillKeyDskEngine.ClipPercent; SldFillKeyDskClip.IsEnabled = !FillKeyDskEngine.PreMultiplied; }
                if (SldFillKeyDskGain != null) { SldFillKeyDskGain.Value = FillKeyDskEngine.GainPercent; SldFillKeyDskGain.IsEnabled = !FillKeyDskEngine.PreMultiplied; }
                if (SldFillKeyDskOpacity != null) SldFillKeyDskOpacity.Value = FillKeyDskEngine.OpacityPercent;
                if (TxtFillKeyDskClipVal != null) TxtFillKeyDskClipVal.Text = $"{Math.Round(FillKeyDskEngine.ClipPercent):0}%";
                if (TxtFillKeyDskGainVal != null) TxtFillKeyDskGainVal.Text = $"{Math.Round(FillKeyDskEngine.GainPercent):0}%";
                if (TxtFillKeyDskOpacityVal != null) TxtFillKeyDskOpacityVal.Text = $"{Math.Round(FillKeyDskEngine.OpacityPercent):0}%";
            }
            finally
            {
                _updatingFillKeyDskUi = false;
            }
            UpdateFillKeyDskUi();
            SyncCompositeSourceFlags();
            SyncFillKeyDskDedicatedHardware();
            if (!string.IsNullOrWhiteSpace(FillKeyDskEngine.FillSource)) EnsureTickerPreviewTimer();
        }

        internal void SaveFillKeyDskSettings(AppSettings settings)
        {
            settings.FillKeyDskFillSource = FillKeyDskEngine.FillSource ?? "";
            settings.FillKeyDskKeySource = FillKeyDskEngine.KeySource ?? "";
            settings.FillKeyDskPreMultiplied = FillKeyDskEngine.PreMultiplied;
            settings.FillKeyDskInvertKey = FillKeyDskEngine.InvertKey;
            settings.FillKeyDskClip = FillKeyDskEngine.ClipPercent;
            settings.FillKeyDskGain = FillKeyDskEngine.GainPercent;
            settings.FillKeyDskOpacity = FillKeyDskEngine.OpacityPercent;
        }

        private void UpdateFillKeyDskUi()
        {
            bool on = FillKeyDskEngine.TargetOn;
            if (BtnFillKeyDskCut != null)
            {
                BtnFillKeyDskCut.Content = on ? "ON AIR: ON" : "ON AIR: OFF";
                BtnFillKeyDskCut.Background = new System.Windows.Media.SolidColorBrush(
                    on ? System.Windows.Media.Color.FromRgb(220, 38, 38) : System.Windows.Media.Color.FromRgb(66, 66, 66));
            }
            if (BtnFillKeyDskAuto != null)
            {
                BtnFillKeyDskAuto.Content = on ? "AUTO OFF" : "AUTO ON";
            }
        }

        internal void UpdateFillKeyDskPreviewElement()
        {
            string fillSrc = FillKeyDskEngine.FillSource;
            bool hasFill = !string.IsNullOrWhiteSpace(fillSrc);
            bool activeOnPgm = FillKeyDskEngine.IsActiveOrAnimating();
            bool cardVisible = PreviewFillKeyDskDedicated != null && PreviewFillKeyDskDedicated.IsVisible;

            if (!hasFill)
            {
                if (PreviewFillKeyDskOverlay != null) PreviewFillKeyDskOverlay.Visibility = Visibility.Collapsed;
                if (TxtFillKeyDskPreviewPlaceholder != null) TxtFillKeyDskPreviewPlaceholder.Visibility = Visibility.Visible;
                return;
            }

            if (!activeOnPgm && !cardVisible)
            {
                if (PreviewFillKeyDskOverlay != null) PreviewFillKeyDskOverlay.Visibility = Visibility.Collapsed;
                return;
            }

            byte[]? fillBuf = ResolveFillKeyBuffer(fillSrc, isKey: false);
            byte[]? keyBuf = FillKeyDskEngine.IsLumaKeyMode ? fillBuf : ResolveFillKeyBuffer(FillKeyDskEngine.KeySource, isKey: true);

            if (cardVisible)
            {
                // Separate FILL live monitor
                if (PreviewFillKeyDskFillMonitor != null)
                {
                    if (fillBuf != null && fillBuf.Length >= 1920 * 1080 * 2)
                    {
                        if (_bmpFillKeyDskFillMon == null)
                        {
                            _bmpFillKeyDskFillMon = new System.Windows.Media.Imaging.WriteableBitmap(240, 135, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                            _fillKeyDskFillMonBgra = new byte[240 * 135 * 4];
                            PreviewFillKeyDskFillMonitor.Source = _bmpFillKeyDskFillMon;
                        }
                        FillKeyDskEngine.RenderMonitorBgra240(_fillKeyDskFillMonBgra!, fillBuf, asKeyMatte: false);
                        _bmpFillKeyDskFillMon.WritePixels(new Int32Rect(0, 0, 240, 135), _fillKeyDskFillMonBgra!, 240 * 4, 0);
                        PreviewFillKeyDskFillMonitor.Visibility = Visibility.Visible;
                        if (TxtFillKeyDskFillNoSig != null) TxtFillKeyDskFillNoSig.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        PreviewFillKeyDskFillMonitor.Visibility = Visibility.Collapsed;
                        if (TxtFillKeyDskFillNoSig != null) TxtFillKeyDskFillNoSig.Visibility = Visibility.Visible;
                    }
                }

                // Separate KEY matte live monitor
                if (PreviewFillKeyDskKeyMonitor != null)
                {
                    if (TxtFillKeyDskKeyBadge != null)
                        TxtFillKeyDskKeyBadge.Text = FillKeyDskEngine.IsLumaKeyMode ? "KEY (LUMA)" : "KEY";

                    if (keyBuf != null && keyBuf.Length >= 1920 * 1080 * 2)
                    {
                        if (_bmpFillKeyDskKeyMon == null)
                        {
                            _bmpFillKeyDskKeyMon = new System.Windows.Media.Imaging.WriteableBitmap(240, 135, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                            _fillKeyDskKeyMonBgra = new byte[240 * 135 * 4];
                            PreviewFillKeyDskKeyMonitor.Source = _bmpFillKeyDskKeyMon;
                        }
                        FillKeyDskEngine.RenderMonitorBgra240(_fillKeyDskKeyMonBgra!, keyBuf, asKeyMatte: true);
                        _bmpFillKeyDskKeyMon.WritePixels(new Int32Rect(0, 0, 240, 135), _fillKeyDskKeyMonBgra!, 240 * 4, 0);
                        PreviewFillKeyDskKeyMonitor.Visibility = Visibility.Visible;
                        if (TxtFillKeyDskKeyNoSig != null) TxtFillKeyDskKeyNoSig.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        PreviewFillKeyDskKeyMonitor.Visibility = Visibility.Collapsed;
                        if (TxtFillKeyDskKeyNoSig != null) TxtFillKeyDskKeyNoSig.Visibility = Visibility.Visible;
                    }
                }
            }

            if (fillBuf == null || fillBuf.Length < 1920 * 1080 * 2)
            {
                if (PreviewFillKeyDskOverlay != null) PreviewFillKeyDskOverlay.Visibility = Visibility.Collapsed;
                if (TxtFillKeyDskPreviewPlaceholder != null) TxtFillKeyDskPreviewPlaceholder.Visibility = Visibility.Visible;
                return;
            }

            if (cardVisible && PreviewFillKeyDskDedicated != null)
            {
                if (_bmpFillKeyDskCard == null)
                {
                    _bmpFillKeyDskCard = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                    _fillKeyDskCardBgra = new byte[480 * 270 * 4];
                    PreviewFillKeyDskDedicated.Source = _bmpFillKeyDskCard;
                }
                FillKeyDskEngine.RenderPreviewBgra480(_fillKeyDskCardBgra!, fillBuf, keyBuf, withCheckerboard: true, opacityScale: 1.0);
                _bmpFillKeyDskCard.WritePixels(new Int32Rect(0, 0, 480, 270), _fillKeyDskCardBgra!, 480 * 4, 0);
                if (TxtFillKeyDskPreviewPlaceholder != null) TxtFillKeyDskPreviewPlaceholder.Visibility = Visibility.Collapsed;
            }

            if (PreviewFillKeyDskOverlay != null)
            {
                double fade = FillKeyDskEngine.GetFadeFactor();
                if (activeOnPgm && fade > 0.001)
                {
                    if (_bmpFillKeyDskPgm == null)
                    {
                        _bmpFillKeyDskPgm = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                        _fillKeyDskPgmBgra = new byte[480 * 270 * 4];
                        PreviewFillKeyDskOverlay.Source = _bmpFillKeyDskPgm;
                    }
                    FillKeyDskEngine.RenderPreviewBgra480(_fillKeyDskPgmBgra!, fillBuf, keyBuf, withCheckerboard: false, opacityScale: fade);
                    _bmpFillKeyDskPgm.WritePixels(new Int32Rect(0, 0, 480, 270), _fillKeyDskPgmBgra!, 480 * 4, 0);
                    PreviewFillKeyDskOverlay.Visibility = Visibility.Visible;
                }
                else
                {
                    PreviewFillKeyDskOverlay.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void BtnRefreshFillKeyDskSources_Click(object sender, RoutedEventArgs e)
        {
            _detectedDeckLinkPorts = EnumeratePhysicalDeckLinkPorts();
            RefreshFillKeyDskSources();
        }
        private void CmbFillKeyDsk_DropDownOpened(object sender, EventArgs e) => RefreshFillKeyDskSources();

        private void CmbFillKeyDskFill_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_updatingFillKeyDskUi || CmbFillKeyDskFill?.SelectedItem == null) return;
            string sel = CmbFillKeyDskFill.SelectedItem.ToString() ?? "";
            FillKeyDskEngine.FillSource = string.Equals(sel, "(None)", StringComparison.OrdinalIgnoreCase) ? "" : sel;
            CallReturnBridge.ResolveCustomReturnUyvy1080 = ResolveCompositeSourceUyvy1080;
            SyncCompositeSourceFlags();
            SyncFillKeyDskDedicatedHardware();
            if (!string.IsNullOrWhiteSpace(FillKeyDskEngine.FillSource)) EnsureTickerPreviewTimer();
            UpdateFillKeyDskPreviewElement();
            SaveCurrentSettings();
        }

        private void CmbFillKeyDskKey_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_updatingFillKeyDskUi || CmbFillKeyDskKey?.SelectedItem == null) return;
            string sel = CmbFillKeyDskKey.SelectedItem.ToString() ?? "";
            FillKeyDskEngine.KeySource = string.Equals(sel, FillKeyDskEngine.SameAsFillLumaLabel, StringComparison.OrdinalIgnoreCase) ? "" : sel;
            CallReturnBridge.ResolveCustomReturnUyvy1080 = ResolveCompositeSourceUyvy1080;
            SyncCompositeSourceFlags();
            SyncFillKeyDskDedicatedHardware();
            UpdateFillKeyDskPreviewElement();
            SaveCurrentSettings();
        }

        private void BtnFillKeyDskCut_Click(object sender, RoutedEventArgs e)
        {
            if (!FillKeyDskEngine.TargetOn && string.IsNullOrWhiteSpace(FillKeyDskEngine.FillSource))
            {
                MessageBox.Show(this, "Select a Fill input source first (e.g. DeckLink In 3).", "Fill + Key DSK", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (_isDskPvwMode)
            {
                _fillKeyPvwUseAuto = false;
                TogglePvwStagedDsk("FillKey");
                return;
            }
            CallReturnBridge.ResolveCustomReturnUyvy1080 = ResolveCompositeSourceUyvy1080;
            FillKeyDskEngine.SetCut(!FillKeyDskEngine.TargetOn);
            SyncCompositeSourceFlags();
            EnsureTickerPreviewTimer();
            UpdateFillKeyDskUi();
            UpdateFillKeyDskPreviewElement();
            Log($"Fill+Key DSK CUT: {(FillKeyDskEngine.TargetOn ? "ON AIR" : "OFF")} (Fill={FillKeyDskEngine.FillSource}, Key={(FillKeyDskEngine.IsLumaKeyMode ? "Luma" : FillKeyDskEngine.KeySource)})");
        }

        private void BtnFillKeyDskAuto_Click(object sender, RoutedEventArgs e)
        {
            if (!FillKeyDskEngine.TargetOn && string.IsNullOrWhiteSpace(FillKeyDskEngine.FillSource))
            {
                MessageBox.Show(this, "Select a Fill input source first (e.g. DeckLink In 3).", "Fill + Key DSK", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (_isDskPvwMode)
            {
                _fillKeyPvwUseAuto = true;
                TogglePvwStagedDsk("FillKey");
                return;
            }
            CallReturnBridge.ResolveCustomReturnUyvy1080 = ResolveCompositeSourceUyvy1080;
            FillKeyDskEngine.TriggerAutoFade();
            SyncCompositeSourceFlags();
            EnsureTickerPreviewTimer();
            UpdateFillKeyDskUi();
            Log($"Fill+Key DSK AUTO: {(FillKeyDskEngine.TargetOn ? "Fading ON AIR" : "Fading OFF")}");
        }

        private void ChkFillKeyDskPreMul_Changed(object sender, RoutedEventArgs e)
        {
            if (_updatingFillKeyDskUi) return;
            FillKeyDskEngine.PreMultiplied = ChkFillKeyDskPreMul?.IsChecked == true;
            if (SldFillKeyDskClip != null) SldFillKeyDskClip.IsEnabled = !FillKeyDskEngine.PreMultiplied;
            if (SldFillKeyDskGain != null) SldFillKeyDskGain.IsEnabled = !FillKeyDskEngine.PreMultiplied;
            FillKeyDskEngine.RebuildKeyLut();
            UpdateFillKeyDskPreviewElement();
            SaveCurrentSettings();
        }

        private void ChkFillKeyDskInvert_Changed(object sender, RoutedEventArgs e)
        {
            if (_updatingFillKeyDskUi) return;
            FillKeyDskEngine.InvertKey = ChkFillKeyDskInvert?.IsChecked == true;
            FillKeyDskEngine.RebuildKeyLut();
            UpdateFillKeyDskPreviewElement();
            SaveCurrentSettings();
        }

        private void SldFillKeyDskClip_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_updatingFillKeyDskUi) return;
            FillKeyDskEngine.ClipPercent = Math.Clamp(e.NewValue, 0.0, 95.0);
            if (TxtFillKeyDskClipVal != null) TxtFillKeyDskClipVal.Text = $"{Math.Round(FillKeyDskEngine.ClipPercent):0}%";
            FillKeyDskEngine.RebuildKeyLut();
            UpdateFillKeyDskPreviewElement();
        }

        private void SldFillKeyDskGain_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_updatingFillKeyDskUi) return;
            FillKeyDskEngine.GainPercent = Math.Clamp(e.NewValue, 0.0, 100.0);
            if (TxtFillKeyDskGainVal != null) TxtFillKeyDskGainVal.Text = $"{Math.Round(FillKeyDskEngine.GainPercent):0}%";
            FillKeyDskEngine.RebuildKeyLut();
            UpdateFillKeyDskPreviewElement();
        }

        private void SldFillKeyDskOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_updatingFillKeyDskUi) return;
            FillKeyDskEngine.OpacityPercent = Math.Clamp(e.NewValue, 10.0, 100.0);
            if (TxtFillKeyDskOpacityVal != null) TxtFillKeyDskOpacityVal.Text = $"{Math.Round(FillKeyDskEngine.OpacityPercent):0}%";
            UpdateFillKeyDskPreviewElement();
        }

        internal unsafe void UpdatePipPreviewElement()
        {
            if (PreviewPipOverlay == null) return;
            if (!IsPipOverlayEnabled || string.IsNullOrWhiteSpace(PipSource))
            {
                PreviewPipOverlay.Visibility = Visibility.Collapsed;
                return;
            }
            byte[]? srcUyvy = CallReturnBridge.ResolveCustomReturnUyvy1080?.Invoke(PipSource);
            if (srcUyvy == null || srcUyvy.Length < 1920 * 1080 * 2)
            {
                PreviewPipOverlay.Visibility = Visibility.Collapsed;
                return;
            }

            double sizePct = Math.Clamp(PipSizePercent, 12.0, 50.0) / 100.0;
            int cropL = (int)Math.Round(1920 * Math.Clamp(PipCropLeft, 0.0, 45.0) / 100.0) & ~1;
            int cropR = (int)Math.Round(1920 * Math.Clamp(PipCropRight, 0.0, 45.0) / 100.0) & ~1;
            int cropT = (int)Math.Round(1080 * Math.Clamp(PipCropTop, 0.0, 45.0) / 100.0);
            int cropB = (int)Math.Round(1080 * Math.Clamp(PipCropBottom, 0.0, 45.0) / 100.0);
            int srcW = Math.Max(32, 1920 - cropL - cropR) & ~1;
            int srcH = Math.Max(32, 1080 - cropT - cropB);

            int pw = Math.Max(32, (int)Math.Round(270 * sizePct * (srcW / (double)srcH)) & ~1);
            int ph = Math.Max(20, (int)Math.Round(270 * sizePct));
            if (_bmpPipPreview == null || _bmpPipPreview.PixelWidth != pw || _bmpPipPreview.PixelHeight != ph)
            {
                _bmpPipPreview = new System.Windows.Media.Imaging.WriteableBitmap(pw, ph, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                _pipPreviewBgra = new byte[pw * ph * 4];
                PreviewPipOverlay.Source = _bmpPipPreview;
            }
            var bgra = _pipPreviewBgra!;
            int border = (int)Math.Clamp(Math.Round(PipBorderPx / 3.0), 0, 4);
            var bCol = ParseMediaColor(PipBorderColorHex, System.Windows.Media.Colors.White);
            byte opAlpha = (byte)Math.Clamp((int)Math.Round(255.0 * Math.Clamp(PipOpacityPercent, 20.0, 100.0) / 100.0), 40, 255);

            fixed (byte* srcPtr = srcUyvy)
            fixed (byte* dstPtr = bgra)
            {
                for (int y = 0; y < ph; y++)
                {
                    bool vBorder = border > 0 && (y < border || y >= ph - border);
                    int sy = cropT + (y * srcH) / ph;
                    byte* sRow = srcPtr + sy * 3840;
                    byte* dRow = dstPtr + y * pw * 4;
                    for (int x = 0; x < pw; x++)
                    {
                        int dOff = x * 4;
                        if (vBorder || (border > 0 && (x < border || x >= pw - border)))
                        {
                            dRow[dOff] = bCol.B; dRow[dOff + 1] = bCol.G; dRow[dOff + 2] = bCol.R; dRow[dOff + 3] = opAlpha;
                        }
                        else
                        {
                            int sx = cropL + (x * srcW) / pw;
                            int pairOff = (sx & ~1) * 2;
                            int u = sRow[pairOff] - 128;
                            int yv = ((sx & 1) == 0 ? sRow[pairOff + 1] : sRow[pairOff + 3]) - 16;
                            int v = sRow[pairOff + 2] - 128;
                            int c = (298 * yv) >> 8;
                            dRow[dOff] = (byte)Math.Clamp(c + ((516 * u) >> 8), 0, 255);
                            dRow[dOff + 1] = (byte)Math.Clamp(c - ((100 * u + 208 * v) >> 8), 0, 255);
                            dRow[dOff + 2] = (byte)Math.Clamp(c + ((409 * v) >> 8), 0, 255);
                            dRow[dOff + 3] = opAlpha;
                        }
                    }
                }
            }

            _bmpPipPreview.WritePixels(new Int32Rect(0, 0, pw, ph), bgra, pw * 4, 0);
            PreviewPipOverlay.Width = pw;
            PreviewPipOverlay.Height = ph;
            System.Windows.Controls.Canvas.SetLeft(PreviewPipOverlay, (480.0 - pw) * (Math.Clamp(PipXPercent, 0.0, 100.0) / 100.0));
            System.Windows.Controls.Canvas.SetTop(PreviewPipOverlay, (270.0 - ph) * (Math.Clamp(PipYPercent, 0.0, 100.0) / 100.0));
            PreviewPipOverlay.Visibility = Visibility.Visible;
        }

        internal void RefreshPipOverlayContent(bool save)
        {
            if (TxtPipSummary != null)
                TxtPipSummary.Text = string.IsNullOrWhiteSpace(PipSource) ? "No source" : PipSource;
            UpdatePipPreviewElement();
            SyncCompositeSourceFlags();
            if (save) SaveCurrentSettings();
        }

        internal void SetPipOverlayActiveState(bool enabled)
        {
            bool changed = IsPipOverlayEnabled != enabled;
            CallReturnBridge.ResolveCustomReturnUyvy1080 = ResolveCompositeSourceUyvy1080;
            IsPipOverlayEnabled = enabled;
            if (changed) AsRunLogger.RecordEvent("DSK", "PiP", enabled ? "ON" : "OFF", PipSource);
            if (enabled)
                EnsureTickerPreviewTimer();
            if (BtnTogglePip != null)
            {
                BtnTogglePip.Content = enabled ? "PiP: ON" : "PiP: OFF";
                BtnTogglePip.Background = new System.Windows.Media.SolidColorBrush(
                    enabled ? System.Windows.Media.Color.FromRgb(46, 125, 50) : System.Windows.Media.Color.FromRgb(66, 66, 66));
            }
            _pipEditorWindow?.RefreshToggleButton();
            UpdatePipPreviewElement();
            SyncCompositeSourceFlags();
        }

        private void BtnTogglePip_Click(object sender, RoutedEventArgs e)
        {
            if (!IsPipOverlayEnabled && string.IsNullOrWhiteSpace(PipSource))
            {
                var list = BuildCompositeSourceList();
                if (list.Count > 0) PipSource = list[0];
            }
            if (_isDskPvwMode)
            {
                TogglePvwStagedDsk("Pip");
                return;
            }
            SetPipOverlayActiveState(!IsPipOverlayEnabled);
            SaveCurrentSettings();
        }

        private void BtnOpenPipEditor_Click(object sender, RoutedEventArgs e)
        {
            if (_pipEditorWindow != null && _pipEditorWindow.IsVisible)
            {
                BringWindowToFront(_pipEditorWindow);
                return;
            }
            _pipEditorWindow = new PipEditorWindow(this, BuildCompositeSourceList());
            DskLivePgmPreviewBox.Attach(_pipEditorWindow, this, "Pip");
            _pipEditorWindow.Closed += (_, __) => _pipEditorWindow = null;
            _pipEditorWindow.Show();
        }

        // ==================== DSK PREVIEW ON PVW (CONFIDENCE STAGING + TIE) ====================
        private bool _isDskPvwMode = false;
        private readonly HashSet<string> _pvwStagedDsks = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _pvwStagedLocalCgPageIds = new(StringComparer.OrdinalIgnoreCase);
        private System.Windows.Threading.DispatcherTimer? _pvwDskTimer;
        private System.Windows.Media.Imaging.WriteableBitmap? _bmpPvwDskComposite;
        private byte[]? _pvwDskBgra1080;
        private byte[]? _pvwDskBgra480;

        internal bool HasStagedPvwDsks() => _pvwStagedDsks.Count > 0 || _pvwStagedLocalCgPageIds.Count > 0;

        private void BtnDskPvwMode_Changed(object sender, RoutedEventArgs e)
        {
            _isDskPvwMode = BtnDskPvwMode?.IsChecked == true;
            if (BtnDskPvwMode != null)
            {
                BtnDskPvwMode.Content = _isDskPvwMode ? "● DSK→PVW" : "DSK→PVW";
                BtnDskPvwMode.Background = new System.Windows.Media.SolidColorBrush(_isDskPvwMode
                    ? System.Windows.Media.Color.FromRgb(22, 163, 74)
                    : System.Windows.Media.Color.FromRgb(15, 23, 42));
                BtnDskPvwMode.Foreground = new System.Windows.Media.SolidColorBrush(_isDskPvwMode
                    ? System.Windows.Media.Colors.White
                    : System.Windows.Media.Color.FromRgb(224, 242, 254));
                BtnDskPvwMode.BorderBrush = new System.Windows.Media.SolidColorBrush(_isDskPvwMode
                    ? System.Windows.Media.Color.FromRgb(134, 239, 172)
                    : System.Windows.Media.Color.FromRgb(56, 189, 248));
            }
            RefreshPvwDskUi();
        }

        private void BtnPvwSafeGuides_Changed(object sender, RoutedEventArgs e)
        {
            bool on = BtnPvwSafeGuides?.IsChecked == true;
            if (PvwSafeGuidesCanvas != null)
                PvwSafeGuidesCanvas.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (BtnPvwSafeGuides != null)
            {
                BtnPvwSafeGuides.Background = new System.Windows.Media.SolidColorBrush(on
                    ? System.Windows.Media.Color.FromRgb(14, 116, 144)
                    : System.Windows.Media.Color.FromRgb(30, 41, 59));
                BtnPvwSafeGuides.Foreground = new System.Windows.Media.SolidColorBrush(on
                    ? System.Windows.Media.Colors.White
                    : System.Windows.Media.Color.FromRgb(148, 163, 184));
            }
        }

        private void TogglePvwStagedDsk(string key)
        {
            if (!_pvwStagedDsks.Remove(key))
            {
                EnsureDskContentPreparedForPvw(key);
                _pvwStagedDsks.Add(key);
            }
            EnsurePvwDskTimer();
            RefreshPvwDskUi();
            RenderPvwDskOverlayPreview();
        }

        private void TogglePvwStagedLocalCgPage(string pageId)
        {
            if (!_pvwStagedLocalCgPageIds.Remove(pageId))
            {
                var page = _localCgPages.FirstOrDefault(p => p.Id == pageId);
                if (page != null && (!_localCgLayersById.TryGetValue(pageId, out var layer) || (layer.Overlay == null && (layer.Elements == null || layer.Elements.Length == 0))))
                    RenderAndStorePageLayer(page);
                _pvwStagedLocalCgPageIds.Add(pageId);
            }
            EnsurePvwDskTimer();
            RefreshPvwDskUi();
            RenderPvwDskOverlayPreview();
        }

        private void EnsureDskContentPreparedForPvw(string key)
        {
            switch (key)
            {
                case "Ticker": RebuildTickerStrip(); break;
                case "Breaking": RebuildBreakingNewsSlides(); break;
                case "Clock": RefreshClockOverlayContent(save: false); break;
                case "LowerThird": if (_currentLowerThirdPill == null) RefreshLowerThirdOverlayContent(save: false); break;
                case "Scoreboard": if (_currentScoreboardPill == null) RefreshScoreboardOverlayContent(save: false); break;
                case "Qr": if (_currentQrPill == null) RefreshQrOverlayContent(save: false); break;
                case "Live": if (_currentLivePill == null) RefreshLiveOverlayContent(save: false); break;
                case "Location": if (_currentLocationPill == null) RefreshLocationOverlayContent(save: false); break;
                case "Credits": RefreshCreditsOverlayContent(save: false); break;
            }
        }

        private void EnsurePvwDskTimer()
        {
            if (HasStagedPvwDsks())
            {
                if (_pvwDskTimer == null)
                {
                    _pvwDskTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                    _pvwDskTimer.Tick += (_, __) => RenderPvwDskOverlayPreview();
                }
                if (!_pvwDskTimer.IsEnabled) _pvwDskTimer.Start();
            }
            else if (_pvwDskTimer != null)
            {
                _pvwDskTimer.Stop();
            }
        }

        private void BtnTakePvwDsks_Click(object sender, RoutedEventArgs e) => TakeStagedPvwDsksToPgm();
        private void BtnClearPvwDsks_Click(object sender, RoutedEventArgs e) => ClearStagedPvwDsks();

        internal void TakeStagedPvwDsksToPgm()
        {
            var dsks = _pvwStagedDsks.ToList();
            var cgIds = _pvwStagedLocalCgPageIds.ToList();
            _pvwStagedDsks.Clear();
            _pvwStagedLocalCgPageIds.Clear();

            foreach (var key in dsks)
            {
                switch (key)
                {
                    case "Logo": SetLogoOverlayActiveState(!IsLogoOverlayEnabled); break;
                    case "Html": SetHtmlOverlayActiveState(!IsHtmlOverlayEnabled); break;
                    case "Ndi": SetNdiOverlayActiveState(!IsNdiOverlayEnabled); break;
                    case "Omt": SetOmtOverlayActiveState(!IsOmtOverlayEnabled); break;
                    case "R3CG": SetFsOverlayActiveState(!IsFsOverlayEnabled); break;
                    case "Ticker": SetTickerOverlayActiveState(!IsTickerOverlayEnabled); break;
                    case "Breaking": SetBreakingNewsActiveState(!IsBreakingNewsEnabled); break;
                    case "Clock": SetClockOverlayActiveState(!IsClockOverlayEnabled); break;
                    case "LowerThird": SetLowerThirdOverlayActiveState(!IsLowerThirdOverlayEnabled); break;
                    case "Scoreboard": SetScoreboardOverlayActiveState(!IsScoreboardOverlayEnabled); break;
                    case "Qr": SetQrOverlayActiveState(!IsQrOverlayEnabled); break;
                    case "Live": SetLiveOverlayActiveState(!IsLiveOverlayEnabled); break;
                    case "Location": SetLocationOverlayActiveState(!IsLocationOverlayEnabled); break;
                    case "Credits": SetCreditsOverlayActiveState(!IsCreditsOverlayEnabled); break;
                    case "Pip": SetPipOverlayActiveState(!IsPipOverlayEnabled); break;
                    case "Visualizer": SetVisualizerOverlayActiveState(!VisualizerEngine.IsEnabled); break;
                    case "Telestrator": SetTelestratorActiveState(!Telestrator.IsEnabled); break;
                    case "FillKey":
                        CallReturnBridge.ResolveCustomReturnUyvy1080 = ResolveCompositeSourceUyvy1080;
                        if (_fillKeyPvwUseAuto) FillKeyDskEngine.TriggerAutoFade(!FillKeyDskEngine.TargetOn);
                        else FillKeyDskEngine.SetCut(!FillKeyDskEngine.TargetOn);
                        SyncCompositeSourceFlags();
                        EnsureTickerPreviewTimer();
                        UpdateFillKeyDskUi();
                        UpdateFillKeyDskPreviewElement();
                        break;
                }
            }
            foreach (var pageId in cgIds)
            {
                SetLocalCgPageActiveState(pageId, !IsLocalCgPageOnAir(pageId));
            }

            if (dsks.Count > 0) SaveCurrentSettings();
            EnsurePvwDskTimer();
            RefreshPvwDskUi();
            RenderPvwDskOverlayPreview();
        }

        internal void ClearStagedPvwDsks()
        {
            _pvwStagedDsks.Clear();
            _pvwStagedLocalCgPageIds.Clear();
            EnsurePvwDskTimer();
            RefreshPvwDskUi();
            RenderPvwDskOverlayPreview();
        }

        private void RefreshPvwDskUi()
        {
            int count = _pvwStagedDsks.Count + _pvwStagedLocalCgPageIds.Count;
            if (BdrPvwDskBar != null)
                BdrPvwDskBar.Visibility = (_isDskPvwMode || count > 0) ? Visibility.Visible : Visibility.Collapsed;
            if (TxtPvwDskCount != null)
            {
                if (count == 0)
                    TxtPvwDskCount.Text = "PVW DSK: click any DSK to stage IN / OUT";
                else
                {
                    var names = _pvwStagedDsks.Select(k => (IsDskKeyOnAir(k) ? "-" : "+") + k).ToList();
                    foreach (var pid in _pvwStagedLocalCgPageIds)
                    {
                        var pg = _localCgPages.FirstOrDefault(p => p.Id == pid);
                        names.Add((IsLocalCgPageOnAir(pid) ? "-" : "+") + (pg?.Name ?? "CG"));
                    }
                    TxtPvwDskCount.Text = $"PVW ({count}): " + string.Join(", ", names);
                }
            }
            if (BtnTakePvwDsks != null) BtnTakePvwDsks.IsEnabled = count > 0;

            var pvwInBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(14, 116, 144));
            var pvwOutBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(217, 119, 6));
            var onBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(46, 125, 50));
            var offBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(66, 66, 66));

            void StyleBtn(System.Windows.Controls.Button? btn, string key, bool pgmOn, string onTxt, string offTxt, string shortName)
            {
                if (btn == null) return;
                if (_pvwStagedDsks.Contains(key))
                {
                    btn.Content = pgmOn ? $"OUT: {shortName}" : $"PVW: {shortName}";
                    btn.Background = pgmOn ? pvwOutBrush : pvwInBrush;
                }
                else
                {
                    btn.Content = pgmOn ? onTxt : offTxt;
                    btn.Background = pgmOn ? onBrush : offBrush;
                }
            }

            StyleBtn(BtnToggleLogo, "Logo", IsLogoOverlayEnabled, "LOGO: ON", "LOGO: OFF", "LOGO");
            StyleBtn(BtnToggleHtmlOverlay, "Html", IsHtmlOverlayEnabled, "CG: ON", "CG: OFF", "HTML");
            StyleBtn(BtnToggleNdiOverlay, "Ndi", IsNdiOverlayEnabled, "CG: ON", "CG: OFF", "NDI");
            StyleBtn(BtnToggleOmtOverlay, "Omt", IsOmtOverlayEnabled, "CG: ON", "CG: OFF", "OMT");
            StyleBtn(BtnToggleFsOverlay, "R3CG", IsFsOverlayEnabled, "CG: ON", "CG: OFF", "R3");
            StyleBtn(BtnToggleTicker, "Ticker", IsTickerOverlayEnabled, "TICKER: ON", "TICKER: OFF", "TICKER");
            StyleBtn(BtnToggleBreaking, "Breaking", IsBreakingNewsEnabled, "BREAKING: ON", "BREAKING: OFF", "BRK");
            StyleBtn(BtnToggleClock, "Clock", IsClockOverlayEnabled, "CLOCK: ON", "CLOCK: OFF", "CLOCK");
            StyleBtn(BtnToggleLowerThird, "LowerThird", IsLowerThirdOverlayEnabled, "L3RD: ON", "L3RD: OFF", "L3RD");
            StyleBtn(BtnToggleScoreboard, "Scoreboard", IsScoreboardOverlayEnabled, "SCORE: ON", "SCORE: OFF", "SCORE");
            StyleBtn(BtnToggleQr, "Qr", IsQrOverlayEnabled, "QR: ON", "QR: OFF", "QR");
            StyleBtn(BtnToggleLive, "Live", IsLiveOverlayEnabled, "LIVE: ON", "LIVE: OFF", "LIVE");
            StyleBtn(BtnToggleLocation, "Location", IsLocationOverlayEnabled, "LOC: ON", "LOC: OFF", "LOC");
            StyleBtn(BtnToggleCredits, "Credits", IsCreditsOverlayEnabled, "CREDITS: ON", "CREDITS: OFF", "CRED");
            StyleBtn(BtnTogglePip, "Pip", IsPipOverlayEnabled, "PiP: ON", "PiP: OFF", "PiP");
            StyleBtn(BtnToggleVisualizer, "Visualizer", VisualizerEngine.IsEnabled, "EQ: ON", "EQ: OFF", "EQ");
            StyleBtn(BtnToggleTelestrator, "Telestrator", Telestrator.IsEnabled, "DRAW: ON", "DRAW: OFF", "DRAW");
            if (BtnFillKeyDskCut != null)
            {
                if (_pvwStagedDsks.Contains("FillKey"))
                {
                    BtnFillKeyDskCut.Content = FillKeyDskEngine.TargetOn ? "OUT: F+K" : "PVW: F+K";
                    BtnFillKeyDskCut.Background = FillKeyDskEngine.TargetOn ? pvwOutBrush : pvwInBrush;
                }
                else
                {
                    UpdateFillKeyDskUi();
                }
            }

            if (BtnToggleLocalCg != null && _localCgPages.Count > 0)
            {
                var page = _localCgPages[Math.Clamp(_activeLocalCgPageIndex, 0, _localCgPages.Count - 1)];
                bool live = IsLocalCgPageOnAir(page.Id);
                if (_pvwStagedLocalCgPageIds.Contains(page.Id))
                {
                    BtnToggleLocalCg.Content = live ? "OUT: CG" : "PVW: CG";
                    BtnToggleLocalCg.Background = live ? pvwOutBrush : pvwInBrush;
                }
                else
                {
                    BtnToggleLocalCg.Content = live ? "● CG: ON" : "CG: OFF";
                    BtnToggleLocalCg.Background = live ? onBrush : offBrush;
                }
            }
        }

        private unsafe void RenderPvwDskOverlayPreview()
        {
            if (PreviewPvwDskComposite == null) return;
            if (!HasStagedPvwDsks())
            {
                PreviewPvwDskComposite.Visibility = Visibility.Collapsed;
                return;
            }

            const int fullBytes = 1920 * 1080 * 4;
            _pvwDskBgra1080 ??= new byte[fullBytes];
            Array.Clear(_pvwDskBgra1080, 0, fullBytes);

            bool StageIn(string k) => _pvwStagedDsks.Contains(k) && !IsDskKeyOnAir(k);

            fixed (byte* bgraPtr = _pvwDskBgra1080)
            {
                var layerOrder = DskLayerOrderManager.CurrentOrder;
                for (int li = 0; li < layerOrder.Length; li++)
                {
                    switch (layerOrder[li])
                    {
                        case "PiP":
                            if (StageIn("Pip")) BlendPipOverlayBgra(bgraPtr);
                            break;
                        case "Visualizer":
                            if (StageIn("Visualizer")) VisualizerEngine.BlendOntoBgra1080(bgraPtr);
                            break;
                        case "NdiCg":
                            if (StageIn("Ndi") && CurrentNdiOverlay != null)
                            {
                                var o = CurrentNdiOverlay;
                                ProgramCompositor.BlendPreparedRegionBgra(bgraPtr, o.StartX, o.StartY, o.Width, o.Height, o.Y, o.U, o.V, o.A, NdiOverlayOpacityPercent);
                            }
                            break;
                        case "OmtCg":
                            if (StageIn("Omt") && CurrentOmtOverlay != null)
                            {
                                var o = CurrentOmtOverlay;
                                ProgramCompositor.BlendPreparedRegionBgra(bgraPtr, o.StartX, o.StartY, o.Width, o.Height, o.Y, o.U, o.V, o.A, OmtOverlayOpacityPercent);
                            }
                            break;
                        case "FsCg":
                            if (StageIn("R3CG") && CurrentFsOverlay != null)
                            {
                                var o = CurrentFsOverlay;
                                ProgramCompositor.BlendPreparedRegionBgra(bgraPtr, o.StartX, o.StartY, o.Width, o.Height, o.Y, o.U, o.V, o.A, FsOverlayOpacityPercent);
                            }
                            break;
                        case "HtmlCg":
                            if (StageIn("Html") && CurrentHtmlOverlay != null)
                            {
                                var o = CurrentHtmlOverlay;
                                ProgramCompositor.BlendPreparedRegionBgra(bgraPtr, o.StartX, o.StartY, o.Width, o.Height, o.Y, o.U, o.V, o.A, HtmlOverlayOpacityPercent);
                            }
                            break;
                        case "FillKey":
                            if (StageIn("FillKey")) BlendFillKeyDskBgra(bgraPtr, fadeOverride: 1.0);
                            break;
                        case "Logo":
                            if (StageIn("Logo"))
                            {
                                var ov = GetActiveLogoOverlay();
                                if (ov != null && ov.Width > 0 && ov.Height > 0)
                                {
                                    int sx = (int)Math.Round((1920 - ov.Width) * (Math.Clamp(LogoXPercent, 0.0, 100.0) / 100.0));
                                    int sy = (int)Math.Round((1080 - ov.Height) * (Math.Clamp(LogoYPercent, 0.0, 100.0) / 100.0));
                                    ProgramCompositor.BlendPreparedRegionBgra(bgraPtr, sx, sy, ov.Width, ov.Height, ov.Y, ov.U, ov.V, ov.A, LogoOpacityPercent);
                                }
                            }
                            break;
                        case "LocalCg":
                            foreach (var pageId in _pvwStagedLocalCgPageIds)
                            {
                                if (IsLocalCgPageOnAir(pageId)) continue;
                                if (!_localCgLayersById.TryGetValue(pageId, out var layer)) continue;
                                var elems = layer.Elements;
                                if (elems != null && elems.Length > 0)
                                {
                                    foreach (var el in elems)
                                    {
                                        if (layer.IsMultiPage && el.StepIndex >= 0 && el.StepIndex != layer.ActiveStepIndex) continue;
                                        if (el.SlideOverlays == null || el.SlideOverlays.Length == 0) continue;
                                        var ov = el.SlideOverlays[0];
                                        if (ov != null && ov.Width > 0 && ov.Height > 0)
                                            ProgramCompositor.BlendPreparedRegionBgra(bgraPtr, el.OriginX, el.OriginY, ov.Width, ov.Height, ov.Y, ov.U, ov.V, ov.A, LocalCgOpacityPercent);
                                    }
                                }
                                else if (layer.Overlay != null && layer.Overlay.Width > 0 && layer.Overlay.Height > 0)
                                {
                                    var ov = layer.Overlay;
                                    int h = Math.Min(1080, ov.Height);
                                    ProgramCompositor.BlendPreparedRegionBgra(bgraPtr, 0, 0, ov.Width, h, ov.Y, ov.U, ov.V, ov.A, LocalCgOpacityPercent);
                                }
                            }
                            break;
                        case "Breaking":
                            if (StageIn("Breaking")) BlendBreakingNewsBgra(bgraPtr);
                            break;
                        case "Ticker":
                            if (StageIn("Ticker")) BlendTickerBgra(bgraPtr);
                            break;
                        case "Clock":
                            if (StageIn("Clock")) BlendClockOverlayBgra(bgraPtr);
                            break;
                        case "LowerThird":
                            if (StageIn("LowerThird")) BlendPositionedPillBgra(bgraPtr, _currentLowerThirdPill, LowerThirdXPercent, LowerThirdYPercent);
                            break;
                        case "Scoreboard":
                            if (StageIn("Scoreboard")) BlendPositionedPillBgra(bgraPtr, _currentScoreboardPill, ScoreboardXPercent, ScoreboardYPercent);
                            break;
                        case "Live":
                            if (StageIn("Live")) BlendPositionedPillBgra(bgraPtr, _currentLivePill, LiveXPercent, LiveYPercent);
                            break;
                        case "Location":
                            if (StageIn("Location")) BlendPositionedPillBgra(bgraPtr, _currentLocationPill, LocationXPercent, LocationYPercent);
                            break;
                        case "Qr":
                            if (StageIn("Qr") && _currentQrPill != null)
                            {
                                int qx = (int)Math.Round((1920 - _currentQrPill.Width) * (Math.Clamp(QrXPercent, 0.0, 100.0) / 100.0));
                                int qy = (int)Math.Round((1080 - _currentQrPill.Height) * (Math.Clamp(QrYPercent, 0.0, 100.0) / 100.0));
                                ProgramCompositor.BlendPreparedRegionBgra(bgraPtr, qx, qy, _currentQrPill.Width, _currentQrPill.Height, _currentQrPill.Y, _currentQrPill.U, _currentQrPill.V, _currentQrPill.A, QrOpacityPercent);
                            }
                            break;
                        case "Credits":
                            if (StageIn("Credits")) ProgramCompositor.BlendCreditsBgra(bgraPtr);
                            break;
                        case "Telestrator":
                            if (StageIn("Telestrator")) Telestrator.BlendOntoBgra1080(bgraPtr);
                            break;
                    }
                }

                // Downsample 1920x1080 -> 480x270 (4x4 stride) into WriteableBitmap
                _pvwDskBgra480 ??= new byte[480 * 270 * 4];
                fixed (byte* dst480 = _pvwDskBgra480)
                {
                    uint* s32 = (uint*)bgraPtr;
                    uint* d32 = (uint*)dst480;
                    for (int y = 0; y < 270; y++)
                    {
                        uint* sRow = s32 + (y * 4) * 1920;
                        uint* dRow = d32 + y * 480;
                        for (int x = 0; x < 480; x++)
                            dRow[x] = sRow[x * 4];
                    }
                }
            }

            if (_bmpPvwDskComposite == null)
                _bmpPvwDskComposite = new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);

            _bmpPvwDskComposite.WritePixels(new Int32Rect(0, 0, 480, 270), _pvwDskBgra480, 480 * 4, 0);
            PreviewPvwDskComposite.Source = _bmpPvwDskComposite;
            PreviewPvwDskComposite.Visibility = Visibility.Visible;
        }

        private byte[]? _draftDskBgra1080;
        private byte[]? _draftDskBgra480;
        private System.Windows.Media.Imaging.WriteableBitmap? _bmpDraftDsk480;

        // ==================== DSK LAYER ORDER / PRIORITY CONTROL ====================
        private DskLayerOrderWindow? _dskLayerOrderWindow;

        private bool IsDskLayerGroupLive(string key) => key switch
        {
            "PiP" => IsPipOverlayEnabled,
            "Visualizer" => VisualizerEngine.IsEnabled,
            "NdiCg" => IsNdiOverlayEnabled,
            "OmtCg" => IsOmtOverlayEnabled,
            "FsCg" => IsFsOverlayEnabled,
            "HtmlCg" => IsHtmlOverlayEnabled,
            "FillKey" => FillKeyDskEngine.TargetOn,
            "Logo" => IsLogoOverlayEnabled,
            "LocalCg" => IsLocalCgActiveOrAnimating(),
            "Breaking" => IsBreakingNewsEnabled,
            "Ticker" => IsTickerOverlayEnabled,
            "Clock" => IsClockOverlayEnabled,
            "LowerThird" => IsLowerThirdOverlayEnabled,
            "Scoreboard" => IsScoreboardOverlayEnabled,
            "Live" => IsLiveOverlayEnabled,
            "Location" => IsLocationOverlayEnabled,
            "Captions" => IsCaptionsOverlayEnabled,
            "Qr" => IsQrOverlayEnabled,
            "Credits" => IsCreditsOverlayEnabled,
            "Teleprompter" => TeleprompterState.ShowOnPgm,
            "Telestrator" => Telestrator.IsEnabled,
            _ => false
        };

        internal void ApplyDskLayerOrderToPgmPreview()
        {
            var order = DskLayerOrderManager.CurrentOrder;
            for (int i = 0; i < order.Length; i++)
            {
                int z = 10 + i * 10;
                UIElement? target = order[i] switch
                {
                    "PiP" => PgmPipCanvas,
                    "Visualizer" => PreviewVisualizerOverlay,
                    "NdiCg" => PreviewNdiOverlay,
                    "OmtCg" => PreviewOmtOverlay,
                    "FsCg" => PreviewFsOverlay,
                    "HtmlCg" => PreviewHtmlOverlay,
                    "FillKey" => PreviewFillKeyDskOverlay,
                    "Logo" => PgmLogoCanvas,
                    "LocalCg" => PreviewLocalCgContainer,
                    "Breaking" => PgmBreakingCanvas,
                    "Ticker" => PgmTickerCanvas,
                    "Clock" => PgmClockCanvas,
                    "LowerThird" => PgmLowerThirdCanvas,
                    "Scoreboard" => PgmScoreboardCanvas,
                    "Live" => PgmLiveCanvas,
                    "Location" => PgmLocationCanvas,
                    "Captions" => PgmCaptionsCanvas,
                    "Qr" => PgmQrCanvas,
                    "Credits" => PgmCreditsCanvas,
                    "Teleprompter" => PgmTeleprompterCanvas,
                    "Telestrator" => PreviewTelestratorOverlay,
                    _ => null
                };
                if (target != null) System.Windows.Controls.Panel.SetZIndex(target, z);
            }
        }

        private void BtnDskLayerOrder_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (_dskLayerOrderWindow != null)
            {
                _dskLayerOrderWindow.Activate();
                return;
            }
            _dskLayerOrderWindow = new DskLayerOrderWindow(
                this,
                IsDskLayerGroupLive,
                () =>
                {
                    ApplyDskLayerOrderToPgmPreview();
                    RenderPvwDskOverlayPreview();
                    SaveCurrentSettings();
                });
            _dskLayerOrderWindow.Closed += (_, __) => _dskLayerOrderWindow = null;
            _dskLayerOrderWindow.Show();
        }

        internal bool IsDskKeyOnAir(string dskKey) => dskKey switch
        {
            "Logo" => IsLogoOverlayEnabled,
            "Html" => IsHtmlOverlayEnabled,
            "Ndi" => IsNdiOverlayEnabled,
            "Omt" => IsOmtOverlayEnabled,
            "R3CG" => IsFsOverlayEnabled,
            "Ticker" => IsTickerOverlayEnabled,
            "Breaking" => IsBreakingNewsEnabled,
            "Clock" => IsClockOverlayEnabled,
            "LowerThird" => IsLowerThirdOverlayEnabled,
            "Scoreboard" => IsScoreboardOverlayEnabled,
            "Visualizer" => VisualizerEngine.IsEnabled,
            "Qr" => IsQrOverlayEnabled,
            "Live" => IsLiveOverlayEnabled,
            "Location" => IsLocationOverlayEnabled,
            "Credits" => IsCreditsOverlayEnabled,
            "FillKey" => FillKeyDskEngine.TargetOn,
            "Pip" => IsPipOverlayEnabled,
            "Telestrator" => Telestrator.IsEnabled,
            _ => false
        };

        internal void ToggleDskKeyOnAir(string dskKey)
        {
            bool next = !IsDskKeyOnAir(dskKey);
            switch (dskKey)
            {
                case "Ticker": SetTickerOverlayActiveState(next); break;
                case "Breaking": SetBreakingNewsActiveState(next); break;
                case "Clock": SetClockOverlayActiveState(next); break;
                case "LowerThird": SetLowerThirdOverlayActiveState(next); break;
                case "Scoreboard": SetScoreboardOverlayActiveState(next); break;
                case "Visualizer": SetVisualizerOverlayActiveState(next); break;
                case "Qr": SetQrOverlayActiveState(next); break;
                case "Live": SetLiveOverlayActiveState(next); break;
                case "Location": SetLocationOverlayActiveState(next); break;
                case "Credits": SetCreditsOverlayActiveState(next); break;
                case "Pip":
                    if (next && string.IsNullOrWhiteSpace(PipSource))
                    {
                        var list = BuildCompositeSourceList();
                        if (list.Count > 0) PipSource = list[0];
                    }
                    SetPipOverlayActiveState(next);
                    break;
            }
            SaveCurrentSettings();
        }

        internal unsafe System.Windows.Media.Imaging.BitmapSource? RenderSingleDskDraftOverlay480(string dskKey)
        {
            EnsureDskContentPreparedForPvw(dskKey);

            if (string.Equals(dskKey, "Visualizer", StringComparison.OrdinalIgnoreCase))
            {
                VisualizerEngine.EnsureRendered(false);
                byte[]? vis = VisualizerEngine.GetPreviewBgra480();
                if (vis == null || vis.Length < 480 * 270 * 4) return null;
                _bmpDraftDsk480 ??= new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                _bmpDraftDsk480.WritePixels(new Int32Rect(0, 0, 480, 270), vis, 480 * 4, 0);
                return _bmpDraftDsk480;
            }

            if (string.Equals(dskKey, "Pip", StringComparison.OrdinalIgnoreCase))
            {
                int pw = Math.Clamp((int)Math.Round(480.0 * Math.Clamp(PipSizePercent, 10.0, 60.0) / 100.0), 48, 288);
                int ph = Math.Clamp((int)Math.Round(pw * 9.0 / 16.0), 27, 162);
                int px = Math.Clamp((int)Math.Round((480 - pw) * Math.Clamp(PipXPercent, 0.0, 100.0) / 100.0), 0, 480 - pw);
                int py = Math.Clamp((int)Math.Round((270 - ph) * Math.Clamp(PipYPercent, 0.0, 100.0) / 100.0), 0, 270 - ph);
                var dv = new System.Windows.Media.DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    var bCol = ParseMediaColor(PipBorderColorHex, System.Windows.Media.Colors.White);
                    var pen = new System.Windows.Media.Pen(new System.Windows.Media.SolidColorBrush(bCol), Math.Max(1.0, PipBorderPx * 0.5));
                    var fill = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(160, 30, 41, 59));
                    dc.DrawRectangle(fill, pen, new Rect(px, py, pw, ph));
                    var tf = new System.Windows.Media.Typeface(new System.Windows.Media.FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
                    string lbl = string.IsNullOrWhiteSpace(PipSource) ? "PiP" : $"PiP: {PipSource}";
                    var ft = new System.Windows.Media.FormattedText(lbl, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 11, System.Windows.Media.Brushes.White, 1.0) { MaxTextWidth = Math.Max(20, pw - 8) };
                    dc.DrawText(ft, new System.Windows.Point(px + 4, py + (ph - ft.Height) * 0.5));
                }
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                rtb.Render(dv);
                rtb.Freeze();
                return rtb;
            }

            const int fullBytes = 1920 * 1080 * 4;
            _draftDskBgra1080 ??= new byte[fullBytes];
            Array.Clear(_draftDskBgra1080, 0, fullBytes);

            fixed (byte* bgraPtr = _draftDskBgra1080)
            {
                switch (dskKey)
                {
                    case "Breaking": BlendBreakingNewsBgra(bgraPtr); break;
                    case "Ticker": BlendTickerBgra(bgraPtr); break;
                    case "Clock": BlendClockOverlayBgra(bgraPtr); break;
                    case "LowerThird": BlendPositionedPillBgra(bgraPtr, _currentLowerThirdPill, LowerThirdXPercent, LowerThirdYPercent); break;
                    case "Scoreboard": BlendPositionedPillBgra(bgraPtr, _currentScoreboardPill, ScoreboardXPercent, ScoreboardYPercent); break;
                    case "Live": BlendPositionedPillBgra(bgraPtr, _currentLivePill, LiveXPercent, LiveYPercent); break;
                    case "Location": BlendPositionedPillBgra(bgraPtr, _currentLocationPill, LocationXPercent, LocationYPercent); break;
                    case "Qr":
                        if (_currentQrPill != null)
                        {
                            int qx = (int)Math.Round((1920 - _currentQrPill.Width) * (Math.Clamp(QrXPercent, 0.0, 100.0) / 100.0));
                            int qy = (int)Math.Round((1080 - _currentQrPill.Height) * (Math.Clamp(QrYPercent, 0.0, 100.0) / 100.0));
                            ProgramCompositor.BlendPreparedRegionBgra(bgraPtr, qx, qy, _currentQrPill.Width, _currentQrPill.Height, _currentQrPill.Y, _currentQrPill.U, _currentQrPill.V, _currentQrPill.A, QrOpacityPercent);
                        }
                        break;
                    case "Credits": ProgramCompositor.BlendCreditsBgra(bgraPtr); break;
                }

                _draftDskBgra480 ??= new byte[480 * 270 * 4];
                fixed (byte* dst480 = _draftDskBgra480)
                {
                    uint* s32 = (uint*)bgraPtr;
                    uint* d32 = (uint*)dst480;
                    for (int y = 0; y < 270; y++)
                    {
                        uint* sRow = s32 + (y * 4) * 1920;
                        uint* dRow = d32 + y * 480;
                        for (int x = 0; x < 480; x++)
                            dRow[x] = sRow[x * 4];
                    }
                }
            }

            _bmpDraftDsk480 ??= new System.Windows.Media.Imaging.WriteableBitmap(480, 270, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            _bmpDraftDsk480.WritePixels(new Int32Rect(0, 0, 480, 270), _draftDskBgra480, 480 * 4, 0);
            return _bmpDraftDsk480;
        }
    }
}
