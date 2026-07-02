using System.Diagnostics;
using Screenshotter.Capture;

// Must run before any capture/enumeration so coordinates and textures share one physical-pixel space.
string dpi = DpiAwareness.EnsurePerMonitorV2();

Console.WriteLine("Screenshotter — M0 DXGI Desktop Duplication capture spike");
Console.WriteLine($"DPI awareness: {dpi}");
Console.WriteLine(new string('-', 60));

var engine = new CaptureEngine();

List<DisplayOutput> displays = engine.EnumerateOutputs();
Console.WriteLine($"Enumerated {displays.Count} attached output(s):");
foreach (DisplayOutput d in displays)
    Console.WriteLine("  " + d);
Console.WriteLine();

var sw = Stopwatch.StartNew();
CapturedFrame frame = engine.CaptureVirtualDesktop();
sw.Stop();
Console.WriteLine($"Captured virtual desktop {frame.Width}x{frame.Height} " +
                  $"(origin {frame.VirtualBounds.Left},{frame.VirtualBounds.Top}) in {sw.ElapsedMilliseconds} ms");

string path = Path.Combine(AppContext.BaseDirectory, "virtual-desktop.png");
var sw2 = Stopwatch.StartNew();
PngWriter.Save(frame, path);
sw2.Stop();

long kb = new FileInfo(path).Length / 1024;
Console.WriteLine($"Saved PNG ({kb:N0} KB) in {sw2.ElapsedMilliseconds} ms");
Console.WriteLine("PATH=" + path);
