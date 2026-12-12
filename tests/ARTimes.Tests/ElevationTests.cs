namespace ARTimes.Tests;

public class ElevationTests
{
    [Fact]
    public void PlainStartOpensNothingInParticular()
        => Assert.Equal(new Elevation.Launch(false, null), Elevation.Parse([]));

    [Fact]
    public void RelaunchOpensLiveAndCarriesTheAccount()
        => Assert.Equal(new Elevation.Launch(true, "S-1-5-21-1-2-3-1001"),
            Elevation.Parse(["--live", "--from-user", "S-1-5-21-1-2-3-1001"]));

    [Fact]
    public void AccountWithoutValueIsIgnored()
        => Assert.Equal(new Elevation.Launch(true, null), Elevation.Parse(["--live", "--from-user"]));

    [Fact]
    public void UnknownArgumentsAreIgnored()
        => Assert.Equal(new Elevation.Launch(false, null), Elevation.Parse(["--other", "x"]));

    [Fact]
    public void LaunchStaysOnHomeAndCarriesTheLaunchOn()
        => Assert.Equal(new Elevation.Launch(false, "S-1-5-21-1-2-3-1001", ResumeLaunch: true),
            Elevation.Parse(["--launch", "--from-user", "S-1-5-21-1-2-3-1001"]));

    [Fact]
    public void LiveAloneDoesNotCarryALaunchOn()
        => Assert.False(Elevation.Parse(["--live"]).ResumeLaunch);

    [Theory]
    [InlineData(false, null)]
    [InlineData(false, "S-1-5-21-1-2-3-1001")]
    [InlineData(true, null)]
    [InlineData(true, "S-1-5-21-1-2-3-1001")]
    public void ArgumentsReadBackAsTheyWereWritten(bool launch, string? user)
        => Assert.Equal(new Elevation.Launch(!launch, user, launch), Elevation.Parse(Elevation.Arguments(launch, user)));

    [Fact]
    public void RelaunchCarriesTheDataFolder()
    {
        const string folder = @"C:\Users\Driver\AppData\Local\ARTimes";
        var launch = Elevation.Parse(Elevation.Arguments(true, "S-1-5-21-1-2-3-1001", folder));
        Assert.Equal(new Elevation.Launch(false, "S-1-5-21-1-2-3-1001", true, folder), launch);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("S-1-5-21-1-2-3-1001")]
    public void TheRestartAfterAnUpdateKeepsTheFolderAndTheAccount(string? user)
        => Assert.Equal(new Elevation.Launch(false, user, false, @"D:\ARTimes"),
            Elevation.Parse(Elevation.UpdatedArguments(@"D:\ARTimes", user)));

    [Fact]
    public void DataFolderWithoutValueIsIgnored()
        => Assert.Null(Elevation.Parse(["--live", "--data-folder"]).DataFolder);
}
