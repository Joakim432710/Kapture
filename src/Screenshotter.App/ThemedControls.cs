using System.Drawing;
using System.Drawing.Drawing2D;

namespace Screenshotter.App;

/// <summary>An iOS-style on/off pill (replaces every CheckBox). Track fills accent when on.</summary>
internal sealed class ToggleSwitch : Control
{
    public event EventHandler? CheckedChanged;
    private bool _checked;

    public ToggleSwitch()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        BackColor = Theme.PanelBg;
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    protected override Size DefaultSize => new(40, 22);

    public bool Checked
    {
        get => _checked;
        set { if (_checked == value) return; _checked = value; Invalidate(); CheckedChanged?.Invoke(this, EventArgs.Empty); }
    }

    protected override void OnClick(EventArgs e) { if (Enabled) { Checked = !Checked; Focus(); } base.OnClick(e); }
    protected override bool IsInputKey(Keys k) => k == Keys.Space || base.IsInputKey(k);
    // Swallow Space on key-down (no toggle) and commit on key-up, so a held Space toggles exactly once.
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space) e.Handled = true; base.OnKeyDown(e); }
    protected override void OnKeyUp(KeyEventArgs e) { if (Enabled && e.KeyCode == Keys.Space) { Checked = !Checked; e.Handled = true; } base.OnKeyUp(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float w = Width, h = Height;
        var track = new RectangleF(0.5f, 0.5f, w - 1, h - 1);
        Color trackFill = _checked ? Theme.Accent : Theme.On(BackColor, Theme.TrackOff);
        if (!Enabled) trackFill = Theme.On(BackColor, Color.FromArgb(70, trackFill.R, trackFill.G, trackFill.B));
        using (var path = Theme.RoundRect(track, track.Height / 2f))
        using (var b = new SolidBrush(trackFill))
            g.FillPath(b, path);

        float kd = h - 8f, kx = _checked ? w - kd - 4f : 4f;
        Color knob = Enabled ? (_checked ? Color.White : Theme.NavIdle) : Theme.On(BackColor, Color.FromArgb(120, 170, 174, 186));
        using (var b = new SolidBrush(knob))
            g.FillEllipse(b, new RectangleF(kx, 4f, kd, kd));

        if (Focused)
        {
            using var pen = new Pen(Theme.AccentFocus, 1.5f);
            using var fp = Theme.RoundRect(new RectangleF(0.75f, 0.75f, w - 1.5f, h - 1.5f), (h - 1.5f) / 2f);
            g.DrawPath(pen, fp);
        }
    }
}

/// <summary>A slider that 1:1 mirrors the toolbar's DrawWidthSlider (track white@20%, fill #4D9EFF,
/// white thumb, right-hand readout). Exposes the same decimal surface as NumericUpDown.</summary>
internal sealed class ThemedSlider : Control
{
    public event EventHandler? ValueChanged;
    private decimal _min, _max = 100, _val, _inc = 1;
    private int _decimals;
    private bool _drag, _hover;
    public string UnitFormat = "{0}";

    public ThemedSlider()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        BackColor = Theme.PanelBg;
        TabStop = true;
    }

    protected override Size DefaultSize => new(240, 30);

    public decimal Minimum { get => _min; set { _min = value; Reclamp(); } }
    public decimal Maximum { get => _max; set { _max = value; Reclamp(); } }
    public decimal Increment { get => _inc; set => _inc = value <= 0 ? 1 : value; }
    public int DecimalPlaces { get => _decimals; set { _decimals = value; Invalidate(); } }

    public decimal Value
    {
        get => _val;
        set { decimal v = Snap(Math.Clamp(value, _min, _max)); if (v == _val) { Invalidate(); return; } _val = v; Invalidate(); ValueChanged?.Invoke(this, EventArgs.Empty); }
    }

    private void Reclamp() { if (_max < _min) _max = _min; Value = Math.Clamp(_val, _min, _max); Invalidate(); }
    private decimal Snap(decimal v)
    {
        if (_inc <= 0) return v;
        decimal steps = Math.Round((v - _min) / _inc, MidpointRounding.AwayFromZero);
        return Math.Clamp(Math.Round(_min + steps * _inc, Math.Max(0, _decimals)), _min, _max);
    }

    private float Dpi => DeviceDpi / 96f;
    private float ThumbR => 7f * Dpi;
    private float ReadoutW => 48f * Dpi;
    private float X0 => ThumbR + 2f * Dpi;
    private float X1 => Width - ReadoutW - ThumbR;

    private void SetFromX(float x)
    {
        float t = Math.Clamp((x - X0) / Math.Max(1f, X1 - X0), 0f, 1f);
        Value = _min + (decimal)t * (_max - _min);
    }

    protected override void OnMouseDown(MouseEventArgs e) { if (Enabled && e.Button == MouseButtons.Left) { _drag = true; Focus(); Capture = true; SetFromX(e.X); } base.OnMouseDown(e); }
    protected override void OnMouseMove(MouseEventArgs e) { if (_drag) SetFromX(e.X); base.OnMouseMove(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _drag = false; Capture = false; base.OnMouseUp(e); }
    protected override void OnMouseEnter(EventArgs e) { _hover = true; base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; base.OnMouseLeave(e); }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        // Only adjust when the pointer is actually over the slider, and mark it handled so the wheel
        // doesn't also bubble to the scroll host. Off the slider, let the page scroll through.
        if (Enabled && _hover)
        {
            Value += Math.Sign(e.Delta) * _inc;
            if (e is HandledMouseEventArgs h) h.Handled = true;
        }
        base.OnMouseWheel(e);
    }
    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!Enabled) { base.OnKeyDown(e); return; }
        decimal step = _inc * (e.Shift ? 5 : 1);
        switch (e.KeyCode)
        {
            case Keys.Left or Keys.Down: Value -= step; e.Handled = true; break;
            case Keys.Right or Keys.Up: Value += step; e.Handled = true; break;
            case Keys.Home: Value = _min; e.Handled = true; break;
            case Keys.End: Value = _max; e.Handled = true; break;
        }
        base.OnKeyDown(e);
    }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float cy = Height / 2f, x0 = X0, x1 = X1;
        float t = _max > _min ? (float)((_val - _min) / (_max - _min)) : 0f;
        float tx = x0 + t * (x1 - x0);

        Color trackC = Enabled ? Theme.On(BackColor, Theme.SliderTrack) : Theme.On(BackColor, Color.FromArgb(30, 255, 255, 255));
        Color fillC = Enabled ? Theme.Accent : Theme.On(BackColor, Color.FromArgb(56, 255, 255, 255));
        using (var trackPen = new Pen(trackC, 4f * Dpi) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLine(trackPen, x0, cy, x1, cy);
        using (var fillPen = new Pen(fillC, 4f * Dpi) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            if (tx > x0 + 0.5f) g.DrawLine(fillPen, x0, cy, tx, cy);
        using (var b = new SolidBrush(Enabled ? Color.White : Theme.On(BackColor, Color.FromArgb(120, 255, 255, 255))))
            g.FillEllipse(b, tx - ThumbR, cy - ThumbR, ThumbR * 2f, ThumbR * 2f);
        if (Focused)
        {
            using var pen = new Pen(Theme.AccentFocus, 1.5f);
            g.DrawEllipse(pen, tx - ThumbR - 2f, cy - ThumbR - 2f, ThumbR * 2f + 4f, ThumbR * 2f + 4f);
        }

        string num = _val.ToString("F" + Math.Max(0, _decimals));
        string txt = string.Format(UnitFormat, num);
        var readoutRect = new Rectangle((int)(Width - ReadoutW), 0, (int)ReadoutW, Height);
        TextRenderer.DrawText(g, txt, ThemedFonts.Readout, readoutRect, Enabled ? Theme.TextNormal : Theme.TextDisabled,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

/// <summary>Rounded colour swatch with hex label; opens the native ColorDialog.</summary>
internal sealed class ColorSwatchButton : Control
{
    public event EventHandler? ColorChanged;
    private Color _color = Color.Red;
    private bool _hover;

    public ColorSwatchButton()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        BackColor = Theme.PanelBg;
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    protected override Size DefaultSize => new(112, 30);

    public Color Color
    {
        get => _color;
        set { _color = value; Invalidate(); ColorChanged?.Invoke(this, EventArgs.Empty); }
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override bool IsInputKey(Keys k) => k == Keys.Space || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space) { Pick(); e.Handled = true; } base.OnKeyDown(e); }
    protected override void OnClick(EventArgs e) { Pick(); Focus(); base.OnClick(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    private void Pick()
    {
        using var dlg = new ColorDialog { Color = _color, FullOpen = true, AnyColor = true };
        if (dlg.ShowDialog(FindForm()) == DialogResult.OK) Color = dlg.Color;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
        using (var path = Theme.RoundRect(r, 6f))
        {
            using (var b = new SolidBrush(_color)) g.FillPath(b, path);
            using (var pen = new Pen(_hover ? Color.FromArgb(120, 255, 255, 255) : Theme.SwatchRing)) g.DrawPath(pen, path);
        }
        Color txt = _color.R * 0.299 + _color.G * 0.587 + _color.B * 0.114 > 150 ? Color.Black : Color.White;
        TextRenderer.DrawText(g, $"#{_color.R:X2}{_color.G:X2}{_color.B:X2}", ThemedFonts.Readout, ClientRectangle, txt,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        if (Focused)
        {
            using var pen = new Pen(Theme.AccentFocus, 1.5f);
            using var fp = Theme.RoundRect(new RectangleF(1, 1, Width - 2, Height - 2), 6f);
            g.DrawPath(pen, fp);
        }
    }
}

/// <summary>A rounded dark input frame that hosts a borderless TextBox (its own, or a supplied one -
/// the settings window reparents the existing HotkeyBox into these).</summary>
internal sealed class ThemedTextField : Control
{
    public TextBox Inner { get; }

    public ThemedTextField(TextBox? inner = null)
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        BackColor = Theme.PanelBg;
        Inner = inner ?? new TextBox();
        Inner.BorderStyle = BorderStyle.None;
        Inner.BackColor = Theme.FieldFill;
        Inner.ForeColor = Inner.ReadOnly ? Theme.TextMuted : Theme.TextPrimary;
        Controls.Add(Inner);
        Inner.GotFocus += (_, _) => Invalidate();
        Inner.LostFocus += (_, _) => Invalidate();
        Height = 30;
    }

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string Text { get => Inner.Text; set => Inner.Text = value; }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int pad = (int)(9 * DeviceDpi / 96f);
        Inner.SetBounds(pad, Math.Max(0, (Height - Inner.PreferredHeight) / 2), Width - 2 * pad, Inner.PreferredHeight);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
        using var path = Theme.RoundRect(r, 6f);
        using (var b = new SolidBrush(Theme.FieldFill)) g.FillPath(b, path);
        using var pen = new Pen(Inner.Focused ? Theme.AccentFocus : Theme.On(Theme.PanelBg, Theme.FieldBorder));
        g.DrawPath(pen, path);
    }
}

/// <summary>Flat rounded button; primary (accent) or secondary (dark). Subclasses Button so
/// DialogResult / AcceptButton / CancelButton keep working.</summary>
internal sealed class FlatButton : Button
{
    public bool Primary;
    private bool _hover, _pressed;

    public FlatButton()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        AutoSize = false;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _pressed = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Color surface = Parent?.BackColor ?? Theme.FormBg; // secondary fills composite over the real surface
        g.Clear(surface);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
        Color fill, text;
        if (Primary)
        {
            fill = _pressed ? Theme.AccentPressed : _hover ? Theme.AccentHover : Theme.Accent;
            text = Color.White;
        }
        else
        {
            fill = _pressed ? Theme.On(surface, Color.FromArgb(28, 255, 255, 255))
                 : _hover ? Theme.On(surface, Color.FromArgb(15, 255, 255, 255))
                 : Theme.Rgb(0x262A30);
            text = Theme.TextNormal;
        }
        if (!Enabled) { fill = Theme.On(surface, Color.FromArgb(20, 255, 255, 255)); text = Theme.TextDisabled; }
        using (var path = Theme.RoundRect(r, 6f))
        {
            using (var b = new SolidBrush(fill)) g.FillPath(b, path);
            if (!Primary) { using var pen = new Pen(Theme.On(surface, Theme.FieldBorder)); g.DrawPath(pen, path); }
        }
        TextRenderer.DrawText(g, Text, ThemedFonts.Button, ClientRectangle, text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        if (Focused)
        {
            using var pen = new Pen(Theme.AccentFocus, 1.5f);
            using var fp = Theme.RoundRect(new RectangleF(1.5f, 1.5f, Width - 3, Height - 3), 5f);
            g.DrawPath(pen, fp);
        }
    }
}

/// <summary>A rounded grouping card: PanelBg over the darker page, hairline border, title + rule.
/// Callers add rows to <see cref="Body"/> (a 2-column label/control grid).</summary>
internal sealed class SettingsCard : Panel
{
    public string Title = "";
    public TableLayoutPanel Body { get; }

    public SettingsCard(string title)
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        Title = title;
        BackColor = Theme.PanelBg;
        Padding = new Padding(18, 46, 18, 14);
        Body = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Theme.PanelBg, Margin = System.Windows.Forms.Padding.Empty };
        Body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200));
        Body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(Body);
    }

    /// <summary>Sizes the card to <paramref name="width"/> and its measured body height.</summary>
    public void Measure(int width)
    {
        int innerW = width - Padding.Horizontal;
        Body.Width = innerW;
        Body.MaximumSize = new Size(innerW, 0);
        int bodyH = Body.PreferredSize.Height;
        Body.SetBounds(Padding.Left, Padding.Top, innerW, bodyH);
        Size = new Size(width, Padding.Top + bodyH + Padding.Bottom);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.FormBg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
        using (var path = Theme.RoundRect(r, 10f))
        {
            using (var b = new SolidBrush(Theme.PanelBg)) g.FillPath(b, path);
            using (var pen = new Pen(Theme.On(Theme.FormBg, Theme.Hairline))) g.DrawPath(pen, path);
        }
        TextRenderer.DrawText(g, Title, ThemedFonts.CardTitle, new Rectangle(18, 13, Width - 36, 24), Theme.TextPrimary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        using var rule = new Pen(Theme.On(Theme.PanelBg, Theme.Hairline));
        g.DrawLine(rule, 18, 40, Width - 18, 40);
    }
}

/// <summary>Shared point-based fonts (auto-scale with the DPI-aware form).</summary>
internal static class ThemedFonts
{
    public static readonly Font Base = new("Segoe UI", 9.75f);
    public static readonly Font Label = new("Segoe UI", 9.75f);
    public static readonly Font CardTitle = new("Segoe UI", 10.5f, FontStyle.Bold);
    public static readonly Font Button = new("Segoe UI Semibold", 9.5f);
    public static readonly Font Readout = new("Segoe UI Semibold", 9.5f);
    public static readonly Font Nav = new("Segoe UI", 10.5f);
    public static readonly Font Mono = new("Consolas", 9.75f);
}
