using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using ACRSaveManager.Services;

namespace ARTimes.Site;

/// <summary>What reading a rally of the site gave.</summary>
public enum ProgramStatus
{
    /// <summary>A rally the game takes.</summary>
    Ok,
    /// <summary>It names a game version, a stage, a service park or an option value
    /// this ARTimes' catalog does not know: ARTimes needs an update. Nothing is guessed.</summary>
    UnknownContent,
    /// <summary>It does not read, or the game would refuse it (a day without a
    /// service park…): the site broke its promise (contract §3.1).</summary>
    Invalid,
    /// <summary>No stage at all: a rally published on the site before its program
    /// was set (contract §3.1). A classic rally's host launches it by hand
    /// (<see cref="LaunchMode.ByHand"/>); nothing else launches it.</summary>
    Empty,
}

/// <summary>What Launch (or Capture as witness) does with a rally of the list.</summary>
public enum LaunchMode
{
    /// <summary>Its program goes into the host's save (nothing for a witness), and its
    /// results go to the site on their own, stage by stage.</summary>
    Program,
    /// <summary>A classic rally without a program, launched by its host: nothing is
    /// written to the save, Live opens, and its results are sent by hand from Live,
    /// with its id; the rally ends once the site took them.</summary>
    ByHand,
    /// <summary>It cannot be launched: no program (a Ranked always has one, a witness
    /// has nothing to compare), or one the game would refuse.</summary>
    None,
}

/// <summary>A rally of the site read: the rally, or what stops it.</summary>
public sealed record ProgramRead(ProgramStatus Status, Rally? Rally, IReadOnlyList<string> Problems);

/// <summary>
/// The program of a rally of the site, <c>acr-rally</c> version 1 without
/// <c>offline</c> (contract §3.1), turned into ACR Save Manager's
/// <see cref="Rally"/>, and compared with what a save holds. Messages are in English:
/// the screens translate their frame, not these details.
/// </summary>
public static class RallyProgram
{
    /// <summary>The weekend of the save a launch writes: the online one.</summary>
    public const string OnlineEvent = "DefaultOnlineRally";

    /// <summary>The weekend of the save Train writes: the offline one.</summary>
    public const string OfflineEvent = "DefaultRally";

    // Each option of the format, by where it sits, and the catalog's property naming its values.
    private static readonly (string Path, string Property)[] RuleOptions =
    [
        ("collisions", RallyOption.Collisions),
        ("wear", RallyOption.Wear),
        ("mechanicalFailures", RallyOption.Failures),
        ("respawn", RallyOption.Respawn),
        ("penalty", RallyOption.Penalty),
    ];

    private static readonly (string Path, string Property)[] WeatherOptions =
    [
        ("preset", RallyOption.Weather),
        ("forecast", RallyOption.Target),
        ("forecastProbability", RallyOption.Probability),
        ("persistency", RallyOption.Persistency),
        ("timeSpeed", RallyOption.Speed),
        ("grip", RallyOption.Grip),
    ];

    /// <summary>
    /// Reads the program of a rally of the site. Its ids and values are first
    /// checked against the catalog (an unknown one means ARTimes is older than the
    /// site's catalog); the opponents and the running order the site does not
    /// send are ARTimes' own defaults; then the library reads it and lists what the game would refuse.
    /// </summary>
    public static ProgramRead Read(string rallyJson, GameCatalog catalog)
    {
        JsonObject? root;
        try
        {
            root = JsonNode.Parse(rallyJson, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException) { root = null; }
        if (root is null) return new ProgramRead(ProgramStatus.Invalid, null, ["The rally is not a JSON object with each key once."]);
        try
        {
            return Read(root, catalog);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            // a value of a type the reading did not expect: the rally does not launch, the list stays
            return new ProgramRead(ProgramStatus.Invalid, null, [$"A value of the rally does not read ({ex.GetType().Name})."]);
        }
    }

    private static ProgramRead Read(JsonObject root, GameCatalog catalog)
    {
        if (!HasStages(root)) return new ProgramRead(ProgramStatus.Empty, null, ["The rally has no stage yet."]);

        var unknown = Unknown(root, catalog);
        if (unknown.Count > 0) return new ProgramRead(ProgramStatus.UnknownContent, null, unknown);

        // offline is not sent (contract §3.1): the opponents a rally gets without one
        var full = (JsonObject)root.DeepClone();
        full["offline"] = DefaultOffline();
        Rally rally;
        try { rally = RallyFile.Parse(full.ToJsonString(), catalog); }
        catch (InvalidDataException ex) { return new ProgramRead(ProgramStatus.Invalid, null, [ex.Message]); }

        var problems = rally.Problems(catalog);
        return problems.Count > 0
            ? new ProgramRead(ProgramStatus.Invalid, null, [.. problems.Distinct()])
            : new ProgramRead(ProgramStatus.Ok, rally, []);
    }

    /// <summary>How a rally of the list launches, from what reading its program gave.</summary>
    public static LaunchMode LaunchModeOf(SiteRally rally, ProgramStatus status) => status switch
    {
        ProgramStatus.Invalid => LaunchMode.None,
        ProgramStatus.Empty => rally.Role == RallyRole.Host && !rally.Ranked ? LaunchMode.ByHand : LaunchMode.None,
        _ => LaunchMode.Program,
    };

    /// <summary>True when the program names at least one stage.</summary>
    public static bool HasStages(JsonObject? rally)
        => rally?["days"] is JsonArray days && days.Any(day => day is JsonObject d && d["stages"] is JsonArray { Count: > 0 });

    /// <summary>
    /// The program from its stage <paramref name="from"/> on (0 is the first, days
    /// together): the weekend that takes a rally up after a cut, the server gone down
    /// (contract §4). The stages over and the days left empty go; a day cut in its middle
    /// starts with the service park it started with, the game wants one at the start of
    /// each day. Each stage keeps its settings. Null when nothing goes, or nothing is left.
    /// </summary>
    public static JsonObject? Remaining(JsonObject rally, int from)
    {
        if (from <= 0 || rally["days"] is not JsonArray days) return null;
        var left = new JsonArray();
        int place = 0;
        foreach (var day in days)
        {
            if (day is not JsonObject d || d["stages"] is not JsonArray stages) continue;
            var park = (stages.FirstOrDefault() as JsonObject)?["servicePark"];
            var kept = new JsonArray();
            foreach (var stage in stages)
                if (place++ >= from && stage is not null) kept.Add(stage.DeepClone());
            if (kept.Count == 0) continue;
            if (kept[0] is JsonObject first && first["servicePark"] is null && park is not null)
            {
                // in the order the site writes a stage: the park before the start
                var withPark = new JsonObject();
                foreach (var (name, value) in first.ToList())
                {
                    first.Remove(name);
                    withPark[name] = value;
                    if (name == "stage") withPark["servicePark"] = park.DeepClone();
                }
                if (withPark["servicePark"] is null) withPark["servicePark"] = park.DeepClone();
                kept[0] = withPark;
            }
            var copy = new JsonObject();
            foreach (var (name, value) in d)
                copy[name] = name == "stages" ? kept : value?.DeepClone();
            left.Add(copy);
        }
        if (left.Count == 0) return null;
        var program = new JsonObject();
        foreach (var (name, value) in rally)
            program[name] = name == "days" ? left : value?.DeepClone();
        return program;
    }

    /// <summary>
    /// What the rally names that the catalog does not know: a newer game version,
    /// a calendar, a stage, a service park, an option value. Fields that are
    /// missing or of the wrong type are left to the reading, which names them.
    /// </summary>
    public static IReadOnlyList<string> Unknown(JsonObject rally, GameCatalog catalog)
    {
        var unknown = new List<string>();
        if (Text(rally["game"]) is string game && Version.TryParse(game, out var wanted)
            && Version.TryParse(catalog.GameVersion, out var known) && wanted > known)
        {
            unknown.Add($"game: the rally was made for game {game}, this ARTimes knows game {catalog.GameVersion}.");
        }
        if (Text(rally["calendar"]) is string calendar && catalog.CalendarInfoOf(calendar) is null)
            unknown.Add($"calendar: {calendar} is not known.");

        if (rally["rules"] is JsonObject rules)
            foreach (var (path, property) in RuleOptions) Option(rules, path, property, "rules.");
        if (rally["online"] is JsonObject online) Option(online, "cars", RallyOption.LobbyCars, "online.");

        if (rally["days"] is JsonArray days)
        {
            for (int d = 0; d < days.Count; d++)
            {
                if ((days[d] as JsonObject)?["stages"] is not JsonArray stages) continue;
                for (int s = 0; s < stages.Count; s++)
                {
                    if (stages[s] is not JsonObject stage) continue;
                    string where = $"days[{d}].stages[{s}].";
                    if (Text(stage["stage"]) is string id && catalog.Stage(id) is null)
                        unknown.Add($"{where}stage: {id} is not known.");
                    if (Text(stage["servicePark"]) is string zone && catalog.Zone(zone) is null)
                        unknown.Add($"{where}servicePark: {zone} is not known.");
                    if (stage["weather"] is JsonObject weather)
                        foreach (var (path, property) in WeatherOptions) Option(weather, path, property, where + "weather.");
                }
            }
        }
        return unknown;

        void Option(JsonObject parent, string name, string property, string where)
        {
            var values = catalog.OptionValues(property);
            if (values.Count == 0 || parent[name] is not JsonValue value) return;
            bool knownValue = value.GetValueKind() switch
            {
                JsonValueKind.String => values.Any(v => string.Equals(v.Id, value.GetValue<string>(), StringComparison.OrdinalIgnoreCase)),
                JsonValueKind.Number => value.TryGetValue(out int n) && values.Any(v => v.Value == n),
                _ => true,   // not a value at all: the reading says so
            };
            if (!knownValue) unknown.Add($"{where}{name}: {value.ToJsonString()} is not known.");
        }
    }

    /// <summary>The opponents and running order of a rally of the site, which sends none: the
    /// library's defaults, but opponents at 100 and the player first on the road.</summary>
    private static JsonObject DefaultOffline()
    {
        var ai = Rally.DefaultAi with { Skill = 1f };
        var order = Rally.DefaultRunningOrder with { Type = 1, Position = 1 };   // 1: custom
        return new JsonObject
        {
            ["opponents"] = ai.Opponents,
            ["skill"] = Number(ai.Skill),
            ["consistency"] = (int)ai.Consistency,
            ["spread"] = (int)ai.Spread,
            ["raceCraft"] = Number(ai.RaceCraft),
            ["opponentCars"] = (int)ai.CarSelection,
            ["runningOrder"] = (int)order.Type,
            ["startPosition"] = order.Position,
        };
    }

    // the shortest text that reads back to the same float, as the library writes it
    private static double Number(float value)
        => double.Parse(value.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private static string? Text(JsonNode? node)
        => node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    /// <summary>
    /// The program as the site creates it (contract §7): compact <c>acr-rally</c>
    /// JSON without <c>offline</c>. <paramref name="rallyJson"/> is a rally file of
    /// the library (<see cref="RallyFile.ToJson"/>) or a program of the site.
    /// </summary>
    /// <exception cref="InvalidDataException">Not a JSON object with each key once.</exception>
    public static string WithoutOffline(string rallyJson)
    {
        JsonObject? root;
        try
        {
            root = JsonNode.Parse(rallyJson, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException) { root = null; }
        if (root is null) throw new InvalidDataException("The rally is not a JSON object with each key once.");
        root.Remove("offline");
        return root.ToJsonString(Json.Options);
    }

    // ── Comparison ────────────────────────────────────────────────────────────

    /// <summary>
    /// What differs between the rally of the site and the online weekend of a
    /// save, field by field over what the site sends (calendar, rules, lobby,
    /// days); empty when the save already holds the rally. The save's random draws,
    /// seeds and what no menu shows are not compared. Hardcore mode's forced
    /// settings are applied to the site's rally first, as the game stores them.
    /// </summary>
    public static IReadOnlyList<string> Compare(Rally rally, RallyWeekend saved, GameCatalog catalog)
    {
        var want = rally.For(saved, catalog);
        var diff = new List<string>();

        if (!string.Equals(want.Calendar, saved.Calendar, StringComparison.OrdinalIgnoreCase))
            diff.Add($"Calendar: {CalendarName(saved.Calendar, catalog)} in the save, {CalendarName(want.Calendar, catalog)} on the site.");

        Flag("Hardcore mode", saved.HardCore, want.HardCore);
        Flag("Car damage", saved.DamagesEnabled, want.DamagesEnabled);
        Flag("Graphical damage", saved.GraphicalDamages, want.GraphicalDamages);
        Option("", RallyOption.Collisions, saved.Collisions, want.Collisions);
        Option("", RallyOption.Wear, saved.Wear, want.Wear);
        Option("", RallyOption.Failures, saved.MechanicalFailures, want.MechanicalFailures);
        Option("", RallyOption.Respawn, saved.ManualRespawn, want.ManualRespawn);
        Option("", RallyOption.Penalty, saved.Penalty, want.Penalty);
        if (saved.Lobby is { } lobby && want.Lobby is { } wantLobby)
        {
            if (lobby.MaxPlayers != wantLobby.MaxPlayers)
                diff.Add($"Max players: {lobby.MaxPlayers} in the save, {wantLobby.MaxPlayers} on the site.");
            Option("", RallyOption.LobbyCars, lobby.CarSelection, wantLobby.CarSelection);
        }

        if (saved.Stages.Count != want.Stages.Count)
            diff.Add($"Stages: {saved.Stages.Count} in the save, {want.Stages.Count} on the site.");
        for (int i = 0; i < Math.Min(saved.Stages.Count, want.Stages.Count); i++)
            Stage(i, saved.Stages[i], want.Stages[i]);
        return diff;

        void Stage(int i, RallyWeekendStage have, RallyWeekendStage need)
        {
            string ss = $"SS{i + 1}, ";
            if (have.Day != need.Day) diff.Add($"{ss}day: {have.Day + 1} in the save, {need.Day + 1} on the site.");
            if (StageKey(have.Stage, catalog) != StageKey(need.Stage, catalog))
                diff.Add($"{ss}stage: {StageName(have.Stage, catalog)} in the save, {StageName(need.Stage, catalog)} on the site.");
            else if (catalog.IsStageAlias(have.Stage))
                // the right stage under a name the game cannot run (an older write): written again
                diff.Add($"{ss}stage: {StageName(have.Stage, catalog)} stored as {have.Stage}, a name the game does not run.");
            if (!string.Equals(have.Zone, need.Zone, StringComparison.OrdinalIgnoreCase))
                diff.Add($"{ss}service park: {ZoneName(have.Zone)} in the save, {ZoneName(need.Zone)} on the site.");
            var (a, b) = (have.Weather, need.Weather);
            if (Math.Abs(a.StartTime - b.StartTime) >= 1)
                diff.Add($"{ss}start: {RallyFile.Clock(a.StartTime)} in the save, {RallyFile.Clock(b.StartTime)} on the site.");
            Option(ss, RallyOption.Weather, a.Weather, b.Weather);
            Flag(ss + "random weather", a.RandomWeather, b.RandomWeather);
            Option(ss, RallyOption.Target, a.TargetWeather, b.TargetWeather);
            Flag(ss + "random forecast", a.RandomTarget, b.RandomTarget);
            Option(ss, RallyOption.Probability, a.TargetProbability, b.TargetProbability);
            Option(ss, RallyOption.Persistency, a.Persistency, b.Persistency);
            Flag(ss + "dynamic weather", a.DynamicWeather, b.DynamicWeather);
            Option(ss, RallyOption.Speed, a.TimeSpeed, b.TimeSpeed);
            Option(ss, RallyOption.Grip, a.Grip, b.Grip);
            Share(ss + "road wetness", a.Wetness, b.Wetness);
            Share(ss + "snow level", a.Snow, b.Snow);
        }

        void Flag(string what, bool have, bool need)
        {
            if (have != need) diff.Add($"{what}: {OnOff(have)} in the save, {OnOff(need)} on the site.");
        }

        void Option(string where, string property, byte have, byte need)
        {
            if (have == need) return;
            string name = catalog.OptionName(property) ?? property;
            diff.Add($"{where}{name}: {Value(property, have)} in the save, {Value(property, need)} on the site.");
        }

        // the site writes 3 decimals at most (contract §6)
        void Share(string what, float have, float need)
        {
            if (Math.Abs(have - need) > 0.001f)
                diff.Add($"{what}: {RallyFields.Percent(have)} % in the save, {RallyFields.Percent(need)} % on the site.");
        }

        string Value(string property, byte value)
            => catalog.OptionValue(property, value) ?? value.ToString(CultureInfo.InvariantCulture);

        string ZoneName(string zone)
            => string.Equals(zone, RallyWeekendEdit.NoZone, StringComparison.OrdinalIgnoreCase)
                ? "none"
                : catalog.Zone(zone) is { } z ? $"{z.Name} ({z.Minutes} min)" : zone;
    }

    /// <summary>One form for a stage, whatever name or case it is given in: the
    /// catalog's id, through its aliases; the reduced name when the catalog does not know it.</summary>
    public static string StageKey(string stage, GameCatalog catalog)
        => catalog.Stage(stage)?.Id ?? GameCatalog.Key(stage);

    private static string StageName(string stage, GameCatalog catalog) => catalog.Stage(stage)?.Name ?? stage;

    private static string CalendarName(string calendar, GameCatalog catalog) => catalog.Calendar(calendar) ?? calendar;

    private static string OnOff(bool value) => value ? "on" : "off";
}
