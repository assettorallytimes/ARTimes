using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using ARTimes.Site;

namespace ARTimes.Help;

/// <summary>The main points of ARTimes, one section per screen.</summary>
public partial class HelpView : UserControl
{
    /// <summary>The sections, by name: what <see cref="HelpLink.Open"/> takes.</summary>
    public const string Start = "Start", Hosting = "Hosting", Witness = "Witness", Live = "Live", Rallies = "Rallies",
        Sent = "Sent", Files = "Files", Troubles = "Troubles", More = "More";

    /// <summary>The Discord of Assetto Rally Times, where its help channel is.</summary>
    private const string Discord = "https://discord.gg/zZG2GaMgQB";

    // Each section and its points, in order. Texts: Help.<Section> (title),
    // Help.<Section>.<Point>.Lead (the word in bold) and Help.<Section>.<Point>.
    private static readonly (string Name, string[] Points)[] Layout =
    [
        (Start, ["Home", "Live", "Rallies", "Key", "Settings", "StatusBar"]),
        (Hosting, ["Create", "Drafts", "Launch", "Practice", "Before", "Refused", "NoProgram", "During", "Stop", "Crash", "ServerDown"]),
        (Witness, ["Capture", "Before", "Nothing"]),
        (Live, ["Admin", "Before", "Stages", "Send", "Page", "Overlays", "Discord", "Advanced"]),
        (Rallies, ["Rally", "Write", "Backups"]),
        (Sent, ["Results", "Page", "Key", "Yours"]),
        (Files, ["Folder"]),
        (Troubles, ["KeyRefused", "Unreachable", "NoServer", "Refused", "Account", "Report"]),
        (More, ["Site", "Ask"]),
    ];

    private readonly Dictionary<string, FrameworkElement> _sections = [];

    public HelpView()
    {
        InitializeComponent();
        foreach (var (name, points) in Layout)
        {
            var section = Section(name, points);
            _sections[name] = section;
            Sections.Children.Add(section);
            Contents.Children.Add(ContentsLink(name));
        }
    }

    private GroupBox Section(string name, string[] points)
    {
        var list = new StackPanel();
        foreach (string point in points) list.Children.Add(PointRow($"Help.{name}.{point}"));
        if (name == Files) list.Children.Add(FolderRow());
        if (name == Troubles) list.Children.Add(ReportRow());
        if (name == More) list.Children.Add(LinksRow());

        var box = new GroupBox { Content = list, Padding = new Thickness(14, 8, 14, 10) };
        box.SetResourceReference(HeaderedContentControl.HeaderProperty, $"Help.{name}");
        box.SetResourceReference(ForegroundProperty, "Brush.Text");
        return box;
    }

    // A point: a bullet, then its word in bold and its text.
    private static Grid PointRow(string key)
    {
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        var bullet = new TextBlock { Text = "•", FontWeight = FontWeights.Bold };
        bullet.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Brand");
        grid.Children.Add(bullet);

        var lead = new Run { FontWeight = FontWeights.SemiBold };
        lead.SetResourceReference(Run.TextProperty, key + ".Lead");
        var text = new Run();
        text.SetResourceReference(Run.TextProperty, key);
        var line = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 20 };
        line.Inlines.Add(lead);
        line.Inlines.Add(new Run(" "));
        line.Inlines.Add(text);
        Grid.SetColumn(line, 1);
        grid.Children.Add(line);
        return grid;
    }

    private DockPanel FolderRow()
    {
        var row = new DockPanel { Margin = new Thickness(16, 6, 0, 0) };
        var log = new Button { Margin = new Thickness(6, 0, 0, 0) };
        log.SetResourceReference(ContentProperty, "Help.OpenLog");
        log.Click += (_, _) => Shell.TryOpen(AppLog.Path ?? DataFolder.Path);
        DockPanel.SetDock(log, Dock.Right);
        row.Children.Add(log);
        var open = new Button { Margin = new Thickness(6, 0, 0, 0) };
        open.SetResourceReference(ContentProperty, "Help.OpenFolder");
        open.Click += OpenFolder_Click;
        DockPanel.SetDock(open, Dock.Right);
        row.Children.Add(open);
        row.Children.Add(new TextBox
        {
            Text = DataFolder.Path,
            IsReadOnly = true,
            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Center,
        });
        return row;
    }

    private Button ReportRow()
    {
        var button = new Button { Margin = new Thickness(16, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        button.SetResourceReference(ContentProperty, "Help.Report.Open");
        button.Click += (_, _) => ReportDialog.Open(Window.GetWindow(this));
        return button;
    }

    // The site's guides, in the language of ARTimes (Help.More.*.Path), and its Discord.
    private static WrapPanel LinksRow()
    {
        var row = new WrapPanel { Margin = new Thickness(16, 6, 0, 0) };
        foreach (string guide in (string[])["GuideARTimes", "GuideRallies", "GuideRanked", "Guides"])
            row.Children.Add(LinkButton($"Help.More.{guide}",
                () => SiteAddress.On(SiteAddress.Configured, Texts.Get($"Help.More.{guide}.Path")).AbsoluteUri));
        row.Children.Add(LinkButton("Help.More.Discord", () => Discord));
        return row;
    }

    private static Button LinkButton(string key, Func<string> target)
    {
        var button = new Button { Margin = new Thickness(0, 0, 6, 6) };
        button.SetResourceReference(ContentProperty, key);
        button.Click += (_, _) => Shell.TryOpen(target());
        return button;
    }

    private Button ContentsLink(string name)
    {
        var link = new Button { Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 6) };
        link.SetResourceReference(ContentProperty, $"Help.{name}");
        link.Click += (_, _) => ShowSection(name);
        return link;
    }

    /// <summary>Scrolls a section to the top of the page, once it is laid out.</summary>
    public void ShowSection(string name)
    {
        if (!_sections.TryGetValue(name, out var section)) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            double top = section.TransformToAncestor(Page).Transform(new Point(0, 0)).Y;
            Scroller.ScrollToVerticalOffset(top + Page.Margin.Top - 12);
        });
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
        => Shell.TryOpen(DataFolder.Path);
}
