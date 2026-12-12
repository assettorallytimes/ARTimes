namespace ARTimes.Tests;

public class SingleInstanceTests
{
    private static string NewName() => SingleInstance.Name(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()));

    private static Mutex Open(string name) => new(false, name);

    [Fact]
    public void TheNameIsTheFoldersWhateverItsCaseOrLastSeparator()
    {
        string folder = Path.Combine(Path.GetTempPath(), "ARTimes");
        Assert.Equal(SingleInstance.Name(folder), SingleInstance.Name(folder.ToUpperInvariant() + Path.DirectorySeparatorChar));
        Assert.NotEqual(SingleInstance.Name(folder), SingleInstance.Name(folder + "2"));
    }

    [Fact]
    public void AFreeMutexIsTaken()
    {
        using var held = SingleInstance.Take(NewName(), TimeSpan.Zero, Open, _ => { });
        Assert.NotNull(held);
        held.ReleaseMutex();
    }

    [Fact]
    public void AMutexAnotherWindowsAccountHoldsIsNotAnError()
    {
        // opening it is refused: another instance, as for a mutex that is held
        int tries = 0;
        var held = SingleInstance.Take(NewName(), TimeSpan.Zero, _ =>
        {
            tries++;
            throw new UnauthorizedAccessException();
        }, _ => { });

        Assert.Null(held);
        Assert.Equal(1, tries);
    }

    [Fact]
    public void ARelaunchWaitsForTheOtherAccountsInstanceToClose()
    {
        // refused while the instance that relaunched this one is closing, then free
        int tries = 0;
        var pauses = new List<TimeSpan>();
        using var held = SingleInstance.Take(NewName(), TimeSpan.FromSeconds(30), name =>
        {
            if (++tries <= 2) throw new UnauthorizedAccessException();
            return Open(name);
        }, pauses.Add);

        Assert.NotNull(held);
        Assert.Equal(3, tries);
        Assert.Equal(2, pauses.Count);
        Assert.All(pauses, pause => Assert.InRange(pause, TimeSpan.FromMilliseconds(1), TimeSpan.FromSeconds(1)));
        held.ReleaseMutex();
    }
}
