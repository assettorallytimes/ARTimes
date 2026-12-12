using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ACRLiveTiming.Discord;

/// <summary>Host-side Discord webhook client. The page renderer only returns a
/// PNG; the webhook remains local to the IHM at all times.</summary>
public static class DiscordPublisher
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static string LogoFile => AppInfo.Slug + ".png";
    private static string? LogoAttachment => AppInfo.Logo == null ? null : "attachment://" + LogoFile;
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static async Task SendLiveAlertAsync(string webhook, string publicUrl, string title, string description)
    {
        string text = string.IsNullOrWhiteSpace(description) ? "" : description.Trim() + "\n\n";
        text = $"## 🚨 · [{title}]({publicUrl})\n\n" + text
            + "🔴 **Live now!**";
        await PostWithFilesAsync(webhook, new WebhookPayload
        {
            Embeds = [new Embed(null, Truncate(text, 4096), null, LogoAttachment)]
        }, AppInfo.Logo is byte[] logo ? [(LogoFile, logo)] : Array.Empty<(string, byte[])>());
    }

    public static async Task SendStandingsAsync(string webhook, string title, DateTime sentAt, byte[] png)
        => await SendResultsImageAsync(webhook, title, "🏆", "Standings", sentAt, "standings.png", png);

    public static async Task SendRallyAsync(string webhook, string title, string rallyName, DateTime sentAt, byte[] png)
        => await SendResultsImageAsync(webhook, title, "🏁", rallyName, sentAt, "rally.png", png);

    private static async Task SendResultsImageAsync(string webhook, string title, string emoji, string scope, DateTime sentAt, string fileName, byte[] png)
    {
        var payload = new WebhookPayload
        {
            Embeds =
            [
                new Embed(null, $"## {emoji} · {Truncate($"{title} · {scope} · {sentAt:yyyy-MM-dd}", 256)}",
                          "attachment://" + fileName, LogoAttachment)
            ]
        };
        var files = new List<(string name, byte[] bytes)> { (fileName, png) };
        if (AppInfo.Logo is byte[] logo) files.Add((LogoFile, logo));
        await PostWithFilesAsync(webhook, payload, files);
    }

    private static async Task PostWithFilesAsync(string webhook, WebhookPayload payload, IReadOnlyList<(string name, byte[] bytes)> files)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(JsonSerializer.Serialize(payload, Json), Encoding.UTF8, "application/json"), "payload_json");
        for (int i = 0; i < files.Count; i++)
        {
            form.Add(new ByteArrayContent(files[i].bytes) { Headers = { ContentType = new("image/png") } },
                     $"files[{i}]", files[i].name);
        }

        using var response = await Http.PostAsync(webhook, form);
        await EnsureSuccessAsync(response);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        string detail = await response.Content.ReadAsStringAsync();
        throw new HttpRequestException($"Discord returned {(int)response.StatusCode}: {Truncate(detail, 300)}");
    }

    private static string Truncate(string value, int limit)
        => value.Length <= limit ? value : value[..Math.Max(0, limit - 1)] + "…";

    private sealed class WebhookPayload
    {
        // override the webhook's own name and avatar, whatever they are in Discord
        [JsonPropertyName("username")]
        public string Username { get; } = AppInfo.Name;
        [JsonPropertyName("avatar_url")]
        public string? Avatar { get; } = AppInfo.Identity.AvatarUrl;
        [JsonPropertyName("embeds")]
        public IReadOnlyList<Embed> Embeds { get; init; } = [];
    }

    private sealed record Embed(
        [property: JsonPropertyName("title")] string? Title,
        [property: JsonPropertyName("description")] string? Description,
        [property: JsonIgnore] string? ImageUrl,
        [property: JsonIgnore] string? AuthorIconUrl)
    {
        [JsonPropertyName("color")]
        public int Color { get; } = 0xA33A43;
        [JsonPropertyName("image")]
        public object? Image => ImageUrl == null ? null : new { url = ImageUrl };
        [JsonPropertyName("author")]
        public object Author => new
        {
            name = AppInfo.Name,
            url = AppInfo.RepositoryUrl.Length > 0 ? AppInfo.RepositoryUrl : null,
            icon_url = AuthorIconUrl
        };
    }
}
