using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace DecklinkSwitcher
{
    public sealed class LocalCgDesignerWindow : Window
    {
        private const double CanvasW = 864.0; // 1920 * 0.45
        private const double CanvasH = 486.0; // 1080 * 0.45
        private const double Scale = CanvasW / 1920.0;

        private readonly List<CgPage> _pages;
        private int _pageIndex;
        private string? _currentShowFilePath;
        private int _selectedElementIdx = -1;
        private readonly HashSet<int> _selectedIndices = new();
        private readonly List<(int Index, double OrigX, double OrigY)> _dragOrigins = new();
        private readonly Func<string, bool> _getPageOnAir;
        private readonly Func<int> _getOnAirCount;
        private readonly Action<string, bool> _setPageOnAir;
        private readonly Action _clearAllOnAir;
        private readonly Action<CgPage, int> _onPageChanged;
        private readonly Func<BitmapSource?>? _getLivePgmPreview;
        private readonly Func<string, bool>? _getRollerPaused;
        private readonly Action<string>? _toggleRollerPause;
        private readonly Action<string>? _restartRoller;

        private readonly ComboBox _cmbPages;
        private readonly ComboBox _cmbPageType;
        private readonly ComboBox _cmbAnimType;
        private readonly TextBox _txtAnimMs;
        private readonly StackPanel _pnlStandardAnim;
        private readonly StackPanel _pnlRollerControls;
        private readonly StackPanel _pnlMultiPageControls;
        private readonly StackPanel _pnlMultiPageStepTabs;
        private readonly TextBox _txtRollerSpeed;
        private readonly StackPanel _pnlRollerHeightBox;
        private readonly TextBox _txtRollerHeight;
        private readonly StackPanel _pnlCrawlWidthBox;
        private readonly TextBox _txtCrawlWidth;
        private readonly CheckBox _chkRollerLoop;
        private readonly Button _btnRollerPause;
        private readonly Button _btnRollerRestart;
        private bool _testRollerPaused;
        private long _testRollerPausedAtTicks;
        private long _testRollerPausedAccumTicks;
        private System.Windows.Threading.DispatcherTimer? _testAnimTimer;
        private System.Windows.Threading.DispatcherTimer? _liveCommitTimer;
        private System.Windows.Threading.DispatcherTimer? _livePgmTimer;
        private LocalCgTimelinePanel _timelinePanel = null!;
        private double? _timelineScrubMs;
        private TextBox? _inspX, _inspY, _inspW, _inspH, _inspRot;
        private Slider? _inspOpacity;
        private TextBlock? _inspOpacityLabel;
        private bool _previewRenderQueued;
        private readonly Button _btnOnAir;
        private readonly Button _btnAllOff;
        private readonly Button _btnUndo;
        private readonly Button _btnRedo;
        private readonly Button _btnDrawShape;
        private bool _isDrawingShape;
        private readonly List<System.Windows.Point> _drawShapePts = new();
        private System.Windows.Point? _drawShapeCursorPt;
        private bool _isEditingPolygonPoints;
        private int _draggingPolyVertexIdx = -1;
        private List<System.Windows.Point> _editPolyLocalPts = new();
        private System.Windows.Point _editPolyPivot;
        private readonly CheckBox _chkSafeGuides;
        private readonly CheckBox _chkLivePgm;
        private readonly ListBox _lstLayers;
        private readonly Border _canvasHolder;
        private readonly Viewbox _canvasViewbox;
        private readonly ScrollViewer _canvasScroll;
        private readonly Grid _stage;
        private readonly System.Windows.Controls.Image _imgLiveBg;
        private readonly System.Windows.Controls.Image _imgRollerTestBack;
        private readonly System.Windows.Controls.Image _imgRender;
        private readonly System.Windows.Controls.Image _imgRollerTestFront;
        private readonly Canvas _overlayCanvas;

        private int EffectiveDesignWidth => CurrentPage.IsCrawl
            ? Math.Clamp(CurrentPage.CrawlWidthPx > 0 ? CurrentPage.CrawlWidthPx : 3840, 1920, 16000)
            : 1920;
        private int EffectiveDesignHeight => CurrentPage.IsRoller
            ? Math.Clamp(CurrentPage.RollerHeightPx > 0 ? CurrentPage.RollerHeightPx : 2160, 1080, 12000)
            : 1080;
        private double EffectiveCanvasW => EffectiveDesignWidth * Scale;
        private double EffectiveCanvasH => EffectiveDesignHeight * Scale;
        private readonly StackPanel _inspectorPanel;
        private readonly StackPanel _pnlPageThumbs;
        private readonly Dictionary<string, BitmapSource> _pageThumbCache = new();
        private readonly Dictionary<string, System.Windows.Controls.Image> _pageThumbImages = new();
        private System.Windows.Point _thumbDragStart;
        private int _thumbDragSourceIdx = -1;
        private System.Windows.Point _layerDragStart;
        private int _layerDragSourceIdx = -1;
        private ListBoxItem? _layerDragHoveredItem;

        // Undo / Redo & Clipboard
        private readonly Stack<string> _undoStack = new();
        private readonly Stack<string> _redoStack = new();
        private string _lastSavedUndoState = "";
        private static List<CgElement> _elementClipboard = new();

        // Smart snap guides (1920x1080 coords, null when inactive)
        private double? _snapGuideX;
        private double? _snapGuideY;

        // Drag / resize / marquee state
        private bool _isDragging;
        private bool _isResizing;
        private bool _didDragMove;
        private bool _isMarqueeSelecting;
        private System.Windows.Point _dragStart;
        private System.Windows.Point _marqueeStart;
        private System.Windows.Point _marqueeCurrent;
        private readonly HashSet<int> _marqueeBaseSelection = new();
        private double _origW, _origH;
        private System.Windows.Threading.DispatcherTimer? _gifPreviewTimer;
        private bool _updatingUi;

        private CgPage CurrentPage => _pages[Math.Clamp(_pageIndex, 0, _pages.Count - 1)];
        private CgElement? SelectedElement => (_selectedElementIdx >= 0 && _selectedElementIdx < CurrentPage.Elements.Count)
            ? CurrentPage.Elements[_selectedElementIdx]
            : null;

        public LocalCgDesignerWindow(
            List<CgPage> pages,
            int activePageIndex,
            Func<string, bool> getPageOnAir,
            Func<int> getOnAirCount,
            Action<string, bool> setPageOnAir,
            Action clearAllOnAir,
            Action<CgPage, int> onPageChanged,
            Func<BitmapSource?>? getLivePgmPreview = null,
            Func<string, bool>? getRollerPaused = null,
            Action<string>? toggleRollerPause = null,
            Action<string>? restartRoller = null)
        {
            _pages = pages;
            _pageIndex = Math.Clamp(activePageIndex, 0, Math.Max(0, pages.Count - 1));
            _getPageOnAir = getPageOnAir;
            _getOnAirCount = getOnAirCount;
            _setPageOnAir = setPageOnAir;
            _clearAllOnAir = clearAllOnAir;
            _onPageChanged = onPageChanged;
            _getLivePgmPreview = getLivePgmPreview;
            _getRollerPaused = getRollerPaused;
            _toggleRollerPause = toggleRollerPause;
            _restartRoller = restartRoller;

            Title = "🎨 Local CG Designer (1920×1080 Alpha Overlay)";
            Width = 1360;
            Height = 720;
            MinWidth = 1140;
            MinHeight = 620;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(14, 18, 28));
            Foreground = System.Windows.Media.Brushes.White;

            var root = new DockPanel { Margin = new Thickness(10) };

            // TOP BAR: Fixed top-left ON AIR / All Off buttons + wrapping toolbar on the right
            var topBarDock = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var topBar = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            Button Btn(string label, byte r, byte g, byte b, RoutedEventHandler click, string? tip = null)
            {
                var btn = new Button
                {
                    Content = label, Height = 28, Padding = new Thickness(9, 0, 9, 0), Margin = new Thickness(0, 0, 5, 4),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b)),
                    Foreground = System.Windows.Media.Brushes.White, FontSize = 11, FontWeight = FontWeights.SemiBold,
                    BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                    ToolTip = tip
                };
                btn.Click += click;
                return btn;
            }

            var fixedLeftAirPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 0, 8, 0)
            };
            _btnOnAir = Btn("PAGE: OFF", 66, 66, 66, (_, __) =>
            {
                bool cur = _getPageOnAir(CurrentPage.Id);
                _setPageOnAir(CurrentPage.Id, !cur);
                RefreshPageDropdown();
                UpdateOnAirButton();
            }, "Toggle current CG page ON or OFF air on PGM");
            _btnOnAir.FontWeight = FontWeights.Black;
            fixedLeftAirPanel.Children.Add(_btnOnAir);

            _btnAllOff = Btn("✕ All Off", 153, 27, 27, (_, __) =>
            {
                _clearAllOnAir();
                RefreshPageDropdown();
                UpdateOnAirButton();
            }, "Take all ON AIR CG pages off air");
            fixedLeftAirPanel.Children.Add(_btnAllOff);

            DockPanel.SetDock(fixedLeftAirPanel, Dock.Left);
            topBarDock.Children.Add(fixedLeftAirPanel);

            topBar.Children.Add(new TextBlock { Text = "CG Page:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 4), FontWeight = FontWeights.Bold, FontSize = 11.5 });
            _cmbPages = new ComboBox { Width = 195, Height = 28, Margin = new Thickness(0, 0, 6, 4), FontSize = 11.5 };
            _cmbPages.SelectionChanged += (_, __) =>
            {
                if (_updatingUi || _cmbPages.SelectedIndex < 0) return;
                StopTestAnimIfRunning();
                _timelinePanel?.ClearKeyframeSelection();
                _pageIndex = _cmbPages.SelectedIndex;
                _selectedElementIdx = CurrentPage.Elements.Count > 0 ? 0 : -1;
                _selectedIndices.Clear();
                if (_selectedElementIdx >= 0) _selectedIndices.Add(_selectedElementIdx);
                UpdateOnAirButton();
                RefreshAll(true);
            };
            topBar.Children.Add(_cmbPages);

            topBar.Children.Add(Btn("✎ Rename", 51, 65, 85, (_, __) => RenameCurrentPage(), "Rename the current CG page"));
            var btnNewPage = Btn("+ New Page ▾", 37, 99, 235, (_, __) => { }, "Create a blank CG page or an animated keyframe sample template");
            btnNewPage.Click += (_, __) => ShowNewPageMenu(btnNewPage);
            topBar.Children.Add(btnNewPage);
            topBar.Children.Add(Btn("+ New Roller", 14, 116, 144, (_, __) => CreateNewRollerPage(), "Create a new vertical scrolling End Credits Roller page"));
            topBar.Children.Add(Btn("+ New Crawl", 124, 58, 237, (_, __) => CreateNewCrawlPage(), "Create a new horizontal scrolling End Credits Crawl page"));
            topBar.Children.Add(Btn("+ New Multi-Page", 3, 105, 161, (_, __) => CreateNewMultiPage(), "Create a Multi-Page CG with shared persistent background + numbered reveal steps (Step 1, Step 2, Step 3...)"));
            topBar.Children.Add(Btn("⧉ Duplicate", 51, 65, 85, (_, __) => DuplicatePage(), "Duplicate the current CG page"));
            topBar.Children.Add(Btn("⭐ Save Template", 180, 83, 9, (_, __) => SaveCurrentPageAsTemplate(), "Save the current page as a reusable template (available in '+ New Page ▾ → My Templates' across all shows)"));
            topBar.Children.Add(Btn("✕ Delete", 127, 29, 29, (_, __) => DeletePage(), "Delete the current CG page"));
            topBar.Children.Add(Btn("📄 New File", 51, 65, 85, (_, __) => NewShowFile(), "Start a new CG show file"));
            topBar.Children.Add(Btn("📂 Open", 51, 65, 85, (_, __) => ImportJson(), "Open a saved CG show file (.json)"));
            topBar.Children.Add(Btn("💾 Save", 37, 99, 235, (_, __) => SaveShowFile(), "Save the current CG show file (Ctrl+S)"));
            topBar.Children.Add(Btn("💾 Save As...", 14, 116, 144, (_, __) => SaveShowFileAs(), "Save the CG show to a new .json file"));
            topBar.Children.Add(Btn("🖼 Export PNG", 51, 65, 85, (_, __) => ExportPng(), "Export the current page as a transparent 1920×1080 PNG"));
            topBar.Children.Add(Btn("🌐 Export HTML", 14, 116, 144, (_, __) => ExportCasparHtml(), "Export the current page as a self-contained CasparCG HTML5 template (.html)"));
            topBar.Children.Add(Btn("📐 Import SVG", 14, 116, 144, (_, __) => ImportSvgFile(), "Import an SVG graphic (Figma / Illustrator) as editable shapes and text"));
            topBar.Children.Add(Btn("🖼 Import PSD", 124, 58, 237, (_, __) => ImportPsdFile(), "Import a Photoshop .psd file as individual CG layers (transparent PNGs + editable text layers)"));
            topBar.Children.Add(Btn("🎨 Brand Kit", 162, 28, 175, (_, __) => new LocalCgBrandKitDialog(this).ShowDialog(), "Manage channel Brand Kits (shared colors, fonts, and logo tokens)"));
            topBar.Children.Add(Btn("📊 Data...", 124, 58, 237, (_, __) => OpenDataBindingDialog(), "Link this page to a CSV file, Google Sheet, or live JSON URL"));

            _btnUndo = Btn("↶ Undo", 51, 65, 85, (_, __) => PerformUndo(), "Undo last edit (Ctrl+Z)");
            topBar.Children.Add(_btnUndo);

            _btnRedo = Btn("↷ Redo", 51, 65, 85, (_, __) => PerformRedo(), "Redo undone edit (Ctrl+Y)");
            topBar.Children.Add(_btnRedo);

            topBar.Children.Add(new TextBlock { Text = "Type:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 4), FontWeight = FontWeights.SemiBold, FontSize = 11, Foreground = System.Windows.Media.Brushes.LightGray });
            _cmbPageType = new ComboBox { Width = 96, Height = 28, Margin = new Thickness(0, 0, 5, 4), FontSize = 11, ToolTip = "Standard = static/animated page, Roller = vertical credits, Crawl = horizontal credits, MultiPage = multi-step reveals" };
            _cmbPageType.Items.Add("Standard");
            _cmbPageType.Items.Add("Roller");
            _cmbPageType.Items.Add("Crawl");
            _cmbPageType.Items.Add("MultiPage");
            _cmbPageType.SelectionChanged += (_, __) =>
            {
                if (_updatingUi || _cmbPageType.SelectedItem == null) return;
                CurrentPage.PageType = _cmbPageType.SelectedItem.ToString() ?? "Standard";
                SyncPageTypeControls();
                RefreshAll(true);
            };
            topBar.Children.Add(_cmbPageType);

            _pnlStandardAnim = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _pnlStandardAnim.Children.Add(new TextBlock { Text = "Anim:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 4, 4), FontWeight = FontWeights.SemiBold, FontSize = 11, Foreground = System.Windows.Media.Brushes.LightGray });
            _cmbAnimType = new ComboBox { Width = 100, Height = 28, Margin = new Thickness(0, 0, 4, 4), FontSize = 11 };
            foreach (var at in CgPage.AnimationTypes) _cmbAnimType.Items.Add(at);
            _cmbAnimType.SelectionChanged += (_, __) =>
            {
                if (_updatingUi || _cmbAnimType.SelectedItem == null) return;
                CurrentPage.AnimationType = _cmbAnimType.SelectedItem.ToString() ?? "SlideLeft";
                LocalCgStore.SavePages(_pages);
                _onPageChanged(CurrentPage, _pageIndex);
            };
            _pnlStandardAnim.Children.Add(_cmbAnimType);

            var animMsBox = CreateNumericBox(450, 150, 2000, 50, v =>
            {
                if (_updatingUi) return;
                CurrentPage.AnimationDurationMs = Math.Clamp((int)Math.Round(v), 150, 2000);
                ScheduleLiveCommit();
            }, out _txtAnimMs, width: 66, height: 28, tooltip: "Animation duration in milliseconds (150 - 2000)", onScrubCommit: FlushLiveCommit);
            animMsBox.Margin = new Thickness(0, 0, 4, 4);
            _pnlStandardAnim.Children.Add(animMsBox);
            _pnlStandardAnim.Children.Add(new TextBlock { Text = "ms", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 4), FontSize = 10.5, Foreground = System.Windows.Media.Brushes.Gray });
            topBar.Children.Add(_pnlStandardAnim);

            _pnlRollerControls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
            var lblRollerSpeed = new TextBlock { Text = "Speed:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 4, 4), FontWeight = FontWeights.SemiBold, FontSize = 11, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252)) };
            _pnlRollerControls.Children.Add(lblRollerSpeed);
            var rollerSpeedBox = CreateNumericBox(90, 20, 400, 10, v =>
            {
                if (_updatingUi) return;
                CurrentPage.RollerSpeedPxPerSec = Math.Clamp(v, 20, 400);
                ScheduleLiveCommit();
            }, out _txtRollerSpeed, width: 64, height: 28, tooltip: "Scroll speed in pixels per second (20 - 400)", scrubLabel: lblRollerSpeed, onScrubCommit: FlushLiveCommit);
            rollerSpeedBox.Margin = new Thickness(0, 0, 4, 4);
            _pnlRollerControls.Children.Add(rollerSpeedBox);
            _pnlRollerControls.Children.Add(new TextBlock { Text = "px/s", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 4), FontSize = 10.5, Foreground = System.Windows.Media.Brushes.Gray });

            _pnlRollerHeightBox = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var lblRollerHeight = new TextBlock { Text = "Height:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 4), FontWeight = FontWeights.SemiBold, FontSize = 11, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252)) };
            _pnlRollerHeightBox.Children.Add(lblRollerHeight);
            var rollerHeightBox = CreateNumericBox(2160, 1080, 12000, 270, v =>
            {
                if (_updatingUi) return;
                CurrentPage.RollerHeightPx = Math.Clamp((int)Math.Round(v), 1080, 12000);
                UpdateCanvasDimensions();
                QueueFastPreviewRender();
                RedrawSelectionOverlay();
                ScheduleLiveCommit();
            }, out _txtRollerHeight, width: 72, height: 28, tooltip: "Vertical canvas height in pixels (1080 = 1 screen, 2160 = 2 screens, 3240 = 3 screens, up to 12000)", scrubLabel: lblRollerHeight, onScrubCommit: FlushLiveCommit);
            rollerHeightBox.Margin = new Thickness(0, 0, 4, 4);
            _pnlRollerHeightBox.Children.Add(rollerHeightBox);
            _pnlRollerHeightBox.Children.Add(new TextBlock { Text = "px", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 4), FontSize = 10.5, Foreground = System.Windows.Media.Brushes.Gray });
            _pnlRollerControls.Children.Add(_pnlRollerHeightBox);

            _pnlCrawlWidthBox = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
            var lblCrawlWidth = new TextBlock { Text = "Width:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 4), FontWeight = FontWeights.SemiBold, FontSize = 11, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(196, 181, 253)) };
            _pnlCrawlWidthBox.Children.Add(lblCrawlWidth);
            var crawlWidthBox = CreateNumericBox(3840, 1920, 16000, 480, v =>
            {
                if (_updatingUi) return;
                CurrentPage.CrawlWidthPx = Math.Clamp((int)Math.Round(v), 1920, 16000);
                UpdateCanvasDimensions();
                QueueFastPreviewRender();
                RedrawSelectionOverlay();
                ScheduleLiveCommit();
            }, out _txtCrawlWidth, width: 72, height: 28, tooltip: "Horizontal canvas width in pixels (1920 = 1 screen, 3840 = 2 screens, 5760 = 3 screens, up to 16000)", scrubLabel: lblCrawlWidth, onScrubCommit: FlushLiveCommit);
            crawlWidthBox.Margin = new Thickness(0, 0, 4, 4);
            _pnlCrawlWidthBox.Children.Add(crawlWidthBox);
            _pnlCrawlWidthBox.Children.Add(new TextBlock { Text = "px", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 4), FontSize = 10.5, Foreground = System.Windows.Media.Brushes.Gray });
            _pnlRollerControls.Children.Add(_pnlCrawlWidthBox);
            _chkRollerLoop = new CheckBox
            {
                Content = "Loop", IsChecked = false, Foreground = System.Windows.Media.Brushes.LightGray,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 4), FontSize = 11,
                ToolTip = "Loop end credits continuously from bottom to top"
            };
            _chkRollerLoop.Checked += (_, __) => { if (_updatingUi) return; CurrentPage.RollerLoop = true; LocalCgStore.SavePages(_pages); _onPageChanged(CurrentPage, _pageIndex); };
            _chkRollerLoop.Unchecked += (_, __) => { if (_updatingUi) return; CurrentPage.RollerLoop = false; LocalCgStore.SavePages(_pages); _onPageChanged(CurrentPage, _pageIndex); };
            _pnlRollerControls.Children.Add(_chkRollerLoop);

            _btnRollerPause = Btn("⏸ Pause", 217, 119, 6, (_, __) =>
            {
                if (_testAnimTimer != null && _testAnimTimer.IsEnabled && CurrentPage.IsScrollingPage)
                {
                    long now = System.Diagnostics.Stopwatch.GetTimestamp();
                    if (!_testRollerPaused) { _testRollerPausedAtTicks = now; _testRollerPaused = true; }
                    else { _testRollerPausedAccumTicks += Math.Max(0, now - _testRollerPausedAtTicks); _testRollerPaused = false; }
                    UpdateOnAirButton();
                    return;
                }
                _toggleRollerPause?.Invoke(CurrentPage.Id);
                UpdateOnAirButton();
            });
            _btnRollerPause.ToolTip = "Pause or Resume Roller (live on-air or test preview)";
            _pnlRollerControls.Children.Add(_btnRollerPause);

            _btnRollerRestart = Btn("↺ Restart", 51, 65, 85, (_, __) =>
            {
                _restartRoller?.Invoke(CurrentPage.Id);
                UpdateOnAirButton();
            });
            _btnRollerRestart.ToolTip = "Restart live Roller from bottom";
            _pnlRollerControls.Children.Add(_btnRollerRestart);

            topBar.Children.Add(_pnlRollerControls);

            _pnlMultiPageControls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
            _pnlMultiPageControls.Children.Add(new TextBlock { Text = "Steps:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 4), FontWeight = FontWeights.Bold, FontSize = 11, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252)) });
            _pnlMultiPageControls.Children.Add(Btn("◀", 30, 64, 175, (_, __) => SwitchMultiPageStep(CurrentPage.ActiveStepIndex - 1), "Previous Step"));
            _pnlMultiPageStepTabs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _pnlMultiPageControls.Children.Add(_pnlMultiPageStepTabs);
            _pnlMultiPageControls.Children.Add(Btn("▶", 30, 64, 175, (_, __) => SwitchMultiPageStep(CurrentPage.ActiveStepIndex + 1), "Next Step"));
            _pnlMultiPageControls.Children.Add(Btn("+ Step", 22, 163, 74, (_, __) => AddMultiPageStep(), "Add a new step (up to 10)"));
            _pnlMultiPageControls.Children.Add(Btn("- Step", 127, 29, 29, (_, __) => RemoveMultiPageStep(), "Remove the last step (minimum 2)"));
            topBar.Children.Add(_pnlMultiPageControls);

            topBar.Children.Add(Btn("▶ Test", 22, 101, 52, (_, __) => RunTestAnimation(), "Preview page entrance/exit or roller animation on the canvas"));

            _chkSafeGuides = new CheckBox
            {
                Content = "Safe Guides", IsChecked = true, Foreground = System.Windows.Media.Brushes.LightGray,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 4), FontSize = 11
            };
            _chkSafeGuides.Checked += (_, __) => RedrawSelectionOverlay();
            _chkSafeGuides.Unchecked += (_, __) => RedrawSelectionOverlay();
            topBar.Children.Add(_chkSafeGuides);

            _chkLivePgm = new CheckBox
            {
                Content = "📺 Live PGM", IsChecked = false, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252)),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 4), FontSize = 11,
                ToolTip = "Show live PGM video behind the CG canvas for exact positioning"
            };
            _chkLivePgm.Checked += (_, __) => SetLivePgmBackgroundEnabled(true);
            _chkLivePgm.Unchecked += (_, __) => SetLivePgmBackgroundEnabled(false);
            topBar.Children.Add(_chkLivePgm);

            topBarDock.Children.Add(topBar);
            DockPanel.SetDock(topBarDock, Dock.Top);
            root.Children.Add(topBarDock);

            // MAIN 3-COLUMN WORKSPACE
            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(205) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });

            // LEFT: Add Elements + Layers
            var leftCard = new Border { Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 29, 44)), CornerRadius = new CornerRadius(6), Padding = new Thickness(8) };
            var leftDock = new DockPanel();
            var addStack = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            addStack.Children.Add(Btn("+ Text", 29, 78, 216, (_, __) => AddElement("Text"), "Add a Text element (supports {{Field}} data placeholders and --- slides)"));
            addStack.Children.Add(Btn("+ Box", 14, 116, 144, (_, __) => AddElement("Rect"), "Add a Rectangle / Rounded Box shape"));
            addStack.Children.Add(Btn("+ Ellipse", 14, 116, 144, (_, __) => AddElement("Ellipse"), "Add a Circle / Ellipse shape"));
            addStack.Children.Add(Btn("+ Triangle", 14, 116, 144, (_, __) => AddElement("Triangle"), "Add a Triangle / Pointer shape (rotatable)"));
            addStack.Children.Add(Btn("+ Star", 180, 83, 9, (_, __) => AddElement("Star"), "Add a 5-point broadcast Star shape"));
            _btnDrawShape = Btn("✏ Draw Shape", 190, 24, 93, (_, __) => ToggleDrawShapeMode(), "Click points on the canvas to draw a custom Polygon shape (Shift = 45° snap, click start/double-click/Enter = finish, Right-click/Backspace = undo point, Esc = cancel)");
            addStack.Children.Add(_btnDrawShape);
            addStack.Children.Add(Btn("+ Line", 14, 116, 144, (_, __) => AddElement("Line"), "Add a horizontal Line / Divider"));
            addStack.Children.Add(Btn("+ Badge", 185, 28, 28, (_, __) => AddElement("Badge"), "Add a TV Live Badge pill (e.g. ● LIVE, BREAKING)"));
            addStack.Children.Add(Btn("+ Bar", 21, 128, 61, (_, __) => AddElement("ProgressBar"), "Add a Progress / Poll Meter bar (0-100%, supports {{Field}})"));
            addStack.Children.Add(Btn("+ Image", 124, 58, 237, (_, __) => AddImageElement(), "Add an Image / Animated GIF / Logo element"));
            addStack.Children.Add(Btn("+ Clock", 217, 119, 6, (_, __) => AddElement("Clock"), "Add a live ticking Clock element"));
            addStack.Children.Add(Btn("+ Timer", 217, 119, 6, (_, __) => AddElement("Timer"), "Add a live Countdown / Stopwatch Timer element"));
            DockPanel.SetDock(addStack, Dock.Top);
            leftDock.Children.Add(addStack);

            // One-click Pre-Styled Boxes & Text Shelf
            var styledExpander = new Expander
            {
                Header = new TextBlock
                {
                    Text = "✨ Styled Boxes & Text",
                    FontSize = 10.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252))
                },
                IsExpanded = true,
                Margin = new Thickness(0, 0, 0, 6),
                Foreground = System.Windows.Media.Brushes.White
            };
            var styledScroll = new ScrollViewer
            {
                MaxHeight = 168,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Margin = new Thickness(0, 4, 0, 0)
            };
            var styledStack = new StackPanel();

            Button MakeSwatchBtn(string label, string bgHex, string fgHex, string borderHex, string presetKey, string tip)
            {
                var bgCol = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(bgHex);
                var fgCol = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(fgHex);
                var bdCol = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(borderHex);
                var b = new Button
                {
                    Content = label,
                    Height = 22,
                    Padding = new Thickness(6, 0, 6, 0),
                    Margin = new Thickness(0, 0, 4, 4),
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Background = new SolidColorBrush(bgCol),
                    Foreground = new SolidColorBrush(fgCol),
                    BorderBrush = new SolidColorBrush(bdCol),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    ToolTip = tip
                };
                b.Click += (_, __) => AddStyledElementPreset(presetKey);
                return b;
            }

            styledStack.Children.Add(new TextBlock { Text = "BOXES (1-CLICK)", FontSize = 9, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)), Margin = new Thickness(1, 0, 0, 3) });
            var boxSwatches = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
            boxSwatches.Children.Add(MakeSwatchBtn("Glass Dark", "#0F172A", "#E2E8F0", "#38BDF8", "BoxGlassDark", "Dark gradient glass card with cyan border & shadow"));
            boxSwatches.Children.Add(MakeSwatchBtn("News Red", "#B91C1C", "#FFFFFF", "#FCA5A5", "BoxNewsRed", "Broadcast crimson gradient box"));
            boxSwatches.Children.Add(MakeSwatchBtn("Royal Blue", "#1D4ED8", "#FFFFFF", "#7DD3FC", "BoxRoyalBlue", "Broadcast royal blue card with cyan border"));
            boxSwatches.Children.Add(MakeSwatchBtn("Gold VIP", "#451A03", "#FDE047", "#F59E0B", "BoxGoldVip", "Award / VIP dark gold card with gold border"));
            boxSwatches.Children.Add(MakeSwatchBtn("Neon Pill", "#312E81", "#E0E7FF", "#A78BFA", "BoxNeonPill", "Rounded purple gradient pill box"));
            boxSwatches.Children.Add(MakeSwatchBtn("Clean White", "#F1F5F9", "#0F172A", "#94A3B8", "BoxCleanWhite", "Bright clean white broadcast card"));
            boxSwatches.Children.Add(MakeSwatchBtn("Accent Bar", "#0284C7", "#FFFFFF", "#38BDF8", "BoxAccentBar", "Vertical cyan lower-third accent strip"));
            boxSwatches.Children.Add(MakeSwatchBtn("Frosted", "#1E293B", "#CBD5E1", "#64748B", "BoxFrosted", "Translucent dark backdrop box"));
            styledStack.Children.Add(boxSwatches);

            styledStack.Children.Add(new TextBlock { Text = "TEXT (1-CLICK)", FontSize = 9, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)), Margin = new Thickness(1, 2, 0, 3) });
            var txtSwatches = new WrapPanel();
            txtSwatches.Children.Add(MakeSwatchBtn("Headline", "#1E293B", "#FFFFFF", "#64748B", "TextHeadline", "56pt bold white headline with outline & shadow"));
            txtSwatches.Children.Add(MakeSwatchBtn("Speaker", "#0F172A", "#FFFFFF", "#38BDF8", "TextSpeaker", "42pt bold speaker name with drop shadow"));
            txtSwatches.Children.Add(MakeSwatchBtn("Subtitle", "#0F172A", "#7DD3FC", "#334155", "TextSubtitle", "26pt sky-blue subtitle / speaker role"));
            txtSwatches.Children.Add(MakeSwatchBtn("BREAKING", "#DC2626", "#FFFFFF", "#FCA5A5", "TextBreakingTag", "Bold white BREAKING pill tag on red background"));
            txtSwatches.Children.Add(MakeSwatchBtn("Gold Title", "#451A03", "#FDE047", "#F59E0B", "TextGoldTitle", "48pt bold gold title with dark outline & shadow"));
            txtSwatches.Children.Add(MakeSwatchBtn("Caption", "#0B1120", "#F8FAFC", "#475569", "TextCaption", "Centered live caption bar with dark backdrop"));
            txtSwatches.Children.Add(MakeSwatchBtn("📍 Location", "#0F172A", "#F8FAFC", "#38BDF8", "TextLocation", "Location pill with pin icon & cyan border"));
            txtSwatches.Children.Add(MakeSwatchBtn("@Handle", "#052E16", "#4ADE80", "#22C55E", "TextHandle", "Social media handle in bright emerald"));
            styledStack.Children.Add(txtSwatches);

            styledScroll.Content = styledStack;
            styledExpander.Content = styledScroll;
            DockPanel.SetDock(styledExpander, Dock.Top);
            leftDock.Children.Add(styledExpander);

            var alignStack = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            alignStack.Children.Add(Btn("⫷L", 51, 65, 85, (_, __) => AlignSelected("Left"), "Align Left edges (selected elements or to canvas)"));
            alignStack.Children.Add(Btn("⫼C", 51, 65, 85, (_, __) => AlignSelected("CenterH"), "Align Horizontal Centers"));
            alignStack.Children.Add(Btn("⫸R", 51, 65, 85, (_, __) => AlignSelected("Right"), "Align Right edges"));
            alignStack.Children.Add(Btn("⫯T", 51, 65, 85, (_, __) => AlignSelected("Top"), "Align Top edges"));
            alignStack.Children.Add(Btn("⫰M", 51, 65, 85, (_, __) => AlignSelected("CenterV"), "Align Vertical Middles"));
            alignStack.Children.Add(Btn("⫱B", 51, 65, 85, (_, __) => AlignSelected("Bottom"), "Align Bottom edges"));
            alignStack.Children.Add(Btn("⇔H", 71, 85, 105, (_, __) => DistributeSelected(true), "Distribute evenly Horizontally (3+ selected)"));
            alignStack.Children.Add(Btn("⇕V", 71, 85, 105, (_, __) => DistributeSelected(false), "Distribute evenly Vertically (3+ selected)"));
            alignStack.Children.Add(Btn("⊞Grp", 30, 64, 175, (_, __) => GroupSelectedElements(), "Group selected elements together (Ctrl+G)"));
            alignStack.Children.Add(Btn("⊟Ung", 71, 85, 105, (_, __) => UngroupSelectedElements(), "Ungroup selected elements (Ctrl+Shift+G)"));
            DockPanel.SetDock(alignStack, Dock.Top);
            leftDock.Children.Add(alignStack);

            var layerBtns = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            layerBtns.Children.Add(Btn("All", 14, 116, 144, (_, __) => SelectAllElements(), "Select all elements on this page (Ctrl+A)"));
            layerBtns.Children.Add(Btn("▲", 51, 65, 85, (_, __) => MoveLayer(1), "Bring selected layer forward (up in Z-order)"));
            layerBtns.Children.Add(Btn("▼", 51, 65, 85, (_, __) => MoveLayer(-1), "Send selected layer backward (down in Z-order)"));
            layerBtns.Children.Add(Btn("⧉", 51, 65, 85, (_, __) => DuplicateLayer(), "Duplicate selected element(s) (Ctrl+D)"));
            layerBtns.Children.Add(Btn("👁", 51, 65, 85, (_, __) => ToggleLayerVisibility(), "Show / hide selected element(s)"));
            layerBtns.Children.Add(Btn("✕", 127, 29, 29, (_, __) => DeleteLayer(), "Delete selected element(s) (Del)"));
            DockPanel.SetDock(layerBtns, Dock.Bottom);
            leftDock.Children.Add(layerBtns);

            _lstLayers = new ListBox
            {
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(12, 16, 25)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(45, 58, 84)),
                FontSize = 11.5,
                SelectionMode = SelectionMode.Extended,
                AllowDrop = true,
                ToolTip = "Drag layers up or down to rearrange Z-order (Ctrl/Shift+Click to multi-select)"
            };
            _lstLayers.PreviewMouseLeftButtonDown += Layers_PreviewMouseLeftButtonDown;
            _lstLayers.PreviewMouseMove += Layers_PreviewMouseMove;
            _lstLayers.DragOver += Layers_DragOver;
            _lstLayers.DragLeave += Layers_DragLeave;
            _lstLayers.Drop += Layers_Drop;
            _lstLayers.SelectionChanged += (_, __) =>
            {
                if (_updatingUi) return;
                _selectedIndices.Clear();
                foreach (var obj in _lstLayers.SelectedItems)
                {
                    if (obj is ListBoxItem lbi && lbi.Tag is int idx && idx >= 0 && idx < CurrentPage.Elements.Count)
                    {
                        _selectedIndices.Add(idx);
                        string gid = CurrentPage.Elements[idx].GroupId;
                        if (!string.IsNullOrWhiteSpace(gid))
                        {
                            for (int gi = 0; gi < CurrentPage.Elements.Count; gi++)
                                if (string.Equals(CurrentPage.Elements[gi].GroupId, gid, StringComparison.Ordinal))
                                    _selectedIndices.Add(gi);
                        }
                    }
                }
                _selectedElementIdx = _selectedIndices.Count > 0 ? _selectedIndices.OrderByDescending(i => i).First() : -1;
                // Highlight all groupmates in the list box too
                _updatingUi = true;
                foreach (var obj in _lstLayers.Items)
                {
                    if (obj is ListBoxItem lbi && lbi.Tag is int idx)
                        lbi.IsSelected = _selectedIndices.Contains(idx);
                }
                _updatingUi = false;
                RedrawSelectionOverlay();
                BuildInspector();
            };
            _lstLayers.PreviewMouseRightButtonDown += Layers_MouseRightButtonDown;
            leftDock.Children.Add(_lstLayers);
            leftCard.Child = leftDock;
            Grid.SetColumn(leftCard, 0);
            body.Children.Add(leftCard);

            // CENTER: Interactive 16:9 Canvas (or tall vertically-scrollable canvas for Roller pages)
            _canvasHolder = new Border
            {
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(10, 13, 20)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(45, 58, 84)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6)
            };
            _canvasViewbox = new Viewbox { Stretch = Stretch.Uniform, Margin = new Thickness(8) };
            _canvasScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(8)
            };
            _stage = new Grid { Width = CanvasW, Height = CanvasH, ClipToBounds = true, Background = BuildCheckerBrush(), HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
            _imgLiveBg = new System.Windows.Controls.Image { Width = CanvasW, Height = CanvasH, Stretch = Stretch.Fill, IsHitTestVisible = false, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Top };
            _imgRollerTestBack = new System.Windows.Controls.Image { Width = CanvasW, Height = CanvasH, Stretch = Stretch.Fill, IsHitTestVisible = false, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Top };
            _imgRender = new System.Windows.Controls.Image { Width = CanvasW, Height = CanvasH, Stretch = Stretch.Fill, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Top };
            _imgRollerTestFront = new System.Windows.Controls.Image { Width = CanvasW, Height = CanvasH, Stretch = Stretch.Fill, IsHitTestVisible = false, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Top };
            _overlayCanvas = new Canvas { Width = CanvasW, Height = CanvasH, Background = System.Windows.Media.Brushes.Transparent, VerticalAlignment = VerticalAlignment.Top };
            _overlayCanvas.MouseLeftButtonDown += Canvas_MouseDown;
            _overlayCanvas.MouseMove += Canvas_MouseMove;
            _overlayCanvas.MouseLeftButtonUp += Canvas_MouseUp;
            _overlayCanvas.MouseRightButtonUp += Canvas_MouseRightButtonUp;
            _overlayCanvas.LostMouseCapture += (_, __) =>
            {
                _isDragging = false;
                _isResizing = false;
                _didDragMove = false;
                _isMarqueeSelecting = false;
                _snapGuideX = null;
                _snapGuideY = null;
                _dragOrigins.Clear();
            };
            _stage.Children.Add(_imgLiveBg);
            _stage.Children.Add(_imgRollerTestBack);
            _stage.Children.Add(_imgRender);
            _stage.Children.Add(_imgRollerTestFront);
            _stage.Children.Add(_overlayCanvas);
            _canvasViewbox.Child = _stage;
            _canvasHolder.Child = _canvasViewbox;
            Grid.SetColumn(_canvasHolder, 2);
            body.Children.Add(_canvasHolder);

            // RIGHT: Properties Inspector
            var rightCard = new Border { Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 29, 44)), CornerRadius = new CornerRadius(6), Padding = new Thickness(10) };
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            _inspectorPanel = new StackPanel();
            scroll.Content = _inspectorPanel;
            rightCard.Child = scroll;
            Grid.SetColumn(rightCard, 4);
            body.Children.Add(rightCard);

            // BOTTOM: Visual Page Thumbnail Strip (single-click to select, double-click to toggle ON AIR)
            var thumbCard = new Border
            {
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(18, 24, 38)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(45, 58, 84)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 5, 6, 5),
                Margin = new Thickness(0, 8, 0, 0),
                Height = 114
            };
            var thumbScroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            _pnlPageThumbs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            thumbScroll.Content = _pnlPageThumbs;
            thumbCard.Child = thumbScroll;
            DockPanel.SetDock(thumbCard, Dock.Bottom);
            root.Children.Add(thumbCard);

            _timelinePanel = new LocalCgTimelinePanel(
                () => CurrentPage,
                () => SelectedElement,
                idx =>
                {
                    _selectedElementIdx = idx;
                    _selectedIndices.Clear();
                    if (idx >= 0) _selectedIndices.Add(idx);
                    RefreshAll(false);
                },
                scrubMs =>
                {
                    _timelineScrubMs = scrubMs;
                    SyncInspectorFromTimelineScrub();
                    QueueFastPreviewRender();
                    RedrawSelectionOverlay();
                },
                () =>
                {
                    PushUndoSnapshot();
                    LocalCgStore.SavePages(_pages);
                    _onPageChanged(CurrentPage, _pageIndex);
                });
            DockPanel.SetDock(_timelinePanel, Dock.Bottom);
            root.Children.Add(_timelinePanel);

            root.Children.Add(body);
            Content = root;

            PreviewKeyDown += OnDesignerKeyDown;
            Action onBrandKitChanged = () => Dispatcher.BeginInvoke(() =>
            {
                _pageThumbCache.Clear();
                RefreshAll(false);
            });
            LocalCgBrandKitStore.BrandKitChanged += onBrandKitChanged;
            Closed += (_, __) =>
            {
                LocalCgBrandKitStore.BrandKitChanged -= onBrandKitChanged;
                _livePgmTimer?.Stop();
                _testAnimTimer?.Stop();
                _liveCommitTimer?.Stop();
                _timelinePanel?.StopPlayback();
                _gifPreviewTimer?.Stop();
            };
            _lastSavedUndoState = CaptureUndoStateJson();
            UpdateUndoRedoButtons();
            RefreshPageDropdown();
            _selectedElementIdx = CurrentPage.Elements.Count > 0 ? CurrentPage.Elements.Count - 1 : -1;
            UpdateOnAirButton();
            RefreshAll(false);
        }

        private string CaptureUndoStateJson()
        {
            return JsonSerializer.Serialize(_pages);
        }

        private void PushUndoSnapshot()
        {
            try
            {
                string snap = CaptureUndoStateJson();
                if (snap == _lastSavedUndoState) return;
                if (!string.IsNullOrEmpty(_lastSavedUndoState))
                {
                    _undoStack.Push(_lastSavedUndoState);
                    if (_undoStack.Count > 50)
                    {
                        var trimmed = _undoStack.Take(50).Reverse().ToList();
                        _undoStack.Clear();
                        foreach (var s in trimmed) _undoStack.Push(s);
                    }
                }
                _lastSavedUndoState = snap;
                _redoStack.Clear();
                UpdateUndoRedoButtons();
            }
            catch { }
        }

        private void PerformUndo()
        {
            if (_undoStack.Count == 0) return;
            try
            {
                string cur = CaptureUndoStateJson();
                _redoStack.Push(cur);
                string prev = _undoStack.Pop();
                RestoreFromSnapshot(prev);
                _lastSavedUndoState = prev;
                UpdateUndoRedoButtons();
            }
            catch { }
        }

        private void PerformRedo()
        {
            if (_redoStack.Count == 0) return;
            try
            {
                string cur = CaptureUndoStateJson();
                _undoStack.Push(cur);
                string next = _redoStack.Pop();
                RestoreFromSnapshot(next);
                _lastSavedUndoState = next;
                UpdateUndoRedoButtons();
            }
            catch { }
        }

        private void RestoreFromSnapshot(string json)
        {
            var restored = JsonSerializer.Deserialize<List<CgPage>>(json);
            if (restored == null || restored.Count == 0) return;
            _pages.Clear();
            _pages.AddRange(restored);
            _pageIndex = Math.Clamp(_pageIndex, 0, _pages.Count - 1);
            _selectedIndices.Clear();
            _selectedElementIdx = CurrentPage.Elements.Count > 0 ? Math.Min(Math.Max(0, _selectedElementIdx), CurrentPage.Elements.Count - 1) : -1;
            if (_selectedElementIdx >= 0) _selectedIndices.Add(_selectedElementIdx);
            RefreshPageDropdown();
            RefreshAll(true, recordUndo: false);
        }

        private void UpdateUndoRedoButtons()
        {
            if (_btnUndo != null) _btnUndo.Opacity = _undoStack.Count > 0 ? 1.0 : 0.45;
            if (_btnRedo != null) _btnRedo.Opacity = _redoStack.Count > 0 ? 1.0 : 0.45;
        }

        private void SetLivePgmBackgroundEnabled(bool enabled)
        {
            if (!enabled)
            {
                _livePgmTimer?.Stop();
                _imgLiveBg.Visibility = Visibility.Collapsed;
                _imgLiveBg.Source = null;
                return;
            }
            _imgLiveBg.Visibility = Visibility.Visible;
            if (_livePgmTimer == null)
            {
                _livePgmTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(66) };
                _livePgmTimer.Tick += (_, __) =>
                {
                    try
                    {
                        var src = _getLivePgmPreview?.Invoke();
                        if (src != null) _imgLiveBg.Source = src;
                    }
                    catch { }
                };
            }
            try
            {
                var src = _getLivePgmPreview?.Invoke();
                if (src != null) _imgLiveBg.Source = src;
            }
            catch { }
            _livePgmTimer.Start();
        }

        private static DrawingBrush BuildCheckerBrush()
        {
            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(new SolidColorBrush(System.Windows.Media.Color.FromRgb(26, 30, 42)), null, new RectangleGeometry(new Rect(0, 0, 24, 24))));
            group.Children.Add(new GeometryDrawing(new SolidColorBrush(System.Windows.Media.Color.FromRgb(36, 42, 58)), null, new RectangleGeometry(new Rect(0, 0, 12, 12))));
            group.Children.Add(new GeometryDrawing(new SolidColorBrush(System.Windows.Media.Color.FromRgb(36, 42, 58)), null, new RectangleGeometry(new Rect(12, 12, 12, 12))));
            return new DrawingBrush(group) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 24, 24), ViewportUnits = BrushMappingMode.Absolute };
        }

        public void SyncExternalOnAirState()
        {
            RefreshPageDropdown();
            UpdateOnAirButton();
            RefreshPageThumbnailStrip(rebuildActiveThumb: false);
        }

        private void UpdateOnAirButton()
        {
            bool on = _getPageOnAir(CurrentPage.Id);
            int total = _getOnAirCount();
            string extra = total > 1 || (!on && total > 0) ? $" ({total} live)" : "";
            _btnOnAir.Content = on ? $"● PAGE: ON AIR{extra}" : $"PAGE: OFF{extra}";
            _btnOnAir.Background = new SolidColorBrush(on
                ? System.Windows.Media.Color.FromRgb(46, 125, 50)
                : System.Windows.Media.Color.FromRgb(66, 66, 66));
            _btnAllOff.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_btnRollerPause != null)
            {
                bool testRunning = _testAnimTimer != null && _testAnimTimer.IsEnabled && CurrentPage.IsScrollingPage;
                bool paused = testRunning ? _testRollerPaused : (_getRollerPaused?.Invoke(CurrentPage.Id) ?? false);
                _btnRollerPause.Content = paused ? "▶ Resume" : "⏸ Pause";
                _btnRollerPause.Background = new SolidColorBrush(paused
                    ? System.Windows.Media.Color.FromRgb(22, 163, 74)
                    : System.Windows.Media.Color.FromRgb(217, 119, 6));
            }
        }

        private void RefreshPageDropdown()
        {
            _updatingUi = true;
            _cmbPages.Items.Clear();
            foreach (var p in _pages)
            {
                bool live = _getPageOnAir(p.Id);
                _cmbPages.Items.Add(live ? $"● {p.Name}" : p.Name);
            }
            _cmbPages.SelectedIndex = Math.Clamp(_pageIndex, 0, Math.Max(0, _pages.Count - 1));
            _updatingUi = false;
        }

        private void RefreshAll(bool notifyLive, bool recordUndo = true)
        {
            _updatingUi = true;
            _selectedIndices.RemoveWhere(i => i < 0 || i >= CurrentPage.Elements.Count);
            if (_selectedIndices.Count == 0 && _selectedElementIdx >= 0 && _selectedElementIdx < CurrentPage.Elements.Count)
                _selectedIndices.Add(_selectedElementIdx);
            _lstLayers.Items.Clear();
            for (int i = CurrentPage.Elements.Count - 1; i >= 0; i--)
            {
                var el = CurrentPage.Elements[i];
                string icon = el.Kind switch
                {
                    "Rect" => "▭",
                    "Ellipse" => "◯",
                    "Triangle" => "▲",
                    "Star" => "★",
                    "Polygon" => "⬠",
                    "Line" => "━",
                    "Badge" => "●",
                    "ProgressBar" => "▬",
                    "Image" => "🖼",
                    "Clock" => "🕒",
                    "Timer" => "⏱",
                    _ => "T"
                };
                string pin = (CurrentPage.IsScrollingPage && el.StayStaticOnRoller) ? "  📌" : "";
                string stepTag = CurrentPage.IsMultiPage ? (el.StepIndex < 0 ? "  [ALL]" : $"  [S{el.StepIndex + 1}]") : "";
                string grp = string.IsNullOrWhiteSpace(el.GroupId) ? "" : "  ⊞";
                string vis = el.Visible ? "" : " (hidden)";
                bool activeInStep = LocalCgRenderer.IsElementVisibleForActiveStep(CurrentPage, el);
                _lstLayers.Items.Add(new ListBoxItem
                {
                    Content = $"{icon}  {el.Name}{stepTag}{grp}{pin}{vis}",
                    Tag = i,
                    Opacity = activeInStep ? 1.0 : 0.45,
                    IsSelected = _selectedIndices.Contains(i)
                });
            }
            if (_cmbPageType != null)
                _cmbPageType.SelectedItem = CurrentPage.IsRoller ? "Roller" : CurrentPage.IsCrawl ? "Crawl" : CurrentPage.IsMultiPage ? "MultiPage" : "Standard";
            if (_txtRollerSpeed != null)
                _txtRollerSpeed.Text = ((int)Math.Round(Math.Clamp(CurrentPage.RollerSpeedPxPerSec > 0 ? CurrentPage.RollerSpeedPxPerSec : 90, 20, 400))).ToString();
            if (_txtRollerHeight != null)
                _txtRollerHeight.Text = Math.Clamp(CurrentPage.RollerHeightPx > 0 ? CurrentPage.RollerHeightPx : 2160, 1080, 12000).ToString();
            if (_txtCrawlWidth != null)
                _txtCrawlWidth.Text = Math.Clamp(CurrentPage.CrawlWidthPx > 0 ? CurrentPage.CrawlWidthPx : 3840, 1920, 16000).ToString();
            if (_chkRollerLoop != null)
                _chkRollerLoop.IsChecked = CurrentPage.RollerLoop;
            SyncPageTypeControls();
            if (_cmbAnimType != null)
                _cmbAnimType.SelectedItem = CgPage.AnimationTypes.Contains(CurrentPage.AnimationType) ? CurrentPage.AnimationType : "SlideLeft";
            if (_txtAnimMs != null)
                _txtAnimMs.Text = Math.Clamp(CurrentPage.AnimationDurationMs > 0 ? CurrentPage.AnimationDurationMs : 450, 150, 2000).ToString();
            _updatingUi = false;

            RenderCanvasPreview();
            RedrawSelectionOverlay();
            BuildInspector();
            _timelinePanel?.Refresh();
            SyncGifPreviewTimer();

            if (notifyLive)
            {
                if (recordUndo) PushUndoSnapshot();
                LocalCgStore.SavePages(_pages);
                _onPageChanged(CurrentPage, _pageIndex);
            }
            RefreshPageThumbnailStrip(rebuildActiveThumb: true);
        }

        private void UpdateActivePageThumbInPlace()
        {
            if (_pnlPageThumbs == null || _pages.Count == 0) return;
            var cur = CurrentPage;
            if (_pageThumbImages.TryGetValue(cur.Id, out var img))
            {
                using var tbmp = LocalCgRenderer.RenderPageScaled(cur, 192, 108);
                var src = LocalCgRenderer.ToWpfBitmapSource(tbmp);
                _pageThumbCache[cur.Id] = src;
                img.Source = src;
            }
        }

        private void RefreshPageThumbnailStrip(bool rebuildActiveThumb)
        {
            if (_pnlPageThumbs == null) return;
            if (rebuildActiveThumb && _pages.Count > 0)
            {
                var cur = CurrentPage;
                using var tbmp = LocalCgRenderer.RenderPageScaled(cur, 192, 108);
                _pageThumbCache[cur.Id] = LocalCgRenderer.ToWpfBitmapSource(tbmp);
            }

            _pnlPageThumbs.Children.Clear();
            _pageThumbImages.Clear();
            var checker = BuildCheckerBrush();
            for (int i = 0; i < _pages.Count; i++)
            {
                int pageIdx = i;
                var p = _pages[i];
                bool isSelected = pageIdx == _pageIndex;
                bool isLive = _getPageOnAir(p.Id);

                if (!_pageThumbCache.TryGetValue(p.Id, out var thumbSrc))
                {
                    using var tbmp = LocalCgRenderer.RenderPageScaled(p, 192, 108);
                    thumbSrc = LocalCgRenderer.ToWpfBitmapSource(tbmp);
                    _pageThumbCache[p.Id] = thumbSrc;
                }

                var defaultBorderBrush = new SolidColorBrush(isLive
                    ? System.Windows.Media.Color.FromRgb(34, 197, 94)
                    : isSelected
                        ? System.Windows.Media.Color.FromRgb(56, 189, 248)
                        : System.Windows.Media.Color.FromRgb(51, 65, 85));

                var card = new Border
                {
                    Width = 148,
                    Margin = new Thickness(0, 0, 7, 0),
                    Padding = new Thickness(3),
                    CornerRadius = new CornerRadius(5),
                    Background = new SolidColorBrush(isSelected
                        ? System.Windows.Media.Color.FromRgb(30, 41, 59)
                        : System.Windows.Media.Color.FromRgb(15, 20, 32)),
                    BorderBrush = defaultBorderBrush,
                    BorderThickness = new Thickness(isSelected || isLive ? 2 : 1),
                    Cursor = Cursors.Hand,
                    AllowDrop = true,
                    ToolTip = $"{p.Name}\nClick to edit • Double-click to toggle ON/OFF AIR • Drag to reorder"
                };

                var sp = new StackPanel();
                var imgGrid = new Grid { Width = 138, Height = 76, Background = checker, ClipToBounds = true };
                var thumbImg = new System.Windows.Controls.Image { Source = thumbSrc, Stretch = Stretch.Uniform };
                _pageThumbImages[p.Id] = thumbImg;
                imgGrid.Children.Add(thumbImg);

                if (isLive)
                {
                    imgGrid.Children.Add(new Border
                    {
                        Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(220, 22, 163, 74)),
                        CornerRadius = new CornerRadius(3),
                        Padding = new Thickness(4, 1, 4, 1),
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(3),
                        Child = new TextBlock { Text = "● LIVE", FontSize = 8.5, FontWeight = FontWeights.Black, Foreground = System.Windows.Media.Brushes.White }
                    });
                }
                if (p.IsRoller || p.IsCrawl)
                {
                    imgGrid.Children.Add(new Border
                    {
                        Background = new SolidColorBrush(p.IsCrawl
                            ? System.Windows.Media.Color.FromArgb(215, 124, 58, 237)
                            : System.Windows.Media.Color.FromArgb(215, 14, 116, 144)),
                        CornerRadius = new CornerRadius(3),
                        Padding = new Thickness(4, 1, 4, 1),
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(3),
                        Child = new TextBlock { Text = p.IsCrawl ? "↔ CRAWL" : "🎞 ROLL", FontSize = 8, FontWeight = FontWeights.Bold, Foreground = System.Windows.Media.Brushes.White }
                    });
                }

                sp.Children.Add(imgGrid);
                sp.Children.Add(new TextBlock
                {
                    Text = $"{pageIdx + 1}. {p.Name}",
                    FontSize = 9.5,
                    FontWeight = isSelected ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = isSelected ? System.Windows.Media.Brushes.White : System.Windows.Media.Brushes.LightGray,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(2, 2, 2, 0)
                });
                card.Child = sp;

                card.MouseLeftButtonDown += (_, e) =>
                {
                    _thumbDragStart = e.GetPosition(this);
                    _thumbDragSourceIdx = pageIdx;
                    if (e.ClickCount >= 2)
                    {
                        _thumbDragSourceIdx = -1;
                        _pageIndex = pageIdx;
                        _setPageOnAir(p.Id, !_getPageOnAir(p.Id));
                        RefreshPageDropdown();
                        UpdateOnAirButton();
                        RefreshAll(false);
                        return;
                    }
                    if (_pageIndex != pageIdx)
                    {
                        _pageIndex = pageIdx;
                        _selectedElementIdx = CurrentPage.Elements.Count > 0 ? 0 : -1;
                        _selectedIndices.Clear();
                        if (_selectedElementIdx >= 0) _selectedIndices.Add(_selectedElementIdx);
                        RefreshPageDropdown();
                        UpdateOnAirButton();
                        RefreshAll(true, recordUndo: false);
                    }
                };
                card.MouseMove += (_, e) =>
                {
                    if (e.LeftButton != MouseButtonState.Pressed || _thumbDragSourceIdx != pageIdx) return;
                    var pos = e.GetPosition(this);
                    if (Math.Abs(pos.X - _thumbDragStart.X) > 8 || Math.Abs(pos.Y - _thumbDragStart.Y) > 8)
                    {
                        int srcIdx = _thumbDragSourceIdx;
                        _thumbDragSourceIdx = -1;
                        DragDrop.DoDragDrop(card, new DataObject("LocalCgPageIndex", srcIdx), DragDropEffects.Move);
                    }
                };
                card.DragOver += (_, e) =>
                {
                    if (e.Data.GetDataPresent("LocalCgPageIndex"))
                    {
                        e.Effects = DragDropEffects.Move;
                        card.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(250, 204, 21));
                    }
                    else e.Effects = DragDropEffects.None;
                    e.Handled = true;
                };
                card.DragLeave += (_, __) => card.BorderBrush = defaultBorderBrush;
                card.Drop += (_, e) =>
                {
                    card.BorderBrush = defaultBorderBrush;
                    if (!e.Data.GetDataPresent("LocalCgPageIndex")) return;
                    int srcIdx = (int)e.Data.GetData("LocalCgPageIndex");
                    int dstIdx = pageIdx;
                    if (srcIdx < 0 || srcIdx >= _pages.Count || dstIdx < 0 || dstIdx >= _pages.Count || srcIdx == dstIdx) return;
                    var moved = _pages[srcIdx];
                    _pages.RemoveAt(srcIdx);
                    _pages.Insert(dstIdx, moved);
                    _pageIndex = dstIdx;
                    RefreshPageDropdown();
                    UpdateOnAirButton();
                    RefreshAll(true);
                    e.Handled = true;
                };
                _pnlPageThumbs.Children.Add(card);
            }
        }

        private void UpdateCanvasDimensions(bool force16x9Test = false)
        {
            if (_stage == null || _canvasHolder == null) return;
            bool scrollable = CurrentPage.IsScrollingPage && !force16x9Test;
            double cw = scrollable ? EffectiveCanvasW : CanvasW;
            double ch = scrollable ? EffectiveCanvasH : CanvasH;

            if (scrollable)
            {
                if (!ReferenceEquals(_canvasHolder.Child, _canvasScroll))
                {
                    _canvasViewbox.Child = null;
                    _canvasScroll.Content = _stage;
                    _canvasHolder.Child = _canvasScroll;
                }
                _stage.HorizontalAlignment = CurrentPage.IsCrawl ? System.Windows.HorizontalAlignment.Left : System.Windows.HorizontalAlignment.Center;
            }
            else
            {
                if (!ReferenceEquals(_canvasHolder.Child, _canvasViewbox))
                {
                    _canvasScroll.Content = null;
                    _canvasViewbox.Child = _stage;
                    _canvasHolder.Child = _canvasViewbox;
                }
                _stage.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
            }

            _stage.Width = cw;
            _stage.Height = ch;
            _overlayCanvas.Width = cw;
            _overlayCanvas.Height = ch;
            if (!force16x9Test)
            {
                _imgRender.Width = cw;
                _imgRender.Height = ch;
            }
        }

        private void SyncGifPreviewTimer()
        {
            bool needLiveAnim = _pages.Count > 0 && (CurrentPage.HasAnimatedGif || CurrentPage.HasFlareEffect);
            if (needLiveAnim)
            {
                if (_gifPreviewTimer == null)
                {
                    _gifPreviewTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
                    _gifPreviewTimer.Tick += (_, __) =>
                    {
                        if ((_testAnimTimer != null && _testAnimTimer.IsEnabled) || _isDragging || _isResizing || _isMarqueeSelecting) return;
                        if (_pages.Count == 0 || (!CurrentPage.HasAnimatedGif && !CurrentPage.HasFlareEffect))
                        {
                            _gifPreviewTimer?.Stop();
                            return;
                        }
                        QueueFastPreviewRender();
                    };
                }
                if (!_gifPreviewTimer.IsEnabled) _gifPreviewTimer.Start();
            }
            else
            {
                _gifPreviewTimer?.Stop();
            }
        }

        private void RenderCanvasPreview()
        {
            int dw = EffectiveDesignWidth;
            int dh = EffectiveDesignHeight;
            int cw = Math.Max((int)CanvasW, (int)Math.Round(dw * Scale));
            int ch = Math.Max((int)CanvasH, (int)Math.Round(dh * Scale));
            var pageToDraw = (_timelineScrubMs.HasValue && CurrentPage.HasTimeline)
                ? LocalCgTimeline.BuildEvaluatedPage(CurrentPage, _timelineScrubMs.Value)
                : CurrentPage;
            using var bmp = LocalCgRenderer.RenderPageScaled(pageToDraw, cw, ch, dh, dw);
            _imgRender.Source = LocalCgRenderer.ToWpfBitmapSource(bmp);
        }

        private void QueueFastPreviewRender()
        {
            if (_previewRenderQueued) return;
            _previewRenderQueued = true;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, new Action(() =>
            {
                _previewRenderQueued = false;
                RenderCanvasPreview();
            }));
        }

        private void ScheduleLiveCommit()
        {
            if (_liveCommitTimer == null)
            {
                _liveCommitTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
                _liveCommitTimer.Tick += (_, __) => FlushLiveCommit();
            }
            _liveCommitTimer.Stop();
            _liveCommitTimer.Start();
        }

        private void FlushLiveCommit()
        {
            if (_liveCommitTimer != null && _liveCommitTimer.IsEnabled)
                _liveCommitTimer.Stop();
            PushUndoSnapshot();
            LocalCgStore.SavePages(_pages);
            _onPageChanged(CurrentPage, _pageIndex);
            UpdateActivePageThumbInPlace();
        }

        private void SyncPageTypeControls()
        {
            bool scrolling = CurrentPage.IsScrollingPage;
            bool multi = CurrentPage.IsMultiPage;
            if (_pnlStandardAnim != null) _pnlStandardAnim.Visibility = scrolling ? Visibility.Collapsed : Visibility.Visible;
            if (_pnlRollerControls != null) _pnlRollerControls.Visibility = scrolling ? Visibility.Visible : Visibility.Collapsed;
            if (_pnlRollerHeightBox != null) _pnlRollerHeightBox.Visibility = CurrentPage.IsRoller ? Visibility.Visible : Visibility.Collapsed;
            if (_pnlCrawlWidthBox != null) _pnlCrawlWidthBox.Visibility = CurrentPage.IsCrawl ? Visibility.Visible : Visibility.Collapsed;
            if (_pnlMultiPageControls != null)
            {
                _pnlMultiPageControls.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
                if (multi && _pnlMultiPageStepTabs != null)
                {
                    int stepCount = Math.Clamp(CurrentPage.MultiPageStepCount, 2, 10);
                    int active = Math.Clamp(CurrentPage.ActiveStepIndex, 0, stepCount - 1);
                    CurrentPage.MultiPageStepCount = stepCount;
                    CurrentPage.ActiveStepIndex = active;
                    _pnlMultiPageStepTabs.Children.Clear();
                    for (int s = 0; s < stepCount; s++)
                    {
                        int stepIdx = s;
                        bool isCur = stepIdx == active;
                        var b = new Button
                        {
                            Content = $"{stepIdx + 1}",
                            MinWidth = 26,
                            Height = 28,
                            Padding = new Thickness(6, 0, 6, 0),
                            Margin = new Thickness(0, 0, 3, 4),
                            FontSize = 11,
                            FontWeight = isCur ? FontWeights.Black : FontWeights.SemiBold,
                            Background = new SolidColorBrush(isCur ? System.Windows.Media.Color.FromRgb(22, 163, 74) : System.Windows.Media.Color.FromRgb(51, 65, 85)),
                            Foreground = System.Windows.Media.Brushes.White,
                            BorderThickness = new Thickness(0),
                            Cursor = Cursors.Hand,
                            ToolTip = $"Edit {CurrentPage.GetStepLabel(stepIdx)}"
                        };
                        b.Click += (_, __) => SwitchMultiPageStep(stepIdx);
                        _pnlMultiPageStepTabs.Children.Add(b);
                    }
                }
            }
            UpdateCanvasDimensions();
        }

        private void SwitchMultiPageStep(int targetStep)
        {
            if (!CurrentPage.IsMultiPage) return;
            int stepCount = Math.Clamp(CurrentPage.MultiPageStepCount, 2, 10);
            int next = Math.Clamp(targetStep, 0, stepCount - 1);
            if (next == CurrentPage.ActiveStepIndex) return;
            CurrentPage.ActiveStepIndex = next;
            _selectedIndices.Clear();
            _selectedElementIdx = -1;
            for (int i = CurrentPage.Elements.Count - 1; i >= 0; i--)
            {
                if (LocalCgRenderer.IsElementVisibleForActiveStep(CurrentPage, CurrentPage.Elements[i]))
                {
                    _selectedElementIdx = i;
                    _selectedIndices.Add(i);
                    break;
                }
            }
            RefreshAll(true);
        }

        private void AddMultiPageStep()
        {
            if (!CurrentPage.IsMultiPage) return;
            int stepCount = Math.Clamp(CurrentPage.MultiPageStepCount, 2, 10);
            if (stepCount >= 10) return;
            CurrentPage.MultiPageStepCount = stepCount + 1;
            CurrentPage.ActiveStepIndex = stepCount;
            RefreshAll(true);
        }

        private void RemoveMultiPageStep()
        {
            if (!CurrentPage.IsMultiPage) return;
            int stepCount = Math.Clamp(CurrentPage.MultiPageStepCount, 2, 10);
            if (stepCount <= 2) return;
            int removedIdx = stepCount - 1;
            foreach (var el in CurrentPage.Elements)
            {
                if (el.StepIndex >= removedIdx) el.StepIndex = removedIdx - 1;
            }
            CurrentPage.MultiPageStepCount = stepCount - 1;
            CurrentPage.ActiveStepIndex = Math.Clamp(CurrentPage.ActiveStepIndex, 0, CurrentPage.MultiPageStepCount - 1);
            RefreshAll(true);
        }

        private void StopTestAnimIfRunning()
        {
            if (_testAnimTimer != null && _testAnimTimer.IsEnabled)
            {
                _testAnimTimer.Stop();
                _imgRender.Opacity = 1.0;
                _imgRender.RenderTransform = Transform.Identity;
                _imgRender.Clip = null;
                _imgRender.Width = CanvasW;
                _imgRender.Height = CanvasH;
                _imgRender.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
                _imgRender.VerticalAlignment = VerticalAlignment.Stretch;
                _imgRollerTestBack.Visibility = Visibility.Collapsed;
                _imgRollerTestFront.Visibility = Visibility.Collapsed;
                UpdateCanvasDimensions(force16x9Test: false);
            }
        }

        private void RunTestAnimation()
        {
            if (CurrentPage.HasTimeline && _timelinePanel != null)
            {
                if (_timelinePanel.IsPlaying)
                    _timelinePanel.StopPlayback();
                else
                    _timelinePanel.StartPlaybackFromZero();
                return;
            }

            if (_testAnimTimer != null && _testAnimTimer.IsEnabled)
            {
                _testAnimTimer.Stop();
                _imgRender.Opacity = 1.0;
                _imgRender.RenderTransform = Transform.Identity;
                _imgRender.Clip = null;
                _imgRender.Width = CanvasW;
                _imgRender.Height = CanvasH;
                _imgRender.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
                _imgRender.VerticalAlignment = VerticalAlignment.Stretch;
                _imgRollerTestBack.Visibility = Visibility.Collapsed;
                _imgRollerTestFront.Visibility = Visibility.Collapsed;
                UpdateCanvasDimensions(force16x9Test: false);
                RenderCanvasPreview();
                return;
            }

            if (CurrentPage.IsCrawl)
            {
                UpdateCanvasDimensions(force16x9Test: true);
                var (backBmp, frontBmp) = LocalCgRenderer.RenderRollerStaticLayers(CurrentPage);
                if (backBmp != null) { using (backBmp) _imgRollerTestBack.Source = LocalCgRenderer.ToWpfBitmapSource(backBmp); _imgRollerTestBack.Visibility = Visibility.Visible; }
                else _imgRollerTestBack.Visibility = Visibility.Collapsed;
                if (frontBmp != null) { using (frontBmp) _imgRollerTestFront.Source = LocalCgRenderer.ToWpfBitmapSource(frontBmp); _imgRollerTestFront.Visibility = Visibility.Visible; }
                else _imgRollerTestFront.Visibility = Visibility.Collapsed;

                using var stripBmp = LocalCgRenderer.RenderCrawlStrip(CurrentPage);
                int stripW = stripBmp.Width;
                _imgRender.Source = LocalCgRenderer.ToWpfBitmapSource(stripBmp);
                _imgRender.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
                _imgRender.VerticalAlignment = VerticalAlignment.Top;
                _imgRender.Width = stripW * Scale;
                _imgRender.Height = CanvasH;
                _imgRender.Opacity = 1.0;
                _imgRender.Clip = null;

                double speed = Math.Clamp(CurrentPage.RollerSpeedPxPerSec > 0 ? CurrentPage.RollerSpeedPxPerSec : 90, 20, 400);
                double travel = 1920.0 + stripW;
                _testRollerPaused = false;
                _testRollerPausedAtTicks = 0;
                _testRollerPausedAccumTicks = 0;
                long crawlStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                _testAnimTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
                _testAnimTimer.Tick += (_, __) =>
                {
                    long now = System.Diagnostics.Stopwatch.GetTimestamp();
                    long effNow = _testRollerPaused ? _testRollerPausedAtTicks : now;
                    double elapsedSec = Math.Max(0.0, (effNow - crawlStartTicks - _testRollerPausedAccumTicks) / (double)System.Diagnostics.Stopwatch.Frequency);
                    double dist = elapsedSec * speed;
                    if (dist >= travel)
                    {
                        if (CurrentPage.RollerLoop)
                        {
                            dist %= travel;
                        }
                        else
                        {
                            _testAnimTimer?.Stop();
                            _imgRender.RenderTransform = Transform.Identity;
                            _imgRender.Width = CanvasW;
                            _imgRender.Height = CanvasH;
                            _imgRender.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
                            _imgRender.VerticalAlignment = VerticalAlignment.Stretch;
                            _imgRollerTestBack.Visibility = Visibility.Collapsed;
                            _imgRollerTestFront.Visibility = Visibility.Collapsed;
                            UpdateCanvasDimensions(force16x9Test: false);
                            RenderCanvasPreview();
                            return;
                        }
                    }
                    double offsetX = (1920.0 - dist) * Scale;
                    _imgRender.RenderTransform = new TranslateTransform(offsetX, 0);
                };
                _testAnimTimer.Start();
                return;
            }

            if (CurrentPage.IsRoller)
            {
                UpdateCanvasDimensions(force16x9Test: true);
                var (backBmp, frontBmp) = LocalCgRenderer.RenderRollerStaticLayers(CurrentPage);
                if (backBmp != null) { using (backBmp) _imgRollerTestBack.Source = LocalCgRenderer.ToWpfBitmapSource(backBmp); _imgRollerTestBack.Visibility = Visibility.Visible; }
                else _imgRollerTestBack.Visibility = Visibility.Collapsed;
                if (frontBmp != null) { using (frontBmp) _imgRollerTestFront.Source = LocalCgRenderer.ToWpfBitmapSource(frontBmp); _imgRollerTestFront.Visibility = Visibility.Visible; }
                else _imgRollerTestFront.Visibility = Visibility.Collapsed;

                using var stripBmp = LocalCgRenderer.RenderRollerStrip(CurrentPage);
                int stripH = stripBmp.Height;
                _imgRender.Source = LocalCgRenderer.ToWpfBitmapSource(stripBmp);
                _imgRender.VerticalAlignment = VerticalAlignment.Top;
                _imgRender.Height = stripH * Scale;
                _imgRender.Opacity = 1.0;
                _imgRender.Clip = null;

                double speed = Math.Clamp(CurrentPage.RollerSpeedPxPerSec > 0 ? CurrentPage.RollerSpeedPxPerSec : 90, 20, 400);
                double travel = 1080.0 + stripH;
                _testRollerPaused = false;
                _testRollerPausedAtTicks = 0;
                _testRollerPausedAccumTicks = 0;
                long rollerStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                _testAnimTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
                _testAnimTimer.Tick += (_, __) =>
                {
                    long now = System.Diagnostics.Stopwatch.GetTimestamp();
                    long effNow = _testRollerPaused ? _testRollerPausedAtTicks : now;
                    double elapsedSec = Math.Max(0.0, (effNow - rollerStartTicks - _testRollerPausedAccumTicks) / (double)System.Diagnostics.Stopwatch.Frequency);
                    double dist = elapsedSec * speed;
                    if (dist >= travel)
                    {
                        if (CurrentPage.RollerLoop)
                        {
                            dist %= travel;
                        }
                        else
                        {
                            _testAnimTimer?.Stop();
                            _imgRender.RenderTransform = Transform.Identity;
                            _imgRender.Height = CanvasH;
                            _imgRender.VerticalAlignment = VerticalAlignment.Stretch;
                            _imgRollerTestBack.Visibility = Visibility.Collapsed;
                            _imgRollerTestFront.Visibility = Visibility.Collapsed;
                            UpdateCanvasDimensions(force16x9Test: false);
                            RenderCanvasPreview();
                            return;
                        }
                    }
                    double offsetY = (1080.0 - dist) * Scale;
                    _imgRender.RenderTransform = new TranslateTransform(0, offsetY);
                };
                _testAnimTimer.Start();
                return;
            }

            string anim = CurrentPage.AnimationType ?? "SlideLeft";
            int durMs = Math.Clamp(CurrentPage.AnimationDurationMs > 0 ? CurrentPage.AnimationDurationMs : 450, 150, 2000);
            if (string.Equals(anim, "None", StringComparison.OrdinalIgnoreCase))
            {
                _imgRender.Opacity = 1.0;
                _imgRender.RenderTransform = Transform.Identity;
                _imgRender.Clip = null;
                return;
            }

            long startTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            _testAnimTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _testAnimTimer.Tick += (_, __) =>
            {
                double elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - startTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                double t = Math.Clamp(elapsedMs / durMs, 0.0, 1.0);
                double p = 1.0 - Math.Pow(1.0 - t, 3.0); // cubic ease-out

                _imgRender.Opacity = 1.0;
                _imgRender.RenderTransform = Transform.Identity;
                _imgRender.Clip = null;

                switch (anim)
                {
                    case "Fade":
                        _imgRender.Opacity = p;
                        break;
                    case "SlideLeft":
                        _imgRender.Opacity = p;
                        _imgRender.RenderTransform = new TranslateTransform(-(1.0 - p) * (CanvasW * 0.25), 0);
                        break;
                    case "SlideRight":
                        _imgRender.Opacity = p;
                        _imgRender.RenderTransform = new TranslateTransform((1.0 - p) * (CanvasW * 0.25), 0);
                        break;
                    case "SlideUp":
                        _imgRender.Opacity = p;
                        _imgRender.RenderTransform = new TranslateTransform(0, (1.0 - p) * (CanvasH * 0.25));
                        break;
                    case "SlideDown":
                        _imgRender.Opacity = p;
                        _imgRender.RenderTransform = new TranslateTransform(0, -(1.0 - p) * (CanvasH * 0.25));
                        break;
                    case "WipeLeft":
                        _imgRender.Clip = new RectangleGeometry(new Rect(0, 0, CanvasW * p, CanvasH));
                        break;
                    case "WipeRight":
                        double w = CanvasW * p;
                        _imgRender.Clip = new RectangleGeometry(new Rect(CanvasW - w, 0, w, CanvasH));
                        break;
                    case "ZoomIn":
                        double sc = 0.82 + 0.18 * p;
                        _imgRender.Opacity = p;
                        _imgRender.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
                        _imgRender.RenderTransform = new ScaleTransform(sc, sc);
                        break;
                }

                if (t >= 1.0)
                {
                    _testAnimTimer?.Stop();
                    _imgRender.Opacity = 1.0;
                    _imgRender.RenderTransform = Transform.Identity;
                    _imgRender.Clip = null;
                }
            };
            _testAnimTimer.Start();
        }

        private void SelectAllElements()
        {
            _selectedIndices.Clear();
            for (int i = 0; i < CurrentPage.Elements.Count; i++)
                _selectedIndices.Add(i);
            _selectedElementIdx = CurrentPage.Elements.Count > 0 ? 0 : -1;
            RefreshAll(false);
        }

        private void ApplyTimelineAwareGeometryEdit(CgElement el, Action<CgElement> mutate)
        {
            if (_timelineScrubMs.HasValue && CurrentPage.HasTimeline && el.HasKeyframes)
            {
                var pose = LocalCgTimeline.EvaluatePose(el, _timelineScrubMs.Value);
                el.X = pose.X;
                el.Y = pose.Y;
                el.W = pose.W;
                el.H = pose.H;
                el.RotationDeg = pose.RotationDeg;
                el.Opacity = pose.Opacity;
            }
            mutate(el);
            if (_timelineScrubMs.HasValue && CurrentPage.HasTimeline && el.HasKeyframes)
            {
                _timelinePanel?.UpsertKeyframeAtPlayhead(el);
            }
            else
            {
                _timelinePanel?.RecordAutoKeyIfEnabled(el);
            }
        }

        private (double X, double Y, double W, double H, double Rot, double Opacity) GetDisplayedGeometry(CgElement el)
        {
            if (_timelineScrubMs.HasValue && CurrentPage.HasTimeline && el.HasKeyframes)
            {
                var pose = LocalCgTimeline.EvaluatePose(el, _timelineScrubMs.Value);
                return (pose.X, pose.Y, pose.W, pose.H, pose.RotationDeg, pose.Opacity);
            }
            return (el.X, el.Y, el.W, el.H, el.RotationDeg, el.Opacity);
        }

        private static (double X, double Y) RotatePointAround(double px, double py, double cx, double cy, double deg)
        {
            if (Math.Abs(deg) <= 0.05) return (px, py);
            double rad = deg * Math.PI / 180.0;
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);
            double dx = px - cx;
            double dy = py - cy;
            return (cx + dx * cos - dy * sin, cy + dx * sin + dy * cos);
        }

        private void RedrawSelectionOverlay()
        {
            _overlayCanvas.Children.Clear();

            if (_chkSafeGuides.IsChecked == true)
            {
                // Action Safe (90%) & Title Safe (80%) on Screen 1
                DrawSafeRect(0.05, System.Windows.Media.Color.FromArgb(70, 148, 163, 184));
                DrawSafeRect(0.10, System.Windows.Media.Color.FromArgb(95, 56, 189, 248));
            }

            if (CurrentPage.IsRoller)
            {
                // Draw horizontal screen-height markers every 1080 px down the tall Roller canvas
                int dh = EffectiveDesignHeight;
                for (int sy = 1080; sy < dh; sy += 1080)
                {
                    double cy = sy * Scale;
                    var sepLine = new System.Windows.Shapes.Line
                    {
                        X1 = 0, Y1 = cy, X2 = CanvasW, Y2 = cy,
                        Stroke = new SolidColorBrush(System.Windows.Media.Color.FromArgb(140, 56, 189, 248)),
                        StrokeThickness = 1,
                        StrokeDashArray = new DoubleCollection { 6, 4 },
                        IsHitTestVisible = false
                    };
                    _overlayCanvas.Children.Add(sepLine);
                    var lbl = new TextBlock
                    {
                        Text = $"Screen {(sy / 1080) + 1} (Y={sy})",
                        FontSize = 9.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(System.Windows.Media.Color.FromArgb(190, 125, 211, 252)),
                        IsHitTestVisible = false
                    };
                    Canvas.SetLeft(lbl, 8);
                    Canvas.SetTop(lbl, cy + 3);
                    _overlayCanvas.Children.Add(lbl);
                }
            }
            else if (CurrentPage.IsCrawl)
            {
                // Draw vertical screen-width markers every 1920 px across the wide Crawl canvas
                int dw = EffectiveDesignWidth;
                for (int sx = 1920; sx < dw; sx += 1920)
                {
                    double cx = sx * Scale;
                    var sepLine = new System.Windows.Shapes.Line
                    {
                        X1 = cx, Y1 = 0, X2 = cx, Y2 = CanvasH,
                        Stroke = new SolidColorBrush(System.Windows.Media.Color.FromArgb(140, 196, 181, 253)),
                        StrokeThickness = 1,
                        StrokeDashArray = new DoubleCollection { 6, 4 },
                        IsHitTestVisible = false
                    };
                    _overlayCanvas.Children.Add(sepLine);
                    var lbl = new TextBlock
                    {
                        Text = $"Screen {(sx / 1920) + 1} (X={sx})",
                        FontSize = 9.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(System.Windows.Media.Color.FromArgb(190, 196, 181, 253)),
                        IsHitTestVisible = false
                    };
                    Canvas.SetLeft(lbl, cx + 6);
                    Canvas.SetTop(lbl, 8);
                    _overlayCanvas.Children.Add(lbl);
                }
            }

            if (_isDrawingShape)
            {
                DrawShapeModeOverlay();
                return;
            }

            // Ensure _selectedIndices stays in sync with _selectedElementIdx
            _selectedIndices.RemoveWhere(i => i < 0 || i >= CurrentPage.Elements.Count);
            if (_selectedIndices.Count == 0 && _selectedElementIdx >= 0 && _selectedElementIdx < CurrentPage.Elements.Count)
                _selectedIndices.Add(_selectedElementIdx);

            if (_selectedIndices.Count == 0) return;

            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (int idx in _selectedIndices)
            {
                var el = CurrentPage.Elements[idx];
                var (ex, ey, ew, eh, erot, _) = GetDisplayedGeometry(el);
                double rx = ex * Scale;
                double ry = ey * Scale;
                double rw = Math.Max(8, ew * Scale);
                double rh = Math.Max(8, eh * Scale);

                if (rx < minX) minX = rx;
                if (ry < minY) minY = ry;
                if (rx + rw > maxX) maxX = rx + rw;
                if (ry + rh > maxY) maxY = ry + rh;

                var selRect = new System.Windows.Shapes.Rectangle
                {
                    Width = rw, Height = rh,
                    Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)),
                    StrokeThickness = _selectedIndices.Count > 1 ? 1.2 : 1.8,
                    StrokeDashArray = new DoubleCollection { 4, 2 },
                    IsHitTestVisible = false
                };
                if (Math.Abs(erot) > 0.05)
                    selRect.RenderTransform = new RotateTransform(erot, rw * 0.5, rh * 0.5);
                Canvas.SetLeft(selRect, rx);
                Canvas.SetTop(selRect, ry);
                _overlayCanvas.Children.Add(selRect);
            }

            if (_selectedIndices.Count > 1)
            {
                // Group bounding box (gold) showing all elements move together
                var grpRect = new System.Windows.Shapes.Rectangle
                {
                    Width = Math.Max(8, maxX - minX + 6),
                    Height = Math.Max(8, maxY - minY + 6),
                    Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(250, 204, 21)),
                    StrokeThickness = 2.0,
                    StrokeDashArray = new DoubleCollection { 6, 3 },
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(grpRect, minX - 3);
                Canvas.SetTop(grpRect, minY - 3);
                _overlayCanvas.Children.Add(grpRect);
            }
            else if (SelectedElement is CgElement single)
            {
                var (ex, ey, ew, eh, erot, _) = GetDisplayedGeometry(single);
                double rx = ex * Scale;
                double ry = ey * Scale;
                double rw = Math.Max(8, ew * Scale);
                double rh = Math.Max(8, eh * Scale);
                var (hx, hy) = RotatePointAround(rx + rw, ry + rh, rx + rw * 0.5, ry + rh * 0.5, erot);
                var handle = new System.Windows.Shapes.Rectangle
                {
                    Width = 10, Height = 10,
                    Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)),
                    Stroke = System.Windows.Media.Brushes.White,
                    StrokeThickness = 1,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(handle, hx - 5);
                Canvas.SetTop(handle, hy - 5);
                _overlayCanvas.Children.Add(handle);
            }

            if (_snapGuideX.HasValue)
            {
                var lineX = new System.Windows.Shapes.Line
                {
                    X1 = _snapGuideX.Value * Scale, Y1 = 0,
                    X2 = _snapGuideX.Value * Scale, Y2 = CanvasH,
                    Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(244, 114, 182)),
                    StrokeThickness = 1.2,
                    StrokeDashArray = new DoubleCollection { 4, 2 },
                    IsHitTestVisible = false
                };
                _overlayCanvas.Children.Add(lineX);
            }
            if (_snapGuideY.HasValue)
            {
                var lineY = new System.Windows.Shapes.Line
                {
                    X1 = 0, Y1 = _snapGuideY.Value * Scale,
                    X2 = CanvasW, Y2 = _snapGuideY.Value * Scale,
                    Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(244, 114, 182)),
                    StrokeThickness = 1.2,
                    StrokeDashArray = new DoubleCollection { 4, 2 },
                    IsHitTestVisible = false
                };
                _overlayCanvas.Children.Add(lineY);
            }

            if (_isMarqueeSelecting)
            {
                double mx = Math.Min(_marqueeStart.X, _marqueeCurrent.X);
                double my = Math.Min(_marqueeStart.Y, _marqueeCurrent.Y);
                double mw = Math.Abs(_marqueeCurrent.X - _marqueeStart.X);
                double mh = Math.Abs(_marqueeCurrent.Y - _marqueeStart.Y);
                if (mw > 1 || mh > 1)
                {
                    var marquee = new System.Windows.Shapes.Rectangle
                    {
                        Width = Math.Max(2, mw),
                        Height = Math.Max(2, mh),
                        Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(45, 56, 189, 248)),
                        Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)),
                        StrokeThickness = 1.5,
                        StrokeDashArray = new DoubleCollection { 4, 2 },
                        IsHitTestVisible = false
                    };
                    Canvas.SetLeft(marquee, mx);
                    Canvas.SetTop(marquee, my);
                    _overlayCanvas.Children.Add(marquee);
                }
            }

            if (_isEditingPolygonPoints && SelectedElement is CgElement polyEl && polyEl.Kind == "Polygon")
            {
                DrawEditPolygonPointsOverlay(polyEl);
            }
            else if (_isEditingPolygonPoints)
            {
                _isEditingPolygonPoints = false;
            }
        }

        private static List<System.Windows.Point> GetPolygonLocalPoints(CgElement el)
        {
            var pts = new List<System.Windows.Point>();
            if (!string.IsNullOrWhiteSpace(el.PathPoints))
            {
                foreach (var pair in el.PathPoints.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    var xy = pair.Split(',');
                    if (xy.Length == 2 &&
                        double.TryParse(xy[0].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double nx) &&
                        double.TryParse(xy[1].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double ny))
                    {
                        pts.Add(new System.Windows.Point(el.X + nx * Math.Max(8.0, el.W), el.Y + ny * Math.Max(8.0, el.H)));
                    }
                }
            }
            return pts;
        }

        private List<System.Windows.Point> GetPolygonScreenPoints(CgElement el, List<System.Windows.Point> localPts)
        {
            double cx = el.X + el.W * 0.5;
            double cy = el.Y + el.H * 0.5;
            var screen = new List<System.Windows.Point>(localPts.Count);
            foreach (var p in localPts)
            {
                var (rx, ry) = RotatePointAround(p.X, p.Y, cx, cy, el.RotationDeg);
                screen.Add(new System.Windows.Point(rx * Scale, ry * Scale));
            }
            return screen;
        }

        private static void ApplyPolygonLocalPoints(CgElement el, List<System.Windows.Point> localPts)
        {
            if (localPts.Count < 3) return;
            double minX = localPts.Min(p => p.X);
            double minY = localPts.Min(p => p.Y);
            double maxX = localPts.Max(p => p.X);
            double maxY = localPts.Max(p => p.Y);
            double w = Math.Max(16.0, maxX - minX);
            double h = Math.Max(16.0, maxY - minY);

            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < localPts.Count; i++)
            {
                double nx = Math.Clamp((localPts[i].X - minX) / w, 0.0, 1.0);
                double ny = Math.Clamp((localPts[i].Y - minY) / h, 0.0, 1.0);
                if (i > 0) sb.Append(';');
                sb.Append(nx.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture));
                sb.Append(',');
                sb.Append(ny.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture));
            }

            el.X = Math.Round(minX, 1);
            el.Y = Math.Round(minY, 1);
            el.W = Math.Round(w, 1);
            el.H = Math.Round(h, 1);
            el.PathPoints = sb.ToString();
        }

        private void ToggleEditPolygonPoints()
        {
            if (SelectedElement is not CgElement el || el.Kind != "Polygon")
            {
                _isEditingPolygonPoints = false;
                return;
            }
            if (_isDrawingShape) CancelDrawShapeMode();
            _isEditingPolygonPoints = !_isEditingPolygonPoints;
            _draggingPolyVertexIdx = -1;
            _selectedIndices.Clear();
            if (_selectedElementIdx >= 0) _selectedIndices.Add(_selectedElementIdx);
            RedrawSelectionOverlay();
            BuildInspector();
        }

        private void DrawEditPolygonPointsOverlay(CgElement el)
        {
            var localPts = GetPolygonLocalPoints(el);
            if (localPts.Count < 3) return;
            var screenPts = GetPolygonScreenPoints(el, localPts);

            var banner = new Border
            {
                Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(220, 15, 23, 42)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(250, 204, 21)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 3, 8, 3),
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = $"✎ EDIT POINTS ({localPts.Count} pts): Drag yellow dots • Click cyan '+' to insert • Right-click dot to delete • Shift = 45° snap • Esc = Done",
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(253, 224, 71))
                }
            };
            Canvas.SetLeft(banner, 12);
            Canvas.SetTop(banner, 8);
            _overlayCanvas.Children.Add(banner);

            var outlinePts = new PointCollection();
            foreach (var sp in screenPts) outlinePts.Add(sp);
            _overlayCanvas.Children.Add(new System.Windows.Shapes.Polygon
            {
                Points = outlinePts,
                Fill = System.Windows.Media.Brushes.Transparent,
                Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)),
                StrokeThickness = 1.6,
                StrokeDashArray = new DoubleCollection { 4, 2 },
                IsHitTestVisible = false
            });

            for (int i = 0; i < screenPts.Count; i++)
            {
                var a = screenPts[i];
                var b = screenPts[(i + 1) % screenPts.Count];
                double mx = (a.X + b.X) * 0.5;
                double my = (a.Y + b.Y) * 0.5;
                var midDot = new System.Windows.Shapes.Ellipse
                {
                    Width = 9, Height = 9,
                    Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(190, 14, 165, 233)),
                    Stroke = System.Windows.Media.Brushes.White,
                    StrokeThickness = 1.0,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(midDot, mx - 4.5);
                Canvas.SetTop(midDot, my - 4.5);
                _overlayCanvas.Children.Add(midDot);
            }

            for (int i = 0; i < screenPts.Count; i++)
            {
                bool active = i == _draggingPolyVertexIdx;
                double r = active ? 7.0 : 5.5;
                var vDot = new System.Windows.Shapes.Ellipse
                {
                    Width = r * 2, Height = r * 2,
                    Fill = new SolidColorBrush(active
                        ? System.Windows.Media.Color.FromRgb(244, 114, 182)
                        : System.Windows.Media.Color.FromRgb(250, 204, 21)),
                    Stroke = System.Windows.Media.Brushes.White,
                    StrokeThickness = active ? 2.0 : 1.5,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(vDot, screenPts[i].X - r);
                Canvas.SetTop(vDot, screenPts[i].Y - r);
                _overlayCanvas.Children.Add(vDot);
            }
        }

        private void ToggleDrawShapeMode()
        {
            if (_isDrawingShape)
            {
                if (_drawShapePts.Count >= 3) FinishDrawShape();
                else CancelDrawShapeMode();
                return;
            }
            _isDrawingShape = true;
            _drawShapePts.Clear();
            _drawShapeCursorPt = null;
            _overlayCanvas.Cursor = Cursors.Cross;
            _btnDrawShape.Content = "✓ Finish Shape";
            _btnDrawShape.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 163, 74));
            RedrawSelectionOverlay();
        }

        private void CancelDrawShapeMode()
        {
            _isDrawingShape = false;
            _drawShapePts.Clear();
            _drawShapeCursorPt = null;
            _overlayCanvas.Cursor = Cursors.Arrow;
            _btnDrawShape.Content = "✏ Draw Shape";
            _btnDrawShape.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(190, 24, 93));
            RedrawSelectionOverlay();
        }

        private System.Windows.Point SnapDrawShapePoint(System.Windows.Point raw1080)
        {
            double x = Math.Clamp(raw1080.X, 0, EffectiveDesignWidth);
            double y = Math.Clamp(raw1080.Y, 0, EffectiveDesignHeight);
            if (_drawShapePts.Count > 0 && (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            {
                var prev = _drawShapePts[^1];
                double dx = x - prev.X;
                double dy = y - prev.Y;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist > 1.0)
                {
                    double ang = Math.Atan2(dy, dx);
                    double snappedAng = Math.Round(ang / (Math.PI / 4.0)) * (Math.PI / 4.0);
                    x = Math.Clamp(prev.X + Math.Cos(snappedAng) * dist, 0, EffectiveDesignWidth);
                    y = Math.Clamp(prev.Y + Math.Sin(snappedAng) * dist, 0, EffectiveDesignHeight);
                }
            }
            return new System.Windows.Point(Math.Round(x, 1), Math.Round(y, 1));
        }

        private void FinishDrawShape()
        {
            if (_drawShapePts.Count < 3)
            {
                CancelDrawShapeMode();
                return;
            }

            double minX = _drawShapePts.Min(p => p.X);
            double minY = _drawShapePts.Min(p => p.Y);
            double maxX = _drawShapePts.Max(p => p.X);
            double maxY = _drawShapePts.Max(p => p.Y);
            double w = Math.Max(16.0, maxX - minX);
            double h = Math.Max(16.0, maxY - minY);

            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < _drawShapePts.Count; i++)
            {
                double nx = Math.Clamp((_drawShapePts[i].X - minX) / w, 0.0, 1.0);
                double ny = Math.Clamp((_drawShapePts[i].Y - minY) / h, 0.0, 1.0);
                if (i > 0) sb.Append(';');
                sb.Append(nx.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture));
                sb.Append(',');
                sb.Append(ny.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture));
            }

            var existingNames = CurrentPage.Elements.Select(e => e.Name).ToList();
            string name = existingNames.Any(n => string.Equals(n, "Custom Shape", StringComparison.OrdinalIgnoreCase))
                ? MakeUniqueCopyName("Custom Shape", existingNames)
                : "Custom Shape";

            var el = new CgElement
            {
                Name = name,
                Kind = "Polygon",
                X = Math.Round(minX, 1),
                Y = Math.Round(minY, 1),
                W = Math.Round(w, 1),
                H = Math.Round(h, 1),
                FillHex = "#0EA5E9",
                GradientHex = "#1D4ED8",
                BorderHex = "#E0F2FE",
                BorderWidth = 2,
                DropShadow = true,
                Opacity = 1.0,
                PathPoints = sb.ToString()
            };

            CurrentPage.Elements.Add(el);
            _selectedIndices.Clear();
            _selectedElementIdx = CurrentPage.Elements.Count - 1;
            _selectedIndices.Add(_selectedElementIdx);
            CancelDrawShapeMode();
            RefreshAll(true);
        }

        private void DrawShapeModeOverlay()
        {
            // Floating instruction banner at top of canvas
            var banner = new Border
            {
                Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(220, 15, 23, 42)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(236, 72, 153)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 3, 8, 3),
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = $"✏ DRAW SHAPE ({_drawShapePts.Count} pts): Click to add • Shift = 45° snap • Click green start / Double-click / Enter = Finish • Right-click = Undo • Esc = Cancel",
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(249, 168, 212))
                }
            };
            Canvas.SetLeft(banner, 12);
            Canvas.SetTop(banner, 8);
            _overlayCanvas.Children.Add(banner);

            if (_drawShapePts.Count == 0) return;

            // Live translucent polygon preview (placed vertices + cursor)
            var polyPts = new PointCollection();
            foreach (var p in _drawShapePts)
                polyPts.Add(new System.Windows.Point(p.X * Scale, p.Y * Scale));
            if (_drawShapeCursorPt.HasValue)
                polyPts.Add(new System.Windows.Point(_drawShapeCursorPt.Value.X * Scale, _drawShapeCursorPt.Value.Y * Scale));

            if (polyPts.Count >= 3)
            {
                _overlayCanvas.Children.Add(new System.Windows.Shapes.Polygon
                {
                    Points = polyPts,
                    Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(75, 56, 189, 248)),
                    Stroke = System.Windows.Media.Brushes.Transparent,
                    IsHitTestVisible = false
                });
            }

            // Solid edges between placed points
            if (_drawShapePts.Count >= 2)
            {
                var linePts = new PointCollection();
                foreach (var p in _drawShapePts)
                    linePts.Add(new System.Windows.Point(p.X * Scale, p.Y * Scale));
                _overlayCanvas.Children.Add(new System.Windows.Shapes.Polyline
                {
                    Points = linePts,
                    Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)),
                    StrokeThickness = 2.0,
                    IsHitTestVisible = false
                });
            }

            // Dashed rubber-band line from last vertex to cursor
            if (_drawShapeCursorPt.HasValue)
            {
                var last = _drawShapePts[^1];
                var cur = _drawShapeCursorPt.Value;
                _overlayCanvas.Children.Add(new System.Windows.Shapes.Line
                {
                    X1 = last.X * Scale, Y1 = last.Y * Scale,
                    X2 = cur.X * Scale, Y2 = cur.Y * Scale,
                    Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(244, 114, 182)),
                    StrokeThickness = 1.6,
                    StrokeDashArray = new DoubleCollection { 4, 3 },
                    IsHitTestVisible = false
                });
            }

            // Vertex dots (first dot glows emerald when >= 3 points to signal click-to-close)
            bool canClose = _drawShapePts.Count >= 3;
            bool hoverStart = false;
            if (canClose && _drawShapeCursorPt.HasValue)
            {
                double dx = (_drawShapeCursorPt.Value.X - _drawShapePts[0].X) * Scale;
                double dy = (_drawShapeCursorPt.Value.Y - _drawShapePts[0].Y) * Scale;
                hoverStart = (dx * dx + dy * dy) <= 14.0 * 14.0;
            }

            for (int i = 0; i < _drawShapePts.Count; i++)
            {
                bool isFirst = i == 0 && canClose;
                double r = isFirst ? (hoverStart ? 7.5 : 6.0) : 4.5;
                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = r * 2, Height = r * 2,
                    Fill = new SolidColorBrush(isFirst ? System.Windows.Media.Color.FromRgb(34, 197, 94) : System.Windows.Media.Color.FromRgb(56, 189, 248)),
                    Stroke = System.Windows.Media.Brushes.White,
                    StrokeThickness = isFirst ? 2.0 : 1.2,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(dot, _drawShapePts[i].X * Scale - r);
                Canvas.SetTop(dot, _drawShapePts[i].Y * Scale - r);
                _overlayCanvas.Children.Add(dot);
            }
        }

        private void DrawSafeRect(double marginFrac, System.Windows.Media.Color color)
        {
            var r = new System.Windows.Shapes.Rectangle
            {
                Width = CanvasW * (1.0 - 2 * marginFrac),
                Height = CanvasH * (1.0 - 2 * marginFrac),
                Stroke = new SolidColorBrush(color),
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 5, 5 },
                IsHitTestVisible = false
            };
            Canvas.SetLeft(r, CanvasW * marginFrac);
            Canvas.SetTop(r, CanvasH * marginFrac);
            _overlayCanvas.Children.Add(r);
        }

        private void Canvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_timelinePanel != null && _timelinePanel.IsPlaying)
                _timelinePanel.PausePlayback();

            var pt = e.GetPosition(_overlayCanvas);

            if (_isDrawingShape)
            {
                var p1080 = SnapDrawShapePoint(new System.Windows.Point(pt.X / Scale, pt.Y / Scale));
                if (_drawShapePts.Count >= 3)
                {
                    double dx = (p1080.X - _drawShapePts[0].X) * Scale;
                    double dy = (p1080.Y - _drawShapePts[0].Y) * Scale;
                    if (e.ClickCount >= 2 || (dx * dx + dy * dy) <= 14.0 * 14.0)
                    {
                        FinishDrawShape();
                        e.Handled = true;
                        return;
                    }
                }
                _drawShapePts.Add(p1080);
                _drawShapeCursorPt = p1080;
                RedrawSelectionOverlay();
                e.Handled = true;
                return;
            }

            if (_isEditingPolygonPoints && SelectedElement is CgElement polyEdit && polyEdit.Kind == "Polygon")
            {
                var localPts = GetPolygonLocalPoints(polyEdit);
                var screenPts = GetPolygonScreenPoints(polyEdit, localPts);

                for (int i = 0; i < screenPts.Count; i++)
                {
                    double dx = pt.X - screenPts[i].X;
                    double dy = pt.Y - screenPts[i].Y;
                    if (dx * dx + dy * dy <= 12.0 * 12.0)
                    {
                        _draggingPolyVertexIdx = i;
                        _editPolyLocalPts = localPts;
                        _editPolyPivot = new System.Windows.Point(polyEdit.X + polyEdit.W * 0.5, polyEdit.Y + polyEdit.H * 0.5);
                        _overlayCanvas.CaptureMouse();
                        RedrawSelectionOverlay();
                        e.Handled = true;
                        return;
                    }
                }

                for (int i = 0; i < screenPts.Count; i++)
                {
                    var a = screenPts[i];
                    var b = screenPts[(i + 1) % screenPts.Count];
                    double mx = (a.X + b.X) * 0.5;
                    double my = (a.Y + b.Y) * 0.5;
                    if ((pt.X - mx) * (pt.X - mx) + (pt.Y - my) * (pt.Y - my) <= 10.0 * 10.0)
                    {
                        var la = localPts[i];
                        var lb = localPts[(i + 1) % localPts.Count];
                        localPts.Insert(i + 1, new System.Windows.Point((la.X + lb.X) * 0.5, (la.Y + lb.Y) * 0.5));
                        ApplyPolygonLocalPoints(polyEdit, localPts);
                        _draggingPolyVertexIdx = i + 1;
                        _editPolyLocalPts = localPts;
                        _editPolyPivot = new System.Windows.Point(polyEdit.X + polyEdit.W * 0.5, polyEdit.Y + polyEdit.H * 0.5);
                        _overlayCanvas.CaptureMouse();
                        QueueFastPreviewRender();
                        RedrawSelectionOverlay();
                        e.Handled = true;
                        return;
                    }
                }

                _isEditingPolygonPoints = false;
                BuildInspector();
            }
            bool toggleMod = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
            _didDragMove = false;

            // Check resize handle when a single element is selected
            if (_selectedIndices.Count <= 1 && SelectedElement is CgElement sel)
            {
                var (ex, ey, ew, eh, erot, _) = GetDisplayedGeometry(sel);
                double rx = ex * Scale;
                double ry = ey * Scale;
                double rw = Math.Max(8, ew * Scale);
                double rh = Math.Max(8, eh * Scale);
                var (hx, hy) = RotatePointAround(rx + rw, ry + rh, rx + rw * 0.5, ry + rh * 0.5, erot);
                if (Math.Abs(pt.X - hx) <= 12 && Math.Abs(pt.Y - hy) <= 12)
                {
                    _isResizing = true;
                    _dragStart = pt;
                    _origW = ew; _origH = eh;
                    _overlayCanvas.CaptureMouse();
                    return;
                }
            }

            // Hit-test topmost visible element (using displayed timeline pose when scrubbed).
            // Pass 1: exact bounds (skipping elements faded to near-zero opacity).
            // Pass 2: 10px tolerance pad for thin lines/bars/rotated edges.
            double px1080 = pt.X / Scale;
            double py1080 = pt.Y / Scale;
            int hit = -1;
            for (int pass = 0; pass < 2 && hit < 0; pass++)
            {
                double pad = pass == 0 ? 0.0 : 12.0;
                for (int i = CurrentPage.Elements.Count - 1; i >= 0; i--)
                {
                    var el = CurrentPage.Elements[i];
                    if (!el.Visible) continue;
                    if (!LocalCgRenderer.IsElementVisibleForActiveStep(CurrentPage, el)) continue;
                    var (ex, ey, ew, eh, erot, eop) = GetDisplayedGeometry(el);
                    if (pass == 0 && eop <= 0.02) continue;
                    var (lx, ly) = RotatePointAround(px1080, py1080, ex + ew * 0.5, ey + eh * 0.5, -erot);
                    if (lx >= ex - pad && lx <= ex + ew + pad && ly >= ey - pad && ly <= ey + eh + pad)
                    {
                        hit = i;
                        break;
                    }
                }
            }

            // If multiple elements are already selected and user clicks anywhere inside their group box (without Ctrl/Shift), drag all of them!
            bool clickedInsideGroup = false;
            if (!toggleMod && _selectedIndices.Count > 1)
            {
                double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                foreach (int idx in _selectedIndices)
                {
                    if (idx < 0 || idx >= CurrentPage.Elements.Count) continue;
                    var (ex, ey, ew, eh, _, _) = GetDisplayedGeometry(CurrentPage.Elements[idx]);
                    if (ex < minX) minX = ex;
                    if (ey < minY) minY = ey;
                    if (ex + ew > maxX) maxX = ex + ew;
                    if (ey + eh > maxY) maxY = ey + eh;
                }
                if ((hit >= 0 && _selectedIndices.Contains(hit)) ||
                    (px1080 >= minX && px1080 <= maxX && py1080 >= minY && py1080 <= maxY))
                {
                    clickedInsideGroup = true;
                }
            }

            if (toggleMod && hit >= 0)
            {
                string hitGid = CurrentPage.Elements[hit].GroupId;
                bool removing = _selectedIndices.Contains(hit);
                if (!string.IsNullOrWhiteSpace(hitGid))
                {
                    for (int gi = 0; gi < CurrentPage.Elements.Count; gi++)
                    {
                        if (string.Equals(CurrentPage.Elements[gi].GroupId, hitGid, StringComparison.Ordinal))
                        {
                            if (removing) _selectedIndices.Remove(gi);
                            else _selectedIndices.Add(gi);
                        }
                    }
                }
                else
                {
                    if (removing) _selectedIndices.Remove(hit);
                    else _selectedIndices.Add(hit);
                }
                _selectedElementIdx = _selectedIndices.Count > 0 ? _selectedIndices.OrderByDescending(i => i).First() : -1;
                RefreshAll(false);
                return;
            }

            // Clicking empty canvas starts a rubber-band marquee drag to multi-select items
            if (hit < 0 && !clickedInsideGroup)
            {
                _isMarqueeSelecting = true;
                _marqueeStart = pt;
                _marqueeCurrent = pt;
                _marqueeBaseSelection.Clear();
                if (toggleMod)
                {
                    foreach (int idx in _selectedIndices) _marqueeBaseSelection.Add(idx);
                }
                else
                {
                    _selectedIndices.Clear();
                    _selectedElementIdx = -1;
                }
                _overlayCanvas.CaptureMouse();
                RedrawSelectionOverlay();
                return;
            }

            if (!clickedInsideGroup)
            {
                _selectedIndices.Clear();
                _selectedElementIdx = hit;
                if (hit >= 0)
                {
                    _selectedIndices.Add(hit);
                    string gid = CurrentPage.Elements[hit].GroupId;
                    if (!string.IsNullOrWhiteSpace(gid))
                    {
                        for (int gi = 0; gi < CurrentPage.Elements.Count; gi++)
                        {
                            if (string.Equals(CurrentPage.Elements[gi].GroupId, gid, StringComparison.Ordinal))
                                _selectedIndices.Add(gi);
                        }
                    }
                }
            }

            if (_selectedIndices.Count > 0)
            {
                _isDragging = true;
                _dragStart = pt;
                _dragOrigins.Clear();
                foreach (int idx in _selectedIndices)
                {
                    if (idx >= 0 && idx < CurrentPage.Elements.Count)
                    {
                        var el = CurrentPage.Elements[idx];
                        var (ex, ey, _, _, _, _) = GetDisplayedGeometry(el);
                        _dragOrigins.Add((idx, ex, ey));
                    }
                }
                _overlayCanvas.CaptureMouse();
            }
            RefreshAll(false);
        }

        private void Canvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (_isDrawingShape)
            {
                var cur = e.GetPosition(_overlayCanvas);
                _drawShapeCursorPt = SnapDrawShapePoint(new System.Windows.Point(cur.X / Scale, cur.Y / Scale));
                RedrawSelectionOverlay();
                return;
            }

            if (_draggingPolyVertexIdx >= 0 && SelectedElement is CgElement polyDrag && polyDrag.Kind == "Polygon" && _draggingPolyVertexIdx < _editPolyLocalPts.Count)
            {
                var cur = e.GetPosition(_overlayCanvas);
                var (lx, ly) = RotatePointAround(cur.X / Scale, cur.Y / Scale, _editPolyPivot.X, _editPolyPivot.Y, -polyDrag.RotationDeg);
                lx = Math.Clamp(lx, 0, EffectiveDesignWidth);
                ly = Math.Clamp(ly, 0, EffectiveDesignHeight);
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 && _editPolyLocalPts.Count >= 2)
                {
                    var prev = _editPolyLocalPts[(_draggingPolyVertexIdx - 1 + _editPolyLocalPts.Count) % _editPolyLocalPts.Count];
                    double sdx = lx - prev.X, sdy = ly - prev.Y;
                    double dist = Math.Sqrt(sdx * sdx + sdy * sdy);
                    if (dist > 1.0)
                    {
                        double snappedAng = Math.Round(Math.Atan2(sdy, sdx) / (Math.PI / 4.0)) * (Math.PI / 4.0);
                        lx = Math.Clamp(prev.X + Math.Cos(snappedAng) * dist, 0, EffectiveDesignWidth);
                        ly = Math.Clamp(prev.Y + Math.Sin(snappedAng) * dist, 0, EffectiveDesignHeight);
                    }
                }
                _editPolyLocalPts[_draggingPolyVertexIdx] = new System.Windows.Point(Math.Round(lx, 1), Math.Round(ly, 1));
                ApplyPolygonLocalPoints(polyDrag, _editPolyLocalPts);
                QueueFastPreviewRender();
                RedrawSelectionOverlay();
                return;
            }

            if (!_isDragging && !_isResizing && !_isMarqueeSelecting) return;

            var pt = e.GetPosition(_overlayCanvas);

            if (_snapGuideX.HasValue)
            {
                var lineX = new System.Windows.Shapes.Line
                {
                    X1 = _snapGuideX.Value * Scale, Y1 = 0,
                    X2 = _snapGuideX.Value * Scale, Y2 = CanvasH,
                    Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(244, 114, 182)),
                    StrokeThickness = 1.2,
                    StrokeDashArray = new DoubleCollection { 4, 2 },
                    IsHitTestVisible = false
                };
                _overlayCanvas.Children.Add(lineX);
            }
            if (_snapGuideY.HasValue)
            {
                var lineY = new System.Windows.Shapes.Line
                {
                    X1 = 0, Y1 = _snapGuideY.Value * Scale,
                    X2 = CanvasW, Y2 = _snapGuideY.Value * Scale,
                    Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(244, 114, 182)),
                    StrokeThickness = 1.2,
                    StrokeDashArray = new DoubleCollection { 4, 2 },
                    IsHitTestVisible = false
                };
                _overlayCanvas.Children.Add(lineY);
            }

            if (_isMarqueeSelecting)
            {
                _marqueeCurrent = pt;
                double rx1 = Math.Min(_marqueeStart.X, _marqueeCurrent.X) / Scale;
                double ry1 = Math.Min(_marqueeStart.Y, _marqueeCurrent.Y) / Scale;
                double rx2 = Math.Max(_marqueeStart.X, _marqueeCurrent.X) / Scale;
                double ry2 = Math.Max(_marqueeStart.Y, _marqueeCurrent.Y) / Scale;

                _selectedIndices.Clear();
                foreach (int idx in _marqueeBaseSelection) _selectedIndices.Add(idx);
                for (int i = 0; i < CurrentPage.Elements.Count; i++)
                {
                    var el = CurrentPage.Elements[i];
                    if (!el.Visible) continue;
                    if (!LocalCgRenderer.IsElementVisibleForActiveStep(CurrentPage, el)) continue;
                    var (ex, ey, ew, eh, _, _) = GetDisplayedGeometry(el);
                    bool overlaps = ex < rx2 && (ex + ew) > rx1 && ey < ry2 && (ey + eh) > ry1;
                    if (overlaps) _selectedIndices.Add(i);
                }
                _selectedElementIdx = _selectedIndices.Count > 0 ? _selectedIndices.OrderByDescending(i => i).First() : -1;
                RedrawSelectionOverlay();
                return;
            }

            double dx = (pt.X - _dragStart.X) / Scale;
            double dy = (pt.Y - _dragStart.Y) / Scale;
            if (Math.Abs(pt.X - _dragStart.X) < 1.5 && Math.Abs(pt.Y - _dragStart.Y) < 1.5 && !_didDragMove)
                return;
            _didDragMove = true;

            if (_isDragging)
            {
                _snapGuideX = null;
                _snapGuideY = null;
                bool bypassSnap = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;

                double snapDx = dx;
                double snapDy = dy;

                if (!bypassSnap && _dragOrigins.Count > 0)
                {
                    // Compute dragged group bounding box at raw (dx, dy)
                    double gMinX = double.MaxValue, gMinY = double.MaxValue, gMaxX = double.MinValue, gMaxY = double.MinValue;
                    var draggedSet = new HashSet<int>();
                    foreach (var (idx, ox, oy) in _dragOrigins)
                    {
                        if (idx < 0 || idx >= CurrentPage.Elements.Count) continue;
                        draggedSet.Add(idx);
                        var el = CurrentPage.Elements[idx];
                        double nx = ox + dx, ny = oy + dy;
                        if (nx < gMinX) gMinX = nx;
                        if (ny < gMinY) gMinY = ny;
                        if (nx + el.W > gMaxX) gMaxX = nx + el.W;
                        if (ny + el.H > gMaxY) gMaxY = ny + el.H;
                    }
                    double gMidX = (gMinX + gMaxX) * 0.5;
                    double gMidY = (gMinY + gMaxY) * 0.5;

                    // Collect snap targets (canvas center, safe guides, and unselected elements' edges & centers)
                    var xTargets = new List<double> { 960.0, 96.0, 1824.0, 192.0, 1728.0 };
                    var yTargets = new List<double> { 540.0, 54.0, 1026.0, 108.0, 972.0 };
                    for (int i = 0; i < CurrentPage.Elements.Count; i++)
                    {
                        if (draggedSet.Contains(i)) continue;
                        var other = CurrentPage.Elements[i];
                        if (!other.Visible) continue;
                        xTargets.Add(other.X);
                        xTargets.Add(other.X + other.W * 0.5);
                        xTargets.Add(other.X + other.W);
                        yTargets.Add(other.Y);
                        yTargets.Add(other.Y + other.H * 0.5);
                        yTargets.Add(other.Y + other.H);
                    }

                    const double snapThreshold = 10.0;
                    double bestXDist = snapThreshold + 1;
                    foreach (double tx in xTargets)
                    {
                        foreach (double edge in new[] { gMinX, gMidX, gMaxX })
                        {
                            double dist = Math.Abs(tx - edge);
                            if (dist < bestXDist)
                            {
                                bestXDist = dist;
                                snapDx = dx + (tx - edge);
                                _snapGuideX = tx;
                            }
                        }
                    }

                    double bestYDist = snapThreshold + 1;
                    foreach (double ty in yTargets)
                    {
                        foreach (double edge in new[] { gMinY, gMidY, gMaxY })
                        {
                            double dist = Math.Abs(ty - edge);
                            if (dist < bestYDist)
                            {
                                bestYDist = dist;
                                snapDy = dy + (ty - edge);
                                _snapGuideY = ty;
                            }
                        }
                    }
                }

                int maxDesignW = EffectiveDesignWidth;
                int maxDesignH = EffectiveDesignHeight;
                foreach (var (idx, ox, oy) in _dragOrigins)
                {
                    if (idx < 0 || idx >= CurrentPage.Elements.Count) continue;
                    var el = CurrentPage.Elements[idx];
                    if (_timelineScrubMs.HasValue && CurrentPage.HasTimeline && el.HasKeyframes)
                    {
                        var curPose = LocalCgTimeline.EvaluatePose(el, _timelineScrubMs.Value);
                        el.W = curPose.W;
                        el.H = curPose.H;
                        el.RotationDeg = curPose.RotationDeg;
                        el.Opacity = curPose.Opacity;
                    }
                    el.X = Math.Round(Math.Clamp(ox + snapDx, -el.W + 20, maxDesignW - 20));
                    el.Y = Math.Round(Math.Clamp(oy + snapDy, -el.H + 20, maxDesignH - 20));
                    if (_timelineScrubMs.HasValue && CurrentPage.HasTimeline && el.HasKeyframes)
                        _timelinePanel?.UpsertKeyframeAtPlayhead(el);
                    else if (_timelineScrubMs.HasValue && el.HasKeyframes)
                        _timelinePanel?.RecordAutoKeyIfEnabled(el);
                }
            }
            else if (_isResizing && SelectedElement is CgElement el)
            {
                if (_timelineScrubMs.HasValue && CurrentPage.HasTimeline && el.HasKeyframes)
                {
                    var curPose = LocalCgTimeline.EvaluatePose(el, _timelineScrubMs.Value);
                    el.X = curPose.X;
                    el.Y = curPose.Y;
                    el.RotationDeg = curPose.RotationDeg;
                    el.Opacity = curPose.Opacity;
                }
                el.W = Math.Round(Math.Clamp(_origW + dx, 20, EffectiveDesignWidth));
                el.H = Math.Round(Math.Clamp(_origH + dy, 16, EffectiveDesignHeight));
                if (_timelineScrubMs.HasValue && CurrentPage.HasTimeline && el.HasKeyframes)
                    _timelinePanel?.UpsertKeyframeAtPlayhead(el);
                else if (_timelineScrubMs.HasValue && el.HasKeyframes)
                    _timelinePanel?.RecordAutoKeyIfEnabled(el);
            }

            RenderCanvasPreview();
            RedrawSelectionOverlay();
        }

        private void Canvas_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_snapGuideX.HasValue)
            {
                var lineX = new System.Windows.Shapes.Line
                {
                    X1 = _snapGuideX.Value * Scale, Y1 = 0,
                    X2 = _snapGuideX.Value * Scale, Y2 = CanvasH,
                    Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(244, 114, 182)),
                    StrokeThickness = 1.2,
                    StrokeDashArray = new DoubleCollection { 4, 2 },
                    IsHitTestVisible = false
                };
                _overlayCanvas.Children.Add(lineX);
            }
            if (_snapGuideY.HasValue)
            {
                var lineY = new System.Windows.Shapes.Line
                {
                    X1 = 0, Y1 = _snapGuideY.Value * Scale,
                    X2 = CanvasW, Y2 = _snapGuideY.Value * Scale,
                    Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(244, 114, 182)),
                    StrokeThickness = 1.2,
                    StrokeDashArray = new DoubleCollection { 4, 2 },
                    IsHitTestVisible = false
                };
                _overlayCanvas.Children.Add(lineY);
            }

            if (_draggingPolyVertexIdx >= 0)
            {
                _draggingPolyVertexIdx = -1;
                _editPolyLocalPts.Clear();
                _overlayCanvas.ReleaseMouseCapture();
                RefreshAll(true);
                return;
            }

            if (_isMarqueeSelecting)
            {
                _isMarqueeSelecting = false;
                _marqueeBaseSelection.Clear();
                _overlayCanvas.ReleaseMouseCapture();
                RefreshAll(false);
                return;
            }
            if (!_isDragging && !_isResizing) return;
            bool moved = _didDragMove;
            _isDragging = false;
            _isResizing = false;
            _didDragMove = false;
            _snapGuideX = null;
            _snapGuideY = null;
            _dragOrigins.Clear();
            _overlayCanvas.ReleaseMouseCapture();
            if (moved)
            {
                if (_timelinePanel != null)
                {
                    var movedIndices = GetEffectiveSelectionIndices();
                    if (movedIndices.Count > 0)
                    {
                        foreach (int idx in movedIndices)
                            _timelinePanel.RecordAutoKeyIfEnabled(CurrentPage.Elements[idx]);
                    }
                    else
                    {
                        _timelinePanel.RecordAutoKeyIfEnabled(SelectedElement);
                    }
                }
                RefreshAll(true);
            }
            else
            {
                RefreshAll(false);
            }
        }

        private static ListBoxItem? FindLayerListBoxItem(DependencyObject? dep)
        {
            while (dep != null && dep is not ListBoxItem)
                dep = VisualTreeHelper.GetParent(dep);
            return dep as ListBoxItem;
        }

        private void ClearLayerDragHighlight()
        {
            if (_layerDragHoveredItem != null)
            {
                _layerDragHoveredItem.BorderBrush = System.Windows.Media.Brushes.Transparent;
                _layerDragHoveredItem.BorderThickness = new Thickness(0);
                _layerDragHoveredItem = null;
            }
        }

        private void Layers_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var item = FindLayerListBoxItem(e.OriginalSource as DependencyObject);
            if (item != null && item.Tag is int elemIdx && elemIdx >= 0 && elemIdx < CurrentPage.Elements.Count)
            {
                _layerDragStart = e.GetPosition(this);
                _layerDragSourceIdx = elemIdx;
            }
            else
            {
                _layerDragSourceIdx = -1;
            }
        }

        private void Layers_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _layerDragSourceIdx < 0) return;
            var pos = e.GetPosition(this);
            if (Math.Abs(pos.Y - _layerDragStart.Y) > 6 || Math.Abs(pos.X - _layerDragStart.X) > 6)
            {
                int srcIdx = _layerDragSourceIdx;
                _layerDragSourceIdx = -1;
                DragDrop.DoDragDrop(_lstLayers, new DataObject("LocalCgElementIndex", srcIdx), DragDropEffects.Move);
                ClearLayerDragHighlight();
            }
        }

        private void Layers_DragOver(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent("LocalCgElementIndex"))
            {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }
            e.Effects = DragDropEffects.Move;
            var item = FindLayerListBoxItem(e.OriginalSource as DependencyObject);
            if (!ReferenceEquals(item, _layerDragHoveredItem))
            {
                ClearLayerDragHighlight();
                if (item != null)
                {
                    item.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(250, 204, 21));
                    item.BorderThickness = new Thickness(0, 2, 0, 2);
                    _layerDragHoveredItem = item;
                }
            }
            e.Handled = true;
        }

        private void Layers_DragLeave(object sender, DragEventArgs e)
        {
            ClearLayerDragHighlight();
        }

        private void Layers_Drop(object sender, DragEventArgs e)
        {
            ClearLayerDragHighlight();
            if (!e.Data.GetDataPresent("LocalCgElementIndex")) return;
            int srcIdx = (int)e.Data.GetData("LocalCgElementIndex");
            if (srcIdx < 0 || srcIdx >= CurrentPage.Elements.Count) return;

            var targetItem = FindLayerListBoxItem(e.OriginalSource as DependencyObject);
            int dstIdx = (targetItem != null && targetItem.Tag is int ti) ? ti : 0;
            dstIdx = Math.Clamp(dstIdx, 0, CurrentPage.Elements.Count - 1);
            if (srcIdx == dstIdx) return;

            var moved = CurrentPage.Elements[srcIdx];
            CurrentPage.Elements.RemoveAt(srcIdx);
            CurrentPage.Elements.Insert(dstIdx, moved);
            _selectedElementIdx = dstIdx;
            _selectedIndices.Clear();
            _selectedIndices.Add(dstIdx);
            RefreshAll(true);
            e.Handled = true;
        }

        private void Layers_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            DependencyObject? dep = e.OriginalSource as DependencyObject;
            while (dep != null && dep is not ListBoxItem)
                dep = VisualTreeHelper.GetParent(dep);

            if (dep is ListBoxItem item && item.Tag is int elemIdx && elemIdx >= 0 && elemIdx < CurrentPage.Elements.Count)
            {
                if (!_selectedIndices.Contains(elemIdx))
                {
                    _selectedIndices.Clear();
                    _selectedIndices.Add(elemIdx);
                    _selectedElementIdx = elemIdx;
                    RefreshAll(false);
                }
                e.Handled = true;
                ShowItemContextMenu(hasItem: _selectedIndices.Count > 0);
                return;
            }
            e.Handled = true;
            ShowItemContextMenu(hasItem: false);
        }

        private void Canvas_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_isDrawingShape)
            {
                if (_drawShapePts.Count > 0)
                {
                    _drawShapePts.RemoveAt(_drawShapePts.Count - 1);
                    RedrawSelectionOverlay();
                }
                else
                {
                    CancelDrawShapeMode();
                }
                e.Handled = true;
                return;
            }

            var pt = e.GetPosition(_overlayCanvas);

            if (_isEditingPolygonPoints && SelectedElement is CgElement polyDel && polyDel.Kind == "Polygon")
            {
                var localPts = GetPolygonLocalPoints(polyDel);
                var screenPts = GetPolygonScreenPoints(polyDel, localPts);
                for (int i = 0; i < screenPts.Count; i++)
                {
                    double dx = pt.X - screenPts[i].X;
                    double dy = pt.Y - screenPts[i].Y;
                    if (dx * dx + dy * dy <= 12.0 * 12.0)
                    {
                        if (localPts.Count > 3)
                        {
                            localPts.RemoveAt(i);
                            ApplyPolygonLocalPoints(polyDel, localPts);
                            RefreshAll(true);
                        }
                        e.Handled = true;
                        return;
                    }
                }
            }
            double px1080 = pt.X / Scale;
            double py1080 = pt.Y / Scale;

            int hit = -1;
            for (int i = CurrentPage.Elements.Count - 1; i >= 0; i--)
            {
                var el = CurrentPage.Elements[i];
                if (!el.Visible) continue;
                if (px1080 >= el.X && px1080 <= el.X + el.W && py1080 >= el.Y && py1080 <= el.Y + el.H)
                {
                    hit = i;
                    break;
                }
            }

            bool insideGroup = false;
            if (_selectedIndices.Count > 1)
            {
                double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                foreach (int idx in _selectedIndices)
                {
                    if (idx < 0 || idx >= CurrentPage.Elements.Count) continue;
                    var el = CurrentPage.Elements[idx];
                    if (el.X < minX) minX = el.X;
                    if (el.Y < minY) minY = el.Y;
                    if (el.X + el.W > maxX) maxX = el.X + el.W;
                    if (el.Y + el.H > maxY) maxY = el.Y + el.H;
                }
                if ((hit >= 0 && _selectedIndices.Contains(hit)) ||
                    (px1080 >= minX && px1080 <= maxX && py1080 >= minY && py1080 <= maxY))
                {
                    insideGroup = true;
                }
            }

            if (!insideGroup)
            {
                _selectedIndices.Clear();
                _selectedElementIdx = hit;
                if (hit >= 0) _selectedIndices.Add(hit);
                RefreshAll(false);
            }

            e.Handled = true;
            ShowItemContextMenu(hasItem: _selectedIndices.Count > 0 || _selectedElementIdx >= 0);
        }

        private void ShowItemContextMenu(bool hasItem)
        {
            var bg = new SolidColorBrush(System.Windows.Media.Color.FromRgb(29, 34, 48));
            var border = new SolidColorBrush(System.Windows.Media.Color.FromRgb(71, 85, 105));
            var fg = System.Windows.Media.Brushes.White;
            var redFg = new SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 113, 113));

            var cm = new ContextMenu
            {
                Background = bg,
                Foreground = fg,
                BorderBrush = border,
                BorderThickness = new Thickness(1)
            };

            MenuItem AddMi(string header, Action click, System.Windows.Media.Brush? customFg = null)
            {
                var mi = new MenuItem
                {
                    Header = header,
                    Background = bg,
                    Foreground = customFg ?? fg,
                    FontSize = 11.5
                };
                mi.Click += (_, __) => click();
                cm.Items.Add(mi);
                return mi;
            }

            void AddSep() => cm.Items.Add(new Separator { Background = border, Margin = new Thickness(4, 2, 4, 2) });

            if (hasItem)
            {
                int selCount = Math.Max(_selectedIndices.Count, _selectedElementIdx >= 0 ? 1 : 0);
                string suffix = selCount > 1 ? $" ({selCount} items)" : "";

                if (selCount == 1 && SelectedElement is CgElement ctxPoly && ctxPoly.Kind == "Polygon")
                {
                    AddMi(_isEditingPolygonPoints ? "✓  Done Editing Points" : "✎  Edit Polygon Points", ToggleEditPolygonPoints,
                        new SolidColorBrush(System.Windows.Media.Color.FromRgb(253, 224, 71)));
                    AddSep();
                }

                AddMi($"📋  Copy{suffix} (Ctrl+C)", CopySelectedElements);
                if (_elementClipboard.Count > 0)
                    AddMi($"📌  Paste ({_elementClipboard.Count}) (Ctrl+V)", PasteElements);
                AddMi($"⧉  Duplicate{suffix}", DuplicateLayer);
                string visLabel = (SelectedElement != null && !SelectedElement.Visible) ? "👁  Show" : "👁  Hide";
                AddMi(selCount > 1 ? $"👁  Toggle Visibility{suffix}" : visLabel, ToggleLayerVisibility);

                if (selCount == 1)
                {
                    AddSep();
                    AddMi("⤒  Bring to Front", BringLayerToFront);
                    AddMi("▲  Bring Forward", () => MoveLayer(1));
                    AddMi("▼  Send Backward", () => MoveLayer(-1));
                    AddMi("⤓  Send to Back", SendLayerToBack);
                }

                AddSep();
                AddMi($"⇔  Center Horizontally{suffix}", CenterSelectionHorizontally);
                AddMi($"⇕  Center Vertically{suffix}", CenterSelectionVertically);

                if (selCount >= 2)
                {
                    AddSep();
                    AddMi("⊞  Group Selected (Ctrl+G)", GroupSelectedElements);
                }
                if (_selectedIndices.Any(i => i >= 0 && i < CurrentPage.Elements.Count && !string.IsNullOrWhiteSpace(CurrentPage.Elements[i].GroupId)))
                {
                    AddMi("⊟  Ungroup (Ctrl+Shift+G)", UngroupSelectedElements);
                }

                if (selCount >= 2)
                {
                    AddSep();
                    AddMi("⫷  Align Left Edges", () => AlignSelection("Left"));
                    AddMi("⫿  Align Horizontal Centers", () => AlignSelection("CenterH"));
                    AddMi("⫸  Align Right Edges", () => AlignSelection("Right"));
                    AddMi("⤒  Align Top Edges", () => AlignSelection("Top"));
                    AddMi("═  Align Vertical Middles", () => AlignSelection("MiddleV"));
                    AddMi("⤓  Align Bottom Edges", () => AlignSelection("Bottom"));
                    if (selCount >= 3)
                    {
                        AddMi("↔  Distribute Horizontally", () => DistributeSelection(horizontal: true));
                        AddMi("↕  Distribute Vertically", () => DistributeSelection(horizontal: false));
                    }
                }

                AddSep();
                AddMi("☑  Select All (Ctrl+A)", SelectAllElements);
                AddMi($"✕  Delete{suffix}", DeleteLayer, redFg);
            }
            else
            {
                if (_elementClipboard.Count > 0)
                {
                    AddMi($"📌  Paste ({_elementClipboard.Count}) (Ctrl+V)", PasteElements);
                    AddSep();
                }
                AddMi("+  Add Text", () => AddElement("Text"));
                AddMi("+  Add Box", () => AddElement("Rect"));
                AddMi("+  Add Ellipse", () => AddElement("Ellipse"));
                AddMi("+  Add Triangle", () => AddElement("Triangle"));
                AddMi("+  Add Star", () => AddElement("Star"));
                AddMi("+  Add Live Badge", () => AddElement("Badge"));
                AddMi("+  Add Progress Bar", () => AddElement("ProgressBar"));
                AddMi("+  Add Image / GIF...", AddImageElement);
                AddMi("+  Add Clock", () => AddElement("Clock"));
                AddMi("+  Add Timer", () => AddElement("Timer"));
                AddSep();
                AddMi("☑  Select All (Ctrl+A)", SelectAllElements);
                AddMi("▶  Test Animation", RunTestAnimation);
            }

            cm.PlacementTarget = this;
            cm.IsOpen = true;
        }

        private void BringLayerToFront()
        {
            int idx = _selectedElementIdx;
            if (idx < 0 || idx >= CurrentPage.Elements.Count - 1) return;
            var item = CurrentPage.Elements[idx];
            CurrentPage.Elements.RemoveAt(idx);
            CurrentPage.Elements.Add(item);
            _selectedElementIdx = CurrentPage.Elements.Count - 1;
            _selectedIndices.Clear();
            _selectedIndices.Add(_selectedElementIdx);
            RefreshAll(true);
        }

        private void SendLayerToBack()
        {
            int idx = _selectedElementIdx;
            if (idx <= 0 || idx >= CurrentPage.Elements.Count) return;
            var item = CurrentPage.Elements[idx];
            CurrentPage.Elements.RemoveAt(idx);
            CurrentPage.Elements.Insert(0, item);
            _selectedElementIdx = 0;
            _selectedIndices.Clear();
            _selectedIndices.Add(0);
            RefreshAll(true);
        }

        private void CenterSelectionHorizontally()
        {
            var indices = GetEffectiveSelectionIndices();
            if (indices.Count == 0) return;
            double minX = indices.Min(i => CurrentPage.Elements[i].X);
            double maxX = indices.Max(i => CurrentPage.Elements[i].X + CurrentPage.Elements[i].W);
            double dx = Math.Round((1920.0 - (maxX - minX)) / 2.0 - minX);
            foreach (int i in indices) CurrentPage.Elements[i].X += dx;
            RefreshAll(true);
        }

        private void CenterSelectionVertically()
        {
            var indices = GetEffectiveSelectionIndices();
            if (indices.Count == 0) return;
            double minY = indices.Min(i => CurrentPage.Elements[i].Y);
            double maxY = indices.Max(i => CurrentPage.Elements[i].Y + CurrentPage.Elements[i].H);
            double dy = Math.Round((1080.0 - (maxY - minY)) / 2.0 - minY);
            foreach (int i in indices) CurrentPage.Elements[i].Y += dy;
            RefreshAll(true);
        }

        private List<int> GetEffectiveSelectionIndices()
        {
            _selectedIndices.RemoveWhere(i => i < 0 || i >= CurrentPage.Elements.Count);
            if (_selectedIndices.Count == 0 && _selectedElementIdx >= 0 && _selectedElementIdx < CurrentPage.Elements.Count)
                _selectedIndices.Add(_selectedElementIdx);
            return _selectedIndices.OrderBy(i => i).ToList();
        }

        private void CopySelectedElements()
        {
            var indices = GetEffectiveSelectionIndices();
            if (indices.Count == 0) return;
            _elementClipboard = indices.Select(i => CurrentPage.Elements[i].Clone()).ToList();
        }

        private static string MakeUniqueCopyName(string originalName, IEnumerable<string> existingNames)
        {
            string trimmed = string.IsNullOrWhiteSpace(originalName) ? "Item" : originalName.Trim();
            // Strip trailing " Copy", " Copy 2", or trailing number " 2" so repeated copies number cleanly: Name 2, Name 3, ...
            string root = System.Text.RegularExpressions.Regex.Replace(trimmed, @"(\s+Copy(\s+\d+)?|\s+\d+)$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
            if (string.IsNullOrWhiteSpace(root)) root = trimmed;

            var existing = new HashSet<string>(existingNames.Where(n => !string.IsNullOrWhiteSpace(n)), StringComparer.OrdinalIgnoreCase);
            int n = 2;
            while (existing.Contains($"{root} {n}")) n++;
            return $"{root} {n}";
        }

        private void PasteElements()
        {
            if (_elementClipboard.Count == 0) return;
            _selectedIndices.Clear();
            foreach (var src in _elementClipboard)
            {
                var copy = src.Clone();
                copy.Name = MakeUniqueCopyName(copy.Name, CurrentPage.Elements.Select(e => e.Name));
                copy.X = Math.Clamp(copy.X + 24, 0, 1900);
                copy.Y = Math.Clamp(copy.Y + 24, 0, 1060);
                CurrentPage.Elements.Add(copy);
                _selectedIndices.Add(CurrentPage.Elements.Count - 1);
            }
            _selectedElementIdx = CurrentPage.Elements.Count - 1;
            RefreshAll(true);
        }

        private void AlignSelection(string mode)
        {
            var indices = GetEffectiveSelectionIndices();
            if (indices.Count < 2) return;
            double minX = indices.Min(i => CurrentPage.Elements[i].X);
            double maxX = indices.Max(i => CurrentPage.Elements[i].X + CurrentPage.Elements[i].W);
            double midX = (minX + maxX) * 0.5;
            double minY = indices.Min(i => CurrentPage.Elements[i].Y);
            double maxY = indices.Max(i => CurrentPage.Elements[i].Y + CurrentPage.Elements[i].H);
            double midY = (minY + maxY) * 0.5;

            foreach (int i in indices)
            {
                var el = CurrentPage.Elements[i];
                switch (mode)
                {
                    case "Left": el.X = Math.Round(minX); break;
                    case "CenterH": el.X = Math.Round(midX - el.W * 0.5); break;
                    case "Right": el.X = Math.Round(maxX - el.W); break;
                    case "Top": el.Y = Math.Round(minY); break;
                    case "MiddleV": el.Y = Math.Round(midY - el.H * 0.5); break;
                    case "Bottom": el.Y = Math.Round(maxY - el.H); break;
                }
            }
            RefreshAll(true);
        }

        private void DistributeSelection(bool horizontal)
        {
            var indices = GetEffectiveSelectionIndices();
            if (indices.Count < 3) return;
            if (horizontal)
            {
                var sorted = indices.OrderBy(i => CurrentPage.Elements[i].X).ToList();
                double first = CurrentPage.Elements[sorted[0]].X;
                double last = CurrentPage.Elements[sorted[^1]].X;
                double step = (last - first) / (sorted.Count - 1);
                for (int k = 1; k < sorted.Count - 1; k++)
                    CurrentPage.Elements[sorted[k]].X = Math.Round(first + step * k);
            }
            else
            {
                var sorted = indices.OrderBy(i => CurrentPage.Elements[i].Y).ToList();
                double first = CurrentPage.Elements[sorted[0]].Y;
                double last = CurrentPage.Elements[sorted[^1]].Y;
                double step = (last - first) / (sorted.Count - 1);
                for (int k = 1; k < sorted.Count - 1; k++)
                    CurrentPage.Elements[sorted[k]].Y = Math.Round(first + step * k);
            }
            RefreshAll(true);
        }

        private void OpenDataBindingDialog()
        {
            var dlg = new Window
            {
                Title = $"📊 Data Binding (CSV / Google Sheet / JSON URL) — {CurrentPage.Name}",
                Width = 580,
                Height = 400,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.CanResize,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 29, 44)),
                Foreground = System.Windows.Media.Brushes.White
            };

            var sp = new StackPanel { Margin = new Thickness(14) };
            sp.Children.Add(new TextBlock
            {
                Text = "CSV / JSON File Path, Google Sheet URL, or Live JSON API URL:",
                FontSize = 11.5, Foreground = System.Windows.Media.Brushes.LightGray, Margin = new Thickness(0, 0, 0, 5)
            });

            var pathRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var btnBrowse = new Button
            {
                Content = "Browse File...", Width = 96, Height = 26, Margin = new Thickness(6, 0, 0, 0),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
                Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand
            };
            DockPanel.SetDock(btnBrowse, Dock.Right);
            var tbSource = new TextBox
            {
                Text = CurrentPage.DataSourcePathOrUrl ?? "", Height = 26, FontSize = 11.5, Padding = new Thickness(6, 3, 6, 3),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(12, 16, 25)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248))
            };
            btnBrowse.Click += (_, __) =>
            {
                var ofd = new Microsoft.Win32.OpenFileDialog { Filter = "CSV & JSON Files (*.csv;*.json)|*.csv;*.json|CSV Files (*.csv)|*.csv|JSON Files (*.json)|*.json|All Files (*.*)|*.*" };
                if (ofd.ShowDialog(dlg) == true) tbSource.Text = ofd.FileName;
            };
            pathRow.Children.Add(btnBrowse);
            pathRow.Children.Add(tbSource);
            sp.Children.Add(pathRow);

            var txtStatus = new TextBox
            {
                Text = "Use {{Field}} or JSON paths like {{current.temperature_2m}}, {{rates.INR}}, {{candidates[0].votes}}, or {{path|default}}.",
                FontSize = 10.5, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252)),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(15, 23, 42)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
                IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Height = 120, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 0, 8)
            };
            sp.Children.Add(txtStatus);

            var rowNav = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            var lblRow = new TextBlock { Text = "Row: 0 / 0", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0), FontSize = 11.5, FontWeight = FontWeights.Bold };
            Button NavBtn(string txt, Action act)
            {
                var b = new Button
                {
                    Content = txt, Height = 26, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 0),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235)),
                    Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand
                };
                b.Click += (_, __) => act();
                return b;
            }

            async void ReloadTable(bool force)
            {
                try
                {
                    CurrentPage.DataSourcePathOrUrl = tbSource.Text.Trim();
                    if (string.IsNullOrWhiteSpace(CurrentPage.DataSourcePathOrUrl))
                    {
                        lblRow.Text = "Row: 0 / 0";
                        txtStatus.Text = "Data source cleared. Link a CSV file, Google Sheet, or JSON API URL to bind {{Field}} placeholders.";
                        RefreshAll(true);
                        return;
                    }

                    txtStatus.Text = "Loading data source...";
                    var tbl = await LocalCgDataBinder.EnsureLoadedAsync(CurrentPage.DataSourcePathOrUrl, forceReload: force);
                    var st = LocalCgDataBinder.GetStatus(CurrentPage.DataSourcePathOrUrl, out string err);

                    if (tbl == null || tbl.Rows.Count == 0)
                    {
                        lblRow.Text = "Row: 0 / 0";
                        txtStatus.Text = st == CgDataStatus.Offline
                            ? $"Data offline ({err}). Check file path, JSON URL, or Google Sheet sharing; auto-retry in 30s."
                            : "Could not load CSV / Sheet / JSON URL (check path, JSON format, or sharing permissions).";
                    }
                    else
                    {
                        CurrentPage.DataRowIndex = Math.Clamp(CurrentPage.DataRowIndex, 0, tbl.Rows.Count - 1);
                        lblRow.Text = $"Row: {CurrentPage.DataRowIndex + 1} / {tbl.Rows.Count}";
                        string cols = string.Join("  ", tbl.Headers.Select(h => $"{{{{{h}}}}}"));
                        var pageMissing = CurrentPage.Elements
                            .Where(e => string.Equals(e.Kind, "Text", StringComparison.OrdinalIgnoreCase))
                            .SelectMany(e => LocalCgDataBinder.FindMissingColumns(CurrentPage, e.Text))
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToList();
                        string warnLine = pageMissing.Count > 0
                            ? $"\n⚠ Missing field(s) on this page: {string.Join(", ", pageMissing.Select(c => "{{" + c + "}}"))}"
                            : "";
                        txtStatus.Text = st == CgDataStatus.Offline
                            ? $"⚠ Data offline — keeping {tbl.Rows.Count} cached row(s) ({err}).\nPlaceholders: {cols}{warnLine}"
                            : $"Loaded {tbl.Rows.Count} row(s), {tbl.Headers.Count} field(s). Copy any placeholder below (or use {{{{path|default}}}}):\n{cols}{warnLine}";
                    }
                    RefreshAll(true);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[LocalCG] ReloadTable error: {ex.Message}");
                    txtStatus.Text = $"⚠ Error loading data source: {ex.Message}";
                }
            }

            rowNav.Children.Add(NavBtn("⟳ Load / Refresh", () => ReloadTable(true)));
            rowNav.Children.Add(NavBtn("◀ Prev Row", () =>
            {
                var tbl = LocalCgDataBinder.GetCached(CurrentPage.DataSourcePathOrUrl);
                if (tbl == null || tbl.Rows.Count == 0) return;
                CurrentPage.DataRowIndex = (CurrentPage.DataRowIndex - 1 + tbl.Rows.Count) % tbl.Rows.Count;
                lblRow.Text = $"Row: {CurrentPage.DataRowIndex + 1} / {tbl.Rows.Count}";
                RefreshAll(true);
            }));
            rowNav.Children.Add(lblRow);
            rowNav.Children.Add(NavBtn("Next Row ▶", () =>
            {
                var tbl = LocalCgDataBinder.GetCached(CurrentPage.DataSourcePathOrUrl);
                if (tbl == null || tbl.Rows.Count == 0) return;
                CurrentPage.DataRowIndex = (CurrentPage.DataRowIndex + 1) % tbl.Rows.Count;
                lblRow.Text = $"Row: {CurrentPage.DataRowIndex + 1} / {tbl.Rows.Count}";
                RefreshAll(true);
            }));
            sp.Children.Add(rowNav);

            var refreshRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            refreshRow.Children.Add(new TextBlock
            {
                Text = "Auto-Refresh Interval:", VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11, Foreground = System.Windows.Media.Brushes.LightGray, Margin = new Thickness(0, 0, 8, 0)
            });
            var cmbRefresh = new ComboBox { Width = 140, Height = 24, FontSize = 11 };
            int[] intervals = { 0, 5, 10, 30, 60 };
            int selRefreshIdx = 0;
            for (int i = 0; i < intervals.Length; i++)
            {
                int iv = intervals[i];
                cmbRefresh.Items.Add(new ComboBoxItem { Content = iv == 0 ? "Off (Manual)" : $"Every {iv}s", Tag = iv });
                if (CurrentPage.DataRefreshIntervalSec == iv) selRefreshIdx = i;
            }
            cmbRefresh.SelectedIndex = selRefreshIdx;
            cmbRefresh.SelectionChanged += (_, __) =>
            {
                if (cmbRefresh.SelectedItem is ComboBoxItem cbi && cbi.Tag is int sec)
                    CurrentPage.DataRefreshIntervalSec = sec;
            };
            refreshRow.Children.Add(cmbRefresh);
            sp.Children.Add(refreshRow);

            var bottomRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var btnClear = new Button
            {
                Content = "Unlink Sheet", Width = 94, Height = 28, Margin = new Thickness(0, 0, 8, 0),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(127, 29, 29)),
                Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand
            };
            btnClear.Click += (_, __) => { tbSource.Text = ""; CurrentPage.DataRowIndex = 0; ReloadTable(false); };
            var btnClose = new Button
            {
                Content = "Done", Width = 80, Height = 28,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 101, 52)),
                Foreground = System.Windows.Media.Brushes.White, FontWeight = FontWeights.SemiBold, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                IsDefault = true
            };
            btnClose.Click += (_, __) => dlg.Close();
            bottomRow.Children.Add(btnClear);
            bottomRow.Children.Add(btnClose);
            sp.Children.Add(bottomRow);
            dlg.Content = sp;

            if (!string.IsNullOrWhiteSpace(CurrentPage.DataSourcePathOrUrl))
                ReloadTable(false);

            dlg.ShowDialog();
        }

        private void OnDesignerKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.FocusedElement is TextBox) return;

            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (ctrl && e.Key == Key.Z) { PerformUndo(); e.Handled = true; return; }
            if (ctrl && e.Key == Key.Y) { PerformRedo(); e.Handled = true; return; }
            if (ctrl && e.Key == Key.C) { CopySelectedElements(); e.Handled = true; return; }
            if (ctrl && e.Key == Key.V) { PasteElements(); e.Handled = true; return; }
            if (ctrl && e.Key == Key.A)
            {
                SelectAllElements();
                e.Handled = true;
                return;
            }
            if (ctrl && e.Key == Key.S)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) SaveShowFileAs();
                else SaveShowFile();
                e.Handled = true;
                return;
            }
            if (ctrl && e.Key == Key.G)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) UngroupSelectedElements();
                else GroupSelectedElements();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.F2)
            {
                RenameCurrentPage();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Enter && _isDrawingShape)
            {
                if (_drawShapePts.Count >= 3) FinishDrawShape();
                else CancelDrawShapeMode();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Back && _isDrawingShape)
            {
                if (_drawShapePts.Count > 0)
                {
                    _drawShapePts.RemoveAt(_drawShapePts.Count - 1);
                    RedrawSelectionOverlay();
                }
                else CancelDrawShapeMode();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape)
            {
                if (_isDrawingShape)
                {
                    CancelDrawShapeMode();
                    e.Handled = true;
                    return;
                }
                if (_isEditingPolygonPoints)
                {
                    _isEditingPolygonPoints = false;
                    _draggingPolyVertexIdx = -1;
                    RedrawSelectionOverlay();
                    BuildInspector();
                    e.Handled = true;
                    return;
                }
                _selectedIndices.Clear();
                _selectedElementIdx = -1;
                RedrawSelectionOverlay();
                BuildInspector();
                e.Handled = true;
                return;
            }

            _selectedIndices.RemoveWhere(i => i < 0 || i >= CurrentPage.Elements.Count);
            if (_selectedIndices.Count == 0 && _selectedElementIdx >= 0 && _selectedElementIdx < CurrentPage.Elements.Count)
                _selectedIndices.Add(_selectedElementIdx);
            if (_selectedIndices.Count == 0) return;

            double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 10 : 1;
            switch (e.Key)
            {
                case Key.Left:
                    foreach (int i in _selectedIndices) ApplyTimelineAwareGeometryEdit(CurrentPage.Elements[i], el => el.X -= step);
                    RefreshAll(true); e.Handled = true; break;
                case Key.Right:
                    foreach (int i in _selectedIndices) ApplyTimelineAwareGeometryEdit(CurrentPage.Elements[i], el => el.X += step);
                    RefreshAll(true); e.Handled = true; break;
                case Key.Up:
                    foreach (int i in _selectedIndices) ApplyTimelineAwareGeometryEdit(CurrentPage.Elements[i], el => el.Y -= step);
                    RefreshAll(true); e.Handled = true; break;
                case Key.Down:
                    foreach (int i in _selectedIndices) ApplyTimelineAwareGeometryEdit(CurrentPage.Elements[i], el => el.Y += step);
                    RefreshAll(true); e.Handled = true; break;
                case Key.Delete:
                    DeleteLayer(); e.Handled = true; break;
            }
        }

        private Border CreateNumericBox(double initialVal, double min, double max, double step, Action<double> onChange, out TextBox textBox, double width = 0, double height = 24, string? tooltip = null, UIElement? scrubLabel = null, Action? onScrubCommit = null)
        {
            string? tip = string.IsNullOrWhiteSpace(tooltip) ? null : tooltip;
            var border = new Border
            {
                Height = height,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(12, 16, 25)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                ToolTip = tip
            };
            if (width > 0) border.Width = width;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });

            bool internalUpdate = false;
            var tb = new TextBox
            {
                Text = ((int)Math.Round(initialVal)).ToString(),
                FontSize = 11,
                Padding = new Thickness(4, 0, 2, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = System.Windows.HorizontalAlignment.Right,
                Background = System.Windows.Media.Brushes.Transparent,
                Foreground = System.Windows.Media.Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.SizeWE
            };
            textBox = tb;

            double lastCommittedVal = Math.Clamp(Math.Round(initialVal), min, max);
            void setValue(double target)
            {
                double next = Math.Clamp(Math.Round(target), min, max);
                if (Math.Abs(next - lastCommittedVal) < 0.0001) return;
                lastCommittedVal = next;
                internalUpdate = true;
                tb.Text = ((int)next).ToString();
                internalUpdate = false;
                onChange(next);
            }

            void applyDelta(double delta)
            {
                double cur = double.TryParse(tb.Text.Trim(), out double parsed) ? parsed : initialVal;
                setValue(cur + delta);
            }

            // Left/Right horizontal drag scrubbing (Photoshop / After Effects style)
            bool scrubArmed = false;
            bool scrubActive = false;
            System.Windows.Point scrubStartPt = default;
            double scrubStartVal = initialVal;
            IInputElement? scrubCaptor = null;

            void StartScrub(UIElement targetEl, MouseButtonEventArgs e, bool immediate)
            {
                scrubArmed = true;
                scrubActive = immediate;
                scrubStartPt = e.GetPosition(this);
                scrubStartVal = double.TryParse(tb.Text.Trim(), out double parsed) ? parsed : initialVal;
                scrubCaptor = targetEl;
                if (immediate)
                {
                    targetEl.CaptureMouse();
                    e.Handled = true;
                }
            }

            void MoveScrub(UIElement targetEl, MouseEventArgs e)
            {
                if (!scrubArmed || e.LeftButton != MouseButtonState.Pressed) return;
                var pt = e.GetPosition(this);
                double dx = pt.X - scrubStartPt.X;
                if (!scrubActive)
                {
                    if (Math.Abs(dx) < 4.0) return;
                    scrubActive = true;
                    targetEl.CaptureMouse();
                }
                double mult = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 5.0 : 1.0;
                double deltaSteps = Math.Truncate(dx / 3.0);
                setValue(scrubStartVal + deltaSteps * step * mult);
                e.Handled = true;
            }

            void EndScrub(UIElement targetEl, MouseButtonEventArgs e)
            {
                if (!scrubArmed) return;
                bool wasScrubbing = scrubActive;
                scrubArmed = false;
                scrubActive = false;
                if (scrubCaptor != null && Mouse.Captured == scrubCaptor)
                    targetEl.ReleaseMouseCapture();
                scrubCaptor = null;
                if (wasScrubbing)
                {
                    onScrubCommit?.Invoke();
                    e.Handled = true;
                }
            }

            tb.PreviewMouseLeftButtonDown += (_, e) => StartScrub(tb, e, immediate: false);
            tb.PreviewMouseMove += (_, e) => MoveScrub(tb, e);
            tb.PreviewMouseLeftButtonUp += (_, e) => EndScrub(tb, e);

            if (scrubLabel != null)
            {
                if (scrubLabel is FrameworkElement fe)
                {
                    fe.Cursor = Cursors.SizeWE;
                    fe.ToolTip = tip;
                }
                scrubLabel.MouseLeftButtonDown += (_, e) => StartScrub(scrubLabel, e, immediate: true);
                scrubLabel.MouseMove += (_, e) => MoveScrub(scrubLabel, e);
                scrubLabel.MouseLeftButtonUp += (_, e) => EndScrub(scrubLabel, e);
            }

            tb.PreviewTextInput += (_, e) =>
            {
                foreach (char ch in e.Text)
                {
                    if (!char.IsDigit(ch) && !(ch == '-' && min < 0))
                    {
                        e.Handled = true;
                        return;
                    }
                }
            };
            tb.TextChanged += (_, __) =>
            {
                if (internalUpdate) return;
                if (double.TryParse(tb.Text.Trim(), out double parsed))
                {
                    double clamped = Math.Clamp(parsed, min, max);
                    if (Math.Abs(clamped - lastCommittedVal) < 0.0001) return;
                    lastCommittedVal = clamped;
                    onChange(clamped);
                }
            };
            tb.PreviewKeyDown += (_, e) =>
            {
                double mult = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 5.0 : 1.0;
                if (e.Key == Key.Up) { applyDelta(step * mult); e.Handled = true; }
                else if (e.Key == Key.Down) { applyDelta(-step * mult); e.Handled = true; }
            };
            border.PreviewMouseWheel += (_, e) =>
            {
                double mult = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 5.0 : 1.0;
                applyDelta(e.Delta > 0 ? step * mult : -step * mult);
                e.Handled = true;
            };

            var btnGrid = new Grid();
            btnGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            btnGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var btnUp = new Button
            {
                Content = "▲",
                FontSize = 6.5,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59)),
                Foreground = System.Windows.Media.Brushes.LightGray,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
                BorderThickness = new Thickness(1, 0, 0, 0.5),
                Cursor = Cursors.Hand,
                Focusable = false
            };
            btnUp.Click += (_, __) => applyDelta(step * ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 5.0 : 1.0));

            var btnDown = new Button
            {
                Content = "▼",
                FontSize = 6.5,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59)),
                Foreground = System.Windows.Media.Brushes.LightGray,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
                BorderThickness = new Thickness(1, 0.5, 0, 0),
                Cursor = Cursors.Hand,
                Focusable = false
            };
            btnDown.Click += (_, __) => applyDelta(-step * ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 5.0 : 1.0));

            Grid.SetRow(btnUp, 0);
            Grid.SetRow(btnDown, 1);
            btnGrid.Children.Add(btnUp);
            btnGrid.Children.Add(btnDown);

            Grid.SetColumn(tb, 0);
            Grid.SetColumn(btnGrid, 1);
            grid.Children.Add(tb);
            grid.Children.Add(btnGrid);
            border.Child = grid;
            return border;
        }

        private void SyncInspectorFromTimelineScrub()
        {
            var el = SelectedElement;
            if (el == null) return;
            double x = el.X, y = el.Y, w = el.W, h = el.H, rot = el.RotationDeg, op = el.Opacity;
            if (_timelineScrubMs.HasValue && el.HasKeyframes)
            {
                var pose = LocalCgTimeline.EvaluatePose(el, _timelineScrubMs.Value);
                x = pose.X; y = pose.Y; w = pose.W; h = pose.H; rot = pose.RotationDeg; op = pose.Opacity;
            }
            _updatingUi = true;
            try
            {
                if (_inspX != null && !_inspX.IsKeyboardFocused) _inspX.Text = Math.Round(x).ToString();
                if (_inspY != null && !_inspY.IsKeyboardFocused) _inspY.Text = Math.Round(y).ToString();
                if (_inspW != null && !_inspW.IsKeyboardFocused) _inspW.Text = Math.Round(w).ToString();
                if (_inspH != null && !_inspH.IsKeyboardFocused) _inspH.Text = Math.Round(h).ToString();
                if (_inspRot != null && !_inspRot.IsKeyboardFocused) _inspRot.Text = Math.Round(rot).ToString();
                if (_inspOpacity != null) _inspOpacity.Value = Math.Clamp(op, 0.0, 1.0);
                if (_inspOpacityLabel != null) _inspOpacityLabel.Text = $"Opacity ({Math.Round(op * 100)}%):";
            }
            finally { _updatingUi = false; }
        }

        private void BuildInspector()
        {
            _inspectorPanel.Children.Clear();
            _inspX = _inspY = _inspW = _inspH = _inspRot = null;
            _inspOpacity = null;
            _inspOpacityLabel = null;

            void AddHeader(string t) => _inspectorPanel.Children.Add(new TextBlock
            {
                Text = t, FontSize = 10.5, FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252)),
                Margin = new Thickness(0, 6, 0, 4)
            });

            // Always show Page Name editor at the top of the Inspector
            AddHeader("PAGE");
            var pageNameRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            pageNameRow.Children.Add(new TextBlock { Text = "Page Name:", Width = 72, VerticalAlignment = VerticalAlignment.Center, FontSize = 10.5, Foreground = System.Windows.Media.Brushes.LightGray });
            var tbPageName = new TextBox
            {
                Text = CurrentPage.Name, Height = 24, FontSize = 11, Padding = new Thickness(4, 2, 4, 2),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(12, 16, 25)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85))
            };
            tbPageName.TextChanged += (_, __) =>
            {
                string updated = tbPageName.Text;
                if (string.IsNullOrWhiteSpace(updated)) return;
                CurrentPage.Name = updated.Trim();
                RefreshPageDropdown();
                LocalCgStore.SavePages(_pages);
                _onPageChanged(CurrentPage, _pageIndex);
            };
            pageNameRow.Children.Add(tbPageName);
            _inspectorPanel.Children.Add(pageNameRow);

            var el = SelectedElement;
            if (el == null)
            {
                _inspectorPanel.Children.Add(new TextBlock
                {
                    Text = "Select an element on the canvas or add one from the left panel.",
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                    FontSize = 11.5
                });
                return;
            }

            TextBox AddTextRow(string lbl, string val, Action<string> onChange)
            {
                var dp = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
                dp.Children.Add(new TextBlock { Text = lbl, Width = 72, VerticalAlignment = VerticalAlignment.Center, FontSize = 10.5, Foreground = System.Windows.Media.Brushes.LightGray });
                var tb = new TextBox
                {
                    Text = val, Height = 24, FontSize = 11, Padding = new Thickness(4, 2, 4, 2),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(12, 16, 25)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85))
                };
                tb.TextChanged += (_, __) => { onChange(tb.Text); QueueFastPreviewRender(); RedrawSelectionOverlay(); ScheduleLiveCommit(); };
                dp.Children.Add(tb);
                _inspectorPanel.Children.Add(dp);
                return tb;
            }

            TextBox AddNumericRow(string lbl, double val, double min, double max, double step, Action<double> onChange, string? tooltip = null)
            {
                var dp = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
                var lblTb = new TextBlock { Text = lbl, MinWidth = 72, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 10.5, Foreground = System.Windows.Media.Brushes.LightGray };
                dp.Children.Add(lblTb);
                var numBox = CreateNumericBox(val, min, max, step, d =>
                {
                    if (_updatingUi) return;
                    onChange(d);
                    QueueFastPreviewRender();
                    RedrawSelectionOverlay();
                    ScheduleLiveCommit();
                }, out var tbOut, height: 24, tooltip: tooltip, scrubLabel: lblTb, onScrubCommit: FlushLiveCommit);
                dp.Children.Add(numBox);
                _inspectorPanel.Children.Add(dp);
                return tbOut;
            }

            void AddColorRow(string lbl, string curHex, Action<string> onPick, bool allowClear = false)
            {
                var dp = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
                dp.Children.Add(new TextBlock { Text = lbl, Width = 72, VerticalAlignment = VerticalAlignment.Center, FontSize = 10.5, Foreground = System.Windows.Media.Brushes.LightGray });
                if (allowClear)
                {
                    var clr = new Button { Content = "✕", Width = 22, Height = 22, Margin = new Thickness(3, 0, 0, 0), Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(71, 85, 105)), Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, ToolTip = "Clear color" };
                    clr.Click += (_, __) => { onPick(""); RefreshAll(true); };
                    DockPanel.SetDock(clr, Dock.Right);
                    dp.Children.Add(clr);
                }

                var btnEye = new Button
                {
                    Content = "💧",
                    Width = 24,
                    Height = 22,
                    Margin = new Thickness(3, 0, 0, 0),
                    FontSize = 11,
                    Padding = new Thickness(0),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 58, 138)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    ToolTip = "Pick color from anywhere on screen (Eyedropper)"
                };
                btnEye.Click += (_, __) =>
                {
                    string? picked = PickScreenColor();
                    if (!string.IsNullOrWhiteSpace(picked))
                    {
                        onPick(picked);
                        RefreshAll(true);
                    }
                };
                DockPanel.SetDock(btnEye, Dock.Right);
                dp.Children.Add(btnEye);

                var btnToken = new Button
                {
                    Content = "🎨",
                    Width = 24,
                    Height = 22,
                    Margin = new Thickness(3, 0, 0, 0),
                    FontSize = 11,
                    Padding = new Thickness(0),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(126, 34, 206)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    ToolTip = "Assign Brand Kit color token"
                };
                btnToken.Click += (_, __) =>
                {
                    var cm = new ContextMenu();
                    foreach (var tok in LocalCgBrandKitStore.ColorTokens)
                    {
                        string t = tok;
                        string hex = LocalCgBrandKitStore.ResolveColor(t);
                        var mi = new MenuItem { Header = $"{t} ({hex})" };
                        mi.Click += (_, ___) => { onPick(t); RefreshAll(true); };
                        cm.Items.Add(mi);
                    }
                    cm.PlacementTarget = btnToken;
                    cm.IsOpen = true;
                };
                DockPanel.SetDock(btnToken, Dock.Right);
                dp.Children.Add(btnToken);

                var btn = new Button
                {
                    Content = string.IsNullOrWhiteSpace(curHex) ? "(None)" : curHex,
                    Height = 22, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(1), BorderBrush = System.Windows.Media.Brushes.Gray, Cursor = Cursors.Hand,
                    ToolTip = "Click to open full color spectrum picker"
                };
                string resolvedSwatch = LocalCgBrandKitStore.ResolveColor(curHex);
                try
                {
                    if (string.IsNullOrWhiteSpace(resolvedSwatch))
                    {
                        btn.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59));
                    }
                    else
                    {
                        var mc = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(resolvedSwatch);
                        btn.Background = new SolidColorBrush(mc);
                        double lum = 0.299 * mc.R + 0.587 * mc.G + 0.114 * mc.B;
                        btn.Foreground = lum > 155 ? System.Windows.Media.Brushes.Black : System.Windows.Media.Brushes.White;
                    }
                }
                catch { btn.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59)); }
                btn.Click += (_, __) =>
                {
                    using var cd = new System.Windows.Forms.ColorDialog { FullOpen = true, AnyColor = true };
                    try { if (!string.IsNullOrWhiteSpace(resolvedSwatch)) cd.Color = ColorTranslator.FromHtml(resolvedSwatch); } catch { }
                    if (cd.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    {
                        string hex = $"#{cd.Color.R:X2}{cd.Color.G:X2}{cd.Color.B:X2}";
                        onPick(hex);
                        RefreshAll(true);
                    }
                };
                dp.Children.Add(btn);
                _inspectorPanel.Children.Add(dp);
            }

            AddHeader($"ELEMENT ({el.Kind.ToUpperInvariant()})");
            AddTextRow("Name:", el.Name, v => el.Name = v);

            if (el.Kind == "Text")
            {
                _inspectorPanel.Children.Add(new TextBlock
                {
                    Text = "Text (Enter = new line, --- = next loop):",
                    FontSize = 10.5,
                    Foreground = System.Windows.Media.Brushes.LightGray,
                    Margin = new Thickness(0, 0, 0, 3)
                });
                var tbMulti = new TextBox
                {
                    Text = el.Text,
                    Height = 82,
                    FontSize = 11.5,
                    Padding = new Thickness(5, 4, 5, 4),
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalContentAlignment = VerticalAlignment.Top,
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(12, 16, 25)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                var txtPlaceholderWarn = new TextBlock
                {
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(251, 191, 36)),
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, -2, 0, 6),
                    Visibility = Visibility.Collapsed
                };
                void UpdatePlaceholderWarning(string txt)
                {
                    var missing = LocalCgDataBinder.FindMissingColumns(CurrentPage, txt);
                    if (missing.Count > 0)
                    {
                        txtPlaceholderWarn.Text = "⚠ Unknown column(s): " + string.Join(", ", missing.Select(c => "{{" + c + "}}")) + " (prints empty unless {{Col|default}} is used)";
                        txtPlaceholderWarn.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        txtPlaceholderWarn.Visibility = Visibility.Collapsed;
                    }
                }
                UpdatePlaceholderWarning(el.Text ?? "");
                tbMulti.TextChanged += (_, __) =>
                {
                    el.Text = tbMulti.Text;
                    UpdatePlaceholderWarning(el.Text);
                    QueueFastPreviewRender();
                    RedrawSelectionOverlay();
                    ScheduleLiveCommit();
                };
                _inspectorPanel.Children.Add(tbMulti);
                _inspectorPanel.Children.Add(txtPlaceholderWarn);
            }
            else if (el.Kind == "Clock")
                AddTextRow("Format:", el.ClockFormat, v => el.ClockFormat = v);
            else if (el.Kind == "Badge")
                AddTextRow("Badge Txt:", el.Text, v => el.Text = v);
            else if (el.Kind == "Timer")
            {
                AddNumericRow("Seconds:", el.TimerDurationSec, 0, 86400, 10, d =>
                {
                    el.TimerDurationSec = Math.Clamp((int)Math.Round(d), 0, 86400);
                    el.TimerAnchorUtcTicks = DateTime.UtcNow.Ticks;
                }, "Starting duration in seconds (e.g. 300 = 05:00)");
                var chkUp = new CheckBox { Content = "Count Up (Stopwatch)", IsChecked = el.TimerCountUp, Foreground = System.Windows.Media.Brushes.LightGray, FontSize = 11, Margin = new Thickness(0, 0, 0, 5) };
                chkUp.Checked += (_, __) => { el.TimerCountUp = true; el.TimerAnchorUtcTicks = DateTime.UtcNow.Ticks; RefreshAll(true); };
                chkUp.Unchecked += (_, __) => { el.TimerCountUp = false; el.TimerAnchorUtcTicks = DateTime.UtcNow.Ticks; RefreshAll(true); };
                _inspectorPanel.Children.Add(chkUp);
                var timerBtnRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
                var btnTimerToggle = new Button
                {
                    Content = el.TimerRunning ? "⏸ Pause" : "▶ Start",
                    Height = 24, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 4, 0),
                    FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                    Background = new SolidColorBrush(el.TimerRunning ? System.Windows.Media.Color.FromRgb(217, 119, 6) : System.Windows.Media.Color.FromRgb(22, 163, 74)),
                    ToolTip = "Start or pause this live timer"
                };
                btnTimerToggle.Click += (_, __) =>
                {
                    el.TimerRunning = !el.TimerRunning;
                    if (el.TimerRunning) el.TimerAnchorUtcTicks = DateTime.UtcNow.Ticks;
                    RefreshAll(true);
                };
                var btnTimerReset = new Button
                {
                    Content = "↺ Reset",
                    Height = 24, Padding = new Thickness(8, 0, 8, 0),
                    FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
                    ToolTip = "Reset timer back to starting duration"
                };
                btnTimerReset.Click += (_, __) =>
                {
                    el.TimerAnchorUtcTicks = DateTime.UtcNow.Ticks;
                    RefreshAll(true);
                };
                timerBtnRow.Children.Add(btnTimerToggle);
                timerBtnRow.Children.Add(btnTimerReset);
                _inspectorPanel.Children.Add(timerBtnRow);
            }
            else if (el.Kind == "ProgressBar")
            {
                AddNumericRow("Value %:", el.ProgressPercent, 0, 100, 5, d => el.ProgressPercent = Math.Clamp(d, 0, 100), "Filled progress bar percentage (0% – 100%)");
                AddTextRow("Data Col:", el.Text, v => el.Text = v);
                var chkPct = new CheckBox { Content = "Show Percentage Label", IsChecked = el.ProgressShowPercent, Foreground = System.Windows.Media.Brushes.LightGray, FontSize = 11, Margin = new Thickness(0, 0, 0, 5) };
                chkPct.Checked += (_, __) => { el.ProgressShowPercent = true; RefreshAll(true); };
                chkPct.Unchecked += (_, __) => { el.ProgressShowPercent = false; RefreshAll(true); };
                _inspectorPanel.Children.Add(chkPct);
            }
            else if (el.Kind == "Image")
            {
                AddTextRow("Img/URL:", el.ImagePath, v => el.ImagePath = v);
                var btnImg = new Button
                {
                    Content = string.IsNullOrWhiteSpace(el.ImagePath) ? "🖼 Browse Image..." : $"🖼 {System.IO.Path.GetFileName(el.ImagePath)}",
                    Height = 26, Margin = new Thickness(0, 0, 0, 6),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235)),
                    Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                    ToolTip = "Pick a local PNG, JPG, GIF (animated supported), or BMP image file"
                };
                btnImg.Click += (_, __) =>
                {
                    var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Images (*.png;*.jpg;*.jpeg;*.gif;*.bmp)|*.png;*.jpg;*.jpeg;*.gif;*.bmp|All Files (*.*)|*.*" };
                    if (dlg.ShowDialog(this) == true) { el.ImagePath = dlg.FileName; RefreshAll(true); }
                };
                _inspectorPanel.Children.Add(btnImg);
                var btnBrandLogo = new Button
                {
                    Content = "🎨 Use Brand Logo Token",
                    Height = 24, Margin = new Thickness(0, 0, 0, 6), FontSize = 10.5,
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(126, 34, 206)),
                    Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                    ToolTip = "Bind this image to the active Brand Kit's logo (updates automatically when switching kits)"
                };
                btnBrandLogo.Click += (_, __) => { el.ImagePath = LocalCgBrandKitStore.LogoToken; RefreshAll(true); };
                _inspectorPanel.Children.Add(btnBrandLogo);
            }

            if (_selectedIndices.Count >= 2)
            {
                AddHeader($"ALIGN / DISTRIBUTE ({_selectedIndices.Count} ITEMS)");
                var alignGrid1 = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
                void AddAlignBtn(string label, string tip, Action act)
                {
                    var ab = new Button
                    {
                        Content = label, Height = 22, Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(0, 0, 3, 3),
                        FontSize = 10, Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
                        Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, ToolTip = tip
                    };
                    ab.Click += (_, __) => act();
                    alignGrid1.Children.Add(ab);
                }
                AddAlignBtn("⫷ L", "Align Left Edges", () => AlignSelection("Left"));
                AddAlignBtn("⫿ C", "Align Horizontal Centers", () => AlignSelection("CenterH"));
                AddAlignBtn("⫸ R", "Align Right Edges", () => AlignSelection("Right"));
                AddAlignBtn("⤒ T", "Align Top Edges", () => AlignSelection("Top"));
                AddAlignBtn("═ M", "Align Vertical Middles", () => AlignSelection("MiddleV"));
                AddAlignBtn("⤓ B", "Align Bottom Edges", () => AlignSelection("Bottom"));
                if (_selectedIndices.Count >= 3)
                {
                    AddAlignBtn("↔ Dist H", "Distribute Horizontally", () => DistributeSelection(true));
                    AddAlignBtn("↕ Dist V", "Distribute Vertically", () => DistributeSelection(false));
                }
                _inspectorPanel.Children.Add(alignGrid1);
            }

            if (el.Kind == "Text" || el.Kind == "Clock" || el.Kind == "Timer" || el.Kind == "Badge")
            {
                AddHeader("TYPOGRAPHY");
                var cmbFont = new ComboBox
                {
                    Height = 24, FontSize = 11, Margin = new Thickness(0, 0, 0, 5),
                    IsEditable = true, IsTextSearchEnabled = true,
                    ToolTip = "All installed Windows fonts (type to search, e.g., Nirmala UI, Mangal, Arial)"
                };
                foreach (var ft in LocalCgBrandKitStore.FontTokens) cmbFont.Items.Add(ft);
                foreach (var f in LocalCgRenderer.InstalledFontNames) cmbFont.Items.Add(f);
                cmbFont.Text = string.IsNullOrWhiteSpace(el.FontFamily) ? "Segoe UI" : el.FontFamily;
                cmbFont.SelectionChanged += (_, __) =>
                {
                    if (cmbFont.SelectedItem is string chosen && !string.IsNullOrWhiteSpace(chosen))
                    {
                        el.FontFamily = chosen;
                        RefreshAll(true);
                    }
                };
                cmbFont.LostFocus += (_, __) =>
                {
                    if (!string.IsNullOrWhiteSpace(cmbFont.Text) && cmbFont.Text != el.FontFamily)
                    {
                        el.FontFamily = cmbFont.Text.Trim();
                        RefreshAll(true);
                    }
                };
                _inspectorPanel.Children.Add(cmbFont);

                bool syncingFontSize = false;
                Slider? sldFontSize = null;
                TextBox? tbFontSize = null;

                var fontSizeRow = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
                var lblFontSize = new TextBlock { Text = "Font Size:", Width = 72, VerticalAlignment = VerticalAlignment.Center, FontSize = 10.5, Foreground = System.Windows.Media.Brushes.LightGray };
                fontSizeRow.Children.Add(lblFontSize);
                var fontSizeNum = CreateNumericBox(el.FontSize, 10, 260, 2, d =>
                {
                    if (syncingFontSize) return;
                    syncingFontSize = true;
                    el.FontSize = d;
                    if (sldFontSize != null) sldFontSize.Value = Math.Clamp(d, 10, 260);
                    QueueFastPreviewRender();
                    RedrawSelectionOverlay();
                    ScheduleLiveCommit();
                    syncingFontSize = false;
                }, out tbFontSize, height: 24, tooltip: "Text font size in pixels (10 – 260)", scrubLabel: lblFontSize, onScrubCommit: FlushLiveCommit);
                fontSizeRow.Children.Add(fontSizeNum);
                _inspectorPanel.Children.Add(fontSizeRow);

                sldFontSize = new Slider
                {
                    Minimum = 10,
                    Maximum = 260,
                    Value = Math.Clamp(el.FontSize, 10, 260),
                    SmallChange = 1,
                    LargeChange = 8,
                    TickFrequency = 1,
                    IsSnapToTickEnabled = true,
                    IsMoveToPointEnabled = true,
                    Margin = new Thickness(0, 0, 0, 6)
                };
                sldFontSize.ValueChanged += (_, e) =>
                {
                    if (syncingFontSize) return;
                    syncingFontSize = true;
                    double v = Math.Round(e.NewValue);
                    el.FontSize = v;
                    if (tbFontSize != null) tbFontSize.Text = ((int)v).ToString();
                    QueueFastPreviewRender();
                    ScheduleLiveCommit();
                    syncingFontSize = false;
                };
                sldFontSize.PreviewMouseLeftButtonUp += (_, __) => FlushLiveCommit();
                sldFontSize.LostMouseCapture += (_, __) => FlushLiveCommit();
                _inspectorPanel.Children.Add(sldFontSize);
                AddColorRow("Text Color:", el.TextColorHex, h => el.TextColorHex = h);
                AddColorRow("Outline:", el.OutlineColorHex, h => el.OutlineColorHex = h);
                AddNumericRow("Outline px:", el.OutlineWidth, 0, 12, 1, d => el.OutlineWidth = Math.Clamp(d, 0, 12), "Text stroke/outline thickness in pixels (0 = no outline)");

                var alignRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
                foreach (var al in new[] { "Left", "Center", "Right" })
                {
                    string a = al;
                    var b = new Button { Content = a, Width = 54, Height = 22, Margin = new Thickness(0, 0, 4, 0), FontSize = 10, Background = new SolidColorBrush(el.TextAlign == a ? System.Windows.Media.Color.FromRgb(37, 99, 235) : System.Windows.Media.Color.FromRgb(51, 65, 85)), Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, ToolTip = $"Horizontal text alignment: {a}" };
                    b.Click += (_, __) => { el.TextAlign = a; RefreshAll(true); };
                    alignRow.Children.Add(b);
                }
                _inspectorPanel.Children.Add(alignRow);

                var vAlignRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
                string curVAlign = string.IsNullOrWhiteSpace(el.VerticalAlign) ? "Middle" : el.VerticalAlign;
                foreach (var val in new[] { "Top", "Middle", "Bottom" })
                {
                    string va = val;
                    var b = new Button { Content = va, Width = 54, Height = 22, Margin = new Thickness(0, 0, 4, 0), FontSize = 10, Background = new SolidColorBrush(curVAlign == va ? System.Windows.Media.Color.FromRgb(37, 99, 235) : System.Windows.Media.Color.FromRgb(51, 65, 85)), Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, ToolTip = $"Vertical text alignment: {va}" };
                    b.Click += (_, __) => { el.VerticalAlign = va; RefreshAll(true); };
                    vAlignRow.Children.Add(b);
                }
                _inspectorPanel.Children.Add(vAlignRow);

                var styleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
                var chkBold = new CheckBox { Content = "Bold", IsChecked = el.Bold, Foreground = System.Windows.Media.Brushes.LightGray, FontSize = 11, Margin = new Thickness(0, 0, 10, 0) };
                chkBold.Checked += (_, __) => { el.Bold = true; RefreshAll(true); };
                chkBold.Unchecked += (_, __) => { el.Bold = false; RefreshAll(true); };
                styleRow.Children.Add(chkBold);

                var chkItalic = new CheckBox { Content = "Italic", IsChecked = el.Italic, Foreground = System.Windows.Media.Brushes.LightGray, FontSize = 11, Margin = new Thickness(0, 0, 10, 0) };
                chkItalic.Checked += (_, __) => { el.Italic = true; RefreshAll(true); };
                chkItalic.Unchecked += (_, __) => { el.Italic = false; RefreshAll(true); };
                styleRow.Children.Add(chkItalic);

                var chkUpper = new CheckBox { Content = "ALL CAPS", IsChecked = el.UpperCase, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252)), FontSize = 11, ToolTip = "Automatically convert all text (including live data & CasparCG updates) to UPPERCASE" };
                chkUpper.Checked += (_, __) => { el.UpperCase = true; RefreshAll(true); };
                chkUpper.Unchecked += (_, __) => { el.UpperCase = false; RefreshAll(true); };
                styleRow.Children.Add(chkUpper);
                _inspectorPanel.Children.Add(styleRow);

                var chkShadow = new CheckBox { Content = "Drop Shadow", IsChecked = el.DropShadow, Foreground = System.Windows.Media.Brushes.LightGray, FontSize = 11, Margin = new Thickness(0, 0, 0, 4) };
                chkShadow.Checked += (_, __) => { el.DropShadow = true; RefreshAll(true); };
                chkShadow.Unchecked += (_, __) => { el.DropShadow = false; RefreshAll(true); };
                _inspectorPanel.Children.Add(chkShadow);

                AddNumericRow("Shadow X:", el.ShadowOffsetX, -30, 30, 1, d => el.ShadowOffsetX = d, "Horizontal drop-shadow offset in pixels (negative = left, positive = right)");
                AddNumericRow("Shadow Y:", el.ShadowOffsetY, -30, 30, 1, d => el.ShadowOffsetY = d, "Vertical drop-shadow offset in pixels (negative = up, positive = down)");
                AddNumericRow("Shad Blur:", el.ShadowBlur, 0, 12, 1, d => el.ShadowBlur = d, "Drop-shadow softness / blur radius in pixels (0 = sharp)");
                AddNumericRow("Letter Spacing:", el.LetterSpacing, -5, 40, 1, d => el.LetterSpacing = d, "Extra spacing between letters in pixels (single-line text)");

                var chkShrink = new CheckBox { Content = "Shrink-to-Fit", IsChecked = el.ShrinkToFit, Foreground = System.Windows.Media.Brushes.LightGray, FontSize = 11, Margin = new Thickness(0, 2, 0, 4) };
                chkShrink.Checked += (_, __) => { el.ShrinkToFit = true; RefreshAll(true); };
                chkShrink.Unchecked += (_, __) => { el.ShrinkToFit = false; RefreshAll(true); };
                _inspectorPanel.Children.Add(chkShrink);
                AddNumericRow("Min Size:", el.MinFontSize > 0 ? el.MinFontSize : 16, 8, 120, 2, d => el.MinFontSize = d, "Smallest font size allowed when Shrink-to-Fit reduces long text");

                var chkAutoBg = new CheckBox { Content = "Auto-Size Background", IsChecked = el.AutoSizeBackground, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252)), FontSize = 11, Margin = new Thickness(0, 4, 0, 4), ToolTip = "Automatically grow or shrink this element's background pill/bar to fit its text" };
                chkAutoBg.Checked += (_, __) => { el.AutoSizeBackground = true; RefreshAll(true); };
                chkAutoBg.Unchecked += (_, __) => { el.AutoSizeBackground = false; RefreshAll(true); };
                _inspectorPanel.Children.Add(chkAutoBg);
                AddNumericRow("Bg Pad X:", el.BgPadX, 0, 200, 4, d => el.BgPadX = d, "Left & right padding (px) around text when Auto-Size Background is enabled");
                AddNumericRow("Bg Pad Y:", el.BgPadY, 0, 120, 2, d => el.BgPadY = d, "Top & bottom padding (px) around text when Auto-Size Background is enabled");
            }

            AddHeader("DATA VISIBILITY");
            AddTextRow("Show If:", el.VisibleWhenColumn, v => el.VisibleWhenColumn = v);

            AddHeader("APPEARANCE");
            AddColorRow("Fill:", el.FillHex, h => el.FillHex = h, allowClear: true);
            AddColorRow("Gradient:", el.GradientHex, h => el.GradientHex = h, allowClear: true);
            AddColorRow("Border:", el.BorderHex, h => el.BorderHex = h, allowClear: true);
            AddNumericRow("Border px:", el.BorderWidth, 0, 20, 1, d => el.BorderWidth = d, "Element box border thickness in pixels (0 = no border)");
            AddNumericRow("Radius px:", el.CornerRadius, 0, 80, 2, d => el.CornerRadius = d, "Corner rounding radius in pixels (0 = sharp square corners)");

            var txtOpLabel = new TextBlock { Text = $"Opacity ({Math.Round(el.Opacity * 100)}%):", FontSize = 10.5, Foreground = System.Windows.Media.Brushes.LightGray };
            var sldOp = new Slider { Minimum = 0.0, Maximum = 1.0, Value = el.Opacity, IsMoveToPointEnabled = true, Margin = new Thickness(0, 2, 0, 6) };
            _inspOpacityLabel = txtOpLabel;
            _inspOpacity = sldOp;
            sldOp.ValueChanged += (_, e) =>
            {
                if (_updatingUi) return;
                ApplyTimelineAwareGeometryEdit(el, target => target.Opacity = e.NewValue);
                txtOpLabel.Text = $"Opacity ({Math.Round(e.NewValue * 100)}%):";
                QueueFastPreviewRender();
                ScheduleLiveCommit();
            };
            sldOp.PreviewMouseLeftButtonUp += (_, __) => FlushLiveCommit();
            sldOp.LostMouseCapture += (_, __) => FlushLiveCommit();
            _inspectorPanel.Children.Add(txtOpLabel);
            _inspectorPanel.Children.Add(sldOp);

            if (el.Kind != "Line")
            {
                AddHeader("MASK / CLIP SHAPE");
                var maskRow = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
                maskRow.Children.Add(new TextBlock { Text = "Mask:", Width = 72, VerticalAlignment = VerticalAlignment.Center, FontSize = 10.5, Foreground = System.Windows.Media.Brushes.LightGray });
                var cmbMask = new ComboBox { Height = 24, FontSize = 11, ToolTip = "Clip this element to a shape (Circle, RoundedRect, Slanted, Triangle, Star, Diamond) or a custom grayscale/alpha PNG mask" };
                foreach (var mt in CgElement.MaskShapeTypes) cmbMask.Items.Add(mt);
                string curMask = string.IsNullOrWhiteSpace(el.MaskShape) ? "None" : el.MaskShape;
                cmbMask.SelectedItem = cmbMask.Items.Contains(curMask) ? curMask : "None";
                cmbMask.SelectionChanged += (_, __) =>
                {
                    el.MaskShape = cmbMask.SelectedItem?.ToString() ?? "None";
                    RefreshAll(true);
                };
                maskRow.Children.Add(cmbMask);
                _inspectorPanel.Children.Add(maskRow);

                if (string.Equals(el.MaskShape, "CustomPNG", StringComparison.OrdinalIgnoreCase))
                {
                    var btnMaskPng = new Button
                    {
                        Content = string.IsNullOrWhiteSpace(el.MaskImagePath) ? "🎭 Browse Mask PNG..." : $"🎭 {System.IO.Path.GetFileName(el.MaskImagePath)}",
                        Height = 25, Margin = new Thickness(0, 0, 0, 6), FontSize = 10.5,
                        Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(14, 116, 144)),
                        Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                        ToolTip = "Pick a PNG mask (transparent PNG or white=visible / black=hidden grayscale PNG)"
                    };
                    btnMaskPng.Click += (_, __) =>
                    {
                        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "PNG/Image Masks (*.png;*.jpg;*.bmp)|*.png;*.jpg;*.bmp|All Files (*.*)|*.*" };
                        if (dlg.ShowDialog(this) == true) { el.MaskImagePath = dlg.FileName; RefreshAll(true); }
                    };
                    _inspectorPanel.Children.Add(btnMaskPng);
                }
            }

            if (el.Kind == "Polygon")
            {
                AddHeader("CUSTOM POLYGON POINTS");
                var btnEditPts = new Button
                {
                    Content = _isEditingPolygonPoints ? "✓ Done Editing Points (Esc)" : "✎ Edit Polygon Points",
                    Height = 26,
                    Margin = new Thickness(0, 0, 0, 6),
                    Background = new SolidColorBrush(_isEditingPolygonPoints
                        ? System.Windows.Media.Color.FromRgb(22, 163, 74)
                        : System.Windows.Media.Color.FromRgb(180, 83, 9)),
                    Foreground = System.Windows.Media.Brushes.White,
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    ToolTip = "Drag yellow vertex dots on canvas to reshape • Click cyan '+' midpoints to add points • Right-click a vertex to delete"
                };
                btnEditPts.Click += (_, __) => ToggleEditPolygonPoints();
                _inspectorPanel.Children.Add(btnEditPts);
            }

            if (el.Kind == "Rect" || el.Kind == "Ellipse" || el.Kind == "Triangle" || el.Kind == "Star" || el.Kind == "Polygon" || el.Kind == "Badge" || el.Kind == "ProgressBar" || el.Kind == "Text" || el.Kind == "Clock" || el.Kind == "Timer")
            {
                AddHeader("FLARE / SHEEN");
                var flareRow = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
                flareRow.Children.Add(new TextBlock { Text = "Flare:", Width = 72, VerticalAlignment = VerticalAlignment.Center, FontSize = 10.5, Foreground = System.Windows.Media.Brushes.LightGray });
                var cmbFlare = new ComboBox { Height = 24, FontSize = 11, ToolTip = "Animated broadcast flare/glow on this box (Sheen, DualSheen, EdgeGlint, CornerSparkle, PulseGlow, OuterGlow, NeonBorder, ShimmerWave)" };
                foreach (var ft in CgElement.FlareEffectTypes) cmbFlare.Items.Add(ft);
                string curFlare = string.IsNullOrWhiteSpace(el.FlareEffect) ? "None" : el.FlareEffect;
                cmbFlare.SelectedItem = cmbFlare.Items.Contains(curFlare) ? curFlare : "None";
                cmbFlare.SelectionChanged += (_, __) =>
                {
                    el.FlareEffect = cmbFlare.SelectedItem?.ToString() ?? "None";
                    RefreshAll(true);
                };
                flareRow.Children.Add(cmbFlare);
                _inspectorPanel.Children.Add(flareRow);

                if (el.HasFlare)
                {
                    AddColorRow("Flare Col:", string.IsNullOrWhiteSpace(el.FlareColorHex) ? "#FFFFFF" : el.FlareColorHex, h => el.FlareColorHex = h);
                    AddNumericRow("Every (s):", el.FlareIntervalSec > 0 ? el.FlareIntervalSec : 4, 1, 30, 1, d => el.FlareIntervalSec = Math.Clamp(d, 1, 30), "Seconds between each flare sweep (1 – 30s)");
                    AddNumericRow("Bright %:", Math.Round((el.FlareIntensity > 0 ? el.FlareIntensity : 0.75) * 100.0), 10, 100, 5, d => el.FlareIntensity = Math.Clamp(d / 100.0, 0.1, 1.0), "Brightness / intensity of the flare effect (10% – 100%)");
                }
            }

            int maxW = EffectiveDesignWidth;
            int maxH = EffectiveDesignHeight;
            AddHeader($"GEOMETRY ({maxW}×{maxH})");
            _inspX = AddNumericRow("X:", el.X, -1920, maxW, 5, d => ApplyTimelineAwareGeometryEdit(el, t => t.X = d), "Horizontal position on canvas in pixels (left edge)");
            _inspY = AddNumericRow("Y:", el.Y, -1080, maxH, 5, d => ApplyTimelineAwareGeometryEdit(el, t => t.Y = d), "Vertical position on canvas in pixels (top edge)");
            _inspW = AddNumericRow("Width:", el.W, 16, maxW, 10, d => ApplyTimelineAwareGeometryEdit(el, t => t.W = Math.Max(16, d)), "Element width in pixels");
            _inspH = AddNumericRow("Height:", el.H, 16, maxH, 10, d => ApplyTimelineAwareGeometryEdit(el, t => t.H = Math.Max(16, d)), "Element height in pixels");
            _inspRot = AddNumericRow("Rotate °:", el.RotationDeg, -360, 360, 1, d => ApplyTimelineAwareGeometryEdit(el, t => t.RotationDeg = Math.Clamp(d, -360, 360)), "Element rotation angle in degrees (-360° to +360° clockwise)");
            if (_timelineScrubMs.HasValue) SyncInspectorFromTimelineScrub();

            if (CurrentPage.IsScrollingPage)
            {
                AddHeader(CurrentPage.IsCrawl ? "CRAWL BEHAVIOR" : "ROLLER BEHAVIOR");
                var chkStatic = new CheckBox
                {
                    Content = "📌 Keep Static (Don't Scroll)",
                    IsChecked = el.StayStaticOnRoller,
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252)),
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 0, 0, 3),
                    ToolTip = "Pin this element in place while the rest of the page scrolls"
                };
                chkStatic.Checked += (_, __) => { el.StayStaticOnRoller = true; RefreshAll(true); };
                chkStatic.Unchecked += (_, __) => { el.StayStaticOnRoller = false; RefreshAll(true); };
                _inspectorPanel.Children.Add(chkStatic);
                _inspectorPanel.Children.Add(new TextBlock
                {
                    Text = "Tip: Place static layers below scrolling items to sit behind credits, or above to stay in front (e.g. logo/badge).",
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 9.5,
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                    Margin = new Thickness(0, 0, 0, 6)
                });
            }

            if (CurrentPage.IsMultiPage)
            {
                AddHeader("MULTI-PAGE STEP");
                int stepCount = Math.Clamp(CurrentPage.MultiPageStepCount, 2, 10);
                var cmbStep = new ComboBox { Height = 24, FontSize = 11, Margin = new Thickness(0, 0, 0, 4), ToolTip = "Choose whether this element stays on air across ALL steps (Shared) or appears only on a specific step" };
                cmbStep.Items.Add(new ComboBoxItem { Content = "📌 All Steps (Shared / Persistent)", Tag = -1 });
                for (int s = 0; s < stepCount; s++)
                    cmbStep.Items.Add(new ComboBoxItem { Content = $"{CurrentPage.GetStepLabel(s)} (Step {s + 1})", Tag = s });
                int selStep = el.StepIndex < 0 ? 0 : Math.Clamp(el.StepIndex + 1, 1, stepCount);
                cmbStep.SelectedIndex = selStep;
                cmbStep.SelectionChanged += (_, __) =>
                {
                    if (_updatingUi) return;
                    if (cmbStep.SelectedItem is ComboBoxItem ci && ci.Tag is int st)
                    {
                        el.StepIndex = st;
                        RefreshAll(true);
                    }
                };
                _inspectorPanel.Children.Add(cmbStep);
                _inspectorPanel.Children.Add(new TextBlock
                {
                    Text = "Tip: Set backgrounds & titles to 'All Steps (Shared)' so they stay solid while step bullets animate in & out.",
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 9.5,
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                    Margin = new Thickness(0, 0, 0, 6)
                });
            }

            AddHeader("ANIMATION (PER ELEMENT)");
            var animRow = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            animRow.Children.Add(new TextBlock { Text = "Anim:", Width = 72, VerticalAlignment = VerticalAlignment.Center, FontSize = 10.5, Foreground = System.Windows.Media.Brushes.LightGray });
            var cmbElAnim = new ComboBox { Height = 24, FontSize = 11, ToolTip = "'Page' follows page animation, 'None' stays steady, or choose an independent animation for this element" };
            foreach (var at in CgElement.ElementAnimationTypes) cmbElAnim.Items.Add(at);
            string curElAnim = string.IsNullOrWhiteSpace(el.AnimationType) ? "Page" : el.AnimationType;
            cmbElAnim.SelectedItem = cmbElAnim.Items.Contains(curElAnim) ? curElAnim : "Page";
            cmbElAnim.SelectionChanged += (_, __) =>
            {
                el.AnimationType = cmbElAnim.SelectedItem?.ToString() ?? "Page";
                LocalCgStore.SavePages(_pages);
                _onPageChanged(CurrentPage, _pageIndex);
            };
            animRow.Children.Add(cmbElAnim);
            _inspectorPanel.Children.Add(animRow);

            var outRow = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            outRow.Children.Add(new TextBlock { Text = "Anim Out:", Width = 72, VerticalAlignment = VerticalAlignment.Center, FontSize = 10.5, Foreground = System.Windows.Media.Brushes.LightGray });
            var cmbElOut = new ComboBox { Height = 24, FontSize = 11 };
            foreach (var at in CgElement.ElementOutAnimationTypes) cmbElOut.Items.Add(at);
            string curElOut = string.IsNullOrWhiteSpace(el.AnimationOutType) ? "Same" : el.AnimationOutType;
            cmbElOut.SelectedItem = cmbElOut.Items.Contains(curElOut) ? curElOut : "Same";
            cmbElOut.SelectionChanged += (_, __) =>
            {
                el.AnimationOutType = cmbElOut.SelectedItem?.ToString() ?? "Same";
                LocalCgStore.SavePages(_pages);
                _onPageChanged(CurrentPage, _pageIndex);
            };
            outRow.Children.Add(cmbElOut);
            _inspectorPanel.Children.Add(outRow);

            var easeRow = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            easeRow.Children.Add(new TextBlock { Text = "Easing:", Width = 72, VerticalAlignment = VerticalAlignment.Center, FontSize = 10.5, Foreground = System.Windows.Media.Brushes.LightGray });
            var cmbElEase = new ComboBox { Height = 24, FontSize = 11 };
            foreach (var et in CgElement.ElementEasingTypes) cmbElEase.Items.Add(et);
            string curElEase = string.IsNullOrWhiteSpace(el.EasingType) ? "Page" : el.EasingType;
            cmbElEase.SelectedItem = cmbElEase.Items.Contains(curElEase) ? curElEase : "Page";
            cmbElEase.SelectionChanged += (_, __) =>
            {
                el.EasingType = cmbElEase.SelectedItem?.ToString() ?? "Page";
                LocalCgStore.SavePages(_pages);
                _onPageChanged(CurrentPage, _pageIndex);
            };
            easeRow.Children.Add(cmbElEase);
            _inspectorPanel.Children.Add(easeRow);

            AddNumericRow("Dur ms:", el.AnimationDurationMs > 0 ? el.AnimationDurationMs : 450, 150, 2000, 50, d => el.AnimationDurationMs = Math.Clamp((int)Math.Round(d), 150, 2000), "Duration of this element's entrance/exit animation in milliseconds");
            AddNumericRow("Delay ms:", el.AnimationDelayMs, 0, 5000, 50, d => el.AnimationDelayMs = Math.Clamp((int)Math.Round(d), 0, 5000), "Stagger delay in milliseconds before this element starts animating in");
            AddNumericRow("Loop (s):", el.LoopIntervalSec, 0, 60, 1, d => el.LoopIntervalSec = Math.Clamp(d, 0, 60), "Re-animate this element every N seconds (0 = stay steady; use --- in Text to cycle lines)");
            _inspectorPanel.Children.Add(new TextBlock
            {
                Text = "Loop = 0: steady. Loop = 5: re-animates every 5s (use --- in Text to cycle lines).",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 9.5,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                Margin = new Thickness(0, 0, 0, 6)
            });
        }

        private string? PickScreenColor()
        {
            var bounds = System.Windows.Forms.SystemInformation.VirtualScreen;
            if (bounds.Width <= 0 || bounds.Height <= 0) return null;

            using var screenBmp = new Bitmap(bounds.Width, bounds.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(screenBmp))
            {
                g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
            }

            string? pickedHex = null;
            var wpfSource = LocalCgRenderer.ToWpfBitmapSource(screenBmp);

            var overlay = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                Left = SystemParameters.VirtualScreenLeft,
                Top = SystemParameters.VirtualScreenTop,
                Width = SystemParameters.VirtualScreenWidth,
                Height = SystemParameters.VirtualScreenHeight,
                Cursor = Cursors.Cross,
                Background = System.Windows.Media.Brushes.Black
            };

            var rootCanvas = new Canvas();
            var bgImg = new System.Windows.Controls.Image
            {
                Source = wpfSource,
                Width = overlay.Width,
                Height = overlay.Height,
                Stretch = Stretch.Fill,
                IsHitTestVisible = false
            };
            rootCanvas.Children.Add(bgImg);

            var swatch = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(3),
                BorderBrush = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 6, 0)
            };
            var lblHex = new TextBlock
            {
                Text = "#FFFFFF", Foreground = System.Windows.Media.Brushes.White,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 12, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center
            };
            var hint = new TextBlock
            {
                Text = "  Click to pick • Esc cancel", Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                FontSize = 10, VerticalAlignment = VerticalAlignment.Center
            };
            var badgeRow = new StackPanel { Orientation = Orientation.Horizontal };
            badgeRow.Children.Add(swatch);
            badgeRow.Children.Add(lblHex);
            badgeRow.Children.Add(hint);

            var badge = new Border
            {
                Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(230, 15, 23, 42)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)),
                BorderThickness = new Thickness(1.2),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 5, 8, 5),
                Child = badgeRow,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            rootCanvas.Children.Add(badge);

            System.Drawing.Color SampleAt(System.Windows.Point pt)
            {
                int px = Math.Clamp((int)Math.Round(pt.X / Math.Max(1.0, overlay.Width) * (screenBmp.Width - 1)), 0, screenBmp.Width - 1);
                int py = Math.Clamp((int)Math.Round(pt.Y / Math.Max(1.0, overlay.Height) * (screenBmp.Height - 1)), 0, screenBmp.Height - 1);
                return screenBmp.GetPixel(px, py);
            }

            overlay.MouseMove += (_, e) =>
            {
                var pt = e.GetPosition(rootCanvas);
                var c = SampleAt(pt);
                string hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
                swatch.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(c.R, c.G, c.B));
                lblHex.Text = hex;
                double bx = pt.X + 18;
                double by = pt.Y + 18;
                if (bx + 260 > overlay.Width) bx = pt.X - 270;
                if (by + 44 > overlay.Height) by = pt.Y - 48;
                Canvas.SetLeft(badge, Math.Max(4, bx));
                Canvas.SetTop(badge, Math.Max(4, by));
                badge.Visibility = Visibility.Visible;
            };
            overlay.MouseLeftButtonDown += (_, e) =>
            {
                var c = SampleAt(e.GetPosition(rootCanvas));
                pickedHex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
                overlay.DialogResult = true;
            };
            overlay.MouseRightButtonDown += (_, __) => overlay.DialogResult = false;
            overlay.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) overlay.DialogResult = false; };

            overlay.Content = rootCanvas;
            overlay.ShowDialog();
            return pickedHex;
        }

        private void AlignSelected(string mode)
        {
            var indices = _selectedIndices.Where(i => i >= 0 && i < CurrentPage.Elements.Count).ToList();
            if (indices.Count == 0 && _selectedElementIdx >= 0 && _selectedElementIdx < CurrentPage.Elements.Count)
                indices.Add(_selectedElementIdx);
            if (indices.Count == 0) return;

            var els = indices.Select(i => CurrentPage.Elements[i]).ToList();
            bool single = els.Count == 1;
            double refLeft = single ? 0 : els.Min(e => e.X);
            double refRight = single ? 1920 : els.Max(e => e.X + e.W);
            double refTop = single ? 0 : els.Min(e => e.Y);
            double refBottom = single ? 1080 : els.Max(e => e.Y + e.H);

            foreach (var e in els)
            {
                switch (mode)
                {
                    case "Left": e.X = refLeft; break;
                    case "CenterH": e.X = refLeft + ((refRight - refLeft) - e.W) * 0.5; break;
                    case "Right": e.X = refRight - e.W; break;
                    case "Top": e.Y = refTop; break;
                    case "CenterV": e.Y = refTop + ((refBottom - refTop) - e.H) * 0.5; break;
                    case "Bottom": e.Y = refBottom - e.H; break;
                }
            }
            RefreshAll(true);
        }

        private void DistributeSelected(bool horizontal)
        {
            var indices = _selectedIndices.Where(i => i >= 0 && i < CurrentPage.Elements.Count).ToList();
            if (indices.Count < 3) return;

            var els = indices.Select(i => CurrentPage.Elements[i]).ToList();
            if (horizontal)
            {
                els = els.OrderBy(e => e.X).ToList();
                double minX = els.First().X;
                double maxRight = els.Last().X + els.Last().W;
                double totalW = els.Sum(e => e.W);
                double gap = (maxRight - minX - totalW) / (els.Count - 1);
                double cur = minX;
                foreach (var e in els) { e.X = cur; cur += e.W + gap; }
            }
            else
            {
                els = els.OrderBy(e => e.Y).ToList();
                double minY = els.First().Y;
                double maxBottom = els.Last().Y + els.Last().H;
                double totalH = els.Sum(e => e.H);
                double gap = (maxBottom - minY - totalH) / (els.Count - 1);
                double cur = minY;
                foreach (var e in els) { e.Y = cur; cur += e.H + gap; }
            }
            RefreshAll(true);
        }

        private void GroupSelectedElements()
        {
            var indices = _selectedIndices.Where(i => i >= 0 && i < CurrentPage.Elements.Count).ToList();
            if (indices.Count < 2) return;
            string gid = "grp_" + Guid.NewGuid().ToString("N").Substring(0, 6);
            foreach (int i in indices) CurrentPage.Elements[i].GroupId = gid;
            RefreshAll(true);
        }

        private void UngroupSelectedElements()
        {
            var indices = _selectedIndices.Where(i => i >= 0 && i < CurrentPage.Elements.Count).ToList();
            if (indices.Count == 0 && _selectedElementIdx >= 0 && _selectedElementIdx < CurrentPage.Elements.Count)
                indices.Add(_selectedElementIdx);
            foreach (int i in indices) CurrentPage.Elements[i].GroupId = "";
            RefreshAll(true);
        }

        private void AddStyledElementPreset(string presetKey)
        {
            int stagger = (CurrentPage.Elements.Count % 6) * 18;
            double spawnX = CurrentPage.IsCrawl && _canvasScroll != null
                ? Math.Round(Math.Clamp((_canvasScroll.HorizontalOffset / Scale) + 180.0, 40, Math.Max(40, EffectiveDesignWidth - 260)))
                : 180 + stagger;
            double spawnY = CurrentPage.IsRoller && _canvasScroll != null
                ? Math.Round(Math.Clamp((_canvasScroll.VerticalOffset / Scale) + 180.0, 40, Math.Max(40, EffectiveDesignHeight - 140)))
                : 360 + stagger;

            CgElement el = presetKey switch
            {
                "BoxGlassDark" => new CgElement
                {
                    Kind = "Rect", Name = "Glass Dark Box", X = spawnX, Y = spawnY, W = 760, H = 130,
                    FillHex = "#0F172A", GradientHex = "#1E293B", BorderHex = "#38BDF8", BorderWidth = 2,
                    CornerRadius = 12, Opacity = 0.94, DropShadow = true
                },
                "BoxNewsRed" => new CgElement
                {
                    Kind = "Rect", Name = "News Red Box", X = spawnX, Y = spawnY, W = 420, H = 84,
                    FillHex = "#DC2626", GradientHex = "#991B1B", BorderHex = "#FFFFFF", BorderWidth = 1.5,
                    CornerRadius = 8, Opacity = 0.98, DropShadow = true
                },
                "BoxRoyalBlue" => new CgElement
                {
                    Kind = "Rect", Name = "Royal Blue Box", X = spawnX, Y = spawnY, W = 680, H = 120,
                    FillHex = "#1D4ED8", GradientHex = "#1E3A8A", BorderHex = "#38BDF8", BorderWidth = 2,
                    CornerRadius = 10, Opacity = 0.95, DropShadow = true
                },
                "BoxGoldVip" => new CgElement
                {
                    Kind = "Rect", Name = "Gold VIP Box", X = spawnX, Y = spawnY, W = 740, H = 140,
                    FillHex = "#451A03", GradientHex = "#1C1917", BorderHex = "#F59E0B", BorderWidth = 3,
                    CornerRadius = 14, Opacity = 0.96, DropShadow = true
                },
                "BoxNeonPill" => new CgElement
                {
                    Kind = "Rect", Name = "Neon Pill Box", X = spawnX, Y = spawnY, W = 420, H = 72,
                    FillHex = "#312E81", GradientHex = "#1E1B4B", BorderHex = "#A78BFA", BorderWidth = 2,
                    CornerRadius = 36, Opacity = 0.95, DropShadow = true
                },
                "BoxCleanWhite" => new CgElement
                {
                    Kind = "Rect", Name = "Clean White Box", X = spawnX, Y = spawnY, W = 620, H = 110,
                    FillHex = "#F8FAFC", GradientHex = "#E2E8F0", BorderHex = "#94A3B8", BorderWidth = 1.5,
                    CornerRadius = 10, Opacity = 0.96, DropShadow = true
                },
                "BoxAccentBar" => new CgElement
                {
                    Kind = "Rect", Name = "Accent Bar", X = spawnX, Y = spawnY, W = 14, H = 132,
                    FillHex = "#38BDF8", GradientHex = "#0284C7", BorderWidth = 0,
                    CornerRadius = 4, Opacity = 1.0
                },
                "BoxFrosted" => new CgElement
                {
                    Kind = "Rect", Name = "Frosted Card", X = spawnX, Y = spawnY, W = 880, H = 170,
                    FillHex = "#0B1120", BorderHex = "#475569", BorderWidth = 1.5,
                    CornerRadius = 14, Opacity = 0.80, DropShadow = true
                },
                "TextHeadline" => new CgElement
                {
                    Kind = "Text", Name = "Headline Text", X = spawnX, Y = spawnY, W = 900, H = 84,
                    Text = "HEADLINE TEXT", FontFamily = "Segoe UI", FontSize = 56, Bold = true,
                    TextColorHex = "#FFFFFF", OutlineColorHex = "#000000", OutlineWidth = 2,
                    FillHex = "", DropShadow = true
                },
                "TextSpeaker" => new CgElement
                {
                    Kind = "Text", Name = "Speaker Name", X = spawnX, Y = spawnY, W = 680, H = 62,
                    Text = "ALEX RIVERA", FontFamily = "Segoe UI", FontSize = 42, Bold = true,
                    TextColorHex = "#FFFFFF", FillHex = "", DropShadow = true
                },
                "TextSubtitle" => new CgElement
                {
                    Kind = "Text", Name = "Subtitle Text", X = spawnX, Y = spawnY, W = 680, H = 46,
                    Text = "Senior Producer  •  Studio A", FontFamily = "Segoe UI", FontSize = 26, Bold = false,
                    TextColorHex = "#7DD3FC", FillHex = ""
                },
                "TextBreakingTag" => new CgElement
                {
                    Kind = "Text", Name = "Breaking Tag", X = spawnX, Y = spawnY, W = 250, H = 64,
                    Text = "BREAKING", FontFamily = "Segoe UI", FontSize = 30, Bold = true,
                    TextAlign = "Center", TextColorHex = "#FFFFFF",
                    FillHex = "#DC2626", GradientHex = "#991B1B", CornerRadius = 8, DropShadow = true
                },
                "TextGoldTitle" => new CgElement
                {
                    Kind = "Text", Name = "Gold Title", X = spawnX, Y = spawnY, W = 760, H = 76,
                    Text = "GRAND FINALE", FontFamily = "Segoe UI", FontSize = 48, Bold = true,
                    TextAlign = "Center", TextColorHex = "#FDE047",
                    OutlineColorHex = "#451A03", OutlineWidth = 2.5, FillHex = "", DropShadow = true
                },
                "TextCaption" => new CgElement
                {
                    Kind = "Text", Name = "Live Caption", X = 280, Y = 880, W = 1360, H = 88,
                    Text = "Live caption text goes here...", FontFamily = "Segoe UI", FontSize = 30, Bold = true,
                    TextAlign = "Center", TextColorHex = "#F8FAFC",
                    FillHex = "#0F172A", BorderHex = "#334155", BorderWidth = 1.5, CornerRadius = 12, Opacity = 0.90, DropShadow = true
                },
                "TextLocation" => new CgElement
                {
                    Kind = "Text", Name = "Location Pill", X = spawnX, Y = spawnY, W = 380, H = 56,
                    Text = "📍 NEW DELHI, INDIA", FontFamily = "Segoe UI", FontSize = 24, Bold = true,
                    TextAlign = "Center", TextColorHex = "#F8FAFC",
                    FillHex = "#0F172A", GradientHex = "#1E293B", BorderHex = "#38BDF8", BorderWidth = 1.5, CornerRadius = 8, Opacity = 0.92, DropShadow = true
                },
                _ => new CgElement
                {
                    Kind = "Text", Name = "Social Handle", X = spawnX, Y = spawnY, W = 440, H = 48,
                    Text = "@LiveStudioBroadcast", FontFamily = "Segoe UI", FontSize = 26, Bold = true,
                    TextColorHex = "#4ADE80", FillHex = "", DropShadow = true
                }
            };

            CurrentPage.Elements.Add(el);
            _selectedElementIdx = CurrentPage.Elements.Count - 1;
            _selectedIndices.Clear();
            _selectedIndices.Add(_selectedElementIdx);
            RefreshAll(true);
        }

        private void AddElement(string kind)
        {
            bool isShape = kind == "Rect" || kind == "Ellipse" || kind == "Triangle" || kind == "Star";
            double spawnX = CurrentPage.IsCrawl && _canvasScroll != null
                ? Math.Round(Math.Clamp((_canvasScroll.HorizontalOffset / Scale) + 200.0, 40, Math.Max(40, EffectiveDesignWidth - 260)))
                : 200;
            double spawnY = CurrentPage.IsRoller && _canvasScroll != null
                ? Math.Round(Math.Clamp((_canvasScroll.VerticalOffset / Scale) + 200.0, 40, Math.Max(40, EffectiveDesignHeight - 140)))
                : 400;
            var el = new CgElement
            {
                Kind = kind,
                Name = $"{kind} {CurrentPage.Elements.Count + 1}",
                X = spawnX,
                Y = spawnY,
                W = kind switch
                {
                    "Clock" or "Timer" => 260,
                    "Badge" => 170,
                    "Ellipse" or "Triangle" or "Star" => 180,
                    "ProgressBar" => 460,
                    _ => 520
                },
                H = kind switch
                {
                    "Line" => 12,
                    "Badge" => 52,
                    "ProgressBar" => 42,
                    "Ellipse" or "Triangle" or "Star" => 180,
                    "Rect" => 120,
                    _ => 80
                },
                Text = kind == "Text" ? "New Title Text" : (kind == "Badge" ? "LIVE" : ""),
                FillHex = kind switch
                {
                    "Badge" => "#DC2626",
                    "Star" => "#F59E0B",
                    "Triangle" => "#0284C7",
                    "ProgressBar" => "#1E293B",
                    "Line" => "#38BDF8",
                    "Timer" => "#0F172A",
                    _ => isShape ? "#1E293B" : ""
                },
                GradientHex = kind == "Badge" ? "#991B1B" : (kind == "ProgressBar" ? "#38BDF8" : ""),
                BorderHex = kind == "ProgressBar" ? "#22C55E" : "#38BDF8",
                BorderWidth = isShape ? 2 : (kind == "Line" ? 4 : 0),
                CornerRadius = kind == "Badge" ? 26 : (kind == "ProgressBar" ? 18 : 10),
                FontSize = kind == "Badge" ? 26 : (kind == "ProgressBar" ? 22 : 42),
                TextAlign = kind == "Badge" ? "Left" : "Left",
                TimerAnchorUtcTicks = kind == "Timer" ? DateTime.UtcNow.Ticks : 0,
                StepIndex = CurrentPage.IsMultiPage ? Math.Clamp(CurrentPage.ActiveStepIndex, 0, Math.Clamp(CurrentPage.MultiPageStepCount, 2, 10) - 1) : -1
            };
            CurrentPage.Elements.Add(el);
            _selectedElementIdx = CurrentPage.Elements.Count - 1;
            _selectedIndices.Clear();
            _selectedIndices.Add(_selectedElementIdx);
            RefreshAll(true);
        }

        private void AddImageElement()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Images (*.png;*.jpg;*.jpeg;*.gif;*.bmp)|*.png;*.jpg;*.jpeg;*.gif;*.bmp|All Files (*.*)|*.*" };
            if (dlg.ShowDialog(this) != true) return;
            var el = new CgElement
            {
                Kind = "Image",
                Name = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName),
                ImagePath = dlg.FileName,
                X = 120, Y = 80, W = 320, H = 180,
                FillHex = "",
                StepIndex = CurrentPage.IsMultiPage ? Math.Clamp(CurrentPage.ActiveStepIndex, 0, Math.Clamp(CurrentPage.MultiPageStepCount, 2, 10) - 1) : -1
            };
            CurrentPage.Elements.Add(el);
            _selectedElementIdx = CurrentPage.Elements.Count - 1;
            _selectedIndices.Clear();
            _selectedIndices.Add(_selectedElementIdx);
            RefreshAll(true);
        }

        private void MoveLayer(int delta)
        {
            int idx = _selectedElementIdx;
            int next = idx + delta;
            if (idx < 0 || next < 0 || next >= CurrentPage.Elements.Count) return;
            var item = CurrentPage.Elements[idx];
            CurrentPage.Elements.RemoveAt(idx);
            CurrentPage.Elements.Insert(next, item);
            _selectedElementIdx = next;
            _selectedIndices.Clear();
            _selectedIndices.Add(_selectedElementIdx);
            RefreshAll(true);
        }

        private void DuplicateLayer()
        {
            var indices = GetEffectiveSelectionIndices();
            if (indices.Count == 0) return;
            _selectedIndices.Clear();
            foreach (int i in indices)
            {
                var copy = CurrentPage.Elements[i].Clone();
                copy.Name = MakeUniqueCopyName(copy.Name, CurrentPage.Elements.Select(e => e.Name));
                copy.X += 24; copy.Y += 24;
                CurrentPage.Elements.Add(copy);
                _selectedIndices.Add(CurrentPage.Elements.Count - 1);
            }
            _selectedElementIdx = CurrentPage.Elements.Count - 1;
            RefreshAll(true);
        }

        private void ToggleLayerVisibility()
        {
            var indices = GetEffectiveSelectionIndices();
            if (indices.Count == 0) return;
            foreach (int i in indices)
                CurrentPage.Elements[i].Visible = !CurrentPage.Elements[i].Visible;
            RefreshAll(true);
        }

        private void DeleteLayer()
        {
            var indices = GetEffectiveSelectionIndices();
            if (indices.Count == 0) return;
            for (int k = indices.Count - 1; k >= 0; k--)
                CurrentPage.Elements.RemoveAt(indices[k]);
            _selectedIndices.Clear();
            _selectedElementIdx = Math.Min(indices[0], CurrentPage.Elements.Count - 1);
            if (_selectedElementIdx >= 0) _selectedIndices.Add(_selectedElementIdx);
            RefreshAll(true);
        }

        private string? PromptForPageName(string dialogTitle, string defaultName)
        {
            var dlg = new Window
            {
                Title = dialogTitle,
                Width = 400,
                MinHeight = 175,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 29, 44)),
                Foreground = System.Windows.Media.Brushes.White
            };

            var sp = new StackPanel { Margin = new Thickness(14) };
            sp.Children.Add(new TextBlock
            {
                Text = "Enter CG Page Name:",
                FontSize = 12,
                Foreground = System.Windows.Media.Brushes.LightGray,
                Margin = new Thickness(0, 0, 0, 6)
            });

            var tb = new TextBox
            {
                Text = defaultName,
                Height = 28,
                FontSize = 12.5,
                Padding = new Thickness(6, 3, 6, 3),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(12, 16, 25)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248))
            };
            sp.Children.Add(tb);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var btnCancel = new Button
            {
                Content = "Cancel", Width = 78, Height = 28, Margin = new Thickness(0, 0, 8, 0),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
                Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                IsCancel = true
            };
            var btnOk = new Button
            {
                Content = "OK", Width = 78, Height = 28,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235)),
                Foreground = System.Windows.Media.Brushes.White, FontWeight = FontWeights.SemiBold, BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                IsDefault = true
            };
            btnOk.Click += (_, __) =>
            {
                if (!string.IsNullOrWhiteSpace(tb.Text))
                    dlg.DialogResult = true;
            };
            btnRow.Children.Add(btnCancel);
            btnRow.Children.Add(btnOk);
            sp.Children.Add(btnRow);
            dlg.Content = sp;

            dlg.Loaded += (_, __) => { tb.Focus(); tb.SelectAll(); };
            return dlg.ShowDialog() == true ? tb.Text.Trim() : null;
        }

        private void RenameCurrentPage()
        {
            string? newName = PromptForPageName("Rename CG Page", CurrentPage.Name);
            if (string.IsNullOrWhiteSpace(newName)) return;
            CurrentPage.Name = newName;
            RefreshPageDropdown();
            RefreshAll(true);
        }

        private void ShowNewPageMenu(Button anchor)
        {
            var menu = new ContextMenu();
            void AddTo(ItemsControl parent, string header, Action action)
            {
                var mi = new MenuItem { Header = header };
                mi.Click += (_, __) => action();
                parent.Items.Add(mi);
            }

            AddTo(menu, "📄  Blank Page (1920×1080)", CreateNewPage);

            // User-saved reusable templates (persisted across all show files)
            var userTemplates = LocalCgStore.LoadUserTemplates();
            var mUser = new MenuItem { Header = $"⭐  My Saved Templates ({userTemplates.Count})" };
            AddTo(mUser, "⭐  Save Current Page as Template...", SaveCurrentPageAsTemplate);
            if (userTemplates.Count > 0)
            {
                mUser.Items.Add(new Separator());
                foreach (var tpl in userTemplates)
                {
                    var capturedTpl = tpl;
                    AddTo(mUser, $"📄  {capturedTpl.Name}", () => CreatePageFromUserTemplate(capturedTpl));
                }
                mUser.Items.Add(new Separator());
                var mDel = new MenuItem { Header = "🗑  Delete Saved Template" };
                foreach (var tpl in userTemplates)
                {
                    string delName = tpl.Name;
                    AddTo(mDel, $"✕  {delName}", () =>
                    {
                        if (MessageBox.Show(this, $"Delete saved template '{delName}'?", "Delete Template", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                            LocalCgStore.DeleteUserTemplate(delName);
                    });
                }
                mUser.Items.Add(mDel);
            }
            menu.Items.Add(mUser);

            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = "🎬  ANIMATED KEYFRAME SAMPLES", IsEnabled = false, FontWeight = FontWeights.Bold });

            AddTo(menu, "🎬  Lower Third (IN → HOLD → OUT)", () => CreateAnimatedSamplePage("LowerThird", "Animated Lower Third"));
            AddTo(menu, "👥  Dual Guest Split Lower Third (IN → HOLD → OUT)", () => CreateAnimatedSamplePage("DualGuestLT", "Dual Guest Lower Third"));
            AddTo(menu, "📍  Location Band + LIVE (IN → HOLD → OUT)", () => CreateAnimatedSamplePage("LocationBand", "Animated Location Band"));
            AddTo(menu, "💬  Live Caption Card (IN → HOLD → OUT)", () => CreateAnimatedSamplePage("LiveCaption", "Animated Live Caption"));
            AddTo(menu, "🚨  Breaking News Banner (IN → HOLD → OUT)", () => CreateAnimatedSamplePage("BreakingNews", "Animated Breaking News"));
            AddTo(menu, "🔴  LIVE + Clock Bug (IN → HOLD → OUT)", () => CreateAnimatedSamplePage("LiveClockBug", "Animated LIVE + Clock"));
            AddTo(menu, "📡  Coming Up Next Banner (IN → HOLD → OUT)", () => CreateAnimatedSamplePage("ComingUpNext", "Coming Up Next"));
            AddTo(menu, "📰  Editorial Quote Card (IN → HOLD → OUT)", () => CreateAnimatedSamplePage("QuoteCard", "Animated Quote Card"));
            AddTo(menu, "⚽  Sports Scorebug (IN → HOLD → OUT)", () => CreateAnimatedSamplePage("SportsScorebug", "Sports Scorebug"));
            AddTo(menu, "⏱  Event Countdown Banner (IN → HOLD → OUT)", () => CreateAnimatedSamplePage("CountdownBanner", "Event Countdown"));
            AddTo(menu, "🏆  Winner / Award Reveal (IN → HOLD → OUT)", () => CreateAnimatedSamplePage("AwardReveal", "Award Reveal"));
            AddTo(menu, "💬  Social Media Comment Card (IN → HOLD → OUT)", () => CreateAnimatedSamplePage("SocialComment", "Social Comment"));
            AddTo(menu, "📊  Live Audience Poll (IN → HOLD → OUT)", () => CreateAnimatedSamplePage("LivePoll", "Live Audience Poll"));
            AddTo(menu, "🔔  Subscribe / Bell Reminder (IN → HOLD → OUT)", () => CreateAnimatedSamplePage("SubscribeBar", "Subscribe Reminder"));
            AddTo(menu, "⭐  Floating Promo Card (Looping)", () => CreateAnimatedSamplePage("FloatingPromo", "Animated Promo Card"));
            AddTo(menu, "📢  Sponsor / Partner Bug (Looping)", () => CreateAnimatedSamplePage("SponsorBug", "Sponsor Bug"));

            menu.PlacementTarget = anchor;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void SaveCurrentPageAsTemplate()
        {
            var dlg = new Window
            {
                Title = "Save Page as Reusable Template",
                Width = 420,
                MinHeight = 185,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                Owner = this,
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(15, 23, 42)),
                Foreground = System.Windows.Media.Brushes.White
            };
            var sp = new StackPanel { Margin = new Thickness(14) };
            sp.Children.Add(new TextBlock
            {
                Text = "Template name (available in '+ New Page ▾ → My Saved Templates'):",
                FontSize = 11.5, Foreground = System.Windows.Media.Brushes.LightGray, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap
            });
            var tb = new TextBox
            {
                Text = CurrentPage.Name ?? "My Template",
                Height = 28, FontSize = 12, Padding = new Thickness(6, 3, 6, 3),
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59)),
                Foreground = System.Windows.Media.Brushes.White,
                BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248))
            };
            tb.SelectAll();
            sp.Children.Add(tb);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var ok = new Button { Content = "⭐ Save Template", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 6, 0), IsDefault = true, Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(180, 83, 9)), Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
            var cancel = new Button { Content = "Cancel", Padding = new Thickness(12, 4, 12, 4), IsCancel = true, Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)), Foreground = System.Windows.Media.Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
            ok.Click += (_, __) => { dlg.DialogResult = true; dlg.Close(); };
            btns.Children.Add(ok);
            btns.Children.Add(cancel);
            sp.Children.Add(btns);
            dlg.Content = sp;
            dlg.Loaded += (_, __) => tb.Focus();

            if (dlg.ShowDialog() != true) return;
            string name = tb.Text.Trim();
            if (string.IsNullOrWhiteSpace(name)) return;

            LocalCgStore.SaveUserTemplate(CurrentPage, name);
            MessageBox.Show(this, $"Saved template '{name}'.\nUse '+ New Page ▾ → ⭐ My Saved Templates' to add it to any show.", "Template Saved", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void CreatePageFromUserTemplate(CgPage template)
        {
            string baseName = string.IsNullOrWhiteSpace(template.Name) ? "Template Page" : template.Name;
            string pageName = baseName;
            int n = 2;
            while (_pages.Any(p => string.Equals(p.Name, pageName, StringComparison.OrdinalIgnoreCase)))
                pageName = $"{baseName} {n++}";

            var page = template.Clone(pageName);
            _pages.Add(page);
            _pageIndex = _pages.Count - 1;
            _selectedElementIdx = page.Elements.Count > 0 ? page.Elements.Count - 1 : -1;
            _selectedIndices.Clear();
            if (_selectedElementIdx >= 0) _selectedIndices.Add(_selectedElementIdx);
            RefreshPageDropdown();
            RefreshAll(true);
            UpdateOnAirButton();
        }

        private void CreateAnimatedSamplePage(string templateKey, string defaultBaseName)
        {
            string? pageName = PromptForPageName($"New {defaultBaseName}", $"{defaultBaseName} {_pages.Count + 1}");
            if (string.IsNullOrWhiteSpace(pageName)) return;
            var page = LocalCgTimeline.CreateSampleAnimatedPage(templateKey, pageName);
            _pages.Add(page);
            _pageIndex = _pages.Count - 1;
            _selectedIndices.Clear();
            _selectedElementIdx = page.Elements.Count > 0 ? 0 : -1;
            if (_selectedElementIdx >= 0) _selectedIndices.Add(_selectedElementIdx);
            RefreshPageDropdown();
            RefreshAll(true);
        }

        private void CreateNewPage()
        {
            string? pageName = PromptForPageName("New CG Page", $"CG Page {_pages.Count + 1}");
            if (string.IsNullOrWhiteSpace(pageName)) return;
            var page = new CgPage { Name = pageName };
            _pages.Add(page);
            _pageIndex = _pages.Count - 1;
            _selectedIndices.Clear();
            _selectedElementIdx = -1;
            RefreshPageDropdown();
            RefreshAll(true);
        }

        private void CreateNewRollerPage()
        {
            string? pageName = PromptForPageName("New End Credits Roller Page", $"End Credits {_pages.Count + 1}");
            if (string.IsNullOrWhiteSpace(pageName)) return;
            var page = new CgPage
            {
                Name = pageName,
                PageType = "Roller",
                RollerSpeedPxPerSec = 90,
                RollerLoop = false,
                Elements = new List<CgElement>
                {
                    new CgElement
                    {
                        Name = "Credits Header",
                        Kind = "Text",
                        X = 260, Y = 40, W = 1400, H = 90,
                        Text = "END CREDITS",
                        FontFamily = "Segoe UI", FontSize = 62, Bold = true,
                        TextAlign = "Center", VerticalAlign = "Top",
                        TextColorHex = "#38BDF8", OutlineColorHex = "#000000", OutlineWidth = 2,
                        FillHex = "", DropShadow = true
                    },
                    new CgElement
                    {
                        Name = "Divider Bar",
                        Kind = "Rect",
                        X = 560, Y = 140, W = 800, H = 6,
                        FillHex = "#38BDF8", CornerRadius = 3, Opacity = 0.9
                    },
                    new CgElement
                    {
                        Name = "Credits Roll Body",
                        Kind = "Text",
                        X = 260, Y = 180, W = 1400, H = 840,
                        Text = "PRODUCED BY\nStudio Broadcast Team\n\nDIRECTED BY\nAlex Rivera\n\nTECHNICAL DIRECTOR\nSam Patel\n\nCAMERA OPERATORS\nCamera 1 — Priya Sharma\nCamera 2 — Rohan Kulkarni\nCamera 3 — Maya Nair\n\nGRAPHICS & CG\nDecklinkSwitcher Live CG\n\nAUDIO ENGINEER\nVikram Joshi\n\nTHANK YOU FOR WATCHING",
                        FontFamily = "Segoe UI", FontSize = 40, Bold = true,
                        TextAlign = "Center", VerticalAlign = "Top",
                        TextColorHex = "#FFFFFF", OutlineColorHex = "#000000", OutlineWidth = 2,
                        FillHex = "", DropShadow = true
                    }
                }
            };
            _pages.Add(page);
            _pageIndex = _pages.Count - 1;
            _selectedIndices.Clear();
            _selectedElementIdx = page.Elements.Count - 1;
            _selectedIndices.Add(_selectedElementIdx);
            RefreshPageDropdown();
            RefreshAll(true);
        }

        private void CreateNewCrawlPage()
        {
            string? pageName = PromptForPageName("New Horizontal Credits Crawl Page", $"Credits Crawl {_pages.Count + 1}");
            if (string.IsNullOrWhiteSpace(pageName)) return;
            var page = new CgPage
            {
                Name = pageName,
                PageType = "Crawl",
                RollerSpeedPxPerSec = 140,
                CrawlWidthPx = 3840,
                RollerLoop = true,
                Elements = new List<CgElement>
                {
                    new CgElement
                    {
                        Name = "Crawl BG Strip (Static)",
                        Kind = "Rect",
                        X = 0, Y = 940, W = 1920, H = 90,
                        FillHex = "#0F172A", GradientHex = "#1E293B",
                        BorderHex = "#38BDF8", BorderWidth = 2, CornerRadius = 0, Opacity = 0.92,
                        StayStaticOnRoller = true
                    },
                    new CgElement
                    {
                        Name = "Crawling Credits Text",
                        Kind = "Text",
                        X = 40, Y = 950, W = 3760, H = 70,
                        Text = "PRODUCED BY: Studio Broadcast Team   •   DIRECTED BY: Alex Rivera   •   TECHNICAL DIRECTOR: Sam Patel   •   CAMERAS: Priya Sharma, Rohan Kulkarni, Maya Nair   •   AUDIO: Vikram Joshi   •   THANK YOU FOR WATCHING",
                        FontFamily = "Segoe UI", FontSize = 36, Bold = true,
                        TextAlign = "Left", VerticalAlign = "Middle",
                        TextColorHex = "#FFFFFF", OutlineColorHex = "#000000", OutlineWidth = 1,
                        FillHex = "", DropShadow = true,
                        StayStaticOnRoller = false
                    },
                    new CgElement
                    {
                        Name = "Left Badge BG (Static)",
                        Kind = "Rect",
                        X = 0, Y = 940, W = 250, H = 90,
                        FillHex = "#0E7490", GradientHex = "#155E75",
                        CornerRadius = 0, Opacity = 1.0,
                        StayStaticOnRoller = true
                    },
                    new CgElement
                    {
                        Name = "Left Badge Label (Static)",
                        Kind = "Text",
                        X = 0, Y = 946, W = 250, H = 78,
                        Text = "CREDITS",
                        FontFamily = "Segoe UI", FontSize = 34, Bold = true,
                        TextAlign = "Center", VerticalAlign = "Middle",
                        TextColorHex = "#FFFFFF", FillHex = "", DropShadow = true,
                        StayStaticOnRoller = true
                    }
                }
            };
            _pages.Add(page);
            _pageIndex = _pages.Count - 1;
            _selectedIndices.Clear();
            _selectedElementIdx = 1;
            _selectedIndices.Add(_selectedElementIdx);
            RefreshPageDropdown();
            RefreshAll(true);
        }

        private void CreateNewMultiPage()
        {
            string? name = PromptForPageName("New Multi-Page CG", $"Multi-Page {_pages.Count + 1}");
            if (string.IsNullOrWhiteSpace(name)) return;
            StopTestAnimIfRunning();
            _timelinePanel?.ClearKeyframeSelection();
            var page = new CgPage
            {
                Name = name.Trim(),
                PageType = "MultiPage",
                MultiPageStepCount = 3,
                ActiveStepIndex = 0,
                AnimationType = "SlideLeft",
                AnimationDurationMs = 420,
                Elements = new List<CgElement>
                {
                    new CgElement
                    {
                        Name = "Shared Panel BG",
                        Kind = "Rect",
                        X = 120, Y = 720, W = 1680, H = 260,
                        FillHex = "#0F172A", GradientHex = "#1E293B",
                        BorderHex = "#38BDF8", BorderWidth = 3, CornerRadius = 14, Opacity = 0.94,
                        StepIndex = -1
                    },
                    new CgElement
                    {
                        Name = "Shared Header Badge",
                        Kind = "Badge",
                        X = 150, Y = 696, W = 320, H = 52,
                        Text = "KEY HIGHLIGHTS",
                        FontFamily = "Segoe UI", FontSize = 24, Bold = true, UpperCase = true,
                        TextColorHex = "#FFFFFF", FillHex = "#0284C7", GradientHex = "#0369A1",
                        CornerRadius = 26, Opacity = 1.0,
                        StepIndex = -1
                    },
                    new CgElement
                    {
                        Name = "Step 1 Title",
                        Kind = "Text",
                        X = 170, Y = 775, W = 1580, H = 72,
                        Text = "1. FIRST TALKING POINT",
                        FontFamily = "Segoe UI", FontSize = 48, Bold = true,
                        TextColorHex = "#38BDF8", FillHex = "", DropShadow = true,
                        AnimationType = "SlideLeft", AnimationOutType = "Fade",
                        StepIndex = 0
                    },
                    new CgElement
                    {
                        Name = "Step 1 Body",
                        Kind = "Text",
                        X = 170, Y = 855, W = 1580, H = 90,
                        Text = "Edit Step 1 details here. Click Steps 1, 2, 3 in the toolbar to edit each reveal.",
                        FontFamily = "Segoe UI", FontSize = 32, Bold = false,
                        TextColorHex = "#E2E8F0", FillHex = "", DropShadow = true,
                        AnimationType = "SlideUp", AnimationDelayMs = 120, AnimationOutType = "Fade",
                        StepIndex = 0
                    },
                    new CgElement
                    {
                        Name = "Step 2 Title",
                        Kind = "Text",
                        X = 170, Y = 775, W = 1580, H = 72,
                        Text = "2. SECOND TALKING POINT",
                        FontFamily = "Segoe UI", FontSize = 48, Bold = true,
                        TextColorHex = "#4ADE80", FillHex = "", DropShadow = true,
                        AnimationType = "SlideLeft", AnimationOutType = "Fade",
                        StepIndex = 1
                    },
                    new CgElement
                    {
                        Name = "Step 2 Body",
                        Kind = "Text",
                        X = 170, Y = 855, W = 1580, H = 90,
                        Text = "Shared background & header stay rock-steady while Step 2 animates in smoothly.",
                        FontFamily = "Segoe UI", FontSize = 32, Bold = false,
                        TextColorHex = "#E2E8F0", FillHex = "", DropShadow = true,
                        AnimationType = "SlideUp", AnimationDelayMs = 120, AnimationOutType = "Fade",
                        StepIndex = 1
                    },
                    new CgElement
                    {
                        Name = "Step 3 Title",
                        Kind = "Text",
                        X = 170, Y = 775, W = 1580, H = 72,
                        Text = "3. FINAL SUMMARY & TAKEAWAY",
                        FontFamily = "Segoe UI", FontSize = 48, Bold = true,
                        TextColorHex = "#FBBF24", FillHex = "", DropShadow = true,
                        AnimationType = "SlideLeft", AnimationOutType = "Fade",
                        StepIndex = 2
                    },
                    new CgElement
                    {
                        Name = "Step 3 Body",
                        Kind = "Text",
                        X = 170, Y = 855, W = 1580, H = 90,
                        Text = "Jump to any step directly or use Prev / Next on the switcher without taking CG off air.",
                        FontFamily = "Segoe UI", FontSize = 32, Bold = false,
                        TextColorHex = "#E2E8F0", FillHex = "", DropShadow = true,
                        AnimationType = "SlideUp", AnimationDelayMs = 120, AnimationOutType = "Fade",
                        StepIndex = 2
                    }
                }
            };
            _pages.Add(page);
            _pageIndex = _pages.Count - 1;
            _selectedIndices.Clear();
            _selectedElementIdx = 2;
            _selectedIndices.Add(_selectedElementIdx);
            RefreshPageDropdown();
            RefreshAll(true);
        }

        private void DuplicatePage()
        {
            StopTestAnimIfRunning();
            _timelinePanel?.ClearKeyframeSelection();
            string uniqueName = MakeUniqueCopyName(CurrentPage.Name, _pages.Select(p => p.Name));
            var copy = CurrentPage.Clone(uniqueName);
            _pages.Add(copy);
            _pageIndex = _pages.Count - 1;
            _selectedElementIdx = copy.Elements.Count - 1;
            _selectedIndices.Clear();
            if (_selectedElementIdx >= 0) _selectedIndices.Add(_selectedElementIdx);
            RefreshPageDropdown();
            RefreshAll(true);
        }

        private void DeletePage()
        {
            if (_pages.Count <= 1) return;
            StopTestAnimIfRunning();
            _timelinePanel?.ClearKeyframeSelection();
            _pages.RemoveAt(_pageIndex);
            _pageIndex = Math.Clamp(_pageIndex, 0, _pages.Count - 1);
            _selectedElementIdx = CurrentPage.Elements.Count - 1;
            _selectedIndices.Clear();
            if (_selectedElementIdx >= 0) _selectedIndices.Add(_selectedElementIdx);
            RefreshPageDropdown();
            RefreshAll(true);
        }

        private void ImportSvgFile()
        {
            var ofd = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Import SVG (Figma / Illustrator)",
                Filter = "SVG Files (*.svg)|*.svg|All Files (*.*)|*.*"
            };
            if (ofd.ShowDialog(this) != true) return;
            try
            {
                var imported = LocalCgSvgImporter.ImportFile(ofd.FileName);
                if (imported.Count == 0)
                {
                    MessageBox.Show(this, "No editable shapes or text were found in this SVG file.", "Import SVG", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                int startIdx = CurrentPage.Elements.Count;
                CurrentPage.Elements.AddRange(imported);
                _selectedIndices.Clear();
                for (int i = startIdx; i < CurrentPage.Elements.Count; i++)
                    _selectedIndices.Add(i);
                _selectedElementIdx = CurrentPage.Elements.Count - 1;
                RefreshAll(true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not import SVG:\n{ex.Message}", "Import SVG", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ImportPsdFile()
        {
            var ofd = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Import Photoshop PSD (Multi-Layer)",
                Filter = "Photoshop Files (*.psd)|*.psd|All Files (*.*)|*.*"
            };
            if (ofd.ShowDialog(this) != true) return;
            try
            {
                var imported = LocalCgPsdImporter.ImportFile(ofd.FileName, importTextLayersAsEditableText: true);
                if (imported.Count == 0)
                {
                    MessageBox.Show(this, "No visible layers were found in this PSD file.", "Import PSD", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                int startIdx = CurrentPage.Elements.Count;
                CurrentPage.Elements.AddRange(imported);
                _selectedIndices.Clear();
                for (int i = startIdx; i < CurrentPage.Elements.Count; i++)
                    _selectedIndices.Add(i);
                _selectedElementIdx = CurrentPage.Elements.Count - 1;
                RefreshAll(true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not import PSD:\n{ex.Message}", "Import PSD", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ExportPng()
        {
            var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "PNG Image (*.png)|*.png", FileName = $"{CurrentPage.Name}.png" };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                using var bmp = LocalCgRenderer.RenderPage1080(CurrentPage);
                bmp.Save(dlg.FileName, ImageFormat.Png);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not export PNG:\n{ex.Message}", "Export PNG", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ExportCasparHtml()
        {
            string safeName = string.Join("_", (CurrentPage.Name ?? "cg_template").Split(System.IO.Path.GetInvalidFileNameChars()));
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "CasparCG HTML5 Template (*.html)|*.html",
                FileName = $"{safeName}.html"
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                string html = LocalCgCasparHtmlExporter.GenerateHtml(CurrentPage);
                System.IO.File.WriteAllText(dlg.FileName, html, new System.Text.UTF8Encoding(false));
                MessageBox.Show(
                    this,
                    $"Exported CasparCG HTML5 template:\n{dlg.FileName}\n\n" +
                    "CasparCG commands:\n" +
                    "  • CG 1-20 ADD 1 \"template_name\" 1 \"{\\\"f0\\\":\\\"Text\\\"}\"\n" +
                    "  • CG 1-20 UPDATE 1 \"{\\\"f0\\\":\\\"New Text\\\"}\"\n" +
                    "  • CG 1-20 STOP 1\n\n" +
                    "Browser preview: open the .html file and press [Space] to Play/Stop.",
                    "Export CasparCG HTML",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not export HTML:\n{ex.Message}", "Export CasparCG HTML", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void UpdateDesignerTitle()
        {
            string fileLabel = string.IsNullOrWhiteSpace(_currentShowFilePath)
                ? "Unsaved Show"
                : System.IO.Path.GetFileName(_currentShowFilePath);
            Title = $"Local CG Designer (1920×1080) — {fileLabel}";
        }

        private void NewShowFile()
        {
            var confirm = MessageBox.Show(
                this,
                "Start a new blank CG show file?\nAny unsaved changes to the current pages will be replaced.",
                "New CG Show File",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            StopTestAnimIfRunning();
            _timelinePanel?.ClearKeyframeSelection();
            _currentShowFilePath = null;
            _pages.Clear();
            _pages.Add(new CgPage { Name = "CG Page 1", AnimationType = "SlideLeft", AnimationDurationMs = 450 });
            _pageIndex = 0;
            _selectedIndices.Clear();
            _selectedElementIdx = -1;
            UpdateDesignerTitle();
            RefreshPageDropdown();
            RefreshAll(true);
        }

        private void SaveShowFile()
        {
            if (string.IsNullOrWhiteSpace(_currentShowFilePath))
            {
                SaveShowFileAs();
                return;
            }
            try
            {
                File.WriteAllText(_currentShowFilePath, JsonSerializer.Serialize(_pages, new JsonSerializerOptions { WriteIndented = true }));
                LocalCgStore.SavePages(_pages);
                UpdateDesignerTitle();
                MessageBox.Show(this, $"Saved all {_pages.Count} CG page(s) to:\n{_currentShowFilePath}", "Local CG Designer", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Failed to save file: {ex.Message}", "Local CG Designer", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void SaveShowFileAs()
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save CG Show As (All Pages)",
                Filter = "CG Show — All Pages (*.cgshow.json)|*.cgshow.json|JSON (*.json)|*.json",
                FileName = string.IsNullOrWhiteSpace(_currentShowFilePath)
                    ? $"LocalCG_Show_{DateTime.Now:yyyyMMdd_HHmm}.cgshow.json"
                    : System.IO.Path.GetFileName(_currentShowFilePath)
            };
            if (!string.IsNullOrWhiteSpace(_currentShowFilePath))
            {
                string? dir = System.IO.Path.GetDirectoryName(_currentShowFilePath);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;
            }
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                _currentShowFilePath = dlg.FileName;
                File.WriteAllText(_currentShowFilePath, JsonSerializer.Serialize(_pages, new JsonSerializerOptions { WriteIndented = true }));
                LocalCgStore.SavePages(_pages);
                UpdateDesignerTitle();
                MessageBox.Show(this, $"Saved all {_pages.Count} CG page(s) to:\n{_currentShowFilePath}", "Local CG Designer", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Failed to save file:\n{ex.Message}", "Local CG Designer", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ImportJson()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Open CG Show (All Pages) or Import Single CG Page",
                Filter = "CG Files (*.cgshow.json;*.cg.json;*.json)|*.cgshow.json;*.cg.json;*.json|All Files (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                string raw = File.ReadAllText(dlg.FileName).Trim();
                if (raw.StartsWith("["))
                {
                    var loadedList = JsonSerializer.Deserialize<List<CgPage>>(raw);
                    if (loadedList == null || loadedList.Count == 0)
                    {
                        MessageBox.Show(this, "No CG pages found in this file.", "Local CG Designer");
                        return;
                    }

                    var choice = MessageBox.Show(
                        this,
                        $"Found {loadedList.Count} CG page(s) in file.\n\n• Click YES to replace all current pages with this saved show.\n• Click NO to append these pages to your current list.\n• Click CANCEL to abort.",
                        "Open CG Show",
                        MessageBoxButton.YesNoCancel,
                        MessageBoxImage.Question);

                    if (choice == MessageBoxResult.Cancel) return;
                    if (choice == MessageBoxResult.Yes)
                    {
                        _pages.Clear();
                        _pages.AddRange(loadedList);
                        _pageIndex = 0;
                        _currentShowFilePath = dlg.FileName;
                        UpdateDesignerTitle();
                    }
                    else
                    {
                        _pages.AddRange(loadedList);
                        _pageIndex = _pages.Count - loadedList.Count;
                    }
                    _selectedIndices.Clear();
                    _selectedElementIdx = CurrentPage.Elements.Count > 0 ? 0 : -1;
                    if (_selectedElementIdx >= 0) _selectedIndices.Add(_selectedElementIdx);
                    RefreshPageDropdown();
                    RefreshAll(true);
                    return;
                }

                var loaded = JsonSerializer.Deserialize<CgPage>(raw);
                if (loaded != null)
                {
                    _pages.Add(loaded);
                    _pageIndex = _pages.Count - 1;
                    _selectedIndices.Clear();
                    _selectedElementIdx = loaded.Elements.Count - 1;
                    if (_selectedElementIdx >= 0) _selectedIndices.Add(_selectedElementIdx);
                    RefreshPageDropdown();
                    RefreshAll(true);
                }
            }
            catch (Exception ex) { MessageBox.Show(this, $"Failed to load CG JSON: {ex.Message}", "Local CG Designer"); }
        }
    }
}
