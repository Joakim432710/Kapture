namespace Screenshotter.Core;

/// <summary>
/// An axis-aligned rectangle in physical (device) pixels on the Windows virtual desktop.
/// The virtual-desktop origin can be negative (monitors positioned left of / above the primary),
/// so callers must never assume <see cref="Left"/>/<see cref="Top"/> are zero.
/// </summary>
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public static PixelRect FromXywh(int x, int y, int width, int height) =>
        new(x, y, x + width, y + height);

    /// <summary>The smallest rectangle containing both this and <paramref name="other"/>.</summary>
    public PixelRect Union(PixelRect other) => new(
        Math.Min(Left, other.Left), Math.Min(Top, other.Top),
        Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));

    /// <summary>Overlap of the two rectangles; may be empty (check <see cref="IsEmpty"/>).</summary>
    public PixelRect Intersect(PixelRect other) => new(
        Math.Max(Left, other.Left), Math.Max(Top, other.Top),
        Math.Min(Right, other.Right), Math.Min(Bottom, other.Bottom));

    public PixelRect Offset(int dx, int dy) => new(Left + dx, Top + dy, Right + dx, Bottom + dy);

    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;

    public override string ToString() => $"[{Left},{Top} {Width}x{Height}]";
}
