using System.Windows;
using System.Windows.Media;
using AhsAnnotate.Models;

namespace AhsAnnotate.Controls;

/// <summary>
/// Transparent ink surface for screen-annotation mode: draws freehand
/// strokes (screen DIP coordinates) over whatever app is behind the
/// overlay window, plus a fading laser trail and the palm-duster
/// feedback circle. Input is handled by the host window.
/// </summary>
public sealed class ScreenInkCanvas : FrameworkElement
{
    public List<Stroke> Strokes { get; } = new();
    public Stroke? Current { get; set; }

    /// <summary>Laser trail points with birth time (ms tick count).</summary>
    public List<(Point P, long Born)> LaserTrail { get; } = new();

    public Point? DusterCentre { get; set; }
    public double DusterRadius { get; set; }

    private static readonly Dictionary<string, Brush> BrushCache = new();

    private static Brush BrushFor(string argb, double opacity)
    {
        string key = argb + "|" + opacity.ToString("0.00");
        if (BrushCache.TryGetValue(key, out var cached)) return cached;
        Color color;
        try { color = (Color)ColorConverter.ConvertFromString(argb); }
        catch { color = Colors.Red; }
        var brush = new SolidColorBrush(color) { Opacity = Math.Clamp(opacity, 0.05, 1) };
        brush.Freeze();
        if (BrushCache.Count > 64) BrushCache.Clear();
        BrushCache[key] = brush;
        return brush;
    }

    protected override void OnRender(DrawingContext dc)
    {
        // Near-invisible fill so the whole surface hit-tests for drawing
        // while staying truly transparent to the eye.
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
                         null, new Rect(0, 0, ActualWidth, ActualHeight));

        foreach (var stroke in Strokes) DrawStroke(dc, stroke);
        // Live stroke: same midpoint-curve smoothing as committed
        // ink, so it is final-quality while writing (sparse mouse
        // samples interpolated, corners preserved), not a polygon
        // that only smooths after lift.
        if (Current != null)
            DrawStroke(dc, Current,
                InkSmoothing.SmoothLive(Current.Points));

        // Laser: fading red glow dots, newest brightest.
        long now = Environment.TickCount64;
        foreach (var (p, born) in LaserTrail)
        {
            double age = (now - born) / 900.0;
            if (age >= 1) continue;
            double r = 7 * (1 - age) + 2;
            var glow = new SolidColorBrush(Color.FromArgb(
                (byte)(90 * (1 - age)), 0xDC, 0x26, 0x26));
            dc.DrawEllipse(glow, null, p, r * 1.9, r * 1.9);
            var core = new SolidColorBrush(Color.FromArgb(
                (byte)(255 * (1 - age)), 0xEF, 0x44, 0x44));
            dc.DrawEllipse(core, null, p, r, r);
        }

        if (DusterCentre is { } c && DusterRadius > 0)
        {
            var fill = new SolidColorBrush(Color.FromArgb(38, 0x94, 0xA3, 0xB8));
            var ring = new Pen(new SolidColorBrush(Color.FromArgb(170, 0xE2, 0xE8, 0xF0)), 1.6)
            {
                DashStyle = DashStyles.Dash,
            };
            dc.DrawEllipse(fill, ring, c, DusterRadius, DusterRadius);
        }
    }

    private static void DrawStroke(DrawingContext dc, Stroke stroke,
                                   List<InkPoint>? pointsOverride = null)
    {
        var pts = pointsOverride ?? stroke.Points;
        if (pts.Count == 0) return;
        var brush = BrushFor(stroke.Color, stroke.EffectiveOpacity);

        if (pts.Count == 1)
        {
            double r = Math.Max(1.2, stroke.Width * WidthScale(pts[0].P) / 2);
            dc.DrawEllipse(brush, null, new Point(pts[0].X, pts[0].Y), r, r);
            return;
        }

        // One filled vector ribbon, same as page ink: smooth edges,
        // no segment scalloping. Points are already input-filtered /
        // smoothed at commit — re-smoothing every stroke on every
        // repaint was pure lag, so draw them as stored.
        var outline = InkGeometry.RibbonOutline(pts, stroke.Width);
        if (outline.Count < 3) return;
        // Nonzero fill: EvenOdd holes at self-overlap showed dark
        // blotches where ink crossed itself.
        var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(outline[0].X, outline[0].Y), true, true);
            ctx.PolyLineTo(outline.Skip(1)
                .Select(o => new Point(o.X, o.Y)).ToList(), true, false);
        }
        geometry.Freeze();
        dc.DrawGeometry(brush, null, geometry);
    }

    private static double WidthScale(double pressure) =>
        0.45 + Math.Clamp(pressure, 0, 1) * 1.1;
}
