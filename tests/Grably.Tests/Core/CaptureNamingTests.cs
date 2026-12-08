using Grably.Core.Capture;
using Grably.Core.Settings;

namespace Grably.Tests.Core;

public class CaptureNamingTests
{
    private static readonly DateTime Time = new(2026, 11, 14, 15, 30, 5);

    private static NameContext Context(string? app = "Google Chrome", int number = 7) => new(Time, app, "region", 1280, 720, number);

    [Fact]
    public void The_default_pattern_gives_the_names_Grably_always_used() =>
        Assert.Equal(CaptureNaming.BaseName(Time), CaptureNaming.Format(CaptureNaming.DefaultPattern, Context()));

    [Fact]
    public void New_settings_use_the_default_patterns()
    {
        var settings = new AppSettings();
        Assert.Equal(CaptureNaming.DefaultPattern, settings.Screenshot.FileNamePattern);
        Assert.Equal(CaptureNaming.DefaultPattern, settings.Recording.FileNamePattern);
    }

    [Fact]
    public void Every_token_is_filled_in() =>
        Assert.Equal(
            "Google Chrome 2026-11-14 15-30-05 region 1280x720 #7",
            CaptureNaming.Format("{app} {date} {time} {kind} {width}x{height} #{n}", Context()));

    [Fact]
    public void Tokens_ignore_case_and_unknown_ones_lose_only_their_braces() =>
        Assert.Equal("2026-11-14 hello", CaptureNaming.Format("{DATE} {hello}", Context()));

    [Fact]
    public void No_app_means_the_desktop() => Assert.Equal("Desktop", CaptureNaming.Format("{app}", Context(app: null)));

    [Theory]
    [InlineData("a<b>c:d\"e/f\\g|h?i*j", "abcdefghij")]
    [InlineData("  trailing dots...  ", "trailing dots")]
    [InlineData("tab\there", "tabhere")]
    public void Characters_Windows_refuses_are_dropped(string pattern, string expected) =>
        Assert.Equal(expected, CaptureNaming.Format(pattern, Context()));

    [Fact]
    public void An_app_name_with_forbidden_characters_still_gives_a_valid_name() =>
        Assert.Equal("Notes - draft", CaptureNaming.Format("{app}", Context(app: "Notes: draft?".Replace(":", " -"))));

    [Theory]
    [InlineData("CON", "_CON")]
    [InlineData("nul", "_nul")]
    [InlineData("com1.backup", "_com1.backup")]
    [InlineData("CONSOLE", "CONSOLE")]
    public void Reserved_device_names_are_not_used_as_they_are(string pattern, string expected) =>
        Assert.Equal(expected, CaptureNaming.Format(pattern, Context()));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("???")]
    [InlineData(null)]
    public void A_pattern_that_leaves_nothing_falls_back_to_the_default_name(string? pattern) =>
        Assert.Equal(CaptureNaming.BaseName(Time), CaptureNaming.Format(pattern, Context()));

    [Fact]
    public void Names_are_kept_short()
    {
        var name = CaptureNaming.Format(new string('x', 500), Context());
        Assert.Equal(CaptureNaming.MaxLength, name.Length);
    }

    [Fact]
    public void A_taken_name_gets_a_number()
    {
        var taken = new HashSet<string> { Path.Combine("C:\\shots", "Chrome.png"), Path.Combine("C:\\shots", "Chrome_2.png") };
        Assert.Equal(Path.Combine("C:\\shots", "Chrome_3.png"), CaptureNaming.UniquePath("C:\\shots", "Chrome", "png", taken.Contains));
    }

    [Theory]
    [InlineData("{n}", true)]
    [InlineData("shot {N}", true)]
    [InlineData("{date}", false)]
    [InlineData(null, false)]
    public void Only_patterns_with_n_use_the_running_number(string? pattern, bool uses) =>
        Assert.Equal(uses, CaptureNaming.UsesNumber(pattern));

    [Theory]
    [InlineData(CaptureKind.Region, "region")]
    [InlineData(CaptureKind.Window, "window")]
    [InlineData(CaptureKind.FullScreen, "screen")]
    [InlineData(CaptureKind.Scrolling, "scrolling")]
    public void Kinds_have_short_words(CaptureKind kind, string word) => Assert.Equal(word, CaptureNaming.KindWord(kind));

    [Fact]
    public void A_blank_pattern_in_the_settings_file_becomes_the_default()
    {
        var settings = new AppSettings();
        settings.Screenshot.FileNamePattern = " ";
        settings.Capture.NextNumber = -3;
        settings.Normalize();
        Assert.Equal(CaptureNaming.DefaultPattern, settings.Screenshot.FileNamePattern);
        Assert.Equal(1, settings.Capture.NextNumber);
    }
}
