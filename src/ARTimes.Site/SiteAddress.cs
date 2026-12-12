using System.Reflection;

namespace ARTimes.Site;

/// <summary>
/// The address of assettorallytimes.com, fixed when ARTimes is built (the SiteUrl
/// property of ARTimes.Site.csproj). HTTPS only; plain HTTP is taken for this PC
/// alone (localhost, 127.0.0.1, [::1]), where a fake site runs for tests.
/// </summary>
public static class SiteAddress
{
    /// <summary>The address ARTimes was built with.</summary>
    /// <exception cref="InvalidOperationException">The build was given an address
    /// that is not one (a typo on the command line): better said at startup than
    /// sent somewhere unexpected.</exception>
    public static Uri Configured
    {
        get
        {
            string value = typeof(SiteAddress).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "SiteUrl")?.Value ?? "";
            return TryParse(value, out var site, out string error)
                ? site
                : throw new InvalidOperationException($"This build of ARTimes has no valid site address: {error}");
        }
    }

    /// <summary>
    /// Reads a site address: an absolute https:// address, or http:// on this PC,
    /// with no path, query, fragment nor user. The address comes back as its
    /// origin, without a trailing slash.
    /// </summary>
    public static bool TryParse(string text, out Uri site, out string error)
    {
        site = null!;
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri))
        {
            error = "not an absolute address.";
            return false;
        }
        if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && IsThisPc(uri)))
        {
            error = "HTTPS only (plain HTTP is for localhost alone).";
            return false;
        }
        if (uri.UserInfo.Length > 0 || uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            error = "an address without path, query nor user is expected.";
            return false;
        }
        site = new Uri(uri.GetLeftPart(UriPartial.Authority));
        error = "";
        return true;
    }

    /// <summary>True for an address of this PC: a fake site, never the real one.</summary>
    public static bool IsThisPc(Uri uri)
        => uri.IsLoopback && (uri.Host == "localhost" || uri.Host == "127.0.0.1" || uri.Host == "[::1]");

    /// <summary>An address on the site: <paramref name="path"/> starts with "/".</summary>
    public static Uri On(Uri site, string path) => new(site.GetLeftPart(UriPartial.Authority) + path);

    /// <summary>True when <paramref name="url"/> is a page of <paramref name="site"/>
    /// (same scheme, host and port): what the site may send ARTimes to open.</summary>
    public static bool IsOnSite(Uri site, Uri url)
        => url.IsAbsoluteUri && Uri.Compare(site, url, UriComponents.SchemeAndServer, UriFormat.Unescaped,
               StringComparison.OrdinalIgnoreCase) == 0;

    /// <summary>True when <paramref name="url"/> is on <paramref name="site"/> or on one of
    /// its subdomains (live.assettorallytimes.com), same scheme, no user: where the site
    /// may say it serves the live page. Shown and opened only: nothing is sent there.</summary>
    public static bool IsOnSiteOrBelow(Uri site, Uri url)
        => url.IsAbsoluteUri && url.UserInfo.Length == 0
           && (IsOnSite(site, url)
               || (url.Scheme == site.Scheme && url.IsDefaultPort && site.IsDefaultPort
                   && url.Host.EndsWith("." + site.Host, StringComparison.OrdinalIgnoreCase)));
}
