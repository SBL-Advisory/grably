using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Grably.App.Imaging;
using Grably.Core.Annotations;
using Grably.Core.Geometry;
using Grably.Core.Imaging;

namespace Grably.App.Editor;

/// <summary>
/// Draws annotations in image-pixel coordinates. The editor canvas and the flattened export both use this, so what
/// is saved is exactly what was on screen. Redaction reads the original image, which this renderer is given.
/// </summary>
public sealed class AnnotationRenderer(PixelBuffer image)
{
    private static readonly Color ShadowColor = Color.FromArgb(0x22, 0, 0, 0);
    private readonly Dictionary<string, (string Key, BitmapSource Bitmap)> _redactions = [];

    // The scene being drawn: the part of the image shown, the clip of a framed picture (null without a frame) and
    // the redactions, which a magnifier must also apply so it never shows what they hide.
    private PixelRect _picture;
    private Geometry? _frameClip;
    private IReadOnlyList<RedactItem> _sceneRedactions = [];

    /// <summary>
    /// Renders the document over the image, cropped to its view area and with its frame around it, at one pixel per
    /// image pixel.
    /// </summary>
    public static BitmapSource Flatten(AnnotationDocument document, PixelBuffer image)
    {
        var picture = document.ViewArea.Intersect(new PixelRect(0, 0, image.Width, image.Height));
        if (picture.IsEmpty)
        {
            picture = new PixelRect(0, 0, image.Width, image.Height);
        }

        var padding = document.Frame?.Normalized().Padding ?? 0;
        var output = new PixelRect(picture.X - padding, picture.Y - padding, picture.Width + (2 * padding), picture.Height + (2 * padding));
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new TranslateTransform(-output.X, -output.Y));
            new AnnotationRenderer(image).DrawScene(dc, document, image.ToBitmapSource(), picture, withFrame: true, hidden: null);
            dc.Pop();
        }

        var bitmap = new RenderTargetBitmap(output.Width, output.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>
    /// Draws a document: its frame (when <paramref name="withFrame"/>), the image within <paramref name="picture"/>,
    /// then the items from the bottom up, with every spotlight's dimmed layer at the place of the lowest spotlight.
    /// </summary>
    /// <param name="picture">The part of the image shown: the view area, or the whole image while cropping.</param>
    /// <param name="hidden">An item not to draw (the text being edited in its box).</param>
    public void DrawScene(
        DrawingContext dc, AnnotationDocument document, BitmapSource bitmap, PixelRect picture, bool withFrame, AnnotationItem? hidden,
        double pixelsPerDip = 1)
    {
        var frame = withFrame ? document.Frame?.Normalized() : null;
        var area = new Rect(picture.X, picture.Y, picture.Width, picture.Height);
        Geometry clip = frame is { CornerRadius: > 0 } ? new RectangleGeometry(area, frame.CornerRadius, frame.CornerRadius) : new RectangleGeometry(area);
        clip.Freeze();
        if (frame is not null)
        {
            DrawFrame(dc, frame, area);
        }

        dc.PushClip(clip);
        dc.DrawImage(bitmap, new Rect(0, 0, bitmap.PixelWidth, bitmap.PixelHeight));
        dc.Pop();

        _picture = picture;
        _frameClip = frame is null ? null : clip;
        _sceneRedactions = [.. document.Items.OfType<RedactItem>()];
        var spotlights = document.Items.OfType<SpotlightItem>().ToList();
        var dimmed = false;
        foreach (var item in document.Items)
        {
            if (item is SpotlightItem)
            {
                if (!dimmed)
                {
                    DrawSpotlights(dc, spotlights, clip);
                    dimmed = true;
                }

                continue;
            }

            if (item != hidden)
            {
                Draw(dc, item, pixelsPerDip);
            }
        }

        if (frame?.Watermark?.Trim() is { Length: > 0 } watermark)
        {
            DrawWatermark(dc, frame, area, watermark, pixelsPerDip);
        }
    }

    /// <param name="pixelsPerDip">For text shaping; 1 for exports, the screen DPI scale on screen.</param>
    private void Draw(DrawingContext dc, AnnotationItem item, double pixelsPerDip)
    {
        if (item is RedactItem redact)
        {
            // Always fully opaque: a see-through blur would reveal what it hides. With a frame it stays inside the
            // picture, so pixels beyond a crop never show up blurred in the padding.
            if (_frameClip is not null)
            {
                dc.PushClip(_frameClip);
            }

            DrawRedaction(dc, redact);
            if (_frameClip is not null)
            {
                dc.Pop();
            }

            return;
        }

        dc.PushOpacity(Math.Clamp(item.Style.Opacity, 0.05, 1));
        try
        {
            if (item.Style.Shadow && item is not StrokeItem { Kind: StrokeKind.Highlighter })
            {
                // A soft shadow without bitmap effects: the same shape a few times, offset and very transparent.
                for (var i = 1; i <= 3; i++)
                {
                    dc.PushTransform(new TranslateTransform(i * 0.9, i * 0.9));
                    DrawBody(dc, item, ShadowColor, pixelsPerDip);
                    dc.Pop();
                }
            }

            if (item is MagnifierItem lens)
            {
                DrawMagnifier(dc, lens);
            }
            else
            {
                DrawBody(dc, item, null, pixelsPerDip);
            }
        }
        finally
        {
            dc.Pop();
        }
    }

    /// <summary>Drops cached redactions of items that no longer exist.</summary>
    public void ForgetRemoved(IReadOnlyCollection<AnnotationItem> items)
    {
        if (_redactions.Count == 0)
        {
            return;
        }

        var live = items.Select(i => i.Id).ToHashSet();
        foreach (var id in _redactions.Keys.Where(id => !live.Contains(id)).ToList())
        {
            _redactions.Remove(id);
        }
    }

    /// <summary>Text needs its laid-out size for hit testing; measure without drawing.</summary>
    public static void Measure(TextItem text, double pixelsPerDip = 1) => _ = Layout(text, Brushes.Black, pixelsPerDip);

    private static void DrawBody(DrawingContext dc, AnnotationItem item, Color? shadow, double pixelsPerDip)
    {
        var style = item.Style;
        var stroke = Freeze(new SolidColorBrush(shadow ?? ToColor(style.Stroke)));
        switch (item)
        {
            case LineItem line:
                DrawLine(dc, line, stroke);
                break;

            case RectangleItem rect:
            {
                var fill = style.Fill is { } f ? Freeze(new SolidColorBrush(shadow ?? ToColor(f))) : null;
                dc.DrawRoundedRectangle(fill, StrokePen(stroke, style.Thickness), ToRect(rect.Rect), rect.CornerRadius, rect.CornerRadius);
                break;
            }

            case EllipseItem ellipse:
            {
                var fill = style.Fill is { } f ? Freeze(new SolidColorBrush(shadow ?? ToColor(f))) : null;
                var r = ellipse.Rect;
                dc.DrawEllipse(fill, StrokePen(stroke, style.Thickness), new Point(r.Center.X, r.Center.Y), r.Width / 2, r.Height / 2);
                break;
            }

            case StrokeItem freehand:
                DrawFreehand(dc, freehand, stroke);
                break;

            case TextItem text:
                DrawText(dc, text, shadow, pixelsPerDip);
                break;

            case StepItem step:
                DrawStep(dc, step, stroke, shadow is not null, pixelsPerDip);
                break;

            case MagnifierItem lens:
                dc.DrawEllipse(stroke, null, new Point(lens.Rect.Center.X, lens.Rect.Center.Y), lens.Rect.Width / 2, lens.Rect.Height / 2); // its shadow
                break;

            case StampItem stamp:
                StampRenderer.Draw(dc, stamp, stroke, shadow is not null, pixelsPerDip);
                break;
        }
    }

    private static void DrawLine(DrawingContext dc, LineItem line, Brush brush)
    {
        var t = line.Style.Thickness;
        var start = new Point(line.Start.X, line.Start.Y);
        var end = new Point(line.End.X, line.End.Y);
        var direction = end - start;
        var length = direction.Length;
        if (length < 0.5)
        {
            return;
        }

        direction /= length;
        var headLength = Math.Min((3.5 * t) + 8, length * 0.6);
        var headHalfWidth = (1.6 * t) + 5;

        // The shaft stops at the base of each head so its round cap never pokes through the point.
        var shaftStart = line.Heads == ArrowHeads.Both ? start + (direction * headLength * 0.8) : start;
        var shaftEnd = line.Heads != ArrowHeads.None ? end - (direction * headLength * 0.8) : end;
        dc.DrawLine(StrokePen(brush, t), shaftStart, shaftEnd);

        if (line.Heads != ArrowHeads.None)
        {
            dc.DrawGeometry(brush, null, ArrowHead(end, direction, headLength, headHalfWidth));
        }

        if (line.Heads == ArrowHeads.Both)
        {
            dc.DrawGeometry(brush, null, ArrowHead(start, -direction, headLength, headHalfWidth));
        }
    }

    private static Geometry ArrowHead(Point tip, Vector direction, double length, double halfWidth)
    {
        var normal = new Vector(-direction.Y, direction.X);
        var baseCentre = tip - (direction * length);
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(tip, isFilled: true, isClosed: true);
            g.LineTo(baseCentre + (normal * halfWidth), isStroked: false, isSmoothJoin: false);
            g.LineTo(baseCentre - (normal * halfWidth), isStroked: false, isSmoothJoin: false);
        }

        geometry.Freeze();
        return geometry;
    }

    private static void DrawFreehand(DrawingContext dc, StrokeItem stroke, Brush brush)
    {
        var points = stroke.Points;
        if (points.Count == 0)
        {
            return;
        }

        var highlighter = stroke.Kind == StrokeKind.Highlighter;
        var pen = new Pen(brush, stroke.Style.Thickness)
        {
            StartLineCap = highlighter ? PenLineCap.Flat : PenLineCap.Round,
            EndLineCap = highlighter ? PenLineCap.Flat : PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        pen.Freeze();

        if (points.Count == 1)
        {
            var p = new Point(points[0].X, points[0].Y);
            dc.DrawLine(pen, p, p + new Vector(0.01, 0)); // a dot
            return;
        }

        // Smooth through the midpoints between samples (quadratic curves), which removes mouse jitter.
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(ToPoint(points[0]), isFilled: false, isClosed: false);
            for (var i = 1; i < points.Count - 1; i++)
            {
                var mid = new Point((points[i].X + points[i + 1].X) / 2, (points[i].Y + points[i + 1].Y) / 2);
                g.QuadraticBezierTo(ToPoint(points[i]), mid, isStroked: true, isSmoothJoin: true);
            }

            g.LineTo(ToPoint(points[^1]), isStroked: true, isSmoothJoin: true);
        }

        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private static void DrawText(DrawingContext dc, TextItem text, Color? shadow, double pixelsPerDip)
    {
        var brush = Freeze(new SolidColorBrush(shadow ?? ToColor(text.Style.Stroke)));
        var (formatted, padding) = Layout(text, brush, pixelsPerDip);
        var box = new Rect(text.Position.X, text.Position.Y, formatted.WidthIncludingTrailingWhitespace + (2 * padding), formatted.Height + (2 * padding));
        if (text.Background is { } background)
        {
            var fill = Freeze(new SolidColorBrush(shadow ?? ToColor(background)));
            dc.DrawRoundedRectangle(fill, null, box, padding, padding);
        }
        else if (shadow is not null)
        {
            return; // without a box, a text shadow only blurs the letters
        }

        dc.DrawText(formatted, new Point(text.Position.X + padding, text.Position.Y + padding));
    }

    private static (FormattedText Text, double Padding) Layout(TextItem text, Brush brush, double pixelsPerDip)
    {
        var style = text.Style;
        var formatted = new FormattedText(
            text.Text.Length == 0 ? " " : text.Text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily(style.FontFamily), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            Math.Max(4, style.FontSize),
            brush,
            pixelsPerDip);
        var padding = Math.Round(style.FontSize * 0.25);
        if (text.Width is { } width && width > 2 * padding)
        {
            formatted.MaxTextWidth = width - (2 * padding);
        }

        text.MeasuredSize = (formatted.WidthIncludingTrailingWhitespace + (2 * padding), formatted.Height + (2 * padding));
        return (formatted, padding);
    }

    private static void DrawStep(DrawingContext dc, StepItem step, Brush fill, bool isShadow, double pixelsPerDip)
    {
        var centre = new Point(step.Center.X, step.Center.Y);
        dc.DrawEllipse(fill, isShadow ? null : StrokePen(Brushes.White, Math.Max(1.5, step.Radius * 0.08)), centre, step.Radius, step.Radius);
        if (isShadow)
        {
            return;
        }

        var number = new FormattedText(
            step.Number.ToString(CultureInfo.InvariantCulture),
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily(step.Style.FontFamily), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            step.Radius * (step.Number >= 10 ? 0.95 : 1.15),
            Brushes.White,
            pixelsPerDip);
        dc.DrawText(number, new Point(centre.X - (number.Width / 2), centre.Y - (number.Height / 2)));
    }

    /// <summary>The background over the whole output, then a soft shadow under the picture.</summary>
    private static void DrawFrame(DrawingContext dc, FrameStyle frame, Rect picture)
    {
        var output = Rect.Inflate(picture, frame.Padding, frame.Padding);
        Brush background = frame.BackgroundEnd is { } end
            ? new LinearGradientBrush(ToColor(frame.Background), ToColor(end), new Point(0, 0), new Point(1, 1))
            : new SolidColorBrush(ToColor(frame.Background));
        background.Freeze();
        dc.DrawRectangle(background, null, output);

        if (frame.Shadow && frame.Padding > 0)
        {
            // Layers that grow and fade, a little below the picture: a soft drop shadow without a bitmap effect.
            var reach = Math.Clamp(frame.Padding * 0.45, 4, 40);
            const int layers = 10;
            for (var i = layers; i >= 1; i--)
            {
                var grow = reach * i / layers;
                var layer = Rect.Inflate(picture, grow, grow);
                layer.Offset(0, reach * 0.35);
                var brush = Freeze(new SolidColorBrush(Color.FromArgb((byte)(3 + (2 * (layers - i))), 0, 0, 0)));
                dc.DrawRoundedRectangle(brush, null, layer, frame.CornerRadius + grow, frame.CornerRadius + grow);
            }
        }
    }

    private static void DrawWatermark(DrawingContext dc, FrameStyle frame, Rect picture, string watermark, double pixelsPerDip)
    {
        if (frame.Padding < 12)
        {
            return; // no room outside the picture
        }

        // Light text on a dark background and dark on a light one, judged by the background's middle.
        var background = frame.BackgroundEnd is { } end
            ? new Rgba((byte)((frame.Background.R + end.R) / 2), (byte)((frame.Background.G + end.G) / 2), (byte)((frame.Background.B + end.B) / 2))
            : frame.Background;
        var light = (0.2126 * background.R) + (0.7152 * background.G) + (0.0722 * background.B) > 150;
        var brush = Freeze(new SolidColorBrush(light ? Color.FromArgb(0xB0, 0x14, 0x1A, 0x2E) : Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF)));
        var size = Math.Clamp(frame.Padding * 0.3, 9, 28);
        var text = new FormattedText(
            watermark, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), size, brush, pixelsPerDip)
        {
            MaxTextWidth = Math.Max(1, picture.Width + frame.Padding),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        var output = Rect.Inflate(picture, frame.Padding, frame.Padding);
        var inset = (frame.Padding - text.Height) / 2;
        var left = frame.WatermarkCorner is WatermarkCorner.BottomLeft or WatermarkCorner.TopLeft;
        var top = frame.WatermarkCorner is WatermarkCorner.TopLeft or WatermarkCorner.TopRight;
        var x = left ? output.Left + frame.Padding : output.Right - frame.Padding - text.WidthIncludingTrailingWhitespace;
        var y = top ? output.Top + inset : output.Bottom - frame.Padding + inset;
        dc.DrawText(text, new Point(x, y));
    }

    /// <summary>One dimmed layer over <paramref name="area"/> with a bright hole for every spotlight.</summary>
    private static void DrawSpotlights(DrawingContext dc, IReadOnlyList<SpotlightItem> spotlights, Geometry area)
    {
        if (spotlights.Count == 0)
        {
            return;
        }

        Geometry holes = Geometry.Empty;
        foreach (var spotlight in spotlights.Where(s => !s.Rect.IsEmpty))
        {
            var r = ToRect(spotlight.Rect);
            var radius = Math.Min(12, Math.Min(r.Width, r.Height) / 2);
            Geometry hole = spotlight.Round ? new EllipseGeometry(r) : new RectangleGeometry(r, radius, radius);
            holes = new CombinedGeometry(GeometryCombineMode.Union, holes, hole);
        }

        var dim = Geometry.Combine(area, holes, GeometryCombineMode.Exclude, null);
        dim.Freeze();
        var darkness = Math.Clamp(spotlights.Max(s => s.Dim), 0, 0.95);
        dc.DrawGeometry(Freeze(new SolidColorBrush(Color.FromArgb((byte)(darkness * 255), 0, 0, 0))), null, dim);
    }

    /// <summary>
    /// The pixels under the lens's centre, enlarged and kept sharp, in a ring of the item's colour. Only the part of
    /// the image shown is used (never what a crop removed), and redactions are drawn into the lens too.
    /// </summary>
    private void DrawMagnifier(DrawingContext dc, MagnifierItem lens)
    {
        var r = ToRect(lens.Rect);
        if (r.Width < 1 || r.Height < 1)
        {
            return;
        }

        var zoom = Math.Clamp(lens.Zoom, MagnifierItem.MinZoom, MagnifierItem.MaxZoom);
        var c = lens.Rect.Center;
        var source = ToPixelRect(new RectD(c.X - (r.Width / zoom / 2), c.Y - (r.Height / zoom / 2), r.Width / zoom, r.Height / zoom));
        var inside = source.Intersect(_picture).Intersect(new PixelRect(0, 0, image.Width, image.Height));
        var lensShape = new EllipseGeometry(r);
        lensShape.Freeze();
        dc.DrawGeometry(Brushes.White, null, lensShape); // where the lens reaches past the image
        if (!inside.IsEmpty)
        {
            var key = $"lens|{inside}";
            if (!_redactions.TryGetValue(lens.Id, out var cached) || cached.Key != key)
            {
                cached = (key, image.Crop(inside).ToBitmapSource());
                _redactions[lens.Id] = cached;
            }

            // The part of the lens the image covers, at the same scale.
            var scaleX = r.Width / source.Width;
            var scaleY = r.Height / source.Height;
            var target = new Rect(r.X + ((inside.X - source.X) * scaleX), r.Y + ((inside.Y - source.Y) * scaleY), inside.Width * scaleX, inside.Height * scaleY);
            var pixels = new DrawingGroup();
            RenderOptions.SetBitmapScalingMode(pixels, BitmapScalingMode.NearestNeighbor);
            pixels.Children.Add(new ImageDrawing(cached.Bitmap, target));
            dc.PushClip(lensShape);
            dc.DrawDrawing(pixels);

            // Redactions under the lens, enlarged the same way and kept to the pixels shown.
            var hidden = _sceneRedactions.Where(x => ToPixelRect(x.Rect).Intersect(inside) is { IsEmpty: false }).ToList();
            if (hidden.Count > 0)
            {
                var shown = new RectangleGeometry(target);
                shown.Freeze();
                dc.PushClip(shown);
                dc.PushTransform(new MatrixTransform(scaleX, 0, 0, scaleY, r.X - (source.X * scaleX), r.Y - (source.Y * scaleY)));
                foreach (var redact in hidden)
                {
                    DrawRedaction(dc, redact);
                }

                dc.Pop();
                dc.Pop();
            }

            dc.Pop();
        }

        var ring = Freeze(new SolidColorBrush(ToColor(lens.Style.Stroke)));
        dc.DrawGeometry(null, StrokePen(ring, Math.Max(1, lens.Style.Thickness)), lensShape);
    }

    private void DrawRedaction(DrawingContext dc, RedactItem redact)
    {
        var area = ToPixelRect(redact.Rect).Intersect(new PixelRect(0, 0, image.Width, image.Height));
        if (area.IsEmpty)
        {
            return;
        }

        var key = $"{area}|{redact.Mode}|{redact.Strength}";
        if (!_redactions.TryGetValue(redact.Id, out var cached) || cached.Key != key)
        {
            cached = (key, Redact(area, redact.Mode, Math.Max(1, redact.Strength)));
            _redactions[redact.Id] = cached;
        }

        dc.DrawImage(cached.Bitmap, new Rect(area.X, area.Y, area.Width, area.Height));
    }

    private BitmapSource Redact(PixelRect area, RedactMode mode, int strength)
    {
        if (mode == RedactMode.Pixelate)
        {
            return ImageFilters.Pixelate(image.Crop(area), strength).ToBitmapSource();
        }

        // Blur a margin around the area too, so the edges blend with real pixels instead of clamped copies.
        var margin = strength * 3;
        var padded = new PixelRect(area.X - margin, area.Y - margin, area.Width + (2 * margin), area.Height + (2 * margin))
            .Intersect(new PixelRect(0, 0, image.Width, image.Height));
        var blurred = ImageFilters.FastBlur(image.Crop(padded), strength);
        return blurred.Crop(area.Offset(-padded.X, -padded.Y)).ToBitmapSource();
    }

    private static Pen StrokePen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, Math.Max(0.5, thickness)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }

    private static PixelRect ToPixelRect(RectD r) =>
        PixelRect.FromEdges((int)Math.Floor(r.X), (int)Math.Floor(r.Y), (int)Math.Ceiling(r.Right), (int)Math.Ceiling(r.Bottom));

    private static Rect ToRect(RectD r) => new(r.X, r.Y, r.Width, r.Height);

    private static Point ToPoint(PointD p) => new(p.X, p.Y);

    public static Color ToColor(Rgba c) => Color.FromArgb(c.A, c.R, c.G, c.B);

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
