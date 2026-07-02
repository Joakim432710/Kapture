using System.Numerics;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Screenshotter.Editor;

public sealed class RectangleShape : RectShapeBase
{
    public float CornerRadius { get; set; }

    public RectangleShape(RectF rect, ShapeStyle style, float cornerRadius = 0f) : base(rect, style) =>
        CornerRadius = cornerRadius;

    public override void Render(EditorDrawContext dc)
    {
        var r = Bounds.ToRect();
        if (CornerRadius > 0)
        {
            var rr = new RoundedRectangle { Rect = r, RadiusX = CornerRadius, RadiusY = CornerRadius };
            if (Style.FillColor is { } fill) dc.D2D.FillRoundedRectangle(rr, dc.Brush(fill));
            dc.D2D.DrawRoundedRectangle(rr, dc.Brush(Style.StrokeColor), Style.StrokeWidth);
        }
        else
        {
            if (Style.FillColor is { } fill) dc.D2D.FillRectangle(r, dc.Brush(fill));
            dc.D2D.DrawRectangle(r, dc.Brush(Style.StrokeColor), Style.StrokeWidth);
        }
    }
}

public sealed class EllipseShape : RectShapeBase
{
    public EllipseShape(RectF rect, ShapeStyle style) : base(rect, style) { }

    public override void Render(EditorDrawContext dc)
    {
        RectF b = Bounds;
        var ellipse = new Ellipse(b.Center, b.Width / 2f, b.Height / 2f);
        if (Style.FillColor is { } fill) dc.D2D.FillEllipse(ellipse, dc.Brush(fill));
        dc.D2D.DrawEllipse(ellipse, dc.Brush(Style.StrokeColor), Style.StrokeWidth);
    }
}

/// <summary>Geometry snapshot for two-point shapes (undo).</summary>
public readonly record struct LineState(Vector2 Start, Vector2 End);

public class LineShape : Shape
{
    protected Vector2 Start;
    protected Vector2 End;

    public LineShape(Vector2 start, Vector2 end, ShapeStyle style)
    {
        Start = start;
        End = end;
        Style = style;
    }

    public override RectF Bounds => RectF.FromCorners(Start, End);

    public override bool HitTest(Vector2 p, float tolerance) =>
        DistanceToSegment(p, Start, End) <= tolerance + Style.StrokeWidth / 2f;

    public override void Move(float dx, float dy)
    {
        var d = new Vector2(dx, dy);
        Start += d;
        End += d;
    }

    public override IReadOnlyList<ShapeHandle> GetHandles() => new[]
    {
        new ShapeHandle(0, Start),
        new ShapeHandle(1, End),
    };

    public override void DragHandle(int handleId, Vector2 to, bool proportional)
    {
        if (handleId == 0) Start = to;
        else if (handleId == 1) End = to;
    }

    public override void Render(EditorDrawContext dc) =>
        dc.D2D.DrawLine(Start, End, dc.Brush(Style.StrokeColor), Style.StrokeWidth);

    public override object CaptureState() => new LineState(Start, End);

    public override void RestoreState(object state)
    {
        var s = (LineState)state;
        Start = s.Start;
        End = s.End;
    }

    protected static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float lenSq = ab.LengthSquared();
        float t = lenSq > 0 ? Math.Clamp(Vector2.Dot(p - a, ab) / lenSq, 0f, 1f) : 0f;
        return Vector2.Distance(p, a + ab * t);
    }
}

public sealed class ArrowShape : LineShape
{
    public ArrowShape(Vector2 start, Vector2 end, ShapeStyle style) : base(start, end, style) { }

    public override void Render(EditorDrawContext dc)
    {
        dc.D2D.DrawLine(Start, End, dc.Brush(Style.StrokeColor), Style.StrokeWidth);

        Vector2 d = End - Start;
        if (d.LengthSquared() < 1f) return;
        d = Vector2.Normalize(d);
        float headLen = MathF.Max(14f, Style.StrokeWidth * 3.5f);
        const float spread = MathF.PI - 0.5f; // ~28° back from the shaft
        Vector2 left = End + Rotate(d, spread) * headLen;
        Vector2 right = End + Rotate(d, -spread) * headLen;
        dc.D2D.DrawLine(End, left, dc.Brush(Style.StrokeColor), Style.StrokeWidth);
        dc.D2D.DrawLine(End, right, dc.Brush(Style.StrokeColor), Style.StrokeWidth);
    }

    private static Vector2 Rotate(Vector2 v, float angle)
    {
        float c = MathF.Cos(angle), s = MathF.Sin(angle);
        return new Vector2(v.X * c - v.Y * s, v.X * s + v.Y * c);
    }
}

/// <summary>A freehand pen stroke: an ordered polyline of points.</summary>
public sealed class FreehandShape : Shape
{
    private List<Vector2> _points;

    public FreehandShape(Vector2 start, ShapeStyle style)
    {
        _points = new List<Vector2> { start };
        Style = style;
    }

    /// <summary>Appends a point while drawing, skipping ones too close to keep the stroke light.</summary>
    public void AddPoint(Vector2 p)
    {
        if (_points.Count == 0 || Vector2.Distance(_points[^1], p) >= 1.5f) _points.Add(p);
    }

    public override RectF Bounds
    {
        get
        {
            float minX = _points[0].X, minY = _points[0].Y, maxX = minX, maxY = minY;
            foreach (Vector2 p in _points)
            {
                minX = MathF.Min(minX, p.X); minY = MathF.Min(minY, p.Y);
                maxX = MathF.Max(maxX, p.X); maxY = MathF.Max(maxY, p.Y);
            }
            return new RectF(minX, minY, maxX, maxY);
        }
    }

    public override bool HitTest(Vector2 p, float tolerance)
    {
        float t = tolerance + Style.StrokeWidth / 2f;
        for (int i = 1; i < _points.Count; i++)
            if (DistanceToSegment(p, _points[i - 1], _points[i]) <= t) return true;
        return _points.Count == 1 && Vector2.Distance(p, _points[0]) <= t;
    }

    public override void Move(float dx, float dy)
    {
        var d = new Vector2(dx, dy);
        for (int i = 0; i < _points.Count; i++) _points[i] += d;
    }

    public override IReadOnlyList<ShapeHandle> GetHandles() => Array.Empty<ShapeHandle>();
    public override void DragHandle(int handleId, Vector2 to, bool proportional) { }

    public override void Render(EditorDrawContext dc)
    {
        ID2D1SolidColorBrush brush = dc.Brush(Style.StrokeColor);
        for (int i = 1; i < _points.Count; i++)
            dc.D2D.DrawLine(_points[i - 1], _points[i], brush, Style.StrokeWidth);
    }

    public override object CaptureState() => new List<Vector2>(_points);
    public override void RestoreState(object state) => _points = new List<Vector2>((List<Vector2>)state);

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float lenSq = ab.LengthSquared();
        float t = lenSq > 0 ? Math.Clamp(Vector2.Dot(p - a, ab) / lenSq, 0f, 1f) : 0f;
        return Vector2.Distance(p, a + ab * t);
    }
}

/// <summary>Geometry snapshot for the text tool (undo).</summary>
public readonly record struct TextState(Vector2 Position, string Text);

/// <summary>A text annotation rendered with DirectWrite.</summary>
public sealed class TextShape : Shape
{
    public Vector2 Position;
    public string Text = "";
    public float FontSize;
    public string FontFamily;
    public bool Bold;
    public bool Italic;

    private RectF _measured;

    public TextShape(Vector2 position, ShapeStyle style, TextOptions options)
    {
        Position = position;
        Style = style;
        FontSize = options.FontSize;
        FontFamily = options.FontFamily;
        Bold = options.Bold;
        Italic = options.Italic;
        _measured = new RectF(position.X, position.Y, position.X + FontSize, position.Y + FontSize);
    }

    public bool IsEmpty => Text.Length == 0;

    public override RectF Bounds => _measured;
    public override bool HitTest(Vector2 p, float tolerance) => _measured.Inflate(tolerance).Contains(p);
    public override void Move(float dx, float dy) => Position += new Vector2(dx, dy);
    public override IReadOnlyList<ShapeHandle> GetHandles() => Array.Empty<ShapeHandle>();
    public override void DragHandle(int handleId, Vector2 to, bool proportional) { }

    public override void Render(EditorDrawContext dc)
    {
        if (dc.DWrite is null) return;
        string text = Text.Length == 0 ? " " : Text;
        using IDWriteTextFormat format = dc.DWrite.CreateTextFormat(
            FontFamily, null, Bold ? FontWeight.Bold : FontWeight.Normal,
            Italic ? FontStyle.Italic : FontStyle.Normal, FontStretch.Normal, FontSize, "en-us");
        using IDWriteTextLayout layout = dc.DWrite.CreateTextLayout(text, format, 4000f, 4000f);
        TextMetrics m = layout.Metrics;
        _measured = new RectF(Position.X, Position.Y, Position.X + MathF.Max(m.Width, FontSize * 0.4f), Position.Y + m.Height);
        dc.D2D.DrawTextLayout(Position, layout, dc.Brush(Style.StrokeColor));
    }

    public override object CaptureState() => new TextState(Position, Text);
    public override void RestoreState(object state)
    {
        var s = (TextState)state;
        Position = s.Position;
        Text = s.Text;
    }
}

/// <summary>Geometry snapshot for a step badge (undo).</summary>
public readonly record struct StepState(Vector2 Center, int Number);

/// <summary>An auto-numbered step badge: a filled circle with a centred number.</summary>
public sealed class StepShape : Shape
{
    public Vector2 Center;
    public float Radius;
    public int Number;

    public StepShape(Vector2 center, float radius, int number, ShapeStyle style)
    {
        Center = center;
        Radius = radius;
        Number = number;
        Style = style;
    }

    public override RectF Bounds => new(Center.X - Radius, Center.Y - Radius, Center.X + Radius, Center.Y + Radius);
    public override bool HitTest(Vector2 p, float tolerance) => Vector2.Distance(p, Center) <= Radius + tolerance;
    public override void Move(float dx, float dy) => Center += new Vector2(dx, dy);
    public override IReadOnlyList<ShapeHandle> GetHandles() => Array.Empty<ShapeHandle>();
    public override void DragHandle(int handleId, Vector2 to, bool proportional) { }

    public override void Render(EditorDrawContext dc)
    {
        var circle = new Ellipse(Center, Radius, Radius);
        dc.D2D.FillEllipse(circle, dc.Brush(Style.StrokeColor));
        if (dc.DWrite is null) return;
        using IDWriteTextFormat format = dc.DWrite.CreateTextFormat(
            "Segoe UI", null, FontWeight.Bold, FontStyle.Normal, FontStretch.Normal, Radius * 1.1f, "en-us");
        format.TextAlignment = TextAlignment.Center;
        format.ParagraphAlignment = ParagraphAlignment.Center;
        var box = new Rect(Center.X - Radius, Center.Y - Radius, Radius * 2, Radius * 2);
        dc.D2D.DrawText(Number.ToString(), format, box, dc.Brush(new Color4(1f, 1f, 1f, 1f)));
    }

    public override object CaptureState() => new StepState(Center, Number);
    public override void RestoreState(object state)
    {
        var s = (StepState)state;
        Center = s.Center;
        Number = s.Number;
    }
}
