using Grably.Core.Geometry;

namespace Grably.Tests.Core;

public class WindowFitTests
{
    private static readonly PixelRect Small = new(-1920, 0, 1920, 1032); // a 100 % monitor left of the main one

    [Fact]
    public void A_window_that_fits_keeps_its_size_scaled_and_is_centred()
    {
        var bounds = WindowFit.Centered(new PixelRect(0, 0, 3440, 1380), 1.25, 1200, 800);

        Assert.Equal(new PixelRect(970, 190, 1500, 1000), bounds);
    }

    [Fact]
    public void A_window_too_big_for_the_monitor_is_shrunk_to_fit_inside_it()
    {
        // An editor sized for a 3440 px wide picture, opened on a 1920 x 1032 monitor.
        var bounds = WindowFit.Centered(Small, 1.0, 3560, 1670);

        Assert.True(Small.Contains(bounds));
        Assert.Equal(new PixelRect(-1824, 51, 1728, 929), bounds);
    }

    [Fact]
    public void The_minimum_size_raises_a_small_window_but_gives_way_to_a_small_screen()
    {
        Assert.Equal(new PixelSize(760, 480), WindowFit.Centered(Small, 1.0, 300, 200, 760, 480).Size);

        var tiny = new PixelRect(0, 0, 1280, 680);
        var bounds = WindowFit.Centered(tiny, 1.5, 300, 200, 760, 480);
        Assert.True(tiny.Contains(bounds));
        Assert.Equal(new PixelSize(1140, 612), bounds.Size);
    }

    [Fact]
    public void An_unset_size_falls_back_to_the_minimum()
    {
        Assert.Equal(new PixelSize(760, 480), WindowFit.Centered(Small, 1.0, double.NaN, double.NaN, 760, 480).Size);
    }
}
