using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core;
using Zerus.Core.Links.Files;

namespace Zerus.App.Links;

/// <summary>
/// The Files hub (macOS Files shortcut, <c>MacFileHubPane</c>): notes beside
/// documents. Lists file notes (<c>.zerus/files/</c> and filed ones); for the
/// selected one shows the connection, a preview (PDF reader, HTML, images,
/// text) above the notes, and Open / Locate / Replace / Copy into vault /
/// Detach / Show in File Explorer / File locations.
/// </summary>
internal sealed partial class FilesView : UserControl
{
    private readonly string _root;
    private readonly Microsoft.UI.WindowId _window;
    private readonly Action _vaultChanged;
    private readonly Func<IReadOnlyList<string>> _folders;
    private readonly FileMappings _mappings;
    private readonly ListView _list = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly AutoSuggestBox _search = new() { PlaceholderText = "Search files", QueryIcon = new SymbolIcon(Symbol.Find) };
    private readonly ToggleSwitch _trash = new() { OnContent = "Trash", OffContent = "Trash", MinWidth = 0 };
    private readonly TextBlock _count = LinkUi.Caption(string.Empty);
    private readonly TextBlock _issue = LinkUi.Caption(string.Empty, 1);
    private readonly Grid _detail = new();
    private readonly VaultNotePane _pane;
    private List<FileHubNote> _notes = [];
    private FileHubNote? _selected;
    private string? _resolved;
    private string? _resolveIssue;
    private bool _showsDocument = true;
    private bool _expanded;
    private bool _filling;

    public FilesView(string root, Microsoft.UI.WindowId window, Action vaultChanged, Func<IReadOnlyList<string>>? folders = null)
    {
        _root = root;
        _window = window;
        _vaultChanged = vaultChanged;
        _folders = folders ?? (() => []);
        _mappings = new FileMappings(LinkUi.DeviceDirectory, root);
        _pane = new VaultNotePane(root);
        _pane.Saved += (_, _) => _vaultChanged();
        _issue.Foreground = LinkUi.Brush("SystemFillColorCriticalBrush");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_list, "File notes");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_trash, "Show file notes in Trash");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_search, "Search files");
        _search.TextChanged += (_, _) => Fill();
        _trash.Toggled += (_, _) => Fill();
        _list.SelectionChanged += async (_, _) =>
        {
            if (!_filling) await SelectAsync((_list.SelectedItem as ListViewItem)?.Tag as FileHubNote);
        };

        var header = new Grid { ColumnSpacing = 6 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(LinkUi.Heading("Files"));
        var locations = LinkUi.IconButton("", "File locations", () => LinkUi.Fire(ShowLocationsAsync()));
        Grid.SetColumn(locations, 1);
        header.Children.Add(locations);
        var add = LinkUi.Button("Add document…", () => LinkUi.Fire(LinkDocumentAsync(null, null)), accent: true);
        Grid.SetColumn(add, 2);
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
        Loaded += async (_, _) => await ReloadAsync();
    }

    public Task<string?> CloseAsync() => _pane.CloseAsync();

    /// <summary>The note open in the view's pane (CLI setup saves it first).</summary>
    internal VaultNotePane NotePane => _pane;

    /// <summary>Re-reads file notes (promoting device-only connections first), keeping the selection.</summary>
    public async Task ReloadAsync(string? select = null)
    {
        select ??= _selected?.Path;
        try
        {
            var promoted = await Task.Run(() => FileHubs.PromoteLocal(_root, _mappings));
            if (promoted.Count > 0) _vaultChanged();
            _notes = await Task.Run(() => FileHubs.All(_root)
                .OrderByDescending(note => File.GetLastWriteTimeUtc(LinkUi.Full(_root, note.Path))).ToList());
            _issue.Text = string.Empty;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
        {
            _issue.Text = "File notes are unavailable: " + error.Message;
            _notes = [];
        }
        if (select is not null && _notes.Find(note => note.Path == select) is { } chosen && chosen.Trashed != _trash.IsOn)
        {
            _filling = true;
            _trash.IsOn = chosen.Trashed;
            _filling = false;
        }
        _selected = null;
        Fill(select);
    }

    public Task ShowAsync(string path) => ReloadAsync(path);

    private void Fill(string? select = null)
    {
        select ??= _selected?.Path;
        var query = _search.Text.Trim();
        var shown = _notes.Where(note => note.Trashed == _trash.IsOn
            && (query.Length == 0 || note.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) || note.Hub.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase))).ToList();
        _filling = true;
        _list.Items.Clear();
        foreach (var note in shown)
        {
            _list.Items.Add(LinkUi.Row(note.Title, note.Hub.Name + " · " + KindLabel(note.Hub), note, Glyph(note.Hub.Name)));
        }
        var match = _list.Items.OfType<ListViewItem>().FirstOrDefault(item => ((FileHubNote)item.Tag).Path == select);
        _list.SelectedItem = match ?? _list.Items.FirstOrDefault();
        _filling = false;
        _count.Text = shown.Count == 1 ? "1 file" : $"{shown.Count} files";
        LinkUi.Fire(SelectAsync((_list.SelectedItem as ListViewItem)?.Tag as FileHubNote, force: true));
    }

    private static string KindLabel(FileHub hub) => hub.Kind switch
    {
        FileHubKind.Vault => hub.Managed ? "Vault copy" : "Vault file connection",
        FileHubKind.Location => "Folder connection",
        _ => "Original connection on this PC",
    };

    private static string Glyph(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".pdf" => "",
        ".html" or ".htm" => "",
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".svg" => "",
        _ => "",
    };

    private async Task SelectAsync(FileHubNote? note, bool force = false)
    {
        var same = note is not null && _selected?.Path == note.Path && _pane.Session?.RelativePath == note.Path;
        _selected = note;
        if (!same)
        {
            if (await _pane.CloseAsync() is { } failure) _issue.Text = failure;
            _expanded = false;
            if (note is not null) await _pane.OpenAsync(note.Path);
        }
        if (!same || force) await ResolveAsync();
        RenderDetail();
    }

    /// <summary>Where the selected note's document is on this PC (<c>FileMappings.Resolve</c>).</summary>
    private async Task ResolveAsync()
    {
        _resolved = null;
        _resolveIssue = null;
        if (_selected is not { } note) return;
        try
        {
            _resolved = await Task.Run(() => _mappings.Resolve(note.Hub));
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _resolveIssue = error.Message;
        }
    }

    private void RenderDetail()
    {
        _detail.Children.Clear();
        _detail.RowDefinitions.Clear();
        if (_pane.Parent is Panel parent) parent.Children.Remove(_pane);
        if (_selected is not { } note)
        {
            var empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 8, MaxWidth = 400 };
            empty.Children.Add(new FontIcon { Glyph = "", FontSize = 40, Opacity = 0.5 });
            empty.Children.Add(new TextBlock { Text = _trash.IsOn ? "No file notes in Trash" : "No document selected", HorizontalAlignment = HorizontalAlignment.Center, Style = LinkUi.Style("BodyStrongTextBlockStyle") });
            empty.Children.Add(LinkUi.Caption("Keep notes beside a document: Add document… copies it into the vault or keeps a connection to the original."));
            _detail.Children.Add(empty);
            return;
        }
        var hub = note.Hub;
        _detail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _detail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _detail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid { Padding = new Thickness(14, 10, 10, 10), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(HeaderIcon(_resolved, hub.Name));
        var info = new StackPanel { Spacing = 2 };
        var folder = Path.GetDirectoryName(note.Path)?.Replace('\\', '/') ?? string.Empty;
        info.Children.Add(LinkUi.Caption(note.Unfiled ? "Files" : note.Trashed ? "Trash" : folder.Replace("/", " › ", StringComparison.Ordinal)));
        info.Children.Add(new TextBlock { Text = hub.Name, Style = LinkUi.Style("BodyStrongTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis });
        long? size = null;
        try { if (_resolved is not null) size = new FileInfo(_resolved).Length; } catch (IOException) { }
        info.Children.Add(LinkUi.Caption(KindLabel(hub) + " · " + (size is { } bytes ? LinkUi.Size(bytes) : "File unavailable")));
        if (_resolved is not null)
        {
            var path = new TextBlock { Text = _resolved, Style = LinkUi.Style("CaptionTextBlockStyle"), Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis, IsTextSelectionEnabled = true };
            ToolTipService.SetToolTip(path, _resolved);
            info.Children.Add(path);
        }
        Grid.SetColumn(info, 1);
        header.Children.Add(info);
        header.Children.Add(Actions(note));
        _detail.Children.Add(header);

        if (_resolveIssue is not null)
        {
            var problem = new Grid { Padding = new Thickness(14, 0, 14, 8), ColumnSpacing = 8 };
            problem.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            problem.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            problem.Children.Add(LinkUi.Caption("⚠ " + _resolveIssue, 0.85));
            if (!note.Trashed)
            {
                var locate = LinkUi.Button("Locate file…", () => LinkUi.Fire(LocateAsync(note)));
                Grid.SetColumn(locate, 1);
                problem.Children.Add(locate);
            }
            Grid.SetRow(problem, 1);
            _detail.Children.Add(problem);
        }

        FrameworkElement body = _pane;
        Grid.SetRow(_pane, 0);
        if (_showsDocument && _resolved is { } file && (DocumentPreview.CanPreview(file) || DocumentPreview.CanPreview(hub.Name)))
        {
            var document = new Grid();
            document.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            document.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var bar = new Grid { Padding = new Thickness(8, 2, 8, 2) };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.Children.Add(new TextBlock { Text = "Document preview", Style = LinkUi.Style("CaptionTextBlockStyle"), Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
            var expand = LinkUi.Button(_expanded ? "Show notes" : "Expand document", () =>
            {
                _expanded = !_expanded;
                RenderDetail();
            });
            Grid.SetColumn(expand, 1);
            bar.Children.Add(expand);
            document.Children.Add(bar);
            var preview = new DocumentPreview(file, hub.Id);
            Grid.SetRow(preview, 1);
            document.Children.Add(preview);
            if (_expanded)
            {
                body = document;
            }
            else
            {
                var split = new Grid();
                split.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.1, GridUnitType.Star), MinHeight = 180 });
                split.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 160 });
                split.Children.Add(document);
                Grid.SetRow(_pane, 1);
                LinkUi.AddTo(split, _pane);
                body = split;
            }
        }
        else if (_resolved is { } other && !DocumentPreview.CanPreview(other) && !DocumentPreview.CanPreview(hub.Name))
        {
            var stacked = new Grid();
            stacked.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            stacked.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            stacked.Children.Add(ThumbnailCard(other));
            Grid.SetRow(_pane, 1);
            LinkUi.AddTo(stacked, _pane);
            body = stacked;
        }
        Grid.SetRow(body, 2);
        LinkUi.AddTo(_detail, body);
    }

    /// <summary>The split button: Open (or Locate) plus every file action (<c>fileMenu</c>).</summary>
    private StackPanel Actions(FileHubNote note)
    {
        var hub = note.Hub;
        var resolved = _resolved;
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Top };
        Grid.SetColumn(panel, 2);
        panel.Children.Add(resolved is null
            ? LinkUi.Button("Locate File…", () => _ = LocateAsync(note), accent: true)
            : LinkUi.Button(OpenLabel(resolved), () => LinkUi.Fire(OpenAsync(resolved)), "Open the document in its default app", accent: true));
        var more = LinkUi.IconButton("", "Document actions", () => { });
        var menu = new MenuFlyout();
        menu.Items.Add(LinkUi.MenuItem("Show in File Explorer", "", () => { if (resolved is not null) LinkUi.ShowInExplorer(resolved); }, resolved is not null));
        if (resolved is not null) AddOpenWith(menu, resolved);
        if (resolved is not null && (Path.GetExtension(resolved).Equals(".pdf", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(resolved).ToLowerInvariant() is ".html" or ".htm" || ShellPreview.Available(resolved)))
        {
            menu.Items.Add(LinkUi.MenuItem("Open in Preview Window", "", () => PreviewWindow.Show(resolved, hub.Id)));
        }
        if (!note.Trashed)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            if (hub.Kind != FileHubKind.Vault && resolved is not null)
            {
                menu.Items.Add(LinkUi.MenuItem("Copy into Vault…", "", () => LinkUi.Fire(LinkDocumentAsync(note, resolved, FileStorage.Copy))));
            }
            menu.Items.Add(LinkUi.MenuItem("Replace with Another File…", "", () => LinkUi.Fire(LinkDocumentAsync(note, null))));
            menu.Items.Add(LinkUi.MenuItem("Locate Original…", "", () => LinkUi.Fire(LocateAsync(note))));
            menu.Items.Add(LinkUi.MenuItem("File Locations…", "", () => LinkUi.Fire(ShowLocationsAsync())));
            if (hub.Kind == FileHubKind.Location && _mappings.LocatedFile(hub.Id) is not null)
            {
                menu.Items.Add(LinkUi.MenuItem("Use Folder Mapping Again", "", () => LinkUi.Fire(UseFolderMappingAsync(note))));
            }
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        if (resolved is not null && (DocumentPreview.CanPreview(resolved) || DocumentPreview.CanPreview(hub.Name)))
        {
            menu.Items.Add(LinkUi.MenuItem(_showsDocument ? "Hide Preview" : "Show Preview", _showsDocument ? "" : "", () =>
            {
                _showsDocument = !_showsDocument;
                _expanded = false;
                RenderDetail();
            }));
        }
        menu.Items.Add(LinkUi.MenuItem("Reload Preview", "", () => LinkUi.Fire(ReloadAsync(note.Path))));
        foreach (var backup in SafeAttachments(note.Content))
        {
            menu.Items.Add(LinkUi.MenuItem("Open Backup: " + backup.Name, "", () => OpenBackup(backup)));
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        if (!note.Trashed)
        {
            menu.Items.Add(LinkUi.MenuItem("Detach from Note…", "", () => LinkUi.Fire(DetachAsync(note))));
        }
        menu.Items.Add(note.Trashed
            ? LinkUi.MenuItem("Restore", "", () => LinkUi.Fire(TrashAsync(note)))
            : LinkUi.MenuItem("Move to Trash", "", () => LinkUi.Fire(TrashAsync(note))));
        more.Flyout = menu;
        panel.Children.Add(more);
        return panel;
    }

    private static List<FileAttachment> SafeAttachments(string content)
    {
        try
        {
            return FileAttachment.All(content);
        }
        catch (NoteOperationException)
        {
            return [];
        }
    }

    private void OpenBackup(FileAttachment backup)
    {
        var full = LinkUi.Full(_root, backup.Path);
        if (!File.Exists(full))
        {
            _issue.Text = "This backup is unavailable.";
            return;
        }
        if (DocumentPreview.CanPreview(full)) PreviewWindow.Show(full, backup.Id);
        else LinkUi.Fire(OpenAsync(full));
    }

    private async Task OpenAsync(string path)
    {
        if (!await LinkUi.OpenWithDefaultAppAsync(path)) _issue.Text = "Windows couldn't open this document.";
    }

    /// <summary>Locate Original… (<c>locateFileHub</c>): this PC's copy of the
    /// document; the shared connection is unchanged (promoted later when it
    /// lies in the vault or a mapped location).</summary>
    private async Task LocateAsync(FileHubNote note)
    {
        var file = await LinkUi.PickFileAsync(_window, "*");
        if (file is null) return;
        try
        {
            await Task.Run(() => _mappings.Locate(note.Hub.Id, file));
            await ReloadAsync(note.Path);
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _issue.Text = error.Message;
        }
    }

    private async Task UseFolderMappingAsync(FileHubNote note)
    {
        try
        {
            await Task.Run(() => _mappings.Locate(note.Hub.Id, null));
            await ReloadAsync(note.Path);
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _issue.Text = error.Message;
        }
    }

    /// <summary>Add, link, replace or copy a document (<c>MacFileHubEditor</c>).</summary>
    public async Task LinkDocumentAsync(FileHubNote? note, string? initialSource, FileStorage storage = FileStorage.Copy)
    {
        if (note is not null && !await _pane.SaveAsync())
        {
            _issue.Text = "Save or reload this note before changing its document.";
            return;
        }
        string? expected = null;
        if (note is not null)
        {
            try
            {
                expected = await Task.Run(() => VaultFiles.ReadText(LinkUi.Full(_root, note.Path)));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _issue.Text = error.Message;
                return;
            }
        }
        var saved = await FileHubDialog.ShowAsync(XamlRoot, _window, _root, _mappings, note?.Path, expected, initialSource, storage, _folders());
        if (saved is null) return;
        _vaultChanged();
        if (note is not null) await _pane.ReloadAsync();
        _trash.IsOn = false;
        await ReloadAsync(saved);
    }

    private async Task DetachAsync(FileHubNote note)
    {
        if (!await LinkUi.ConfirmAsync(XamlRoot, "Detach this document?", "The note and its backup attachments stay in place. The original document and existing vault copy are kept.", "Detach document")) return;
        if (!await _pane.SaveAsync())
        {
            _issue.Text = "Save or reload this note before detaching its document.";
            return;
        }
        try
        {
            await Task.Run(() =>
            {
                var content = VaultFiles.ReadText(LinkUi.Full(_root, note.Path));
                var plan = FileHubs.Prepare(_root, new FileHubRequest { NotePath = note.Path, ExpectedContent = content, Original = FileHub.From(content), Title = note.Title });
                FileHubs.Apply(_root, plan);
            });
            await _pane.ReloadAsync();
            _vaultChanged();
            await ReloadAsync(note.Path);
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _issue.Text = error.Message;
        }
    }

    private async Task TrashAsync(FileHubNote note)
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
                var content = VaultFiles.ReadText(LinkUi.Full(_root, note.Path));
                return NoteOperations.ToggleTrash(_root, note.Path, Metadata.ContentRevision(content));
            });
            _selected = null;
            _vaultChanged();
            await ReloadAsync(note.Trashed ? moved : null);
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException or EditException)
        {
            _issue.Text = error.Message;
            await ReloadAsync(note.Path);
        }
    }

    private async Task ShowLocationsAsync()
    {
        await FileLocationsDialog.ShowAsync(XamlRoot, _window, _root, _mappings);
        await ReloadAsync();
    }
}
