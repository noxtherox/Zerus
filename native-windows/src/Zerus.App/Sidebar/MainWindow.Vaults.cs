using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Zerus.App.Models;
using Zerus.App.Sidebar;

namespace Zerus.App;

/// <summary>
/// Recent vaults (macOS <c>MacRecentVaults</c>): the vault name at the top
/// of the sidebar opens a menu with Open Vault…, New Vault…, Note Recovery
/// Drafts…, HTML Downloads…, Change Vault Icon…, Manage Vaults… and the
/// recent vaults; the welcome screen lists the
/// recent vaults too. Recents and icons stay on this PC
/// (<see cref="RecentVaults"/>), never in a vault.
/// </summary>
public sealed partial class MainWindow
{
    private void InitializeVaults()
    {
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft };
        menu.Opening += (_, _) => FillVaultMenu(menu);
        VaultMenuButton.Flyout = menu;
        RecentVaults.Changed += OnRecentVaultsChanged;
        Closed += (_, _) =>
        {
            RecentVaults.Changed -= OnRecentVaultsChanged;
            StoreStartupCacheOnClose();
        };
    }

    private void OnRecentVaultsChanged(object? sender, EventArgs e)
    {
        ShowVaultIcon();
        if (_library is null) ShowKnownVaults();
    }

    private bool _showAllRecents;

    /// <summary>The welcome screen's Recent list (macOS welcome view): the
    /// first five recent vaults with their icons, Change Icon… and Remove
    /// from Recents, and Show All N Recent Vaults….</summary>
    private void ShowWelcomeRecents()
    {
        WelcomeRecents.Children.Clear();
        var recents = RecentVaults.Stored();
        if (recents.Count == 0) return;
        WelcomeRecents.Children.Add(new TextBlock
        {
            Text = "Recent",
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Opacity = 0.7,
            Margin = new Thickness(4, 0, 0, 0),
        });
        var rows = new StackPanel();
        var shown = _showAllRecents ? recents : recents.Take(5).ToList();
        for (var index = 0; index < shown.Count; index++)
        {
            var path = shown[index];
            rows.Children.Add(VaultRow(path, false,
                () => _ = OpenRecentVaultAsync(path),
                () => _ = ChangeVaultIconAsync(path),
                () => RecentVaults.Forget(path)));
            if (index < shown.Count - 1) rows.Children.Add(new Border { Height = 1, Margin = new Thickness(54, 0, 0, 0), Background = Theme("DividerStrokeColorDefaultBrush") });
        }
        WelcomeRecents.Children.Add(new Border
        {
            Child = rows,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            BorderBrush = Theme("CardStrokeColorDefaultBrush"),
            Background = Theme("CardBackgroundFillColorDefaultBrush"),
        });
        if (recents.Count > 5)
        {
            var toggle = new HyperlinkButton
            {
                Content = _showAllRecents ? "Show Fewer" : $"Show All {recents.Count} Recent Vaults…",
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            toggle.Click += (_, _) =>
            {
                _showAllRecents = !_showAllRecents;
                ShowWelcomeRecents();
            };
            WelcomeRecents.Children.Add(toggle);
        }
    }

    private void NewVault_Click(object sender, RoutedEventArgs e) => _ = NewVaultAsync();

    /// <summary>New Vault… (macOS <c>createVault()</c>): choose a name and a
    /// location, create the empty folder there and open it.</summary>
    private async Task NewVaultAsync()
    {
        var location = App.Automation ? null : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) is { Length: > 0 } documents ? documents : null;
        var panel = new StackPanel { Spacing = 10, Width = 440 };
        panel.Children.Add(Caption("Zerus creates a new folder for your Markdown notes."));
        var name = new TextBox { Header = "Vault name", Text = Zerus.Core.RecentVaultList.DefaultName };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(name, "Vault name");
        name.SelectAll();
        panel.Children.Add(name);
        var where = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(where, "Vault location");
        var choose = new Button { Content = "Choose…" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(choose, "Choose location");
        var locationRow = new Grid { ColumnSpacing = 8 };
        locationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        locationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        locationRow.Children.Add(where);
        Grid.SetColumn(choose, 1);
        locationRow.Children.Add(choose);
        panel.Children.Add(new TextBlock { Text = "Location" });
        panel.Children.Add(locationRow);
        var issue = new TextBlock { Foreground = Theme("SystemFillColorCriticalBrush"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, IsTextSelectionEnabled = true };
        panel.Children.Add(issue);
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "New Vault",
            Content = panel,
            PrimaryButtonText = "Create Vault",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = (Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
        };
        void Refresh()
        {
            where.Text = location ?? "Choose where to create it.";
            where.Opacity = location is null ? 0.7 : 1;
            ToolTipService.SetToolTip(where, location);
            var problem = Zerus.Core.RecentVaultList.NameIssue(name.Text);
            dialog.IsPrimaryButtonEnabled = location is not null && problem is null;
            issue.Text = name.Text.Trim().Length == 0 ? string.Empty : problem ?? string.Empty;
            issue.Visibility = issue.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        name.TextChanged += (_, _) => Refresh();
        choose.Click += async (_, _) =>
        {
            if (await global::Zerus.App.Links.LinkUi.PickFolderAsync(AppWindow.Id) is { } picked)
            {
                location = picked;
                Refresh();
            }
        };
        string? created = null;
        dialog.PrimaryButtonClick += (_, args) =>
        {
            try
            {
                created = Zerus.Core.RecentVaultList.Create(location ?? string.Empty, name.Text);
            }
            catch (Zerus.Core.NoteOperationException error)
            {
                args.Cancel = true;
                issue.Text = error.Message;
                issue.Visibility = Visibility.Visible;
            }
        };
        Refresh();
        await dialog.ShowAsync();
        if (created is null) return;
        if (_session is { } session) await session.SaveAsync();
        await OpenVaultAsync(created);
    }

    /// <summary>Called once a vault is shown: remembers it and shows its icon.</summary>
    private void VaultOpened(VaultLibrary library)
    {
        RecentVaults.Touch(library.Root);
        ShowVaultIcon();
        StartupLoaded(library);
        ShowSettingsIssue();
    }

    private void ShowVaultIcon()
    {
        if (_library is { } library)
        {
            VaultIconHost.Content = VaultIcon.Create(library.Root, RecentVaults.Icon(library.Root), 22);
        }
    }

    private void FillVaultMenu(MenuFlyout menu)
    {
        menu.Items.Clear();
        void Add(string text, string? glyph, Action action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
            if (glyph is not null) item.Icon = new FontIcon { Glyph = glyph };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        var current = _library?.Root;
        Add("Open Vault…", "", () => OpenVault_Click(this, new RoutedEventArgs()));
        Add("New Vault…", "", () => _ = NewVaultAsync());
        Add("Note Recovery Drafts…", "", ShowNoteRecovery, current is not null);
        // A global command, after Note Recovery Drafts… as in the Mac's File menu; enabled without a vault.
        Add("HTML Downloads…", "", Links.HtmlDownloads.Show);
        Add("Change Vault Icon…", "", () => { if (current is not null) _ = ChangeVaultIconAsync(current); }, current is not null);
        Add("Manage Vaults…", "", () => _ = ManageVaultsAsync());
        var recents = RecentVaults.Stored();
        var others = recents.Where(path => !string.Equals(path, current, StringComparison.OrdinalIgnoreCase)).ToList();
        if (others.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var path in others)
        {
            Add(RecentVaults.MenuTitle(path, recents), null, () => _ = OpenRecentVaultAsync(path));
        }
    }

    private async Task OpenRecentVaultAsync(string path)
    {
        if (!RecentVaults.Available(path))
        {
            await ReconnectVaultAsync(path);
            return;
        }
        if (_session is { } session) await session.SaveAsync();
        await OpenVaultAsync(path);
    }

    /// <summary>A recent vault whose folder is missing (MacWorkspace.openRecentVault:
    /// "Reconnect this vault with Open Vault"): choose its folder again, and it
    /// takes the old entry's place and icon.</summary>
    private async Task ReconnectVaultAsync(string path)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Reconnect this vault?",
            Content = new TextBlock { Text = $"{RecentVaults.Name(path)} is unavailable at {path}. It may have been moved, renamed or be on a disconnected drive. Reconnect this vault with Open Vault to choose its folder.", TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "Reconnect this vault…",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = (Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        // ZERUS_TEST_PICK_FOLDER stands in for the picker under automation.
        if (await Links.LinkUi.PickFolderAsync(AppWindow.Id) is not { } chosen) return;
        if (_session is { } session) await session.SaveAsync();
        await OpenVaultAsync(chosen);
        if (_library is { } library && string.Equals(Path.GetFullPath(library.Root), Path.GetFullPath(chosen), StringComparison.OrdinalIgnoreCase))
        {
            RecentVaults.Reconnect(path, library.Root);
        }
    }

    /// <summary>Manage Vaults: search the recent vaults, open one, change its
    /// icon, show it in File Explorer or remove it from the list.</summary>
    private async Task ManageVaultsAsync()
    {
        var query = string.Empty;
        while (true)
        {
            string? iconFor = null;
            string? open = null;
            var openOther = false;
            var panel = new StackPanel { Spacing = 10, Width = 480 };
            var search = new TextBox { PlaceholderText = "Search vaults", Text = query };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(search, "Search vaults");
            var rows = new StackPanel { Spacing = 2 };
            panel.Children.Add(search);
            panel.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 380 });
            var dialog = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = "Vaults",
                Content = panel,
                PrimaryButtonText = "Open Vault…",
                CloseButtonText = "Done",
                DefaultButton = ContentDialogButton.Close,
                RequestedTheme = (Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
            };
            dialog.PrimaryButtonClick += (_, _) => openOther = true;
            void Fill()
            {
                rows.Children.Clear();
                var recents = RecentVaults.Stored();
                var current = _library?.Root;
                if (current is not null && !recents.Contains(current, StringComparer.OrdinalIgnoreCase)) recents.Insert(0, current);
                var words = search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var shown = recents.Where(path => words.All(word => path.Contains(word, StringComparison.CurrentCultureIgnoreCase))).ToList();
                if (shown.Count == 0)
                {
                    rows.Children.Add(new TextBlock { Text = recents.Count == 0 ? "No recent vaults." : "No matching vaults.", Opacity = 0.7, Margin = new Thickness(8) });
                }
                foreach (var path in shown)
                {
                    var isCurrent = string.Equals(path, current, StringComparison.OrdinalIgnoreCase);
                    rows.Children.Add(VaultRow(path, isCurrent,
                        () => { open = path; dialog.Hide(); },
                        () => { iconFor = path; dialog.Hide(); },
                        () => { RecentVaults.Forget(path); Fill(); }));
                }
            }
            search.TextChanged += (_, _) =>
            {
                query = search.Text;
                Fill();
            };
            Fill();
            await dialog.ShowAsync();
            if (openOther)
            {
                OpenVault_Click(this, new RoutedEventArgs());
                return;
            }
            if (open is not null)
            {
                if (!string.Equals(open, _library?.Root, StringComparison.OrdinalIgnoreCase)) await OpenRecentVaultAsync(open);
                return;
            }
            if (iconFor is null) return;
            await ChangeVaultIconAsync(iconFor);
        }
    }

    private static Grid VaultRow(string path, bool current, Action open, Action changeIcon, Action remove)
    {
        var row = new Grid { ColumnSpacing = 4 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new Grid { ColumnSpacing = 12 };
        label.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        label.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        label.Children.Add(VaultIcon.Create(path, RecentVaults.Icon(path), 30));
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        title.Children.Add(new TextBlock { Text = RecentVaults.Name(path), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextTrimming = TextTrimming.CharacterEllipsis });
        if (current)
        {
            title.Children.Add(new Border
            {
                Padding = new Thickness(5, 0, 5, 1),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x30, 0x28, 0xCD, 0x41)),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "Open", FontSize = 11, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x1F, 0x9D, 0x3A)) },
            });
        }
        text.Children.Add(title);
        // A missing folder stays listed (the Mac's recents); opening it offers to reconnect.
        var available = current || RecentVaults.Available(path);
        text.Children.Add(new TextBlock { Text = available ? RecentVaults.Location(path) : "Unavailable · " + RecentVaults.Location(path), Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], Opacity = 0.7, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(text, 1);
        label.Children.Add(text);
        var openButton = new Button
        {
            Content = label,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 6, 8, 6),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(openButton, (available ? "Open " : "Reconnect ") + RecentVaults.Name(path));
        ToolTipService.SetToolTip(openButton, path);
        openButton.Click += (_, _) => open();
        row.Children.Add(openButton);

        var more = new MenuFlyout();
        var icon = new MenuFlyoutItem { Text = "Change Icon…" };
        icon.Click += (_, _) => changeIcon();
        more.Items.Add(icon);
        var explorer = new MenuFlyoutItem { Text = "Show in File Explorer" };
        explorer.Click += (_, _) => System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{Path.TrimEndingDirectorySeparator(path)}\"")?.Dispose();
        more.Items.Add(explorer);
        more.Items.Add(new MenuFlyoutSeparator());
        var forget = new MenuFlyoutItem { Text = "Remove from Recents", IsEnabled = !current };
        forget.Click += (_, _) => remove();
        more.Items.Add(forget);
        var moreButton = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 }, Flyout = more, Padding = new Thickness(8), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(moreButton, "More for " + RecentVaults.Name(path));
        ToolTipService.SetToolTip(moreButton, "More");
        Grid.SetColumn(moreButton, 1);
        row.Children.Add(moreButton);
        var removeButton = new Button { Content = new FontIcon { Glyph = "", FontSize = 11 }, Padding = new Thickness(8), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center, IsEnabled = !current, Opacity = current ? 0 : 1 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(removeButton, "Remove " + RecentVaults.Name(path) + " from Recents");
        ToolTipService.SetToolTip(removeButton, "Remove from Recents");
        removeButton.Click += (_, _) => remove();
        Grid.SetColumn(removeButton, 2);
        row.Children.Add(removeButton);
        return row;
    }

    /// <summary>The vault icon picker (macOS <c>MacVaultIconPicker</c>):
    /// letters, one emoji, a catalogue icon or an image, on this PC only.</summary>
    private async Task ChangeVaultIconAsync(string path)
    {
        var panel = new StackPanel { Spacing = 12, Width = 520 };
        var header = new Grid { ColumnSpacing = 14 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var preview = new ContentControl { IsTabStop = false };
        header.Children.Add(preview);
        var titles = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = $"Icon for “{RecentVaults.Name(path)}”", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        titles.Children.Add(new TextBlock { Text = RecentVaults.Location(path), Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);
        panel.Children.Add(header);
        var kinds = new RadioButtons { MaxColumns = 4 };
        foreach (var kind in new[] { "Letter", "Emoji", "Icon", "Image" }) kinds.Items.Add(kind);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(kinds, "Style");
        panel.Children.Add(kinds);
        var body = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, IsTabStop = false };
        panel.Children.Add(body);
        var issue = new TextBlock { Foreground = Theme("SystemFillColorCriticalBrush"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, IsTextSelectionEnabled = true };
        panel.Children.Add(issue);
        ContentDialog? dialog = null;
        void Refresh()
        {
            var value = RecentVaults.Icon(path);
            preview.Content = VaultIcon.Create(path, value, 52);
            if (dialog is not null) dialog.IsSecondaryButtonEnabled = value is not null;
        }
        void Set(string? value)
        {
            RecentVaults.SetIcon(path, value);
            issue.Visibility = Visibility.Collapsed;
            Refresh();
        }

        // Letter
        var letters = new TextBox { PlaceholderText = RecentVaults.Letter(path), MaxLength = 2, Width = 90 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(letters, "Letters");
        var useLetters = new Button { Content = "Use Letters" };
        useLetters.Click += (_, _) => Set(letters.Text.Trim() is { Length: > 0 } text ? "letter:" + text.ToUpperInvariant() : null);
        var letterPanel = Row(letters, useLetters);
        var letterHelp = new StackPanel { Spacing = 6 };
        letterHelp.Children.Add(letterPanel);
        letterHelp.Children.Add(Caption("Up to two characters on a coloured tile. Leave empty to use the vault's first letter."));
        // Emoji
        var emoji = new TextBox { PlaceholderText = "One emoji", Width = 90 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(emoji, "Emoji");
        var useEmoji = new Button { Content = "Use Emoji", IsEnabled = false };
        emoji.TextChanged += (_, _) => useEmoji.IsEnabled = new System.Globalization.StringInfo(emoji.Text).LengthInTextElements == 1 && emoji.Text.Any(c => c > 127);
        useEmoji.Click += (_, _) => Set("emoji:" + emoji.Text);
        var emojiPanel = new StackPanel { Spacing = 6 };
        emojiPanel.Children.Add(Row(emoji, useEmoji));
        emojiPanel.Children.Add(Caption("Press Windows+. to open the emoji panel."));
        // Icon
        var iconSearch = new TextBox { PlaceholderText = "Search icons…" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(iconSearch, "Search icons");
        var grid = new IconGrid(() => RecentVaults.Icon(path), value => { Set(value); }, SidebarForeground());
        iconSearch.TextChanged += (_, _) => grid.Search(iconSearch.Text);
        var iconPanel = new StackPanel { Spacing = 8 };
        iconPanel.Children.Add(iconSearch);
        iconPanel.Children.Add(grid.View);
        // Image
        var choose = new Button { Content = "Choose Image…" };
        choose.Click += async (_, _) =>
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(AppWindow.Id);
            foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff", ".heic", ".webp" }) picker.FileTypeFilter.Add(extension);
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            try
            {
                await RecentVaults.SetImageAsync(path, file.Path);
                issue.Visibility = Visibility.Collapsed;
                Refresh();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            {
                issue.Text = error.Message;
                issue.Visibility = Visibility.Visible;
            }
        };
        var imagePanel = Row(choose, Caption("PNG, JPEG, HEIC… cropped to a square."));

        var loadedIcons = false;
        kinds.SelectionChanged += (_, _) =>
        {
            body.Content = kinds.SelectedIndex switch { 1 => emojiPanel, 2 => iconPanel, 3 => imagePanel, _ => letterHelp };
            if (kinds.SelectedIndex == 2 && !loadedIcons)
            {
                loadedIcons = true;
                grid.Search(string.Empty);
            }
        };
        var current = RecentVaults.Icon(path);
        if (current?.StartsWith("letter:", StringComparison.Ordinal) == true) letters.Text = current[7..];
        if (current?.StartsWith("emoji:", StringComparison.Ordinal) == true) emoji.Text = current[6..];
        kinds.SelectedIndex = current switch
        {
            { } value when value.StartsWith("emoji:", StringComparison.Ordinal) => 1,
            { } value when value.StartsWith("tabler:", StringComparison.Ordinal) => 2,
            { } value when value.StartsWith("image:", StringComparison.Ordinal) => 3,
            _ => 0,
        };
        dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Content = panel,
            SecondaryButtonText = "Reset to Letter",
            CloseButtonText = "Done",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = (Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
        };
        dialog.SecondaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            letters.Text = string.Empty;
            Set(null);
        };
        Refresh();
        await dialog.ShowAsync();
    }

    private static StackPanel Row(params FrameworkElement[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var child in children)
        {
            child.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(child);
        }
        return row;
    }

    private static TextBlock Caption(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Opacity = 0.7,
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
    };
}
