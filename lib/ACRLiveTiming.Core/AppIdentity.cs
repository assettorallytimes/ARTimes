namespace ACRLiveTiming;

/// <summary>
/// Who the application hosting this library is: every name, link and image of its own
/// that the page, the Discord messages, the requests and the files carry.
/// </summary>
public sealed record AppIdentity
{
    /// <summary>Name shown on the page and in the Discord messages.</summary>
    public required string Name { get; init; }
    /// <summary>Product name in the User-Agent of every request, and of the files and
    /// folders the library keeps. It goes as it is into a header, a file name and the
    /// page's script: letters, digits, '.', '_' and '-' only.</summary>
    public required string Product
    {
        get;
        init => field = value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')
            ? value
            : throw new ArgumentException($"Product must be letters, digits, '.', '_' or '-' only: \"{value}\".");
    }
    /// <summary>Product version, see <see cref="AppInfo.VersionOf"/>.</summary>
    public required string Version { get; init; }
    /// <summary>The application's public repository. Empty: no link to it anywhere.</summary>
    public string RepositoryUrl { get; init; } = "";
    /// <summary>The page header's link to the repository; null for none.</summary>
    public PageLink? HeaderLink { get; init; }
    /// <summary>Text of the page footer's link to the repository; null for no link.</summary>
    public string? FooterLinkText { get; init; }
    /// <summary>The page's icon, a PNG: favicon and header logo. Null for neither.</summary>
    public byte[]? PageIcon { get; init; }
    /// <summary>The avatar of the Discord messages, which Discord fetches by URL only
    /// (an attachment cannot be one); null leaves the webhook's own.</summary>
    public string? AvatarUrl { get; init; }
    /// <summary>The logo attached to the Discord messages, a PNG read at the first one;
    /// without it, they have no logo.</summary>
    public Func<byte[]?>? Logo { get; init; }
    /// <summary>The folder of the application's files (results, pairings); null for
    /// the rule of <see cref="AppInfo.DataFolder"/>.</summary>
    public string? DataFolder { get; init; }
}

/// <summary>A link of the page's header: its text, its tooltip, and the SVG element
/// drawn before the text (inserted as is).</summary>
public sealed record PageLink(string Text, string Tooltip = "", string IconSvg = "");
