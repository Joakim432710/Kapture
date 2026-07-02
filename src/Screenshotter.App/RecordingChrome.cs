using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Screenshotter.Core;
using Screenshotter.Recording;

namespace Screenshotter.App;

/// <summary>Win32 helpers for the recording chrome: per-pixel-alpha layered windows and, crucially,
/// excluding these windows from screen capture so they never appear in the recording.</summary>
internal static class ChromeNative
{
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

    [DllImport("user32.dll")] public static extern int SetWindowDisplayAffinity(nint hwnd, uint affinity);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(nint hwnd, nint hdcDst, ref Point ptDst, ref Size psize, nint hdcSrc, ref Point ptSrc, int crKey, ref BLENDFUNCTION pblend, uint flags);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint hdc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint hdc);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint hdc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);

    [StructLayout(LayoutKind.Sequential)]
    private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    public static void ExcludeFromCapture(nint hwnd) { try { SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE); } catch { } }

    /// <summary>Positions/sizes a WS_EX_LAYERED window and paints it from a 32-bpp premultiplied bitmap.</summary>
    public static void SetLayered(nint hwnd, Bitmap bmp, Point screenPos)
    {
        nint screen = GetDC(0);
        nint mem = CreateCompatibleDC(screen);
        nint hbmp = bmp.GetHbitmap(Color.FromArgb(0));
        nint old = SelectObject(mem, hbmp);
        var size = new Size(bmp.Width, bmp.Height);
        var src = new Point(0, 0);
        var dst = screenPos;
        var blend = new BLENDFUNCTION { BlendOp = 0 /*AC_SRC_OVER*/, SourceConstantAlpha = 255, AlphaFormat = 1 /*AC_SRC_ALPHA*/ };
        UpdateLayeredWindow(hwnd, screen, ref dst, ref size, mem, ref src, 0, ref blend, 0x2 /*ULW_ALPHA*/);
        SelectObject(mem, old);
        DeleteObject(hbmp);
        DeleteDC(mem);
        ReleaseDC(0, screen);
    }
}

/// <summary>The dim "recording frame": a click-through, capture-excluded layered window over the
/// region's monitor that dims everything except the region and draws an accent border around it.</summary>
internal sealed class RecordingFrame : Form
{
    private readonly Bitmap _bmp;
    private readonly Point _origin;

    public RecordingFrame(PixelRect monitor, PixelRect region, Color accent)
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        _origin = new Point(monitor.Left, monitor.Top);
        _bmp = BuildBitmap(monitor, region, accent);
        Bounds = new Rectangle(monitor.Left, monitor.Top, monitor.Width, monitor.Height);
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            // layered + click-through + tool + no-activate + topmost
            cp.ExStyle |= 0x80000 | 0x20 | 0x80 | 0x08000000 | 0x8;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ChromeNative.ExcludeFromCapture(Handle);
        ChromeNative.SetLayered(Handle, _bmp, _origin);
    }

    protected override void OnFormClosed(FormClosedEventArgs e) { _bmp.Dispose(); base.OnFormClosed(e); }

    private static Bitmap BuildBitmap(PixelRect mon, PixelRect region, Color accent)
    {
        int w = Math.Max(1, mon.Width), h = Math.Max(1, mon.Height);
        int rx = region.Left - mon.Left, ry = region.Top - mon.Top;
        var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using Graphics g = Graphics.FromImage(bmp);
        g.CompositingMode = CompositingMode.SourceCopy;
        using (var dim = new SolidBrush(Color.FromArgb(120, 0, 0, 0))) g.FillRectangle(dim, 0, 0, w, h);
        using (var clear = new SolidBrush(Color.FromArgb(0, 0, 0, 0))) g.FillRectangle(clear, rx, ry, region.Width, region.Height);
        g.SmoothingMode = SmoothingMode.None;
        using (var pen = new Pen(Color.FromArgb(255, accent.R, accent.G, accent.B), 2f)) g.DrawRectangle(pen, rx, ry, region.Width - 1, region.Height - 1);
        return bmp;
    }
}

/// <summary>The interactive recording control bar (off-region, capture-excluded): a red dot + elapsed
/// time, system-audio and mic mute toggles, and a Stop button.</summary>
internal sealed class RecordingBar : Form
{
    private readonly ScreenRecorder? _recorder;
    private readonly Action _onStop;
    private readonly Action _onAbort;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 500 };
    private readonly DateTime _start = DateTime.Now;
    private readonly Point _place;
    private bool _blink = true;
    private int _hover = -1;

    private static readonly Rectangle DurationCell = new(8, 0, 92, 52);
    private static readonly Rectangle AudioCell = new(108, 7, 44, 38);
    private static readonly Rectangle MicCell = new(154, 7, 44, 38);
    private static readonly Rectangle AbortCell = new(210, 6, 40, 40);
    private static readonly Rectangle StopCell = new(256, 6, 92, 40);
    private const int BarW = 356, BarH = 52;

    public RecordingBar(ScreenRecorder? recorder, Action onStop, Action onAbort, Point place)
    {
        _recorder = recorder;
        _onStop = onStop;
        _onAbort = onAbort;
        _place = place;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.PanelBg;
        Size = new Size(BarW, BarH);
        Location = place;
        _timer.Tick += (_, _) => { _blink = !_blink; Invalidate(); };
        _timer.Start();
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x08000000 | 0x8; return cp; } // tool + no-activate + topmost
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ChromeNative.ExcludeFromCapture(Handle);
        ChromeNative.SetWindowPos(Handle, -1 /*HWND_TOPMOST*/, _place.X, _place.Y, BarW, BarH, 0x10 /*NOACTIVATE*/ | 0x40 /*SHOWWINDOW*/);
    }

    protected override void OnFormClosing(FormClosingEventArgs e) { _timer.Stop(); _timer.Dispose(); base.OnFormClosing(e); }

    private int CellAt(Point p) =>
        StopCell.Contains(p) ? 3 : AbortCell.Contains(p) ? 4 : MicCell.Contains(p) ? 2 : AudioCell.Contains(p) ? 1 : -1;

    protected override void OnMouseMove(MouseEventArgs e) { int h = CellAt(e.Location); if (h != _hover) { _hover = h; Cursor = h >= 1 ? Cursors.Hand : Cursors.Default; Invalidate(); } base.OnMouseMove(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        switch (CellAt(e.Location))
        {
            case 1: if (_recorder is not null) { _recorder.SystemMuted = !_recorder.SystemMuted; Invalidate(); } break;
            case 2: if (_recorder is { HasMicrophone: true }) { _recorder.MicMuted = !_recorder.MicMuted; Invalidate(); } break;
            case 3: _onStop(); break;
            case 4: _onAbort(); break;
        }
        base.OnMouseClick(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var full = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
        using (var path = Theme.RoundRect(full, Height / 2f))
        {
            using (var b = new SolidBrush(Theme.PanelBg)) g.FillPath(b, path);
            using (var pen = new Pen(Theme.On(Theme.PanelBg, Theme.Hairline))) g.DrawPath(pen, path);
        }

        // red dot + elapsed
        Color dotC = _blink ? Color.FromArgb(233, 66, 66) : Color.FromArgb(120, 46, 46);
        using (var d = new SolidBrush(dotC)) g.FillEllipse(d, 16, Height / 2f - 6.5f, 13, 13);
        TimeSpan el = DateTime.Now - _start;
        TextRenderer.DrawText(g, $"{(int)el.TotalMinutes}:{el.Seconds:D2}", ThemedFonts.Readout,
            new Rectangle(36, 0, 60, Height), Theme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

        bool sysEn = _recorder?.HasSystemAudio ?? true, micEn = _recorder?.HasMicrophone ?? true;
        bool sysOn = _recorder is null || !_recorder.SystemMuted;
        bool micOn = _recorder is not null && !_recorder.MicMuted;
        DrawSep(g, 100);
        HoverBg(g, 1, AudioCell);
        DrawSpeaker(g, Inset(AudioCell, 10), on: sysOn, enabled: sysEn);
        HoverBg(g, 2, MicCell);
        DrawMic(g, Inset(MicCell, 11), on: micOn, enabled: micEn);
        DrawSep(g, 202);

        // Abort (discard): a trash glyph that turns red on hover.
        bool abortHover = _hover == 4;
        if (abortHover)
        {
            using var ab = new SolidBrush(Color.FromArgb(70, 210, 58, 58));
            using var ap = Theme.RoundRect(new RectangleF(AbortCell.X, AbortCell.Y, AbortCell.Width, AbortCell.Height), 8f);
            g.FillPath(ab, ap);
        }
        DrawTrash(g, Inset(AbortCell, 11), abortHover ? Color.FromArgb(255, 120, 120) : Theme.TextMuted);

        // Stop
        bool stopHover = _hover == 3;
        var sr = new RectangleF(StopCell.X, StopCell.Y, StopCell.Width, StopCell.Height);
        using (var sp = Theme.RoundRect(sr, StopCell.Height / 2f))
        using (var sb = new SolidBrush(stopHover ? Color.FromArgb(210, 58, 58) : Color.FromArgb(64, 40, 40)))
            g.FillPath(sb, sp);
        using (var sq = new SolidBrush(stopHover ? Color.White : Color.FromArgb(233, 96, 96)))
            g.FillRectangle(sq, StopCell.X + 18, StopCell.Y + StopCell.Height / 2 - 6, 12, 12);
        TextRenderer.DrawText(g, "Stop", ThemedFonts.Button, new Rectangle(StopCell.X + 30, StopCell.Y, StopCell.Width - 34, StopCell.Height),
            stopHover ? Color.White : Theme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    private void HoverBg(Graphics g, int cell, Rectangle r)
    {
        if (_hover != cell) return;
        using var b = new SolidBrush(Theme.On(Theme.PanelBg, Theme.Hover));
        using var p = Theme.RoundRect(new RectangleF(r.X, r.Y, r.Width, r.Height), 7f);
        g.FillPath(b, p);
    }

    private static void DrawSep(Graphics g, int x)
    {
        using var pen = new Pen(Theme.On(Theme.PanelBg, Theme.Separator));
        g.DrawLine(pen, x, 14, x, 38);
    }

    private static RectangleF Inset(Rectangle r, float d) => new(r.X + d, r.Y + d, r.Width - 2 * d, r.Height - 2 * d);

    private static void DrawSpeaker(Graphics g, RectangleF b, bool on, bool enabled)
    {
        Color c = !enabled ? Theme.TextDisabled : on ? Theme.Accent : Theme.TextMuted;
        PointF P(float x, float y) => new(b.X + x * b.Width, b.Y + y * b.Height);
        using var brush = new SolidBrush(c);
        using var pen = new Pen(c, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.FillPolygon(brush, new[] { P(0.02f, 0.36f), P(0.24f, 0.36f), P(0.52f, 0.08f), P(0.52f, 0.92f), P(0.24f, 0.64f), P(0.02f, 0.64f) });
        if (on && enabled)
        {
            g.DrawArc(pen, b.X + b.Width * 0.5f, b.Y + b.Height * 0.18f, b.Width * 0.5f, b.Height * 0.64f, -55, 110);
            g.DrawArc(pen, b.X + b.Width * 0.42f, b.Y + b.Height * 0.02f, b.Width * 0.8f, b.Height * 0.96f, -50, 100);
        }
        else
        {
            g.DrawLine(pen, P(0.62f, 0.24f), P(1.0f, 0.78f)); // mute slash
        }
    }

    private static void DrawMic(Graphics g, RectangleF b, bool on, bool enabled)
    {
        Color c = !enabled ? Theme.TextDisabled : on ? Theme.Accent : Theme.TextMuted;
        PointF P(float x, float y) => new(b.X + x * b.Width, b.Y + y * b.Height);
        using var brush = new SolidBrush(c);
        using var pen = new Pen(c, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        var head = new RectangleF(b.X + b.Width * 0.32f, b.Y + b.Height * 0.02f, b.Width * 0.36f, b.Height * 0.56f);
        using (var hp = Theme.RoundRect(head, head.Width / 2f)) g.FillPath(brush, hp);
        g.DrawArc(pen, b.X + b.Width * 0.18f, b.Y + b.Height * 0.28f, b.Width * 0.64f, b.Height * 0.56f, 20, 140);
        g.DrawLine(pen, P(0.5f, 0.82f), P(0.5f, 0.96f));
        if (!on || !enabled) g.DrawLine(pen, P(0.14f, 0.14f), P(0.86f, 0.9f)); // mute slash
    }

    private static void DrawTrash(Graphics g, RectangleF b, Color c)
    {
        PointF P(float x, float y) => new(b.X + x * b.Width, b.Y + y * b.Height);
        using var pen = new Pen(c, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLine(pen, P(0.10f, 0.24f), P(0.90f, 0.24f));   // lid
        g.DrawLine(pen, P(0.37f, 0.24f), P(0.37f, 0.11f));   // handle
        g.DrawLine(pen, P(0.63f, 0.24f), P(0.63f, 0.11f));
        g.DrawLine(pen, P(0.37f, 0.11f), P(0.63f, 0.11f));
        g.DrawLine(pen, P(0.20f, 0.24f), P(0.27f, 0.92f));   // can body
        g.DrawLine(pen, P(0.80f, 0.24f), P(0.73f, 0.92f));
        g.DrawLine(pen, P(0.27f, 0.92f), P(0.73f, 0.92f));
        g.DrawLine(pen, P(0.42f, 0.36f), P(0.44f, 0.82f));   // ribs
        g.DrawLine(pen, P(0.58f, 0.36f), P(0.56f, 0.82f));
    }
}
