using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ACRLiveTiming.Submission;

namespace ARTimes.Live;

/// <summary>
/// The confirmation shown before results leave the board: what will be sent or
/// saved, to whom, the warnings, and what blocks. Nothing happens before
/// <c>Confirm</c>; while anything blocks, Confirm is disabled. Its brushes and
/// styles are the application's (Theme.xaml), like every window of ARTimes.
/// </summary>
public sealed class SubmissionPreviewDialog : Window
{
    private bool _confirmed;

    private SubmissionPreviewDialog(Window? owner, string selection, ResultsSnapshot snapshot, IReadOnlyList<Association> destinations,
        string? site = null, string? rally = null)
    {
        bool save = destinations.Count == 0 && site is null;
        Title = Product.Name;
        Width = 560;
        // NoResize: a resizable borderless window gets a white resize frame
        SizeToContent = SizeToContent.Height;
        MaxHeight = Math.Max(320, SystemParameters.WorkArea.Height - 80);
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        ShowInTaskbar = false;
        if (owner != null)
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = owner.FontFamily;
            FontSize = owner.FontSize;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        SetResourceReference(BackgroundProperty, "Brush.Window");
        SetResourceReference(ForegroundProperty, "Brush.Text");

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var frame = new Border { BorderThickness = new Thickness(1), Child = root };
        frame.SetResourceReference(Border.BorderBrushProperty, "Brush.WindowOutline");
        Content = frame;

        var titleBar = new Border { BorderThickness = new Thickness(0, 0, 0, 1) };
        titleBar.SetResourceReference(Border.BackgroundProperty, "Brush.Card");
        titleBar.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
        titleBar.MouseLeftButtonDown += (_, _) => { try { DragMove(); } catch { /* released before the drag began */ } };
        root.Children.Add(titleBar);
        var titleLayout = new Grid();
        titleBar.Child = titleLayout;
        titleLayout.Children.Add(new TextBlock
        {
            Text = Texts.Get(save ? "Live.Preview.SaveTitle" : site is not null ? "Live.Preview.SiteTitle" : "Live.Preview.SendTitle"),
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        });
        var close = new Button
        {
            Content = "",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            Width = 44,
            Height = 35,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            Style = TryFindResource("CloseCaptionButton") as Style,
            ToolTip = Texts.Get("Live.Preview.Cancel")
        };
        close.MouseLeftButtonDown += (_, e) => e.Handled = true;
        close.Click += (_, _) => Close();
        titleLayout.Children.Add(close);

        var layout = new Grid { Margin = new Thickness(18, 14, 18, 14) };
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(layout, 1);
        root.Children.Add(layout);

        var body = new StackPanel();
        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        layout.Children.Add(scroll);

        Heading(body, rally is null ? selection : Texts.Get("Live.Preview.ForRally", selection, rally));
        Line(body, Texts.Get("Live.Preview.Counts", snapshot.Stages.Count, snapshot.Drivers.Count), muted: true);
        foreach (var stage in snapshot.Stages) Line(body, "• " + stage.Label, muted: true);

        bool blocked = snapshot.Problems.Count > 0;
        if (blocked)
        {
            Heading(body, Texts.Get("Live.Preview.Blocked"));
            foreach (string problem in snapshot.Problems) Line(body, "✕ " + problem, danger: true);
            Line(body, Texts.Get("Live.Preview.BlockedHint"), muted: true);
        }

        var warnings = new List<string>(snapshot.Warnings);
        foreach (var destination in destinations)
        {
            var late = snapshot.Stages.Where(s => !destination.StartedAfterPairing(s)).ToList();
            if (late.Count > 0)
                warnings.Add(Texts.Get("Live.Preview.BeforePairing", destination.Host, late.Count,
                    string.Join(", ", late.Select(s => s.Label))));
        }
        if (warnings.Count > 0)
        {
            Heading(body, Texts.Get("Live.Preview.Warnings"));
            foreach (string warning in warnings) Line(body, "⚠ " + warning);
        }

        int ids = snapshot.Drivers.Count(d => d.SteamId64 != null || d.EosPuid != null);
        Heading(body, Texts.Get(save ? "Live.Preview.File" : "Live.Preview.Destinations"));
        if (save)
        {
            Line(body, Texts.Get("Live.Preview.IdsInFile", ids));
        }
        else
        {
            foreach (var destination in destinations)
            {
                Line(body, destination.Label);
                Line(body, Texts.Get("Live.Preview.IdsSent", ids, destination.Host), muted: true);
            }
            if (site is not null)
            {
                Line(body, site);
                Line(body, Texts.Get("Live.Preview.IdsSent", ids, site), muted: true);
                // for the rally launched without a program, else a free weekend "to sort"
                Line(body, rally is not null ? Texts.Get("Live.Preview.SiteRally", rally) : Texts.Get("Live.Preview.SiteFree"),
                     muted: rally is null);
            }
            Line(body, Texts.Get("Live.Preview.CopySaved", ResultFiles.Folder), muted: true);
            ((FrameworkElement)body.Children[^1]).Margin = new Thickness(0, 10, 0, 1);
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = Texts.Get("Live.Preview.Cancel"), Margin = new Thickness(0, 0, 8, 0) };
        cancel.Click += (_, _) => Close();
        var confirm = new Button
        {
            Content = Texts.Get(save ? "Live.Preview.Save" : "Live.Preview.Send"),
            IsEnabled = !blocked,
            IsDefault = !blocked
        };
        confirm.Click += (_, _) => { _confirmed = true; Close(); };
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);
        Grid.SetRow(buttons, 1);
        layout.Children.Add(buttons);

        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    /// <summary>True when the operator confirmed.</summary>
    public static bool Show(Window? owner, string selection, ResultsSnapshot snapshot, IReadOnlyList<Association> destinations)
    {
        var dialog = new SubmissionPreviewDialog(owner, selection, snapshot, destinations);
        dialog.ShowDialog();
        return dialog._confirmed;
    }

    /// <summary>The same, for results sent by hand to assettorallytimes.com
    /// (<paramref name="site"/> names it): a free weekend, or the rally launched without
    /// a program named by <paramref name="rally"/>. True when the operator confirmed.</summary>
    public static bool ShowForSite(Window? owner, string selection, ResultsSnapshot snapshot, string site, string? rally = null)
    {
        var dialog = new SubmissionPreviewDialog(owner, selection, snapshot, [], site, rally);
        dialog.ShowDialog();
        return dialog._confirmed;
    }

    private static void Heading(Panel panel, string text)
        => panel.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, panel.Children.Count == 0 ? 0 : 12, 0, 4), TextWrapping = TextWrapping.Wrap });

    private static void Line(Panel panel, string text, bool muted = false, bool danger = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 1) };
        if (muted) block.SetResourceReference(ForegroundProperty, "Brush.Muted");
        if (danger) block.SetResourceReference(ForegroundProperty, "Brush.Danger");
        panel.Children.Add(block);
    }
}
