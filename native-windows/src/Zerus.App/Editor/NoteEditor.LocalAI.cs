namespace Zerus.App.Editor;

public sealed partial class NoteEditor
{
    private (NoteSession? Session, string Text) _aiSelection;

    /// <summary>Records the latest text selection in a block, so Rewrite
    /// Selection (on-device AI) still sees it after focus moves to the menu.</summary>
    internal void RememberSelection(string text) => _aiSelection = (_session, text);

    /// <summary>The text last selected in this note, or empty.</summary>
    public string LastSelectedText => ReferenceEquals(_aiSelection.Session, _session) ? _aiSelection.Text : string.Empty;

    /// <summary>
    /// Applies an approved on-device AI edit as one Ctrl+Z step (macOS
    /// MacLocalAIEditorRequest <c>.replace</c>, action "AI Edit"). Only when
    /// the note still reads <paramref name="expected"/> and the edit leaves the
    /// frontmatter alone (the editor doesn't hold it); otherwise returns false
    /// and the caller writes the file instead.
    /// </summary>
    public bool ReplaceWithAIEdit(string expected, string replacement)
    {
        if (_session is null) return false;
        var document = Document;
        if (!string.Equals(document.Serialize(), expected, StringComparison.Ordinal)) return false;
        if (!replacement.StartsWith(document.Header, StringComparison.Ordinal)
            || Zerus.Core.Frontmatter.NoteBody(replacement).Length != replacement.Length - document.Header.Length)
        {
            return false;
        }
        var editing = EditingRow;
        var caret = editing is null ? new Zerus.Core.Editing.CaretTarget(_selection?.Anchor ?? 0, 0) : new Zerus.Core.Editing.CaretTarget(IndexOf(editing), editing.Caret);
        editing?.EndEdit();
        ClearSelection();
        document.ReplaceBody(replacement[document.Header.Length..], caret);
        _session.MarkChanged();
        Sync();
        return true;
    }
}
