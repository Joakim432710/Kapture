using System.Numerics;
using Screenshotter.Capture;
using Screenshotter.Core;
using Screenshotter.Editor;
using Screenshotter.Overlay;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Screenshotter.OverlaySpike;

/// <summary>Renders the redesigned toolbar (icons + dark theme + open colour/format pop-ups) to a PNG,
/// so the icon glyphs and layout can be eyeballed without launching the full overlay.</summary>
internal static class ToolbarPreview
{
    private static Color4 Rgb(int r, int g, int b) => new(r / 255f, g / 255f, b / 255f, 1f);

    private static readonly Color4[] Palette =
    {
        Rgb(229, 52, 44), Rgb(245, 129, 30), Rgb(246, 196, 25), Rgb(139, 195, 74), Rgb(51, 179, 90), Rgb(22, 168, 155), Rgb(33, 150, 243), Rgb(63, 81, 181),
        Rgb(103, 58, 183), Rgb(156, 39, 176), Rgb(233, 30, 99), Rgb(255, 111, 145), Rgb(121, 85, 72), Rgb(93, 64, 55), Rgb(13, 71, 161), Rgb(0, 77, 64),
        Rgb(255, 255, 255), Rgb(204, 204, 204), Rgb(153, 153, 153), Rgb(102, 102, 102), Rgb(51, 51, 51), Rgb(0, 0, 0), Rgb(30, 144, 255), Rgb(255, 212, 0),
    };

    public static void Render(Direct2DContext d2d)
    {
        float scale = 1.6f;
        var toolbar = new EditorToolbar();
        toolbar.Layout(scale, textRow: true);

        var origin = new Vector2(40f, 40f);
        int w = (int)(toolbar.Width + 80f);
        int h = (int)(origin.Y + toolbar.Height + 360f);

        EditorTool tool = EditorTool.Text;           // Text active → contextual third row shows
        Color4 color = Palette[0];                   // current stroke colour
        float width = 11f;                           // current stroke width
        float fontSize = 28f;
        bool bold = true, italic = false;
        string fontFamily = "Segoe UI";
        string[] fonts = { "Segoe UI", "Arial", "Calibri", "Consolas", "Comic Sans MS", "Times New Roman", "Verdana", "Georgia" };

        ID2D1DeviceContext ctx = d2d.Context;
        var (tex, target) = d2d.CreateOffscreenTarget(w, h);

        ID2D1SolidColorBrush bar = ctx.CreateSolidColorBrush(new Color4(0.12f, 0.13f, 0.15f, 0.97f));
        ID2D1SolidColorBrush border = ctx.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.09f));
        ID2D1SolidColorBrush hover = ctx.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.11f));
        ID2D1SolidColorBrush activeBg = ctx.CreateSolidColorBrush(new Color4(0.22f, 0.55f, 0.98f, 0.34f));
        ID2D1SolidColorBrush icon = ctx.CreateSolidColorBrush(new Color4(0.87f, 0.88f, 0.91f, 1f));
        ID2D1SolidColorBrush iconActive = ctx.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 1f));
        ID2D1SolidColorBrush sep = ctx.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.11f));
        ID2D1SolidColorBrush track = ctx.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.20f));
        ID2D1SolidColorBrush fill = ctx.CreateSolidColorBrush(new Color4(0.30f, 0.62f, 1f, 1f));
        ID2D1SolidColorBrush white = ctx.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 1f));
        ID2D1SolidColorBrush shape = ctx.CreateSolidColorBrush(color);
        ID2D1SolidColorBrush text = ctx.CreateSolidColorBrush(new Color4(0.95f, 0.95f, 0.97f, 1f));

        ID2D1StrokeStyle iconStroke = ctx.Factory.CreateStrokeStyle(new StrokeStyleProperties
        { StartCap = CapStyle.Round, EndCap = CapStyle.Round, DashCap = CapStyle.Round, LineJoin = LineJoin.Round }, Array.Empty<float>());
        ID2D1StrokeStyle dashStroke = ctx.Factory.CreateStrokeStyle(new StrokeStyleProperties
        { StartCap = CapStyle.Round, EndCap = CapStyle.Round, DashCap = CapStyle.Round, LineJoin = LineJoin.Round, DashStyle = DashStyle.Dash }, Array.Empty<float>());
        var tf = d2d.DWriteFactory.CreateTextFormat("Segoe UI", null, Vortice.DirectWrite.FontWeight.SemiBold,
            Vortice.DirectWrite.FontStyle.Normal, Vortice.DirectWrite.FontStretch.Normal, 14f * scale, "en-us");
        tf.TextAlignment = Vortice.DirectWrite.TextAlignment.Center;
        tf.ParagraphAlignment = Vortice.DirectWrite.ParagraphAlignment.Center;

        IDWriteTextFormat MakeTf(string family, Vortice.DirectWrite.FontWeight weight, bool ital, float size)
        {
            var f = d2d.DWriteFactory.CreateTextFormat(family, null, weight,
                ital ? Vortice.DirectWrite.FontStyle.Italic : Vortice.DirectWrite.FontStyle.Normal,
                Vortice.DirectWrite.FontStretch.Normal, size, "en-us");
            f.TextAlignment = Vortice.DirectWrite.TextAlignment.Center;
            f.ParagraphAlignment = Vortice.DirectWrite.ParagraphAlignment.Center;
            return f;
        }
        var tfBold = MakeTf("Segoe UI", Vortice.DirectWrite.FontWeight.Bold, false, 16f * scale);
        var tfItalic = MakeTf("Segoe UI", Vortice.DirectWrite.FontWeight.SemiBold, true, 16f * scale);

        void Bg(Rect r, bool act, bool hov)
        {
            if (!act && !hov) return;
            ctx.FillRoundedRectangle(new RoundedRectangle { Rect = r, RadiusX = 6f * scale, RadiusY = 6f * scale }, act ? activeBg : hover);
        }

        ctx.Target = target;
        ctx.BeginDraw();
        ctx.Transform = Matrix3x2.Identity;
        ctx.Clear(new Color4(0.30f, 0.31f, 0.33f, 1f));

        var panel = new RoundedRectangle { Rect = new Rect(origin.X, origin.Y, toolbar.Width, toolbar.Height), RadiusX = 9f * scale, RadiusY = 9f * scale };
        ctx.FillRoundedRectangle(panel, bar);
        ctx.DrawRoundedRectangle(panel, border, 1f * scale);

        foreach (ToolbarItem it in toolbar.Items)
        {
            var rect = new Rect(it.Rect.Left + origin.X, it.Rect.Top + origin.Y, it.Rect.Width, it.Rect.Height);
            switch (it.Kind)
            {
                case ToolbarItemKind.Separator:
                    float cx = rect.X + rect.Width / 2f;
                    ctx.DrawLine(new Vector2(cx, rect.Y + 5f * scale), new Vector2(cx, rect.Y + rect.Height - 5f * scale), sep, 1f * scale);
                    break;
                case ToolbarItemKind.Icon:
                    bool active = it.IsToolSelector && EditorToolbar.ToolFor(it.Action) == tool;
                    Bg(rect, active, false);
                    float gs = rect.Width * 0.54f;
                    ToolbarIcons.Draw(ctx, it.Icon, new Vector2(rect.X + (rect.Width - gs) / 2f, rect.Y + (rect.Height - gs) / 2f), gs,
                        active ? iconActive : icon, 1.7f * scale, iconStroke, dashStroke);
                    break;
                case ToolbarItemKind.Color:
                    var sw = new RoundedRectangle { Rect = new Rect(rect.X + 5f * scale, rect.Y + 5f * scale, rect.Width - 10f * scale, rect.Height - 10f * scale), RadiusX = 4f * scale, RadiusY = 4f * scale };
                    shape.Color = color;
                    ctx.FillRoundedRectangle(sw, shape);
                    ctx.DrawRoundedRectangle(sw, white, 1.3f * scale);
                    break;
                case ToolbarItemKind.Width:
                    float thumbR = 7f * scale, cy = rect.Y + rect.Height / 2f;
                    float x0 = rect.X + thumbR + 2f * scale, x1 = rect.X + rect.Width - thumbR - 2f * scale;
                    ctx.DrawLine(new Vector2(x0, cy), new Vector2(x1, cy), track, 4f * scale, iconStroke);
                    float t = (width - EditorToolbar.MinWidth) / (EditorToolbar.MaxWidth - EditorToolbar.MinWidth);
                    float tx = x0 + t * (x1 - x0);
                    ctx.DrawLine(new Vector2(x0, cy), new Vector2(tx, cy), fill, 4f * scale, iconStroke);
                    ctx.FillEllipse(new Ellipse(new Vector2(tx, cy), thumbR, thumbR), white);
                    break;
                case ToolbarItemKind.Format:
                    Bg(rect, true, true);
                    ctx.DrawText("JPG  ▾", tf, rect, text);
                    break;
                case ToolbarItemKind.Font:
                    Bg(rect, false, true);
                    using (var ff = MakeTf(fontFamily, Vortice.DirectWrite.FontWeight.SemiBold, false, 14f * scale))
                        ctx.DrawText($"{fontFamily}  ▾", ff, new Rect(rect.X + 6f * scale, rect.Y, rect.Width - 12f * scale, rect.Height), text);
                    break;
                case ToolbarItemKind.FontSize:
                    float fthumbR = 7f * scale, readoutW = 42f * scale, fcy = rect.Y + rect.Height / 2f;
                    float fx0 = rect.X + fthumbR + 2f * scale, fx1 = rect.X + rect.Width - readoutW - fthumbR;
                    ctx.DrawLine(new Vector2(fx0, fcy), new Vector2(fx1, fcy), track, 4f * scale, iconStroke);
                    float ft = (fontSize - EditorToolbar.MinFont) / (EditorToolbar.MaxFont - EditorToolbar.MinFont);
                    float ftx = fx0 + ft * (fx1 - fx0);
                    ctx.DrawLine(new Vector2(fx0, fcy), new Vector2(ftx, fcy), fill, 4f * scale, iconStroke);
                    ctx.FillEllipse(new Ellipse(new Vector2(ftx, fcy), fthumbR, fthumbR), white);
                    ctx.DrawText($"{(int)fontSize} px", tf, new Rect(rect.X + rect.Width - readoutW, rect.Y, readoutW, rect.Height), text);
                    break;
                case ToolbarItemKind.Bold:
                    Bg(rect, bold, bold);
                    ctx.DrawText("B", tfBold, rect, bold ? iconActive : text);
                    break;
                case ToolbarItemKind.Italic:
                    Bg(rect, italic, italic);
                    ctx.DrawText("I", tfItalic, rect, italic ? iconActive : text);
                    break;
            }
        }

        // Open font pop-up under the font button (each row previewed in its own family).
        {
            float rowH = 30f * scale, pp = 5f * scale, fw = MathF.Max(toolbar.FontRect.Width, 170f * scale);
            float panelW = fw + pp * 2f, panelH = pp * 2f + fonts.Length * rowH;
            float px = origin.X + toolbar.FontRect.Left, py = origin.Y + toolbar.FontRect.Bottom + 6f * scale;
            ctx.FillRoundedRectangle(new RoundedRectangle { Rect = new Rect(px, py, panelW, panelH), RadiusX = 8f * scale, RadiusY = 8f * scale }, bar);
            ctx.DrawRoundedRectangle(new RoundedRectangle { Rect = new Rect(px, py, panelW, panelH), RadiusX = 8f * scale, RadiusY = 8f * scale }, border, 1f * scale);
            for (int i = 0; i < fonts.Length; i++)
            {
                var row = new Rect(px + pp, py + pp + i * rowH, fw, rowH);
                using var ff = MakeTf(fonts[i], Vortice.DirectWrite.FontWeight.SemiBold, false, 16f * scale);
                ctx.DrawText(fonts[i], ff, row, fonts[i] == fontFamily ? fill : text);
            }
        }

        ctx.EndDraw();
        ctx.Target = null;

        CapturedFrame outFrame = d2d.ReadbackToFrame(tex, PixelRect.FromXywh(0, 0, w, h));
        string path = Path.Combine(AppContext.BaseDirectory, "toolbar-preview.png");
        PngWriter.Save(outFrame, path);
        Console.WriteLine("PATH=" + path);
        target.Dispose();
        tex.Dispose();
    }
}
