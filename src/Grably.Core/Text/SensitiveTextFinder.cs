using System.Text;
using System.Text.RegularExpressions;
using Grably.Core.Annotations;

namespace Grably.Core.Text;

/// <summary>The kinds of personal or secret text Smart redact looks for.</summary>
public enum SensitiveKind
{
    Email,
    Phone,
    CardNumber,
    Iban,
    IpAddress,
    Secret,
}

/// <summary>Text of one kind found in a picture, and the box that covers its words.</summary>
public sealed record SensitiveMatch(SensitiveKind Kind, RectD Box);

/// <summary>
/// Finds email addresses, phone numbers, card numbers, IBANs, IP addresses and keys or tokens in recognised text, and
/// returns the boxes of the words that hold them. Each line's words are joined with single spaces (a tab where the
/// gap is wide, as between table columns), so a number OCR splits into groups ("4539 1488 0343 6467") is still found
/// as one. Card numbers and IBANs must pass their checksums, which keeps order numbers and the like out. It errs
/// towards hiding: a match covers its whole words. It can still miss text OCR misread, so the user is always told to
/// check the picture.
/// </summary>
public static partial class SensitiveTextFinder
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);

    private static readonly char[] Spaces = [' '];
    private static readonly char[] SpacesAndHyphens = [' ', '-'];

    /// <summary>
    /// The rules in order; a word claimed by an earlier rule is not matched again by a later one. Accept gives the
    /// part of a regex match that really is one (start and length within it), or a length of 0.
    /// </summary>
    private static readonly (SensitiveKind Kind, Regex Pattern, Func<string, (int Start, int Length)> Accept)[] Rules =
    [
        (SensitiveKind.Email, new Regex(@"[A-Za-z0-9._%+-]+ ?@ ?[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}", RegexOptions.CultureInvariant, Timeout), Email),
        (SensitiveKind.Secret, new Regex(KnownTokenPattern, RegexOptions.CultureInvariant, Timeout), All),
        (SensitiveKind.Iban, new Regex(@"(?<![A-Za-z0-9])[A-Z]{2}\d{2}(?: ?[A-Z0-9]){11,40}", RegexOptions.CultureInvariant, Timeout), v => BestRun(v, Spaces, IsIban)),
        (SensitiveKind.CardNumber, new Regex(@"(?<![\d.,])\d(?:[ -]?\d){12,40}", RegexOptions.CultureInvariant, Timeout), v => BestRun(v, SpacesAndHyphens, IsCard)),
        (SensitiveKind.IpAddress, new Regex(@"(?<![\d.]|\b[vV]|[Vv]ersion |[Vv]er\. ?)(?:\d{1,3}\.){3}\d{1,3}(?![\d]|\.\d)", RegexOptions.CultureInvariant, Timeout), IPv4),
        (SensitiveKind.IpAddress, new Regex(@"(?<![\w:])(?:[0-9A-Fa-f]{0,4}:){2,7}[0-9A-Fa-f]{0,4}(?![\w:])", RegexOptions.CultureInvariant, Timeout), IPv6),
        (SensitiveKind.Phone, new Regex(@"(?<![\w+/.,-])(?<!\d:)(?:\+|00)?\(?\d[\d ().-]{6,30}\d(?![\w/:-]|[.,]\d)", RegexOptions.CultureInvariant, Timeout), v => IsPhone(v) ? (0, v.Length) : (0, 0)), // whole: parts of a longer number are not a phone
        (SensitiveKind.Secret, new Regex(@"(?<![\w/+=.-])[A-Za-z0-9_/+=.-]{24,}(?![\w/+=.-])", RegexOptions.CultureInvariant, Timeout), GenericToken),
    ];

    /// <summary>Keys and tokens that announce themselves by their prefix (cloud, payment and chat services, JWTs).</summary>
    private const string KnownTokenPattern =
        @"(?<![\w-])(?:"
        + @"(?:sk|pk|rk)[-_](?:live|test|proj)[-_][A-Za-z0-9_-]{12,}"
        + @"|sk-[A-Za-z0-9_-]{20,}"
        + @"|gh[pousr]_[A-Za-z0-9]{30,}"
        + @"|github_pat_[A-Za-z0-9_]{30,}"
        + @"|AKIA[0-9A-Z]{16}"
        + @"|xox[abprs]-[A-Za-z0-9-]{10,}"
        + @"|AIza[0-9A-Za-z_-]{30,}"
        + @"|eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}"
        + @")";

    /// <summary>File types that look like an email's ending ("icon@2x.png") but are not.</summary>
    private static readonly HashSet<string> ImageEndings = new(StringComparer.OrdinalIgnoreCase) { "png", "jpg", "jpeg", "gif", "svg", "webp", "bmp", "ico", "tif", "tiff" };

    /// <summary>Finds sensitive text in recognised lines; lines without word boxes are skipped.</summary>
    public static IReadOnlyList<SensitiveMatch> Find(IEnumerable<OcrLine> lines) => Find(lines, out _);

    /// <param name="incomplete">True when a rule ran out of time on some line, so that text was not fully checked.</param>
    public static IReadOnlyList<SensitiveMatch> Find(IEnumerable<OcrLine> lines, out bool incomplete)
    {
        var found = new List<SensitiveMatch>();
        incomplete = false;
        foreach (var line in lines)
        {
            if (line.Words.Count > 0)
            {
                incomplete |= !FindInLine(line.Words, found);
            }
        }

        return found;
    }

    /// <returns>False when a rule timed out on this line.</returns>
    private static bool FindInLine(IReadOnlyList<OcrWord> words, List<SensitiveMatch> found)
    {
        // The line as one string, remembering where each word sits in it. A gap wider than the text is tall (table
        // columns) becomes a tab, which no rule joins across.
        var text = new StringBuilder();
        var spans = new (int Start, int End)[words.Count];
        for (var i = 0; i < words.Count; i++)
        {
            if (i > 0)
            {
                var gap = words[i].Box.X - words[i - 1].Box.Right;
                text.Append(gap > Math.Max(words[i].Box.Height, words[i - 1].Box.Height) * 1.2 ? '\t' : ' ');
            }

            spans[i] = (text.Length, text.Length + words[i].Text.Length);
            text.Append(words[i].Text);
        }

        var line = text.ToString();
        var taken = new bool[words.Count];
        var complete = true;
        foreach (var (kind, pattern, accept) in Rules)
        {
            try
            {
                // Match by match, so when only part of a match is accepted (a card number followed by another) the
                // rest of the line is searched again from just after it.
                var position = 0;
                while (position < line.Length && pattern.Match(line, position) is { Success: true } match)
                {
                    var (offset, length) = accept(match.Value);
                    if (length <= 0)
                    {
                        // No part of it qualifies (Accept already tried every run of groups), so its tail is not
                        // tried again: the last twelve digits of a failed card number are no phone number.
                        position = match.Index + Math.Max(1, match.Length);
                        continue;
                    }

                    var start = match.Index + offset;
                    var end = start + length;
                    position = end;
                    var hit = Enumerable.Range(0, words.Count).Where(i => spans[i].Start < end && spans[i].End > start).ToList();
                    if (hit.Count == 0 || hit.Any(i => taken[i]))
                    {
                        continue;
                    }

                    var box = default(RectD);
                    foreach (var i in hit)
                    {
                        taken[i] = true;
                        box = box.Union(words[i].Box);
                    }

                    found.Add(new SensitiveMatch(kind, box));
                }
            }
            catch (RegexMatchTimeoutException)
            {
                complete = false; // its Input holds the text: never logged
            }
        }

        return complete;
    }

    private static (int, int) All(string value) => (0, value.Length);

    private static (int, int) Email(string value)
    {
        var ending = value[(value.LastIndexOf('.') + 1)..];
        return ImageEndings.Contains(ending) ? (0, 0) : (0, value.Length);
    }

    /// <summary>
    /// The first, longest run of whole groups (split at <paramref name="separators"/>) that <paramref name="valid"/>
    /// accepts: a run may start after a leading group ("Qty 2 4539 ...") and end before a following one.
    /// </summary>
    private static (int Start, int Length) BestRun(string value, char[] separators, Func<string, bool> valid)
    {
        var starts = new List<int>();
        var ends = new List<int>();
        for (var i = 0; i < value.Length; i++)
        {
            var separator = separators.Contains(value[i]);
            if (!separator && (i == 0 || separators.Contains(value[i - 1])))
            {
                starts.Add(i);
            }

            if (!separator && (i == value.Length - 1 || separators.Contains(value[i + 1])))
            {
                ends.Add(i + 1);
            }
        }

        foreach (var start in starts)
        {
            for (var e = ends.Count - 1; e >= 0 && ends[e] > start; e--)
            {
                if (valid(value[start..ends[e]]))
                {
                    return (start, ends[e] - start);
                }
            }
        }

        return (0, 0);
    }

    private static bool IsIban(string run)
    {
        var compact = run.Replace(" ", string.Empty, StringComparison.Ordinal);
        return compact.Length is >= 15 and <= 34 && IbanStart().IsMatch(compact) && IbanChecksumOk(compact);
    }

    private static bool IsCard(string run)
    {
        var digits = run.Where(char.IsAsciiDigit).Select(c => c - '0').ToArray();
        return digits.Length is >= 13 and <= 19 && digits.Length == run.Count(c => c is not (' ' or '-'))
            && LuhnOk(digits) && digits.Distinct().Count() > 1;
    }

    public static bool LuhnOk(IReadOnlyList<int> digits)
    {
        var sum = 0;
        for (var i = 0; i < digits.Count; i++)
        {
            var d = digits[digits.Count - 1 - i];
            if (i % 2 == 1)
            {
                d *= 2;
                if (d > 9)
                {
                    d -= 9;
                }
            }

            sum += d;
        }

        return sum % 10 == 0;
    }

    public static bool IbanChecksumOk(string iban)
    {
        // Move the first four characters to the end, turn letters into numbers (A = 10) and take the remainder by 97.
        var rearranged = iban[4..] + iban[..4];
        var remainder = 0;
        foreach (var c in rearranged)
        {
            if (char.IsAsciiDigit(c))
            {
                remainder = ((remainder * 10) + (c - '0')) % 97;
            }
            else if (char.IsAsciiLetterUpper(c))
            {
                remainder = ((remainder * 100) + (c - 'A' + 10)) % 97;
            }
            else
            {
                return false;
            }
        }

        return remainder == 1;
    }

    private static (int, int) IPv4(string value) =>
        value.Split('.').All(part => int.Parse(part, System.Globalization.CultureInfo.InvariantCulture) <= 255) ? (0, value.Length) : (0, 0);

    private static (int, int) IPv6(string value)
    {
        // Full addresses have eight groups; shortened ones one "::" and at least three groups, which keeps times
        // ("12:30:45") and code ("std::map") out.
        var groups = value.Split(':').Count(g => g.Length > 0);
        var shortened = value.Contains("::", StringComparison.Ordinal);
        if (value.Split("::").Length > 2 || value.Contains(":::", StringComparison.Ordinal))
        {
            return (0, 0);
        }

        var ok = shortened ? groups >= 3 : groups == 8;
        return ok && value.Any(char.IsAsciiHexDigit) ? (0, value.Length) : (0, 0);
    }

    private static bool IsPhone(string value)
    {
        var digits = value.Count(char.IsAsciiDigit);
        if (digits is < 9 or > 15 || DateLike().IsMatch(value) || !char.IsAsciiDigit(value[^1]))
        {
            return false;
        }

        var groups = value.Split([' ', '-', '.', '(', ')', '+'], StringSplitOptions.RemoveEmptyEntries);

        // Thousands separators ("4.294.967.296") are not a phone number.
        if (value.Contains('.') && !value.Any(c => c is ' ' or '-') && groups.Skip(1).All(g => g.Length == 3))
        {
            return false;
        }

        // A version number ("10.0.26300.1") has several one-digit parts; a phone number at most one (a country code).
        if (groups.Count(g => g.Length == 1) > 1)
        {
            return false;
        }

        // An international prefix, a trunk 0 ("02079460958") or digits in groups as phone numbers are written; one
        // long plain number (an order or invoice number) is left alone.
        var international = value.StartsWith('+') || value.StartsWith("00", StringComparison.Ordinal);
        var trunk = groups.Length == 1 && value.StartsWith('0') && digits >= 10;
        return international || trunk || groups.Length >= 2;
    }

    private static (int, int) GenericToken(string value)
    {
        // A random key has a long stretch that mixes capitals, small letters and digits (or is 32+ hex characters);
        // dotted or hyphenated names ("Grably-Setup-1.2.3-win-x64.exe", "Microsoft.App.Runtime.10.0.0") do not.
        var parts = value.Split(['.', '-', '_', '/'], StringSplitOptions.RemoveEmptyEntries);
        var random = parts.Any(p =>
            p.Length >= 16
            && ((p.Count(char.IsAsciiLetterUpper) >= 2 && p.Count(char.IsAsciiLetterLower) >= 2 && p.Count(char.IsAsciiDigit) >= 3)
                || (p.Length >= 32 && p.All(char.IsAsciiHexDigit) && p.Count(char.IsAsciiDigit) >= 6 && p.Count(char.IsAsciiLetter) >= 6)));
        return random && value.Count(c => c == '/') <= 2 ? (0, value.Length) : (0, 0);
    }

    [GeneratedRegex(@"\b(?:\d{4}[-.]\d{1,2}[-.]\d{1,2}|\d{1,2}[-.]\d{1,2}[-.]\d{2,4})\b")]
    private static partial Regex DateLike();

    [GeneratedRegex(@"^[A-Z]{2}\d{2}")]
    private static partial Regex IbanStart();
}
