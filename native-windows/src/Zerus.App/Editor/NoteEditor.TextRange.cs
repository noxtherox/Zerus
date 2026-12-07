using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>
/// A text selection spanning blocks (the Mac's single NSTextView selection):
/// from a position in one block's text to a position in another's. Made by
/// dragging from one block into another (scrolling when the pointer passes
/// the editor's top or bottom edge), Shift+click on another block while
/// editing, or Shift+Up/Down on a block's first or last line; Shift+Up/Down
/// then move its end by visual line and Shift+Left/Right by character. Copy,
/// Cut, Delete/Backspace, typing and Paste replace it as one undo step
/// (BlockDocument.CopyText/DeleteText). Ends can be in text or code; tables,
/// rules and images inside the range are taken whole.
/// </summary>
public sealed partial class NoteEditor
{
    internal readonly record struct TextEnd(int Block, int Offset);

    private (TextEnd Anchor, TextEnd Focus)? _text;
    private TextEnd? _drag;
    // The drag began with the press that started editing its block (BlockRow.TakeStartedByPress).
    private bool _dragInBox;
    // Shift+Up/Down keep their horizontal position across lines and blocks (in _rows coordinates).
    private double? _goalX;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _scrollTimer;
    private Point _dragPoint;

    private (TextEnd Start, TextEnd End) TextRange
    {
        get
        {
            var (a, f) = _text!.Value;
            return a.Block < f.Block || (a.Block == f.Block && a.Offset <= f.Offset) ? (a, f) : (f, a);
        }
    }

    /// <summary>The clipboard for the text range: its Markdown (plain, Zerus
    /// fragment, HTML and RTF), or for whole cells or rows of one table
    /// (MacTableClipboard.selection) tab-separated cells plus the copied table.
    /// Null when the copy is refused (a selected attachment is missing).</summary>
    private DataPackage? RangePackage()
    {
        var (start, end) = TextRange;
        var package = new DataPackage();
        if (start.Block == end.Block && Blocks[start.Block].Kind == BlockKind.Table
            && MarkdownTable.Parse(Blocks[start.Block].Text) is { } table
            && TableRange.Grid(table, start.Offset, end.Offset) is { } grid)
        {
            package.SetText(grid.Tsv);
            return AddFragment(package, grid.Table.Markdown) ? package : null;
        }
        var markdown = Document.CopyText(start.Block, start.Offset, end.Block, end.Offset);
        package.SetText(markdown);
        return AddFragment(package, markdown) ? package : null;
    }

    /// <summary>Selects text from <paramref name="anchor"/> to
    /// <paramref name="focus"/>; within one block that is the text box's own selection.</summary>
    internal void SelectText(TextEnd anchor, TextEnd focus, bool keepGoal = false)
    {
        if (_session is null) return;
        if (!keepGoal) _goalX = null;
        anchor = Clamp(anchor);
        focus = Clamp(focus);
        if (anchor.Block == focus.Block && IsBoxEnd(anchor.Block))
        {
            var row = RowAt(anchor.Block)!;
            row.BeginEdit(focus.Offset);
            row.SelectRange(Math.Min(anchor.Offset, focus.Offset), Math.Abs(focus.Offset - anchor.Offset));
            return;
        }
        foreach (var row in _rows.Children.OfType<BlockRow>()) row.EndEdit();
        _preview.Hide();
        _text = (anchor, focus);
        _selection = (anchor.Block, focus.Block);
        Paint();
        Focus(FocusState.Programmatic);
        if (_drag is null) RowAt(focus.Block)?.StartBringIntoView();
    }

    /// <summary>Whether a range end in this block is a position in its text box
    /// (text and code; a table's position is over its cells, TableRange).</summary>
    private bool IsBoxEnd(int index) => Document.IsRangeEnd(index) && Blocks[index].Kind != BlockKind.Table;

    private TextEnd Clamp(TextEnd end)
    {
        var block = Math.Clamp(end.Block, 0, Blocks.Count - 1);
        return new TextEnd(block, Math.Clamp(end.Offset, 0, Document.RangeLength(block)));
    }

    /// <summary>Highlights the range: partial text at text or code ends, whole rows otherwise.</summary>
    private void PaintText()
    {
        var (start, end) = TextRange;
        for (var i = 0; i < _rows.Children.Count; i++)
        {
            var row = (BlockRow)_rows.Children[i];
            var inside = i >= start.Block && i <= end.Block;
            var partial = inside && (i == start.Block || i == end.Block) && Document.IsRangeEnd(i);
            row.SetSelected(inside && !partial);
            if (partial)
            {
                row.HighlightText(i == start.Block ? start.Offset : 0, i == end.Block ? end.Offset : Document.RangeLength(i));
            }
            else
            {
                row.HighlightText(0, 0);
            }
        }
    }

    /// <summary>Keys while a text range is selected. Returns true when handled.</summary>
    private bool TextRangeKey(KeyRoutedEventArgs e, bool ctrl, bool shift)
    {
        if (_text is not { } text) return false;
        var (start, end) = TextRange;
        switch (e.Key)
        {
            case VirtualKey.Up when shift:
            case VirtualKey.Down when shift:
            {
                ShiftLine(e.Key == VirtualKey.Down ? 1 : -1);
                return true;
            }
            case VirtualKey.Left when shift:
            case VirtualKey.Right when shift:
            {
                var focus = text.Focus;
                var right = e.Key == VirtualKey.Right;
                var length = Document.RangeLength(focus.Block);
                if (Document.IsRangeEnd(focus.Block) && (right ? focus.Offset < length : focus.Offset > 0))
                {
                    focus = focus with { Offset = focus.Offset + (right ? 1 : -1) };
                }
                else if (Step(focus.Block, right ? 1 : -1) is var next && next != focus.Block)
                {
                    focus = new TextEnd(next, right ? 0 : Document.RangeLength(next));
                }
                SelectText(text.Anchor, focus);
                return true;
            }
            case VirtualKey.C when ctrl:
            case VirtualKey.X when ctrl:
            {
                // A refused copy leaves the clipboard and the text as they are.
                if (RangePackage() is not { } package) return true;
                Clipboard.SetContent(package);
                if (e.Key == VirtualKey.X) DeleteTextRange();
                return true;
            }
            case VirtualKey.V when ctrl:
            {
                var caret = DeleteTextRange();
                if (RowAt(caret.Block) is { } row && IsBoxEnd(caret.Block)) _ = PasteAsync(row, caret.Offset, 0, matchStyle: shift);
                return true;
            }
            case VirtualKey.Delete:
            case VirtualKey.Back:
                DeleteTextRange();
                return true;
            case VirtualKey.Left:
            case VirtualKey.Up:
            case VirtualKey.Right:
            case VirtualKey.Down:
            case VirtualKey.Escape:
            {
                var at = e.Key is VirtualKey.Right or VirtualKey.Down ? end : e.Key == VirtualKey.Escape ? text.Focus : start;
                ClearSelection();
                var index = at.Block;
                while (index < Blocks.Count - 1 && !Blocks[index].IsEditable) index++;
                // A table position is a cell position, not the source's; tables start editing at their start.
                RowAt(index)?.BeginEdit(index == at.Block && IsBoxEnd(index) ? at.Offset : 0);
                return true;
            }
        }
        return false;
    }

    /// <summary>Shift+Up/Down while a range is selected.</summary>
    internal void ShiftLine(int direction)
    {
        if (_text is not { } text) return;
        SelectText(text.Anchor, LineStep(text.Focus, direction), keepGoal: true);
    }

    /// <summary>
    /// Moves a range end one visual line up or down (NSTextView
    /// moveUpAndModifySelection): the line above or below in the same block at
    /// the goal x, or at a block's first or last line the next block's
    /// last/first line at that x. Tables and rules are passed whole.
    /// </summary>
    private TextEnd LineStep(TextEnd focus, int direction)
    {
        var row = RowAt(focus.Block)!;
        if (Document.IsRangeEnd(focus.Block) && row.OffsetRect(focus.Offset, _rows) is { } rect)
        {
            _goalX ??= rect.X;
            var y = direction < 0 ? rect.Top - rect.Height / 2 : rect.Bottom + rect.Height / 2;
            if (row.OffsetAtPoint(new Point(_goalX.Value, y), _rows, strict: true) is { } offset
                && row.OffsetRect(offset, _rows) is { } moved
                && (direction < 0 ? moved.Top < rect.Top - 1 : moved.Top > rect.Top + 1))
            {
                return new TextEnd(focus.Block, offset);
            }
        }
        var next = Step(focus.Block, direction);
        if (next == focus.Block)
        {
            // No block beyond: to the start or end, like the first/last line of a text view.
            return focus with { Offset = direction < 0 ? 0 : Document.RangeLength(focus.Block) };
        }
        return LineStepFromEdge(focus, direction);
    }

    private CaretTarget DeleteTextRange()
    {
        var (start, end) = TextRange;
        Record(ChangeKind.Structure, new CaretTarget(start.Block, start.Offset));
        _text = null;
        _selection = null;
        var caret = Document.DeleteText(start.Block, start.Offset, end.Block, end.Offset);
        AfterStructuralEdit(caret);
        return caret;
    }

    /// <summary>Typing replaces the range.</summary>
    private void OnTextRangeCharacter(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (_text is null || e.Character < ' ' || BlockRow.IsDown(VirtualKey.Control) && !BlockRow.IsDown(VirtualKey.Menu)) return;
        e.Handled = true;
        var caret = DeleteTextRange();
        if (RowAt(caret.Block) is { IsEditing: true } row && IsBoxEnd(caret.Block))
        {
            row.InsertAt(caret.Offset, 0, e.Character.ToString());
        }
    }

    // ---- Dragging across blocks ----

    private void InitializeTextRange()
    {
        CharacterReceived += OnTextRangeCharacter;
        _rows.AddHandler(PointerPressedEvent, new PointerEventHandler(OnRowsPointerPressed), handledEventsToo: true);
        _rows.AddHandler(PointerMovedEvent, new PointerEventHandler(OnRowsPointerMoved), handledEventsToo: true);
        _rows.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnRowsPointerReleased), handledEventsToo: true);
        // Only the rows' own capture: the text box's capture is lost when a drag
        // leaves its block and the box closes, and the drag goes on from there.
        _rows.PointerCaptureLost += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, _rows)) EndDrag();
        };
    }

    private void OnRowsPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        EndDrag();
        var point = e.GetCurrentPoint(_rows);
        if (!point.Properties.IsLeftButtonPressed || BlockRow.IsDown(VirtualKey.Shift) || _session is null) return;
        // The row has already placed its caret (BeginEdit or the text box's own click).
        if (EditingRow is { } row && IsBoxEnd(IndexOf(row)))
        {
            _drag = new TextEnd(IndexOf(row), row.Caret);
            _dragInBox = row.TakeStartedByPress();
        }
    }

    private void OnRowsPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_drag is null || _session is null) return;
        var point = e.GetCurrentPoint(_rows);
        if (!point.Properties.IsLeftButtonPressed)
        {
            EndDrag();
            return;
        }
        _dragPoint = e.GetCurrentPoint(_scroller).Position;
        var crossed = DragTo(point.Position);
        // Once the selection leaves the first block the text box is gone; the
        // rows keep the pointer so the drag continues outside them.
        if (crossed && _text is not null && _rows.PointerCaptures?.Count is null or 0) _rows.CapturePointer(e.Pointer);
        var outside = _dragPoint.Y < 0 || _dragPoint.Y > _scroller.ActualHeight;
        if (outside && _text is not null) StartAutoscroll();
        else StopAutoscroll();
    }

    /// <summary>Extends the dragged range to a point in the rows; true once it spans blocks.</summary>
    private bool DragTo(Point point)
    {
        if (_drag is not { } anchor) return false;
        var index = RowIndexAt(point.Y);
        if (index < 0) return false;
        if (index == anchor.Block && _text is null)
        {
            // The text box selects within its block, unless the press only started editing it.
            if (_dragInBox) RowAt(index)!.SelectInBox(anchor.Offset, point, _rows);
            return false;
        }
        var row = RowAt(index)!;
        var offset = row.OffsetAtPoint(point, _rows, strict: false) ?? (index > anchor.Block ? Document.RangeLength(index) : 0);
        var focus = new TextEnd(index, offset);
        if (_text is { } current && current.Focus == focus) return true;
        SelectText(anchor, focus);
        return true;
    }

    private void OnRowsPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_drag is not null) _rows.ReleasePointerCapture(e.Pointer);
        EndDrag();
    }

    private void EndDrag()
    {
        _drag = null;
        _dragInBox = false;
        StopAutoscroll();
    }

    /// <summary>Scrolls while the pointer is above or below the editor during a
    /// drag (faster further out), extending the range as rows pass.</summary>
    private void StartAutoscroll()
    {
        if (_scrollTimer is { IsRunning: true }) return;
        _scrollTimer ??= DispatcherQueue.CreateTimer();
        _scrollTimer.Interval = TimeSpan.FromMilliseconds(30);
        _scrollTimer.IsRepeating = true;
        _scrollTimer.Tick -= OnAutoscroll;
        _scrollTimer.Tick += OnAutoscroll;
        _scrollTimer.Start();
    }

    private void StopAutoscroll() => _scrollTimer?.Stop();

    private void OnAutoscroll(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (_drag is null || _session is null)
        {
            StopAutoscroll();
            return;
        }
        var beyond = _dragPoint.Y < 0 ? _dragPoint.Y : _dragPoint.Y - _scroller.ActualHeight;
        if (beyond == 0)
        {
            StopAutoscroll();
            return;
        }
        var step = Math.Clamp(beyond / 2, -80, 80);
        if (Math.Abs(step) < 6) step = Math.Sign(beyond) * 6;
        var target = Math.Clamp(_scroller.VerticalOffset + step, 0, _scroller.ScrollableHeight);
        if (Math.Abs(target - _scroller.VerticalOffset) < 0.5) return;
        _scroller.ChangeView(null, target, null, disableAnimation: true);
        // The pointer stays put while the rows move under it.
        var inViewport = new Point(_dragPoint.X, Math.Clamp(_dragPoint.Y, 1, Math.Max(1, _scroller.ActualHeight - 1)));
        var inRows = _scroller.TransformToVisual(_rows).TransformPoint(inViewport);
        DragTo(inRows);
    }

    private int RowIndexAt(double y)
    {
        for (var i = 0; i < _rows.Children.Count; i++)
        {
            var row = (BlockRow)_rows.Children[i];
            var top = row.TransformToVisual(_rows).TransformPoint(default).Y;
            if (y < top + row.ActualHeight || i == _rows.Children.Count - 1) return y < 0 ? 0 : i;
        }
        return -1;
    }

    /// <summary>Shift+click on <paramref name="row"/> at <paramref name="offset"/>
    /// while editing another block: a text range from the editing selection.</summary>
    private bool ExtendTextTo(BlockRow row, int? offset)
    {
        var index = IndexOf(row);
        if (_text is { } text)
        {
            SelectText(text.Anchor, new TextEnd(index, offset ?? (index > text.Anchor.Block ? Document.RangeLength(index) : 0)));
            return true;
        }
        if (_selection is not null || EditingRow is not { } editing) return false;
        var from = IndexOf(editing);
        if (from == index || !IsBoxEnd(from)) return false;
        var anchor = new TextEnd(from, index > from ? editing.Caret : editing.Caret + editing.SelectionLength);
        SelectText(anchor, new TextEnd(index, offset ?? (index > from ? Document.RangeLength(index) : 0)));
        return true;
    }

    /// <summary>Shift+Up/Down on the first/last line of the block being edited:
    /// the selection's moving end goes to the next block's edge line at the
    /// same x. False when there is no block that way.</summary>
    internal bool ExtendTextFrom(BlockRow row, int direction)
    {
        var index = IndexOf(row);
        if (index < 0 || Step(index, direction) == index || !IsBoxEnd(index)) return false;
        var active = row.ActiveEnd;
        var anchor = new TextEnd(index, row.AnchorEnd);
        _goalX = row.OffsetRect(active, _rows)?.X;
        var goal = _goalX;
        var focus = LineStepFromEdge(new TextEnd(index, active), direction);
        _goalX = goal;
        SelectText(anchor, focus, keepGoal: true);
        return true;
    }

    /// <summary>The next block's edge line at the goal x (the current block is
    /// on its edge line already).</summary>
    private TextEnd LineStepFromEdge(TextEnd focus, int direction)
    {
        var next = Step(focus.Block, direction);
        var target = RowAt(next)!;
        if (!Document.IsRangeEnd(next) || _goalX is not { } x)
        {
            return new TextEnd(next, direction < 0 ? 0 : Document.RangeLength(next));
        }
        var line = target.OffsetRect(direction < 0 ? Document.RangeLength(next) : 0, _rows);
        return line is { } box
            ? new TextEnd(next, target.OffsetAtPoint(new Point(x, box.Top + box.Height / 2), _rows, strict: false) ?? (direction < 0 ? Document.RangeLength(next) : 0))
            : new TextEnd(next, direction < 0 ? Document.RangeLength(next) : 0);
    }
}
