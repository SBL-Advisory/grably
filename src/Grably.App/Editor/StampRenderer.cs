using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Grably.Core.Annotations;

namespace Grably.App.Editor;

/// <summary>
/// Draws stamps as vector shapes in the item's colour, so they look the same at any zoom and in the export: marks
/// are white symbols on a coloured disc (a star and a heart are the shape itself), words are a rubber stamp with a
/// double border, turned slightly.
/// </summary>
internal static class StampRenderer
{
    /// <summary>The words of the label stamps.</summary>
    public static string Label(StampKind kind) => kind switch
    {
        StampKind.Approved => "APPROVED",
        StampKind.Rejected => "REJECTED",
        StampKind.Draft => "DRAFT",
        StampKind.Important => "IMPORTANT",
        _ => string.Empty,
    };

    public static void Draw(DrawingContext dc, StampItem stamp, Brush colour, bool isShadow, double pixelsPerDip)
    {
        var r = new Rect(stamp.Rect.X, stamp.Rect.Y, stamp.Rect.Width, stamp.Rect.Height);
        if (r.Width < 1 || r.Height < 1)
        {
            return;
        }

        if (stamp.IsLabel)
        {
            DrawLabel(dc, stamp.Kind, r, colour, pixelsPerDip);
            return;
        }

        var size = Math.Min(r.Width, r.Height);
        var centre = new Point(r.X + (r.Width / 2), r.Y + (r.Height / 2));
        var box = new Rect(centre.X - (size / 2), centre.Y - (size / 2), size, size);
        switch (stamp.Kind)
        {
            case StampKind.Star:
                dc.DrawGeometry(colour, null, Star(box));
                return;
            case StampKind.Heart:
                dc.DrawGeometry(colour, null, Heart(box));
                return;
        }

        dc.DrawEllipse(colour, null, centre, size / 2, size / 2);
        if (isShadow)
        {
            return;
        }

        var white = Pen(Brushes.White, size * 0.11);
        var u = size / 100; // drawing units: the disc is 100 across
        Point P(double x, double y) => new(box.X + (x * u), box.Y + (y * u));
        switch (stamp.Kind)
        {
            case StampKind.Tick:
                dc.DrawGeometry(null, white, Polyline(P(28, 52), P(44, 68), P(73, 35)));
                break;
            case StampKind.Cross:
                dc.DrawLine(white, P(33, 33), P(67, 67));
                dc.DrawLine(white, P(67, 33), P(33, 67));
                break;
            case StampKind.Question or StampKind.Exclamation:
                var glyph = new FormattedText(
                    stamp.Kind == StampKind.Question ? "?" : "!", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Black, FontStretches.Normal), size * 0.68, Brushes.White, pixelsPerDip);
                var shape = glyph.BuildGeometry(new Point(centre.X - (glyph.Width / 2), centre.Y - (glyph.Height / 2)));
                dc.DrawGeometry(Brushes.White, null, shape);
                break;
        }
    }

    private static void DrawLabel(DrawingContext dc, StampKind kind, Rect r, Brush colour, double pixelsPerDip)
    {
        var centre = new Point(r.X + (r.Width / 2), r.Y + (r.Height / 2));
        dc.PushTransform(new RotateTransform(-6, centre.X, centre.Y));
        var outer = Math.Max(2, r.Height * 0.06);
        var corner = r.Height * 0.14;
        dc.DrawRoundedRectangle(null, Pen(colour, outer), Inset(r, outer / 2), corner, corner);
        dc.DrawRoundedRectangle(null, Pen(colour, outer / 2), Inset(r, outer * 2.2), corner * 0.7, corner * 0.7);

        var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Black, FontStretches.Normal);
        var text = new FormattedText(Label(kind), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, r.Height * 0.42, colour, pixelsPerDip);
        var room = r.Width - (outer * 7);
        if (text.Width > room && room > 0)
        {
            text.SetFontSize(r.Height * 0.42 * room / text.Width); // a narrow stamp gets smaller letters
        }

        dc.DrawGeometry(colour, null, text.BuildGeometry(new Point(centre.X - (text.Width / 2), centre.Y - (text.Height / 2))));
        dc.Pop();
    }

    private static Rect Inset(Rect r, double by) =>
        r.Width > 2 * by && r.Height > 2 * by ? new Rect(r.X + by, r.Y + by, r.Width - (2 * by), r.Height - (2 * by)) : r;

    private static Geometry Polyline(params Point[] points)
    {
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(points[0], isFilled: false, isClosed: false);
            g.PolyLineTo(points[1..], isStroked: true, isSmoothJoin: true);
        }

        geometry.Freeze();
        return geometry;
    }

    private static Geometry Star(Rect box)
    {
        var centre = new Point(box.X + (box.Width / 2), box.Y + (box.Height * 0.53));
        var outer = box.Width / 2;
        var inner = outer * 0.45;
        var points = Enumerable.Range(0, 10).Select(i =>
        {
            var angle = (-90 + (i * 36)) * Math.PI / 180;
            var radius = i % 2 == 0 ? outer : inner;
            return new Point(centre.X + (Math.Cos(angle) * radius), centre.Y + (Math.Sin(angle) * radius));
        }).ToArray();
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(points[0], isFilled: true, isClosed: true);
            g.PolyLineTo(points[1..], isStroked: false, isSmoothJoin: true);
        }

        geometry.Freeze();
        return geometry;
    }

    private static Geometry Heart(Rect box)
    {
        var u = box.Width / 100;
        Point P(double x, double y) => new(box.X + (x * u), box.Y + (y * u));
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(P(50, 90), isFilled: true, isClosed: true);
            g.BezierTo(P(20, 70), P(2, 50), P(5, 32), isStroked: false, isSmoothJoin: true);
            g.BezierTo(P(8, 10), P(40, 5), P(50, 25), isStroked: false, isSmoothJoin: true);
            g.BezierTo(P(60, 5), P(92, 10), P(95, 32), isStroked: false, isSmoothJoin: true);
            g.BezierTo(P(98, 50), P(80, 70), P(50, 90), isStroked: false, isSmoothJoin: true);
        }

        geometry.Freeze();
        return geometry;
    }

    private static Pen Pen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, Math.Max(0.5, thickness)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }
}
