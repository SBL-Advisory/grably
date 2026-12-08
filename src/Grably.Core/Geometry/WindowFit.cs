namespace Grably.Core.Geometry;

/// <summary>Where an app window opens: centred on one monitor's work area and never larger than it.</summary>
public static class WindowFit
{
    /// <summary>The share of the work area a window may take at most when it opens, so its edges and title bar show.</summary>
    public const double MaxShare = 0.9;

    /// <summary>
    /// The window's rectangle in physical pixels: the wanted size (in device-independent units at
    /// <paramref name="scale"/>, raised to the minimum) but no more than <see cref="MaxShare"/> of the work area,
    /// centred on it. A minimum larger than the work area gives way, so the window always fits.
    /// </summary>
    public static PixelRect Centered(PixelRect workArea, double scale, double width, double height, double minWidth = 0, double minHeight = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);
        var w = Size(width, minWidth, workArea.Width);
        var h = Size(height, minHeight, workArea.Height);
        return new PixelRect(workArea.X + ((workArea.Width - w) / 2), workArea.Y + ((workArea.Height - h) / 2), w, h);

        int Size(double wanted, double minimum, int available)
        {
            var size = Math.Max(double.IsFinite(wanted) ? wanted : 0, double.IsFinite(minimum) ? minimum : 0) * scale;
            return Math.Max(1, (int)Math.Round(Math.Min(size, available * MaxShare)));
        }
    }
}
