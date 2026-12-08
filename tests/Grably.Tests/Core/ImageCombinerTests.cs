using Grably.Core.Annotations;
using Grably.Core.Geometry;
using Grably.Core.Imaging;

namespace Grably.Tests.Core;

public class ImageCombinerTests
{
    private const int White = 0xFFFFFF;

    private static PixelBuffer Solid(int w, int h, int rgb)
    {
        var image = new PixelBuffer(w, h);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                image.SetRgb(x, y, rgb);
            }
        }

        return image;
    }

    [Fact]
    public void Vertical_stacks_with_gaps_and_centres_a_narrower_picture_without_enlarging_it()
    {
        var result = ImageCombiner.Combine([Solid(100, 50, 0xFF0000), Solid(40, 20, 0x0000FF)], new CombineOptions(CombineLayout.Vertical, Gap: 10));

        // 10 + 100 + 10 wide; 10 + 50 + 10 + 20 + 10 tall. The 40 x 20 sits at x 40 to 80.
        Assert.Equal((120, 100), (result.Width, result.Height));
        Assert.Equal(White, result.GetRgb(5, 5));       // the gap
        Assert.Equal(0xFF0000, result.GetRgb(60, 35));  // the first picture
        Assert.Equal(White, result.GetRgb(60, 65));     // between them
        Assert.Equal(White, result.GetRgb(39, 80));     // beside the narrow one
        Assert.Equal(0x0000FF, result.GetRgb(40, 70));
        Assert.Equal(0x0000FF, result.GetRgb(79, 89));
        Assert.Equal(White, result.GetRgb(80, 80));
    }

    [Fact]
    public void Horizontal_puts_pictures_side_by_side_centred_on_the_tallest()
    {
        var plan = ImageCombiner.Measure([new PixelSize(40, 80), new PixelSize(30, 40)], new CombineOptions(CombineLayout.Horizontal, Gap: 8));

        Assert.Equal((8 + 40 + 8 + 30 + 8, 8 + 80 + 8), (plan.Width, plan.Height));
        Assert.Equal(new PixelRect(8, 8, 40, 80), plan.Places[0]);
        Assert.Equal(new PixelRect(56, 28, 30, 40), plan.Places[1]);
    }

    [Fact]
    public void A_grid_of_five_has_three_columns_and_two_rows_of_equal_cells_with_pictures_centred()
    {
        var images = Enumerable.Range(0, 5).Select(i => Solid(30, 20, 0x111111 * (i + 1))).ToList();
        images[4] = Solid(10, 30, 0x555555); // portrait: the cells become 30 x 30

        var plan = ImageCombiner.Measure([.. images.Select(i => new PixelSize(i.Width, i.Height))], new CombineOptions(CombineLayout.Grid, Gap: 5));
        var result = ImageCombiner.Combine(images, new CombineOptions(CombineLayout.Grid, Gap: 5));

        Assert.Equal((5 + (3 * 35), 5 + (2 * 35)), (plan.Width, plan.Height));
        Assert.Equal(new PixelRect(5, 10, 30, 20), plan.Places[0]);                // landscape, centred vertically
        Assert.Equal(new PixelRect(5 + 35 + 10, 5 + 35, 10, 30), plan.Places[4]); // second row, second column
        Assert.Equal(0x555555, result.GetRgb(5 + 35 + 15, 5 + 35 + 15));
        Assert.Equal(White, result.GetRgb(5 + 70 + 10, 5 + 35 + 10));             // the empty sixth cell
    }

    [Theory]
    [InlineData(2, 2, 2)]
    [InlineData(9, 4, 1)] // more columns than pictures: one row
    [InlineData(0, 2, 2)] // automatic: about square
    [InlineData(-3, 2, 2)]
    public void Grid_columns_can_be_chosen(int columns, int expectedColumns, int expectedRows)
    {
        var plan = ImageCombiner.Measure([.. Enumerable.Repeat(new PixelSize(10, 10), 4)], new CombineOptions(CombineLayout.Grid, Gap: 0, Columns: columns));

        Assert.Equal((expectedColumns * 10, expectedRows * 10), (plan.Width, plan.Height));
    }

    [Theory]
    [InlineData(-5, 0)]
    [InlineData(10_000, CombineOptions.MaxGap)]
    public void The_gap_is_kept_in_range(int gap, int used)
    {
        var plan = ImageCombiner.Measure([new PixelSize(1, 1)], new CombineOptions(Gap: gap));

        Assert.Equal(1 + (2 * used), plan.Width);
    }

    [Fact]
    public void Too_long_a_side_is_refused_with_a_reason_before_any_pixels()
    {
        var error = Assert.Throws<ImageTooLargeException>(() => ImageCombiner.Measure([new PixelSize(1, 20_000), new PixelSize(1, 20_000)], new CombineOptions()));

        Assert.Contains("too large", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Parameter", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Too_many_pixels_are_refused_even_with_both_sides_allowed()
    {
        // 20,000 x 15,000 = 300 million pixels; each side is under the limit.
        Assert.Throws<ImageTooLargeException>(() => ImageCombiner.Measure([new PixelSize(9_990, 15_000), new PixelSize(9_990, 15_000)], new CombineOptions(CombineLayout.Horizontal, Gap: 0)));
    }

    [Fact]
    public void A_lower_pixel_limit_can_be_set_and_try_measure_does_not_throw()
    {
        PixelSize[] sizes = [new(1000, 1000), new(1000, 1000)];

        Assert.NotNull(ImageCombiner.TryMeasure(sizes, new CombineOptions(Gap: 0)));
        Assert.Null(ImageCombiner.TryMeasure(sizes, new CombineOptions(Gap: 0, PixelLimit: 1_999_999)));
        Assert.Throws<ImageTooLargeException>(() => ImageCombiner.Measure(sizes, new CombineOptions(Gap: 0, PixelLimit: 1_999_999)));
    }

    [Fact]
    public void Nothing_or_an_empty_picture_cannot_be_combined()
    {
        Assert.Throws<ArgumentException>(() => ImageCombiner.Measure([], new CombineOptions()));
        Assert.Throws<ArgumentException>(() => ImageCombiner.Measure([new PixelSize(0, 5)], new CombineOptions()));
    }

    [Fact]
    public void Pictures_are_loaded_one_at_a_time_and_a_changed_one_is_refused()
    {
        var plan = ImageCombiner.Measure([new PixelSize(2, 2), new PixelSize(2, 2)], new CombineOptions());
        var loaded = new List<int>();

        ImageCombiner.Combine(plan, i => { loaded.Add(i); return Solid(2, 2, 0); }, new CombineOptions());
        Assert.Equal([0, 1], loaded);

        Assert.Throws<InvalidDataException>(() => ImageCombiner.Combine(plan, i => Solid(3, 2, 0), new CombineOptions()));
    }

    [Fact]
    public void See_through_pixels_are_blended_over_the_background()
    {
        var half = new PixelBuffer(1, 1);
        half.Pixels[0] = 0; half.Pixels[1] = 0; half.Pixels[2] = 0; half.Pixels[3] = 128; // black at half alpha
        var clear = new PixelBuffer(1, 1); // fully transparent

        var result = ImageCombiner.Combine([half, clear], new CombineOptions(CombineLayout.Horizontal, Gap: 0));

        Assert.InRange(result.Pixels[0], 126, 128);  // half way to white
        Assert.Equal(255, result.Pixels[3]);
        Assert.Equal(White, result.GetRgb(1, 0));    // the background shows through
    }

    [Fact]
    public void One_picture_gets_only_its_margin()
    {
        var result = ImageCombiner.Combine([Solid(10, 10, 0xFF0000)], new CombineOptions(Gap: 4));

        Assert.Equal((18, 18), (result.Width, result.Height));
    }
}