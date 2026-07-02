using System.Runtime.InteropServices;
using Screenshotter.Capture;
using Screenshotter.Core;
using Screenshotter.Editor;
using Screenshotter.Output;
using Screenshotter.Overlay;
using Screenshotter.Recording;
using Vortice.Mathematics;

namespace Screenshotter.App;

/// <summary>
/// The background tray application: a hidden message window owns a global hotkey and a system-tray
/// icon. Triggering either runs the full pipeline — capture the virtual desktop, show the region
/// overlay, then crop and hand the result to the Output service (save + clipboard). Tray and hotkey
/// plumbing is Win32 (there is no managed tray API); the WinUI 3 editor arrives in M3.
/// </summary>
public sealed class TrayApp
{
    private const int RegionHotkeyId = 1;
    private const int FullscreenHotkeyId = 2;
    private const int WindowHotkeyId = 3;
    private const int MonitorHotkeyId = 4;
    private const int RecordHotkeyId = 5;

    private ScreenRecorder? _recorder;
    private RecordingFrame? _frame;
    private RecordingBar? _bar;
    private const uint TrayCallbackMessage = Native.WM_APP + 1;

    private const int MenuCapture = 1;
    private const int MenuFullscreen = 2;
    private const int MenuActiveWindow = 3;
    private const int MenuMonitor = 4;
    private const int MenuRecord = 8;
    private const int MenuOpenFolder = 5;
    private const int MenuSettings = 6;
    private const int MenuQuit = 7;

    private readonly CaptureEngine _engine = new();
    private readonly AppSettings _settings = AppSettings.Load();
    private OutputService _output;

    public TrayApp()
    {
        _settings.Save(); // create the settings file on first run
        _output = BuildOutput();
    }

    private OutputService BuildOutput() => new(new OutputSettings
    {
        OutputFolder = _settings.OutputFolder,
        NamePattern = _settings.NamePattern,
        Format = _settings.ImageFormat,
        JpegQuality = _settings.JpegQuality,
    });

    private OverlayOptions BuildOverlayOptions() => new()
    {
        ShowCrosshair = _settings.ShowCrosshair,
        ShowMagnifier = _settings.ShowMagnifier,
        MagnifierZoom = _settings.MagnifierZoom,
        MagnifierSourceHalf = _settings.MagnifierSize,
        DimOpacity = _settings.DimOpacity,
        AccentColor = OverlayOptions.ParseColor(_settings.AccentColor, new Color4(0.20f, 0.65f, 1f, 1f)),
        ToolbarScale = _settings.ToolbarScale,
        DefaultTool = _settings.DefaultTool,
        DefaultColor = OverlayOptions.ParseColor(_settings.DefaultColor, new Color4(0.93f, 0.16f, 0.22f, 1f)),
        DefaultStrokeWidth = _settings.DefaultStrokeWidth,
        DefaultText = new TextOptions
        {
            FontFamily = _settings.DefaultFontFamily,
            FontSize = _settings.DefaultFontSize,
            Bold = _settings.DefaultBold,
            Italic = _settings.DefaultItalic,
        },
        HandleSize = _settings.SelectionHandleSize,
        StepRadius = _settings.StepBadgeRadius,
        RedactionBrushWidth = _settings.RedactionBrushWidth,
        HighlighterOpacity = _settings.HighlighterOpacity,
        Palette = _settings.AnnotationPalette is { Length: > 0 } pal
            ? pal.Select(h => OverlayOptions.ParseColor(h, new Color4(1f, 1f, 1f, 1f))).ToArray()
            : OverlayOptions.DefaultPalette(),
        FontFamilies = _settings.FontChoices is { Length: > 0 } fonts ? fonts : new[] { "Segoe UI" },
        Format = _settings.ImageFormat,
        JpegQuality = _settings.JpegQuality,
    };

    private nint _hwnd;
    private nint _classNamePtr;
    private Native.WndProc? _wndProc; // kept alive for the window's lifetime
    private bool _capturing;
    private bool _trayAdded;
    private nint _lastBalloonIcon;

    public void Run()
    {
        CreateMessageWindow();
        List<string> conflicts = RegisterHotkeys();
        AddTrayIcon();
        if (conflicts.Count > 0)
            WarnHotkeyConflicts(conflicts);
        else
            ShowBalloon("Kapture is running", "Ctrl+PrtScn region · right-click the tray icon for more.");

        while (Native.GetMessageW(out Native.MSG msg, 0, 0, 0) > 0)
        {
            Native.TranslateMessage(msg);
            Native.DispatchMessageW(msg);
        }
    }

    private void CreateMessageWindow()
    {
        nint hInstance = Native.GetModuleHandleW(null);
        _classNamePtr = Marshal.StringToHGlobalUni("ScreenshotterTrayWindow");
        _wndProc = WndProc;

        var wc = new Native.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<Native.WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = hInstance,
            lpszClassName = _classNamePtr,
        };
        Native.RegisterClassExW(wc);

        // A message-only window (HWND_MESSAGE parent) receives messages but never displays.
        _hwnd = Native.CreateWindowExW(0, _classNamePtr, "Kapture", 0, 0, 0, 0, 0,
            Native.HWND_MESSAGE, 0, hInstance, 0);
        if (_hwnd == 0)
            throw new InvalidOperationException($"CreateWindowEx failed (0x{Marshal.GetLastWin32Error():X}).");
    }

    // Returns the descriptions of any hotkeys that couldn't be registered (already owned by another app).
    private List<string> RegisterHotkeys()
    {
        var failed = new List<string>();
        Register(RegionHotkeyId, _settings.RegionHotkey, failed);
        Register(FullscreenHotkeyId, _settings.FullscreenHotkey, failed);
        Register(WindowHotkeyId, _settings.ActiveWindowHotkey, failed);
        Register(MonitorHotkeyId, _settings.MonitorHotkey, failed);
        Register(RecordHotkeyId, _settings.RecordHotkey, failed);
        return failed;
    }

    private void Register(int id, HotkeyBinding b, List<string> failed)
    {
        if (!b.Enabled || b.Vk == 0) return;
        if (!Native.RegisterHotKey(_hwnd, id, b.Modifiers | Native.MOD_NOREPEAT, b.Vk))
            failed.Add(HotkeyFormat.Describe(b.Modifiers, b.Vk));
    }

    private void WarnHotkeyConflicts(List<string> failed)
    {
        if (failed.Count == 0) return;
        ShowBalloon("Some hotkeys are unavailable",
            $"Another app is using: {string.Join(", ", failed)}. Reassign them in Settings.");
    }

    private void UnregisterHotkeys()
    {
        for (int id = RegionHotkeyId; id <= RecordHotkeyId; id++) Native.UnregisterHotKey(_hwnd, id);
    }

    private nint WndProc(nint hWnd, uint msg, nuint wParam, nint lParam)
    {
        switch (msg)
        {
            case Native.WM_HOTKEY:
                switch ((int)wParam)
                {
                    case RegionHotkeyId: DoCapture(); break;
                    case FullscreenHotkeyId: CaptureFullscreen(); break;
                    case WindowHotkeyId: CaptureActiveWindow(); break;
                    case MonitorHotkeyId: CaptureMonitor(); break;
                    case RecordHotkeyId: ToggleRecording(); break;
                }
                return 0;

            case TrayCallbackMessage:
                uint mouse = (uint)(lParam & 0xFFFF);
                if (mouse == Native.WM_LBUTTONDBLCLK) DoCapture();
                else if (mouse is Native.WM_RBUTTONUP or Native.WM_CONTEXTMENU) ShowTrayMenu();
                return 0;

            case Native.WM_DESTROY:
                Native.PostQuitMessage(0);
                return 0;
        }
        return Native.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void ShowTrayMenu()
    {
        nint menu = Native.CreatePopupMenu();
        Native.AppendMenuW(menu, Native.MF_STRING, (nuint)MenuCapture, "Capture region / annotate\tCtrl+PrtScn");
        Native.AppendMenuW(menu, Native.MF_STRING, (nuint)MenuFullscreen, "Capture fullscreen\tPrtScn");
        Native.AppendMenuW(menu, Native.MF_STRING, (nuint)MenuActiveWindow, "Capture active window\tAlt+PrtScn");
        Native.AppendMenuW(menu, Native.MF_STRING, (nuint)MenuMonitor, "Capture this monitor");
        Native.AppendMenuW(menu, Native.MF_SEPARATOR, (nuint)0, null);
        Native.AppendMenuW(menu, Native.MF_STRING, (nuint)MenuRecord,
            _recorder is { IsRecording: true } ? "Stop recording" : "Record region…\tShift+PrtScn");
        Native.AppendMenuW(menu, Native.MF_SEPARATOR, (nuint)0, null);
        Native.AppendMenuW(menu, Native.MF_STRING, (nuint)MenuOpenFolder, "Open screenshots folder");
        Native.AppendMenuW(menu, Native.MF_STRING, (nuint)MenuSettings, "Settings…");
        Native.AppendMenuW(menu, Native.MF_SEPARATOR, (nuint)0, null);
        Native.AppendMenuW(menu, Native.MF_STRING, (nuint)MenuQuit, "Quit");

        Native.GetCursorPos(out Native.POINT pt);
        Native.SetForegroundWindow(_hwnd); // required so the menu dismisses on outside-click
        int cmd = Native.TrackPopupMenu(menu,
            Native.TPM_RIGHTBUTTON | Native.TPM_RETURNCMD | Native.TPM_NONOTIFY, pt.X, pt.Y, 0, _hwnd, 0);
        Native.DestroyMenu(menu);

        switch (cmd)
        {
            case MenuCapture: DoCapture(); break;
            case MenuFullscreen: CaptureFullscreen(); break;
            case MenuActiveWindow: CaptureActiveWindow(); break;
            case MenuMonitor: CaptureMonitor(); break;
            case MenuRecord: ToggleRecording(); break;
            case MenuOpenFolder: OpenFolder(); break;
            case MenuSettings: OpenSettings(); break;
            case MenuQuit: Quit(); break;
        }
    }

    private void DoCapture()
    {
        if (_capturing) return;
        _capturing = true;
        try
        {
            CapturedFrame frame = _engine.CaptureVirtualDesktop();
            using var d2d = new Direct2DContext();

            // Unified overlay: annotate on the frozen screen, pick format, select a region, then Capture.
            CapturedFrame? captured;
            ImageFileFormat format;
            int quality;
            bool settingsRequested;
            using (var overlay = new OverlayWindow(d2d, frame, BuildOverlayOptions()))
            {
                captured = overlay.ShowAndCapture();
                format = overlay.ChosenFormat;
                quality = overlay.ChosenJpegQuality;
                settingsRequested = overlay.SettingsRequested;
            }
            if (settingsRequested) { OpenSettings(); return; } // toolbar gear: cancelled capture, open settings
            if (captured is not { } final)
                return; // cancelled

            // The toolbar choice becomes the session default (also used by the direct capture modes).
            _settings.ImageFormat = format;
            _settings.JpegQuality = quality;
            _output.Settings.Format = format;
            _output.Settings.JpegQuality = quality;

            Emit(_output.Process(final, CaptureActions(), DateTime.Now, format, quality), final);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            ShowBalloon("Capture failed", ex.Message);
        }
        finally
        {
            _capturing = false;
        }
    }

    private AfterCaptureAction CaptureActions()
    {
        AfterCaptureAction actions = AfterCaptureAction.None;
        if (_settings.CopyToClipboard) actions |= AfterCaptureAction.CopyToClipboard;
        if (_settings.SaveToFile) actions |= AfterCaptureAction.SaveToFile;
        if (_settings.SaveToFile && _settings.ShowInExplorer) actions |= AfterCaptureAction.ShowInExplorer;
        return actions;
    }

    private void Emit(OutputResult result, CapturedFrame frame)
    {
        Console.WriteLine($"Captured {frame.Width}x{frame.Height} -> {result.FilePath}");
        if (!_settings.ShowNotification) return;

        string? name = result.FilePath is { } path ? Path.GetFileName(path) : null;
        string body = (name, result.ClipboardCopied) switch
        {
            ({ } n, true) => $"Saved & copied: {n}",
            ({ } n, false) => $"Saved: {n}",
            (null, true) => "Copied to clipboard",
            _ => "Captured",
        };

        nint icon = BuildThumbnailIcon(frame);
        ShowBalloon("Screenshot captured", body, icon);

        // Keep the current preview icon alive while its balloon shows; release the previous one.
        if (_lastBalloonIcon != 0) Native.DestroyIcon(_lastBalloonIcon);
        _lastBalloonIcon = icon;
    }

    /// <summary>Builds a small HICON thumbnail of the capture for the notification preview (0 on failure).</summary>
    private static nint BuildThumbnailIcon(CapturedFrame frame, int maxSize = 128)
    {
        (byte[] thumb, int tw, int th) = MakeThumbnail(frame, maxSize);

        var bmi = new Native.BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>(),
            biWidth = tw,
            biHeight = -th, // top-down
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0, // BI_RGB
        };
        nint hbmColor = Native.CreateDIBSection(0, ref bmi, 0, out nint bits, 0, 0);
        if (hbmColor == 0 || bits == 0) return 0;
        Marshal.Copy(thumb, 0, bits, thumb.Length);

        int maskStride = ((tw + 15) / 16) * 2;          // 1-bpp rows are WORD-aligned
        var maskBits = new byte[maskStride * th];       // all-zero AND mask → alpha from the colour bitmap
        nint hbmMask = Native.CreateBitmap(tw, th, 1, 1, maskBits);

        var info = new Native.ICONINFO { fIcon = 1, hbmColor = hbmColor, hbmMask = hbmMask };
        nint icon = Native.CreateIconIndirect(ref info);

        Native.DeleteObject(hbmColor);
        Native.DeleteObject(hbmMask);
        return icon;
    }

    private static (byte[] pixels, int w, int h) MakeThumbnail(CapturedFrame frame, int maxSize)
    {
        int sw = frame.Width, sh = frame.Height;
        float scale = MathF.Min(1f, MathF.Min((float)maxSize / sw, (float)maxSize / sh));
        int tw = Math.Max(1, (int)(sw * scale)), th = Math.Max(1, (int)(sh * scale));

        byte[] src = frame.Pixels;
        var dst = new byte[tw * th * 4];
        for (int y = 0; y < th; y++)
        {
            int sy = Math.Min(sh - 1, y * sh / th);
            for (int x = 0; x < tw; x++)
            {
                int sx = Math.Min(sw - 1, x * sw / tw);
                int si = (sy * sw + sx) * 4, di = (y * tw + x) * 4;
                dst[di] = src[si];
                dst[di + 1] = src[si + 1];
                dst[di + 2] = src[si + 2];
                dst[di + 3] = src[si + 3];
            }
        }
        return (dst, tw, th);
    }

    /// <summary>Quick capture without the overlay: capture, optionally crop, then save + clipboard.</summary>
    private void CaptureDirect(string label, Func<CapturedFrame, CapturedFrame?> crop)
    {
        if (_capturing) return;
        _capturing = true;
        try
        {
            CapturedFrame frame = _engine.CaptureVirtualDesktop();
            if (crop(frame) is { } final) Emit(_output.Process(final, CaptureActions(), DateTime.Now), final);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            ShowBalloon($"{label} failed", ex.Message);
        }
        finally
        {
            _capturing = false;
        }
    }

    private void CaptureFullscreen() => CaptureDirect("Fullscreen capture", frame => frame);

    private void CaptureMonitor() => CaptureDirect("Monitor capture", frame =>
    {
        Native.GetCursorPos(out Native.POINT pt);
        nint monitor = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);
        var info = new Native.MONITORINFO { cbSize = (uint)Marshal.SizeOf<Native.MONITORINFO>() };
        if (monitor == 0 || !Native.GetMonitorInfoW(monitor, ref info)) return frame;
        Native.RECT m = info.rcMonitor;
        return frame.Crop(new PixelRect(m.Left, m.Top, m.Right, m.Bottom));
    });

    // ---- video recording (select a region, then record it to MP4/GIF/WebM) ----

    private void ToggleRecording()
    {
        if (_recorder is { IsRecording: true }) StopRecording();
        else StartRecordingRegion();
    }

    private void StartRecordingRegion()
    {
        if (_recorder is not null) return;
        if (!FfmpegLocator.IsAvailable())
        {
            ShowBalloon("Recording unavailable", "ffmpeg wasn't found. Put ffmpeg.exe next to Kapture (or on PATH).");
            return;
        }
        if (PickRecordingRegion() is { } setup) BeginRecording(setup.Region, setup.Sys, setup.Mic, setup.Fps, setup.Format);
    }

    /// <summary>Freezes the screen, shows the audio/fps/format controls, and lets the user rubber-band a
    /// rectangle to record. Returns the region + the chosen options (null = cancelled).</summary>
    private (PixelRect Region, bool Sys, bool Mic, int Fps, VideoFormat Format)? PickRecordingRegion()
    {
        try
        {
            CapturedFrame frame = _engine.CaptureVirtualDesktop();
            using var d2d = new Direct2DContext();
            OverlayOptions opts = BuildOverlayOptions();
            opts.RegionPickOnly = true;
            opts.RecordSetup = true;
            opts.RecordSystemAudio = _settings.RecordSystemAudio;
            opts.RecordMicrophone = _settings.RecordMicrophone;
            opts.RecordFps = _settings.RecordFps;
            opts.RecordFormatIndex = (int)_settings.RecordFormat;
            using var picker = new OverlayWindow(d2d, frame, opts);
            picker.ShowAndCapture();
            if (picker.SettingsRequested) { OpenSettings(); return null; } // gear on the setup toolbar
            return picker.PickedRegion is { } r
                ? (r, picker.RecordSystemAudio, picker.RecordMicrophone, picker.RecordFps, (VideoFormat)picker.RecordFormatIndex)
                : null;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            ShowBalloon("Recording failed", ex.Message);
            return null;
        }
    }

    private void BeginRecording(PixelRect region, bool systemAudio, bool microphone, int fps, VideoFormat format)
    {
        try
        {
            string ext = format switch { VideoFormat.Gif => "gif", VideoFormat.WebM => "webm", _ => "mp4" };
            string path = FileNamePattern.Resolve(_settings.OutputFolder, "Recording_%y-%mo-%d_%h-%mi-%s", ext, DateTime.Now);

            _recorder = new ScreenRecorder();
            _recorder.Start(new RecordingOptions
            {
                Region = region,
                Fps = fps,
                Format = format,
                OutputPath = path,
                CaptureSystemAudio = systemAudio,
                CaptureMicrophone = microphone,
            });
            UpdateTrayTip("Kapture - recording (press the record hotkey to stop)");
            PixelRect monitor = MonitorRectFor(region);
            _frame = new RecordingFrame(monitor, region, ParseAccent());
            _frame.Show();
            _bar = new RecordingBar(_recorder, StopRecording, AbortRecording, BarPosition(region, monitor));
            _bar.Show();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            _recorder?.Dispose();
            _recorder = null;
            ShowBalloon("Recording failed", ex.Message);
        }
    }

    private void StopRecording()
    {
        ScreenRecorder? rec = _recorder;
        _recorder = null;
        if (rec is null) return;

        RecordingFrame? frame = _frame; RecordingBar? bar = _bar;
        _frame = null; _bar = null;
        frame?.Close(); bar?.Close(); // dispose the non-modal chrome windows

        UpdateTrayTip("Kapture - Ctrl+PrtScn to capture");
        string? path = rec.Stop();
        string? err = rec.Error?.Message ?? rec.FfmpegError;
        rec.Dispose();

        if (path is not null)
        {
            if (_settings.ShowNotification) ShowBalloon("Recording saved", Path.GetFileName(path));
            if (_settings.ShowInExplorer)
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); }
                catch { /* best effort */ }
            }
            Console.WriteLine($"Recording saved -> {path}");
        }
        else
        {
            ShowBalloon("Recording failed", err ?? "ffmpeg produced no output.");
        }
    }

    private void AbortRecording()
    {
        ScreenRecorder? rec = _recorder;
        _recorder = null;
        if (rec is null) return;

        RecordingFrame? frame = _frame; RecordingBar? bar = _bar;
        _frame = null; _bar = null;
        frame?.Close(); bar?.Close();

        UpdateTrayTip("Kapture - Ctrl+PrtScn to capture");
        rec.Abort();   // stops ffmpeg and deletes the partial file
        rec.Dispose();
        if (_settings.ShowNotification) ShowBalloon("Recording discarded", "The recording was aborted and not saved.");
    }

    private void UpdateTrayTip(string tip)
    {
        var data = NewIconData(Native.NIF_TIP);
        data.szTip = tip;
        Native.Shell_NotifyIconW(Native.NIM_MODIFY, ref data);
    }

    private static PixelRect MonitorRectFor(PixelRect region)
    {
        var pt = new Native.POINT { X = (region.Left + region.Right) / 2, Y = (region.Top + region.Bottom) / 2 };
        nint mon = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);
        var info = new Native.MONITORINFO { cbSize = (uint)Marshal.SizeOf<Native.MONITORINFO>() };
        if (mon != 0 && Native.GetMonitorInfoW(mon, ref info))
        {
            Native.RECT m = info.rcMonitor;
            return new PixelRect(m.Left, m.Top, m.Right, m.Bottom);
        }
        return region;
    }

    // The bar sits just below the region; if there's no room it flips above, and if the region fills
    // the screen it pins to the top (it's excluded from the recording either way).
    private static System.Drawing.Point BarPosition(PixelRect region, PixelRect monitor)
    {
        const int barW = 356, barH = 52, gap = 12;
        int x = Math.Clamp((region.Left + region.Right) / 2 - barW / 2, monitor.Left + 8, Math.Max(monitor.Left + 8, monitor.Right - barW - 8));
        int y = region.Bottom + gap + barH <= monitor.Bottom ? region.Bottom + gap
              : region.Top - gap - barH >= monitor.Top ? region.Top - gap - barH
              : monitor.Top + gap;
        return new System.Drawing.Point(x, y);
    }

    private System.Drawing.Color ParseAccent()
    {
        try { return string.IsNullOrWhiteSpace(_settings.AccentColor) ? System.Drawing.Color.DodgerBlue : System.Drawing.ColorTranslator.FromHtml(_settings.AccentColor.Trim()); }
        catch { return System.Drawing.Color.DodgerBlue; }
    }

    private void CaptureActiveWindow() => CaptureDirect("Window capture", frame =>
    {
        nint hwnd = Native.GetForegroundWindow();
        if (hwnd == 0) return frame;
        // Prefer the DWM extended frame bounds (excludes the drop shadow); fall back to the window rect.
        if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_EXTENDED_FRAME_BOUNDS,
                out Native.RECT r, Marshal.SizeOf<Native.RECT>()) != 0 || (r.Right - r.Left) <= 0)
        {
            if (!Native.GetWindowRect(hwnd, out r)) return frame;
        }
        return frame.Crop(new PixelRect(r.Left, r.Top, r.Right, r.Bottom));
    });

    private void OpenSettings()
    {
        UnregisterHotkeys(); // don't let global hotkeys fire while the user is rebinding them
        try
        {
            using var form = new SettingsForm(_settings);
            if (form.ShowDialog() == DialogResult.OK)
            {
                _settings.Save();
                _output = BuildOutput();
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
        }
        finally
        {
            WarnHotkeyConflicts(RegisterHotkeys());
        }
    }

    private void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(_output.Settings.OutputFolder);
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(_output.Settings.OutputFolder) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
        }
    }

    private void Quit()
    {
        if (_recorder is not null) StopRecording(); // finalise the video file before exiting
        if (_lastBalloonIcon != 0) Native.DestroyIcon(_lastBalloonIcon);
        RemoveTrayIcon();
        UnregisterHotkeys();
        Native.DestroyWindow(_hwnd);
    }

    private void AddTrayIcon()
    {
        var data = NewIconData(Native.NIF_MESSAGE | Native.NIF_ICON | Native.NIF_TIP);
        data.uCallbackMessage = TrayCallbackMessage;
        data.hIcon = LoadTrayIcon();
        data.szTip = "Kapture - Ctrl+PrtScn to capture";
        _trayAdded = Native.Shell_NotifyIconW(Native.NIM_ADD, ref data);
    }

    private static nint LoadTrayIcon()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "kap.ico");
        nint h = File.Exists(path)
            ? Native.LoadImageW(0, path, Native.IMAGE_ICON, 0, 0, Native.LR_LOADFROMFILE | Native.LR_DEFAULTSIZE)
            : 0;
        return h != 0 ? h : Native.LoadIconW(0, Native.IDI_APPLICATION);
    }

    private void RemoveTrayIcon()
    {
        if (!_trayAdded) return;
        var data = NewIconData(0);
        Native.Shell_NotifyIconW(Native.NIM_DELETE, ref data);
        _trayAdded = false;
    }

    private void ShowBalloon(string title, string text, nint previewIcon = 0)
    {
        if (!_trayAdded) return;
        var data = NewIconData(Native.NIF_INFO);
        data.szInfoTitle = title;
        data.szInfo = text;
        if (previewIcon != 0)
        {
            data.dwInfoFlags = Native.NIIF_USER | Native.NIIF_LARGE_ICON; // show the screenshot thumbnail
            data.hBalloonIcon = previewIcon;
        }
        else
        {
            data.dwInfoFlags = Native.NIIF_INFO;
        }
        Native.Shell_NotifyIconW(Native.NIM_MODIFY, ref data);
    }

    private Native.NOTIFYICONDATAW NewIconData(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<Native.NOTIFYICONDATAW>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = flags,
        szTip = string.Empty,
        szInfo = string.Empty,
        szInfoTitle = string.Empty,
    };
}
