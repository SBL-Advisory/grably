using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Grably.Core;
using Grably.Core.Recording;
using Grably.Platform.Recording;
using Microsoft.Extensions.Logging;
using static Grably.DevCli.RecordingCommands;

namespace Grably.DevCli;

/// <summary>
/// grably-dev stream-test: streams the test pattern, with a flash and a beep at the same moments, to a local RTMP
/// listener (a second bundled ffmpeg writing what it receives to a file), then checks what arrived and the local copy.
/// </summary>
internal static class StreamCommands
{
    /// <summary>A made-up key: it must never appear in anything logged.</summary>
    private const string TestKey = "grably-test-key-7f3a9c";

    internal const int TestKbps = 3000;

    public static int StreamTest(string[] args)
    {
        if (OptionValue(args, "--url") is { } url)
        {
            return RealStream(url, OptionValue(args, "--key") ?? throw new ArgumentException("--url needs --key."), args);
        }

        var seconds = double.Parse(OptionValue(args, "--seconds") ?? "10", CultureInfo.InvariantCulture);
        var drop = args.Contains("--drop");
        var keepLocal = !args.Contains("--no-local");
        if (drop && seconds < 14)
        {
            seconds = 14; // room to drop, reconnect and stream on
        }

        var paths = AppPaths.FromEnvironment();
        var ffmpeg = FfmpegLocator.Find();
        var work = Path.Combine(Path.GetTempPath(), $"grably-stream-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);
        var port = FreePort();
        var target = new StreamTarget($"rtmp://127.0.0.1:{port}/live", TestKey, TestKbps, keepLocal);
        var received = Path.Combine(work, "received.mkv");
        var listener = Listen(ffmpeg, port, received);
        var failures = 0;
        try
        {
            Thread.Sleep(1000); // let the listener bind
            TimeSpan[] signals = [TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(seconds - 1.5)];
            var logger = new CapturingLogger();
            var states = new List<StreamState>();
            var recorder = ScreenRecorder.StartAsync(
                new RecorderOptions
                {
                    PatternSize = (1280, 720),
                    FrameRate = 30,
                    Ffmpeg = ffmpeg,
                    SessionsFolder = paths.SessionsFolder,
                    TestSignals = signals,
                    Stream = target,
                },
                new EncoderProbe(ffmpeg, logger),
                logger).GetAwaiter().GetResult();
            recorder.StreamStateChanged += (_, state) =>
            {
                lock (states)
                {
                    states.Add(state);
                }
            };

            string? reconnected = null;
            if (drop)
            {
                // Halfway, the server goes away for a few seconds, then a new one listens on the same address.
                Wait(recorder, TimeSpan.FromSeconds(seconds / 2) - TimeSpan.FromSeconds(2));
                listener.Kill(entireProcessTree: true);
                listener.WaitForExit();
                Console.WriteLine($"INFO the server went away at {recorder.Elapsed.TotalSeconds:0.0} s");
                failures += Check(WaitFor(() => recorder.StreamState == StreamState.Reconnecting, TimeSpan.FromSeconds(8)), $"the stream noticed and is reconnecting ({recorder.StreamState})");
                Thread.Sleep(2000);
                reconnected = Path.Combine(work, "reconnected.mkv");
                listener = Listen(ffmpeg, port, reconnected);
                Console.WriteLine($"INFO a server listens again at {recorder.Elapsed.TotalSeconds:0.0} s");
                failures += Check(WaitFor(() => recorder.StreamState == StreamState.Live, TimeSpan.FromSeconds(12)), $"the stream reconnected and is live again ({recorder.StreamState})");
                seconds = Math.Max(seconds, Math.Ceiling(recorder.Elapsed.TotalSeconds) + 5); // stream on for a while after reconnecting
            }

            Wait(recorder, TimeSpan.FromSeconds(seconds));
            Console.WriteLine($"INFO stream {recorder.StreamState}");
            var result = recorder.StopAsync().GetAwaiter().GetResult();
            if (!listener.WaitForExit(15_000))
            {
                Console.WriteLine("INFO the listener did not finish by itself; stopping it");
                listener.Kill(entireProcessTree: true);
                listener.WaitForExit();
            }

            lock (states)
            {
                Console.WriteLine($"INFO states: {string.Join(" -> ", states)}");
                failures += Check(states.Contains(StreamState.Live), "the stream went live");
            }

            failures += Check(result.Succeeded, $"the recorder stopped cleanly{(result.Error is null ? "" : $": {result.Error}")}");
            failures += CheckReceived(ffmpeg, drop ? reconnected! : received, drop ? null : seconds, drop ? [] : signals);

            if (keepLocal)
            {
                var local = Path.Combine(work, "local.mp4");
                var saveError = ScreenRecorder.SaveAsMp4Async(ffmpeg, result.Session, result.SessionFolder, local).GetAwaiter().GetResult();
                failures += Check(saveError is null, $"the local copy saves as an MP4{(saveError is null ? "" : $": {saveError}")}");
                if (saveError is null)
                {
                    var probe = Probe(ffmpeg, local);
                    failures += Check(Math.Abs(probe.Duration - seconds) <= 0.3, $"the local copy lasts {probe.Duration:0.000} s, the whole stream ({seconds} s), with no gap{(drop ? " despite the drop" : "")}");
                    failures += Check(probe.AudioCodec == "aac", $"the local copy has its sound ({probe.AudioCodec ?? "none"})");
                }
            }
            else
            {
                failures += Check(!File.Exists(result.VideoFile), "no local copy was written");
            }

            var leaked = logger.Lines.Concat(result.Error is null ? [] : [result.Error]).Where(l => l.Contains(TestKey, StringComparison.Ordinal)).ToList();
            failures += Check(leaked.Count == 0, $"the stream key is in none of the {logger.Lines.Count} log lines{(leaked.Count == 0 ? "" : $": {leaked[0]}")}");
            Directory.Delete(result.SessionFolder, recursive: true);
        }
        finally
        {
            if (!listener.HasExited)
            {
                listener.Kill(entireProcessTree: true);
            }

            listener.Dispose();
            if (args.Contains("--keep"))
            {
                Console.WriteLine($"INFO kept {work}");
            }
            else
            {
                try
                {
                    Directory.Delete(work, recursive: true);
                }
                catch (IOException)
                {
                }
            }
        }

        Console.WriteLine(failures == 0 ? "PASS stream-test" : $"FAIL stream-test: {failures} check(s) failed");
        return failures == 0 ? 0 : 1;
    }

    /// <summary>What the server received: H.264 and AAC, two-second keyframes, the bitrate, the length, and sync.</summary>
    /// <param name="seconds">The expected length, or null when only part of the stream reached this server.</param>
    internal static int CheckReceived(string ffmpeg, string file, double? seconds, IReadOnlyList<TimeSpan> signals)
    {
        if (!File.Exists(file) || new FileInfo(file).Length == 0)
        {
            return Check(false, "the server received the stream");
        }

        var probe = Probe(ffmpeg, file);
        Console.WriteLine($"INFO received {probe.Codec} {probe.Width}x{probe.Height} at {probe.FrameRate:0.##} fps, {probe.Duration:0.000} s, sound {probe.AudioCodec ?? "none"}");
        var failures = Check(probe.Codec == "h264", $"the stream is H.264 ({probe.Codec})");
        failures += Check(probe.AudioCodec == "aac", $"the stream has AAC sound ({probe.AudioCodec ?? "none"})");
        failures += seconds is { } length
            ? Check(Math.Abs(probe.Duration - length) <= 0.6, $"the stream lasts {probe.Duration:0.000} s (sent {length} s)")
            : Check(probe.Duration >= 3, $"the server received {probe.Duration:0.000} s of the stream");

        var keyframes = ProbeLines(ffmpeg, ["-select_streams", "v:0", "-skip_frame", "nokey", "-show_entries", "frame=pts_time", "-of", "csv=p=0", file])
            .Select(l => double.Parse(l, CultureInfo.InvariantCulture)).ToList();
        var gaps = keyframes.Zip(keyframes.Skip(1), (a, b) => b - a).ToList();
        failures += Check(gaps.Count > 0 && gaps.All(g => Math.Abs(g - 2) <= 0.1), $"a keyframe every 2 s ({string.Join(", ", gaps.Select(g => g.ToString("0.00", CultureInfo.InvariantCulture)))})");

        var bytes = ProbeLines(ffmpeg, ["-select_streams", "v:0", "-show_entries", "packet=size", "-of", "csv=p=0", file]).Sum(l => long.Parse(l, CultureInfo.InvariantCulture));
        var kbps = bytes * 8 / 1000.0 / Math.Max(0.1, probe.Duration);
        failures += Check(kbps <= TestKbps * 1.3, $"video at {kbps:0} kb/s, within the {TestKbps} kb/s asked for");

        if (signals.Count > 0)
        {
            var flashes = Onsets(RunForLog(ffmpeg, ["-i", file, "-vf", "showinfo", "-an", "-f", "null", "-"]));
            var beeps = BeepOnsets(RunForLog(ffmpeg, ["-i", file, "-af", "silencedetect=n=-30dB:d=0.05", "-vn", "-f", "null", "-"]))
                .Where(b => b < probe.Duration - 0.1).ToList();
            Console.WriteLine($"INFO flashes at {string.Join(", ", flashes.Select(f => $"{f:0.000}"))} s; beeps at {string.Join(", ", beeps.Select(b => $"{b:0.000}"))} s");
            failures += Check(flashes.Count == signals.Count && beeps.Count == signals.Count, $"{signals.Count} flashes and {signals.Count} beeps arrived ({flashes.Count}, {beeps.Count})");
            for (var i = 0; i < Math.Min(flashes.Count, beeps.Count); i++)
            {
                var offset = (beeps[i] - flashes[i]) * 1000;
                failures += Check(Math.Abs(offset) <= 80, $"signal {i + 1}: sound {offset:+0;-0} ms from the picture (limit 80)");
            }
        }

        return failures;
    }

    /// <summary>--url and --key: stream the test pattern to a real server and report whether it went live.</summary>
    private static int RealStream(string url, string key, string[] args)
    {
        if (StreamTarget.Problem(url, key) is { } problem)
        {
            return Check(false, problem);
        }

        var seconds = double.Parse(OptionValue(args, "--seconds") ?? "30", CultureInfo.InvariantCulture);
        var ffmpeg = FfmpegLocator.Find();
        var logger = new CapturingLogger();
        var recorder = ScreenRecorder.StartAsync(
            new RecorderOptions
            {
                PatternSize = (1280, 720),
                FrameRate = 30,
                Ffmpeg = ffmpeg,
                SessionsFolder = AppPaths.FromEnvironment().SessionsFolder,
                TestSignals = Enumerable.Range(1, (int)seconds - 1).Select(s => TimeSpan.FromSeconds(s)).ToList(),
                Stream = new StreamTarget(url, key, 4000, KeepLocalCopy: false),
            },
            new EncoderProbe(ffmpeg, logger),
            logger).GetAwaiter().GetResult();
        Wait(recorder, TimeSpan.FromSeconds(seconds));
        var live = recorder.StreamState == StreamState.Live;
        Console.WriteLine($"INFO stream {recorder.StreamState}{(recorder.StreamProblem is { } last ? $"; last problem: {last}" : string.Empty)}");
        var result = recorder.StopAsync().GetAwaiter().GetResult();
        Directory.Delete(result.SessionFolder, recursive: true);
        var leaked = logger.Lines.Any(l => l.Contains(key, StringComparison.Ordinal));
        var failures = Check(live, $"the stream was live at the end ({recorder.StreamState})");
        failures += Check(!leaked, "the stream key is in no log line");
        return failures == 0 ? 0 : 1;
    }

    /// <summary>A bundled ffmpeg listening for one RTMP stream and copying it into a Matroska file.</summary>
    internal static Process Listen(string ffmpeg, int port, string output, string key = TestKey)
    {
        var info = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-nostats", "-listen", "1", "-f", "flv", "-i", $"rtmp://127.0.0.1:{port}/live/{key}", "-c", "copy", "-f", "matroska", "-y", output })
        {
            info.ArgumentList.Add(a);
        }

        var process = Process.Start(info)!;
        process.ErrorDataReceived += (_, _) => { }; // drained, not shown: it would print the key
        process.BeginErrorReadLine();
        return process;
    }

    internal static int FreePort()
    {
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        return ((IPEndPoint)socket.LocalEndpoint).Port;
    }

    internal static void Wait(ScreenRecorder recorder, TimeSpan until)
    {
        while (recorder.Elapsed < until)
        {
            Thread.Sleep(20);
        }
    }

    internal static bool WaitFor(Func<bool> condition, TimeSpan limit)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            if (timer.Elapsed > limit)
            {
                return false;
            }

            Thread.Sleep(50);
        }

        return true;
    }

    private static List<string> ProbeLines(string ffmpeg, IEnumerable<string> arguments)
    {
        var info = new ProcessStartInfo(FfmpegLocator.ProbeNextTo(ffmpeg)) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-v", "error" }.Concat(arguments))
        {
            info.ArgumentList.Add(a);
        }

        using var process = Process.Start(info)!;
        var lines = process.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => l.Length > 0 && l != "N/A").ToList();
        process.WaitForExit();
        return lines;
    }

    /// <summary>Prints like <see cref="ConsoleLogger"/> and keeps every line, so the test can look for the key.</summary>
    internal sealed class CapturingLogger : ILogger
    {
        private readonly ConsoleLogger _console = new();
        private readonly List<string> _lines = [];

        public IReadOnlyList<string> Lines
        {
            get
            {
                lock (_lines)
                {
                    return [.. _lines];
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_lines)
            {
                _lines.Add($"{formatter(state, exception)} {exception}");
            }

            _console.Log(logLevel, eventId, state, exception, formatter);
        }
    }
}
