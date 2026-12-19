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

    /// <summary>Default collapsed-pill spot: bottom-LEFT corner with a
    /// small margin, inside the stage (teacher's preference: the round
    /// bubble tucks into the left side by default).</summary>
    public static (double X, double Y) CornerPosition(
        double elementW, double elementH, double stageW, double stageH,
        double margin = 16)
    {
        return ClampPosition(margin,
                             stageH - elementH - margin,
                             elementW, elementH, stageW, stageH);
    }

    /// <summary>
    /// Maps the clock's bounds in canvas (stage) coordinates to a pixel
    /// rectangle in the rendered page bitmap, through the current view
    /// transform (offset + scale, DIP per PDF point). The rectangle is
    /// always clamped INTO the bitmap: when the clock sits off-page
    /// (page narrower than the stage, panned, fit-page side margins)
    /// the nearest page edge strip is sampled instead of giving up, so
    /// a white page still yields dark digits. Null only when inputs are
    /// degenerate (no page size / no bitmap / zero scale).
    /// </summary>
    public static (int X, int Y, int W, int H)? ClockSampleRegion(
        double clockLeft, double clockTop, double clockW, double clockH,
        double viewOffsetX, double viewOffsetY, double viewScale,
        double pageWidthPt, double pageHeightPt,
        int bitmapW, int bitmapH)
    {
        if (viewScale <= 0 || pageWidthPt <= 0 || pageHeightPt <= 0 ||
            bitmapW <= 0 || bitmapH <= 0 || clockW <= 0 || clockH <= 0)
            return null;
        double pxPerPtX = bitmapW / pageWidthPt;
        double pxPerPtY = bitmapH / pageHeightPt;
        double x0 = (clockLeft - viewOffsetX) / viewScale * pxPerPtX;
        double y0 = (clockTop - viewOffsetY) / viewScale * pxPerPtY;
        double x1 = (clockLeft + clockW - viewOffsetX) / viewScale * pxPerPtX;
        double y1 = (clockTop + clockH - viewOffsetY) / viewScale * pxPerPtY;
        // Clamp both corners into the bitmap (nearest-edge sampling).
        int cx0 = (int)Math.Clamp(Math.Round(Math.Min(x0, x1)), 0, bitmapW - 1);
        int cy0 = (int)Math.Clamp(Math.Round(Math.Min(y0, y1)), 0, bitmapH - 1);
        int cx1 = (int)Math.Clamp(Math.Round(Math.Max(x0, x1)), cx0 + 1, bitmapW);
        int cy1 = (int)Math.Clamp(Math.Round(Math.Max(y0, y1)), cy0 + 1, bitmapH);
        return (cx0, cy0, cx1 - cx0, cy1 - cy0);
    }

    /// <summary>Clock text from Windows system time, 12-hour with
    /// seconds, e.g. "5:18:42 PM" (teacher confirmed: keep format).</summary>
    public static string FormatClock(DateTime now) =>
        now.ToString("h:mm:ss tt", CultureInfo.InvariantCulture);
}
