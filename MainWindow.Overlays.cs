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

        private void BtnToggleLogo_Click(object sender, RoutedEventArgs e)
        {
            if (CurrentLogoOverlay == null && !IsLogoOverlayEnabled)
            {
                BtnSelectLogo_Click(sender, e);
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
        {
            if (boxW <= 0 || boxH <= 0) return;
            int opacityScale = (int)Math.Round(Math.Clamp(opacityPercent, 0.0, 100.0) * 255.0 / 100.0);
            if (opacityScale <= 0) return;

            startX &= ~1;
            if (startX < 0) startX = 0;
            if (startY < 0) startY = 0;
            if (startX + boxW > 1920) startX = (1920 - boxW) & ~1;
            if (startY + boxH > 1080) startY = 1080 - boxH;

            fixed (byte* pY = yArr)
            fixed (byte* pU = uArr)
            fixed (byte* pV = vArr)
            fixed (byte* pA = aArr)
            {
                for (int ly = 0; ly < boxH; ly++)
                {
                    byte* dstRow = uyvyBuffer + ((startY + ly) * 1920 + startX) * 2;
                    int rowIdx = ly * boxW;
                    for (int lx = 0; lx + 1 < boxW; lx += 2)
                    {
                        int idx0 = rowIdx + lx;
                        int idx1 = idx0 + 1;
                        int a0 = (pA[idx0] * opacityScale + 127) / 255;
                        int a1 = (pA[idx1] * opacityScale + 127) / 255;
                        if ((a0 | a1) == 0) continue;

                        int d = lx * 2;
                        if (a0 > 0)
                        {
                            dstRow[d + 1] = (byte)((pY[idx0] * a0 + dstRow[d + 1] * (255 - a0) + 127) / 255);
                        }
                        if (a1 > 0)
                        {
                            dstRow[d + 3] = (byte)((pY[idx1] * a1 + dstRow[d + 3] * (255 - a1) + 127) / 255);
                        }

                        // Alpha-weighted chroma so transparent neighbours don't desaturate/fringe glyph edges
                        int wSum = pA[idx0] + pA[idx1];
                        int uLogo, vLogo;
                        if (wSum > 0)
                        {
                            uLogo = (pU[idx0] * pA[idx0] + pU[idx1] * pA[idx1]) / wSum;
                            vLogo = (pV[idx0] * pA[idx0] + pV[idx1] * pA[idx1]) / wSum;
                        }
                        else
                        {
                            uLogo = 128; vLogo = 128;
                        }
                        int aChroma = (a0 + a1 + 2 * Math.Max(a0, a1)) >> 2;
                        if (aChroma > 0)
                        {
                            dstRow[d + 0] = (byte)((uLogo * aChroma + dstRow[d + 0] * (255 - aChroma) + 127) / 255);
                            dstRow[d + 2] = (byte)((vLogo * aChroma + dstRow[d + 2] * (255 - aChroma) + 127) / 255);
                        }
                    }
                }
            }
        }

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

            bmp.WritePixels(new Int32Rect(0, 0, 480, 270), toDraw, 480 * 4, 0);
        }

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
        {
            uint* p32 = (uint*)dst;
            int pairs = evenPixelCount >> 1;
            for (int i = 0; i < pairs; i++)
            {
                p32[i] = uyvyPattern;
            }
        }

        private static unsafe void ApplyUyvyTransition1080(byte* pFrom, byte* uyvyBuffer, double progress, TransitionType type)
        {
            const int width = 1920;
            const int height = 1080;
            const int rowBytes = width * 2;
            int bw = WipeBorderWidth > 0 ? Math.Max(2, WipeBorderWidth & ~1) : 0;
            uint borderUyvy = (uint)(WipeBorderU | (WipeBorderY << 8) | (WipeBorderV << 16) | (WipeBorderY << 24));

            switch (type)
            {
                case TransitionType.WipeLR:
                {
                    int splitX = Math.Clamp((int)Math.Round(width * progress), 0, width) & ~1;
                    int splitBytes = splitX * 2;
                    int copyBytes = rowBytes - splitBytes;
                    int bx1 = Math.Max(0, splitX - bw / 2) & ~1;
                    int bx2 = Math.Min(width, bx1 + bw) & ~1;
                    int bPixels = bx2 - bx1;
                    Parallel.For(0, height, y =>
                    {
                        int rowBase = y * rowBytes;
                        if (copyBytes > 0)
                            Buffer.MemoryCopy(pFrom + rowBase + splitBytes, uyvyBuffer + rowBase + splitBytes, copyBytes, copyBytes);
                        if (bw > 0 && bPixels > 0)
                            FillUyvySpan(uyvyBuffer + rowBase + bx1 * 2, bPixels, borderUyvy);
                    });
                    break;
                }
                case TransitionType.WipeRL:
                {
                    int splitX = Math.Clamp((int)Math.Round(width * (1.0 - progress)), 0, width) & ~1;
                    int copyBytes = splitX * 2;
                    int bx1 = Math.Max(0, splitX - bw / 2) & ~1;
                    int bx2 = Math.Min(width, bx1 + bw) & ~1;
                    int bPixels = bx2 - bx1;
                    Parallel.For(0, height, y =>
                    {
                        int rowBase = y * rowBytes;
                        if (copyBytes > 0)
                            Buffer.MemoryCopy(pFrom + rowBase, uyvyBuffer + rowBase, copyBytes, copyBytes);
                        if (bw > 0 && bPixels > 0)
                            FillUyvySpan(uyvyBuffer + rowBase + bx1 * 2, bPixels, borderUyvy);
                    });
                    break;
                }
                case TransitionType.WipeTB:
                {
                    int splitY = Math.Clamp((int)Math.Round(height * progress), 0, height);
                    int copyBytes = (height - splitY) * rowBytes;
                    if (copyBytes > 0)
                    {
                        int offset = splitY * rowBytes;
                        Buffer.MemoryCopy(pFrom + offset, uyvyBuffer + offset, copyBytes, copyBytes);
                    }
                    if (bw > 0)
                    {
                        int by1 = Math.Max(0, splitY - bw / 2);
                        int by2 = Math.Min(height, by1 + bw);
                        for (int y = by1; y < by2; y++)
                            FillUyvySpan(uyvyBuffer + y * rowBytes, width, borderUyvy);
                    }
                    break;
                }
                case TransitionType.WipeBT:
                {
                    int splitY = Math.Clamp((int)Math.Round(height * (1.0 - progress)), 0, height);
                    int copyBytes = splitY * rowBytes;
                    if (copyBytes > 0)
                    {
                        Buffer.MemoryCopy(pFrom, uyvyBuffer, copyBytes, copyBytes);
                    }
                    if (bw > 0)
                    {
                        int by1 = Math.Max(0, splitY - bw / 2);
                        int by2 = Math.Min(height, by1 + bw);
                        for (int y = by1; y < by2; y++)
                            FillUyvySpan(uyvyBuffer + y * rowBytes, width, borderUyvy);
                    }
                    break;
                }
                case TransitionType.BoxOut:
                {
                    int halfW = Math.Clamp((int)Math.Round((width / 2.0) * progress), 0, width / 2) & ~1;
                    int halfH = Math.Clamp((int)Math.Round((height / 2.0) * progress), 0, height / 2);
                    int x1 = width / 2 - halfW;
                    int x2 = width / 2 + halfW;
                    int x1Bytes = x1 * 2;
                    int x2Bytes = x2 * 2;
                    int rightBytes = rowBytes - x2Bytes;
                    int y1 = height / 2 - halfH;
                    int y2 = height / 2 + halfH;
                    int outerX1 = Math.Max(0, x1 - bw) & ~1;
                    int outerX2 = Math.Min(width, x2 + bw) & ~1;
                    int outerY1 = Math.Max(0, y1 - bw);
                    int outerY2 = Math.Min(height, y2 + bw);
                    Parallel.For(0, height, y =>
                    {
                        int rowOffset = y * rowBytes;
                        if (y < y1 || y >= y2)
                        {
                            Buffer.MemoryCopy(pFrom + rowOffset, uyvyBuffer + rowOffset, rowBytes, rowBytes);
                            if (bw > 0 && y >= outerY1 && y < outerY2 && outerX2 > outerX1)
                            {
                                FillUyvySpan(uyvyBuffer + rowOffset + outerX1 * 2, outerX2 - outerX1, borderUyvy);
                            }
                        }
                        else
                        {
                            if (x1Bytes > 0) Buffer.MemoryCopy(pFrom + rowOffset, uyvyBuffer + rowOffset, x1Bytes, x1Bytes);
                            if (rightBytes > 0) Buffer.MemoryCopy(pFrom + rowOffset + x2Bytes, uyvyBuffer + rowOffset + x2Bytes, rightBytes, rightBytes);
                            if (bw > 0)
                            {
                                if (x1 > outerX1) FillUyvySpan(uyvyBuffer + rowOffset + outerX1 * 2, x1 - outerX1, borderUyvy);
                                if (outerX2 > x2) FillUyvySpan(uyvyBuffer + rowOffset + x2 * 2, outerX2 - x2, borderUyvy);
                            }
                        }
                    });
                    break;
                }
                case TransitionType.Stinger:
                {
                    var frames = StingerFrames1080;
                    if (frames != null && frames.Length > 0)
                    {
                        if (progress < StingerCutPoint)
                        {
                            Buffer.MemoryCopy(pFrom, uyvyBuffer, 1920 * 1080 * 2, 1920 * 1080 * 2);
                        }

                        int idx = Math.Clamp((int)(progress * frames.Length), 0, frames.Length - 1);
                        var ov = frames[idx];
                        BlendPreparedRegionUyvy(uyvyBuffer, 0, 0, ov.Width, ov.Height, ov.Y, ov.U, ov.V, ov.A, 100.0);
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
                    Parallel.For(0, height, y =>
                    {
                        byte* dst = uyvyBuffer + y * rowBytes;
                        byte* srcA = pFrom + y * rowBytes;
                        for (int i = 0; i < rowBytes; i++)
                        {
                            dst[i] = (byte)((srcA[i] * invAlpha + dst[i] * alpha) >> 8);
                        }
                    });
                    break;
                }
            }
        }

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

        public static volatile bool IsFtbActive = false;
        private static volatile bool _isFtbFading = false;
        private static long _ftbStartTicks = 0;
        private static double _ftbStartLevel = 0.0;

        public static void ToggleFtb()
        {
            double current = GetFtbLevel();
            _ftbStartLevel = current;
            _ftbStartTicks = Stopwatch.GetTimestamp();
            IsFtbActive = !IsFtbActive;
            _isFtbFading = true;
        }

        public static double GetFtbLevel()
        {
            double target = IsFtbActive ? 1.0 : 0.0;
            if (!_isFtbFading) return target;

            double elapsed = (Stopwatch.GetTimestamp() - _ftbStartTicks) / (double)Stopwatch.Frequency;
            double dur = Math.Clamp(MixDurationSeconds, 0.1, 10.0);
            double t = Math.Clamp(elapsed / dur, 0.0, 1.0);
            if (t >= 1.0)
            {
                _isFtbFading = false;
                return target;
            }
            return _ftbStartLevel + (target - _ftbStartLevel) * t;
        }

        private static unsafe void ApplyFtbUyvy(byte* uyvyBuffer)
        {
            double ftb = GetFtbLevel();
            if (ftb <= 0.001) return;

            const int width = 1920;
            const int height = 1080;
            const int rowBytes = width * 2;

            if (ftb >= 0.999)
            {
                const uint blackUyvy = 0x10801080; // Little-endian: U=0x80(128), Y0=0x10(16), V=0x80(128), Y1=0x10(16)
                Parallel.For(0, height, y =>
                {
                    FillUyvySpan(uyvyBuffer + y * rowBytes, width, blackUyvy);
                });
                return;
            }

            int keep = Math.Clamp((int)Math.Round((1.0 - ftb) * 256.0), 0, 256);
            Parallel.For(0, height, y =>
            {
                byte* row = uyvyBuffer + y * rowBytes;
                for (int x = 0; x < rowBytes; x += 4)
                {
                    row[x + 0] = (byte)(128 + (((row[x + 0] - 128) * keep) >> 8));
                    row[x + 1] = (byte)(16  + (((row[x + 1] - 16)  * keep) >> 8));
                    row[x + 2] = (byte)(128 + (((row[x + 2] - 128) * keep) >> 8));
                    row[x + 3] = (byte)(16  + (((row[x + 3] - 16)  * keep) >> 8));
                }
            });
        }

        public static unsafe void ApplyLogoOverlayUyvy(byte* uyvyBuffer)
        {
            if (uyvyBuffer == null) return;

            ApplyMixTransitionUyvy(uyvyBuffer);

            if (IsPipOverlayEnabled)
            {
                BlendPipOverlayUyvy(uyvyBuffer);
            }
            if (VisualizerEngine.IsEnabled)
            {
                VisualizerEngine.BlendOntoUyvy1080(uyvyBuffer);
            }

            if (IsNdiOverlayEnabled)
            {
                var ndiOv = CurrentNdiOverlay;
                if (ndiOv != null)
                {
                    BlendPreparedRegionUyvy(uyvyBuffer, ndiOv.StartX, ndiOv.StartY, ndiOv.Width, ndiOv.Height, ndiOv.Y, ndiOv.U, ndiOv.V, ndiOv.A, NdiOverlayOpacityPercent);
                }
            }

            if (IsHtmlOverlayEnabled)
            {
                var htmlOv = CurrentHtmlOverlay;
                if (htmlOv != null)
                {
                    BlendPreparedRegionUyvy(uyvyBuffer, htmlOv.StartX, htmlOv.StartY, htmlOv.Width, htmlOv.Height, htmlOv.Y, htmlOv.U, htmlOv.V, htmlOv.A, HtmlOverlayOpacityPercent);
                }
            }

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

            if (IsBreakingNewsEnabled)
            {
                BlendBreakingNewsUyvy(uyvyBuffer);
            }

            if (IsTickerOverlayEnabled)
            {
                BlendTickerUyvy(uyvyBuffer);
            }

            if (IsClockOverlayEnabled)
            {
                BlendClockOverlayUyvy(uyvyBuffer);
            }

            if (IsLowerThirdOverlayEnabled)
            {
                BlendPositionedPillUyvy(uyvyBuffer, _currentLowerThirdPill, LowerThirdXPercent, LowerThirdYPercent);
            }

            if (IsScoreboardOverlayEnabled)
            {
                BlendPositionedPillUyvy(uyvyBuffer, _currentScoreboardPill, ScoreboardXPercent, ScoreboardYPercent);
            }

            ApplyFtbUyvy(uyvyBuffer);
        }

        public static unsafe void ApplyLogoOverlayUyvy(byte[]? uyvyBytes)
        {
            if ((!IsPipOverlayEnabled && !IsLogoOverlayEnabled && !IsHtmlOverlayEnabled && !IsNdiOverlayEnabled && !IsTickerOverlayEnabled && !IsBreakingNewsEnabled && !IsClockOverlayEnabled && !IsLowerThirdOverlayEnabled && !IsScoreboardOverlayEnabled && !IsMixEnabled && !_isMixActive && !IsFtbActive && !_isFtbFading) || uyvyBytes == null || uyvyBytes.Length < 1920 * 1080 * 2) return;
            fixed (byte* ptr = uyvyBytes)
            {
                ApplyLogoOverlayUyvy(ptr);
            }
        }

        private static byte[]? _fillKeyBgraBuffer;
        private static readonly object _fillKeyRenderLock = new object();

        private static unsafe void BlendYuvPixelOntoBgra(byte* dstPixel, byte yVal, byte uVal, byte vVal, int a)
        {
            if (a <= 0) return;
            if (a > 255) a = 255;

            int y = yVal - 16;
            int u = uVal - 128;
            int v = vVal - 128;
            int c = 298 * y;
            int r = (c + 409 * v + 128) >> 8;
            int g = (c - 100 * u - 208 * v + 128) >> 8;
            int b = (c + 516 * u + 128) >> 8;

            byte sb = (byte)(b < 0 ? 0 : (b > 255 ? 255 : b));
            byte sg = (byte)(g < 0 ? 0 : (g > 255 ? 255 : g));
            byte sr = (byte)(r < 0 ? 0 : (r > 255 ? 255 : r));

            byte dstA = dstPixel[3];
            if (dstA == 0 || a == 255)
            {
                dstPixel[0] = sb;
                dstPixel[1] = sg;
                dstPixel[2] = sr;
                dstPixel[3] = (byte)a;
            }
            else
            {
                int invA = 255 - a;
                int outA = a + ((dstA * invA + 127) / 255);
                if (outA > 0)
                {
                    dstPixel[0] = (byte)((sb * a * 255 + dstPixel[0] * dstA * invA) / (outA * 255));
                    dstPixel[1] = (byte)((sg * a * 255 + dstPixel[1] * dstA * invA) / (outA * 255));
                    dstPixel[2] = (byte)((sr * a * 255 + dstPixel[2] * dstA * invA) / (outA * 255));
                    dstPixel[3] = (byte)outA;
                }
            }
        }

        private static unsafe void BlendPreparedRegionBgra(byte* bgraBuffer, int startX, int startY, int boxW, int boxH, byte[] yArr, byte[] uArr, byte[] vArr, byte[] aArr, double opacityPercent)
        {
            if (boxW <= 0 || boxH <= 0) return;
            int opacityScale = (int)Math.Round(Math.Clamp(opacityPercent, 0.0, 100.0) * 255.0 / 100.0);
            if (opacityScale <= 0) return;

            startX &= ~1;
            if (startX < 0) startX = 0;
            if (startY < 0) startY = 0;
            if (startX + boxW > 1920) startX = (1920 - boxW) & ~1;
            if (startY + boxH > 1080) startY = 1080 - boxH;

            fixed (byte* pY = yArr, pU = uArr, pV = vArr, pA = aArr)
            {
                for (int ly = 0; ly < boxH; ly++)
                {
                    byte* dstRow = bgraBuffer + ((startY + ly) * 1920 + startX) * 4;
                    int rowIdx = ly * boxW;
                    for (int lx = 0; lx < boxW; lx++)
                    {
                        int idx = rowIdx + lx;
                        int a = (pA[idx] * opacityScale + 127) / 255;
                        if (a > 0)
                        {
                            BlendYuvPixelOntoBgra(dstRow + lx * 4, pY[idx], pU[idx], pV[idx], a);
                        }
                    }
                }
            }
        }

        private static unsafe void BlendBreakingNewsBgra(byte* bgraBuffer)
        {
            GetActiveBreakingSlide(out var slide, out double wipe);
            if (slide == null) return;

            int revealW = (int)(slide.Width * wipe) & ~1;
            if (revealW <= 0) return;

            int startY = (int)Math.Round((1080 - slide.Height) * (Math.Clamp(BreakingNewsYPercent, 0.0, 100.0) / 100.0));
            startY = Math.Clamp(startY, 0, 1080 - slide.Height);

            fixed (byte* pY = slide.Y, pU = slide.U, pV = slide.V, pA = slide.A)
            {
                for (int y = 0; y < slide.Height; y++)
                {
                    byte* dstRow = bgraBuffer + ((startY + y) * 1920 + slide.StartX) * 4;
                    int srcRow = y * slide.Width;
                    for (int x = 0; x < revealW; x++)
                    {
                        int idx = srcRow + x;
                        byte a = pA[idx];
                        if (a > 0)
                        {
                            BlendYuvPixelOntoBgra(dstRow + x * 4, pY[idx], pU[idx], pV[idx], a);
                        }
                    }
                }
            }
        }

        private static unsafe void BlendTickerBgra(byte* bgraBuffer)
        {
            var strip = _currentTickerStrip;
            if (strip == null || strip.StripWidth <= 0 || strip.BarHeight <= 0) return;

            int barH = Math.Min(1080, strip.BarHeight);
            int stripW = strip.StripWidth;
            int startY = (int)Math.Round((1080 - barH) * (Math.Clamp(TickerYPercent, 0.0, 100.0) / 100.0));
            startY = Math.Clamp(startY, 0, 1080 - barH);

            double elapsed = (Stopwatch.GetTimestamp() - _tickerStartTick) / (double)Stopwatch.Frequency;
            int scrollX = (int)(elapsed * Math.Max(10.0, TickerSpeedPx)) % stripW;
            if (scrollX < 0) scrollX += stripW;

            fixed (byte* pY = strip.Y, pU = strip.U, pV = strip.V, pA = strip.A)
            {
                for (int y = 0; y < barH; y++)
                {
                    byte* dstRow = bgraBuffer + (startY + y) * 1920 * 4;
                    int srcRowOffset = y * stripW;
                    for (int x = 0; x < 1920; x++)
                    {
                        int sx = scrollX + x;
                        if (sx >= stripW) sx -= stripW;
                        int idx = srcRowOffset + sx;
                        byte a = pA[idx];
                        if (a > 0)
                        {
                            BlendYuvPixelOntoBgra(dstRow + x * 4, pY[idx], pU[idx], pV[idx], a);
                        }
                    }
                }
            }
        }

        private static unsafe void BlendClockOverlayBgra(byte* bgraBuffer)
        {
            var pill = _currentClockPill;
            if (pill == null || pill.Width <= 0 || pill.Height <= 0) return;

            int startX = (int)Math.Round((1920 - pill.Width) * (Math.Clamp(ClockXPercent, 0.0, 100.0) / 100.0));
            int startY = (int)Math.Round((1080 - pill.Height) * (Math.Clamp(ClockYPercent, 0.0, 100.0) / 100.0));
            BlendPreparedRegionBgra(bgraBuffer, startX, startY, pill.Width, pill.Height, pill.Y, pill.U, pill.V, pill.A, 100.0);
        }

        private static unsafe void BlendPositionedPillBgra(byte* bgraBuffer, PreparedClockPill? pill, double xPct, double yPct)
        {
            if (pill == null || pill.Width <= 0 || pill.Height <= 0) return;
            int startX = (int)Math.Round((1920 - pill.Width) * (Math.Clamp(xPct, 0.0, 100.0) / 100.0));
            int startY = (int)Math.Round((1080 - pill.Height) * (Math.Clamp(yPct, 0.0, 100.0) / 100.0));
            BlendPreparedRegionBgra(bgraBuffer, startX, startY, pill.Width, pill.Height, pill.Y, pill.U, pill.V, pill.A, 100.0);
        }

        public static unsafe void RenderOverlaysBgra1080(IntPtr destBgra)
        {
            if (destBgra == IntPtr.Zero) return;
            byte[] buf = RenderOverlaysBgra1080();
            System.Runtime.InteropServices.Marshal.Copy(buf, 0, destBgra, buf.Length);
        }

        public static unsafe byte[] RenderOverlaysBgra1080()
        {
            lock (_fillKeyRenderLock)
            {
                const int byteCount = 1920 * 1080 * 4;
                if (_fillKeyBgraBuffer == null || _fillKeyBgraBuffer.Length != byteCount)
                    _fillKeyBgraBuffer = new byte[byteCount];
                else
                    Array.Clear(_fillKeyBgraBuffer, 0, byteCount);

                fixed (byte* bgraPtr = _fillKeyBgraBuffer)
                {
                    if (VisualizerEngine.IsEnabled)
                    {
                        VisualizerEngine.BlendOntoBgra1080(bgraPtr);
                    }
                    if (IsNdiOverlayEnabled)
                    {
                        var ndiOv = CurrentNdiOverlay;
                        if (ndiOv != null)
                            BlendPreparedRegionBgra(bgraPtr, ndiOv.StartX, ndiOv.StartY, ndiOv.Width, ndiOv.Height, ndiOv.Y, ndiOv.U, ndiOv.V, ndiOv.A, NdiOverlayOpacityPercent);
                    }
                    if (IsHtmlOverlayEnabled)
                    {
                        var htmlOv = CurrentHtmlOverlay;
                        if (htmlOv != null)
                            BlendPreparedRegionBgra(bgraPtr, htmlOv.StartX, htmlOv.StartY, htmlOv.Width, htmlOv.Height, htmlOv.Y, htmlOv.U, htmlOv.V, htmlOv.A, HtmlOverlayOpacityPercent);
                    }
                    if (IsLogoOverlayEnabled)
                    {
                        var ov = GetActiveLogoOverlay();
                        if (ov != null && ov.Width > 0 && ov.Height > 0)
                        {
                            int startX = (int)Math.Round((1920 - ov.Width) * (Math.Clamp(LogoXPercent, 0.0, 100.0) / 100.0));
                            int startY = (int)Math.Round((1080 - ov.Height) * (Math.Clamp(LogoYPercent, 0.0, 100.0) / 100.0));
                            BlendPreparedRegionBgra(bgraPtr, startX, startY, ov.Width, ov.Height, ov.Y, ov.U, ov.V, ov.A, LogoOpacityPercent);
                        }
                    }
                    if (IsBreakingNewsEnabled) BlendBreakingNewsBgra(bgraPtr);
                    if (IsTickerOverlayEnabled) BlendTickerBgra(bgraPtr);
                    if (IsClockOverlayEnabled) BlendClockOverlayBgra(bgraPtr);
                    if (IsLowerThirdOverlayEnabled) BlendPositionedPillBgra(bgraPtr, _currentLowerThirdPill, LowerThirdXPercent, LowerThirdYPercent);
                    if (IsScoreboardOverlayEnabled) BlendPositionedPillBgra(bgraPtr, _currentScoreboardPill, ScoreboardXPercent, ScoreboardYPercent);
                }

                return _fillKeyBgraBuffer;
            }
        }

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
            if (!IsHtmlOverlayEnabled && (_htmlOverlaySource == null || !_htmlOverlaySource.IsRunning))
            {
                string url = TxtHtmlOverlayUrl.Text.Trim();
                if (!string.IsNullOrEmpty(url))
                {
                    await _htmlOverlaySource!.StartAsync(url);
                }
                else
                {
                    BtnConnectHtmlOverlay_Click(sender, e);
                    return;
                }
            }
            SetHtmlOverlayActiveState(!IsHtmlOverlayEnabled);
            SaveCurrentSettings();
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
                Application.Current.Dispatcher.BeginInvoke(() => {
                    _bmpNdiOverlay.WritePixels(new System.Windows.Int32Rect(0, 0, 480, 270), buf, 480 * 4, 0);
                    if (TxtNdiOverlayPreviewPlaceholder != null && TxtNdiOverlayPreviewPlaceholder.Visibility != Visibility.Collapsed)
                        TxtNdiOverlayPreviewPlaceholder.Visibility = Visibility.Collapsed;
                });
            };
            _ndiOverlaySource.OnStatusChanged = (status, isLive, isError) => {
                Application.Current.Dispatcher.BeginInvoke(() => {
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

        // ==================== HORIZONTAL SCROLL TICKER OVERLAY ====================
        private sealed class PreparedTickerStrip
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

        private static volatile PreparedTickerStrip? _currentTickerStrip;
        private static long _tickerStartTick = Stopwatch.GetTimestamp();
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

        private static System.Windows.Media.Color ParseMediaColor(string hex, System.Windows.Media.Color fallback)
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

        private static unsafe void BlendTickerUyvy(byte* uyvyBuffer)
        {
            var strip = _currentTickerStrip;
            if (strip == null || strip.StripWidth <= 0 || strip.BarHeight <= 0) return;

            int barH = Math.Min(1080, strip.BarHeight);
            int stripW = strip.StripWidth;
            int startY = (int)Math.Round((1080 - barH) * (Math.Clamp(TickerYPercent, 0.0, 100.0) / 100.0));
            startY = Math.Clamp(startY, 0, 1080 - barH);

            double elapsed = (Stopwatch.GetTimestamp() - _tickerStartTick) / (double)Stopwatch.Frequency;
            int scrollX = (int)(elapsed * Math.Max(10.0, TickerSpeedPx)) % stripW;
            if (scrollX < 0) scrollX += stripW;

            fixed (byte* pY = strip.Y, pU = strip.U, pV = strip.V, pA = strip.A)
            {
                for (int y = 0; y < barH; y++)
                {
                    byte* dstRow = uyvyBuffer + ((startY + y) * 1920 * 2);
                    int srcRowOffset = y * stripW;
                    for (int x = 0; x < 1920; x += 2)
                    {
                        int sx0 = scrollX + x;
                        if (sx0 >= stripW) sx0 -= stripW;
                        int sx1 = sx0 + 1;
                        if (sx1 >= stripW) sx1 -= stripW;

                        int sIdx0 = srcRowOffset + sx0;
                        int sIdx1 = srcRowOffset + sx1;
                        int a0 = pA[sIdx0];
                        int a1 = pA[sIdx1];
                        if ((a0 | a1) == 0) continue;

                        byte* d = dstRow + (x * 2);
                        int inv0 = 255 - a0;
                        int inv1 = 255 - a1;

                        d[1] = (byte)((d[1] * inv0 + pY[sIdx0] * a0 + 127) / 255);
                        d[3] = (byte)((d[3] * inv1 + pY[sIdx1] * a1 + 127) / 255);

                        int wSum = a0 + a1;
                        int uAvg = (pU[sIdx0] * a0 + pU[sIdx1] * a1) / wSum;
                        int vAvg = (pV[sIdx0] * a0 + pV[sIdx1] * a1) / wSum;
                        int aChroma = (a0 + a1 + 2 * Math.Max(a0, a1)) >> 2;
                        int invC = 255 - aChroma;
                        d[0] = (byte)((d[0] * invC + uAvg * aChroma + 127) / 255);
                        d[2] = (byte)((d[2] * invC + vAvg * aChroma + 127) / 255);
                    }
                }
            }
        }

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
            IsTickerOverlayEnabled = enabled;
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
            SetTickerOverlayActiveState(!IsTickerOverlayEnabled);
            SaveCurrentSettings();
        }

        private TickerEditorWindow? _tickerEditorWindow;

        private void BtnOpenTickerEditor_Click(object sender, RoutedEventArgs e)
        {
            if (_tickerEditorWindow != null && _tickerEditorWindow.IsVisible)
            {
                _tickerEditorWindow.Activate();
                return;
            }
            _tickerEditorWindow = new TickerEditorWindow(this, _tickerItems);
            _tickerEditorWindow.Closed += (_, __) => _tickerEditorWindow = null;
            _tickerEditorWindow.Show();
        }

        public sealed class TickerItemRow
        {
            public bool IsSelected { get; set; } = true;
            public string Text { get; set; } = "";
        }

        private readonly System.Collections.ObjectModel.ObservableCollection<TickerItemRow> _tickerItems = new();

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
        private sealed class PreparedBreakingSlide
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

        private static void GetActiveBreakingSlide(out PreparedBreakingSlide? slide, out double wipeFraction)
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

        private static unsafe void BlendBreakingNewsUyvy(byte* uyvyBuffer)
        {
            GetActiveBreakingSlide(out var slide, out double wipe);
            if (slide == null) return;

            int revealW = (int)(slide.Width * wipe) & ~1;
            if (revealW <= 0) return;

            int startY = (int)Math.Round((1080 - slide.Height) * (Math.Clamp(BreakingNewsYPercent, 0.0, 100.0) / 100.0));
            startY = Math.Clamp(startY, 0, 1080 - slide.Height);

            fixed (byte* pY = slide.Y, pU = slide.U, pV = slide.V, pA = slide.A)
            {
                for (int y = 0; y < slide.Height; y++)
                {
                    byte* dstRow = uyvyBuffer + ((startY + y) * 1920 * 2) + (slide.StartX * 2);
                    int srcRow = y * slide.Width;
                    for (int x = 0; x < revealW; x += 2)
                    {
                        int sIdx0 = srcRow + x;
                        int sIdx1 = sIdx0 + 1;
                        int a0 = pA[sIdx0];
                        int a1 = pA[sIdx1];
                        if ((a0 | a1) == 0) continue;

                        byte* d = dstRow + (x * 2);
                        int inv0 = 255 - a0;
                        int inv1 = 255 - a1;

                        d[1] = (byte)((d[1] * inv0 + pY[sIdx0] * a0 + 127) / 255);
                        d[3] = (byte)((d[3] * inv1 + pY[sIdx1] * a1 + 127) / 255);

                        int wSum = a0 + a1;
                        int uAvg = (pU[sIdx0] * a0 + pU[sIdx1] * a1) / wSum;
                        int vAvg = (pV[sIdx0] * a0 + pV[sIdx1] * a1) / wSum;
                        int aChroma = (a0 + a1 + 2 * Math.Max(a0, a1)) >> 2;
                        int invC = 255 - aChroma;
                        d[0] = (byte)((d[0] * invC + uAvg * aChroma + 127) / 255);
                        d[2] = (byte)((d[2] * invC + vAvg * aChroma + 127) / 255);
                    }
                }
            }
        }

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
            SetBreakingNewsActiveState(!IsBreakingNewsEnabled);
            SaveCurrentSettings();
        }

        private void BtnOpenBreakingEditor_Click(object sender, RoutedEventArgs e)
        {
            if (_breakingEditorWindow != null && _breakingEditorWindow.IsVisible)
            {
                _breakingEditorWindow.Activate();
                return;
            }
            _breakingEditorWindow = new TickerEditorWindow(this, _breakingNewsItems, isBreakingNews: true);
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
        private sealed class PreparedClockPill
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

        private static volatile PreparedClockPill? _currentClockPill;
        private static long _clockStartTick = Stopwatch.GetTimestamp();
        private string _lastClockText = "";
        private volatile bool _clockDirty = true;
        private ClockEditorWindow? _clockEditorWindow;
        private System.Windows.Media.Imaging.WriteableBitmap? _bmpClockPreview;

        private string GetCurrentClockDisplayText()
        {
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

        private static unsafe void BlendClockOverlayUyvy(byte* uyvyBuffer)
        {
            var pill = _currentClockPill;
            if (pill == null || pill.Width <= 0 || pill.Height <= 0) return;

            int startX = (int)Math.Round((1920 - pill.Width) * (Math.Clamp(ClockXPercent, 0.0, 100.0) / 100.0));
            int startY = (int)Math.Round((1080 - pill.Height) * (Math.Clamp(ClockYPercent, 0.0, 100.0) / 100.0));
            BlendPreparedRegionUyvy(uyvyBuffer, startX, startY, pill.Width, pill.Height, pill.Y, pill.U, pill.V, pill.A, 100.0);
        }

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
            IsClockOverlayEnabled = enabled;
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
            SetClockOverlayActiveState(!IsClockOverlayEnabled);
            SaveCurrentSettings();
        }

        private void BtnOpenClockEditor_Click(object sender, RoutedEventArgs e)
        {
            if (_clockEditorWindow != null && _clockEditorWindow.IsVisible)
            {
                _clockEditorWindow.Activate();
                return;
            }
            _clockEditorWindow = new ClockEditorWindow(this);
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

        private static unsafe void BlendPositionedPillUyvy(byte* uyvyBuffer, PreparedClockPill? pill, double xPct, double yPct)
        {
            if (pill == null || pill.Width <= 0 || pill.Height <= 0) return;
            int startX = (int)Math.Round((1920 - pill.Width) * (Math.Clamp(xPct, 0.0, 100.0) / 100.0));
            int startY = (int)Math.Round((1080 - pill.Height) * (Math.Clamp(yPct, 0.0, 100.0) / 100.0));
            BlendPreparedRegionUyvy(uyvyBuffer, startX, startY, pill.Width, pill.Height, pill.Y, pill.U, pill.V, pill.A, 100.0);
        }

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
            IsLowerThirdOverlayEnabled = enabled;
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
            SetLowerThirdOverlayActiveState(!IsLowerThirdOverlayEnabled);
            SaveCurrentSettings();
        }

        private void BtnOpenLowerThirdEditor_Click(object sender, RoutedEventArgs e)
        {
            if (_lowerThirdEditorWindow != null && _lowerThirdEditorWindow.IsVisible)
            {
                _lowerThirdEditorWindow.Activate();
                return;
            }
            _lowerThirdEditorWindow = new LowerThirdEditorWindow(this);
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
            IsScoreboardOverlayEnabled = enabled;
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
            UpdateVisualizerPreviewElement();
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
            SetScoreboardOverlayActiveState(!IsScoreboardOverlayEnabled);
            SaveCurrentSettings();
        }

        private void BtnOpenScoreboardEditor_Click(object sender, RoutedEventArgs e)
        {
            if (_scoreboardEditorWindow != null && _scoreboardEditorWindow.IsVisible)
            {
                _scoreboardEditorWindow.Activate();
                return;
            }
            _scoreboardEditorWindow = new ScoreboardEditorWindow(this);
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
        {
            int yv = (int)Math.Round(16.0 + 0.1826 * r + 0.6142 * g + 0.0620 * b);
            int uv = (int)Math.Round(128.0 - 0.1006 * r - 0.3386 * g + 0.4392 * b);
            int vv = (int)Math.Round(128.0 + 0.4392 * r - 0.3989 * g - 0.0403 * b);
            y = (byte)Math.Clamp(yv, 16, 235);
            u = (byte)Math.Clamp(uv, 16, 240);
            v = (byte)Math.Clamp(vv, 16, 240);
        }

        private static unsafe void BlendPipOverlayUyvy(byte* uyvyBuffer)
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

            int dstH = Math.Clamp((int)Math.Round(1080 * sizePct), 64, 540);
            int dstW = Math.Clamp((int)Math.Round(dstH * (srcW / (double)srcH)), 64, 960) & ~1;
            int dstX = (int)Math.Round((1920 - dstW) * (Math.Clamp(PipXPercent, 0.0, 100.0) / 100.0)) & ~1;
            int dstY = (int)Math.Round((1080 - dstH) * (Math.Clamp(PipYPercent, 0.0, 100.0) / 100.0));
            dstX = Math.Clamp(dstX, 0, 1920 - dstW) & ~1;
            dstY = Math.Clamp(dstY, 0, 1080 - dstH);

            int border = (int)Math.Clamp(Math.Round(PipBorderPx), 0, 12);
            var bCol = ParseMediaColor(PipBorderColorHex, System.Windows.Media.Colors.White);
            RgbToYuvBt709(bCol.R, bCol.G, bCol.B, out byte brY, out byte brU, out byte brV);
            int alpha = (int)Math.Clamp(Math.Round(256.0 * Math.Clamp(PipOpacityPercent, 20.0, 100.0) / 100.0), 1, 256);
            int invAlpha = 256 - alpha;

            fixed (byte* srcPtr = srcUyvy)
            {
                for (int y = 0; y < dstH; y++)
                {
                    int outY = dstY + y;
                    byte* dstRow = uyvyBuffer + outY * 3840 + dstX * 2;
                    bool isVertBorder = border > 0 && (y < border || y >= dstH - border);
                    int sy = cropT + (y * srcH) / dstH;
                    byte* srcRow = srcPtr + sy * 3840;

                    for (int x = 0; x < dstW; x += 2)
                    {
                        bool isBorder = isVertBorder || (border > 0 && (x < border || x >= dstW - border));
                        byte sU, sY0, sV, sY1;
                        if (isBorder)
                        {
                            sU = brU; sY0 = brY; sV = brV; sY1 = brY;
                        }
                        else
                        {
                            int sx = (cropL + (x * srcW) / dstW) & ~1;
                            int sOff = sx * 2;
                            sU = srcRow[sOff];
                            sY0 = srcRow[sOff + 1];
                            sV = srcRow[sOff + 2];
                            sY1 = srcRow[sOff + 3];
                        }

                        int dOff = x * 2;
                        if (alpha >= 256)
                        {
                            dstRow[dOff] = sU;
                            dstRow[dOff + 1] = sY0;
                            dstRow[dOff + 2] = sV;
                            dstRow[dOff + 3] = sY1;
                        }
                        else
                        {
                            dstRow[dOff] = (byte)((dstRow[dOff] * invAlpha + sU * alpha) >> 8);
                            dstRow[dOff + 1] = (byte)((dstRow[dOff + 1] * invAlpha + sY0 * alpha) >> 8);
                            dstRow[dOff + 2] = (byte)((dstRow[dOff + 2] * invAlpha + sV * alpha) >> 8);
                            dstRow[dOff + 3] = (byte)((dstRow[dOff + 3] * invAlpha + sY1 * alpha) >> 8);
                        }
                    }
                }
            }
        }

        private System.Windows.Media.Imaging.WriteableBitmap? _bmpVisualizerPreview;
        private VisualizerEditorWindow? _visualizerEditorWindow;

        internal void SetVisualizerOverlayActiveState(bool enabled)
        {
            VisualizerEngine.IsEnabled = enabled;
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
            SetVisualizerOverlayActiveState(!VisualizerEngine.IsEnabled);
            SaveCurrentSettings();
        }

        private void BtnOpenVisualizerEditor_Click(object sender, RoutedEventArgs e)
        {
            if (_visualizerEditorWindow != null && _visualizerEditorWindow.IsVisible)
            {
                _visualizerEditorWindow.Activate();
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
            _visualizerEditorWindow.Closed += (_, __) => _visualizerEditorWindow = null;
            _visualizerEditorWindow.Show();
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
            CallReturnBridge.ResolveCustomReturnUyvy1080 = ResolveCompositeSourceUyvy1080;
            IsPipOverlayEnabled = enabled;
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
            SetPipOverlayActiveState(!IsPipOverlayEnabled);
            SaveCurrentSettings();
        }

        private void BtnOpenPipEditor_Click(object sender, RoutedEventArgs e)
        {
            if (_pipEditorWindow != null && _pipEditorWindow.IsVisible)
            {
                _pipEditorWindow.Activate();
                return;
            }
            _pipEditorWindow = new PipEditorWindow(this, BuildCompositeSourceList());
            _pipEditorWindow.Closed += (_, __) => _pipEditorWindow = null;
            _pipEditorWindow.Show();
        }
    }
}
