namespace Zerus.Core.Search;

/// <summary>
/// Opening a note result after a fresh scan (<c>MacWorkspace.openSearchNote</c>):
/// a result with a unique stable id follows that id (the note may have been
/// renamed or moved since indexing); one without follows its path. Notes in
/// the Trash never match, and anything but exactly one match is refused.
/// </summary>
public static class SearchNoteOpen
{
    public const string ChangedMessage = "This result changed. Refresh search before opening it.";

    public static ScannedNote? Resolve(IReadOnlyList<ScannedNote> notes, string path, string? stableId)
    {
        var matches = notes.Where(note => !NoteOperations.IsTrashed(note.Path)
            && (stableId is null ? note.Path == path : new AppleNote(note.Path, note.Content).StableId == stableId)).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }
}
