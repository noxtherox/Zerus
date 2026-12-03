using Microsoft.UI.Xaml.Controls;
using Zerus.App.Editor;
using Zerus.App.Models;
using Zerus.Core;

namespace Zerus.App;

/// <summary>Follows changes made outside this window (other apps, sync).</summary>
public sealed partial class MainWindow
{
    private VaultWatcher? _watcher;
    private bool _reconciling;
    private bool _reconcileAgain;

    private void StartWatching(VaultLibrary library)
    {
        _watcher?.Dispose();
        _watcher = new VaultWatcher(library.Root, DispatcherQueue);
        _watcher.Changed += async (_, _) => await ReconcileAsync();
        _watcher.Changed += async (_, _) => await RefreshOutsideFoldersAsync();
        // A linked document (in the vault, or outside it on the poll) may have changed.
        _watcher.Changed += async (_, _) => await CheckDocumentPaneAsync();
        // The poll (and other changes) also re-check views, for drives that drop events.
        _watcher.Changed += (_, _) => SharedViewsChanged();
        _watcher.ViewsChanged += (_, _) => SharedViewsChanged();
    }

    private async Task ReconcileAsync()
    {
        if (_library is not { } library)
        {
            return;
        }
        if (_reconciling)
        {
            _reconcileAgain = true;
            return;
        }
        _reconciling = true;
        try
        {
            do
            {
                _reconcileAgain = false;
                var known = library.Snapshot();
                VaultChanges changes;
                List<ScannedNote> managed;
                try
                {
                    // Saved links and file notes under .zerus/ are re-read too.
                    (changes, managed) = await Task.Run(() => (Vault.Reconcile(library.Root, known), library.ScanManaged()));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or VaultException)
                {
                    // The vault folder may be briefly unavailable (sync, drive sleep).
                    App.Log(error);
                    return;
                }
                if (!ReferenceEquals(library, _library))
                {
                    return;
                }
                foreach (var (path, error) in changes.Unreadable)
                {
                    App.Log(new IOException($"Couldn't read note {path} after it changed", error));
                }
                var managedChanged = library.ReloadManaged(managed);
                if (!changes.IsEmpty)
                {
                    await ApplyOutsideChangesAsync(library, changes);
                }
                if (managedChanged && ReferenceEquals(library, _library)) await ManagedNotesChangedAsync(library);
            }
            while (_reconcileAgain && ReferenceEquals(library, _library));
        }
        finally
        {
            _reconciling = false;
        }
    }

    /// <summary>Set while outside changes refresh the list, so a retained note
    /// silently stays open instead of warning about leaving it.</summary>
    private bool _applyingOutsideChanges;

    private async Task ApplyOutsideChangesAsync(VaultLibrary library, VaultChanges changes)
    {
        var session = _session;
        var openPath = session?.RelativePath;
        var openNote = openPath is null ? null : library.Find(openPath);
        if (!library.Apply(changes))
        {
            return;
        }

        string? follow = null;
        if (session is not null && openPath is not null)
        {
            // MacWorkspace.reconcileRefreshedNote: typed text that isn't saved yet is
            // retained in the editor and nothing is written to disk. Writing it back
            // would overwrite the outside change or duplicate a moved note's zerus-id.
            var dirty = session.HasUnsavedChanges || session.DiskChange is not null || session.State is SaveState.Saving or SaveState.Pending or SaveState.Conflict;
            if (changes.Removed.Contains(openPath))
            {
                // Moved elsewhere (same zerus-id) or deleted.
                var moved = openNote?.Id is { } id ? changes.Updated.FirstOrDefault(note => note.Id == id) : null;
                if (dirty)
                {
                    if (moved is not null) session.Retain(NoteDiskChange.Moved, moved.Path);
                    else session.Retain(NoteDiskChange.Missing);
                    follow = openPath;
                    if (ReferenceEquals(session, _session)) UpdateSaveStatus();
                }
                else
                {
                    follow = moved?.Path;
                    if (moved is not null)
                    {
                        RetargetTab(openPath, moved.Path);
                    }
                }
            }
            else if (changes.Updated.FirstOrDefault(note => note.Path == openPath) is { } changed && changed.Revision != session.Revision)
            {
                follow = openPath;
                if (dirty)
                {
                    var replaced = openNote?.Id is { } before && changed.Id is { } after && before != after;
                    session.Retain(replaced ? NoteDiskChange.Replaced : NoteDiskChange.Modified);
                    if (ReferenceEquals(session, _session)) UpdateSaveStatus();
                }
                else
                {
                    await session.ReloadAsync();
                    if (ReferenceEquals(session, _session))
                    {
                        Editor.Reload();
                        UpdateSaveStatus();
                    }
                }
            }
            else
            {
                follow = openPath;
                if (dirty && changes.Unreadable.Any(item => item.Path == openPath))
                {
                    session.Retain(NoteDiskChange.Unavailable);
                    if (ReferenceEquals(session, _session)) UpdateSaveStatus();
                }
            }
        }

        _applyingOutsideChanges = true;
        try
        {
            PruneTabs();
            RefreshSidebar(selectKey: null);
            var index = NoteList.SelectedIndex;
            RefreshInspector();
            // A note moved elsewhere stays open at its new path (shown above the editor).
            RefreshNotes(selectPath: follow ?? (NoteList.SelectedItem as NoteItem)?.Note.Path, fallbackIndex: index);
        }
        finally
        {
            _applyingOutsideChanges = false;
        }
        // A reloaded note's saved link or linked document shows its new fields.
        if (ReferenceEquals(library, _library)) await ShowDocumentPaneAsync();
    }
}
