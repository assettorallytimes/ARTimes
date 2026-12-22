using System.Globalization;
using System.IO;

namespace ARTimes.Site;

/// <summary>
/// Copies of the saves as ARTimes wrote them, in <c>written-saves</c> of the data folder:
/// the game writes its save again at each run, so what ARTimes put in it is gone when a
/// player reports a problem. The backup taken before each write holds the other half.
/// The newest <see cref="Kept"/> of each save stay. Best effort: a copy that fails
/// never stops a write.
/// </summary>
public static class WrittenSaves
{
    public const string FolderName = "written-saves";
    public const int Kept = 10;

    /// <summary>The copies in <paramref name="dataFolder"/>.</summary>
    public static string FolderIn(string dataFolder) => Path.Combine(dataFolder, FolderName);

    /// <summary>Keeps <paramref name="contents"/>, just written to <paramref name="savePath"/>.</summary>
    public static void Keep(string dataFolder, string savePath, byte[] contents, DateTime now)
    {
        try
        {
            string folder = FolderIn(dataFolder);
            Directory.CreateDirectory(folder);
            string name = Path.GetFileNameWithoutExtension(savePath);
            string stamp = now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            File.WriteAllBytes(Path.Combine(folder, $"{name}_{stamp}.sav"), contents);
            foreach (string old in List(folder, savePath).Skip(Kept)) File.Delete(old);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("save", "No copy kept of the save written", ex);
        }
    }

    /// <summary>The copies of <paramref name="savePath"/>, newest first.</summary>
    public static IReadOnlyList<string> List(string folder, string savePath)
    {
        if (!Directory.Exists(folder)) return [];
        string start = Path.GetFileNameWithoutExtension(savePath) + "_";
        return [.. Directory.EnumerateFiles(folder, "*.sav")
            .Where(f => Path.GetFileName(f) is var name && name.StartsWith(start, StringComparison.OrdinalIgnoreCase)
                        && DateTime.TryParseExact(name[start.Length..^4], "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture,
                                                  DateTimeStyles.None, out _))
            // the stamp is the only part that differs, and it sorts as it reads
            .OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase)];
    }
}
