using ARTimes.UI;

namespace ARTimes.Tests;

public class WheelAmountTests
{
    private const double End = 1000;

    [Theory]
    [InlineData(-120, 548)]   // one notch down: as WPF
    [InlineData(120, 452)]
    [InlineData(-240, 596)]   // a fast wheel: two notches in one turn
    [InlineData(-10, 504)]    // a touchpad
    public void The_page_moves_as_much_as_the_wheel_turned(int delta, double expected)
        => Assert.Equal(expected, new WheelAmount().Offset(500, End, delta, 1));

    [Theory]
    [InlineData(1)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public void Small_turns_add_up_to_a_notch_on_whole_pixels(double scale)
    {
        var amount = new WheelAmount();
        double offset = 480;
        for (int i = 0; i < 120; i++)
        {
            offset = amount.Offset(offset, End, -1, scale);
            Assert.Equal(Math.Round(offset * scale), offset * scale, 6);
        }
        Assert.Equal(528, offset, 6);
    }

    [Fact]
    public void The_page_stops_at_both_ends_and_leaves_them_at_once()
    {
        var amount = new WheelAmount();
        Assert.Equal(0, amount.Offset(10, End, 1200, 1));
        Assert.Equal(4, amount.Offset(0, End, -10, 1));
        Assert.Equal(End + 0.3, amount.Offset(990, End + 0.3, -1200, 1));   // an end between two pixels
        Assert.Equal(0, amount.Offset(0, 0, -10, 1));                        // nothing to scroll
    }

    [Fact]
    public void A_list_by_items_moves_once_per_notch()
    {
        var amount = new WheelAmount();
        Assert.True(amount.WholeNotch(-120));
        Assert.True(amount.WholeNotch(120));
        Assert.Equal(2, Enumerable.Range(0, 24).Count(_ => amount.WholeNotch(-10)));
        Assert.False(amount.WholeNotch(-110));
        Assert.False(amount.WholeNotch(10));   // back: the 110 are forgotten
        Assert.False(amount.WholeNotch(-110));
    }
}
