using System.Diagnostics;
using Grably.Core;
using Grably.Core.Annotations;
using Grably.Core.Capture;
using Grably.Core.Geometry;
using Grably.Core.Hotkeys;
using Grably.Core.Imaging;
using Grably.Core.Library;
using Grably.Platform.Capture;
using Grably.Platform.Display;
using Grably.Platform.Hotkeys;
using Grably.Platform.Input;

namespace Grably.DevCli;

/// <summary>
/// grably-dev: drives Grably features from the terminal so they can be verified without looking at the screen.
/// Every command prints a result line starting with PASS or FAIL where that applies, and exits non-zero on failure.
/// </summary>
internal static class Program
{
    private static readonly (string Name, string Help)[] Commands =
    [
        ("version", "Print the Grably version."),
        ("paths", "Print where settings, data and logs live (honours GRABLY_HOME)."),
        ("hotkey-selftest [gesture]", "Register a global hotkey, press it with SendInput, check it arrives. Default Ctrl+Alt+Shift+F24."),
        ("send-keys <gesture> [--require-foreground <title|*part>]", "Press a key combination; with the guard, only if that window is in front."),
        ("monitors", "List monitors with physical bounds, work area and DPI."),
        ("windows", "List capturable top-level windows in z-order with their visible bounds and app (process and name, as the library records it)."),
        ("app-icons", "Name the app of every visible window as a capture does and save its icon: PASS per app whose icon is a readable PNG (honours GRABLY_HOME)."),
        ("screenshot <target> [--cursor] [--out f.png]", "Grab --all, --monitor N, --region x,y,w,h, --foreground or --window <title>."),
        ("mouse click x,y | drag x1,y1 x2,y2 | rightclick x,y  --require-window <title>",
            "Synthesise mouse input in physical pixels; refuses unless a window with that exact title is visible."),
        ("wait-window <title> [seconds] [--contains]", "Wait until a window with that title (or containing it) is visible (default 5 s)."),
        ("render <doc.json image.png | project.grably> --out f.png", "Flatten annotations over their image with the app's renderer."),
        ("project <project.grably>", "List a project's image path, size, crop and annotations."),
        ("library [--search text] [--kind screenshot|recording|gif|audio] [--app name|none] [--sort date|name|size|type|app|length] [--asc] [--expect-file f.png [--editable] [--expect-app name]]",
            "List the library (newest first unless sorted); with --expect-file, PASS if that file is in it (with its project, from that app)."),
        ("library apps [--kind k]", "List the apps items came from, with how many items each has (as the Library's sidebar does)."),
        ("ocr <image> | --selftest [--out f.png]", "Read the text in an image with Windows OCR; --selftest renders known text (saved with --out) and checks it, and that Smart redact finds and covers an email, card, phone and IP address."),
        ("qr <image> | --selftest [--out f.png]", "Read the QR codes in an image as Capture text does; --selftest draws codes in seven looks (scaled, turned, dark, small, two) and checks each."),
        ("stitch --synthetic [--out f.png] | <a.png b.png ...> --out f.png",
            "Stitch scrolling-capture frames; --synthetic checks a generated page is reproduced exactly."),
        ("devices [--hold-camera [--camera <name>]]",
            "List microphones, outputs and cameras; open each and check sound and pictures arrive (--hold-camera: while another process holds it)."),
        ("encoders [--size WxH]", "Probe every candidate video encoder with a real encode at that size (default 1920x1080)."),
        ("record (--monitor N | --window <title> | --region x,y,w,h | --pattern) [--seconds S] [--fps F] [--bgra] [--system-audio] [--mic] [--out f.mp4]",
            "Record, save an MP4 and check it: codec, frame rate, duration, no capture border, test-pattern colours."),
        ("bench [--monitor N | --pattern] [--seconds S] [--fps F] [--bgra]", "Record without keeping it and report dropped and late frames."),
        ("synctest [--seconds S] [--pause]", "Test pattern with flashes and beeps at the same times: PASS if audio is within 80 ms of video."),
        ("stream-test [--seconds S] [--drop] [--no-local] [--keep] | --url <rtmp> --key <key> [--seconds S]",
            "Stream the test pattern to a local RTMP server: PASS if H.264/AAC, 2 s keyframes, bitrate, sync, local copy and no key in the log."),
        ("youtube-test [--seconds S] [--keep] | --real [--seconds S]",
            "Go live with a YouTube account against a fake Google: PASS if sign-in, broadcast, live, end, refresh, sign-out and no secret logged."),
        ("upload-test",
            "Upload with the custom uploader to a server on 127.0.0.1: PASS if form and raw bodies, headers, link rules and failure messages work and no token or link is logged."),
        ("fake-youtube --rtmp-port R [--port P] [--key K] [--live-after N] [--log f] [--seconds S]",
            "Serve a fake Google sign-in and YouTube API on 127.0.0.1 (for GRABLY_GOOGLE_ENDPOINTS in Debug builds)."),
        ("exclusion-test", "Show two magenta squares excluded from capture; PASS if no screenshot or recording contains them."),
        ("effects-test [--keep]", "Test pattern with a scripted pointer, click, shortcut and a generated camera: PASS if each is in the video."),
        ("recovery-test", "Kill a test-pattern recording mid-way, then save it as Grably does at startup: PASS if it plays."),
        ("transcribe (video [--language xx] | --selftest [--better] [--keep]) [--model path]",
            "Make a video's captions (.srt beside it); --selftest speaks a known sentence into a test video: PASS if most words come back, the SRT is right and no word is logged."),
        ("step-test", "Click three times in a test window of its own while steps are taken: PASS if each click is a step at its point, Undo works and the guide has a marker on each."),
        ("window-test [--keep]", "Record a test window while it grows, is minimised, restored and closed: PASS if all are handled."),
        ("export (video | --sample) --keep a-b,c-d [--format mp4|gif|m4a] [--height H] [--out f]",
            "Export kept ranges (seconds); PASS if the length is the kept total within one frame (a GIF must also decode; an M4A must be AAC only, branded M4A, and with --sample never silent)."),
    ];

    private static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            return Usage();
        }

        // Capture commands work in physical pixels; must happen before any window or metrics call.
        DpiAwareness.EnsurePerMonitorV2();
        try
        {
            return args[0].ToLowerInvariant() switch
            {
                "monitors" => ListMonitors(),
                "windows" => ListWindows(),
                "app-icons" => RunSta(AppIcons),
                "screenshot" => Screenshot(args[1..]),
                "mouse" => Mouse(args[1..]),
                "wait-window" when args.Length > 1 => WaitWindow(
                    args[1],
                    args.Length > 2 && double.TryParse(args[2], System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 5,
                    args.Contains("--contains")),
                "render" => RunSta(() => Render(args[1..])),
                "ocr" => RunSta(() => TextAndStitchCommands.Ocr(args[1..])),
                "qr" => RunSta(() => QrCommands.Qr(args[1..])),
                "stitch" => RunSta(() => TextAndStitchCommands.Stitch(args[1..])),
                "devices" => DeviceCommands.Devices(args[1..]),
                "encoders" => RecordingCommands.Encoders(args[1..]),
                "record" => RecordingCommands.Record(args[1..]),
                "bench" => RecordingCommands.Bench(args[1..]),
                "synctest" => RecordingCommands.SyncTest(args[1..]),
                "stream-test" => StreamCommands.StreamTest(args[1..]),
                "youtube-test" => YouTubeCommands.YouTubeTest(args[1..]),
                "fake-youtube" => FakeGoogle.Serve(args[1..]),
            "upload-test" => ShareCommands.UploadTest(args[1..]),
                "exclusion-test" => RecordingCommands.ExclusionTest(args[1..]),
                "effects-test" => RecordingCommands.EffectsTest(args[1..]),
                "export" => ExportCommands.Export(args[1..]),
                "window-test" => WindowTestCommands.WindowTest(args[1..]),
                "step-test" => RunSta(() => StepTestCommands.StepTest(args[1..])),
                "transcribe" => TranscribeCommands.Transcribe(args[1..]),
                "recovery-test" => RecoveryCommands.RecoveryTest(args[1..]),
                "project" when args.Length > 1 => DescribeProject(args[1]),
                "library" when args.Length > 1 && args[1] == "apps" => ListApps(ParseKind(OptionValue(args, "--kind"))),
                "library" => ListLibrary(args),
                "version" => PrintVersion(),
                "paths" => PrintPaths(),
                "hotkey-selftest" => HotkeySelfTest(args.Length > 1 ? args[1] : "Ctrl+Alt+Shift+F24"),
                "send-keys" when args.Length > 1 => SendKeys(args[1], OptionValue(args, "--require-foreground")),
                _ => Usage($"Unknown command '{args[0]}'."),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAIL {args[0]}: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    private static int Usage(string? error = null)
    {
        if (error is not null)
        {
            Console.Error.WriteLine(error);
        }

        Console.WriteLine("Usage: grably-dev <command> [options]");
        Console.WriteLine();
        foreach (var (name, help) in Commands)
        {
            Console.WriteLine($"  {name,-28} {help}");
        }

        return error is null ? 0 : 2;
    }

    /// <summary>The value after <paramref name="name"/> in the arguments, or null.</summary>
    private static string? OptionValue(string[] args, string name) =>
        Array.IndexOf(args, name) is var at and >= 0 && at + 1 < args.Length ? args[at + 1] : null;

    private static int PrintVersion()
    {
        Console.WriteLine($"{AppInfo.Name} {AppInfo.Version}");
        return 0;
    }

    private static int PrintPaths()
    {
        var paths = AppPaths.FromEnvironment();
        Console.WriteLine($"settings     {paths.SettingsFile}");
        Console.WriteLine($"local data   {paths.LocalRoot}");
        Console.WriteLine($"logs         {paths.LogsFolder}");
        Console.WriteLine($"library db   {paths.LibraryDatabase}");
        Console.WriteLine($"screenshots  {paths.DefaultScreenshotsFolder}");
        Console.WriteLine($"videos       {paths.DefaultVideosFolder}");
        return 0;
    }

    private static LibraryItemKind? ParseKind(string? kind) =>
        kind is null ? null
        : Enum.TryParse<LibraryItemKind>(kind, ignoreCase: true, out var parsed) ? parsed
        : throw new ArgumentException($"Unknown kind '{kind}'. Known: {string.Join(", ", Enum.GetNames<LibraryItemKind>()).ToLowerInvariant()}.");

    private static int ListLibrary(string[] args)
    {
        var expectFile = OptionValue(args, "--expect-file");
        var expectApp = OptionValue(args, "--expect-app");
        var paths = AppPaths.FromEnvironment();
        if (!File.Exists(paths.LibraryDatabase))
        {
            Console.WriteLine($"No library yet at {paths.LibraryDatabase}");
            return expectFile is null ? 0 : Expect(false, $"{expectFile} is in the library");
        }

        var sort = OptionValue(args, "--sort") is { } name
            ? Enum.TryParse<LibrarySort>(name, ignoreCase: true, out var parsed) ? parsed : throw new ArgumentException($"Unknown sort '{name}'.")
            : LibrarySort.Date;
        var app = OptionValue(args, "--app");
        var repository = new LibraryRepository(paths.LibraryDatabase);
        var items = repository.Query(new LibraryQuery(OptionValue(args, "--search"), ParseKind(OptionValue(args, "--kind")))
        {
            SourceApp = app is null or "none" ? null : app,
            NoSourceApp = app == "none",
            Sort = sort,
            Descending = !args.Contains("--asc"),
        });
        foreach (var item in items)
        {
            Console.WriteLine(
                $"{item.Id,5} {item.Kind,-10} {item.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} {item.Width}x{item.Height} {item.Bytes,10} \"{item.Title}\" "
                + $"app={item.SourceApp ?? "-"}{(item.SourceAppName is null ? "" : $" \"{item.SourceAppName}\"")} file={item.FilePath ?? "-"} project={item.ProjectPath ?? "-"}");
        }

        Console.WriteLine($"{items.Count} of {repository.Count()} item(s)");
        if (expectFile is null)
        {
            return 0;
        }

        var found = repository.FindByFile(Path.GetFullPath(expectFile));
        if (found is not null && expectApp is not null)
        {
            Console.WriteLine($"     {Path.GetFileName(expectFile)} came from app={found.SourceApp ?? "-"} \"{found.SourceAppName ?? "-"}\"");
        }

        var ok = found is not null
            && (!args.Contains("--editable") || (found.ProjectPath is { } project && File.Exists(project)))
            && (expectApp is null || string.Equals(found.SourceApp, expectApp, StringComparison.OrdinalIgnoreCase));
        var what = $"{expectFile} is in the library"
            + (args.Contains("--editable") ? " with its project" : string.Empty)
            + (expectApp is null ? string.Empty : $" from {expectApp}");
        return Expect(ok, what);
    }

    private static int ListApps(LibraryItemKind? kind)
    {
        var paths = AppPaths.FromEnvironment();
        if (!File.Exists(paths.LibraryDatabase))
        {
            Console.WriteLine($"No library yet at {paths.LibraryDatabase}");
            return 0;
        }

        var repository = new LibraryRepository(paths.LibraryDatabase);
        foreach (var (app, count, name) in repository.AppCounts(kind))
        {
            Console.WriteLine($"{count,6}  {app ?? "(no app)"}{(name is null ? "" : $" \"{name}\"")}");
        }

        return 0;
    }

    private static int Expect(bool ok, string what)
    {
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
        return ok ? 0 : 1;
    }

    private static int ListMonitors()
    {
        Console.WriteLine($"virtual desktop {MonitorService.VirtualScreen}");
        foreach (var m in MonitorService.GetMonitors())
        {
            Console.WriteLine($"monitor {m.Index}  {m.Bounds}  work {m.WorkArea}  dpi {m.Dpi} ({m.Scale:P0})"
                + (m.IsPrimary ? "  primary" : string.Empty) + $"  {m.DeviceName}");
        }

        return 0;
    }

    private static int ListWindows()
    {
        foreach (var w in WindowEnumerator.GetVisibleWindows())
        {
            var title = w.Title.Length > 60 ? w.Title[..60] + "..." : w.Title;
            var app = AppIdentityResolver.Resolve(w);
            var name = app is null ? "-" : $"{app.ProcessName} \"{app.DisplayName}\"{(app.AppUserModelId is null ? "" : " (packaged)")}";
            Console.WriteLine($"0x{w.Handle:X8}  {w.Bounds,-24} {name,-44} {w.ClassName,-28} {title}");
        }

        return 0;
    }

    /// <summary>
    /// Names the app of every visible window as a capture would, saving each app's icon under the data folder, then
    /// checks every icon is a readable PNG of the expected size.
    /// </summary>
    private static int AppIcons()
    {
        var paths = AppPaths.FromEnvironment();
        var apps = new Grably.App.Library.AppSources(paths, Microsoft.Extensions.Logging.Abstractions.NullLogger<Grably.App.Library.AppSources>.Instance);
        var seen = new Dictionary<string, CaptureSource>(StringComparer.OrdinalIgnoreCase);
        foreach (var window in WindowEnumerator.GetVisibleWindows())
        {
            if (apps.Describe(window) is { ProcessName: { } process } source)
            {
                seen.TryAdd(process, source);
            }
        }

        // Packaged apps' logos are read in the background: give them a moment.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && seen.Keys.Any(app => !File.Exists(apps.IconPath(app))))
        {
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            Thread.Sleep(100);
        }

        var failures = 0;
        foreach (var (app, source) in seen.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase))
        {
            var icon = apps.Icon(app);
            var ok = icon is System.Windows.Media.Imaging.BitmapSource { PixelWidth: > 0 } bitmap && bitmap.PixelWidth <= 256;
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {app,-28} \"{source.AppName ?? app}\" {(icon is System.Windows.Media.Imaging.BitmapSource b ? $"{b.PixelWidth}x{b.PixelHeight}" : "no icon")}");
            failures += ok ? 0 : 1;
        }

        Console.WriteLine($"{seen.Count} app(s), {failures} without an icon; icons in {paths.AppIconsFolder}");
        return failures == 0 ? 0 : 1;
    }

    private static int Screenshot(string[] args)
    {
        PixelRect? area = null;
        string label = "?";
        var output = "screenshot.png";
        var cursor = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--all":
                    area = MonitorService.VirtualScreen;
                    label = "virtual desktop";
                    break;
                case "--monitor" when i + 1 < args.Length:
                    var index = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
                    var monitor = MonitorService.GetMonitors().FirstOrDefault(m => m.Index == index)
                        ?? throw new ArgumentException($"No monitor {index}; run 'grably-dev monitors'.");
                    area = monitor.Bounds;
                    label = $"monitor {index}";
                    break;
                case "--region" when i + 1 < args.Length:
                    area = PixelRect.TryParse(args[++i], out var region)
                        ? region
                        : throw new ArgumentException("--region expects x,y,width,height");
                    label = "region";
                    break;
                case "--foreground":
                    var foreground = WindowEnumerator.GetForegroundWindow()
                        ?? throw new InvalidOperationException("The foreground window cannot be captured.");
                    area = foreground.Bounds.Intersect(MonitorService.VirtualScreen);
                    label = $"window '{foreground.Title}'";
                    break;
                case "--window" when i + 1 < args.Length:
                    var text = args[++i];
                    var window = WindowEnumerator.GetVisibleWindows()
                        .FirstOrDefault(w => w.Title.Contains(text, StringComparison.OrdinalIgnoreCase))
                        ?? throw new ArgumentException($"No visible window title contains '{text}'.");
                    area = window.Bounds.Intersect(MonitorService.VirtualScreen);
                    label = $"window '{window.Title}'";
                    break;
                case "--cursor":
                    cursor = true;
                    break;
                case "--out" when i + 1 < args.Length:
                    output = args[++i];
                    break;
                default:
                    throw new ArgumentException($"Unknown screenshot option '{args[i]}'.");
            }
        }

        if (area is not { IsEmpty: false } target)
        {
            throw new ArgumentException("Pick a target: --all, --monitor N, --region x,y,w,h, --foreground or --window <title>.");
        }

        var timer = Stopwatch.StartNew();
        var image = ScreenGrabber.Grab(target, cursor);
        var grabMs = timer.ElapsedMilliseconds;
        var path = Path.GetFullPath(output);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        PngWriter.Save(image, path);
        Console.WriteLine($"PASS screenshot {label} {target} -> {path} ({image.Width}x{image.Height}, grab {grabMs} ms)");
        return 0;
    }

    private static int Mouse(string[] args)
    {
        var required = Array.IndexOf(args, "--require-window") is var at and >= 0 && at + 1 < args.Length ? args[at + 1] : null;
        if (required is null)
        {
            throw new ArgumentException("mouse needs --require-window <title> so it never clicks into an unexpected app.");
        }

        if (!IsWindowVisible(required))
        {
            Console.WriteLine($"FAIL mouse: no visible window titled '{required}'; nothing was clicked");
            return 1;
        }

        static PixelPoint Point(string text)
        {
            var parts = text.Split(',');
            return new PixelPoint(int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture),
                int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture));
        }

        switch (args[0])
        {
            case "click":
                InputSimulator.Click(Point(args[1]));
                break;
            case "rightclick":
                InputSimulator.MoveTo(Point(args[1]));
                Thread.Sleep(30);
                InputSimulator.RightButton(down: true);
                InputSimulator.RightButton(down: false);
                break;
            case "drag":
                InputSimulator.Drag(Point(args[1]), Point(args[2]));
                break;
            default:
                throw new ArgumentException($"Unknown mouse action '{args[0]}'.");
        }

        Console.WriteLine($"PASS mouse {string.Join(' ', args.TakeWhile(a => a != "--require-window"))}");
        return 0;
    }

    private static int WaitWindow(string title, double seconds, bool contains)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed.TotalSeconds < seconds)
        {
            if (FindWindow(title, contains) is { } window)
            {
                Console.WriteLine($"PASS window '{window.Title}' visible after {deadline.ElapsedMilliseconds} ms at {window.Bounds}");
                return 0;
            }

            Thread.Sleep(100);
        }

        Console.WriteLine($"FAIL window '{title}' not visible within {seconds} s");
        return 1;
    }

    private static bool IsWindowVisible(string title) => FindWindow(title, contains: title.StartsWith('*')) is not null;

    /// <summary>Exact title, or (with contains, or a leading * in --require-window) a title containing the text.</summary>
    private static Core.Capture.WindowInfo? FindWindow(string title, bool contains)
    {
        var text = title.TrimStart('*');
        return WindowEnumerator.GetVisibleWindows().FirstOrDefault(w =>
            contains ? w.Title.Contains(text, StringComparison.OrdinalIgnoreCase) : w.Title == text);
    }

    private static int Render(string[] args)
    {
        var output = Array.IndexOf(args, "--out") is var o and >= 0 && o + 1 < args.Length ? args[o + 1] : "render.png";
        var inputs = args.Where((a, i) => a != "--out" && (i == 0 || args[i - 1] != "--out")).ToArray();
        AnnotationDocument document;
        PixelBuffer image;
        if (inputs.Length == 1 && inputs[0].EndsWith(ProjectFile.Extension, StringComparison.OrdinalIgnoreCase))
        {
            var (png, doc, _) = ProjectFile.Load(inputs[0]);
            document = doc;
            image = DecodeImage(png);
        }
        else if (inputs.Length == 2)
        {
            document = AnnotationJson.Deserialize(File.ReadAllText(inputs[0]));
            image = DecodeImage(File.ReadAllBytes(inputs[1]));
        }
        else
        {
            throw new ArgumentException("render expects <document.json> <image.png> or <project.grably>, then --out <file.png>.");
        }

        var flattened = Grably.App.Editor.AnnotationRenderer.Flatten(document, image);
        var path = Path.GetFullPath(output);
        Grably.App.Capture.ImageOutput.Save(flattened, path, Core.Settings.ImageFormat.Png, 100);
        Console.WriteLine($"PASS render {document.Items.Count} annotation(s) -> {path} ({flattened.PixelWidth}x{flattened.PixelHeight})");
        return 0;
    }

    private static int DescribeProject(string path)
    {
        var (png, document, info) = ProjectFile.Load(path);
        Console.WriteLine($"image path  {info?.ImagePath ?? "(none)"}");
        Console.WriteLine($"original    {document.Width}x{document.Height}, {png.Length} bytes of PNG");
        Console.WriteLine($"crop        {(document.Crop is { } c ? c.ToString() : "(none)")}");
        foreach (var item in document.Items)
        {
            Console.WriteLine($"item        {item.GetType().Name,-14} {item.Bounds}  stroke {item.Style.Stroke}");
        }

        return 0;
    }

    private static PixelBuffer DecodeImage(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var frame = System.Windows.Media.Imaging.BitmapDecoder.Create(
            stream,
            System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
            System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0];
        return Grably.App.Imaging.BitmapConversion.ToPixelBuffer(frame);
    }

    private static int RunSta(Func<int> action)
    {
        var result = 1;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }

        return result;
    }

    private static int SendKeys(string gestureText, string? requiredForeground)
    {
        var gesture = HotkeyGesture.Parse(gestureText);

        // Keys like Esc, Alt+F4 or Ctrl+S go to whatever window is in front: refuse unless it is the expected one.
        if (requiredForeground is not null)
        {
            var text = requiredForeground.TrimStart('*');
            var title = WindowEnumerator.GetForegroundWindow()?.Title ?? string.Empty;
            var matches = requiredForeground.StartsWith('*')
                ? title.Contains(text, StringComparison.OrdinalIgnoreCase)
                : title == text;
            if (!matches)
            {
                Console.WriteLine($"FAIL send-keys {gesture}: the window in front is '{title}', not '{requiredForeground}'; nothing was sent");
                return 1;
            }
        }

        var sent = InputSimulator.SendGesture(gesture);
        var expected = 2 + (2 * System.Numerics.BitOperations.PopCount((uint)gesture.Modifiers));
        Console.WriteLine(sent == expected
            ? $"PASS sent {gesture} ({sent} input events)"
            : $"FAIL sent {gesture}: Windows accepted {sent} of {expected} input events");
        return sent == expected ? 0 : 1;
    }

    private static int HotkeySelfTest(string gestureText)
    {
        var gesture = HotkeyGesture.Parse(gestureText);
        using var hotkeys = new GlobalHotkeyService();
        var received = new TaskCompletionSource<HotkeyAction>(TaskCreationOptions.RunContinuationsAsynchronously);
        hotkeys.HotkeyPressed += (_, e) => received.TrySetResult(e.Action);

        var registration = hotkeys.Register(HotkeyAction.CaptureRegion, gesture);
        if (!registration.Succeeded)
        {
            Console.WriteLine($"FAIL hotkey {gesture}: RegisterHotKey failed with Win32 error {registration.ErrorCode}"
                + (registration.IsTakenByAnotherApp ? " (already registered by another app)" : string.Empty));
            return 1;
        }

        var timer = Stopwatch.StartNew();
        var sent = InputSimulator.SendGesture(gesture);
        var arrived = received.Task.Wait(TimeSpan.FromSeconds(3));
        if (!arrived)
        {
            Console.WriteLine($"FAIL hotkey {gesture}: sent {sent} input events but no WM_HOTKEY arrived within 3 s "
                + "(SendInput is blocked when the desktop is locked or a higher-integrity window has focus)");
            return 1;
        }

        Console.WriteLine($"PASS hotkey {gesture} received in {timer.ElapsedMilliseconds} ms");
        return 0;
    }
}
