using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>
/// The note body as a column of <see cref="BlockRow"/>s over a
/// <see cref="BlockDocument"/>. Rows are created in code rather than bound,
/// which keeps keyboard focus under our control across structural edits and
/// avoids data-binding interop under Native AOT.
/// </summary>
public sealed partial class NoteEditor : UserControl
{
    private readonly StackPanel _rows = new() { Padding = new Thickness(0, 0, 0, 200) };
    private readonly ScrollViewer _scroller;
    private readonly Dictionary<Block, BlockRow> _rowsByBlock = [];
    private NoteSession? _session;

    public NoteEditor()
    {
        var column = new Grid { MaxWidth = 760, Padding = new Thickness(48, 24, 48, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
        column.Children.Add(_rows);
        _scroller = new ScrollViewer { Content = column, HorizontalScrollMode = ScrollMode.Disabled };
        Content = _scroller;
    }

    /// <summary>A link in the note was clicked: target and whether it is a [[wiki link]].</summary>
    public event EventHandler<(string Target, bool IsWiki)>? LinkInvoked;

    public NoteSession? Session => _session;

    public void Load(NoteSession? session)
    {
        _session = session;
        _rows.Children.Clear();
        _rowsByBlock.Clear();
        if (session is not null)
        {
            Sync();
        }
        _scroller.ChangeView(null, 0, null, disableAnimation: true);
    }

    /// <summary>Re-reads the session's document (after a reload).</summary>
    public void Reload() => Load(_session);

    /// <summary>Starts editing the first editable block (empty notes, new notes).</summary>
    public void FocusStart()
    {
        if (_session is null) return;
        var index = Enumerable.Range(0, Blocks.Count).FirstOrDefault(i => Blocks[i].IsEditable);
        RowAt(index)?.BeginEdit(0);
    }

    private IReadOnlyList<Block> Blocks => _session!.Document.Blocks;

    internal int IndexOf(BlockRow row) => _rows.Children.IndexOf(row);

    private BlockRow? RowAt(int index) => index >= 0 && index < _rows.Children.Count ? (BlockRow)_rows.Children[index] : null;

    /// <summary>Brings the rows in line with the document, reusing rows for
    /// blocks that still exist so unaffected rows keep their state.</summary>
    private void Sync()
    {
        var blocks = Blocks;
        var live = new HashSet<Block>(blocks);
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
    }

    // ---- Called by rows ----

    internal void NoteEditing(BlockRow row)
    {
        foreach (var other in _rows.Children.OfType<BlockRow>())
        {
            if (other != row && other.IsEditing) other.EndEdit();
        }
    }

    internal bool TextEdited(BlockRow row, string text, out int caretShift)
    {
        var changed = _session!.Document.SetText(IndexOf(row), text, out caretShift);
        _session.MarkChanged();
        return changed;
    }

    internal void Split(BlockRow row, int caret)
    {
        var target = _session!.Document.Split(IndexOf(row), caret);
        AfterStructuralEdit(target, row);
    }

    internal void MergeBackward(BlockRow row)
    {
        if (_session!.Document.MergeBackward(IndexOf(row)) is { } target)
        {
            AfterStructuralEdit(target, row);
        }
        else
        {
            FocusPrevious(row);
        }
    }

    internal void Indent(BlockRow row, bool outdent)
    {
        var index = IndexOf(row);
        var changed = outdent ? _session!.Document.Outdent(index) : _session!.Document.Indent(index);
        if (changed)
        {
            // Only the marker's indentation changed; the text box and caret stay.
            _session.MarkChanged();
            row.Refresh();
        }
    }

    internal void ToggleTask(BlockRow row)
    {
        _session!.Document.ToggleTask(IndexOf(row));
        _session.MarkChanged();
        row.Refresh();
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

    internal void FollowLink(string target, bool isWiki) => LinkInvoked?.Invoke(this, (target, isWiki));

    private void AfterStructuralEdit(CaretTarget target, BlockRow origin)
    {
        _session!.MarkChanged();
        Sync();
        foreach (var row in _rows.Children.OfType<BlockRow>())
        {
            if (row.IsEditing && row != RowAt(target.Block)) row.EndEdit();
        }
        origin.Refresh();
        var focus = RowAt(target.Block);
        if (focus is null) return;
        focus.Refresh();
        focus.BeginEdit(target.Offset);
    }
}
