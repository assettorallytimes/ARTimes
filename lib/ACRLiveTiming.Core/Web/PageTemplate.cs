using System.Text.Encodings.Web;
using System.Text.RegularExpressions;

namespace ACRLiveTiming.Web;

/// <summary>
/// Writes the application's identity into index.html: <c>{{name}}</c> tokens, and
/// <c>IF x … END x</c> parts (in HTML or script comments) kept only when the identity
/// has what they show. Done once, before any session data enters the page, so a token
/// typed by an operator or a driver stays text. <c>{{page.title}}</c> is left for each
/// request.
/// </summary>
public static partial class PageTemplate
{
    public const string TitleToken = "{{page.title}}";

    public static string Fill(string template, AppIdentity app, string slug)
    {
        bool linked = app.RepositoryUrl.Length > 0;
        string kept = Part().Replace(template, part => part.Groups[1].Value switch
        {
            "icon" => app.PageIcon != null,
            "headerLink" => linked && app.HeaderLink != null,
            "footerLink" => linked && app.FooterLinkText != null,
            string other => throw new InvalidOperationException("Unknown part of the page: " + other)
        } ? part.Groups[2].Value : "");

        return Token().Replace(kept, token => token.Groups[1].Value switch
        {
            "name" => Html(app.Name),
            "name.js" => JavaScriptEncoder.Default.Encode(app.Name),
            "slug" => slug,
            "icon" => Convert.ToBase64String(app.PageIcon ?? []),
            "repository" => Html(app.RepositoryUrl),
            "headerLink.text" => Html(app.HeaderLink?.Text ?? ""),
            "headerLink.tooltip" => Html(app.HeaderLink?.Tooltip ?? ""),
            "headerLink.icon" => app.HeaderLink?.IconSvg ?? "",
            "footerLink.text" => Html(app.FooterLinkText ?? ""),
            "page.title" => TitleToken,
            string other => throw new InvalidOperationException("Unknown token of the page: " + other)
        });
    }

    // An ampersand that cannot start a character reference is already valid HTML.
    private static string Html(string value)
        => Ampersand().Replace(value, "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

    [GeneratedRegex(@"(?:<!--|/\*)IF (\w+)(?:-->|\*/)(.*?)(?:<!--|/\*)END \1(?:-->|\*/)", RegexOptions.Singleline)]
    private static partial Regex Part();
    [GeneratedRegex(@"\{\{([A-Za-z.]+)\}\}")]
    private static partial Regex Token();
    [GeneratedRegex("&(?=[A-Za-z0-9#])")]
    private static partial Regex Ampersand();
}
