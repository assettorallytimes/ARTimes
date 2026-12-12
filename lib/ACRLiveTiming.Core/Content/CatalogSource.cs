using System.IO;

namespace ACRLiveTiming.Content;

/// <summary>
/// Where the content catalog (acr-content.json, schema 3) comes from: the application's
/// choice. It sets <see cref="Open"/> before anything reads <see cref="ContentCatalog"/>
/// — field initializers count — and the catalog is then read once.
/// </summary>
public static class CatalogSource
{
    /// <summary>Opens the catalog; the reader disposes of the stream.</summary>
    public static Func<Stream>? Open { get; set; }
}
