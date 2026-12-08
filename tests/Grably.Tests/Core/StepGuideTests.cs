using Grably.Core.Annotations;
using Grably.Core.Capture;
using Grably.Core.Geometry;
using Grably.Core.Imaging;

namespace Grably.Tests.Core;

public class StepGuideTests
{
    [Fact]
    public void Steps_go_top_to_bottom_with_a_marker_on_each_click()
    {
        var layout = StepGuide.Measure([new StepShot(new PixelSize(400, 300), new PixelPoint(10, 20)), new StepShot(new PixelSize(400, 300), new PixelPoint(399, 0))]);

        var gap = StepGuide.Gap;
        Assert.Equal((400 + (2 * gap), 600 + (3 * gap)), (layout.Plan.Width, layout.Plan.Height));
        Assert.Equal(new PointD(gap + 10.5, gap + 20.5), layout.Markers[0]);
        Assert.Equal(new PointD(gap + 399.5, gap + 300 + gap + 0.5), layout.Markers[1]);
    }

    [Fact]
    public void A_click_outside_its_picture_is_kept_on_its_edge()
    {
        var layout = StepGuide.Measure([new StepShot(new PixelSize(100, 50), new PixelPoint(-30, 500))]);

        Assert.Equal(new PointD(StepGuide.Gap + 0.5, StepGuide.Gap + 49.5), layout.Markers[0]);
    }

    [Fact]
    public void A_long_guide_of_large_steps_wraps_into_columns()
    {
        var size = new PixelSize(1280, 720);
        var count = StepGuide.Capacity(size);
        var steps = Enumerable.Repeat(new StepShot(size, new PixelPoint(5, 5)), count).ToList();

        var layout = StepGuide.Measure(steps);

        Assert.InRange(count, 30, StepGuide.MaxSteps);
        Assert.True(layout.Options.Columns > 1);
        Assert.True(layout.Plan.Height <= CombineOptions.MaxSide);
        Assert.True((long)layout.Plan.Width * layout.Plan.Height <= StepGuide.MaxPixels);
        Assert.Equal(count, layout.Markers.Count);
    }

    [Fact]
    public void Steps_too_large_in_any_arrangement_are_refused()
    {
        var steps = Enumerable.Repeat(new StepShot(new PixelSize(20_000, 20_000), new PixelPoint(0, 0)), 3).ToList();

        Assert.Throws<ImageTooLargeException>(() => StepGuide.Measure(steps));
        Assert.Throws<ArgumentException>(() => StepGuide.Measure([]));
    }

    [Fact]
    public void The_document_numbers_the_markers_in_order_in_the_given_style()
    {
        var layout = StepGuide.Measure([new StepShot(new PixelSize(50, 50), new PixelPoint(1, 1)), new StepShot(new PixelSize(50, 50), new PixelPoint(2, 2))]);
        var style = new AnnotationStyle { FontSize = 30 };

        var document = StepGuide.Document(layout, style);

        Assert.Equal((layout.Plan.Width, layout.Plan.Height), (document.Width, document.Height));
        var steps = document.Items.OfType<StepItem>().ToList();
        Assert.Equal([1, 2], steps.Select(s => s.Number));
        Assert.Equal(layout.Markers, steps.Select(s => s.Center));
        Assert.All(steps, s => Assert.Equal(style, s.Style));
        Assert.Equal(3, document.NextStepNumber());
    }
}