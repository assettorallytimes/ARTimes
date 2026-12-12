using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ARTimes.Site;

namespace ARTimes.UI;

/// <summary>
/// A question of ARTimes with its own answers ("Retry", "Launch anyway", "Close
/// anyway"…), in the application's look, as the results preview of Live: a title,
/// paragraphs, an optional list (what differs), and buttons. Closing it otherwise
/// answers null.
/// </summary>
public sealed class AppDialog : Window
{
    /// <summary>One answer. <paramref name="Main"/>: the brand-coloured button;
    /// <paramref name="Danger"/>: an answer that stops or ends something.</summary>
    public sealed record Choice(string Id, string Text, bool Main = false, bool Danger = false);

    /// <summary>Lines of the list under a heading (none: the lines alone).</summary>
    public sealed record ListGroup(string? Heading, IReadOnlyList<string> Lines);

    private string? _answer;

    private AppDialog(Window? owner, string title, IReadOnlyList<string> paragraphs, IReadOnlyList<ListGroup> list,
                      IReadOnlyList<Choice> choices)
    {
        Title = Product.Name;
        Width = 540;
        SizeToContent = SizeToContent.Height;
        MaxHeight = Math.Max(320, SystemParameters.WorkArea.Height - 80);
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        ShowInTaskbar = owner is null;
        if (owner is { IsVisible: true })
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = owner.FontFamily;
            FontSize = owner.FontSize;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 13;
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
            Text = title,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(12, 0, 56, 0),
        });
        var close = new Button
        {
            Content = "\uE8BB",   // Segoe MDL2 Assets: Close
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            Width = 44,
            Height = 35,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            Style = TryFindResource("CloseCaptionButton") as Style,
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
        layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        foreach (string paragraph in paragraphs)
            body.Children.Add(new TextBlock { Text = paragraph, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        if (list.Any(group => group.Lines.Count > 0))
        {
            var lines = new StackPanel();
            foreach (var group in list.Where(group => group.Lines.Count > 0))
            {
                if (group.Heading is not null)
                {
                    lines.Children.Add(new TextBlock
                    {
                        Text = group.Heading,
                        FontWeight = FontWeights.SemiBold,
                        Margin = new Thickness(0, lines.Children.Count == 0 ? 1 : 8, 0, 2),
                    });
                }
                foreach (string line in group.Lines)
                {
                    var block = new TextBlock { Text = "• " + line, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 1) };
                    block.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Muted");
                    lines.Children.Add(block);
                }
            }
            var box = new Border
            {
                Child = lines,
                Padding = new Thickness(10, 6, 10, 6),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 8),
            };
            box.SetResourceReference(Border.BackgroundProperty, "Brush.Card");
            box.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
            body.Children.Add(box);
        }

        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var choice in choices)
        {
            var button = new Button { Content = choice.Text, Margin = new Thickness(8, 0, 0, 0), IsDefault = choice.Main };
            if (choice.Main && TryFindResource("PrimaryButton") is Style primary) button.Style = primary;
            if (choice.Danger) button.SetResourceReference(ForegroundProperty, "Brush.Danger");
            button.Click += (_, _) => { _answer = choice.Id; Close(); };
            buttons.Children.Add(button);
        }
        Grid.SetRow(buttons, 1);
        layout.Children.Add(buttons);

        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    /// <summary>The id of the answer chosen, or null when the dialog was closed.</summary>
    public static string? Ask(Window? owner, string title, IReadOnlyList<string> paragraphs,
                              IReadOnlyList<Choice> choices, IReadOnlyList<string>? list = null)
        => Ask(owner, title, paragraphs, choices, list is null ? [] : [new ListGroup(null, list)]);

    /// <summary>As the other, with a list in groups under their headings.</summary>
    public static string? Ask(Window? owner, string title, IReadOnlyList<string> paragraphs,
                              IReadOnlyList<Choice> choices, IReadOnlyList<ListGroup> groups)
    {
        var dialog = new AppDialog(owner, title, paragraphs, groups, choices);
        dialog.ShowDialog();
        // what the player was told, and answered: the journal keeps both
        AppLog.Info("ui", $"Dialog \"{title}\": {string.Join(" / ", paragraphs)}"
            + string.Concat(groups.Where(group => group.Lines.Count > 0).Select(group =>
                (group.Heading is null ? "" : "\n  " + group.Heading)
                + string.Concat(group.Lines.Select(item => "\n  " + item))))
            + $"\n  answer: {dialog._answer ?? "closed"}");
        return dialog._answer;
    }
}
