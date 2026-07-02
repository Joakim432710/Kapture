using Screenshotter.Core;
using Vortice.DXGI;

namespace Screenshotter.Capture;

/// <summary>
/// One attached display output that can be duplicated, together with the data needed to place
/// its captured native-resolution pixels into the composed virtual-desktop image.
/// </summary>
public sealed class DisplayOutput
{
    /// <summary>Index of the owning DXGI adapter (GPU). Multi-GPU rigs have outputs on several adapters.</summary>
    public required int AdapterIndex { get; init; }

    /// <summary>Index of this output on its adapter.</summary>
    public required int OutputIndex { get; init; }

    /// <summary>GDI device name, e.g. "\\.\DISPLAY1". Used to correlate with Win32 HMONITOR later.</summary>
    public required string DeviceName { get; init; }

    /// <summary>Win32 HMONITOR handle for this output.</summary>
    public required nint MonitorHandle { get; init; }

    /// <summary>
    /// The output's position and size on the virtual desktop, in physical pixels. This is the
    /// monitor's NATIVE resolution regardless of its DPI scale (DPI only affects logical sizes).
    /// </summary>
    public required PixelRect DesktopBounds { get; init; }

    /// <summary>Display rotation. Capture must un-rotate to land pixels correctly on the canvas.</summary>
    public required ModeRotation Rotation { get; init; }

    public override string ToString() =>
        $"{DeviceName}  adapter{AdapterIndex}/output{OutputIndex}  {DesktopBounds}  rot={Rotation}";
}
