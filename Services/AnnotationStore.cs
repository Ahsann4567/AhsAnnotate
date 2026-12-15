using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AhsAnnotate.Models;

namespace AhsAnnotate.Services;

/// <summary>
/// Autosaves annotations as JSON under %AppData%/AhsAnnotate/annotations/,
/// keyed by the identity (full path + size + last-write time) of the source
/// file, so reopening the same file restores its ink.
/// </summary>
public static class AnnotationStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public static string AppDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AhsAnnotate");

    public static string AnnotationsDir => Path.Combine(AppDataDir, "annotations");

    public static string CacheDir => Path.Combine(AppDataDir, "cache");

    /// <summary>Stable identity hash for a file: path + length + last write time.</summary>
    public static string FileIdentity(string path)
    {
        var info = new FileInfo(path);
        string raw = $"{Path.GetFullPath(path).ToLowerInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash)[..32].ToLowerInvariant();
    }

    private static string PathFor(string sourcePath) =>
        Path.Combine(AnnotationsDir, FileIdentity(sourcePath) + ".json");

    public static List<Stroke> Load(string sourcePath)
    {
        try
        {
            string file = PathFor(sourcePath);
            if (!File.Exists(file)) return new List<Stroke>();
            var doc = JsonSerializer.Deserialize<AnnotationDocument>(File.ReadAllText(file), JsonOptions);
            return doc?.Strokes ?? new List<Stroke>();
        }
        catch
        {
            // A corrupt autosave must never block opening the document.
            return new List<Stroke>();
        }
    }

    public static void Save(string sourcePath, IReadOnlyCollection<Stroke> strokes)
    {
        try
        {
            Directory.CreateDirectory(AnnotationsDir);
            var doc = new AnnotationDocument
            {
                SourcePath = Path.GetFullPath(sourcePath),
                Strokes = strokes.ToList()
            };
            string file = PathFor(sourcePath);
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(doc, JsonOptions));
            File.Move(tmp, file, overwrite: true);
        }
        catch
        {
            // Autosave is best-effort; never crash the app over it.
        }
    }
}
