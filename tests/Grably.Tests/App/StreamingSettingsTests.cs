using Grably.App.Recording;
using Grably.Core;
using Grably.Core.Hotkeys;
using Grably.Core.Recording;
using Grably.Core.Settings;
using Grably.Core.YouTube;
using Microsoft.Extensions.Logging.Abstractions;

namespace Grably.Tests.App;

public sealed class StreamingSettingsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "grably-tests", Guid.NewGuid().ToString("N"));
    private readonly AppPaths _paths;

    public StreamingSettingsTests()
    {
        _paths = new AppPaths(
            Path.Combine(_folder, "roaming"), Path.Combine(_folder, "local"), Path.Combine(_folder, "Pictures"), Path.Combine(_folder, "Videos"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void Streaming_defaults_to_youtube_at_1080p_with_a_local_copy_and_no_go_live_key()
    {
        var settings = new AppSettings();

        Assert.Equal(StreamingSettings.YouTubeServer, settings.Streaming.Server);
        Assert.Equal(StreamQuality.Hd1080, settings.Streaming.Quality);
        Assert.True(settings.Streaming.KeepLocalCopy);
        Assert.True(settings.Hotkeys[HotkeyAction.GoLive].IsNone);
    }

    [Fact]
    public void An_older_settings_file_gets_the_streaming_section_and_the_go_live_action()
    {
        var older = new AppSettings { Streaming = null!, Hotkeys = [] };

        older.Normalize();

        Assert.Equal(StreamingSettings.YouTubeServer, older.Streaming.Server);
        Assert.True(older.Hotkeys.ContainsKey(HotkeyAction.GoLive));
    }

    [Fact]
    public void Saving_settings_applies_only_the_streaming_values_the_window_changed()
    {
        var current = new AppSettings();
        var shown = current.Clone();
        var edited = shown.Clone();
        edited.Streaming.Quality = StreamQuality.Hd720;
        current.Streaming.KeepLocalCopy = false; // changed by the pre-live bar while the window was open

        var saved = current.WithChangesFrom(shown, edited);

        Assert.Equal(StreamQuality.Hd720, saved.Streaming.Quality);
        Assert.False(saved.Streaming.KeepLocalCopy);
    }

    [Fact]
    public void The_stream_key_round_trips_encrypted_and_is_not_stored_as_text()
    {
        var store = new StreamKeyStore(_paths, NullLogger<StreamKeyStore>.Instance);
        Assert.False(store.HasKey);
        Assert.Null(store.Load());

        store.Save(" abcd-efgh-ijkl-mnop\n");

        Assert.True(store.HasKey);
        Assert.Equal("abcd-efgh-ijkl-mnop", store.Load());
        var onDisk = File.ReadAllBytes(_paths.StreamKeyFile);
        Assert.DoesNotContain("abcd-efgh", System.Text.Encoding.UTF8.GetString(onDisk));
        Assert.DoesNotContain("abcd-efgh", System.Text.Encoding.Unicode.GetString(onDisk));

        store.Remove();
        Assert.False(store.HasKey);
    }

    [Fact]
    public void A_damaged_key_file_reads_as_no_key()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_paths.StreamKeyFile)!);
        File.WriteAllBytes(_paths.StreamKeyFile, [1, 2, 3, 4]);

        Assert.Null(new StreamKeyStore(_paths, NullLogger<StreamKeyStore>.Instance).Load());
    }

    [Fact]
    public void Going_live_defaults_to_signing_in_to_youtube_with_an_unlisted_broadcast()
    {
        var settings = new AppSettings();

        Assert.Equal(StreamingMethod.YouTubeAccount, settings.Streaming.Method);
        Assert.Equal(BroadcastPrivacy.Unlisted, settings.Streaming.Privacy);
        Assert.False(settings.Streaming.MadeForKids);
        Assert.Equal(StreamingSettings.DefaultTitle, settings.Streaming.LastTitle);
    }

    [Theory]
    [InlineData("rtmps://a.rtmps.youtube.com/live2", StreamingMethod.YouTubeAccount)]
    [InlineData("rtmps://a.rtmps.youtube.com/live2/", StreamingMethod.YouTubeAccount)]
    [InlineData("rtmp://live.twitch.tv/app", StreamingMethod.StreamKey)]
    public void A_version_1_file_keeps_its_stream_key_only_when_it_streams_somewhere_other_than_youtube(string server, StreamingMethod expected)
    {
        Directory.CreateDirectory(_paths.RoamingRoot);
        File.WriteAllText(_paths.SettingsFile, $$"""{ "schemaVersion": 1, "streaming": { "server": "{{server}}" } }""");

        var settings = new SettingsStore(_paths).Current;

        Assert.Equal(expected, settings.Streaming.Method);
        Assert.Equal(AppSettings.CurrentSchemaVersion, settings.SchemaVersion);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a <b> title")]
    public void A_title_youtube_would_refuse_is_replaced_by_the_default(string title)
    {
        var settings = new AppSettings();
        settings.Streaming.LastTitle = title;

        settings.Normalize();

        Assert.Equal(StreamingSettings.DefaultTitle, settings.Streaming.LastTitle);
    }

    [Fact]
    public void The_youtube_sign_in_round_trips_encrypted_and_the_token_is_not_stored_as_text()
    {
        var store = new YouTubeTokenStore(_paths, NullLogger<YouTubeTokenStore>.Instance);
        Assert.False(store.HasSignIn);
        Assert.Null(store.Load());

        store.Save(new YouTubeSignIn("1//refresh-token-secret", "UC123", "My channel"));

        Assert.Equal(new YouTubeSignIn("1//refresh-token-secret", "UC123", "My channel"), store.Load());
        var onDisk = File.ReadAllBytes(_paths.YouTubeTokenFile);
        Assert.DoesNotContain("refresh-token", System.Text.Encoding.UTF8.GetString(onDisk));
        Assert.DoesNotContain("refresh-token", System.Text.Encoding.Unicode.GetString(onDisk));
        Assert.DoesNotContain("refresh-token", store.Load()!.ToString());

        store.Remove();
        Assert.False(store.HasSignIn);
    }

    [Fact]
    public void A_damaged_sign_in_file_reads_as_signed_out()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_paths.YouTubeTokenFile)!);
        File.WriteAllBytes(_paths.YouTubeTokenFile, [1, 2, 3, 4]);

        Assert.Null(new YouTubeTokenStore(_paths, NullLogger<YouTubeTokenStore>.Instance).Load());
    }
}
