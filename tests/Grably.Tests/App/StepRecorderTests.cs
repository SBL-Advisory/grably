using Grably.App.Capture;
using Grably.Core.Capture;
using Grably.Core.Geometry;
using Grably.Core.Imaging;

namespace Grably.Tests.App;

public class StepRecorderTests
{
    private static readonly PixelRect Area = new(100, 200, 300, 150);

    private static readonly (TimeSpan, PixelSize) NoDoubleClick = (TimeSpan.Zero, new PixelSize(0, 0));

    private static StepRecorder Recorder(Func<PixelPoint, bool>? ignore = null, Func<PixelRect, PixelBuffer>? grab = null, (TimeSpan, PixelSize)? doubleClick = null) =>
        new(Area, ignore, grab ?? (a => new PixelBuffer(a.Width, a.Height)), doubleClick ?? NoDoubleClick);

    [Fact]
    public void A_double_click_is_one_step()
    {
        using var recorder = Recorder(doubleClick: (TimeSpan.FromMilliseconds(500), new PixelSize(4, 4)));

        recorder.Click(new PixelPoint(150, 250), 1_000);
        recorder.Click(new PixelPoint(151, 251), 1_200);  // the second click of a double-click
        recorder.Click(new PixelPoint(151, 251), 1_400);  // a triple-click too
        recorder.Click(new PixelPoint(150, 250), 2_000);  // later: a new step
        recorder.Click(new PixelPoint(200, 250), 2_100);  // soon but elsewhere: a new step

        Assert.Equal(3, recorder.Count);
    }

    [Fact]
    public void A_click_inside_the_area_is_a_step_with_its_point_in_the_picture()
    {
        using var recorder = Recorder();
        var counts = new List<int>();
        recorder.StepsChanged += counts.Add;

        recorder.Click(new PixelPoint(110, 220));
        recorder.Click(new PixelPoint(399, 349));

        Assert.Equal([new PixelPoint(10, 20), new PixelPoint(299, 149)], recorder.Steps.Select(s => s.Click));
        Assert.All(recorder.Steps, s => Assert.Equal((300, 150), (s.Image.Width, s.Image.Height)));
        Assert.Equal([1, 2], counts);
    }

    [Fact]
    public void Clicks_outside_the_area_or_on_the_panel_are_not_steps()
    {
        using var recorder = Recorder(ignore: p => p.X < 120);

        recorder.Click(new PixelPoint(99, 220));   // left of the area
        recorder.Click(new PixelPoint(400, 220));  // right edge is outside
        recorder.Click(new PixelPoint(110, 220));  // on the panel

        Assert.Equal(0, recorder.Count);
    }

    [Fact]
    public void Undo_forgets_the_last_step_and_stop_takes_no_more()
    {
        using var recorder = Recorder();
        recorder.Click(new PixelPoint(110, 210));
        recorder.Click(new PixelPoint(120, 210));

        recorder.UndoLast();
        Assert.Equal([new PixelPoint(10, 10)], recorder.Steps.Select(s => s.Click));

        recorder.Stop();
        recorder.Click(new PixelPoint(130, 210));
        Assert.Equal(1, recorder.Count);
        recorder.UndoLast();
        recorder.UndoLast(); // nothing left: no error
        Assert.Equal(0, recorder.Count);
    }

    [Fact]
    public void A_picture_that_cannot_be_taken_is_reported_and_skipped()
    {
        Exception? failed = null;
        using var recorder = Recorder(grab: _ => throw new InvalidOperationException("locked"));
        recorder.StepFailed += ex => failed = ex;

        recorder.Click(new PixelPoint(110, 220));

        Assert.Equal(0, recorder.Count);
        Assert.IsType<InvalidOperationException>(failed);
    }

    [Fact]
    public void It_stops_taking_steps_when_the_guide_is_full()
    {
        using var recorder = Recorder();
        for (var i = 0; i < StepGuide.MaxSteps + 5; i++)
        {
            recorder.Click(new PixelPoint(110, 220));
        }

        Assert.Equal(StepGuide.MaxSteps, recorder.Count);
        Assert.True(recorder.IsFull);
    }

    [Theory]
    [InlineData(300, 150)]
    [InlineData(1920, 1080)]
    [InlineData(3840, 2160)]
    [InlineData(29_000, 2_000)]
    public void The_capacity_is_the_most_steps_one_guide_can_hold(int width, int height)
    {
        var capacity = StepRecorder.Capacity(new PixelRect(0, 0, width, height));
        StepShot Shot() => new(new PixelSize(width, height), default);

        Assert.InRange(capacity, 1, StepGuide.MaxSteps);
        Assert.Equal(0, StepRecorder.Capacity(new PixelRect(0, 0, 29_000, 6_000))); // too large for one step
        _ = StepGuide.Measure([.. Enumerable.Repeat(Shot(), capacity)]);
        if (capacity < StepGuide.MaxSteps)
        {
            Assert.Throws<ImageTooLargeException>(() => StepGuide.Measure([.. Enumerable.Repeat(Shot(), capacity + 1)]));
        }
    }
}