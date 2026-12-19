using System.IO;
using System.Text.Json;
using AhsAnnotate.Models;

namespace AhsAnnotate.Services;

/// <summary>
/// Persisted ink settings (AppData/ink-settings.json): the five front
/// colour slots (custom palette), which slot pen and highlighter each
/// use, their ink colours, and each tool's thickness. Best-effort like
/// the other stores: a corrupt/missing file yields teacher defaults.
/// </summary>
public sealed class InkSettings
{
    public List<string> Palette { get; set; } = InkPalette.NormalizePalette(null);
    public int PenSlot { get; set; }
    public int HighlighterSlot { get; set; } = 1;
    public string PenColor { get; set; } = InkPalette.DefaultFrontColors[0];
    public string HighlighterColor { get; set; } = InkPalette.DefaultFrontColors[1];
    public double PenThickness { get; set; } = InkPalette.PenThicknessDefault;
    public double HighlighterThickness { get; set; } =
        InkPalette.HighlighterThicknessDefault;

    /// <summary>Note-style intelligent identification in the shapes
    /// picker: rough freehand shapes snap to perfect ones. On by
    /// default (the reference picker's selected mode); picking a
    /// concrete shape or toggling it off is remembered.</summary>
    public bool IntelligentIdentification { get; set; } = true;

    /// <summary>Canonicalise everything after load (or before save).</summary>
    public InkSettings Normalized()
    {
        Palette = InkPalette.NormalizePalette(Palette);
        PenSlot = InkPalette.NormalizeSlot(PenSlot);
        HighlighterSlot = InkPalette.NormalizeSlot(HighlighterSlot);
        PenColor = ColorMath.ParseHex(PenColor) ?? Palette[PenSlot];
        HighlighterColor = ColorMath.ParseHex(HighlighterColor) ?? Palette[HighlighterSlot];
        PenThickness = InkPalette.ClampPenThickness(PenThickness);
        HighlighterThickness = InkPalette.ClampHighlighterThickness(HighlighterThickness);
        return this;
    }
}

public static class InkSettingsStore
{
    private static string FilePath =>
        Path.Combine(AnnotationStore.AppDataDir, "ink-settings.json");

    public static InkSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new InkSettings().Normalized();
            var settings = JsonSerializer.Deserialize<InkSettings>(
                File.ReadAllText(FilePath));
            return (settings ?? new InkSettings()).Normalized();
        }
        catch { return new InkSettings().Normalized(); }
    }

    public static void Save(InkSettings settings)
    {
        try
        {
            Directory.CreateDirectory(AnnotationStore.AppDataDir);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings.Normalized()));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch { /* best-effort: never crash over a settings write */ }
    }
}
