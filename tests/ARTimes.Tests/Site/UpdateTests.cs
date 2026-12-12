using System.Net;
using System.Security.Cryptography;
using System.Text;
using ARTimes.Site;

namespace ARTimes.Tests.Site;

public sealed class UpdateTests : SiteTest, IDisposable
{
    private const string Releases = "https://github.com/assettorallytimes/ARTimes/releases/download/v0.2.0/";
    private static readonly byte[] Exe = Encoding.ASCII.GetBytes("MZ the new ARTimes, for the tests");
    private static readonly string ExeHash = Convert.ToHexStringLower(SHA256.HashData(Exe));
    private static readonly ReleaseInfo Release = new("0.2.0", Exe.Length);

    private readonly string _folder = Directory.CreateTempSubdirectory("artimes-update-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static HttpResponseMessage Text(string text, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(text, Encoding.UTF8) };

    private static HttpResponseMessage Redirect(string to)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(to);
        return response;
    }

    private static string Latest(string tag = "v0.2.0", long size = 33, bool draft = false, bool prerelease = false,
                                 string asset = UpdateClient.ExeName)
        => $$"""
           {"tag_name":"{{tag}}","draft":{{(draft ? "true" : "false")}},"prerelease":{{(prerelease ? "true" : "false")}},
            "assets":[{"name":"news.json","size":10},{"name":"{{asset}}","size":{{size}}}]}
           """;

    /// <summary>GitHub: the release's files, the exe behind a redirect to its download host.</summary>
    private static FakeHandler GitHub(byte[]? exe = null, string? hash = null, string downloadHost = "release-assets.githubusercontent.com")
        => new(request => request.Uri.ToString() switch
        {
            Releases + UpdateClient.ExeName + ".sha256" => Text($"{hash ?? ExeHash}  {UpdateClient.ExeName}"),
            Releases + UpdateClient.ExeName => Redirect($"https://{downloadHost}/artimes/exe?token=1"),
            var uri when uri.StartsWith($"https://{downloadHost}/") => new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new ByteArrayContent(exe ?? Exe) },
            _ => Text("not found", HttpStatusCode.NotFound),
        });

    [Theory]
    [InlineData("0.2.0", "0.1.0", true)]
    [InlineData("0.10.0", "0.9.3", true)]
    [InlineData("1.0.0", "0.99.99", true)]
    [InlineData("0.1.0", "0.1.0", false)]
    [InlineData("0.1.0", "0.2.0", false)]
    [InlineData("0.2.0", "0.1.0-dev", false)]
    [InlineData("0.2.0-rc1", "0.1.0", false)]
    [InlineData("0.2.0\n", "0.1.0", false)]
    [InlineData("0.\u0662.0", "0.1.0", false)]   // a digit, but not one Version reads
    public void Only_a_later_release_is_newer(string candidate, string current, bool newer)
        => Assert.Equal(newer, UpdateClient.IsNewer(candidate, current));

    [Fact]
    public async Task The_latest_release_gives_its_version_and_the_size_of_its_exe()
    {
        var handler = new FakeHandler(_ => Text(Latest()));
        using var client = new UpdateClient(AppVersion, handler);

        var release = await client.LatestAsync();

        Assert.Equal(new ReleaseInfo("0.2.0", 33), release);
        var request = Assert.Single(handler.Seen);
        Assert.Equal("https://api.github.com/repos/assettorallytimes/ARTimes/releases/latest", request.Uri.ToString());
        Assert.Equal("ARTimes/" + AppVersion, request.Header("User-Agent"));
    }

    [Fact]
    public async Task The_digest_of_the_exe_is_its_checksum_and_spares_the_sha256_file()
    {
        string latest = Latest().Replace("\"size\":33}", $"\"size\":{Exe.Length},\"digest\":\"sha256:{ExeHash.ToUpperInvariant()}\"}}");
        var github = GitHub(hash: new string('0', 64));   // a wrong .sha256: not read
        var handler = new FakeHandler(request => request.Uri.Host == "api.github.com" ? Text(latest) : github.Answer(request));
        using var client = new UpdateClient(AppVersion, handler);
        string target = Path.Combine(_folder, "ARTimes.exe.new");

        var release = await client.LatestAsync();
        await client.DownloadAsync(release!, target);

        Assert.Equal(new ReleaseInfo("0.2.0", Exe.Length, ExeHash), release);
        Assert.Equal(Exe, File.ReadAllBytes(target));
        Assert.DoesNotContain(handler.Seen, r => r.Path.EndsWith(".sha256"));
    }

    [Theory]
    [InlineData("0.2.0", 33, false, false, UpdateClient.ExeName)]     // no "v"
    [InlineData("v0.2", 33, false, false, UpdateClient.ExeName)]
    [InlineData("v0.2.0", 33, true, false, UpdateClient.ExeName)]
    [InlineData("v0.2.0", 33, false, true, UpdateClient.ExeName)]
    [InlineData("v0.2.0", 33, false, false, "ARTimes.zip")]
    [InlineData("v0.2.0", 0, false, false, UpdateClient.ExeName)]
    [InlineData("v0.2.0", UpdateClient.MaxExeSize + 1, false, false, UpdateClient.ExeName)]
    public async Task A_release_that_is_not_one_to_install_is_left_aside(string tag, long size, bool draft, bool prerelease, string asset)
    {
        using var client = new UpdateClient(AppVersion, new FakeHandler(_ => Text(Latest(tag, size, draft, prerelease, asset))));

        Assert.Null(await client.LatestAsync());
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "{}")]
    [InlineData(HttpStatusCode.Forbidden, "{\"message\":\"API rate limit exceeded\"}")]
    [InlineData(HttpStatusCode.OK, "<html>")]
    [InlineData(HttpStatusCode.OK, "[]")]
    public async Task No_answer_of_GitHub_is_no_update(HttpStatusCode status, string body)
    {
        using var client = new UpdateClient(AppVersion, new FakeHandler(_ => Text(body, status)));

        Assert.Null(await client.LatestAsync());
    }

    private const string News = """
        {"schema":"artimes-news/1","versions":[
          {"version":"0.4.0","items":{"en":["Not out yet"],"fr":["Pas encore sortie"]}},
          {"version":"0.3.0","items":{"en":["New C"],"fr":["Nouveau C"]}},
          {"version":"0.2.0","items":{"en":["New A","New B"]}},
          {"version":"0.1.0","items":{"en":["Old"],"fr":["Ancien"]}}]}
        """;

    [Fact]
    public void The_notes_are_those_of_every_version_missed_newest_first()
    {
        var notes = UpdateClient.Notes(News, "0.1.0", "0.3.0", "fr");

        Assert.Equal(["0.3.0", "0.2.0"], notes.Select(n => n.Version));
        Assert.Equal(["Nouveau C"], notes[0].Items);
        Assert.Equal(["New A", "New B"], notes[1].Items);   // no French: in English
    }

    [Fact]
    public void One_version_behind_gives_its_notes_alone()
        => Assert.Equal(["0.3.0"], UpdateClient.Notes(News, "0.2.0", "0.3.0", "en").Select(n => n.Version));

    [Fact]
    public void A_player_far_behind_sees_the_last_five_versions()
    {
        string news = "{\"versions\":[" + string.Join(",", Enumerable.Range(1, 8).Reverse()
            .Select(minor => $"{{\"version\":\"0.{minor}.0\",\"items\":{{\"en\":[\"Notes {minor}\"]}}}}")) + "]}";

        Assert.Equal(["0.8.0", "0.7.0", "0.6.0", "0.5.0", "0.4.0"],
                     UpdateClient.Notes(news, "0.1.0", "0.8.0", "en").Select(n => n.Version));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"versions\":{}}")]
    public void Notes_that_do_not_read_are_none(string news)
        => Assert.Empty(UpdateClient.Notes(news, "0.1.0", "0.3.0", "fr"));

    [Theory]
    [InlineData("ABCDEF0123456789abcdef0123456789ABCDEF0123456789abcdef0123456789  ARTimes-win-x64.exe",
                "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789")]
    [InlineData("abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789", "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789")]
    [InlineData("abcdef  ARTimes-win-x64.exe", null)]
    [InlineData("", null)]
    public void The_checksum_file_gives_its_hash(string file, string? hash)
        => Assert.Equal(hash, UpdateClient.ExpectedHash(file));

    [Fact]
    public async Task The_exe_is_downloaded_through_GitHubs_redirect_and_checked()
    {
        var handler = GitHub();
        using var client = new UpdateClient(AppVersion, handler);
        string target = Path.Combine(_folder, "ARTimes.exe.new");
        var seen = new List<double>();

        await client.DownloadAsync(Release, target, new SyncProgress(seen.Add));

        Assert.Equal(Exe, File.ReadAllBytes(target));
        Assert.Equal(1.0, seen[^1]);
        Assert.Contains(handler.Seen, r => r.Uri.Host == "release-assets.githubusercontent.com");
    }

    [Fact]
    public async Task An_exe_that_is_not_the_releases_is_deleted()
    {
        using var client = new UpdateClient(AppVersion, GitHub(hash: new string('0', 64)));
        string target = Path.Combine(_folder, "ARTimes.exe.new");

        var failure = await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAsync(Release, target));

        Assert.Equal(UpdateFailure.Checksum, failure.Kind);
        Assert.False(File.Exists(target));
    }

    [Fact]
    public async Task An_exe_larger_than_announced_is_cut_short_and_deleted()
    {
        byte[] larger = [.. Exe, .. Exe];
        using var client = new UpdateClient(AppVersion, GitHub(exe: larger));
        string target = Path.Combine(_folder, "ARTimes.exe.new");

        var failure = await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAsync(Release, target));

        Assert.Equal(UpdateFailure.Checksum, failure.Kind);
        Assert.False(File.Exists(target));
    }

    [Fact]
    public async Task A_disk_that_fills_is_told_apart_from_a_broken_download()
    {
        using var client = new UpdateClient(AppVersion, GitHub()) { OpenTarget = path => new FullDisk(path) };
        string target = Path.Combine(_folder, "ARTimes.exe.new");

        var failure = await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAsync(Release, target));

        Assert.Equal(UpdateFailure.Disk, failure.Kind);
        Assert.False(File.Exists(target));
    }

    /// <summary>A new file no write reaches: the disk is full.</summary>
    private sealed class FullDisk(string path) : FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 0)
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            => ValueTask.FromException(new IOException("There is not enough space on the disk."));
    }

    [Fact]
    public async Task A_shorter_exe_is_a_broken_download()
    {
        using var client = new UpdateClient(AppVersion, GitHub(exe: Exe[..10]));
        string target = Path.Combine(_folder, "ARTimes.exe.new");

        var failure = await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAsync(Release, target));

        Assert.Equal(UpdateFailure.Download, failure.Kind);
        Assert.False(File.Exists(target));
    }

    /// <summary>An answer said compressed whose body does not unpack.</summary>
    private static HttpResponseMessage Broken()
        => new(HttpStatusCode.OK)
        {
            Content = new StreamContent(new System.IO.Compression.GZipStream(
                new MemoryStream(Encoding.ASCII.GetBytes("not gzip at all")), System.IO.Compression.CompressionMode.Decompress)),
        };

    [Fact]
    public async Task An_exe_that_does_not_unpack_is_a_broken_download()
    {
        using var client = new UpdateClient(AppVersion, new FakeHandler(_ => Broken()));
        string target = Path.Combine(_folder, "ARTimes.exe.new");

        var failure = await Assert.ThrowsAsync<UpdateException>(
            () => client.DownloadAsync(Release with { Sha256 = ExeHash }, target));

        Assert.Equal(UpdateFailure.Download, failure.Kind);
        Assert.False(File.Exists(target));
    }

    [Fact]
    public async Task An_answer_that_does_not_unpack_gives_no_release()
    {
        using var client = new UpdateClient(AppVersion, new FakeHandler(_ => Broken()));
        Assert.Null(await client.LatestAsync());
    }

    [Fact]
    public async Task A_redirect_off_GitHub_is_not_followed()
    {
        var handler = GitHub(downloadHost: "downloads.example.com");
        using var client = new UpdateClient(AppVersion, handler);
        string target = Path.Combine(_folder, "ARTimes.exe.new");

        var failure = await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAsync(Release, target));

        Assert.Equal(UpdateFailure.Download, failure.Kind);
        Assert.DoesNotContain(handler.Seen, r => r.Uri.Host == "downloads.example.com");
        Assert.False(File.Exists(target));
    }

    [Fact]
    public async Task A_file_already_there_is_not_overwritten()
    {
        using var client = new UpdateClient(AppVersion, GitHub());
        string target = Path.Combine(_folder, "ARTimes.exe.new");
        File.WriteAllText(target, "someone else's");

        var failure = await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAsync(Release, target));

        Assert.Equal(UpdateFailure.Folder, failure.Kind);
        Assert.Equal("someone else's", File.ReadAllText(target));
    }

    [Fact]
    public void The_new_exe_takes_the_old_ones_place_which_the_next_start_removes()
    {
        string exe = Path.Combine(_folder, "ARTimes.exe");
        File.WriteAllText(exe, "old");
        File.WriteAllText(UpdateInstaller.NewFile(exe), "new");

        UpdateInstaller.Replace(exe, UpdateInstaller.NewFile(exe));

        Assert.Equal("new", File.ReadAllText(exe));
        Assert.Equal("old", File.ReadAllText(UpdateInstaller.PreviousFile(exe)));
        Assert.False(File.Exists(UpdateInstaller.NewFile(exe)));

        UpdateInstaller.CleanUp(exe);

        Assert.Equal(["ARTimes.exe"], Directory.GetFiles(_folder).Select(Path.GetFileName));
    }

    [Fact]
    public void A_failed_swap_leaves_the_old_exe_in_place()
    {
        string exe = Path.Combine(_folder, "ARTimes.exe");
        File.WriteAllText(exe, "old");

        var failure = Assert.Throws<UpdateException>(() => UpdateInstaller.Replace(exe, Path.Combine(_folder, "missing.new")));

        Assert.Equal(UpdateFailure.Replace, failure.Kind);
        Assert.Equal("old", File.ReadAllText(exe));
        Assert.False(File.Exists(UpdateInstaller.PreviousFile(exe)));
    }

    /// <summary>A progress reported on the reporting thread (Progress&lt;T&gt; posts it later).</summary>
    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
