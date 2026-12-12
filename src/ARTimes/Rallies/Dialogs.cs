using System.Windows;
using ARTimes.Site;

namespace ARTimes.Rallies;

/// <summary>
/// Message boxes of the Rallies screen. They all take (message, title), in that
/// order, like MessageBox.Show itself: both arguments are strings, so a swapped
/// pair compiles without a word.
/// </summary>
internal static class Dialogs
{
    // Each box is in the journal too: what the player was told, and answered.
    public static void Error(string message, string title)
    {
        AppLog.Warn("rallies", $"Error shown, \"{title}\": {message}");
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    public static void Info(string message, string title)
    {
        AppLog.Info("rallies", $"\"{title}\": {message}");
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    public static void Warn(string message, string title)
    {
        AppLog.Info("rallies", $"Warning shown, \"{title}\": {message}");
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    /// <summary>Yes/No question defaulting to No, for anything that writes.</summary>
    public static bool Confirm(string message, string title)
    {
        bool yes = MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No) == MessageBoxResult.Yes;
        AppLog.Info("rallies", $"Asked \"{title}\": {message}\n  answer: {(yes ? "yes" : "no")}");
        return yes;
    }

    /// <summary>
    /// Question about an optional step ahead of a write, defaulting to Yes. True
    /// and false answer it; null means the user backed out of the whole operation.
    /// </summary>
    public static bool? Ask(string message, string title)
    {
        bool? answer = MessageBox.Show(message, title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question,
            MessageBoxResult.Yes) switch
        {
            MessageBoxResult.Yes => true,
            MessageBoxResult.No => false,
            _ => null,
        };
        AppLog.Info("rallies", $"Asked \"{title}\": {message}\n  answer: {answer switch { true => "yes", false => "no", _ => "cancel" }}");
        return answer;
    }

    /// <summary>
    /// Runs a pre-write integrity check on the bytes about to be saved. Returns
    /// false — after telling the user nothing was written — when the re-parse
    /// disagrees with what the splice was supposed to produce.
    /// </summary>
    public static bool Verified(Action check)
    {
        try { check(); return true; }
        catch (Exception ex)
        {
            Error(Texts.Get("Rallies.Verify.Failed", ex.Message), Texts.Get("Rallies.Verify.FailedTitle"));
            return false;
        }
    }
}
