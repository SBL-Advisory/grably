using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Grably.App.Imaging;
using Grably.Core.Imaging;
using Grably.Core.Text;
using ZXing;
using ZXing.QrCode;

namespace Grably.DevCli;

/// <summary>
/// grably-dev qr: reads the QR codes in an image as Capture text does; --selftest draws codes as a web page would show
/// them (smoothly scaled, turned, dark mode, small, two at once, beside text) and checks each is read back.
/// </summary>
internal static class QrCommands
{
    private sealed record Look(string Name, string[] Texts, double Module, double Degrees, bool Dark, bool Smooth);

    private static readonly Look[] Looks =
    [
        new("plain, 4 px modules", ["https://grably.example/start?ref=qr"], 4, 0, false, false),
        new("scaled smoothly to 2.5 px modules", ["https://grably.example/scaled"], 2.5, 0, false, true),
        new("small, 2 px modules", ["WIFI:T:WPA;S:Grably;P:not-a-real-password;;"], 2, 0, false, false),
        new("turned 15 degrees", ["turned 15"], 4, 15, false, true),
        new("turned 90 degrees", ["turned 90"], 4, 90, false, false),
        new("light on a dark theme", ["dark mode"], 4, 0, true, false),
        new("two codes in one capture", ["first code", "second code"], 4, 0, false, false),
    ];

    public static int Qr(string[] args)
    {
        if (args.Contains("--selftest"))
        {
            var failures = 0;
            foreach (var look in Looks)
            {
                var image = Render(look);
                if (look == Looks[0] && Option(args, "--out") is { } saveTo)
                {
                    PngWriter.Save(image, Path.GetFullPath(saveTo));
                }

                var read = QrReader.Read(image).Select(c => c.Text).Order(StringComparer.Ordinal).ToList();
                var expected = look.Texts.Order(StringComparer.Ordinal).ToList();
                var ok = read.SequenceEqual(expected);
                failures += ok ? 0 : 1;
                Console.WriteLine(ok
                    ? $"PASS {look.Name}: read {read.Count} code(s)"
                    : $"FAIL {look.Name}: read [{string.Join(" | ", read)}], expected [{string.Join(" | ", expected)}]");
            }

            var plain = QrReader.Read(RenderPage(dark: false, (_, _) => { }));
            failures += plain.Count == 0 ? 0 : 1;
            Console.WriteLine(plain.Count == 0 ? "PASS a page with text and no code gives no code" : $"FAIL a page without a code gave {plain.Count}");

            Console.WriteLine(failures == 0 ? $"PASS qr read every code in all {Looks.Length} looks" : $"FAIL qr: {failures} look(s) not read");
            return failures == 0 ? 0 : 1;
        }

        if (args.Length == 0)
        {
            throw new ArgumentException("qr expects <image file> or --selftest.");
        }

        using var stream = File.OpenRead(args[0]);
        var codes = QrReader.Read(BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).ToPixelBuffer());
        foreach (var code in codes)
        {
            Console.WriteLine($"{(code.IsWebLink ? "LINK" : "TEXT")} {code.Text}");
        }

        Console.WriteLine($"PASS qr {codes.Count} code(s)");
        return 0;
    }

    private static PixelBuffer Render(Look look) => RenderPage(look.Dark, (dc, page) =>
    {
        for (var i = 0; i < look.Texts.Length; i++)
        {
            var code = CodeImage(look.Texts[i], look.Dark);
            var size = code.PixelWidth * look.Module;
            var centre = new Point(260 + (i * 420), page.Height / 2);
            dc.PushTransform(new RotateTransform(look.Degrees, centre.X, centre.Y));
            var group = new DrawingGroup();
            RenderOptions.SetBitmapScalingMode(group, look.Smooth ? BitmapScalingMode.HighQuality : BitmapScalingMode.NearestNeighbor);
            group.Children.Add(new ImageDrawing(code, new Rect(centre.X - (size / 2), centre.Y - (size / 2), size, size)));
            dc.DrawDrawing(group);
            dc.Pop();
        }
    });

    /// <summary>A page of text with the codes drawn on it, at 100 % scaling.</summary>
    private static PixelBuffer RenderPage(bool dark, Action<DrawingContext, Rect> drawCodes)
    {
        var page = new Rect(0, 0, 960, 420);
        var visual = new DrawingVisual();
        var text = new SolidColorBrush(dark ? Color.FromRgb(0xE6, 0xE6, 0xE6) : Color.FromRgb(0x14, 0x1A, 0x2E));
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.NearestNeighbor);
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(dark ? Color.FromRgb(0x1C, 0x1F, 0x26) : Color.FromRgb(0xF4, 0xF6, 0xFB)), null, page);
            dc.DrawText(
                new FormattedText("Scan the code to open the menu", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 15, text, 1),
                new Point(24, 16));
            drawCodes(dc, page);
        }

        var bitmap = new RenderTargetBitmap((int)page.Width, (int)page.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap.ToPixelBuffer();
    }

    /// <summary>The code at one pixel per module with a 4-module quiet zone.</summary>
    private static BitmapSource CodeImage(string text, bool dark)
    {
        var matrix = new QRCodeWriter().encode(text, BarcodeFormat.QR_CODE, 0, 0);
        const int quiet = 4;
        var size = matrix.Width + (2 * quiet);
        var pixels = new byte[size * size];
        var (on, off) = dark ? ((byte)0xF0, (byte)0x1C) : ((byte)0x10, (byte)0xFF);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var inside = x >= quiet && y >= quiet && x < quiet + matrix.Width && y < quiet + matrix.Height;
                pixels[(y * size) + x] = inside && matrix[x - quiet, y - quiet] ? on : off;
            }
        }

        var image = BitmapSource.Create(size, size, 96, 96, PixelFormats.Gray8, null, pixels, size);
        image.Freeze();
        return image;
    }

    private static string? Option(string[] args, string name) =>
        Array.IndexOf(args, name) is var at and >= 0 && at + 1 < args.Length ? args[at + 1] : null;
}
