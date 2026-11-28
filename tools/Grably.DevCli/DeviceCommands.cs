using System.Diagnostics;
using Grably.Platform.Recording;

namespace Grably.DevCli;

/// <summary>
/// grably-dev devices: lists the microphones, outputs and cameras, then opens each microphone and camera the way a
/// recording does and checks that sound and pictures arrive. With --hold-camera, a second process keeps the camera
/// open with exclusive control first (standing in for a call in a browser), and the camera must still work, shared.
/// </summary>
internal static class DeviceCommands
{
    private const string HoldingLine = "HOLDING";

    public static int Devices(string[] args)
    {
        if (OptionIndex(args, "--hold-camera-child") is { } child)
        {
            return HoldCamera(child < args.Length ? NullIfEmpty(args[child]) : null);
        }

        var failures = 0;
        var defaultMicrophone = AudioDevices.DefaultMicrophoneId();
        var microphones = AudioDevices.Microphones();
        foreach (var microphone in microphones)
        {
            Console.WriteLine($"INFO microphone {microphone.Name}{(microphone.Id == defaultMicrophone ? " (default)" : string.Empty)}");
        }

        foreach (var output in AudioDevices.Outputs())
        {
            Console.WriteLine($"INFO output {output.Name}");
        }

        var cameras = WebcamSource.ListAsync().GetAwaiter().GetResult();
        foreach (var camera in cameras)
        {
            Console.WriteLine($"INFO camera {camera.Name}");
        }

        if (microphones.Count == 0)
        {
            Console.WriteLine("SKIP no microphone is connected");
        }
        else
        {
            failures += CheckMicrophone(null, "the Windows default microphone");
            foreach (var microphone in microphones)
            {
                failures += CheckMicrophone(microphone.Id, microphone.Name);
            }

            failures += CheckMicrophone("{0.0.1.00000000}.{gone}", "a chosen microphone that is unplugged (falls back to the default)");
        }

        if (cameras.Count == 0)
        {
            Console.WriteLine("SKIP no camera is connected");
        }
        else if (args.Contains("--hold-camera"))
        {
            var wanted = OptionIndex(args, "--camera") is { } at && at < args.Length ? args[at] : null;
            var camera = wanted is null ? cameras[0]
                : cameras.FirstOrDefault(c => c.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase))
                    ?? throw new ArgumentException($"No camera name contains '{wanted}'.");
            failures += CheckHeldCamera(camera);
        }
        else
        {
            foreach (var camera in cameras)
            {
                failures += CheckCamera(camera.Id, camera.Name, expectShared: null);
            }
        }

        Console.WriteLine(failures == 0 ? "PASS devices: every microphone and camera works" : $"FAIL devices: {failures} check(s) failed");
        return failures == 0 ? 0 : 1;
    }

    /// <summary>Opens the microphone as the pre-record bar does and counts the sound packets in one second.</summary>
    private static int CheckMicrophone(string? id, string name)
    {
        try
        {
            var packets = 0;
            using var meter = new MicrophoneLevelMeter(id);
            meter.Level += (_, _) => Interlocked.Increment(ref packets);
            Thread.Sleep(1000);
            return Check(packets > 10, $"microphone {name}: {packets} packets in a second from {meter.DeviceName}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Check(false, $"microphone {name}: {AudioDevices.MicrophoneProblem(ex)} ({ex.GetType().Name}: {ex.Message})");
        }
    }

    /// <summary>Starts the camera as a recording does and waits up to 5 seconds for a picture.</summary>
    /// <param name="expectShared">True when another process holds the camera; null when it does not matter.</param>
    private static int CheckCamera(string id, string name, bool? expectShared)
    {
        try
        {
            var camera = WebcamSource.StartAsync(id).GetAwaiter().GetResult();
            try
            {
                var timer = Stopwatch.StartNew();
                while (camera.Latest is null && timer.Elapsed < TimeSpan.FromSeconds(5))
                {
                    Thread.Sleep(50);
                }

                var mode = camera.Shared ? "shared" : "exclusive";
                var failures = Check(camera.Latest is not null, camera.Latest is { } f
                    ? $"camera {name}: {f.Width}x{f.Height} picture after {timer.ElapsedMilliseconds} ms ({mode})"
                    : $"camera {name}: no picture within 5 s ({mode})");
                if (expectShared is { } shared)
                {
                    failures += Check(camera.Shared == shared, $"camera {name} is opened {mode}{(shared ? " while another app holds it" : string.Empty)}");
                }

                return failures;
            }
            finally
            {
                camera.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
        catch (WebcamUnavailableException ex)
        {
            var detail = ex.InnerException is { } inner ? $" ({inner.GetType().Name}: {inner.Message})" : string.Empty;
            return Check(false, $"camera {name}: {ex.Message}{detail}");
        }
    }

    /// <summary>Another process opens the camera first with exclusive control; this one must still get pictures.</summary>
    private static int CheckHeldCamera(AudioDevice camera)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            RedirectStandardOutput = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        info.ArgumentList.Add("devices");
        info.ArgumentList.Add("--hold-camera-child");
        info.ArgumentList.Add(camera.Id);
        using var holder = Process.Start(info)!;
        try
        {
            var line = holder.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
            if (line != HoldingLine)
            {
                return Check(false, $"a second process holds camera {camera.Name} ({line ?? "it exited"})");
            }

            Console.WriteLine($"INFO a second process holds camera {camera.Name} with exclusive control");
            return CheckCamera(camera.Id, camera.Name, expectShared: true);
        }
        finally
        {
            holder.StandardInput.Close(); // the holder lets go when its input closes
            if (!holder.WaitForExit(5000))
            {
                holder.Kill();
            }
        }
    }

    /// <summary>The child side of --hold-camera: open the camera, wait for a picture, say so, hold it until input closes.</summary>
    private static int HoldCamera(string? id)
    {
        var camera = WebcamSource.StartAsync(id).GetAwaiter().GetResult();
        try
        {
            var timer = Stopwatch.StartNew();
            while (camera.Latest is null && timer.Elapsed < TimeSpan.FromSeconds(5))
            {
                Thread.Sleep(50);
            }

            Console.WriteLine(camera.Shared || camera.Latest is null ? $"not holding: {(camera.Shared ? "opened shared" : "no picture")}" : HoldingLine);
            Console.Out.Flush();
            Console.In.ReadToEnd();
            return 0;
        }
        finally
        {
            camera.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static int Check(bool ok, string what)
    {
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
        return ok ? 0 : 1;
    }

    private static int? OptionIndex(string[] args, string name) => Array.IndexOf(args, name) is var at and >= 0 ? at + 1 : null;

    private static string? NullIfEmpty(string text) => text.Length == 0 ? null : text;
}
