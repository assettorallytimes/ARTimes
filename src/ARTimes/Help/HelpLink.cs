namespace ARTimes.Help;

/// <summary>How a screen opens the Help at its own section: the main window listens.</summary>
public static class HelpLink
{
    public static event Action<string>? Requested;

    public static void Open(string section) => Requested?.Invoke(section);
}
