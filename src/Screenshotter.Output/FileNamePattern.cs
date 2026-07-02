namespace Screenshotter.Output;

/// <summary>Expands ShareX-style file-name token patterns and resolves a collision-free path.</summary>
public static class FileNamePattern
{
    /// <summary>Expands the supported date/time tokens against <paramref name="timestamp"/>.</summary>
    public static string Expand(string pattern, DateTime timestamp) => pattern
        .Replace("%yy", timestamp.ToString("yy"))
        .Replace("%y", timestamp.ToString("yyyy"))
        .Replace("%mo", timestamp.ToString("MM"))
        .Replace("%mi", timestamp.ToString("mm"))
        .Replace("%d", timestamp.ToString("dd"))
        .Replace("%h", timestamp.ToString("HH"))
        .Replace("%s", timestamp.ToString("ss"));

    /// <summary>
    /// Ensures the folder exists and returns a non-colliding absolute path
    /// (appends _1, _2, … if the expanded name already exists).
    /// </summary>
    public static string Resolve(string folder, string pattern, string extension, DateTime timestamp)
    {
        Directory.CreateDirectory(folder);
        string baseName = Expand(pattern, timestamp);
        string path = Path.Combine(folder, $"{baseName}.{extension}");
        for (int n = 1; File.Exists(path); n++)
            path = Path.Combine(folder, $"{baseName}_{n}.{extension}");
        return path;
    }
}
