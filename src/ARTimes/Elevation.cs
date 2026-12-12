using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Principal;
using ARTimes.Site;

namespace ARTimes;

/// <summary>
/// ARTimes opens without administrator rights. The live capture needs them (a raw
/// socket), so the application relaunches itself elevated on request: from the Live
/// screen, straight back on it (<c>--live</c>); from Launch or Capture as witness on
/// Home, back on Live with the launch carried on (<c>--launch</c>: the launch record
/// was written to disk before). Windows may elevate with another account (a standard
/// user typing an administrator's password): DPAPI and %LocalAppData% are then that
/// account's, so the relaunched application says so instead of failing silently later.
/// The relaunch also carries the data folder (<c>--data-folder</c>): an elevated process
/// can write where the player cannot (Program Files), and would otherwise pick another
/// folder than the one holding the key, the settings and the launch record.
/// </summary>
public static class Elevation
{
    private const string LiveArgument = "--live";
    private const string LaunchArgument = "--launch";
    private const string UserArgument = "--from-user";
    // Internal to the relaunch, not a setting: any start could pass it, but it gives
    // nothing the player could not do by moving the exe.
    private const string DataFolderArgument = "--data-folder";

    /// <summary>How this process was started. <paramref name="OpenLive"/>: restarted
    /// from the Live screen, which opens again. <paramref name="ResumeLaunch"/>: carry on
    /// with the launch record on disk; restarted from Home, which opens again.
    /// <paramref name="DataFolder"/>: the data folder of the instance that relaunched
    /// this one.</summary>
    public sealed record Launch(bool OpenLive, string? FromUser, bool ResumeLaunch = false, string? DataFolder = null);

    [SupportedOSPlatform("windows")]
    public static bool IsAdministrator
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>The Windows account this process runs as (its SID).</summary>
    [SupportedOSPlatform("windows")]
    public static string? CurrentUser
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User?.Value;
        }
    }

    /// <summary>True when a relaunch was elevated with another account than the
    /// player's: the key and the data of that account are not the player's.</summary>
    [SupportedOSPlatform("windows")]
    public static bool ChangedAccount(Launch launch)
        => launch.FromUser != null && launch.FromUser != CurrentUser;

    public static Launch Parse(IReadOnlyList<string> args)
    {
        bool live = false, launch = false;
        string? user = null, dataFolder = null;
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i] == LiveArgument) live = true;
            else if (args[i] == LaunchArgument) launch = true;
            else if (args[i] == UserArgument && i + 1 < args.Count) user = args[++i];
            else if (args[i] == DataFolderArgument && i + 1 < args.Count) dataFolder = args[++i];
        }
        return new Launch(live, user, launch, dataFolder);
    }

    /// <summary>The arguments of a relaunch: on Live, or carrying on a launch, the
    /// account it was asked from and the data folder in use.</summary>
    public static IReadOnlyList<string> Arguments(bool launch, string? user, string? dataFolder = null)
    {
        List<string> args = [launch ? LaunchArgument : LiveArgument];
        if (user is not null) args.AddRange([UserArgument, user]);
        if (dataFolder is not null) args.AddRange([DataFolderArgument, dataFolder]);
        return args;
    }

    /// <summary>The arguments of the restart after an update: the data folder in use,
    /// which also makes the new instance wait for this one to close, and the account a
    /// relaunch was asked from (<paramref name="fromUser"/>): the new instance runs as the
    /// same account as this one, maybe not the player's.</summary>
    public static IReadOnlyList<string> UpdatedArguments(string dataFolder, string? fromUser)
        => fromUser is null ? [DataFolderArgument, dataFolder] : [UserArgument, fromUser, DataFolderArgument, dataFolder];

    /// <summary>Starts ARTimes again as administrator, on the Live screen, with the same
    /// <paramref name="dataFolder"/>. False when the player declined the Windows prompt:
    /// this instance then keeps running.</summary>
    [SupportedOSPlatform("windows")]
    public static bool RelaunchForLive(string dataFolder) => Relaunch(launch: false, dataFolder);

    /// <summary>Starts ARTimes again as administrator to carry on the launch record
    /// just written in <paramref name="dataFolder"/>. False when the player declined the
    /// Windows prompt.</summary>
    [SupportedOSPlatform("windows")]
    public static bool RelaunchForLaunch(string dataFolder) => Relaunch(launch: true, dataFolder);

    [SupportedOSPlatform("windows")]
    private static bool Relaunch(bool launch, string dataFolder)
    {
        string why = launch ? "to launch a rally" : "for Live";
        string? exe = Environment.ProcessPath;
        if (exe == null)
        {
            AppLog.Warn("app", $"Relaunch as administrator {why}: no path of the running exe");
            return false;
        }
        var start = new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" };
        foreach (string argument in Arguments(launch, CurrentUser, dataFolder)) start.ArgumentList.Add(argument);
        try
        {
            Process.Start(start);
            AppLog.Info("app", $"Relaunch as administrator {why}: accepted, this instance closes");
            return true;
        }
        catch (Win32Exception ex)
        {
            // declined (ERROR_CANCELLED, 1223), or Windows could not start it: this
            // instance keeps running either way
            AppLog.Warn("app", $"Relaunch as administrator {why}: "
                + (ex.NativeErrorCode == 1223 ? "declined in the Windows prompt" : $"failed ({ex.NativeErrorCode}: {ex.Message})"));
            return false;
        }
    }
}
