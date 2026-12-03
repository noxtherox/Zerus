using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Zerus.App.Models;
using Zerus.Core;

namespace Zerus.App;

/// <summary>
/// Tabs and back/forward navigation (macOS MacTabBar/MacNavigation). A tab is
/// a note, a folder or a collection (All notes, Pinned, Tasks, Links, Files,
/// External Notes, Archive, Trash). Choosing a sidebar row or a note replaces
/// the active tab unless it is pinned; Ctrl+click, middle-click or "Open in
/// New Tab" adds one. While a folder or collection tab is active, notes
/// opened from its list stay inside that tab. Tabs that don't fit move into
/// the "+N" overflow menu, which can be searched.
/// </summary>
public sealed partial class MainWindow
{
    private NavigationTabs _tabs = new();
    private bool _renderingTabs;
    private bool _openNextInNewTab;
    private bool _recordNext = true;
    private Button? _tabOverflow;

    private static bool IsListTab(NavTab? tab) => tab is { Kind: NavTab.FolderKind or NavTab.CollectionKind };

    /// <summary>The sidebar row key (<see cref="FolderItem.Key"/>) of a folder or collection tab.</summary>
    private static string TabKey(NavTab tab) => tab.Kind == NavTab.FolderKind ? "folder:" + tab.Value : tab.Value;

    private static NavTab? TabFor(FolderItem item) => item.Kind == CollectionKind.Folder
        ? item.Path is { } path ? NavTab.Folder(path) : null
        : NavTab.Collection(item.Key);

    private static readonly string[] CollectionKeys = Enum.GetNames<CollectionKind>().Where(name => name != nameof(CollectionKind.Folder)).ToArray();

    private static bool TabExists(NavTab tab, VaultLibrary library) => tab.Kind switch
    {
        NavTab.NoteKind => library.Find(tab.Value) is not null,
        NavTab.FolderKind => library.FolderPaths().Contains(tab.Value),
        _ => CollectionKeys.Contains(tab.Value),
    };

    private void LoadTabs(VaultLibrary library)
    {
        _tabs = NavigationTabs.Load(library.Root);
        foreach (var tab in _tabs.Tabs.ToList().Where(tab => !TabExists(tab, library)))
        {
            _tabs.Pinned.Remove(tab);
            _tabs.Close(tab);
        }
        OpenTestTabs(library);
        RenderTabs();
        RunTestTabCommands();
    }

    /// <summary>UI tests: <c>ZERUS_TEST_TABS=kind:value|…</c> (note, folder or
    /// collection) opens tabs at startup without synthesizing Ctrl+clicks; the
    /// last one is active.</summary>
    private void OpenTestTabs(VaultLibrary library)
    {
        if (!App.Automation || Environment.GetEnvironmentVariable("ZERUS_TEST_TABS") is not { Length: > 0 } request) return;
        foreach (var entry in request.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = entry.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0) continue;
            var tab = new NavTab(entry[..colon], entry[(colon + 1)..]);
            if (TabExists(tab, library)) _tabs.Open(tab, newTab: true);
        }
    }

    /// <summary>The note to show first when a vault opens: the remembered
    /// active tab. A folder or collection tab selects its sidebar row instead.</summary>
    private string? RestoredNotePath()
    {
        if (IsListTab(_tabs.Active))
        {
            RefreshSidebar(TabKey(_tabs.Active!));
            return null;
        }
        return _tabs.Active?.Value;
    }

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
        Shortcut(VirtualKeyModifiers.Control, VirtualKey.W, CloseTabCommand);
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
        FolderList.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(FolderList_PointerPressed), handledEventsToo: true);
        Tabs.SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 1) RenderTabs();
        };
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

    /// <summary>Ctrl+click or middle-click on a sidebar row opens it in a new tab (MacAlternateOpen).</summary>
    private void FolderList_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(FolderList);
        var ctrl = global::Zerus.App.Editor.BlockRow.IsDown(VirtualKey.Control);
        if ((point.Properties.IsMiddleButtonPressed || (point.Properties.IsLeftButtonPressed && ctrl))
            && (e.OriginalSource as FrameworkElement)?.DataContext is FolderItem item)
        {
            e.Handled = true;
            OpenListInNewTab(item);
        }
    }

    internal void OpenInNewTab(string path)
    {
        _openNextInNewTab = true;
        ActivateNotePath(path);
    }

    /// <summary>"Open in New Tab" for a sidebar folder or collection.</summary>
    private void OpenListInNewTab(FolderItem item)
    {
        if (TabFor(item) is not { } tab) return;
        _tabs.Open(tab, newTab: true);
        ActivateTab(tab);
    }

    /// <summary>Adds "Open in New Tab" to a sidebar row's menu.</summary>
    private void AddOpenInTabItem(MenuFlyout menu, FolderItem item)
    {
        var entry = new MenuFlyoutItem { Text = "Open in New Tab", Icon = new FontIcon { Glyph = "" } };
        entry.Click += (_, _) => OpenListInNewTab(item);
        menu.Items.Add(entry);
        menu.Items.Add(new MenuFlyoutSeparator());
    }

    /// <summary>The user chose a sidebar row: it becomes the active tab
    /// (replacing an unpinned one), like macOS <c>navigate</c>.</summary>
    private void TrackSidebarSelection()
    {
        if (_library is null || FolderList.SelectedItem is not FolderItem item || TabFor(item) is not { } tab) return;
        if (_tabs.Active == tab) return;
        _tabs.Open(tab);
        RenderTabs();
        SaveTabs();
    }

    /// <summary>Called whenever the editor shows a note.</summary>
    private void TrackOpenedNote(string path)
    {
        // A note picked from the active folder or collection's own list stays in that tab.
        if (!_openNextInNewTab && IsListTab(_tabs.Active) && (FolderList.SelectedItem as FolderItem)?.Key == TabKey(_tabs.Active!))
        {
            _recordNext = true;
            return;
        }
        _tabs.Open(NavTab.Note(path), newTab: _openNextInNewTab, record: _recordNext);
        _openNextInNewTab = false;
        _recordNext = true;
        RenderTabs();
        SaveTabs();
    }

    private void SaveTabs()
    {
        PruneTabSessions();
        if (_library is { } library)
        {
            _tabs.Save(library.Root);
        }
    }

    private string TabTitle(NavTab tab)
    {
        switch (tab.Kind)
        {
            case NavTab.FolderKind:
                return tab.Value[(tab.Value.LastIndexOf('/') + 1)..];
            case NavTab.CollectionKind:
                return (FolderList.ItemsSource as BindableItems)?.OfType<FolderItem>().FirstOrDefault(item => item.Key == tab.Value)?.Label
                    ?? tab.Value switch { "All" => "All notes", "External" => "External Notes", _ => tab.Value };
            default:
                return _library?.Find(tab.Value)?.Title ?? Path.GetFileNameWithoutExtension(tab.Value);
        }
    }

    private static string TabGlyph(NavTab tab, bool pinned) => pinned ? "" : tab.Kind switch
    {
        NavTab.FolderKind => FolderItem.FolderGlyph,
        NavTab.CollectionKind => tab.Value switch
        {
            "All" => FolderItem.AllGlyph,
            "Pinned" => FolderItem.PinGlyph,
            "Tasks" => FolderItem.TasksGlyph,
            "Links" => FolderItem.LinksGlyph,
            "Files" => FolderItem.FilesGlyph,
            "External" => FolderItem.ExternalGlyph,
            "Archive" => FolderItem.ArchiveGlyph,
            "Trash" => FolderItem.TrashGlyph,
            _ => "",
        },
        _ => "",
    };

    /// <summary>Approximate width a tab needs for its whole title (MacTabBar.idealWidth).</summary>
    private double IdealTabWidth(NavTab tab) =>
        TabTitle(tab).Length * 7.2 * AppSettings.Current.TextFactor + 20 + 46;

    private void RenderTabs()
    {
        _renderingTabs = true;
        try
        {
            Tabs.TabItems.Clear();
            var all = _tabs.Tabs;
            // The strip never scrolls: leave room for the TabView's own padding.
            var available = Tabs.ActualWidth > 0 ? Tabs.ActualWidth - 24 : 1200;
            var metrics = new TabBarMetrics(available, all.Count, _tabs.Active is { } active ? IdealTabWidth(active) : 0);
            foreach (var tab in metrics.Visible(all, _tabs.Active))
            {
                var pinned = _tabs.Pinned.Contains(tab);
                var title = TabTitle(tab);
                var item = new TabViewItem
                {
                    Header = title,
                    Tag = tab,
                    IsClosable = !pinned,
                    IconSource = new FontIconSource { Glyph = TabGlyph(tab, pinned) },
                };
                // SizeToContent would size to the title: pin each tab to its metric width.
                item.Width = item.MinWidth = item.MaxWidth = tab == _tabs.Active ? metrics.Active : metrics.Tab;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, title);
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
            Tabs.TabStripFooter = metrics.Overflowing ? OverflowChip(all.Count - metrics.Shown) : null;
            Tabs.Visibility = _tabs.Tabs.Count > 1 || _tabs.Pinned.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _renderingTabs = false;
        }
    }

    /// <summary>The "+N" chip: every open tab, filterable (MacTabList).</summary>
    private Button OverflowChip(int hidden)
    {
        var chip = _tabOverflow ??= new Button { Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        if (hidden > 0)
        {
            var text = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            text.Children.Add(new TextBlock { Text = "+" + hidden, VerticalAlignment = VerticalAlignment.Center });
            text.Children.Add(new FontIcon { Glyph = "", FontSize = 9 });
            chip.Content = text;
        }
        else
        {
            chip.Content = new FontIcon { Glyph = "", FontSize = 9 };
        }
        ToolTipService.SetToolTip(chip, "Show all open tabs");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, hidden > 0 ? $"{hidden} more tabs" : "All tabs");
        chip.Flyout = TabListFlyout();
        return chip;
    }

    private Flyout TabListFlyout()
    {
        var filter = new TextBox { PlaceholderText = "Filter open tabs", Width = 320 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(filter, "Filter open tabs");
        var rows = new StackPanel { Spacing = 1 };
        var panel = new StackPanel { Spacing = 6, Width = 340 };
        panel.Children.Add(filter);
        panel.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 360 });
        var flyout = new Flyout { Content = panel };
        List<NavTab> matches = [];
        void Fill()
        {
            rows.Children.Clear();
            var query = filter.Text.Trim();
            matches = _tabs.Tabs.Where(tab => query.Length == 0 || TabTitle(tab).Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
            foreach (var tab in matches)
            {
                var pinned = _tabs.Pinned.Contains(tab);
                var row = new Grid { ColumnSpacing = 4 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                label.Children.Add(new FontIcon { Glyph = TabGlyph(tab, pinned), FontSize = 12 });
                label.Children.Add(new TextBlock
                {
                    Text = TabTitle(tab),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    FontWeight = tab == _tabs.Active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                });
                var open = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Background = null, BorderThickness = new Thickness(0) };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(open, TabTitle(tab));
                open.Click += (_, _) =>
                {
                    flyout.Hide();
                    ActivateTab(tab);
                };
                row.Children.Add(open);
                if (!pinned)
                {
                    var close = new Button { Content = new FontIcon { Glyph = "", FontSize = 10 }, Background = null, BorderThickness = new Thickness(0), Padding = new Thickness(6) };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, "Close " + TabTitle(tab));
                    ToolTipService.SetToolTip(close, "Close tab");
                    close.Click += async (_, _) =>
                    {
                        await CloseTabAsync(tab);
                        Fill();
                    };
                    Grid.SetColumn(close, 1);
                    row.Children.Add(close);
                }
                rows.Children.Add(row);
            }
            if (matches.Count == 0)
            {
                rows.Children.Add(new TextBlock { Text = "No matching tabs", Opacity = 0.6, Margin = new Thickness(8) });
            }
        }
        filter.TextChanged += (_, _) => Fill();
        filter.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter && matches.Count > 0)
            {
                e.Handled = true;
                flyout.Hide();
                ActivateTab(matches[0]);
            }
        };
        flyout.Opening += (_, _) =>
        {
            filter.Text = string.Empty;
            Fill();
        };
        return flyout;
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
        // Unavailable while the window is busy or closing (the Mac's locked menu state).
        menu.Opening += (_, _) =>
        {
            close.IsEnabled = !_tabs.Pinned.Contains(tab) && !TabsLocked;
            others.IsEnabled = !TabsLocked;
        };
        others.Click += async (_, _) =>
        {
            // The open note closes with its tab: only after it saved.
            if (TabsLocked || (tab != _tabs.Active && !await SaveOpenNoteForTabCloseAsync()) || !_tabs.Tabs.Contains(tab)) return;
            foreach (var other in _tabs.Tabs.Where(other => other != tab).ToList())
            {
                _tabs.Close(other);
            }
            ActivateTab(tab);
        };
        var index = _tabs.Tabs.IndexOf(tab);
        var left = new MenuFlyoutItem { Text = "Move Tab Left", IsEnabled = index > 0 };
        left.Click += (_, _) => MoveTab(tab, -1);
        var right = new MenuFlyoutItem { Text = "Move Tab Right", IsEnabled = index >= 0 && index < _tabs.Tabs.Count - 1 };
        right.Click += (_, _) => MoveTab(tab, 1);
        menu.Items.Add(pin);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(close);
        menu.Items.Add(others);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(left);
        menu.Items.Add(right);
        return menu;
    }

    private void MoveTab(NavTab tab, int step)
    {
        var index = _tabs.Tabs.IndexOf(tab);
        _tabs.Move(index, index + step);
        RenderTabs();
        SaveTabs();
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

    /// <summary>Keeps the model in the order the user dragged tabs into. Only
    /// the tabs shown in the strip can move; they swap among their own places.</summary>
    private void Tabs_TabItemsChanged(TabView sender, Windows.Foundation.Collections.IVectorChangedEventArgs args)
    {
        if (_renderingTabs || args.CollectionChange != Windows.Foundation.Collections.CollectionChange.ItemInserted)
        {
            return;
        }
        var order = Tabs.TabItems.OfType<TabViewItem>().Select(item => item.Tag).OfType<NavTab>().ToList();
        var slots = order.Select(tab => _tabs.Tabs.IndexOf(tab)).Where(index => index >= 0).Order().ToList();
        if (slots.Count != order.Count) return;
        var reordered = _tabs.Tabs.ToList();
        for (var i = 0; i < slots.Count; i++)
        {
            reordered[slots[i]] = order[i];
        }
        for (var target = 0; target < reordered.Count; target++)
        {
            var current = _tabs.Tabs.IndexOf(reordered[target]);
            if (current >= 0 && current != target)
            {
                _tabs.Move(current, target);
            }
        }
        SaveTabs();
    }

    /// <summary>Ctrl+W (macOS Close Tab, ⌘W): closes the active tab like a
    /// browser; with no tabs it closes the window through the normal close
    /// path (unsaved changes and HTML downloads still ask); a pinned tab
    /// stays open and the system beeps (NSSound.beep).</summary>
    private void CloseTabCommand() => _ = CloseTabCommandAsync();

    private async Task CloseTabCommandAsync()
    {
        // Disabled while the window is busy or a dialog is open (MacWorkspace busy/editorSheetActive).
        if (TabsLocked) return;
        if (_tabs.Tabs.Count == 0)
        {
            RequestWindowClose();
            return;
        }
        if (_tabs.Active is not { } tab || _tabs.Pinned.Contains(tab))
        {
            Beep();
            return;
        }
        await CloseTabAsync(tab);
    }

    /// <summary>Closes the window as its title bar's Close button does
    /// (WM_CLOSE), so <c>AppWindow.Closing</c> runs its confirmations;
    /// <c>Window.Close()</c> skips them.</summary>
    private void RequestWindowClose() =>
        PostMessage(WinRT.Interop.WindowNative.GetWindowHandle(this), 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);

    /// <summary>The system alert sound. Under automation each beep is also
    /// appended to <c>ZERUS_TEST_BEEPS</c> so tests can check it without sound.</summary>
    private static void Beep()
    {
        MessageBeep(0xFFFFFFFF);
        if (App.Automation && Environment.GetEnvironmentVariable("ZERUS_TEST_BEEPS") is { Length: > 0 } log)
        {
            try
            {
                File.AppendAllText(log, "beep" + Environment.NewLine);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>UI tests: <c>ZERUS_TEST_TAB_COMMANDS=pin|close|…</c> runs tab
    /// commands once the vault is shown, since Ctrl+W can't be pressed
    /// without synthesizing input: <c>pin</c> toggles the active tab's pin,
    /// <c>close</c> is Ctrl+W (the sequence stops once it closes the window),
    /// <c>wait:&lt;seconds&gt;</c> pauses, <c>busy:&lt;seconds&gt;</c> holds the
    /// window busy (as a running vault operation does) for that long without
    /// waiting, <c>menu</c> opens the active tab's context menu (UIA can't
    /// right-click).</summary>
    private void RunTestTabCommands()
    {
        if (!App.Automation || Environment.GetEnvironmentVariable("ZERUS_TEST_TAB_COMMANDS") is not { Length: > 0 } request) return;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, async () =>
        {
            foreach (var command in request.Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                if (command.StartsWith("wait:", StringComparison.Ordinal) && int.TryParse(command[5..], out var seconds))
                {
                    await Task.Delay(TimeSpan.FromSeconds(seconds));
                }
                else if (command == "pin" && _tabs.Active is { } active)
                {
                    _tabs.TogglePin(active);
                    RenderTabs();
                    SaveTabs();
                }
                else if (command.StartsWith("busy:", StringComparison.Ordinal) && int.TryParse(command[5..], out var held))
                {
                    _ = HoldBusyForTestAsync(held);
                }
                else if (command == "menu" && Tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(item => item.Tag is NavTab shown && shown == _tabs.Active) is { ContextFlyout: { } menu } tabItem)
                {
                    menu.ShowAt(tabItem);
                }
                else if (command == "close")
                {
                    var closesWindow = _tabs.Tabs.Count == 0;
                    await CloseTabCommandAsync();
                    if (closesWindow) return;
                }
            }
        });
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool MessageBeep(uint type);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    private async Task HoldBusyForTestAsync(int seconds)
    {
        using var busy = BeginBusy();
        await Task.Delay(TimeSpan.FromSeconds(seconds));
    }

    private void CloseTab(NavTab tab) => _ = CloseTabAsync(tab);

    /// <summary>Mac <c>closeTab</c>: closing the tab that shows the open note
    /// saves it first and keeps the tab when that fails.</summary>
    private async Task CloseTabAsync(NavTab tab)
    {
        if (TabsLocked) return;
        if (tab == _tabs.Active && !await SaveOpenNoteForTabCloseAsync()) return;
        if (!_tabs.Tabs.Contains(tab)) return;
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

    private void GoHistory(int step) => _ = GoHistoryAsync(step);

    /// <summary>MacWorkspace.historyStep: a note that fails to save stays,
    /// and the history position with it.</summary>
    private async Task GoHistoryAsync(int step)
    {
        if (_tabs.Go(step) is { } tab)
        {
            if (!IsListTab(tab) && !await SaveBeforeOpeningAsync(tab.Value))
            {
                _tabs.Go(-step);
                return;
            }
            _tabs.Open(tab, record: false);
            _recordNext = false;
            ShowTabTarget(tab);
        }
    }

    private void ActivateTab(NavTab tab) => _ = ActivateTabAsync(tab);

    /// <summary>MacWorkspace.activateTab → openNote: when the open note
    /// fails to save, its tab stays active.</summary>
    private async Task ActivateTabAsync(NavTab tab)
    {
        if (!IsListTab(tab) && !await SaveBeforeOpeningAsync(tab.Value))
        {
            RenderTabs();
            return;
        }
        _tabs.Open(tab);
        RenderTabs();
        SaveTabs();
        ShowTabTarget(tab);
    }

    /// <summary>Shows what a tab points at: its note, or its sidebar row's list.</summary>
    private void ShowTabTarget(NavTab tab)
    {
        if (!IsListTab(tab))
        {
            ActivateNotePath(tab.Value);
            return;
        }
        _recordNext = true;
        if ((FolderList.ItemsSource as BindableItems)?.OfType<FolderItem>().FirstOrDefault(item => item.Key == TabKey(tab)) is not { } row)
        {
            // Pinned without pinned notes, a hidden shortcut or a removed folder.
            ShowStatus(InfoBarSeverity.Informational, "This tab's view isn't in the sidebar", TabTitle(tab) + " has nothing to show right now.");
            return;
        }
        SearchBox.Text = string.Empty;
        if (FolderList.SelectedItem == row)
        {
            RefreshNotes();
            return;
        }
        FolderList.SelectedItem = row;
        FolderList.ScrollIntoView(row);
    }

    /// <summary>Shows a note: selects it in the current list, or switches to
    /// the collection that lists it (MacWorkspace.openNote: Trash, its
    /// folder, All notes for a root note; Archive for an archived one, the
    /// only list that shows it here).</summary>
    private void ActivateNotePath(string path)
    {
        if (_library?.Find(path) is not { } note)
        {
            _recordNext = true;
            return;
        }
        var listing = ShownSpecialView is null && TasksHost.Visibility != Visibility.Visible;
        if (listing && NoteList.ItemsSource is BindableItems items && items.OfType<NoteItem>().FirstOrDefault(item => item.Note.Path == path) is { } listed)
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
        SearchBox.Text = string.Empty;
        RefreshSidebar(NoteCollectionKey(note));
        RefreshNotes(selectPath: path);
        if ((NoteList.SelectedItem as NoteItem)?.Note.Path != path && !NoteOperations.IsTrashed(path) && !note.Archived)
        {
            // A folder row that is hidden or leaves out subfolder notes: All notes lists it.
            RefreshSidebar("All");
            RefreshNotes(selectPath: path);
        }
    }

    /// <summary>After a note moved (rename, move, Trash, outside change), keep its tabs.</summary>
    private void RetargetTab(string from, string to)
    {
        if (from == to) return;
        _tabs.Retarget(NavTab.Note(from), NavTab.Note(to));
        RenderTabs();
        SaveTabs();
    }

    /// <summary>After a folder was renamed or moved: note and folder tabs inside it follow.</summary>
    private void RetargetFolderTabs(string folder, string target)
    {
        foreach (var tab in _tabs.Tabs.ToList())
        {
            if (tab.Kind == NavTab.NoteKind && tab.Value.StartsWith(folder + "/", StringComparison.Ordinal))
            {
                _tabs.Retarget(tab, NavTab.Note(target + tab.Value[folder.Length..]));
            }
            else if (tab.Kind == NavTab.FolderKind && (tab.Value == folder || tab.Value.StartsWith(folder + "/", StringComparison.Ordinal)))
            {
                _tabs.Retarget(tab, NavTab.Folder(target + tab.Value[folder.Length..]));
            }
        }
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

    /// <summary>Removes tabs for notes and folders that no longer exist.</summary>
    private void PruneTabs()
    {
        if (_library is not { } library) return;
        // A note whose text is retained after an outside move or removal keeps its tab.
        var retained = _session is { DiskChange: not null } session ? session.RelativePath : null;
        var gone = _tabs.Tabs.Where(tab => !TabExists(tab, library) && !(tab.Kind == NavTab.NoteKind && tab.Value == retained)).ToList();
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
