using System.Text;
using System.Text.RegularExpressions;

namespace Zerus.Core.Editing;

/// <summary>
/// Backspace at the start of quoted text (port of <c>MacQuoteEditing</c>,
/// native-macos/Sources/MacQuoteEditing.swift). Quoted text is one
/// <see cref="BlockKind.Quote"/> block per line here, as each Markdown line is
/// its own row in the Mac's text view.
/// <list type="bullet">
/// <item><c>mergingAtStart</c>: after preceding text (blank lines and empty
/// quote separators skipped), the quoted line joins that text block and leaves
/// the quote; quotes left empty disappear, later quote children stay, and a
/// deeper quote that follows keeps a separator line. An empty paragraph before
/// it is removed instead. A line that continues a paragraph, or text that
/// continues one, is refused, as the Mac's structure check refuses it.</item>
/// <item><c>removingAtStart</c>: with nothing before it, the innermost quote
/// that starts the note loses one quote level on every line, keeping a list at
/// its end apart from a list after it.</item>
/// </list>
/// Code, a table or a rule before the line leaves Backspace without a quote
/// edit, as on the Mac (whose text view then deletes the line break).
/// </summary>
public sealed partial class BlockDocument
{
    public const string QuoteMergeRefusal = "This quote paragraph could not be merged without changing its blocks. Use Markdown source to edit this boundary.";
    public const string QuoteRemoveRefusal = "This quote could not be removed without changing its blocks. Use Markdown source to edit this boundary.";

    /// <summary>A quote Backspace that was handled: the caret, or null when
    /// nothing changed (refused, or nothing a quote edit can do).</summary>
    private sealed record QuoteBackspace(CaretTarget? Caret);

    /// <summary>The quote markers' depth of a block (MacBlockPrefix.depth).</summary>
    private static int QuoteDepth(Block block) => QuoteMarkers(block).Count(c => c == '>');

    private static string QuoteMarkers(Block block) => block.Kind == BlockKind.Quote ? block.Prefix : block.Quote;

    private static bool IsBlankText(string text) => text.Trim().Length == 0;

    /// <summary>Whether <paramref name="after"/>, right below
    /// <paramref name="before"/>, continues its paragraph (CommonMark
    /// paragraph continuation and lazy quote lines) instead of starting a block.</summary>
    private static bool ContinuesParagraph(Block before, Block after)
    {
        if (IsBlankText(after.Text) || IsBlankText(before.Text) || before.Text.Length == 0) return false;
        var beforeText = before.Kind == BlockKind.Quote || before.Kind == BlockKind.Paragraph || (before.IsListItem && before.ItemHeadingMarker.Length == 0);
        if (!beforeText) return false;
        return after.Kind switch
        {
            BlockKind.Quote => before.Kind != BlockKind.Paragraph && QuoteDepth(before) >= QuoteDepth(after),
            // A Markdown line without quote markers right under quoted text is a lazy continuation.
            BlockKind.Paragraph => QuoteDepth(before) > 0 && after.Prefix.Length == 0,
            _ => false,
        };
    }

    /// <summary>Whether block <paramref name="index"/> is the first line of
    /// its paragraph (a Mac row that starts a Markdown paragraph or heading).</summary>
    private bool StartsParagraph(int index) =>
        !_blocks[index].Text.Contains('\n') && !(index > 0 && ContinuesParagraph(_blocks[index - 1], _blocks[index]));

    private static bool IsEmptyParagraph(Block block)
    {
        if (block.Kind is not (BlockKind.Paragraph or BlockKind.Heading) || block.Quote.Length > 0) return false;
        var visible = block.Text.Replace("​", string.Empty, StringComparison.Ordinal)
            .Replace("&#8203;", string.Empty, StringComparison.Ordinal)
            .Replace("&#x200B;", string.Empty, StringComparison.OrdinalIgnoreCase);
        return IsBlankText(visible);
    }

    private QuoteBackspace? BackspaceQuote(int index, out string? refusal)
    {
        refusal = null;
        var block = _blocks[index];
        var previous = index - 1;
        while (previous >= 0)
        {
            var row = _blocks[previous];
            if (row.Kind is BlockKind.Code or BlockKind.Table or BlockKind.Rule) return new QuoteBackspace(null);
            // Whitespace-only rows are skipped unless they are an empty
            // paragraph or a heading (MacQuoteEditing: macEmptyParagraph/heading).
            if (row.Kind == BlockKind.Blank || ((row.Kind == BlockKind.Quote || row.IsListItem) && IsBlankText(row.Text)))
            {
                previous--;
                continue;
            }
            break;
        }
        if (previous < 0) return RemoveLeadingQuote(index, out refusal);

        // mergingAtStart
        var target = _blocks[previous];
        if (!StartsParagraph(index) || !StartsParagraph(previous) || target.Underline is not null && target.Text.Contains('\n'))
        {
            refusal = QuoteMergeRefusal;
            return new QuoteBackspace(null);
        }
        var next = index + 1 < _blocks.Count ? _blocks[index + 1] : null;
        // The quoted paragraph must be this one line: its continuation would stay behind.
        if (next is not null && ContinuesParagraph(block, next))
        {
            refusal = QuoteMergeRefusal;
            return new QuoteBackspace(null);
        }
        if (IsEmptyParagraph(target))
        {
            // The empty paragraph (and the blank lines after it) go; the quote stays.
            _blocks.RemoveRange(previous, index - previous);
            return new QuoteBackspace(new CaretTarget(previous, 0));
        }
        // A deeper quote after the merged line starts a new block: keep a
        // separator line at the receiving block's quote level.
        var separator = next is not null && QuoteDepth(next) > QuoteDepth(target);
        var quotes = QuoteMarkers(target).TrimStart(' ');
        if (!separator && next is not null && target.Kind != BlockKind.Heading && target.Underline is null && ContinuesParagraph(target, next))
        {
            // The text after the quote would join the merged paragraph.
            refusal = QuoteMergeRefusal;
            return new QuoteBackspace(null);
        }
        var caret = target.Text.Length;
        target.SetText(target.Text + block.Text);
        if (separator)
        {
            var row = quotes.Length == 0
                ? new Block(BlockKind.Blank, string.Empty, string.Empty, Newline, null)
                : new Block(BlockKind.Quote, quotes.TrimEnd(' ', '\t'), string.Empty, Newline, null);
            if (next!.Kind == BlockKind.Quote && IsBlankText(next.Text)) _blocks[index + 1] = row;
            else _blocks.Insert(index + 1, row);
        }
        RemoveJoined(previous, index);
        return new QuoteBackspace(new CaretTarget(previous, caret));
    }

    /// <summary>removingAtStart: the quote that starts the note (its innermost
    /// nested quote) loses one quote level on every line it spans.</summary>
    private QuoteBackspace? RemoveLeadingQuote(int index, out string? refusal)
    {
        refusal = null;
        var depth = QuoteDepth(_blocks[index]);
        // The innermost quote begins at the first line of this depth.
        var start = index;
        while (start > 0 && _blocks[start - 1].Kind != BlockKind.Blank && QuoteDepth(_blocks[start - 1]) >= depth) start--;
        var end = index;
        while (end < _blocks.Count && (QuoteDepth(_blocks[end]) >= depth || (end > index && ContinuesParagraph(_blocks[end - 1], _blocks[end]))))
        {
            end++;
        }
        var part = new StringBuilder();
        var lines = SplitSourceLines(string.Concat(_blocks.Skip(start).Take(end - start).Select(block => block.Source)));
        var outer = StripQuote(lines[0].Text, depth - 1).Prefix;
        foreach (var (text, ending) in lines)
        {
            if (text.Length == 0 && ending.Length == 0) continue;
            var prefix = StripQuote(text, depth - 1).Prefix;
            var body = StripQuote(text, depth).Text;
            part.Append(body.Length == 0 ? prefix.TrimEnd(' ', '\t') : prefix + body).Append(ending);
        }
        var stripped = part.ToString();
        // A quote boundary can separate same-marker lists: keep their
        // independent starts by changing the unwrapped list's final delimiter.
        var after = end;
        while (after < _blocks.Count && _blocks[after].Kind == BlockKind.Blank) after++;
        var last = end - 1;
        while (last > index && _blocks[last].Kind == BlockKind.Quote && IsBlankText(_blocks[last].Text) && QuoteDepth(_blocks[last]) == depth) last--;
        if (after < _blocks.Count && _blocks[last].IsListItem && QuoteDepth(_blocks[last]) == depth && _blocks[after].IsListItem
            && QuoteDepth(_blocks[after]) == depth - 1 && SameList(_blocks[last], _blocks[after]))
        {
            stripped = SwapListMarkers(stripped, depth - 1, _blocks[last]);
        }
        // Text unwrapped right above a dash line would make it a setext heading.
        if (end < _blocks.Count && _blocks[end].Kind == BlockKind.Rule && SetextDash().IsMatch(_blocks[end].Source.TrimEnd('\r', '\n'))
            && _blocks[end - 1].Kind == BlockKind.Quote && !IsBlankText(_blocks[end - 1].Text))
        {
            var ending = lines.Count > 1 && lines[^1].Ending.Length == 0 ? lines[^2].Ending : lines[^1].Ending;
            if (ending.Length == 0) ending = Newline;
            stripped += (stripped.EndsWith('\n') || stripped.EndsWith('\r') ? string.Empty : ending) + outer.TrimEnd(' ', '\t') + ending;
        }
        var before = string.Concat(_blocks.Take(start).Select(block => block.Source));
        var rest = string.Concat(_blocks.Skip(end).Select(block => block.Source));
        var blocks = MarkdownBlocks.Parse(before + stripped + rest);
        // The caret stays at the start of the same text, now one level out.
        var offset = before.Length + StrippedLength(lines, StartLine(lines, string.Concat(_blocks.Skip(start).Take(index - start).Select(block => block.Source)).Length), depth);
        var position = 0;
        var target = -1;
        for (var i = 0; i < blocks.Count; i++)
        {
            if (position == offset)
            {
                target = i;
                break;
            }
            position += blocks[i].Source.Length;
        }
        if (target < 0 || !string.Equals(blocks[target].Text.Split('\n')[0], _blocks[index].Text, StringComparison.Ordinal))
        {
            refusal = QuoteRemoveRefusal;
            return new QuoteBackspace(null);
        }
        _blocks.Clear();
        _blocks.AddRange(blocks);
        EnsureTrailingParagraph();
        return new QuoteBackspace(new CaretTarget(target, 0));
    }

    private static int StartLine(List<(string Text, string Ending)> lines, int length)
    {
        var position = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            if (position >= length) return i;
            position += lines[i].Text.Length + lines[i].Ending.Length;
        }
        return lines.Count;
    }

    /// <summary>The length the first <paramref name="count"/> lines have once unwrapped.</summary>
    private static int StrippedLength(List<(string Text, string Ending)> lines, int count, int depth)
    {
        var length = 0;
        foreach (var (text, ending) in lines.Take(count))
        {
            if (text.Length == 0 && ending.Length == 0) continue;
            var prefix = StripQuote(text, depth - 1).Prefix;
            var body = StripQuote(text, depth).Text;
            length += (body.Length == 0 ? prefix.TrimEnd(' ', '\t') : prefix + body).Length + ending.Length;
        }
        return length;
    }

    private static List<(string Text, string Ending)> SplitSourceLines(string source)
    {
        var lines = new List<(string, string)>();
        var start = 0;
        for (var i = 0; i < source.Length; i++)
        {
            if (source[i] is not ('\n' or '\r')) continue;
            var length = source[i] == '\r' && i + 1 < source.Length && source[i + 1] == '\n' ? 2 : 1;
            lines.Add((source[start..i], source.Substring(i, length)));
            i += length - 1;
            start = i + 1;
        }
        if (start < source.Length || lines.Count == 0) lines.Add((source[start..], string.Empty));
        return lines;
    }

    /// <summary>MacQuotedCards.strippingPrefix: the line after
    /// <paramref name="depth"/> quote markers (tabs expanded as columns), and
    /// those markers as written (or <c>&gt; </c> repeated when the line has fewer).</summary>
    internal static (string Text, string Prefix) StripQuote(string line, int depth)
    {
        int index = 0, column = 0, pending = 0;
        char? Peek() => pending > 0 ? ' ' : index < line.Length ? line[index] : null;
        void Advance()
        {
            if (pending > 0)
            {
                pending--;
                column++;
            }
            else if (index < line.Length)
            {
                if (line[index] == '\t') pending = 4 - (column % 4) - 1;
                index++;
                column++;
            }
        }
        for (var level = 0; level < depth; level++)
        {
            var checkpoint = (index, column, pending);
            var indent = 0;
            while (Peek() is ' ' or '\t')
            {
                Advance();
                indent++;
                if (indent > 3) break;
            }
            if (indent > 3 || Peek() != '>')
            {
                (index, column, pending) = checkpoint;
                break;
            }
            Advance();
            if (Peek() is ' ' or '\t') Advance();
        }
        var body = new string(' ', pending) + line[index..];
        var prefix = pending == 0 && line[..index].Count(c => c == '>') == depth ? line[..index] : string.Concat(Enumerable.Repeat("> ", depth));
        return (body, prefix);
    }

    /// <summary>Whether two list items would continue one CommonMark list (same marker character or delimiter).</summary>
    private static bool SameList(Block first, Block second)
    {
        var a = first.ListMarker;
        var b = second.ListMarker;
        if (a.Length == 0 || b.Length == 0 || first.Indent != 0 || second.Indent != 0) return false;
        var ordered = char.IsAsciiDigit(a[0]);
        return ordered == char.IsAsciiDigit(b[0]) && a[^1] == b[^1];
    }

    /// <summary>Changes the top-level markers of the list that ends
    /// <paramref name="part"/> (<c>-</c>↔<c>*</c>, <c>.</c>↔<c>)</c>).</summary>
    private static string SwapListMarkers(string part, int depth, Block last)
    {
        var lines = SplitSourceLines(part);
        var marker = last.ListMarker;
        var ordered = char.IsAsciiDigit(marker[0]);
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            var (text, ending) = lines[i];
            var (body, prefix) = StripQuote(text, depth);
            if (body.Trim().Length == 0) continue;
            var (kind, linePrefix, _) = MarkdownBlocks.ClassifyLine(body);
            if (kind is not (BlockKind.Bullet or BlockKind.Ordered or BlockKind.Task))
            {
                // A continuation or nested line inside the list: keep looking upward.
                if (body.StartsWith(' ') || body.StartsWith('\t')) continue;
                break;
            }
            if (linePrefix.StartsWith(' ') || linePrefix.StartsWith('\t')) continue;
            var current = linePrefix.TrimEnd().Split(' ', '\t')[0];
            if (char.IsAsciiDigit(current[0]) != ordered) break;
            var swapped = ordered
                ? current[..^1] + (current[^1] == '.' ? ")" : ".")
                : (current == "-" ? "*" : "-");
            lines[i] = (prefix + swapped + body[current.Length..], ending);
        }
        return string.Concat(lines.Select(line => line.Text + line.Ending));
    }

    [GeneratedRegex(@"^ {0,3}-+[ \t]*$")]
    private static partial Regex SetextDash();
}
