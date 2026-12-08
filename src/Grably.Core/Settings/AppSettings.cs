using Grably.Core.Annotations;
using Grably.Core.Hotkeys;

namespace Grably.Core.Settings;

/// <summary>
/// Everything the user can configure. Serialised to settings.json; new properties must have defaults so older
/// files keep loading. Bump <see cref="CurrentSchemaVersion"/> and add a step to <see cref="SettingsMigrations"/>
/// only when an existing property changes meaning or shape.
/// </summary>
public sealed class AppSettings
{
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public GeneralSettings General { get; set; } = new();

    public Dictionary<HotkeyAction, HotkeyGesture> Hotkeys { get; set; } = DefaultHotkeys();

    public ScreenshotSettings Screenshot { get; set; } = new();

    public RecordingSettings Recording { get; set; } = new();

    /// <summary>Live streaming. No secret is here: the stream key and the YouTube sign-in are kept encrypted elsewhere.</summary>
    public StreamingSettings Streaming { get; set; } = new();

    public EditorSettings Editor { get; set; } = new();

    /// <summary>How the Library window shows items; changed in the Library itself, not in the settings window.</summary>
    public LibrarySettings Library { get; set; } = new();

    /// <summary>What captures remember between uses (the last area); kept by Grably, never by the settings window.</summary>
    public CaptureStateSettings Capture { get; set; } = new();

    public static Dictionary<HotkeyAction, HotkeyGesture> DefaultHotkeys() => new()
    {
        [HotkeyAction.CaptureRegion] = HotkeyGesture.Parse("PrintScreen"),
        [HotkeyAction.CaptureFullScreen] = HotkeyGesture.Parse("Ctrl+PrintScreen"),
        [HotkeyAction.CaptureActiveWindow] = HotkeyGesture.Parse("Alt+PrintScreen"),
        [HotkeyAction.ScrollingCapture] = HotkeyGesture.Parse("Ctrl+Shift+PrintScreen"),
        [HotkeyAction.CaptureText] = HotkeyGesture.Parse("Ctrl+Alt+T"),
        [HotkeyAction.ToggleRecording] = HotkeyGesture.Parse("Shift+PrintScreen"),
        [HotkeyAction.PauseRecording] = HotkeyGesture.Parse("Ctrl+Alt+P"),
        [HotkeyAction.GoLive] = HotkeyGesture.None, // not set by default: going live by accident would be public
        [HotkeyAction.RepeatLastArea] = HotkeyGesture.None,
        [HotkeyAction.CaptureFixedSize] = HotkeyGesture.None,
        [HotkeyAction.PickColour] = HotkeyGesture.None,
        [HotkeyAction.Measure] = HotkeyGesture.None,
        [HotkeyAction.CaptureAndPin] = HotkeyGesture.None,
        [HotkeyAction.StepCapture] = HotkeyGesture.None,
        [HotkeyAction.ToggleDraw] = HotkeyGesture.None,
    };

    /// <summary>
    /// A copy of these settings with what the settings window changed (from <paramref name="original"/>, what it
    /// showed, to <paramref name="edited"/>) applied. Values it left alone keep their current value, so saving the
    /// window never undoes changes made elsewhere while it was open: editor tool styles, the Library's view, or the
    /// sound and frame-rate choices of the pre-record bar.
    /// </summary>
    public AppSettings WithChangesFrom(AppSettings original, AppSettings edited)
    {
        var result = Clone();
        var after = edited.Clone();
        CopyChanged(original.General, after.General, result.General);
        CopyChanged(original.Screenshot, after.Screenshot, result.Screenshot);
        CopyChanged(original.Recording, after.Recording, result.Recording);
        CopyChanged(original.Streaming, after.Streaming, result.Streaming);
        foreach (var (action, gesture) in after.Hotkeys)
        {
            if (!original.Hotkeys.TryGetValue(action, out var before) || before != gesture)
            {
                result.Hotkeys[action] = gesture;
            }
        }

        return result;
    }

    private static void CopyChanged<T>(T original, T edited, T target)
        where T : class
    {
        foreach (var property in typeof(T).GetProperties().Where(p => p.CanRead && p.CanWrite))
        {
            var value = property.GetValue(edited);
            if (!Equals(property.GetValue(original), value))
            {
                property.SetValue(target, value);
            }
        }
    }

    /// <summary>A key combination given to more than one action, or null when every hotkey is unique.</summary>
    public HotkeyGesture? FindDuplicateHotkey() =>
        Hotkeys.Values.Where(g => !g.IsNone).GroupBy(g => g).FirstOrDefault(g => g.Count() > 1)?.Key;

    /// <summary>A deep copy, for editing in the settings window without touching the live settings until Save.</summary>
    public AppSettings Clone()
    {
        var copy = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(
            System.Text.Json.JsonSerializer.Serialize(this, SettingsStore.JsonOptions), SettingsStore.JsonOptions)!;
        copy.Normalize();
        return copy;
    }

    /// <summary>Fills anything missing or null after loading an older or hand-edited file.</summary>
    public void Normalize()
    {
        General ??= new GeneralSettings();
        Screenshot ??= new ScreenshotSettings();
        Recording ??= new RecordingSettings();
        Streaming ??= new StreamingSettings();
        if (string.IsNullOrWhiteSpace(Streaming.Server))
        {
            Streaming.Server = StreamingSettings.YouTubeServer;
        }

        if (YouTube.YouTubeLiveClient.TitleProblem(Streaming.LastTitle) is not null)
        {
            Streaming.LastTitle = StreamingSettings.DefaultTitle;
        }

        Editor ??= new EditorSettings();
        Editor.ToolStyles ??= [];
        Library ??= new LibrarySettings();
        Capture ??= new CaptureStateSettings();
        Capture.RecentColours = Imaging.ColourFormats.Clean(Capture.RecentColours);
        Hotkeys ??= [];
        foreach (var (action, gesture) in DefaultHotkeys())
        {
            Hotkeys.TryAdd(action, gesture);
        }

        Screenshot.JpegQuality = Math.Clamp(Screenshot.JpegQuality, 10, 100);
        Screenshot.DelaySeconds = Math.Clamp(Screenshot.DelaySeconds, 0, 60);
        if (!Grably.Core.Capture.CaptureAreas.TryParseSize(Screenshot.FixedSize, out _))
        {
            Screenshot.FixedSize = ScreenshotSettings.DefaultFixedSize;
        }
        Recording.FrameRate = Recording.FrameRate is 15 or 30 or 60 ? Recording.FrameRate : 30;
        if (!Speech.SpeechLanguages.IsKnown(Recording.CaptionLanguage))
        {
            Recording.CaptionLanguage = Speech.SpeechLanguages.Automatic;
        }

        if (!Enum.IsDefined(Recording.CaptionModel))
        {
            Recording.CaptionModel = Speech.SpeechModelSize.Standard;
        }

        if (string.IsNullOrWhiteSpace(Screenshot.FileNamePattern))
        {
            Screenshot.FileNamePattern = Grably.Core.Capture.CaptureNaming.DefaultPattern;
        }

        if (string.IsNullOrWhiteSpace(Recording.FileNamePattern))
        {
            Recording.FileNamePattern = Grably.Core.Capture.CaptureNaming.DefaultPattern;
        }

        Capture.NextNumber = Math.Max(1, Capture.NextNumber);
    }
}

public sealed class GeneralSettings
{
    public AppTheme Theme { get; set; } = AppTheme.System;

    public bool StartWithWindows { get; set; }

    public bool CheckForUpdates { get; set; } = true;

    /// <summary>Null means the default (Pictures\Grably).</summary>
    public string? ScreenshotsFolder { get; set; }

    /// <summary>Null means the default (Videos\Grably).</summary>
    public string? VideosFolder { get; set; }
}

public sealed class EditorSettings
{
    /// <summary>The last style used with each editor tool, so the next annotation looks like the previous one.</summary>
    public Dictionary<EditorTool, AnnotationStyle> ToolStyles { get; set; } = [];

    /// <summary>The Beautify frame new captures get (`Use for new captures` in the editor), or null for none.</summary>
    public FrameStyle? NewCaptureFrame { get; set; }
}

public sealed class CaptureStateSettings
{
    /// <summary>The last area picked for a screenshot, "x,y,w,h" in virtual-desktop pixels; null before the first.</summary>
    public string? LastArea { get; set; }

    /// <summary>The monitor layout <see cref="LastArea"/> was picked on (<see cref="Grably.Core.Capture.CaptureAreas.LayoutKey"/>).</summary>
    public string? LastLayout { get; set; }

    /// <summary>The last colours picked, newest first, as "#RRGGBB".</summary>
    public List<string> RecentColours { get; set; } = [];

    /// <summary>What `{n}` in a file name pattern gives next; goes up only when a pattern uses it.</summary>
    public int NextNumber { get; set; } = 1;
}

public sealed class LibrarySettings
{
    public LibraryView View { get; set; } = LibraryView.Grid;

    /// <summary>The size of the tiles in the grid view.</summary>
    public LibraryTileSize TileSize { get; set; } = LibraryTileSize.Medium;

    public Library.LibrarySort Sort { get; set; } = Library.LibrarySort.Date;

    public bool SortDescending { get; set; } = true;
}

public enum LibraryView
{
    /// <summary>Thumbnails in a grid.</summary>
    Grid,

    /// <summary>One row per item, with columns.</summary>
    List,
}

public enum LibraryTileSize
{
    Small,
    Medium,
    Large,
}

public enum AppTheme
{
    System,
    Light,
    Dark,
}

public sealed class ScreenshotSettings
{
    public AfterCaptureAction AfterCapture { get; set; } = AfterCaptureAction.OpenEditor;

    public bool CopyToClipboard { get; set; } = true;

    /// <summary>Also put the saved file's path on the clipboard (as text, next to the image when that is copied too).</summary>
    public bool CopyPath { get; set; }

    /// <summary>Pin every screenshot on the screen where it was taken.</summary>
    public bool PinAfterCapture { get; set; }

    /// <summary>Upload every screenshot with the custom uploader and copy its link.</summary>
    public bool UploadAfterCapture { get; set; }

    /// <summary>A step capture also saves every step as its own screenshot, besides the guide.</summary>
    public bool SaveEachStep { get; set; }

    /// <summary>How screenshot files are named (<see cref="Grably.Core.Capture.CaptureNaming.Format"/>).</summary>
    public string FileNamePattern { get; set; } = Grably.Core.Capture.CaptureNaming.DefaultPattern;

    public ImageFormat Format { get; set; } = ImageFormat.Png;

    public int JpegQuality { get; set; } = 90;

    public bool IncludeCursor { get; set; }

    public int DelaySeconds { get; set; }

    public const string DefaultFixedSize = "800x600";

    /// <summary>The user's own size for fixed-size captures ("800x600"), offered after the built-in sizes.</summary>
    public string FixedSize { get; set; } = DefaultFixedSize;

    /// <summary>How the colour picker writes a colour it copies.</summary>
    public Imaging.ColourFormat ColourFormat { get; set; } = Imaging.ColourFormat.Hex;

    /// <summary>
    /// After dragging a region, keep it adjustable (handles, arrow keys) until Enter or a double-click,
    /// instead of capturing as soon as the mouse button is released.
    /// </summary>
    public bool AdjustBeforeCapture { get; set; }

    /// <summary>Read the text in screenshots (on this PC) so library search finds words inside them.</summary>
    public bool MakeTextSearchable { get; set; } = true;
}

public enum AfterCaptureAction
{
    /// <summary>Open the annotation editor (the image is already copied and saved).</summary>
    OpenEditor,

    /// <summary>Show a small preview in the corner of the screen with quick actions.</summary>
    ShowPreview,

    /// <summary>Only copy and save, with a notification.</summary>
    CopyAndSave,
}

public enum ImageFormat
{
    Png,
    Jpeg,
}

public sealed class RecordingSettings
{
    /// <summary>15, 30 or 60.</summary>
    public int FrameRate { get; set; } = 30;

    /// <summary>How recording files are named (<see cref="Grably.Core.Capture.CaptureNaming.Format"/>).</summary>
    public string FileNamePattern { get; set; } = Grably.Core.Capture.CaptureNaming.DefaultPattern;

    /// <summary>Downscale taller captures to this height; null keeps the source resolution.</summary>
    public int? MaxHeight { get; set; }

    public VideoQuality Quality { get; set; } = VideoQuality.High;

    public bool RecordSystemAudio { get; set; } = true;

    /// <summary>Null means the default output device.</summary>
    public string? SystemAudioDeviceId { get; set; }

    public bool RecordMicrophone { get; set; }

    /// <summary>Null means the default input device.</summary>
    public string? MicrophoneDeviceId { get; set; }

    public bool ShowCountdown { get; set; } = true;

    /// <summary>The pre-record bar's Effects switch: draw the highlight, clicks and keys chosen below.</summary>
    public bool ShowEffects { get; set; } = true;

    public bool HighlightCursor { get; set; } = true;

    public bool ShowClicks { get; set; } = true;

    public KeystrokeMode Keystrokes { get; set; } = KeystrokeMode.Off;

    public bool WebcamEnabled { get; set; }

    public string? WebcamDeviceId { get; set; }

    public WebcamShape WebcamShape { get; set; } = WebcamShape.Circle;

    public WebcamSize WebcamSize { get; set; } = WebcamSize.Medium;

    /// <summary>The speech model captions use; downloaded the first time it is needed.</summary>
    public Speech.SpeechModelSize CaptionModel { get; set; } = Speech.SpeechModelSize.Standard;

    /// <summary>The language spoken in recordings: a code from <see cref="Speech.SpeechLanguages"/>, or "auto" to detect it.</summary>
    public string CaptionLanguage { get; set; } = Speech.SpeechLanguages.Automatic;

    /// <summary>Make captions for every new recording once it is saved.</summary>
    public bool CaptionNewRecordings { get; set; }
}

public sealed class StreamingSettings
{
    /// <summary>YouTube's secure ingest address (Studio's "Stream URL" for RTMPS).</summary>
    public const string YouTubeServer = "rtmps://a.rtmps.youtube.com/live2";

    public const string DefaultTitle = "Live with Grably";

    /// <summary>
    /// How Grably goes live. Builds without a Google sign-in client always use the stream key, whatever this says.
    /// </summary>
    public StreamingMethod Method { get; set; } = StreamingMethod.YouTubeAccount;

    /// <summary>The last broadcast title, offered again next time (YouTube account only).</summary>
    public string LastTitle { get; set; } = DefaultTitle;

    /// <summary>Who can watch a new broadcast (YouTube account only); the pre-live bar can change it each time.</summary>
    public YouTube.BroadcastPrivacy Privacy { get; set; } = YouTube.BroadcastPrivacy.Unlisted;

    /// <summary>YouTube asks every broadcast whether it is made for children (YouTube account only).</summary>
    public bool MadeForKids { get; set; }

    /// <summary>Where streams go with a stream key; any RTMP or RTMPS ingest works, YouTube by default.</summary>
    public string Server { get; set; } = YouTubeServer;

    public Recording.StreamQuality Quality { get; set; } = Recording.StreamQuality.Hd1080;

    /// <summary>While live, also save the stream as a recording in the library.</summary>
    public bool KeepLocalCopy { get; set; } = true;
}

public enum StreamingMethod
{
    /// <summary>Sign in with Google; Grably creates each broadcast through the YouTube API.</summary>
    YouTubeAccount,

    /// <summary>A server address and a stream key pasted from the service (YouTube, Twitch or any RTMP server).</summary>
    StreamKey,
}

public enum VideoQuality
{
    Standard,
    High,
}

public enum KeystrokeMode
{
    Off,

    /// <summary>Only combinations with Ctrl, Alt or Win, so typed text is never shown.</summary>
    ShortcutsOnly,

    AllKeys,
}

public enum WebcamShape
{
    Circle,
    RoundedRectangle,
}

public enum WebcamSize
{
    Small,
    Medium,
    Large,
}
