using System.Net.Http;
using Grably.Core;
using Grably.Core.Recording;
using Grably.Core.Speech;
using Grably.Platform.Recording;
using Grably.Platform.Speech;
using Windows.Media.SpeechSynthesis;
using Windows.Storage.Streams;

namespace Grably.DevCli;

/// <summary>Captions from the terminal: a self-test with a spoken test video, or the captions of a given video.</summary>
internal static class TranscribeCommands
{
    private const string Sentence = "Grably makes captions on this computer. The quick brown fox jumps over the lazy dog.";

    /// <summary>
    /// <c>transcribe --selftest [--model path] [--better] [--keep]</c>: Windows speech synthesis says a known sentence
    /// into a test video with two sound tracks (speech, and a silent one, as with a microphone), then captions are made
    /// as the app makes them. PASS when most of the words come back, the SRT is beside the video with sensible times,
    /// and the log never holds a word of it. <c>transcribe video [--language xx]</c> makes a video's captions.
    /// </summary>
    public static int Transcribe(string[] args)
    {
        var ffmpeg = FfmpegLocator.Find();
        var paths = AppPaths.FromEnvironment();
        var logger = new StreamCommands.CapturingLogger();
        var model = args.Contains("--better") ? SpeechModel.Better : SpeechModel.Standard;
        var modelPath = RecordingCommands.OptionValue(args, "--model") ?? EnsureModel(paths, model, logger);
        var maker = new CaptionMaker(ffmpeg, new Transcriber(logger), logger);
        var language = RecordingCommands.OptionValue(args, "--language") ?? SpeechLanguages.Automatic;

        if (!args.Contains("--selftest"))
        {
            var video = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal) && a != modelPath && a != language)
                ?? throw new ArgumentException("transcribe expects a video file or --selftest.");
            var made = maker.MakeAsync(video, modelPath, language, progress: new ConsoleProgress()).GetAwaiter().GetResult();
            Console.WriteLine($"PASS {made.Segments.Count} caption(s) in {Srt.PathFor(video)}");
            return 0;
        }

        var folder = Path.Combine(paths.LocalRoot, "transcribe-test");
        Directory.CreateDirectory(folder);
        var wav = Path.Combine(folder, "speech.wav");
        var videoFile = Path.Combine(folder, "spoken.mp4");
        Speak(Sentence, wav);
        MakeVideo(ffmpeg, wav, videoFile);

        var failures = 0;
        var started = DateTime.UtcNow;
        var transcript = maker.MakeAsync(videoFile, modelPath, SpeechLanguages.Automatic, progress: new ConsoleProgress()).GetAwaiter().GetResult();
        Console.WriteLine($"INFO captions made in {(DateTime.UtcNow - started).TotalSeconds:0.0} s");

        var expected = Words(Sentence);
        var heard = Words(transcript.Text).ToHashSet();
        var found = expected.Count(heard.Contains);
        failures += RecordingCommands.Check(found >= expected.Count * 0.8, $"{found} of {expected.Count} words recognised");

        var srt = Srt.PathFor(videoFile);
        failures += RecordingCommands.Check(File.Exists(srt), "captions saved beside the video as .srt");
        var read = File.Exists(srt) ? Srt.Read(File.ReadAllText(srt)) : new Transcript([]);
        var duration = VideoTools.ProbeAsync(ffmpeg, videoFile).GetAwaiter().GetResult().Duration;
        failures += RecordingCommands.Check(
            read.Segments.Count > 0 && read.Segments.All(s => s.Start >= TimeSpan.Zero && s.End > s.Start && s.End <= duration + TimeSpan.FromSeconds(1)),
            $"{read.Segments.Count} caption(s) with times inside the video's {duration.TotalSeconds:0.0} s");
        failures += RecordingCommands.Check(Words(read.Text).SequenceEqual(Words(transcript.Text)), "the SRT reads back as the same text");

        // Words only the speech has (the log rightly says "captions").
        string[] spoken = ["quick", "brown", "fox", "jumps", "lazy", "computer"];
        var leaked = logger.Lines.Where(l => spoken.Any(w => Words(l).Contains(w))).ToList();
        failures += RecordingCommands.Check(leaked.Count == 0, leaked.Count == 0 ? "no word of the speech in the log" : $"speech in the log: {leaked.Count} line(s)");

        if (!args.Contains("--keep"))
        {
            Directory.Delete(folder, recursive: true);
        }

        Console.WriteLine(failures == 0 ? "PASS transcribe --selftest: captions are made on this PC" : $"FAIL transcribe --selftest: {failures} check(s) failed");
        return failures == 0 ? 0 : 1;
    }

    private static string EnsureModel(AppPaths paths, SpeechModel model, StreamCommands.CapturingLogger logger)
    {
        using var http = new HttpClient();
        var store = new SpeechModelStore(Path.Combine(paths.LocalRoot, "models"), http, logger);
        if (!store.IsInstalled(model))
        {
            Console.WriteLine($"INFO downloading the {model.Size} speech model ({model.SizeText})");
        }

        return store.EnsureAsync(model, new ConsoleProgress()).GetAwaiter().GetResult();
    }

    /// <summary>Lower-case words without punctuation.</summary>
    private static List<string> Words(string text) =>
        [.. text.ToLowerInvariant().Split([' ', '.', ',', '!', '?', ';', ':', '"', '-', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)];

    private static void Speak(string text, string wav)
    {
        using var synth = new SpeechSynthesizer();
        using var stream = synth.SynthesizeTextToStreamAsync(text).AsTask().GetAwaiter().GetResult();
        using var reader = new DataReader(stream.GetInputStreamAt(0));
        var size = (uint)stream.Size;
        reader.LoadAsync(size).AsTask().GetAwaiter().GetResult();
        var bytes = new byte[size];
        reader.ReadBytes(bytes);
        File.WriteAllBytes(wav, bytes);
    }

    /// <summary>A small test picture with the speech, plus a second, silent track (as a recording with a microphone has).</summary>
    private static void MakeVideo(string ffmpeg, string wav, string video)
    {
        var (exit, errors) = FfmpegProcess.RunAsync(
            ffmpeg,
            [
                "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=s=320x240:r=10", "-i", wav,
                "-filter_complex", "[1:a]apad=pad_dur=1[speech];[1:a]volume=0,apad=pad_dur=1[quiet]",
                "-map", "0:v", "-map", "[speech]", "-map", "[quiet]", "-shortest",
                "-c:v", "mpeg4", "-c:a", "aac", "-y", video,
            ],
            TimeSpan.FromMinutes(1)).GetAwaiter().GetResult();
        if (exit != 0)
        {
            throw new InvalidOperationException($"The test video could not be made: {errors}");
        }
    }

    private sealed class ConsoleProgress : IProgress<double>
    {
        private int _shown = -1;

        public void Report(double value)
        {
            var percent = (int)(value * 100) / 10 * 10;
            if (percent != Interlocked.Exchange(ref _shown, percent))
            {
                Console.WriteLine($"INFO {percent} %");
            }
        }
    }
}
