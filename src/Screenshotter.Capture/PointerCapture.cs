namespace Screenshotter.Capture;

/// <summary>
/// A captured mouse-cursor shape plus its position on the virtual desktop (physical px).
/// <see cref="ShapeType"/> follows DXGI_OUTDUPL_POINTER_SHAPE_TYPE: 1=Monochrome, 2=Color, 4=MaskedColor.
/// </summary>
public sealed record PointerCapture(
    int GlobalX,
    int GlobalY,
    int Width,
    int Height,
    int Pitch,
    int ShapeType,
    byte[] Shape)
{
    public const int Monochrome = 1;
    public const int Color = 2;
    public const int MaskedColor = 4;
}
