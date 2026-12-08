using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Grably.App.Capture;
using Grably.Core.Annotations;
using Grably.Core.Capture;
using Grably.Core.Geometry;
using Grably.Core.Imaging;
using Grably.Platform.Capture;
using Grably.Platform.Input;

namespace Grably.DevCli;

/// <summary>grably-dev step-test.</summary>
internal static class StepTestCommands
{
    private const string Title = "Grably step test";
    private static readonly int[] Colours = [0x2E8B57, 0x4169E1]; // the window turns from one to the other on each click

    /// <summary>
    /// step-test: shows a topmost test window of its own and clicks inside it with the real mouse while a
    /// <see cref="StepRecorder"/> watches. Checks every click becomes a step with its point, Undo, ignored clicks
    /// (outside the area, on the panel), and that the guide is the planned size with a marker on each click. Nothing
    /// outside the test window is clicked.
    /// </summary>
    public static int StepTest(string[] args)
    {
        _ = args;
        using var window = TestWindow.Open();
        var info = WindowEnumerator.GetVisibleWindows().FirstOrDefault(w => w.Handle == window.Handle)
            ?? throw new InvalidOperationException("The test window did not show up.");
        var area = new PixelRect(info.Bounds.X + 30, info.Bounds.Y + 60, info.Bounds.Width - 60, info.Bounds.Height - 90);
        Console.WriteLine($"Test window at {info.Bounds}, steps over {area}");

        // Grably's own panel, with no room around the area so it sits inside the area's bottom edge.
        var panel = window.Invoke(() =>
        {
            var p = new StepCaptureWindow(area, area);
            p.Update(0, full: false, StepGuide.MaxSteps);
            p.Show();
            return p;
        });
        var failures = 0;
        failures += Check(WaitFor(() => panel.Bounds is not null), $"the panel was placed at {panel.Bounds}");
        var panelBounds = panel.Bounds ?? default;
        failures += Check(area.Contains(panelBounds), "the panel sits inside the area");

        // No real double-click setting: the test clicks quickly in different places on purpose.
        using var recorder = new StepRecorder(area, panel.Contains, doubleClick: (TimeSpan.Zero, new PixelSize(0, 0)));
        var changes = 0;
        recorder.StepsChanged += _ => Interlocked.Increment(ref changes);
        recorder.Start();

        PixelPoint[] clicks = [new(area.X + 100, area.Y + 80), new(area.X + 300, area.Y + 150), new(area.X + area.Width - 20, area.Y + 40)];
        foreach (var click in clicks)
        {
            InputSimulator.Click(click);
            Thread.Sleep(250);
        }

        InputSimulator.Click(new PixelPoint(panelBounds.X + 20, panelBounds.Y + (panelBounds.Height / 2))); // on the panel's text: not a step
        recorder.Click(new PixelPoint(area.X - 5, area.Y + 10));           // outside the area: not a step
        failures += Check(WaitFor(() => recorder.Count == 3), $"three clicks made three steps ({recorder.Count}); the panel and outside were left out");

        recorder.UndoLast();
        failures += Check(recorder.Count == 2, "Undo removed the last step");
        InputSimulator.Click(clicks[2]);
        failures += Check(WaitFor(() => recorder.Count == 3), "a click after Undo made the third step again");
        failures += Check(Volatile.Read(ref changes) >= 5, $"the count was reported at each change ({changes})");
        recorder.Stop();
        InputSimulator.Click(clicks[0]);
        Thread.Sleep(300);
        failures += Check(recorder.Count == 3, "no step after Stop");
        window.Invoke(() =>
        {
            panel.CloseForGood();
            return 0;
        });

        var steps = recorder.Steps;
        var expected = clicks.Select(c => new PixelPoint(c.X - area.X, c.Y - area.Y)).ToList();
        failures += Check(steps.Select(s => s.Click).SequenceEqual(expected), $"each step kept its click point ({string.Join(" ", steps.Select(s => s.Click))})");
        failures += Check(steps.All(s => s.Image.Width == area.Width && s.Image.Height == area.Height), "each step is a picture of the whole area");
        failures += Check(
            steps.All(s => Colours.Any(c => Near(s.Image.GetRgb(area.Width / 2, area.Height / 2), c))),
            "each step shows the test window");

        var layout = StepGuide.Measure([.. steps.Select(s => s.Shot)]);
        var guide = ImageCombiner.Combine(layout.Plan, i => steps[i].Image, layout.Options);
        var document = StepGuide.Document(layout);
        failures += Check(
            (guide.Width, guide.Height) == (area.Width + (2 * StepGuide.Gap), (3 * area.Height) + (4 * StepGuide.Gap)),
            $"the guide is {guide.Width} x {guide.Height}: three steps top to bottom");
        var markersOk = document.Items.OfType<StepItem>().Select((m, i) =>
            m.Number == i + 1
            && Math.Abs(m.Center.X - (layout.Plan.Places[i].X + expected[i].X + 0.5)) < 0.01
            && Math.Abs(m.Center.Y - (layout.Plan.Places[i].Y + expected[i].Y + 0.5)) < 0.01).ToList();
        failures += Check(markersOk.Count == 3 && markersOk.All(ok => ok), "markers 1 to 3 sit on the clicks in the guide");
        failures += Check(
            Colours.Any(c => Near(guide.GetRgb((int)document.Items.OfType<StepItem>().Last().Center.X, (int)document.Items.OfType<StepItem>().Last().Center.Y), c)),
            "under the last marker is the test window as clicked");

        Console.WriteLine(failures == 0 ? "PASS step-test" : $"FAIL step-test ({failures} check(s) failed)");
        return failures == 0 ? 0 : 1;
    }

    private static bool WaitFor(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < until)
        {
            Thread.Sleep(50);
        }

        return condition();
    }

    private static bool Near(int a, int b) =>
        Math.Abs(((a >> 16) & 0xFF) - ((b >> 16) & 0xFF)) <= 24
        && Math.Abs(((a >> 8) & 0xFF) - ((b >> 8) & 0xFF)) <= 24
        && Math.Abs((a & 0xFF) - (b & 0xFF)) <= 24;

    private static int Check(bool ok, string what)
    {
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
        return ok ? 0 : 1;
    }

    /// <summary>A topmost window on a thread of its own that changes colour at each click, so clicks land on it.</summary>
    private sealed class TestWindow : IDisposable
    {
        private readonly Thread _thread;
        private readonly ManualResetEventSlim _shown = new();
        private Dispatcher? _dispatcher;

        private TestWindow()
        {
            _thread = new Thread(Run) { IsBackground = true };
            _thread.SetApartmentState(ApartmentState.STA);
        }

        public nint Handle { get; private set; }

        public static TestWindow Open()
        {
            var window = new TestWindow();
            window._thread.Start();
            if (!window._shown.Wait(TimeSpan.FromSeconds(10)))
            {
                throw new InvalidOperationException("The test window did not open.");
            }

            Thread.Sleep(500);
            return window;
        }

        public T Invoke<T>(Func<T> action) => _dispatcher!.Invoke(action);

        public void Dispose()
        {
            _dispatcher?.InvokeShutdown();
            _thread.Join(TimeSpan.FromSeconds(5));
            _shown.Dispose();
        }

        private static SolidColorBrush Brush(int rgb) => new(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

        private void Run()
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            var next = 0;
            var window = new Window
            {
                Title = Title,
                Width = 640,
                Height = 420,
                Left = 140,
                Top = 140,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Topmost = true,
                Background = Brush(Colours[0]),
                Content = new System.Windows.Controls.Grid(), // ContentRendered needs content
            };
            window.MouseLeftButtonDown += (_, _) => window.Background = Brush(Colours[++next % Colours.Length]);
            window.SourceInitialized += (_, _) => Handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            window.ContentRendered += (_, _) => _shown.Set();
            window.Show();
            Dispatcher.Run();
        }
    }
}
