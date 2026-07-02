using Screenshotter.Core;
using Screenshotter.Editor;
using Vortice.Mathematics;

namespace Screenshotter.Overlay;

/// <summary>Appearance + default-state knobs the capture overlay reads at construction. The app maps
/// its persisted <c>AppSettings</c> into one of these; defaults here match the historical behaviour.</summary>
public sealed class OverlayOptions
{
    // Chrome.
    public bool ShowCrosshair = true;
    public bool ShowMagnifier = true;
    public int MagnifierZoom = 8;
    public int MagnifierSourceHalf = 10;
    public float DimOpacity = 0.45f;
    public Color4 AccentColor = new(0.20f, 0.65f, 1f, 1f);
    public float ToolbarScale = 1f;

    // Default annotation state.
    public EditorTool DefaultTool = EditorTool.Region;
    public Color4 DefaultColor = new(0.93f, 0.16f, 0.22f, 1f);
    public float DefaultStrokeWidth = 4f;
    public TextOptions DefaultText = TextOptions.Default;

    // Annotation tunables.
    public float HandleSize = 9f;
    public float StepRadius = 22f;
    public float RedactionBrushWidth = 44f;
    public float HighlighterOpacity = 0.35f;
    public Color4[] Palette = DefaultPalette();
    public string[] FontFamilies =
        { "Segoe UI", "Arial", "Calibri", "Consolas", "Comic Sans MS", "Times New Roman", "Verdana", "Georgia" };

    // Output (chosen on the toolbar, seeded from settings).
    public ImageFileFormat Format = ImageFileFormat.Png;
    public int JpegQuality = 90;

    /// <summary>Region-pick mode: no toolbar/annotation, just a rubber-band rectangle. Releasing the
    /// drag closes the overlay and exposes the chosen rectangle via <c>OverlayWindow.PickedRegion</c>
    /// (used by the recorder to choose a capture area).</summary>
    public bool RegionPickOnly;

    /// <summary>In <see cref="RegionPickOnly"/> mode, also show a small top-centre toolbar to toggle
    /// system audio / mic before the drag starts. The chosen states are read back from
    /// <c>OverlayWindow.RecordSystemAudio</c> / <c>RecordMicrophone</c>.</summary>
    public bool RecordSetup;
    public bool RecordSystemAudio = true;
    public bool RecordMicrophone;
    public int RecordFps = 30;
    public int RecordFormatIndex; // 0=MP4, 1=GIF, 2=WebM (matches Recording.VideoFormat order)

    private static Color4 Rgb(int r, int g, int b) => new(r / 255f, g / 255f, b / 255f, 1f);

    // The colour-popup swatches (8 per row).
    public static Color4[] DefaultPalette() => new[]
    {
        Rgb(229, 52, 44), Rgb(245, 129, 30), Rgb(246, 196, 25), Rgb(139, 195, 74), Rgb(51, 179, 90), Rgb(22, 168, 155), Rgb(33, 150, 243), Rgb(63, 81, 181),
        Rgb(103, 58, 183), Rgb(156, 39, 176), Rgb(233, 30, 99), Rgb(255, 111, 145), Rgb(121, 85, 72), Rgb(93, 64, 55), Rgb(13, 71, 161), Rgb(0, 77, 64),
        Rgb(255, 255, 255), Rgb(204, 204, 204), Rgb(153, 153, 153), Rgb(102, 102, 102), Rgb(51, 51, 51), Rgb(0, 0, 0), Rgb(30, 144, 255), Rgb(255, 212, 0),
    };

    /// <summary>Parses "#RRGGBB" / "#RRGGBBAA" (returns <paramref name="fallback"/> on anything invalid).</summary>
    public static Color4 ParseColor(string? hex, Color4 fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        string s = hex.Trim().TrimStart('#');
        try
        {
            if (s.Length is 6 or 8)
            {
                int r = Convert.ToInt32(s.Substring(0, 2), 16);
                int g = Convert.ToInt32(s.Substring(2, 2), 16);
                int b = Convert.ToInt32(s.Substring(4, 2), 16);
                int a = s.Length == 8 ? Convert.ToInt32(s.Substring(6, 2), 16) : 255;
                return new Color4(r / 255f, g / 255f, b / 255f, a / 255f);
            }
        }
        catch { /* fall through to fallback */ }
        return fallback;
    }

    public static string ToHex(Color4 c) =>
        $"#{(int)MathF.Round(c.R * 255):X2}{(int)MathF.Round(c.G * 255):X2}{(int)MathF.Round(c.B * 255):X2}";
}
