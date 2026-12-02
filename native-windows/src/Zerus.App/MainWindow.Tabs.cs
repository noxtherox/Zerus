using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Zerus.App.Models;
using Zerus.Core;

namespace Zerus.App;

/// <summary>
/// Note tabs and back/forward navigation (macOS MacTabBar/MacNavigation).
/// Selecting a note replaces the active tab unless it is pinned; Ctrl+click,
/// middle-click or "Open in New Tab" adds one.
/// </summary>
public sealed partial class MainWindow
{
    private NavigationTabs _tabs = new();
    private bool _renderingTabs;
    private bool _openNextInNewTab;
    private bool _recordNext = true;

    private void LoadTabs(VaultLibrary library)
    {
        _tabs = NavigationTabs.Load(library.Root);
        // Drop tabs whose notes are gone.
        foreach (var tab in _tabs.Tabs.ToList().Where(tab => library.Find(tab.Value) is null))
        {
            _tabs.Close(tab);
        }
        RenderTabs();
    }

    /// <summary>The note to show first when a vault opens: the remembered active tab.</summary>
    private string? RestoredNotePath() => _tabs.Active?.Value;

    private void AddTabShortcuts()
    {
        if (Content is not UIElement root)
        {
            return;
        }
        void Shortcut(VirtualKeyModifiers modifiers, VirtualKey key, Action action)
        {
            var accelerator = new KeyboardAccelerator { Modifiers = modifiers, Key = key };
            accelerator.Invoked += (_, args) =>
            {
                args.Handled = true;
                action();
            };
            root.KeyboardAccelerators.Add(accelerator);
        }
        Shortcut(VirtualKeyModifiers.Control, VirtualKey.W, () => { if (_tabs.Active is { } tab) CloseTab(tab); });
        Shortcut(VirtualKeyModifiers.Control, VirtualKey.Tab, () => CycleTab(1));
        Shortcut(VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, VirtualKey.Tab, () => CycleTab(-1));
        for (var number = 1; number <= 9; number++)
        {
            var index = number;
            // Ctrl+9 selects the last tab, as on macOS and in browsers.
            Shortcut(VirtualKeyModifiers.Control, VirtualKey.Number0 + number, () => SelectTabAt(index == 9 ? _tabs.Tabs.Count - 1 : index - 1));
        }
        Shortcut(VirtualKeyModifiers.Menu, VirtualKey.Left, () => GoHistory(-1));
        Shortcut(VirtualKeyModifiers.Menu, VirtualKey.Right, () => GoHistory(1));
        // Mouse back/forward buttons.
        root.PointerPressed += (_, e) =>
        {
            var properties = e.GetCurrentPoint(root).Properties;
            if (properties.IsXButton1Pressed) GoHistory(-1);
            else if (properties.IsXButton2Pressed) GoHistory(1);
        };
        NoteList.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(NoteList_PointerPressed), handledEventsToo: true);
    }

    /// <summary>Ctrl+click or middle-click on a note row opens it in a new tab.</summary>
    private void NoteList_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(NoteList);
        var ctrl = global::Zerus.App.Editor.BlockRow.IsDown(VirtualKey.Control);
        if (point.Properties.IsMiddleButtonPressed || (point.Properties.IsLeftButtonPressed && ctrl))
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is NoteItem item)
            {
                e.Handled = true;
                OpenInNewTab(item.Note.Path);
            }
        }
    }

    internal void OpenInNewTab(string path)
    {
        _openNextInNewTab = true;
        ActivateNotePath(path);
    }

    /// <summary>Called whenever the editor shows a note.</summary>
    private void TrackOpenedNote(string path)
    {
        _tabs.Open(NavTab.Note(path), newTab: _openNextInNewTab, record: _recordNext);
        _openNextInNewTab = false;
        _recordNext = true;
        RenderTabs();
        SaveTabs();
    }

    private void SaveTabs()
    {
        if (_library is { } library)
        {
            _tabs.Save(library.Root);
        }
    }

    private void RenderTabs()
    {
        _renderingTabs = true;
        try
        {
            Tabs.TabItems.Clear();
            foreach (var tab in _tabs.Tabs)
            {
                var note = _library?.Find(tab.Value);
                var pinned = _tabs.Pinned.Contains(tab);
                var item = new TabViewItem
                {
                    Header = note?.Title ?? Path.GetFileNameWithoutExtension(tab.Value),
                    Tag = tab,
                    IsClosable = !pinned,
                    IconSource = new FontIconSource { Glyph = pinned ? "" : "" },
                };
                ToolTipService.SetToolTip(item, tab.Value);
                item.ContextFlyout = TabMenu(tab);
                item.PointerPressed += (_, e) =>
                {
                    if (e.GetCurrentPoint(item).Properties.IsMiddleButtonPressed)
                    {
                        e.Handled = true;
                        CloseTab(tab);
                    }
                };
                Tabs.TabItems.Add(item);
                if (tab == _tabs.Active)
                {
                    Tabs.SelectedItem = item;
                }
            }
            Tabs.Visibility = _tabs.Tabs.Count > 1 || _tabs.Pinned.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _renderingTabs = false;
        }
    }

    private MenuFlyout TabMenu(NavTab tab)
    {
        var menu = new MenuFlyout();
        var pin = new MenuFlyoutItem { Text = _tabs.Pinned.Contains(tab) ? "Unpin Tab" : "Pin Tab" };
        pin.Click += (_, _) =>
        {
            _tabs.TogglePin(tab);
            RenderTabs();
            SaveTabs();
        };
        var close = new MenuFlyoutItem { Text = "Close Tab", IsEnabled = !_tabs.Pinned.Contains(tab) };
        close.Click += (_, _) => CloseTab(tab);
        var others = new MenuFlyoutItem { Text = "Close Other Tabs" };
        others.Click += (_, _) =>
        {
            foreach (var other in _tabs.Tabs.Where(other => other != tab).ToList())
            {
                _tabs.Close(other);
            }
            ActivateTab(tab);
        };
        menu.Items.Add(pin);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(close);
        menu.Items.Add(others);
        return menu;
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_renderingTabs && Tabs.SelectedItem is TabViewItem { Tag: NavTab tab } && tab != _tabs.Active)
        {
            ActivateTab(tab);
        }
    }

    private void Tabs_TabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        if (args.Tab.Tag is NavTab tab)
        {
            CloseTab(tab);
        }
    }

    /// <summary>Keeps the model in the order the user dragged tabs into.</summary>
    private void Tabs_TabItemsChanged(TabView sender, Windows.Foundation.Collections.IVectorChangedEventArgs args)
    {
        if (_renderingTabs || args.CollectionChange != Windows.Foundation.Collections.CollectionChange.ItemInserted)
        {
            return;
        }
        var order = Tabs.TabItems.OfType<TabViewItem>().Select(item => item.Tag).OfType<NavTab>().ToList();
        for (var target = 0; target < order.Count; target++)
        {
            var current = _tabs.Tabs.IndexOf(order[target]);
            if (current >= 0 && current != target)
            {
                _tabs.Move(current, target);
            }
        }
        SaveTabs();
    }

    private void CloseTab(NavTab tab)
    {
        var wasActive = tab == _tabs.Active;
        var next = _tabs.Close(tab);
        if (wasActive)
        {
            if (next is not null)
            {
                ActivateTab(next);
            }
            else
            {
                NoteList.SelectedItem = null;
                _ = ShowNoteAsync(null);
            }
        }
        RenderTabs();
        SaveTabs();
    }

    private void CycleTab(int step)
    {
        if (_tabs.Tabs.Count < 2 || _tabs.Active is not { } active) return;
        var index = (_tabs.Tabs.IndexOf(active) + step + _tabs.Tabs.Count) % _tabs.Tabs.Count;
        ActivateTab(_tabs.Tabs[index]);
    }

    private void SelectTabAt(int index)
    {
        if (index >= 0 && index < _tabs.Tabs.Count) ActivateTab(_tabs.Tabs[index]);
    }

    private void GoHistory(int step)
    {
        if (_tabs.Go(step) is { } tab)
        {
            _tabs.Open(tab, record: false);
            _recordNext = false;
            ActivateNotePath(tab.Value);
        }
    }

    private void ActivateTab(NavTab tab)
    {
        _tabs.Open(tab);
        RenderTabs();
        SaveTabs();
        ActivateNotePath(tab.Value);
    }

    /// <summary>Shows a note: selects it in the current list, or switches to
    /// the collection that lists it (All notes, Archive or Trash).</summary>
    private void ActivateNotePath(string path)
    {
        if (_library?.Find(path) is not { } note)
        {
            _recordNext = true;
            return;
        }
        if (NoteList.ItemsSource is BindableItems items && items.OfType<NoteItem>().FirstOrDefault(item => item.Note.Path == path) is { } listed)
        {
            if (NoteList.SelectedItem == listed)
            {
                TrackOpenedNote(path);
                return;
            }
            NoteList.SelectedItem = listed;
            NoteList.ScrollIntoView(listed);
            return;
        }
        var collection = NoteOperations.IsTrashed(note.Path) ? "Trash" : note.Archived ? "Archive" : "All";
        SearchBox.Text = string.Empty;
        RefreshSidebar(collection);
        RefreshNotes(selectPath: path);
    }

    /// <summary>After a note moved (rename, move, Trash, outside change), keep its tabs.</summary>
    private void RetargetTab(string from, string to)
    {
        if (from == to) return;
        _tabs.Retarget(NavTab.Note(from), NavTab.Note(to));
        RenderTabs();
        SaveTabs();
    }

    /// <summary>Expands or collapses a sidebar folder; remembered per vault on this device.</summary>
    private void FolderChevron_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string folder) return;
        if (!_tabs.CollapsedFolders.Remove(folder) && CanCollapse(folder))
        {
            _tabs.CollapsedFolders.Add(folder);
        }
        SaveTabs();
        RefreshSidebar(selectKey: null);
    }

    /// <summary>Removes tabs for notes that no longer exist.</summary>
    private void PruneTabs()
    {
        if (_library is not { } library) return;
        var gone = _tabs.Tabs.Where(tab => library.Find(tab.Value) is null).ToList();
        if (gone.Count == 0)
        {
            RenderTabs();
            return;
        }
        foreach (var tab in gone)
        {
            _tabs.Pinned.Remove(tab);
            _tabs.Close(tab);
        }
        RenderTabs();
        SaveTabs();
    }
}
