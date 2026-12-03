using Zerus.App.Recovery;
using Zerus.Core.Recovery;

namespace Zerus.App.Editor;

/// <summary>What happened to an open note's file outside Zerus while it had
/// unsaved text (MacNoteDiskChange).</summary>
public enum NoteDiskChange
{
    Modified,
    Replaced,
    Missing,
    Unavailable,
    Moved,
}

/// <summary>
/// Retained text (MacRetainedNoteBanner, MacWorkspace.reconcileRefreshedNote):
/// when the file changes, is replaced, moves, disappears or can't be read while
/// the editor has unsaved text, the text stays in the editor, nothing is
/// written to disk and a recovery draft is kept. The user exports a copy
/// (Export text…); only then can they use the saved version or close the
/// retained note. There is no overwrite: the Mac never offers one.
/// </summary>
public sealed partial class NoteSession
{
    private (string Path, string Content)? _retainedExport;

    /// <summary>The outside change being retained against, or null.</summary>
    public NoteDiskChange? DiskChange { get; private set; }

    /// <summary>Where the note moved (<see cref="NoteDiskChange.Moved"/>).</summary>
    public string? MovedTo { get; private set; }

    /// <summary>The banner's message (MacNoteDiskChange.message).</summary>
    public string DiskChangeMessage => DiskChange switch
    {
        NoteDiskChange.Modified => "This note changed outside Zerus. Your local text is kept here.",
        NoteDiskChange.Replaced => "A different note now occupies this path. Your original text is kept here.",
        NoteDiskChange.Unavailable => "The original note cannot be read right now. Your text is kept here.",
        NoteDiskChange.Missing => "This note was moved or removed outside Zerus. Its text is kept here.",
        NoteDiskChange.Moved => "This note moved to " + MovedTo + ". Your local text is kept here.",
        _ => string.Empty,
    };

    /// <summary>Keeps the editor's text after an outside change: stops saving,
    /// keeps a recovery draft, and forgets an export made for a different change.</summary>
    public void Retain(NoteDiskChange change, string? movedTo = null)
    {
        if (change != DiskChange || movedTo != MovedTo) _retainedExport = null;
        DiskChange = change;
        MovedTo = movedTo;
        MarkExternalChange(DiskChangeMessage);
    }

    /// <summary>Export text… wrote <paramref name="content"/> to <paramref name="path"/> (verified).</summary>
    public void RecordRetainedExport(string path, string content)
    {
        if (DiskChange is not null) _retainedExport = (path, content);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Export text… was used for this retained text (it may be out of date).</summary>
    public bool HasRetainedExport => DiskChange is not null && _retainedExport is not null;

    /// <summary>MacWorkspace.retainedExportIsCurrent: the current text was
    /// exported and the exported file still holds exactly that text.</summary>
    public bool RetainedExportReady
    {
        get
        {
            if (DiskChange is null || _retainedExport is not { } export || export.Content != Document.Serialize()) return false;
            try
            {
                return File.Exists(export.Path) && File.ReadAllText(export.Path) == export.Content;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>Use saved version / Close retained note, after an export:
    /// drops the retained text and its recovery draft (the export holds it).</summary>
    public void DiscardRetained()
    {
        _timer.Stop();
        // The export holds the text now (MacWorkspace.useSavedNoteAfterExport removes the draft).
        if (KeepsDrafts)
        {
            NoteDraftQueue.Remove(Root, RelativePath, _adoptedDrafts);
            _adoptedDrafts = Array.Empty<NoteDraftRecord>();
        }
        ClearRetained();
    }

    private void ClearRetained()
    {
        DiskChange = null;
        MovedTo = null;
        _retainedExport = null;
    }
}
