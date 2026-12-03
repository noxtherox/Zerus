using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Zerus.Core;

internal enum MoveLinkKind
{
    Destination,
    Html,
    Wiki,
}

/// <summary>A link span in a note body (<c>MarkdownMoveLinks.Link</c>).
/// <see cref="Uncertain"/> marks a span whose treatment by the Apple apps
/// depends on swift-markdown parsing details this port does not reproduce
/// exactly; callers must refuse rather than edit it.</summary>
internal sealed record MoveLink(int Start, int Length, string Value, MoveLinkKind Kind, bool Table = false, bool Image = false, bool Uncertain = false)
{
    public string Replacement(string value) => Kind switch
    {
        MoveLinkKind.Html => value.Replace("&", "&amp;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal).Replace("'", "&#39;", StringComparison.Ordinal),
        MoveLinkKind.Wiki when Table => MoveMarkdown.EscapePipes(value),
        _ => value,
    };
}

/// <summary>
/// Port of <c>MarkdownMoveLinks</c> (native-ios/Sources/MarkdownMoveLinks.swift).
/// The textual scan (wiki links, inline destinations, HTML attributes, tables)
/// is ported exactly. The Apple version also asks swift-markdown/cmark which
/// ranges are code, HTML blocks or image labels, and Foundation's Markdown
/// parser whether a candidate really is a link. Those answers are rebuilt
/// here from the CommonMark block and inline rules; wherever the rebuilt
/// answer could differ (container blocks, multi-line code spans, reference
/// definitions, unusual labels or destinations) the affected spans are
/// reported as uncertain instead of guessed.
/// </summary>
internal static partial class MoveMarkdown
{
    internal readonly record struct TextLine(int Start, int ContentEnd, int End);

    private enum LineKind
    {
        Blank,
        Text,
        Heading,
        Fence,
        Html,
        Code,
        Thematic,
        Table,
        Uncertain,
    }

    private enum Verdict
    {
        NotLink,
        Link,
        Maybe,
    }

    private readonly record struct Destination(int Start, int End, bool Angle);

    private enum DefinitionKind
    {
        Maybe,
        Yes,
    }

    /// <summary>Lines ending in LF, CRLF or CR (cmark's line endings).</summary>
    internal static List<TextLine> Lines(string text)
    {
        var lines = new List<TextLine>();
        var position = 0;
        while (position < text.Length)
        {
            var end = position;
            while (end < text.Length && text[end] is not ('\n' or '\r')) end++;
            var next = end;
            if (next < text.Length) next += text[next] == '\r' && next + 1 < text.Length && text[next + 1] == '\n' ? 2 : 1;
            lines.Add(new TextLine(position, end, next));
            position = next;
        }
        return lines;
    }

    /// <summary><c>NSString.lineRange</c> lines: like <see cref="Lines"/>,
    /// but U+0085, U+2028 and U+2029 also end a line. cmark does not treat
    /// them as line breaks, so its line numbers can differ.</summary>
    internal static List<TextLine> FoundationLines(string text)
    {
        var lines = new List<TextLine>();
        var position = 0;
        while (position < text.Length)
        {
            var end = position;
            while (end < text.Length && text[end] is not ('\n' or '\r' or '\u0085' or '\u2028' or '\u2029')) end++;
            var next = end;
            if (next < text.Length) next += text[next] == '\r' && next + 1 < text.Length && text[next + 1] == '\n' ? 2 : 1;
            lines.Add(new TextLine(position, end, next));
            position = next;
        }
        return lines;
    }

    /// <summary>NSString line breaking also ends lines at these separators,
    /// which shifts the Apple apps' cmark line mapping.</summary>
    internal static bool HasUnicodeLineSeparators(string text) =>
        text.AsSpan().IndexOfAny('\u0085', '\u2028', '\u2029') >= 0;

    internal static string EscapePipes(string value)
    {
        var output = new StringBuilder(value.Length);
        var slashes = 0;
        foreach (var c in value)
        {
            if (c == '|' && slashes % 2 == 0) output.Append('\\');
            output.Append(c);
            slashes = c == '\\' ? slashes + 1 : 0;
        }
        return output.ToString();
    }

    internal static string Replacing(string source, IEnumerable<(MoveLink Link, string Value)> edits)
    {
        var output = new StringBuilder(source);
        foreach (var (link, value) in edits.OrderByDescending(edit => edit.Link.Start))
        {
            output.Remove(link.Start, link.Length).Insert(link.Start, link.Replacement(value));
        }
        return output.ToString();
    }

    internal static List<MoveLink> Links(string source) => new Scanner(source).Links();

    /// <summary>
    /// The lines of the first level-1 heading that is a direct child of the
    /// document (ATX or setext), as <c>NativeNoteRename.content</c> finds it
    /// with swift-markdown. Null when there is none. Throws when the answer
    /// depends on container or HTML parsing this port does not reproduce.
    /// </summary>
    internal static (int FirstLine, int LastLine)? FirstTitleHeading(string body) => new Scanner(body).FirstTitleHeading();

    // ---- FencedCode.blocks and MarkdownTable.blocks (exact ports) ----

    /// <summary>FencedCode.blocks ranges (the Apple apps' own fence rule,
    /// used to exclude tables).</summary>
    private static List<(int Start, int End)> FencedRanges(string text, List<TextLine> lines)
    {
        var output = new List<(int, int)>();
        if (!text.Contains("```", StringComparison.Ordinal) && !text.Contains("~~~", StringComparison.Ordinal))
        {
            return output;
        }
        var index = 0;
        while (index < lines.Count)
        {
            if (FenceOpening(LineText(text, lines[index])) is not { } fence)
            {
                index++;
                continue;
            }
            var closing = index + 1;
            while (closing < lines.Count && !IsFenceClosing(LineText(text, lines[closing]), fence.Marker, fence.Length)) closing++;
            var closed = closing < lines.Count;
            var end = closed ? lines[closing].ContentEnd : text.Length;
            output.Add((lines[index].Start, end));
            index = closed ? closing + 1 : lines.Count;
        }
        return output;
    }

    private static (char Marker, int Length, int Indent)? FenceOpening(string line)
    {
        var match = FenceOpen().Match(line);
        if (!match.Success)
        {
            return null;
        }
        var fence = match.Groups[2].Value;
        var info = AppleText.TrimWhitespace(line[match.Length..]);
        return fence[0] == '`' && info.Contains('`', StringComparison.Ordinal) ? null : (fence[0], fence.Length, match.Groups[1].Length);
    }

    private static bool IsFenceClosing(string candidate, char marker, int length)
    {
        var indentation = candidate.Length - candidate.TrimStart(' ').Length;
        var trimmed = AppleText.TrimWhitespace(candidate);
        return indentation <= 3 && trimmed.Length >= length && trimmed.All(c => c == marker);
    }

    private static List<(int Start, int End)> TableRanges(string text, List<TextLine> lines, List<(int Start, int End)> excluding)
    {
        var output = new List<(int, int)>();
        if (!text.Contains('|', StringComparison.Ordinal))
        {
            return output;
        }
        bool Excluded(int index) => excluding.Any(range => Math.Max(range.Start, lines[index].Start) < Math.Min(range.End, lines[index].End));
        var index = 0;
        while (index + 1 < lines.Count)
        {
            var line = LineText(text, lines[index]);
            if (!line.Contains('|', StringComparison.Ordinal) || Excluded(index) || Excluded(index + 1) || StartsBlock().IsMatch(line))
            {
                index++;
                continue;
            }
            var header = SplitRow(line);
            var delimiter = SplitRow(LineText(text, lines[index + 1]));
            if (header.Count == 0 || header.Count != delimiter.Count || !delimiter.All(cell => DelimiterCell().IsMatch(cell)))
            {
                index++;
                continue;
            }
            var endIndex = index + 2;
            while (endIndex < lines.Count && !Excluded(endIndex)
                && AppleText.TrimWhitespace(LineText(text, lines[endIndex])).Length > 0
                && !StartsBlock().IsMatch(LineText(text, lines[endIndex])))
            {
                endIndex++;
            }
            // The optional width marker above a table only widens the range
            // over a masked comment and blank lines; it never matters here.
            output.Add((lines[index].Start, lines[endIndex - 1].ContentEnd));
            index = endIndex;
        }
        return output;
    }

    private static List<string> SplitRow(string raw)
    {
        var line = AppleText.TrimWhitespace(raw);
        var cells = new List<string>();
        var cell = new StringBuilder();
        var slashes = 0;
        var endedWithPipe = false;
        foreach (var c in line)
        {
            if (c == '|' && slashes % 2 == 0)
            {
                cells.Add(cell.ToString());
                cell.Clear();
                endedWithPipe = true;
            }
            else
            {
                if (c == '|') cell.Remove(cell.Length - 1, 1);
                cell.Append(c);
                endedWithPipe = false;
            }
            slashes = c == '\\' ? slashes + 1 : 0;
        }
        cells.Add(cell.ToString());
        if (line.StartsWith('|')) cells.RemoveAt(0);
        if (endedWithPipe) cells.RemoveAt(cells.Count - 1);
        return cells.Select(AppleText.TrimWhitespace).ToList();
    }

    private static string LineText(string text, TextLine line) => text[line.Start..line.ContentEnd];

    // ---- URL normalization (Foundation's Markdown link URL / destinationURL) ----

    private static bool IsUrlCharacter(char c) =>
        char.IsAsciiLetterOrDigit(c) || "-._~:/?#@!$&'()*+,;=%".Contains(c, StringComparison.Ordinal);

    private static bool HasMalformedEscape(string value)
    {
        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] == '%' && (index + 2 >= value.Length || !char.IsAsciiHexDigit(value[index + 1]) || !char.IsAsciiHexDigit(value[index + 2])))
            {
                return true;
            }
        }
        return false;
    }

    private static string EncodeInvalid(string value) =>
        AppleText.PercentEncode(value, rune => rune.IsAscii && IsUrlCharacter((char)rune.Value));

    /// <summary>The URL string Foundation's Markdown parser makes of a link
    /// destination. Exact for plain URL text; anything that relies on
    /// CommonMark escapes/entities or Foundation's repair of invalid
    /// characters is reported as uncertain (with a best guess).</summary>
    private static (string Value, bool Uncertain) MarkdownUrl(string destination)
    {
        var uncertain = destination.Contains('\\', StringComparison.Ordinal)
            || destination.Contains('&', StringComparison.Ordinal)
            || destination.Count(c => c == '#') > 1
            || HasMalformedEscape(destination)
            || !destination.All(IsUrlCharacter);
        return (uncertain ? EncodeInvalid(destination) : destination, uncertain);
    }

    /// <summary><c>htmlDecoded</c>: entity decoding, then
    /// <c>destinationURL</c>'s strict parse or invalid-character escaping.</summary>
    private static (string Value, bool Uncertain) HtmlUrl(string raw)
    {
        var uncertain = false;
        var decoded = raw;
        if (raw.Contains('&', StringComparison.Ordinal))
        {
            var matched = 0;
            decoded = HtmlEntity().Replace(raw, match =>
            {
                matched++;
                var value = WebUtility.HtmlDecode(match.Value);
                if (value == match.Value) uncertain = true;
                return value;
            });
            if (matched != raw.Count(c => c == '&')) uncertain = true;
        }
        if (decoded.Count(c => c == '#') > 1 || decoded.Any(c => c < 0x80 && c != ' ' && !IsUrlCharacter(c)))
        {
            uncertain = true;
        }
        if (decoded.All(IsUrlCharacter) && !HasMalformedEscape(decoded))
        {
            return (decoded, uncertain);
        }
        var encoded = EncodeInvalid(decoded);
        return (LoneEscape().Replace(encoded, "%25"), uncertain);
    }

    // ---- The scanner ----

    private sealed partial class Scanner
    {
        private readonly string _text;
        private readonly int _length;
        private readonly List<TextLine> _lines;
        private readonly LineKind[] _kinds;
        private readonly bool[] _containerBefore;
        private readonly bool[] _uncertainLine;
        private readonly bool[] _code;
        private readonly bool[] _masked;
        private readonly bool[] _uncertain;
        private readonly bool[] _imageLabels;
        private readonly List<(int Start, int End)> _tables;
        private readonly Dictionary<int, (DefinitionKind Kind, string Label)> _definitions = [];
        private readonly List<MoveLink> _links = [];

        public Scanner(string text)
        {
            _text = text;
            _length = text.Length;
            _lines = Lines(text);
            _kinds = new LineKind[_lines.Count];
            _containerBefore = new bool[_lines.Count];
            _uncertainLine = new bool[_lines.Count];
            _code = new bool[_length];
            _masked = new bool[_length];
            _uncertain = new bool[_length];
            _imageLabels = new bool[_length];
            _tables = TableRanges(text, _lines, FencedRanges(text, _lines));
            ClassifyBlocks();
            MarkCodeSpans();
            ClassifyDefinitions();
            if (HasUnicodeLineSeparators(text))
            {
                Array.Fill(_uncertain, true);
            }
            MarkImageLabels();
            MarkHtml();
        }

        // ---- Blocks ----

        private void ClassifyBlocks()
        {
            var previous = LineKind.Blank;
            var containerSeen = false;
            var indentedCode = false;
            var index = 0;
            while (index < _lines.Count)
            {
                _containerBefore[index] = containerSeen;
                var line = _lines[index];
                var content = LineText(_text, line);
                if (content.All(c => c is ' ' or '\t'))
                {
                    _kinds[index++] = previous = LineKind.Blank;
                    continue;
                }
                if (Indentation(content) >= 4)
                {
                    if (indentedCode)
                    {
                        MarkCode(line.Start, line.ContentEnd);
                        _kinds[index++] = previous = LineKind.Code;
                    }
                    else if (previous == LineKind.Text)
                    {
                        // Paragraph (or lazy list) continuation, never code.
                        // Inside a list item this may still open a fence or
                        // an HTML block, which is only resolved by cmark.
                        if (containerSeen && ContainerBlock(index) is { } skipped)
                        {
                            index = skipped;
                            previous = LineKind.Uncertain;
                            continue;
                        }
                        _kinds[index++] = LineKind.Text;
                    }
                    else if (containerSeen || previous is LineKind.Table or LineKind.Uncertain)
                    {
                        // List-item content or indented code: cmark decides.
                        MarkUncertainLines(index, index);
                        _kinds[index++] = previous = LineKind.Uncertain;
                    }
                    else
                    {
                        indentedCode = true;
                        MarkCode(line.Start, line.ContentEnd);
                        _kinds[index++] = previous = LineKind.Code;
                    }
                    continue;
                }
                indentedCode = false;
                if (FenceOpening(content) is { } fence)
                {
                    index = ConsumeFence(index, fence.Marker, fence.Length, fence.Indent);
                    previous = LineKind.Fence;
                    continue;
                }
                if (QuoteFence().Match(content) is { Success: true } quoted && FenceOpening(quoted.Groups[1].Value) is { } inner)
                {
                    index = ConsumeQuoteFence(index, inner.Marker, inner.Length);
                    previous = LineKind.Fence;
                    continue;
                }
                if (HtmlBlockType(content, previous == LineKind.Text) is { } type)
                {
                    index = ConsumeHtml(index, type, uncertain: false);
                    previous = LineKind.Html;
                    continue;
                }
                if (AtxHeading().IsMatch(content))
                {
                    _kinds[index++] = previous = LineKind.Heading;
                    continue;
                }
                if (ThematicBreak().IsMatch(content))
                {
                    _kinds[index++] = previous = LineKind.Thematic;
                    continue;
                }
                if (previous == LineKind.Text && SetextUnderline().IsMatch(content))
                {
                    _kinds[index++] = previous = LineKind.Heading;
                    continue;
                }
                if (_tables.Any(range => line.Start >= range.Start && line.Start < range.End))
                {
                    _kinds[index++] = previous = LineKind.Table;
                    continue;
                }
                if (ContainerMarker().IsMatch(content))
                {
                    containerSeen = true;
                    _containerBefore[index] = true;
                    if (ContainerBlock(index) is { } skipped)
                    {
                        index = skipped;
                        previous = LineKind.Uncertain;
                        continue;
                    }
                }
                _kinds[index++] = previous = LineKind.Text;
            }
        }

        private static int Indentation(string content)
        {
            var column = 0;
            foreach (var c in content)
            {
                if (c == ' ') column++;
                else if (c == '\t') column += 4 - (column % 4);
                else break;
            }
            return column;
        }

        /// <summary>A fence or HTML block that starts inside a list item or
        /// block quote. Marks it uncertain and returns the next line.</summary>
        private int? ContainerBlock(int index)
        {
            var content = LineText(_text, _lines[index]);
            var rest = content[ContainerPrefix().Match(content).Length..];
            if (FenceOpening(rest) is { } fence)
            {
                var closing = index + 1;
                while (closing < _lines.Count)
                {
                    var candidate = LineText(_text, _lines[closing]);
                    if (IsFenceClosing(AppleText.TrimWhitespace(candidate[ContainerPrefix().Match(candidate).Length..]), fence.Marker, fence.Length)) break;
                    closing++;
                }
                var last = Math.Min(closing, _lines.Count - 1);
                MarkUncertainLines(index, last);
                return last + 1;
            }
            if (HtmlBlockType(rest, interruptsParagraph: false) is not null)
            {
                var last = index;
                while (last + 1 < _lines.Count && !LineText(_text, _lines[last + 1]).All(c => c is ' ' or '\t')) last++;
                MarkUncertainLines(index, last);
                return last + 1;
            }
            return null;
        }

        private int ConsumeFence(int index, char marker, int length, int indent)
        {
            var closing = index + 1;
            var shallower = false;
            while (closing < _lines.Count)
            {
                var candidate = LineText(_text, _lines[closing]);
                if (IsFenceClosing(candidate, marker, length)) break;
                if (indent > 0 && candidate.Trim().Length > 0 && candidate.Length - candidate.TrimStart(' ').Length < indent) shallower = true;
                closing++;
            }
            var last = Math.Min(closing, _lines.Count - 1);
            if (shallower)
            {
                // An indented fence is probably inside a list item; a less
                // indented line would end that item, and the fence with it.
                MarkUncertainLines(index, last);
            }
            else
            {
                MarkCode(_lines[index].Start, closing < _lines.Count ? _lines[closing].ContentEnd : _length);
                for (var line = index; line <= last; line++) _kinds[line] = LineKind.Fence;
            }
            return last + 1;
        }

        private int ConsumeQuoteFence(int index, char marker, int length)
        {
            var line = index + 1;
            while (line < _lines.Count)
            {
                var content = LineText(_text, _lines[line]);
                var quote = QuotePrefix().Match(content);
                if (!quote.Success) break;
                var inner = content[quote.Length..];
                if (inner.StartsWith('>') || inner.StartsWith('\t'))
                {
                    var last = line;
                    while (last + 1 < _lines.Count && QuotePrefix().IsMatch(LineText(_text, _lines[last + 1]))) last++;
                    MarkUncertainLines(index, last);
                    return last + 1;
                }
                if (IsFenceClosing(inner, marker, length))
                {
                    MarkCode(_lines[index].Start, _lines[line].ContentEnd);
                    for (var kind = index; kind <= line; kind++) _kinds[kind] = LineKind.Fence;
                    return line + 1;
                }
                line++;
            }
            // A line outside the quote ends the quote and its fence.
            MarkCode(_lines[index].Start, _lines[line - 1].ContentEnd);
            for (var kind = index; kind < line; kind++) _kinds[kind] = LineKind.Fence;
            return line;
        }

        private int ConsumeHtml(int index, int type, bool uncertain)
        {
            var last = index;
            if (type <= 5)
            {
                while (last < _lines.Count && !HtmlBlockEnds(LineText(_text, _lines[last]), type)) last++;
                last = Math.Min(last, _lines.Count - 1);
            }
            else
            {
                while (last + 1 < _lines.Count && !LineText(_text, _lines[last + 1]).All(c => c is ' ' or '\t')) last++;
            }
            if (uncertain)
            {
                MarkUncertainLines(index, last);
            }
            else
            {
                Mark(_masked, _lines[index].Start, _lines[last].ContentEnd);
                for (var line = index; line <= last; line++) _kinds[line] = LineKind.Html;
            }
            return last + 1;
        }

        private static bool HtmlBlockEnds(string line, int type) => type switch
        {
            1 => HtmlLiteralEnd().IsMatch(line),
            2 => line.Contains("-->", StringComparison.Ordinal),
            3 => line.Contains("?>", StringComparison.Ordinal),
            4 => line.Contains('>', StringComparison.Ordinal),
            _ => line.Contains("]]>", StringComparison.Ordinal),
        };

        private static int? HtmlBlockType(string line, bool interruptsParagraph)
        {
            if (HtmlBlock1().IsMatch(line)) return 1;
            if (HtmlBlock2().IsMatch(line)) return 2;
            if (HtmlBlock3().IsMatch(line)) return 3;
            if (HtmlBlock4().IsMatch(line)) return 4;
            if (HtmlBlock5().IsMatch(line)) return 5;
            if (HtmlBlock6().IsMatch(line)) return 6;
            return !interruptsParagraph && HtmlBlock7().IsMatch(line) ? 7 : null;
        }

        // ---- Masks ----

        private static void Mark(bool[] mask, int start, int end)
        {
            for (var index = Math.Max(0, start); index < Math.Min(mask.Length, end); index++) mask[index] = true;
        }

        private void MarkCode(int start, int end)
        {
            Mark(_code, start, end);
            Mark(_masked, start, end);
        }

        private void MarkUncertainLines(int first, int last)
        {
            for (var line = first; line <= last && line < _lines.Count; line++)
            {
                _kinds[line] = LineKind.Uncertain;
                _uncertainLine[line] = true;
            }
            Mark(_uncertain, _lines[first].Start, _lines[Math.Min(last, _lines.Count - 1)].End);
        }

        private bool Escaped(int index)
        {
            var cursor = index - 1;
            var count = 0;
            while (cursor >= 0 && _text[cursor] == '\\')
            {
                count++;
                cursor--;
            }
            return count % 2 == 1;
        }

        private bool AnyIn(bool[] mask, int start, int end)
        {
            for (var index = Math.Max(0, start); index < Math.Min(_length, end); index++)
            {
                if (mask[index]) return true;
            }
            return false;
        }

        /// <summary>Inline code spans. A span confined to one line (or one
        /// table cell) is certain; one that would cross lines depends on the
        /// enclosing block, so its range is only uncertain.</summary>
        private void MarkCodeSpans()
        {
            var lineIndex = 0;
            var position = 0;
            while (lineIndex < _lines.Count)
            {
                var line = _lines[lineIndex];
                if (_kinds[lineIndex] is LineKind.Blank or LineKind.Fence or LineKind.Html or LineKind.Code)
                {
                    lineIndex++;
                    continue;
                }
                position = Math.Max(position, line.Start);
                var resumed = false;
                while (position < line.ContentEnd)
                {
                    if (_masked[position])
                    {
                        position++;
                        continue;
                    }
                    var c = _text[position];
                    if (c == '\\')
                    {
                        position += 2;
                        continue;
                    }
                    if (c != '`')
                    {
                        position++;
                        continue;
                    }
                    var run = RunLength(position, line.ContentEnd);
                    var closer = FindRun(position + run, line.ContentEnd, run);
                    if (closer >= 0)
                    {
                        if (_kinds[lineIndex] == LineKind.Table && _text.AsSpan(position, closer + run - position).Contains('|'))
                        {
                            Mark(_uncertain, position, closer + run);
                        }
                        else
                        {
                            MarkCode(position, closer + run);
                        }
                        position = closer + run;
                        continue;
                    }
                    // Look for a closer on following lines of the same block.
                    var found = false;
                    for (var next = lineIndex + 1; next < _lines.Count && _kinds[next] is not (LineKind.Blank or LineKind.Fence or LineKind.Html or LineKind.Code); next++)
                    {
                        var candidate = FindRun(_lines[next].Start, _lines[next].ContentEnd, run);
                        if (candidate < 0) continue;
                        Mark(_uncertain, position, candidate + run);
                        position = candidate + run;
                        lineIndex = next;
                        found = resumed = true;
                        break;
                    }
                    if (found) break;
                    position += run;
                }
                if (!resumed) lineIndex++;
            }
        }

        private int RunLength(int start, int end)
        {
            var index = start;
            while (index < end && _text[index] == '`') index++;
            return index - start;
        }

        private int FindRun(int start, int end, int length)
        {
            var index = start;
            while (index < end)
            {
                if (_text[index] != '`')
                {
                    index++;
                    continue;
                }
                var run = RunLength(index, end);
                if (run == length) return index;
                index += run;
            }
            return -1;
        }

        private void MarkImageLabels()
        {
            for (var index = 0; index + 1 < _length; index++)
            {
                if (_text[index] != '!' || _text[index + 1] != '[' || _masked[index] || _masked[index + 1] || Escaped(index))
                {
                    continue;
                }
                var open = index + 1;
                if (LabelEnd(open, _length) is not { } labelEnd)
                {
                    continue;
                }
                if (_text[labelEnd] == '(' && DestinationAt(labelEnd + 1) is { } destination && CloseAfter(destination, _length) is { } close)
                {
                    switch (Validate(index, open, labelEnd, destination, close, image: true))
                    {
                        case Verdict.Link:
                            Mark(_masked, open + 1, labelEnd - 1);
                            Mark(_imageLabels, open + 1, labelEnd - 1);
                            break;
                        case Verdict.Maybe:
                            Mark(_uncertain, open + 1, labelEnd - 1);
                            break;
                        case Verdict.NotLink:
                            break;
                    }
                }
                else if (_definitions.Count > 0)
                {
                    // A reference-style image is an image only when its
                    // label names a definition.
                    var reference = _text[(open + 1)..(labelEnd - 1)];
                    if (_text[labelEnd] == '[' && _text.IndexOf(']', labelEnd + 1) is var end and > 0
                        && _text.IndexOf('[', labelEnd + 1, end - labelEnd - 1) < 0 && end > labelEnd + 1)
                    {
                        reference = _text[(labelEnd + 1)..end];
                    }
                    var key = NormalizeLabel(reference);
                    var matches = _definitions.Values.Where(definition => definition.Label == key).ToList();
                    if (matches.Any(definition => definition.Kind == DefinitionKind.Yes))
                    {
                        Mark(_masked, open + 1, labelEnd - 1);
                        Mark(_imageLabels, open + 1, labelEnd - 1);
                    }
                    else if (matches.Count > 0 || _definitions.Values.Any(definition => definition.Kind == DefinitionKind.Maybe))
                    {
                        Mark(_uncertain, open + 1, labelEnd - 1);
                    }
                }
            }
        }

        /// <summary>The HTML pass of <c>MarkdownMoveLinks.links</c>, plus
        /// cmark inline HTML forms its tag pattern does not cover.</summary>
        private void MarkHtml()
        {
            foreach (Match other in OtherInlineHtml().Matches(_text))
            {
                if (!_code[other.Index]) Mark(_uncertain, other.Index, other.Index + other.Length);
            }
            string? literal = null;
            foreach (Match match in Tag().Matches(_text))
            {
                var location = match.Index;
                var end = location + match.Length;
                if (_code[location] || _imageLabels[location] || Escaped(location))
                {
                    continue;
                }
                var doubtful = _uncertain[location];
                if (match.Value.StartsWith("<!--", StringComparison.Ordinal))
                {
                    Mark(doubtful ? _uncertain : _masked, location, end);
                    continue;
                }
                var name = match.Groups[2].Value.ToLowerInvariant();
                var closing = match.Groups[1].Length > 0;
                if (literal is { } active)
                {
                    Mark(_masked, location, end);
                    if (closing && name == active) literal = null;
                    continue;
                }
                Mark(_masked, location, end);
                if (closing)
                {
                    continue;
                }
                string[] allowed = name switch
                {
                    "a" or "link" => ["href"],
                    "img" or "source" => ["src", "srcset"],
                    "video" => ["src", "poster"],
                    "audio" or "track" or "embed" or "iframe" or "script" or "input" => ["src"],
                    "object" => ["data"],
                    _ => [],
                };
                foreach (var (key, start, length) in Attributes(match.Groups[2].Index + match.Groups[2].Length, end))
                {
                    if (!allowed.Contains(key))
                    {
                        continue;
                    }
                    if (key == "srcset")
                    {
                        AddSrcset(start, start + length, doubtful);
                    }
                    else
                    {
                        AddHtmlLink(start, length, name == "img" && key == "src", doubtful);
                    }
                }
                if (name is "pre" or "code" or "script" or "style" or "textarea")
                {
                    literal = name;
                    var close = _text.IndexOf("</" + name, end, StringComparison.OrdinalIgnoreCase);
                    Mark(doubtful ? _uncertain : _masked, end, close < 0 ? _length : close);
                }
            }
        }

        private List<(string Key, int Start, int Length)> Attributes(int position, int end)
        {
            static bool Space(char c) => c is '\t' or '\n' or '\f' or '\r' or ' ';
            var attributes = new List<(string, int, int)>();
            while (position < end)
            {
                while (position < end && (Space(_text[position]) || _text[position] == '/')) position++;
                var beginning = position;
                while (position < end && !(Space(_text[position]) || _text[position] is '/' or '=' or '>')) position++;
                if (position <= beginning) break;
                var key = _text[beginning..position].ToLowerInvariant();
                while (position < end && Space(_text[position])) position++;
                if (position >= end || _text[position] != '=') continue;
                position++;
                while (position < end && Space(_text[position])) position++;
                if (position >= end) break;
                var quote = _text[position];
                var quoted = quote is '"' or '\'';
                if (quoted) position++;
                var start = position;
                while (position < end && (quoted ? _text[position] != quote : !(Space(_text[position]) || _text[position] == '>'))) position++;
                attributes.Add((key, start, position - start));
                if (quoted) position++;
            }
            return attributes;
        }

        private void AddSrcset(int start, int end, bool doubtful)
        {
            var offset = start;
            while (offset < end)
            {
                while (offset < end && (_text[offset] is '\t' or '\n' or '\f' or '\r' or ' ' or ',')) offset++;
                var begin = offset;
                while (offset < end && _text[offset] is not ('\t' or '\n' or '\r' or ' ')) offset++;
                var stop = offset;
                while (stop > begin && _text[stop - 1] == ',') stop--;
                if (stop > begin) AddHtmlLink(begin, stop - begin, image: false, doubtful);
                if (stop != offset) continue;
                var depth = 0;
                while (offset < end)
                {
                    var c = _text[offset++];
                    if (c == '(') depth++;
                    if (c == ')') depth--;
                    if (c == ',' && depth == 0) break;
                }
            }
        }

        private void AddHtmlLink(int start, int length, bool image, bool doubtful)
        {
            var (value, uncertain) = HtmlUrl(_text.Substring(start, length));
            _links.Add(new MoveLink(start, length, value, MoveLinkKind.Html, Image: image, Uncertain: doubtful || uncertain));
        }

        // ---- Inline links ----

        private int? LabelEnd(int open, int bound)
        {
            var labelEnd = open + 1;
            var brackets = 1;
            while (labelEnd < bound && brackets > 0)
            {
                var c = _text[labelEnd];
                if (c == '\\')
                {
                    labelEnd += 2;
                    continue;
                }
                if (c == '[') brackets++;
                if (c == ']') brackets--;
                labelEnd++;
            }
            return brackets == 0 && labelEnd < bound ? labelEnd : null;
        }

        private Destination? DestinationAt(int start)
        {
            var beginning = start;
            while (beginning < _length && _text[beginning] is '\t' or '\n' or '\r' or ' ') beginning++;
            var angle = beginning < _length && _text[beginning] == '<';
            if (angle) beginning++;
            var end = beginning;
            var parentheses = 0;
            while (end < _length)
            {
                var next = _text[end];
                if (next == '\\')
                {
                    end += 2;
                    continue;
                }
                if (angle)
                {
                    if (next == '>') break;
                }
                else
                {
                    if (next == '(') parentheses++;
                    if (next == ')')
                    {
                        if (parentheses == 0) break;
                        parentheses--;
                    }
                    if (next is '\t' or '\n' or '\r' or ' ') break;
                }
                end++;
            }
            return end > beginning && end < _length ? new Destination(beginning, end, angle) : null;
        }

        private int? CloseAfter(Destination destination, int bound)
        {
            var close = destination.End;
            if (_text[close] == '>') close++;
            char? quote = null;
            var parentheses = 0;
            while (close < bound)
            {
                var next = _text[close];
                if (next == '\\')
                {
                    close += 2;
                    continue;
                }
                if (quote is { } active)
                {
                    if (next == active) quote = null;
                }
                else if (next is '"' or '\'')
                {
                    quote = next;
                }
                else if (next == '(')
                {
                    parentheses++;
                }
                else if (next == ')')
                {
                    if (parentheses == 0) break;
                    parentheses--;
                }
                close++;
            }
            return close < bound ? close : null;
        }

        /// <summary>Would Foundation's inline Markdown parser read
        /// <c>[label](destination title)</c> (or the image form) as one link
        /// with exactly this destination?</summary>
        private Verdict Validate(int start, int open, int labelEnd, Destination destination, int close, bool image)
        {
            var markup = _text.AsSpan(start, close + 1 - start);
            var label = _text[(open + 1)..(labelEnd - 1)];
            var target = _text[destination.Start..destination.End];
            if (destination.Angle && target.AsSpan().IndexOfAny('<', '\n', '\r') >= 0)
            {
                return Verdict.NotLink;
            }
            if (!destination.Angle && target.AsSpan().IndexOfAny('<', '>') >= 0)
            {
                return Verdict.NotLink;
            }
            var after = destination.End + (destination.Angle ? 1 : 0);
            var trailing = _text[after..close];
            if (AppleText.TrimWhitespaceAndNewlines(trailing).Length > 0 && !LinkTitle().IsMatch(trailing))
            {
                // Usually not a link, but title spacing rules are subtle.
                return Verdict.Maybe;
            }
            if (BlankLine().IsMatch(markup))
            {
                return Verdict.Maybe;
            }
            // A URL with a scheme is never edited, so nothing below matters for it.
            var scheme = Scheme().IsMatch(target) && !target.StartsWith("zerus-note:", StringComparison.Ordinal);
            if (scheme)
            {
                return Verdict.Link;
            }
            if (label.Length == 0
                || label.Contains('`', StringComparison.Ordinal)
                || label.Contains('<', StringComparison.Ordinal)
                || label.Contains("[[", StringComparison.Ordinal)
                || label.Contains("://", StringComparison.Ordinal)
                || label.Contains("www.", StringComparison.OrdinalIgnoreCase)
                || label.Contains('@', StringComparison.Ordinal)
                || (!image && InnerLink().IsMatch(label)))
            {
                return Verdict.Maybe;
            }
            if (!destination.Angle && target.Count(c => c == '(') != target.Count(c => c == ')'))
            {
                return Verdict.Maybe;
            }
            return Verdict.Link;
        }

        /// <summary>
        /// Lines that cmark reads as link reference definitions (left out of
        /// the rendered text, so <c>MarkdownMoveLinks</c> edits their
        /// destinations). A definition starts a paragraph; one inside a
        /// container, after a table, or with an unusual shape is uncertain.
        /// </summary>
        private void ClassifyDefinitions()
        {
            var previousDefinition = false;
            for (var index = 0; index < _lines.Count; index++)
            {
                var line = _lines[index];
                var content = LineText(_text, line);
                var prefix = ContainerPrefix().Match(content).Length;
                var isDefinition = false;
                if (_kinds[index] is LineKind.Text or LineKind.Uncertain && Definition().IsMatch(content[prefix..]))
                {
                    var open = line.Start + prefix;
                    var continuation = !previousDefinition && index > 0 && _kinds[index - 1] == LineKind.Text;
                    if (DefinitionShape(index, open, prefix) is { } kind && LabelEnd(open, _length) is { } labelEnd
                        && !(continuation && kind == DefinitionKind.Yes))
                    {
                        // A Yes-shaped line continuing a paragraph is rendered text.
                        _definitions[open] = (kind, NormalizeLabel(_text[(open + 1)..(labelEnd - 1)]));
                        isDefinition = kind == DefinitionKind.Yes;
                    }
                }
                previousDefinition = isDefinition;
            }
        }

        private DefinitionKind? DefinitionShape(int index, int open, int prefix)
        {
            var content = LineText(_text, _lines[index]);
            if (_kinds[index] == LineKind.Uncertain || content[..prefix].Any(c => c is not ' ') || (prefix > 0 && _containerBefore[index]))
            {
                return DefinitionKind.Maybe;
            }
            if (index > 0 && _kinds[index - 1] is LineKind.Table or LineKind.Uncertain)
            {
                return DefinitionKind.Maybe;
            }
            if (LabelEnd(open, _length) is not { } labelEnd || _text[labelEnd] != ':')
            {
                return null;
            }
            var label = _text[(open + 1)..(labelEnd - 1)];
            if (label.Trim().Length == 0 || label.Length > 999 || UnescapedBracket().IsMatch(label))
            {
                return DefinitionKind.Maybe;
            }
            if (DestinationAt(labelEnd + 1) is not { } destination)
            {
                return null;
            }
            var destinationLine = _lines.FindIndex(candidate => destination.Start >= candidate.Start && destination.Start < candidate.End);
            if (destinationLine < 0 || destinationLine > index + 1
                || (destination.Angle && _text.AsSpan(destination.Start, destination.End - destination.Start).IndexOfAny('\n', '\r') >= 0))
            {
                return DefinitionKind.Maybe;
            }
            var after = destination.End + (destination.Angle ? 1 : 0);
            var rest = _text[after.._lines[destinationLine].ContentEnd];
            return rest.All(c => c is ' ' or '\t') || LinkTitle().IsMatch(rest) ? DefinitionKind.Yes : DefinitionKind.Maybe;
        }

        private static string NormalizeLabel(string label) =>
            Whitespace().Replace(label.Trim(), " ").ToUpperInvariant();

        public List<MoveLink> Links()
        {
            Scan(0, _length, 0);
            return _links.OrderBy(link => link.Start).ToList();
        }

        private void AddLink(int start, int length, string value, MoveLinkKind kind, bool table = false, bool image = false, bool uncertain = false) =>
            _links.Add(new MoveLink(start, length, value, kind, table, image, uncertain || AnyIn(_uncertain, start, start + length)));

        private void Scan(int boundsStart, int bounds, int depth)
        {
            if (depth >= 32)
            {
                return;
            }
            var index = boundsStart;
            while (index < bounds)
            {
                if (_masked[index])
                {
                    index++;
                    continue;
                }
                var character = _text[index];
                if (character == '\\')
                {
                    index += 2;
                    continue;
                }
                if (character != '[')
                {
                    index++;
                    continue;
                }
                if (index + 1 < bounds && _text[index + 1] == '[')
                {
                    var closing = _text.IndexOf("]]", index + 2, bounds - index - 2, StringComparison.Ordinal);
                    if (closing >= 0)
                    {
                        var end = closing + 2;
                        var table = _tables.Any(range => index >= range.Start && index < range.End);
                        var value = _text[index..end];
                        var normalized = table ? value.Replace("\\|", "|", StringComparison.Ordinal) : value;
                        if (AppleReference.FromWikilink(normalized) is not null && !AnyIn(_masked, index, end))
                        {
                            AddLink(index, end - index, normalized, MoveLinkKind.Wiki, table, uncertain: normalized.Contains('\r', StringComparison.Ordinal));
                            index = end;
                            continue;
                        }
                    }
                }
                var image = index > 0 && _text[index - 1] == '!' && !Escaped(index - 1);
                if (LabelEnd(index, bounds) is not { } labelEnd)
                {
                    index++;
                    continue;
                }
                if (_text[labelEnd] == ':' && _definitions.TryGetValue(index, out var found) && DestinationAt(labelEnd + 1) is { } definition)
                {
                    // An unrendered reference definition: its destination is edited.
                    var (url, doubtfulUrl) = MarkdownUrl(_text[definition.Start..definition.End]);
                    if (found.Kind == DefinitionKind.Yes)
                    {
                        AddLink(definition.Start, definition.End - definition.Start, url, MoveLinkKind.Destination, uncertain: doubtfulUrl);
                        index = definition.End;
                    }
                    else
                    {
                        Mark(_uncertain, index, definition.End);
                        AddLink(definition.Start, definition.End - definition.Start, url, MoveLinkKind.Destination, uncertain: true);
                        index++;
                    }
                    continue;
                }
                if (_text[labelEnd] != '(' || DestinationAt(labelEnd + 1) is not { } destination)
                {
                    index++;
                    continue;
                }
                if (CloseAfter(destination, bounds) is not { } close)
                {
                    index = labelEnd;
                    continue;
                }
                var start = image ? index - 1 : index;
                var verdict = Validate(start, index, labelEnd, destination, close, image);
                if (verdict == Verdict.NotLink)
                {
                    index++;
                    continue;
                }
                if (verdict == Verdict.Maybe)
                {
                    Mark(_uncertain, start, close + 1);
                }
                var (value2, uncertainUrl) = MarkdownUrl(_text[destination.Start..destination.End]);
                AddLink(destination.Start, destination.End - destination.Start, value2, MoveLinkKind.Destination, image: image, uncertain: uncertainUrl);
                if (!image || verdict == Verdict.Maybe)
                {
                    Scan(index + 1, labelEnd - 1, depth + 1);
                }
                index = close + 1;
            }
        }

        // ---- Title heading (NativeNoteRename.content) ----

        public (int FirstLine, int LastLine)? FirstTitleHeading()
        {
            // U+0085/U+2028/U+2029 are ordinary characters to cmark, so the
            // line numbers returned here are cmark's; the caller maps them to
            // NSString lines exactly as NativeNoteRename.content does.
            for (var index = 0; index < _lines.Count; index++)
            {
                var content = LineText(_text, _lines[index]);
                if (_uncertainLine[index])
                {
                    if (AtxTitle().IsMatch(content) || SetextTitle().IsMatch(content)) throw Unsupported();
                    continue;
                }
                if (_kinds[index] != LineKind.Heading)
                {
                    continue;
                }
                if (AtxTitle().Match(content) is { Success: true } atx)
                {
                    if (atx.Groups[1].Length > 0 && _containerBefore[index]) throw Unsupported();
                    return (index, index);
                }
                if (!SetextTitle().IsMatch(content))
                {
                    continue;
                }
                var first = index - 1;
                while (first > 0 && _kinds[first - 1] == LineKind.Text) first--;
                for (var line = first; line < index; line++)
                {
                    var text = LineText(_text, _lines[line]);
                    if (_containerBefore[line] || ContainerMarker().IsMatch(text) || Definition().IsMatch(text.TrimStart(' '))) throw Unsupported();
                }
                return (first, index);
            }
            return null;
        }

        private static NoteOperationException Unsupported() =>
            new("This note’s title uses Markdown that Zerus on Windows can’t rename safely yet. Rename it in Zerus on Mac or iPhone for now.");
    }

    [GeneratedRegex(@"^( {0,3})(`{3,}|~{3,})")]
    private static partial Regex FenceOpen();

    [GeneratedRegex(@"^ {0,3}> ?(.*)$")]
    private static partial Regex QuoteFence();

    [GeneratedRegex(@"^ {0,3}> ?")]
    private static partial Regex QuotePrefix();

    [GeneratedRegex(@"^ {0,3}#{1,6}(?:[ \t]|$)")]
    private static partial Regex AtxHeading();

    [GeneratedRegex(@"^( {0,3})#(?:[ \t]|$)")]
    private static partial Regex AtxTitle();

    [GeneratedRegex(@"^ {0,3}=+[ \t]*$")]
    private static partial Regex SetextUnderline();

    [GeneratedRegex(@"^ {0,3}=+[ \t]*$")]
    private static partial Regex SetextTitle();

    [GeneratedRegex(@"^ {0,3}(?:(?:\*[ \t]*){3,}|(?:-[ \t]*){3,}|(?:_[ \t]*){3,})$")]
    private static partial Regex ThematicBreak();

    [GeneratedRegex(@"^ {0,3}(?:>|(?:[-*+]|\d{1,9}[.)])(?:[ \t]|$))")]
    private static partial Regex ContainerMarker();

    [GeneratedRegex(@"^(?:[ \t]*(?:>[ \t]?|(?:[-*+]|\d{1,9}[.)])(?:[ \t]+|$)))*[ \t]*")]
    private static partial Regex ContainerPrefix();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"(?<!\\)\[")]
    private static partial Regex UnescapedBracket();

    [GeneratedRegex(@"^\[(?:[^\]\\]|\\.)+\]:")]
    private static partial Regex Definition();

    [GeneratedRegex(@"^ {0,3}<(?:script|pre|style|textarea)(?:[ \t>]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlBlock1();

    [GeneratedRegex(@"</(?:script|pre|style|textarea)>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlLiteralEnd();

    [GeneratedRegex(@"^ {0,3}<!--")]
    private static partial Regex HtmlBlock2();

    [GeneratedRegex(@"^ {0,3}<\?")]
    private static partial Regex HtmlBlock3();

    [GeneratedRegex(@"^ {0,3}<![A-Za-z]")]
    private static partial Regex HtmlBlock4();

    [GeneratedRegex(@"^ {0,3}<!\[CDATA\[")]
    private static partial Regex HtmlBlock5();

    [GeneratedRegex(@"^ {0,3}</?(?:address|article|aside|base|basefont|blockquote|body|caption|center|col|colgroup|dd|details|dialog|dir|div|dl|dt|fieldset|figcaption|figure|footer|form|frame|frameset|h1|h2|h3|h4|h5|h6|head|header|hr|html|iframe|legend|li|link|main|menu|menuitem|nav|noframes|ol|optgroup|option|p|param|section|source|summary|table|tbody|td|tfoot|th|thead|title|tr|track|ul)(?:[ \t]|/?>|$)", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlBlock6();

    [GeneratedRegex(@"^ {0,3}(?:<[A-Za-z][A-Za-z0-9-]*(?:[ \t]+[A-Za-z_:][A-Za-z0-9_.:-]*(?:[ \t]*=[ \t]*(?:[^ \t""'=<>`]+|'[^']*'|""[^""]*""))?)*[ \t]*/?>|</[A-Za-z][A-Za-z0-9-]*[ \t]*>)[ \t]*$")]
    private static partial Regex HtmlBlock7();

    [GeneratedRegex(@"<!--.*?(?:-->|$)|<\s*(/?)\s*([a-z][a-z0-9:-]*)\b(?:[^>""']|""[^""]*""|'[^']*')*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Tag();

    [GeneratedRegex(@"<\?.*?\?>|<![A-Za-z][^>]*>|<!\[CDATA\[.*?\]\]>", RegexOptions.Singleline)]
    private static partial Regex OtherInlineHtml();

    [GeneratedRegex(@"^(?: {0,3}(?:#{1,6}(?:\s|$)|>|[-*+](?:\s|$)|\d+[.)] |`{3,}|~{3,}|<|\[[^\]]+\]:)| {4}|\t)|^\s*(?:[-*_]\s*){3,}$")]
    private static partial Regex StartsBlock();

    [GeneratedRegex(@"^:?-+:?$")]
    private static partial Regex DelimiterCell();

    [GeneratedRegex(@"^\s+(?:""(?:[^""\\]|\\.)*""|'(?:[^'\\]|\\.)*'|\((?:[^()\\]|\\.)*\))\s*$", RegexOptions.Singleline)]
    private static partial Regex LinkTitle();

    [GeneratedRegex(@"(?:\r\n|\r|\n)[ \t]*(?:\r\n|\r|\n)")]
    private static partial Regex BlankLine();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.\-]*:")]
    private static partial Regex Scheme();

    [GeneratedRegex(@"(?<![!\\])\[[^\]]*\]\(")]
    private static partial Regex InnerLink();

    [GeneratedRegex(@"&(?:#[0-9]+|#[xX][0-9A-Fa-f]+|[A-Za-z][A-Za-z0-9]*);")]
    private static partial Regex HtmlEntity();

    [GeneratedRegex(@"%(?![0-9A-Fa-f]{2})")]
    private static partial Regex LoneEscape();
}
