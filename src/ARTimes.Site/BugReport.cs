using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ACRLiveTiming.Session;
using ACRSaveManager.Services;

namespace ARTimes.Site;

/// <summary>What a report may hold besides the journal.</summary>
public enum ReportKind
{
    /// <summary>A session of Live: its packets and its settings.</summary>
    Session,
    /// <summary>The game's save as it is now.</summary>
    Save,
    /// <summary>A backup, the save before a write.</summary>
    Backup,
    /// <summary>The save as ARTimes wrote it.</summary>
    Written,
}

/// <summary>One thing the player adds to a report or leaves out. <paramref name="Rallies"/>:
/// the names given to a session's rallies, if any.</summary>
public sealed record ReportItem(ReportKind Kind, string Name, IReadOnlyList<string> Files, DateTime WrittenUtc, long Size,
                                string Rallies = "")
{
    /// <summary>In a report unless the player says otherwise: the save, and what is less than a day old.</summary>
    public bool IsRecent(DateTime utcNow) => Kind == ReportKind.Save || utcNow - WrittenUtc < BugReport.Recent;
}

/// <summary>A report made: its size, and the files that could not be read.</summary>
public sealed record ReportMade(long Size, IReadOnlyList<string> Missing);

/// <summary>
/// The report a player makes for the one who helps: a zip of the journal and a summary
/// (<c>report.txt</c>) and, when asked for, sessions of Live and saves. It is only
/// written on this PC: the player sends it. Never in it: the account key, the settings
/// files (a webhook, the servers' keys) and the launch record, whose state is told in
/// the summary.
/// </summary>
public static class BugReport
{
    /// <summary>How old what a report takes by default may be.</summary>
    public static readonly TimeSpan Recent = TimeSpan.FromHours(24);

    public const string SummaryName = "report.txt";

    /// <summary>The sessions of <paramref name="folder"/>, newest first.</summary>
    public static IReadOnlyList<ReportItem> Sessions(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        return [.. Directory.EnumerateFiles(folder, "*.pcap").Select(pcap =>
            {
                string settings = SessionJournal.SettingsPath(pcap);
                return Item(ReportKind.Session, [pcap, settings], RalliesOf(settings));
            })
            .OfType<ReportItem>().OrderByDescending(item => item.WrittenUtc)];
    }

    /// <summary>The save, then the ones ARTimes wrote and the backups, newest first.</summary>
    public static IReadOnlyList<ReportItem> Saves(string savePath, string dataFolder)
    {
        var older = BackupStore.List(BackupStore.FolderFor(savePath), savePath).Select(f => Item(ReportKind.Backup, [f]))
            .Concat(WrittenSaves.List(WrittenSaves.FolderIn(dataFolder), savePath).Select(f => Item(ReportKind.Written, [f])))
            .OfType<ReportItem>().OrderByDescending(item => item.WrittenUtc);
        return [.. new[] { Item(ReportKind.Save, [savePath]) }.OfType<ReportItem>(), .. older];
    }

    /// <summary>About how much the zip takes, as measured on real files.</summary>
    public static long Estimate(string dataFolder, IEnumerable<ReportItem> items)
        => (long)(Logs(dataFolder).Sum(f => new FileInfo(f).Length) * 0.15
                  + items.Sum(item => item.Size * (item.Kind == ReportKind.Session ? 0.35 : 0.27)));

    /// <summary>
    /// Writes the zip, beside its place then in one rename. A file that does not read is
    /// left out and named in the summary. <paramref name="about"/> starts the summary,
    /// <paramref name="known"/> is all the player could have added: the list tells the
    /// one who helps what to ask for.
    /// </summary>
    /// <exception cref="IOException">The zip could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException"/>
    public static ReportMade Create(string zipPath, string dataFolder, string about,
                                    IReadOnlyCollection<ReportItem> items, IReadOnlyCollection<ReportItem> known, DateTimeOffset now)
    {
        string temp = zipPath + ".tmp";
        var missing = new List<string>();
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                foreach (string log in Logs(dataFolder)) Add(zip, log, Path.GetFileName(log), missing);
                foreach (var item in items)
                    foreach (string file in item.Files) Add(zip, file, FolderOf(item.Kind) + Path.GetFileName(file), missing);

                using var summary = new StreamWriter(zip.CreateEntry(SummaryName).Open(), new UTF8Encoding(false));
                summary.Write(AppLog.Scrub(Summary(about, items, known, missing, now), addresses: true));
            }
            File.Move(temp, zipPath, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
        return new ReportMade(new FileInfo(zipPath).Length, missing);
    }

    /// <summary>The rally launched, for the summary: its state, not its results.</summary>
    public static string About(StoredLaunch launch)
    {
        if (launch.Unreadable) return "Rally launched: a record that does not read";
        if (launch.Record is not { } record) return "Rally launched: none";
        static string Time(DateTimeOffset? at) => at?.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture) ?? "never";
        return string.Join("\n",
            $"Rally launched: {record.RallyId} \"{record.Name}\"{(record.Ranked ? ", Ranked" : "")}, as {record.Role}, {record.State}",
            $"  run {record.RunId}, launched {Time(record.LaunchedAt)}, lobby heard {Time(record.LobbyAt)}",
            $"  save {record.Save?.ToString() ?? "not written"}, calendar {(record.Adopted is null ? "the launched one" : "another one, adopted")}",
            $"  stages sent: {record.StagesSent} ({string.Join(", ", record.SentStages.Select(s => $"SS{s + 1}"))})",
            $"  waiting to be sent: {record.Pending.Count(p => p.IsResults)} results, {record.Pending.Count(p => !p.IsResults)} states");
    }

    /// <summary>The settings <paramref name="names"/> of a settings file, and no other: it
    /// may hold a webhook or a server's key.</summary>
    public static string Settings(string path, params string[] names)
    {
        string file = Path.GetFileName(path);
        try
        {
            if (!File.Exists(path)) return $"{file}: none";
            var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            return $"{file}: " + string.Join(", ", names.Select(n => $"{n} {root?[n]?.ToJsonString() ?? "not set"}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return $"{file}: does not read ({ex.GetType().Name})";
        }
    }

    // ── In the zip ────────────────────────────────────────────────────────────

    private static IReadOnlyList<string> Logs(string dataFolder)
        => [.. Enumerable.Range(0, LogFile.DefaultOldFiles + 1)
            .Select(n => Path.Combine(dataFolder, n == 0 ? "ARTimes.log" : $"ARTimes.{n}.log")).Where(File.Exists)];

    private static string FolderOf(ReportKind kind) => kind switch
    {
        ReportKind.Session => "sessions/",
        ReportKind.Backup => "saves/backups/",
        ReportKind.Written => "saves/written/",
        _ => "saves/",
    };

    // The journal and the session being recorded are open elsewhere: read beside their writer.
    private static void Add(ZipArchive zip, string file, string name, List<string> missing)
    {
        FileStream source;
        try { source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            missing.Add($"{name} ({ex.GetType().Name})");
            return;
        }
        using (source)
        {
            var entry = zip.CreateEntry(name);
            var written = File.GetLastWriteTime(file);
            if (written.Year is >= 1980 and <= 2107) entry.LastWriteTime = written;
            using var target = entry.Open();
            source.CopyTo(target);
        }
    }

    private static string Summary(string about, IReadOnlyCollection<ReportItem> items, IReadOnlyCollection<ReportItem> known,
                                  List<string> missing, DateTimeOffset now)
    {
        var text = new StringBuilder()
            .Append("Report of ").AppendLine(now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture))
            .AppendLine().AppendLine(about.ReplaceLineEndings()).AppendLine()
            .AppendLine("On this PC ([x]: in this report):");
        foreach (var item in known)
        {
            text.Append(items.Contains(item) ? "[x] " : "[ ] ").Append(item.Kind.ToString().PadRight(8))
                .Append(item.WrittenUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append("  ")
                .Append(item.Name).Append(CultureInfo.InvariantCulture, $" ({item.Size / 1024.0 / 1024.0:0.0} MB)");
            if (item.Rallies.Length > 0) text.Append(" ").Append(item.Rallies);
            text.AppendLine();
        }
        if (known.Count == 0) text.AppendLine("nothing");
        if (missing.Count > 0) text.AppendLine().AppendLine("Could not be read: " + string.Join(", ", missing));
        return text.ToString();
    }

    // ── What is on disk ───────────────────────────────────────────────────────

    // Null when the first file is gone; one beside it that is missing is left out.
    private static ReportItem? Item(ReportKind kind, string[] files, string rallies = "")
    {
        var found = files.Select(f => new FileInfo(f)).Where(f => f.Exists).ToList();
        if (found.Count == 0 || found[0].FullName != Path.GetFullPath(files[0])) return null;
        return new ReportItem(kind, found[0].Name, [.. found.Select(f => f.FullName)],
                              found[0].LastWriteTimeUtc, found.Sum(f => f.Length), rallies);
    }

    private static string RalliesOf(string settingsPath)
    {
        try
        {
            if (!File.Exists(settingsPath)) return "";
            var names = JsonSerializer.Deserialize<SessionFile>(File.ReadAllText(settingsPath))?.Settings?.GroupNames?.Values;
            return names is null ? "" : string.Join(", ", names.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return "";
        }
    }
}
