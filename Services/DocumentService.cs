using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using PDFtoImage;
using SkiaSharp;

namespace AhsAnnotate.Services;

/// <summary>An opened document: a PDF or a single image page. Fully self-contained; no external software is ever required.</summary>
public sealed class OpenDocument
{
    public required string SourcePath { get; init; }
    public required string DisplayName { get; init; }
    public bool IsImage { get; init; }
    public byte[]? PdfBytes { get; init; }
    public BitmapSource? ImageBitmap { get; init; }

    /// <summary>Page sizes in PDF points.</summary>
    public required IReadOnlyList<Size> PageSizes { get; init; }

    public int PageCount => PageSizes.Count;
}

public static class DocumentService
{
    public static readonly string[] PdfExtensions = { ".pdf" };
    public static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" };
    public static bool IsSupported(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return PdfExtensions.Contains(ext) || ImageExtensions.Contains(ext);
    }

    public static OpenDocument OpenPdf(string sourcePath, byte[] pdfBytes, string displayName)
    {
        var sizes = Conversion.GetPageSizes(pdfBytes, password: null)
            .Select(s => new Size(Math.Max(1, s.Width), Math.Max(1, s.Height)))
            .ToList();
        if (sizes.Count == 0)
            throw new InvalidDataException("This PDF has no pages.");
        return new OpenDocument
        {
            SourcePath = sourcePath,
            DisplayName = displayName,
            PdfBytes = pdfBytes,
            PageSizes = sizes
        };
    }

    public static OpenDocument OpenImage(string path)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        frame.Freeze();
        // Treat image pixels as 96-DPI pixels: points = pixels * 72/96.
        var size = new Size(Math.Max(1, frame.PixelWidth * 72.0 / 96.0),
                            Math.Max(1, frame.PixelHeight * 72.0 / 96.0));
        return new OpenDocument
        {
            SourcePath = path,
            DisplayName = Path.GetFileName(path),
            IsImage = true,
            ImageBitmap = frame,
            PageSizes = new[] { size }
        };
    }

    /// <summary>
    /// Renders one page to a frozen BitmapSource at the given DPI.
    /// Safe to call from a background thread (PDFium calls are serialised
    /// inside PDFtoImage).
    /// </summary>
    public static BitmapSource RenderPage(OpenDocument doc, int page, int dpi)
    {
        if (doc.IsImage)
            return doc.ImageBitmap!;

        using SKBitmap bitmap = Conversion.ToImage(doc.PdfBytes!, page, password: null,
            new RenderOptions(Dpi: Math.Clamp(dpi, 36, 600), WithAnnotations: true, WithFormFill: true));
        return ToBitmapSource(bitmap);
    }

    public static BitmapSource ToBitmapSource(SKBitmap bitmap)
    {
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 92);
        using var ms = new MemoryStream(data.ToArray());
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = ms;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
