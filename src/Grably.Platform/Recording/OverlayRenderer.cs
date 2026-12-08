using System.Numerics;
using Grably.Core;
using Grably.Core.Geometry;
using Grably.Core.Recording;
using Grably.Core.Settings;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using AlphaMode = Vortice.DCommon.AlphaMode;

namespace Grably.Platform.Recording;

/// <summary>What to draw over one frame, in screen pixels (the compositor maps them into the frame).</summary>
public sealed record OverlayState
{
    /// <summary>Where the pointer is, for the highlight; null when the highlight is off.</summary>
    public PixelPoint? Cursor { get; init; }

    public IReadOnlyList<Ripple> Ripples { get; init; } = [];

    public KeystrokeCaption? Caption { get; init; }

    public WebcamFrame? Webcam { get; init; }

    /// <summary>The webcam bubble's place on screen.</summary>
    public PixelRect? WebcamRect { get; init; }

    public WebcamShape WebcamShape { get; init; } = WebcamShape.Circle;

    /// <summary>Show the camera like a mirror (what people expect of their own picture).</summary>
    public bool MirrorWebcam { get; init; } = true;

    /// <summary>What the user has drawn on the screen and is showing now, oldest first.</summary>
    public IReadOnlyList<VisibleStroke> Strokes { get; init; } = [];
}

/// <summary>
/// Draws drawings, cursor effects, the keystroke caption and the webcam over a frame with Direct2D. Sizes are given in screen
/// pixels and scaled with the picture, so effects look the same whatever the output size.
/// </summary>
internal sealed class OverlayRenderer(ID2D1Factory1 factory) : IDisposable
{
    public static readonly Color4 HighlightColor = new(1f, 0.83f, 0f, 0.6f);
    // SBL orange for left clicks; a mid SBL navy for right clicks, which shows on dark content and stays clear of
    // the red that means "recording".
    public static readonly Color4 LeftClickColor = Opaque(BrandColors.Orange);
    public static readonly Color4 RightClickColor = Opaque(BrandColors.NavyMid);

    private readonly IDWriteFactory _write = DWrite.DWriteCreateFactory<IDWriteFactory>();
    private IDWriteTextFormat? _captionFormat;
    private float _captionSize;
    private ID2D1Bitmap1? _webcam;
    private long _webcamVersion = -1;
    private ID2D1StrokeStyle? _round;

    // Pen and highlighter shapes in screen pixels, kept while their stroke shows: a finished stroke never changes, so
    // it is built once instead of once a frame. Keyed by stroke id; the point count and last point tell a change.
    private readonly Dictionary<long, (int Count, PixelPoint Last, ID2D1PathGeometry Path)> _paths = [];
    private readonly HashSet<long> _drawn = [];

    /// <param name="map">Screen pixel to frame position.</param>
    /// <param name="scale">Frame pixels per screen pixel.</param>
    public void Draw(ID2D1DeviceContext dc, OverlayState state, Func<PixelPoint, Vector2> map, float scale, int frameWidth, int frameHeight)
    {
        // Drawings under the camera, as on the screen, where the bubble stays above the drawing surface.
        _drawn.Clear();
        foreach (var stroke in state.Strokes)
        {
            DrawStroke(dc, stroke, map, scale);
        }

        ForgetPaths(keep: _drawn);
        DrawWebcam(dc, state, map, scale);

        if (state.Cursor is { } cursor)
        {
            // A ring around the pointer, not a disc over it: the pointer keeps its own colours.
            using var highlight = dc.CreateSolidColorBrush(HighlightColor);
            dc.DrawEllipse(new Ellipse(map(cursor), 24 * scale, 24 * scale), highlight, 6 * Math.Max(1, scale));
        }

        foreach (var ripple in state.Ripples)
        {
            var color = ripple.Button == MouseButtonKind.Right ? RightClickColor
                : ripple.Button == MouseButtonKind.Left ? LeftClickColor
                : new Color4(0.6f, 0.6f, 0.6f, 1f);
            using var ring = dc.CreateSolidColorBrush(new Color4(color.R, color.G, color.B, (float)(1 - ripple.Progress)));
            var radius = (float)(10 + (30 * ripple.Progress)) * scale;
            dc.DrawEllipse(new Ellipse(map(ripple.Position), radius, radius), ring, 3 * Math.Max(1, scale));
        }

        if (state.Caption is { } caption)
        {
            DrawCaption(dc, caption, frameWidth, frameHeight);
        }
    }

    public void Dispose()
    {
        _webcam?.Dispose();
        _round?.Dispose();
        _drawn.Clear();
        ForgetPaths(keep: _drawn);
        _captionFormat?.Dispose();
        _write.Dispose();
    }

    private void DrawWebcam(ID2D1DeviceContext dc, OverlayState state, Func<PixelPoint, Vector2> map, float scale)
    {
        if (state.Webcam is not { } frame || state.WebcamRect is not { } rect || rect.IsEmpty)
        {
            return;
        }

        if (_webcam is null || _webcam.PixelSize.Width != frame.Width || _webcam.PixelSize.Height != frame.Height)
        {
            _webcam?.Dispose();
            _webcam = dc.CreateBitmap(
                new SizeI(frame.Width, frame.Height), IntPtr.Zero, 0,
                new BitmapProperties1(new PixelFormat(Format.B8G8R8A8_UNorm, AlphaMode.Premultiplied)));
            _webcam.CopyFromMemory(frame.Pixels, (uint)(frame.Width * 4));
            _webcamVersion = frame.Version;
        }
        else if (frame.Version != _webcamVersion)
        {
            _webcam.CopyFromMemory(frame.Pixels, (uint)(frame.Width * 4));
            _webcamVersion = frame.Version;
        }

        var topLeft = map(new PixelPoint(rect.X, rect.Y));
        var target = new Rect(topLeft.X, topLeft.Y, rect.Width * scale, rect.Height * scale);

        // Fill the shape: crop the camera picture to the shape's proportions, from the middle.
        var aspect = target.Width / target.Height;
        var sourceWidth = Math.Min(frame.Width, frame.Height * aspect);
        var sourceHeight = sourceWidth / aspect;
        var source = new Rect((frame.Width - sourceWidth) / 2, (frame.Height - sourceHeight) / 2, sourceWidth, sourceHeight);

        var radius = Math.Min(target.Width, target.Height) * 0.12f;
        using ID2D1Geometry mask = state.WebcamShape == WebcamShape.Circle
            ? factory.CreateEllipseGeometry(new Ellipse(new Vector2(target.X + (target.Width / 2), target.Y + (target.Height / 2)), target.Width / 2, target.Height / 2))
            : factory.CreateRoundedRectangleGeometry(new RoundedRectangle(new System.Drawing.RectangleF(target.X, target.Y, target.Width, target.Height), radius, radius));
        dc.PushLayer(
            new LayerParameters
            {
                ContentBounds = new Vortice.RawRectF(float.NegativeInfinity, float.NegativeInfinity, float.PositiveInfinity, float.PositiveInfinity),
                GeometricMask = mask,
                MaskAntialiasMode = AntialiasMode.PerPrimitive,
                MaskTransform = Matrix3x2.Identity,
                Opacity = 1,
            },
            null);
        if (state.MirrorWebcam)
        {
            dc.Transform = Matrix3x2.CreateScale(-1, 1, new Vector2(target.X + (target.Width / 2), 0));
        }

        dc.DrawBitmap(_webcam, target, 1, InterpolationMode.Linear, source, null);
        dc.Transform = Matrix3x2.Identity;
        dc.PopLayer();
        using var edge = dc.CreateSolidColorBrush(new Color4(1, 1, 1, 0.85f));
        dc.DrawGeometry(mask, edge, 3 * Math.Max(1, scale));
    }

    /// <summary>
    /// One drawn stroke: a smooth polyline for the pen and highlighter (one geometry, so a see-through highlighter does
    /// not darken where it crosses itself), a line with a head for an arrow, an outline for a rectangle.
    /// </summary>
    private void DrawStroke(ID2D1DeviceContext dc, VisibleStroke stroke, Func<PixelPoint, Vector2> map, float scale)
    {
        _round ??= factory.CreateStrokeStyle(
            new StrokeStyleProperties { StartCap = CapStyle.Round, EndCap = CapStyle.Round, DashCap = CapStyle.Round, LineJoin = LineJoin.Round, MiterLimit = 10 });
        var alpha = stroke.Colour.A / 255f * (float)stroke.Opacity * (stroke.Tool == DrawTool.Highlighter ? (float)DrawTimeline.HighlighterOpacity : 1f);
        using var brush = dc.CreateSolidColorBrush(new Color4(stroke.Colour.R / 255f, stroke.Colour.G / 255f, stroke.Colour.B / 255f, alpha));
        var width = (float)stroke.Thickness * scale;
        var points = stroke.Points;
        var start = map(points[0]);
        var end = map(points[^1]);
        switch (stroke.Tool)
        {
            case DrawTool.Rectangle:
                dc.DrawRectangle(
                    new Vortice.RawRectF(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y), Math.Max(start.X, end.X), Math.Max(start.Y, end.Y)),
                    brush, width, _round);
                break;
            case DrawTool.Arrow:
                var direction = end - start;
                var length = direction.Length();
                dc.DrawLine(start, end, brush, width, _round);
                if (length > 0.5f)
                {
                    // The head grows with the line's width and never outgrows a short arrow.
                    var head = Math.Min(length * 0.6f, (width * 3) + (12 * scale));
                    var back = direction / length * head;
                    var side = new Vector2(-back.Y, back.X) * 0.55f;
                    dc.DrawLine(end, end - back + side, brush, width, _round);
                    dc.DrawLine(end, end - back - side, brush, width, _round);
                }

                break;
            default:
                if (points.Count == 1)
                {
                    dc.FillEllipse(new Ellipse(start, width / 2, width / 2), brush);
                    break;
                }

                // The shape is kept in screen pixels and placed with a transform: the map is a scale and a shift.
                var path = PathFor(stroke);
                var origin = map(new PixelPoint(0, 0));
                dc.Transform = Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(origin);
                dc.DrawGeometry(path, brush, (float)stroke.Thickness, _round);
                dc.Transform = Matrix3x2.Identity;
                break;
        }
    }

    private ID2D1PathGeometry PathFor(VisibleStroke stroke)
    {
        var points = stroke.Points;
        _drawn.Add(stroke.Id);
        if (_paths.TryGetValue(stroke.Id, out var cached) && cached.Count == points.Count && cached.Last == points[^1])
        {
            return cached.Path;
        }

        cached.Path?.Dispose();
        var path = factory.CreatePathGeometry();
        using (var sink = path.Open())
        {
            sink.BeginFigure(new Vector2(points[0].X, points[0].Y), FigureBegin.Hollow);
            var rest = new Vector2[points.Count - 1];
            for (var i = 1; i < points.Count; i++)
            {
                rest[i - 1] = new Vector2(points[i].X, points[i].Y);
            }

            sink.AddLines(rest);
            sink.EndFigure(FigureEnd.Open);
            sink.Close();
        }

        _paths[stroke.Id] = (points.Count, points[^1], path);
        return path;
    }

    /// <summary>Lets go of the shapes of strokes no longer showing.</summary>
    private void ForgetPaths(IReadOnlySet<long> keep)
    {
        if (_paths.Count == keep.Count)
        {
            return; // every kept shape was drawn this frame
        }

        foreach (var id in _paths.Keys.Where(id => !keep.Contains(id)).ToList())
        {
            _paths[id].Path.Dispose();
            _paths.Remove(id);
        }
    }

    /// <summary>The caption as a dark pill at the bottom middle of the frame.</summary>
    private void DrawCaption(ID2D1DeviceContext dc, KeystrokeCaption caption, int frameWidth, int frameHeight)
    {
        var size = Math.Clamp(frameHeight * 0.035f, 14f, 64f);
        if (_captionFormat is null || Math.Abs(_captionSize - size) > 0.5f)
        {
            _captionFormat?.Dispose();
            _captionFormat = _write.CreateTextFormat("Segoe UI", null, FontWeight.SemiBold, FontStyle.Normal, FontStretch.Normal, size, "en-us");
            _captionSize = size;
        }

        using var layout = _write.CreateTextLayout(caption.Text, _captionFormat, frameWidth * 0.8f, size * 2);
        var metrics = layout.Metrics;
        var padX = size * 0.8f;
        var padY = size * 0.4f;
        var width = metrics.WidthIncludingTrailingWhitespace + (2 * padX);
        var height = metrics.Height + (2 * padY);
        var x = (frameWidth - width) / 2;
        var y = frameHeight - height - (frameHeight * 0.06f);
        using var background = dc.CreateSolidColorBrush(new Color4(0.08f, 0.08f, 0.08f, (float)(0.78 * caption.Opacity)));
        using var text = dc.CreateSolidColorBrush(new Color4(1, 1, 1, (float)caption.Opacity));
        dc.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(x, y, width, height), height / 2, height / 2), background);
        dc.DrawTextLayout(new Vector2(x + padX, y + padY), layout, text);
    }

    private static Color4 Opaque(int rgb) => new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);
}
