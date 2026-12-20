using System.Net;
using System.Text.Json.Nodes;
using ACRLiveTiming.Submission;
using ARTimes.Site;

namespace ARTimes.Tests.Site;

public sealed class RunReporterTests : SiteTest, IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 3, 20, 0, 0, TimeSpan.Zero);

    private readonly FakeHandler _site = new();
    private readonly FakeClock _clock = new(Start);
    private readonly FakeCapture _lobby = new();
    private readonly SiteClient _client;

    public RunReporterTests()
    {
        _client = Client(_site);
        // the lobby runs the Sweden calendar the rally names, as rally group 1
        _lobby.Calendar(1, "SwedenWeekendShort", [.. Samples.SwedenStages.Select(s => (s, 0))]);
    }

    public void Dispose() => _client.Dispose();

    private RunReporter Reporter(RunRole role = RunRole.Host, LaunchStore? store = null, LaunchRecord? record = null,
                                 Func<string?>? liveState = null, SentRallies? sent = null)
        => new(_client, record ?? LaunchRecord.New(Samples.Rally("r_SWEDEN"), role, role == RunRole.Host ? SaveMode.Written : null, Start),
               _lobby, Catalog, _clock, store, liveState, sent: sent);

    // Waits for every send the reporter started, including those started by a send.
    private static async Task Settle(RunReporter reporter)
    {
        while (true)
        {
            var busy = reporter.WhenIdle();
            var live = reporter.WhenLiveIdle();
            await Task.WhenAll(busy, live);
            if (reporter.WhenIdle() == busy && reporter.WhenLiveIdle() == live) return;
        }
    }

    private async Task Step(RunReporter reporter, TimeSpan? after = null)
    {
        if (after is TimeSpan by) _clock.Advance(by);
        reporter.Update();
        await Settle(reporter);
    }

    private List<SeenRequest> Results() => [.. _site.Seen.Where(r => r.Path.EndsWith("/rally-results", StringComparison.Ordinal))];

    private List<JsonObject> States() => [.. _site.Seen.Where(r => r.Path.EndsWith("/state", StringComparison.Ordinal))
                                                      .Select(r => JsonNode.Parse(r.Body)!.AsObject())];

    private List<SeenRequest> Live() => [.. _site.Seen.Where(r => r.Path.EndsWith("/live", StringComparison.Ordinal))];

    private const string LivePage = "https://live.site.test/r_SWEDEN/";

    // The site serves the live page: its address in the answer to started, the live
    // route answered by <paramref name="live"/> (204 by default).
    private void ServeLivePage(Func<SeenRequest, HttpResponseMessage>? live = null)
        => _site.Answer = request =>
            request.Path.EndsWith("/state", StringComparison.Ordinal)
                ? FakeHandler.Json(HttpStatusCode.OK, $$"""{"ok":true,"livePage":"{{LivePage}}"}""")
            : request.Path.EndsWith("/live", StringComparison.Ordinal)
                ? live?.Invoke(request) ?? new HttpResponseMessage(HttpStatusCode.NoContent)
            : FakeHandler.Default(request);

    private static int StageCount(SeenRequest results) => JsonNode.Parse(results.Body)!["stages"]!.AsArray().Count;

    [Fact]
    public async Task A_rally_is_reported_from_start_to_finish()
    {
        var reporter = Reporter();
        reporter.SetLiveUrl("https://words.example.com");
        reporter.Start();
        await Settle(reporter);

        var started = Assert.Single(States());
        Assert.Equal("started", (string?)started["state"]);
        Assert.Equal("host", (string?)started["role"]);
        Assert.Equal("written", (string?)started["save"]);
        Assert.Equal("https://words.example.com", (string?)started["liveUrl"]);
        Assert.Equal(RunProgress.Waiting, reporter.Status.Progress);

        // SS1 runs: nothing until its Results
        _lobby.Stage("ss1", 1, 0);
        await Step(reporter);
        Assert.Empty(Results());
        Assert.Equal(RunProgress.Running, reporter.Status.Progress);

        _lobby.Phase = "Results";
        await Step(reporter);
        var first = Assert.Single(Results());
        Assert.Equal(1, StageCount(first));
        var body = JsonNode.Parse(first.Body)!.AsObject();
        Assert.Equal("r_SWEDEN", (string?)body["eventId"]);
        Assert.Equal(reporter.Record.RunId, (string?)body["runId"]);
        Assert.Equal("host", (string?)body["role"]);
        Assert.Equal("automatic", (string?)body["submissionMode"]);
        Assert.Equal(AppVersion, (string?)body["appVersion"]);
        Assert.NotNull(first.Header("Idempotency-Key"));
        Assert.Equal(1, reporter.Status.StagesSent);

        // the same Results seen again: nothing more
        await Step(reporter, TimeSpan.FromSeconds(1));
        Assert.Single(Results());

        _lobby.Stage("ss2", 1, 1);
        await Step(reporter);
        _lobby.Phase = "Results";
        await Step(reporter);
        _lobby.Stage("ss3", 1, 2, "Results");
        await Step(reporter);
        Assert.Equal([1, 2, 3], Results().Select(StageCount));
        Assert.Equal(3, Results().Select(r => r.Header("Idempotency-Key")).Distinct().Count());
        Assert.Equal(RunProgress.Closing, reporter.Status.Progress);

        // a late correction goes at once and restarts the calm
        await Step(reporter, TimeSpan.FromSeconds(90));
        _lobby.Correction = 2000;
        await Step(reporter);
        Assert.Equal(4, Results().Count);
        await Step(reporter, TimeSpan.FromSeconds(90));
        Assert.Single(States());

        // two minutes of calm: finished
        await Step(reporter, TimeSpan.FromSeconds(31));
        Assert.Equal(["started", "finished"], States().Select(s => (string?)s["state"]));
        var finished = States()[1];
        Assert.Equal(3, (int)finished["stagesSent"]!);
        Assert.False(finished.ContainsKey("liveUrl"));
        Assert.Equal(RunProgress.Finished, reporter.Status.Progress);

        // whatever the lobby runs next, nothing more goes for this rally
        _lobby.Stage("ss1-again", 2, 0, "Results");
        _lobby.Correction = 9000;
        await Step(reporter, TimeSpan.FromMinutes(5));
        reporter.Stop();
        await Settle(reporter);
        Assert.Equal(4, Results().Count);
        Assert.Equal(2, States().Count);
    }

    [Fact]
    public async Task A_new_live_page_sends_started_again()
    {
        var reporter = Reporter();
        reporter.Start();
        await Settle(reporter);

        reporter.SetLiveUrl("https://words.example.com");
        await Settle(reporter);
        reporter.SetLiveUrl("https://words.example.com");
        await Settle(reporter);

        Assert.Equal(2, States().Count);
        Assert.False(States()[0].ContainsKey("liveUrl"));
        Assert.Equal("https://words.example.com", (string?)States()[1]["liveUrl"]);
        Assert.Equal(reporter.Record.RunId, _site.Seen[1].Path.Split('/')[^2]);
    }

    // The host opens the lobby three minutes after the launch.
    private async Task<RunReporter> LobbyOpened(RunRole role = RunRole.Host)
    {
        var reporter = Reporter(role);
        reporter.Start();
        _lobby.Connected = false;
        await Step(reporter);
        _lobby.Connected = true;
        _lobby.Server = "203.0.113.5:31404";
        await Step(reporter, TimeSpan.FromMinutes(3));
        return reporter;
    }

    private static string? LobbyAt(JsonObject state) => (string?)state["lobbyAt"];

    [Fact]
    public async Task The_lobby_opened_by_the_host_goes_to_the_site()
    {
        var reporter = await LobbyOpened();

        Assert.Equal(["started", "started"], States().Select(s => (string?)s["state"]));
        Assert.Null(LobbyAt(States()[0]));
        Assert.Equal("2026-12-03T20:03:00.000Z", LobbyAt(States()[1]));
        Assert.Equal(Start.AddMinutes(3), reporter.Record.LobbyAt);
        Assert.DoesNotContain("203.0.113.5", reporter.Record.LobbyServer);

        // the same lobby, a stage in it: nothing more until the end, which says it too
        _lobby.Stage("ss1", 1, 0);
        await Step(reporter, TimeSpan.FromSeconds(1));
        Assert.Equal(2, States().Count);
        reporter.Stop();
        await Settle(reporter);
        Assert.Equal("2026-12-03T20:03:00.000Z", LobbyAt(States()[^1]));
    }

    [Fact]
    public async Task A_witness_does_not_say_when_the_lobby_opened()
    {
        await LobbyOpened(RunRole.Witness);

        Assert.All(States(), s => Assert.Null(LobbyAt(s)));
    }

    [Fact]
    public async Task A_lobby_opened_again_after_the_server_went_down_goes_to_the_site()
    {
        var reporter = await LobbyOpened();
        _lobby.Stage("ss1", 1, 0, "Results");
        _lobby.Server = "203.0.113.5:31404";
        await Step(reporter);

        // the server goes down: silent past LeftAfter, then the host opens another lobby
        _lobby.Connected = false;
        await Step(reporter, TimeSpan.FromSeconds(1));
        await Step(reporter, RunReporter.LeftAfter);
        _lobby.Connected = true;
        _lobby.Server = "203.0.113.5:25924";
        await Step(reporter, TimeSpan.FromMinutes(5));

        Assert.Equal("2026-12-03T20:08:31.000Z", LobbyAt(States().Last(s => (string?)s["state"] == "started")));
    }

    [Fact]
    public async Task A_lobby_closed_then_opened_again_goes_to_the_site()
    {
        var reporter = await LobbyOpened();

        // the host closes the lobby before the first stage and opens another at once
        _lobby.Phase = "Closed";
        await Step(reporter, TimeSpan.FromSeconds(1));
        _lobby.Phase = "Loading";
        _lobby.Server = "203.0.113.5:25924";
        await Step(reporter, TimeSpan.FromSeconds(2));

        Assert.Equal("2026-12-03T20:03:03.000Z", LobbyAt(States()[^1]));
    }

    [Fact]
    public async Task The_same_lobby_heard_again_or_another_relay_is_not_another_lobby()
    {
        var reporter = await LobbyOpened();
        int sent = States().Count;

        // a long blank, then the same server
        _lobby.Connected = false;
        await Step(reporter, TimeSpan.FromSeconds(1));
        await Step(reporter, RunReporter.LeftAfter);
        _lobby.Connected = true;
        await Step(reporter, TimeSpan.FromSeconds(1));
        // another server with no blank in between: the lobby moved, it did not open
        _lobby.Server = "198.51.100.7:7777";
        await Step(reporter, TimeSpan.FromSeconds(1));

        Assert.Equal(sent, States().Count);
        Assert.Equal(Start.AddMinutes(3), reporter.Record.LobbyAt);
    }

    [Fact]
    public async Task A_restart_of_ARTimes_keeps_the_time_the_lobby_opened()
    {
        var reporter = await LobbyOpened();

        var resumed = Reporter(record: reporter.Record);
        resumed.Start();
        await Step(resumed, TimeSpan.FromMinutes(10));

        Assert.Equal("2026-12-03T20:03:00.000Z", LobbyAt(States()[^1]));
        Assert.Equal(3, States().Count);

        // started again while the lobby was another one: that one opened
        var later = Reporter(record: reporter.Record);
        later.Start();
        _lobby.Server = "203.0.113.5:25924";
        await Step(later, TimeSpan.FromMinutes(1));
        Assert.Equal("2026-12-03T20:14:00.000Z", LobbyAt(States()[^1]));
    }

    [Fact]
    public async Task A_restart_before_the_end_stops_the_run()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("ss1", 1, 0, "Results");
        await Step(reporter);
        Assert.Single(Results());

        // the host starts the weekend again: a new rally group, same calendar
        _lobby.Calendar(2, "SwedenWeekendShort", [.. Samples.SwedenStages.Select(s => (s, 0))]);
        _lobby.Stage("ss1-restart", 2, 0, "Results");
        await Step(reporter);

        Assert.Equal(["started", "stopped"], States().Select(s => (string?)s["state"]));
        Assert.Equal(RunProgress.Stopped, reporter.Status.Progress);
        Assert.Single(Results());
        Assert.DoesNotContain(2, _lobby.Asked);

        _lobby.Stage("ss2-restart", 2, 1, "Results");
        await Step(reporter, TimeSpan.FromMinutes(3));
        Assert.Equal(2, States().Count);
        Assert.Single(Results());
    }

    // The server goes down during SS2: SS1 is over, SS2 cut, the capture hears nothing more.
    private async Task<RunReporter> CutInTheSecondStage()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("ss1", 1, 0, "Results");
        await Step(reporter);
        _lobby.Stage("ss2", 1, 1);
        await Step(reporter);
        Assert.Null(reporter.Status.ResumeFrom);   // nothing to relaunch while the lobby runs
        _lobby.Connected = false;
        await Step(reporter);
        await Step(reporter, RunReporter.LeftAfter);
        Assert.True(reporter.Status.Interrupted);
        Assert.Equal(1, reporter.Status.ResumeFrom);
        return reporter;
    }

    [Fact]
    public async Task A_server_silent_a_moment_is_not_a_lobby_left()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("ss1", 1, 0, "Results");
        await Step(reporter);
        _lobby.Stage("ss2", 1, 1);
        _lobby.Connected = false;
        await Step(reporter);
        await Step(reporter, RunReporter.LeftAfter - TimeSpan.FromSeconds(1));
        Assert.False(reporter.Status.Interrupted);
        Assert.Null(reporter.Status.ResumeFrom);

        _lobby.Connected = true;
        await Step(reporter);
        _lobby.Connected = false;
        await Step(reporter, TimeSpan.FromSeconds(10));
        Assert.False(reporter.Status.Interrupted);   // the silence counts again from its start
    }

    [Fact]
    public async Task The_lobby_found_again_goes_on_without_a_relaunch()
    {
        var reporter = await CutInTheSecondStage();

        // the host's connection came back: the same weekend goes on with SS3
        _lobby.Connected = true;
        await Step(reporter);
        Assert.True(reporter.Status.Interrupted);   // until a stage runs: the lobby may be gone
        _lobby.Stage("ss3", 1, 2, "Results");
        await Step(reporter);
        Assert.False(reporter.Status.Interrupted);
        Assert.Null(reporter.Status.ResumeFrom);
        Assert.Equal(0, reporter.Status.Resumed);
        await Step(reporter, RunReporter.QuietBeforeFinished);
        Assert.Equal(["started", "finished"], States().Select(s => (string?)s["state"]));
    }

    [Fact]
    public async Task A_lobby_left_before_any_stage_is_over_offers_nothing()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("ss1", 1, 0);
        _lobby.Connected = false;
        await Step(reporter);
        await Step(reporter, RunReporter.LeftAfter);

        Assert.False(reporter.Status.Interrupted);
        Assert.Null(reporter.Status.ResumeFrom);
        Assert.Single(States());   // a silence alone stops nothing
    }

    // The host runs the stages left, SS2 and SS3, in a weekend of their own.
    private void TakeUp(int group = 2)
        => _lobby.Calendar(group, "SwedenWeekendShort", (Samples.SwedenStages[1], 0), (Samples.SwedenStages[2], 0));

    [Fact]
    public async Task A_weekend_of_the_stages_left_finishes_the_rally_cut_by_the_server()
    {
        var reporter = await CutInTheSecondStage();

        TakeUp();
        _lobby.Stage("ss2-again", 2, 0, "Results");
        await Step(reporter);
        Assert.Equal(1, reporter.Status.Resumed);
        Assert.False(reporter.Status.Interrupted);
        Assert.Null(reporter.Status.ResumeFrom);
        _lobby.Stage("ss3-again", 2, 1, "Results");
        await Step(reporter);
        Assert.Null(reporter.Status.ResumeFrom);
        await Step(reporter, RunReporter.QuietBeforeFinished);

        Assert.Equal(["started", "finished"], States().Select(s => (string?)s["state"]));
        Assert.Equal(3, (int)States()[1]["stagesSent"]!);
        Assert.All(reporter.Stages, s => Assert.True(s.Sent));
        var body = JsonNode.Parse(Results()[^1].Body)!.AsObject();
        var stages = body["stages"]!.AsArray();
        // the stage cut is left out: it was run again, whole
        Assert.Equal(["ss1", "ss2-again", "ss3-again"], stages.Select(s => (string?)s!["name"]));
        Assert.Equal([1, 2, 3], stages.Select(s => (int)s!["calendarOrder"]!));
        Assert.Equal([1, 2, 3], stages.Select(s => (int)s!["order"]!));
        Assert.Equal([2], body["resumedFrom"]!.AsArray().Select(o => (int)o!));
        var driver = Assert.Single(body["participants"]!.AsArray())!;
        Assert.All(driver["stages"]!.AsArray(), c => Assert.Equal("finished", (string?)c!["status"]));
        Assert.Null(JsonNode.Parse(Results()[0].Body)!["resumedFrom"]);
    }

    [Fact]
    public async Task A_lobby_closed_before_the_end_waits_for_the_stages_left()
    {
        var reporter = await CutInTheSecondStage();
        _lobby.Connected = true;
        _lobby.Phase = "Closed";
        await Step(reporter, TimeSpan.FromMinutes(30));
        Assert.True(reporter.Status.Interrupted);
        Assert.Equal(RunProgress.Running, reporter.Status.Progress);
        Assert.Single(States());

        TakeUp();
        _lobby.Stage("ss2-again", 2, 0, "Results");
        await Step(reporter);
        Assert.False(reporter.Status.Interrupted);
        _lobby.Stage("ss3-again", 2, 1, "Results");
        await Step(reporter);
        _lobby.Phase = "Closed";
        await Step(reporter);

        Assert.Equal(["started", "finished"], States().Select(s => (string?)s["state"]));
        Assert.Equal(3, StageCount(Results()[^1]));
    }

    [Theory]
    [InlineData(RunRole.Host)]
    [InlineData(RunRole.Witness)]
    public async Task A_lobby_closed_in_the_first_stage_starts_the_board_anew_and_waits(RunRole role)
    {
        var reporter = Reporter(role);
        reporter.Start();
        _lobby.Stage("run1", 1, 0);
        await Step(reporter);
        Assert.Null(reporter.Status.ResumeFrom);
        _lobby.Phase = "Closed";
        await Step(reporter);

        // nothing went: a new board, as at the launch, and the rally waits for its weekend again
        Assert.Empty(_lobby.Read().Stages);
        await Step(reporter, TimeSpan.FromMinutes(30));
        Assert.Equal(["started"], States().Select(s => (string?)s["state"]));
        Assert.Equal(RunProgress.Waiting, reporter.Status.Progress);
        Assert.False(reporter.Status.Interrupted);
        Assert.DoesNotContain(reporter.Stages, s => s.Ended);

        // the lobby made again: the board numbers its columns and its rally groups from 1,
        // and the weekend of the launched calendar is the rally
        _lobby.Calendar(1, "SwedenWeekendShort", [.. Samples.SwedenStages.Select(s => (s, 0))]);
        _lobby.Stage("run1", 1, 0, "Results");
        await Step(reporter);
        Assert.Equal(RunProgress.Running, reporter.Status.Progress);
        _lobby.Stage("run2", 1, 1, "Results");
        _lobby.Stage("run3", 1, 2, "Results");
        await Step(reporter);
        await Step(reporter, RunReporter.QuietBeforeFinished);

        Assert.Equal(["started", "finished"], States().Select(s => (string?)s["state"]));
        var body = JsonNode.Parse(Results()[^1].Body)!.AsObject();
        Assert.Equal(["run1", "run2", "run3"], body["stages"]!.AsArray().Select(s => (string?)s!["name"]));
        Assert.Null(body["resumedFrom"]);
    }

    [Fact]
    public async Task A_lobby_closed_after_its_first_stage_keeps_the_board()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("ss1", 1, 0, "Results");
        await Step(reporter);
        _lobby.Stage("ss2", 1, 1);
        await Step(reporter);
        _lobby.Phase = "Closed";
        await Step(reporter);

        // a stage went to the site: the board is the rally's results, Relaunch takes it up
        Assert.Equal(2, _lobby.Read().Stages.Count);
        Assert.True(reporter.Status.Interrupted);
        Assert.Equal(["started"], States().Select(s => (string?)s["state"]));
    }

    [Fact]
    public async Task The_launched_calendar_started_again_before_any_stage_is_over_is_followed()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("ss1", 1, 0);
        await Step(reporter);

        // the host starts the weekend again in the same lobby, SS1 not over
        _lobby.Calendar(2, "SwedenWeekendShort", [.. Samples.SwedenStages.Select(s => (s, 0))]);
        _lobby.Stage("ss1-restart", 2, 0, "Results");
        await Step(reporter);

        Assert.Equal(["started"], States().Select(s => (string?)s["state"]));
        Assert.Equal(RunProgress.Running, reporter.Status.Progress);
        var body = JsonNode.Parse(Assert.Single(Results()).Body)!.AsObject();
        Assert.Equal(["ss1-restart"], body["stages"]!.AsArray().Select(s => (string?)s!["name"]));
    }

    [Fact]
    public async Task Another_weekend_before_any_stage_is_over_still_stops_the_run()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("ss1", 1, 0);
        await Step(reporter);

        _lobby.Calendar(2, "SwedenWeekendShort", (Samples.SwedenStages[2], 0));
        _lobby.Stage("other", 2, 0, "Results");
        await Step(reporter);

        Assert.Equal(["started", "stopped"], States().Select(s => (string?)s["state"]));
    }

    [Fact]
    public async Task A_weekend_of_other_stages_than_those_left_stops_the_run()
    {
        var reporter = await CutInTheSecondStage();

        // SS3 alone: SS2 would be skipped
        _lobby.Calendar(2, "SwedenWeekendShort", (Samples.SwedenStages[2], 0));
        _lobby.Stage("ss3-alone", 2, 0, "Results");
        await Step(reporter);

        Assert.Equal(["started", "stopped"], States().Select(s => (string?)s["state"]));
        Assert.Equal(1, StageCount(Assert.Single(Results())));
        Assert.Equal(0, reporter.Status.Resumed);
    }

    [Fact]
    public async Task A_rally_taken_up_twice_keeps_each_stage_at_its_place()
    {
        var reporter = await CutInTheSecondStage();
        TakeUp();
        _lobby.Stage("ss2-again", 2, 0, "Results");
        await Step(reporter);
        // down again during SS3: SS3 alone, in a third weekend
        _lobby.Stage("ss3-again", 2, 1);
        await Step(reporter);
        _lobby.Connected = false;
        await Step(reporter);
        await Step(reporter, RunReporter.LeftAfter);
        Assert.Equal(2, reporter.Status.ResumeFrom);
        _lobby.Calendar(3, "SwedenWeekendShort", (Samples.SwedenStages[2], 0));
        _lobby.Stage("ss3-third", 3, 0, "Results");
        await Step(reporter);
        await Step(reporter, RunReporter.QuietBeforeFinished);

        Assert.Equal(2, reporter.Status.Resumed);
        Assert.Equal("finished", (string?)States()[^1]["state"]);
        var body = JsonNode.Parse(Results()[^1].Body)!.AsObject();
        Assert.Equal(["ss1", "ss2-again", "ss3-third"], body["stages"]!.AsArray().Select(s => (string?)s!["name"]));
        Assert.Equal([1, 2, 3], body["stages"]!.AsArray().Select(s => (int)s!["calendarOrder"]!));
        Assert.Equal([2, 3], body["resumedFrom"]!.AsArray().Select(o => (int)o!));
    }

    [Fact]
    public async Task A_rally_taken_up_is_followed_again_after_a_restart_of_ARTimes()
    {
        var reporter = await CutInTheSecondStage();
        TakeUp();
        _lobby.Stage("ss2-again", 2, 0, "Results");
        await Step(reporter);

        _lobby.Phase = "Lobby";
        var resumed = Reporter(record: reporter.Record);
        resumed.Start();
        await Step(resumed);
        Assert.Equal(1, resumed.Status.Resumed);
        Assert.False(resumed.Status.Shrunk);
        _lobby.Stage("ss3-again", 2, 1, "Results");
        await Step(resumed);

        Assert.Equal(["ss1", "ss2-again", "ss3-again"],
                     JsonNode.Parse(Results()[^1].Body)!["stages"]!.AsArray().Select(s => (string?)s!["name"]));
    }

    [Fact]
    public async Task The_stages_left_start_after_a_stage_sent_even_after_a_restart_of_ARTimes()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("ss1", 1, 0, "Results");
        await Step(reporter);
        _lobby.Stage("ss2", 1, 1, "Results");
        await Step(reporter);
        Assert.Equal([0, 1], reporter.Record.SentStages);

        // the server goes down between two stages and ARTimes restarts: SS2's Results are not seen again
        _lobby.Phase = "Lobby";
        _lobby.Connected = false;
        var resumed = Reporter(record: reporter.Record);
        resumed.Start();
        await Step(resumed);
        await Step(resumed, RunReporter.LeftAfter);
        Assert.True(resumed.Status.Interrupted);
        Assert.Equal(2, resumed.Status.ResumeFrom);

        // SS3 alone finishes the rally: SS2 keeps its times
        _lobby.Calendar(2, "SwedenWeekendShort", (Samples.SwedenStages[2], 0));
        _lobby.Stage("ss3-again", 2, 0, "Results");
        await Step(resumed);
        await Step(resumed, RunReporter.QuietBeforeFinished);

        Assert.Equal("finished", (string?)States()[^1]["state"]);
        var body = JsonNode.Parse(Results()[^1].Body)!.AsObject();
        Assert.Equal(["ss1", "ss2", "ss3-again"], body["stages"]!.AsArray().Select(s => (string?)s!["name"]));
        Assert.Equal([3], body["resumedFrom"]!.AsArray().Select(o => (int)o!));
    }

    [Fact]
    public async Task A_lobby_closed_after_a_stage_sent_waits_even_after_a_restart_of_ARTimes()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("ss1", 1, 0, "Results");
        await Step(reporter);
        Assert.Equal([0], reporter.Record.SentStages);

        _lobby.Phase = "Closed";
        var resumed = Reporter(record: reporter.Record);
        resumed.Start();
        await Step(resumed);

        Assert.True(resumed.Status.Interrupted);
        Assert.Equal(1, resumed.Status.ResumeFrom);
        Assert.DoesNotContain("stopped", States().Select(s => (string?)s["state"]));
    }

    [Fact]
    public async Task A_weekend_of_fewer_stages_than_those_left_stops_the_run()
    {
        var reporter = await CutInTheSecondStage();

        // SS2 alone: SS3 would be missing
        _lobby.Calendar(2, "SwedenWeekendShort", (Samples.SwedenStages[1], 0));
        _lobby.Stage("ss2-alone", 2, 0, "Results");
        await Step(reporter);

        Assert.Equal(["started", "stopped"], States().Select(s => (string?)s["state"]));
        Assert.Equal(1, StageCount(Assert.Single(Results())));
        Assert.Equal(0, reporter.Status.Resumed);
    }

    [Fact]
    public void Merged_results_keep_one_line_per_driver()
    {
        static SnapshotCell Time(long ms) => new() { Status = CellStatus.Finished, TimeMs = ms, PenaltyMs = 0 };
        static SnapshotDriver Driver(string name, string? steam, params SnapshotCell[] cells)
            => new() { UsernameAtRun = name, SteamId64 = steam, Cells = [.. cells] };
        var first = new ResultsSnapshot
        {
            RunId = "run",
            Group = 1,
            Stages = [new() { ColumnId = "a", CalendarIndex = 0 }, new() { ColumnId = "b-cut", CalendarIndex = 1 }],
            Drivers = [Driver("Anna", "1", Time(100), Time(50)), Driver("Ben", null, Time(110), new SnapshotCell { Status = CellStatus.Dnf })],
            Warnings = ["first"],
        };
        var second = new ResultsSnapshot
        {
            Group = 2,
            Stages = [new() { ColumnId = "b", CalendarIndex = 0 }, new() { ColumnId = "c", CalendarIndex = 1 }],
            // Anna renamed in between: the same SteamID
            Drivers = [Driver("Anna R.", "1", Time(200), Time(300)), Driver("Carl", "3", Time(210), Time(310))],
            Warnings = ["second"],
        };

        var merged = RunReporter.Merge([(first, 0), (second, 1)]);

        Assert.Equal(["a", "b", "c"], merged.Stages.Select(s => s.ColumnId));
        Assert.Equal([0, 1, 2], merged.Stages.Select(s => s.CalendarIndex));
        Assert.Equal(["Anna", "Ben", "Carl"], merged.Drivers.Select(d => d.UsernameAtRun));
        Assert.Equal([100L, 200L, 300L], merged.Drivers[0].Cells.Select(c => c.TimeMs!.Value));
        Assert.Equal([CellStatus.Finished, CellStatus.NotStarted, CellStatus.NotStarted], merged.Drivers[1].Cells.Select(c => c.Status));
        Assert.Equal([CellStatus.NotStarted, CellStatus.Finished, CellStatus.Finished], merged.Drivers[2].Cells.Select(c => c.Status));
        Assert.Equal(["first", "second"], merged.Warnings);
        Assert.Equal("run", merged.RunId);
        Assert.Same(first, RunReporter.Merge([(first, 0)]));
    }

    [Fact]
    public void A_stage_moved_to_its_place_keeps_everything_else()
    {
        var stage = new SnapshotStage
        {
            ColumnId = "run4",
            Label = "SS4 x",
            RouteId = "route",
            Name = "Name",
            LengthKm = 7.2,
            StartTimestamp = 42,
            StartedAtUtc = new DateTime(2026, 12, 17, 22, 19, 0, DateTimeKind.Utc),
            InGameStartTime = "16:00",
            Weather = "Light snow",
            CalendarIndex = 0,
            Conditions = new(),
            Options = new(),
            Forecast = [],
        };
        var moved = RunReporter.AtPlace(stage, 3);

        Assert.Equal(3, moved.CalendarIndex);
        foreach (var property in typeof(SnapshotStage).GetProperties())
        {
            if (property.Name == nameof(SnapshotStage.CalendarIndex)) continue;
            Assert.NotNull(property.GetValue(stage));   // the sample sets every property
            Assert.Equal(property.GetValue(stage), property.GetValue(moved));
        }
    }

    [Fact]
    public async Task A_board_reset_mid_rally_never_replaces_the_stages_sent()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("run1", 1, 0, "Results");
        await Step(reporter);
        _lobby.Stage("run2", 1, 1, "Results");
        await Step(reporter);
        Assert.Equal([1, 2], Results().Select(StageCount));

        // the board is reset: the engine numbers its columns and groups from 1 again
        _lobby.Reset();
        await Step(reporter);
        _lobby.Calendar(1, "SwedenWeekendShort", [.. Samples.SwedenStages.Select(s => (s, 0))]);
        _lobby.Stage("run1", 1, 2, "Results");
        await Step(reporter);
        Assert.True(reporter.Status.Shrunk);
        await Step(reporter, TimeSpan.FromMinutes(3));

        Assert.Equal([1, 2], Results().Select(StageCount));
        var finished = States()[^1];
        Assert.Equal("finished", (string?)finished["state"]);
        Assert.Equal(2, (int?)finished["stagesSent"]);
        // still said once over: the site misses the last stage
        Assert.Equal(RunProgress.Finished, reporter.Status.Progress);
        Assert.True(reporter.Status.Shrunk);
    }

    [Fact]
    public async Task A_resume_without_the_session_never_replaces_the_stages_sent()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("run1", 1, 0, "Results");
        await Step(reporter);
        var record = reporter.Record;
        Assert.Equal([0], record.SentStages);

        // ARTimes restarts with no session on disk: the board holds the next stages only
        _lobby.Reset();
        _lobby.Calendar(1, "SwedenWeekendShort", [.. Samples.SwedenStages.Select(s => (s, 0))]);
        var resumed = Reporter(record: record);
        resumed.Start();
        _lobby.Stage("run1", 1, 1, "Results");
        await Step(resumed);
        _lobby.Stage("run2", 1, 2, "Results");
        await Step(resumed);

        Assert.True(resumed.Status.Shrunk);
        Assert.Equal([1], Results().Select(StageCount));
    }

    [Fact]
    public async Task A_crash_in_the_calm_after_the_last_stage_finishes()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("ss1", 1, 0);
        _lobby.Stage("ss2", 1, 1);
        _lobby.Stage("ss3", 1, 2, "Results");
        await Step(reporter);
        Assert.True(reporter.Record.LastStageEnded);

        // restarted, the host stops what the crash left: the race was whole
        var left = new RunReporter(_client, reporter.Record, new FakeCapture(), Catalog, _clock);
        left.Stop();
        await Settle(left);
        Assert.Equal("finished", (string?)States()[^1]["state"]);
    }

    [Fact]
    public async Task A_stage_still_running_stays_out_of_the_results()
    {
        var reporter = Reporter();
        reporter.Start();
        // the Results of the first stage were missed: it is over once the second one starts
        _lobby.Stage("ss1", 1, 0);
        await Step(reporter);
        _lobby.Stage("ss2", 1, 1);
        await Step(reporter);
        Assert.Equal(1, StageCount(Assert.Single(Results())));

        // the lobby closes during the second stage: interrupted, the stages left may
        // still be run; the host stops, with the first one only
        _lobby.Phase = "Closed";
        await Step(reporter, TimeSpan.FromMinutes(5));
        Assert.Single(Results());
        Assert.True(reporter.Status.Interrupted);
        Assert.Equal(1, reporter.Status.ResumeFrom);
        Assert.Single(States());
        reporter.Stop();
        await Settle(reporter);
        Assert.Equal("stopped", (string?)States()[^1]["state"]);
        Assert.Equal(1, (int)States()[^1]["stagesSent"]!);
    }

    [Fact]
    public async Task A_stage_the_site_has_is_kept_when_the_board_is_read_again_between_stages()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("ss1", 1, 0);
        _lobby.Stage("ss2", 1, 1, "Results");
        await Step(reporter);
        Assert.Equal([0, 1], reporter.Record.SentStages);

        // ARTimes restarts between two stages: the second one is no longer at its Results
        _lobby.Phase = "Lobby";
        var resumed = Reporter(record: reporter.Record);
        resumed.Start();
        await Step(resumed);

        Assert.False(resumed.Status.Shrunk);
        Assert.Equal(2, StageCount(Results()[^1]));
    }

    [Fact]
    public async Task The_lobby_closing_after_a_crash_in_the_calm_finishes()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("ss1", 1, 0);
        _lobby.Stage("ss2", 1, 1);
        _lobby.Stage("ss3", 1, 2, "Results");
        await Step(reporter);
        Assert.True(reporter.Record.LastStageEnded);

        // ARTimes restarts with no session on disk: the board misses the last stage, then the lobby closes
        _lobby.Reset();
        _lobby.Calendar(1, "SwedenWeekendShort", [.. Samples.SwedenStages.Select(s => (s, 0))]);
        var resumed = Reporter(record: reporter.Record);
        resumed.Start();
        _lobby.Stage("ss1", 1, 0);
        await Step(resumed);
        _lobby.Phase = "Closed";
        await Step(resumed, TimeSpan.FromSeconds(10));

        Assert.Equal("finished", (string?)States()[^1]["state"]);
    }

    [Theory]
    [InlineData("calm")]
    [InlineData("closed")]
    [InlineData("other weekend")]
    public async Task An_empty_board_after_a_crash_in_the_calm_still_finishes(string then)
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("ss1", 1, 0);
        _lobby.Stage("ss2", 1, 1);
        _lobby.Stage("ss3", 1, 2, "Results");
        await Step(reporter);

        // ARTimes restarts with no session on disk: nothing on the board
        _lobby.Reset();
        _lobby.Phase = "";
        var resumed = Reporter(record: reporter.Record);
        resumed.Start();
        await Step(resumed);
        Assert.Equal("started", (string?)States()[^1]["state"]);

        switch (then)
        {
            case "calm":
                await Step(resumed, RunReporter.QuietBeforeFinished);
                break;
            case "closed":
                _lobby.Phase = "Closed";
                await Step(resumed);
                break;
            default:
                _lobby.Calendar(1, "AlsaceWeekendMedium", ("alsaces2munstershort2forward", 0));
                _lobby.Stage("run1", 1, 0);
                await Step(resumed);
                break;
        }

        Assert.Equal("finished", (string?)States()[^1]["state"]);
        Assert.Equal(3, (int)States()[^1]["stagesSent"]!);
        Assert.Single(Results());
        Assert.Equal(RunProgress.Finished, resumed.Status.Progress);
    }

    [Fact]
    public async Task An_empty_board_before_the_last_stage_goes_on_waiting()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("ss1", 1, 0, "Results");
        await Step(reporter);

        _lobby.Reset();
        var resumed = Reporter(record: reporter.Record);
        resumed.Start();
        await Step(resumed);
        await Step(resumed, TimeSpan.FromMinutes(30));

        Assert.Equal(RunProgress.Waiting, resumed.Status.Progress);
        Assert.Equal("started", (string?)States()[^1]["state"]);
    }

    // The rally as the site has it after a change: two stages of the three.
    private static SiteRally Changed()
    {
        var program = Samples.Sweden("Test rally, shorter");
        ((JsonArray)program["days"]![0]!["stages"]!).RemoveAt(2);
        return Samples.Rally("r_SWEDEN", program: program) with
        {
            Name = "Test rally, shorter",
            UpdatedAt = new DateTimeOffset(2026, 12, 3, 18, 0, 0, TimeSpan.Zero),
        };
    }

    [Fact]
    public async Task A_rally_changed_on_the_site_before_its_first_stage_is_taken_again()
    {
        using var folder = new TempFolder();
        var store = new LaunchStore(folder.Path, new TestProtection());
        var reporter = Reporter(store: store);
        reporter.Start();
        await Settle(reporter);
        var changed = Changed();
        Assert.False(reporter.ChangedOnSite(Samples.Rally("r_SWEDEN")));   // the same as launched
        Assert.False(reporter.ChangedOnSite(changed with { Id = "r_OTHER" }));
        Assert.True(reporter.ChangedOnSite(changed));

        Assert.True(reporter.TakeRally(changed, SaveMode.Written));

        Assert.False(reporter.ChangedOnSite(changed));
        Assert.Equal(2, reporter.Stages.Count);
        Assert.Equal("Test rally, shorter", reporter.Record.Name);
        Assert.Equal(changed.UpdatedAt, reporter.Record.UpdatedAt);
        // kept: a restart follows the new program
        var resumed = Reporter(record: store.Load());
        Assert.Equal(2, resumed.Stages.Count);
    }

    [Fact]
    public async Task A_rally_changed_after_its_first_stage_is_left_as_launched()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("ss1", 1, 0, "Results");
        await Step(reporter);

        Assert.False(reporter.ChangedOnSite(Changed()));
        Assert.False(reporter.TakeRally(Changed(), SaveMode.Written));
        Assert.Equal(3, reporter.Stages.Count);
    }

    [Fact]
    public void A_rally_changed_to_no_program_is_not_taken()
    {
        var reporter = Reporter();
        var empty = Samples.Rally("r_SWEDEN", program: Samples.NoProgram()) with { UpdatedAt = DateTimeOffset.UnixEpoch };

        Assert.False(reporter.ChangedOnSite(empty));
        Assert.False(reporter.TakeRally(empty, SaveMode.Written));
    }

    [Fact]
    public async Task Another_accounts_key_sends_nothing_until_the_launchers_is_back()
    {
        string? account = "other";
        var record = LaunchRecord.New(Samples.Rally("r_SWEDEN"), RunRole.Host, SaveMode.Written, Start, "launcher");
        var reporter = new RunReporter(_client, record, _lobby, Catalog, _clock, account: () => account);
        reporter.Start();
        await Settle(reporter);
        Assert.Empty(States());
        Assert.True(reporter.Status.OtherAccount);

        account = "launcher";
        await Step(reporter);
        Assert.Single(States());
        Assert.False(reporter.Status.OtherAccount);
    }

    [Fact]
    public async Task Another_accounts_key_keeps_the_live_page()
    {
        ServeLivePage(request => request.Header("Authorization") == "Bearer " + Key
            ? new HttpResponseMessage(HttpStatusCode.NoContent)
            : FakeHandler.Error(403, "not_the_host"));
        string? account = "launcher";
        string state = """{"rows":1}""";
        var record = LaunchRecord.New(Samples.Rally("r_SWEDEN"), RunRole.Host, SaveMode.Written, Start, "launcher");
        var reporter = new RunReporter(_client, record, _lobby, Catalog, _clock, liveState: () => state, account: () => account);
        reporter.Start();
        await Settle(reporter);
        await Step(reporter);
        Assert.Single(Live());

        // another account's key is pasted: a state sent with it would be refused, and
        // the page lost for the rest of the rally
        string other = Key.Replace("Test", "Next", StringComparison.Ordinal);
        _client.UseKey(other);
        account = "other";
        state = """{"rows":2}""";
        await Step(reporter, TimeSpan.FromMinutes(1));
        Assert.Single(Live());
        Assert.Equal(new Uri(LivePage), reporter.Status.LivePage);
        Assert.False(reporter.Status.LivePageLost);

        // the launcher's key is back: the page goes on
        _client.UseKey(Key);
        account = "launcher";
        await Step(reporter, TimeSpan.FromMinutes(1));
        Assert.Equal(2, Live().Count);
        Assert.Equal(new Uri(LivePage), reporter.Status.LivePage);
    }

    [Fact]
    public async Task A_late_refusal_of_a_replaced_key_keeps_sending()
    {
        using var arrived = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int calls = 0;
        _site.Answer = request =>
        {
            if (Interlocked.Increment(ref calls) > 1) return FakeHandler.Default(request);
            arrived.Set();
            release.Wait();
            return FakeHandler.Error(401, "invalid_key", "Key refused.");
        };
        var reporter = Reporter();
        bool refused = false;
        reporter.KeyRefused += _ => refused = true;

        // the started goes with the old key; the player pastes a new one before the 401 comes
        reporter.Start();
        arrived.Wait();
        _client.UseKey(Key.Replace("Test", "Next", StringComparison.Ordinal));
        release.Set();
        await Settle(reporter);

        Assert.False(refused);
        Assert.Equal(2, States().Count);
        Assert.NotEqual(RunProgress.Halted, reporter.Status.Progress);
    }

    [Fact]
    public async Task A_started_refused_stops_sending_for_the_run()
    {
        _site.Answer = request => request.Path.EndsWith("/state", StringComparison.Ordinal)
            ? FakeHandler.Error(422, "too_many_captures")
            : FakeHandler.Default(request);
        var reporter = Reporter();
        reporter.Start();
        await Settle(reporter);
        _lobby.Stage("ss1", 1, 0, "Results");
        await Step(reporter);

        Assert.Equal(RunProgress.Halted, reporter.Status.Progress);
        Assert.Empty(Results());
    }

    [Fact]
    public async Task The_lobby_closing_after_the_last_stage_finishes_at_once()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("ss1", 1, 0);
        _lobby.Stage("ss2", 1, 1);
        _lobby.Stage("ss3", 1, 2, "Results");
        await Step(reporter);
        _lobby.Phase = "Closed";
        await Step(reporter, TimeSpan.FromSeconds(10));

        Assert.Equal(["started", "finished"], States().Select(s => (string?)s["state"]));
    }

    [Fact]
    public async Task The_host_stopping_sends_stopped()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("ss1", 1, 0, "Results");
        await Step(reporter);

        reporter.Stop();
        await Settle(reporter);

        Assert.Equal(["started", "stopped"], States().Select(s => (string?)s["state"]));
        Assert.Equal(1, (int)States()[1]["stagesSent"]!);
    }

    [Fact]
    public async Task The_host_stopping_after_the_last_stage_finishes()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("ss1", 1, 0);
        _lobby.Stage("ss2", 1, 1);
        _lobby.Stage("ss3", 1, 2, "Results");
        await Step(reporter);

        reporter.Stop();
        await Settle(reporter);

        Assert.Equal(["started", "finished"], States().Select(s => (string?)s["state"]));
        Assert.Equal(RunProgress.Finished, reporter.Status.Progress);
    }

    [Fact]
    public async Task Closing_ARTimes_after_the_last_stage_finishes()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("ss1", 1, 0);
        _lobby.Stage("ss2", 1, 1);
        _lobby.Stage("ss3", 1, 2, "Results");
        await Step(reporter);

        await reporter.FlushAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(["started", "finished"], States().Select(s => (string?)s["state"]));
    }

    [Fact]
    public async Task Only_the_launched_calendar_is_reported()
    {
        // the lobby first runs another weekend, then the rally's
        var lobby = new FakeCapture();
        lobby.Calendar(1, "AlsaceWeekendMedium", ("alsaces2munstershort2forward", 0), ("alsaces4saverneshort1forward", 0));
        lobby.Calendar(2, "SwedenWeekendShort", [.. Samples.SwedenStages.Select(s => (s, 0))]);
        var reporter = new RunReporter(_client, LaunchRecord.New(Samples.Rally("r_SWEDEN"), RunRole.Host, SaveMode.Matched, Start),
                                       lobby, Catalog, _clock);
        reporter.Start();

        lobby.Stage("alsace1", 1, 0, "Results");
        reporter.Update();
        await Settle(reporter);
        Assert.Equal("AlsaceWeekendMedium", reporter.Status.OtherCalendar);
        Assert.Equal(RunProgress.Waiting, reporter.Status.Progress);
        Assert.Empty(Results());

        lobby.Stage("sweden1", 2, 0, "Results");
        reporter.Update();
        await Settle(reporter);
        Assert.Null(reporter.Status.OtherCalendar);
        Assert.Single(Results());
        Assert.All(lobby.Asked, group => Assert.Equal(2, group));
        Assert.DoesNotContain(States(), s => (string?)s["state"] == "stopped");
    }

    [Fact]
    public async Task Another_weekend_the_player_adopts_is_sent_as_the_rallys()
    {
        var lobby = new FakeCapture();
        lobby.Calendar(1, "AlsaceWeekendMedium", ("alsaces2munstershort2forward", 0), ("alsaces4saverneshort1forward", 1));
        using var folder = new TempFolder();
        var store = new LaunchStore(folder.Path, new TestProtection());
        var record = LaunchRecord.New(Samples.Rally("r_SWEDEN"), RunRole.Host, SaveMode.Matched, Start);
        var reporter = new RunReporter(_client, record, lobby, Catalog, _clock, store);
        reporter.Start();
        Assert.False(reporter.AdoptOtherCalendar(reporter.OtherStages));   // no other weekend yet

        lobby.Stage("alsace1", 1, 0, "Results");
        await Step(reporter);
        Assert.Empty(Results());
        Assert.Equal([new PlannedStage(0, "alsaces2munstershort2forward"), new PlannedStage(1, "alsaces4saverneshort1forward")],
                     reporter.OtherStages);

        Assert.True(reporter.AdoptOtherCalendar(reporter.OtherStages));
        await Step(reporter);

        var first = Assert.Single(Results());
        Assert.Equal("r_SWEDEN", (string?)JsonNode.Parse(first.Body)!["eventId"]);
        Assert.True(reporter.Status.Adopted);
        Assert.Equal(RunProgress.Running, reporter.Status.Progress);
        Assert.Equal([(true, true), (false, false)], reporter.Stages.Select(s => (s.Ended, s.Sent)));
        Assert.Equal(2, store.Load()!.Adopted!.Count);

        lobby.Stage("alsace2", 1, 1, "Results");
        await Step(reporter);
        await Step(reporter, RunReporter.QuietBeforeFinished);

        Assert.Equal([1, 2], Results().Select(StageCount));
        Assert.Equal(["started", "finished"], States().Select(s => (string?)s["state"]));
        Assert.All(reporter.Stages, s => Assert.True(s.Sent));
    }

    [Theory]
    [InlineData(2, "Results", "finished", 2)]   // the whole weekend was run
    [InlineData(2, "Racing", "stopped", 1)]     // the lobby closed during its last stage, which stays out
    [InlineData(1, "Results", "stopped", 1)]    // it closed after the first one
    public async Task Another_weekend_adopted_once_the_lobby_closed_is_sent(int stages, string phase, string end, int sent)
    {
        var lobby = new FakeCapture();
        lobby.Calendar(1, "AlsaceWeekendMedium", ("alsaces2munstershort2forward", 0), ("alsaces4saverneshort1forward", 1));
        var reporter = new RunReporter(_client, LaunchRecord.New(Samples.Rally("r_SWEDEN"), RunRole.Host, SaveMode.Matched, Start),
                                       lobby, Catalog, _clock);
        reporter.Start();
        lobby.Stage("alsace1", 1, 0, stages == 1 ? phase : "Results");
        await Step(reporter);
        if (stages == 2)
        {
            lobby.Stage("alsace2", 1, 1, phase);
            await Step(reporter);
        }
        lobby.Phase = "Closed";
        await Step(reporter, TimeSpan.FromSeconds(20));
        Assert.Empty(Results());
        Assert.Equal(RunProgress.Waiting, reporter.Status.Progress);

        Assert.True(reporter.AdoptOtherCalendar(reporter.OtherStages));
        await Step(reporter);

        var results = Assert.Single(Results());
        Assert.Equal("r_SWEDEN", (string?)JsonNode.Parse(results.Body)!["eventId"]);
        Assert.Equal(sent, StageCount(results));
        if (end == "stopped")
        {
            // cut before its last stage: an adopted weekend is not taken up, the host stops
            Assert.True(reporter.Status.Interrupted);
            Assert.Null(reporter.Status.ResumeFrom);
            Assert.Single(States());
            reporter.Stop();
            await Settle(reporter);
        }
        // the results before the end of the run
        Assert.Equal(["state", "rally-results", "state"], _site.Seen.Select(r => r.Path.Split('/')[^1]));
        Assert.Equal(["started", end], States().Select(s => (string?)s["state"]));
        Assert.Equal(sent, (int)States()[1]["stagesSent"]!);
    }

    [Fact]
    public async Task Another_weekend_adopted_once_the_lobby_closed_in_its_first_stage_has_nothing_to_send()
    {
        var lobby = new FakeCapture();
        lobby.Calendar(1, "AlsaceWeekendMedium", ("alsaces2munstershort2forward", 0), ("alsaces4saverneshort1forward", 1));
        var reporter = new RunReporter(_client, LaunchRecord.New(Samples.Rally("r_SWEDEN"), RunRole.Host, SaveMode.Matched, Start),
                                       lobby, Catalog, _clock);
        reporter.Start();
        lobby.Stage("alsace1", 1, 0);
        await Step(reporter);
        lobby.Phase = "Closed";
        await Step(reporter);

        Assert.True(reporter.AdoptOtherCalendar(reporter.OtherStages));
        await Step(reporter);

        Assert.Empty(Results());
        Assert.Equal(["started", "stopped"], States().Select(s => (string?)s["state"]));
    }

    [Fact]
    public async Task Another_weekend_is_adopted_only_as_the_player_saw_it()
    {
        var lobby = new FakeCapture();
        lobby.Calendar(1, "CustomWeekend", ("alsaces2munstershort2forward", 0));
        var reporter = new RunReporter(_client, LaunchRecord.New(Samples.Rally("r_SWEDEN"), RunRole.Host, SaveMode.Matched, Start),
                                       lobby, Catalog, _clock);
        reporter.Start();
        lobby.Stage("run1", 1, 0, "Results");
        await Step(reporter);
        var shown = reporter.OtherStages;
        Assert.Single(shown);

        // gone from the board: no longer offered
        lobby.Reset();
        await Step(reporter);
        Assert.Null(reporter.Status.OtherCalendar);
        Assert.Empty(reporter.OtherStages);
        Assert.False(reporter.AdoptOtherCalendar(shown));

        // another one came while the player was answering
        lobby.Calendar(1, "CustomWeekend", ("alsaces4saverneshort1forward", 0));
        lobby.Stage("run1", 1, 0, "Results");
        await Step(reporter);
        Assert.False(reporter.AdoptOtherCalendar(shown));
        Assert.True(reporter.AdoptOtherCalendar(reporter.OtherStages));
    }

    [Fact]
    public async Task A_weekend_without_stages_is_not_offered()
    {
        var lobby = new FakeCapture();
        lobby.Calendar(1, "CustomWeekend");
        var reporter = new RunReporter(_client, LaunchRecord.New(Samples.Rally("r_SWEDEN"), RunRole.Host, SaveMode.Matched, Start),
                                       lobby, Catalog, _clock);
        reporter.Start();
        lobby.Stage("run1", 1, 0, "Results");
        await Step(reporter);

        Assert.Null(reporter.Status.OtherCalendar);
        Assert.False(reporter.AdoptOtherCalendar(reporter.OtherStages));
    }

    [Fact]
    public async Task A_stage_numbered_again_after_a_board_reset_is_not_over_before_its_Results()
    {
        var lobby = new FakeCapture();
        lobby.Calendar(1, "AlsaceWeekendMedium", ("alsaces2munstershort2forward", 0), ("alsaces4saverneshort1forward", 1));
        var reporter = new RunReporter(_client, LaunchRecord.New(Samples.Rally("r_SWEDEN"), RunRole.Host, SaveMode.Matched, Start),
                                       lobby, Catalog, _clock);
        reporter.Start();
        lobby.Stage("run1", 1, 0, "Results");
        await Step(reporter);

        // the board is reset and the launched weekend runs, its first column numbered the same
        lobby.Reset();
        lobby.Calendar(1, "SwedenWeekendShort", [.. Samples.SwedenStages.Select(s => (s, 0))]);
        lobby.Stage("run1", 1, 0);
        await Step(reporter);
        Assert.Equal(RunProgress.Running, reporter.Status.Progress);
        Assert.Empty(Results());

        lobby.Phase = "Results";
        await Step(reporter);
        Assert.Single(Results());
    }

    [Fact]
    public async Task A_stage_run_again_after_a_board_reset_is_not_over_when_the_lobby_is_left()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("run1", 1, 0, "Results");
        await Step(reporter);
        Assert.Equal([0], reporter.Record.SentStages);

        // the board is reset and the weekend started again: its first column is numbered the same
        _lobby.Reset();
        _lobby.Calendar(1, "SwedenWeekendShort", [.. Samples.SwedenStages.Select(s => (s, 0))]);
        _lobby.Stage("run1", 1, 0);
        await Step(reporter);
        _lobby.Connected = false;
        await Step(reporter);
        await Step(reporter, RunReporter.LeftAfter);

        Assert.False(reporter.Status.Interrupted);
        Assert.Null(reporter.Status.ResumeFrom);
    }

    [Fact]
    public async Task A_weekend_started_again_during_its_first_stage_sends_nothing_and_goes_on()
    {
        var reporter = Reporter();
        reporter.Start();
        _lobby.Stage("ss1", 1, 0);
        await Step(reporter);

        _lobby.Calendar(2, "SwedenWeekendShort", [.. Samples.SwedenStages.Select(s => (s, 0))]);
        _lobby.Stage("ss1-restart", 2, 0);
        await Step(reporter);

        Assert.Empty(Results());
        Assert.Equal(["started"], States().Select(s => (string?)s["state"]));
        Assert.Equal(RunProgress.Running, reporter.Status.Progress);
    }

    [Fact]
    public async Task An_adopted_weekend_is_followed_again_after_a_restart()
    {
        var lobby = new FakeCapture();
        lobby.Calendar(1, "AlsaceWeekendMedium", ("alsaces2munstershort2forward", 0), ("alsaces4saverneshort1forward", 1));
        var record = LaunchRecord.New(Samples.Rally("r_SWEDEN"), RunRole.Host, SaveMode.Matched, Start);
        record.Adopted = [new PlannedStage(0, "AlsaceS2MunsterShort2Forward"), new PlannedStage(1, "alsaces4saverneshort1forward")];
        var reporter = new RunReporter(_client, record, lobby, Catalog, _clock);
        reporter.Start();

        lobby.Stage("alsace1", 1, 0, "Results");
        await Step(reporter);

        Assert.Single(Results());
        Assert.Null(reporter.Status.OtherCalendar);
        Assert.Equal(2, reporter.Status.StageCount);
    }

    [Fact]
    public async Task A_refused_key_stops_every_send_until_a_new_one()
    {
        var reporter = Reporter();
        bool told = false;
        reporter.KeyRefused += _ => told = true;
        reporter.Start();
        await Settle(reporter);

        _site.Answer = _ => FakeHandler.Error(401, "key_invalid");
        _lobby.Stage("ss1", 1, 0, "Results");
        await Step(reporter);
        Assert.True(told);
        Assert.Equal(RunProgress.Halted, reporter.Status.Progress);
        int seen = _site.Seen.Count;

        _lobby.Stage("ss2", 1, 1, "Results");
        await Step(reporter, TimeSpan.FromMinutes(10));
        Assert.Equal(seen, _site.Seen.Count);

        // a new key: what waits goes, the newest results only
        _site.Answer = FakeHandler.Default;
        reporter.ResumeWithNewKey();
        await Settle(reporter);
        Assert.Equal(2, StageCount(Results()[^1]));
        Assert.Equal(0, reporter.Status.Pending);
    }

    [Fact]
    public async Task A_failed_send_is_retried_later_with_the_same_idempotency_key()
    {
        var reporter = Reporter();
        reporter.Start();
        await Settle(reporter);

        _site.Answer = _ =>
        {
            var answer = FakeHandler.Error(503, "down");
            answer.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
            return answer;
        };
        _lobby.Stage("ss1", 1, 0, "Results");
        await Step(reporter);
        Assert.Single(Results());
        Assert.Equal(SiteErrorKind.Server, reporter.Status.LastError!.Kind);

        // the site said 30 s: not before
        await Step(reporter, TimeSpan.FromSeconds(10));
        Assert.Single(Results());

        _site.Answer = FakeHandler.Default;
        await Step(reporter, TimeSpan.FromSeconds(21));
        Assert.Equal(2, Results().Count);
        Assert.Equal(Results()[0].Header("Idempotency-Key"), Results()[1].Header("Idempotency-Key"));
        Assert.Equal(Results()[0].Body, Results()[1].Body);
        Assert.Null(reporter.Status.LastError);
    }

    [Fact]
    public async Task Newer_results_replace_those_still_waiting()
    {
        var reporter = Reporter();
        reporter.Start();
        await Settle(reporter);

        _site.Answer = _ => FakeHandler.Error(500, "down");
        _lobby.Stage("ss1", 1, 0, "Results");
        await Step(reporter);
        _lobby.Stage("ss2", 1, 1, "Results");
        await Step(reporter, TimeSpan.FromSeconds(1));   // within the delay: nothing sent
        Assert.Single(Results());
        Assert.Equal(1, reporter.Status.Pending);

        _site.Answer = FakeHandler.Default;
        await Step(reporter, TimeSpan.FromMinutes(1));
        Assert.Equal(2, Results().Count);
        Assert.Equal(2, StageCount(Results()[1]));
        Assert.NotEqual(Results()[0].Header("Idempotency-Key"), Results()[1].Header("Idempotency-Key"));
        Assert.Equal(0, reporter.Status.Pending);
    }

    [Theory]
    [InlineData(302)]
    [InlineData(403)]
    [InlineData(413)]
    [InlineData(422)]
    public async Task A_refusal_from_in_between_keeps_the_results_and_sends_them_again(int status)
    {
        var reporter = Reporter();
        reporter.Start();
        await Settle(reporter);

        // a page of Cloudflare or of a proxy, not an answer of the site: the run goes on
        _site.Answer = _ => new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent("<html><title>Just a moment...</title></html>", System.Text.Encoding.UTF8, "text/html"),
        };
        _lobby.Stage("ss1", 1, 0, "Results");
        await Step(reporter);
        Assert.Single(Results());
        Assert.NotEqual(RunProgress.Halted, reporter.Status.Progress);
        Assert.Equal(1, reporter.Status.Pending);

        _site.Answer = FakeHandler.Default;
        await Step(reporter, TimeSpan.FromSeconds(10));
        Assert.Equal(2, Results().Count);
        Assert.Equal(0, reporter.Status.Pending);
    }

    [Fact]
    public async Task A_send_that_never_goes_can_be_given_up()
    {
        using var folder = new TempFolder();
        var store = new LaunchStore(folder.Path, new TestProtection());
        var reporter = Reporter(store: store);
        reporter.Start();
        await Settle(reporter);
        Assert.False(reporter.GiveUp());   // still running
        _site.Answer = _ => new HttpResponseMessage(HttpStatusCode.BadGateway);
        _lobby.Stage("ss1", 1, 0, "Results");
        await Step(reporter);
        reporter.Stop();
        await Step(reporter, TimeSpan.FromMinutes(10));
        Assert.Equal(2, reporter.Status.Pending);
        Assert.NotNull(store.Load());

        Assert.True(reporter.GiveUp());

        Assert.Equal(0, reporter.Status.Pending);
        Assert.Null(store.Load());
        int seen = _site.Seen.Count;
        await Step(reporter, TimeSpan.FromHours(1));
        Assert.Equal(seen, _site.Seen.Count);
    }

    [Fact]
    public async Task A_send_in_flight_when_given_up_leaves_the_next_launch_alone()
    {
        using var folder = new TempFolder();
        var store = new LaunchStore(folder.Path, new TestProtection());
        var reporter = Reporter(store: store);
        reporter.Start();
        await Settle(reporter);
        using var answered = new ManualResetEventSlim();
        _site.Answer = _ =>
        {
            answered.Wait(TimeSpan.FromSeconds(10));
            return new HttpResponseMessage(HttpStatusCode.BadGateway);
        };
        reporter.Stop();   // its stopped is in flight

        Assert.True(reporter.GiveUp());
        var next = LaunchRecord.New(Samples.Rally("r_NEXT"), RunRole.Host, SaveMode.Written, Start);
        store.Save(next);
        answered.Set();
        await Settle(reporter);

        Assert.Equal(next.RunId, store.Load()?.RunId);
    }

    [Fact]
    public async Task A_refused_key_can_be_given_up()
    {
        var reporter = Reporter();
        _site.Answer = _ => FakeHandler.Error(401, "key_invalid");
        reporter.Start();
        await Settle(reporter);
        Assert.Equal(RunProgress.Halted, reporter.Status.Progress);

        Assert.True(reporter.GiveUp());
        reporter.ResumeWithNewKey();
        await Step(reporter, TimeSpan.FromMinutes(1));

        Assert.Single(_site.Seen);
        Assert.True(reporter.Record.Done);
    }

    [Fact]
    public async Task A_rally_the_site_closed_halts_the_run()
    {
        var reporter = Reporter();
        _site.Answer = _ => FakeHandler.Error(409, "rally_closed");
        reporter.Start();
        await Settle(reporter);

        Assert.Equal(RunProgress.Halted, reporter.Status.Progress);
        _lobby.Stage("ss1", 1, 0, "Results");
        await Step(reporter, TimeSpan.FromMinutes(1));
        Assert.Single(_site.Seen);
    }

    [Fact]
    public async Task An_end_the_site_has_already_counts_as_sent()
    {
        var reporter = Reporter();
        reporter.Start();
        await Settle(reporter);

        // the first stopped reached the site, its answer did not: the next one hears the capture is over
        _site.Answer = request => request.Path.EndsWith("/state", StringComparison.Ordinal)
            ? FakeHandler.Error(409, "rally_closed")
            : FakeHandler.Default(request);
        reporter.Stop();
        await Settle(reporter);

        Assert.Equal(RunProgress.Stopped, reporter.Status.Progress);
        Assert.Equal(0, reporter.Status.Pending);
        Assert.Null(reporter.Status.LastError);
    }

    [Fact]
    public async Task A_cancelled_rally_still_halts_at_the_end()
    {
        var reporter = Reporter();
        reporter.Start();
        await Settle(reporter);

        _site.Answer = request => request.Path.EndsWith("/state", StringComparison.Ordinal)
            ? FakeHandler.Error(409, "rally_cancelled")
            : FakeHandler.Default(request);
        reporter.Stop();
        await Settle(reporter);

        Assert.Equal(SiteErrorKind.Closed, reporter.Status.LastError?.Kind);
    }

    [Fact]
    public async Task A_witness_reports_the_same_way_without_save_nor_live_page()
    {
        var reporter = Reporter(RunRole.Witness);
        reporter.SetLiveUrl("https://words.example.com");
        reporter.Start();
        _lobby.Stage("ss1", 1, 0, "Results");
        await Step(reporter);

        var started = Assert.Single(States());
        Assert.Equal("witness", (string?)started["role"]);
        Assert.False(started.ContainsKey("save"));
        Assert.False(started.ContainsKey("liveUrl"));
        Assert.Equal("witness", (string?)JsonNode.Parse(Assert.Single(Results()).Body)!["role"]);
    }

    [Fact]
    public async Task What_waits_is_kept_and_sent_after_a_restart()
    {
        using var folder = new TempFolder();
        var store = new LaunchStore(folder.Path, new TestProtection());
        var reporter = Reporter(store: store);
        _site.Answer = _ => FakeHandler.Error(502, "down");
        reporter.Start();
        _lobby.Stage("ss1", 1, 0, "Results");
        await Step(reporter);

        var kept = store.Load()!;
        Assert.Equal(reporter.Record.RunId, kept.RunId);
        Assert.Equal(2, kept.Pending.Count);   // started, then the results
        string idempotencyKey = kept.Pending[1].IdempotencyKey!;

        // ARTimes restarts: same run, what waits goes first
        _site.Answer = FakeHandler.Default;
        var resumed = Reporter(store: store, record: kept);
        resumed.Start();
        await Settle(resumed);

        var last = _site.Seen.Skip(1).ToList();
        Assert.Equal(2, last.Count);
        Assert.EndsWith($"/runs/{kept.RunId}/state", last[0].Path);
        Assert.Equal(idempotencyKey, last[1].Header("Idempotency-Key"));

        resumed.Stop();
        await Settle(resumed);
        Assert.Null(store.Load());   // over, and the site has everything
    }

    [Fact]
    public async Task Closing_ARTimes_sends_stopped_once_and_keeps_what_fails()
    {
        using var folder = new TempFolder();
        var store = new LaunchStore(folder.Path, new TestProtection());
        var reporter = Reporter(store: store);
        reporter.Start();
        await Settle(reporter);

        _site.Answer = _ => throw new HttpRequestException("offline");
        await reporter.FlushAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(RunProgress.Stopped, reporter.Status.Progress);
        var kept = store.Load()!;
        Assert.Equal(RunState.Stopped, kept.State);
        Assert.Equal(RunState.Stopped, Assert.Single(kept.Pending).State);
    }

    // ── A classic rally launched without a program (§3.1) ─────────────────────

    // ── Remembered as sent ────────────────────────────────────────────────────

    private async Task RaceAsync(RunReporter reporter)
    {
        reporter.Start();
        for (int i = 0; i < 3; i++)
        {
            _lobby.Stage($"ss{i + 1}", 1, i, "Results");
            await Step(reporter);
        }
    }

    [Theory]
    [InlineData(RunRole.Host)]
    [InlineData(RunRole.Witness)]
    public async Task A_rally_is_remembered_as_sent_once_the_site_has_its_end(RunRole role)
    {
        using var folder = new TempFolder();
        var sent = new SentRallies(folder.Path, _clock);
        var reporter = Reporter(role, new LaunchStore(folder.Path, new TestProtection()), sent: sent);
        await RaceAsync(reporter);
        Assert.Null(sent.SentAt("r_SWEDEN", role, null));   // the calm is awaited

        await Step(reporter, TimeSpan.FromMinutes(3));

        Assert.Equal(RunProgress.Finished, reporter.Status.Progress);
        Assert.Equal(_clock.GetUtcNow(), sent.SentAt("r_SWEDEN", role, null));
    }

    [Fact]
    public async Task A_rally_stopped_before_its_end_is_not_remembered_as_sent()
    {
        using var folder = new TempFolder();
        var sent = new SentRallies(folder.Path, _clock);
        var reporter = Reporter(store: new LaunchStore(folder.Path, new TestProtection()), sent: sent);
        reporter.Start();
        _lobby.Stage("ss1", 1, 0, "Results");
        await Step(reporter);
        reporter.Stop();
        await Settle(reporter);

        Assert.Equal(1, reporter.Status.StagesSent);
        Assert.Null(sent.SentAt("r_SWEDEN", RunRole.Host, null));
    }

    [Fact]
    public async Task A_rally_whose_last_results_were_refused_is_not_remembered_as_sent()
    {
        using var folder = new TempFolder();
        var sent = new SentRallies(folder.Path, _clock);
        var reporter = Reporter(store: new LaunchStore(folder.Path, new TestProtection()), sent: sent);
        _site.Answer = request => request.Path.EndsWith("/rally-results", StringComparison.Ordinal) && StageCount(request) == 3
            ? FakeHandler.Json(HttpStatusCode.UnprocessableEntity, """{"code":"invalid_content","error":"refused"}""")
            : FakeHandler.Default(request);
        await RaceAsync(reporter);
        await Step(reporter, TimeSpan.FromMinutes(3));

        Assert.Equal(RunProgress.Finished, reporter.Status.Progress);
        Assert.Equal(0, reporter.Status.Pending);
        Assert.Null(sent.SentAt("r_SWEDEN", RunRole.Host, null));
    }

    [Fact]
    public async Task An_end_sent_after_a_restart_is_remembered_too()
    {
        using var folder = new TempFolder();
        var store = new LaunchStore(folder.Path, new TestProtection());
        var reporter = Reporter(store: store);
        await RaceAsync(reporter);
        _site.Answer = _ => throw new HttpRequestException("offline");
        await reporter.FlushAsync(TimeSpan.FromSeconds(5));

        _site.Answer = FakeHandler.Default;
        var sent = new SentRallies(folder.Path, _clock);
        await Step(Reporter(record: store.Load(), store: store, sent: sent), TimeSpan.FromMinutes(5));

        Assert.Null(store.Load());
        Assert.NotNull(sent.SentAt("r_SWEDEN", RunRole.Host, null));
    }

    [Fact]
    public async Task A_rally_sent_by_hand_is_remembered_as_sent()
    {
        using var folder = new TempFolder();
        var sent = new SentRallies(folder.Path, _clock);
        var reporter = ByHandReporter(new LaunchStore(folder.Path, new TestProtection()), sent);
        reporter.Start();
        reporter.ResultsSentByHand(2);
        await Settle(reporter);

        Assert.NotNull(sent.SentAt("r_FREE", RunRole.Host, null));
    }

    private RunReporter ByHandReporter(LaunchStore? store = null, SentRallies? sent = null)
        => Reporter(record: LaunchRecord.New(Samples.Rally("r_FREE", program: Samples.NoProgram()), RunRole.Host, null, Start),
                    store: store, sent: sent);

    [Fact]
    public async Task A_rally_launched_by_hand_says_when_the_lobby_opened_too()
    {
        var reporter = ByHandReporter();
        reporter.Start();
        _lobby.Server = "203.0.113.5:31404";
        await Step(reporter, TimeSpan.FromMinutes(2));

        Assert.Equal("2026-12-03T20:02:00.000Z", LobbyAt(States()[^1]));
    }

    [Fact]
    public async Task A_rally_launched_by_hand_is_started_then_finished_once_its_results_are_taken()
    {
        using var folder = new TempFolder();
        var store = new LaunchStore(folder.Path, new TestProtection());
        var reporter = ByHandReporter(store);
        reporter.Start();
        await Settle(reporter);

        var started = Assert.Single(States());
        Assert.Equal("started", (string?)started["state"]);
        Assert.Equal("host", (string?)started["role"]);
        Assert.False(started.ContainsKey("save"));   // nothing written
        Assert.True(reporter.Status.ByHand);

        // the lobby races a weekend set in the game: nothing goes on its own, and no
        // other calendar is said, the rally has none
        _lobby.Stage("ss1", 1, 0, "Results");
        _lobby.Stage("ss2", 1, 1, "Results");
        await Step(reporter);
        _lobby.Phase = "Closed";
        await Step(reporter, TimeSpan.FromMinutes(5));
        Assert.Empty(Results());
        Assert.Empty(_lobby.Asked);
        Assert.Equal(RunProgress.Waiting, reporter.Status.Progress);
        Assert.Null(reporter.Status.OtherCalendar);
        Assert.Single(States());

        // sent by hand from Live and taken by the site: finished, with its stages
        reporter.ResultsSentByHand(2);
        await Settle(reporter);
        Assert.Equal(["started", "finished"], States().Select(s => (string?)s["state"]));
        Assert.Equal(2, (int)States()[1]["stagesSent"]!);
        Assert.Equal(RunProgress.Finished, reporter.Status.Progress);
        Assert.Equal(2, reporter.Status.StagesSent);
        Assert.Null(store.Load());   // over, and the site has everything

        // once over, nothing more
        reporter.ResultsSentByHand(3);
        reporter.Stop();
        await Settle(reporter);
        Assert.Equal(2, States().Count);
    }

    [Fact]
    public async Task A_rally_launched_by_hand_stopped_before_its_send_is_stopped()
    {
        var reporter = ByHandReporter();
        reporter.Start();
        await Settle(reporter);

        reporter.Stop();
        await Settle(reporter);
        reporter.ResultsSentByHand(2);   // too late: the rally is over
        await Settle(reporter);

        Assert.Equal(["started", "stopped"], States().Select(s => (string?)s["state"]));
        Assert.Equal(RunProgress.Stopped, reporter.Status.Progress);
    }

    [Fact]
    public async Task A_rally_with_a_program_is_not_ended_by_a_send_by_hand()
    {
        var reporter = Reporter();
        reporter.Start();
        await Settle(reporter);

        reporter.ResultsSentByHand(3);
        await Settle(reporter);

        Assert.Single(States());
        Assert.False(reporter.Status.ByHand);
        Assert.Equal(RunProgress.Waiting, reporter.Status.Progress);
    }

    // ── The live page (§5 bis) ────────────────────────────────────────────────

    [Fact]
    public async Task The_live_state_goes_to_the_site_that_serves_the_page()
    {
        ServeLivePage();
        string state = """{"rows":1}""";
        var reporter = Reporter(liveState: () => state);
        reporter.SetLiveUrl("https://words.example.com");
        reporter.Start();
        await Settle(reporter);

        // the site serves the page: the tunnel stays unsaid
        var started = Assert.Single(States());
        Assert.Null(started["liveUrl"]);
        Assert.Equal(new Uri(LivePage), reporter.Status.LivePage);
        Assert.False(reporter.Status.TunnelWanted);

        await Step(reporter);
        var sent = Assert.Single(Live());
        Assert.Equal(HttpMethod.Put, sent.Method);
        Assert.Equal($"/api/import/rallies/r_SWEDEN/runs/{reporter.Record.RunId}/live", sent.Path);
        Assert.Equal("1", sent.Header("X-Live-Page-Version"));
        Assert.Equal("gzip", sent.Header("Content-Encoding"));
        Assert.Equal(state, sent.Body);

        // a new state within the second waits for it to pass
        state = """{"rows":2}""";
        await Step(reporter);
        Assert.Single(Live());
        await Step(reporter, TimeSpan.FromSeconds(1));
        Assert.Equal(["""{"rows":1}""", """{"rows":2}"""], Live().Select(r => r.Body));

        // the same state: nothing for a while, then again (the site may have restarted)
        await Step(reporter, TimeSpan.FromSeconds(5));
        Assert.Equal(2, Live().Count);
        await Step(reporter, RunReporter.LiveRefresh);
        Assert.Equal(3, Live().Count);
        Assert.Equal("""{"rows":2}""", Live()[^1].Body);

        // a new tunnel address is not the site's business while it serves the page
        reporter.SetLiveUrl("https://other.example.com");
        await Settle(reporter);
        Assert.Single(States());

        // the end: the state goes no more
        reporter.Stop();
        await Settle(reporter);
        state = """{"rows":3}""";
        await Step(reporter, RunReporter.LiveRefresh);
        Assert.Equal(3, Live().Count);
        Assert.Null(reporter.Status.LivePage);
        Assert.False(reporter.Status.TunnelWanted);
    }

    [Fact]
    public async Task Without_a_page_on_the_site_the_tunnel_address_goes_with_started()
    {
        var reporter = Reporter(liveState: () => """{"rows":1}""");
        reporter.SetLiveUrl("https://words.example.com");
        Assert.False(reporter.Status.TunnelWanted);   // not before the site answered
        reporter.Start();
        await Settle(reporter);

        // asked first without the tunnel; told once the site said it serves no page
        Assert.Equal([null, "https://words.example.com"], States().Select(s => (string?)s["liveUrl"]));
        Assert.Null(reporter.Status.LivePage);
        Assert.False(reporter.Status.LivePageLost);
        Assert.True(reporter.Status.TunnelWanted);

        await Step(reporter, TimeSpan.FromSeconds(2));
        Assert.Empty(Live());

        // the host publishes again: the site has the new address
        reporter.SetLiveUrl("https://new.example.com");
        await Settle(reporter);
        Assert.Equal("https://new.example.com", (string?)States()[^1]["liveUrl"]);
    }

    [Fact]
    public async Task A_live_state_the_site_refuses_falls_back_to_the_tunnel()
    {
        ServeLivePage(_ => FakeHandler.Error(409, "live_page_outdated"));
        string state = """{"rows":1}""";
        var reporter = Reporter(liveState: () => state);
        reporter.SetLiveUrl("https://words.example.com");
        reporter.Start();
        await Settle(reporter);
        await Step(reporter);

        Assert.Single(Live());
        Assert.Null(reporter.Status.LivePage);
        Assert.True(reporter.Status.LivePageLost);
        Assert.True(reporter.Status.TunnelWanted);
        Assert.Equal(RunProgress.Waiting, reporter.Status.Progress);   // the run itself goes on
        Assert.Equal([null, "https://words.example.com"], States().Select(s => (string?)s["liveUrl"]));

        // and stays on the tunnel, whatever started's answer says next
        state = """{"rows":2}""";
        reporter.SetLiveUrl("https://new.example.com");
        await Step(reporter, TimeSpan.FromSeconds(2));
        Assert.Single(Live());
        Assert.Null(reporter.Status.LivePage);
        Assert.Equal("https://new.example.com", (string?)States()[^1]["liveUrl"]);
    }

    [Fact]
    public async Task A_live_state_that_does_not_reach_the_site_goes_again_later()
    {
        bool down = true;
        ServeLivePage(_ => down ? FakeHandler.Error(503, "down") : new HttpResponseMessage(HttpStatusCode.NoContent));
        string state = """{"rows":1}""";
        var reporter = Reporter(liveState: () => state);
        reporter.Start();
        await Settle(reporter);
        await Step(reporter);
        Assert.Single(Live());

        // not every second: a few seconds later, with the newest state only
        down = false;
        state = """{"rows":2}""";
        await Step(reporter, TimeSpan.FromSeconds(1));
        Assert.Single(Live());
        await Step(reporter, TimeSpan.FromSeconds(4));
        Assert.Equal(2, Live().Count);
        Assert.Equal(state, Live()[^1].Body);
        Assert.Equal(new Uri(LivePage), reporter.Status.LivePage);
    }

    [Fact]
    public async Task A_witness_sends_no_live_state()
    {
        ServeLivePage();
        var reporter = Reporter(RunRole.Witness, liveState: () => """{"rows":1}""");
        reporter.Start();
        await Settle(reporter);
        await Step(reporter, TimeSpan.FromSeconds(2));

        Assert.Empty(Live());
        Assert.Null(reporter.Status.LivePage);
        Assert.False(reporter.Status.TunnelWanted);   // a witness shares nothing
    }
}
