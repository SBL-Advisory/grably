using Grably.Core.Annotations;
using Grably.Core.Text;

namespace Grably.Tests.Core;

public class SensitiveTextFinderTests
{
    /// <summary>A recognised line whose words are 10 px per character apart, with a 10 px gap, at y = 100.</summary>
    private static OcrLine Line(string text, double y = 100)
    {
        var words = new List<OcrWord>();
        var x = 0.0;
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            words.Add(new OcrWord(word, new RectD(x, y, word.Length * 10, 20)));
            x += (word.Length * 10) + 10;
        }

        return new OcrLine(text, y, y + 20) { Words = words };
    }

    private static IReadOnlyList<SensitiveMatch> Find(params string[] lines) =>
        SensitiveTextFinder.Find(lines.Select((l, i) => Line(l, 100 + (i * 40))));

    [Theory]
    [InlineData("Write to jane.doe@example.co.uk today", SensitiveKind.Email)]
    [InlineData("Card 4111 1111 1111 1111 expires", SensitiveKind.CardNumber)]
    [InlineData("Card 4111-1111-1111-1111", SensitiveKind.CardNumber)]
    [InlineData("IBAN GB82 WEST 1234 5698 7654 32", SensitiveKind.Iban)]
    [InlineData("IBAN DE89370400440532013000 ok", SensitiveKind.Iban)]
    [InlineData("Server 192.168.1.20 is down", SensitiveKind.IpAddress)]
    [InlineData("Host 2001:db8::8a2e:370:7334 up", SensitiveKind.IpAddress)]
    [InlineData("Call +44 20 7946 0958 now", SensitiveKind.Phone)]
    [InlineData("Call (555) 123-4567 now", SensitiveKind.Phone)]
    [InlineData("key sk_live_51HxQw2eZvKYlo2C0aBcDeFgH", SensitiveKind.Secret)]
    [InlineData("token ghp_16C7e42F292c6912E7710c838347Ae178B4a", SensitiveKind.Secret)]
    [InlineData("AKIAIOSFODNN7EXAMPLE", SensitiveKind.Secret)]
    [InlineData("secret Zx8Qp2Lm9Rt4Vw7Yb3Nc6Hd1Kf5Js0", SensitiveKind.Secret)]
    public void Each_kind_is_found(string text, SensitiveKind kind)
    {
        var match = Assert.Single(Find(text));
        Assert.Equal(kind, match.Kind);
    }

    [Theory]
    [InlineData("Card 4111 1111 1111 1112")]                  // fails the Luhn check
    [InlineData("IBAN GB82WEST12345698765433")]               // fails the IBAN checksum
    [InlineData("Released on 2026-12-07 15:30 by the team")] // a date and a time
    [InlineData("Version 10.0.26300.1 build")]               // a part over 255
    [InlineData("Meeting at 12:30:45 in room 4")]            // a time, not an address
    [InlineData("std::vector and std::map")]                 // code
    [InlineData("Invoice 123456789012")]                     // one long plain number
    [InlineData("Read the documentation carefully")]         // ordinary words
    [InlineData("C:/Users/someone/AppData/Local/Programs")]  // a path
    [InlineData("0000 0000 0000 0000")]                      // passes Luhn, but is no card
    [InlineData("4.294.967.296 Bytes")]                      // thousands separators
    [InlineData("Version 1.0.0.0 installed")]                // a version, not an address
    [InlineData("Saved icon@2x.png")]                        // a file, not an email
    [InlineData("Grably-Setup-1.2.3-win-x64.exe")]           // a file name
    [InlineData("Microsoft.WindowsDesktop.App.Runtime.10.0.0")]
    public void Look_alikes_are_left_alone(string text) => Assert.Empty(Find(text));

    [Fact]
    public void The_box_covers_exactly_the_words_that_hold_the_match()
    {
        // "Card" is 40 px wide, then a 10 px gap; each group of four is 40 px with 10 px gaps.
        var match = Assert.Single(Find("Card 4111 1111 1111 1111 expires"));

        Assert.Equal(new RectD(50, 100, 190, 20), match.Box);
    }

    [Fact]
    public void A_capitalised_word_after_an_iban_is_not_swallowed()
    {
        var match = Assert.Single(Find("GB82 WEST 1234 5698 7654 32 OK"));

        Assert.Equal(SensitiveKind.Iban, match.Kind);
        Assert.Equal(0, match.Box.X);
        Assert.Equal(270, match.Box.Right); // ends with "32", before "OK"
    }

    [Fact]
    public void Several_matches_on_several_lines_are_all_found()
    {
        var found = Find("From: a.b@example.com To: c@example.org", "Phone +1 415 555 0132", "nothing here");

        Assert.Equal([SensitiveKind.Email, SensitiveKind.Email, SensitiveKind.Phone], found.Select(f => f.Kind));
        Assert.Equal(140, found[2].Box.Y);
    }

    [Fact]
    public void Two_cards_on_one_line_are_both_found()
    {
        var found = Find("4539 1488 0343 6467 4111 1111 1111 1111");

        Assert.Equal([SensitiveKind.CardNumber, SensitiveKind.CardNumber], found.Select(f => f.Kind));
        Assert.Equal(190, found[0].Box.Width);
        Assert.Equal(200, found[1].Box.X);
    }

    [Fact]
    public void Two_ibans_on_one_line_are_both_found()
    {
        var found = Find("DE89 3704 0044 0532 0130 00 GB82 WEST 1234 5698 7654 32");

        Assert.Equal([SensitiveKind.Iban, SensitiveKind.Iban], found.Select(f => f.Kind));
        Assert.Equal(0, found[1].Box.X - (6 * 50) + 20); // "GB82" starts after six words (the last one two letters)
    }

    [Fact]
    public void A_card_after_a_leading_number_is_hidden_whole()
    {
        var match = Assert.Single(Find("01 4539 1488 0343 6467"));

        Assert.Equal(SensitiveKind.CardNumber, match.Kind);
        Assert.Equal(new RectD(30, 100, 190, 20), match.Box);
    }

    [Theory]
    [InlineData("Phone:02079460958")]
    [InlineData("Tel:+44 20 7946 0958")]
    public void Phone_numbers_after_a_label_are_found(string text)
    {
        var match = Assert.Single(Find(text));

        Assert.Equal(SensitiveKind.Phone, match.Kind);
        Assert.Equal(0, match.Box.X); // the label is stuck to the number, so its word is hidden too
    }

    [Fact]
    public void Numbers_in_separate_table_columns_are_not_joined()
    {
        // Three numbers far apart, as in a table: each alone is no phone number.
        var words = new[] { new OcrWord("120", new RectD(0, 0, 30, 20)), new OcrWord("340", new RectD(200, 0, 30, 20)), new OcrWord("560", new RectD(400, 0, 30, 20)) };

        Assert.Empty(SensitiveTextFinder.Find([new OcrLine("120 340 560", 0, 20) { Words = words }]));
    }

    [Fact]
    public void Lines_without_word_boxes_are_skipped()
    {
        Assert.Empty(SensitiveTextFinder.Find([new OcrLine("mail me at a@example.com", 0, 20)]));
    }

    [Fact]
    public void Checksums_are_right()
    {
        Assert.True(SensitiveTextFinder.LuhnOk([4, 5, 3, 9, 1, 4, 8, 8, 0, 3, 4, 3, 6, 4, 6, 7]));
        Assert.True(SensitiveTextFinder.IbanChecksumOk("FR1420041010050500013M02606"));
        Assert.False(SensitiveTextFinder.IbanChecksumOk("FR1420041010050500013M02607"));
    }
}
