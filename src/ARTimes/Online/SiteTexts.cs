using ARTimes.Site;

namespace ARTimes.Online;

/// <summary>
/// What ARTimes says of the site's answers and of a launched rally, in the
/// player's language. The site's own message (<see cref="SiteError.Message"/>)
/// only completes a refusal ARTimes cannot explain itself (422, an unknown code).
/// </summary>
public static class SiteTexts
{
    /// <summary>A refusal or failure of the site, from its kind and code (contract §1).</summary>
    public static string Error(SiteError error) => error.Kind switch
    {
        SiteErrorKind.Network => Texts.Get("Site.Error.Network"),
        SiteErrorKind.Server => Texts.Get("Site.Error.Server"),
        SiteErrorKind.RateLimited => Texts.Get("Site.Error.RateLimited"),
        SiteErrorKind.KeyRefused => Texts.Get("Site.Error.KeyRefused"),
        SiteErrorKind.Forbidden => error.Code switch
        {
            "not_host" => Texts.Get("Site.Error.NotHost"),
            "not_participant" => Texts.Get("Site.Error.NotParticipant"),
            _ => WithSite("Site.Error.Forbidden", error),
        },
        SiteErrorKind.NotFound => Texts.Get("Site.Error.NotFound"),
        SiteErrorKind.Closed => error.Code == "rally_cancelled"
            ? Texts.Get("Site.Error.Cancelled") : Texts.Get("Site.Error.Closed"),
        SiteErrorKind.TooLarge => Texts.Get("Site.Error.TooLarge"),
        SiteErrorKind.Invalid => WithSite("Site.Error.Invalid", error),
        SiteErrorKind.Outdated => Texts.Get("Site.Error.Outdated"),
        _ => WithSite("Site.Error.Unexpected", error),
    };

    // "The site refused the content: <its own words>"
    private static string WithSite(string key, SiteError error)
        => Texts.Get(key) + (error.Message.Length > 0 ? " " + Texts.Get("Site.Error.SiteSays", error.Message) : "");

    /// <summary>
    /// Where a launched rally is, in a few words: "3/8 stages sent", "waiting for
    /// the first stage", "results to send from Live", "finished, results sent", or
    /// what stops it. <paramref name="host"/>: the host's run; only he can relaunch
    /// the stages left of a rally cut short.
    /// </summary>
    public static string Run(RunStatus status, bool host)
    {
        string text = status.Progress switch
        {
            RunProgress.Waiting when status.ByHand => Texts.Get("Run.ByHand"),
            RunProgress.Waiting when status.OtherCalendar is not null => Texts.Get("Run.OtherCalendar"),
            RunProgress.Waiting => Texts.Get("Run.Waiting"),
            RunProgress.Running or RunProgress.Closing when status.Shrunk => Texts.Get("Run.Shrunk", status.StagesSent, status.StageCount),
            RunProgress.Running when status.Interrupted => Texts.Get(
                host && status.ResumeFrom is not null ? "Run.Interrupted" : "Run.Interrupted.Follow", status.StagesSent, status.StageCount),
            RunProgress.Running => Texts.Get("Run.Sent", status.StagesSent, status.StageCount),
            RunProgress.Closing => Texts.Get("Run.Closing", status.StagesSent, status.StageCount),
            RunProgress.Finished when status.Pending > 0 => Texts.Get("Run.FinishedPending"),
            RunProgress.Finished when status.Shrunk => Texts.Get("Run.FinishedShrunk", status.StagesSent, status.StageCount),
            RunProgress.Finished => Texts.Get("Run.Finished"),
            RunProgress.Stopped when status.Pending > 0 => Texts.Get("Run.StoppedPending"),
            RunProgress.Stopped => Texts.Get("Run.Stopped"),
            _ => status.LastError is { } halted ? Error(halted) : Texts.Get("Run.Halted"),
        };
        // a send that failed and is tried again: said once, beside the progress
        if (status.Progress != RunProgress.Halted && status.LastError is { Retryable: true })
            text += " · " + Texts.Get("Run.Retrying");
        if (status.Adopted && status.Progress != RunProgress.Halted) text += " · " + Texts.Get("Run.Adopted");
        if (status.Resumed > 0 && status.Progress != RunProgress.Halted) text += " · " + Texts.Get("Run.Resumed");
        if (status.OtherAccount) text += " · " + Texts.Get("Run.OtherAccount");
        if (status.Faulted) text += " · " + Texts.Get("Run.Faulted");
        return text;
    }

    /// <summary>True while the run is to be watched: the problem, if any, is serious.</summary>
    public static bool IsProblem(RunStatus status)
        => status.Progress == RunProgress.Halted
           || status.Shrunk
           || status.Interrupted
           || status.OtherAccount
           || status.Faulted
           || (status.Progress == RunProgress.Waiting && status.OtherCalendar is not null)
           || status.LastError is { Retryable: false };
}
