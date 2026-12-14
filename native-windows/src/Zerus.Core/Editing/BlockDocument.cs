namespace Zerus.Core.Editing;

/// <summary>Where the caret should go after a structural edit.</summary>
public readonly record struct CaretTarget(int Block, int Offset);

public enum ChangeKind
{
    /// <summary>Text typed within one block; consecutive typing merges into one undo step.</summary>
    Typing,
    /// <summary>Anything else (Enter, Backspace joins, paste, delete, toggles): its own undo step.</summary>
    Structure,
}

/// <summary>A note opened for editing: the untouched frontmatter header and
/// the body as <see cref="Block"/>s. <see cref="Serialize"/> reproduces the
/// original file exactly until something is edited, and afterwards changes
/// only the edited blocks.</summary>
public sealed partial class BlockDocument
{
    private readonly List<Block> _blocks;

    private BlockDocument(string header, List<Block> blocks, string newline)
    {
        Header = header;
        _blocks = blocks;
        Newline = newline;
    }

    /// <summary>BOM and frontmatter exactly as read; the rich editor never
    /// modifies it (only full-source editing, <see cref="SetSource"/>).</summary>
    public string Header { get; private set; }

    public IReadOnlyList<Block> Blocks => _blocks;

    /// <summary>Line ending for new lines: CRLF when the note already uses it.</summary>
    public string Newline { get; }

    /// <summary>Settings › Editor › Writing "Code blocks": when false, typing
    /// <c>```</c> + Enter starts an ordinary paragraph instead of a code block.
    /// Existing code blocks stay editable either way.</summary>
    public bool CodeBlocksEnabled { get; set; } = true;

    public static BlockDocument Parse(string content)
    {
        var body = Frontmatter.NoteBody(content);
        var header = content[..(content.Length - body.Length)];
        var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var blocks = MarkdownBlocks.Parse(body);
        if (blocks.Count == 0 || blocks[^1].Ending.Length > 0)
        {
            // An empty trailing line to type into; it adds nothing to the file until edited.
            blocks.Add(new Block(BlockKind.Paragraph, string.Empty, string.Empty, string.Empty, string.Empty));
        }
        return new BlockDocument(header, blocks, newline);
    }

    public string Serialize() => Header + SerializeBody();

    private string SerializeBody() => string.Concat(_blocks.Select(block => block.Source));

    public bool IsChanged(string original) => !string.Equals(Serialize(), original, StringComparison.Ordinal);

    // ---- Undo ----

    private const int UndoLimit = 500;
    private readonly List<(string Body, CaretTarget Caret)> _undo = [];
    private readonly List<(string Body, CaretTarget Caret)> _redo = [];
    private (int Block, DateTimeOffset At)? _lastTyping;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Call before every change, with the caret as it was before it.
    /// A run of typing in one block is one step, however long it pauses, as in
    /// the Mac's text view; moving the caret (<see cref="BreakTyping"/>), another
    /// block or any other change starts the next.</summary>
    public void RecordChange(ChangeKind kind, CaretTarget caret, DateTimeOffset now)
    {
        if (kind == ChangeKind.Typing && _lastTyping is { } last && last.Block == caret.Block)
        {
            _lastTyping = (caret.Block, now);
            _redo.Clear();
            return;
        }
        _undo.Add((SerializeBody(), caret));
        if (_undo.Count > UndoLimit) _undo.RemoveAt(0);
        _redo.Clear();
        _lastTyping = kind == ChangeKind.Typing ? (caret.Block, now) : null;
    }

    /// <summary>Ends the current run of typing (the caret moved by a click or a
    /// navigation key): the next key typed starts a new undo step.</summary>
    public void BreakTyping() => _lastTyping = null;

    /// <summary>Restores the state before the last change. Blocks are rebuilt
    /// from that exact text, so unedited lines keep their original bytes.</summary>
    public CaretTarget? Undo(CaretTarget current) => Step(_undo, _redo, current);

    public CaretTarget? Redo(CaretTarget current) => Step(_redo, _undo, current);

    /// <summary>Replaces the whole body as one undo step (an approved
    /// on-device AI edit; macOS <c>MacLocalAIEditorRequest</c> <c>.replace</c>).
    /// The frontmatter header is not part of the editor's text and stays as is.</summary>
    public void ReplaceBody(string body, CaretTarget caret)
    {
        RecordChange(ChangeKind.Structure, caret, DateTimeOffset.UtcNow);
        _blocks.Clear();
        _blocks.AddRange(MarkdownBlocks.Parse(body));
        if (_blocks.Count == 0 || _blocks[^1].Ending.Length > 0)
        {
            _blocks.Add(new Block(BlockKind.Paragraph, string.Empty, string.Empty, string.Empty, string.Empty));
        }
        _lastTyping = null;
    }

    /// <summary>The body's Markdown (everything after the header).</summary>
    public string Body => SerializeBody();

    /// <summary>
    /// Source mode (MacWorkspace <c>sourceMode</c>): replaces the body, or with
    /// <paramref name="full"/> the whole file including its frontmatter (an
    /// external note's "Edit full source"), from the Markdown being typed. The
    /// caller records one undo step for the source session (<see cref="RecordChange"/>),
    /// so this records none.
    /// </summary>
    public void SetSource(string text, bool full)
    {
        var body = text;
        if (full)
        {
            body = Frontmatter.NoteBody(text);
            Header = text[..(text.Length - body.Length)];
        }
        _blocks.Clear();
        _blocks.AddRange(MarkdownBlocks.Parse(body));
        if (_blocks.Count == 0 || _blocks[^1].Ending.Length > 0)
        {
            _blocks.Add(new Block(BlockKind.Paragraph, string.Empty, string.Empty, string.Empty, string.Empty));
        }
        _lastTyping = null;
    }

    private CaretTarget? Step(List<(string Body, CaretTarget Caret)> from, List<(string Body, CaretTarget Caret)> to, CaretTarget current)
    {
        if (from.Count == 0) return null;
        var (body, caret) = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add((SerializeBody(), current));
        _blocks.Clear();
        _blocks.AddRange(MarkdownBlocks.Parse(body));
        if (_blocks.Count == 0 || _blocks[^1].Ending.Length > 0)
        {
            _blocks.Add(new Block(BlockKind.Paragraph, string.Empty, string.Empty, string.Empty, string.Empty));
        }
        _lastTyping = null;
        return new CaretTarget(Math.Clamp(caret.Block, 0, _blocks.Count - 1), caret.Offset);
    }

    // ---- Ranges and paste ----

    /// <summary>The exact Markdown of blocks <paramref name="from"/>..<paramref name="to"/>
    /// (inclusive), without the final line ending.</summary>
    public string CopySource(int from, int to)
    {
        var text = string.Concat(_blocks.Skip(from).Take(to - from + 1).Select(block => block.Source));
        return text.EndsWith("\r\n", StringComparison.Ordinal) ? text[..^2] : text.EndsWith('\n') ? text[..^1] : text;
    }

    /// <summary>Whether a text range can end inside this block's text (a line
    /// block). See <see cref="IsRangeEnd"/> for code and tables.</summary>
    public bool IsTextBlock(int index) =>
        _blocks[index] is { IsEditable: true, Kind: not (BlockKind.Code or BlockKind.Table or BlockKind.Rule or BlockKind.Blank) };

    /// <summary>Whether a text range can end at a position in this block: line
    /// blocks, code (whose lines are text in the Mac's single text view) and
    /// tables (a position in a cell, <see cref="TableRange"/>). Rules and blank
    /// lines have no text and are taken whole.</summary>
    public bool IsRangeEnd(int index) => IsTextBlock(index) || _blocks[index].Kind == BlockKind.Code || IsTable(index);

    /// <summary>The end position of a block for a text range: its text's length,
    /// or a table's linear cell length (<see cref="TableRange"/>).</summary>
    public int RangeLength(int index) =>
        _blocks[index].Kind == BlockKind.Table ? TableRange.Length(_blocks[index].Text) ?? _blocks[index].Text.Length : _blocks[index].Text.Length;

    private bool IsTable(int index) => _blocks[index].Kind == BlockKind.Table && TableRange.Length(_blocks[index].Text) is not null;

    /// <summary>
    /// The Markdown of a text range from (<paramref name="from"/>,
    /// <paramref name="fromOffset"/>) to (<paramref name="to"/>,
    /// <paramref name="toOffset"/>), as the Mac copies it (MacClipboard.selection
    /// then MacMarkdown.markdown): the first block's text from the offset (with
    /// its marker when it starts at 0), the blocks between as they are, and the
    /// last block's marker and text up to the offset. Formatting and links cut
    /// by an end keep their markers around the selected part
    /// (<see cref="InlineMarkdown.Slice"/>). A partly selected code block is a
    /// code block of the selected lines with its fence and language; a partly
    /// selected table gives its selected cells' text, one paragraph each.
    /// </summary>
    public string CopyText(int from, int fromOffset, int to, int toOffset)
    {
        var first = _blocks[from];
        var last = _blocks[to];
        fromOffset = Math.Clamp(fromOffset, 0, RangeLength(from));
        toOffset = Math.Clamp(toOffset, 0, RangeLength(to));
        if (from == to)
        {
            toOffset = Math.Max(toOffset, fromOffset);
            if (IsTextBlock(from)) return InlineMarkdown.Slice(first.Text, fromOffset, toOffset);
            if (first.Kind == BlockKind.Code) return first.Text[fromOffset..toOffset];
            if (IsTable(from) && (fromOffset > 0 || toOffset < RangeLength(from)))
            {
                return TableRange.CopyCells(MarkdownTable.Parse(first.Text)!, fromOffset, toOffset, Newline);
            }
            return CopySource(from, to);
        }
        var builder = new System.Text.StringBuilder();
        if (fromOffset > 0 && IsTextBlock(from))
        {
            builder.Append(InlineMarkdown.Slice(first.Text, fromOffset, first.Text.Length));
        }
        else if (fromOffset > 0 && first.Kind == BlockKind.Code)
        {
            builder.Append(Trimmed(first.CodeSource(first.Text[fromOffset..])));
        }
        else if (fromOffset > 0 && IsTable(from))
        {
            builder.Append(TableRange.CopyCells(MarkdownTable.Parse(first.Text)!, fromOffset, RangeLength(from), Newline));
        }
        else
        {
            builder.Append(CopySource(from, from));
        }
        builder.Append(first.Ending.Length > 0 ? first.Ending : Newline);
        if (to > from + 1)
        {
            builder.Append(string.Concat(_blocks.Skip(from + 1).Take(to - from - 1).Select(block => block.Source)));
        }
        if (IsTextBlock(to))
        {
            builder.Append(last.Quote + last.Prefix + InlineMarkdown.Slice(last.Text, 0, toOffset));
        }
        else if (last.Kind == BlockKind.Code && toOffset < last.Text.Length)
        {
            builder.Append(Trimmed(last.CodeSource(last.Text[..toOffset])));
        }
        else if (IsTable(to) && toOffset < RangeLength(to))
        {
            builder.Append(TableRange.CopyCells(MarkdownTable.Parse(last.Text)!, 0, toOffset, Newline));
        }
        else
        {
            builder.Append(CopySource(to, to));
        }
        return builder.ToString();
    }

    private static string Trimmed(string text) =>
        text.EndsWith("\r\n", StringComparison.Ordinal) ? text[..^2] : text.EndsWith('\n') ? text[..^1] : text;

    /// <summary>
    /// Deletes a text range (see <see cref="CopyText"/>) the way the Mac's text
    /// view does: two line blocks are joined (formatting cut by the range stays
    /// closed on each side); a code block at an end keeps its unselected lines
    /// as code; a table at an end keeps its grid with the selected cell text
    /// cleared (MacRichTable.replacing), and when the range starts in a table
    /// the rest of a following text block joins the first cut cell; blocks
    /// wholly inside are removed. Returns the caret.
    /// </summary>
    public CaretTarget DeleteText(int from, int fromOffset, int to, int toOffset)
    {
        var caret = DeleteTextCore(from, fromOffset, to, toOffset);
        RenumberNear(caret.Block, caret.Block);
        return caret;
    }

    private CaretTarget DeleteTextCore(int from, int fromOffset, int to, int toOffset)
    {
        var first = _blocks[from];
        var last = _blocks[to];
        fromOffset = IsRangeEnd(from) ? Math.Clamp(fromOffset, 0, RangeLength(from)) : 0;
        toOffset = IsRangeEnd(to) ? Math.Clamp(toOffset, 0, RangeLength(to)) : RangeLength(to);
        if (from == to)
        {
            toOffset = Math.Max(toOffset, fromOffset);
            if (IsTextBlock(from))
            {
                var left = InlineMarkdown.Slice(first.Text, 0, fromOffset);
                first.SetText(left + InlineMarkdown.Slice(first.Text, toOffset, first.Text.Length));
                return new CaretTarget(from, left.Length);
            }
            if (first.Kind == BlockKind.Code)
            {
                first.SetText(first.Text.Remove(fromOffset, toOffset - fromOffset));
                return new CaretTarget(from, fromOffset);
            }
            if (IsTable(from) && (fromOffset > 0 || toOffset < RangeLength(from)))
            {
                first.SetText(TableRange.ClearCells(MarkdownTable.Parse(first.Text)!, fromOffset, toOffset));
                return new CaretTarget(from, 0);
            }
            return DeleteRange(from, to);
        }
        bool firstText = IsTextBlock(from), lastText = IsTextBlock(to);
        if (firstText && lastText)
        {
            var left = InlineMarkdown.Slice(first.Text, 0, fromOffset);
            first.SetText(left + InlineMarkdown.Slice(last.Text, toOffset, last.Text.Length));
            RemoveJoined(from, to);
            return new CaretTarget(from, left.Length);
        }
        var firstTable = IsTable(from) && fromOffset > 0;
        var keepFirst = firstText || firstTable || (first.Kind == BlockKind.Code && fromOffset > 0);
        // From a table into text, the text after the range joins the cut cell.
        var joinIntoCell = firstTable && lastText;
        var keepLast = !joinIntoCell && (lastText || (last.Kind == BlockKind.Code && toOffset < last.Text.Length) || (IsTable(to) && toOffset < RangeLength(to)));
        if (firstTable)
        {
            var rest = joinIntoCell ? InlineMarkdown.Slice(last.Text, toOffset, last.Text.Length) : string.Empty;
            first.SetText(TableRange.ClearCells(MarkdownTable.Parse(first.Text)!, fromOffset, RangeLength(from), rest));
        }
        else if (firstText)
        {
            first.SetText(InlineMarkdown.Slice(first.Text, 0, fromOffset));
        }
        else if (keepFirst)
        {
            // A code line break at the edge of the range goes with it.
            first.SetText(first.Text[..fromOffset].TrimEnd('\n'));
        }
        if (keepLast)
        {
            if (lastText) last.SetText(InlineMarkdown.Slice(last.Text, toOffset, last.Text.Length));
            else if (last.Kind == BlockKind.Code) last.SetText(last.Text[toOffset..].TrimStart('\n'));
            else last.SetText(TableRange.ClearCells(MarkdownTable.Parse(last.Text)!, 0, toOffset));
            var start = keepFirst ? from + 1 : from;
            _blocks.RemoveRange(start, to - start);
            EnsureTrailingParagraph();
        }
        else if (keepFirst)
        {
            RemoveJoined(from, to);
        }
        else
        {
            return DeleteRange(from, to);
        }
        return keepFirst && !firstTable ? new CaretTarget(from, first.Text.Length) : new CaretTarget(from, 0);
    }

    /// <summary>Removes blocks <paramref name="from"/>..<paramref name="to"/> (inclusive).</summary>
    public CaretTarget DeleteRange(int from, int to)
    {
        _blocks.RemoveRange(from, to - from + 1);
        if (_blocks.Count == 0)
        {
            _blocks.Add(new Block(BlockKind.Paragraph, string.Empty, string.Empty, string.Empty, null));
        }
        EnsureTrailingParagraph();
        RenumberNear(Math.Min(from, _blocks.Count - 1), Math.Min(from, _blocks.Count - 1));
        var index = Math.Min(from, _blocks.Count - 1);
        while (index < _blocks.Count - 1 && !_blocks[index].IsEditable) index++;
        return new CaretTarget(index, 0);
    }

    /// <summary>Pastes (possibly multi-line) Markdown into a line block,
    /// replacing the selected range: the result is parsed into blocks, so
    /// pasted lists, headings and paragraphs keep their structure.</summary>
    public CaretTarget Paste(int index, int start, int length, string text)
    {
        var block = _blocks[index];
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (block.Kind is BlockKind.Code or BlockKind.Table)
        {
            block.SetText(block.Text.Remove(start, length).Insert(start, text));
            return new CaretTarget(index, start + text.Length);
        }
        start = Math.Clamp(start, 0, block.Text.Length);
        length = Math.Clamp(length, 0, block.Text.Length - start);
        var right = block.Text[(start + length)..];
        var source = (block.Quote + block.Prefix + block.Text[..start] + text + right).Replace("\n", Newline, StringComparison.Ordinal) + block.Ending;
        var pasted = MarkdownBlocks.Parse(source);
        _blocks.RemoveAt(index);
        _blocks.InsertRange(index, pasted);
        var last = index + pasted.Count - 1;
        EnsureTrailingParagraph();
        RenumberNear(index, last);
        return new CaretTarget(last, Math.Max(_blocks[last].Text.Length - right.Length, 0));
    }

    /// <summary>Replaces a block's text. A paragraph whose text now starts with
    /// a Markdown block marker (<c># </c>, <c>- </c>, <c>1. </c>, <c>&gt; </c>,
    /// <c>[ ] </c> …) becomes that block. Returns true when the kind changed,
    /// in which case the caret offset shifts by <paramref name="caretShift"/>.
    /// With the <paramref name="caret"/> of a keystroke, a marker typed at the
    /// start of a heading restyles it (MacMarkdown applyTypedShortcut).</summary>
    public bool SetText(int index, string text, out int caretShift, int? caret = null)
    {
        var block = _blocks[index];
        caretShift = 0;
        if (block.Kind is BlockKind.Code or BlockKind.Table)
        {
            block.SetText(text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));
            return false;
        }
        // Paragraphs and setext headings keep their line breaks (Shift+Enter, a
        // paragraph wrapped over source lines); other line blocks are one line.
        var keepsLines = block.Kind is BlockKind.Paragraph or BlockKind.Blank || block.Underline is not null;
        text = keepsLines
            ? text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n')
            : text.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\r', ' ').Replace('\n', ' ');
        if (text.Contains('\n') && !block.Text.Contains('\n')) block.InnerNewline = Newline;
        if (block.Kind is BlockKind.Paragraph or BlockKind.Blank)
        {
            var (kind, prefix, rest) = MarkdownBlocks.ClassifyLine(block.Prefix + text);
            rest = kind is BlockKind.Paragraph or BlockKind.Blank ? rest : OneLine(rest);
            // Convert only once the space after the marker is typed: "#" alone is
            // a valid empty heading, but converting then would turn "##" into an
            // H1 whose text starts with "#".
            if (kind is not (BlockKind.Paragraph or BlockKind.Blank or BlockKind.Rule)
                && prefix.Length > block.Prefix.Length
                && prefix[^1] is ' ' or '\t')
            {
                caretShift = -(prefix.Length - block.Prefix.Length);
                block.Reshape(kind, prefix, rest);
                Renumber(index);
                return true;
            }
            block.Reshape(text.Length == 0 && block.Prefix.Trim().Length == 0 ? BlockKind.Paragraph : BlockKind.Paragraph, block.Prefix, text);
            return false;
        }
        // A list or heading marker typed in a quote: a list item or heading inside it.
        if (block.Kind == BlockKind.Quote
            && MarkdownBlocks.ClassifyLine(text) is { Kind: BlockKind.Bullet or BlockKind.Ordered or BlockKind.Task or BlockKind.Heading } inner
            && inner.Prefix[^1] is ' ' or '\t')
        {
            caretShift = -inner.Prefix.Length;
            block.Reshape(inner.Kind, inner.Prefix, inner.Text, quote: block.Prefix);
            Renumber(index);
            return true;
        }
        // A list or heading marker typed at the start of an ATX heading replaces
        // its heading marker (MacMarkdown applyTypedShortcut: current.heading).
        if (caret is { } at && block.Kind == BlockKind.Heading && block.Underline is null
            && MarkdownBlocks.ClassifyLine(text) is { Kind: BlockKind.Heading or BlockKind.Bullet or BlockKind.Ordered or BlockKind.Task } typed
            && typed.Prefix.Length == at && typed.Prefix[^1] is ' ' or '\t'
            && (typed.Text.Length == 0 || text.Length == block.Text.Length + 1))
        {
            caretShift = -typed.Prefix.Length;
            block.Reshape(typed.Kind, typed.Prefix, typed.Text, quote: block.Quote);
            Renumber(index);
            return true;
        }
        // "[ ] " at the start of a bullet or numbered item makes it a task.
        if (block.Kind is BlockKind.Bullet or BlockKind.Ordered && block.ItemHeadingMarker.Length == 0 && TaskShortcut(text) is { } length)
        {
            caretShift = -length;
            block.Reshape(BlockKind.Task, block.Prefix + text[..length], text[length..]);
            return true;
        }
        block.SetText(text);
        return false;
    }

    /// <summary>Text joined onto one line: each line break (with the
    /// indentation around it) becomes a space.</summary>
    public static string OneLine(string text) =>
        text.Contains('\n') ? System.Text.RegularExpressions.Regex.Replace(text, @"[ \t]*\n[ \t]*", " ") : text;

    /// <summary>Shift+Enter in a paragraph, list item or quote: a hard line
    /// break (two spaces and a newline, indented for list items or prefixed for
    /// quotes, matching MacListEditing/MacMarkdown insertLineBreak). Returns the
    /// caret, or null for other blocks.</summary>
    public CaretTarget? LineBreak(int index, int start, int length)
    {
        var block = _blocks[index];
        if (block.Kind is not (BlockKind.Paragraph or BlockKind.Quote or BlockKind.Bullet or BlockKind.Ordered or BlockKind.Task))
        {
            return null;
        }
        start = Math.Clamp(start, 0, block.Text.Length);
        length = Math.Clamp(length, 0, block.Text.Length - start);
        var left = block.Text[..start].TrimEnd(' ');
        if (!block.Text.Contains('\n')) block.InnerNewline = Newline;
        var continuation = block.IsListItem
            ? new string(' ', block.ContentColumn)
            : block.Kind == BlockKind.Quote
                ? block.Prefix
                : string.Empty;
        block.SetText(left + "  \n" + continuation + block.Text[(start + length)..]);
        return new CaretTarget(index, left.Length + 3 + continuation.Length);
    }

    /// <summary>
    /// MacMarkdown applyTypedShortcut's horizontal rule: <c>---</c>, <c>***</c>
    /// or <c>___</c> then a space, typed at the end of an otherwise empty
    /// paragraph or quoted line. <see cref="RuleShortcut"/> applies it.
    /// </summary>
    public bool IsRuleShortcut(int index, string text, int caret)
    {
        var block = _blocks[index];
        return (block is { Kind: BlockKind.Paragraph, Prefix.Length: 0 } || block is { Kind: BlockKind.Quote, Quote.Length: 0 })
            && caret == text.Length && text is "--- " or "*** " or "___ ";
    }

    /// <summary>Turns the line into a rule (in its quote) followed by an empty
    /// line to type into, as the Mac writes it: <c>---</c>, a newline, and the
    /// line's own ending. Returns the caret on the empty line.</summary>
    public CaretTarget RuleShortcut(int index, string text)
    {
        var block = _blocks[index];
        var quote = block.Kind == BlockKind.Quote ? block.Prefix : string.Empty;
        var ending = block.Ending;
        _blocks[index] = new Block(BlockKind.Rule, text.TrimEnd(' '), string.Empty, Newline, null) { Quote = quote };
        // Inside a quote the empty line stays quoted, unless it is the end of the note.
        _blocks.Insert(index + 1, quote.Length > 0 && ending.Length > 0
            ? new Block(BlockKind.Quote, quote, string.Empty, ending, null)
            : new Block(BlockKind.Paragraph, string.Empty, string.Empty, ending, null));
        EnsureTrailingParagraph();
        return new CaretTarget(index + 1, 0);
    }

    /// <summary>
    /// Ctrl+Enter, "Continue after code or table" (MacMarkdown exitCode and
    /// continueAfterCard): an unterminated code fence is closed first; then the
    /// caret goes to the line after the block, and an empty paragraph is
    /// inserted when the next block is code, a table, a list item or a rule
    /// (no prose to land in). A blank line after the block takes the caret
    /// unchanged when only such blocks follow it. Null for other blocks.
    /// </summary>
    public CaretTarget? ContinueAfter(int index)
    {
        if (index < 0 || index >= _blocks.Count || _blocks[index].Kind is not (BlockKind.Code or BlockKind.Table)) return null;
        CloseFence(index);
        var block = _blocks[index];
        EnsureTrailingParagraph();
        var next = index + 1;
        static bool Card(Block candidate) => candidate.Kind is BlockKind.Code or BlockKind.Table or BlockKind.Rule || candidate.IsListItem;
        if (next >= _blocks.Count || Card(_blocks[next]))
        {
            _blocks.Insert(next, block.Quote.Length > 0
                ? new Block(BlockKind.Quote, block.Quote, string.Empty, Newline, null)
                : new Block(BlockKind.Paragraph, string.Empty, string.Empty, Newline, null));
            return new CaretTarget(next, 0);
        }
        if (_blocks[next].Kind == BlockKind.Blank)
        {
            var after = next;
            while (after < _blocks.Count && _blocks[after].Kind == BlockKind.Blank) after++;
            if (after < _blocks.Count && !Card(_blocks[after])) return new CaretTarget(after, 0);
            // The blank line becomes an empty paragraph with the same bytes.
            var blank = _blocks[next];
            _blocks[next] = new Block(BlockKind.Paragraph, blank.Prefix, string.Empty, blank.Ending, blank.Original);
        }
        return new CaretTarget(next, 0);
    }

    /// <summary>Whether <see cref="ContinueAfter"/> changes the note's text (an
    /// undo step) rather than only moving the caret.</summary>
    public bool ContinueAfterEdits(int index)
    {
        if (index < 0 || index >= _blocks.Count || _blocks[index].Kind is not (BlockKind.Code or BlockKind.Table)) return false;
        var block = _blocks[index];
        if (block is { Kind: BlockKind.Code, CodeIndent: null, ClosingFence: null } || block.Ending.Length == 0 || index + 1 >= _blocks.Count) return true;
        var next = _blocks[index + 1];
        return next.Kind is BlockKind.Code or BlockKind.Table or BlockKind.Rule || next.IsListItem;
    }

    /// <summary>Closes an unterminated fenced code block with a fence like its
    /// opening one (MacCodeBlock replacing(closing: true)).</summary>
    private void CloseFence(int index)
    {
        var block = _blocks[index];
        if (block.Kind != BlockKind.Code || block.CodeIndent is not null || block.ClosingFence is not null) return;
        var line = block.Prefix.TrimEnd('\r', '\n');
        var indent = Block.LeadingWhitespace(line);
        var marks = line[indent.Length..];
        if (marks.Length == 0) return;
        var fence = marks[..marks.TakeWhile(c => c == marks[0]).Count()];
        var openingEnding = block.Prefix[line.Length..];
        if (openingEnding.Length == 0) openingEnding = block.Ending.Length > 0 ? block.Ending : Newline;
        var closed = Block.Code(line, openingEnding, block.Text, indent + fence, block.Ending, block.InnerNewline, null, block.ContentIndent);
        closed.Quote = block.Quote;
        _blocks[index] = closed;
    }

    private static int? TaskShortcut(string text) =>
        text.StartsWith("[ ] ", StringComparison.Ordinal) || text.StartsWith("[x] ", StringComparison.OrdinalIgnoreCase) ? 4
        : text.StartsWith("[] ", StringComparison.Ordinal) ? null
        : null;

    /// <summary>Enter at <paramref name="caret"/>.</summary>
    public CaretTarget Split(int index, int caret)
    {
        var block = _blocks[index];
        caret = Math.Clamp(caret, 0, block.Text.Length);
        // Formatting the split cuts is closed on each side (the Mac splits formatted text).
        var (left, right) = block.Kind is BlockKind.Code or BlockKind.Table
            ? (block.Text[..caret], block.Text[caret..])
            : InlineEditing.Split(block.Text, caret);

        if (CodeBlocksEnabled && block.Kind == BlockKind.Paragraph && caret == block.Text.Length && FenceShortcut(block) is { } fence)
        {
            var code = Block.Code(Block.LeadingWhitespace(block.Prefix) + fence, Newline, string.Empty, Block.LeadingWhitespace(block.Prefix) + fence[..3], block.Ending.Length > 0 ? block.Ending : Newline, Newline, null);
            _blocks[index] = code;
            EnsureTrailingParagraph();
            return new CaretTarget(index, 0);
        }

        if (CodeBlocksEnabled && block.Kind == BlockKind.Quote && caret == block.Text.Length && FenceShortcut(block) is { } quotedFence)
        {
            var code = Block.Code(quotedFence, Newline, string.Empty, quotedFence[..3], block.Ending.Length > 0 ? block.Ending : Newline, Newline, null);
            code.Quote = block.Prefix;
            _blocks[index] = code;
            EnsureTrailingParagraph();
            return new CaretTarget(index, 0);
        }

        if (block.IsListItem)
        {
            if (block.Text.Length == 0)
            {
                if (block.Indent > 0)
                {
                    Outdent(index);
                    return new CaretTarget(index, 0);
                }
                // An empty item inside a quote leaves the list but stays quoted.
                if (block.Quote.Length > 0) block.Reshape(BlockKind.Quote, block.Quote, string.Empty, quote: string.Empty);
                else block.Reshape(BlockKind.Paragraph, string.Empty, string.Empty);
                return new CaretTarget(index, 0);
            }
            block.SetText(left);
            Insert(index + 1, block, NextListPrefix(block), right, block.Kind);
            _blocks[index + 1].Quote = block.Quote;
            // Enter mid-list numbers the items after it on (MacMarkdown.normalizingOrderedLists).
            Renumber(index + 1);
            return new CaretTarget(index + 1, 0);
        }

        if (block.Kind == BlockKind.Quote)
        {
            if (block.Text.Length == 0)
            {
                block.Reshape(BlockKind.Paragraph, string.Empty, string.Empty);
                return new CaretTarget(index, 0);
            }
            block.SetText(left);
            Insert(index + 1, block, block.Prefix, right, BlockKind.Quote);
            return new CaretTarget(index + 1, 0);
        }

        // A heading inside a quote continues the quote (MacBlockPrefix.next: its quotes).
        if (block.Kind == BlockKind.Heading && block.Quote.Length > 0 && block.Underline is null)
        {
            if (caret == 0 && block.Text.Length > 0)
            {
                Insert(index, null, block.Quote, string.Empty, BlockKind.Quote, Newline);
                return new CaretTarget(index + 1, 0);
            }
            block.SetText(left);
            Insert(index + 1, block, block.Quote, right, BlockKind.Quote);
            return new CaretTarget(index + 1, 0);
        }

        if (block.Kind is BlockKind.Code or BlockKind.Table)
        {
            return new CaretTarget(index, caret);
        }

        // Paragraphs and headings: a new paragraph, separated by a blank line
        // so other Markdown readers keep them apart. Enter at the start of a
        // non-empty line opens space above it instead; the caret stays at the
        // start of the text, as a newline typed there does on the Mac.
        if (caret == 0 && block.Text.Length > 0)
        {
            Insert(index, null, Block.LeadingWhitespace(block.Prefix), string.Empty, BlockKind.Paragraph, Newline);
            if (block.Kind == BlockKind.Paragraph)
            {
                Insert(index + 1, null, string.Empty, string.Empty, BlockKind.Blank, Newline);
                return new CaretTarget(index + 2, 0);
            }
            return new CaretTarget(index + 1, 0);
        }
        if (right.StartsWith('\n') || left.EndsWith('\n'))
        {
            // Enter at a line break: the break (and its hard-break spaces) goes.
            if (right.StartsWith('\n')) right = right[1..].TrimStart(' ', '\t');
            else left = left[..^1];
            left = left.TrimEnd(' ', '\\');
        }
        block.SetText(left);
        var ending = block.Ending;
        block.Ending = Newline;
        block.MarkDirty();
        _blocks.Insert(index + 1, new Block(BlockKind.Blank, string.Empty, string.Empty, Newline, null));
        var paragraph = new Block(BlockKind.Paragraph, block.Kind == BlockKind.Paragraph ? Block.LeadingWhitespace(block.Prefix) : string.Empty, right, ending, null);
        _blocks.Insert(index + 2, paragraph);
        return new CaretTarget(index + 2, 0);
    }

    private static string? FenceShortcut(Block block)
    {
        var text = block.Text.TrimEnd();
        return text.Length >= 3 && text.StartsWith("```", StringComparison.Ordinal) && !text[3..].Contains('`', StringComparison.Ordinal)
            ? text
            : null;
    }

    /// <summary>Backspace at the start of a block. Structured blocks first
    /// become plain paragraphs; a paragraph joins the previous text block.
    /// Returns null when nothing changes.</summary>
    public CaretTarget? MergeBackward(int index) => MergeBackward(index, out _);

    /// <inheritdoc cref="MergeBackward(int)"/>
    /// <param name="index">The block whose start the caret is at.</param>
    /// <param name="refusal">The Mac's message when the edit is refused
    /// (nothing changes); null otherwise.</param>
    public CaretTarget? MergeBackward(int index, out string? refusal)
    {
        var block = _blocks[index];
        refusal = null;
        // Quoted text (MacQuoteEditing): merges into the text before it, or
        // unwraps the quote that starts the note.
        if (block.Kind == BlockKind.Quote && block.Text.Trim().Length > 0 && BackspaceQuote(index, out refusal) is { } quoted)
        {
            return quoted.Caret;
        }
        // A nested item lifts one level with its children (MacListEditing.lift).
        if (block.IsListItem && block.Indent > 0 && Outdent(index))
        {
            return new CaretTarget(index, 0);
        }
        if (block.IsListItem && block.Quote.Length > 0)
        {
            block.Reshape(BlockKind.Quote, block.Quote, block.Text, quote: string.Empty);
            RenumberAfter(index);
            return new CaretTarget(index, 0);
        }
        // A quoted heading becomes quoted text; an item's heading stays a heading.
        if (block.Kind == BlockKind.Heading && block.Quote.Length > 0)
        {
            block.Reshape(BlockKind.Quote, block.Quote, block.Text, quote: string.Empty);
            return new CaretTarget(index, 0);
        }
        if (block.IsListItem && block.ItemHeadingMarker is { Length: > 0 } heading)
        {
            block.Reshape(BlockKind.Heading, heading, block.Text);
            RenumberAfter(index);
            return new CaretTarget(index, 0);
        }
        if (block.Kind is BlockKind.Heading or BlockKind.Bullet or BlockKind.Ordered or BlockKind.Task or BlockKind.Quote)
        {
            var wasItem = block.IsListItem;
            block.Reshape(BlockKind.Paragraph, string.Empty, block.Text);
            if (wasItem) RenumberAfter(index);
            return new CaretTarget(index, 0);
        }
        if (block.Kind is not BlockKind.Paragraph)
        {
            return null;
        }
        var previous = index - 1;
        while (previous >= 0 && _blocks[previous].Kind == BlockKind.Blank)
        {
            previous--;
        }
        if (previous < 0)
        {
            if (index > 0 && block.Text.Length == 0)
            {
                // Only blank lines above: drop them.
                _blocks.RemoveRange(0, index);
                return new CaretTarget(0, 0);
            }
            return null;
        }
        var target = _blocks[previous];
        if (target.Kind == BlockKind.Rule)
        {
            _blocks.RemoveRange(previous, index - previous);
            return new CaretTarget(previous, 0);
        }
        if (!target.IsEditable || target.Kind is BlockKind.Code or BlockKind.Table)
        {
            if (block.Text.Length == 0)
            {
                RemoveJoined(previous, index);
                return new CaretTarget(previous, target.Text.Length);
            }
            return new CaretTarget(previous, target.Text.Length);
        }
        if (block.Text.Contains('\n') && !target.Text.Contains('\n')) target.InnerNewline = block.InnerNewline;
        // Formatting that ends where the same formatting starts becomes one run.
        var joining = target.Kind is BlockKind.Paragraph || target.Underline is not null ? block.Text : OneLine(block.Text);
        var (merged, caret) = target.Kind is BlockKind.Code or BlockKind.Table
            ? (target.Text + joining, target.Text.Length)
            : InlineEditing.Concat(target.Text, joining);
        target.SetText(merged);
        RemoveJoined(previous, index);
        return new CaretTarget(previous, caret);
    }

    /// <summary>Removes blocks after <paramref name="keep"/> up to and including
    /// <paramref name="last"/>, carrying the last block's ending over so a file
    /// without a final newline keeps that shape.</summary>
    private void RemoveJoined(int keep, int last)
    {
        var target = _blocks[keep];
        if (last == _blocks.Count - 1 && target.Ending != _blocks[last].Ending)
        {
            target.Ending = _blocks[last].Ending;
            target.MarkDirty();
        }
        _blocks.RemoveRange(keep + 1, last - keep);
        EnsureTrailingParagraph();
    }

    /// <summary>
    /// Tab on a list item (MacListEditing.indent): it becomes the last child
    /// of the previous item of its list, at that item's content column (its
    /// indentation, marker and all the spacing after it), carrying everything
    /// it owns along. A numbered item is written as <c>1.</c>, whatever list it
    /// joins; the other items keep their saved numbers (they are renumbered
    /// on screen only, <see cref="NormalizeNumbers"/>).
    /// </summary>
    public bool Indent(int index) => Indent(index, 1);

    private bool Indent(int index, int number)
    {
        var block = _blocks[index];
        if (!block.IsListItem || PreviousSibling(index) is not { } previous) return false;
        var parent = _blocks[previous];
        var width = parent.Indent + parent.ListPadding;
        var end = DescendantsEnd(index);
        var (oldIndent, oldPadding) = (block.Indent, block.ListPadding);
        block.Reshape(block.Kind, new string(' ', width) + block.Prefix.TrimStart(' ', '\t'), block.Text);
        if (IsNumbered(block)) WriteNumber(block, number);
        ShiftBlocks(index + 1, end, width - oldIndent + block.ListPadding - oldPadding);
        NormalizeNumbers();
        return true;
    }

    /// <summary>
    /// Shift+Tab on a list item (MacListEditing.indent backward): it leaves its
    /// parent item, at the parent's indentation, with everything it owns, and
    /// moves after the parent's remaining items and text, so its later
    /// siblings stay with the parent. A numbered item is written as the
    /// parent's number plus one; the list it left is written numbered on from
    /// its first item where the shown number differs.
    /// </summary>
    public bool Outdent(int index) => Outdent(index, adopt: false);

    /// <param name="index">The item.</param>
    /// <param name="adopt">Backspace or Enter on an empty nested item
    /// (MacListEditing.lift, Lexical's lift in place): the item stays where
    /// it is and its later siblings become its children.</param>
    /// <param name="number">The number to write (a range's later roots).</param>
    private bool Outdent(int index, bool adopt, int? number = null)
    {
        var block = _blocks[index];
        if (!block.IsListItem || ParentItem(index) is not { } parentIndex) return false;
        var parent = _blocks[parentIndex];
        var siblings = Siblings(index);
        var position = siblings.IndexOf(index);
        var firstNumber = IsNumbered(_blocks[siblings[0]]) ? _blocks[siblings[0]].ShownNumber : (int?)null;
        var later = siblings.Skip(position + 1).Select(at => _blocks[at]).ToList();
        var remaining = siblings.Take(position).Select(at => _blocks[at]).Concat(adopt ? [] : later).ToList();
        var end = DescendantsEnd(index);
        var parentEnd = DescendantsEnd(parentIndex);
        var (oldIndent, oldPadding) = (block.Indent, block.ListPadding);
        var width = parent.Indent;
        block.Reshape(block.Kind, new string(' ', width) + block.Prefix.TrimStart(' ', '\t'), block.Text);
        if (IsNumbered(block)) WriteNumber(block, number ?? (IsNumbered(parent) ? Math.Min(MaxOrdinal, parent.ShownNumber + 1) : 1));
        ShiftBlocks(index + 1, end, width - oldIndent + block.ListPadding - oldPadding);
        if (adopt)
        {
            // The later siblings move to the lifted item's content column and
            // are written numbered on from the old list's first number.
            var ordinal = firstNumber;
            foreach (var sibling in later)
            {
                var at = _blocks.IndexOf(sibling);
                ShiftBlocks(at, DescendantsEnd(at), width - oldIndent + block.ListPadding);
                if (ordinal is { } value)
                {
                    SetNumber(_blocks.IndexOf(sibling), value);
                    ordinal = Math.Min(MaxOrdinal, value + 1);
                }
            }
        }
        if (firstNumber is { } first)
        {
            // A first ordered child that leaves must not leave a list starting above 1.
            var ordinal = first;
            foreach (var sibling in remaining)
            {
                if (IsNumbered(sibling) && sibling.ShownNumber != ordinal) SetNumber(_blocks.IndexOf(sibling), ordinal);
                ordinal = Math.Min(MaxOrdinal, ordinal + 1);
            }
        }
        if (!adopt && parentEnd > end)
        {
            // The blank lines before it go with it, unless it was the first
            // item and its list stays (the list keeps its leading gap).
            var start = index;
            if (!(position == 0 && later.Count > 0))
            {
                while (start > parentIndex + 1 && _blocks[start - 1].Kind == BlockKind.Blank) start--;
            }
            var moved = _blocks.GetRange(start, end - start);
            _blocks.RemoveRange(start, moved.Count);
            var destination = parentEnd - moved.Count;
            if (_blocks[destination - 1].Ending.Length == 0)
            {
                _blocks[destination - 1].Ending = Newline;
                _blocks[destination - 1].MarkDirty();
            }
            _blocks.InsertRange(destination, moved);
            EnsureTrailingParagraph();
        }
        NormalizeNumbers();
        return true;
    }

    /// <summary>
    /// Inline formatting over a text range spanning blocks (MacMarkdown.action
    /// on a multi-paragraph selection): the selected text of every text block
    /// is wrapped in <paramref name="open"/>…<paramref name="close"/>, or, when
    /// every part already is, unwrapped. Code, tables, rules and blank lines
    /// are left alone. Returns the range's new end offsets (the markers move
    /// them), or null when nothing changed.
    /// </summary>
    public (int FromOffset, int ToOffset)? FormatRange(int from, int fromOffset, int to, int toOffset, string open, string close)
    {
        var parts = new List<(int Index, int Start, int End)>();
        for (var index = from; index <= to && index < _blocks.Count; index++)
        {
            if (!IsTextBlock(index)) continue;
            var length = _blocks[index].Text.Length;
            var start = index == from ? Math.Clamp(fromOffset, 0, length) : 0;
            var end = index == to ? Math.Clamp(toOffset, start, length) : length;
            // Leading and trailing spaces stay outside the markers.
            while (start < end && _blocks[index].Text[start] is ' ' or '\t') start++;
            while (end > start && _blocks[index].Text[end - 1] is ' ' or '\t') end--;
            if (end > start) parts.Add((index, start, end));
        }
        if (parts.Count == 0) return null;
        // The markers already around a part, just outside or just inside its
        // ends (a range made by an earlier wrap includes them at block edges).
        (int OpenAt, int InnerEnd)? Markers((int Index, int Start, int End) part)
        {
            var text = _blocks[part.Index].Text;
            int openAt, innerStart;
            if (part.Start >= open.Length && string.CompareOrdinal(text, part.Start - open.Length, open, 0, open.Length) == 0) (openAt, innerStart) = (part.Start - open.Length, part.Start);
            else if (text.AsSpan(part.Start, part.End - part.Start).StartsWith(open)) (openAt, innerStart) = (part.Start, part.Start + open.Length);
            else return null;
            if (part.End + close.Length <= text.Length && string.CompareOrdinal(text, part.End, close, 0, close.Length) == 0) return (openAt, part.End);
            if (part.End - close.Length >= innerStart && text.AsSpan(innerStart, part.End - innerStart).EndsWith(close)) return (openAt, part.End - close.Length);
            return null;
        }
        var unwrap = parts.All(part => Markers(part) is not null);
        int newFrom = fromOffset, newTo = toOffset;
        foreach (var part in parts)
        {
            var (index, start, end) = part;
            var block = _blocks[index];
            var text = block.Text;
            Func<int, int> map;
            if (unwrap)
            {
                var (openAt, innerEnd) = Markers(part)!.Value;
                block.SetText(text[..openAt] + text[(openAt + open.Length)..innerEnd] + text[(innerEnd + close.Length)..]);
                map = x => x
                    - (x >= openAt + open.Length ? open.Length : Math.Max(0, x - openAt))
                    - (x >= innerEnd + close.Length ? close.Length : Math.Max(0, x - innerEnd));
            }
            else
            {
                block.SetText(text[..start] + open + text[start..end] + close + text[end..]);
                map = x => x + (x >= start ? open.Length : 0) + (x > end ? close.Length : 0);
            }
            if (index == from) newFrom = map(fromOffset);
            if (index == to) newTo = map(toOffset);
        }
        return (newFrom, newTo);
    }

    /// <summary>Indent or outdent every list item of blocks
    /// <paramref name="from"/>..<paramref name="to"/> (a selection, MacListEditing.indent).
    /// Items whose parent is in the range move with it as its children.</summary>
    public bool IndentRange(int from, int to, bool outdent)
    {
        // The selected items whose parent isn't selected too (MacListEditing.indent's roots).
        var roots = new List<Block>();
        var moved = new HashSet<Block>();
        for (var index = from; index <= to && index < _blocks.Count; index++)
        {
            var block = _blocks[index];
            if (!block.IsListItem || moved.Contains(block)) continue;
            roots.Add(block);
            for (var child = index + 1; child < DescendantsEnd(index); child++) moved.Add(_blocks[child]);
        }
        var changed = false;
        if (!outdent)
        {
            // Numbered roots are written 1., 2., … in their new list.
            var number = 1;
            foreach (var root in roots)
            {
                if (!Indent(_blocks.IndexOf(root), number)) continue;
                changed = true;
                if (IsNumbered(root)) number++;
            }
            return changed;
        }
        // Numbered roots follow their parent's number; the last moves first
        // so that each lands after the one before it.
        var numbers = new Dictionary<Block, int>();
        int? next = null;
        foreach (var root in roots)
        {
            if (!IsNumbered(root) || ParentItem(_blocks.IndexOf(root)) is not { } parent) continue;
            next ??= IsNumbered(_blocks[parent]) ? _blocks[parent].ShownNumber + 1 : 1;
            numbers[root] = Math.Min(MaxOrdinal, next.Value);
            next++;
        }
        for (var at = roots.Count - 1; at >= 0; at--)
        {
            var root = roots[at];
            changed |= Outdent(_blocks.IndexOf(root), adopt: false, numbers.TryGetValue(root, out var value) ? value : null);
        }
        return changed;
    }

    /// <summary>The index after a list item's children: the blank lines and
    /// everything indented past the item after it (deeper items, continuation
    /// paragraphs, code, tables, quotes, rules and headings it owns).</summary>
    private int DescendantsEnd(int index)
    {
        var item = _blocks[index];
        var end = index + 1;
        for (var cursor = index + 1; cursor < _blocks.Count; cursor++)
        {
            var block = _blocks[cursor];
            if (block.Kind == BlockKind.Blank) continue;
            if (block.Quote != item.Quote || block.Indent <= item.Indent || block is { Kind: BlockKind.Code, CodeIndent: not null }) break;
            end = cursor + 1;
        }
        return end;
    }

    /// <summary>Moves blocks <paramref name="from"/>..<paramref name="end"/>
    /// (exclusive) <paramref name="delta"/> columns, continuation lines included.
    /// A moved numbered item is written with its shown number (the Mac
    /// re-spells every moved row from what it shows).</summary>
    private void ShiftBlocks(int from, int end, int delta)
    {
        if (delta == 0) return;
        for (var cursor = from; cursor < end; cursor++)
        {
            var block = _blocks[cursor];
            if (block.Kind == BlockKind.Blank) continue;
            if (block.Kind == BlockKind.Code)
            {
                block.ShiftCode(delta);
                continue;
            }
            if (block.Kind == BlockKind.Table)
            {
                block.ShiftTable(delta);
                continue;
            }
            if (IsNumbered(block) && block.DisplayMarker is not null) WriteNumber(block, block.ShownNumber);
            var text = block.Text.Contains('\n')
                ? string.Join('\n', block.Text.Split('\n').Select((line, at) => at == 0 || line.Length == 0 ? line : Block.Shifted(line, delta)))
                : block.Text;
            block.Reshape(block.Kind, Block.Shifted(block.Prefix, delta), text);
        }
    }

    private static bool IsNumbered(Block block) =>
        block.Kind == BlockKind.Ordered || (block.Kind == BlockKind.Task && char.IsAsciiDigit(block.ListMarker.FirstOrDefault()));

    private enum Member { Skip, Sibling, Stop }

    /// <summary>How a block relates to a numbered list at
    /// <paramref name="indent"/>: a sibling item (the same delimiter, as
    /// CommonMark starts a new list at <c>)</c> after <c>.</c>), something
    /// inside an item (children, blank lines, continuation text, code, tables,
    /// quotes, rules), or the list's end.</summary>
    private static Member RunMember(Block block, int indent, string quote, char delimiter)
    {
        if (block.Kind == BlockKind.Blank) return Member.Skip;
        if (block.Quote != quote) return Member.Stop;
        if (block.Indent > indent) return Member.Skip;
        return block.IsListItem && block.Indent == indent && IsNumbered(block) && block.ListMarker[^1] == delimiter ? Member.Sibling : Member.Stop;
    }

    private static Member RunMember(Block block, Block item) => RunMember(block, item.Indent, item.Quote, item.ListMarker[^1]);

    /// <summary>The first item of the numbered list holding item <paramref name="index"/>.</summary>
    private int RunStart(int index)
    {
        var item = _blocks[index];
        var first = index;
        for (var cursor = index - 1; cursor >= 0; cursor--)
        {
            var member = RunMember(_blocks[cursor], item);
            if (member == Member.Stop) break;
            if (member == Member.Sibling) first = cursor;
        }
        return first;
    }

    /// <summary>The next item at the same level after <paramref name="index"/>'s children.</summary>
    private int? NextSibling(int index)
    {
        var item = _blocks[index];
        for (var cursor = index + 1; cursor < _blocks.Count; cursor++)
        {
            var block = _blocks[cursor];
            if (block.IsListItem && block.Quote == item.Quote && block.Indent <= item.Indent) return block.Indent == item.Indent ? cursor : null;
            if (block.Kind != BlockKind.Blank && (block.Quote != item.Quote || block.Indent <= item.Indent)) return null;
        }
        return null;
    }

    /// <summary>The largest ordinal a marker takes (MacBlockPrefix: nine digits).</summary>
    private const int MaxOrdinal = 999_999_999;

    /// <summary>
    /// MacMarkdown.normalizingOrderedLists: every numbered list is shown
    /// numbered on from its first item's shown number, so an item inserted,
    /// removed, nested or lifted leaves no gap or duplicate on screen. This is
    /// presentation only (<see cref="Block.DisplayMarker"/>): the file keeps
    /// each item's own marker (sourceOrderedLists), so <c>1. 1. 1.</c> and
    /// the items after an inserted one are saved as they were written.
    /// </summary>
    internal void NormalizeNumbers()
    {
        var next = new Dictionary<int, int>();
        for (var index = 0; index < _blocks.Count; index++)
        {
            var block = _blocks[index];
            if (!IsNumbered(block))
            {
                block.DisplayMarker = null;
                continue;
            }
            var start = RunStart(index);
            var number = start == index ? block.ShownNumber : next[start];
            next[start] = Math.Min(MaxOrdinal, number + 1);
            var shown = number.ToString(System.Globalization.CultureInfo.InvariantCulture) + block.ListMarker[^1];
            block.DisplayMarker = shown == block.ListMarker ? null : shown;
        }
    }

    // The ordered-list commands only change what is shown; see NormalizeNumbers.
    internal void Renumber(int index) => NormalizeNumbers();

    private void RenumberAfter(int index) => NormalizeNumbers();

    private void RenumberNear(int from, int to) => NormalizeNumbers();

    /// <summary>Writes <paramref name="number"/> into a numbered item's marker
    /// (a command that re-spells the item, MacMarkdown.settingBlock); its
    /// children move with its text when the marker's width changes.</summary>
    private void SetNumber(int index, int number)
    {
        var block = _blocks[index];
        if (!IsNumbered(block)) return;
        var marker = block.ListMarker;
        var next = Math.Min(MaxOrdinal, number).ToString(System.Globalization.CultureInfo.InvariantCulture) + marker[^1];
        block.DisplayMarker = null;
        if (next == marker) return;
        var at = Block.LeadingWhitespace(block.Prefix).Length;
        var end = DescendantsEnd(index);
        block.Reshape(block.Kind, block.Prefix[..at] + next + block.Prefix[(at + marker.Length)..], block.Text);
        ShiftBlocks(index + 1, end, next.Length - marker.Length);
    }

    /// <summary>Writes <paramref name="number"/> into a numbered item's marker
    /// only: the caller moves what the item owns (it accounts for the marker's
    /// new width through <see cref="Block.ListPadding"/>).</summary>
    private static void WriteNumber(Block block, int number)
    {
        if (!IsNumbered(block)) return;
        var marker = block.ListMarker;
        var next = Math.Clamp(number, 0, MaxOrdinal).ToString(System.Globalization.CultureInfo.InvariantCulture) + marker[^1];
        block.DisplayMarker = null;
        if (next == marker) return;
        var at = Block.LeadingWhitespace(block.Prefix).Length;
        block.Reshape(block.Kind, block.Prefix[..at] + next + block.Prefix[(at + marker.Length)..], block.Text);
    }

    /// <summary>Writes the shown number into the marker of an item a command
    /// re-spells (MacMarkdown.settingBlock drops the saved marker).</summary>
    private void AdoptShownNumber(int index)
    {
        if (_blocks[index].DisplayMarker is not null) SetNumber(index, _blocks[index].ShownNumber);
    }

    /// <summary>The previous item of the same list as item <paramref name="index"/>
    /// (MacListEditing.indent's previous item in the container), or null.</summary>
    private int? PreviousSibling(int index)
    {
        var item = _blocks[index];
        for (var cursor = index - 1; cursor >= 0; cursor--)
        {
            var candidate = _blocks[cursor];
            if (candidate.Kind == BlockKind.Blank) continue;
            if (candidate.Quote != item.Quote) return null;
            if (candidate.Indent > item.Indent) continue;
            return candidate.IsListItem && candidate.Indent == item.Indent ? cursor : null;
        }
        return null;
    }

    /// <summary>The item a nested item belongs to (the nearest item above
    /// that is less indented), or null.</summary>
    private int? ParentItem(int index)
    {
        var item = _blocks[index];
        for (var cursor = index - 1; cursor >= 0; cursor--)
        {
            var candidate = _blocks[cursor];
            if (candidate.Kind == BlockKind.Blank) continue;
            if (candidate.Quote != item.Quote) return null;
            if (candidate.Indent >= item.Indent) continue;
            return candidate.IsListItem ? cursor : null;
        }
        return null;
    }

    /// <summary>The items of the list holding item <paramref name="index"/>
    /// (its container), first to last.</summary>
    private List<int> Siblings(int index)
    {
        var first = index;
        while (PreviousSibling(first) is { } previous) first = previous;
        var result = new List<int> { first };
        while (NextSibling(result[^1]) is { } following) result.Add(following);
        return result;
    }

    public void ToggleTask(int index)
    {
        var block = _blocks[index];
        if (block.Kind != BlockKind.Task) return;
        var box = MarkdownBlocks.TaskBox().Match(block.Prefix);
        var replacement = block.IsChecked ? "[ ]" : "[x]";
        block.Reshape(BlockKind.Task, block.Prefix[..box.Index] + replacement + block.Prefix[(box.Index + box.Length)..], block.Text);
    }

    /// <summary>Changes a text block's type, keeping its text (toolbar/menu actions).</summary>
    public void Convert(int index, BlockKind kind, int headingLevel = 1)
    {
        var block = _blocks[index];
        if (!block.IsEditable || block.Kind is BlockKind.Code or BlockKind.Table) return;
        var wasNumbered = IsNumbered(block);
        ConvertBlock(index, kind, headingLevel);
        if (IsNumbered(block)) Renumber(index);
        else if (wasNumbered) RenumberAfter(index);
    }

    /// <summary>
    /// Changes the type of every text block in <paramref name="from"/>..<paramref name="to"/>
    /// (a selection spanning blocks; MacMarkdown.action, MacListEditing.formatting).
    /// Like the Mac, when every text block already has that type it is
    /// turned off instead. Returns false when nothing changed.
    /// </summary>
    public bool ConvertRange(int from, int to, BlockKind kind, int headingLevel = 1)
    {
        var targets = Enumerable.Range(from, Math.Max(0, Math.Min(to, _blocks.Count - 1) - from + 1))
            .Where(index => _blocks[index].IsEditable && _blocks[index].Kind is not (BlockKind.Code or BlockKind.Table)
                // Not the empty line kept at the end to type into.
                && !(index == _blocks.Count - 1 && _blocks[index].Text.Length == 0 && _blocks[index].Ending.Length == 0))
            .ToList();
        if (targets.Count == 0) return false;
        var before = SerializeBody();
        bool Has(Block block) => kind == BlockKind.Heading
            ? block.HeadingLevel == headingLevel
            : kind == BlockKind.Quote ? block.Kind == BlockKind.Quote || block.Quote.Length > 0 : block.Kind == kind;
        var off = kind != BlockKind.Paragraph && targets.All(index => Has(_blocks[index]));
        foreach (var index in targets)
        {
            var block = _blocks[index];
            if (off)
            {
                // As one block's toggle does: the type itself off, or a quoted item's quote.
                ConvertBlock(index, block.Kind == kind || kind == BlockKind.Heading ? BlockKind.Paragraph : kind, headingLevel);
            }
            else if (!Has(block))
            {
                ConvertBlock(index, kind, headingLevel);
            }
        }
        // A new numbered list counts on from its first item.
        RenumberNear(targets[0], targets[^1]);
        return SerializeBody() != before;
    }

    private void ConvertBlock(int index, BlockKind kind, int headingLevel)
    {
        var block = _blocks[index];
        if (!block.IsEditable || block.Kind is BlockKind.Code or BlockKind.Table) return;
        if (kind != BlockKind.Paragraph && block.Text.Contains('\n') && !(kind == BlockKind.Heading && block.Underline is not null && block.HeadingLevel == headingLevel))
        {
            // Line blocks other than paragraphs are one line.
            block.Reshape(block.Kind, block.Prefix, OneLine(block.Text));
        }
        var indent = block.IsListItem && kind is BlockKind.Bullet or BlockKind.Ordered or BlockKind.Task ? Block.LeadingWhitespace(block.Prefix) : string.Empty;
        var quote = block.Kind == BlockKind.Quote ? block.Prefix : block.Quote;
        if (quote.Length > 0 && kind is BlockKind.Bullet or BlockKind.Ordered or BlockKind.Task)
        {
            // A list inside the quote (MacQuoteEditing).
            block.Reshape(kind, indent + (kind switch { BlockKind.Bullet => "- ", BlockKind.Ordered => "1. ", _ => "- [ ] " }), block.Text, quote: quote);
            return;
        }
        if (block.Quote.Length > 0 && kind == BlockKind.Paragraph)
        {
            // Turning a quoted item's list off leaves quoted text.
            block.Reshape(BlockKind.Quote, block.Quote, block.Text, quote: string.Empty);
            return;
        }
        if (block.Quote.Length > 0 && kind == BlockKind.Quote)
        {
            // Turning the quote off leaves the list item.
            block.Reshape(block.Kind, block.Prefix, block.Text, quote: string.Empty);
            return;
        }
        var prefix = kind switch
        {
            BlockKind.Heading => new string('#', Math.Clamp(headingLevel, 1, 6)) + " ",
            BlockKind.Bullet => indent + "- ",
            BlockKind.Ordered => indent + "1. ",
            BlockKind.Task => indent + "- [ ] ",
            BlockKind.Quote => "> ",
            _ => string.Empty,
        };
        block.Reshape(kind, prefix, block.Text, quote: string.Empty);
    }

    /// <summary>Inserts Markdown blocks (a table, code block or rule from the
    /// toolbar) after block <paramref name="index"/>, separated by blank lines.
    /// An empty paragraph is replaced instead. Returns the first new block.</summary>
    public CaretTarget InsertBlocks(int index, string markdown)
    {
        index = Math.Clamp(index, 0, _blocks.Count - 1);
        markdown = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimEnd('\n').Replace("\n", Newline, StringComparison.Ordinal);
        var current = _blocks[index];
        var replace = current.Kind == BlockKind.Paragraph && current.Text.Length == 0 && current.Prefix.Length == 0;
        var at = replace ? index : index + 1;
        // A blank line before, unless the block above is already blank (or there is none).
        var previous = replace ? index - 1 : index;
        var before = previous >= 0 && _blocks[previous].Kind != BlockKind.Blank;
        var next = at + (replace ? 1 : 0);
        var after = next < _blocks.Count && _blocks[next].Kind != BlockKind.Blank && !(next == _blocks.Count - 1 && _blocks[next].Text.Length == 0 && _blocks[next].Ending.Length == 0);
        if (!replace && current.Ending.Length == 0)
        {
            current.Ending = Newline;
            current.MarkDirty();
        }
        var ending = replace ? current.Ending : Newline;
        var source = (before ? Newline : string.Empty) + markdown + (after ? Newline + Newline : ending.Length > 0 ? ending : Newline);
        var inserted = MarkdownBlocks.Parse(source);
        if (replace) _blocks.RemoveAt(index);
        _blocks.InsertRange(at, inserted);
        EnsureTrailingParagraph();
        var first = at + (before ? 1 : 0);
        return new CaretTarget(Math.Min(first, _blocks.Count - 1), 0);
    }

    /// <summary>
    /// The code sheet's Save code (MacCodeEditor, FencedCode.replacing):
    /// replaces a code block's code and info string together. Nothing is
    /// rewritten when neither changed. Otherwise the opening fence line is
    /// kept byte for byte while its fence and info string stay the same
    /// (<c>``` python title="a.py"</c> keeps its spacing); the fence grows past
    /// the longest run of its character starting a code line, and becomes
    /// tildes for an info string containing a backtick. An edited block is
    /// always closed. False (and nothing changes) for other blocks.
    /// </summary>
    public bool ReplaceCode(int index, string code, string language)
    {
        var block = _blocks[index];
        if (block.Kind != BlockKind.Code) return false;
        language = language.Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal).Trim(' ', '\t');
        code = code.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (block.CodeIndent is not null)
        {
            // MacCodeBlock.replacing: indented code stays indented without an info string.
            if (language.Length == 0)
            {
                block.SetText(code);
                return true;
            }
            var mark = language.Contains('`', StringComparison.Ordinal) ? '~' : '`';
            var fence = new string(mark, Math.Max(3, LongestFenceRun(code, mark) + 1));
            var fenced = Block.Code(fence + language, block.InnerNewline, code, fence, block.Ending, block.InnerNewline, null);
            fenced.Quote = block.Quote;
            _blocks[index] = fenced;
            return true;
        }
        if (code == block.Text && language == block.CodeLanguage && block.ClosingFence is not null) return true;
        var line = block.Prefix.TrimEnd('\r', '\n');
        var openingEnding = block.Prefix[line.Length..];
        var indent = line[..(line.Length - line.TrimStart(' ').Length)];
        var marks = line[indent.Length..];
        var oldMark = marks[0];
        var oldLength = marks.TakeWhile(c => c == oldMark).Count();
        var newMark = language.Contains('`', StringComparison.Ordinal) ? '~' : oldMark;
        var length = Math.Max(oldLength, Math.Max(LongestFenceRun(code, newMark) + 1, 3));
        var delimiter = new string(newMark, length);
        var opening = newMark == oldMark && length == oldLength && language == block.CodeLanguage ? line : indent + delimiter + language;
        var replacement = Block.Code(opening, openingEnding.Length > 0 ? openingEnding : block.InnerNewline, code, indent + delimiter, block.Ending, block.InnerNewline, null, block.ContentIndent);
        replacement.Quote = block.Quote;
        _blocks[index] = replacement;
        return true;
    }

    /// <summary>The longest run of <paramref name="mark"/> starting a code line (after spaces and tabs).</summary>
    private static int LongestFenceRun(string code, char mark) =>
        code.Split('\n').Max(line => line.Trim(' ', '\t').TakeWhile(c => c == mark).Count());

    /// <summary>Sets a code block's info string, keeping its code
    /// (FencedCode.replacing(body:info:)); indented code becomes fenced.</summary>
    public bool SetCodeLanguage(int index, string language)
    {
        var block = _blocks[index];
        if (block.Kind != BlockKind.Code || language.IndexOfAny(['\r', '\n']) >= 0) return false;
        if (block.CodeIndent is not null && language.Trim().Length == 0)
        {
            // An empty info string still turns indented code into a fence here.
            var fence = new string('`', Math.Max(3, LongestFenceRun(block.Text, '`') + 1));
            var code = Block.Code(fence, block.InnerNewline, block.Text, fence, block.Ending, block.InnerNewline, null);
            code.Quote = block.Quote;
            _blocks[index] = code;
            return true;
        }
        return ReplaceCode(index, block.Text, language);
    }

    /// <summary>"Turn code block into text" (MacMarkdown codeToText): each code
    /// line becomes a plain text line. Lines that would read as Markdown
    /// structure are escaped so the words stay text. Returns null for other blocks.</summary>
    public CaretTarget? CodeToText(int index)
    {
        var block = _blocks[index];
        if (block.Kind != BlockKind.Code) return null;
        var lines = block.Text.Length == 0 ? [string.Empty] : block.Text.Split('\n');
        var text = string.Join(Newline, lines.Select(PlainTextLine).Select(line => block.Quote.Length == 0 ? line : line.Length == 0 ? block.Quote.TrimEnd() : block.Quote + line));
        var source = text + (block.Ending.Length > 0 ? block.Ending : string.Empty);
        var blocks = MarkdownBlocks.Parse(source);
        if (blocks.Count == 0) blocks.Add(new Block(BlockKind.Paragraph, string.Empty, string.Empty, block.Ending, null));
        foreach (var each in blocks) each.MarkDirty();
        _blocks.RemoveAt(index);
        _blocks.InsertRange(index, blocks);
        EnsureTrailingParagraph();
        var last = index + blocks.Count - 1;
        return new CaretTarget(last, _blocks[last].Text.Length);
    }

    /// <summary>A code line as a paragraph line that keeps its words: block
    /// markers are backslash-escaped and code indentation removed.</summary>
    internal static string PlainTextLine(string line)
    {
        if (line.Trim(' ', '\t').Length == 0) return string.Empty;
        if (MarkdownBlocks.CodeIndentOf(line) is not null) line = line.TrimStart(' ', '\t');
        var lead = Block.LeadingWhitespace(line);
        var rest = line[lead.Length..];
        var (kind, _, _) = MarkdownBlocks.ClassifyLine(line);
        if (kind is BlockKind.Ordered || (kind is BlockKind.Task && char.IsAsciiDigit(rest[0])))
        {
            var digits = rest.TakeWhile(char.IsAsciiDigit).Count();
            return lead + rest[..digits] + "\\" + rest[digits..];
        }
        if (kind is not BlockKind.Paragraph || rest.StartsWith("```", StringComparison.Ordinal) || rest.StartsWith("~~~", StringComparison.Ordinal))
        {
            return lead + "\\" + rest;
        }
        return line;
    }

    private void Insert(int at, Block? template, string prefix, string text, BlockKind kind, string? ending = null)
    {
        string blockEnding;
        if (template is not null)
        {
            // The new block takes the template's ending (it may be the last
            // line); the template now ends with a newline.
            blockEnding = template.Ending;
            if (template.Ending != Newline)
            {
                template.Ending = Newline;
                template.MarkDirty();
            }
        }
        else
        {
            blockEnding = ending ?? Newline;
        }
        _blocks.Insert(at, new Block(kind, prefix, text, blockEnding, null));
    }

    private static string NextListPrefix(Block block)
    {
        // The next item is ordinary text, not a heading (MacBlockPrefix.next).
        var prefix = block.ListPrefix;
        if (block.Kind == BlockKind.Task)
        {
            prefix = MarkdownBlocks.TaskBox().Replace(prefix, "[ ]", 1);
        }
        // MacBlockPrefix.next: any number (0 too) continues as number + 1;
        // at the nine-digit limit the marker is repeated unchanged.
        var number = block.Number;
        if (IsNumbered(block) && number < MaxOrdinal)
        {
            var marker = block.ListMarker;
            var next = (number + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + marker[^1];
            var at = prefix.IndexOf(marker, StringComparison.Ordinal);
            // Keep the text column: shrink the spacing when the number grows a digit.
            var after = prefix[(at + marker.Length)..];
            var grow = next.Length - marker.Length;
            if (grow > 0 && after.StartsWith("  ", StringComparison.Ordinal)) after = after[grow..];
            prefix = prefix[..at] + next + after;
        }
        return prefix;
    }

    private void EnsureTrailingParagraph()
    {
        if (_blocks.Count == 0 || _blocks[^1].Ending.Length > 0 || !_blocks[^1].IsEditable || _blocks[^1].Kind is BlockKind.Code or BlockKind.Table)
        {
            if (_blocks.Count > 0 && _blocks[^1].Ending.Length == 0)
            {
                _blocks[^1].Ending = Newline;
                _blocks[^1].MarkDirty();
            }
            _blocks.Add(new Block(BlockKind.Paragraph, string.Empty, string.Empty, string.Empty, string.Empty));
        }
    }
}
