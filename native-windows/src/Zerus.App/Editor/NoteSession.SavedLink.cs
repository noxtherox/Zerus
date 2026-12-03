using Zerus.Core;
using Zerus.Core.Editing;
using Zerus.Core.Links;

namespace Zerus.App.Editor;

/// <summary>
/// Saved-link notes and notes in the Trash.
/// <para>A saved link's managed URL paragraph is hidden from the editor
/// (<c>MacWorkspace.editorBody</c>) and put back when an edit is saved
/// (<c>changedEditor</c> → <c>NativeSavedLink.withURL</c>); an unedited note
/// is never rewritten. <see cref="Document"/> holds the editor text,
/// <c>_savedContent</c> the bytes on disk, <c>_savedEditor</c> the editor
/// text those bytes show.</para>
/// <para>A note in the Trash is read-only (MacWorkspaceView
/// <c>editable: !note.trashed</c>): edits are not recorded or saved.</para>
/// </summary>
public sealed partial class NoteSession
{
    private string _savedEditor;
    private SavedLinkEditing? _savedLink;

    /// <summary>True for a note in the Trash.</summary>
    public bool ReadOnly => !IsExternal && NoteOperations.IsTrashed(RelativePath);

    /// <summary>The saved link's address when its URL paragraph is hidden from the editor.</summary>
    public string? SavedLinkAddress => _savedLink?.Address;

    /// <summary>The note's full text as it would be saved (a saved link's URL
    /// paragraph included): recovery copies, exports and retained-text exports.</summary>
    public string Content => DiskText(Document.Serialize(), strict: false);

    /// <summary>Hides a saved link's URL paragraph (vault notes only; after
    /// opening or reloading, before a draft is resumed).</summary>
    private void AdoptSavedLinkView()
    {
        _savedLink = null;
        if (SavedLinkEditing.For(RelativePath, _savedContent) is not { } view) return;
        _savedLink = view.Editing;
        _savedEditor = view.EditorContent;
        Document = BlockDocument.Parse(view.EditorContent);
    }

    /// <summary>The note content for the editor text <paramref name="edited"/>:
    /// unchanged text keeps the bytes on disk; a saved link gets its URL
    /// paragraph back. With <paramref name="strict"/> false a URL paragraph
    /// that cannot be placed leaves the editor text as it is (drafts).</summary>
    private string DiskText(string edited, bool strict)
    {
        if (_savedLink is not { } link) return edited;
        if (string.Equals(edited, _savedEditor, StringComparison.Ordinal)) return _savedContent;
        try
        {
            return link.ToDisk(RelativePath, edited);
        }
        catch (NoteOperationException) when (!strict)
        {
            return edited;
        }
    }

    /// <summary>The editor text for note content (a recovered draft).</summary>
    private string EditorText(string content)
    {
        if (_savedLink is null) return content;
        if (string.Equals(content, _savedContent, StringComparison.Ordinal)) return _savedEditor;
        return SavedLinkEditing.For(RelativePath, content) is { } view ? view.EditorContent : content;
    }
}
