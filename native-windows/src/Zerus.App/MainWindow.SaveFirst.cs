using Microsoft.UI.Xaml.Controls;
using Zerus.App.Editor;
using Zerus.App.Models;
using Zerus.Core.Collections;

namespace Zerus.App;

/// <summary>
/// MacWorkspace's <c>guard await save()</c> before leaving the open note:
/// opening another note or tab, switching vaults (<c>openVault</c>), and
/// creating or duplicating a note (<c>createNote</c>). A failed save or
/// retained text keeps the note open with its draft, and the action is refused.
/// </summary>
public sealed partial class MainWindow
{
    private const string NewNoteFailure = "Couldn't create a note";
    private const string VaultSwitchFailure = "Couldn't switch vaults";

    /// <summary>Saves the open note. False, with the reason shown, when its
    /// text is retained after an outside change, the save failed, or (with
    /// <paramref name="dirty"/>) new writing arrived while it saved.</summary>
    private async Task<bool> SaveOpenNoteFirstAsync(string title, string? dirty)
    {
        if (_session is not { } session) return true;
        if (session.DiskChange is not null)
        {
            ShowStatus(InfoBarSeverity.Warning, title, "Outside change — text retained. Use Export text…, then Use saved version or Close retained note, first.");
            return false;
        }
        await session.SaveAsync();
        if (!ReferenceEquals(session, _session)) return true;
        if (session.State is SaveState.Failed or SaveState.Conflict)
        {
            ShowStatus(InfoBarSeverity.Error, title, ("Save blocked — draft retained. " + session.LastError).TrimEnd());
            return false;
        }
        if (dirty is not null && session.HasUnsavedChanges)
        {
            ShowStatus(InfoBarSeverity.Warning, title, dirty);
            return false;
        }
        return true;
    }

    /// <summary><c>openNote</c>: the open note saves before <paramref name="target"/>
    /// opens; when that fails it stays open.</summary>
    private async Task<bool> SaveBeforeOpeningAsync(string? target)
    {
        if (_session is not { } session || session.RelativePath == target) return true;
        if (session.DiskChange is not null)
        {
            if (session.RetainedExportReady) return true;
            ShowStatus(InfoBarSeverity.Warning, "Export the retained text first", "This note's text was kept after an outside change. Use Export text… before opening another note.");
            return false;
        }
        return await SaveOpenNoteFirstAsync($"Changes to {session.RelativePath} were not saved", null);
    }

    /// <summary>The list shows the note that stayed open again (re-selecting it is a no-op).</summary>
    private void ReselectOpenNote(string path)
    {
        var item = NoteList.Items.OfType<NoteItem>().FirstOrDefault(row => row.Note.Path == path);
        DispatcherQueue.TryEnqueue(() => NoteList.SelectedItem = item);
    }

    /// <summary><c>createNote</c>'s guards: not while busy; the open note saves first.</summary>
    private async Task<bool> SaveBeforeCreatingAsync()
    {
        if (WindowBusy)
        {
            ShowStatus(InfoBarSeverity.Warning, NewNoteFailure, "Finish the current change before creating a note.");
            return false;
        }
        return await SaveOpenNoteFirstAsync(NewNoteFailure, "Writing arrived while saving. Save your draft before creating another note.");
    }

    /// <summary><c>openVault</c>'s guards: not while busy; the open note saves first.</summary>
    private async Task<bool> SaveBeforeVaultSwitchAsync()
    {
        if (_library is null) return true;
        if (WindowBusy)
        {
            ShowStatus(InfoBarSeverity.Warning, VaultSwitchFailure, "Finish the current change before switching vaults.");
            return false;
        }
        using (BeginBusy())
        {
            return await SaveOpenNoteFirstAsync(VaultSwitchFailure, "Writing arrived while saving. Your draft is retained; open the vault again when ready.");
        }
    }

    /// <summary><c>createNote</c>: the search clears and the collection shows
    /// newest first, written to the folder's shared filters.</summary>
    private void ResetFiltersForNewNote()
    {
        SearchBox.Text = string.Empty;
        if (CollectionFiltersForList() is null || _collection is not { } collection) return;
        collection.SetQuery(string.Empty);
        collection.SetFilters(new CollectionFilters(NoteSort.CreatedDescending));
    }
}
