using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>
/// Block shortcuts that rebuild rows (MacMarkdown applyTypedShortcut and
/// exitCode): a typed horizontal rule, and Ctrl+Enter "Continue After Code
/// or Table".
/// </summary>
public sealed partial class NoteEditor
{
    /// <summary><c>---</c>, <c>***</c> or <c>___</c> then a space at the end of
    /// an empty paragraph or quoted line: a rule, with the caret on the empty
    /// line after it (one undo step).</summary>
    private void RuleTyped(int index, string text, int caret)
    {
        Record(ChangeKind.Structure, new CaretTarget(index, caret));
        var target = Document.RuleShortcut(index, text);
        var session = _session!;
        session.MarkChanged();
        // The row is inside its own TextChanged handler: rebuild the rows after it.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (ReferenceEquals(session, _session) && !_sourceMode) AfterStructuralEdit(target);
        });
    }

    /// <summary>
    /// Continue After Code or Table (Ctrl+Enter in a code block, its source
    /// or a table cell): closes an unterminated fence, then puts the caret on
    /// the line after the block, inserting an empty paragraph when code, a
    /// table, a list item or a rule follows (BlockDocument.ContinueAfter).
    /// Outside code and tables it does nothing, like the Mac.
    /// </summary>
    internal void ContinueAfter(BlockRow? row)
    {
        if (_session is null || _sourceMode) return;
        var index = row is not null ? IndexOf(row)
            : _rows.Children.OfType<BlockRow>().FirstOrDefault(each => each.CellEditor is not null) is { } cell ? IndexOf(cell)
            : CommandIndex();
        if (index < 0 || index >= Blocks.Count || Blocks[index].Kind is not (BlockKind.Code or BlockKind.Table)) return;
        var edits = Document.ContinueAfterEdits(index);
        if (edits) Record(ChangeKind.Structure, new CaretTarget(index, 0));
        if (Document.ContinueAfter(index) is not { } target) return;
        if (edits || !_rowsByBlock.ContainsKey(Blocks[target.Block]))
        {
            AfterStructuralEdit(target);
            return;
        }
        RowAt(target.Block)?.BeginEdit(target.Offset);
    }
}
