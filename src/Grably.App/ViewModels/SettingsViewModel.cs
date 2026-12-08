using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using Grably.App.Shell;
using Grably.Core;
using Grably.Core.Hotkeys;
using Grably.Core.Settings;
using Grably.Platform.Hotkeys;
using Grably.Platform.Shell;
using Microsoft.Extensions.Logging;

namespace Grably.App.ViewModels;

public sealed record Option<T>(T Value, string Label);

/// <summary>
/// The settings window works on a copy of the settings; Save writes it, applies the theme and start-with-Windows,
/// and re-registers hotkeys, reporting any that another app already owns.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private static readonly (HotkeyAction Action, string Label)[] HotkeyLabels =
    [
        (HotkeyAction.CaptureRegion, "Capture a region"),
        (HotkeyAction.CaptureActiveWindow, "Capture the active window"),
        (HotkeyAction.CaptureFullScreen, "Capture the full screen"),
        (HotkeyAction.ScrollingCapture, "Scrolling capture"),
        (HotkeyAction.CaptureText, "Capture text"),
        (HotkeyAction.ToggleRecording, "Start or stop recording"),
        (HotkeyAction.PauseRecording, "Pause or resume recording"),
        (HotkeyAction.GoLive, "Go live on YouTube"),
        (HotkeyAction.RepeatLastArea, "Capture the last area again"),
        (HotkeyAction.CaptureFixedSize, "Capture your fixed size"),
        (HotkeyAction.PickColour, "Pick a colour"),
        (HotkeyAction.Measure, "Measure on the screen"),
        (HotkeyAction.CaptureAndPin, "Capture and pin to the screen"),
        (HotkeyAction.StepCapture, "Step capture (again to finish)"),
        (HotkeyAction.ToggleDraw, "Draw on the screen while recording (on or off)"),
    ];

    /// <summary>YouTube's help page on streaming with an encoder, which shows where the stream key is.</summary>
    public const string StreamKeyHelpUrl = "https://support.google.com/youtube/answer/2907883";

    private readonly SettingsStore _store;
    private readonly Recording.StreamKeyStore _streamKeys;
    private readonly Recording.YouTubeAccount _youTube;
    private readonly Captions.CaptionService _captions;
    private readonly HotkeyController _hotkeys;
    private readonly ThemeController _theme;
    private readonly AppPaths _paths;
    private readonly StartupRegistration _startup;
    private readonly ILogger<SettingsViewModel> _logger;
    private bool _startedWithWindows;
    private AppSettings _shown;

    public SettingsViewModel(
        SettingsStore store, HotkeyController hotkeys, ThemeController theme, AppPaths paths, StartupRegistration startup,
        Recording.StreamKeyStore streamKeys, Recording.YouTubeAccount youTube, Sharing.UploaderStore uploaders,
        Captions.CaptionService captions, ILogger<SettingsViewModel> logger)
    {
        _captions = captions;
        captions.Changed += OnCaptionsChanged;
        Uploader = new UploaderSettingsViewModel(uploaders, logger);
        _store = store;
        _streamKeys = streamKeys;
        _youTube = youTube;
        youTube.Changed += OnYouTubeChanged;
        HasStreamKey = streamKeys.HasKey;
        _hotkeys = hotkeys;
        _theme = theme;
        _paths = paths;
        _startup = startup;
        _logger = logger;

        Draft = store.Current.Clone();
        _startedWithWindows = startup.IsEnabled; // the registry is the truth (the user may have changed it elsewhere)
        Draft.General.StartWithWindows = _startedWithWindows;
        foreach (var (action, label) in HotkeyLabels)
        {
            Hotkeys.Add(new HotkeyRowViewModel(action, label, Draft.Hotkeys[action], gesture => Draft.Hotkeys[action] = gesture));
        }

        ShowStatus(hotkeys.Registrations);
        ScreenshotsFolder = Draft.General.ScreenshotsFolder ?? paths.DefaultScreenshotsFolder;
        VideosFolder = Draft.General.VideosFolder ?? paths.DefaultVideosFolder;
        _shown = Draft.Clone();
        _ = LoadCamerasAsync();
        if (Delays.All(d => d.Value != Draft.Screenshot.DelaySeconds))
        {
            Delays = [.. Delays, new(Draft.Screenshot.DelaySeconds, $"{Draft.Screenshot.DelaySeconds} seconds")];
        }
    }

    public AppSettings Draft { get; }

    /// <summary>Settings > Sharing (kept encrypted, apart from the other settings).</summary>
    public UploaderSettingsViewModel Uploader { get; }

    public ObservableCollection<HotkeyRowViewModel> Hotkeys { get; } = [];

    public IReadOnlyList<Option<AppTheme>> Themes { get; } =
        [new(AppTheme.System, "Same as Windows"), new(AppTheme.Light, "Light"), new(AppTheme.Dark, "Dark")];

    public IReadOnlyList<Option<AfterCaptureAction>> AfterCaptureActions { get; } =
    [
        new(AfterCaptureAction.OpenEditor, "Open the editor"),
        new(AfterCaptureAction.ShowPreview, "Show a preview in the corner"),
        new(AfterCaptureAction.CopyAndSave, "Only copy and save"),
    ];

    public IReadOnlyList<Option<Core.Imaging.ColourFormat>> ColourFormats { get; } =
    [
        new(Core.Imaging.ColourFormat.Hex, "Hex (#1A2B3C)"),
        new(Core.Imaging.ColourFormat.Rgb, "RGB (rgb(26, 43, 60))"),
        new(Core.Imaging.ColourFormat.Hsl, "HSL (hsl(210, 40%, 17%))"),
    ];

    /// <summary>The screenshot file name pattern; the example under it follows as it is typed.</summary>
    public string ScreenshotPattern
    {
        get => Draft.Screenshot.FileNamePattern;
        set
        {
            Draft.Screenshot.FileNamePattern = value;
            OnPropertyChanged(nameof(ScreenshotNameExample));
        }
    }

    public string RecordingPattern
    {
        get => Draft.Recording.FileNamePattern;
        set
        {
            Draft.Recording.FileNamePattern = value;
            OnPropertyChanged(nameof(RecordingNameExample));
        }
    }

    public string ScreenshotNameExample => NameExample(Draft.Screenshot.FileNamePattern, "region", "png");

    public string RecordingNameExample => NameExample(Draft.Recording.FileNamePattern, "recording", "mp4");

    public static string PatternHelp => $"Use {Core.Capture.CaptureNaming.Tokens}. {{n}} counts up with each file.";

    private string NameExample(string pattern, string kind, string extension) =>
        $"For example: {Core.Capture.CaptureNaming.Format(pattern, new Core.Capture.NameContext(DateTime.Now, "Google Chrome", kind, 1280, 720, Draft.Capture.NextNumber))}.{extension}";

    public IReadOnlyList<Option<ImageFormat>> Formats { get; } = [new(ImageFormat.Png, "PNG (sharp, larger)"), new(ImageFormat.Jpeg, "JPEG (smaller)")];

    public IReadOnlyList<Option<int>> FrameRates { get; } = [new(15, "15 frames per second"), new(30, "30 frames per second"), new(60, "60 frames per second")];

    public IReadOnlyList<Option<VideoQuality>> Qualities { get; } =
        [new(VideoQuality.High, "High (larger files)"), new(VideoQuality.Standard, "Standard (smaller files)")];

    public IReadOnlyList<Option<int?>> MaxHeights { get; } =
        [new(null, "Same as the screen"), new(1440, "At most 1440p"), new(1080, "At most 1080p"), new(720, "At most 720p")];

    /// <summary>"Windows default" (followed when it changes) and the connected microphones.</summary>
    public IReadOnlyList<Option<string?>> Microphones { get; } =
        [new(null, "Windows default"), .. Grably.Platform.Recording.AudioDevices.Microphones().Select(d => new Option<string?>(d.Id, d.Name))];

    public IReadOnlyList<Option<KeystrokeMode>> KeystrokeModes { get; } =
    [
        new(KeystrokeMode.Off, "Don't show keys"),
        new(KeystrokeMode.ShortcutsOnly, "Shortcuts only (never typed text)"),
        new(KeystrokeMode.AllKeys, "All keys, including typing"),
    ];

    public IReadOnlyList<Option<WebcamShape>> WebcamShapes { get; } = [new(WebcamShape.Circle, "Circle"), new(WebcamShape.RoundedRectangle, "Rounded rectangle")];

    public IReadOnlyList<Option<WebcamSize>> WebcamSizes { get; } = [new(WebcamSize.Small, "Small"), new(WebcamSize.Medium, "Medium"), new(WebcamSize.Large, "Large")];

    /// <summary>"Windows default" and the cameras found (filled in once the list arrives; the camera is not turned on).</summary>
    public System.Collections.ObjectModel.ObservableCollection<Option<string?>> Cameras { get; } = [new(null, "Windows default")];

    public IReadOnlyList<Option<Core.Recording.StreamQuality>> StreamQualities { get; } =
        Enum.GetValues<Core.Recording.StreamQuality>().Select(q => new Option<Core.Recording.StreamQuality>(q, Core.Recording.StreamQualities.Describe(q))).ToList();

    /// <summary>This build can sign in to YouTube, so the way to go live can be chosen.</summary>
    public bool IsYouTubeAvailable => _youTube.IsAvailable;

    public IReadOnlyList<Option<StreamingMethod>> StreamingMethods { get; } =
    [
        new(StreamingMethod.YouTubeAccount, "Sign in to YouTube"),
        new(StreamingMethod.StreamKey, "Stream key (YouTube, Twitch or any RTMP server)"),
    ];

    public IReadOnlyList<Option<Core.YouTube.BroadcastPrivacy>> Privacies { get; } =
    [
        new(Core.YouTube.BroadcastPrivacy.Public, "Public"),
        new(Core.YouTube.BroadcastPrivacy.Unlisted, "Unlisted (anyone with the link)"),
        new(Core.YouTube.BroadcastPrivacy.Private, "Private (only you)"),
    ];

    public StreamingMethod StreamingMethod
    {
        get => Draft.Streaming.Method;
        set
        {
            Draft.Streaming.Method = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(UsesYouTube));
            OnPropertyChanged(nameof(UsesStreamKey));
        }
    }

    /// <summary>Going live signs in to YouTube (the YouTube cards show).</summary>
    public bool UsesYouTube => _youTube.IsAvailable && Draft.Streaming.Method == StreamingMethod.YouTubeAccount;

    /// <summary>Going live uses a stream key (the key and server cards show).</summary>
    public bool UsesStreamKey => !UsesYouTube;

    public bool IsYouTubeSignedIn => _youTube.IsSignedIn;

    public bool CanSignInToYouTube => !_youTube.IsSignedIn;

    public string YouTubeStatus => _youTube.IsSigningIn ? "Finish signing in in your browser."
        : _youTube.IsSignedIn ? $"Signed in as {_youTube.ChannelTitle}. Grably creates each broadcast on this channel."
        : "Sign in with Google and choose the channel. Grably then sets up each broadcast for you, with no stream key to copy.";

    /// <summary>Opens Google's sign-in in the browser (takes effect at once, like removing a key).</summary>
    public async Task SignInToYouTubeAsync()
    {
        ErrorMessage = null;
        try
        {
            await _youTube.SignInAsync();
        }
        catch (Core.YouTube.YouTubeException ex)
        {
            if (!_youTube.IsSigningIn)
            {
                ErrorMessage = ex.Message;
            }
        }
    }

    /// <summary>Signs out at once and tells Google to forget Grably's access.</summary>
    public Task SignOutOfYouTubeAsync()
    {
        ErrorMessage = null;
        return _youTube.SignOutAsync();
    }

    /// <summary>Stops following the YouTube account (the window closed).</summary>
    public void Detach()
    {
        _youTube.Changed -= OnYouTubeChanged;
        _captions.Changed -= OnCaptionsChanged;
    }

    // ---- Captions ----

    public IReadOnlyList<Option<Core.Speech.SpeechModelSize>> CaptionModels { get; } =
    [
        new(Core.Speech.SpeechModelSize.Standard, $"Standard ({Core.Speech.SpeechModel.Standard.SizeText} download, quicker)"),
        new(Core.Speech.SpeechModelSize.Better, $"Better ({Core.Speech.SpeechModel.Better.SizeText} download, fewer mistakes)"),
    ];

    public IReadOnlyList<Option<string>> CaptionLanguages { get; } =
        [new(Core.Speech.SpeechLanguages.Automatic, "Detect automatically"), .. Core.Speech.SpeechLanguages.All.Select(l => new Option<string>(l.Code, l.Name))];

    public Core.Speech.SpeechModelSize CaptionModel
    {
        get => Draft.Recording.CaptionModel;
        set
        {
            Draft.Recording.CaptionModel = value;
            OnCaptionsChanged(this, EventArgs.Empty);
        }
    }

    private Core.Speech.SpeechModel ChosenModel => Core.Speech.SpeechModel.For(Draft.Recording.CaptionModel);

    /// <summary>What the chosen model's download is at, or what the captions are doing now.</summary>
    public string CaptionStatus
    {
        get
        {
            if (_captions.Status is { } status)
            {
                return $"{status}: {(int)(_captions.Progress * 100)}%";
            }

            var model = ChosenModel;
            var onDisk = _captions.Models.BytesOnDisk(model);
            return _captions.Models.IsInstalled(model) ? $"The speech model is on this PC ({model.SizeText}). Speech never leaves it."
                : onDisk > 0 ? $"Partly downloaded ({onDisk * 100 / model.Bytes}%); it goes on the next time captions are made."
                : $"The speech model ({model.SizeText}) downloads the first time captions are made. Speech never leaves this PC.";
        }
    }

    public bool IsMakingCaptions => _captions.IsBusy;

    public bool CanRemoveCaptionModel => !_captions.IsBusy && _captions.Models.BytesOnDisk(ChosenModel) > 0;

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void RemoveCaptionModel()
    {
        _captions.RemoveModel(ChosenModel);
        OnCaptionsChanged(this, EventArgs.Empty);
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void StopCaptions() => _captions.Cancel();

    private void OnCaptionsChanged(object? sender, EventArgs e) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
    {
        OnPropertyChanged(nameof(CaptionStatus));
        OnPropertyChanged(nameof(IsMakingCaptions));
        OnPropertyChanged(nameof(CanRemoveCaptionModel));
    });

    private void OnYouTubeChanged(object? sender, EventArgs e) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
    {
        OnPropertyChanged(nameof(IsYouTubeSignedIn));
        OnPropertyChanged(nameof(CanSignInToYouTube));
        OnPropertyChanged(nameof(YouTubeStatus));
    });

    /// <summary>A stream key is saved (encrypted; the window never shows it).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StreamKeyStatus), nameof(StreamKeyPlaceholder))]
    public partial bool HasStreamKey { get; set; }

    /// <summary>A key typed or pasted into the box, saved with the other settings.</summary>
    public string? PendingStreamKey { get; set; }

    public string StreamKeyStatus => HasStreamKey
        ? "Saved, encrypted for your Windows account. Paste a new one to replace it."
        : "From YouTube Studio: Create > Go live > Stream. Anyone with it can stream to your channel, so keep it private.";

    public string StreamKeyPlaceholder => HasStreamKey ? "Saved (paste to replace)" : "Paste the stream key";

    /// <summary>Forgets the saved key at once (no Save needed: removing a secret should not wait).</summary>
    public void RemoveStreamKey()
    {
        PendingStreamKey = null;
        try
        {
            _streamKeys.Remove();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not remove the stream key");
            ErrorMessage = $"The stream key could not be removed: {ex.Message}";
        }

        HasStreamKey = _streamKeys.HasKey;
    }

    public IReadOnlyList<Option<int>> Delays { get; private set; } =
        [new(0, "No delay"), new(3, "3 seconds"), new(5, "5 seconds"), new(10, "10 seconds")];

    public string Version => AppInfo.Version;

    public string DataFolder => _paths.LocalRoot;

    [ObservableProperty]
    public partial string ScreenshotsFolder { get; set; }

    [ObservableProperty]
    public partial string VideosFolder { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    /// <summary>A PrintScreen hotkey is taken, almost always by Windows' own "Print screen opens Snipping Tool".</summary>
    [ObservableProperty]
    public partial bool ShowPrintScreenHint { get; set; }

    public ImageFormat Format
    {
        get => Draft.Screenshot.Format;
        set
        {
            Draft.Screenshot.Format = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsJpeg));
        }
    }

    public bool IsJpeg => Draft.Screenshot.Format == ImageFormat.Jpeg;

    public void SetScreenshotsFolder(string? folder)
    {
        Draft.General.ScreenshotsFolder = folder;
        ScreenshotsFolder = folder ?? _paths.DefaultScreenshotsFolder;
    }

    public void SetVideosFolder(string? folder)
    {
        Draft.General.VideosFolder = folder;
        VideosFolder = folder ?? _paths.DefaultVideosFolder;
    }

    /// <summary>Saves and applies everything. Returns false (and explains) when something needs the user's attention.</summary>
    public bool Save()
    {
        ErrorMessage = null;
        if (Draft.FindDuplicateHotkey() is { } duplicate)
        {
            ErrorMessage = $"{duplicate} is used for more than one action. Give each action its own keys.";
            return false;
        }

        if (!Core.Capture.CaptureAreas.TryParseSize(Draft.Screenshot.FixedSize, out var fixedSize))
        {
            ErrorMessage = $"Write the fixed capture size as width x height in pixels, such as 800x600 (at most {Core.Capture.CaptureAreas.MaxSide} each).";
            return false;
        }

        Draft.Screenshot.FixedSize = fixedSize.ToString(); // "800 X 600" is kept as "800x600"

        if (Uploader.Problem() is { } uploaderProblem)
        {
            ErrorMessage = uploaderProblem;
            return false;
        }

        Draft.Streaming.Server = Draft.Streaming.Server?.Trim() ?? string.Empty;
        var newKey = string.IsNullOrWhiteSpace(PendingStreamKey) ? null : PendingStreamKey.Trim();
        if (UsesStreamKey && Core.Recording.StreamTarget.Problem(Draft.Streaming.Server, newKey ?? "placeholder-key") is { } streamProblem)
        {
            ErrorMessage = $"Live streaming: {streamProblem}";
            return false;
        }

        try
        {
            _store.Save(_store.Current.WithChangesFrom(_shown, Draft));
            _shown = Draft.Clone();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not save settings");
            ErrorMessage = $"The settings could not be saved: {ex.Message}";
            return false;
        }

        // After the settings, so a failure is reported for what actually failed.
        if (newKey is not null)
        {
            try
            {
                _streamKeys.Save(newKey);
                PendingStreamKey = null;
                HasStreamKey = true;
            }
            catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException)
            {
                _logger.LogError("Could not save the stream key ({Error})", ex.GetType().Name);
                ErrorMessage = "Your settings were saved, but the stream key could not be. Paste it again and save.";
                return false;
            }
        }

        if (Uploader.Apply() is { } uploaderError)
        {
            ErrorMessage = uploaderError;
            return false;
        }

        _theme.ApplyPreference(Draft.General.Theme);
        try
        {
            // Only touch the Run key when the choice changed, so saving from a development build never repoints
            // an installed Grably's entry at itself.
            // The path is spelled as the startup check and a second launch read it (ExecutableInfo.Current).
            if (Draft.General.StartWithWindows != _startedWithWindows && ExecutableInfo.Current.Path is { Length: > 0 } exe)
            {
                _startup.Set(Draft.General.StartWithWindows, exe);
                _startedWithWindows = Draft.General.StartWithWindows;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            _logger.LogWarning(ex, "Could not change start with Windows");
            ErrorMessage = "Starting with Windows could not be changed. Your other settings were saved.";
            return false;
        }

        ShowStatus(_hotkeys.ApplyNow());
        if (Hotkeys.Any(h => h.IsTaken))
        {
            ErrorMessage = "Some keys are already used by another app or by Windows. Pick other keys for them.";
            return false;
        }

        return true;
    }

    private async Task LoadCamerasAsync()
    {
        try
        {
            foreach (var camera in await Grably.Platform.Recording.WebcamSource.ListAsync())
            {
                Cameras.Add(new Option<string?>(camera.Id, camera.Name));
            }

            OnPropertyChanged(nameof(Draft)); // re-select the saved camera now that it is in the list
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Listing cameras failed");
        }
    }

    public void SuspendHotkeys() => _hotkeys.Suspend();

    public void ResumeHotkeys() => _hotkeys.Resume();

    private void ShowStatus(IReadOnlyList<HotkeyRegistration> registrations)
    {
        foreach (var row in Hotkeys)
        {
            var registration = registrations.FirstOrDefault(r => r.Action == row.Action);
            row.IsTaken = registration is { Succeeded: false } && registration.Gesture == row.Gesture;
        }

        ShowPrintScreenHint = Hotkeys.Any(h => h.IsTaken && h.Gesture.VirtualKey == 0x2C);
    }
}

/// <summary>One hotkey in the settings list.</summary>
public sealed partial class HotkeyRowViewModel(HotkeyAction action, string label, HotkeyGesture gesture, Action<HotkeyGesture> changed)
    : ObservableObject
{
    public HotkeyAction Action { get; } = action;

    public string Label { get; } = label;

    [ObservableProperty]
    public partial HotkeyGesture Gesture { get; set; } = gesture;

    /// <summary>Another app or Windows owns this combination, so Grably could not register it.</summary>
    [ObservableProperty]
    public partial bool IsTaken { get; set; }

    partial void OnGestureChanged(HotkeyGesture value)
    {
        IsTaken = false;
        changed(value);
    }
}
