using System.IO;
using System.Text.Json.Nodes;
using ACRSaveManager.Services;
using ARTimes.Site;

namespace ARTimes.Tests.Site;

public sealed class RallyProgramTests : SiteTest
{
    [Fact]
    public void A_program_of_the_site_reads_as_a_rally_with_offline_defaults()
    {
        var read = RallyProgram.Read(Samples.Alsace("Cols").ToJsonString(), Catalog);

        Assert.Equal(ProgramStatus.Ok, read.Status);
        Assert.Empty(read.Problems);
        var rally = read.Rally!;
        Assert.Equal("Cols", rally.Name);
        Assert.Equal("AlsaceWeekendMedium", rally.Weekend.Calendar);
        Assert.Equal(8, rally.Weekend.Stages.Count);
        Assert.Equal(5, rally.Weekend.Stages.Count(s => s.Day == 0));
        Assert.Equal(12, rally.Lobby.MaxPlayers);
        Assert.Equal(Rally.DefaultAi.Opponents, rally.Weekend.Ai!.Opponents);
        Assert.Equal(1f, rally.Weekend.Ai.Skill);
        // the player starts first: a custom running order, at position 1
        Assert.Equal(1, rally.Weekend.RunningOrder!.Type);
        Assert.Equal(1, rally.Weekend.RunningOrder.Position);
    }

    [Fact]
    public void The_stages_left_make_a_weekend_the_game_takes()
    {
        var program = Samples.Alsace("Cols");

        // cut in the middle of the first day: its stages left start with the day's park
        var left = RallyProgram.Remaining(program, 2)!;
        var days = left["days"]!.AsArray();
        Assert.Equal(2, days.Count);
        var first = days[0]!["stages"]!.AsArray();
        Assert.Equal(["alsaces2munsterfullreverse", "alsaces4savernefullforward", "alsaces2munstershort1forward"],
                     first.Select(s => (string?)s!["stage"]));
        Assert.Equal("ServiceParkDefault", (string?)first[0]!["servicePark"]);
        Assert.Equal(["stage", "servicePark", "start", "weather"], first[0]!.AsObject().Select(p => p.Key));
        Assert.Equal("17:00", (string?)first[0]!["start"]);
        Assert.Equal(3, days[1]!["stages"]!.AsArray().Count);
        Assert.Equal(program["rules"]!.ToJsonString(), left["rules"]!.ToJsonString());
        var read = RallyProgram.Read(left.ToJsonString(), Catalog);
        Assert.Equal(ProgramStatus.Ok, read.Status);
        Assert.Equal(6, read.Rally!.Weekend.Stages.Count);

        // the first day over: the second one alone, as it was
        var second = RallyProgram.Remaining(program, 5)!["days"]!.AsArray();
        Assert.Equal(program["days"]![1]!.ToJsonString(), Assert.Single(second)!.ToJsonString());

        // the program itself is left as it was
        Assert.Null(program["days"]![0]!["stages"]![2]!["servicePark"]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(9)]
    public void Nothing_to_take_up_makes_no_weekend(int from)
        => Assert.Null(RallyProgram.Remaining(Samples.Alsace(), from));

    [Theory]
    [InlineData("stage")]
    [InlineData("calendar")]
    [InlineData("game")]
    [InlineData("option")]
    [InlineData("servicePark")]
    public void What_this_version_does_not_know_is_refused(string what)
    {
        var rally = Samples.Sweden();
        var stage = rally["days"]![0]!["stages"]![0]!.AsObject();
        switch (what)
        {
            case "stage": stage["stage"] = "swedens9nowherefullforward"; break;
            case "calendar": rally["calendar"] = "MoonWeekendLong"; break;
            case "game": rally["game"] = "9.0.0"; break;
            case "option": rally["rules"]!["wear"] = "Extreme"; break;
            case "servicePark": stage["servicePark"] = "ServiceParkOnTheMoon"; break;
        }

        var read = RallyProgram.Read(rally.ToJsonString(), Catalog);

        Assert.Equal(ProgramStatus.UnknownContent, read.Status);
        Assert.NotEmpty(read.Problems);
        Assert.Null(read.Rally);
    }

    [Fact]
    public void A_program_missing_a_field_is_invalid()
    {
        var rally = Samples.Sweden();
        rally.Remove("rules");

        Assert.Equal(ProgramStatus.Invalid, RallyProgram.Read(rally.ToJsonString(), Catalog).Status);
        Assert.Equal(ProgramStatus.Invalid, RallyProgram.Read("[1,2]", Catalog).Status);
    }

    [Fact]
    public void A_rally_published_without_a_program_is_empty_not_unknown()
    {
        // what the site sends for a classic rally published before its stages were chosen
        var rally = Samples.Sweden();
        rally["calendar"] = "";
        rally["days"] = new JsonArray();
        Assert.Equal(ProgramStatus.Empty, RallyProgram.Read(rally.ToJsonString(), Catalog).Status);

        rally["days"] = new JsonArray(new JsonObject { ["stages"] = new JsonArray() });
        Assert.Equal(ProgramStatus.Empty, RallyProgram.Read(rally.ToJsonString(), Catalog).Status);
    }

    [Fact]
    public void Only_a_classic_rally_without_a_program_launches_by_hand_and_only_by_its_host()
    {
        var empty = RallyProgram.Read(Samples.NoProgram().ToJsonString(), Catalog).Status;
        var classic = Samples.Rally("r_FREE", program: Samples.NoProgram());

        Assert.Equal(LaunchMode.ByHand, RallyProgram.LaunchModeOf(classic, empty));
        // a Ranked always has a program; a witness has nothing to compare
        Assert.Equal(LaunchMode.None, RallyProgram.LaunchModeOf(classic with { Ranked = true }, empty));
        Assert.Equal(LaunchMode.None, RallyProgram.LaunchModeOf(classic with { Role = RallyRole.Participant }, empty));

        var rally = Samples.Rally("r_SWEDEN");
        Assert.Equal(LaunchMode.Program, RallyProgram.LaunchModeOf(rally, ProgramStatus.Ok));
        Assert.Equal(LaunchMode.Program, RallyProgram.LaunchModeOf(rally with { Role = RallyRole.Participant }, ProgramStatus.Ok));
        Assert.Equal(LaunchMode.Program, RallyProgram.LaunchModeOf(rally, ProgramStatus.UnknownContent));
        Assert.Equal(LaunchMode.None, RallyProgram.LaunchModeOf(rally, ProgramStatus.Invalid));
    }

    [Fact]
    public void Without_offline_drops_only_that_block()
    {
        var rally = Samples.Sweden();
        rally["offline"] = new JsonObject { ["opponents"] = 3 };

        var back = JsonNode.Parse(RallyProgram.WithoutOffline(rally.ToJsonString()))!.AsObject();

        rally.Remove("offline");
        Assert.True(JsonNode.DeepEquals(rally, back));
    }

    [Fact]
    public void Without_offline_refuses_a_key_twice()
    {
        string program = Samples.Sweden().ToJsonString();

        Assert.Throws<InvalidDataException>(() => RallyProgram.WithoutOffline("{\"format\":\"acr-rally\"," + program[1..]));
        Assert.Throws<InvalidDataException>(() => RallyProgram.WithoutOffline("[]"));
    }
}

public sealed class SaveInstallerTests : SiteTest
{
    private static string Sweden(Action<JsonObject>? change = null)
    {
        var rally = Samples.Sweden();
        change?.Invoke(rally);
        return rally.ToJsonString();
    }

    private static (TempFolder Folder, string Save) PlayerSave(bool onlineRally = true, bool rallyInProgress = false)
    {
        var folder = new TempFolder();
        string save = folder.File("PlayerDataSaveSlot.sav");
        File.WriteAllBytes(save, SaveBuilder.PlayerData(onlineRally, rallyInProgress));
        return (folder, save);
    }

    private static SaveInstaller Installer(FakeGame game) => new(Catalog, game)
    {
        Random = new Random(42),
        DiscardBackup = _ => { },
    };

    [Fact]
    public void Game_closed_the_rally_is_written_then_matches()
    {
        var (folder, save) = PlayerSave();
        using var _ = folder;
        var installer = Installer(new FakeGame());

        var before = installer.Check(save, Sweden());
        Assert.Equal(SaveOutcomeKind.Differs, before.Kind);
        Assert.Contains(before.Differences, d => d.Contains("calendar", StringComparison.OrdinalIgnoreCase));

        var written = installer.Install(save, Sweden());
        Assert.Equal(SaveOutcomeKind.Written, written.Kind);
        Assert.Equal(SaveMode.Written, written.Mode);
        Assert.True(File.Exists(written.Detail));   // the backup

        var week = RallyWeekend.Find(File.ReadAllBytes(save),
            EventList.Find(File.ReadAllBytes(save)).Events.First(e => e.Name == RallyProgram.OnlineEvent).Start)!;
        Assert.Equal("SwedenWeekendShort", week.Calendar);
        Assert.Equal(3, week.Stages.Count);

        Assert.Equal(SaveOutcomeKind.Matched, installer.Check(save, Sweden()).Kind);
        var again = installer.Install(save, Sweden());
        Assert.Equal(SaveOutcomeKind.Matched, again.Kind);
        Assert.Equal(SaveMode.Matched, again.Mode);
    }

    [Fact]
    public void A_saved_rally_that_differs_is_listed()
    {
        var (folder, save) = PlayerSave();
        using var _ = folder;
        var installer = Installer(new FakeGame());
        installer.Install(save, Sweden());

        var check = installer.Check(save, Sweden(r =>
        {
            r["rules"]!["hardcore"] = true;
            r["online"]!["maxPlayers"] = 8;
            r["days"]![0]!["stages"]![1]!["start"] = "14:30";
        }));

        Assert.Equal(SaveOutcomeKind.Differs, check.Kind);
        Assert.Equal(3, check.Differences.Count);
        Assert.Null(check.Mode);
    }

    [Fact]
    public void Nothing_is_written_while_the_game_runs()
    {
        var (folder, save) = PlayerSave();
        using var _ = folder;
        byte[] before = File.ReadAllBytes(save);

        var outcome = Installer(new FakeGame { Running = true }).Install(save, Sweden());

        Assert.Equal(SaveOutcomeKind.GameRunning, outcome.Kind);
        Assert.NotEmpty(outcome.Differences);
        Assert.Null(outcome.Mode);
        Assert.Equal(before, File.ReadAllBytes(save));
    }

    [Fact]
    public void Nothing_is_written_beside_an_anti_cheat()
    {
        var (folder, save) = PlayerSave();
        using var _ = folder;
        byte[] before = File.ReadAllBytes(save);

        var outcome = Installer(new FakeGame { AntiCheat = folder.File("EasyAntiCheat") }).Install(save, Sweden());

        Assert.Equal(SaveOutcomeKind.AntiCheat, outcome.Kind);
        Assert.Equal(before, File.ReadAllBytes(save));
    }

    [Fact]
    public void Nothing_is_written_over_a_rally_under_way()
    {
        var (folder, save) = PlayerSave(rallyInProgress: true);
        using var _ = folder;
        byte[] before = File.ReadAllBytes(save);

        var outcome = Installer(new FakeGame()).Install(save, Sweden());

        Assert.Equal(SaveOutcomeKind.RallyInProgress, outcome.Kind);
        Assert.Equal(before, File.ReadAllBytes(save));
    }

    [Fact]
    public void A_save_without_online_weekend_is_said_so()
    {
        var (folder, save) = PlayerSave(onlineRally: false);
        using var _ = folder;

        Assert.Equal(SaveOutcomeKind.NoWeekend, Installer(new FakeGame()).Install(save, Sweden()).Kind);
    }

    [Fact]
    public void An_unknown_program_is_not_written()
    {
        var (folder, save) = PlayerSave();
        using var _ = folder;
        byte[] before = File.ReadAllBytes(save);

        var outcome = Installer(new FakeGame()).Install(save, Sweden(r => r["game"] = "9.0.0"));

        Assert.Equal(SaveOutcomeKind.UnknownContent, outcome.Kind);
        Assert.Equal(before, File.ReadAllBytes(save));
    }

    private static RallyWeekend Weekend(string save, string name)
    {
        byte[] data = File.ReadAllBytes(save);
        return RallyWeekend.Find(data, EventList.Find(data).Events.First(e => e.Name == name).Start)!;
    }

    [Fact]
    public void Practice_writes_the_offline_weekend_and_leaves_the_online_one()
    {
        var (folder, save) = PlayerSave();
        using var _ = folder;
        byte[] online = Weekend(save, RallyProgram.OnlineEvent).Write();
        var installer = Installer(new FakeGame());
        var practice = new SaveInstaller(Catalog, new FakeGame())
        {
            Random = new Random(42),
            DiscardBackup = _ => { },
            Weekend = RallyProgram.OfflineEvent,
        };
        var car = new RallyCar("car", Catalog.Cars[0].Id);

        Assert.Equal(SaveOutcomeKind.Written, practice.Install(save, Sweden(), car).Kind);

        var offline = Weekend(save, RallyProgram.OfflineEvent);
        Assert.Equal("SwedenWeekendShort", offline.Calendar);
        Assert.Equal(3, offline.Stages.Count);
        Assert.Null(offline.Lobby);
        Assert.Equal(online, Weekend(save, RallyProgram.OnlineEvent).Write());
        Assert.Equal(Catalog.Cars[0].Id, SelectedCar(save));
        Assert.Equal(SaveOutcomeKind.Matched, practice.Install(save, Sweden(), car).Kind);
        Assert.Equal(SaveOutcomeKind.Differs, installer.Check(save, Sweden(), car).Kind);   // the online one is still the old one
    }

    [Fact]
    public void Practice_waits_for_the_game_to_close()
    {
        var (folder, save) = PlayerSave();
        using var _ = folder;
        byte[] before = File.ReadAllBytes(save);
        var practice = new SaveInstaller(Catalog, new FakeGame { Running = true }) { Weekend = RallyProgram.OfflineEvent };

        Assert.Equal(SaveOutcomeKind.GameRunning, practice.Install(save, Sweden()).Kind);
        Assert.Equal(before, File.ReadAllBytes(save));
    }

    [Theory]
    [InlineData(RallyProgram.OnlineEvent)]
    [InlineData(RallyProgram.OfflineEvent)]
    public void Fredriksbergs_short_reverse_is_written_as_the_game_stores_it(string weekend)
    {
        // a program with the spelling an older catalog had: the game crashes on it when the stage comes
        var (folder, save) = PlayerSave();
        using var _ = folder;
        var installer = new SaveInstaller(Catalog, new FakeGame())
        {
            Random = new Random(42),
            DiscardBackup = _ => { },
            Weekend = weekend,
        };
        string rally = Sweden(r => r["days"]![0]!["stages"]![2]!["stage"] = "swedens3fredriksbergcut1reverse");

        Assert.Equal(SaveOutcomeKind.Written, installer.Install(save, rally).Kind);

        Assert.Equal("swedens3fredriksbergcu1reverse", Weekend(save, weekend).Stages[2].Stage);
        Assert.Equal(SaveOutcomeKind.Matched, installer.Install(save, rally).Kind);

        // a weekend an older ARTimes wrote with the catalog's id is no match: it is written again
        var written = Weekend(save, weekend);
        var stages = written.Stages.ToList();
        stages[2] = stages[2] with { Stage = "swedens3fredriksbergcut1reverse" };
        File.WriteAllBytes(save, RallyWeekendEdit.Replace(File.ReadAllBytes(save), weekend, written with { Stages = stages }).Data);
        Assert.Equal(SaveOutcomeKind.Differs, installer.Check(save, rally).Kind);
        Assert.Equal(SaveOutcomeKind.Written, installer.Install(save, rally).Kind);
        Assert.Equal("swedens3fredriksbergcu1reverse", Weekend(save, weekend).Stages[2].Stage);
    }

    private static string SelectedCar(string save) => EventList.Find(File.ReadAllBytes(save)).Selection!.Car;

    [Fact]
    public void The_rallys_car_is_selected_with_it()
    {
        var (folder, save) = PlayerSave();
        using var _ = folder;
        var installer = Installer(new FakeGame());
        var car = new RallyCar("car", Catalog.Cars[0].Id);

        Assert.Contains(installer.Check(save, Sweden(), car).Differences, d => d.StartsWith("Car:", StringComparison.Ordinal));
        Assert.Equal(SaveOutcomeKind.Written, installer.Install(save, Sweden(), car).Kind);

        Assert.Equal(Catalog.Cars[0].Id, SelectedCar(save));
        Assert.Equal(SaveOutcomeKind.Matched, installer.Install(save, Sweden(), car).Kind);
    }

    [Fact]
    public void Each_save_written_is_told()
    {
        var (folder, save) = PlayerSave();
        using var _ = folder;
        var told = new List<(string Path, byte[] Bytes)>();
        var installer = new SaveInstaller(Catalog, new FakeGame())
        {
            DiscardBackup = _ => { },
            Written = (path, bytes) => told.Add((path, bytes)),
        };

        Assert.Equal(SaveOutcomeKind.Written, installer.Install(save, Sweden()).Kind);
        var one = Assert.Single(told);
        Assert.Equal(save, one.Path);
        Assert.Equal(File.ReadAllBytes(save), one.Bytes);
        // the save holds the rally already: nothing more is written
        installer.Install(save, Sweden());
        Assert.Single(told);
    }

    [Fact]
    public void A_class_takes_one_of_its_cars_and_keeps_a_car_that_fits()
    {
        var (folder, save) = PlayerSave();
        using var _ = folder;
        var installer = Installer(new FakeGame());
        var fits = Catalog.Cars.GroupBy(c => CarClasses.Of(c.Id)).First(g => g.Key is not null && g.Count() > 1).ToList();
        var cls = new RallyCar("class", CarClasses.Of(fits[0].Id)!);

        Assert.Equal(SaveOutcomeKind.Written, installer.Install(save, Sweden(), cls).Kind);
        Assert.Equal(fits[0].Id, SelectedCar(save));

        // another car of the class, picked by the player: it stays
        installer.Install(save, Sweden(), new RallyCar("car", fits[1].Id));
        Assert.Equal(SaveOutcomeKind.Matched, installer.Install(save, Sweden(), cls).Kind);
        Assert.Equal(fits[1].Id, SelectedCar(save));
    }

    [Fact]
    public void Only_the_car_differing_waits_for_the_game_to_close()
    {
        var (folder, save) = PlayerSave();
        using var _ = folder;
        Installer(new FakeGame()).Install(save, Sweden());
        byte[] before = File.ReadAllBytes(save);

        var outcome = Installer(new FakeGame { Running = true }).Install(save, Sweden(), new RallyCar("car", Catalog.Cars[0].Id));

        Assert.Equal(SaveOutcomeKind.GameRunning, outcome.Kind);
        Assert.Single(outcome.Differences);
        Assert.Equal(before, File.ReadAllBytes(save));
    }

    [Fact]
    public void A_car_this_version_does_not_know_is_left_out()
    {
        var (folder, save) = PlayerSave();
        using var _ = folder;
        var installer = Installer(new FakeGame());
        installer.Install(save, Sweden());

        Assert.Equal(SaveOutcomeKind.Matched, installer.Install(save, Sweden(), new RallyCar("car", "futurecar")).Kind);
        Assert.Equal(SaveOutcomeKind.Matched, installer.Install(save, Sweden(), new RallyCar("class", "futureclass")).Kind);
        Assert.Equal("TestCarGtA", SelectedCar(save));
    }

    [Fact]
    public void A_missing_save_is_an_error()
    {
        using var folder = new TempFolder();

        Assert.Equal(SaveOutcomeKind.Error, Installer(new FakeGame()).Install(folder.File("none.sav"), Sweden()).Kind);
    }
}
