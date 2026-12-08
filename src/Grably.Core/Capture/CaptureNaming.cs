using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Grably.Core.Capture;

/// <summary>What a file name pattern can use.</summary>
/// <param name="App">The app captured or recorded (its name, else its process), or null for the desktop.</param>
/// <param name="Kind">What was made: region, window, screen, scrolling or recording.</param>
/// <param name="Number">The running number for <c>{n}</c>.</param>
public sealed record NameContext(DateTime Time, string? App, string Kind, int Width, int Height, int Number = 1);

/// <summary>
/// File names for captures. A pattern such as <c>{app}_{date}_{time}</c> names the file; the default gives
/// Grably_2026-11-14_15-30-05.png, as Grably always has. _2, _3... are added when a name is taken.
/// </summary>
public static partial class CaptureNaming
{
    public const string DefaultPattern = "Grably_{date}_{time}";

    /// <summary>The longest name a pattern may give (before _2 and the extension), so paths stay short enough.</summary>
    public const int MaxLength = 120;

    /// <summary>Every token, for the Settings help text.</summary>
    public const string Tokens = "{date} {time} {app} {kind} {width} {height} {n}";

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string BaseName(DateTime timestamp) => $"Grably_{timestamp:yyyy-MM-dd_HH-mm-ss}";

    /// <summary>True when the pattern uses the running number, so it must go up after each capture.</summary>
    public static bool UsesNumber(string? pattern) => pattern?.Contains("{n}", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// The file name (without extension) a pattern gives. Tokens are matched without regard to case; anything else is
    /// kept as written. Characters Windows does not allow in names are dropped, as are spaces and dots at the ends, and
    /// a reserved device name (CON, NUL...) gets an underscore. An empty result falls back to <see cref="BaseName"/>.
    /// </summary>
    public static string Format(string? pattern, NameContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return BaseName(context.Time);
        }

        var name = TokenPattern().Replace(pattern, match => match.Groups[1].Value.ToLowerInvariant() switch
        {
            "date" => context.Time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "time" => context.Time.ToString("HH-mm-ss", CultureInfo.InvariantCulture),
            "app" => string.IsNullOrWhiteSpace(context.App) ? "Desktop" : context.App.Trim(),
            "kind" => context.Kind,
            "width" => context.Width.ToString(CultureInfo.InvariantCulture),
            "height" => context.Height.ToString(CultureInfo.InvariantCulture),
            "n" => context.Number.ToString(CultureInfo.InvariantCulture),
            _ => match.Value,
        });

        name = Sanitize(name);
        return name.Length == 0 ? BaseName(context.Time) : name;
    }

    /// <summary>Makes text safe as a Windows file name; may return an empty string.</summary>
    public static string Sanitize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c >= 32 && c is not ('<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' or '{' or '}'))
            {
                builder.Append(c);
            }
        }

        var name = builder.ToString().Trim().TrimEnd('.').Trim();
        if (name.Length > MaxLength)
        {
            name = name[..MaxLength].TrimEnd('.', ' ');
        }

        var stem = name.Split('.')[0];
        return ReservedNames.Contains(stem.Trim()) ? "_" + name : name;
    }

    /// <param name="folder">Target folder.</param>
    /// <param name="timestamp">Capture time (local).</param>
    /// <param name="extension">Extension with or without the dot, e.g. "png".</param>
    /// <param name="exists">File existence check; defaults to <see cref="File.Exists"/>.</param>
    public static string UniquePath(string folder, DateTime timestamp, string extension, Func<string, bool>? exists = null) =>
        UniquePath(folder, BaseName(timestamp), extension, exists);

    /// <summary>
    /// <paramref name="folder"/>\<paramref name="name"/>.ext, or name_2, name_3... when taken. The name must already be
    /// safe (from <see cref="Format"/>).
    /// </summary>
    public static string UniquePath(string folder, string name, string extension, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        var ext = extension.StartsWith('.') ? extension : "." + extension;
        var path = Path.Combine(folder, name + ext);
        for (var n = 2; exists(path); n++)
        {
            path = Path.Combine(folder, $"{name}_{n}{ext}");
        }

        return path;
    }

    /// <summary>
    /// Where an export of <paramref name="source"/> goes: next to it, named Grably_..._edited.mp4, with _2, _3... when
    /// that name is taken.
    /// </summary>
    public static string ExportPath(string source, string extension, Func<string, bool>? exists = null)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(source))!;
        return UniquePath(folder, Path.GetFileNameWithoutExtension(source) + "_edited", extension, exists);
    }

    /// <summary>The word <c>{kind}</c> gives for a capture.</summary>
    public static string KindWord(CaptureKind kind) => kind switch
    {
        CaptureKind.Window => "window",
        CaptureKind.FullScreen => "screen",
        CaptureKind.Scrolling => "scrolling",
        _ => "region",
    };

    [GeneratedRegex(@"\{([A-Za-z]+)\}")]
    private static partial Regex TokenPattern();
}
