using System.Runtime.InteropServices;

namespace Screenshotter.Overlay;

/// <summary>Minimal Win32 interop for borderless Direct2D windows (overlay, editor).</summary>
public static class Win32
{
    public const uint WM_DESTROY = 0x0002;
    public const uint WM_PAINT = 0x000F;
    public const uint WM_KEYDOWN = 0x0100;
    public const uint WM_CHAR = 0x0102;
    public const uint WM_MOUSEMOVE = 0x0200;
    public const uint WM_LBUTTONDOWN = 0x0201;
    public const uint WM_LBUTTONUP = 0x0202;
    public const uint WM_RBUTTONDOWN = 0x0204;
    public const uint WM_SETCURSOR = 0x0020;
    public const int HTCLIENT = 1;

    public const int VK_ESCAPE = 0x1B;
    public const int VK_RETURN = 0x0D;

    public const uint WS_POPUP = 0x80000000;
    public const uint WS_VISIBLE = 0x10000000;
    public const uint WS_EX_TOPMOST = 0x00000008;
    public const uint WS_EX_TOOLWINDOW = 0x00000080;

    public const int IDC_ARROW = 32512;
    public const int IDC_IBEAM = 32513;
    public const int IDC_CROSS = 32515;
    public const uint MONITOR_DEFAULTTONEAREST = 2;
    public const int MDT_EFFECTIVE_DPI = 0;

    public const int SW_SHOW = 5;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    public delegate nint WndProc(nint hWnd, uint msg, nuint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG
    {
        public nint hwnd;
        public uint message;
        public nuint wParam;
        public nint lParam;
        public uint time;
        public POINT pt;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public nint lpszMenuName;
        public nint lpszClassName;
        public nint hIconSm;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern ushort RegisterClassExW(in WNDCLASSEXW wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern nint CreateWindowExW(
        uint exStyle, nint className, string? windowName, uint style,
        int x, int y, int width, int height,
        nint parent, nint menu, nint hInstance, nint param);

    [DllImport("user32.dll")]
    public static extern nint DefWindowProcW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(nint hWnd, int cmdShow);

    [DllImport("user32.dll")]
    public static extern bool UpdateWindow(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ValidateRect(nint hWnd, nint rect);

    [DllImport("user32.dll")]
    public static extern int GetMessageW(out MSG msg, nint hWnd, uint filterMin, uint filterMax);

    [DllImport("user32.dll")]
    public static extern bool TranslateMessage(in MSG msg);

    [DllImport("user32.dll")]
    public static extern nint DispatchMessageW(in MSG msg);

    [DllImport("user32.dll")]
    public static extern void PostQuitMessage(int exitCode);

    [DllImport("user32.dll")]
    public static extern nint SetCapture(nint hWnd);

    [DllImport("user32.dll")]
    public static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern nint LoadCursorW(nint hInstance, nint cursorName);

    [DllImport("user32.dll")]
    public static extern nint SetCursor(nint hCursor);

    [DllImport("user32.dll")]
    public static extern nint MonitorFromPoint(POINT pt, uint flags);

    [DllImport("shcore.dll")]
    public static extern int GetDpiForMonitor(nint hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern nint GetModuleHandleW(string? moduleName);

    public static int GetXLParam(nint lParam) => (short)(lParam.ToInt64() & 0xFFFF);
    public static int GetYLParam(nint lParam) => (short)((lParam.ToInt64() >> 16) & 0xFFFF);

    private const uint SPI_GETWORKAREA = 0x0030;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool SystemParametersInfoW(uint action, uint uiParam, ref RECT pvParam, uint winIni);

    /// <summary>Primary monitor work area (excludes the taskbar), physical pixels.</summary>
    public static (int x, int y, int width, int height) PrimaryWorkArea()
    {
        var r = new RECT();
        if (SystemParametersInfoW(SPI_GETWORKAREA, 0, ref r, 0))
            return (r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        return (0, 0, 1920, 1080);
    }

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int virtualKey);

    public static bool IsControlDown => (GetKeyState(0x11) & 0x8000) != 0; // VK_CONTROL
    public static bool IsShiftDown => (GetKeyState(0x10) & 0x8000) != 0;   // VK_SHIFT

    /// <summary>Effective DPI of the monitor under the given physical-pixel point (96 = 100%).</summary>
    public static int DpiForPoint(int x, int y)
    {
        nint mon = MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
        if (mon != 0 && GetDpiForMonitor(mon, MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0)
            return (int)dpiX;
        return 96;
    }
}
