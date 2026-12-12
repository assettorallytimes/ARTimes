using Microsoft.Web.WebView2.Core;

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
    private static Task<CoreWebView2Environment>? _environment;

    /// <summary>Where WebView2 keeps its profile and cache.</summary>
    public static string Folder => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Product.Name, "WebView2");

    /// <summary>Created once, on <see cref="OverlayThread"/>; a failed creation is tried again next time.</summary>
    public static Task<CoreWebView2Environment> EnvironmentAsync()
    {
        if (_environment is { IsFaulted: false, IsCanceled: false } ready) return ready;
        return _environment = CoreWebView2Environment.CreateAsync(null, Folder);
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
