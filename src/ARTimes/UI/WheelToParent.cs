using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ARTimes.UI;

/// <summary>
/// For a list laid out at its full height inside a scrolled area: its own scroll
/// area takes the mouse wheel without anything to scroll, so the area around never
/// gets it. Set on the list, the wheel goes to the area around instead.
/// </summary>
public static class WheelToParent
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(WheelToParent), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject element) => (bool)element.GetValue(EnabledProperty);

    public static void SetEnabled(DependencyObject element, bool value) => element.SetValue(EnabledProperty, value);

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element) return;
        element.PreviewMouseWheel -= Forward;
        if (e.NewValue is true) element.PreviewMouseWheel += Forward;
    }

    private static void Forward(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not DependencyObject list || VisualTreeHelper.GetParent(list) is not UIElement parent) return;
        e.Handled = true;
        parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = sender,
        });
    }
}
