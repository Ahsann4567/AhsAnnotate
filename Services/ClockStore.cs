using System.IO;

namespace AhsAnnotate.Services;

/// <summary>
/// Persists whether the real-time clock overlay is shown. Default is ON
/// (no file yet); the teacher can turn it off in the top bar before a
/// presentation and the choice survives restarts.
/// </summary>
public static class ClockStore
{
    private static string DefaultFile =>
        Path.Combine(AnnotationStore.AppDataDir, "clock.txt");

    public static bool Load() => Load(DefaultFile);

    public static bool Load(string file)
    {
        try
        {
            if (!File.Exists(file)) return true; // default ON
            string text = File.ReadAllText(file).Trim();
            if (string.Equals(text, "off", StringComparison.OrdinalIgnoreCase))
                return false;
            if (string.Equals(text, "on", StringComparison.OrdinalIgnoreCase))
                return true;
            return true; // corrupt content: fall back to default
        }
        catch { return true; }
    }

    public static void Save(bool enabled) => Save(DefaultFile, enabled);

    public static void Save(string file, bool enabled)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, enabled ? "on" : "off");
            File.Move(tmp, file, overwrite: true);
        }
        catch { /* best-effort */ }
    }
}
