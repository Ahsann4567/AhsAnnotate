using System.Text.Json.Serialization;

namespace AhsAnnotate.Models;

public enum ToolKind
{
    Pointer,
    Pen,
    Highlighter,
    Eraser
}

/// <summary>Note-style pen types. They scale the chosen thickness and set ink opacity.</summary>
public enum PenType
{
    Fountain,
    Brush,
    Pencil,
    Marker
}

public static class PenTypeInfo
{
    public static (double WidthFactor, double Opacity, bool PressureSensitive) Of(PenType type) => type switch
    {
        PenType.Brush => (1.9, 0.85, true),
        PenType.Pencil => (0.65, 0.70, true),
        PenType.Marker => (2.6, 0.50, false),
        _ => (1.0, 1.0, true) // Fountain
    };
}

/// <summary>A point in PDF page coordinates (points, origin top-left of the page).</summary>
public sealed class InkPoint
{
    public double X { get; set; }
    public double Y { get; set; }

    /// <summary>Stylus pressure 0..1 (0.5 for mouse).</summary>
    public double P { get; set; } = 0.5;

    public InkPoint() { }

    public InkPoint(double x, double y, double pressure = 0.5)
    {
        X = x;
        Y = y;
        P = pressure;
    }
}

/// <summary>
/// One freehand stroke. All geometry is stored in PDF points relative to the
/// top-left corner of its page, so ink stays anchored to the page under any
/// zoom/pan of the view.
/// </summary>
public sealed class Stroke
{
    public int Page { get; set; }

    /// <summary>Colour as #AARRGGBB.</summary>
    public string Color { get; set; } = "#FFDC2626";

    /// <summary>Stroke width in PDF points (before pressure modulation).</summary>
    public double Width { get; set; } = 3;

    public double Opacity { get; set; } = 1;

    public bool PressureSensitive { get; set; } = true;

    public List<InkPoint> Points { get; set; } = new();

    [JsonIgnore]
    public double EffectiveOpacity => Math.Clamp(Opacity, 0.05, 1.0);
}

/// <summary>Serialised annotation file for one source document.</summary>
public sealed class AnnotationDocument
{
    public int Version { get; set; } = 1;
    public string SourcePath { get; set; } = "";
    public List<Stroke> Strokes { get; set; } = new();
}
