using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using ACRSaveManager.Services;
using ACRLiveTiming.Submission;
using ARTimes.Site;

namespace ARTimes.Tests.Site;

public sealed class RallyListTests : SiteTest
{
    [Fact]
    public void Reads_the_rallies_and_keeps_the_program_as_sent()
    {
        var list = RallyList.Parse(Samples.List(Samples.Item("r_7K9M4QPX"), Samples.Item("r_2", "participant")), Origin);

        Assert.True(list.Ok);
        Assert.Empty(list.Value!.Skipped);
        Assert.Equal(2, list.Value.Rallies.Count);
        var host = list.Value.Rallies[0];
        Assert.Equal("r_7K9M4QPX", host.Id);
        Assert.Equal(RallyRole.Host, host.Role);
        Assert.Equal("Cols alsaciens", host.Name);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 20, 0, 0, TimeSpan.Zero), host.StartsAt);
        Assert.True(host.Ranked);
        Assert.Equal(new Championship("c_42", "Winter cup", 3), host.Championship);
        Assert.Equal(new RallyCar("car", "peugeot208rally4"), host.Car);
        Assert.Equal("artimes", host.LobbyPassword);
        Assert.Equal(new Uri("https://site.test/rallyes/r_7K9M4QPX"), host.Url);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 18, 12, 40, TimeSpan.Zero), host.UpdatedAt);
        Assert.True(JsonNode.DeepEquals(Samples.Alsace(), JsonNode.Parse(host.RallyJson)));
        Assert.Equal(RallyRole.Participant, list.Value.Rallies[1].Role);
        Assert.False(host.Draft);
    }

    [Fact]
    public void A_draft_is_read_as_one()
    {
        var draft = Samples.Item("r_3");
        draft["draft"] = true;
        var notTrue = Samples.Item("r_4");
        notTrue["draft"] = "yes";

        var list = RallyList.Parse(Samples.List(draft, notTrue), Origin);

        Assert.Empty(list.Value!.Skipped);
        Assert.True(list.Value.Rallies[0].Draft);
        Assert.False(list.Value.Rallies[1].Draft);
    }

    [Fact]
    public void A_bad_entry_is_skipped_not_the_list()
    {
        var noId = Samples.Item("r_1");
        noId["id"] = "bad id/with slash";
        var noRole = Samples.Item("r_2", "spectator");
        var noProgram = Samples.Item("r_3");
        noProgram.Remove("rally");

        var list = RallyList.Parse(Samples.List(noId, noRole, noProgram, Samples.Item("r_4")), Origin);

        Assert.True(list.Ok);
        Assert.Equal("r_4", Assert.Single(list.Value!.Rallies).Id);
        Assert.Equal(3, list.Value.Skipped.Count);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"2\"")]
    [InlineData("2.5")]
    public void A_round_that_is_not_a_whole_number_is_left_out_not_the_rally(string round)
    {
        var item = Samples.Item("r_1");
        item["championship"]!["round"] = JsonNode.Parse(round);

        var list = RallyList.Parse(Samples.List(item, Samples.Item("r_2")), Origin);

        Assert.True(list.Ok);
        Assert.Equal(2, list.Value!.Rallies.Count);
        Assert.Null(list.Value.Rallies[0].Championship!.Round);
    }

    [Fact]
    public void A_day_that_is_not_an_object_does_not_break_the_reading()
    {
        var rally = Samples.Alsace();
        rally["days"]!.AsArray().Add(1);

        Assert.True(RallyProgram.HasStages(rally));
        var read = RallyProgram.Read(rally.ToJsonString(), Catalog);
        Assert.NotEqual(ProgramStatus.Ok, read.Status);
        Assert.NotNull(CreateLink.Build(Origin, rally.ToJsonString(), GameCatalog.Default));
    }

    [Fact]
    public void A_program_with_a_key_twice_is_left_out()
    {
        // JsonObject cannot hold a key twice: the entry is written by hand
        string json = Samples.List(Samples.Item("r_1"), Samples.Item("r_2"));
        int first = json.IndexOf("\"rally\":{", StringComparison.Ordinal) + "\"rally\":{".Length;
        string twice = json[..first] + "\"format\":\"acr-rally\"," + json[first..];
        string program = Samples.Item("r_3")["rally"]!.ToJsonString();

        var list = RallyList.Parse(twice, Origin);

        Assert.Equal("r_2", Assert.Single(list.Value!.Rallies).Id);
        Assert.Single(list.Value.Skipped);
        Assert.Equal(ProgramStatus.Invalid,
            RallyProgram.Read("{\"format\":\"acr-rally\"," + program[1..], Catalog).Status);
    }

    [Fact]
    public void A_page_elsewhere_than_on_the_site_is_dropped()
    {
        var item = Samples.Item("r_1");
        item["url"] = "https://elsewhere.test/rallyes/r_1";

        var list = RallyList.Parse(Samples.List(item), Origin);

        Assert.Null(Assert.Single(list.Value!.Rallies).Url);
    }

    [Fact]
    public void Another_list_format_asks_for_an_update()
    {
        var list = RallyList.Parse("""{"schemaVersion":"artimes-rallies/2","rallies":[]}""", Origin);

        Assert.Equal(SiteErrorKind.Outdated, list.Error!.Kind);
        Assert.Equal("unsupported_version", list.Error.Code);
    }

    [Fact]
    public void Not_json_is_a_bad_answer()
        => Assert.Equal(SiteErrorKind.BadResponse, RallyList.Parse("<html>", Origin).Error!.Kind);
}

public sealed class ResultsEnvelopeTests : SiteTest
{
    private static ResultsSnapshot Snapshot()
    {
        var capture = new FakeCapture();
        capture.Stage("c1", 1, 0);
        capture.Stage("c2", 1, 1);
        return capture.Results(1);
    }

    [Fact]
    public void A_launched_rally_is_sent_automatic_with_its_event_run_and_role()
    {
        var at = new DateTimeOffset(2026, 12, 3, 21, 0, 0, TimeSpan.Zero);
        var body = JsonNode.Parse(ResultsEnvelope.Build(Snapshot(), "r_7K9M4QPX", "run-1", RunRole.Witness, "9.9.9", at))!.AsObject();

        Assert.Equal(["schemaVersion", "eventId", "runId", "generatedAt", "submissionMode", "role", "appVersion"],
                     body.Select(p => p.Key).Take(7));
        Assert.Equal("acrlt-results/1.0", (string?)body["schemaVersion"]);
        Assert.Equal("r_7K9M4QPX", (string?)body["eventId"]);
        Assert.Equal("run-1", (string?)body["runId"]);
        Assert.Equal("2026-12-03T21:00:00.000Z", (string?)body["generatedAt"]);
        Assert.Equal("automatic", (string?)body["submissionMode"]);
        Assert.Equal("witness", (string?)body["role"]);
        Assert.Equal("9.9.9", (string?)body["appVersion"]);
        Assert.Equal(2, body["stages"]!.AsArray().Count);
        Assert.All(body["stages"]!.AsArray(), s => Assert.False(s!.AsObject().ContainsKey("startedAfterPairing")));
        Assert.Single(body["participants"]!.AsArray());
    }

    [Fact]
    public void A_free_weekend_is_operator_confirmed_without_event_nor_role()
    {
        var body = JsonNode.Parse(ResultsEnvelope.Build(Snapshot(), null, "run-1", null, "9.9.9", DateTimeOffset.UnixEpoch))!.AsObject();

        Assert.False(body.ContainsKey("eventId"));
        Assert.False(body.ContainsKey("role"));
        Assert.Equal("operator-confirmed", (string?)body["submissionMode"]);
    }

    [Fact]
    public void A_rally_sent_by_hand_is_operator_confirmed_with_its_event_and_role()
    {
        var body = JsonNode.Parse(ResultsEnvelope.Build(Snapshot(), "r_FREE", "run-1", RunRole.Host, "9.9.9",
                                                        DateTimeOffset.UnixEpoch, byHand: true))!.AsObject();

        Assert.Equal("r_FREE", (string?)body["eventId"]);
        Assert.Equal("host", (string?)body["role"]);
        Assert.Equal("operator-confirmed", (string?)body["submissionMode"]);
    }

    [Fact]
    public void The_fingerprint_follows_the_results_not_the_clock()
    {
        var capture = new FakeCapture();
        capture.Stage("c1", 1, 0);
        string first = ResultsEnvelope.Fingerprint(capture.Results(1));

        Assert.Equal(first, ResultsEnvelope.Fingerprint(capture.Results(1)));
        capture.Correction = 500;
        Assert.NotEqual(first, ResultsEnvelope.Fingerprint(capture.Results(1)));
    }
}

public sealed class HandSendTests : SiteTest
{
    private static ResultsSnapshot Snapshot()
    {
        var capture = new FakeCapture();
        capture.Stage("c1", 3, null);
        return capture.Results(3);
    }

    private static LaunchRecord Launch(JsonObject program, RunRole role = RunRole.Host)
        => LaunchRecord.New(Samples.Rally("r_FREE", program: program), role, null, DateTimeOffset.UnixEpoch);

    [Fact]
    public void Without_a_rally_running_a_send_by_hand_is_a_free_weekend()
    {
        Assert.Equal(HandSendTarget.FreeWeekend, HandSend.Target(null, active: false));
        // a rally launched that is over: its results went, the board's go as a free weekend
        Assert.Equal(HandSendTarget.FreeWeekend, HandSend.Target(Launch(Samples.Sweden()), active: false));
        Assert.Equal(HandSendTarget.FreeWeekend, HandSend.Target(Launch(Samples.NoProgram()), active: false));
    }

    [Fact]
    public void The_rally_launched_without_a_program_takes_the_send_by_hand()
        => Assert.Equal(HandSendTarget.LaunchedRally, HandSend.Target(Launch(Samples.NoProgram()), active: true));

    [Fact]
    public void A_rally_launched_with_a_program_sends_on_its_own_and_nothing_goes_by_hand()
    {
        Assert.Equal(HandSendTarget.None, HandSend.Target(Launch(Samples.Sweden()), active: true));
        Assert.Equal(HandSendTarget.None, HandSend.Target(Launch(Samples.NoProgram(), RunRole.Witness), active: true));
    }

    [Fact]
    public void The_rally_sent_by_hand_carries_its_id_its_run_and_the_host_role()
    {
        var launch = Launch(Samples.NoProgram());
        var body = JsonNode.Parse(HandSend.Body(Snapshot(), launch, "9.9.9", DateTimeOffset.UnixEpoch))!.AsObject();

        Assert.Equal("r_FREE", (string?)body["eventId"]);
        Assert.Equal(launch.RunId, (string?)body["runId"]);   // the run whose started the site has
        Assert.Equal("host", (string?)body["role"]);
        Assert.Equal("operator-confirmed", (string?)body["submissionMode"]);
        Assert.Single(body["stages"]!.AsArray());
    }

    [Fact]
    public void A_free_weekend_sent_by_hand_has_no_id_and_the_run_of_its_group()
    {
        var body = JsonNode.Parse(HandSend.Body(Snapshot(), null, "9.9.9", DateTimeOffset.UnixEpoch))!.AsObject();

        Assert.False(body.ContainsKey("eventId"));
        Assert.False(body.ContainsKey("role"));
        Assert.Equal("library-run", (string?)body["runId"]);
        Assert.Equal("operator-confirmed", (string?)body["submissionMode"]);

        // a record of a rally with a program never lends its id to a send by hand
        var other = JsonNode.Parse(HandSend.Body(Snapshot(), Launch(Samples.Sweden()), "9.9.9", DateTimeOffset.UnixEpoch))!.AsObject();
        Assert.False(other.ContainsKey("eventId"));
    }
}

public sealed class CreateLinkTests : SiteTest
{
    [Fact]
    public void The_link_carries_the_rally_without_its_offline_block()
    {
        var rally = Samples.Alsace();
        rally["offline"] = new JsonObject { ["opponents"] = 10 };

        string link = CreateLink.Build(new Uri("https://assettorallytimes.com"), rally.ToJsonString(), GameCatalog.Default)!;

        Assert.StartsWith("https://assettorallytimes.com" + CreateLink.CreatePagePath + "#rally=", link);
        Assert.EndsWith("&v=1", link);
        string data = link[(link.IndexOf("#rally=", StringComparison.Ordinal) + 7)..link.LastIndexOf('&')];
        Assert.DoesNotContain('=', data);
        Assert.DoesNotContain('+', data);
        Assert.DoesNotContain('/', data);

        string json = CreateLink.Decode(data);
        Assert.DoesNotContain(" ", json.Replace("Test Alsace", ""));   // compact
        var back = JsonNode.Parse(json)!.AsObject();
        Assert.False(back.ContainsKey("offline"));
        rally.Remove("offline");
        Assert.True(JsonNode.DeepEquals(rally, back));
    }

    [Fact]
    public void Stages_of_a_save_go_to_the_page_under_the_catalog_ids()
    {
        // a rally read from a save holds the game's ids; the page matches ids exactly
        var rally = Samples.Alsace();
        var stages = rally["days"]!.AsArray().SelectMany(day => day!["stages"]!.AsArray()).ToList();
        stages[0]!["stage"] = "AlsaceS2MunsterShort2Forward";
        stages[1]!["stage"] = "NowhereS9Unknown";

        string link = CreateLink.Build(Origin, rally.ToJsonString(), GameCatalog.Default)!;

        string data = link[(link.IndexOf("#rally=", StringComparison.Ordinal) + 7)..link.LastIndexOf('&')];
        var sent = JsonNode.Parse(CreateLink.Decode(data))!["days"]!.AsArray()
            .SelectMany(day => day!["stages"]!.AsArray()).Select(stage => (string)stage!["stage"]!).ToList();
        Assert.Equal("alsaces2munstershort2forward", sent[0]);
        Assert.Equal("NowhereS9Unknown", sent[1]);   // unknown: left for the page to report
        Assert.Equal("alsaces2munsterfullreverse", sent[2]);
    }

    [Fact]
    public void A_rally_too_large_for_the_page_gets_no_link()
    {
        var rally = Samples.Sweden();
        // random text does not compress: well over 32 KB once encoded
        rally["notes"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(40_000));

        Assert.Null(CreateLink.Build(Origin, rally.ToJsonString(), GameCatalog.Default));
        Assert.NotNull(CreateLink.Build(Origin, Samples.Alsace().ToJsonString(), GameCatalog.Default));
    }

    [Fact]
    public void Data_of_no_link_does_not_decode()
        => Assert.Throws<InvalidDataException>(() => CreateLink.Decode("!!not base64!!"));
}

public sealed class LaunchStoreTests : SiteTest
{
    [Fact]
    public void A_launch_reads_back_as_saved()
    {
        using var folder = new TempFolder();
        var store = new LaunchStore(folder.Path, new TestProtection());
        var rally = Samples.Rally("r_7K9M4QPX") with
        {
            Ranked = true,
            Championship = new Championship("c_42", "Winter cup", 3),
            Url = new Uri("https://site.test/rallyes/r_7K9M4QPX"),
        };
        var record = LaunchRecord.New(rally, RunRole.Host, SaveMode.Written,
                                      new DateTimeOffset(2026, 12, 3, 20, 0, 0, TimeSpan.Zero));
        record.LiveUrl = "https://words.example.com";
        record.StagesSent = 2;
        record.Pending.Add(new PendingSend { Body = "{\"x\":1}", IdempotencyKey = "idem", Stages = 3 });
        record.Pending.Add(new PendingSend { State = RunState.Stopped, At = record.LaunchedAt.AddHours(1) });

        store.Save(record);
        var back = store.Load()!;

        Assert.Equal(record.RallyId, back.RallyId);
        Assert.Equal(record.RunId, back.RunId);
        Assert.True(back.Ranked);   // for the Live page
        Assert.Equal("Winter cup", back.Championship);
        Assert.Equal("https://site.test/rallyes/r_7K9M4QPX", back.SiteUrl);
        Assert.Equal(RunRole.Host, back.Role);
        Assert.Equal(SaveMode.Written, back.Save);
        Assert.Equal(record.LaunchedAt, back.LaunchedAt);
        Assert.Equal(2, back.StagesSent);
        Assert.Equal("https://words.example.com", back.LiveUrl);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(record.RallyJson), JsonNode.Parse(back.RallyJson)));
        Assert.Equal(2, back.Pending.Count);
        Assert.True(back.Pending[0].IsResults);
        Assert.Equal("idem", back.Pending[0].IdempotencyKey);
        Assert.Equal(RunState.Stopped, back.Pending[1].State);
        Assert.False(back.Done);
        Assert.DoesNotContain(Key, File.ReadAllText(store.Path));
        Assert.DoesNotContain(record.RunId, File.ReadAllText(store.Path));   // not in plain text

        store.Clear();
        Assert.Null(store.Load());
    }

    [Fact]
    public void Only_a_host_launch_of_a_classic_rally_without_a_program_goes_by_hand()
    {
        var classic = Samples.Rally("r_FREE", program: Samples.NoProgram());
        var byHand = LaunchRecord.New(classic, RunRole.Host, null, DateTimeOffset.UnixEpoch);

        Assert.True(byHand.ByHand);
        Assert.Null(byHand.Save);   // nothing written
        Assert.False(LaunchRecord.New(Samples.Rally(), RunRole.Host, SaveMode.Written, DateTimeOffset.UnixEpoch).ByHand);
        Assert.False(LaunchRecord.New(classic, RunRole.Witness, null, DateTimeOffset.UnixEpoch).ByHand);
        Assert.False(LaunchRecord.New(classic with { Ranked = true }, RunRole.Host, null, DateTimeOffset.UnixEpoch).ByHand);

        // read back after the relaunch as administrator: still by hand, from its program
        using var folder = new TempFolder();
        var store = new LaunchStore(folder.Path, new TestProtection());
        store.Save(byHand);
        Assert.True(store.Load()!.ByHand);
    }

    [Fact]
    public void A_witness_launch_has_no_save_mode()
        => Assert.Null(LaunchRecord.New(Samples.Rally(), RunRole.Witness, SaveMode.Written, DateTimeOffset.UnixEpoch).Save);

    [Fact]
    public void A_record_that_does_not_read_is_said_so()
    {
        using var folder = new TempFolder();
        var protection = new TestProtection();
        var store = new LaunchStore(folder.Path, protection);
        Assert.Equal(new StoredLaunch(null, false), store.Read());

        File.WriteAllText(store.Path, """{"rallyId":"r_7K9M4QPX","runId":"00000000-0000-0000-0000-000000000001"}""");
        Assert.True(store.Read().Unreadable);   // plain JSON, written by hand
        File.WriteAllBytes(store.Path, protection.Protect("{ not json"u8.ToArray()));
        Assert.True(store.Read().Unreadable);
        File.WriteAllBytes(store.Path, protection.Protect("""{"rallyId":"../etc","runId":"x"}"""u8.ToArray()));
        Assert.True(store.Read().Unreadable);
        Assert.Null(store.Load());
    }

    [Fact]
    public void A_record_changed_on_disk_does_not_read()
    {
        using var folder = new TempFolder();
        var store = new LaunchStore(folder.Path, new TestProtection());
        var record = LaunchRecord.New(Samples.Rally("r_7K9M4QPX"), RunRole.Host, SaveMode.Written, DateTimeOffset.UnixEpoch);
        record.Pending.Add(new PendingSend { Body = "{\"time\":61000}", IdempotencyKey = "idem", Stages = 1 });
        store.Save(record);

        byte[] data = File.ReadAllBytes(store.Path);
        data[^3] ^= 1;
        File.WriteAllBytes(store.Path, data);

        Assert.True(store.Read().Unreadable);
    }
}

public sealed class SentRalliesTests : SiteTest
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 22, 0, 0, TimeSpan.Zero);

    private static LaunchRecord Launch(string id = "r_7K9M4QPX", RunRole role = RunRole.Host, string? account = "host")
        => LaunchRecord.New(Samples.Rally(id), role, null, Now, account);

    [Fact]
    public void A_rally_sent_is_known_after_a_restart()
    {
        using var folder = new TempFolder();
        new SentRallies(folder.Path, new FakeClock(Now)).Add(Launch());

        var back = new SentRallies(folder.Path);

        Assert.Equal(Now, back.SentAt("r_7K9M4QPX", RunRole.Host, "host"));
        Assert.Equal(Now, back.SentAt("r_7K9M4QPX", RunRole.Host, null));
        Assert.Null(back.SentAt("r_7K9M4QPX", RunRole.Host, "other"));
        Assert.Null(back.SentAt("r_7K9M4QPX", RunRole.Witness, "host"));
        Assert.Null(back.SentAt("r_OTHER", RunRole.Host, "host"));
    }

    [Fact]
    public void Sent_again_the_last_time_counts_and_old_rallies_are_forgotten()
    {
        using var folder = new TempFolder();
        var clock = new FakeClock(Now);
        var sent = new SentRallies(folder.Path, clock);
        sent.Add(Launch("r_OLD"));
        sent.Add(Launch());
        clock.Advance(TimeSpan.FromHours(2));
        sent.Add(Launch());
        Assert.Equal(Now.AddHours(2), sent.SentAt("r_7K9M4QPX", RunRole.Host, "host"));

        clock.Advance(SentRallies.Kept);
        sent.Add(Launch("r_NEW"));
        var back = new SentRallies(folder.Path);
        Assert.Null(back.SentAt("r_OLD", RunRole.Host, "host"));
        Assert.NotNull(back.SentAt("r_NEW", RunRole.Host, "host"));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("null")]
    [InlineData("[null]")]
    public void A_file_that_does_not_read_marks_nothing_and_is_written_again(string text)
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.File(SentRallies.FileName), text);
        var sent = new SentRallies(folder.Path, new FakeClock(Now));

        Assert.Null(sent.SentAt("r_7K9M4QPX", RunRole.Host, null));
        sent.Add(Launch());
        Assert.NotNull(new SentRallies(folder.Path).SentAt("r_7K9M4QPX", RunRole.Host, null));
    }
}

public sealed class KeyStoreTests
{
    [Fact]
    public void The_companion_file_is_looked_for_where_the_companion_keeps_it()
    {
        string here = Path.Combine("C:", "Games", "ARTimes");
        string data = Path.Combine("D:", "Companion");
        string local = Path.Combine("C:", "Users", "p", "AppData", "Local");

        Assert.Equal(
            [Path.Combine(data, "secrets.dat"), Path.Combine(here, "secrets.dat"), Path.Combine(local, "AcrDataTool", "secrets.dat")],
            CompanionKey.CandidatePaths(here, data, local));
        Assert.Equal([Path.Combine(here, "secrets.dat")], CompanionKey.CandidatePaths(here, " ", null));
        Assert.Single(CompanionKey.CandidatePaths(here, here, null));
    }

    [Fact]
    public void Decrypted_bytes_give_a_key_or_nothing()
    {
        Assert.Equal("acr_0123456789abcdef", KeyStore.KeyOf(Encoding.UTF8.GetBytes("acr_0123456789abcdef\n")));
        Assert.Null(KeyStore.KeyOf(Encoding.UTF8.GetBytes("password")));
        Assert.Null(KeyStore.KeyOf([0xC3, 0x28, 0x61]));   // not UTF-8
    }

    [Fact]
    public void A_stored_key_shows_masked()
    {
        Assert.Equal("acr_…", new StoredKey("acr_0123456789abcdef", false).ToString());
        Assert.Equal("none", default(StoredKey).ToString());
    }

    [Fact]
    public void The_key_is_kept_encrypted_for_this_user()
    {
        if (!OperatingSystem.IsWindows()) return;   // DPAPI: Windows only
        using var folder = new TempFolder();
        var store = new KeyStore(folder.Path);

        store.Save("acr_0123456789abcdef");

        Assert.DoesNotContain("acr_0123456789abcdef", File.ReadAllText(store.Path, Encoding.Latin1));
        Assert.Equal(new StoredKey("acr_0123456789abcdef", false), store.Load());
        store.Delete();
        Assert.Equal(new StoredKey(null, false), store.Load());
    }
}
