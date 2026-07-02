using System.Drawing;
using System.Drawing.Drawing2D;

namespace Screenshotter.App;

internal enum NavGlyph { Capture, Recording, Output, Overlay, Annotation }

/// <summary>Left navigation rail (replaces the TabControl). Selected row gets an accent left-bar +
/// a soft accent pill; hover gets a faint pill. Fully keyboard-operable.</summary>
internal sealed class NavRail : Control
{
    public event EventHandler? SelectedIndexChanged;
    private readonly List<(string Label, NavGlyph Glyph)> _items = new();
    private int _selected, _hover = -1;
    private const int RowH = 42, Inset = 10, TopPad = 14;

    public NavRail()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        BackColor = Theme.RailBg;
        TabStop = true;
    }

    public void AddItem(string label, NavGlyph glyph) { _items.Add((label, glyph)); Invalidate(); }

    public int SelectedIndex
    {
        get => _selected;
        set { if (value < 0 || value >= _items.Count || value == _selected) return; _selected = value; Invalidate(); SelectedIndexChanged?.Invoke(this, EventArgs.Empty); }
    }

    private int RowAt(int y) { int i = (y - TopPad) / RowH; return i >= 0 && i < _items.Count ? i : -1; }

    protected override void OnMouseMove(MouseEventArgs e) { int h = RowAt(e.Y); if (h != _hover) { _hover = h; Invalidate(); } base.OnMouseMove(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { int i = RowAt(e.Y); if (i >= 0) { SelectedIndex = i; Focus(); } base.OnMouseDown(e); }
    protected override bool IsInputKey(Keys k) => k is Keys.Up or Keys.Down or Keys.Home or Keys.End || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Up: SelectedIndex = Math.Max(0, _selected - 1); e.Handled = true; break;
            case Keys.Down: SelectedIndex = Math.Min(_items.Count - 1, _selected + 1); e.Handled = true; break;
            case Keys.Home: SelectedIndex = 0; e.Handled = true; break;
            case Keys.End: SelectedIndex = _items.Count - 1; e.Handled = true; break;
        }
        base.OnKeyDown(e);
    }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Theme.RailBg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var edge = new Pen(Theme.On(Theme.RailBg, Theme.Hairline))) g.DrawLine(edge, Width - 0.5f, 0, Width - 0.5f, Height);

        for (int i = 0; i < _items.Count; i++)
        {
            int y = TopPad + i * RowH;
            bool sel = i == _selected, hov = i == _hover;
            var pill = new RectangleF(Inset, y + 3, Width - Inset * 2, RowH - 6);
            if (sel)
            {
                using var b = new SolidBrush(Theme.On(Theme.RailBg, Theme.SelSoft));
                using var p = Theme.RoundRect(pill, 7f);
                g.FillPath(b, p);
                using var bar = new SolidBrush(Theme.Accent);
                using var bp = Theme.RoundRect(new RectangleF(Inset, y + 9, 3, RowH - 18), 1.5f);
                g.FillPath(bar, bp);
            }
            else if (hov)
            {
                using var b = new SolidBrush(Theme.On(Theme.RailBg, Theme.HoverSoft));
                using var p = Theme.RoundRect(pill, 7f);
                g.FillPath(b, p);
            }

            Color fg = sel ? Theme.TextPrimary : hov ? Theme.TextNormal : Theme.NavIdle;
            var glyphBox = new RectangleF(Inset + 12, y + (RowH - 18) / 2f, 18, 18);
            DrawGlyph(g, _items[i].Glyph, glyphBox, fg, DeviceDpi / 96f);
            var textRect = new Rectangle(Inset + 40, y, Width - Inset - 44, RowH);
            TextRenderer.DrawText(g, _items[i].Label, ThemedFonts.Nav, textRect, fg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        if (Focused && _selected >= 0)
        {
            int y = TopPad + _selected * RowH;
            using var pen = new Pen(Theme.AccentFocus, 1.25f);
            using var fp = Theme.RoundRect(new RectangleF(Inset + 1, y + 4, Width - Inset * 2 - 2, RowH - 8), 7f);
            g.DrawPath(pen, fp);
        }
    }

    private static void DrawGlyph(Graphics g, NavGlyph glyph, RectangleF b, Color c, float dpi)
    {
        using var pen = new Pen(c, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        PointF P(float nx, float ny) => new(b.X + nx * b.Width, b.Y + ny * b.Height);
        switch (glyph)
        {
            case NavGlyph.Capture: // crop frame corners
                g.DrawLines(pen, new[] { P(0.10f, 0.30f), P(0.10f, 0.10f), P(0.30f, 0.10f) });
                g.DrawLines(pen, new[] { P(0.70f, 0.10f), P(0.90f, 0.10f), P(0.90f, 0.30f) });
                g.DrawLines(pen, new[] { P(0.90f, 0.70f), P(0.90f, 0.90f), P(0.70f, 0.90f) });
                g.DrawLines(pen, new[] { P(0.30f, 0.90f), P(0.10f, 0.90f), P(0.10f, 0.70f) });
                break;
            case NavGlyph.Output: // down-arrow into a tray
                g.DrawLine(pen, P(0.5f, 0.12f), P(0.5f, 0.62f));
                g.DrawLines(pen, new[] { P(0.30f, 0.44f), P(0.5f, 0.64f), P(0.70f, 0.44f) });
                g.DrawLines(pen, new[] { P(0.16f, 0.74f), P(0.16f, 0.90f), P(0.84f, 0.90f), P(0.84f, 0.74f) });
                break;
            case NavGlyph.Overlay: // two overlapping squares (layers)
                using (var p2 = Theme.RoundRect(new RectangleF(P(0.10f, 0.28f).X, P(0.10f, 0.28f).Y, b.Width * 0.55f, b.Height * 0.55f), 3f)) g.DrawPath(pen, p2);
                using (var p3 = Theme.RoundRect(new RectangleF(P(0.35f, 0.17f).X, P(0.35f, 0.17f).Y, b.Width * 0.55f, b.Height * 0.55f), 3f)) g.DrawPath(pen, p3);
                break;
            case NavGlyph.Annotation: // pencil
                g.DrawLine(pen, P(0.20f, 0.82f), P(0.74f, 0.28f));
                g.DrawLines(pen, new[] { P(0.62f, 0.16f), P(0.86f, 0.40f) });
                g.DrawLine(pen, P(0.20f, 0.82f), P(0.14f, 0.90f));
                break;
            case NavGlyph.Recording: // record dot inside a ring
                g.DrawEllipse(pen, b.X + b.Width * 0.12f, b.Y + b.Height * 0.12f, b.Width * 0.76f, b.Height * 0.76f);
                using (var dot = new SolidBrush(c)) g.FillEllipse(dot, b.X + b.Width * 0.34f, b.Y + b.Height * 0.34f, b.Width * 0.32f, b.Height * 0.32f);
                break;
        }
    }
}

/// <summary>A flat dark dropdown (replaces ComboBox). Opens a themed popup list. Exposes the same
/// Items / SelectedIndex / SelectedItem / SelectedIndexChanged surface the settings code uses.</summary>
internal sealed class FlatComboBox : Control
{
    public event EventHandler? SelectedIndexChanged;
    public List<object> Items { get; } = new();
    public Func<object, Font?>? ItemFontProvider;
    private int _selected = -1;
    private bool _open, _hover;
    private int _closedTick;

    public FlatComboBox()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        BackColor = Theme.PanelBg;
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    protected override Size DefaultSize => new(180, 30);

    public int SelectedIndex
    {
        get => _selected;
        set { if (value == _selected) return; _selected = value; Invalidate(); SelectedIndexChanged?.Invoke(this, EventArgs.Empty); }
    }

    public object? SelectedItem
    {
        get => _selected >= 0 && _selected < Items.Count ? Items[_selected] : null;
        set { int i = Items.IndexOf(value!); if (i >= 0) SelectedIndex = i; }
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    // Focus BEFORE opening: focusing after Open() reactivates this form and instantly closes the popup.
    protected override void OnClick(EventArgs e) { Focus(); Open(); base.OnClick(e); }
    protected override bool IsInputKey(Keys k) => k is Keys.Down or Keys.Up or Keys.Space || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Down or Keys.Space) { Open(); e.Handled = true; }
        else if (e.KeyCode == Keys.Up && _selected > 0) { SelectedIndex = _selected - 1; e.Handled = true; }
        base.OnKeyDown(e);
    }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    private void Open()
    {
        // Ignore the click that dismissed our own popup (deactivate closes it, then the click reopens).
        if (_open || Items.Count == 0 || Environment.TickCount - _closedTick < 200) return;
        _open = true;
        Invalidate();
        var popup = new ThemedPopupList(this, Items, _selected, ItemFontProvider);
        popup.Picked += i => { SelectedIndex = i; };
        popup.Closed += (_, _) => { _open = false; _closedTick = Environment.TickCount; Invalidate(); };
        popup.ShowBelow(this);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
        using (var path = Theme.RoundRect(r, 6f))
        {
            using (var b = new SolidBrush(Theme.FieldFill)) g.FillPath(b, path);
            using (var pen = new Pen(_open || Focused ? Theme.AccentFocus : (_hover ? Theme.On(Theme.PanelBg, Theme.Hover) : Theme.On(Theme.PanelBg, Theme.FieldBorder)))) g.DrawPath(pen, path);
        }
        string text = SelectedItem?.ToString() ?? "";
        var textRect = new Rectangle(11, 0, Width - 40, Height);
        TextRenderer.DrawText(g, text, ThemedFonts.Base, textRect, Theme.TextPrimary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        // chevron
        float cx = Width - 18, cy = Height / 2f;
        using var chev = new Pen(Theme.TextNormal, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(chev, new[] { new PointF(cx - 4, cy - 2), new PointF(cx, cy + 3), new PointF(cx + 4, cy - 2) });
    }
}

/// <summary>Borderless top-most popup list used by <see cref="FlatComboBox"/>. Mirrors the toolbar's
/// DrawFormatPopup / DrawFontPopup (rounded panel, hairline, hover row, accent selected text).</summary>
internal sealed class ThemedPopupList : Form
{
    public event Action<int>? Picked;
    private readonly List<object> _items;
    private readonly Func<object, Font?>? _fontProvider;
    private int _selected, _hover = -1;
    private readonly int _rowH;

    public ThemedPopupList(Control owner, List<object> items, int selected, Func<object, Font?>? fontProvider)
    {
        _items = items;
        _fontProvider = fontProvider;
        _selected = selected;
        float dpi = owner.DeviceDpi / 96f;
        _rowH = (int)(30 * dpi);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        BackColor = Theme.PanelBg;
        DoubleBuffered = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
    }

    public void ShowBelow(Control owner)
    {
        int pad = 5;
        int h = _items.Count * _rowH + pad * 2;
        Size = new Size(owner.Width, h);
        Point pt = owner.PointToScreen(new Point(0, owner.Height + 2));
        Rectangle wa = Screen.FromControl(owner).WorkingArea;
        if (pt.Y + h > wa.Bottom) pt.Y = owner.PointToScreen(new Point(0, -h - 2)).Y;
        // Keep the whole popup inside the work area on both axes (edges / small or tall lists).
        pt.X = Math.Clamp(pt.X, wa.Left + 4, Math.Max(wa.Left + 4, wa.Right - Width - 4));
        pt.Y = Math.Clamp(pt.Y, wa.Top + 4, Math.Max(wa.Top + 4, wa.Bottom - h - 4));
        Location = pt;
        Show(owner.FindForm());
    }

    protected override bool ShowWithoutActivation => false;
    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); Close(); }

    private int RowAt(int y) { int i = (y - 5) / _rowH; return i >= 0 && i < _items.Count ? i : -1; }
    protected override void OnMouseMove(MouseEventArgs e) { int h = RowAt(e.Y); if (h != _hover) { _hover = h; Invalidate(); } base.OnMouseMove(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseClick(MouseEventArgs e) { int i = RowAt(e.Y); if (i >= 0) { Picked?.Invoke(i); Close(); } base.OnMouseClick(e); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) Close();
        else if (e.KeyCode == Keys.Down) { _selected = Math.Min(_items.Count - 1, _selected + 1); Invalidate(); }
        else if (e.KeyCode == Keys.Up) { _selected = Math.Max(0, _selected - 1); Invalidate(); }
        else if (e.KeyCode is Keys.Enter) { Picked?.Invoke(_selected); Close(); }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var full = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
        using (var path = Theme.RoundRect(full, 8f))
        {
            using (var b = new SolidBrush(Theme.PanelBg)) g.FillPath(b, path);
            using (var pen = new Pen(Theme.On(Theme.PanelBg, Theme.Hairline))) g.DrawPath(pen, path);
        }
        for (int i = 0; i < _items.Count; i++)
        {
            var row = new Rectangle(5, 5 + i * _rowH, Width - 10, _rowH);
            if (i == _hover)
            {
                using var b = new SolidBrush(Theme.On(Theme.PanelBg, Theme.Hover));
                using var p = Theme.RoundRect(new RectangleF(row.X, row.Y, row.Width, row.Height), 5f);
                g.FillPath(b, p);
            }
            bool sel = i == _selected;
            Font f = _fontProvider?.Invoke(_items[i]) ?? ThemedFonts.Base;
            TextRenderer.DrawText(g, _items[i].ToString(), f, new Rectangle(row.X + 8, row.Y, row.Width - 16, row.Height),
                sel ? Theme.Accent : Theme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }
}

/// <summary>A scroll host that stacks SettingsCards and, on overflow, draws a slim overlay thumb.
/// Replaces AutoScroll + the light native scrollbar.</summary>
internal sealed class ThemedScrollPanel : Panel
{
    private readonly List<SettingsCard> _cards = new();
    private readonly Panel _content;
    private int _offset, _contentHeight;
    private bool _thumbDrag;
    private int _dragY, _dragOffset;
    private const int ScrollW = 10, Side = 26, TopPad = 20, Gap = 14, BottomPad = 20;

    public ThemedScrollPanel()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.FormBg;
        _content = new Panel { BackColor = Theme.FormBg };
        Controls.Add(_content);
    }

    public void AddCard(SettingsCard c) { _cards.Add(c); _content.Controls.Add(c); }

    public void Relayout()
    {
        if (ClientSize.Width <= 0) return;
        int cardW = ClientSize.Width - ScrollW - Side * 2;
        int y = TopPad;
        foreach (SettingsCard c in _cards)
        {
            c.Measure(cardW);
            c.Location = new Point(Side, y);
            y += c.Height + Gap;
        }
        _contentHeight = y - Gap + BottomPad;
        _content.Width = ClientSize.Width - ScrollW;
        _content.Height = _contentHeight;
        ClampOffset();
        _content.Top = -_offset;
        Invalidate();
    }

    public void ResetScroll() { _offset = 0; _content.Top = 0; Invalidate(); }

    private int Viewport => ClientSize.Height;
    private bool Overflow => _contentHeight > Viewport;
    private void ClampOffset() { int max = Math.Max(0, _contentHeight - Viewport); _offset = Math.Clamp(_offset, 0, max); }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Relayout(); }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (Overflow) { _offset -= e.Delta; ClampOffset(); _content.Top = -_offset; Invalidate(); }
        base.OnMouseWheel(e);
    }

    private Rectangle ThumbRect()
    {
        float th = Math.Max(30f, (float)Viewport * Viewport / _contentHeight);
        float ty = _contentHeight > Viewport ? (float)_offset / (_contentHeight - Viewport) * (Viewport - th) : 0;
        return new Rectangle(ClientSize.Width - ScrollW + 2, (int)ty + 1, ScrollW - 4, (int)th - 2);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (Overflow && e.X >= ClientSize.Width - ScrollW) { _thumbDrag = true; _dragY = e.Y; _dragOffset = _offset; Capture = true; }
        base.OnMouseDown(e);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_thumbDrag)
        {
            float th = Math.Max(30f, (float)Viewport * Viewport / _contentHeight);
            float scale = (_contentHeight - Viewport) / Math.Max(1f, Viewport - th);
            _offset = _dragOffset + (int)((e.Y - _dragY) * scale);
            ClampOffset(); _content.Top = -_offset; Invalidate();
        }
        base.OnMouseMove(e);
    }
    protected override void OnMouseUp(MouseEventArgs e) { _thumbDrag = false; Capture = false; base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!Overflow) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var b = new SolidBrush(Theme.On(Theme.FormBg, _thumbDrag ? Color.FromArgb(105, 255, 255, 255) : Color.FromArgb(64, 255, 255, 255)));
        using var p = Theme.RoundRect(ThumbRect(), (ScrollW - 4) / 2f);
        e.Graphics.FillPath(b, p);
    }
}
