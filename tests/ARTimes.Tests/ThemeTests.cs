using System.Text.RegularExpressions;

namespace ARTimes.Tests;

/// <summary>Both palettes paint every brush the screens use.</summary>
public partial class ThemeTests
{
    private static string Palettes => File.ReadAllText(Path.Combine(Sources.App, "Theme", "Theme.cs"));

    private static HashSet<string> Palette(string name)
    {
        string code = Palettes;
        int start = code.IndexOf($" {name} = new()", StringComparison.Ordinal);
        Assert.True(start >= 0, $"palette {name} not found");
        int end = code.IndexOf("};", start, StringComparison.Ordinal);
        return PaletteKey().Matches(code[start..end]).Select(m => m.Groups[1].Value).ToHashSet();
    }

    [Fact]
    public void LightAndDarkHaveTheSameBrushes()
    {
        var light = Palette("Light");
        var dark = Palette("Dark");
        Assert.Empty(light.Except(dark).Order());
        Assert.Empty(dark.Except(light).Order());
    }

    [Fact]
    public void EveryBrushUsedIsInThePalettes()
    {
        // the palettes, and the brushes Theme.Apply makes from them (a gradient)
        var painted = PaletteKey().Matches(Palettes).Select(m => m.Groups[1].Value).ToHashSet();
        var used = new SortedSet<string>();
        foreach (string file in Sources.Files("*.xaml").Concat(Sources.Files("*.cs")))
            foreach (Match m in UsedBrush().Matches(File.ReadAllText(file)))
                used.Add(m.Groups[1].Value);
        var missing = used.Where(b => !painted.Contains(b)).ToList();
        Assert.Empty(missing);
    }

    [GeneratedRegex(@"\[""(Brush\.[A-Za-z0-9]+)""\]")]
    private static partial Regex PaletteKey();

    [GeneratedRegex(@"[""{ ](Brush\.[A-Za-z0-9]+)[""} ]")]
    private static partial Regex UsedBrush();
}
