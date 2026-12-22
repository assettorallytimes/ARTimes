using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using ACRSaveManager.Services;
using ARTimes.Site;
using ARTimes.UI;

namespace ARTimes;

public partial class App : Application
{
    // Before WPF creates anything on this thread: the scale its windows are born with.
    // Then what the libraries need from the application before anything reads them:
    // field initializers of their settings and engine read the catalog.
    static App()
    {
        DpiAwareness.MakeThisThreadSharp();
        ACRLiveTiming.AppInfo.Use(Product.LiveTimingIdentity());
        ACRLiveTiming.Content.CatalogSource.Open = Product.OpenCatalog;
        ACRSaveManager.Services.CatalogSource.Open = Product.OpenCatalog;
    }

    private bool _showingError;   // the error box is open

    protected override void OnStartup(StartupEventArgs e)
    {
        // the self-test of an update, before anything else: no window, no mutex, no
        // journal nor settings (finding the data folder tries a write beside the exe, no more)
        if (e.Args is [UpdateInstaller.SelfTestArgument])
        {
            Console.Out.Write(UpdateInstaller.SelfTestAnswer(Product.Version));
            Console.Out.Flush();
            Environment.Exit(0);
        }
        base.OnStartup(e);
        WheelByAmount.Register();

        // Last-chance handlers: without them, an uncaught exception on the UI thread
        // ends the process with no message. Background-task exceptions have no UI to
        // break: they are logged and observed.
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            ShowUnexpected(args.Exception);
        };
        Live.OverlayThread.Failed += ex => Dispatcher.BeginInvoke(() => ShowUnexpected(ex));
        // on another thread (the capture, the pool) nothing can be caught: the process
        // ends, and the journal to join to a report keeps why
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            AppLog.Error("app", $"Fatal error on a background thread{(args.IsTerminating ? ", ARTimes closes" : "")}",
                         args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLog.Error("app", "Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        // one ARTimes per data folder, taken before its files are read: a relaunch as
        // administrator (it carries the folder) waits for the instance closing behind it
        var launch = Elevation.Parse(e.Args);
        bool relaunched = launch.DataFolder is not null;
        bool alone = SingleInstance.Take(relaunched);

        var settings = AppSettings.Load();
        Theme.Apply(settings.Theme);
        Texts.Use(settings.Language);
        AppLog.Open(DataFolder.Path);

        if (!alone && relaunched)
        {
            // the previous instance is slow to close: this one carries on all the same,
            // since that one is going
            AppLog.Warn("app", "Relaunched while the previous instance was still open");
        }
        else if (!alone)
        {
            AppLog.Info("app", "Started again while open: the open one is shown, this one closes");
            if (!SingleInstance.ShowOther())
                MessageBox.Show(Texts.Get("App.AlreadyOpen"), Product.Name, MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(0);
            return;
        }
        LogStart(settings, launch);
        var window = new MainWindow(settings, launch);
        // once this version shows its window, no sooner: one that fails before leaves the
        // previous exe beside it, to go back to
        window.ContentRendered += (_, _) =>
        {
            if (Environment.ProcessPath is { } exe) UpdateInstaller.CleanUp(exe);
        };
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppLog.Info("app", $"Closed (exit code {e.ApplicationExitCode})");
        base.OnExit(e);
    }

    // What a bug report needs first: which ARTimes, on what, with which folder and game.
    private static void LogStart(AppSettings settings, Elevation.Launch launch)
        => AppLog.Info("app", $"Started {(launch.ResumeLaunch ? "to carry on a launch" : launch.OpenLive ? "for Live" : "by the player")}\n"
                              + Describe(settings));

    /// <summary>ARTimes, the PC, the folders and the game, for the journal and a bug report.</summary>
    internal static string Describe(AppSettings settings)
    {
        static string Safe(Func<string> read)
        {
            try { return read(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return "unknown (" + ex.GetType().Name + ")"; }
        }
        string save = SaveInstaller.DefaultSavePath();
        return string.Join("\n",
            $"ARTimes {Product.Version} ({RuntimeInformation.ProcessArchitecture}, {RuntimeInformation.FrameworkDescription}, {RuntimeInformation.OSDescription})",
            $"Language {Texts.Current} (setting \"{settings.Language}\", Windows {System.Globalization.CultureInfo.CurrentUICulture.Name}), theme {settings.Theme}",
            $"Administrator: {(Elevation.IsAdministrator ? "yes" : "no")}",
            $"Exe folder: {AppContext.BaseDirectory}",
            $"Data folder: {DataFolder.Path}",
            $"Site: {Safe(() => SiteAddress.Configured.AbsoluteUri)}",
            $"Game: {Safe(() => GameInstall.IsRunning() ? "running" : "not running")}; anti-cheat: {Safe(() => AntiCheat.Found() ?? "none")}",
            $"Save: {save} ({(File.Exists(save) ? "found" : "not found")})");
    }

    private void ShowUnexpected(Exception ex)
    {
        AppLog.Error("app", "Unexpected error", ex);
        // one box at a time: a failing timer would open another at each tick
        if (_showingError) return;
        _showingError = true;
        try
        {
            MessageBox.Show(Texts.Get("App.UnexpectedError") + "\n\n" + ex.Message,
                Product.Name, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _showingError = false;
        }

        // Keeping the process alive only helps while a window is there to carry on
        // with; a failure before the main window shows would leave it running unseen.
        if (!Windows.OfType<Window>().Any(w => w.IsVisible))
            Shutdown(1);
    }
}
