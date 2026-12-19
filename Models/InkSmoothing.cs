namespace AhsAnnotate.Models;

/// <summary>
/// Note 3-style pen smoothing (pure, no WPF): raw stylus/mouse samples are
/// turned into a smooth path with midpoint quadratic curves, pressure is
/// low-pass filtered so width never jitters, and near-duplicate samples
/// are dropped. The smoothed points are what gets stored, drawn and
/// exported, so screen ink and exported ink always match.
/// </summary>
public static class InkSmoothing
{
    /// <summary>
    /// Smooths a freehand stroke's points. Short strokes (dot, tap) pass
    /// through unchanged. The first and last points are preserved exactly
    /// so the ink starts/ends where the pen touched/lifted.
    /// </summary>
    public static List<InkPoint> Smooth(IReadOnlyList<InkPoint> raw)
    {
        if (raw.Count < 3)
            return raw.Select(p => p.Clone()).ToList();

        // 1) Drop samples closer than 0.4 pt to the previous kept sample
        //    (hand tremor / duplicate OS events), always keep the last.
        var pts = new List<InkPoint> { raw[0].Clone() };
        for (int i = 1; i < raw.Count - 1; i++)
        {
            var last = pts[^1];
            double dx = raw[i].X - last.X, dy = raw[i].Y - last.Y;
            if (dx * dx + dy * dy >= 0.0625)
                pts.Add(raw[i].Clone());
        }
        pts.Add(raw[^1].Clone());
        if (pts.Count < 3) return pts;

        // 2) Pressure low-pass: each sample blends with its neighbours so
        //    width changes gradually, like a real fountain pen.
        var pressures = new double[pts.Count];
        for (int i = 0; i < pts.Count; i++)
        {
            double prev = pts[Math.Max(0, i - 1)].P;
            double next = pts[Math.Min(pts.Count - 1, i + 1)].P;
            pressures[i] = 0.25 * prev + 0.5 * pts[i].P + 0.25 * next;
        }
        for (int i = 0; i < pts.Count; i++) pts[i].P = pressures[i];

        // 3) Midpoint quadratic smoothing: curve passes through segment
        //    midpoints with the raw samples as control points, sampled
        //    finely enough that exported polylines look like the screen.
        var result = new List<InkPoint> { pts[0].Clone() };
        for (int i = 1; i < pts.Count - 1; i++)
        {
            var p0 = i == 1 ? pts[0] : Midpoint(pts[i - 1], pts[i]);
            var p1 = pts[i];
            var p2 = Midpoint(pts[i], pts[i + 1]);
            double approxLen = Dist(p0, p1) + Dist(p1, p2);
            int steps = Math.Clamp((int)Math.Ceiling(approxLen / 1.2), 2, 48);
            for (int s = 1; s <= steps; s++)
            {
                double t = (double)s / steps;
                result.Add(Quadratic(p0, p1, p2, t));
            }
        }
        result.Add(pts[^1].Clone());
        return result;
    }

    /// <summary>Live input filter: blends each raw sample toward the
    /// previous kept point, stronger for small jittery moves, weaker
    /// (near-raw) for fast deliberate moves, so live ink is smooth
    /// with no perceptible lag. Pure and unit-testable.</summary>
    public static InkPoint FilterPoint(InkPoint last, InkPoint raw)
    {
        double dx = raw.X - last.X, dy = raw.Y - last.Y;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        // alpha: 0.45 for tiny jitter, rising to 0.92 for fast strokes.
        double alpha = Math.Clamp(0.45 + dist * 0.06, 0.45, 0.92);
        return new InkPoint(last.X + dx * alpha, last.Y + dy * alpha,
                            last.P + (raw.P - last.P) * 0.6);
    }

    private static InkPoint Midpoint(InkPoint a, InkPoint b) =>
        new((a.X + b.X) / 2, (a.Y + b.Y) / 2, (a.P + b.P) / 2);

    private static InkPoint Quadratic(InkPoint p0, InkPoint p1, InkPoint p2, double t)
    {
        double u = 1 - t;
        return new InkPoint(
            u * u * p0.X + 2 * u * t * p1.X + t * t * p2.X,
            u * u * p0.Y + 2 * u * t * p1.Y + t * t * p2.Y,
            u * u * p0.P + 2 * u * t * p1.P + t * t * p2.P);
    }

    private static double Dist(InkPoint a, InkPoint b) =>
        Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
