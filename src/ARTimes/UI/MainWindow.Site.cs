using System.IO;
using System.Windows;
using System.Windows.Controls;
using ACRSaveManager.Services;
using ARTimes.Online;
using ARTimes.Rallies;
using ARTimes.Site;

namespace ARTimes.UI;

// The account of assettorallytimes.com and the rally launched from Home: the
// launch itself (the save, the relaunch as administrator), carrying it on after
// a restart, its line in the status bar, and what closing does to it.
public partial class MainWindow
{
    /// <summary>How long closing waits for the rally's last sends.</summary>
    private static readonly TimeSpan CloseFlushTimeout = TimeSpan.FromSeconds(5);

    private readonly SiteSession _site;
    private readonly LaunchStore _launchStore = new(DataFolder.Path, new DpapiProtection(LaunchStore.Purpose));
    private readonly SentRallies _sentRallies = new(DataFolder.Path);
    private RallyRun? _run;
    private bool _runClosed;   // its last sends were tried: the window may close
    private bool _launching;   // a rally is being launched, or its save written again

    public SiteSession Site => _site;

    public RallyRun? Run => _run;

    public event Action? RunChanged;

    public DateTimeOffset? SentAt(SiteRally rally)
        => _sentRallies.SentAt(rally.Id, RoleOf(rally), _site.Account?.Username);

    private static RunRole RoleOf(SiteRally rally) => rally.Role == RallyRole.Host ? RunRole.Host : RunRole.Witness;

    public void ShowScreen(string name)
    {
        (name switch
        {
            "Live" => NavLive,
            "Rallies" => NavRallies,
            "Settings" => NavSettings,
            "Help" => NavHelp,
            _ => NavHome,
        }).IsChecked = true;
    }

    public void LibraryChanged() => _rallies?.Reload();

    // ══════════════════════════════════════════════════════════════════════════
    // Launch
    // ══════════════════════════════════════════════════════════════════════════

    public Task LaunchAsync(SiteRally rally, RunRole role) => WhileLaunching(() => LaunchOneAsync(rally, role));

    private async Task WhileLaunching(Func<Task> launch)
    {
        if (_launching) return;
        _launching = true;
        try { await launch(); }
        finally { _launching = false; }
    }

    private async Task LaunchOneAsync(SiteRally rally, RunRole role)
    {
        AppLog.Info("rally", $"{(role == RunRole.Host ? "Launch" : "Capture as witness")} of {rally.Id} \"{rally.Name}\" "
            + $"({rally.Role}, {(rally.Ranked ? "Ranked" : "classic")}, starts {rally.StartsAt:yyyy-MM-dd HH:mm} UTC, "
            + $"car {(rally.Car is { } car ? $"{car.Kind} {car.Id}" : "free")}; administrator: {(Elevation.IsAdministrator ? "yes" : "no")})");
        if (rally.Draft)
        {
            // the site takes no run of a draft: it is practised or saved only
            Tell(Texts.Get("Launch.Title", rally.Name), Texts.Get("Home.Launch.Draft"));
            return;
        }
        if (_run is { Done: false } busy)
        {
            Tell(Texts.Get("Launch.Title", rally.Name),
                Texts.Get(busy.Active ? "Home.Launch.Busy" : "Home.Launch.Pending", busy.Record.Name));
            return;
        }
        if (_run is null && LeftRun() is { } left)
        {
            // a rally left by a crash and not answered for: its record would be
            // overwritten, with what waits, and the site would never hear its end
            await OfferLeftRunAsync(left, beforeLaunch: true);
            return;
        }

        if (SentAt(rally) is { } sentAt && !ConfirmLaunchAgain(rally, role, sentAt)) return;

        // a host's game must hold the rally: the save first, or the host's word for it;
        // a classic rally without a program has nothing to write (contract §3.1)
        SaveMode? save = null;
        bool byHand = role == RunRole.Host
            && RallyProgram.LaunchModeOf(rally, RallyProgram.Read(rally.RallyJson, GameCatalog.Default).Status) == LaunchMode.ByHand;
        if (role == RunRole.Host && !byHand)
        {
            save = await InstallAsync(rally.Name, rally.RallyJson, rally.Car);
            if (save is null) return;
        }

        // kept before the relaunch: the elevated ARTimes carries it on
        var record = LaunchRecord.New(rally, role, save, DateTimeOffset.UtcNow, _site.Account?.Username);
        try
        {
            _launchStore.Save(record);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("rally", $"Launch record not kept: {_launchStore.Path}", ex);
            Tell(Texts.Get("Launch.Title", rally.Name), Texts.Get("Launch.NotKept", ex.Message));
            return;
        }

        if (!Elevation.IsAdministrator)
        {
            if (Elevation.RelaunchForLaunch(DataFolder.Path))
            {
                _closingForRelaunch = true;
                Close();
                return;
            }
            _launchStore.Clear();
            Tell(Texts.Get("Launch.Title", rally.Name), Texts.Get("Launch.Declined"));
            return;
        }
        await StartCapturedRunAsync(record, resumed: false);
    }

    public async Task<SaveMode?> PracticeAsync(SiteRally rally)
    {
        SaveMode? mode = null;
        await WhileLaunching(async () =>
        {
            AppLog.Info("rally", $"Practice of {rally.Id} \"{rally.Name}\" offline");
            mode = await InstallAsync(rally.Name, rally.RallyJson, rally.Car, InstallFor.Practice);
        });
        return mode;
    }

    /// <summary>Launch again, or leave it: the site has the whole results of this rally, and
    /// a host's new ones would replace them (contract §5).</summary>
    private bool ConfirmLaunchAgain(SiteRally rally, RunRole role, DateTimeOffset sentAt)
    {
        bool host = role == RunRole.Host;
        var paragraphs = new List<string>
        {
            Texts.Get(host ? "Again.Text.Host" : "Again.Text.Witness",
                sentAt.ToLocalTime().ToString("g", System.Globalization.CultureInfo.GetCultureInfo(Texts.Current))),
        };
        if (host && rally.Ranked) paragraphs.Add(Texts.Get("Again.Ranked"));
        return AppDialog.Ask(this, Texts.Get(host ? "Again.Title.Host" : "Again.Title.Witness", rally.Name), paragraphs,
            [new("again", Texts.Get(host ? "Again.Launch" : "Again.Witness"), Danger: true),
             new("cancel", Texts.Get("Launch.Cancel"), Main: true)]) == "again";
    }

    /// <summary>What a rally goes into the save for.</summary>
    private enum InstallFor
    {
        /// <summary>A launch: the online weekend.</summary>
        Launch,
        /// <summary>The stages left of a rally cut short (the server went down): the online
        /// weekend, whose "anyway" is the host setting them in the game by hand.</summary>
        Relaunch,
        /// <summary>Practice alone: the offline weekend, without "anyway" (nothing to vouch for).</summary>
        Practice,
    }

    /// <summary>
    /// The rally into a weekend of the player's save, through the one installer
    /// that refuses while the game runs or an anti-cheat sits beside it. What it
    /// could not do is said, with Retry, Launch anyway (nothing written: the host
    /// vouches for the game) and Cancel. Null when the player cancelled.
    /// </summary>
    private async Task<SaveMode?> InstallAsync(string name, string rallyJson, RallyCar? car, InstallFor purpose = InstallFor.Launch)
    {
        bool relaunch = purpose == InstallFor.Relaunch;
        bool practice = purpose == InstallFor.Practice;
        var settings = RalliesSettings.Load();
        string path = _rallies?.SavePath is { Length: > 0 } shown ? shown
            : settings.SavePath.Length > 0 && File.Exists(settings.SavePath) ? settings.SavePath
            : SaveInstaller.DefaultSavePath();
        var installer = new SaveInstaller(GameCatalog.Default, new GameEnvironment())
        {
            BackupsKept = settings.BackupsKept,
            DiscardBackup = RecycleBin.Send,
            Weekend = practice ? RallyProgram.OfflineEvent : RallyProgram.OnlineEvent,
        };

        while (true)
        {
            var outcome = await Task.Run(() => installer.Install(path, rallyJson, car));
            AppLog.Info("save", $"Save {path}: {outcome.Kind}{(outcome.Detail is null ? "" : $" ({outcome.Detail})")}"
                + (outcome.Differences.Count > 0 ? "\n" + string.Join("\n", outcome.Differences.Select(d => "  " + d)) : ""));
            if (outcome.Mode is SaveMode mode) return mode;

            var choices = new List<AppDialog.Choice> { new("retry", Texts.Get("Launch.Retry"), Main: true) };
            bool anyway = outcome.Kind != SaveOutcomeKind.Invalid && !practice;
            if (anyway) choices.Add(new("forced", Texts.Get(relaunch ? "Relaunch.ByHand" : "Launch.Anyway")));
            choices.Add(new("cancel", Texts.Get("Launch.Cancel")));

            var paragraphs = new List<string> { Why(outcome, practice) };
            if (anyway) paragraphs.Add(Texts.Get(relaunch ? "Relaunch.ByHandHint" : "Launch.AnywayHint"));
            string title = purpose switch
            {
                InstallFor.Relaunch => "Relaunch.Title",
                InstallFor.Practice => "Practice.Title",
                _ => "Launch.Title",
            };
            string? answer = AppDialog.Ask(this, Texts.Get(title, name), paragraphs, choices,
                outcome.Differences.Count > 0 ? outcome.Differences : null);
            switch (answer)
            {
                case "retry": continue;
                case "forced": return SaveMode.Forced;
                default: return null;
            }
        }
    }

    /// <summary>Why the save does not hold the rally, in the player's words;
    /// <paramref name="offline"/>: its offline weekend.</summary>
    private static string Why(SaveOutcome outcome, bool offline = false) => outcome.Kind switch
    {
        SaveOutcomeKind.GameRunning => Texts.Get(offline ? "Practice.Why.GameRunning" : "Launch.Why.GameRunning"),
        SaveOutcomeKind.AntiCheat => Texts.Get("Launch.Why.AntiCheat", outcome.Detail ?? ""),
        SaveOutcomeKind.RallyInProgress => Texts.Get("Launch.Why.RallyInProgress"),
        SaveOutcomeKind.NoWeekend => Texts.Get(offline ? "Practice.Why.NoWeekend" : "Launch.Why.NoWeekend"),
        SaveOutcomeKind.UnknownContent => Texts.Get("Launch.Why.Unknown"),
        SaveOutcomeKind.Invalid => Texts.Get("Launch.Why.Invalid"),
        SaveOutcomeKind.Differs => Texts.Get("Launch.Why.Differs"),
        _ => Texts.Get("Launch.Why.Error", outcome.Detail ?? ""),
    };

    /// <summary>
    /// The capture of a rally on the Live screen: a new session for a new launch;
    /// for one carried on, the session it left on disk, loaded back (a new one if
    /// there is none). The reporter starts once the capture runs.
    /// </summary>
    private async Task StartCapturedRunAsync(LaunchRecord record, bool resumed)
    {
        // the player stays on the screen they launched from, the capture starts behind
        // it; a rally launched by hand opens Live, where its results are sent
        if (record.ByHand) NavLive.IsChecked = true;
        else ScreenNamed("Live");
        if (_live is not { } live) return;   // not an administrator: cannot happen here
        live.StartCapture();
        var ready = new TaskCompletionSource();
        live.WhenReady(ready.SetResult);
        await ready.Task;

        bool found = resumed && await live.ResumeSessionAsync(record.LaunchedAt);
        if (!found) live.StartFreshSession();
        AppLog.Info("rally", $"Capture {(resumed ? "resumed" : "started")} for run {record.RunId}: "
            + (resumed ? found ? "the session of the launch is loaded again" : "no session of the launch found, a new one starts"
                       : "a new session"));
        live.ShowRallyOnPage(record);
        var run = new RallyRun(_site, record, live.Engine, _launchStore, _sentRallies, () => live.IsBusy, live.LiveState);
        SetRun(run);
        if (run.IsHost) run.SetLiveUrl(live.PublicUrl);
        run.Start();
        // the stages the site has are not on the board: the next results would hold
        // fewer, and wait (the reporter sends no fewer stages than the site has)
        if (resumed && !found && record.StagesSent > 0)
            Tell(Texts.Get("Resume.Title"), Texts.Get("Resume.NoSession", record.StagesSent));
    }

    /// <summary>A rally on disk left by a crash or a close, still to be answered for.</summary>
    private LaunchRecord? LeftRun()
    {
        try
        {
            return _launchStore.Read().Record is { State: RunState.Started } record ? record : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("rally", "Launch record not read", ex);
            return null;
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // At startup: what a launch left on disk
    // ══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// A launch record on disk: the rally launched before the relaunch as
    /// administrator (--launch) goes on at once; one left by a crash or a close
    /// is offered again (Resume or Stop); one over keeps sending what waits.
    /// </summary>
    private async Task CarryOnLaunchAsync()
    {
        if (_site.OtherAccount)
        {
            // another Windows account accepted the prompt: neither the launch (in the
            // player's folder) nor the key (encrypted for the player) can be read here,
            // and both stay as they are for the player
            AppLog.Warn("rally", "Relaunched as administrator under another Windows account: the launch record is left as it is");
            if (_launch.ResumeLaunch) Tell(Product.Name, Texts.Get("Launch.OtherAccount"));
            return;
        }

        StoredLaunch stored;
        try { stored = _launchStore.Read(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("rally", "Launch record not read at startup", ex);
            return;
        }
        if (stored.Unreadable && Elevation.IsAdministrator)
        {
            // as administrator, maybe under another Windows account than the one that
            // launched (Run as administrator gives no sign of it): kept for its owner
            AppLog.Warn("rally", "Launch record unreadable as administrator: left as it is for the account that wrote it");
            Tell(Product.Name, Texts.Get("Launch.UnreadableAsAdmin"));
            return;
        }
        if (stored.Unreadable)
        {
            AppLog.Warn("rally", "Launch record unreadable (changed, damaged or another account's): cleared");
            // changed by hand, damaged, or from another account: what waited is lost,
            // and the site puts a run with no end in waiting for its admins
            _launchStore.Clear();
            Tell(Product.Name, Texts.Get("Launch.Unreadable"));
            return;
        }
        if (stored.Record is not { } record) return;
        AppLog.Info("rally", $"At startup, launch record of run {record.RunId} ({record.Name}): state {record.State}, "
            + $"{record.Pending.Count} send(s) waiting; resume asked: {(_launch.ResumeLaunch ? "yes" : "no")}");
        if (record.Done)
        {
            _launchStore.Clear();
            return;
        }

        if (record.State != RunState.Started)
        {
            // over, with sends the site has not had: sent again, quietly
            var pending = new RallyRun(_site, record, null, _launchStore, _sentRallies, () => false);
            SetRun(pending);
            pending.Start(announce: false);
            return;
        }

        if (_launch.ResumeLaunch && Elevation.IsAdministrator)
        {
            await StartCapturedRunAsync(record, resumed: true);
            return;
        }

        await OfferLeftRunAsync(record, beforeLaunch: false);
    }

    /// <summary>Resume or Stop, for a rally left by a crash or a close. Closed without an
    /// answer: asked again at the next start, and before any new launch.</summary>
    private async Task OfferLeftRunAsync(LaunchRecord record, bool beforeLaunch)
    {
        var paragraphs = new List<string>
        {
            Texts.Get(record.Role == RunRole.Host ? "Resume.Text.Host" : "Resume.Text.Witness", record.Name,
                record.LaunchedAt.ToLocalTime().ToString("g", System.Globalization.CultureInfo.GetCultureInfo(Texts.Current))),
            Texts.Get("Resume.Hint"),
        };
        if (beforeLaunch) paragraphs.Add(Texts.Get("Resume.BeforeLaunch"));
        string? answer = AppDialog.Ask(this, Texts.Get("Resume.Title"), paragraphs,
            [new("resume", Texts.Get("Resume.Resume"), Main: true), new("stop", Texts.Get("Resume.Stop"), Danger: true)]);
        switch (answer)
        {
            case "resume" when Elevation.IsAdministrator:
                await StartCapturedRunAsync(record, resumed: true);
                break;
            case "resume":
                if (Elevation.RelaunchForLaunch(DataFolder.Path))
                {
                    _closingForRelaunch = true;
                    Close();
                }
                else
                {
                    // the record stays: asked again at the next start
                    Tell(Texts.Get("Resume.Title"), Texts.Get("Resume.Declined"));
                }
                break;
            case "stop":
                var stopping = new RallyRun(_site, record, null, _launchStore, _sentRallies, () => false);
                SetRun(stopping);
                stopping.Stop();
                stopping.Start(announce: false);
                break;
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // The rally launched
    // ══════════════════════════════════════════════════════════════════════════

    private void SetRun(RallyRun? run)
    {
        if (_run is not null)
        {
            _run.Changed -= OnRunChanged;
            _run.KeyRefused -= OnRunKeyRefused;
            _run.Detach();
        }
        _run = run;
        if (run is not null)
        {
            run.Changed += OnRunChanged;
            run.KeyRefused += OnRunKeyRefused;
        }
        _site.KeyReplaced -= ResumeRunWithNewKey;
        if (run is not null) _site.KeyReplaced += ResumeRunWithNewKey;
        _live?.SetSiteRally(run is { Capturing: true } ? run : null);
        ShowRun();
        RunChanged?.Invoke();
    }

    private void OnRunChanged()
    {
        ShowRun();
        RunChanged?.Invoke();
    }

    // The site refused the key mid-rally: forgotten as any refused key (the screens
    // say so); the run waits, and goes on with the next key pasted.
    private void OnRunKeyRefused(SiteError error) => _site.Failed(error);

    private void ResumeRunWithNewKey() => _run?.ResumeWithNewKey();

    public void StopRun()
    {
        if (_run is not { Active: true } run) return;
        string? answer = AppDialog.Ask(this, Texts.Get("Stop.Title", run.Record.Name),
            [Texts.Get(run.Status.Progress == RunProgress.Closing ? "Stop.Text.Over"
                : run.ByHand ? "Stop.Text.ByHand"
                : run.IsHost ? "Stop.Text.Host" : "Stop.Text.Witness")],
            [new("stop", Texts.Get("Run.Stop"), Danger: true), new("keep", Texts.Get("Stop.Keep"), Main: true)]);
        if (answer == "stop")
        {
            AppLog.Info("rally", $"Run {run.Record.RunId}: stopped by the player");
            run.Stop();
        }
    }

    public void GiveUpRun()
    {
        if (_run is not { Stuck: true } run) return;
        string? answer = AppDialog.Ask(this, Texts.Get("GiveUp.Title", run.Record.Name), [Texts.Get("GiveUp.Text")],
            [new("giveup", Texts.Get("GiveUp.Confirm"), Danger: true), new("keep", Texts.Get("GiveUp.Keep"), Main: true)]);
        // it may have gone at last while the question was open
        if (answer == "giveup" && _run == run && !run.Done && run.GiveUp()) SetRun(null);
    }

    public void AdoptOtherCalendar()
    {
        if (_run is not { Active: true } run || run.Status.OtherCalendar is null) return;
        var other = run.OtherStages;
        var catalog = GameCatalog.Default;
        string Line(int index, int day, string stage)
            => Texts.Get("Adopt.Stage", index + 1, day + 1, catalog.Stage(stage)?.Name ?? stage);
        string? answer = AppDialog.Ask(this, Texts.Get("Adopt.Title", run.Record.Name),
            [Texts.Get("Adopt.Text"), Texts.Get(run.Record.Ranked ? "Adopt.Ranked" : "Adopt.Classic")],
            [new("send", Texts.Get("Adopt.Send"), Main: true), new("wait", Texts.Get("Adopt.Wait"))],
            [
                new AppDialog.ListGroup(Texts.Get("Adopt.Played"), [.. other.Select((s, i) => Line(i, s.Day, s.Stage))]),
                new AppDialog.ListGroup(Texts.Get("Adopt.Planned"), [.. run.Stages.Select(s => Line(s.Index, s.Day, s.Stage))]),
            ]);
        if (answer != "send" || run.AdoptOtherCalendar(other)) return;
        AppLog.Warn("rally", $"Run {run.Record.RunId}: the other weekend could not be adopted (gone or changed, or the run is over)");
        Tell(Texts.Get("Adopt.Title", run.Record.Name), Texts.Get("Adopt.Gone"));
    }

    public Task TakeChangedRallyAsync(SiteRally rally) => WhileLaunching(() => TakeChangedOneAsync(rally));

    private async Task TakeChangedOneAsync(SiteRally rally)
    {
        if (_run is not { Active: true } run || !run.ChangedOnSite(rally)) return;
        AppLog.Info("rally", $"Run {run.Record.RunId}: {rally.Id} changed on the site (updated {rally.UpdatedAt:yyyy-MM-dd HH:mm:ss} UTC) "
            + "before its first stage");
        SaveMode? save = null;
        if (run.IsHost)
        {
            save = await InstallAsync(rally.Name, rally.RallyJson, rally.Car);
            if (save is null) return;
        }
        if (!run.TakeRally(rally, save))
            AppLog.Warn("rally", $"Run {run.Record.RunId}: the changed rally could not be taken (its first stage began, or it has none)");
    }

    public Task RelaunchRunAsync() => WhileLaunching(RelaunchOneAsync);

    /// <summary>
    /// The server went down before the end: the stages left go into the host's save as a
    /// weekend of their own, to be run in a new lobby; the run follows it as the rest of
    /// the rally. While the game runs, the host may set it by hand instead.
    /// </summary>
    private async Task RelaunchOneAsync()
    {
        if (_run is not { Active: true, IsHost: true } run || run.Status.ResumeFrom is not int from
            || run.Record.Rally is null || RallyProgram.Remaining(run.Record.Rally, from) is not { } program) return;
        var catalog = GameCatalog.Default;
        var left = run.Stages.Where(s => s.Index >= from)
            .Select(s => Texts.Get("Adopt.Stage", s.Index + 1, s.Day + 1, catalog.Stage(s.Stage)?.Name ?? s.Stage)).ToList();
        string? answer = AppDialog.Ask(this, Texts.Get("Relaunch.Title", run.Record.Name),
            [Texts.Get("Relaunch.Text", from + 1), Texts.Get("Relaunch.Drivers")],
            [new("write", Texts.Get("Relaunch.Write"), Main: true), new("cancel", Texts.Get("Launch.Cancel"))],
            [new AppDialog.ListGroup(Texts.Get("Relaunch.Left"), left)]);
        if (answer != "write") return;

        AppLog.Info("rally", $"Run {run.Record.RunId}: the host relaunches the stages left, from calendar stage {from}");
        var save = await InstallAsync(run.Record.Name, program.ToJsonString(), null, InstallFor.Relaunch);
        if (save is null) return;
        AppLog.Info("rally", $"Run {run.Record.RunId}: weekend of the stages left {(save == SaveMode.Forced ? "set by hand by the host" : $"in the save ({save})")}");
        Tell(Texts.Get("Relaunch.Title", run.Record.Name),
             Texts.Get(save == SaveMode.Forced ? "Relaunch.Done.ByHand" : "Relaunch.Done", from + 1));
    }

    public void DismissRunIfDone()
    {
        if (_run is { Done: true }) SetRun(null);
    }

    /// <summary>"Rally: Rallye d'Alsace · 3/8 stages sent", in the status bar.</summary>
    private void ShowRun()
    {
        var run = _run;
        var shown = run is null ? Visibility.Collapsed : Visibility.Visible;
        RallySeparator.Visibility = shown;
        RallyText.Visibility = shown;
        if (run is null) return;
        RallyText.Text = Texts.Get("Status.Rally", run.Record.Name, SiteTexts.Run(run.Status, run.IsHost));
        RallyText.ToolTip = RallyText.Text;
        RallyText.SetResourceReference(TextBlock.ForegroundProperty,
            SiteTexts.IsProblem(run.Status) ? "Brush.Danger" : "Brush.Muted");
    }

    /// <summary>The account in the status bar: its name, or why there is none.</summary>
    private void ShowAccount()
    {
        string text = _site.State switch
        {
            AccountState.Connected or AccountState.Unreachable when _site.Account is { } account => account.Shown,
            AccountState.Checking => Texts.Get("Status.Checking"),
            AccountState.Unreachable => Texts.Get("Status.Unreachable"),
            AccountState.KeyUnreadable => Texts.Get("Status.KeyUnreadable"),
            AccountState.Outdated => Texts.Get("Status.Outdated"),
            _ => Texts.Get("Status.NoAccount"),
        };
        AccountText.Text = text;
        AccountText.SetResourceReference(TextBlock.ForegroundProperty,
            _site.State is AccountState.Outdated or AccountState.KeyUnreadable ? "Brush.Danger" : "Brush.Text");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // Closing
    // ══════════════════════════════════════════════════════════════════════════

    /// <summary>Closing stops the capture and the rally: said, and confirmed.</summary>
    private bool ConfirmCloseDuringRun()
    {
        var run = _run!;
        string? answer = AppDialog.Ask(this, Texts.Get("Close.Rally.Title"),
            [Texts.Get(run.Status.Progress == RunProgress.Closing ? "Close.Rally.Over"
                : run.ByHand ? "Close.Rally.ByHand"
                : run.IsHost ? "Close.Rally.Host" : "Close.Rally.Witness", run.Record.Name)],
            [new("close", Texts.Get("Close.Rally.Close"), Danger: true), new("keep", Texts.Get("Close.Rally.Keep"), Main: true)]);
        return answer == "close";
    }

    /// <summary>
    /// True when the close waits for the rally: <c>stopped</c> unless over, and
    /// what waits tried once, for a few seconds at most; then the window closes
    /// again. What did not go stays in the launch record for the next start.
    /// </summary>
    private bool FlushBeforeClosing()
    {
        if (_run is not { } run || _runClosed || run.Done) return false;
        if (_closingForRelaunch)
        {
            // the elevated ARTimes takes the record over
            run.Detach();
            return false;
        }
        _runClosed = true;
        IsEnabled = false;
        RallyText.Text = Texts.Get("Status.Closing");
        Dispatcher.InvokeAsync(async () =>
        {
            await run.CloseAsync(CloseFlushTimeout);
            Close();
        });
        return true;
    }

    private void Tell(string title, string text)
        => AppDialog.Ask(this, title, [text], [new("ok", Texts.Get("Dialog.Ok"), Main: true)]);
}
