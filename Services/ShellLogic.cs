using System.IO;

namespace AhsAnnotate.Services;

/// <summary>
/// Pure shell-integration logic (no Windows APIs, headless-testable):
/// shortcut naming, the one-time offer rule, and the exact registry
/// values used for the per-user PDF "Open with" registration.
/// </summary>
public static class ShellLogic
{
    public const string ShortcutName = "AnyInk.lnk";
    public const string ProgId = "AnyInk.PDF";
    public const string ProgIdDescription = "PDF document (AnyInk)";
    public const string OfferFlagFileName = "shortcut-offered.txt";

    // HKCU-relative registry paths. Current user only; the default PDF
    // app is never touched — AnyInk only joins "Open with".
    public const string ProgIdKey = @"Software\Classes\" + ProgId;
    public const string ProgIdIconKey = ProgIdKey + @"\DefaultIcon";
    public const string ProgIdCommandKey = ProgIdKey + @"\shell\open\command";
    public const string PdfOpenWithKey = @"Software\Classes\.pdf\OpenWithProgids";

    // .anyink project "Open with" (same per-user pattern as PDF; the
    // default app, if any, is never stolen). Legacy .ahsa projects
    // register under the same ProgId so old files still open.
    public const string ProjectProgId = "AnyInk.Project";
    public const string ProjectProgIdDescription =
        "AnyInk project (editable annotations)";
    public const string ProjectProgIdKey =
        @"Software\Classes\" + ProjectProgId;
    public const string ProjectProgIdIconKey = ProjectProgIdKey + @"\DefaultIcon";
    public const string ProjectProgIdCommandKey =
        ProjectProgIdKey + @"\shell\open\command";
    public const string ProjectOpenWithKey =
        @"Software\Classes\.anyink\OpenWithProgids";
    public const string LegacyProjectOpenWithKey =
        @"Software\Classes\.ahsa\OpenWithProgids";

    // File-type icons shipped in the exe and extracted beside the
    // app data on registration: PDF files show a bold "PDF" page in
    // AnyInk style, projects an "INK" page — recognisable at a glance.
    public const string PdfIconFileName = "pdf.ico";
    public const string ProjectIconFileName = "project.ico";

    public static string IconPath(string appDataDir, string fileName) =>
        Path.Combine(appDataDir, "icons", fileName);

    /// <summary>DefaultIcon value for a standalone .ico file.</summary>
    public static string IconFileValue(string iconPath) =>
        $"\"{iconPath}\",0";

    public static string ShortcutPath(string desktopDir) =>
        Path.Combine(desktopDir, ShortcutName);

    public static string OfferFlagPath(string appDataDir) =>
        Path.Combine(appDataDir, OfferFlagFileName);

    /// <summary>Offer the desktop shortcut once: only when we have never
    /// offered before and no shortcut exists yet.</summary>
    public static bool ShouldOfferShortcut(bool offerFlagExists, bool shortcutExists) =>
        !offerFlagExists && !shortcutExists;

    /// <summary>shell\open\command value: quoted exe + quoted %1 so paths
    /// with spaces (Downloads, user folders) open correctly.</summary>
    public static string OpenCommand(string exePath) => $"\"{exePath}\" \"%1\"";

    /// <summary>DefaultIcon value: the exe's own embedded icon.</summary>
    public static string DefaultIcon(string exePath) => $"\"{exePath}\",0";

    /// <summary>IconLocation for the .lnk, same embedded icon.</summary>
    public static string ShortcutIconLocation(string exePath) => exePath + ",0";

    public static string WorkingDirectory(string exePath)
    {
        int cut = exePath.LastIndexOfAny(new[] { '\\', '/' });
        return cut > 0 ? exePath[..cut] : "";
    }
}
