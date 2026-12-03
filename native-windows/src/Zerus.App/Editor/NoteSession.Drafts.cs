using Zerus.App.Recovery;
using Zerus.Core.Editing;
using Zerus.Core.Recovery;

namespace Zerus.App.Editor;

/// <summary>
/// Note recovery drafts (<c>MacWorkspace.persistDraft</c>/<c>recoverDraft</c>):
/// while a vault note has unsaved text, it is kept in the device-local drafts
/// folder; a successful save removes it. Opening a note resumes a single
/// retained draft whose baseline is the note's current text; it waits for
/// Save (or the next edit) instead of saving itself. Drafts are written under
/// the opening window's owner id and never adopt or delete the drafts of
/// another live window (<c>liveDraftOwners</c>).
/// </summary>
public sealed partial class NoteSession
{
    private IReadOnlyList<NoteDraftRecord> _adoptedDrafts = Array.Empty<NoteDraftRecord>();

    /// <summary>Set when opening resumed a draft or found drafts to review.</summary>
    public string? RecoveryNotice { get; private set; }

    /// <summary>True when the notice is about drafts that need review (not a resumed draft).</summary>
    public bool RecoveryNeedsReview { get; private set; }

    internal bool KeepsDrafts => _externalWrite is null;

    /// <summary>The window owner id this session's drafts are written under.</summary>
    internal string DraftOwner { get; private set; } = NoteDraftQueue.WindowId;

    /// <summary>A recovered draft is in the editor and has not been saved or
    /// edited yet ("Recovered draft — Save to keep"): it does not autosave.</summary>
    public bool RecoveredUnsaved { get; private set; }

    /// <summary>Keeps or removes the draft to match the unsaved state.</summary>
    private void TrackDraft()
    {
        if (!KeepsDrafts) return;
        if (State is SaveState.Saved && !HasUnsavedChanges)
        {
            NoteDraftQueue.Remove(Root, RelativePath, DraftOwner, _adoptedDrafts);
            _adoptedDrafts = Array.Empty<NoteDraftRecord>();
            return;
        }
        if (HasUnsavedChanges)
        {
            NoteDraftQueue.Checkpoint(Root, RelativePath, _savedContent, NoteDrafts.BodyOf(RelativePath, DiskText(Document.Serialize(), strict: false)), DraftOwner);
        }
    }

    /// <summary>After a fresh read: resumes the single matching retained
    /// draft as an unsaved edit, or notes that drafts need review.</summary>
    private async Task ResumeDraftAsync()
    {
        if (!KeepsDrafts || NoteDraftQueue.Store is not { } store) return;
        await NoteDraftQueue.FlushAsync().ConfigureAwait(true);
        var root = Root;
        var path = RelativePath;
        var current = _savedContent;
        var live = Zerus.App.MainWindow.LiveDraftOwners(root, DraftOwner);
        NoteDraftRecovery recovery;
        try
        {
            recovery = await Task.Run(() => store.Recover(root, path, current, live)).ConfigureAwait(true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            RecoveryNotice = "Recovery drafts could not be read and were kept: " + error.Message;
            RecoveryNeedsReview = true;
            return;
        }
        if (recovery.Issue is { } issue)
        {
            RecoveryNotice = issue;
            RecoveryNeedsReview = true;
            return;
        }
        if (recovery.Body is not { } body) return;
        // This window's own draft is replaced by its next checkpoint, not adopted.
        _adoptedDrafts = recovery.Adopted.Where(record => record.WindowId != DraftOwner).ToList();
        if (string.Equals(body, NoteDrafts.BodyOf(path, current), StringComparison.Ordinal))
        {
            // The draft holds the saved text; nothing to resume.
            NoteDraftQueue.Remove(root, path, DraftOwner, _adoptedDrafts);
            _adoptedDrafts = Array.Empty<NoteDraftRecord>();
            return;
        }
        Document = BlockDocument.Parse(EditorText(NoteDrafts.ReplacingBody(path, current, body)));
        RecoveryNotice = $"An unsaved draft was recovered for {Zerus.Core.NoteOperations.AppleTitle(path, current)}. Review it before saving.";
        if (ReadOnly) return;
        // MacWorkspace.adoptOpenedNote: kept as a draft, not saved until Save or the next edit.
        RecoveredUnsaved = true;
        SetState(SaveState.Pending);
        TrackDraft();
    }

    /// <summary>Sets the owner before the draft is resumed (<see cref="OpenAsync"/>).</summary>
    private void UseDraftOwner(string? owner) => DraftOwner = owner ?? NoteDraftQueue.WindowId;
}
