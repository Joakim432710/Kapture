using System.Numerics;
using System.Runtime.InteropServices;
using Screenshotter.Capture;
using Screenshotter.Core;
using Screenshotter.Editor;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using DxgiAlphaMode = Vortice.DXGI.AlphaMode;
using D2DAlphaMode = Vortice.DCommon.AlphaMode;

namespace Screenshotter.Overlay;

/// <summary>
/// The unified capture surface (ShareX-style): a single borderless, top-most window spanning the
/// whole virtual desktop in raw physical pixels, rendered with a flip-model swap chain + Direct2D.
/// A floating toolbar offers a Region tool (defines the crop) and annotation tools (rectangle,
/// ellipse, line, arrow) you draw directly on the frozen screen. Capture flattens the chosen region
/// — snapshot plus the annotations within it — into a new <see cref="CapturedFrame"/>.
///
/// All editing coordinates are overlay-local pixels (0,0 = virtual-desktop top-left); since the
/// window sits at the virtual origin, mouse client coordinates already equal local coordinates.
/// </summary>
public sealed class OverlayWindow : IDisposable
{
    private const string ClassNameText = "ScreenshotterOverlayWindow";

    private static readonly Win32.WndProc StaticWndProcDelegate = StaticWndProc;
    private static nint s_classNamePtr;
    private static bool s_classRegistered;
    private static OverlayWindow? s_current;

    private readonly Direct2DContext _d2d;
    private readonly OverlayOptions _opt;
    private readonly CapturedFrame _frame;
    private readonly int _w, _h; // virtual desktop size (local pixels)
    private readonly ShapeDocument _doc = new();
    private readonly EditorToolbar _toolbar = new();

    private ID2D1Bitmap? _snapshot;
    private IDXGISwapChain1? _swapChain;
    private nint _hwnd;

    private EditorTool _tool = EditorTool.Region;
    private EditorTool _toolBeforePicker = EditorTool.Region;
    private ShapeStyle _style = ShapeStyle.Default;
    private TextOptions _textOptions = TextOptions.Default;
    private ImageFileFormat _format;
    private int _jpegQuality;
    private RegionSelection? _region;
    private RegionSelection? _regionBefore;
    private Shape? _preview;
    private TextShape? _editingText;
    private Vector2 _cursor;
    private int _cursorDpi = 96;

    private bool _regionDragging, _drawing, _moving, _resizing;
    private int _resizeHandle;
    private Vector2 _lastCanvas;
    private object? _transformBefore;

    private float _uiScale = 1f;
    private Vector2 _toolbarOrigin;
    private float _toolbarWidth;

    private enum Popup { None, Color, Format, Font, RecordFormat }
    private Popup _popup;
    private bool _widthDragging;
    private bool _fontDragging;
    private bool _wasOverToolbar;
    private Vector2 _hoverPos;

    private CapturedFrame? _result;

    // Device-dependent resources.
    private ID2D1SolidColorBrush _dim = null!, _accent = null!, _crosshair = null!, _white = null!,
        _textBg = null!, _barBrush = null!, _barBorder = null!, _btnHover = null!, _btnActiveBg = null!,
        _icon = null!, _iconActive = null!, _sepBrush = null!, _sliderTrack = null!, _sliderFill = null!,
        _textBrush = null!, _shapeBrush = null!;
    private IDWriteTextFormat _btnFormat = null!, _readoutFormat = null!, _monoFormat = null!, _boldFormat = null!, _italicFormat = null!;
    private ID2D1StrokeStyle _iconStroke = null!, _dashStroke = null!;
    private EditorDrawContext _dc = null!;

    public OverlayWindow(Direct2DContext d2d, CapturedFrame frame, OverlayOptions? options = null)
    {
        _opt = options ?? new OverlayOptions();
        _d2d = d2d;
        _frame = frame;
        _w = frame.VirtualBounds.Width;
        _h = frame.VirtualBounds.Height;
        _format = _opt.Format;
        _jpegQuality = _opt.JpegQuality;
        _tool = _opt.RegionPickOnly ? EditorTool.Region : _opt.DefaultTool;
        _recSys = _opt.RecordSystemAudio;
        _recMic = _opt.RecordMicrophone;
        _recFps = Math.Clamp(_opt.RecordFps, 5, 60);
        _recFmt = Math.Clamp(_opt.RecordFormatIndex, 0, RecFormats.Length - 1);
        _toolBeforePicker = _opt.DefaultTool == EditorTool.ColorPicker ? EditorTool.Region : _opt.DefaultTool;
        _style = new ShapeStyle { StrokeColor = _opt.DefaultColor, StrokeWidth = _opt.DefaultStrokeWidth, FillColor = null };
        _textOptions = _opt.DefaultText;
    }

    /// <summary>The output format/quality the user picked in the toolbar (read after <see cref="ShowAndCapture"/>).</summary>
    public ImageFileFormat ChosenFormat => _format;
    public int ChosenJpegQuality => _jpegQuality;

    /// <summary>True when the user pressed the toolbar's Settings button (capture was cancelled to open settings).</summary>
    public bool SettingsRequested { get; private set; }

    /// <summary>In <see cref="OverlayOptions.RegionPickOnly"/> mode, the chosen rectangle in
    /// virtual-desktop pixels (null if cancelled). Read after <see cref="ShowAndCapture"/>.</summary>
    public PixelRect? PickedRegion { get; private set; }

    // Record-setup toolbar state (RegionPickOnly + RecordSetup): audio/fps/format chosen before the drag.
    private static readonly string[] RecFormats = { "MP4", "GIF", "WebM" };
    private static readonly int[] FpsPresets = { 15, 24, 30, 60 };
    private bool _recSys, _recMic;
    private int _recFps = 30, _recFmt;
    private Rect _recBarRect, _recSpkRect, _recMicRect, _recFmtRect, _recFpsRect, _recFpsMinus, _recFpsVal, _recFpsPlus, _recGearRect;
    public bool RecordSystemAudio => _recSys;
    public bool RecordMicrophone => _recMic;
    public int RecordFps => _recFps;
    public int RecordFormatIndex => _recFmt;

    /// <summary>Shows the surface and runs its loop. Returns the flattened annotated crop, or null if cancelled.</summary>
    public CapturedFrame? ShowAndCapture()
    {
        _snapshot = _d2d.CreateSnapshotBitmap(_frame);
        ComputeLayout();
        CreateResources();

        s_current = this;
        try
        {
            CreateOverlayWindow();
            CreateSwapChain();
            RenderFrame();
            Win32.ShowWindow(_hwnd, Win32.SW_SHOW);
            Win32.SetForegroundWindow(_hwnd);

            while (Win32.GetMessageW(out Win32.MSG msg, 0, 0, 0) > 0)
            {
                Win32.TranslateMessage(msg);
                Win32.DispatchMessageW(msg);
            }
        }
        finally
        {
            s_current = null;
        }
        return _result;
    }

    private void ComputeLayout()
    {
        (int wx, int wy, int ww, int wh) = Win32.PrimaryWorkArea();
        _uiScale = (Win32.DpiForPoint(wx + ww / 2, wy + wh / 2) / 96f) * Math.Clamp(_opt.ToolbarScale, 0.5f, 3f);
        if (_opt.RegionPickOnly) { _toolbarWidth = 0; if (_opt.RecordSetup) LayoutRecordToolbar(); return; } // no annotation toolbar when just picking
        RelayoutToolbar();
    }

    // The pre-recording toolbar: a top-centre pill with system-audio + mic toggles, a format dropdown,
    // an fps stepper and a settings gear.
    private void LayoutRecordToolbar()
    {
        float s = _uiScale;
        float h = 46f * s, btnH = 34f * s, pad = 8f * s, gap = 6f * s, grp = 14f * s;
        float spkW = 152f * s, micW = 92f * s, fmtW = 84f * s, fpsBtn = 30f * s, fpsVal = 66f * s, gearW = 34f * s;
        float fpsW = fpsBtn * 2f + fpsVal;
        float w = pad + spkW + gap + micW + grp + fmtW + gap + fpsW + grp + gearW + pad;
        float x = (_w - w) / 2f, y = 24f * s;
        _recBarRect = new Rect(x, y, w, h);
        float by = y + (h - btnH) / 2f, cx = x + pad;
        _recSpkRect = new Rect(cx, by, spkW, btnH); cx += spkW + gap;
        _recMicRect = new Rect(cx, by, micW, btnH); cx += micW + grp;
        _recFmtRect = new Rect(cx, by, fmtW, btnH); cx += fmtW + gap;
        _recFpsRect = new Rect(cx, by, fpsW, btnH);
        _recFpsMinus = new Rect(cx, by, fpsBtn, btnH);
        _recFpsVal = new Rect(cx + fpsBtn, by, fpsVal, btnH);
        _recFpsPlus = new Rect(cx + fpsBtn + fpsVal, by, fpsBtn, btnH);
        cx += fpsW + grp;
        _recGearRect = new Rect(cx, y + (h - gearW) / 2f, gearW, gearW);
    }

    // The toolbar grows a contextual third row (font/size/bold/italic) while the Text tool is active.
    private void RelayoutToolbar()
    {
        _toolbar.Layout(_uiScale, _tool == EditorTool.Text);
        _toolbarWidth = _toolbar.Width;
        _toolbarOrigin = new Vector2((_w - _toolbarWidth) / 2f, 24f * _uiScale);
    }

    private void CreateResources()
    {
        ID2D1DeviceContext ctx = _d2d.Context;
        Color4 accent = _opt.AccentColor;
        _dim = ctx.CreateSolidColorBrush(new Color4(0f, 0f, 0f, Math.Clamp(_opt.DimOpacity, 0f, 1f)));
        _accent = ctx.CreateSolidColorBrush(accent);
        _crosshair = ctx.CreateSolidColorBrush(new Color4(accent.R, accent.G, accent.B, 0.55f));
        _white = ctx.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 1f));
        _textBg = ctx.CreateSolidColorBrush(new Color4(0f, 0f, 0f, 0.78f));

        // Dark-theme toolbar palette.
        _barBrush = ctx.CreateSolidColorBrush(new Color4(0.12f, 0.13f, 0.15f, 0.97f));
        _barBorder = ctx.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.09f));
        _btnHover = ctx.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.11f));
        _btnActiveBg = ctx.CreateSolidColorBrush(new Color4(0.22f, 0.55f, 0.98f, 0.34f));
        _icon = ctx.CreateSolidColorBrush(new Color4(0.87f, 0.88f, 0.91f, 1f));
        _iconActive = ctx.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 1f));
        _sepBrush = ctx.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.11f));
        _sliderTrack = ctx.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.20f));
        _sliderFill = ctx.CreateSolidColorBrush(new Color4(0.30f, 0.62f, 1f, 1f));
        _textBrush = ctx.CreateSolidColorBrush(new Color4(0.95f, 0.95f, 0.97f, 1f));
        _shapeBrush = ctx.CreateSolidColorBrush(new Color4(1f, 0f, 0f, 1f));

        _iconStroke = ctx.Factory.CreateStrokeStyle(new StrokeStyleProperties
        {
            StartCap = CapStyle.Round, EndCap = CapStyle.Round, DashCap = CapStyle.Round, LineJoin = LineJoin.Round,
        }, Array.Empty<float>());
        _dashStroke = ctx.Factory.CreateStrokeStyle(new StrokeStyleProperties
        {
            StartCap = CapStyle.Round, EndCap = CapStyle.Round, DashCap = CapStyle.Round, LineJoin = LineJoin.Round,
            DashStyle = DashStyle.Dash,
        }, Array.Empty<float>());

        _btnFormat = MakeFormat("Segoe UI", FontWeight.SemiBold, 14f * _uiScale, centered: true);
        _readoutFormat = MakeFormat("Segoe UI", FontWeight.SemiBold, 15f * _uiScale, centered: false);
        _monoFormat = MakeFormat("Consolas", FontWeight.Normal, 13f * _uiScale, centered: false);
        _boldFormat = MakeFormat("Segoe UI", FontWeight.Bold, 16f * _uiScale, centered: true);
        _italicFormat = MakeFormat("Segoe UI", FontWeight.SemiBold, 16f * _uiScale, centered: true, italic: true);
        _dc = new EditorDrawContext(ctx, _shapeBrush, _d2d.DWriteFactory) { Background = _snapshot };
    }

    private IDWriteTextFormat MakeFormat(string family, FontWeight weight, float size, bool centered, bool italic = false)
    {
        IDWriteTextFormat f = _d2d.DWriteFactory.CreateTextFormat(family, null, weight,
            italic ? FontStyle.Italic : FontStyle.Normal, FontStretch.Normal, size, "en-us");
        if (centered) { f.TextAlignment = TextAlignment.Center; f.ParagraphAlignment = ParagraphAlignment.Center; }
        return f;
    }

    private void CreateOverlayWindow()
    {
        nint hInstance = Win32.GetModuleHandleW(null);
        EnsureClassRegistered(hInstance);
        PixelRect v = _frame.VirtualBounds;
        _hwnd = Win32.CreateWindowExW(Win32.WS_EX_TOPMOST | Win32.WS_EX_TOOLWINDOW, s_classNamePtr, "Kapture",
            Win32.WS_POPUP, v.Left, v.Top, v.Width, v.Height, 0, 0, hInstance, 0);
        if (_hwnd == 0)
            throw new InvalidOperationException($"CreateWindowEx failed (0x{Marshal.GetLastWin32Error():X}).");
    }

    private static void EnsureClassRegistered(nint hInstance)
    {
        if (s_classRegistered) return;
        s_classNamePtr = Marshal.StringToHGlobalUni(ClassNameText);
        var wc = new Win32.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<Win32.WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(StaticWndProcDelegate),
            hInstance = hInstance,
            hCursor = Win32.LoadCursorW(0, Win32.IDC_CROSS),
            lpszClassName = s_classNamePtr,
        };
        Win32.RegisterClassExW(wc);
        s_classRegistered = true;
    }

    private void CreateSwapChain()
    {
        using IDXGIDevice dxgiDevice = _d2d.D3DDevice.QueryInterface<IDXGIDevice>();
        using IDXGIAdapter adapter = dxgiDevice.GetAdapter();
        using IDXGIFactory2 factory = adapter.GetParent<IDXGIFactory2>();
        var desc = new SwapChainDescription1
        {
            Width = (uint)_w,
            Height = (uint)_h,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Usage.RenderTargetOutput,
            BufferCount = 2,
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.FlipDiscard,
            AlphaMode = DxgiAlphaMode.Ignore,
        };
        _swapChain = factory.CreateSwapChainForHwnd(_d2d.D3DDevice, _hwnd, desc);
    }

    private void RenderFrame()
    {
        using IDXGISurface surface = _swapChain!.GetBuffer<IDXGISurface>(0);
        var props = new BitmapProperties1(new PixelFormat(Format.B8G8R8A8_UNorm, D2DAlphaMode.Ignore),
            96f, 96f, BitmapOptions.Target | BitmapOptions.CannotDraw);
        using ID2D1Bitmap1 target = _d2d.Context.CreateBitmapFromDxgiSurface(surface, props);

        ID2D1DeviceContext ctx = _d2d.Context;
        ctx.Target = target;
        ctx.BeginDraw();
        ctx.Transform = Matrix3x2.Identity;

        var full = new Rect(0, 0, _w, _h);
        ctx.DrawBitmap(_snapshot!, full, 1f, BitmapInterpolationMode.Linear, full);

        using ID2D1Geometry? regionGeom = _region?.CreateGeometry(ctx.Factory);
        DrawDim(ctx, regionGeom);

        // Annotations draw on top of the dim so they stay full-colour everywhere (ShareX-style).
        foreach (Shape s in _doc.Shapes) s.Render(_dc);
        _preview?.Render(_dc);
        _editingText?.Render(_dc);

        DrawRegionChrome(ctx, regionGeom);
        DrawEditingCaret(ctx);
        if (IsRegionTool(_tool) || _tool == EditorTool.ColorPicker)
        {
            // Suppress the crosshair/magnifier while the cursor sits on the record-setup pill or its popup.
            bool overRecordUi = _opt.RegionPickOnly && _opt.RecordSetup && InToolbarOrPopup(_hoverPos);
            if (!overRecordUi)
            {
                if (_opt.ShowCrosshair) DrawCrosshair(ctx);
                if (_opt.ShowMagnifier) DrawMagnifier(ctx);
            }
        }
        if (_tool == EditorTool.Select) DrawShapeHandles(ctx);
        if (!_opt.RegionPickOnly) DrawToolbar(ctx);
        if (_opt.RegionPickOnly && _opt.RecordSetup) DrawRecordToolbar(ctx);

        ctx.EndDraw();
        ctx.Target = null;
        _swapChain.Present(1, PresentFlags.None);
    }

    private void DrawDim(ID2D1DeviceContext ctx, ID2D1Geometry? regionGeom)
    {
        var full = new Rect(0, 0, _w, _h);
        ctx.FillRectangle(full, _dim);
        if (_region is not { } region || regionGeom is null) return;

        // Un-dim inside the region by redrawing the snapshot, clipped to the region geometry.
        RectF b = region.Bounds;
        var layer = new LayerParameters
        {
            ContentBounds = new Vortice.RawRectF(b.Left, b.Top, b.Right, b.Bottom),
            GeometricMask = regionGeom,
            MaskAntialiasMode = AntialiasMode.PerPrimitive,
            MaskTransform = Matrix3x2.Identity,
            Opacity = 1f,
        };
        ctx.PushLayer(layer, null);
        ctx.DrawBitmap(_snapshot!, full, 1f, BitmapInterpolationMode.Linear, full);
        ctx.PopLayer();
    }

    private void DrawRegionChrome(ID2D1DeviceContext ctx, ID2D1Geometry? regionGeom)
    {
        if (_region is not { } region || regionGeom is null) return;
        RectF b = region.Bounds;
        float scale = _cursorDpi / 96f;
        ctx.DrawGeometry(regionGeom, _accent, 1.5f * scale);

        string text = $"{(int)b.Width} × {(int)b.Height}";
        float th = 24f * scale, tw = 120f * scale;
        float tx = b.Left, ty = b.Top - th - 4f * scale;
        if (ty < 0) ty = b.Top + 4f * scale;
        ctx.FillRectangle(new Rect(tx, ty, tw, th), _textBg);
        ctx.DrawText(text, _readoutFormat, new Rect(tx + 8f * scale, ty + 3f * scale, tx + tw, ty + th), _white);
    }

    private static bool IsRegionTool(EditorTool tool) =>
        tool is EditorTool.Region or EditorTool.RegionEllipse or EditorTool.RegionFreehand;

    private static RegionKind RegionKindFor(EditorTool tool) => tool switch
    {
        EditorTool.RegionEllipse => RegionKind.Ellipse,
        EditorTool.RegionFreehand => RegionKind.Freehand,
        _ => RegionKind.Rectangle,
    };

    private void DrawCrosshair(ID2D1DeviceContext ctx)
    {
        float scale = _cursorDpi / 96f;
        ctx.DrawLine(new Vector2(0, _cursor.Y), new Vector2(_w, _cursor.Y), _crosshair, 1f * scale);
        ctx.DrawLine(new Vector2(_cursor.X, 0), new Vector2(_cursor.X, _h), _crosshair, 1f * scale);
    }

    private void DrawMagnifier(ID2D1DeviceContext ctx)
    {
        float scale = _cursorDpi / 96f;
        int half = Math.Clamp(_opt.MagnifierSourceHalf, 2, 40);
        int zoom = Math.Clamp(_opt.MagnifierZoom, 2, 24);
        int srcSize = half * 2 + 1;
        float loupe = srcSize * zoom * scale;
        float margin = 28f * scale;
        float lx = _cursor.X + margin, ly = _cursor.Y + margin;
        if (lx + loupe > _w) lx = _cursor.X - margin - loupe;
        if (ly + loupe > _h) ly = _cursor.Y - margin - loupe;

        var dest = new Rect(lx, ly, loupe, loupe);
        var src = new Rect(_cursor.X - half - 0.5f, _cursor.Y - half - 0.5f, srcSize, srcSize);
        ctx.PushAxisAlignedClip(dest, AntialiasMode.Aliased);
        ctx.DrawBitmap(_snapshot!, dest, 1f, BitmapInterpolationMode.NearestNeighbor, src);
        ctx.PopAxisAlignedClip();
        float cell = zoom * scale;
        ctx.DrawRectangle(new Rect(lx + half * cell, ly + half * cell, cell, cell), _accent, 1f * scale);
        ctx.DrawRectangle(dest, _white, 1.5f * scale);
    }

    private void DrawShapeHandles(ID2D1DeviceContext ctx)
    {
        if (_doc.Selected is not { } sel) return;
        float h = _opt.HandleSize * _uiScale;
        ctx.DrawRectangle(sel.Bounds.ToRect(), _accent, 1f * _uiScale);
        foreach (ShapeHandle handle in sel.GetHandles())
        {
            var r = new Rect(handle.Position.X - h / 2, handle.Position.Y - h / 2, h, h);
            ctx.FillRectangle(r, _white);
            ctx.DrawRectangle(r, _accent, 1.5f * _uiScale);
        }
    }

    private void DrawEditingCaret(ID2D1DeviceContext ctx)
    {
        if (_editingText is not { } t) return;
        RectF b = t.Bounds;
        var box = new Rect(b.Left - 4 * _uiScale, b.Top - 2 * _uiScale, b.Width + 8 * _uiScale, b.Height + 4 * _uiScale);
        ctx.DrawRectangle(box, _accent, 1f * _uiScale);
        float caretX = b.Right + 1f;
        ctx.DrawLine(new Vector2(caretX, b.Top), new Vector2(caretX, b.Bottom), _accent, 1.5f * _uiScale);
    }

    private void DrawToolbar(ID2D1DeviceContext ctx)
    {
        float ox = _toolbarOrigin.X, oy = _toolbarOrigin.Y;
        float radius = 9f * _uiScale;
        var panel = new RoundedRectangle
        {
            Rect = new Rect(ox, oy, _toolbarWidth, _toolbar.Height),
            RadiusX = radius, RadiusY = radius,
        };
        ctx.FillRoundedRectangle(panel, _barBrush);
        ctx.DrawRoundedRectangle(panel, _barBorder, 1f * _uiScale);

        Vector2 hover = _hoverPos - _toolbarOrigin;
        foreach (ToolbarItem it in _toolbar.Items)
        {
            var rect = new Rect(it.Rect.Left + ox, it.Rect.Top + oy, it.Rect.Width, it.Rect.Height);
            bool hovered = it.Rect.Contains(hover);
            switch (it.Kind)
            {
                case ToolbarItemKind.Separator:
                    float cx = rect.X + rect.Width / 2f;
                    ctx.DrawLine(new Vector2(cx, rect.Y + 5f * _uiScale), new Vector2(cx, rect.Y + rect.Height - 5f * _uiScale), _sepBrush, 1f * _uiScale);
                    break;

                case ToolbarItemKind.Icon:
                    bool active = it.IsToolSelector && EditorToolbar.ToolFor(it.Action) == _tool;
                    DrawButtonBg(ctx, rect, active, hovered);
                    float gs = rect.Width * 0.54f;
                    var go = new Vector2(rect.X + (rect.Width - gs) / 2f, rect.Y + (rect.Height - gs) / 2f);
                    ToolbarIcons.Draw(ctx, it.Icon, go, gs, active ? _iconActive : _icon, 1.7f * _uiScale, _iconStroke, _dashStroke);
                    break;

                case ToolbarItemKind.Color:
                    DrawButtonBg(ctx, rect, false, hovered);
                    var swatch = new RoundedRectangle { Rect = Inset(rect, 5f * _uiScale), RadiusX = 4f * _uiScale, RadiusY = 4f * _uiScale };
                    _shapeBrush.Color = Opaque(_style.StrokeColor);
                    ctx.FillRoundedRectangle(swatch, _shapeBrush);
                    ctx.DrawRoundedRectangle(swatch, _white, 1.3f * _uiScale);
                    break;

                case ToolbarItemKind.Width:
                    DrawWidthSlider(ctx, rect);
                    break;

                case ToolbarItemKind.Format:
                    DrawButtonBg(ctx, rect, _popup == Popup.Format, hovered || _popup == Popup.Format);
                    ctx.DrawText($"{FormatLabel(_format)}  ▾", _btnFormat, rect, _textBrush);
                    break;

                case ToolbarItemKind.Font:
                    DrawButtonBg(ctx, rect, _popup == Popup.Font, hovered || _popup == Popup.Font);
                    using (IDWriteTextFormat ff = MakeFormat(_textOptions.FontFamily, FontWeight.SemiBold, 14f * _uiScale, centered: true))
                        ctx.DrawText($"{_textOptions.FontFamily}  ▾", ff, Inset(rect, 6f * _uiScale), _textBrush);
                    break;

                case ToolbarItemKind.FontSize:
                    DrawFontSizeSlider(ctx, rect);
                    break;

                case ToolbarItemKind.Bold:
                    DrawButtonBg(ctx, rect, _textOptions.Bold, hovered || _textOptions.Bold);
                    ctx.DrawText("B", _boldFormat, rect, _textOptions.Bold ? _iconActive : _textBrush);
                    break;

                case ToolbarItemKind.Italic:
                    DrawButtonBg(ctx, rect, _textOptions.Italic, hovered || _textOptions.Italic);
                    ctx.DrawText("I", _italicFormat, rect, _textOptions.Italic ? _iconActive : _textBrush);
                    break;
            }
        }

        if (_popup == Popup.Color) DrawColorPopup(ctx);
        else if (_popup == Popup.Format) DrawFormatPopup(ctx);
        else if (_popup == Popup.Font) DrawFontPopup(ctx);
    }

    private void DrawButtonBg(ID2D1DeviceContext ctx, Rect rect, bool active, bool hovered)
    {
        if (!active && !hovered) return;
        var rr = new RoundedRectangle { Rect = rect, RadiusX = 6f * _uiScale, RadiusY = 6f * _uiScale };
        ctx.FillRoundedRectangle(rr, active ? _btnActiveBg : _btnHover);
    }

    private void DrawWidthSlider(ID2D1DeviceContext ctx, Rect rect)
    {
        float thumbR = 7f * _uiScale;
        float cy = rect.Y + rect.Height / 2f;
        float x0 = rect.X + thumbR + 2f * _uiScale;
        float x1 = rect.X + rect.Width - thumbR - 2f * _uiScale;
        ctx.DrawLine(new Vector2(x0, cy), new Vector2(x1, cy), _sliderTrack, 4f * _uiScale, _iconStroke);
        float t = Math.Clamp((_style.StrokeWidth - EditorToolbar.MinWidth) / (EditorToolbar.MaxWidth - EditorToolbar.MinWidth), 0f, 1f);
        float tx = x0 + t * (x1 - x0);
        ctx.DrawLine(new Vector2(x0, cy), new Vector2(tx, cy), _sliderFill, 4f * _uiScale, _iconStroke);
        ctx.FillEllipse(new Ellipse(new Vector2(tx, cy), thumbR, thumbR), _white);
    }

    private void DrawFontSizeSlider(ID2D1DeviceContext ctx, Rect rect)
    {
        float thumbR = 7f * _uiScale, readoutW = 42f * _uiScale, cy = rect.Y + rect.Height / 2f;
        float x0 = rect.X + thumbR + 2f * _uiScale;
        float x1 = rect.X + rect.Width - readoutW - thumbR;
        ctx.DrawLine(new Vector2(x0, cy), new Vector2(x1, cy), _sliderTrack, 4f * _uiScale, _iconStroke);
        float t = Math.Clamp((_textOptions.FontSize - EditorToolbar.MinFont) / (EditorToolbar.MaxFont - EditorToolbar.MinFont), 0f, 1f);
        float tx = x0 + t * (x1 - x0);
        ctx.DrawLine(new Vector2(x0, cy), new Vector2(tx, cy), _sliderFill, 4f * _uiScale, _iconStroke);
        ctx.FillEllipse(new Ellipse(new Vector2(tx, cy), thumbR, thumbR), _white);
        ctx.DrawText($"{(int)_textOptions.FontSize} px", _btnFormat, new Rect(rect.X + rect.Width - readoutW, rect.Y, readoutW, rect.Height), _textBrush);
    }

    private void DrawColorPopup(ID2D1DeviceContext ctx)
    {
        (Rect panel, Rect[] cells, Rect eye) = ColorPopupLayout();
        DrawPopupPanel(ctx, panel);
        for (int i = 0; i < cells.Length; i++)
        {
            _shapeBrush.Color = _opt.Palette[i];
            var rr = new RoundedRectangle { Rect = cells[i], RadiusX = 4f * _uiScale, RadiusY = 4f * _uiScale };
            ctx.FillRoundedRectangle(rr, _shapeBrush);
            bool sel = ColorsClose(_opt.Palette[i], _style.StrokeColor);
            ctx.DrawRoundedRectangle(rr, sel ? _white : _barBorder, (sel ? 2f : 1f) * _uiScale);
        }
        bool eh = In(eye, _hoverPos);
        var er = new RoundedRectangle { Rect = eye, RadiusX = 5f * _uiScale, RadiusY = 5f * _uiScale };
        ctx.FillRoundedRectangle(er, eh ? _btnHover : _sepBrush);
        float gsz = eye.Height * 0.58f;
        ToolbarIcons.Draw(ctx, ToolIcon.Eyedropper, new Vector2(eye.X + 7f * _uiScale, eye.Y + (eye.Height - gsz) / 2f), gsz, _icon, 1.7f * _uiScale, _iconStroke, _dashStroke);
        ctx.DrawText("Pick from screen", _btnFormat, new Rect(eye.X + eye.Height, eye.Y, eye.Width - eye.Height, eye.Height), _textBrush);
    }

    private void DrawFormatPopup(ID2D1DeviceContext ctx)
    {
        (Rect panel, Rect[] rows, ImageFileFormat[] fmts) = FormatPopupLayout();
        DrawPopupPanel(ctx, panel);
        for (int i = 0; i < rows.Length; i++)
        {
            if (In(rows[i], _hoverPos))
                ctx.FillRoundedRectangle(new RoundedRectangle { Rect = rows[i], RadiusX = 5f * _uiScale, RadiusY = 5f * _uiScale }, _btnHover);
            ctx.DrawText(FormatLabel(fmts[i]), _btnFormat, rows[i], fmts[i] == _format ? _sliderFill : _textBrush);
        }
    }

    private void DrawFontPopup(ID2D1DeviceContext ctx)
    {
        (Rect panel, Rect[] rows) = FontPopupLayout();
        DrawPopupPanel(ctx, panel);
        for (int i = 0; i < rows.Length; i++)
        {
            if (In(rows[i], _hoverPos))
                ctx.FillRoundedRectangle(new RoundedRectangle { Rect = rows[i], RadiusX = 5f * _uiScale, RadiusY = 5f * _uiScale }, _btnHover);
            bool sel = _opt.FontFamilies[i] == _textOptions.FontFamily;
            using IDWriteTextFormat ff = MakeFormat(_opt.FontFamilies[i], FontWeight.SemiBold, 16f * _uiScale, centered: true);
            ctx.DrawText(_opt.FontFamilies[i], ff, rows[i], sel ? _sliderFill : _textBrush);
        }
    }

    private void DrawPopupPanel(ID2D1DeviceContext ctx, Rect panel)
    {
        var rr = new RoundedRectangle { Rect = panel, RadiusX = 8f * _uiScale, RadiusY = 8f * _uiScale };
        ctx.FillRoundedRectangle(rr, _barBrush);
        ctx.DrawRoundedRectangle(rr, _barBorder, 1f * _uiScale);
    }

    private (Rect panel, Rect[] cells, Rect eye) ColorPopupLayout()
    {
        const int cols = 8;
        int count = Math.Max(1, _opt.Palette.Length);
        int rows = (count + cols - 1) / cols;
        float cs = 22f * _uiScale, g = 5f * _uiScale, pp = 9f * _uiScale, eyeH = 26f * _uiScale, gap = 8f * _uiScale;
        float gridW = cols * cs + (cols - 1) * g;
        float panelW = gridW + pp * 2f;
        float panelH = pp * 2f + rows * cs + (rows - 1) * g + gap + eyeH;
        float px = Math.Clamp(_toolbarOrigin.X + _toolbar.ColorRect.Left, 4f * _uiScale, _w - panelW - 4f * _uiScale);
        float py = _toolbarOrigin.Y + _toolbar.ColorRect.Bottom + 6f * _uiScale;
        var cells = new Rect[count];
        for (int i = 0; i < count; i++)
        {
            int r = i / cols, c = i % cols;
            cells[i] = new Rect(px + pp + c * (cs + g), py + pp + r * (cs + g), cs, cs);
        }
        var eye = new Rect(px + pp, py + pp + rows * cs + (rows - 1) * g + gap, gridW, eyeH);
        return (new Rect(px, py, panelW, panelH), cells, eye);
    }

    private (Rect panel, Rect[] rows, ImageFileFormat[] fmts) FormatPopupLayout()
    {
        var fmts = new[] { ImageFileFormat.Png, ImageFileFormat.Jpeg, ImageFileFormat.Bmp };
        float rowH = 30f * _uiScale, pp = 5f * _uiScale;
        float w = MathF.Max(_toolbar.FormatRect.Width, 84f * _uiScale);
        float panelW = w + pp * 2f, panelH = pp * 2f + fmts.Length * rowH;
        float px = Math.Clamp(_toolbarOrigin.X + _toolbar.FormatRect.Left, 4f * _uiScale, _w - panelW - 4f * _uiScale);
        float py = _toolbarOrigin.Y + _toolbar.FormatRect.Bottom + 6f * _uiScale;
        var rows = new Rect[fmts.Length];
        for (int i = 0; i < fmts.Length; i++)
            rows[i] = new Rect(px + pp, py + pp + i * rowH, w, rowH);
        return (new Rect(px, py, panelW, panelH), rows, fmts);
    }

    private (Rect panel, Rect[] rows) FontPopupLayout()
    {
        float rowH = 30f * _uiScale, pp = 5f * _uiScale;
        float w = MathF.Max(_toolbar.FontRect.Width, 170f * _uiScale);
        float panelW = w + pp * 2f, panelH = pp * 2f + _opt.FontFamilies.Length * rowH;
        float px = Math.Clamp(_toolbarOrigin.X + _toolbar.FontRect.Left, 4f * _uiScale, _w - panelW - 4f * _uiScale);
        float py = _toolbarOrigin.Y + _toolbar.FontRect.Bottom + 6f * _uiScale;
        var rows = new Rect[_opt.FontFamilies.Length];
        for (int i = 0; i < rows.Length; i++)
            rows[i] = new Rect(px + pp, py + pp + i * rowH, w, rowH);
        return (new Rect(px, py, panelW, panelH), rows);
    }

    private void HandlePopupClick(Vector2 p)
    {
        if (_popup == Popup.Color)
        {
            (_, Rect[] cells, Rect eye) = ColorPopupLayout();
            if (In(eye, p)) { _popup = Popup.None; SetTool(EditorTool.ColorPicker); return; }
            for (int i = 0; i < cells.Length; i++)
                if (In(cells[i], p)) { _popup = Popup.None; ApplyColor(_opt.Palette[i]); return; }
        }
        else if (_popup == Popup.Format)
        {
            (_, Rect[] rows, ImageFileFormat[] fmts) = FormatPopupLayout();
            for (int i = 0; i < rows.Length; i++)
                if (In(rows[i], p)) { _format = fmts[i]; _popup = Popup.None; RenderFrame(); return; }
        }
        else if (_popup == Popup.Font)
        {
            (_, Rect[] rows) = FontPopupLayout();
            for (int i = 0; i < rows.Length; i++)
                if (In(rows[i], p)) { _popup = Popup.None; SetFont(_opt.FontFamilies[i]); return; }
        }
        else if (_popup == Popup.RecordFormat)
        {
            (_, Rect[] rows) = RecordFormatPopupLayout();
            for (int i = 0; i < rows.Length; i++)
                if (In(rows[i], p)) { _recFmt = i; _popup = Popup.None; RenderFrame(); return; }
        }
        _popup = Popup.None; // clicked outside the pop-up content
        RenderFrame();
    }

    private void SetWidthFromX(float screenX)
    {
        float thumbR = 7f * _uiScale;
        float x0 = _toolbar.WidthRect.Left + _toolbarOrigin.X + thumbR + 2f * _uiScale;
        float x1 = _toolbar.WidthRect.Right + _toolbarOrigin.X - thumbR - 2f * _uiScale;
        float t = Math.Clamp((screenX - x0) / (x1 - x0), 0f, 1f);
        float w = EditorToolbar.MinWidth + t * (EditorToolbar.MaxWidth - EditorToolbar.MinWidth);
        ApplyWidth(MathF.Round(w * 2f) / 2f); // snap to 0.5 px
    }

    private void SetFontSizeFromX(float screenX)
    {
        float thumbR = 7f * _uiScale, readoutW = 42f * _uiScale;
        float x0 = _toolbar.FontSizeRect.Left + _toolbarOrigin.X + thumbR + 2f * _uiScale;
        float x1 = _toolbar.FontSizeRect.Right + _toolbarOrigin.X - readoutW - thumbR;
        float t = Math.Clamp((screenX - x0) / (x1 - x0), 0f, 1f);
        SetFontSize(EditorToolbar.MinFont + t * (EditorToolbar.MaxFont - EditorToolbar.MinFont));
    }

    private static string FormatLabel(ImageFileFormat f) => f switch
    {
        ImageFileFormat.Jpeg => "JPG",
        ImageFileFormat.Bmp => "BMP",
        _ => "PNG",
    };

    private static Rect Inset(Rect r, float d) => new(r.X + d, r.Y + d, r.Width - 2f * d, r.Height - 2f * d);
    private static Color4 Opaque(Color4 c) => new(c.R, c.G, c.B, 1f);
    private static bool In(Rect r, Vector2 p) => p.X >= r.X && p.X <= r.X + r.Width && p.Y >= r.Y && p.Y <= r.Y + r.Height;

    private static bool ColorsClose(Color4 a, Color4 b) =>
        MathF.Abs(a.R - b.R) < 0.02f && MathF.Abs(a.G - b.G) < 0.02f && MathF.Abs(a.B - b.B) < 0.02f;

    private bool InToolbarOrPopup(Vector2 p)
    {
        if (InToolbar(p)) return true;
        if (_opt.RegionPickOnly && _opt.RecordSetup && In(_recBarRect, p)) return true; // the record-setup pill
        if (_popup == Popup.Color) return In(ColorPopupLayout().panel, p);
        if (_popup == Popup.Format) return In(FormatPopupLayout().panel, p);
        if (_popup == Popup.Font) return In(FontPopupLayout().panel, p);
        if (_popup == Popup.RecordFormat) return In(RecordFormatPopupLayout().panel, p);
        return false;
    }

    private static nint StaticWndProc(nint hWnd, uint msg, nuint wParam, nint lParam) =>
        s_current is { } cur ? cur.WndProc(hWnd, msg, wParam, lParam) : Win32.DefWindowProcW(hWnd, msg, wParam, lParam);

    private nint WndProc(nint hWnd, uint msg, nuint wParam, nint lParam)
    {
        switch (msg)
        {
            case Win32.WM_LBUTTONDOWN: OnMouseDown(Win32.GetXLParam(lParam), Win32.GetYLParam(lParam)); return 0;
            case Win32.WM_MOUSEMOVE: OnMouseMove(Win32.GetXLParam(lParam), Win32.GetYLParam(lParam)); return 0;
            case Win32.WM_LBUTTONUP: OnMouseUp(); return 0;
            case Win32.WM_RBUTTONDOWN: if (!AbortDrag()) Cancel(); return 0;
            case Win32.WM_SETCURSOR:
                if (((int)lParam & 0xFFFF) == Win32.HTCLIENT)
                {
                    Win32.SetCursor(Win32.LoadCursorW(0, CurrentCursorId()));
                    return 1;
                }
                break;
            case Win32.WM_KEYDOWN: OnKeyDown((int)wParam); return 0;
            case Win32.WM_CHAR: OnChar((char)wParam); return 0;
            case Win32.WM_PAINT: RenderFrame(); Win32.ValidateRect(hWnd, 0); return 0;
            case Win32.WM_DESTROY: Win32.PostQuitMessage(0); return 0;
        }
        return Win32.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    // Arrow over the toolbar/pop-ups, I-beam while the Text tool is active, crosshair on the canvas.
    private nint CurrentCursorId()
    {
        if (InToolbarOrPopup(_hoverPos)) return Win32.IDC_ARROW;
        return _tool switch
        {
            EditorTool.Text => Win32.IDC_IBEAM,
            EditorTool.Select => Win32.IDC_ARROW,
            _ => Win32.IDC_CROSS,
        };
    }

    private bool InToolbar(Vector2 p) =>
        !_opt.RegionPickOnly &&
        p.X >= _toolbarOrigin.X && p.X <= _toolbarOrigin.X + _toolbarWidth &&
        p.Y >= _toolbarOrigin.Y && p.Y <= _toolbarOrigin.Y + _toolbar.Height;

    // Returns true when the click landed on the record-setup toolbar (toggled a chip or hit dead pill space).
    private bool HandleRecordClick(Vector2 p)
    {
        if (In(_recSpkRect, p)) { _recSys = !_recSys; RenderFrame(); return true; }
        if (In(_recMicRect, p)) { _recMic = !_recMic; RenderFrame(); return true; }
        if (In(_recFmtRect, p)) { _popup = _popup == Popup.RecordFormat ? Popup.None : Popup.RecordFormat; RenderFrame(); return true; }
        if (In(_recFpsMinus, p)) { StepFps(-1); return true; }
        if (In(_recFpsPlus, p)) { StepFps(+1); return true; }
        if (In(_recGearRect, p)) { SettingsRequested = true; Cancel(); return true; }
        return In(_recBarRect, p); // swallow clicks on the bar so they don't start a region drag
    }

    private void DrawRecordToolbar(ID2D1DeviceContext ctx)
    {
        float s = _uiScale;
        var pill = new RoundedRectangle { Rect = _recBarRect, RadiusX = _recBarRect.Height / 2f, RadiusY = _recBarRect.Height / 2f };
        ctx.FillRoundedRectangle(pill, _barBrush);
        ctx.DrawRoundedRectangle(pill, _barBorder, 1f * s);

        DrawRecordToggle(ctx, _recSpkRect, "System audio", speaker: true, on: _recSys);
        DrawRecordToggle(ctx, _recMicRect, "Mic", speaker: false, on: _recMic);

        // format dropdown
        bool fmtActive = _popup == Popup.RecordFormat;
        var fmtRR = new RoundedRectangle { Rect = _recFmtRect, RadiusX = 8f * s, RadiusY = 8f * s };
        if (fmtActive) ctx.FillRoundedRectangle(fmtRR, _btnActiveBg);
        else if (In(_recFmtRect, _hoverPos)) ctx.FillRoundedRectangle(fmtRR, _btnHover);
        ctx.DrawRoundedRectangle(fmtRR, _barBorder, 1f * s);
        ctx.DrawText($"{RecFormats[_recFmt]}  ▾", _btnFormat, _recFmtRect, _textBrush);

        // fps stepper: [-] value [+]
        ctx.DrawRoundedRectangle(new RoundedRectangle { Rect = _recFpsRect, RadiusX = 8f * s, RadiusY = 8f * s }, _barBorder, 1f * s);
        DrawStepButton(ctx, _recFpsMinus, minus: true, enabled: _recFps > FpsPresets[0]);
        DrawStepButton(ctx, _recFpsPlus, minus: false, enabled: _recFps < FpsPresets[^1]);
        ctx.DrawText($"{_recFps} fps", _btnFormat, _recFpsVal, _textBrush);

        // gear -> opens settings
        bool gearHover = In(_recGearRect, _hoverPos);
        if (gearHover)
            ctx.FillRoundedRectangle(new RoundedRectangle { Rect = _recGearRect, RadiusX = 8f * s, RadiusY = 8f * s }, _btnHover);
        float gi = 7f * s;
        ToolbarIcons.Draw(ctx, ToolIcon.Settings, new Vector2(_recGearRect.X + gi, _recGearRect.Y + gi),
            _recGearRect.Width - 2f * gi, gearHover ? _iconActive : _icon, 1.5f * s, _iconStroke, _dashStroke);

        if (_popup == Popup.RecordFormat) DrawRecordFormatPopup(ctx); // on top of the pill
    }

    private void DrawStepButton(ID2D1DeviceContext ctx, Rect r, bool minus, bool enabled)
    {
        float s = _uiScale;
        if (enabled && In(r, _hoverPos))
            ctx.FillRoundedRectangle(new RoundedRectangle { Rect = r, RadiusX = 7f * s, RadiusY = 7f * s }, _btnHover);
        ID2D1Brush b = enabled ? _icon : _sepBrush;
        float cxp = r.X + r.Width / 2f, cyp = r.Y + r.Height / 2f, e = r.Width * 0.22f;
        ctx.DrawLine(new Vector2(cxp - e, cyp), new Vector2(cxp + e, cyp), b, 1.8f * s, _iconStroke);
        if (!minus) ctx.DrawLine(new Vector2(cxp, cyp - e), new Vector2(cxp, cyp + e), b, 1.8f * s, _iconStroke);
    }

    private void DrawRecordFormatPopup(ID2D1DeviceContext ctx)
    {
        (Rect panel, Rect[] rows) = RecordFormatPopupLayout();
        DrawPopupPanel(ctx, panel);
        for (int i = 0; i < rows.Length; i++)
        {
            if (In(rows[i], _hoverPos))
                ctx.FillRoundedRectangle(new RoundedRectangle { Rect = rows[i], RadiusX = 5f * _uiScale, RadiusY = 5f * _uiScale }, _btnHover);
            ctx.DrawText(RecFormats[i], _btnFormat, rows[i], i == _recFmt ? _sliderFill : _textBrush);
        }
    }

    private (Rect panel, Rect[] rows) RecordFormatPopupLayout()
    {
        float rowH = 30f * _uiScale, pp = 5f * _uiScale;
        float w = MathF.Max(_recFmtRect.Width, 84f * _uiScale);
        float panelW = w + pp * 2f, panelH = pp * 2f + RecFormats.Length * rowH;
        float px = Math.Clamp(_recFmtRect.Left, 4f * _uiScale, _w - panelW - 4f * _uiScale);
        float py = _recFmtRect.Bottom + 6f * _uiScale;
        var rows = new Rect[RecFormats.Length];
        for (int i = 0; i < RecFormats.Length; i++)
            rows[i] = new Rect(px + pp, py + pp + i * rowH, w, rowH);
        return (new Rect(px, py, panelW, panelH), rows);
    }

    private void StepFps(int dir)
    {
        if (dir > 0) { foreach (int f in FpsPresets) if (f > _recFps) { _recFps = f; break; } }
        else { for (int k = FpsPresets.Length - 1; k >= 0; k--) if (FpsPresets[k] < _recFps) { _recFps = FpsPresets[k]; break; } }
        RenderFrame();
    }

    private void DrawRecordToggle(ID2D1DeviceContext ctx, Rect r, string label, bool speaker, bool on)
    {
        float s = _uiScale;
        var rr = new RoundedRectangle { Rect = r, RadiusX = 8f * s, RadiusY = 8f * s };
        if (on) ctx.FillRoundedRectangle(rr, _btnActiveBg);
        else if (In(r, _hoverPos)) ctx.FillRoundedRectangle(rr, _btnHover);
        ctx.DrawRoundedRectangle(rr, on ? _accent : _barBorder, (on ? 1.4f : 1f) * s);

        ID2D1Brush fg = on ? _iconActive : _icon;
        float gs = r.Height * 0.62f;
        var box = new Rect(r.X + 11f * s, r.Y + (r.Height - gs) / 2f, gs, gs);
        if (speaker) DrawSpeakerGlyph(ctx, box, on, fg); else DrawMicGlyph(ctx, box, on, fg);

        float lx = box.Right + 5f * s;
        ctx.DrawText(label, _btnFormat, new Rect(lx, r.Y, r.Right - lx - 6f * s, r.Height), fg);
    }

    private void DrawSpeakerGlyph(ID2D1DeviceContext ctx, Rect b, bool on, ID2D1Brush br)
    {
        float s = _uiScale;
        Vector2 P(float nx, float ny) => new(b.X + nx * b.Width, b.Y + ny * b.Height);
        using (ID2D1PathGeometry cone = ctx.Factory.CreatePathGeometry())
        {
            using (ID2D1GeometrySink sink = cone.Open())
            {
                sink.BeginFigure(P(0.02f, 0.36f), FigureBegin.Filled);
                sink.AddLines(new[] { P(0.24f, 0.36f), P(0.52f, 0.10f), P(0.52f, 0.90f), P(0.24f, 0.64f), P(0.02f, 0.64f) });
                sink.EndFigure(FigureEnd.Closed);
                sink.Close();
            }
            ctx.FillGeometry(cone, br);
        }
        if (on)
        {
            ctx.DrawLine(P(0.66f, 0.34f), P(0.66f, 0.66f), br, 1.6f * s, _iconStroke);
            ctx.DrawLine(P(0.84f, 0.24f), P(0.84f, 0.76f), br, 1.6f * s, _iconStroke);
        }
        else
        {
            ctx.DrawLine(P(0.64f, 0.26f), P(0.98f, 0.74f), br, 1.8f * s, _iconStroke); // mute slash
        }
    }

    private void DrawMicGlyph(ID2D1DeviceContext ctx, Rect b, bool on, ID2D1Brush br)
    {
        float s = _uiScale;
        Vector2 P(float nx, float ny) => new(b.X + nx * b.Width, b.Y + ny * b.Height);
        var head = new Rect(b.X + 0.33f * b.Width, b.Y + 0.04f * b.Height, 0.34f * b.Width, 0.54f * b.Height);
        ctx.FillRoundedRectangle(new RoundedRectangle { Rect = head, RadiusX = head.Width / 2f, RadiusY = head.Width / 2f }, br);
        ctx.DrawLine(P(0.5f, 0.62f), P(0.5f, 0.84f), br, 1.7f * s, _iconStroke); // stem
        ctx.DrawLine(P(0.34f, 0.9f), P(0.66f, 0.9f), br, 1.7f * s, _iconStroke);  // base
        ctx.DrawLine(P(0.22f, 0.44f), P(0.22f, 0.56f), br, 1.5f * s, _iconStroke); // holder arms
        ctx.DrawLine(P(0.78f, 0.44f), P(0.78f, 0.56f), br, 1.5f * s, _iconStroke);
        if (!on) ctx.DrawLine(P(0.12f, 0.12f), P(0.88f, 0.9f), br, 1.8f * s, _iconStroke); // mute slash
    }

    private void UpdateCursor(int sx, int sy)
    {
        _cursor = new Vector2(Math.Clamp(sx, 0, _w - 1), Math.Clamp(sy, 0, _h - 1));
        PixelRect v = _frame.VirtualBounds;
        _cursorDpi = Win32.DpiForPoint(v.Left + (int)_cursor.X, v.Top + (int)_cursor.Y);
    }

    private void OnMouseDown(int sx, int sy)
    {
        UpdateCursor(sx, sy);
        var p = new Vector2(sx, sy);

        if (_popup != Popup.None) { HandlePopupClick(p); return; }

        if (InToolbar(p))
        {
            if (_toolbar.HitTest(p - _toolbarOrigin) is { } item)
            {
                switch (item.Kind)
                {
                    case ToolbarItemKind.Icon: DoIconAction(item.Action); break;
                    case ToolbarItemKind.Color: _popup = Popup.Color; RenderFrame(); break;
                    case ToolbarItemKind.Format: _popup = Popup.Format; RenderFrame(); break;
                    case ToolbarItemKind.Font: _popup = Popup.Font; RenderFrame(); break;
                    case ToolbarItemKind.Bold: ToggleBold(); break;
                    case ToolbarItemKind.Italic: ToggleItalic(); break;
                    case ToolbarItemKind.Width:
                        _widthDragging = true;
                        Win32.SetCapture(_hwnd);
                        SetWidthFromX(p.X);
                        break;
                    case ToolbarItemKind.FontSize:
                        _fontDragging = true;
                        Win32.SetCapture(_hwnd);
                        SetFontSizeFromX(p.X);
                        break;
                }
            }
            return;
        }

        if (_opt.RegionPickOnly && _opt.RecordSetup && HandleRecordClick(p)) return;

        Vector2 c = _cursor;
        _lastCanvas = c;

        switch (_tool)
        {
            case EditorTool.Region or EditorTool.RegionEllipse or EditorTool.RegionFreehand:
                _regionDragging = true;
                _regionBefore = _region;
                _region = new RegionSelection(RegionKindFor(_tool), c);
                Win32.SetCapture(_hwnd);
                break;

            case EditorTool.Text:
                CommitTextEditing();
                _editingText = new TextShape(c, _style, _textOptions);
                RenderFrame();
                break;

            case EditorTool.Step:
                _doc.AddShape(new StepShape(c, _opt.StepRadius, NextStepNumber(), _style));
                RenderFrame();
                break;

            case EditorTool.ColorPicker:
                PickColorAt(c);
                break;

            case EditorTool.Select:
                if (_doc.Selected is { } selected)
                {
                    float hr = (_opt.HandleSize + 5f) * _uiScale;
                    foreach (ShapeHandle handle in selected.GetHandles())
                    {
                        if (Vector2.Distance(handle.Position, c) <= hr)
                        {
                            _resizing = true;
                            _resizeHandle = handle.Id;
                            _transformBefore = selected.CaptureState();
                            return;
                        }
                    }
                }
                Shape? hit = _doc.HitTest(c, 6f);
                _doc.Selected = hit;
                if (hit is not null) { _moving = true; _transformBefore = hit.CaptureState(); }
                RenderFrame();
                break;

            default:
                _drawing = true;
                _preview = CreateShape(_tool, c);
                Win32.SetCapture(_hwnd);
                RenderFrame();
                break;
        }
    }

    private void OnMouseMove(int sx, int sy)
    {
        if (_widthDragging) { SetWidthFromX(sx); return; }
        if (_fontDragging) { SetFontSizeFromX(sx); return; }

        UpdateCursor(sx, sy);
        Vector2 c = _cursor;
        _hoverPos = new Vector2(sx, sy);

        if (_regionDragging && _region is { } reg) { reg.DragTo(c); RenderFrame(); }
        else if (_drawing && _preview is not null) { UpdatePreview(_preview, c); RenderFrame(); }
        else if (_resizing && _doc.Selected is { } sel) { sel.DragHandle(_resizeHandle, c, Win32.IsShiftDown); RenderFrame(); }
        else if (_moving && _doc.Selected is { } moving) { moving.Move(c.X - _lastCanvas.X, c.Y - _lastCanvas.Y); _lastCanvas = c; RenderFrame(); }
        else
        {
            bool over = InToolbarOrPopup(_hoverPos);
            if (over || _wasOverToolbar || _tool is EditorTool.Region or EditorTool.ColorPicker)
                RenderFrame(); // toolbar hover highlight + live crosshair/magnifier
            _wasOverToolbar = over;
        }
    }

    private void OnMouseUp()
    {
        if (_widthDragging) { _widthDragging = false; Win32.ReleaseCapture(); return; }
        if (_fontDragging) { _fontDragging = false; Win32.ReleaseCapture(); return; }

        if (_regionDragging)
        {
            _regionDragging = false;
            Win32.ReleaseCapture();
            // Releasing a real region capture immediately (annotate first, then grab the region).
            if (_region is { } reg && reg.IsValid)
            {
                if (_opt.RegionPickOnly) PickRegion(reg);
                else Confirm();
            }
            else { _region = null; RenderFrame(); }
        }
        else if (_drawing && _preview is { } preview)
        {
            _drawing = false;
            Win32.ReleaseCapture();
            (preview as RectShapeBase)?.NormalizeRect();
            if (preview.Bounds.Width >= 3 || preview.Bounds.Height >= 3) _doc.AddShape(preview);
            _preview = null;
            RenderFrame();
        }
        else if ((_resizing || _moving) && _doc.Selected is { } sel && _transformBefore is { } before)
        {
            _resizing = _moving = false;
            (sel as RectShapeBase)?.NormalizeRect();
            _doc.CommitTransform(sel, before);
            _transformBefore = null;
            RenderFrame();
        }
    }

    private void OnKeyDown(int vk)
    {
        if (_editingText is not null)
        {
            if (vk == 0x1B) DiscardTextEditing();     // Esc abandons the in-progress text
            else if (vk == 0x0D) CommitTextEditing(); // Enter commits it
            return;                                    // everything else is typing (via WM_CHAR)
        }

        if (_opt.RegionPickOnly)
        {
            if (vk == 0x1B) { if (!AbortDrag()) Cancel(); }                         // Esc
            else if (vk == 0x0D && _region is { IsValid: true } r) PickRegion(r);   // Enter
            return;
        }

        switch (vk)
        {
            case 0x1B: if (!AbortDrag()) Cancel(); break;                 // Esc
            case 0x0D: Confirm(); break;                                  // Enter
            case 0x2E: _doc.DeleteSelected(); RenderFrame(); break;       // Delete
            case 0x5A when Win32.IsControlDown:                           // Ctrl(+Shift)+Z
                if (Win32.IsShiftDown) _doc.Redo(); else _doc.Undo();
                RenderFrame(); break;
            case 0x59 when Win32.IsControlDown: _doc.Redo(); RenderFrame(); break; // Ctrl+Y

            // Tool shortcuts (number keys follow the toolbar's left-to-right order; letters are mnemonic).
            case 0x31 when !Win32.IsControlDown: SetTool(EditorTool.Region); break;         // 1
            case 0x32 when !Win32.IsControlDown: SetTool(EditorTool.RegionEllipse); break;  // 2
            case 0x33 when !Win32.IsControlDown: SetTool(EditorTool.RegionFreehand); break; // 3
            case 0x34 when !Win32.IsControlDown: SetTool(EditorTool.Select); break;         // 4
            case 0x35 when !Win32.IsControlDown: SetTool(EditorTool.Rectangle); break;      // 5
            case 0x36 when !Win32.IsControlDown: SetTool(EditorTool.Ellipse); break;        // 6
            case 0x37 when !Win32.IsControlDown: SetTool(EditorTool.Line); break;           // 7
            case 0x38 when !Win32.IsControlDown: SetTool(EditorTool.Arrow); break;          // 8
            case 0x39 when !Win32.IsControlDown: SetTool(EditorTool.Freehand); break;       // 9 (pen)
            case 0x30 when !Win32.IsControlDown: SetTool(EditorTool.Highlight); break;      // 0
            case 0x53 when !Win32.IsControlDown: SetTool(EditorTool.Step); break;           // S
            case 0x54 when !Win32.IsControlDown: SetTool(EditorTool.Text); break;           // T
            case 0x42 when !Win32.IsControlDown: SetTool(Win32.IsShiftDown ? EditorTool.BlurBrush : EditorTool.Blur); break;         // B / Shift+B
            case 0x50 when !Win32.IsControlDown: SetTool(Win32.IsShiftDown ? EditorTool.PixelateBrush : EditorTool.Pixelate); break; // P / Shift+P
            case 0x4B when !Win32.IsControlDown: SetTool(EditorTool.ColorPicker); break;    // K (eyedropper)
        }
    }

    private void OnChar(char c)
    {
        if (_editingText is not { } t) return;
        if (c == '\b') { if (t.Text.Length > 0) t.Text = t.Text[..^1]; }
        else if (c >= ' ') t.Text += c;
        else return;
        RenderFrame();
    }

    private bool AbortDrag()
    {
        if (_popup != Popup.None) { _popup = Popup.None; RenderFrame(); return true; }
        if (_regionDragging)
        {
            _regionDragging = false;
            Win32.ReleaseCapture();
            _region = _regionBefore;
            RenderFrame();
            return true;
        }
        if (_drawing)
        {
            _drawing = false;
            Win32.ReleaseCapture();
            _preview = null;
            RenderFrame();
            return true;
        }
        if (_resizing || _moving)
        {
            if (_doc.Selected is { } s && _transformBefore is { } before) s.RestoreState(before);
            _resizing = _moving = false;
            _transformBefore = null;
            RenderFrame();
            return true;
        }
        return false;
    }

    private void CommitTextEditing()
    {
        if (_editingText is not { } t) return;
        _editingText = null;
        if (!t.IsEmpty) _doc.AddShape(t);
        RenderFrame();
    }

    private void DiscardTextEditing()
    {
        _editingText = null;
        RenderFrame();
    }

    private void DoIconAction(ToolbarAction action)
    {
        switch (action)
        {
            case ToolbarAction.Undo: _doc.Undo(); RenderFrame(); break;
            case ToolbarAction.Redo: _doc.Redo(); RenderFrame(); break;
            case ToolbarAction.Settings: SettingsRequested = true; Cancel(); break;
            default:
                if (EditorToolbar.ToolFor(action) is { } tool) SetTool(tool);
                break;
        }
    }

    /// <summary>Eyedropper: read the frozen snapshot pixel under the cursor and make it the active colour.</summary>
    private void PickColorAt(Vector2 c)
    {
        int px = Math.Clamp((int)MathF.Round(c.X), 0, _frame.Width - 1);
        int py = Math.Clamp((int)MathF.Round(c.Y), 0, _frame.Height - 1);
        int i = (py * _frame.Width + px) * 4;
        byte b = _frame.Pixels[i], g = _frame.Pixels[i + 1], r = _frame.Pixels[i + 2];
        ApplyColor(new Color4(r / 255f, g / 255f, b / 255f, 1f));
        SetTool(_toolBeforePicker); // sampling once returns to the tool you were using
    }

    // Style changes affect NEW shapes (and the text currently being composed), never an
    // already-committed/selected shape - so tweaking colour or width doesn't rewrite finished work.
    private void ApplyColor(Color4 color)
    {
        _style.StrokeColor = color;
        if (_editingText is { } t)
        {
            ShapeStyle st = t.Style;
            st.StrokeColor = color;
            t.Style = st;
        }
        RenderFrame();
    }

    private void ApplyWidth(float width)
    {
        _style.StrokeWidth = width;
        RenderFrame();
    }

    private void SetFont(string family)
    {
        _textOptions.FontFamily = family;
        if (_editingText is { } t) t.FontFamily = family;
        RenderFrame();
    }

    private void SetFontSize(float size)
    {
        size = Math.Clamp(MathF.Round(size), EditorToolbar.MinFont, EditorToolbar.MaxFont);
        _textOptions.FontSize = size;
        if (_editingText is { } t) t.FontSize = size;
        RenderFrame();
    }

    private void ToggleBold()
    {
        _textOptions.Bold = !_textOptions.Bold;
        if (_editingText is { } t) t.Bold = _textOptions.Bold;
        RenderFrame();
    }

    private void ToggleItalic()
    {
        _textOptions.Italic = !_textOptions.Italic;
        if (_editingText is { } t) t.Italic = _textOptions.Italic;
        RenderFrame();
    }

    private void SetTool(EditorTool tool)
    {
        CommitTextEditing();
        if (tool == EditorTool.ColorPicker && _tool != EditorTool.ColorPicker) _toolBeforePicker = _tool;
        _tool = tool;
        _popup = Popup.None;
        if (tool != EditorTool.Select) _doc.Selected = null;
        RelayoutToolbar();
        RenderFrame();
    }

    private Shape CreateShape(EditorTool tool, Vector2 a) => tool switch
    {
        EditorTool.Rectangle => new RectangleShape(RectF.FromCorners(a, a), _style),
        EditorTool.Ellipse => new EllipseShape(RectF.FromCorners(a, a), _style),
        EditorTool.Line => new LineShape(a, a, _style),
        EditorTool.Arrow => new ArrowShape(a, a, _style),
        EditorTool.Freehand => new FreehandShape(a, _style),
        EditorTool.Highlight => new RectangleShape(RectF.FromCorners(a, a), HighlightStyle()),
        EditorTool.Blur => new BlurShape(RectF.FromCorners(a, a)),
        EditorTool.Pixelate => new PixelateShape(RectF.FromCorners(a, a)),
        EditorTool.BlurBrush => new FreehandBlurShape(a, _opt.RedactionBrushWidth),
        EditorTool.PixelateBrush => new FreehandPixelateShape(a, _opt.RedactionBrushWidth),
        _ => new RectangleShape(RectF.FromCorners(a, a), _style),
    };

    // Translucent fill in the current colour, no outline — a highlighter marker.
    private ShapeStyle HighlightStyle()
    {
        Color4 c = _style.StrokeColor;
        return new ShapeStyle
        {
            StrokeColor = new Color4(0f, 0f, 0f, 0f),
            StrokeWidth = 0f,
            FillColor = new Color4(c.R, c.G, c.B, Math.Clamp(_opt.HighlighterOpacity, 0.05f, 1f)),
        };
    }

    // Next badge number derived from the step shapes actually present (resets to 1 when none remain),
    // so undo/delete are reflected instead of a counter that only ever climbs.
    private int NextStepNumber()
    {
        int max = 0;
        foreach (Shape s in _doc.Shapes)
            if (s is StepShape step && step.Number > max) max = step.Number;
        return max + 1;
    }

    private static void UpdatePreview(Shape preview, Vector2 c)
    {
        switch (preview)
        {
            case FreehandShape freehand: freehand.AddPoint(c); break;
            case FreehandEffectShape brush: brush.AddPoint(c); break;
            case RectShapeBase: preview.DragHandle(4, c, false); break; // bottom-right
            case LineShape: preview.DragHandle(1, c, false); break;     // end point
        }
    }

    private void Confirm()
    {
        CommitTextEditing();
        _result = Flatten();
        Win32.DestroyWindow(_hwnd);
    }

    // Region-pick mode: hand back the chosen rectangle (virtual-desktop pixels) and close.
    private void PickRegion(RegionSelection reg)
    {
        RectF b = reg.Bounds;
        PixelRect v = _frame.VirtualBounds;
        PickedRegion = new PixelRect(
            v.Left + (int)MathF.Round(b.Left), v.Top + (int)MathF.Round(b.Top),
            v.Left + (int)MathF.Round(b.Right), v.Top + (int)MathF.Round(b.Bottom));
        Win32.DestroyWindow(_hwnd);
    }

    private void Cancel()
    {
        _result = null;
        Win32.DestroyWindow(_hwnd);
    }

    /// <summary>Renders the chosen region (snapshot + the annotations within it) into a new CPU frame.</summary>
    private CapturedFrame Flatten()
    {
        RectF r = _region?.Bounds ?? new RectF(0, 0, _w, _h);
        int rx = Math.Clamp((int)MathF.Round(r.Left), 0, _w - 1);
        int ry = Math.Clamp((int)MathF.Round(r.Top), 0, _h - 1);
        int rw = Math.Clamp((int)MathF.Round(r.Width), 1, _w - rx);
        int rh = Math.Clamp((int)MathF.Round(r.Height), 1, _h - ry);

        (var texture, ID2D1Bitmap1 target) = _d2d.CreateOffscreenTarget(rw, rh);
        ID2D1DeviceContext ctx = _d2d.Context;
        // Non-rectangular regions are masked so everything outside the shape stays transparent.
        using ID2D1Geometry? regionGeom = _region is { IsRectangle: false } ? _region.CreateGeometry(ctx.Factory) : null;
        try
        {
            ctx.Target = target;
            ctx.BeginDraw();
            ctx.Clear(new Color4(0f, 0f, 0f, 0f));
            ctx.Transform = Matrix3x2.CreateTranslation(-rx, -ry);
            var full = new Rect(0, 0, _w, _h);

            bool masked = regionGeom is not null;
            if (masked)
            {
                ctx.PushLayer(new LayerParameters
                {
                    ContentBounds = new Vortice.RawRectF(r.Left, r.Top, r.Right, r.Bottom),
                    GeometricMask = regionGeom,
                    MaskAntialiasMode = AntialiasMode.PerPrimitive,
                    MaskTransform = Matrix3x2.Identity,
                    Opacity = 1f,
                }, null);
            }
            ctx.DrawBitmap(_snapshot!, full, 1f, BitmapInterpolationMode.Linear, full);
            foreach (Shape s in _doc.Shapes) s.Render(_dc);
            if (masked) ctx.PopLayer();

            ctx.EndDraw();
            ctx.Target = null;

            PixelRect v = _frame.VirtualBounds;
            var bounds = new PixelRect(v.Left + rx, v.Top + ry, v.Left + rx + rw, v.Top + ry + rh);
            return _d2d.ReadbackToFrame(texture, bounds);
        }
        finally
        {
            target.Dispose();
            texture.Dispose();
        }
    }

    public void Dispose()
    {
        _swapChain?.Dispose();
        _snapshot?.Dispose();
        foreach (IDisposable? d in new IDisposable?[]
        {
            _dim, _accent, _crosshair, _white, _textBg, _barBrush, _barBorder, _btnHover, _btnActiveBg,
            _icon, _iconActive, _sepBrush, _sliderTrack, _sliderFill, _textBrush, _shapeBrush,
            _iconStroke, _dashStroke, _btnFormat, _readoutFormat, _monoFormat, _boldFormat, _italicFormat,
        })
            d?.Dispose();
    }
}
