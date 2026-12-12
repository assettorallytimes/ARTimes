using System.IO;

namespace ARTimes.Rallies;

/// <summary>What a folder holds, to know whether it changed since it was last read.</summary>
internal static class FolderState
{
    /// <summary>The name, size and date of every file of <paramref name="folder"/> matching
    /// <paramref name="pattern"/>; empty when the folder does not exist, null when it does not read.</summary>
    public static string? Of(string folder, string pattern)
    {
        try
        {
            var directory = new DirectoryInfo(folder);
            if (!directory.Exists) return "";
            return string.Join('\n', directory.EnumerateFiles(pattern)
                .Select(f => $"{f.Name}|{f.Length}|{f.LastWriteTimeUtc.Ticks}")
                .Order(StringComparer.Ordinal));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Whether a file opens for reading: false while another program holds it
    /// (a copy under way), or when it is gone or closed to this user.</summary>
    public static bool Opens(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
