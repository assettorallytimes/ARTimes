namespace ARTimes.Tests;

public class DataFolderTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "artimes-datafolder");
    private static readonly string ProgramFiles = Path.Combine(Root, "Program Files");
    private static readonly string InProgramFiles = Path.Combine(ProgramFiles, "ARTimes");
    private static readonly string OnDesktop = Path.Combine(Root, "Desktop", "ARTimes");
    private static readonly string Fallback = Path.Combine(Root, "LocalAppData", "ARTimes");
    private static readonly string[] Protected = [ProgramFiles, ""];

    // Program Files can be written only elevated; any other folder always.
    private static Func<string, bool> Writable(bool elevated)
        => folder => elevated || !DataFolder.IsInside(folder, ProgramFiles);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProgramFilesGivesTheSameFolderWithOrWithoutTheRights(bool elevated)
        => Assert.Equal(Fallback,
            DataFolder.Choose(InProgramFiles, Fallback, null, elevated, Protected, Writable(elevated)));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFolderOnlyAnAdministratorWritesKeepsTheFallbackInUse(bool elevated)
    {
        // C:\Tools, made by an administrator: the player's instance writes in the
        // fallback, and an instance started elevated directly finds it there
        string tools = Path.Combine(Root, "Tools", "ARTimes");
        Func<string, bool> writable = folder => elevated || folder != tools;
        Assert.Equal(Fallback,
            DataFolder.Choose(tools, Fallback, null, elevated, Protected, writable, folder => folder == Fallback));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWritableFolderKeepsTheFilesBesideTheExe(bool elevated)
        => Assert.Equal(OnDesktop,
            DataFolder.Choose(OnDesktop, Fallback, null, elevated, Protected, Writable(elevated)));

    [Fact]
    public void AnUnwritableFolderFallsBack()
        => Assert.Equal(Fallback, DataFolder.Choose(OnDesktop, Fallback, null, false, Protected, _ => false));

    [Fact]
    public void TheRelaunchKeepsTheFolderItWasGiven()
        => Assert.Equal(Fallback,
            DataFolder.Choose(InProgramFiles, OnDesktop, Fallback, true, [], Writable(true)));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("relative\\folder")]
    public void AnUnusablePassedFolderIsIgnored(string passed)
        => Assert.Equal(OnDesktop, DataFolder.Choose(OnDesktop, Fallback, passed, true, Protected, Writable(true)));

    [Fact]
    public void InsideMatchesWholeFolderNamesOnly()
    {
        Assert.True(DataFolder.IsInside(ProgramFiles, ProgramFiles));
        Assert.True(DataFolder.IsInside(InProgramFiles, ProgramFiles.ToUpperInvariant()));
        Assert.False(DataFolder.IsInside(ProgramFiles + " (x86)", ProgramFiles));
        Assert.False(DataFolder.IsInside(OnDesktop, ""));
    }
}
