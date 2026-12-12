using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using ACRSaveManager.Services;

namespace ARTimes.Site;

/// <summary>
/// "Create on assettorallytimes" (contract §7): the site's creation page, the rally
/// in the fragment of its address. A fragment never leaves the browser: no key, no
/// request, nothing created until the player, signed in, confirms on the page.
/// <c>#rally=&lt;base64url(deflate-raw(compact acr-rally JSON without offline))&gt;&amp;v=1</c>.
/// </summary>
public static class CreateLink
{
    /// <summary>The site's creation page, which reads the fragment (contract §7).</summary>
    public const string CreatePagePath = "/rallyes/creer";

    /// <summary>The fragment's version.</summary>
    public const int FormatVersion = 1;

    /// <summary>The most the page reads (contract §7): 32 KB of encoded data.</summary>
    public const int MaxEncodedLength = 32 * 1024;

    /// <summary>
    /// The address to open, or null when the rally is too large for it.
    /// <paramref name="rallyJson"/> is a rally file of the library or a program of
    /// the site; its <c>offline</c> block is left out and its stages take the
    /// catalog's ids (<see cref="ForSite"/>).
    /// </summary>
    public static string? Build(Uri site, string rallyJson, GameCatalog catalog)
    {
        string data = Encode(ForSite(rallyJson, catalog));
        return data.Length > MaxEncodedLength
            ? null
            : $"{SiteAddress.On(site, CreatePagePath)}#rally={data}&v={FormatVersion}";
    }

    /// <summary>
    /// The rally as the page takes it: without <c>offline</c>, and each stage the
    /// catalog knows under the catalog's id. A rally read from a save holds the
    /// game's own ids (<c>AlsaceS2MunsterFullReverse</c>), which ARTimes matches
    /// case aside and the page only as written: it would drop every stage.
    /// </summary>
    public static string ForSite(string rallyJson, GameCatalog catalog)
    {
        var root = JsonNode.Parse(RallyProgram.WithoutOffline(rallyJson))!.AsObject();
        if (root["days"] is JsonArray days)
        {
            foreach (var node in days.SelectMany(day => (day as JsonObject)?["stages"] as JsonArray ?? []))
            {
                if (node is JsonObject stage && stage["stage"] is JsonValue value && value.TryGetValue(out string? id)
                    && catalog.Stage(id) is { } known && known.Id != id)
                {
                    stage["stage"] = known.Id;
                }
            }
        }
        return root.ToJsonString(Json.Options);
    }

    /// <summary>The fragment's data: compact JSON without offline, deflate-raw, base64url without "=".</summary>
    public static string Encode(string rallyJson)
    {
        byte[] json = Encoding.UTF8.GetBytes(RallyProgram.WithoutOffline(rallyJson));
        using var packed = new MemoryStream();
        using (var deflate = new DeflateStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
            deflate.Write(json);
        return Convert.ToBase64String(packed.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>The JSON of a fragment's data, as the page reads it.</summary>
    /// <exception cref="InvalidDataException">Not data of a link.</exception>
    public static string Decode(string data)
    {
        try
        {
            string base64 = data.Replace('-', '+').Replace('_', '/');
            base64 += new string('=', (4 - base64.Length % 4) % 4);
            using var deflate = new DeflateStream(new MemoryStream(Convert.FromBase64String(base64)), CompressionMode.Decompress);
            using var reader = new StreamReader(deflate, new UTF8Encoding(false, true));
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or DecoderFallbackException)
        {
            throw new InvalidDataException("Not the data of a creation link.", ex);
        }
    }
}
