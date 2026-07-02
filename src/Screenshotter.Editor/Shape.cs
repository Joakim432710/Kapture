using System.Numerics;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Screenshotter.Editor;

/// <summary>Per-frame drawing context handed to shapes: the D2D target, a reusable recolorable brush,
/// and the DirectWrite factory (used by the text tool to lay out and measure glyphs).</summary>
public sealed class EditorDrawContext
{
    public ID2D1DeviceContext D2D { get; }
    public IDWriteFactory? DWrite { get; }

    /// <summary>The raw captured snapshot, so redaction effects (blur/pixelate) sample the background
    /// rather than any overlying annotations.</summary>
    public ID2D1Bitmap? Background { get; set; }

    private readonly ID2D1SolidColorBrush _brush;

    public EditorDrawContext(ID2D1DeviceContext d2d, ID2D1SolidColorBrush brush, IDWriteFactory? dwrite = null)
    {
        D2D = d2d;
        _brush = brush;
        DWrite = dwrite;
    }

    public ID2D1SolidColorBrush Brush(Color4 color)
    {
        _brush.Color = color;
        return _brush;
    }
}

/// <summary>Base type for every annotation. Pure data plus rendering, hit-testing and manipulation.</summary>
public abstract class Shape
{
    public ShapeStyle Style;

    /// <summary>Axis-aligned bounding box in canvas pixels.</summary>
    public abstract RectF Bounds { get; }

    public abstract bool HitTest(Vector2 p, float tolerance);
    public abstract void Move(float dx, float dy);
    public abstract IReadOnlyList<ShapeHandle> GetHandles();
    public abstract void DragHandle(int handleId, Vector2 to, bool proportional);
    public abstract void Render(EditorDrawContext dc);

    /// <summary>Snapshot of mutable geometry for the undo stack (opaque to callers).</summary>
    public abstract object CaptureState();
    public abstract void RestoreState(object state);
}

/// <summary>A shape defined by a bounding rectangle, with the standard 8 resize handles.</summary>
public abstract class RectShapeBase : Shape
{
    // Handle ids: 0=TL 1=Top 2=TR 3=Right 4=BR 5=Bottom 6=BL 7=Left.
    protected RectF Rect;

    protected RectShapeBase(RectF rect, ShapeStyle style)
    {
        Rect = rect;
        Style = style;
    }

    public override RectF Bounds => Rect.Normalized();

    public override bool HitTest(Vector2 p, float tolerance) => Bounds.Inflate(tolerance).Contains(p);

    public override void Move(float dx, float dy) =>
        Rect = new RectF(Rect.Left + dx, Rect.Top + dy, Rect.Right + dx, Rect.Bottom + dy);

    public override IReadOnlyList<ShapeHandle> GetHandles()
    {
        RectF b = Bounds;
        float cx = (b.Left + b.Right) / 2f, cy = (b.Top + b.Bottom) / 2f;
        return new[]
        {
            new ShapeHandle(0, new Vector2(b.Left, b.Top)),
            new ShapeHandle(1, new Vector2(cx, b.Top)),
            new ShapeHandle(2, new Vector2(b.Right, b.Top)),
            new ShapeHandle(3, new Vector2(b.Right, cy)),
            new ShapeHandle(4, new Vector2(b.Right, b.Bottom)),
            new ShapeHandle(5, new Vector2(cx, b.Bottom)),
            new ShapeHandle(6, new Vector2(b.Left, b.Bottom)),
            new ShapeHandle(7, new Vector2(b.Left, cy)),
        };
    }

    public override void DragHandle(int handleId, Vector2 to, bool proportional)
    {
        // Operate on the RAW rect (not the normalized bounds) so the opposite/anchor edge stays put
        // even when the drag inverts the rectangle; the rect is normalized on release.
        float l = Rect.Left, t = Rect.Top, r = Rect.Right, bottom = Rect.Bottom;
        switch (handleId)
        {
            case 0: l = to.X; t = to.Y; break;
            case 1: t = to.Y; break;
            case 2: r = to.X; t = to.Y; break;
            case 3: r = to.X; break;
            case 4: r = to.X; bottom = to.Y; break;
            case 5: bottom = to.Y; break;
            case 6: l = to.X; bottom = to.Y; break;
            case 7: l = to.X; break;
        }
        Rect = new RectF(l, t, r, bottom);
    }

    /// <summary>Re-orients the rect so Left≤Right and Top≤Bottom (call after a drag completes).</summary>
    public void NormalizeRect() => Rect = Rect.Normalized();

    public override object CaptureState() => Rect;
    public override void RestoreState(object state) => Rect = (RectF)state;
}
