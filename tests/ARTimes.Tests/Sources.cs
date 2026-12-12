using System.Runtime.CompilerServices;

namespace ARTimes.Tests;

/// <summary>Files of the application, read as text: the tests need no WPF.</summary>
internal static class Sources
{
    public static string App { get; } = Path.GetFullPath(Path.Combine(Here(), "..", "..", "src", "ARTimes"));

    /// <summary>The repository's root folder.</summary>
    public static string Repo { get; } = Path.GetFullPath(Path.Combine(Here(), "..", ".."));

    public static IEnumerable<string> Files(string pattern)
        => Directory.EnumerateFiles(App, pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"));

    private static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
