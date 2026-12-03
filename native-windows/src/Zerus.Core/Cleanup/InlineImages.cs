using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Zerus.Core.Cleanup;

/// <summary>
/// One image occurrence in a note body (<c>NativeInlineImage</c>): an
/// occurrence rather than a file name, so removing one of two identical
/// images leaves the other and every surrounding byte. <see cref="Start"/>
/// and <see cref="Length"/> are UTF-16 offsets into the body, as
/// <c>NSRange</c> is; a linked image covers its enclosing link.
/// <see cref="Exact"/> is false when the Apple parse of this occurrence
/// (caption, title, reference-style destination, container blocks) is not
/// certain; such an occurrence is listed but cannot be removed here.
/// </summary>
public sealed record InlineImage(int Start, int Length, int ImageStart, int ImageLength, string Markdown, string Reference, string Caption, string? Title, bool Exact)
{
    public string Id => Start.ToString(CultureInfo.InvariantCulture) + ":" + Length.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Port of <c>NativeInlineImage.occurrences(in:)</c>
/// (native-ios/Sources/NativeImageLifecycle.swift) and
/// <c>NativeImageMarkup.htmlImages</c>. The Apple version walks the
/// swift-markdown tree; this one starts from <see cref="MoveMarkdown"/>'s
/// CommonMark scan (which already excludes code, comments and raw HTML
/// literals and flags ambiguous spans) and rebuilds each image's full span.
/// </summary>
public static partial class InlineImages
{
    public static IReadOnlyList<InlineImage> Occurrences(string source)
    {
        if (!source.Contains("![", StringComparison.Ordinal) && source.IndexOf("<img", StringComparison.OrdinalIgnoreCase) < 0)
        {
            return [];
        }
        var links = MoveMarkdown.Links(source);
        var result = new List<InlineImage>();
        var exactLines = !MoveMarkdown.HasUnicodeLineSeparators(source);
        var images = links.Where(link => link.Image && link.Kind == MoveLinkKind.Destination).Select(link => Markdown(source, link, links, exactLines)).OfType<InlineImage>().ToList();
        result.AddRange(EmptyCaptions(source, images));
        result.AddRange(Html(source, links, exactLines));
        result.AddRange(References(source, links, result));
        return result.OrderBy(image => image.Start).ToList();
    }

    // ---- ![caption](destination "title") ----

    private static InlineImage? Markdown(string text, MoveLink link, List<MoveLink> links, bool exactLines)
    {
        var angle = link.Start > 0 && text[link.Start - 1] == '<';
        var open = (angle ? link.Start - 1 : link.Start) - 1;
        while (open >= 0 && text[open] is ' ' or '\t' or '\n' or '\r') open--;
        if (open < 1 || text[open] != '(' || text[open - 1] != ']') return null;
        var bang = -1;
        for (var index = open - 2; index >= 0; index--)
        {
            if (text[index] == '!' && index + 1 < text.Length && text[index + 1] == '[' && !Escaped(text, index) && LabelEnd(text, index + 1) == open)
            {
                bang = index;
                break;
            }
        }
        if (bang < 0 || Close(text, link.Start + link.Length + (angle ? 1 : 0)) is not { } close) return null;
        var imageEnd = close.End;
        var label = text[(bang + 2)..(open - 1)];
        var (caption, plain) = PlainText(label);
        var exact = plain && close.TitleExact && exactLines && !links.Any(other => other.Uncertain && other.Start < imageEnd && other.Start + other.Length > bang);
        var start = bang;
        var end = imageEnd;
        // [![caption](image)](link): the enclosing link is the occurrence.
        if (bang > 0 && text[bang - 1] == '[' && !Escaped(text, bang - 1) && imageEnd + 1 < text.Length && text[imageEnd] == ']' && text[imageEnd + 1] == '(')
        {
            var outer = links.FirstOrDefault(other => other.Kind == MoveLinkKind.Destination && !other.Image && other.Start > imageEnd + 1
                && text[(imageEnd + 2)..other.Start].All(c => c is ' ' or '\t' or '\n' or '\r' or '<'));
            if (outer is not null && Close(text, outer.Start + outer.Length + (text[outer.Start - 1] == '<' ? 1 : 0)) is { } outerClose)
            {
                start = bang - 1;
                end = outerClose.End;
                exact &= !outer.Uncertain;
            }
        }
        return new InlineImage(start, end - start, bang, imageEnd - bang, text[start..end], link.Value, caption, close.Title, exact);
    }

    /// <summary>
    /// <see cref="MoveMarkdown"/> reports every <c>![](…)</c> as uncertain
    /// because Foundation's link parser (which moves rely on) may skip an
    /// empty label; swift-markdown, which finds image occurrences, always
    /// reads it as an image. Such images are checked again with a one-letter
    /// placeholder caption, so any other uncertainty (containers, titles,
    /// destinations) still counts.
    /// </summary>
    private static List<InlineImage> EmptyCaptions(string source, List<InlineImage> images)
    {
        var empty = images.Where(image => !image.Exact && image.Caption.Length == 0 && source[image.ImageStart + 2] == ']').Select(image => image.ImageStart + 2).Order().ToList();
        if (empty.Count == 0) return images;
        var probe = new StringBuilder(source);
        for (var index = empty.Count - 1; index >= 0; index--) probe.Insert(empty[index], 'x');
        var text = probe.ToString();
        var links = MoveMarkdown.Links(text);
        var exactLines = !MoveMarkdown.HasUnicodeLineSeparators(source);
        var checks = links.Where(link => link.Image && link.Kind == MoveLinkKind.Destination).Select(link => Markdown(text, link, links, exactLines)).OfType<InlineImage>()
            .ToDictionary(image => image.ImageStart);
        return images.Select(image =>
        {
            if (!empty.Contains(image.ImageStart + 2)) return image;
            var shifted = image.ImageStart + empty.Count(position => position < image.ImageStart);
            return checks.TryGetValue(shifted, out var check) && check.Exact && check.Caption == "x" && check.Reference == image.Reference && check.ImageLength == image.ImageLength + 1
                ? image with { Exact = true }
                : image;
        }).ToList();
    }

    /// <summary>The index after the label's closing bracket (MoveMarkdown's
    /// own bracket rule), or -1.</summary>
    private static int LabelEnd(string text, int open)
    {
        var index = open + 1;
        var depth = 1;
        while (index < text.Length && depth > 0)
        {
            var c = text[index];
            if (c == '\\')
            {
                index += 2;
                continue;
            }
            if (c == '[') depth++;
            if (c == ']') depth--;
            index++;
        }
        return depth == 0 ? index : -1;
    }

    private readonly record struct Closing(int End, string? Title, bool TitleExact);

    /// <summary>From just after a destination: an optional title, then <c>)</c>.</summary>
    private static Closing? Close(string text, int position)
    {
        static bool Space(char c) => c is ' ' or '\t' or '\n' or '\r';
        while (position < text.Length && Space(text[position])) position++;
        string? title = null;
        var titleExact = true;
        if (position < text.Length && text[position] is '"' or '\'' or '(')
        {
            var closer = text[position] == '(' ? ')' : text[position];
            var builder = new StringBuilder();
            var index = position + 1;
            while (index < text.Length && text[index] != closer)
            {
                if (text[index] == '\\' && index + 1 < text.Length && char.IsAsciiLetterOrDigit(text[index + 1]) == false && text[index + 1] < 128 && !char.IsWhiteSpace(text[index + 1]))
                {
                    builder.Append(text[index + 1]);
                    index += 2;
                    continue;
                }
                if (text[index] is '&' or '\n' or '\r') titleExact = false;
                builder.Append(text[index]);
                index++;
            }
            if (index >= text.Length) return null;
            title = builder.Length == 0 ? null : builder.ToString();
            position = index + 1;
            while (position < text.Length && Space(text[position])) position++;
        }
        return position < text.Length && text[position] == ')' ? new Closing(position + 1, title, titleExact) : null;
    }

    /// <summary><c>Image.plainText</c> for labels made of plain text and
    /// backslash escapes; false when inline markup could change it.</summary>
    private static (string Text, bool Exact) PlainText(string label)
    {
        var builder = new StringBuilder(label.Length);
        var exact = true;
        for (var index = 0; index < label.Length; index++)
        {
            var c = label[index];
            if (c == '\\' && index + 1 < label.Length && label[index + 1] < 128 && char.IsAsciiLetterOrDigit(label[index + 1]) == false && !char.IsWhiteSpace(label[index + 1]) && !char.IsControl(label[index + 1]))
            {
                builder.Append(label[++index]);
                continue;
            }
            if (c is '*' or '`' or '<' or '&' or '[' or ']' or '~' or '\n' or '\r')
            {
                exact = false;
            }
            else if (c == '_' && !(index > 0 && index + 1 < label.Length && char.IsLetterOrDigit(label[index - 1]) && char.IsLetterOrDigit(label[index + 1])))
            {
                exact = false;
            }
            builder.Append(c);
        }
        return (builder.ToString(), exact);
    }

    private static bool Escaped(string text, int index)
    {
        var slashes = 0;
        for (var cursor = index - 1; cursor >= 0 && text[cursor] == '\\'; cursor--) slashes++;
        return slashes % 2 == 1;
    }

    // ---- <img> in HTML blocks and inline HTML ----

    private static IEnumerable<InlineImage> Html(string text, List<MoveLink> links, bool exactLines)
    {
        var blocks = new HashSet<int>();
        foreach (var link in links.Where(link => link.Image && link.Kind == MoveLinkKind.Html))
        {
            var tagStart = text.LastIndexOf("<img", link.Start, StringComparison.OrdinalIgnoreCase);
            if (tagStart < 0) continue;
            var match = ImageTag().Match(text, tagStart);
            if (!match.Success || match.Index != tagStart || match.Index + match.Length <= link.Start) continue;
            var exact = !link.Uncertain && exactLines;
            if (HtmlBlock(text, tagStart) is { } block)
            {
                // An HTML block is an occurrence only when it holds nothing
                // but images (NativeImageMarkup.htmlImages).
                if (!blocks.Add(block.Start)) continue;
                var raw = text[block.Start..block.End];
                foreach (var (offset, length, value) in BlockImages(raw))
                {
                    var start = block.Start + offset;
                    var blockExact = exact && !links.Any(other => other.Uncertain && other.Start >= block.Start && other.Start < block.End);
                    yield return new InlineImage(start, length, start, length, text.Substring(start, length), value.Reference, value.Caption, value.Title, blockExact);
                }
                continue;
            }
            if (Markup(match.Value) is not { } image) continue;
            var outerStart = tagStart;
            var outerEnd = tagStart + match.Length;
            if (tagStart > 0 && text[tagStart - 1] == '[' && !Escaped(text, tagStart - 1) && outerEnd + 1 < text.Length && text[outerEnd] == ']' && text[outerEnd + 1] == '(')
            {
                var outer = links.FirstOrDefault(other => other.Kind == MoveLinkKind.Destination && !other.Image && other.Start > outerEnd + 1
                    && text[(outerEnd + 2)..other.Start].All(c => c is ' ' or '\t' or '\n' or '\r' or '<'));
                if (outer is not null && Close(text, outer.Start + outer.Length + (text[outer.Start - 1] == '<' ? 1 : 0)) is { } close)
                {
                    outerStart = tagStart - 1;
                    outerEnd = close.End;
                    exact &= !outer.Uncertain;
                }
            }
            yield return new InlineImage(outerStart, outerEnd - outerStart, tagStart, match.Length, text[outerStart..outerEnd], image.Reference, image.Caption, image.Title, exact);
        }
    }

    /// <summary>The HTML block (CommonMark types 6 and 7, which end at a
    /// blank line) containing <paramref name="position"/>, or null when it
    /// is inline HTML in a paragraph. Blocks of types 1–5 (script, comments…)
    /// count as blocks too; they never hold only images.</summary>
    private static (int Start, int End)? HtmlBlock(string text, int position)
    {
        var lines = MoveMarkdown.Lines(text);
        var line = lines.FindIndex(item => position >= item.Start && position < item.End);
        if (line < 0) return null;
        var first = line;
        while (first > 0 && !Blank(text, lines[first - 1])) first--;
        var content = text[lines[first].Start..lines[first].ContentEnd];
        var indent = 0;
        while (indent < content.Length && indent < 4 && content[indent] == ' ') indent++;
        if (indent > 3 || indent >= content.Length || content[indent] != '<') return null;
        var opening = content[indent..];
        if (!BlockStart().IsMatch(opening) && !SingleTag().IsMatch(opening)) return null;
        var last = line;
        while (last + 1 < lines.Count && !Blank(text, lines[last + 1])) last++;
        return (lines[first].Start, lines[last].End);
    }

    private static bool Blank(string text, MoveMarkdown.TextLine line) =>
        text[line.Start..line.ContentEnd].All(c => c is ' ' or '\t');

    private static List<(int Offset, int Length, ImageMarkup Value)> BlockImages(string raw)
    {
        var images = new List<(int, int, ImageMarkup)>();
        var cursor = 0;
        foreach (Match match in ImageTag().Matches(raw))
        {
            if (!string.IsNullOrWhiteSpace(raw[cursor..match.Index]) || Markup(match.Value) is not { } value) return [];
            images.Add((match.Index, match.Length, value));
            cursor = match.Index + match.Length;
        }
        return string.IsNullOrWhiteSpace(raw[cursor..]) ? images : [];
    }

    internal sealed record ImageMarkup(string Reference, string Caption, string? Title);

    /// <summary><c>NativeImageMarkup(html:)</c>: one <c>img</c> element with
    /// only <c>src</c>, <c>alt</c>, <c>title</c>, <c>width</c> and
    /// <c>height</c>, a non-empty source and sizes from 1 to 8192.</summary>
    internal static ImageMarkup? Markup(string html)
    {
        var match = ImageTag().Match(html);
        if (!match.Success || match.Index != 0 || match.Length != html.Length) return null;
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        var position = 4;
        var end = html.Length - 1;
        static bool Space(char c) => c is '\t' or '\n' or '\f' or '\r' or ' ';
        while (position < end)
        {
            while (position < end && (Space(html[position]) || html[position] == '/')) position++;
            var beginning = position;
            while (position < end && !(Space(html[position]) || html[position] is '/' or '=' or '>')) position++;
            if (position <= beginning) break;
            var key = html[beginning..position].ToLowerInvariant();
            while (position < end && Space(html[position])) position++;
            var value = string.Empty;
            if (position < end && html[position] == '=')
            {
                position++;
                while (position < end && Space(html[position])) position++;
                var quote = position < end ? html[position] : '\0';
                var quoted = quote is '"' or '\'';
                if (quoted) position++;
                var start = position;
                while (position < end && (quoted ? html[position] != quote : !(Space(html[position]) || html[position] == '>'))) position++;
                value = WebUtility.HtmlDecode(html[start..position]);
                if (quoted) position++;
            }
            attributes.TryAdd(key, value);
        }
        if (attributes.Keys.Any(key => key is not ("src" or "alt" or "title" or "width" or "height"))
            || !attributes.TryGetValue("src", out var reference) || reference.Length == 0)
        {
            return null;
        }
        foreach (var name in new[] { "width", "height" })
        {
            if (attributes.TryGetValue(name, out var size) && !(int.TryParse(size, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= 8192))
            {
                return null;
            }
        }
        var title = attributes.GetValueOrDefault("title") ?? string.Empty;
        return new ImageMarkup(reference, attributes.GetValueOrDefault("alt") ?? string.Empty, title.Length == 0 ? null : title);
    }

    // ---- ![caption][label] ----

    /// <summary>Reference-style images whose label names a definition. They
    /// are listed (never exactly: code spans and container blocks are not
    /// rebuilt for them) with the definition's destination.</summary>
    private static IEnumerable<InlineImage> References(string text, List<MoveLink> links, List<InlineImage> found)
    {
        var lines = MoveMarkdown.Lines(text);
        var definitions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var link in links.Where(link => link.Kind == MoveLinkKind.Destination && !link.Image))
        {
            var line = lines.FirstOrDefault(item => link.Start >= item.Start && link.Start < item.End);
            if (Definition().Match(text[line.Start..link.Start]) is { Success: true } match)
            {
                definitions.TryAdd(Normalize(match.Groups[1].Value), link.Value);
            }
        }
        if (definitions.Count == 0) yield break;
        var fence = false;
        foreach (var line in lines)
        {
            var content = text[line.Start..line.ContentEnd];
            if (Fence().IsMatch(content))
            {
                fence = !fence;
                continue;
            }
            if (fence) continue;
            foreach (Match match in ReferenceImage().Matches(content))
            {
                var start = line.Start + match.Index;
                if (Escaped(text, start) || found.Any(image => start >= image.Start && start < image.Start + image.Length)) continue;
                if (content[..match.Index].Count(c => c == '`') % 2 == 1) continue;
                var label = match.Groups[1].Value;
                var key = Normalize(match.Groups[2].Success && match.Groups[2].Value.Length > 0 ? match.Groups[2].Value : label);
                if (!definitions.TryGetValue(key, out var reference)) continue;
                var (caption, _) = PlainText(label);
                yield return new InlineImage(start, match.Length, start, match.Length, match.Value, reference, caption, null, false);
            }
        }
    }

    private static string Normalize(string label) =>
        string.Join(' ', label.Split([' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant().ToLowerInvariant();

    [GeneratedRegex("""(?is)<img\b(?:[^>"']|"[^"]*"|'[^']*')*>""")]
    private static partial Regex ImageTag();

    /// <summary>A complete single open or closing tag on the line (type 7).</summary>
    [GeneratedRegex("""^(?:<[A-Za-z][A-Za-z0-9-]*(?:\s+[A-Za-z_:][A-Za-z0-9_.:-]*(?:\s*=\s*(?:[^\s"'=<>`]+|'[^']*'|"[^"]*"))?)*\s*/?>|</[A-Za-z][A-Za-z0-9-]*\s*>)\s*$""")]
    private static partial Regex SingleTag();

    /// <summary>HTML block starts of types 1–6.</summary>
    [GeneratedRegex("""^(?:<(?:script|pre|style|textarea)(?:\s|>|$)|<!--|<\?|<![A-Za-z]|<!\[CDATA\[|</?(?:address|article|aside|base|basefont|blockquote|body|caption|center|col|colgroup|dd|details|dialog|dir|div|dl|dt|fieldset|figcaption|figure|footer|form|frame|frameset|h1|h2|h3|h4|h5|h6|head|header|hr|html|iframe|legend|li|link|main|menu|menuitem|nav|noframes|ol|optgroup|option|p|param|search|section|summary|table|tbody|td|tfoot|th|thead|title|tr|track|ul)(?:\s|/?>|$))""", RegexOptions.IgnoreCase)]
    private static partial Regex BlockStart();

    [GeneratedRegex(@"^ {0,3}\[([^\]]+)\]:\s*<?$")]
    private static partial Regex Definition();

    [GeneratedRegex(@"!\[((?:\\.|[^\[\]\\])*)\](?:\[((?:\\.|[^\[\]\\])*)\])?(?!\()")]
    private static partial Regex ReferenceImage();

    [GeneratedRegex("^ {0,3}(```|~~~)")]
    private static partial Regex Fence();
}
