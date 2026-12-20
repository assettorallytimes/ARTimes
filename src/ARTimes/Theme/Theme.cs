using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace ARTimes;

/// <summary>
/// The light and dark palettes of every brush the styles read (Theme.xaml). The keys
/// are those of ACR Live Timing and ACR Save Manager, so their screens keep working;
/// the colours follow assettorallytimes.com (its dark palette, its coral and warm
/// gradient), with a green for what went well.
/// </summary>
public static class Theme
{
    public static bool IsDark { get; private set; }

    /// <summary>Raised after a palette change, for what paints outside the brushes
    /// (the Live screen's overlay windows, the web page's theme).</summary>
    public static event Action<bool>? Changed;

    public static void Apply(ThemeChoice choice)
    {
        IsDark = choice switch
        {
            ThemeChoice.Dark => true,
            ThemeChoice.Light => false,
            _ => WindowsPrefersDark(),
        };
        var resources = Application.Current.Resources;
        foreach (var (key, color) in IsDark ? Dark : Light)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            resources[key] = brush;
        }
        // the main action: the site's warm gradient in the dark theme (the site has no
        // light one), the brand colour on light
        resources["Brush.BrandFill"] = IsDark ? WarmGradient : resources["Brush.Brand"];
        Changed?.Invoke(IsDark);
    }

    private static bool WindowsPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int v) return v == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { }
        return false;
    }

    /// <summary>The site's <c>linear-gradient(110deg, #ed7463, #efb75f)</c>.</summary>
    private static readonly Brush WarmGradient = Frozen(new LinearGradientBrush(
        [new GradientStop(C(0xED7463), 0), new GradientStop(C(0xEFB75F), 1)],
        new Point(0, 0.32), new Point(1, 0.68)));

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    private static Color C(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    internal static readonly Dictionary<string, Color> Light = new()
    {
        ["Brush.Window"] = C(0xF4F5F7),
        ["Brush.Side"] = C(0xECEEF2),
        ["Brush.Card"] = C(0xFFFFFF),
        ["Brush.Input"] = C(0xFFFFFF),
        ["Brush.Console"] = C(0xFBFCFD),
        ["Brush.Border"] = C(0xD9DDE3),
        ["Brush.BorderHover"] = C(0xBFC7CF),
        ["Brush.WindowOutline"] = C(0x57606A),
        ["Brush.Text"] = C(0x16191D),
        ["Brush.ButtonText"] = C(0x24292F),
        ["Brush.ButtonBg"] = C(0xFFFFFF),
        ["Brush.ButtonHover"] = C(0xF3F4F6),
        ["Brush.ButtonPressed"] = C(0xE7E9EC),
        ["Brush.Muted"] = C(0x5B6470),
        ["Brush.Faint"] = C(0x8C959F),
        ["Brush.Accent"] = C(0x1E7B3A),      // what went well: connected, sent, update available
        ["Brush.AccentSoft"] = C(0xE3F4E8),
        ["Brush.OnAccent"] = C(0xFFFFFF),
        ["Brush.Warn"] = C(0x8A5A00),
        ["Brush.WarnSoft"] = C(0xFFF3D6),
        ["Brush.Danger"] = C(0xB42318),
        ["Brush.Brand"] = C(0xB93E32),       // the coral of assettorallytimes.com, darker on light: selected menu entry, main action
        ["Brush.OnBrand"] = C(0xFFFFFF),
        ["Brush.BrandSoft"] = C(0xFDE8E4),
        ["Brush.BrandSoftText"] = C(0x9B2F24),
        ["Brush.NavOn"] = C(0xFFFFFF),
        ["Brush.SwitchOff"] = C(0xCDD3DA),
        ["Brush.SwitchOn"] = C(0xB93E32),
        ["Brush.SwitchThumb"] = C(0xFFFFFF),
        ["Brush.ScrollTrack"] = C(0xECEEF1),
        ["Brush.ScrollThumb"] = C(0xC4CBD3),
        ["Brush.ScrollThumbHover"] = C(0xAEB6BF),
        ["Brush.RowAlt"] = C(0xF6F8FA),
        ["Brush.Selection"] = C(0xFBDDD7),
        ["Brush.Diff0"] = C(0xFFF4CE),
        ["Brush.Diff1"] = C(0xDBEAFE),
        ["Brush.Diff2"] = C(0xD9F5DF),
        ["Brush.Diff3"] = C(0xFCE4EF),
        ["Brush.Diff4"] = C(0xEAE4FB),
        ["Brush.Diff5"] = C(0xD2F4F0),
    };

    internal static readonly Dictionary<string, Color> Dark = new()
    {
        ["Brush.Window"] = C(0x090B10),
        ["Brush.Side"] = C(0x0C0E14),
        ["Brush.Card"] = C(0x11141C),
        ["Brush.Input"] = C(0x0B0D13),
        ["Brush.Console"] = C(0x0B0D13),
        ["Brush.Border"] = C(0x292E3A),
        ["Brush.BorderHover"] = C(0x444A57),
        ["Brush.WindowOutline"] = C(0x292E3A),
        ["Brush.Text"] = C(0xF4F6FB),
        ["Brush.ButtonText"] = C(0xF4F6FB),
        ["Brush.ButtonBg"] = C(0x181C26),
        ["Brush.ButtonHover"] = C(0x222734),
        ["Brush.ButtonPressed"] = C(0x2B3140),
        ["Brush.Muted"] = C(0xA7AFBD),
        ["Brush.Faint"] = C(0x737B87),
        ["Brush.Accent"] = C(0x5BD07F),
        ["Brush.AccentSoft"] = C(0x15301F),
        ["Brush.OnAccent"] = C(0x0F1A13),
        ["Brush.Warn"] = C(0xEFB75F),
        ["Brush.WarnSoft"] = C(0x33290F),
        ["Brush.Danger"] = C(0xF85149),
        ["Brush.Brand"] = C(0xFF8877),
        ["Brush.OnBrand"] = C(0x1C1111),
        ["Brush.BrandSoft"] = C(0x2A1C20),
        ["Brush.BrandSoftText"] = C(0xFFB3A8),
        ["Brush.NavOn"] = C(0x251B1F),
        ["Brush.SwitchOff"] = C(0x3A404D),
        ["Brush.SwitchOn"] = C(0xFF8877),
        ["Brush.SwitchThumb"] = C(0xF4F6FB),
        ["Brush.ScrollTrack"] = C(0x11141C),
        ["Brush.ScrollThumb"] = C(0x3A404D),
        ["Brush.ScrollThumbHover"] = C(0x4C5363),
        ["Brush.RowAlt"] = C(0x151923),
        ["Brush.Selection"] = C(0x3A2226),
        ["Brush.Diff0"] = C(0x5C450E),
        ["Brush.Diff1"] = C(0x1E3A5F),
        ["Brush.Diff2"] = C(0x1F4A2C),
        ["Brush.Diff3"] = C(0x5A2140),
        ["Brush.Diff4"] = C(0x3B2E66),
        ["Brush.Diff5"] = C(0x114A45),
    };
}
