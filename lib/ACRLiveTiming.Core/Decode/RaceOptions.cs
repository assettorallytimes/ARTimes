using System.Globalization;
using ACRLiveTiming.Content;

namespace ACRLiveTiming.Decode;

/// <summary>
/// The race and lobby options a rally weekend is run with, as its race settings
/// replicate them. The game sends a value only once it differs from its default
/// or changes: a value never received stays null, and is not assumed. Only the
/// options checked against the game's save files are read.
/// </summary>
public sealed record RaceOptions
{
    public const string ManualRespawnProperty = "RaceOptions.Respawn.ManualRespawn";
    public const string CollisionsProperty = "RaceOptions.CarDamage.Collisions";
    public const string WearProperty = "RaceOptions.CarDamage.Wear";
    public const string MechanicalFailuresProperty = "RaceOptions.CarDamage.MechanicalFailures";
    public const string DamagesEnabledProperty = "RaceOptions.CarDamage.bDamagesEnabled";
    public const string GraphicalDamagesProperty = "RaceOptions.CarDamage.bGraphicalDamages";
    public const string RacePenaltyProperty = "RacePenaltyOptions.RacePenalty";
    public const string MaxPlayersProperty = "LobbyOptions.MaxPlayers";
    public const string CarSelectionProperty = "LobbyOptions.CarSelectionOption";

    public int? ManualRespawn { get; init; }
    public int? Collisions { get; init; }
    public int? Wear { get; init; }
    public int? MechanicalFailures { get; init; }
    public bool? DamagesEnabled { get; init; }
    public bool? GraphicalDamages { get; init; }
    public int? RacePenalty { get; init; }
    public int? MaxPlayers { get; init; }
    public int? CarSelection { get; init; }

    public static RaceOptions From(RepObject o) => new()
    {
        ManualRespawn = o.Get<int>(ManualRespawnProperty),
        Collisions = o.Get<int>(CollisionsProperty),
        Wear = o.Get<int>(WearProperty),
        MechanicalFailures = o.Get<int>(MechanicalFailuresProperty),
        DamagesEnabled = o.Get<bool>(DamagesEnabledProperty),
        GraphicalDamages = o.Get<bool>(GraphicalDamagesProperty),
        RacePenalty = o.Get<int>(RacePenaltyProperty),
        MaxPlayers = o.Get<int>(MaxPlayersProperty),
        CarSelection = o.Get<int>(CarSelectionProperty),
    };

    /// <summary>The game's identifier of an option's value ("Realistic"), from the
    /// content catalog; the number when the catalog does not know it.</summary>
    public static string Id(string property, int value)
        => ContentCatalog.OptionId(property, value) ?? value.ToString(CultureInfo.InvariantCulture);
}
