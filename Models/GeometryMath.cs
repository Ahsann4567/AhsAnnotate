namespace AhsAnnotate.Models;

/// <summary>
/// Pure geometry-box maths (no WPF): compass arc ink, divider distance,
/// set-square triangles, angle snapping and edge-snap projection.
/// Coordinates are generic (page points or screen DIP, caller's choice).
/// </summary>
public static class GeometryMath
{
    public const double PointsPerCm = 72.0 / 2.54;

    public static double PtToCm(double pt) => pt / PointsPerCm;

    /// <summary>
    /// Ink points for a compass arc: centre + radius, sweeping from
    /// startAngleRad by sweepRad (signed). A sweep under ~10 degrees is
    /// treated as a full circle (a click-drag-release with no real sweep
    /// means "draw the circle"). Points are dense enough to look smooth
    /// at any zoom and form one freehand stroke.
    /// </summary>
    public static List<InkPoint> CompassArcPoints(
        double cx, double cy, double radius, double startAngleRad, double sweepRad,
        double pressure = 0.5)
    {
        if (Math.Abs(sweepRad) < 10 * Math.PI / 180)
            sweepRad = sweepRad < 0 ? -2 * Math.PI : 2 * Math.PI;
        sweepRad = Math.Clamp(sweepRad, -2 * Math.PI, 2 * Math.PI);

        double arcLen = Math.Abs(sweepRad) * Math.Max(1, radius);
        int steps = Math.Clamp((int)Math.Ceiling(arcLen / 2.0), 12, 720);
        var points = new List<InkPoint>(steps + 1);
        for (int i = 0; i <= steps; i++)
        {
            double a = startAngleRad + sweepRad * i / steps;
            points.Add(new InkPoint(cx + radius * Math.Cos(a),
                                    cy + radius * Math.Sin(a), pressure));
        }
        return points;
    }

    /// <summary>Signed smallest sweep from one angle to another, tracking
    /// direction so a compass drag can accumulate past 180 degrees.
    /// <paramref name="accumulated"/> is the sweep so far; the new pointer
    /// angle is unwrapped against the previous pointer angle.</summary>
    public static double AccumulateSweep(double accumulated, double prevAngleRad, double newAngleRad)
    {
        double delta = newAngleRad - prevAngleRad;
        while (delta > Math.PI) delta -= 2 * Math.PI;
        while (delta < -Math.PI) delta += 2 * Math.PI;
        return Math.Clamp(accumulated + delta, -2 * Math.PI, 2 * Math.PI);
    }

    public static double Distance(double x1, double y1, double x2, double y2) =>
        Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));

    /// <summary>Snaps an angle (degrees) to the nearest multiple of
    /// <paramref name="stepDeg"/> when within <paramref name="toleranceDeg"/>.</summary>
    public static double SnapAngleDeg(double angleDeg, double stepDeg = 15, double toleranceDeg = 3.5)
    {
        double nearest = Math.Round(angleDeg / stepDeg) * stepDeg;
        return Math.Abs(angleDeg - nearest) <= toleranceDeg ? nearest : angleDeg;
    }

    /// <summary>
    /// Set-square outline vertices in local coordinates (right angle at
    /// origin, long leg along +X). 45° square: legs equal. 60°/30° square:
    /// short leg = longLeg/√3... precisely tan(30°)=short/long.
    /// Returns (rightAngle, longLegEnd, shortLegEnd).
    /// </summary>
    public static ((double X, double Y) A, (double X, double Y) B, (double X, double Y) C)
        SetSquareVertices(bool is45, double longLeg)
    {
        double shortLeg = is45 ? longLeg : longLeg * Math.Tan(Math.PI / 6);
        return ((0, 0), (longLeg, 0), (0, -shortLeg));
    }

    /// <summary>Rotates a local point by angleDeg and translates to centre.</summary>
    public static (double X, double Y) Transform(
        double localX, double localY, double centerX, double centerY, double angleDeg)
    {
        double rad = angleDeg * Math.PI / 180;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        return (centerX + localX * cos - localY * sin,
                centerY + localX * sin + localY * cos);
    }

    /// <summary>Inverse of <see cref="Transform"/>: screen point to overlay-local.</summary>
    public static (double X, double Y) InverseTransform(
        double x, double y, double centerX, double centerY, double angleDeg)
    {
        double rad = -angleDeg * Math.PI / 180;
        double dx = x - centerX, dy = y - centerY;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        return (dx * cos - dy * sin, dx * sin + dy * cos);
    }

    /// <summary>Projection of a point onto a segment, with the distance.
    /// Used for pen edge-snapping along ruler/set-square/drafter edges.</summary>
    public static ((double X, double Y) Point, double Distance) ProjectOnSegment(
        double px, double py, double x1, double y1, double x2, double y2)
    {
        double dx = x2 - x1, dy = y2 - y1;
        double lenSq = dx * dx + dy * dy;
        double t = lenSq <= 0 ? 0 : Math.Clamp(((px - x1) * dx + (py - y1) * dy) / lenSq, 0, 1);
        double cx = x1 + t * dx, cy = y1 + t * dy;
        return ((cx, cy), Distance(px, py, cx, cy));
    }

    /// <summary>True when a local point is inside the set-square triangle
    /// (barycentric sign test), optionally shrunk toward the centroid for
    /// the inner cut-out hole.</summary>
    public static bool InsideTriangle(
        double px, double py,
        (double X, double Y) a, (double X, double Y) b, (double X, double Y) c)
    {
        double d1 = Sign(px, py, a, b);
        double d2 = Sign(px, py, b, c);
        double d3 = Sign(px, py, c, a);
        bool hasNeg = d1 < 0 || d2 < 0 || d3 < 0;
        bool hasPos = d1 > 0 || d2 > 0 || d3 > 0;
        return !(hasNeg && hasPos);

        static double Sign(double px, double py, (double X, double Y) p1, (double X, double Y) p2) =>
            (px - p2.X) * (p1.Y - p2.Y) - (p1.X - p2.X) * (py - p2.Y);
    }
}
