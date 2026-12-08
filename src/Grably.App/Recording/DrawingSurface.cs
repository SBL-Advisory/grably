using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Grably.Core.Annotations;
using Grably.Core.Geometry;
using Grably.Core.Recording;
using Grably.Platform.Display;

namespace Grably.App.Recording;

/// <summary>
/// A see-through window over the recorded area that the user draws on while recording. It is excluded from capture:
/// the strokes reach the video through <see cref="DrawTimeline"/>, which the recorder draws into every frame, and
/// this window shows the same timeline so what the user sees is what is recorded. Outside draw mode every click goes
/// through to the apps beneath; it never takes the focus, so keys keep going to the app being recorded.
/// </summary>
public sealed class DrawingSurface : Window
{
    /// <summary>The colours offered, in the order of the menu.</summary>
    public static readonly IReadOnlyList<(string Name, Rgba Colour)> Colours =
    [
        ("Red", new Rgba(0xE8, 0x11, 0x23)),
        ("Orange", new Rgba(0xF3, 0x81, 0x20)),
        ("Yellow", new Rgba(0xFF, 0xE6, 0x00)),
        ("Green", new Rgba(0x16, 0xC6, 0x0C)),
        ("Blue", new Rgba(0x00, 0x78, 0xD4)),
        ("White", new Rgba(0xFF, 0xFF, 0xFF)),
        ("Black", new Rgba(0x00, 0x00, 0x00)),
    ];

    /// <summary>How long a stroke stays when fading is on.</summary>
    public static readonly TimeSpan FadeAfter = TimeSpan.FromSeconds(3);

    // Remembered until Grably quits, so the next recording starts with the same pen.
    private static DrawTool s_tool = DrawTool.Pen;
    private static Rgba s_colour = Colours[0].Colour;
    private static bool s_fade;

    private readonly PixelRect _area;
    private readonly DrawTimeline _timeline;
    private readonly Func<TimeSpan> _now;
    private readonly StrokeView _view;
    private readonly DispatcherTimer _timer;
    private nint _handle;
    private long? _stroke;
    private TimeSpan _shownAt;
    private long _shownVersion = -1;
    private volatile bool _isDrawing;

    /// <param name="now">
    /// The recording's clock (pauses left out), which stands still while paused: what is drawn, undone or cleared
    /// during a pause shows from the first frame after it.
    /// </param>
    public DrawingSurface(PixelRect area, DrawTimeline timeline, Func<TimeSpan> now)
    {
        _area = area;
        _timeline = timeline;
        _now = now;
        _timeline.SetFade(s_fade ? FadeAfter : null, now());
        Title = "Grably drawing";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        MinWidth = 0;
        MinHeight = 0;
        _view = new StrokeView(area);
        Content = _view;
        SourceInitialized += (_, _) =>
        {
            _handle = new WindowInteropHelper(this).Handle;
            WindowActions.ExcludeFromCapture(_handle);
            WindowActions.SetNoActivate(_handle);
            WindowActions.SetClickThrough(_handle, !IsDrawing);
            ScreenPointer.PlaceTopmost(_handle, area);
        };

        // Moving onto a monitor with another scale (or the scale changing) resizes the window: put it back over the area.
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Place);
        Loaded += (_, _) => Place();
        _timer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher) { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) => RefreshNow();
        Loaded += (_, _) => _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    /// <summary>Draw mode turned on or off.</summary>
    public event EventHandler? DrawingChanged;

    /// <summary>True while the pointer draws instead of clicking the apps beneath (any thread).</summary>
    public bool IsDrawing
    {
        get => _isDrawing;
        private set => _isDrawing = value;
    }

    public DrawTool Tool
    {
        get => s_tool;
        set => s_tool = value;
    }

    public Rgba Colour
    {
        get => s_colour;
        set => s_colour = value;
    }

    /// <summary>Strokes disappear a few seconds after they are drawn.</summary>
    public bool Fade
    {
        get => s_fade;
        set
        {
            s_fade = value;
            _timeline.SetFade(value ? FadeAfter : null, _now());
        }
    }

    /// <summary>Stroke width in screen pixels for each tool.</summary>
    public static double Thickness(DrawTool tool) => tool switch
    {
        DrawTool.Highlighter => 22,
        DrawTool.Rectangle => 5,
        _ => 6,
    };

    public void SetDrawing(bool on)
    {
        if (on == IsDrawing)
        {
            return;
        }

        IsDrawing = on;
        if (!on)
        {
            EndStroke();
        }

        // A nearly see-through background is needed for the window to get the pointer at all.
        Background = on ? new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) : Brushes.Transparent;
        Cursor = on ? Cursors.Pen : null;
        if (_handle != 0)
        {
            WindowActions.SetClickThrough(_handle, !on);
        }

        DrawingChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Undo() => _timeline.UndoLast(_now());

    public void Clear() => _timeline.Clear(_now());

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!IsDrawing)
        {
            return;
        }

        EndStroke(); // a button-up that never came (a pen and a mouse mixed) must not leave a stroke open for ever
        _stroke = _timeline.Begin(Tool, Colour, Thickness(Tool), ToScreen(e.GetPosition(this)), _now());
        CaptureMouse();
        e.Handled = true;
        RefreshNow();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_stroke is { } id)
        {
            _timeline.Extend(id, ToScreen(e.GetPosition(this)));
            RefreshNow();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        EndStroke();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        EndStroke();
    }

    private void EndStroke()
    {
        if (_stroke is not { } id)
        {
            return;
        }

        _stroke = null;
        _timeline.End(id, _now());
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }
    }

    private void Place()
    {
        if (_handle != 0)
        {
            ScreenPointer.PlaceTopmost(_handle, _area);
        }
    }

    private PixelPoint ToScreen(Point point)
    {
        var (sx, sy) = Scale(this);
        return new PixelPoint(_area.X + (int)Math.Round(point.X * sx), _area.Y + (int)Math.Round(point.Y * sy));
    }

    /// <summary>Screen pixels per unit; 1 when the element is not on a screen yet.</summary>
    private static (double X, double Y) Scale(Visual visual)
    {
        var dpi = VisualTreeHelper.GetDpi(visual);
        return (dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1, dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1);
    }

    /// <summary>Shows the strokes as the recording has them now: when they changed, or while one may be fading.</summary>
    public void RefreshNow()
    {
        var at = _now();
        var version = _timeline.Version;
        if (version == _shownVersion && (at == _shownAt || !_timeline.ChangesAfter(_shownAt)))
        {
            return;
        }

        _shownVersion = version;
        _shownAt = at;
        _view.Show(_timeline.At(at));
    }

    /// <summary>Draws the strokes in the window, mapped from screen pixels to its own units.</summary>
    private sealed class StrokeView(PixelRect area) : FrameworkElement
    {
        private IReadOnlyList<VisibleStroke> _strokes = [];

        // Pen and highlighter shapes, built once per change of the stroke instead of on every redraw.
        private readonly Dictionary<long, (int Count, PixelPoint Last, double Scale, Geometry Shape)> _shapes = [];

        public void Show(IReadOnlyList<VisibleStroke> strokes)
        {
            if (strokes.Count == 0 && _strokes.Count == 0)
            {
                return;
            }

            _strokes = strokes;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            var (sx, sy) = Scale(this);
            Point Map(PixelPoint p) => new((p.X - area.X) / sx, (p.Y - area.Y) / sy);
            foreach (var stroke in _strokes)
            {
                var alpha = stroke.Colour.A / 255.0 * stroke.Opacity * (stroke.Tool == DrawTool.Highlighter ? DrawTimeline.HighlighterOpacity : 1);
                var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(alpha * 255), stroke.Colour.R, stroke.Colour.G, stroke.Colour.B));
                brush.Freeze();
                var pen = new Pen(brush, stroke.Thickness / sx)
                {
                    StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round,
                };
                pen.Freeze();
                var start = Map(stroke.Points[0]);
                var end = Map(stroke.Points[^1]);
                switch (stroke.Tool)
                {
                    case DrawTool.Rectangle:
                        dc.DrawRectangle(null, pen, new Rect(start, end));
                        break;
                    case DrawTool.Arrow:
                        dc.DrawLine(pen, start, end);
                        var direction = end - start;
                        if (direction.Length > 0.5)
                        {
                            var head = Math.Min(direction.Length * 0.6, (pen.Thickness * 3) + (12 / sx));
                            direction.Normalize();
                            var back = direction * head;
                            var side = new Vector(-back.Y, back.X) * 0.55;
                            dc.DrawLine(pen, end, end - back + side);
                            dc.DrawLine(pen, end, end - back - side);
                        }

                        break;
                    default:
                        if (stroke.Points.Count == 1)
                        {
                            dc.DrawEllipse(brush, null, start, pen.Thickness / 2, pen.Thickness / 2);
                            break;
                        }

                        dc.DrawGeometry(null, pen, ShapeOf(stroke, sx, Map));
                        break;
                }
            }

            if (_shapes.Count > _strokes.Count)
            {
                var showing = _strokes.Select(s => s.Id).ToHashSet();
                foreach (var gone in _shapes.Keys.Where(id => !showing.Contains(id)).ToList())
                {
                    _shapes.Remove(gone);
                }
            }
        }

        private Geometry ShapeOf(VisibleStroke stroke, double scale, Func<PixelPoint, Point> map)
        {
            var points = stroke.Points;
            if (_shapes.TryGetValue(stroke.Id, out var kept) && kept.Count == points.Count && kept.Last == points[^1] && kept.Scale == scale)
            {
                return kept.Shape;
            }

            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(map(points[0]), isFilled: false, isClosed: false);
                g.PolyLineTo([.. points.Skip(1).Select(map)], isStroked: true, isSmoothJoin: true);
            }

            geometry.Freeze();
            _shapes[stroke.Id] = (points.Count, points[^1], scale, geometry);
            return geometry;
        }
    }
}
