namespace Screenshotter.Output;

/// <summary>
/// The after-capture pipeline as a bit set, so "clipboard only", "file only", and "file + clipboard"
/// are just flag combinations. Executed in a fixed order: edit → save → clipboard.
/// </summary>
[Flags]
public enum AfterCaptureAction
{
    None = 0,
    OpenEditor = 1 << 0,
    CopyToClipboard = 1 << 1,
    SaveToFile = 1 << 2,
    SaveAsDialog = 1 << 3,
    CopyFilePath = 1 << 4,
    ShowInExplorer = 1 << 5,

    /// <summary>Confirmed default for region capture: open the editor, then copy AND save.</summary>
    DefaultRegion = OpenEditor | CopyToClipboard | SaveToFile,
}
