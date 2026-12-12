using System.IO;
using System.Text.Json;
using ACRSaveManager.Services;

namespace ARTimes.Site;

/// <summary>
/// The class of each of the game's cars, from the community catalog the
/// application embeds (the save library's catalog does not hold them). Read once.
/// </summary>
public static class CarClasses
{
    private static readonly Lazy<Dictionary<string, string>> Classes = new(Read);

    /// <summary>The class of <paramref name="car"/>, or null when the catalog does not say.</summary>
    public static string? Of(string car) => Classes.Value.GetValueOrDefault(car);

    private static Dictionary<string, string> Read()
    {
        var classes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (CatalogSource.Open is not { } open) return classes;
        try
        {
            using var stream = open();
            using var doc = JsonDocument.Parse(stream);
            if (doc.RootElement.TryGetProperty("cars", out var cars) && cars.ValueKind == JsonValueKind.Array)
            {
                foreach (var car in cars.EnumerateArray())
                {
                    if (Json.Text(car, "id") is string id && Json.Text(car, "class") is string cls)
                        classes[id] = cls;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException) { }
        return classes;
    }
}
