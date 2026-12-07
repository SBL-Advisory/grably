namespace Grably.Core.YouTube;

/// <summary>Where Google's sign-in and the YouTube API are. Replaced by a local fake in checks.</summary>
public sealed record GoogleEndpoints(Uri Authorize, Uri Token, Uri Revoke, Uri Api)
{
    /// <summary>Points sign-in and the API at a local fake instead of Google (Debug builds and grably-dev only).</summary>
    public const string OverrideEnvironmentVariable = "GRABLY_GOOGLE_ENDPOINTS";

    public static GoogleEndpoints Google { get; } = new(
        new Uri("https://accounts.google.com/o/oauth2/v2/auth"),
        new Uri("https://oauth2.googleapis.com/token"),
        new Uri("https://oauth2.googleapis.com/revoke"),
        new Uri("https://www.googleapis.com/youtube/v3/"));

    /// <summary>Every endpoint under one address, laid out as the fake Google serves them.</summary>
    public static GoogleEndpoints At(Uri root)
    {
        var baseUri = root.AbsoluteUri.EndsWith('/') ? root : new Uri(root.AbsoluteUri + "/");
        return new(new Uri(baseUri, "o/oauth2/v2/auth"), new Uri(baseUri, "token"), new Uri(baseUri, "revoke"), new Uri(baseUri, "youtube/v3/"));
    }
}

/// <summary>The OAuth client Grably signs in as (a "Desktop app" client from Google Cloud).</summary>
/// <param name="Secret">Google treats a desktop app's secret as not confidential, but it is still kept out of logs.</param>
public sealed record GoogleClient(string Id, string Secret)
{
    public override string ToString() => $"GoogleClient {{ Id = {Id}, Secret = {Recording.Secrets.Mask} }}";
}

/// <summary>Who can watch a broadcast.</summary>
public enum BroadcastPrivacy
{
    Public,
    Unlisted,
    Private,
}

/// <summary>The YouTube channel signed in to.</summary>
public sealed record YouTubeChannel(string Id, string Title);

/// <summary>A broadcast created for one stream, with the address and key ffmpeg publishes to.</summary>
/// <param name="StreamKey">Secret: anyone with it can stream to the channel. Never logged.</param>
public sealed record YouTubeBroadcast(string Id, string StreamId, string IngestServer, string StreamKey, string Title)
{
    public string WatchUrl => $"https://youtu.be/{Id}";

    public override string ToString() =>
        $"YouTubeBroadcast {{ Id = {Id}, StreamId = {StreamId}, IngestServer = {IngestServer}, StreamKey = {Recording.Secrets.Mask} }}";
}

/// <summary>Where a broadcast is, as YouTube reports it.</summary>
/// <param name="LifeCycle">created, ready, testing, liveStarting, live, complete or revoked.</param>
/// <param name="StreamStatus">The bound stream: active (receiving video), inactive, ready, created or error.</param>
public sealed record BroadcastStatus(string LifeCycle, string? StreamStatus)
{
    public bool IsLive => LifeCycle == "live";

    /// <summary>Ended in YouTube (by the user in Studio, by YouTube, or completed).</summary>
    public bool IsOver => LifeCycle is "complete" or "revoked";

    public bool IsReceiving => StreamStatus == "active";
}

/// <summary>What went wrong talking to Google, so the app can say what to do about it.</summary>
public enum YouTubeProblem
{
    /// <summary>Not signed in, or the sign-in expired or was revoked: sign in again.</summary>
    SignInNeeded,

    /// <summary>The user closed or refused the Google sign-in.</summary>
    Cancelled,

    /// <summary>Live streaming is not turned on (or not allowed) for the channel.</summary>
    LiveStreamingNotEnabled,

    /// <summary>The account has no YouTube channel.</summary>
    NoChannel,

    /// <summary>Grably's daily API allowance is used up.</summary>
    Quota,

    /// <summary>No connection to Google.</summary>
    Network,

    Other,
}

/// <summary>A failure with a message that can be shown to the user as it is (no tokens or keys in it).</summary>
public sealed class YouTubeException(YouTubeProblem problem, string message, Exception? inner = null) : Exception(message, inner)
{
    public YouTubeProblem Problem { get; } = problem;
}
