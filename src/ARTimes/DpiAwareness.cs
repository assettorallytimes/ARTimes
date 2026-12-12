using System.Runtime.InteropServices;

namespace ARTimes;

/// <summary>
/// ARTimes draws at two scales. The process is DPI-unaware (app.manifest): the streaming
/// overlays need it, and so does WebView2, which takes the awareness of the process that
/// hosts it. The application's own windows are sharp: its UI thread alone is made aware of
/// each screen's scale, and the overlays live on a thread of their own, left as the process
/// is (<see cref="Live.OverlayThread"/>).
/// </summary>
internal static partial class DpiAwareness
{
    private const nint PerMonitorV2 = -4;   // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2

    [LibraryImport("user32.dll")]
    private static partial nint SetThreadDpiAwarenessContext(nint context);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForSystem();

    private const uint OrTheMainScreen = 1;   // MONITOR_DEFAULTTOPRIMARY

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint window, uint otherwise);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromPoint(PointInt point, uint otherwise);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointInt { public int X, Y; }

    /// <summary>
    /// Makes the calling thread aware of each screen's scale, and with it every window it
    /// creates from now on. Called before WPF creates the first one, which is hidden: WPF
    /// runs its timers and what follows an await from it, at the scale it was born with,
    /// and the tooltips and dialogs opened there would be blurred or misplaced otherwise.
    /// A Windows that refuses (before 1703) leaves the thread as it was, only blurred.
    /// </summary>
    public static void MakeThisThreadSharp() => SetThreadDpiAwarenessContext(PerMonitorV2);

    /// <summary>
    /// What turns a position read at <paramref name="scale"/>, the one of the screen
    /// <paramref name="window"/> is on, into one at the main screen's: 1 on the main screen
    /// itself. Not left to the division there: Windows may keep telling the scale the main
    /// screen had when ARTimes started, under a fullscreen game.
    /// </summary>
    public static double ToMainScreen(nint window, double scale)
        => MonitorFromWindow(window, OrTheMainScreen) == MonitorFromPoint(default, OrTheMainScreen)
            ? 1 : scale / (GetDpiForSystem() / 96.0);
}
