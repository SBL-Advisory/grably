namespace Grably.Core.Text;

/// <summary>What "Capture text" and "Copy text" put on the clipboard and say, when an area has text, QR codes or both.</summary>
public static class TextAndCodes
{
    /// <summary>The longest link a notification shows in full; longer ones are cut with "...".</summary>
    public const int MaxShownLink = 200;

    /// <summary>
    /// The codes first, one per line (a code is usually what the user is after), then a blank line and the text.
    /// </summary>
    public static string ClipboardText(IReadOnlyList<QrCode> codes, string text)
    {
        ArgumentNullException.ThrowIfNull(codes);
        var parts = new List<string>();
        if (codes.Count > 0)
        {
            parts.Add(string.Join(Environment.NewLine, codes.Select(c => c.Text)));
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            parts.Add(text);
        }

        return string.Join(Environment.NewLine + Environment.NewLine, parts);
    }

    /// <summary>
    /// "Copied 3 lines of text", "QR code link copied: https://...", "Copied 2 QR codes and 4 lines of text". A link
    /// is shown so the user sees where it goes before opening it; Grably never opens it.
    /// </summary>
    public static string Summary(IReadOnlyList<QrCode> codes, int lines)
    {
        ArgumentNullException.ThrowIfNull(codes);
        var text = lines == 1 ? "1 line of text" : $"{lines} lines of text";
        if (codes.Count == 0)
        {
            return $"Copied {text}";
        }

        if (codes.Count == 1)
        {
            var code = codes[0];
            var what = code.IsWebLink ? $"QR code link copied: {Shown(code.Text.Trim())}" : "QR code text copied";
            return lines == 0 ? what : $"{what} (and {text})";
        }

        return lines == 0 ? $"Copied {codes.Count} QR codes" : $"Copied {codes.Count} QR codes and {text}";
    }

    private static string Shown(string link) => link.Length <= MaxShownLink ? link : link[..(MaxShownLink - 3)] + "...";
}
