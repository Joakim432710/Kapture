using System.Runtime.InteropServices;

namespace Screenshotter.Capture;

/// <summary>GDI interop for the reliable BitBlt capture fallback (used when Desktop Duplication
/// hands back a blank frame, e.g. on a static desktop, or is otherwise unavailable).</summary>
internal static class Gdi
{
    public const uint SRCCOPY = 0x00CC0020;
    public const uint CAPTUREBLT = 0x40000000;

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("user32.dll")] public static extern nint GetDC(nint hWnd);
    [DllImport("user32.dll")] public static extern int ReleaseDC(nint hWnd, nint hDC);
    [DllImport("gdi32.dll")] public static extern nint CreateCompatibleDC(nint hDC);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(nint hDC);
    [DllImport("gdi32.dll")] public static extern nint CreateCompatibleBitmap(nint hDC, int width, int height);
    [DllImport("gdi32.dll")] public static extern nint SelectObject(nint hDC, nint hObject);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(nint hObject);

    [DllImport("gdi32.dll")]
    public static extern bool BitBlt(nint hdcDest, int x, int y, int width, int height,
        nint hdcSrc, int xSrc, int ySrc, uint rop);

    [DllImport("gdi32.dll")]
    public static extern int GetDIBits(nint hdc, nint hbmp, uint start, uint lines,
        byte[] bits, ref BITMAPINFOHEADER bmi, uint usage);
}
