namespace ARTimes.Site;

/// <summary>What a refused or failed request means for ARTimes (contract §1).</summary>
public enum SiteErrorKind
{
    /// <summary>No answer: no network, timeout, connection cut. Retried.</summary>
    Network,
    /// <summary>400: a format the site cannot read, to be fixed in ARTimes.</summary>
    BadRequest,
    /// <summary>401: the key is refused. The caller erases it and asks for a new one.</summary>
    KeyRefused,
    /// <summary>403: not allowed for this rally (not_host, not_participant). The key stays good.</summary>
    Forbidden,
    /// <summary>404: unknown rally.</summary>
    NotFound,
    /// <summary>409: the rally takes nothing more (closed, cancelled).</summary>
    Closed,
    /// <summary>413: too large.</summary>
    TooLarge,
    /// <summary>422: content refused; the message says why.</summary>
    Invalid,
    /// <summary>426: this ARTimes is too old for the site.</summary>
    Outdated,
    /// <summary>429: too many requests; <see cref="SiteError.RetryAfter"/> says when to try again.</summary>
    RateLimited,
    /// <summary>5xx or 408: the site is unwell; or any refusal that is not the site's own (a
    /// redirection, never followed, or a 4xx without its JSON): it was not reached. Retried.</summary>
    Server,
    /// <summary>A 2xx whose body does not read as the contract says.</summary>
    BadResponse,
    /// <summary>Any other status.</summary>
    Unexpected,
}

/// <summary>
/// Why a request failed. <see cref="Message"/> is the site's own text
/// (<c>error</c>), plain and short, for the log and as a fallback: the screens show
/// their own translated text from <see cref="Kind"/> and <see cref="Code"/>. It never
/// holds the account key.
/// </summary>
public sealed record SiteError(SiteErrorKind Kind, int? Status, string? Code, string Message, TimeSpan? RetryAfter = null)
{
    /// <summary>A refused key (401): the <see cref="SiteClient.KeyGeneration"/> of the key the
    /// request carried. A refusal of a key replaced since says nothing of the new one.</summary>
    public long? KeyGeneration { get; init; }

    /// <summary>Worth sending again later: the network, the site's load or its health.</summary>
    public bool Retryable => Kind is SiteErrorKind.Network or SiteErrorKind.RateLimited or SiteErrorKind.Server;

    public override string ToString()
        => Status is int status ? $"HTTP {status}{(Code is null ? "" : " " + Code)}: {Message}" : Message;
}

/// <summary>The answer to one request: its value, or why there is none.</summary>
public sealed record SiteResult<T>(T? Value, SiteError? Error)
{
    public bool Ok => Error is null;

    public static SiteResult<T> Success(T value) => new(value, null);

    public static SiteResult<T> Failure(SiteError error) => new(default, error);
}
