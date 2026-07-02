using System.Numerics;
using Screenshotter.Editor;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace Screenshotter.Overlay;

/// <summary>Draws the toolbar tool glyphs as Direct2D vector geometry, inside a square box. Everything
/// is stroked with a shared round-cap style (dashed for the "marquee" selection tools) so the set
/// reads as one cohesive icon family and stays crisp at any DPI.</summary>
public static class ToolbarIcons
{
    /// <param name="o">top-left of the (square) glyph box, screen pixels.</param>
    /// <param name="s">glyph box size.</param>
    public static void Draw(ID2D1DeviceContext ctx, ToolIcon icon, Vector2 o, float s,
        ID2D1Brush brush, float stroke, ID2D1StrokeStyle solid, ID2D1StrokeStyle dashed)
    {
        Vector2 P(float nx, float ny) => new(o.X + nx * s, o.Y + ny * s);
        Func<float, float, Vector2> Sub(float ox, float oy, float w, float h) => (nx, ny) => P(ox + nx * w, oy + ny * h);

        switch (icon)
        {
            case ToolIcon.Region:
                ctx.DrawRectangle(Box(o, s, 0.10f), brush, stroke, dashed);
                break;
            case ToolIcon.Oval:
                ctx.DrawEllipse(new Ellipse(P(0.5f, 0.5f), 0.42f * s, 0.42f * s), brush, stroke, dashed);
                break;
            case ToolIcon.Lasso:
                using (ID2D1PathGeometry g = Path(ctx, false, sink =>
                {
                    sink.BeginFigure(P(0.22f, 0.20f), FigureBegin.Hollow);
                    sink.AddLines(new[] { P(0.66f, 0.10f), P(0.94f, 0.42f), P(0.80f, 0.84f), P(0.38f, 0.94f), P(0.08f, 0.60f) });
                    sink.EndFigure(FigureEnd.Closed);
                }))
                    ctx.DrawGeometry(g, brush, stroke, dashed);
                break;

            case ToolIcon.Select:
                using (ID2D1PathGeometry g = Path(ctx, true, sink =>
                {
                    sink.BeginFigure(P(0.16f, 0.06f), FigureBegin.Filled);
                    sink.AddLines(new[]
                    {
                        P(0.16f, 0.78f), P(0.34f, 0.61f), P(0.46f, 0.90f),
                        P(0.57f, 0.85f), P(0.45f, 0.57f), P(0.68f, 0.55f),
                    });
                    sink.EndFigure(FigureEnd.Closed);
                }))
                    ctx.FillGeometry(g, brush);
                break;

            case ToolIcon.Rectangle:
                ctx.DrawRoundedRectangle(new RoundedRectangle { Rect = RectOf(o, s, 0.12f), RadiusX = 0.10f * s, RadiusY = 0.10f * s }, brush, stroke, solid);
                break;
            case ToolIcon.Ellipse:
                ctx.DrawEllipse(new Ellipse(P(0.5f, 0.5f), 0.40f * s, 0.40f * s), brush, stroke, solid);
                break;
            case ToolIcon.Line:
                ctx.DrawLine(P(0.14f, 0.86f), P(0.86f, 0.14f), brush, stroke, solid);
                break;
            case ToolIcon.Arrow:
                ctx.DrawLine(P(0.14f, 0.86f), P(0.86f, 0.14f), brush, stroke, solid);
                ctx.DrawLine(P(0.86f, 0.14f), P(0.58f, 0.20f), brush, stroke, solid);
                ctx.DrawLine(P(0.86f, 0.14f), P(0.80f, 0.46f), brush, stroke, solid);
                break;

            case ToolIcon.Pen:
                // Paintbrush: a filled bristle head pointing down-left + a handle going up-right.
                using (ID2D1PathGeometry g = Path(ctx, true, sink =>
                {
                    sink.BeginFigure(P(0.40f, 0.44f), FigureBegin.Filled);
                    sink.AddLines(new[] { P(0.60f, 0.62f), P(0.18f, 0.84f) });
                    sink.EndFigure(FigureEnd.Closed);
                }))
                    ctx.FillGeometry(g, brush);
                ctx.DrawLine(P(0.50f, 0.53f), P(0.86f, 0.22f), brush, stroke * 1.9f, solid);
                break;

            case ToolIcon.Highlight:
                // A marker swipe: one thick rounded diagonal stroke.
                ctx.DrawLine(P(0.16f, 0.82f), P(0.84f, 0.30f), brush, stroke * 2.7f, solid);
                break;

            case ToolIcon.Step:
                ctx.DrawEllipse(new Ellipse(P(0.5f, 0.5f), 0.44f * s, 0.44f * s), brush, stroke, solid);
                ctx.DrawLine(P(0.41f, 0.40f), P(0.52f, 0.30f), brush, stroke, solid); // "1" flag
                ctx.DrawLine(P(0.52f, 0.30f), P(0.52f, 0.70f), brush, stroke, solid); // "1" stem
                ctx.DrawLine(P(0.42f, 0.70f), P(0.62f, 0.70f), brush, stroke, solid); // "1" base
                break;

            case ToolIcon.Text:
                ctx.DrawLine(P(0.20f, 0.24f), P(0.80f, 0.24f), brush, stroke, solid); // bar
                ctx.DrawLine(P(0.50f, 0.24f), P(0.50f, 0.80f), brush, stroke, solid); // stem
                break;

            case ToolIcon.Blur:
                Teardrop(ctx, brush, stroke, solid, Sub(0f, 0f, 1f, 1f));
                break;
            case ToolIcon.BlurBrush:
                Teardrop(ctx, brush, stroke, solid, Sub(0.14f, 0.00f, 0.72f, 0.62f));
                Wave(ctx, brush, stroke, solid, Sub(0.10f, 0.82f, 0.80f, 0.16f));
                break;
            case ToolIcon.Pixelate:
                Mosaic(ctx, brush, 3, Sub(0.12f, 0.12f, 0.76f, 0.76f));
                break;
            case ToolIcon.PixelateBrush:
                Mosaic(ctx, brush, 2, Sub(0.18f, 0.02f, 0.64f, 0.56f));
                Wave(ctx, brush, stroke, solid, Sub(0.10f, 0.82f, 0.80f, 0.16f));
                break;

            case ToolIcon.Undo:
                ArcArrow(ctx, brush, stroke, solid, P(0.80f, 0.30f), P(0.74f, 0.12f), P(0.30f, 0.10f), P(0.20f, 0.46f),
                    P(0.33f, 0.42f), P(0.23f, 0.60f));
                break;
            case ToolIcon.Redo:
                ArcArrow(ctx, brush, stroke, solid, P(0.20f, 0.30f), P(0.26f, 0.12f), P(0.70f, 0.10f), P(0.80f, 0.46f),
                    P(0.67f, 0.42f), P(0.77f, 0.60f));
                break;

            case ToolIcon.Eyedropper:
                ctx.DrawLine(P(0.30f, 0.72f), P(0.64f, 0.38f), brush, stroke * 1.7f, solid); // tube
                ctx.DrawLine(P(0.22f, 0.80f), P(0.34f, 0.68f), brush, stroke * 1.7f, solid); // tip
                ctx.FillEllipse(new Ellipse(P(0.74f, 0.28f), 0.13f * s, 0.13f * s), brush);    // bulb
                break;

            case ToolIcon.Settings: // gear: 8 teeth + body ring + centre hole
            {
                Vector2 c = P(0.5f, 0.5f);
                float rIn = 0.30f * s, rOut = 0.45f * s;
                for (int k = 0; k < 8; k++)
                {
                    float a = k * (MathF.PI / 4f);
                    var d = new Vector2(MathF.Cos(a), MathF.Sin(a));
                    ctx.DrawLine(new Vector2(c.X + d.X * rIn, c.Y + d.Y * rIn),
                        new Vector2(c.X + d.X * rOut, c.Y + d.Y * rOut), brush, stroke * 1.7f, solid);
                }
                ctx.DrawEllipse(new Ellipse(c, rIn, rIn), brush, stroke, solid);
                ctx.DrawEllipse(new Ellipse(c, 0.12f * s, 0.12f * s), brush, stroke, solid);
                break;
            }
        }
    }

    private static Rect Box(Vector2 o, float s, float inset) =>
        new(o.X + inset * s, o.Y + inset * s, (1f - 2f * inset) * s, (1f - 2f * inset) * s);

    private static Rect RectOf(Vector2 o, float s, float inset) => Box(o, s, inset);

    private static ID2D1PathGeometry Path(ID2D1DeviceContext ctx, bool _, Action<ID2D1GeometrySink> build)
    {
        ID2D1PathGeometry geo = ctx.Factory.CreatePathGeometry();
        using ID2D1GeometrySink sink = geo.Open();
        build(sink);
        sink.Close();
        return geo;
    }

    private static void Teardrop(ID2D1DeviceContext ctx, ID2D1Brush brush, float stroke, ID2D1StrokeStyle solid, Func<float, float, Vector2> M)
    {
        using ID2D1PathGeometry geo = Path(ctx, false, sink =>
        {
            sink.BeginFigure(M(0.5f, 0.04f), FigureBegin.Hollow);
            sink.AddBezier(new BezierSegment(M(0.66f, 0.30f), M(0.90f, 0.52f), M(0.90f, 0.68f)));
            sink.AddBezier(new BezierSegment(M(0.90f, 0.87f), M(0.70f, 0.98f), M(0.5f, 0.98f)));
            sink.AddBezier(new BezierSegment(M(0.30f, 0.98f), M(0.10f, 0.87f), M(0.10f, 0.68f)));
            sink.AddBezier(new BezierSegment(M(0.10f, 0.52f), M(0.34f, 0.30f), M(0.5f, 0.04f)));
            sink.EndFigure(FigureEnd.Closed);
        });
        ctx.DrawGeometry(geo, brush, stroke, solid);
    }

    private static void Wave(ID2D1DeviceContext ctx, ID2D1Brush brush, float stroke, ID2D1StrokeStyle solid, Func<float, float, Vector2> M)
    {
        Vector2[] pts = { M(0f, 0.5f), M(0.2f, 0f), M(0.4f, 0.5f), M(0.6f, 1f), M(0.8f, 0.5f), M(1f, 0f) };
        for (int i = 0; i < pts.Length - 1; i++)
            ctx.DrawLine(pts[i], pts[i + 1], brush, stroke, solid);
    }

    private static void Mosaic(ID2D1DeviceContext ctx, ID2D1Brush brush, int n, Func<float, float, Vector2> M)
    {
        float cell = 1f / n, m = cell * 0.16f;
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                Vector2 tl = M(i * cell + m, j * cell + m);
                Vector2 br = M((i + 1) * cell - m, (j + 1) * cell - m);
                ctx.FillRectangle(new Rect(tl.X, tl.Y, br.X - tl.X, br.Y - tl.Y), brush);
            }
    }

    // A curved arrow: a cubic shaft (a..c1..c2..tip) plus a two-line arrowhead at the tip.
    private static void ArcArrow(ID2D1DeviceContext ctx, ID2D1Brush brush, float stroke, ID2D1StrokeStyle solid,
        Vector2 a, Vector2 c1, Vector2 c2, Vector2 tip, Vector2 head1, Vector2 head2)
    {
        using ID2D1PathGeometry geo = Path(ctx, false, sink =>
        {
            sink.BeginFigure(a, FigureBegin.Hollow);
            sink.AddBezier(new BezierSegment(c1, c2, tip));
            sink.EndFigure(FigureEnd.Open);
        });
        ctx.DrawGeometry(geo, brush, stroke, solid);
        ctx.DrawLine(tip, head1, brush, stroke, solid);
        ctx.DrawLine(tip, head2, brush, stroke, solid);
    }
}
