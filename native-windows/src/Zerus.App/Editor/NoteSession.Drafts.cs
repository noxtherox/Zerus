using Zerus.App.Recovery;
using Zerus.Core.Editing;
using Zerus.Core.Recovery;

namespace Zerus.App.Editor;

/// <summary>
/// Note recovery drafts (<c>MacWorkspace.persistDraft</c>/<c>recoverDraft</c>):
/// while a vault note has unsaved text, it is kept in the device-local drafts
/// folder; a successful save removes it. Opening a note resumes a single
/// retained draft whose baseline is the note's current text.
/// </summary>
public sealed partial class NoteSession
{
    private IReadOnlyList<NoteDraftRecord> _adoptedDrafts = Array.Empty<NoteDraftRecord>();

    /// <summary>Set when opening resumed a draft or found drafts to review.</summary>
    public string? RecoveryNotice { get; private set; }

    /// <summary>True when the notice is about drafts that need review (not a resumed draft).</summary>
    public bool RecoveryNeedsReview { get; private set; }

    internal bool KeepsDrafts => _externalWrite is null;

    /// <summary>Keeps or removes the draft to match the unsaved state.</summary>
    private void TrackDraft()
    {
        if (!KeepsDrafts) return;
        if (State is SaveState.Saved && !HasUnsavedChanges)
        {
            NoteDraftQueue.Remove(Root, RelativePath, _adoptedDrafts);
            _adoptedDrafts = Array.Empty<NoteDraftRecord>();
            return;
        }
        if (HasUnsavedChanges)
        {
            NoteDraftQueue.Checkpoint(Root, RelativePath, _savedContent, NoteDrafts.BodyOf(RelativePath, DiskText(Document.Serialize(), strict: false)));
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
        NoteDraftRecovery recovery;
        try
        {
            recovery = await Task.Run(() => store.Recover(root, path, current, new HashSet<string>(StringComparer.Ordinal))).ConfigureAwait(true);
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
        _adoptedDrafts = recovery.Adopted;
        if (string.Equals(body, NoteDrafts.BodyOf(path, current), StringComparison.Ordinal))
        {
            // The draft holds the saved text; nothing to resume.
            NoteDraftQueue.Remove(root, path, _adoptedDrafts);
            _adoptedDrafts = Array.Empty<NoteDraftRecord>();
            return;
        }
        Document = BlockDocument.Parse(EditorText(NoteDrafts.ReplacingBody(path, current, body)));
        var when = recovery.Adopted.Count > 0 ? recovery.Adopted[0].Modified.ToLocalTime() : DateTimeOffset.Now;
        RecoveryNotice = $"Unsaved text kept on this PC on {Models.DateDisplay.DayTime(when)} was restored and will be saved.";
        MarkChanged();
    }
}
