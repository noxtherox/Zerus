using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Editor;
using Zerus.App.Links;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.Links;
using Zerus.Core.Links.Files;

namespace Zerus.App;

/// <summary>
/// The Links and Files collections in the main window (MacWorkspaceView
/// <c>collectionView</c>/<c>editorView</c>): a note with a linked document
/// opens under its file card (<see cref="FileHubCard"/>, MacFileHubPane) and
/// a saved link under its Open bar (<see cref="SavedLinkBar"/>,
/// MacSavedLinkPane), wherever the note is opened; the New button adds a
/// document in Files and a link in Links; Files' list header has Locations….
/// </summary>
public sealed partial class MainWindow
{
    private ContentControl? _documentHost;

    /// <summary>Row 3 of the note pane, between the find bar and the editor.</summary>
    private ContentControl EnsureDocumentHost()
    {
        if (_documentHost is { } host) return host;
        NotePane.RowDefinitions.Insert(3, new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(Editor, 4);
        host = _documentHost = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            IsTabStop = false,
            Visibility = Visibility.Collapsed,
        };
        Grid.SetRow(host, 3);
        NotePane.Children.Add(host);
        return host;
    }

    private DocumentPaneHost NewDocumentPaneHost(VaultLibrary library) => new()
    {
        Root = library.Root,
        Window = AppWindow.Id,
        Folders = () => library.FolderPaths(),
        SaveNote = async () =>
        {
            if (_session is not { } session) return true;
            await session.SaveAsync();
            return session.State == SaveState.Saved;
        },
        ReloadNote = async () =>
        {
            if (_session is not { } session) return;
            await session.ReloadAsync();
            if (!ReferenceEquals(session, _session)) return;
            Editor.Reload();
            UpdateSaveStatus();
            try
            {
                NoteSaved(await Task.Run(() => Vault.ReadNote(library.Root, session.RelativePath)));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
            {
                App.Log(error);
            }
        },
        Report = message =>
        {
            if (message is not null) ShowStatus(InfoBarSeverity.Warning, "Linked document", message);
        },
        Changed = async path => await DocumentPaneChangedAsync(library, path),
        ToggleTrash = async () =>
        {
            if (_session is { } session && library.Find(session.RelativePath) is { } note) await ToggleTrashAsync(note);
        },
        Relayout = RelayoutDocumentPane,
    };

    /// <summary>A card or bar changed vault files: re-read the managed notes
    /// and show <paramref name="path"/> (another path when the note moved).</summary>
    private async Task DocumentPaneChangedAsync(VaultLibrary library, string? path)
    {
        if (!ReferenceEquals(library, _library)) return;
        LinkVaultChanged();
        library.ReloadManaged();
        if (path is not null)
        {
            try
            {
                library.Replace(await Task.Run(() => Vault.ReadNote(library.Root, path)));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
            {
                App.Log(error);
            }
        }
        RefreshSidebar(selectKey: null);
        if (path is not null && path != _session?.RelativePath)
        {
            RefreshNotes(selectPath: (NoteList.SelectedItem as NoteItem)?.Note.Path);
            ActivateNotePath(path);
            return;
        }
        RefreshNotes(selectPath: _session?.RelativePath);
        await ShowDocumentPaneAsync();
    }

    /// <summary>Saved links or file notes changed outside this window
    /// (reconcile): the open one reloads like any vault note
    /// (MacWorkspace.reconcileRefreshedNote; unsaved text is retained
    /// instead), its link bar or file card shows the new fields, and the
    /// counts and the listed collection refresh.</summary>
    private async Task ManagedNotesChangedAsync(VaultLibrary library)
    {
        string? follow = null;
        if (_session is { IsExternal: false } session && ManagedNotes.Contains(session.RelativePath) && session.State != SaveState.Saving)
        {
            var path = session.RelativePath;
            var dirty = session.HasUnsavedChanges || session.DiskChange is not null || session.State is SaveState.Pending or SaveState.Conflict;
            if (library.Find(path) is { } current)
            {
                if (current.Revision != session.Revision)
                {
                    if (dirty)
                    {
                        session.Retain(NoteDiskChange.Modified);
                    }
                    else
                    {
                        await session.ReloadAsync();
                        if (ReferenceEquals(session, _session)) Editor.Reload();
                    }
                    if (ReferenceEquals(session, _session)) UpdateSaveStatus();
                }
                follow = path;
            }
            else if (dirty)
            {
                session.Retain(NoteDiskChange.Missing);
                if (ReferenceEquals(session, _session)) UpdateSaveStatus();
                follow = path;
            }
        }
        if (!ReferenceEquals(library, _library)) return;
        _applyingOutsideChanges = true;
        try
        {
            RefreshSidebar(selectKey: null);
            var index = NoteList.SelectedIndex;
            RefreshNotes(selectPath: follow ?? (NoteList.SelectedItem as NoteItem)?.Note.Path, fallbackIndex: index);
        }
        finally
        {
            _applyingOutsideChanges = false;
        }
        await ShowDocumentPaneAsync();
    }

    /// <summary>Re-checks the open note's linked document after files may
    /// have changed outside Zerus (the vault watcher, its poll, and window
    /// activation, like MacFileHubPane's refresh on app activation).</summary>
    private async Task CheckDocumentPaneAsync()
    {
        if (_documentHost?.Content is FileHubCard card && card.IsLoaded) await card.CheckAsync();
    }

    /// <summary>Shows the open note's linked document or saved link above it
    /// (MacWorkspaceView <c>editorView</c>: a file card for a note with a
    /// linked document, else a link bar for a saved link; none in Trash).</summary>
    private async Task ShowDocumentPaneAsync()
    {
        var host = EnsureDocumentHost();
        if (_session is not { } session || _library is not { } library || session.IsExternal || NoteOperations.IsTrashed(session.RelativePath))
        {
            host.Content = null;
            RelayoutDocumentPane();
            return;
        }
        var path = session.RelativePath;
        var content = session.Document.Serialize();
        if (FileHub.From(content) is { } hub)
        {
            var note = new FileHubNote(path, content, hub);
            if (host.Content is FileHubCard card && card.NotePath == path)
            {
                await card.UpdateAsync(note);
            }
            else
            {
                card = new FileHubCard(NewDocumentPaneHost(library), note);
                host.Content = card;
                await card.LoadAsync();
            }
        }
        else if (SavedLink.From(content) is { } link)
        {
            var saved = new SavedLinkNote(path, content, link);
            if (host.Content is SavedLinkBar bar && bar.NotePath == path) bar.Update(saved);
            else host.Content = new SavedLinkBar(NewDocumentPaneHost(library), saved);
        }
        else
        {
            host.Content = null;
        }
        RelayoutDocumentPane();
    }

    /// <summary>Gives a shown preview room above the note, or all of it when expanded.</summary>
    private void RelayoutDocumentPane()
    {
        if (_documentHost is not { } host) return;
        var (preview, expanded) = host.Content switch
        {
            FileHubCard card => (card.ShowsPreview, card.Expanded),
            SavedLinkBar bar => (bar.ShowsPreview, bar.Expanded),
            _ => (false, false),
        };
        host.Visibility = host.Content is null ? Visibility.Collapsed : Visibility.Visible;
        var document = NotePane.RowDefinitions[3];
        var notes = NotePane.RowDefinitions[4];
        document.Height = preview ? new GridLength(expanded ? 1 : 1.1, GridUnitType.Star) : GridLength.Auto;
        document.MinHeight = preview ? 220 : 0;
        notes.Height = expanded ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        notes.MinHeight = preview && !expanded ? 160 : 0;
        Editor.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Move to Trash / Restore for a note: a saved link goes through
    /// <see cref="SavedLinks"/> so <c>.zerus/links.json</c> follows it.</summary>
    private static Func<string, string, string, string> TrashOperation(ScannedNote note) =>
        SavedLink.From(note.Content) is null
            ? NoteOperations.ToggleTrash
            : (root, path, revision) =>
            {
                var content = VaultFiles.ReadText(LinkUi.Full(root, path));
                if (Metadata.ContentRevision(content) != revision)
                {
                    throw new EditException(EditErrorKind.Conflict, expected: revision, actual: Metadata.ContentRevision(content));
                }
                return NoteOperations.IsTrashed(path) ? SavedLinks.Restore(root, path, content) : SavedLinks.Trash(root, path, content);
            };

    /// <summary>The New button in Links and Files (MacWorkspaceView: New link /
    /// Add document…); false for other collections.</summary>
    private async Task<bool> NewInLinkCollectionAsync()
    {
        if (_library is not { } library || FolderList.SelectedItem is not FolderItem { Kind: CollectionKind.Links or CollectionKind.Files } item) return false;
        string? created;
        if (item.Kind == CollectionKind.Links)
        {
            created = (await SavedLinkBar.CreateAsync(Content.XamlRoot, library.Root))?.Path;
        }
        else
        {
            var mappings = new FileMappings(LinkUi.DeviceDirectory, library.Root);
            created = await FileHubDialog.ShowAsync(Content.XamlRoot, AppWindow.Id, library.Root, mappings, null, null, null, FileStorage.Copy, library.FolderPaths());
        }
        if (created is null || !ReferenceEquals(library, _library)) return true;
        LinkVaultChanged();
        await ShowInLinkViewAsync(item.Kind, created);
        return true;
    }

    private Button? _fileLocationsButton;

    /// <summary>Files' list header: Add document… is the New button; Locations… opens File Locations.</summary>
    private Button FileLocationsButton()
    {
        if (_fileLocationsButton is { } existing) return existing;
        var button = new Button { Content = "Locations…", Padding = new Thickness(8, 3, 8, 4), Visibility = Visibility.Collapsed };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "File locations");
        ToolTipService.SetToolTip(button, "Folders where linked documents live on each device");
        button.Click += async (_, _) =>
        {
            if (_library is not { } library) return;
            await FileLocationsDialog.ShowAsync(Content.XamlRoot, AppWindow.Id, library.Root, new FileMappings(LinkUi.DeviceDirectory, library.Root));
            if (_documentHost?.Content is FileHubCard card) await card.LoadAsync();
        };
        return _fileLocationsButton = button;
    }
}
