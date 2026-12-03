using System.Text.RegularExpressions;

namespace Zerus.Core;

internal static partial class MoveMarkdown
{
    private sealed partial class Scanner
    {
        /// <summary>
        /// The first level-1 heading that is a direct child of the document,
        /// found with cmark-gfm's block structure as swift-cmark 0.9.0 builds
        /// it (blocks.c: container matching, new block starts, lazy
        /// continuation and closing). A heading inside a block quote or list
        /// item is not the title; the Mac then inserts a new title before the
        /// body. Throws where the answer would depend on GFM tables or a
        /// reference definition above a setext underline, which this port
        /// does not reproduce. swift-markdown 0.9.0 enables the table,
        /// strikethrough and tasklist extensions only (no footnotes).
        /// </summary>
        private (int FirstLine, int LastLine)? BlockTitle()
        {
            var stack = new List<Block> { new(BlockKind.Document) };
            for (var lineIndex = 0; lineIndex < _lines.Count; lineIndex++)
            {
                var state = new LineState(_text[_lines[lineIndex].Start.._lines[lineIndex].ContentEnd] + "\n");
                if (lineIndex == 0 && state.Line.StartsWith('\uFEFF'))
                {
                    // cmark skips a UTF-8 byte order mark.
                    state.Advance(1, false);
                }
                var tip = stack[^1];

                // 1. Match the open blocks.
                var matched = 0;
                var allMatched = true;
                var lineDone = false;
                for (var depth = 1; depth < stack.Count; depth++)
                {
                    var block = stack[depth];
                    state.FindFirstNonspace();
                    var ok = block.Kind switch
                    {
                        BlockKind.Quote => state.QuotePrefix(),
                        BlockKind.Item => state.ItemPrefix(block),
                        BlockKind.Code => state.CodePrefix(block, out lineDone),
                        BlockKind.Heading => false,
                        BlockKind.Html => block.HtmlType <= 5 || !state.Blank,
                        BlockKind.Paragraph => !state.Blank,
                        _ => true,
                    };
                    if (lineDone)
                    {
                        // A closing fence ends the code block and the line.
                        stack.RemoveRange(depth, stack.Count - depth);
                        break;
                    }
                    if (!ok)
                    {
                        allMatched = false;
                        break;
                    }
                    matched = depth;
                }
                if (lineDone)
                {
                    continue;
                }
                var container = matched;
                var opened = false;
                var maybeLazy = tip.Kind == BlockKind.Paragraph;

                // 2. Open new blocks.
                var iterations = 0;
                while (stack[container].Kind is not (BlockKind.Code or BlockKind.Html))
                {
                    if (++iterations >= 100)
                    {
                        // cmark stops recognizing list items at MAX_LIST_DEPTH.
                        throw Unsupported();
                    }
                    var kind = stack[container].Kind;
                    state.FindFirstNonspace();
                    var indented = state.Indent >= 4;
                    var rest = state.Rest;
                    if (!indented && rest.StartsWith('>'))
                    {
                        state.Advance(state.FirstNonspace + 1 - state.Offset, false);
                        if (state.Peek is ' ' or '\t') state.Advance(1, true);
                        container = AddChild(stack, container, new Block(BlockKind.Quote));
                        opened = true;
                    }
                    else if (!indented && AtxHeading().Match(rest) is { Success: true })
                    {
                        var level = 0;
                        while (level < rest.Length && rest[level] == '#') level++;
                        container = AddChild(stack, container, new Block(BlockKind.Heading));
                        opened = true;
                        if (level == 1 && container == 1)
                        {
                            return (lineIndex, lineIndex);
                        }
                    }
                    else if (!indented && FenceOpening(rest) is { } fence)
                    {
                        var block = new Block(BlockKind.Code) { Fenced = true, FenceChar = fence.Marker, FenceLength = fence.Length, FenceOffset = state.FirstNonspace - state.Offset };
                        container = AddChild(stack, container, block);
                        opened = true;
                    }
                    else if (!indented && rest.StartsWith('<') && HtmlBlockType(rest, kind == BlockKind.Paragraph) is { } type)
                    {
                        // swift-cmark 0.9.0 (like cmark-gfm 0.29) opens a
                        // type 7 block here even when the line could be a
                        // lazy paragraph continuation.
                        container = AddChild(stack, container, new Block(BlockKind.Html) { HtmlType = type });
                        opened = true;
                    }
                    else if (!indented && kind == BlockKind.Paragraph && SetextLevel(rest) is { } setext)
                    {
                        var paragraph = stack[container];
                        if (paragraph.FirstContent.StartsWith('['))
                        {
                            // Reference definitions are resolved here first.
                            throw Unsupported();
                        }
                        paragraph.Kind = BlockKind.Heading;
                        if (setext == 1 && container == 1)
                        {
                            return (paragraph.StartLine, SetextLast(lineIndex));
                        }
                        state.Advance(state.Line.Length - 1 - state.Offset, false);
                    }
                    else if (!indented && !(kind == BlockKind.Paragraph && !allMatched) && ThematicBreak().IsMatch(rest))
                    {
                        container = AddChild(stack, container, new Block(BlockKind.Thematic));
                        opened = true;
                        state.Advance(state.Line.Length - 1 - state.Offset, false);
                    }
                    else if ((!indented || kind == BlockKind.List) && state.Indent < 4 && state.ListMarker(kind == BlockKind.Paragraph) is { } item)
                    {
                        if (kind != BlockKind.List || !stack[container].SameList(item))
                        {
                            container = AddChild(stack, container, new Block(BlockKind.List) { Ordered = item.Ordered, Marker = item.Marker });
                        }
                        container = AddChild(stack, container, item);
                        opened = true;
                    }
                    else if (indented && !maybeLazy && !state.Blank)
                    {
                        state.Advance(4, true);
                        container = AddChild(stack, container, new Block(BlockKind.Code));
                        opened = true;
                    }
                    else
                    {
                        if (!indented && kind == BlockKind.Paragraph && TableDelimiter().IsMatch(rest))
                        {
                            // GFM tables start here; not reproduced.
                            throw Unsupported();
                        }
                        break;
                    }
                    if (stack[container].Kind is BlockKind.Paragraph or BlockKind.Heading or BlockKind.Code)
                    {
                        break;
                    }
                    maybeLazy = false;
                }

                // 3. Add the rest of the line.
                state.FindFirstNonspace();
                if (!opened && container == matched && stack.Count - 1 > matched && !state.Blank && stack[^1].Kind == BlockKind.Paragraph)
                {
                    // Lazy paragraph continuation: the unmatched containers stay open.
                    continue;
                }
                if (stack.Count - 1 > container)
                {
                    stack.RemoveRange(container + 1, stack.Count - container - 1);
                }
                var target = stack[container];
                if (target.Kind == BlockKind.Html)
                {
                    if (target.HtmlType <= 5 && HtmlBlockEnds(state.Line[state.FirstNonspace..], target.HtmlType))
                    {
                        stack.RemoveAt(stack.Count - 1);
                    }
                }
                else if (target.Kind is BlockKind.Code or BlockKind.Paragraph or BlockKind.Heading || state.Blank)
                {
                }
                else
                {
                    AddChild(stack, container, new Block(BlockKind.Paragraph) { StartLine = lineIndex, FirstContent = state.Rest });
                }
            }
            return null;
        }

        /// <summary>The last line <c>NativeNoteRename.content</c> replaces for
        /// a setext title: cmark-gfm ends the heading on the line that closes
        /// it, and the Swift code steps back from that line only when it is
        /// empty (swift-markdown end column 1).</summary>
        private int SetextLast(int underline)
        {
            var next = underline + 1;
            return next < _lines.Count && _lines[next].ContentEnd > _lines[next].Start ? next : underline;
        }

        /// <summary>cmark <c>add_child</c>: closes blocks that cannot hold the
        /// child, then appends it. Returns the child's depth.</summary>
        private static int AddChild(List<Block> stack, int parent, Block child)
        {
            stack.RemoveRange(parent + 1, stack.Count - parent - 1);
            while (!CanContain(stack[^1].Kind, child.Kind))
            {
                stack.RemoveAt(stack.Count - 1);
            }
            stack[^1].HasChild = true;
            stack.Add(child);
            return stack.Count - 1;
        }

        private static bool CanContain(BlockKind parent, BlockKind child) => parent switch
        {
            BlockKind.Document or BlockKind.Quote or BlockKind.Item => child != BlockKind.Item,
            BlockKind.List => child == BlockKind.Item,
            _ => false,
        };

        private static int? SetextLevel(string rest)
        {
            if (rest.Length == 0) return null;
            var marker = rest[0];
            if (marker is not ('=' or '-')) return null;
            var index = 0;
            while (index < rest.Length && rest[index] == marker) index++;
            while (index < rest.Length && rest[index] is ' ' or '\t') index++;
            return index == rest.Length ? (marker == '=' ? 1 : 2) : null;
        }

        private enum BlockKind
        {
            Document,
            Quote,
            List,
            Item,
            Code,
            Html,
            Paragraph,
            Heading,
            Thematic,
        }

        private sealed class Block(BlockKind kind)
        {
            public BlockKind Kind { get; set; } = kind;
            public bool HasChild { get; set; }

            // Lists and items (cmark_list).
            public bool Ordered { get; init; }
            public char Marker { get; init; }
            public int MarkerOffset { get; init; }
            public int Padding { get; init; }

            // Code blocks.
            public bool Fenced { get; init; }
            public char FenceChar { get; init; }
            public int FenceLength { get; init; }
            public int FenceOffset { get; init; }

            public int HtmlType { get; init; }

            // Paragraphs.
            public int StartLine { get; init; }
            public string FirstContent { get; init; } = string.Empty;

            public bool SameList(Block item) => Ordered == item.Ordered && Marker == item.Marker;
        }

        /// <summary>cmark's per-line parser position: offset, column (tabs
        /// stop every 4 columns) and partially consumed tabs.</summary>
        private sealed class LineState(string line)
        {
            public string Line { get; } = line;
            public int Offset { get; private set; }
            private int _column;
            private bool _partiallyConsumedTab;
            public int FirstNonspace { get; private set; }
            private int _firstNonspaceColumn;
            public int Indent { get; private set; }
            public bool Blank { get; private set; }

            public char Peek => Offset < Line.Length ? Line[Offset] : '\0';

            private char At(int index) => index < Line.Length ? Line[index] : '\0';

            /// <summary>The text from the first non-space character, without
            /// the line ending.</summary>
            public string Rest => Line[FirstNonspace..^1];

            public void FindFirstNonspace()
            {
                var charsToTab = 4 - (_column % 4);
                if (FirstNonspace > Offset)
                {
                    // cmark keeps the earlier scan while it is still ahead.
                    Indent = _firstNonspaceColumn - _column;
                    Blank = At(FirstNonspace) is '\n' or '\r';
                    return;
                }
                FirstNonspace = Offset;
                _firstNonspaceColumn = _column;
                while (true)
                {
                    var c = At(FirstNonspace);
                    if (c == ' ')
                    {
                        FirstNonspace++;
                        _firstNonspaceColumn++;
                        charsToTab--;
                        if (charsToTab == 0) charsToTab = 4;
                    }
                    else if (c == '\t')
                    {
                        FirstNonspace++;
                        _firstNonspaceColumn += charsToTab;
                        charsToTab = 4;
                    }
                    else
                    {
                        break;
                    }
                }
                Indent = _firstNonspaceColumn - _column;
                Blank = At(FirstNonspace) is '\n' or '\r';
            }

            public void Advance(int count, bool columns)
            {
                while (count > 0 && Offset < Line.Length)
                {
                    if (Line[Offset] == '\t')
                    {
                        var charsToTab = 4 - (_column % 4);
                        if (columns)
                        {
                            _partiallyConsumedTab = charsToTab > count;
                            var advance = Math.Min(count, charsToTab);
                            _column += advance;
                            Offset += _partiallyConsumedTab ? 0 : 1;
                            count -= advance;
                        }
                        else
                        {
                            _partiallyConsumedTab = false;
                            _column += charsToTab;
                            Offset++;
                            count--;
                        }
                    }
                    else
                    {
                        _partiallyConsumedTab = false;
                        Offset++;
                        _column++;
                        count--;
                    }
                }
            }

            public bool QuotePrefix()
            {
                if (Indent > 3 || At(FirstNonspace) != '>') return false;
                Advance(Indent + 1, true);
                if (Peek is ' ' or '\t') Advance(1, true);
                return true;
            }

            public bool ItemPrefix(Block item)
            {
                if (Indent >= item.MarkerOffset + item.Padding)
                {
                    Advance(item.MarkerOffset + item.Padding, true);
                    return true;
                }
                if (Blank && item.HasChild)
                {
                    Advance(FirstNonspace - Offset, false);
                    return true;
                }
                return false;
            }

            public bool CodePrefix(Block code, out bool closed)
            {
                closed = false;
                if (code.Fenced)
                {
                    if (Indent <= 3 && At(FirstNonspace) == code.FenceChar && ClosingFenceLength(code.FenceChar) >= code.FenceLength)
                    {
                        closed = true;
                        return false;
                    }
                    var spaces = code.FenceOffset;
                    while (spaces > 0 && Peek is ' ' or '\t')
                    {
                        Advance(1, true);
                        spaces--;
                    }
                    return true;
                }
                if (Indent >= 4)
                {
                    Advance(4, true);
                    return true;
                }
                if (Blank)
                {
                    Advance(FirstNonspace - Offset, false);
                    return true;
                }
                return false;
            }

            /// <summary>cmark <c>scan_close_code_fence</c>: the fence length,
            /// or 0 unless only spaces or tabs follow it.</summary>
            private int ClosingFenceLength(char marker)
            {
                var index = FirstNonspace;
                while (At(index) == marker) index++;
                var length = index - FirstNonspace;
                if (length < 3) return 0;
                while (At(index) is ' ' or '\t') index++;
                return At(index) is '\n' or '\r' ? length : 0;
            }

            /// <summary>cmark <c>parse_list_marker</c> and the item padding
            /// rule of <c>open_new_blocks</c>.</summary>
            public Block? ListMarker(bool interruptsParagraph)
            {
                var position = FirstNonspace;
                var c = At(position);
                bool ordered;
                char marker;
                var start = 0;
                if (c is '*' or '-' or '+')
                {
                    position++;
                    if (!IsSpace(At(position))) return null;
                    ordered = false;
                    marker = c;
                }
                else if (char.IsAsciiDigit(c))
                {
                    var digits = 0;
                    while (digits < 9 && char.IsAsciiDigit(At(position)))
                    {
                        start = start * 10 + (At(position) - '0');
                        position++;
                        digits++;
                    }
                    c = At(position);
                    if (c is not ('.' or ')')) return null;
                    position++;
                    if (!IsSpace(At(position))) return null;
                    if (interruptsParagraph && start != 1) return null;
                    ordered = true;
                    marker = c;
                }
                else
                {
                    return null;
                }
                if (interruptsParagraph)
                {
                    var probe = position;
                    while (At(probe) is ' ' or '\t') probe++;
                    if (At(probe) is '\n' or '\r') return null;
                }
                var width = position - FirstNonspace;
                var markerOffset = Indent;
                Advance(FirstNonspace + width - Offset, false);
                var (savedOffset, savedColumn, savedTab) = (Offset, _column, _partiallyConsumedTab);
                while (_column - savedColumn <= 5 && Peek is ' ' or '\t')
                {
                    Advance(1, true);
                }
                var spaces = _column - savedColumn;
                int padding;
                if (spaces >= 5 || spaces < 1 || Peek is '\n' or '\r')
                {
                    padding = width + 1;
                    (Offset, _column, _partiallyConsumedTab) = (savedOffset, savedColumn, savedTab);
                    if (spaces > 0) Advance(1, true);
                }
                else
                {
                    padding = width + spaces;
                }
                return new Block(BlockKind.Item) { Ordered = ordered, Marker = marker, MarkerOffset = markerOffset, Padding = padding };
            }

            private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\v' or '\f';
        }
    }

    [GeneratedRegex(@"^\|?[ \t\v\f]*:?-+:?[ \t\v\f]*(?:\|[ \t\v\f]*:?-+:?[ \t\v\f]*)*\|?[ \t\v\f]*$")]
    private static partial Regex TableDelimiter();
}
