using System.Globalization;
using Grably.Core.Geometry;

namespace Grably.Core.Capture;

/// <summary>Repeating the last area and fixed-size areas: the pure parts, in physical pixels.</summary>
public static class CaptureAreas
{
    /// <summary>The sizes offered everywhere a fixed size can be chosen, before the user's own size.</summary>
    public static IReadOnlyList<PixelSize> Presets { get; } = [new(1280, 720), new(1920, 1080)];

    /// <summary>The largest side a fixed size may have; larger values are typing mistakes.</summary>
    public const int MaxSide = 16384;

    /// <summary>Reads "1280x720" (also with ×, X, * or spaces). False for anything else, zero or too large.</summary>
    public static bool TryParseSize(string? text, out PixelSize size)
    {
        size = default;
        var parts = text?.Replace('×', 'x').Replace('X', 'x').Replace('*', 'x')
            .Split('x', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts is not { Length: 2 }
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var width)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var height)
            || width is < 1 or > MaxSide || height is < 1 or > MaxSide)
        {
            return false;
        }

        size = new PixelSize(width, height);
        return true;
    }

    /// <summary>"1280 × 720", as menus show a size.</summary>
    public static string Describe(PixelSize size) => $"{size.Width} × {size.Height}";

    /// <summary>
    /// Names the monitor layout (every monitor's bounds), so a remembered area is only repeated on the same layout:
    /// after a monitor is unplugged or rearranged the same pixels show something else.
    /// </summary>
    public static string LayoutKey(IEnumerable<MonitorInfo> monitors) =>
        string.Join(';', monitors.Select(m => m.Bounds).OrderBy(b => b.X).ThenBy(b => b.Y)
            .Select(b => string.Create(CultureInfo.InvariantCulture, $"{b.X},{b.Y},{b.Width},{b.Height}")));

    /// <summary>How an area is remembered in the settings: "x,y,w,h".</summary>
    public static string Format(PixelRect area) =>
        string.Create(CultureInfo.InvariantCulture, $"{area.X},{area.Y},{area.Width},{area.Height}");

    /// <summary>
    /// The remembered area if it can be taken again now: it was saved on this monitor layout and still lies entirely
    /// on the desktop. Null means pick an area instead.
    /// </summary>
    public static PixelRect? Repeatable(string? lastArea, string? lastLayout, string currentLayout, PixelRect desktop) =>
        lastLayout == currentLayout && PixelRect.TryParse(lastArea, out var area) && desktop.Contains(area) ? area : null;

    /// <summary>
    /// Where an image goes when it is shown in the middle of <paramref name="workArea"/>: at its own size, or shrunk
    /// (never enlarged) to take at most 80 % of it. Returns the area and the zoom (1 or less).
    /// </summary>
    public static (PixelRect Area, double Zoom) FitCentred(PixelSize size, PixelRect workArea)
    {
        var zoom = Math.Min(1, Math.Min(workArea.Width * 0.8 / size.Width, workArea.Height * 0.8 / size.Height));
        var width = Math.Max(1, (int)Math.Round(size.Width * zoom));
        var height = Math.Max(1, (int)Math.Round(size.Height * zoom));
        return (new PixelRect(workArea.Center.X - (width / 2), workArea.Center.Y - (height / 2), width, height), zoom);
    }

    /// <summary>
    /// A <paramref name="size"/> area centred on <paramref name="centre"/>, moved to stay on the desktop and cut to
    /// it when it is larger than the desktop.
    /// </summary>
    public static PixelRect FixedAt(PixelSize size, PixelPoint centre, PixelRect desktop) =>
        new PixelRect(centre.X - (size.Width / 2), centre.Y - (size.Height / 2), size.Width, size.Height)
            .MoveInside(desktop).Intersect(desktop);
}
