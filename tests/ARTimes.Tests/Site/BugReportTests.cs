using System.IO.Compression;
using ACRSaveManager.Services;
using ARTimes.Site;

namespace ARTimes.Tests.Site;

public sealed class BugReportTests : SiteTest
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 21, 0, 0, TimeSpan.Zero);

    private static string Put(string path, string text, TimeSpan age = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, Now.UtcDateTime - age);
        return path;
    }

    private static Dictionary<string, string> Read(string zip)
    {
        using var archive = ZipFile.OpenRead(zip);
        return archive.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var reader = new StreamReader(e.Open());
            return reader.ReadToEnd();
        });
    }

    [Fact]
    public void The_journal_goes_alone_and_the_summary_tells_what_else_there_is()
    {
        using var folder = new TempFolder();
        Put(folder.File("ARTimes.log"), "today");
        Put(folder.File("ARTimes.1.log"), "before");
        Put(folder.File("account.dat"), "the key");
        Put(folder.File("launch.dat"), "the record");
        Put(folder.File("Live.json"), "a webhook");
        Put(folder.File("sessions/session_20261222_200000.pcap"), "packets");
        var known = BugReport.Sessions(folder.File("sessions"));

        var made = BugReport.Create(folder.File("report.zip"), folder.Path, $"about {Key} at 81.2.69.160", [], known, Now);

        var files = Read(folder.File("report.zip"));
        Assert.Equal(["ARTimes.1.log", "ARTimes.log", "report.txt"], files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("today", files["ARTimes.log"]);
        Assert.Contains("[ ] Session", files["report.txt"]);
        Assert.Contains("session_20261222_200000.pcap", files["report.txt"]);
        // the summary goes through the same filter as the journal
        Assert.DoesNotContain(Key, files["report.txt"]);
        Assert.DoesNotContain("81.2.69.160", files["report.txt"]);
        Assert.Empty(made.Missing);
        Assert.Equal(new FileInfo(folder.File("report.zip")).Length, made.Size);
        Assert.False(File.Exists(folder.File("report.zip.tmp")));
    }

    [Fact]
    public void The_sessions_and_saves_picked_go_with_it()
    {
        using var folder = new TempFolder();
        string save = Put(folder.File("game/PlayerDataSaveSlot.sav"), "now", TimeSpan.FromDays(9));
        Put(Path.Combine(BackupStore.FolderFor(save), "PlayerDataSaveSlot_20261222_190000.bak"), "before", TimeSpan.FromHours(2));
        Put(Path.Combine(BackupStore.FolderFor(save), "PlayerDataSaveSlot_20261201_190000.bak"), "old", TimeSpan.FromDays(21));
        Put(Path.Combine(WrittenSaves.FolderIn(folder.Path), "PlayerDataSaveSlot_20261222_190001.sav"), "written", TimeSpan.FromHours(2));
        Put(folder.File("sessions/session_20261222_200000.pcap"), "packets", TimeSpan.FromHours(1));
        Put(folder.File("sessions/session_20261222_200000.json"), """{"Settings":{"GroupNames":{"1":"Alsace by Night"}}}""", TimeSpan.FromHours(1));
        Put(folder.File("sessions/session_20261220_200000.pcap"), "older", TimeSpan.FromHours(49));

        var known = BugReport.Sessions(folder.File("sessions")).Concat(BugReport.Saves(save, folder.Path)).ToList();
        Assert.Equal("Alsace by Night", known[0].Rallies);
        Assert.Equal([ReportKind.Session, ReportKind.Session, ReportKind.Save], known.Take(3).Select(i => i.Kind));
        // the save as it is always, the rest when it is of the last day
        var recent = known.Where(i => i.IsRecent(Now.UtcDateTime)).ToList();
        Assert.True(BugReport.Estimate(folder.Path, recent) >= 0);

        BugReport.Create(folder.File("report.zip"), folder.Path, "about", recent, known, Now);

        var files = Read(folder.File("report.zip"));
        Assert.Equal(
            [
                "report.txt", "saves/PlayerDataSaveSlot.sav", "saves/backups/PlayerDataSaveSlot_20261222_190000.bak",
                "saves/written/PlayerDataSaveSlot_20261222_190001.sav",
                "sessions/session_20261222_200000.json", "sessions/session_20261222_200000.pcap",
            ], files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("before", files["saves/backups/PlayerDataSaveSlot_20261222_190000.bak"]);
        Assert.Contains("[x] Session", files["report.txt"]);
        Assert.Contains("[ ] Backup", files["report.txt"]);
    }

    [Fact]
    public void The_session_being_recorded_is_read_and_one_gone_is_named()
    {
        using var folder = new TempFolder();
        string open = Put(folder.File("sessions/session_20261222_200000.pcap"), "");
        string gone = Put(folder.File("sessions/session_20261222_190000.pcap"), "x");
        using var writer = new FileStream(open, FileMode.Open, FileAccess.Write, FileShare.Read);
        writer.Write("packets"u8);
        writer.Flush();
        var items = BugReport.Sessions(folder.File("sessions"));
        File.Delete(gone);

        var made = BugReport.Create(folder.File("report.zip"), folder.Path, "about", items, items, Now);

        Assert.Contains("session_20261222_190000.pcap", Assert.Single(made.Missing));
        var files = Read(folder.File("report.zip"));
        Assert.Equal("packets", files["sessions/session_20261222_200000.pcap"]);
        Assert.Contains("Could not be read: sessions/session_20261222_190000.pcap", files["report.txt"]);
    }

    [Fact]
    public void The_summary_tells_the_rallys_state_and_only_the_settings_named()
    {
        var record = LaunchRecord.New(Samples.Rally("r_SWEDEN"), RunRole.Host, SaveMode.Written, Now);
        record.SentStages = [0, 1];
        record.StagesSent = 2;
        record.Pending = [new PendingSend { Body = "{\"steamId\":\"secret\"}" }];

        string about = BugReport.About(new StoredLaunch(record, false));

        Assert.Contains("r_SWEDEN", about);
        Assert.Contains("SS1, SS2", about);
        Assert.Contains("1 results", about);
        Assert.DoesNotContain("secret", about);
        Assert.Contains("none", BugReport.About(new StoredLaunch(null, false)));

        using var folder = new TempFolder();
        Put(folder.File("Live.json"), """{"SessionsKept":5,"DiscordWebhookProtected":"hidden"}""");
        Assert.Equal("Live.json: SessionsKept 5, Port not set", BugReport.Settings(folder.File("Live.json"), "SessionsKept", "Port"));
        Assert.Equal("Rallies.json: none", BugReport.Settings(folder.File("Rallies.json"), "BackupsKept"));
        Put(folder.File("Bad.json"), "{");
        Assert.Contains("does not read", BugReport.Settings(folder.File("Bad.json"), "X"));
    }

    [Fact]
    public void The_last_saves_written_are_kept()
    {
        using var folder = new TempFolder();
        string copies = WrittenSaves.FolderIn(folder.Path);
        Put(Path.Combine(copies, "CarSetupSaveSlot_20200101_000000.sav"), "another save");
        for (int i = 0; i <= WrittenSaves.Kept; i++)
            WrittenSaves.Keep(folder.Path, "PlayerDataSaveSlot.sav", [(byte)i], new DateTime(2026, 12, 22, 20, i, 0));

        var kept = WrittenSaves.List(copies, "PlayerDataSaveSlot.sav");
        Assert.Equal(WrittenSaves.Kept, kept.Count);
        Assert.Equal([WrittenSaves.Kept], File.ReadAllBytes(kept[0]));
        Assert.Equal([1], File.ReadAllBytes(kept[^1]));
        Assert.True(File.Exists(Path.Combine(copies, "CarSetupSaveSlot_20200101_000000.sav")));
    }

    [Theory]
    [InlineData(2, 5)]     // the setting
    [InlineData(8, 8)]     // more than it in the last days: all of them
    [InlineData(30, KeptSessions.MostRecent)]
    public void The_sessions_of_the_last_days_stay(int recent, int kept)
    {
        using var folder = new TempFolder();
        for (int i = 0; i < recent; i++) Put(folder.File($"session_20261222_{i:000000}.pcap"), "", TimeSpan.FromHours(1));
        for (int i = 0; i < 6; i++) Put(folder.File($"session_20261201_{i:000000}.pcap"), "", TimeSpan.FromDays(21));
        Put(folder.File("my evening.pcap"), "");

        Assert.Equal(kept, KeptSessions.Count(folder.Path, 5, Now.UtcDateTime));
        Assert.Equal(0, KeptSessions.Count(folder.Path, 0, Now.UtcDateTime));
    }
}
