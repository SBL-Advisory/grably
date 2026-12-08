namespace Grably.Core.Annotations;

public enum WatermarkCorner
{
    BottomRight,
    BottomLeft,
    TopRight,
    TopLeft,
}

/// <summary>
/// Beautify: a background around the screenshot. The picture keeps its pixels; the frame adds padding on every side
/// with a colour or a two-colour gradient, rounds the picture's corners, can drop a soft shadow under it and can put
/// a small line of text (a watermark) in a corner of the padding. Immutable: change it with <c>with</c>.
/// </summary>
public sealed record FrameStyle
{
    public const int MaxPadding = 400;

    public const double MaxCornerRadius = 64;

    /// <summary>The space around the picture on every side, in image pixels.</summary>
    public int Padding { get; init; } = 64;

    public Rgba Background { get; init; } = new(0x24, 0x3E, 0x8A);

    /// <summary>The gradient's second colour (top left to bottom right), or null for a plain background.</summary>
    // Written even when null: null means a solid background, and leaving it out would bring the default gradient back.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.Never)]
    public Rgba? BackgroundEnd { get; init; } = new(0x5B, 0x8D, 0xEF);

    /// <summary>The picture's corner radius in image pixels.</summary>
    public double CornerRadius { get; init; } = 12;

    public bool Shadow { get; init; } = true;

    /// <summary>A short line of text in a corner of the padding, or null.</summary>
    public string? Watermark { get; init; }

    public WatermarkCorner WatermarkCorner { get; init; }

    /// <summary>
    /// Padding and radius within their limits, and no blank watermark. The watermark is otherwise kept as typed (the
    /// editor's box writes every keystroke, and trimming here would eat the space just typed); it is trimmed when drawn.
    /// </summary>
    public FrameStyle Normalized() => this with
    {
        Padding = Math.Clamp(Padding, 0, MaxPadding),
        CornerRadius = Math.Clamp(double.IsFinite(CornerRadius) ? CornerRadius : 0, 0, MaxCornerRadius),
        Watermark = string.IsNullOrWhiteSpace(Watermark) ? null : Watermark.ReplaceLineEndings(" "),
    };

    /// <summary>The backgrounds offered in the Beautify panel, in order.</summary>
    public static IReadOnlyList<(string Name, FrameStyle Style)> Presets { get; } =
    [
        ("Ocean", new FrameStyle()),
        ("Sunset", new FrameStyle { Background = new(0xF3, 0x81, 0x20), BackgroundEnd = new(0xE2, 0x3E, 0x6B) }),
        ("Mint", new FrameStyle { Background = new(0x2B, 0xB6, 0x8F), BackgroundEnd = new(0x9A, 0xE6, 0xB4) }),
        ("Grape", new FrameStyle { Background = new(0x6A, 0x3D, 0xE8), BackgroundEnd = new(0xC2, 0x6D, 0xEB) }),
        ("Paper", new FrameStyle { Background = new(0xF4, 0xF6, 0xFB), BackgroundEnd = null }),
        ("Night", new FrameStyle { Background = new(0x16, 0x22, 0x4F), BackgroundEnd = new(0x0B, 0x10, 0x24) }),
    ];
}
