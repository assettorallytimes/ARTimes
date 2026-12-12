using System.Windows;
using System.Windows.Threading;

namespace ARTimes.Live;

/// <summary>
/// An overlay as the Live screen drives it, from the UI thread: its window lives on
/// <see cref="OverlayThread"/>. Every call returns once done there.
/// </summary>
internal sealed class Overlay
{
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private readonly OverlayWindow _window;
    private bool _windowClosed;   // on the overlays' thread
    private bool _closed;         // on the UI thread, told a little later

    /// <inheritdoc cref="OverlayWindow(string, string, double, double, string?, bool, OverlayState?)"/>
    public Overlay(string url, string title, double width, double height,
                   string? fitSelector, bool byHeight, OverlayState saved)
    {
        _window = OverlayThread.Run(() =>
        {
            var window = new OverlayWindow(url, title, width, height, fitSelector, byHeight, saved);
            // closed by the player or by a failure: told later, never waiting for the UI thread
            window.Closed += (_, _) =>
            {
                _windowClosed = true;
                _ui.BeginInvoke(RaiseClosed);
            };
            return window;
        });
    }

    /// <summary>Raised once, on the UI thread, whoever closed the overlay.</summary>
    public event Action? Closed;

    /// <summary>Where the player put the overlay, even once it is closed.</summary>
    public Rect PlacedBounds => OverlayThread.Run(() => _window.PlacedBounds);

    public void Show() => OnWindow(w => w.Show());

    public void SetTitle(string title) => OnWindow(w => w.SetTitle(title));

    public void SetTopmost(bool on) => OnWindow(w => w.SetTopmost(on));

    public void SetClickThrough(bool on) => OnWindow(w => w.SetClickThrough(on));

    public void SetBackgroundOpacity(int pct) => OnWindow(w => w.SetBackgroundOpacity(pct));

    /// <summary>Closes the window. <see cref="Closed"/> is raised before this returns:
    /// stopping the web page counts on it to keep which overlays were open.</summary>
    public void Close()
    {
        if (_closed) return;
        OnWindow(w => w.Close());
        RaiseClosed();
    }

    // nothing on a window closed meanwhile: most calls would throw
    private void OnWindow(Action<OverlayWindow> action) => OverlayThread.Run(() =>
    {
        if (!_windowClosed) action(_window);
    });

    private void RaiseClosed()
    {
        if (_closed) return;
        _closed = true;
        Closed?.Invoke();
    }
}
