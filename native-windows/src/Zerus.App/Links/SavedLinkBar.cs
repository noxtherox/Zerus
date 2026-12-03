using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core;
using Zerus.Core.Links;

namespace Zerus.App.Links;

/// <summary>
/// A saved link's Open bar above its note in the main editor (macOS
/// <c>MacSavedLinkPane</c>): the address with Open, Edit URL, Render page /
/// Hide page and ⋯ (Copy URL, Open in browser, Move to folder, Trash or
/// Restore), and the optional live page (<see cref="LivePage"/>), which can
/// be expanded over the notes. Whether the page is rendered is remembered
/// per link on this PC.
/// </summary>
internal sealed partial class SavedLinkBar : UserControl
{
    private const string PreviewFile = "link-preview.json";
    private readonly DocumentPaneHost _host;
    private readonly Grid _layout = new();
    private SavedLinkNote _link;
    private bool _rendersPage;

    public SavedLinkBar(DocumentPaneHost host, SavedLinkNote link)
    {
        _host = host;
        _link = link;
        _rendersPage = LinkUi.ReadMap(PreviewFile).GetValueOrDefault(PreferenceKey(link)) == link.Link.Address;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, "Saved link");
        Content = _layout;
        Render();
    }

    public string NotePath => _link.Path;

    /// <summary>The live page is shown (the host gives it room).</summary>
    public bool ShowsPreview => _rendersPage && !_link.Trashed;

    /// <summary>The page fills the pane and the notes are hidden.</summary>
    public bool Expanded { get; private set; }

    /// <summary>Shows a newer revision of the same link (after a save, or a
    /// reload after the note changed outside Zerus). Like MacSavedLinkPane's
    /// <c>onChange(of: address)</c>, a new address re-reads the page
    /// preference, collapses and reloads the page; body edits keep the bar
    /// and the live page as they are.</summary>
    public void Update(SavedLinkNote link)
    {
        var previous = _link;
        _link = link;
        if (previous.Link.Address != link.Link.Address)
        {
            _rendersPage = LinkUi.ReadMap(PreviewFile).GetValueOrDefault(PreferenceKey(link)) == link.Link.Address;
            Expanded = false;
        }
        else if (previous.Link == link.Link && previous.Path == link.Path)
        {
            return;
        }
        Render();
    }

    private string PreferenceKey(SavedLinkNote link) => LinkUi.Hash(_host.Root + "/" + link.Link.Id);

    private void Render()
    {
        _layout.Children.Clear();
        _layout.RowDefinitions.Clear();
        _layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var link = _link;
        var bar = new Grid { Padding = new Thickness(18, 4, 10, 8), ColumnSpacing = 8 };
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
            buttons.Add(LinkUi.Button("Edit URL", () => LinkUi.Fire(EditAddressAsync())));
            buttons.Add(LinkUi.Button(_rendersPage ? "Hide page" : "Render page", TogglePage));
        }
        var more = LinkUi.IconButton("", "Link actions", () => { });
        var menu = new MenuFlyout();
        menu.Items.Add(LinkUi.MenuItem("Copy URL", "", () => LinkUi.CopyText(link.Link.Address)));
        menu.Items.Add(LinkUi.MenuItem("Open in browser", "", () => LinkUi.Fire(LinkUi.OpenInBrowserAsync(link.Link.Address))));
        if (!link.Trashed) menu.Items.Add(FolderMenu(link));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(link.Trashed
            ? LinkUi.MenuItem("Restore", "", () => LinkUi.Fire(_host.ToggleTrash()))
            : LinkUi.MenuItem("Move to Trash", "", () => LinkUi.Fire(_host.ToggleTrash())));
        more.Flyout = menu;
        buttons.Add(more);
        for (var index = 0; index < buttons.Count; index++)
        {
            Grid.SetColumn(buttons[index], 2 + index);
            bar.Children.Add(buttons[index]);
        }
        _layout.Children.Add(bar);
        if (ShowsPreview)
        {
            var page = new LivePage(link.Link.Address, Expanded, () =>
            {
                Expanded = !Expanded;
                Render();
            });
            Grid.SetRow(page, 1);
            _layout.Children.Add(page);
        }
        else
        {
            Expanded = false;
        }
        _host.Relayout?.Invoke();
    }

    private void TogglePage()
    {
        _rendersPage = !_rendersPage;
        Expanded = false;
        var map = LinkUi.ReadMap(PreviewFile);
        if (_rendersPage) map[PreferenceKey(_link)] = _link.Link.Address;
        else map.Remove(PreferenceKey(_link));
        LinkUi.WriteMap(PreviewFile, map);
        Render();
    }

    /// <summary>New link (MacWorkspaceView <c>ask(.link)</c>, the New button in
    /// Links): returns the saved link, or the existing one for the same address.</summary>
    public static async Task<SavedLinkNote?> CreateAsync(XamlRoot xamlRoot, string root)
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
            XamlRoot = xamlRoot,
            Title = "New saved link",
            Content = panel,
            PrimaryButtonText = "Save link",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = (xamlRoot.Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
        };
        SavedLinkNote? created = null;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var text = address.Text;
                var name = title.Text;
                created = await Task.Run(() => SavedLinks.Create(root, text, name));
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
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? created : null;
    }

    /// <summary>Edit URL (<c>MacLinkEditView</c>): saves the note, then moves its managed address card.</summary>
    private async Task EditAddressAsync()
    {
        if (!await _host.SaveNote())
        {
            _host.Report("Save or reload this link's notes before changing its address.");
            return;
        }
        if (XamlRoot is null) return;
        var link = _link;
        var address = await LinkUi.PromptAsync(XamlRoot, "Edit saved link", "Web address", link.Link.Address, "Save URL");
        if (address is null) return;
        var root = _host.Root;
        try
        {
            await Task.Run(() =>
            {
                var content = VaultFiles.ReadText(LinkUi.Full(root, link.Path));
                SavedLinks.UpdateAddress(root, link.Path, content, address);
            });
            await _host.ReloadNote();
            await _host.Changed(link.Path);
        }
        catch (Exception failure) when (failure is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _host.Report(failure.Message);
        }
    }
}
