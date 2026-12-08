using System.Windows;
using Grably.App.Shell;
using Grably.Core.Capture;
using Grably.Core.Imaging;
using Grably.Core.Settings;
using Microsoft.Extensions.Logging;

namespace Grably.App.Capture;

/// <summary>
/// The colour picker and the ruler: the capture overlay used to read the screen, with nothing saved. Results go to the
/// clipboard. Colours are not logged (they come from the screen's content), only how many were picked.
/// </summary>
public sealed class ScreenToolsService(
    ScreenshotService screenshots, SettingsStore settings, UserNotifications notifications, ILogger<ScreenToolsService> logger)
{
    public const string PickHint = "Click to copy a colour. Shift+click picks more. Esc ends.";

    public const string MeasureHint = "Point at something to measure it, or drag an area. Enter copies the size. Esc ends.";

    /// <summary>Freezes the screen; each click picks a colour, and the picked colours are copied as one per line.</summary>
    public Task PickColourAsync() => screenshots.RunExclusiveAsync(async () =>
    {
        var (selection, image, desktop) = await screenshots.RunOverlayAsync(SelectionPurpose.PickColour, PickHint);
        if (selection.Picks.Count == 0)
        {
            return;
        }

        var colours = selection.Picks.Select(p => image.GetRgb(p.X - desktop.X, p.Y - desktop.Y)).ToList();
        var format = settings.Current.Screenshot.ColourFormat;
        var text = string.Join(Environment.NewLine, colours.Select(c => ColourFormats.Format(c, format)));
        logger.LogInformation("Picked {Count} colour(s)", colours.Count);
        RememberColours(colours);
        if (Copy(text))
        {
            notifications.Show(colours.Count == 1 ? "Colour copied" : $"{colours.Count} colours copied"); // not the values: tray messages can reach the log
        }
    });

    /// <summary>Freezes the screen for the ruler; Enter copies the measured size.</summary>
    public Task MeasureAsync() => screenshots.RunExclusiveAsync(async () =>
    {
        var (selection, _, _) = await screenshots.RunOverlayAsync(SelectionPurpose.Measure, MeasureHint);
        if (selection.Result is { } area)
        {
            var text = $"{area.Width} × {area.Height}";
            if (Copy(text))
            {
                notifications.Show($"Copied the size {text}");
            }
        }
    });

    /// <summary>A recent colour from the tray menu, copied again in the chosen format.</summary>
    public void CopyRecent(int rgb)
    {
        var text = ColourFormats.Format(rgb, settings.Current.Screenshot.ColourFormat);
        RememberColours([rgb]);
        if (Copy(text))
        {
            notifications.Show("Colour copied");
        }
    }

    private bool Copy(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            notifications.Show("The clipboard is busy. Try again.");
            return false;
        }
    }

    private void RememberColours(IEnumerable<int> colours)
    {
        var current = settings.Current;
        var recent = current.Capture.RecentColours;
        foreach (var colour in colours)
        {
            recent = ColourFormats.Remember(recent, colour);
        }

        current.Capture.RecentColours = recent;
        try
        {
            settings.Save(current);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not remember the picked colours");
        }
    }
}
