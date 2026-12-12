using System.Windows.Threading;

namespace ARTimes.Live;

/// <summary>
/// The thread of the streaming overlays and of the Discord images: everything that hosts a
/// WebView2. It keeps the DPI awareness of the process, none (app.manifest), so that their
/// windows read 96 DPI whatever the screen does, while the application's UI thread is
/// aware of it (<see cref="DpiAwareness"/>). One thread cannot do both: Windows gives a
/// thread the awareness of the window whose message it handles, so an overlay opened by a
/// click in the main window would be born with the main window's, and its page clipped
/// when a fullscreen game changes the display.
///
/// <para>Started at the first overlay or image, and kept until ARTimes ends: the WebView2
/// environment belongs to it. It never waits for the UI thread, which waits for it.</para>
/// </summary>
internal static class OverlayThread
{
    private static readonly Lazy<Dispatcher> _dispatcher = new(Start);

    /// <summary>An exception nothing caught on this thread, raised on it.</summary>
    public static event Action<Exception>? Failed;

    /// <summary>Runs <paramref name="action"/> there and waits; what it throws comes back.</summary>
    public static void Run(Action action) => _dispatcher.Value.Invoke(action);

    /// <inheritdoc cref="Run(Action)"/>
    public static T Run<T>(Func<T> function) => _dispatcher.Value.Invoke(function);

    /// <summary>Runs an async method there, its awaits included, without blocking the caller.</summary>
    public static Task<T> RunAsync<T>(Func<Task<T>> function) => _dispatcher.Value.InvokeAsync(function).Task.Unwrap();

    private static Dispatcher Start()
    {
        var started = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.UnhandledException += (_, e) =>
            {
                e.Handled = true;
                Failed?.Invoke(e.Exception);
            };
            started.SetResult(dispatcher);
            Dispatcher.Run();
        })
        {
            Name = "Overlays",
            IsBackground = true,   // never holds ARTimes open
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return started.Task.GetAwaiter().GetResult();
    }
}
