using ACRSaveManager.Services;

namespace ARTimes.Rallies;

/// <summary>
/// Keeps every write out of a game an anti-cheat watches (<see cref="AntiCheat"/>).
/// The game is looked for running and in the Steam libraries, before each write
/// rather than once: an anti-cheat can arrive with any update of the game.
/// </summary>
internal static class AntiCheatGuard
{
    /// <summary>
    /// Whether a write may go ahead. When it may not, says why, and that nothing
    /// was written.
    /// </summary>
    public static bool Allows()
    {
        string? folder = AntiCheat.Found();
        if (folder == null) return true;
        Dialogs.Error(Texts.Get("Rallies.AntiCheat.Refused", folder, Product.Name),
                      Texts.Get("Rallies.AntiCheat.RefusedTitle"));
        return false;
    }

    /// <summary>Status line of the screen at startup, when every write would be refused.</summary>
    public static Func<string> Notice(string folder) => () => Texts.Get("Rallies.AntiCheat.Notice", folder);
}
