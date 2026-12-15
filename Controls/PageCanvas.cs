using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AhsAnnotate.Models;
using AhsAnnotate.Services;

namespace AhsAnnotate.Controls;

/// <summary>
/// Displays one page plus its ink and owns the view transform (scale + pan).
///
/// CORE RULE: the transform changes ONLY through explicit user actions here
/// (pointer click zoom, drag pan, wheel, toolbar zoom) or an explicit
/// Fit Width / Fit Page request. Resizing the window, entering/leaving
/// fullscreen, switching tools and changing pages never refit the page, so a
/// portrait A4 page never shrinks compact on a landscape monitor.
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

    public double ViewScale { get; private set; } = ActualSizeScale;
    public Point ViewOffset { get; private set; } = new(0, 0);
    public int ZoomPercent => (int)Math.Round(ViewScale / ActualSizeScale * 100);

    public event EventHandler? ViewChanged;
    public event Action<Stroke>? StrokeCompleted;
    public event Action<List<Stroke>>? StrokesErased;
    public event Action<Point>? RadialMenuRequested;

    private Stroke? _liveStroke;
    private bool _panning;
    private bool _pointerDown;
    private bool _pointerMoved;
    private bool _altAtDown;
    private Point _downPos;
    private Point _downOffset;
    private bool _erasing;
    private readonly List<Stroke> _erasedThisDrag = new();

    public PageCanvas()
    {
        ClipToBounds = true;
        Focusable = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    public void SetPage(BitmapSource? image, Size pageSizePt, IReadOnlyList<Stroke> strokes)
    {
        PageImage = image;
        PageSizePt = pageSizePt;
        Strokes = strokes;
        _liveStroke = null;
        InvalidateVisual();
    }

    public void SetStrokes(IReadOnlyList<Stroke> strokes)
    {
        Strokes = strokes;
        InvalidateVisual();
    }

    public void RefreshInk() => InvalidateVisual();

    // ----- View transform (user-controlled only) -----

    public void FitWidth()
    {
        if (PageSizePt.Width <= 0 || ActualWidth <= 0) return;
        ViewScale = ClampScale((ActualWidth - 24) / PageSizePt.Width);
        double pageH = PageSizePt.Height * ViewScale;
        ViewOffset = new Point((ActualWidth - PageSizePt.Width * ViewScale) / 2,
                               pageH <= ActualHeight - 16 ? (ActualHeight - pageH) / 2 : 12);
        NotifyViewChanged();
    }

    public void FitPage()
    {
        if (PageSizePt.Width <= 0 || ActualWidth <= 0 || ActualHeight <= 0) return;
        ViewScale = ClampScale(Math.Min((ActualWidth - 24) / PageSizePt.Width,
                                        (ActualHeight - 24) / PageSizePt.Height));
        ViewOffset = new Point((ActualWidth - PageSizePt.Width * ViewScale) / 2,
                               (ActualHeight - PageSizePt.Height * ViewScale) / 2);
        NotifyViewChanged();
    }

    /// <summary>Zoom keeping the page point under <paramref name="screenPoint"/> fixed on screen.</summary>
    public void ZoomAt(Point screenPoint, double factor)
    {
        var pagePoint = ScreenToPage(screenPoint);
        ViewScale = ClampScale(ViewScale * factor);
        ViewOffset = new Point(screenPoint.X - pagePoint.X * ViewScale,
                               screenPoint.Y - pagePoint.Y * ViewScale);
        NotifyViewChanged();
    }

    public void ZoomCenter(double factor) =>
        ZoomAt(new Point(ActualWidth / 2, ActualHeight / 2), factor);

    /// <summary>Shifts the offset without touching scale (e.g. top-bar collapse compensation).</summary>
    public void ShiftOffset(double dx, double dy)
    {
        ViewOffset = new Point(ViewOffset.X + dx, ViewOffset.Y + dy);
        InvalidateVisual();
    }

    public Point ScreenToPage(Point screen) =>
        new((screen.X - ViewOffset.X) / ViewScale, (screen.Y - ViewOffset.Y) / ViewScale);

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
        if (PageSizePt.Width <= 0) return;

        var pageRect = new Rect(ViewOffset.X, ViewOffset.Y,
                                PageSizePt.Width * ViewScale, PageSizePt.Height * ViewScale);
        // Soft shadow + white page base.
        var shadow = new SolidColorBrush(Color.FromArgb(120, 0, 0, 0));
        dc.DrawRoundedRectangle(shadow, null,
            new Rect(pageRect.X + 3, pageRect.Y + 8, pageRect.Width, pageRect.Height), 3, 3);
        dc.DrawRectangle(Brushes.White, null, pageRect);
        if (PageImage != null)
            dc.DrawImage(PageImage, pageRect);

        dc.PushTransform(new TranslateTransform(ViewOffset.X, ViewOffset.Y));
        dc.PushTransform(new ScaleTransform(ViewScale, ViewScale));
        foreach (var stroke in Strokes)
            ExportService.DrawStrokeWpf(dc, stroke, 1.0);
        if (_liveStroke != null)
            ExportService.DrawStrokeWpf(dc, _liveStroke, 1.0);
        dc.Pop();
        dc.Pop();
    }

    // ----- Input -----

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

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var pos = e.GetPosition(this);
        CaptureMouse();
        _downPos = pos;
        _downOffset = ViewOffset;
        _pointerMoved = false;
        _altAtDown = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;

        switch (Tool)
        {
            case ToolKind.Pointer:
                _pointerDown = true;
                break;
            case ToolKind.Pen:
            case ToolKind.Highlighter:
                _liveStroke = NewStroke(pos, PressureOf(e));
                InvalidateVisual();
                break;
            case ToolKind.Eraser:
                _erasing = true;
                _erasedThisDrag.Clear();
                EraseAt(pos);
                break;
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pos = e.GetPosition(this);

        if (_panning || (_pointerDown && Tool == ToolKind.Pointer))
        {
            if ((pos - _downPos).Length > 5) _pointerMoved = true;
            if (_pointerMoved)
            {
                ViewOffset = new Point(_downOffset.X + pos.X - _downPos.X,
                                       _downOffset.Y + pos.Y - _downPos.Y);
                NotifyViewChanged();
            }
            return;
        }

        if (_liveStroke != null && e.LeftButton == MouseButtonState.Pressed)
        {
            var p = ScreenToPage(pos);
            var last = _liveStroke.Points[^1];
            if (Math.Abs(p.X - last.X) + Math.Abs(p.Y - last.Y) > 0.35)
            {
                _liveStroke.Points.Add(new InkPoint(p.X, p.Y, PressureOf(e)));
                InvalidateVisual();
            }
        }
        else if (_erasing && e.LeftButton == MouseButtonState.Pressed)
        {
            EraseAt(pos);
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        var pos = e.GetPosition(this);
        ReleaseMouseCapture();

        if (_pointerDown && Tool == ToolKind.Pointer && !_pointerMoved)
        {
            // Pointer click = zoom in anchored at the click; Alt+click = zoom out.
            ZoomAt(pos, _altAtDown ? 0.8 : 1.25);
        }
        _pointerDown = false;
        _panning = false;

        if (_liveStroke != null)
        {
            var stroke = _liveStroke;
            _liveStroke = null;
            if (stroke.Points.Count > 0)
                StrokeCompleted?.Invoke(stroke);
            InvalidateVisual();
        }

        if (_erasing)
        {
            _erasing = false;
            if (_erasedThisDrag.Count > 0)
                StrokesErased?.Invoke(new List<Stroke>(_erasedThisDrag));
            _erasedThisDrag.Clear();
        }
        e.Handled = true;
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        var pos = e.GetPosition(this);
        if (Tool == ToolKind.Pointer)
            ZoomAt(pos, 0.8); // right-click = zoom out, anchored
        else
            RadialMenuRequested?.Invoke(pos); // Air Command-style quick menu
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton == MouseButton.Middle)
        {
            _panning = true;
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
            _panning = false;
            ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var pos = e.GetPosition(this);
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            ZoomAt(pos, e.Delta > 0 ? 1.12 : 1 / 1.12);
        }
        else if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            ViewOffset = new Point(ViewOffset.X + e.Delta, ViewOffset.Y);
            NotifyViewChanged();
        }
        else
        {
            ViewOffset = new Point(ViewOffset.X, ViewOffset.Y + e.Delta);
            NotifyViewChanged();
        }
        e.Handled = true;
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
            .Where(s => !_erasedThisDrag.Contains(s) && StrokeHit(s, p, threshold + s.Width / 2))
            .ToList();
        if (hits.Count == 0) return;
        _erasedThisDrag.AddRange(hits);
        // Hide erased strokes immediately; MainWindow commits on mouse-up.
        Strokes = Strokes.Except(hits).ToList();
        InvalidateVisual();
    }

    private static bool StrokeHit(Stroke stroke, Point p, double threshold)
    {
        if (stroke.Points.Count == 1)
            return Distance(p, stroke.Points[0]) <= threshold;
        for (int i = 1; i < stroke.Points.Count; i++)
        {
            if (DistanceToSegment(p, stroke.Points[i - 1], stroke.Points[i]) <= threshold)
                return true;
        }
        return false;
    }

    private static double Distance(Point p, InkPoint q) =>
        Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y));

    private static double DistanceToSegment(Point p, InkPoint a, InkPoint b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double lenSq = dx * dx + dy * dy;
        double t = lenSq == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0, 1);
        double cx = a.X + t * dx, cy = a.Y + t * dy;
        return Math.Sqrt((p.X - cx) * (p.X - cx) + (p.Y - cy) * (p.Y - cy));
    }
}
