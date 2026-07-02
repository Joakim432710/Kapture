using System.Drawing;
using System.Runtime.InteropServices;
using Screenshotter.Core;
using Screenshotter.Editor;
using Screenshotter.Recording;

namespace Screenshotter.App;

/// <summary>The settings window: a dark, toolbar-matching dialog with a left navigation rail and
/// grouping cards, built from owner-drawn themed controls. Content and the LoadFrom/SaveTo mapping
/// mirror <see cref="AppSettings"/> one-to-one.</summary>
public sealed class SettingsForm : Form
{
    private readonly AppSettings _settings;

    // Capture
    private readonly HotkeyBox _regionKey = new(), _fullKey = new(), _windowKey = new(), _monitorKey = new();
    private readonly ToggleSwitch _regionOn = new(), _fullOn = new(), _windowOn = new(), _monitorOn = new();
    private readonly ToggleSwitch _copy = new(), _save = new(), _showExplorer = new(), _notify = new();

    // Output
    private readonly ThemedTextField _folder = new(new TextBox { ReadOnly = true });
    private readonly ThemedTextField _pattern = new();
    private readonly FlatComboBox _format = new() { Width = 130 };
    private readonly ThemedSlider _quality = Slider(1, 100, 0, 1, "{0}");

    // Overlay
    private readonly ToggleSwitch _crosshair = new(), _magnifier = new();
    private readonly ThemedSlider _magZoom = Slider(2, 24, 0, 1, "×{0}");
    private readonly ThemedSlider _magSize = Slider(2, 40, 0, 1, "{0} px");
    private readonly ThemedSlider _dim = Slider(0, 100, 0, 1, "{0} %");
    private readonly ThemedSlider _toolbarScale = Slider(50, 300, 0, 5, "{0} %");
    private readonly ColorSwatchButton _accent = new();

    // Annotation
    private readonly FlatComboBox _defaultTool = new() { Width = 232 };
    private readonly ColorSwatchButton _defaultColor = new();
    private readonly ThemedSlider _defaultWidth = Slider(1, 24, 1, 0.5m, "{0} px");
    private readonly FlatComboBox _defaultFont = new() { Width = 210 };
    private readonly ThemedSlider _defaultFontSize = Slider(8, 96, 0, 1, "{0} px");
    private readonly ToggleSwitch _bold = new(), _italic = new();
    private readonly ThemedSlider _stepRadius = Slider(8, 60, 0, 1, "{0} px");
    private readonly ThemedSlider _brushWidth = Slider(8, 120, 0, 1, "{0} px");
    private readonly ThemedSlider _highlighter = Slider(5, 100, 0, 1, "{0} %");

    // Recording
    private readonly HotkeyBox _recordKey = new();
    private readonly ToggleSwitch _recordOn = new();
    private readonly ThemedSlider _recordFps = Slider(5, 60, 0, 1, "{0} fps");
    private readonly FlatComboBox _recordFormat = new() { Width = 130 };
    private readonly ToggleSwitch _recSystemAudio = new(), _recMic = new();

    private NavRail _rail = null!;
    private Panel _body = null!, _footer = null!;
    private readonly ThemedScrollPanel[] _pages = { new(), new(), new(), new(), new() };
    private readonly Dictionary<string, Font> _fontCache = new();
    private EditorTool _loadedDefaultTool;
    private bool _defaultToolRepresentable;

    private static readonly (EditorTool Tool, string Label)[] ToolChoices =
    {
        (EditorTool.Region, "Region (rectangle)"), (EditorTool.RegionEllipse, "Region (oval)"),
        (EditorTool.RegionFreehand, "Region (lasso)"), (EditorTool.Select, "Select"),
        (EditorTool.Rectangle, "Rectangle"), (EditorTool.Ellipse, "Ellipse"), (EditorTool.Line, "Line"),
        (EditorTool.Arrow, "Arrow"), (EditorTool.Freehand, "Pen"), (EditorTool.Highlight, "Highlighter"),
        (EditorTool.Step, "Step"), (EditorTool.Text, "Text"), (EditorTool.Blur, "Blur"),
        (EditorTool.Pixelate, "Pixelate"), (EditorTool.BlurBrush, "Blur brush"), (EditorTool.PixelateBrush, "Pixelate brush"),
    };

    private static readonly string[] FontChoices =
        { "Segoe UI", "Arial", "Calibri", "Consolas", "Comic Sans MS", "Times New Roman", "Verdana", "Georgia" };

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public SettingsForm(AppSettings settings)
    {
        _settings = settings;

        Text = "Kapture  -  Settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = ThemedFonts.Base;
        BackColor = Theme.FormBg;
        ForeColor = Theme.TextNormal;
        ClientSize = new Size(772, 564);

        BuildLayout();
        LoadFrom(settings);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try { int on = 1; if (DwmSetWindowAttribute(Handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(Handle, 19, ref on, 4); }
        catch { /* dark caption is cosmetic; ignore on older builds */ }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            // The per-family preview fonts are lazily created; the shared static fallback must not be disposed.
            foreach (Font f in _fontCache.Values)
                if (!ReferenceEquals(f, ThemedFonts.Base)) f.Dispose();
            _fontCache.Clear();
        }
        base.Dispose(disposing);
    }


    private void BuildLayout()
    {
        _body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.FormBg };
        var host = new Panel { Dock = DockStyle.Fill, BackColor = Theme.FormBg };
        foreach (ThemedScrollPanel p in _pages) { p.Dock = DockStyle.Fill; p.Visible = false; host.Controls.Add(p); }

        _rail = new NavRail { Dock = DockStyle.Left, Width = 180 };
        _rail.AddItem("Capture", NavGlyph.Capture);
        _rail.AddItem("Recording", NavGlyph.Recording);
        _rail.AddItem("Output", NavGlyph.Output);
        _rail.AddItem("Overlay", NavGlyph.Overlay);
        _rail.AddItem("Annotation", NavGlyph.Annotation);
        _rail.SelectedIndexChanged += (_, _) => ShowPage(_rail.SelectedIndex);

        _body.Controls.Add(host);
        _body.Controls.Add(_rail);

        _footer = new Panel { Dock = DockStyle.Bottom, Height = 58, BackColor = Theme.RailBg };
        _footer.Paint += (_, pe) => { using var pen = new Pen(Theme.On(Theme.RailBg, Theme.Hairline)); pe.Graphics.DrawLine(pen, 0, 0, _footer.Width, 0); };
        var save = new FlatButton { Text = "Save", Primary = true, Size = new Size(98, 34), DialogResult = DialogResult.OK, Margin = new Padding(10, 12, 16, 12) };
        var cancel = new FlatButton { Text = "Cancel", Size = new Size(98, 34), DialogResult = DialogResult.Cancel, Margin = new Padding(0, 12, 0, 12) };
        save.Click += (_, _) => SaveTo(_settings);
        var footerFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, BackColor = Theme.RailBg, Padding = new Padding(0, 12, 12, 0) };
        footerFlow.Controls.Add(save);   // right-most
        footerFlow.Controls.Add(cancel); // to the left of Save
        _footer.Controls.Add(footerFlow);

        BuildCapturePage(_pages[0]);
        BuildRecordingPage(_pages[1]);
        BuildOutputPage(_pages[2]);
        BuildOverlayPage(_pages[3]);
        BuildAnnotationPage(_pages[4]);

        Controls.Add(_body);   // Fill added first
        Controls.Add(_footer); // Bottom docked after, reserves its strip

        AcceptButton = save;
        CancelButton = cancel;

        ShowPage(0);
    }

    private void ShowPage(int index)
    {
        for (int i = 0; i < _pages.Length; i++) _pages[i].Visible = i == index;
        _rail.SelectedIndex = index;
        _pages[index].Relayout();
        _pages[index].ResetScroll();
    }

    // ---- pages ----

    private void BuildCapturePage(ThemedScrollPanel page)
    {
        var keys = new SettingsCard("Hotkeys");
        HotkeyRow(keys, "Region / annotate", _regionKey, _regionOn);
        HotkeyRow(keys, "Fullscreen", _fullKey, _fullOn);
        HotkeyRow(keys, "Active window", _windowKey, _windowOn);
        HotkeyRow(keys, "This monitor", _monitorKey, _monitorOn);
        page.AddCard(keys);

        var after = new SettingsCard("After capture");
        ToggleRow(after, _copy, "Copy to clipboard");
        ToggleRow(after, _save, "Save to file");
        ToggleRow(after, _showExplorer, "Reveal in Explorer after saving");
        ToggleRow(after, _notify, "Show capture notification");
        page.AddCard(after);
    }

    private void BuildRecordingPage(ThemedScrollPanel page)
    {
        var hotkey = new SettingsCard("Record hotkey");
        HotkeyRow(hotkey, "Record region", _recordKey, _recordOn);
        page.AddCard(hotkey);

        var video = new SettingsCard("Video");
        foreach (VideoFormat f in Enum.GetValues<VideoFormat>()) _recordFormat.Items.Add(f);
        Row(video, "Format", _recordFormat);
        _recordFps.Width = 244;
        Row(video, "Frame rate", _recordFps);
        page.AddCard(video);

        var audio = new SettingsCard("Audio");
        ToggleRow(audio, _recSystemAudio, "Capture system audio (what you hear)");
        ToggleRow(audio, _recMic, "Capture microphone");
        FullRow(audio, Hint("Recording needs ffmpeg (a bundled ffmpeg.exe next to Kapture, or on PATH)."));
        FullRow(audio, Hint("Videos save to the output folder as Recording_… ; press the record hotkey again to stop."));
        page.AddCard(audio);
    }

    private void BuildOutputPage(ThemedScrollPanel page)
    {
        var card = new SettingsCard("Output");
        _folder.Width = 190; _folder.Inner.ForeColor = Theme.TextMuted;
        var browse = new FlatButton { Text = "Browse…", Size = new Size(88, 30) };
        browse.Click += (_, _) => BrowseFolder();
        Row(card, "Folder", Pair(_folder, browse));
        _pattern.Width = 290; _pattern.Inner.Font = ThemedFonts.Mono;
        Row(card, "File name", _pattern);
        FullRow(card, Hint("Tokens:  %y year · %yy 2-digit · %mo month · %d day · %h hour · %mi min · %s sec"));
        FullRow(card, Hint("Example:  Screenshot_%y-%mo-%d_%h-%mi-%s"));
        foreach (ImageFileFormat f in Enum.GetValues<ImageFileFormat>()) _format.Items.Add(f);
        Row(card, "Format", _format);
        _quality.Width = 244;
        Row(card, "JPEG quality", _quality);
        _format.SelectedIndexChanged += (_, _) => _quality.Enabled = SelectedFormat() == ImageFileFormat.Jpeg;
        page.AddCard(card);
    }

    private void BuildOverlayPage(ThemedScrollPanel page)
    {
        var guides = new SettingsCard("Guides");
        ToggleRow(guides, _crosshair, "Show crosshair guides");
        ToggleRow(guides, _magnifier, "Show magnifier loupe");
        _magZoom.Width = 244; _magSize.Width = 244;
        Row(guides, "Magnifier zoom", _magZoom);
        Row(guides, "Magnifier sample", _magSize);
        page.AddCard(guides);

        var look = new SettingsCard("Appearance");
        _dim.Width = 244; _toolbarScale.Width = 244;
        Row(look, "Dim outside region", _dim);
        Row(look, "Accent colour", _accent);
        Row(look, "Toolbar scale", _toolbarScale);
        page.AddCard(look);
    }

    private void BuildAnnotationPage(ThemedScrollPanel page)
    {
        var tool = new SettingsCard("Tool");
        foreach ((EditorTool _, string label) in ToolChoices) _defaultTool.Items.Add(label);
        Row(tool, "Start with tool", _defaultTool);
        Row(tool, "Colour", _defaultColor);
        _defaultWidth.Width = 244;
        Row(tool, "Stroke width", _defaultWidth);
        page.AddCard(tool);

        var text = new SettingsCard("Text");
        foreach (string f in FontChoices) _defaultFont.Items.Add(f);
        _defaultFont.ItemFontProvider = o => FontFor(o.ToString()!);
        _defaultFontSize.Width = 244;
        Row(text, "Font", _defaultFont);
        Row(text, "Size", _defaultFontSize);
        ToggleRow(text, _bold, "Bold");
        ToggleRow(text, _italic, "Italic");
        page.AddCard(text);

        var sizes = new SettingsCard("Sizes");
        _stepRadius.Width = 244; _brushWidth.Width = 244; _highlighter.Width = 244;
        Row(sizes, "Step badge radius", _stepRadius);
        Row(sizes, "Redaction brush", _brushWidth);
        Row(sizes, "Highlighter opacity", _highlighter);
        FullRow(sizes, Hint("Colour palette and overlay font list are editable in settings.json."));
        page.AddCard(sizes);
    }

    // ---- load / save (same surface as before) ----

    private void LoadFrom(AppSettings s)
    {
        ApplyHotkey(_regionKey, _regionOn, s.RegionHotkey);
        ApplyHotkey(_fullKey, _fullOn, s.FullscreenHotkey);
        ApplyHotkey(_windowKey, _windowOn, s.ActiveWindowHotkey);
        ApplyHotkey(_monitorKey, _monitorOn, s.MonitorHotkey);
        _copy.Checked = s.CopyToClipboard;
        _save.Checked = s.SaveToFile;
        _showExplorer.Checked = s.ShowInExplorer;
        _notify.Checked = s.ShowNotification;

        ApplyHotkey(_recordKey, _recordOn, s.RecordHotkey);
        _recordFormat.SelectedItem = s.RecordFormat;
        _recordFps.Value = Math.Clamp(s.RecordFps, 5, 60);
        _recSystemAudio.Checked = s.RecordSystemAudio;
        _recMic.Checked = s.RecordMicrophone;

        _folder.Text = s.OutputFolder;
        _pattern.Text = s.NamePattern;
        _format.SelectedItem = s.ImageFormat;
        _quality.Value = Math.Clamp(s.JpegQuality, 1, 100);
        _quality.Enabled = s.ImageFormat == ImageFileFormat.Jpeg;

        _crosshair.Checked = s.ShowCrosshair;
        _magnifier.Checked = s.ShowMagnifier;
        _magZoom.Value = Math.Clamp(s.MagnifierZoom, 2, 24);
        _magSize.Value = Math.Clamp(s.MagnifierSize, 2, 40);
        _dim.Value = Math.Clamp((int)MathF.Round(s.DimOpacity * 100), 0, 100);
        _toolbarScale.Value = Math.Clamp((int)MathF.Round(s.ToolbarScale * 100), 50, 300);
        _accent.Color = ParseHtml(s.AccentColor, Color.DodgerBlue);

        _loadedDefaultTool = s.DefaultTool;
        int toolIdx = Array.FindIndex(ToolChoices, c => c.Tool == s.DefaultTool);
        _defaultToolRepresentable = toolIdx >= 0;
        _defaultTool.SelectedIndex = Math.Max(0, toolIdx);
        _defaultColor.Color = ParseHtml(s.DefaultColor, Color.FromArgb(237, 41, 56));
        _defaultWidth.Value = (decimal)Math.Clamp(s.DefaultStrokeWidth, 1f, 24f);
        if (!_defaultFont.Items.Contains(s.DefaultFontFamily)) _defaultFont.Items.Add(s.DefaultFontFamily);
        _defaultFont.SelectedIndex = Math.Max(0, _defaultFont.Items.IndexOf(s.DefaultFontFamily));
        _defaultFontSize.Value = Math.Clamp((int)MathF.Round(s.DefaultFontSize), 8, 96);
        _bold.Checked = s.DefaultBold;
        _italic.Checked = s.DefaultItalic;
        _stepRadius.Value = Math.Clamp((int)MathF.Round(s.StepBadgeRadius), 8, 60);
        _brushWidth.Value = Math.Clamp((int)MathF.Round(s.RedactionBrushWidth), 8, 120);
        _highlighter.Value = Math.Clamp((int)MathF.Round(s.HighlighterOpacity * 100), 5, 100);
    }

    private void SaveTo(AppSettings s)
    {
        s.RegionHotkey = ReadHotkey(_regionKey, _regionOn);
        s.FullscreenHotkey = ReadHotkey(_fullKey, _fullOn);
        s.ActiveWindowHotkey = ReadHotkey(_windowKey, _windowOn);
        s.MonitorHotkey = ReadHotkey(_monitorKey, _monitorOn);
        s.CopyToClipboard = _copy.Checked;
        s.SaveToFile = _save.Checked;
        s.ShowInExplorer = _showExplorer.Checked;
        s.ShowNotification = _notify.Checked;

        s.RecordHotkey = ReadHotkey(_recordKey, _recordOn);
        s.RecordFormat = _recordFormat.SelectedItem is VideoFormat vf ? vf : VideoFormat.Mp4;
        s.RecordFps = (int)_recordFps.Value;
        s.RecordSystemAudio = _recSystemAudio.Checked;
        s.RecordMicrophone = _recMic.Checked;

        s.OutputFolder = string.IsNullOrWhiteSpace(_folder.Text) ? s.OutputFolder : _folder.Text.Trim();
        s.NamePattern = string.IsNullOrWhiteSpace(_pattern.Text) ? s.NamePattern : _pattern.Text.Trim();
        s.ImageFormat = SelectedFormat();
        s.JpegQuality = (int)_quality.Value;

        s.ShowCrosshair = _crosshair.Checked;
        s.ShowMagnifier = _magnifier.Checked;
        s.MagnifierZoom = (int)_magZoom.Value;
        s.MagnifierSize = (int)_magSize.Value;
        s.DimOpacity = (float)_dim.Value / 100f;
        s.ToolbarScale = (float)_toolbarScale.Value / 100f;
        s.AccentColor = Hex(_accent.Color);

        // Don't clobber a persisted tool that isn't in the dropdown (e.g. ColorPicker), unless the
        // user actually moved the selection off the fallback row.
        if (_defaultToolRepresentable || _defaultTool.SelectedIndex != 0)
        {
            if (_defaultTool.SelectedIndex >= 0 && _defaultTool.SelectedIndex < ToolChoices.Length)
                s.DefaultTool = ToolChoices[_defaultTool.SelectedIndex].Tool;
        }
        else
        {
            s.DefaultTool = _loadedDefaultTool;
        }
        s.DefaultColor = Hex(_defaultColor.Color);
        s.DefaultStrokeWidth = (float)_defaultWidth.Value;
        s.DefaultFontFamily = _defaultFont.SelectedItem?.ToString() ?? "Segoe UI";
        s.DefaultFontSize = (float)_defaultFontSize.Value;
        s.DefaultBold = _bold.Checked;
        s.DefaultItalic = _italic.Checked;
        s.StepBadgeRadius = (float)_stepRadius.Value;
        s.RedactionBrushWidth = (float)_brushWidth.Value;
        s.HighlighterOpacity = (float)_highlighter.Value / 100f;
    }

    private ImageFileFormat SelectedFormat() => _format.SelectedItem is ImageFileFormat f ? f : ImageFileFormat.Png;

    private void BrowseFolder()
    {
        using var dialog = new FolderBrowserDialog { SelectedPath = _folder.Text };
        if (dialog.ShowDialog(this) == DialogResult.OK) _folder.Text = dialog.SelectedPath;
    }

    private Font FontFor(string family)
    {
        if (!_fontCache.TryGetValue(family, out Font? f))
        {
            try { f = new Font(family, 11f); } catch { f = ThemedFonts.Base; }
            _fontCache[family] = f;
        }
        return f;
    }

    // ---- row helpers ----

    private static void Row(SettingsCard card, string label, Control control)
    {
        int r = card.Body.RowCount;
        card.Body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        card.Body.Controls.Add(new Label
        {
            Text = label, AutoSize = true, ForeColor = Theme.TextNormal, BackColor = Theme.PanelBg,
            Font = ThemedFonts.Label, Anchor = AnchorStyles.Left, Margin = new Padding(0, 9, 12, 9),
        }, 0, r);
        control.Anchor = AnchorStyles.Left;
        control.Margin = new Padding(0, 6, 0, 6);
        card.Body.Controls.Add(control, 1, r);
        card.Body.RowCount++;
    }

    private static void FullRow(SettingsCard card, Control c)
    {
        int r = card.Body.RowCount;
        card.Body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        c.Anchor = AnchorStyles.Left;
        c.Margin = new Padding(0, 5, 0, 5);
        card.Body.Controls.Add(c, 0, r);
        card.Body.SetColumnSpan(c, 2);
        card.Body.RowCount++;
    }

    private static void ToggleRow(SettingsCard card, ToggleSwitch toggle, string label) =>
        FullRow(card, ToggleContent(toggle, label));

    private static void HotkeyRow(SettingsCard card, string label, HotkeyBox box, ToggleSwitch enabled)
    {
        var field = new ThemedTextField(box) { Width = 168 };
        field.Inner.ForeColor = Theme.TextPrimary;
        var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = Theme.PanelBg, Margin = System.Windows.Forms.Padding.Empty };
        field.Margin = new Padding(0, 0, 14, 0);
        enabled.Margin = new Padding(0, 5, 0, 0);
        row.Controls.Add(field);
        row.Controls.Add(enabled); // an on/off next to each hotkey - self-evident, no extra label
        Row(card, label, row);
    }

    private static Control ToggleContent(ToggleSwitch t, string label)
    {
        var p = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = Theme.PanelBg, Margin = System.Windows.Forms.Padding.Empty };
        t.Margin = new Padding(0, 1, 12, 1);
        p.Controls.Add(t);
        p.Controls.Add(new Label { Text = label, AutoSize = true, ForeColor = Theme.TextNormal, BackColor = Theme.PanelBg, Font = ThemedFonts.Label, Margin = new Padding(0, 4, 0, 0) });
        return p;
    }

    private static Control Pair(Control a, Control b)
    {
        var p = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = Theme.PanelBg, Margin = System.Windows.Forms.Padding.Empty };
        a.Margin = new Padding(0, 0, 8, 0);
        p.Controls.Add(a);
        p.Controls.Add(b);
        return p;
    }

    private static Label Hint(string text) => new()
    {
        Text = text, AutoSize = true, ForeColor = Theme.TextMuted, BackColor = Theme.PanelBg,
        Font = ThemedFonts.Base, Margin = new Padding(0, 2, 0, 2),
    };

    private static ThemedSlider Slider(decimal min, decimal max, int decimals, decimal inc, string unit) =>
        new() { Minimum = min, Maximum = max, DecimalPlaces = decimals, Increment = inc, UnitFormat = unit, Width = 244, Height = 30 };

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static Color ParseHtml(string? hex, Color fallback)
    {
        try { return string.IsNullOrWhiteSpace(hex) ? fallback : ColorTranslator.FromHtml(hex.Trim()); }
        catch { return fallback; }
    }

    private static void ApplyHotkey(HotkeyBox box, ToggleSwitch enabled, HotkeyBinding b)
    {
        box.SetBinding(b.Modifiers, b.Vk);
        enabled.Checked = b.Enabled;
    }

    private static HotkeyBinding ReadHotkey(HotkeyBox box, ToggleSwitch enabled) =>
        new(enabled.Checked && box.Vk != 0, box.Modifiers, box.Vk);
}
