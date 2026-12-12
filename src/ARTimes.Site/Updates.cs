using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ACRLiveTiming.Submission;

namespace ARTimes.Site;

/// <summary>A release of ARTimes on GitHub, newer than the one running.</summary>
/// <param name="Version">"x.y.z", from the release's tag.</param>
/// <param name="Size">The size of its exe, as GitHub gives it.</param>
/// <param name="Sha256">The SHA-256 of its exe, lowercase hex, from the release's
/// <c>digest</c>; null when GitHub gives none (its <c>.sha256</c> file is read instead).</param>
public sealed record ReleaseInfo(string Version, long Size, string? Sha256 = null);

/// <summary>The sentences of one version in <c>news.json</c>.</summary>
public sealed record VersionNotes(string Version, IReadOnlyList<string> Items);

/// <summary>What stopped an update; the player is told in their language.</summary>
public enum UpdateFailure
{
    /// <summary>ARTimes's folder cannot be written: the update is done by hand.</summary>
    Folder,
    /// <summary>The download did not come whole (network, timeout, GitHub).</summary>
    Download,
    /// <summary>The download could not be written to the end: most often a full disk.</summary>
    Disk,
    /// <summary>What came is not the release's exe (size or SHA-256).</summary>
    Checksum,
    /// <summary>The new exe did not answer its self-test.</summary>
    SelfTest,
    /// <summary>The exe could not be swapped; the running one is back in place.</summary>
    Replace,
    /// <summary>The exe could not be swapped nor put back: it stays beside its place, as
    /// <c>.previous</c>, and the player has to rename it.</summary>
    Lost,
    /// <summary>Anything else: the journal has the error.</summary>
    Unexpected,
}

/// <summary>Why an update did not install: <see cref="Kind"/> for the player, the
/// message for the journal.</summary>
public sealed class UpdateException(UpdateFailure kind, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public UpdateFailure Kind { get; } = kind;
}

/// <summary>
/// Updates from the releases of the public repository: the latest release, its
/// notes (<c>news.json</c>) and its exe. Every address is built here from the
/// version, never taken from an answer; a redirect is followed only to GitHub's own
/// download hosts, over HTTPS. The exe must have the size and the SHA-256 GitHub gives
/// for it (the asset's <c>digest</c>, else the release's <c>.sha256</c>): they guard
/// against a broken download, not an attack, since they come from the same place.
/// </summary>
public sealed partial class UpdateClient : IDisposable
{
    public const string Repository = "assettorallytimes/ARTimes";
    public const string ExeName = "ARTimes-win-x64.exe";

    /// <summary>The page of the latest release, for an update done by hand.</summary>
    public static readonly Uri ReleasesPage = new($"https://github.com/{Repository}/releases/latest");

    private static readonly Uri LatestApi = new($"https://api.github.com/repos/{Repository}/releases/latest");

    /// <summary>Where GitHub sends the download of a release asset.</summary>
    private static readonly string[] DownloadHosts =
        ["github.com", "api.github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com"];

    /// <summary>Far above the exe (tens of MB): what is larger is not ours.</summary>
    public const long MaxExeSize = 256L * 1024 * 1024;

    private const int MaxAnswer = 1024 * 1024;
    private const int MaxRedirects = 5;

    private readonly HttpClient _http;

    public UpdateClient(string appVersion, HttpMessageHandler? handler = null)
    {
        _http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
        })
        { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"ARTimes/{appVersion}");
    }

    public void Dispose() => _http.Dispose();

    /// <summary>Opens the file a download is written to: a new one, written through.
    /// Tests put a disk that fills in its place.</summary>
    internal Func<string, Stream> OpenTarget { get; init; }
        = static path => new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 0);

    /// <summary>"x.y.z": a release build. A development build ("1.2.3-dev") is never updated.</summary>
    public static bool IsRelease(string version) => ReleaseVersion().IsMatch(version);

    /// <summary>True when <paramref name="candidate"/> is a later release than <paramref name="current"/>.</summary>
    public static bool IsNewer(string candidate, string current)
    {
        if (!IsRelease(candidate) || !IsRelease(current)) return false;
        return Version.Parse(candidate) > Version.Parse(current);
    }

    /// <summary>The latest release, or null when there is none or it does not read.</summary>
    public async Task<ReleaseInfo?> LatestAsync(CancellationToken cancel = default)
    {
        string? text = await TextAsync(LatestApi, "application/vnd.github+json", TimeSpan.FromSeconds(15), cancel);
        if (text is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (Flag(root, "draft") || Flag(root, "prerelease")) return null;
            string? tag = root.TryGetProperty("tag_name", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            if (tag is null || !tag.StartsWith('v') || !IsRelease(tag[1..]))
            {
                AppLog.Warn("app", $"Update: the latest release has no version tag ({TextSanitizer.Clean(tag, 40)})");
                return null;
            }
            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object
                    || !asset.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String
                    || name.GetString() != ExeName) continue;
                if (asset.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number
                    && size.TryGetInt64(out long bytes) && bytes > 0 && bytes <= MaxExeSize)
                {
                    var digest = DigestSha256().Match(Json.Text(asset, "digest") ?? "");
                    return new ReleaseInfo(tag[1..], bytes, digest.Success ? digest.Groups[1].Value.ToLowerInvariant() : null);
                }
            }
            AppLog.Warn("app", $"Update: release {tag} has no {ExeName} of a sound size");
            return null;
        }
        catch (JsonException)
        {
            AppLog.Warn("app", "Update: GitHub's answer is not JSON");
            return null;
        }
    }

    /// <summary>Versions shown at most: a player far behind sees the latest ones.</summary>
    private const int MaxNotedVersions = 5;

    /// <summary>
    /// The sentences of <c>news.json</c> of every version after <paramref name="current"/>
    /// up to the release's, newest first, in <paramref name="language"/> (English when a
    /// version has none); empty when they do not come.
    /// </summary>
    public async Task<IReadOnlyList<VersionNotes>> NotesAsync(ReleaseInfo release, string current, string language,
                                                              CancellationToken cancel = default)
    {
        string? text = await TextAsync(Asset(release, "news.json"), "application/json", TimeSpan.FromSeconds(15), cancel);
        return text is null ? [] : Notes(text, current, release.Version, language);
    }

    /// <summary>The versions of a <c>news.json</c> after <paramref name="current"/> up to
    /// <paramref name="release"/>, newest first; empty when it does not read.</summary>
    public static IReadOnlyList<VersionNotes> Notes(string newsJson, string current, string release, string language)
    {
        try
        {
            using var doc = JsonDocument.Parse(newsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("versions", out var versions) || versions.ValueKind != JsonValueKind.Array) return [];
            var found = new List<VersionNotes>();
            foreach (var entry in versions.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object || Json.Text(entry, "version") is not { } version) continue;
                if (!IsNewer(version, current) || IsNewer(version, release)) continue;
                if (found.Any(notes => notes.Version == version)) continue;
                var items = Items(entry, language);
                if (items.Count > 0) found.Add(new VersionNotes(version, items));
            }
            return [.. found.OrderByDescending(notes => Version.Parse(notes.Version)).Take(MaxNotedVersions)];
        }
        catch (JsonException) { }
        return [];
    }

    private static IReadOnlyList<string> Items(JsonElement entry, string language)
    {
        if (!entry.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Object) return [];
        if (!items.TryGetProperty(language, out var list) && !items.TryGetProperty("en", out list)) return [];
        if (list.ValueKind != JsonValueKind.Array) return [];
        return [.. list.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => TextSanitizer.Clean(item.GetString(), 400))
            .Where(item => item.Length > 0)
            .Take(10)];
    }

    /// <summary>
    /// Downloads the exe of <paramref name="release"/> into <paramref name="target"/>
    /// (a new file), checked against its size and its SHA-256. On any failure the
    /// file is deleted and an <see cref="UpdateException"/> says why.
    /// </summary>
    /// <exception cref="UpdateException"/>
    public async Task DownloadAsync(ReleaseInfo release, string target, IProgress<double>? progress = null,
                                    CancellationToken cancel = default)
    {
        string? expected = release.Sha256;
        if (expected is null)
        {
            string? hashFile = await TextAsync(Asset(release, ExeName + ".sha256"), "text/plain", TimeSpan.FromSeconds(30), cancel);
            expected = hashFile is null ? null : ExpectedHash(hashFile);
        }
        if (expected is null) throw new UpdateException(UpdateFailure.Download, "the checksum of the new version did not come");

        Stream file;
        try
        {
            file = OpenTarget(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException(UpdateFailure.Folder, $"ARTimes's folder cannot be written ({ex.Message})", ex);
        }

        bool done = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            using var response = await GetAsync(Asset(release, ExeName), "application/octet-stream", timeout.Token)
                ?? throw new UpdateException(UpdateFailure.Download, "the new version could not be downloaded");
            if (response.StatusCode != HttpStatusCode.OK)
                throw new UpdateException(UpdateFailure.Download, $"the download answered {(int)response.StatusCode}");

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (file)
            {
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                byte[] buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await stream.ReadAsync(buffer, timeout.Token)) > 0)
                {
                    total += read;
                    if (total > release.Size) throw new UpdateException(UpdateFailure.Checksum, "the download is larger than the new version");
                    hash.AppendData(buffer, 0, read);
                    try { await file.WriteAsync(buffer.AsMemory(0, read), timeout.Token); }
                    catch (IOException ex)
                    {
                        throw new UpdateException(UpdateFailure.Disk, $"the new version could not be written ({ex.Message})", ex);
                    }
                    progress?.Report((double)total / release.Size);
                }
                if (total != release.Size) throw new UpdateException(UpdateFailure.Download, "the download stopped before its end");
            }
            string got = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (got != expected) throw new UpdateException(UpdateFailure.Checksum, $"the download's SHA-256 {got} is not the release's {expected}");
            done = true;
            AppLog.Info("app", $"Update: {ExeName} {release.Version} downloaded and checked ({release.Size} bytes, SHA-256 {got})");
        }
        catch (OperationCanceledException ex) when (!cancel.IsCancellationRequested)
        {
            throw new UpdateException(UpdateFailure.Download, "the download took too long", ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException)
        {
            // InvalidDataException: a compressed answer that does not unpack
            throw new UpdateException(UpdateFailure.Download, $"the download broke off ({ex.Message})", ex);
        }
        finally
        {
            file.Dispose();
            if (!done) TryDelete(target);
        }
    }

    /// <summary>The SHA-256 of a <c>.sha256</c> file ("&lt;hex&gt;  name"), lowercase; null when it has none.</summary>
    public static string? ExpectedHash(string hashFile)
    {
        var match = HashLine().Match(hashFile);
        return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
    }

    // ── HTTP ──────────────────────────────────────────────────────────────────

    private static Uri Asset(ReleaseInfo release, string file)
        => new($"https://github.com/{Repository}/releases/download/v{release.Version}/{file}");

    private async Task<string?> TextAsync(Uri uri, string accept, TimeSpan limit, CancellationToken cancel)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(limit);
            using var response = await GetAsync(uri, accept, timeout.Token);
            if (response is null) return null;
            if (response.StatusCode != HttpStatusCode.OK)
            {
                AppLog.Warn("app", $"Update: GET {uri.AbsolutePath} → {(int)response.StatusCode}");
                return null;
            }
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var buffer = new MemoryStream();
            byte[] chunk = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk, timeout.Token)) > 0)
            {
                if (buffer.Length + read > MaxAnswer) return null;
                buffer.Write(chunk, 0, read);
            }
            return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            AppLog.Warn("app", $"Update: GET {uri.AbsolutePath} took too long");
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException)
        {
            AppLog.Warn("app", $"Update: GET {uri.AbsolutePath} failed ({ex.GetType().Name}: {ex.Message})");
            return null;
        }
    }

    /// <summary>The answer, after GitHub's redirects to its download hosts; null on a redirect elsewhere.</summary>
    private async Task<HttpResponseMessage?> GetAsync(Uri uri, string accept, CancellationToken cancel)
    {
        for (int hop = 0; ; hop++)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Accept.ParseAdd(accept);
            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            int status = (int)response.StatusCode;
            if (status is < 300 or >= 400) return response;
            var next = response.Headers.Location is { } location && Uri.TryCreate(uri, location, out var to) ? to : null;
            response.Dispose();
            if (hop >= MaxRedirects || next is null || next.Scheme != Uri.UriSchemeHttps
                || !DownloadHosts.Contains(next.Host, StringComparer.OrdinalIgnoreCase))
            {
                AppLog.Warn("app", $"Update: GET {uri.AbsolutePath} redirected to {next?.Host ?? "nowhere"}: refused");
                return null;
            }
            uri = next;
        }
    }

    private static bool Flag(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [GeneratedRegex(@"^[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReleaseVersion();

    [GeneratedRegex(@"^\s*([0-9a-fA-F]{64})\b", RegexOptions.CultureInvariant)]
    private static partial Regex HashLine();

    [GeneratedRegex(@"^sha256:([0-9a-fA-F]{64})$", RegexOptions.CultureInvariant)]
    private static partial Regex DigestSha256();
}

/// <summary>
/// Puts a downloaded exe in place of the running one. Windows lets a running exe be
/// renamed, not overwritten: it goes to <c>.previous</c>, the new one takes its name,
/// and the old one comes back if that fails. The next start removes what is left, once
/// its window shows.
///
/// <para>Accepted risk: between the checks and the restart, another program of the player
/// could change the new exe, which starts as administrator when ARTimes runs so. That
/// program can write in this folder, so it could as well change ARTimes itself before the
/// player's next start as administrator.</para>
/// </summary>
public static class UpdateInstaller
{
    /// <summary>Makes ARTimes write <c>version|x.y.z</c> and exit at once: the new exe
    /// shows it runs, and is the version expected, before it replaces the old one.</summary>
    public const string SelfTestArgument = "--self-test";

    private static readonly TimeSpan SelfTestTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Where the new exe is downloaded: beside the running one, on the same disk.</summary>
    public static string NewFile(string exe) => exe + ".new";

    /// <summary>Where the running exe goes while the new one takes its name.</summary>
    public static string PreviousFile(string exe) => exe + ".previous";

    /// <summary>The self-test's answer.</summary>
    public static string SelfTestAnswer(string version) => $"version|{version}";

    /// <summary>Removes what an update left beside <paramref name="exe"/>; what is still
    /// in use (the previous instance closing) waits for the next start.</summary>
    public static void CleanUp(string exe)
    {
        foreach (string file in new[] { NewFile(exe), PreviousFile(exe) })
        {
            try
            {
                if (!File.Exists(file)) continue;
                File.Delete(file);
                AppLog.Info("app", $"Update: {Path.GetFileName(file)} left by the last update removed");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Runs <paramref name="exe"/> with <see cref="SelfTestArgument"/>.</summary>
    /// <exception cref="UpdateException">It did not answer <paramref name="version"/>.</exception>
    public static async Task SelfTestAsync(string exe, string version, CancellationToken cancel = default)
    {
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(SelfTestArgument);
        // a missing .NET runtime answers on the exit code, not in a box nobody closes
        start.Environment["DOTNET_DISABLE_GUI_ERRORS"] = "1";

        Process? process;
        try
        {
            process = Process.Start(start);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            throw new UpdateException(UpdateFailure.SelfTest, $"the new exe does not start ({ex.Message})", ex);
        }
        if (process is null) throw new UpdateException(UpdateFailure.SelfTest, "the new exe does not start");

        using (process)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(SelfTestTimeout);
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                string answer = (await output).Trim();
                await errors;
                if (process.ExitCode != 0 || answer != SelfTestAnswer(version))
                {
                    throw new UpdateException(UpdateFailure.SelfTest,
                        $"the new exe answered \"{TextSanitizer.Clean(answer, 80)}\" (exit code {process.ExitCode}), not {SelfTestAnswer(version)}");
                }
            }
            catch (OperationCanceledException ex)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (Exception kill) when (kill is InvalidOperationException or Win32Exception) { }
                throw new UpdateException(UpdateFailure.SelfTest, "the new exe did not answer its self-test in time", ex);
            }
        }
        AppLog.Info("app", $"Update: the new exe answered its self-test ({SelfTestAnswer(version)})");
    }

    /// <summary>Puts <paramref name="downloaded"/> in place of <paramref name="exe"/>.</summary>
    /// <exception cref="UpdateException">Nothing changed: <paramref name="exe"/> is the old one
    /// (<see cref="UpdateFailure.Replace"/>); or, when it could not even be put back, it is
    /// <see cref="PreviousFile"/> and nothing is at <paramref name="exe"/> (<see cref="UpdateFailure.Lost"/>).</exception>
    public static void Replace(string exe, string downloaded)
    {
        string previous = PreviousFile(exe);
        try
        {
            if (File.Exists(previous)) File.Delete(previous);
            File.Move(exe, previous);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException(UpdateFailure.Replace, $"the running exe cannot be moved aside ({ex.Message})", ex);
        }
        try
        {
            File.Move(downloaded, exe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Move(previous, exe);
            }
            catch (Exception back) when (back is IOException or UnauthorizedAccessException)
            {
                AppLog.Error("app", $"Update: the old exe could not be put back; it is {previous}", back);
                throw new UpdateException(UpdateFailure.Lost,
                    $"the new exe cannot take the old one's place ({ex.Message}), and the old one stays {previous}", ex);
            }
            throw new UpdateException(UpdateFailure.Replace, $"the new exe cannot take the old one's place ({ex.Message})", ex);
        }
        AppLog.Info("app", $"Update: {Path.GetFileName(exe)} replaced, the old one kept as {Path.GetFileName(previous)} until the next start");
    }
}
