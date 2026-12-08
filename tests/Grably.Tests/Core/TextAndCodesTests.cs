using Grably.Core.Text;

namespace Grably.Tests.Core;

public sealed class TextAndCodesTests
{
    private static readonly QrCode Link = new("https://example.com/menu");
    private static readonly QrCode Wifi = new("WIFI:T:WPA;S:Cafe;P:secret;;");

    [Fact]
    public void Codes_come_first_then_the_text()
    {
        var nl = Environment.NewLine;

        Assert.Equal("line one", TextAndCodes.ClipboardText([], "line one"));
        Assert.Equal("https://example.com/menu", TextAndCodes.ClipboardText([Link], "  "));
        Assert.Equal($"https://example.com/menu{nl}WIFI:T:WPA;S:Cafe;P:secret;;{nl}{nl}Scan for the menu",
            TextAndCodes.ClipboardText([Link, Wifi], "Scan for the menu"));
    }

    [Fact]
    public void The_summary_shows_a_link_but_never_other_code_content()
    {
        Assert.Equal("Copied 1 line of text", TextAndCodes.Summary([], 1));
        Assert.Equal("Copied 4 lines of text", TextAndCodes.Summary([], 4));
        Assert.Equal("QR code link copied: https://example.com/menu", TextAndCodes.Summary([Link], 0));
        Assert.Equal("QR code text copied (and 2 lines of text)", TextAndCodes.Summary([Wifi], 2));
        Assert.Equal("Copied 2 QR codes", TextAndCodes.Summary([Link, Wifi], 0));
        Assert.Equal("Copied 2 QR codes and 1 line of text", TextAndCodes.Summary([Link, Wifi], 1));
    }

    [Fact]
    public void A_long_link_is_cut_in_the_summary()
    {
        var summary = TextAndCodes.Summary([new QrCode("https://example.com/" + new string('a', 400))], 0);

        Assert.EndsWith("...", summary);
        Assert.Equal("QR code link copied: ".Length + TextAndCodes.MaxShownLink, summary.Length);
    }
}
