using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ACRSaveManager.Services;

namespace ARTimes.Site;

/// <summary>A send the site has not taken yet, kept on disk so that a restart sends it.</summary>
public sealed class PendingSend
{
    /// <summary>A state (<see cref="State"/>, <see cref="At"/>) or results (<see cref="Body"/>).</summary>
    public RunState? State { get; set; }

    public DateTimeOffset? At { get; set; }

    /// <summary>The results document, as JSON text.</summary>
    public string? Body { get; set; }

    /// <summary>Drawn once per results send, the same for all its retries.</summary>
    public string? IdempotencyKey { get; set; }

    /// <summary>The stages the results hold: what stagesSent becomes once they are taken.</summary>
    public int Stages { get; set; }

    /// <summary>The places in the rally's calendar of the stages the results hold.</summary>
    public List<int> CalendarStages { get; set; } = [];

    public bool IsResults => Body is not null;
}

/// <summary>A stage of a calendar: its day (0 = the first) and its catalog id.</summary>
public sealed record PlannedStage(int Day, string Stage);

/// <summary>
/// What was launched (Launch, or Capture as witness), on disk before the elevated
/// relaunch: the elevated instance reads it back (<c>--launch</c>) and carries on, and
/// after a crash ARTimes resumes with the same runId and sends <c>started</c> again.
/// Holds no key. The rally program is kept as the site sent it.
/// </summary>
public sealed class LaunchRecord
{
    /// <summary>The form of this record: a later ARTimes that changes it reads an older
    /// one by this number.</summary>
    public int Version { get; set; } = 1;

    public string RallyId { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>A Ranked rally: said on the Live page.</summary>
    public bool Ranked { get; set; }

    /// <summary>The rally's championship on the site, if any: for the Live page.</summary>
    public string? Championship { get; set; }

    /// <summary>The rally's page on the site, if it gave one: for the Live page.</summary>
    public string? SiteUrl { get; set; }

    public RunRole Role { get; set; }

    /// <summary>One capture of one race: a UUID, the same through restarts.</summary>
    public string RunId { get; set; } = "";

    /// <summary>The program (acr-rally) launched.</summary>
    public JsonObject? Rally { get; set; }

    /// <summary>The rally's last change on the site when it was launched (or taken again):
    /// another one before the first stage means the weekend is to write again.</summary>
    public DateTimeOffset? UpdatedAt { get; set; }

    /// <summary>How the rally reached the game: a host only, and none for a rally
    /// launched by hand (nothing written).</summary>
    public SaveMode? Save { get; set; }

    public DateTimeOffset LaunchedAt { get; set; }

    public int StagesSent { get; set; }

    /// <summary>The places in the rally's calendar of the stages the site has: later
    /// results that miss one are not sent (the board lost it), as they would replace
    /// the rally's whole results.</summary>
    public List<int> SentStages { get; set; } = [];

    /// <summary>The calendar the host chose to send for this rally though it is not the
    /// launched one (day and catalog id of each stage, in order); null: the launched
    /// one. The site checks it against the program (a Ranked goes to review).</summary>
    public List<PlannedStage>? Adopted { get; set; }

    /// <summary>The last stage of the rally reached its Results: the race is whole, and
    /// a stop after a crash in the calm that follows is <c>finished</c>.</summary>
    public bool LastStageEnded { get; set; }

    /// <summary>The username of the account that launched it: its sends wait while
    /// another account's key is in use. Null when no account was known at the
    /// launch: its sends wait for none.</summary>
    public string? Account { get; set; }

    public RunState State { get; set; } = RunState.Started;

    /// <summary>The live page given with <c>started</c>, a host only.</summary>
    public string? LiveUrl { get; set; }

    /// <summary>When the capture first heard the lobby's server: the host opened the
    /// lobby (sent with <c>started</c>, a host only). A later lobby, opened once this one
    /// was left, takes its place.</summary>
    public DateTimeOffset? LobbyAt { get; set; }

    /// <summary>A hash of that lobby's server address: the same server heard again (after
    /// a restart of ARTimes, or a blank) is the same lobby. The address itself is not kept.</summary>
    public string? LobbyServer { get; set; }

    public List<PendingSend> Pending { get; set; } = [];

    /// <summary>A new launch of a rally of the site, with a new runId.</summary>
    public static LaunchRecord New(SiteRally rally, RunRole role, SaveMode? save, DateTimeOffset now,
                                   string? account = null)
    {
        return new LaunchRecord
        {
            Account = account,
            RallyId = rally.Id,
            Name = rally.Name,
            Ranked = rally.Ranked,
            Championship = rally.Championship?.Name,
            SiteUrl = rally.Url?.AbsoluteUri,
            Role = role,
            RunId = Guid.NewGuid().ToString(),
            Rally = JsonNode.Parse(rally.RallyJson) as JsonObject,
            UpdatedAt = rally.UpdatedAt,
            Save = role == RunRole.Host ? save : null,
            LaunchedAt = now,
        };
    }

    /// <summary>The program, as JSON text.</summary>
    public string RallyJson => Rally?.ToJsonString() ?? "{}";

    /// <summary>Over: finished or stopped, and the site has everything.</summary>
    public bool Done => State != RunState.Started && Pending.Count == 0;

    /// <summary>A classic rally launched by its host without a program
    /// (<see cref="LaunchMode.ByHand"/>): no stage to follow, its results go by hand
    /// from Live, with its id.</summary>
    [JsonIgnore]
    public bool ByHand => Role == RunRole.Host && !Ranked && !RallyProgram.HasStages(Rally);
}

/// <summary>What <see cref="LaunchStore.Read"/> found: a record, nothing, or a file
/// that does not read (changed by hand, damaged, or from another account or PC).</summary>
public readonly record struct StoredLaunch(LaunchRecord? Record, bool Unreadable);

/// <summary>
/// How the launch record is kept on disk. It holds the results waiting to be sent:
/// encrypted, a player cannot read or change them in a text editor, and a file
/// changed by hand no longer reads.
/// </summary>
public interface IRecordProtection
{
    byte[] Protect(byte[] plain);

    /// <summary>The plain bytes, or null when the data was not protected by this
    /// Windows account, or was changed since.</summary>
    byte[]? Unprotect(byte[] data);
}

/// <summary>DPAPI for the Windows user, as the account key.</summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiProtection(string purpose) : IRecordProtection
{
    private readonly byte[] _entropy = Encoding.UTF8.GetBytes(purpose);

    public byte[] Protect(byte[] plain) => ProtectedData.Protect(plain, _entropy, DataProtectionScope.CurrentUser);

    public byte[]? Unprotect(byte[] data)
    {
        try { return ProtectedData.Unprotect(data, _entropy, DataProtectionScope.CurrentUser); }
        catch (CryptographicException) { return null; }
    }
}

/// <summary>The launch record in ARTimes' data folder: <c>launch.dat</c>, protected
/// by <see cref="IRecordProtection"/>.</summary>
public sealed class LaunchStore(string folder, IRecordProtection protection)
{
    public const string FileName = "launch.dat";

    /// <summary>The purpose given to DPAPI: ties the file to ARTimes.</summary>
    public const string Purpose = "ARTimes.launch.v1";

    public string Path { get; } = System.IO.Path.Combine(folder, FileName);

    /// <summary>The record, or null: none, or one that does not read.</summary>
    public LaunchRecord? Load() => Read().Record;

    /// <summary>The record, none, or a file that does not read (the caller says so
    /// and clears it).</summary>
    /// <exception cref="IOException">The file is there but could not be read now.</exception>
    /// <exception cref="UnauthorizedAccessException"/>
    public StoredLaunch Read()
    {
        if (!File.Exists(Path)) return new StoredLaunch(null, false);
        byte[]? plain = protection.Unprotect(File.ReadAllBytes(Path));
        if (plain is null) return new StoredLaunch(null, true);
        try
        {
            var record = JsonSerializer.Deserialize<LaunchRecord>(plain, Json.Options);
            return record is not null && RallyList.IsRallyId(record.RallyId) && Guid.TryParse(record.RunId, out _)
                ? new StoredLaunch(record, false) : new StoredLaunch(null, true);
        }
        catch (JsonException)
        {
            return new StoredLaunch(null, true);
        }
    }

    /// <summary>Writes the record in one rename.</summary>
    public void Save(LaunchRecord record)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        AtomicFile.Write(Path, protection.Protect(JsonSerializer.SerializeToUtf8Bytes(record, Json.Options)));
    }

    /// <summary>Removes the record: the launch is over and nothing waits, or it did not read.</summary>
    public void Clear()
    {
        try { File.Delete(Path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
