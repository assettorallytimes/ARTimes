using System.IO;
using System.Runtime.Versioning;
using ACRSaveManager.Services;

namespace ARTimes.Site;

/// <summary>What became of a rally of the site and the host's save.</summary>
public enum SaveOutcomeKind
{
    /// <summary>The game was closed: ARTimes wrote the rally into the weekend.</summary>
    Written,
    /// <summary>The weekend already holds the rally: nothing to write.</summary>
    Matched,
    /// <summary>The weekend holds something else (<see cref="SaveOutcome.Differences"/>);
    /// a check only, nothing was to be written.</summary>
    Differs,
    /// <summary>The game runs and its weekend differs: it would overwrite a write.
    /// Close the game and retry, or set the weekend by hand in the game and retry.</summary>
    GameRunning,
    /// <summary>An anti-cheat sits beside the game: ARTimes writes nothing.</summary>
    AntiCheat,
    /// <summary>A rally is under way in the save: finish or retire from it in the game first.</summary>
    RallyInProgress,
    /// <summary>The save holds no such Rally Weekend yet: set one up once in the game.</summary>
    NoWeekend,
    /// <summary>The rally names what this ARTimes does not know: update ARTimes.</summary>
    UnknownContent,
    /// <summary>The rally does not read, or the game would refuse it.</summary>
    Invalid,
    /// <summary>The save is missing, unreadable, changed meanwhile, or the write failed
    /// its checks; <see cref="SaveOutcome.Detail"/> says what. Nothing was written,
    /// or the backup is named.</summary>
    Error,
}

/// <summary>
/// The outcome of <see cref="SaveInstaller"/>. Every kind but Written and Matched
/// leaves the host the choice: retry once the cause is gone, or "Launch anyway"
/// (<see cref="SaveMode.Forced"/>), so that ARTimes never blocks a host whose
/// game is right when ARTimes' check is wrong.
/// </summary>
public sealed record SaveOutcome(SaveOutcomeKind Kind, IReadOnlyList<string> Differences, string? Detail = null)
{
    /// <summary>What the started state tells the site; null when the host must choose.</summary>
    public SaveMode? Mode => Kind switch
    {
        SaveOutcomeKind.Written => SaveMode.Written,
        SaveOutcomeKind.Matched => SaveMode.Matched,
        _ => null,
    };

    internal static SaveOutcome Of(SaveOutcomeKind kind, string? detail = null) => new(kind, [], detail);
}

/// <summary>What the installer asks of the PC, so that tests need no game.</summary>
public interface IGameEnvironment
{
    /// <summary>True while the game or its launcher runs.</summary>
    bool IsRunning();

    /// <summary>The anti-cheat folder beside the game, or null.</summary>
    string? AntiCheatFolder();
}

/// <summary>The PC itself, through ACR Save Manager's library.</summary>
[SupportedOSPlatform("windows")]
public sealed class GameEnvironment : IGameEnvironment
{
    public bool IsRunning() => GameInstall.IsRunning();

    public string? AntiCheatFolder() => AntiCheat.Found();
}

/// <summary>
/// Puts a rally of the site into a Rally Weekend of the player save (the online
/// one for a launch, the offline one to train), with the guards and steps of the Rallies screen's write
/// (RalliesView.BtnWrite_Click), redone here without its dialogs: nothing while
/// the game runs or beside an anti-cheat, nothing over a rally under way, new
/// random draws, the result re-read before it reaches the disk, the save
/// unchanged since it was read, a backup first, an atomic write, then the file
/// read back. A save that already holds the rally is left as it is.
/// <para>The car the rally imposes goes into the save's selection with it: the
/// lobby's "Same car" and "Same class" follow the host's car. One the selection
/// already fits is kept.</para>
/// </summary>
public sealed class SaveInstaller(GameCatalog catalog, IGameEnvironment game)
{
    /// <summary>How many backups of the save are kept (the Rallies screen's setting).</summary>
    public int BackupsKept { get; init; } = 10;

    /// <summary>What becomes of a backup past <see cref="BackupsKept"/>: the
    /// application sends it to the Recycle Bin.</summary>
    public Action<string> DiscardBackup { get; init; } = File.Delete;

    /// <summary>Told each save written, its path and its bytes: the application keeps a
    /// copy (<see cref="WrittenSaves"/>). Never throws.</summary>
    public Action<string, byte[]> Written { get; init; } = (_, _) => { };

    public Random Random { get; init; } = new();

    /// <summary>The weekend written: <see cref="RallyProgram.OnlineEvent"/> (a launch) or
    /// <see cref="RallyProgram.OfflineEvent"/> (to train).</summary>
    public string Weekend { get; init; } = RallyProgram.OnlineEvent;

    /// <summary>The game's player save of this Windows user.</summary>
    public static string DefaultSavePath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "acr", "Saved", "SaveGames", SaveKind.PlayerData.FileName);

    /// <summary>Compares only: Matched, or Differs with the differences. Nothing is written.</summary>
    public SaveOutcome Check(string savePath, string rallyJson, RallyCar? car = null)
    {
        var read = Prepare(savePath, rallyJson, out var rally, out var original, out var list, out var weekend);
        if (read is not null) return read;
        var diff = Differences(rally!, weekend!, CarFor(car, list!, original!), list!);
        return diff.Count == 0 ? SaveOutcome.Of(SaveOutcomeKind.Matched)
            : new SaveOutcome(SaveOutcomeKind.Differs, diff);
    }

    /// <summary>
    /// Matched when the save holds the rally already; else Written once it is in,
    /// or why not. The differences come with a refusal, for the host to see.
    /// </summary>
    public SaveOutcome Install(string savePath, string rallyJson, RallyCar? car = null)
    {
        var read = Prepare(savePath, rallyJson, out var siteRally, out var original, out var list, out var weekend);
        if (read is not null) return read;

        string? newCar = CarFor(car, list!, original!);
        bool rallyDiffers = RallyProgram.Compare(siteRally!, weekend!, catalog).Count > 0;
        var diff = Differences(siteRally!, weekend!, newCar, list!);
        if (diff.Count == 0) return SaveOutcome.Of(SaveOutcomeKind.Matched);
        if (game.IsRunning()) return new SaveOutcome(SaveOutcomeKind.GameRunning, diff);
        if (list!.RallyInProgress) return new SaveOutcome(SaveOutcomeKind.RallyInProgress, diff, EventList.RallyUnderWay);
        if (game.AntiCheatFolder() is string folder) return new SaveOutcome(SaveOutcomeKind.AntiCheat, diff, folder);

        byte[] data = original!;
        try
        {
            if (rallyDiffers)
            {
                // the game draws its seeds again at each start: new ones at each write
                var rally = siteRally!.WithNewDraws(Random);
                var write = RallyWeekendEdit.Replace(data, rally, [Weekend], catalog);
                RallyWeekendEdit.Verify(write);
                data = write.Data;
            }
            if (newCar is not null)
            {
                var carWrite = CarSelection.Replace(data, newCar);
                CarSelection.Verify(data, carWrite);
                data = carWrite.Data;
            }
        }
        catch (InvalidDataException ex)
        {
            return new SaveOutcome(SaveOutcomeKind.Error, diff, "Nothing was written: " + ex.Message);
        }

        // the last moment before the disk: still closed, still the bytes compared
        if (game.IsRunning()) return new SaveOutcome(SaveOutcomeKind.GameRunning, diff);
        try
        {
            if (!File.ReadAllBytes(savePath).AsSpan().SequenceEqual(original))
                return new SaveOutcome(SaveOutcomeKind.Error, diff, "The save changed while it was being read: nothing was written. Retry.");

            var backup = BackupStore.Write(savePath, original!, BackupsKept, DiscardBackup);
            AtomicFile.Write(savePath, data);
            Written(savePath, data);

            byte[] back = File.ReadAllBytes(savePath);
            var again = WeekendOf(back, out var backList);
            if (!back.AsSpan().SequenceEqual(data) || again is null
                || RallyProgram.Compare(siteRally!, again, catalog).Count > 0
                || (newCar is not null && backList.Selection?.Car != newCar))
            {
                return new SaveOutcome(SaveOutcomeKind.Error, diff,
                    $"The save does not read back as written. Its backup: {backup.Path}");
            }
            return new SaveOutcome(SaveOutcomeKind.Written, diff, backup.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new SaveOutcome(SaveOutcomeKind.Error, diff, ex.Message);
        }
    }

    // The rally's differences, then the car's.
    private List<string> Differences(Rally rally, RallyWeekend weekend, string? newCar, EventList list)
    {
        var diff = RallyProgram.Compare(rally, weekend, catalog).ToList();
        if (newCar is not null)
            diff.Add($"Car: {CarName(list.Selection?.Car)} in the save, {CarName(newCar)} for the rally.");
        return diff;
    }

    private string CarName(string? id) => id is null ? "none" : catalog.Car(id)?.Name ?? id;

    /// <summary>
    /// The car the save's selection takes for the rally: the rally's car, or for a
    /// class the first of its cars the save knows (the player drove it), else the
    /// first of the catalog. Null when the selection fits already, when the save
    /// holds no selection, or when this ARTimes does not know the car or the class.
    /// A car the save names is written as the save spells it.
    /// </summary>
    internal string? CarFor(RallyCar? wanted, EventList list, byte[] save)
    {
        if (wanted is null || list.Selection is not { } selection) return null;
        var fitting = wanted.Kind == "class"
            ? catalog.Cars.Where(c => string.Equals(CarClasses.Of(c.Id), wanted.Id, StringComparison.OrdinalIgnoreCase)).ToList()
            : catalog.Car(wanted.Id) is { } one ? [one] : [];
        if (fitting.Count == 0 || (catalog.Car(selection.Car) is { } current && fitting.Contains(current))) return null;
        var recorded = CarSelection.Recorded(save);
        foreach (var car in fitting)
        {
            if (recorded.FirstOrDefault(k => catalog.Car(k) == car) is string spelled) return spelled;
        }
        return fitting[0].Id;
    }

    // Reads the rally and the save; null when both read, else why not.
    private SaveOutcome? Prepare(string savePath, string rallyJson, out Rally? rally, out byte[]? original,
                                 out EventList? list, out RallyWeekend? weekend)
    {
        rally = null;
        original = null;
        list = null;
        weekend = null;

        var program = RallyProgram.Read(rallyJson, catalog);
        if (program.Status == ProgramStatus.UnknownContent) return new SaveOutcome(SaveOutcomeKind.UnknownContent, program.Problems);
        if (program.Status is ProgramStatus.Invalid or ProgramStatus.Empty) return new SaveOutcome(SaveOutcomeKind.Invalid, program.Problems);
        rally = program.Rally;

        try
        {
            if (!File.Exists(savePath)) return SaveOutcome.Of(SaveOutcomeKind.Error, $"No save at {savePath}.");
            original = File.ReadAllBytes(savePath);
            if (!SaveFileParser.IsPlayerSave(original))
                return SaveOutcome.Of(SaveOutcomeKind.Error, $"{savePath} is not the game's player save.");
            weekend = WeekendOf(original, out list);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return SaveOutcome.Of(SaveOutcomeKind.Error, ex.Message);
        }
        return weekend is null ? SaveOutcome.Of(SaveOutcomeKind.NoWeekend) : null;
    }

    /// <summary>The <see cref="Weekend"/> of a save, or null when it holds none.</summary>
    private RallyWeekend? WeekendOf(byte[] save, out EventList list)
    {
        list = EventList.Find(save);
        var ev = list.Events.FirstOrDefault(e => e.Name == Weekend);
        return ev.Name is null ? null : RallyWeekend.Find(save, ev.Start);
    }
}
