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

            var inkPoints = InkSmoothing.Smooth(stroke.Points);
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
            else
            {
                // Segment by segment so stylus pressure can vary the width.
                for (int i = 1; i < inkPoints.Count; i++)
                {
                    var p0 = inkPoints[i - 1];
                    var p1 = inkPoints[i];
                    double width = stroke.Width * (0.6 + 0.8 * Math.Clamp((p0.P + p1.P) / 2, 0, 1));
                    var pen = MakePen(color, width);
                    gfx.DrawLine(pen, p0.X, p0.Y, p1.X, p1.Y);
                }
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

    internal static void DrawStrokeWpf(DrawingContext dc, Stroke stroke, double scale)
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

        var inkPoints = InkSmoothing.Smooth(stroke.Points);
        if (inkPoints.Count == 1)
        {
            double radius = Math.Max(0.5, stroke.Width * scale / 2);
            dc.DrawEllipse(brush, null, Map(inkPoints[0]), radius, radius);
            return;
        }

        if (!stroke.PressureSensitive)
        {
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(Map(inkPoints[0]), false, false);
                ctx.PolyLineTo(inkPoints.Skip(1).Select(Map).ToList(), true, false);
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
            for (int i = 1; i < inkPoints.Count; i++)
            {
                var p0 = inkPoints[i - 1];
                var p1 = inkPoints[i];
                double width = stroke.Width * scale * (0.6 + 0.8 * Math.Clamp((p0.P + p1.P) / 2, 0, 1));
                var pen = new Pen(brush, Math.Max(0.25, width))
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
                dc.DrawLine(pen, Map(p0), Map(p1));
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
