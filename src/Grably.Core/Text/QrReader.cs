using Grably.Core.Imaging;
using ZXing;
using ZXing.Common;

namespace Grably.Core.Text;

/// <summary>A QR code found in an image.</summary>
/// <param name="Text">What the code holds.</param>
public sealed record QrCode(string Text)
{
    /// <summary>The code holds one http or https address (and nothing else).</summary>
    public bool IsWebLink => Text.Trim() is var link
        && !link.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) // a line break would hide more text after the address
        && Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
}

/// <summary>
/// Finds every QR code in a capture with ZXing.Net: upright or turned, dark on light or light on dark, and small
/// ones (a code with 2-pixel modules is read after doubling the image). Images over <see cref="MaxPixels"/> are skipped.
/// </summary>
public static class QrReader
{
    /// <summary>Images this small or smaller are also tried at twice the size when nothing is found.</summary>
    private const int UpscaleBelow = 1600;

    /// <summary>Larger images (a long scrolling capture) are not searched: about 1 s and 0.5 GB at this size.</summary>
    public const long MaxPixels = 16_000_000;

    /// <summary>The codes in <paramref name="image"/>, each text once, in the order found.</summary>
    public static IReadOnlyList<QrCode> Read(PixelBuffer image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if ((long)image.Width * image.Height > MaxPixels)
        {
            return [];
        }

        var found = Decode(image.Pixels, image.Width, image.Height);
        if (found.Count == 0 && Math.Max(image.Width, image.Height) <= UpscaleBelow)
        {
            var doubled = Double(image);
            found = Decode(doubled, image.Width * 2, image.Height * 2);
        }

        return found;
    }

    private static List<QrCode> Decode(byte[] bgra, int width, int height)
    {
        var reader = new BarcodeReaderGeneric
        {
            AutoRotate = false, // the QR detector finds codes at any angle; turning the image only repeats the search
            Options = new DecodingOptions { TryHarder = true, TryInverted = true, PossibleFormats = [BarcodeFormat.QR_CODE] },
        };

        var source = new RGBLuminanceSource(bgra, width, height, RGBLuminanceSource.BitmapFormat.BGRA32);
        // DecodeMultiple ignores TryInverted: a light code on a dark page (dark mode) needs its own pass.
        var results = reader.DecodeMultiple(source) is { Length: > 0 } upright ? upright : reader.DecodeMultiple(source.invert()) ?? [];
        return results
            .Where(r => !string.IsNullOrEmpty(r.Text))
            .Select(r => r.Text)
            .Distinct(StringComparer.Ordinal)
            .Select(text => new QrCode(text))
            .ToList();
    }

    /// <summary>Each pixel becomes 2 x 2, so a code with very small modules has enough pixels per module.</summary>
    private static byte[] Double(PixelBuffer image)
    {
        var width = image.Width * 2;
        var result = new byte[width * image.Height * 2 * 4];
        var source = image.Pixels;
        for (var y = 0; y < image.Height; y++)
        {
            var row = y * image.Stride;
            var top = y * 2 * width * 4;
            var bottom = top + (width * 4);
            for (var x = 0; x < image.Width; x++)
            {
                var from = row + (x * 4);
                var to = x * 8;
                for (var c = 0; c < 4; c++)
                {
                    var value = source[from + c];
                    result[top + to + c] = value;
                    result[top + to + 4 + c] = value;
                    result[bottom + to + c] = value;
                    result[bottom + to + 4 + c] = value;
                }
            }
        }

        return result;
    }
}
