using Screenshotter.App;
using Screenshotter.Capture;

internal static class Program
{

    [STAThread] // required for the WinForms settings window and common file dialogs
    private static void Main()
    {
        // Per-Monitor DPI awareness must be set before any window or capture.
        DpiAwareness.EnsurePerMonitorV2();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        try
        {
            new TrayApp().Run();
        }
        catch (Exception ex)
        {
            // No console in a WinExe; surface fatal startup errors visibly.
            Native.MessageBoxW(0, ex.ToString(), "Kapture - fatal error", 0x10 /* MB_ICONERROR */);
        }
    }
}
