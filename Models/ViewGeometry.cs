namespace AhsAnnotate.Models;

/// <summary>
/// Pure view-geometry logic (no WPF types, headless-testable): the
/// no-blank-space clamp and the flush fit calculations.
///
/// Rule: the page may never reveal blank space beyond its edges.
/// - Scaled page larger than the viewport on an axis: the offset stays in
///   [viewport - page, 0], so scrolling stops exactly flush with the
///   page edge — zero margin, zero blank.
/// - Scaled page smaller than the viewport: the page is centred on that
///   axis and locked there (it cannot be dragged into blank space).
/// </summary>
public static class ViewGeometry
{
    /// <summary>Clamp one axis offset so no blank shows beyond the page edge.</summary>
    public static double ClampAxis(double viewport, double scaledPage, double offset)
    {
        if (viewport <= 0 || scaledPage <= 0) return offset;
        if (scaledPage >= viewport)
            return Math.Clamp(offset, viewport - scaledPage, 0);
        return (viewport - scaledPage) / 2; // smaller: centred + locked
    }

    /// <summary>
    /// Clamp both axes. When <paramref name="preserveX"/> is set (Vertical-only
    /// movement) X is left exactly as-is while the page is at least as wide
    /// as the viewport; a narrower page is still centred so no blank shows.
    /// </summary>
    public static (double X, double Y) ClampOffset(
        double viewportW, double viewportH,
        double pageWPt, double pageHPt, double scale,
        double offsetX, double offsetY, bool preserveX = false)
    {
        double scaledW = pageWPt * scale;
        double scaledH = pageHPt * scale;
        double x = preserveX && scaledW >= viewportW
            ? offsetX
            : ClampAxis(viewportW, scaledW, offsetX);
        double y = ClampAxis(viewportH, scaledH, offsetY);
        return (x, y);
    }

    /// <summary>
    /// Fit Width: page fills the viewport width exactly (no side margin),
    /// top flush with the viewport top when taller than the viewport,
    /// vertically centred when shorter. Scale is clamped by the caller;
    /// the returned offset is then clamped again, so an extreme page that
    /// hits the scale limits still shows no blank.
    /// </summary>
    public static (double Scale, double X, double Y) FitWidth(
        double viewportW, double viewportH, double pageWPt, double pageHPt,
        double minScale, double maxScale)
    {
        double scale = Math.Clamp(viewportW / pageWPt, minScale, maxScale);
        double scaledW = pageWPt * scale;
        double scaledH = pageHPt * scale;
        double x = ClampAxis(viewportW, scaledW, (viewportW - scaledW) / 2);
        double y = scaledH >= viewportH ? 0 : (viewportH - scaledH) / 2;
        return (scale, x, y);
    }

    /// <summary>
    /// Fit Page: whole page visible, flush with the viewport on the
    /// limiting axis (no top/bottom blank when height limits, no side
    /// blank when width limits), centred on the other axis. The page is
    /// never stretched or distorted.
    /// </summary>
    public static (double Scale, double X, double Y) FitPage(
        double viewportW, double viewportH, double pageWPt, double pageHPt,
        double minScale, double maxScale)
    {
        double scale = Math.Clamp(
            Math.Min(viewportW / pageWPt, viewportH / pageHPt), minScale, maxScale);
        double x = ClampAxis(viewportW, pageWPt * scale, (viewportW - pageWPt * scale) / 2);
        double y = ClampAxis(viewportH, pageHPt * scale, (viewportH - pageHPt * scale) / 2);
        return (scale, x, y);
    }

    /// <summary>
    /// Offset Y when a wheel-driven slide change lands: next slide flush
    /// at its top, previous slide flush at its bottom; a page shorter
    /// than the viewport stays centred.
    /// </summary>
    public static double PageEntryOffsetY(
        double viewportH, double pageHPt, double scale, int direction)
    {
        double scaledH = pageHPt * scale;
        if (scaledH <= viewportH) return (viewportH - scaledH) / 2;
        return direction > 0 ? 0 : viewportH - scaledH;
    }

    /// <summary>
    /// Converts a physical-pixel monitor rectangle (Win32 rcMonitor, the
    /// FULL monitor including the taskbar area — never rcWork) into WPF
    /// device-independent units for Window Left/Top/Width/Height.
    /// </summary>
    public static (double Left, double Top, double Width, double Height) PhysicalToDipRect(
        double physLeft, double physTop, double physRight, double physBottom,
        double dpiScaleX, double dpiScaleY)
    {
        if (dpiScaleX <= 0) dpiScaleX = 1;
        if (dpiScaleY <= 0) dpiScaleY = 1;
        return (physLeft / dpiScaleX, physTop / dpiScaleY,
                (physRight - physLeft) / dpiScaleX,
                (physBottom - physTop) / dpiScaleY);
    }

    /// <summary>Pages kept in the render cache: previous, current, next only.</summary>
    public static IReadOnlyList<int> CacheWindow(int current, int pageCount)
    {
        var pages = new List<int>(3);
        for (int p = current - 1; p <= current + 1; p++)
            if (p >= 0 && p < pageCount) pages.Add(p);
        return pages;
    }
}
