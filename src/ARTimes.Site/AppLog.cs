using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace ARTimes.Site;

public enum LogLevel { Info, Warn, Error }

/// <summary>
/// The journal of ARTimes, ARTimes.log in the data folder: what it did and why, for a
/// player's bug report. One line per event, with its time, level and area; an
/// exception follows on indented lines. Nothing is written before <see cref="Open"/>
/// (the tests). Every line goes through <see cref="Scrub"/>: no account key, webhook,
/// results-server key, public link, SteamID, EOS id or Windows user name, and no
/// public IP address in the capture's lines. The drivers' names may appear. Never throws.
/// </summary>
public static class AppLog
{
    private static volatile LogFile? _file;

    /// <summary>The journal being written, or null before <see cref="Open"/>.</summary>
    public static string? Path => _file?.Path;

    /// <summary>Starts writing to ARTimes.log in <paramref name="folder"/>.</summary>
    public static void Open(string folder) => _file = new LogFile(folder);

    public static void Info(string area, string message) => Write(LogLevel.Info, area, message, null);

    public static void Warn(string area, string message, Exception? ex = null) => Write(LogLevel.Warn, area, message, ex);

    public static void Error(string area, string message, Exception? ex = null) => Write(LogLevel.Error, area, message, ex);

    private static void Write(LogLevel level, string area, string message, Exception? ex)
        => _file?.Write(DateTimeOffset.Now, level, area, message, ex);

    // ── What a line may not hold ──────────────────────────────────────────────

    private static readonly (Regex Pattern, string Replacement)[] Secrets =
    [
        (new(@"acr_[A-Za-z0-9_-]{6,}", RegexOptions.Compiled), "acr_***"),
        (new(@"acrlt1:[^\s""'<>]+", RegexOptions.Compiled), "acrlt1:***"),
        (new(@"https?://(?:[a-z]+\.)?discord(?:app)?\.com/api/webhooks/[^\s""'<>]+",
             RegexOptions.Compiled | RegexOptions.IgnoreCase), "https://discord.com/api/webhooks/***"),
        (new(@"https?://[a-z0-9-]+\.trycloudflare\.com[^\s""'<>]*", RegexOptions.Compiled | RegexOptions.IgnoreCase),
             "https://***.trycloudflare.com"),
        (new(@"\b7656119\d{10}\b", RegexOptions.Compiled), "7656119**********"),
        (new(@"\b[0-9a-fA-F]{32}\b", RegexOptions.Compiled), "********************************"),
        // a user's folder: the name may hold spaces, it ends at the next separator
        (new(@"\b([A-Za-z]:[\\/]Users[\\/])[^\\/""'<>:()\r\n,;]+", RegexOptions.Compiled | RegexOptions.IgnoreCase), "$1***"),
    ];

    private static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static readonly Regex IPv4 = new(@"(?<![\d.])(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})(?![\d.])", RegexOptions.Compiled);

    /// <summary>
    /// <paramref name="text"/> without what the journal may not hold. With
    /// <paramref name="addresses"/>, a public IPv4 address keeps its last number only
    /// (a game server may be a player's home); private ones stay, they tell the network card.
    /// </summary>
    public static string Scrub(string text, bool addresses = false)
    {
        // this Windows account's own folder, exactly; any other user's folder by its shape below
        if (Profile.Length > 3) text = text.Replace(Profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        foreach (var (pattern, replacement) in Secrets) text = pattern.Replace(text, replacement);
        return addresses ? IPv4.Replace(text, m => IsPrivate(m.Value) ? m.Value : "x.x.x." + m.Groups[4].Value) : text;
    }

    private static bool IsPrivate(string address)
    {
        if (!IPAddress.TryParse(address, out var ip)) return true;   // not an address: a version, left as it is
        byte[] b = ip.GetAddressBytes();
        return b[0] is 10 or 127 or 0
               || (b[0] == 172 && b[1] is >= 16 and <= 31)
               || (b[0] == 192 && b[1] == 168)
               || (b[0] == 169 && b[1] == 254)
               || b[0] >= 224;
    }

    /// <summary>One entry as written: <c>2026-12-11 20:15:03.123 +01:00 INFO  site     text</c>,
    /// then the exception's lines, indented.</summary>
    public static string Format(DateTimeOffset at, LogLevel level, string area, string message, Exception? ex)
    {
        var entry = new StringBuilder()
            .Append(at.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture))
            .Append(' ').Append(level switch { LogLevel.Warn => "WARN ", LogLevel.Error => "ERROR", _ => "INFO " })
            .Append(' ').Append(area.PadRight(8))
            .Append(' ');
        string text = message.ReplaceLineEndings("\n").TrimEnd();
        if (ex is not null) text += "\n" + ex.ToString().ReplaceLineEndings("\n");
        string[] lines = Scrub(text, addresses: area == "live").Split('\n');
        entry.Append(lines[0]);
        foreach (string line in lines.Skip(1)) entry.Append(Environment.NewLine).Append("    ").Append(line);
        return entry.Append(Environment.NewLine).ToString();
    }
}

/// <summary>
/// A journal file that turns: past <see cref="MaxSize"/>, ARTimes.log becomes
/// ARTimes.1.log, the older ones move up one, and the oldest past
/// <see cref="OldFiles"/> goes. Each entry opens, appends and closes the file: an
/// entry is on disk as soon as it is written, a crash loses none, and the player
/// may open the file while ARTimes runs.
/// </summary>
public sealed class LogFile
{
    public const long DefaultMaxSize = 1024 * 1024;
    public const int DefaultOldFiles = 4;

    private readonly Lock _gate = new();
    private long _size = -1;   // unknown until the first write
    private long _turnAt;      // past MaxSize after a turn that failed: the next try waits for this size

    public LogFile(string folder, long maxSize = DefaultMaxSize, int oldFiles = DefaultOldFiles, string name = "ARTimes")
    {
        Folder = folder;
        Name = name;
        MaxSize = maxSize;
        OldFiles = oldFiles;
        Path = System.IO.Path.Combine(folder, name + ".log");
    }

    public string Folder { get; }
    public string Name { get; }
    public string Path { get; }
    public long MaxSize { get; }
    public int OldFiles { get; }

    /// <summary>The n-th older journal: ARTimes.1.log is the one before ARTimes.log.</summary>
    public string OldPath(int n) => System.IO.Path.Combine(Folder, $"{Name}.{n}.log");

    public void Write(DateTimeOffset at, LogLevel level, string area, string message, Exception? ex = null)
    {
        string entry;
        try { entry = AppLog.Format(at, level, area, message, ex); }
        catch (Exception) { return; }   // a message that cannot be told: never the caller's failure
        byte[] bytes = Encoding.UTF8.GetBytes(entry);
        lock (_gate)
        {
            try
            {
                if (_size < 0) _size = File.Exists(Path) ? new FileInfo(Path).Length : 0;
                if (_size > 0 && _size + bytes.Length > Math.Max(MaxSize, _turnAt))
                {
                    try
                    {
                        Turn();
                        _turnAt = 0;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        // an old journal held open elsewhere: the entry goes on in this one, and the
                        // next try waits for another MaxSize, as each try may drop the oldest
                        _turnAt = _size + MaxSize;
                    }
                }
                using (var stream = new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    stream.Write(bytes);
                _size += bytes.Length;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _size = -1;   // read again next time: another ARTimes may have turned it
            }
        }
    }

    // Caller holds _gate.
    private void Turn()
    {
        if (OldFiles <= 0)
        {
            File.Delete(Path);
        }
        else
        {
            File.Delete(OldPath(OldFiles));
            for (int n = OldFiles - 1; n >= 1; n--)
                if (File.Exists(OldPath(n))) File.Move(OldPath(n), OldPath(n + 1));
            File.Move(Path, OldPath(1));
        }
        _size = 0;
    }
}
