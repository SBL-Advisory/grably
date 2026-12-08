using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace Grably.Core.Speech;

/// <summary>Which speech model makes captions: a trade between download size, speed and accuracy.</summary>
public enum SpeechModelSize
{
    /// <summary>Whisper base: quick, good for clear speech.</summary>
    Standard,

    /// <summary>Whisper small: about three times the size and time, fewer mistakes.</summary>
    Better,
}

/// <summary>A Whisper model file (whisper.cpp's GGML format, MIT licence), pinned to one commit and checked by hash.</summary>
public sealed record SpeechModel(SpeechModelSize Size, string FileName, Uri Url, long Bytes, string Sha256)
{
    // The ggerganov/whisper.cpp model repository on Hugging Face, at a fixed commit: a later upload under the same name
    // would not match the hash anyway, and a pinned commit keeps the URL working until the hash changes on purpose.
    private const string Commit = "5359861c739e955e79d9a303bcbc70fb988958b1";

    public static readonly SpeechModel Standard = new(
        SpeechModelSize.Standard, "ggml-base-q8_0.bin",
        new Uri($"https://huggingface.co/ggerganov/whisper.cpp/resolve/{Commit}/ggml-base-q8_0.bin"),
        81_768_585, "c577b9a86e7e048a0b7eada054f4dd79a56bbfa911fbdacf900ac5b567cbb7d9");

    public static readonly SpeechModel Better = new(
        SpeechModelSize.Better, "ggml-small-q8_0.bin",
        new Uri($"https://huggingface.co/ggerganov/whisper.cpp/resolve/{Commit}/ggml-small-q8_0.bin"),
        264_464_607, "49c8fb02b65e6049d5fa6c04f81f53b867b5ec9540406812c643f177317f779f");

    public static SpeechModel For(SpeechModelSize size) => size == SpeechModelSize.Better ? Better : Standard;

    /// <summary>"82 MB": the download size as people read it.</summary>
    public string SizeText => $"{Bytes / 1_000_000.0:0} MB";
}

/// <summary>
/// Keeps the speech models in <c>&lt;local&gt;/models</c>. A model is downloaded on first use into a <c>.part</c> file
/// that a later try resumes, checked against its pinned SHA256, and only then given its real name, so a model file
/// that is there is always complete and the expected one.
/// </summary>
public sealed class SpeechModelStore(string folder, HttpClient http, ILogger logger)
{
    /// <summary>A download that receives nothing for this long has stalled, and fails (what it has is kept).</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public string Folder { get; } = folder;

    public string PathOf(SpeechModel model) => Path.Combine(Folder, model.FileName);

    public bool IsInstalled(SpeechModel model) => File.Exists(PathOf(model));

    /// <summary>Bytes on disk for <paramref name="model"/>, the finished file or what has been downloaded so far.</summary>
    public long BytesOnDisk(SpeechModel model)
    {
        var file = new FileInfo(PathOf(model));
        var part = new FileInfo(PathOf(model) + ".part");
        return file.Exists ? file.Length : part.Exists ? part.Length : 0;
    }

    /// <summary>
    /// The model's path, downloading it first when it is not there yet. <paramref name="progress"/> gets 0 to 1.
    /// </summary>
    /// <exception cref="OperationCanceledException">Cancelled; what was downloaded is kept for next time.</exception>
    /// <exception cref="InvalidDataException">The download did not match the pinned hash (it is deleted).</exception>
    /// <exception cref="HttpRequestException">The server could not be reached, refused, stalled or stopped early.</exception>
    /// <remarks>One download of a model at a time: a second caller meanwhile gets an <see cref="IOException"/>.</remarks>
    public async Task<string> EnsureAsync(SpeechModel model, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var path = PathOf(model);
        if (File.Exists(path))
        {
            return path;
        }

        Directory.CreateDirectory(Folder);
        var part = path + ".part";
        var have = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (have > model.Bytes)
        {
            File.Delete(part);
            have = 0;
        }

        if (have < model.Bytes)
        {
            have = await DownloadAsync(model, part, have, progress, cancellationToken);
        }

        if (have < model.Bytes)
        {
            // The server ended early: keep what came for the next try.
            throw new HttpRequestException("The download ended before the whole speech model arrived.");
        }

        progress?.Report(1);
        if (have != model.Bytes || !await HashMatchesAsync(part, model.Sha256, cancellationToken))
        {
            File.Delete(part);
            logger.LogWarning("The downloaded speech model {File} was not the expected file and was removed", model.FileName);
            throw new InvalidDataException("The speech model that was downloaded is not the expected file. Try again later.");
        }

        File.Move(part, path, overwrite: true);
        logger.LogInformation("Speech model {File} is ready ({Bytes} bytes)", model.FileName, model.Bytes);
        return path;
    }

    /// <summary>Deletes the model and any unfinished download of it.</summary>
    public void Remove(SpeechModel model)
    {
        foreach (var file in new[] { PathOf(model), PathOf(model) + ".part" })
        {
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }

        logger.LogInformation("Removed speech model {File}", model.FileName);
    }

    private async Task<long> DownloadAsync(SpeechModel model, string part, long have, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        // Re-armed after every read: a connection that goes quiet fails instead of waiting for ever.
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        idle.CancelAfter(StallTimeout);
        try
        {
            return await DownloadAsync(model, part, have, progress, idle, cancellationToken);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new HttpRequestException("The download stopped responding.", ex);
        }
    }

    private async Task<long> DownloadAsync(
        SpeechModel model, string part, long have, IProgress<double>? progress, CancellationTokenSource idle, CancellationToken cancellationToken)
    {
        var token = idle.Token;
        using var request = new HttpRequestMessage(HttpMethod.Get, model.Url);
        if (have > 0)
        {
            request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
        }

        logger.LogInformation("Downloading speech model {File} from {Have} of {Bytes} bytes", model.FileName, have, model.Bytes);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (have > 0 && response.StatusCode == System.Net.HttpStatusCode.OK)
        {
            have = 0; // the server sent the whole file instead of the rest
        }
        else if (have > 0 && response.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            return have; // already all there: the hash decides
        }

        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(token);
        await using var target = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
        var buffer = new byte[1 << 16];
        var reported = -1.0;
        int read;
        while ((read = await source.ReadAsync(buffer, token)) > 0)
        {
            idle.CancelAfter(StallTimeout);
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            have += read;
            if (have > model.Bytes)
            {
                break; // more than the pinned size: the hash check refuses it
            }

            var done = (double)have / model.Bytes;
            if (done - reported >= 0.01)
            {
                reported = done;
                progress?.Report(Math.Min(done, 0.99));
            }
        }

        return have;
    }

    private static async Task<bool> HashMatchesAsync(string file, string sha256, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexStringLower(hash) == sha256;
    }
}
