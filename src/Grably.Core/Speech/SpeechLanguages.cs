namespace Grably.Core.Speech;

/// <summary>The languages offered for captions: Whisper's codes for the most spoken ones, and automatic detection.</summary>
public static class SpeechLanguages
{
    public const string Automatic = "auto";

    /// <summary>Code and English name, in the order the Settings list shows them (after "Detect automatically").</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> All =
    [
        ("en", "English"),
        ("ar", "Arabic"),
        ("zh", "Chinese"),
        ("nl", "Dutch"),
        ("fr", "French"),
        ("de", "German"),
        ("hi", "Hindi"),
        ("id", "Indonesian"),
        ("it", "Italian"),
        ("ja", "Japanese"),
        ("ko", "Korean"),
        ("fa", "Persian"),
        ("pl", "Polish"),
        ("pt", "Portuguese"),
        ("ru", "Russian"),
        ("es", "Spanish"),
        ("sv", "Swedish"),
        ("tr", "Turkish"),
        ("uk", "Ukrainian"),
        ("ur", "Urdu"),
        ("vi", "Vietnamese"),
    ];

    public static bool IsKnown(string? code) => code == Automatic || All.Any(l => l.Code == code);
}
