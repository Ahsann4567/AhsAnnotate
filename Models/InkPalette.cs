namespace AhsAnnotate.Models;

/// <summary>
/// Pure ink-settings logic (no WPF): the five front colours, their
/// editable slots, and per-tool thickness ranges/presets. The toolbar
/// front dots and the pen/highlighter popover grids are the SAME five
/// slots; editing a slot (wheel / hex / recent / eyedropper) rewrites
/// that slot, so the front colour changes with it. Headless-testable.
/// </summary>
public static class InkPalette
{
    public const int SlotCount = 5;

    /// <summary>Front five, teacher's defaults: white, yellow, green,
    /// pink, blue.</summary>
    public static readonly string[] DefaultFrontColors =
    {
        "#FFFFFFFF", // white
        "#FFFACC15", // yellow
        "#FF22C55E", // green
        "#FFEC4899", // pink
        "#FF3B82F6", // blue
    };

    /// <summary>Exactly five valid slot colours: persisted values are
    /// canonicalised, missing/invalid slots fall back to the default
    /// for that slot (never to another slot's colour).</summary>
    public static List<string> NormalizePalette(IEnumerable<string>? colors)
    {
        var list = colors?.ToList() ?? new List<string>();
        var result = new List<string>(SlotCount);
        for (int i = 0; i < SlotCount; i++)
            result.Add(i < list.Count
                ? ColorMath.ParseHex(list[i]) ?? DefaultFrontColors[i]
                : DefaultFrontColors[i]);
        return result;
    }

    public static int NormalizeSlot(int slot) =>
        Math.Clamp(slot, 0, SlotCount - 1);

    /// <summary>Slot whose colour equals <paramref name="hex"/>, else -1.</summary>
    public static int SlotOf(IReadOnlyList<string> palette, string? hex)
    {
        string? parsed = ColorMath.ParseHex(hex);
        if (parsed == null) return -1;
        for (int i = 0; i < palette.Count; i++)
            if (string.Equals(palette[i], parsed, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    // ----- Thickness: pen and highlighter are independent -----

    public const double PenThicknessMin = 0.5;
    public const double PenThicknessMax = 24.0;
    public const double PenThicknessDefault = 3.0;

    public const double HighlighterThicknessMin = 2.0;
    public const double HighlighterThicknessMax = 64.0;
    public const double HighlighterThicknessDefault = 14.0;

    /// <summary>Toolbar three circles, pen values (small/medium/large).</summary>
    public static readonly double[] PenThicknessPresets = { 2.0, 4.5, 9.0 };

    /// <summary>Same three toolbar circles while the highlighter is the
    /// active tool: its own small/medium/large, around the old fixed 14.</summary>
    public static readonly double[] HighlighterThicknessPresets = { 10.0, 20.0, 36.0 };

    public static double ClampPenThickness(double value) =>
        double.IsFinite(value)
            ? Math.Clamp(value, PenThicknessMin, PenThicknessMax)
            : PenThicknessDefault;

    public static double ClampHighlighterThickness(double value) =>
        double.IsFinite(value)
            ? Math.Clamp(value, HighlighterThicknessMin, HighlighterThicknessMax)
            : HighlighterThicknessDefault;

    /// <summary>Index of the preset exactly matching a thickness (the
    /// toolbar circle to light), or -1 for an in-between slider value:
    /// no circle is lit rather than a wrong one.</summary>
    public static int MatchingPresetIndex(IReadOnlyList<double> presets, double value)
    {
        for (int i = 0; i < presets.Count; i++)
            if (Math.Abs(presets[i] - value) < 0.01) return i;
        return -1;
    }

    /// <summary>Preview-dot diameter (DIP) for an effective stroke width
    /// in PDF points, inside the popover's preview circle: grows with
    /// the slider, clamped so it never bursts the circle.</summary>
    public static double PreviewDotDiameter(double effectiveWidthPt) =>
        Math.Clamp(2.0 + effectiveWidthPt * 1.6, 3.0, 38.0);
}
