using ACRLiveTiming.Submission;

namespace ARTimes.Site;

/// <summary>Where the results sent by hand from Live go.</summary>
public enum HandSendTarget
{
    /// <summary>A free weekend: no <c>eventId</c>, filed by the site "to sort", where
    /// the sender picks its championship (contract §5).</summary>
    FreeWeekend,
    /// <summary>The classic rally launched without a program that is running: its
    /// <c>eventId</c>, its <c>runId</c> and <c>role: host</c> (contract §3.1).</summary>
    LaunchedRally,
    /// <summary>Nothing by hand: a rally launched with a program (or a witness capture)
    /// is running, and its results go on their own.</summary>
    None,
}

/// <summary>
/// The send by hand of Live's "Send to assettorallytimes": what it is for while a
/// rally launched from Home runs or not, and its body.
/// </summary>
public static class HandSend
{
    /// <summary>The target of a send by hand, given the rally launched from Home (null
    /// when none) and whether it is still running.</summary>
    public static HandSendTarget Target(LaunchRecord? launched, bool active)
        => launched is null || !active ? HandSendTarget.FreeWeekend
           : launched.ByHand ? HandSendTarget.LaunchedRally
           : HandSendTarget.None;

    /// <summary>
    /// The body sent: for the rally launched without a program, the results of the
    /// group picked with the rally's id, the run's id and <c>role: host</c>; else a
    /// free weekend with the group's own run id, kept with the session, so that a
    /// send again replaces the first.
    /// </summary>
    public static byte[] Body(ResultsSnapshot snapshot, LaunchRecord? rally, string appVersion, DateTimeOffset at)
        => rally is { ByHand: true }
            ? ResultsEnvelope.Build(snapshot, rally.RallyId, rally.RunId, RunRole.Host, appVersion, at, byHand: true)
            : ResultsEnvelope.Build(snapshot, null, snapshot.RunId, null, appVersion, at);
}
