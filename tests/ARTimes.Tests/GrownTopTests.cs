using ARTimes.UI;
using Xunit;

namespace ARTimes.Tests;

public class GrownTopTests
{
    // A screen of 1080 pixels with a taskbar of 40 at the bottom.
    [Theory]
    [InlineData(400, 300, 700, 200)]   // room on both sides: centred where it was
    [InlineData(700, 300, 700, 340)]   // near the bottom: up until the buttons show
    [InlineData(50, 300, 700, 0)]      // near the top: the title bar stays
    [InlineData(400, 300, 1200, 0)]    // too tall: the title bar first
    [InlineData(200, 700, 300, 400)]   // smaller again: centred
    [InlineData(900, 300, 300, 740)]   // opened past the edge: brought back
    public void A_window_that_grows_stays_on_its_screen(int top, int before, int after, int expected)
        => Assert.Equal(expected, GrownTop.Of(top, before, after, 0, 1040));

    [Fact]
    public void A_screen_above_the_main_one_has_its_own_bounds()
    {
        Assert.Equal(-1080, GrownTop.Of(-1000, 300, 900, -1080, -40));
        Assert.Equal(-740, GrownTop.Of(-400, 300, 700, -1080, -40));
    }
}
