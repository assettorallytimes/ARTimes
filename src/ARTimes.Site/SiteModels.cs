using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ACRLiveTiming.Submission;

namespace ARTimes.Site;

/// <summary>The account of a key, as <c>GET /api/import/ping</c> names it (contract §2).</summary>
public sealed record Account(string Username, string DisplayName)
{
    /// <summary>The name shown in the status bar: the display name, else the username.</summary>
    public string Shown => DisplayName.Length > 0 ? DisplayName : Username;
}

/// <summary>Why the account sees a rally: it may host it, or it said it comes.</summary>
public enum RallyRole { Host, Participant }

/// <summary>The championship a rally is a round of.</summary>
public sealed record Championship(string Id, string Name, int? Round);

/// <summary>The car a rally imposes: <c>car</c> or <c>class</c>, and a catalog id.</summary>
public sealed record RallyCar(string Kind, string Id);

/// <summary>
/// One rally of <c>GET /api/import/rallies</c> (contract §3). <see cref="RallyJson"/>
/// is its program, the <c>acr-rally</c> object exactly as received (compact JSON),
/// read by <see cref="RallyProgram.Read(string, ACRSaveManager.Services.GameCatalog)"/> and kept with a launch.
/// A <see cref="Draft"/> is not published yet: it may be practised or saved, not launched.
/// </summary>
public sealed record SiteRally(
    string Id,
    RallyRole Role,
    string Name,
    DateTimeOffset StartsAt,
    bool Ranked,
    Championship? Championship,
    RallyCar? Car,
    string? LobbyPassword,
    Uri? Url,
    DateTimeOffset? UpdatedAt,
    string RallyJson,
    bool Draft = false);

/// <summary>The rallies of the account, and the entries left out because they did not read.</summary>
public sealed partial record RallyList(IReadOnlyList<SiteRally> Rallies, IReadOnlyList<string> Skipped)
{
    public const string SchemaVersion = "artimes-rallies/1";

    /// <summary>A rally id of the site: 1 to 64 of [A-Za-z0-9_-]. It goes into addresses.</summary>
    public static bool IsRallyId(string? id) => id is not null && RallyId().IsMatch(id);

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex RallyId();

    /// <summary>
    /// Reads a 200 answer. A wrong schema fails the whole answer; an entry that
    /// does not read is left out and named in <see cref="Skipped"/>, so one bad
    /// rally does not hide the others. A <c>url</c> elsewhere than on
    /// <paramref name="site"/> is dropped: ARTimes opens pages of the site only.
    /// </summary>
    public static SiteResult<RallyList> Parse(string json, Uri site)
    {
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(json);
            root = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return Bad("the list of rallies is not JSON.");
        }
        if (root.ValueKind != JsonValueKind.Object) return Bad("the list of rallies is not a JSON object.");
        string? schema = Json.Text(root, "schemaVersion");
        if (schema != SchemaVersion)
        {
            return SiteResult<RallyList>.Failure(new SiteError(SiteErrorKind.Outdated, 200, "unsupported_version",
                $"Unknown list format \"{TextSanitizer.Clean(schema, 40)}\": ARTimes needs an update."));
        }
        if (!root.TryGetProperty("rallies", out var items) || items.ValueKind != JsonValueKind.Array)
            return Bad("the answer has no list of rallies.");

        var rallies = new List<SiteRally>();
        var skipped = new List<string>();
        int index = 0;
        foreach (var item in items.EnumerateArray())
        {
            string? why;
            SiteRally? rally;
            try
            {
                why = Entry(item, site, out rally);
            }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException)
            {
                // a value of an unexpected type the reading missed: this rally only is left out
                (why, rally) = ($"a value does not read ({ex.GetType().Name}).", null);
            }
            if (rally is not null) rallies.Add(rally);
            else skipped.Add($"rallies[{index}]: {why}");
            index++;
        }
        return SiteResult<RallyList>.Success(new RallyList(rallies, skipped));
    }

    // A program with a key twice would fail each time it is read: the entry is left out.
    private static bool SingleKeys(JsonElement program)
    {
        try
        {
            using var _ = JsonDocument.Parse(program.GetRawText(), new JsonDocumentOptions { AllowDuplicateProperties = false });
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static SiteResult<RallyList> Bad(string why)
        => SiteResult<RallyList>.Failure(new SiteError(SiteErrorKind.BadResponse, 200, null, "Unexpected answer: " + why));

    // Null and the rally, or why it does not read.
    private static string? Entry(JsonElement e, Uri site, out SiteRally? rally)
    {
        rally = null;
        if (e.ValueKind != JsonValueKind.Object) return "not an object.";
        string? id = Json.Text(e, "id");
        if (!IsRallyId(id)) return "no valid id.";
        RallyRole? role = Json.Text(e, "role") switch
        {
            "host" => RallyRole.Host,
            "participant" => RallyRole.Participant,
            _ => null,
        };
        if (role is null) return $"{id}: unknown role.";
        if (!e.TryGetProperty("rally", out var program) || program.ValueKind != JsonValueKind.Object)
            return $"{id}: no program.";
        if (!SingleKeys(program)) return $"{id}: a key twice in its program.";
        if (Json.Date(e, "startsAt") is not DateTimeOffset startsAt) return $"{id}: no start date.";

        Championship? championship = null;
        if (e.TryGetProperty("championship", out var c) && c.ValueKind == JsonValueKind.Object
            && Json.Text(c, "id") is string cid && Json.Text(c, "name") is string cname)
        {
            championship = new Championship(cid, TextSanitizer.Clean(cname, 200),
                c.TryGetProperty("round", out var r) && r.ValueKind == JsonValueKind.Number && r.TryGetInt32(out int round) ? round : null);
        }

        RallyCar? car = null;
        if (e.TryGetProperty("car", out var k) && k.ValueKind == JsonValueKind.Object
            && Json.Text(k, "kind") is "car" or "class" && Json.Text(k, "id") is string carId)
        {
            car = new RallyCar(Json.Text(k, "kind")!, carId);
        }

        Uri? url = Uri.TryCreate(Json.Text(e, "url"), UriKind.Absolute, out var u) && SiteAddress.IsOnSite(site, u) ? u : null;
        rally = new SiteRally(
            id!,
            role.Value,
            TextSanitizer.Clean(Json.Text(e, "name") ?? id, 200),
            startsAt,
            e.TryGetProperty("ranked", out var ranked) && ranked.ValueKind == JsonValueKind.True,
            championship,
            car,
            Json.Text(e, "lobbyPassword"),
            url,
            Json.Date(e, "updatedAt"),
            program.GetRawText(),
            e.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True);
        return null;
    }
}

/// <summary>Where a capture launched from ARTimes is (contract §4).</summary>
public enum RunState { Started, Finished, Stopped }

/// <summary>Who captures: the host (Launch) or a participant (Capture as witness).</summary>
public enum RunRole { Host, Witness }

/// <summary>How the rally reached the host's game (contract §4, <c>save</c>).</summary>
public enum SaveMode { Written, Matched, Forced }

/// <summary>The body of <c>POST …/runs/{runId}/state</c>.</summary>
public sealed record RunStateReport(RunState State, RunRole Role, DateTimeOffset At, int StagesSent,
                                    string AppVersion, SaveMode? Save = null, string? LiveUrl = null,
                                    DateTimeOffset? LobbyAt = null)
{
    /// <summary>The JSON sent: <c>save</c>, <c>liveUrl</c> and <c>lobbyAt</c> for a host only.</summary>
    public byte[] ToJson()
    {
        var body = new Dictionary<string, object>
        {
            ["state"] = Json.Name(State),
            ["role"] = Json.Name(Role),
            ["at"] = Json.Iso(At),
            ["stagesSent"] = StagesSent,
            ["appVersion"] = AppVersion,
        };
        if (Role == RunRole.Host && Save is SaveMode save) body["save"] = Json.Name(save);
        if (Role == RunRole.Host && LiveUrl is string live) body["liveUrl"] = live;
        if (Role == RunRole.Host && LobbyAt is DateTimeOffset lobby) body["lobbyAt"] = Json.Iso(lobby);
        return JsonSerializer.SerializeToUtf8Bytes(body, Json.Options);
    }
}

/// <summary>The site's answer to <c>POST …/state</c>: for a host's <c>started</c>, the
/// address of the live page it serves (contract §5 bis), or null when it serves none.</summary>
public sealed record StateReceipt(Uri? LivePage);

/// <summary>The site's answer to a results send (contract §5): stored, not validated.</summary>
public sealed record ResultsReceipt(bool Created, string Code, string Message, bool Stale);

/// <summary>JSON helpers shared by the site client and the stores.</summary>
internal static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static string? Text(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static DateTimeOffset? Date(JsonElement e, string name)
        => Text(e, name) is string s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture,
               DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d) ? d : null;

    /// <summary>"started", "host", "written": an enum value as the contract writes it.</summary>
    public static string Name<T>(T value) where T : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    /// <summary>UTC, ISO 8601, milliseconds: "2026-12-03T20:04:11.512Z".</summary>
    public static string Iso(DateTimeOffset at)
        => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}
