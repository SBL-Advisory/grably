using Grably.Core.Speech;
using Microsoft.Extensions.Logging;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace Grably.Platform.Speech;

/// <summary>Speech recognition cannot run on this PC (a missing Visual C++ runtime, or a damaged install).</summary>
public sealed class SpeechUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Turns speech into timed text on this PC with Whisper (whisper.cpp through Whisper.net, on the CPU). Nothing leaves
/// the PC, and the text is never logged: only lengths and timings are.
/// </summary>
public sealed class Transcriber(ILogger logger)
{
    /// <summary>Samples per second the model takes (mono floats).</summary>
    public const int SampleRate = 16_000;

    static Transcriber()
    {
        // The CPU build first; the build without AVX for older processors (the loader moves on when one cannot load).
        RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx];
    }

    /// <summary>
    /// What was said in <paramref name="samples"/> (16 kHz mono). <paramref name="language"/> is a Whisper code or
    /// <see cref="SpeechLanguages.Automatic"/>. <paramref name="progress"/> gets 0 to 1.
    /// </summary>
    /// <exception cref="SpeechUnavailableException">Whisper cannot run here.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public async Task<Transcript> TranscribeAsync(
        string modelPath, ReadOnlyMemory<float> samples, string language, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        if (samples.Length < SampleRate / 2)
        {
            return new Transcript([]); // under half a second: nothing to hear
        }

        var started = DateTime.UtcNow;
        WhisperFactory factory;
        try
        {
            factory = WhisperFactory.FromPath(modelPath);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Speech recognition could not start");
            throw new SpeechUnavailableException(
                ex is WhisperModelLoadException
                    ? "The speech model could not be read. Remove it in Settings and make captions again to download it afresh."
                    : "Speech recognition could not start on this PC. Installing the Microsoft Visual C++ Redistributable (x64) usually fixes this.",
                ex);
        }

        using (factory)
        {
            var builder = factory.CreateBuilder()
                .WithThreads(Math.Clamp(Environment.ProcessorCount - 1, 1, 8))
                .WithProgressHandler(percent => progress?.Report(Math.Clamp(percent / 100.0, 0, 1)));
            builder = language == SpeechLanguages.Automatic ? builder.WithLanguageDetection() : builder.WithLanguage(language);
            await using var processor = builder.Build();
            var segments = new List<TranscriptSegment>();
            await foreach (var segment in processor.ProcessAsync(samples, cancellationToken))
            {
                var text = segment.Text.Trim();
                if (text.Length > 0 && !IsNoise(text))
                {
                    segments.Add(new TranscriptSegment(segment.Start, segment.End, text));
                }
            }

            logger.LogInformation(
                "Transcribed {Seconds:0} s of sound into {Count} caption(s) in {Elapsed:0.0} s",
                samples.Length / (double)SampleRate, segments.Count, (DateTime.UtcNow - started).TotalSeconds);
            return new Transcript(segments);
        }
    }

    /// <summary>
    /// Whisper's markers for sound that is not speech ("[BLANK_AUDIO]", "(music)"), which are not captions. Only a
    /// single marker: "[Music] hello [Music]" is speech.
    /// </summary>
    private static bool IsNoise(string text) =>
        System.Text.RegularExpressions.Regex.IsMatch(text, @"^(\[[^\[\]]*\]|\([^()]*\))$");
}
