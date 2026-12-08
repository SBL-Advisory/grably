using Grably.Core.Annotations;
using Grably.Core.Geometry;

namespace Grably.Core.Imaging;

/// <summary>How <see cref="ImageCombiner"/> places the pictures.</summary>
public enum CombineLayout
{
    /// <summary>One under another.</summary>
    Vertical,

    /// <summary>Side by side.</summary>
    Horizontal,

    /// <summary>Rows of equal cells, as square as the count allows.</summary>
    Grid,
}

/// <param name="Gap">Space between pictures and around them, in pixels (0 to <see cref="MaxGap"/>).</param>
/// <param name="Background">Straight (not premultiplied) colour behind the pictures; white unless set.</param>
/// <param name="Columns">Grid columns, or 0 for as many as make the grid about square.</param>
/// <param name="PixelLimit">The most pixels the result may have, at most <see cref="MaxPixels"/>.</param>
public sealed record CombineOptions(
    CombineLayout Layout = CombineLayout.Vertical, int Gap = 16, Rgba? Background = null, int Columns = 0, long PixelLimit = CombineOptions.MaxPixels)
{
    public const int MaxGap = 400;

    /// <summary>The largest picture made: beyond this the result would not fit in memory or open in most apps.</summary>
    public const long MaxPixels = 200_000_000;

    /// <summary>The longest side made, as long as the tallest scrolling capture the editor already handles.</summary>
    public const int MaxSide = 30_000;

    public Rgba BackgroundOrDefault => Background ?? new Rgba(0xFF, 0xFF, 0xFF);
}

/// <summary>Where each picture goes, and the size of the whole.</summary>
public sealed record CombinePlan(int Width, int Height, IReadOnlyList<PixelRect> Places);

/// <summary>The combined picture would be larger than <see cref="CombineOptions.MaxPixels"/> or <see cref="CombineOptions.MaxSide"/>.</summary>
public sealed class ImageTooLargeException(string message) : Exception(message);

/// <summary>
/// Joins several pictures into one (Combine images in the Library). Each keeps its own size, centred in its row,
/// column or cell, so nothing is enlarged and blurred. Pure: the inputs are not changed.
/// </summary>
public static class ImageCombiner
{
    /// <summary>Lays out pictures of <paramref name="sizes"/> without touching any pixels.</summary>
    /// <exception cref="ArgumentException">No pictures, or one with no pixels.</exception>
    /// <exception cref="ImageTooLargeException">The result would be over <see cref="CombineOptions.MaxPixels"/> or <see cref="CombineOptions.MaxSide"/>.</exception>
    public static CombinePlan Measure(IReadOnlyList<PixelSize> sizes, CombineOptions options) =>
        Layout(sizes, options, out var width, out var height)
            ?? throw new ImageTooLargeException(
                $"The combined picture would be {width:N0} x {height:N0} pixels, too large to make. Combine fewer pictures or choose another layout.");

    /// <summary>Like <see cref="Measure"/>, but null instead of an exception when the result would be too large.</summary>
    /// <exception cref="ArgumentException">No pictures, or one with no pixels.</exception>
    public static CombinePlan? TryMeasure(IReadOnlyList<PixelSize> sizes, CombineOptions options) => Layout(sizes, options, out _, out _);

    private static CombinePlan? Layout(IReadOnlyList<PixelSize> sizes, CombineOptions options, out long width, out long height)
    {
        if (sizes.Count == 0)
        {
            throw new ArgumentException("There are no pictures to combine.", nameof(sizes));
        }

        if (sizes.Any(s => s.Width <= 0 || s.Height <= 0))
        {
            throw new ArgumentException("A picture has no pixels.", nameof(sizes));
        }

        var gap = Math.Clamp(options.Gap, 0, CombineOptions.MaxGap);
        var columns = options.Layout switch
        {
            CombineLayout.Vertical => 1,
            CombineLayout.Horizontal => sizes.Count,
            _ => options.Columns > 0 ? Math.Min(options.Columns, sizes.Count) : (int)Math.Ceiling(Math.Sqrt(sizes.Count)),
        };
        var rows = (sizes.Count + columns - 1) / columns;

        // Each column is as wide as its widest picture and each row as tall as its tallest (one cell size in a grid).
        var columnWidths = new long[columns];
        var rowHeights = new long[rows];
        for (var i = 0; i < sizes.Count; i++)
        {
            columnWidths[i % columns] = Math.Max(columnWidths[i % columns], sizes[i].Width);
            rowHeights[i / columns] = Math.Max(rowHeights[i / columns], sizes[i].Height);
        }

        if (options.Layout == CombineLayout.Grid)
        {
            Array.Fill(columnWidths, columnWidths.Max());
            Array.Fill(rowHeights, rowHeights.Max());
        }

        width = columnWidths.Sum() + ((long)gap * (columns + 1));
        height = rowHeights.Sum() + ((long)gap * (rows + 1));
        if (width > CombineOptions.MaxSide || height > CombineOptions.MaxSide
            || width * height > Math.Min(options.PixelLimit, CombineOptions.MaxPixels))
        {
            return null;
        }

        var columnX = new long[columns];
        for (long c = 0, x = gap; c < columns; x += columnWidths[c] + gap, c++)
        {
            columnX[c] = x;
        }

        var rowY = new long[rows];
        for (long r = 0, y = gap; r < rows; y += rowHeights[r] + gap, r++)
        {
            rowY[r] = y;
        }

        var places = new PixelRect[sizes.Count];
        for (var i = 0; i < sizes.Count; i++)
        {
            var (row, column) = (i / columns, i % columns);
            places[i] = new PixelRect(
                (int)(columnX[column] + ((columnWidths[column] - sizes[i].Width) / 2)),
                (int)(rowY[row] + ((rowHeights[row] - sizes[i].Height) / 2)),
                sizes[i].Width,
                sizes[i].Height);
        }

        return new CombinePlan((int)width, (int)height, places);
    }

    /// <inheritdoc cref="Measure"/>
    public static PixelBuffer Combine(IReadOnlyList<PixelBuffer> images, CombineOptions options) =>
        Combine(Measure([.. images.Select(i => new PixelSize(i.Width, i.Height))], options), i => images[i], options);

    /// <summary>
    /// Draws the pictures where <paramref name="plan"/> puts them, asking <paramref name="load"/> for one at a time so
    /// only one source picture needs to be in memory.
    /// </summary>
    /// <exception cref="InvalidDataException">A picture is not the size it was measured at (its file changed).</exception>
    public static PixelBuffer Combine(CombinePlan plan, Func<int, PixelBuffer> load, CombineOptions options)
    {
        var result = new PixelBuffer(plan.Width, plan.Height);
        Fill(result, options.BackgroundOrDefault);
        for (var i = 0; i < plan.Places.Count; i++)
        {
            var place = plan.Places[i];
            var picture = load(i);
            if (picture.Width != place.Width || picture.Height != place.Height)
            {
                throw new InvalidDataException("A picture changed while it was being combined. Try again.");
            }

            Draw(result, picture, place.X, place.Y);
        }

        return result;
    }

    private static void Fill(PixelBuffer image, Rgba colour)
    {
        byte[] pixel = [colour.B, colour.G, colour.R, colour.A]; // BGRA, straight alpha like every PixelBuffer
        var row = new byte[image.Stride];
        for (var x = 0; x < image.Width; x++)
        {
            Buffer.BlockCopy(pixel, 0, row, x * 4, 4);
        }

        for (var y = 0; y < image.Height; y++)
        {
            Buffer.BlockCopy(row, 0, image.Pixels, y * image.Stride, image.Stride);
        }
    }

    private static bool Opaque(ReadOnlySpan<byte> row)
    {
        for (var i = 3; i < row.Length; i += 4)
        {
            if (row[i] != 255)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Draws <paramref name="picture"/> over the target: opaque pixels are copied, see-through ones blended.</summary>
    private static void Draw(PixelBuffer target, PixelBuffer picture, int x, int y)
    {
        var source = picture.Pixels;
        var pixels = target.Pixels;
        for (var row = 0; row < picture.Height; row++)
        {
            var from = row * picture.Stride;
            var to = ((y + row) * target.Stride) + (x * 4);
            if (Opaque(source.AsSpan(from, picture.Stride)))
            {
                Buffer.BlockCopy(source, from, pixels, to, picture.Stride); // screenshots: every row
                continue;
            }

            for (var i = 0; i < picture.Stride; i += 4)
            {
                var a = source[from + i + 3];
                if (a == 255)
                {
                    Buffer.BlockCopy(source, from + i, pixels, to + i, 4);
                }
                else if (a > 0)
                {
                    // Straight-alpha "over".
                    var under = pixels[to + i + 3] * (255 - a) / 255.0;
                    var outA = a + under;
                    for (var c = 0; c < 3; c++)
                    {
                        pixels[to + i + c] = (byte)Math.Round(((source[from + i + c] * a) + (pixels[to + i + c] * under)) / outA);
                    }

                    pixels[to + i + 3] = (byte)Math.Round(outA);
                }
            }
        }
    }
}