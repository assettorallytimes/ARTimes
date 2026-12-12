using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;

namespace ACRLiveTiming;

/// <summary>
/// Identity of the application hosting this library, which sets it at startup with
/// <see cref="Use"/>, before anything reads it.
/// </summary>
public static partial class AppInfo
{
    private sealed record Host(AppIdentity Identity, Lazy<byte[]?> Logo, Lazy<string> DataFolder);
    private static Host? _host;

    private static Host Current => _host
        ?? throw new InvalidOperationException("AppInfo.Use was not called: the application must identify itself at startup.");

    public static AppIdentity Identity => Current.Identity;
    public static string Name => Identity.Name;
    public static string Product => Identity.Product;
    public static string Version => Identity.Version;
    public static string RepositoryUrl => Identity.RepositoryUrl;

    /// <summary>The name as a file name ("Some Board" → "some-board"): the
    /// page's exports and the logo attached to the Discord messages.</summary>
    public static string Slug
    {
        get
        {
            string slug = NotSlug.Replace(Name.ToLowerInvariant(), "-").Trim('-');
            return slug.Length > 0 ? slug : Product.ToLowerInvariant();
        }
    }

    /// <summary>The logo of the Discord messages, read once; null without one.</summary>
    public static byte[]? Logo => Current.Logo.Value;

    /// <summary>
    /// Where the application keeps its files: the folder its identity names, else beside
    /// the exe, so that a moved application keeps them, else — when that folder cannot
    /// be written by this process — %LocalAppData%\&lt;Product&gt;. Chosen once.
    /// </summary>
    public static string DataFolder => Current.DataFolder.Value;

    public static void Use(AppIdentity identity)
        => _host = new Host(identity, new Lazy<byte[]?>(() => ReadLogo(identity)),
            new Lazy<string>(() => identity.DataFolder ?? ChooseDataFolder(AppContext.BaseDirectory,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), identity.Product))));

    /// <summary>The exe folder when it can be written, else the fallback, created.</summary>
    public static string ChooseDataFolder(string exeFolder, string fallback)
    {
        if (CanWrite(exeFolder)) return exeFolder;
        try { Directory.CreateDirectory(fallback); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return fallback;
    }

    private static bool CanWrite(string folder)
    {
        try
        {
            using (new FileStream(Path.Combine(folder, $".write-test-{Environment.ProcessId}"), FileMode.Create,
                       FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The version of an application, from its assembly. A release is stamped
    /// from its git tag and reads as a clean "1.2.3"; anything else is a prerelease and
    /// also carries the commit, so a tester's report points at exact source.</summary>
    public static string VersionOf(Assembly app)
    {
        // InformationalVersion is "<semver>[+<commit sha>]" — the sha comes from
        // the SDK's SourceLink support, which reads it straight out of the repo.
        string raw = app.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                      ?.InformationalVersion
                  ?? "0.0.0";

        int plus = raw.IndexOf('+');
        string semver = plus < 0 ? raw : raw[..plus];

        // No sha available, or a release (no "-dev" suffix): the number is enough.
        if (plus < 0 || !semver.Contains('-')) return semver;

        string sha = raw[(plus + 1)..];
        return semver + "+" + (sha.Length > 7 ? sha[..7] : sha);
    }

    /// <summary>An AssemblyMetadata item of an application's project, "" when absent.</summary>
    public static string MetadataOf(Assembly app, string key)
    {
        foreach (var item in app.GetCustomAttributes<AssemblyMetadataAttribute>())
            if (item.Key == key) return item.Value ?? "";
        return "";
    }

    private static byte[]? ReadLogo(AppIdentity identity)
    {
        try { return identity.Logo?.Invoke(); }
        catch { return null; } // logo is cosmetic; never block the webhook
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotSlug { get; }
}
