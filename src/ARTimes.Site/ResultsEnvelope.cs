using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using ACRLiveTiming.Submission;

namespace ARTimes.Site;

/// <summary>
/// The body of <c>POST /api/import/rally-results</c> (contract §5): Live Timing's
/// <c>acrlt-results/1.0</c> document, written by its library, with the envelope
/// ARTimes sets. The library's document is reworked as JSON rather than changed:
/// Live Timing keeps its own format.
/// </summary>
public static class ResultsEnvelope
{
    /// <summary>
    /// The results of a rally group. <paramref name="eventId"/> and
    /// <paramref name="role"/> are those of a launched rally (sent on their own,
    /// <c>automatic</c>; <c>operator-confirmed</c> when <paramref name="byHand"/>: a
    /// rally launched without a program, sent from Live after a preview); both null
    /// for a free weekend sent by hand (<c>operator-confirmed</c>, no <c>eventId</c>,
    /// filed by the site "to sort"). <c>runId</c> is the run's, not the group's;
    /// <c>startedAfterPairing</c> is never sent: it means nothing with an account key.
    /// <paramref name="resumedFrom"/>: for a rally taken up after a cut, the calendar
    /// order (from 1) of the first stage of each weekend that took it up; sent as
    /// <c>resumedFrom</c> only when there is one (contract §4).
    /// </summary>
    public static byte[] Build(ResultsSnapshot snapshot, string? eventId, string runId, RunRole? role,
                               string appVersion, DateTimeOffset generatedAt, bool byHand = false,
                               IReadOnlyList<int>? resumedFrom = null)
    {
        var library = JsonNode.Parse(ResultsPayload.ForFile(snapshot, generatedAt.UtcDateTime))!.AsObject();

        // the envelope first, in the contract's order, then the library's content
        var body = new JsonObject { ["schemaVersion"] = ResultsPayload.SchemaVersion };
        if (eventId is not null) body["eventId"] = eventId;
        body["runId"] = runId;
        body["generatedAt"] = Json.Iso(generatedAt);
        body["submissionMode"] = eventId is not null && !byHand ? "automatic" : "operator-confirmed";
        if (eventId is not null && role is RunRole r) body["role"] = Json.Name(r);
        body["appVersion"] = appVersion;
        if (resumedFrom is { Count: > 0 }) body["resumedFrom"] = new JsonArray([.. resumedFrom.Select(o => JsonValue.Create(o))]);

        string[] envelope = ["schemaVersion", "eventId", "runId", "generatedAt", "submissionMode", "role", "appVersion", "resumedFrom"];
        foreach (var (name, value) in library.ToList())
        {
            if (envelope.Contains(name)) continue;
            library.Remove(name);
            body[name] = value;
        }
        if (body["stages"] is JsonArray stages)
            foreach (var stage in stages.OfType<JsonObject>()) stage.Remove("startedAfterPairing");

        return JsonSerializer.SerializeToUtf8Bytes(body, Json.Options);
    }

    /// <summary>
    /// What the results say, whatever the time they are sent at: two snapshots
    /// with the same fingerprint would send the same results. The run reporter
    /// resends on a change of it, never on the clock alone.
    /// </summary>
    public static string Fingerprint(ResultsSnapshot snapshot)
        => Convert.ToHexString(SHA256.HashData(ResultsPayload.ForFile(snapshot, DateTime.UnixEpoch)));
}
