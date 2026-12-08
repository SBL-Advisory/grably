using System.Text;
using Grably.Core.Recording;

namespace Grably.Core.Speech;

/// <summary>One stretch of speech and when it was said, from the start of the video.</summary>
public sealed record TranscriptSegment(TimeSpan Start, TimeSpan End, string Text);

/// <summary>What was said in a recording, in order. Never logged: it is the user's content.</summary>
public sealed record Transcript(IReadOnlyList<TranscriptSegment> Segments)
{
    /// <summary>Everything said, as one text (for search).</summary>
    public string Text => string.Join(' ', Segments.Select(s => s.Text.Trim()).Where(t => t.Length > 0));

    public bool IsEmpty => Segments.All(s => string.IsNullOrWhiteSpace(s.Text));

    /// <summary>
    /// The transcript of the edited video: speech in parts that were cut out goes, speech that runs across a cut is
    /// kept up to it, and times move to where they are after the cuts (<see cref="EditList.ToEdited"/>).
    /// </summary>
    public Transcript Through(EditList edits)
    {
        var kept = new List<TranscriptSegment>();
        foreach (var segment in Segments)
        {
            foreach (var range in edits.Kept)
            {
                var start = segment.Start > range.Start ? segment.Start : range.Start;
                var end = segment.End < range.End ? segment.End : range.End;
                if (end - start >= TimeSpan.FromMilliseconds(200))
                {
                    kept.Add(segment with { Start = edits.ToEdited(start), End = edits.ToEdited(end) });
                    break; // one caption per segment: the first kept part of it
                }
            }
        }

        return new Transcript(kept);
    }
}

/// <summary>SubRip captions (.srt), the file players and video sites take beside a video.</summary>
public static class Srt
{
    /// <summary>The captions as SRT text: numbered cues with times to the millisecond, lines kept short.</summary>
    public static string Write(Transcript transcript)
    {
        var text = new StringBuilder();
        var number = 1;
        foreach (var segment in transcript.Segments)
        {
            var words = segment.Text.Trim();
            if (words.Length == 0)
            {
                continue;
            }

            var end = segment.End > segment.Start ? segment.End : segment.Start + TimeSpan.FromSeconds(1);
            text.Append(number++).Append("\r\n")
                .Append(Time(segment.Start)).Append(" --> ").Append(Time(end)).Append("\r\n")
                .Append(Wrap(words)).Append("\r\n\r\n");
        }

        return text.ToString();
    }

    /// <summary>Reads SRT text; cues it cannot read are skipped.</summary>
    public static Transcript Read(string srt)
    {
        var segments = new List<TranscriptSegment>();
        // Cues are separated by a blank line, which some editors leave with spaces in it.
        var blocks = System.Text.RegularExpressions.Regex.Split(srt.Replace("\r\n", "\n", StringComparison.Ordinal), @"\n[ \t]*\n");
        foreach (var block in blocks)
        {
            var lines = block.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            var timing = lines.FindIndex(l => l.Contains("-->", StringComparison.Ordinal));
            if (timing < 0)
            {
                continue;
            }

            var parts = lines[timing].Split("-->", StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && ParseTime(parts[0]) is { } start && ParseTime(parts[1].Split(' ')[0]) is { } end)
            {
                segments.Add(new TranscriptSegment(start, end, string.Join(' ', lines.Skip(timing + 1))));
            }
        }

        return new Transcript(segments);
    }

    /// <summary>The captions file that goes with a video: the same name with .srt.</summary>
    public static string PathFor(string video) => Path.ChangeExtension(video, ".srt");

    private static string Time(TimeSpan time)
    {
        var t = time < TimeSpan.Zero ? TimeSpan.Zero : time;
        return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00},{t.Milliseconds:000}";
    }

    private static TimeSpan? ParseTime(string text)
    {
        var parts = text.Trim().Replace('.', ',').Split(':', ',');
        if (parts.Length != 4 || parts.Any(p => p.Length == 0 || !p.All(char.IsAsciiDigit))
            || !int.TryParse(parts[0], out var h) || !int.TryParse(parts[1], out var m)
            || !int.TryParse(parts[2], out var s) || !int.TryParse(parts[3], out var ms)
            || h < 0 || m is < 0 or > 59 || s is < 0 or > 59 || ms is < 0 or > 999)
        {
            return null;
        }

        return new TimeSpan(0, h, m, s, ms);
    }

    /// <summary>At most two lines of about 42 characters, broken between words, as captions usually are.</summary>
    private static string Wrap(string text)
    {
        const int Line = 42;
        if (text.Length <= Line)
        {
            return text;
        }

        var middle = text.Length / 2;
        var before = text.LastIndexOf(' ', middle);
        var after = text.IndexOf(' ', middle);
        var split = before < 0 ? after : after < 0 ? before : middle - before <= after - middle ? before : after;
        return split <= 0 ? text : text[..split].TrimEnd() + "\r\n" + text[(split + 1)..].TrimStart();
    }
}
