using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using ACRLiveTiming.Content;
using ACRLiveTiming.Model;
using ACRLiveTiming.Net;
using ACRLiveTiming.Submission;
using ARTimes.Online;
using ARTimes.Site;

namespace ARTimes.Live;

// What the Live screen does for assettorallytimes.com: the capture of a rally
// launched from Home (its banner, the game's classification), and the results sent
// by hand: a free weekend's, or those of a rally launched without a program.
public partial class LiveView
{
    private readonly SiteSession _site;
    private readonly List<Action> _whenReady = [];
    private RallyRun? _siteRally;
    private (string Penalty, bool DnfNoRejoin)? _lockedClassification;   // the organiser's, while the game's apply
    private bool _siteSending;
    private string? _publishedFor;   // the run whose page the tunnel was opened for, once
    private string? _webStartedFor;  // the run the local server was started for (not by hand)
    private string? _pageClosedFor;  // the run whose page was closed at its end, once
    private (string Title, string Desc)? _pageBefore;   // the page's title and description before a rally's
    private (string Title, string Desc)? _pageOfRally;  // and the rally's, as set
    private volatile EventView? _siteEvent;   // the rally of the site this capture counts for, on the page
    private sealed record SiteGroupOption(int Group, string Name);

    /// <summary>The capture, for the run reporter of a rally launched from Home.</summary>
    public Engine Engine => _engine;

    /// <summary>True while the board is being rebuilt from a file: what it shows is not live.</summary>
    public bool IsBusy => _replaying || _loadingSession;

    /// <summary>The public address of the page, empty when it is not published.</summary>
    public string PublicUrl => PublicUrlBox.Text.Trim();

    /// <summary>The state of the page, as /state serves it (privacy settings applied): what
    /// goes to the live page the site serves for a rally launched from Home. Any thread.</summary>
    public string LiveState() => BuildStateJson();

    /// <summary>The live page the site serves for the rally launched, if it does.</summary>
    private Uri? SiteLivePage => _siteRally is { Active: true } run ? run.Status.LivePage : null;

    /// <summary>Raised when the public address appears, changes or goes.</summary>
    public event Action<string>? PublicUrlChanged;

    /// <summary>The host clicked Stop on the banner of the rally launched.</summary>
    public event Action? StopRequested;

    /// <summary>True once the capture is started: the screen was shown once, or a rally
    /// launched started it.</summary>
    public bool IsStarted => _started && !_shuttingDown;

    /// <summary>Runs <paramref name="action"/> once the capture is started (at once if it is).</summary>
    public void WhenReady(Action action)
    {
        if (_started && !_shuttingDown) action();
        else _whenReady.Add(action);
    }

    private void RunWhenReady()
    {
        var actions = _whenReady.ToList();
        _whenReady.Clear();
        foreach (var action in actions) action();
    }

    /// <summary>A new session for a rally launched, as New session does.</summary>
    public void StartFreshSession() => _engine.ManualReset(keepIdentity: true);

    /// <summary>
    /// A rally launched before ARTimes was restarted (a crash, or the relaunch as
    /// administrator): the most recent session written since it was launched is
    /// loaded back, so that the stages already run are sent again with the next
    /// ones. Files this ARTimes began itself are not of the rally. False when
    /// there is none: the caller starts a new session.
    /// </summary>
    public async Task<bool> ResumeSessionAsync(DateTimeOffset since)
    {
        string? latest = null;
        try
        {
            DateTime began = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime();
            if (Directory.Exists(SessionsFolder))
            {
                latest = new DirectoryInfo(SessionsFolder).EnumerateFiles("*.pcap")
                    .Where(f => f.LastWriteTimeUtc >= since.UtcDateTime && f.CreationTimeUtc < began)
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .FirstOrDefault()?.FullName;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        if (latest is null || PcapReplay.CheckHeader(latest) is not null) return false;
        await LoadSessionFileAsync(latest);
        return true;
    }

    /// <summary>
    /// The page of a rally launched from Home: the rally's name as its title, its
    /// championship and its page on the site as its description, and the local
    /// server started (a participant's page stays on this PC and its network). A
    /// host's page goes public by itself once the site says it does not serve it.
    /// What ARTimes opens here closes at the rally's end (<see cref="CloseRallyPage"/>).
    /// </summary>
    public void ShowRallyOnPage(LaunchRecord record)
    {
        if (_pageOfRally is null) _pageBefore = (PageTitleBox.Text, PageDescBox.Text);
        PageTitleBox.Text = Cut(record.Name, PageTitleBox.MaxLength);
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(record.Championship))
            lines.Add(Texts.Get("Live.SiteRally.Page.Championship", record.Championship));
        if (!string.IsNullOrWhiteSpace(record.SiteUrl))
            lines.Add(Texts.Get("Live.SiteRally.Page.Link", record.SiteUrl));
        PageDescBox.Text = Cut(string.Join("\n", lines), PageDescBox.MaxLength);
        _pageOfRally = (PageTitleBox.Text, PageDescBox.Text);
        if (!_web.Running && StartWeb()) _webStartedFor = record.RunId;
    }

    /// <summary>
    /// The rally is over (stopped, finished, or refused by the site): the local
    /// server ARTimes started for it stops, with its tunnel; a tunnel it opened on a
    /// server started by hand closes alone. The page's title and description come
    /// back, unless changed meanwhile. Once per run.
    /// </summary>
    private void CloseRallyPage(RallyRun run)
    {
        string id = run.Record.RunId;
        if (_pageClosedFor == id) return;
        _pageClosedFor = id;
        bool closed = false;
        if (_webStartedFor == id && _web.Running)
        {
            StopWeb();   // the tunnel with it
            closed = true;
        }
        else if (_publishedFor == id && _tunnel.Running)
        {
            StopTunnel();
            closed = true;
        }
        if (_pageOfRally is { } set && _pageBefore is { } before
            && PageTitleBox.Text == set.Title && PageDescBox.Text == set.Desc)
        {
            PageTitleBox.Text = before.Title;
            PageDescBox.Text = before.Desc;
        }
        _pageOfRally = null;
        _pageBefore = null;
        if (closed) AppendLog(Texts.Get("Live.Log.RallyPageClosed"));
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max];

    /// <summary>
    /// The tunnel of a host's rally, opened once when the site serves no page of
    /// its own (or no more): the host agreed to share it by launching the rally of
    /// the site. Closed by hand, it stays closed for this rally.
    /// </summary>
    private void PublishForRally(RallyRun run)
    {
        if (!run.IsHost || !run.Capturing || !run.Status.TunnelWanted || _tunnel.Running
            || _publishedFor == run.Record.RunId) return;
        _publishedFor = run.Record.RunId;
        if (!_web.Running && !StartWeb()) return;
        AppendLog(Texts.Get("Live.Log.PublishForRally"));
        Publish(confirm: false);
    }

    /// <summary>The rally launched from Home, or null: its banner, and the game's
    /// classification on the board while it runs.</summary>
    public void SetSiteRally(RallyRun? run)
    {
        if (_siteRally is not null) _siteRally.Changed -= ShowSiteRally;
        _siteRally = run;
        if (run is not null) run.Changed += ShowSiteRally;
        // its results are sent from the panel: open, to be seen
        if (run is { Active: true, ByHand: true }) SitePanel.IsExpanded = true;
        ShowSiteRally();
    }

    private void ShowSiteRally()
    {
        var run = _siteRally;
        if (run is { Active: false }) CloseRallyPage(run);
        ShowSiteEvent(run);
        bool shown = run is not null && !run.Done && run.Capturing;
        SiteRallyBanner.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        LockClassification(run?.Active == true && run.Capturing);
        RefreshSitePanel();
        if (!shown) return;
        SiteRallyTitle.Text = Texts.Get(run!.IsHost ? "Live.SiteRally.Host" : "Live.SiteRally.Witness", run.Record.Name);
        SiteRallyState.Text = SiteTexts.Run(run.Status, run.IsHost);
        SiteRallyState.SetResourceReference(TextBlock.ForegroundProperty,
            SiteTexts.IsProblem(run.Status) ? "Brush.Danger" : "Brush.Text");
        SiteRallyStopBtn.Visibility = run.Active ? Visibility.Visible : Visibility.Collapsed;
        SiteRallyHint.Visibility = run.Active ? Visibility.Visible : Visibility.Collapsed;
        ShowSiteLivePage(run);
        PublishForRally(run);
    }

    /// <summary>The page's badge of what the rally counts for on the site, while it runs:
    /// the Ranked, else a championship; none for a rally that is neither (the title and
    /// the description already name it).</summary>
    private void ShowSiteEvent(RallyRun? run)
    {
        string? counts = run is not { Active: true, Capturing: true } ? null
            : run.Record.Ranked ? "Ranked"
            : !string.IsNullOrWhiteSpace(run.Record.Championship) ? "Championship"
            : null;
        EventView? badge = counts is null ? null : new EventView(Product.SiteName, counts);
        if (badge == _siteEvent) return;
        _siteEvent = badge;
        _stateJson = null;   // the next /state carries it
    }

    /// <summary>The page the site serves, or why it serves it no more (the tunnel then).</summary>
    private void ShowSiteLivePage(RallyRun run)
    {
        bool lost = run.Active && run.Status.LivePageLost;
        SiteRallyLivePanel.Visibility = SiteLivePage is not null || lost ? Visibility.Visible : Visibility.Collapsed;
        SiteRallyLiveButtons.Visibility = SiteLivePage is not null ? Visibility.Visible : Visibility.Collapsed;
        SiteRallyLiveText.Text = SiteLivePage is Uri page
            ? Texts.Get("Live.SiteRally.LivePage", page.AbsoluteUri)
            : lost ? Texts.Get("Live.SiteRally.LivePageLost") : "";
        SiteRallyLiveText.SetResourceReference(TextBlock.ForegroundProperty, lost ? "Brush.Warn" : "Brush.Text");
        RefreshDiscordControls();
    }

    private void SiteRallyLiveOpen_Click(object sender, RoutedEventArgs e) => OpenUrl(SiteLivePage?.AbsoluteUri ?? "");

    private void SiteRallyLiveCopy_Click(object sender, RoutedEventArgs e) => CopyUrl(SiteLivePage?.AbsoluteUri ?? "");

    private void SiteRallyStop_Click(object sender, RoutedEventArgs e) => StopRequested?.Invoke();

    /// <summary>
    /// During a rally of the site the board classifies as the game does: the
    /// penalty of a stage without a time and "DNF – No Rejoin" are hidden and set
    /// to the game's, the organiser's own values put back afterwards.
    /// </summary>
    private void LockClassification(bool locked)
    {
        if (locked == (_lockedClassification is not null)) return;
        if (locked)
        {
            _lockedClassification = (PenaltyBox.Text, DnfNoRejoinCheck.IsChecked == true);
            PenaltyBox.Text = ContentCatalog.RetirePenaltySeconds.ToString(CultureInfo.InvariantCulture);
            DnfNoRejoinCheck.IsChecked = false;
        }
        else
        {
            var (penalty, dnf) = _lockedClassification!.Value;
            _lockedClassification = null;
            PenaltyBox.Text = penalty;
            DnfNoRejoinCheck.IsChecked = dnf;
        }
        RallyClassificationPanel.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;
        ClassificationLockedText.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- results sent by hand: a free weekend, or a rally launched without a program ----

    /// <summary>The rally groups of the board, each a weekend that can be sent.</summary>
    private void RefreshSiteGroups(MatrixView view)
    {
        if (SiteGroupBox == null) return;
        int? selected = (SiteGroupBox.SelectedItem as SiteGroupOption)?.Group;
        var options = view.AllStages.Where(stage => stage.Group > 0)
            .GroupBy(stage => stage.Group)
            .OrderBy(group => group.Key)
            .Select(group => new SiteGroupOption(group.Key, RallyName(group)))
            .ToList();
        SiteGroupBox.ItemsSource = options;
        SiteGroupBox.SelectedItem = options.FirstOrDefault(o => o.Group == selected) ?? options.LastOrDefault();
        RefreshSitePanel();
    }

    private void SiteGroupBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshSitePanel();

    /// <summary>Where a send by hand goes now: a free weekend, the rally launched without a
    /// program while it runs, or nowhere while another rally launched sends on its own.</summary>
    private HandSendTarget SendTarget => HandSend.Target(_siteRally?.Record, _siteRally?.Active == true);

    /// <summary>What the send by hand may do now, and why not.</summary>
    private void RefreshSitePanel()
    {
        if (SiteSendBtn == null) return;
        var target = SendTarget;
        if (target == HandSendTarget.LaunchedRally) SiteHint.Text = Texts.Get("Live.Site.Hint.Rally", _siteRally!.Record.Name);
        else SiteHint.SetResourceReference(TextBlock.TextProperty, "Live.Site.Hint");
        string? why = !_site.HasKey ? Texts.Get("Live.Site.NoKey")
            : target == HandSendTarget.None ? Texts.Get("Live.Site.DuringRally")
            : SiteGroupBox.Items.Count == 0 ? Texts.Get("Live.Site.NoGroup")
            : null;
        SiteGroupBox.IsEnabled = SiteGroupBox.Items.Count > 0 && !_siteSending;
        SiteSendBtn.IsEnabled = why is null && SiteGroupBox.SelectedItem is SiteGroupOption && !_siteSending;
        if (why is not null)
        {
            SiteSendInfo.Text = why;
            SiteSendInfo.Visibility = Visibility.Visible;
        }
        else if (SiteSendInfo.Tag is not string)
        {
            // the outcome of the last send stays shown (Tag) until the next one
            SiteSendInfo.Visibility = Visibility.Collapsed;
        }
    }

    private async void SiteSendBtn_Click(object sender, RoutedEventArgs e)
    {
        var target = SendTarget;
        if (SiteGroupBox.SelectedItem is not SiteGroupOption selection || !_site.HasKey || target == HandSendTarget.None) return;
        // the rally launched without a program: its id, its run, role host; else a free weekend
        var rally = target == HandSendTarget.LaunchedRally ? _siteRally : null;
        var snapshot = _engine.Matrix.BuildSubmission(selection.Group);
        if (!SubmissionPreviewDialog.ShowForSite(Window.GetWindow(this), selection.Name, snapshot, _site.SiteName,
                                                 rally?.Record.Name)) return;

        var now = DateTimeOffset.UtcNow;
        byte[] body = HandSend.Body(snapshot, rally?.Record, Product.Version, now);
        SaveSiteCopy(body, selection.Name, now);

        _siteSending = true;
        SiteSendInfo.Tag = null;
        SiteSendInfo.Text = Texts.Get("Live.Site.Sending", selection.Name);
        SiteSendInfo.Visibility = Visibility.Visible;
        RefreshSitePanel();
        SiteResult<ResultsReceipt> result;
        try { result = await _site.Client.PostResultsAsync(body, Guid.NewGuid().ToString()); }
        catch (Exception ex)
        {
            // the panel says it, and is free to send again
            AppLog.Error("live", $"Results of {selection.Name} to the site", ex);
            ShowSiteOutcome(Texts.Get("Live.Site.NotSent", selection.Name, ex.Message), ok: false);
            return;
        }
        finally
        {
            _siteSending = false;
            RefreshSitePanel();
        }

        string outcome;
        if (result.Ok && rally is not null)
        {
            // taken: the rally is over (finished), as at the end of a rally launched
            rally.ResultsSentByHand(snapshot.Stages.Count);
            outcome = Texts.Get("Live.Site.SentRally", selection.Name, _site.SiteName, rally.Record.Name);
        }
        else if (result.Ok)
        {
            outcome = Texts.Get("Live.Site.Sent", selection.Name, _site.SiteName);
        }
        else
        {
            _site.Failed(result.Error!);
            outcome = Texts.Get("Live.Site.NotSent", selection.Name, SiteTexts.Error(result.Error!));
        }
        ShowSiteOutcome(outcome, result.Ok);
    }

    private void ShowSiteOutcome(string outcome, bool ok)
    {
        AppendLog(outcome);
        SiteSendInfo.Text = $"{DateTime.Now:HH:mm} — {outcome}";
        SiteSendInfo.Tag = "outcome";
        SiteSendInfo.SetResourceReference(TextBlock.ForegroundProperty, ok ? "Brush.Accent" : "Brush.Danger");
        RefreshSitePanel();
    }

    /// <summary>A copy of the send in the results folder, as every send of Live keeps.</summary>
    private void SaveSiteCopy(byte[] body, string selection, DateTimeOffset at)
    {
        try
        {
            Directory.CreateDirectory(ResultFiles.Folder);
            string stem = $"{at.ToLocalTime():yyyyMMdd-HHmmss}_{ResultFiles.Safe(_site.SiteName)}_{ResultFiles.Safe(selection)}";
            string path = Path.Combine(ResultFiles.Folder, stem + ".json");
            for (int n = 2; File.Exists(path); n++) path = Path.Combine(ResultFiles.Folder, $"{stem}_{n}.json");
            File.WriteAllBytes(path, body);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppendLog(Texts.Get("Live.Log.CopyNotSaved", _site.SiteName, ex.Message));
        }
    }
}
