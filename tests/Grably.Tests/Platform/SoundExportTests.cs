using Grably.Core.Recording;
using Grably.Core.Settings;
using Grably.Platform.Recording;
using Microsoft.Extensions.Logging.Abstractions;

namespace Grably.Tests.Platform;

/// <summary>Runs the bundled ffmpeg (tagged Desktop with the other tests that need it).</summary>
[Trait("Category", "Desktop")]
public sealed class SoundExportTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "grably-tests", Guid.NewGuid().ToString("N"));
    private readonly string _ffmpeg = FfmpegLocator.Find();

    public SoundExportTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private async Task<string> MakeAsync(string name, params string[] inputs)
    {
        var file = Path.Combine(_folder, name);
        var args = new List<string> { "-hide_banner", "-loglevel", "error" };
        foreach (var input in inputs)
        {
            args.AddRange(["-f", "lavfi", "-i", input]);
        }

        args.AddRange(["-t", "3", "-c:v", "mpeg4", "-c:a", "aac", "-shortest", "-f", "mp4", "-y", file]);
        var (code, errors) = await FfmpegProcess.RunAsync(_ffmpeg, args, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        Assert.True(code == 0, errors);
        return file;
    }

    private VideoExporter Exporter() => new(_ffmpeg, new EncoderProbe(_ffmpeg), NullLogger.Instance);

    [Fact]
    public async Task The_sound_of_a_recording_is_saved_alone_and_reads_back_as_sound_only()
    {
        var video = await MakeAsync("talk.mp4", "testsrc2=size=320x240:rate=30", "sine=frequency=440:sample_rate=48000");
        var output = Path.Combine(_folder, "talk.m4a");

        var error = await Exporter().ExportAsync(video, new EditList(TimeSpan.FromSeconds(3), [new TimeRange(TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(2))]),
            new ExportSettings(ExportFormat.Audio), VideoQuality.High, output, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Null(error);
        Assert.False(File.Exists(output + ".part"));
        var sound = await VideoTools.ProbeAsync(_ffmpeg, output, TestContext.Current.CancellationToken);
        Assert.False(sound.HasVideo);
        Assert.True(sound.HasAudio);
        Assert.InRange(sound.Duration.TotalSeconds, 1.45, 1.6);

        // A file of sound alone cannot be exported as a video.
        Assert.NotNull(await Exporter().ExportAsync(output, EditList.Whole(sound.Duration), new ExportSettings(ExportFormat.Gif), VideoQuality.High, Path.Combine(_folder, "x.gif"), cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_recording_without_sound_has_no_sound_to_save()
    {
        var video = await MakeAsync("silent.mp4", "testsrc2=size=320x240:rate=30");
        var output = Path.Combine(_folder, "silent.m4a");

        var error = await Exporter().ExportAsync(video, EditList.Whole(TimeSpan.FromSeconds(3)), new ExportSettings(ExportFormat.Audio), VideoQuality.High, output, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("This recording has no sound.", error);
        Assert.False(File.Exists(output));
    }
}
