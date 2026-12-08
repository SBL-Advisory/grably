using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Grably.App.Recording;
using Grably.Core.Annotations;
using Grably.Core.Geometry;
using Grably.Core.Recording;

namespace Grably.Tests.App;

public class DrawingSurfaceTests
{
    private static readonly PixelRect Area = new(1000, 500, 200, 100);

    /// <summary>The surface's own picture (it is excluded from screenshots, so it is rendered directly).</summary>
    private static byte[] Render(DrawingSurface surface)
    {
        surface.RefreshNow();
        var content = (FrameworkElement)surface.Content;
        surface.Content = null; // render the view on its own: the window is never shown

        // At the PC's own scaling, as the view draws: one bitmap pixel per screen pixel.
        var dpi = VisualTreeHelper.GetDpi(content);
        var size = new Size(Area.Width / dpi.DpiScaleX, Area.Height / dpi.DpiScaleY);
        content.Measure(size);
        content.Arrange(new Rect(size));
        var bitmap = new RenderTargetBitmap(Area.Width, Area.Height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var pixels = new byte[Area.Width * Area.Height * 4];
        bitmap.CopyPixels(pixels, Area.Width * 4, 0);
        return pixels;
    }

    private static (byte B, byte G, byte R, byte A) At(byte[] pixels, int x, int y)
    {
        var i = ((y * Area.Width) + x) * 4;
        return (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]);
    }

    [Fact]
    public void It_shows_the_strokes_of_the_timeline_where_they_are_on_the_screen() => StaRunner.Run(() =>
    {
        var timeline = new DrawTimeline();
        var pen = timeline.Begin(DrawTool.Pen, new Rgba(0xFF, 0, 0), 10, new PixelPoint(1020, 550), TimeSpan.Zero);
        timeline.Extend(pen, new PixelPoint(1180, 550));
        timeline.End(pen, TimeSpan.Zero);
        var marker = timeline.Begin(DrawTool.Highlighter, new Rgba(0, 0, 0xFF), 20, new PixelPoint(1020, 520), TimeSpan.Zero);
        timeline.Extend(marker, new PixelPoint(1180, 520));
        var surface = new DrawingSurface(Area, timeline, () => TimeSpan.FromSeconds(1));

        var pixels = Render(surface);

        Assert.Equal((0, 0, 255, 255), At(pixels, 100, 50));     // on the pen line (screen y 550)
        var highlight = At(pixels, 100, 20);                       // on the highlighter: see-through blue
        Assert.InRange(highlight.A, 100, 130);
        Assert.True(highlight.B > 100 && highlight.R == 0);
        Assert.Equal(0, At(pixels, 100, 85).A);                    // nothing elsewhere
    });

    [Fact]
    public void Undo_and_clear_go_through_the_recording_clock_even_while_paused() => StaRunner.Run(() =>
    {
        var timeline = new DrawTimeline();
        var now = TimeSpan.FromSeconds(1);
        var surface = new DrawingSurface(Area, timeline, () => now);
        timeline.End(timeline.Begin(DrawTool.Rectangle, new Rgba(0, 0xFF, 0), 4, new PixelPoint(1010, 510), TimeSpan.Zero), TimeSpan.Zero);
        timeline.End(timeline.Begin(DrawTool.Arrow, new Rgba(0, 0xFF, 0), 4, new PixelPoint(1010, 510), TimeSpan.Zero), TimeSpan.Zero);

        surface.Undo();
        Assert.Single(timeline.At(TimeSpan.FromSeconds(2)));

        now = TimeSpan.FromSeconds(3); // paused here: the clock stands still at 3 s
        surface.Clear();
        Assert.Single(timeline.At(TimeSpan.FromSeconds(2.9)));      // frames before the pause keep it
        Assert.Empty(timeline.At(TimeSpan.FromSeconds(3)));          // every frame after the resume is clear
    });

    [Fact]
    public void Draw_mode_turns_on_and_off_once_each_and_says_so() => StaRunner.Run(() =>
    {
        var surface = new DrawingSurface(Area, new DrawTimeline(), () => TimeSpan.Zero);
        var changes = 0;
        surface.DrawingChanged += (_, _) => changes++;

        surface.SetDrawing(true);
        surface.SetDrawing(true);
        Assert.True(surface.IsDrawing);
        surface.SetDrawing(false);

        Assert.False(surface.IsDrawing);
        Assert.Equal(2, changes);
    });

    [Fact]
    public void Fading_is_set_on_the_timeline_and_remembered_for_the_next_surface() => StaRunner.Run(() =>
    {
        var first = new DrawTimeline();
        var surface = new DrawingSurface(Area, first, () => TimeSpan.Zero) { Fade = true };
        try
        {
            Assert.Equal(DrawingSurface.FadeAfter, first.FadeAfter);
            var next = new DrawTimeline();
            _ = new DrawingSurface(Area, next, () => TimeSpan.Zero);
            Assert.Equal(DrawingSurface.FadeAfter, next.FadeAfter);
        }
        finally
        {
            surface.Fade = false;
        }

        Assert.Null(first.FadeAfter);
    });
}