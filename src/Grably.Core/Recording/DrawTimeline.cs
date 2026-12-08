using Grably.Core.Annotations;
using Grably.Core.Geometry;

namespace Grably.Core.Recording;

/// <summary>What a stroke drawn during a recording is.</summary>
public enum DrawTool
{
    Pen,

    /// <summary>A wide, see-through pen.</summary>
    Highlighter,

    /// <summary>A straight arrow from where the drag started to where it is.</summary>
    Arrow,

    /// <summary>A rectangle outline with the drag as its diagonal.</summary>
    Rectangle,
}

/// <summary>A stroke as it should be drawn into one frame.</summary>
/// <param name="Id">The same for every frame of one stroke; with the point count it tells whether the shape changed.</param>
/// <param name="Points">Screen pixels: every point for a pen or highlighter, the start and end for an arrow or rectangle.</param>
/// <param name="Opacity">0 to 1: below 1 while the stroke fades out.</param>
public sealed record VisibleStroke(long Id, DrawTool Tool, Rgba Colour, double Thickness, IReadOnlyList<PixelPoint> Points, double Opacity);

/// <summary>
/// The strokes drawn during a recording, with when each appeared and went, so every frame shows what was on the
/// screen at its own time. Written on the UI thread while the user draws, read by the recorder for each frame;
/// all members are thread-safe. Times are the recording's clock (pauses excluded); points are screen pixels.
/// </summary>
public sealed class DrawTimeline
{
    /// <summary>How long a fading stroke takes to disappear once its time is up.</summary>
    public static readonly TimeSpan FadeDuration = TimeSpan.FromMilliseconds(500);

    /// <summary>The most points kept in one stroke; a longer one keeps its shape from fewer points.</summary>
    public const int MaxPointsPerStroke = 4000;

    /// <summary>The most strokes kept: the oldest go first.</summary>
    public const int MaxStrokes = 500;

    /// <summary>How much of what is beneath shows through the highlighter's colour, on the screen and in the video.</summary>
    public const double HighlighterOpacity = 0.45;

    private readonly Lock _lock = new();
    private readonly List<Stroke> _strokes = [];
    private long _nextId = 1;
    private TimeSpan? _fadeAfter;

    /// <param name="fadeAfter">Strokes disappear this long after they are finished; null keeps them until cleared.</param>
    public DrawTimeline(TimeSpan? fadeAfter = null) => _fadeAfter = fadeAfter;

    /// <summary>Strokes finished from now on disappear this long after; null keeps them until Undo or Clear.</summary>
    public TimeSpan? FadeAfter
    {
        get
        {
            lock (_lock)
            {
                return _fadeAfter;
            }
        }
    }

    /// <summary>
    /// Turns fading on or off at <paramref name="at"/>. On: every finished stroke still showing starts to fade
    /// <paramref name="fadeAfter"/> from now. Off: strokes that have not started
    /// fading stay; ones already fading or gone stay gone, so no frame brings back what an earlier one let go.
    /// </summary>
    public void SetFade(TimeSpan? fadeAfter, TimeSpan at)
    {
        lock (_lock)
        {
            _fadeAfter = fadeAfter;
            foreach (var stroke in _strokes)
            {
                if (stroke.Removed is not null || stroke.Ended is null)
                {
                    continue;
                }

                if (fadeAfter is { } fade)
                {
                    stroke.FadeStart ??= at + fade;
                }
                else if (stroke.FadeStart > at)
                {
                    stroke.FadeStart = null;
                }
            }

            _version++;
        }
    }

    /// <summary>
    /// True when a stroke still changes after <paramref name="time"/> by itself (it fades): a reader that has drawn
    /// that time must draw again later even if <see cref="Version"/> stays the same.
    /// </summary>
    public bool ChangesAfter(TimeSpan time)
    {
        lock (_lock)
        {
            return _strokes.Any(s => s.Removed is null && s.FadeStart is { } fade && fade + FadeDuration > time);
        }
    }

    /// <summary>Goes up whenever a stroke changes, so a reader can tell nothing changed since it last looked.</summary>
    public long Version
    {
        get
        {
            lock (_lock)
            {
                return _version;
            }
        }
    }

    private long _version;

    /// <summary>Starts a stroke at <paramref name="start"/>; returns its id for <see cref="Extend"/> and <see cref="End"/>.</summary>
    public long Begin(DrawTool tool, Rgba colour, double thickness, PixelPoint start, TimeSpan at)
    {
        lock (_lock)
        {
            if (_strokes.Count >= MaxStrokes)
            {
                _strokes.RemoveAt(0);
            }

            var stroke = new Stroke(_nextId++, tool, colour, Math.Clamp(thickness, 1, 200), at) { Points = { start } };
            _strokes.Add(stroke);
            _version++;
            return stroke.Id;
        }
    }

    /// <summary>
    /// The drag went on to <paramref name="point"/>: a pen or highlighter adds it, an arrow or rectangle moves its end.
    /// </summary>
    public void Extend(long id, PixelPoint point)
    {
        lock (_lock)
        {
            if (Find(id) is not { Ended: null } stroke)
            {
                return;
            }

            var points = stroke.Points;
            if (stroke.Tool is DrawTool.Arrow or DrawTool.Rectangle)
            {
                if (points.Count == 1)
                {
                    points.Add(point);
                }
                else
                {
                    points[1] = point;
                }
            }
            else if (points[^1] != point)
            {
                if (points.Count >= MaxPointsPerStroke)
                {
                    Thin(points);
                }

                points.Add(point);
            }

            _version++;
        }
    }

    /// <summary>The stroke is finished (the button went up); a fade starts counting from here.</summary>
    public void End(long id, TimeSpan at)
    {
        lock (_lock)
        {
            if (Find(id) is { Ended: null } stroke)
            {
                stroke.Ended = at;
                stroke.FadeStart = _fadeAfter is { } fade ? at + fade : null;
                _version++;
            }
        }
    }

    /// <summary>Takes away the newest stroke still showing at <paramref name="at"/>. False when there is none.</summary>
    public bool UndoLast(TimeSpan at)
    {
        lock (_lock)
        {
            for (var i = _strokes.Count - 1; i >= 0; i--)
            {
                var stroke = _strokes[i];
                if (stroke.Removed is null && Opacity(stroke, at) > 0)
                {
                    stroke.Ended ??= at;
                    stroke.Removed = at;
                    _version++;
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>Takes away every stroke from <paramref name="at"/> on (earlier frames keep them).</summary>
    public void Clear(TimeSpan at)
    {
        lock (_lock)
        {
            foreach (var stroke in _strokes.Where(s => s.Removed is null))
            {
                stroke.Ended ??= at;
                stroke.Removed = at;
            }

            _version++;
        }
    }

    /// <summary>True when something is still showing (or being drawn) at <paramref name="at"/>.</summary>
    public bool AnyVisible(TimeSpan at)
    {
        lock (_lock)
        {
            return _strokes.Any(s => Opacity(s, at) > 0);
        }
    }

    /// <summary>Every stroke showing at <paramref name="time"/>, oldest first, as it looks then.</summary>
    public IReadOnlyList<VisibleStroke> At(TimeSpan time)
    {
        lock (_lock)
        {
            List<VisibleStroke>? visible = null;
            foreach (var stroke in _strokes)
            {
                var opacity = Opacity(stroke, time);
                if (opacity > 0 && stroke.Points.Count > 0)
                {
                    (visible ??= []).Add(new VisibleStroke(stroke.Id, stroke.Tool, stroke.Colour, stroke.Thickness, [.. stroke.Points], opacity));
                }
            }

            return visible ?? (IReadOnlyList<VisibleStroke>)[];
        }
    }

    private static double Opacity(Stroke stroke, TimeSpan time)
    {
        if (time < stroke.Started || (stroke.Removed is { } removed && time >= removed))
        {
            return 0;
        }

        if (stroke.FadeStart is not { } fadeStart)
        {
            return 1;
        }

        return time < fadeStart ? 1
            : time >= fadeStart + FadeDuration ? 0
            : 1 - ((time - fadeStart) / FadeDuration);
    }

    private Stroke? Find(long id)
    {
        for (var i = _strokes.Count - 1; i >= 0; i--)
        {
            if (_strokes[i].Id == id)
            {
                return _strokes[i];
            }
        }

        return null;
    }

    /// <summary>Keeps every other point (and the last), so a very long stroke keeps its shape in half the points.</summary>
    private static void Thin(List<PixelPoint> points)
    {
        var last = points[^1];
        var kept = 0;
        for (var i = 0; i < points.Count; i += 2)
        {
            points[kept++] = points[i];
        }

        points.RemoveRange(kept, points.Count - kept);
        if (points[^1] != last)
        {
            points.Add(last);
        }
    }

    private sealed class Stroke(long id, DrawTool tool, Rgba colour, double thickness, TimeSpan started)
    {
        public long Id { get; } = id;

        public DrawTool Tool { get; } = tool;

        public Rgba Colour { get; } = colour;

        public double Thickness { get; } = thickness;

        public TimeSpan Started { get; } = started;

        public TimeSpan? Ended { get; set; }

        public TimeSpan? Removed { get; set; }

        /// <summary>When it starts to fade, fixed when it ends (or when fading is turned on); null while it stays.</summary>
        public TimeSpan? FadeStart { get; set; }

        public List<PixelPoint> Points { get; } = [];
    }
}
