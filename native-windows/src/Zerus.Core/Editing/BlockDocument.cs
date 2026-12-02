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
public sealed class BlockDocument
{
    private readonly List<Block> _blocks;

    private BlockDocument(string header, List<Block> blocks, string newline)
    {
        Header = header;
        _blocks = blocks;
        Newline = newline;
    }

    /// <summary>BOM and frontmatter exactly as read; never modified by the editor.</summary>
    public string Header { get; }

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
    private static readonly TimeSpan TypingMergeWindow = TimeSpan.FromSeconds(1.5);
    private readonly List<(string Body, CaretTarget Caret)> _undo = [];
    private readonly List<(string Body, CaretTarget Caret)> _redo = [];
    private (int Block, DateTimeOffset At)? _lastTyping;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Call before every change, with the caret as it was before it.
    /// Typing in the same block within a short pause joins the previous step.</summary>
    public void RecordChange(ChangeKind kind, CaretTarget caret, DateTimeOffset now)
    {
        if (kind == ChangeKind.Typing && _lastTyping is { } last && last.Block == caret.Block && now - last.At < TypingMergeWindow)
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

    /// <summary>Restores the state before the last change. Blocks are rebuilt
    /// from that exact text, so unedited lines keep their original bytes.</summary>
    public CaretTarget? Undo(CaretTarget current) => Step(_undo, _redo, current);

    public CaretTarget? Redo(CaretTarget current) => Step(_redo, _undo, current);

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
    /// block). See <see cref="IsRangeEnd"/> for code.</summary>
    public bool IsTextBlock(int index) =>
        _blocks[index] is { IsEditable: true, Kind: not (BlockKind.Code or BlockKind.Table or BlockKind.Rule or BlockKind.Blank) };

    /// <summary>Whether a text range can end at an offset in this block: line
    /// blocks and code (whose lines are text in the Mac's single text view).
    /// Tables, rules and blank lines are taken whole.</summary>
    public bool IsRangeEnd(int index) => IsTextBlock(index) || _blocks[index].Kind == BlockKind.Code;

    /// <summary>
    /// The Markdown of a text range from (<paramref name="from"/>,
    /// <paramref name="fromOffset"/>) to (<paramref name="to"/>,
    /// <paramref name="toOffset"/>), offsets in each block's text: the first
    /// block's text from the offset (with its marker when it starts at 0), the
    /// blocks between as they are, and the last block's marker and text up to
    /// the offset. A partly selected code block is copied as a code block of
    /// the selected lines, keeping its fence and language (MacMarkdown
    /// serializedMarkdown over a partial MacRichCode). Other blocks are whole.
    /// </summary>
    public string CopyText(int from, int fromOffset, int to, int toOffset)
    {
        var first = _blocks[from];
        if (from == to)
        {
            return IsRangeEnd(from) ? first.Text[Math.Clamp(fromOffset, 0, first.Text.Length)..Math.Clamp(toOffset, Math.Clamp(fromOffset, 0, first.Text.Length), first.Text.Length)] : CopySource(from, to);
        }
        var builder = new System.Text.StringBuilder();
        fromOffset = Math.Clamp(fromOffset, 0, first.Text.Length);
        if (IsTextBlock(from) && fromOffset > 0)
        {
            builder.Append(first.Text[fromOffset..]);
        }
        else if (first.Kind == BlockKind.Code && fromOffset > 0)
        {
            builder.Append(Trimmed(first.CodeSource(first.Text[fromOffset..])));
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
        var last = _blocks[to];
        toOffset = Math.Clamp(toOffset, 0, last.Text.Length);
        builder.Append(IsTextBlock(to) ? last.Quote + last.Prefix + last.Text[..toOffset]
            : last.Kind == BlockKind.Code && toOffset < last.Text.Length ? Trimmed(last.CodeSource(last.Text[..toOffset]))
            : CopySource(to, to));
        return builder.ToString();
    }

    private static string Trimmed(string text) =>
        text.EndsWith("\r\n", StringComparison.Ordinal) ? text[..^2] : text.EndsWith('\n') ? text[..^1] : text;

    /// <summary>Deletes a text range (see <see cref="CopyText"/>): two line
    /// blocks are joined (the first keeps its text before the range and gains
    /// the last's text after it); a code block at an end keeps its unselected
    /// lines as code; blocks wholly inside are removed. Returns the caret.</summary>
    public CaretTarget DeleteText(int from, int fromOffset, int to, int toOffset)
    {
        var first = _blocks[from];
        var last = _blocks[to];
        bool firstText = IsTextBlock(from), lastText = IsTextBlock(to);
        fromOffset = IsRangeEnd(from) ? Math.Clamp(fromOffset, 0, first.Text.Length) : 0;
        toOffset = IsRangeEnd(to) ? Math.Clamp(toOffset, 0, last.Text.Length) : last.Text.Length;
        if (from == to)
        {
            if (!IsRangeEnd(from)) return DeleteRange(from, to);
            first.SetText(first.Text.Remove(fromOffset, Math.Max(0, toOffset - fromOffset)));
            return new CaretTarget(from, fromOffset);
        }
        if (firstText && lastText)
        {
            first.SetText(first.Text[..fromOffset] + last.Text[toOffset..]);
            RemoveJoined(from, to);
            return new CaretTarget(from, fromOffset);
        }
        var keepFirst = firstText || (first.Kind == BlockKind.Code && fromOffset > 0);
        var keepLast = lastText || (last.Kind == BlockKind.Code && toOffset < last.Text.Length);
        // A code line break at the edge of the range goes with it.
        if (keepFirst) first.SetText(firstText ? first.Text[..fromOffset] : first.Text[..fromOffset].TrimEnd('\n'));
        if (keepLast) last.SetText(lastText ? last.Text[toOffset..] : last.Text[toOffset..].TrimStart('\n'));
        if (keepLast)
        {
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
        return keepFirst ? new CaretTarget(from, fromOffset) : new CaretTarget(from, 0);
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
        return new CaretTarget(last, Math.Max(_blocks[last].Text.Length - right.Length, 0));
    }

    /// <summary>Replaces a block's text. A paragraph whose text now starts with
    /// a Markdown block marker (<c># </c>, <c>- </c>, <c>1. </c>, <c>&gt; </c>,
    /// <c>[ ] </c> …) becomes that block. Returns true when the kind changed,
    /// in which case the caret offset shifts by <paramref name="caretShift"/>.</summary>
    public bool SetText(int index, string text, out int caretShift)
    {
        var block = _blocks[index];
        caretShift = 0;
        if (block.Kind is BlockKind.Code or BlockKind.Table)
        {
            block.SetText(text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));
            return false;
        }
        text = text.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\r', ' ').Replace('\n', ' ');
        if (block.Kind is BlockKind.Paragraph or BlockKind.Blank)
        {
            var (kind, prefix, rest) = MarkdownBlocks.ClassifyLine(block.Prefix + text);
            // Convert only once the space after the marker is typed: "#" alone is
            // a valid empty heading, but converting then would turn "##" into an
            // H1 whose text starts with "#".
            if (kind is not (BlockKind.Paragraph or BlockKind.Blank or BlockKind.Rule)
                && prefix.Length > block.Prefix.Length
                && prefix[^1] is ' ' or '\t')
            {
                caretShift = -(prefix.Length - block.Prefix.Length);
                block.Reshape(kind, prefix, rest);
                return true;
            }
            block.Reshape(text.Length == 0 && block.Prefix.Trim().Length == 0 ? BlockKind.Paragraph : BlockKind.Paragraph, block.Prefix, text);
            return false;
        }
        if (block.Kind == BlockKind.Quote
            && MarkdownBlocks.ClassifyLine(text) is { Kind: BlockKind.Bullet or BlockKind.Ordered or BlockKind.Task } inner
            && inner.Prefix[^1] is ' ' or '\t')
        {
            caretShift = -inner.Prefix.Length;
            block.Reshape(inner.Kind, inner.Prefix, inner.Text, quote: block.Prefix);
            return true;
        }
        if (block.Kind == BlockKind.Bullet && TaskShortcut(text) is { } length)
        {
            caretShift = -length;
            block.Reshape(BlockKind.Task, block.Prefix + text[..length], text[length..]);
            return true;
        }
        block.SetText(text);
        return false;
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
        var left = block.Text[..caret];
        var right = block.Text[caret..];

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

        if (block.Kind is BlockKind.Code or BlockKind.Table)
        {
            return new CaretTarget(index, caret);
        }

        // Paragraphs and headings: a new paragraph, separated by a blank line
        // so other Markdown readers keep them apart. Enter at the start of a
        // non-empty line opens space above it instead.
        if (caret == 0 && block.Text.Length > 0)
        {
            Insert(index, null, Block.LeadingWhitespace(block.Prefix), string.Empty, BlockKind.Paragraph, Newline);
            if (block.Kind == BlockKind.Paragraph)
            {
                Insert(index + 1, null, string.Empty, string.Empty, BlockKind.Blank, Newline);
                return new CaretTarget(index, 0);
            }
            return new CaretTarget(index, 0);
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
    public CaretTarget? MergeBackward(int index)
    {
        var block = _blocks[index];
        if (block.IsListItem && block.Quote.Length > 0)
        {
            block.Reshape(BlockKind.Quote, block.Quote, block.Text, quote: string.Empty);
            return new CaretTarget(index, 0);
        }
        if (block.Kind is BlockKind.Heading or BlockKind.Bullet or BlockKind.Ordered or BlockKind.Task or BlockKind.Quote)
        {
            block.Reshape(BlockKind.Paragraph, string.Empty, block.Text);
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
        var caret = target.Text.Length;
        target.SetText(target.Text + block.Text);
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

    /// <summary>Tab on a list item: nest it under the item above.</summary>
    public bool Indent(int index)
    {
        var block = _blocks[index];
        if (!block.IsListItem) return false;
        var parent = PreviousListItem(index, block.Indent, sameOrDeeper: true);
        if (parent is null) return false;
        var contentColumn = parent.Prefix.Length - parent.Prefix.TrimStart(' ', '\t').Length + parent.ListMarker.Length + 1;
        var whitespace = new string(' ', Math.Max(contentColumn, block.Indent + 2));
        if (Block.IndentWidth(whitespace) <= block.Indent) return false;
        block.Reshape(block.Kind, whitespace + block.Prefix.TrimStart(' ', '\t'), block.Text);
        return true;
    }

    /// <summary>Shift+Tab on a list item.</summary>
    public bool Outdent(int index)
    {
        var block = _blocks[index];
        if (!block.IsListItem || block.Indent == 0) return false;
        var parent = PreviousListItem(index, block.Indent, sameOrDeeper: false);
        var whitespace = parent is null ? string.Empty : Block.LeadingWhitespace(parent.Prefix);
        block.Reshape(block.Kind, whitespace + block.Prefix.TrimStart(' ', '\t'), block.Text);
        return true;
    }

    private Block? PreviousListItem(int index, int indent, bool sameOrDeeper)
    {
        for (var cursor = index - 1; cursor >= 0; cursor--)
        {
            var candidate = _blocks[cursor];
            if (!candidate.IsListItem || candidate.Quote != _blocks[index].Quote) return null;
            if (sameOrDeeper ? candidate.Indent == indent : candidate.Indent < indent) return candidate;
            if (sameOrDeeper && candidate.Indent < indent) return null;
        }
        return null;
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

    /// <summary>Sets a code block's language (the code sheet's Language
    /// field, MacCodeRequest.replacing(body:info:)): the opening fence keeps
    /// its indentation and fence characters; indented code becomes fenced.
    /// Returns false when the language can't be written on a fence line.</summary>
    public bool SetCodeLanguage(int index, string language)
    {
        var block = _blocks[index];
        language = language.Trim();
        if (block.Kind != BlockKind.Code || language.IndexOfAny(['\r', '\n']) >= 0) return false;
        if (block.CodeIndent is not null)
        {
            var fence = "```";
            while (block.Text.Contains(fence, StringComparison.Ordinal)) fence += "`";
            if (language.Contains('`', StringComparison.Ordinal)) return false;
            var code = Block.Code(fence + language, block.InnerNewline, block.Text, fence, block.Ending, block.InnerNewline, null);
            code.Quote = block.Quote;
            _blocks[index] = code;
            return true;
        }
        var line = block.Prefix.TrimEnd('\r', '\n');
        var ending = block.Prefix[line.Length..];
        var indent = line[..(line.Length - line.TrimStart(' ').Length)];
        var marks = line[indent.Length..];
        var fenceMarks = marks[..marks.TakeWhile(c => c == marks[0]).Count()];
        if (fenceMarks[0] == '`' && language.Contains('`', StringComparison.Ordinal)) return false;
        var prefix = indent + fenceMarks + language + ending;
        if (prefix == block.Prefix) return true;
        block.Reshape(BlockKind.Code, prefix, block.Text);
        return true;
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
        var prefix = block.Prefix;
        if (block.Kind == BlockKind.Task)
        {
            prefix = MarkdownBlocks.TaskBox().Replace(prefix, "[ ]", 1);
        }
        var number = block.Number;
        if (number > 0)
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
