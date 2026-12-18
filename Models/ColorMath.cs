namespace AhsAnnotate.Models;

/// <summary>
/// Pure colour maths (no WPF): HSV &lt;-&gt; RGB for the colour wheel, hex
/// parsing/formatting, dominant page-background detection from raw BGRA
/// pixels, and the recent-colours list rule. Headless-testable.
/// </summary>
public static class ColorMath
{
    /// <summary>HSV (h 0..360, s/v 0..1) to RGB bytes.</summary>
    public static (byte R, byte G, byte B) HsvToRgb(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        s = Math.Clamp(s, 0, 1);
        v = Math.Clamp(v, 0, 1);
        double c = v * s;
        double x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        double m = v - c;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };
        return ((byte)Math.Round((r + m) * 255),
                (byte)Math.Round((g + m) * 255),
                (byte)Math.Round((b + m) * 255));
    }

    /// <summary>RGB bytes to HSV (h 0..360, s/v 0..1).</summary>
    public static (double H, double S, double V) RgbToHsv(byte r8, byte g8, byte b8)
    {
        double r = r8 / 255.0, g = g8 / 255.0, b = b8 / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double d = max - min;
        double h = 0;
        if (d > 1e-9)
        {
            if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * ((b - r) / d + 2);
            else h = 60 * ((r - g) / d + 4);
        }
        if (h < 0) h += 360;
        double s = max <= 1e-9 ? 0 : d / max;
        return (h, s, max);
    }

    public static string ToHex(byte r, byte g, byte b) => $"#FF{r:X2}{g:X2}{b:X2}";

    /// <summary>Parses #RGB, #RRGGBB, #AARRGGBB (with or without #).
    /// Returns canonical #AARRGGBB, or null when malformed.</summary>
    public static string? ParseHex(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string h = text.Trim().TrimStart('#').ToUpperInvariant();
        if (h.Length is not (3 or 6 or 8) || h.Any(c => !Uri.IsHexDigit(c)))
            return null;
        return h.Length switch
        {
            3 => $"#FF{Expand(h[0])}{Expand(h[1])}{Expand(h[2])}",
            6 => "#FF" + h,
            _ => "#" + h
        };

        static string Expand(char c) => new(c, 2);
    }

    /// <summary>Splits a canonical #AARRGGBB (or #RRGGBB) into bytes.</summary>
    public static (byte A, byte R, byte G, byte B) SplitHex(string? hex)
    {
        string? canonical = ParseHex(hex);
        if (canonical == null) return (255, 220, 38, 38);
        string h = canonical[1..];
        return (Convert.ToByte(h[..2], 16), Convert.ToByte(h[2..4], 16),
                Convert.ToByte(h[4..6], 16), Convert.ToByte(h[6..8], 16));
    }

    /// <summary>
    /// Dominant background colour of a rendered page: samples the border
    /// ring of BGRA pixels (corners/edges are almost always slide
    /// background, not content), quantizes to 16-step buckets, takes the
    /// winning bucket's average. White/black/custom slide colours are
    /// detected faithfully. Falls back to white on empty input.
    /// </summary>
    public static string DominantBorderColor(byte[]? bgra, int width, int height, int stride)
    {
        if (bgra == null || width <= 0 || height <= 0 || stride < width * 4)
            return "#FFFFFFFF";

        var buckets = new Dictionary<int, (long Count, long R, long G, long B)>();
        int ring = Math.Max(2, Math.Min(width, height) / 40); // ~2.5% border
        int step = Math.Max(1, Math.Min(width, height) / 220);

        void Sample(int x, int y)
        {
            int i = y * stride + x * 4;
            if (i < 0 || i + 2 >= bgra.Length) return;
            byte b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
            int key = ((r >> 4) << 8) | ((g >> 4) << 4) | (b >> 4);
            buckets.TryGetValue(key, out var acc);
            buckets[key] = (acc.Count + 1, acc.R + r, acc.G + g, acc.B + b);
        }

        for (int x = 0; x < width; x += step)
            for (int y = 0; y < ring; y += step) { Sample(x, y); Sample(x, height - 1 - y); }
        for (int y = 0; y < height; y += step)
            for (int x = 0; x < ring; x += step) { Sample(x, y); Sample(width - 1 - x, y); }

        if (buckets.Count == 0) return "#FFFFFFFF";
        var best = buckets.Values.MaxBy(v => v.Count);
        return ToHex((byte)(best.R / best.Count),
                     (byte)(best.G / best.Count),
                     (byte)(best.B / best.Count));
    }

    /// <summary>
    /// Sticky page-colour rule: once the teacher picks a colour for new
    /// pages it wins for every subsequent Add Page until changed again;
    /// before any manual pick, the source slide's colour is used.
    /// </summary>
    public static string ResolvePageFill(string? stickyColor, string? sourceColor) =>
        ParseHex(stickyColor) ?? ParseHex(sourceColor) ?? "#FFFFFFFF";

    /// <summary>Recent-colours rule: newest first, de-duplicated
    /// (case-insensitive), capped. Returns a new list.</summary>
    public static List<string> PushRecent(IEnumerable<string>? recent, string color, int cap = 12)
    {
        var list = new List<string>();
        string? canonical = ParseHex(color);
        if (canonical != null) list.Add(canonical);
        if (recent != null)
            foreach (string c in recent)
            {
                string? parsed = ParseHex(c);
                if (parsed == null) continue;
                if (list.Any(x => string.Equals(x, parsed, StringComparison.OrdinalIgnoreCase)))
                    continue;
                list.Add(parsed);
                if (list.Count >= cap) break;
            }
        return list.Take(cap).ToList();
    }
}
