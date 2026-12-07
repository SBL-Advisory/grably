using System.Reflection;
using Grably.Core.YouTube;

namespace Grably.App.Recording;

/// <summary>
/// The Google OAuth client this build signs in as. Its id and secret are not in the source: the build adds them as
/// assembly metadata from the GrablyYouTubeClientId and GrablyYouTubeClientSecret properties (build/youtube-oauth.props
/// on a developer PC, repository secrets in the release workflow; see docs/YOUTUBE-SETUP.md). Without them, YouTube
/// sign-in is not offered and going live uses a stream key.
/// </summary>
internal static class YouTubeClientConfig
{
    /// <summary>The client a Debug build uses against the fake Google of grably-dev and the end-to-end checks.</summary>
    private static readonly GoogleClient FakeClient = new("grably-fake-client", "grably-fake-secret");

    static YouTubeClientConfig()
    {
        var metadata = typeof(YouTubeClientConfig).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().ToDictionary(a => a.Key, a => a.Value);
        // build/youtube-oauth.props.example copied without filling it in counts as no client.
        if (metadata.GetValueOrDefault("GrablyYouTubeClientId") is { Length: > 0 } id && !id.StartsWith("PASTE-", StringComparison.Ordinal)
            && metadata.GetValueOrDefault("GrablyYouTubeClientSecret") is { Length: > 0 } secret)
        {
            Client = new GoogleClient(id, secret);
        }

#if DEBUG
        if (Environment.GetEnvironmentVariable(GoogleEndpoints.OverrideEnvironmentVariable) is { Length: > 0 } root
            && Uri.TryCreate(root, UriKind.Absolute, out var uri) && uri.IsLoopback)
        {
            Endpoints = GoogleEndpoints.At(uri);
            Client = FakeClient; // the real client's secret never goes to the fake
            IsFake = true;
        }
#endif
    }

    /// <summary>The client, or null when this build has none.</summary>
    public static GoogleClient? Client { get; }

    public static GoogleEndpoints Endpoints { get; } = GoogleEndpoints.Google;

    /// <summary>Talking to a local fake Google (Debug builds with GRABLY_GOOGLE_ENDPOINTS set).</summary>
    public static bool IsFake { get; }
}
