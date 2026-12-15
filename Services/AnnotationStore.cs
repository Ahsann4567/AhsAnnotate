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
///
/// Writes are atomic (tmp file + move) and the previous good copy is kept as
/// a .bak sibling; Load falls back to .bak if the main JSON is corrupt, so a
/// crash or power cut mid-save cannot lose earlier annotation work.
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

    public static string PathFor(string sourcePath) => PathFor(AnnotationsDir, sourcePath);

    public static string PathFor(string annotationsDir, string sourcePath) =>
        Path.Combine(annotationsDir, FileIdentity(sourcePath) + ".json");

    public static List<Stroke> Load(string sourcePath) => Load(AnnotationsDir, sourcePath);

    public static List<Stroke> Load(string annotationsDir, string sourcePath)
    {
        string file;
        try { file = PathFor(annotationsDir, sourcePath); }
        catch { return new List<Stroke>(); }

        foreach (string candidate in new[] { file, file + ".bak" })
        {
            try
            {
                if (!File.Exists(candidate)) continue;
                var doc = JsonSerializer.Deserialize<AnnotationDocument>(File.ReadAllText(candidate), JsonOptions);
                if (doc?.Strokes != null) return Sanitize(doc.Strokes);
            }
            catch
            {
                // Corrupt main copy: fall through to the .bak copy.
            }
        }
        // A corrupt autosave must never block opening the document.
        return new List<Stroke>();
    }

    /// <summary>
    /// Drops null strokes/points and repairs null fields from hand-edited
    /// or partially-written JSON, so rendering can never null-reference.
    /// </summary>
    public static List<Stroke> Sanitize(IEnumerable<Stroke?>? strokes)
    {
        var clean = new List<Stroke>();
        if (strokes == null) return clean;
        foreach (var s in strokes)
        {
            if (s == null) continue;
            s.Color = string.IsNullOrWhiteSpace(s.Color) ? "#FFDC2626" : s.Color;
            s.Points = (s.Points ?? new List<InkPoint>()).Where(p => p != null).ToList();
            clean.Add(s);
        }
        return clean;
    }

    /// <summary>
    /// Cheap badge check for the library list: true when an autosave exists
    /// and contains at least one stroke. Avoids deserialising 500 files.
    /// </summary>
    public static bool HasAnnotations(string sourcePath) => HasAnnotations(AnnotationsDir, sourcePath);

    public static bool HasAnnotations(string annotationsDir, string sourcePath)
    {
        try
        {
            string file = PathFor(annotationsDir, sourcePath);
            foreach (string candidate in new[] { file, file + ".bak" })
            {
                if (!File.Exists(candidate)) continue;
                // Our serializer writes ..."Strokes":[{...}] for non-empty ink.
                string text = File.ReadAllText(candidate);
                if (text.Contains("\"Strokes\":[{", StringComparison.Ordinal)) return true;
            }
        }
        catch { /* badge is best-effort */ }
        return false;
    }

    public static void Save(string sourcePath, IReadOnlyCollection<Stroke> strokes) =>
        Save(AnnotationsDir, sourcePath, strokes);

    public static void Save(string annotationsDir, string sourcePath, IReadOnlyCollection<Stroke> strokes)
    {
        try
        {
            Directory.CreateDirectory(annotationsDir);
            var doc = new AnnotationDocument
            {
                SourcePath = Path.GetFullPath(sourcePath),
                Strokes = Sanitize(strokes)
            };
            string file = PathFor(annotationsDir, sourcePath);
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(doc, JsonOptions));
            // Keep the previous good copy as .bak before replacing it.
            if (File.Exists(file))
                File.Copy(file, file + ".bak", overwrite: true);
            File.Move(tmp, file, overwrite: true);
        }
        catch
        {
            // Autosave is best-effort; never crash the app over it.
        }
    }
}
