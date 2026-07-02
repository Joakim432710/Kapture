using System.Runtime.InteropServices;
using Screenshotter.Core;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Screenshotter.Capture;

/// <summary>
/// DXGI Desktop Duplication capture engine (M0 spike).
///
/// For this milestone correctness beats speed: each output is acquired and read back to system
/// memory individually, then assembled into one virtual-desktop BGRA canvas. This validates the
/// genuine risk — that Vortice's Desktop Duplication surface works end-to-end across a real
/// mixed-DPI multi-4K layout — and works on both single- and multi-GPU rigs without cross-adapter
/// resource sharing. The zero-readback GPU-stitch path (keep the composed frame as an
/// ID3D11Texture2D for the overlay to sample) is built in M1 where it actually matters.
/// </summary>
public sealed class CaptureEngine
{
    private const int DxgiErrorWaitTimeout = unchecked((int)0x887A0027);
    private const int DxgiErrorAccessLost = unchecked((int)0x887A0026);
    private const int DxgiErrorNotCurrentlyAvailable = unchecked((int)0x887A0022);

    /// <summary>Number of HDR outputs that were successfully tonemapped in the last capture (diagnostic).</summary>
    public int LastHdrTonemapped { get; private set; }

    /// <summary>Lightweight enumeration of attached outputs for diagnostics / planning.</summary>
    public List<DisplayOutput> EnumerateOutputs()
    {
        var result = new List<DisplayOutput>();
        using IDXGIFactory1 factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out IDXGIAdapter1 adapter).Success; a++)
        {
            using (adapter)
            {
                for (uint o = 0; adapter.EnumOutputs(o, out IDXGIOutput output).Success; o++)
                {
                    using (output)
                    {
                        OutputDescription desc = output.Description;
                        if (!desc.AttachedToDesktop) continue;
                        result.Add(ToDisplayOutput((int)a, (int)o, desc));
                    }
                }
            }
        }
        return result;
    }

    /// <summary>Overlays correctly tonemapped pixels onto the BitBlt canvas for any HDR monitor. GDI
    /// BitBlt can't tonemap HDR (it clips the scRGB composition, leaving it badly overexposed), so for
    /// HDR outputs we duplicate the desktop forced to scRGB FP16 and tonemap it to SDR. SDR monitors and
    /// the no-HDR case are untouched — they keep the fast, reliable BitBlt.</summary>
    private void OverlayHdrOutputs(PixelRect virt, byte[] canvas, int width, int height)
    {
        using IDXGIFactory1 factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out IDXGIAdapter1 adapter).Success; a++)
        {
            using (adapter)
            {
                ID3D11Device? device = null;
                ID3D11DeviceContext? context = null;
                try
                {
                    for (uint o = 0; adapter.EnumOutputs(o, out IDXGIOutput output).Success; o++)
                    {
                        using (output)
                        {
                            OutputDescription desc = output.Description;
                            if (!desc.AttachedToDesktop) continue;
                            bool isHdr;
                            try { using IDXGIOutput6 o6 = output.QueryInterface<IDXGIOutput6>(); isHdr = o6.Description1.ColorSpace == ColorSpaceType.RgbFullG2084NoneP2020; }
                            catch { isHdr = false; }
                            if (!isHdr) continue;

                            if (device is null)
                            {
                                FeatureLevel[] levels = { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 };
                                if (D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, levels, out device).Failure || device is null)
                                    return;
                                context = device.ImmediateContext;
                            }
                            var dc = desc.DesktopCoordinates;
                            var bounds = new PixelRect(dc.Left, dc.Top, dc.Right, dc.Bottom);
                            float sdrWhite = Hdr.SdrWhiteNits(desc.DeviceName);
                            try { if (CaptureHdrOutput(device, context!, output, bounds, virt, canvas, width, height, sdrWhite)) LastHdrTonemapped++; }
                            catch (Exception ex) { Console.Error.WriteLine($"[hdr] {desc.DeviceName}: {ex.Message} — left as SDR BitBlt."); }
                        }
                    }
                }
                finally { context?.Dispose(); device?.Dispose(); }
            }
        }
    }

    private static bool CaptureHdrOutput(
        ID3D11Device device, ID3D11DeviceContext context, IDXGIOutput output,
        PixelRect bounds, PixelRect virt, byte[] canvas, int width, int height, float sdrWhite)
    {
        using IDXGIOutput1 o1 = output.QueryInterface<IDXGIOutput1>();
        IDXGIOutputDuplication dupl;
        try { dupl = o1.DuplicateOutput(device); }
        catch (SharpGenException) { return false; } // can't duplicate — keep the BitBlt pixels

        using (dupl)
        {
            // The duplicated frame's format tells us the composition mode: R16G16B16A16_Float means the
            // desktop is composed in scRGB (HDR content is live) and BitBlt would have clipped it — so we
            // tonemap. An 8-bit frame means SDR composition, which BitBlt already captured correctly, so
            // we leave it. A short poll rides out the initial all-black priming frame; if only black
            // frames arrive (exclusive-fullscreen / protected HDR) we give up quickly and keep BitBlt.
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 400)
            {
                Result hr = dupl.AcquireNextFrame(120, out _, out IDXGIResource? res);
                if (hr.Code == DxgiErrorWaitTimeout) continue;
                if (hr.Failure || res is null) return false;
                try
                {
                    using ID3D11Texture2D tex = res.QueryInterface<ID3D11Texture2D>();
                    Texture2DDescription td = tex.Description;
                    if (td.Format != Format.R16G16B16A16_Float) return false; // SDR composition — BitBlt is correct

                    Texture2DDescription sd = td;
                    sd.Usage = ResourceUsage.Staging; sd.BindFlags = BindFlags.None;
                    sd.CPUAccessFlags = CpuAccessFlags.Read; sd.MiscFlags = ResourceOptionFlags.None;
                    sd.MipLevels = 1; sd.ArraySize = 1;
                    using ID3D11Texture2D staging = device.CreateTexture2D(sd);
                    context.CopyResource(staging, tex);
                    MappedSubresource m = context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                    try
                    {
                        if (FrameIsBlank(m, (int)td.Width, (int)td.Height)) continue; // priming/black — retry
                        TonemapInto(m, (int)td.Width, (int)td.Height, bounds, virt, canvas, width, height, sdrWhite);
                        return true;
                    }
                    finally { context.Unmap(staging, 0); }
                }
                finally { res.Dispose(); dupl.ReleaseFrame(); }
            }
        }
        return false;
    }

    private static bool FrameIsBlank(MappedSubresource m, int w, int h)
    {
        var row = new byte[w * 8];
        for (int y = 0; y < h; y += 53)
        {
            Marshal.Copy(m.DataPointer + (nint)((long)y * m.RowPitch), row, 0, w * 8);
            for (int x = 0; x < w; x += 53)
            {
                int o = x * 8;
                if (row[o] != 0 || row[o + 1] != 0 || row[o + 2] != 0 || row[o + 3] != 0 || row[o + 4] != 0 || row[o + 5] != 0)
                    return false;
            }
        }
        return true;
    }

    private static void TonemapInto(
        MappedSubresource m, int texW, int texH, PixelRect bounds, PixelRect virt,
        byte[] canvas, int width, int height, float sdrWhite)
    {
        int dx = bounds.Left - virt.Left, dy = bounds.Top - virt.Top;
        int copyW = Math.Min(texW, width - dx);
        int copyH = Math.Min(texH, height - dy);
        if (dx < 0 || dy < 0 || copyW <= 0 || copyH <= 0) return;
        var srcRow = new byte[texW * 8];
        for (int y = 0; y < copyH; y++)
        {
            Marshal.Copy(m.DataPointer + (nint)((long)y * m.RowPitch), srcRow, 0, copyW * 8);
            int dstIndex = ((dy + y) * width + dx) * 4;
            Hdr.TonemapRowToBgra(srcRow, 0, canvas, dstIndex, copyW, sdrWhite);
        }
    }

    /// <summary>
    /// Captures the entire virtual desktop into a single CPU-side BGRA frame.
    ///
    /// SDR monitors use GDI BitBlt (like ShareX): reliable, captures the current frame regardless of
    /// motion, no blank-first-frame wait, and ~twice as fast. HDR monitors, however, can't be captured
    /// correctly by BitBlt (it clips the scRGB composition and the result is badly overexposed), so any
    /// HDR output is re-captured via DXGI Desktop Duplication forced to scRGB FP16 and tonemapped to SDR,
    /// then composited over the BitBlt canvas. The duplication engine also lives in
    /// <see cref="CaptureViaDuplication"/> for a future "GPU capture" option / continuous capture.
    /// </summary>
    public CapturedFrame CaptureVirtualDesktop()
    {
        PixelRect virt = VirtualBounds();
        byte[] canvas = CaptureViaBitBlt(virt);
        ForceOpaque(canvas);
        LastHdrTonemapped = 0;
        try { OverlayHdrOutputs(virt, canvas, virt.Width, virt.Height); }
        catch (Exception ex) { Console.Error.WriteLine($"[hdr] tonemap pass skipped: {ex.Message}"); }
        return new CapturedFrame { Width = virt.Width, Height = virt.Height, Pixels = canvas, VirtualBounds = virt };
    }

    private PixelRect VirtualBounds()
    {
        List<DisplayOutput> displays = EnumerateOutputs();
        if (displays.Count == 0)
            throw new InvalidOperationException("No attached display outputs were found.");
        PixelRect virt = displays[0].DesktopBounds;
        for (int i = 1; i < displays.Count; i++) virt = virt.Union(displays[i].DesktopBounds);
        return virt;
    }

    /// <summary>Whole-desktop capture via DXGI Desktop Duplication (GPU), with a BitBlt fallback when
    /// the duplicated frame is blank. Not used for one-shot capture; see <see cref="CaptureVirtualDesktop"/>.</summary>
    public CapturedFrame CaptureViaDuplication()
    {
        // First pass: compute the virtual-desktop bounds from the attached outputs.
        List<DisplayOutput> displays = EnumerateOutputs();
        if (displays.Count == 0)
            throw new InvalidOperationException("No attached display outputs were found.");

        PixelRect virt = displays[0].DesktopBounds;
        for (int i = 1; i < displays.Count; i++) virt = virt.Union(displays[i].DesktopBounds);

        int width = virt.Width;
        int height = virt.Height;
        var canvas = new byte[(long)width * height * 4]; // BGRA, top-down, opaque-by-construction

        PointerCapture? pointer = null;

        // Second pass: per adapter, create a device and duplicate each of its attached outputs.
        using IDXGIFactory1 factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out IDXGIAdapter1 adapter).Success; a++)
        {
            using (adapter)
            {
                FeatureLevel[] levels = { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 };
                Result dr = D3D11.D3D11CreateDevice(
                    adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, levels,
                    out ID3D11Device? device);
                if (dr.Failure || device is null) continue;

                using (device)
                {
                    ID3D11DeviceContext context = device.ImmediateContext;
                    for (uint o = 0; adapter.EnumOutputs(o, out IDXGIOutput output).Success; o++)
                    {
                        using (output)
                        {
                            OutputDescription desc = output.Description;
                            if (!desc.AttachedToDesktop) continue;
                            var dc = desc.DesktopCoordinates;
                            var bounds = new PixelRect(dc.Left, dc.Top, dc.Right, dc.Bottom);
                            CaptureOneOutput(device, context, output, bounds, virt, canvas, width, height, ref pointer);
                        }
                    }
                    context.Dispose();
                }
            }
        }

        // DXGI's first duplicated frame can be blank on a static desktop; fall back to a reliable
        // GDI BitBlt of the whole virtual desktop when that happens (this is why ShareX uses GDI).
        if (IsMostlyBlank(canvas, width, height))
        {
            Console.Error.WriteLine("[capture] Duplication frame was blank; using GDI BitBlt fallback.");
            canvas = CaptureViaBitBlt(virt);
        }
        else if (pointer is not null)
        {
            try { CursorCompositor.Composite(canvas, width, height, virt, pointer); }
            catch (Exception ex) { Console.Error.WriteLine($"[cursor] skipped: {ex.Message}"); }
        }

        ForceOpaque(canvas);
        return new CapturedFrame { Width = width, Height = height, Pixels = canvas, VirtualBounds = virt };
    }

    /// <summary>Reliable whole-virtual-desktop capture via GDI BitBlt (physical px; no cursor).</summary>
    private static byte[] CaptureViaBitBlt(PixelRect virt)
    {
        int w = virt.Width, h = virt.Height;
        var pixels = new byte[(long)w * h * 4];
        nint screenDc = Gdi.GetDC(0);
        nint memDc = Gdi.CreateCompatibleDC(screenDc);
        nint bitmap = Gdi.CreateCompatibleBitmap(screenDc, w, h);
        nint previous = Gdi.SelectObject(memDc, bitmap);
        try
        {
            Gdi.BitBlt(memDc, 0, 0, w, h, screenDc, virt.Left, virt.Top, Gdi.SRCCOPY | Gdi.CAPTUREBLT);
            var bmi = new Gdi.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<Gdi.BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h, // top-down
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0, // BI_RGB
            };
            Gdi.GetDIBits(memDc, bitmap, 0, (uint)h, pixels, ref bmi, 0);
        }
        finally
        {
            Gdi.SelectObject(memDc, previous);
            Gdi.DeleteObject(bitmap);
            Gdi.DeleteDC(memDc);
            Gdi.ReleaseDC(0, screenDc);
        }
        return pixels;
    }

    private static bool IsMostlyBlank(byte[] pixels, int width, int height)
    {
        int count = width * height;
        int step = Math.Max(1, count / 5000);
        for (int p = 0; p < count; p += step)
        {
            int i = p * 4;
            if (pixels[i] >= 16 || pixels[i + 1] >= 16 || pixels[i + 2] >= 16) return false;
        }
        return true;
    }

    private static void ForceOpaque(byte[] pixels)
    {
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
    }

    private void CaptureOneOutput(
        ID3D11Device device, ID3D11DeviceContext context, IDXGIOutput output,
        PixelRect bounds, PixelRect virt, byte[] canvas, int width, int height,
        ref PointerCapture? pointer)
    {
        IDXGIOutputDuplication dupl;
        try
        {
            using IDXGIOutput1 output1 = output.QueryInterface<IDXGIOutput1>();
            dupl = output1.DuplicateOutput(device);
        }
        catch (SharpGenException ex) when (ex.ResultCode.Code == DxgiErrorNotCurrentlyAvailable)
        {
            Console.Error.WriteLine($"[capture] {bounds}: duplication not available (too many duplications?) — skipped.");
            return;
        }

        using (dupl)
        {
            // On a static desktop the first AcquireNextFrame can time out; retry to obtain the
            // initial desktop image (the first successful acquire returns the full frame).
            IDXGIResource? desktopResource = null;
            OutduplFrameInfo frameInfo = default;
            bool acquired = false;
            for (int attempt = 0; attempt < 15 && !acquired; attempt++)
            {
                Result hr = dupl.AcquireNextFrame(300, out frameInfo, out desktopResource);
                if (hr.Success) { acquired = true; break; }
                if (hr.Code == DxgiErrorWaitTimeout) continue;
                if (hr.Code == DxgiErrorAccessLost)
                {
                    Console.Error.WriteLine($"[capture] {bounds}: access lost during acquire — skipped.");
                    return;
                }
                hr.CheckError();
            }

            if (!acquired || desktopResource is null)
            {
                Console.Error.WriteLine($"[capture] {bounds}: no frame produced (static screen?) — left blank.");
                return;
            }

            try
            {
                using ID3D11Texture2D tex = desktopResource.QueryInterface<ID3D11Texture2D>();

                if (pointer is null && frameInfo.PointerPosition.Visible && frameInfo.PointerShapeBufferSize > 0)
                {
                    try { pointer = ReadPointerShape(dupl, frameInfo, bounds); }
                    catch (Exception ex) { Console.Error.WriteLine($"[cursor] read failed: {ex.Message}"); }
                }

                ReadBackInto(device, context, tex, bounds, virt, canvas, width, height);
            }
            finally
            {
                desktopResource.Dispose();
                dupl.ReleaseFrame();
            }
        }
    }

    private static void ReadBackInto(
        ID3D11Device device, ID3D11DeviceContext context, ID3D11Texture2D source,
        PixelRect bounds, PixelRect virt, byte[] canvas, int width, int height)
    {
        Texture2DDescription td = source.Description;
        var stagingDesc = new Texture2DDescription
        {
            Width = td.Width,
            Height = td.Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = td.Format,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None,
        };

        using ID3D11Texture2D staging = device.CreateTexture2D(stagingDesc);
        context.CopyResource(staging, source);

        MappedSubresource map = context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            int dx = bounds.Left - virt.Left;
            int dy = bounds.Top - virt.Top;
            // Copy the native-resolution texture into the canvas, clamped to the canvas extent so a
            // texture/bounds size mismatch (e.g. a non-PMv2 caller) can never overrun the buffer.
            int copyW = Math.Min((int)td.Width, width - dx);
            int copyH = Math.Min((int)td.Height, height - dy);
            if (dx < 0 || dy < 0 || copyW <= 0 || copyH <= 0) return;
            int rowBytes = copyW * 4;
            for (int y = 0; y < copyH; y++)
            {
                nint srcRow = map.DataPointer + (nint)((long)y * map.RowPitch);
                int dstIndex = ((dy + y) * width + dx) * 4;
                Marshal.Copy(srcRow, canvas, dstIndex, rowBytes);
            }
        }
        finally
        {
            context.Unmap(staging, 0);
        }
    }

    private static unsafe PointerCapture? ReadPointerShape(
        IDXGIOutputDuplication dupl, OutduplFrameInfo frameInfo, PixelRect bounds)
    {
        uint size = frameInfo.PointerShapeBufferSize;
        var buffer = new byte[size];
        OutduplPointerShapeInfo info;
        fixed (byte* p = buffer)
        {
            Result hr = dupl.GetFramePointerShape(size, (nint)p, out _, out info);
            if (hr.Failure) return null;
        }

        var pos = frameInfo.PointerPosition.Position;
        return new PointerCapture(
            bounds.Left + pos.X, bounds.Top + pos.Y,
            (int)info.Width, (int)info.Height, (int)info.Pitch, (int)info.Type, buffer);
    }

    private static DisplayOutput ToDisplayOutput(int adapterIndex, int outputIndex, OutputDescription desc)
    {
        var dc = desc.DesktopCoordinates;
        return new DisplayOutput
        {
            AdapterIndex = adapterIndex,
            OutputIndex = outputIndex,
            DeviceName = desc.DeviceName,
            MonitorHandle = desc.Monitor,
            DesktopBounds = new PixelRect(dc.Left, dc.Top, dc.Right, dc.Bottom),
            Rotation = desc.Rotation,
        };
    }
}
