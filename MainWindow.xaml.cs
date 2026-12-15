using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AhsAnnotate.Controls;
using AhsAnnotate.Models;
using AhsAnnotate.Services;
using Microsoft.Win32;

namespace AhsAnnotate;

public partial class MainWindow : Window
{
    private enum ViewMode { FitWidth, FitPage, Free }

    private OpenDocument? _doc;
    private int _page;
    private List<Stroke> _strokes = new();
    private readonly Stack<UndoEntry> _undo = new();
    private readonly Stack<UndoEntry> _redo = new();

    private ViewMode _mode = ViewMode.FitWidth;
    private bool _applyingFit;
    private bool _pendingFit;
    private bool _fullscreen;
    private WindowState _prevState;
    private WindowStyle _prevStyle;
    private ResizeMode _prevResize;
    private bool _prevTopmost;
    private Rect _prevBounds;
    private double _topBarHeight;
    private double _fullscreenShiftApplied;

    // Page render cache: previous / current / next bitmaps only, at the
    // current render DPI, so slide changes swap instantly with no white
    // flash and no transition effect. Latest render request always wins.
    private readonly Dictionary<int, BitmapSource> _pageCache = new();
    private OpenDocument? _cacheDoc;
    private int _cacheDpi;
    private OpenDocument? _displayedDoc;
    private int _displayedPage = -1;
    private int _pendingEntryDirection;
    private bool _fitWidthOnNextSwap;
    private int _renderSeq;
    private CancellationTokenSource? _renderCts;
    private CancellationTokenSource? _prefetchCts;
    private readonly DispatcherTimer _renderTimer;
    private readonly DispatcherTimer _autosaveTimer;
    private CancellationTokenSource? _thumbCts;
    private bool _thumbsLoaded;
    private bool _suppressThumbSelection;
    /// <summary>True once the window starts closing (incl. update restart):
    /// timers and async continuations must not touch UI after this.</summary>
    private bool _closing;

    /// <summary>Undo unit: added/removed strokes plus select-tool transforms.</summary>
    private sealed record UndoEntry(List<Stroke> Added, List<Stroke> Removed,
                                    List<TransformItem>? Transforms = null);

    private readonly string? _initialFile;

    /// <summary>
    /// Belt-and-braces after InitializeComponent: if the generated Connect()
    /// ever leaves a named field null (stale BAML / namescope mismatch —
    /// the v0.2.4 startup crash), resolve it from the namescope instead of
    /// crashing on first use.
    /// </summary>
    private void EnsureNamedElements()
    {
        PenPop ??= FindName("PenPop") as Border;
        EraserPop ??= FindName("EraserPop") as Border;
        ShapesPop ??= FindName("ShapesPop") as Border;
        RadialCanvas ??= FindName("RadialCanvas") as System.Windows.Controls.Canvas;
        Canvas ??= FindName("Canvas") as Controls.PageCanvas;
        Stage ??= FindName("Stage") as Grid;
        Toolbar ??= FindName("Toolbar") as Border;
        Grip ??= FindName("Grip") as Border;
        PointerBtn ??= FindName("PointerBtn") as Button;
        PenBtn ??= FindName("PenBtn") as Button;
        HighlighterBtn ??= FindName("HighlighterBtn") as Button;
        EraserBtn ??= FindName("EraserBtn") as Button;
        SelectBtn ??= FindName("SelectBtn") as Button;
        ShapesBtn ??= FindName("ShapesBtn") as Button;
        LaserBtn ??= FindName("LaserBtn") as Button;
        RulerBtn ??= FindName("RulerBtn") as Button;
        ProtractorBtn ??= FindName("ProtractorBtn") as Button;
        LockBtn ??= FindName("LockBtn") as Button;
        LockIcon ??= FindName("LockIcon") as System.Windows.Shapes.Path;
        FitWidthBtn ??= FindName("FitWidthBtn") as Button;
        FitPageBtn ??= FindName("FitPageBtn") as Button;
        FreeZoomBtn ??= FindName("FreeZoomBtn") as Button;
        UndoBtn ??= FindName("UndoBtn") as Button;
        RedoBtn ??= FindName("RedoBtn") as Button;
        ZoomLabel ??= FindName("ZoomLabel") as TextBlock;
        ColorPanel ??= FindName("ColorPanel") as StackPanel;
        PopColorPanel ??= FindName("PopColorPanel") as WrapPanel;
        PenTypePanel ??= FindName("PenTypePanel") as System.Windows.Controls.Primitives.UniformGrid;
        ShapePanel ??= FindName("ShapePanel") as System.Windows.Controls.Primitives.UniformGrid;
        ThicknessPanel ??= FindName("ThicknessPanel") as StackPanel;
        ThickSlider ??= FindName("ThickSlider") as Slider;
        ThickValue ??= FindName("ThickValue") as TextBlock;
        ThumbsPanel ??= FindName("ThumbsPanel") as Border;
        LibraryPanel ??= FindName("LibraryPanel") as Border;
        GoToOverlay ??= FindName("GoToOverlay") as Border;
    }

    public MainWindow(string? initialFile)
    {
        _initialFile = initialFile;
        InitializeComponent();
        EnsureNamedElements();

        _renderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _renderTimer.Tick += (_, _) => { _renderTimer.Stop(); _ = RenderCurrentPageAsync(); };

        // Strong autosave: at most ~150 ms after every ink change.
        _autosaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _autosaveTimer.Tick += (_, _) =>
        {
            _autosaveTimer.Stop();
            SaveCurrentSync();
        };

        BuildToolbar();
        SelectTool(ToolKind.Pen);
        UpdateSegButtons();
        UpdateUndoButtons();
        UpdateLockButton();

        if (Canvas != null)
        {
        Canvas.ViewChanged += (_, _) =>
        {
            if (ZoomLabel != null) ZoomLabel.Text = Canvas.ZoomPercent + "%";
            if (!_applyingFit && _doc != null)
            {
                _mode = ViewMode.Free;
                UpdateSegButtons();
            }
            ScheduleRender();
        };
        Canvas.StrokeCompleted += stroke =>
        {
            stroke.Page = _page;
            _strokes.Add(stroke);
            PushUndo(new UndoEntry(new() { stroke }, new()));
            RefreshCanvasStrokes();
            ScheduleAutosave();
        };
        Canvas.StrokesErased += erased =>
        {
            foreach (var s in erased) _strokes.Remove(s);
            PushUndo(new UndoEntry(new(), erased));
            RefreshCanvasStrokes();
            ScheduleAutosave();
        };
        Canvas.SelectionTransformed += items =>
        {
            PushUndo(new UndoEntry(new(), new(), items));
            RefreshCanvasStrokes();
            ScheduleAutosave();
        };
        Canvas.PageChangeRequested += direction =>
        {
            if (_doc == null) return;
            int target = _page + direction;
            if (target < 0 || target >= _doc.PageCount) return;
            // Reading-flow entry offset is applied at bitmap swap time, so
            // the old slide never jumps while the new one loads.
            GoToPage(target, direction);
        };
        Canvas.RadialMenuRequested += ShowRadialMenu;
        }

        if (Stage != null) Stage.SizeChanged += (_, _) =>
        {
            if (_pendingFit && Stage.ActualWidth > 0)
            {
                _pendingFit = false;
                ApplyFit(ViewMode.FitWidth);
            }
            // Any other resize deliberately does NOT refit the page.
        };

        InitLibrary(initialFile);
        InitUpdate();
        InitShellIntegration();
    }

    // ----- Document open / pages -----

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open PDFs or images (select many)",
            Multiselect = true,
            Filter = "PDF and images|*.pdf;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|PDF files|*.pdf|Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All files|*.*"
        };
        if (dialog.ShowDialog(this) == true && dialog.FileNames.Length > 0)
            await AddPathsAsync(dialog.FileNames, recursiveFolders: false, activate: true);
    }

    private List<Stroke> CurrentPageStrokes() => _strokes.Where(s => s.Page == _page).ToList();

    private void RefreshCanvasStrokes() => Canvas.SetStrokes(CurrentPageStrokes());

    private void GoToPage(int page, int entryDirection = 0)
    {
        if (_doc == null) return;
        page = Math.Clamp(page, 0, _doc.PageCount - 1);
        if (page == _page && ReferenceEquals(_displayedDoc, _doc)) return;
        _page = page;
        _pendingEntryDirection = entryDirection;
        if (_activeEntry != null) _activeEntry.Page = page;
        // Zoom and position stay exactly as the user left them. The old
        // slide (bitmap + its ink) stays on screen until the new bitmap
        // is ready, then they swap instantly — no white, no effect.
        if (!ReferenceEquals(_displayedDoc, _doc) || _displayedPage != _page)
            Canvas.PageSwapPending = true;
        UpdatePageUi();
        ScheduleSessionSave();
        _ = RenderCurrentPageAsync();
    }

    private void UpdatePageUi()
    {
        if (CountBtn == null || PageSlider == null || ThumbsList == null) return;
        CountBtn.Content = _doc == null ? "– / –" : $"{_page + 1} / {_doc.PageCount}";
        _suppressSlider = true;
        PageSlider.Maximum = Math.Max(1, _doc?.PageCount ?? 1);
        PageSlider.Value = _page + 1;
        _suppressSlider = false;
        if (_page >= 0 && ThumbsList.Items.Count > _page)
        {
            _suppressThumbSelection = true;
            ThumbsList.SelectedIndex = _page;
            if (ThumbsList.SelectedItem != null)
                ThumbsList.ScrollIntoView(ThumbsList.SelectedItem);
            _suppressThumbSelection = false;
        }
    }

    private void PrevPage_Click(object sender, RoutedEventArgs e) => GoToPage(_page - 1);
    private void NextPage_Click(object sender, RoutedEventArgs e) => GoToPage(_page + 1);

    private void Count_Click(object sender, RoutedEventArgs e)
    {
        // Slide count toggles the thumbnail list (with slider + go-to box).
        bool show = ThumbsPanel.Visibility != Visibility.Visible;
        ThumbsPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) _ = LoadThumbnailsAsync();
    }

    private void ThumbsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressThumbSelection) return;
        if (ThumbsList.SelectedIndex >= 0)
            GoToPage(ThumbsList.SelectedIndex);
    }

    // ----- Rendering -----

    private void ScheduleRender()
    {
        if (_doc == null || _doc.IsImage) return;
        // Pan/scroll at an already-rendered DPI needs no re-render.
        if (ReferenceEquals(_cacheDoc, _doc) && _cacheDpi == DesiredDpi() &&
            _pageCache.ContainsKey(_page) &&
            ReferenceEquals(_displayedDoc, _doc) && _displayedPage == _page)
            return;
        _renderTimer.Stop();
        _renderTimer.Start();
    }

    private int DesiredDpi()
    {
        if (_doc == null || _doc.PageSizes.Count == 0) return 150;
        if (_page < 0 || _page >= _doc.PageSizes.Count) return 150;
        double dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double pageWidthPt = _doc.PageSizes[_page].Width;
        double targetPx = pageWidthPt * Canvas.ViewScale * dpiScale * 1.15;
        targetPx = Math.Min(targetPx, 6500);
        int dpi = (int)Math.Round(targetPx / pageWidthPt * 72);
        dpi = Math.Clamp(dpi, 72, 420);
        // Bucket to 25-DPI steps so small zoom changes reuse the cache
        // instead of invalidating prev/current/next every notch.
        return (int)Math.Ceiling(dpi / 25.0) * 25;
    }

    /// <summary>
    /// Shows the current page: instantly from the prev/current/next cache
    /// when possible, otherwise renders in the background while the
    /// previous slide stays fully displayed, then swaps bitmap + ink
    /// together with no fade or effect. A sharper zoom re-render likewise
    /// keeps the old bitmap until the new one is ready.
    /// </summary>
    private async Task<bool> RenderCurrentPageAsync()
    {
        if (_doc == null) return false;
        var doc = _doc;
        int page = _page;
        int dpi = DesiredDpi();

        if (!ReferenceEquals(_cacheDoc, doc) || _cacheDpi != dpi)
        {
            _pageCache.Clear(); // document or zoom-DPI changed: cache invalid
            _cacheDoc = doc;
            _cacheDpi = dpi;
        }

        if (_pageCache.TryGetValue(page, out var cached))
        {
            if (!ReferenceEquals(_displayedDoc, doc) || _displayedPage != page)
                SwapToPage(doc, page, cached);
            else if (!ReferenceEquals(Canvas.PageImage, cached))
                Canvas.SetPageImage(cached);
            PruneCache(doc);
            _ = PrefetchNeighborsAsync(doc, dpi);
            return true;
        }

        int seq = ++_renderSeq;
        _renderCts?.Cancel();
        _renderCts = new CancellationTokenSource();
        _prefetchCts?.Cancel(); // current page render has priority
        var token = _renderCts.Token;
        try
        {
            var image = await Task.Run(() => DocumentService.RenderPage(doc, page, dpi), token);
            if (seq != _renderSeq || token.IsCancellationRequested ||
                page != _page || !ReferenceEquals(doc, _doc))
                return false; // stale: a newer slide/zoom request wins
            _pageCache[page] = image;
            if (!ReferenceEquals(_displayedDoc, doc) || _displayedPage != page)
                SwapToPage(doc, page, image);
            else
                Canvas.SetPageImage(image); // sharper bitmap, same page/ink
            PruneCache(doc);
            _ = PrefetchNeighborsAsync(doc, dpi);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch
        {
            if (seq != _renderSeq || page != _page || !ReferenceEquals(doc, _doc))
                return false;
            // Render failed: show this page's ink over the dark stage
            // placeholder (never white, never the wrong slide).
            if (!ReferenceEquals(_displayedDoc, doc) || _displayedPage != page)
                SwapToPage(doc, page, null);
            else
                Canvas.PageSwapPending = false;
            return false;
        }
    }

    /// <summary>Instant swap of bitmap + page size + ink, then any pending
    /// wheel entry offset / first-open Fit Width.</summary>
    private void SwapToPage(OpenDocument doc, int page, BitmapSource? image)
    {
        if (doc.PageSizes.Count == 0) return;
        page = Math.Clamp(page, 0, doc.PageSizes.Count - 1);
        _displayedDoc = doc;
        _displayedPage = page;
        Canvas.SetPage(image, doc.PageSizes[page], CurrentPageStrokes());
        if (_pendingEntryDirection != 0)
        {
            int direction = _pendingEntryDirection;
            _pendingEntryDirection = 0;
            Canvas.SetPageEntryOffset(direction);
        }
        if (_fitWidthOnNextSwap)
        {
            _fitWidthOnNextSwap = false;
            if (Stage.ActualWidth > 0) ApplyFit(ViewMode.FitWidth);
            else _pendingFit = true; // stage not laid out yet (startup)
        }
    }

    private void PruneCache(OpenDocument doc)
    {
        var keep = ViewGeometry.CacheWindow(_page, doc.PageCount);
        foreach (int key in _pageCache.Keys.Where(k => !keep.Contains(k)).ToList())
            _pageCache.Remove(key); // frozen bitmaps are GC-released
    }

    /// <summary>Pre-renders previous and next pages at the current DPI so
    /// the next slide change is an instant cache swap.</summary>
    private async Task PrefetchNeighborsAsync(OpenDocument doc, int dpi)
    {
        _prefetchCts?.Cancel();
        _prefetchCts = new CancellationTokenSource();
        var token = _prefetchCts.Token;
        int center = _page;
        foreach (int page in new[] { center + 1, center - 1 })
        {
            if (page < 0 || page >= doc.PageCount || _pageCache.ContainsKey(page))
                continue;
            try
            {
                var image = await Task.Run(() => DocumentService.RenderPage(doc, page, dpi), token);
                if (token.IsCancellationRequested || !ReferenceEquals(_cacheDoc, doc) ||
                    _cacheDpi != dpi || !ReferenceEquals(doc, _doc))
                    return;
                _pageCache[page] = image;
                PruneCache(doc);
            }
            catch { return; } // prefetch is best-effort
        }
    }

    private void ClearRenderCache()
    {
        _renderSeq++;
        _renderCts?.Cancel();
        _prefetchCts?.Cancel();
        _pageCache.Clear();
        _cacheDoc = null;
        _pendingEntryDirection = 0;
    }

    private readonly ObservableCollection<ThumbItem> _thumbs = new();

    private void BuildThumbnails()
    {
        _thumbs.Clear();
        if (_doc == null)
        {
            // No document: leave an empty list, nothing to build.
            if (ThumbsList != null) ThumbsList.ItemsSource = _thumbs;
            return;
        }
        for (int i = 0; i < _doc.PageCount; i++)
            _thumbs.Add(new ThumbItem { Number = i + 1 });
        if (ThumbsList != null) ThumbsList.ItemsSource = _thumbs;
        UpdatePageUi();
    }

    private async Task LoadThumbnailsAsync()
    {
        if (_doc == null || _thumbsLoaded) return;
        _thumbsLoaded = true;
        _thumbCts?.Cancel();
        _thumbCts = new CancellationTokenSource();
        var token = _thumbCts.Token;
        var doc = _doc;
        try
        {
            for (int i = 0; i < doc.PageCount; i++)
            {
                if (token.IsCancellationRequested) return;
                int page = i;
                int dpi = (int)Math.Clamp(170.0 / doc.PageSizes[page].Width * 72, 24, 150);
                var image = await Task.Run(() => DocumentService.RenderPage(doc, page, dpi), token);
                if (token.IsCancellationRequested || !ReferenceEquals(doc, _doc)) return;
                _thumbs[page].Thumbnail = image;
            }
        }
        catch (OperationCanceledException) { }
        catch { /* thumbnails are decorative */ }
    }

    // ----- View modes / zoom / lock / fullscreen -----

    private void ApplyFit(ViewMode mode)
    {
        if (_doc == null) return;
        _mode = mode;
        _applyingFit = true;
        if (mode == ViewMode.FitWidth) Canvas.FitWidth();
        else if (mode == ViewMode.FitPage) Canvas.FitPage();
        _applyingFit = false;
        ZoomLabel.Text = Canvas.ZoomPercent + "%";
        UpdateSegButtons();
        ScheduleRender();
    }

    private void FitWidth_Click(object sender, RoutedEventArgs e) => ApplyFit(ViewMode.FitWidth);
    private void FitPage_Click(object sender, RoutedEventArgs e) => ApplyFit(ViewMode.FitPage);

    private void FreeZoom_Click(object sender, RoutedEventArgs e)
    {
        _mode = ViewMode.Free;
        UpdateSegButtons();
        SelectTool(ToolKind.Pointer);
    }

    private void UpdateSegButtons()
    {
        SetSeg(FitWidthBtn, _mode == ViewMode.FitWidth);
        SetSeg(FitPageBtn, _mode == ViewMode.FitPage);
        SetSeg(FreeZoomBtn, _mode == ViewMode.Free);
    }

    private static void SetSeg(Button? button, bool active)
    {
        if (button == null) return;
        button.Background = active
            ? (Brush)Application.Current.Resources["AccentBrush"]
            : Brushes.Transparent;
        button.Foreground = active
            ? Brushes.White
            : (Brush)Application.Current.Resources["MutedBrush"];
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Canvas.ZoomCenter(1.25);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Canvas.ZoomCenter(0.8);

    private void Lock_Click(object sender, RoutedEventArgs e)
    {
        Canvas.LockMode = Canvas.LockMode switch
        {
            MoveLock.Free => MoveLock.VerticalOnly,
            MoveLock.VerticalOnly => MoveLock.Locked,
            _ => MoveLock.Free
        };
        UpdateLockButton();
    }

    private void SetLockMode(MoveLock mode)
    {
        Canvas.LockMode = mode;
        UpdateLockButton();
    }

    private void UpdateLockButton()
    {
        if (Canvas == null) return;
        var (icon, tip) = Canvas.LockMode switch
        {
            MoveLock.VerticalOnly => ("IconVertical",
                "Movement: Vertical only — page moves up/down, never left/right. Click for Locked (K)"),
            MoveLock.Locked => ("IconLock",
                "Movement: Locked — page fixed; move/resize annotations with Select (S). Click for Free (K)"),
            _ => ("IconUnlock",
                "Movement: Free — click for Vertical only (K)")
        };
        if (LockIcon != null) LockIcon.Data = (Geometry)Application.Current.Resources[icon];
        if (LockBtn != null) LockBtn.ToolTip = tip;
        SetToolButtonActive(LockBtn, Canvas.LockMode != MoveLock.Free);
    }

    private void Fullscreen_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    /// <summary>
    /// True fullscreen covering the whole monitor INCLUDING the taskbar.
    /// Root cause of the old bug: when the window was already Maximized,
    /// setting WindowState=Maximized again was a no-op, so the window kept
    /// its work-area bounds and the taskbar stayed visible. Now the window
    /// is explicitly sized to the full monitor rectangle (rcMonitor, not
    /// rcWork) of the monitor it is on, in Normal state.
    /// </summary>
    private void ToggleFullscreen()
    {
        if (!_fullscreen)
        {
            _prevState = WindowState;
            _prevStyle = WindowStyle;
            _prevResize = ResizeMode;
            _prevTopmost = Topmost;
            _prevBounds = _prevState == WindowState.Normal
                ? new Rect(Left, Top, Width, Height)
                : RestoreBounds;
            _topBarHeight = TopBar.ActualHeight;

            ThumbsPanel.Visibility = Visibility.Collapsed;
            LibraryPanel.Visibility = Visibility.Collapsed;
            RestoreBanner.Visibility = Visibility.Collapsed;
            UpdateBanner.Visibility = Visibility.Collapsed; // reappears after fullscreen
            ClosePopovers();
            TopBar.Visibility = Visibility.Collapsed;
            // Stage grows upward by the top-bar height; compensate so the page
            // stays at the same position, same zoom. No refit, ever.
            // Clamping may apply less (page already flush at top = no blank);
            // remember the applied amount so exit reverses exactly that.
            _fullscreenShiftApplied = Canvas.ShiftOffset(0, _topBarHeight);

            var monitor = FullMonitorRectDip();
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            if (WindowState != WindowState.Normal)
                WindowState = WindowState.Normal; // un-maximize so bounds apply
            Left = monitor.Left;
            Top = monitor.Top;
            Width = monitor.Width;
            Height = monitor.Height;
            // Cover the taskbar even if Explorer reasserts it; restored on exit.
            Topmost = true;
            _fullscreen = true;
            ReclampAfterResize();

            // Fullscreen: page moves up/down only, never left/right —
            // unless the user deliberately chose Locked.
            if (Canvas.LockMode != MoveLock.Locked)
                SetLockMode(MoveLock.VerticalOnly);
        }
        else
        {
            Topmost = _prevTopmost;
            WindowStyle = _prevStyle;
            ResizeMode = _prevResize;
            if (_prevState == WindowState.Maximized)
            {
                // Restore normal bounds first, then maximize, so Windows
                // remembers the right restore rectangle.
                Left = _prevBounds.Left;
                Top = _prevBounds.Top;
                Width = _prevBounds.Width;
                Height = _prevBounds.Height;
                WindowState = WindowState.Maximized;
            }
            else
            {
                WindowState = WindowState.Normal;
                Left = _prevBounds.Left;
                Top = _prevBounds.Top;
                Width = _prevBounds.Width;
                Height = _prevBounds.Height;
            }
            TopBar.Visibility = Visibility.Visible;
            Canvas.ShiftOffset(0, -_fullscreenShiftApplied);
            _fullscreen = false;
            RestoreUpdateBanner();
            ReclampAfterResize();

            if (Canvas.LockMode != MoveLock.Locked)
                SetLockMode(MoveLock.Free);
        }
        SetToolButtonActive(FullscreenBtn, _fullscreen);
    }

    /// <summary>After the window resize settles, re-clamp the page offset
    /// against the new viewport height so no blank space can show. Zoom
    /// and position are otherwise untouched.</summary>
    private void ReclampAfterResize() =>
        Dispatcher.BeginInvoke(() => Canvas.ShiftOffset(0, 0),
            System.Windows.Threading.DispatcherPriority.Loaded);

    /// <summary>Full bounds (taskbar included) of the monitor this window
    /// is on, in WPF device-independent units.</summary>
    private Rect FullMonitorRectDip()
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var (left, top, width, height) = ViewGeometry.PhysicalToDipRect(
                info.rcMonitor.Left, info.rcMonitor.Top,
                info.rcMonitor.Right, info.rcMonitor.Bottom,
                dpi.DpiScaleX, dpi.DpiScaleY);
            return new Rect(left, top, width, height);
        }
        // Fallback: primary screen full size (still covers the taskbar).
        return new Rect(0, 0, SystemParameters.PrimaryScreenWidth,
                        SystemParameters.PrimaryScreenHeight);
    }

    private const int MONITOR_DEFAULTTONEAREST = 2;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor; // full monitor, taskbar included
        public RECT rcWork;    // work area — deliberately NOT used
        public int dwFlags;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    // ----- Export -----

    private async void ExportPdf_Click(object sender, RoutedEventArgs e)
    {
        if (_doc == null) return;
        var dialog = new SaveFileDialog
        {
            Title = "Export annotated PDF",
            Filter = "PDF files|*.pdf",
            FileName = Path.GetFileNameWithoutExtension(_doc.DisplayName) + "-annotated.pdf"
        };
        if (dialog.ShowDialog(this) != true) return;

        SetBusy(true, "Exporting PDF...");
        try
        {
            var doc = _doc;
            var strokes = _strokes.ToList();
            await Task.Run(() => ExportService.ExportPdf(doc, strokes, dialog.FileName));
            MessageBox.Show(this, "Annotated PDF saved:\n" + dialog.FileName,
                "AhsAnnotate", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "PDF export failed.\n\n" + ex.Message,
                "AhsAnnotate", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { SetBusy(false); }
    }

    private async void ExportPng_Click(object sender, RoutedEventArgs e)
    {
        if (_doc == null) return;
        var dialog = new SaveFileDialog
        {
            Title = "Export page as PNG",
            Filter = "PNG image|*.png",
            FileName = $"{Path.GetFileNameWithoutExtension(_doc.DisplayName)}-page{_page + 1}-annotated.png"
        };
        if (dialog.ShowDialog(this) != true) return;

        SetBusy(true, "Exporting PNG...");
        try
        {
            var doc = _doc;
            int page = _page;
            var strokes = _strokes.ToList();
            await Task.Run(() => ExportService.ExportPagePng(doc, page, strokes, dialog.FileName));
            MessageBox.Show(this, "Page image saved:\n" + dialog.FileName,
                "AhsAnnotate", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "PNG export failed.\n\n" + ex.Message,
                "AhsAnnotate", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { SetBusy(false); }
    }

    // ----- Undo / redo / autosave -----

    private void PushUndo(UndoEntry entry)
    {
        _undo.Push(entry);
        _redo.Clear();
        UpdateUndoButtons();
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_undo.Count == 0) return;
        var entry = _undo.Pop();
        foreach (var s in entry.Added) _strokes.Remove(s);
        foreach (var s in entry.Removed) _strokes.Add(s);
        if (entry.Transforms != null)
            foreach (var t in entry.Transforms)
            {
                t.Stroke.Points = t.Before.Select(p => p.Clone()).ToList();
                t.Stroke.Width = t.WidthBefore;
            }
        _redo.Push(entry);
        RefreshCanvasStrokes();
        UpdateUndoButtons();
        ScheduleAutosave();
    }

    private void Redo_Click(object sender, RoutedEventArgs e)
    {
        if (_redo.Count == 0) return;
        var entry = _redo.Pop();
        foreach (var s in entry.Removed) _strokes.Remove(s);
        foreach (var s in entry.Added) _strokes.Add(s);
        if (entry.Transforms != null)
            foreach (var t in entry.Transforms)
            {
                t.Stroke.Points = t.After.Select(p => p.Clone()).ToList();
                t.Stroke.Width = t.WidthAfter;
            }
        _undo.Push(entry);
        RefreshCanvasStrokes();
        UpdateUndoButtons();
        ScheduleAutosave();
    }

    private void UpdateUndoButtons()
    {
        if (UndoBtn != null) UndoBtn.IsEnabled = _undo.Count > 0;
        if (RedoBtn != null) RedoBtn.IsEnabled = _redo.Count > 0;
    }

    private void ScheduleAutosave()
    {
        _autosaveTimer.Stop();
        _autosaveTimer.Start();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _closing = true;
        _renderTimer.Stop();
        _autosaveTimer.Stop();
        _sessionTimer?.Stop();
        _renderCts?.Cancel();
        _prefetchCts?.Cancel();
        _thumbCts?.Cancel();
        _downloadCts?.Cancel();
        try { SaveCurrentSync(); }
        catch (Exception ex) { ErrorLog.Append(ex, "OnClosing:autosave"); }
        try { SaveSession(cleanShutdown: true); } // normal close: no recovery prompt
        catch (Exception ex) { ErrorLog.Append(ex, "OnClosing:session"); }
        base.OnClosing(e);
    }

    // ----- Keyboard / drag-drop / busy -----

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Don't steal keys while typing in search / go-to boxes.
        if (Keyboard.FocusedElement is TextBox) return;

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        bool sliderFocused = Keyboard.FocusedElement is Slider;

        switch (e.Key)
        {
            case Key.V when !ctrl: SelectTool(ToolKind.Pointer); break;
            case Key.P when !ctrl: SelectTool(ToolKind.Pen); break;
            case Key.H when !ctrl: SelectTool(ToolKind.Highlighter); break;
            case Key.S when !ctrl: SelectTool(ToolKind.Select); break;
            case Key.T when !ctrl: SelectTool(ToolKind.Shapes); break;
            case Key.L when ctrl: Library_Click(this, e); break;
            case Key.L when !ctrl: SelectTool(ToolKind.Laser); break;
            case Key.K when !ctrl: Lock_Click(this, e); break;
            case Key.G when ctrl: ShowGoToOverlay(); break;
            case Key.Delete when Canvas.HasSelection:
            {
                var removed = Canvas.SelectedStrokes.ToList();
                foreach (var s in removed) _strokes.Remove(s);
                Canvas.ClearSelection();
                PushUndo(new UndoEntry(new(), removed));
                RefreshCanvasStrokes();
                ScheduleAutosave();
                break;
            }
            case Key.E when ctrl && shift: ExportPdf_Click(this, e); break;
            case Key.E when !ctrl: SelectTool(ToolKind.Eraser); break;
            case Key.O when ctrl: Open_Click(this, e); break;
            case Key.W when ctrl: CloseCurrentFile(); break;
            case Key.Z when ctrl && shift: Redo_Click(this, e); break;
            case Key.Z when ctrl: Undo_Click(this, e); break;
            case Key.Y when ctrl: Redo_Click(this, e); break;
            case Key.PageDown: GoToPage(_page + 1); break;
            case Key.PageUp: GoToPage(_page - 1); break;
            case Key.Right when !sliderFocused: GoToPage(_page + 1); break;
            case Key.Left when !sliderFocused: GoToPage(_page - 1); break;
            case Key.OemPlus when !ctrl:
            case Key.Add: Canvas.ZoomCenter(1.25); break;
            case Key.OemMinus when !ctrl:
            case Key.Subtract: Canvas.ZoomCenter(0.8); break;
            case Key.F11: ToggleFullscreen(); break;
            case Key.Escape:
                if (RadialCanvas?.Visibility == Visibility.Visible ||
                    PenPop?.Visibility == Visibility.Visible ||
                    EraserPop?.Visibility == Visibility.Visible ||
                    ShapesPop?.Visibility == Visibility.Visible ||
                    ThumbsPanel?.Visibility == Visibility.Visible ||
                    LibraryPanel?.Visibility == Visibility.Visible ||
                    GoToOverlay?.Visibility == Visibility.Visible)
                {
                    ClosePopovers();
                    if (ThumbsPanel != null) ThumbsPanel.Visibility = Visibility.Collapsed;
                    if (LibraryPanel != null) LibraryPanel.Visibility = Visibility.Collapsed;
                    if (GoToOverlay != null) GoToOverlay.Visibility = Visibility.Collapsed;
                }
                else if (Canvas?.HasSelection == true) Canvas.ClearSelection();
                else if (_fullscreen) ToggleFullscreen();
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        // Many files and/or folders at once.
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            await AddPathsAsync(files, RecursiveCheck.IsChecked == true, activate: true);
    }

    private void SetBusy(bool busy, string? text = null)
    {
        if (text != null) BusyText.Text = text;
        BusyOverlay.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Cursor = busy ? Cursors.Wait : null;
    }
}

public sealed class ThumbItem : INotifyPropertyChanged
{
    public int Number { get; init; }
    private BitmapSource? _thumbnail;
    public BitmapSource? Thumbnail
    {
        get => _thumbnail;
        set { _thumbnail = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}
