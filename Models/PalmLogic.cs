namespace AhsAnnotate.Models;

/// <summary>
/// Palm-erase ("board duster") gesture classification. Pure logic,
/// WPF-free for headless tests. Two detection paths, because smartboards
/// report a whole hand differently:
///  1. Multi-touch: 3+ simultaneous contacts (five fingers rubbing).
///  2. Single large contact: boards that merge the palm into one touch
///     point with a big reported contact size.
/// A stylus contact never counts: while the stylus is down, palm erase
/// is fully suppressed so writing with a resting hand is safe.
/// </summary>
public static class PalmLogic
{
    /// <summary>Simultaneous contacts that mean "whole hand".</summary>
    public const int PalmContactCount = 3;

    /// <summary>Reported contact size (DIP, larger side) at/above which a
    /// single contact is a palm/duster, not a fingertip (~30-45 DIP).</summary>
    public const double LargeContactSize = 64.0;

    public static bool IsPalm(int contactCount, double maxContactSize,
                              bool stylusDown)
    {
        if (stylusDown) return false;
        if (contactCount >= PalmContactCount) return true;
        return contactCount >= 1 && maxContactSize >= LargeContactSize;
    }

    /// <summary>Duster radius in screen DIP from how spread out the
    /// contacts are (max distance from their centroid). A whole hand
    /// covers a wide area; clamp so it stays controllable.</summary>
    public static double EraseRadius(double spreadDip, double maxContactSize)
    {
        double radius = Math.Max(spreadDip + 46, maxContactSize * 0.75);
        return Math.Clamp(radius, 58, 150);
    }

    /// <summary>Centroid + spread of contact points (screen DIP).</summary>
    public static (double Cx, double Cy, double Spread) Centroid(
        IReadOnlyList<(double X, double Y)> points)
    {
        if (points.Count == 0) return (0, 0, 0);
        double cx = points.Average(p => p.X);
        double cy = points.Average(p => p.Y);
        double spread = points.Max(p =>
            Math.Sqrt((p.X - cx) * (p.X - cx) + (p.Y - cy) * (p.Y - cy)));
        return (cx, cy, spread);
    }
}
