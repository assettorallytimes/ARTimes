using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using ACRLiveTiming.Discord;
using ACRLiveTiming.Model;
using ACRLiveTiming.Net;
using ACRLiveTiming.Session;
using ACRLiveTiming.Tunnel;
using ACRLiveTiming.Web;
using ARTimes.UI;
using Microsoft.Win32;
using ARTimes.Site;

namespace ARTimes.Live;

/// <summary>
/// The Live screen: the live timing of a multiplayer rally, read from the game's
/// traffic. Captures, rebuilds the classification, serves it as a web page on this
/// PC, publishes it, posts it to Discord, shows it in streaming overlays and sends
/// the results to paired servers. Created once and kept while the window lives, so
/// the capture goes on while another screen is shown.
/// </summary>
public partial class LiveView : UserControl
{
    private const double MaxPenaltySeconds = 3600;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly Engine _engine = new();
    private readonly RawSocketSniffer _sniffer = new();
    private readonly WebServer _web;
    private readonly CloudflaredRunner _tunnel = new();
    private DispatcherTimer? _timer;
    private List<string> _lastStageKey = [];
    private readonly HashSet<string> _selectedStageIds = [];
    private readonly HashSet<string> _knownStageIds = [];
    private readonly HashSet<int> _collapsedStageGroups = [];
    private volatile bool _replaying;
    private volatile bool _stopReplay;
    private readonly SessionJournal _journal;
    // live packets wait here while a session file loads, then follow it
    private readonly Lock _liveGate = new();
    private bool _holdLive;                          // under _liveGate
    private readonly Queue<(string ip, int port, byte[] payload, DateTime utc)> _heldLive = new();
    private const int MaxHeldLive = 200_000;
    private volatile bool _loadingSession;           // UI: skip per-change refreshes while loading
    private volatile bool _hideNations;    // privacy: strip nationality from the shared view
    private readonly List<Overlay> _overlays = [];   // open streaming overlays
    private Overlay? _tableOverlay, _progressOverlay;
    private readonly LiveSettings _settings = LiveSettings.Load();
    private bool _started;                 // Loaded fires on every return to the screen: start once
    private bool _settingsLoaded;          // gates SaveSettings until ApplySettings has run
    private volatile string? _stateJson;   // cached /state payload, invalidated on Matrix.Changed
    private bool _syncingDiscordWebhook;
    private bool _discordSending;
    private CaptureStatus? _shownStatus;   // last state told to the status bar
    private sealed record DiscordRallyOption(int Group, string Name);

    public LiveView(bool otherAccount, ARTimes.Online.SiteSession site)
    {
        InitializeComponent();
        _site = site;
        OtherAccountBanner.Visibility = otherAccount ? Visibility.Visible : Visibility.Collapsed;
        PublicUrlBox.TextChanged += (_, _) => PublicUrlChanged?.Invoke(PublicUrl);
        _site.Changed += RefreshSitePanel;
        _web = new WebServer(BuildStateJson,
            () => (_engine.Matrix.PageTitle, _engine.Matrix.PageDescription));
        _journal = new SessionJournal(SessionsFolder, () => KeptSessions.Count(SessionsFolder, _settings.SessionsKept, DateTime.UtcNow),
            _engine.Matrix.ExportSettings, msg => Dispatcher.BeginInvoke(() => AppendLog(msg)));
        Loaded += OnLoaded;
        Texts.Changed += OnLanguageChanged;
        WheelScroll.Attach(this);   // the wheel keeps scrolling the panels over a text field
    }

    // ---- what the window asks of the screen ----------------------------------

    /// <summary>Raised when the state of the capture changes (dot and text of the
    /// status bar).</summary>
    public event Action<CaptureStatus>? CaptureChanged;

    /// <summary>True while closing would end something running: a connection to a
    /// game server, a replay or a session loading, the web page or its public link.</summary>
    public bool IsCapturing => _engine.State == SnifferState.Connected || _replaying || _loadingSession
                               || _web.Running || _tunnel.Running;

    private void Help_Click(object sender, RoutedEventArgs e)
        => ARTimes.Help.HelpLink.Open(ARTimes.Help.HelpView.Live);

    /// <summary>Called once when the window closes: saves the settings and stops
    /// everything (capture, overlays, web server, tunnel).</summary>
    public void Shutdown()
    {
        if (_shuttingDown) return;
        Texts.Changed -= OnLanguageChanged;
        _site.Changed -= RefreshSitePanel;
        SaveSettings();   // before closing overlays, while their bounds are live
        _shuttingDown = true;
        _stopReplay = true;
        // the overlays are on their own thread, which the end of ARTimes does not close
        foreach (var overlay in _overlays.ToList()) overlay.Close();
        _timer?.Stop();
        // the capture stops first: a packet of the lobby after the session's file is
        // closed would open a new one, and the oldest kept session would go for it
        _engine.Fed -= _journal.Write;
        _sniffer.Dispose();
        _journal.Close();
        _tunnel.Dispose();
        _web.Dispose();
        CaptureChanged?.Invoke(new CaptureStatus(false, ""));
    }

    /// <summary>
    /// /state payload, serialized once per matrix change instead of once per poll
    /// (several viewers × short poll interval would otherwise rebuild the same
    /// JSON). Cache only kept if nothing changed during serialization, so a poll
    /// can never pin a stale snapshot.
    /// </summary>
    private string BuildStateJson()
    {
        string? cached = _stateJson;
        if (cached != null) return cached;
        long version = _engine.Matrix.Version;
        var view = _engine.Matrix.BuildView();
        // privacy: drop nationality before it ever reaches the shared page (the
        // Rows list is freshly built per call, so mutating it here is safe).
        if (_hideNations)
            foreach (var row in view.Rows) row.Nation = row.NationFlag = row.NationName = null;
        view.Events = _siteEvent is { } site ? [site, .. _publicEvents] : _publicEvents;
        string json = JsonSerializer.Serialize(view, JsonOpts);
        if (_engine.Matrix.Version == version)
        {
            _stateJson = json;
            // Re-check AFTER publishing: a change can slip between the check and
            // the assignment (its Changed handler nulls the cache, which we would
            // overwrite with a pre-change snapshot — pinned until the next change).
            // Version bumps before Changed fires, so a second read catches it.
            if (_engine.Matrix.Version != version) _stateJson = null;
        }
        return json;
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => StartCapture();

    /// <summary>Starts the capture: when the screen is first shown, or before, for a
    /// rally launched from Home (the player stays on Home). Once only.</summary>
    public void StartCapture()
    {
        if (_started || _shuttingDown) return;
        _started = true;

        _engine.Log += msg => Dispatcher.BeginInvoke(() => AppendLog(msg));
        _engine.StateChanged += _ => Dispatcher.BeginInvoke(() => UpdateState());
        _engine.Matrix.Changed += OnMatrixChanged;
        _engine.Fed += _journal.Write;
        // a file loaded into a new session replays its own resets: no split then
        _engine.ResetDone += () => _journal.OnReset(split: !_loadingSession);
        _engine.Matrix.SettingsChanged += _journal.SaveSettings;

        _sniffer.Log += msg => Dispatcher.BeginInvoke(() => AppendLog(msg));
        _sniffer.Packet += OnLivePacket;
        _tunnel.Log += msg => Dispatcher.BeginInvoke(() => AppendLog(msg));
        _tunnel.UrlFound += url => Dispatcher.BeginInvoke(() =>
        {
            PublicUrlBox.Text = url;
            RefreshDiscordControls();
            AppendLog(Texts.Get("Live.Log.PublicUrl", url));
        });
        _tunnel.Ready += () => Dispatcher.BeginInvoke(() =>
            AppendLog(Texts.Get("Live.Log.TunnelReady", PublicUrlBox.Text)));
        _tunnel.ExitedUnexpectedly += exitCode => Dispatcher.BeginInvoke(() =>
        {
            // A new Publish may already be in progress by the time this queued
            // notification reaches the UI; never erase that new tunnel's URL.
            if (_shuttingDown || _tunnel.Running) return;
            PublicUrlBox.Text = "";
            PublishBtn.SetResourceReference(ContentProperty, "Live.Publish.Publish");
            RefreshDiscordControls();
            AppendLog(Texts.Get("Live.Log.TunnelEnded", exitCode));
            // A failing cloudflared is the one case where waiting for the 30-day
            // re-check is wrong: look for a newer release right away.
            if (exitCode != 0) EnsureCloudflared(force: true);
        });

        _web.Log += msg => Dispatcher.BeginInvoke(() => AppendLog(msg));

        ApplySettings();   // restore saved options / text
        InitServers();

        // start sniffing
        try
        {
            var ip = RawSocketSniffer.PickLocalIp();
            if (ip == null) { AppendLog(Texts.Get("Live.Log.NoInterface")); }
            else { _sniffer.Start(ip); }
        }
        catch (Exception ex) { AppendLog(Texts.Get("Live.Log.SniffError", ex.Message)); }

        // 1s tick: connection-loss detection
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            _engine.Tick();
            _associations.ExpireTokens(DateTimeOffset.UtcNow);
        };
        _timer.Start();

        UpdateState();

        // pre-download (or refresh) cloudflared in the background
        EnsureCloudflared(force: false);

        if (_settings.LoadProblem != null) AppendLog(_settings.LoadProblem);
        AppendLog(Texts.Get("Live.Log.Ready"));

        // startup restore is done: enable saving and write once now, so the
        // settings file exists from the first run even if the process is later
        // killed instead of closed gracefully.
        _settingsLoaded = true;
        SaveSettings();
        RefreshDiscordControls();
        RefreshSitePanel();
        RunWhenReady();
    }

    private void OnMatrixChanged()
    {
        _stateJson = null;   // next /state poll re-serializes
        if (_loadingSession) return;   // refreshed once the session is loaded
        // page pulls fresh data via /state polling; just refresh the stage list
        Dispatcher.BeginInvoke(() =>
        {
            RebuildStagesIfChanged();
            RefreshDiscordControls();
        });
    }

    /// <summary>Texts the code wrote itself follow a language change; those set
    /// with SetResourceReference follow it on their own.</summary>
    private void OnLanguageChanged()
    {
        if (!_started) return;
        UpdateState();
        _lastStageKey.Clear();
        RebuildStagesIfChanged();   // stage list, rally names of the Discord and Servers lists
        RefreshServers();
        // left alone while pairing, and while it shows a failed pairing's answer
        if (!_pairing && !_pairFailed) RefreshPairKeyInfo();
        _tableOverlay?.SetTitle(Texts.Get("Live.Overlays.Classification"));
        _progressOverlay?.SetTitle(Texts.Get("Live.Overlays.Progress"));
        ShowSiteRally();
        RefreshSitePanel();
    }

    // ---- layout -------------------------------------------------------------

    private void AdvancedSwitch_Changed(object sender, RoutedEventArgs e)
    {
        bool on = AdvancedSwitch.IsChecked == true;
        AdvancedPanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _settings.Advanced = on;
        SaveSettings();
    }

    private Expander[] Panels => [ClassificationPanel, PagePanel, DiscordPanel, OverlaysPanel, SitePanel];

    private void Panel_ExpandedChanged(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource != sender || sender is not Expander { Tag: string name } panel) return;
        _settings.ExpandedPanels.Remove(name);
        if (panel.IsExpanded) _settings.ExpandedPanels.Add(name);
        SaveSettings();
    }

    // ---- UI events -------------------------------------------------------

    private void StartWebBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_web.Running) { StopWeb(); return; }   // button doubles as Stop
        StartWeb();
    }

    /// <summary>Starts the local server on the port shown; false when it could not (said in the log).</summary>
    private bool StartWeb()
    {
        if (!int.TryParse(PortBox.Text.Trim(), out int port) || port < 1 || port > 65535)
        {
            AppendLog(Texts.Get("Live.Log.InvalidPort")); return false;
        }
        try
        {
            _web.Start(port);
            string lan = _sniffer.LocalIp?.ToString() ?? "localhost";
            LocalUrlBox.Text = $"http://{lan}:{port}/";
            StartWebBtn.SetResourceReference(ContentProperty, "Live.Web.Stop");
            PortBox.IsEnabled = false;
            PublishBtn.IsEnabled = true;
            SetOverlayControlsEnabled(true);   // overlays load from the server
            // reopen overlays that were open when the app last closed
            if (_settings.Table.Open) OverlayTableToggle.IsChecked = true;
            if (_settings.Progress.Open) OverlayProgressToggle.IsChecked = true;
            SaveSettings();   // checkpoint the options set before racing
            return true;
        }
        catch (Exception ex) { AppendLog(Texts.Get("Live.Log.WebError", ex.Message)); return false; }
    }

    // overlay controls only make sense while the web server is up (overlays load
    // their page from it) — disabled otherwise
    private void SetOverlayControlsEnabled(bool on)
    {
        OverlayTableToggle.IsEnabled = on;
        TableTopmostToggle.IsEnabled = on;
        TableLockToggle.IsEnabled = on;
        OverlayProgressToggle.IsEnabled = on;
        ProgTopmostToggle.IsEnabled = on;
        ProgLockToggle.IsEnabled = on;
        TableCopyUrlBtn.IsEnabled = on;
        ProgCopyUrlBtn.IsEnabled = on;
    }

    // Copy the OBS Browser Source URL for an overlay view. Uses the LAN IP (so it
    // also works when OBS runs on another PC on the network) and rides the view's
    // configured background opacity in ?bg=, matching the desktop overlay's look.
    private void CopyOverlayUrl(string view, int opacity)
    {
        string host = _sniffer.LocalIp?.ToString() ?? "localhost";
        string url = $"http://{host}:{_web.Port}/?view={view}&bg={opacity}";
        try { Clipboard.SetText(url); AppendLog(Texts.Get("Live.Log.ObsUrlCopied", url)); }
        catch (Exception ex) { AppendLog(Texts.Get("Live.Log.ClipboardError", ex.Message)); }
    }
    private void CopyTableUrl_Click(object sender, RoutedEventArgs e)
        => CopyOverlayUrl("classification", ParseOpacity(TableOpacityBox.Text, _settings.Table.Opacity));
    private void CopyProgUrl_Click(object sender, RoutedEventArgs e)
        => CopyOverlayUrl("progress", ParseOpacity(ProgOpacityBox.Text, _settings.Progress.Opacity));

    private void StopWeb()
    {
        if (_tunnel.Running) StopTunnel();   // tunnel needs the web server; stop it first
        // overlays load from the server: close them so they don't sit blank. This is
        // a FORCED close (server going down), not a user close — capture which were
        // open first, because each Close() fires the Closed handler that flips
        // _settings.*.Open to false; we restore it so a later Start reopens them.
        bool tableWasOpen = _tableOverlay != null;
        bool progWasOpen = _progressOverlay != null;
        _tableOverlay?.Close();
        _progressOverlay?.Close();
        _settings.Table.Open = tableWasOpen;
        _settings.Progress.Open = progWasOpen;
        _web.Stop();
        LocalUrlBox.Text = "";
        StartWebBtn.SetResourceReference(ContentProperty, "Live.Web.Start");
        PortBox.IsEnabled = true;
        PublishBtn.IsEnabled = false;
        SetOverlayControlsEnabled(false);
        SaveSettings();   // persist the preserved open-intent
        AppendLog(Texts.Get("Live.Log.WebStopped"));
    }

    /// <summary>Download or refresh cloudflared in the background, logging progress.</summary>
    private void EnsureCloudflared(bool force)
    {
        _ = CloudflaredRunner.EnsureExeAsync(msg => Dispatcher.BeginInvoke(() => AppendLog(msg)), force)
            .ContinueWith(t =>
            {
                if (t.Exception != null)
                    Dispatcher.BeginInvoke(() => AppendLog(Texts.Get("Live.Log.CloudflaredFailed",
                        t.Exception.GetBaseException().Message)));
            });
    }

    private void PublishBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_tunnel.Running) { StopTunnel(); return; }   // button doubles as Unpublish
        Publish(confirm: true);
    }

    /// <summary>Opens the tunnel to the local server. <paramref name="confirm"/>: the privacy
    /// notice first, unless the host of a rally of the site already agreed to share its page.</summary>
    private void Publish(bool confirm)
    {
        if (!_web.Running) { AppendLog(Texts.Get("Live.Log.StartWebFirst")); return; }
        if (!CloudflaredRunner.IsInstalled)
        {
            AppendLog(Texts.Get("Live.Log.CloudflaredNotReady"));
            return;
        }
        // Privacy notice: a public link exposes third-party data. Confirm first.
        if (confirm && Ask(
                Texts.Get(_hideNations ? "Live.Publish.Confirm.NoNations" : "Live.Publish.Confirm"),
                Texts.Get("Live.Publish.Confirm.Title"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        // A previous quick-tunnel hostname becomes NXDOMAIN as soon as its
        // cloudflared process exits. Do not leave that stale URL visible while a
        // replacement is being requested.
        PublicUrlBox.Text = "";
        RefreshDiscordControls();
        try
        {
            _tunnel.Start(_web.Port);
            PublishBtn.SetResourceReference(ContentProperty, "Live.Publish.Unpublish");
        }
        catch (Exception ex) { AppendLog(Texts.Get("Live.Log.TunnelError", ex.Message)); }
    }

    private void StopTunnel()
    {
        _tunnel.Stop();
        PublicUrlBox.Text = "";
        PublishBtn.SetResourceReference(ContentProperty, "Live.Publish.Publish");
        RefreshDiscordControls();
        AppendLog(Texts.Get("Live.Log.TunnelStopped"));
    }

    // Keep the identity enrichment (nations, name aliases, pseudo↔progression
    // bindings): those replicate only on join / channel-open and won't come back
    // mid-session. Replay (below) still does a full reset — a new capture is a new
    // session.
    private void ResetBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!BoardLockedByRally()) _engine.ManualReset(keepIdentity: true);
    }

    // While a rally of the site is captured, the board is the rally's results: a new
    // session, a loaded one or a change of its groups would send fewer stages, or
    // another race's, in place of the rally's.
    private bool BoardLockedByRally()
    {
        if (_siteRally?.Active != true) return false;
        AppendLog(Texts.Get("Live.Log.BoardLockedDuringRally"));
        return true;
    }

    private void OpenLocalBtn_Click(object sender, RoutedEventArgs e) => OpenUrl(LocalUrlBox.Text);
    private void OpenPublicBtn_Click(object sender, RoutedEventArgs e) => OpenUrl(PublicUrlBox.Text);
    private void CopyPublicBtn_Click(object sender, RoutedEventArgs e) => CopyUrl(PublicUrlBox.Text);

    // ---- Discord ---------------------------------------------------------

    private void DiscordWebhookBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingDiscordWebhook) return;
        _syncingDiscordWebhook = true;
        DiscordWebhookTextBox.Text = DiscordWebhookBox.Password;
        _syncingDiscordWebhook = false;
        // SaveSettings is gated until initial control restoration is finished.
        SaveSettings();
    }

    private void DiscordWebhookTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingDiscordWebhook) return;
        _syncingDiscordWebhook = true;
        DiscordWebhookBox.Password = DiscordWebhookTextBox.Text;
        _syncingDiscordWebhook = false;
        SaveSettings();
    }

    private void DiscordWebhookRevealBtn_Click(object sender, RoutedEventArgs e)
    {
        bool reveal = DiscordWebhookTextBox.Visibility != Visibility.Visible;
        DiscordWebhookTextBox.Visibility = reveal ? Visibility.Visible : Visibility.Collapsed;
        DiscordWebhookBox.Visibility = reveal ? Visibility.Collapsed : Visibility.Visible;
        DiscordWebhookRevealBtn.Content = reveal ? "◉" : "👁";
        DiscordWebhookRevealBtn.SetResourceReference(ToolTipProperty, reveal ? "Live.Discord.Hide" : "Live.Discord.Show");
        if (reveal) DiscordWebhookTextBox.Focus(); else DiscordWebhookBox.Focus();
    }

    private async void DiscordAlertBtn_Click(object sender, RoutedEventArgs e)
    {
        string webhook = DiscordWebhookBox.Password.Trim();
        string publicUrl = AlertUrl;
        if (!TryDiscordWebhook(webhook)) return;
        if (string.IsNullOrWhiteSpace(publicUrl))
        {
            AppendLog(Texts.Get("Live.Log.DiscordNeedsUrl"));
            return;
        }
        await SendDiscordAsync(Texts.Get("Live.Discord.What.Alert"), () => DiscordPublisher.SendLiveAlertAsync(
            webhook, publicUrl, LobbyTitle(), _engine.Matrix.PageDescription));
    }

    private async void DiscordStandingsBtn_Click(object sender, RoutedEventArgs e)
    {
        string webhook = DiscordWebhookBox.Password.Trim();
        if (!TryDiscordWebhook(webhook)) return;
        if (!_web.Running)
        {
            AppendLog(Texts.Get("Live.Log.DiscordStandingsNeedsWeb"));
            return;
        }
        string url = $"http://localhost:{_web.Port}/";
        await SendDiscordAsync(Texts.Get("Live.Discord.What.Standings"), async () =>
        {
            byte[] png = await DiscordPngRenderer.RenderStandingsAsync(url);
            await DiscordPublisher.SendStandingsAsync(webhook, LobbyTitle(), DateTime.Now, png);
        });
    }

    private void DiscordRallyBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        => RefreshDiscordControls();

    private async void DiscordRallyBtn_Click(object sender, RoutedEventArgs e)
    {
        var rally = DiscordRallyBox.SelectedItem as DiscordRallyOption;
        if (rally == null)
        {
            AppendLog(Texts.Get("Live.Log.DiscordSelectRally"));
            return;
        }
        string webhook = DiscordWebhookBox.Password.Trim();
        if (!TryDiscordWebhook(webhook)) return;
        if (!_web.Running)
        {
            AppendLog(Texts.Get("Live.Log.DiscordRallyNeedsWeb"));
            return;
        }
        string url = $"http://localhost:{_web.Port}/";
        await SendDiscordAsync(Texts.Get("Live.Discord.What.Rally", rally.Name), async () =>
        {
            byte[] png = await DiscordPngRenderer.RenderRallyAsync(url, rally.Group);
            await DiscordPublisher.SendRallyAsync(webhook, LobbyTitle(), rally.Name, DateTime.Now, png);
        });
    }

    // A webhook of Discord only: the messages carry the page's address and the drivers'
    // names, which go nowhere else.
    private bool TryDiscordWebhook(string webhook)
    {
        if (Uri.TryCreate(webhook, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            && uri.IsDefaultPort
            && (uri.Host is "discord.com" or "discordapp.com" or "canary.discord.com" or "ptb.discord.com")
            && uri.AbsolutePath.StartsWith("/api/webhooks/", StringComparison.Ordinal))
            return true;
        AppendLog(Texts.Get("Live.Log.DiscordInvalidWebhook"));
        return false;
    }

    private string LobbyTitle()
    {
        string title = _engine.Matrix.PageTitle.Trim();
        return title.Length > 0 ? title : Product.Name;
    }

    private async Task SendDiscordAsync(string what, Func<Task> send)
    {
        _discordSending = true;
        RefreshDiscordControls();
        try
        {
            await send();
            AppendLog(Texts.Get("Live.Log.DiscordSent", what));
        }
        catch (Exception ex)
        {
            AppendLog(Texts.Get("Live.Log.DiscordError", what, ex.Message));
        }
        finally
        {
            _discordSending = false;
            RefreshDiscordControls();
        }
    }

    /// <summary>The link the Discord alert gives: the page the site serves for a rally
    /// launched from Home, else the tunnel's.</summary>
    private string AlertUrl => SiteLivePage?.AbsoluteUri ?? (_tunnel.Running ? PublicUrlBox.Text.Trim() : "");

    private void RefreshDiscordControls()
    {
        if (DiscordAlertBtn == null || DiscordStandingsBtn == null || DiscordRallyBtn == null) return;
        if (_discordSending)
        {
            DiscordAlertBtn.IsEnabled = false;
            DiscordStandingsBtn.IsEnabled = false;
            DiscordRallyBox.IsEnabled = false;
            DiscordRallyBtn.IsEnabled = false;
            return;
        }
        DiscordAlertBtn.IsEnabled = AlertUrl.Length > 0;
        DiscordStandingsBtn.IsEnabled = _engine.Matrix.BuildView().AllStages.Any(stage => stage.Group > 0);
        DiscordRallyBox.IsEnabled = DiscordRallyBox.Items.Count > 0;
        DiscordRallyBtn.IsEnabled = DiscordRallyBox.SelectedItem is DiscordRallyOption;
    }

    private void CopyUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) { AppendLog(Texts.Get("Live.Log.NoUrl")); return; }
        try { Clipboard.SetText(url); AppendLog(Texts.Get("Live.Log.LinkCopied")); }
        catch (Exception ex) { AppendLog(Texts.Get("Live.Log.CopyError", ex.Message)); }
    }

    private void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) { AppendLog(Texts.Get("Live.Log.NoUrl")); return; }
        try
        {
            Shell.Open(url);
        }
        catch (Exception ex) { AppendLog(Texts.Get("Live.Log.OpenUrlError", ex.Message)); }
    }

    private void OnLivePacket(string ip, int port, byte[] payload)
    {
        if (_replaying) return;   // ignore live traffic while replaying a file
        var now = DateTime.UtcNow;
        lock (_liveGate)
        {
            if (_holdLive)
            {
                if (_heldLive.Count < MaxHeldLive) _heldLive.Enqueue((ip, port, payload, now));
                return;
            }
            _engine.OnPacket(ip, port, payload, now);
        }
    }

    // ---- sessions ----------------------------------------------------------

    internal static string SessionsFolder => DataFolder.File("sessions");

    private async void LoadSessionBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_replaying || _loadingSession || BoardLockedByRally()) return;
        var dlg = new OpenFileDialog
        {
            Title = Texts.Get("Live.Session.Load.Title"),
            Filter = Texts.Get("Live.PcapFilter"),
            InitialDirectory = Directory.Exists(SessionsFolder) ? SessionsFolder : ""
        };
        if (ShowDialog(dlg) != true) return;
        string file = dlg.FileName;
        string? unreadable = PcapReplay.CheckHeader(file);
        if (unreadable != null)
        {
            AppendLog(Texts.Get("Live.Log.SessionNotLoaded", unreadable));
            return;
        }
        if (_engine.Matrix.BuildView().AllStages.Count > 0)
        {
            var confirm = Ask(Texts.Get("Live.Session.Load.Confirm"), Texts.Get("Live.Session.Load.Confirm.Title"),
                MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
            if (confirm != MessageBoxResult.OK) return;
        }
        await LoadSessionFileAsync(file);
    }

    /// <summary>Rebuilds the board from a session file (or any capture), live packets
    /// held meanwhile and replayed after it.</summary>
    private async Task LoadSessionFileAsync(string file)
    {
        // A file of the sessions folder goes on as it is; any other capture is
        // copied into a new session file as it loads.
        bool continueFile = string.Equals(Path.GetDirectoryName(Path.GetFullPath(file)),
            Path.GetFullPath(SessionsFolder), StringComparison.OrdinalIgnoreCase);
        var settings = SessionJournal.ReadSettings(file);
        _loadingSession = true;
        lock (_liveGate) _holdLive = true;
        SetSessionButtons(false);
        _journal.Close();
        _journal.Paused = continueFile;
        _engine.ManualReset();
        AppendLog(Texts.Get("Live.Log.SessionLoading", file));
        try
        {
            long count = await Task.Run(() => SessionJournal.Load(_engine, file, settings));
            _engine.Matrix.SetPacketTime(DateTime.UtcNow, recorded: false);   // the file's moment is over
            if (continueFile) _journal.Continue(file, settings);
            _journal.Paused = false;
            _journal.SaveSettings();
            int stages = _engine.Matrix.BuildView().AllStages.Count;
            AppendLog(Texts.Get("Live.Log.SessionLoaded", count, stages)
                      + (settings == null ? " " + Texts.Get("Live.Log.SessionNoSettings") : ""));
        }
        catch (Exception ex)
        {
            _journal.Close();
            _journal.Paused = false;
            AppendLog(Texts.Get("Live.Log.SessionNotLoaded", ex.Message));
        }
        finally
        {
            int held;
            lock (_liveGate)
            {
                held = _heldLive.Count;
                while (_heldLive.TryDequeue(out var packet))
                    _engine.OnPacket(packet.ip, packet.port, packet.payload, packet.utc);
                _holdLive = false;
            }
            if (held > 0) AppendLog(Texts.Get("Live.Log.HeldPackets", held));
            _loadingSession = false;
            SetSessionButtons(true);
            OnMatrixChanged();
        }
    }

    private void OpenSessionsFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(SessionsFolder);

    private void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Shell.Open(folder);
        }
        catch (Exception ex) { AppendLog(Texts.Get("Live.Log.OpenFolderError", ex.Message)); }
    }

    private void SetSessionButtons(bool enabled)
    {
        LoadSessionBtn.IsEnabled = enabled;
        ResetBtn.IsEnabled = enabled;
        ReplayBtn.IsEnabled = enabled;
    }

    private async void ReplayBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_replaying) { _stopReplay = true; return; }   // button doubles as Stop replay
        if (_loadingSession) return;
        if (_siteRally?.Active == true)
        {
            // a replay would be captured as the launched rally and sent with it
            AppendLog(Texts.Get("Live.Log.NoReplayDuringRally"));
            return;
        }
        var dlg = new OpenFileDialog
        {
            Title = Texts.Get("Live.Debug.Replay.Title"),
            Filter = Texts.Get("Live.PcapFilter"),
            InitialDirectory = Directory.Exists(SessionsFolder) ? SessionsFolder : ""
        };
        if (ShowDialog(dlg) != true) return;
        string file = dlg.FileName;

        _replaying = true;
        _stopReplay = false;
        ReplayBtn.SetResourceReference(ContentProperty, "Live.Debug.StopReplay");
        LoadSessionBtn.IsEnabled = false;
        // a debug replay is not a session: the current one ends, the replay is not
        // recorded, and live traffic after it starts a new session file
        _journal.Close();
        _journal.Paused = true;
        _engine.ManualReset();

        // Pace the replay so the evolution is visible on the page: after each
        // packet that actually changes the classification (a finisher, a new run
        // or a stage label), wait the configured pause. 0 = replay full speed.
        double pause = 0;
        string pauseText = ReplayPauseBox.Text.Trim().Replace(',', '.');
        if (double.TryParse(pauseText, NumberStyles.Float, CultureInfo.InvariantCulture, out double pv) && pv >= 0)
            pause = pv;

        AppendLog(Texts.Get("Live.Log.Replaying", file, pause.ToString("0.##", CultureInfo.CurrentCulture)));
        bool stopped = false;
        try
        {
            int count = await Task.Run(async () =>
            {
                int c = 0;
                var delay = TimeSpan.FromSeconds(pause);
                foreach (var (ip, port, payload, utc) in PcapReplay.ReadUdp(file))
                {
                    if (_stopReplay) { stopped = true; break; }
                    long before = _engine.Matrix.Version;
                    _engine.OnPacket(ip, port, payload, utc, recorded: true);
                    c++;
                    if (pause > 0 && _engine.Matrix.Version != before) await Task.Delay(delay);
                }
                return c;
            });
            AppendLog(Texts.Get(stopped ? "Live.Log.ReplayStopped" : "Live.Log.ReplayDone", count));
        }
        catch (Exception ex) { AppendLog(Texts.Get("Live.Log.ReplayError", ex.Message)); }
        finally
        {
            _replaying = false;
            _stopReplay = false;
            _engine.Matrix.SetPacketTime(DateTime.UtcNow, recorded: false);
            _journal.Paused = false;
            ReplayBtn.SetResourceReference(ContentProperty, "Live.Debug.Replay");
            LoadSessionBtn.IsEnabled = true;
        }
    }

    private void ReplayPauseStep_Click(object sender, RoutedEventArgs e)
    {
        double step = double.Parse((string)((Button)sender).Tag, CultureInfo.InvariantCulture);
        string text = ReplayPauseBox.Text.Trim().Replace(',', '.');
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double cur);
        double next = Math.Max(0, Math.Round(cur + step, 1));
        ReplayPauseBox.Text = next.ToString("0.#", CultureInfo.InvariantCulture);
    }

    private void HideSplits_Changed(object sender, RoutedEventArgs e) => _engine?.Matrix.HideSplits = HideSplitsCheck.IsChecked == true;

    private void DnfNoRejoin_Changed(object sender, RoutedEventArgs e)
    {
        bool enabled = DnfNoRejoinCheck.IsChecked == true;
        PenaltyPanel?.IsEnabled = !enabled;
        _engine?.Matrix.DnfNoRejoin = enabled;
        RefreshSettingWarnings();
    }

    private void ProgressFixed_Changed(object sender, RoutedEventArgs e) => _engine?.Matrix.ProgressFixed = ProgressFixedCheck.IsChecked == true;

    private void HideNations_Changed(object sender, RoutedEventArgs e)
    {
        _hideNations = HideNationsCheck.IsChecked == true;
        _stateJson = null;   // re-serialize the shared view with the new privacy setting
    }

    private void PenaltyBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_engine == null) return;   // designer / pre-init safety
        string text = PenaltyBox.Text.Trim().Replace(',', '.');
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds)
            && seconds >= 0 && seconds <= MaxPenaltySeconds)
            _engine.Matrix.PenaltySeconds = seconds;
        RefreshSettingWarnings();
    }

    private void ProgressWindowBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_engine == null) return;   // designer / pre-init safety
        string text = ProgressWindowBox.Text.Trim().Replace(',', '.');
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double km) && km >= 0.1 && km <= 50)
            _engine.Matrix.ProgressWindowKm = km;
    }

    // classification: fit+zoom on WIDTH, height only reveals more rows
    private void OverlayTableToggle_Checked(object sender, RoutedEventArgs e)
    {
        var o = OpenOverlay("classification", Texts.Get("Live.Overlays.Classification"), 380, 620, "table", false,
            OverlayTableToggle, _settings.Table);
        _tableOverlay = o;
        if (o == null) return;
        _settings.Table.Open = true;
        o.Closed += () => { if (_shuttingDown) return; CaptureBounds(o, _settings.Table); _settings.Table.Open = false; _tableOverlay = null; OverlayTableToggle.IsChecked = false; SaveSettings(); };
        SaveSettings();
    }
    private void OverlayTableToggle_Unchecked(object sender, RoutedEventArgs e) => _tableOverlay?.Close();

    // progress: fit+zoom on HEIGHT, width stretches the bar length
    private void OverlayProgressToggle_Checked(object sender, RoutedEventArgs e)
    {
        var o = OpenOverlay("progress", Texts.Get("Live.Overlays.Progress"), 960, 150, ".progwrap", true,
            OverlayProgressToggle, _settings.Progress);
        _progressOverlay = o;
        if (o == null) return;
        _settings.Progress.Open = true;
        o.Closed += () => { if (_shuttingDown) return; CaptureBounds(o, _settings.Progress); _settings.Progress.Open = false; _progressOverlay = null; OverlayProgressToggle.IsChecked = false; SaveSettings(); };
        SaveSettings();
    }
    private void OverlayProgressToggle_Unchecked(object sender, RoutedEventArgs e) => _progressOverlay?.Close();

    private Overlay? OpenOverlay(string view, string title, double w, double h,
                                 string? fitSelector, bool byHeight, ToggleButton toggle, OverlayState saved)
    {
        if (!_web.Running)
        {
            AppendLog(Texts.Get("Live.Log.OverlayNeedsWeb"));
            toggle.IsChecked = false;
            return null;
        }
        // localhost: the overlay runs on this PC, no need for the LAN IP. bg= sets
        // the initial background opacity so the first paint is already correct.
        string url = $"http://localhost:{_web.Port}/?view={view}&bg={saved.Opacity}";
        try
        {
            var overlay = new Overlay(url, title, w, h, fitSelector, byHeight, saved);
            overlay.Closed += () => _overlays.Remove(overlay);
            _overlays.Add(overlay);
            overlay.Show();
            overlay.SetTopmost(saved.Topmost);          // apply THIS overlay's state
            overlay.SetClickThrough(saved.Locked);
            overlay.SetBackgroundOpacity(saved.Opacity);
            return overlay;
        }
        catch (Exception ex) { AppendLog(Texts.Get("Live.Log.OverlayError", ex.Message)); toggle.IsChecked = false; return null; }
    }

    private static void CaptureBounds(Overlay o, OverlayState s)
    {
        // where the player put it, not where a display-mode change left the window
        var placed = o.PlacedBounds;
        s.Left = placed.Left; s.Top = placed.Top;
        s.Width = placed.Width; s.Height = placed.Height;
    }

    // ---- per-overlay chrome (topmost / lock / opacity), applied to the live
    //      window if open and always persisted ---------------------------------
    private void TableTopmost_Changed(object sender, RoutedEventArgs e)
    {
        _settings.Table.Topmost = TableTopmostToggle.IsChecked == true;
        _tableOverlay?.SetTopmost(_settings.Table.Topmost);
        SaveSettings();
    }
    private void TableLock_Changed(object sender, RoutedEventArgs e)
    {
        _settings.Table.Locked = TableLockToggle.IsChecked == true;
        _tableOverlay?.SetClickThrough(_settings.Table.Locked);
        SaveSettings();
    }
    private void ProgTopmost_Changed(object sender, RoutedEventArgs e)
    {
        _settings.Progress.Topmost = ProgTopmostToggle.IsChecked == true;
        _progressOverlay?.SetTopmost(_settings.Progress.Topmost);
        SaveSettings();
    }
    private void ProgLock_Changed(object sender, RoutedEventArgs e)
    {
        _settings.Progress.Locked = ProgLockToggle.IsChecked == true;
        _progressOverlay?.SetClickThrough(_settings.Progress.Locked);
        SaveSettings();
    }

    private void TableOpacity_Changed(object sender, TextChangedEventArgs e)
        => ApplyOverlayOpacity(TableOpacityBox, _settings.Table, _tableOverlay);
    private void ProgOpacity_Changed(object sender, TextChangedEventArgs e)
        => ApplyOverlayOpacity(ProgOpacityBox, _settings.Progress, _progressOverlay);
    private void TableOpacityStep_Click(object sender, RoutedEventArgs e) => StepOpacity(TableOpacityBox, sender);
    private void ProgOpacityStep_Click(object sender, RoutedEventArgs e) => StepOpacity(ProgOpacityBox, sender);

    private void ApplyOverlayOpacity(TextBox box, OverlayState s, Overlay? o)
    {
        int pct = ParseOpacity(box.Text, s.Opacity);
        s.Opacity = pct;
        o?.SetBackgroundOpacity(pct);
        SaveSettings();
    }
    // steppers just nudge the text by ±10 (clamped); the box's TextChanged then
    // applies + persists it.
    private static void StepOpacity(TextBox box, object sender)
    {
        int step = int.Parse((string)((Button)sender).Tag, CultureInfo.InvariantCulture);
        int next = Math.Clamp(ParseOpacity(box.Text, 80) + step, 0, 100);
        box.Text = next.ToString(CultureInfo.InvariantCulture);
    }
    private static int ParseOpacity(string text, int fallback)
        => int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)
           ? Math.Clamp(v, 0, 100) : fallback;

    private void PageTitleBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_engine == null) return;   // designer / pre-init safety
        _engine.Matrix.PageTitle = PageTitleBox.Text;
    }

    private void PageDescBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_engine == null) return;
        _engine.Matrix.PageDescription = PageDescBox.Text;
    }

    private void PenaltyStep_Click(object sender, RoutedEventArgs e)
    {
        double step = double.Parse((string)((Button)sender).Tag, CultureInfo.InvariantCulture);
        string text = PenaltyBox.Text.Trim().Replace(',', '.');
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double cur);
        double next = Math.Min(MaxPenaltySeconds, Math.Max(0, Math.Round(cur + step)));
        PenaltyBox.Text = next.ToString(CultureInfo.InvariantCulture);
    }

    private void ProgressWindowStep_Click(object sender, RoutedEventArgs e)
    {
        double step = double.Parse((string)((Button)sender).Tag, CultureInfo.InvariantCulture);
        string text = ProgressWindowBox.Text.Trim().Replace(',', '.');
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double cur);
        double next = Math.Max(0.1, Math.Round(cur + step, 1));
        ProgressWindowBox.Text = next.ToString("0.0", CultureInfo.InvariantCulture);
    }

    // ---- stage checkboxes ------------------------------------------------

    private void RebuildStagesIfChanged()
    {
        var view = _engine.Matrix.BuildView();
        var key = view.AllStages.Select(s => s.Id + "=" + s.Name + "=" + s.Group + "=" + s.GroupName + "=" + s.Discarded).ToList();
        if (key.SequenceEqual(_lastStageKey)) return;   // avoid churn
        _lastStageKey = key;
        RefreshDiscordRallies(view);
        RefreshServerSelections(view);
        RefreshSiteGroups(view);

        StagesPanel.Children.Clear();
        foreach (var stage in view.AllStages)
            if (_knownStageIds.Add(stage.Id) && !stage.Discarded) _selectedStageIds.Add(stage.Id);
        _selectedStageIds.RemoveWhere(id => !view.AllStages.Any(s => s.Id == id));
        if (view.AllStages.Count == 0)
        {
            _knownStageIds.Clear();
            _collapsedStageGroups.Clear();
            var none = new TextBlock();
            none.SetResourceReference(TextBlock.TextProperty, "Live.Stages.None");
            none.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Muted");
            StagesPanel.Children.Add(none);
            RefreshSelectAll(0);
            return;
        }

        foreach (var group in view.AllStages.Where(s => s.Group > 0)
                     .GroupBy(s => s.Group).OrderBy(g => g.Key))
        {
            bool collapsed = _collapsedStageGroups.Contains(group.Key);
            var toggle = new Button
            {
                Content = collapsed ? "+" : "−",
                Tag = group.Key,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 4, 6, 1),
                Padding = new Thickness(2, 0, 2, 0)
            };
            toggle.Click += StageGroupExpand_Click;
            var selectGroup = new CheckBox
            {
                IsChecked = group.All(stage => _selectedStageIds.Contains(stage.Id)),
                Tag = group.Select(stage => stage.Id).ToList(),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 4, 6, 1)
            };
            selectGroup.SetResourceReference(ToolTipProperty, "Live.Stages.GroupSelect.Tip");
            selectGroup.Checked += StageGroupSelection_Changed;
            selectGroup.Unchecked += StageGroupSelection_Changed;
            var name = new TextBox
            {
                Text = group.First().GroupName,
                Tag = group.Key,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            name.SetResourceReference(ToolTipProperty, "Live.Stages.GroupName.Tip");
            name.LostKeyboardFocus += StageGroupName_LostKeyboardFocus;
            name.KeyDown += StageGroupName_KeyDown;
            var header = new DockPanel { Margin = new Thickness(0, 4, 0, 1) };
            DockPanel.SetDock(toggle, Dock.Left);
            DockPanel.SetDock(selectGroup, Dock.Left);
            header.Children.Add(toggle);
            header.Children.Add(selectGroup);
            header.Children.Add(name);
            StagesPanel.Children.Add(header);
            if (!collapsed)
                foreach (var stage in group) AddStageSelection(stage, 16);
        }
        foreach (var stage in view.AllStages.Where(s => s.Group == 0))
            AddStageSelection(stage, 0);

        RefreshSelectAll(view.AllStages.Count);
    }

    private void RefreshSelectAll(int stageCount)
        => StageSelectAllBtn.SetResourceReference(ContentProperty,
            _selectedStageIds.Count < stageCount ? "Live.Stages.SelectAll" : "Live.Stages.UnselectAll");

    /// <summary>A rally of the Discord and Servers lists: its name, or "Rally n".</summary>
    private static string RallyName(IGrouping<int, StageInfo> group)
        => string.IsNullOrWhiteSpace(group.First().GroupName)
            ? Texts.Get("Live.Rally", group.Key) : group.First().GroupName;

    private void RefreshDiscordRallies(MatrixView view)
    {
        if (DiscordRallyBox == null) return;
        int? selectedGroup = (DiscordRallyBox.SelectedItem as DiscordRallyOption)?.Group;
        var rallies = view.AllStages.Where(stage => stage.Group > 0)
            .GroupBy(stage => stage.Group)
            .OrderBy(group => group.Key)
            .Select(group => new DiscordRallyOption(group.Key, RallyName(group)))
            .ToList();
        // Group 0 = the page's "All stages" board (the host's published selection).
        if (view.AllStages.Count > 0)
            rallies.Insert(0, new DiscordRallyOption(0, Texts.Get("Live.AllStages")));
        DiscordRallyBox.ItemsSource = rallies;
        DiscordRallyBox.SelectedItem = rallies.FirstOrDefault(rally => rally.Group == selectedGroup)
            ?? rallies.FirstOrDefault();
    }

    private void AddStageSelection(StageInfo stage, double leftMargin)
    {
        var label = new TextBlock
        {
            Text = stage.Name,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = stage.Name
        };
        var checkBox = new CheckBox
        {
            Content = label,
            IsChecked = _selectedStageIds.Contains(stage.Id),
            Margin = new Thickness(leftMargin, 2, 0, 2),
            Tag = stage.Id
        };
        checkBox.Checked += StageSelection_Changed;
        checkBox.Unchecked += StageSelection_Changed;
        StagesPanel.Children.Add(checkBox);
    }

    private void StageSelection_Changed(object sender, RoutedEventArgs e)
    {
        var checkBox = (CheckBox)sender;
        if (checkBox.IsChecked == true) _selectedStageIds.Add((string)checkBox.Tag);
        else _selectedStageIds.Remove((string)checkBox.Tag);
        _engine.Matrix.SetDiscarded((string)checkBox.Tag, checkBox.IsChecked != true);
        RefreshSelectAll(_engine.Matrix.BuildView().AllStages.Count);
    }

    private void StageGroupExpand_Click(object sender, RoutedEventArgs e)
    {
        int group = (int)((Button)sender).Tag;
        if (!_collapsedStageGroups.Add(group)) _collapsedStageGroups.Remove(group);
        _lastStageKey.Clear();
        RebuildStagesIfChanged();
    }

    private void StageGroupSelection_Changed(object sender, RoutedEventArgs e)
    {
        var checkBox = (CheckBox)sender;
        if (checkBox.Tag is not List<string> ids) return;
        bool selected = checkBox.IsChecked == true;
        foreach (string id in ids)
        {
            if (selected) _selectedStageIds.Add(id); else _selectedStageIds.Remove(id);
            _engine.Matrix.SetDiscarded(id, !selected);
        }
        RefreshSelectAll(_engine.Matrix.BuildView().AllStages.Count);
    }

    private void CommitStageGroupName(TextBox textBox)
        => _engine.Matrix.SetGroupName((int)textBox.Tag, textBox.Text);

    private void StageGroupName_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        => CommitStageGroupName((TextBox)sender);

    private void StageGroupName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitStageGroupName((TextBox)sender);
        Keyboard.ClearFocus();
        e.Handled = true;
    }

    private void StageSelectAll_Click(object sender, RoutedEventArgs e)
    {
        var stages = _engine.Matrix.BuildView().AllStages;
        if (_selectedStageIds.Count < stages.Count)
            foreach (var stage in stages) _selectedStageIds.Add(stage.Id);
        else _selectedStageIds.Clear();
        foreach (var stage in stages)
            _engine.Matrix.SetDiscarded(stage.Id, !_selectedStageIds.Contains(stage.Id));
        _lastStageKey.Clear();
        RebuildStagesIfChanged();
    }

    private HashSet<string> SelectedGroupStages() => _selectedStageIds;

    private void GroupStages_Click(object sender, RoutedEventArgs e)
    {
        if (BoardLockedByRally()) return;
        var selected = SelectedGroupStages().ToList();
        if (selected.Count == 0) { AppendLog(Texts.Get("Live.Log.SelectToGroup")); return; }
        _engine.Matrix.GroupStages(selected, ActiveEventName());
    }

    private void UngroupStages_Click(object sender, RoutedEventArgs e)
    {
        if (!BoardLockedByRally()) _engine.Matrix.UngroupStages(SelectedGroupStages());
    }

    // ---- helpers ---------------------------------------------------------

    private void UpdateState()
    {
        bool connected = _engine.State == SnifferState.Connected;
        StateText.SetResourceReference(TextBlock.TextProperty, connected ? "Live.State.Connected" : "Live.State.Searching");
        StateDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, connected ? "Brush.Accent" : "Brush.Faint");
        ServerText.Text = connected ? Texts.Get("Live.State.Server", _engine.ServerIp, _engine.ServerPort) : "";

        // the status bar of the window: the same state, in short
        var status = new CaptureStatus(connected, connected
            ? Texts.Get("Live.Status.Connected", _engine.ServerIp, _engine.ServerPort)
            : Texts.Get("Live.State.Searching"));
        if (status == _shownStatus) return;
        _shownStatus = status;
        CaptureChanged?.Invoke(status);
    }

    private void AppendLog(string message)
    {
        AppLog.Info("live", message);
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        ConsoleBox.AppendText(line + "\r\n");
        LastMessageText.Text = line;
        LastMessageText.ToolTip = message;
        LastMessageText.Visibility = Visibility.Visible;
        // long-session guard: keep the log box bounded (drop the oldest half)
        if (ConsoleBox.Text.Length > 400_000)
            ConsoleBox.Text = ConsoleBox.Text[^200_000..];
        ConsoleBox.ScrollToEnd();
    }

    // Dialogs are owned by the window that shows this screen.
    private MessageBoxResult Ask(string text, string title, MessageBoxButton buttons, MessageBoxImage image,
                                 MessageBoxResult byDefault)
    {
        var answer = Window.GetWindow(this) is Window owner
            ? MessageBox.Show(owner, text, title, buttons, image, byDefault)
            : MessageBox.Show(text, title, buttons, image, byDefault);
        AppLog.Info("live", $"Asked \"{title}\": {text}\n  answer: {answer}");
        return answer;
    }

    private bool? ShowDialog(CommonDialog dialog)
        => Window.GetWindow(this) is Window owner ? dialog.ShowDialog(owner) : dialog.ShowDialog();

    // ---- settings persistence -------------------------------------------

    // push saved values into the controls; their TextChanged/Checked handlers
    // then propagate to the engine (pct, progression window, gating, nations…).
    private void ApplySettings()
    {
        var inv = CultureInfo.InvariantCulture;
        PortBox.Text = _settings.Port.ToString(inv);
        PenaltyBox.Text = _settings.PenaltySeconds.ToString(inv);
        DnfNoRejoinCheck.IsChecked = _settings.DnfNoRejoin;
        ProgressWindowBox.Text = _settings.ProgressWindowKm.ToString("0.0", inv);
        ProgressFixedCheck.IsChecked = _settings.ProgressFixed;
        ReplayPauseBox.Text = _settings.ReplayPause.ToString(inv);
        HideSplitsCheck.IsChecked = _settings.HideSplits;
        HideNationsCheck.IsChecked = _settings.HideNations;
        PageTitleBox.Text = _settings.PageTitle;
        PageDescBox.Text = _settings.PageDescription;
        DiscordWebhookBox.Password = _settings.DiscordWebhook;
        // per-overlay chrome
        TableTopmostToggle.IsChecked = _settings.Table.Topmost;
        TableLockToggle.IsChecked = _settings.Table.Locked;
        TableOpacityBox.Text = _settings.Table.Opacity.ToString(inv);
        ProgTopmostToggle.IsChecked = _settings.Progress.Topmost;
        ProgLockToggle.IsChecked = _settings.Progress.Locked;
        ProgOpacityBox.Text = _settings.Progress.Opacity.ToString(inv);
        // layout of the screen
        AdvancedSwitch.IsChecked = _settings.Advanced;
        var expanded = _settings.ExpandedPanels.ToHashSet();
        foreach (var panel in Panels) panel.IsExpanded = panel.Tag is string name && expanded.Contains(name);
    }

    private void SaveSettings()
    {
        // ignore the control-change churn ApplySettings() causes during load;
        // real saves only after startup has finished restoring the controls.
        if (!_settingsLoaded) return;
        if (int.TryParse(PortBox.Text.Trim(), out int port)) _settings.Port = port;
        // during a rally of the site the board takes the game's classification: the
        // organiser's own choices stay as they were saved
        if (_lockedClassification is null)
        {
            _settings.PenaltySeconds = ParseD(PenaltyBox.Text, _settings.PenaltySeconds);
            _settings.DnfNoRejoin = DnfNoRejoinCheck.IsChecked == true;
        }
        _settings.ProgressWindowKm = ParseD(ProgressWindowBox.Text, _settings.ProgressWindowKm);
        _settings.ProgressFixed = ProgressFixedCheck.IsChecked == true;
        _settings.ReplayPause = ParseD(ReplayPauseBox.Text, _settings.ReplayPause);
        _settings.HideSplits = HideSplitsCheck.IsChecked == true;
        _settings.HideNations = HideNationsCheck.IsChecked == true;
        _settings.PageTitle = PageTitleBox.Text;
        _settings.PageDescription = PageDescBox.Text;
        // unchanged, it stays as kept: a webhook this Windows account cannot decrypt
        // (an administrator of another account, for Live) shows empty, and is not erased
        if (DiscordWebhookBox.Password != _settings.DiscordWebhook) _settings.DiscordWebhook = DiscordWebhookBox.Password;
        // per-overlay chrome (topmost / locked / opacity are written on change too,
        // this keeps them in sync on a full save)
        _settings.Table.Topmost = TableTopmostToggle.IsChecked == true;
        _settings.Table.Locked = TableLockToggle.IsChecked == true;
        _settings.Table.Opacity = ParseOpacity(TableOpacityBox.Text, _settings.Table.Opacity);
        _settings.Progress.Topmost = ProgTopmostToggle.IsChecked == true;
        _settings.Progress.Locked = ProgLockToggle.IsChecked == true;
        _settings.Progress.Opacity = ParseOpacity(ProgOpacityBox.Text, _settings.Progress.Opacity);
        // capture live bounds of still-open overlays (closed ones kept their last)
        if (_tableOverlay != null) { CaptureBounds(_tableOverlay, _settings.Table); _settings.Table.Open = true; }
        if (_progressOverlay != null) { CaptureBounds(_progressOverlay, _settings.Progress); _settings.Progress.Open = true; }
        _settings.Save();
    }

    private static double ParseD(string text, double fallback)
        => double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float,
                           CultureInfo.InvariantCulture, out double v) ? v : fallback;

    private bool _shuttingDown;   // suppresses the overlay Closed handlers during app exit,
                                  // so the Open=true saved just before survives to next launch
}
