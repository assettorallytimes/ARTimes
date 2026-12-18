using System.Net;
using System.Text;
using ARTimes.Site;

namespace ARTimes.Tests.Site;

public sealed class SiteClientTests : SiteTest
{
    private static readonly RunStateReport Started =
        new(RunState.Started, RunRole.Host, new DateTimeOffset(2026, 12, 3, 20, 4, 11, TimeSpan.Zero), 0, AppVersion,
            SaveMode.Written, "https://words.example.com");

    [Fact]
    public async Task Requests_carry_the_contract_headers()
    {
        var handler = new FakeHandler();
        using var client = Client(handler);

        var sent = await client.PostResultsAsync("{}"u8.ToArray(), "idem-1");

        Assert.True(sent.Ok);
        Assert.True(sent.Value!.Created);
        var request = Assert.Single(handler.Seen);
        Assert.Equal("https://site.test/api/import/rally-results", request.Uri.ToString());
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("Bearer " + Key, request.Header("Authorization"));
        Assert.Equal("ARTimes/" + AppVersion, request.Header("User-Agent"));
        Assert.Equal("fr", request.Header("Accept-Language"));
        Assert.Equal("application/json; charset=utf-8", request.Header("Content-Type"));
        Assert.Equal("idem-1", request.Header("Idempotency-Key"));
        Assert.Equal("{}", request.Body);
    }

    [Fact]
    public async Task State_goes_to_the_run_of_the_rally_with_the_host_fields()
    {
        var handler = new FakeHandler();
        using var client = Client(handler);

        var sent = await client.PostStateAsync("r_7K9M4QPX", "5f0c3b1e-1111-4222-8333-944455556666", Started);

        Assert.True(sent.Ok);
        var request = Assert.Single(handler.Seen);
        Assert.Equal("/api/import/rallies/r_7K9M4QPX/runs/5f0c3b1e-1111-4222-8333-944455556666/state", request.Path);
        Assert.Null(request.Header("Idempotency-Key"));
        Assert.Equal("""{"state":"started","role":"host","at":"2026-12-03T20:04:11.000Z","stagesSent":0,"appVersion":"1.2.3","save":"written","liveUrl":"https://words.example.com"}""",
                     request.Body);
    }

    [Fact]
    public async Task The_list_asks_for_the_drafts()
    {
        var handler = new FakeHandler(_ => FakeHandler.Json(HttpStatusCode.OK, Samples.List()));
        using var client = Client(handler);

        var list = await client.GetRalliesAsync();

        Assert.True(list.Ok);
        var request = Assert.Single(handler.Seen);
        Assert.Equal("https://site.test/api/import/rallies?drafts=1", request.Uri.ToString());
    }

    [Theory]
    [InlineData("https://live.site.test/r_1/", true)]
    [InlineData("https://site.test/live/r_1/", true)]
    [InlineData("https://evil.test/r_1/", false)]
    [InlineData("https://live.site.test.evil.test/r_1/", false)]
    [InlineData("http://live.site.test/r_1/", false)]
    [InlineData("https://user@live.site.test/r_1/", false)]
    [InlineData("/live/r_1/", false)]
    public async Task The_live_page_of_started_is_taken_on_the_site_only(string page, bool taken)
    {
        var handler = new FakeHandler(_ => FakeHandler.Json(HttpStatusCode.OK, $$"""{"ok":true,"livePage":"{{page}}"}"""));
        using var client = Client(handler);

        var sent = await client.PostStateAsync("r_1", Guid.NewGuid().ToString(), Started);

        Assert.True(sent.Ok);
        Assert.Equal(taken ? new Uri(page) : null, sent.Value!.LivePage);
    }

    [Fact]
    public async Task The_live_state_goes_compressed_with_its_version()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        using var client = Client(handler);

        var sent = await client.PutLiveAsync("r_1", "5f0c3b1e-1111-4222-8333-944455556666", Encoding.UTF8.GetBytes("""{"rows":[]}"""));

        Assert.True(sent.Ok);
        var request = Assert.Single(handler.Seen);
        Assert.Equal(HttpMethod.Put, request.Method);
        Assert.Equal("/api/import/rallies/r_1/runs/5f0c3b1e-1111-4222-8333-944455556666/live", request.Path);
        Assert.Equal("Bearer " + Key, request.Header("Authorization"));
        Assert.Equal("gzip", request.Header("Content-Encoding"));
        Assert.Equal("1", request.Header("X-Live-Page-Version"));
        Assert.Equal("""{"rows":[]}""", request.Body);
    }

    [Fact]
    public async Task A_live_state_over_512_KB_is_not_sent()
    {
        var handler = new FakeHandler();
        using var client = Client(handler);

        var sent = await client.PutLiveAsync("r_1", Guid.NewGuid().ToString(), new byte[SiteClient.MaxLiveState + 1]);

        Assert.Equal(SiteErrorKind.TooLarge, sent.Error!.Kind);
        Assert.Empty(handler.Seen);
    }

    [Fact]
    public void A_witness_state_has_neither_save_nor_live_page()
    {
        string json = Encoding.UTF8.GetString((Started with { Role = RunRole.Witness, State = RunState.Finished, StagesSent = 3 }).ToJson());

        Assert.Equal("""{"state":"finished","role":"witness","at":"2026-12-03T20:04:11.000Z","stagesSent":3,"appVersion":"1.2.3"}""", json);
    }

    [Fact]
    public async Task Ping_reads_the_account()
    {
        var handler = new FakeHandler(_ => FakeHandler.Json(HttpStatusCode.OK,
            """{"ok":true,"user":{"username":"driver1","displayName":"Test Driver"},"companion":{"x":1}}"""));
        using var client = Client(handler, key: null);

        var ping = await client.PingAsync(Key);

        Assert.True(ping.Ok);
        Assert.Equal(new Account("driver1", "Test Driver"), ping.Value);
        Assert.Equal("Test Driver", ping.Value!.Shown);
        Assert.Equal("Bearer " + Key, Assert.Single(handler.Seen).Header("Authorization"));
        Assert.False(client.HasKey);
    }

    [Theory]
    [InlineData(400, SiteErrorKind.BadRequest, false)]
    [InlineData(401, SiteErrorKind.KeyRefused, false)]
    [InlineData(403, SiteErrorKind.Forbidden, false)]
    [InlineData(404, SiteErrorKind.NotFound, false)]
    [InlineData(409, SiteErrorKind.Closed, false)]
    [InlineData(413, SiteErrorKind.TooLarge, false)]
    [InlineData(422, SiteErrorKind.Invalid, false)]
    [InlineData(426, SiteErrorKind.Outdated, false)]
    [InlineData(429, SiteErrorKind.RateLimited, true)]
    [InlineData(500, SiteErrorKind.Server, true)]
    [InlineData(503, SiteErrorKind.Server, true)]
    [InlineData(418, SiteErrorKind.Unexpected, false)]
    public async Task Statuses_map_to_what_ARTimes_does(int status, SiteErrorKind kind, bool retryable)
    {
        var handler = new FakeHandler(_ => FakeHandler.Error(status, "some_code", "Readable message."));
        using var client = Client(handler);

        var state = await client.PostStateAsync("r_1", Guid.NewGuid().ToString(), Started);

        Assert.False(state.Ok);
        Assert.Equal(kind, state.Error!.Kind);
        Assert.Equal(status, state.Error.Status);
        Assert.Equal("some_code", state.Error.Code);
        Assert.Equal("Readable message.", state.Error.Message);
        Assert.Equal(retryable, state.Error.Retryable);
    }

    [Theory]
    [InlineData(302)]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(409)]
    [InlineData(413)]
    [InlineData(418)]
    [InlineData(422)]
    [InlineData(426)]
    public async Task A_refusal_without_the_sites_json_waits_as_an_outage(int status)
    {
        // Cloudflare's block page, or a proxy's: the site was not reached
        var handler = new FakeHandler(_ => new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent("<!DOCTYPE html><title>Attention Required! | Cloudflare</title>", Encoding.UTF8, "text/html"),
        });
        using var client = Client(handler);

        var state = await client.PostStateAsync("r_1", Guid.NewGuid().ToString(), Started);

        Assert.Equal(SiteErrorKind.Server, state.Error!.Kind);
        Assert.Equal(status, state.Error.Status);
        Assert.True(state.Error.Retryable);
    }

    [Fact]
    public async Task A_redirection_is_never_followed_and_waits_as_an_outage()
    {
        // even one that speaks as the site does: what it points to is not asked
        var handler = new FakeHandler(_ =>
        {
            var answer = FakeHandler.Error(302, "moved");
            answer.Headers.Location = new Uri("https://elsewhere.example/api/import/rallies/r_1/state");
            return answer;
        });
        using var client = Client(handler);

        var state = await client.PostStateAsync("r_1", Guid.NewGuid().ToString(), Started);

        Assert.Single(handler.Seen);
        Assert.Equal(SiteErrorKind.Server, state.Error!.Kind);
        Assert.Equal(302, state.Error.Status);
        Assert.True(state.Error.Retryable);
    }

    [Fact]
    public async Task Key_refused_and_forbidden_stay_apart()
    {
        var handler = new FakeHandler(r => r.Header("Authorization") == "Bearer " + Key
            ? FakeHandler.Error(403, "not_host")
            : FakeHandler.Error(401, "key_invalid"));
        using var client = Client(handler);

        var forbidden = await client.GetRalliesAsync();
        var refused = await client.PingAsync("acr_SomeOtherKey0123456789");

        Assert.Equal(SiteErrorKind.Forbidden, forbidden.Error!.Kind);
        Assert.Equal("not_host", forbidden.Error.Code);
        Assert.Equal(SiteErrorKind.KeyRefused, refused.Error!.Kind);
        Assert.Equal("key_invalid", refused.Error.Code);
    }

    [Fact]
    public async Task Retry_after_is_read_for_429_and_5xx()
    {
        var handler = new FakeHandler(_ =>
        {
            var answer = FakeHandler.Error(429, "rate_limited");
            answer.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(17));
            return answer;
        });
        using var client = Client(handler);

        var limited = await client.GetRalliesAsync();

        Assert.Equal(SiteErrorKind.RateLimited, limited.Error!.Kind);
        Assert.Equal(TimeSpan.FromSeconds(17), limited.Error.RetryAfter);

        handler.Answer = _ =>
        {
            var answer = FakeHandler.Error(503, "down");
            answer.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromDays(2));
            return answer;
        };
        var down = await client.GetRalliesAsync();
        Assert.Equal(TimeSpan.FromHours(1), down.Error!.RetryAfter);   // an hour at most
    }

    [Fact]
    public async Task A_redirect_is_not_followed_and_waits_as_an_outage()
    {
        var handler = new FakeHandler(_ =>
        {
            var answer = new HttpResponseMessage(HttpStatusCode.Found);
            answer.Headers.Location = new Uri("https://elsewhere.test/api/import/ping");
            return answer;
        });
        using var client = Client(handler);

        var ping = await client.PingAsync();

        Assert.Equal(SiteErrorKind.Server, ping.Error!.Kind);
        Assert.True(ping.Error.Retryable);
        Assert.Single(handler.Seen);
    }

    [Fact]
    public async Task A_network_failure_is_retryable_and_says_nothing_of_the_request()
    {
        var handler = new FakeHandler(_ => throw new HttpRequestException("connection refused " + Key));
        using var client = Client(handler);

        var ping = await client.PingAsync();

        Assert.Equal(SiteErrorKind.Network, ping.Error!.Kind);
        Assert.True(ping.Error.Retryable);
        Assert.DoesNotContain(Key, ping.Error.Message);
    }

    [Fact]
    public async Task The_key_never_shows_in_errors_or_names()
    {
        var handler = new FakeHandler(_ => FakeHandler.Error(401, "key_invalid", $"The key {Key} is revoked."));
        using var client = Client(handler);

        var ping = await client.PingAsync();

        Assert.DoesNotContain(Key, ping.Error!.Message);
        Assert.DoesNotContain(Key, ping.Error.ToString());
        Assert.DoesNotContain(Key, ping.ToString());
        Assert.DoesNotContain(Key, client.ToString());
        Assert.Contains(ApiKey.Mask(Key), ping.Error.Message);

        var bad = Assert.Throws<ArgumentException>(() => client.UseKey("acr_short " + Key));
        Assert.DoesNotContain(Key, bad.Message);
    }

    [Fact]
    public async Task Without_a_key_nothing_is_sent()
    {
        var handler = new FakeHandler();
        using var client = Client(handler, key: null);

        var rallies = await client.GetRalliesAsync();

        Assert.Equal(SiteErrorKind.KeyRefused, rallies.Error!.Kind);
        Assert.Empty(handler.Seen);
    }

    [Fact]
    public async Task Results_answer_200_is_a_replacement()
    {
        var handler = new FakeHandler(_ => FakeHandler.Json(HttpStatusCode.OK,
            """{"accepted":true,"code":"replaced","message":"Replaced.","stale":true}"""));
        using var client = Client(handler);

        var sent = await client.PostResultsAsync("{}"u8.ToArray(), "idem-2");

        Assert.Equal(new ResultsReceipt(false, "replaced", "Replaced.", true), sent.Value);
    }

    [Fact]
    public async Task The_language_follows_the_application()
    {
        var handler = new FakeHandler();
        using var client = Client(handler);
        client.Language = "en-GB";

        await client.PingAsync();

        Assert.Equal("en", Assert.Single(handler.Seen).Header("Accept-Language"));
    }

    [Fact]
    public async Task The_key_never_shows_in_an_error_code()
    {
        var handler = new FakeHandler(_ => FakeHandler.Error(403, Key));
        using var client = Client(handler);

        var ping = await client.PingAsync();

        Assert.Null(ping.Error!.Code);
        Assert.DoesNotContain(Key[4..20], ping.Error.ToString());
    }

    [Fact]
    public async Task An_answer_whose_body_never_comes_times_out()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledStream()) });
        using var client = new SiteClient(Origin, AppVersion, "fr", handler, TimeSpan.FromMilliseconds(200));
        client.UseKey(Key);

        var ping = await client.PingAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(SiteErrorKind.Network, ping.Error!.Kind);
    }

    [Fact]
    public async Task A_refusal_carries_the_generation_of_the_key_it_refused()
    {
        var handler = new FakeHandler(_ => FakeHandler.Error(401, "key_invalid"));
        using var client = Client(handler);
        long generation = client.KeyGeneration;

        var ping = await client.PingAsync();
        client.UseKey(Key);

        Assert.Equal(generation, ping.Error!.KeyGeneration);
        Assert.NotEqual(generation, client.KeyGeneration);
    }

    // A body whose bytes never come: headers read, then nothing.
    private sealed class StalledStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

public sealed class SiteAddressTests
{
    [Theory]
    [InlineData("https://assettorallytimes.com", "https://assettorallytimes.com/")]
    [InlineData("https://assettorallytimes.com/", "https://assettorallytimes.com/")]
    [InlineData("http://localhost:5199", "http://localhost:5199/")]
    [InlineData("http://127.0.0.1:5199", "http://127.0.0.1:5199/")]
    public void Https_or_this_pc(string text, string expected)
    {
        Assert.True(SiteAddress.TryParse(text, out var site, out _));
        Assert.Equal(expected, site.ToString());
    }

    [Theory]
    [InlineData("http://assettorallytimes.com")]
    [InlineData("https://assettorallytimes.com/api")]
    [InlineData("https://user@assettorallytimes.com")]
    [InlineData("ftp://assettorallytimes.com")]
    [InlineData("assettorallytimes.com")]
    public void Anything_else_is_refused(string text)
    {
        Assert.False(SiteAddress.TryParse(text, out _, out string error));
        Assert.NotEmpty(error);
    }

    [Fact]
    public void The_build_gives_a_valid_address()
    {
        // the site itself, or the fake one of a test build
        Assert.True(SiteAddress.TryParse(SiteAddress.Configured.ToString(), out _, out _));
    }
}

public sealed class ApiKeyTests
{
    [Theory]
    [InlineData("acr_0123456789abcdef", true)]
    [InlineData("acr_0123456789ABCDEF-_xyz", true)]
    [InlineData("acr_short", false)]
    [InlineData("ACR_0123456789abcdef", false)]
    [InlineData("acr_0123456789abcdef!", false)]
    [InlineData("acr_0123456789 abcdef", false)]
    [InlineData("", false)]
    public void Shape(string key, bool valid) => Assert.Equal(valid, ApiKey.IsValid(key));

    [Fact]
    public void A_pasted_key_loses_its_spaces()
    {
        Assert.Equal("acr_0123456789abcdef", ApiKey.Normalize("  ﻿acr_0123456789abcdef\r\n"));
        Assert.Null(ApiKey.Normalize("not a key"));
    }

    [Fact]
    public void A_masked_key_shows_nothing_of_the_key()
        => Assert.Equal("acr_…", ApiKey.Mask("acr_0123456789abcdef"));
}
