using System.IO;
using System.Text.Json;
using ARTimes.Site;

namespace ARTimes.Rallies;

/// <summary>
/// Settings of the Rallies screen, in Rallies.json of the data folder. Best
/// effort: a missing or damaged file gives the defaults, a failed write is skipped.
/// </summary>
public sealed class RalliesSettings
{
    /// <summary>The player save opened last, so that a session resumes where it stopped.</summary>
    public string SavePath { get; set; } = "";

    /// <summary>Backups kept per save, older ones sent to the Recycle Bin; 0 keeps all.</summary>
    public int BackupsKept { get; set; } = 10;

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string Path => DataFolder.File("Rallies.json");

    /// <summary>The player save opened last, or the game's own when there is none.</summary>
    public string SaveInUse() => SavePath.Length > 0 && File.Exists(SavePath) ? SavePath : SaveInstaller.DefaultSavePath();

    public static RalliesSettings Load()
    {
        try
        {
            if (File.Exists(Path))
                return JsonSerializer.Deserialize<RalliesSettings>(File.ReadAllText(Path), Options) ?? new RalliesSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new RalliesSettings();
    }

    public void Save()
    {
        // in one rename: a power cut mid-write leaves the previous file whole
        try { ACRSaveManager.Services.AtomicFile.Write(Path, JsonSerializer.SerializeToUtf8Bytes(this, Options)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
