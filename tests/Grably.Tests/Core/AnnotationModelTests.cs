using System.Text.Json;
using Grably.Core.Annotations;
using Grably.Core.Geometry;
using Grably.Core.Imaging;

namespace Grably.Tests.Core;

public class AnnotationModelTests
{
    public static AnnotationDocument SampleDocument()
    {
        var doc = AnnotationDocument.ForImage(800, 600);
        doc.Crop = new PixelRect(10, 20, 700, 500);
        doc.Items.Add(new LineItem { Start = new(10, 10), End = new(200, 120), Heads = ArrowHeads.End });
        doc.Items.Add(new LineItem { Start = new(10, 300), End = new(300, 300), Style = new AnnotationStyle { Thickness = 2, Shadow = false } });
        doc.Items.Add(new RectangleItem { Rect = new(50, 50, 200, 100), CornerRadius = 6, Style = new AnnotationStyle { Fill = Rgba.Parse("#FFFF0040") } });
        doc.Items.Add(new EllipseItem { Rect = new(300, 50, 120, 80) });
        doc.Items.Add(new StrokeItem { Kind = StrokeKind.Pen, Points = [new(1, 1), new(5, 9.5), new(12.25, 3)] });
        doc.Items.Add(new StrokeItem { Kind = StrokeKind.Highlighter, Points = [new(100, 400), new(400, 400)], Style = new AnnotationStyle { Stroke = Rgba.Parse("#FFE600"), Thickness = 18, Opacity = 0.45 } });
        doc.Items.Add(new TextItem { Position = new(60, 200), Text = "Click here\nthen Save", Width = 240, Background = Rgba.Parse("#FFFFFF") });
        doc.Items.Add(new StepItem { Center = new(500, 300), Number = 1 });
        doc.Items.Add(new StepItem { Center = new(560, 300), Number = 2 });
        doc.Items.Add(new RedactItem { Rect = new(600, 400, 150, 40), Mode = RedactMode.Blur, Strength = 8 });
        doc.Items.Add(new RedactItem { Rect = new(600, 460, 150, 40), Mode = RedactMode.Pixelate, Strength = 12 });
        return doc;
    }

    [Fact]
    public void Every_item_type_survives_a_json_round_trip()
    {
        var doc = SampleDocument();

        var json = AnnotationJson.Serialize(doc);
        var back = AnnotationJson.Deserialize(json);

        Assert.Equal(json, AnnotationJson.Serialize(back));
        Assert.Equal(doc.Items.Select(i => i.GetType()), back.Items.Select(i => i.GetType()));
        Assert.Equal(doc.Crop, back.Crop);
        Assert.Contains("\"type\": \"redact\"", json, StringComparison.Ordinal);
        Assert.Contains("\"stroke\": \"#E81123\"", json, StringComparison.Ordinal);
        Assert.Contains("\"fill\": \"#FFFF0040\"", json, StringComparison.Ordinal);
        Assert.Equal(new PointD(5, 9.5), ((StrokeItem)back.Items[4]).Points[1]);
    }

    [Fact]
    public void Documents_from_a_newer_format_are_refused_with_a_clear_message()
    {
        const string json = """{ "version": 3, "width": 1, "height": 1, "items": [] }""";

        var error = Assert.Throws<NotSupportedException>(() => AnnotationJson.Deserialize(json));
        Assert.Contains("newer Grably", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_document_is_written_with_the_oldest_format_that_holds_it()
    {
        var plain = SampleDocument();
        Assert.Contains("\"version\": 1", AnnotationJson.Serialize(plain), StringComparison.Ordinal); // older builds still open it

        var framed = SampleDocument();
        framed.Frame = new FrameStyle { Watermark = "example.com" };
        Assert.Contains("\"version\": 2", AnnotationJson.Serialize(framed), StringComparison.Ordinal);

        var stamped = SampleDocument();
        stamped.Items.Add(new StampItem { Rect = new(1, 1, 72, 72), Kind = StampKind.Star });
        Assert.Equal(2, AnnotationJson.Deserialize(AnnotationJson.Serialize(stamped)).Version);
    }

    [Fact]
    public void Frames_and_the_new_items_survive_a_json_round_trip()
    {
        var doc = SampleDocument();
        doc.Frame = new FrameStyle { Padding = 40, BackgroundEnd = null, CornerRadius = 8, Watermark = "example.com", WatermarkCorner = WatermarkCorner.TopLeft };
        doc.Items.Add(new SpotlightItem { Rect = new(10, 10, 100, 50), Round = true, Dim = 0.7 });
        doc.Items.Add(new MagnifierItem { Rect = new(200, 200, 120, 120), Zoom = 3 });
        doc.Items.Add(new StampItem { Rect = new(400, 400, 240, 84), Kind = StampKind.Approved });

        var json = AnnotationJson.Serialize(doc);
        var back = AnnotationJson.Deserialize(json);

        Assert.Equal(json, AnnotationJson.Serialize(back));
        Assert.Equal(doc.Frame, back.Frame);
        Assert.Equal((true, 0.7), (back.Items.OfType<SpotlightItem>().Single().Round, back.Items.OfType<SpotlightItem>().Single().Dim));
        Assert.Equal(3, back.Items.OfType<MagnifierItem>().Single().Zoom);
        Assert.Equal(StampKind.Approved, back.Items.OfType<StampItem>().Single().Kind);
        Assert.Contains("\"type\": \"spotlight\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Items_of_unknown_kinds_are_left_out_and_counted()
    {
        const string json = """
            { "version": 2, "width": 100, "height": 80, "items": [
              { "type": "rectangle", "rect": { "x": 1, "y": 1, "width": 10, "height": 10 } },
              { "type": "hologram", "rect": { "x": 1, "y": 1, "width": 10, "height": 10 } },
              null,
              { "type": "stamp", "rect": { "x": 1, "y": 1, "width": 72, "height": 72 }, "kind": "rocket" },
              { "type": "step", "center": { "x": 5, "y": 5 }, "number": 1 }
            ],
            "frame": { "padding": 10, "watermarkCorner": "middle" } }
            """;

        var doc = AnnotationJson.Deserialize(json);

        Assert.Equal([typeof(RectangleItem), typeof(StepItem)], doc.Items.Select(i => i.GetType()));
        Assert.Equal(2, doc.SkippedItems); // the hologram and the rocket stamp; an empty entry hid nothing
        Assert.Null(doc.Frame); // a frame this build cannot read is dropped, not the whole document
    }

    [Theory]
    [InlineData("\"2\"")]
    [InlineData("2.5")]
    public void A_version_that_is_not_a_whole_number_is_a_format_error(string version)
    {
        var json = $$"""{ "version": {{version}}, "width": 1, "height": 1, "items": [] }""";

        Assert.Throws<JsonException>(() => AnnotationJson.Deserialize(json));
    }

    [Fact]
    public void A_watermark_keeps_the_text_as_typed_and_a_blank_one_is_dropped()
    {
        Assert.Equal("my ", new FrameStyle { Watermark = "my " }.Normalized().Watermark);
        Assert.Null(new FrameStyle { Watermark = "  " }.Normalized().Watermark);
    }

    [Fact]
    public void The_output_area_is_the_view_area_plus_the_frame_padding()
    {
        var doc = AnnotationDocument.ForImage(800, 600);
        doc.Crop = new PixelRect(100, 50, 400, 300);
        Assert.Equal(doc.ViewArea, doc.OutputArea);

        doc.Frame = new FrameStyle { Padding = 30 };
        Assert.Equal(new PixelRect(70, 20, 460, 360), doc.OutputArea);

        doc.Frame = new FrameStyle { Padding = 5000 }; // kept within the limit
        Assert.Equal(400 + (2 * FrameStyle.MaxPadding), doc.OutputArea.Width);
    }

    [Theory]
    [InlineData("#E81123", 0xE8, 0x11, 0x23, 0xFF)]
    [InlineData("ff000080", 0xFF, 0, 0, 0x80)]
    public void Colours_parse_and_format(string text, byte r, byte g, byte b, byte a)
    {
        var c = Rgba.Parse(text);

        Assert.Equal(new Rgba(r, g, b, a), c);
        Assert.Equal(text.StartsWith('#') ? text : "#" + text.ToUpperInvariant(), c.ToString());
    }

    [Fact]
    public void Clone_is_deep_and_gets_a_new_id()
    {
        var original = new StrokeItem { Points = [new(1, 1), new(2, 2)] };

        var copy = (StrokeItem)AnnotationJson.Clone(original);
        copy.Move(10, 0);

        Assert.NotEqual(original.Id, copy.Id);
        Assert.Equal(new PointD(1, 1), original.Points[0]);
        Assert.Equal(new PointD(11, 1), copy.Points[0]);
    }

    [Fact]
    public void Step_numbers_continue_after_the_highest()
    {
        var doc = SampleDocument();

        Assert.Equal(3, doc.NextStepNumber());
        Assert.Equal(1, AnnotationDocument.ForImage(10, 10).NextStepNumber());
    }

    [Fact]
    public void Undo_and_redo_walk_through_committed_snapshots()
    {
        var doc = AnnotationDocument.ForImage(100, 100);
        var history = new UndoHistory(doc);
        Assert.False(history.CanUndo);
        Assert.False(history.IsDirty);

        doc.Items.Add(new RectangleItem { Rect = new(1, 1, 10, 10) });
        history.Commit(doc);
        doc.Items[0].Move(5, 5);
        history.Commit(doc);
        history.Commit(doc); // unchanged: ignored

        Assert.True(history.IsDirty);
        Assert.Equal(new RectD(6, 6, 10, 10), ((RectangleItem)history.Current().Items[0]).Rect);

        var undone = history.Undo();
        Assert.Equal(new RectD(1, 1, 10, 10), ((RectangleItem)undone.Items[0]).Rect);
        Assert.Empty(history.Undo().Items);
        Assert.False(history.CanUndo);
        Assert.False(history.IsDirty);

        Assert.Single(history.Redo().Items);
        history.MarkSaved();
        Assert.False(history.IsDirty);

        // A new change after undo drops the redo branch.
        var current = history.Current();
        current.Items.Clear();
        history.Commit(current);
        Assert.False(history.CanRedo);
    }

    [Fact]
    public void Saved_state_that_falls_off_the_history_counts_as_unsaved()
    {
        var doc = AnnotationDocument.ForImage(10, 10);
        var history = new UndoHistory(doc);
        for (var i = 0; i < UndoHistory.MaxSnapshots + 5; i++)
        {
            doc.Width = 11 + i;
            history.Commit(doc);
        }

        while (history.CanUndo)
        {
            history.Undo();
        }

        Assert.True(history.IsDirty); // the oldest kept state is not what was saved
    }

    [Fact]
    public void Fast_blur_matches_the_shape_of_a_full_blur_and_bilinear_resize_interpolates()
    {
        var image = new PixelBuffer(120, 40);
        for (var y = 0; y < 40; y++)
        {
            for (var x = 0; x < 120; x++)
            {
                image.SetRgb(x, y, ((x / 2) + (y / 2)) % 2 == 0 ? 0x000000 : 0xFFFFFF);
            }
        }

        var fast = ImageFilters.FastBlur(image, 30);
        Assert.Equal(image.Size, fast.Size);
        Assert.InRange(fast.GetRgb(60, 20) & 0xFF, 0x60, 0xA0); // fine checkerboard averages to grey

        var tiny = new PixelBuffer(2, 1);
        tiny.SetRgb(0, 0, 0x000000);
        tiny.SetRgb(1, 0, 0xFFFFFF);
        var wide = ImageFilters.ResizeBilinear(tiny, 8, 1);
        Assert.Equal(0x000000, wide.GetRgb(0, 0));
        Assert.Equal(0xFFFFFF, wide.GetRgb(7, 0));
        Assert.InRange(wide.GetRgb(4, 0) & 0xFF, 0x40, 0xC0);
    }

    [Fact]
    public void Project_file_round_trips_image_bytes_and_document()
    {
        var folder = Path.Combine(Path.GetTempPath(), "grably-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "p" + ProjectFile.Extension);
        try
        {
            var image = new PixelBuffer(3, 2);
            image.SetRgb(1, 1, 0x123456);
            using var png = new MemoryStream();
            PngWriter.Write(image, png);
            var doc = SampleDocument();

            var info = new ProjectInfo(@"C:\Pictures\Grably\shot.png", new DateTime(2026, 11, 14, 12, 0, 0, DateTimeKind.Utc));
            ProjectFile.Save(path, png.ToArray(), doc, info);
            doc.Items.RemoveAt(0);
            ProjectFile.SaveDocument(path, doc);
            var (bytes, loaded, loadedInfo) = ProjectFile.Load(path);

            Assert.Equal(png.ToArray(), bytes);
            Assert.Equal(AnnotationJson.Serialize(doc), AnnotationJson.Serialize(loaded));
            Assert.Equal(info, loadedInfo);
            Assert.False(File.Exists(path + ".tmp"));

            var renamed = info with { ImagePath = @"C:\Pictures\Grably\renamed.png" };
            ProjectFile.SaveInfo(path, renamed);
            var (bytesAfter, docAfter, infoAfter) = ProjectFile.Load(path);
            Assert.Equal(renamed, infoAfter);
            Assert.Equal(png.ToArray(), bytesAfter);
            Assert.Equal(AnnotationJson.Serialize(doc), AnnotationJson.Serialize(docAfter));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Pixelate_makes_uniform_blocks_and_blur_smooths_edges()
    {
        var image = new PixelBuffer(8, 4);
        for (var x = 0; x < 8; x++)
        {
            for (var y = 0; y < 4; y++)
            {
                image.SetRgb(x, y, x < 4 ? 0x000000 : 0xFFFFFF);
            }
        }

        var pixelated = ImageFilters.Pixelate(image, 4);
        Assert.Equal(0x000000, pixelated.GetRgb(3, 3));
        Assert.Equal(0xFFFFFF, pixelated.GetRgb(4, 0));

        var shifted = ImageFilters.Pixelate(image.Crop(new PixelRect(2, 0, 4, 4)), 4); // half black, half white
        Assert.Equal(0x7F7F7F, shifted.GetRgb(0, 0));

        var blurred = ImageFilters.Blur(image, 2);
        var edge = blurred.GetRgb(3, 1) & 0xFF;
        Assert.InRange(edge, 1, 254); // the hard edge is now a gradient
        Assert.Equal(255, blurred.Pixels[3]); // alpha untouched for opaque input
        Assert.Equal(0x000000, image.GetRgb(3, 1)); // input not modified
    }
}
