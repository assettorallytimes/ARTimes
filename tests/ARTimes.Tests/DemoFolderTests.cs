using System.IO;
using System.Text.Json;
using ACRSaveManager.Services;
using ARTimes.Site;
using ARTimes.Tests.Site;

namespace ARTimes.Tests;

/// <summary>
/// Writes the folder the README screenshots are taken in: ARTimes' settings, the
/// account key of the demo site (tools/FakeSite --demo), a player save and a library
/// of rallies, all made up (stage, car and calendar names are the game's own, from
/// the catalog). On Windows only, for the key is kept with DPAPI. Point ARTIMES_DEMO
/// at an empty folder, or at one this test wrote before, or it is reported as
/// skipped. tools/shoot-window.ps1 tells the rest of the way. A SiteTest for the
/// catalog the application embeds.
/// </summary>
public class DemoFolderTests : SiteTest
{
    private const string Marker = ".artimes-demo";

    /// <summary>The key FakeSite --demo accepts (Samples.DemoKey there): no account's.</summary>
    private const string DemoKey = "acr_demoReadmeScreenshotsOnly";

    private static readonly string? Dir =
        Environment.GetEnvironmentVariable("ARTIMES_DEMO") is { Length: > 0 } d ? Path.GetFullPath(d) : null;

    /// <summary>The language ARTimes shows: ARTIMES_DEMO_LANGUAGE, English by default.</summary>
    private static readonly string Language =
        Environment.GetEnvironmentVariable("ARTIMES_DEMO_LANGUAGE") is { Length: > 0 } l ? l : "en";

    private sealed class DemoFactAttribute : FactAttribute
    {
        public DemoFactAttribute()
        {
            if (Dir is null) Skip = "ARTIMES_DEMO is not set to the folder to write the demo in.";
            else if (!OperatingSystem.IsWindows()) Skip = "The demo folder is written on Windows: its key is kept with DPAPI.";
        }
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    [DemoFact]
    public void Writes_the_demo_folder()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Contains(Language, new[] { "en", "fr" });
        string dir = Dir!;
        // Never over a folder of anything else, ARTimes' own data folder above all.
        if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any()
            && !File.Exists(Path.Combine(dir, Marker)))
        {
            Assert.Fail($"{dir} is neither empty nor a demo folder written before: pick an empty one.");
        }
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, Marker), "Made-up data for the README screenshots.\n");

        var rallies = Rallies();
        string library = Path.Combine(dir, "rallies");
        foreach (var rally in rallies)
        {
            Assert.Empty(rally.Problems(Catalog));
            RallyLibrary.Save(library, rally, Catalog);
        }

        string saves = Path.Combine(dir, "SaveGames");
        Directory.CreateDirectory(saves);
        string playerPath = Path.Combine(saves, "PlayerDataSaveSlot.sav");
        byte[] save = SaveBuilder.PlayerData();
        save = RallyWeekendEdit.Replace(save, rallies[0], ["DefaultRally"], Catalog).Data;
        save = RallyWeekendEdit.Replace(save, rallies[1], ["DefaultOnlineRally"], Catalog).Data;
        save = CarSelection.Replace(save, "Peugeot208Rally4").Data;
        File.WriteAllBytes(playerPath, save);

        // ARTimes keeps its files beside its exe: light theme, English unless asked, the window at
        // the size of the Home screenshot, no look for updates.
        File.WriteAllText(Path.Combine(dir, "ARTimes.json"), JsonSerializer.Serialize(new
        {
            Theme = "Light",
            Language,
            WinLeft = 80.0,
            WinTop = 60.0,
            WinWidth = 1200.0,
            WinHeight = 800.0,
            WinMaximized = false,
            CheckUpdates = false,
        }, Indented));
        File.WriteAllText(Path.Combine(dir, "Rallies.json"), JsonSerializer.Serialize(new
        {
            SavePath = playerPath,
            BackupsKept = 10,
        }, Indented));
        new KeyStore(dir).Save(DemoKey);

        // What ARTimes will show: the key, both weekends, the library.
        Assert.Equal(DemoKey, new KeyStore(dir).Load().Key);
        byte[] player = File.ReadAllBytes(playerPath);
        var list = EventList.Find(player);
        Assert.Equal("AlsaceWeekendMedium",
            RallyWeekend.Find(player, list.Events.First(e => e.Name == "DefaultRally").Start)!.Calendar);
        Assert.Equal("SwedenWeekendShort",
            RallyWeekend.Find(player, list.Events.First(e => e.Name == "DefaultOnlineRally").Start)!.Calendar);
        Assert.Equal(rallies.Length, RallyLibrary.List(library, Catalog).Count(e => e.Rally is not null));
    }

    /// <summary>The library: the first two also go into the save's offline and online weekends, with a Peugeot 208 Rally4 selected.</summary>
    private static Rally[] Rallies() =>
    [
        Make("Alsace tarmac", "AlsaceWeekendMedium", 15, [(1, 0, 0), (0, 0, 0), (2, 0.2f, 0)]),
        Make("Sweden sprint", "SwedenWeekendShort", 12, [(9, 0, 0.8f), (8, 0, 0.7f), (10, 0, 0.9f)]),
        Make("Monte Carlo winter", "MontecarloWeekendMedium", 11, [(0, 0, 0), (1, 0, 0), (8, 0, 0.3f), (2, 0, 0), (5, 0.4f, 0)]),
        Make("Wales in the rain", "WalesWeekendMedium", 13, [(6, 0.7f, 0), (5, 0.6f, 0), (3, 0.5f, 0), (7, 0.9f, 0)]),
        Make("Greece endurance", "GreeceWeekendLong", 14, [(0, 0, 0)]),
    ];

    /// <summary>
    /// One of the game's calendars as a new rally, each stage given the next weather,
    /// wetness and snow of <paramref name="weathers"/> (the last one repeats).
    /// </summary>
    private static Rally Make(string name, string calendarId, int seed, (byte Weather, float Wetness, float Snow)[] weathers)
    {
        var random = new Random(seed);
        var rally = Rally.New(name, Catalog, random);
        var calendar = Catalog.CalendarInfoOf(calendarId) ?? throw new InvalidOperationException($"No calendar {calendarId}.");
        var weekend = RallyWeekendEdit.FromCalendar(rally.Weekend, calendar, random);
        var stages = weekend.Stages.Select((s, i) =>
        {
            var (weather, wetness, snow) = weathers[Math.Min(i, weathers.Length - 1)];
            return s with { Weather = s.Weather with { Weather = weather, TargetWeather = weather, Wetness = wetness, Snow = snow } };
        }).ToList();
        return rally with { Weekend = weekend with { Stages = stages } };
    }
}
