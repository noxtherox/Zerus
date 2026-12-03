using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.Core;
using Zerus.Core.Links.Files;

namespace Zerus.App.Links;

/// <summary>
/// The linked document above a note (macOS <c>MacFileHubPane</c>), shown in
/// the main editor wherever a note with a linked document opens: the file's
/// folder, name, connection and size, Open (or Locate) with every file action
/// (Show in File Explorer, Open With, Preview Window, Copy into Vault,
/// Replace, Locate, File Locations, Use Folder Mapping Again, Hide/Show
/// Preview, Reload, backups, Detach, Trash), and a preview (PDF reader, HTML,
/// images, text, shell preview handlers) that can be expanded over the notes,
/// or a Windows thumbnail with Open externally.
/// </summary>
internal sealed partial class FileHubCard : UserControl
{
    private readonly DocumentPaneHost _host;
    private readonly FileMappings _mappings;
    private readonly Grid _layout = new();
    private FileHubNote _note;
    private string? _resolved;
    private string? _resolveIssue;
    private bool _showsDocument = true;

    public FileHubCard(DocumentPaneHost host, FileHubNote note)
    {
        _host = host;
        _note = note;
        _mappings = new FileMappings(LinkUi.DeviceDirectory, host.Root);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, "Linked document");
        Content = _layout;
        Render();
    }

    /// <summary>The note path the card describes.</summary>
    public string NotePath => _note.Path;

    /// <summary>A document preview is shown (the host gives it room).</summary>
    public bool ShowsPreview { get; private set; }

    /// <summary>The preview fills the pane and the notes are hidden.</summary>
    public bool Expanded { get; private set; }

    /// <summary>Resolves the document on this PC, then renders.</summary>
    public async Task LoadAsync()
    {
        var hub = _note.Hub;
        (_resolved, _resolveIssue, _stamp) = await Task.Run(() => Resolve(hub));
        Render();
    }

    /// <summary>What the status line shows of the resolved file: its path,
    /// size and modification time (MacFileHubPreview compares the lease's
    /// canonical path, size and modified date).</summary>
    private (string? Path, long Size, DateTime Modified)? _stamp;

    private (string? Resolved, string? Issue, (string? Path, long Size, DateTime Modified)? Stamp) Resolve(FileHub hub)
    {
        try
        {
            var resolved = _mappings.Resolve(hub);
            var info = new FileInfo(resolved);
            return (resolved, null, info.Exists ? (resolved, info.Length, info.LastWriteTimeUtc) : (resolved, -1, default));
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            return (null, error.Message, null);
        }
    }

    /// <summary>
    /// Re-checks the document after files may have changed outside Zerus
    /// (MacFileHubPane's <c>.check</c> refresh on activation): the status
    /// line (size, “File unavailable”, path, problem) and the preview
    /// update only when the file was moved, replaced, changed size or date,
    /// or became (un)available, so an unchanged preview keeps its page.
    /// </summary>
    public async Task CheckAsync()
    {
        var note = _note;
        var result = await Task.Run(() => Resolve(note.Hub));
        if (!ReferenceEquals(note, _note) || (result.Resolved == _resolved && result.Issue == _resolveIssue && result.Stamp == _stamp)) return;
        (_resolved, _resolveIssue, _stamp) = result;
        Render();
    }

    /// <summary>Shows a newer revision of the same note (after a save or
    /// reload). Body edits keep the card (and its preview) as it is.</summary>
    public async Task UpdateAsync(FileHubNote note)
    {
        var previous = _note;
        _note = note;
        if (note.Hub != previous.Hub) await LoadAsync();
        else if (note.Path != previous.Path || !SafeAttachments(note.Content).SequenceEqual(SafeAttachments(previous.Content))) Render();
    }

    private void Render()
    {
        _layout.Children.Clear();
        _layout.RowDefinitions.Clear();
        _layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var note = _note;
        var hub = note.Hub;

        var header = new Grid { Padding = new Thickness(18, 6, 10, 8), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(HeaderIcon(_resolved, hub.Name));
        var info = new StackPanel { Spacing = 2 };
        var folder = Path.GetDirectoryName(note.Path)?.Replace('\\', '/') ?? string.Empty;
        info.Children.Add(LinkUi.Caption(note.Unfiled ? "Files" : note.Trashed ? "Trash" : folder.Length == 0 ? "Vault root" : folder.Replace("/", " › ", StringComparison.Ordinal)));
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
        _layout.Children.Add(header);

        if (_resolveIssue is not null)
        {
            var problem = new Grid { Padding = new Thickness(18, 0, 14, 8), ColumnSpacing = 8 };
            problem.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            problem.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            problem.Children.Add(LinkUi.Caption("⚠ " + _resolveIssue, 0.85));
            if (!note.Trashed)
            {
                var locate = LinkUi.Button("Locate file…", () => LinkUi.Fire(LocateAsync()));
                Grid.SetColumn(locate, 1);
                problem.Children.Add(locate);
            }
            Grid.SetRow(problem, 1);
            _layout.Children.Add(problem);
        }

        ShowsPreview = false;
        if (_showsDocument && _resolved is { } file && (DocumentPreview.CanPreview(file) || DocumentPreview.CanPreview(hub.Name)))
        {
            ShowsPreview = true;
            var document = new Grid { BorderBrush = LinkUi.Brush("CardStrokeColorDefaultBrush"), BorderThickness = new Thickness(0, 1, 0, 1) };
            document.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            document.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var bar = new Grid { Padding = new Thickness(8, 2, 8, 2) };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.Children.Add(new TextBlock { Text = "Document preview", Style = LinkUi.Style("CaptionTextBlockStyle"), Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
            var expand = LinkUi.Button(Expanded ? "Show notes" : "Expand document", () =>
            {
                Expanded = !Expanded;
                Render();
            });
            Grid.SetColumn(expand, 1);
            bar.Children.Add(expand);
            document.Children.Add(bar);
            var preview = new DocumentPreview(file, hub.Id);
            Grid.SetRow(preview, 1);
            document.Children.Add(preview);
            Grid.SetRow(document, 2);
            _layout.Children.Add(document);
        }
        else
        {
            Expanded = false;
            if (_resolved is { } other && !DocumentPreview.CanPreview(other) && !DocumentPreview.CanPreview(hub.Name))
            {
                var thumbnail = ThumbnailCard(other);
                Grid.SetRow(thumbnail, 2);
                _layout.Children.Add(thumbnail);
            }
        }
        _host.Relayout?.Invoke();
    }

    private static string KindLabel(FileHub hub) => FileHubRows.Connection(hub);

    internal static string Glyph(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".pdf" => "",
        ".html" or ".htm" => "",
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".svg" => "",
        _ => "",
    };

    /// <summary>The split button: Open (or Locate) plus every file action (<c>fileMenu</c>).</summary>
    private StackPanel Actions(FileHubNote note)
    {
        var hub = note.Hub;
        var resolved = _resolved;
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Top };
        Grid.SetColumn(panel, 2);
        panel.Children.Add(resolved is null
            ? LinkUi.Button("Locate File…", () => LinkUi.Fire(LocateAsync()), accent: true)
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
                menu.Items.Add(LinkUi.MenuItem("Copy into Vault…", "", () => LinkUi.Fire(LinkDocumentAsync(resolved, FileStorage.Copy))));
            }
            menu.Items.Add(LinkUi.MenuItem("Replace with Another File…", "", () => LinkUi.Fire(LinkDocumentAsync(null))));
            menu.Items.Add(LinkUi.MenuItem("Locate Original…", "", () => LinkUi.Fire(LocateAsync())));
            menu.Items.Add(LinkUi.MenuItem("File Locations…", "", () => LinkUi.Fire(ShowLocationsAsync())));
            if (hub.Kind == FileHubKind.Location && _mappings.LocatedFile(hub.Id) is not null)
            {
                menu.Items.Add(LinkUi.MenuItem("Use Folder Mapping Again", "", () => LinkUi.Fire(UseFolderMappingAsync())));
            }
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        if (resolved is not null && (DocumentPreview.CanPreview(resolved) || DocumentPreview.CanPreview(hub.Name)))
        {
            menu.Items.Add(LinkUi.MenuItem(_showsDocument ? "Hide Preview" : "Show Preview", _showsDocument ? "" : "", () =>
            {
                _showsDocument = !_showsDocument;
                Expanded = false;
                Render();
            }));
        }
        menu.Items.Add(LinkUi.MenuItem("Reload Preview", "", () => LinkUi.Fire(LoadAsync())));
        foreach (var backup in SafeAttachments(note.Content))
        {
            menu.Items.Add(LinkUi.MenuItem("Open Backup: " + backup.Name, "", () => OpenBackup(backup)));
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        if (!note.Trashed)
        {
            menu.Items.Add(LinkUi.MenuItem("Detach from Note…", "", () => LinkUi.Fire(DetachAsync())));
        }
        menu.Items.Add(note.Trashed
            ? LinkUi.MenuItem("Restore", "", () => LinkUi.Fire(_host.ToggleTrash()))
            : LinkUi.MenuItem("Move to Trash", "", () => LinkUi.Fire(_host.ToggleTrash())));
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
        var full = LinkUi.Full(_host.Root, backup.Path);
        if (!File.Exists(full))
        {
            _host.Report("This backup is unavailable.");
            return;
        }
        if (DocumentPreview.CanPreview(full)) PreviewWindow.Show(full, backup.Id);
        else LinkUi.Fire(OpenAsync(full));
    }

    private async Task OpenAsync(string path)
    {
        if (!await LinkUi.OpenWithDefaultAppAsync(path)) _host.Report("Windows couldn't open this document.");
    }

    /// <summary>Locate Original… (<c>locateFileHub</c>): this PC's copy of the
    /// document; the shared connection is unchanged (promoted later when it
    /// lies in the vault or a mapped location).</summary>
    private async Task LocateAsync()
    {
        var file = await LinkUi.PickFileAsync(_host.Window, "*");
        if (file is null) return;
        try
        {
            var id = _note.Hub.Id;
            await Task.Run(() => _mappings.Locate(id, file));
            await LoadAsync();
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _host.Report(error.Message);
        }
    }

    private async Task UseFolderMappingAsync()
    {
        try
        {
            var id = _note.Hub.Id;
            await Task.Run(() => _mappings.Locate(id, null));
            await LoadAsync();
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _host.Report(error.Message);
        }
    }

    /// <summary>Replace or copy the document (<c>MacFileHubEditor</c>).</summary>
    private async Task LinkDocumentAsync(string? initialSource, FileStorage storage = FileStorage.Copy)
    {
        if (!await _host.SaveNote())
        {
            _host.Report("Save or reload this note before changing its document.");
            return;
        }
        string expected;
        var path = _note.Path;
        try
        {
            expected = await Task.Run(() => VaultFiles.ReadText(LinkUi.Full(_host.Root, path)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _host.Report(error.Message);
            return;
        }
        if (XamlRoot is null) return;
        var saved = await FileHubDialog.ShowAsync(XamlRoot, _host.Window, _host.Root, _mappings, path, expected, initialSource, storage, _host.Folders());
        if (saved is null) return;
        await _host.ReloadNote();
        await _host.Changed(saved);
    }

    private async Task DetachAsync()
    {
        if (XamlRoot is null || !await LinkUi.ConfirmAsync(XamlRoot, "Detach this document?", "The note and its backup attachments stay in place. The original document and existing vault copy are kept.", "Detach document")) return;
        if (!await _host.SaveNote())
        {
            _host.Report("Save or reload this note before detaching its document.");
            return;
        }
        var root = _host.Root;
        var note = _note;
        try
        {
            await Task.Run(() =>
            {
                var content = VaultFiles.ReadText(LinkUi.Full(root, note.Path));
                var plan = FileHubs.Prepare(root, new FileHubRequest { NotePath = note.Path, ExpectedContent = content, Original = FileHub.From(content), Title = note.Title });
                FileHubs.Apply(root, plan);
            });
            await _host.ReloadNote();
            await _host.Changed(note.Path);
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _host.Report(error.Message);
        }
    }

    private async Task ShowLocationsAsync()
    {
        if (XamlRoot is null) return;
        await FileLocationsDialog.ShowAsync(XamlRoot, _host.Window, _host.Root, _mappings);
        await LoadAsync();
    }
}
