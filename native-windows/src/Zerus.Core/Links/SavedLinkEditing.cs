namespace Zerus.Core.Links;

/// <summary>
/// The editor's view of a saved-link note (<c>MacWorkspace.editorBody</c> /
/// <c>changedEditor</c>): the managed URL paragraph is hidden while the note
/// is edited, because its address bar owns it, and is put back on save with
/// <see cref="SavedLinks.WithUrl"/>, so the written bytes are what the Mac
/// writes for the same edit. A note whose URL paragraph cannot be found
/// safely is edited as it is.
/// </summary>
public sealed class SavedLinkEditing
{
    private SavedLinkEditing(string address) => Address = address;

    /// <summary>The saved link's address (<c>zerus-link-url</c>).</summary>
    public string Address { get; }

    /// <summary>The editing view for <paramref name="content"/>: null for a note
    /// that is not a saved link, or whose URL paragraph is uncertain.</summary>
    public static (SavedLinkEditing Editing, string EditorContent)? For(string path, string content)
    {
        if (SavedLink.From(content) is not { } link) return null;
        var note = new AppleNote(path, content);
        try
        {
            var body = SavedLinks.WithoutUrl(note.Body, link.Address);
            return (new SavedLinkEditing(link.Address), note.Header + body);
        }
        catch (NoteOperationException)
        {
            return null;
        }
    }

    /// <summary>The content to write for an edited editor text: the URL
    /// paragraph put back after the title (<c>NativeSavedLink.withURL</c>).
    /// Throws <see cref="NoteOperationException"/> when it cannot be placed safely.</summary>
    public string ToDisk(string path, string editorContent)
    {
        var note = new AppleNote(path, editorContent);
        return note.Header + SavedLinks.WithUrl(note.Body, Address);
    }
}
