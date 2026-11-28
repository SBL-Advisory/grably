using Grably.Core.Recording;

namespace Grably.Tests.Core;

public class LiveStreamTests
{
    private static readonly VideoEncoder Qsv = VideoEncoders.Candidates.First(e => e.Name == "h264_qsv");
    private static readonly StreamTarget Target = new("rtmps://a.rtmps.youtube.com/live2/", "abcd-efgh-ijkl-mnop", 6000, KeepLocalCopy: true);

    [Fact]
    public void Two_tracks_are_summed_at_their_places_on_the_timeline()
    {
        var mixer = new LiveAudioMixer(tracks: 2, channels: 1, capacity: 100);
        mixer.Write(0, 0, [0.1f, 0.1f, 0.1f, 0.1f]);
        mixer.Write(1, 2, [0.2f, 0.2f]);

        var output = new float[10];
        Assert.Equal(4, mixer.Read(4, output));

        Assert.Equal([0.1f, 0.1f, 0.3f, 0.3f], output[..4], new FloatTolerance());
        Assert.Equal(4, mixer.ReadFrame);
    }

    [Fact]
    public void A_track_with_nothing_adds_silence_so_the_stream_always_has_sound()
    {
        var mixer = new LiveAudioMixer(tracks: 2, channels: 2, capacity: 100);

        var output = Enumerable.Repeat(9f, 20).ToArray();
        Assert.Equal(10, mixer.Read(10, output));

        Assert.All(output, sample => Assert.Equal(0f, sample));
    }

    [Fact]
    public void Samples_after_the_reader_passed_their_place_are_dropped_and_consumed_ones_do_not_come_back()
    {
        var mixer = new LiveAudioMixer(tracks: 1, channels: 1, capacity: 4);
        mixer.Write(0, 0, [0.5f, 0.5f]);
        var output = new float[4];
        mixer.Read(2, output);

        mixer.Write(0, 1, [0.7f, 0.7f]); // frame 1 is late, frame 2 is in time
        Assert.Equal(1, mixer.DroppedFrames);

        mixer.Read(6, output); // frames 2-5: one buffer length later, the slots of frames 0 and 1 are reused and empty
        Assert.Equal([0.7f, 0f, 0f, 0f], output, new FloatTolerance());
    }

    [Fact]
    public void Samples_too_far_ahead_of_the_reader_are_dropped()
    {
        var mixer = new LiveAudioMixer(tracks: 1, channels: 1, capacity: 4);
        mixer.Write(0, 10, [0.5f]);

        Assert.Equal(1, mixer.DroppedFrames);
    }

    [Theory]
    [InlineData(0.5f, 0.5f)]
    [InlineData(-0.5f, -0.5f)]
    [InlineData(0.9f, 0.9f)]
    public void Quiet_sound_is_unchanged(float input, float expected)
    {
        Assert.Equal(expected, LiveAudioMixer.Limit(input), 5);
    }

    [Theory]
    [InlineData(1.2f)]
    [InlineData(-1.8f)]
    [InlineData(5f)]
    public void Loud_sums_are_kept_below_full_scale_with_their_sign(float input)
    {
        var limited = LiveAudioMixer.Limit(input);

        Assert.InRange(Math.Abs(limited), 0.9f, LiveAudioMixer.Ceiling);
        Assert.Equal(Math.Sign(input), Math.Sign(limited));
    }

    [Fact]
    public void The_url_is_the_server_and_the_key_with_one_slash()
    {
        Assert.Equal("rtmps://a.rtmps.youtube.com/live2/abcd-efgh-ijkl-mnop", Target.Url);
    }

    [Theory]
    [InlineData("rtmps://a.rtmps.youtube.com/live2", "abcd-efgh-ijkl-mnop", null)]
    [InlineData("rtmp://127.0.0.1:1935/live", "test", null)]
    [InlineData("https://youtube.com/live2", "abcd", "rtmp")]
    [InlineData("", "abcd", "rtmp")]
    [InlineData("rtmps://a.rtmps.youtube.com/live2", "", "Paste")]
    [InlineData("rtmps://a.rtmps.youtube.com/live2", "ab cd", "characters")]
    [InlineData("rtmps://a.rtmps.youtube.com/live2", "ab|cd", "characters")]
    public void Servers_and_keys_are_checked_before_streaming(string server, string key, string? problemContains)
    {
        var problem = StreamTarget.Problem(server, key);

        if (problemContains is null)
        {
            Assert.Null(problem);
        }
        else
        {
            Assert.Contains(problemContains, problem);
        }
    }

    [Fact]
    public void The_key_is_masked_wherever_it_appears()
    {
        var line = "Output #0, tee, to '[f=flv:use_fifo=1]rtmps://a.rtmps.youtube.com/live2/abcd-efgh-ijkl-mnop': Error opening abcd-efgh-ijkl-mnop";

        var redacted = Secrets.Redact(line, [Target.Key]);

        Assert.DoesNotContain(Target.Key, redacted);
        Assert.Contains("live2/****", redacted);
        Assert.Equal(line, Secrets.Redact(line, [""]));
    }

    [Fact]
    public void Stream_arguments_encode_once_and_split_into_the_local_copy_and_a_reconnecting_stream()
    {
        var args = FfmpegArguments.Stream(Qsv, RawPixelFormat.Nv12, 1920, 1080, 30, Target, @"\\.\pipe\grably-audio", @"C:\Users\me\session\video.mkv");

        Assert.Equal("pipe:0", After(args, "-i"));
        Assert.Contains(@"\\.\pipe\grably-audio", args);
        Assert.Equal("6000k", After(args, "-b:v"));
        Assert.Equal("6000k", After(args, "-maxrate"));
        Assert.Equal("0", After(args, "-bf"));
        Assert.Equal("60", After(args, "-g")); // a keyframe every 2 s
        Assert.Equal("aac", After(args, "-c:a"));
        Assert.Equal("tee", After(args, "-f", last: true));
        Assert.Contains("attempt_recovery=1", After(args, "-fifo_options"));
        Assert.Contains("drop_pkts_on_overflow=1", After(args, "-fifo_options"));

        var outputs = args[^1].Split('|');
        Assert.Equal("[select=v:f=matroska:cluster_time_limit=1000:flush_packets=1]C:/Users/me/session/video.mkv", outputs[0]);
        Assert.Equal("[f=flv:use_fifo=1:onfail=ignore]rtmps://a.rtmps.youtube.com/live2/abcd-efgh-ijkl-mnop", outputs[1]);
    }

    [Fact]
    public void A_quote_in_the_path_is_escaped_for_tee()
    {
        var args = FfmpegArguments.Stream(Qsv, RawPixelFormat.Nv12, 1280, 720, 30, Target, "pipe", @"C:\Users\O'Brien\session\video.mkv");

        Assert.StartsWith(@"[select=v:f=matroska:cluster_time_limit=1000:flush_packets=1]C:/Users/O\'Brien/session/video.mkv|", args[^1]);
    }

    [Fact]
    public void The_key_never_shows_in_printed_options_and_pasted_spaces_are_ignored()
    {
        var pasted = new StreamTarget(" rtmps://a.rtmps.youtube.com/live2 \n", " abcd-efgh-ijkl-mnop\n", 6000, true);

        Assert.DoesNotContain("abcd-efgh", pasted.ToString());
        Assert.Equal("rtmps://a.rtmps.youtube.com/live2/abcd-efgh-ijkl-mnop", pasted.Url);
        Assert.Null(StreamTarget.Problem(pasted.Server, pasted.Key));
        Assert.NotNull(StreamTarget.Problem("rtmp://host/a|b", "key"));
    }

    [Fact]
    public void Without_a_local_copy_only_the_stream_is_written()
    {
        var args = FfmpegArguments.Stream(Qsv, RawPixelFormat.Bgra, 1280, 720, 60, Target with { KeepLocalCopy = false }, "pipe", localVideo: null);

        Assert.DoesNotContain('|', args[^1]);
        Assert.StartsWith("[f=flv:use_fifo=1", args[^1]);
        Assert.Equal("120", After(args, "-g"));
        Assert.Contains(args, a => a.StartsWith("scale=out_color_matrix=bt709", StringComparison.Ordinal));
    }

    [Fact]
    public void Hevc_is_refused_for_streams()
    {
        var hevc = VideoEncoders.Candidates.First(e => e.Codec == "hevc");

        Assert.Throws<ArgumentException>(() => FfmpegArguments.Stream(hevc, RawPixelFormat.Nv12, 1280, 720, 30, Target, "pipe", null));
    }

    [Theory]
    [InlineData("h264_nvenc", "cbr")]
    [InlineData("h264_amf", "cbr")]
    [InlineData("h264_mf", "cbr")]
    public void Every_h264_encoder_streams_at_a_constant_bitrate(string name, string mode)
    {
        var encoder = VideoEncoders.Candidates.First(e => e.Name == name);

        var options = encoder.LiveOptions(4000);

        Assert.Contains(mode, options);
        Assert.Equal("4000k", After(options, "-b:v"));
        Assert.Equal("0", After(options, "-bf"));
    }

    [Theory]
    [InlineData(StreamQuality.Hd720, 720, 30, 4000)]
    [InlineData(StreamQuality.Hd1080, 1080, 30, 6000)]
    [InlineData(StreamQuality.Hd1080Smooth, 1080, 60, 9000)]
    public void Qualities_follow_youtubes_recommended_bitrates(StreamQuality quality, int height, int fps, int kbps)
    {
        Assert.Equal((height, fps, kbps), StreamQualities.Of(quality));
    }

    [Fact]
    public void Health_goes_live_only_after_connecting_and_a_clean_settling_time()
    {
        var health = new StreamHealth();
        Assert.False(health.OnProgress(TimeSpan.FromSeconds(5)));
        Assert.Equal(StreamState.Connecting, health.State); // output alone proves nothing: the fifo queues it

        health.OnLine("[tcp @ 0000] Successfully connected to 127.0.0.1 port 1935");
        Assert.False(health.OnProgress(TimeSpan.FromSeconds(6)));
        Assert.True(health.OnProgress(TimeSpan.FromSeconds(7.1)));
        Assert.Equal(StreamState.Live, health.State);
    }

    [Fact]
    public void A_refusal_soon_after_connecting_is_not_live()
    {
        var health = new StreamHealth();
        health.OnLine("[tcp @ 0000] Successfully connected to a.rtmps.youtube.com port 443");
        health.OnProgress(TimeSpan.FromSeconds(1));

        Assert.True(health.OnLine("[fifo @ 0000] Error opening rtmps://a.rtmps.youtube.com/live2/****: I/O error"));
        Assert.False(health.OnProgress(TimeSpan.FromSeconds(4)));
        Assert.Equal(StreamState.Reconnecting, health.State);
        Assert.Contains("****", health.LastProblem);

        // A wrong key: every attempt connects and is refused.
        health.OnLine("[tcp @ 0000] Successfully connected to a.rtmps.youtube.com port 443");
        health.OnLine("[fifo @ 0000] Recovery failed: I/O error");
        Assert.Equal(2, health.FailuresSinceLive);
        Assert.False(health.WasLive);
    }

    [Fact]
    public void Health_follows_a_drop_and_the_recovery()
    {
        var health = new StreamHealth();
        health.OnLine("[tcp @ 0000] Successfully connected to 127.0.0.1 port 1935");
        health.OnProgress(TimeSpan.FromSeconds(3));
        Assert.Equal(StreamState.Live, health.State);

        Assert.True(health.OnLine("[fifo @ 0000] Recovery failed: Connection refused"));
        Assert.Equal(StreamState.Reconnecting, health.State);

        Assert.True(health.OnLine("[fifo @ 0000] Recovery successful"));
        Assert.Equal(StreamState.Live, health.State);
        Assert.True(health.WasLive);
        Assert.Equal(0, health.FailuresSinceLive);
    }

    [Fact]
    public void Health_fails_for_good_when_tee_drops_the_stream()
    {
        var health = new StreamHealth();

        health.OnLine("[tee @ 0000] Slave muxer #1 failed: I/O error, continuing with 1/2 slaves.");

        Assert.Equal(StreamState.Failed, health.State);
        Assert.False(health.OnLine("[fifo @ 0000] Recovery failed: Connection refused"));
        Assert.Equal(StreamState.Failed, health.State);
    }

    private static string After(IReadOnlyList<string> args, string name, bool last = false)
    {
        var at = last ? args.ToList().LastIndexOf(name) : args.ToList().IndexOf(name);
        Assert.True(at >= 0 && at + 1 < args.Count, $"{name} is missing");
        return args[at + 1];
    }

    private sealed class FloatTolerance : IEqualityComparer<float>
    {
        public bool Equals(float x, float y) => Math.Abs(x - y) < 1e-5;

        public int GetHashCode(float obj) => 0;
    }
}
