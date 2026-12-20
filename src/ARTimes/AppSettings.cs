using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ARTimes;

public enum ThemeChoice { System, Light, Dark }

/// <summary>
/// Settings of the window and of the whole application, in ARTimes.json of the data
/// folder. The Live and Rallies screens keep their own files beside it. Best effort:
/// a missing or damaged file gives the defaults, a failed write is skipped.
/// </summary>
public sealed class AppSettings
{
    [JsonConverter(typeof(JsonStringEnumConverter<ThemeChoice>))]
    public ThemeChoice Theme { get; set; } = ThemeChoice.System;
    /// <summary>"en" or "fr"; empty follows Windows on the first start.</summary>
    public string Language { get; set; } = "";

    // main window bounds (null on the first start: the XAML defaults)
    public double? WinLeft { get; set; }
    public double? WinTop { get; set; }
    public double? WinWidth { get; set; }
    public double? WinHeight { get; set; }
    public bool WinMaximized { get; set; }
    /// <summary>Looks for a newer release on GitHub, at the start and once a day.</summary>
    public bool CheckUpdates { get; set; } = true;
    /// <summary>The release whose banner Later hid; the next one shows it again.</summary>
    public string UpdateLater { get; set; } = "";

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string Path => DataFolder.File("ARTimes.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(Path))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path), Options) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new AppSettings();
    }

    public void Save()
    {
        // in one rename: a power cut mid-write leaves the previous file whole
        try { ACRSaveManager.Services.AtomicFile.Write(Path, JsonSerializer.SerializeToUtf8Bytes(this, Options)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
