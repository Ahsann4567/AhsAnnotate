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
                                   List<InkPoint> After, double WidthAfter);

/// <summary>
/// Displays one page plus its ink and owns the view transform (scale + pan).
///
/// CORE RULE: the transform changes ONLY through explicit user actions here
/// (pointer click zoom, drag pan, wheel, toolbar zoom) or an explicit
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
public sealed class PageCanvas : FrameworkElement
{
    private const double MinScale = 0.15;   // DIP per PDF point
    private const double MaxScale = 9.0;
    private const double ActualSizeScale = 96.0 / 72.0; // 100% = true PDF size

    public BitmapSource? PageImage { get; private set; }
    public Size PageSizePt { get; private set; }
    public IReadOnlyList<Stroke> Strokes { get; private set; } = Array.Empty<Stroke>();

    public ToolKind Tool { get; set; } = ToolKind.Pointer;
    public string CurrentColor { get; set; } = "#FFDC2626";
    public double CurrentThickness { get; set; } = 3;
    public PenType CurrentPenType { get; set; } = PenType.Fountain;
    public ShapeKind CurrentShape { get; set; } = ShapeKind.Line;
    public MoveLock LockMode { get; set; } = MoveLock.Free;

    public double ViewScale { get; private set; } = ActualSizeScale;
    public Point ViewOffset { get; private set; } = new(0, 0);
    public int ZoomPercent => (int)Math.Round(ViewScale / ActualSizeScale * 100);

    public event EventHandler? ViewChanged;
    public event Action<Stroke>? StrokeCompleted;
    public event Action<List<Stroke>>? StrokesErased;
    public event Action<Point>? RadialMenuRequested;
    /// <summary>Wheel asked for previous (-1) / next (+1) slide.</summary>
    public event Action<int>? PageChangeRequested;
    public event Action<List<TransformItem>>? SelectionTransformed;

    private enum DragMode
    {
        None, PointerPan, MiddlePan, Draw, Erase, Shape,
        SelectRect, SelectMove, SelectScale, RulerMove, RulerRotate, ProtractorMove, Laser
    }

    private DragMode _drag = DragMode.None;
    private Stroke? _liveStroke;
    private bool _pointerMoved;
    private bool _altAtDown;
    private Point _downPos;
    private Point _downOffset;
    private readonly List<Stroke> _erasedThisDrag = new();

    // Selection
    private readonly List<Stroke> _selected = new();
    private Point _selectRectStart;       // page coords
    private Point _selectRectCurrent;     // page coords
    private Point _lastPagePos;
    private List<TransformItem>? _transformBefore;
    private Point _scaleAnchor;           // page coords (selection top-left)
    private double _scaleStartDist;

    public IReadOnlyList<Stroke> SelectedStrokes => _selected;
    public bool HasSelection => _selected.Count > 0;

    public void ClearSelection()
    {
        _selected.Clear();
        InvalidateVisual();
    }

    // Ruler / protractor overlays (screen space, never exported)
    private bool _rulerVisible;
    private Point _rulerCenter = new(420, 320);
    private double _rulerAngleDeg;
    private const double RulerLength = 460;
    private const double RulerWidth = 56;
    private Point _rulerGrabOffset;
    private bool _snapToRuler;
    private double _snapEdgeY; // local ruler coords: -RulerWidth/2 or +RulerWidth/2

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
    private Vector _touchVelocity; // DIP per second
    private DateTime _touchLastAt;
    private bool _stylusDown;
    private readonly DispatcherTimer _inertiaTimer;
    private Vector _inertiaVelocity;

    private DateTime _lastWheelPageChange = DateTime.MinValue;

    public PageCanvas()
    {
        ClipToBounds = true;
        Focusable = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);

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
        _selected.Clear();
        PageSwapPending = false;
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
        _selected.RemoveAll(s => !strokes.Contains(s));
        InvalidateVisual();
    }

    public void RefreshInk() => InvalidateVisual();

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

    private void SetPanFromDrag(Point pos)
    {
        double dx = pos.X - _downPos.X;
        double dy = pos.Y - _downPos.Y;
        if (LockMode == MoveLock.Locked) return;
        if (LockMode == MoveLock.VerticalOnly) dx = 0;
        ViewOffset = ClampedOffset(new Point(_downOffset.X + dx, _downOffset.Y + dy));
        NotifyViewChanged();
    }

    /// <summary>
    /// After a wheel-driven slide change: next slide starts at its top,
    /// previous slide at its bottom (reading flow). Zoom/X untouched.
    /// </summary>
    public void SetPageEntryOffset(int direction)
    {
        // Flush: next slide at its exact top, previous at its exact
        // bottom; a short page stays centred. Zero blank either way.
        double y = ViewGeometry.PageEntryOffsetY(
            ActualHeight, PageSizePt.Height, ViewScale, direction);
        ViewOffset = ClampedOffset(new Point(ViewOffset.X, y));
        NotifyViewChanged();
    }

    public Point ScreenToPage(Point screen) =>
        new((screen.X - ViewOffset.X) / ViewScale, (screen.Y - ViewOffset.Y) / ViewScale);

    private Point PageToScreen(double x, double y) =>
        new(ViewOffset.X + x * ViewScale, ViewOffset.Y + y * ViewScale);

    private static double ClampScale(double scale) => Math.Clamp(scale, MinScale, MaxScale);

    private void NotifyViewChanged()
    {
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    // ----- Rendering -----

    protected override void OnRender(DrawingContext dc)
    {
        // Transparent hit-test surface over the whole stage.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (PageSizePt.Width <= 0) { DrawOverlays(dc); return; }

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
            // No bitmap yet (first open / failed render): dark placeholder
            // matching the stage theme — never a white screen.
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(11, 18, 32)),
                new Pen(new SolidColorBrush(Color.FromRgb(30, 41, 59)), 1), pageRect);
        }

        dc.PushTransform(new TranslateTransform(ViewOffset.X, ViewOffset.Y));
        dc.PushTransform(new ScaleTransform(ViewScale, ViewScale));
        foreach (var stroke in Strokes)
            ExportService.DrawStrokeWpf(dc, stroke, 1.0);
        if (_liveStroke != null)
            ExportService.DrawStrokeWpf(dc, _liveStroke, 1.0);
        dc.Pop();
        dc.Pop();

        DrawSelection(dc);
        DrawOverlays(dc);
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
            // Corner scale handle (bottom-right).
            dc.DrawRectangle(Brushes.White, new Pen(accent, 1.6),
                             new Rect(rect.Right - 6, rect.Bottom - 6, 12, 12));
        }
    }

    private void DrawOverlays(DrawingContext dc)
    {
        if (_protractorVisible) DrawProtractor(dc);
        if (_rulerVisible) DrawRuler(dc);
        DrawLaser(dc);
    }

    private void DrawRuler(DrawingContext dc)
    {
        dc.PushTransform(new TranslateTransform(_rulerCenter.X, _rulerCenter.Y));
        dc.PushTransform(new RotateTransform(_rulerAngleDeg));

        var body = new SolidColorBrush(Color.FromArgb(150, 245, 197, 66));
        var edge = new Pen(new SolidColorBrush(Color.FromArgb(220, 180, 130, 20)), 1.4);
        dc.DrawRoundedRectangle(body, edge,
            new Rect(-RulerLength / 2, -RulerWidth / 2, RulerLength, RulerWidth), 5, 5);

        var tickPen = new Pen(new SolidColorBrush(Color.FromArgb(230, 90, 60, 0)), 1);
        var textBrush = new SolidColorBrush(Color.FromArgb(230, 90, 60, 0));
        // Centimetre ticks along the top edge (37.795 DIP per cm at 96 DPI).
        for (double cm = 0; cm * 37.795 <= RulerLength - 8; cm += 0.5)
        {
            double x = -RulerLength / 2 + 4 + cm * 37.795;
            bool whole = Math.Abs(cm - Math.Round(cm)) < 0.01;
            dc.DrawLine(tickPen, new Point(x, -RulerWidth / 2),
                        new Point(x, -RulerWidth / 2 + (whole ? 13 : 8)));
            if (whole && cm > 0)
                DrawSmallText(dc, ((int)cm).ToString(), new Point(x - 4, -RulerWidth / 2 + 14), textBrush, 9);
        }
        // Inch ticks along the bottom edge (96 DIP per inch).
        for (double inch = 0; inch * 96 <= RulerLength - 8; inch += 0.25)
        {
            double x = -RulerLength / 2 + 4 + inch * 96;
            bool whole = Math.Abs(inch - Math.Round(inch)) < 0.01;
            dc.DrawLine(tickPen, new Point(x, RulerWidth / 2),
                        new Point(x, RulerWidth / 2 - (whole ? 13 : 8)));
            if (whole && inch > 0)
                DrawSmallText(dc, ((int)inch).ToString(), new Point(x - 4, RulerWidth / 2 - 24), textBrush, 9);
        }
        DrawSmallText(dc, "cm", new Point(-RulerLength / 2 + 6, -9), textBrush, 10);
        DrawSmallText(dc, $"{_rulerAngleDeg:0}°", new Point(RulerLength / 2 - 40, -9), textBrush, 11);

        // Rotate handle at the right end.
        dc.DrawEllipse(Brushes.White, edge, new Point(RulerLength / 2 + 18, 0), 11, 11);
        DrawSmallText(dc, "⟳", new Point(RulerLength / 2 + 12, -8), textBrush, 13);

        dc.Pop();
        dc.Pop();
    }

    private void DrawProtractor(DrawingContext dc)
    {
        var body = new SolidColorBrush(Color.FromArgb(120, 125, 211, 252));
        var edge = new Pen(new SolidColorBrush(Color.FromArgb(220, 2, 132, 199)), 1.4);
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(_protractorCenter.X - ProtractorRadius, _protractorCenter.Y), true, true);
            ctx.ArcTo(new Point(_protractorCenter.X + ProtractorRadius, _protractorCenter.Y),
                      new Size(ProtractorRadius, ProtractorRadius), 0, false,
                      SweepDirection.Clockwise, true, false);
        }
        geo.Freeze();
        dc.DrawGeometry(body, edge, geo);

        var tickPen = new Pen(new SolidColorBrush(Color.FromArgb(230, 7, 89, 133)), 1);
        var textBrush = new SolidColorBrush(Color.FromArgb(230, 7, 89, 133));
        for (int deg = 0; deg <= 180; deg += 10)
        {
            double rad = deg * Math.PI / 180;
            var outer = new Point(_protractorCenter.X - Math.Cos(rad) * ProtractorRadius,
                                  _protractorCenter.Y - Math.Sin(rad) * ProtractorRadius);
            var inner = new Point(_protractorCenter.X - Math.Cos(rad) * (ProtractorRadius - 12),
                                  _protractorCenter.Y - Math.Sin(rad) * (ProtractorRadius - 12));
            dc.DrawLine(tickPen, inner, outer);
            if (deg % 30 == 0)
            {
                var label = new Point(_protractorCenter.X - Math.Cos(rad) * (ProtractorRadius - 30) - 8,
                                      _protractorCenter.Y - Math.Sin(rad) * (ProtractorRadius - 30) - 7);
                DrawSmallText(dc, deg.ToString(), label, textBrush, 10);
            }
        }
        // Centre hub = drag handle.
        dc.DrawEllipse(Brushes.White, edge, _protractorCenter, 9, 9);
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

    /// <summary>If the point starts near a ruler long edge, return that edge's local Y for snapping.</summary>
    private bool TryRulerSnap(Point screen, out double edgeY)
    {
        edgeY = 0;
        if (!_rulerVisible) return false;
        var l = RulerLocal(screen);
        if (Math.Abs(l.X) > RulerLength / 2 + 6) return false;
        foreach (double edge in new[] { -RulerWidth / 2, RulerWidth / 2 })
        {
            if (Math.Abs(l.Y - edge) <= 16)
            {
                edgeY = edge;
                return true;
            }
        }
        return false;
    }

    private Point SnapScreenToRulerEdge(Point screen)
    {
        var l = RulerLocal(screen);
        l.X = Math.Clamp(l.X, -RulerLength / 2 - 40, RulerLength / 2 + 40);
        return RulerToScreen(new Point(l.X, _snapEdgeY));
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
        base.OnStylusDown(e); // promotes to mouse: stylus draws with pen tool
    }

    protected override void OnStylusUp(StylusEventArgs e)
    {
        _stylusDown = false;
        base.OnStylusUp(e);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var pos = e.GetPosition(this);
        _inertiaTimer.Stop();
        CaptureMouse();
        _downPos = pos;
        _downOffset = ViewOffset;
        _pointerMoved = false;
        _altAtDown = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        _snapToRuler = false;

        // Slide bitmap still loading: previous page is on screen, so ink
        // tools pause briefly (pan/zoom still work) — no wrong-page ink.
        if (PageSwapPending && Tool is ToolKind.Pen or ToolKind.Highlighter
                or ToolKind.Shapes or ToolKind.Eraser or ToolKind.Select)
        {
            _drag = DragMode.None;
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
            switch (Tool)
            {
                case ToolKind.Pointer:
                    _drag = DragMode.PointerPan;
                    break;
                case ToolKind.Pen:
                case ToolKind.Highlighter:
                    _snapToRuler = Tool == ToolKind.Pen && TryRulerSnap(pos, out _snapEdgeY);
                    _liveStroke = NewStroke(_snapToRuler ? SnapScreenToRulerEdge(pos) : pos, PressureOf(e));
                    _drag = DragMode.Draw;
                    InvalidateVisual();
                    break;
                case ToolKind.Shapes:
                {
                    var p = ScreenToPage(pos);
                    _liveStroke = new Stroke
                    {
                        Kind = CurrentShape,
                        Color = CurrentColor,
                        Width = CurrentThickness,
                        Opacity = 1,
                        PressureSensitive = false,
                        Points = { new InkPoint(p.X, p.Y), new InkPoint(p.X, p.Y) }
                    };
                    _drag = DragMode.Shape;
                    InvalidateVisual();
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
                case ToolKind.Laser:
                    _drag = DragMode.Laser;
                    AddLaserPoint(pos);
                    break;
            }
        }
        e.Handled = true;
    }

    private void BeginSelect(Point pos)
    {
        var page = ScreenToPage(pos);
        _lastPagePos = page;

        if (SelectionBoundsPage() is { } b)
        {
            var handle = PageToScreen(b.MaxX, b.MaxY);
            if (Math.Abs(pos.X - handle.X) <= 12 && Math.Abs(pos.Y - handle.Y) <= 12)
            {
                _drag = DragMode.SelectScale;
                _scaleAnchor = new Point(b.MinX, b.MinY);
                _scaleStartDist = Math.Max(1, (page - _scaleAnchor).Length);
                _transformBefore = SnapshotSelection();
                return;
            }
            if (page.X >= b.MinX && page.X <= b.MaxX && page.Y >= b.MinY && page.Y <= b.MaxY)
            {
                _drag = DragMode.SelectMove;
                _transformBefore = SnapshotSelection();
                return;
            }
        }
        _drag = DragMode.SelectRect;
        _selectRectStart = page;
        _selectRectCurrent = page;
    }

    private List<TransformItem> SnapshotSelection() =>
        _selected.Select(s => new TransformItem(s, ShapeGeometry.SnapshotPoints(s), s.Width,
                                                ShapeGeometry.SnapshotPoints(s), s.Width)).ToList();

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pos = e.GetPosition(this);

        switch (_drag)
        {
            case DragMode.PointerPan:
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
            case DragMode.SelectMove:
            {
                var page = ScreenToPage(pos);
                double dx = page.X - _lastPagePos.X, dy = page.Y - _lastPagePos.Y;
                _lastPagePos = page;
                foreach (var s in _selected) ShapeGeometry.Translate(s, dx, dy);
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
                InvalidateVisual();
                return;
            }
            case DragMode.Shape:
                if (_liveStroke != null && e.LeftButton == MouseButtonState.Pressed)
                {
                    var p = ScreenToPage(pos);
                    var end = new InkPoint(p.X, p.Y);
                    if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                        end = ShapeGeometry.Constrain(_liveStroke.Kind, _liveStroke.Points[0], end);
                    _liveStroke.Points[1] = end;
                    InvalidateVisual();
                }
                return;
            case DragMode.Draw:
                if (_liveStroke != null && e.LeftButton == MouseButtonState.Pressed)
                {
                    var effective = _snapToRuler ? SnapScreenToRulerEdge(pos) : pos;
                    var p = ScreenToPage(effective);
                    var last = _liveStroke.Points[^1];
                    if (Math.Abs(p.X - last.X) + Math.Abs(p.Y - last.Y) > 0.35)
                    {
                        _liveStroke.Points.Add(new InkPoint(p.X, p.Y, PressureOf(e)));
                        InvalidateVisual();
                    }
                }
                return;
            case DragMode.Erase:
                if (e.LeftButton == MouseButtonState.Pressed) EraseAt(pos);
                return;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        var pos = e.GetPosition(this);
        ReleaseMouseCapture();

        switch (_drag)
        {
            case DragMode.PointerPan:
                if (!_pointerMoved && Tool == ToolKind.Pointer)
                    ZoomAt(pos, _altAtDown ? 0.8 : 1.25); // click zoom (lock-aware)
                break;
            case DragMode.Draw:
            case DragMode.Shape:
                if (_liveStroke != null)
                {
                    var stroke = _liveStroke;
                    _liveStroke = null;
                    bool bigEnough = stroke.Kind == ShapeKind.Freehand
                        ? stroke.Points.Count > 0
                        : ShapeGeometry.Bounds(stroke) is var b &&
                          (b.MaxX - b.MinX > 2 || b.MaxY - b.MinY > 2);
                    if (bigEnough) StrokeCompleted?.Invoke(stroke);
                    InvalidateVisual();
                }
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
                InvalidateVisual();
                break;
            }
            case DragMode.SelectMove:
            case DragMode.SelectScale:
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
        if (Tool == ToolKind.Pointer)
            ZoomAt(pos, 0.8); // right-click = zoom out, anchored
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

        if (_rulerVisible && !ctrl && (InsideRulerBody(pos) || NearRulerRotateHandle(pos)))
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

    // ----- Touch: one finger pans (never draws), with inertia -----

    protected override void OnTouchDown(TouchEventArgs e)
    {
        if (_stylusDown) { base.OnTouchDown(e); return; } // stylus draws via mouse promotion
        _inertiaTimer.Stop();
        _touchId = e.TouchDevice.Id;
        _touchLast = e.GetTouchPoint(this).Position;
        _touchLastAt = DateTime.UtcNow;
        _touchVelocity = new Vector(0, 0);
        e.TouchDevice.Capture(this);
        e.Handled = true; // prevents promotion to mouse (no accidental strokes)
    }

    protected override void OnTouchMove(TouchEventArgs e)
    {
        if (_touchId == null || e.TouchDevice.Id != _touchId) { base.OnTouchMove(e); return; }
        var pos = e.GetTouchPoint(this).Position;
        var now = DateTime.UtcNow;
        double dt = Math.Max(0.001, (now - _touchLastAt).TotalSeconds);
        var delta = pos - _touchLast;
        _touchVelocity = _touchVelocity * 0.6 + (delta / dt) * 0.4;
        _touchLast = pos;
        _touchLastAt = now;
        ApplyPanDelta(delta.X, delta.Y); // lock-aware: vertical-only in fullscreen
        e.Handled = true;
    }

    protected override void OnTouchUp(TouchEventArgs e)
    {
        if (_touchId == null || e.TouchDevice.Id != _touchId) { base.OnTouchUp(e); return; }
        _touchId = null;
        e.TouchDevice.Capture(null);
        if (_touchVelocity.Length > 60 && LockMode != MoveLock.Locked)
        {
            _inertiaVelocity = _touchVelocity;
            _inertiaTimer.Start();
        }
        e.Handled = true;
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
                Color = "#FFFACC15",
                Width = 14,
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
        InvalidateVisual();
    }
}
