namespace Grably.Core.Library;

public enum LibraryItemKind
{
    Screenshot,
    Recording,
    Gif,

    /// <summary>A recording's sound only (M4A). An older Grably lists these as screenshots.</summary>
    Audio,
}

/// <summary>
/// One entry in the capture library. At least one of <see cref="FilePath"/> and <see cref="ProjectPath"/> is set:
/// a capture has its image file (and a project once annotated); annotations kept at sign-out for an image Grably
/// may not overwrite have only the project.
/// </summary>
public sealed record LibraryItem
{
    public long Id { get; init; }

    public LibraryItemKind Kind { get; init; }

    /// <summary>The image or video file the user sees.</summary>
    public string? FilePath { get; init; }

    /// <summary>The .grably project that keeps the annotations editable.</summary>
    public string? ProjectPath { get; init; }

    public string? ThumbnailPath { get; init; }

    public string Title { get; init; } = string.Empty;

    /// <summary>Process name of the app the capture came from.</summary>
    public string? SourceApp { get; init; }

    /// <summary>The app's name as people know it ("Google Chrome" for chrome); null for older captures.</summary>
    public string? SourceAppName { get; init; }

    /// <summary>Title of the window the capture came from.</summary>
    public string? SourceTitle { get; init; }

    public DateTime CreatedUtc { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    public long? DurationMs { get; init; }

    public long Bytes { get; init; }

    /// <summary>Text recognised in the image (M5), for search.</summary>
    public string? OcrText { get; init; }

    /// <summary>The link the last upload gave, shown as a badge and copied again from the menu.</summary>
    public string? ShareUrl { get; init; }

    /// <summary>What was said in a recording, from its captions, for search. Never logged.</summary>
    public string? Transcript { get; init; }
}

/// <summary>What the library lists by.</summary>
public enum LibrarySort
{
    /// <summary>When the item was captured.</summary>
    Date,
    Name,

    /// <summary>File size.</summary>
    Size,

    /// <summary>Screenshot, recording or GIF.</summary>
    Type,

    /// <summary>The app the capture came from, by its name; items without one come last.</summary>
    App,

    /// <summary>A recording's length; items without one come last.</summary>
    Length,
}

/// <summary>
/// What the library shows: optionally filtered by kind, search text and source app, newest first unless
/// <see cref="Sort"/> says otherwise.
/// </summary>
public sealed record LibraryQuery(string? Text = null, LibraryItemKind? Kind = null, int Limit = 1000, int Offset = 0)
{
    /// <summary>Only items from this app (compared without case).</summary>
    public string? SourceApp { get; init; }

    /// <summary>Only items with no source app (a whole screen, or a file found on disk). Ignored when <see cref="SourceApp"/> is set.</summary>
    public bool NoSourceApp { get; init; }

    public LibrarySort Sort { get; init; } = LibrarySort.Date;

    public bool Descending { get; init; } = true;
}

/// <summary>How many items came from one app; <see cref="App"/> is null for the items with no app.</summary>
/// <param name="DisplayName">The app's name on its newest item that has one ("Google Chrome"), or null.</param>
public sealed record LibraryAppCount(string? App, int Count, string? DisplayName = null)
{
    /// <summary>What to call the app: its name when known, else its process name.</summary>
    public string? Label => DisplayName ?? App;
}
