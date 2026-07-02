using System.Drawing;
using System.Drawing.Drawing2D;

namespace Screenshotter.App;

/// <summary>Dark-theme palette for the settings window. Mirrors the Direct2D toolbar 1:1: translucent
/// overlays are stored as real ARGB and painted OVER the panel colour (never pre-baked to opaque), so
/// the two surfaces cannot drift. Colour tokens map directly to OverlayWindow.CreateResources.</summary>
internal static class Theme
{
    // Solid surfaces.
    public static readonly Color FormBg = Rgb(0x17181B);   // one notch under the panel
    public static readonly Color RailBg = Rgb(0x1B1D21);
    public static readonly Color PanelBg = Rgb(0x1F2126);   // == _barBrush
    public static readonly Color FieldFill = Rgb(0x232529); // input wells

    // Overlay alphas - paint OVER PanelBg / RailBg.
    public static readonly Color Hairline = Color.FromArgb(23, 255, 255, 255);  // white@9%  == _barBorder
    public static readonly Color Separator = Color.FromArgb(28, 255, 255, 255); // white@11% == _sepBrush
    public static readonly Color Hover = Color.FromArgb(28, 255, 255, 255);     // white@11% == _btnHover
    public static readonly Color HoverSoft = Color.FromArgb(15, 255, 255, 255); // white@6%
    public static readonly Color SelStrong = Color.FromArgb(87, 56, 140, 250);  // accent@34% == _btnActiveBg
    public static readonly Color SelSoft = Color.FromArgb(41, 56, 140, 250);    // accent@16%
    public static readonly Color SliderTrack = Color.FromArgb(51, 255, 255, 255); // white@20% == _sliderTrack
    public static readonly Color TrackOff = Color.FromArgb(36, 255, 255, 255);    // toggle off track
    public static readonly Color FieldBorder = Color.FromArgb(26, 255, 255, 255); // white@10%
    public static readonly Color SwatchRing = Color.FromArgb(51, 255, 255, 255);  // white@20%

    // Accents (solid).
    public static readonly Color Accent = Rgb(0x4D9EFF);        // == _sliderFill
    public static readonly Color AccentHover = Rgb(0x5AA6FF);
    public static readonly Color AccentPressed = Rgb(0x3E8EEF);
    public static readonly Color AccentFocus = Rgb(0x33A6FF);   // focus rings / region accent

    // Text.
    public static readonly Color TextPrimary = Rgb(0xF2F2F7);   // == _textBrush
    public static readonly Color TextNormal = Rgb(0xDEE0E8);    // == _icon
    public static readonly Color TextMuted = Rgb(0x8A8F9C);
    public static readonly Color TextDisabled = Rgb(0x6B6F7A);
    public static readonly Color NavIdle = Rgb(0xAEB2BE);

    public static Color Rgb(int rgb) => Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);

    /// <summary>Blends <paramref name="over"/> (with its alpha) on top of the opaque <paramref name="baseColor"/>.</summary>
    public static Color On(Color baseColor, Color over)
    {
        float a = over.A / 255f;
        return Color.FromArgb(255,
            (int)(over.R * a + baseColor.R * (1 - a)),
            (int)(over.G * a + baseColor.G * (1 - a)),
            (int)(over.B * a + baseColor.B * (1 - a)));
    }

    public static Color Dim(Color c, float factor = 0.45f) =>
        Color.FromArgb((int)(c.A * factor), c.R, c.G, c.B);

    public static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2f;
        if (d <= 0 || r.Width <= 0 || r.Height <= 0) { p.AddRectangle(r); p.CloseFigure(); return p; }
        d = Math.Min(d, Math.Min(r.Width, r.Height));
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
