using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AhsAnnotate.Models;

namespace AhsAnnotate.Controls;

/// <summary>
/// HSV colour wheel: hue around the disc, saturation toward the rim,
/// brightness via the companion slider in the popover. Click/drag picks
/// a colour; the disc bitmap is cached per brightness level.
/// </summary>
public sealed class ColorWheel : FrameworkElement
{
    private const int BitmapSize = 220;
    private WriteableBitmap? _disc;
    private double _discBrightness = -1;

    public double Hue { get; private set; }        // 0..360
    public double Saturation { get; private set; } // 0..1
    public double Brightness { get; private set; } = 1; // 0..1

    /// <summary>Raised while picking (drag) and on release.</summary>
    public event Action<string>? ColorPicked;

    public string CurrentHex
    {
        get
        {
            var (r, g, b) = ColorMath.HsvToRgb(Hue, Saturation, Brightness);
            return ColorMath.ToHex(r, g, b);
        }
    }

    public void SetColor(string hex)
    {
        var (_, r, g, b) = ColorMath.SplitHex(hex);
        var (h, s, v) = ColorMath.RgbToHsv(r, g, b);
        if (s > 0.02) Hue = h; // keep hue for greys/black/white
        Saturation = s;
        Brightness = Math.Max(0.02, v);
        InvalidateVisual();
    }

    public void SetBrightness(double value)
    {
        Brightness = Math.Clamp(value, 0.02, 1);
        InvalidateVisual();
    }

    private double Radius => Math.Min(ActualWidth, ActualHeight) / 2 - 4;
    private Point Center => new(ActualWidth / 2, ActualHeight / 2);

    protected override void OnRender(DrawingContext dc)
    {
        double radius = Radius;
        if (radius <= 4) return;
        var center = Center;

        // Soft shadow + rim for a tactile, 3D feel.
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(80, 0, 0, 0)), null,
            new Point(center.X + 2, center.Y + 5), radius, radius);

        EnsureDisc();
        if (_disc != null)
            dc.DrawImage(_disc, new Rect(center.X - radius, center.Y - radius,
                                         radius * 2, radius * 2));
        dc.DrawEllipse(null,
            new Pen(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), 1.4),
            center, radius, radius);
        // Gloss highlight.
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(36, 255, 255, 255)), null,
            new Point(center.X - radius * 0.34, center.Y - radius * 0.44),
            radius * 0.52, radius * 0.30);

        // Picker knob.
        double rad = Hue * Math.PI / 180;
        var knob = new Point(center.X + Math.Cos(rad) * Saturation * radius,
                             center.Y + Math.Sin(rad) * Saturation * radius);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), null,
            new Point(knob.X + 1.5, knob.Y + 3), 10, 10);
        var (r, g, b) = ColorMath.HsvToRgb(Hue, Saturation, Brightness);
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(r, g, b)),
            new Pen(Brushes.White, 2.6), knob, 10, 10);
    }

    private void EnsureDisc()
    {
        double bucket = Math.Round(Brightness * 40) / 40;
        if (_disc != null && Math.Abs(bucket - _discBrightness) < 0.001) return;
        _discBrightness = bucket;

        var bitmap = new WriteableBitmap(BitmapSize, BitmapSize, 96, 96,
            PixelFormats.Bgra32, null);
        var pixels = new byte[BitmapSize * BitmapSize * 4];
        double half = BitmapSize / 2.0;
        for (int y = 0; y < BitmapSize; y++)
        {
            for (int x = 0; x < BitmapSize; x++)
            {
                double dx = x + 0.5 - half, dy = y + 0.5 - half;
                double dist = Math.Sqrt(dx * dx + dy * dy) / half;
                int i = (y * BitmapSize + x) * 4;
                if (dist > 1)
                {
                    pixels[i + 3] = 0;
                    continue;
                }
                double hue = Math.Atan2(dy, dx) * 180 / Math.PI;
                var (r, g, b) = ColorMath.HsvToRgb(hue, Math.Min(1, dist), bucket);
                // Slight rim shading for depth.
                double shade = dist > 0.92 ? 0.88 : 1.0;
                pixels[i] = (byte)(b * shade);
                pixels[i + 1] = (byte)(g * shade);
                pixels[i + 2] = (byte)(r * shade);
                pixels[i + 3] = (byte)(dist > 0.985 ? 160 : 255);
            }
        }
        bitmap.WritePixels(new Int32Rect(0, 0, BitmapSize, BitmapSize),
            pixels, BitmapSize * 4, 0);
        bitmap.Freeze();
        _disc = bitmap;
    }

    private bool _dragging;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _dragging = true;
        CaptureMouse();
        Pick(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging && e.LeftButton == MouseButtonState.Pressed)
            Pick(e.GetPosition(this));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragging)
        {
            _dragging = false;
            ReleaseMouseCapture();
            ColorPicked?.Invoke(CurrentHex);
        }
        e.Handled = true;
    }

    private void Pick(Point pos)
    {
        var center = Center;
        double dx = pos.X - center.X, dy = pos.Y - center.Y;
        double radius = Math.Max(1, Radius);
        Saturation = Math.Clamp(Math.Sqrt(dx * dx + dy * dy) / radius, 0, 1);
        double hue = Math.Atan2(dy, dx) * 180 / Math.PI;
        Hue = hue < 0 ? hue + 360 : hue;
        InvalidateVisual();
        ColorPicked?.Invoke(CurrentHex);
    }
}
