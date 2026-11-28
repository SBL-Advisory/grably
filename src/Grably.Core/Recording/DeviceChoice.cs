namespace Grably.Core.Recording;

/// <summary>Decisions about which microphone or camera to use, kept free of devices so they can be tested.</summary>
public static class DeviceChoice
{
    /// <summary>
    /// The device to open: the chosen one while it is connected, otherwise the Windows default, otherwise any connected
    /// device. Null only when nothing is connected. A chosen device that was unplugged falls back instead of failing.
    /// </summary>
    /// <param name="chosenId">The device picked in Grably, or null for the Windows default.</param>
    /// <param name="connectedIds">The devices that are connected and enabled now.</param>
    /// <param name="defaultId">The Windows default device, or null when Windows has none.</param>
    public static string? Resolve(string? chosenId, IReadOnlyCollection<string> connectedIds, string? defaultId)
    {
        if (chosenId is not null && connectedIds.Contains(chosenId))
        {
            return chosenId;
        }

        if (defaultId is not null)
        {
            return defaultId;
        }

        return connectedIds.FirstOrDefault();
    }

    /// <summary>
    /// What to save for a pre-record switch. A switch that Grably turned off because the device failed is not the
    /// user's choice: the saved value stays as it was, so the device is tried again next time.
    /// </summary>
    public static bool Remembered(bool saved, bool chosen, bool turnedOffByFailure) => turnedOffByFailure ? saved : chosen;
}
