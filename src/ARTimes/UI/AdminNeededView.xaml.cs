using System.Windows;
using System.Windows.Controls;

namespace ARTimes.UI;

/// <summary>The Live screen of an instance without administrator rights.</summary>
public partial class AdminNeededView : UserControl
{
    private readonly Func<bool> _relaunch;

    /// <param name="relaunch">Restarts ARTimes elevated; false when the player declined.</param>
    public AdminNeededView(Func<bool> relaunch)
    {
        _relaunch = relaunch;
        InitializeComponent();
    }

    private void Relaunch_Click(object sender, RoutedEventArgs e)
        => DeclinedText.Visibility = _relaunch() ? Visibility.Collapsed : Visibility.Visible;
}
