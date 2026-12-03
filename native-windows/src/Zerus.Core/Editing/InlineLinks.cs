using System.Text;

namespace Zerus.Core.Editing;

/// <summary>A link written in a block's Markdown: <c>[label](destination "title")</c>,
/// <c>[[target|label]]</c> or <c>&lt;https://…&gt;</c>. Offsets are in the block text.</summary>
public sealed record InlineLink(int Start, int Length, int LabelStart, int LabelLength, string Destination, string? Title, bool IsWiki, bool IsAutolink)
{
    public int End => Start + Length;

    /// <summary>The label as written (its own inline Markdown kept).</summary>
    public string SourceLabel(string text) => text.Substring(LabelStart, LabelLength);
}

/// <summary>
/// Finds and writes inline links for the Insert/Edit link sheet
/// (MacLinkEditRequest.sourceLinks and MacMarkdown.applyLink). Recognises the
/// same links as <see cref="InlineMarkdown"/>: escapes and code spans hide
/// them, images are not links.
/// </summary>
public static class InlineLinks
{
    public static List<InlineLink> Find(string text)
    {
        var links = new List<InlineLink>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length)
            {
                i += 2;
                continue;
            }
            if (c == '`')
            {
                var ticks = Count(text, i, '`');
                var close = CloseTicks(text, i + ticks, ticks);
                i = close >= 0 ? close + ticks : i + ticks;
                continue;
            }
            if (c == '[' && i + 1 < text.Length && text[i + 1] == '[')
            {
                var close = text.IndexOf("]]", i + 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    var inner = text[(i + 2)..close];
                    var pipe = inner.IndexOf('|', StringComparison.Ordinal);
                    var labelStart = pipe >= 0 ? i + 3 + pipe : i + 2;
                    links.Add(new InlineLink(i, close + 2 - i, labelStart, close - labelStart, pipe >= 0 ? inner[..pipe] : inner, null, true, false));
                    i = close + 2;
                    continue;
                }
            }
            if (c == '!' && i + 1 < text.Length && text[i + 1] == '[' && Markdown(text, i + 1) is { } image)
            {
                i = image.End;
                continue;
            }
            if (c == '[' && Markdown(text, i) is { } link)
            {
                links.Add(link);
                i = link.End;
                continue;
            }
            if (c == '<')
            {
                var close = text.IndexOf('>', i + 1);
                if (close > i)
                {
                    var inner = text[(i + 1)..close];
                    if ((inner.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || inner.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || inner.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                        && !inner.Contains(' ', StringComparison.Ordinal))
                    {
                        links.Add(new InlineLink(i, close + 1 - i, i + 1, inner.Length, inner, null, false, true));
                        i = close + 1;
                        continue;
                    }
                }
            }
            i++;
        }
        return links;
    }

    /// <summary>The link the caret is in, or that the selection overlaps.</summary>
    public static InlineLink? At(string text, int start, int length)
    {
        var end = start + length;
        return Find(text).FirstOrDefault(link => length == 0
            ? link.Start <= start && start < link.End
            : link.Start < end && start < link.End);
    }

    /// <summary><c>[label](destination "title")</c> for a web address: the
    /// label escaped unless <paramref name="labelIsMarkdown"/>; spaces and
    /// parentheses in the address percent-encoded so the link stays whole.</summary>
    public static string WebMarkdown(string label, string destination, string? title, bool labelIsMarkdown = false)
    {
        var address = destination.Replace(" ", "%20", StringComparison.Ordinal).Replace("(", "%28", StringComparison.Ordinal).Replace(")", "%29", StringComparison.Ordinal);
        var suffix = string.IsNullOrEmpty(title) ? string.Empty : " \"" + title.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
        return "[" + (labelIsMarkdown ? label : EscapeLabel(label)) + "](" + address + suffix + ")";
    }

    /// <summary>Plain display text as Markdown: characters that would start
    /// formatting or end the label are escaped.</summary>
    public static string EscapeLabel(string label)
    {
        var builder = new StringBuilder(label.Length);
        foreach (var c in label)
        {
            if (c is '\\' or '[' or ']' or '*' or '_' or '`' or '~' or '<') builder.Append('\\');
            builder.Append(c);
        }
        return builder.ToString();
    }

    /// <summary>The note a link names (a wikilink target, or a
    /// <c>#zerus-note:</c>/<c>zerus-note:</c> destination), else null for a web
    /// or file link.</summary>
    public static string? NoteTarget(InlineLink link) =>
        link.IsWiki ? link.Destination : link.IsAutolink ? null : AppleReference.FromUrl(link.Destination)?.Target;

    /// <summary>The visible text of a label (escapes removed, formatting markers dropped).</summary>
    public static string PlainLabel(string sourceLabel) =>
        string.Concat(InlineMarkdown.Parse(sourceLabel).Select(run => run.Text));

    private static InlineLink? Markdown(string text, int open)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] == '\\') { i++; continue; }
            if (text[i] == '[') depth++;
            else if (text[i] == ']' && --depth == 0)
            {
                if (i + 1 >= text.Length || text[i + 1] != '(') return null;
                var close = text.IndexOf(')', i + 2);
                if (close < 0) return null;
                var inner = text[(i + 2)..close].Trim();
                string destination;
                var rest = string.Empty;
                if (inner.StartsWith('<') && inner.IndexOf('>', StringComparison.Ordinal) is var angle and > 0)
                {
                    destination = inner[1..angle];
                    rest = inner[(angle + 1)..].Trim();
                }
                else
                {
                    var space = inner.IndexOfAny([' ', '\t']);
                    destination = space > 0 ? inner[..space] : inner;
                    rest = space > 0 ? inner[space..].Trim() : string.Empty;
                }
                string? title = null;
                if (rest.Length >= 2 && (rest[0], rest[^1]) is ('"', '"') or ('\'', '\'') or ('(', ')'))
                {
                    title = rest[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal);
                }
                return new InlineLink(open, close + 1 - open, open + 1, i - open - 1, destination, title, false, false);
            }
        }
        return null;
    }

    private static int Count(string text, int i, char c)
    {
        var count = 0;
        while (i + count < text.Length && text[i + count] == c) count++;
        return count;
    }

    private static int CloseTicks(string text, int from, int length)
    {
        for (var i = from; i < text.Length; i++)
        {
            if (text[i] != '`') continue;
            var count = Count(text, i, '`');
            if (count == length) return i;
            i += count - 1;
        }
        return -1;
    }
}
