using System.Runtime.InteropServices;
using Screenshotter.Capture;
using Screenshotter.Core;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using FeatureLevel = Vortice.Direct3D.FeatureLevel;
using AlphaMode = Vortice.DCommon.AlphaMode;

namespace Screenshotter.Overlay;

/// <summary>
/// Owns the Direct3D 11 + Direct2D + DirectWrite devices used to render the overlay. Provides both
/// an offscreen render target (for deterministic, screenshot-able testing) and the building blocks
/// the live windowed overlay swap chain will reuse.
/// </summary>
public sealed class Direct2DContext : IDisposable
{
    public ID3D11Device D3DDevice { get; }
    public ID3D11DeviceContext D3DContext { get; }
    public ID2D1Device D2DDevice { get; }
    public ID2D1DeviceContext Context { get; }
    public IDWriteFactory DWriteFactory { get; }

    private readonly ID2D1Factory1 _d2dFactory;

    public Direct2DContext()
    {
        FeatureLevel[] levels = { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 };
        D3D11.D3D11CreateDevice(
            null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, levels,
            out ID3D11Device? device).CheckError();
        D3DDevice = device!;
        D3DContext = D3DDevice.ImmediateContext;

        _d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory1>(Vortice.Direct2D1.FactoryType.SingleThreaded);
        using IDXGIDevice dxgiDevice = D3DDevice.QueryInterface<IDXGIDevice>();
        D2DDevice = _d2dFactory.CreateDevice(dxgiDevice);
        Context = D2DDevice.CreateDeviceContext(DeviceContextOptions.None);
        DWriteFactory = DWrite.DWriteCreateFactory<IDWriteFactory>();
    }

    /// <summary>Creates an immutable D2D bitmap holding the captured desktop (BGRA, alpha ignored).</summary>
    public ID2D1Bitmap CreateSnapshotBitmap(CapturedFrame frame)
    {
        var props = new BitmapProperties(
            new PixelFormat(Format.B8G8R8A8_UNorm, AlphaMode.Ignore), 96f, 96f);
        var size = new SizeI(frame.Width, frame.Height);
        GCHandle handle = GCHandle.Alloc(frame.Pixels, GCHandleType.Pinned);
        try
        {
            return Context.CreateBitmap(size, handle.AddrOfPinnedObject(), (uint)frame.Stride, props);
        }
        finally
        {
            handle.Free();
        }
    }

    /// <summary>Creates an offscreen GPU render target (D2D target bitmap + backing texture).</summary>
    public (ID3D11Texture2D texture, ID2D1Bitmap1 target) CreateOffscreenTarget(int width, int height)
    {
        var desc = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = ResourceOptionFlags.None,
        };
        ID3D11Texture2D texture = D3DDevice.CreateTexture2D(desc);
        using IDXGISurface surface = texture.QueryInterface<IDXGISurface>();
        var props = new BitmapProperties1(
            new PixelFormat(Format.B8G8R8A8_UNorm, AlphaMode.Premultiplied),
            96f, 96f, BitmapOptions.Target);
        ID2D1Bitmap1 target = Context.CreateBitmapFromDxgiSurface(surface, props);
        return (texture, target);
    }

    /// <summary>Copies a render-target texture back to a CPU <see cref="CapturedFrame"/> (for tests).</summary>
    public CapturedFrame ReadbackToFrame(ID3D11Texture2D texture, PixelRect virt)
    {
        Texture2DDescription td = texture.Description;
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
        using ID3D11Texture2D staging = D3DDevice.CreateTexture2D(stagingDesc);
        D3DContext.CopyResource(staging, texture);

        int w = (int)td.Width, h = (int)td.Height;
        var pixels = new byte[(long)w * h * 4];
        MappedSubresource map = D3DContext.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            for (int y = 0; y < h; y++)
                Marshal.Copy(map.DataPointer + (nint)((long)y * map.RowPitch), pixels, y * w * 4, w * 4);
        }
        finally
        {
            D3DContext.Unmap(staging, 0);
        }

        // The offscreen D2D target is premultiplied-alpha, but PNG and the clipboard expect straight
        // alpha. Un-premultiply so feathered/shaped-region edges don't pick up a dark fringe.
        Unpremultiply(pixels);
        return new CapturedFrame { Width = w, Height = h, Pixels = pixels, VirtualBounds = virt };
    }

    private static void Unpremultiply(byte[] bgra)
    {
        for (int i = 0; i < bgra.Length; i += 4)
        {
            byte a = bgra[i + 3];
            if (a is 0 or 255) continue; // fully transparent / fully opaque are unchanged
            bgra[i] = (byte)Math.Min(255, bgra[i] * 255 / a);
            bgra[i + 1] = (byte)Math.Min(255, bgra[i + 1] * 255 / a);
            bgra[i + 2] = (byte)Math.Min(255, bgra[i + 2] * 255 / a);
        }
    }

    public void Dispose()
    {
        Context.Dispose();
        D2DDevice.Dispose();
        DWriteFactory.Dispose();
        _d2dFactory.Dispose();
        D3DContext.Dispose();
        D3DDevice.Dispose();
    }
}
