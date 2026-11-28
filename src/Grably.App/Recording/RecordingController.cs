using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Grably.App.Capture;
using Grably.App.Library;
using Grably.App.Shell;
using Grably.Core;
using Grably.Core.Capture;
using Grably.Core.Recording;
using Grably.Core.Settings;
using Grably.Platform.Capture;
using Grably.Platform.Display;
using Grably.Platform.Hotkeys;
using Grably.Platform.Recording;
using Grably.Platform.Shell;
using Microsoft.Extensions.Logging;
using MessageBox = System.Windows.MessageBox;

namespace Grably.App.Recording;

public enum RecordingState
{
    Idle,

    /// <summary>Picking the area, the pre-record bar, or the countdown.</summary>
    Preparing,

    Recording,
    Paused,

    /// <summary>Stopping: the last frames, the audio mix, saving.</summary>
    Finishing,
}

/// <summary>
/// The whole recording flow, from the Record hotkey to the saved video. Picks the area (a window that is clicked is
/// followed even when it moves), shows the pre-record bar and the countdown, runs <see cref="ScreenRecorder"/> with
/// the control bar and the area's outline (both left out of the video), then saves the MP4 to the videos folder and
/// adds it to the library. Interrupted recordings are offered back at the next start. Runs on the UI thread.
/// </summary>
public sealed class RecordingController(
    ScreenshotService screenshots, SettingsStore settings, AppPaths paths, HotkeyController hotkeys, GlobalHotkeyService globalHotkeys,
    TrayIconController tray, LibraryService library, Trim.TrimService trims, UserNotifications notifications, StreamKeyStore streamKeys,
    ILogger<RecordingController> logger)
{
    private static readonly Core.Hotkeys.HotkeyGesture Escape = Core.Hotkeys.HotkeyGesture.Parse("Esc");

    /// <summary>Refused this many times without ever going live, the stream key (or the channel) is the likely cause.</summary>
    private const int RefusalsBeforeKeyHint = 3;

    private bool _live;
    private bool _keepLocalCopy = true;
    private bool _keyHintShown;
    private StreamState? _shownStreamState;

    private EncoderProbe? _probe;
    private ScreenRecorder? _recorder;
    private PreRecordWindow? _preRecord;
    private WebcamSource? _camera;
    private WebcamBubble? _bubble;
    private Task? _cameraStart;
    private int _cameraRequest;
    private bool _stopping;
    private RecordingControlBar? _bar;
    private RegionFrameWindow? _frame;
    private CaptureTarget? _target;
    private WindowInfo? _source;
    private DateTime _started;

    public RecordingState State { get; private set; } = RecordingState.Idle;

    public event EventHandler? StateChanged;

    /// <summary>
    /// The Record hotkey and button: start when idle, stop and save when recording. With <paramref name="live"/>
    /// (Go live), a start streams instead, and a second Go live ends the stream. Record pressed during a live stream
    /// asks first: it is an easy key to hit by accident, and ending a public stream cannot be undone.
    /// </summary>
    public async Task ToggleAsync(bool live = false)
    {
        switch (State)
        {
            case RecordingState.Idle:
                await StartAsync(live);
                break;
            case RecordingState.Recording or RecordingState.Paused:
                if (_live && !live
                    && MessageBox.Show("You are live. End the stream?", "Grably", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                {
                    return;
                }

                await StopAsync(save: true);
                break;
            case RecordingState.Finishing:
                notifications.Show("Still saving the last recording.");
                break;
            default:
                logger.LogInformation("Record pressed while {State}; ignored", State);
                break;
        }
    }

    public void TogglePause()
    {
        // A pause hotkey that arrives while stopping or preparing must not touch the recorder or the state.
        if (_recorder is null || _stopping || State is not (RecordingState.Recording or RecordingState.Paused))
        {
            return;
        }

        if (_live)
        {
            notifications.Show("A live stream cannot be paused. Mute the microphone, or end the stream.");
            return;
        }

        if (_recorder.IsPaused)
        {
            _recorder.Resume();
            SetState(RecordingState.Recording);
        }
        else
        {
            _recorder.Pause();
            SetState(RecordingState.Paused);
        }

        UpdateBar();
    }

    /// <summary>
    /// Offers recordings that were interrupted (Grably or Windows stopped mid-recording) for saving. Nothing is ever
    /// deleted without the explicit Delete button, and deleted ones go to the Recycle Bin.
    /// </summary>
    public async Task OfferRecoveryAsync()
    {
        var unsaved = RecordingSession.FindUnsaved(paths.SessionsFolder);
        if (unsaved.Count == 0)
        {
            return;
        }

        var newest = unsaved.Max(s => s.Session.StartedUtc).ToLocalTime();
        var one = unsaved.Count == 1;
        var dialog = new Wpf.Ui.Controls.MessageBox
        {
            Title = "Grably",
            Content = $"Grably found {(one ? "a recording" : $"{unsaved.Count} recordings")} that {(one ? "was" : "were")} not saved because "
                + $"recording was interrupted (the last one started {newest:g}).",
            PrimaryButtonText = one ? "Save it" : "Save them",
            SecondaryButtonText = one ? "Delete it" : "Delete them",
            CloseButtonText = "Later",
        };
        var answer = await dialog.ShowDialogAsync();
        foreach (var (session, folder) in unsaved)
        {
            if (answer == Wpf.Ui.Controls.MessageBoxResult.Primary)
            {
                await SaveAsync(session, folder, session.StartedUtc.ToLocalTime(), duration: null, source: null);
            }
            else if (answer == Wpf.Ui.Controls.MessageBoxResult.Secondary)
            {
                RecycleSession(folder);
            }
        }
    }

    private async Task StartAsync(bool live)
    {
        string? streamKey = null;
        if (live)
        {
            // AppCommands.GoLive checks first and opens Settings; this guards every other way in.
            streamKey = streamKeys.Load();
            if (StreamTarget.Problem(settings.Current.Streaming.Server, streamKey) is { } problem)
            {
                notifications.Show($"Live streaming: {problem} (Settings > Live streaming)");
                return;
            }
        }

        _live = live;
        _keyHintShown = false;
        _shownStreamState = null;
        SetState(RecordingState.Preparing);
        try
        {
            PickedArea? picked = null;
            await screenshots.RunExclusiveAsync(async () =>
                picked = await screenshots.PickAreaAsync(live
                    ? "Drag the area to stream, or click a window or a screen. Esc cancels."
                    : "Drag the area to record, or click a window or a screen. Esc cancels."));
            if (picked is null)
            {
                SetState(RecordingState.Idle);
                return;
            }

            var monitors = MonitorService.GetMonitors();
            var monitor = monitors.FirstOrDefault(m => m.Bounds.Contains(picked.Area.Center)) ?? monitors[0];
            _source = picked.Source;
            _target = picked.Source is { } window ? CaptureTarget.ForWindow(window)
                : monitors.FirstOrDefault(m => m.Bounds == picked.Area) is { } whole ? CaptureTarget.ForMonitor(whole)
                : CaptureTarget.ForRegion(picked.Area, monitors);
            var area = picked.Area.Intersect(monitor.Bounds);
            if (_target.Kind == CaptureTargetKind.Monitor && _target.Crop is not null && area != picked.Area)
            {
                notifications.Show("A recording covers one screen; the part of the area on the other screen is left out.");
            }

            var options = settings.Current.Recording;
            var streaming = settings.Current.Streaming;
            var (liveHeight, liveFps, liveKbps) = StreamQualities.Of(streaming.Quality);
            _frame = new RegionFrameWindow(area);
            _frame.Show();
            var preRecord = _preRecord = new PreRecordWindow(
                area, monitor.WorkArea,
                new PreRecordChoice(
                    options.RecordSystemAudio, options.RecordMicrophone, options.FrameRate, options.ShowEffects, options.WebcamEnabled,
                    options.MicrophoneDeviceId, options.WebcamDeviceId, KeepLocalCopy: streaming.KeepLocalCopy),
                logger,
                live);
            preRecord.CameraChanged += (_, on) =>
            {
                if (on)
                {
                    _cameraStart = StartCameraAsync(area, options, preRecord.CameraId);
                }
                else
                {
                    StopCamera();
                }
            };
            preRecord.CameraDeviceChanged += (_, id) =>
            {
                StopCamera();
                _cameraStart = StartCameraAsync(area, options, id);
            };
            if (options.WebcamEnabled)
            {
                _cameraStart = StartCameraAsync(area, options, options.WebcamDeviceId); // opening a camera takes a second or two: start now
            }

            var choice = await _preRecord.ShowAsync();
            _preRecord = null;
            if (choice is null)
            {
                CloseChrome();
                SetState(RecordingState.Idle);
                return;
            }

            Remember(choice, live);
            _keepLocalCopy = !live || choice.KeepLocalCopy;
            var ffmpeg = FfmpegLocator.Find();
            _probe ??= new EncoderProbe(ffmpeg, logger);
            var maxHeight = live ? liveHeight : options.MaxHeight;
            var frameRate = live ? liveFps : choice.FrameRate;
            var (width, height) = OutputSize.For(area.Width, area.Height, maxHeight);
            var warmUp = _probe.ChooseAsync(width, height, liveKbps: live ? liveKbps : null); // during the countdown, so recording starts the moment it ends
            if (options.ShowCountdown && !await CountdownAsync(area))
            {
                CloseChrome();
                SetState(RecordingState.Idle);
                return;
            }

            await warmUp;
            if (choice.Camera && _cameraStart is { } opening)
            {
                await opening; // usually done by now
            }
            else if (!choice.Camera)
            {
                StopCamera();
            }

            var effects = choice.Effects;
            _started = DateTime.Now;
            _recorder = await ScreenRecorder.StartAsync(
                new RecorderOptions
                {
                    Target = _target,
                    FrameRate = frameRate,
                    Quality = options.Quality,
                    MaxHeight = maxHeight,
                    Stream = live ? new StreamTarget(streaming.Server, streamKey!, liveKbps, choice.KeepLocalCopy) : null,
                    SystemAudio = choice.SystemAudio,
                    SystemAudioDeviceId = options.SystemAudioDeviceId,
                    Microphone = choice.Microphone,
                    MicrophoneDeviceId = choice.MicrophoneId,
                    HighlightCursor = effects && options.HighlightCursor,
                    ShowClicks = effects && options.ShowClicks,
                    Keystrokes = effects ? options.Keystrokes : KeystrokeMode.Off,
                    Webcam = _camera,
                    WebcamScreenRect = _bubble is { } bubble ? () => bubble.ScreenRect : null,
                    WebcamShape = options.WebcamShape,
                    Ffmpeg = ffmpeg,
                    SessionsFolder = paths.SessionsFolder,
                },
                _probe,
                logger);
            foreach (var warning in _recorder.Warnings)
            {
                notifications.Show(warning);
            }

            _recorder.Warning += (_, message) => Application.Current?.Dispatcher.BeginInvoke(() => notifications.Show(message));

            var recorder = _recorder;
            if (live)
            {
                // Raised on ffmpeg's reader threads, possibly after the stop: only the running recorder's state counts.
                _recorder.StreamStateChanged += (_, state) => Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    if (_recorder == recorder && !_stopping)
                    {
                        OnStreamState(recorder, state);
                    }
                });
                notifications.Show("Going live. Your stream shows in YouTube Studio within about 20 seconds.");
            }

            void OnSourceClosed() => Application.Current?.Dispatcher.BeginInvoke(async () =>
            {
                if (_recorder != recorder || _stopping)
                {
                    return; // already stopping (Stop or Discard came first): nothing was saved because of the close
                }

                notifications.Show(!_live ? "The window being recorded was closed, so the recording was saved."
                    : _keepLocalCopy ? "The window being streamed was closed, so the stream ended and the recording was saved."
                    : "The window being streamed was closed, so the stream ended.");
                await StopAsync(save: true, quiet: true);
            });
            _recorder.SourceClosed += (_, _) => OnSourceClosed();
            if (_recorder.IsSourceClosed)
            {
                OnSourceClosed(); // closed while recording was starting, before anyone listened
            }

            _recorder.Failed += (_, error) => Application.Current?.Dispatcher.BeginInvoke(async () =>
            {
                notifications.Show(!_live ? "Recording stopped because of a problem; what was recorded is being saved."
                    : _keepLocalCopy ? "The stream stopped because of a problem; what was recorded is being saved."
                    : "The stream stopped because of a problem.");
                await StopAsync(save: true, quiet: true);
            });

            if (_target.Crop is null)
            {
                CloseFrame(); // a whole screen or a window needs no outline
            }

            _bar = new RecordingControlBar(area, monitor.WorkArea, choice.Microphone && _recorder.Warnings.Count == 0, live);
            _bar.PauseClicked += (_, _) => TogglePause();
            _bar.MuteClicked += (_, _) =>
            {
                _recorder.MicrophoneMuted = !_recorder.MicrophoneMuted;
                UpdateBar();
            };
            _bar.StopClicked += async (_, _) => await StopAsync(save: true);
            _bar.DiscardClicked += async (_, _) =>
            {
                // Paused while asking, so the question is not in the video (and nothing is lost if the answer is No).
                var wasPaused = _recorder.IsPaused;
                _recorder.Pause();
                if (MessageBox.Show("Discard this recording? It will not be saved.", "Grably", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                {
                    await StopAsync(save: false);
                }
                else if (!wasPaused && _recorder is { } still)
                {
                    still.Resume();
                }
            };
            _bar.Show();
            _bar.Ticker(UpdateBar);
            hotkeys.SetRecordingActive(true);
            tray.SetRecording(true);
            SetState(RecordingState.Recording);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "Recording could not start");
            notifications.Show($"Recording could not start: {ex.Message}");
            CloseChrome();
            if (_recorder is not null)
            {
                // It started before something else failed: never leave it recording without any controls.
                SetState(RecordingState.Recording);
                await StopAsync(save: true);
                return;
            }

            hotkeys.SetRecordingActive(false);
            tray.SetRecording(false);
            SetState(RecordingState.Idle);
        }
    }

    /// <summary>Exit was chosen: a running recording is stopped and saved first, if the user agrees. False to stay.</summary>
    public async Task<bool> ConfirmExitAsync()
    {
        if (State is RecordingState.Idle)
        {
            return true;
        }

        if (State is RecordingState.Preparing or RecordingState.Finishing)
        {
            notifications.Show(State == RecordingState.Finishing ? "Still saving the last recording." : "Finish or cancel the recording first.");
            return false;
        }

        var question = !_live ? "A recording is running. Stop it, save it and quit?"
            : _keepLocalCopy ? "You are live. End the stream, save the recording and quit?"
            : "You are live. End the stream and quit?";
        if (MessageBox.Show(question, "Grably", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            return false;
        }

        await StopAsync(save: true);
        return true;
    }

    /// <summary>
    /// Windows is signing out or shutting down: close the recording files properly (there is no time to save the MP4),
    /// so the recording is offered back, complete, at the next start.
    /// </summary>
    public void StopForSessionEnd()
    {
        if (_recorder is not { } recorder)
        {
            return;
        }

        _recorder = null;
        try
        {
            Task.Run(recorder.StopAsync).Wait(TimeSpan.FromSeconds(8));
        }
        catch (AggregateException ex)
        {
            logger.LogWarning(ex, "Closing the recording at sign-out failed; it will be recovered next time");
        }
    }

    /// <param name="quiet">The caller has already told the user why it stopped (no "The stream has ended" on top).</param>
    private async Task StopAsync(bool save, bool quiet = false)
    {
        if (_recorder is not { } recorder || _stopping)
        {
            return;
        }

        _stopping = true;
        SetState(RecordingState.Finishing);
        CloseChrome();
        hotkeys.SetRecordingActive(false);
        tray.SetRecording(false);
        try
        {
            var result = await recorder.StopAsync();
            if (_live)
            {
                logger.LogInformation("The stream ended after {Duration}", result.Duration);
            }

            if (!save || !_keepLocalCopy)
            {
                DeleteSession(result.SessionFolder);
                logger.LogInformation(save ? "Stream ended; no recording was kept, as chosen" : "Recording discarded");
                if (save && !quiet)
                {
                    notifications.Show("The stream has ended.");
                }

                return;
            }

            if (await SaveAsync(result.Session, result.SessionFolder, _started, result.Duration, _source) is { } file)
            {
                trims.Open(file);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "Stopping the recording failed");
            notifications.Show($"The recording could not be saved: {ex.Message}. It will be offered again when Grably starts.");
        }
        finally
        {
            _recorder = null;
            _stopping = false;
            SetState(RecordingState.Idle);
        }
    }

    /// <summary>
    /// Muxes the session into the videos folder, adds it to the library and removes the session. Returns the video, or
    /// null when it could not be saved.
    /// </summary>
    private async Task<string?> SaveAsync(RecordingSession session, string folder, DateTime started, TimeSpan? duration, WindowInfo? source)
    {
        var ffmpeg = FfmpegLocator.Find();
        var videos = settings.Current.General.VideosFolder ?? paths.DefaultVideosFolder;
        Directory.CreateDirectory(videos);
        var file = CaptureNaming.UniquePath(videos, started, "mp4");
        if (await ScreenRecorder.SaveAsMp4Async(ffmpeg, session, folder, file) is { } error)
        {
            logger.LogError("Saving the recording failed: {Error}", error);
            notifications.Show("The recording could not be saved. It will be offered again when Grably starts.");
            return null;
        }

        // Saved: say so in the session before anything else, so a session that cannot be removed is never saved twice.
        (session with { OutputPath = file }).Save(folder);
        duration ??= await FfmpegLocator.DurationAsync(ffmpeg, file);
        var frame = await FirstFrameAsync(ffmpeg, file);
        library.AddRecording(file, duration ?? TimeSpan.Zero, session.Width, session.Height, frame, source?.ProcessName, source?.Title, started);
        DeleteSession(folder);
        logger.LogInformation("Recording saved ({Duration}, {Width}x{Height})", duration, session.Width, session.Height);
        notifications.Show($"Recording saved as {Path.GetFileName(file)}");
        return file;
    }

    private async Task<bool> CountdownAsync(Core.Geometry.PixelRect area)
    {
        using var cancel = new CancellationTokenSource();
        using var escape = globalHotkeys.RegisterTemporary(Escape, () => cancel.Cancel());
        return await new CountdownWindow(area).RunAsync(3, cancel.Token);
    }

    /// <summary>
    /// Opens the camera and shows its bubble; a camera that cannot be used is logged, reported in the pre-record bar
    /// and left out. Never throws: it runs unobserved while the bar is open.
    /// </summary>
    private async Task StartCameraAsync(Core.Geometry.PixelRect area, RecordingSettings options, string? cameraId)
    {
        var previous = _cameraStart;
        var request = ++_cameraRequest;
        WebcamSource? camera = null;
        try
        {
            if (previous is not null)
            {
                await previous; // let an earlier opening finish and release the camera first (it never throws)
            }

            if (_camera is not null || request != _cameraRequest)
            {
                return;
            }

            camera = await WebcamSource.StartAsync(cameraId);
            if (State != RecordingState.Preparing || _camera is not null || request != _cameraRequest)
            {
                await camera.DisposeAsync(); // cancelled, switched off, or another camera picked while it was opening
                return;
            }

            logger.LogInformation("Camera started{Shared}", camera.Shared ? " shared with another app" : string.Empty);
            _camera = camera;
            _bubble = new WebcamBubble(camera, area, options.WebcamShape, options.WebcamSize);
            _bubble.Show();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "The camera could not be used");
            var reason = ex is WebcamUnavailableException ? ex.Message : "The camera could not be shown.";
            if (request == _cameraRequest)
            {
                StopCamera();
                _preRecord?.CameraFailed(reason);
                notifications.Show(reason);
            }
            else if (camera is not null && camera != _camera)
            {
                await camera.DisposeAsync();
            }
        }
    }

    private void StopCamera()
    {
        _cameraRequest++; // an opening still in flight is dropped when it finishes
        _bubble?.Close();
        _bubble = null;
        if (_camera is { } camera)
        {
            _camera = null;
            _ = camera.DisposeAsync().AsTask(); // its last picture stays readable for the final frames
        }
    }

    /// <summary>
    /// Saves the bar's choices for next time. A switch that Grably turned off because its device failed keeps its saved
    /// value, so a passing problem (a call holding the camera) is not remembered as "off". Going live, the frame rate
    /// is the stream quality's and is not saved, but "Save a recording" is.
    /// </summary>
    private void Remember(PreRecordChoice choice, bool live)
    {
        var current = settings.Current;
        var saved = current.Recording;
        var microphone = DeviceChoice.Remembered(saved.RecordMicrophone, choice.Microphone, choice.MicrophoneFailed);
        var camera = DeviceChoice.Remembered(saved.WebcamEnabled, choice.Camera, choice.CameraFailed);
        var keepLocalCopy = live ? choice.KeepLocalCopy : current.Streaming.KeepLocalCopy;
        if (saved.RecordSystemAudio == choice.SystemAudio && saved.RecordMicrophone == microphone
            && saved.FrameRate == choice.FrameRate && saved.ShowEffects == choice.Effects && saved.WebcamEnabled == camera
            && saved.MicrophoneDeviceId == choice.MicrophoneId && saved.WebcamDeviceId == choice.CameraId
            && current.Streaming.KeepLocalCopy == keepLocalCopy)
        {
            return;
        }

        var changed = current.Clone();
        changed.Recording.RecordSystemAudio = choice.SystemAudio;
        changed.Recording.RecordMicrophone = microphone;
        changed.Recording.FrameRate = choice.FrameRate;
        changed.Recording.ShowEffects = choice.Effects;
        changed.Recording.WebcamEnabled = camera;
        changed.Recording.MicrophoneDeviceId = choice.MicrophoneId;
        changed.Recording.WebcamDeviceId = choice.CameraId;
        changed.Streaming.KeepLocalCopy = keepLocalCopy;
        try
        {
            settings.Save(changed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not remember the recording choices");
        }
    }

    /// <summary>
    /// A live stream's state changed (on the UI thread): the bar shows it, and the user is told when it drops, comes
    /// back or ends. Repeated refusals before ever going live point to the stream key.
    /// </summary>
    private void OnStreamState(ScreenRecorder recorder, StreamState state)
    {
        var keyHint = !recorder.StreamWasLive && recorder.StreamFailuresSinceLive >= RefusalsBeforeKeyHint
            ? "YouTube is not accepting the stream. Check the stream key in Settings > Live streaming, and that live streaming is "
              + "turned on for your channel (the first time, YouTube can take up to 24 hours)."
            : null;
        _bar?.ShowStream(state, keyHint ?? (state == StreamState.Reconnecting ? recorder.StreamProblem : null));
        if (keyHint is not null && !_keyHintShown)
        {
            _keyHintShown = true;
            notifications.Show(keyHint);
        }

        var before = _shownStreamState;
        _shownStreamState = state;
        switch (state)
        {
            case StreamState.Live when before == StreamState.Reconnecting:
                notifications.Show("The stream is back.");
                break;
            case StreamState.Reconnecting when before == StreamState.Live:
                notifications.Show(_keepLocalCopy
                    ? "The stream lost its connection. Grably is reconnecting, and the recording goes on."
                    : "The stream lost its connection. Grably is reconnecting.");
                break;
            case StreamState.Failed:
                notifications.Show("The stream stopped because of a problem." + (_keepLocalCopy ? " The recording goes on." : string.Empty));
                break;
        }
    }

    private void UpdateBar()
    {
        // Refusals while already reconnecting change no state, so the key hint is also looked for on every tick.
        if (_live && !_keyHintShown && _recorder is { StreamState: { } state, StreamWasLive: false } live
            && live.StreamFailuresSinceLive >= RefusalsBeforeKeyHint)
        {
            OnStreamState(live, state);
        }

        if (_recorder is { } recorder)
        {
            _bar?.Update(recorder.Elapsed, recorder.IsPaused, recorder.MicrophoneMuted);
        }
    }

    private void CloseChrome()
    {
        _preRecord?.Cancel();
        _preRecord = null;
        _bar?.Close();
        _bar = null;
        CloseFrame();
        StopCamera();
    }

    private void CloseFrame()
    {
        _frame?.Close();
        _frame = null;
    }

    private void SetState(RecordingState state)
    {
        State = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The user chose Delete: the session's files go to the Recycle Bin, so the choice can be undone.</summary>
    private void RecycleSession(string folder)
    {
        if (!RecycleBin.Send(Directory.GetFiles(folder)))
        {
            logger.LogWarning("The Recycle Bin did not take the recording session {Folder}", folder);
        }

        if (Directory.Exists(folder) && Directory.GetFileSystemEntries(folder).Length == 0)
        {
            DeleteSession(folder);
        }
    }

    private void DeleteSession(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Could not delete the recording session {Folder}", folder);
        }
    }

    /// <summary>A frame from early in the video, for the library thumbnail.</summary>
    private async Task<BitmapSource?> FirstFrameAsync(string ffmpeg, string video)
    {
        var png = Path.Combine(Path.GetTempPath(), $"grably-thumb-{Guid.NewGuid():N}.png");
        try
        {
            var (code, _) = await FfmpegProcess.RunAsync(ffmpeg, FfmpegArguments.ExtractFrame(video, 0.5, png), TimeSpan.FromSeconds(20));
            if (code != 0 || !File.Exists(png))
            {
                return null;
            }

            await using var stream = File.OpenRead(png);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            frame.Freeze();
            return frame;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException)
        {
            logger.LogDebug(ex, "No thumbnail for the recording");
            return null;
        }
        finally
        {
            File.Delete(png);
        }
    }
}
