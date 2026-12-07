using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using Grably.Core;
using Grably.Core.Recording;
using Grably.Core.YouTube;
using Grably.Platform.Recording;
using static Grably.DevCli.RecordingCommands;
using static Grably.DevCli.StreamCommands;

namespace Grably.DevCli;

/// <summary>
/// grably-dev youtube-test: goes live the way Grably does with a YouTube account, against a fake Google on this PC
/// (or, with --real, against Google and a private broadcast on a real channel): sign in through a browser, make a
/// broadcast, stream the test pattern to the address YouTube gives, wait for YouTube to say it is live, end it.
/// </summary>
internal static class YouTubeCommands
{
    /// <summary>A made-up stream key: it must never appear in anything logged.</summary>
    private const string FakeStreamKey = "grably-youtube-key-5b7e1d";

    public static int YouTubeTest(string[] args) => args.Contains("--real") ? Real(args) : Fake(args);

    private static int Fake(string[] args)
    {
        var seconds = double.Parse(Option(args, "--seconds") ?? "10", CultureInfo.InvariantCulture);
        var ffmpeg = FfmpegLocator.Find();
        var work = Path.Combine(Path.GetTempPath(), $"grably-youtube-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);
        var rtmpPort = FreePort();
        var received = Path.Combine(work, "received.mkv");

        // Access tokens last 4 s, so the stream outlives one and Grably must refresh it.
        using var google = new FakeGoogle(0, $"rtmp://127.0.0.1:{rtmpPort}/live", FakeStreamKey, TimeSpan.FromSeconds(4), pollsUntilLive: 2);
        var listener = Listen(ffmpeg, rtmpPort, received, FakeStreamKey);
        var logger = new CapturingLogger();
        using var http = new HttpClient();
        var endpoints = GoogleEndpoints.At(google.Root);
        var client = new GoogleClient("grably-fake-client", "grably-fake-secret-0c41");
        var oauth = new GoogleOAuth(http, endpoints, client, logger);
        var failures = 0;
        GoogleTokens? tokens = null;
        try
        {
            // The "browser": follows Google's redirect back to Grably's address, as a real one would.
            using var browser = new HttpClient();
            tokens = oauth.SignInAsync(uri => _ = browser.GetAsync(uri), CancellationToken.None).GetAwaiter().GetResult();
            failures += Check(google.PkceMatched, "the sign-in code was exchanged with the PKCE verifier of its challenge");
            failures += Check(tokens.RefreshToken == FakeGoogle.RefreshToken, "the sign-in gave a refresh token");

            var api = new YouTubeLiveClient(http, endpoints, Tokens(oauth, () => tokens, t => tokens = t), logger);
            var channel = api.GetChannelAsync(CancellationToken.None).GetAwaiter().GetResult();
            failures += Check(channel.Title == FakeGoogle.ChannelTitle, $"the channel is {channel.Title}");

            var broadcast = api.CreateBroadcastAsync("grably-dev youtube-test", BroadcastPrivacy.Private, false, CancellationToken.None).GetAwaiter().GetResult();
            failures += Check(broadcast.StreamKey == FakeStreamKey && broadcast.IngestServer.EndsWith($":{rtmpPort}/live", StringComparison.Ordinal),
                "the broadcast streams to the address and key YouTube gave");
            failures += Check(google.Calls.Contains("POST /youtube/v3/liveStreams") && google.Calls.Contains("POST /youtube/v3/liveBroadcasts/bind"),
                "Grably's stream was created and the broadcast bound to it");

            var recorder = ScreenRecorder.StartAsync(
                new RecorderOptions
                {
                    PatternSize = (1280, 720),
                    FrameRate = 30,
                    Ffmpeg = ffmpeg,
                    SessionsFolder = AppPaths.FromEnvironment().SessionsFolder,
                    Stream = new StreamTarget(broadcast.IngestServer, broadcast.StreamKey, TestKbps, KeepLocalCopy: false),
                },
                new EncoderProbe(ffmpeg, logger),
                logger).GetAwaiter().GetResult();

            // As the app does: ask until YouTube says live. The fake answers "ready" twice first.
            var statuses = new List<string>();
            var live = WaitFor(
                () =>
                {
                    var status = api.GetStatusAsync(broadcast, CancellationToken.None).GetAwaiter().GetResult();
                    statuses.Add(status.LifeCycle);
                    Thread.Sleep(500);
                    return status.IsLive;
                },
                TimeSpan.FromSeconds(15));
            Console.WriteLine($"INFO broadcast states: {string.Join(" -> ", statuses)}");
            failures += Check(live && statuses[0] != "live", "the broadcast was live only once YouTube said so");

            Wait(recorder, TimeSpan.FromSeconds(seconds));
            var result = recorder.StopAsync().GetAwaiter().GetResult();
            failures += Check(result.Succeeded, $"the stream stopped cleanly{(result.Error is null ? "" : $": {result.Error}")}");
            api.EndAsync(broadcast, CancellationToken.None).GetAwaiter().GetResult();
            failures += Check(google.BroadcastStates.GetValueOrDefault(broadcast.Id) == "complete", "ending completed the live broadcast");
            failures += Check(google.Refreshes > 0, $"the access token was refreshed while live ({google.Refreshes} times)");
            Directory.Delete(result.SessionFolder, recursive: true);

            var unused = api.CreateBroadcastAsync("never streamed", BroadcastPrivacy.Private, false, CancellationToken.None).GetAwaiter().GetResult();
            api.EndAsync(unused, CancellationToken.None).GetAwaiter().GetResult();
            failures += Check(google.DeletedBroadcasts.Contains(unused.Id), "a broadcast that never went live was deleted, not left in the channel");
            failures += Check(google.Calls.Count(c => c == "POST /youtube/v3/liveStreams") == 1, "the second broadcast reused Grably's stream");

            if (!listener.WaitForExit(15_000))
            {
                listener.Kill(entireProcessTree: true);
                listener.WaitForExit();
            }

            failures += CheckReceived(ffmpeg, received, seconds: null, signals: []);

            oauth.RevokeAsync(tokens.RefreshToken!, CancellationToken.None).GetAwaiter().GetResult();
            var afterSignOut = Caught.ExceptionAsync(() => oauth.RefreshAsync(tokens.RefreshToken!, CancellationToken.None)).GetAwaiter().GetResult();
            failures += Check(google.Revoked && afterSignOut is YouTubeException { Problem: YouTubeProblem.SignInNeeded }, "signing out revoked the access");

            string[] secrets = [FakeStreamKey, FakeGoogle.RefreshToken, client.Secret, FakeGoogle.Code, "fake-access-"];
            var leaked = logger.Lines.Where(l => secrets.Any(s => l.Contains(s, StringComparison.Ordinal))).ToList();
            failures += Check(leaked.Count == 0, $"no token, key or secret is in the {logger.Lines.Count} log lines{(leaked.Count == 0 ? "" : $": {leaked[0]}")}");
            Console.WriteLine($"INFO calls: {string.Join(", ", google.Calls.Distinct())}");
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

        Console.WriteLine(failures == 0 ? "PASS youtube-test" : $"FAIL youtube-test: {failures} check(s) failed");
        return failures == 0 ? 0 : 1;
    }

    /// <summary>
    /// --real: the same against Google. Needs GrablyYouTubeClientId and GrablyYouTubeClientSecret in the environment,
    /// opens the browser to sign in, and makes a private broadcast that is ended (or deleted) at the end.
    /// </summary>
    private static int Real(string[] args)
    {
        var id = Environment.GetEnvironmentVariable("GrablyYouTubeClientId");
        var secret = Environment.GetEnvironmentVariable("GrablyYouTubeClientSecret");
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(secret))
        {
            return Check(false, "set GrablyYouTubeClientId and GrablyYouTubeClientSecret to the Desktop app client (docs/YOUTUBE-SETUP.md)");
        }

        var seconds = double.Parse(Option(args, "--seconds") ?? "60", CultureInfo.InvariantCulture);
        var ffmpeg = FfmpegLocator.Find();
        var logger = new CapturingLogger();
        using var http = new HttpClient();
        var client = new GoogleClient(id, secret);
        var oauth = new GoogleOAuth(http, GoogleEndpoints.Google, client, logger);
        Console.WriteLine("INFO sign in in the browser that opens, and choose the channel");
        var tokens = oauth.SignInAsync(uri => Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }), CancellationToken.None).GetAwaiter().GetResult();
        var api = new YouTubeLiveClient(http, GoogleEndpoints.Google, Tokens(oauth, () => tokens, t => tokens = t), logger);
        var channel = api.GetChannelAsync(CancellationToken.None).GetAwaiter().GetResult();
        Console.WriteLine($"INFO channel {channel.Title}");
        var broadcast = api.CreateBroadcastAsync($"Grably test {DateTime.Now:g}", BroadcastPrivacy.Private, false, CancellationToken.None).GetAwaiter().GetResult();
        Console.WriteLine($"INFO broadcast {broadcast.WatchUrl}");
        var failures = 0;
        var recorder = ScreenRecorder.StartAsync(
            new RecorderOptions
            {
                PatternSize = (1280, 720),
                FrameRate = 30,
                Ffmpeg = ffmpeg,
                SessionsFolder = AppPaths.FromEnvironment().SessionsFolder,
                TestSignals = Enumerable.Range(1, (int)seconds - 1).Select(s => TimeSpan.FromSeconds(s)).ToList(),
                Stream = new StreamTarget(broadcast.IngestServer, broadcast.StreamKey, 4000, KeepLocalCopy: false),
            },
            new EncoderProbe(ffmpeg, logger),
            logger).GetAwaiter().GetResult();
        try
        {
            var live = WaitFor(
                () =>
                {
                    Thread.Sleep(3000);
                    var status = api.GetStatusAsync(broadcast, CancellationToken.None).GetAwaiter().GetResult();
                    Console.WriteLine($"INFO broadcast {status.LifeCycle}, stream {status.StreamStatus}");
                    return status.IsLive;
                },
                TimeSpan.FromSeconds(Math.Max(20, seconds - 10)));
            failures += Check(live, "YouTube said the broadcast is live");
            Wait(recorder, TimeSpan.FromSeconds(seconds));
        }
        finally
        {
            var result = recorder.StopAsync().GetAwaiter().GetResult();
            Directory.Delete(result.SessionFolder, recursive: true);
            api.EndAsync(broadcast, CancellationToken.None).GetAwaiter().GetResult();
            oauth.RevokeAsync(tokens.RefreshToken!, CancellationToken.None).GetAwaiter().GetResult();
        }

        string[] secrets = [broadcast.StreamKey, tokens.RefreshToken!, tokens.AccessToken, secret];
        failures += Check(!logger.Lines.Any(l => secrets.Any(s => l.Contains(s, StringComparison.Ordinal))), "no token, key or secret is in the log");
        Console.WriteLine(failures == 0 ? "PASS youtube-test --real" : $"FAIL youtube-test --real: {failures} check(s) failed");
        return failures == 0 ? 0 : 1;
    }

    /// <summary>Access tokens as the app gets them: the current one, or a refreshed one when the API refused it.</summary>
    private static Func<bool, CancellationToken, Task<string>> Tokens(GoogleOAuth oauth, Func<GoogleTokens> current, Action<GoogleTokens> replace) =>
        async (fresh, cancellationToken) =>
        {
            if (fresh)
            {
                var refreshed = await oauth.RefreshAsync(current().RefreshToken!, cancellationToken);
                replace(refreshed with { RefreshToken = current().RefreshToken });
            }

            return current().AccessToken;
        };

    private static string? Option(string[] args, string name) =>
        Array.IndexOf(args, name) is var at and >= 0 && at + 1 < args.Length ? args[at + 1] : null;

    /// <summary>The exception a task ends with, or null.</summary>
    private static class Caught
    {
        public static async Task<Exception?> ExceptionAsync(Func<Task> action)
        {
            try
            {
                await action();
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }
    }
}
