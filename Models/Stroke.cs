using System.Text.Json.Serialization;

namespace AhsAnnotate.Models;

public enum ToolKind
{
    Pointer,
    Pen,
    Highlighter,
    Eraser,
    Select,
    Shapes,
    Laser,
    /// <summary>Freeform lasso selection (appended: old values keep
    /// their meaning in persisted settings).</summary>
    Lasso
}

/// <summary>How the page may move. Fullscreen defaults to VerticalOnly.</summary>
public enum MoveLock
{
    /// <summary>Page pans freely in every direction.</summary>
    Free,
    /// <summary>Page moves up/down only, never left/right (fullscreen default).</summary>
    VerticalOnly,
    /// <summary>Page is fixed; only annotations can be moved/resized (Select tool).</summary>
    Locked
}

/// <summary>
/// Geometry kind of a <see cref="Stroke"/>. Shapes reuse the stroke pipeline
/// (autosave, undo, selection transform, vector export): for shapes,
/// Points holds the defining endpoints in page coordinates
/// (start/end, opposite corners, or centre + radius point for Circle).
/// </summary>
public enum ShapeKind
{
    Freehand,
    Line,
    Arrow,
    Rectangle,
    Ellipse,
    Circle,
    Triangle,
    RightTriangle,
    Axes,
    // Appended for the Note-style shape picker (v0.4.0): numeric values
    // of the kinds above are unchanged, so old autosaves still load.
    /// <summary>Square: opposite corners, sides equal by construction.</summary>
    Square,
    /// <summary>Isosceles trapezoid inside the drag box (short top).</summary>
    Trapezoid,
    /// <summary>Multi-vertex open polyline; Points are the vertices.</summary>
    Polyline,
    /// <summary>Straight dotted line between the two endpoints.</summary>
    DottedLine,
    /// <summary>Smooth open curve; Points are the smoothed path.</summary>
    Curve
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
        // All pen ink fully opaque: semi-transparent ink darkened
        // wherever a stroke crossed itself. Only the highlighter
        // (separate tool) is translucent.
        PenType.Brush => (1.9, 1.0, true),
        PenType.Pencil => (0.65, 1.0, true),
        PenType.Marker => (2.6, 1.0, false),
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

    public InkPoint Clone() => new(X, Y, P);
}

/// <summary>
/// One freehand stroke or shape. All geometry is stored in PDF points relative
/// to the top-left corner of its page, so ink stays anchored to the page under
/// any zoom/pan of the view.
/// </summary>
public sealed class Stroke
{
    /// <summary>Legacy page index (v0.1/v0.2 autosave; also written as the
    /// current sequence index for downgrade compatibility).</summary>
    public int Page { get; set; }

    /// <summary>Stable page identity (PageEntry.Id) — authoritative since
    /// v0.3.0. Empty in legacy files; migrated from <see cref="Page"/>.</summary>
    public string PageId { get; set; } = "";

    /// <summary>Freehand (default, v0.1 files) or a math/geometry shape.</summary>
    public ShapeKind Kind { get; set; } = ShapeKind.Freehand;

    /// <summary>Colour as #AARRGGBB.</summary>
    public string Color { get; set; } = "#FFDC2626";

    /// <summary>Stroke width in PDF points (before pressure modulation).</summary>
    public double Width { get; set; } = 3;

    public double Opacity { get; set; } = 1;

    public bool PressureSensitive { get; set; } = true;

    /// <summary>Pen type that laid this ink (v0.4.0, appended: old
    /// autosaves default to Fountain and render as before). Brush
    /// strokes render/export with brush taper + opacity dynamics.</summary>
    public PenType Pen { get; set; } = PenType.Fountain;

    [JsonIgnore]
    public InkProfile Profile =>
        Pen == PenType.Brush ? InkProfile.Brush : InkProfile.Standard;

    public List<InkPoint> Points { get; set; } = new();

    [JsonIgnore]
    public double EffectiveOpacity => Math.Clamp(Opacity, 0.05, 1.0);

    [JsonIgnore]
    public bool IsShape => Kind != ShapeKind.Freehand;

    /// <summary>Deep copy, optionally offset in page points (duplicate /
    /// paste beside the original). Page identity is copied; the caller
    /// reassigns it when pasting onto another page.</summary>
    public Stroke Clone(double dx = 0, double dy = 0) => new()
    {
        Page = Page,
        PageId = PageId,
        Kind = Kind,
        Color = Color,
        Width = Width,
        Opacity = Opacity,
        PressureSensitive = PressureSensitive,
        Pen = Pen,
        Points = Points.Select(pt => new InkPoint(pt.X + dx, pt.Y + dy, pt.P)).ToList()
    };
}

/// <summary>Serialised annotation file for one source document.</summary>
public sealed class AnnotationDocument
{
    public int Version { get; set; } = 3;
    public string SourcePath { get; set; } = "";

    /// <summary>Live page sequence (added blank / deleted original pages).
    /// Null/empty when the sequence is the untouched original — the common
    /// case, and how v0.1/v0.2 files look.</summary>
    public List<PageEntry>? Pages { get; set; }

    public List<Stroke> Strokes { get; set; } = new();
}
