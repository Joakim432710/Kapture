using Screenshotter.Core;

namespace Screenshotter.Capture;

/// <summary>
/// Blends a captured mouse cursor onto a BGRA canvas. DXGI delivers the cursor separately from the
/// desktop image, in one of three shape formats, so we reproduce the standard compositing rules.
/// </summary>
internal static class CursorCompositor
{
    public static void Composite(byte[] canvas, int width, int height, PixelRect virt, PointerCapture c)
    {
        int ox = c.GlobalX - virt.Left;
        int oy = c.GlobalY - virt.Top;
        switch (c.ShapeType)
        {
            case PointerCapture.Color: CompositeColor(canvas, width, height, ox, oy, c); break;
            case PointerCapture.MaskedColor: CompositeMaskedColor(canvas, width, height, ox, oy, c); break;
            case PointerCapture.Monochrome: CompositeMonochrome(canvas, width, height, ox, oy, c); break;
        }
    }

    // 32-bpp BGRA cursor with straight alpha — simple over-blend.
    private static void CompositeColor(byte[] dst, int w, int h, int ox, int oy, PointerCapture c)
    {
        for (int y = 0; y < c.Height; y++)
        {
            int dyy = oy + y;
            if (dyy < 0 || dyy >= h) continue;
            for (int x = 0; x < c.Width; x++)
            {
                int dxx = ox + x;
                if (dxx < 0 || dxx >= w) continue;
                int si = y * c.Pitch + x * 4;
                byte a = c.Shape[si + 3];
                if (a == 0) continue;
                int di = (dyy * w + dxx) * 4;
                int inv = 255 - a;
                dst[di] = (byte)((c.Shape[si] * a + dst[di] * inv) / 255);
                dst[di + 1] = (byte)((c.Shape[si + 1] * a + dst[di + 1] * inv) / 255);
                dst[di + 2] = (byte)((c.Shape[si + 2] * a + dst[di + 2] * inv) / 255);
                dst[di + 3] = 255;
            }
        }
    }

    // 32-bpp where the alpha byte is a mask flag: 0 => copy opaque, 0xFF => XOR with the screen.
    private static void CompositeMaskedColor(byte[] dst, int w, int h, int ox, int oy, PointerCapture c)
    {
        for (int y = 0; y < c.Height; y++)
        {
            int dyy = oy + y;
            if (dyy < 0 || dyy >= h) continue;
            for (int x = 0; x < c.Width; x++)
            {
                int dxx = ox + x;
                if (dxx < 0 || dxx >= w) continue;
                int si = y * c.Pitch + x * 4;
                int di = (dyy * w + dxx) * 4;
                if (c.Shape[si + 3] == 0)
                {
                    dst[di] = c.Shape[si];
                    dst[di + 1] = c.Shape[si + 1];
                    dst[di + 2] = c.Shape[si + 2];
                }
                else
                {
                    dst[di] ^= c.Shape[si];
                    dst[di + 1] ^= c.Shape[si + 1];
                    dst[di + 2] ^= c.Shape[si + 2];
                }
                dst[di + 3] = 255;
            }
        }
    }

    // 1-bpp: top half is the AND mask, bottom half is the XOR mask (each c.Height/2 rows).
    private static void CompositeMonochrome(byte[] dst, int w, int h, int ox, int oy, PointerCapture c)
    {
        int ah = c.Height / 2;
        for (int y = 0; y < ah; y++)
        {
            int dyy = oy + y;
            if (dyy < 0 || dyy >= h) continue;
            for (int x = 0; x < c.Width; x++)
            {
                int dxx = ox + x;
                if (dxx < 0 || dxx >= w) continue;
                int andBit = (c.Shape[y * c.Pitch + (x >> 3)] >> (7 - (x & 7))) & 1;
                int xorBit = (c.Shape[(ah + y) * c.Pitch + (x >> 3)] >> (7 - (x & 7))) & 1;
                int di = (dyy * w + dxx) * 4;
                if (andBit == 0)
                {
                    byte v = xorBit == 1 ? (byte)255 : (byte)0; // white or black
                    dst[di] = v; dst[di + 1] = v; dst[di + 2] = v;
                }
                else if (xorBit == 1)
                {
                    dst[di] ^= 255; dst[di + 1] ^= 255; dst[di + 2] ^= 255; // invert screen
                }
                // andBit==1 && xorBit==0 => transparent, leave destination untouched
                dst[di + 3] = 255;
            }
        }
    }
}
