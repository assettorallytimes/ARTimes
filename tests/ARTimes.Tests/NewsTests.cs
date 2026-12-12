using System.Text.Json;
using System.Text.RegularExpressions;

namespace ARTimes.Tests;

/// <summary>
/// news.json, the players' notes of each version: the release takes its highlights
/// from it, and the site lists them. Newest version first, x.y.z, each with as many
/// sentences in English as in French.
/// </summary>
public partial class NewsTests
{
    private static JsonElement Root()
        => JsonDocument.Parse(File.ReadAllText(Path.Combine(Sources.Repo, "news.json"))).RootElement;

    [Fact]
    public void News_has_its_schema_and_versions()
    {
        var root = Root();
        Assert.Equal("artimes-news/1", root.GetProperty("schema").GetString());
        Assert.NotEmpty(root.GetProperty("versions").EnumerateArray());
    }

    [Fact]
    public void Versions_go_from_the_newest_to_the_oldest()
    {
        var versions = Root().GetProperty("versions").EnumerateArray()
            .Select(v => v.GetProperty("version").GetString()!).ToList();
        foreach (string version in versions) Assert.Matches(Plain(), version);
        var parsed = versions.Select(Version.Parse).ToList();
        for (int i = 1; i < parsed.Count; i++)
            Assert.True(parsed[i - 1] > parsed[i], $"{versions[i - 1]} must come before {versions[i]}, and only once");
    }

    [Fact]
    public void Each_version_says_the_same_in_both_languages()
    {
        foreach (var version in Root().GetProperty("versions").EnumerateArray())
        {
            string name = version.GetProperty("version").GetString()!;
            var items = version.GetProperty("items");
            Assert.Equal(["en", "fr"], items.EnumerateObject().Select(p => p.Name).Order());
            var en = items.GetProperty("en").EnumerateArray().Select(e => e.GetString()!).ToList();
            var fr = items.GetProperty("fr").EnumerateArray().Select(e => e.GetString()!).ToList();
            Assert.NotEmpty(en);
            Assert.True(en.Count == fr.Count, $"{name}: {en.Count} sentence(s) in English, {fr.Count} in French");
            foreach (string sentence in en.Concat(fr))
            {
                Assert.False(string.IsNullOrWhiteSpace(sentence), $"{name}: an empty sentence");
                Assert.True(sentence.Length <= 400, $"{name}: a sentence over 400 characters");
                Assert.DoesNotContain('\n', sentence);
            }
        }
    }

    [GeneratedRegex(@"^\d+\.\d+\.\d+$")]
    private static partial Regex Plain();
}
