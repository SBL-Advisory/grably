using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Grably.App.Library;
using Grably.Core.Library;

namespace Grably.App.ViewModels;

/// <summary>One tile in the library grid.</summary>
public sealed partial class LibraryItemViewModel(LibraryItem item) : ObservableObject
{
    private ImageSource? _thumbnail;
    private bool _thumbnailLoaded;

    public LibraryItem Item { get; } = item;

    public string Title => Item.Title;

    /// <summary>
    /// For the badge on video and sound tiles: "GIF", or the length of a recording or a sound ("2:14"); null for
    /// screenshots.
    /// </summary>
    public string? VideoBadge => Item.Kind switch
    {
        LibraryItemKind.Gif => "GIF",
        LibraryItemKind.Recording => Item.DurationMs is { } ms ? Length(TimeSpan.FromMilliseconds(ms)) : "Video",
        LibraryItemKind.Audio => Item.DurationMs is { } ms ? Length(TimeSpan.FromMilliseconds(ms)) : "Sound",
        _ => null,
    };

    /// <summary>The badge's icon name: a note for sound, a play button for video.</summary>
    public bool IsSound => Item.Kind == LibraryItemKind.Audio;

    /// <summary>An upload's link is kept on the item (a link badge on the tile, "Copy link" in its menu).</summary>
    public bool HasShareUrl => Item.ShareUrl is not null;

    private static string Length(TimeSpan duration) =>
        duration.TotalHours >= 1 ? duration.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : duration.ToString(@"m\:ss", CultureInfo.InvariantCulture);

    /// <summary>The file (or, for a project-only item, the project) is gone. Set by <see cref="SetFileState"/>.</summary>
    [ObservableProperty]
    public partial bool IsMissing { get; private set; }

    /// <summary>The annotations can be reopened (the project exists). Set by <see cref="SetFileState"/>.</summary>
    [ObservableProperty]
    public partial bool IsEditable { get; private set; }

    /// <summary>What the disk says, checked in the background because a network folder can be slow.</summary>
    public void SetFileState(bool missing, bool editable)
    {
        IsMissing = missing;
        IsEditable = editable;
    }

    /// <summary>"Today 15:30 · 1920 x 1080 · Code".</summary>
    public string Details => string.Join(" · ", new[] { When, Dimensions, LengthText, AppName }.Where(p => !string.IsNullOrEmpty(p)));

    // ----------------------------------------------------------------------------------- the list view's columns

    /// <summary>"Today 15:30", "Yesterday 09:12" or "21 Nov 2026".</summary>
    public string When
    {
        get
        {
            var local = Item.CreatedUtc.ToLocalTime();
            return local.Date == DateTime.Today ? $"Today {local:t}"
                : local.Date == DateTime.Today.AddDays(-1) ? $"Yesterday {local:t}"
                : local.ToString("d MMM yyyy", CultureInfo.CurrentCulture);
        }
    }

    public string TypeName => Item.Kind switch
    {
        LibraryItemKind.Recording => "Recording",
        LibraryItemKind.Gif => "GIF",
        LibraryItemKind.Audio => "Sound",
        _ => "Screenshot",
    };

    /// <summary>
    /// The app the capture came from as people know it ("Google Chrome"), or empty. Older items without a name take
    /// the one their app has in the sidebar (<see cref="SetApp"/>).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Details))]
    public partial string AppName { get; private set; } = item.SourceAppName ?? item.SourceApp ?? string.Empty;

    /// <summary>The app's icon, when one was saved.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAppIcon))]
    public partial ImageSource? AppIcon { get; private set; }

    public bool HasAppIcon => AppIcon is not null;

    /// <summary>Names the item's app as the sidebar does, and gives it the app's icon.</summary>
    public void SetApp(string? name, ImageSource? icon)
    {
        AppName = name ?? Item.SourceAppName ?? Item.SourceApp ?? string.Empty;
        AppIcon = icon;
    }

    /// <summary>"1920 × 1080", or empty when the size is not known.</summary>
    public string Dimensions => Item.Width > 0 ? $"{Item.Width} × {Item.Height}" : string.Empty;

    /// <summary>A recording's or GIF's length ("2:14"), or empty.</summary>
    public string LengthText => Item.DurationMs is { } ms ? Length(TimeSpan.FromMilliseconds(ms)) : string.Empty;

    /// <summary>"245 KB", "12.4 MB"; empty when the size is not known.</summary>
    public string FileSize => Item.Bytes > 0 ? FormatBytes(Item.Bytes) : string.Empty;

    internal static string FormatBytes(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} bytes"
            : size >= 100 || unit == 1 ? $"{size.ToString("0", CultureInfo.CurrentCulture)} {units[unit]}"
            : $"{size.ToString("0.#", CultureInfo.CurrentCulture)} {units[unit]}";
    }

    /// <summary>Loaded on first use, so only the tiles on screen read their thumbnail (the grid is virtualized).</summary>
    public ImageSource? Thumbnail
    {
        get
        {
            if (!_thumbnailLoaded)
            {
                _thumbnailLoaded = true;
                // A sound file is no picture: without its waveform it shows nothing.
                _thumbnail = Load(Item.ThumbnailPath) ?? (IsSound ? null : LoadSmall(Item.FilePath));
            }

            return _thumbnail;
        }
    }

    /// <summary>The image itself, decoded small: items found on disk by a library rebuild have no thumbnail.</summary>
    private static BitmapImage? LoadSmall(string? path)
    {
        if (path is null || !File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(path); // not a URI: file names may contain '#'
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = LibraryService.ThumbnailWidth;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or FileFormatException)
        {
            return null;
        }
    }

    private static BitmapImage? Load(string? path)
    {
        if (path is null || !File.Exists(path))
        {
            return null;
        }

        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad; // read now and release the file
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
