using System.IO;
using System.Net.Http;
using Grably.App.Library;
using Grably.App.Shell;
using Grably.Core;
using Grably.Core.Recording;
using Grably.Core.Settings;
using Grably.Core.Speech;
using Grably.Platform.Recording;
using Grably.Platform.Speech;
using Microsoft.Extensions.Logging;

namespace Grably.App.Captions;

/// <summary>
/// Makes captions for recordings, one at a time, on this PC: the speech model is downloaded the first time, each
/// video gets an SRT beside it, and what was said becomes searchable in the Library. What was said is never logged.
/// Runs on the UI thread's context; the heavy work is on the thread pool.
/// </summary>
public sealed class CaptionService(
    SettingsStore settings, AppPaths paths, LibraryService library, UserNotifications notifications, ILogger<CaptionService> logger)
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromHours(2) };

    private readonly List<string> _waiting = [];
    private readonly SpeechModelStore _models = new(paths.ModelsFolder, Http, logger);
    private CancellationTokenSource? _work;
    private Task? _running;

    /// <summary>The work, the download or its progress changed (for the Settings card).</summary>
    public event EventHandler? Changed;

    /// <summary>What is happening now, for the Settings card: null when idle.</summary>
    public string? Status { get; private set; }

    /// <summary>0 to 1 for <see cref="Status"/>.</summary>
    public double Progress { get; private set; }

    public bool IsBusy => _running is not null;

    public SpeechModelStore Models => _models;

    /// <summary>Makes captions for <paramref name="videos"/> after any already waiting. Videos already waiting are not added twice.</summary>
    public void Make(IEnumerable<string> videos)
    {
        var added = 0;
        foreach (var video in videos)
        {
            if (!_waiting.Any(v => Same(v, video)))
            {
                _waiting.Add(video);
                added++;
            }
        }

        if (added == 0)
        {
            notifications.Show("Captions for that recording are already being made.");
            return;
        }

        if (_running is null)
        {
            _running = RunAsync();
        }
        else
        {
            notifications.Show("Captions will be made after the ones being made now.");
        }
    }

    /// <summary>A recording was saved: makes its captions when the setting says so.</summary>
    public void RecordingSaved(string video)
    {
        if (settings.Current.Recording.CaptionNewRecordings)
        {
            Make([video]);
        }
    }

    /// <summary>Stops the download or the captions being made, and forgets the ones waiting.</summary>
    public void Cancel()
    {
        _waiting.Clear();
        _work?.Cancel();
    }

    /// <summary>Deletes a downloaded model; refused while captions are being made.</summary>
    public bool RemoveModel(SpeechModel model)
    {
        if (IsBusy)
        {
            notifications.Show("Wait for the captions being made, or stop them, before removing the speech model.");
            return false;
        }

        try
        {
            _models.Remove(model);
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not remove the speech model");
            notifications.Show($"The speech model could not be removed: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// The trimmed export of <paramref name="video"/> gets captions too when the video has them: the video's SRT with
    /// the cut parts left out and the times moved to match. Returns whether captions were written.
    /// </summary>
    public bool WriteTrimmed(string video, EditList edits, string export)
    {
        var source = Srt.PathFor(video);
        if (!File.Exists(source))
        {
            return false;
        }

        try
        {
            var trimmed = Srt.Read(File.ReadAllText(source)).Through(edits);
            File.WriteAllText(Srt.PathFor(export), Srt.Write(trimmed), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            library.SetTranscript(export, trimmed.Text);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not write the captions of an export");
            return false;
        }
    }

    private async Task RunAsync()
    {
        // Always yield first: _running is assigned when this returns, so a run that ended without ever waiting would
        // otherwise clear it before it is set and leave the service busy for good.
        await Task.Yield();
        using var work = new CancellationTokenSource();
        _work = work;
        try
        {
            var choice = settings.Current.Recording;
            var model = SpeechModel.For(choice.CaptionModel);
            if (await ModelAsync(model, work.Token) is not { } modelPath)
            {
                _waiting.Clear(); // the user was told why; nothing can be made without the model
                return;
            }

            var maker = new CaptionMaker(FfmpegLocator.Find(), new Transcriber(logger), logger);
            while (_waiting.Count > 0 && !work.IsCancellationRequested)
            {
                var video = _waiting[0];
                await MakeOneAsync(maker, video, modelPath, choice.CaptionLanguage, work.Token);
                if (!work.IsCancellationRequested)
                {
                    _waiting.Remove(video);
                }
            }
        }
        catch (FileNotFoundException ex)
        {
            logger.LogError(ex, "Captions need ffmpeg");
            notifications.Show("Captions need ffmpeg, which is missing from this installation of Grably.");
            _waiting.Clear();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Nobody awaits this task: anything unexpected is logged and told here, never lost.
            logger.LogError(ex, "Making captions failed");
            notifications.Show($"Captions could not be made: {ex.Message}");
            _waiting.Clear();
        }
        finally
        {
            _work = null;
            _running = null;
            SetStatus(null, 0);
        }

        // Videos asked for while a stopped run was winding down still get their captions.
        if (_waiting.Count > 0)
        {
            _running = RunAsync();
        }
    }

    /// <summary>The model's path, downloading it first; null after telling the user why not.</summary>
    private async Task<string?> ModelAsync(SpeechModel model, CancellationToken cancellationToken)
    {
        if (_models.IsInstalled(model))
        {
            return _models.PathOf(model);
        }

        notifications.Show($"Downloading the speech model for captions ({model.SizeText}). This happens once.");
        try
        {
            var progress = new Progress<double>(p => SetStatus($"Downloading the speech model ({model.SizeText})", p));
            SetStatus($"Downloading the speech model ({model.SizeText})", 0);
            return await _models.EnsureAsync(model, progress, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            notifications.Show("The speech model download was stopped. It goes on from there next time.");
        }
        catch (InvalidDataException ex)
        {
            notifications.Show(ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "The speech model could not be downloaded");
            notifications.Show("The speech model could not be downloaded. Check the internet connection and make captions again.");
        }

        return null;
    }

    private async Task MakeOneAsync(CaptionMaker maker, string video, string modelPath, string language, CancellationToken cancellationToken)
    {
        var name = Path.GetFileName(video);
        if (!File.Exists(video))
        {
            notifications.Show($"{name} is no longer on disk.");
            return;
        }

        var status = $"Making captions for {name}";
        SetStatus(status, 0);
        notifications.Show($"{status}...");
        try
        {
            var progress = new Progress<double>(p => SetStatus(status, p));
            var transcript = await maker.MakeAsync(video, modelPath, language, progress: progress, cancellationToken: cancellationToken);
            library.SetTranscript(video, transcript.Text);
            notifications.Show(transcript.IsEmpty
                ? $"No speech was heard in {name}, so its captions are empty."
                : $"Captions saved as {Path.GetFileName(Srt.PathFor(video))}");
        }
        catch (OperationCanceledException)
        {
            notifications.Show($"Captions for {name} were stopped.");
        }
        catch (SpeechUnavailableException ex)
        {
            notifications.Show(ex.Message);
            Cancel(); // the next ones would fail the same way
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Captions could not be made");
            notifications.Show($"Captions for {name} could not be made: {ex.Message}");
        }
    }

    private void SetStatus(string? status, double progress)
    {
        Status = status;
        Progress = progress;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static bool Same(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
}
