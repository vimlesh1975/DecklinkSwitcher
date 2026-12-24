using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace DecklinkSwitcher
{
    /// <summary>
    /// Built-in Slide Deck source supporting multi-page PDF files (via Windows.Data.Pdf)
    /// and image folders / image lists, outputting 1920x1080 UYVY + 480x270 BGRA preview frames
    /// with background pre-rendering, auto-advance, and Web Remote clicker support.
    /// </summary>
    public sealed class SlideDeckSource : IDisposable
    {
        public event Action<byte[]>? OnUyvy1080Frame;
        public event Action<byte[]>? OnPreviewBufferUpdated;
        public event Action? OnDeckChanged;

        public string SourcePath { get; private set; } = "";
        public string DeckTitle { get; private set; } = "No Deck Loaded";
        public bool IsPdf { get; private set; }
        public int SlideCount { get; private set; }
        public int CurrentIndex { get; private set; }
        public bool HasSlides => SlideCount > 0;
        public bool IsLoading { get; private set; }
        public string LoadingStatus { get; private set; } = "";
        public string LastError { get; private set; } = "";

        public bool FillMode { get; private set; }
        public bool Loop { get; private set; } = true;
        public bool AutoAdvance { get; private set; }
        public int AutoAdvanceSeconds { get; private set; } = 10;
        public string BackgroundHex { get; private set; } = "#000000";

        private readonly object _deckLock = new();
        private PdfDocument? _pdfDoc;
        private List<string> _imageFiles = new();

        private sealed class RenderedSlide
        {
            public byte[] Uyvy1080 { get; init; } = Array.Empty<byte>();
            public byte[] Bgra480 { get; init; } = Array.Empty<byte>();
            public byte[] Jpeg480 { get; init; } = Array.Empty<byte>();
        }

        private readonly Dictionary<int, RenderedSlide> _renderCache = new();
        private readonly LinkedList<int> _cacheOrder = new();
        private const int MaxCachedSlides = 8;

        private readonly Dictionary<int, byte[]> _thumbCache = new();
        private CancellationTokenSource? _loadCts;
        private System.Threading.Timer? _autoTimer;
        private int _deckVersion;
        private volatile bool _disposed;

        private static readonly HashSet<string> SupportedImageExts = new(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff"
        };

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        private static extern int StrCmpLogicalW(string psz1, string psz2);

        public void ConfigureOptions(bool fillMode, bool loop, bool autoAdvance, int intervalSeconds, string backgroundHex)
        {
            bool visualChanged = FillMode != fillMode || !string.Equals(BackgroundHex, backgroundHex, StringComparison.OrdinalIgnoreCase);
            FillMode = fillMode;
            Loop = loop;
            AutoAdvance = autoAdvance;
            AutoAdvanceSeconds = Math.Clamp(intervalSeconds, 2, 600);
            BackgroundHex = string.IsNullOrWhiteSpace(backgroundHex) ? "#000000" : backgroundHex;

            UpdateAutoAdvanceTimer();

            if (visualChanged && HasSlides)
            {
                lock (_deckLock)
                {
                    _renderCache.Clear();
                    _cacheOrder.Clear();
                    _thumbCache.Clear();
                }
                _ = RenderAndPublishAsync(CurrentIndex);
            }
            else
            {
                OnDeckChanged?.Invoke();
            }
        }

        public void SetAutoAdvance(bool enabled, int? intervalSeconds = null)
        {
            AutoAdvance = enabled;
            if (intervalSeconds.HasValue)
                AutoAdvanceSeconds = Math.Clamp(intervalSeconds.Value, 2, 600);
            UpdateAutoAdvanceTimer();
            OnDeckChanged?.Invoke();
        }

        private void UpdateAutoAdvanceTimer()
        {
            try { _autoTimer?.Dispose(); } catch { }
            _autoTimer = null;

            if (_disposed || !AutoAdvance || SlideCount <= 1) return;
            int ms = Math.Clamp(AutoAdvanceSeconds, 2, 600) * 1000;
            _autoTimer = new System.Threading.Timer(_ =>
            {
                if (_disposed || !AutoAdvance || SlideCount <= 1) return;
                if (!Loop && CurrentIndex >= SlideCount - 1)
                {
                    AutoAdvance = false;
                    UpdateAutoAdvanceTimer();
                    OnDeckChanged?.Invoke();
                    return;
                }
                NextSlide();
            }, null, ms, ms);
        }

        private static readonly HashSet<string> SupportedPptExts = new(StringComparer.OrdinalIgnoreCase)
        {
            ".pptx", ".ppt", ".ppsx", ".pps", ".odp"
        };

        public async Task<bool> LoadPathAsync(string path, int initialIndex = 0)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;

            if (Directory.Exists(path))
                return await LoadFolderAsync(path, initialIndex).ConfigureAwait(false);

            if (File.Exists(path))
            {
                string ext = Path.GetExtension(path);
                if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase))
                    return await LoadPdfAsync(path, initialIndex).ConfigureAwait(false);

                if (SupportedPptExts.Contains(ext))
                    return await LoadPowerPointAsync(path, initialIndex).ConfigureAwait(false);

                if (SupportedImageExts.Contains(ext))
                    return await LoadImagesAsync(new[] { path }, 0, Path.GetFileName(path), path).ConfigureAwait(false);
            }

            return false;
        }

        public async Task<bool> LoadPowerPointAsync(string pptPath, int initialIndex = 0)
        {
            if (string.IsNullOrWhiteSpace(pptPath) || !File.Exists(pptPath)) return false;

            CancellationToken ct = ResetLoadState();
            LastError = "";
            LoadingStatus = "Opening PowerPoint...";
            IsLoading = true;
            OnDeckChanged?.Invoke();

            try
            {
                // 1. Primary: Export each slide directly to 1920x1080 PNG via PowerPoint COM (works on Office 2007 through 365)
                var pngSlides = await ConvertPresentationToPngsAsync(pptPath, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested || _disposed) return false;
                if (pngSlides != null && pngSlides.Count > 0)
                    return await LoadImagesAsync(pngSlides, initialIndex, Path.GetFileName(pptPath), pptPath).ConfigureAwait(false);

                // 2. Fallback: LibreOffice headless -> PDF
                string? pdfPath = await ConvertPresentationViaLibreOfficePdfAsync(pptPath, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested || _disposed) return false;
                if (!string.IsNullOrWhiteSpace(pdfPath) && File.Exists(pdfPath))
                    return await LoadPdfAsync(pdfPath, initialIndex, Path.GetFileName(pptPath), pptPath).ConfigureAwait(false);

                IsLoading = false;
                if (string.IsNullOrWhiteSpace(LastError))
                    LastError = "Could not convert PowerPoint file. Install Microsoft PowerPoint or LibreOffice, or export as PDF.";
                OnDeckChanged?.Invoke();
                return false;
            }
            catch (Exception ex)
            {
                LastError = $"PowerPoint load failed: {ex.Message}";
                IsLoading = false;
                OnDeckChanged?.Invoke();
                return false;
            }
        }

        private async Task<List<string>?> ConvertPresentationToPngsAsync(string pptPath, CancellationToken ct)
        {
            string fullPath = Path.GetFullPath(pptPath);
            var fi = new FileInfo(fullPath);
            string cacheRoot = Path.Combine(Path.GetTempPath(), "DecklinkSwitcher_SlideCache");
            Directory.CreateDirectory(cacheRoot);

            string hashInput = $"{fullPath}|{fi.LastWriteTimeUtc.Ticks}|{fi.Length}";
            string hashHex = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(hashInput)))[..16];
            string slideDir = Path.Combine(cacheRoot, $"ppt3k_{hashHex}");

            if (Directory.Exists(slideDir))
            {
                var cached = Directory.EnumerateFiles(slideDir, "slide_*.png").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
                if (cached.Count > 0) return cached;
            }

            string? comErr = null;
            List<string>? exported = await Task.Run(() =>
            {
                List<string>? result = null;
                Exception? threadEx = null;
                var sta = new Thread(() =>
                {
                    object? ppAppObj = null;
                    object? presentationsObj = null;
                    object? presObj = null;
                    object? slidesObj = null;
                    try
                    {
                        var ppType = Type.GetTypeFromProgID("PowerPoint.Application");
                        if (ppType == null) return;
                        ppAppObj = Activator.CreateInstance(ppType);
                        if (ppAppObj == null) return;

                        dynamic ppApp = ppAppObj;

                        static T RetryCom<T>(Func<T> action, CancellationToken token)
                        {
                            for (int attempt = 0; attempt < 40; attempt++)
                            {
                                token.ThrowIfCancellationRequested();
                                try
                                {
                                    return action();
                                }
                                catch (COMException cex) when (cex.HResult == unchecked((int)0x80010001) || cex.HResult == unchecked((int)0x8001010A))
                                {
                                    Thread.Sleep(200);
                                }
                                catch (System.Reflection.TargetInvocationException tie) when (tie.InnerException is COMException cex &&
                                    (cex.HResult == unchecked((int)0x80010001) || cex.HResult == unchecked((int)0x8001010A)))
                                {
                                    Thread.Sleep(200);
                                }
                            }
                            return action();
                        }

                        // Suppress Office alert popups (ppAlertsNone = 1)
                        try { RetryCom(() => { ppApp.DisplayAlerts = 1; return 0; }, ct); } catch { }

                        presentationsObj = RetryCom(() => (object)ppApp.Presentations, ct);
                        dynamic presentations = presentationsObj;
                        int existingPresCount = 0;
                        try { existingPresCount = RetryCom(() => (int)presentations.Count, ct); } catch { }

                        // Open(FileName, ReadOnly=msoTrue(-1), Untitled=msoFalse(0), WithWindow=msoFalse(0))
                        presObj = RetryCom(() => (object)presentations.Open(fullPath, -1, 0, 0), ct);
                        dynamic pres = presObj;
                        slidesObj = RetryCom(() => (object)pres.Slides, ct);
                        dynamic slides = slidesObj;
                        int count = RetryCom(() => (int)slides.Count, ct);
                        if (count <= 0) return;

                        // PowerPoint 2007 (v12) crops exports wider than 3072px; clamp to 3072x1728 on v12 or older for full-slide supersampling
                        int exportW = 3072, exportH = 1728;
                        try
                        {
                            string verStr = RetryCom(() => (string)ppApp.Version, ct);
                            if (double.TryParse(verStr, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double ver) && ver >= 14.0)
                            {
                                exportW = 3840;
                                exportH = 2160;
                            }
                        }
                        catch { }

                        string tmpDir = Path.Combine(cacheRoot, $"ppt3k_{hashHex}_tmp");
                        if (Directory.Exists(tmpDir)) try { Directory.Delete(tmpDir, true); } catch { }
                        Directory.CreateDirectory(tmpDir);

                        var list = new List<string>(count);
                        for (int i = 1; i <= count; i++)
                        {
                            if (ct.IsCancellationRequested) break;
                            int slideIndex = i;
                            LoadingStatus = $"Converting PowerPoint ({slideIndex} / {count})...";
                            if (slideIndex == 1 || slideIndex % 3 == 0 || slideIndex == count)
                                OnDeckChanged?.Invoke();
                            object? slideObj = null;
                            try
                            {
                                slideObj = RetryCom(() => (object)slides[slideIndex], ct);
                                string outPng = Path.Combine(tmpDir, $"slide_{slideIndex:D4}.png");
                                RetryCom(() => { ((dynamic)slideObj).Export(outPng, "PNG", exportW, exportH); return 0; }, ct);
                                if (File.Exists(outPng))
                                    list.Add(outPng);
                            }
                            finally
                            {
                                try { if (slideObj != null) Marshal.FinalReleaseComObject(slideObj); } catch { }
                            }
                        }

                        if (list.Count > 0 && !ct.IsCancellationRequested)
                        {
                            if (Directory.Exists(slideDir)) try { Directory.Delete(slideDir, true); } catch { }
                            Directory.Move(tmpDir, slideDir);
                            result = Directory.EnumerateFiles(slideDir, "slide_*.png").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
                        }

                        // Close presentation and only quit PowerPoint if user didn't already have another deck open
                        try { RetryCom(() => { pres.Close(); return 0; }, CancellationToken.None); } catch { }
                        presObj = null;
                        if (existingPresCount == 0)
                        {
                            try { RetryCom(() => { ppApp.Quit(); return 0; }, CancellationToken.None); } catch { }
                        }
                    }
                    catch (Exception ex)
                    {
                        threadEx = ex;
                    }
                    finally
                    {
                        try { if (presObj != null) ((dynamic)presObj).Close(); } catch { }
                        try { if (slidesObj != null) Marshal.FinalReleaseComObject(slidesObj); } catch { }
                        try { if (presObj != null) Marshal.FinalReleaseComObject(presObj); } catch { }
                        try { if (presentationsObj != null) Marshal.FinalReleaseComObject(presentationsObj); } catch { }
                        try { if (ppAppObj != null) Marshal.FinalReleaseComObject(ppAppObj); } catch { }
                    }
                });
                sta.SetApartmentState(ApartmentState.STA);
                sta.IsBackground = true;
                sta.Start();
                while (!sta.Join(250))
                {
                    if (ct.IsCancellationRequested) break;
                }
                if (threadEx != null) comErr = threadEx.Message;
                return result;
            }, ct).ConfigureAwait(false);

            if (exported != null && exported.Count > 0)
                return exported;

            if (!string.IsNullOrWhiteSpace(comErr))
                LastError = $"PowerPoint export failed: {comErr}";
            return null;
        }

        private async Task<string?> ConvertPresentationViaLibreOfficePdfAsync(string pptPath, CancellationToken ct)
        {
            string? soffice = FindLibreOfficeExe();
            if (string.IsNullOrWhiteSpace(soffice)) return null;

            string fullPath = Path.GetFullPath(pptPath);
            var fi = new FileInfo(fullPath);
            string cacheDir = Path.Combine(Path.GetTempPath(), "DecklinkSwitcher_SlideCache");
            Directory.CreateDirectory(cacheDir);
            string hashInput = $"{fullPath}|{fi.LastWriteTimeUtc.Ticks}|{fi.Length}";
            string hashHex = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(hashInput)))[..16];
            string cachedPdf = Path.Combine(cacheDir, $"{hashHex}.pdf");

            if (File.Exists(cachedPdf) && new FileInfo(cachedPdf).Length > 100)
                return cachedPdf;

            string tmpOutDir = Path.Combine(cacheDir, $"lo_{hashHex}");
            Directory.CreateDirectory(tmpOutDir);
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = soffice,
                    Arguments = $"--headless --norestore --convert-to pdf --outdir \"{tmpOutDir}\" \"{fullPath}\"",
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                using var proc = System.Diagnostics.Process.Start(psi);
                if (proc != null)
                {
                    using var reg = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(); } catch { } });
                    await proc.WaitForExitAsync(ct).ConfigureAwait(false);
                }
                string expected = Path.Combine(tmpOutDir, Path.GetFileNameWithoutExtension(fullPath) + ".pdf");
                if (File.Exists(expected))
                {
                    File.Copy(expected, cachedPdf, true);
                    try { Directory.Delete(tmpOutDir, true); } catch { }
                    return cachedPdf;
                }
            }
            catch { }
            return null;
        }

        private static string? FindLibreOfficeExe()
        {
            string[] candidates =
            {
                @"C:\Program Files\LibreOffice\program\soffice.exe",
                @"C:\Program Files (x86)\LibreOffice\program\soffice.exe"
            };
            foreach (string c in candidates)
                if (File.Exists(c)) return c;
            return null;
        }

        public async Task<bool> LoadPdfAsync(string pdfPath, int initialIndex = 0, string? displayTitle = null, string? originalSourcePath = null)
        {
            if (string.IsNullOrWhiteSpace(pdfPath) || !File.Exists(pdfPath)) return false;

            CancellationToken ct = ResetLoadState();
            LastError = "";
            LoadingStatus = "Loading PDF...";
            IsLoading = true;
            OnDeckChanged?.Invoke();

            try
            {
                StorageFile file = await StorageFile.GetFileFromPathAsync(pdfPath);
                PdfDocument doc = await PdfDocument.LoadFromFileAsync(file);
                if (ct.IsCancellationRequested || _disposed) return false;

                int count = (int)doc.PageCount;
                lock (_deckLock)
                {
                    _pdfDoc = doc;
                    _imageFiles.Clear();
                    _renderCache.Clear();
                    _cacheOrder.Clear();
                    _thumbCache.Clear();
                    IsPdf = true;
                    SourcePath = string.IsNullOrWhiteSpace(originalSourcePath) ? pdfPath : originalSourcePath;
                    DeckTitle = string.IsNullOrWhiteSpace(displayTitle) ? Path.GetFileName(pdfPath) : displayTitle;
                    SlideCount = count;
                    CurrentIndex = count > 0 ? Math.Clamp(initialIndex, 0, count - 1) : 0;
                }

                IsLoading = false;
                UpdateAutoAdvanceTimer();

                if (count > 0)
                    await RenderAndPublishAsync(CurrentIndex).ConfigureAwait(false);
                else
                    OnDeckChanged?.Invoke();

                return count > 0;
            }
            catch
            {
                IsLoading = false;
                OnDeckChanged?.Invoke();
                return false;
            }
        }

        public async Task<bool> LoadFolderAsync(string folderPath, int initialIndex = 0)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath)) return false;

            var files = Directory.EnumerateFiles(folderPath)
                .Where(f => SupportedImageExts.Contains(Path.GetExtension(f)))
                .ToList();
            files.Sort((a, b) => StrCmpLogicalW(Path.GetFileName(a), Path.GetFileName(b)));

            if (files.Count == 0) return false;
            string title = new DirectoryInfo(folderPath).Name;
            return await LoadImagesAsync(files, initialIndex, title, folderPath).ConfigureAwait(false);
        }

        public async Task<bool> LoadImagesAsync(IReadOnlyList<string> imagePaths, int initialIndex = 0, string? title = null, string? sourcePath = null)
        {
            if (imagePaths == null || imagePaths.Count == 0) return false;
            var valid = imagePaths.Where(File.Exists).ToList();
            if (valid.Count == 0) return false;

            ResetLoadState();
            IsLoading = true;
            OnDeckChanged?.Invoke();

            lock (_deckLock)
            {
                _pdfDoc = null;
                _imageFiles = valid;
                _renderCache.Clear();
                _cacheOrder.Clear();
                _thumbCache.Clear();
                IsPdf = false;
                SourcePath = sourcePath ?? (valid.Count == 1 ? valid[0] : (Path.GetDirectoryName(valid[0]) ?? ""));
                DeckTitle = !string.IsNullOrWhiteSpace(title)
                    ? title
                    : (valid.Count == 1 ? Path.GetFileName(valid[0]) : $"{valid.Count} Slides");
                SlideCount = valid.Count;
                CurrentIndex = Math.Clamp(initialIndex, 0, valid.Count - 1);
            }

            IsLoading = false;
            UpdateAutoAdvanceTimer();
            await RenderAndPublishAsync(CurrentIndex).ConfigureAwait(false);
            return true;
        }

        private CancellationToken ResetLoadState()
        {
            Interlocked.Increment(ref _deckVersion);
            try { _loadCts?.Cancel(); } catch { }
            try { _loadCts?.Dispose(); } catch { }
            _loadCts = new CancellationTokenSource();
            return _loadCts.Token;
        }

        public void NextSlide()
        {
            if (!HasSlides) return;
            int next = CurrentIndex + 1;
            if (next >= SlideCount)
            {
                if (!Loop) return;
                next = 0;
            }
            GoToSlide(next);
        }

        public void PrevSlide()
        {
            if (!HasSlides) return;
            int prev = CurrentIndex - 1;
            if (prev < 0)
            {
                if (!Loop) return;
                prev = SlideCount - 1;
            }
            GoToSlide(prev);
        }

        public void FirstSlide()
        {
            if (HasSlides) GoToSlide(0);
        }

        public void LastSlide()
        {
            if (HasSlides) GoToSlide(SlideCount - 1);
        }

        public void GoToSlide(int index)
        {
            if (!HasSlides) return;
            int clamped = Math.Clamp(index, 0, SlideCount - 1);
            CurrentIndex = clamped;
            if (AutoAdvance) UpdateAutoAdvanceTimer();
            _ = RenderAndPublishAsync(clamped);
        }

        public string GetSlideLabel(int index)
        {
            lock (_deckLock)
            {
                if (index < 0 || index >= SlideCount) return "";
                if (IsPdf) return $"Page {index + 1}";
                if (index < _imageFiles.Count) return Path.GetFileNameWithoutExtension(_imageFiles[index]);
                return $"Slide {index + 1}";
            }
        }

        public async Task<byte[]?> GetSlideJpegAsync(int index, bool thumbnailOnly = false)
        {
            if (!HasSlides || index < 0 || index >= SlideCount) return null;

            if (thumbnailOnly)
            {
                lock (_deckLock)
                {
                    if (_thumbCache.TryGetValue(index, out var cachedThumb))
                        return cachedThumb;
                }
                var thumb = await RenderThumbnailJpegAsync(index).ConfigureAwait(false);
                if (thumb != null)
                {
                    lock (_deckLock)
                    {
                        _thumbCache[index] = thumb;
                    }
                }
                return thumb;
            }

            var rendered = await GetOrRenderSlideAsync(index, _deckVersion).ConfigureAwait(false);
            return rendered?.Jpeg480;
        }

        private async Task RenderAndPublishAsync(int index)
        {
            int version = _deckVersion;
            var rendered = await GetOrRenderSlideAsync(index, version).ConfigureAwait(false);
            if (rendered == null || _disposed || version != _deckVersion) return;

            if (CurrentIndex == index)
            {
                OnUyvy1080Frame?.Invoke(rendered.Uyvy1080);
                OnPreviewBufferUpdated?.Invoke(rendered.Bgra480);
                OnDeckChanged?.Invoke();
            }

            // Pre-render adjacent slides in the background for zero-lag Next/Prev
            int nextIdx = index + 1 < SlideCount ? index + 1 : (Loop && SlideCount > 1 ? 0 : -1);
            int prevIdx = index - 1 >= 0 ? index - 1 : (Loop && SlideCount > 1 ? SlideCount - 1 : -1);
            _ = Task.Run(async () =>
            {
                if (nextIdx >= 0 && version == _deckVersion && !_disposed)
                    await GetOrRenderSlideAsync(nextIdx, version).ConfigureAwait(false);
                if (prevIdx >= 0 && prevIdx != nextIdx && version == _deckVersion && !_disposed)
                    await GetOrRenderSlideAsync(prevIdx, version).ConfigureAwait(false);
            });
        }

        private async Task<RenderedSlide?> GetOrRenderSlideAsync(int index, int version)
        {
            lock (_deckLock)
            {
                if (_renderCache.TryGetValue(index, out var cached))
                    return cached;
            }

            using Bitmap? raw = await RenderSourceBitmapAsync(index, 1920, 1080).ConfigureAwait(false);
            if (raw == null || _disposed || version != _deckVersion) return null;

            using var canvas1080 = ComposeTo1920x1080(raw);
            byte[] uyvy = ConvertBitmap1080ToUyvy(canvas1080);
            byte[] bgra480 = DownscaleToBgra480(canvas1080, out byte[] jpeg480);

            var slide = new RenderedSlide
            {
                Uyvy1080 = uyvy,
                Bgra480 = bgra480,
                Jpeg480 = jpeg480
            };

            lock (_deckLock)
            {
                if (version != _deckVersion) return null;
                if (!_renderCache.ContainsKey(index))
                {
                    _renderCache[index] = slide;
                    _cacheOrder.AddLast(index);
                    while (_cacheOrder.Count > MaxCachedSlides)
                    {
                        int evict = _cacheOrder.First!.Value;
                        _cacheOrder.RemoveFirst();
                        if (evict != CurrentIndex)
                            _renderCache.Remove(evict);
                    }
                }
            }

            return slide;
        }

        private async Task<byte[]?> RenderThumbnailJpegAsync(int index)
        {
            using Bitmap? raw = await RenderSourceBitmapAsync(index, 320, 180).ConfigureAwait(false);
            if (raw == null || _disposed) return null;

            using var thumb = new Bitmap(240, 135, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(thumb))
            {
                g.Clear(ParseBgColor());
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                DrawFitted(g, raw, 240, 135, FillMode);
            }
            return EncodeJpeg(thumb, 72L);
        }

        private async Task<Bitmap?> RenderSourceBitmapAsync(int index, uint maxW, uint maxH)
        {
            PdfDocument? pdf;
            string? imgFile = null;
            lock (_deckLock)
            {
                if (index < 0 || index >= SlideCount) return null;
                pdf = _pdfDoc;
                if (!IsPdf && index < _imageFiles.Count)
                    imgFile = _imageFiles[index];
            }

            try
            {
                if (pdf != null)
                {
                    using PdfPage page = pdf.GetPage((uint)index);
                    var pageSize = page.Size;
                    double scale = Math.Min(maxW / Math.Max(1.0, pageSize.Width), maxH / Math.Max(1.0, pageSize.Height));
                    if (FillMode)
                        scale = Math.Max(maxW / Math.Max(1.0, pageSize.Width), maxH / Math.Max(1.0, pageSize.Height));

                    uint dstW = (uint)Math.Max(16, Math.Round(pageSize.Width * scale));
                    uint dstH = (uint)Math.Max(16, Math.Round(pageSize.Height * scale));

                    using var ras = new InMemoryRandomAccessStream();
                    var opts = new PdfPageRenderOptions
                    {
                        DestinationWidth = dstW,
                        DestinationHeight = dstH,
                        BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255)
                    };
                    await page.RenderToStreamAsync(ras, opts);
                    ras.Seek(0);
                    using var netStream = ras.AsStreamForRead();
                    using var temp = new Bitmap(netStream);
                    return new Bitmap(temp);
                }

                if (!string.IsNullOrEmpty(imgFile) && File.Exists(imgFile))
                {
                    byte[] bytes = await File.ReadAllBytesAsync(imgFile).ConfigureAwait(false);
                    using var ms = new MemoryStream(bytes);
                    using var temp = new Bitmap(ms);
                    return new Bitmap(temp);
                }
            }
            catch { }

            return null;
        }

        private System.Drawing.Color ParseBgColor()
        {
            try
            {
                return ColorTranslator.FromHtml(BackgroundHex);
            }
            catch
            {
                return System.Drawing.Color.Black;
            }
        }

        private Bitmap ComposeTo1920x1080(Bitmap raw)
        {
            var canvas = new Bitmap(1920, 1080, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(canvas);
            g.Clear(ParseBgColor());
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            DrawFitted(g, raw, 1920, 1080, FillMode);
            return canvas;
        }

        private static void DrawFitted(Graphics g, Bitmap src, int dstW, int dstH, bool fillMode)
        {
            float srcAspect = (float)src.Width / Math.Max(1, src.Height);
            float dstAspect = (float)dstW / dstH;
            int w, h, x, y;

            if (fillMode)
            {
                if (srcAspect > dstAspect)
                {
                    h = dstH;
                    w = (int)Math.Round(dstH * srcAspect);
                    x = (dstW - w) / 2;
                    y = 0;
                }
                else
                {
                    w = dstW;
                    h = (int)Math.Round(dstW / srcAspect);
                    x = 0;
                    y = (dstH - h) / 2;
                }
            }
            else
            {
                if (srcAspect > dstAspect)
                {
                    w = dstW;
                    h = (int)Math.Round(dstW / srcAspect);
                    x = 0;
                    y = (dstH - h) / 2;
                }
                else
                {
                    h = dstH;
                    w = (int)Math.Round(dstH * srcAspect);
                    x = (dstW - w) / 2;
                    y = 0;
                }
            }

            g.DrawImage(src, new Rectangle(x, y, w, h), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel);
        }

        private static unsafe byte[] ConvertBitmap1080ToUyvy(Bitmap bmp)
        {
            byte[] uyvy = new byte[1920 * 1080 * 2];
            var rect = new Rectangle(0, 0, 1920, 1080);
            var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                byte* basePtr = (byte*)data.Scan0;
                int stride = data.Stride;
                fixed (byte* dstBase = uyvy)
                {
                    byte* dPtr = dstBase;
                    Parallel.For(0, 1080, y =>
                    {
                        byte* row = basePtr + y * stride;
                        byte* d = dPtr + y * 1920 * 2;
                        for (int x = 0; x < 1920; x += 2)
                        {
                            int b0 = row[0], g0 = row[1], r0 = row[2];
                            int b1 = row[4], g1 = row[5], r1 = row[6];
                            row += 8;

                            // BT.709 limited-range studio YCbCr
                            int y0 = ((47 * r0 + 157 * g0 + 16 * b0 + 128) >> 8) + 16;
                            int y1 = ((47 * r1 + 157 * g1 + 16 * b1 + 128) >> 8) + 16;
                            int rAvg = (r0 + r1) >> 1;
                            int gAvg = (g0 + g1) >> 1;
                            int bAvg = (b0 + b1) >> 1;
                            int u = ((-26 * rAvg - 87 * gAvg + 112 * bAvg + 128) >> 8) + 128;
                            int v = ((112 * rAvg - 102 * gAvg - 10 * bAvg + 128) >> 8) + 128;

                            d[0] = (byte)(u < 16 ? 16 : (u > 240 ? 240 : u));
                            d[1] = (byte)(y0 < 16 ? 16 : (y0 > 235 ? 235 : y0));
                            d[2] = (byte)(v < 16 ? 16 : (v > 240 ? 240 : v));
                            d[3] = (byte)(y1 < 16 ? 16 : (y1 > 235 ? 235 : y1));
                            d += 4;
                        }
                    });
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            return uyvy;
        }

        private static byte[] DownscaleToBgra480(Bitmap bmp1080, out byte[] jpeg480)
        {
            using var prev = new Bitmap(480, 270, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(prev))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.DrawImage(bmp1080, 0, 0, 480, 270);
            }

            byte[] bgra = new byte[480 * 270 * 4];
            var rect = new Rectangle(0, 0, 480, 270);
            var data = prev.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                Marshal.Copy(data.Scan0, bgra, 0, bgra.Length);
            }
            finally
            {
                prev.UnlockBits(data);
            }

            jpeg480 = EncodeJpeg(prev, 78L);
            return bgra;
        }

        private static byte[] EncodeJpeg(Bitmap bmp, long quality)
        {
            using var ms = new MemoryStream();
            var encoder = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
            if (encoder != null)
            {
                using var ep = new EncoderParameters(1);
                ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                bmp.Save(ms, encoder, ep);
            }
            else
            {
                bmp.Save(ms, ImageFormat.Jpeg);
            }
            return ms.ToArray();
        }

        public void Dispose()
        {
            _disposed = true;
            try { _autoTimer?.Dispose(); } catch { }
            _autoTimer = null;
            try { _loadCts?.Cancel(); } catch { }
            try { _loadCts?.Dispose(); } catch { }
            _loadCts = null;
            lock (_deckLock)
            {
                _pdfDoc = null;
                _imageFiles.Clear();
                _renderCache.Clear();
                _cacheOrder.Clear();
                _thumbCache.Clear();
            }
        }
    }

    /// <summary>
    /// Presenter-style Slide Deck manager window with current/next slide monitors,
    /// clickable thumbnail strip, PDF / Folder / Image pickers, and keyboard navigation.
    /// </summary>
    public sealed class SlideDeckBrowserWindow : Window
    {
        private readonly SlideDeckSource _deck;
        private readonly Action _onPersistSettings;

        private readonly TextBlock _txtDeckInfo;
        private readonly TextBlock _txtSlideCounter;
        private readonly System.Windows.Controls.Image _imgCurrent;
        private readonly System.Windows.Controls.Image _imgNext;
        private readonly TextBlock _txtNextCaption;
        private readonly WrapPanel _thumbPanel;
        private readonly CheckBox _chkFill;
        private readonly CheckBox _chkLoop;
        private readonly CheckBox _chkAuto;
        private readonly TextBox _txtInterval;

        private readonly List<Border> _thumbBorders = new();
        private string _lastThumbDeckKey = "";
        private CancellationTokenSource? _thumbCts;

        public SlideDeckBrowserWindow(string deckName, SlideDeckSource deck, Action onPersistSettings)
        {
            _deck = deck;
            _onPersistSettings = onPersistSettings;

            Title = $"📑 Slide Deck — {deckName}";
            Width = 980;
            Height = 680;
            MinWidth = 760;
            MinHeight = 520;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(15, 20, 30));
            Foreground = System.Windows.Media.Brushes.White;

            var root = new Grid { Margin = new Thickness(12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Toolbar
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.15, GridUnitType.Star) }); // Current + Next monitors
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Transport bar
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) }); // Thumbnail grid

            // 1. Top Toolbar
            var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 10), VerticalAlignment = VerticalAlignment.Center };

            Button MakeBtn(string text, byte r, byte g, byte b, RoutedEventHandler onClick, string? tip = null)
            {
                var btn = new Button
                {
                    Content = text,
                    Height = 28,
                    Padding = new Thickness(10, 0, 10, 0),
                    Margin = new Thickness(0, 0, 6, 4),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b)),
                    Foreground = System.Windows.Media.Brushes.White,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    ToolTip = tip
                };
                btn.Click += onClick;
                return btn;
            }

            toolbar.Children.Add(MakeBtn("📄 Open PDF / PPTX...", 29, 78, 216, async (_, __) => await OpenPdfAsync(), "Load a PDF or PowerPoint (.pptx / .ppt) presentation"));
            toolbar.Children.Add(MakeBtn("📁 Open Folder...", 14, 116, 144, async (_, __) => await OpenFolderAsync(), "Load all images from a folder"));
            toolbar.Children.Add(MakeBtn("🖼 Open Images...", 51, 65, 85, async (_, __) => await OpenImagesAsync(), "Select one or more slide image files"));

            _chkFill = new CheckBox
            {
                Content = "Fill Frame",
                IsChecked = _deck.FillMode,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(203, 213, 225)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 10, 4),
                FontSize = 11.5
            };
            _chkFill.Checked += (_, __) => ApplyOptions();
            _chkFill.Unchecked += (_, __) => ApplyOptions();
            toolbar.Children.Add(_chkFill);

            _chkLoop = new CheckBox
            {
                Content = "Loop",
                IsChecked = _deck.Loop,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(203, 213, 225)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 4),
                FontSize = 11.5
            };
            _chkLoop.Checked += (_, __) => ApplyOptions();
            _chkLoop.Unchecked += (_, __) => ApplyOptions();
            toolbar.Children.Add(_chkLoop);

            _chkAuto = new CheckBox
            {
                Content = "Auto-Advance (s):",
                IsChecked = _deck.AutoAdvance,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(203, 213, 225)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 4),
                FontSize = 11.5
            };
            _chkAuto.Checked += (_, __) => ApplyOptions();
            _chkAuto.Unchecked += (_, __) => ApplyOptions();
            toolbar.Children.Add(_chkAuto);

            _txtInterval = new TextBox
            {
                Text = _deck.AutoAdvanceSeconds.ToString(),
                Width = 42,
                Height = 24,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(71, 85, 105)),
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 4),
                FontSize = 11.5
            };
            _txtInterval.LostFocus += (_, __) => ApplyOptions();
            toolbar.Children.Add(_txtInterval);

            toolbar.Children.Add(MakeBtn("🎨 BG Color", 51, 65, 85, (_, __) => PickBgColor(), "Set letterbox/pillarbox background color"));

            _txtDeckInfo = new TextBlock
            {
                Text = _deck.DeckTitle,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11.5,
                Margin = new Thickness(6, 0, 0, 4)
            };
            toolbar.Children.Add(_txtDeckInfo);

            Grid.SetRow(toolbar, 0);
            root.Children.Add(toolbar);

            // 2. Presenter Monitors (Current Slide + Next Slide)
            var monitorGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            monitorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.65, GridUnitType.Star) });
            monitorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            monitorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

            var curBorder = new Border
            {
                Background = System.Windows.Media.Brushes.Black,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 130, 246)),
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(4)
            };
            var curDock = new DockPanel();
            var curHeader = new TextBlock
            {
                Text = "CURRENT SLIDE",
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(147, 197, 253)),
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(4, 0, 0, 4)
            };
            DockPanel.SetDock(curHeader, Dock.Top);
            curDock.Children.Add(curHeader);
            _imgCurrent = new System.Windows.Controls.Image { Stretch = Stretch.Uniform };
            curDock.Children.Add(_imgCurrent);
            curBorder.Child = curDock;
            Grid.SetColumn(curBorder, 0);
            monitorGrid.Children.Add(curBorder);

            var nextBorder = new Border
            {
                Background = System.Windows.Media.Brushes.Black,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(4)
            };
            var nextDock = new DockPanel();
            _txtNextCaption = new TextBlock
            {
                Text = "NEXT SLIDE",
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                FontSize = 10.5,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(4, 0, 0, 4)
            };
            DockPanel.SetDock(_txtNextCaption, Dock.Top);
            nextDock.Children.Add(_txtNextCaption);
            _imgNext = new System.Windows.Controls.Image { Stretch = Stretch.Uniform, Cursor = Cursors.Hand };
            _imgNext.MouseLeftButtonDown += (_, __) => _deck.NextSlide();
            nextDock.Children.Add(_imgNext);
            nextBorder.Child = nextDock;
            Grid.SetColumn(nextBorder, 2);
            monitorGrid.Children.Add(nextBorder);

            Grid.SetRow(monitorGrid, 1);
            root.Children.Add(monitorGrid);

            // 3. Transport Bar
            var transport = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            transport.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            transport.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            transport.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var leftBtns = new StackPanel { Orientation = Orientation.Horizontal };
            leftBtns.Children.Add(MakeBtn("⏮ First", 51, 65, 85, (_, __) => _deck.FirstSlide()));
            leftBtns.Children.Add(MakeBtn("◀ PREV SLIDE", 30, 64, 175, (_, __) => _deck.PrevSlide()));
            Grid.SetColumn(leftBtns, 0);
            transport.Children.Add(leftBtns);

            _txtSlideCounter = new TextBlock
            {
                Text = "No Slides Loaded",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = System.Windows.Media.Brushes.White
            };
            Grid.SetColumn(_txtSlideCounter, 1);
            transport.Children.Add(_txtSlideCounter);

            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal };
            rightBtns.Children.Add(MakeBtn("NEXT SLIDE ▶", 22, 163, 74, (_, __) => _deck.NextSlide()));
            rightBtns.Children.Add(MakeBtn("Last ⏭", 51, 65, 85, (_, __) => _deck.LastSlide()));
            Grid.SetColumn(rightBtns, 2);
            transport.Children.Add(rightBtns);

            Grid.SetRow(transport, 2);
            root.Children.Add(transport);

            // 4. Thumbnail Strip / Grid
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(11, 15, 24)),
                Padding = new Thickness(6)
            };
            _thumbPanel = new WrapPanel { Orientation = Orientation.Horizontal };
            scroll.Content = _thumbPanel;

            var thumbBox = new Border
            {
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(42, 52, 74)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Child = scroll
            };
            Grid.SetRow(thumbBox, 3);
            root.Children.Add(thumbBox);

            Content = root;

            PreviewKeyDown += OnWindowKeyDown;
            _deck.OnDeckChanged += Deck_OnDeckChanged;
            Closed += (_, __) =>
            {
                _deck.OnDeckChanged -= Deck_OnDeckChanged;
                try { _thumbCts?.Cancel(); } catch { }
                try { _thumbCts?.Dispose(); } catch { }
            };

            RefreshView();
        }

        private void OnWindowKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.FocusedElement is TextBox) return;
            switch (e.Key)
            {
                case Key.Right:
                case Key.Down:
                case Key.PageDown:
                case Key.Space:
                    _deck.NextSlide();
                    e.Handled = true;
                    break;
                case Key.Left:
                case Key.Up:
                case Key.PageUp:
                    _deck.PrevSlide();
                    e.Handled = true;
                    break;
                case Key.Home:
                    _deck.FirstSlide();
                    e.Handled = true;
                    break;
                case Key.End:
                    _deck.LastSlide();
                    e.Handled = true;
                    break;
            }
        }

        private void ApplyOptions()
        {
            int sec = int.TryParse(_txtInterval.Text.Trim(), out int parsed) ? Math.Clamp(parsed, 2, 600) : 10;
            _txtInterval.Text = sec.ToString();
            _deck.ConfigureOptions(
                _chkFill.IsChecked == true,
                _chkLoop.IsChecked == true,
                _chkAuto.IsChecked == true,
                sec,
                _deck.BackgroundHex);
            _onPersistSettings();
        }

        private void PickBgColor()
        {
            using var cd = new System.Windows.Forms.ColorDialog();
            try { cd.Color = ColorTranslator.FromHtml(_deck.BackgroundHex); } catch { }
            if (cd.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                string hex = $"#{cd.Color.R:X2}{cd.Color.G:X2}{cd.Color.B:X2}";
                _deck.ConfigureOptions(_deck.FillMode, _deck.Loop, _deck.AutoAdvance, _deck.AutoAdvanceSeconds, hex);
                _onPersistSettings();
                _lastThumbDeckKey = "";
                RefreshView();
            }
        }

        private async Task OpenPdfAsync()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select PowerPoint (.pptx/.ppt) or PDF Presentation",
                Filter = "Presentations (*.pptx;*.ppt;*.ppsx;*.pdf)|*.pptx;*.ppt;*.ppsx;*.pdf|PowerPoint (*.pptx;*.ppt;*.ppsx)|*.pptx;*.ppt;*.ppsx|PDF Files (*.pdf)|*.pdf|All Files (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) == true)
            {
                bool ok = await _deck.LoadPathAsync(dlg.FileName, 0);
                if (!ok && !string.IsNullOrWhiteSpace(_deck.LastError))
                    MessageBox.Show(this, _deck.LastError, "Slide Deck", MessageBoxButton.OK, MessageBoxImage.Warning);
                else
                    _onPersistSettings();
            }
        }

        private async Task OpenFolderAsync()
        {
            using var dlg = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Select Folder Containing Slide Images (PNG, JPG, BMP, WEBP)"
            };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                bool ok = await _deck.LoadFolderAsync(dlg.SelectedPath, 0);
                if (!ok)
                    MessageBox.Show(this, "No supported image files found in the selected folder.", "Slide Deck", MessageBoxButton.OK, MessageBoxImage.Information);
                else
                    _onPersistSettings();
            }
        }

        private async Task OpenImagesAsync()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select Slide Images",
                Multiselect = true,
                Filter = "Image Files (*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.gif|All Files (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) == true && dlg.FileNames.Length > 0)
            {
                await _deck.LoadImagesAsync(dlg.FileNames, 0);
                _onPersistSettings();
            }
        }

        private void Deck_OnDeckChanged()
        {
            Dispatcher.BeginInvoke(RefreshView);
        }

        private void RefreshView()
        {
            _txtDeckInfo.Text = _deck.IsLoading
                ? (string.IsNullOrWhiteSpace(_deck.LoadingStatus) ? "Loading deck..." : _deck.LoadingStatus)
                : $"{_deck.DeckTitle} ({_deck.SlideCount} slides)";

            _txtSlideCounter.Text = _deck.HasSlides
                ? $"Slide {_deck.CurrentIndex + 1} / {_deck.SlideCount}  —  {_deck.GetSlideLabel(_deck.CurrentIndex)}"
                : "No Slides Loaded — Open a PDF or Image Folder";

            _chkAuto.IsChecked = _deck.AutoAdvance;

            _ = UpdateMonitorImagesAsync();

            string deckKey = $"{_deck.SourcePath}|{_deck.SlideCount}|{_deck.FillMode}|{_deck.BackgroundHex}";
            if (deckKey != _lastThumbDeckKey)
            {
                _lastThumbDeckKey = deckKey;
                RebuildThumbnails();
            }
            else
            {
                HighlightActiveThumbnail();
            }
        }

        private async Task UpdateMonitorImagesAsync()
        {
            if (!_deck.HasSlides)
            {
                _imgCurrent.Source = null;
                _imgNext.Source = null;
                _txtNextCaption.Text = "NEXT SLIDE";
                return;
            }

            int cur = _deck.CurrentIndex;
            byte[]? curJpg = await _deck.GetSlideJpegAsync(cur, false);
            if (curJpg != null)
                _imgCurrent.Source = LoadBitmapImage(curJpg);

            int nextIdx = cur + 1 < _deck.SlideCount ? cur + 1 : (_deck.Loop && _deck.SlideCount > 1 ? 0 : -1);
            if (nextIdx >= 0)
            {
                _txtNextCaption.Text = $"NEXT SLIDE ({nextIdx + 1} / {_deck.SlideCount})";
                byte[]? nextJpg = await _deck.GetSlideJpegAsync(nextIdx, false);
                _imgNext.Source = nextJpg != null ? LoadBitmapImage(nextJpg) : null;
            }
            else
            {
                _txtNextCaption.Text = "END OF DECK";
                _imgNext.Source = null;
            }
        }

        private void RebuildThumbnails()
        {
            try { _thumbCts?.Cancel(); } catch { }
            try { _thumbCts?.Dispose(); } catch { }
            _thumbCts = new CancellationTokenSource();
            var ct = _thumbCts.Token;

            _thumbPanel.Children.Clear();
            _thumbBorders.Clear();

            int count = _deck.SlideCount;
            if (count == 0) return;

            var imgControls = new List<System.Windows.Controls.Image>(count);
            for (int i = 0; i < count; i++)
            {
                int slideIdx = i;
                var img = new System.Windows.Controls.Image
                {
                    Width = 144,
                    Height = 81,
                    Stretch = Stretch.Uniform
                };
                imgControls.Add(img);

                var stack = new StackPanel();
                stack.Children.Add(img);
                stack.Children.Add(new TextBlock
                {
                    Text = $"{i + 1}. {_deck.GetSlideLabel(i)}",
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(203, 213, 225)),
                    FontSize = 10,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 144,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 3, 0, 0)
                });

                var border = new Border
                {
                    Margin = new Thickness(4),
                    Padding = new Thickness(4),
                    CornerRadius = new CornerRadius(5),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 29, 44)),
                    BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(45, 58, 84)),
                    BorderThickness = new Thickness(2),
                    Cursor = Cursors.Hand,
                    Child = stack
                };
                border.MouseLeftButtonDown += (_, __) => _deck.GoToSlide(slideIdx);
                _thumbBorders.Add(border);
                _thumbPanel.Children.Add(border);
            }

            HighlightActiveThumbnail();

            _ = Task.Run(async () =>
            {
                for (int i = 0; i < count && !ct.IsCancellationRequested; i++)
                {
                    byte[]? jpg = await _deck.GetSlideJpegAsync(i, true).ConfigureAwait(false);
                    if (jpg == null || ct.IsCancellationRequested) continue;
                    int idx = i;
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (!ct.IsCancellationRequested && idx < imgControls.Count)
                            imgControls[idx].Source = LoadBitmapImage(jpg);
                    });
                }
            }, ct);
        }

        private void HighlightActiveThumbnail()
        {
            for (int i = 0; i < _thumbBorders.Count; i++)
            {
                bool active = i == _deck.CurrentIndex;
                _thumbBorders[i].BorderBrush = active
                    ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(59, 130, 246))
                    : new SolidColorBrush(System.Windows.Media.Color.FromRgb(45, 58, 84));
                _thumbBorders[i].Background = active
                    ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 58, 138))
                    : new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 29, 44));
                if (active)
                    _thumbBorders[i].BringIntoView();
            }
        }

        private static BitmapImage LoadBitmapImage(byte[] jpegBytes)
        {
            var bi = new BitmapImage();
            using var ms = new MemoryStream(jpegBytes);
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.StreamSource = ms;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
    }
}
