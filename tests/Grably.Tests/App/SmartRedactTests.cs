using Grably.App.Editor;
using Grably.Core.Annotations;
using Grably.Core.Text;

namespace Grably.Tests.App;

/// <summary>The editor's Smart redact bar: what it adds, its switches and its single undo step.</summary>
public class SmartRedactTests
{
    private static readonly SensitiveMatch[] Found =
    [
        new(SensitiveKind.Email, new RectD(10, 10, 100, 14)),
        new(SensitiveKind.Email, new RectD(10, 40, 80, 14)),
        new(SensitiveKind.CardNumber, new RectD(10, 70, 160, 14)),
    ];

    [Fact]
    public void Everything_found_is_hidden_and_a_kind_can_be_switched_off() => StaRunner.Run(() =>
    {
        var editor = new AnnotationEditor(AnnotationDocument.ForImage(400, 300));
        var model = new EditorViewModel(editor);

        model.StartSmartRedact(Found);

        var redactions = editor.Document.Items.OfType<RedactItem>().ToList();
        Assert.Equal(3, redactions.Count);
        Assert.All(redactions, r => Assert.Equal(RedactMode.Pixelate, r.Mode));
        Assert.Equal(new RectD(7, 7, 106, 20), redactions[0].Rect); // a little margin round the words
        Assert.Equal(20, redactions[0].Strength); // blocks as tall as the text and its margin
        Assert.Equal(["Email addresses (2)", "Card numbers (1)"], model.SmartRedactKinds.Select(k => k.Label));

        model.SmartRedactKinds[0].IsOn = false;
        Assert.Single(editor.Document.Items);

        model.SmartRedactModeIndex = 1;
        Assert.Equal(RedactMode.Blur, Assert.IsType<RedactItem>(Assert.Single(editor.Document.Items)).Mode);

        editor.Undo(); // the whole run is one step, and the bar closes
        Assert.Empty(editor.Document.Items);
        Assert.False(editor.History.CanUndo);
        Assert.False(model.ShowSmartRedact);
    });

    [Fact]
    public void A_deleted_or_moved_redaction_stays_as_the_user_left_it() => StaRunner.Run(() =>
    {
        var editor = new AnnotationEditor(AnnotationDocument.ForImage(400, 300));
        var model = new EditorViewModel(editor);
        model.StartSmartRedact(Found);
        var items = editor.Document.Items.OfType<RedactItem>().ToList();

        editor.Select(items[0]);
        editor.DeleteSelected(); // a false find
        editor.Select(items[2]);
        editor.Nudge(50, 0);

        model.SmartRedactModeIndex = 1;

        Assert.Equal([items[1].Id, items[2].Id], editor.Document.Items.Select(i => i.Id));
        Assert.Equal(60 - 3, ((RedactItem)editor.Document.Items[1]).Rect.X);
        Assert.All(editor.Document.Items.OfType<RedactItem>(), r => Assert.Equal(RedactMode.Blur, r.Mode));

        model.SmartRedactKinds[0].IsOn = false;
        model.SmartRedactKinds[0].IsOn = true;
        Assert.Equal(2, editor.Document.Items.Count); // the deleted one does not come back
    });

    [Fact]
    public void Running_it_again_replaces_the_first_run() => StaRunner.Run(() =>
    {
        var editor = new AnnotationEditor(AnnotationDocument.ForImage(400, 300));
        var model = new EditorViewModel(editor);
        model.StartSmartRedact(Found);

        model.StartSmartRedact([Found[2]]);

        Assert.Single(editor.Document.Items);
        Assert.Equal(["Card numbers (1)"], model.SmartRedactKinds.Select(k => k.Label));
    });

    [Fact]
    public void Nothing_found_changes_nothing_and_says_so() => StaRunner.Run(() =>
    {
        var editor = new AnnotationEditor(AnnotationDocument.ForImage(400, 300));
        var model = new EditorViewModel(editor);

        model.StartSmartRedact([]);

        Assert.Empty(editor.Document.Items);
        Assert.False(editor.History.CanUndo);
        Assert.True(model.ShowSmartRedact);
        Assert.StartsWith("Nothing found", model.SmartRedactMessage, StringComparison.Ordinal);
    });

    [Fact]
    public void After_the_bar_closes_its_switches_change_nothing() => StaRunner.Run(() =>
    {
        var editor = new AnnotationEditor(AnnotationDocument.ForImage(400, 300));
        var model = new EditorViewModel(editor);
        model.StartSmartRedact(Found);

        model.EndSmartRedact();
        model.SmartRedactKinds[0].IsOn = false;

        Assert.Equal(3, editor.Document.Items.Count);
    });
}