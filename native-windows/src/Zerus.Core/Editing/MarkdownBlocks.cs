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

    /// <summary>The newline used between lines inside a multi-line block.</summary>
    public string InnerNewline { get; private set; } = "\n";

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

    private string Render() => Kind switch
    {
        BlockKind.Code => Prefix
            + (Text.Length > 0 && !Prefix.EndsWith('\n') ? InnerNewline : string.Empty)
            + (Text.Length > 0 ? Text.Replace("\n", InnerNewline, StringComparison.Ordinal) + (ClosingFence is null ? string.Empty : InnerNewline) : string.Empty)
            + (ClosingFence ?? string.Empty)
            + Ending,
        BlockKind.Table => Text.Replace("\n", InnerNewline, StringComparison.Ordinal) + Ending,
        _ => Prefix + Text + Ending,
    };

    internal void SetText(string text)
    {
        if (text == Text) return;
        Text = text;
        Original = null;
    }

    internal void Reshape(BlockKind kind, string prefix, string text)
    {
        if (kind == Kind && prefix == Prefix && text == Text) return;
        Kind = kind;
        Prefix = prefix;
        Text = text;
        Original = null;
    }

    internal void MarkDirty() => Original = null;

    internal static Block Code(string openingLine, string openingEnding, string text, string? closing, string ending, string innerNewline, string? original) =>
        new(BlockKind.Code, openingLine + openingEnding, text, ending, original) { ClosingFence = closing, InnerNewline = innerNewline };

    internal static Block Table(string text, string ending, string innerNewline, string? original) =>
        new(BlockKind.Table, string.Empty, text, ending, original) { InnerNewline = innerNewline };

    internal static string LeadingWhitespace(string value) => value[..(value.Length - value.TrimStart(' ', '\t').Length)];

    internal static int IndentWidth(string whitespace) => whitespace.Sum(c => c == '\t' ? 4 : 1);

    public override string ToString() => $"{Kind}: {Prefix}|{Text}";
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
        while (index < lines.Count)
        {
            var (line, ending) = lines[index];
            if (FenceOpen().Match(line) is { Success: true } fence && !(fence.Groups[2].Value[0] == '`' && fence.Groups[3].Value.Contains('`', StringComparison.Ordinal)))
            {
                index = ParseFence(lines, index, fence, blocks);
                continue;
            }
            if (line.Contains('|', StringComparison.Ordinal)
                && index + 1 < lines.Count
                && TableDelimiter().IsMatch(lines[index + 1].Line)
                && lines[index + 1].Line.Contains('-', StringComparison.Ordinal))
            {
                index = ParseTable(lines, index, blocks);
                continue;
            }
            var (kind, prefix, text) = ClassifyLine(line);
            blocks.Add(new Block(kind, prefix, text, ending, line + ending));
            index++;
        }
        return blocks;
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

    private static int ParseTable(List<(string Line, string Ending)> lines, int start, List<Block> blocks)
    {
        var index = start;
        var original = new StringBuilder();
        var rows = new List<string>();
        var innerNewline = "\n";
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
