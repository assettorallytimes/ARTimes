using System.IO;
using ACRSaveManager.Services;
using ARTimes.Site;
using Microsoft.Win32;

namespace ARTimes.Rallies;

/// <summary>Backup and restore of the player save.</summary>
internal static class Backups
{
    /// <summary>
    /// How many backups of each save are kept; older ones go to the Recycle
    /// Bin. 0 or less keeps them all. From the settings.
    /// </summary>
    public static int Keep { get; set; } = 10;

    /// <summary>
    /// Timestamped .bak in the backup folder beside <paramref name="savePath"/>,
    /// unless the newest one already holds these bytes. Returns the path of the
    /// backup that does.
    /// </summary>
    public static string Write(string savePath, byte[] contents) => Take(savePath, contents).Path;

    /// <summary>As <see cref="Write"/>, saying whether a new file was written.</summary>
    public static BackupWritten Take(string savePath, byte[] contents, string? spare = null) =>
        BackupStore.Write(savePath, contents, Keep, RecycleBin.Send, spare);

    /// <summary>A copy of a save just written, for a bug report.</summary>
    public static void KeepWritten(string savePath, byte[] contents) =>
        WrittenSaves.Keep(DataFolder.Path, savePath, contents, DateTime.Now);

    /// <summary>Status line of a Backup button.</summary>
    public static Func<string> Made(BackupWritten bak)
    {
        string name = Path.GetFileName(bak.Path);
        return bak.Created
            ? () => Texts.Get("Rallies.Backup.Created", name)
            : () => Texts.Get("Rallies.Backup.Unchanged", name);
    }

    /// <summary>
    /// Lets the user pick a .bak and puts it back over <paramref name="savePath"/>.
    /// Returns the status line, or null when nothing was written — the user backed
    /// out, the pick was refused, or an anti-cheat sits beside the game.
    ///
    /// Both saves keep their backups in the same folder under the same extension,
    /// so the pick is checked against <paramref name="kind"/>: a setups backup
    /// restored over the player save would cost the player their profile. The
    /// save being replaced is deliberately not checked — it may be the very file
    /// such a mix-up damaged, and restoring over it is the repair.
    /// </summary>
    public static Func<string>? Restore(string savePath, SaveKind kind)
    {
        // A restore writes the save like any other operation: refused on the same grounds.
        if (!RalliesView.GameClosed() || !AntiCheatGuard.Allows()) return null;

        string folder = BackupStore.FolderFor(savePath);
        var dlg = new OpenFileDialog
        {
            Title = Texts.Get("Rallies.Backup.SelectTitle"),
            Filter = Texts.Get("Rallies.Backup.Filter"),
            InitialDirectory = Directory.Exists(folder) ? folder : Path.GetDirectoryName(savePath)!,
        };
        if (dlg.ShowDialog() != true) return null;

        string bakPath = dlg.FileName;
        byte[] backup = File.ReadAllBytes(bakPath);

        var found = SaveKind.Identify(backup);
        if (found != kind)
        {
            string what = found is null
                ? Texts.Get("Rallies.Kind.Neither")
                : Texts.Get("Rallies.Kind.A", KindName(found), found.FileName);
            Dialogs.Error(Texts.Get("Rallies.Backup.WrongFile", what, KindName(kind), kind.FileName),
                          Texts.Get("Rallies.Backup.WrongFileTitle"));
            return null;
        }

        // Asked, not imposed: the usual reason to restore is a save that is
        // already broken, and a .bak of that is only clutter. But the file also
        // holds whatever the game wrote since the backup was taken.
        bool? backupFirst = Dialogs.Ask(Texts.Get("Rallies.Backup.AskFirst", KindName(kind), savePath),
                                        Texts.Get("Rallies.Backup.AskFirstTitle"));
        if (backupFirst is null) return null;

        // Last gate, and the only one where "No" means stop — same as every other write.
        if (!Dialogs.Confirm(
                Texts.Get("Rallies.Backup.Confirm", savePath, bakPath,
                          Texts.Get(backupFirst == true ? "Rallies.Backup.ConfirmWithBackup" : "Rallies.Backup.ConfirmNoBackup")),
                Texts.Get("Rallies.Backup.ConfirmTitle")))
        {
            return null;
        }

        // the game may have been started while the dialogs were open
        if (!RalliesView.GameClosed()) return null;

        // the backup being restored is spared by the rotation this backup runs
        string? taken = backupFirst == true
            ? Path.GetFileName(Take(savePath, File.ReadAllBytes(savePath), bakPath).Path)
            : null;

        // The bytes that were checked are the bytes written, rather than a second
        // read of the .bak by File.Copy — which would also hand the save the
        // backup's old timestamp, unlike every other write this tool makes.
        AtomicFile.Write(savePath, backup);
        KeepWritten(savePath, backup);

        string from = Path.GetFileName(bakPath);
        return taken is null
            ? () => Texts.Get("Rallies.Backup.Restored", from)
            : () => Texts.Get("Rallies.Backup.RestoredWithBackup", from, taken);
    }

    /// <summary>The name a dialog gives a save, in the current language.</summary>
    private static string KindName(SaveKind kind) =>
        kind == SaveKind.CarSetups ? Texts.Get("Rallies.Kind.CarSetups")
        : kind == SaveKind.PlayerData ? Texts.Get("Rallies.Kind.PlayerData")
        : kind.Title;
}
