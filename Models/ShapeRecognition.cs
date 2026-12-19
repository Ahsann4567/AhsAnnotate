namespace AhsAnnotate.Models;

/// <summary>
/// Note-style intelligent identification (pure, headless-testable):
/// a rough freehand stroke is recognised as a perfect circle, ellipse,
/// rectangle, square, triangle, line or arrow, or left alone (null)
/// when it does not clearly match — wavy lines, scribbles and small
/// marks stay freehand ink. The result uses the existing shape
/// representation: two defining points (opposite box corners, line/
/// arrow endpoints, or centre + radius point for a circle).
///
/// Method: closed strokes (ends meet) are scored against ellipse,
/// rectangle and triangle templates by mean distance from the ink to
/// the template outline, normalised by the bounding-box diagonal; the
/// clearly-best template wins. Open strokes are tested for a straight
/// line (small deviation from the chord) and for a one-stroke arrow
/// (straight shaft to a tip, then the head barbs drawn back).
/// </summary>
public static class ShapeRecognition
{
    public readonly record struct Recognized(ShapeKind Kind, InkPoint A, InkPoint B);

    /// <summary>Below this bounding-box diagonal (page points) a stroke
    /// is a mark/letter, never snapped.</summary>
    public const double MinDiagonalPt = 18;

    public static Recognized? Recognize(IReadOnlyList<InkPoint> raw)
    {
        if (raw.Count < 4) return null;
        var pts = Dedupe(raw);
        if (pts.Count < 4) return null;

        double minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X);
        double minY = pts.Min(p => p.Y), maxY = pts.Max(p => p.Y);
        double w = maxX - minX, h = maxY - minY;
        double diag = Math.Sqrt(w * w + h * h);
        if (diag < MinDiagonalPt) return null;

        double path = PathLength(pts);
        double endGap = Dist(pts[0], pts[^1]);
        bool closed = endGap <= Math.Max(10, 0.28 * diag) && path > 1.6 * diag;

        if (!closed)
            return RecognizeOpen(pts, diag, path);
        return RecognizeClosed(pts, minX, minY, maxX, maxY, w, h, diag);
    }

    // ----- Open strokes: line / arrow -----

    private static Recognized? RecognizeOpen(List<InkPoint> pts, double diag, double path)
    {
        var a = pts[0];
        var b = pts[^1];
        double chord = Dist(a, b);

        // Arrow first: its whole path is not straight, so the line
        // test below would (correctly) reject it anyway.
        if (TryArrow(pts, path) is { } arrow) return arrow;

        if (chord < MinDiagonalPt) return null;
        double maxDev = pts.Max(p => ShapeGeometry.DistanceToSegment(
            p.X, p.Y, new ShapeGeometry.Seg(a.X, a.Y, b.X, b.Y)));
        // Straight enough: wobble small vs length, no big detour.
        if (maxDev <= Math.Max(3.5, 0.055 * chord) && path <= 1.18 * chord)
            return new Recognized(ShapeKind.Line, a.Clone(), b.Clone());
        return null;
    }

    /// <summary>
    /// One-stroke arrow: tail -> tip along a fairly straight shaft,
    /// then back along one barb, to the tip again, out the other barb
    /// (the way a teacher draws it without lifting the pen). The tip
    /// is the point farthest from the tail; the head is the part of
    /// the path after it.
    /// </summary>
    private static Recognized? TryArrow(List<InkPoint> pts, double path)
    {
        var tail = pts[0];
        int tipIndex = 0;
        double tipDist = 0;
        for (int i = 0; i < pts.Count; i++)
        {
            double d = Dist(tail, pts[i]);
            if (d > tipDist) { tipDist = d; tipIndex = i; }
        }
        if (tipDist < MinDiagonalPt) return null;
        // Tip must not be (near) the end: a head must follow it.
        if (tipIndex >= pts.Count - 2) return null;
        var tip = pts[tipIndex];

        double shaftPath = PathLength(pts.Take(tipIndex + 1).ToList());
        double headPath = path - shaftPath;
        // Head barbs together are a noticeable but minority part.
        if (headPath < 0.18 * tipDist || headPath > 1.5 * tipDist) return null;
        // Shaft fairly straight.
        double shaftDev = pts.Take(tipIndex + 1).Max(p =>
            ShapeGeometry.DistanceToSegment(p.X, p.Y,
                new ShapeGeometry.Seg(tail.X, tail.Y, tip.X, tip.Y)));
        if (shaftDev > Math.Max(4, 0.07 * tipDist)) return null;
        // The head comes back toward the tail (barb ends sit behind
        // the tip) and revisits near the tip between the two barbs.
        var head = pts.Skip(tipIndex + 1).ToList();
        double barbReach = head.Max(p => Dist(tip, p));
        if (barbReach < 0.10 * tipDist || barbReach > 0.55 * tipDist) return null;
        bool revisitsTip = head.Take(head.Count - 1)
            .Any(p => Dist(tip, p) <= Math.Max(6, 0.12 * tipDist));
        if (!revisitsTip) return null;
        // Barb ends are behind the tip along the shaft direction.
        double ux = (tip.X - tail.X) / tipDist, uy = (tip.Y - tail.Y) / tipDist;
        double endAlong = (pts[^1].X - tip.X) * ux + (pts[^1].Y - tip.Y) * uy;
        if (endAlong > -0.04 * tipDist) return null;

        return new Recognized(ShapeKind.Arrow, tail.Clone(), tip.Clone());
    }

    // ----- Closed strokes: ellipse/circle, rectangle/square, triangle -----

    private static Recognized? RecognizeClosed(List<InkPoint> pts,
        double minX, double minY, double maxX, double maxY,
        double w, double h, double diag)
    {
        if (w < 8 || h < 8) return null;
        double cx = (minX + maxX) / 2, cy = (minY + maxY) / 2;
        double rx = w / 2, ry = h / 2;

        // Template scores: mean ink-to-outline distance / diag.
        double ellipseScore = pts.Average(p =>
        {
            double nx = (p.X - cx) / rx, ny = (p.Y - cy) / ry;
            double r = Math.Sqrt(nx * nx + ny * ny);
            // Radial error converted to points (approx: scale by the
            // smaller radius, conservative for flat ellipses).
            return Math.Abs(r - 1) * Math.Min(rx, ry);
        }) / diag;

        double rectScore = pts.Average(p => Math.Min(
            Math.Min(Math.Abs(p.X - minX), Math.Abs(p.X - maxX)),
            Math.Min(Math.Abs(p.Y - minY), Math.Abs(p.Y - maxY)))) / diag;

        // Apex-up triangle (the existing Triangle shape): apex at the
        // topmost ink, base along the bottom of the box.
        var apex = pts.MinBy(p => p.Y)!;
        var triSegs = new[]
        {
            new ShapeGeometry.Seg(apex.X, minY, maxX, maxY),
            new ShapeGeometry.Seg(maxX, maxY, minX, maxY),
            new ShapeGeometry.Seg(minX, maxY, apex.X, minY),
        };
        double triScore = pts.Average(p => triSegs.Min(
            s => ShapeGeometry.DistanceToSegment(p.X, p.Y, s))) / diag;

        var scores = new[]
        {
            (Name: "ellipse", Score: ellipseScore),
            (Name: "rect", Score: rectScore),
            (Name: "triangle", Score: triScore),
        }.OrderBy(s => s.Score).ToArray();

        // Must fit well in absolute terms and clearly beat the runner-up,
        // otherwise it is a blob/scribble and stays freehand.
        if (scores[0].Score > 0.055) return null;
        if (scores[0].Score > 0.78 * scores[1].Score) return null;

        double aspect = w / h;
        switch (scores[0].Name)
        {
            case "ellipse":
                if (aspect is >= 0.80 and <= 1.25)
                {
                    double r = (rx + ry) / 2;
                    return new Recognized(ShapeKind.Circle,
                        new InkPoint(cx, cy), new InkPoint(cx + r, cy));
                }
                return new Recognized(ShapeKind.Ellipse,
                    new InkPoint(minX, minY), new InkPoint(maxX, maxY));
            case "rect":
                if (aspect is >= 0.84 and <= 1.19)
                {
                    double side = Math.Max(w, h);
                    return new Recognized(ShapeKind.Square,
                        new InkPoint(cx - side / 2, cy - side / 2),
                        new InkPoint(cx + side / 2, cy + side / 2));
                }
                return new Recognized(ShapeKind.Rectangle,
                    new InkPoint(minX, minY), new InkPoint(maxX, maxY));
            default:
                return new Recognized(ShapeKind.Triangle,
                    new InkPoint(minX, minY), new InkPoint(maxX, maxY));
        }
    }

    // ----- Polyline simplification (Ramer-Douglas-Peucker) -----

    /// <summary>Simplifies a dragged polyline to its corner vertices:
    /// points within <paramref name="epsilonPt"/> of the straight line
    /// between kept neighbours are dropped. Endpoints always kept.</summary>
    public static List<InkPoint> Simplify(IReadOnlyList<InkPoint> raw, double epsilonPt)
    {
        var pts = Dedupe(raw);
        if (pts.Count <= 2) return pts;
        var keep = new bool[pts.Count];
        keep[0] = keep[^1] = true;
        SimplifyRange(pts, 0, pts.Count - 1, Math.Max(0.1, epsilonPt), keep);
        return pts.Where((_, i) => keep[i]).Select(p => p.Clone()).ToList();
    }

    private static void SimplifyRange(List<InkPoint> pts, int first, int last,
                                      double epsilon, bool[] keep)
    {
        if (last <= first + 1) return;
        var seg = new ShapeGeometry.Seg(pts[first].X, pts[first].Y,
                                        pts[last].X, pts[last].Y);
        int farthest = -1;
        double maxDist = epsilon;
        for (int i = first + 1; i < last; i++)
        {
            double d = ShapeGeometry.DistanceToSegment(pts[i].X, pts[i].Y, seg);
            if (d > maxDist) { maxDist = d; farthest = i; }
        }
        if (farthest < 0) return;
        keep[farthest] = true;
        SimplifyRange(pts, first, farthest, epsilon, keep);
        SimplifyRange(pts, farthest, last, epsilon, keep);
    }

    private static List<InkPoint> Dedupe(IReadOnlyList<InkPoint> raw)
    {
        var pts = new List<InkPoint>();
        foreach (var p in raw)
            if (pts.Count == 0 || Dist(pts[^1], p) > 0.4)
                pts.Add(p);
        if (raw.Count > 0 && (pts.Count == 0 || Dist(pts[^1], raw[^1]) > 0))
            pts.Add(raw[^1]);
        return pts;
    }

    private static double Dist(InkPoint a, InkPoint b) =>
        Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static double PathLength(List<InkPoint> pts)
    {
        double sum = 0;
        for (int i = 1; i < pts.Count; i++) sum += Dist(pts[i - 1], pts[i]);
        return sum;
    }
}
