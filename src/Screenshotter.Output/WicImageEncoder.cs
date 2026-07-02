using Screenshotter.Capture;
using Screenshotter.Core;
using Vortice.WIC;

namespace Screenshotter.Output;

/// <summary>
/// Encodes a captured BGRA frame to a file via the Windows Imaging Component. WriteSource converts
/// the 32-bpp BGRA source to whatever the target container needs (e.g. 24-bpp for JPEG, dropping
/// the alpha). PNG keeps alpha; PngWriter is used for PNG elsewhere (and for the clipboard).
/// </summary>
public static class WicImageEncoder
{
    public static string Extension(ImageFileFormat format) => format switch
    {
        ImageFileFormat.Jpeg => "jpg",
        ImageFileFormat.Bmp => "bmp",
        _ => "png",
    };

    public static void Save(CapturedFrame frame, string path, ImageFileFormat format, int jpegQuality = 90)
    {
        ContainerFormat container = format switch
        {
            ImageFileFormat.Jpeg => ContainerFormat.Jpeg,
            ImageFileFormat.Bmp => ContainerFormat.Bmp,
            _ => ContainerFormat.Png,
        };

        // JPEG and BMP have no usable alpha, so flatten any transparency (shaped oval/lasso regions
        // are transparent outside the shape) over white - otherwise WriteSource drops alpha and the
        // corners come out black.
        byte[] pixels = CompositeOverWhite(frame.Pixels);

        using var factory = new IWICImagingFactory();
        using IWICBitmap source = factory.CreateBitmapFromMemory(
            (uint)frame.Width, (uint)frame.Height, PixelFormat.Format32bppBGRA, pixels, (uint)frame.Stride);

        using FileStream stream = File.Create(path);
        using IWICBitmapEncoder encoder = factory.CreateEncoder(container, stream, BitmapEncoderCacheOption.NoCache);
        using IWICBitmapFrameEncode frameEncode = encoder.CreateNewFrame(out var props);
        if (format == ImageFileFormat.Jpeg && props is not null)
            props.Set("ImageQuality", Math.Clamp(jpegQuality, 1, 100) / 100f);
        frameEncode.Initialize(props);
        frameEncode.WriteSource(source);
        frameEncode.Commit();
        encoder.Commit();
    }

    // Returns a fully-opaque BGRA copy with any partial/zero alpha blended over white.
    private static byte[] CompositeOverWhite(byte[] bgra)
    {
        var outp = new byte[bgra.Length];
        for (int i = 0; i < bgra.Length; i += 4)
        {
            byte a = bgra[i + 3];
            if (a == 255)
            {
                outp[i] = bgra[i]; outp[i + 1] = bgra[i + 1]; outp[i + 2] = bgra[i + 2];
            }
            else
            {
                int inv = 255 - a;
                outp[i] = (byte)((bgra[i] * a + 255 * inv) / 255);
                outp[i + 1] = (byte)((bgra[i + 1] * a + 255 * inv) / 255);
                outp[i + 2] = (byte)((bgra[i + 2] * a + 255 * inv) / 255);
            }
            outp[i + 3] = 255;
        }
        return outp;
    }
}
