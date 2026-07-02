using Screenshotter.Core;

namespace Screenshotter.Output;

/// <summary>User-configurable output settings (folder, file-name pattern, format).</summary>
public sealed class OutputSettings
{
    public string OutputFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Kapture");

    /// <summary>ShareX-style token pattern. Tokens: %y %mo %d %h %mi %s.</summary>
    public string NamePattern { get; set; } = "Screenshot_%y-%mo-%d_%h-%mi-%s";

    /// <summary>v1 encodes PNG (WIC JPEG/BMP land with the Output service's encoder later).</summary>
    public ImageFileFormat Format { get; set; } = ImageFileFormat.Png;

    public int JpegQuality { get; set; } = 90;
}
