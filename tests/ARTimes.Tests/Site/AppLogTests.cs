using System.Net;
using System.Text;
using ARTimes.Site;

namespace ARTimes.Tests.Site;

public sealed class AppLogTests : SiteTest, IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "artimes-log-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset At = new(2026, 12, 11, 20, 15, 3, 123, TimeSpan.FromHours(1));

    public AppLogTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); }
        catch (IOException) { }
    }

    [Theory]
    [InlineData("key acr_TestKey0123456789abcdefXYZ refused", "key acr_*** refused")]
    [InlineData("server acrlt1:eyJzIjoiaHR0cHM6Ly94In0.sig paired", "server acrlt1:*** paired")]
    [InlineData("posted to https://discord.com/api/webhooks/123456/AbC-dEf_gh", "posted to https://discord.com/api/webhooks/***")]
    [InlineData("posted to https://canary.discordapp.com/api/webhooks/1/x", "posted to https://discord.com/api/webhooks/***")]
    [InlineData("link https://fresh-words-here.trycloudflare.com/overlay?x=1 ready", "link https://***.trycloudflare.com ready")]
    [InlineData("driver 76561198012345678 joined", "driver 7656119********** joined")]
    [InlineData("eos 0002a1b2c3d4e5f60718293a4b5c6d7e here", "eos ******************************** here")]
    [InlineData(@"folder C:\Users\Jean Dupont\AppData\Local\ARTimes", @"folder C:\Users\***\AppData\Local\ARTimes")]
    [InlineData("run 5f0c3b1e-1111-4222-8333-944455556666 stays", "run 5f0c3b1e-1111-4222-8333-944455556666 stays")]
    public void Scrub_takes_out_secrets_and_identities(string text, string scrubbed)
        => Assert.Equal(scrubbed, AppLog.Scrub(text));

    [Fact]
    public void Public_addresses_keep_their_last_number_in_the_capture_only()
    {
        const string text = "New server 81.250.12.34:7777 seen from 192.168.1.20, cloudflared 2025.11.1";
        Assert.Equal(text, AppLog.Scrub(text));
        Assert.Equal("New server x.x.x.34:7777 seen from 192.168.1.20, cloudflared 2025.11.1",
                     AppLog.Scrub(text, addresses: true));
        Assert.Contains("x.x.x.34", AppLog.Format(At, LogLevel.Info, "live", text, null));
        Assert.Contains("81.250.12.34", AppLog.Format(At, LogLevel.Info, "site", text, null));
    }

    [Fact]
    public void An_entry_has_its_time_level_and_area_then_indented_lines()
    {
        var ex = new InvalidOperationException("key acr_TestKey0123456789abcdefXYZ lost");
        string entry = AppLog.Format(At, LogLevel.Error, "rally", "First line\nsecond line", ex);
        string[] lines = entry.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal("2026-12-11 20:15:03.123 +01:00 ERROR rally    First line", lines[0]);
        Assert.Equal("    second line", lines[1]);
        Assert.Equal("    System.InvalidOperationException: key acr_*** lost", lines[2]);
        Assert.EndsWith(Environment.NewLine, entry);
        Assert.StartsWith("2026-12-11 20:15:03.123 +01:00 INFO  app      ", AppLog.Format(At, LogLevel.Info, "app", "x", null));
    }

    [Fact]
    public void The_file_turns_past_its_size_and_keeps_the_newest_old_ones()
    {
        var log = new LogFile(_folder, maxSize: 400, oldFiles: 2);
        for (int i = 0; i < 40; i++) log.Write(At, LogLevel.Info, "app", $"entry {i:00} " + new string('x', 40));

        Assert.True(File.Exists(log.Path));
        Assert.True(File.Exists(log.OldPath(1)));
        Assert.True(File.Exists(log.OldPath(2)));
        Assert.False(File.Exists(log.OldPath(3)));
        foreach (string path in new[] { log.Path, log.OldPath(1), log.OldPath(2) })
            Assert.True(new FileInfo(path).Length <= 400);
        Assert.Contains("entry 39", File.ReadAllText(log.Path));
        // the oldest are gone, the old files follow on from each other
        Assert.DoesNotContain("entry 00", File.ReadAllText(log.OldPath(2)));
        int Last(string path) => int.Parse(File.ReadAllLines(path)[^1].Split("entry ")[1][..2]);
        int First(string path) => int.Parse(File.ReadAllLines(path)[0].Split("entry ")[1][..2]);
        Assert.Equal(Last(log.OldPath(2)) + 1, First(log.OldPath(1)));
        Assert.Equal(Last(log.OldPath(1)) + 1, First(log.Path));
    }

    [Fact]
    public void A_journal_already_there_is_continued()
    {
        new LogFile(_folder).Write(At, LogLevel.Info, "app", "first start");
        new LogFile(_folder).Write(At, LogLevel.Info, "app", "second start");

        string[] lines = File.ReadAllLines(Path.Combine(_folder, "ARTimes.log"));
        Assert.Equal(2, lines.Length);
        Assert.EndsWith("first start", lines[0]);
        Assert.EndsWith("second start", lines[1]);
    }

    [Fact]
    public void A_turn_that_fails_loses_no_entry()
    {
        var log = new LogFile(_folder, maxSize: 400, oldFiles: 2);
        Directory.CreateDirectory(log.OldPath(1));   // the journal cannot take its name: the turn fails

        for (int i = 0; i < 20; i++) log.Write(At, LogLevel.Info, "app", $"entry {i:00} " + new string('x', 40));

        string text = File.ReadAllText(log.Path);
        for (int i = 0; i < 20; i++) Assert.Contains($"entry {i:00} ", text);
        Assert.True(new FileInfo(log.Path).Length > 400);
    }

    [Fact]
    public async Task A_refused_request_is_in_the_journal_without_the_key()
    {
        AppLog.Open(_folder);
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent($$"""{"code":"bad_key","error":"Unknown key {{Key}}"}""", Encoding.UTF8, "application/json"),
        });
        using var client = Client(handler);

        await client.PostResultsAsync("{}"u8.ToArray(), "idem-log");

        string journal = File.ReadAllText(Path.Combine(_folder, "ARTimes.log"));
        Assert.Contains("POST /api/import/rally-results (2 B, idempotency idem-log) → 401", journal);
        Assert.DoesNotContain(Key, journal);
        Assert.DoesNotContain(Key[4..], journal);
    }
}
