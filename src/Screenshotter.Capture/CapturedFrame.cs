using Screenshotter.Core;

namespace Screenshotter.Capture;

/// <summary>
/// A CPU-side snapshot in 32-bpp BGRA, top-down, tightly packed (<see cref="Stride"/> == Width*4).
/// Alpha is forced opaque (255) — the desktop is opaque and any cursor has been blended in.
/// </summary>
public sealed class CapturedFrame
{
    public required int Width { get; init; }
    public required int Height { get; init; }

    /// <summary>BGRA bytes, top-down, length == Width * Height * 4.</summary>
    public required byte[] Pixels { get; init; }

    /// <summary>Where this frame sits on the virtual desktop (its physical-pixel origin/extent).</summary>
    public required PixelRect VirtualBounds { get; init; }

    public int Stride => Width * 4;

    /// <summary>
    /// Returns a new frame cropped to <paramref name="region"/> (given in absolute virtual-desktop
    /// physical pixels). The region is clamped to this frame's bounds.
    /// </summary>
    public CapturedFrame Crop(PixelRect region)
    {
        PixelRect local = region.Offset(-VirtualBounds.Left, -VirtualBounds.Top)
            .Intersect(new PixelRect(0, 0, Width, Height));
        if (local.IsEmpty)
            throw new ArgumentException("Region does not intersect the captured frame.", nameof(region));

        int w = local.Width, h = local.Height;
        var pixels = new byte[(long)w * h * 4];
        for (int y = 0; y < h; y++)
            Array.Copy(Pixels, ((local.Top + y) * Width + local.Left) * 4, pixels, y * w * 4, w * 4);

        return new CapturedFrame
        {
            Width = w,
            Height = h,
            Pixels = pixels,
            VirtualBounds = local.Offset(VirtualBounds.Left, VirtualBounds.Top),
        };
    }
}
