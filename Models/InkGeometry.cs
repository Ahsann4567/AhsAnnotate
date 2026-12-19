namespace AhsAnnotate.Models;

/// <summary>
/// Vector ink outline (pure, no WPF): a pressure stroke becomes ONE
/// filled ribbon polygon — left edge forward, round end cap, right edge
/// back, round start cap — instead of many separate line segments.
/// Segment-by-segment drawing scallops the edges wherever the width
/// changes; a single filled geometry anti-aliases as one smooth shape
/// at any zoom/DPI, so the ink is true vector, never raster.
/// </summary>
public static class InkGeometry
{
    /// <summary>Width multiplier for a pressure sample (0..1).</summary>
    public static double WidthScale(double pressure) =>
        0.6 + 0.8 * Math.Clamp(pressure, 0, 1);

    /// <summary>
    /// Closed outline points for a smoothed stroke. Widths are smoothed
    /// again here (moving average) so the ribbon edge never steps.
    /// Returns empty for fewer than 2 points.
    /// </summary>
    public static List<(double X, double Y)> RibbonOutline(
        IReadOnlyList<InkPoint> pts, double baseWidth)
    {
        var outline = new List<(double, double)>();
        if (pts.Count < 2) return outline;

        int n = pts.Count;
        var half = new double[n];
        for (int i = 0; i < n; i++)
            half[i] = Math.Max(0.18, baseWidth * WidthScale(pts[i].P) / 2);
        // Two smoothing passes over half-widths: gradual taper only.
        for (int pass = 0; pass < 2; pass++)
        {
            var src = (double[])half.Clone();
            for (int i = 0; i < n; i++)
            {
                double a = src[Math.Max(0, i - 1)];
                double b = src[Math.Min(n - 1, i + 1)];
                half[i] = 0.25 * a + 0.5 * src[i] + 0.25 * b;
            }
        }

        var left = new (double X, double Y)[n];
        var right = new (double X, double Y)[n];
        for (int i = 0; i < n; i++)
        {
            // Direction from neighbours (central difference) so the
            // normal turns gradually through curves.
            var prev = pts[Math.Max(0, i - 1)];
            var next = pts[Math.Min(n - 1, i + 1)];
            double dx = next.X - prev.X, dy = next.Y - prev.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-6) { dx = 1; dy = 0; len = 1; }
            double nx = -dy / len, ny = dx / len;
            left[i] = (pts[i].X + nx * half[i], pts[i].Y + ny * half[i]);
            right[i] = (pts[i].X - nx * half[i], pts[i].Y - ny * half[i]);
        }

        outline.AddRange(left);
        double endOut = Math.Atan2(pts[^1].Y - pts[^2].Y, pts[^1].X - pts[^2].X);
        AddCap(outline, pts[^1], left[^1], right[^1], half[^1], endOut);
        for (int i = n - 1; i >= 0; i--) outline.Add(right[i]);
        double startOut = Math.Atan2(pts[0].Y - pts[1].Y, pts[0].X - pts[1].X);
        AddCap(outline, pts[0], right[0], left[0], half[0], startOut);
        return outline;
    }

    /// <summary>Semicircle of points around an endpoint (round cap).</summary>
    private static void AddCap(List<(double, double)> outline, InkPoint centre,
        (double X, double Y) from, (double X, double Y) to, double radius,
        double outwardAngle)
    {
        double a0 = Math.Atan2(from.Y - centre.Y, from.X - centre.X);
        // Semicircle from 'from' to 'to' passing through the outward
        // direction (away from the stroke body): pick sweep sign whose
        // midpoint matches outwardAngle.
        double sweep = Math.PI;
        double mid = a0 + sweep / 2;
        double diff = Math.Atan2(Math.Sin(mid - outwardAngle), Math.Cos(mid - outwardAngle));
        if (Math.Abs(diff) > Math.PI / 2) sweep = -Math.PI;
        const int steps = 10;
        for (int s = 1; s < steps; s++)
        {
            double a = a0 + sweep * s / steps;
            outline.Add((centre.X + Math.Cos(a) * radius,
                         centre.Y + Math.Sin(a) * radius));
        }
    }
}
