using Grably.Core.Recording;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Grably.Platform.Recording;

public sealed record AudioDevice(string Id, string Name);

/// <summary>The audio devices recording can use.</summary>
public static class AudioDevices
{
    /// <summary>What the pre-record bar says when Windows privacy settings keep Grably from the microphone.</summary>
    public const string MicrophoneAccessMessage =
        "Grably may not use the microphone. In Windows Settings, open Privacy & security > Microphone and allow desktop apps to use it.";

    /// <summary>Active microphones and other inputs.</summary>
    public static IReadOnlyList<AudioDevice> Microphones() => List(DataFlow.Capture);

    /// <summary>Active outputs (speakers, headphones), whose sound can be recorded.</summary>
    public static IReadOnlyList<AudioDevice> Outputs() => List(DataFlow.Render);

    /// <summary>The Windows default microphone's id, or null when there is none (or the audio service is not running).</summary>
    public static string? DefaultMicrophoneId()
    {
        try
        {
            using var devices = new MMDeviceEnumerator();
            return DefaultId(devices, DataFlow.Capture);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    /// <summary>A sentence for the user saying why the microphone could not be opened.</summary>
    public static string MicrophoneProblem(Exception error) => error switch
    {
        UnauthorizedAccessException => MicrophoneAccessMessage,
        NoMicrophoneException => "No microphone is connected.",
        _ => "The microphone could not be opened. Another app may be using it in exclusive mode, or its driver failed.",
    };

    /// <summary>
    /// The microphone to open (see <see cref="DeviceChoice.Resolve"/>): the chosen one while connected, otherwise the
    /// Windows default. Opened by id with <c>WithDevice</c>, never with NAudio's stream routing, whose recorder can only
    /// be built asynchronously (its synchronous <c>Build()</c> always throws).
    /// </summary>
    /// <exception cref="NoMicrophoneException">No microphone is connected.</exception>
    internal static MMDevice Microphone(MMDeviceEnumerator devices, string? chosenId)
    {
        var connected = devices.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).Select(d => d.ID).ToList();
        var id = DeviceChoice.Resolve(chosenId, connected, DefaultId(devices, DataFlow.Capture)) ?? throw new NoMicrophoneException();
        return devices.GetDevice(id);
    }

    /// <summary>The default device for this direction, or null when Windows has none.</summary>
    internal static string? DefaultId(MMDeviceEnumerator devices, DataFlow flow) =>
        devices.HasDefaultAudioEndpoint(flow, Role.Console) ? devices.GetDefaultAudioEndpoint(flow, Role.Console).ID : null;

    private static List<AudioDevice> List(DataFlow flow)
    {
        try
        {
            using var devices = new MMDeviceEnumerator();
            return devices.EnumerateAudioEndPoints(flow, DeviceState.Active).Select(d => new AudioDevice(d.ID, d.FriendlyName)).ToList();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return []; // the audio service is not running
        }
    }
}

/// <summary>No microphone is connected (or all of them are disabled).</summary>
public sealed class NoMicrophoneException() : Exception("No microphone is connected.");

/// <summary>
/// The microphone's live level for the pre-record bar, from a short-lived capture stream (an input's peak meter
/// only moves while something is capturing). Raises <see cref="Level"/> (0 to 1) on the capture thread.
/// </summary>
public sealed class MicrophoneLevelMeter : IDisposable
{
    private readonly WasapiRecorder _recorder;

    /// <param name="deviceId">The chosen microphone, or null for the Windows default.</param>
    /// <exception cref="NoMicrophoneException">No microphone is connected.</exception>
    /// <exception cref="UnauthorizedAccessException">Windows privacy settings keep desktop apps from the microphone.</exception>
    public MicrophoneLevelMeter(string? deviceId)
    {
        using var devices = new MMDeviceEnumerator();
        var device = AudioDevices.Microphone(devices, deviceId);
        DeviceName = device.FriendlyName;
        _recorder = new WasapiRecorderBuilder().WithSharedMode().WithFormat(AudioTrackFormat.WaveFormat).WithDevice(device).Build();
        _recorder.DataAvailable += OnData;
        _recorder.StartRecording();
    }

    public event EventHandler<float>? Level;

    /// <summary>The microphone being measured.</summary>
    public string DeviceName { get; }

    public void Dispose()
    {
        _recorder.DataAvailable -= OnData;
        try
        {
            _recorder.StopRecording();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // Device gone.
        }

        _recorder.Dispose();
    }

    private void OnData(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition)
    {
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(buffer);
        var peak = 0f;
        foreach (var sample in samples)
        {
            peak = Math.Max(peak, Math.Abs(sample));
        }

        Level?.Invoke(this, (flags & AudioClientBufferFlags.Silent) != 0 ? 0 : Math.Min(1, peak));
    }
}
