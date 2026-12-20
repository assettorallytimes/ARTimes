using System.Windows.Threading;
using ACRLiveTiming.Model;
using ACRLiveTiming.Submission;
using ACRSaveManager.Services;
using ARTimes.Site;

namespace ARTimes.Online;

/// <summary>
/// A rally of the site launched from Home (Launch, or Capture as witness), or what
/// is left of one to send: its run reporter, driven once a second and after each
/// change of the capture. Its events come on the UI thread.
/// </summary>
public sealed class RallyRun
{
    private readonly RunReporter _reporter;
    private readonly Engine? _engine;
    private readonly Func<bool> _paused;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private bool _updating;
    private int _changed;   // 1 once the capture changed and an update is asked

    /// <param name="site">The account: its client sends, a refused key is its to forget.</param>
    /// <param name="record">The launch, kept up to date in <paramref name="store"/>.</param>
    /// <param name="store">Where the launch record lives, beside the data folder.</param>
    /// <param name="sent">Where the rally is remembered once sent to its end.</param>
    /// <param name="engine">The capture of the Live screen; null for a run that only
    /// sends what it left waiting, or stops (the capture is not there).</param>
    /// <param name="paused">True while the capture must not be read: a session file
    /// being loaded into the Live screen.</param>
    /// <param name="liveState">The state of the Live screen's page, for the live page the
    /// site may serve (a host's run only; contract §5 bis).</param>
    public RallyRun(SiteSession site, LaunchRecord record, Engine? engine, LaunchStore store, SentRallies sent,
                    Func<bool> paused, Func<string?>? liveState = null)
    {
        _engine = engine;
        _paused = paused;
        ICaptureSource capture = engine is null ? new NoCapture() : new EngineCaptureSource(engine);
        _reporter = new RunReporter(site.Client, record, capture, GameCatalog.Default, store: store,
                                    liveState: engine is null ? null : liveState,
                                    account: () => site.Account?.Username, sent: sent);
        _reporter.Faulted += (what, ex) => AppLog.Error("rally", $"Run {record.RunId}: {what}", ex);
        Status = _reporter.Status;
        _reporter.Changed += status => _dispatcher.BeginInvoke(() =>
        {
            Status = status;
            Changed?.Invoke();
        });
        _reporter.KeyRefused += error => _dispatcher.BeginInvoke(() => KeyRefused?.Invoke(error));
        _timer.Tick += (_, _) => UpdateAsync();
    }

    public LaunchRecord Record => _reporter.Record;

    public RunStatus Status { get; private set; }

    /// <summary>The rally is being captured: launched and not over.</summary>
    public bool Active => Status.Progress is RunProgress.Waiting or RunProgress.Running or RunProgress.Closing;

    /// <summary>Over, and the site has everything: the run may leave the screens.</summary>
    public bool Done => !Active && Status.Pending == 0;

    /// <summary>Over, but what is left to send does not reach the site: the player may
    /// give it up (<see cref="GiveUp"/>).</summary>
    public bool Stuck => !Active && !Done
                         && (Status.LastError is not null || Status.OtherAccount || Status.Progress == RunProgress.Halted);

    public bool Capturing => _engine is not null;

    public bool IsHost => Record.Role == RunRole.Host;

    /// <summary>Raised on the UI thread when <see cref="Status"/> changes.</summary>
    public event Action? Changed;

    /// <summary>The site refused the key (401), on the UI thread: a new key, then
    /// <see cref="ResumeWithNewKey"/>.</summary>
    public event Action<SiteError>? KeyRefused;

    /// <summary>Sends <c>started</c> (again, for a run resumed) and follows the capture;
    /// <paramref name="announce"/> false only sends what waits (a run being stopped).</summary>
    public void Start(bool announce = true)
    {
        if (_engine is not null) _engine.Matrix.Changed += OnCaptureChanged;
        if (announce) _reporter.Start();
        _timer.Start();
        UpdateAsync();
    }

    /// <summary>The host stops the rally before its end: <c>stopped</c>.</summary>
    public void Stop() => _reporter.Stop();

    /// <summary>Drops what waits for the site, and the launch record with it.</summary>
    public bool GiveUp() => _reporter.GiveUp();

    /// <summary>The stages of the calendar followed, ended and sent or not.</summary>
    public IReadOnlyList<RunStage> Stages => _reporter.Stages;

    /// <summary>The other weekend the lobby runs while this rally's is awaited.</summary>
    public IReadOnlyList<PlannedStage> OtherStages => _reporter.OtherStages;

    /// <summary>Sends the lobby's other weekend as this rally's: the stages
    /// <paramref name="shown"/> to the player, if the lobby still runs them.</summary>
    public bool AdoptOtherCalendar(IReadOnlyList<PlannedStage> shown) => _reporter.AdoptOtherCalendar(shown);

    /// <summary>The rally changed on the site since the launch, and its weekend can still be taken again.</summary>
    public bool ChangedOnSite(SiteRally rally) => _reporter.ChangedOnSite(rally);

    /// <summary>The rally as the site has it now, before its first stage; <paramref name="save"/>: how a
    /// host's game got it again.</summary>
    public bool TakeRally(SiteRally rally, SaveMode? save) => _reporter.TakeRally(rally, save);

    /// <summary>A classic rally launched without a program: its results go by hand from Live.</summary>
    public bool ByHand => Record.ByHand;

    /// <summary>The site took the results sent by hand from Live: the rally ends, <c>finished</c>.</summary>
    public void ResultsSentByHand(int stages) => _reporter.ResultsSentByHand(stages);

    /// <summary>The public address of the Live page (host only; anything but https counts as none).</summary>
    public void SetLiveUrl(string? url) => _reporter.SetLiveUrl(url);

    public void ResumeWithNewKey() => _reporter.ResumeWithNewKey();

    /// <summary>ARTimes closes: <c>stopped</c> unless over, each waiting send tried once.</summary>
    public async Task CloseAsync(TimeSpan timeout)
    {
        Detach();
        try { await _reporter.FlushAsync(timeout); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // what did not go stays in the record
            AppLog.Error("rally", $"Run {Record.RunId}: last sends before closing", ex);
        }
    }

    /// <summary>
    /// Windows ends the session: the capture left, then <c>stopped</c> and what waits tried
    /// for <paramref name="timeout"/> at most, the calling thread waiting (nothing of the
    /// sends comes back to it). What did not go stays in the record for the next start.
    /// </summary>
    public void CloseNow(TimeSpan timeout)
    {
        Detach();
        try
        {
            if (!Task.Run(() => _reporter.FlushAsync(timeout)).Wait(timeout + TimeSpan.FromSeconds(1)))
                AppLog.Warn("rally", $"Run {Record.RunId}: last sends cut by the end of the session");
        }
        catch (AggregateException ex)
        {
            AppLog.Error("rally", $"Run {Record.RunId}: last sends before the end of the session", ex);
        }
    }

    /// <summary>Stops following the capture, leaving the record as it is.</summary>
    public void Detach()
    {
        _timer.Stop();
        if (_engine is not null) _engine.Matrix.Changed -= OnCaptureChanged;
    }

    // Raised on the capture's threads, many times a second: one update asked at a time.
    private void OnCaptureChanged()
    {
        if (Interlocked.Exchange(ref _changed, 1) == 0) _dispatcher.BeginInvoke(UpdateAsync);
    }

    private async void UpdateAsync()
    {
        Interlocked.Exchange(ref _changed, 0);
        if (_updating || _paused()) return;
        _updating = true;
        try { await Task.Run(_reporter.Update); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // the next second reads again
            AppLog.Error("rally", $"Run {Record.RunId}: update", ex);
        }
        finally { _updating = false; }
    }

    /// <summary>No capture: a run that only sends what waits, or its <c>stopped</c>.</summary>
    private sealed class NoCapture : ICaptureSource
    {
        public CaptureView Read() => new("", [], []);

        public ResultsSnapshot Results(int group) => new() { Group = group };

        public void Reset() { }
    }
}
