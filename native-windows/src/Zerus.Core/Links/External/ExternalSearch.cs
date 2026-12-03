using Zerus.Core.Search;

namespace Zerus.Core.Links.External;

/// <summary>
/// <c>NativeExternalSearchRecord.read</c>: an external note as Search
/// Everything indexes it. A kept recovery draft with unsaved changes is
/// searched instead of the original; an unreadable original falls back to
/// that draft, or to an entry with only its reason. Reading never changes
/// the registry or the file.
/// </summary>
public static class ExternalSearch
{
    public static SearchExternalSource Read(ExternalNotes store, ExternalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(entry);
        ExternalDraft? draft = null;
        string? issue = null;
        try
        {
            draft = store.Draft(entry.Id);
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            issue = "The recovery draft could not be read. Open External notes to review it.";
        }
        var kept = draft is { HasUnsavedChanges: true };
        try
        {
            var (bytes, modified) = ExternalNotes.ReadFile(entry.Path);
            var snapshot = new ExternalSnapshot(entry, bytes, modified);
            if (kept && !draft!.Baseline.AsSpan().SequenceEqual(bytes)) issue = "The original changed; search is showing your kept draft.";
            return kept
                ? Source(entry, draft!.Content, DraftModified(draft), true, issue)
                : Source(entry, snapshot.Content, modified.ToUnixTimeMilliseconds(), false, issue);
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            issue = "The original is unavailable. Locate it in External notes.";
            return kept
                ? Source(entry, draft!.Content, DraftModified(draft), true, issue)
                : Source(entry, null, 0, false, issue);
        }
    }

    private static SearchExternalSource Source(ExternalEntry entry, string? content, long modifiedMs, bool draft, string? issue) =>
        new(entry.Id, entry.Name, entry.Parent, entry.Path, content, modifiedMs, draft, issue);

    private static long DraftModified(ExternalDraft draft) =>
        ExternalNotes.ReferenceDate.AddSeconds(draft.Updated).ToUnixTimeMilliseconds();
}
