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
                try
                {
                    changes = await Task.Run(() => Vault.Reconcile(library.Root, known));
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
                if (!changes.IsEmpty)
                {
                    await ApplyOutsideChangesAsync(library, changes);
                }
            }
            while (_reconcileAgain && ReferenceEquals(library, _library));
        }
        finally
        {
            _reconciling = false;
        }
    }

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
            if (changes.Removed.Contains(openPath))
            {
                // Moved elsewhere (same zerus-id) or deleted.
                var moved = openNote?.Id is { } id ? changes.Updated.FirstOrDefault(note => note.Id == id) : null;
                if (session.HasUnsavedChanges)
                {
                    // Never drop typed text: write it back where it was.
                    await session.SaveAsync(overwriteExternalChanges: true);
                    follow = openPath;
                    ShowStatus(InfoBarSeverity.Warning, "Note deleted or moved outside Zerus", moved is null
                        ? $"Your unsaved changes were saved to {openPath}."
                        : $"It is now {moved.Path}. Your unsaved changes were saved separately to {openPath}.");
                }
                else
                {
                    follow = moved?.Path;
                }
                if (moved is not null)
                {
                    RetargetTab(openPath, moved.Path);
                }
            }
            else if (changes.Updated.FirstOrDefault(note => note.Path == openPath) is { } changed && changed.Revision != session.Revision)
            {
                follow = openPath;
                if (session.HasUnsavedChanges || session.State is SaveState.Saving or SaveState.Pending)
                {
                    session.MarkExternalChange("This note changed outside Zerus while you were editing it.");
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
            }
        }

        PruneTabs();
        RefreshSidebar(selectKey: null);
        var index = NoteList.SelectedIndex;
        RefreshInspector();
        // A note moved elsewhere stays open at its new path (shown above the editor).
        RefreshNotes(selectPath: follow ?? (NoteList.SelectedItem as NoteItem)?.Note.Path, fallbackIndex: index);
    }
}
