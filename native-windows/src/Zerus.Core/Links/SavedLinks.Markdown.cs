using System.Text;
using System.Text.RegularExpressions;

namespace Zerus.Core.Links;

public static partial class SavedLinks
{
    private const string UnsureMarkdown = "This saved link’s note uses Markdown around its address that Zerus on Windows can’t update safely yet. Use Zerus on Mac or iPhone for this change for now.";

    /// <summary>
    /// <c>NativeSavedLink.withoutURL</c>: removes only document-level
    /// paragraphs that consist of one link to <paramref name="address"/>
    /// (autolink, inline, reference or bare GFM autolink), with up to two
    /// following line breaks (or, when none follow, up to two preceding
    /// ones). Prose, definitions, code and other destinations keep their bytes.
    /// <para>The Apple apps ask swift-markdown which paragraphs those are.
    /// This port reads the CommonMark block structure itself and throws
    /// <see cref="NoteOperationException"/> when a candidate paragraph's
    /// parsing could differ (containers, escapes, entities, ambiguous labels).</para>
    /// </summary>
    public static string WithoutUrl(string body, string address)
    {
        if (WebAddress.Canonical(address) is not { } expected)
        {
            return body;
        }
        var host = WebAddress.Host(expected)!;
        var (runs, lines) = MoveMarkdown.Paragraphs(body);
        var definitions = new Dictionary<string, (string Destination, bool Uncertain)>(StringComparer.Ordinal);
        var possible = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in DefinitionAnywhere().Matches(body))
        {
            possible.Add(NormalizeLabel(match.Groups[1].Value));
        }
        // Definitions open paragraph runs; collect them document-wide first.
        var starts = new Dictionary<int, int>();
        foreach (var run in runs)
        {
            var line = run.FirstLine;
            while (line <= run.LastLine)
            {
                var text = body[lines[line].Start..lines[line].ContentEnd];
                if (DefinitionStart().IsMatch(text) is false)
                {
                    break;
                }
                if (!run.TopLevel || run.Uncertain || DefinitionLine().Match(text) is not { Success: true } definition)
                {
                    // A container or multi-line definition: its label is only “possible”.
                    line = run.LastLine + 1;
                    break;
                }
                var label = NormalizeLabel(definition.Groups[1].Value);
                var destination = definition.Groups[2].Success ? definition.Groups[2].Value : definition.Groups[3].Value;
                var doubtful = definition.Groups[1].Value.Contains('\\', StringComparison.Ordinal) || definition.Groups[1].Value.Any(c => c > '\u007F')
                    || destination.IndexOfAny(['\\', '&', '(', ')']) >= 0;
                definitions.TryAdd(label, (destination, doubtful));
                line++;
            }
            starts[run.FirstLine] = line;
        }
        var ranges = new List<(int Start, int End)>();
        foreach (var run in runs)
        {
            var line = starts[run.FirstLine];
            if (line > run.LastLine)
            {
                continue;
            }
            var start = lines[line].Start;
            while (start < run.End && body[start] is ' ' or '\t') start++;
            var end = run.End;
            while (end > start && body[end - 1] is ' ' or '\t') end--;
            if (start >= end)
            {
                continue;
            }
            var text = body[start..end];
            var (kind, destination) = SingleLink(text, definitions, possible);
            if (kind == LinkShape.None || !run.TopLevel)
            {
                continue;
            }
            var mentions = text.Contains(host, StringComparison.OrdinalIgnoreCase) || kind == LinkShape.Reference;
            if (kind == LinkShape.Uncertain)
            {
                if (mentions) throw new NoteOperationException(UnsureMarkdown);
                continue;
            }
            bool same;
            try
            {
                same = WebAddress.Canonical(destination!) == expected;
            }
            catch (NoteOperationException)
            {
                if (mentions) throw new NoteOperationException(UnsureMarkdown);
                continue;
            }
            if (!same)
            {
                continue;
            }
            if (run.Uncertain)
            {
                throw new NoteOperationException(UnsureMarkdown);
            }
            ranges.Add((start, end));
        }
        var output = new StringBuilder(body);
        foreach (var range in ranges.OrderByDescending(range => range.Start))
        {
            var (start, end) = range;
            var following = 0;
            while (following < 2 && end < output.Length)
            {
                if (output[end] == '\r' && end + 1 < output.Length && output[end + 1] == '\n') end += 2;
                else if (output[end] == '\n') end += 1;
                else break;
                following++;
            }
            if (following == 0)
            {
                for (var count = 0; count < 2; count++)
                {
                    if (start <= 0 || output[start - 1] != '\n') break;
                    start--;
                    if (start > 0 && output[start - 1] == '\r') start--;
                }
            }
            output.Remove(start, end - start);
        }
        return output.ToString();
    }

    /// <summary><c>NativeSavedLink.withURL</c>: the body with exactly one
    /// managed <c>&lt;url&gt;</c> card, after a leading heading (and its
    /// blank lines) or at the top. Removing the card again with
    /// <see cref="WithoutUrl"/> returns the original text.</summary>
    public static string WithUrl(string body, string address)
    {
        if (WebAddress.Canonical(address) is not { } url)
        {
            return body;
        }
        var cleaned = WithoutUrl(body, url);
        var newline = body.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var card = "<" + url + ">";
        if (MoveMarkdown.HasUnicodeLineSeparators(cleaned) || LoneReturn().IsMatch(cleaned))
        {
            throw new NoteOperationException(UnsureMarkdown);
        }
        var first = FirstHeading().Match(cleaned);
        if (!first.Success || AppleText.TrimWhitespaceAndNewlines(cleaned[..first.Index]).Length != 0)
        {
            return card + newline + newline + cleaned;
        }
        var insertion = LineEnd(cleaned, first.Index + first.Length);
        if (insertion == cleaned.Length && !cleaned.EndsWith('\n'))
        {
            return cleaned + newline + newline + card;
        }
        while (insertion < cleaned.Length)
        {
            var next = LineEnd(cleaned, insertion);
            if (AppleText.TrimWhitespaceAndNewlines(cleaned[insertion..next]).Length != 0) break;
            insertion = next;
        }
        return cleaned.Insert(insertion, card + newline + newline);
    }

    /// <summary>The end of the line containing <paramref name="position"/>,
    /// including its line break (NSString <c>lineRange</c>).</summary>
    private static int LineEnd(string text, int position)
    {
        var index = position;
        while (index < text.Length && text[index] is not ('\n' or '\r')) index++;
        if (index < text.Length) index += text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n' ? 2 : 1;
        return index;
    }

    private enum LinkShape
    {
        None,
        Link,
        Reference,
        Uncertain,
    }

    /// <summary>Whether a paragraph's whole text is one link, and its destination.</summary>
    private static (LinkShape Kind, string? Destination) SingleLink(string text, Dictionary<string, (string Destination, bool Uncertain)> definitions, HashSet<string> possible)
    {
        if (text[0] == '<')
        {
            var close = text.IndexOf('>', StringComparison.Ordinal);
            if (close != text.Length - 1)
            {
                return (LinkShape.None, null);
            }
            var inner = text[1..close];
            return AutolinkUri().IsMatch(inner) ? (LinkShape.Link, inner) : (LinkShape.None, null);
        }
        if (text[0] == '[')
        {
            return Bracketed(text, definitions, possible);
        }
        if (BareAutolink().Match(text) is { Success: true } bare)
        {
            var lowercase = bare.Groups[1].Value is "http://" or "https://" or "www.";
            var hostPart = bare.Groups[2].Value;
            if (!lowercase || text.IndexOfAny(['_', '~', '*', '\'', '"', '&', ';', '(', ')', '[', ']', '\\', '`']) >= 0 || hostPart.Length == 0)
            {
                return (LinkShape.Uncertain, null);
            }
            if (text[^1] is '?' or '!' or '.' or ',' or ':')
            {
                // GFM trims trailing punctuation: the paragraph is link + text.
                return (LinkShape.None, null);
            }
            if (bare.Groups[1].Value == "www." && !hostPart.Contains('.', StringComparison.Ordinal))
            {
                return (LinkShape.Uncertain, null);
            }
            return (LinkShape.Link, bare.Groups[1].Value == "www." ? "http://" + text : text);
        }
        return (LinkShape.None, null);
    }

    private static (LinkShape Kind, string? Destination) Bracketed(string text, Dictionary<string, (string Destination, bool Uncertain)> definitions, HashSet<string> possible)
    {
        var close = text.IndexOf(']', StringComparison.Ordinal);
        if (close < 0)
        {
            return (LinkShape.None, null);
        }
        var label = text[1..close];
        if (label.IndexOfAny(['[', '\\', '`', '<']) >= 0)
        {
            return (LinkShape.Uncertain, null);
        }
        if (close == text.Length - 1)
        {
            return Lookup(label, definitions, possible);
        }
        if (text[close + 1] == '[')
        {
            var second = text.IndexOf(']', close + 2);
            if (second != text.Length - 1)
            {
                return text[(close + 2)..].IndexOfAny(['[', '\\']) >= 0 ? (LinkShape.Uncertain, null) : (LinkShape.None, null);
            }
            var reference = text[(close + 2)..second];
            if (reference.IndexOfAny(['[', '\\']) >= 0)
            {
                return (LinkShape.Uncertain, null);
            }
            return Lookup(AppleText.TrimWhitespaceAndNewlines(reference).Length == 0 ? label : reference, definitions, possible);
        }
        if (text[close + 1] != '(')
        {
            // Text after a possible shortcut reference: more than one child.
            return (LinkShape.None, null);
        }
        var position = close + 2;
        SkipSpace(text, ref position);
        if (position >= text.Length)
        {
            return (LinkShape.None, null);
        }
        string destination;
        if (text[position] == '<')
        {
            var end = position + 1;
            while (end < text.Length && text[end] is not ('>' or '<' or '\n' or '\r')) end++;
            if (end >= text.Length || text[end] != '>')
            {
                return (LinkShape.Uncertain, null);
            }
            destination = text[(position + 1)..end];
            position = end + 1;
        }
        else
        {
            var end = position;
            var depth = 0;
            while (end < text.Length && text[end] > ' ')
            {
                if (text[end] == '(') depth++;
                else if (text[end] == ')')
                {
                    if (depth == 0) break;
                    depth--;
                }
                end++;
            }
            if (depth != 0)
            {
                return (LinkShape.Uncertain, null);
            }
            destination = text[position..end];
            position = end;
        }
        if (destination.IndexOfAny(['\\', '&']) >= 0)
        {
            return (LinkShape.Uncertain, null);
        }
        var spaced = position;
        SkipSpace(text, ref position);
        if (position < text.Length && position > spaced && text[position] is '"' or '\'' or '(')
        {
            var closing = text[position] == '(' ? ')' : text[position];
            var end = text.IndexOf(closing, position + 1);
            if (end < 0 || text.AsSpan(position + 1, end - position - 1).IndexOfAny('\\', closing == ')' ? '(' : closing) >= 0)
            {
                return (LinkShape.Uncertain, null);
            }
            position = end + 1;
            SkipSpace(text, ref position);
        }
        if (position >= text.Length || text[position] != ')')
        {
            return (LinkShape.Uncertain, null);
        }
        return position == text.Length - 1 ? (LinkShape.Link, destination) : (LinkShape.None, null);
    }

    private static void SkipSpace(string text, ref int position)
    {
        while (position < text.Length && text[position] is ' ' or '\t') position++;
        if (position < text.Length && text[position] is '\n' or '\r')
        {
            position += text[position] == '\r' && position + 1 < text.Length && text[position + 1] == '\n' ? 2 : 1;
            while (position < text.Length && text[position] is ' ' or '\t') position++;
        }
    }

    private static (LinkShape Kind, string? Destination) Lookup(string label, Dictionary<string, (string Destination, bool Uncertain)> definitions, HashSet<string> possible)
    {
        var key = NormalizeLabel(label);
        if (label.Any(c => c > '\u007F'))
        {
            return possible.Count == 0 ? (LinkShape.None, null) : (LinkShape.Uncertain, null);
        }
        if (definitions.TryGetValue(key, out var definition))
        {
            return definition.Uncertain ? (LinkShape.Uncertain, null) : (LinkShape.Reference, definition.Destination);
        }
        return possible.Contains(key) ? (LinkShape.Uncertain, null) : (LinkShape.None, null);
    }

    private static string NormalizeLabel(string label) =>
        Spaces().Replace(label.Trim(' ', '\t', '\r', '\n'), " ").ToUpperInvariant();

    // cmark autolink URI: scheme of 2–32 characters, no spaces, < or >.
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.\-]{1,31}:[^\x00-\x20<>]*$")]
    private static partial Regex AutolinkUri();

    [GeneratedRegex(@"^(https?://|www\.)([A-Za-z0-9.\-_]*)[^\s<]*$", RegexOptions.IgnoreCase)]
    private static partial Regex BareAutolink();

    [GeneratedRegex(@"^ {0,3}\[[^\]]*\]:")]
    private static partial Regex DefinitionStart();

    [GeneratedRegex(@"^ {0,3}\[((?:[^\[\]\\]|\\.){1,999})\]:[ \t]*(?:<([^<>\r\n]*)>|([^\s<][^\s]*))(?:[ \t]+(?:""[^""]*""|'[^']*'|\([^()]*\)))?[ \t]*$")]
    private static partial Regex DefinitionLine();

    [GeneratedRegex(@"\[([^\]\r\n]+)\]:")]
    private static partial Regex DefinitionAnywhere();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"(?m)^ {0,3}#{1,6}[ \t]+[^\r\n]*")]
    private static partial Regex FirstHeading();

    [GeneratedRegex(@"\r(?!\n)")]
    private static partial Regex LoneReturn();
}
