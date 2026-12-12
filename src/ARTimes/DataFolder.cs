using System.IO;

namespace ARTimes;

/// <summary>
/// Where ARTimes keeps its files: beside its exe, so that a moved application keeps
/// its settings (as ACR Live Timing and ACR Save Manager do), or in
/// %LocalAppData%\ARTimes when that folder cannot be written (Program Files).
/// The choice must not depend on administrator rights: ARTimes opens without them and
/// relaunches itself elevated for Live, and both must read the same key, settings and
/// launch record. The relaunch carries the folder in use; an instance started elevated
/// directly leaves protected folders (Program Files, Windows) alone, as it would
/// without the rights.
/// </summary>
internal static class DataFolder
{
    public static readonly string Path = Create(Choose(
        AppContext.BaseDirectory,
        DefaultFallback(),
        Elevation.Parse([.. Environment.GetCommandLineArgs().Skip(1)]).DataFolder,
        OperatingSystem.IsWindows() && Elevation.IsAdministrator,
        ProtectedFolders(),
        IsWritable,
        HasData));

    /// <summary>A file of ARTimes in its data folder.</summary>
    public static string File(string name) => System.IO.Path.Combine(Path, name);

    /// <summary>The data folder. <paramref name="passed"/>: the folder of the instance
    /// that relaunched this one, kept as is. <paramref name="elevated"/>: the
    /// <paramref name="protectedFolders"/> are writable, though not without the rights,
    /// so the exe folder is not taken inside them; elsewhere, an exe folder the player
    /// could not write either may be writable now, so the fallback is kept when it holds
    /// ARTimes' files and the exe folder does not (<paramref name="hasData"/>).</summary>
    internal static string Choose(string exeFolder, string fallback, string? passed, bool elevated,
        IReadOnlyList<string> protectedFolders, Func<string, bool> isWritable, Func<string, bool>? hasData = null)
    {
        if (!string.IsNullOrWhiteSpace(passed) && System.IO.Path.IsPathFullyQualified(passed))
            return passed;
        if (elevated && protectedFolders.Any(folder => IsInside(exeFolder, folder)))
            return fallback;
        if (elevated && hasData is not null && !hasData(exeFolder) && hasData(fallback))
            return fallback;
        return isWritable(exeFolder) ? exeFolder : fallback;
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or inside
    /// it (case ignored, as on Windows). An empty folder holds nothing.</summary>
    internal static bool IsInside(string path, string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return false;
        string Normalized(string p) => System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(p))
            + System.IO.Path.DirectorySeparatorChar;
        return Normalized(path).StartsWith(Normalized(folder), StringComparison.OrdinalIgnoreCase);
    }

    // "ARTimes" is Product.Name, written out so that the tests can link this file alone.
    private static string DefaultFallback() => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ARTimes");

    private static string[] ProtectedFolders() =>
    [
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
    ];

    private static bool IsWritable(string folder)
    {
        string probe = System.IO.Path.Combine(folder, ".artimes-write-test");
        try
        {
            using (new FileStream(probe, FileMode.Create, FileAccess.Write, FileShare.None, 1,
                       FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // The settings file every start writes ("ARTimes.json", AppSettings.Path).
    private static bool HasData(string folder) => System.IO.File.Exists(System.IO.Path.Combine(folder, "ARTimes.json"));

    // A folder that cannot be made (a passed one gone, a drive removed) gives way to
    // the fallback, rather than every write failing later with no cause shown.
    private static string Create(string folder)
    {
        foreach (string candidate in new[] { folder, DefaultFallback() }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                Directory.CreateDirectory(candidate);
                return candidate;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
        }
        return folder;
    }
}
