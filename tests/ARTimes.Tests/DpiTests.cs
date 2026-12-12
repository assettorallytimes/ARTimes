namespace ARTimes.Tests;

/// <summary>
/// The overlays stay whole only while the process, and the thread of every WebView2, are
/// DPI-unaware. It only shows on Windows, under a fullscreen game: what keeps it so is
/// checked in the sources.
/// </summary>
public class DpiTests
{
    private static string[] FilesWith(string code)
        => [.. Sources.Files("*.cs").Where(f => File.ReadAllText(f).Contains(code, StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal)];

    [Fact]
    public void TheProcessIsDpiUnaware()
    {
        string manifest = File.ReadAllText(Path.Combine(Sources.App, "app.manifest"));
        Assert.Contains(">false</dpiAware>", manifest, StringComparison.Ordinal);
        Assert.Contains(">unaware</dpiAwareness>", manifest, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryWebViewIsOnTheOverlaysThread()
    {
        // the window is made by Overlay alone, the environment is asked for by the two that host a WebView2
        Assert.Equal(["Overlay.cs"], FilesWith("new OverlayWindow("));
        Assert.Equal(["DiscordPngRenderer.cs"], FilesWith("new WebView2("));
        Assert.Equal(["DiscordPngRenderer.cs", "OverlayWindow.xaml.cs"], FilesWith("WebViewData.EnvironmentAsync()"));
        Assert.Equal(2, File.ReadAllText(Path.Combine(Sources.App, "Live", "DiscordPngRenderer.cs"))
            .Split("OverlayThread.RunAsync(() => RenderAsync(").Length - 1);
    }

    [Fact]
    public void OnlyTheUiThreadIsMadeSharp()
        => Assert.Equal(["App.xaml.cs"], FilesWith("DpiAwareness.MakeThisThreadSharp()"));

    [Fact]
    public void TheOverlaysNeverWaitForTheUiThread()
    {
        // the UI thread waits for the overlays' one: the other way round, both would stop
        Assert.DoesNotContain("_ui.Invoke", File.ReadAllText(Path.Combine(Sources.App, "Live", "Overlay.cs")), StringComparison.Ordinal);
        Assert.Contains("OverlayThread.Failed += ex => Dispatcher.BeginInvoke(",
            File.ReadAllText(Path.Combine(Sources.App, "App.xaml.cs")), StringComparison.Ordinal);
    }
}
