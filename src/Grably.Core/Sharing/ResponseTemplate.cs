using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Grably.Core.Sharing;

/// <summary>
/// Reads a value out of an upload's reply, with ShareX's syntax: plain text mixed with <c>{response}</c> (the whole
/// reply), <c>{json:data.files[0].url}</c> (a value in a JSON reply) and <c>{regex:pattern}</c> or
/// <c>{regex:pattern|group}</c> (the first match, or one of its groups). Also <c>{filename}</c> for request values.
/// The older <c>$json:path$</c> form is read too.
/// </summary>
public static class ResponseTemplate
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    /// <exception cref="UploadException">A JSON path or regex does not match the reply.</exception>
    public static string Evaluate(string template, string response, string? fileName = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        template = OldSyntax(template);
        var result = new StringBuilder();
        var i = 0;
        while (i < template.Length)
        {
            if (template[i] != '{' || FindClose(template, i) is not { } close)
            {
                result.Append(template[i]);
                i++;
                continue;
            }

            var token = template[(i + 1)..close];
            result.Append(Resolve(token, response, fileName) ?? template[i..(close + 1)]);
            i = close + 1;
        }

        return result.ToString();
    }

    /// <summary>The value of a dotted JSON path such as <c>data.files[0].url</c> (a leading <c>$.</c> is allowed).</summary>
    public static string? Json(string response, string path)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(response);
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var element = document.RootElement;
            foreach (var step in Steps(path))
            {
                if (step is int index)
                {
                    if (element.ValueKind != JsonValueKind.Array || index >= element.GetArrayLength())
                    {
                        return null;
                    }

                    element = element[index];
                }
                else if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty((string)step, out element))
                {
                    return null;
                }
            }

            return element.ValueKind switch
            {
                JsonValueKind.String => element.GetString(),
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                _ => element.GetRawText(),
            };
        }
    }

    private static string? Resolve(string token, string response, string? fileName)
    {
        var colon = token.IndexOf(':', StringComparison.Ordinal);
        var name = (colon < 0 ? token : token[..colon]).Trim().ToLowerInvariant();
        var argument = colon < 0 ? string.Empty : token[(colon + 1)..];
        switch (name)
        {
            case "response":
                return response.Trim();
            case "filename":
                return fileName ?? string.Empty;
            case "json":
                return Json(response, argument)
                    ?? throw new UploadException($"The reply has no value at {argument}. Check where the link is in Settings > Sharing.");
            case "regex":
                return MatchRegex(response, argument);
            default:
                return null; // not ours: kept as written
        }
    }

    private static string MatchRegex(string response, string argument)
    {
        // pattern|group, where group is a number or a name; a | inside the pattern stays part of it.
        var bar = argument.LastIndexOf('|');
        var pattern = argument;
        string? group = null;
        if (bar > 0 && argument[(bar + 1)..] is var tail && tail.Length > 0 && tail.All(c => char.IsLetterOrDigit(c) || c == '_'))
        {
            pattern = argument[..bar];
            group = tail;
        }

        Match match;
        try
        {
            match = new Regex(pattern, RegexOptions.None, RegexTimeout).Match(response);
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
        {
            throw new UploadException("The pattern for the link is not a valid regular expression.", inner: ex);
        }

        if (!match.Success)
        {
            throw new UploadException("The reply does not match the pattern for the link. Check it in Settings > Sharing.");
        }

        if (group is null)
        {
            return match.Value;
        }

        var g = int.TryParse(group, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? match.Groups[number] : match.Groups[group];
        return g.Success ? g.Value : throw new UploadException($"The pattern for the link has no group {group} in the reply.");
    }

    private static IEnumerable<object> Steps(string path)
    {
        path = path.Trim();
        if (path.StartsWith('$'))
        {
            path = path[1..].TrimStart('.');
        }

        foreach (var part in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var bracket = part.IndexOf('[', StringComparison.Ordinal);
            var key = bracket < 0 ? part : part[..bracket];
            if (key.Length > 0)
            {
                yield return key;
            }

            while (bracket >= 0)
            {
                var end = part.IndexOf(']', bracket);
                if (end < 0)
                {
                    yield break;
                }

                if (int.TryParse(part[(bracket + 1)..end], NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                {
                    yield return index;
                }

                bracket = part.IndexOf('[', end);
            }
        }
    }

    /// <summary>The closing brace for the one at <paramref name="open"/>, counting nested braces (regex repeats).</summary>
    private static int? FindClose(string text, int open)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
                continue;
            }

            if (text[i] == '{')
            {
                depth++;
            }
            else if (text[i] == '}' && --depth == 0)
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>ShareX before version 13 wrote <c>$json:path$</c> and <c>$regex:...$</c>.</summary>
    private static string OldSyntax(string template) =>
        System.Text.RegularExpressions.Regex.Replace(template, @"\$(json|regex|response|filename)(:[^$]*)?\$", m => "{" + m.Value[1..^1] + "}");
}
