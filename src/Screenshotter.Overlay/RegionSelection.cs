using System.Numerics;
using Screenshotter.Editor;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace Screenshotter.Overlay;

public enum RegionKind { Rectangle, Ellipse, Freehand }

/// <summary>
/// The capture crop region, which may be a rectangle, an ellipse, or a freehand (lasso) shape.
/// Builds the Direct2D geometry used to dim/mask the capture (transparent outside the shape).
/// Coordinates are overlay-local physical pixels.
/// </summary>
public sealed class RegionSelection
{
    public RegionKind Kind { get; }

    private readonly Vector2 _anchor;
    private RectF _bounds;
    private readonly List<Vector2> _path = new();

    public RegionSelection(RegionKind kind, Vector2 start)
    {
        Kind = kind;
        _anchor = start;
        _bounds = RectF.FromCorners(start, start);
        _path.Add(start);
    }

    public void DragTo(Vector2 c)
    {
        if (Kind == RegionKind.Freehand)
        {
            if (Vector2.Distance(_path[^1], c) >= 2f) _path.Add(c);
        }
        else
        {
            _bounds = RectF.FromCorners(_anchor, c);
        }
    }

    public RectF Bounds => Kind == RegionKind.Freehand ? PathBounds() : _bounds.Normalized();

    public bool IsValid => Bounds.Width >= 4 && Bounds.Height >= 4;

    public bool IsRectangle => Kind == RegionKind.Rectangle;

    public ID2D1Geometry CreateGeometry(ID2D1Factory factory)
    {
        RectF b = Bounds;
        switch (Kind)
        {
            case RegionKind.Ellipse:
                return factory.CreateEllipseGeometry(new Ellipse(b.Center, b.Width / 2f, b.Height / 2f));

            case RegionKind.Freehand:
                ID2D1PathGeometry path = factory.CreatePathGeometry();
                using (ID2D1GeometrySink sink = path.Open())
                {
                    sink.BeginFigure(_path[0], FigureBegin.Filled);
                    if (_path.Count > 1) sink.AddLines(_path.GetRange(1, _path.Count - 1).ToArray());
                    sink.EndFigure(FigureEnd.Closed);
                    sink.Close();
                }
                return path;

            default:
                return factory.CreateRectangleGeometry(new Rect(b.Left, b.Top, b.Width, b.Height));
        }
    }

    private RectF PathBounds()
    {
        float minX = _path[0].X, minY = _path[0].Y, maxX = minX, maxY = minY;
        foreach (Vector2 p in _path)
        {
            minX = MathF.Min(minX, p.X); minY = MathF.Min(minY, p.Y);
            maxX = MathF.Max(maxX, p.X); maxY = MathF.Max(maxY, p.Y);
        }
        return new RectF(minX, minY, maxX, maxY);
    }
}
