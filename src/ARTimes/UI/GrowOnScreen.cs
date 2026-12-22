using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ARTimes.UI;

/// <summary>
/// Keeps a window sized to its content on its screen, off the taskbar, when the content
/// grows: its buttons would go under the edge otherwise. In pixels, the only unit two
/// screens of different scales share.
/// </summary>
internal static partial class GrowOnScreen
{
    /// <summary>Follows the size of <paramref name="window"/>; call from its constructor.</summary>
    public static void Attach(Window window)
    {
        window.Loaded += (_, _) => Place(window, window.ActualHeight, window.ActualHeight);
        window.SizeChanged += (_, e) =>
        {
            if (window.IsLoaded && e.HeightChanged) Place(window, e.PreviousSize.Height, e.NewSize.Height);
        };
    }

    /// <summary>Lets <paramref name="window"/> be as tall as the screen it is on, less a
    /// margin; call before its content grows.</summary>
    public static void LimitHeight(Window window)
    {
        if (WorkAreaMaximize.WorkAreaOf(new WindowInteropHelper(window).Handle) is not { } area) return;
        window.MaxHeight = Math.Max(320, area.Height / VisualTreeHelper.GetDpi(window).DpiScaleY - 80);
    }

    // The heights come from WPF: it tells the new one before it gives it to the window.
    private static void Place(Window window, double before, double after)
    {
        nint handle = new WindowInteropHelper(window).Handle;
        if (WorkAreaMaximize.WorkAreaOf(handle) is not { } area || !GetWindowRect(handle, out var now)) return;
        double scale = VisualTreeHelper.GetDpi(window).DpiScaleY;
        int top = GrownTop.Of(now.Top, (int)Math.Ceiling(before * scale), (int)Math.Ceiling(after * scale),
                              area.Y, area.Y + area.Height);
        if (top != now.Top) SetWindowPos(handle, 0, now.Left, top, 0, 0, NoSize | NoZOrder | NoActivate);
    }

    private const uint NoSize = 0x0001, NoZOrder = 0x0004, NoActivate = 0x0010;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint window, out RectInt rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct RectInt { public int Left, Top, Right, Bottom; }
}
