using System.Text;
using System.Text.RegularExpressions;

namespace Zerus.Core.Editing;

public enum BlockKind
{
    /// <summary>A whitespace-only line. Shown as spacing, not edited directly.</summary>
    Blank,
    Paragraph,
    Heading,
    Bullet,
    Ordered,
    Task,
    Quote,
    Rule,
    /// <summary>A fenced code block (several source lines).</summary>
    Code,
    /// <summary>A pipe table (several source lines), edited as source.</summary>
    Table,
}

/// <summary>One editable unit of a note body. An unedited block serializes
/// to exactly the bytes it was parsed from; only edited blocks are rebuilt
/// from <see cref="Prefix"/>, <see cref="Text"/>, and <see cref="Ending"/>.</summary>
public sealed class Block
{
    internal Block(BlockKind kind, string prefix, string text, string ending, string? original)
    {
        Kind = kind;
        Prefix = prefix;
        Text = text;
        Ending = ending;
        Original = original;
    }

    public BlockKind Kind { get; private set; }

    /// <summary>Source before the editable text on a line block: indentation,
    /// markers, and the spacing after them. For a code block, the opening fence
    /// line including its line ending.</summary>
    public string Prefix { get; private set; }

    /// <summary>The editable content. Multi-line for code and table blocks,
    /// always using <c>\n</c> internally.</summary>
    public string Text { get; private set; }

    /// <summary>The line ending after the block: <c>\n</c>, <c>\r\n</c>, or empty at end of file.</summary>
    public string Ending { get; internal set; }

    /// <summary>Exact source while unedited; null once the block changed.</summary>
    public string? Original { get; private set; }

    /// <summary>A code block's closing fence line (without ending), or null when unterminated.</summary>
    public string? ClosingFence { get; private set; }

    /// <summary>For an indented code block (CommonMark 4-space code), the
    /// indentation written before each line; null for fenced code.</summary>
    public string? CodeIndent { get; private set; }

    /// <summary>The newline used between lines inside a multi-line block.</summary>
    public string InnerNewline { get; private set; } = "\n";

    /// <summary>The block-quote markers (<c>&gt; </c>, <c>&gt; &gt; </c> …) of a
    /// list item, code block or table nested in a quote (MacQuoteContext);
    /// empty otherwise. <see cref="Prefix"/> and <see cref="Text"/> hold the
    /// content inside the quote, so list, code and table editing work
    /// unchanged, and an edited block writes the quote back on every line.
    /// Plain quoted text stays a <see cref="BlockKind.Quote"/> block whose
    /// prefix is the markers.</summary>
    public string Quote { get; internal set; } = string.Empty;

    public bool IsDirty => Original is null;

    public bool IsEditable => Kind is not (BlockKind.Blank or BlockKind.Rule);

    public bool IsListItem => Kind is BlockKind.Bullet or BlockKind.Ordered or BlockKind.Task;

    /// <summary>Heading level 1–6, otherwise 0.</summary>
    public int HeadingLevel => Kind == BlockKind.Heading ? Prefix.TrimStart(' ').TakeWhile(c => c == '#').Count() : 0;

    /// <summary>Leading indentation width in columns (tabs count as 4).</summary>
    public int Indent => IndentWidth(LeadingWhitespace(Prefix));

    public bool IsChecked => Kind == BlockKind.Task && MarkdownBlocks.TaskBox().Match(Prefix) is { Success: true } box && box.Groups[1].Value is "x" or "X";

    /// <summary>The list marker as written: "-", "*", "+", "3." or "3)".</summary>
    public string ListMarker
    {
        get
        {
            if (!IsListItem) return string.Empty;
            var trimmed = Prefix.TrimStart(' ', '\t');
            var end = trimmed.IndexOfAny([' ', '\t']);
            return end < 0 ? trimmed : trimmed[..end];
        }
    }

    /// <summary>Number of an ordered item, else 0.</summary>
    public int Number => Kind == BlockKind.Ordered || (Kind == BlockKind.Task && char.IsAsciiDigit(ListMarker.FirstOrDefault()))
        ? int.Parse(ListMarker.TrimEnd('.', ')'), System.Globalization.CultureInfo.InvariantCulture)
        : 0;

    /// <summary>Code fence info string (language), else empty.</summary>
    public string CodeLanguage => Kind == BlockKind.Code
        ? Prefix.TrimEnd('\r', '\n').TrimStart(' ').TrimStart('`', '~').Trim()
        : string.Empty;

    public string Source => Original ?? Render();

    private string Render()
    {
        var plain = RenderPlain();
        if (Quote.Length == 0) return plain;
        // MacQuoteContext.spelling: every line of the edited block keeps the quote.
        var body = plain[..(plain.Length - Ending.Length)];
        return Quote + body.Replace("\n", "\n" + Quote, StringComparison.Ordinal) + Ending;
    }

    private string RenderPlain() => Kind switch
    {
        BlockKind.Code when CodeIndent is not null => RenderIndented(),
        BlockKind.Code => Prefix
            + (Text.Length > 0 && !Prefix.EndsWith('\n') ? InnerNewline : string.Empty)
            + (Text.Length > 0 ? Text.Replace("\n", InnerNewline, StringComparison.Ordinal) + (ClosingFence is null ? string.Empty : InnerNewline) : string.Empty)
            + (ClosingFence ?? string.Empty)
            + Ending,
        BlockKind.Table => Text.Replace("\n", InnerNewline, StringComparison.Ordinal) + Ending,
        _ => Prefix + Text + Ending,
    };

    /// <summary>MacIndentedCode.markdown: each line re-indented; a body whose
    /// first or last line is blank can't be indented code and becomes fenced.</summary>
    private string RenderIndented()
    {
        var lines = Text.Split('\n');
        if (lines[0].Trim(' ', '\t').Length == 0 || lines[^1].Trim(' ', '\t').Length == 0)
        {
            var fence = "```";
            while (Text.Contains(fence, StringComparison.Ordinal)) fence += "`";
            return fence + InnerNewline + (Text.Length > 0 ? Text.Replace("\n", InnerNewline, StringComparison.Ordinal) + InnerNewline : string.Empty) + fence + Ending;
        }
        return string.Join(InnerNewline, lines.Select(line => CodeIndent + line)) + Ending;
    }

    internal void SetText(string text)
    {
        if (text == Text) return;
        Text = text;
        Original = null;
    }

    internal void Reshape(BlockKind kind, string prefix, string text, string? quote = null)
    {
        quote ??= Quote;
        if (kind == Kind && prefix == Prefix && text == Text && quote == Quote) return;
        Kind = kind;
        Prefix = prefix;
        Text = text;
        Quote = quote;
        Original = null;
    }

    internal void MarkDirty() => Original = null;

    /// <summary>This code block's Markdown with other body text (part of it
    /// selected): same fence, language, indentation and quote.</summary>
    internal string CodeSource(string text) =>
        new Block(Kind, Prefix, text, Ending, null) { ClosingFence = ClosingFence, CodeIndent = CodeIndent, InnerNewline = InnerNewline, Quote = Quote }.Source;

    internal static Block Code(string openingLine, string openingEnding, string text, string? closing, string ending, string innerNewline, string? original) =>
        new(BlockKind.Code, openingLine + openingEnding, text, ending, original) { ClosingFence = closing, InnerNewline = innerNewline };

    internal static Block IndentedCode(string indent, string text, string ending, string innerNewline, string original) =>
        new(BlockKind.Code, string.Empty, text, ending, original) { CodeIndent = indent, InnerNewline = innerNewline };

    internal static Block Table(string text, string ending, string innerNewline, string? original) =>
        new(BlockKind.Table, string.Empty, text, ending, original) { InnerNewline = innerNewline };

    internal static string LeadingWhitespace(string value) => value[..(value.Length - value.TrimStart(' ', '\t').Length)];

    internal static int IndentWidth(string whitespace) => whitespace.Sum(c => c == '\t' ? 4 : 1);

    public override string ToString() => $"{Kind}: {Quote}{Prefix}|{Text}";
}

/// <summary>Splits a Markdown note body into <see cref="Block"/>s and
/// classifies single lines. Deliberately line-oriented: every source line
/// belongs to exactly one block, so the document always round-trips.</summary>
public static partial class MarkdownBlocks
{
    [GeneratedRegex(@"^ {0,3}(?:(?:-[ \t]*){3,}|(?:\*[ \t]*){3,}|(?:_[ \t]*){3,})$")]
    private static partial Regex RuleLine();

    [GeneratedRegex(@"^( {0,3}#{1,6})(?:([ \t]+)|$)")]
    private static partial Regex HeadingPrefix();

    [GeneratedRegex(@"^([ \t]*(?:[-*+]|[0-9]{1,9}[.)])[ \t]+\[[ xX]\](?:[ \t]+|$))")]
    private static partial Regex TaskPrefix();

    [GeneratedRegex(@"\[([ xX])\]")]
    internal static partial Regex TaskBox();

    [GeneratedRegex(@"^([ \t]*[-*+](?:[ \t]+|$))")]
    private static partial Regex BulletPrefix();

    [GeneratedRegex(@"^([ \t]*[0-9]{1,9}[.)](?:[ \t]+|$))")]
    private static partial Regex OrderedPrefix();

    [GeneratedRegex(@"^( {0,3}(?:>[ \t]?)+)")]
    private static partial Regex QuotePrefix();

    [GeneratedRegex(@"^( {0,3})(`{3,}|~{3,})(.*)$")]
    private static partial Regex FenceOpen();

    [GeneratedRegex(@"^[ \t]*\|?[ \t]*:?-+:?[ \t]*(\|[ \t]*:?-+:?[ \t]*)*\|?[ \t]*$")]
    private static partial Regex TableDelimiter();

    /// <summary>Classifies one line (without its ending) as a line block.</summary>
    public static (BlockKind Kind, string Prefix, string Text) ClassifyLine(string line)
    {
        if (line.Trim(' ', '\t').Length == 0) return (BlockKind.Blank, line, string.Empty);
        if (RuleLine().IsMatch(line)) return (BlockKind.Rule, line, string.Empty);
        if (HeadingPrefix().Match(line) is { Success: true } heading) return Split(BlockKind.Heading, line, heading.Length);
        if (TaskPrefix().Match(line) is { Success: true } task) return Split(BlockKind.Task, line, task.Length);
        if (BulletPrefix().Match(line) is { Success: true } bullet) return Split(BlockKind.Bullet, line, bullet.Length);
        if (OrderedPrefix().Match(line) is { Success: true } ordered) return Split(BlockKind.Ordered, line, ordered.Length);
        if (QuotePrefix().Match(line) is { Success: true } quote) return Split(BlockKind.Quote, line, quote.Length);
        return Split(BlockKind.Paragraph, line, Block.LeadingWhitespace(line).Length);

        static (BlockKind, string, string) Split(BlockKind kind, string line, int at) => (kind, line[..at], line[at..]);
    }

    public static List<Block> Parse(string body)
    {
        var lines = SplitLines(body);
        var blocks = new List<Block>();
        var index = 0;
        // Inside a list (items, the blank lines and indented lines after
        // them), indented lines continue the item rather than start code.
        var listContext = false;
        while (index < lines.Count)
        {
            var (line, ending) = lines[index];
            if (QuotePrefix().Match(line) is { Success: true } quoted && ParseQuoted(lines, index, quoted.Value, blocks) is { } next)
            {
                index = next;
                listContext = false;
                continue;
            }
            if (FenceOpen().Match(line) is { Success: true } fence && !(fence.Groups[2].Value[0] == '`' && fence.Groups[3].Value.Contains('`', StringComparison.Ordinal)))
            {
                index = ParseFence(lines, index, fence, blocks);
                listContext = false;
                continue;
            }
            if (TableStart(lines, index))
            {
                index = ParseTable(lines, index, index, blocks);
                listContext = false;
                continue;
            }
            if (MarkdownTable.WidthComment(line) is not null)
            {
                var table = index + 1;
                while (table < lines.Count && lines[table].Line.Trim(' ', '\t').Length == 0) table++;
                if (TableStart(lines, table))
                {
                    index = ParseTable(lines, index, table, blocks);
                    listContext = false;
                    continue;
                }
            }
            if (!listContext && CodeIndentOf(line) is { } indent && (blocks.Count == 0 || blocks[^1].Kind is BlockKind.Blank or BlockKind.Heading or BlockKind.Rule))
            {
                index = ParseIndented(lines, index, indent, blocks);
                continue;
            }
            var (kind, prefix, text) = ClassifyLine(line);
            blocks.Add(new Block(kind, prefix, text, ending, line + ending));
            listContext = kind switch
            {
                BlockKind.Bullet or BlockKind.Ordered or BlockKind.Task => true,
                BlockKind.Blank => listContext,
                _ => listContext && Block.IndentWidth(Block.LeadingWhitespace(line)) >= 2,
            };
            index++;
        }
        return blocks;
    }

    /// <summary>Lists, fenced code and tables inside a block quote
    /// (MacQuotedCards): returns the index after the block, or null when the
    /// line is ordinary quoted text.</summary>
    private static int? ParseQuoted(List<(string Line, string Ending)> lines, int start, string quote, List<Block> blocks)
    {
        var depth = quote.Count(c => c == '>');
        var rest = lines[start].Line[quote.Length..];
        if (FenceOpen().Match(rest) is { Success: true } fence && !(fence.Groups[2].Value[0] == '`' && fence.Groups[3].Value.Contains('`', StringComparison.Ordinal)))
        {
            return ParseQuotedFence(lines, start, quote, depth, fence.Groups[2].Value, blocks);
        }
        if (start + 1 < lines.Count && Unquote(lines[start + 1].Line, depth) is { } delimiter
            && rest.Contains('|', StringComparison.Ordinal) && TableDelimiter().IsMatch(delimiter) && delimiter.Contains('-', StringComparison.Ordinal))
        {
            var original = new StringBuilder();
            var rows = new List<string>();
            var innerNewline = "\n";
            var index = start;
            while (index < lines.Count && Unquote(lines[index].Line, depth) is { } row && row.Contains('|', StringComparison.Ordinal) && row.Trim().Length > 0)
            {
                original.Append(lines[index].Line).Append(lines[index].Ending);
                rows.Add(row);
                if (index + 1 < lines.Count && lines[index].Ending.Length > 0) innerNewline = lines[index].Ending;
                index++;
            }
            var table = Block.Table(string.Join('\n', rows), lines[index - 1].Ending, innerNewline, original.ToString());
            table.Quote = quote;
            blocks.Add(table);
            return index;
        }
        var (kind, prefix, text) = ClassifyLine(rest);
        if (kind is BlockKind.Bullet or BlockKind.Ordered or BlockKind.Task)
        {
            var (line, ending) = lines[start];
            blocks.Add(new Block(kind, prefix, text, ending, line + ending) { Quote = quote });
            return start + 1;
        }
        return null;
    }

    /// <summary>A fence inside a quote runs to its closing fence or to the
    /// end of the quote, whichever comes first.</summary>
    private static int ParseQuotedFence(List<(string Line, string Ending)> lines, int start, string quote, int depth, string marker, List<Block> blocks)
    {
        var (opening, openingEnding) = lines[start];
        var original = new StringBuilder(opening).Append(openingEnding);
        var inner = new List<string>();
        var innerNewline = openingEnding.Length > 0 ? openingEnding : "\n";
        var index = start + 1;
        for (; index < lines.Count; index++)
        {
            var (line, ending) = lines[index];
            if (Unquote(line, depth) is not { } row) break;
            var trimmed = row.TrimStart(' ');
            original.Append(line).Append(ending);
            if (row.Length - trimmed.Length <= 3
                && trimmed.StartsWith(marker, StringComparison.Ordinal)
                && trimmed.TrimEnd(' ', '\t').All(c => c == marker[0]))
            {
                var closed = Block.Code(opening[quote.Length..], openingEnding, string.Join('\n', inner), row, ending, innerNewline, original.ToString());
                closed.Quote = quote;
                blocks.Add(closed);
                return index + 1;
            }
            inner.Add(row);
            if (ending.Length > 0) innerNewline = ending;
        }
        // Unterminated: the end of the quote (or of the note) ends the code.
        var block = index == start + 1
            ? Block.Code(opening[quote.Length..], string.Empty, string.Empty, null, openingEnding, innerNewline, original.ToString())
            : Block.Code(opening[quote.Length..], openingEnding, string.Join('\n', inner), null, lines[index - 1].Ending, innerNewline, original.ToString());
        block.Quote = quote;
        blocks.Add(block);
        return index;
    }

    /// <summary>The line without <paramref name="depth"/> quote markers (each
    /// with up to three spaces before it and one space or tab after it), or
    /// null when the line is not inside a quote that deep.</summary>
    internal static string? Unquote(string line, int depth)
    {
        var index = 0;
        for (var level = 0; level < depth; level++)
        {
            var spaces = 0;
            while (index < line.Length && line[index] == ' ' && spaces < 3)
            {
                index++;
                spaces++;
            }
            if (index >= line.Length || line[index] != '>') return null;
            index++;
            if (index < line.Length && line[index] is ' ' or '\t') index++;
        }
        return line[index..];
    }

    private static bool TableStart(List<(string Line, string Ending)> lines, int index) =>
        index + 1 < lines.Count
        && lines[index].Line.Contains('|', StringComparison.Ordinal)
        && TableDelimiter().IsMatch(lines[index + 1].Line)
        && lines[index + 1].Line.Contains('-', StringComparison.Ordinal);

    /// <summary>The leading whitespace making up exactly four columns when the
    /// line is indented code (CommonMark), else null.</summary>
    internal static string? CodeIndentOf(string line)
    {
        if (line.Trim(' ', '\t').Length == 0) return null;
        var columns = 0;
        var length = 0;
        while (length < line.Length && columns < 4 && line[length] is ' ' or '\t')
        {
            columns = line[length] == '\t' ? columns + 4 - columns % 4 : columns + 1;
            length++;
        }
        return columns >= 4 ? line[..length] : null;
    }

    /// <summary>Removes up to four columns of indentation (a tab that
    /// overshoots keeps its remaining columns as spaces).</summary>
    private static string StripCodeIndent(string line)
    {
        var columns = 0;
        var index = 0;
        while (index < line.Length && columns < 4 && line[index] is ' ' or '\t')
        {
            var next = line[index] == '\t' ? columns + 4 - columns % 4 : columns + 1;
            if (next > 4) return new string(' ', next - 4) + line[(index + 1)..];
            columns = next;
            index++;
        }
        return line[index..];
    }

    /// <summary>Indented code: indented lines and the blank lines between
    /// them. Trailing blank lines stay ordinary blank blocks.</summary>
    private static int ParseIndented(List<(string Line, string Ending)> lines, int start, string indent, List<Block> blocks)
    {
        var last = start;
        for (var index = start + 1; index < lines.Count; index++)
        {
            var line = lines[index].Line;
            if (line.Trim(' ', '\t').Length == 0) continue;
            if (CodeIndentOf(line) is null) break;
            last = index;
        }
        var original = new StringBuilder();
        var inner = new List<string>();
        var innerNewline = lines[start].Ending.Length > 0 ? lines[start].Ending : "\n";
        for (var index = start; index <= last; index++)
        {
            var (line, ending) = lines[index];
            original.Append(line).Append(ending);
            inner.Add(StripCodeIndent(line));
        }
        blocks.Add(Block.IndentedCode(indent, string.Join('\n', inner), lines[last].Ending, innerNewline, original.ToString()));
        return last + 1;
    }

    private static int ParseFence(List<(string Line, string Ending)> lines, int start, Match fence, List<Block> blocks)
    {
        var marker = fence.Groups[2].Value;
        var (opening, openingEnding) = lines[start];
        var original = new StringBuilder(opening).Append(openingEnding);
        var inner = new List<string>();
        var innerNewline = openingEnding.Length > 0 ? openingEnding : "\n";
        for (var index = start + 1; index < lines.Count; index++)
        {
            var (line, ending) = lines[index];
            var trimmed = line.TrimStart(' ');
            if (line.Length - trimmed.Length <= 3
                && trimmed.StartsWith(marker, StringComparison.Ordinal)
                && trimmed.TrimEnd(' ', '\t').All(c => c == marker[0]))
            {
                original.Append(line).Append(ending);
                blocks.Add(Block.Code(opening, openingEnding, string.Join('\n', inner), line, ending, innerNewline, original.ToString()));
                return index + 1;
            }
            original.Append(line).Append(ending);
            inner.Add(line);
            if (ending.Length > 0) innerNewline = ending;
        }
        // Unterminated: the fence runs to the end of the note.
        var lastEnding = start + 1 < lines.Count ? lines[^1].Ending : string.Empty;
        var text = string.Join('\n', inner);
        if (start + 1 >= lines.Count)
        {
            blocks.Add(Block.Code(opening, string.Empty, string.Empty, null, openingEnding, innerNewline, original.ToString()));
        }
        else
        {
            blocks.Add(Block.Code(opening, openingEnding, text, null, lastEnding, innerNewline, original.ToString()));
        }
        return lines.Count;
    }

    private static int ParseTable(List<(string Line, string Ending)> lines, int start, int header, List<Block> blocks)
    {
        var original = new StringBuilder();
        var rows = new List<string>();
        var innerNewline = "\n";
        // A web-editor width comment and the blank lines after it belong to the table.
        for (var marker = start; marker < header; marker++)
        {
            original.Append(lines[marker].Line).Append(lines[marker].Ending);
            rows.Add(lines[marker].Line);
            if (lines[marker].Ending.Length > 0) innerNewline = lines[marker].Ending;
        }
        var index = header;
        while (index < lines.Count && lines[index].Line.Contains('|', StringComparison.Ordinal) && lines[index].Line.Trim().Length > 0)
        {
            var (line, ending) = lines[index];
            original.Append(line).Append(ending);
            rows.Add(line);
            if (index + 1 < lines.Count && ending.Length > 0) innerNewline = ending;
            index++;
        }
        blocks.Add(Block.Table(string.Join('\n', rows), lines[index - 1].Ending, innerNewline, original.ToString()));
        return index;
    }

    /// <summary>Lines with their exact endings. A final line without a newline
    /// has an empty ending; an empty body has no lines.</summary>
    internal static List<(string Line, string Ending)> SplitLines(string body)
    {
        var lines = new List<(string, string)>();
        var start = 0;
        while (start < body.Length)
        {
            var newline = body.IndexOf('\n', start);
            if (newline < 0)
            {
                lines.Add((body[start..], string.Empty));
                break;
            }
            var hasReturn = newline > start && body[newline - 1] == '\r';
            var lineEnd = hasReturn ? newline - 1 : newline;
            lines.Add((body[start..lineEnd], hasReturn ? "\r\n" : "\n"));
            start = newline + 1;
        }
        return lines;
    }
}
