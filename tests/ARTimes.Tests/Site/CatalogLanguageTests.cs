using ACRSaveManager.Services;

namespace ARTimes.Tests.Site;

/// <summary>
/// The embedded catalog in French, as the screens show it (Texts.Catalog): the
/// names of the game's French menus, the English ones where it has none.
/// </summary>
public class CatalogLanguageTests : SiteTest
{
    private static GameCatalog French => GameCatalog.In("fr");

    [Fact]
    public void The_program_reads_in_French()
    {
        Assert.Equal("Nuages", French.OptionValue(RallyOption.Weather, 2));          // "Clouds"
        Assert.Equal("Pluie légère", French.OptionValue(RallyOption.Weather, 5));    // "Light Rain"
        Assert.Equal("Parc d'assistance", French.Zone("ServiceParkDefault")?.Name);
        Assert.Equal("Vargåsvägen Est", French.Stage("swedens1vargasencut1forward")?.Name);
        Assert.Equal("Vallée de Munster Descente", French.Stage("alsaces2munsterfullreverse")?.Name);
    }

    [Fact]
    public void The_rallies_screen_reads_in_French()
    {
        Assert.Equal("Grèce", French.Location("greece")?.Name);
        Assert.Equal("Météo de départ", French.OptionName(RallyOption.Weather));
        Assert.Equal("Rallye de Suède - 2 jours", French.CalendarsIn("sweden")[1].Name);
    }

    /// <summary>Rallies' summary leaves out the days a calendar's name already tells ("… - 2 jours").</summary>
    [Fact]
    public void Every_French_calendar_ends_with_its_days()
    {
        foreach (var calendar in French.RallyLocations.SelectMany(l => French.CalendarsIn(l.Id)))
        {
            int days = calendar.Days.Count;
            Assert.EndsWith(days == 1 ? "1 jour" : $"{days} jours", calendar.Name);
        }
    }

    [Fact]
    public void French_names_the_same_ids()
    {
        Assert.Equal(Catalog.RallyLocations.SelectMany(l => Catalog.StagesIn(l.Id)).Select(s => s.Id),
                     French.RallyLocations.SelectMany(l => French.StagesIn(l.Id)).Select(s => s.Id));
        Assert.Equal(Catalog.Zones.Select(z => (z.Id, z.Minutes)), French.Zones.Select(z => (z.Id, z.Minutes)));
    }
}
