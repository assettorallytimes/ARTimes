using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace ARTimes.UI;

/// <summary>
/// Every scrolled area follows how much the wheel turned (<see cref="WheelAmount"/>). WPF
/// reads the direction alone: each of the many small turns of a touchpad scrolls as a
/// whole notch of a mouse, and the page flies away.
/// </summary>
internal static class WheelByAmount
{
    // the area scrolled last, and what its last turn left over (UI thread)
    private static ScrollViewer? _viewer;
    private static WheelAmount _amount = new();

    /// <summary>For all the areas of the application; called once, at startup.</summary>
    public static void Register()
        => EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.MouseWheelEvent, new MouseWheelEventHandler(OnMouseWheel));

    /// <summary>Scrolls <paramref name="viewer"/>, which scrolls by pixels, as much as the wheel turned.</summary>
    public static void Scroll(ScrollViewer viewer, int delta)
    {
        viewer.ScrollToVerticalOffset(AmountOf(viewer).Offset(viewer.VerticalOffset, viewer.ScrollableHeight, delta,
            VisualTreeHelper.GetDpi(viewer).DpiScaleY));
        // the next turn may come before the layout, and would start from the old offset
        viewer.UpdateLayout();
    }

    // Before the ScrollViewer's own handling, which a handled turn never reaches.
    private static void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        // a text input scrolls its inner area itself
        if (e.Handled || sender is not ScrollViewer viewer || viewer.TemplatedParent is TextBoxBase or PasswordBox) return;
        if (viewer.CanContentScroll)
        {
            // a list by whole items: WPF scrolls it, once per notch
            e.Handled = !AmountOf(viewer).WholeNotch(e.Delta);
            return;
        }
        Scroll(viewer, e.Delta);
        e.Handled = true;
    }

    private static WheelAmount AmountOf(ScrollViewer viewer)
    {
        if (viewer != _viewer)
        {
            _viewer = viewer;
            _amount = new WheelAmount();
        }
        return _amount;
    }
}
