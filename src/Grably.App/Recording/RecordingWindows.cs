using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Grably.Core.Geometry;
using Grably.Core.YouTube;
using Grably.Platform.Display;
using Grably.Platform.Recording;
using Microsoft.Extensions.Logging;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Grably.App.Recording;

/// <summary>Placement and capture exclusion shared by the recording windows (all of them stay out of the video).</summary>
internal static class RecordingChrome
{
    /// <summary>Excludes the window from every capture and places it with <paramref name="place"/> once it has a size.</summary>
    /// <param name="keepPlace">True once the user has moved the window: a DPI change then leaves it where they put it.</param>
    public static void Prepare(Window window, Func<int, int, PixelRect> place, Func<bool>? keepPlace = null)
    {
        window.SourceInitialized += (_, _) => WindowActions.ExcludeFromCapture(new WindowInteropHelper(window).Handle);
        void Place()
        {
            var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
            var bounds = place((int)Math.Ceiling(window.ActualWidth * scale), (int)Math.Ceiling(window.ActualHeight * scale));
            ScreenPointer.PlaceTopmost(new WindowInteropHelper(window).Handle, bounds);
        }

        window.Loaded += (_, _) => Place();
        window.DpiChanged += (_, _) =>
        {
            if (keepPlace?.Invoke() != true)
            {
                window.Dispatcher.BeginInvoke(Place);
            }
        };
    }

    /// <summary>Below the area if there is room on its monitor, else above it, else inside its bottom edge.</summary>
    public static PixelRect Beside(PixelRect area, PixelRect workArea, int width, int height, int gap = 10)
    {
        var x = Math.Clamp(area.X + ((area.Width - width) / 2), workArea.X, Math.Max(workArea.X, workArea.Right - width));
        var y = area.Bottom + gap + height <= workArea.Bottom ? area.Bottom + gap
            : area.Y - gap - height >= workArea.Y ? area.Y - gap - height
            : area.Bottom - gap - height;
        return new PixelRect(x, y, width, height);
    }

    public static Window Panel(string title) => new()
    {
        Title = title,
        WindowStyle = WindowStyle.None,
        ResizeMode = ResizeMode.NoResize,
        ShowInTaskbar = false,
        Topmost = true,
        SizeToContent = SizeToContent.WidthAndHeight,

        // See-through, so the Daylight card's rounded corners show (layered windows stay out of captures too).
        AllowsTransparency = true,
        Background = Brushes.Transparent,

        // The theme's window style has a minimum size meant for app windows; these are slim bars.
        MinWidth = 0,
        MinHeight = 0,
    };

    public static Border Card(UIElement content)
    {
        // A Daylight card: white (or the dark card colour), rounded, with a hairline edge.
        var border = new Border
        {
            Padding = new Thickness(14, 8, 8, 8),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Child = content,
        };
        border.SetResourceReference(Border.BorderBrushProperty, "DlStrokeBrush");
        border.SetResourceReference(Border.BackgroundProperty, "DlCardBrush");
        return border;
    }

    public static Button IconButton(SymbolRegular symbol, string tip, ControlAppearance appearance = ControlAppearance.Transparent) =>
        new() { Icon = new SymbolIcon { Symbol = symbol }, ToolTip = tip, Appearance = appearance, Margin = new Thickness(2, 0, 2, 0) };
}

/// <summary>A dashed outline just outside the area being recorded (so it is never in the video even without exclusion).</summary>
internal sealed class RegionFrameWindow : Window
{
    private const int Gap = 4;

    public RegionFrameWindow(PixelRect area)
    {
        Title = "Grably recording area";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true; // transparent pixels let clicks through to the apps being recorded
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        IsHitTestVisible = false;
        MinWidth = 0; // a small area's outline must not be stretched to the theme's minimum window size
        MinHeight = 0;
        var outline = new Rectangle
        {
            Stroke = new SolidColorBrush(Color.FromRgb(0xE5, 0x38, 0x3B)),
            StrokeThickness = 2,
            StrokeDashArray = [4, 3],
        };
        Content = outline;
        var outer = new PixelRect(area.X - Gap, area.Y - Gap, area.Width + (2 * Gap), area.Height + (2 * Gap));
        void Place() => ScreenPointer.PlaceTopmost(new WindowInteropHelper(this).Handle, outer);
        SourceInitialized += (_, _) =>
        {
            WindowActions.ExcludeFromCapture(new WindowInteropHelper(this).Handle);
            Place();
        };

        // Moving onto a monitor with another scale than the one the window was made on makes Windows resize it by
        // the ratio of the two scales (the outline came out smaller than the area): put it back around the area.
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Place);
        Loaded += (_, _) => Place();
    }
}

/// <summary>What the user chose in the pre-record bar.</summary>
/// <param name="MicrophoneId">The microphone picked in the bar, or null for the Windows default.</param>
/// <param name="CameraId">The camera picked in the bar, or null for the first camera found.</param>
/// <param name="MicrophoneFailed">The Microphone switch is off because the microphone could not be opened, not by choice.</param>
/// <param name="CameraFailed">The Camera switch is off because the camera could not be started, not by choice.</param>
/// <param name="KeepLocalCopy">Going live: also save the stream as a recording.</param>
/// <param name="Title">Going live with a YouTube account: the broadcast's title.</param>
/// <param name="Privacy">Going live with a YouTube account: who can watch.</param>
internal sealed record PreRecordChoice(
    bool SystemAudio, bool Microphone, int FrameRate, bool Effects = false, bool Camera = false,
    string? MicrophoneId = null, string? CameraId = null, bool MicrophoneFailed = false, bool CameraFailed = false,
    bool KeepLocalCopy = true, string? Title = null, BroadcastPrivacy Privacy = BroadcastPrivacy.Unlisted);

/// <summary>Going live with a YouTube account: the channel, and the title and privacy to start from.</summary>
internal sealed record YouTubeLiveDefaults(string Channel, string Title, BroadcastPrivacy Privacy);

/// <summary>
/// The bar shown before recording starts: sound sources (with a live microphone level), effects, camera, frame rate,
/// Record. The microphone and camera each have a menu to pick the device; a device that fails turns its switch off
/// and says why in the switch's label and tooltip.
/// </summary>
internal sealed class PreRecordWindow
{
    private const string MicrophoneTip = "Record your voice";
    private const string CameraTip = "Show your camera in a bubble you can move";

    private readonly Window _window;
    private readonly TaskCompletionSource<PreRecordChoice?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ToggleSwitch _system;
    private readonly ToggleSwitch _microphone;
    private readonly ToggleSwitch _effects;
    private readonly ToggleSwitch _camera;
    private readonly ProgressBar _level = new() { Width = 56, Height = 4, Maximum = 1, Margin = new Thickness(6, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox _fps = new() { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly ToggleSwitch? _keepLocalCopy;
    private readonly Wpf.Ui.Controls.TextBox? _title;
    private readonly ComboBox? _privacy;
    private readonly ILogger? _logger;
    private string? _microphoneId;
    private string? _cameraId;
    private bool _microphoneFailed;
    private bool _cameraFailed;
    private MicrophoneLevelMeter? _meter;

    /// <param name="live">Going live instead of recording: the frame rate comes from the stream quality, a switch
    /// says whether to also save a recording, and the button reads Go live.</param>
    /// <param name="youTube">Going live with a YouTube account: a row above for the channel, title and privacy.</param>
    public PreRecordWindow(
        PixelRect area, PixelRect workArea, PreRecordChoice defaults, ILogger? logger = null, bool live = false, YouTubeLiveDefaults? youTube = null)
    {
        _logger = logger;
        _microphoneId = defaults.MicrophoneId;
        _cameraId = defaults.CameraId;
        _window = RecordingChrome.Panel(live ? "Grably: ready to go live" : "Grably: ready to record");
        if (live)
        {
            _keepLocalCopy = new ToggleSwitch
            {
                Content = "Save a recording",
                IsChecked = defaults.KeepLocalCopy,
                Margin = new Thickness(0, 0, 16, 0),
                ToolTip = "Also keep the stream in your library",
            };
        }
        _system = new ToggleSwitch { Content = "PC sound", IsChecked = defaults.SystemAudio, Margin = new Thickness(0, 0, 16, 0), ToolTip = "Record what the PC plays, such as the other people in a call" };
        _microphone = new ToggleSwitch { Content = "Microphone", IsChecked = defaults.Microphone, ToolTip = MicrophoneTip };
        _effects = new ToggleSwitch { Content = "Effects", IsChecked = defaults.Effects, Margin = new Thickness(0, 0, 16, 0), ToolTip = "Pointer highlight, clicks and keys (choose which in Settings)" };
        _camera = new ToggleSwitch { Content = "Camera", IsChecked = defaults.Camera, ToolTip = CameraTip };
        foreach (var rate in new[] { 15, 30, 60 })
        {
            _fps.Items.Add(new ComboBoxItem { Content = $"{rate} fps", Tag = rate, IsSelected = rate == defaults.FrameRate });
        }

        var microphones = DeviceMenuButton("Choose the microphone");
        microphones.Click += (_, _) => OpenMenu(microphones, MicrophoneItems(), ChooseMicrophone);
        var cameras = DeviceMenuButton("Choose the camera");
        cameras.Click += async (_, _) => OpenMenu(cameras, await CameraItemsAsync(), ChooseCamera);
        cameras.Margin = new Thickness(4, 0, 12, 0);

        var record = live
            ? RecordingChrome.IconButton(SymbolRegular.Live24, "Start streaming after the countdown (Enter)", ControlAppearance.Primary)
            : RecordingChrome.IconButton(SymbolRegular.RecordStop24, "Start recording (Enter)", ControlAppearance.Primary);
        record.Content = live ? "Go live" : "Record";
        record.Click += (_, _) => Finish(true);
        var cancel = RecordingChrome.IconButton(SymbolRegular.DismissCircle24, "Cancel (Esc)");
        cancel.Click += (_, _) => Finish(false);

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var element in new UIElement[] { _system, _microphone, microphones, _level, _effects, _camera, cameras, (UIElement?)_keepLocalCopy ?? _fps, record, cancel })
        {
            row.Children.Add(element);
        }

        if (live && youTube is not null)
        {
            _title = new Wpf.Ui.Controls.TextBox
            {
                Text = youTube.Title,
                PlaceholderText = "Stream title",
                MaxLength = YouTubeLiveClient.MaxTitleLength,
                Width = 300,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "The title people see on YouTube",
            };
            System.Windows.Automation.AutomationProperties.SetName(_title, "Stream title");
            _privacy = new ComboBox { VerticalAlignment = VerticalAlignment.Center, ToolTip = "Who can watch" };
            System.Windows.Automation.AutomationProperties.SetName(_privacy, "Who can watch");
            foreach (var (privacy, label) in PrivacyLabels)
            {
                _privacy.Items.Add(new ComboBoxItem { Content = label, Tag = privacy, IsSelected = privacy == youTube.Privacy });
            }

            var channel = new TextBlock
            {
                Text = youTube.Channel,
                FontWeight = FontWeights.SemiBold,
                MaxWidth = 220,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 12, 0),
                ToolTip = $"Going live on the YouTube channel {youTube.Channel}. Settings > Live streaming signs in to another.",
            };
            channel.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            var details = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            details.Children.Add(new SymbolIcon { Symbol = SymbolRegular.Live24, VerticalAlignment = VerticalAlignment.Center });
            details.Children.Add(channel);
            details.Children.Add(_title);
            details.Children.Add(_privacy);
            _window.Content = RecordingChrome.Card(new StackPanel { Children = { details, row } });
            _window.Loaded += (_, _) =>
            {
                _title.Focus();
                _title.SelectAll();
            };
        }
        else
        {
            _window.Content = RecordingChrome.Card(row);
        }

        RecordingChrome.Prepare(_window, (w, h) => RecordingChrome.Beside(area, workArea, w, h));
        _microphone.Checked += (_, _) => StartMeter();
        _microphone.Unchecked += (_, _) => StopMeter();
        _camera.Checked += (_, _) =>
        {
            _cameraFailed = false;
            _camera.Content = "Camera";
            _camera.ToolTip = CameraTip;
            CameraChanged?.Invoke(this, true);
        };
        _camera.Unchecked += (_, _) => CameraChanged?.Invoke(this, false);
        _window.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Escape)
            {
                e.Handled = true;
                Finish(e.Key == Key.Enter);
            }
        };
        _window.Closed += (_, _) =>
        {
            StopMeter();
            _result.TrySetResult(null);
        };
    }

    /// <summary>The Camera switch changed: the camera opens now, so its bubble can be placed before recording.</summary>
    public event EventHandler<bool>? CameraChanged;

    /// <summary>Another camera was picked (null for the first camera found); a camera already open must be reopened.</summary>
    public event EventHandler<string?>? CameraDeviceChanged;

    /// <summary>The camera currently picked, or null for the first camera found.</summary>
    public string? CameraId => _cameraId;

    private static readonly (BroadcastPrivacy Privacy, string Label)[] PrivacyLabels =
    [
        (BroadcastPrivacy.Public, "Public"),
        (BroadcastPrivacy.Unlisted, "Unlisted (anyone with the link)"),
        (BroadcastPrivacy.Private, "Private (only you)"),
    ];

    /// <summary>The window itself (UI snapshots).</summary>
    internal Window Window => _window;

    /// <summary>The camera could not be started: the switch goes off and says why. Not saved as the user's choice.</summary>
    public void CameraFailed(string reason)
    {
        _cameraFailed = true;
        _camera.IsChecked = false;
        _camera.Content = "Camera unavailable";
        _camera.ToolTip = reason;
    }

    /// <summary>Snapshots: both devices as they look after failing.</summary>
    internal void ShowFailuresForSnapshot()
    {
        ShowMicrophoneFailure(new UnauthorizedAccessException());
        CameraFailed("The camera could not be started. Another app may be using it in a way that cannot be shared, or its driver failed.");
    }

    /// <summary>Closes the bar as if Cancel was chosen (the recording flow is being abandoned).</summary>
    public void Cancel()
    {
        if (_window.IsLoaded)
        {
            _window.Close();
        }

        _result.TrySetResult(null);
    }

    /// <summary>Shows the bar; the choice, or null when cancelled.</summary>
    public Task<PreRecordChoice?> ShowAsync()
    {
        _window.Show();
        _window.Activate();
        if (_microphone.IsChecked == true)
        {
            StartMeter();
        }

        return _result.Task;
    }

    private void Finish(bool record)
    {
        if (record && _title is not null && YouTubeLiveClient.TitleProblem(_title.Text) is { } problem)
        {
            _title.ToolTip = problem;
            _title.SetResourceReference(Control.BorderBrushProperty, "SystemFillColorCriticalBrush");
            _title.Focus();
            return;
        }

        var choice = new PreRecordChoice(
            _system.IsChecked == true,
            _microphone.IsChecked == true,
            (_fps.SelectedItem as ComboBoxItem)?.Tag as int? ?? 30,
            _effects.IsChecked == true,
            _camera.IsChecked == true,
            _microphoneId,
            _cameraId,
            _microphoneFailed,
            _cameraFailed,
            _keepLocalCopy?.IsChecked ?? true,
            _title?.Text.Trim(),
            (_privacy?.SelectedItem as ComboBoxItem)?.Tag as BroadcastPrivacy? ?? BroadcastPrivacy.Unlisted);
        _result.TrySetResult(record ? choice : null);
        _window.Close();
    }

    private static Button DeviceMenuButton(string tip)
    {
        var button = RecordingChrome.IconButton(SymbolRegular.ChevronDown16, tip);
        button.Padding = new Thickness(4);
        button.Margin = new Thickness(4, 0, 0, 0);
        return button;
    }

    /// <summary>Shows a menu of devices under the button, with the current one ticked.</summary>
    private static void OpenMenu(Button button, IReadOnlyList<(string? Id, string Name, bool Current)> items, Action<string?> choose)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (id, name, current) in items)
        {
            var item = new System.Windows.Controls.MenuItem { Header = name, IsCheckable = true, IsChecked = current };
            item.Click += (_, _) => choose(id);
            menu.Items.Add(item);
        }

        menu.IsOpen = true;
    }

    private List<(string? Id, string Name, bool Current)> MicrophoneItems()
    {
        var items = new List<(string?, string, bool)> { (null, "Windows default", _microphoneId is null) };
        items.AddRange(AudioDevices.Microphones().Select(d => ((string?)d.Id, d.Name, d.Id == _microphoneId)));
        return items;
    }

    private async Task<List<(string? Id, string Name, bool Current)>> CameraItemsAsync()
    {
        var items = new List<(string?, string, bool)> { (null, "First camera found", _cameraId is null) };
        try
        {
            items.AddRange((await WebcamSource.ListAsync()).Select(d => ((string?)d.Id, d.Name, d.Id == _cameraId)));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger?.LogWarning(ex, "The cameras could not be listed");
        }

        return items;
    }

    private void ChooseMicrophone(string? id)
    {
        _microphoneId = id;
        if (_microphone.IsChecked == true)
        {
            StartMeter();
        }
        else
        {
            _microphone.IsChecked = true; // picking a microphone means recording it; Checked starts the meter
        }
    }

    private void ChooseCamera(string? id)
    {
        var changed = id != _cameraId;
        _cameraId = id;
        if (_camera.IsChecked != true)
        {
            _camera.IsChecked = true; // Checked opens the chosen camera
        }
        else if (changed)
        {
            CameraDeviceChanged?.Invoke(this, id);
        }
    }

    private void ShowMicrophoneFailure(Exception error)
    {
        _microphoneFailed = true;
        _microphone.IsChecked = false;
        _microphone.Content = error is NoMicrophoneException ? "No microphone" : "Microphone unavailable";
        _microphone.ToolTip = AudioDevices.MicrophoneProblem(error);
    }

    private void StartMeter()
    {
        StopMeter();
        _microphoneFailed = false;
        _microphone.Content = "Microphone";
        _microphone.ToolTip = MicrophoneTip;
        try
        {
            _meter = new MicrophoneLevelMeter(_microphoneId);
            _microphone.ToolTip = $"{MicrophoneTip}: {_meter.DeviceName}";
            var last = DateTime.MinValue;
            _meter.Level += (_, level) =>
            {
                if ((DateTime.UtcNow - last).TotalMilliseconds < 50)
                {
                    return;
                }

                last = DateTime.UtcNow;
                _window.Dispatcher.BeginInvoke(() => _level.Value = Math.Max(level, _level.Value * 0.7));
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // No microphone, access turned off in Windows privacy settings, or a device or driver error.
            _logger?.LogWarning(ex, "The microphone could not be opened");
            ShowMicrophoneFailure(ex);
        }
    }

    private void StopMeter()
    {
        _meter?.Dispose();
        _meter = null;
        _level.Value = 0;
    }
}

/// <summary>3, 2, 1 over the middle of the area. Esc cancels.</summary>
internal sealed class CountdownWindow : Window
{
    private readonly TextBlock _number = new()
    {
        FontSize = 72,
        FontWeight = FontWeights.SemiBold,
        Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public CountdownWindow(PixelRect area)
    {
        Title = "Grably countdown";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        MinWidth = 0; // the theme's window style has a minimum size meant for app windows
        MinHeight = 0;
        Width = 160;
        Height = 160;
        Content = new Grid
        {
            Children =
            {
                new Ellipse { Fill = new SolidColorBrush(Color.FromArgb(0xC8, 0x10, 0x10, 0x10)) },
                _number,
            },
        };
        RecordingChrome.Prepare(this, (w, h) => new PixelRect(area.Center.X - (w / 2), area.Center.Y - (h / 2), w, h));
    }

    /// <summary>Counts down; false when cancelled.</summary>
    public async Task<bool> RunAsync(int seconds, CancellationToken cancellationToken)
    {
        Show();
        try
        {
            for (var i = seconds; i > 0; i--)
            {
                _number.Text = i.ToString(System.Globalization.CultureInfo.CurrentCulture);
                await Task.Delay(1000, cancellationToken);
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            Close();
        }
    }
}

/// <summary>
/// The floating bar while recording: time, pause, draw (with its menu), microphone mute, stop, discard. While live: the stream's state
/// (Connecting, LIVE, Reconnecting) instead of the dot, End stream, and no pause or discard (a live stream can do
/// neither). Drag it by its edge.
/// </summary>
internal sealed class RecordingControlBar
{
    // Badge colours keep white 12 px text above 4.5:1 contrast (the dot keeps the brighter recording red).
    private static readonly Brush Red = Frozen(Color.FromRgb(0xE5, 0x38, 0x3B));
    private static readonly Brush LiveRed = Frozen(Color.FromRgb(0xC4, 0x2B, 0x2E));
    private static readonly Brush Amber = Frozen(Color.FromRgb(0x8F, 0x56, 0x00));
    private static readonly Brush Grey = Frozen(Color.FromRgb(0x6B, 0x6B, 0x6B));

    private readonly Window _window;
    private readonly TextBlock _time = new() { FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 10, 0), MinWidth = 52 };
    private readonly Ellipse _dot = new() { Width = 10, Height = 10, Fill = Red, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border? _badge;
    private readonly TextBlock _badgeText = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
    private readonly Button _pause;
    private readonly Button? _mute;
    private readonly Button? _draw;
    private readonly DrawingSurface? _drawing;
    private bool _moved;

    /// <param name="live">The bar of a live stream.</param>
    /// <param name="drawing">The surface to draw on, for the Draw button and its menu; null hides them.</param>
    public RecordingControlBar(PixelRect area, PixelRect workArea, bool microphone, bool live = false, DrawingSurface? drawing = null)
    {
        _drawing = drawing;
        _window = RecordingChrome.Panel(live ? "Grably live" : "Grably recording");
        _window.ShowActivated = false;
        _time.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        _pause = RecordingChrome.IconButton(SymbolRegular.Pause24, "Pause");
        _pause.Click += (_, _) => PauseClicked?.Invoke(this, EventArgs.Empty);
        var stop = live
            ? RecordingChrome.IconButton(SymbolRegular.LiveOff24, "End the stream", ControlAppearance.Primary)
            : RecordingChrome.IconButton(SymbolRegular.RecordStop24, "Stop and save", ControlAppearance.Primary);
        stop.Content = live ? "End stream" : "Stop";
        stop.Click += (_, _) => StopClicked?.Invoke(this, EventArgs.Empty);
        var discard = RecordingChrome.IconButton(SymbolRegular.Delete24, "Discard this recording");
        discard.Click += (_, _) => DiscardClicked?.Invoke(this, EventArgs.Empty);

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (live)
        {
            _badge = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 2, 6, 2), VerticalAlignment = VerticalAlignment.Center, Child = _badgeText };
            row.Children.Add(_badge);
            ShowStream(Grably.Core.Recording.StreamState.Connecting, null);
        }
        else
        {
            row.Children.Add(_dot);
        }

        row.Children.Add(_time);
        if (!live)
        {
            row.Children.Add(_pause);
        }

        if (drawing is not null)
        {
            _draw = RecordingChrome.IconButton(SymbolRegular.Pen24, "Draw on the screen (Esc stops)");
            _draw.Margin = new Thickness(2, 0, 0, 0);
            _draw.Click += (_, _) => DrawClicked?.Invoke(this, EventArgs.Empty);
            var options = RecordingChrome.IconButton(SymbolRegular.ChevronDown16, "Pen, colour, undo and clear");
            options.Margin = new Thickness(0, 0, 2, 0);
            options.MinWidth = 0;
            options.Padding = new Thickness(4, 6, 4, 6);
            options.Click += (_, _) => DrawMenu(options).IsOpen = true;
            row.Children.Add(_draw);
            row.Children.Add(options);
        }

        if (microphone)
        {
            _mute = RecordingChrome.IconButton(SymbolRegular.Mic24, "Mute the microphone");
            _mute.Click += (_, _) => MuteClicked?.Invoke(this, EventArgs.Empty);
            row.Children.Add(_mute);
        }

        row.Children.Add(stop);
        if (!live)
        {
            row.Children.Add(discard);
        }
        var card = RecordingChrome.Card(row);
        card.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is Border or StackPanel or TextBlock || (e.OriginalSource is Ellipse dot && dot == _dot))
            {
                _window.DragMove();
                _moved = true;
            }
        };
        _window.Content = card;
        RecordingChrome.Prepare(_window, (w, h) => RecordingChrome.Beside(area, workArea, w, h), () => _moved);
    }

    public event EventHandler? PauseClicked;

    public event EventHandler? MuteClicked;

    public event EventHandler? StopClicked;

    public event EventHandler? DiscardClicked;

    /// <summary>The Draw button: turn draw mode on or off.</summary>
    public event EventHandler? DrawClicked;

    /// <summary>Shows whether draw mode is on (the Draw button is highlighted).</summary>
    public void ShowDrawing(bool on)
    {
        if (_draw is not null)
        {
            _draw.Appearance = on ? ControlAppearance.Primary : ControlAppearance.Transparent;
            _draw.ToolTip = on ? "Stop drawing (Esc)" : "Draw on the screen (Esc stops)";
        }
    }

    /// <summary>The tool, the colour, fading, Undo and Clear, built when opened so it shows the current choices.</summary>
    private System.Windows.Controls.ContextMenu DrawMenu(UIElement target)
    {
        var drawing = _drawing!;
        var menu = new System.Windows.Controls.ContextMenu { PlacementTarget = target, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        System.Windows.Controls.MenuItem Item(string header, object? icon, bool isChecked, Action action)
        {
            var item = new System.Windows.Controls.MenuItem { Header = header, Icon = icon, IsChecked = isChecked };
            item.Click += (_, _) => action();
            return item;
        }

        foreach (var (tool, name, symbol) in new[]
        {
            (Core.Recording.DrawTool.Pen, "Pen", SymbolRegular.Pen24),
            (Core.Recording.DrawTool.Highlighter, "Highlighter", SymbolRegular.Highlight24),
            (Core.Recording.DrawTool.Arrow, "Arrow", SymbolRegular.ArrowUpRight24),
            (Core.Recording.DrawTool.Rectangle, "Rectangle", SymbolRegular.RectangleLandscape24),
        })
        {
            menu.Items.Add(Item(name, new SymbolIcon { Symbol = symbol }, drawing.Tool == tool, () => drawing.Tool = tool));
        }

        menu.Items.Add(new System.Windows.Controls.Separator());
        foreach (var (name, colour) in DrawingSurface.Colours)
        {
            var swatch = new Ellipse
            {
                Width = 14,
                Height = 14,
                Fill = Frozen(Color.FromRgb(colour.R, colour.G, colour.B)),
                Stroke = Frozen(Color.FromArgb(0x60, 0x80, 0x80, 0x80)),
                StrokeThickness = 1,
            };
            menu.Items.Add(Item(name, swatch, drawing.Colour == colour, () => drawing.Colour = colour));
        }

        menu.Items.Add(new System.Windows.Controls.Separator());
        menu.Items.Add(Item($"Fade after {DrawingSurface.FadeAfter.TotalSeconds:0} seconds", new SymbolIcon { Symbol = SymbolRegular.Timer24 }, drawing.Fade, () => drawing.Fade = !drawing.Fade));
        menu.Items.Add(Item("Undo the last drawing", new SymbolIcon { Symbol = SymbolRegular.ArrowUndo24 }, false, drawing.Undo));
        menu.Items.Add(Item("Clear the drawings", new SymbolIcon { Symbol = SymbolRegular.Eraser24 }, false, drawing.Clear));
        return menu;
    }

    /// <summary>The window itself (UI snapshots).</summary>
    internal Window Window => _window;

    public void Show() => _window.Show();

    public void Close() => _window.Close();

    public void Update(TimeSpan elapsed, bool paused, bool muted)
    {
        _time.Text = elapsed.TotalHours >= 1 ? elapsed.ToString(@"h\:mm\:ss") : elapsed.ToString(@"mm\:ss");
        _dot.Opacity = paused ? 0.3 : (DateTime.Now.Millisecond < 500 ? 1 : 0.6);
        _pause.Icon = new SymbolIcon { Symbol = paused ? SymbolRegular.Play24 : SymbolRegular.Pause24 };
        _pause.ToolTip = paused ? "Resume" : "Pause";
        if (_mute is not null)
        {
            _mute.Icon = new SymbolIcon { Symbol = muted ? SymbolRegular.MicOff24 : SymbolRegular.Mic24 };
            _mute.ToolTip = muted ? "Unmute the microphone" : "Mute the microphone";
        }
    }

    /// <summary>A live stream's state, with a hint for the tooltip (why it is reconnecting).</summary>
    public void ShowStream(Grably.Core.Recording.StreamState state, string? hint)
    {
        if (_badge is null)
        {
            return;
        }

        (_badgeText.Text, _badge.Background) = state switch
        {
            Grably.Core.Recording.StreamState.Live => ("LIVE", LiveRed),
            Grably.Core.Recording.StreamState.Reconnecting => ("Reconnecting", Amber),
            Grably.Core.Recording.StreamState.Failed => ("Stream ended", Grey),
            _ => ("Connecting", Grey),
        };
        _badge.ToolTip = hint ?? state switch
        {
            Grably.Core.Recording.StreamState.Live => "Your stream is reaching YouTube",
            Grably.Core.Recording.StreamState.Reconnecting => "The connection dropped; Grably keeps trying. The recording goes on.",
            Grably.Core.Recording.StreamState.Failed => "The stream stopped; the recording goes on",
            _ => "Connecting to the server",
        };
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>Ticks every quarter second on the UI thread while the bar is open.</summary>
    public DispatcherTimer Ticker(Action tick)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background, _window.Dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) => tick();
        timer.Start();
        _window.Closed += (_, _) => timer.Stop();
        return timer;
    }
}
