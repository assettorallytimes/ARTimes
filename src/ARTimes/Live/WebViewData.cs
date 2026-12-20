using System.Runtime.CompilerServices;
using System.Windows;
using ARTimes.Site;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace ARTimes.Live;

/// <summary>
/// The one WebView2 environment of ARTimes (overlays, Discord images), its data in
/// %LocalAppData%\ARTimes\WebView2, beside cloudflared: a cache ARTimes makes again,
/// kept out of the data folder (beside the exe in a portable use). Without it
/// WebView2 writes beside the exe, in Program Files too, as the administrator Live
/// runs as.
/// </summary>
internal static class WebViewData
{
    // how long a start that failed waits for the browser of its environment to exit
    private static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(3);

    private static Task<CoreWebView2Environment>? _environment;
    // done once the browser process of an environment has exited
    private static readonly ConditionalWeakTable<CoreWebView2Environment, TaskCompletionSource> _exited = new();

    /// <summary>Where WebView2 keeps its profile and cache.</summary>
    public static string Folder => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Product.Name, "WebView2");

    /// <summary>Created once, on <see cref="OverlayThread"/>, and kept while its browser
    /// process lives; a failed creation is tried again next time.</summary>
    public static Task<CoreWebView2Environment> EnvironmentAsync()
    {
        if (_environment is { IsFaulted: false, IsCanceled: false } ready) return ready;
        return _environment = CreateAsync();
    }

    private static async Task<CoreWebView2Environment> CreateAsync()
    {
        var environment = await CoreWebView2Environment.CreateAsync(null, Folder);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _exited.Add(environment, exited);
        // its browser process gone (a crash, an update of the runtime, every WebView2
        // closed): a WebView2 started on it then fails with E_UNEXPECTED, so the next
        // one gets a new environment
        environment.BrowserProcessExited += (_, e) =>
        {
            AppLog.Info("webview", $"WebView2: browser process exited ({e.BrowserProcessExitKind})");
            Forget(environment);
            exited.TrySetResult();
        };
        return environment;
    }

    /// <summary>
    /// Starts <paramref name="web"/> on the environment. A failure drops the environment,
    /// and the start is tried once more on a new one, once the browser of the one left has
    /// exited: it may have been on its way out, every other WebView2 closed just before. A
    /// second failure is logged and comes back to the caller, as does the first without a
    /// runtime to start, or once the window of <paramref name="web"/> has closed.
    /// </summary>
    public static async Task StartAsync(WebView2 web, string what)
    {
        for (bool again = false; ; again = true)
        {
            CoreWebView2Environment? environment = null;
            try
            {
                environment = await EnvironmentAsync();
                await web.EnsureCoreWebView2Async(environment);
                return;
            }
            catch (Exception ex)
            {
                Forget(environment);
                if (PresentationSource.FromVisual(web) is null)
                {
                    AppLog.Info("webview", $"WebView2 not started for {what}: its window closed meanwhile");
                    throw;
                }
                // no environment: no runtime to start, a second try would find none either
                if (again || environment is null)
                {
                    AppLog.Error("webview", $"WebView2 did not start for {what} (0x{ex.HResult:X8})", ex);
                    throw;
                }
                AppLog.Warn("webview", $"WebView2 did not start for {what} (0x{ex.HResult:X8}): tried once more on a new environment", ex);
                if (_exited.TryGetValue(environment, out var exited)) await Task.WhenAny(exited.Task, Task.Delay(ExitWait));
            }
        }
    }

    /// <summary>The next WebView2 creates a new environment, unless one replaced it already.</summary>
    private static void Forget(CoreWebView2Environment? environment)
    {
        if (environment is null || _environment is { IsCompletedSuccessfully: true } current && current.Result == environment)
            _environment = null;
    }

    /// <summary>
    /// Locks a WebView2 of ARTimes to the page it shows: it runs in the process Live
    /// elevates, so no developer tools, no context menu (Inspect, Save as), no
    /// navigation away from the page's own origin; a link that asks for a new window
    /// opens in the browser instead, as the player.
    /// </summary>
    public static void Lock(CoreWebView2 web, string page)
    {
        var origin = new Uri(page).GetLeftPart(UriPartial.Authority);
        web.Settings.AreDevToolsEnabled = false;
        web.Settings.AreDefaultContextMenusEnabled = false;
        web.Settings.IsStatusBarEnabled = false;
        web.NavigationStarting += (_, e) =>
        {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var to)
                || !string.Equals(to.GetLeftPart(UriPartial.Authority), origin, StringComparison.OrdinalIgnoreCase))
            {
                e.Cancel = true;
            }
        };
        web.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var link) && (link.Scheme == Uri.UriSchemeHttps || link.Scheme == Uri.UriSchemeHttp))
                Shell.TryOpen(link.AbsoluteUri);
        };
    }
}
