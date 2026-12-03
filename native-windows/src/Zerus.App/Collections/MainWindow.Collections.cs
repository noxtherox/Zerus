using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Collections;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.Collections;
using Zerus.Core.History;

namespace Zerus.App;

/// <summary>Collection sort &amp; filter, layouts and saved views
/// (macOS MacFilterPanel, MacCollectionViews, MacSavedViewsMenu).</summary>
public sealed partial class MainWindow
{
    private CollectionController? _collection;
    private CollectionToolbar? _listToolbar;
    private CollectionView? _collectionView;

    /// <summary>False while a note opened from a Table/Gallery/Kanban/Calendar
    /// layout is shown in the list and editor (<c>browsingCollection</c>).</summary>
    private bool _browsingCollection = true;

    /// <summary>The selected collection's filters, loading its stored view
    /// when the collection (or vault) changed. Null for Tasks.</summary>
    private CollectionFilters? CollectionFiltersForList()
    {
        if (_library is not { } library || FolderList.SelectedItem is FolderItem { Kind: CollectionKind.Tasks })
        {
            return null;
        }
        var item = FolderList.SelectedItem as FolderItem;
        if (_collection is null || _collection.Root != library.Root)
        {
            _collection = new CollectionController(library.Root);
            _collection.Changed += (_, _) => CollectionChanged();
            _collection.Failed += (_, failure) => ShowStatus(InfoBarSeverity.Error, failure.Title, failure.Message);
        }
        var key = item is { Kind: CollectionKind.Folder, Path: { } path } ? "folder:" + path : "view:" + (item?.Kind ?? CollectionKind.All);
        if (_collection.Key != key || _listToolbar is null)
        {
            _collection.Load(item);
            _browsingCollection = true;
            _listToolbar = new CollectionToolbar(_collection, CollectionScope, compact: true)
            {
                SubtypesHidden = SubtypesHiddenFor,
                HideSubtypes = HideSubtypesFor,
            };
            _listToolbar.Rebuild();
            _listToolbar.ModeChosen += (_, mode) => ChooseCollectionMode(mode);
            CollectionToolbarHost.Content = ListHeader(_listToolbar);
        }
        UpdateEmptyTrash(item);
        return _collection.Filters;
    }

    /// <summary>The collection's notes before filters (for the filter choices).</summary>
    private IReadOnlyList<ScannedNote> CollectionScope() =>
        _library?.Collection(FolderList.SelectedItem as FolderItem, string.Empty, new CollectionFilters(CollectionController.Preferred) { IncludeArchived = true }) ?? [];

    /// <summary>Settings › Default sort changed from <paramref name="previous"/>
    /// (<c>MacWorkspace.adoptPreferredSort</c>): every open window's smart
    /// collection that showed the old default takes the new one. Call before
    /// <see cref="AppSettings.Apply"/>, whose Changed event refreshes the lists.</summary>
    internal static void AdoptPreferredSort(string previous)
    {
        var old = CollectionFilters.Preferred(previous);
        var next = CollectionController.Preferred;
        if (old == next) return;
        CollectionPrefs.AdoptPreferredSort(old);
        foreach (var window in App.OpenWindows.OfType<MainWindow>())
        {
            if (window._collection?.AdoptPreferredSort(old, next) == true)
            {
                window._listToolbar?.Rebuild();
            }
        }
    }

    private void CollectionChanged()
    {
        _listToolbar?.Rebuild();
        RefreshNotes(selectPath: (NoteList.SelectedItem as NoteItem)?.Note.Path);
    }

    private void ChooseCollectionMode(ViewMode mode)
    {
        if (_collection is null) return;
        _browsingCollection = mode != ViewMode.List;
        if (mode == _collection.Mode)
        {
            CollectionChanged();
        }
        else
        {
            _collection.SetMode(mode);
        }
    }

    /// <summary>A layout replaces the list for folders and smart collections
    /// (All notes, Pinned, Archive, Trash) alike.</summary>
    private bool CollectionLayoutShown =>
        _collection is { Mode: not ViewMode.List } && _browsingCollection
        && FolderList.SelectedItem is FolderItem { IsStandalone: false };

    /// <summary>Shows the layout instead of the list and editor (like Tasks),
    /// or puts the list and editor back.</summary>
    private void ApplyCollectionVisibility()
    {
        if (FolderList.SelectedItem is FolderItem { IsStandalone: true })
        {
            CollectionHost.Visibility = Visibility.Collapsed;
            return;
        }
        var show = CollectionLayoutShown;
        if (show) EnsureCollectionView();
        PlaceBulkBar(show);
        CollectionHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ListPane.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        EditorPane.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        if (show) InspectorPane.Visibility = Visibility.Collapsed;
        else if (InspectorButton.IsChecked == true) InspectorPane.Visibility = Visibility.Visible;
    }

    /// <summary>Called after the note list is refilled.</summary>
    private void RenderCollection()
    {
        ApplyCollectionVisibility();
        if (!CollectionLayoutShown || _collection is not { } controller || _library is not { } library)
        {
            return;
        }
        var view = EnsureCollectionView();
        var notes = NoteList.ItemsSource is BindableItems items ? items.OfType<NoteItem>().Select(item => item.Note).ToList() : [];
        CollectionSchema schema;
        try
        {
            schema = CollectionSchema.Load(library.Root);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            schema = CollectionSchema.FromBytes(null);
        }
        var data = new CollectionData
        {
            Controller = controller,
            Notes = notes,
            Vault = library.All,
            Schema = schema,
            Fields = CollectionValues.Fields(notes, schema, controller.Folder),
            Open = OpenFromCollection,
            Write = WriteCollectionNoteAsync,
            Report = (severity, message, undo) => view.Report(severity, message, undo),
            Selected = CollectionSelectedPaths,
            Selecting = () => _bulkSelecting,
            Toggle = ToggleCollectionSelection,
            SelectAll = SelectAllCollection,
            ClearSelection = ClearCollectionSelection,
            OpenInNewTab = OpenCollectionNoteInNewTab,
            NoteMenu = note => NoteMenu(note, OpenCollectionNoteInNewTab),
            EditCell = EditCollectionCellAsync,
            MoveCards = MoveCollectionCardsAsync,
            Mark = view.Mark,
            Watch = view.Watch,
        };
        view.SetQuery(SearchBox.Text);
        view.Render(data, (FolderList.SelectedItem as FolderItem)?.Label ?? string.Empty, CollectionScope);
        RunBoardTestHook(data);
        RunLayoutTestHook();
    }

    private CollectionView EnsureCollectionView()
    {
        if (_collectionView is null)
        {
            _collectionView = new CollectionView
            {
                SubtypesHidden = SubtypesHiddenFor,
                HideSubtypes = HideSubtypesFor,
                HeaderAccessory = () => (FolderList.SelectedItem as FolderItem)?.Kind == CollectionKind.Trash ? NewEmptyTrashButton() : null,
            };
            _collectionView.ModeChosen += (_, mode) => ChooseCollectionMode(mode);
            _collectionView.QueryTyped += (_, query) =>
            {
                SearchBox.Text = query.Text;
                QueryTyped(query.Text, query.Submitted);
            };
            _collectionView.SelectClicked += (_, _) =>
            {
                if (_bulkSelecting) ExitBulkSelection();
                else EnterBulkSelection(Array.Empty<string>());
                MarkCollectionSelection();
            };
            CollectionHost.Content = _collectionView;
            NoteList.SelectionChanged += (_, _) => MarkCollectionSelection();
        }
        return _collectionView;
    }

    /// <summary>Opens a note from a layout in the list and editor.</summary>
    private void OpenFromCollection(string path)
    {
        _browsingCollection = false;
        ApplyCollectionVisibility();
        if (NoteList.ItemsSource is BindableItems items && items.OfType<NoteItem>().FirstOrDefault(item => item.Note.Path == path) is { } match)
        {
            if (NoteList.SelectedItem == match && _session?.RelativePath == path)
            {
                return;
            }
            NoteList.SelectedItem = null;
            NoteList.SelectedItem = match;
            NoteList.ScrollIntoView(match);
        }
        else
        {
            ActivateNotePath(path);
        }
    }

    /// <summary>Writes a note changed by a layout (a Kanban move or its
    /// Undo) at the revision it was read at, recording history.</summary>
    private async Task WriteCollectionNoteAsync(string path, string revision, string content)
    {
        if (_library is not { } library) return;
        if (_session is { } open && open.RelativePath == path)
        {
            await open.SaveAsync();
        }
        var root = library.Root;
        await Task.Run(() => NoteHistory.SaveNote(root, path, content, revision));
        var saved = Vault.ReadNote(root, path);
        library.Replace(saved);
        InvalidateSearch();
        if (_session is { } session && session.RelativePath == path && !session.HasUnsavedChanges)
        {
            await session.ReloadAsync();
            Editor.Reload();
            UpdateSaveStatus();
        }
        RefreshNotes(selectPath: (NoteList.SelectedItem as NoteItem)?.Note.Path);
    }

    /// <summary>UI tests: open a collection (ZERUS_TEST_COLLECTION, a
    /// vault-relative folder, or "view:All"/"view:Pinned"/…) before the first
    /// layout pass, optionally switching its layout (ZERUS_TEST_MODE, e.g.
    /// "Table": menus can't be opened through UI Automation in a background window).</summary>
    private void SelectTestCollection()
    {
        if (!App.Automation || Environment.GetEnvironmentVariable("ZERUS_TEST_COLLECTION") is not { Length: > 0 } folder)
        {
            return;
        }
        RefreshSidebar(folder.StartsWith("view:", StringComparison.Ordinal) ? folder[5..] : "folder:" + folder);
        RefreshNotes();
        if (Environment.GetEnvironmentVariable("ZERUS_TEST_MODE") is { Length: > 0 } mode
            && CollectionController.Modes.Where(item => CollectionController.ModeLabel(item) == mode).ToList() is [var chosen])
        {
            ChooseCollectionMode(chosen);
        }
    }
}
