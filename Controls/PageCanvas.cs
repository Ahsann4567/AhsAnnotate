using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AhsAnnotate.Models;
using AhsAnnotate.Services;

namespace AhsAnnotate.Controls;

/// <summary>Before/after snapshot of one stroke moved/scaled with the Select tool (for undo).</summary>
public sealed record TransformItem(Stroke Stroke, List<InkPoint> Before, double WidthBefore,
                                   List<InkPoint> After, double WidthAfter,
                                   string? ColorBefore = null, string? ColorAfter = null);

/// <summary>
/// Displays one page plus its ink and owns the view transform (scale + pan).
///
/// CORE RULE: the transform changes ONLY through explicit user actions here
/// (pointer swipe/scroll, drag pan, wheel, toolbar zoom) or an explicit
/// Fit Width / Fit Page request. Resizing the window, entering/leaving
/// fullscreen, switching tools and changing pages never refit the page, so a
/// portrait A4 page never shrinks compact on a landscape monitor.
///
/// No blank space: every pan/scroll/zoom path clamps the offset so the
/// page stops exactly flush with its edges (see ViewGeometry); a page
/// smaller than the viewport is centred and locked on that axis.
///
/// Movement lock: Free (pan anywhere), VerticalOnly (up/down only, never
/// left/right — the fullscreen default), Locked (page fixed; annotations
/// can still be moved/resized with the Select tool).
/// </summary>
public sealed partial class PageCanvas : FrameworkElement
{
    private const double MinScale = 0.15;   // DIP per PDF point
    private const double MaxScale = 9.0;
    private const double ActualSizeScale = 96.0 / 72.0; // 100% = true PDF size

    public BitmapSource? PageImage { get; private set; }
    public Size PageSizePt { get; private set; }
    public IReadOnlyList<Stroke> Strokes { get; private set; } = Array.Empty<Stroke>();

    public ToolKind Tool { get; set; } = ToolKind.Pointer;
    public string CurrentColor { get; set; } = "#FFDC2626";
    /// <summary>Highlighter ink colour (colour wheel can change it).</summary>
    public string HighlighterColor { get; set; } = "#FFFACC15";
    public double CurrentThickness { get; set; } = 3;
    /// <summary>Highlighter stroke width in PDF points (its own slider,
    /// persisted separately from pen thickness; was a fixed 14).</summary>
    public double HighlighterThickness { get; set; } =
        InkPalette.HighlighterThicknessDefault;
    public PenType CurrentPenType { get; set; } = PenType.Fountain;
    public ShapeKind CurrentShape { get; set; } = ShapeKind.Line;
    /// <summary>Intelligent identification (shapes picker): with the
    /// Shapes tool, drag a rough circle/rectangle/triangle/line/arrow
    /// freehand and it snaps to the perfect shape on release;
    /// unrecognised strokes stay as freehand ink.</summary>
    public bool IntelligentShapes { get; set; }
    public MoveLock LockMode { get; set; } = MoveLock.Free;

    public double ViewScale { get; private set; } = ActualSizeScale;
    public Point ViewOffset { get; private set; } = new(0, 0);
    public int ZoomPercent => (int)Math.Round(ViewScale / ActualSizeScale * 100);

    public event EventHandler? ViewChanged;
    /// <summary>Raised when the displayed page bitmap is swapped
    /// (page change / sharper re-render) so overlays sampling the page
    /// (adaptive clock) can refresh immediately.</summary>
    public event EventHandler? PageImageChanged;
    public event Action<Stroke>? StrokeCompleted;
    public event Action<List<Stroke>>? StrokesErased;
    public event Action<Point>? RadialMenuRequested;
    /// <summary>Wheel asked for previous (-1) / next (+1) slide.</summary>
    public event Action<int>? PageChangeRequested;
    /// <summary>Writing/ink input just started (pen, highlighter,
    /// shapes, eraser, geometry ink): MainWindow auto-hides popovers
    /// and the slide panel so nothing covers the writing.</summary>
    public event EventHandler? WritingStarted;
    /// <summary>Eyedropper tap resolved: sampled page colour as
    /// #AARRGGBB, or null when the tap missed the page / no bitmap.
    /// The tap never draws ink.</summary>
    public event Action<string?>? EyedropperPicked;
    public event Action<List<TransformItem>>? SelectionTransformed;
    /// <summary>Selection set changed (MainWindow shows Duplicate/Delete bar).</summary>
    public event Action? SelectionChanged;

    private enum DragMode
    {
        None, PointerPan, MiddlePan, Draw, Erase, Shape,
        SelectRect, SelectLasso, SelectMove, SelectScale, SelectRotate, RulerMove, RulerRotate, ProtractorMove, Laser
    }

    private DragMode _drag = DragMode.None;
    private Stroke? _liveStroke;
    private bool _pointerMoved;
    private DateTime _downAt;
    private bool _swipeFired;
    private readonly SwipeGate _swipeGate = new();
    private static double NowMs => DateTime.UtcNow.Ticks / 10000.0;
    private Point _downPos;
    private Point _downOffset;
    private readonly List<Stroke> _erasedThisDrag = new();

    // Selection
    private readonly List<Stroke> _selected = new();
    private Point _selectRectStart;       // page coords
    private Point _selectRectCurrent;     // page coords
    private readonly List<InkPoint> _lassoPoints = new(); // page coords
    private Point _lastPagePos;
    private List<TransformItem>? _transformBefore;
    private Point _scaleAnchor;           // page coords (opposite corner)
    private double _scaleStartDist;
    private Point _rotateCentre;          // page coords
    private double _rotatePrevAngle;

    public IReadOnlyList<Stroke> SelectedStrokes => _selected;
    public bool HasSelection => _selected.Count > 0;

    public void ClearSelection()
    {
        // Always notify + repaint, even if already empty, so selection
        // UI (handles, Duplicate bar) can never go stale on screen.
        _selected.Clear();
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    /// <summary>Selects exactly these strokes (compass result, paste,
    /// duplicate) so handles + Duplicate bar appear immediately.</summary>
    public void SetSelection(IEnumerable<Stroke> strokes)
    {
        _selected.Clear();
        _selected.AddRange(strokes.Where(s => Strokes.Contains(s)));
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    // Ruler / protractor overlays (screen space, never exported)
    private bool _rulerVisible;
    private Point _rulerCenter = new(420, 320);
    private double _rulerAngleDeg;
    private const double RulerLength = 460;
    private const double RulerWidth = 56;
    private Point _rulerGrabOffset;
    // Pen edge-snapping: nearest overlay edge segment (screen DIP) the
    // current stroke is glued to (ruler / set square / drafter).
    private (Point A, Point B)? _snapSegment;

    private bool _protractorVisible;
    private Point _protractorCenter = new(420, 380);
    private const double ProtractorRadius = 150;
    private Point _protractorGrabOffset;

    public bool RulerVisible
    {
        get => _rulerVisible;
        set
        {
            _rulerVisible = value;
            if (value && ActualWidth > 0)
                _rulerCenter = new Point(ActualWidth / 2, ActualHeight / 2);
            InvalidateVisual();
        }
    }

    public bool ProtractorVisible
    {
        get => _protractorVisible;
        set
        {
            _protractorVisible = value;
            if (value && ActualWidth > 0)
                _protractorCenter = new Point(ActualWidth / 2, ActualHeight * 0.62);
            InvalidateVisual();
        }
    }

    // Laser pointer (fading trail, never saved/exported)
    private readonly List<(Point Pos, DateTime At)> _laser = new();
    private readonly DispatcherTimer _laserTimer;

    // Touch pan + inertia
    private int? _touchId;
    private Point _touchLast;
    private Point _touchStart;
    private DateTime _touchStartAt;
    private bool _touchSwipeFired;
    private bool _touchEditing;
    private Vector _touchVelocity; // DIP per second
    private DateTime _touchLastAt;
    private bool _stylusDown;

    // Palm erase (board duster): pen selected + hand rub = erase,
    // hand lift = pen again (tool itself never changes).
    private readonly Dictionary<int, (Point Pos, double Size)> _touches = new();
    private readonly PalmGestureMachine _palm = new();
    private bool _palmActive => _palm.IsErasing;
    private Point _touchStartOffset;
    private Point _palmPos;
    private double _palmRadius = 70;
    private readonly List<Stroke> _palmErased = new();
    private readonly DispatcherTimer _inertiaTimer;
    private Vector _inertiaVelocity;

    private DateTime _lastWheelPageChange = DateTime.MinValue;

    // Cached layers: page + committed ink in _baseVisual (rebuilt only
    // when ink/page/view changes), live freehand ink appended slice by
    // slice into _liveInkVisual (O(1) per pen point — the whole live
    // stroke is NEVER redrawn while writing), live shapes in
    // _liveVisual, selection/overlays in _overlayVisual. Writing no
    // longer repaints the whole page, every old stroke, or even the
    // current stroke for each sample: ink feels fast on the board.
    private readonly DrawingVisual _baseVisual = new();
    private readonly DrawingVisual _liveInkVisual = new();
    private readonly DrawingVisual _predictedVisual = new();
    private readonly DrawingVisual _liveVisual = new();
    private readonly DrawingVisual _overlayVisual = new();
    private bool _baseDirty = true;
    private void MarkInkDirty() => _baseDirty = true;
    protected override int VisualChildrenCount => 5;
    protected override Visual GetVisualChild(int index) => index switch
    {
        0 => _baseVisual,
        1 => _liveInkVisual,
        2 => _predictedVisual,
        3 => _liveVisual,
        _ => _overlayVisual
    };

    // Incremental live-ink state (see AppendLiveInk). Curve
    // segments are emitted one raw sample behind the hand (a
    // midpoint-quadratic segment needs its next sample); the
    // remaining tip + prediction redraw in place each sample.
    private bool _liveStarted;
    private int _liveCurveIndex = 1; // next segment centre to emit
    private InkPoint? _liveTipCenter; // last emitted curve point
    private (double X, double Y) _livePrevLeft, _livePrevRight;
    private double _livePrevHalf;
    private double _liveArcLength;
    private readonly Dictionary<int, Brush> _liveBrushCache = new();

    // Velocity dynamics tracking for the stroke being laid.
    private DateTime _lastInkAt;
    private Point _lastInkPagePos;

    // One-finger writing state (pen/highlighter/eraser + finger).
    private bool _touchWriting;
    private int? _touchWritingId;

    public PageCanvas()
    {
        AddVisualChild(_baseVisual);
        AddVisualChild(_liveInkVisual);
        AddVisualChild(_predictedVisual);
        AddVisualChild(_liveVisual);
        AddVisualChild(_overlayVisual);
        ClipToBounds = true;
        Focusable = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        // Vector ink must anti-alias (never EdgeMode.Aliased): smooth
        // edges at any zoom/DPI, ink is geometry, not a bitmap.
        RenderOptions.SetEdgeMode(this, EdgeMode.Unspecified);

        _laserTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _laserTimer.Tick += (_, _) =>
        {
            _laser.RemoveAll(p => (DateTime.UtcNow - p.At).TotalMilliseconds > 900);
            if (_laser.Count == 0) _laserTimer.Stop();
            InvalidateVisual();
        };

        _inertiaTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _inertiaTimer.Tick += (_, _) =>
        {
            _inertiaVelocity *= 0.92;
            if (_inertiaVelocity.Length < 12) { _inertiaTimer.Stop(); return; }
            // Stop dead at the page edge instead of pushing into blank.
            if (!ApplyPanDelta(_inertiaVelocity.X * 0.016, _inertiaVelocity.Y * 0.016))
                _inertiaTimer.Stop();
        };
    }

    /// <summary>
    /// True while a slide change is waiting for its bitmap: the previous
    /// page stays fully displayed (no white flash, no effect) and drawing
    /// is paused so ink cannot land on the wrong page.
    /// </summary>
    public bool PageSwapPending { get; set; }

    public void SetPage(BitmapSource? image, Size pageSizePt, IReadOnlyList<Stroke> strokes)
    {
        PageImage = image;
        PageSizePt = pageSizePt;
        Strokes = strokes;
        _liveStroke = null;
        ClearLiveInk();
        _touchWriting = false;
        _touchWritingId = null;
        _selected.Clear(); SelectionChanged?.Invoke(); // always sync selection UI
        PageSwapPending = false;
        MarkInkDirty();
        PageImageChanged?.Invoke(this, EventArgs.Empty);
        // Keep the user's position, clamped only if the new page would
        // otherwise reveal blank space beyond its edges.
        ViewOffset = ClampedOffset(ViewOffset);
        InvalidateVisual();
    }

    /// <summary>Swap only the bitmap (sharper re-render of the same page):
    /// strokes, selection and transform are untouched, no flicker.</summary>
    public void SetPageImage(BitmapSource image)
    {
        PageImage = image;
        PageSwapPending = false;
        MarkInkDirty();
        PageImageChanged?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
    }

    /// <summary>The no-blank clamp for a candidate offset at the current scale.</summary>
    private Point ClampedOffset(Point offset)
    {
        if (PageSizePt.Width <= 0 || ActualWidth <= 0 || ActualHeight <= 0) return offset;
        var (x, y) = ViewGeometry.ClampOffset(ActualWidth, ActualHeight,
            PageSizePt.Width, PageSizePt.Height, ViewScale, offset.X, offset.Y,
            preserveX: LockMode == MoveLock.VerticalOnly);
        return new Point(x, y);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        // Window/fullscreen resize never refits or rescales the page; it
        // only clamps the offset so the resized viewport shows no blank.
        MarkInkDirty();
        var clamped = ClampedOffset(ViewOffset);
        if (clamped != ViewOffset)
        {
            ViewOffset = clamped;
            InvalidateVisual();
        }
    }

    public void SetStrokes(IReadOnlyList<Stroke> strokes)
    {
        Strokes = strokes;
        MarkInkDirty();
        if (_selected.RemoveAll(s => !strokes.Contains(s)) > 0)
            SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    public void RefreshInk() { MarkInkDirty(); InvalidateVisual(); }

    // ----- View transform (user-controlled only) -----

    public void FitWidth()
    {
        if (PageSizePt.Width <= 0 || ActualWidth <= 0 || ActualHeight <= 0) return;
        // Flush: page fills the width exactly, top edge at the screen top
        // (tall A4) or centred (short page). No margin, no blank.
        var (scale, x, y) = ViewGeometry.FitWidth(ActualWidth, ActualHeight,
            PageSizePt.Width, PageSizePt.Height, MinScale, MaxScale);
        ViewScale = scale;
        ViewOffset = new Point(x, y);
        NotifyViewChanged();
    }

    public void FitPage()
    {
        if (PageSizePt.Width <= 0 || ActualWidth <= 0 || ActualHeight <= 0) return;
        // Flush on the limiting axis: no blank above/below when height
        // limits, centred on the other axis, never distorted.
        var (scale, x, y) = ViewGeometry.FitPage(ActualWidth, ActualHeight,
            PageSizePt.Width, PageSizePt.Height, MinScale, MaxScale);
        ViewScale = scale;
        ViewOffset = new Point(x, y);
        NotifyViewChanged();
    }

    /// <summary>Zoom keeping the page point under <paramref name="screenPoint"/> fixed on screen.
    /// Locked: no zoom. VerticalOnly: horizontal offset never changes.</summary>
    public void ZoomAt(Point screenPoint, double factor)
    {
        if (LockMode == MoveLock.Locked) return;
        var pagePoint = ScreenToPage(screenPoint);
        double oldOffsetX = ViewOffset.X;
        ViewScale = ClampScale(ViewScale * factor);
        ViewOffset = new Point(screenPoint.X - pagePoint.X * ViewScale,
                               screenPoint.Y - pagePoint.Y * ViewScale);
        if (LockMode == MoveLock.VerticalOnly)
            ViewOffset = new Point(oldOffsetX, ViewOffset.Y);
        // Anchored zoom, then clamped into the no-blank range.
        ViewOffset = ClampedOffset(ViewOffset);
        NotifyViewChanged();
    }

    public void ZoomCenter(double factor) =>
        ZoomAt(new Point(ActualWidth / 2, ActualHeight / 2), factor);

    /// <summary>Shifts the offset without touching scale (e.g. top-bar collapse compensation).</summary>
    /// <summary>Returns the dy actually applied after clamping, so the
    /// caller can reverse exactly that much (fullscreen compensation).</summary>
    public double ShiftOffset(double dx, double dy)
    {
        double beforeY = ViewOffset.Y;
        ViewOffset = ClampedOffset(new Point(ViewOffset.X + dx, ViewOffset.Y + dy));
        InvalidateVisual();
        return ViewOffset.Y - beforeY;
    }

    /// <summary>Restores a saved view exactly (tab switch / project
    /// reopen): scale + offset as the teacher left them, clamped only
    /// against showing blank space. Never a refit.</summary>
    public void RestoreView(double scale, Point offset)
    {
        if (scale > 0) ViewScale = ClampScale(scale);
        ViewOffset = ClampedOffset(offset);
        NotifyViewChanged();
    }

    /// <summary>Pan honouring the movement lock and the no-blank clamp.
    /// Returns false when the page edge stopped the movement.</summary>
    private bool ApplyPanDelta(double dx, double dy)
    {
        if (LockMode == MoveLock.Locked) return false;
        if (LockMode == MoveLock.VerticalOnly) dx = 0;
        if (dx == 0 && dy == 0) return false;
        var next = ClampedOffset(new Point(ViewOffset.X + dx, ViewOffset.Y + dy));
        if (next == ViewOffset) return false;
        ViewOffset = next;
        NotifyViewChanged();
        return true;
    }

    private void SetPanFromDrag(Point pos, bool horizontal = true)
    {
        double dx = horizontal ? pos.X - _downPos.X : 0;
        double dy = pos.Y - _downPos.Y;
        if (LockMode == MoveLock.Locked) return;
        if (LockMode == MoveLock.VerticalOnly) dx = 0;
        ViewOffset = ClampedOffset(new Point(_downOffset.X + dx, _downOffset.Y + dy));
        NotifyViewChanged();
    }

    /// <summary>
    /// Slide-changer continuity landing, applied at bitmap-swap time
    /// for every sequential step (next/prev buttons, keys, wheel edge,
    /// swipe, slider step): next page flush at its top, previous page
    /// flush at its bottom, so scrolling continues exactly where the
    /// visible part ended — no gap, nothing skipped. A jump lands at
    /// the top (direction +1). Zoom and X are untouched; this is the
    /// user's own page-change action, never a refit.
    /// </summary>
    public void SetPageEntryOffset(int direction)
    {
        double y = ViewGeometry.ContinuationOffsetY(
            ActualHeight, PageSizePt.Height, ViewScale, direction);
        ViewOffset = ClampedOffset(new Point(ViewOffset.X, y));
        NotifyViewChanged();
    }

    // ----- Eyedropper: next tap samples the page bitmap, draws nothing -----

    /// <summary>Armed by the popover eyedropper button; the next
    /// mouse/stylus/finger tap on the page picks that pixel's colour
    /// (page bitmap only — ink strokes on top are not sampled).</summary>
    public bool EyedropperArmed { get; set; }

    private bool TryEyedropperPick(Point screenPos)
    {
        if (!EyedropperArmed) return false;
        EyedropperArmed = false;
        EyedropperPicked?.Invoke(SamplePageColor(screenPos));
        return true;
    }

    private string? SamplePageColor(Point screenPos)
    {
        if (PageImage == null || PageSizePt.Width <= 0 || PageSizePt.Height <= 0)
            return null;
        var page = ScreenToPage(screenPos);
        if (page.X < 0 || page.Y < 0 ||
            page.X >= PageSizePt.Width || page.Y >= PageSizePt.Height)
            return null; // tapped off the page: cancel, change nothing
        int px = Math.Clamp(
            (int)(page.X / PageSizePt.Width * PageImage.PixelWidth),
            0, PageImage.PixelWidth - 1);
        int py = Math.Clamp(
            (int)(page.Y / PageSizePt.Height * PageImage.PixelHeight),
            0, PageImage.PixelHeight - 1);
        try
        {
            BitmapSource source = PageImage;
            if (source.Format != PixelFormats.Bgra32 &&
                source.Format != PixelFormats.Pbgra32 &&
                source.Format != PixelFormats.Bgr32)
                source = new FormatConvertedBitmap(
                    source, PixelFormats.Bgra32, null, 0);
            var pixel = new byte[4];
            source.CopyPixels(new Int32Rect(px, py, 1, 1), pixel, 4, 0);
            return ColorMath.ToHex(pixel[2], pixel[1], pixel[0]); // BGRA
        }
        catch { return null; }
    }

    public Point ScreenToPage(Point screen) =>
        new((screen.X - ViewOffset.X) / ViewScale, (screen.Y - ViewOffset.Y) / ViewScale);

    private Point PageToScreen(double x, double y) =>
        new(ViewOffset.X + x * ViewScale, ViewOffset.Y + y * ViewScale);

    private static double ClampScale(double scale) => Math.Clamp(scale, MinScale, MaxScale);

    private void NotifyViewChanged()
    {
        MarkInkDirty();
        // Live-ink slices carry the old transform; rebuild them under
        // the new one (view changes mid-stroke are rare — pan/zoom
        // while writing — so this O(n) once is fine).
        if (_drag == DragMode.Draw && _liveStroke != null &&
            _liveInkVisual.Children.Count > 0)
        {
            ClearLiveInk();
            AppendLiveInk();
        }
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    // ----- Rendering -----

    protected override void OnRender(DrawingContext dc)
    {
        // Layers do the painting; OnRender only refreshes what's stale.
        if (_baseDirty) DrawBaseLayer();
        DrawLiveLayer();
        using var odc = _overlayVisual.RenderOpen();
        DrawSelection(odc);
        DrawOverlays(odc);
    }

    private void DrawBaseLayer()
    {
        _baseDirty = false;
        using var dc = _baseVisual.RenderOpen();
        // Transparent hit-test surface over the whole stage.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (PageSizePt.Width <= 0) return;

        var pageRect = new Rect(ViewOffset.X, ViewOffset.Y,
                                PageSizePt.Width * ViewScale, PageSizePt.Height * ViewScale);
        if (PageImage != null)
        {
            var shadow = new SolidColorBrush(Color.FromArgb(120, 0, 0, 0));
            dc.DrawRoundedRectangle(shadow, null,
                new Rect(pageRect.X + 3, pageRect.Y + 8, pageRect.Width, pageRect.Height), 3, 3);
            dc.DrawImage(PageImage, pageRect);
        }
        else
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(11, 18, 32)),
                new Pen(new SolidColorBrush(Color.FromRgb(30, 41, 59)), 1), pageRect);
        }

        dc.PushTransform(new TranslateTransform(ViewOffset.X, ViewOffset.Y));
        dc.PushTransform(new ScaleTransform(ViewScale, ViewScale));
        foreach (var stroke in Strokes)
            ExportService.DrawStrokeWpf(dc, stroke, 1.0);
        dc.Pop();
        dc.Pop();
    }

    /// <summary>Live shape preview only. Freehand ink is NOT drawn
    /// here: AppendLiveInk adds one slice per new sample, so a long
    /// stroke costs the same per point as a short one.</summary>
    private void DrawLiveLayer()
    {
        using var dc = _liveVisual.RenderOpen();
        if (_liveStroke == null || PageSizePt.Width <= 0 ||
            _drag == DragMode.Draw)
            return;
        dc.PushTransform(new TranslateTransform(ViewOffset.X, ViewOffset.Y));
        dc.PushTransform(new ScaleTransform(ViewScale, ViewScale));
        ExportService.DrawStrokeWpf(dc, _liveStroke, 1.0, live: true);
        dc.Pop();
        dc.Pop();
    }

    // ----- Incremental live ink (fast writing) -----
    //
    // Lag audit (v0.4.0): the old path re-smoothed and re-outlined the
    // ENTIRE live stroke on every sample (O(n^2) over a stroke) and
    // re-smoothed every committed stroke on every base repaint. Now:
    // coalesced stylus packets are all consumed, each new sample
    // appends exactly one ribbon slice visual (O(1)), committed ink
    // uses a smoothed-points cache, and the base layer only repaints
    // when ink/page/view actually change.

    private Brush LiveBrush(double opacity)
    {
        var (a, r, g, b) = ExportService.ParseColor(
            _liveStroke?.Color ?? CurrentColor);
        int alpha = Math.Clamp(
            (int)Math.Round(a * Math.Clamp(opacity, 0.02, 1)), 0, 255);
        int key = (alpha << 24) | (r << 16) | (g << 8) | b;
        if (_liveBrushCache.TryGetValue(key, out var cached)) return cached;
        var brush = new SolidColorBrush(
            Color.FromArgb((byte)alpha, r, g, b));
        brush.Freeze();
        if (_liveBrushCache.Count > 96) _liveBrushCache.Clear();
        _liveBrushCache[key] = brush;
        return brush;
    }

    private double LiveHalfWidth(InkPoint pt, double arcFromStart)
    {
        var stroke = _liveStroke!;
        double half = stroke.PressureSensitive
            ? InkGeometry.HalfWidth(stroke.Width, pt.P, stroke.Profile)
            : stroke.Width / 2;
        // Start taper is known live; the end taper is applied to the
        // committed stroke on lift (the tip point is not known yet).
        if (stroke.PressureSensitive)
            half *= InkGeometry.TaperFactor(
                arcFromStart, stroke.Width, stroke.Profile);
        return Math.Max(0.12, half);
    }

    private double LiveOpacity(InkPoint a, InkPoint b)
    {
        var stroke = _liveStroke!;
        double opacity = stroke.EffectiveOpacity;
        if (stroke.Profile == InkProfile.Brush)
            opacity *= InkGeometry.OpacityScale(
                (a.P + b.P) / 2, InkProfile.Brush);
        return opacity;
    }

    /// <summary>Starts the incremental renderer for _liveStroke.</summary>
    private void BeginLiveInk()
    {
        ClearLiveInk();
        AppendLiveInk();
    }

    /// <summary>True while ink/shape/erase drag is in progress
    /// (cursor must be invisible then: only the ink).</summary>
    public bool IsInkActive => _drag is DragMode.Draw or DragMode.Shape
        or DragMode.Erase;

    private void ClearLiveInk()
    {
        using (_predictedVisual.RenderOpen()) { }
        _liveInkVisual.Children.Clear();
        _liveStarted = false;
        _liveCurveIndex = 1;
        _liveTipCenter = null;
        _liveArcLength = 0;
        _livePrevHalf = 0;
    }

    /// <summary>
    /// Appends final-quality curve segments for samples not yet
    /// rendered. Root cause of the old "pixels while writing, smooth
    /// after lift": live ink was straight ribbon quads between raw
    /// samples — mouse samples are sparse, so fast strokes were
    /// polygons with a staircase edge, while the committed stroke
    /// got midpoint-quadratic smoothing. Now each segment is the
    /// SAME midpoint-quadratic curve the committed stroke uses
    /// (InkSmoothing.SegmentSamples, ~1 pt subdivision, sharp
    /// corners preserved), drawn as ONE filled ribbon polygon per
    /// segment so it anti-aliases as a single vector shape in page
    /// coordinates at any zoom. Segments emit one sample behind the
    /// hand; DrawLiveTip covers the remaining tip + prediction as
    /// a smooth curve, redrawn in place. Still O(new samples).
    /// </summary>
    private void AppendLiveInk()
    {
        var stroke = _liveStroke;
        if (stroke == null || stroke.Points.Count == 0) return;
        var pts = stroke.Points;

        if (!_liveStarted)
        {
            var first = pts[0];
            _livePrevHalf = LiveHalfWidth(first, 0);
            _livePrevLeft = (first.X, first.Y - _livePrevHalf);
            _livePrevRight = (first.X, first.Y + _livePrevHalf);
            _liveTipCenter = first.Clone();
            _liveStarted = true;
            AddLiveVisual(dc => dc.DrawEllipse(
                LiveBrush(LiveOpacity(first, first)), null,
                new Point(first.X, first.Y),
                _livePrevHalf, _livePrevHalf));
        }

        while (_liveCurveIndex <= pts.Count - 2)
        {
            int c = _liveCurveIndex++;
            var samples = InkSmoothing.SegmentSamples(
                pts[c - 1], pts[c], pts[c + 1], isFirst: c == 1);
            EmitLiveRibbon(samples);
        }

        // Bake hundreds of segment visuals into one so a very long
        // stroke does not grow the visual tree without bound.
        if (_liveInkVisual.Children.Count > 160) BakeLiveInk();
        DrawLiveTip();
    }

    /// <summary>Draws curve samples as one ribbon polygon visual,
    /// continuing exactly from the previous segment's edge.</summary>
    private void EmitLiveRibbon(List<InkPoint> samples)
    {
        if (samples.Count == 0 || _liveTipCenter == null) return;
        var centers = new List<InkPoint> { _liveTipCenter };
        centers.AddRange(samples);
        var lefts = new List<(double X, double Y)> { _livePrevLeft };
        var rights = new List<(double X, double Y)> { _livePrevRight };
        double opacitySum = 0;
        for (int i = 1; i < centers.Count; i++)
        {
            var prev = centers[i - 1];
            var cur = centers[i];
            double dx = cur.X - prev.X, dy = cur.Y - prev.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            // Direction from neighbours so the normal turns
            // gradually through the curve (no edge kinks).
            var ahead = centers[Math.Min(centers.Count - 1, i + 1)];
            double ddx = ahead.X - prev.X, ddy = ahead.Y - prev.Y;
            double dlen = Math.Sqrt(ddx * ddx + ddy * ddy);
            if (dlen < 1e-6) { ddx = 1; ddy = 0; dlen = 1; }
            _liveArcLength += len;
            double half = LiveHalfWidth(cur, _liveArcLength);
            double nx = -ddy / dlen, ny = ddx / dlen;
            lefts.Add((cur.X + nx * half, cur.Y + ny * half));
            rights.Add((cur.X - nx * half, cur.Y - ny * half));
            _livePrevHalf = half;
            opacitySum += LiveOpacity(prev, cur);
        }
        var brush = LiveBrush(opacitySum / Math.Max(1, samples.Count));
        AddLiveVisual(dc => DrawRibbonPolygon(dc, brush, lefts, rights));
        _livePrevLeft = lefts[^1];
        _livePrevRight = rights[^1];
        _liveTipCenter = centers[^1].Clone();
    }

    private static void DrawRibbonPolygon(
        DrawingContext dc, Brush brush,
        List<(double X, double Y)> lefts,
        List<(double X, double Y)> rights)
    {
        var geo = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(lefts[0].X, lefts[0].Y), true, true);
            for (int i = 1; i < lefts.Count; i++)
                ctx.LineTo(new Point(lefts[i].X, lefts[i].Y), true, false);
            for (int i = rights.Count - 1; i >= 0; i--)
                ctx.LineTo(new Point(rights[i].X, rights[i].Y), true, false);
        }
        geo.Freeze();
        dc.DrawGeometry(brush, null, geo);
    }

    /// <summary>
    /// Live tip (never stored): from the last emitted curve point
    /// through the remaining raw samples to the velocity-predicted
    /// point, as a smooth Catmull-Rom ribbon redrawn in place each
    /// sample. The visible tip is final-quality curve, tracks the
    /// hand between OS packets, and is replaced by real segments
    /// as samples arrive; cleared on lift.
    /// </summary>
    private void DrawLiveTip()
    {
        using var dc = _predictedVisual.RenderOpen();
        var stroke = _liveStroke;
        if (stroke == null || _drag != DragMode.Draw ||
            _liveTipCenter == null)
            return;
        var pts = stroke.Points;
        var remaining = pts.Skip(Math.Max(1, _liveCurveIndex)).ToList();
        var predicted = InkSmoothing.PredictPoint(pts);
        var samples = InkSmoothing.LiveTipSamples(
            _liveTipCenter, remaining, predicted);
        if (samples.Count == 0) return;

        var centers = new List<InkPoint> { _liveTipCenter };
        centers.AddRange(samples);
        var lefts = new List<(double X, double Y)> { _livePrevLeft };
        var rights = new List<(double X, double Y)> { _livePrevRight };
        double arc = _liveArcLength;
        for (int i = 1; i < centers.Count; i++)
        {
            var prev = centers[i - 1];
            var cur = centers[i];
            double dx = cur.X - prev.X, dy = cur.Y - prev.Y;
            arc += Math.Sqrt(dx * dx + dy * dy);
            var ahead = centers[Math.Min(centers.Count - 1, i + 1)];
            double ddx = ahead.X - prev.X, ddy = ahead.Y - prev.Y;
            double dlen = Math.Sqrt(ddx * ddx + ddy * ddy);
            if (dlen < 1e-6) { ddx = 1; ddy = 0; dlen = 1; }
            // Tip narrows slightly into the prediction so it blends
            // with the real segment that replaces it.
            double taper = i == centers.Count - 1 && predicted != null
                ? 0.82 : 1.0;
            double half = LiveHalfWidth(cur, arc) * taper;
            double nx = -ddy / dlen, ny = ddx / dlen;
            lefts.Add((cur.X + nx * half, cur.Y + ny * half));
            rights.Add((cur.X - nx * half, cur.Y - ny * half));
        }
        dc.PushTransform(new TranslateTransform(ViewOffset.X, ViewOffset.Y));
        dc.PushTransform(new ScaleTransform(ViewScale, ViewScale));
        DrawRibbonPolygon(dc,
            LiveBrush(LiveOpacity(pts[^1], pts[^1])), lefts, rights);
        dc.Pop(); dc.Pop();
    }

    private void AddLiveVisual(Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual
        {
            Transform = new TransformGroup
            {
                Children =
                {
                    new ScaleTransform(ViewScale, ViewScale),
                    new TranslateTransform(ViewOffset.X, ViewOffset.Y)
                }
            }
        };
        using (var dc = visual.RenderOpen()) draw(dc);
        _liveInkVisual.Children.Add(visual);
    }

    private void BakeLiveInk()
    {
        var baked = new DrawingVisual();
        using (var dc = baked.RenderOpen())
        {
            foreach (DrawingVisual child in _liveInkVisual.Children)
            {
                if (child.Transform != null)
                    dc.PushTransform(child.Transform);
                dc.DrawDrawing(child.Drawing);
                if (child.Transform != null) dc.Pop();
            }
        }
        _liveInkVisual.Children.Clear();
        _liveInkVisual.Children.Add(baked);
    }

    /// <summary>Discards the in-progress finger stroke (a second
    /// contact landed / stylus took over): the hand is about to rub,
    /// so the partial ink must not commit.</summary>
    private void CancelTouchInk()
    {
        if (!_touchWriting) return;
        _touchWriting = false;
        _touchWritingId = null;
        if (_drag == DragMode.Draw)
        {
            _liveStroke = null;
            ClearLiveInk();
        }
        else if (_drag == DragMode.Erase && _erasedThisDrag.Count > 0)
        {
            StrokesErased?.Invoke(new List<Stroke>(_erasedThisDrag));
            _erasedThisDrag.Clear();
        }
        if (_drag is DragMode.Draw or DragMode.Erase)
            _drag = DragMode.None;
        InvalidateVisual();
    }

    // ----- Velocity dynamics -----

    private void BeginInkTracking(Point screenPos)
    {
        _lastInkPagePos = ScreenToPage(screenPos);
        _lastInkAt = DateTime.UtcNow;
    }

    /// <summary>Pressure with velocity thinning baked in (brush thins
    /// most). <paramref name="sampleMs"/> is the time this sample
    /// represents (event interval / coalesced packet count).</summary>
    private double DynamicPressure(InkPoint pagePoint, double rawPressure,
                                   double sampleMs)
    {
        double dist = Math.Sqrt(
            Math.Pow(pagePoint.X - _lastInkPagePos.X, 2) +
            Math.Pow(pagePoint.Y - _lastInkPagePos.Y, 2));
        _lastInkPagePos = new Point(pagePoint.X, pagePoint.Y);
        if (_liveStroke == null || !_liveStroke.PressureSensitive)
            return rawPressure;
        double speed = dist / Math.Max(1.0, sampleMs);
        return InkDynamics.EffectivePressure(
            rawPressure, speed, _liveStroke.Profile);
    }

    /// <summary>Selection bounds in stage DIP (for the floating
    /// Duplicate/Delete/Done icons at the shape's right corner).</summary>
    public Rect? SelectionScreenBounds()
    {
        if (SelectionBoundsPage() is not { } b) return null;
        var p0 = PageToScreen(b.MinX, b.MinY);
        var p1 = PageToScreen(b.MaxX, b.MaxY);
        return new Rect(p0.X - 6, p0.Y - 6,
                        Math.Max(4, p1.X - p0.X + 12),
                        Math.Max(4, p1.Y - p0.Y + 12));
    }

    private (double MinX, double MinY, double MaxX, double MaxY)? SelectionBoundsPage()
    {
        if (_selected.Count == 0) return null;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var s in _selected)
        {
            var b = ShapeGeometry.Bounds(s);
            minX = Math.Min(minX, b.MinX); minY = Math.Min(minY, b.MinY);
            maxX = Math.Max(maxX, b.MaxX); maxY = Math.Max(maxY, b.MaxY);
        }
        return (minX, minY, maxX, maxY);
    }

    private void DrawSelection(DrawingContext dc)
    {
        var accent = new SolidColorBrush(Color.FromRgb(79, 70, 229));
        if (_drag == DragMode.SelectLasso && _lassoPoints.Count >= 2)
        {
            // Freeform lasso loop: dashed outline + soft fill, closing
            // back to the start so the circled area is obvious.
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(PageToScreen(_lassoPoints[0].X, _lassoPoints[0].Y),
                                true, true);
                ctx.PolyLineTo(_lassoPoints.Skip(1)
                    .Select(p => PageToScreen(p.X, p.Y)).ToList(), true, false);
            }
            geo.Freeze();
            var pen = new Pen(accent, 1.6) { DashStyle = DashStyles.Dash };
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(36, 79, 70, 229)),
                            pen, geo);
        }
        if (_drag == DragMode.SelectRect)
        {
            var p0 = PageToScreen(Math.Min(_selectRectStart.X, _selectRectCurrent.X),
                                  Math.Min(_selectRectStart.Y, _selectRectCurrent.Y));
            var p1 = PageToScreen(Math.Max(_selectRectStart.X, _selectRectCurrent.X),
                                  Math.Max(_selectRectStart.Y, _selectRectCurrent.Y));
            var pen = new Pen(accent, 1.4) { DashStyle = DashStyles.Dash };
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(36, 79, 70, 229)), pen,
                             new Rect(p0, p1));
        }

        if (SelectionBoundsPage() is { } b)
        {
            var p0 = PageToScreen(b.MinX, b.MinY);
            var p1 = PageToScreen(b.MaxX, b.MaxY);
            var rect = new Rect(p0.X - 6, p0.Y - 6, Math.Max(4, p1.X - p0.X + 12), Math.Max(4, p1.Y - p0.Y + 12));
            var pen = new Pen(accent, 1.6) { DashStyle = DashStyles.Dash };
            dc.DrawRectangle(null, pen, rect);
            // Corner resize handles (all four) + rotate handle above
            // the top centre, Note-style shape editing.
            foreach (var corner in new[] { rect.TopLeft, rect.TopRight,
                                           rect.BottomLeft, rect.BottomRight })
                dc.DrawRectangle(Brushes.White, new Pen(accent, 1.6),
                    new Rect(corner.X - 8, corner.Y - 8, 16, 16));
            var rot = new Point((rect.Left + rect.Right) / 2, rect.Top - 30);
            dc.DrawLine(new Pen(accent, 1.4), new Point(rot.X, rect.Top), rot);
            dc.DrawEllipse(Brushes.White, new Pen(accent, 1.6), rot, 10, 10);
            dc.DrawEllipse(accent, null, rot, 3, 3);
        }
    }

    private void DrawOverlays(DrawingContext dc)
    {
        DrawPalmFeedback(dc);
        DrawGeometryOverlays(dc);
        if (_protractorVisible) DrawProtractor(dc);
        if (_rulerVisible) DrawRuler(dc);
        DrawLaser(dc);
    }

    /// <summary>Esc handling: dismisses geometry overlays first.
    /// Returns true when something was dismissed.</summary>
    public bool DismissOverlays()
    {
        // Compass cancel also restores the previous tool (one-shot).
        bool any = CancelCompass() || DismissGeometryOverlays();
        if (_rulerVisible) { _rulerVisible = false; any = true; }
        if (_protractorVisible) { _protractorVisible = false; any = true; }
        if (any) InvalidateVisual();
        return any;
    }

    private void DrawRuler(DrawingContext dc)
    {
        dc.PushTransform(new TranslateTransform(_rulerCenter.X, _rulerCenter.Y));
        dc.PushTransform(new RotateTransform(_rulerAngleDeg));

        // Roller scale like the photo: white/cream plastic, INCH scale
        // along the top edge, CM scale along the bottom, soft shadow,
        // bevel highlight and a red centre line.
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(75, 0, 0, 0)), null,
            new Rect(-RulerLength / 2 + 3, -RulerWidth / 2 + 6, RulerLength, RulerWidth), 6, 6);
        var body = new LinearGradientBrush(
            Color.FromArgb(242, 255, 255, 255), Color.FromArgb(232, 226, 232, 240), 90);
        body.Freeze();
        var edge = new Pen(new SolidColorBrush(Color.FromArgb(240, 100, 116, 139)), 1.5);
        edge.Freeze();
        dc.DrawRoundedRectangle(body, edge,
            new Rect(-RulerLength / 2, -RulerWidth / 2, RulerLength, RulerWidth), 6, 6);
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)), 1.8),
            new Point(-RulerLength / 2 + 6, -RulerWidth / 2 + 2.5),
            new Point(RulerLength / 2 - 6, -RulerWidth / 2 + 2.5));
        // Red centre line (roller scales carry one for parallel work).
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(200, 220, 38, 38)), 1.4),
            new Point(-RulerLength / 2 + 8, 0), new Point(RulerLength / 2 - 8, 0));

        var tickPen = new Pen(new SolidColorBrush(Color.FromArgb(235, 30, 41, 59)), 1);
        tickPen.Freeze();
        var textBrush = new SolidColorBrush(Color.FromArgb(235, 30, 41, 59));
        textBrush.Freeze();
        // Inch ticks along the top edge (96 DIP per inch, 1/8 steps).
        for (double inch = 0; inch * 96 <= RulerLength - 16; inch += 0.125)
        {
            double x = -RulerLength / 2 + 8 + inch * 96;
            bool whole = Math.Abs(inch - Math.Round(inch)) < 0.01;
            bool half = Math.Abs(inch * 2 - Math.Round(inch * 2)) < 0.01;
            dc.DrawLine(tickPen, new Point(x, -RulerWidth / 2),
                        new Point(x, -RulerWidth / 2 + (whole ? 14 : half ? 10 : 6.5)));
            if (whole && inch > 0)
                DrawSmallText(dc, ((int)inch).ToString(), new Point(x - 4, -RulerWidth / 2 + 15), textBrush, 9.5);
        }
        // Centimetre/mm ticks along the bottom edge (37.795 DIP per cm).
        for (double cm = 0; cm * 37.795 <= RulerLength - 16; cm += 0.5)
        {
            double x = -RulerLength / 2 + 8 + cm * 37.795;
            bool whole = Math.Abs(cm - Math.Round(cm)) < 0.01;
            dc.DrawLine(tickPen, new Point(x, RulerWidth / 2),
                        new Point(x, RulerWidth / 2 - (whole ? 14 : 8)));
            if (whole && cm > 0)
                DrawSmallText(dc, ((int)cm).ToString(), new Point(x - 4, RulerWidth / 2 - 25), textBrush, 9.5);
        }
        DrawSmallText(dc, "INCH", new Point(-RulerLength / 2 + 8, -RulerWidth / 2 + 15), textBrush, 8.5);
        DrawSmallText(dc, "CM", new Point(-RulerLength / 2 + 8, RulerWidth / 2 - 25), textBrush, 8.5);
        DrawSmallText(dc, $"{((_rulerAngleDeg % 360) + 360) % 360:0}°",
            new Point(RulerLength / 2 - 42, -9), textBrush, 11);

        // Rotate handle at the right end (large touch target).
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(80, 0, 0, 0)), null,
            new Point(RulerLength / 2 + 20, 3.5), 14, 14);
        dc.DrawEllipse(Brushes.White, edge, new Point(RulerLength / 2 + 18, 0), 14, 14);
        DrawSmallText(dc, "⟳", new Point(RulerLength / 2 + 11, -10), textBrush, 15);

        dc.Pop();
        dc.Pop();
    }

    private void DrawProtractor(DrawingContext dc)
    {
        // Yellow translucent protractor like the photo: outer 0-180
        // scale, inner reverse scale, degree numbers, inner cut-out
        // semicircle and centre crosshair.
        var centre = _protractorCenter;
        double radius = ProtractorRadius;
        var body = new LinearGradientBrush(
            Color.FromArgb(205, 253, 224, 71), Color.FromArgb(185, 250, 204, 21), 90);
        body.Freeze();
        var edge = new Pen(new SolidColorBrush(Color.FromArgb(240, 202, 138, 4)), 1.8);
        edge.Freeze();

        StreamGeometry Semicircle(double r)
        {
            var geo = new StreamGeometry { FillRule = FillRule.EvenOdd };
            using var ctx = geo.Open();
            ctx.BeginFigure(new Point(centre.X - r, centre.Y), true, true);
            ctx.ArcTo(new Point(centre.X + r, centre.Y), new Size(r, r), 0, false,
                SweepDirection.Clockwise, true, false);
            geo.Freeze();
            return geo;
        }

        dc.PushTransform(new TranslateTransform(3, 6));
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(65, 0, 0, 0)), null, Semicircle(radius));
        dc.Pop();

        // Body with inner cut-out (EvenOdd: outer + inner semicircle).
        var bodyGeo = new StreamGeometry { FillRule = FillRule.EvenOdd };
        using (var ctx = bodyGeo.Open())
        {
            ctx.BeginFigure(new Point(centre.X - radius, centre.Y), true, true);
            ctx.ArcTo(new Point(centre.X + radius, centre.Y), new Size(radius, radius),
                0, false, SweepDirection.Clockwise, true, false);
            double inner = radius * 0.52;
            ctx.BeginFigure(new Point(centre.X - inner, centre.Y), true, true);
            ctx.ArcTo(new Point(centre.X + inner, centre.Y), new Size(inner, inner),
                0, false, SweepDirection.Clockwise, true, false);
        }
        bodyGeo.Freeze();
        dc.DrawGeometry(body, edge, bodyGeo);
        // Bevel highlight along the outer rim.
        dc.DrawGeometry(null,
            new Pen(new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), 2),
            Semicircle(radius - 3));

        var tickPen = new Pen(new SolidColorBrush(Color.FromArgb(235, 113, 63, 18)), 1);
        tickPen.Freeze();
        var textBrush = new SolidColorBrush(Color.FromArgb(240, 113, 63, 18));
        textBrush.Freeze();
        for (int deg = 0; deg <= 180; deg += 5)
        {
            double rad = deg * Math.PI / 180;
            double cos = Math.Cos(rad), sin = Math.Sin(rad);
            bool ten = deg % 10 == 0;
            // Outer scale ticks.
            dc.DrawLine(tickPen,
                new Point(centre.X - cos * (radius - (ten ? 16 : 10)),
                          centre.Y - sin * (radius - (ten ? 16 : 10))),
                new Point(centre.X - cos * radius, centre.Y - sin * radius));
            // Inner reverse-scale ticks.
            double innerR = radius * 0.62;
            dc.DrawLine(tickPen,
                new Point(centre.X - cos * innerR, centre.Y - sin * innerR),
                new Point(centre.X - cos * (innerR + (ten ? 12 : 7)),
                          centre.Y - sin * (innerR + (ten ? 12 : 7))));
            if (ten)
            {
                // Outer numbers 0..180 left-to-right, inner numbers
                // reversed, like a real protractor.
                var outerLabel = new Point(
                    centre.X - cos * (radius - 30) - (deg >= 100 ? 11 : 7),
                    centre.Y - sin * (radius - 30) - 7);
                DrawSmallText(dc, deg.ToString(), outerLabel, textBrush, 10.5);
                var innerLabel = new Point(
                    centre.X - cos * (radius * 0.62 + 24) - (180 - deg >= 100 ? 10 : 6),
                    centre.Y - sin * (radius * 0.62 + 24) - 6);
                DrawSmallText(dc, (180 - deg).ToString(), innerLabel, textBrush, 9);
            }
        }
        // Baseline + centre crosshair + drag hub.
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(220, 113, 63, 18)), 1.6),
            new Point(centre.X - radius, centre.Y), new Point(centre.X + radius, centre.Y));
        dc.DrawLine(tickPen, new Point(centre.X - 14, centre.Y), new Point(centre.X + 14, centre.Y));
        dc.DrawLine(tickPen, new Point(centre.X, centre.Y - 14), new Point(centre.X, centre.Y + 6));
        dc.DrawEllipse(Brushes.White, edge, centre, 10, 10);
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(202, 138, 4)), null, centre, 3, 3);
        DrawSmallText(dc, "PROTRACTOR", new Point(centre.X - 34, centre.Y - radius * 0.40),
            textBrush, 9.5);
    }

    private void DrawLaser(DrawingContext dc)
    {
        if (_laser.Count == 0) return;
        var now = DateTime.UtcNow;
        for (int i = 1; i < _laser.Count; i++)
        {
            double age = (now - _laser[i].At).TotalMilliseconds;
            byte alpha = (byte)Math.Clamp(255 * (1 - age / 900), 0, 255);
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(alpha, 239, 68, 68)), 3.4)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            dc.DrawLine(pen, _laser[i - 1].Pos, _laser[i].Pos);
        }
        var head = _laser[^1].Pos;
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(90, 239, 68, 68)), null, head, 11, 11);
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(239, 68, 68)), null, head, 5, 5);
    }

    private static void DrawSmallText(DrawingContext dc, string text, Point at, Brush brush, double size)
    {
        var ft = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, brush,
            Application.Current?.MainWindow is { } mw ? VisualTreeHelper.GetDpi(mw).PixelsPerDip : 1.0);
        dc.DrawText(ft, at);
    }

    // ----- Ruler helpers -----

    private Point RulerLocal(Point screen)
    {
        double rad = -_rulerAngleDeg * Math.PI / 180;
        double dx = screen.X - _rulerCenter.X, dy = screen.Y - _rulerCenter.Y;
        return new Point(dx * Math.Cos(rad) - dy * Math.Sin(rad),
                         dx * Math.Sin(rad) + dy * Math.Cos(rad));
    }

    private Point RulerToScreen(Point local)
    {
        double rad = _rulerAngleDeg * Math.PI / 180;
        return new Point(_rulerCenter.X + local.X * Math.Cos(rad) - local.Y * Math.Sin(rad),
                         _rulerCenter.Y + local.X * Math.Sin(rad) + local.Y * Math.Cos(rad));
    }

    private bool NearRulerRotateHandle(Point screen) =>
        _rulerVisible && (screen - RulerToScreen(new Point(RulerLength / 2 + 18, 0))).Length <= 15;

    private bool InsideRulerBody(Point screen)
    {
        if (!_rulerVisible) return false;
        var l = RulerLocal(screen);
        return Math.Abs(l.X) <= RulerLength / 2 && Math.Abs(l.Y) < RulerWidth / 2 - 10;
    }

    /// <summary>All overlay edges the pen can snap to (screen DIP):
    /// roller-scale long edges plus geometry-box edges.</summary>
    private List<(Point A, Point B)> SnapSegments()
    {
        var segments = new List<(Point, Point)>();
        if (_rulerVisible)
        {
            foreach (double edge in new[] { -RulerWidth / 2, RulerWidth / 2 })
                segments.Add((RulerToScreen(new Point(-RulerLength / 2, edge)),
                              RulerToScreen(new Point(RulerLength / 2, edge))));
        }
        segments.AddRange(GeometrySnapSegments());
        return segments;
    }

    /// <summary>If the pen starts within 16 DIP of an overlay edge,
    /// remember that edge so the stroke glues to it (straight lines
    /// along ruler / set square / drafter, like real geometry work).</summary>
    private bool TryBeginEdgeSnap(Point screen)
    {
        _snapSegment = null;
        double best = 16;
        foreach (var seg in SnapSegments())
        {
            var (_, dist) = GeometryMath.ProjectOnSegment(
                screen.X, screen.Y, seg.A.X, seg.A.Y, seg.B.X, seg.B.Y);
            if (dist < best)
            {
                best = dist;
                _snapSegment = seg;
            }
        }
        return _snapSegment != null;
    }

    private Point SnapToEdge(Point screen)
    {
        if (_snapSegment is not { } seg) return screen;
        var (point, _) = GeometryMath.ProjectOnSegment(
            screen.X, screen.Y, seg.A.X, seg.A.Y, seg.B.X, seg.B.Y);
        return new Point(point.X, point.Y);
    }

    // ----- Mouse input -----

    private double PressureOf(MouseEventArgs e)
    {
        try
        {
            if (e.StylusDevice != null)
            {
                var points = e.StylusDevice.GetStylusPoints(this);
                if (points.Count > 0)
                    return Math.Clamp(points[^1].PressureFactor, 0.05, 1.0);
            }
        }
        catch { /* mouse fallback below */ }
        return 0.5;
    }

    protected override void OnStylusDown(StylusDownEventArgs e)
    {
        _stylusDown = true;
        CancelTouchInk(); // stylus wins over a finger stroke in progress
        EndPalmErase(); // stylus wins: commit any rub, never erase while writing
        base.OnStylusDown(e); // promotes to mouse: stylus draws with pen tool
    }

    protected override void OnStylusUp(StylusEventArgs e)
    {
        _stylusDown = false;
        base.OnStylusUp(e);
        // Hand may still be rubbing after the stylus lifts: its touch
        // contacts were tracked all along, so the duster can start now
        // without the teacher lifting and re-touching.
        if (_touches.Count > 0) TryStartPalmErase();
    }

    protected override void OnStylusLeave(StylusEventArgs e)
    {
        // Never let a stale stylus flag block touch/palm input forever.
        if (_drag is not (DragMode.Draw or DragMode.Shape or DragMode.Erase))
            _stylusDown = false;
        base.OnStylusLeave(e);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (_drag == DragMode.None) _stylusDown = false;
        base.OnLostMouseCapture(e);
    }

    /// <summary>Stylus is actively laying ink (suppresses palm erase).
    /// Mere stylus-down state must not block hand-rub detection.</summary>
    private bool StylusWriting => _stylusDown &&
        _drag is DragMode.Draw or DragMode.Shape or DragMode.Erase;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        CancelTouchInk(); // mouse/stylus and finger ink never coexist
        var pos = e.GetPosition(this);
        if (TryEyedropperPick(pos)) { e.Handled = true; return; }
        _inertiaTimer.Stop();
        CaptureMouse();
        _downPos = pos;
        _downOffset = ViewOffset;
        _pointerMoved = false;
        _downAt = DateTime.UtcNow;
        _swipeFired = false;
        _snapSegment = null;

        // Slide bitmap still loading: previous page is on screen, so ink
        // tools pause briefly (pan/zoom still work) — no wrong-page ink.
        if (PageSwapPending && Tool is ToolKind.Pen or ToolKind.Highlighter
                or ToolKind.Shapes or ToolKind.Eraser or ToolKind.Select
                or ToolKind.Lasso)
        {
            _drag = DragMode.None;
            e.Handled = true;
            return;
        }

        // Geometry-box tools win over ink tools while active.
        if (Tool != ToolKind.Laser && ActiveGeoTool != GeoToolKind.None)
            WritingStarted?.Invoke(this, EventArgs.Empty);
        if (Tool != ToolKind.Laser && GeometryMouseDown(pos, PressureOf(e)))
        {
            e.Handled = true;
            return;
        }
        // Overlay handles win over tools (but not over the laser).
        if (Tool != ToolKind.Laser && NearRulerRotateHandle(pos))
        {
            _drag = DragMode.RulerRotate;
        }
        else if (Tool != ToolKind.Laser && InsideRulerBody(pos))
        {
            _drag = DragMode.RulerMove;
            _rulerGrabOffset = new Point(pos.X - _rulerCenter.X, pos.Y - _rulerCenter.Y);
        }
        else if (Tool != ToolKind.Laser && _protractorVisible &&
                 (pos - _protractorCenter).Length <= 16)
        {
            _drag = DragMode.ProtractorMove;
            _protractorGrabOffset = new Point(pos.X - _protractorCenter.X, pos.Y - _protractorCenter.Y);
        }
        else
        {
            if (Tool is ToolKind.Pen or ToolKind.Highlighter
                    or ToolKind.Shapes or ToolKind.Eraser or ToolKind.Lasso)
                WritingStarted?.Invoke(this, EventArgs.Empty);
            switch (Tool)
            {
                case ToolKind.Pointer:
                    // Click a shape/art to select + edit it (move,
                    // resize, rotate); empty area swipes/scrolls.
                    if (TryBeginShapeEdit(pos)) break;
                    _drag = DragMode.PointerPan;
                    break;
                case ToolKind.Pen:
                case ToolKind.Highlighter:
                    bool snapped = Tool == ToolKind.Pen && TryBeginEdgeSnap(pos);
                    _liveStroke = NewStroke(snapped ? SnapToEdge(pos) : pos, PressureOf(e));
                    _drag = DragMode.Draw;
                    BeginInkTracking(pos);
                    BeginLiveInk();
                    break;
                case ToolKind.Shapes:
                {
                    var p = ScreenToPage(pos);
                    // Intelligent identification, polyline and curve
                    // collect a free path; the other shapes are the
                    // classic two-point drag box / endpoints.
                    bool freePath = IntelligentShapes ||
                        CurrentShape is ShapeKind.Polyline or ShapeKind.Curve;
                    _liveStroke = new Stroke
                    {
                        Kind = IntelligentShapes ? ShapeKind.Freehand : CurrentShape,
                        Color = CurrentColor,
                        Width = CurrentThickness,
                        Opacity = 1,
                        PressureSensitive = false,
                        Points = { new InkPoint(p.X, p.Y) }
                    };
                    if (!freePath)
                        _liveStroke.Points.Add(new InkPoint(p.X, p.Y));
                    _drag = DragMode.Shape;
                    DrawLiveLayer();
                    break;
                }
                case ToolKind.Eraser:
                    _drag = DragMode.Erase;
                    _erasedThisDrag.Clear();
                    EraseAt(pos);
                    break;
                case ToolKind.Select:
                    BeginSelect(pos);
                    break;
                case ToolKind.Lasso:
                    BeginLasso(pos);
                    break;
                case ToolKind.Laser:
                    _drag = DragMode.Laser;
                    AddLaserPoint(pos);
                    break;
            }
        }
        e.Handled = true;
    }

    /// <summary>Topmost stroke under the point (shapes first-class:
    /// click selects for editing, Note-style).</summary>
    private Stroke? HitStroke(Point screenPos)
    {
        var page = ScreenToPage(screenPos);
        double tol = 14.0 / Math.Max(0.2, ViewScale);
        for (int i = Strokes.Count - 1; i >= 0; i--)
            if (ShapeGeometry.HitTest(Strokes[i], page.X, page.Y, tol))
                return Strokes[i];
        return null;
    }

    /// <summary>Handles/move for the current selection. Returns true
    /// when the press grabbed a handle or the selection body.</summary>
    private bool TryGrabSelection(Point pos)
    {
        if (SelectionBoundsPage() is not { } b) return false;
        var page = ScreenToPage(pos);
        var p0 = PageToScreen(b.MinX, b.MinY);
        var p1 = PageToScreen(b.MaxX, b.MaxY);
        var rect = new Rect(p0.X - 6, p0.Y - 6,
            Math.Max(4, p1.X - p0.X + 12), Math.Max(4, p1.Y - p0.Y + 12));
        // Rotate handle above top centre.
        var rot = new Point((rect.Left + rect.Right) / 2, rect.Top - 30);
        if ((pos - rot).Length <= 20)
        {
            _drag = DragMode.SelectRotate;
            _rotateCentre = new Point((b.MinX + b.MaxX) / 2, (b.MinY + b.MaxY) / 2);
            _rotatePrevAngle = Math.Atan2(page.Y - _rotateCentre.Y, page.X - _rotateCentre.X);
            _transformBefore = SnapshotSelection();
            _lastPagePos = page;
            return true;
        }
        // Any corner resizes, anchored at the opposite corner.
        var corners = new[]
        {
            (Screen: rect.TopLeft, Anchor: new Point(b.MaxX, b.MaxY)),
            (Screen: rect.TopRight, Anchor: new Point(b.MinX, b.MaxY)),
            (Screen: rect.BottomLeft, Anchor: new Point(b.MaxX, b.MinY)),
            (Screen: rect.BottomRight, Anchor: new Point(b.MinX, b.MinY)),
        };
        foreach (var (screen, anchor) in corners)
        {
            if (Math.Abs(pos.X - screen.X) <= 20 && Math.Abs(pos.Y - screen.Y) <= 20)
            {
                _drag = DragMode.SelectScale;
                _scaleAnchor = anchor;
                _scaleStartDist = Math.Max(1, (page - _scaleAnchor).Length);
                _transformBefore = SnapshotSelection();
                _lastPagePos = page;
                return true;
            }
        }
        if (page.X >= b.MinX && page.X <= b.MaxX && page.Y >= b.MinY && page.Y <= b.MaxY)
        {
            _drag = DragMode.SelectMove;
            _transformBefore = SnapshotSelection();
            _lastPagePos = page;
            return true;
        }
        return false;
    }

    /// <summary>Pointer click on a shape: select it and start editing
    /// (drag moves). Returns false on empty area (swipe/scroll).</summary>
    private bool TryBeginShapeEdit(Point pos)
    {
        if (TryGrabSelection(pos)) return true;
        if (HitStroke(pos) is { } hit)
        {
            SetSelection(new[] { hit });
            _drag = DragMode.SelectMove;
            _transformBefore = SnapshotSelection();
            _lastPagePos = ScreenToPage(pos);
            return true;
        }
        if (_selected.Count > 0) ClearSelection();
        return false;
    }

    /// <summary>Shared select-drag move (mouse + touch shape edit).</summary>
    private void SelectDragTo(Point pos)
    {
        var page = ScreenToPage(pos);
        switch (_drag)
        {
            case DragMode.SelectRect:
                _selectRectCurrent = page;
                break;
            case DragMode.SelectLasso:
                AppendLassoPoint(page);
                break;
            case DragMode.SelectMove:
            {
                double dx = page.X - _lastPagePos.X, dy = page.Y - _lastPagePos.Y;
                _lastPagePos = page;
                foreach (var stroke in _selected) ShapeGeometry.Translate(stroke, dx, dy);
                MarkInkDirty();
                SelectionChanged?.Invoke();
                break;
            }
            case DragMode.SelectScale:
            {
                if (_transformBefore == null) return;
                double factor = Math.Clamp((page - _scaleAnchor).Length / _scaleStartDist, 0.05, 20);
                foreach (var item in _transformBefore)
                {
                    item.Stroke.Points = item.Before.Select(pt => pt.Clone()).ToList();
                    ShapeGeometry.ScaleAbout(item.Stroke, _scaleAnchor.X, _scaleAnchor.Y, factor);
                    item.Stroke.Width = Math.Max(0.25, item.WidthBefore * factor);
                }
                MarkInkDirty();
                SelectionChanged?.Invoke();
                break;
            }
            case DragMode.SelectRotate:
            {
                double angle = Math.Atan2(page.Y - _rotateCentre.Y, page.X - _rotateCentre.X);
                double delta = angle - _rotatePrevAngle;
                while (delta > Math.PI) delta -= 2 * Math.PI;
                while (delta < -Math.PI) delta += 2 * Math.PI;
                _rotatePrevAngle = angle;
                foreach (var stroke in _selected)
                    ShapeGeometry.RotateAbout(stroke, _rotateCentre.X, _rotateCentre.Y, delta);
                MarkInkDirty();
                SelectionChanged?.Invoke();
                break;
            }
            default:
                return;
        }
        InvalidateVisual();
    }

    /// <summary>Shared select-drag finish: box/lasso select or transform undo.</summary>
    private void EndSelectDrag()
    {
        if (_drag == DragMode.SelectLasso)
        {
            FinishLasso();
        }
        else if (_drag == DragMode.SelectRect)
        {
            double minX = Math.Min(_selectRectStart.X, _selectRectCurrent.X);
            double maxX = Math.Max(_selectRectStart.X, _selectRectCurrent.X);
            double minY = Math.Min(_selectRectStart.Y, _selectRectCurrent.Y);
            double maxY = Math.Max(_selectRectStart.Y, _selectRectCurrent.Y);
            _selected.Clear();
            if (maxX - minX > 2 || maxY - minY > 2)
                _selected.AddRange(Strokes.Where(st =>
                    ShapeGeometry.IntersectsRect(st, minX, minY, maxX, maxY)));
            SelectionChanged?.Invoke();
        }
        else if (_transformBefore != null)
        {
            var items = _transformBefore
                .Select(t => t with
                {
                    After = ShapeGeometry.SnapshotPoints(t.Stroke),
                    WidthAfter = t.Stroke.Width
                })
                .Where(t => t.WidthBefore != t.WidthAfter ||
                            t.Before.Zip(t.After).Any(pair =>
                                pair.First.X != pair.Second.X ||
                                pair.First.Y != pair.Second.Y))
                .ToList();
            if (items.Count > 0) SelectionTransformed?.Invoke(items);
            _transformBefore = null;
        }
        _drag = DragMode.None;
        InvalidateVisual();
    }

    private void BeginSelect(Point pos)
    {
        var page = ScreenToPage(pos);
        _lastPagePos = page;
        if (TryGrabSelection(pos)) return;
        // Click a shape to select + move it; drag empty area = box.
        if (HitStroke(pos) is { } hit)
        {
            SetSelection(new[] { hit });
            _drag = DragMode.SelectMove;
            _transformBefore = SnapshotSelection();
            return;
        }
        _drag = DragMode.SelectRect;
        _selectRectStart = page;
        _selectRectCurrent = page;
    }

    /// <summary>Lasso press: grabbing the existing selection's handles
    /// or body moves/resizes the group (same as Select); anywhere else
    /// starts a freeform loop around the annotations to take.</summary>
    private void BeginLasso(Point pos)
    {
        _lastPagePos = ScreenToPage(pos);
        if (TryGrabSelection(pos)) return;
        _drag = DragMode.SelectLasso;
        _lassoPoints.Clear();
        var page = ScreenToPage(pos);
        _lassoPoints.Add(new InkPoint(page.X, page.Y));
        InvalidateVisual();
    }

    private void AppendLassoPoint(Point page)
    {
        if (_lassoPoints.Count > 0)
        {
            var last = _lassoPoints[^1];
            double dx = page.X - last.X, dy = page.Y - last.Y;
            // ~3 DIP between kept points: smooth loop, bounded count.
            double minStep = 3.0 / Math.Max(0.2, ViewScale);
            if (dx * dx + dy * dy < minStep * minStep) return;
        }
        _lassoPoints.Add(new InkPoint(page.X, page.Y));
    }

    /// <summary>Lasso release: everything whose outline is fully inside
    /// the loop becomes the selection (move/resize handles, corner
    /// Duplicate/Delete/Done and undo all work as for box select).
    /// A tap-sized loop is a click: select the ink under it, or clear.</summary>
    private void FinishLasso()
    {
        var polygon = _lassoPoints.ToList();
        _lassoPoints.Clear();
        if (polygon.Count >= 3 && LassoGeometry.Area(polygon) > 25)
        {
            _selected.Clear();
            _selected.AddRange(LassoGeometry.SelectInside(Strokes, polygon));
            SelectionChanged?.Invoke();
        }
        else if (polygon.Count > 0)
        {
            var screen = PageToScreen(polygon[0].X, polygon[0].Y);
            if (HitStroke(screen) is { } hit)
                SetSelection(new[] { hit });
            else
                ClearSelection();
        }
        InvalidateVisual();
    }

    /// <summary>Recolour / re-thickness the selection (shape edit via
    /// colour dots + thickness circles). Returns undo items, or null
    /// when nothing is selected / nothing changed.</summary>
    public List<TransformItem>? ApplySelectionStyle(string? color, double? width)
    {
        if (_selected.Count == 0) return null;
        var items = new List<TransformItem>();
        foreach (var stroke in _selected)
        {
            string beforeColor = stroke.Color;
            double beforeWidth = stroke.Width;
            if (color != null) stroke.Color = color;
            if (width != null) stroke.Width = Math.Max(0.25, width.Value);
            if (stroke.Color != beforeColor || stroke.Width != beforeWidth)
                items.Add(new TransformItem(stroke,
                    ShapeGeometry.SnapshotPoints(stroke), beforeWidth,
                    ShapeGeometry.SnapshotPoints(stroke), stroke.Width,
                    beforeColor, stroke.Color));
        }
        if (items.Count == 0) return null;
        MarkInkDirty();
        InvalidateVisual();
        return items;
    }

    private List<TransformItem> SnapshotSelection() =>
        _selected.Select(s => new TransformItem(s, ShapeGeometry.SnapshotPoints(s), s.Width,
                                                ShapeGeometry.SnapshotPoints(s), s.Width)).ToList();

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pos = e.GetPosition(this);
        if (GeometryMouseMove(pos, e.LeftButton == MouseButtonState.Pressed))
            return;

        switch (_drag)
        {
            case DragMode.PointerPan:
                // Pointer tool: horizontal swipe changes slide (right-to-left =
                // next, left-to-right = previous, one per swipe), vertical drag scrolls the
                // tall page. No click-zoom any more (teacher removed
                // it); toolbar / Ctrl+wheel zoom remain.
                if ((pos - _downPos).Length > 5) _pointerMoved = true;
                if (!_swipeFired)
                {
                    int dir = ChromeLogic.SwipeSlideDirection(
                        pos.X - _downPos.X, pos.Y - _downPos.Y,
                        (DateTime.UtcNow - _downAt).TotalMilliseconds);
                    if (dir != 0 && _swipeGate.TryFire(NowMs))
                    {
                        _swipeFired = true;
                        ViewOffset = ClampedOffset(_downOffset);
                        NotifyViewChanged();
                        PageChangeRequested?.Invoke(dir);
                        return;
                    }
                }
                if (_pointerMoved && !_swipeFired)
                    SetPanFromDrag(pos, horizontal: false);
                return;
            case DragMode.MiddlePan:
                if ((pos - _downPos).Length > 5) _pointerMoved = true;
                if (_pointerMoved) SetPanFromDrag(pos);
                return;
            case DragMode.RulerMove:
                _rulerCenter = new Point(pos.X - _rulerGrabOffset.X, pos.Y - _rulerGrabOffset.Y);
                InvalidateVisual();
                return;
            case DragMode.RulerRotate:
                _rulerAngleDeg = Math.Atan2(pos.Y - _rulerCenter.Y, pos.X - _rulerCenter.X) * 180 / Math.PI;
                InvalidateVisual();
                return;
            case DragMode.ProtractorMove:
                _protractorCenter = new Point(pos.X - _protractorGrabOffset.X, pos.Y - _protractorGrabOffset.Y);
                InvalidateVisual();
                return;
            case DragMode.Laser:
                if (e.LeftButton == MouseButtonState.Pressed) AddLaserPoint(pos);
                return;
            case DragMode.SelectRect:
                _selectRectCurrent = ScreenToPage(pos);
                InvalidateVisual();
                return;
            case DragMode.SelectLasso:
                AppendLassoPoint(ScreenToPage(pos));
                InvalidateVisual();
                return;
            case DragMode.SelectRotate:
            {
                var page = ScreenToPage(pos);
                double angle = Math.Atan2(page.Y - _rotateCentre.Y, page.X - _rotateCentre.X);
                double delta = angle - _rotatePrevAngle;
                // Normalise to [-pi, pi] so crossing the branch cut
                // does not spin the shape a full turn.
                while (delta > Math.PI) delta -= 2 * Math.PI;
                while (delta < -Math.PI) delta += 2 * Math.PI;
                _rotatePrevAngle = angle;
                foreach (var stroke in _selected)
                    ShapeGeometry.RotateAbout(stroke, _rotateCentre.X, _rotateCentre.Y, delta);
                MarkInkDirty();
                SelectionChanged?.Invoke();
                InvalidateVisual();
                return;
            }
            case DragMode.SelectMove:
            {
                var page = ScreenToPage(pos);
                double dx = page.X - _lastPagePos.X, dy = page.Y - _lastPagePos.Y;
                _lastPagePos = page;
                foreach (var s in _selected) ShapeGeometry.Translate(s, dx, dy);
                MarkInkDirty();
                SelectionChanged?.Invoke(); // action icons follow the shape
                InvalidateVisual();
                return;
            }
            case DragMode.SelectScale:
            {
                if (_transformBefore == null) return;
                var page = ScreenToPage(pos);
                double factor = Math.Clamp((page - _scaleAnchor).Length / _scaleStartDist, 0.05, 20);
                foreach (var item in _transformBefore)
                {
                    item.Stroke.Points = item.Before.Select(p => p.Clone()).ToList();
                    ShapeGeometry.ScaleAbout(item.Stroke, _scaleAnchor.X, _scaleAnchor.Y, factor);
                    item.Stroke.Width = Math.Max(0.25, item.WidthBefore * factor);
                }
                MarkInkDirty();
                SelectionChanged?.Invoke();
                InvalidateVisual();
                return;
            }
            case DragMode.Shape:
                if (_liveStroke != null && e.LeftButton == MouseButtonState.Pressed)
                {
                    var p = ScreenToPage(pos);
                    bool freePath = IntelligentShapes ||
                        _liveStroke.Kind is ShapeKind.Polyline or ShapeKind.Curve;
                    if (freePath)
                    {
                        var last = _liveStroke.Points[^1];
                        if (Math.Abs(p.X - last.X) + Math.Abs(p.Y - last.Y) > 0.15)
                            _liveStroke.Points.Add(new InkPoint(p.X, p.Y, PressureOf(e)));
                    }
                    else
                    {
                        var end = new InkPoint(p.X, p.Y);
                        // Square is equal-sided by construction; Shift
                        // constrains the rest (square box / 45°).
                        if (_liveStroke.Kind == ShapeKind.Square ||
                            (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                            end = ShapeGeometry.Constrain(_liveStroke.Kind, _liveStroke.Points[0], end);
                        _liveStroke.Points[1] = end;
                    }
                    DrawLiveLayer();
                }
                return;
            case DragMode.Draw:
                if (_liveStroke != null && e.LeftButton == MouseButtonState.Pressed)
                {
                    // Collect EVERY stylus sample since the last event
                    // (coalesced packets: boards report faster than
                    // mouse-move): denser points = smoother live curve,
                    // no faceting, no dropped fast-writing samples.
                    bool added = false;
                    var now = DateTime.UtcNow;
                    double elapsedMs = Math.Max(1.0,
                        (now - _lastInkAt).TotalMilliseconds);
                    if (e.StylusDevice != null && _snapSegment == null)
                    {
                        try
                        {
                            var packets = e.StylusDevice.GetStylusPoints(this);
                            double sampleMs = elapsedMs /
                                Math.Max(1, packets.Count);
                            foreach (var sp in packets)
                            {
                                var pp = ScreenToPage(new Point(sp.X, sp.Y));
                                var l = _liveStroke.Points[^1];
                                if (Math.Abs(pp.X - l.X) + Math.Abs(pp.Y - l.Y) > 0.15)
                                {
                                    double pressure = DynamicPressure(
                                        new InkPoint(pp.X, pp.Y),
                                        Math.Clamp(sp.PressureFactor, 0.05, 1.0),
                                        sampleMs);
                                    _liveStroke.Points.Add(InkSmoothing.FilterPoint(l,
                                        new InkPoint(pp.X, pp.Y, pressure)));
                                    added = true;
                                }
                            }
                        }
                        catch { /* fall through to single point */ }
                    }
                    if (!added)
                    {
                        var effective = _snapSegment != null ? SnapToEdge(pos) : pos;
                        var p = ScreenToPage(effective);
                        var last = _liveStroke.Points[^1];
                        if (Math.Abs(p.X - last.X) + Math.Abs(p.Y - last.Y) > 0.15)
                        {
                            double pressure = DynamicPressure(
                                new InkPoint(p.X, p.Y), PressureOf(e),
                                elapsedMs);
                            _liveStroke.Points.Add(_snapSegment != null
                                ? new InkPoint(p.X, p.Y, pressure)
                                : InkSmoothing.FilterPoint(last,
                                    new InkPoint(p.X, p.Y, pressure)));
                            added = true;
                        }
                    }
                    _lastInkAt = now;
                    if (added) AppendLiveInk(); // O(1) slice, no redraw
                }
                return;
            case DragMode.Erase:
                if (e.LeftButton == MouseButtonState.Pressed) EraseAt(pos);
                return;
        }
    }

    /// <summary>Commits the live stroke (mouse, stylus or finger):
    /// smooths the stored path once, applies shape recognition /
    /// simplification, clears the incremental slices and hands the
    /// stroke to MainWindow. Screen, autosave and export then show
    /// the identical curve.</summary>
    private void FinishLiveStroke()
    {
        if (_liveStroke == null) { ClearLiveInk(); return; }
        var stroke = _liveStroke;
        _liveStroke = null;
        ClearLiveInk();
        bool bigEnough = stroke.Kind == ShapeKind.Freehand
            ? stroke.Points.Count > 0
            : ShapeGeometry.Bounds(stroke) is var b &&
              (b.MaxX - b.MinX > 2 || b.MaxY - b.MinY > 2);
        if (bigEnough)
        {
            if (_drag == DragMode.Shape && IntelligentShapes)
            {
                // Intelligent identification: rough shape snaps to
                // the perfect one; unrecognised ink stays freehand.
                if (ShapeRecognition.Recognize(stroke.Points) is { } rec)
                {
                    stroke.Kind = rec.Kind;
                    stroke.Points = new List<InkPoint> { rec.A, rec.B };
                }
                else
                {
                    stroke.Points = InkSmoothing.Smooth(stroke.Points);
                }
            }
            else if (stroke.Kind == ShapeKind.Polyline)
            {
                var simplified = ShapeRecognition.Simplify(
                    stroke.Points, epsilonPt: 2.5);
                if (simplified.Count >= 2) stroke.Points = simplified;
            }
            else if (stroke.Kind == ShapeKind.Curve)
            {
                stroke.Points = InkSmoothing.Smooth(stroke.Points);
            }
            else if (stroke.Kind == ShapeKind.Freehand)
            {
                stroke.Points = InkSmoothing.Smooth(stroke.Points);
            }
            StrokeCompleted?.Invoke(stroke);
        }
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        var pos = e.GetPosition(this);
        ReleaseMouseCapture();
        _swipeGate.Lift();
        if (GeometryMouseUp(pos))
        {
            e.Handled = true;
            return;
        }

        switch (_drag)
        {
            case DragMode.PointerPan:
                // Click does nothing now: pointer is for swiping slides
                // and scrolling; zoom lives on the toolbar/Ctrl+wheel.
                break;
            case DragMode.Draw:
            case DragMode.Shape:
                FinishLiveStroke();
                break;
            case DragMode.Erase:
                if (_erasedThisDrag.Count > 0)
                    StrokesErased?.Invoke(new List<Stroke>(_erasedThisDrag));
                _erasedThisDrag.Clear();
                break;
            case DragMode.SelectRect:
            {
                double minX = Math.Min(_selectRectStart.X, _selectRectCurrent.X);
                double maxX = Math.Max(_selectRectStart.X, _selectRectCurrent.X);
                double minY = Math.Min(_selectRectStart.Y, _selectRectCurrent.Y);
                double maxY = Math.Max(_selectRectStart.Y, _selectRectCurrent.Y);
                _selected.Clear();
                if (maxX - minX > 2 || maxY - minY > 2)
                    _selected.AddRange(Strokes.Where(s => ShapeGeometry.IntersectsRect(s, minX, minY, maxX, maxY)));
                SelectionChanged?.Invoke();
                InvalidateVisual();
                break;
            }
            case DragMode.SelectLasso:
                FinishLasso();
                break;
            case DragMode.SelectMove:
            case DragMode.SelectScale:
            case DragMode.SelectRotate:
                if (_transformBefore != null)
                {
                    var items = _transformBefore
                        .Select(t => t with
                        {
                            After = ShapeGeometry.SnapshotPoints(t.Stroke),
                            WidthAfter = t.Stroke.Width
                        })
                        .Where(t => t.WidthBefore != t.WidthAfter ||
                                    t.Before.Zip(t.After).Any(pair => pair.First.X != pair.Second.X ||
                                                                      pair.First.Y != pair.Second.Y))
                        .ToList();
                    if (items.Count > 0) SelectionTransformed?.Invoke(items);
                    _transformBefore = null;
                }
                InvalidateVisual();
                break;
        }
        _drag = DragMode.None;
        e.Handled = true;
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        var pos = e.GetPosition(this);
        if (CancelCompass())
        {
            // Right-click cancels the compass: no ink, back to pen.
        }
        else if (Tool != ToolKind.Laser)
            RadialMenuRequested?.Invoke(pos); // Air Command-style quick menu
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton == MouseButton.Middle)
        {
            _drag = DragMode.MiddlePan;
            _pointerMoved = true;
            _downPos = e.GetPosition(this);
            _downOffset = ViewOffset;
            CaptureMouse();
            e.Handled = true;
        }
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton == MouseButton.Middle)
        {
            if (_drag == DragMode.MiddlePan) _drag = DragMode.None;
            ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    // ----- Wheel: scroll within page, slide change at the edge -----

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var pos = e.GetPosition(this);
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        if (!ctrl && GeometryMouseWheel(pos, e.Delta, shift))
        {
            // geometry overlay rotated
        }
        else if (_rulerVisible && !ctrl && (InsideRulerBody(pos) || NearRulerRotateHandle(pos)))
        {
            _rulerAngleDeg += (e.Delta > 0 ? 2 : -2) * (shift ? 5 : 1);
            InvalidateVisual();
        }
        else if (ctrl)
        {
            ZoomAt(pos, e.Delta > 0 ? 1.12 : 1 / 1.12);
        }
        else if (shift)
        {
            RequestWheelPageChange(e.Delta < 0 ? 1 : -1); // Shift+wheel = direct slide change
        }
        else
        {
            double pageH = PageSizePt.Height * ViewScale;
            if (LockMode == MoveLock.Locked)
            {
                RequestWheelPageChange(e.Delta < 0 ? 1 : -1);
            }
            else if (pageH <= ActualHeight + 1)
            {
                // Whole page fits: wheel changes the slide directly.
                RequestWheelPageChange(e.Delta < 0 ? 1 : -1);
            }
            else
            {
                // Tall page (e.g. portrait A4 at Fit Width): wheel scrolls
                // through the page first, stopping exactly flush at the
                // top/bottom edge (zero blank); only the next notch at
                // the edge changes the slide.
                double maxY = 0;                               // top edge flush
                double minY = ActualHeight - pageH;            // bottom edge flush
                if (e.Delta < 0 && ViewOffset.Y <= minY + 0.5)
                {
                    RequestWheelPageChange(1);
                }
                else if (e.Delta > 0 && ViewOffset.Y >= maxY - 0.5)
                {
                    RequestWheelPageChange(-1);
                }
                else
                {
                    double newY = Math.Clamp(ViewOffset.Y + e.Delta, minY, maxY);
                    ViewOffset = ClampedOffset(new Point(ViewOffset.X, newY));
                    NotifyViewChanged();
                }
            }
        }
        e.Handled = true;
    }

    private void RequestWheelPageChange(int direction)
    {
        // Cooldown so one flick does not skip many slides.
        if ((DateTime.UtcNow - _lastWheelPageChange).TotalMilliseconds < 350) return;
        _lastWheelPageChange = DateTime.UtcNow;
        PageChangeRequested?.Invoke(direction);
    }

    // ----- Touch: the selected tool decides what one finger does.
    // Pen/highlighter/eraser + one finger WRITES (passive/silicone
    // stylus included — it reports as touch); Pointer + finger pans /
    // swipes slides; Select/Lasso edit. 2+ fingers / hand rub =
    // automatic eraser, lift = pen again. A resting palm while the
    // stylus writes is tracked only: no ink, no pan, no erase. -----

    private static double ContactSize(TouchEventArgs e, UIElement relativeTo)
    {
        try
        {
            var size = e.GetTouchPoint(relativeTo).Size;
            return Math.Max(size.Width, size.Height);
        }
        catch { return 0; } // board does not report contact size
    }

    /// <summary>One finger begins ink/erase with the selected tool,
    /// exactly like the stylus path (same stroke, same commit).</summary>
    private void BeginTouchInk(Point pos, double contactSize, int touchId)
    {
        WritingStarted?.Invoke(this, EventArgs.Empty);
        _touchWriting = true;
        _touchWritingId = touchId;
        _touchId = touchId;
        if (Tool == ToolKind.Eraser)
        {
            _drag = DragMode.Erase;
            _erasedThisDrag.Clear();
            EraseAt(pos);
            return;
        }
        bool snapped = Tool == ToolKind.Pen && TryBeginEdgeSnap(pos);
        _snapSegment = snapped ? _snapSegment : null;
        _liveStroke = NewStroke(snapped ? SnapToEdge(pos) : pos,
                                InkDynamics.FingerPressure(contactSize));
        _drag = DragMode.Draw;
        BeginInkTracking(pos);
        BeginLiveInk();
    }

    private void MoveTouchInk(Point pos, double contactSize)
    {
        if (_drag == DragMode.Erase)
        {
            EraseAt(pos);
            return;
        }
        if (_drag != DragMode.Draw || _liveStroke == null) return;
        var now = DateTime.UtcNow;
        double elapsedMs = Math.Max(1.0,
            (now - _lastInkAt).TotalMilliseconds);
        _lastInkAt = now;
        var effective = _snapSegment != null ? SnapToEdge(pos) : pos;
        var target = ScreenToPage(effective);
        var last = _liveStroke.Points[^1];
        double pressure = DynamicPressure(
            new InkPoint(target.X, target.Y),
            InkDynamics.FingerPressure(contactSize), elapsedMs);
        // Filter the target once (jitter), then subdivide the gap:
        // touch reports far fewer samples than a stylus, and fast
        // finger writing must not facet into straight chords.
        var filtered = _snapSegment != null
            ? new InkPoint(target.X, target.Y, pressure)
            : InkSmoothing.FilterPoint(last,
                  new InkPoint(target.X, target.Y, pressure));
        double maxStep = Math.Clamp(3.0 / Math.Max(0.2, ViewScale),
                                    0.8, 6.0);
        foreach (var pt in InkDynamics.Subdivide(last, filtered, maxStep))
        {
            var l = _liveStroke.Points[^1];
            if (Math.Abs(pt.X - l.X) + Math.Abs(pt.Y - l.Y) > 0.12)
                _liveStroke.Points.Add(pt);
        }
        AppendLiveInk(); // O(new samples), never a full redraw
    }

    private void EndTouchInk()
    {
        _touchWriting = false;
        _touchWritingId = null;
        if (_drag == DragMode.Draw)
            FinishLiveStroke();
        else if (_drag == DragMode.Erase)
        {
            if (_erasedThisDrag.Count > 0)
                StrokesErased?.Invoke(new List<Stroke>(_erasedThisDrag));
            _erasedThisDrag.Clear();
            InvalidateVisual();
        }
        _drag = DragMode.None;
        _snapSegment = null;
    }

    protected override void OnTouchDown(TouchEventArgs e)
    {
        // Always track contacts, even while the stylus is down: if the
        // stylus lifts mid-rub the hand is already known. Handled=true
        // prevents mouse promotion; finger ink is handled explicitly
        // here so it can never double-draw through promotion.
        _inertiaTimer.Stop();
        var pos = e.GetTouchPoint(this).Position;
        if (EyedropperArmed)
        {
            TryEyedropperPick(pos);
            e.Handled = true;
            return;
        }
        double contactSize = ContactSize(e, this);
        _touches[e.TouchDevice.Id] = (pos, contactSize);
        e.TouchDevice.Capture(this);
        e.Handled = true;

        // Resting palm/fingers while the stylus writes: track only.
        // No ink, no pan, no erase — the writing hand is safe.
        if (StylusWriting) return;

        // Second contact while finger-writing: the hand is landing to
        // rub. Discard the partial stroke; the duster takes over.
        if (_touchWriting && _touches.Count > 1) CancelTouchInk();

        if (TryStartPalmErase()) return;
        if (_palm.IsCandidate || _touches.Count > 1)
        {
            // Rub candidate forming: stop panning and undo the small
            // pan the first finger made, so the page does not jump
            // while the teacher starts rubbing. (Only when a pan was
            // actually in progress — never restore a stale offset.)
            bool wasPanning = _touchId != null && !_touchWriting &&
                              !_touchEditing;
            _touchId = null;
            _touchVelocity = new Vector(0, 0);
            if (wasPanning && ViewOffset != _touchStartOffset)
            {
                ViewOffset = _touchStartOffset;
                NotifyViewChanged();
            }
            return;
        }
        if (_touches.Count != 1) return;

        var action = FingerLogic.Decide(Tool, _touches.Count,
                                        StylusWriting, PageSwapPending);
        if (action == FingerAction.Edit && Tool == ToolKind.Lasso)
        {
            WritingStarted?.Invoke(this, EventArgs.Empty);
            BeginLasso(pos);
            _touchEditing = true;
            _touchId = e.TouchDevice.Id;
            return;
        }
        if (Tool is ToolKind.Pointer or ToolKind.Select
                && !PageSwapPending && TryBeginShapeEdit(pos))
        {
            // Finger on a shape: select + move/resize/rotate it.
            _touchEditing = true;
            _touchId = e.TouchDevice.Id;
            return;
        }
        if (action == FingerAction.Ink &&
            ActiveGeoTool == GeoToolKind.None)
        {
            BeginTouchInk(pos, contactSize, e.TouchDevice.Id);
            return;
        }
        // Pointer (and shapes/laser): one finger pans/swipes.
        _touchId = e.TouchDevice.Id;
        _touchLast = pos;
        _touchStart = pos;
        _touchStartOffset = ViewOffset;
        _touchStartAt = DateTime.UtcNow;
        _touchSwipeFired = false;
        _touchLastAt = DateTime.UtcNow;
        _touchVelocity = new Vector(0, 0);
    }

    protected override void OnTouchMove(TouchEventArgs e)
    {
        if (!_touches.ContainsKey(e.TouchDevice.Id))
        {
            base.OnTouchMove(e);
            return;
        }
        var pos = e.GetTouchPoint(this).Position;
        double contactSize = ContactSize(e, this);
        _touches[e.TouchDevice.Id] = (pos, contactSize);
        e.Handled = true;

        if (StylusWriting) return; // resting hand: tracked, inert
        if (_touchEditing)
        {
            if (e.TouchDevice.Id == _touchId) SelectDragTo(pos);
            return;
        }
        if (_palmActive) { PalmEraseStep(); return; }
        if (TryStartPalmErase()) return;
        if (_palm.IsCandidate || _touches.Count > 1) return; // rub forming
        if (_touchWriting)
        {
            if (e.TouchDevice.Id == _touchWritingId)
                MoveTouchInk(pos, contactSize);
            return;
        }
        if (_touchId == null || e.TouchDevice.Id != _touchId) return;
        var now = DateTime.UtcNow;
        double dt = Math.Max(0.001, (now - _touchLastAt).TotalSeconds);
        var delta = pos - _touchLast;
        _touchVelocity = _touchVelocity * 0.6 + (delta / dt) * 0.4;
        _touchLast = pos;
        _touchLastAt = now;
        if (Tool == ToolKind.Pointer)
        {
            // Finger swipe with pointer tool changes slide, same rule
            // as mouse/stylus; vertical finger drag scrolls.
            if (!_touchSwipeFired)
            {
                int dir = ChromeLogic.SwipeSlideDirection(
                    pos.X - _touchStart.X, pos.Y - _touchStart.Y,
                    (now - _touchStartAt).TotalMilliseconds);
                if (dir != 0 && _swipeGate.TryFire(NowMs))
                {
                    _touchSwipeFired = true;
                    _touchVelocity = new Vector(0, 0);
                    PageChangeRequested?.Invoke(dir);
                    return;
                }
            }
            if (!_touchSwipeFired) ApplyPanDelta(0, delta.Y);
            return;
        }
        ApplyPanDelta(delta.X, delta.Y); // lock-aware: vertical-only in fullscreen
    }

    protected override void OnTouchUp(TouchEventArgs e)
    {
        _swipeGate.Lift();
        if (_touchEditing)
        {
            if (e.TouchDevice.Id != _touchId)
            {
                _touches.Remove(e.TouchDevice.Id);
                e.TouchDevice.Capture(null);
                e.Handled = true;
                return;
            }
            _touchEditing = false;
            _touches.Remove(e.TouchDevice.Id);
            e.TouchDevice.Capture(null);
            EndSelectDrag();
            _touchId = null;
            e.Handled = true;
            return;
        }
        if (_touchWriting && e.TouchDevice.Id == _touchWritingId)
        {
            _touches.Remove(e.TouchDevice.Id);
            e.TouchDevice.Capture(null);
            EndTouchInk(); // commit finger ink like stylus ink
            _touchId = null;
            if (_touches.Count == 0) _palm.Lift();
            e.Handled = true;
            return;
        }
        bool wasPan = _touchId != null && e.TouchDevice.Id == _touchId;
        _touches.Remove(e.TouchDevice.Id);
        e.TouchDevice.Capture(null);
        if (_palmActive)
        {
            // Rub session ends when the hand fully lifts; one undo unit.
            // Tool was never switched, so the pen is live again at once.
            if (_touches.Count == 0) EndPalmErase();
            else PalmEraseStep();
            e.Handled = true;
            return;
        }
        if (_touches.Count == 0) _palm.Lift(); // candidate dropped
        if (!wasPan) { e.Handled = true; return; }
        _touchId = null;
        if (_touchSwipeFired) _touchVelocity = new Vector(0, 0);
        if (_touchVelocity.Length > 60 && LockMode != MoveLock.Locked &&
            Tool == ToolKind.Pointer)
        {
            _inertiaVelocity = _touchVelocity;
            _inertiaTimer.Start();
        }
        e.Handled = true;
    }

    /// <summary>Starts palm erase if the current contacts look like a
    /// whole hand. Returns true when the gesture is now a duster.</summary>
    private bool TryStartPalmErase()
    {
        if (_palmActive) return true;
        if (PageSwapPending) return false; // never erase the wrong page
        if (_touches.Count == 0) return false;
        double maxSize = _touches.Values.Max(t => t.Size);
        var (cx, cy, _) = PalmLogic.Centroid(
            _touches.Values.Select(t => (t.Pos.X, t.Pos.Y)).ToList());
        var phase = _palm.Observe(Tool, _touches.Count, maxSize,
                                  StylusWriting, cx, cy);
        if (phase != PalmPhase.Erasing) return false;
        _touchId = null; // panning stops, duster takes over
        _touchVelocity = new Vector(0, 0);
        _inertiaTimer.Stop();
        _palmErased.Clear();
        _palmPos = new Point(cx, cy); // rub path starts at the hand
        WritingStarted?.Invoke(this, EventArgs.Empty); // hide popovers/panel
        PalmEraseStep();
        return true;
    }

    private void PalmEraseStep()
    {
        if (!_palmActive || _touches.Count == 0) return;
        var points = _touches.Values.Select(t => (t.Pos.X, t.Pos.Y)).ToList();
        var (cx, cy, spread) = PalmLogic.Centroid(points);
        double maxSize = _touches.Values.Max(t => t.Size);
        var centre = new Point(cx, cy);
        _palmRadius = PalmLogic.EraseRadius(spread, maxSize);

        // Erase along the rub path so fast rubs leave no gaps.
        double dist = (centre - _palmPos).Length;
        int steps = Math.Max(1, (int)Math.Ceiling(dist / Math.Max(12, _palmRadius * 0.4)));
        for (int i = 1; i <= steps; i++)
        {
            var at = new Point(
                _palmPos.X + (centre.X - _palmPos.X) * i / steps,
                _palmPos.Y + (centre.Y - _palmPos.Y) * i / steps);
            EraseInRadius(at, _palmRadius);
        }
        _palmPos = centre;
        InvalidateVisual(); // duster feedback follows the hand
    }

    private void EraseInRadius(Point screenCentre, double radiusDip)
    {
        var p = ScreenToPage(screenCentre);
        double threshold = radiusDip / ViewScale;
        var hits = Strokes
            .Where(s => !_palmErased.Contains(s) &&
                        ShapeGeometry.DistanceToOutline(s, p.X, p.Y) <= threshold + s.Width / 2)
            .ToList();
        if (hits.Count == 0) return;
        _palmErased.AddRange(hits);
        Strokes = Strokes.Except(hits).ToList(); // hide immediately
        MarkInkDirty();
    }

    /// <summary>Ends the rub: everything erased becomes one undoable
    /// action (same event the eraser tool uses).</summary>
    private void EndPalmErase()
    {
        bool wasErasing = _palmActive;
        _palm.Lift(); // pen tool was never switched: live again now
        if (!wasErasing) return;
        if (_palmErased.Count > 0)
            StrokesErased?.Invoke(new List<Stroke>(_palmErased));
        _palmErased.Clear();
        InvalidateVisual();
    }

    private void DrawPalmFeedback(DrawingContext dc)
    {
        if (!_palmActive) return;
        // Soft translucent duster area under the hand.
        var fill = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Color.FromArgb(70, 226, 232, 240), 0),
                new GradientStop(Color.FromArgb(28, 226, 232, 240), 0.75),
                new GradientStop(Color.FromArgb(0, 226, 232, 240), 1),
            }
        };
        dc.DrawEllipse(fill,
            new Pen(new SolidColorBrush(Color.FromArgb(90, 148, 163, 184)), 1.5),
            _palmPos, _palmRadius, _palmRadius);
    }

    // ----- Helpers -----

    private void AddLaserPoint(Point pos)
    {
        _laser.Add((pos, DateTime.UtcNow));
        if (!_laserTimer.IsEnabled) _laserTimer.Start();
        InvalidateVisual();
    }

    private Stroke NewStroke(Point screenPos, double pressure)
    {
        var p = ScreenToPage(screenPos);
        if (Tool == ToolKind.Highlighter)
        {
            return new Stroke
            {
                Color = HighlighterColor,
                Width = InkPalette.ClampHighlighterThickness(HighlighterThickness),
                Opacity = 0.45,
                PressureSensitive = false,
                Points = { new InkPoint(p.X, p.Y, pressure) }
            };
        }

        var (widthFactor, opacity, pressureSensitive) = PenTypeInfo.Of(CurrentPenType);
        return new Stroke
        {
            Color = CurrentColor,
            Width = CurrentThickness * widthFactor,
            Opacity = opacity,
            PressureSensitive = pressureSensitive,
            Pen = CurrentPenType,
            Points = { new InkPoint(p.X, p.Y, pressure) }
        };
    }

    private void EraseAt(Point screenPos)
    {
        var p = ScreenToPage(screenPos);
        double threshold = 10.0 / ViewScale;
        var hits = Strokes
            .Where(s => !_erasedThisDrag.Contains(s) &&
                        ShapeGeometry.DistanceToOutline(s, p.X, p.Y) <= threshold + s.Width / 2)
            .ToList();
        if (hits.Count == 0) return;
        _erasedThisDrag.AddRange(hits);
        // Hide erased strokes immediately; MainWindow commits on mouse-up.
        Strokes = Strokes.Except(hits).ToList();
        MarkInkDirty();
        InvalidateVisual();
    }
}
