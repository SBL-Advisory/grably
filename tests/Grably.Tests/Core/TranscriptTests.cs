using Grably.Core.Recording;
using Grably.Core.Speech;

namespace Grably.Tests.Core;

public class TranscriptTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void Srt_numbers_the_cues_and_writes_times_to_the_millisecond()
    {
        var transcript = new Transcript(
        [
            new(S(0.5), S(2.25), "Hello there."),
            new(S(3), S(3), "   "),                                   // nothing said: left out
            new(TimeSpan.FromMinutes(61) + S(2.345), TimeSpan.FromMinutes(61) + S(2.345), "Late."), // no length: one second
        ]);

        var srt = Srt.Write(transcript);

        Assert.Equal(
            "1\r\n00:00:00,500 --> 00:00:02,250\r\nHello there.\r\n\r\n" +
            "2\r\n01:01:02,345 --> 01:01:03,345\r\nLate.\r\n\r\n",
            srt);
    }

    [Fact]
    public void Long_captions_are_split_into_two_lines_between_words()
    {
        var text = "This sentence is long enough that a player would show it on two lines";
        var srt = Srt.Write(new Transcript([new(S(0), S(4), text)]));

        var lines = srt.Split("\r\n")[2..4];
        Assert.All(lines, l => Assert.True(l.Length <= 42, l));
        Assert.Equal(text, string.Join(' ', lines));
    }

    [Fact]
    public void Srt_reads_back_what_it_wrote_and_skips_what_it_cannot_read()
    {
        var original = new Transcript([new(S(1), S(2.5), "One."), new(S(3), S(4), "Two words here and some more words to make it wrap onto a second line.")]);
        var text = Srt.Write(original) + "not a cue\r\n\r\n7\r\n00:00:09.100 --> 00:00:10.000 align:start\r\nDotted times\r\n";

        var read = Srt.Read(text);

        Assert.Equal(3, read.Segments.Count);
        Assert.Equal(original.Segments[0], read.Segments[0]);
        Assert.Equal(original.Segments[1].Text, read.Segments[1].Text); // the two lines join again
        Assert.Equal(new TranscriptSegment(S(9.1), S(10), "Dotted times"), read.Segments[2]);
    }

    [Fact]
    public void Srt_reads_cues_separated_by_lines_with_spaces_and_skips_impossible_times()
    {
        var srt = "1\r\n00:00:01,000 --> 00:00:02,000\r\nfirst\r\n  \r\n2\r\n00:00:03,000 --> 00:00:04,000\r\nsecond\r\n\t\r\n"
            + "3\r\n00:00:05,000 --> 00:00:75,000\r\nbad seconds\r\n\r\n4\r\n-00:00:01,000 --> 00:00:02,000\r\nnegative\r\n\r\n"
            + "5\r\n25:00:00,000 --> 25:00:01,500\r\nover a day\r\n";

        var cues = Srt.Read(srt).Segments;

        Assert.Equal(["first", "second", "over a day"], cues.Select(c => c.Text));
        Assert.Equal(TimeSpan.FromHours(25), cues[2].Start);
        Assert.Contains("25:00:01,500", Srt.Write(new Transcript(cues)), StringComparison.Ordinal);
    }

    [Fact]
    public void Captions_follow_the_cuts_of_an_export()
    {
        // Kept: 0-2 s and 5-10 s (2-5 cut out).
        var edits = EditList.Whole(S(10)).Cut(new TimeRange(S(2), S(5)));
        var transcript = new Transcript(
        [
            new(S(0.5), S(1.5), "Before the cut."),
            new(S(2.5), S(4.5), "Cut out."),
            new(S(1.5), S(6), "Across the cut."),
            new(S(6), S(8), "After the cut."),
            new(S(9.95), S(12), "Too little kept."),
        ]);

        var trimmed = transcript.Through(edits);

        Assert.Equal(
            [
                new TranscriptSegment(S(0.5), S(1.5), "Before the cut."),
                new TranscriptSegment(S(1.5), S(2), "Across the cut."), // its first kept part
                new TranscriptSegment(S(3), S(5), "After the cut."),    // moved 3 s earlier
            ],
            trimmed.Segments);
    }

    [Fact]
    public void The_text_joins_the_segments_and_the_captions_file_sits_beside_the_video()
    {
        var transcript = new Transcript([new(S(0), S(1), " One. "), new(S(1), S(2), "Two.")]);

        Assert.Equal("One. Two.", transcript.Text);
        Assert.False(transcript.IsEmpty);
        Assert.True(new Transcript([new(S(0), S(1), " ")]).IsEmpty);
        Assert.Equal(Path.Combine("C:\\Videos", "demo.srt"), Srt.PathFor(Path.Combine("C:\\Videos", "demo.mp4")));
    }

    [Fact]
    public void Caption_settings_default_to_the_standard_model_and_fall_back_from_an_unknown_language()
    {
        var settings = new Grably.Core.Settings.AppSettings();
        Assert.Equal(SpeechModelSize.Standard, settings.Recording.CaptionModel);
        Assert.Equal(SpeechLanguages.Automatic, settings.Recording.CaptionLanguage);
        Assert.False(settings.Recording.CaptionNewRecordings);

        settings.Recording.CaptionLanguage = "xx";
        settings.Recording.CaptionModel = (SpeechModelSize)42;
        settings.Normalize();

        Assert.Equal(SpeechLanguages.Automatic, settings.Recording.CaptionLanguage);
        Assert.Equal(SpeechModelSize.Standard, settings.Recording.CaptionModel);
        settings.Recording.CaptionLanguage = "ar";
        settings.Normalize();
        Assert.Equal("ar", settings.Recording.CaptionLanguage);
    }

    [Fact]
    public void Speech_samples_mix_every_sound_track_to_16_kHz_mono_floats()
    {
        var one = FfmpegArguments.SpeechSamples("v.mp4", 1);
        var two = FfmpegArguments.SpeechSamples("v.mp4", 2);

        Assert.Equal(["-map", "0:a:0"], one.SkipWhile(a => a != "-map").Take(2));
        Assert.Contains("[0:a:0][0:a:1]amix=inputs=2:normalize=0[a]", two);
        foreach (var args in new[] { one, two })
        {
            Assert.Equal(["-ac", "1", "-ar", "16000", "-c:a", "pcm_f32le", "-f", "f32le", "-"], args.TakeLast(9));
            Assert.Contains("-vn", args);
        }
    }
}
