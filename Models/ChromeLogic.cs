using System.Globalization;

namespace AhsAnnotate.Models;

/// <summary>Pure helpers for the collapsible toolbar pill and the clock
/// overlay. WPF-free so they can be unit-tested headlessly.</summary>
public static class ChromeLogic
{
    /// <summary>Movement (px) below which a press counts as a tap, not a
    /// drag. Generous enough for touch/smartboard fingers.</summary>
    public const double TapThreshold = 8.0;

    public static bool IsTap(double dx, double dy) =>
        Math.Sqrt(dx * dx + dy * dy) <= TapThreshold;

    /// <summary>Clamps a floating element's top-left inside the stage.</summary>
    public static (double X, double Y) ClampPosition(
        double x, double y, double elementW, double elementH,
        double stageW, double stageH)
    {
        double maxX = Math.Max(0, stageW - elementW);
        double maxY = Math.Max(0, stageH - elementH);
        return (Math.Clamp(x, 0, maxX), Math.Clamp(y, 0, maxY));
    }

    /// <summary>Default collapsed-pill spot: bottom-right corner with a
    /// small margin, inside the stage.</summary>
    public static (double X, double Y) CornerPosition(
        double elementW, double elementH, double stageW, double stageH,
        double margin = 16)
    {
        return ClampPosition(stageW - elementW - margin,
                             stageH - elementH - margin,
                             elementW, elementH, stageW, stageH);
    }

    /// <summary>Clock text from Windows system time, e.g. "9:41:07 PM".</summary>
    public static string FormatClock(DateTime now) =>
        now.ToString("h:mm:ss tt", CultureInfo.InvariantCulture);
}
