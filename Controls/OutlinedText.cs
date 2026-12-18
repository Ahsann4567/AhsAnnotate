using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace AhsAnnotate.Controls;

/// <summary>
/// Bold white digits with a DUAL outline and NO background fill, so the
/// clock keeps high contrast on a slide of ANY colour, not just black
/// or white: an outer white halo separates the digits from saturated
/// or mid-tone backgrounds, a dark outline inside it defines every
/// digit on light backgrounds, and the white fill carries dark ones.
/// Used for the top-right clock overlay.
/// </summary>
public sealed class OutlinedText : FrameworkElement
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(OutlinedText),
            new FrameworkPropertyMetadata("--:--:--",
                FrameworkPropertyMetadataOptions.AffectsMeasure |
                FrameworkPropertyMetadataOptions.AffectsRender));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    private const double FontSize = 19;
    // Pen widths are centred on the glyph edge, so each layer shows
    // roughly half its width outside the previous one.
    private const double HaloThickness = 9.0;    // outer white halo
    private const double OutlineThickness = 5.5; // dark outline inside the halo
    private static readonly Typeface Face = new(
        new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Brush Fill = Brushes.White;
    private static readonly Pen Halo = CreatePen(Colors.White, HaloThickness);
    private static readonly Pen Outline = CreatePen(
        Color.FromRgb(0x0B, 0x12, 0x20), OutlineThickness);

    private static Pen CreatePen(Color color, double thickness)
    {
        var pen = new Pen(new SolidColorBrush(color), thickness)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        pen.Freeze();
        return pen;
    }

    private FormattedText Format()
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        return new FormattedText(Text ?? "", CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, Face, FontSize, Fill, dpi);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var ft = Format();
        double pad = HaloThickness; // room for the outermost layer on every side
        return new Size(ft.WidthIncludingTrailingWhitespace + pad * 2,
                        ft.Height + pad * 2);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var ft = Format();
        double pad = HaloThickness;
        Geometry geometry = ft.BuildGeometry(new Point(pad, pad));
        // Three passes over the same glyph geometry, widest first:
        // white halo, dark outline, white fill. No background fill —
        // only the digits and their outlines are ever painted.
        dc.DrawGeometry(null, Halo, geometry);
        dc.DrawGeometry(null, Outline, geometry);
        dc.DrawGeometry(Fill, null, geometry);
    }
}
