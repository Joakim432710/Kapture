using System.Numerics;
using Vortice.Direct2D1;
using Vortice.Direct2D1.Effects;
using Vortice.Mathematics;

namespace Screenshotter.Editor;

/// <summary>A rectangular redaction region that re-renders the background snapshot through a GPU
/// effect, with feathered edges so it doesn't read as a hard box. Reuses the 8-handle rect
/// manipulation; the style is unused.</summary>
public abstract class EffectShape : RectShapeBase
{
    protected const float FeatherSigma = 8f;

    protected EffectShape(RectF rect) : base(rect, default) { }

    /// <summary>Draws <paramref name="content"/> masked by a blurred (feathered) copy of the crop's
    /// alpha, so the redaction fades out at its edges instead of ending in a hard rectangle.</summary>
    protected static void DrawFeathered(EditorDrawContext dc, ID2D1Effect content, ID2D1Effect cropMask)
    {
        using var feather = new GaussianBlur(dc.D2D);
        feather.SetInputEffect(0, cropMask);
        feather.StandardDeviation = FeatherSigma;
        using var mask = new AlphaMask(dc.D2D);
        mask.SetInputEffect(0, content);
        mask.SetInputEffect(1, feather);
        dc.D2D.DrawImage(mask);
    }

    protected static Crop CropBackground(EditorDrawContext dc, RectF b)
    {
        var crop = new Crop(dc.D2D);
        crop.SetInput(0, dc.Background!, true);
        crop.Rectangle = new Vector4(b.Left, b.Top, b.Right, b.Bottom);
        return crop;
    }
}

/// <summary>Gaussian-blurs the background within its (feathered) bounds.</summary>
public sealed class BlurShape : EffectShape
{
    public float StandardDeviation;

    public BlurShape(RectF rect, float standardDeviation = 10f) : base(rect) => StandardDeviation = standardDeviation;

    public override void Render(EditorDrawContext dc)
    {
        if (dc.Background is null) return;
        using Crop crop = CropBackground(dc, Bounds);
        using var blur = new GaussianBlur(dc.D2D);
        blur.SetInputEffect(0, crop);
        blur.StandardDeviation = StandardDeviation;
        DrawFeathered(dc, blur, crop);
    }
}

/// <summary>Pixelates the background within its (feathered) bounds.</summary>
public sealed class PixelateShape : EffectShape
{
    public float BlockSize;

    public PixelateShape(RectF rect, float blockSize = 14f) : base(rect) => BlockSize = blockSize;

    public override void Render(EditorDrawContext dc)
    {
        if (dc.Background is null) return;
        using Crop crop = CropBackground(dc, Bounds);
        using var down = new Scale(dc.D2D);
        down.SetInputEffect(0, crop);
        down.Value = new Vector2(1f / BlockSize);
        using var up = new Scale(dc.D2D);
        up.SetInputEffect(0, down);
        up.Value = new Vector2(BlockSize);
        up.InterpolationMode = ScaleInterpolationMode.NearestNeighbor;
        DrawFeathered(dc, up, crop);
    }
}

/// <summary>A freehand redaction "brush": the background effect is masked to a widened brush stroke
/// (a painted path) rather than a box.</summary>
public abstract class FreehandEffectShape : Shape
{
    protected readonly List<Vector2> Points;
    public float BrushWidth;

    protected FreehandEffectShape(Vector2 start, float brushWidth)
    {
        Points = new List<Vector2> { start };
        BrushWidth = brushWidth;
    }

    public void AddPoint(Vector2 p)
    {
        if (Points.Count == 0 || Vector2.Distance(Points[^1], p) >= 2f) Points.Add(p);
    }

    public override RectF Bounds
    {
        get
        {
            float minX = Points[0].X, minY = Points[0].Y, maxX = minX, maxY = minY;
            foreach (Vector2 p in Points)
            {
                minX = MathF.Min(minX, p.X); minY = MathF.Min(minY, p.Y);
                maxX = MathF.Max(maxX, p.X); maxY = MathF.Max(maxY, p.Y);
            }
            return new RectF(minX, minY, maxX, maxY).Inflate(BrushWidth / 2f + 2f);
        }
    }

    public override bool HitTest(Vector2 p, float tolerance)
    {
        float t = BrushWidth / 2f + tolerance;
        for (int i = 1; i < Points.Count; i++)
            if (DistanceToSegment(p, Points[i - 1], Points[i]) <= t) return true;
        return Vector2.Distance(p, Points[0]) <= t;
    }

    public override void Move(float dx, float dy)
    {
        var d = new Vector2(dx, dy);
        for (int i = 0; i < Points.Count; i++) Points[i] += d;
    }

    public override IReadOnlyList<ShapeHandle> GetHandles() => Array.Empty<ShapeHandle>();
    public override void DragHandle(int handleId, Vector2 to, bool proportional) { }
    public override object CaptureState() => new List<Vector2>(Points);
    public override void RestoreState(object state) { Points.Clear(); Points.AddRange((List<Vector2>)state); }

    /// <summary>Draws <paramref name="effect"/> clipped to the widened brush stroke via a D2D layer.</summary>
    protected void DrawThroughStroke(EditorDrawContext dc, ID2D1Effect effect)
    {
        ID2D1Factory factory = dc.D2D.Factory;
        using ID2D1PathGeometry path = factory.CreatePathGeometry();
        using (ID2D1GeometrySink sink = path.Open())
        {
            sink.BeginFigure(Points[0], FigureBegin.Hollow);
            if (Points.Count > 1) sink.AddLines(Points.GetRange(1, Points.Count - 1).ToArray());
            sink.EndFigure(FigureEnd.Open);
            sink.Close();
        }
        using ID2D1PathGeometry widened = factory.CreatePathGeometry();
        using (ID2D1GeometrySink wsink = widened.Open())
        {
            path.Widen(BrushWidth, wsink);
            wsink.Close();
        }

        RectF b = Bounds;
        var layer = new LayerParameters
        {
            ContentBounds = new Vortice.RawRectF(b.Left, b.Top, b.Right, b.Bottom),
            GeometricMask = widened,
            MaskAntialiasMode = AntialiasMode.PerPrimitive,
            MaskTransform = Matrix3x2.Identity,
            Opacity = 1f,
        };
        dc.D2D.PushLayer(layer, null);
        dc.D2D.DrawImage(effect);
        dc.D2D.PopLayer();
    }

    protected static Crop CropBackground(EditorDrawContext dc, RectF b)
    {
        var crop = new Crop(dc.D2D);
        crop.SetInput(0, dc.Background!, true);
        crop.Rectangle = new Vector4(b.Left, b.Top, b.Right, b.Bottom);
        return crop;
    }

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float lenSq = ab.LengthSquared();
        float t = lenSq > 0 ? Math.Clamp(Vector2.Dot(p - a, ab) / lenSq, 0f, 1f) : 0f;
        return Vector2.Distance(p, a + ab * t);
    }
}

public sealed class FreehandBlurShape : FreehandEffectShape
{
    public FreehandBlurShape(Vector2 start, float brushWidth) : base(start, brushWidth) { }

    public override void Render(EditorDrawContext dc)
    {
        if (dc.Background is null) return;
        using Crop crop = CropBackground(dc, Bounds);
        using var blur = new GaussianBlur(dc.D2D);
        blur.SetInputEffect(0, crop);
        blur.StandardDeviation = 10f;
        DrawThroughStroke(dc, blur);
    }
}

public sealed class FreehandPixelateShape : FreehandEffectShape
{
    public FreehandPixelateShape(Vector2 start, float brushWidth) : base(start, brushWidth) { }

    public override void Render(EditorDrawContext dc)
    {
        if (dc.Background is null) return;
        using Crop crop = CropBackground(dc, Bounds);
        using var down = new Scale(dc.D2D);
        down.SetInputEffect(0, crop);
        down.Value = new Vector2(1f / 14f);
        using var up = new Scale(dc.D2D);
        up.SetInputEffect(0, down);
        up.Value = new Vector2(14f);
        up.InterpolationMode = ScaleInterpolationMode.NearestNeighbor;
        DrawThroughStroke(dc, up);
    }
}
