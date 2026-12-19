using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AhsAnnotate.Services;

/// <summary>
/// Windows shell integration for the portable exe: a real Desktop .lnk
/// shortcut and a per-user PDF "Open with" registration (HKCU only, the
/// default PDF app is never stolen). No extra NuGet dependency: the .lnk
/// is written through WScript.Shell COM late binding, the registry
/// through Microsoft.Win32 (inbox with WPF).
/// </summary>
public static class ShellIntegration
{
    public static string ExePath =>
        Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "AhsAnnotate.exe");

    public static string DesktopDir
    {
        get
        {
            string dir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (!string.IsNullOrEmpty(dir)) return dir;
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return string.IsNullOrEmpty(profile) ? AppContext.BaseDirectory
                                                 : Path.Combine(profile, "Desktop");
        }
    }

    public static string ShortcutPath => ShellLogic.ShortcutPath(DesktopDir);

    public static bool ShortcutExists => File.Exists(ShortcutPath);

    /// <summary>
    /// Creates (or repairs) the Desktop shortcut pointing at the current
    /// exe location — correct even when the exe lives in Downloads, and
    /// refreshed if the exe was moved since the shortcut was made.
    /// </summary>
    public static void CreateDesktopShortcut()
    {
        string exe = ExePath;
        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("WScript.Shell is not available.");
        object shell = Activator.CreateInstance(shellType)
            ?? throw new InvalidOperationException("WScript.Shell could not be created.");
        try
        {
            object link = Invoke(shell, "CreateShortcut", ShortcutPath)
                ?? throw new InvalidOperationException("Shortcut object could not be created.");
            try
            {
                Set(link, "TargetPath", exe);
                Set(link, "WorkingDirectory", ShellLogic.WorkingDirectory(exe));
                Set(link, "IconLocation", ShellLogic.ShortcutIconLocation(exe));
                Set(link, "Description", "AhsAnnotate — Your page. Your zoom. Your ink.");
                Invoke(link, "Save");
            }
            finally { try { Marshal.FinalReleaseComObject(link); } catch { /* COM cleanup */ } }
        }
        finally { try { Marshal.FinalReleaseComObject(shell); } catch { /* COM cleanup */ } }
    }

    /// <summary>
    /// Registers AhsAnnotate in the PDF "Open with" list for the current
    /// user (right-click a PDF → Open with → AhsAnnotate). Rewriting the
    /// values also refreshes the path after the exe moves. The user's
    /// default PDF app is left exactly as it was.
    /// </summary>
    public static void RegisterPdfOpenWith()
    {
        string exe = ExePath;
        void SetKey(string keyPath, string name, string value)
        {
            using var key = Registry.CurrentUser.CreateSubKey(keyPath)
                ?? throw new InvalidOperationException(
                    "Registry key could not be created: " + keyPath);
            key.SetValue(name, value);
        }
        SetKey(ShellLogic.ProgIdKey, "", ShellLogic.ProgIdDescription);
        SetKey(ShellLogic.ProgIdIconKey, "", ShellLogic.DefaultIcon(exe));
        SetKey(ShellLogic.ProgIdCommandKey, "", ShellLogic.OpenCommand(exe));
        SetKey(ShellLogic.PdfOpenWithKey, ShellLogic.ProgId, "");
        // .ahsa projects open the same way (double-click / Open with).
        SetKey(ShellLogic.ProjectProgIdKey, "",
               ShellLogic.ProjectProgIdDescription);
        SetKey(ShellLogic.ProjectProgIdIconKey, "",
               ShellLogic.DefaultIcon(exe));
        SetKey(ShellLogic.ProjectProgIdCommandKey, "",
               ShellLogic.OpenCommand(exe));
        SetKey(ShellLogic.ProjectOpenWithKey, ShellLogic.ProjectProgId, "");

        // Tell Explorer the association list changed so "Open with"
        // picks it up without a sign-out.
        SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
    }

    private static object? Invoke(object target, string method, params object[] args) =>
        target.GetType().InvokeMember(method,
            System.Reflection.BindingFlags.InvokeMethod, null, target, args);

    private static void Set(object target, string property, object value) =>
        target.GetType().InvokeMember(property,
            System.Reflection.BindingFlags.SetProperty, null, target, new[] { value });

    private const int SHCNE_ASSOCCHANGED = 0x08000000;
    private const int SHCNF_IDLIST = 0x0000;

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);
}
