using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AhsAnnotate.Models;
using PdfSharpCore.Drawing;
using PdfSharpCore.Pdf;
using PdfSharpCore.Pdf.IO;

namespace AhsAnnotate.Services;

/// <summary>
/// Exports annotated documents.
/// PDF export is vector: original pages are imported untouched with
/// PdfSharpCore and strokes are drawn on top as polylines in PDF point
/// coordinates (XGraphics origin is the page top-left, matching how ink is
/// stored), preserving pen width, colour and alpha (highlighter translucency).
/// </summary>
public static class ExportService
{
    // Smoothed-points cache: committed strokes are already smoothed at
    // capture, yet every base-layer repaint used to re-smooth every
    // stroke on the page (allocating a fresh point list each time) —
    // pure lag on ink-heavy slides. Cache keyed by a cheap content
    // hash so Select-tool transforms (which mutate points in place)
    // invalidate naturally.
    private sealed record CachedPoints(double Hash, List<InkPoint> Points);
    private static readonly System.Runtime.CompilerServices
        .ConditionalWeakTable<Stroke, CachedPoints> SmoothCache = new();

    private static double PointsHash(IReadOnlyList<InkPoint> pts)
    {
        double hash = pts.Count * 7919.0;
        for (int i = 0; i < pts.Count; i++)
            hash += (pts[i].X * 31.7 + pts[i].Y * 17.3 + pts[i].P * 101.0)
                    * (1 + (i % 13) * 0.001);
        return hash;
    }

    /// <summary>Points to draw for a stroke. Live ink is already
    /// input-filtered, so it draws as-is (no per-point re-smoothing —
    /// that was O(n^2) over a stroke); committed ink uses the cache.</summary>
    internal static List<InkPoint> InkPointsFor(Stroke stroke, bool live)
    {
        if (live) return stroke.Points;
        double hash = PointsHash(stroke.Points);
        if (SmoothCache.TryGetValue(stroke, out var cached) &&
            cached.Hash == hash)
            return cached.Points;
        var smoothed = InkSmoothing.Smooth(stroke.Points);
        SmoothCache.AddOrUpdate(stroke, new CachedPoints(hash, smoothed));
        return smoothed;
    }

    /// <summary>
    /// Exports exactly the live page sequence: original pages imported
    /// untouched, added blank pages created at the same size with their
    /// detected slide-colour fill, deleted original pages absent, ink on
    /// top of its own page (stable PageId). The source file is never
    /// modified.
    /// </summary>
    public static void ExportPdf(OpenDocument doc, IReadOnlyList<PageEntry> pages,
                                 IReadOnlyCollection<Stroke> strokes, string outputPath)
    {
        using var output = new PdfDocument();
        output.Info.Title = Path.GetFileNameWithoutExtension(doc.DisplayName) + " (annotated)";
        output.Info.Author = "AhsAn (Ahsanul Haque)";
        output.Info.Creator = "AhsAnnotate";

        var strokeList = strokes.ToList();
        PageSequence.AssignStrokePageIds(strokeList);
        var plan = PageSequence.BuildExportPlan(pages, strokeList);

        using var input = doc.IsImage
            ? null
            : PdfReader.Open(new MemoryStream(doc.PdfBytes!), PdfDocumentOpenMode.Import);

        foreach (var (entry, pageStrokes) in plan)
        {
            PdfPage page;
            if (entry.OriginalIndex is int original && input != null &&
                original >= 0 && original < input.PageCount)
            {
                page = output.AddPage(input.Pages[original]);
            }
            else if (entry.OriginalIndex is int && doc.IsImage)
            {
                var size = doc.PageSizes[0];
                page = output.AddPage();
                page.Width = XUnit.FromPoint(size.Width);
                page.Height = XUnit.FromPoint(size.Height);
                using var gfx = XGraphics.FromPdfPage(page);
                byte[] png = EncodePng(doc.ImageBitmap!);
                using var xImage = XImage.FromStream(() => new MemoryStream(png));
                gfx.DrawImage(xImage, 0, 0, size.Width, size.Height);
                DrawStrokes(gfx, pageStrokes);
                continue;
            }
            else if (entry.IsImagePage)
            {
                // Added screenshot/image page: image fills the page,
                // ink drawn on top. Missing file -> fill fallback.
                page = output.AddPage();
                page.Width = XUnit.FromPoint(entry.WidthPt);
                page.Height = XUnit.FromPoint(entry.HeightPt);
                using var gfx = XGraphics.FromPdfPage(page);
                string? imagePath = AnnotationStore.PageImagePath(doc.SourcePath, entry);
                if (imagePath != null && File.Exists(imagePath))
                {
                    byte[] png = File.ReadAllBytes(imagePath);
                    using var xImage = XImage.FromStream(() => new MemoryStream(png));
                    gfx.DrawImage(xImage, 0, 0, entry.WidthPt, entry.HeightPt);
                }
                else
                {
                    var (_, fr, fg, fb) = ColorMath.SplitHex(entry.FillColor);
                    gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(255, fr, fg, fb)),
                        0, 0, entry.WidthPt, entry.HeightPt);
                }
                DrawStrokes(gfx, pageStrokes);
                continue;
            }
            else
            {
                // Added blank page: same size, slide-colour fill.
                page = output.AddPage();
                page.Width = XUnit.FromPoint(entry.WidthPt);
                page.Height = XUnit.FromPoint(entry.HeightPt);
                var (_, r, g, b) = ColorMath.SplitHex(entry.FillColor);
                using var gfx = XGraphics.FromPdfPage(page);
                gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(255, r, g, b)),
                    0, 0, entry.WidthPt, entry.HeightPt);
                DrawStrokes(gfx, pageStrokes);
                continue;
            }

            if (pageStrokes.Count == 0) continue;
            using var pageGfx = XGraphics.FromPdfPage(page);
            DrawStrokes(pageGfx, pageStrokes);
        }

        output.Save(outputPath);
    }

    private static void DrawStrokes(XGraphics gfx, IEnumerable<Stroke> strokes)
    {
        foreach (var stroke in strokes)
        {
            if (stroke.Points.Count == 0) continue;
            var (a, r, g, b) = ParseColor(stroke.Color);
            int alpha = (int)Math.Round(a * stroke.EffectiveOpacity);
            var color = XColor.FromArgb(alpha, r, g, b);

            if (stroke.IsShape)
            {
                DrawShapePdf(gfx, stroke, color);
                continue;
            }

            var inkPoints = InkPointsFor(stroke, live: false);
            if (inkPoints.Count == 1)
            {
                double d = Math.Max(1, stroke.Width);
                var brush = new XSolidBrush(color);
                gfx.DrawEllipse(brush, inkPoints[0].X - d / 2, inkPoints[0].Y - d / 2, d, d);
                continue;
            }

            if (!stroke.PressureSensitive)
            {
                var pen = MakePen(color, stroke.Width);
                gfx.DrawLines(pen, inkPoints.Select(p => new XPoint(p.X, p.Y)).ToArray());
            }
            else if (stroke.Profile == InkProfile.Brush)
            {
                // Brush: pointed taper + pressure opacity dynamics,
                // exported exactly as drawn on screen. Base fill at
                // the lightest opacity, then alpha slices on top.
                var outline = InkGeometry.RibbonOutline(
                    inkPoints, stroke.Width, InkProfile.Brush);
                if (outline.Count >= 3)
                {
                    int baseAlpha = (int)Math.Round(
                        alpha * InkGeometry.BrushBaseOpacity);
                    gfx.DrawPolygon(
                        new XSolidBrush(XColor.FromArgb(baseAlpha, r, g, b)),
                        outline.Select(o => new XPoint(o.X, o.Y)).ToArray(),
                        XFillMode.Winding);
                    foreach (var slice in InkGeometry.BrushSlices(
                                 inkPoints, stroke.Width))
                    {
                        int sliceAlpha = (int)Math.Round(alpha *
                            InkGeometry.SliceAlpha(slice.Opacity));
                        if (sliceAlpha <= 0) continue;
                        gfx.DrawPolygon(
                            new XSolidBrush(
                                XColor.FromArgb(sliceAlpha, r, g, b)),
                            slice.Polygon
                                .Select(o => new XPoint(o.X, o.Y)).ToArray(),
                            XFillMode.Winding);
                    }
                }
            }
            else
            {
                // One filled vector ribbon: smooth variable-width ink in
                // the exported PDF, no segment scalloping.
                var outline = InkGeometry.RibbonOutline(
                    inkPoints, stroke.Width, stroke.Profile);
                if (outline.Count >= 3)
                    gfx.DrawPolygon(new XSolidBrush(color),
                        outline.Select(o => new XPoint(o.X, o.Y)).ToArray(),
                        XFillMode.Winding);
            }
        }
    }

    /// <summary>Vector shape drawing for PDF export (line/arrow/rect/ellipse/triangle/axes).</summary>
    private static void DrawShapePdf(XGraphics gfx, Stroke shape, XColor color)
    {
        var pen = MakePen(color, shape.Width);
        if (shape.Kind is ShapeKind.Ellipse or ShapeKind.Circle)
        {
            var (cx, cy, rx, ry) = ShapeGeometry.EllipseParams(shape);
            if (rx > 0 && ry > 0)
                gfx.DrawEllipse(pen, cx - rx, cy - ry, rx * 2, ry * 2);
            return;
        }
        foreach (var seg in ShapeGeometry.Segments(shape))
            gfx.DrawLine(pen, seg.X1, seg.Y1, seg.X2, seg.Y2);
    }

    private static XPen MakePen(XColor color, double width) =>
        new(color, Math.Max(0.25, width)) { LineCap = XLineCap.Round, LineJoin = XLineJoin.Round };

    /// <summary>Exports one sequence page (original or added blank),
    /// composited with its ink, as a PNG at the given DPI.</summary>
    public static void ExportPagePng(OpenDocument doc, PageEntry entry,
        IReadOnlyCollection<Stroke> strokes, string outputPath, int dpi = 200)
    {
        var bitmap = DocumentService.RenderEntry(doc, entry, dpi);
        double pxPerPt = dpi / 72.0;
        int widthPx = Math.Max(1, (int)Math.Round(entry.WidthPt * pxPerPt));
        int heightPx = Math.Max(1, (int)Math.Round(entry.HeightPt * pxPerPt));

        var strokeList = strokes.ToList();
        PageSequence.AssignStrokePageIds(strokeList);

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, widthPx, heightPx));
            dc.DrawImage(bitmap, new Rect(0, 0, widthPx, heightPx));
            foreach (var stroke in PageSequence.StrokesFor(strokeList, entry))
                DrawStrokeWpf(dc, stroke, pxPerPt);
        }

        var target = new RenderTargetBitmap(widthPx, heightPx, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        using var fs = File.Create(outputPath);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        encoder.Save(fs);
    }

    internal static void DrawStrokeWpf(DrawingContext dc, Stroke stroke, double scale,
                                       bool live = false)
    {
        if (stroke.Points.Count == 0) return;
        var (a, r, g, b) = ParseColor(stroke.Color);
        byte alpha = (byte)Math.Round(a * stroke.EffectiveOpacity);
        var brush = new SolidColorBrush(Color.FromArgb(alpha, r, g, b));
        brush.Freeze();

        Point Map(InkPoint p) => new(p.X * scale, p.Y * scale);

        if (stroke.IsShape)
        {
            var shapePen = new Pen(brush, Math.Max(0.25, stroke.Width * scale))
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            shapePen.Freeze();
            if (stroke.Kind is ShapeKind.Ellipse or ShapeKind.Circle)
            {
                var (cx, cy, rx, ry) = ShapeGeometry.EllipseParams(stroke);
                if (rx > 0 && ry > 0)
                    dc.DrawEllipse(null, shapePen, new Point(cx * scale, cy * scale), rx * scale, ry * scale);
            }
            else
            {
                foreach (var seg in ShapeGeometry.Segments(stroke))
                    dc.DrawLine(shapePen, new Point(seg.X1 * scale, seg.Y1 * scale),
                                new Point(seg.X2 * scale, seg.Y2 * scale));
            }
            return;
        }

        var inkPoints = InkPointsFor(stroke, live);
        if (inkPoints.Count == 1)
        {
            double radius = Math.Max(0.5, stroke.Width * scale / 2);
            dc.DrawEllipse(brush, null, Map(inkPoints[0]), radius, radius);
            return;
        }

        if (!stroke.PressureSensitive)
        {
            // True vector curve: quadratic Bézier through segment
            // midpoints, round caps/joins — smooth at any zoom.
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(Map(inkPoints[0]), false, false);
                if (inkPoints.Count == 2)
                {
                    ctx.LineTo(Map(inkPoints[1]), true, false);
                }
                else
                {
                    var curves = new List<Point>();
                    for (int i = 1; i < inkPoints.Count - 1; i++)
                    {
                        curves.Add(Map(inkPoints[i]));
                        curves.Add(new Point(
                            (inkPoints[i].X + inkPoints[i + 1].X) / 2 * scale,
                            (inkPoints[i].Y + inkPoints[i + 1].Y) / 2 * scale));
                    }
                    curves.Add(Map(inkPoints[^1]));
                    ctx.PolyQuadraticBezierTo(curves, true, false);
                }
            }
            geometry.Freeze();
            var pen = new Pen(brush, Math.Max(0.25, stroke.Width * scale))
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            pen.Freeze();
            dc.DrawGeometry(null, pen, geometry);
        }
        else
        {
            // Pressure ink as ONE filled vector ribbon (variable width,
            // tapered ends). Segment-by-segment drawing scalloped the
            // edges wherever width changed — the jagged look.
            // Nonzero (winding) fill: default EvenOdd punched HOLES
            // where the ribbon crossed itself, showing the dark slide
            // through as black blotches in the overlap.
            var outline = InkGeometry.RibbonOutline(
                inkPoints, stroke.Width, stroke.Profile);
            if (outline.Count < 3) return;

            Brush FillBrush(double opacityScale)
            {
                if (opacityScale >= 0.999) return brush;
                var fill = new SolidColorBrush(Color.FromArgb(
                    (byte)Math.Round(alpha * opacityScale), r, g, b));
                fill.Freeze();
                return fill;
            }
            StreamGeometry Polygon(List<(double X, double Y)> pts)
            {
                var geo = new StreamGeometry { FillRule = FillRule.Nonzero };
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(
                        new Point(pts[0].X * scale, pts[0].Y * scale),
                        true, true);
                    ctx.PolyLineTo(pts.Skip(1)
                        .Select(o => new Point(o.X * scale, o.Y * scale))
                        .ToList(), true, false);
                }
                geo.Freeze();
                return geo;
            }

            if (stroke.Profile == InkProfile.Brush && !live)
            {
                // Brush opacity dynamics: base fill at the lightest
                // touch opacity, pressure alpha slices stacked on top
                // (shared edges, no overlap darkening; hairlines show
                // the base hue). Live brush ink uses the incremental
                // slice renderer in PageCanvas instead.
                dc.DrawGeometry(
                    FillBrush(InkGeometry.BrushBaseOpacity), null,
                    Polygon(outline));
                foreach (var slice in InkGeometry.BrushSlices(
                             inkPoints, stroke.Width))
                {
                    double sliceAlpha =
                        InkGeometry.SliceAlpha(slice.Opacity);
                    if (sliceAlpha <= 0.003) continue;
                    dc.DrawGeometry(FillBrush(sliceAlpha), null,
                                    Polygon(slice.Polygon));
                }
            }
            else
            {
                dc.DrawGeometry(brush, null, Polygon(outline));
            }
        }
    }

    internal static (byte A, byte R, byte G, byte B) ParseColor(string hex)
    {
        try
        {
            string h = hex.TrimStart('#');
            if (h.Length == 6) h = "FF" + h;
            return (Convert.ToByte(h[..2], 16), Convert.ToByte(h[2..4], 16),
                    Convert.ToByte(h[4..6], 16), Convert.ToByte(h[6..8], 16));
        }
        catch
        {
            return (255, 220, 38, 38);
        }
    }

    private static byte[] EncodePng(BitmapSource bitmap)
    {
        using var ms = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(ms);
        return ms.ToArray();
    }
}
