using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core;
using Zerus.Core.Links;

namespace Zerus.App.Links;

/// <summary>
/// Saved links (macOS Links shortcut, <c>MacSavedLinkPane</c>): the vault's
/// saved links (<c>.zerus/links/</c> and filed ones) with New link, and for
/// the selected link an Open bar (Edit URL, Copy URL, Open in browser,
/// Trash/Restore), its notes in the editor, and an optional live page.
/// </summary>
internal sealed partial class LinksView : UserControl
{
    private const string PreviewFile = "link-preview.json";
    private readonly string _root;
    private readonly Microsoft.UI.WindowId _window;
    private readonly Action _vaultChanged;
    private readonly ListView _list = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly AutoSuggestBox _search = new() { PlaceholderText = "Search links", QueryIcon = new SymbolIcon(Symbol.Find) };
    private readonly ToggleSwitch _trash = new() { OnContent = "Trash", OffContent = "Trash", MinWidth = 0 };
    private readonly TextBlock _count = LinkUi.Caption(string.Empty);
    private readonly TextBlock _issue = LinkUi.Caption(string.Empty, 1);
    private readonly Grid _detail = new();
    private readonly VaultNotePane _pane;
    private List<SavedLinkNote> _links = [];
    private SavedLinkNote? _selected;
    private bool _rendersPage;
    private bool _expanded;
    private bool _filling;

    public LinksView(string root, Microsoft.UI.WindowId window, Action vaultChanged)
    {
        _root = root;
        _window = window;
        _vaultChanged = vaultChanged;
        _pane = new VaultNotePane(root);
        _pane.Saved += (_, _) => _vaultChanged();
        _issue.Foreground = LinkUi.Brush("SystemFillColorCriticalBrush");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_list, "Saved links");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_trash, "Show saved links in Trash");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_search, "Search links");
        _search.TextChanged += (_, _) => Fill();
        _trash.Toggled += (_, _) => Fill();
        _list.SelectionChanged += async (_, _) =>
        {
            if (!_filling) await SelectAsync((_list.SelectedItem as ListViewItem)?.Tag as SavedLinkNote);
        };

        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(LinkUi.Heading("Saved links"));
        var add = LinkUi.Button("New link", () => LinkUi.Fire(NewLinkAsync()), accent: true);
        Grid.SetColumn(add, 1);
        header.Children.Add(add);
        var filters = new Grid { ColumnSpacing = 8 };
        filters.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        filters.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filters.Children.Add(_search);
        Grid.SetColumn(_trash, 1);
        filters.Children.Add(_trash);
        var side = new Grid { Padding = new Thickness(12, 12, 8, 0), RowSpacing = 8, Background = LinkUi.Brush("LayerFillColorDefaultBrush") };
        for (var row = 0; row < 4; row++) side.RowDefinitions.Add(new RowDefinition { Height = row == 3 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        side.Children.Add(header);
        Grid.SetRow(filters, 1);
        side.Children.Add(filters);
        var counts = new StackPanel();
        counts.Children.Add(_count);
        counts.Children.Add(_issue);
        Grid.SetRow(counts, 2);
        side.Children.Add(counts);
        Grid.SetRow(_list, 3);
        side.Children.Add(_list);

        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(340) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(side);
        _detail.BorderBrush = LinkUi.Brush("CardStrokeColorDefaultBrush");
        _detail.BorderThickness = new Thickness(1, 1, 0, 0);
        _detail.Background = LinkUi.Brush("LayerFillColorDefaultBrush");
        Grid.SetColumn(_detail, 1);
        layout.Children.Add(_detail);
        Content = layout;
        RenderDetail();
        // Re-read whenever the view is shown again (links may change on other devices).
        Loaded += async (_, _) => await ReloadAsync();
    }

    /// <summary>Re-reads the vault's saved links, keeping the selection.</summary>
    public async Task ReloadAsync(string? select = null)
    {
        select ??= _selected?.Path;
        try
        {
            _links = await Task.Run(() => SavedLinks.All(_root)
                .OrderByDescending(link => File.GetLastWriteTimeUtc(LinkUi.Full(_root, link.Path))).ToList());
            _issue.Text = string.Empty;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
        {
            _issue.Text = "Saved links are unavailable: " + error.Message;
            _links = [];
        }
        if (select is not null && _links.Find(link => link.Path == select) is { } chosen && chosen.Trashed != _trash.IsOn)
        {
            _filling = true;
            _trash.IsOn = chosen.Trashed;
            _filling = false;
        }
        Fill(select);
    }

    /// <summary>Saves pending edits (before the view is hidden or the window closes).</summary>
    public Task<string?> CloseAsync() => _pane.CloseAsync();

    /// <summary>The note open in the view's pane (CLI setup saves it first).</summary>
    internal VaultNotePane NotePane => _pane;

    private void Fill(string? select = null)
    {
        select ??= _selected?.Path;
        var query = _search.Text.Trim();
        var shown = _links.Where(link => link.Trashed == _trash.IsOn
            && (query.Length == 0 || link.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) || link.Link.Address.Contains(query, StringComparison.OrdinalIgnoreCase))).ToList();
        _filling = true;
        _list.Items.Clear();
        foreach (var link in shown)
        {
            _list.Items.Add(LinkUi.Row(link.Title, link.Link.DisplayName + (link.Unfiled || link.Trashed ? string.Empty : " · " + Path.GetDirectoryName(link.Path)?.Replace('\\', '/')), link, ""));
        }
        var match = _list.Items.OfType<ListViewItem>().FirstOrDefault(item => ((SavedLinkNote)item.Tag).Path == select);
        _list.SelectedItem = match ?? _list.Items.FirstOrDefault();
        _filling = false;
        _count.Text = shown.Count == 1 ? "1 link" : $"{shown.Count} links";
        LinkUi.Fire(SelectAsync((_list.SelectedItem as ListViewItem)?.Tag as SavedLinkNote));
    }

    private async Task SelectAsync(SavedLinkNote? link)
    {
        var same = link is not null && _selected?.Path == link.Path && _pane.Session?.RelativePath == link.Path;
        _selected = link;
        if (!same)
        {
            if (await _pane.CloseAsync() is { } failure) _issue.Text = failure;
            _expanded = false;
            _rendersPage = link is not null && LinkUi.ReadMap(PreviewFile).GetValueOrDefault(PreferenceKey(link)) == link.Link.Address;
            if (link is not null) await _pane.OpenAsync(link.Path);
        }
        RenderDetail();
    }

    private string PreferenceKey(SavedLinkNote link) => LinkUi.Hash(_root + "/" + link.Link.Id);

    private void RenderDetail()
    {
        _detail.Children.Clear();
        _detail.RowDefinitions.Clear();
        if (_selected is not { } link)
        {
            var empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 8, MaxWidth = 380 };
            empty.Children.Add(new FontIcon { Glyph = "", FontSize = 40, Opacity = 0.5 });
            empty.Children.Add(new TextBlock { Text = _trash.IsOn ? "No saved links in Trash" : "No saved link selected", HorizontalAlignment = HorizontalAlignment.Center, Style = LinkUi.Style("BodyStrongTextBlockStyle") });
            empty.Children.Add(LinkUi.Caption("Save a web address with New link. Its page can be rendered beside your notes about it."));
            _detail.Children.Add(empty);
            return;
        }
        _detail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _detail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // The Open bar (MacSavedLinkPane header).
        var bar = new Grid { Padding = new Thickness(14, 10, 10, 10), ColumnSpacing = 8 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var column = 0; column < 4; column++) bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.Children.Add(new FontIcon { Glyph = "", FontSize = 14, Opacity = 0.7 });
        var address = new TextBlock { Text = link.Link.Address, Style = LinkUi.Style("CaptionTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, IsTextSelectionEnabled = true };
        ToolTipService.SetToolTip(address, link.Link.Address);
        Grid.SetColumn(address, 1);
        bar.Children.Add(address);
        var buttons = new List<FrameworkElement>
        {
            LinkUi.Button("Open", () => _ = LinkUi.OpenInBrowserAsync(link.Link.Address), "Open in browser", accent: true),
        };
        if (!link.Trashed)
        {
            buttons.Add(LinkUi.Button("Edit URL", () => LinkUi.Fire(EditAddressAsync(link))));
            buttons.Add(LinkUi.Button(_rendersPage ? "Hide page" : "Render page", () => TogglePage(link)));
        }
        var more = LinkUi.IconButton("", "Link actions", () => { });
        var menu = new MenuFlyout();
        menu.Items.Add(LinkUi.MenuItem("Copy URL", "", () => LinkUi.CopyText(link.Link.Address)));
        menu.Items.Add(LinkUi.MenuItem("Open in browser", "", () => LinkUi.Fire(LinkUi.OpenInBrowserAsync(link.Link.Address))));
        if (!link.Trashed) menu.Items.Add(FolderMenu(link));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(link.Trashed
            ? LinkUi.MenuItem("Restore", "", () => LinkUi.Fire(TrashAsync(link)))
            : LinkUi.MenuItem("Move to Trash", "", () => LinkUi.Fire(TrashAsync(link))));
        more.Flyout = menu;
        buttons.Add(more);
        for (var index = 0; index < buttons.Count; index++)
        {
            Grid.SetColumn(buttons[index], 2 + index);
            bar.Children.Add(buttons[index]);
        }
        _detail.Children.Add(bar);

        DetachPane();
        FrameworkElement body = _pane;
        if (_rendersPage && !link.Trashed)
        {
            var page = new LivePage(link.Link.Address, _expanded, () =>
            {
                _expanded = !_expanded;
                RenderDetail();
            });
            if (_expanded)
            {
                body = page;
            }
            else
            {
                var split = new Grid { RowSpacing = 0 };
                split.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 150 });
                split.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 160 });
                split.Children.Add(page);
                Grid.SetRow(_pane, 1);
                LinkUi.AddTo(split, _pane);
                body = split;
            }
        }
        else
        {
            Grid.SetRow(_pane, 0);
        }
        Grid.SetRow(body, 1);
        LinkUi.AddTo(_detail, body);
    }

    /// <summary>Removes the note pane from its previous parent so it can be re-hosted.</summary>
    private void DetachPane()
    {
        if (_pane.Parent is Panel parent) parent.Children.Remove(_pane);
    }

    private void TogglePage(SavedLinkNote link)
    {
        _rendersPage = !_rendersPage;
        _expanded = false;
        var map = LinkUi.ReadMap(PreviewFile);
        if (_rendersPage) map[PreferenceKey(link)] = link.Link.Address;
        else map.Remove(PreferenceKey(link));
        LinkUi.WriteMap(PreviewFile, map);
        RenderDetail();
    }

    private async Task NewLinkAsync()
    {
        var address = new TextBox { Header = "Web address", PlaceholderText = "https://", MinWidth = 400 };
        var title = new TextBox { Header = "Title (optional)", MinWidth = 400 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(address, "Web address");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(title, "Link title");
        var error = LinkUi.Caption(string.Empty, 1);
        error.Foreground = LinkUi.Brush("SystemFillColorCriticalBrush");
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(address);
        panel.Children.Add(title);
        panel.Children.Add(error);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "New saved link",
            Content = panel,
            PrimaryButtonText = "Save link",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        SavedLinkNote? created = null;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var text = address.Text;
                var name = title.Text;
                created = await Task.Run(() => SavedLinks.Create(_root, text, name));
            }
            catch (Exception failure) when (failure is NoteOperationException or IOException or UnauthorizedAccessException)
            {
                error.Text = failure.Message;
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };
        var shown = await dialog.ShowAsync();
        if (shown != ContentDialogResult.Primary || created is null) return;
        _search.Text = string.Empty;
        _trash.IsOn = false;
        _vaultChanged();
        await ReloadAsync(created.Path);
    }

    /// <summary>Edit URL (<c>MacLinkEditView</c>): saves the note, then moves its managed address card.</summary>
    private async Task EditAddressAsync(SavedLinkNote link)
    {
        if (!await _pane.SaveAsync())
        {
            _issue.Text = "Save or reload this link's notes before changing its address.";
            return;
        }
        var address = await LinkUi.PromptAsync(XamlRoot, "Edit saved link", "Web address", link.Link.Address, "Save URL");
        if (address is null) return;
        try
        {
            await Task.Run(() =>
            {
                var content = VaultFiles.ReadText(LinkUi.Full(_root, link.Path));
                SavedLinks.UpdateAddress(_root, link.Path, content, address);
            });
            await _pane.ReloadAsync();
            _vaultChanged();
            await ReloadAsync(link.Path);
        }
        catch (Exception failure) when (failure is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _issue.Text = failure.Message;
        }
    }

    private async Task TrashAsync(SavedLinkNote link)
    {
        if (await _pane.CloseAsync() is { } failure)
        {
            _issue.Text = failure;
            return;
        }
        try
        {
            var moved = await Task.Run(() =>
            {
                var content = VaultFiles.ReadText(LinkUi.Full(_root, link.Path));
                return link.Trashed ? SavedLinks.Restore(_root, link.Path, content) : SavedLinks.Trash(_root, link.Path, content);
            });
            _selected = null;
            _vaultChanged();
            // After Trash the list stays put; a restored link is shown.
            await ReloadAsync(link.Trashed ? moved : null);
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _issue.Text = error.Message;
            _selected = null;
            await ReloadAsync(link.Path);
        }
    }

    /// <summary>Selects a saved link by path (Search Everything results).</summary>
    public Task ShowAsync(string path) => ReloadAsync(path);
}
