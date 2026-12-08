using Grably.Core.Capture;
using Grably.Core.Settings;
using Microsoft.Extensions.Logging;

namespace Grably.App.Capture;

/// <summary>Names new screenshots and recordings from the user's patterns, keeping the running number for {n}.</summary>
public sealed class CaptureFileNames(SettingsStore settings, ILogger<CaptureFileNames> logger)
{
    /// <summary>A free path in <paramref name="folder"/> for a file named by <paramref name="pattern"/>.</summary>
    public string NewPath(string folder, string? pattern, NameContext context, string extension)
    {
        if (CaptureNaming.UsesNumber(pattern))
        {
            context = context with { Number = TakeNumber() };
        }

        return CaptureNaming.UniquePath(folder, CaptureNaming.Format(pattern, context), extension);
    }

    private int TakeNumber()
    {
        var current = settings.Current;
        var number = current.Capture.NextNumber;
        current.Capture.NextNumber = number + 1;
        try
        {
            settings.Save(current);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not save the next file number");
        }

        return number;
    }
}