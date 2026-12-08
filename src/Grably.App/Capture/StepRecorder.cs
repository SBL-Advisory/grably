using Grably.Core.Capture;
using Grably.Core.Geometry;
using Grably.Core.Imaging;
using Grably.Core.Recording;
using Grably.Platform.Capture;
using Grably.Platform.Input;

namespace Grably.App.Capture;

/// <summary>One step: the area as it was at the click, where in it the click was, and when.</summary>
public sealed record RecordedStep(PixelBuffer Image, PixelPoint Click, DateTime TakenAt)
{
    public StepShot Shot => new(new PixelSize(Image.Width, Image.Height), Click);
}

/// <summary>
/// Takes a picture of <c>area</c> at each left click inside it (step capture). Only mouse buttons are watched, never
/// keys. Clicks arrive on the input thread a moment after the fact, so a picture can show the click's first effect.
/// </summary>
public sealed class StepRecorder : IDisposable
{
    private readonly PixelRect _area;
    private readonly Func<PixelPoint, bool> _ignore;
    private readonly Func<PixelRect, PixelBuffer> _grab;
    private readonly List<RecordedStep> _steps = [];
    private readonly Lock _lock = new();
    private readonly int _capacity;
    private readonly (TimeSpan Time, PixelSize Size) _doubleClick;
    private (long Ticks, PixelPoint Point)? _lastClick;
    private InputMonitor? _monitor;
    private bool _stopped;

    /// <param name="ignore">Clicks to leave out (on Grably's own panel), asked on the input thread.</param>
    /// <param name="grab">Takes the picture; the screen unless a test passes its own.</param>
    /// <param name="doubleClick">The second click of a double-click is no new step; the user's settings unless given.</param>
    public StepRecorder(
        PixelRect area, Func<PixelPoint, bool>? ignore = null, Func<PixelRect, PixelBuffer>? grab = null, (TimeSpan Time, PixelSize Size)? doubleClick = null)
    {
        _doubleClick = doubleClick ?? InputMonitor.DoubleClick();
        _area = area;
        _ignore = ignore ?? (_ => false);
        _grab = grab ?? (a => ScreenGrabber.Grab(a));
        _capacity = Capacity(area);
    }

    /// <summary>The number of steps changed (a click, or Undo). Raised on the input thread or the caller's.</summary>
    public event Action<int>? StepsChanged;

    /// <summary>A step could not be taken (the desktop was locked). Raised on the input thread.</summary>
    public event Action<Exception>? StepFailed;

    public PixelRect Area => _area;

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _steps.Count;
            }
        }
    }

    /// <summary>
    /// No more steps fit (0 for an area too large for even one step): <see cref="StepGuide.MaxSteps"/>, or as many pictures of this area as one guide can hold.
    /// </summary>
    public bool IsFull => Count >= _capacity;

    /// <summary>The most steps this recorder takes.</summary>
    public int MaxCount => _capacity;

    /// <summary>How many steps of an area this size one guide can hold.</summary>
    public static int Capacity(PixelRect area) => StepGuide.Capacity(new PixelSize(area.Width, area.Height));

    public IReadOnlyList<RecordedStep> Steps
    {
        get
        {
            lock (_lock)
            {
                return [.. _steps];
            }
        }
    }

    /// <summary>Starts watching clicks.</summary>
    public void Start()
    {
        _monitor = new InputMonitor(mouse: true, keyboard: false);
        _monitor.ButtonDown += (point, button) =>
        {
            if (button == MouseButtonKind.Left)
            {
                Click(point);
            }
        };
    }

    /// <summary>A left click at <paramref name="point"/> (physical pixels): a step if it is inside the area.</summary>
    public void Click(PixelPoint point) => Click(point, Environment.TickCount64);

    /// <param name="milliseconds">When the click came, on <see cref="Environment.TickCount64"/>'s clock.</param>
    public void Click(PixelPoint point, long milliseconds)
    {
        // The second (or third) click of a double-click: same place, same moment, so the same step.
        var last = _lastClick;
        _lastClick = (milliseconds, point);
        if (last is { } previous
            && _doubleClick.Time > TimeSpan.Zero
            && milliseconds - previous.Ticks <= _doubleClick.Time.TotalMilliseconds
            && Math.Abs(point.X - previous.Point.X) * 2 <= _doubleClick.Size.Width
            && Math.Abs(point.Y - previous.Point.Y) * 2 <= _doubleClick.Size.Height)
        {
            return;
        }

        if (_stopped || !_area.Contains(point) || _ignore(point) || IsFull)
        {
            return;
        }

        PixelBuffer image;
        try
        {
            image = _grab(_area);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            StepFailed?.Invoke(ex);
            return;
        }

        int count;
        lock (_lock)
        {
            if (_stopped || _steps.Count >= _capacity)
            {
                return;
            }

            _steps.Add(new RecordedStep(image, new PixelPoint(point.X - _area.X, point.Y - _area.Y), DateTime.Now));
            count = _steps.Count;
        }

        StepsChanged?.Invoke(count);
    }

    /// <summary>Forgets the last step.</summary>
    public void UndoLast()
    {
        int count;
        lock (_lock)
        {
            if (_steps.Count == 0)
            {
                return;
            }

            _steps.RemoveAt(_steps.Count - 1);
            count = _steps.Count;
        }

        StepsChanged?.Invoke(count);
    }

    /// <summary>Stops watching; the steps taken stay.</summary>
    public void Stop()
    {
        lock (_lock)
        {
            _stopped = true;
        }

        _monitor?.Dispose();
        _monitor = null;
    }

    public void Dispose() => Stop();
}
