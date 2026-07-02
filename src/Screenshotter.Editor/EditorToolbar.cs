using System.Numerics;

namespace Screenshotter.Editor;

public enum ToolbarAction
{
    Region, RegionEllipse, RegionFreehand, Select, Rectangle, Ellipse, Line, Arrow, Pen, Highlight, Step, Text,
    Blur, Pixelate, BlurBrush, PixelateBrush,
    Undo, Redo, Settings,
    Color, Width, Format,
    Font, FontSize, Bold, Italic,
    None,
}

/// <summary>The vector glyph drawn on a toolbar button (rasterised in Direct2D - see ToolbarIcons).</summary>
public enum ToolIcon
{
    None, Region, Oval, Lasso, Select, Rectangle, Ellipse, Line, Arrow, Pen, Highlight, Step, Text,
    Blur, Pixelate, BlurBrush, PixelateBrush, Undo, Redo, Eyedropper, Settings,
}

public enum ToolbarItemKind { Icon, Separator, Color, Width, Format, Font, FontSize, Bold, Italic }

/// <summary>A laid-out toolbar element: an icon button, a group separator, or one of the three
/// row-2 controls (colour swatch, width slider, format dropdown).</summary>
public readonly record struct ToolbarItem(
    ToolbarItemKind Kind, ToolbarAction Action, RectF Rect, ToolIcon Icon = ToolIcon.None, bool IsToolSelector = false);

/// <summary>Lays out and hit-tests the editor toolbar. Row 1 is icon tools grouped by separators
/// (region selectors · annotations · redaction · undo/redo); row 2 is the colour swatch, the
/// stroke-width slider, and the output-format dropdown. Rendering lives in the overlay.</summary>
public sealed class EditorToolbar
{
    public const float MinWidth = 1f;
    public const float MaxWidth = 24f;
    public const float MinFont = 8f;
    public const float MaxFont = 96f;

    private readonly List<ToolbarItem> _items = new();

    public float Height { get; private set; }
    public float Width { get; private set; }
    public IReadOnlyList<ToolbarItem> Items => _items;

    /// <summary>Control bounds (local toolbar coordinates), so the overlay can anchor the
    /// colour/format/font pop-ups and map the sliders.</summary>
    public RectF ColorRect { get; private set; }
    public RectF WidthRect { get; private set; }
    public RectF FormatRect { get; private set; }
    public RectF FontRect { get; private set; }
    public RectF FontSizeRect { get; private set; }

    /// <param name="textRow">Show the contextual third row (font / size / bold / italic) for the Text tool.</param>
    public void Layout(float scale, bool textRow = false)
    {
        _items.Clear();
        float bs = 30f * scale;      // icon button square
        float pad = 7f * scale;      // panel padding
        float ip = 4f * scale;       // gap between buttons
        float sep = 13f * scale;     // group-separator advance
        float rowGap = 6f * scale;
        float row1Y = pad, row2Y = pad + bs + rowGap;

        float x = pad;
        void Icon(ToolbarAction a, ToolIcon icon, bool tool)
        {
            _items.Add(new ToolbarItem(ToolbarItemKind.Icon, a, new RectF(x, row1Y, x + bs, row1Y + bs), icon, tool));
            x += bs + ip;
        }
        void Sep()
        {
            _items.Add(new ToolbarItem(ToolbarItemKind.Separator, ToolbarAction.None, new RectF(x, row1Y, x + sep, row1Y + bs)));
            x += sep;
        }

        Icon(ToolbarAction.Region, ToolIcon.Region, true);
        Icon(ToolbarAction.RegionEllipse, ToolIcon.Oval, true);
        Icon(ToolbarAction.RegionFreehand, ToolIcon.Lasso, true);
        Sep();
        Icon(ToolbarAction.Select, ToolIcon.Select, true);
        Icon(ToolbarAction.Rectangle, ToolIcon.Rectangle, true);
        Icon(ToolbarAction.Ellipse, ToolIcon.Ellipse, true);
        Icon(ToolbarAction.Line, ToolIcon.Line, true);
        Icon(ToolbarAction.Arrow, ToolIcon.Arrow, true);
        Icon(ToolbarAction.Pen, ToolIcon.Pen, true);
        Icon(ToolbarAction.Highlight, ToolIcon.Highlight, true);
        Icon(ToolbarAction.Step, ToolIcon.Step, true);
        Icon(ToolbarAction.Text, ToolIcon.Text, true);
        Sep();
        Icon(ToolbarAction.Blur, ToolIcon.Blur, true);
        Icon(ToolbarAction.Pixelate, ToolIcon.Pixelate, true);
        Icon(ToolbarAction.BlurBrush, ToolIcon.BlurBrush, true);
        Icon(ToolbarAction.PixelateBrush, ToolIcon.PixelateBrush, true);
        Sep();
        Icon(ToolbarAction.Undo, ToolIcon.Undo, false);
        Icon(ToolbarAction.Redo, ToolIcon.Redo, false);
        Sep();
        Icon(ToolbarAction.Settings, ToolIcon.Settings, false);
        float row1Right = x - ip + pad;

        x = pad;
        ColorRect = new RectF(x, row2Y, x + bs, row2Y + bs);
        _items.Add(new ToolbarItem(ToolbarItemKind.Color, ToolbarAction.Color, ColorRect));
        x += bs + ip * 2f;

        float sliderW = 124f * scale;
        WidthRect = new RectF(x, row2Y, x + sliderW, row2Y + bs);
        _items.Add(new ToolbarItem(ToolbarItemKind.Width, ToolbarAction.Width, WidthRect));
        x += sliderW + ip * 2f;

        float fmtW = 78f * scale;
        FormatRect = new RectF(x, row2Y, x + fmtW, row2Y + bs);
        _items.Add(new ToolbarItem(ToolbarItemKind.Format, ToolbarAction.Format, FormatRect));
        x += fmtW + pad;
        float row2Right = x;

        float row3Right = 0f;
        float lastRowBottom = row2Y + bs;
        if (textRow)
        {
            float row3Y = row2Y + bs + rowGap;
            x = pad;
            float fontW = 150f * scale;
            FontRect = new RectF(x, row3Y, x + fontW, row3Y + bs);
            _items.Add(new ToolbarItem(ToolbarItemKind.Font, ToolbarAction.Font, FontRect));
            x += fontW + ip * 2f;

            float sizeW = 158f * scale; // slider + numeric readout
            FontSizeRect = new RectF(x, row3Y, x + sizeW, row3Y + bs);
            _items.Add(new ToolbarItem(ToolbarItemKind.FontSize, ToolbarAction.FontSize, FontSizeRect));
            x += sizeW + ip * 2f;

            _items.Add(new ToolbarItem(ToolbarItemKind.Bold, ToolbarAction.Bold, new RectF(x, row3Y, x + bs, row3Y + bs)));
            x += bs + ip;
            _items.Add(new ToolbarItem(ToolbarItemKind.Italic, ToolbarAction.Italic, new RectF(x, row3Y, x + bs, row3Y + bs)));
            x += bs + pad;
            row3Right = x;
            lastRowBottom = row3Y + bs;
        }

        Width = MathF.Max(row1Right, MathF.Max(row2Right, row3Right));
        Height = lastRowBottom + pad;
    }

    public ToolbarItem? HitTest(Vector2 p)
    {
        foreach (ToolbarItem it in _items)
            if (it.Kind != ToolbarItemKind.Separator && it.Rect.Contains(p)) return it;
        return null;
    }

    public static EditorTool? ToolFor(ToolbarAction action) => action switch
    {
        ToolbarAction.Region => EditorTool.Region,
        ToolbarAction.RegionEllipse => EditorTool.RegionEllipse,
        ToolbarAction.RegionFreehand => EditorTool.RegionFreehand,
        ToolbarAction.Select => EditorTool.Select,
        ToolbarAction.Rectangle => EditorTool.Rectangle,
        ToolbarAction.Ellipse => EditorTool.Ellipse,
        ToolbarAction.Line => EditorTool.Line,
        ToolbarAction.Arrow => EditorTool.Arrow,
        ToolbarAction.Pen => EditorTool.Freehand,
        ToolbarAction.Highlight => EditorTool.Highlight,
        ToolbarAction.Step => EditorTool.Step,
        ToolbarAction.Text => EditorTool.Text,
        ToolbarAction.Blur => EditorTool.Blur,
        ToolbarAction.Pixelate => EditorTool.Pixelate,
        ToolbarAction.BlurBrush => EditorTool.BlurBrush,
        ToolbarAction.PixelateBrush => EditorTool.PixelateBrush,
        _ => null,
    };
}
