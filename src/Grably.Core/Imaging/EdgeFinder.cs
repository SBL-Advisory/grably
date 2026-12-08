namespace Grably.Core.Imaging;

/// <summary>How far the same colour reaches from a point in each direction (the ruler's guide lines).</summary>
/// <param name="Left">Pixels to the left that still match (0 when the next pixel differs or is the image edge).</param>
public readonly record struct EdgeSpans(int Left, int Up, int Right, int Down)
{
    /// <summary>The width of the run through the point, the point included.</summary>
    public int Width => Left + Right + 1;

    /// <summary>The height of the run through the point, the point included.</summary>
    public int Height => Up + Down + 1;
}

/// <summary>
/// Finds the nearest edges around a point: walks left, up, right and down while each channel stays within
/// <c>tolerance</c> of the starting pixel, so a button or a column can be measured by pointing inside it.
/// </summary>
public static class EdgeFinder
{
    /// <summary>The default tolerance per channel: anti-aliasing and gradients still count as the same area.</summary>
    public const int DefaultTolerance = 12;

    /// <param name="maxReach">Stop after this many pixels in each direction, so a huge flat area stays fast.</param>
    public static EdgeSpans Find(PixelBuffer image, int x, int y, int tolerance = DefaultTolerance, int maxReach = 4096)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (x < 0 || y < 0 || x >= image.Width || y >= image.Height)
        {
            return default;
        }

        var start = image.GetRgb(x, y);
        return new EdgeSpans(
            Walk(image, x, y, -1, 0, start, tolerance, maxReach),
            Walk(image, x, y, 0, -1, start, tolerance, maxReach),
            Walk(image, x, y, 1, 0, start, tolerance, maxReach),
            Walk(image, x, y, 0, 1, start, tolerance, maxReach));
    }

    private static int Walk(PixelBuffer image, int x, int y, int dx, int dy, int start, int tolerance, int maxReach)
    {
        var steps = 0;
        while (steps < maxReach)
        {
            x += dx;
            y += dy;
            if (x < 0 || y < 0 || x >= image.Width || y >= image.Height || !Similar(image.GetRgb(x, y), start, tolerance))
            {
                break;
            }

            steps++;
        }

        return steps;
    }

    private static bool Similar(int a, int b, int tolerance) =>
        Math.Abs(((a >> 16) & 0xFF) - ((b >> 16) & 0xFF)) <= tolerance
        && Math.Abs(((a >> 8) & 0xFF) - ((b >> 8) & 0xFF)) <= tolerance
        && Math.Abs((a & 0xFF) - (b & 0xFF)) <= tolerance;
}
