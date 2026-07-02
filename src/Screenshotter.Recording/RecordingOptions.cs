using Screenshotter.Core;

namespace Screenshotter.Recording;

public enum VideoFormat { Mp4, Gif, WebM }

/// <summary>A single recording request. Region is in virtual-desktop pixels; it is clamped to the
/// monitor that contains it. Phase 1 is video-only; audio fields land in phase 3.</summary>
public sealed class RecordingOptions
{
    public PixelRect Region { get; init; }
    public int Fps { get; init; } = 30;
    public VideoFormat Format { get; init; } = VideoFormat.Mp4;
    public string OutputPath { get; init; } = "";

    // Phase 3.
    public bool CaptureSystemAudio { get; init; }
    public bool CaptureMicrophone { get; init; }
}
