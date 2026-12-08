using Grably.Core.Annotations;
using Grably.Core.Geometry;
using Grably.Core.Recording;

namespace Grably.Tests.Core;

public class DrawTimelineTests
{
    private static readonly Rgba Red = new(0xFF, 0, 0);

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void A_pen_stroke_shows_from_when_it_started_with_every_point()
    {
        var timeline = new DrawTimeline();
        var id = timeline.Begin(DrawTool.Pen, Red, 6, new PixelPoint(10, 10), S(1));
        timeline.Extend(id, new PixelPoint(20, 15));
        timeline.Extend(id, new PixelPoint(20, 15)); // the same point again is not kept twice
        timeline.Extend(id, new PixelPoint(30, 40));
        timeline.End(id, S(2));

        Assert.Empty(timeline.At(S(0.5)));
        var stroke = Assert.Single(timeline.At(S(5)));
        Assert.Equal([new PixelPoint(10, 10), new PixelPoint(20, 15), new PixelPoint(30, 40)], stroke.Points);
        Assert.Equal((DrawTool.Pen, Red, 6.0, 1.0), (stroke.Tool, stroke.Colour, stroke.Thickness, stroke.Opacity));
    }

    [Theory]
    [InlineData(DrawTool.Arrow)]
    [InlineData(DrawTool.Rectangle)]
    public void An_arrow_or_rectangle_keeps_only_its_start_and_end(DrawTool tool)
    {
        var timeline = new DrawTimeline();
        var id = timeline.Begin(tool, Red, 4, new PixelPoint(0, 0), S(0));
        timeline.Extend(id, new PixelPoint(5, 5));
        timeline.Extend(id, new PixelPoint(50, 30));

        Assert.Equal([new PixelPoint(0, 0), new PixelPoint(50, 30)], Assert.Single(timeline.At(S(1))).Points);
    }

    [Fact]
    public void With_a_fade_a_finished_stroke_goes_after_its_time_but_one_being_drawn_stays()
    {
        var timeline = new DrawTimeline(fadeAfter: S(3));
        var done = timeline.Begin(DrawTool.Pen, Red, 4, new PixelPoint(0, 0), S(0));
        timeline.End(done, S(1));
        timeline.Begin(DrawTool.Pen, Red, 4, new PixelPoint(9, 9), S(1)); // never ended

        Assert.Equal(1.0, timeline.At(S(3.9))[0].Opacity);
        Assert.InRange(timeline.At(S(4.25))[0].Opacity, 0.45, 0.55);       // half way through the fade
        var later = Assert.Single(timeline.At(S(10)));
        Assert.Equal(new PixelPoint(9, 9), later.Points[0]);
        Assert.True(timeline.AnyVisible(S(10)));
    }

    [Fact]
    public void Undo_and_clear_take_strokes_away_from_then_on_but_earlier_frames_keep_them()
    {
        var timeline = new DrawTimeline();
        var first = timeline.Begin(DrawTool.Pen, Red, 4, new PixelPoint(0, 0), S(0));
        timeline.End(first, S(1));
        var second = timeline.Begin(DrawTool.Rectangle, Red, 4, new PixelPoint(5, 5), S(2));
        timeline.End(second, S(3));

        Assert.True(timeline.UndoLast(S(4)));
        Assert.Equal(2, timeline.At(S(3.5)).Count);
        Assert.Equal(DrawTool.Pen, Assert.Single(timeline.At(S(4.5))).Tool);

        timeline.Clear(S(6));
        Assert.Single(timeline.At(S(5)));
        Assert.Empty(timeline.At(S(6)));
        Assert.False(timeline.AnyVisible(S(7)));
        Assert.False(timeline.UndoLast(S(7)));
    }

    [Fact]
    public void Turning_fading_off_keeps_faded_strokes_gone_and_keeps_the_rest()
    {
        var timeline = new DrawTimeline(fadeAfter: S(1));
        var faded = timeline.Begin(DrawTool.Pen, Red, 4, new PixelPoint(0, 0), S(0));
        timeline.End(faded, S(0.5));
        var recent = timeline.Begin(DrawTool.Arrow, Red, 4, new PixelPoint(5, 5), S(9.5));
        timeline.End(recent, S(9.8));
        Assert.True(timeline.ChangesAfter(S(10)));

        timeline.SetFade(null, S(10));

        Assert.Null(timeline.FadeAfter);
        Assert.Equal(DrawTool.Arrow, Assert.Single(timeline.At(S(20))).Tool); // the faded one does not come back
        Assert.False(timeline.ChangesAfter(S(10)));
    }

    [Fact]
    public void Turning_fading_on_fades_finished_strokes_from_then_not_at_once()
    {
        var timeline = new DrawTimeline();
        var old = timeline.Begin(DrawTool.Pen, Red, 4, new PixelPoint(0, 0), S(0));
        timeline.End(old, S(1));
        var version = timeline.Version;

        timeline.SetFade(S(3), S(20));

        Assert.True(timeline.Version > version);
        Assert.Single(timeline.At(S(22.9)));                 // still there: its fade starts 3 s after fading was turned on
        Assert.Empty(timeline.At(S(23) + DrawTimeline.FadeDuration));
    }

    [Fact]
    public void Undo_skips_strokes_already_faded()
    {
        var timeline = new DrawTimeline(fadeAfter: S(1));
        var old = timeline.Begin(DrawTool.Pen, Red, 4, new PixelPoint(0, 0), S(0));
        timeline.End(old, S(0.5));

        Assert.False(timeline.UndoLast(S(10)));
    }

    [Fact]
    public void A_very_long_stroke_is_thinned_and_keeps_its_last_point()
    {
        var timeline = new DrawTimeline();
        var id = timeline.Begin(DrawTool.Pen, Red, 4, new PixelPoint(0, 0), S(0));
        for (var i = 1; i <= DrawTimeline.MaxPointsPerStroke * 3; i++)
        {
            timeline.Extend(id, new PixelPoint(i, i % 7));
        }

        var points = Assert.Single(timeline.At(S(1))).Points;
        Assert.InRange(points.Count, 2, DrawTimeline.MaxPointsPerStroke);
        Assert.Equal(new PixelPoint(DrawTimeline.MaxPointsPerStroke * 3, (DrawTimeline.MaxPointsPerStroke * 3) % 7), points[^1]);
        Assert.Equal(new PixelPoint(0, 0), points[0]);
    }

    [Fact]
    public void The_version_moves_with_every_change_and_the_oldest_strokes_go_past_the_limit()
    {
        var timeline = new DrawTimeline();
        var before = timeline.Version;
        for (var i = 0; i < DrawTimeline.MaxStrokes + 10; i++)
        {
            timeline.End(timeline.Begin(DrawTool.Pen, Red, 4, new PixelPoint(i, 0), S(0)), S(0));
        }

        Assert.True(timeline.Version > before);
        var strokes = timeline.At(S(1));
        Assert.Equal(DrawTimeline.MaxStrokes, strokes.Count);
        Assert.Equal(10, strokes[0].Points[0].X);
    }

    [Fact]
    public async Task Drawing_and_reading_at_once_is_safe()
    {
        var timeline = new DrawTimeline(fadeAfter: S(1));
        var reader = Task.Run(() =>
        {
            for (var i = 0; i < 2000; i++)
            {
                _ = timeline.At(S(i / 100.0));
            }
        }, TestContext.Current.CancellationToken);
        for (var i = 0; i < 2000; i++)
        {
            var id = timeline.Begin(DrawTool.Highlighter, Red, 18, new PixelPoint(i, i), S(i / 100.0));
            timeline.Extend(id, new PixelPoint(i + 1, i));
            timeline.End(id, S(i / 100.0));
        }

        await reader;
    }
}