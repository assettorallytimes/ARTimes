using ARTimes.Site;

namespace ARTimes.Online;

/// <summary>What Home asks of the main window: the account, the rally launched,
/// launching one, and the other screens.</summary>
public interface IRallyHost
{
    SiteSession Site { get; }

    /// <summary>The rally launched, or what is left of it to send; null when none.</summary>
    RallyRun? Run { get; }

    /// <summary>Raised on the UI thread when <see cref="Run"/> is replaced or its status changes.</summary>
    event Action? RunChanged;

    /// <summary>When this PC sent the rally to its end, for the account in use; null: not yet.</summary>
    DateTimeOffset? SentAt(SiteRally rally);

    /// <summary>Launch (host) or Capture as witness, once the player confirms for a rally
    /// already sent (<see cref="SentAt"/>): the save, the launch record, the
    /// relaunch as administrator, then the capture on the Live screen.</summary>
    Task LaunchAsync(SiteRally rally, RunRole role);

    /// <summary>The rally into the offline weekend of the player's save, with its car, to
    /// practice it alone: refused while the game runs or beside an anti-cheat, with
    /// Retry and Cancel. Written or Matched; null when the player cancelled.</summary>
    Task<SaveMode?> PracticeAsync(SiteRally rally);

    /// <summary>Stop the rally launched, once the host confirms.</summary>
    void StopRun();

    /// <summary>Give up what a rally over could not send, once the player confirms.</summary>
    void GiveUpRun();

    /// <summary>Send the other weekend the lobby runs as the launched rally's, once the
    /// player confirms.</summary>
    void AdoptOtherCalendar();

    /// <summary>The rally launched changed on the site before its first stage: a host's
    /// weekend is written again in the save (or vouched for), then its program followed;
    /// a witness only follows it.</summary>
    Task TakeChangedRallyAsync(SiteRally rally);

    /// <summary>The server went down before the end of the rally launched: its stages
    /// left go into the save as a weekend of their own (or the host sets it by hand),
    /// once the host confirms; the run follows it as the rest of the rally.</summary>
    Task RelaunchRunAsync();

    /// <summary>Forgets a rally over whose results the site has all: it leaves Home.</summary>
    void DismissRunIfDone();

    /// <summary>Shows a screen: Home, Live, Rallies, Settings or Help.</summary>
    void ShowScreen(string name);

    /// <summary>A rally was added to the library: the Rallies screen lists it again.</summary>
    void LibraryChanged();
}
