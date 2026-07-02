using System.Text.Json;
using System.Text.Json.Serialization;
using Screenshotter.Core;
using Screenshotter.Editor;
using Screenshotter.Recording;

namespace Screenshotter.App;

/// <summary>A global hotkey: RegisterHotKey-style modifiers (MOD_* bits) + virtual-key code.</summary>
public sealed class HotkeyBinding
{
    public bool Enabled { get; set; }
    public uint Modifiers { get; set; }
    public uint Vk { get; set; }

    public HotkeyBinding() { }
    public HotkeyBinding(bool enabled, uint modifiers, uint vk) { Enabled = enabled; Modifiers = modifiers; Vk = vk; }
}

/// <summary>
/// Persisted user settings (JSON at %APPDATA%\Kapture\settings.json), edited via the in-app Settings
/// window. Loaded at startup; the default hotkeys mirror ShareX's out-of-the-box Print Screen bindings.
/// </summary>
public sealed class AppSettings
{
    // RegisterHotKey modifier bits.
    private const uint Ctrl = 0x0002, Alt = 0x0001, Shift = 0x0004;
    private const uint PrintScreen = 0x2C; // VK_SNAPSHOT

    // Defaults mirror ShareX's out-of-the-box hotkeys (all Print Screen based). Kapture's per-monitor
    // capture has no ShareX default, so it ships disabled (Ctrl+Shift+PrintScreen if the user enables it).
    public HotkeyBinding RegionHotkey { get; set; } = new(true, Ctrl, PrintScreen);            // Ctrl + PrintScreen
    public HotkeyBinding FullscreenHotkey { get; set; } = new(true, 0, PrintScreen);           // PrintScreen
    public HotkeyBinding ActiveWindowHotkey { get; set; } = new(true, Alt, PrintScreen);       // Alt + PrintScreen
    public HotkeyBinding MonitorHotkey { get; set; } = new(false, Ctrl | Shift, PrintScreen);  // (no ShareX default)
    public HotkeyBinding RecordHotkey { get; set; } = new(true, Shift, PrintScreen);           // Shift + PrintScreen

    public int RecordFps { get; set; } = 30;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public VideoFormat RecordFormat { get; set; } = VideoFormat.Mp4;

    public bool RecordSystemAudio { get; set; } = true;
    public bool RecordMicrophone { get; set; } = false;

    public string OutputFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Kapture");

    public string NamePattern { get; set; } = "Screenshot_%y-%mo-%d_%h-%mi-%s";

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ImageFileFormat ImageFormat { get; set; } = ImageFileFormat.Png;

    public int JpegQuality { get; set; } = 90;

    public bool CopyToClipboard { get; set; } = true;
    public bool SaveToFile { get; set; } = true;
    public bool ShowInExplorer { get; set; } = false;
    public bool ShowNotification { get; set; } = true;

    // --- Overlay chrome ---
    public bool ShowCrosshair { get; set; } = true;
    public bool ShowMagnifier { get; set; } = true;
    public int MagnifierZoom { get; set; } = 8;
    public int MagnifierSize { get; set; } = 10;          // half-extent, source pixels
    public float DimOpacity { get; set; } = 0.45f;
    public string AccentColor { get; set; } = "#33A6FF";
    public float ToolbarScale { get; set; } = 1f;         // extra multiplier on the DPI scale

    // --- Annotation defaults ---
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public EditorTool DefaultTool { get; set; } = EditorTool.Region;
    public string DefaultColor { get; set; } = "#ED2938";
    public float DefaultStrokeWidth { get; set; } = 4f;
    public string DefaultFontFamily { get; set; } = "Segoe UI";
    public float DefaultFontSize { get; set; } = 32f;
    public bool DefaultBold { get; set; } = false;
    public bool DefaultItalic { get; set; } = false;
    public float StepBadgeRadius { get; set; } = 22f;
    public float RedactionBrushWidth { get; set; } = 44f;
    public float HighlighterOpacity { get; set; } = 0.35f;
    public float SelectionHandleSize { get; set; } = 9f;

    // Lists surfaced only in JSON (awkward in a simple dialog): the colour-popup swatches (8 per row)
    // and the in-overlay font dropdown choices.
    public string[] AnnotationPalette { get; set; } =
    {
        "#E5342C", "#F5811E", "#F6C419", "#8BC34A", "#33B35A", "#16A89B", "#2196F3", "#3F51B5",
        "#673AB7", "#9C27B0", "#E91E63", "#FF6F91", "#795548", "#5D4037", "#0D47A1", "#004D40",
        "#FFFFFF", "#CCCCCC", "#999999", "#666666", "#333333", "#000000", "#1E90FF", "#FFD400",
    };

    public string[] FontChoices { get; set; } =
        { "Segoe UI", "Arial", "Calibri", "Consolas", "Comic Sans MS", "Times New Roman", "Verdana", "Georgia" };

    [JsonIgnore]
    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Kapture", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch
        {
            // Corrupt/unreadable settings fall back to defaults rather than crashing the app.
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
            // Best-effort; failing to persist settings must never break capture.
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
}
