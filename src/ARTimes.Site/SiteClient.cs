using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ACRLiveTiming.Submission;

namespace ARTimes.Site;

/// <summary>
/// The requests ARTimes makes to the site (contract artimes-site/1, §1 to §5). One
/// request per call, no automatic retry (the run reporter retries), never a
/// redirection followed, normal TLS validation. The account key goes in the
/// Authorization header only: never in an address, a message or a log.
/// Thread-safe; one instance for the application.
/// </summary>
public sealed class SiteClient : IDisposable
{
    /// <summary>How long a request may take, answer included.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>The version of the live page's state (X-Live-Page-Version, contract §5 bis):
    /// the format of Live Timing's /state, which the site's copy of the page reads.
    /// Goes up with each change of that format the page of a previous version cannot show.</summary>
    public const int LivePageVersion = 1;

    /// <summary>The largest live state the site takes, before compression (§5 bis).</summary>
    public const int MaxLiveState = 512 * 1024;

    // A list of 50 rallies is some 150 KB; the site refuses bodies over 2 MB.
    private const int MaxAnswer = 4 * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly string _userAgent;
    private readonly TimeSpan _timeout;
    private volatile KeyInUse? _key;
    private long _keyGeneration;

    // The key and its generation, read together: a refusal is the key's that was sent.
    private sealed record KeyInUse(string Value, long Generation);
    private volatile string _language = "en";
    private volatile string? _ralliesLogged;   // the list the journal last told
    private volatile bool _liveFailing;        // the journal told a failure of the live state

    /// <param name="site">The site, as <see cref="SiteAddress.TryParse"/> reads it.</param>
    /// <param name="appVersion">ARTimes' version: User-Agent ARTimes/&lt;version&gt;.</param>
    /// <param name="language">The application's language, "fr" or "en": the site's messages follow it.</param>
    /// <param name="handler">For tests: answers in place of the network. Its own
    /// redirection setting is not changed; a 3xx it returns is refused here.</param>
    /// <param name="timeout">For tests: <see cref="Timeout"/> otherwise.</param>
    public SiteClient(Uri site, string appVersion, string language, HttpMessageHandler? handler = null,
                      TimeSpan? timeout = null)
    {
        Site = site;
        _timeout = timeout ?? Timeout;
        AppVersion = appVersion;
        Language = language;
        _userAgent = "ARTimes/" + appVersion;
        _http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        })
        {
            // the deadline is each request's own, body included (SendAsync)
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        };
    }

    public Uri Site { get; }

    public string AppVersion { get; }

    /// <summary>"fr" or "en" (anything else reads as English).</summary>
    public string Language
    {
        get => _language;
        set => _language = value.StartsWith("fr", StringComparison.OrdinalIgnoreCase) ? "fr" : "en";
    }

    /// <summary>True once a key is in use.</summary>
    public bool HasKey => _key is not null;

    /// <summary>Goes up with each <see cref="UseKey"/>: a 401 carries the generation of the
    /// key it refused (<see cref="SiteError.KeyGeneration"/>), so that a late refusal of a
    /// key replaced since does not erase the new one.</summary>
    public long KeyGeneration => Interlocked.Read(ref _keyGeneration);

    /// <summary>The account key the requests carry from now on; null to forget it.</summary>
    /// <exception cref="ArgumentException">Not shaped as a key (the message does not repeat it).</exception>
    public void UseKey(string? key)
    {
        if (key is not null && !ApiKey.IsValid(key))
            throw new ArgumentException("Not an account key of the site.", nameof(key));
        long generation = Interlocked.Increment(ref _keyGeneration);
        _key = key is null ? null : new KeyInUse(key, generation);
    }

    // ── Routes ────────────────────────────────────────────────────────────────

    /// <summary>The account of the key in use (§2): called at startup.</summary>
    public Task<SiteResult<Account>> PingAsync(CancellationToken cancel = default) => PingAsync(_key, cancel);

    /// <summary>The account of <paramref name="key"/>, before keeping it (a pasted or imported key).</summary>
    public Task<SiteResult<Account>> PingAsync(string? key, CancellationToken cancel = default)
        => PingAsync(key is null ? null : new KeyInUse(key, -1), cancel);

    private async Task<SiteResult<Account>> PingAsync(KeyInUse? key, CancellationToken cancel)
    {
        var (_, text, error) = await SendAsync(HttpMethod.Get, "/api/import/ping", null, key, null, cancel);
        if (error is not null) return SiteResult<Account>.Failure(error);
        try
        {
            using var doc = JsonDocument.Parse(text!);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("user", out var user) && user.ValueKind == JsonValueKind.Object
                && Json.Text(user, "username") is string username)
            {
                return SiteResult<Account>.Success(new Account(TextSanitizer.Clean(username, 100),
                    TextSanitizer.Clean(Json.Text(user, "displayName"), 100)));
            }
        }
        catch (JsonException) { }
        return SiteResult<Account>.Failure(new SiteError(SiteErrorKind.BadResponse, 200, null, "Unexpected answer: no account."));
    }

    /// <summary>The rallies the account hosts or joins (§3), with its drafts: asked for,
    /// so a version that cannot tell them is never offered to launch one.</summary>
    public async Task<SiteResult<RallyList>> GetRalliesAsync(CancellationToken cancel = default)
    {
        var (_, text, error) = await SendAsync(HttpMethod.Get, "/api/import/rallies?drafts=1", null, _key, null, cancel);
        var result = error is not null ? SiteResult<RallyList>.Failure(error) : RallyList.Parse(text!, Site);
        if (result.Value is { } list)
        {
            // told when it changes: Home asks every few minutes
            string told = string.Join("\n", list.Rallies.Select(r =>
                    $"  {r.Role} {r.Id} \"{r.Name}\" at {r.StartsAt:yyyy-MM-dd HH:mm} UTC{(r.Ranked ? ", Ranked" : "")}{(r.Draft ? ", draft" : "")}")
                .Concat(list.Skipped.Select(s => "  skipped: " + s)));
            if (told != _ralliesLogged)
            {
                _ralliesLogged = told;
                AppLog.Info("site", $"Rallies: {list.Rallies.Count}, {list.Skipped.Count} not read by this version"
                                    + (told.Length > 0 ? "\n" + told : ""));
            }
        }
        else if (result.Error is { } bad && error is null)
        {
            AppLog.Warn("site", $"Rallies: answer not read ({bad})");
        }
        return result;
    }

    /// <summary>Where a launched capture is (§4); the answer to a host's <c>started</c>
    /// may give the live page the site serves (§5 bis).</summary>
    public async Task<SiteResult<StateReceipt>> PostStateAsync(string rallyId, string runId, RunStateReport report,
                                                               CancellationToken cancel = default)
    {
        string path = $"/api/import/rallies/{Segment(rallyId)}/runs/{Segment(runId)}/state";
        var (_, text, error) = await SendAsync(HttpMethod.Post, path, report.ToJson(), _key, null, cancel);
        return error is not null
            ? SiteResult<StateReceipt>.Failure(error)
            : SiteResult<StateReceipt>.Success(new StateReceipt(LivePage(text!)));
    }

    /// <summary>
    /// The state of the live page (§5 bis): Live Timing's /state as it is, which the
    /// site keeps without reading it and serves to its copy of the page. Compressed,
    /// with <see cref="LivePageVersion"/>.
    /// </summary>
    public async Task<SiteResult<bool>> PutLiveAsync(string rallyId, string runId, byte[] state,
                                                     CancellationToken cancel = default)
    {
        if (state.Length > MaxLiveState)
            return SiteResult<bool>.Failure(new SiteError(SiteErrorKind.TooLarge, null, "too_large", "The live state is over 512 KB."));
        string path = $"/api/import/rallies/{Segment(rallyId)}/runs/{Segment(runId)}/live";
        var (_, _, error) = await SendAsync(HttpMethod.Put, path, Gzip(state), _key, null, cancel, live: true);
        return error is not null ? SiteResult<bool>.Failure(error) : SiteResult<bool>.Success(true);
    }

    /// <summary>The live page of a <c>started</c>'s answer: on the site or a subdomain of it, or none.</summary>
    private Uri? LivePage(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && Uri.TryCreate(Json.Text(doc.RootElement, "livePage"), UriKind.Absolute, out var page)
                && SiteAddress.IsOnSiteOrBelow(Site, page))
            {
                return page;
            }
        }
        catch (JsonException) { }
        return null;
    }

    private static byte[] Gzip(byte[] data)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true)) gzip.Write(data);
        return buffer.ToArray();
    }

    /// <summary>
    /// The results of a rally (§5), the body built by <see cref="ResultsEnvelope"/>.
    /// <paramref name="idempotencyKey"/> is drawn once per send and given again,
    /// unchanged, to each retry of the same send.
    /// </summary>
    public async Task<SiteResult<ResultsReceipt>> PostResultsAsync(byte[] body, string idempotencyKey,
                                                                   CancellationToken cancel = default)
    {
        var (status, text, error) = await SendAsync(HttpMethod.Post, "/api/import/rally-results", body, _key,
                                                    idempotencyKey, cancel);
        if (error is not null) return SiteResult<ResultsReceipt>.Failure(error);
        try
        {
            using var doc = JsonDocument.Parse(text!);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                return SiteResult<ResultsReceipt>.Success(new ResultsReceipt(
                    status == 201,
                    Json.Text(root, "code") ?? "stored",
                    TextSanitizer.Clean(Json.Text(root, "message"), 300),
                    root.TryGetProperty("stale", out var stale) && stale.ValueKind == JsonValueKind.True));
            }
        }
        catch (JsonException) { }
        // stored all the same: the status said so
        return SiteResult<ResultsReceipt>.Success(new ResultsReceipt(status == 201, "stored", "", false));
    }

    // ── Transport ─────────────────────────────────────────────────────────────

    /// <summary>One request: the status and text of a 2xx answer, or why there is none.</summary>
    private async Task<(int Status, string? Text, SiteError? Error)> SendAsync(HttpMethod method, string path,
        byte[]? body, KeyInUse? key, string? idempotencyKey, CancellationToken cancel, bool live = false)
    {
        if (key is null)
        {
            return (0, null, new SiteError(SiteErrorKind.KeyRefused, null, "key_required", "No account key.")
            { KeyGeneration = KeyGeneration });
        }

        using var request = new HttpRequestMessage(method, SiteAddress.On(Site, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.Value);
        request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.AcceptLanguage.Add(new StringWithQualityHeaderValue(Language));
        if (idempotencyKey is not null) request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        if (body is not null)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
            if (live)
            {
                request.Content.Headers.ContentEncoding.Add("gzip");
                request.Headers.TryAddWithoutValidation("X-Live-Page-Version",
                    LivePageVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        // one deadline for the whole exchange: headers and body (HttpClient's own
        // timeout stops at the headers once they are read apart)
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(_timeout);
        var late = new SiteError(SiteErrorKind.Network, null, null, "The site did not answer in time.");
        var clock = Stopwatch.StartNew();
        string exchange = $"{method} {path}{(body is null ? "" : $" ({body.Length} B{(idempotencyKey is null ? "" : $", idempotency {idempotencyKey}")})")}";

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            // the exception's text names the host at most, never a header
            Told(exchange, live, $"no answer after {clock.ElapsedMilliseconds} ms: "
                + (ex is OperationCanceledException ? $"over the {_timeout.TotalSeconds:0} s deadline" : Cause(ex)));
            return (0, null, ex is OperationCanceledException ? late
                : new SiteError(SiteErrorKind.Network, null, null, "The site cannot be reached."));
        }

        using (response)
        {
            int status = (int)response.StatusCode;
            string? text = await ReadAsync(response, deadline.Token);
            if (text is null)
            {
                cancel.ThrowIfCancellationRequested();
                Told(exchange, live, $"{status}, answer cut by the {_timeout.TotalSeconds:0} s deadline");
                return (0, null, late);
            }
            if (status is >= 200 and < 300)
            {
                // the live state goes every second: said only when it works again
                if (live && _liveFailing)
                {
                    _liveFailing = false;
                    AppLog.Info("site", $"{exchange} → {status}: the live state goes again");
                }
                else if (!live && method != HttpMethod.Get)
                {
                    AppLog.Info("site", $"{exchange} → {status} ({clock.ElapsedMilliseconds} ms)");
                }
                return (status, text, null);
            }
            var error = Error(status, text, RetryAfter(response), key.Value);
            Told(exchange, live, $"{status} ({clock.ElapsedMilliseconds} ms) {error.Kind}: {error}"
                + (error.RetryAfter is TimeSpan after ? $", retry after {after.TotalSeconds:0} s" : ""));
            return (status, null, error.Kind == SiteErrorKind.KeyRefused ? error with { KeyGeneration = key.Generation } : error);
        }
    }

    /// <summary>What a status other than 2xx means (contract §1).</summary>
    internal static SiteError Error(int status, string text, TimeSpan? retryAfter, string? key)
    {
        string? code = null, message = null;
        bool fromSite = false;
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                code = Json.Text(doc.RootElement, "code");
                message = Json.Text(doc.RootElement, "error") ?? Json.Text(doc.RootElement, "message");
                fromSite = code is not null || message is not null;
            }
        }
        catch (JsonException) { }
        // a site that would echo the key back: it stays out of the message and the code
        // all the same (before they are cut, which could leave part of it)
        if (key is not null && code?.Contains(key, StringComparison.Ordinal) == true) code = null;
        if (key is not null && message?.Contains(key, StringComparison.Ordinal) == true)
            message = message.Replace(key, ApiKey.Mask(key), StringComparison.Ordinal);
        code = code is null ? null : TextSanitizer.Clean(code, 40);
        message = TextSanitizer.Clean(message, 300);

        var kind = status switch
        {
            >= 300 and < 400 => SiteErrorKind.Server,
            400 => SiteErrorKind.BadRequest,
            401 => SiteErrorKind.KeyRefused,
            403 => SiteErrorKind.Forbidden,
            404 => SiteErrorKind.NotFound,
            408 => SiteErrorKind.Server,
            409 => SiteErrorKind.Closed,
            413 => SiteErrorKind.TooLarge,
            422 => SiteErrorKind.Invalid,
            426 => SiteErrorKind.Outdated,
            429 => SiteErrorKind.RateLimited,
            >= 500 => SiteErrorKind.Server,
            _ => SiteErrorKind.Unexpected,
        };
        // the site answers every error in JSON (contract §1). A refusal without it comes from
        // something in between (Cloudflare's 403 page, a proxy, a portal): the site is not
        // reached, and the send waits as for a 5xx rather than being dropped
        if (!fromSite && kind != SiteErrorKind.RateLimited) kind = SiteErrorKind.Server;
        if (message.Length == 0)
        {
            message = kind switch
            {
                SiteErrorKind.KeyRefused => "Key refused.",
                SiteErrorKind.RateLimited => "Too many requests.",
                SiteErrorKind.Server => "The site is unavailable.",
                _ => "Refused.",
            };
        }
        return new SiteError(kind, status, code, message, kind == SiteErrorKind.RateLimited || kind == SiteErrorKind.Server ? retryAfter : null);
    }

    /// <summary>Retry-After, as seconds or a date; within 0 and an hour.</summary>
    private static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var retry = response.Headers.RetryAfter;
        TimeSpan? delay = retry?.Delta ?? (retry?.Date is DateTimeOffset date ? date - DateTimeOffset.UtcNow : null);
        if (delay is not TimeSpan d) return null;
        return d < TimeSpan.Zero ? TimeSpan.Zero : d > TimeSpan.FromHours(1) ? TimeSpan.FromHours(1) : d;
    }

    // The answer's text; "" when it broke off or is too large; null when the deadline passed.
    private static async Task<string?> ReadAsync(HttpResponseMessage response, CancellationToken cancel)
    {
        try
        {
            using var stream = await response.Content.ReadAsStreamAsync(cancel);
            using var buffer = new MemoryStream();
            byte[] chunk = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancel)) > 0)
            {
                if (buffer.Length + read > MaxAnswer) return "";   // too large to be an answer of the contract
                buffer.Write(chunk, 0, read);
            }
            return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return "";
        }
    }

    /// <summary>Logs a failed exchange: always, but the live state's once until it works again.</summary>
    private void Told(string exchange, bool live, string outcome)
    {
        if (live)
        {
            if (_liveFailing) return;
            _liveFailing = true;
        }
        AppLog.Warn("site", $"{exchange} → {outcome}{(live ? " (said once until the live state goes again)" : "")}");
    }

    /// <summary>Why a request got no answer: each exception of the chain, the socket's
    /// error by name (a name lookup, a refused connection, a reset, TLS).</summary>
    internal static string Cause(Exception ex)
    {
        var parts = new List<string>();
        for (Exception? e = ex; e is not null && parts.Count < 4; e = e.InnerException)
        {
            string part = $"{e.GetType().Name}: {e.Message}";
            if (e is SocketException socket) part += $" [{socket.SocketErrorCode}]";
            if (e is HttpRequestException { HttpRequestError: var kind } && kind != HttpRequestError.Unknown) part += $" [{kind}]";
            parts.Add(part);
        }
        return string.Join(" ← ", parts);
    }

    /// <summary>A path segment: ids of the contract are plain already, escaped all the same.</summary>
    private static string Segment(string value) => Uri.EscapeDataString(value);

    public void Dispose() => _http.Dispose();

    public override string ToString() => $"SiteClient {Site}";
}
