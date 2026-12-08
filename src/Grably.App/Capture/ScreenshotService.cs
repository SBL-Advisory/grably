using Grably.App.Capture.Overlay;
using Grably.App.Library;
using Grably.App.Shell;
using Grably.Core.Capture;
using Grably.Core.Geometry;
using Grably.Core.Settings;
using Grably.Platform.Capture;
using Grably.Platform.Display;
using Grably.Platform.Hotkeys;
using Microsoft.Extensions.Logging;

namespace Grably.App.Capture;

/// <summary>An area picked on the frozen screen: its pixels and where it is.</summary>
/// <param name="Source">The window the area shows (clicked, or under a dragged area's centre): the capture's app.</param>
/// <param name="Clicked">The window clicked to pick it whole; null for a dragged area. A recording follows only this one.</param>
public sealed record PickedArea(Grably.Core.Imaging.PixelBuffer Image, PixelRect Area, WindowInfo? Source, DateTime CapturedAt, WindowInfo? Clicked = null);

/// <summary>
/// Takes a screenshot: freezes the whole virtual desktop at once, picks the area (overlay, monitor under the pointer,
/// or the foreground window), crops, and hands the result to <see cref="CaptureDelivery"/>. Runs on the UI thread.
/// </summary>
public sealed class ScreenshotService(
    SettingsStore settings, CaptureDelivery delivery, GlobalHotkeyService hotkeys, UserNotifications notifications, AppSources apps,
    ILogger<ScreenshotService> logger)
{
    /// <summary>True while a capture is being taken (including while the overlay is open).</summary>
    public bool IsBusy => _busy;

    private bool _busy;

    /// <summary>
    /// Runs a capture feature that needs the screen to itself (text capture, scrolling capture), so hotkeys pressed
    /// meanwhile cannot start a second overlay. Returns false, without running it, while another capture is going on.
    /// </summary>
    public async Task<bool> RunExclusiveAsync(Func<Task> work)
    {
        if (_busy)
        {
            logger.LogInformation("Capture ignored: a capture is already in progress");
            return false;
        }

        _busy = true;
        try
        {
            await work();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "Capture failed");
            notifications.Show($"The capture failed: {ex.Message}");
        }
        finally
        {
            _busy = false;
        }

        return true;
    }

    /// <summary>
    /// Freezes the screen and lets the user drag an area or click a window, with <paramref name="hint"/> shown at the
    /// top. Call it inside <see cref="RunExclusiveAsync"/>. Returns null when cancelled.
    /// </summary>
    public async Task<PickedArea?> PickAreaAsync(string hint)
    {
        var desktop = MonitorService.VirtualScreen;
        var monitors = MonitorService.GetMonitors();
        var image = ScreenGrabber.Grab(desktop);
        var capturedAt = DateTime.Now;
        var selection = new RegionSelection(desktop, monitors, WindowEnumerator.GetVisibleWindows(), settings.Current.Screenshot.AdjustBeforeCapture)
        {
            Hint = hint,
        };
        if (await RegionOverlay.RunAsync(selection, image, monitors, hotkeys) is not { IsEmpty: false } area)
        {
            return null;
        }

        return new PickedArea(image.Crop(area.Offset(-desktop.X, -desktop.Y)), area, selection.SourceWindow, capturedAt, selection.ClickedWindow);
    }

    /// <summary>
    /// Freezes the screen and runs the overlay for something other than a capture (picking colours, measuring).
    /// Call it inside <see cref="RunExclusiveAsync"/>. The selection tells what the user did; the image is the frozen
    /// desktop, whose pixel (0,0) is <c>Desktop</c>'s top-left.
    /// </summary>
    public async Task<(RegionSelection Selection, Grably.Core.Imaging.PixelBuffer Image, PixelRect Desktop)> RunOverlayAsync(
        SelectionPurpose purpose, string hint)
    {
        var desktop = MonitorService.VirtualScreen;
        var monitors = MonitorService.GetMonitors();
        var image = ScreenGrabber.Grab(desktop);
        var selection = new RegionSelection(desktop, monitors, WindowEnumerator.GetVisibleWindows(), adjustBeforeCapture: false)
        {
            Purpose = purpose,
            Hint = hint,
        };
        await RegionOverlay.RunAsync(selection, image, monitors, hotkeys);
        return (selection, image, desktop);
    }

    /// <param name="kind">What to capture.</param>
    /// <param name="window">
    /// For <see cref="CaptureKind.Window"/>: the window to capture. Null means the current foreground window, which is
    /// right for hotkeys but not for the tray menu (it takes the foreground itself).
    /// </param>
    /// <param name="delaySeconds">
    /// Count down this long before the picture is taken; null uses the delay from Settings. A region is picked first
    /// and the countdown runs after, so what is opened meanwhile (a menu, a hover) is in the picture.
    /// </param>
    /// <param name="fixedSize">For <see cref="CaptureKind.Region"/>: the pointer carries an area of this size.</param>
    /// <param name="repeatLastArea">
    /// For <see cref="CaptureKind.Region"/>: take the area picked last time without the overlay; when there is none
    /// (or the monitors changed), pick one as usual.
    /// </param>
    public async Task CaptureAsync(
        CaptureKind kind, nint? window = null, int? delaySeconds = null, PixelSize? fixedSize = null, bool repeatLastArea = false)
    {
        if (_busy)
        {
            logger.LogInformation("{Kind} capture ignored: a capture is already in progress", kind);
            return;
        }

        _busy = true;
        try
        {
            var options = settings.Current.Screenshot;
            var delay = Math.Clamp(delaySeconds ?? options.DelaySeconds, 0, 60);
            if (delay > 0 && kind != CaptureKind.Region && !await CountdownAsync(delay, null))
            {
                logger.LogInformation("{Kind} capture cancelled during the countdown", kind);
                return;
            }

            // Read the foreground window before the overlay appears, then freeze the screen. Grably's own windows
            // (the Library, later the editor) are valid targets: they are in the frozen image like everything else.
            var foreground = window is { } handle ? WindowEnumerator.GetWindow(handle) : WindowEnumerator.GetForegroundWindow();
            var desktop = MonitorService.VirtualScreen;
            var monitors = MonitorService.GetMonitors();
            var image = ScreenGrabber.Grab(desktop, options.IncludeCursor);
            var capturedAt = DateTime.Now;

            PixelRect? area;
            WindowInfo? source = null;
            switch (kind)
            {
                case CaptureKind.FullScreen:
                    var pointer = ScreenPointer.Position();
                    var monitor = monitors.FirstOrDefault(m => m.Bounds.Contains(pointer))
                        ?? monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
                    area = monitor.Bounds;
                    break;

                case CaptureKind.Window:
                    if (foreground is null)
                    {
                        notifications.Show("There is no window to capture. Click the window first, then capture.");
                        return;
                    }

                    area = foreground.Bounds.Intersect(desktop);
                    source = foreground;
                    break;

                default:
                    var windows = WindowEnumerator.GetVisibleWindows();
                    var layout = CaptureAreas.LayoutKey(monitors);
                    var remembered = settings.Current.Capture;
                    if (repeatLastArea
                        && CaptureAreas.Repeatable(remembered.LastArea, remembered.LastLayout, layout, desktop) is { } last)
                    {
                        area = last;
                        source = WindowHitTest.WindowAt(windows, last.Center);
                        break;
                    }

                    if (repeatLastArea)
                    {
                        notifications.Show(remembered.LastArea is null
                            ? "There is no area to repeat yet. Pick one now; next time it is taken again."
                            : "The monitors changed since the last area was picked. Pick it again.");
                    }

                    var selection = new RegionSelection(desktop, monitors, windows, options.AdjustBeforeCapture)
                    {
                        FixedSize = fixedSize,
                        Hint = (fixedSize is { } size
                            ? $"Move the {CaptureAreas.Describe(size)} area and click to capture. Esc cancels."
                            : "Click a window or drag to select an area. Esc cancels.")
                            + (delay > 0 ? $" The picture is taken {delay} seconds after." : ""),
                    };
                    area = await RegionOverlay.RunAsync(selection, image, monitors, hotkeys);
                    source = selection.SourceWindow;
                    if (area is { IsEmpty: false } picked)
                    {
                        RememberArea(picked, layout);
                    }

                    break;
            }

            if (area is not { IsEmpty: false } target)
            {
                logger.LogInformation("{Kind} capture cancelled", kind);
                return;
            }

            if (kind == CaptureKind.Region && delay > 0)
            {
                // Picked on the frozen screen; now wait, then take the screen as it is at the end of the countdown.
                if (!await CountdownAsync(delay, target))
                {
                    logger.LogInformation("{Kind} capture cancelled during the countdown", kind);
                    return;
                }

                image = ScreenGrabber.Grab(desktop, options.IncludeCursor);
                capturedAt = DateTime.Now;
            }

            var cropped = image.Crop(target.Offset(-desktop.X, -desktop.Y));
            delivery.Deliver(new CaptureResult(cropped, target, kind, apps.Describe(source), capturedAt));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "{Kind} capture failed", kind);
            notifications.Show($"The screenshot failed: {ex.Message}");
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>
    /// Counts down over the monitor holding the middle of <paramref name="area"/>, or the one under the pointer; false
    /// when Esc cancelled it. The countdown is excluded from captures.
    /// </summary>
    private async Task<bool> CountdownAsync(int seconds, PixelRect? area)
    {
        var point = area?.Center ?? ScreenPointer.Position();
        var monitors = MonitorService.GetMonitors();
        var monitor = monitors.FirstOrDefault(m => m.Bounds.Contains(point)) ?? monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
        using var cancel = new CancellationTokenSource();
        using var escape = hotkeys.RegisterTemporary(Escape, cancel.Cancel);
        return await new Recording.CountdownWindow(monitor.WorkArea).RunAsync(seconds, cancel.Token);
    }

    /// <summary>Keeps the picked area for "Repeat last area". A failed save only loses that memory.</summary>
    private void RememberArea(PixelRect area, string layout)
    {
        var current = settings.Current;
        current.Capture.LastArea = CaptureAreas.Format(area);
        current.Capture.LastLayout = layout;
        try
        {
            settings.Save(current);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not remember the captured area");
        }
    }

    private static readonly Core.Hotkeys.HotkeyGesture Escape = Core.Hotkeys.HotkeyGesture.Parse("Esc");
}
