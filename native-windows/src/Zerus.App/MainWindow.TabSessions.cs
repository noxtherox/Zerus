using Microsoft.UI.Xaml.Controls;
using Zerus.App.Editor;
using Zerus.App.Models;
using Zerus.Core;

namespace Zerus.App;

/// <summary>
/// Per-tab editor sessions (MacEditorSessions): switching away from a note
/// that has a tab saves it and keeps its session (with the document's undo
/// history), scroll position and caret, so switching back restores them
/// instead of re-reading the note. A kept session is reused only while the
/// note on disk is still the revision it saved; otherwise it is reopened.
/// </summary>
public sealed partial class MainWindow
{
    private readonly Dictionary<string, (NoteSession Session, NoteEditor.ViewState? View)> _tabSessions = new(StringComparer.Ordinal);

    private bool HasNoteTab(string path) =>
        _tabs.Tabs.Any(tab => tab.Kind == NavTab.NoteKind && tab.Value == path);

    /// <summary>Leaves the open note: keeps its session for its tab when it
    /// saved cleanly, else closes it as before.</summary>
    private async Task LeaveSessionAsync()
    {
        if (_session is not { } session) return;
        if (session.DiskChange is not null || !session.KeepsDrafts || !HasNoteTab(session.RelativePath))
        {
            await CloseSessionAsync();
            return;
        }
        var view = Editor.CaptureView();
        _session = null;
        Editor.Load(null);
        await session.SaveAsync();
        if (session.State != SaveState.Saved)
        {
            ShowStatus(InfoBarSeverity.Error, $"Changes to {session.RelativePath} were not saved", session.LastError ?? string.Empty);
            session.Dispose();
            return;
        }
        if (_tabSessions.Remove(session.RelativePath, out var older) && !ReferenceEquals(older.Session, session)) older.Session.Dispose();
        _tabSessions[session.RelativePath] = (session, view);
        if (_openedTitles.Remove(session.RelativePath, out var opened))
        {
            _ = SyncFileNameToTitleAsync(session.RelativePath, opened);
        }
    }

    /// <summary>The kept session for <paramref name="note"/> when the file is
    /// unchanged since it saved; a stale one is dropped.</summary>
    private (NoteSession Session, NoteEditor.ViewState? View)? TakeTabSession(ScannedNote note)
    {
        if (!_tabSessions.Remove(note.Path, out var kept)) return null;
        if (_library?.Find(note.Path) is { } current && current.Revision == kept.Session.Revision && kept.Session.State == SaveState.Saved && File.Exists(kept.Session.AbsolutePath))
        {
            return kept;
        }
        kept.Session.Dispose();
        return null;
    }

    /// <summary>Drops kept sessions whose tab closed (or all of them).</summary>
    private void PruneTabSessions(bool all = false)
    {
        foreach (var path in _tabSessions.Keys.Where(path => all || !HasNoteTab(path)).ToList())
        {
            if (_tabSessions.Remove(path, out var kept)) kept.Session.Dispose();
        }
    }
}
