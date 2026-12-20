using ACRLiveTiming.Model;
using ACRLiveTiming.Submission;

namespace ARTimes.Site;

/// <summary>One stage column of the capture: its rally group (0: none) and its place
/// in its weekend's calendar (null: unknown).</summary>
public sealed record CaptureStage(string ColumnId, int Group, int? CalendarIndex);

/// <summary>One stage of a weekend's calendar, as the game sends it.</summary>
public sealed record CaptureCalendarStage(string RouteId, int Day);

/// <summary>The calendar of the rally weekend a rally group was run in.</summary>
public sealed record CaptureCalendar(int Group, string PresetId, IReadOnlyList<CaptureCalendarStage> Stages);

/// <summary>What the run reporter reads of the capture: the lobby's phase ("Results",
/// "Closed"…), the stage columns in order, the calendars of the rally groups, whether
/// the lobby's server is heard (false once silent a few seconds: left, or gone down), and
/// that server's address while it is (null: none, or not known).</summary>
public sealed record CaptureView(string Phase, IReadOnlyList<CaptureStage> Stages, IReadOnlyList<CaptureCalendar> Calendars,
                                 bool Connected = true, string? Server = null);

/// <summary>The capture the run reporter follows: Live Timing's engine in the
/// application, a script in the tests.</summary>
public interface ICaptureSource
{
    CaptureView Read();

    /// <summary>Every stage of a rally group, as Live Timing would send them.</summary>
    ResultsSnapshot Results(int group);

    /// <summary>A new board, as at a launch: its stages, their rally groups and their
    /// calendars go. The drivers known stay.</summary>
    void Reset();
}

/// <summary>
/// The capture of Live Timing's engine. Live Timing decodes the lobby's phase, the
/// rally weekend each stage was run in and its calendar, and makes one rally group
/// of each weekend run: this only reads them.
/// </summary>
public sealed class EngineCaptureSource(Engine engine) : ICaptureSource
{
    public CaptureView Read()
    {
        var view = engine.Matrix.BuildView();
        bool connected = engine.State == SnifferState.Connected;
        return new CaptureView(
            view.Phase,
            [.. view.AllStages.Select(s => new CaptureStage(s.Id, s.Group, s.CalendarIndex))],
            [.. view.Calendars.Select(c => new CaptureCalendar(c.Group, c.PresetId,
                [.. c.Stages.Select(s => new CaptureCalendarStage(s.RouteId, s.Day))]))],
            connected,
            connected && engine.ServerIp is string ip ? $"{ip}:{engine.ServerPort}" : null);
    }

    public ResultsSnapshot Results(int group) => engine.Matrix.BuildSubmission(group);

    // as New session does: the session so far stays on disk, a new one goes on
    public void Reset() => engine.ManualReset(keepIdentity: true);
}
