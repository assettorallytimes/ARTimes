// FakeSite: a stand-in for assettorallytimes.com on this PC, to try ARTimes without
// the real site. It serves the routes ARTimes calls (contract artimes-site/1) from
// data held in memory, prints one line per request, and forgets everything when it
// stops.
//
//   dotnet run --project tools/FakeSite -- [options]
//
// then build ARTimes against it and paste the key it prints:
//
//   dotnet build src/ARTimes -p:SiteUrl=http://localhost:5199
//
// Options:
//   --port <n>             port on localhost (5199)
//   --key <acr_...>        the account key it accepts (a new acr_fake... key by default)
//   --fail-results <code>  answer the results with this HTTP status (500, 429, 413, 422...)
//   --fail-state <code>    answer the run states with this HTTP status
//   --fail-rallies <code>  answer the list of rallies with this HTTP status
//   --fail-live <code>     answer the live page's state with this HTTP status (409: another version)
//   --no-live-page         serve no live page: started is answered without livePage (the tunnel then)
//   --fail-count <n>       fail only the first n of those requests, then answer normally
//   --retry-after <s>      Retry-After sent with a 429 or a 503 (30)
//   --outdated             answer every API request with 426 client_outdated
//   --closed <id>          the rally answers 409 rally_closed (repeatable)
//   --start-in <minutes>   start of the first rally to host, from now (10)
//   --demo                 the rallies of the README screenshots in place of the test ones,
//                          made up, and the demo key (Samples.DemoKey) unless --key is given
//
// The account hosts three rallies (r_FAKEHOST1, r_FAKERANK2, and r_FAKEFREE4, a
// classic rally published without a program), has a draft (r_FAKEDRAFT5, listed with
// ?drafts=1 only) and takes part in one (r_FAKEJOIN3): role host on r_FAKEJOIN3 is
// refused with 403 not_host, a draft or an unknown rally with 404. GET /rallyes/creer shows what a creation link carries.
//
// The live page (contract §5 bis): the first host's started of a rally is answered
// with livePage http://localhost:<port>/live/<id>/, which serves Live Timing's page
// and, at state, the last state received, kept as it came.

using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using ACRLiveTiming;
using ACRLiveTiming.Web;

namespace FakeSite;

internal static class Program
{
    private static int Main(string[] args)
    {
        Options options;
        try { options = Options.Parse(args); }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine("See the top of tools/FakeSite/Program.cs for the options.");
            return 2;
        }

        var site = new Site(options, DateTimeOffset.UtcNow);
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://localhost:{options.Port}/");
        try { listener.Start(); }
        catch (HttpListenerException ex)
        {
            Console.Error.WriteLine($"Cannot listen on port {options.Port}: {ex.Message}");
            return 1;
        }

        Console.WriteLine($"FakeSite on http://localhost:{options.Port}/");
        Console.WriteLine($"Key: {options.Key}");
        Console.WriteLine($"Build ARTimes with -p:SiteUrl=http://localhost:{options.Port}");
        foreach (string line in site.Describe()) Console.WriteLine(line);
        Console.WriteLine("Ctrl+C to stop.");
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; listener.Stop(); };

        while (listener.IsListening)
        {
            HttpListenerContext context;
            try { context = listener.GetContext(); }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                break;
            }
            // one request at a time: the order of the lines is the order of arrival
            site.Handle(context);
        }
        return 0;
    }
}

internal sealed class Options
{
    public int Port { get; private set; } = 5199;
    public string Key { get; private set; } = "acr_fake" + RandomNumberGenerator.GetString(
        "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", 24);
    public int? FailResults { get; private set; }
    public int? FailState { get; private set; }
    public int? FailRallies { get; private set; }
    public int? FailLive { get; private set; }
    public bool NoLivePage { get; private set; }
    public int? FailCount { get; private set; }
    public int RetryAfter { get; private set; } = 30;
    public bool Outdated { get; private set; }
    public HashSet<string> Closed { get; } = [];
    public int StartIn { get; private set; } = 10;
    public bool Demo { get; private set; }

    public static Options Parse(string[] args)
    {
        var options = new Options();
        bool keyGiven = false;
        for (int i = 0; i < args.Length; i++)
        {
            string name = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{name} needs a value.");
            int Number(int min, int max)
            {
                string text = Next();
                return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= min && n <= max
                    ? n : throw new ArgumentException($"{name}: {text} is not a number from {min} to {max}.");
            }
            switch (name)
            {
                case "--port": options.Port = Number(1, 65535); break;
                case "--key":
                    keyGiven = true;
                    options.Key = Next();
                    if (!options.Key.StartsWith("acr_", StringComparison.Ordinal) || options.Key.Length < 20)
                        throw new ArgumentException("--key: a key starts with acr_ and has at least 16 characters after it.");
                    break;
                case "--fail-results": options.FailResults = Number(400, 599); break;
                case "--fail-state": options.FailState = Number(400, 599); break;
                case "--fail-rallies": options.FailRallies = Number(400, 599); break;
                case "--fail-live": options.FailLive = Number(400, 599); break;
                case "--no-live-page": options.NoLivePage = true; break;
                case "--fail-count": options.FailCount = Number(1, 1_000_000); break;
                case "--retry-after": options.RetryAfter = Number(0, 86_400); break;
                case "--outdated": options.Outdated = true; break;
                case "--closed": options.Closed.Add(Next()); break;
                case "--start-in": options.StartIn = Number(0, 100_000); break;
                case "--demo": options.Demo = true; break;
                default: throw new ArgumentException($"Unknown option {name}.");
            }
        }
        if (options.Demo && !keyGiven) options.Key = Samples.DemoKey;
        return options;
    }
}

/// <summary>The site: its rallies, what it received, and the answers.</summary>
internal sealed class Site
{
    private const string ResultsSchema = "acrlt-results/1.0";
    private const int MaxBody = 2 * 1024 * 1024;
    private const int MaxLiveState = 512 * 1024;
    private const string LivePageVersion = "1";

    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly Options _options;
    private readonly string _origin;
    private readonly List<FakeRally> _rallies;
    private readonly Dictionary<string, int> _failures = [];
    private readonly Dictionary<string, (int Status, string Body)> _receipts = [];   // by Idempotency-Key
    private readonly HashSet<string> _runsWithResults = [];
    private readonly Dictionary<string, (string RunId, bool Over)> _hostRuns = [];   // the official host run of a rally
    private readonly Dictionary<string, string> _liveStates = [];                    // by rally, as received
    private readonly Lazy<string> _livePage = new(LivePage);

    public Site(Options options, DateTimeOffset now)
    {
        _options = options;
        _origin = $"http://localhost:{options.Port}";
        _rallies = options.Demo ? Samples.Demo(now) : Samples.Rallies(now, options.StartIn);
    }

    public IEnumerable<string> Describe()
    {
        foreach (var r in _rallies)
            yield return $"  {r.Id,-12} {r.Role,-11} {r.StartsAt:yyyy-MM-dd HH:mm}Z  {r.Name}"
                       + (_options.Closed.Contains(r.Id) ? "  (closed)" : "");
    }

    public void Handle(HttpListenerContext context)
    {
        var request = context.Request;
        string path = request.Url?.AbsolutePath ?? "/";
        string method = request.HttpMethod;
        Answer answer;
        string summary;
        try
        {
            (answer, summary) = Route(request, method, path);
        }
        catch (Exception ex)
        {
            answer = Error(500, "server_error", "The fake site failed: " + ex.GetType().Name);
            summary = ex.Message;
        }

        try
        {
            var response = context.Response;
            response.StatusCode = answer.Status;
            foreach (var (name, value) in answer.Headers) response.Headers[name] = value;
            if (answer.Body is not null)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(answer.Body);
                response.ContentType = answer.ContentType;
                response.ContentLength64 = bytes.Length;
                response.OutputStream.Write(bytes);
            }
            response.Close();
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException)
        {
            summary += " (answer lost: " + ex.GetType().Name + ")";
        }
        Console.WriteLine($"{DateTime.Now:HH:mm:ss} {method,-4} {path} -> {answer.Status} {summary}".TrimEnd());
    }

    private (Answer, string) Route(HttpListenerRequest request, string method, string path)
    {
        string[] parts = path.Trim('/').Split('/');

        // pages a browser opens: the rally's page, and the creation page of a link
        if (method == "GET" && path.TrimEnd('/') == "/rallyes/creer") return (Page(CreatePage), "creation page");
        if (method == "GET" && parts is ["live", var liveId] && !path.EndsWith('/'))
        {
            var moved = new Answer(301, "", "text/plain; charset=utf-8");
            moved.Headers["Location"] = $"/live/{liveId}/";   // the page reads its state beside it
            return (moved, "to the folder");
        }
        if (method == "GET" && parts is ["live", var liveId2]) return LivePageOf(liveId2);
        if (method == "GET" && parts is ["live", var stateId, "state"]) return LiveStateOf(stateId);
        if (method == "GET" && parts is ["rallyes", var pageId])
        {
            var shown = Find(pageId);
            return shown is null
                ? (new Answer(404, "Not found", "text/plain; charset=utf-8"), "")
                : (Page($"<h1>{WebUtility.HtmlEncode(shown.Name)}</h1><p>{shown.Id}, fake site.</p>"), shown.Id);
        }

        if (parts is not ["api", "import", ..]) return (Error(404, "not_found", "No such route."), "");
        if (_options.Outdated) return (Error(426, "client_outdated", "This version of ARTimes is too old."), Agent(request));
        if (Authorize(request) is { } refused) return (refused, Agent(request));

        return (method, parts) switch
        {
            ("GET", [_, _, "ping"]) => (Ping(_options.Demo), Agent(request)),
            ("GET", [_, _, "rallies"]) => Fail("rallies", _options.FailRallies) is { } failed
                ? (failed, "failure asked for")
                : (Json(200, RallyList(request.QueryString["drafts"] == "1")), $"{_rallies.Count} rallies, {request.Headers["Accept-Language"]}"),
            ("POST", [_, _, "rallies", var id, "runs", var runId, "state"]) => State(request, id, runId),
            ("PUT", [_, _, "rallies", var id, "runs", var runId, "live"]) => Live(request, id, runId),
            ("POST", [_, _, "rally-results"]) => Results(request),
            _ => (Error(404, "not_found", "No such route."), ""),
        };
    }

    // ── Routes ────────────────────────────────────────────────────────────────

    private Answer? Authorize(HttpListenerRequest request)
    {
        string? header = request.Headers["Authorization"];
        if (string.IsNullOrEmpty(header) || !header.StartsWith("Bearer ", StringComparison.Ordinal))
            return Error(401, "key_required", "An account key is required.");
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(header["Bearer ".Length..]),
                                                       Encoding.UTF8.GetBytes(_options.Key))
            ? null
            : Error(401, "key_invalid", "This key is not valid.");
    }

    private static Answer Ping(bool demo) => Json(200, new JsonObject
    {
        ["ok"] = true,
        ["user"] = demo
            ? new JsonObject { ["username"] = "hairpin_hero", ["displayName"] = "Hairpin_Hero" }
            : new JsonObject { ["username"] = "fakehost", ["displayName"] = "Fake Host" },
        ["companion"] = new JsonObject { ["latestVersion"] = "0.0.0" },
    });

    private (Answer, string) State(HttpListenerRequest request, string id, string runId)
    {
        if (Fail("state", _options.FailState) is { } failed) return (failed, "failure asked for");
        if (ReadJson(request, out string? problem) is not JsonObject body)
            return (Error(400, "bad_request", problem ?? "Not JSON."), problem ?? "");
        if (!Guid.TryParse(runId, out _)) return (Error(400, "bad_request", "runId is not a UUID."), runId);

        string? state = Text(body, "state"), role = Text(body, "role");
        if (state is not ("started" or "finished" or "stopped") || role is not ("host" or "witness"))
            return (Error(400, "bad_request", "state or role is not one of the contract's."), $"{state} {role}");
        if (Refuse(id, role) is { } refused) return (refused, $"{id} {role}");

        string summary = $"{id} run {runId[..8]} {state} {role} stagesSent={body["stagesSent"]}";
        if (body["save"] is not null) summary += $" save={body["save"]}";
        if (body["liveUrl"] is not null) summary += $" live={body["liveUrl"]}";
        if (body["lobbyAt"] is not null) summary += $" lobbyAt={body["lobbyAt"]}";
        if (role == "witness" && (body["save"] is not null || body["liveUrl"] is not null || body["lobbyAt"] is not null))
            summary += " WARNING: a witness sent save, liveUrl or lobbyAt";

        var answer = new JsonObject { ["ok"] = true };
        if (role == "host")
        {
            // the first host's run is the official one; another host's gets no page
            if (!_hostRuns.TryGetValue(id, out var official)) _hostRuns[id] = official = (runId, false);
            if (official.RunId == runId)
            {
                if (state != "started") _hostRuns[id] = (runId, true);
                else if (!_options.NoLivePage)
                {
                    answer["livePage"] = $"{_origin}/live/{id}/";
                    summary += " -> livePage";
                    if (body["liveUrl"] is not null) summary += " WARNING: liveUrl sent with a page on the site";
                }
            }
            else summary += " (second host: no page)";
        }
        return (Json(200, answer), summary);
    }

    // PUT …/live: kept as it came, never read but to check it is JSON.
    private (Answer, string) Live(HttpListenerRequest request, string id, string runId)
    {
        string run = runId[..Math.Min(8, runId.Length)];
        if (Fail("live", _options.FailLive) is { } failed)
        {
            Drain(request);
            return (failed, "failure asked for");
        }
        if (Refuse(id, "host") is { } refused) return (refused, id);
        if (!_hostRuns.TryGetValue(id, out var official) || official.RunId != runId || official.Over || _options.NoLivePage)
        {
            Drain(request);
            return (Error(403, "not_host", "Not the host's run in progress."), $"{id} run {run}");
        }
        if (request.Headers["X-Live-Page-Version"] != LivePageVersion)
        {
            Drain(request);
            return (Error(409, "live_page_outdated", $"This site shows version {LivePageVersion} of the live page."),
                    $"version {request.Headers["X-Live-Page-Version"] ?? "none"}");
        }

        byte[] sent = ReadAll(request);
        byte[] state;
        try
        {
            state = request.Headers["Content-Encoding"] == "gzip" ? Gunzip(sent, MaxLiveState + 1) : sent;
        }
        catch (InvalidDataException)
        {
            return (Error(400, "bad_request", "Not gzip."), "");
        }
        if (state.Length > MaxLiveState) return (Error(413, "too_large", "More than 512 KB."), $"{state.Length}+ bytes");
        string json = Encoding.UTF8.GetString(state);
        try { using var _ = JsonDocument.Parse(json); }
        catch (JsonException) { return (Error(400, "bad_request", "Not JSON."), ""); }

        _liveStates[id] = json;
        return (new Answer(204, null, ""), $"{id} run {run} live state, {sent.Length} bytes ({state.Length} unzipped)");
    }

    private (Answer, string) LivePageOf(string id)
    {
        if (Find(id) is not { } rally) return (new Answer(404, "Not found", "text/plain; charset=utf-8"), id);
        string title = WebUtility.HtmlEncode(rally.Name);
        return (new Answer(200, _livePage.Value.Replace(PageTemplate.TitleToken, title), "text/html; charset=utf-8"),
                $"{id} live page");
    }

    private (Answer, string) LiveStateOf(string id)
    {
        if (!_liveStates.TryGetValue(id, out string? json)) return (Error(404, "no_live_state", "Nothing received yet."), id);
        var answer = new Answer(200, json, "application/json; charset=utf-8");
        answer.Headers["X-Content-Type-Options"] = "nosniff";
        answer.Headers["Cache-Control"] = "public, max-age=1";
        return (answer, $"{id} {json.Length} bytes");
    }

    // The site's copy of Live Timing's page: filled with ARTimes' identity, once.
    private static string LivePage()
    {
        var core = typeof(PageTemplate).Assembly;
        string name = core.GetManifestResourceNames().Single(n => n.EndsWith("index.html", StringComparison.OrdinalIgnoreCase));
        using var stream = core.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        using var logoStream = typeof(Site).Assembly.GetManifestResourceStream("ARTimes.png")!;
        using var logo = new MemoryStream();
        logoStream.CopyTo(logo);
        var identity = new AppIdentity { Name = "ARTimes", Product = "ARTimes", Version = "fake", PageIcon = logo.ToArray() };
        return PageTemplate.Fill(reader.ReadToEnd(), identity, "artimes").Replace("<!--HEAD_META-->", "");
    }

    private (Answer, string) Results(HttpListenerRequest request)
    {
        if (Fail("results", _options.FailResults) is { } failed) return (failed, "failure asked for");

        string? idempotencyKey = request.Headers["Idempotency-Key"];
        if (idempotencyKey is not null && _receipts.TryGetValue(idempotencyKey, out var receipt))
        {
            Drain(request);
            return (Json(receipt.Status, JsonNode.Parse(receipt.Body)!), "same Idempotency-Key: answer repeated");
        }

        if (request.ContentLength64 > MaxBody) return (Error(413, "too_large", "More than 2 MB."), $"{request.ContentLength64} bytes");
        if (ReadJson(request, out string? problem) is not JsonObject body)
            return problem == "too_large"
                ? (Error(413, "too_large", "More than 2 MB."), "")
                : (Error(400, "bad_request", problem ?? "Not JSON."), problem ?? "");
        if (Text(body, "schemaVersion") != ResultsSchema)
            return (Error(400, "unsupported_version", $"schemaVersion is not {ResultsSchema}."), Text(body, "schemaVersion") ?? "");

        string? eventId = Text(body, "eventId"), runId = Text(body, "runId"), role = Text(body, "role");
        string mode = Text(body, "submissionMode") ?? "?";
        var stages = body["stages"] as JsonArray;
        var drivers = body["participants"] as JsonArray;
        string summary = $"{eventId ?? "(no event: to sort)"} run {runId?[..Math.Min(8, runId.Length)]} {role ?? "-"} {mode} "
                       + $"{stages?.Count ?? 0} stages, {drivers?.Count ?? 0} drivers, key {idempotencyKey?[..Math.Min(8, idempotencyKey.Length)] ?? "none"}";
        if (stages?.OfType<JsonObject>().Any(s => s.ContainsKey("startedAfterPairing")) == true)
            summary += " WARNING: startedAfterPairing present";

        if (eventId is not null && Refuse(eventId, role ?? "host") is { } refused) return (refused, summary);
        if (stages is not { Count: > 0 } || drivers is not { Count: > 0 })
            return (Error(422, "invalid_content", "No stage or no driver."), summary);

        bool replaced = !_runsWithResults.Add($"{eventId}/{runId}");
        int status = replaced ? 200 : 201;
        var answer = new JsonObject
        {
            ["accepted"] = true,
            ["code"] = eventId is null ? "to_sort" : replaced ? "replaced" : "stored",
            ["message"] = $"Provisional result stored: {stages.Count} stages, {drivers.Count} drivers.",
            ["rallyId"] = eventId,
            ["runId"] = runId,
            ["stale"] = false,
        };
        if (idempotencyKey is not null) _receipts[idempotencyKey] = (status, answer.ToJsonString());
        return (Json(status, answer), summary);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    // 404, 409 or 403 for a rally and a role; null when allowed.
    private Answer? Refuse(string id, string role)
    {
        var rally = Find(id);
        if (rally is null || rally.Draft) return Error(404, "rally_not_found", "No such rally.");
        if (_options.Closed.Contains(id)) return Error(409, "rally_closed", "This rally is closed.");
        if (role == "host" && rally.Role != "host") return Error(403, "not_host", "You cannot host this rally.");
        return null;
    }

    private FakeRally? Find(string id) => _rallies.FirstOrDefault(r => r.Id == id);

    // The failure asked for on the command line, for the first --fail-count requests of a kind.
    private Answer? Fail(string kind, int? status)
    {
        if (status is not int code) return null;
        int done = _failures.GetValueOrDefault(kind);
        if (_options.FailCount is int count && done >= count) return null;
        _failures[kind] = done + 1;
        string name = code switch
        {
            400 => "bad_request",
            401 => "key_invalid",
            403 => "not_host",
            404 => "rally_not_found",
            409 => "rally_closed",
            413 => "too_large",
            422 => "invalid_content",
            426 => "client_outdated",
            429 => "rate_limited",
            _ => "server_error",
        };
        var answer = Error(code, name, $"Failure {done + 1} asked for on the command line.");
        if (code is 429 or 503) answer.Headers["Retry-After"] = _options.RetryAfter.ToString(CultureInfo.InvariantCulture);
        return answer;
    }

    // the drafts only to a client that asks for them (?drafts=1)
    private JsonObject RallyList(bool drafts)
    {
        var list = new JsonArray();
        foreach (var r in _rallies.Where(r => !_options.Closed.Contains(r.Id) && (drafts || !r.Draft)))
        {
            var item = new JsonObject
            {
                ["id"] = r.Id,
                ["role"] = r.Role,
                ["name"] = r.Name,
                ["startsAt"] = r.StartsAt.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                ["ranked"] = r.Ranked,
            };
            if (r.Championship is not null) item["championship"] = r.Championship.DeepClone();
            if (r.Car is not null) item["car"] = r.Car.DeepClone();
            if (r.Password is not null) item["lobbyPassword"] = r.Password;
            item["url"] = $"{_origin}/rallyes/{r.Id}";
            item["updatedAt"] = r.UpdatedAt.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            item["rally"] = r.Program.DeepClone();
            if (r.Draft) item["draft"] = true;
            list.Add(item);
        }
        return new JsonObject { ["schemaVersion"] = "artimes-rallies/1", ["rallies"] = list };
    }

    private static JsonNode? ReadJson(HttpListenerRequest request, out string? problem)
    {
        problem = null;
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = request.InputStream.Read(chunk)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaxBody)
            {
                problem = "too_large";
                return null;
            }
        }
        try { return JsonNode.Parse(Encoding.UTF8.GetString(buffer.ToArray())); }
        catch (JsonException ex)
        {
            problem = "Not JSON: " + ex.Message;
            return null;
        }
    }

    // The body, cut at 4 MB (the real site refuses past 2 MB): never held whole.
    private static byte[] ReadAll(HttpListenerRequest request)
    {
        const int Limit = 4 * 1024 * 1024;
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[16 * 1024];
        int read;
        while (buffer.Length < Limit && (read = request.InputStream.Read(chunk, 0, chunk.Length)) > 0)
            buffer.Write(chunk, 0, (int)Math.Min(read, Limit - buffer.Length));
        return buffer.ToArray();
    }

    // At most `limit` bytes: a bigger state is refused, never held whole.
    private static byte[] Gunzip(byte[] data, int limit)
    {
        using var gzip = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = gzip.Read(chunk)) > 0 && buffer.Length < limit) buffer.Write(chunk, 0, read);
        return buffer.ToArray();
    }

    private static long Drain(HttpListenerRequest request)
    {
        long length = 0;
        var chunk = new byte[81920];
        int read;
        while ((read = request.InputStream.Read(chunk)) > 0) length += read;
        return length;
    }

    private static string? Text(JsonObject body, string name)
        => body[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static string Agent(HttpListenerRequest request) => request.UserAgent ?? "(no User-Agent)";

    private static Answer Json(int status, JsonNode body)
        => new(status, body.ToJsonString(Compact), "application/json; charset=utf-8");

    private static Answer Error(int status, string code, string message)
        => Json(status, new JsonObject { ["code"] = code, ["error"] = message });

    private static Answer Page(string body)
        => new(200, $"<!doctype html><meta charset=\"utf-8\"><title>Fake site</title><body style=\"font-family:sans-serif\">{body}</body>",
               "text/html; charset=utf-8");

    // Decodes #rally=<base64url(deflate-raw(JSON))>&v=1 in the browser, as the real page will.
    private const string CreatePage = """
        <h1>New rally (fake site)</h1>
        <p id="state">Reading the link...</p>
        <pre id="rally" style="white-space:pre-wrap"></pre>
        <script>
        (async () => {
          const state = document.getElementById('state');
          const args = new URLSearchParams(location.hash.slice(1));
          const data = args.get('rally');
          if (!data) { state.textContent = 'No rally in the address.'; return; }
          try {
            const base64 = data.replace(/-/g, '+').replace(/_/g, '/');
            const bytes = Uint8Array.from(atob(base64), c => c.charCodeAt(0));
            const stream = new Blob([bytes]).stream().pipeThrough(new DecompressionStream('deflate-raw'));
            const rally = JSON.parse(await new Response(stream).text());
            state.textContent = `Version ${args.get('v')}, ${data.length} characters: ${rally.name}`;
            document.getElementById('rally').textContent = JSON.stringify(rally, null, 2);
          } catch (e) {
            state.textContent = 'The link does not read: ' + e;
          }
        })();
        </script>
        """;
}

internal sealed record Answer(int Status, string? Body, string ContentType)
{
    public Dictionary<string, string> Headers { get; } = [];
}

internal sealed record FakeRally(
    string Id, string Role, string Name, DateTimeOffset StartsAt, bool Ranked, JsonObject? Championship,
    JsonObject? Car, string? Password, DateTimeOffset UpdatedAt, JsonObject Program, bool Draft = false);

/// <summary>Sample rallies, with ids the catalog of the game knows.</summary>
internal static class Samples
{
    public static List<FakeRally> Rallies(DateTimeOffset now, int startIn)
    {
        var start = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero);
        return
        [
            new("r_FAKEHOST1", "host", "Cols alsaciens (test)", start.AddMinutes(startIn), false, null,
                new JsonObject { ["kind"] = "class", ["id"] = "rally4" }, "artimes", now, Alsace("Cols alsaciens (test)")),
            new("r_FAKERANK2", "host", "Suède Ranked (test)", start.AddHours(2), true,
                new JsonObject { ["id"] = "c_test", ["name"] = "Coupe d'hiver (test)", ["round"] = 2 },
                new JsonObject { ["kind"] = "car", ["id"] = "peugeot208rally4" }, "ranked", now, Sweden("Suède Ranked (test)")),
            new("r_FAKEJOIN3", "participant", "Soirée d'un autre hôte (test)", start.AddMinutes(startIn + 30), false, null,
                null, null, now, Sweden("Soirée d'un autre hôte (test)")),
            // published before its stages were chosen: launched by hand, its results sent from Live
            new("r_FAKEFREE4", "host", "Rallye sans programme (test)", start.AddMinutes(startIn + 60), false, null,
                null, null, now, Build("Rallye sans programme (test)", "", 12, "Any", [])),
            // not published yet: practised or saved, never launched
            new("r_FAKEDRAFT5", "host", "Brouillon suédois (test)", start.AddDays(3), false, null,
                new JsonObject { ["kind"] = "car", ["id"] = "peugeot208rally4" }, null, now, Sweden("Brouillon suédois (test)"),
                Draft: true),
        ];
    }

    /// <summary>The key --demo accepts, the one the README demo folder stores: no account's.</summary>
    public const string DemoKey = "acr_demoReadmeScreenshotsOnly";

    /// <summary>
    /// The rallies of the README screenshots: made-up names, a fictional championship;
    /// stages, cars and calendars are the game's own. Three to host (a classic rally
    /// soon, a Ranked round, a draft) and two to take part in.
    /// </summary>
    public static List<FakeRally> Demo(DateTimeOffset now)
    {
        // the first one starts on a quarter hour, 30 to 45 minutes away
        var soon = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute / 15 * 15, 0, TimeSpan.Zero)
            .AddMinutes(45);
        DateTimeOffset Evening(int days, int hour, int minute = 0) =>
            new DateTimeOffset(now.Year, now.Month, now.Day, hour, minute, 0, TimeSpan.Zero).AddDays(days);
        // a rally named after its day falls on that day, tomorrow at the soonest
        DateTimeOffset Next(DayOfWeek day, int hour, int minute = 0) =>
            Evening(((int)day - (int)now.DayOfWeek + 6) % 7 + 1, hour, minute);
        return
        [
            new("r_DEMOHOST01", "host", "Alsace by Night", soon, false, null,
                new JsonObject { ["kind"] = "class", ["id"] = "rally4" }, "nightowls", now, Alsace("Alsace by Night")),
            new("r_DEMORANK02", "host", "Winter Cup · Round 2", Evening(1, 20), true,
                new JsonObject { ["id"] = "c_demo", ["name"] = "Winter Cup", ["round"] = 2 },
                new JsonObject { ["kind"] = "car", ["id"] = "peugeot208rally4" }, "wintercup", now, Sweden("Winter Cup · Round 2")),
            new("r_DEMODRAFT3", "host", "Acropolis Gravel", Evening(6, 19, 30), false, null,
                new JsonObject { ["kind"] = "car", ["id"] = "skodafabiarsrally2" }, null, now, Greece("Acropolis Gravel"),
                Draft: true),
            new("r_DEMOJOIN04", "participant", "Monte-Carlo Thursday", Next(DayOfWeek.Thursday, 19, 30), false, null,
                new JsonObject { ["kind"] = "class", ["id"] = "rally2" }, "sisteron", now, MonteCarlo("Monte-Carlo Thursday")),
            new("r_DEMOJOIN05", "participant", "Historic Sunday", Next(DayOfWeek.Sunday, 18), false, null,
                new JsonObject { ["kind"] = "car", ["id"] = "lanciadeltaintegraleevo" }, "integrale", now, Sweden("Historic Sunday")),
        ];
    }

    private static JsonObject Greece(string name) => Build(name, "GreeceWeekendShort", 12, "SameCar",
    [
        [Stage("greeces4loutrakifullforward", "08:00", "ServiceParkDefault"),
         Stage("greeces3elatiafullreverse", "15:00", weather: "WT_LIGHT_CLOUDS"),
         Stage("greeces4loutrakicut2reverse", "18:00", "ServiceParkDefault")],
    ]);

    private static JsonObject MonteCarlo(string name) => Build(name, "MontecarloWeekendShort", 16, "SameClass",
    [
        [Stage("montecarlos1bollenecut1forward", "08:00", "ServiceParkDefault", "WT_HEAVY_CLOUDS"),
         Stage("montecarlos2sisteroncut1reverse", "15:00", weather: "WT_LIGHT_RAIN"),
         Stage("montecarlos1bollenefullforward", "18:00", "ServiceParkDefault", "WT_LIGHT_RAIN")],
    ]);

    private static JsonObject Alsace(string name) => Build(name, "AlsaceWeekendMedium", 16, "SameClass",
    [
        [Stage("alsaces2munstershort2forward", "07:00", "ServiceParkDefault"), Stage("alsaces4saverneshort1forward", "15:00"),
         Stage("alsaces2munsterfullreverse", "17:00"), Stage("alsaces4savernefullforward", "19:00", "ServiceParkDefault"),
         Stage("alsaces2munstershort1forward", "22:00")],
        [Stage("alsaces4savernefullreverse", "08:00", "ServiceParkDefault"), Stage("alsaces4saverneshort1reverse", "10:00"),
         Stage("alsaces2munsterfullforward", "15:00", "ServiceParkDefault")],
    ]);

    private static JsonObject Sweden(string name) => Build(name, "SwedenWeekendShort", 12, "SameCar",
    [
        [Stage("swedens1vargasencut1reverse", "08:00", "ServiceParkDefault", "WT_LIGHT_SNOW"),
         Stage("swedens3fredriksbergcut1forward", "13:00", weather: "WT_LIGHT_CLOUDS"),
         Stage("swedens1vargasenfullforward", "16:00", "ServiceParkDefault", "WT_HEAVY_CLOUDS")],
    ]);

    private static JsonObject Build(string name, string calendar, int maxPlayers, string cars, JsonObject[][] days) => new()
    {
        ["format"] = "acr-rally",
        ["version"] = 1,
        ["name"] = name,
        ["game"] = "0.7.0",
        ["calendar"] = calendar,
        ["rules"] = new JsonObject
        {
            ["hardcore"] = false,
            ["damage"] = true,
            ["graphicalDamage"] = true,
            ["collisions"] = "Realistic",
            ["wear"] = "Realistic",
            ["mechanicalFailures"] = "Light",
            ["respawn"] = "Realistic",
            ["penalty"] = "Realistic",
        },
        ["online"] = new JsonObject { ["maxPlayers"] = maxPlayers, ["cars"] = cars },
        ["days"] = new JsonArray([.. days.Select(stages => (JsonNode)new JsonObject { ["stages"] = new JsonArray([.. stages]) })]),
    };

    private static JsonObject Stage(string id, string start, string? servicePark = null, string weather = "WT_CLEAR")
    {
        var stage = new JsonObject { ["stage"] = id };
        if (servicePark is not null) stage["servicePark"] = servicePark;
        stage["start"] = start;
        stage["weather"] = new JsonObject
        {
            ["preset"] = weather,
            ["randomPreset"] = false,
            ["dynamic"] = false,
            ["forecast"] = weather,
            ["randomForecast"] = false,
            ["forecastProbability"] = "Low",
            ["persistency"] = "Standard",
            ["timeSpeed"] = "WT_SPEEDFIX",
            ["grip"] = "Optimal",
            ["wetness"] = weather.Contains("RAIN", StringComparison.Ordinal) ? 0.4 : 0,
            ["snow"] = weather.Contains("SNOW", StringComparison.Ordinal) ? 0.3 : 0,
        };
        return stage;
    }
}
