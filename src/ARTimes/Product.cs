using System.IO;
using ACRLiveTiming;

namespace ARTimes;

/// <summary>Who ARTimes is, and what it hands to the two libraries at startup.</summary>
internal static class Product
{
    public const string Name = "ARTimes";

    /// <summary>The site ARTimes is the companion of, as its pages name it.</summary>
    public const string SiteName = "Assetto Rally Times";

    /// <summary>"1.2.3" for a release, "1.2.3-dev+abc1234" for any other build.</summary>
    public static readonly string Version = AppInfo.VersionOf(typeof(Product).Assembly);

    /// <summary>Identity of the live timing library: its page, its Discord messages, the
    /// User-Agent of its requests and the files it keeps carry the ARTimes name, and
    /// its files (results, pairings) go to ARTimes' data folder.</summary>
    public static AppIdentity LiveTimingIdentity()
    {
        var assembly = typeof(Product).Assembly;
        using var stream = assembly.GetManifestResourceStream("ARTimes.png")
            ?? throw new InvalidOperationException("The embedded logo is missing.");
        using var image = new MemoryStream();
        stream.CopyTo(image);
        byte[] logo = image.ToArray();

        string configuredUrl = AppInfo.MetadataOf(assembly, "DiscordAvatarUrl");
        string? avatarUrl = Uri.TryCreate(configuredUrl, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 ? uri.AbsoluteUri : null;

        return new AppIdentity
        {
            Name = Name,
            Product = Name,
            Version = Version,
            DataFolder = ARTimes.DataFolder.Path,
            PageIcon = logo,
            AvatarUrl = avatarUrl,
            Logo = avatarUrl is null ? () => logo : null,
        };
    }

    /// <summary>The community catalog embedded in the application (assets/catalog.json).</summary>
    public static Stream OpenCatalog()
        => typeof(Product).Assembly.GetManifestResourceStream("catalog.json")
           ?? throw new InvalidOperationException("The embedded catalog is missing.");
}
