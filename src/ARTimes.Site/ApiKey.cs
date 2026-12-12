using System.Text.RegularExpressions;

namespace ARTimes.Site;

/// <summary>
/// The shape of an account key of the site, <c>acr_</c> and random characters.
/// A key is a secret of the whole account: it is never logged, never put in an
/// exception message, a results file or a ToString, and the screens show
/// <see cref="Mask"/> at most, which holds nothing of it.
/// </summary>
public static partial class ApiKey
{
    public const string Prefix = "acr_";

    /// <summary>True for <c>acr_</c> then 16 to 128 base64url characters.</summary>
    public static bool IsValid(string? key) => key is not null && Shape().IsMatch(key);

    /// <summary>The key pasted, without the spaces and line breaks around it; null when
    /// what remains is not shaped as a key.</summary>
    public static string? Normalize(string? pasted)
    {
        string? key = pasted?.Trim().Trim('﻿', '\0').Trim();
        return IsValid(key) ? key : null;
    }

    /// <summary>"acr_…": that a key is there, nothing of it (a screen may be streamed).</summary>
    public static string Mask(string key) => Prefix + "…";

    [GeneratedRegex("^acr_[A-Za-z0-9_-]{16,128}$")]
    private static partial Regex Shape();
}
