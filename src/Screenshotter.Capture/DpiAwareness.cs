using System.Runtime.InteropServices;

namespace Screenshotter.Capture;

/// <summary>
/// Process-wide DPI awareness. Must be Per-Monitor-V2 BEFORE any capture, window, or monitor
/// enumeration: only a PMv2 process sees DXGI desktop coordinates and captured textures in the same
/// true physical-pixel space. A DPI-unaware process is virtualized, so a 4K@150% monitor reports
/// 2560x1440 desktop coordinates while its duplicated texture is the native 3840x2160 — a mismatch
/// that misplaces and overruns the composed image.
///
/// The reliable way to set this is the application manifest (applied before any managed code runs);
/// the runtime call below is a belt-and-suspenders fallback for hosts whose manifest differs.
/// </summary>
public static class DpiAwareness
{
    // DPI_AWARENESS_CONTEXT pseudo-handles (HANDLE values).
    private static readonly nint Unaware = -1;
    private static readonly nint System = -2;
    private static readonly nint PerMonitor = -3;
    private static readonly nint PerMonitorV2 = -4;
    private static readonly nint UnawareGdiScaled = -5;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessDpiAwarenessContext(nint value);

    [DllImport("user32.dll")]
    private static extern nint GetThreadDpiAwarenessContext();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AreDpiAwarenessContextsEqual(nint a, nint b);

    /// <summary>
    /// Ensures the process is Per-Monitor-V2 aware (no-op if a manifest already set it — the runtime
    /// call then fails benignly) and returns the resulting effective awareness for logging.
    /// </summary>
    public static string EnsurePerMonitorV2()
    {
        try { SetProcessDpiAwarenessContext(PerMonitorV2); }
        catch (EntryPointNotFoundException) { /* pre-1703 OS */ }
        catch (DllNotFoundException) { /* non-Windows */ }
        return CurrentContext();
    }

    /// <summary>Human-readable name of the calling thread's current DPI awareness context.</summary>
    public static string CurrentContext()
    {
        nint ctx;
        try { ctx = GetThreadDpiAwarenessContext(); }
        catch { return "unknown"; }

        if (AreDpiAwarenessContextsEqual(ctx, PerMonitorV2)) return "PerMonitorV2";
        if (AreDpiAwarenessContextsEqual(ctx, PerMonitor)) return "PerMonitor";
        if (AreDpiAwarenessContextsEqual(ctx, System)) return "System";
        if (AreDpiAwarenessContextsEqual(ctx, UnawareGdiScaled)) return "UnawareGdiScaled";
        if (AreDpiAwarenessContextsEqual(ctx, Unaware)) return "Unaware";
        return $"unknown(0x{ctx:X})";
    }
}
