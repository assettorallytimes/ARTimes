using System.IO;
using System.Text.RegularExpressions;

namespace ARTimes.Site;

/// <summary>
/// How many of Live's sessions stay on disk: as many as the setting says, and all those of
/// the last days, for a problem is often told a day or two later, and one evening
/// can make more sessions than the setting keeps (each new board starts one).
/// </summary>
public static partial class KeptSessions
{
    /// <summary>How long a session stays whatever the setting.</summary>
    public static readonly TimeSpan Recent = TimeSpan.FromDays(3);

    /// <summary>The most the recent ones raise the count to: a session is tens of MB.</summary>
    public const int MostRecent = 10;

    // the names Live gives; a session the player renamed is never deleted, nor counted
    [GeneratedRegex(@"^session_\d{8}_\d{6}(_\d+)?\.pcap$", RegexOptions.IgnoreCase)]
    private static partial Regex AutoName { get; }

    /// <summary>The number to keep in <paramref name="folder"/>; below 1, all.</summary>
    public static int Count(string folder, int setting, DateTime utcNow)
    {
        if (setting < 1) return setting;
        try
        {
            int recent = new DirectoryInfo(folder).EnumerateFiles("*.pcap")
                .Count(f => AutoName.IsMatch(f.Name) && utcNow - f.LastWriteTimeUtc < Recent);
            return Math.Max(setting, Math.Min(recent, MostRecent));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return setting;
        }
    }
}
