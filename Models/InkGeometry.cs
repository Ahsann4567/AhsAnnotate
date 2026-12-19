namespace AhsAnnotate.Models;

/// <summary>How a pressure stroke's width/opacity behave along its path.</summary>
public enum InkProfile
{
    /// <summary>Fountain/pencil: gentle pressure width, soft round-ish
    /// ends with a light taper (S Pen fountain feel).</summary>
    Standard,
    /// <summary>Brush: strong pressure width + opacity dynamics and
    /// long pointed tapers at both ends, like a real brush lifting
    /// off the paper (Note 3 brush pen).</summary>
    Brush
}

/// <summary>
/// Vector ink outline (pure, no WPF): a pressure stroke becomes ONE
/// filled ribbon polygon — left edge forward, end cap, right edge
/// back, start cap — instead of many separate line segments.
/// Segment-by-segment drawing scallops the edges wherever the width
/// changes; a single filled geometry anti-aliases as one smooth shape
/// at any zoom/DPI, so the ink is true vector, never raster.
///
/// v0.4.0 brush feel: width follows a stronger pressure curve, both
/// ends taper to a point over an arc-length window (so even a
/// constant-pressure finger/mouse stroke starts and ends pointed,
/// never blunt), and the brush can be drawn as alpha slices whose
/// opacity follows pressure (light touch = lighter ink).
/// </summary>
public static class InkGeometry
{
    /// <summary>Width multiplier for a pressure sample (0..1).</summary>
    public static double WidthScale(double pressure) =>
        WidthScale(pressure, InkProfile.Standard);

    public static double WidthScale(double pressure, InkProfile profile)
    {
        double p = Math.Clamp(pressure, 0, 1);
        return profile == InkProfile.Brush
            // Brush: hairline at a feather touch, swelling fast as the
            // brush presses down (power curve, like bristles splaying).
            ? 0.22 + 1.55 * Math.Pow(p, 1.35)
            : 0.6 + 0.8 * p;
    }

    /// <summary>Brush ink opacity for a pressure sample: a light touch
    /// lays translucent ink, a firm press is fully opaque. Standard
    /// ink is always opaque (translucent ink darkened at crossings).</summary>
    public static double OpacityScale(double pressure, InkProfile profile)
    {
        if (profile != InkProfile.Brush) return 1.0;
        double p = Math.Clamp(pressure, 0, 1);
        return 0.45 + 0.55 * Math.Pow(p, 0.8);
    }

    /// <summary>Half-width of the ribbon at one sample, before end taper.</summary>
    public static double HalfWidth(double baseWidth, double pressure,
                                   InkProfile profile) =>
        Math.Max(0.12, baseWidth * WidthScale(pressure, profile) / 2);

    /// <summary>Arc length (pt) over which an end tapers to its point.</summary>
    public static double TaperLength(double baseWidth, InkProfile profile) =>
        profile == InkProfile.Brush
            ? Math.Clamp(baseWidth * 2.6, 7, 42)
            : Math.Clamp(baseWidth * 1.1, 3, 16);

    /// <summary>
    /// End-taper factor (0..1) for a sample <paramref name="distFromEnd"/>
    /// pt along the path from the nearer end. Smoothstep so the taper
    /// itself has no visible kink; the very tip keeps a hair of width
    /// so the polygon stays well-formed (the cap extends it to a point).
    /// </summary>
    public static double TaperFactor(double distFromEnd, double baseWidth,
                                     InkProfile profile)
    {
        double len = TaperLength(baseWidth, profile);
        double t = Math.Clamp(distFromEnd / len, 0, 1);
        double smooth = t * t * (3 - 2 * t);
        double floor = profile == InkProfile.Brush ? 0.05 : 0.30;
        return floor + (1 - floor) * smooth;
    }

    /// <summary>Cross-section of the ribbon at every sample: left/right
    /// edge points, half-widths (pressure + taper applied) and the
    /// pressure opacity. Shared by the outline, the alpha slices and
    /// the incremental live renderer so all three agree exactly.</summary>
    public sealed record RibbonSection(
        (double X, double Y) Left, (double X, double Y) Right,
        double HalfWidth, double Opacity);

    public static List<RibbonSection> Sections(
        IReadOnlyList<InkPoint> pts, double baseWidth,
        InkProfile profile = InkProfile.Standard)
    {
        var sections = new List<RibbonSection>();
        int n = pts.Count;
        if (n < 2) return sections;

        // Arc length from each end, for the taper.
        var fromStart = new double[n];
        for (int i = 1; i < n; i++)
            fromStart[i] = fromStart[i - 1] + Dist(pts[i - 1], pts[i]);
        double total = fromStart[^1];

        var half = new double[n];
        for (int i = 0; i < n; i++)
        {
            double distFromEnd = Math.Min(fromStart[i], total - fromStart[i]);
            half[i] = HalfWidth(baseWidth, pts[i].P, profile)
                      * TaperFactor(distFromEnd, baseWidth, profile);
        }
        // Two smoothing passes over half-widths: gradual change only,
        // never a step in the ribbon edge. Endpoints keep their taper
        // (smoothing would fatten the point back up).
        for (int pass = 0; pass < 2; pass++)
        {
            var src = (double[])half.Clone();
            for (int i = 1; i < n - 1; i++)
                half[i] = 0.25 * src[i - 1] + 0.5 * src[i] + 0.25 * src[i + 1];
        }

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
            sections.Add(new RibbonSection(
                (pts[i].X + nx * half[i], pts[i].Y + ny * half[i]),
                (pts[i].X - nx * half[i], pts[i].Y - ny * half[i]),
                half[i], OpacityScale(pts[i].P, profile)));
        }
        return sections;
    }

    /// <summary>
    /// Closed outline points for a smoothed stroke. Returns empty for
    /// fewer than 2 points. Brush ends close to a point extended a
    /// little beyond the last sample (the brush tip flick); standard
    /// ends keep a small round cap inside the taper.
    /// </summary>
    public static List<(double X, double Y)> RibbonOutline(
        IReadOnlyList<InkPoint> pts, double baseWidth,
        InkProfile profile = InkProfile.Standard)
    {
        var outline = new List<(double, double)>();
        var sections = Sections(pts, baseWidth, profile);
        if (sections.Count < 2) return outline;
        int n = sections.Count;

        for (int i = 0; i < n; i++) outline.Add(sections[i].Left);
        AddEndCap(outline, pts[^1], pts[^2], sections[^1], sections[^1].Left, profile);
        for (int i = n - 1; i >= 0; i--) outline.Add(sections[i].Right);
        AddEndCap(outline, pts[0], pts[1], sections[0], sections[0].Right, profile);
        return outline;
    }

    /// <summary>
    /// Brush opacity slices: one quad per sample interval, each with
    /// the alpha its pressure asks for. Adjacent slices share an edge
    /// exactly (no overlap, so no darkening where they meet); the
    /// caller first fills the whole outline at
    /// <see cref="BrushBaseOpacity"/> so anti-aliasing hairlines
    /// between slices show the same hue, then draws each slice at
    /// <see cref="SliceAlpha"/> so the stacked result equals the
    /// target opacity.
    /// </summary>
    public const double BrushBaseOpacity = 0.45;

    public static double SliceAlpha(double targetOpacity)
    {
        double target = Math.Clamp(targetOpacity, BrushBaseOpacity, 1);
        return (target - BrushBaseOpacity) / (1 - BrushBaseOpacity);
    }

    public sealed record RibbonSlice(
        List<(double X, double Y)> Polygon, double Opacity);

    public static List<RibbonSlice> BrushSlices(
        IReadOnlyList<InkPoint> pts, double baseWidth)
    {
        var slices = new List<RibbonSlice>();
        var sections = Sections(pts, baseWidth, InkProfile.Brush);
        for (int i = 1; i < sections.Count; i++)
        {
            var a = sections[i - 1];
            var b = sections[i];
            slices.Add(new RibbonSlice(
                new List<(double, double)>
                    { a.Left, b.Left, b.Right, a.Right },
                (a.Opacity + b.Opacity) / 2));
        }
        return slices;
    }

    private static void AddEndCap(List<(double, double)> outline,
        InkPoint end, InkPoint neighbour, RibbonSection section,
        (double X, double Y) from, InkProfile profile)
    {
        double dx = end.X - neighbour.X, dy = end.Y - neighbour.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-6) { dx = 1; dy = 0; len = 1; }
        dx /= len; dy /= len;
        if (profile == InkProfile.Brush)
        {
            // Pointed flick: one tip point beyond the last sample.
            double reach = Math.Max(1.2, section.HalfWidth * 2.2);
            outline.Add((end.X + dx * reach, end.Y + dy * reach));
            return;
        }
        // Standard: small semicircle through the outward direction.
        double radius = Math.Max(0.12, section.HalfWidth);
        double a0 = Math.Atan2(from.Y - end.Y, from.X - end.X);
        double outward = Math.Atan2(dy, dx);
        double sweep = Math.PI;
        double mid = a0 + sweep / 2;
        double diff = Math.Atan2(Math.Sin(mid - outward),
                                 Math.Cos(mid - outward));
        if (Math.Abs(diff) > Math.PI / 2) sweep = -Math.PI;
        const int steps = 8;
        for (int s = 1; s < steps; s++)
        {
            double a = a0 + sweep * s / steps;
            outline.Add((end.X + Math.Cos(a) * radius,
                         end.Y + Math.Sin(a) * radius));
        }
    }

    private static double Dist(InkPoint a, InkPoint b) =>
        Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
