using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Zerus.Core.Export;

/// <summary>Markdown block nodes, as swift-markdown (cmark-gfm) reports them
/// to <c>NativeExportParser</c>. Paragraph, heading and cell text is still raw
/// inline Markdown; <see cref="MarkdownInlines"/> parses it once every link
/// reference definition in the note is known.</summary>
internal abstract record MdBlock;

internal sealed record MdParagraph(string Text) : MdBlock;

internal sealed record MdHeading(int Level, string Text) : MdBlock;

internal sealed record MdQuote(List<MdBlock> Children) : MdBlock;

internal sealed record MdList(int? Start, List<MdItem> Items) : MdBlock;

internal sealed record MdItem(bool? Checked, List<MdBlock> Children);

internal sealed record MdCode(string Text, string? Language) : MdBlock;

internal sealed record MdHtml(string Raw) : MdBlock;

internal sealed record MdTable(List<List<string>> Rows, List<string> Alignments) : MdBlock;

internal sealed record MdRule : MdBlock;

/// <summary>
/// A compact CommonMark + GFM block parser (tables, task items) covering what
/// the Apple export receives from swift-markdown: ATX and setext headings,
/// paragraphs with lazy continuation, block quotes, nested bullet/ordered/task
/// lists, fenced and indented code, the seven HTML block kinds, thematic breaks,
/// pipe tables and single-line link reference definitions. It is used only to
/// render exports, never to rewrite a note.
/// </summary>
internal sealed partial class MarkdownSyntax
{
    [GeneratedRegex(@"^ {0,3}(?:(?:-[ \t]*){3,}|(?:\*[ \t]*){3,}|(?:_[ \t]*){3,})$")]
    private static partial Regex RuleLine();

    [GeneratedRegex(@"^ {0,3}(#{1,6})(?:[ \t]+(.*?))?(?:[ \t]+#+)?[ \t]*$")]
    private static partial Regex AtxHeading();

    [GeneratedRegex(@"^ {0,3}(`{3,}|~{3,})(.*)$")]
    private static partial Regex FenceOpen();

    [GeneratedRegex(@"^ {0,3}(?:=+|-+)[ \t]*$")]
    private static partial Regex SetextLine();

    [GeneratedRegex(@"^( {0,3})([-+*]|[0-9]{1,9}[.)])(?=[ \t]|$)")]
    private static partial Regex ListMarker();

    [GeneratedRegex(@"^\[([ xX])\](?:[ \t]|$)")]
    private static partial Regex TaskBox();

    [GeneratedRegex(@"^ {0,3}\[((?:[^\\\[\]]|\\.){1,999})\]:[ \t]*(<[^<>\n]*>|\S+)(?:[ \t]+(""(?:[^""\\]|\\.)*""|'(?:[^'\\]|\\.)*'|\((?:[^()\\]|\\.)*\)))?[ \t]*$")]
    private static partial Regex Definition();

    [GeneratedRegex(@"^<(?:script|pre|style|textarea)(?:[ \t>]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlRaw();

    [GeneratedRegex(@"^</?(?:address|article|aside|base|basefont|blockquote|body|caption|center|col|colgroup|dd|details|dialog|dir|div|dl|dt|fieldset|figcaption|figure|footer|form|frame|frameset|h1|h2|h3|h4|h5|h6|head|header|hr|html|iframe|legend|li|link|main|menu|menuitem|nav|noframes|ol|optgroup|option|p|param|search|section|summary|table|tbody|td|tfoot|th|thead|title|tr|track|ul)(?:[ \t]|/?>|$)", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlBlockTag();

    [GeneratedRegex(@"^(?:" + MarkdownInlines.OpenTag + "|" + MarkdownInlines.CloseTag + @")[ \t]*$")]
    private static partial Regex HtmlCompleteTag();

    /// <summary>Containers nested deeper than this are kept as plain text, so
    /// a hostile note cannot exhaust the stack.</summary>
    private const int MaxDepth = 48;

    private readonly Dictionary<string, (string Destination, string Title)> _definitions;
    private int _depth;

    private MarkdownSyntax(Dictionary<string, (string, string)> definitions) => _definitions = definitions;

    /// <summary>Parses a note body; <paramref name="definitions"/> receives
    /// its link reference definitions (first wins, labels normalized).</summary>
    public static List<MdBlock> Parse(string body, out Dictionary<string, (string Destination, string Title)> definitions)
    {
        definitions = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        var lines = new List<string>();
        foreach (var line in MoveMarkdown.Lines(body))
        {
            lines.Add(ExpandLeadingTabs(body[line.Start..line.ContentEnd]));
        }
        return new MarkdownSyntax(definitions).Blocks(lines);
    }

    public static string NormalizeLabel(string label) =>
        string.Join(' ', label.Split((char[])[' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant().ToLowerInvariant();

    private static string ExpandLeadingTabs(string line)
    {
        var index = 0;
        while (index < line.Length && line[index] is ' ' or '\t') index++;
        if (line.AsSpan(0, index).IndexOf('\t') < 0) return line;
        var output = new StringBuilder();
        foreach (var c in line.AsSpan(0, index))
        {
            if (c == '\t') output.Append(' ', 4 - output.Length % 4);
            else output.Append(c);
        }
        return output.Append(line, index, line.Length - index).ToString();
    }

    private static bool Blank(string line) => line.AsSpan().TrimStart(" \t").IsEmpty;

    private static int Indent(string line)
    {
        var count = 0;
        while (count < line.Length && line[count] == ' ') count++;
        return count;
    }

    private static string Unindent(string line, int columns)
    {
        var index = 0;
        while (index < columns && index < line.Length && line[index] == ' ') index++;
        return line[index..];
    }

    private static string? QuoteContent(string line)
    {
        var indent = Indent(line);
        if (indent > 3 || indent >= line.Length || line[indent] != '>') return null;
        var rest = line[(indent + 1)..];
        return rest.StartsWith(' ') || rest.StartsWith('\t') ? rest[1..] : rest;
    }

    private readonly record struct Marker(int Indent, string Text, int? Number, int ContentColumn, string Content);

    private static Marker? ListItemMarker(string line)
    {
        if (ListMarker().Match(line) is not { Success: true } match) return null;
        var marker = match.Groups[2].Value;
        int? number = char.IsAsciiDigit(marker[0]) ? int.Parse(marker[..^1], CultureInfo.InvariantCulture) : null;
        var after = match.Length;
        var spaces = 0;
        while (after + spaces < line.Length && line[after + spaces] == ' ') spaces++;
        var rest = line[(after + spaces)..];
        if (rest.Length == 0) return new Marker(match.Groups[1].Length, marker, number, after + 1, string.Empty);
        if (spaces > 4) return new Marker(match.Groups[1].Length, marker, number, after + 1, line[(after + 1)..]);
        return new Marker(match.Groups[1].Length, marker, number, after + spaces, rest);
    }

    private static bool SameList(Marker first, Marker other) =>
        first.Number.HasValue ? other.Number.HasValue && first.Text[^1] == other.Text[^1] : !other.Number.HasValue && first.Text == other.Text;

    private static int HtmlStart(string line, bool interrupting)
    {
        if (Indent(line) > 3) return 0;
        var text = line.TrimStart(' ');
        if (!text.StartsWith('<')) return 0;
        if (HtmlRaw().IsMatch(text)) return 1;
        if (text.StartsWith("<!--", StringComparison.Ordinal)) return 2;
        if (text.StartsWith("<?", StringComparison.Ordinal)) return 3;
        if (text.StartsWith("<![CDATA[", StringComparison.Ordinal)) return 5;
        if (text.Length > 2 && text[1] == '!' && char.IsAsciiLetter(text[2])) return 4;
        if (HtmlBlockTag().IsMatch(text)) return 6;
        if (!interrupting && HtmlCompleteTag().IsMatch(text)) return 7;
        return 0;
    }

    private static bool HtmlEnds(int kind, string line) => kind switch
    {
        1 => line.Contains("</script>", StringComparison.OrdinalIgnoreCase) || line.Contains("</pre>", StringComparison.OrdinalIgnoreCase)
            || line.Contains("</style>", StringComparison.OrdinalIgnoreCase) || line.Contains("</textarea>", StringComparison.OrdinalIgnoreCase),
        2 => line.Contains("-->", StringComparison.Ordinal),
        3 => line.Contains("?>", StringComparison.Ordinal),
        4 => line.Contains('>', StringComparison.Ordinal),
        5 => line.Contains("]]>", StringComparison.Ordinal),
        _ => false,
    };

    /// <summary>Whether <paramref name="line"/> may end an open paragraph.</summary>
    private static bool Interrupts(string line)
    {
        if (Blank(line) || Indent(line) > 3) return false;
        if (FenceOpen().Match(line) is { Success: true } fence && !(fence.Groups[1].Value[0] == '`' && fence.Groups[2].Value.Contains('`', StringComparison.Ordinal))) return true;
        if (AtxHeading().IsMatch(line) || RuleLine().IsMatch(line) || QuoteContent(line) is not null || HtmlStart(line, interrupting: true) != 0) return true;
        return ListItemMarker(line) is { } marker && marker.Content.Trim().Length > 0 && (marker.Number is null or 1);
    }

    /// <summary>Whether a container's last line leaves a paragraph open, so the
    /// next unprefixed line can continue it lazily.</summary>
    private static bool OpenParagraph(List<string> lines)
    {
        if (lines.Count == 0 || Blank(lines[^1])) return false;
        var last = lines[^1];
        if (QuoteContent(last) is { } inner) return OpenParagraph([inner]);
        if (ListItemMarker(last) is { } marker) return marker.Content.Trim().Length > 0 && OpenParagraph([marker.Content]);
        return Indent(last) < 4 && !FenceOpen().IsMatch(last) && !AtxHeading().IsMatch(last) && !RuleLine().IsMatch(last) && HtmlStart(last, false) == 0;
    }

    private static List<string> Cells(string row)
    {
        var text = row.Trim();
        if (text.StartsWith('|')) text = text[1..];
        if (text.EndsWith('|') && !text.EndsWith("\\|", StringComparison.Ordinal)) text = text[..^1];
        var cells = new List<string>();
        var current = new StringBuilder();
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '\\' && index + 1 < text.Length && text[index + 1] == '|')
            {
                current.Append('|');
                index++;
            }
            else if (text[index] == '|')
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
            }
            else
            {
                current.Append(text[index]);
            }
        }
        cells.Add(current.ToString().Trim());
        return cells;
    }

    private static List<string>? Alignments(string line)
    {
        if (!line.Contains('-', StringComparison.Ordinal) || Indent(line) > 3) return null;
        var cells = Cells(line);
        var alignments = new List<string>();
        foreach (var cell in cells)
        {
            var dashes = cell.Trim(':');
            if (dashes.Length == 0 || dashes.Any(c => c != '-')) return null;
            var left = cell.StartsWith(':');
            var right = cell.EndsWith(':');
            alignments.Add(left && right ? "center" : right ? "right" : "left");
        }
        return alignments;
    }

    private static bool TableStarts(List<string> lines, int index) =>
        index + 1 < lines.Count && Indent(lines[index]) < 4 && lines[index].Contains('|', StringComparison.Ordinal)
        && Alignments(lines[index + 1]) is { } alignments && alignments.Count == Cells(lines[index]).Count;

    private List<MdBlock> Nested(List<string> lines)
    {
        if (_depth >= MaxDepth)
        {
            var text = string.Join('\n', lines.Where(line => !Blank(line)).Select(line => line.TrimStart(' ')));
            return text.Length == 0 ? [] : [new MdParagraph(text)];
        }
        _depth++;
        try
        {
            return Blocks(lines);
        }
        finally
        {
            _depth--;
        }
    }

    private List<MdBlock> Blocks(List<string> lines)
    {
        var blocks = new List<MdBlock>();
        var index = 0;
        while (index < lines.Count)
        {
            var line = lines[index];
            if (Blank(line))
            {
                index++;
                continue;
            }
            var indent = Indent(line);
            if (indent >= 4)
            {
                var code = new List<string>();
                while (index < lines.Count && (Blank(lines[index]) || Indent(lines[index]) >= 4))
                {
                    code.Add(Unindent(lines[index], 4));
                    index++;
                }
                while (code.Count > 0 && Blank(code[^1])) code.RemoveAt(code.Count - 1);
                blocks.Add(new MdCode(string.Concat(code.Select(text => text + "\n")), null));
                continue;
            }
            if (FenceOpen().Match(line) is { Success: true } fence && !(fence.Groups[1].Value[0] == '`' && fence.Groups[2].Value.Contains('`', StringComparison.Ordinal)))
            {
                var marker = fence.Groups[1].Value;
                // swift-markdown's CodeBlock.language is the whole info string.
                var language = MarkdownInlines.Unescape(fence.Groups[2].Value.Trim());
                var code = new StringBuilder();
                index++;
                while (index < lines.Count)
                {
                    var content = lines[index];
                    var trimmed = content.TrimStart(' ');
                    index++;
                    if (content.Length - trimmed.Length <= 3 && trimmed.StartsWith(marker, StringComparison.Ordinal) && trimmed.TrimEnd(' ', '\t').All(c => c == marker[0])) break;
                    code.Append(Unindent(content, indent)).Append('\n');
                }
                blocks.Add(new MdCode(code.ToString(), language.Length > 0 ? language : null));
                continue;
            }
            if (AtxHeading().Match(line) is { Success: true } heading)
            {
                blocks.Add(new MdHeading(heading.Groups[1].Length, heading.Groups[2].Value.Trim()));
                index++;
                continue;
            }
            if (RuleLine().IsMatch(line))
            {
                blocks.Add(new MdRule());
                index++;
                continue;
            }
            if (QuoteContent(line) is not null)
            {
                var inner = new List<string>();
                while (index < lines.Count)
                {
                    if (QuoteContent(lines[index]) is { } content) inner.Add(content);
                    else if (!Blank(lines[index]) && OpenParagraph(inner) && !Interrupts(lines[index])) inner.Add(lines[index]);
                    else break;
                    index++;
                }
                blocks.Add(new MdQuote(Nested(inner)));
                continue;
            }
            if (ListItemMarker(line) is { } first)
            {
                index = List(lines, index, first, blocks);
                continue;
            }
            if (HtmlStart(line, interrupting: false) is var kind and > 0)
            {
                var raw = new StringBuilder();
                while (index < lines.Count)
                {
                    var current = lines[index];
                    if (kind >= 6 && Blank(current)) break;
                    raw.Append(current).Append('\n');
                    index++;
                    if (HtmlEnds(kind, current)) break;
                }
                blocks.Add(new MdHtml(raw.ToString()));
                continue;
            }
            if (TableStarts(lines, index))
            {
                var alignments = Alignments(lines[index + 1])!;
                var rows = new List<List<string>> { Cells(line) };
                index += 2;
                while (index < lines.Count && !Blank(lines[index]) && !Interrupts(lines[index]))
                {
                    rows.Add(Cells(lines[index]));
                    index++;
                }
                foreach (var row in rows)
                {
                    while (row.Count < alignments.Count) row.Add(string.Empty);
                    if (row.Count > alignments.Count) row.RemoveRange(alignments.Count, row.Count - alignments.Count);
                }
                blocks.Add(new MdTable(rows, alignments));
                continue;
            }
            index = Paragraph(lines, index, blocks);
        }
        return blocks;
    }

    private int Paragraph(List<string> lines, int index, List<MdBlock> blocks)
    {
        var text = new List<string> { lines[index].TrimStart(' ') };
        index++;
        var level = 0;
        while (index < lines.Count)
        {
            var line = lines[index];
            if (Blank(line)) break;
            if (SetextLine().IsMatch(line) && DefinitionsEnd(text) < text.Count)
            {
                level = line.TrimStart(' ')[0] == '=' ? 1 : 2;
                index++;
                break;
            }
            if (Interrupts(line) || TableStarts(lines, index)) break;
            text.Add(line.TrimStart(' '));
            index++;
        }
        var start = DefinitionsEnd(text, record: true);
        if (start < text.Count)
        {
            var content = string.Join('\n', text.Skip(start)).TrimEnd(' ', '\t');
            blocks.Add(level > 0 ? new MdHeading(level, content) : new MdParagraph(content));
        }
        return index;
    }

    /// <summary>The number of leading lines that are link reference definitions.</summary>
    private int DefinitionsEnd(List<string> text, bool record = false)
    {
        var count = 0;
        while (count < text.Count && Definition().Match(text[count]) is { Success: true } match)
        {
            if (record)
            {
                var destination = match.Groups[2].Value;
                if (destination.StartsWith('<')) destination = destination[1..^1];
                var title = match.Groups[3].Success ? match.Groups[3].Value[1..^1] : string.Empty;
                _definitions.TryAdd(NormalizeLabel(match.Groups[1].Value), (MarkdownInlines.Unescape(destination), MarkdownInlines.Unescape(title)));
            }
            count++;
        }
        return count;
    }

    private int List(List<string> lines, int index, Marker first, List<MdBlock> blocks)
    {
        var items = new List<MdItem>();
        while (index < lines.Count && ListItemMarker(lines[index]) is { } marker && SameList(first, marker) && !RuleLine().IsMatch(lines[index]))
        {
            var column = marker.ContentColumn;
            var content = new List<string> { marker.Content };
            index++;
            while (index < lines.Count)
            {
                var line = lines[index];
                if (Blank(line))
                {
                    // An item that starts blank ends at its first blank line.
                    if (content.Count == 1 && content[0].Length == 0) break;
                    content.Add(string.Empty);
                }
                else if (Indent(line) >= column) content.Add(line[column..]);
                else if (OpenParagraph(content) && !Interrupts(line) && ListItemMarker(line) is null) content.Add(line);
                else break;
                index++;
            }
            bool? isChecked = null;
            if (TaskBox().Match(content[0]) is { Success: true } box)
            {
                isChecked = box.Groups[1].Value != " ";
                content[0] = content[0][box.Length..];
            }
            items.Add(new MdItem(isChecked, Nested(content)));
        }
        blocks.Add(new MdList(first.Number, items));
        return index;
    }
}

/// <summary>Inline nodes (swift-markdown's inline Markup).</summary>
internal abstract record MdInline;

internal sealed record MdText(string Text) : MdInline;

internal sealed record MdCodeSpan(string Code) : MdInline;

internal sealed record MdSoftBreak : MdInline;

internal sealed record MdLineBreak : MdInline;

internal sealed record MdInlineHtml(string Raw) : MdInline;

/// <summary>A <c>[[target|label]]</c> wiki link: the Apple export rewrites it
/// to a <c>zerus-note:</c> link whose label is escaped literal text.</summary>
internal sealed record MdWikiLink(string Label) : MdInline;

internal enum MdSpan
{
    Emphasis,
    Strong,
    Strikethrough,
    Link,
    Image,
}

internal sealed record MdContainer(MdSpan Kind, List<MdInline> Children, string Destination = "", string Title = "") : MdInline
{
    /// <summary>swift-markdown's <c>plainText</c>, without recursion.</summary>
    public string PlainText
    {
        get
        {
            var output = new StringBuilder();
            var pending = new Stack<MdInline>(Enumerable.Reverse(Children));
            while (pending.TryPop(out var node))
            {
                switch (node)
                {
                    case MdText text: output.Append(text.Text); break;
                    case MdCodeSpan code: output.Append(code.Code); break;
                    case MdSoftBreak or MdLineBreak: output.Append(' '); break;
                    case MdWikiLink wiki: output.Append(wiki.Label); break;
                    case MdContainer container:
                        for (var index = container.Children.Count - 1; index >= 0; index--) pending.Push(container.Children[index]);
                        break;
                }
            }
            return output.ToString();
        }
    }
}

/// <summary>CommonMark inline parsing with the GFM strikethrough and
/// extended-autolink extensions: delimiter-run emphasis, code spans, escapes,
/// entities, autolinks, raw HTML, inline/reference links and images.</summary>
internal sealed partial class MarkdownInlines
{
    internal const string OpenTag = @"<[A-Za-z][A-Za-z0-9-]*(?:\s+[A-Za-z_:][A-Za-z0-9_.:-]*(?:\s*=\s*(?:[^\s""'=<>`]+|'[^']*'|""[^""]*""))?)*\s*/?>";
    internal const string CloseTag = @"</[A-Za-z][A-Za-z0-9-]*\s*>";

    [GeneratedRegex(@"\G(?:" + OpenTag + "|" + CloseTag + @"|<!---->|<!--(?:-?[^>-])(?:-?[^-])*-->|<\?.*?\?>|<![A-Za-z][^>]*>|<!\[CDATA\[.*?\]\]>)", RegexOptions.Singleline)]
    private static partial Regex InlineHtml();

    [GeneratedRegex(@"\G<([A-Za-z][A-Za-z0-9+.-]{1,31}:[^\s<>]*)>")]
    private static partial Regex UriAutolink();

    [GeneratedRegex(@"\G<([A-Za-z0-9.!#$%&'*+/=?^_`{|}~-]+@[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*)>")]
    private static partial Regex EmailAutolink();

    [GeneratedRegex(@"\G(?:https?://|www\.)[A-Za-z0-9_-]+(?:\.[A-Za-z0-9_-]+)*[^\s<]*", RegexOptions.IgnoreCase)]
    private static partial Regex ExtendedAutolink();

    [GeneratedRegex(@"\G&(?:#[0-9]{1,7}|#[xX][0-9a-fA-F]{1,6}|[A-Za-z][A-Za-z0-9]{1,31});")]
    private static partial Regex Entity();

    [GeneratedRegex(@"\\([!-/:-@\[-`{-~])|&(?:#[0-9]{1,7}|#[xX][0-9a-fA-F]{1,6}|[A-Za-z][A-Za-z0-9]{1,31});")]
    private static partial Regex EscapeOrEntity();

    private sealed class Delimiter
    {
        public required LinkedListNode<MdInline> Node;
        public required char Character;
        public int Count;
        public bool CanOpen;
        public bool CanClose;
    }

    private sealed class Bracket
    {
        public required LinkedListNode<MdInline> Node;
        public required bool Image;
        public required int Position;
        public required int DelimiterBottom;
        public bool Active = true;
    }

    private readonly string _s;
    private readonly IReadOnlyDictionary<string, (string Destination, string Title)> _definitions;
    private readonly LinkedList<MdInline> _nodes = new();
    private readonly List<Delimiter> _delimiters = [];
    private readonly List<Bracket> _brackets = [];
    private readonly StringBuilder _text = new();
    private readonly HashSet<int> _unclosedTicks = [];

    private MarkdownInlines(string source, IReadOnlyDictionary<string, (string, string)> definitions)
    {
        _s = source;
        _definitions = definitions;
    }

    public static List<MdInline> Parse(string source, IReadOnlyDictionary<string, (string Destination, string Title)> definitions) =>
        new MarkdownInlines(source, definitions).Run();

    /// <summary>Resolves backslash escapes and entity references (destinations, titles, info strings).</summary>
    public static string Unescape(string value) =>
        value.Contains('\\', StringComparison.Ordinal) || value.Contains('&', StringComparison.Ordinal)
            ? EscapeOrEntity().Replace(value, match => match.Groups[1].Success ? match.Groups[1].Value : DecodeEntity(match.Value))
            : value;

    private static string DecodeEntity(string entity)
    {
        if (entity.StartsWith("&#", StringComparison.Ordinal))
        {
            var hex = entity[2] is 'x' or 'X';
            var digits = entity[(hex ? 3 : 2)..^1];
            var code = int.Parse(digits, hex ? NumberStyles.HexNumber : NumberStyles.None, CultureInfo.InvariantCulture);
            return code == 0 || code > 0x10FFFF || code is >= 0xD800 and <= 0xDFFF ? "\uFFFD" : char.ConvertFromUtf32(code);
        }
        return WebUtility.HtmlDecode(entity);
    }

    private void Flush()
    {
        if (_text.Length == 0) return;
        _nodes.AddLast(new MdText(_text.ToString()));
        _text.Clear();
    }

    private LinkedListNode<MdInline> AddText(string text)
    {
        Flush();
        return _nodes.AddLast(new MdText(text));
    }

    private List<MdInline> Run()
    {
        var position = 0;
        while (position < _s.Length)
        {
            var c = _s[position];
            switch (c)
            {
                case '\n':
                    LineBreak(hard: false);
                    position++;
                    while (position < _s.Length && _s[position] == ' ') position++;
                    continue;
                case '\\':
                    if (position + 1 < _s.Length && _s[position + 1] == '\n')
                    {
                        LineBreak(hard: true, trimmed: true);
                        position += 2;
                        while (position < _s.Length && _s[position] == ' ') position++;
                        continue;
                    }
                    if (position + 1 < _s.Length && IsAsciiPunctuation(_s[position + 1]))
                    {
                        _text.Append(_s[position + 1]);
                        position += 2;
                        continue;
                    }
                    break;
                case '`':
                    position = CodeSpan(position);
                    continue;
                case '&':
                    if (Entity().Match(_s, position) is { Success: true } entity)
                    {
                        _text.Append(DecodeEntity(entity.Value));
                        position += entity.Length;
                        continue;
                    }
                    break;
                case '<':
                    if (UriAutolink().Match(_s, position) is { Success: true } uri)
                    {
                        Flush();
                        _nodes.AddLast(new MdContainer(MdSpan.Link, [new MdText(uri.Groups[1].Value)], uri.Groups[1].Value));
                        position += uri.Length;
                        continue;
                    }
                    if (EmailAutolink().Match(_s, position) is { Success: true } email)
                    {
                        Flush();
                        _nodes.AddLast(new MdContainer(MdSpan.Link, [new MdText(email.Groups[1].Value)], "mailto:" + email.Groups[1].Value));
                        position += email.Length;
                        continue;
                    }
                    if (InlineHtml().Match(_s, position) is { Success: true } html)
                    {
                        Flush();
                        _nodes.AddLast(new MdInlineHtml(html.Value));
                        position += html.Length;
                        continue;
                    }
                    break;
                case '*' or '_' or '~':
                    position = DelimiterRun(position);
                    continue;
                case '[':
                    if (position + 1 < _s.Length && _s[position + 1] == '[' && WikiLink(position) is { } wikiEnd)
                    {
                        position = wikiEnd;
                        continue;
                    }
                    _brackets.Add(new Bracket { Node = AddText("["), Image = false, Position = position, DelimiterBottom = _delimiters.Count });
                    position++;
                    continue;
                case '!':
                    if (position + 1 < _s.Length && _s[position + 1] == '[')
                    {
                        _brackets.Add(new Bracket { Node = AddText("!["), Image = true, Position = position + 1, DelimiterBottom = _delimiters.Count });
                        position += 2;
                        continue;
                    }
                    break;
                case ']':
                    position = CloseBracket(position);
                    continue;
                default:
                    if ((c is 'h' or 'H' or 'w' or 'W') && (position == 0 || char.IsWhiteSpace(_s[position - 1]) || _s[position - 1] is '*' or '_' or '~' or '(')
                        && ExtendedAutolink().Match(_s, position) is { Success: true } auto && Trimmed(auto.Value) is { Length: > 0 } link
                        && (!link.StartsWith("www.", StringComparison.OrdinalIgnoreCase) || link.Length > 4) && !InsideLink())
                    {
                        Flush();
                        var destination = link.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "http://" + link : link;
                        _nodes.AddLast(new MdContainer(MdSpan.Link, [new MdText(link)], destination));
                        position += link.Length;
                        continue;
                    }
                    break;
            }
            _text.Append(c);
            position++;
        }
        Flush();
        ProcessEmphasis(0);
        return [.. _nodes];
    }

    private bool InsideLink() => _brackets.Any(bracket => !bracket.Image && bracket.Active);

    /// <summary>GFM extended-autolink trailing punctuation rules.</summary>
    private static string Trimmed(string value)
    {
        while (value.Length > 0)
        {
            var last = value[^1];
            if (last is '?' or '!' or '.' or ',' or ':' or '*' or '_' or '~' or '\'' or '"')
            {
                value = value[..^1];
            }
            else if (last == ')' && value.Count(c => c == ')') > value.Count(c => c == '('))
            {
                value = value[..^1];
            }
            else if (last == ';' && value.LastIndexOf('&') is var amp and >= 0 && value[(amp + 1)..^1].All(char.IsAsciiLetterOrDigit))
            {
                value = value[..amp];
            }
            else
            {
                break;
            }
        }
        var scheme = value.IndexOf("://", StringComparison.Ordinal);
        var host = scheme >= 0 ? value[(scheme + 3)..] : value;
        return host.Length == 0 || host.StartsWith('.') ? string.Empty : value;
    }

    private void LineBreak(bool hard, bool trimmed = false)
    {
        var trailing = 0;
        while (trailing < _text.Length && _text[_text.Length - 1 - trailing] == ' ') trailing++;
        if (!trimmed && trailing >= 2) hard = true;
        _text.Length -= trailing;
        Flush();
        _nodes.AddLast(hard ? new MdLineBreak() : new MdSoftBreak());
    }

    private int? WikiLink(int position)
    {
        var lineEnd = _s.IndexOf('\n', position);
        var close = _s.IndexOf("]]", position + 2, (lineEnd < 0 ? _s.Length : lineEnd) - position - 2, StringComparison.Ordinal);
        if (close < 0) return null;
        var raw = _s[position..(close + 2)];
        if (raw.Contains('\n', StringComparison.Ordinal) || raw[2..].Contains('[', StringComparison.Ordinal) || AppleReference.FromWikilink(raw) is not { } reference) return null;
        Flush();
        _nodes.AddLast(new MdWikiLink(reference.Label));
        return close + 2;
    }

    private int CodeSpan(int position)
    {
        var ticks = 0;
        while (position + ticks < _s.Length && _s[position + ticks] == '`') ticks++;
        // A run length with no closer later on cannot close from further on either.
        var search = _unclosedTicks.Contains(ticks) ? _s.Length : position + ticks;
        while (search < _s.Length)
        {
            var open = _s.IndexOf('`', search);
            if (open < 0) break;
            var run = 0;
            while (open + run < _s.Length && _s[open + run] == '`') run++;
            if (run == ticks)
            {
                var code = _s[(position + ticks)..open].Replace('\n', ' ');
                if (code.Length >= 2 && code[0] == ' ' && code[^1] == ' ' && code.Any(c => c != ' ')) code = code[1..^1];
                Flush();
                _nodes.AddLast(new MdCodeSpan(code));
                return open + run;
            }
            search = open + run;
        }
        _unclosedTicks.Add(ticks);
        _text.Append('`', ticks);
        return position + ticks;
    }

    private static bool IsAsciiPunctuation(char c) => c is >= '!' and <= '/' or >= ':' and <= '@' or >= '[' and <= '`' or >= '{' and <= '~';

    private static bool IsPunctuation(char c) => IsAsciiPunctuation(c) || char.IsPunctuation(c) || char.IsSymbol(c);

    private int DelimiterRun(int position)
    {
        var c = _s[position];
        var count = 0;
        while (position + count < _s.Length && _s[position + count] == c) count++;
        var before = position == 0 ? ' ' : _s[position - 1];
        var after = position + count >= _s.Length ? ' ' : _s[position + count];
        var left = !char.IsWhiteSpace(after) && (!IsPunctuation(after) || char.IsWhiteSpace(before) || IsPunctuation(before));
        var right = !char.IsWhiteSpace(before) && (!IsPunctuation(before) || char.IsWhiteSpace(after) || IsPunctuation(after));
        var node = AddText(new string(c, count));
        if (c == '~' && count > 2) return position + count;
        _delimiters.Add(new Delimiter
        {
            Node = node,
            Character = c,
            Count = count,
            CanOpen = c == '_' ? left && (!right || IsPunctuation(before)) : left,
            CanClose = c == '_' ? right && (!left || IsPunctuation(after)) : right,
        });
        return position + count;
    }

    private void ProcessEmphasis(int bottom)
    {
        var closerIndex = bottom;
        while (closerIndex < _delimiters.Count)
        {
            var closer = _delimiters[closerIndex];
            if (!closer.CanClose)
            {
                closerIndex++;
                continue;
            }
            var openerIndex = -1;
            // Bounded look-back keeps a paragraph of unmatched markers linear.
            for (var index = closerIndex - 1; index >= Math.Max(bottom, closerIndex - 1000); index--)
            {
                var candidate = _delimiters[index];
                if (candidate.Character != closer.Character || !candidate.CanOpen) continue;
                if (closer.Character == '~')
                {
                    if (candidate.Count != closer.Count) continue;
                }
                else if ((candidate.CanClose || closer.CanOpen) && (candidate.Count + closer.Count) % 3 == 0 && !(candidate.Count % 3 == 0 && closer.Count % 3 == 0))
                {
                    continue;
                }
                openerIndex = index;
                break;
            }
            if (openerIndex < 0)
            {
                if (!closer.CanOpen) _delimiters.RemoveAt(closerIndex);
                else closerIndex++;
                continue;
            }
            var opener = _delimiters[openerIndex];
            var use = closer.Character == '~' ? closer.Count : closer.Count >= 2 && opener.Count >= 2 ? 2 : 1;
            var kind = closer.Character == '~' ? MdSpan.Strikethrough : use == 2 ? MdSpan.Strong : MdSpan.Emphasis;
            opener.Count -= use;
            closer.Count -= use;
            opener.Node.Value = new MdText(new string(opener.Character, opener.Count));
            closer.Node.Value = new MdText(new string(closer.Character, closer.Count));
            var children = new List<MdInline>();
            while (opener.Node.Next is { } next && next != closer.Node)
            {
                children.Add(next.Value);
                _nodes.Remove(next);
            }
            _nodes.AddAfter(opener.Node, new MdContainer(kind, children));
            _delimiters.RemoveRange(openerIndex + 1, closerIndex - openerIndex - 1);
            closerIndex = openerIndex + 1;
            if (opener.Count == 0)
            {
                _nodes.Remove(opener.Node);
                _delimiters.RemoveAt(openerIndex);
                closerIndex--;
            }
            if (closer.Count == 0)
            {
                _nodes.Remove(closer.Node);
                _delimiters.RemoveAt(closerIndex);
            }
        }
        if (_delimiters.Count > bottom) _delimiters.RemoveRange(bottom, _delimiters.Count - bottom);
    }

    private int CloseBracket(int position)
    {
        if (_brackets.Count == 0)
        {
            _text.Append(']');
            return position + 1;
        }
        var opener = _brackets[^1];
        _brackets.RemoveAt(_brackets.Count - 1);
        if (!opener.Active)
        {
            _text.Append(']');
            return position + 1;
        }
        var end = position + 1;
        string destination, title;
        if (InlineDestination(ref end) is { } inline)
        {
            (destination, title) = inline;
        }
        else
        {
            end = position + 1;
            var label = _s[(opener.Position + 1)..position];
            if (end < _s.Length && _s[end] == '[' && _s.IndexOf(']', end + 1) is var labelClose and > 0 && !_s[(end + 1)..labelClose].Contains('[', StringComparison.Ordinal))
            {
                if (labelClose > end + 1) label = _s[(end + 1)..labelClose];
                end = labelClose + 1;
            }
            if (!_definitions.TryGetValue(MarkdownSyntax.NormalizeLabel(label), out var definition))
            {
                _text.Append(']');
                return position + 1;
            }
            (destination, title) = definition;
        }
        Flush();
        ProcessEmphasis(opener.DelimiterBottom);
        var children = new List<MdInline>();
        while (opener.Node.Next is { } next)
        {
            children.Add(next.Value);
            _nodes.Remove(next);
        }
        _nodes.AddAfter(opener.Node, new MdContainer(opener.Image ? MdSpan.Image : MdSpan.Link, children, destination, title));
        _nodes.Remove(opener.Node);
        if (!opener.Image)
        {
            foreach (var earlier in _brackets.Where(bracket => !bracket.Image)) earlier.Active = false;
        }
        return end;
    }

    private (string Destination, string Title)? InlineDestination(ref int position)
    {
        var index = position;
        if (index >= _s.Length || _s[index] != '(') return null;
        index++;
        SkipSpace(ref index);
        string destination;
        if (index < _s.Length && _s[index] == '<')
        {
            var close = index + 1;
            while (close < _s.Length && _s[close] is not ('>' or '\n' or '<'))
            {
                if (_s[close] == '\\') close++;
                close++;
            }
            if (close >= _s.Length || _s[close] != '>') return null;
            destination = _s[(index + 1)..close];
            index = close + 1;
        }
        else
        {
            var start = index;
            var depth = 0;
            while (index < _s.Length && !char.IsWhiteSpace(_s[index]) && !char.IsControl(_s[index]))
            {
                if (_s[index] == '\\' && index + 1 < _s.Length && IsAsciiPunctuation(_s[index + 1])) { index += 2; continue; }
                if (_s[index] == '(') depth++;
                else if (_s[index] == ')' && depth-- == 0) break;
                index++;
            }
            if (depth > 0) return null;
            destination = _s[start..index];
        }
        var beforeTitle = index;
        SkipSpace(ref index);
        var title = string.Empty;
        if (index < _s.Length && index > beforeTitle && _s[index] is '"' or '\'' or '(')
        {
            var closing = _s[index] == '(' ? ')' : _s[index];
            var close = index + 1;
            while (close < _s.Length && _s[close] != closing)
            {
                if (_s[close] == '\\') close++;
                close++;
            }
            if (close >= _s.Length) return null;
            title = _s[(index + 1)..close];
            index = close + 1;
            SkipSpace(ref index);
        }
        if (index >= _s.Length || _s[index] != ')') return null;
        position = index + 1;
        return (Unescape(destination), Unescape(title));
    }

    private void SkipSpace(ref int index)
    {
        while (index < _s.Length && _s[index] is ' ' or '\t' or '\n') index++;
    }
}
