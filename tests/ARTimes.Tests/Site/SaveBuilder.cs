using System.Text;
using ACRSaveManager.Services;

namespace ARTimes.Tests.Site;

// Taken from the test fixtures of ACR Save Manager (same author, GPLv3), cut down to
// the player save: a file of the game's layout holding nothing but invented content,
// so that a test runs, and is shared, without a single real save.

/// <summary>
/// Little-endian byte writer with Unreal's FString rule: a pure-ASCII string is
/// written as single bytes under a positive length, anything else as UTF-16LE
/// under a negative length counting code units, null terminator included.
/// </summary>
internal sealed class Writer
{
    private readonly List<byte> _bytes = [];

    public int Length => _bytes.Count;

    public Writer Int32(int v) { _bytes.AddRange(BitConverter.GetBytes(v)); return this; }
    public Writer UInt16(ushort v) { _bytes.AddRange(BitConverter.GetBytes(v)); return this; }
    public Writer UInt32(uint v) { _bytes.AddRange(BitConverter.GetBytes(v)); return this; }
    public Writer Int64(long v) { _bytes.AddRange(BitConverter.GetBytes(v)); return this; }
    public Writer Float(float v) { _bytes.AddRange(BitConverter.GetBytes(v)); return this; }
    public Writer Byte(byte v) { _bytes.Add(v); return this; }
    public Writer Raw(byte[] v) { _bytes.AddRange(v); return this; }
    public Writer Zeros(int n) { _bytes.AddRange(new byte[n]); return this; }

    public Writer FString(string s)
    {
        if (s.Length == 0) return Int32(0);
        if (s.All(c => c < 0x80))
        {
            Int32(s.Length + 1);
            _bytes.AddRange(Encoding.ASCII.GetBytes(s));
            _bytes.Add(0);
        }
        else
        {
            Int32(-(s.Length + 1));
            _bytes.AddRange(Encoding.Unicode.GetBytes(s + "\0"));
        }
        return this;
    }

    public byte[] ToArray() => [.. _bytes];
}

/// <summary>Builds a PlayerDataSaveSlot file with an offline and an online Rally Weekend.</summary>
internal static class SaveBuilder
{
    public const string RaceEventSettings = "ERaceEventSerializableContext::RaceEventSettings";
    public const string RaceEventState = "ERaceEventSerializableContext::RaceEventState";

    private static void Header(Writer w, string property)
    {
        w.Raw("GVAS"u8.ToArray())
         .Int32(3).Int32(522).Int32(1017)              // save / UE4 / UE5 package versions
         .UInt16(5).UInt16(6).UInt16(1).UInt32(0)      // engine 5.6.1, changelist 0
         .FString("++UE5+Release-5.6")
         .Int32(3).Int32(2);                           // custom version format, count
        for (int i = 0; i < 2; i++)
            w.Raw([.. Enumerable.Range(0, 16).Select(b => (byte)(b * 7 + i))]).Int32(i + 1);
        w.FString("/Script/dmengine.SaveGameSlot");

        w.Byte(0).FString("None").Int32(0)             // pad, empty property list, flags
         .Int32(0)                                     // secondary custom versions: none
         .Int32(1).FString(property);                  // property_count, property name
    }

    /// <summary>
    /// A player save holding the offline Rally Weekend and, with
    /// <paramref name="onlineRally"/>, the online one (<see cref="OnlineWeekend"/>).
    /// </summary>
    /// <param name="rallyInProgress">Give the offline weekend the second context the
    /// game adds while a rally weekend is under way.</param>
    public static byte[] PlayerData(bool onlineRally = true, bool rallyInProgress = false)
    {
        var w = new Writer();
        Header(w, "PlayerSaveGameData");

        int sizeFieldAt = w.Length;
        w.Int32(0)                                     // size_field_1, patched below
         .Int32(87);                                   // size_field_2
        w.FString("fr").FString("French");

        w.Int32(1 + (onlineRally ? 1 : 0));            // the event configs
        EventConfig(w, "DefaultRally", "RallyWeekend", OfflineWeekend().Write(), versions: 2,
                    state: rallyInProgress ? RallyState() : null);
        if (onlineRally)
            EventConfig(w, "DefaultOnlineRally", "RallyWeekend", OnlineWeekend().Write(), versions: 3);

        // the stage and car selection past the list, no weather options yet
        w.FString("TestlandS2RidgeReverse").FString("TestCarGtA").Int32(0);

        Leaderboard(w, "DefaultRally", 1);
        Leaderboard(w, "TestStage_PART1_F", 2);

        // the profile, the only free text in the file
        w.Int32(2).Int32(511).Byte(0).FString("Tester").Zeros(16);

        byte[] data = w.ToArray();
        BitConverter.GetBytes(data.Length - (sizeFieldAt + 4)).CopyTo(data, sizeFieldAt);
        return data;
    }

    private static byte[] Pattern(int size, int seed) =>
        [.. Enumerable.Range(0, size).Select(i => (byte)(i * 31 + seed))];

    /// <summary>The weather of a stage: made-up values, all different.</summary>
    public static WeatherSettings Weather(byte weather = 3, float start = 30600) =>
        new(weather, 0.25f, false, 7, 0.75f, false, 2, 3, true, start, 4242, 0.2f, 0.6f, 4, 1);

    /// <summary>An offline Rally Weekend of two days, every value made up.</summary>
    public static RallyWeekend OfflineWeekend() => new(
        TyresConsumption: true, TyresDamage: 2, ManualRespawn: 2, FuelConsumption: false,
        DamagesEnabled: true, GraphicalDamages: false, Collisions: 1, Wear: 2, MechanicalFailures: 3,
        NextWeather: Weather(), HardCore: false,
        Ai: new AiSettings(7, 0.9f, 3, 1, 0.1f, 1, []),
        Penalty: 1,
        RunningOrder: new RunningOrderSettings(1, 5, 0.5f),
        Lobby: null,
        Calendar: "TestWeekendShort",
        Stages:
        [
            new RallyWeekendStage(0, "TestlandS1ValleyForward", Weather(), Weather(0, 28800), "ServiceParkDefault"),
            new RallyWeekendStage(1, "TestlandS2RidgeForward", Weather(5, 36000), Weather(0, 28800), "NoZone"),
        ],
        CustomName: "",
        IsCustom: true,
        CalendarInstanceId: Pattern(16, 6));

    /// <summary>An online Rally Weekend: the lobby in place of the opponents and the running order.</summary>
    public static RallyWeekend OnlineWeekend() => OfflineWeekend() with
    {
        Ai = null,
        RunningOrder = null,
        Lobby = new LobbySettings(16, 2),
        Penalty = 2,
        HardCore = true,
        Calendar = "TestWeekendMedium",
        IsCustom = false,
    };

    private static (string Name, byte[] Data)[] RallyState() =>
    [
        ("RaceEventTestProgressComponent", Pattern(4, 20)),
        ("RaceEventTestBoardComponent", Pattern(40, 21)),
        ("RaceEventTestSnapshotComponent", Pattern(64, 22)),
        ("RaceEventTestEntrantsComponent", Pattern(12, 23)),
    ];

    private static void EventConfig(Writer w, string name, string kind, byte[] data, int versions = 1,
                                     (string Name, byte[] Data)[]? state = null)
    {
        w.FString(name).Int32(state is null ? 1 : 2)   // event_name, n_contexts
         .FString(RaceEventSettings)
         .Int32(versions);                              // nb_versions
        for (int v = 0; v < versions; v++) w.Raw(Pattern(16, v + name.Length)).Int32(v + 1);   // UUID, version
        w.Int32(1)                                      // n_components
         .FString($"RaceEventRaceSettings{kind}Component")
         .Int32(data.Length).Raw(data);

        if (state is null) return;
        w.FString(RaceEventState).Int32(0).Int32(state.Length);   // no versions, the components
        foreach (var (component, bytes) in state)
            w.FString(component).Int32(bytes.Length).Raw(bytes);
    }

    private static void Leaderboard(Writer w, string name, int runs)
    {
        w.FString(name).Int32(1)                       // event_name, one session
         .FString("TestlandS1ValleyForward")
         .Int32(runs);
        for (int r = 0; r < runs; r++)
        {
            w.Int32(r).FString("TestCarRally2")
             .Int32(2)                                 // two checkpoints
             .Int32(0).Float(0).Float(0)
             .Int32(1).Float(60.5f + r).Float(60.5f + r)
             .Float(0).Zeros(8);                       // penalty + reserved
        }
        w.Int64(639_000_000_000_000_000);              // session timestamp
    }
}
