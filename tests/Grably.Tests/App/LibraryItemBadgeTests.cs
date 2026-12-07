using Grably.App.ViewModels;
using Grably.Core.Library;

namespace Grably.Tests.App;

public class LibraryItemBadgeTests
{
    [Theory]
    [InlineData(LibraryItemKind.Screenshot, null, null)]
    [InlineData(LibraryItemKind.Recording, 134_000L, "2:14")]
    [InlineData(LibraryItemKind.Recording, 3_725_000L, "1:02:05")]
    [InlineData(LibraryItemKind.Recording, null, "Video")]
    [InlineData(LibraryItemKind.Gif, 9_000L, "GIF")]
    [InlineData(LibraryItemKind.Audio, 95_000L, "1:35")]
    [InlineData(LibraryItemKind.Audio, null, "Sound")]
    public void Video_and_sound_tiles_show_their_length_or_gif(LibraryItemKind kind, long? durationMs, string? badge) =>
        Assert.Equal(badge, new LibraryItemViewModel(new LibraryItem { Kind = kind, Title = "x", DurationMs = durationMs }).VideoBadge);

    [Fact]
    public void A_sound_says_so_and_has_no_size_or_picture_of_its_own()
    {
        var sound = new LibraryItemViewModel(new LibraryItem { Kind = LibraryItemKind.Audio, Title = "x", FilePath = @"C:\nowhere\x.m4a" });

        Assert.True(sound.IsSound);
        Assert.Equal("Sound", sound.TypeName);
        Assert.Equal("", sound.Dimensions);
        Assert.Null(sound.Thumbnail);
        Assert.False(new LibraryItemViewModel(new LibraryItem { Kind = LibraryItemKind.Recording, Title = "x" }).IsSound);
    }
}
