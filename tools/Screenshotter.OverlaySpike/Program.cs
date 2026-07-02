using System.Diagnostics;
using System.Numerics;
using Screenshotter.Capture;
using Screenshotter.Core;
using Screenshotter.Editor;
using Screenshotter.Output;
using Screenshotter.Overlay;
using Screenshotter.OverlaySpike;
using Vortice.Direct2D1;
using Vortice.Mathematics;

DpiAwareness.EnsurePerMonitorV2();

bool live = args.Contains("live", StringComparer.OrdinalIgnoreCase);
Console.WriteLine("Screenshotter — overlay/editor spike");
Console.WriteLine(new string('-', 60));

var engine = new CaptureEngine();
var sw = Stopwatch.StartNew();
CapturedFrame frame = engine.CaptureVirtualDesktop();
Console.WriteLine($"Captured {frame.Width}x{frame.Height} ({frame.VirtualBounds}) in {sw.ElapsedMilliseconds} ms");

if (args.Contains("output", StringComparer.OrdinalIgnoreCase))
{
    // Output-service test: crop a center region, then save to file AND copy to the clipboard.
    PixelRect vb = frame.VirtualBounds;
    CapturedFrame region = frame.Crop(
        PixelRect.FromXywh(vb.Left + frame.Width / 2 - 640, vb.Top + frame.Height / 2 - 360, 1280, 720));

    var output = new OutputService();
    OutputResult result = output.Process(
        region, AfterCaptureAction.CopyToClipboard | AfterCaptureAction.SaveToFile, DateTime.Now);

    Console.WriteLine($"Saved file: {result.FilePath}");
    Console.WriteLine($"Clipboard copied: {result.ClipboardCopied}");
    Console.WriteLine($"Clipboard image available now: {ClipboardImage.IsImageAvailable()}");

    // Verify the WIC encoder for JPEG + BMP.
    string jpg = Path.Combine(AppContext.BaseDirectory, "wic-test.jpg");
    WicImageEncoder.Save(region, jpg, ImageFileFormat.Jpeg);
    string bmp = Path.Combine(AppContext.BaseDirectory, "wic-test.bmp");
    WicImageEncoder.Save(region, bmp, ImageFileFormat.Bmp);
    Console.WriteLine($"WIC JPEG {new FileInfo(jpg).Length / 1024} KB, BMP {new FileInfo(bmp).Length / 1024} KB");
    Console.WriteLine("PATH=" + jpg);
    return;
}

using var d2d = new Direct2DContext();

if (args.Contains("region", StringComparer.OrdinalIgnoreCase))
{
    // Masked-flatten test: capture an ELLIPSE region with transparency outside the shape.
    using var snap = d2d.CreateSnapshotBitmap(frame);
    int W = frame.Width, H = frame.Height;
    var region = new RegionSelection(RegionKind.Ellipse, new Vector2(W / 2f - 350, H / 2f - 250));
    region.DragTo(new Vector2(W / 2f + 350, H / 2f + 250));
    RectF rb = region.Bounds;
    int rx = (int)rb.Left, ry = (int)rb.Top, rw = (int)rb.Width, rh = (int)rb.Height;

    var (tex, target) = d2d.CreateOffscreenTarget(rw, rh);
    ID2D1DeviceContext ctx = d2d.Context;
    using ID2D1Geometry geom = region.CreateGeometry(ctx.Factory);
    ctx.Target = target;
    ctx.BeginDraw();
    ctx.Clear(new Color4(0f, 0f, 0f, 0f));
    ctx.Transform = Matrix3x2.CreateTranslation(-rx, -ry);
    ctx.PushLayer(new LayerParameters
    {
        ContentBounds = new Vortice.RawRectF(rb.Left, rb.Top, rb.Right, rb.Bottom),
        GeometricMask = geom,
        MaskAntialiasMode = AntialiasMode.PerPrimitive,
        MaskTransform = Matrix3x2.Identity,
        Opacity = 1f,
    }, null);
    ctx.DrawBitmap(snap, new Rect(0, 0, W, H), 1f, BitmapInterpolationMode.Linear, new Rect(0, 0, W, H));
    ctx.PopLayer();
    ctx.EndDraw();
    ctx.Target = null;

    CapturedFrame regionFrame = d2d.ReadbackToFrame(tex, PixelRect.FromXywh(rx, ry, rw, rh));
    string regionPath = Path.Combine(AppContext.BaseDirectory, "region-ellipse.png");
    PngWriter.Save(regionFrame, regionPath);
    Console.WriteLine("PATH=" + regionPath);
    target.Dispose();
    tex.Dispose();
    return;
}

if (args.Contains("shapes", StringComparer.OrdinalIgnoreCase))
{
    // Offscreen shape-rendering test: flatten all four shape types over a captured region.
    PixelRect vbb = frame.VirtualBounds;
    CapturedFrame region = frame.Crop(PixelRect.FromXywh(vbb.Left + frame.Width / 2 - 500, vbb.Top + frame.Height / 2 - 350, 1000, 700));
    using var snap = d2d.CreateSnapshotBitmap(region);
    var (shapesTex, shapesTarget) = d2d.CreateOffscreenTarget(region.Width, region.Height);
    d2d.Context.Target = shapesTarget;
    using var shapeBrush = d2d.Context.CreateSolidColorBrush(new Color4(1f, 0f, 0f, 1f));
    var dc = new EditorDrawContext(d2d.Context, shapeBrush, d2d.DWriteFactory) { Background = snap };

    var doc = new ShapeDocument();
    doc.AddShape(new RectangleShape(new RectF(60, 110, 380, 320), ShapeStyle.Default, cornerRadius: 16));
    doc.AddShape(new EllipseShape(new RectF(440, 130, 720, 340), new ShapeStyle { StrokeColor = new Color4(0.2f, 0.7f, 1f, 1f), StrokeWidth = 6 }));
    doc.AddShape(new ArrowShape(new Vector2(120, 420), new Vector2(520, 600), new ShapeStyle { StrokeColor = new Color4(1f, 0.8f, 0.1f, 1f), StrokeWidth = 7 }));
    doc.AddShape(new LineShape(new Vector2(620, 420), new Vector2(940, 640), new ShapeStyle { StrokeColor = new Color4(0.2f, 1f, 0.5f, 1f), StrokeWidth = 5 }));

    var pen = new FreehandShape(new Vector2(120, 560), new ShapeStyle { StrokeColor = new Color4(1f, 0.4f, 0.8f, 1f), StrokeWidth = 5 });
    for (int i = 1; i <= 80; i++) pen.AddPoint(new Vector2(120 + i * 5, 560 + (float)Math.Sin(i * 0.3) * 30));
    doc.AddShape(pen);

    doc.AddShape(new TextShape(new Vector2(70, 40), new ShapeStyle { StrokeColor = new Color4(1f, 1f, 0.25f, 1f), StrokeWidth = 2 }, TextOptions.Default with { FontSize = 44f }) { Text = "Sample annotation text" });

    // Highlighter (translucent marker) + numbered step badges.
    doc.AddShape(new RectangleShape(new RectF(440, 380, 760, 470),
        new ShapeStyle { StrokeColor = new Color4(0, 0, 0, 0), StrokeWidth = 0, FillColor = new Color4(1f, 0.9f, 0.2f, 0.35f) }));
    doc.AddShape(new StepShape(new Vector2(820, 130), 26, 1, new ShapeStyle { StrokeColor = new Color4(0.2f, 0.6f, 1f, 1f) }));
    doc.AddShape(new StepShape(new Vector2(900, 300), 26, 2, new ShapeStyle { StrokeColor = new Color4(0.93f, 0.16f, 0.22f, 1f) }));

    // Redaction effects sampling the background: boxes + freehand brushes.
    doc.AddShape(new BlurShape(new RectF(60, 470, 320, 560)));
    doc.AddShape(new PixelateShape(new RectF(660, 470, 940, 560)));

    var blurBrush = new FreehandBlurShape(new Vector2(80, 200), 44f);
    for (int i = 1; i <= 60; i++) blurBrush.AddPoint(new Vector2(80 + i * 6, 200 + (float)Math.Sin(i * 0.35) * 25));
    doc.AddShape(blurBrush);

    var pixBrush = new FreehandPixelateShape(new Vector2(520, 250), 44f);
    for (int i = 1; i <= 60; i++) pixBrush.AddPoint(new Vector2(520 + i * 6, 250 + (float)Math.Cos(i * 0.35) * 25));
    doc.AddShape(pixBrush);

    d2d.Context.BeginDraw();
    d2d.Context.Transform = Matrix3x2.Identity;
    d2d.Context.DrawBitmap(snap, new Rect(0, 0, region.Width, region.Height), 1f, BitmapInterpolationMode.Linear, new Rect(0, 0, region.Width, region.Height));
    foreach (Shape s in doc.Shapes) s.Render(dc);
    d2d.Context.EndDraw();
    d2d.Context.Target = null;

    CapturedFrame shapesOut = d2d.ReadbackToFrame(shapesTex, region.VirtualBounds);
    string shapesPath = Path.Combine(AppContext.BaseDirectory, "shapes.png");
    PngWriter.Save(shapesOut, shapesPath);
    Console.WriteLine("PATH=" + shapesPath);
    shapesTarget.Dispose();
    shapesTex.Dispose();
    return;
}

if (args.Contains("toolbar", StringComparer.OrdinalIgnoreCase))
{
    ToolbarPreview.Render(d2d);
    return;
}

if (live)
{
    using var window = new OverlayWindow(d2d, frame);
    CapturedFrame? captured = window.ShowAndCapture();
    if (captured is { } final)
    {
        string outPath = Path.Combine(AppContext.BaseDirectory, "region.png");
        PngWriter.Save(final, outPath);
        Console.WriteLine($"Captured {final.Width}x{final.Height}");
        Console.WriteLine("PATH=" + outPath);
    }
    else
    {
        Console.WriteLine("Capture cancelled.");
    }
    return;
}

Console.WriteLine("Modes: live | shapes | output");
