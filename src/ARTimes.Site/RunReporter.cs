using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using ACRLiveTiming.Submission;
using ACRSaveManager.Services;

namespace ARTimes.Site;

/// <summary>Where a launched run is.</summary>
public enum RunProgress
{
    /// <summary>Launched; the lobby has not run a stage of the rally's calendar yet.</summary>
    Waiting,
    /// <summary>The rally's weekend is being raced; results go at the end of each stage.</summary>
    Running,
    /// <summary>The last stage is over: corrections are sent, then finished after 2 minutes of calm.</summary>
    Closing,
    /// <summary>Finished: nothing more is sent for this rally.</summary>
    Finished,
    /// <summary>Stopped before the end (host, closing ARTimes, weekend restarted, lobby closed).</summary>
    Stopped,
    /// <summary>The site refused the run for good (403, 404, 409, 426), or the key (401):
    /// nothing more is sent.</summary>
    Halted,
}

/// <summary>What the screens show of a launched run. <c>TunnelWanted</c>: a host's run
/// in progress that the site said it serves no live page for, or no more, so the page
/// is shared by the tunnel (contract §5 bis). <c>Shrunk</c>: the capture has fewer of
/// the rally's stages than the site already has (the board was reset, reloaded or
/// ungrouped), so nothing is sent until it has them all again; still said once the run
/// is over, as the site then misses its last stages. <c>OtherAccount</c>: the
/// key in use is another account's than the one that launched the rally; nothing is
/// sent until its key is back. <c>Faulted</c>: reading the capture failed (the error is
/// logged); nothing new is sent while it does. <c>ByHand</c>: a classic rally launched
/// without a program, whose results are sent by hand from Live. <c>Interrupted</c>: the
/// lobby was left before the last stage, after one at least (closed, or its server silent
/// for <see cref="RunReporter.LeftAfter"/>), and no stage ran since: the stages left may
/// still be run in a weekend of their own (<c>ResumeFrom</c>), or the host stops.
/// <c>ResumeFrom</c>: while interrupted, the calendar place of the first stage not over,
/// from which a weekend of the stages left is followed as this rally's;
/// <c>Resumed</c>: how many such weekends took the rally up.</summary>
public sealed record RunStatus(
    RunProgress Progress,
    int StagesEnded,
    int StageCount,
    int StagesSent,
    int Pending,
    string? OtherCalendar,
    SiteError? LastError,
    DateTimeOffset? LastSentAt,
    Uri? LivePage = null,
    bool LivePageLost = false,
    bool TunnelWanted = false,
    bool Shrunk = false,
    bool OtherAccount = false,
    bool Faulted = false,
    bool ByHand = false,
    bool Adopted = false,
    bool Interrupted = false,
    int? ResumeFrom = null,
    int Resumed = 0);

/// <summary>A stage of the calendar followed, as Home shows it: <c>Ended</c> once the
/// lobby is past it, <c>Sent</c> once the site has its results.</summary>
public sealed record RunStage(int Index, int Day, string Stage, bool Ended, bool Sent);

/// <summary>
/// Reports a launched run to the site (contract §4 and §5): <c>started</c>, the
/// results of the whole rally at the end of each stage of the launched weekend,
/// <c>finished</c> once the last stage is over and calm, <c>stopped</c> when it
/// ends early. One rally launched is one race: once finished or stopped, nothing
/// more goes for it, whatever the lobby runs next.
///
/// <para>Driven from outside, without timers of its own: <see cref="Update"/> once a
/// second (and after a change of the capture), the clock from a
/// <see cref="TimeProvider"/>. Sends go one at a time, in order, each retried with
/// a growing delay while the network or the site fails (Retry-After honoured); a
/// newer results send replaces one still waiting. What waits is kept in the
/// launch record, so a restart sends it.</para>
///
/// <para>A host's live page (§5 bis): when the site answers <c>started</c> with the
/// page it serves, the state of Live Timing's page goes to it when it changes, once
/// a second at most, outside the queue (only the last state counts), until the run
/// ends. Without that page, or once the site refuses the state, the tunnel's
/// address goes with <c>started</c> instead (<see cref="SetLiveUrl"/>).</para>
///
/// <para>A classic rally launched without a program (<see cref="LaunchRecord.ByHand"/>,
/// contract §3.1): no stage is followed and no results go on their own; the host sends
/// them by hand from Live, and once the site took them
/// (<see cref="ResultsSentByHand"/>), <c>finished</c> follows. <c>started</c>, the
/// live page and <c>stopped</c> are those of any rally launched.</para>
/// </summary>
public sealed class RunReporter
{
    /// <summary>Calm after the last stage before <c>finished</c>: late corrections arrive
    /// minutes after a stage's Results (contract §4).</summary>
    public static readonly TimeSpan QuietBeforeFinished = TimeSpan.FromMinutes(2);

    /// <summary>The live page's state goes at most this often (§5 bis).</summary>
    public static readonly TimeSpan LiveInterval = TimeSpan.FromSeconds(1);

    /// <summary>The capture lost the lobby's server this long: the lobby is left (a server
    /// that goes down sends no Closed). Longer than a loading screen's silence.</summary>
    public static readonly TimeSpan LeftAfter = TimeSpan.FromSeconds(30);

    /// <summary>An unchanged state goes again this often: the site keeps it in memory
    /// only, and a restart of the site during a pause would leave the page empty.</summary>
    public static readonly TimeSpan LiveRefresh = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LastRetry = TimeSpan.FromMinutes(5);

    // Lobby phases, as Live Timing's engine names them.
    private const string RacingPhase = "Racing";
    private const string ResultsPhase = "Results";
    private const string ClosedPhase = "Closed";

    private readonly SiteClient _client;
    private readonly LaunchRecord _record;
    private readonly ICaptureSource _capture;
    private readonly GameCatalog _catalog;
    private readonly TimeProvider _time;
    private readonly LaunchStore? _store;
    private readonly SentRallies? _sent;
    private List<(int Day, string Stage)> _planned;
    private readonly Func<string?>? _liveState;
    private readonly Func<string?>? _account;
    private readonly bool _byHand;            // launched without a program: results by hand

    private readonly Lock _gate = new();
    private readonly List<PendingSend> _queue;
    private readonly HashSet<string> _ended = [];
    private int? _group;                      // the rally group of the launched weekend
    // weekends of the launched calendar the host started again in the same lobby before any
    // stage was over: the next one is followed instead
    private readonly HashSet<int> _droppedGroups = [];
    // the launched weekend, then each one that took it up after a cut (the server went
    // down): its rally group and the calendar place of its first stage
    private List<(int Group, int From)> _segments = [];
    private readonly HashSet<int> _resumesLogged = [];
    private int? _resumeFrom;                 // the first place not over, while a weekend of the stages left is awaited
    private bool _interrupted;                // the lobby left before the last stage, after one at least
    private DateTimeOffset? _lostSince;       // the capture lost the lobby's server
    private int? _leftWith;                   // the lobby was left with this many stages on the board
    private DateTimeOffset? _lobbyLostSince;  // the capture lost the lobby's server (any run, stages or not)
    private bool _lobbyLeft;                  // the lobby was left: another server is another lobby
    private bool _lobbyHeard;                 // a lobby's server was heard since this reporter began
    private bool _interruptedLogged;
    private string? _otherCalendar;
    private int? _otherGroup;                 // the rally group of the other calendar the lobby runs
    private List<(int Day, string Stage)> _otherPlanned = [];
    private readonly HashSet<int> _endedStages = [];   // calendar places of the stages over
    private readonly HashSet<string> _atResults = [];  // the stages seen at their Results, of any weekend
    private string? _lastFingerprint;         // of the results last queued
    private DateTimeOffset? _quietSince;      // the last stage is over: calm since
    private RunState? _end;                   // finished or stopped, decided
    private bool _halted;
    private bool _keyRefused;
    private bool _givenUp;                    // the player dropped what waited: the record is no longer ours
    private bool _begun;                      // Start was called: a new live page resends started
    private bool _shrunk;                     // the capture lost stages the site already has
    private bool _otherAccount;               // the key in use is another account's
    private bool _faulted;                    // the last read of the capture failed
    private readonly HashSet<string> _otherCalendarsLogged = [];
    private bool _shrunkLogged;
    private bool _otherAccountLogged;

    private PendingSend? _sending;
    private Task _inFlight = Task.CompletedTask;
    private DateTimeOffset _nextAttempt;
    private int _attempts;
    private SiteError? _lastError;
    private DateTimeOffset? _lastSentAt;
    private RunStatus? _shown;

    // the live page the site serves (§5 bis): known once a started was answered
    private bool _liveKnown;
    private Uri? _livePage;
    private bool _liveLost;                   // the site took the page back: the tunnel, if any, for good
    private bool _liveSending;
    private string? _liveSent;                // the state the site has
    private DateTimeOffset _liveSentAt;
    private DateTimeOffset _liveNext;
    private Task _liveFlight = Task.CompletedTask;

    /// <param name="client">The site, with the account key in use.</param>
    /// <param name="record">The launch, new or read back after a restart (its waiting
    /// sends go first).</param>
    /// <param name="capture">The capture to follow: <see cref="EngineCaptureSource"/>.</param>
    /// <param name="catalog">Names the launched calendar's stages as the game sends them.</param>
    /// <param name="time">The clock; the system's by default.</param>
    /// <param name="store">Where the record is kept up to date; cleared once the run is over
    /// and the site has everything.</param>
    /// <param name="liveState">The state of Live Timing's page, as its /state serves it
    /// (privacy settings applied): a host's, for the live page the site may serve. Null:
    /// no live page on the site, the tunnel's address only.</param>
    /// <param name="account">The username of the key in use, once the site named it: sends
    /// wait while it is another than the record's (<see cref="LaunchRecord.Account"/>).</param>
    /// <param name="sent">Where a rally sent to its end is remembered.</param>
    public RunReporter(SiteClient client, LaunchRecord record, ICaptureSource capture, GameCatalog catalog,
                       TimeProvider? time = null, LaunchStore? store = null, Func<string?>? liveState = null,
                       Func<string?>? account = null, SentRallies? sent = null)
    {
        _sent = sent;
        _account = account;
        _client = client;
        _record = record;
        _capture = capture;
        _catalog = catalog;
        _time = time ?? TimeProvider.System;
        _store = store;
        _planned = record.Adopted is { Count: > 0 } adopted
            ? [.. adopted.Select(s => (s.Day, RallyProgram.StageKey(s.Stage, catalog)))]
            : Planned(record);
        _byHand = record.ByHand;
        _liveState = record.Role == RunRole.Host ? liveState : null;
        _liveKnown = _liveState is null;   // nothing to learn: the tunnel's address goes at once
        _queue = [.. record.Pending];
        if (record.State != RunState.Started) _end = record.State;
        Log($"Rally {record.RallyId} \"{record.Name}\"{(record.Ranked ? ", Ranked" : "")}: {record.Role}, launched "
            + $"{record.LaunchedAt:yyyy-MM-dd HH:mm:ss} UTC as {record.Account ?? "?"}; {_planned.Count} stage(s) planned"
            + $"{(_byHand ? ", results by hand" : "")}{(record.Adopted is { Count: > 0 } ? ", another calendar adopted" : "")}, save {record.Save?.ToString() ?? "untouched"}; state {record.State}, "
            + $"{record.StagesSent} stage(s) sent, {_queue.Count} send(s) waiting");
    }

    // The journal's line of this run.
    private void Log(string message, LogLevel level = LogLevel.Info)
    {
        string text = $"Run {_record.RunId}: {message}";
        if (level == LogLevel.Info) AppLog.Info("rally", text);
        else if (level == LogLevel.Warn) AppLog.Warn("rally", text);
        else AppLog.Error("rally", text);
    }

    public LaunchRecord Record => _record;

    /// <summary>Raised when <see cref="Status"/> changes, on any thread.</summary>
    public event Action<RunStatus>? Changed;

    /// <summary>The site refused the key in use (401), with its error: the caller erases
    /// it and asks for a new one, then calls <see cref="ResumeWithNewKey"/>. Raised on any
    /// thread.</summary>
    public event Action<SiteError>? KeyRefused;

    /// <summary>Something failed that only a log can tell: reading the capture, or keeping
    /// the record. Raised on any thread; the run goes on.</summary>
    public event Action<string, Exception>? Faulted;

    public RunStatus Status
    {
        get { lock (_gate) return StatusLocked(); }
    }

    /// <summary>The stages of the calendar followed, in order.</summary>
    public IReadOnlyList<RunStage> Stages
    {
        get
        {
            lock (_gate)
                return [.. _planned.Select((p, i) => new RunStage(i, p.Day, p.Stage, _endedStages.Contains(i),
                                                                  _record.SentStages.Contains(i)))];
        }
    }

    /// <summary>The stages of the other calendar the lobby runs while the launched one is
    /// awaited (<see cref="RunStatus.OtherCalendar"/>); empty when none.</summary>
    public IReadOnlyList<PlannedStage> OtherStages
    {
        get
        {
            lock (_gate)
                return _group is null ? [.. _otherPlanned.Select(p => new PlannedStage(p.Day, p.Stage))] : [];
        }
    }

    /// <summary>
    /// The host (or a witness) chooses to send the other weekend the lobby runs as this
    /// rally's: it is followed from now on as the launched one would be, and kept in
    /// the record. The site compares a Ranked's with the program (it goes to review).
    /// <paramref name="shown"/>: the stages the player agreed to, from <see cref="OtherStages"/>.
    /// False when the lobby runs them no more, or the run is over.
    /// </summary>
    public bool AdoptOtherCalendar(IReadOnlyList<PlannedStage> shown)
    {
        lock (_gate)
        {
            if (_group is not null || _otherGroup is null || _end is not null || _halted || _byHand) return false;
            if (!shown.SequenceEqual(_otherPlanned.Select(p => new PlannedStage(p.Day, p.Stage)))) return false;
            Log($"The player sends the lobby's other calendar ({_otherCalendar}: "
                + $"{string.Join(", ", _otherPlanned.Select(p => $"day {p.Day} {p.Stage}"))}) as this rally's; "
                + $"launched: {string.Join(", ", _planned.Select(p => $"day {p.Day} {p.Stage}"))}", LogLevel.Warn);
            _planned = _otherPlanned;
            _record.Adopted = [.. _planned.Select(p => new PlannedStage(p.Day, p.Stage))];
            _group = _otherGroup;
            _otherGroup = null;
            _otherCalendar = null;
            Persist();
        }
        Raise();   // the next update follows it
        return true;
    }

    /// <summary>
    /// The rally changed on the site since it was launched (another <c>updatedAt</c>) and
    /// its weekend can still be taken again: no stage of it run, nor another calendar
    /// adopted, nor results by hand. The program of <paramref name="rally"/> must have stages.
    /// </summary>
    public bool ChangedOnSite(SiteRally rally)
    {
        lock (_gate)
            if (rally.Id != _record.RallyId || rally.UpdatedAt == _record.UpdatedAt || !BeforeFirstStageLocked()) return false;
        return RallyProgram.HasStages(JsonNode.Parse(rally.RallyJson) as JsonObject);
    }

    // Caller holds _gate.
    private bool BeforeFirstStageLocked()
        => _end is null && !_byHand && _group is null && _record.Adopted is null
           && _endedStages.Count == 0 && _record.StagesSent == 0;

    /// <summary>
    /// Takes the rally as the site has it now, before its first stage (contract §3: the
    /// weekend is written again when <c>updatedAt</c> changes before the start): its program
    /// is the one followed from now on. <paramref name="save"/>: how a host's game got it
    /// again; null keeps the record's (a witness writes nothing). False when it came too late,
    /// or the new program has no stage.
    /// </summary>
    public bool TakeRally(SiteRally rally, SaveMode? save)
    {
        if (JsonNode.Parse(rally.RallyJson) is not JsonObject program || !RallyProgram.HasStages(program)) return false;
        lock (_gate)
        {
            if (rally.Id != _record.RallyId || !BeforeFirstStageLocked()) return false;
            var before = _planned;
            _record.Rally = program;
            _record.UpdatedAt = rally.UpdatedAt;
            _record.Name = rally.Name;
            _record.Championship = rally.Championship?.Name;
            _record.SiteUrl = rally.Url?.AbsoluteUri;
            if (_record.Role == RunRole.Host && save is not null) _record.Save = save;
            _planned = Planned(_record);
            // the calendar the lobby runs is judged again against the new program
            _otherCalendar = null;
            _otherGroup = null;
            _otherPlanned = [];
            _otherCalendarsLogged.Clear();
            Log($"The rally changed on the site (updated {rally.UpdatedAt:yyyy-MM-dd HH:mm:ss} UTC): its program is taken again, "
                + $"save {_record.Save?.ToString() ?? "untouched"}; was: {string.Join(", ", before.Select(p => $"day {p.Day} {p.Stage}"))}; "
                + $"now: {string.Join(", ", _planned.Select(p => $"day {p.Day} {p.Stage}"))}", LogLevel.Warn);
            Persist();
        }
        Raise();
        return true;
    }

    /// <summary>Sends <c>started</c>: at launch, and again when the run resumes after a
    /// restart of ARTimes (same runId).</summary>
    public void Start()
    {
        lock (_gate)
        {
            _begun = true;
            if (_end is null && !_halted) QueueState(RunState.Started, replace: true);
            PumpLocked();
        }
        Raise();
    }

    /// <summary>The address of the live page (a host's tunnel): given before
    /// <see cref="Start"/>, it goes with the first <c>started</c>; after, <c>started</c>
    /// is sent again. Anything but an https address counts as none.</summary>
    public void SetLiveUrl(string? url)
    {
        if (!(Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)) url = null;
        lock (_gate)
        {
            if (_record.Role != RunRole.Host || url == _record.LiveUrl) return;
            _record.LiveUrl = url;
            // the site learns the tunnel only when it serves no page of its own
            if (_begun && _end is null && !_halted && _liveKnown && _livePage is null)
                QueueState(RunState.Started, replace: true);
            Persist();
            PumpLocked();
        }
        Raise();
    }

    /// <summary>Reads the capture and sends what is due: once a second, and after a change.</summary>
    public void Update()
    {
        Exception? fault = null;
        lock (_gate)
        {
            // first: the state of a stage that ends the race still goes before the end
            PumpLiveLocked();
            // a refused key stops the sends, not the capture: the newest results wait for a new key
            if (_end is null && (!_halted || _keyRefused))
            {
                try
                {
                    var view = _capture.Read();
                    NoteLobby(view);
                    if (!_byHand) Follow(view);
                    _faulted = false;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // said once, until a read succeeds again
                    if (!_faulted) fault = ex;
                    _faulted = true;
                }
            }
            PumpLocked();
        }
        if (fault is not null) Faulted?.Invoke("Reading the capture", fault);
        Raise();
    }

    /// <summary>The host stops the run before its end: <c>stopped</c>.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            // after the last stage's Results the race is whole: only the calm was awaited
            if (_end is null && !_halted)
                End(_quietSince is null && !_record.LastStageEnded ? RunState.Stopped : RunState.Finished,
                    "stopped by the player, or ARTimes closes");
            PumpLocked();
        }
        Raise();
    }

    /// <summary>
    /// The results of a rally launched without a program, sent by hand from Live,
    /// were taken by the site: the rally is over, and <c>finished</c> goes with the
    /// <paramref name="stages"/> sent. Nothing for any other run, or one already over.
    /// </summary>
    public void ResultsSentByHand(int stages)
    {
        lock (_gate)
        {
            if (!_byHand || _end is not null || _halted) return;
            _record.StagesSent = stages;
            _lastSentAt = _time.GetUtcNow();
            End(RunState.Finished, $"results of {stages} stage(s) sent by hand from Live");
            PumpLocked();
        }
        Raise();
    }

    /// <summary>
    /// ARTimes closes: <c>stopped</c> unless the run is over (<c>finished</c> once the
    /// last stage reached its Results), then each waiting send
    /// is tried once, delays aside, within <paramref name="timeout"/>. What the site
    /// did not take stays in the launch record for the next start.
    /// </summary>
    public async Task FlushAsync(TimeSpan timeout)
    {
        Stop();
        using var deadline = new CancellationTokenSource(timeout);
        var tried = new HashSet<PendingSend>();
        while (true)
        {
            Task wait;
            lock (_gate)
            {
                if (_queue.Count == 0 || _halted) break;
                if (_sending is null)
                {
                    // once each: a send that failed again stays in the record for the next start
                    if (!tried.Add(_queue[0])) break;
                    _nextAttempt = _time.GetUtcNow();
                    PumpLocked();
                }
                wait = _inFlight;
            }
            try { await wait.WaitAsync(deadline.Token); }
            catch (OperationCanceledException) { break; }
        }
        lock (_gate)
            Log(_queue.Count == 0 ? "Closing: nothing left to send"
                : $"Closing: {_queue.Count} send(s) kept for the next start{(_halted ? " (sending halted)" : "")}");
        Raise();
    }

    /// <summary>A new key was saved after a 401: sending goes on where it stopped.</summary>
    public void ResumeWithNewKey()
    {
        lock (_gate)
        {
            if (!_keyRefused) return;
            Log("New key: the sends go on");
            _keyRefused = false;
            _halted = false;
            _nextAttempt = _time.GetUtcNow();
            PumpLocked();
        }
        Raise();
    }

    /// <summary>
    /// The player gives up what the site has not taken of a run over, or halted by a
    /// refused key: nothing more goes, and the launch record is cleared, which lets
    /// another rally be launched. False while the run goes on.
    /// </summary>
    public bool GiveUp()
    {
        lock (_gate)
        {
            if (_end is null && !_halted) return false;
            if (_givenUp) return true;
            Log($"Given up by the player: {(_queue.Count == 0 ? "nothing waited" : string.Join(", ", _queue.Select(What)))}", LogLevel.Warn);
            _queue.Clear();
            _halted = true;
            _keyRefused = false;
            _end ??= RunState.Stopped;
            _record.State = _end.Value;
            Persist();
            _givenUp = true;
        }
        Raise();
        return true;
    }

    /// <summary>The send in progress, if any: for tests and for a tidy close.</summary>
    public Task WhenIdle()
    {
        lock (_gate) return _inFlight;
    }

    /// <summary>The live state's send in progress, if any: for tests.</summary>
    public Task WhenLiveIdle()
    {
        lock (_gate) return _liveFlight;
    }

    // ── Following the capture ─────────────────────────────────────────────────

    // Caller holds _gate.
    private void Follow(CaptureView view)
    {
        // noted for any weekend: one adopted once the lobby closed has no Results phase left to
        // read. Forgotten with its column, or when it runs: a board reset numbers them again
        _atResults.IntersectWith(view.Stages.Select(s => s.ColumnId));
        if (view.Stages.Count > 0)
        {
            if (view.Phase == ResultsPhase) _atResults.Add(view.Stages[^1].ColumnId);
            else if (view.Phase == RacingPhase) _atResults.Remove(view.Stages[^1].ColumnId);
        }

        // the launched weekend: the first rally group run in the rally's calendar
        if (_group is null)
        {
            // read afresh: another weekend gone from the board is no longer offered
            _otherCalendar = null;
            _otherGroup = null;
            _otherPlanned = [];
            foreach (int group in view.Stages.Where(s => s.Group > 0 && !_droppedGroups.Contains(s.Group)).Select(s => s.Group).Distinct())
            {
                if (view.Calendars.FirstOrDefault(c => c.Group == group) is not { Stages.Count: > 0 } calendar) continue;
                if (IsLaunched(calendar))
                {
                    _group = group;
                    _otherCalendar = null;
                    _otherGroup = null;
                    Log($"The lobby runs the launched calendar (rally group {group}, calendar {calendar.PresetId})");
                    break;
                }
                _otherCalendar = calendar.PresetId;   // the wrong calendar is loaded: the host is told
                _otherGroup = group;
                _otherPlanned = [.. calendar.Stages.Select(s => (s.Day, RallyProgram.StageKey(s.RouteId, _catalog)))];
                if (_otherCalendarsLogged.Add(calendar.PresetId))
                    Log($"The lobby runs another calendar than the launched one (rally group {group}, calendar "
                        + $"{calendar.PresetId}: {string.Join(", ", calendar.Stages.Select(s => $"day {s.Day} {s.RouteId}"))}; "
                        + $"launched: {string.Join(", ", _planned.Select(p => $"day {p.Day} {p.Stage}"))})", LogLevel.Warn);
            }
            if (_group is null)
            {
                FollowWithoutStages(view, movedOn: _otherGroup is not null);
                return;
            }
        }
        // the launched weekend, then each weekend that took it up after a cut: one whose
        // calendar is the stages not over, in their order (contract §4, the server went down)
        var segments = new List<(int Group, int From)> { (_group.Value, 0) };
        bool closed = view.Phase == ClosedPhase;
        var ended = new List<string>();
        bool lastStageEnded = false;
        bool newWeekend = false;
        int? nextGroup = null;   // the rally group of the weekend after the last one followed
        string? cut = null;      // the last stage of the last weekend followed, while not over
        int? lastHad = null;     // its place, when the site has it: it was over when it went
        var over = new HashSet<int>();   // the calendar places over, in the weekends read so far
        void Over(string column, int? place)
        {
            ended.Add(column);
            if (place is not int p) return;
            _endedStages.Add(p);
            over.Add(p);
            lastStageEnded |= p == _planned.Count - 1;
        }
        while (true)
        {
            var (ours, from) = segments[^1];
            int last = -1;
            for (int i = 0; i < view.Stages.Count; i++)
                if (view.Stages[i].Group == ours) last = i;
            if (last < 0)
            {
                FollowWithoutStages(view, movedOn: false);   // the host took the stages out of the group
                return;
            }
            (string Column, int? Place)? lastStage = null;   // over only by its results sent
            for (int i = 0; i <= last; i++)
            {
                var stage = view.Stages[i];
                if (stage.Group != ours) continue;
                int? place = stage.CalendarIndex is int index ? from + index : null;
                // a stage is over at its Results, or once another stage of its weekend has started
                // after it. The last one, cut by the server going down, is not: a weekend of the
                // stages left runs it again, whole (the site has it only if it was over then)
                if (i < last || _atResults.Contains(stage.ColumnId))
                    Over(stage.ColumnId, place);
                else if (i < view.Stages.Count - 1 && place is int sent && _record.SentStages.Contains(sent))
                    lastStage = (stage.ColumnId, place);   // after a restart of ARTimes: sent, so over
                else
                {
                    cut = stage.ColumnId;
                    // the last one on the board, which the site has: ARTimes restarted since its
                    // Results. Run again (a board reset numbers it the same), it is not over
                    if (place is int had && _record.SentStages.Contains(had) && view.Phase != RacingPhase) lastHad = had;
                }
            }

            // the first stage of another rally group after this weekend's: another weekend
            // (the same calendar again is a restart), unless it runs the stages left
            int? next = null;
            for (int i = last + 1; i < view.Stages.Count && next is null; i++)
                if (view.Stages[i].Group > 0 && view.Stages[i].Group != ours) next = view.Stages[i].Group;
            var calendar = next is int other && segments.All(s => s.Group != other)
                ? view.Calendars.FirstOrDefault(c => c.Group == other) : null;
            // a stage sent is over, unless the next weekend runs it again: its place was then
            // sent by that weekend, the stage itself cut
            if (lastStage is { } sentLast)
            {
                if (calendar is null || !TakesUp(calendar, FirstOpen(over))) Over(sentLast.Column, sentLast.Place);
                else cut = sentLast.Column;
            }
            int open = FirstOpen(over);
            if (calendar is not null && !lastStageEnded && open > 0 && TakesUp(calendar, open))
            {
                if (_resumesLogged.Add(calendar.Group))
                    Log($"The lobby takes the rally up again from calendar stage {open} (rally group {calendar.Group}, calendar "
                        + $"{calendar.PresetId}: {string.Join(", ", calendar.Stages.Select(s => $"day {s.Day} {s.RouteId}"))})", LogLevel.Warn);
                segments.Add((calendar.Group, open));
                cut = null;
                lastHad = null;
                continue;
            }
            newWeekend = next is not null;
            nextGroup = next;
            break;
        }
        _segments = segments;
        // kept through a crash: the board read again after a restart may miss the last stage
        lastStageEnded |= _record.LastStageEnded;
        // the stages left start after a stage the site has, though its Results were not seen again
        int firstOpen = FirstOpen(over);
        if (lastHad == firstOpen) firstOpen = FirstOpen([.. over, firstOpen]);
        bool anyOver = over.Count > 0 || lastHad is not null;
        // before any stage is over, nothing went to the site: the rally is not over
        if (_quietSince is null && !anyOver && !lastStageEnded && _record.Adopted is null)
        {
            // the lobby closed (made again, as at a start that went wrong): the board starts
            // anew, as at the launch, and the weekend is awaited again. The stage cut would
            // else stay in the way: while its column is empty, the capture runs the next
            // first stage in it, and the column keeps its rally group
            if (closed && _record.StagesSent == 0)
            {
                Log($"The lobby closed before the first stage was over (rally group {_group}): nothing went to the site, "
                    + "the board starts anew and the weekend is awaited again", LogLevel.Warn);
                _capture.Reset();
                _group = null;
                _segments = [];
                _leftWith = null;
                _lostSince = null;
                // the board numbers its columns and its rally groups again
                _droppedGroups.Clear();
                _resumesLogged.Clear();
                _atResults.Clear();
                _ended.Clear();
                _endedStages.Clear();
                return;
            }
            // the host started the launched calendar again in the same lobby: the new
            // weekend is followed, at once
            if (!closed && nextGroup is int again && view.Calendars.FirstOrDefault(c => c.Group == again) is { } calendarAgain
                && IsLaunched(calendarAgain))
            {
                Log($"The launched calendar started again before the first stage was over (rally group {_group}, then {again}): "
                    + "the new one is followed", LogLevel.Warn);
                _droppedGroups.Add(_group.Value);
                _group = null;
                _segments = [];
                _leftWith = null;
                _lostSince = null;
                Follow(view);
                return;
            }
        }
        _resumeFrom = !lastStageEnded && !_byHand && _record.Adopted is null && firstOpen > 0 && firstOpen < _planned.Count
            ? firstOpen : null;
        if (_quietSince is null && !lastStageEnded && (newWeekend || (closed && !anyOver)))
        {
            // before its last stage: the race was cut short, and the next one is not this rally.
            // The stages over go first when they never went (a weekend adopted once the lobby
            // closed); the one the cut interrupted does not count as over, nor goes with them
            if (StagesOver(view, ended)) QueueResults(cut);
            End(RunState.Stopped, newWeekend ? "the lobby started another weekend before the last stage"
                                             : "the lobby closed before the last stage");
            return;
        }
        // the lobby left before the last stage, after one at least: closed, or its server
        // silent (gone down). The stages left may still be run in a weekend of their own;
        // nothing ends until then, or the host stops. A stage run since is play going on
        var now = _time.GetUtcNow();
        _lostSince = view.Connected ? null : _lostSince ?? now;
        if (_leftWith is int stages && view.Stages.Count > stages) _leftWith = null;
        if (closed || now - _lostSince >= LeftAfter) _leftWith ??= view.Stages.Count;
        _interrupted = _leftWith is not null && !lastStageEnded && anyOver;
        if (_interrupted != _interruptedLogged)
        {
            _interruptedLogged = _interrupted;
            if (_interrupted)
                Log($"The lobby was left before the last stage ({(closed ? "closed" : "its server silent")}): a weekend of "
                    + $"the stages left (from calendar stage {firstOpen}) is followed as this rally's, else the host stops", LogLevel.Warn);
        }
        // the stage the lobby is in goes with the others once it is over, not before
        if (StagesOver(view, ended)) QueueResults(lastStageEnded ? null : cut);
        if (lastStageEnded && _quietSince is null)
        {
            _quietSince = now;
            Log($"Last stage over: finished in {QuietBeforeFinished.TotalMinutes:0} min of calm, or when the lobby closes or moves on");
            // kept: a crash in the calm still finishes the race
            if (!_record.LastStageEnded)
            {
                _record.LastStageEnded = true;
                Persist();
            }
        }
        if (_quietSince is null) return;

        // after the last stage: corrections go at once, finished after the calm, or as
        // soon as the lobby closes or moves on to another weekend
        if (QueueResults()) _quietSince = now;
        FinishOnceCalm(now, newWeekend, closed);
    }

    // Caller holds _gate. The calendar place of the first stage not over (the count when all are).
    private int FirstOpen(HashSet<int> over)
    {
        int place = 0;
        while (place < _planned.Count && over.Contains(place)) place++;
        return place;
    }

    // Caller holds _gate. A weekend whose calendar is the stages of the rally from <from> on,
    // in their order: the rally taken up after a cut. The days are not compared, a weekend
    // without its first days numbers them again.
    private bool TakesUp(CaptureCalendar calendar, int from)
        => calendar.Stages.Count == _planned.Count - from
           && calendar.Stages.Select((s, i) => RallyProgram.StageKey(s.RouteId, _catalog) == _planned[from + i].Stage).All(same => same);

    // Caller holds _gate. A host's lobby opened: the first server heard after the launch,
    // or another one once the lobby was left (closed, or silent LeftAfter), as when the
    // server went down and the host opened a new lobby. The same server heard again (a
    // blank, a restart of ARTimes) is the same lobby; another one without leaving (a relay
    // change) too, unless ARTimes did not hear the lobby since it started.
    private void NoteLobby(CaptureView view)
    {
        if (_record.Role != RunRole.Host) return;
        var now = _time.GetUtcNow();
        _lobbyLostSince = view.Connected ? null : _lobbyLostSince ?? now;
        if (view.Phase == ClosedPhase || now - _lobbyLostSince >= LeftAfter) _lobbyLeft = true;
        if (!view.Connected || view.Server is null) return;

        string server = ServerHash(view.Server);
        // back in the same lobby, still open: it was not left
        if (server == _record.LobbyServer && view.Phase != ClosedPhase) _lobbyLeft = false;
        bool opened = _record.LobbyServer is null
                      || (server != _record.LobbyServer && (_lobbyLeft || !_lobbyHeard));
        _lobbyHeard = true;
        if (!opened) return;
        _lobbyLeft = false;
        bool again = _record.LobbyAt is not null;
        _record.LobbyAt = now;
        _record.LobbyServer = server;
        Log(again ? "Another lobby opened: the site is told when" : "The lobby opened: the site is told when");
        if (_begun && !_halted) QueueState(RunState.Started, replace: true);
        Persist();
    }

    private static string ServerHash(string server)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(server)), 0, 8);

    // Caller holds _gate. The board has none of the rally's stages: wait for them, unless the
    // last one is over already (ARTimes restarted in the calm without its session): no
    // correction can come, and finished still has to go.
    private void FollowWithoutStages(CaptureView view, bool movedOn)
    {
        if (!_record.LastStageEnded) return;
        var now = _time.GetUtcNow();
        _quietSince ??= now;
        FinishOnceCalm(now, movedOn, view.Phase == ClosedPhase);
    }

    // Caller holds _gate, the last stage over.
    private void FinishOnceCalm(DateTimeOffset now, bool movedOn, bool closed)
    {
        if (movedOn || closed || now - _quietSince >= QuietBeforeFinished)
            End(RunState.Finished, movedOn ? "the lobby moved on to another weekend"
                                   : closed ? "the lobby closed" : "the calm after the last stage");
    }

    // Caller holds _gate. Notes the stages over; true when one of them is new.
    private bool StagesOver(CaptureView view, IEnumerable<string> ended)
    {
        bool newlyEnded = false;
        foreach (string id in ended)
        {
            if (!_ended.Add(id)) continue;
            newlyEnded = true;
            var stage = view.Stages.First(s => s.ColumnId == id);
            Log($"Stage over: {id} (calendar stage {stage.CalendarIndex?.ToString() ?? "?"} of {_planned.Count}, lobby phase {view.Phase})");
        }
        return newlyEnded;
    }

    // Caller holds _gate. The results of the whole rally, queued when they changed.
    // <open>: the stage the lobby is still in, or was cut in. Its times are no results yet (a
    // driver on the road would count as having missed it), so it stays out, unless the site
    // has it already: it was over then, and the board is only read again after a restart.
    private bool QueueResults(string? open = null)
    {
        var snapshot = Merge([.. _segments.Select(s => (_capture.Results(s.Group), s.From))]);
        var waiting = _queue.Where(p => p.IsResults).ToList();
        string? leftOut = null;
        if (open is not null && snapshot.Stages.FindIndex(s => s.ColumnId == open) is >= 0 and int at
            && !(snapshot.Stages[at].CalendarIndex is int place
                 && (_record.SentStages.Contains(place) || waiting.Any(p => p.CalendarStages.Contains(place)))))
        {
            leftOut = open;
            LeaveOut(snapshot, at);
        }
        if (snapshot.Stages.Count == 0 || snapshot.Drivers.Count == 0) return false;
        // a stage the site has, or a send waiting holds, missing: the board was reset,
        // reloaded or ungrouped, and these results would replace the whole rally's
        int known = waiting.Select(p => p.Stages).DefaultIfEmpty(0).Max();
        var held = snapshot.Stages.Select(s => s.CalendarIndex).OfType<int>().ToHashSet();
        _shrunk = snapshot.Stages.Count < Math.Max(_record.StagesSent, known)
                  || !_record.SentStages.Concat(waiting.SelectMany(p => p.CalendarStages)).All(held.Contains);
        if (_shrunk)
        {
            if (!_shrunkLogged)
                Log($"Results held back: the board has {snapshot.Stages.Count} stage(s) "
                    + $"({string.Join(", ", held.Order())}), the site has {_record.StagesSent} "
                    + $"({string.Join(", ", _record.SentStages)}); the board was reset, reloaded or ungrouped", LogLevel.Warn);
            _shrunkLogged = true;
            return false;
        }
        _shrunkLogged = false;
        string fingerprint = ResultsEnvelope.Fingerprint(snapshot);
        if (fingerprint == _lastFingerprint) return false;
        _lastFingerprint = fingerprint;

        byte[] body = ResultsEnvelope.Build(snapshot, _record.RallyId, _record.RunId, _record.Role,
                                            _client.AppVersion, _time.GetUtcNow(),
                                            resumedFrom: [.. _segments.Skip(1).Select(s => s.From + 1)]);
        // a newer send replaces one still waiting; the one in flight goes on
        _queue.RemoveAll(p => p.IsResults && p != _sending);
        _queue.Add(new PendingSend
        {
            Body = Encoding.UTF8.GetString(body),
            IdempotencyKey = Guid.NewGuid().ToString(),
            Stages = snapshot.Stages.Count,
            CalendarStages = [.. held.Order()],
        });
        Log(Describe(snapshot, body.Length) + (leftOut is null ? "" : $"\n  left out: {leftOut}, not over"));
        Persist();
        return true;
    }

    /// <summary>
    /// The results of a rally run in several weekends: the launched one, then each one
    /// that took it up after a cut (<paramref name="parts"/>: each weekend's results and
    /// the calendar place of its first stage). Each stage takes its place in the rally's
    /// calendar; one taken up again (the stage the cut interrupted) is left out of the
    /// weekend before; a driver is one line, by SteamID, EOS id or name, with
    /// <c>not_started</c> where he ran nothing. The calendar is the launched weekend's.
    /// One part is returned as it is.
    /// </summary>
    internal static ResultsSnapshot Merge(IReadOnlyList<(ResultsSnapshot Part, int From)> parts)
    {
        if (parts.Count == 1) return parts[0].Part;
        var stages = new List<SnapshotStage>();
        var drivers = new List<SnapshotDriver>();
        var byId = new Dictionary<string, SnapshotDriver>();
        var problems = new List<string>();
        var warnings = new List<string>();
        for (int n = 0; n < parts.Count; n++)
        {
            var (part, from) = parts[n];
            if (n + 1 < parts.Count)
            {
                int until = parts[n + 1].From;
                for (int at = part.Stages.Count - 1; at >= 0; at--)
                    if (part.Stages[at].CalendarIndex is int index && from + index >= until) LeaveOut(part, at);
            }
            int before = stages.Count;
            stages.AddRange(part.Stages.Select(stage => from == 0 ? stage : AtPlace(stage, stage.CalendarIndex + from)));
            foreach (var driver in part.Drivers)
            {
                string id = !string.IsNullOrEmpty(driver.SteamId64) ? "steam:" + driver.SteamId64
                    : !string.IsNullOrEmpty(driver.EosPuid) ? "eos:" + driver.EosPuid
                    : "name:" + driver.UsernameAtRun;
                if (!byId.TryGetValue(id, out var line))
                {
                    line = new SnapshotDriver
                    {
                        SteamId64 = driver.SteamId64,
                        EosPuid = driver.EosPuid,
                        UsernameAtRun = driver.UsernameAtRun,
                        Nation = driver.Nation,
                        NationName = driver.NationName,
                    };
                    byId[id] = line;
                    drivers.Add(line);
                }
                while (line.Cells.Count < before) line.Cells.Add(new SnapshotCell { Status = CellStatus.NotStarted });
                line.Cells.AddRange(driver.Cells.Take(part.Stages.Count));
            }
            foreach (var line in drivers)
                while (line.Cells.Count < stages.Count) line.Cells.Add(new SnapshotCell { Status = CellStatus.NotStarted });
            problems.AddRange(part.Problems);
            warnings.AddRange(part.Warnings);
        }
        var first = parts[0].Part;
        return new ResultsSnapshot
        {
            RunId = first.RunId,
            Group = first.Group,
            GroupName = first.GroupName,
            Calendar = first.Calendar,
            Stages = stages,
            Drivers = drivers,
            Problems = problems,
            Warnings = warnings,
        };
    }

    // A stage of a weekend that took the rally up, at its place in the rally's calendar.
    internal static SnapshotStage AtPlace(SnapshotStage stage, int? place) => new()
    {
        ColumnId = stage.ColumnId,
        Label = stage.Label,
        RouteId = stage.RouteId,
        Name = stage.Name,
        LengthKm = stage.LengthKm,
        StartTimestamp = stage.StartTimestamp,
        StartedAtUtc = stage.StartedAtUtc,
        InGameStartTime = stage.InGameStartTime,
        Weather = stage.Weather,
        CalendarIndex = place,
        Conditions = stage.Conditions,
        Options = stage.Options,
        Forecast = stage.Forecast,
    };

    // Takes the stage at <at> out of a snapshot of the capture (ours: built for this call),
    // with the drivers who ran nothing else and what was said of that stage only.
    private static void LeaveOut(ResultsSnapshot snapshot, int at)
    {
        string label = snapshot.Stages[at].Label;
        snapshot.Stages.RemoveAt(at);
        foreach (var driver in snapshot.Drivers)
            if (at < driver.Cells.Count) driver.Cells.RemoveAt(at);
        snapshot.Drivers.RemoveAll(d => d.Cells.All(c => c.Status == CellStatus.NotStarted));
        if (label.Length > 0)
            snapshot.Problems.RemoveAll(p => p.StartsWith(label + " is still running", StringComparison.Ordinal)
                                             || p.Contains($" — {label}: ", StringComparison.Ordinal));
    }

    // What the journal says of results queued: how many stages and drivers, and how many
    // drivers the site can tell apart (a SteamID), without the ids themselves.
    private static string Describe(ResultsSnapshot snapshot, int bytes)
    {
        var drivers = snapshot.Drivers;
        int steam = drivers.Count(d => !string.IsNullOrEmpty(d.SteamId64));
        int eos = drivers.Count(d => !string.IsNullOrEmpty(d.EosPuid));
        int nation = drivers.Count(d => !string.IsNullOrEmpty(d.Nation));
        int finishes = drivers.Sum(d => d.Cells.Count(c => c.Status == CellStatus.Finished));
        int noCar = drivers.Sum(d => d.Cells.Count(c => c.Status == CellStatus.Finished && string.IsNullOrEmpty(c.CarId)));
        var lines = new List<string>
        {
            $"Results queued ({bytes} B): {snapshot.Stages.Count} stage(s) "
            + $"[{string.Join(", ", snapshot.Stages.Select(s => $"{s.CalendarIndex?.ToString() ?? "?"}:{(s.Label.Length > 0 ? s.Label : s.ColumnId)}"))}], "
            + $"{drivers.Count} driver(s): {steam} with a SteamID, {eos} with an EOS id, {nation} with a nation; "
            + $"{finishes} finish(es), {noCar} without a car",
        };
        lines.AddRange(snapshot.Problems.Select(p => "  problem: " + p));
        lines.AddRange(snapshot.Warnings.Select(w => "  warning: " + w));
        return string.Join("\n", lines);
    }

    // Caller holds _gate.
    private void QueueState(RunState state, bool replace)
    {
        // the same state still waiting is sent once, in its place, with what is known then
        var waiting = replace ? _queue.FirstOrDefault(p => p.State == state && p != _sending) : null;
        if (waiting is not null) waiting.At = _time.GetUtcNow();
        else _queue.Add(new PendingSend { State = state, At = _time.GetUtcNow() });
        Persist();
    }

    // Caller holds _gate.
    private void End(RunState state, string why)
    {
        Log($"Run over: {state}, {why}");
        _end = state;
        _record.State = state;
        QueueState(state, replace: false);
    }

    private bool IsLaunched(CaptureCalendar calendar)
        => calendar.Stages.Count == _planned.Count && _planned.Count > 0
           && calendar.Stages.Select((s, i) => s.Day == _planned[i].Day
                                               && RallyProgram.StageKey(s.RouteId, _catalog) == _planned[i].Stage).All(same => same);

    // The launched calendar: each stage's day and catalog id, in order.
    private List<(int Day, string Stage)> Planned(LaunchRecord record)
    {
        var planned = new List<(int, string)>();
        if (record.Rally?["days"] is not JsonArray days) return planned;
        for (int day = 0; day < days.Count; day++)
        {
            if ((days[day] as JsonObject)?["stages"] is not JsonArray stages) continue;
            foreach (var stage in stages)
                if ((stage as JsonObject)?["stage"] is JsonValue value && value.TryGetValue(out string? id))
                    planned.Add((day, RallyProgram.StageKey(id, _catalog)));
        }
        return planned;
    }

    // ── Sending ───────────────────────────────────────────────────────────────

    // Caller holds _gate. The key in use is another account's than the launcher's:
    // nothing goes, neither a send nor the live state, the site would refuse it all (403).
    private bool OtherAccountLocked()
    {
        string? current = _account?.Invoke();
        _otherAccount = _record.Account is { } launcher && current is not null && current != launcher;
        if (_otherAccount != _otherAccountLogged)
        {
            _otherAccountLogged = _otherAccount;
            Log(_otherAccount ? $"The key in use is {current}'s, the rally was launched as {_record.Account}: nothing is sent"
                              : "The key in use is the launcher's again: the sends go on", _otherAccount ? LogLevel.Warn : LogLevel.Info);
        }
        return _otherAccount;
    }

    // Caller holds _gate. Starts the next send when one is due and none is in flight.
    private void PumpLocked()
    {
        if (OtherAccountLocked() || _sending is not null || _halted || _queue.Count == 0 || _time.GetUtcNow() < _nextAttempt) return;
        var item = _queue[0];
        _sending = item;
        _inFlight = Task.Run(() => SendAsync(item));
    }

    private async Task SendAsync(PendingSend item)
    {
        SiteError? error;
        Uri? livePage = null;
        try
        {
            if (item.IsResults)
            {
                error = (await _client.PostResultsAsync(Encoding.UTF8.GetBytes(item.Body!), item.IdempotencyKey!)).Error;
            }
            else
            {
                RunState state = item.State ?? RunState.Started;
                string? liveUrl;
                DateTimeOffset? lobbyAt;
                lock (_gate)
                {
                    liveUrl = state == RunState.Started && _liveKnown && _livePage is null ? _record.LiveUrl : null;
                    lobbyAt = _record.LobbyAt;
                }
                var report = new RunStateReport(state, _record.Role, item.At ?? _time.GetUtcNow(), _record.StagesSent,
                    _client.AppVersion, _record.Save, liveUrl, lobbyAt);
                var answer = await _client.PostStateAsync(_record.RallyId, _record.RunId, report);
                error = answer.Error;
                // finished or stopped sent again after an answer that never came back: the
                // site has the end already and says the capture is over
                if (state != RunState.Started && error is { Kind: SiteErrorKind.Closed, Code: "rally_closed" })
                    error = null;
                if (error is null && state == RunState.Started) livePage = answer.Value!.LivePage;
            }
        }
        catch (Exception ex)
        {
            // nothing of the request is in the message: it is the client's own failure
            Log($"Sending {What(item)} failed in ARTimes", LogLevel.Error);
            AppLog.Error("rally", "The failure", ex);
            error = new SiteError(SiteErrorKind.Network, null, null, ex.GetType().Name);
        }

        SiteError? keyRefused = null;
        lock (_gate)
        {
            _sending = null;
            if (error is null) Log($"Sent: {What(item)}");
            var now = _time.GetUtcNow();
            if (error is null)
            {
                _queue.Remove(item);
                _attempts = 0;
                _nextAttempt = now;
                _lastError = null;
                if (item.IsResults)
                {
                    _record.StagesSent = item.Stages;
                    _record.SentStages = [.. _record.SentStages.Union(item.CalendarStages).Order()];
                    _lastSentAt = now;
                }
                else if (item.State == RunState.Started && _liveState is not null) LivePageAnswered(livePage);
            }
            else if (error.Kind == SiteErrorKind.KeyRefused && error.KeyGeneration != _client.KeyGeneration)
            {
                // the key was replaced while this went: the new one is tried at once
                _nextAttempt = now;
            }
            else
            {
                _lastError = error;
                if (error.Kind == SiteErrorKind.KeyRefused)
                {
                    // the key is refused: everything waits for a new one
                    Log($"{What(item)}: key refused, every send waits for a new key", LogLevel.Warn);
                    _halted = true;
                    _keyRefused = true;
                    keyRefused = error;
                }
                else if (error.Retryable)
                {
                    _attempts++;
                    var backoff = TimeSpan.FromTicks(Math.Min(LastRetry.Ticks, FirstRetry.Ticks << Math.Min(_attempts - 1, 10)));
                    _nextAttempt = now + (error.RetryAfter is TimeSpan after && after > backoff ? after : backoff);
                    Log($"{What(item)}: {error.Kind}, attempt {_attempts}, again in {(_nextAttempt - now).TotalSeconds:0} s", LogLevel.Warn);
                }
                else if (error.Kind is SiteErrorKind.Forbidden or SiteErrorKind.NotFound or SiteErrorKind.Closed
                                     or SiteErrorKind.Outdated
                         // a started refused (422: this rally takes no more captures): nothing of
                         // this run would be taken, the capture stops sending
                         || (error.Kind == SiteErrorKind.Invalid && item.State == RunState.Started))
                {
                    // the site takes nothing more of this run
                    Log($"{What(item)}: {error.Kind} ({error}); the site takes nothing more of this run, "
                        + $"{_queue.Count - 1} other send(s) dropped", LogLevel.Warn);
                    _halted = true;
                    _queue.Clear();
                    _end ??= RunState.Stopped;
                    _record.State = _end.Value;
                }
                else
                {
                    // this send is refused as it is (400, 413, 422…): the next one may not be
                    Log($"{What(item)}: refused as it is, {error.Kind} ({error}); dropped", LogLevel.Warn);
                    _queue.Remove(item);
                    _attempts = 0;
                }
            }
            Persist();
            PumpLocked();
        }
        if (keyRefused is not null) KeyRefused?.Invoke(keyRefused);
        Raise();
    }

    private static string What(PendingSend item)
        => item.IsResults ? $"results of {item.Stages} stage(s) [{string.Join(", ", item.CalendarStages)}]"
                          : $"state {item.State}";

    // ── The live page (§5 bis) ────────────────────────────────────────────────

    // Caller holds _gate. What the site answered to a host's started.
    private void LivePageAnswered(Uri? page)
    {
        bool first = !_liveKnown;
        _liveKnown = true;
        if (_liveLost) return;
        if (page is not null)
        {
            if (_livePage is null) Log($"The site serves the live page: {page.AbsolutePath}");
            _livePage = page;
            return;
        }
        if (first) Log(_record.LiveUrl is not null ? "No live page on the site: the tunnel's address is sent"
                                                   : "No live page on the site, and no tunnel published");
        if (_livePage is not null) LoseLivePage();   // the site serves it no more (an admin cut it)
        // no page on the site: the tunnel's address, when the host published one
        else if (first && _record.LiveUrl is not null && _end is null) QueueState(RunState.Started, replace: true);
    }

    // Caller holds _gate. The site serves the page no more: the tunnel's address goes instead.
    private void LoseLivePage()
    {
        Log("The site serves the live page no more" + (_record.LiveUrl is not null ? ": the tunnel's address goes instead" : ""), LogLevel.Warn);
        _livePage = null;
        _liveLost = true;
        if (_record.LiveUrl is not null && _end is null && !_halted) QueueState(RunState.Started, replace: true);
    }

    // Caller holds _gate. Sends the live state when it changed, once a second at most.
    private void PumpLiveLocked()
    {
        // another account's key: a refusal would lose the page for the rest of the rally
        if (_livePage is null || _liveState is null || _liveSending || _halted || _end is not null
            || _time.GetUtcNow() < _liveNext || OtherAccountLocked()) return;
        string? state = _liveState();
        if (state is null || (state == _liveSent && _time.GetUtcNow() < _liveSentAt + LiveRefresh)) return;
        _liveSending = true;
        _liveNext = _time.GetUtcNow() + LiveInterval;
        _liveFlight = Task.Run(() => SendLiveAsync(state));
    }

    private async Task SendLiveAsync(string state)
    {
        SiteError? error;
        try
        {
            error = (await _client.PutLiveAsync(_record.RallyId, _record.RunId, Encoding.UTF8.GetBytes(state))).Error;
        }
        catch (Exception ex)
        {
            AppLog.Error("rally", $"Run {_record.RunId}: sending the live state failed in ARTimes", ex);
            error = new SiteError(SiteErrorKind.Network, null, null, ex.GetType().Name);
        }

        SiteError? keyRefused = null;
        lock (_gate)
        {
            _liveSending = false;
            var now = _time.GetUtcNow();
            if (error is null)
            {
                _liveSent = state;
                _liveSentAt = now;
            }
            else if (error.Kind == SiteErrorKind.KeyRefused && error.KeyGeneration != _client.KeyGeneration)
            {
                // the key was replaced while this went: the next state goes with the new one
                _liveNext = now;
            }
            else if (error.Kind == SiteErrorKind.KeyRefused)
            {
                // as for any send: everything waits for a new key
                _lastError = error;
                _halted = true;
                _keyRefused = true;
                keyRefused = error;
            }
            else if (error.Retryable)
            {
                // the last state, again, a little later: no queue, only the newest counts
                var wait = error.RetryAfter is TimeSpan after && after > FirstRetry ? after : FirstRetry;
                _liveNext = now + wait;
            }
            else
            {
                // 400, 403, 404, 409 (another version of the page), 413: the site serves the page no more
                LoseLivePage();
                PumpLocked();
            }
        }
        if (keyRefused is not null) KeyRefused?.Invoke(keyRefused);
        Raise();
    }

    // Caller holds _gate.
    private void Persist()
    {
        // a send still in flight when the run was given up: the file may be another launch's
        if (_givenUp) return;
        _record.Pending = [.. _queue];
        if (_store is null) return;
        try
        {
            if (_record.Done && !_keyRefused)
            {
                _store.Clear();
                if (SentToTheEnd()) _sent?.Add(_record);
            }
            else
            {
                _store.Save(_record);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            // the run goes on; only a restart would miss what waits
            var faulted = Faulted;
            if (faulted is not null) ThreadPool.QueueUserWorkItem(_ => faulted("Keeping the launch record", ex));
        }
    }

    // Caller holds _gate. The race is whole, and so are the results the site has: they hold
    // its last stage, which a send refused or held back leaves out.
    private bool SentToTheEnd()
        => _record.State == RunState.Finished
           && (_byHand ? _record.StagesSent > 0 : _record.SentStages.Contains(_planned.Count - 1));

    // Caller holds _gate.
    private RunStatus StatusLocked()
    {
        var progress = _halted ? RunProgress.Halted
            : _end == RunState.Finished ? RunProgress.Finished
            : _end == RunState.Stopped ? RunProgress.Stopped
            : _quietSince is not null ? RunProgress.Closing
            : _group is not null ? RunProgress.Running
            : RunProgress.Waiting;
        return new RunStatus(progress, _ended.Count, _planned.Count, _record.StagesSent, _queue.Count,
                             _otherCalendar, _lastError, _lastSentAt,
                             _end is null && !_halted ? _livePage : null, _liveLost,
                             _record.Role == RunRole.Host && _end is null && !_halted && _liveKnown && _livePage is null,
                             _shrunk && !_halted,
                             _otherAccount && _queue.Count > 0,
                             _faulted && _end is null,
                             _byHand,
                             _record.Adopted is { Count: > 0 },
                             _interrupted && _end is null && !_halted,
                             _interrupted && _end is null && !_halted && _quietSince is null ? _resumeFrom : null,
                             _segments.Count > 1 ? _segments.Count - 1 : 0);
    }

    private void Raise()
    {
        RunStatus status;
        lock (_gate)
        {
            status = StatusLocked();
            if (status == _shown) return;
            _shown = status;
        }
        Changed?.Invoke(status);
    }
}
