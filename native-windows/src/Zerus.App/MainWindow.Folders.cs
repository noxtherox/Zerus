using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Zerus.App.Models;
using Zerus.Core;

namespace Zerus.App;

/// <summary>Folder operations from the sidebar (macOS folder context menu):
/// create, new note here, rename/move, Trash, deleted folders, and
/// recovery of interrupted operations when a vault opens.</summary>
public sealed partial class MainWindow
{
    /// <summary>Finishes or rolls back folder renames, folder Trash and
    /// journalled changes interrupted on any device (FolderOperations.Recover).
    /// An outside edit that conflicts with an interrupted change opens the
    /// recovery review (VaultRecoveryDialog) instead.</summary>
    private async Task<string?> RecoverAsync(string root)
    {
        string? copy = null;
        while (true)
        {
            try
            {
                var result = await Task.Run(() => FolderOperations.Recover(root));
                var total = result.Transactions + result.Renames.Count + result.TrashOperations;
                if (copy is { Length: > 0 }) return $"Your recovery choices were applied. Every reviewed version is kept in Settings › Recovery copies ({copy}).";
                return total == 0 ? null : $"Finished {total} interrupted change{(total == 1 ? "" : "s")} from an earlier session.";
            }
            catch (VaultRecoveryRequiredException required)
            {
                App.Log(required);
                // A vault opened at startup is recovered before the window has loaded.
                for (var wait = 0; wait < 100 && Content?.XamlRoot is null; wait++) await Task.Delay(100);
                if (Content?.XamlRoot is not { } xamlRoot) return required.Message;
                copy = await VaultRecoveryDialog.ShowAsync(xamlRoot, root, required.Review, UnsavedRecoveryDrafts(root));
                if (copy is null) return required.Message + " Nothing was changed; reopen the vault to review it.";
            }
            catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
            {
                App.Log(error);
                return "An interrupted change couldn't be recovered: " + error.Message;
            }
        }
    }

    private void FolderList_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        var item = (args.OriginalSource as FrameworkElement)?.DataContext as FolderItem ?? FolderList.SelectedItem as FolderItem;
        if (item is null || _library is null) return;
        args.Handled = true;
        ShowFolderMenu(item, args.TryGetPosition(FolderList, out var point) ? point : null);
    }

    private void ShowFolderMenu(FolderItem item, Windows.Foundation.Point? point)
    {
        if (_library is null) return;
        var menu = new MenuFlyout();
        void Add(string text, string glyph, Func<Task> action)
        {
            var entry = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            entry.Click += async (_, _) => await action();
            menu.Items.Add(entry);
        }
        var folder = item.Kind == CollectionKind.Folder ? item.Path : null;
        AddOpenInTabItem(menu, item);
        switch (item.Kind)
        {
            case CollectionKind.Folder:
                Add("New Note Here", "", () => NewNoteInAsync(folder!));
                Add("New Folder Inside…", "", () => NewFolderAsync(folder));
                AddFolderSidebarItems(menu, folder!);
                menu.Items.Add(new MenuFlyoutSeparator());
                Add("Rename or Move Folder…", "", () => RenameFolderAsync(folder!));
                Add("Move Folder to Trash…", "", () => TrashFolderAsync(folder!));
                menu.Items.Add(new MenuFlyoutSeparator());
                Add("Show in File Explorer", "", () =>
                {
                    System.Diagnostics.Process.Start("explorer.exe", $"\"{Path.Combine(_library.Root, folder!.Replace('/', Path.DirectorySeparatorChar))}\"")?.Dispose();
                    return Task.CompletedTask;
                });
                break;
            case CollectionKind.Trash:
                Add("Empty Trash…", "", () => PurgeNotesAsync(null));
                Add("Deleted Folders…", "", ShowDeletedFoldersAsync);
                Add("Deleted Revisions…", "", ShowDeletedRevisionsAsync);
                // MacTrashView's Images… (deleted images, with or without an open note).
                Add("Deleted Images…", "", () =>
                {
                    ShowImages(null);
                    return Task.CompletedTask;
                });
                break;
            default:
                Add("New Folder…", "", () => NewFolderAsync(null));
                Add("Deleted Folders…", "", ShowDeletedFoldersAsync);
                break;
        }
        if (item.Kind is not (CollectionKind.Folder or CollectionKind.Trash or CollectionKind.Archive or CollectionKind.Pinned))
        {
            AddShortcutItems(menu, item);
        }
        if (point is { } position) menu.ShowAt(FolderList, position);
        else menu.ShowAt(FolderList.ContainerFromItem(item) as FrameworkElement ?? FolderList);
    }

    /// <summary>The sidebar "+" (MacWorkspaceView <c>ask(.folder)</c> →
    /// <c>createFolder</c>): the name is a path from the vault root, whatever
    /// is selected; the new folder then opens. New Folder Inside… in a
    /// folder's menu nests it there instead.</summary>
    private async void NewFolder_Click(object sender, RoutedEventArgs e) => await NewFolderAsync(null);

    /// <summary>Link completion's "Create …": a note with that title in the
    /// open note's folder (or the default folder), or the existing one.</summary>
    private async Task<ScannedNote?> CreateLinkedNoteAsync(string title)
    {
        if (_library is not { } library) return null;
        var folder = _session?.RelativePath is { } open && open.Contains('/', StringComparison.Ordinal) ? open[..open.LastIndexOf('/')] : string.Empty;
        try
        {
            var notes = library.All;
            var path = await Task.Run(() => NoteOperations.CreateLinkTarget(library.Root, notes, title, folder));
            var note = library.Find(path) ?? await Task.Run(() => Vault.ReadNote(library.Root, path));
            library.Replace(note);
            RefreshSidebar(selectKey: null);
            return note;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't create the linked note", error.Message);
            return null;
        }
    }

    /// <summary>Clicking a note link whose title names no note
    /// (MacMissingNoteLinkView): "Create linked note?" in the current note's
    /// folder (else the default note folder), then opens it. Problems stay in
    /// the dialog.</summary>
    private async Task OfferMissingNoteAsync(string title, string? from)
    {
        if (_library is not { } library || Content.XamlRoot is null) return;
        var folder = from is { } open && open.Contains('/', StringComparison.Ordinal) ? open[..open.LastIndexOf('/')] : string.Empty;
        var shown = folder.Length == 0 || folder.StartsWith('.') ? NoteOperations.DefaultNoteFolder(library.Root) : folder;
        var issue = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Zerus.App.Editor.BlockRow.Brush("SystemFillColorCriticalBrush"), Visibility = Visibility.Collapsed, IsTextSelectionEnabled = true };
        var panel = new StackPanel { Spacing = 10, MaxWidth = 420 };
        panel.Children.Add(new TextBlock { Text = $"“{title}” does not exist. Create it in {shown}?", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(issue);
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Create linked note?",
            Content = panel,
            PrimaryButtonText = "Create and open",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = (Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
        };
        string? created = null;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            dialog.IsPrimaryButtonEnabled = false;
            try
            {
                var notes = library.All;
                var path = await Task.Run(() => NoteOperations.CreateLinkTarget(library.Root, notes, title, folder));
                var note = library.Find(path) ?? await Task.Run(() => Vault.ReadNote(library.Root, path));
                if (!ReferenceEquals(library, _library))
                {
                    throw new NoteOperationException("The vault changed. The new note is kept.");
                }
                library.Replace(note);
                created = path;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
            {
                args.Cancel = true;
                issue.Text = error.Message;
                issue.Visibility = Visibility.Visible;
            }
            finally
            {
                dialog.IsPrimaryButtonEnabled = true;
                deferral.Complete();
            }
        };
        await dialog.ShowAsync();
        if (created is null || !ReferenceEquals(library, _library)) return;
        RefreshSidebar(selectKey: null);
        // Opens in the collection that lists it (MacWorkspace.openNote), not All notes.
        ActivateNotePath(created);
        for (var wait = 0; wait < 150 && _session?.RelativePath != created; wait++) await Task.Delay(20);
        if (_session?.RelativePath != created)
        {
            ShowStatus(InfoBarSeverity.Warning, "The new note is kept", "Save or recover the current note before opening it.");
        }
    }

    private async Task NewNoteInAsync(string folder)
    {
        if (_library is not { } library || !await SaveBeforeCreatingAsync()) return;
        using var busy = BeginBusy();
        try
        {
            var created = await Task.Run(() => NoteOperations.CreateNote(library.Root, folder));
            library.Replace(await Task.Run(() => Vault.ReadNote(library.Root, created)));
            RefreshSidebar(selectKey: "folder:" + folder);
            ResetFiltersForNewNote();
            await SelectAndOpenAsync(created);
            if (!App.Automation) Editor.EditTitle();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't create a note", error.Message);
        }
    }

    private async Task<string?> AskForPathAsync(string title, string label, string initial, string action, string help)
    {
        var box = new TextBox { Header = label, Text = initial, MinWidth = 380 };
        box.SelectAll();
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(box);
        panel.Children.Add(new TextBlock
        {
            Text = help,
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = Theme("TextFillColorSecondaryBrush"),
        });
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = title,
            Content = panel,
            PrimaryButtonText = action,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = (Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? box.Text : null;
    }

    private async Task NewFolderAsync(string? parent)
    {
        if (_library is not { } library) return;
        var name = await AskForPathAsync("New folder", "Name", string.Empty, "Create",
            "Use / to create nested folders, e.g. Work/Projects. Hidden folders, assets, colons and backslashes are unavailable.");
        if (string.IsNullOrWhiteSpace(name)) return;
        using var busy = BeginBusy();
        try
        {
            var path = FolderOperations.CleanForWindows(parent is null ? name : parent + "/" + name.Trim());
            // MacWorkspace.createFolder: new levels get a suggested icon.
            var warning = await Task.Run(() =>
            {
                var previous = FolderIconSuggestions.Folders(library.Root);
                FolderOperations.Create(library.Root, path);
                return FolderIconSuggestions.Suggest(library.Root, (string[])[path], previous, Models.FolderIcons.Keywords());
            });
            _folderIcons = null;
            if (warning is not null) ShowStatus(InfoBarSeverity.Warning, "Folder created", warning);
            library.RefreshFolders();
            RefreshSidebar(selectKey: "folder:" + path);
            RefreshNotes();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't create the folder", error.Message);
        }
    }

    private async Task RenameFolderAsync(string folder)
    {
        if (_library is not { } library) return;
        // Reviewed first (MacFolderReview): Bulk/FolderRenameDialog applies the reviewed plan.
        var plan = await Bulk.FolderRenameDialog.ShowAsync(Content.XamlRoot, library.Root, folder, () => SaveForBulkAsync("Couldn't rename the folder"));
        if (plan is null) return;
        using var busy = BeginBusy();
        try
        {
            var target = plan.Destination;
            // Tabs, collapsed state and collection folder filters follow the folder.
            RetargetFolderTabs(folder, target);
            if (_tabs.CollapsedFolders.Remove(folder)) _tabs.CollapsedFolders.Add(target);
            SaveTabs();
            Collections.CollectionPrefs.RemapFolder(library.Root, folder, target);
            SidebarFolderRenamed(folder, target);
            var open = _session?.RelativePath;
            await CloseSessionAsync();
            await ReloadLibraryAsync(open is not null && open.StartsWith(folder + "/", StringComparison.Ordinal) ? target + open[folder.Length..] : open, "folder:" + target);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or EditException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't rename the folder", error.Message);
        }
    }

    private async Task TrashFolderAsync(string folder)
    {
        if (_library is not { } library) return;
        var count = library.All.Count(note => note.Path.StartsWith(folder + "/", StringComparison.Ordinal));
        var confirm = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = $"Move “{folder}” to the Trash?",
            Content = $"The folder and its {count} note{(count == 1 ? "" : "s")} can be restored from Deleted Folders (right-click Trash) on any of your devices.",
            PrimaryButtonText = "Move to Trash",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = (Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        using var busy = BeginBusy();
        if (_session is { } session) await session.SaveAsync();
        try
        {
            var open = _session?.RelativePath;
            if (open is not null && open.StartsWith(folder + "/", StringComparison.Ordinal)) await CloseSessionAsync();
            await Task.Run(() => FolderOperations.Trash(library.Root, folder));
            SidebarFolderTrashed(folder);
            await ReloadLibraryAsync(null, "All");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or EditException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't move the folder to the Trash", error.Message);
        }
    }

    /// <summary>Empty Trash (paths null) or delete some trashed notes
    /// permanently, with their versions and unused attachments
    /// (NativeNoteTrash), after showing what will be removed.</summary>
    internal async Task PurgeNotesAsync(IReadOnlyCollection<string>? paths)
    {
        if (_library is not { } library) return;
        Zerus.Core.Cleanup.NoteTrashPlan? plan;
        try
        {
            plan = await Task.Run(() => paths is null
                ? Zerus.Core.Cleanup.NoteTrash.PrepareEmptyTrash(library.Root)
                : Zerus.Core.Cleanup.NoteTrash.Prepare(library.Root, Zerus.Core.Cleanup.RevisionTrash.Snapshot(library.Root), paths));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or VaultException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't review the Trash", error.Message);
            return;
        }
        if (plan is null)
        {
            ShowStatus(InfoBarSeverity.Informational, "Trash is empty", "There are no deleted notes to remove.");
            return;
        }
        var detail = plan.Summary
            + $"\n\n{plan.DeletedNotes.Count} notes · {plan.RemovedHistory} history versions · {plan.RemovedRevisions} revisions · {plan.RemovedFiles.Count} unused files ({plan.BytesRemoved / 1024:N0} KB)."
            + (plan.RetainedFiles.Count > 0 ? $" {plan.RetainedFiles.Count} files are kept because other notes use them." : string.Empty)
            + (plan.Warnings.Count > 0 ? "\n\n" + string.Join("\n", plan.Warnings) : string.Empty);
        var confirm = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = paths is null ? "Empty Trash?" : "Delete permanently?",
            Content = new ScrollViewer { Content = new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap }, MaxHeight = 360 },
            PrimaryButtonText = "Delete permanently",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = (Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        using var busy = BeginBusy();
        try
        {
            if (_session is { } open && plan.DeletedNotes.Contains(open.RelativePath)) await CloseSessionAsync();
            await Task.Run(() => Zerus.Core.Cleanup.NoteTrash.Apply(library.Root, plan));
            await ReloadLibraryAsync(null, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or VaultException or EditException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't delete permanently", error.Message);
        }
    }

    private async Task ShowDeletedFoldersAsync()
    {
        if (_library is not { } library) return;
        FolderTrashList trashed;
        try
        {
            trashed = await Task.Run(() => FolderOperations.ListTrashed(library.Root));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't read deleted folders", error.Message);
            return;
        }
        var list = new StackPanel { Spacing = 6, MinWidth = 420 };
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Deleted folders",
            Content = new ScrollViewer { Content = list, MaxHeight = 420 },
            CloseButtonText = "Done",
            RequestedTheme = (Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
        };
        if (trashed.Entries.Count == 0) list.Children.Add(new TextBlock { Text = "No deleted folders." });
        foreach (var issue in trashed.Issues) list.Children.Add(new TextBlock { Text = issue, TextWrapping = TextWrapping.Wrap, Foreground = Theme("TextFillColorSecondaryBrush") });
        foreach (var entry in trashed.Entries.OrderByDescending(entry => entry.DeletedAt))
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock
            {
                Text = $"{entry.Folder}\n{entry.Notes.Count} notes · deleted {DateDisplay.DayTime(entry.DeletedAt)}",
                TextWrapping = TextWrapping.Wrap,
            });
            var restore = new Button { Content = "Restore" };
            var purge = new Button { Content = "Delete permanently" };
            Grid.SetColumn(restore, 1);
            Grid.SetColumn(purge, 2);
            restore.Click += async (_, _) =>
            {
                dialog.Hide();
                await FinishDeletedFolderAsync(entry, purge: false);
            };
            purge.Click += async (_, _) =>
            {
                dialog.Hide();
                await FinishDeletedFolderAsync(entry, purge: true);
            };
            row.Children.Add(restore);
            row.Children.Add(purge);
            list.Children.Add(row);
        }
        await dialog.ShowAsync();
    }

    private async Task FinishDeletedFolderAsync(FolderTrashEntry entry, bool purge)
    {
        if (_library is not { } library) return;
        if (purge)
        {
            var confirm = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = $"Delete “{entry.Folder}” permanently?",
                Content = $"Its {entry.Notes.Count} notes and files are removed from the vault on every device. This can't be undone.",
                PrimaryButtonText = "Delete permanently",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                RequestedTheme = (Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        }
        using var busy = BeginBusy();
        try
        {
            await Task.Run(() =>
            {
                if (purge) FolderOperations.Purge(library.Root, entry.Id);
                else FolderOperations.Restore(library.Root, entry.Id);
            });
            await ReloadLibraryAsync(_session?.RelativePath, purge ? null : "folder:" + entry.Folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or EditException)
        {
            ShowStatus(InfoBarSeverity.Error, purge ? "Couldn't delete the folder" : "Couldn't restore the folder", error.Message);
        }
    }

    /// <summary>Brings the library up to date after a multi-file change and
    /// reselects a note and collection.</summary>
    private async Task ReloadLibraryAsync(string? selectPath, string? selectKey)
    {
        if (_library is not { } library) return;
        var changes = await Task.Run(() => Vault.Reconcile(library.Root, library.Snapshot()));
        library.Apply(changes);
        library.RefreshFolders();
        PruneTabs();
        RefreshSidebar(selectKey);
        RefreshNotes(selectPath: selectPath);
        RefreshInspector();
    }
}
