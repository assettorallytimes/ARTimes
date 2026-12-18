using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ACRSaveManager.Services;
using ARTimes.Help;
using ARTimes.Online;
using ARTimes.Rallies;
using ARTimes.Site;

namespace ARTimes.Home;

/// <summary>
/// Home: the rallies of assettorallytimes.com for the account of the key, the ones
/// it may host (Launch) and the ones it takes part in (Capture as witness), the
/// one picked in detail, and on top the rally launched while it runs or has
/// results to send. Without a key, where to get one.
/// </summary>
public partial class HomeView : UserControl
{
    /// <summary>How often the list is asked again while the screen is shown.</summary>
    private static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(5);

    private readonly IRallyHost _host;
    private readonly DispatcherTimer _timer = new() { Interval = RefreshEvery };
    private RallyList? _list;
    private DateTime? _listedAt;
    private SiteError? _error;
    private bool _refreshing;
    private bool _runDone;   // the rally launched is over and sent: its row says so
    private AccountState? _shownState;
    private string? _selectedId;

    /// <summary>One rally of a list, as its row shows it.</summary>
    public sealed record RallyRow(SiteRally Rally, ProgramRead Program, string Name, string When, string Championship,
                                  Visibility ChampionshipVisibility, Visibility RankedVisibility,
                                  Visibility SentVisibility, string SentTip, Visibility DraftVisibility);

    /// <summary>One stage of the program picked.</summary>
    public sealed record StageRow(string Ss, string Day, string Time, string Stage, string Km, string Weather, string Before);

    /// <summary>A stage of the rally launched, on its card. <c>State</c>: Sent, Sending
    /// (over, its results on their way), Current or ToCome.</summary>
    public sealed record RunStageChip(string Mark, string Label, string Tip, string State);

    public HomeView(IRallyHost host)
    {
        _host = host;
        InitializeComponent();

        _host.Site.Changed += OnSiteChanged;
        _host.RunChanged += ShowRun;
        Texts.Changed += ShowAll;
        _timer.Tick += async (_, _) =>
        {
            if (IsVisible) await CheckAndRefreshAsync();
        };
        _timer.Start();
        IsVisibleChanged += async (_, e) =>
        {
            if (e.NewValue is not true) return;
            ShowAll();
            await CheckAndRefreshAsync();
        };
        ShowAll();
    }

    // ══════════════════════════════════════════════════════════════════════════
    // The list
    // ══════════════════════════════════════════════════════════════════════════

    /// <summary>Asks the site for the rallies of the account; a failure keeps the list shown.</summary>
    public async Task RefreshAsync()
    {
        var site = _host.Site;
        if (_refreshing || !site.HasKey || site.State == AccountState.Checking) return;
        _refreshing = true;
        RefreshBtn.IsEnabled = false;
        UpdatedText.Text = Texts.Get("Home.Refreshing");
        try
        {
            var result = await site.Client.GetRalliesAsync();
            if (result.Ok)
            {
                _list = result.Value;
                _listedAt = DateTime.Now;
                _error = null;
                _host.DismissRunIfDone();
                // a witness writes nothing: it follows the changed rally at once
                if (_host.Run is { IsHost: false } run && ChangedRally(run) is { } changed)
                    await _host.TakeChangedRallyAsync(changed);
            }
            else
            {
                _error = result.Error;
                site.Failed(result.Error!);   // a 401 forgets the key, a 426 asks for an update
            }
        }
        finally
        {
            _refreshing = false;
            RefreshBtn.IsEnabled = true;
        }
        ShowAll();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await CheckAndRefreshAsync();

    /// <summary>A key the site could not check is asked again first, then the list.</summary>
    private async Task CheckAndRefreshAsync()
    {
        if (_host.Site.State == AccountState.Unreachable) await _host.Site.CheckAsync();
        await RefreshAsync();
    }

    private async void OnSiteChanged()
    {
        var state = _host.Site.State;
        bool connectedNow = state == AccountState.Connected && _shownState != AccountState.Connected;
        _shownState = state;
        if (!_host.Site.HasKey)
        {
            _list = null;
            _listedAt = null;
        }
        ShowAll();
        if (connectedNow && IsVisible) await RefreshAsync();
    }

    // ══════════════════════════════════════════════════════════════════════════
    // Showing
    // ══════════════════════════════════════════════════════════════════════════

    private void ShowAll()
    {
        ShowRun();
        ShowAccount();
        ShowList();
    }

    /// <summary>The banners: no key, the key refused, the site out of reach.</summary>
    private void ShowAccount()
    {
        var site = _host.Site;
        bool noKey = site.State == AccountState.NoKey;
        NoKeyBanner.Visibility = noKey ? Visibility.Visible : Visibility.Collapsed;
        if (noKey)
        {
            // under another Windows account the key is left alone, as in Settings
            bool companion = site.CompanionKeyAvailable && !site.Locked;
            NoKeyTitle.Text = Texts.Get(site.KeyWasRefused ? "Home.NoKey.Refused" : "Home.NoKey.Title");
            NoKeyText.Text = site.Locked ? Texts.Get("Account.State.OtherAccount")
                : Texts.Get(companion ? "Home.NoKey.Companion" : "Home.NoKey.Text", site.SiteName);
            NoKeySettingsBtn.Visibility = site.Locked ? Visibility.Collapsed : Visibility.Visible;
            NoKeyCompanionBtn.Visibility = companion ? Visibility.Visible : Visibility.Collapsed;
        }

        string? problem = site.State switch
        {
            AccountState.KeyUnreadable => Texts.Get(site.Locked ? "Account.State.OtherAccount" : "Account.State.Unreadable"),
            AccountState.Outdated => Texts.Get("Site.Error.Outdated"),
            AccountState.Unreachable => Texts.Get("Home.Error.List",
                site.LastError is { } e ? SiteTexts.Error(e) : Texts.Get("Site.Error.Network")),
            AccountState.Connected when _error is not null => Texts.Get("Home.Error.List", SiteTexts.Error(_error)),
            _ => null,
        };
        if (problem is not null && _list is not null) problem += " " + Texts.Get("Home.Error.Kept");
        if (problem is null && _list is { Skipped.Count: > 0 } list)
            problem = Texts.Get("Home.Skipped", list.Skipped.Count);
        ErrorText.Text = problem ?? "";
        ErrorBanner.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;

        LoadingText.Text = Texts.Get("Home.Loading");
        LoadingText.Visibility = site.HasKey && _list is null && site.State is AccountState.Checking or AccountState.Connected
            ? Visibility.Visible : Visibility.Collapsed;
        RefreshBtn.Visibility = site.HasKey ? Visibility.Visible : Visibility.Collapsed;
        UpdatedText.Text = _listedAt is { } at && !_refreshing ? Texts.Get("Home.Updated", at.ToString("t", Culture)) : "";
    }

    private void ShowList()
    {
        if (_list is null || !_host.Site.HasKey)
        {
            RalliesGrid.Visibility = Visibility.Collapsed;
            return;
        }
        RalliesGrid.Visibility = Visibility.Visible;
        var host = Rows(RallyRole.Host);
        var join = Rows(RallyRole.Participant);
        string? keep = _selectedId;
        HostList.ItemsSource = host;
        JoinList.ItemsSource = join;
        HostEmpty.Visibility = host.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        JoinEmpty.Visibility = join.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        JoinTab.Header = Texts.Get("Home.Tab.Join", join.Count);

        // the tab of the rally picked, else the one with something in it
        if (keep is not null && join.Any(r => r.Rally.Id == keep) && !host.Any(r => r.Rally.Id == keep))
            Tabs.SelectedItem = JoinTab;
        else if (Tabs.SelectedItem is null || (host.Count == 0 && join.Count > 0 && keep is null))
            Tabs.SelectedItem = host.Count > 0 || join.Count == 0 ? HostTab : JoinTab;

        var list = CurrentList;
        list.SelectedItem = list.Items.OfType<RallyRow>().FirstOrDefault(r => r.Rally.Id == keep)
                            ?? list.Items.OfType<RallyRow>().FirstOrDefault();
        ShowDetail();
    }

    // the drafts after the published rallies: those are the ones to launch
    private List<RallyRow> Rows(RallyRole role)
        => [.. _list!.Rallies.Where(r => r.Role == role).OrderBy(r => r.Draft).ThenBy(r => r.StartsAt).Select(Row)];

    private RallyRow Row(SiteRally rally)
    {
        string championship = rally.Championship is { } c
            ? c.Round is int round ? Texts.Get("Home.Championship.Round", c.Name, round) : c.Name
            : "";
        var sentAt = _host.SentAt(rally);
        return new RallyRow(rally, RallyProgram.Read(rally.RallyJson, GameCatalog.Default), rally.Name,
            When(rally.StartsAt), championship,
            championship.Length > 0 ? Visibility.Visible : Visibility.Collapsed,
            rally.Ranked ? Visibility.Visible : Visibility.Collapsed,
            sentAt is null ? Visibility.Collapsed : Visibility.Visible,
            sentAt is { } at ? Texts.Get("Home.Sent.Tip", at.ToLocalTime().ToString("g", Culture)) : "",
            rally.Draft ? Visibility.Visible : Visibility.Collapsed);
    }

    private ListBox CurrentList => Tabs.SelectedItem == JoinTab ? JoinList : HostList;

    private RallyRow? Selected => CurrentList.SelectedItem as RallyRow;

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // the lists inside raise it too: only the tabs' own change counts
        if (e.OriginalSource != Tabs) return;
        if (CurrentList.SelectedItem is null && CurrentList.Items.Count > 0) CurrentList.SelectedIndex = 0;
        ShowDetail();
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        e.Handled = true;   // not up to the TabControl
        if (sender == CurrentList) ShowDetail();
    }

    /// <summary>The rally picked: its figures, its program, what may be done with it.</summary>
    private void ShowDetail()
    {
        var row = Selected;
        _selectedId = row?.Rally.Id ?? _selectedId;
        DetailCard.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
        NothingPicked.Visibility = row is null && RalliesGrid.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        ActionMessage.Visibility = Visibility.Collapsed;
        if (row is null) return;

        var rally = row.Rally;
        bool host = rally.Role == RallyRole.Host;
        DetailName.Text = rally.Name;
        // a lone rally: nothing
        DetailChampionship.Text = row.Championship;
        DetailChampionship.Visibility = row.ChampionshipVisibility;
        DetailRanked.Visibility = row.RankedVisibility;
        DetailDraft.Visibility = row.DraftVisibility;
        DetailSent.Visibility = row.SentVisibility;
        DetailSent.ToolTip = row.SentTip;
        DetailRole.Text = Texts.Get(host ? "Home.Role.Host" : "Home.Role.Participant");

        KpiStart.Text = When(rally.StartsAt);
        KpiCarLabel.Text = Texts.Get(rally.Car?.Kind == "class" ? "Home.Kpi.Class" : "Home.Kpi.Car");
        KpiCar.Text = CarName(rally.Car);
        KpiCar.ToolTip = KpiCar.Text;
        KpiPasswordBox.Visibility = string.IsNullOrEmpty(rally.LobbyPassword) ? Visibility.Collapsed : Visibility.Visible;
        KpiPassword.Text = rally.LobbyPassword ?? "";

        var weekend = row.Program.Rally?.Weekend;
        if (weekend is not null)
        {
            int days = weekend.Stages.Select(s => s.Day).Distinct().Count();
            KpiStages.Text = Texts.Get("Home.Kpi.StagesOverDays", weekend.Stages.Count,
                RallyEditor.Plural("Rallies.Days", days));
            double km = weekend.Stages.Sum(s => GameCatalog.Default.Stage(s.Stage)?.LengthKm ?? 0);
            KpiDistance.Text = km > 0 ? Texts.Get("Home.Km", km.ToString("0.0", Culture)) : "–";
            StageRows.ItemsSource = ProgramRows(weekend);
        }
        KpiStagesBox.Visibility = weekend is null ? Visibility.Collapsed : Visibility.Visible;
        KpiDistanceBox.Visibility = weekend is null ? Visibility.Collapsed : Visibility.Visible;
        StagesPanel.Visibility = weekend is null ? Visibility.Collapsed : Visibility.Visible;

        // a classic rally without a program is launched by hand: its stages are set in the game
        var mode = RallyProgram.LaunchModeOf(rally, row.Program.Status);
        string? problems = row.Program.Status switch
        {
            ProgramStatus.UnknownContent => Texts.Get("Home.Program.Unknown", string.Join(", ", row.Program.Problems)),
            ProgramStatus.Invalid => Texts.Get("Home.Program.Invalid", string.Join(" ", row.Program.Problems)),
            ProgramStatus.Empty when mode == LaunchMode.ByHand => Texts.Get("Home.Program.ByHand"),
            ProgramStatus.Empty => Texts.Get("Home.Program.Empty"),
            _ => null,
        };
        DetailProblems.Text = problems ?? "";
        DetailProblems.Visibility = problems is null ? Visibility.Collapsed : Visibility.Visible;

        // Launch for a host, Capture as witness for a participant; one rally at a time; a draft, never
        var run = _host.Run;
        bool busy = run is { Done: false };
        MainActionBtn.Content = Texts.Get(host ? "Home.Launch" : "Home.Witness");
        MainActionBtn.IsEnabled = !busy && !rally.Draft && mode != LaunchMode.None;
        MainActionHint.Text = rally.Draft ? Texts.Get("Home.Launch.Draft")
            : busy
            ? Texts.Get(run!.Active ? "Home.Launch.Busy" : "Home.Launch.Pending", run.Record.Name)
            : row.Program.Status == ProgramStatus.Invalid ? Texts.Get("Home.Launch.Invalid")
            : mode == LaunchMode.ByHand ? Texts.Get("Home.Launch.ByHand")
            : row.Program.Status == ProgramStatus.Empty ? Texts.Get("Home.Launch.Empty")
            : Texts.Get(host ? "Home.Launch.Hint" : "Home.Witness.Hint");
        // practice alone: the offline weekend, whose car the launched rally needs too
        PracticeBtn.IsEnabled = row.Program.Status == ProgramStatus.Ok && run is not { Active: true };
        PracticeBtn.ToolTip = Texts.Get(run is { Active: true } ? "Home.Practice.Busy" : "Home.Practice.Tip");
        CopyBtn.IsEnabled = row.Program.Rally is not null;
        ViewOnSiteBtn.IsEnabled = rally.Url is not null;
    }

    private static List<StageRow> ProgramRows(RallyWeekend weekend)
    {
        var catalog = GameCatalog.Default;
        var rows = new List<StageRow>();
        for (int i = 0; i < weekend.Stages.Count; i++)
        {
            var stage = weekend.Stages[i];
            var info = catalog.Stage(stage.Stage);
            string weather = stage.Weather.RandomWeather
                ? Texts.Get("Home.Weather.Random")
                : catalog.OptionValue(RallyOption.Weather, stage.Weather.Weather) ?? "–";
            string before = string.Equals(stage.Zone, RallyWeekendEdit.NoZone, StringComparison.OrdinalIgnoreCase)
                ? ""
                : catalog.Zone(stage.Zone) is { } zone ? Texts.Get("Home.Zone", zone.Name, zone.Minutes) : stage.Zone;
            rows.Add(new StageRow(
                Texts.Get("Home.Ss", i + 1),
                (stage.Day + 1).ToString(CultureInfo.InvariantCulture),
                RallyFile.Clock(stage.Weather.StartTime),
                info?.Name ?? stage.Stage,
                info?.LengthKm is double km ? km.ToString("0.0", Culture) : "–",
                weather,
                before));
        }
        return rows;
    }

    /// <summary>The rally launched, on top: its state, its live page, Stop.</summary>
    private void ShowRun()
    {
        var run = _host.Run;
        RunCard.Visibility = run is null ? Visibility.Collapsed : Visibility.Visible;
        if (run is not null)
        {
            RunLabel.Text = Texts.Get(run.Active
                ? run.IsHost ? "Home.Run.Hosting" : "Home.Run.Witnessing"
                : "Home.Run.Over").ToUpper(Culture);
            RunName.Text = run.Record.Name;
            RunState.Text = SiteTexts.Run(run.Status, run.IsHost);
            RunState.SetResourceReference(TextBlock.ForegroundProperty,
                SiteTexts.IsProblem(run.Status) ? "Brush.Danger" : "Brush.Muted");
            bool live = run.Active && run.Capturing;
            RunOpenLiveBtn.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
            RunStopBtn.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
            // the server went down: the stages left, in a weekend of their own
            RunRelaunchBtn.Visibility = live && run.IsHost && run.Status.ResumeFrom is not null
                ? Visibility.Visible : Visibility.Collapsed;
            RunGiveUpBtn.Visibility = run.Stuck ? Visibility.Visible : Visibility.Collapsed;
            RunLiveLinkBtn.Visibility = run.IsHost && run.Active && LiveLink(run) is not null
                ? Visibility.Visible : Visibility.Collapsed;
            ShowRunStages(run);
            bool other = live && run.Status.Progress == RunProgress.Waiting && run.Status.OtherCalendar is not null;
            RunOtherPanel.Visibility = other ? Visibility.Visible : Visibility.Collapsed;
            if (other) RunOtherText.Text = Texts.Get("Home.Run.Other", run.OtherStages.Count);
            RunChangedPanel.Visibility = run.IsHost && run.Active && ChangedRally(run) is not null
                ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            BeatRunDot(false);
        }
        bool done = run is { Done: true };
        if (done != _runDone)
        {
            _runDone = done;
            ShowList();
        }
        else if (IsLoaded && RalliesGrid.Visibility == Visibility.Visible)
        {
            ShowDetail();
        }
    }

    // The dot says where the rally is (beating while it runs); the chips, each stage.
    private void ShowRunStages(RallyRun run)
    {
        var status = run.Status;
        bool running = run.Active && status.Progress is RunProgress.Running or RunProgress.Closing;
        RunDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,
            SiteTexts.IsProblem(status) ? "Brush.Danger"
            : running ? "Brush.Accent"
            : run.Active ? "Brush.Warn"
            : "Brush.Faint");
        BeatRunDot(running && !SiteTexts.IsProblem(status));

        var catalog = GameCatalog.Default;
        var stages = run.Stages;
        int current = running && status.Progress == RunProgress.Running
            ? stages.FirstOrDefault(s => !s.Ended)?.Index ?? -1
            : -1;
        RunStages.ItemsSource = stages.Select(stage =>
        {
            string state = stage.Sent ? "Sent" : stage.Ended ? "Sending" : stage.Index == current ? "Current" : "ToCome";
            string name = catalog.Stage(stage.Stage)?.Name ?? stage.Stage;
            return new RunStageChip(
                state switch { "Sent" => "✓", "Sending" => "↑", "Current" => "▶", _ => "○" },
                Texts.Get("Home.Run.Stage", stage.Index + 1, name),
                Texts.Get("Home.Run.Stage.Tip", stage.Index + 1, stage.Day + 1, name, Texts.Get(state switch
                {
                    "Sent" => "Home.Run.Stage.Sent",
                    "Sending" => "Home.Run.Stage.Sending",
                    "Current" => "Home.Run.Stage.Current",
                    _ => "Home.Run.Stage.ToCome",
                })),
                state);
        }).ToList();
        RunStages.Visibility = stages.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private System.Windows.Media.Animation.Storyboard? _beat;

    private void BeatRunDot(bool on)
    {
        if (on == (_beat is not null)) return;
        if (!on)
        {
            _beat!.Stop(RunDot);
            _beat = null;
            return;
        }
        var fade = new System.Windows.Media.Animation.DoubleAnimation(1, 0.25, TimeSpan.FromSeconds(0.9))
        {
            AutoReverse = true,
            RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
        };
        System.Windows.Media.Animation.Storyboard.SetTargetProperty(fade, new PropertyPath(OpacityProperty));
        _beat = new System.Windows.Media.Animation.Storyboard { Children = { fade } };
        _beat.Begin(RunDot, isControllable: true);
    }

    // the page the site serves, else the tunnel the host published
    private static Uri? LiveLink(RallyRun run)
        => run.Status.LivePage
           ?? (Uri.TryCreate(run.Record.LiveUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri : null);

    // ══════════════════════════════════════════════════════════════════════════
    // Actions
    // ══════════════════════════════════════════════════════════════════════════

    private async void MainAction_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        MainActionBtn.IsEnabled = false;
        try
        {
            await _host.LaunchAsync(row.Rally, row.Rally.Role == RallyRole.Host ? RunRole.Host : RunRole.Witness);
        }
        finally
        {
            ShowDetail();
        }
    }

    /// <summary>The rally into the offline weekend of the save, to drive it alone.</summary>
    private async void Practice_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        PracticeBtn.IsEnabled = false;
        SaveMode? mode;
        try
        {
            mode = await _host.PracticeAsync(row.Rally);
        }
        finally
        {
            ShowDetail();
        }
        if (mode is not null)
            Action(Texts.Get(mode == SaveMode.Matched ? "Home.Practice.Already" : "Home.Practice.Done"), problem: false);
    }

    /// <summary>The rally into the library of the Rallies screen, under a free name.</summary>
    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { Program.Rally: { } rally } row) return;
        string folder = DataFolder.File("rallies");
        try
        {
            Directory.CreateDirectory(folder);
            var named = rally with { Name = RallyLibrary.FreeName(folder, row.Rally.Name) };
            RallyLibrary.Save(folder, named, GameCatalog.Default);
            _host.LibraryChanged();
            Action(Texts.Get("Home.Copied", named.Name), problem: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Action(Texts.Get("Home.NotCopied", ex.Message), problem: true);
        }
    }

    private void ViewOnSite_Click(object sender, RoutedEventArgs e)
    {
        if (Selected?.Rally.Url is { } url) Open(url);
    }

    private void CopyPassword_Click(object sender, RoutedEventArgs e)
    {
        if (Selected?.Rally.LobbyPassword is not { Length: > 0 } password) return;
        try
        {
            Clipboard.SetText(password);
            Action(Texts.Get("Home.PasswordCopied"), problem: false);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // the clipboard is held by another program: the password stays readable
            Action(Texts.Get("Home.ClipboardBusy"), problem: true);
        }
    }

    private void RunOpenLive_Click(object sender, RoutedEventArgs e) => _host.ShowScreen("Live");

    private void RunLiveLink_Click(object sender, RoutedEventArgs e)
    {
        if (_host.Run is { } run && LiveLink(run) is { } url) Open(url);
    }

    private void RunStop_Click(object sender, RoutedEventArgs e) => _host.StopRun();

    private void RunGiveUp_Click(object sender, RoutedEventArgs e) => _host.GiveUpRun();

    private void RunAdopt_Click(object sender, RoutedEventArgs e) => _host.AdoptOtherCalendar();

    // The launched rally as the site has it, when it changed since the launch (contract §3).
    private SiteRally? ChangedRally(RallyRun run) => _list?.Rallies.FirstOrDefault(r => !r.Draft && run.ChangedOnSite(r));

    private async void RunRewrite_Click(object sender, RoutedEventArgs e)
    {
        if (_host.Run is not { } run || ChangedRally(run) is not { } changed) return;
        RunRewriteBtn.IsEnabled = false;
        try
        {
            await _host.TakeChangedRallyAsync(changed);
        }
        catch (Exception ex)
        {
            AppLog.Error("rally", "Writing the changed rally failed", ex);
        }
        finally
        {
            RunRewriteBtn.IsEnabled = true;
            ShowRun();
        }
    }

    private async void RunRelaunch_Click(object sender, RoutedEventArgs e)
    {
        RunRelaunchBtn.IsEnabled = false;
        try
        {
            await _host.RelaunchRunAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("rally", "Relaunching the stages left failed", ex);
        }
        finally
        {
            RunRelaunchBtn.IsEnabled = true;
            ShowRun();
        }
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e) => _host.ShowScreen("Settings");

    private async void UseCompanion_Click(object sender, RoutedEventArgs e)
    {
        NoKeyCompanionBtn.IsEnabled = false;
        string? refused;
        try { refused = await _host.Site.UseCompanionKeyAsync(); }
        finally { NoKeyCompanionBtn.IsEnabled = true; }
        if (refused is not null)
        {
            NoKeyText.Text = refused;
            return;
        }
        ShowAll();
    }

    private void Help_Click(object sender, RoutedEventArgs e) => HelpLink.Open(HelpView.Hosting);

    private void Action(string text, bool problem)
    {
        ActionMessage.Text = text;
        ActionMessage.Visibility = Visibility.Visible;
        ActionMessage.SetResourceReference(TextBlock.ForegroundProperty, problem ? "Brush.Danger" : "Brush.Accent");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // Words
    // ══════════════════════════════════════════════════════════════════════════

    private static CultureInfo Culture => CultureInfo.GetCultureInfo(Texts.Current);

    /// <summary>"Sat 14 Mar, 21:00": the start, in the time of this PC.</summary>
    private static string When(DateTimeOffset at)
    {
        var local = at.ToLocalTime();
        string day = local.ToString("ddd d MMM", Culture);
        return Texts.Get("Home.When", day, local.ToString("t", Culture));
    }

    /// <summary>The car or class a rally imposes, by its catalog name; free when none.</summary>
    private static string CarName(RallyCar? car) => car switch
    {
        null => Texts.Get("Home.Car.Free"),
        { Kind: "class" } => ClassNames.Value.GetValueOrDefault(car.Id) ?? car.Id,
        _ => GameCatalog.Default.Car(car.Id)?.Name ?? car.Id,
    };

    // The classes are not in the save library's catalog: read from the community
    // catalog embedded, once.
    private static readonly Lazy<Dictionary<string, string>> ClassNames = new(() =>
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var stream = Product.OpenCatalog();
            using var doc = JsonDocument.Parse(stream);
            if (doc.RootElement.TryGetProperty("classes", out var classes) && classes.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in classes.EnumerateArray())
                {
                    if (entry.TryGetProperty("id", out var id) && entry.TryGetProperty("name", out var name)
                        && id.GetString() is { } key && name.GetString() is { } value)
                        names[key] = value;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException) { }
        return names;
    });

    private static void Open(Uri url) => Shell.TryOpen(url.AbsoluteUri);
}
