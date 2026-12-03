using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Zerus.App.Bulk;
using Zerus.App.Editor;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.Bulk;

namespace Zerus.App;

/// <summary>
/// Selection mode and bulk actions in the note list (macOS
/// MacWorkspaceView bulkBar/floatingBulkBar, MacBulkViews, MacNoteMovesView):
/// Select (or Ctrl/Shift-click several notes), Select all, Done/Esc, and Pin,
/// Unpin, Archive, Unarchive, Move to folder…, Edit properties… and
/// Organization history…. Changes go through <see cref="BulkActions"/> and
/// <see cref="NoteMoveBatch"/>, which record Undo/Redo receipts in the
/// Apple formats.
/// </summary>
public sealed partial class MainWindow
{
    private bool _bulkSelecting;
    private bool _bulkRestoring;
    private Grid? _bulkBar;
    private readonly TextBlock _bulkCount = new() { VerticalAlignment = VerticalAlignment.Center, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] };
    private readonly HyperlinkButton _bulkSelectAll = new() { Padding = new Thickness(6, 2, 6, 2) };
    private Button? _selectButton;

    private void InitializeBulk()
    {
        NoteList.SelectionMode = ListViewSelectionMode.Extended;
        // "Select" next to New note in the list header (MacWorkspaceView selectButton).
        if (ListPane.Children.OfType<Grid>().FirstOrDefault() is { } header)
        {
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _selectButton = new Button
            {
                Padding = new Thickness(9, 7, 9, 7),
                Content = new FontIcon { Glyph = "", FontSize = 16 },
            };
            ToolTipService.SetToolTip(_selectButton, "Select notes for bulk actions");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_selectButton, "Select");
            _selectButton.Click += (_, _) =>
            {
                if (_bulkSelecting) ExitBulkSelection();
                else EnterBulkSelection();
            };
            Grid.SetColumn(_selectButton, header.ColumnDefinitions.Count - 1);
            header.Children.Add(_selectButton);
        }

        _bulkSelectAll.Click += (_, _) => SelectAllBulk();
        var close = new Button { Padding = new Thickness(8, 4, 8, 4), Content = "Done" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, "Done selecting");
        ToolTipService.SetToolTip(close, "Leave selection mode (Esc)");
        close.Click += (_, _) => ExitBulkSelection();
        var top = new Grid { ColumnSpacing = 6 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(_bulkCount);
        Grid.SetColumn(_bulkSelectAll, 1);
        top.Children.Add(_bulkSelectAll);
        Grid.SetColumn(close, 2);
        top.Children.Add(close);

        Button Action(string text, string name, Func<Task> action)
        {
            var button = new Button { Content = text, Padding = new Thickness(10, 4, 10, 5) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
            button.Click += async (_, _) => await action();
            return button;
        }
        var more = new MenuFlyout();
        void Item(string text, string glyph, Func<Task> action)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += async (_, _) => await action();
            more.Items.Add(item);
        }
        Item("Pin", "", () => BulkFlagAsync(pinned: true, archived: null));
        Item("Unpin", "", () => BulkFlagAsync(pinned: false, archived: null));
        Item("Archive", "", () => BulkFlagAsync(pinned: null, archived: true));
        Item("Unarchive", "", () => BulkFlagAsync(pinned: null, archived: false));
        more.Items.Add(new MenuFlyoutSeparator());
        Item("Organization history…", "", () =>
        {
            ShowOrganizationHistory();
            return Task.CompletedTask;
        });
        var moreButton = new DropDownButton { Content = "More", Flyout = more, Padding = new Thickness(10, 4, 10, 5) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(moreButton, "More bulk actions");
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        actions.Children.Add(Action("Properties…", "Edit properties", EditBulkPropertiesAsync));
        actions.Children.Add(Action("Move…", "Move to folder", MoveBulkAsync));
        actions.Children.Add(moreButton);

        _bulkBar = new Grid
        {
            RowSpacing = 6,
            Padding = new Thickness(12, 8, 12, 10),
            Margin = new Thickness(4, 0, 4, 12),
            CornerRadius = new CornerRadius(10),
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AcrylicInAppFillColorDefaultBrush"],
            BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Shadow = new Microsoft.UI.Xaml.Media.ThemeShadow(),
            Translation = new System.Numerics.Vector3(0, 0, 16),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_bulkBar, "Bulk actions");
        _bulkBar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _bulkBar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _bulkBar.Children.Add(top);
        Grid.SetRow(actions, 1);
        _bulkBar.Children.Add(actions);
        Grid.SetRow(_bulkBar, 2);
        ListPane.Children.Add(_bulkBar);

        // New note… (MacNewNoteSheet): the New note button's context menu and Ctrl+Alt+N.
        var sheet = new MenuFlyoutItem { Text = "New Note…", Icon = new FontIcon { Glyph = "" }, KeyboardAcceleratorTextOverride = "Ctrl+Alt+N" };
        sheet.Click += async (_, _) => await NewNoteSheetAsync();
        var newMenu = new MenuFlyout();
        newMenu.Items.Add(sheet);
        NewNoteButton.ContextFlyout = newMenu;
        ToolTipService.SetToolTip(NewNoteButton, "New note (Ctrl+N) · right-click or Ctrl+Alt+N to choose a folder");
        if (Content is UIElement content)
        {
            var accelerator = new KeyboardAccelerator { Modifiers = Windows.System.VirtualKeyModifiers.Control | Windows.System.VirtualKeyModifiers.Menu, Key = Windows.System.VirtualKey.N };
            accelerator.Invoked += async (_, args) =>
            {
                args.Handled = true;
                await NewNoteSheetAsync();
            };
            content.KeyboardAccelerators.Add(accelerator);
        }
        Activated += (_, _) =>
        {
            SettingsWindow.CurrentNotePath = () => _session?.RelativePath;
            // Vault panes follow the active window, not only the one whose gear was clicked.
            SettingsWindow.Vault = () => _library is { } library ? (library.Root, library.FolderPaths()) : null;
        };

        NoteList.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape && (_bulkSelecting || NoteList.SelectedItems.Count > 1))
            {
                e.Handled = true;
                ExitBulkSelection();
            }
        };
    }

    /// <summary>Runs first in <c>NoteList_SelectionChanged</c>: true when the
    /// change belongs to a bulk selection, so no note is opened.</summary>
    private bool BulkSelectionChanged()
    {
        var count = NoteList.SelectedItems.Count;
        UpdateBulkBar();
        return _bulkRestoring || _bulkSelecting || count > 1;
    }

    private List<string> BulkPaths() => NoteList.SelectedItems.OfType<NoteItem>().Select(item => item.Note.Path).ToList();

    private void UpdateBulkBar()
    {
        if (_bulkBar is null) return;
        var count = NoteList.SelectedItems.Count;
        var total = (NoteList.ItemsSource as BindableItems)?.Count ?? 0;
        _bulkBar.Visibility = _bulkSelecting || count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _bulkCount.Text = string.Create(CultureInfo.CurrentCulture, $"{count} selected");
        _bulkSelectAll.Content = string.Create(CultureInfo.CurrentCulture, $"Select all {total}");
        _bulkSelectAll.Visibility = count < total ? Visibility.Visible : Visibility.Collapsed;
        if (_selectButton is not null)
        {
            _selectButton.Content = _bulkSelecting ? "Done" : new FontIcon { Glyph = "", FontSize = 16 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_selectButton, _bulkSelecting ? "Done selecting" : "Select");
        }
    }

    /// <summary>Select: checkboxes on every row; clicks toggle notes instead of opening them.</summary>
    private void EnterBulkSelection(IEnumerable<string>? select = null)
    {
        var keep = select?.ToList() ?? BulkPaths();
        _bulkSelecting = true;
        _bulkRestoring = true;
        NoteList.SelectionMode = ListViewSelectionMode.Multiple;
        _bulkRestoring = false;
        SelectBulkPaths(keep);
        UpdateBulkBar();
    }

    /// <summary>Done / Esc: back to single selection on the open note.</summary>
    private void ExitBulkSelection()
    {
        _bulkRestoring = true;
        _bulkSelecting = false;
        NoteList.SelectionMode = ListViewSelectionMode.Extended;
        NoteList.SelectedItems.Clear();
        if (_session?.RelativePath is { } open && (NoteList.ItemsSource as BindableItems)?.OfType<NoteItem>().FirstOrDefault(item => item.Note.Path == open) is { } match)
        {
            NoteList.SelectedItem = match;
        }
        _bulkRestoring = false;
        UpdateBulkBar();
    }

    private void SelectAllBulk()
    {
        if (!_bulkSelecting)
        {
            EnterBulkSelection();
        }
        _bulkRestoring = true;
        NoteList.SelectAll();
        _bulkRestoring = false;
        UpdateBulkBar();
    }

    private void SelectBulkPaths(IReadOnlyCollection<string> paths)
    {
        _bulkRestoring = true;
        NoteList.SelectedItems.Clear();
        if (NoteList.ItemsSource is BindableItems items)
        {
            foreach (var item in items.OfType<NoteItem>().Where(item => paths.Contains(item.Note.Path)))
            {
                NoteList.SelectedItems.Add(item);
            }
        }
        _bulkRestoring = false;
        UpdateBulkBar();
    }

    /// <summary>Saves the open note; false (with a message) when it can't be saved.</summary>
    private async Task<bool> SaveForBulkAsync(string failure)
    {
        if (_session is { } session)
        {
            await session.SaveAsync();
            if (session.State is SaveState.Conflict or SaveState.Failed)
            {
                ShowStatus(InfoBarSeverity.Error, failure, "Save or reload your changes first. " + session.LastError);
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Refreshes the library after a bulk change: <paramref name="removed"/>
    /// paths leave it, <paramref name="changed"/> are re-read, tabs follow
    /// <paramref name="mapping"/>, and the open note reloads or follows its move.
    /// </summary>
    internal async Task AfterBulkChangeAsync(IEnumerable<string> changed, IEnumerable<string> removed, IReadOnlyDictionary<string, string>? mapping, IReadOnlyCollection<string>? keepSelected)
    {
        if (_library is not { } library) return;
        foreach (var path in removed)
        {
            library.Remove(path);
        }
        foreach (var path in changed.Where(path => path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.Ordinal))
        {
            try
            {
                library.Replace(await Task.Run(() => Vault.ReadNote(library.Root, path)));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or VaultException or System.Text.DecoderFallbackException)
            {
                library.Remove(path);
            }
        }
        InvalidateSearch();
        foreach (var (from, to) in mapping ?? new Dictionary<string, string>())
        {
            RetargetTab(from, to);
        }
        var open = _session?.RelativePath;
        string? reopen = null;
        if (open is not null && mapping?.TryGetValue(open, out var moved) == true)
        {
            reopen = moved;
            await CloseSessionAsync();
        }
        else if (open is not null && _session is { } session && changed.Contains(open))
        {
            await session.ReloadAsync();
            Editor.Reload();
            UpdateSaveStatus();
            RefreshInspector();
        }
        RefreshSidebar(selectKey: null);
        if (_bulkSelecting && keepSelected is not null)
        {
            _bulkRestoring = true;
            RefreshNotes(selectPath: null);
            _bulkRestoring = false;
            SelectBulkPaths(keepSelected.Select(path => mapping?.GetValueOrDefault(path) ?? path).ToList());
            if (reopen is not null) await ShowNoteAsync(library.Find(reopen));
        }
        else
        {
            if (reopen is not null) _reopenSelected = true;
            RefreshNotes(selectPath: reopen ?? open, fallbackIndex: NoteList.SelectedIndex);
        }
    }

    // ---- Pin / Archive (MacWorkspace.flag) ----

    private async Task BulkFlagAsync(bool? pinned, bool? archived)
    {
        if (_library is not { } library) return;
        var paths = BulkPaths();
        if (paths.Count == 0)
        {
            ShowStatus(InfoBarSeverity.Informational, "Select notes first", "Click notes to select them, or use Select all.");
            return;
        }
        var mutation = new BulkMutation(pinned, archived);
        using var busy = BeginBusy();
        if (!await SaveForBulkAsync("Couldn't " + mutation.Label.ToLowerInvariant())) return;
        try
        {
            var plan = await Task.Run(() =>
            {
                var snapshot = BulkSnapshot.Load(library.Root, Vault.Scan(library.Root, (_, _) => { }));
                var prepared = snapshot.Plan(paths, mutation);
                if (prepared.HasChanges) BulkActions.Apply(library.Root, prepared);
                return prepared;
            });
            await AfterBulkChangeAsync(plan.ChangedNotes, Array.Empty<string>(), null, paths);
            var changed = plan.ChangedNotes.Count;
            var skipped = string.Join("\n", plan.Issues.Select(issue => issue.Path + ": " + issue.Reason));
            ShowStatus(plan.Issues.Count == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning, mutation.Label,
                BulkUi.Plural(changed, "note updated.", "notes updated.") + (changed > 0 ? " Undo it in Organization history." : string.Empty) + (skipped.Length > 0 ? "\nSkipped:\n" + skipped : string.Empty));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or VaultException or System.Text.DecoderFallbackException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't " + mutation.Label.ToLowerInvariant(), error.Message);
        }
    }

    // ---- Edit properties… (MacBulkEditor) ----

    private async Task EditBulkPropertiesAsync()
    {
        if (_library is not { } library) return;
        var paths = BulkPaths();
        using var busy = BeginBusy();
        if (paths.Count == 0 || !await SaveForBulkAsync("Couldn't edit properties")) return;
        var plan = await BulkPropertiesDialog.ShowAsync(Content.XamlRoot, library, paths);
        if (plan is not null)
        {
            await AfterBulkChangeAsync(plan.ChangedNotes, Array.Empty<string>(), null, paths);
            ShowStatus(plan.Issues.Count == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning, "Properties updated",
                BulkUi.Plural(plan.ChangedNotes.Count, "note updated.", "notes updated.") + (plan.Issues.Count > 0 ? " " + BulkUi.Plural(plan.Issues.Count, "note skipped.", "notes skipped.") : string.Empty));
        }
    }

    // ---- Move to folder… (MacNoteMovesView) ----

    private async Task MoveBulkAsync()
    {
        if (_library is not { } library) return;
        var paths = BulkPaths();
        using var busy = BeginBusy();
        if (paths.Count == 0 || !await SaveForBulkAsync("Couldn't move notes")) return;
        await NoteMovesDialog.ShowAsync(this, Content.XamlRoot, library, paths);
    }

    /// <summary>After moves were applied (or undone/redone) elsewhere.</summary>
    internal Task AfterMovesAsync(IReadOnlyDictionary<string, string> mapping, IEnumerable<string> changed, IReadOnlyCollection<string>? keepSelected) =>
        AfterBulkChangeAsync(changed, mapping.Keys, mapping, keepSelected);

    internal void OpenFolderCollection(string folder)
    {
        RefreshSidebar(folder.Length == 0 ? "All" : "folder:" + folder);
        RefreshNotes();
    }

    // ---- New note… (MacNewNoteSheet) ----

    private async Task NewNoteSheetAsync()
    {
        if (_library is not { } library) return;
        var browsed = FolderList.SelectedItem is FolderItem { Kind: CollectionKind.Folder, Path: { } path } ? path : null;
        var defaultFolder = NoteOperations.DefaultNoteFolder(library.Root);
        var choice = await NewNoteDialog.ShowAsync(Content.XamlRoot, library.FolderPaths(), browsed ?? defaultFolder, defaultFolder);
        if (choice is not { } chosen || !ReferenceEquals(_library, library)) return;
        if (!await SaveForBulkAsync("Couldn't create a note")) return;
        try
        {
            var created = await Task.Run(() => NoteOperations.CreateNote(library.Root, chosen.Folder, chosen.Title));
            library.Replace(Vault.ReadNote(library.Root, created));
            if (_bulkSelecting) ExitBulkSelection();
            var folder = created.Contains('/', StringComparison.Ordinal) ? created[..created.LastIndexOf('/')] : string.Empty;
            RefreshSidebar(folder.Length == 0 ? "All" : "folder:" + folder);
            SearchBox.Text = string.Empty;
            await SelectAndOpenAsync(created);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't create a note", error.Message);
        }
    }

    // ---- Organization history (MacBulkHistoryView) ----

    private OrganizationHistoryWindow? _organizationHistory;

    private void ShowOrganizationHistory()
    {
        if (_library is not { } library) return;
        _organizationHistory?.Close();
        _organizationHistory = new OrganizationHistoryWindow(library.Root, async (changed, removed, mapping) =>
        {
            if (!ReferenceEquals(_library, library)) return;
            await AfterBulkChangeAsync(changed, removed, mapping, _bulkSelecting ? BulkPaths() : null);
        }, SaveForBulkAsync);
        _organizationHistory.Closed += (_, _) => _organizationHistory = null;
        if (App.Automation) _organizationHistory.AppWindow.Show(activateWindow: false);
        else _organizationHistory.Activate();
    }

    private Recovery.NoteRecoveryWindow? _noteRecovery;

    /// <summary>Note Recovery Drafts… (vault menu): the drafts kept on this PC for the open vault.</summary>
    private void ShowNoteRecovery()
    {
        if (_library is not { } library) return;
        if (_noteRecovery is { } open)
        {
            open.Activate();
            return;
        }
        _noteRecovery = new Recovery.NoteRecoveryWindow(library.Root);
        _noteRecovery.Closed += (_, _) => _noteRecovery = null;
        if (App.Automation) _noteRecovery.AppWindow.Show(activateWindow: false);
        else _noteRecovery.Activate();
        if (App.Automation && Environment.GetEnvironmentVariable("ZERUS_TEST_RECOVERY_EXPORT") is { Length: > 0 } target)
        {
            _ = _noteRecovery.ExportFirstAsync(target);
        }
    }

    /// <summary>Test hook (UI automation only): ZERUS_TEST_BULK=select
    /// enters selection mode with every note selected; =history opens
    /// Organization history; =recovery opens Note recovery drafts;
    /// =folder:&lt;path&gt; opens the folder rename review; =newnote the New
    /// note sheet; =revisions Deleted Revisions; =settings:&lt;page&gt; a settings page.</summary>
    private async Task PasteForTestAsync()
    {
        for (var wait = 0; wait < 50 && _session is null; wait++) await Task.Delay(200);
        await Editor.PasteAtEndForTestAsync();
    }

    private async Task ImagesForTestAsync()
    {
        for (var wait = 0; wait < 50 && _session is null; wait++) await Task.Delay(200);
        if (_library is not { } library || _session is not { } session) return;
        new ImagesWindow(library.Root, session.RelativePath, () => Task.CompletedTask).AppWindow.Show(activateWindow: false);
    }

    private void RunBulkTestHook()
    {
        switch (App.Automation ? Environment.GetEnvironmentVariable("ZERUS_TEST_BULK") : null)
        {
            case "select":
                SelectAllBulk();
                break;
            case "history":
                ShowOrganizationHistory();
                break;
            case "recovery":
                ShowNoteRecovery();
                break;
            case "paste":
                _ = PasteForTestAsync();
                break;
            case "images":
                _ = ImagesForTestAsync();
                break;
            case "newnote":
                _ = NewNoteSheetAsync();
                break;
            case "revisions":
                _ = ShowDeletedRevisionsAsync();
                break;
            case { } value when value.StartsWith("settings:", StringComparison.Ordinal):
                SettingsWindow.Vault = () => _library is { } library ? (library.Root, library.FolderPaths()) : null;
                SettingsWindow.CurrentNotePath = () => _session?.RelativePath;
                SettingsWindow.ShowSinglePage(value["settings:".Length..]);
                break;
            case { } value when value.StartsWith("folder:", StringComparison.Ordinal):
                _ = RenameFolderAsync(value["folder:".Length..]);
                break;
        }
    }
}
