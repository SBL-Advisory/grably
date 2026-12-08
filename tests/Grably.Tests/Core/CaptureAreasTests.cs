using Grably.Core.Capture;
using Grably.Core.Geometry;
using Grably.Core.Settings;

namespace Grably.Tests.Core;

public class CaptureAreasTests
{
    private static readonly MonitorInfo Left = new(0, "L", new PixelRect(-1920, 0, 1920, 1080), new PixelRect(-1920, 0, 1920, 1032), 96, false);
    private static readonly MonitorInfo Main = new(1, "M", new PixelRect(0, 0, 3440, 1440), new PixelRect(0, 0, 3440, 1380), 120, true);
    private static readonly PixelRect Desktop = new(-1920, 0, 5360, 1440);
    private static readonly WindowInfo Dialog = new(2, "Dialog", 10, "app", "Dlg", new PixelRect(500, 400, 300, 200));

    [Theory]
    [InlineData("1280x720", 1280, 720)]
    [InlineData(" 800 X 600 ", 800, 600)]
    [InlineData("640×480", 640, 480)]
    [InlineData("320*240", 320, 240)]
    public void Sizes_are_read_in_the_usual_spellings(string text, int width, int height)
    {
        Assert.True(CaptureAreas.TryParseSize(text, out var size));
        Assert.Equal(new PixelSize(width, height), size);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("800")]
    [InlineData("0x600")]
    [InlineData("-5x600")]
    [InlineData("800x600x2")]
    [InlineData("20000x600")]
    [InlineData("8OOx600")]
    public void Anything_else_is_not_a_size(string? text) => Assert.False(CaptureAreas.TryParseSize(text, out _));

    [Fact]
    public void A_fixed_area_is_centred_on_the_pointer()
    {
        var area = CaptureAreas.FixedAt(new PixelSize(400, 300), new PixelPoint(1000, 700), Desktop);
        Assert.Equal(new PixelRect(800, 550, 400, 300), area);
    }

    [Fact]
    public void A_fixed_area_near_an_edge_stays_on_the_desktop_at_full_size()
    {
        var area = CaptureAreas.FixedAt(new PixelSize(400, 300), new PixelPoint(3430, 1430), Desktop);
        Assert.Equal(new PixelRect(3040, 1140, 400, 300), area);
    }

    [Fact]
    public void A_fixed_area_larger_than_the_desktop_is_cut_to_it()
    {
        var area = CaptureAreas.FixedAt(new PixelSize(9000, 2000), new PixelPoint(0, 0), Desktop);
        Assert.Equal(Desktop, area);
    }

    [Fact]
    public void The_last_area_is_repeated_on_the_same_monitors()
    {
        var layout = CaptureAreas.LayoutKey([Left, Main]);
        var area = new PixelRect(-100, 50, 640, 480);

        Assert.Equal(area, CaptureAreas.Repeatable(CaptureAreas.Format(area), layout, layout, Desktop));
    }

    [Fact]
    public void The_layout_does_not_depend_on_the_monitor_order() =>
        Assert.Equal(CaptureAreas.LayoutKey([Left, Main]), CaptureAreas.LayoutKey([Main, Left]));

    [Fact]
    public void The_last_area_is_not_repeated_after_the_monitors_changed()
    {
        var before = CaptureAreas.LayoutKey([Left, Main]);
        var after = CaptureAreas.LayoutKey([Main]);
        var area = new PixelRect(100, 50, 640, 480);

        Assert.Null(CaptureAreas.Repeatable(CaptureAreas.Format(area), before, after, Main.Bounds));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("nonsense")]
    [InlineData("3000,1000,1000,1000")] // reaches past the desktop
    public void Nothing_is_repeated_without_a_valid_area_on_the_desktop(string? saved)
    {
        var layout = CaptureAreas.LayoutKey([Left, Main]);
        Assert.Null(CaptureAreas.Repeatable(saved, layout, layout, Desktop));
    }

    [Fact]
    public void Fixed_size_selection_follows_the_pointer_and_a_click_takes_it()
    {
        var s = new RegionSelection(Desktop, [Left, Main], [Dialog], adjustBeforeCapture: false) { FixedSize = new PixelSize(200, 100) };

        s.MovePointer(new PixelPoint(650, 500)); // over the dialog: no window highlight, the fixed area instead
        Assert.Null(s.HoverWindow);
        Assert.Equal(new PixelRect(550, 450, 200, 100), s.HoverBounds);

        s.Press(new PixelPoint(650, 500));
        s.MovePointer(new PixelPoint(700, 520)); // a drag moves the area instead of drawing a new one
        Assert.Equal(SelectionPhase.Pressed, s.Phase);
        s.Release(new PixelPoint(700, 520));

        Assert.Equal(SelectionPhase.Done, s.Phase);
        Assert.Equal(new PixelRect(600, 470, 200, 100), s.Result);
        Assert.Equal(Dialog, s.SourceWindow); // the app under its centre
        Assert.Null(s.ClickedWindow); // not a window pick: a recording does not follow the dialog
    }

    [Fact]
    public void Fixed_size_selection_can_still_be_adjusted()
    {
        var s = new RegionSelection(Desktop, [Left, Main], [Dialog], adjustBeforeCapture: true) { FixedSize = new PixelSize(200, 100) };
        s.MovePointer(new PixelPoint(1000, 1000));
        s.Press(new PixelPoint(1000, 1000));
        s.Release(new PixelPoint(1000, 1000));

        Assert.Equal(SelectionPhase.Adjusting, s.Phase);
        s.Nudge(10, 0, resize: false);
        s.Confirm();
        Assert.Equal(new PixelRect(910, 950, 200, 100), s.Result);
    }

    [Fact]
    public void An_unreadable_fixed_size_in_the_settings_file_falls_back_to_the_default()
    {
        var settings = new AppSettings();
        settings.Screenshot.FixedSize = "big";
        settings.Normalize();
        Assert.Equal(ScreenshotSettings.DefaultFixedSize, settings.Screenshot.FixedSize);
    }

    [Fact]
    public void The_settings_window_never_overwrites_the_remembered_area()
    {
        var live = new AppSettings();
        var shown = live.Clone();
        var edited = live.Clone();
        edited.Screenshot.FixedSize = "640x480";
        live.Capture.LastArea = "1,2,3,4"; // remembered by a capture while the window was open

        var saved = live.WithChangesFrom(shown, edited);

        Assert.Equal("1,2,3,4", saved.Capture.LastArea);
        Assert.Equal("640x480", saved.Screenshot.FixedSize);
    }

    [Fact]
    public void A_small_image_is_shown_at_its_own_size_in_the_middle()
    {
        var (area, zoom) = CaptureAreas.FitCentred(new PixelSize(400, 300), new PixelRect(0, 0, 1920, 1040));
        Assert.Equal(1, zoom);
        Assert.Equal(new PixelRect(760, 370, 400, 300), area);
    }

    [Fact]
    public void A_large_image_is_shrunk_to_fit_but_keeps_its_shape()
    {
        var (area, zoom) = CaptureAreas.FitCentred(new PixelSize(3840, 2160), new PixelRect(-1920, 0, 1920, 1040));
        Assert.Equal(1040 * 0.8 / 2160, zoom, 6);
        Assert.Equal(832, area.Height);
        Assert.Equal(1479, area.Width);
        Assert.Equal(new PixelPoint(-960, 520), area.Center);
    }

    [Fact]
    public void The_new_capture_hotkeys_have_no_keys_by_default()
    {
        var defaults = AppSettings.DefaultHotkeys();
        Assert.True(defaults[Grably.Core.Hotkeys.HotkeyAction.RepeatLastArea].IsNone);
        Assert.True(defaults[Grably.Core.Hotkeys.HotkeyAction.CaptureFixedSize].IsNone);
        Assert.True(defaults[Grably.Core.Hotkeys.HotkeyAction.PickColour].IsNone);
        Assert.True(defaults[Grably.Core.Hotkeys.HotkeyAction.Measure].IsNone);
        Assert.True(defaults[Grably.Core.Hotkeys.HotkeyAction.CaptureAndPin].IsNone);
    }
}
