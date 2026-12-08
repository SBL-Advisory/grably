using System.Globalization;

namespace Grably.Core.Imaging;

/// <summary>How a picked colour is written when it is copied.</summary>
public enum ColourFormat
{
    /// <summary>#1A2B3C</summary>
    Hex,

    /// <summary>rgb(26, 43, 60)</summary>
    Rgb,

    /// <summary>hsl(210, 40%, 17%)</summary>
    Hsl,
}

/// <summary>Writes colours (0xRRGGBB) as text and keeps the list of recent colours.</summary>
public static class ColourFormats
{
    /// <summary>How many recent colours are kept.</summary>
    public const int RecentCount = 8;

    public static string Format(int rgb, ColourFormat format)
    {
        var r = (rgb >> 16) & 0xFF;
        var g = (rgb >> 8) & 0xFF;
        var b = rgb & 0xFF;
        return format switch
        {
            ColourFormat.Rgb => string.Create(CultureInfo.InvariantCulture, $"rgb({r}, {g}, {b})"),
            ColourFormat.Hsl => FormatHsl(r, g, b),
            _ => Hex(rgb),
        };
    }

    /// <summary>"#1A2B3C", the form recent colours are stored in.</summary>
    public static string Hex(int rgb) => "#" + (rgb & 0xFFFFFF).ToString("X6", CultureInfo.InvariantCulture);

    /// <summary>Reads "#1A2B3C" (or without the #); false for anything else.</summary>
    public static bool TryParseHex(string? text, out int rgb)
    {
        rgb = 0;
        var digits = text?.Trim().TrimStart('#');
        return digits is { Length: 6 }
            && int.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out rgb);
    }

    /// <summary>
    /// The recent colours with <paramref name="rgb"/> first: moved to the front when already there, and the list cut
    /// to <see cref="RecentCount"/>. Unreadable entries from a hand-edited file are dropped.
    /// </summary>
    public static List<string> Remember(IEnumerable<string>? recent, int rgb) => Clean([Hex(rgb), .. recent ?? []]);

    /// <summary>
    /// The recent colours as stored: "#RRGGBB", no repeats, at most <see cref="RecentCount"/>, unreadable entries
    /// (from a hand-edited file) dropped.
    /// </summary>
    public static List<string> Clean(IEnumerable<string>? recent)
    {
        var result = new List<string>();
        foreach (var entry in recent ?? [])
        {
            if (TryParseHex(entry, out var value) && Hex(value) is var normal && !result.Contains(normal))
            {
                result.Add(normal);
            }
        }

        return result.Take(RecentCount).ToList();
    }

    private static string FormatHsl(int r, int g, int b)
    {
        double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
        var max = Math.Max(rf, Math.Max(gf, bf));
        var min = Math.Min(rf, Math.Min(gf, bf));
        var lightness = (max + min) / 2;
        double hue = 0, saturation = 0;
        var delta = max - min;
        if (delta > 0)
        {
            saturation = delta / (1 - Math.Abs((2 * lightness) - 1));
            hue = max == rf ? 60 * (((gf - bf) / delta) % 6)
                : max == gf ? 60 * (((bf - rf) / delta) + 2)
                : 60 * (((rf - gf) / delta) + 4);
            if (hue < 0)
            {
                hue += 360;
            }
        }

        var h = (int)Math.Round(hue) % 360;
        var s = (int)Math.Round(saturation * 100);
        var l = (int)Math.Round(lightness * 100);
        return string.Create(CultureInfo.InvariantCulture, $"hsl({h}, {s}%, {l}%)");
    }
}
