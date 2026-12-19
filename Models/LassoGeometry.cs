namespace AhsAnnotate.Models;

/// <summary>
/// Pure lasso-selection geometry (no WPF, headless-testable): a freeform
/// polygon drawn around annotations on the page. A stroke/shape is
/// selected when its ink outline lies inside the polygon — every
/// outline point inside (boundary counts as inside), so a stroke that
/// crosses the lasso edge is left out, exactly like circling whole
/// items on a smartboard. Shapes are tested by their outline segments
/// (ellipse/circle sampled), not just their two defining points, so a
/// big rectangle whose corners are circled but whose edge cuts outside
/// a concave lasso is not falsely taken.
/// </summary>
public static class LassoGeometry
{
    /// <summary>Point-in-polygon (even-odd ray cast). Points on an edge
    /// (within <paramref name="boundaryTolerancePt"/>) count as inside,
    /// so ink touching the lasso line is still selected.</summary>
    public static bool Contains(IReadOnlyList<InkPoint> polygon, double x, double y,
                                double boundaryTolerancePt = 0.75)
    {
        if (polygon.Count < 3) return false;

        // Boundary first: on (or almost on) any edge = inside.
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var seg = new ShapeGeometry.Seg(polygon[j].X, polygon[j].Y,
                                            polygon[i].X, polygon[i].Y);
            if (ShapeGeometry.DistanceToSegment(x, y, seg) <= boundaryTolerancePt)
                return true;
        }

        bool inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            double xi = polygon[i].X, yi = polygon[i].Y;
            double xj = polygon[j].X, yj = polygon[j].Y;
            // Edge straddles the horizontal ray at y?
            if ((yi > y) == (yj > y)) continue;
            double xCross = xi + (y - yi) / (yj - yi) * (xj - xi);
            if (x < xCross) inside = !inside;
        }
        return inside;
    }

    /// <summary>Absolute polygon area in square page points (shoelace).
    /// Near-zero area means the "lasso" was really a tap or a line.</summary>
    public static double Area(IReadOnlyList<InkPoint> polygon)
    {
        if (polygon.Count < 3) return 0;
        double sum = 0;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            sum += polygon[j].X * polygon[i].Y - polygon[i].X * polygon[j].Y;
        return Math.Abs(sum) / 2.0;
    }

    /// <summary>True when the stroke's whole outline is inside the
    /// lasso. Freehand/polyline/curve: every point. Shapes: every
    /// outline segment endpoint (sampled for ellipse/circle/arrow),
    /// which also covers the bounds corners of box shapes.</summary>
    public static bool IsStrokeInside(Stroke stroke, IReadOnlyList<InkPoint> polygon)
    {
        if (polygon.Count < 3 || stroke.Points.Count == 0) return false;
        if (stroke.Kind is ShapeKind.Freehand or ShapeKind.Polyline or ShapeKind.Curve)
            return stroke.Points.All(p => Contains(polygon, p.X, p.Y));

        foreach (var seg in ShapeGeometry.Segments(stroke))
        {
            if (!Contains(polygon, seg.X1, seg.Y1) ||
                !Contains(polygon, seg.X2, seg.Y2))
                return false;
        }
        return true;
    }

    /// <summary>Every stroke fully circled by the lasso, in page order.</summary>
    public static List<Stroke> SelectInside(IEnumerable<Stroke> strokes,
                                            IReadOnlyList<InkPoint> polygon) =>
        polygon.Count < 3
            ? new List<Stroke>()
            : strokes.Where(s => IsStrokeInside(s, polygon)).ToList();
}
