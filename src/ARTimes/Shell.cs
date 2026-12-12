using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ARTimes;

/// <summary>
/// Opens a web page or a folder as the player would. Run as administrator (Live),
/// ARTimes asks the desktop's shell to open it (<see cref="DesktopShell"/>), or else
/// hands it to explorer.exe, which passes it to the shell already open: the browser
/// then runs without the rights, as the player's own.
/// </summary>
internal static class Shell
{
    /// <summary>The longest address handed to explorer.exe as it is: it reads its
    /// argument as a path, and shows a folder instead of a longer one.</summary>
    private const int ExplorerLimit = 259;

    /// <summary>How long the redirect waits for the browser.</summary>
    private static readonly TimeSpan RedirectServed = TimeSpan.FromMinutes(2);

    /// <summary>How long one connection may take to send its request.</summary>
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(3);

    /// <exception cref="System.ComponentModel.Win32Exception">Nothing could open it.</exception>
    /// <exception cref="InvalidOperationException"/>
    public static void Open(string target)
    {
        if (Elevation.IsAdministrator)
        {
            if (DesktopShell.TryOpen(target)) return;
            // No desktop shell to ask, so explorer opens it. Explorer drops a fragment and takes no
            // address longer than a path, as a rally to create on the site with its program in the
            // link. Such an address goes through a short one on this PC instead: the default
            // browser opens it and is sent on to the real address. A page in a file would open
            // in the program of .html files, not in the browser.
            bool asIs = target.Length <= ExplorerLimit && !target.Contains('#');
            Explorer(asIs || !IsWebAddress(target) ? target : ServeRedirect(target));
            return;
        }
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
    }

    /// <summary>As <see cref="Open"/>, false when it could not.</summary>
    public static bool TryOpen(string target)
    {
        try
        {
            Open(target);
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private static void Explorer(string target)
    {
        // by its full path: the exe's own folder is not searched for it
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        var start = new ProcessStartInfo(explorer) { UseShellExecute = false };
        start.ArgumentList.Add(target);
        Process.Start(start)?.Dispose();
    }

    private static bool IsWebAddress(string target) =>
        Uri.TryCreate(target, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    /// <summary>
    /// A short address on this PC (loopback only, a random path) whose page sends the
    /// browser to <paramref name="address"/>, fragment included. Served once, or for
    /// <see cref="RedirectServed"/> at most.
    /// </summary>
    /// <exception cref="InvalidOperationException">No port could be opened.</exception>
    private static string ServeRedirect(string address)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            listener.Start();
        }
        catch (SocketException ex)
        {
            throw new InvalidOperationException(ex.Message, ex);
        }
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string path = "/" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        byte[] page = Encoding.UTF8.GetBytes(RedirectHtml(address));
        _ = Task.Run(() => ServeAsync(listener, path, page));
        return $"http://127.0.0.1:{port}{path}";
    }

    private static async Task ServeAsync(TcpListener listener, string path, byte[] page)
    {
        using var stop = new CancellationTokenSource(RedirectServed);
        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(stop.Token);
                if (await AnswerAsync(client, path, page, stop.Token)) return;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or IOException or ObjectDisposedException) { }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>The page for its path, 404 for anything else (a favicon). True once the page went.</summary>
    private static async Task<bool> AnswerAsync(TcpClient client, string path, byte[] page, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(RequestTimeout);
        var stream = client.GetStream();
        byte[] buffer = new byte[8192];
        int read = 0;
        try
        {
            // the request line and headers, up to the blank line
            while (read < buffer.Length)
            {
                int n = await stream.ReadAsync(buffer.AsMemory(read), timeout.Token);
                if (n == 0) break;
                read += n;
                if (buffer.AsSpan(0, read).IndexOf("\r\n\r\n"u8) >= 0) break;
            }
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            return false;   // a connection opened ahead, with nothing sent: the next one
        }
        string[] line = Encoding.ASCII.GetString(buffer, 0, read).Split("\r\n", 2)[0].Split(' ');
        bool ours = line.Length >= 2 && line[0] == "GET" && line[1] == path;
        byte[] body = ours ? page : "Not found"u8.ToArray();
        string head = $"HTTP/1.1 {(ours ? "200 OK" : "404 Not Found")}\r\n"
                    + "Content-Type: text/html; charset=utf-8\r\n"
                    + $"Content-Length: {body.Length}\r\n"
                    + "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), timeout.Token);
        await stream.WriteAsync(body, timeout.Token);
        return ours;
    }

    /// <summary>The redirect page: the script first, the meta refresh without it, the link last.</summary>
    internal static string RedirectHtml(string address)
    {
        string attribute = WebUtility.HtmlEncode(address);
        // JsonSerializer escapes < > & ' as \u…: the string never closes the script
        string script = JsonSerializer.Serialize(address);
        string host = WebUtility.HtmlEncode(new Uri(address).Host);
        return "<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"referrer\" content=\"no-referrer\">"
             + $"<meta http-equiv=\"refresh\" content=\"0;url={attribute}\">"
             + "<title>ARTimes</title>"
             + $"<script>location.replace({script});</script>"
             + $"</head><body><a href=\"{attribute}\">{host}</a></body></html>";
    }
}
