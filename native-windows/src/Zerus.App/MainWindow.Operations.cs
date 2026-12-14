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
        if (_library is not { } library || await NewInLinkCollectionAsync() || !await SaveBeforeCreatingAsync())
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
            ResetFiltersForNewNote();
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
            var menu = NoteMenu(note);
            var find = new MenuFlyoutItem
            {
                Text = "Find in Note",
                Icon = new FontIcon { Glyph = "" },
                KeyboardAcceleratorTextOverride = "Ctrl+Shift+F",
            };
            find.Click += (_, _) => OpenFind();
            menu.Items.Insert(0, find);
            var export = new MenuFlyoutSubItem { Text = "Export", Icon = new FontIcon { Glyph = "" } };
            var withProperties = new ToggleMenuFlyoutItem { Text = "Include properties" };
            foreach (var format in new[] { Zerus.Core.Export.ExportFormat.Pdf, Zerus.Core.Export.ExportFormat.Docx, Zerus.Core.Export.ExportFormat.Html })
            {
                var item = new MenuFlyoutItem { Text = Zerus.Core.Export.NoteExport.Title(format) + "…" };
                item.Click += async (_, _) => await ExportAsync(session, format, withProperties.IsChecked);
                export.Items.Add(item);
            }
            export.Items.Add(new MenuFlyoutSeparator());
            export.Items.Add(withProperties);
            menu.Items.Insert(0, export);
            var print = new MenuFlyoutItem { Text = "Print…", Icon = new FontIcon { Glyph = "" }, KeyboardAcceleratorTextOverride = "Ctrl+P" };
            print.Click += async (_, _) => await ExportAsync(session, null, false);
            menu.Items.Insert(0, print);
            var attach = new MenuFlyoutItem { Text = "Attach File…", Icon = new FontIcon { Glyph = "" } };
            attach.Click += async (_, _) => await AttachFileAsync(session);
            menu.Items.Insert(0, attach);
            var images = new MenuFlyoutItem { Text = "Images…", Icon = new FontIcon { Glyph = "" } };
            images.Click += (_, _) => ShowImages(session);
            menu.Items.Insert(1, images);
            var newRevision = new MenuFlyoutItem { Text = "New Revision", Icon = new FontIcon { Glyph = "" }, IsEnabled = !NoteOperations.IsTrashed(session.RelativePath) && !WindowBusy };
            newRevision.Click += async (_, _) => await QuickCreateRevisionAsync(session);
            menu.Items.Insert(1, newRevision);
            var history = new MenuFlyoutItem { Text = "Version History…", Icon = new FontIcon { Glyph = "" } };
            history.Click += (_, _) => ShowHistory(session);
            menu.Items.Insert(2, history);
            // MacWorkspaceView editor menu: Organization History… (moves, pins, archives, property edits).
            var organization = new MenuFlyoutItem { Text = "Organization History…", Icon = new FontIcon { Glyph = "" } };
            organization.Click += (_, _) => ShowOrganizationHistory();
            menu.Items.Insert(3, organization);
            menu.Items.Insert(4, new MenuFlyoutSeparator());
            AddFocusModeItem(menu);
            menu.ShowAt((FrameworkElement)sender);
        }
    }

    private async void NoteList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Delete && NoteList.SelectedItem is NoteItem item)
        {
            e.Handled = true;
            await ToggleTrashAsync(item.Note);
        }
        else if (e.Key == Windows.System.VirtualKey.F2 && NoteList.SelectedItem is NoteItem selected && !NoteOperations.IsTrashed(selected.Note.Path))
        {
            e.Handled = true;
            await RenameAsync(selected.Note);
        }
    }

    /// <summary>The note menu (MacWorkspaceView noteMenu), shared by the note
    /// list, the open note's ⋯ button and every collection layout;
    /// <paramref name="openInNewTab"/> overrides Open in New Tab (a layout
    /// leaves the collection first).</summary>
    private MenuFlyout NoteMenu(ScannedNote note, Action<string>? openInNewTab = null)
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
            // A trashed note keeps the Mac noteMenu items (everything but Link
            // document…), with Restore note in place of Move to Trash.
            Add("Open in New Tab", "", () =>
            {
                (openInNewTab ?? OpenInNewTab)(note.Path);
                return Task.CompletedTask;
            });
            Add(note.Pinned ? "Unpin" : "Pin", note.Pinned ? "" : "", () => SetFlagAsync(note, Metadata.ZerusPinnedKey, !note.Pinned));
            Add(note.Archived ? "Unarchive" : "Archive", "", () => SetFlagAsync(note, Metadata.ZerusArchivedKey, !note.Archived));
            Add("Duplicate", "", () => DuplicateAsync(note));
            Add("Rename…", "", () => RenameAsync(note));
            AddMoveToFolder(menu, note);
            menu.Items.Add(new MenuFlyoutSeparator());
            Add("Restore Note", "", () => ToggleTrashAsync(note));
            Add("Delete Permanently…", "", () => PurgeNotesAsync((string[])[note.Path]));
        }
        else
        {
            Add(note.Pinned ? "Unpin" : "Pin", note.Pinned ? "" : "", () => SetFlagAsync(note, Metadata.ZerusPinnedKey, !note.Pinned));
            Add(note.Archived ? "Unarchive" : "Archive", "", () => SetFlagAsync(note, Metadata.ZerusArchivedKey, !note.Archived));
            menu.Items.Add(new MenuFlyoutSeparator());
            Add("Open in New Tab", "", () =>
            {
                (openInNewTab ?? OpenInNewTab)(note.Path);
                return Task.CompletedTask;
            });
            Add("Copy Note Link", "", () =>
            {
                var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                package.SetText(NoteOperations.NoteLink(note.Path, note.Content));
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
                return Task.CompletedTask;
            });
            Add("Duplicate", "", () => DuplicateAsync(note));
            menu.Items.Add(new MenuFlyoutSeparator());
            Add("Rename…", "", () => RenameAsync(note));
            AddMoveToFolder(menu, note);
            AddLinkDocument(menu, note);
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

    /// <summary>Pin/Archive from a note menu: through the bulk planner, so it
    /// is recorded in Organization history (MacWorkspace.flag).</summary>
    private Task SetFlagAsync(ScannedNote note, string key, bool enabled) =>
        FlagNotesAsync(new List<string> { note.Path }, key == Metadata.ZerusPinnedKey ? enabled : null, key == Metadata.ZerusArchivedKey ? enabled : null, report: false);

    private Task ToggleTrashAsync(ScannedNote note) =>
        RunNoteOperationAsync(
            note,
            NoteOperations.IsTrashed(note.Path) ? "Couldn't restore this note" : "Couldn't move this note to the Trash",
            TrashOperation(note));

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
        using var busy = BeginBusy();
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
            RetargetTab(note.Path, newPath);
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

    private async Task DuplicateAsync(ScannedNote note)
    {
        if (_library is not { } library || !await SaveBeforeCreatingAsync())
        {
            return;
        }
        using var busy = BeginBusy();
        try
        {
            var created = await Task.Run(() => NoteOperations.DuplicateNote(library.Root, note.Path));
            library.Replace(await Task.Run(() => Vault.ReadNote(library.Root, created)));
            // A trashed note's copy is outside the Trash: show it in All notes (MacWorkspace.createNote).
            RefreshSidebar(selectKey: NoteOperations.IsTrashed(note.Path) ? "All" : null);
            ResetFiltersForNewNote();
            await SelectAndOpenAsync(created);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or System.Text.DecoderFallbackException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't duplicate this note", error.Message);
        }
    }

    private readonly Dictionary<string, string> _openedTitles = new(StringComparer.Ordinal);

    /// <summary>MacWorkspace.syncFileNameToTitle: 600 ms after leaving a note
    /// whose file still follows its title, rename the file to the new title
    /// (with link and relation maintenance). Failures keep the name silently.</summary>
    private async Task SyncFileNameToTitleAsync(string path, string openedTitle)
    {
        await Task.Delay(600);
        // MacWorkspace.syncFileNameToTitle: held back during bulk, folder and other vault work,
        // and while the note keeps unsaved text.
        if (WindowBusy || (_tabSessions.TryGetValue(path, out var kept) && kept.Session.HasUnsavedChanges)
            || _library is not { } library || _session?.RelativePath == path || library.Find(path) is not { } note
            || !note.Content.Contains("zerus-id:", StringComparison.Ordinal))
        {
            return;
        }
        if (NoteOperations.TitleFileSync(path, NoteOperations.AppleTitle(note.Path, note.Content), openedTitle) is not { } title)
        {
            return;
        }
        using var busy = BeginBusy();
        try
        {
            var plan = await Task.Run(() =>
            {
                var notes = Vault.Scan(library.Root, (_, _) => { });
                var prepared = NoteMoves.PrepareRename(library.Root, notes, path, title, renameFile: true);
                NoteMoves.Apply(library.Root, prepared);
                return prepared;
            });
            foreach (var change in plan.Changes)
            {
                if (change.After is null) library.Remove(change.Path);
                else if (change.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) library.Replace(await Task.Run(() => Vault.ReadNote(library.Root, change.Path)));
            }
            RetargetTab(plan.Source, plan.Destination);
            RefreshSidebar(selectKey: null);
            var selected = (NoteList.SelectedItem as NoteItem)?.Note.Path;
            RefreshNotes(selectPath: selected == plan.Source ? plan.Destination : selected, fallbackIndex: NoteList.SelectedIndex);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or EditException or NoteOperationException or VaultException)
        {
            // Keep the current file name (e.g. the target name is taken); Rename reports why.
        }
    }

    /// <summary>Window-wide shortcuts from the macOS File menu.</summary>
    private void AddFileShortcuts()
    {
        if (Content is not UIElement root)
        {
            return;
        }
        void Shortcut(Windows.System.VirtualKey key, Func<Task> action)
        {
            var accelerator = new KeyboardAccelerator { Modifiers = Windows.System.VirtualKeyModifiers.Control, Key = key };
            accelerator.Invoked += async (_, args) =>
            {
                args.Handled = true;
                await action();
            };
            root.KeyboardAccelerators.Add(accelerator);
        }
        // Save and Print act on the shown document (MainWindow.FocusedDocument.cs).
        Shortcut(Windows.System.VirtualKey.S, SaveFocusedDocumentAsync);
        void ShiftShortcut(Windows.System.VirtualKey key, Action action)
        {
            var accelerator = new KeyboardAccelerator { Modifiers = Windows.System.VirtualKeyModifiers.Control | Windows.System.VirtualKeyModifiers.Shift, Key = key };
            accelerator.Invoked += (_, args) =>
            {
                args.Handled = true;
                action();
            };
            root.KeyboardAccelerators.Add(accelerator);
        }
        ShiftShortcut(Windows.System.VirtualKey.N, () => App.NewWindow(_library?.Root));
        // New Note on the root (not the list's button, which is hidden with the
        // note list) so it works in every layout; the button has no accelerator.
        Shortcut(Windows.System.VirtualKey.N, NewNoteAsync);
        Shortcut(Windows.System.VirtualKey.P, PrintFocusedDocumentAsync);
        // Close Window (macOS performClose): through AppWindow.Closing's confirmations.
        ShiftShortcut(Windows.System.VirtualKey.W, RequestWindowClose);
        Shortcut(Windows.System.VirtualKey.O, () =>
        {
            OpenVault_Click(this, new RoutedEventArgs());
            return Task.CompletedTask;
        });
    }

    /// <summary>Export (PDF / Word / HTML) or, with no format, Print — the
    /// Mac's Export… and Print… using Zerus.Core.Export.</summary>
    private async Task ExportAsync(NoteSession session, Zerus.Core.Export.ExportFormat? format, bool includeProperties)
    {
        if (_library is not { } library) return;
        try
        {
            await session.SaveAsync();
            var content = session.Content;
            var title = NoteOperations.AppleTitle(session.RelativePath, content);
            var stem = Zerus.Core.Export.NoteExport.Stem(title);
            if (format is null)
            {
                var printable = await Task.Run(() =>
                {
                    ThrowTestExportFault();
                    return Zerus.Core.Export.NoteExport.PrintHtml(library.Root, session.RelativePath, content, includeProperties);
                });
                var window = new PrintWindow(title, printable.Content, printable.Warnings, stem + ".pdf");
                window.Activate();
                return;
            }
            if (format == Zerus.Core.Export.ExportFormat.Pdf)
            {
                // Export → PDF writes the file directly (NativePDFExport), then shows the result.
                var pdfTarget = await Links.LinkUi.PickSaveFileAsync(AppWindow.Id, stem, Zerus.Core.Export.NoteExport.Title(format.Value), ".pdf");
                if (pdfTarget is null) return;
                var printable = await Task.Run(() => Zerus.Core.Export.NoteExport.PrintHtml(library.Root, session.RelativePath, content, includeProperties));
                await WritePdfAsync(printable.Content, pdfTarget);
                if (await ExportResultAsync(title, pdfTarget, printable.Warnings))
                {
                    await ExportAsync(session, format, includeProperties);
                }
                return;
            }
            var extension = Zerus.Core.Export.NoteExport.Extension(format.Value);
            // Scripted under UI automation (ZERUS_TEST_SAVE_FILE).
            var target = await Links.LinkUi.PickSaveFileAsync(AppWindow.Id, stem, Zerus.Core.Export.NoteExport.Title(format.Value), "." + extension.TrimStart('.'));
            if (target is null) return;
            IReadOnlyList<string> warnings;
            if (format == Zerus.Core.Export.ExportFormat.Docx)
            {
                var output = await Task.Run(() => Zerus.Core.Export.NoteExport.Docx(library.Root, session.RelativePath, content, includeProperties));
                await File.WriteAllBytesAsync(target, output.Content);
                warnings = output.Warnings;
            }
            else
            {
                var output = await Task.Run(() => Zerus.Core.Export.NoteExport.Html(library.Root, session.RelativePath, content, includeProperties));
                await File.WriteAllTextAsync(target, output.Content, new System.Text.UTF8Encoding(false));
                warnings = output.Warnings;
            }
            if (await ExportResultAsync(title, target, warnings))
            {
                // Export again… (MacNoteExportView): the same format and properties choice.
                await ExportAsync(session, format, includeProperties);
            }
        }
        catch (Exception error)
        {
            // MacNotePrintView / MacNoteExportView: report, never crash the app.
            if (error is not (IOException or UnauthorizedAccessException or VaultException or NoteOperationException)) App.Log(error);
            ShowStatus(InfoBarSeverity.Error, format is null ? "Couldn't print this note" : "Couldn't export this note",
                (format is null ? "Could not prepare note: " : "Could not export note: ") + error.Message);
        }
    }

    /// <summary>The Mac paperclip: copies a chosen file into assets/ and
    /// appends an image or file link to the end of the note.</summary>
    private async Task AttachFileAsync(NoteSession session)
    {
        if (_library is not { } library) return;
        // LinkUi's picker: ZERUS_TEST_PICK_FILE stands in for it under automation.
        var picked = await Links.LinkUi.PickFileAsync(AppWindow.Id, "*");
        if (picked is null || !ReferenceEquals(session, _session)) return;
        using var busy = BeginBusy();
        await session.SaveAsync();
        if (session.State is SaveState.Conflict or SaveState.Failed)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't attach the file", "Save or reload your changes first. " + session.LastError);
            return;
        }
        try
        {
            var name = NoteOperations.ImportName(Path.GetFileName(picked));
            var imported = await Task.Run(() => NoteOperations.ImportAsset(library.Root, name, File.ReadAllBytes(picked)));
            if (!ReferenceEquals(session, _session)) return;
            // Insert through the editor as one undoable step (preserving prior undo history).
            Editor.InsertAttachment(NoteOperations.AttachmentMarkdown(imported, name));
            await session.SaveAsync();
            UpdateSaveStatus();
            if (session.State == SaveState.Saved)
            {
                NoteSaved(await Task.Run(() => Vault.ReadNote(library.Root, session.RelativePath)));
                RefreshInspector();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or EditException or NoteOperationException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't attach the file", error.Message);
        }
    }

    /// <summary>One-click revision from the inspector Revisions header or note
    /// menu (<c>MacWorkspace.quickCreateRevision</c>): commits the same plan the
    /// review sheet uses, prompting when an external document is linked.</summary>
    internal async Task QuickCreateRevisionAsync(NoteSession session, RevisionExternalChoice? external = null)
    {
        if (_library is not { } library || !ReferenceEquals(session, _session) || WindowBusy) return;
        if (NoteOperations.IsTrashed(session.RelativePath))
        {
            ShowStatus(InfoBarSeverity.Warning, "Couldn't create revision", "Restore this note from Trash before changing revisions.");
            return;
        }
        Zerus.Core.History.RevisionExternalFileChoiceException? prompt = null;
        using (BeginBusy())
        {
            await session.SaveAsync();
            if (session.State is SaveState.Conflict or SaveState.Failed || session.HasUnsavedChanges)
            {
                ShowStatus(InfoBarSeverity.Error, "Couldn't create revision", "Save or resolve this note’s draft before changing revisions.");
                return;
            }
            try
            {
                if (Recovery.NoteDraftQueue.Guard(library.Root) is { } retained && await Task.Run(() => retained(session.RelativePath)))
                {
                    throw new NoteOperationException("Resolve or export this note’s retained recovery draft before restoring a version.");
                }
                var root = library.Root;
                var path = session.RelativePath;
                var expected = session.Revision;
                await Task.Run(() =>
                {
                    var snapshot = Zerus.Core.History.RevisionEditing.Snapshot(root, path);
                    if (Metadata.ContentRevision(snapshot.Content) != expected)
                    {
                        throw new NoteOperationException("The note changed on disk. Reload it and try again.");
                    }
                    var policy = RevisionExternalPrompt.ResolvePolicy(root, snapshot.Content, external);
                    var plan = Zerus.Core.History.RevisionEditing.Prepare(snapshot, Zerus.Core.History.RevisionAction.Create, policy);
                    Zerus.Core.History.RevisionEditing.Apply(root, plan);
                });
                if (!ReferenceEquals(session, _session)) return;
                await session.ReloadAsync();
                Editor.Reload();
                UpdateSaveStatus();
                NoteSaved(await Task.Run(() => Vault.ReadNote(library.Root, session.RelativePath)));
                RefreshInspector();
                ShowStatus(InfoBarSeverity.Success, "Revision saved", "The current revision is now the newest one.");
                return;
            }
            catch (Zerus.Core.History.RevisionExternalFileChoiceException choice) when (external is null)
            {
                prompt = choice;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or EditException or System.Text.Json.JsonException)
            {
                ShowStatus(InfoBarSeverity.Error, "Couldn't create revision", error.Message);
                return;
            }
        }
        if (prompt is not null && ReferenceEquals(session, _session))
        {
            var theme = (Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default;
            if (await RevisionExternalPrompt.ChooseAsync(Content.XamlRoot, prompt.FileName, theme) is { } selected)
            {
                await QuickCreateRevisionAsync(session, selected);
            }
        }
    }

    /// <summary>Opens Version History for the open note; a restore reloads it.</summary>
    /// <param name="automatic">Opens on Automatic history (true) or Revisions
    /// with the current revision selected (false); null picks the kind that
    /// has versions (the note menu's Version History…).</param>
    private void ShowHistory(NoteSession session, bool? automatic = null)
    {
        if (_library is not { } library) return;
        _ = session.SaveAsync();
        var window = new HistoryWindow(library.Root, session.RelativePath, NoteOperations.AppleTitle(session.RelativePath, session.Document.Serialize()),
            () => session.Revision,
            async () =>
            {
                if (!ReferenceEquals(session, _session)) return;
                await session.ReloadAsync();
                Editor.Reload();
                UpdateSaveStatus();
                NoteSaved(await Task.Run(() => Vault.ReadNote(library.Root, session.RelativePath)));
                RefreshInspector();
            }, automatic,
            async () =>
            {
                if (library.Find(session.RelativePath) is { } note) await ToggleTrashAsync(note);
            });
        if (App.Automation) window.AppWindow.Show(activateWindow: false);
        else window.Activate();
    }

    // ---- Rename and move (NoteMoves: links elsewhere are kept working) ----

    private async Task RenameAsync(ScannedNote note)
    {
        var box = new TextBox { Text = note.Title, MinWidth = 360, AcceptsReturn = false };
        box.SelectAll();
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Rename note",
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    box,
                    new TextBlock
                    {
                        Text = "The title and file name change together. Links to this note in other notes keep working.",
                        TextWrapping = TextWrapping.Wrap,
                        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                    },
                },
            },
            PrimaryButtonText = "Rename",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || box.Text.Trim() == note.Title)
        {
            return;
        }
        var title = box.Text;
        await RunMoveAsync(note, "Couldn't rename this note", (root, notes) => NoteMoves.PrepareRename(root, notes, note.Path, title));
    }

    /// <summary>Move to Folder (MacWorkspaceView noteMenu): a submenu with the
    /// vault root and every folder. Choosing the note's own folder does nothing.</summary>
    private void AddMoveToFolder(MenuFlyout menu, ScannedNote note)
    {
        var submenu = new MenuFlyoutSubItem { Text = "Move to Folder", Icon = new FontIcon { Glyph = "" } };
        var folders = new List<string> { string.Empty };
        if (_library is { } library) folders.AddRange(library.FolderPaths());
        foreach (var folder in folders)
        {
            var item = new MenuFlyoutItem { Text = folder.Length == 0 ? "Vault root" : folder };
            item.Click += async (_, _) => await MoveToFolderAsync(note, folder);
            submenu.Items.Add(item);
        }
        menu.Items.Add(submenu);
    }

    private async Task MoveToFolderAsync(ScannedNote note, string folder)
    {
        var name = note.Path[(note.Path.LastIndexOf('/') + 1)..];
        var destination = folder.Length == 0 ? name : $"{folder}/{name}";
        if (destination == note.Path) return;
        await RunMoveAsync(note, "Couldn't move this note", (root, notes) => NoteMoves.PrepareMove(root, notes, note.Path, destination));
    }

    /// <summary>Saves the open note, plans the move against the notes on
    /// disk, applies it, then refreshes and keeps the note open at its new path.</summary>
    private async Task RunMoveAsync(ScannedNote note, string failure, Func<string, IReadOnlyList<ScannedNote>, MovePlan> prepare)
    {
        if (_library is not { } library)
        {
            return;
        }
        using var busy = BeginBusy();
        var wasOpen = _session?.RelativePath == note.Path;
        if (wasOpen && _session is { } session)
        {
            await session.SaveAsync();
            if (session.State is SaveState.Conflict or SaveState.Failed)
            {
                ShowStatus(InfoBarSeverity.Error, failure, "Save or reload your changes first. " + session.LastError);
                return;
            }
        }
        IReadOnlyList<string> moveWarnings = Array.Empty<string>();
        try
        {
            var plan = await Task.Run(() =>
            {
                // Plan from what is on disk now, not from the possibly stale list.
                var notes = Vault.Scan(library.Root, (_, _) => { });
                var prepared = prepare(library.Root, notes);
                moveWarnings = NoteMoves.Apply(library.Root, prepared);
                return prepared;
            });
            foreach (var change in plan.Changes)
            {
                if (change.After is null)
                {
                    library.Remove(change.Path);
                }
                else if (change.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || change.Path.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase))
                {
                    library.Replace(await Task.Run(() => Vault.ReadNote(library.Root, change.Path)));
                }
            }
            RetargetTab(plan.Source, plan.Destination);
            if (wasOpen)
            {
                _reopenSelected = true;
                await CloseSessionAsync();
            }
            RefreshSidebar(selectKey: null);
            RefreshNotes(selectPath: plan.Destination, fallbackIndex: NoteList.SelectedIndex);
            var others = plan.Changes.Count(change => change.Path != plan.Source && change.Path != plan.Destination && change.After is not null);
            if (moveWarnings.Count > 0)
            {
                ShowStatus(InfoBarSeverity.Warning, "Note moved", string.Join('\n', moveWarnings));
            }
            else if (others > 0)
            {
                ShowStatus(InfoBarSeverity.Success, "Links updated", others == 1
                    ? "1 other note was updated so its links keep working."
                    : $"{others} other notes were updated so their links keep working.");
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or EditException or NoteOperationException or VaultException or System.Text.DecoderFallbackException)
        {
            ShowStatus(InfoBarSeverity.Error, failure, error is EditException { Kind: EditErrorKind.Conflict }
                ? "A note changed outside Zerus while moving. Nothing was lost; try again."
                : error.Message);
        }
    }
}
