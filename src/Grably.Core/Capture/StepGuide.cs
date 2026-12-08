using Grably.Core.Annotations;
using Grably.Core.Geometry;
using Grably.Core.Imaging;

namespace Grably.Core.Capture;

/// <summary>One step of a step capture: a picture of the area and where in it the click was.</summary>
public sealed record StepShot(PixelSize Size, PixelPoint Click);

/// <summary>Where each step goes in the guide and where its numbered marker sits.</summary>
public sealed record StepGuideLayout(CombinePlan Plan, CombineOptions Options, IReadOnlyList<PointD> Markers);

/// <summary>Lays out a step capture as one guide: the steps top to bottom (more columns when that would be too tall).</summary>
public static class StepGuide
{
    public const int MaxSteps = 50;

    /// <summary>Space between steps: wide enough that a marker at a step's edge does not touch the next one.</summary>
    public const int Gap = 24;

    /// <summary>
    /// The largest guide made: every step is held as raw pixels until the guide is built, and the guide itself is the
    /// same size again, so a step capture stays well under a gigabyte.
    /// </summary>
    public const long MaxPixels = 80_000_000;

    /// <exception cref="ArgumentException">No steps.</exception>
    /// <exception cref="ImageTooLargeException">The steps do not fit in one picture in any number of columns.</exception>
    public static StepGuideLayout Measure(IReadOnlyList<StepShot> steps) =>
        TryMeasure(steps) ?? throw new ImageTooLargeException($"{steps.Count} steps of this size do not fit in one guide. Take fewer steps or a smaller area.");

    /// <summary>Like <see cref="Measure"/>, but null when the steps do not fit.</summary>
    public static StepGuideLayout? TryMeasure(IReadOnlyList<StepShot> steps)
    {
        if (steps.Count == 0)
        {
            throw new ArgumentException("There are no steps.", nameof(steps));
        }

        var sizes = steps.Select(s => s.Size).ToList();
        for (var columns = 1; columns <= steps.Count; columns++)
        {
            // One column reads like a document; a long guide of large steps wraps into more columns.
            var options = new CombineOptions(CombineLayout.Grid, Gap, Columns: columns, PixelLimit: MaxPixels);
            if (ImageCombiner.TryMeasure(sizes, options) is { } plan)
            {
                var markers = steps.Select((s, i) => new PointD(
                    plan.Places[i].X + Math.Clamp(s.Click.X, 0, s.Size.Width - 1) + 0.5,
                    plan.Places[i].Y + Math.Clamp(s.Click.Y, 0, s.Size.Height - 1) + 0.5)).ToList();
                return new StepGuideLayout(plan, options, markers);
            }
        }

        return null;
    }

    /// <summary>
    /// How many steps of <paramref name="size"/> one guide can hold (at most <see cref="MaxSteps"/>; 0 when not even
    /// one fits).
    /// </summary>
    public static int Capacity(PixelSize size)
    {
        bool Fits(int count) => TryMeasure([.. Enumerable.Repeat(new StepShot(size, default), count)]) is not null;

        // Fitting only gets harder with more steps: search for the last count that fits.
        int low = 0, high = MaxSteps;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (Fits(middle))
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low;
    }

    /// <summary>The guide's annotations: a numbered step marker at each click, in the step tool's style.</summary>
    public static AnnotationDocument Document(StepGuideLayout layout, AnnotationStyle? style = null)
    {
        var document = AnnotationDocument.ForImage(layout.Plan.Width, layout.Plan.Height);
        for (var i = 0; i < layout.Markers.Count; i++)
        {
            document.Items.Add(new StepItem { Center = layout.Markers[i], Number = i + 1, Style = style ?? new AnnotationStyle() });
        }

        return document;
    }
}
