namespace AhsAnnotate.Models;

/// <summary>
/// Pure logic for the in-app numeric keypad (go-to-slide): the pad is
/// the primary input on the smartboard — big touch keys, no reliance
/// on the Windows touch keyboard appearing in fullscreen. Headless-
/// testable; the window only renders keys and shows the entry.
/// </summary>
public static class KeypadLogic
{
    /// <summary>Longest entry kept (slide counts never need more).</summary>
    public const int MaxDigits = 6;

    /// <summary>
    /// One digit key. When the pad just opened the entry shows the
    /// current slide and is "fresh": the first digit replaces it
    /// instead of appending (typing 12 on slide 3 means slide 12,
    /// not slide 312). Leading zeros are dropped.
    /// </summary>
    public static (string Entry, bool Fresh) PressDigit(string? entry, bool fresh, char digit)
    {
        if (digit < '0' || digit > '9') return (entry ?? "", fresh);
        string current = fresh ? "" : (entry ?? "");
        if (current == "0") current = "";
        if (current.Length >= MaxDigits) return (current, false);
        return (current + digit, false);
    }

    /// <summary>Backspace key: removes the last digit (a fresh entry
    /// showing the current slide clears in one press).</summary>
    public static (string Entry, bool Fresh) PressBackspace(string? entry, bool fresh)
    {
        if (fresh || string.IsNullOrEmpty(entry)) return ("", false);
        return (entry[..^1], false);
    }

    /// <summary>Clear key: empty entry, ready to type.</summary>
    public static (string Entry, bool Fresh) PressClear() => ("", false);

    /// <summary>
    /// Go key: entry text to a 0-based page index, clamped into
    /// 1..pageCount (typing 999 on a 40-slide deck goes to slide 40,
    /// same as the old go-to box). Null when there is nothing to go to
    /// (empty entry / no pages) — the pad then stays open.
    /// </summary>
    public static int? TargetPage(string? entry, int pageCount)
    {
        if (pageCount <= 0) return null;
        if (!int.TryParse((entry ?? "").Trim(), out int page)) return null;
        return Math.Clamp(page, 1, pageCount) - 1;
    }
}
