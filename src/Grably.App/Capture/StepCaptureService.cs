using System.IO;
using System.Windows;
using Grably.App.Editor;
using Grably.App.Imaging;
using Grably.App.Library;
using Grably.App.Recording;
using Grably.App.Shell;
using Grably.Core;
using Grably.Core.Annotations;
using Grably.Core.Capture;
using Grably.Core.Geometry;
using Grably.Core.Imaging;
using Grably.Core.Settings;
using Grably.Platform.Display;
using Microsoft.Extensions.Logging;

namespace Grably.App.Capture;

/// <summary>
/// Step capture: pick an area, take a picture at every click in it, then open one guide with a numbered marker at
/// each click in the editor. Running it again (the hotkey) while it runs finishes it.
/// </summary>
public sealed class StepCaptureService(
    ScreenshotService screenshots, RecordingController recording, AppSources apps, EditorService editors, LibraryService library,
    CaptureFileNames fileNames, SettingsStore settings, AppPaths paths, UserNotifications notifications, ILogger<StepCaptureService> logger)
{
    private TaskCompletionSource<bool>? _running;

    /// <summary>Starts a step capture, or finishes the one running.</summary>
    public Task ToggleAsync()
    {
        if (_running is { } running)
        {
            running.TrySetResult(true);
            return Task.CompletedTask;
        }

        // A recording watches clicks for its click effects, and Windows gives a process only one place to hear them.
        if (recording.State != RecordingState.Idle)
        {
            notifications.Show("Step capture is not available while recording. Stop the recording first.");
            return Task.CompletedTask;
        }

        return CaptureAsync();
    }

    private Task CaptureAsync() => screenshots.RunExclusiveAsync(async () =>
    {
        var picked = await screenshots.PickAreaAsync("Select the area to take steps in, or click a window. Esc cancels.");
        if (picked is null)
        {
            return;
        }

        var area = picked.Area;
        if (StepRecorder.Capacity(area) == 0)
        {
            notifications.Show("That area is too large for a step capture. Pick a smaller one.");
            return;
        }

        var source = apps.Describe(picked.Source);
        var steps = await RecordStepsAsync(area);
        if (steps is null)
        {
            return;
        }

        if (steps.Count == 0)
        {
            notifications.Show("No steps were taken: click inside the area to take each one.");
            return;
        }

        var style = settings.Current.Editor.ToolStyles.TryGetValue(EditorTool.Step, out var s) ? s : null;
        try
        {
            if (steps.Count > 3)
            {
                notifications.Show($"Making the guide of {steps.Count} steps...");
            }

            var guide = await Task.Run(() =>
            {
                var layout = StepGuide.Measure([.. steps.Select(st => st.Shot)]);
                var image = ImageCombiner.Combine(layout.Plan, i => steps[i].Image, layout.Options);
                var document = editors.NewDocument(image, source);
                document.Document.Items.AddRange(StepGuide.Document(layout, style).Items);
                return document;
            });
            logger.LogInformation("Step guide of {Count} step(s), {Width} x {Height}", steps.Count, guide.Original.Width, guide.Original.Height);
            editors.Open(guide);
        }
        catch (ImageTooLargeException ex)
        {
            notifications.Show(ex.Message);
        }

        if (settings.Current.Screenshot.SaveEachStep)
        {
            await SaveEachAsync(steps, area, source);
        }
    });

    /// <summary>Shows the panel and takes steps until Finish (the steps), Cancel (null) or the hotkey (the steps).</summary>
    private async Task<IReadOnlyList<RecordedStep>?> RecordStepsAsync(PixelRect area)
    {
        var monitor = MonitorService.GetMonitors().FirstOrDefault(m => m.Bounds.Contains(area.Center));
        var panel = new StepCaptureWindow(area, monitor?.WorkArea ?? area);
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); // true: finish
        var dispatcher = Application.Current.Dispatcher;
        using var recorder = new StepRecorder(area, panel.Contains);
        var capacity = recorder.MaxCount;
        panel.Update(0, full: false, capacity);
        recorder.StepsChanged += _ => dispatcher.BeginInvoke(() => panel.Update(recorder.Count, recorder.IsFull, capacity));
        recorder.StepFailed += ex =>
        {
            logger.LogWarning(ex, "A step could not be taken");
            dispatcher.BeginInvoke(() => notifications.Show("A step could not be taken. Is the screen locked?"));
        };
        panel.UndoRequested += (_, _) => recorder.UndoLast();
        panel.FinishRequested += (_, _) => done.TrySetResult(true);
        panel.CancelRequested += (_, _) => done.TrySetResult(false);
        _running = done;
        try
        {
            panel.Show();
            recorder.Start();
            logger.LogInformation("Step capture started over {Area} (up to {Capacity} steps)", area, capacity);
            var finish = await done.Task;
            recorder.Stop();
            if (!finish)
            {
                logger.LogInformation("Step capture cancelled with {Count} step(s)", recorder.Count);
                return null;
            }

            return recorder.Steps;
        }
        finally
        {
            _running = null;
            recorder.Stop();
            panel.CloseForGood();
        }
    }

    /// <summary>
    /// "Also save each step": every step as its own screenshot in the Library, as it was (no marker), after the guide
    /// is open. Files are written off the UI thread; a step that fails is reported and the rest are still saved.
    /// </summary>
    private async Task SaveEachAsync(IReadOnlyList<RecordedStep> steps, PixelRect area, CaptureSource source)
    {
        var options = settings.Current.Screenshot;
        var folder = settings.Current.General.ScreenshotsFolder is { Length: > 0 } custom ? custom : paths.DefaultScreenshotsFolder;
        var saved = 0;
        foreach (var step in steps)
        {
            try
            {
                var capture = new CaptureResult(step.Image, area, CaptureKind.Region, source, step.TakenAt);
                var bitmap = step.Image.ToBitmapSource(); // frozen: usable on the worker
                var context = new NameContext(capture.CapturedAt, source.AppName ?? source.ProcessName, CaptureNaming.KindWord(capture.Kind), bitmap.PixelWidth, bitmap.PixelHeight);
                var path = fileNames.NewPath(folder, options.FileNamePattern, context, ImageOutput.Extension(options.Format));
                await Task.Run(() => ImageOutput.Save(bitmap, path, options.Format, options.JpegQuality));
                library.AddCapture(capture, path, bitmap);
                saved++;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.LogWarning(ex, "Could not save a step");
            }
        }

        logger.LogInformation("Saved {Saved} of {Count} step(s) on their own", saved, steps.Count);
        if (saved < steps.Count)
        {
            notifications.Show($"{steps.Count - saved} of {steps.Count} steps could not be saved on their own.");
        }
    }
}