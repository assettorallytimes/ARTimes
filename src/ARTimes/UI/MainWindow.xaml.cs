using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ACRSaveManager.Services;
using ARTimes.Help;
using ARTimes.Home;
using ARTimes.Live;
using ARTimes.Online;
using ARTimes.Rallies;
using ARTimes.Settings;
using ARTimes.Site;

namespace ARTimes.UI;

public partial class MainWindow : Window, IRallyHost
{
    private readonly AppSettings _settings;
    private readonly Elevation.Launch _launch;
    private readonly Dictionary<string, UserControl> _screens = [];
    private readonly DispatcherTimer _gameTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private LiveView? _live;
    private RalliesView? _rallies;

    public MainWindow(AppSettings settings, Elevation.Launch launch)
    {
        _settings = settings;
        _launch = launch;
        _site = new SiteSession { OtherAccount = Elevation.ChangedAccount(launch) };
        InitializeComponent();

        Title = Product.Name + " " + Product.Version;   // so that bug reports carry a version
        VersionText.Text = Product.Version;
        AdminText.Visibility = Elevation.IsAdministrator ? Visibility.Visible : Visibility.Collapsed;

        RestoreWindowBounds();   // before the window shows: no flicker
        SyncMaximizeGlyph();

        // the Live screen after a relaunch from it, else always Home (a launch from Home
        // stays there: its capture shows Live only while it starts)
        (launch.OpenLive ? NavLive : NavHome).IsChecked = true;

        HelpLink.Requested += ShowHelp;
        _site.Changed += ShowAccount;
        Texts.Changed += ShowAccount;
        Texts.Changed += ShowRun;
        Texts.Changed += ShowUpdate;
        _site.Changed += CheckUpdateForTheSite;
        _site.Changed += ShowUpdate;       // the site refusing this version keeps the banner

        _gameTimer.Tick += async (_, _) => await RefreshGameAsync();
        Loaded += async (_, _) =>
        {
            StartUpdateChecks();
            await RefreshGameAsync();
            _gameTimer.Start();
            // the key first: what a launch left on disk is sent with it. The capture
            // does not wait for the site's answer: the lobby may be created meanwhile
            var check = _site.LoadKey() ? _site.CheckAsync() : Task.CompletedTask;
            await CarryOnLaunchAsync();
            await check;
        };
        // back from the Explorer, maybe: after the click that brought the window back
        Activated += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_rallies is { IsVisible: true } rallies) rallies.ReloadIfChanged();
        });
        Closing += OnClosing;
        Application.Current.SessionEnding += OnSessionEnding;
    }

    // ══════════════════════════════════════════════════════════════════════════
    // Screens
    // ══════════════════════════════════════════════════════════════════════════

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string name }) return;
        Screen.Content = ScreenNamed(name);
    }

    private UserControl ScreenNamed(string name)
    {
        if (_screens.TryGetValue(name, out var screen)) return screen;
        screen = name switch
        {
            "Live" => CreateLive(),
            "Rallies" => _rallies = new RalliesView(),
            "Settings" => Settings(),
            "Help" => new HelpView(),
            _ => new HomeView(this),
        };
        _screens[name] = screen;
        return screen;
    }

    /// <summary>The Help, at the section a screen asked for.</summary>
    private void ShowHelp(string section)
    {
        NavHelp.IsChecked = true;
        ((HelpView)ScreenNamed("Help")).ShowSection(section);
    }

    /// <summary>The live capture needs administrator rights: without them, the Live
    /// screen only offers to restart ARTimes elevated.</summary>
    private UserControl CreateLive()
    {
        if (!Elevation.IsAdministrator)
            return new AdminNeededView(RelaunchForLive);
        _live = new LiveView(_site.OtherAccount, _site);
        _live.CaptureChanged += ShowCapture;
        _live.PublicUrlChanged += url =>
        {
            if (_run is { IsHost: true, Active: true } run) run.SetLiveUrl(url);
        };
        _live.StopRequested += StopRun;
        _live.SetSiteRally(_run is { Capturing: true } ? _run : null);
        return _live;
    }

    private SettingsView Settings()
    {
        var settings = new SettingsView(_settings, _site);
        settings.CheckUpdatesChanged += CheckUpdatesChanged;
        return settings;
    }

    private bool RelaunchForLive()
    {
        if (!Elevation.RelaunchForLive(DataFolder.Path)) return false;
        // the elevated instance opens on Live: this one closes without asking
        _closingForRelaunch = true;
        Close();
        return true;
    }

    // ══════════════════════════════════════════════════════════════════════════
    // Status bar
    // ══════════════════════════════════════════════════════════════════════════

    private bool? _gameRunning;

    private async Task RefreshGameAsync()
    {
        bool running = await Task.Run(GameInstall.IsRunning);
        if (running == _gameRunning) return;
        _gameRunning = running;
        GameText.SetResourceReference(TextBlock.TextProperty,
            running ? "Status.GameRunning" : "Status.GameNotRunning");
        GameDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,
            running ? "Brush.Accent" : "Brush.Faint");
    }

    private void ShowCapture(CaptureStatus status)
    {
        if (status.Text.Length > 0) CaptureText.Text = status.Text;
        else CaptureText.SetResourceReference(TextBlock.TextProperty, "Status.CaptureOff");
        CaptureDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,
            status.Active ? "Brush.Accent" : "Brush.Faint");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // Closing
    // ══════════════════════════════════════════════════════════════════════════

    private bool _closingForRelaunch;
    private bool _closeConfirmed;   // asked once: a close put off for the rally's sends asks nothing again
    private bool _sessionEnding;

    /// <summary>The last sends of a rally when Windows logs off or shuts down: short, as
    /// Windows soon says ARTimes holds the session.</summary>
    private static readonly TimeSpan SessionEndFlushTimeout = TimeSpan.FromSeconds(3);

    // Windows logs off or shuts down: no question, which would hold the session; the rally's
    // stopped and what waits go now, as the close cannot be put off; then the window closes
    // as ever (the application shuts down after this event).
    private void OnSessionEnding(object? sender, SessionEndingCancelEventArgs e)
    {
        AppLog.Info("app", $"Windows session ending ({e.ReasonSessionEnding})");
        _sessionEnding = true;
        _closeConfirmed = true;
        if (_run is { } run && !_runClosed && !run.Done && !_closingForRelaunch)
        {
            _runClosed = true;
            run.CloseNow(SessionEndFlushTimeout);
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_closingForRelaunch && !_closeConfirmed)
        {
            // a rally launched asks its own question, which says what the capture's would
            bool confirmed = _run is { Active: true }
                ? ConfirmCloseDuringRun()
                : _live?.IsCapturing != true
                  || MessageBox.Show(this, Texts.Get("Close.Capturing.Text"), Texts.Get("Close.Capturing.Title"),
                         MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;
            if (!confirmed)
            {
                e.Cancel = true;
                return;
            }
            _closeConfirmed = true;
        }
        // what the rally has to send goes first; the window closes again after
        if (FlushBeforeClosing())
        {
            e.Cancel = true;
            return;
        }
        _gameTimer.Stop();
        HelpLink.Requested -= ShowHelp;
        _live?.Shutdown();
        _rallies?.Shutdown();
        SaveSettings();
        Application.Current.SessionEnding -= OnSessionEnding;
        StartUpdated();
    }

    // ══════════════════════════════════════════════════════════════════════════
    // Window chrome (WindowStyle=None + WindowChrome: the caption is ours)
    // ══════════════════════════════════════════════════════════════════════════

    private void MinimizeBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeBtn_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    // Segoe MDL2 Assets, private-use range: spelled out so that the source reads
    // in an editor without that font.
    private const string MaximizeGlyph = "";
    private const string RestoreGlyph = "";

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        SyncMaximizeGlyph();
    }

    private void SyncMaximizeGlyph()
        => MaximizeBtn.Content = WindowState == WindowState.Maximized ? RestoreGlyph : MaximizeGlyph;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WorkAreaMaximize.Attach(this);
        // In a DPI-unaware process WPF takes every window for one of the main screen: on
        // another at its own scale, the title bar would answer beside its buttons.
        double scale = Scale;
        VisualTreeHelper.SetRootDpi(this, new DpiScale(scale, scale));
    }

    /// <summary>The scale of the screen the window is on: 1.5 at 150 %.</summary>
    private double Scale => PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;

    // ══════════════════════════════════════════════════════════════════════════
    // Settings
    // ══════════════════════════════════════════════════════════════════════════

    private void RestoreWindowBounds()
    {
        var s = _settings;
        double vx = SystemParameters.VirtualScreenLeft, vy = SystemParameters.VirtualScreenTop;
        double vw = SystemParameters.VirtualScreenWidth, vh = SystemParameters.VirtualScreenHeight;

        // The default size, wide enough for the rally's figures on Home, never past a
        // small screen (1366 x 768 at 125 %).
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);

        // A size larger than all the screens together only comes from a damaged file,
        // and WPF throws on one past Int32 while it builds the window: ignored.
        if (s.WinWidth is double w && w > 200 && w <= vw) Width = w;
        if (s.WinHeight is double h && h > 200 && h <= vh) Height = h;
        if (s.WinLeft is double l && s.WinTop is double t
            && l < vx + vw - 40 && l + Width > vx + 40 && t >= vy - 1 && t < vy + vh - 40)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = l;
            Top = t;
        }
        if (s.WinMaximized) WindowState = WindowState.Maximized;
    }

    private void SaveSettings()
    {
        _settings.WinMaximized = WindowState == WindowState.Maximized;
        // RestoreBounds holds the size before maximising: a window closed maximised
        // comes back at its normal size when restored.
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (r.Width > 0 && r.Height > 0)
        {
            // the next start places the window at the main screen's scale
            double toMainScreen = DpiAwareness.ToMainScreen(new WindowInteropHelper(this).Handle, Scale);
            _settings.WinLeft = r.Left * toMainScreen;
            _settings.WinTop = r.Top * toMainScreen;
            _settings.WinWidth = r.Width;
            _settings.WinHeight = r.Height;
        }
        _settings.Save();
    }
}
