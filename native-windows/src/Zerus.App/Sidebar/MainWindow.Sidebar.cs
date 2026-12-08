using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Models;
using Zerus.App.Sidebar;
using Zerus.Core;

namespace Zerus.App;

/// <summary>
/// Sidebar preferences (macOS MacWorkspaceView sidebar): folder order (Move
/// up/down, drag to reorder), Keep folder open, Hide subtype notes, Change
/// icon…, and hiding the shortcut rows. Order, kept folders and subtype
/// hiding are device-local per vault (<see cref="SidebarState"/>).
/// </summary>
public sealed partial class MainWindow
{
    private SidebarState? _sidebarState;
    private string? _draggedFolder;

    private void InitializeSidebar()
    {
        FolderList.CanDragItems = true;
        FolderList.AllowDrop = true;
        FolderList.DragItemsStarting += FolderList_DragItemsStarting;
        FolderList.DragOver += FolderList_DragOver;
        FolderList.Drop += FolderList_Drop;
        FolderList.DragItemsCompleted += (_, _) => _draggedFolder = null;
        FolderList.ContainerContentChanging += FolderList_ContainerContentChanging;
        // A selector is used only while ItemTemplate is unset.
        FolderList.ItemTemplateSelector = new SidebarTemplateSelector(FolderList.ItemTemplate, (DataTemplate)FolderList.Resources["SidebarDividerTemplate"]);
        FolderList.ItemTemplate = null;
        SidebarState.Changed += OnSidebarStateChanged;
        Closed += (_, _) => SidebarState.Changed -= OnSidebarStateChanged;
        // The Search button's right-click menu (MacWorkspaceView: sidebarItemsMenu(hiding: .search)).
        var searchMenu = new MenuFlyout();
        searchMenu.Opening += (_, _) =>
        {
            searchMenu.Items.Clear();
            AddSidebarItemsMenu(searchMenu, SidebarItems.Search);
        };
        SidebarSearchButton.ContextFlyout = searchMenu;
    }

    /// <summary>Makes divider rows short and inert (no hover, selection, focus
    /// or drag). Containers are recycled, so other rows get the defaults back.</summary>
    private static void FolderList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        var container = args.ItemContainer;
        var divider = args.Item is SidebarDivider;
        container.IsEnabled = !divider;
        container.IsHitTestVisible = !divider;
        container.IsTabStop = !divider;
        if (divider)
        {
            container.MinHeight = 0;
            container.Height = 13;
        }
        else
        {
            container.ClearValue(FrameworkElement.MinHeightProperty);
            container.ClearValue(FrameworkElement.HeightProperty);
        }
    }

    private void OnSidebarStateChanged(object? sender, string root)
    {
        if (_library is { } library && string.Equals(library.Root, root, StringComparison.OrdinalIgnoreCase))
        {
            RefreshSidebar(selectKey: null);
            RefreshNotes(selectPath: (NoteList.SelectedItem as NoteItem)?.Note.Path);
        }
    }

    /// <summary>Copies this PC's sidebar preferences into the library before
    /// the sidebar is rebuilt (called from <c>RefreshSidebar</c>).</summary>
    private void ApplySidebarPreferences(VaultLibrary library)
    {
        _sidebarState = SidebarState.For(library.Root);
        library.FolderOrder = _sidebarState.FolderOrder;
        library.KeptFolders = _sidebarState.KeptFolders.ToHashSet(StringComparer.Ordinal);
        library.HideSubtypes = _sidebarState.HideSubtypes.ToHashSet(StringComparer.Ordinal);
        library.HiddenShortcuts = SidebarItems.HiddenKinds(AppSettings.Current.HiddenSidebarItems);
        SidebarSearchButton.Visibility = SidebarItems.Hidden(AppSettings.Current.HiddenSidebarItems).Contains(SidebarItems.Search) ? Visibility.Collapsed : Visibility.Visible;
        ApplyWorkspaceLayout();
        RestoreVaultInspector(library.Root);
    }

    private void SaveSidebarState()
    {
        if (_library is { } library && _sidebarState is { } state)
        {
            state.Save(library.Root);
        }
    }

    private FolderOrdering CurrentOrdering() =>
        new(_library?.FolderPaths() ?? [], _sidebarState?.FolderOrder ?? []);

    /// <summary>Items added to a folder's context menu (MacWorkspaceView.folderRow).</summary>
    private void AddFolderSidebarItems(MenuFlyout menu, string folder)
    {
        var neighbors = CurrentOrdering().Neighbors(folder);
        var state = _sidebarState;
        menu.Items.Add(new MenuFlyoutSeparator());
        var icon = new MenuFlyoutItem { Text = "Change Icon…", Icon = new FontIcon { Glyph = "" } };
        icon.Click += async (_, _) => await ChangeFolderIconAsync(folder);
        menu.Items.Add(icon);
        var properties = new MenuFlyoutItem { Text = "Folder Properties…", Icon = new FontIcon { Glyph = "" } };
        properties.Click += (_, _) => ShowFolderProperties(folder);
        menu.Items.Add(properties);
        var up = new MenuFlyoutItem { Text = "Move Up", Icon = new FontIcon { Glyph = "" }, IsEnabled = neighbors.Previous is not null };
        up.Click += (_, _) => MoveFolderInSidebar(folder, neighbors.Previous, before: true);
        menu.Items.Add(up);
        var down = new MenuFlyoutItem { Text = "Move Down", Icon = new FontIcon { Glyph = "" }, IsEnabled = neighbors.Next is not null };
        down.Click += (_, _) => MoveFolderInSidebar(folder, neighbors.Next, before: false);
        menu.Items.Add(down);
        var kept = state?.KeptFolders.Contains(folder) == true;
        var keep = new MenuFlyoutItem { Text = kept ? "Stop Keeping Folder Open" : "Keep Folder Open", Icon = new FontIcon { Glyph = kept ? "" : "" } };
        keep.Click += (_, _) => KeepFolderOpen(folder);
        menu.Items.Add(keep);
        var subtypes = new ToggleMenuFlyoutItem { Text = "Hide Subtype Notes", IsChecked = state?.HideSubtypes.Contains(folder) == true };
        subtypes.Click += (_, _) => HideSubtypesFor(folder, subtypes.IsChecked);
        menu.Items.Add(subtypes);
    }

    /// <summary>Right-click menu for the shortcut rows: hide this one, or
    /// choose which shortcuts are shown (All notes cannot be hidden).</summary>
    private static void AddShortcutItems(MenuFlyout menu, FolderItem item) => AddSidebarItemsMenu(menu, SidebarItems.NameOf(item.Kind));

    /// <summary>MacWorkspaceView.sidebarItemsMenu: "Hide <paramref name="name"/>
    /// from Sidebar" (when given) and the "Show in Sidebar" toggles.</summary>
    private static void AddSidebarItemsMenu(MenuFlyout menu, string? name)
    {
        if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        if (name is not null)
        {
            var hide = new MenuFlyoutItem { Text = $"Hide {name} from Sidebar" };
            hide.Click += (_, _) => SidebarItems.Set(name, visible: false);
            menu.Items.Add(hide);
        }
        var show = new MenuFlyoutSubItem { Text = "Show in Sidebar" };
        var hidden = SidebarItems.Hidden(AppSettings.Current.HiddenSidebarItems);
        foreach (var (option, _) in SidebarItems.Hideable)
        {
            var toggle = new ToggleMenuFlyoutItem { Text = option, IsChecked = !hidden.Contains(option) };
            toggle.Click += (_, _) => SidebarItems.Set(option, toggle.IsChecked);
            show.Items.Add(toggle);
        }
        menu.Items.Add(show);
    }

    /// <summary><c>reorderFolder</c> for Move Up / Move Down.</summary>
    private void MoveFolderInSidebar(string folder, string? target, bool before)
    {
        if (target is null || _sidebarState is not { } state) return;
        if (CurrentOrdering().Reordered(folder, target, before) is { } order)
        {
            state.FolderOrder = order;
            SaveSidebarState();
        }
    }

    /// <summary><c>keepFolderOpen</c>: a kept folder stays visible (and its
    /// parents expanded); toggling it again lets it collapse.</summary>
    private void KeepFolderOpen(string folder)
    {
        if (_sidebarState is not { } state) return;
        if (!state.KeptFolders.Remove(folder))
        {
            state.KeptFolders.Add(folder);
            if (_tabs.CollapsedFolders.RemoveWhere(parent => parent == folder || folder.StartsWith(parent + "/", StringComparison.Ordinal)) > 0)
            {
                SaveTabs();
            }
        }
        SaveSidebarState();
    }

    /// <summary>MacWorkspace.toggleFolder refuses to collapse a folder that is,
    /// or contains, a kept-open folder.</summary>
    private bool CanCollapse(string folder) =>
        _sidebarState?.KeptFolders.Any(kept => FolderOrdering.Within(kept, folder)) != true;

    private void SetHideSubtypes(string folder, bool hide)
    {
        if (_sidebarState is not { } state) return;
        state.HideSubtypes.Remove(folder);
        if (hide) state.HideSubtypes.Add(folder);
        SaveSidebarState();
    }

    /// <summary>Keeps the order, kept and subtype settings with a renamed
    /// folder, and forgets a trashed one (called by the folder operations).</summary>
    private void SidebarFolderRenamed(string source, string destination)
    {
        if (_sidebarState is null) return;
        _sidebarState.Remap(source, destination);
        SaveSidebarState();
    }

    private void SidebarFolderTrashed(string folder)
    {
        if (_sidebarState is null) return;
        _sidebarState.Forget(folder);
        SaveSidebarState();
    }

    // ---- Drag to reorder (siblings only; children move with their folder) ----

    private void FolderList_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (e.Items.FirstOrDefault() is FolderItem { Kind: CollectionKind.Folder, Path: { } path })
        {
            _draggedFolder = path;
            e.Data.SetText(path);
            e.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
        }
        else
        {
            e.Cancel = true;
        }
    }

    private string? DropTarget(DragEventArgs e) =>
        _draggedFolder is { } source && (e.OriginalSource as FrameworkElement)?.DataContext is FolderItem { Kind: CollectionKind.Folder, Path: { } target }
            && target != source && FolderOrdering.Parent(target) == FolderOrdering.Parent(source)
            ? target
            : null;

    private void FolderList_DragOver(object sender, DragEventArgs e)
    {
        var target = DropTarget(e);
        e.AcceptedOperation = target is null ? Windows.ApplicationModel.DataTransfer.DataPackageOperation.None : Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
        if (target is not null)
        {
            e.DragUIOverride.Caption = "Move here";
            e.DragUIOverride.IsGlyphVisible = false;
        }
    }

    private void FolderList_Drop(object sender, DragEventArgs e)
    {
        if (_draggedFolder is { } source && DropTarget(e) is { } target && _sidebarState is { } state
            && CurrentOrdering().Dropped(source, target) is { } order)
        {
            state.FolderOrder = order;
            SaveSidebarState();
        }
        _draggedFolder = null;
    }

    // ---- Change icon… (MacFolderIconPicker) ----

    private static Windows.UI.Color SidebarForeground()
    {
        var dark = AppSettings.Current.Appearance switch { "dark" => true, "light" => false, _ => SystemIsDark() };
        var palette = dark ? AppSettings.Current.DarkPalette : AppSettings.Current.LightPalette;
        return ThemePresets.Color(palette, "sidebarFg") ?? (dark ? Windows.UI.Color.FromArgb(255, 0xE4, 0xE4, 0xE7) : Windows.UI.Color.FromArgb(255, 0x26, 0x26, 0x26));
    }

    private async Task ChangeFolderIconAsync(string folder)
    {
        if (_library is not { } library) return;
        FolderIconSnapshot snapshot;
        try
        {
            snapshot = await Task.Run(() => FolderIconSnapshot.Read(library.Root));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't read folder icons", error.Message);
            return;
        }
        var name = folder[(folder.LastIndexOf('/') + 1)..];
        var panel = new StackPanel { Spacing = 10, Width = 520 };
        panel.Children.Add(new TextBlock { Text = "Search the offline Tabler catalog or use an emoji.", Opacity = 0.7 });
        var search = new TextBox { PlaceholderText = "Search icons…" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(search, "Search icons");
        panel.Children.Add(search);
        var issue = new TextBlock { Foreground = Theme("SystemFillColorCriticalBrush"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, IsTextSelectionEnabled = true };
        ContentDialog? dialog = null;
        var busy = false;
        async void Save(string? value)
        {
            if (busy) return;
            busy = true;
            issue.Visibility = Visibility.Collapsed;
            try
            {
                await Task.Run(() => FolderIconSnapshot.Set(library.Root, snapshot, folder, value));
                dialog?.Hide();
                _folderIcons = null;
                RefreshSidebar(selectKey: null);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or EditException)
            {
                issue.Text = error.Message;
                issue.Visibility = Visibility.Visible;
            }
            finally
            {
                busy = false;
            }
        }
        var grid = new IconGrid(() => snapshot.Icon(folder), value => Save(value), SidebarForeground());
        panel.Children.Add(grid.View);
        var emojiRow = new Grid { ColumnSpacing = 8 };
        emojiRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        emojiRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        emojiRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var emoji = new TextBox { PlaceholderText = "One emoji", Width = 120 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(emoji, "Emoji");
        var useEmoji = new Button { Content = "Use emoji", IsEnabled = false };
        var count = new TextBlock { Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        emoji.TextChanged += (_, _) => useEmoji.IsEnabled = FolderIconSnapshot.IsValidValue(emoji.Text) && !emoji.Text.StartsWith("tabler:", StringComparison.Ordinal);
        useEmoji.Click += (_, _) => Save(emoji.Text);
        Grid.SetColumn(useEmoji, 1);
        Grid.SetColumn(count, 2);
        emojiRow.Children.Add(emoji);
        emojiRow.Children.Add(useEmoji);
        emojiRow.Children.Add(count);
        panel.Children.Add(emojiRow);
        panel.Children.Add(new TextBlock { Text = "Press Windows+. to open the emoji panel.", Opacity = 0.6, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] });
        panel.Children.Add(issue);
        void Update()
        {
            grid.Search(search.Text);
            count.Text = grid.MatchCount == 1 ? "1 icon" : $"{grid.MatchCount} icons";
        }
        search.TextChanged += (_, _) => Update();
        Update();
        dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = $"Icon for “{name}”",
            Content = panel,
            SecondaryButtonText = "Reset to Folder",
            IsSecondaryButtonEnabled = snapshot.Icon(folder) is not null,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = (Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
        };
        dialog.SecondaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            Save(null);
        };
        await dialog.ShowAsync();
    }

    /// <summary>
    /// UI tests (<c>ZERUS_AUTOMATION=1</c>): context menus are light-dismissed
    /// in a window that is not active, and UI Automation can't right-click
    /// without synthesizing input, so <c>ZERUS_TEST_SIDEBAR=action[:folder]</c>
    /// runs a sidebar command at startup: <c>folder-menu</c>, <c>move-up</c>,
    /// <c>move-down</c>, <c>keep-open</c>, <c>hide-subtypes</c>,
    /// <c>folder-icon</c>, <c>vault-icon</c>, <c>manage-vaults</c>,
    /// <c>search-menu</c> (the Search button's menu), <c>vault-menu</c>,
    /// <c>new-note-sheet</c> (New Note…, Ctrl+Alt+N).
    /// </summary>
    private void RunTestSidebarAction()
    {
        if (!App.Automation || Environment.GetEnvironmentVariable("ZERUS_TEST_SIDEBAR") is not { Length: > 0 } request) return;
        var colon = request.IndexOf(':', StringComparison.Ordinal);
        var (action, folder) = colon < 0 ? (request, string.Empty) : (request[..colon], request[(colon + 1)..]);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            var ordering = CurrentOrdering();
            switch (action)
            {
                case "folder-menu":
                    if ((FolderList.ItemsSource as BindableItems)?.OfType<FolderItem>().FirstOrDefault(item => item.Path == folder || (item.Path is null && item.Label == folder)) is { } row)
                    {
                        ShowFolderMenu(row, null);
                    }
                    break;
                case "move-up": MoveFolderInSidebar(folder, ordering.Neighbors(folder).Previous, before: true); break;
                case "move-down": MoveFolderInSidebar(folder, ordering.Neighbors(folder).Next, before: false); break;
                case "keep-open": KeepFolderOpen(folder); break;
                case "hide-subtypes": SetHideSubtypes(folder, _sidebarState?.HideSubtypes.Contains(folder) != true); break;
                case "folder-icon": _ = ChangeFolderIconAsync(folder); break;
                case "vault-icon": if (_library is { } library) _ = ChangeVaultIconAsync(library.Root); break;
                case "manage-vaults": _ = ManageVaultsAsync(); break;
                case "search-menu": if (SidebarSearchButton.ContextFlyout is MenuFlyout search) ShowTestMenu(search, SidebarSearchButton); break;
                case "vault-menu": if (VaultMenuButton.Flyout is MenuFlyout vault) ShowTestMenu(vault, VaultMenuButton); break;
                // The handlers the window-wide Ctrl+N and Ctrl+, accelerators run (no synthetic keys in tests).
                case "shortcut-new-note": _ = NewNoteAsync(); break;
                case "shortcut-settings": OpenSettingsShortcut(); break;
                case "new-note-sheet": _ = NewNoteSheetAsync(); break;
            }
        });
    }

    /// <summary>Opens a menu for a UI test. Startup focus changes can
    /// light-dismiss it, so it reopens (a few times) until an item is chosen.</summary>
    private static void ShowTestMenu(MenuFlyout menu, FrameworkElement target)
    {
        var chosen = false;
        var opens = 0;
        void Track(IList<MenuFlyoutItemBase> items)
        {
            foreach (var item in items)
            {
                if (item is MenuFlyoutItem entry) entry.Click += (_, _) => chosen = true;
                else if (item is MenuFlyoutSubItem sub) Track(sub.Items);
            }
        }
        menu.Opened += (_, _) => Track(menu.Items);
        async void Show()
        {
            await Task.Delay(1000);
            if (chosen || opens >= 8 || target.XamlRoot is null || target.Visibility != Visibility.Visible) return;
            opens++;
            menu.ShowAt(target, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { ShowMode = Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowMode.Standard });
        }
        menu.Closed += (_, _) => Show();
        Show();
    }
}
