namespace AhsAnnotate.Models;

/// <summary>
/// Pure helpers for screen-annotation bubble mode (drawing over any app).
/// WPF-free so they can be unit-tested headlessly. Screen ink points are
/// stored in device-independent pixels relative to the overlay's top-left.
/// </summary>
public static class ScreenInkLogic
{
    /// <summary>Distance from a point to a line segment.</summary>
    public static double DistanceToSegment(
        double px, double py, double ax, double ay, double bx, double by)
    {
        double dx = bx - ax, dy = by - ay;
        double lenSq = dx * dx + dy * dy;
        double t = lenSq <= 0 ? 0
            : Math.Clamp(((px - ax) * dx + (py - ay) * dy) / lenSq, 0, 1);
        double cx = ax + t * dx, cy = ay + t * dy;
        return Math.Sqrt((px - cx) * (px - cx) + (py - cy) * (py - cy));
    }

    /// <summary>True when any part of the stroke passes within
    /// <paramref name="radius"/> of the eraser centre.</summary>
    public static bool StrokeHit(Stroke stroke, double cx, double cy, double radius)
    {
        var pts = stroke.Points;
        if (pts.Count == 0) return false;
        double reach = radius + stroke.Width / 2;
        if (pts.Count == 1)
            return DistanceToSegment(cx, cy, pts[0].X, pts[0].Y, pts[0].X, pts[0].Y) <= reach;
        for (int i = 1; i < pts.Count; i++)
            if (DistanceToSegment(cx, cy, pts[i - 1].X, pts[i - 1].Y,
                                  pts[i].X, pts[i].Y) <= reach)
                return true;
        return false;
    }

    /// <summary>Strokes touched by an eraser/duster circle, in order.</summary>
    public static List<Stroke> EraseHit(
        IReadOnlyList<Stroke> strokes, double cx, double cy, double radius) =>
        strokes.Where(s => StrokeHit(s, cx, cy, radius)).ToList();

    /// <summary>Default bubble spot: bottom-LEFT corner with a
    /// comfortable margin, raised enough to clear the Windows taskbar
    /// (teacher's preference — not left-middle). Draggable afterwards;
    /// the dragged spot is remembered for the session.</summary>
    public static (double X, double Y) BubbleDefaultPosition(
        double bubbleSize, double screenW, double screenH,
        double margin = 18, double bottomMargin = 64)
    {
        double x = margin;
        double y = screenH - bubbleSize - bottomMargin;
        return ChromeLogic.ClampPosition(x, y, bubbleSize, bubbleSize, screenW, screenH);
    }

    /// <summary>Clamps a bubble top-left so the whole bubble stays on the
    /// given monitor rectangle (DIP, may start at non-zero origin).</summary>
    public static (double X, double Y) ClampBubble(
        double x, double y, double bubbleSize,
        double monLeft, double monTop, double monW, double monH)
    {
        double maxX = monLeft + Math.Max(0, monW - bubbleSize);
        double maxY = monTop + Math.Max(0, monH - bubbleSize);
        return (Math.Clamp(x, monLeft, maxX), Math.Clamp(y, monTop, maxY));
    }

    /// <summary>Screenshot file name, sortable and collision-resistant.</summary>
    public static string ScreenshotFileName(DateTime now) =>
        "screen-annotate-" + now.ToString("yyyyMMdd-HHmmss") + ".png";
}
