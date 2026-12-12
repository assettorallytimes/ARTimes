using System.IO;

namespace ACRSaveManager.Services;

/// <summary>
/// Where <see cref="GameCatalog.Default"/> comes from. The catalog is not part
/// of this library: the application ships one and gives it here at startup.
/// </summary>
public static class CatalogSource
{
    /// <summary>
    /// Opens the community catalog (its data.json, UTF-8), closed once read. Set
    /// it before the first use of <see cref="GameCatalog.Default"/>, which reads
    /// it once and throws while it is null.
    /// </summary>
    public static Func<Stream>? Open { get; set; }
}
