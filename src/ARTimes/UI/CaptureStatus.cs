namespace ARTimes.UI;

/// <summary>What the Live screen tells the status bar: whether it captures, and a
/// short text (the state of the capture, the server found).</summary>
public sealed record CaptureStatus(bool Active, string Text);
