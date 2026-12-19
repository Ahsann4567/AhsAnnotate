using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace AhsAnnotate.Controls;

/// <summary>
/// Minimal clock digits: plain thin normal text, NO outline/halo and
/// NO background — just the time, like a normal clock readout. The
/// host sets <see cref="TextColor"/> adaptively from the slide colour
/// behind the clock (white on dark, near-black on light) so it stays
/// readable on any colour; mid-tones may enable a subtle 1px shadow.
/// (Class name kept from the earlier outlined design for XAML compat.)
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

    public static readonly DependencyProperty TextColorProperty =
        DependencyProperty.Register(nameof(TextColor), typeof(Color), typeof(OutlinedText),
            new FrameworkPropertyMetadata(Colors.White,
                FrameworkPropertyMetadataOptions.AffectsRender));

    public Color TextColor
    {
        get => (Color)GetValue(TextColorProperty);
        set => SetValue(TextColorProperty, value);
    }

    public static readonly DependencyProperty ShadowProperty =
        DependencyProperty.Register(nameof(Shadow), typeof(bool), typeof(OutlinedText),
            new FrameworkPropertyMetadata(false,
                FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Subtle 1px offset shadow for mid-tone backgrounds only.</summary>
    public bool Shadow
    {
        get => (bool)GetValue(ShadowProperty);
        set => SetValue(ShadowProperty, value);
    }

    private const double FontSize = 18; // +2pt per teacher
    private static readonly Typeface Face = new(
        new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Light, FontStretches.Normal);

    private FormattedText Format(Brush brush)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        return new FormattedText(Text ?? "", CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, Face, FontSize, brush, dpi);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var ft = Format(Brushes.White);
        return new Size(ft.WidthIncludingTrailingWhitespace + 2, ft.Height + 2);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Shadow)
        {
            // Opposite-tone 1px shadow, only for mid-tone backgrounds.
            var shadowBrush = new SolidColorBrush(
                TextColor == Colors.White
                    ? Color.FromArgb(140, 0, 0, 0)
                    : Color.FromArgb(140, 255, 255, 255));
            shadowBrush.Freeze();
            dc.DrawText(Format(shadowBrush), new Point(1, 1));
        }
        var brush = new SolidColorBrush(TextColor);
        brush.Freeze();
        dc.DrawText(Format(brush), new Point(0, 0));
    }
}
