using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ARTimes.Live;
using ARTimes.Rallies;
using ARTimes.Site;
using ARTimes.UI;
using Microsoft.Win32;

namespace ARTimes.Help;

/// <summary>
/// Makes a <see cref="BugReport"/>: the journal alone, or with the sessions and the saves
/// ticked, those of the last day at first. The player picks where the zip goes, and
/// sends it: ARTimes does not.
/// </summary>
public partial class ReportDialog : Window
{
    /// <summary>The largest file Discord takes from an account without Nitro.</summary>
    private const long DiscordLimit = 10 * 1024 * 1024;

    private readonly List<(CheckBox Box, ReportItem Item)> _items = [];
    private bool _making;

    private ReportDialog(Window? owner)
    {
        InitializeComponent();
        Title = Product.Name;
        MaxHeight = Math.Max(320, SystemParameters.WorkArea.Height - 80);
        if (owner is not null)
        {
            Owner = owner;
            FontFamily = owner.FontFamily;
            FontSize = owner.FontSize;
        }
        var now = DateTime.UtcNow;
        Fill(SessionList, () => BugReport.Sessions(LiveView.SessionsFolder), now);
        Fill(SaveList, () => BugReport.Saves(RalliesSettings.Load().SaveInUse(), DataFolder.Path), now);
        ShowEstimate();
        // the lists open or close: the window stays centred where it is, and on the screen
        GrowOnScreen.Attach(this);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        // the zip being written ends first: a window closed would leave no word of it
        Closing += (_, e) => e.Cancel = _making;
    }

    /// <summary>Opens the window over <paramref name="owner"/>.</summary>
    public static void Open(Window? owner) => new ReportDialog(owner).ShowDialog();

    private void Fill(Panel list, Func<IReadOnlyList<ReportItem>> read, DateTime now)
    {
        IReadOnlyList<ReportItem> items;
        try { items = read(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("report", "A folder of the report does not read", ex);
            items = [];
        }
        if (items.Count == 0)
        {
            var none = new TextBlock();
            none.SetResourceReference(TextBlock.TextProperty, "Help.Report.None");
            none.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Muted");
            list.Children.Add(none);
        }
        foreach (var item in items)
        {
            var box = new CheckBox
            {
                Content = new TextBlock { Text = Label(item), TextWrapping = TextWrapping.Wrap },
                IsChecked = item.IsRecent(now),
                ToolTip = item.Name,
                Margin = new Thickness(0, 2, 0, 2),
            };
            box.Click += (_, _) => ShowEstimate();
            list.Children.Add(box);
            _items.Add((box, item));
        }
    }

    private static string Label(ReportItem item)
    {
        string date = item.WrittenUtc.ToLocalTime().ToString("g", CultureInfo.GetCultureInfo(Texts.Current));
        string what = item.Kind switch
        {
            ReportKind.Save => Texts.Get("Help.Report.Save", date),
            ReportKind.Backup => Texts.Get("Help.Report.Backup", date),
            ReportKind.Written => Texts.Get("Help.Report.Written", date),
            _ => item.Rallies.Length > 0 ? $"{date} · {item.Rallies}" : date,
        };
        return $"{what} · {Size(item.Size)}";
    }

    private static string Size(long bytes)
    {
        var culture = CultureInfo.GetCultureInfo(Texts.Current);
        return bytes < 1024 * 1024
            ? Texts.Get("Help.Report.KB", Math.Max(1, bytes / 1024).ToString("N0", culture))
            : Texts.Get("Help.Report.MB", (bytes / 1024.0 / 1024.0).ToString("N1", culture));
    }

    private List<ReportItem> Ticked()
        => MoreBox.IsChecked == true ? [.. _items.Where(i => i.Box.IsChecked == true).Select(i => i.Item)] : [];

    private void ShowEstimate()
    {
        try
        {
            long size = BugReport.Estimate(DataFolder.Path, Ticked());
            StatusText.Text = Texts.Get("Help.Report.Estimate", Size(size))
                + (size > DiscordLimit ? " " + Texts.Get("Help.Report.TooBig") : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StatusText.Text = ""; }
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        GrowOnScreen.LimitHeight(this);
        MorePanel.Visibility = MoreBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ShowEstimate();
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        var save = new SaveFileDialog
        {
            Title = Texts.Get("Help.Report.Title"),
            Filter = "Zip (*.zip)|*.zip",
            FileName = $"ARTimes-report-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        };
        if (save.ShowDialog(this) != true) return;

        string path = save.FileName;
        var items = Ticked();
        var known = _items.Select(i => i.Item).ToList();
        _making = true;
        CreateBtn.IsEnabled = CloseBtn.IsEnabled = Choices.IsEnabled = false;
        StatusText.Text = Texts.Get("Help.Report.Making");
        try
        {
            // told first, so that the journal in the zip says it too
            AppLog.Info("report", $"Bug report with {items.Count} of {known.Count} sessions and saves"
                + string.Concat(items.Select(i => $"\n  {i.Kind} {i.Name}")));
            var made = await Task.Run(() => BugReport.Create(path, DataFolder.Path, About(), items, known, DateTimeOffset.Now));
            AppLog.Info("report", $"Bug report made: {path}, {made.Size} bytes"
                + (made.Missing.Count > 0 ? $"; not read: {string.Join(", ", made.Missing)}" : ""));
            StatusText.Text = Texts.Get("Help.Report.Made", path, Size(made.Size))
                + " " + (items.Count == 0 ? Texts.Get("Help.Report.Made.Log") : Texts.Get("Help.Report.Made.Full"))
                + (made.Missing.Count > 0 ? " " + Texts.Get("Help.Report.Missing", string.Join(", ", made.Missing)) : "");
            if (Path.GetDirectoryName(path) is { } folder) Shell.TryOpen(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            AppLog.Error("report", "Bug report not made", ex);
            StatusText.Text = Texts.Get("Help.Report.NotMade", ex.Message);
        }
        finally
        {
            _making = false;
            CreateBtn.IsEnabled = CloseBtn.IsEnabled = Choices.IsEnabled = true;
        }
    }

    // Which ARTimes on what, the rally launched, and the settings that change what it does.
    private static string About()
    {
        string launch;
        try { launch = BugReport.About(new LaunchStore(DataFolder.Path, new DpapiProtection(LaunchStore.Purpose)).Read()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { launch = $"Rally launched: not read ({ex.GetType().Name})"; }
        return string.Join("\n",
            App.Describe(AppSettings.Load()),
            launch,
            BugReport.Settings(LiveSettings.Path, "SessionsKept", "PenaltySeconds", "DnfNoRejoin", "HideSplits", "HideNations", "Port", "Advanced"),
            BugReport.Settings(RalliesSettings.Path, "BackupsKept"));
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        try { DragMove(); }
        catch (InvalidOperationException) { /* released before the drag began */ }
    }
}
