using Grably.Core.Capture;
using Grably.Core.Geometry;
using Grably.Core.Imaging;
using Grably.Core.Settings;

namespace Grably.Tests.Core;

public class ColourAndRulerTests
{
    private static readonly MonitorInfo Monitor = new(0, "M", new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1040), 96, true);
    private static readonly WindowInfo Dialog = new(2, "Dialog", 10, "app", "Dlg", new PixelRect(500, 400, 300, 200));

    private static RegionSelection Create(SelectionPurpose purpose) =>
        new(Monitor.Bounds, [Monitor], [Dialog], adjustBeforeCapture: false) { Purpose = purpose };

    [Theory]
    [InlineData(0x1A2B3C, ColourFormat.Hex, "#1A2B3C")]
    [InlineData(0x1A2B3C, ColourFormat.Rgb, "rgb(26, 43, 60)")]
    [InlineData(0x1A2B3C, ColourFormat.Hsl, "hsl(210, 40%, 17%)")]
    [InlineData(0xFFFFFF, ColourFormat.Hsl, "hsl(0, 0%, 100%)")]
    [InlineData(0x000000, ColourFormat.Hex, "#000000")]
    [InlineData(0xFF0000, ColourFormat.Hsl, "hsl(0, 100%, 50%)")]
    [InlineData(0x00FF00, ColourFormat.Hsl, "hsl(120, 100%, 50%)")]
    [InlineData(0xF38120, ColourFormat.Hsl, "hsl(28, 90%, 54%)")]
    public void Colours_are_written_in_each_format(int rgb, ColourFormat format, string expected) =>
        Assert.Equal(expected, ColourFormats.Format(rgb, format));

    [Fact]
    public void Recent_colours_put_the_newest_first_without_repeats()
    {
        var recent = ColourFormats.Remember(["#000001", "#000002", "#000003"], 0x000002);
        Assert.Equal(["#000002", "#000001", "#000003"], recent);
    }

    [Fact]
    public void Recent_colours_keep_eight_and_drop_unreadable_entries()
    {
        var saved = Enumerable.Range(1, 10).Select(i => ColourFormats.Hex(i)).Prepend("nonsense").Append("#12345").ToList();
        var recent = ColourFormats.Remember(saved, 0x000000);

        Assert.Equal(ColourFormats.RecentCount, recent.Count);
        Assert.Equal("#000000", recent[0]); // black is a colour like any other
        Assert.Equal("#000001", recent[1]);
    }

    [Fact]
    public void A_hand_edited_settings_file_gets_clean_recent_colours()
    {
        var settings = new AppSettings();
        settings.Capture.RecentColours = ["#abcdef", "red", "#ABCDEF", "000000"];
        settings.Normalize();
        Assert.Equal(["#ABCDEF", "#000000"], settings.Capture.RecentColours);
    }

    [Fact]
    public void Edges_are_found_around_a_flat_area()
    {
        // A 20x10 white image with a 6x4 grey box at (5,3).
        var image = new PixelBuffer(20, 10);
        for (var y = 0; y < 10; y++)
        {
            for (var x = 0; x < 20; x++)
            {
                image.SetRgb(x, y, x is >= 5 and < 11 && y is >= 3 and < 7 ? 0x808080 : 0xFFFFFF);
            }
        }

        var inside = EdgeFinder.Find(image, 7, 4);
        Assert.Equal(new EdgeSpans(2, 1, 3, 2), inside);
        Assert.Equal(6, inside.Width);
        Assert.Equal(4, inside.Height);

        var outside = EdgeFinder.Find(image, 0, 0); // stops at the image edge and at the box's column
        Assert.Equal(20, outside.Width);
        Assert.Equal(10, outside.Height);
    }

    [Fact]
    public void Edges_allow_slight_colour_noise()
    {
        var image = new PixelBuffer(10, 1);
        for (var x = 0; x < 10; x++)
        {
            image.SetRgb(x, 0, x < 7 ? 0x808080 + (x % 2 == 0 ? 0x050505 : 0) : 0x000000);
        }

        Assert.Equal(7, EdgeFinder.Find(image, 0, 0).Width);
        Assert.Equal(default, EdgeFinder.Find(image, 50, 0)); // outside the image
    }

    [Fact]
    public void A_click_picks_a_colour_and_ends()
    {
        var s = Create(SelectionPurpose.PickColour);
        s.MovePointer(new PixelPoint(600, 500)); // over the dialog: no window highlight while picking
        Assert.Null(s.HoverBounds);

        s.Press(new PixelPoint(600, 500));
        s.MovePointer(new PixelPoint(620, 520)); // no drag while picking
        s.Release(new PixelPoint(620, 520));

        Assert.Equal(SelectionPhase.Done, s.Phase);
        Assert.Equal([new PixelPoint(620, 520)], s.Picks);
        Assert.Equal(new PixelRect(620, 520, 1, 1), s.Result);
    }

    [Fact]
    public void Shift_click_keeps_picking_until_a_plain_click_or_Esc()
    {
        var s = Create(SelectionPurpose.PickColour);
        s.Press(new PixelPoint(10, 10));
        s.Release(new PixelPoint(10, 10), keepGoing: true);
        Assert.Equal(SelectionPhase.Pointing, s.Phase);
        s.Press(new PixelPoint(20, 20));
        s.Release(new PixelPoint(20, 20), keepGoing: true);
        s.Cancel();

        Assert.Equal(SelectionPhase.Done, s.Phase);
        Assert.Equal([new PixelPoint(10, 10), new PixelPoint(20, 20)], s.Picks); // Esc keeps what was picked
    }

    [Fact]
    public void Measuring_keeps_the_dragged_area_until_Enter()
    {
        var s = Create(SelectionPurpose.Measure);
        Assert.True(s.AdjustBeforeCapture);

        s.Press(new PixelPoint(100, 100));
        s.MovePointer(new PixelPoint(299, 149));
        s.Release(new PixelPoint(299, 149));
        Assert.Equal(SelectionPhase.Adjusting, s.Phase);

        s.Confirm();
        Assert.Equal(new PixelRect(100, 100, 200, 50), s.Result);
    }

    [Fact]
    public void A_click_while_measuring_does_not_pick_a_window()
    {
        var s = Create(SelectionPurpose.Measure);
        s.MovePointer(new PixelPoint(600, 500));
        Assert.Null(s.HoverWindow);

        s.Press(new PixelPoint(600, 500));
        s.Release(new PixelPoint(600, 500));
        Assert.Equal(SelectionPhase.Pointing, s.Phase);
        Assert.Null(s.Selection);
    }
}
