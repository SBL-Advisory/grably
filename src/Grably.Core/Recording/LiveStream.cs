using System.Globalization;

namespace Grably.Core.Recording;

/// <summary>Where a live stream goes and how.</summary>
/// <param name="Server">The ingest address without the key, such as rtmps://a.rtmps.youtube.com/live2.</param>
/// <param name="Key">The stream key. Secret: never logged (see <see cref="Secrets.Redact"/>).</param>
/// <param name="VideoKbps">The video bitrate, held constant (what streaming services ask for).</param>
/// <param name="KeepLocalCopy">Also write the usual recording, so the stream is saved to the library.</param>
public sealed record StreamTarget(string Server, string Key, int VideoKbps, bool KeepLocalCopy)
{
    public const int AudioKbps = 128;

    /// <summary>The address ffmpeg publishes to: the server, a slash, the key (both as pasted, without spaces around).</summary>
    public string Url => $"{Server.Trim().TrimEnd('/')}/{Key.Trim()}";

    /// <summary>Never prints the key (records print every member by default, and options holding this may be logged).</summary>
    public override string ToString() =>
        $"StreamTarget {{ Server = {Server}, Key = {Secrets.Mask}, VideoKbps = {VideoKbps}, KeepLocalCopy = {KeepLocalCopy} }}";

    /// <summary>Why the server or key cannot be used, or null when both are fine.</summary>
    public static string? Problem(string? server, string? key)
    {
        if (string.IsNullOrWhiteSpace(server)
            || !Uri.TryCreate(server.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme is not ("rtmp" or "rtmps")
            || string.IsNullOrEmpty(uri.Host)
            || server.Trim().Any(c => char.IsWhiteSpace(c) || c is '|' or '[' or ']' or '\'' or '"' or '\\'))
        {
            return "The server must be an rtmp:// or rtmps:// address.";
        }

        key = key?.Trim();

        if (string.IsNullOrWhiteSpace(key))
        {
            return "Paste the stream key from YouTube Studio.";
        }

        // The tee muxer splits outputs on | and parses [ ] and quotes; whitespace never belongs in a key.
        if (key.Any(c => char.IsWhiteSpace(c) || c is '|' or '[' or ']' or '\'' or '"' or '\\' or '/' or '?' or '#'))
        {
            return "The stream key has characters a stream key never has. Copy it again from YouTube Studio.";
        }

        return null;
    }
}

/// <summary>A streaming quality: the largest picture and the frame rate, with the bitrate YouTube recommends for it.</summary>
public enum StreamQuality
{
    /// <summary>720p at 30 fps, 4 Mb/s: for slower uploads.</summary>
    Hd720,

    /// <summary>1080p at 30 fps, 6 Mb/s.</summary>
    Hd1080,

    /// <summary>1080p at 60 fps, 9 Mb/s: smooth motion, needs a fast upload.</summary>
    Hd1080Smooth,
}

public static class StreamQualities
{
    /// <summary>The height limit, frame rate and video bitrate of a quality.</summary>
    public static (int MaxHeight, int FrameRate, int VideoKbps) Of(StreamQuality quality) => quality switch
    {
        StreamQuality.Hd720 => (720, 30, 4000),
        StreamQuality.Hd1080Smooth => (1080, 60, 9000),
        _ => (1080, 30, 6000),
    };

    /// <summary>What the quality is called in the app.</summary>
    public static string Describe(StreamQuality quality)
    {
        var (height, fps, kbps) = Of(quality);
        return string.Create(CultureInfo.InvariantCulture, $"{height}p, {fps} fps ({kbps / 1000.0:0.#} Mb/s upload)");
    }
}

/// <summary>Keeps secrets (a stream key) out of text that may be logged or shown.</summary>
public static class Secrets
{
    public const string Mask = "****";

    /// <summary><paramref name="text"/> with every non-empty secret replaced by <see cref="Mask"/>.</summary>
    public static string Redact(string text, IEnumerable<string>? secrets)
    {
        if (secrets is null)
        {
            return text;
        }

        foreach (var secret in secrets)
        {
            if (!string.IsNullOrEmpty(secret))
            {
                text = text.Replace(secret, Mask, StringComparison.Ordinal);
            }
        }

        return text;
    }
}

/// <summary>How a live stream is doing.</summary>
public enum StreamState
{
    /// <summary>Started; nothing has reached the server yet.</summary>
    Connecting,

    Live,

    /// <summary>The connection broke; ffmpeg is reconnecting while the local recording goes on.</summary>
    Reconnecting,

    /// <summary>The stream ended for good (the local recording, if any, goes on).</summary>
    Failed,
}

/// <summary>
/// Follows ffmpeg's output for a stream and says how it is doing. Fed the error-output lines (verbose level) and the
/// progress reports (<c>-progress pipe:1</c>); pure, so it can be tested with recorded output.
/// </summary>
/// <remarks>
/// ffmpeg says nothing when an RTMP stream starts publishing, only when the TCP connection opens ("Successfully
/// connected", verbose) and when anything fails. So a stream counts as live once it has connected and gone on for
/// <see cref="Settle"/> without a problem (a refused key or a TLS failure shows within that). Merely producing output
/// proves nothing: the fifo muxer queues and drops packets while the connection is still being tried.
/// </remarks>
public sealed class StreamHealth
{
    /// <summary>How long a new connection must go without a problem to count as live.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);

    private readonly object _lock = new();
    private TimeSpan _outTime;
    private TimeSpan? _connectedAt;

    public StreamState State { get; private set; } = StreamState.Connecting;

    /// <summary>The last problem ffmpeg reported about the stream (redacted), for the log and the control bar.</summary>
    public string? LastProblem { get; private set; }

    /// <summary>
    /// Failed attempts since the stream was last live. A wrong stream key looks exactly like this: YouTube accepts the
    /// connection, then closes it when asked to publish, every time.
    /// </summary>
    public int FailuresSinceLive { get; private set; }

    /// <summary>True when the stream has been live at least once.</summary>
    public bool WasLive { get; private set; }

    /// <summary>A line from ffmpeg's error output. True when the state changed.</summary>
    public bool OnLine(string line)
    {
        lock (_lock)
        {
            var before = State;
            if (line.Contains("Successfully connected to", StringComparison.Ordinal))
            {
                _connectedAt = _outTime;
            }
            else if (line.Contains("Recovery successful", StringComparison.Ordinal))
            {
                Go(StreamState.Live);
            }
            else if (line.Contains("Slave muxer #", StringComparison.Ordinal) && line.Contains("failed", StringComparison.Ordinal))
            {
                LastProblem = line;
                _connectedAt = null;
                State = StreamState.Failed; // tee gave up on the stream (onfail=ignore): it will not come back
            }
            else if (line.Contains("Recovery failed", StringComparison.Ordinal)
                     || line.Contains("Error opening", StringComparison.Ordinal)
                     || line.Contains("Error writing", StringComparison.Ordinal)
                     || line.Contains("Error muxing", StringComparison.Ordinal)
                     || (line.Contains("fifo @", StringComparison.Ordinal) && line.Contains("rror", StringComparison.Ordinal)))
            {
                LastProblem = line;
                _connectedAt = null;
                FailuresSinceLive++;
                Go(StreamState.Reconnecting);
            }

            return State != before;
        }
    }

    /// <summary>A progress report with how much has been encoded. True when the state changed.</summary>
    public bool OnProgress(TimeSpan outTime)
    {
        lock (_lock)
        {
            _outTime = outTime;
            if (State is StreamState.Connecting or StreamState.Reconnecting && _connectedAt is { } connected && outTime - connected >= Settle)
            {
                Go(StreamState.Live);
                return true;
            }

            return false;
        }
    }

    private void Go(StreamState state)
    {
        if (State == StreamState.Failed)
        {
            return;
        }

        State = state;
        if (state == StreamState.Live)
        {
            WasLive = true;
            FailuresSinceLive = 0;
        }
    }
}
