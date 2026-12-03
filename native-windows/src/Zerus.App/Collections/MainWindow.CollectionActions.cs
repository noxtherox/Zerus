using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Bulk;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.Bulk;

namespace Zerus.App;

/// <summary>
/// What the Table, Gallery, Kanban and Calendar layouts do to notes
/// (macOS MacCollectionBody, MacBoardInteraction, MacBoardMoves): the
/// selection shared with the note list's bulk actions, editing a property
/// cell, Kanban card moves through the bulk planner (reviewed when several
/// cards move, recorded in <c>.zerus/native-bulk-history.json</c>), and
/// following <c>.zerus/views.json</c> when it changes on disk.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The notes chosen for bulk actions; a single note that is
    /// merely open does not count (the Mac keeps them apart).</summary>
    private HashSet<string> CollectionSelectedPaths() =>
        _bulkSelecting || NoteList.SelectedItems.Count > 1
            ? NoteList.SelectedItems.OfType<NoteItem>().Select(item => item.Note.Path).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

    private void MarkCollectionSelection()
    {
        if (CollectionLayoutShown) _collectionView?.MarkSelection(CollectionSelectedPaths(), _bulkSelecting);
    }

    /// <summary>A layout's check, Ctrl-click or click while selecting.</summary>
    private void ToggleCollectionSelection(string path)
    {
        if (!_bulkSelecting) EnterBulkSelection(Array.Empty<string>());
        if ((NoteList.ItemsSource as BindableItems)?.OfType<NoteItem>().FirstOrDefault(item => item.Note.Path == path) is not { } item) return;
        _bulkRestoring = true;
        if (NoteList.SelectedItems.Contains(item)) NoteList.SelectedItems.Remove(item);
        else NoteList.SelectedItems.Add(item);
        _bulkRestoring = false;
        UpdateBulkBar();
        MarkCollectionSelection();
    }

    /// <summary>Esc in a layout (<c>clearCollectionSelection</c>).</summary>
    private void ClearCollectionSelection()
    {
        ExitBulkSelection();
        MarkCollectionSelection();
    }

    /// <summary>Middle-click or Open in New Tab in a layout: leaves the
    /// collection and opens the note in a new tab.</summary>
    private void OpenCollectionNoteInNewTab(string path)
    {
        if (_session?.RelativePath == path)
        {
            _browsingCollection = false;
            ApplyCollectionVisibility();
            OpenInNewTab(path);
            return;
        }
        _openNextInNewTab = true;
        OpenFromCollection(path);
    }

    private void SelectAllCollection(bool select)
    {
        if (select)
        {
            SelectAllBulk();
        }
        else
        {
            if (!_bulkSelecting) EnterBulkSelection(Array.Empty<string>());
            SelectBulkPaths(Array.Empty<string>());
        }
        MarkCollectionSelection();
    }

    /// <summary>The bulk bar floats over a layout (<c>floatingBulkBar</c>)
    /// and returns to the note list with it.</summary>
    private void PlaceBulkBar(bool overLayout)
    {
        if (_bulkBar is not { } bar) return;
        Panel target = overLayout && _collectionView is { } view ? view.BarHost : ListPane;
        if (target.Children.Contains(bar)) return;
        // Parent can still be null before the first layout pass; remove from both hosts.
        ListPane.Children.Remove(bar);
        _collectionView?.BarHost.Children.Remove(bar);
        Grid.SetRow(bar, ReferenceEquals(target, ListPane) ? 2 : 0);
        target.Children.Add(bar);
    }

    /// <summary>The watcher saw <c>.zerus/views.json</c> (or saved views)
    /// change: show the folder's view as stored there.</summary>
    private void SharedViewsChanged()
    {
        if (_collection is { IsFolder: true } controller && _library?.Root == controller.Root)
        {
            controller.ReloadShared();
        }
    }

    /// <summary><c>editCell</c>: the relation picker for relations, else the
    /// property sheet for this note (written at the revision it was read at).</summary>
    private async Task EditCollectionCellAsync(string path, PropertyDefinition field)
    {
        if (_library is not { } library) return;
        if (!await SaveForBulkAsync("Couldn't edit the property")) return;
        var root = library.Root;
        ScannedNote note;
        List<PropertyDefinition> definitions;
        try
        {
            (note, definitions) = await Task.Run(() => (Vault.ReadNote(root, path), PropertyEditing.Definitions(root, path)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or VaultException or NoteOperationException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't edit the property", error.Message);
            return;
        }
        var definition = definitions.FirstOrDefault(item => item.Name.Equals(field.Name, StringComparison.OrdinalIgnoreCase));
        if ((definition?.Type ?? field.Type) == PropertyType.Relation)
        {
            if (definition is null)
            {
                ShowStatus(InfoBarSeverity.Warning, "Couldn't edit the relation", field.Name + " isn't defined for this note's folder.");
                return;
            }
            await EditRelationAsync(definition.Name, path);
            return;
        }
        var current = PropertyEditing.Fields(definitions, note.Content).FirstOrDefault(item => item.Name.Equals(field.Name, StringComparison.OrdinalIgnoreCase))
            ?? new PropertyField(definition?.Name ?? field.Name, definition, definition?.Type ?? field.Type, null, [], false, false, false);
        await EditPropertyAsync(current, new CollectionNote(note.Path, note.Revision, note.Content));
    }

    /// <summary>A note edited from a layout rather than the open editor.</summary>
    private sealed record CollectionNote(string Path, string Revision, string Content);

    /// <summary><c>setCollectionProperty</c>: refuses Zerus-managed names,
    /// then writes the change at the revision the sheet was opened at.</summary>
    private async Task WriteCollectionPropertyAsync(CollectionNote note, string name, PropertyInput? input, PropertyDefinition? definition)
    {
        try
        {
            if (name.Length == 0 || name.StartsWith("zerus-", StringComparison.OrdinalIgnoreCase))
            {
                throw new NoteOperationException("This property is managed by Zerus.");
            }
            var updated = PropertyEditing.Set(note.Content, name, input, definition);
            if (updated != note.Content)
            {
                await WriteCollectionNoteAsync(note.Path, note.Revision, updated);
            }
        }
        catch (Exception error) when (error is NoteOperationException or EditException or IOException or UnauthorizedAccessException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't update the property", error is EditException
                ? "The note changed. Reopen its property to keep the latest version."
                : error.Message);
        }
    }

    /// <summary>
    /// <c>moveBoardCard</c> / <c>prepareBoardDrop</c>: sets the Group by
    /// property of <paramref name="paths"/> to the column's value with the
    /// bulk planner. One card is written at once; several cards, or any
    /// skipped note, are reviewed first. The change is recorded in
    /// Organization history, and Undo reverses that record.
    /// </summary>
    private async Task MoveCollectionCardsAsync(List<string> paths, PropertyDefinition field, string? target)
    {
        if (_library is not { } library || _collectionView is not { } view) return;
        using var busy = BeginBusy();
        if (!await SaveForBulkAsync("Couldn't move notes")) return;
        var root = library.Root;
        BulkValue? value = target is null ? null : field.Type switch
        {
            PropertyType.Checkbox => BulkValue.FromCheckbox(target == "true"),
            PropertyType.Number => BulkValue.FromNumber(target),
            _ => BulkValue.FromText(target),
        };
        var mutation = new BulkMutation(Properties: new List<BulkPropertyChange> { new(field.Name, value is null ? BulkOperation.Clear : BulkOperation.Set, value) });
        var column = target is null ? "No value" : Collections.CollectionCards.Display(target, field, library.All);
        try
        {
            var plan = await Task.Run(() => BulkSnapshot.Load(root, Vault.Scan(root, (_, _) => { })).Plan(paths, mutation));
            if ((paths.Count > 1 || plan.Issues.Count > 0) && !await ReviewBoardMoveAsync(plan)) return;
            if (!plan.HasChanges) return;
            var known = plan.Snapshot.Records.Select(record => record.Id).ToHashSet();
            var record = await Task.Run(() =>
            {
                BulkActions.Apply(root, plan);
                return BulkSnapshot.Load(root, Vault.Scan(root, (_, _) => { })).Records.FirstOrDefault(item => !known.Contains(item.Id))?.Id;
            });
            await AfterBulkChangeAsync(plan.ChangedNotes, Array.Empty<string>(), null, _bulkSelecting ? BulkPaths() : null);
            var moved = plan.ChangedNotes.Count;
            var title = moved == 1 ? "“" + (library.Find(plan.ChangedNotes[0])?.Title ?? plan.ChangedNotes[0]) + "”" : BulkUi.Plural(moved, "note", "notes");
            var skipped = plan.Issues.Count == 0 ? string.Empty : " " + BulkUi.Plural(plan.Issues.Count, "note was skipped.", "notes were skipped.");
            _collectionView?.Report(plan.Issues.Count == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning, $"Moved {title} to {column}.{skipped}",
                record is { } id ? () => UndoBoardMoveAsync(library, id) : null);
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException or VaultException or System.Text.DecoderFallbackException)
        {
            view.Report(InfoBarSeverity.Error, (paths.Count == 1 ? "Couldn't move the note. It stays in its column. " : "Couldn't move the notes. ") + error.Message, null);
        }
    }

    /// <summary>Reverses a board move's history record (like Undo in Organization history).</summary>
    private async Task UndoBoardMoveAsync(VaultLibrary library, Guid id)
    {
        if (!ReferenceEquals(_library, library) || !await SaveForBulkAsync("Couldn't undo the move")) return;
        var root = library.Root;
        var plan = await Task.Run(() =>
        {
            var undo = BulkSnapshot.Load(root, Vault.Scan(root, (_, _) => { })).Transition(id, undo: true);
            if (undo.HasChanges) BulkActions.Apply(root, undo);
            return undo;
        });
        await AfterBulkChangeAsync(plan.ChangedNotes, Array.Empty<string>(), null, _bulkSelecting ? BulkPaths() : null);
    }

    /// <summary>The board's review (<c>confirmationDialog</c>): the notes
    /// that change and the ones skipped, with Apply changes.</summary>
    private async Task<bool> ReviewBoardMoveAsync(BulkPlan plan)
    {
        var panel = new StackPanel { Spacing = 8, MinWidth = 420 };
        panel.Children.Add(BulkUi.Body(plan.HasChanges ? "Updates these notes:" : "No notes would change."));
        if (plan.ChangedNotes.Count > 0) panel.Children.Add(BulkUi.Caption(string.Join("\n", plan.ChangedNotes), 0.85));
        if (plan.Issues.Count > 0)
        {
            panel.Children.Add(BulkUi.Heading("Skipped"));
            panel.Children.Add(BulkUi.Caption(string.Join("\n", plan.Issues.Select(issue => issue.Path + ": " + issue.Reason)), 0.85));
        }
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = plan.Label,
            Content = BulkUi.Scroll(panel, 360),
            PrimaryButtonText = plan.HasChanges ? "Apply changes" : string.Empty,
            CloseButtonText = plan.HasChanges ? "Cancel" : "Close",
            DefaultButton = plan.HasChanges ? ContentDialogButton.Primary : ContentDialogButton.Close,
            RequestedTheme = (Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private bool _boardHookRan;
    private bool _layoutHookRan;

    /// <summary>UI tests (<c>ZERUS_AUTOMATION=1</c>): <c>ZERUS_TEST_LAYOUT</c>
    /// runs steps on the shown layout, 1.5 s apart: <c>menu:Title</c> opens
    /// that note's context menu, <c>key:A</c> / <c>key:Escape</c> runs Ctrl+A /
    /// Esc, <c>column:From&gt;To</c> drops a Kanban column on another (empty
    /// for No value).</summary>
    private void RunLayoutTestHook()
    {
        if (_layoutHookRan || !App.Automation || Environment.GetEnvironmentVariable("ZERUS_TEST_LAYOUT") is not { Length: > 0 } request) return;
        _layoutHookRan = true;
        var steps = new Queue<string>(request.Split('|', StringSplitOptions.RemoveEmptyEntries));
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1.5);
        timer.Tick += (_, _) =>
        {
            if (!steps.TryDequeue(out var step))
            {
                timer.Stop();
                return;
            }
            var colon = step.IndexOf(':', StringComparison.Ordinal);
            var (kind, value) = colon < 0 ? (step, string.Empty) : (step[..colon], step[(colon + 1)..]);
            switch (kind)
            {
                case "menu":
                    var found = _library?.All.FirstOrDefault(note => note.Title == value);
                    if (found is not null && Collections.CollectionCards.TestMenus.TryGetValue(found.Path, out var show)) show();
                    break;
                case "key":
                    _collectionView?.Command(value == "Escape" ? Windows.System.VirtualKey.Escape : Windows.System.VirtualKey.A);
                    break;
                case "column":
                    var parts = value.Split('>');
                    Collections.CollectionBoardView.TestMoveColumn?.Invoke(parts[0].Length == 0 ? null : parts[0], parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null);
                    break;
            }
        };
        timer.Start();
    }

    /// <summary>UI tests (<c>ZERUS_AUTOMATION=1</c>): <c>ZERUS_TEST_BOARD</c> =
    /// "Alpha,Beta&gt;Doing" selects those cards of the shown Kanban board and
    /// moves them to that column, as the card menu does (flyout menus can't
    /// be opened through UI Automation in a background window).</summary>
    private void RunBoardTestHook(Collections.CollectionData data)
    {
        if (_boardHookRan || !App.Automation || data.Controller.Mode != Core.Collections.ViewMode.Kanban
            || Environment.GetEnvironmentVariable("ZERUS_TEST_BOARD") is not { Length: > 0 } request
            || Core.Collections.CollectionBoard.Field(data.Fields, data.Controller.Layout) is not { } field)
        {
            return;
        }
        _boardHookRan = true;
        var parts = request.Split('>');
        var titles = parts[0].Split(',', StringSplitOptions.RemoveEmptyEntries);
        var target = parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, async () =>
        {
            foreach (var note in data.Notes.Where(note => titles.Contains(note.Title)))
            {
                ToggleCollectionSelection(note.Path);
            }
            var first = data.Notes.First(note => note.Title == titles[0]).Path;
            await MoveCollectionCardsAsync(data.Selection(first, data.Notes), field, target);
        });
    }
}
