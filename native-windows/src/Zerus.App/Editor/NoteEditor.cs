using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>
/// The note body as a column of <see cref="BlockRow"/>s over a
/// <see cref="BlockDocument"/>. Rows are created in code rather than bound,
/// which keeps keyboard focus under our control across structural edits and
/// avoids data-binding interop under Native AOT.
/// </summary>
/// <remarks>
/// Text is edited inside one row at a time. Selections that span blocks are
/// whole-block selections (Shift+Up/Down past a block edge, Ctrl+A twice, or
/// Shift+click), handled here with the editor itself holding keyboard focus.
/// Every change is recorded in the document's undo history first.
/// </remarks>
public sealed partial class NoteEditor : UserControl
{
    private readonly StackPanel _rows = new() { Padding = new Thickness(0, 0, 0, 200) };
    private readonly ScrollViewer _scroller;
    private readonly Grid _column;

    /// <summary>Writing column per MacNoteLayout: (viewport − 92) × width%,
    /// centred or 46 px from the left.</summary>
    private void LayoutColumn(double? newWidth = null)
    {
        // ViewportWidth lags behind a resize; prefer the size from SizeChanged.
        var viewport = newWidth ?? _scroller.ActualWidth;
        if (viewport <= 0) return;
        var width = EditorStyle.ContentWidth(viewport);
        var margin = EditorStyle.Centered ? Math.Max(46, (viewport - width) / 2) : 46;
        if (viewport < 480)
        {
            // Too narrow for the 46 px gutters (e.g. with the inspector open): use slim ones.
            margin = 16;
            width = Math.Max(1, viewport - 32);
        }
        _column.Width = width;
        _column.Margin = new Thickness(margin, 0, 0, 0);
    }

    /// <summary>Re-applies typography and layout after the Editor settings change.</summary>
    public void ApplyPreferences()
    {
        LayoutColumn();
        foreach (var row in _rows.Children.OfType<BlockRow>())
        {
            row.Refresh();
        }
    }
    private readonly Dictionary<Block, BlockRow> _rowsByBlock = [];
    private NoteSession? _session;
    private (int Anchor, int Focus)? _selection;

    public NoteEditor()
    {
        _column = new Grid { Padding = new Thickness(0, 24, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        _column.Children.Add(_rows);
        _scroller = new ScrollViewer { Content = _column, HorizontalScrollMode = ScrollMode.Disabled };
        _scroller.SizeChanged += (_, e) => LayoutColumn(e.NewSize.Width);
        _toolbar = EditorToolbar.Create(this);
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var bar = new Grid();
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.Children.Add(_toolbar);
        Grid.SetColumn(_accessory, 1);
        bar.Children.Add(_accessory);
        root.Children.Add(bar);
        Grid.SetRow(_scroller, 1);
        root.Children.Add(_scroller);
        InitializeSource(root);
        InitializePasteBusy(root);
        InitializeVisibleHeading();
        InitializeFaces();
        _rows.BringIntoViewRequested += KeepRequestToBox;
        Content = root;
        _preview = new NotePreview(this);
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        KeyDown += OnKeyDown;
        InitializeTextRange();
    }

    /// <summary>A link in the note was clicked: target and whether it is a [[wiki link]].</summary>
    public event EventHandler<(string Target, bool IsWiki)>? LinkInvoked;

    /// <summary>"@" / "[[" note link suggestions.</summary>
    internal LinkCompletion Completion { get; } = new();

    public NoteSession? Session => _session;

    public void Load(NoteSession? session)
    {
        // Reloading the same note keeps source mode; another note opens in rich text.
        var same = session is not null && ReferenceEquals(session, _session);
        _session = session;
        ResetSourceMode(keep: same);
        _selection = null;
        _text = null;
        _drag = null;
        _lastCaret = null;
        _preview.Hide();
        _rows.Children.Clear();
        _rowsByBlock.Clear();
        ApplyReadOnly();
        if (session is not null)
        {
            Sync();
            RunTestHooks();
            RunEditTestHook();
        }
        _scroller.ChangeView(null, 0, null, disableAnimation: true);
        _visibleHeading = null;
        ScheduleVisibleHeading();
    }

    /// <summary>A tab's editor state kept across tab switches (MacEditorSessions):
    /// scroll offset and caret/selection. Undo lives in the session's document.</summary>
    public readonly record struct ViewState(double Offset, int Block, int Start, int Length, bool Editing);

    /// <summary>The current scroll position and caret, to restore with <see cref="RestoreView"/>.</summary>
    public ViewState? CaptureView()
    {
        if (_session is null) return null;
        if (EditingRow is { } row && IndexOf(row) is var index and >= 0)
        {
            return new ViewState(_scroller.VerticalOffset, index, row.Caret, row.SelectionLength, Editing: true);
        }
        var (block, start, length) = _lastCaret ?? (-1, 0, 0);
        return new ViewState(_scroller.VerticalOffset, block, start, length, Editing: false);
    }

    /// <summary>Restores a tab's scroll position and caret after <see cref="Load"/>.</summary>
    public void RestoreView(ViewState view)
    {
        if (_session is null) return;
        var session = _session;
        if (view.Block >= 0 && view.Block < Blocks.Count) _lastCaret = (view.Block, view.Start, view.Length);
        // Rows lay out first; then the caret comes back without moving the scroll position.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            if (!ReferenceEquals(session, _session)) return;
            _scroller.UpdateLayout();
            if (view.Editing && view.Block >= 0 && view.Block < Blocks.Count && Blocks[view.Block].IsEditable && RowAt(view.Block) is { } row)
            {
                var length = Math.Max(0, Blocks[view.Block].Text.Length);
                var start = Math.Min(view.Start, length);
                row.BeginEdit(start);
                row.SelectRange(start, Math.Min(view.Length, length - start));
            }
            _scroller.UpdateLayout();
            _scroller.ChangeView(null, view.Offset, null, disableAnimation: true);
        });
    }

    /// <summary>Headings for the outline: block index, level and text.</summary>
    public List<(int Index, int Level, string Text)> Headings()
    {
        var result = new List<(int, int, string)>();
        if (_session is null) return result;
        for (var index = 0; index < Blocks.Count; index++)
        {
            if (Blocks[index].HeadingLevel > 0)
            {
                var text = BlockDocument.OneLine(string.Concat(InlineMarkdown.Parse(Blocks[index].Text).Select(run => run.Text))).Trim();
                result.Add((index, Blocks[index].HeadingLevel, text.Length == 0 ? "Untitled heading" : text));
            }
        }
        return result;
    }

    /// <summary>Scrolls a block to near the top of the editor.</summary>
    public void RevealBlock(int index) =>
        RowAt(index)?.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.1, AnimationDesired = true });

    // ---- Find and replace (MacNoteFind) ----

    /// <summary>A match: block index and its offset in the displayed text.</summary>
    public readonly record struct FindMatch(int Block, int Start);

    public List<FindMatch> Find(string query, FindOptions? options = null)
    {
        var matches = new List<FindMatch>();
        if (query.Length == 0 || _session is null) return matches;
        if (_sourceMode) return SourceFind(query, options);
        EditingRow?.EndEdit();
        for (var index = 0; index < _rows.Children.Count; index++)
        {
            if (RowAt(index)?.DisplayText is not { } text) continue;
            foreach (var at in TextFind.Matches(text, query, options ?? FindOptions.Default))
            {
                matches.Add(new FindMatch(index, at));
            }
        }
        return matches;
    }

    /// <summary>The selected text (source positions) for Replace All "In
    /// Selection": the text range across blocks, else the last selection in a block.</summary>
    public (int StartBlock, int StartOffset, int EndBlock, int EndOffset)? SelectionScope()
    {
        if (_session is null) return null;
        if (_sourceMode) return SourceSelectionScope();
        if (_text is not null)
        {
            var (start, end) = TextRange;
            if (start != end) return (start.Block, start.Offset, end.Block, end.Offset);
        }
        if (EditingRow is { SelectionLength: > 0 } row && IndexOf(row) is var index and >= 0) return (index, row.Caret, index, row.Caret + row.SelectionLength);
        if (_lastCaret is { Length: > 0 } caret && caret.Block < Blocks.Count) return (caret.Block, caret.Start, caret.Block, caret.Start + caret.Length);
        return null;
    }

    private static bool InScope((int StartBlock, int StartOffset, int EndBlock, int EndOffset) scope, int block, int start, int end) =>
        (block > scope.StartBlock || (block == scope.StartBlock && start >= scope.StartOffset))
        && (block < scope.EndBlock || (block == scope.EndBlock && end <= scope.EndOffset));

    /// <summary>Highlights every match and scrolls the current one into view.</summary>
    public void ShowMatches(List<FindMatch> matches, int current, int length)
    {
        if (_sourceMode)
        {
            ShowSourceMatches(matches, current, length);
            return;
        }
        for (var index = 0; index < _rows.Children.Count; index++)
        {
            var mine = matches.Select((match, i) => (match, i)).Where(pair => pair.match.Block == index)
                .Select(pair => (pair.match.Start, length, pair.i == current)).ToList();
            RowAt(index)?.Highlight(mine);
        }
        if (current >= 0 && current < matches.Count && RowAt(matches[current].Block) is { } row)
        {
            row.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.3, AnimationDesired = true });
        }
    }

    /// <summary>Replaces matches (one, or all when <paramref name="only"/> is
    /// null), as one undo step. A match crossing formatting is replaced
    /// keeping the formatting around it balanced (TextFind.ReplaceDisplayed);
    /// matches in images are skipped. Returns how many were replaced.</summary>
    public int Replace(List<FindMatch> matches, int length, string replacement, int? only = null, (int StartBlock, int StartOffset, int EndBlock, int EndOffset)? scope = null)
    {
        if (_session is null || matches.Count == 0 || ReadOnly) return 0;
        if (_sourceMode) return SourceReplace(matches, length, replacement, only, scope);
        var edits = new List<(int Block, int Start, int SourceStart)>();
        foreach (var (match, i) in matches.Select((match, i) => (match, i)))
        {
            if (only is { } single && single != i) continue;
            if (RowAt(match.Block) is { } row && Blocks[match.Block].IsEditable && row.SourceSpan(match.Start, length) is { } span)
            {
                if (scope is { } within && !InScope(within, match.Block, span.Start, span.Start + span.Length)) continue;
                edits.Add((match.Block, match.Start, span.Start));
            }
        }
        if (edits.Count == 0) return 0;
        Record(ChangeKind.Structure, new CaretTarget(edits[0].Block, edits[0].SourceStart));
        // Later matches first: replacing one keeps the displayed text before it.
        foreach (var group in edits.GroupBy(edit => edit.Block))
        {
            var code = Blocks[group.Key].Kind == BlockKind.Code;
            var text = Blocks[group.Key].Text;
            foreach (var (_, start, sourceStart) in group.OrderByDescending(edit => edit.Start))
            {
                text = code
                    ? text.Remove(sourceStart, length).Insert(sourceStart, replacement)
                    : TextFind.ReplaceDisplayed(text, start, length, replacement) ?? text;
            }
            Document.SetText(group.Key, text, out _);
            RowAt(group.Key)?.Refresh();
        }
        _session.MarkChanged();
        return edits.Count;
    }

    public void ClearMatches()
    {
        foreach (var row in _rows.Children.OfType<BlockRow>()) row.Highlight([]);
    }

    /// <summary>Starts editing the note's first heading with its text
    /// selected, so a new note's title can be typed over.</summary>
    public void EditTitle()
    {
        var row = _rows.Children.OfType<BlockRow>().FirstOrDefault(row => row.Block.Kind == BlockKind.Heading);
        if (row is null)
        {
            return;
        }
        row.BeginEdit(0);
        row.SelectAllText();
    }

    /// <summary>Re-reads the session's document (after a reload).</summary>
    public void Reload() => Load(_session);

    private BlockDocument Document => _session!.Document;

    private IReadOnlyList<Block> Blocks => Document.Blocks;

    internal int IndexOf(BlockRow row) => _rows.Children.IndexOf(row);

    /// <summary>True when <paramref name="block"/> is the first block of the note (PR #59 title placeholder).</summary>
    internal bool IsFirstBlock(Block block) => _session is not null && Blocks.Count > 0 && ReferenceEquals(Blocks[0], block);

    /// <summary>PR #56 (<c>MacBlankSeparator.collapsedHeight</c>): the first blank
    /// row after ordinary content draws as paragraph spacing rather than a full
    /// empty line; further blank lines and gaps beside cards/quotes keep full height.</summary>
    internal double BlankRowHeight(Block block)
    {
        var full = Math.Round(EditorStyle.BodySize * EditorStyle.LineHeight);
        if (_session is null) return full;
        var blocks = Blocks;
        var index = -1;
        for (var i = 0; i < blocks.Count; i++)
        {
            if (ReferenceEquals(blocks[i], block)) { index = i; break; }
        }
        if (index <= 0 || block.Quote.Length > 0) return full;
        var prev = blocks[index - 1];
        if (prev.Kind is BlockKind.Blank or BlockKind.Code or BlockKind.Table or BlockKind.Rule or BlockKind.Quote || prev.Quote.Length > 0)
        {
            return full;
        }
        if (index + 1 < blocks.Count && blocks[index + 1].Kind is BlockKind.Code or BlockKind.Table or BlockKind.Rule)
        {
            return full;
        }
        return Math.Round(EditorStyle.BodySize * Math.Max(0.5, EditorStyle.ParagraphSpacingRatio));
    }

    private BlockRow? RowAt(int index) => index >= 0 && index < _rows.Children.Count ? (BlockRow)_rows.Children[index] : null;

    private BlockRow? EditingRow => _rows.Children.OfType<BlockRow>().FirstOrDefault(row => row.IsEditing);

    /// <summary>Brings the rows in line with the document, reusing rows for
    /// blocks that still exist so unaffected rows keep their state.</summary>
    private void Sync()
    {
        var blocks = Blocks;
        var live = new HashSet<Block>(blocks);
        AdoptRows(blocks, live);
        for (var i = _rows.Children.Count - 1; i >= 0; i--)
        {
            var row = (BlockRow)_rows.Children[i];
            if (!live.Contains(row.Block))
            {
                _rows.Children.RemoveAt(i);
                _rowsByBlock.Remove(row.Block);
            }
        }
        for (var i = 0; i < blocks.Count; i++)
        {
            if (!_rowsByBlock.TryGetValue(blocks[i], out var row))
            {
                row = new BlockRow(this, blocks[i]);
                _rowsByBlock[blocks[i]] = row;
            }
            if (i < _rows.Children.Count && _rows.Children[i] == row)
            {
                continue;
            }
            var existing = _rows.Children.IndexOf(row);
            if (existing >= 0)
            {
                _rows.Children.RemoveAt(existing);
            }
            _rows.Children.Insert(i, row);
        }
        // Blank separator heights depend on their neighbors (PR #56), and the
        // first row's title placeholder depends on index 0 (PR #59).
        for (var i = 0; i < _rows.Children.Count; i++)
        {
            var row = (BlockRow)_rows.Children[i];
            if (row.Block.Kind == BlockKind.Blank)
            {
                var targetHeight = BlankRowHeight(row.Block);
                if (Math.Abs(row.Height - targetHeight) > 0.5) row.Refresh();
            }
        }
        ScheduleFaces();
    }

    /// <summary>Hands rows whose block is gone to new blocks, so undo and redo
    /// (which restore blocks as new objects) keep the rows, their faces and the
    /// open text box instead of building new ones: first to blocks with the
    /// same kind and text, then, in order, to changed blocks of the same kind (any text kind).</summary>
    private void AdoptRows(IReadOnlyList<Block> blocks, HashSet<Block> live)
    {
        var fresh = new List<(int Index, Block Block)>();
        for (var i = 0; i < blocks.Count; i++)
        {
            if (!_rowsByBlock.ContainsKey(blocks[i])) fresh.Add((i, blocks[i]));
        }
        if (fresh.Count == 0) return;
        var dead = _rows.Children.OfType<BlockRow>().Where(row => !live.Contains(row.Block)).ToList();
        if (dead.Count == 0) return;
        var taken = new HashSet<Block>();
        void Give(BlockRow row, Block block)
        {
            _rowsByBlock.Remove(row.Block);
            row.Rebind(block);
            _rowsByBlock[block] = row;
            taken.Add(block);
        }
        var waiting = fresh.GroupBy(item => (item.Block.Kind, item.Block.Source))
            .ToDictionary(group => group.Key, group => new Queue<Block>(group.Select(item => item.Block)));
        foreach (var row in dead.ToList())
        {
            if (!waiting.TryGetValue((row.Block.Kind, row.Block.Source), out var queue) || queue.Count == 0) continue;
            Give(row, queue.Dequeue());
            dead.Remove(row);
        }
        // The rest keep their order: a row takes the next unclaimed block of its kind
        // after the one the row before it took.
        if (dead.Count == 0) return;
        var index = new Dictionary<Block, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < blocks.Count; i++) index[blocks[i]] = i;
        var after = -1;
        foreach (var row in _rows.Children.OfType<BlockRow>())
        {
            if (index.TryGetValue(row.Block, out var at))
            {
                after = Math.Max(after, at);
                continue;
            }
            var next = fresh.FirstOrDefault(item => item.Index > after && !taken.Contains(item.Block));
            if (next.Block is null || !(next.Block.Kind == row.Block.Kind || IsText(next.Block.Kind) && IsText(row.Block.Kind))) continue;
            Give(row, next.Block);
            after = next.Index;
        }
    }

    /// <summary>Kinds whose rows draw and edit their text the same way (a
    /// paragraph turning into a heading changes in place, as typing "# " does).</summary>
    private static bool IsText(BlockKind kind) => kind is not (BlockKind.Code or BlockKind.Table or BlockKind.Rule or BlockKind.Blank);

    private void Record(ChangeKind kind, CaretTarget caret)
    {
        Document.CodeBlocksEnabled = Models.AppSettings.Current.CodeBlocks;
        Document.RecordChange(kind, caret, DateTimeOffset.UtcNow);
        // Structural edits can change blocks other than the one at the caret
        // (list renumbering, children moving with an item, range commands).
        _sources = kind == ChangeKind.Structure ? Blocks.ToDictionary(block => block, block => block.Source) : null;
    }

    private Dictionary<Block, string>? _sources;

    /// <summary>Re-renders rows whose block changed since the last structural
    /// <see cref="Record"/> (other than <paramref name="skip"/>, handled by the caller).</summary>
    private void RefreshStale(BlockRow? skip = null)
    {
        if (_sources is not { } before) return;
        _sources = null;
        foreach (var row in _rows.Children.OfType<BlockRow>())
        {
            if (row != skip && before.TryGetValue(row.Block, out var source) && source != row.Block.Source) row.Refresh();
        }
    }

    // ---- Called by rows ----

    internal void NoteEditing(BlockRow row)
    {
        _preview.Hide();
        ClearSelection();
        foreach (var other in _rows.Children.OfType<BlockRow>())
        {
            if (other != row && other.IsEditing) other.EndEdit();
        }
    }

    internal bool TextEdited(BlockRow row, string text, int caretAfter, out int caretShift)
    {
        var index = IndexOf(row);
        caretShift = 0;
        // A rule typed a moment ago waits for its row to be rebuilt (RuleTyped).
        if (index < 0 || !Blocks[index].IsEditable) return false;
        var before = Math.Max(caretAfter - (text.Length - Blocks[index].Text.Length), 0);
        if (Document.IsRuleShortcut(index, text, caretAfter))
        {
            RuleTyped(index, text, before);
            return false;
        }
        Record(ChangeKind.Typing, new CaretTarget(index, before));
        var changed = Document.SetText(index, text, out caretShift, caretAfter);
        _session!.MarkChanged();
        return changed;
    }

    internal void Split(BlockRow row, int caret)
    {
        var index = IndexOf(row);
        Record(ChangeKind.Structure, new CaretTarget(index, caret));
        AfterStructuralEdit(Document.Split(index, caret));
    }

    internal void MergeBackward(BlockRow row)
    {
        var index = IndexOf(row);
        Record(ChangeKind.Structure, new CaretTarget(index, 0));
        if (Document.MergeBackward(index) is { } target)
        {
            AfterStructuralEdit(target);
        }
        else
        {
            FocusPrevious(row);
        }
    }

    internal void Indent(BlockRow row, bool outdent, int caret)
    {
        var index = IndexOf(row);
        Record(ChangeKind.Structure, new CaretTarget(index, caret));
        var changed = outdent ? Document.Outdent(index) : Document.Indent(index);
        if (changed)
        {
            // The marker's indentation changed (and its children's, and list
            // numbers); the text box and caret stay.
            _session!.MarkChanged();
            row.Refresh();
            RefreshStale(row);
        }
    }

    /// <summary>Shift+Enter in a paragraph: a line break inside it.</summary>
    internal void LineBreak(BlockRow row, int start, int length)
    {
        var index = IndexOf(row);
        Record(ChangeKind.Structure, new CaretTarget(index, start));
        if (Document.LineBreak(index, start, length) is not { } target) return;
        _session!.MarkChanged();
        row.Refresh();
        row.BeginEdit(target.Offset);
    }

    /// <summary>Replaces a block's text as one undoable step (table grid edits).</summary>
    internal void ReplaceBlockText(BlockRow row, string text)
    {
        var index = IndexOf(row);
        Record(ChangeKind.Structure, new CaretTarget(index, 0));
        Document.SetText(index, text, out _);
        _session!.MarkChanged();
        row.Refresh();
    }

    /// <summary>Paragraph style (Ctrl+Alt+0, Ctrl+Alt+1–6): plain paragraph or heading level.</summary>
    internal void SetParagraphStyle(BlockRow row, int headingLevel, int caret)
    {
        var index = IndexOf(row);
        var block = Blocks[index];
        if (block.Kind is BlockKind.Code or BlockKind.Table) return;
        if (headingLevel == 0 && block.Kind == BlockKind.Paragraph) return;
        if (headingLevel > 0 && block.Kind == BlockKind.Heading && block.HeadingLevel == headingLevel) return;
        Record(ChangeKind.Structure, new CaretTarget(index, caret));
        Document.Convert(index, headingLevel == 0 ? BlockKind.Paragraph : BlockKind.Heading, headingLevel);
        _session!.MarkChanged();
        row.Refresh();
        RefreshStale(row);
        row.BeginEdit(caret);
    }

    internal void ToggleTask(BlockRow row)
    {
        if (ReadOnly)
        {
            row.Refresh();
            return;
        }
        var index = IndexOf(row);
        Record(ChangeKind.Structure, new CaretTarget(index, 0));
        Document.ToggleTask(index);
        _session!.MarkChanged();
        row.Refresh();
    }

    internal void Paste(BlockRow row, int start, int length, string text)
    {
        var index = IndexOf(row);
        Record(ChangeKind.Structure, new CaretTarget(index, start));
        AfterStructuralEdit(Document.Paste(index, start, length, text));
    }

    internal void FocusPrevious(BlockRow row)
    {
        for (var i = IndexOf(row) - 1; i >= 0; i--)
        {
            if (Blocks[i].IsEditable)
            {
                RowAt(i)!.BeginEdit(int.MaxValue);
                return;
            }
        }
    }

    /// <summary>Where the caret last moved to by Up/Down between blocks, and
    /// the x it keeps (a text view's goal column) while it moves on from there.</summary>
    private (BlockRow Row, int Caret, double X)? _caretGoal;

    /// <summary>
    /// Up or Down from a block's first or last line: the caret goes to the
    /// nearest line of the next text block at the same x, as it moves between
    /// lines of one text view (MacRichEditor), not to that block's start or end.
    /// </summary>
    internal void MoveLine(BlockRow row, int direction)
    {
        var index = IndexOf(row);
        var next = index + direction;
        while (next >= 0 && next < Blocks.Count && !Blocks[next].IsEditable) next += direction;
        if (next < 0 || next >= Blocks.Count || RowAt(next) is not { } target) return;
        var x = _caretGoal is { } goal && goal.Row == row && goal.Caret == row.Caret
            ? goal.X
            : row.OffsetRect(row.Caret, _rows)?.X;
        var edge = direction < 0 ? int.MaxValue : 0;
        int? offset = null;
        if (x is { } at && target.Block.Kind != BlockKind.Table
            && target.OffsetRect(direction < 0 ? target.Block.Text.Length : 0, _rows) is { } line)
        {
            offset = target.OffsetAtPoint(new Windows.Foundation.Point(at, line.Top + line.Height / 2), _rows, strict: false);
        }
        target.BeginEdit(offset ?? edge);
        _caretGoal = x is { } kept && target.IsEditing ? (target, target.Caret, kept) : null;
    }

    internal void FocusNext(BlockRow row)
    {
        for (var i = IndexOf(row) + 1; i < Blocks.Count; i++)
        {
            if (Blocks[i].IsEditable)
            {
                RowAt(i)!.BeginEdit(0);
                return;
            }
        }
    }

    /// <summary>Starts editing the note's first or last editable block, at its start or end.</summary>
    internal void FocusEdge(bool end)
    {
        for (var step = 0; step < Blocks.Count; step++)
        {
            var i = end ? Blocks.Count - 1 - step : step;
            if (!Blocks[i].IsEditable || RowAt(i) is not { } row) continue;
            row.BeginEdit(end ? int.MaxValue : 0);
            KeepInView(row);
            return;
        }
    }

    internal void FollowLink(string target, bool isWiki) => LinkInvoked?.Invoke(this, (target, isWiki));

    /// <summary>The caret moved by a click or a navigation key: the next key typed starts a new undo step.</summary>
    internal void BreakTyping() => _session?.Document.BreakTyping();

    internal void Undo(BlockRow? row) => ApplyHistory(redo: false, row);

    internal void Redo(BlockRow? row) => ApplyHistory(redo: true, row);

    private void ApplyHistory(bool redo, BlockRow? row)
    {
        if (_session is null || ReadOnly) return;
        var current = row is null ? new CaretTarget(_selection?.Anchor ?? 0, 0) : new CaretTarget(IndexOf(row), row.Caret);
        var target = redo ? Document.Redo(current) : Document.Undo(current);
        if (target is null) return;
        ClearSelection();
        // Restored blocks are new objects, so every row is rebuilt.
        AfterStructuralEdit(target.Value);
    }

    private void AfterStructuralEdit(CaretTarget target)
    {
        // Only the row that was being edited and the target can have changed in
        // place; rows for new blocks render when created.
        var origin = EditingRow;
        _session!.MarkChanged();
        Sync();
        var index = Math.Clamp(target.Block, 0, Blocks.Count - 1);
        while (index < Blocks.Count - 1 && !Blocks[index].IsEditable) index++;
        var focus = RowAt(index);
        if (origin is not null && origin != focus)
        {
            origin.EndEdit();
            origin.Refresh();
        }
        focus?.Refresh();
        RefreshStale(focus);
        // Tables are edited in their grid; a new or restored table isn't opened as source.
        if (focus?.Block.Kind != BlockKind.Table) focus?.BeginEdit(target.Offset);
        if (focus is not null) KeepInView(focus);
    }

    /// <summary>Scrolls a block that an edit moved out of view back in at once,
    /// so the frame showing the edit shows it in view (the text box's own
    /// bring-into-view comes a frame or two later, after the edit is drawn).</summary>
    internal void KeepInView(BlockRow row)
    {
        _scroller.UpdateLayout();
        if (row.ActualHeight <= 0 || _scroller.ViewportHeight <= 0) return;
        var top = row.TransformToVisual(_scroller).TransformPoint(default).Y;
        var bottom = top + row.ActualHeight;
        var shift = bottom > _scroller.ViewportHeight ? Math.Min(bottom - _scroller.ViewportHeight, top) : top < 0 ? top : 0;
        // The note's first text shows the space above it too (the top of the note).
        if (shift < 0 && IsFirstText(row)) shift = -_scroller.VerticalOffset;
        if (Math.Abs(shift) < 0.5) return;
        _scroller.ChangeView(null, Math.Max(0, _scroller.VerticalOffset + shift), null, disableAnimation: true);
    }

    /// <summary>Whether no editable block comes before the row.</summary>
    private bool IsFirstText(BlockRow row)
    {
        var index = IndexOf(row);
        for (var i = 0; i < index; i++)
        {
            if (Blocks[i].IsEditable) return false;
        }
        return index >= 0;
    }

    /// <summary>A text box asks to be brought into view for an area taller than
    /// itself (its caret area reaches ~10 px below the text), so the scroller
    /// would scroll a few pixels more a frame after KeepInView showed the block,
    /// and again at the bottom of the note while typing. The request is kept to
    /// the box's own bounds.</summary>
    private void KeepRequestToBox(object sender, Microsoft.UI.Xaml.BringIntoViewRequestedEventArgs e)
    {
        if (e.TargetElement is not RichEditBox box || box.ActualHeight <= 0) return;
        var rect = e.TargetRect;
        // The note's first text is shown with the space above it, as KeepInView does.
        if (EditingRow is { } editing && IsFirstText(editing) && _scroller.Content is UIElement content)
        {
            var above = box.TransformToVisual(content).TransformPoint(default).Y;
            e.TargetRect = new Windows.Foundation.Rect(rect.X, -above, rect.Width, above + Math.Min(rect.Bottom, box.ActualHeight));
            return;
        }
        if (rect.Bottom <= box.ActualHeight + 0.5) return;
        var top = Math.Min(Math.Max(0, rect.Top), box.ActualHeight);
        e.TargetRect = new Windows.Foundation.Rect(rect.X, top, rect.Width, Math.Max(0, box.ActualHeight - top));
    }



    // ---- Block selection ----

    /// <summary>Selects from <paramref name="row"/> to the next block in
    /// <paramref name="direction"/> (Shift+Up/Down past a block edge).</summary>
    internal void SelectFrom(BlockRow row, int direction)
    {
        // From a text block this selects text across blocks (NoteEditor.TextRange).
        if (ExtendTextFrom(row, direction)) return;
        var index = IndexOf(row);
        SetSelection(index, Step(index, direction));
    }

    internal void SelectAll() => SetSelection(0, Blocks.Count - 1);

    /// <summary>Shift+click: from the block being edited (or the current
    /// selection's anchor) to <paramref name="row"/>.</summary>
    internal bool ExtendSelectionTo(BlockRow row, int? offset = null)
    {
        if (ExtendTextTo(row, offset)) return true;
        var anchor = _selection?.Anchor ?? (EditingRow is { } editing ? IndexOf(editing) : -1);
        if (anchor < 0) return false;
        SetSelection(anchor, IndexOf(row));
        return true;
    }

    private int Step(int index, int direction)
    {
        var next = index + direction;
        while (next > 0 && next < Blocks.Count - 1 && Blocks[next].Kind == BlockKind.Blank) next += direction;
        return Math.Clamp(next, 0, Blocks.Count - 1);
    }

    private void SetSelection(int anchor, int focus)
    {
        foreach (var row in _rows.Children.OfType<BlockRow>()) row.EndEdit();
        _text = null;
        _selection = (anchor, focus);
        Paint();
        Focus(FocusState.Programmatic);
        RowAt(focus)?.StartBringIntoView();
    }

    private void ClearSelection()
    {
        if (_selection is null && _text is null) return;
        _selection = null;
        _text = null;
        Paint();
    }

    private (int From, int To) Range => (Math.Min(_selection!.Value.Anchor, _selection.Value.Focus), Math.Max(_selection.Value.Anchor, _selection.Value.Focus));

    private void Paint()
    {
        if (_text is not null)
        {
            PaintText();
            return;
        }
        foreach (var row in _rows.Children.OfType<BlockRow>()) row.HighlightText(0, 0);
        var (from, to) = _selection is null ? (-1, -2) : Range;
        for (var i = 0; i < _rows.Children.Count; i++)
        {
            ((BlockRow)_rows.Children[i]).SetSelected(i >= from && i <= to);
        }
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // A paste being prepared locks the editor; Esc cancels it.
        if (Pasting)
        {
            if (e.Key == VirtualKey.Escape) CancelPaste();
            e.Handled = true;
            return;
        }
        // Source mode is plain text with its own undo (shortcuts: NoteEditor.SourceCommands).
        if (_session is null || _sourceMode) return;
        if (ReadOnly && RejectReadOnlyKey(e)) return;
        var ctrl = BlockRow.IsDown(VirtualKey.Control);
        var shift = BlockRow.IsDown(VirtualKey.Shift);
        if (ctrl && (e.Key == VirtualKey.Y || (e.Key == VirtualKey.Z && shift)))
        {
            e.Handled = true;
            Redo(null);
            return;
        }
        if (ctrl && e.Key == VirtualKey.Z)
        {
            e.Handled = true;
            Undo(null);
            return;
        }
        if (RangeShortcut(e.Key, ctrl, shift) is { } command && RangeCommand(command))
        {
            e.Handled = true;
            return;
        }
        if (TextRangeKey(e, ctrl, shift))
        {
            e.Handled = true;
            return;
        }
        if (_selection is not { } selection) return;
        var (from, to) = Range;
        switch (e.Key)
        {
            case VirtualKey.Up when shift:
            case VirtualKey.Down when shift:
                e.Handled = true;
                SetSelection(selection.Anchor, Step(selection.Focus, e.Key == VirtualKey.Up ? -1 : 1));
                break;
            case VirtualKey.A when ctrl:
                e.Handled = true;
                SelectAll();
                break;
            case VirtualKey.C when ctrl:
            case VirtualKey.X when ctrl:
                e.Handled = true;
                var package = new DataPackage();
                var markdown = Document.CopySource(from, to);
                package.SetText(markdown);
                // A missing attachment refuses the copy; the selection stays.
                if (!AddFragment(package, markdown)) break;
                Clipboard.SetContent(package);
                if (e.Key == VirtualKey.X) DeleteSelection();
                break;
            case VirtualKey.Delete:
            case VirtualKey.Back:
                e.Handled = true;
                DeleteSelection();
                break;
            case VirtualKey.Up:
            case VirtualKey.Down:
            case VirtualKey.Escape:
            case VirtualKey.Enter:
                e.Handled = true;
                ClearSelection();
                var edit = e.Key == VirtualKey.Down ? to : from;
                while (edit < Blocks.Count - 1 && !Blocks[edit].IsEditable) edit++;
                RowAt(edit)?.BeginEdit(e.Key == VirtualKey.Down ? int.MaxValue : 0);
                break;
        }
    }

    private void DeleteSelection()
    {
        var (from, to) = Range;
        Record(ChangeKind.Structure, new CaretTarget(from, 0));
        _selection = null;
        AfterStructuralEdit(Document.DeleteRange(from, to));
    }
}
