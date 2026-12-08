using Grably.Core.Imaging;
using Grably.Core.Text;
using ZXing;
using ZXing.QrCode;

namespace Grably.Tests.Core;

public sealed class QrReaderTests
{
    /// <summary>A light grey "screen" with codes drawn on it, as a capture would contain them.</summary>
    internal static PixelBuffer Canvas(int width, int height, int background = 0xF4F6FB)
    {
        var canvas = new PixelBuffer(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                canvas.SetRgb(x, y, background);
            }
        }

        return canvas;
    }

    /// <summary>Draws a QR code holding <paramref name="text"/> with modules of <paramref name="module"/> pixels.</summary>
    /// <param name="degrees">Turned about its centre by this angle.</param>
    internal static void Draw(PixelBuffer canvas, string text, int left, int top, int module, double degrees = 0, bool inverted = false)
    {
        var matrix = new QRCodeWriter().encode(text, BarcodeFormat.QR_CODE, 0, 0); // one pixel per module, no margin
        var quiet = 4 * module;
        var size = (matrix.Width * module) + (2 * quiet);
        var (dark, light) = inverted ? (0xF0F0F0, 0x101010) : (0x101010, 0xFFFFFF);
        var centre = size / 2.0;
        var (sin, cos) = Math.SinCos(-degrees * Math.PI / 180);
        var reach = (int)Math.Ceiling(size * 0.75);
        for (var dy = -reach; dy < reach; dy++)
        {
            for (var dx = -reach; dx < reach; dx++)
            {
                // Where this canvas pixel comes from in the upright code (nearest neighbour).
                var sx = (dx * cos) - (dy * sin) + centre;
                var sy = (dx * sin) + (dy * cos) + centre;
                if (sx < 0 || sy < 0 || sx >= size || sy >= size)
                {
                    continue;
                }

                var mx = ((int)sx - quiet) / module;
                var my = ((int)sy - quiet) / module;
                var inCode = (int)sx >= quiet && (int)sy >= quiet && mx < matrix.Width && my < matrix.Height;
                var x = left + (int)centre + dx;
                var y = top + (int)centre + dy;
                if (x >= 0 && y >= 0 && x < canvas.Width && y < canvas.Height)
                {
                    canvas.SetRgb(x, y, inCode && matrix[mx, my] ? dark : light);
                }
            }
        }
    }

    [Fact]
    public void A_plain_code_is_read()
    {
        var canvas = Canvas(400, 300);
        Draw(canvas, "https://grably.example/start?ref=qr", 100, 50, module: 5);

        Assert.Equal([new QrCode("https://grably.example/start?ref=qr")], QrReader.Read(canvas));
    }

    [Fact]
    public void A_small_code_with_two_pixel_modules_is_read()
    {
        var canvas = Canvas(300, 200);
        Draw(canvas, "WIFI:T:WPA;S:Grably;P:not-a-real-password;;", 40, 40, module: 2);

        Assert.Equal("WIFI:T:WPA;S:Grably;P:not-a-real-password;;", Assert.Single(QrReader.Read(canvas)).Text);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(25)]
    public void A_turned_code_is_read(double degrees)
    {
        var canvas = Canvas(500, 500);
        Draw(canvas, "turned code", 120, 120, module: 6, degrees);

        Assert.Equal("turned code", Assert.Single(QrReader.Read(canvas)).Text);
    }

    [Fact]
    public void A_light_code_on_a_dark_screen_is_read()
    {
        var canvas = Canvas(400, 300, background: 0x101010);
        Draw(canvas, "dark mode", 100, 50, module: 5, inverted: true);

        Assert.Equal("dark mode", Assert.Single(QrReader.Read(canvas)).Text);
    }

    [Fact]
    public void Two_codes_in_one_capture_are_both_read_once()
    {
        var canvas = Canvas(900, 400);
        Draw(canvas, "first", 40, 60, module: 6);
        Draw(canvas, "second", 500, 60, module: 6);

        Assert.Equal(["first", "second"], QrReader.Read(canvas).Select(c => c.Text).Order());
    }

    [Fact]
    public void An_image_without_a_code_has_none() => Assert.Empty(QrReader.Read(Canvas(640, 480)));

    [Theory]
    [InlineData("https://example.com/a?b=c", true)]
    [InlineData("  http://example.com  ", true)]
    [InlineData("example.com", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("mailto:someone@example.com", false)]
    [InlineData("https://example.com see this", false)]
    [InlineData("https://example.com\nmore text", false)]
    [InlineData("https://example.com\tx", false)]
    public void Only_http_addresses_are_links(string text, bool link) => Assert.Equal(link, new QrCode(text).IsWebLink);
}
