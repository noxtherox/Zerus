using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Zerus.App.Editor;
using Zerus.App.Models;
using Zerus.Core;

namespace Zerus.App;

/// <summary>Note operations: new note, pin, archive, Trash and restore.
/// File changes follow <see cref="NoteOperations"/> (the Apple apps' rules).</summary>
public sealed partial class MainWindow
{
    private async void NewNote_Click(object sender, RoutedEventArgs e) => await NewNoteAsync();

    private async Task NewNoteAsync()
    {
        if (_library is not { } library)
        {
            return;
        }
        var selected = FolderList.SelectedItem as FolderItem;
        var folder = selected is { Kind: CollectionKind.Folder, Path: { } path } ? path : null;
        try
        {
            var created = await Task.Run(() => NoteOperations.CreateNote(library.Root, folder ?? NoteOperations.DefaultNoteFolder(library.Root)));
            library.Replace(Vault.ReadNote(library.Root, created));
            // Smart collections other than All notes would not list the new note.
            RefreshSidebar(selected?.Kind is CollectionKind.Folder or CollectionKind.All ? null : "All");
            SearchBox.Text = string.Empty;
            await SelectAndOpenAsync(created);
            if (!App.Automation)
            {
                // UI tests run behind the user's windows; never take text focus there.
                Editor.EditTitle();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't create a note", error.Message);
        }
    }

    /// <summary>Selects a note in the list and waits until the editor shows it.</summary>
    private async Task SelectAndOpenAsync(string path)
    {
        // Selecting the row opens the note (NoteList_SelectionChanged).
        RefreshNotes(selectPath: path);
        for (var wait = 0; wait < 150 && _session?.RelativePath != path; wait++)
        {
            await Task.Delay(20);
        }
    }

    private void NoteList_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        var item = (args.OriginalSource as FrameworkElement)?.DataContext as NoteItem ?? NoteList.SelectedItem as NoteItem;
        if (item is null)
        {
            return;
        }
        args.Handled = true;
        var menu = NoteMenu(item.Note);
        if (args.TryGetPosition(NoteList, out var point))
        {
            menu.ShowAt(NoteList, point);
        }
        else
        {
            menu.ShowAt(NoteList.ContainerFromItem(item) as FrameworkElement ?? NoteList);
        }
    }

    private void NoteMenu_Click(object sender, RoutedEventArgs e)
    {
        if (_session is { } session && _library?.Find(session.RelativePath) is { } note)
        {
            NoteMenu(note).ShowAt((FrameworkElement)sender);
        }
    }

    private async void NoteList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Delete && NoteList.SelectedItem is NoteItem item)
        {
            e.Handled = true;
            await ToggleTrashAsync(item.Note);
        }
    }

    private MenuFlyout NoteMenu(ScannedNote note)
    {
        var menu = new MenuFlyout();
        void Add(string text, string glyph, Func<Task> action)
        {
            var entry = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            entry.Click += async (_, _) => await action();
            menu.Items.Add(entry);
        }
        if (NoteOperations.IsTrashed(note.Path))
        {
            Add("Restore", "", () => ToggleTrashAsync(note));
        }
        else
        {
            Add(note.Pinned ? "Unpin" : "Pin", note.Pinned ? "" : "", () => SetFlagAsync(note, Metadata.ZerusPinnedKey, !note.Pinned));
            Add(note.Archived ? "Unarchive" : "Archive", "", () => SetFlagAsync(note, Metadata.ZerusArchivedKey, !note.Archived));
            menu.Items.Add(new MenuFlyoutSeparator());
            Add("Move to Trash", "", () => ToggleTrashAsync(note));
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Show in File Explorer", "", () =>
        {
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{note.AbsolutePath}\"")?.Dispose();
            return Task.CompletedTask;
        });
        return menu;
    }

    private Task SetFlagAsync(ScannedNote note, string key, bool enabled) =>
        RunNoteOperationAsync(note, "Couldn't update this note", (root, path, revision) =>
        {
            var full = System.IO.Path.Combine(root, path.Replace('/', System.IO.Path.DirectorySeparatorChar));
            var content = VaultFiles.ReadText(full);
            var updated = NoteOperations.SetFlag(content, key, enabled);
            if (updated != content)
            {
                NoteEdit.AtomicWrite(full, updated, revision);
            }
            return path;
        });

    private Task ToggleTrashAsync(ScannedNote note) =>
        RunNoteOperationAsync(
            note,
            NoteOperations.IsTrashed(note.Path) ? "Couldn't restore this note" : "Couldn't move this note to the Trash",
            NoteOperations.ToggleTrash);

    /// <summary>
    /// Saves the note first if it is open, runs <paramref name="operation"/>
    /// off the UI thread against the revision on disk, then updates the
    /// library, sidebar and list. The operation returns the note's new path.
    /// </summary>
    private async Task RunNoteOperationAsync(ScannedNote note, string failure, Func<string, string, string, string> operation)
    {
        if (_library is not { } library)
        {
            return;
        }
        var wasOpen = _session?.RelativePath == note.Path;
        var listIndex = NoteList.SelectedIndex;
        if (wasOpen && _session is { } session)
        {
            await session.SaveAsync();
            if (session.State is SaveState.Conflict or SaveState.Failed)
            {
                ShowStatus(InfoBarSeverity.Error, failure, "Save or reload your changes first. " + session.LastError);
                return;
            }
        }
        try
        {
            var newPath = await Task.Run(() =>
            {
                var current = Vault.ReadNote(library.Root, note.Path);
                return operation(library.Root, note.Path, current.Revision);
            });
            var updated = await Task.Run(() => Vault.ReadNote(library.Root, newPath));
            library.Remove(note.Path);
            library.Replace(updated);
            RefreshSidebar(selectKey: null);
            if (wasOpen)
            {
                // The file on disk changed (or moved): open it fresh.
                _reopenSelected = true;
                await CloseSessionAsync();
            }
            // Selecting a row reopens the note when the open one was affected.
            RefreshNotes(selectPath: wasOpen ? newPath : (NoteList.SelectedItem as NoteItem)?.Note.Path, fallbackIndex: listIndex);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or EditException or NoteOperationException or System.Text.DecoderFallbackException)
        {
            ShowStatus(InfoBarSeverity.Error, failure, error is EditException { Kind: EditErrorKind.Conflict }
                ? "The note changed outside Zerus. Select it again to reload, then retry."
                : error.Message);
        }
    }
}
