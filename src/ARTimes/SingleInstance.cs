using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace ARTimes;

/// <summary>
/// One ARTimes per data folder: two would both drive the rally launched (its
/// <c>launch.dat</c>, its sends, a <c>stopped</c> from one while the other captures) and
/// rewrite the same settings. A named mutex, taken at startup and held until the
/// process ends. An instance relaunched as administrator waits for the one that
/// relaunched it to close; any other start brings the open window forward and quits.
/// </summary>
internal static class SingleInstance
{
    /// <summary>How long a relaunched instance waits for the previous one to close.</summary>
    private static readonly TimeSpan RelaunchWait = TimeSpan.FromSeconds(15);

    /// <summary>Between two tries of a mutex another Windows account holds.</summary>
    private static readonly TimeSpan RetryEvery = TimeSpan.FromMilliseconds(200);

    private static Mutex? _held;

    /// <summary>True when this instance is the only one on its data folder.</summary>
    /// <param name="relaunched">Started by another ARTimes (the elevated relaunch), which
    /// is closing.</param>
    public static bool Take(bool relaunched)
    {
        _held = Take(Name(DataFolder.Path), relaunched ? RelaunchWait : TimeSpan.Zero,
                     name => new Mutex(false, name), Thread.Sleep);
        return _held is not null;
    }

    /// <summary>The mutex, held; null when another instance still holds it after
    /// <paramref name="wait"/>.</summary>
    internal static Mutex? Take(string name, TimeSpan wait, Func<string, Mutex> open, Action<TimeSpan> pause)
    {
        var waited = Stopwatch.StartNew();
        while (true)
        {
            var left = wait - waited.Elapsed;
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            Mutex mutex;
            try
            {
                mutex = open(name);
            }
            catch (UnauthorizedAccessException)
            {
                // held by an ARTimes of another Windows account (the administrator's whose
                // password Windows asked, or the player's behind it): it cannot even be
                // opened, so it is asked for again until its owner has closed
                if (left == TimeSpan.Zero) return null;
                pause(left < RetryEvery ? left : RetryEvery);
                continue;
            }
            try
            {
                if (mutex.WaitOne(left)) return mutex;
            }
            catch (AbandonedMutexException)
            {
                // the previous instance ended without releasing it (a crash): it is ours now
                return mutex;
            }
            mutex.Dispose();
            return null;
        }
    }

    /// <summary>Brings the window of the ARTimes already open forward: false when it
    /// cannot be found (another Windows account, or not shown yet).</summary>
    public static bool ShowOther()
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            foreach (var other in Process.GetProcessesByName(self.ProcessName))
            {
                using (other)
                {
                    if (other.Id == self.Id || other.MainWindowHandle == IntPtr.Zero) continue;
                    if (IsIconic(other.MainWindowHandle)) ShowWindow(other.MainWindowHandle, SwRestore);
                    // still minimised: Windows lets an instance without the rights do
                    // nothing to an administrator's window, and the player is told instead
                    return SetForegroundWindow(other.MainWindowHandle) && !IsIconic(other.MainWindowHandle);
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return false;
    }

    // Local\: the Windows session, where an elevated instance runs too. The folder,
    // hashed: a mutex name allows no backslash.
    internal static string Name(string dataFolder)
    {
        string folder = System.IO.Path.GetFullPath(dataFolder).TrimEnd('\\', '/').ToUpperInvariant();
        return @"Local\ARTimes-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder)))[..32];
    }

    private const int SwRestore = 9;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);
}
