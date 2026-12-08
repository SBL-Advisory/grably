using Grably.App.ViewModels;
using Grably.Core.Library;

namespace Grably.Tests.App;

public class LibraryCombineTests
{
    private static LibraryItemViewModel Tile(LibraryItemKind kind, string title = "x") => new(new LibraryItem { Kind = kind, Title = title });

    [Fact]
    public void Combine_is_offered_for_two_or_more_screenshots_only()
    {
        Assert.False(LibraryViewModel.CanCombine([]));
        Assert.False(LibraryViewModel.CanCombine([Tile(LibraryItemKind.Screenshot)]));
        Assert.False(LibraryViewModel.CanCombine([Tile(LibraryItemKind.Screenshot), Tile(LibraryItemKind.Recording), Tile(LibraryItemKind.Gif)]));
        Assert.True(LibraryViewModel.CanCombine([Tile(LibraryItemKind.Screenshot), Tile(LibraryItemKind.Audio), Tile(LibraryItemKind.Screenshot)]));

        var gone = Tile(LibraryItemKind.Screenshot);
        gone.SetFileState(missing: true, editable: false);
        Assert.False(LibraryViewModel.CanCombine([Tile(LibraryItemKind.Screenshot), gone]));
    }

    [Fact]
    public void Pictures_are_combined_in_the_order_the_library_shows_them_not_the_order_they_were_clicked()
    {
        var (a, b, c, d) = (Tile(LibraryItemKind.Screenshot, "a"), Tile(LibraryItemKind.Screenshot, "b"), Tile(LibraryItemKind.Screenshot, "c"), Tile(LibraryItemKind.Screenshot, "d"));
        var stranger = Tile(LibraryItemKind.Screenshot, "gone");

        var ordered = LibraryViewModel.InListOrder([a, b, c, d], [d, stranger, a, c]);

        Assert.Equal(["a", "c", "d", "gone"], ordered.Select(i => i.Item.Title));
    }
}
