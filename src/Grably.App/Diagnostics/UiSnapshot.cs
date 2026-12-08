#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Grably.App.Capture.Overlay;
using Grably.App.Editor;
using Grably.App.Imaging;
using Grably.App.Library;
using Grably.App.ViewModels;
using Grably.App.Views;
using Grably.Core;
using Grably.Core.Annotations;
using Grably.Core.Capture;
using Grably.Core.Geometry;
using Grably.Core.Hotkeys;
using Grably.Core.Imaging;
using Grably.Core.Library;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Grably.App.Diagnostics;

/// <summary>
/// Debug-only: renders a window or the capture overlay to a PNG and exits, so layouts can be reviewed as images
/// without anyone looking at the screen.
/// Usage: Grably.exe --ui-snapshot (window) --out file.png [--theme dark], where window is one of
/// <see cref="Known"/>. Sample data lives in a temporary folder, never in the user's library.
/// </summary>
internal static class UiSnapshot
{
    private const string Known =
        "Library, LibraryShowcase, LibraryList, LibrarySmall, LibraryLarge, LibraryFiltered, LibraryEmpty, Settings, SettingsConflict, SettingsYouTube, Editor, EditorBeautify, EditorSmartRedact, Trim, PreRecord, PreRecordUnavailable, "
        + "PreLive, PreLiveYouTube, RecordingBar, LiveBar, LiveBarReconnecting, OverlayHover, OverlayDrag, OverlayAdjust, OverlayFixedSize, OverlayPickColour, OverlayMeasure, OverlayMeasureArea, Pin, StepCapture, RecordingBarDraw, RecordingArea, EditorPlacement";

    /// <summary>Tall enough for the whole Settings page in one image.</summary>
    private const double SettingsHeight = 4900;

    /// <summary>Where recording windows are placed for snapshots: far off every screen.</summary>
    private static readonly PixelRect OffScreen = new(-30000, -30000, 1280, 720);

    /// <param name="drawing">With draw mode on (the Draw button highlighted).</param>
    private static Window SampleControlBar(bool drawing = false)
    {
        var surface = new Recording.DrawingSurface(OffScreen, new Core.Recording.DrawTimeline(), () => TimeSpan.Zero);
        var bar = new Recording.RecordingControlBar(OffScreen, OffScreen, microphone: true, drawing: surface);
        bar.Update(TimeSpan.FromSeconds(83), paused: false, muted: true);
        bar.ShowDrawing(drawing);
        return bar.Window;
    }

    /// <summary>The step capture panel after three steps.</summary>
    private static Window SampleStepCapture()
    {
        var panel = new Capture.StepCaptureWindow(OffScreen, OffScreen);
        panel.Update(3, full: false, Core.Capture.StepGuide.MaxSteps);
        return panel;
    }

    /// <summary>The live control bar: live and muted, or reconnecting with the reason in its tooltip.</summary>
    private static Window SampleLiveBar(bool reconnecting)
    {
        var bar = new Recording.RecordingControlBar(OffScreen, OffScreen, microphone: true, live: true);
        bar.Update(TimeSpan.FromSeconds(1265), paused: false, muted: reconnecting);
        bar.ShowStream(reconnecting ? Core.Recording.StreamState.Reconnecting : Core.Recording.StreamState.Live, null);
        return bar.Window;
    }

    /// <summary>The pre-record bar; with <paramref name="failures"/>, as it looks when the microphone and camera failed.</summary>
    /// <param name="youTube">Going live with a YouTube account: the channel, title and privacy row.</param>
    private static Window SamplePreRecord(bool failures, bool live = false, bool youTube = false)
    {
        var bar = new Recording.PreRecordWindow(
            OffScreen, OffScreen, new Recording.PreRecordChoice(true, true, 30, Camera: failures), live: live,
            youTube: youTube ? new Recording.YouTubeLiveDefaults("Grably Studio", "Building a release, live", Core.YouTube.BroadcastPrivacy.Unlisted) : null);
        if (failures)
        {
            bar.ShowFailuresForSnapshot();
        }

        return bar.Window;
    }

    public static int Run(SnapshotRequest request, IServiceProvider services, ILogger logger)
    {
        var scratch = Path.Combine(Path.GetTempPath(), $"grably-snapshot-{Guid.NewGuid():N}");
        RenderTargetBitmap bitmap;
        try
        {
            bitmap = request.Window.ToLowerInvariant() switch
            {
                "library" => RenderWindow(SampleLibrary(services, scratch, withItems: true)),
                "libraryshowcase" => RenderWindow(SampleLibrary(services, scratch, withItems: true, showcase: true)),
                "librarylist" => RenderWindow(SampleLibrary(services, scratch, withItems: true, showcase: true, view: Core.Settings.LibraryView.List)),
                "librarysmall" => RenderWindow(SampleLibrary(services, scratch, withItems: true, showcase: true, size: Core.Settings.LibraryTileSize.Small)),
                "librarylarge" => RenderWindow(SampleLibrary(services, scratch, withItems: true, showcase: true, size: Core.Settings.LibraryTileSize.Large)),
                "libraryfiltered" => RenderWindow(SampleLibrary(services, scratch, withItems: true, showcase: true, app: "chrome")),
                "libraryempty" => RenderWindow(SampleLibrary(services, scratch, withItems: false)),
                "settings" => RenderWindow(SampleSettings(services, conflict: false), height: SettingsHeight),
                "settingsconflict" => RenderWindow(SampleSettings(services, conflict: true), height: SettingsHeight),
                "settingsyoutube" => RenderWindow(SampleSettings(services, conflict: false, youTube: true), height: SettingsHeight),
                "prerecord" => RenderWindow(SamplePreRecord(failures: false)),
                "prerecordunavailable" => RenderWindow(SamplePreRecord(failures: true)),
                "prelive" => RenderWindow(SamplePreRecord(failures: false, live: true)),
                "preliveyoutube" => RenderWindow(SamplePreRecord(failures: false, live: true, youTube: true)),
                "recordingbar" => RenderWindow(SampleControlBar()),
                "recordingbardraw" => RenderWindow(SampleControlBar(drawing: true)),
                "livebar" => RenderWindow(SampleLiveBar(reconnecting: false)),
                "livebarreconnecting" => RenderWindow(SampleLiveBar(reconnecting: true)),
                "stepcapture" => RenderWindow(SampleStepCapture()),
                "overlayhover" => RenderOverlay(OverlayScenario.Hover),
                "overlaydrag" => RenderOverlay(OverlayScenario.Drag),
                "overlayadjust" => RenderOverlay(OverlayScenario.Adjust),
                "overlayfixedsize" => RenderOverlay(OverlayScenario.FixedSize),
                "overlaypickcolour" => RenderOverlay(OverlayScenario.PickColour),
                "overlaymeasure" => RenderOverlay(OverlayScenario.Measure),
                "overlaymeasurearea" => RenderOverlay(OverlayScenario.MeasureArea),
                "editor" => RenderWindow(SampleEditor(services)),
                "editorbeautify" => RenderWindow(SampleEditor(services, beautify: true)),
                "editorsmartredact" => RenderWindow(SampleEditor(services, smartRedact: true)),
                "pin" => RenderWindow(SamplePin()),
                "recordingarea" => CheckRecordingArea(logger),
                "editorplacement" => CheckEditorPlacement(services, logger),
                "trim" => RenderWindow(SampleTrim(services, scratch, logger)),
                _ => throw new ArgumentException($"Unknown window '{request.Window}'. Known: {Known}."),
            };
        }
        finally
        {
            SqliteConnection.ClearAllPools(); // release the sample database so its folder can go
            try
            {
                if (Directory.Exists(scratch))
                {
                    Directory.Delete(scratch, recursive: true);
                }
            }
            catch (IOException ex)
            {
                logger.LogDebug(ex, "Could not delete {Folder}", scratch);
            }
        }

        var output = Path.GetFullPath(request.OutputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = File.Create(output))
        {
            encoder.Save(file);
        }

        logger.LogInformation("UI snapshot of {Window} written to {Path} ({Width}x{Height})",
            request.Window, output, bitmap.PixelWidth, bitmap.PixelHeight);
        return 0;
    }

    /// <param name="height">A taller window than usual, to show a whole scrolling page in one image.</param>
    private static RenderTargetBitmap RenderWindow(Window window, double? height = null)
    {
        if (height is { } h)
        {
            window.MinHeight = window.MaxHeight = window.Height = h;
        }

        // Show it off-screen so layout and data binding run exactly as they would for the user.
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.Left = SystemParameters.VirtualScreenLeft - window.Width - 200;
        window.Top = SystemParameters.VirtualScreenTop;
        window.Show();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

        var root = (FrameworkElement)window.Content;
        var size = new Size(Math.Ceiling(root.ActualWidth), Math.Ceiling(root.ActualHeight));
        var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;

        // The real window background is Mica, which only exists on screen; paint the theme background instead.
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var background = Application.Current.TryFindResource("ApplicationBackgroundBrush") as Brush ?? Brushes.White;
            dc.DrawRectangle(background, null, new Rect(size));
            // Map exactly the root's own area: by default a VisualBrush stretches the content bounds, which include
            // anything overflowing the window, and squashes the picture.
            var brush = new VisualBrush(root) { Viewbox = new Rect(size), ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
            dc.DrawRectangle(brush, null, new Rect(size));
        }

        var bitmap = new RenderTargetBitmap(
            (int)(size.Width * scale), (int)(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        window.Close();
        return bitmap;
    }

    /// <summary>
    /// The dashed outline of the area to record, shown for a moment over a 400x300 area in the middle of each real
    /// monitor: its window must sit exactly 4 pixels outside the area on every one, whatever the monitor's scale.
    /// Throws when it does not; the image is the outline as drawn on the last monitor.
    /// </summary>
    private static RenderTargetBitmap CheckRecordingArea(ILogger logger)
    {
        RenderTargetBitmap? bitmap = null;
        var problems = new List<string>();
        foreach (var monitor in Platform.Display.MonitorService.GetMonitors())
        {
            var area = new PixelRect(monitor.Bounds.Center.X - 200, monitor.Bounds.Center.Y - 150, 400, 300);
            var frame = new Recording.RegionFrameWindow(area);
            frame.Show();
            frame.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var handle = new System.Windows.Interop.WindowInteropHelper(frame).Handle;
            var actual = Platform.Display.WindowActions.Bounds(handle);
            var expected = new PixelRect(area.X - 4, area.Y - 4, area.Width + 8, area.Height + 8);
            var root = (FrameworkElement)frame.Content;
            var scale = VisualTreeHelper.GetDpi(frame).DpiScaleX;
            var drawn = new PixelSize((int)Math.Round(root.ActualWidth * scale), (int)Math.Round(root.ActualHeight * scale));
            logger.LogInformation("Recording area outline on monitor {Monitor} ({Dpi} dpi): expected {Expected}, window {Actual}, drawn {Drawn}",
                monitor.Index, monitor.Dpi, expected, actual, drawn);
            if (actual != expected || Math.Abs(drawn.Width - expected.Width) > 1 || Math.Abs(drawn.Height - expected.Height) > 1)
            {
                problems.Add($"monitor {monitor.Index} ({monitor.Dpi} dpi): expected {expected}, window {actual}, drawn {drawn}");
            }

            bitmap = new RenderTargetBitmap(
                (int)Math.Ceiling(root.ActualWidth * scale), (int)Math.Ceiling(root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(root);
            frame.Close();
        }

        return problems.Count == 0 && bitmap is not null
            ? bitmap
            : throw new InvalidOperationException("The recording area outline is misplaced: " + string.Join("; ", problems));
    }

    /// <summary>
    /// The editor opened on each real monitor with a picture as large as the biggest one, as after a full-screen
    /// capture: it must open inside that monitor's work area, centred, title bar included. Throws when it does not;
    /// the image is the editor as opened on the last monitor.
    /// </summary>
    private static RenderTargetBitmap CheckEditorPlacement(IServiceProvider services, ILogger logger)
    {
        RenderTargetBitmap? bitmap = null;
        var problems = new List<string>();
        var monitors = Platform.Display.MonitorService.GetMonitors();
        var biggest = monitors.MaxBy(m => m.Bounds.Width * m.Bounds.Height)!.Bounds;
        var image = SyntheticDesktop(new PixelRect(0, 0, biggest.Width, biggest.Height), new PixelRect(200, 150, 900, 600));
        foreach (var monitor in monitors)
        {
            var source = new EditorDocumentSource
            {
                Original = image,
                OriginalPng = [],
                Document = AnnotationDocument.ForImage(image.Width, image.Height),
                ProjectPath = Path.Combine(Path.GetTempPath(), "snapshot.grably"),
            };
            var window = ActivatorUtilities.CreateInstance<EditorWindow>(services, source);
            var expected = Views.WindowPlacement.CenterOnMonitor(window, window.SizeForImage, monitor);
            window.ShowActivated = false;
            window.Show();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var actual = Platform.Display.WindowActions.Bounds(new System.Windows.Interop.WindowInteropHelper(window).Handle);
            logger.LogInformation("Editor on monitor {Monitor} ({Dpi} dpi, work area {Work}): expected {Expected}, actual {Actual}",
                monitor.Index, monitor.Dpi, monitor.WorkArea, expected, actual);
            if (actual is not { } a || a != expected || !monitor.WorkArea.Contains(a))
            {
                problems.Add($"monitor {monitor.Index} ({monitor.Dpi} dpi, work area {monitor.WorkArea}): expected {expected}, got {actual}");
            }

            var root = (FrameworkElement)window.Content;
            var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
            bitmap = new RenderTargetBitmap(
                (int)Math.Ceiling(root.ActualWidth * scale), (int)Math.Ceiling(root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(root);
            window.Close();
        }

        return problems.Count == 0 && bitmap is not null
            ? bitmap
            : throw new InvalidOperationException("The editor opened outside its monitor: " + string.Join("; ", problems));
    }

    /// <summary>A pin of part of the synthetic desktop, placed off-screen (it places itself in physical pixels).</summary>
    private static Window SamplePin()
    {
        var desktop = new PixelRect(0, 0, 1280, 800);
        var image = SyntheticDesktop(desktop, new PixelRect(160, 120, 640, 420)).Crop(new PixelRect(120, 90, 520, 320));
        var offscreen = new PixelPoint((int)SystemParameters.VirtualScreenLeft - 3000, (int)SystemParameters.VirtualScreenTop);
        return new Capture.PinWindow(Imaging.BitmapConversion.ToBitmapSource(image), offscreen, image.Size);
    }

    private enum OverlayScenario
    {
        Hover,
        Drag,
        Adjust,
        FixedSize,
        PickColour,
        Measure,
        MeasureArea,
    }

    /// <summary>The overlay over a synthetic 1280x800 desktop with one fake window, in a scripted state.</summary>
    private static RenderTargetBitmap RenderOverlay(OverlayScenario scenario)
    {
        var desktop = new PixelRect(0, 0, 1280, 800);
        var monitor = new MonitorInfo(0, "Synthetic", desktop, desktop with { Height = 752 }, 96, true);
        var window = new WindowInfo(1, "Sample window", 1, "sample", "SampleClass", new PixelRect(160, 120, 640, 420));
        var image = SyntheticDesktop(desktop, window.Bounds);
        var selection = new RegionSelection(desktop, [monitor], [window], adjustBeforeCapture: scenario == OverlayScenario.Adjust)
        {
            FixedSize = scenario == OverlayScenario.FixedSize ? new PixelSize(480, 270) : null,
            Purpose = scenario switch
            {
                OverlayScenario.PickColour => SelectionPurpose.PickColour,
                OverlayScenario.Measure or OverlayScenario.MeasureArea => SelectionPurpose.Measure,
                _ => SelectionPurpose.Capture,
            },
            Hint = scenario switch
            {
                OverlayScenario.FixedSize => "Move the 480 × 270 area and click to capture. Esc cancels.",
                OverlayScenario.PickColour => Capture.ScreenToolsService.PickHint,
                OverlayScenario.Measure or OverlayScenario.MeasureArea => Capture.ScreenToolsService.MeasureHint,
                _ => "Click a window or drag to select an area. Esc cancels.",
            },
        };

        switch (scenario)
        {
            case OverlayScenario.Hover:
                selection.MovePointer(new PixelPoint(420, 300));
                break;
            case OverlayScenario.PickColour:
                selection.MovePointer(new PixelPoint(300, 135)); // on the sample window's title bar edge
                break;
            case OverlayScenario.Measure:
                selection.MovePointer(new PixelPoint(420, 300)); // inside the sample window: the guides reach its text lines
                break;
            case OverlayScenario.MeasureArea:
                selection.Press(new PixelPoint(160, 120));
                selection.MovePointer(new PixelPoint(799, 539));
                selection.Release(new PixelPoint(799, 539));
                selection.MovePointer(new PixelPoint(900, 650));
                break;
            case OverlayScenario.FixedSize:
                selection.MovePointer(new PixelPoint(1150, 420)); // near the right edge: the area stays on screen
                break;
            case OverlayScenario.Drag:
                selection.MovePointer(new PixelPoint(520, 260));
                selection.Press(new PixelPoint(520, 260));
                selection.MovePointer(new PixelPoint(1010, 610));
                break;
            case OverlayScenario.Adjust:
                selection.Press(new PixelPoint(520, 260));
                selection.MovePointer(new PixelPoint(1010, 610));
                selection.Release(new PixelPoint(1010, 610));
                selection.MovePointer(new PixelPoint(700, 420));
                break;
        }

        var surface = new OverlaySurface(selection, monitor, image, desktop);
        surface.Measure(new Size(desktop.Width, desktop.Height));
        surface.Arrange(new Rect(0, 0, desktop.Width, desktop.Height));
        surface.UpdateLayout();

        var bitmap = new RenderTargetBitmap(desktop.Width, desktop.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(surface);
        return bitmap;
    }

    /// <summary>The editor over a synthetic screenshot with one of every annotation and the rectangle selected.</summary>
    /// <summary>
    /// The trim editor on a generated 12-second test video with a tone, trimmed to 1-11 s with 4-6 s cut out, a
    /// selection, and the playhead inside it. Needs the bundled ffmpeg.
    /// </summary>
    private static Window SampleTrim(IServiceProvider services, string scratch, ILogger logger)
    {
        var ffmpeg = Platform.Recording.FfmpegLocator.Find();
        Directory.CreateDirectory(scratch);
        var video = Path.Combine(scratch, "Grably_2026-11-23_10-24-02.mp4");
        var (code, errors) = Wait(Platform.Recording.FfmpegProcess.RunAsync(
            ffmpeg,
            ["-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=30", "-f", "lavfi", "-i", "sine=frequency=330:sample_rate=48000",
                "-af", "volume='0.2+0.8*abs(sin(t*1.3))':eval=frame", "-t", "12", "-c:v", "mpeg4", "-q:v", "3", "-g", "30", "-c:a", "aac", "-shortest", "-y", video],
            TimeSpan.FromMinutes(1)));
        if (code != 0)
        {
            throw new InvalidOperationException($"The sample video could not be made: {errors}");
        }

        var window = new Trim.TrimWindow(services.GetRequiredService<Trim.TrimService>(), video, ffmpeg, logger, remember: false);
        Wait(window.PrepareSampleAsync());
        return window;
    }

    /// <summary>Keeps the UI thread's messages flowing while <paramref name="task"/> runs (its awaits come back here).</summary>
    private static void Wait(Task task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }

    private static T Wait<T>(Task<T> task)
    {
        Wait((Task)task);
        return task.Result;
    }

    /// <param name="beautify">With a frame and watermark, a spotlight, a lens and stamps, and the Beautify panel open.</param>
    /// <param name="smartRedact">With the Smart redact bar open over three made-up finds (OCR is not run).</param>
    private static EditorWindow SampleEditor(IServiceProvider services, bool beautify = false, bool smartRedact = false)
    {
        var area = new PixelRect(0, 0, 960, 600);
        var image = SyntheticDesktop(area, new PixelRect(80, 60, 640, 420));
        var doc = AnnotationDocument.ForImage(area.Width, area.Height);
        var rect = new RectangleItem { Rect = new RectD(120, 140, 260, 90) };
        doc.Items.Add(new RedactItem { Rect = new RectD(420, 250, 240, 40), Mode = RedactMode.Pixelate, Strength = 10 });
        doc.Items.Add(new StrokeItem
        {
            Kind = StrokeKind.Highlighter,
            Points = [new PointD(110, 330), new PointD(520, 330)],
            Style = new AnnotationStyle { Stroke = new Rgba(0xFF, 0xE6, 0x00), Thickness = 18, Opacity = 0.45, Shadow = false },
        });
        doc.Items.Add(rect);
        doc.Items.Add(new LineItem { Start = new PointD(760, 120), End = new PointD(400, 180), Heads = ArrowHeads.End });
        doc.Items.Add(new EllipseItem { Rect = new RectD(500, 360, 160, 90) });
        doc.Items.Add(new StepItem { Center = new PointD(100, 140), Number = 1 });
        doc.Items.Add(new StepItem { Center = new PointD(760, 400), Number = 2 });
        doc.Items.Add(new TextItem { Position = new PointD(740, 160), Text = "Click Save\nwhen done", Background = new Rgba(0xFF, 0xFF, 0xFF) });
        var approved = new StampItem { Rect = new RectD(700, 480, 220, 78), Kind = StampKind.Approved, Style = new AnnotationStyle { Stroke = new Rgba(0x10, 0x89, 0x3E), Shadow = false } };
        if (beautify)
        {
            doc.Frame = new FrameStyle { Watermark = "grably.example" };
            doc.Items.Insert(0, new SpotlightItem { Rect = new RectD(90, 120, 320, 130) });
            doc.Items.Add(new MagnifierItem { Rect = new RectD(250, 400, 150, 150), Zoom = 3, Style = new AnnotationStyle { Stroke = new Rgba(0xFF, 0xFF, 0xFF), Thickness = 4 } });
            doc.Items.Add(new StampItem { Rect = new RectD(40, 500, 64, 64), Kind = StampKind.Tick, Style = new AnnotationStyle { Stroke = new Rgba(0x10, 0x89, 0x3E), Shadow = false } });
            doc.Items.Add(approved);
        }

        var source = new EditorDocumentSource
        {
            Original = image,
            OriginalPng = [],
            Document = doc,
            ImagePath = @"C:\Users\you\Pictures\Grably\Grably_2026-11-14_15-30-05.png",
            ProjectPath = Path.Combine(Path.GetTempPath(), "snapshot.grably"),
        };
        var window = ActivatorUtilities.CreateInstance<EditorWindow>(services, source);
        window.Width = 1100;
        window.Height = 820;
        window.Editor.Tool = EditorTool.Select;
        window.Editor.Select(beautify ? approved : rect);
        if (beautify && window.DataContext is EditorViewModel model)
        {
            model.ShowBeautify = true;
        }

        if (smartRedact && window.DataContext is EditorViewModel redact)
        {
            redact.StartSmartRedact(
            [
                new(Core.Text.SensitiveKind.Email, new RectD(120, 372, 210, 14)),
                new(Core.Text.SensitiveKind.Email, new RectD(120, 412, 180, 14)),
                new(Core.Text.SensitiveKind.Phone, new RectD(430, 412, 150, 14)),
                new(Core.Text.SensitiveKind.CardNumber, new RectD(120, 452, 260, 14)),
            ]);
            window.Editor.Select(null);
            window.Editor.History.MarkSaved(); // so closing the snapshot does not ask to save
        }

        return window;
    }

    /// <summary>The Library over a throwaway library with a few screenshots: editable, plain and missing.</summary>
    /// <param name="showcase">For the README: no missing file, and a recording and a GIF among the screenshots.</param>
    /// <param name="view">How the items are shown; the user's saved choice is neither used nor changed.</param>
    /// <param name="app">Only the items from this app, chosen in the sidebar.</param>
    private static LibraryWindow SampleLibrary(
        IServiceProvider services, string folder, bool withItems, bool showcase = false,
        Core.Settings.LibraryView view = Core.Settings.LibraryView.Grid,
        Core.Settings.LibraryTileSize size = Core.Settings.LibraryTileSize.Medium,
        string? app = null)
    {
        var paths = new AppPaths(
            Path.Combine(folder, "roaming"), Path.Combine(folder, "local"), Path.Combine(folder, "Pictures"), Path.Combine(folder, "Videos"));
        var library = new LibraryService(paths, services.GetRequiredService<ILogger<LibraryService>>());
        if (view == Core.Settings.LibraryView.Grid && size == Core.Settings.LibraryTileSize.Medium && showcase && app is null)
        {
            // The README's Library shows the Go live button, which only shows once going live is ready.
            services.GetRequiredService<Recording.YouTubeAccount>().ShowSignedInForSnapshot("Grably Studio");
        }

        if (withItems)
        {
            (string Title, string App, string? AppName, double HoursAgo, int Width, int Height, bool Editable, bool Missing)[] samples =
            [
                ("Grably_2026-11-22_15-30-05", "Code", "Visual Studio Code", 0.5, 1280, 800, true, false),
                ("Checkout error", "msedge", "Microsoft Edge", 3, 960, 600, false, false),
                ("Grably_2026-11-21_09-12-44", "ms-teams", "Microsoft Teams", 26, 1600, 900, true, false),
                ("Quarterly chart", "EXCEL", "Microsoft Excel", 50, 800, 800, false, false),
                ("Grably_2026-11-18_17-02-10", "explorer", null, 100, 1920, 1080, false, true),
                ("Login form", "chrome", "Google Chrome", 150, 700, 900, false, false),
            ];
            Directory.CreateDirectory(paths.DefaultScreenshotsFolder);
            Directory.CreateDirectory(paths.ProjectsFolder);
            foreach (var sample in samples)
            {
                var area = new PixelRect(0, 0, sample.Width, sample.Height);
                var window = new PixelRect(sample.Width / 8, sample.Height / 8, sample.Width * 5 / 8, sample.Height / 2);
                var image = SyntheticDesktop(area, window).ToBitmapSource();
                var file = Path.Combine(paths.DefaultScreenshotsFolder, sample.Title + ".png");
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using (var stream = File.Create(file))
                {
                    encoder.Save(stream);
                }

                var project = Path.Combine(paths.ProjectsFolder, sample.Title + ".grably");
                if (sample.Editable)
                {
                    File.WriteAllBytes(project, []);
                }

                var item = library.RecordSave(file, project, image)
                    ?? throw new InvalidOperationException("The sample library could not be written.");
                library.Repository.Update(item with
                {
                    ProjectPath = sample.Editable ? project : null,
                    SourceApp = sample.App,
                    SourceAppName = sample.AppName,
                    CreatedUtc = DateTime.UtcNow.AddHours(-sample.HoursAgo),
                });
                if (sample.Missing && !showcase)
                {
                    File.Delete(file);
                }
            }

            if (showcase)
            {
                Directory.CreateDirectory(paths.DefaultVideosFolder);
                foreach (var (title, kind, seconds, hoursAgo) in new[]
                         {
                             ("Product demo", LibraryItemKind.Recording, 134.0, 1.5),
                             ("Signup flow", LibraryItemKind.Gif, 9.0, 2.0),
                         })
                {
                    var file = Path.Combine(paths.DefaultVideosFolder, title + (kind == LibraryItemKind.Gif ? ".gif" : ".mp4"));
                    File.WriteAllBytes(file, []);
                    var frame = SyntheticDesktop(new PixelRect(0, 0, 1280, 720), new PixelRect(200, 120, 880, 480)).ToBitmapSource();
                    library.AddRecording(file, TimeSpan.FromSeconds(seconds), 1280, 720, frame, new CaptureSource(title, "chrome", "Google Chrome"), DateTime.Now.AddHours(-hoursAgo), kind);
                }

                var sound = Path.Combine(paths.DefaultVideosFolder, "Product demo_edited.m4a");
                File.WriteAllBytes(sound, []);
                library.AddRecording(
                    sound, TimeSpan.FromSeconds(134), 0, 0, SampleWaveform(), new CaptureSource("Product demo", "chrome", "Google Chrome"),
                    DateTime.Now.AddHours(-1.2), LibraryItemKind.Audio);
            }
        }

        // Drawn icons in the sample folder, never the ones saved for this user's apps; one app has none yet.
        var apps = new AppSources(paths, services.GetRequiredService<ILogger<AppSources>>());
        if (withItems)
        {
            Directory.CreateDirectory(paths.AppIconsFolder);
            foreach (var (process, color) in new[] { ("Code", "#2F80ED"), ("msedge", "#13A891"), ("ms-teams", "#6264A7"), ("EXCEL", "#1D7044"), ("chrome", "#E8A317") })
            {
                SampleIcon(process, (Color)ColorConverter.ConvertFromString(color), apps.IconPath(process));
            }
        }

        var viewModel = ActivatorUtilities.CreateInstance<LibraryViewModel>(services, library, apps);
        viewModel.ShowForSnapshot(view, size, app);
        return ActivatorUtilities.CreateInstance<LibraryWindow>(services, viewModel);
    }

    /// <summary>A stand-in for a sound's thumbnail: a wave in Grably orange on black, as ffmpeg's showwavespic draws it.</summary>
    private static BitmapSource SampleWaveform()
    {
        const int width = 720, height = 480;
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.Black, null, new Rect(0, 0, width, height));
            var pen = new Pen(new SolidColorBrush(Color.FromRgb(0xF2, 0x8C, 0x28)), 1);
            for (var x = 0; x < width; x++)
            {
                var amplitude = (0.35 + (0.3 * Math.Sin(x / 37.0)) + (0.2 * Math.Sin(x / 5.3))) * height / 2 * Math.Sqrt(Math.Abs(Math.Sin(x / 90.0)));
                context.DrawLine(pen, new Point(x + 0.5, (height / 2) - amplitude), new Point(x + 0.5, (height / 2) + amplitude));
            }
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>A stand-in app icon: the app's first letter on a rounded square of its colour.</summary>
    private static void SampleIcon(string app, Color color, string path)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRoundedRectangle(new SolidColorBrush(color), null, new Rect(1, 1, 30, 30), 7, 7);
            var letter = new FormattedText(
                app[..1].ToUpperInvariant(), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 18, Brushes.White, 1);
            context.DrawText(letter, new Point((32 - letter.Width) / 2, (32 - letter.Height) / 2));
        }

        var bitmap = new RenderTargetBitmap(AppSources.IconSize, AppSources.IconSize, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    /// <summary>The Settings window; with <paramref name="conflict"/>, as it looks when PrintScreen is taken.</summary>
    /// <param name="youTube">Going live by signing in to YouTube, signed in (whether or not this build can sign in).</param>
    private static SettingsWindow SampleSettings(IServiceProvider services, bool conflict, bool youTube = false)
    {
        if (youTube)
        {
            services.GetRequiredService<Recording.YouTubeAccount>().ShowSignedInForSnapshot("Grably Studio");
        }

        var window = services.GetRequiredService<SettingsWindow>();
        if (youTube)
        {
            ((SettingsViewModel)window.DataContext).StreamingMethod = Core.Settings.StreamingMethod.YouTubeAccount;
        }

        if (conflict)
        {
            var viewModel = (SettingsViewModel)window.DataContext;
            viewModel.Hotkeys.First(h => h.Action == HotkeyAction.CaptureRegion).IsTaken = true;
            viewModel.ShowPrintScreenHint = true;
            viewModel.ErrorMessage = "Some keys are already used by another app or by Windows. Pick other keys for them.";
        }

        return window;
    }

    private static PixelBuffer SyntheticDesktop(PixelRect desktop, PixelRect window)
    {
        var image = new PixelBuffer(desktop.Width, desktop.Height);
        for (var y = 0; y < desktop.Height; y++)
        {
            for (var x = 0; x < desktop.Width; x++)
            {
                // Wallpaper gradient, a dark taskbar, then a window with a title bar and some "text" lines.
                var rgb = (0x20 + (x * 0x40 / desktop.Width)) << 16 | (0x50 + (y * 0x50 / desktop.Height)) << 8 | 0x90;
                if (y >= 752)
                {
                    rgb = 0x202020;
                }
                else if (window.Contains(new PixelPoint(x, y)))
                {
                    var wy = y - window.Y;
                    var wx = x - window.X;
                    rgb = wy < 32 ? 0x2B2B2B
                        : wy % 24 is >= 8 and < 14 && wx is > 24 && wx < 24 + ((wy * 37) % 400) + 120 ? 0x555555
                        : 0xF7F7F7;
                }

                image.SetRgb(x, y, rgb);
            }
        }

        // Bright marks so the loupe has something to show.
        for (var i = 0; i < 9; i++)
        {
            image.SetRgb(700 + i, 420, 0xE5383B);
            image.SetRgb(700, 420 + i, 0x243E8A);
        }

        return image;
    }
}
#endif
