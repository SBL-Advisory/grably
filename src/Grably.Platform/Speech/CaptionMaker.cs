using Grably.Core.Speech;
using Grably.Platform.Recording;
using Microsoft.Extensions.Logging;

namespace Grably.Platform.Speech;

/// <summary>
/// Makes the captions of a video: its sound through the bundled ffmpeg, the speech through <see cref="Transcriber"/>,
/// and an SRT file beside it. The file is written under a temporary name and then renamed, so a half-written SRT
/// never sits beside the video.
/// </summary>
public sealed class CaptionMaker(string ffmpeg, Transcriber transcriber, ILogger logger)
{
    /// <summary>The longest recording captions are made for: an hour of sound is about 230 MB in memory.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromHours(4);

    /// <summary>
    /// Writes <c>&lt;video&gt;.srt</c> (or <paramref name="output"/>) and returns the transcript. Progress goes from 0 to
    /// 1 over reading the sound (the first tenth) and recognising the speech.
    /// </summary>
    /// <exception cref="InvalidDataException">The video's sound could not be read, or it is too long.</exception>
    /// <exception cref="SpeechUnavailableException">Speech recognition cannot run on this PC.</exception>
    /// <exception cref="OperationCanceledException">Cancelled; no SRT is written.</exception>
    public async Task<Transcript> MakeAsync(
        string video, string modelPath, string language, string? output = null,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var info = await VideoTools.ProbeAsync(ffmpeg, video, cancellationToken);
        if (info.Duration > Longest)
        {
            throw new InvalidDataException($"Captions can be made for recordings up to {Longest.TotalHours:0} hours long.");
        }

        progress?.Report(0);
        var samples = await VideoTools.SpeechSamplesAsync(ffmpeg, video, info, Longest, cancellationToken);
        progress?.Report(0.1);
        var speech = new Progress<double>(p => progress?.Report(0.1 + (0.9 * p)));
        var transcript = await Task.Run(
            () => transcriber.TranscribeAsync(modelPath, samples, language, speech, cancellationToken), cancellationToken);

        // Renamed or deleted while the speech was being recognised: an SRT under the old name would belong to nothing.
        if (!File.Exists(video))
        {
            throw new FileNotFoundException("The video was renamed or deleted while its captions were being made.", video);
        }

        var target = output ?? Srt.PathFor(video);
        if (transcript.IsEmpty)
        {
            File.Delete(target); // no speech: no captions file (and none left from before)
            logger.LogInformation("No speech heard; no captions file written");
            progress?.Report(1);
            return transcript;
        }

        var part = target + ".part";
        await File.WriteAllTextAsync(part, Srt.Write(transcript), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true), cancellationToken);
        File.Move(part, target, overwrite: true);
        logger.LogInformation("Captions written beside the video ({Count} caption(s))", transcript.Segments.Count);
        progress?.Report(1);
        return transcript;
    }
}
