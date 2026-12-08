using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Grably.App.Editor;
using Grably.App.Imaging;
using Grably.App.Library;
using Grably.App.Shell;
using Grably.Core;
using Grably.Core.Capture;
using Grably.Core.Library;
using Grably.Core.Recording;
using Grably.Core.Settings;
using Grably.Platform.Recording;
using Microsoft.Extensions.Logging;

namespace Grably.App.Trim;

/// <summary>
/// Opens trim windows (one per video) and does the work behind them: keeping each video's edits, exporting, adding
/// exports to the library and sending a frame to the image editor.
/// </summary>
public sealed class TrimService(
    SettingsStore settings, AppPaths paths, LibraryService library, EditorService editors, UserNotifications notifications,
    Captions.CaptionService captions, ILogger<TrimService> logger)
{
    private readonly List<TrimWindow> _open = [];
    private EncoderProbe? _probe;

    /// <summary>Recordings whose sound the Library is saving (outside any trim window), and how to stop them.</summary>
    private readonly List<string> _savingSound = [];
    private readonly CancellationTokenSource _soundCancel = new();

    /// <summary>Whether <paramref name="video"/> is open in a trim window (which keeps the file open for playback).</summary>
    public bool IsOpen(string? video) => video is not null && _open.Any(w => SamePath(w.VideoPath, video));

    /// <summary>Opens the trim editor for a video, or brings its window forward when it is already open.</summary>
    public void Open(string video)
    {
        if (_open.FirstOrDefault(w => SamePath(w.VideoPath, video)) is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized)
            {
                existing.WindowState = WindowState.Normal;
            }

            existing.Activate();
            return;
        }

        if (!File.Exists(video))
        {
            notifications.Show($"{Path.GetFileName(video)} is no longer on disk.");
            return;
        }

        string ffmpeg;
        try
        {
            ffmpeg = FfmpegLocator.Find();
        }
        catch (FileNotFoundException ex)
        {
            logger.LogError(ex, "Trimming needs ffmpeg");
            notifications.Show("Trimming needs ffmpeg, which is missing from this installation of Grably.");
            return;
        }

        logger.LogInformation("Opening the trim editor");
        var window = new TrimWindow(this, video, ffmpeg, logger);
        _open.Add(window);
        window.Closed += (_, _) => _open.Remove(window);
        Views.WindowPlacement.CenterOnMonitor(window);
        window.Show();
        _ = window.LoadAsync();
    }

    /// <summary>Before quitting: running exports are stopped (their unfinished files removed) only if the user agrees.</summary>
    public async Task<bool> ConfirmExitAsync()
    {
        var exporting = _open.Where(w => w.IsExporting).ToList();
        if (exporting.Count == 0 && _savingSound.Count == 0)
        {
            return true;
        }

        if (MessageBox.Show("An export is still running. Stop it and quit?", "Grably", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            return false;
        }

        _soundCancel.Cancel(); // stops ffmpeg and removes the unfinished file
        await Task.WhenAll(exporting.Select(w => w.StopExportAsync()));
        return true;
    }

    /// <summary>Windows is signing out: running exports stop without a prompt (sign-out would not wait for one).</summary>
    public void SessionEnding()
    {
        _soundCancel.Cancel();
        foreach (var window in _open)
        {
            window.SessionEnding();
        }
    }

    internal EditList? LoadEdits(string video, TimeSpan duration)
    {
        try
        {
            return TrimEdits.Load(paths.TrimsFolder, video, duration);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not read the saved edits of a video");
            return null;
        }
    }

    internal void SaveEdits(string video, EditList edits)
    {
        try
        {
            TrimEdits.Save(paths.TrimsFolder, video, edits);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The edits still apply in this window and its exports; only reopening later would not find them.
            logger.LogWarning(ex, "Could not save the edits of a video");
        }
    }

    /// <summary>The probe is shared, so each output size is tested once per run of the app.</summary>
    internal VideoExporter Exporter(string ffmpeg) => new(ffmpeg, _probe ??= new EncoderProbe(ffmpeg, logger), logger);

    internal VideoQuality Quality => settings.Current.Recording.Quality;

    /// <summary>A free name beside the video: one being written (its .part file) is taken too, so two exports never share it.</summary>
    internal string ExportPathFor(string video, ExportFormat format) =>
        CaptureNaming.ExportPath(
            video, format switch { ExportFormat.Gif => "gif", ExportFormat.Audio => "m4a", _ => "mp4" },
            path => File.Exists(path) || File.Exists(path + ".part"));

    /// <summary>
    /// Saves the whole sound of <paramref name="video"/> as an M4A beside it, which joins the library. Returns the new
    /// file, or null after telling the user why not (no sound, no ffmpeg, the export failed).
    /// </summary>
    public async Task<string?> ExportSoundAsync(string video)
    {
        if (_savingSound.Any(v => SamePath(v, video)))
        {
            notifications.Show($"The sound of {Path.GetFileName(video)} is already being saved.");
            return null;
        }

        string ffmpeg;
        try
        {
            ffmpeg = FfmpegLocator.Find();
        }
        catch (FileNotFoundException ex)
        {
            logger.LogError(ex, "Saving sound needs ffmpeg");
            notifications.Show("Saving the sound needs ffmpeg, which is missing from this installation of Grably.");
            return null;
        }

        _savingSound.Add(video);
        string? output = null;
        string? error;
        var cancelled = false;
        try
        {
            notifications.Show($"Saving the sound of {Path.GetFileName(video)}...");
            output = ExportPathFor(video, ExportFormat.Audio);
            var info = await VideoTools.ProbeAsync(ffmpeg, video, _soundCancel.Token);
            error = info.HasAudio
                ? await Exporter(ffmpeg).ExportAsync(video, EditList.Whole(info.Duration), new ExportSettings(ExportFormat.Audio), Quality, output, cancellationToken: _soundCancel.Token)
                : "This recording has no sound.";
        }
        catch (OperationCanceledException)
        {
            (error, cancelled) = (null, true); // Grably is quitting; the unfinished file is gone
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Saving the sound of a recording failed");
            error = $"The sound could not be saved: {ex.Message}";
        }
        finally
        {
            _savingSound.Remove(video);
        }

        if (cancelled)
        {
            return null;
        }

        if (error is not null)
        {
            notifications.Show($"{Path.GetFileName(video)}: {error}");
            return null;
        }

        await AddToLibraryAsync(ffmpeg, video, output!, ExportFormat.Audio);
        notifications.Show($"Sound saved as {Path.GetFileName(output)}");
        return output;
    }

    internal void Notify(string message) => notifications.Show(message);

    /// <summary>Captions are made for the video (the trim window's Captions button).</summary>
    internal void MakeCaptions(string video) => captions.Make([video]);

    /// <summary>An exported video gets the source's captions, trimmed like it; true when it had some.</summary>
    internal bool WriteTrimmedCaptions(string video, EditList edits, string export) => captions.WriteTrimmed(video, edits, export);

    /// <summary>A frame of <paramref name="video"/> opens in the image editor, remembering the app the video shows.</summary>
    internal void EditFrame(BitmapSource frame, string video) => editors.OpenImage(frame, library.SourceOf(video));

    /// <summary>
    /// A finished export of <paramref name="video"/> joins the library, with a thumbnail of its first frame and the
    /// app the video was recorded from.
    /// </summary>
    internal async Task AddToLibraryAsync(string ffmpeg, string video, string file, ExportFormat format)
    {
        try
        {
            var info = await VideoTools.ProbeAsync(ffmpeg, file);
            var frame = format == ExportFormat.Audio ? await WaveformAsync(ffmpeg, file) : await FirstFrameAsync(ffmpeg, file, info);
            library.AddRecording(
                file, info.Duration, info.Width, info.Height, frame, library.SourceOf(video), DateTime.Now,
                format switch { ExportFormat.Gif => LibraryItemKind.Gif, ExportFormat.Audio => LibraryItemKind.Audio, _ => LibraryItemKind.Recording });
            logger.LogInformation("Export added to the library ({Format}, {Duration})", format, info.Duration);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The export itself is saved and shown in the window; only its library entry is missing.
            logger.LogWarning(ex, "Could not add the export to the library");
        }
    }

    private static async Task<BitmapSource?> FirstFrameAsync(string ffmpeg, string file, MediaInfo info)
    {
        var bytes = await VideoTools.FrameAsync(ffmpeg, file, 0, info.FrameRate, LibraryService.ThumbnailWidth * 2);
        return bytes is null ? null : await Task.Run(() => BitmapConversion.Decode(bytes));
    }

    /// <summary>A sound's thumbnail: the picture of its wave, as on the trim editor's timeline.</summary>
    private async Task<BitmapSource?> WaveformAsync(string ffmpeg, string file)
    {
        var picture = Path.Combine(Path.GetTempPath(), $"grably-wave-{Guid.NewGuid():N}.png");
        try
        {
            if (!await VideoTools.WaveformAsync(ffmpeg, file, LibraryService.ThumbnailWidth * 2, LibraryService.ThumbnailHeight * 2, picture))
            {
                return null;
            }

            var bytes = await File.ReadAllBytesAsync(picture);
            return await Task.Run(() => BitmapConversion.Decode(bytes));
        }
        finally
        {
            try
            {
                File.Delete(picture);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug(ex, "Could not delete a waveform picture");
            }
        }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
}
