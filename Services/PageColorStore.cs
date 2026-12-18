using System.IO;
using AhsAnnotate.Models;

namespace AhsAnnotate.Services;

/// <summary>
/// Persists the teacher's sticky new-page colour across sessions.
/// Null (no file / invalid content) means "no manual colour chosen yet":
/// Add Page then matches the source slide colour, as before.
/// </summary>
public static class PageColorStore
{
    private static string DefaultFile =>
        Path.Combine(AnnotationStore.AppDataDir, "page-color.txt");

    public static string? Load() => Load(DefaultFile);

    public static string? Load(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            return ColorMath.ParseHex(File.ReadAllText(file).Trim());
        }
        catch { return null; }
    }

    public static void Save(string? color) => Save(DefaultFile, color);

    public static void Save(string file, string? color)
    {
        try
        {
            string? canonical = ColorMath.ParseHex(color);
            if (canonical == null)
            {
                if (File.Exists(file)) File.Delete(file);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, canonical);
            File.Move(tmp, file, overwrite: true);
        }
        catch { /* best-effort */ }
    }
}
