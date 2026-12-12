using System.Text.Json.Nodes;
using ARTimes.Site;

namespace ARTimes.Tests.Site;

/// <summary>Programs and lists of rallies as the site would send them: ids the catalog
/// knows, every other value made up.</summary>
internal static class Samples
{
    public static readonly string[] SwedenStages =
        ["swedens1vargasencut1reverse", "swedens3fredriksbergcut1forward", "swedens1vargasenfullforward"];

    /// <summary>One day, three stages, in the game's SwedenWeekendShort calendar.</summary>
    public static JsonObject Sweden(string name = "Test rally") => Program(name, "SwedenWeekendShort",
    [
        [Stage(SwedenStages[0], "08:00", "ServiceParkDefault", "WT_LIGHT_SNOW", snow: 0.3),
         Stage(SwedenStages[1], "13:00", weather: "WT_LIGHT_CLOUDS"),
         Stage(SwedenStages[2], "16:00", "ServiceParkDefault", "WT_HEAVY_CLOUDS")],
    ]);

    /// <summary>What the site sends for a classic rally published before its stages
    /// were chosen: no calendar, no day (contract §3.1).</summary>
    public static JsonObject NoProgram(string name = "Free rally")
    {
        var rally = Sweden(name);
        rally["calendar"] = "";
        rally["days"] = new JsonArray();
        return rally;
    }

    /// <summary>Two days, eight stages, in the game's AlsaceWeekendMedium calendar.</summary>
    public static JsonObject Alsace(string name = "Test Alsace") => Program(name, "AlsaceWeekendMedium",
    [
        [Stage("alsaces2munstershort2forward", "07:00", "ServiceParkDefault"), Stage("alsaces4saverneshort1forward", "15:00"),
         Stage("alsaces2munsterfullreverse", "17:00"), Stage("alsaces4savernefullforward", "19:00", "ServiceParkDefault"),
         Stage("alsaces2munstershort1forward", "22:00")],
        [Stage("alsaces4savernefullreverse", "08:00", "ServiceParkDefault"), Stage("alsaces4saverneshort1reverse", "10:00"),
         Stage("alsaces2munsterfullforward", "15:00", "ServiceParkDefault")],
    ]);

    public static JsonObject Program(string name, string calendar, JsonObject[][] days) => new()
    {
        ["format"] = "acr-rally",
        ["version"] = 1,
        ["name"] = name,
        ["game"] = "0.7.0",
        ["calendar"] = calendar,
        ["rules"] = new JsonObject
        {
            ["hardcore"] = false,
            ["damage"] = true,
            ["graphicalDamage"] = true,
            ["collisions"] = "Realistic",
            ["wear"] = "Realistic",
            ["mechanicalFailures"] = "Light",
            ["respawn"] = "Realistic",
            ["penalty"] = "Realistic",
        },
        ["online"] = new JsonObject { ["maxPlayers"] = 12, ["cars"] = "SameCar" },
        ["days"] = new JsonArray([.. days.Select(stages => (JsonNode)new JsonObject { ["stages"] = new JsonArray([.. stages]) })]),
    };

    public static JsonObject Stage(string id, string start, string? servicePark = null, string weather = "WT_CLEAR",
                                   double snow = 0)
    {
        var stage = new JsonObject { ["stage"] = id };
        if (servicePark is not null) stage["servicePark"] = servicePark;
        stage["start"] = start;
        stage["weather"] = new JsonObject
        {
            ["preset"] = weather,
            ["randomPreset"] = false,
            ["dynamic"] = false,
            ["forecast"] = weather,
            ["randomForecast"] = false,
            ["forecastProbability"] = "Low",
            ["persistency"] = "Standard",
            ["timeSpeed"] = "WT_SPEEDFIX",
            ["grip"] = "Optimal",
            ["wetness"] = 0,
            ["snow"] = snow,
        };
        return stage;
    }

    /// <summary>A rally of the list, as <see cref="RallyList.Parse"/> would give it.</summary>
    public static SiteRally Rally(string id = "r_TEST1", RallyRole role = RallyRole.Host, JsonObject? program = null)
        => new(id, role, "Test rally", new DateTimeOffset(2026, 12, 3, 20, 0, 0, TimeSpan.Zero), false, null, null,
               "pass", null, null, (program ?? Sweden()).ToJsonString());

    /// <summary>An answer of GET /api/import/rallies holding <paramref name="items"/>.</summary>
    public static string List(params JsonObject[] items)
        => new JsonObject { ["schemaVersion"] = RallyList.SchemaVersion, ["rallies"] = new JsonArray([.. items]) }.ToJsonString();

    public static JsonObject Item(string id, string role = "host", JsonObject? program = null) => new()
    {
        ["id"] = id,
        ["role"] = role,
        ["name"] = "Cols alsaciens",
        ["startsAt"] = "2026-12-03T20:00:00Z",
        ["ranked"] = true,
        ["championship"] = new JsonObject { ["id"] = "c_42", ["name"] = "Winter cup", ["round"] = 3 },
        ["car"] = new JsonObject { ["kind"] = "car", ["id"] = "peugeot208rally4" },
        ["lobbyPassword"] = "artimes",
        ["url"] = $"https://site.test/rallyes/{id}",
        ["updatedAt"] = "2026-12-01T18:12:40Z",
        ["rally"] = program ?? Alsace(),
    };
}
