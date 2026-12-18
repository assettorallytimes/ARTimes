using System.IO.Compression;
using System.Net;
using System.Text;
using ACRLiveTiming;
using ACRLiveTiming.Submission;
using ACRSaveManager.Services;
using ARTimes.Site;

namespace ARTimes.Tests.Site;

/// <summary>
/// Base of the site client's tests: what the libraries need before anything reads
/// them (the embedded catalog, the application's identity), set once.
/// </summary>
public abstract class SiteTest
{
    public const string AppVersion = "1.2.3";
    public const string Key = "acr_TestKey0123456789abcdefXYZ";
    public static readonly Uri Origin = new("https://site.test");

    static SiteTest()
    {
        ACRSaveManager.Services.CatalogSource.Open = OpenCatalog;
        ACRLiveTiming.Content.CatalogSource.Open = OpenCatalog;
        AppInfo.Use(new AppIdentity
        {
            Name = "ARTimes",
            Product = "ARTimes",
            Version = AppVersion,
            DataFolder = Path.Combine(Path.GetTempPath(), "artimes-tests"),
        });
    }

    protected static GameCatalog Catalog => GameCatalog.Default;

    private static Stream OpenCatalog()
        => typeof(SiteTest).Assembly.GetManifestResourceStream("catalog.json")
           ?? throw new InvalidOperationException("The embedded catalog is missing.");

    protected static SiteClient Client(FakeHandler handler, string? key = Key)
    {
        var client = new SiteClient(Origin, AppVersion, "fr", handler);
        client.UseKey(key);
        return client;
    }
}

/// <summary>One request the fake site received.</summary>
public sealed record SeenRequest(HttpMethod Method, Uri Uri, Dictionary<string, string> Headers, string Body)
{
    public string Path => Uri.AbsolutePath;

    public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;
}

/// <summary>The site, in place of the network: answers by a function, keeps every request.</summary>
public sealed class FakeHandler(Func<SeenRequest, HttpResponseMessage>? answer = null) : HttpMessageHandler
{
    private readonly Lock _gate = new();
    private readonly List<SeenRequest> _seen = [];

    public Func<SeenRequest, HttpResponseMessage> Answer { get; set; } = answer ?? Default;

    public IReadOnlyList<SeenRequest> Seen
    {
        get { lock (_gate) return [.. _seen]; }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, values) in request.Headers) headers[name] = string.Join(", ", values);
        string body = "";
        if (request.Content is not null)
        {
            foreach (var (name, values) in request.Content.Headers) headers[name] = string.Join(", ", values);
            byte[] bytes = await request.Content.ReadAsByteArrayAsync(cancellationToken);
            if (request.Content.Headers.ContentEncoding.Contains("gzip"))
            {
                using var unzipped = new MemoryStream();
                using (var gzip = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress)) gzip.CopyTo(unzipped);
                bytes = unzipped.ToArray();
            }
            body = Encoding.UTF8.GetString(bytes);
        }
        var seen = new SeenRequest(request.Method, request.RequestUri!, headers, body);
        lock (_gate) _seen.Add(seen);
        return Answer(seen);
    }

    public static HttpResponseMessage Default(SeenRequest request)
        => request.Path.EndsWith("/rally-results", StringComparison.Ordinal)
            ? Json(HttpStatusCode.Created, """{"accepted":true,"code":"stored","message":"Stored.","stale":false}""")
            : Json(HttpStatusCode.OK, """{"ok":true}""");

    public static HttpResponseMessage Json(HttpStatusCode status, string json)
        => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Error(int status, string code, string message = "Refused.")
        => Json((HttpStatusCode)status, $$"""{"code":"{{code}}","error":"{{message}}"}""");
}

/// <summary>A clock the test moves.</summary>
public sealed class FakeClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>A lobby the test plays: stage columns, rally groups, their calendars, a phase.</summary>
public sealed class FakeCapture : ICaptureSource
{
    private readonly Lock _gate = new();
    private readonly List<CaptureStage> _stages = [];
    private readonly List<CaptureCalendar> _calendars = [];
    private readonly List<int> _asked = [];

    public string Phase { get; set; } = "Lobby";

    /// <summary>False: the lobby's server is silent (left, or gone down).</summary>
    public bool Connected { get; set; } = true;

    /// <summary>The lobby's server address while heard (null: none known).</summary>
    public string? Server { get; set; }

    /// <summary>Added to every time: a late correction of the results.</summary>
    public long Correction { get; set; }

    /// <summary>The rally groups whose results were read.</summary>
    public IReadOnlyList<int> Asked
    {
        get { lock (_gate) return [.. _asked]; }
    }

    public void Calendar(int group, string presetId, params (string RouteId, int Day)[] stages)
    {
        lock (_gate) _calendars.Add(new CaptureCalendar(group, presetId, [.. stages.Select(s => new CaptureCalendarStage(s.RouteId, s.Day))]));
    }

    public void Stage(string columnId, int group, int? calendarIndex, string phase = "Racing")
    {
        lock (_gate) _stages.Add(new CaptureStage(columnId, group, calendarIndex));
        Phase = phase;
        Connected = true;
    }

    /// <summary>The host resets the board: every stage and calendar goes.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _stages.Clear();
            _calendars.Clear();
        }
    }

    public CaptureView Read()
    {
        lock (_gate) return new CaptureView(Phase, [.. _stages], [.. _calendars], Connected, Connected ? Server : null);
    }

    public ResultsSnapshot Results(int group)
    {
        lock (_gate)
        {
            _asked.Add(group);
            var stages = _stages.Where(s => s.Group == group).ToList();
            return new ResultsSnapshot
            {
                RunId = "library-run",
                Group = group,
                Stages = [.. stages.Select(s => new SnapshotStage { ColumnId = s.ColumnId, Name = s.ColumnId, CalendarIndex = s.CalendarIndex })],
                Drivers =
                [
                    new SnapshotDriver
                    {
                        UsernameAtRun = "Driver One",
                        SteamId64 = "76561190000000001",
                        Cells = [.. stages.Select((_, i) => new SnapshotCell
                        {
                            Status = CellStatus.Finished, TimeMs = 300_000 + i * 1000 + Correction, PenaltyMs = 0,
                        })],
                    },
                ],
            };
        }
    }
}

/// <summary>The PC as the installer sees it.</summary>
public sealed class FakeGame : IGameEnvironment
{
    public bool Running { get; set; }

    public string? AntiCheat { get; set; }

    public bool IsRunning() => Running;

    public string? AntiCheatFolder() => AntiCheat;
}

/// <summary>A folder of its own, removed after the test.</summary>
public sealed class TempFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "artimes-tests-" + Guid.NewGuid().ToString("N"));

    public TempFolder() => Directory.CreateDirectory(Path);

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); }
        catch (IOException) { }
    }
}
