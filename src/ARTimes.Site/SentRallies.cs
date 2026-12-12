using System.IO;
using System.Text.Json;
using ACRSaveManager.Services;

namespace ARTimes.Site;

/// <summary>A rally whose results this PC sent to the end, for the account that launched it.</summary>
public sealed record SentRally(string RallyId, RunRole Role, string? Account, DateTimeOffset At);

/// <summary>
/// The rallies sent to the end, in ARTimes' data folder (<c>sent.json</c>): the site lists
/// a rally for hours after its start, raced or not, so Home marks it Sent and asks before
/// launching it again. Read once, then kept in memory; any thread.
/// </summary>
public sealed class SentRallies(string folder, TimeProvider? time = null)
{
    public const string FileName = "sent.json";

    /// <summary>How long a rally is remembered: far longer than the site lists it.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromDays(90);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private List<SentRally>? _rallies;

    public string Path { get; } = System.IO.Path.Combine(folder, FileName);

    /// <summary>When the rally was sent in this role, or null. Another account's send does
    /// not count; an account not known, then or now, does not tell them apart.</summary>
    public DateTimeOffset? SentAt(string rallyId, RunRole role, string? account)
    {
        lock (_gate)
            return Rallies().LastOrDefault(r => r.RallyId == rallyId && r.Role == role
                && (r.Account is null || account is null || r.Account == account))?.At;
    }

    /// <summary>Remembers the rally of <paramref name="record"/> as sent now.</summary>
    /// <exception cref="IOException">Remembered until ARTimes closes only.</exception>
    /// <exception cref="UnauthorizedAccessException"/>
    public void Add(LaunchRecord record)
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            _rallies = [.. Rallies().Where(r => now - r.At < Kept
                           && !(r.RallyId == record.RallyId && r.Role == record.Role && r.Account == record.Account)),
                        new SentRally(record.RallyId, record.Role, record.Account, now)];
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            AtomicFile.Write(Path, JsonSerializer.SerializeToUtf8Bytes(_rallies, Json.Options));
        }
    }

    // Caller holds _gate. A file that does not read only loses the marks.
    private List<SentRally> Rallies()
    {
        if (_rallies is not null) return _rallies;
        try
        {
            _rallies = File.Exists(Path)
                ? JsonSerializer.Deserialize<List<SentRally?>>(File.ReadAllBytes(Path), Json.Options)?.OfType<SentRally>().ToList()
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLog.Warn("rally", $"Rallies sent not read: {Path}", ex);
        }
        return _rallies ??= [];
    }
}
