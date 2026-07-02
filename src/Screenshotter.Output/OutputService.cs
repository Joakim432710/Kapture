using System.Diagnostics;
using Screenshotter.Capture;
using Screenshotter.Core;

namespace Screenshotter.Output;

public sealed record OutputResult(string? FilePath, bool ClipboardCopied);

/// <summary>
/// Runs the after-capture pipeline: save to file (token-named PNG), copy to the clipboard, and/or
/// reveal in Explorer. Editor-opening and Save-As dialog actions are UI-driven and handled by the
/// app shell; this service owns the headless file/clipboard side so it stays independently testable.
/// </summary>
public sealed class OutputService
{
    public OutputSettings Settings { get; }

    public OutputService(OutputSettings? settings = null) => Settings = settings ?? new OutputSettings();

    public OutputResult Process(CapturedFrame frame, AfterCaptureAction actions, DateTime timestamp,
        ImageFileFormat? format = null, int? jpegQuality = null)
    {
        ImageFileFormat fmt = format ?? Settings.Format;
        int quality = jpegQuality ?? Settings.JpegQuality;

        string? savedPath = null;
        if (actions.HasFlag(AfterCaptureAction.SaveToFile))
        {
            string ext = WicImageEncoder.Extension(fmt);
            savedPath = FileNamePattern.Resolve(Settings.OutputFolder, Settings.NamePattern, ext, timestamp);
            if (fmt == ImageFileFormat.Png)
                PngWriter.Save(frame, savedPath); // RGBA PNG (preserves shaped-region transparency)
            else
                WicImageEncoder.Save(frame, savedPath, fmt, quality);
        }

        bool clipboardCopied = false;
        if (actions.HasFlag(AfterCaptureAction.CopyToClipboard))
            clipboardCopied = ClipboardImage.TryCopy(frame);

        if (actions.HasFlag(AfterCaptureAction.ShowInExplorer) && savedPath is not null)
            ShowInExplorer(savedPath);

        return new OutputResult(savedPath, clipboardCopied);
    }

    private static void ShowInExplorer(string path)
    {
        try
        {
            System.Diagnostics.Process.Start(
                new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch
        {
            // Best-effort; revealing in Explorer never blocks the capture pipeline.
        }
    }
}
