using Screenshotter.Capture;
using Screenshotter.Core;
using Screenshotter.Recording;

DpiAwareness.EnsurePerMonitorV2();

int seconds = args.Length > 0 && int.TryParse(args[0], out int s) ? s : 6;

var engine = new CaptureEngine();
List<DisplayOutput> outs = engine.EnumerateOutputs();
Console.WriteLine($"Outputs: {outs.Count}");

PixelRect mon = outs[0].DesktopBounds;
foreach (DisplayOutput o in outs)
{
    PixelRect b = o.DesktopBounds;
    if (b.Left <= 0 && b.Top <= 0 && b.Right > 0 && b.Bottom > 0) { mon = b; break; }
}

VideoFormat fmt = args.Any(a => a.Equals("gif", StringComparison.OrdinalIgnoreCase)) ? VideoFormat.Gif
               : args.Any(a => a.Equals("webm", StringComparison.OrdinalIgnoreCase)) ? VideoFormat.WebM
               : VideoFormat.Mp4;
string ext = fmt switch { VideoFormat.Gif => "gif", VideoFormat.WebM => "webm", _ => "mp4" };

var region = PixelRect.FromXywh(mon.Left + 80, mon.Top + 80, 1280, 720);
string outPath = Path.Combine(AppContext.BaseDirectory, $"record-test.{ext}");
if (File.Exists(outPath)) File.Delete(outPath);

Console.WriteLine($"ffmpeg: available={FfmpegLocator.IsAvailable()} at '{FfmpegLocator.Resolve()}'");
Console.WriteLine($"Recording {region} @30fps for {seconds}s -> {outPath}");

bool sys = args.Contains("sys", StringComparer.OrdinalIgnoreCase) || args.Contains("audio", StringComparer.OrdinalIgnoreCase);
bool mic = args.Contains("mic", StringComparer.OrdinalIgnoreCase) || args.Contains("audio", StringComparer.OrdinalIgnoreCase);
Console.WriteLine($"audio: system={sys} mic={mic}");

Console.WriteLine($"format: {fmt}");
using var rec = new ScreenRecorder();
rec.Start(new RecordingOptions { Region = region, Fps = 30, Format = fmt, OutputPath = outPath, CaptureSystemAudio = sys, CaptureMicrophone = mic });
Thread.Sleep(seconds * 1000);
string? result = rec.Stop();

if (result is not null)
    Console.WriteLine($"OK: {result} ({new FileInfo(result).Length / 1024} KB)");
else
    Console.WriteLine($"FAILED. error={rec.Error} ffmpeg-last={rec.FfmpegError}");
