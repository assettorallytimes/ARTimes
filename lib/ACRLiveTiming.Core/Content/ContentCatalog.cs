using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ACRLiveTiming.Content;

/// <summary>
/// Read-only display labels for ACR content, from the community catalog the application
/// supplies (acr-content.json, schema 3; see <see cref="CatalogSource"/>). Wire
/// identifiers remain the source of truth; this catalog only supplies a human-readable
/// companion label, a route's length and track, and a nationality's flag.
/// <para>A catalog id is the identifier as the game spells it online or in its save
/// files, reduced (see <see cref="Reduce"/>); other spellings are listed as aliases.
/// Nationalities are the exception: their id is their flag code ("ch", "gb-wls", or
/// "other" for none) and every spelling the game uses is an alias. A value read from
/// the game is found by reducing it and looking for an item whose id or aliases hold
/// it — so casing variants ("HyundaiI20NRally2", "Hyundaii20NRally2", "SwitzerlAnd")
/// need nothing more.</para>
/// </summary>
public static partial class ContentCatalog
{
    private class Item
    {
        public string Id { get; set; } = "";
        // the name the game shows; the catalog's translated labels are not used
        public string Name { get; set; } = "";
        public List<string>? Aliases { get; set; }

        public string? Display => string.IsNullOrWhiteSpace(Name) ? null : Name;
    }

    private sealed class Stage : Item
    {
        public string Track { get; set; } = "";
        public double? LengthKm { get; set; }
    }

    private sealed class Country : Item
    {
        // false only for a nationality without a flag ("other"); the id is the flag code otherwise
        public bool? Flag { get; set; }
    }

    private sealed class ServiceZone : Item
    {
        public int? Minutes { get; set; }
    }

    /// <summary>A race setting (its replicated property) and, for a choice, the
    /// name of each of its values.</summary>
    private sealed class Option
    {
        public string Property { get; set; } = "";
        public List<OptionValue>? Values { get; set; }
    }

    private sealed class OptionValue
    {
        public int Value { get; set; }
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
    }

    /// <summary>The time penalties of a rally weekend's classification.</summary>
    private sealed class RallyWeekendRules
    {
        public double RetirePenaltySeconds { get; set; }
        public double DisqualifyPenaltySeconds { get; set; }
    }

    private sealed class Catalog
    {
        public List<Item> Locations { get; set; } = [];
        public List<Item> Tracks { get; set; } = [];
        public List<Stage> Stages { get; set; } = [];
        public List<Item> Cars { get; set; } = [];
        public List<Item> Weather { get; set; } = [];
        public List<Country> Countries { get; set; } = [];
        public List<Item> RallyCalendars { get; set; } = [];
        public List<ServiceZone> ServiceZones { get; set; } = [];
        public List<Option> Options { get; set; } = [];
        public RallyWeekendRules? RallyWeekend { get; set; }
    }

    private sealed class Tables
    {
        // reduced id or alias -> item, one table per list
        public Dictionary<string, Item> Locations = new(StringComparer.Ordinal);
        public Dictionary<string, Item> Tracks = new(StringComparer.Ordinal);
        public Dictionary<string, Stage> Stages = new(StringComparer.Ordinal);
        public Dictionary<string, Item> Cars = new(StringComparer.Ordinal);
        public Dictionary<string, Item> Weather = new(StringComparer.Ordinal);
        public Dictionary<string, Country> Countries = new(StringComparer.Ordinal);
        public Dictionary<string, Item> RallyCalendars = new(StringComparer.Ordinal);
        public Dictionary<string, ServiceZone> ServiceZones = new(StringComparer.Ordinal);
        // replicated property ("WeatherOptions.TimeSpeed") -> value -> its id and name
        public Dictionary<string, Dictionary<int, OptionValue>> Options = new(StringComparer.Ordinal);
        public RallyWeekendRules RallyWeekend = new();
    }

    [GeneratedRegex(@"^(?<prefix>SS\d+\s+)?(?<route>.+)$")]
    private static partial Regex StageLabel { get; }
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly Lazy<Tables> Data = new(Load);

    /// <summary>A value reduced the catalog's way: decomposed (NFD), accents dropped,
    /// lower case, only [a-z0-9] kept. "WelesS3HafrenNorthCut1Forward" →
    /// "weless3hafrennorthcut1forward", "Group2/4" → "group24", "WT_CLEAR" → "wtclear".</summary>
    public static string Reduce(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (char c in value.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            char lower = char.ToLowerInvariant(c);
            if (lower is >= 'a' and <= 'z' or >= '0' and <= '9') sb.Append(lower);
        }
        return sb.ToString();
    }

    private static T? Find<T>(Dictionary<string, T> table, string? value) where T : class
        => string.IsNullOrEmpty(value) ? null : table.GetValueOrDefault(Reduce(value));

    /// <summary>Display name of a route as the game sends it; the input unchanged
    /// when unknown.</summary>
    public static string StageName(string route) => Find(Data.Value.Stages, route)?.Display ?? route;

    /// <summary>Display name of a CarId; the input unchanged when unknown.</summary>
    public static string CarName(string id) => Find(Data.Value.Cars, id)?.Display ?? id;

    /// <summary>Flag code (ISO 3166-1 alpha-2, or a gb-* subdivision) of a nationality
    /// token as a client replicates it. The token is an FName registered on the
    /// player's own client, so its casing is theirs ("SwitzerlAnd", "FinlAnd") and an
    /// old profile keeps a pre-rename spelling: the catalog lists every spelling as an
    /// alias. Null when unknown, or when the catalog says it has no flag ("other").</summary>
    public static string? CountryFlag(string token)
        => Find(Data.Value.Countries, token) is { Flag: not false } country ? country.Id : null;

    /// <summary>Display name of a nationality token; the token unchanged when unknown.</summary>
    public static string CountryName(string token) => Find(Data.Value.Countries, token)?.Display ?? token;

    /// <summary>Display name of a weather type, by its EWeatherType value
    /// ("WT_LIGHT_CLOUDS"); null when unknown.</summary>
    public static string? WeatherName(string enumValue) => Find(Data.Value.Weather, enumValue)?.Display;

    /// <summary>Route length in km, null when unknown or when only the level is known.</summary>
    public static double? StageLengthKm(string route)
        => Find(Data.Value.Stages, route)?.LengthKm is double km && km > 0 ? km : null;

    /// <summary>True for a route the catalog lists, in any of its spellings.</summary>
    public static bool IsKnownRoute(string s) => Find(Data.Value.Stages, s) != null;

    /// <summary>The track a level belongs to, by its name in any spelling the catalog
    /// lists ("WelesS3HafrenNorth" and "WalesS3HafrenNorth" are both the track
    /// "waless3hafrennorth"); the reduced name when the catalog does not know it.</summary>
    public static string TrackOfLevel(string level)
        => Find(Data.Value.Tracks, level)?.Id ?? Reduce(level);

    /// <summary>The track a route drives, from the catalog; null when the route is unknown.</summary>
    public static string? TrackOfRoute(string route) => Find(Data.Value.Stages, route)?.Track;

    /// <summary>The name of a rally weekend calendar, by its preset id
    /// ("MontecarloWeekendShort" → "Rally Monte Carlo - 1 day"). A preset the catalog
    /// does not list is named by its words, the first one (a location) by its catalog
    /// name: "MontecarloWeekendXL" → "Monte Carlo Weekend XL".</summary>
    public static string WeekendName(string presetId)
    {
        if (Find(Data.Value.RallyCalendars, presetId)?.Display is string name) return name;
        var words = PresetWords().Matches(presetId).Select(m => m.Value).ToList();
        if (words.Count == 0) return presetId;
        if (Find(Data.Value.Locations, words[0])?.Display is string location) words[0] = location;
        return string.Join(" ", words);
    }

    /// <summary>How long a service zone lasts ("ServiceParkDefault" → 60), in
    /// in-game minutes; null when the catalog does not know it.</summary>
    public static int? ServiceZoneMinutes(string zone) => Find(Data.Value.ServiceZones, zone)?.Minutes;

    /// <summary>The name the game shows for a value of a race setting, by its
    /// replicated property ("WeatherOptions.TimeSpeed", 1 → "Realistic (1x)"); null
    /// when the catalog does not know it.</summary>
    public static string? OptionName(string property, int value)
        => FindOption(property, value)?.Name is { Length: > 0 } name ? name : null;

    /// <summary>The game's own identifier of a value of a race setting
    /// ("WeatherOptions.TimeSpeed", 1 → "WT_SPEEDREALISTIC"); null when the catalog
    /// does not know it.</summary>
    public static string? OptionId(string property, int value)
        => FindOption(property, value)?.Id is { Length: > 0 } id ? id : null;

    private static OptionValue? FindOption(string property, int value)
        => Data.Value.Options.GetValueOrDefault(property)?.GetValueOrDefault(value);

    /// <summary>What a driver with no time on a stage (retired or missing) counts in
    /// a rally weekend's classification, on top of the slowest finish (without its
    /// penalties), in seconds: the game's rule, also the DNF penalty by default.</summary>
    public static double RetirePenaltySeconds => Data.Value.RallyWeekend.RetirePenaltySeconds;

    /// <summary>What a disqualified driver counts instead, in seconds.</summary>
    public static double DisqualifyPenaltySeconds => Data.Value.RallyWeekend.DisqualifyPenaltySeconds;

    [GeneratedRegex(@"[A-Z]?[a-z0-9]+|[A-Z]+(?![a-z])")]
    private static partial Regex PresetWords();

    /// <summary>Converts an internal column label such as "SS2 WalesS3…" while
    /// preserving the run prefix used by the timing board.</summary>
    public static string StageLabelName(string label)
    {
        var match = StageLabel.Match(label);
        if (!match.Success) return label;
        return match.Groups["prefix"].Value + StageName(match.Groups["route"].Value);
    }

    public static string RouteIdFromLabel(string label)
    {
        var match = StageLabel.Match(label);
        return match.Success ? match.Groups["route"].Value : label;
    }

    private static Tables Load()
    {
        var tables = new Tables();
        // An application that forgot its catalog is a programming error, not a bad
        // catalog: say so rather than show raw ids.
        var open = CatalogSource.Open
            ?? throw new InvalidOperationException("CatalogSource.Open is not set: the application must supply the content catalog at startup.");
        try
        {
            using var stream = open();
            var catalog = JsonSerializer.Deserialize<Catalog>(stream, JsonOptions);
            if (catalog == null) return tables;
            Index(tables.Locations, catalog.Locations);
            Index(tables.Tracks, catalog.Tracks);
            Index(tables.Stages, catalog.Stages);
            Index(tables.Cars, catalog.Cars);
            Index(tables.Weather, catalog.Weather);
            Index(tables.Countries, catalog.Countries);
            Index(tables.RallyCalendars, catalog.RallyCalendars);
            if (catalog.RallyWeekend != null) tables.RallyWeekend = catalog.RallyWeekend;
            Index(tables.ServiceZones, catalog.ServiceZones);
            foreach (var option in catalog.Options)
            {
                if (string.IsNullOrWhiteSpace(option.Property) || option.Values == null) continue;
                var values = new Dictionary<int, OptionValue>();
                foreach (var value in option.Values) values.TryAdd(value.Value, value);
                tables.Options.TryAdd(option.Property, values);
            }
        }
        catch (JsonException)
        {
            // A bad catalog must never interrupt packet decoding; raw ids remain usable.
            return new Tables();
        }
        return tables;
    }

    // Within a list a reduced name designates one item only, so the first one wins
    // should a broken catalog repeat it.
    private static void Index<T>(Dictionary<string, T> table, List<T> items) where T : Item
    {
        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.Id)) continue;
            table.TryAdd(Reduce(item.Id), item);
            foreach (string alias in item.Aliases ?? [])
                if (!string.IsNullOrWhiteSpace(alias)) table.TryAdd(Reduce(alias), item);
        }
    }
}
