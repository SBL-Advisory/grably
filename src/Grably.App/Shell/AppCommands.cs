using System.Windows;
using Grably.App.Capture;
using Grably.App.Views;
using Grably.Core.Capture;
using Grably.Core.Geometry;
using Grably.Core.Hotkeys;
using Grably.Platform.Capture;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Grably.App.Shell;

/// <summary>
/// Every user-facing action, whether it comes from a hotkey, the tray menu or a window. Call on the UI thread.
/// </summary>
public sealed class AppCommands(
    IServiceProvider services, ScreenshotService screenshots, ForegroundWindowTracker foregroundTracker, ILogger<AppCommands> logger)
{
    private LibraryWindow? _library;
    private SettingsWindow? _settings;

    public void Execute(HotkeyAction action)
    {
        switch (action)
        {
            case HotkeyAction.CaptureRegion:
                CaptureRegion();
                break;
            case HotkeyAction.CaptureFullScreen:
                CaptureFullScreen();
                break;
            case HotkeyAction.CaptureActiveWindow:
                CaptureActiveWindow();
                break;
            case HotkeyAction.ScrollingCapture:
                ScrollingCapture();
                break;
            case HotkeyAction.CaptureText:
                CaptureText();
                break;
            case HotkeyAction.ToggleRecording:
                ToggleRecording();
                break;
            case HotkeyAction.PauseRecording:
                PauseRecording();
                break;
            case HotkeyAction.GoLive:
                GoLive();
                break;
            case HotkeyAction.RepeatLastArea:
                RepeatLastArea();
                break;
            case HotkeyAction.CaptureFixedSize:
                CaptureFixedSize();
                break;
            case HotkeyAction.PickColour:
                PickColour();
                break;
            case HotkeyAction.Measure:
                Measure();
                break;
            case HotkeyAction.CaptureAndPin:
                CaptureAndPin();
                break;
            case HotkeyAction.StepCapture:
                StepCapture();
                break;
            case HotkeyAction.ToggleDraw:
                services.GetRequiredService<Recording.RecordingController>().ToggleDraw();
                break;
            default:
                logger.LogWarning("No command for hotkey action {Action}", action);
                break;
        }
    }

    public void CaptureRegion() => _ = screenshots.CaptureAsync(CaptureKind.Region);

    /// <summary>Takes the area picked last time again (or asks for one when there is none).</summary>
    public void RepeatLastArea() => _ = screenshots.CaptureAsync(CaptureKind.Region, repeatLastArea: true);

    /// <summary>The pointer carries an area of <paramref name="size"/>, or of the user's own size from Settings.</summary>
    public void CaptureFixedSize(PixelSize? size = null) => _ = screenshots.CaptureAsync(CaptureKind.Region, fixedSize: size ?? UserFixedSize());

    /// <summary>"Capture in 3 s": counts down, then lets the user pick an area (menus opened meanwhile stay open).</summary>
    public void CaptureRegionAfter(int seconds) => _ = screenshots.CaptureAsync(CaptureKind.Region, delaySeconds: seconds);

    /// <summary>The fixed size chosen in Settings.</summary>
    public PixelSize UserFixedSize() =>
        CaptureAreas.TryParseSize(services.GetRequiredService<Core.Settings.SettingsStore>().Current.Screenshot.FixedSize, out var size)
            ? size
            : CaptureAreas.Presets[0];

    /// <summary>The Library dock's other captures (delay, repeat, fixed size): like <see cref="CaptureFromLibraryAsync"/>.</summary>
    public Task CaptureFromLibraryAsync(int? delaySeconds = null, PixelSize? fixedSize = null, bool repeatLastArea = false) =>
        WithLibraryHiddenAsync(() => screenshots.CaptureAsync(CaptureKind.Region, delaySeconds: delaySeconds, fixedSize: fixedSize, repeatLastArea: repeatLastArea));

    /// <summary>
    /// The Library's own Capture button: hide the Library first so it is not in the screenshot, and bring it back
    /// afterwards.
    /// </summary>
    public Task CaptureFromLibraryAsync(CaptureKind kind) => WithLibraryHiddenAsync(() => screenshots.CaptureAsync(kind));

    /// <summary>The Library dock's Scrolling capture: like <see cref="CaptureFromLibraryAsync"/>.</summary>
    public Task ScrollingCaptureFromLibraryAsync() =>
        WithLibraryHiddenAsync(() => services.GetRequiredService<ScrollingCaptureService>().CaptureAsync());

    /// <summary>The Library dock's Copy text: like <see cref="CaptureFromLibraryAsync"/>.</summary>
    public Task CaptureTextFromLibraryAsync() =>
        WithLibraryHiddenAsync(() => services.GetRequiredService<Text.TextCaptureService>().CaptureAsync());

    private async Task WithLibraryHiddenAsync(Func<Task> capture)
    {
        var library = _library;
        if (library is null || !library.IsVisible || screenshots.IsBusy)
        {
            await capture();
            return;
        }

        library.Hide();
        try
        {
            await Task.Delay(WindowHideDelay); // let the desktop repaint without it
            await capture();
        }
        finally
        {
            if (_library == library)
            {
                library.Show();
            }
        }
    }

    /// <summary>How long a menu or window needs to disappear from the screen before a capture freezes it.</summary>
    public static readonly TimeSpan WindowHideDelay = TimeSpan.FromMilliseconds(250);

    public void CaptureFullScreen() => _ = screenshots.CaptureAsync(CaptureKind.FullScreen);

    public void CaptureActiveWindow() => _ = screenshots.CaptureAsync(CaptureKind.Window);

    /// <summary>"Capture window" from the tray menu: the window the user was in before opening the menu.</summary>
    public void CaptureLastUserWindow() =>
        _ = screenshots.CaptureAsync(CaptureKind.Window, foregroundTracker.LastUserWindow is var w and not 0 ? w : null);

    public void ScrollingCapture() => _ = services.GetRequiredService<ScrollingCaptureService>().CaptureAsync();

    public void CaptureText() => _ = services.GetRequiredService<Text.TextCaptureService>().CaptureAsync();

    public void PickColour() => _ = services.GetRequiredService<ScreenToolsService>().PickColourAsync();

    public void Measure() => _ = services.GetRequiredService<ScreenToolsService>().MeasureAsync();

    /// <summary>Picks an area and pins it where it is. Nothing is saved: a pin is for looking at.</summary>
    public void CaptureAndPin() => _ = CaptureAndPinAsync();

    public Task CaptureAndPinAsync() => screenshots.RunExclusiveAsync(async () =>
    {
        if (await screenshots.PickAreaAsync("Drag the area to pin, or click a window. Esc cancels.") is { } picked)
        {
            services.GetRequiredService<PinService>().Pin(picked.Image, picked.Area);
        }
    });

    /// <summary>The Library dock's Capture and pin: like <see cref="CaptureFromLibraryAsync(CaptureKind)"/>.</summary>
    public Task CaptureAndPinFromLibraryAsync() => WithLibraryHiddenAsync(CaptureAndPinAsync);

    /// <summary>Starts a step capture, or finishes the one running.</summary>
    public void StepCapture() => _ = services.GetRequiredService<StepCaptureService>().ToggleAsync();

    /// <summary>The Library dock's Step capture: like <see cref="CaptureFromLibraryAsync(CaptureKind)"/>, but the Library comes back only once the guide is made.</summary>
    public Task StepCaptureFromLibraryAsync() => WithLibraryHiddenAsync(() => services.GetRequiredService<StepCaptureService>().ToggleAsync());

    public void CloseAllPins() => services.GetRequiredService<PinService>().CloseAll();

    public void UnlockPins() => services.GetRequiredService<PinService>().UnlockAll();

    /// <summary>A colour from the tray's Recent colours, copied again in the chosen format.</summary>
    public void CopyRecentColour(int rgb) => services.GetRequiredService<ScreenToolsService>().CopyRecent(rgb);

    /// <summary>The Library dock's colour picker and ruler: like <see cref="CaptureFromLibraryAsync(CaptureKind)"/>.</summary>
    public Task PickColourFromLibraryAsync() => WithLibraryHiddenAsync(() => services.GetRequiredService<ScreenToolsService>().PickColourAsync());

    public Task MeasureFromLibraryAsync() => WithLibraryHiddenAsync(() => services.GetRequiredService<ScreenToolsService>().MeasureAsync());

    public void ToggleRecording() => _ = services.GetRequiredService<Recording.RecordingController>().ToggleAsync();

    public void PauseRecording() => services.GetRequiredService<Recording.RecordingController>().TogglePause();

    /// <summary>
    /// Go live, or end the stream when live. With a YouTube account and no sign-in yet, Google's sign-in opens in the
    /// browser and Grably goes on to the pre-live bar once it is done. With a stream key and none saved, Settings
    /// opens to ask for one.
    /// </summary>
    public void GoLive()
    {
        var recording = services.GetRequiredService<Recording.RecordingController>();
        var youTube = services.GetRequiredService<Recording.YouTubeAccount>();
        if (recording.State == Recording.RecordingState.Idle
            && youTube.IsChosen(services.GetRequiredService<Core.Settings.SettingsStore>().Current.Streaming))
        {
            if (!youTube.IsSignedIn)
            {
                _ = SignInThenGoLiveAsync(youTube, recording);
                return;
            }
        }
        else if (recording.State == Recording.RecordingState.Idle)
        {
            // Load, not HasKey: a key file Windows can no longer decrypt (a profile reset) must be entered again too.
            var key = services.GetRequiredService<Recording.StreamKeyStore>().Load();
            var server = services.GetRequiredService<Core.Settings.SettingsStore>().Current.Streaming.Server;
            if (Core.Recording.StreamTarget.Problem(server, key) is { } problem)
            {
                services.GetRequiredService<UserNotifications>().Show(key is null
                    ? "To go live, paste your YouTube stream key in Settings > Live streaming."
                    : $"Live streaming: {problem}");
                OpenSettings();
                return;
            }
        }

        _ = recording.ToggleAsync(live: true);
    }

    /// <summary>Opens Google's sign-in in the browser; once signed in, goes on to pick the area and go live.</summary>
    private async Task SignInThenGoLiveAsync(Recording.YouTubeAccount youTube, Recording.RecordingController recording)
    {
        var notifications = services.GetRequiredService<UserNotifications>();
        notifications.Show("To go live, sign in to YouTube in your browser and choose your channel.");
        try
        {
            var channel = await youTube.SignInAsync();
            notifications.Show($"Signed in to YouTube as {channel.Title}.");
        }
        catch (Core.YouTube.YouTubeException ex)
        {
            logger.LogInformation("Going live stopped at the YouTube sign-in ({Problem})", ex.Problem);
            if (!youTube.IsSigningIn)
            {
                notifications.Show(ex.Message); // not when a newer sign-in replaced this one: that one reports
            }

            return;
        }

        if (recording.State == Recording.RecordingState.Idle)
        {
            await recording.ToggleAsync(live: true);
        }
    }

    public void OpenSettings()
    {
        if (_settings is null)
        {
            _settings = services.GetRequiredService<SettingsWindow>();
            _settings.Closed += (_, _) => _settings = null;
            _settings.Show();
        }

        if (_settings.WindowState == WindowState.Minimized)
        {
            _settings.WindowState = WindowState.Normal;
        }

        _settings.Activate();
    }

    public void CheckForUpdates() => _ = services.GetRequiredService<UpdateService>().CheckAsync(userAsked: true);

    /// <summary>Quits like Exit (with the same questions), then the downloaded update installs and Grably starts again.</summary>
    public void RestartToUpdate() => _ = ExitAsync(update: true);

    public void OpenLibrary()
    {
        if (_library is null)
        {
            _library = services.GetRequiredService<LibraryWindow>();
            _library.Closed += (_, _) => _library = null;
            _library.Show();
        }

        if (_library.WindowState == WindowState.Minimized)
        {
            _library.WindowState = WindowState.Normal;
        }

        _library.Activate();
    }

    public void Exit() => _ = ExitAsync(update: false);

    private async Task ExitAsync(bool update)
    {
        logger.LogInformation(update ? "Restart to update requested" : "Exit requested");
        var updates = services.GetRequiredService<UpdateService>();
        if (update && !updates.CanInstall)
        {
            logger.LogWarning("No update can be installed now; not restarting");
            return;
        }

        if (!await ConfirmQuitAsync())
        {
            return;
        }

        // Quit even if the updater could not be started: the recording is already saved, and the downloaded update
        // installs the next time Grably starts.
        if (update && !updates.InstallOnExit())
        {
            logger.LogWarning("Quitting without restarting; the update installs at the next start");
        }

        Quit();
    }

    /// <summary>
    /// A different Grably.exe was started and the user chose to close this one for it: the same questions as Exit.
    /// True when this Grably may quit (the caller answers the other launch, then calls <see cref="Quit"/>).
    /// </summary>
    public async Task<bool> ConfirmCloseForAnotherCopyAsync(Platform.Shell.CloseRequest request)
    {
        logger.LogInformation("Closing for Grably {Version} at {Executable} requested", request.Version, request.Executable);
        var closing = await ConfirmQuitAsync();
        logger.LogInformation(closing ? "Closing so the other Grably can start" : "Staying open; the other Grably will not start");
        return closing;
    }

    /// <summary>Ends Grably at once; ask with <see cref="ConfirmQuitAsync"/> first.</summary>
    public void Quit() => Application.Current.Shutdown();

    /// <summary>The questions before quitting: a recording in progress, an export, unsaved editors. False to stay.</summary>
    private async Task<bool> ConfirmQuitAsync()
    {
        if (!await services.GetRequiredService<Recording.RecordingController>().ConfirmExitAsync())
        {
            logger.LogInformation("Exit cancelled to keep the recording going");
            return false;
        }

        if (!await services.GetRequiredService<Trim.TrimService>().ConfirmExitAsync())
        {
            logger.LogInformation("Exit cancelled to finish an export");
            return false;
        }

        // Ask about unsaved editors first: during Shutdown, WPF ignores a window's request to stay open.
        if (!services.GetRequiredService<Editor.EditorService>().ConfirmCloseAll())
        {
            logger.LogInformation("Exit cancelled to keep unsaved changes");
            return false;
        }

        return true;
    }
}
