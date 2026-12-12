using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ARTimes.Tests;

/// <summary>Every text exists in English and in French, and every key the screens
/// use exists.</summary>
public partial class TextsTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    /// <summary>Keys of a language: its main dictionary and the screens' ones.</summary>
    private static Dictionary<string, string> Keys(string language)
    {
        var files = new[] { Path.Combine(Sources.App, "Languages", language + ".xaml") }
            .Concat(Sources.Files($"Texts.{language}.xaml"));
        var keys = new Dictionary<string, string>();
        foreach (string file in files)
            foreach (var e in XDocument.Load(file).Root!.Elements())
                if (e.Attribute(Xaml + "Key")?.Value is string key)
                    Assert.True(keys.TryAdd(key, e.Value), $"{key} is defined twice in {language}");
        return keys;
    }

    [Fact]
    public void FrenchHasTheEnglishKeys()
    {
        var en = Keys("en").Keys.ToHashSet();
        var fr = Keys("fr").Keys.ToHashSet();
        Assert.Empty(en.Except(fr).Order());
        Assert.Empty(fr.Except(en).Order());
    }

    [Fact]
    public void NoTextIsEmpty()
    {
        foreach (string language in new[] { "en", "fr" })
            Assert.Empty(Keys(language).Where(k => string.IsNullOrWhiteSpace(k.Value)).Select(k => k.Key));
    }

    [Fact]
    public void EveryKeyUsedExists()
    {
        var known = Keys("en").Keys.ToHashSet();
        var used = new SortedSet<string>();
        foreach (string file in Sources.Files("*.xaml"))
            foreach (Match m in XamlKey().Matches(File.ReadAllText(file)))
                used.Add(m.Groups[1].Value);
        foreach (string file in Sources.Files("*.cs"))
        {
            string code = File.ReadAllText(file);
            foreach (Match m in CodeKey().Matches(code))
                used.Add(m.Groups[1].Value);
        }
        var missing = used.Where(k => !known.Contains(k)).ToList();
        Assert.Empty(missing);
    }

    // {DynamicResource Nav.Home}: text keys are those that are not brushes
    [GeneratedRegex(@"\{DynamicResource\s+((?!Brush\.)[A-Z][A-Za-z]*\.[A-Za-z0-9.]+)\}")]
    private static partial Regex XamlKey();

    // Texts.Get("Close.Capturing.Text"…) and SetResourceReference(…, "Status.GameRunning")
    [GeneratedRegex(@"(?:Texts\.Get\(|SetResourceReference\([^,]+,\s*(?:[^""]*\?\s*)?)""((?!Brush\.)[A-Z][A-Za-z]*\.[A-Za-z0-9.]+)""")]
    private static partial Regex CodeKey();
}
