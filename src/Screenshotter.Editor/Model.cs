using System.Numerics;
using Vortice.Mathematics;

namespace Screenshotter.Editor;

/// <summary>A float rectangle in canvas (cropped-image) pixels.</summary>
public readonly record struct RectF(float Left, float Top, float Right, float Bottom)
{
    public float Width => Right - Left;
    public float Height => Bottom - Top;
    public Vector2 Center => new((Left + Right) / 2f, (Top + Bottom) / 2f);

    public static RectF FromCorners(Vector2 a, Vector2 b) =>
        new(MathF.Min(a.X, b.X), MathF.Min(a.Y, b.Y), MathF.Max(a.X, b.X), MathF.Max(a.Y, b.Y));

    public RectF Normalized() =>
        new(MathF.Min(Left, Right), MathF.Min(Top, Bottom), MathF.Max(Left, Right), MathF.Max(Top, Bottom));

    public bool Contains(Vector2 p) => p.X >= Left && p.X <= Right && p.Y >= Top && p.Y <= Bottom;

    public RectF Inflate(float d) => new(Left - d, Top - d, Right + d, Bottom + d);

    public Rect ToRect() => new(Left, Top, Width, Height);
}

/// <summary>A manipulation handle: an id the shape understands and a screen-space (canvas) position.</summary>
public readonly record struct ShapeHandle(int Id, Vector2 Position);

/// <summary>Stroke + optional fill styling for a shape.</summary>
public struct ShapeStyle
{
    public Color4 StrokeColor;
    public float StrokeWidth;
    public Color4? FillColor;

    public static ShapeStyle Default => new()
    {
        StrokeColor = new Color4(0.93f, 0.16f, 0.22f, 1f), // red
        StrokeWidth = 4f,
        FillColor = null,
    };
}

/// <summary>Font settings for the Text tool (separate from stroke styling).</summary>
public struct TextOptions
{
    public string FontFamily;
    public float FontSize;
    public bool Bold;
    public bool Italic;

    public static TextOptions Default => new() { FontFamily = "Segoe UI", FontSize = 32f, Bold = false, Italic = false };
}

/// <summary>The active editing tool. Region defines the capture crop; the rest annotate.</summary>
public enum EditorTool
{
    Region,
    RegionEllipse,
    RegionFreehand,
    Select,
    Rectangle,
    Ellipse,
    Line,
    Arrow,
    Freehand,
    Highlight,
    Step,
    Text,
    Blur,
    Pixelate,
    BlurBrush,
    PixelateBrush,
    ColorPicker,
}
