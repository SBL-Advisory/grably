using Grably.Core.Annotations;
using Grably.Core.Geometry;

namespace Grably.Tests.Core;

public class AnnotationEditorTests
{
    private static AnnotationEditor NewEditor() => new(AnnotationDocument.ForImage(800, 600));

    private static void Drag(AnnotationEditor editor, PointD from, PointD to, EditModifiers modifiers = EditModifiers.None)
    {
        editor.Press(from, modifiers);
        editor.Move(new((from.X + to.X) / 2, (from.Y + to.Y) / 2), modifiers);
        editor.Release(to, modifiers);
    }

    [Theory]
    [InlineData(EditorTool.Rectangle, typeof(RectangleItem))]
    [InlineData(EditorTool.Ellipse, typeof(EllipseItem))]
    [InlineData(EditorTool.Blur, typeof(RedactItem))]
    [InlineData(EditorTool.Pixelate, typeof(RedactItem))]
    public void Shape_tools_create_their_item_from_a_drag(EditorTool tool, Type expected)
    {
        var editor = NewEditor();
        editor.Tool = tool;

        Drag(editor, new(100, 100), new(40, 160));

        var item = Assert.Single(editor.Document.Items);
        Assert.IsType(expected, item);
        Assert.Equal(new RectD(40, 100, 60, 60), ((IRectItem)item).Rect);
        Assert.Same(item, editor.Selected);
        Assert.True(editor.History.CanUndo);
    }

    [Fact]
    public void Arrow_tool_creates_an_arrow_and_shift_snaps_its_angle()
    {
        var editor = NewEditor();

        Drag(editor, new(0, 0), new(100, 95), EditModifiers.Shift);

        var arrow = Assert.IsType<LineItem>(Assert.Single(editor.Document.Items));
        Assert.Equal(ArrowHeads.End, arrow.Heads);
        Assert.Equal(arrow.End.X, arrow.End.Y, 6);
    }

    [Fact]
    public void A_click_with_a_shape_tool_creates_nothing()
    {
        var editor = NewEditor();
        editor.Tool = EditorTool.Rectangle;

        editor.Press(new(50, 50));
        editor.Release(new(51, 51));

        Assert.Empty(editor.Document.Items);
        Assert.False(editor.History.CanUndo);
    }

    [Fact]
    public void Pen_collects_points_and_shift_makes_a_straight_highlight()
    {
        var editor = NewEditor();
        editor.Tool = EditorTool.Pen;
        editor.Press(new(0, 0));
        editor.Move(new(5, 5));
        editor.Move(new(5.5, 5)); // under one pixel: skipped
        editor.Move(new(10, 0));
        editor.Release(new(10, 0));
        Assert.Equal(3, ((StrokeItem)editor.Document.Items[0]).Points.Count);

        editor.Tool = EditorTool.Highlighter;
        editor.Press(new(0, 100), EditModifiers.Shift);
        editor.Move(new(50, 120), EditModifiers.Shift);
        editor.Release(new(200, 101), EditModifiers.Shift);
        var highlight = (StrokeItem)editor.Document.Items[1];
        Assert.Equal(StrokeKind.Highlighter, highlight.Kind);
        Assert.Equal([new PointD(0, 100), new PointD(200, 101)], highlight.Points);
        Assert.Equal(18, highlight.Style.Thickness);
    }

    [Fact]
    public void Step_tool_numbers_badges_in_order()
    {
        var editor = NewEditor();
        editor.Tool = EditorTool.Step;

        editor.Press(new(10, 10));
        editor.Release(new(10, 10));
        editor.Press(new(60, 10));
        editor.Release(new(60, 10));

        Assert.Equal([1, 2], editor.Document.Items.Cast<StepItem>().Select(s => s.Number));
    }

    [Fact]
    public void Text_tool_opens_a_text_box_and_empty_text_is_dropped()
    {
        var editor = NewEditor();
        editor.Tool = EditorTool.Text;
        TextItem? requested = null;
        editor.TextEditRequested += (_, t) => requested = t;

        editor.Press(new(30, 40));
        Assert.NotNull(requested);
        Assert.Same(requested, editor.EditingText);
        editor.SetText(requested, "Hello\r\nworld");

        Assert.Equal("Hello\nworld", ((TextItem)Assert.Single(editor.Document.Items)).Text);
        Assert.Null(editor.EditingText);

        editor.Press(new(300, 300));
        editor.SetText(requested = editor.EditingText!, "  ");
        Assert.Single(editor.Document.Items);
    }

    [Fact]
    public void Clicking_existing_text_with_the_text_tool_edits_it()
    {
        var editor = NewEditor();
        editor.Tool = EditorTool.Text;
        editor.Press(new(30, 40));
        editor.SetText(editor.EditingText!, "Note");

        TextItem? requested = null;
        editor.TextEditRequested += (_, t) => requested = t;
        editor.Press(new(35, 45));

        Assert.Same(editor.Document.Items[0], requested);
        Assert.Single(editor.Document.Items);
    }

    [Fact]
    public void Select_tool_picks_moves_and_resizes()
    {
        var editor = NewEditor();
        editor.Tool = EditorTool.Rectangle;
        Drag(editor, new(100, 100), new(200, 150));
        editor.Tool = EditorTool.Select;
        editor.Select(null);

        Drag(editor, new(100, 125), new(110, 135)); // on the left edge: pick and move
        var rect = (RectangleItem)editor.Document.Items[0];
        Assert.Same(rect, editor.Selected);
        Assert.Equal(new RectD(110, 110, 100, 50), rect.Rect);

        Drag(editor, new(210, 160), new(260, 200)); // bottom-right handle
        Assert.Equal(new RectD(110, 110, 150, 90), rect.Rect);

        editor.Press(new(600, 500)); // empty space deselects
        editor.Release(new(600, 500));
        Assert.Null(editor.Selected);
    }

    [Fact]
    public void Handles_of_the_selection_work_with_any_tool()
    {
        var editor = NewEditor();
        Drag(editor, new(0, 0), new(100, 0)); // arrow, selected

        Drag(editor, new(100, 0), new(100, 80)); // drag its end handle, still with the arrow tool

        var arrow = Assert.IsType<LineItem>(Assert.Single(editor.Document.Items));
        Assert.Equal(new PointD(100, 80), arrow.End);
    }

    [Fact]
    public void Crop_tool_sets_a_crop_and_reset_removes_it()
    {
        var editor = NewEditor();
        editor.Tool = EditorTool.Crop;
        Assert.Equal(new PixelRect(0, 0, 800, 600), editor.CropDraft);

        Drag(editor, new(400, 300), new(500, 350)); // inside the full-image draft: not a handle, starts a new crop
        Assert.Equal(new PixelRect(400, 300, 100, 50), editor.Document.Crop);

        Drag(editor, new(500, 350), new(600, 400)); // bottom-right handle of the crop
        Assert.Equal(new PixelRect(400, 300, 200, 100), editor.Document.Crop);

        editor.ResetCrop();
        Assert.Null(editor.Document.Crop);
        editor.Undo();
        Assert.Equal(new PixelRect(400, 300, 200, 100), editor.Document.Crop);
    }

    [Fact]
    public void Reorder_duplicate_paste_and_delete()
    {
        var editor = NewEditor();
        editor.Tool = EditorTool.Step;
        editor.Press(new(10, 10));
        editor.Release(new(10, 10));
        editor.Tool = EditorTool.Rectangle;
        Drag(editor, new(0, 0), new(50, 50));
        var rect = editor.Selected!;

        editor.Reorder(-1);
        Assert.Same(rect, editor.Document.Items[0]);
        editor.Reorder(+1, toEnd: true);
        Assert.Same(rect, editor.Document.Items[^1]);

        editor.Select(editor.Document.Items[0]); // the step
        editor.DuplicateSelected();
        var copy = Assert.IsType<StepItem>(editor.Selected);
        Assert.Equal(2, copy.Number);
        Assert.Equal(new PointD(22, 22), copy.Center);

        editor.DeleteSelected();
        Assert.Equal(2, editor.Document.Items.Count);
        Assert.Null(editor.Selected);
    }

    [Fact]
    public void Style_changes_apply_to_the_selection_and_are_remembered_for_the_tool()
    {
        var editor = NewEditor();
        editor.Tool = EditorTool.Rectangle;
        Drag(editor, new(0, 0), new(50, 50));

        for (var t = 5; t <= 9; t++)
        {
            editor.ApplyStyle(s => s with { Thickness = t }, "thickness"); // a slider drag
        }

        Assert.Equal(9, editor.Selected!.Style.Thickness);
        editor.Undo(); // the whole drag is one step
        Assert.Equal(4, ((RectangleItem)editor.Document.Items[0]).Style.Thickness);

        editor.Select(null);
        Drag(editor, new(100, 100), new(150, 150));
        Assert.Equal(9, editor.Selected!.Style.Thickness); // the tool remembers the last style
    }

    [Fact]
    public void Pasted_items_get_their_own_identity()
    {
        var editor = NewEditor();
        Drag(editor, new(0, 0), new(100, 0));
        var original = editor.Selected!;

        editor.Paste(AnnotationJson.DeserializeItem(AnnotationJson.Serialize(original))); // same id, as from the clipboard

        Assert.NotEqual(original.Id, editor.Selected!.Id);
        Assert.Equal(2, editor.Document.Items.Select(i => i.Id).Distinct().Count());
    }

    [Fact]
    public void Clearing_an_existing_text_is_an_undoable_change()
    {
        var editor = NewEditor();
        editor.Tool = EditorTool.Text;
        editor.Press(new(30, 40));
        editor.SetText(editor.EditingText!, "Keep me");
        editor.History.MarkSaved();

        editor.DoubleClick(new(35, 45));
        editor.SetText(editor.EditingText!, string.Empty);

        Assert.Empty(editor.Document.Items);
        Assert.True(editor.History.IsDirty);
        editor.Undo();
        Assert.Equal("Keep me", ((TextItem)Assert.Single(editor.Document.Items)).Text);
    }

    [Fact]
    public void A_style_change_while_typing_first_commits_the_text_box()
    {
        var editor = NewEditor();
        editor.TextEditEnding += (_, _) => editor.SetText(editor.EditingText!, "typed"); // what the window does
        editor.Tool = EditorTool.Text;
        editor.Press(new(30, 40));

        editor.ApplyStyle(s => s with { Stroke = new Rgba(0, 0, 255) }, "color");

        var text = (TextItem)Assert.Single(editor.Document.Items);
        Assert.Equal("typed", text.Text);
        Assert.Equal(new Rgba(0, 0, 255), text.Style.Stroke);
        editor.Undo(); // undoes the colour only
        Assert.Equal("typed", ((TextItem)Assert.Single(editor.Document.Items)).Text);
    }

    [Fact]
    public void Without_a_text_box_an_unfinished_empty_text_is_dropped_not_committed()
    {
        var editor = NewEditor();
        editor.Tool = EditorTool.Text;
        editor.Press(new(30, 40));

        editor.ApplyStyle(s => s with { Thickness = 9 }, "thickness");

        Assert.Empty(editor.Document.Items);
        Assert.Null(editor.EditingText);
        Assert.False(editor.History.CanUndo);
    }

    [Fact]
    public void An_abandoned_gesture_ends_where_the_pointer_got_to()
    {
        var editor = NewEditor();
        editor.Tool = EditorTool.Rectangle;
        editor.Press(new(10, 10));
        editor.Move(new(80, 60));
        Assert.True(editor.IsGestureActive);

        editor.EndGesture(); // mouse capture lost

        Assert.False(editor.IsGestureActive);
        Assert.Equal(new RectD(10, 10, 70, 50), ((RectangleItem)Assert.Single(editor.Document.Items)).Rect);
        Assert.True(editor.History.IsDirty);
    }

    [Fact]
    public void Undo_and_redo_keep_the_selection_when_the_item_still_exists()
    {
        var editor = NewEditor();
        editor.Tool = EditorTool.Ellipse;
        Drag(editor, new(0, 0), new(50, 50));
        var id = editor.Selected!.Id;
        editor.Nudge(10, 0);
        editor.Nudge(10, 0); // merged with the previous nudge

        editor.Undo();
        Assert.Equal(id, editor.Selected?.Id);
        Assert.Equal(0, ((EllipseItem)editor.Document.Items[0]).Rect.X);

        editor.Undo();
        Assert.Empty(editor.Document.Items);
        Assert.Null(editor.Selected);

        editor.Redo();
        Assert.Single(editor.Document.Items);
    }

    [Fact]
    public void A_click_with_the_stamp_tool_places_a_stamp_of_its_own_size()
    {
        var editor = NewEditor();
        editor.Tool = EditorTool.Stamp;
        editor.SetStampKind(StampKind.Approved);

        editor.Press(new(400, 300), EditModifiers.None);
        editor.Release(new(400, 300), EditModifiers.None);

        var stamp = Assert.IsType<StampItem>(Assert.Single(editor.Document.Items));
        Assert.Equal(StampKind.Approved, stamp.Kind);
        Assert.Equal(new RectD(280, 258, 240, 84), stamp.Rect); // centred on the click
    }

    [Fact]
    public void A_magnifier_is_always_round()
    {
        var editor = NewEditor();
        editor.Tool = EditorTool.Magnifier;
        editor.SetMagnifierZoom(3);

        Drag(editor, new(100, 100), new(300, 160));

        var lens = Assert.IsType<MagnifierItem>(Assert.Single(editor.Document.Items));
        Assert.Equal(lens.Rect.Width, lens.Rect.Height);
        Assert.Equal(3, lens.Zoom);
    }

    [Fact]
    public void Choosing_a_stamp_changes_the_selected_one_in_one_undo_step()
    {
        var editor = NewEditor();
        editor.Tool = EditorTool.Stamp;
        Drag(editor, new(100, 100), new(200, 200));
        var stamp = Assert.IsType<StampItem>(editor.Selected);
        var before = stamp.Kind;

        editor.SetStampKind(StampKind.Heart);
        Assert.Equal(StampKind.Heart, ((StampItem)editor.Document.Items[0]).Kind);

        editor.Undo();
        Assert.Equal(before, ((StampItem)editor.Document.Items[0]).Kind);
    }

    [Fact]
    public void Changes_to_one_part_of_the_frame_merge_into_one_undo_step()
    {
        var editor = NewEditor();

        editor.SetFrame(new FrameStyle(), "on");
        editor.SetFrame(new FrameStyle { Padding = 10 }, "padding");
        editor.SetFrame(new FrameStyle { Padding = 20 }, "padding");
        editor.SetFrame(new FrameStyle { Padding = 30 }, "padding"); // one slider drag
        Assert.Equal(30, editor.Document.Frame?.Padding);

        editor.Undo();
        Assert.Equal(new FrameStyle().Padding, editor.Document.Frame?.Padding);
        editor.Undo();
        Assert.Null(editor.Document.Frame);
        Assert.False(editor.History.CanUndo);
    }

    [Fact]
    public void Replacing_items_with_one_key_is_one_undo_step()
    {
        var editor = NewEditor();
        var first = new[] { new RedactItem { Rect = new(1, 1, 10, 10) }, new RedactItem { Rect = new(20, 1, 10, 10) } };

        editor.ReplaceItems([], first, "smart:1");
        editor.ReplaceItems([first[1].Id], [], "smart:1"); // a kind switched off
        Assert.Equal([first[0].Id], editor.Document.Items.Select(i => i.Id));

        editor.Undo();
        Assert.Empty(editor.Document.Items);
        Assert.False(editor.History.CanUndo);
    }

    [Fact]
    public void A_clicked_stamp_fits_a_small_picture()
    {
        var editor = new AnnotationEditor(AnnotationDocument.ForImage(200, 100));
        editor.Tool = EditorTool.Stamp;
        editor.SetStampKind(StampKind.Approved);

        editor.Press(new(100, 50), EditModifiers.None);
        editor.Release(new(100, 50), EditModifiers.None);

        var stamp = Assert.IsType<StampItem>(Assert.Single(editor.Document.Items));
        Assert.True(stamp.Rect.Width <= 50.001, $"stamp was {stamp.Rect.Width} wide");
        Assert.Equal(240.0 / 84, stamp.Rect.Width / stamp.Rect.Height, 3);
    }

    [Fact]
    public void A_lens_stays_round_when_a_side_handle_is_dragged()
    {
        var lens = new MagnifierItem { Rect = new(100, 100, 100, 100) };
        var original = (MagnifierItem)AnnotationJson.Clone(lens);

        AnnotationGeometry.Drag(lens, original, Handle.Right, new(200, 150), new(260, 150), constrain: false);

        Assert.Equal(new RectD(100, 70, 160, 160), lens.Rect);
    }

    [Fact]
    public void Items_inside_a_spotlight_stay_clickable()
    {
        var arrow = new LineItem { Start = new(120, 150), End = new(180, 150) };
        var spotlight = new SpotlightItem { Rect = new(100, 100, 100, 100) };

        Assert.Same(arrow, AnnotationGeometry.TopmostAt([arrow, spotlight], new(150, 150), 4));
        Assert.Same(spotlight, AnnotationGeometry.TopmostAt([arrow, spotlight], new(100, 130), 4)); // its edge
    }
}