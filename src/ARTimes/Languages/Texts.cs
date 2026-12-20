using System.Globalization;
using System.Windows;
using ACRSaveManager.Services;

namespace ARTimes;

/// <summary>
/// The texts of ARTimes in the chosen language. Each language is a dictionary of
/// strings (Languages/en.xaml, fr.xaml) with the same keys: XAML reads them through
/// DynamicResource, so a language switch rewrites the open screens; code reads them
/// with <see cref="Get"/>. English is the default and the fallback of a missing key.
/// The messages of the two libraries stay in English.
/// </summary>
public static class Texts
{
    public static readonly IReadOnlyList<string> Languages = ["en", "fr"];

    public static string Current { get; private set; } = "en";

    /// <summary>Raised after a language change, for texts the code wrote itself.</summary>
    public static event Action? Changed;

    /// <summary>Uses a language: "en", "fr", or "" for Windows' own when it is one of them.</summary>
    public static void Use(string language)
    {
        if (!Languages.Contains(language))
            language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "fr" ? "fr" : "en";
        Current = language;

        var merged = Application.Current.Resources.MergedDictionaries;
        var old = merged.FirstOrDefault(d => d.Source?.OriginalString.StartsWith("Languages/", StringComparison.Ordinal) == true);
        var next = new ResourceDictionary { Source = new Uri($"Languages/{language}.xaml", UriKind.Relative) };
        if (old != null) merged[merged.IndexOf(old)] = next;
        else merged.Add(next);
        Changed?.Invoke();
    }

    /// <summary>
    /// The game's catalog, its names (stages, weathers, service parks, calendars,
    /// options) in the language shown where it has them, in English elsewhere.
    /// For what is shown only: the ids are those of <see cref="GameCatalog.Default"/>.
    /// </summary>
    public static GameCatalog Catalog => GameCatalog.In(Current);

    /// <summary>The text of a key, its {0}… filled with <paramref name="args"/>.</summary>
    public static string Get(string key, params object?[] args)
    {
        string text = Application.Current.TryFindResource(key) as string ?? key;
        return args.Length == 0 ? text : string.Format(CultureInfo.CurrentCulture, text, args);
    }
}
