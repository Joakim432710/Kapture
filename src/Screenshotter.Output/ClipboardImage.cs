using System.Runtime.InteropServices;
using Screenshotter.Capture;

namespace Screenshotter.Output;

/// <summary>
/// Writes an image to the Windows clipboard in the most-compatible format set. Following the plan's
/// reduced first cut, it sets the registered "PNG" format (what Chromium/Electron/Office prefer, and
/// the reliable transparency path) plus CF_DIBV5; Windows auto-synthesizes CF_DIB and CF_BITMAP from
/// the latter for alpha-unaware apps. Opening the clipboard is wrapped in a retry loop because other
/// processes frequently hold it briefly.
/// </summary>
public static class ClipboardImage
{
    private const uint CF_DIB = 8;
    private const uint CF_DIBV5 = 17;
    private const uint GMEM_MOVEABLE = 0x0002;

    /// <summary>Copies the frame to the clipboard. Returns false if the clipboard stays unavailable.</summary>
    public static bool TryCopy(CapturedFrame frame, nint ownerHwnd = 0)
    {
        byte[] png = EncodePng(frame);
        byte[] dibV5 = BuildDibV5(frame);
        uint cfPng = RegisterClipboardFormatW("PNG");

        for (int attempt = 0; attempt < 20; attempt++)
        {
            if (OpenClipboard(ownerHwnd))
            {
                try
                {
                    EmptyClipboard();
                    bool ok = true;
                    if (cfPng != 0) ok &= SetBytes(cfPng, png);
                    ok &= SetBytes(CF_DIBV5, dibV5);
                    return ok;
                }
                finally
                {
                    CloseClipboard();
                }
            }
            Thread.Sleep(100);
        }
        return false;
    }

    /// <summary>True if the clipboard currently holds an image in one of our formats (test helper).</summary>
    public static bool IsImageAvailable()
    {
        uint cfPng = RegisterClipboardFormatW("PNG");
        return IsClipboardFormatAvailable(CF_DIBV5)
            || IsClipboardFormatAvailable(CF_DIB)
            || (cfPng != 0 && IsClipboardFormatAvailable(cfPng));
    }

    private static byte[] EncodePng(CapturedFrame frame)
    {
        using var ms = new MemoryStream();
        PngWriter.Save(frame.Pixels, frame.Width, frame.Height, ms);
        return ms.ToArray();
    }

    // BITMAPV5HEADER (124 bytes, top-down via negative height, straight-alpha BGRA) + pixel data.
    private static byte[] BuildDibV5(CapturedFrame frame)
    {
        int w = frame.Width, h = frame.Height;
        int dataSize = w * h * 4;
        using var ms = new MemoryStream(124 + dataSize);
        using (var bw = new BinaryWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            bw.Write(124u);            // bV5Size
            bw.Write(w);               // bV5Width
            bw.Write(-h);              // bV5Height (negative = top-down)
            bw.Write((ushort)1);       // bV5Planes
            bw.Write((ushort)32);      // bV5BitCount
            bw.Write(0u);              // bV5Compression = BI_RGB
            bw.Write((uint)dataSize);  // bV5SizeImage
            bw.Write(0);               // bV5XPelsPerMeter
            bw.Write(0);               // bV5YPelsPerMeter
            bw.Write(0u);              // bV5ClrUsed
            bw.Write(0u);              // bV5ClrImportant
            bw.Write(0x00FF0000u);     // bV5RedMask
            bw.Write(0x0000FF00u);     // bV5GreenMask
            bw.Write(0x000000FFu);     // bV5BlueMask
            bw.Write(0xFF000000u);     // bV5AlphaMask
            bw.Write(0x73524742u);     // bV5CSType = 'sRGB'
            for (int i = 0; i < 9; i++) bw.Write(0); // CIEXYZTRIPLE endpoints (36 bytes)
            bw.Write(0u);              // bV5GammaRed
            bw.Write(0u);              // bV5GammaGreen
            bw.Write(0u);              // bV5GammaBlue
            bw.Write(4u);              // bV5Intent = LCS_GM_IMAGES
            bw.Write(0u);              // bV5ProfileData
            bw.Write(0u);              // bV5ProfileSize
            bw.Write(0u);              // bV5Reserved
        }
        ms.Write(frame.Pixels, 0, dataSize); // already top-down BGRA
        return ms.ToArray();
    }

    private static bool SetBytes(uint format, byte[] data)
    {
        nint hMem = GlobalAlloc(GMEM_MOVEABLE, (nuint)data.Length);
        if (hMem == 0) return false;
        nint ptr = GlobalLock(hMem);
        if (ptr == 0) { GlobalFree(hMem); return false; }
        Marshal.Copy(data, 0, ptr, data.Length);
        GlobalUnlock(hMem);
        if (SetClipboardData(format, hMem) == 0) { GlobalFree(hMem); return false; }
        return true; // on success the system owns hMem
    }

    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint hWndNewOwner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint hMem);
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormatW(string name);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint hMem);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint hMem);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint hMem);
}
