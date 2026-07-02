namespace Screenshotter.Recording;

/// <summary>Locates the ffmpeg executable: a bundled copy next to the app wins, otherwise PATH.</summary>
public static class FfmpegLocator
{
    public static string Resolve()
    {
        string baseDir = AppContext.BaseDirectory;
        string bundled = Path.Combine(baseDir, "ffmpeg", "ffmpeg.exe");
        if (File.Exists(bundled)) return bundled;
        string flat = Path.Combine(baseDir, "ffmpeg.exe");
        if (File.Exists(flat)) return flat;
        return "ffmpeg"; // resolved from PATH
    }

    public static bool IsAvailable()
    {
        string ff = Resolve();
        if (ff != "ffmpeg") return true;
        try
        {
            string? path = Environment.GetEnvironmentVariable("PATH");
            if (path is null) return false;
            foreach (string dir in path.Split(Path.PathSeparator))
                if (dir.Length > 0 && File.Exists(Path.Combine(dir, "ffmpeg.exe"))) return true;
        }
        catch { /* ignore */ }
        return false;
    }
}
