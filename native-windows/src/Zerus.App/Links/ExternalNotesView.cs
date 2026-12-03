using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Editor;
using Zerus.Core;
using Zerus.Core.Links.External;
using Zerus.Core.Links.Files;

namespace Zerus.App.Links;

/// <summary>
/// External notes (<c>MacExternalNotesView</c>/<c>MacExternalEditor</c>):
/// Markdown files outside the vault edited in place with the note editor.
/// The list of files, recovery drafts and pending moves stay on this PC
/// (<see cref="LinkUi.ExternalDirectory"/>); every save compares the file
/// with the bytes it was read as. Files can be copied or moved into the
/// open vault after a review.
/// </summary>
internal sealed partial class ExternalNotesView : UserControl
{
    private readonly Microsoft.UI.WindowId _window;
    private readonly Func<string?> _vaultRoot;
    private readonly Func<IReadOnlyList<string>> _folders;
    private readonly Action<string> _openVaultNote;
    private readonly Action _vaultChanged;
    private readonly ExternalNotes _store = new(LinkUi.ExternalDirectory);
    private readonly ExternalMoveStore _moves = new(Path.Combine(LinkUi.ExternalDirectory, "Moves"));
    private readonly ListView _list = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly AutoSuggestBox _search = new() { PlaceholderText = "Search filenames or paths", QueryIcon = new SymbolIcon(Symbol.Find) };
    private readonly TextBlock _issue = LinkUi.Caption(string.Empty, 1);
    private readonly Grid _detail = new();
    private readonly NoteEditor _editor = new() { FullSource = true };
    private readonly TextBlock _status = new() { Style = LinkUi.Style("CaptionTextBlockStyle"), Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _editorIssue = LinkUi.Caption(string.Empty, 1);
    private readonly InfoBar _recovery = new() { Severity = InfoBarSeverity.Informational, IsClosable = false, Title = "Recovery draft" };
    private readonly InfoBar _conflict = new() { Severity = InfoBarSeverity.Warning, IsClosable = false, Title = "Not saved" };
    private IReadOnlyList<ExternalEntry> _entries = [];
    private IReadOnlyList<ExternalMoveRecord> _pending = [];
    private ExternalSnapshot? _snapshot;
    private ExternalDraft? _draft;
    private NoteSession? _session;
    private bool _filling;

    /// <summary>The editor alone, without the file list: the editor that
    /// Search Everything opens over its panel (MacSearchView's external
    /// editor sheet), with the same saving, drafts and recovery.</summary>
    public bool Standalone { get; }

    /// <summary>Done in the standalone editor (MacExternalEditor's Done).</summary>
    public event EventHandler? DoneRequested;

    public ExternalNotesView(Microsoft.UI.WindowId window, Func<string?> vaultRoot, Func<IReadOnlyList<string>> folders, Action<string> openVaultNote, Action vaultChanged, bool standalone = false)
    {
        Standalone = standalone;
        _refreshTimer = DispatcherQueue.CreateTimer();
        _refreshTimer.Interval = ExternalEditing.RefreshInterval;
        _refreshTimer.IsRepeating = true;
        _refreshTimer.Tick += async (_, _) => await RefreshOpenAsync();
        _draftTimer = DispatcherQueue.CreateTimer();
        _draftTimer.Interval = TimeSpan.FromMilliseconds(300);
        _draftTimer.IsRepeating = false;
        _draftTimer.Tick += async (_, _) => await KeepEditedDraftAsync();
        _window = window;
        _vaultRoot = vaultRoot;
        _folders = folders;
        _openVaultNote = openVaultNote;
        _vaultChanged = vaultChanged;
        _issue.Foreground = LinkUi.Brush("SystemFillColorCriticalBrush");
        _editorIssue.Foreground = LinkUi.Brush("SystemFillColorCriticalBrush");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_list, "External notes");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_search, "Search external notes");
        _search.TextChanged += (_, _) => Fill();
        _list.SelectionChanged += async (_, _) =>
        {
            if (_filling) return;
            switch ((_list.SelectedItem as ListViewItem)?.Tag)
            {
                case ExternalEntry entry:
                    await OpenEntryAsync(entry);
                    break;
                case ExternalMoveRecord record:
                    await ReviewPendingAsync(record);
                    break;
            }
        };
        _editor.ChooseImageProject = ChooseProjectAsync;
        _editor.LinkInvoked += async (_, link) =>
        {
            if (FollowLink is { } follow) await follow(link.Target, link.IsWiki, _editor);
            else if (!link.IsWiki) await LinkUi.OpenInBrowserAsync(link.Target);
        };

        var header = new Grid { ColumnSpacing = 6, RowSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(LinkUi.Heading("External notes"));
        var refresh = LinkUi.IconButton("", "Refresh", () => Reload());
        Grid.SetColumn(refresh, 1);
        header.Children.Add(refresh);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(LinkUi.Button("New Markdown file…", () => LinkUi.Fire(CreateFileAsync())));
        actions.Children.Add(LinkUi.Button("Connect Markdown…", () => LinkUi.Fire(ConnectAsync(null)), accent: true));
        var side = new Grid { Padding = new Thickness(12, 12, 8, 0), RowSpacing = 8, Background = LinkUi.Brush("LayerFillColorDefaultBrush") };
        for (var row = 0; row < 6; row++) side.RowDefinitions.Add(new RowDefinition { Height = row == 4 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        side.Children.Add(header);
        Grid.SetRow(actions, 1);
        side.Children.Add(actions);
        Grid.SetRow(_search, 2);
        side.Children.Add(_search);
        Grid.SetRow(_issue, 3);
        side.Children.Add(_issue);
        Grid.SetRow(_list, 4);
        side.Children.Add(_list);
        var footer = LinkUi.Caption("Original files stay outside the vault. Stop tracking keeps the file. Connections and recovery drafts stay on this PC.");
        footer.Margin = new Thickness(4, 4, 4, 10);
        Grid.SetRow(footer, 5);
        side.Children.Add(footer);

        var layout = new Grid();
        _detail.BorderBrush = LinkUi.Brush("CardStrokeColorDefaultBrush");
        _detail.Background = LinkUi.Brush("LayerFillColorDefaultBrush");
        if (standalone)
        {
            // The list's problems show above the editor.
            var column = new Grid();
            column.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _issue.Margin = new Thickness(16, 8, 16, 0);
            column.Children.Add(_issue);
            Grid.SetRow(_detail, 1);
            column.Children.Add(_detail);
            layout.Children.Add(column);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, "External note editor");
        }
        else
        {
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(340) });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            layout.Children.Add(side);
            _detail.BorderThickness = new Thickness(1, 1, 0, 0);
            Grid.SetColumn(_detail, 1);
            layout.Children.Add(_detail);
        }
        Content = layout;
        RenderDetail();
        Loaded += (_, _) =>
        {
            MovesChanged += OnMovesChanged;
            Reload();
        };
        Unloaded += (_, _) => MovesChanged -= OnMovesChanged;
    }

    /// <summary>Raised after a pending move changed, so every external notes
    /// view (including the one of a vault opened from the move sheet) re-reads
    /// its pending rows.</summary>
    private static event Action? MovesChanged;

    private void OnMovesChanged() => Reload();

    private static void NotifyMovesChanged() => MovesChanged?.Invoke();

    /// <summary>Re-reads the tracked files and pending moves.</summary>
    public void Reload(Guid? select = null)
    {
        try
        {
            _entries = _store.Entries();
            _pending = _moves.Pending();
            _issue.Text = string.Empty;
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _issue.Text = error.Message;
        }
        Fill(select ?? _snapshot?.Entry.Id);
    }

    private void Fill(Guid? select = null)
    {
        var query = _search.Text.Trim();
        _filling = true;
        _list.Items.Clear();
        foreach (var record in _pending)
        {
            _list.Items.Add(LinkUi.Row("Pending move: " + record.SourceName, record.DestinationPath + " · Review…", record, ""));
        }
        foreach (var entry in _entries.Where(entry => query.Length == 0 || entry.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) || entry.Path.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
        {
            var item = LinkUi.Row(entry.Name, entry.Path, entry, "");
            item.ContextFlyout = EntryMenu(entry);
            _list.Items.Add(item);
        }
        _list.SelectedItem = _list.Items.OfType<ListViewItem>().FirstOrDefault(item => item.Tag is ExternalEntry entry && entry.Id == select);
        _filling = false;
        if (_list.Items.Count == 0)
        {
            _issue.Text = _issue.Text.Length > 0 ? _issue.Text : string.Empty;
        }
    }

    private MenuFlyout EntryMenu(ExternalEntry entry)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(LinkUi.MenuItem("Recovery draft…", "", () => LinkUi.Fire(ShowDraftAsync(entry))));
        menu.Items.Add(LinkUi.MenuItem("Locate original…", "", () => LinkUi.Fire(ConnectAsync(entry))));
        menu.Items.Add(LinkUi.MenuItem("Show in File Explorer", "", () => LinkUi.ShowInExplorer(entry.Path)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(LinkUi.MenuItem("Stop tracking…", "", () => LinkUi.Fire(ForgetAsync(entry))));
        return menu;
    }

    /// <summary>Before the window closes (MacExternalNoteSession
    /// <c>checkpoint</c>): saves to the original, and when that isn't
    /// possible keeps the current text as this PC's recovery draft. Returns
    /// the refusal when the draft can't be kept either; the editor stays open.</summary>
    public async Task<string?> PrepareToCloseAsync()
    {
        if (_session is not { } session) return null;
        await session.SaveAsync();
        if (!ReferenceEquals(session, _session) || (session.State is SaveState.Saved && !session.HasUnsavedChanges)) return null;
        if (_snapshot is not { } snapshot) return "The external draft could not be kept. Export it before closing.";
        var content = session.Document.Serialize();
        if (_draft is { } kept && kept.NoteId == snapshot.Entry.Id && kept.Content == content) return null;
        try
        {
            await KeepDraftAsync(ExternalDraft.Create(snapshot.Entry.Id, snapshot.Entry.Name, ExternalEditing.DraftBaseline(snapshot, _draft, session.State == SaveState.Conflict), content));
            return null;
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _editorIssue.Text = error.Message;
            return "The external draft could not be kept. Export it before closing.";
        }
    }

    /// <summary>Saves pending edits before the view is hidden or the window closes.</summary>
    public async Task<string?> CloseAsync()
    {
        if (_session is not { } session) return null;
        await session.SaveAsync();
        if (session.State is SaveState.Conflict or SaveState.Failed || session.HasUnsavedChanges)
        {
            // Keep the unsaved text as this PC's recovery draft before closing.
            await PrepareToCloseAsync();
        }
        if (!ReferenceEquals(session, _session)) return null;
        var failure = session.State is SaveState.Conflict or SaveState.Failed ? $"Changes to {session.RelativePath} were not saved; a recovery draft is kept on this PC. {session.LastError}" : null;
        DropSession();
        _snapshot = null;
        _draft = null;
        return failure;
    }

    /// <summary>Closes the editor's session (its claim on the file, the
    /// re-read and draft timers) without saving.</summary>
    private void DropSession()
    {
        _refreshTimer.Stop();
        _draftTimer.Stop();
        if (_session is not { } session) return;
        _session = null;
        _editor.Load(null);
        _editor.ToolbarAccessory = null;
        session.Dispose();
        if (_snapshot is { } snapshot) ExternalEditorClaims.Release(snapshot.Entry.Id, this);
    }

    // ---- Connecting files ----

    private async Task ConnectAsync(ExternalEntry? replacing)
    {
        var file = await LinkUi.PickFileAsync(_window, ".md", ".markdown");
        if (file is null) return;
        await OpenSelectedAsync(file, replacing);
    }

    private async Task OpenSelectedAsync(string file, ExternalEntry? replacing)
    {
        // A file inside the open vault opens as a vault note.
        if (replacing is null && _vaultRoot() is { } root)
        {
            var canonical = FileMappings.CanonicalPath(file);
            var vault = FileMappings.CanonicalPath(root) + Path.DirectorySeparatorChar;
            if (canonical.StartsWith(vault, StringComparison.OrdinalIgnoreCase))
            {
                _openVaultNote(canonical[vault.Length..].Replace(Path.DirectorySeparatorChar, '/'));
                return;
            }
        }
        if (await CloseAsync() is { } failure) _issue.Text = failure;
        try
        {
            var snapshot = await Task.Run(() => replacing is null ? _store.Open(file) : _store.Locate(replacing.Id, file));
            Reload(snapshot.Entry.Id);
            await ShowSnapshotAsync(snapshot);
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _issue.Text = error.Message;
        }
    }

    /// <summary>New Markdown file… : creates <c># Title</c> without replacing anything, then connects it.</summary>
    private async Task CreateFileAsync()
    {
        var path = await LinkUi.PickSaveFileAsync(_window, "Untitled.md", "Markdown", ".md");
        if (path is null) return;
        try
        {
            if (File.Exists(path)) throw new NoteOperationException("Choose a new filename. Existing files can be connected without replacing them.");
            var title = Path.GetFileNameWithoutExtension(path).Replace('\n', ' ');
            await using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            {
                await stream.WriteAsync(LinkUi.Utf8.GetBytes("# " + title + "\n\n"));
            }
            await OpenSelectedAsync(path, null);
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _issue.Text = error.Message;
        }
    }

    private async Task OpenEntryAsync(ExternalEntry entry)
    {
        if (_snapshot?.Entry.Id == entry.Id && _session is not null) return;
        if (FocusOtherEditor(entry.Id)) return;
        if (await CloseAsync() is { } failure) _issue.Text = failure;
        try
        {
            var snapshot = await Task.Run(() => _store.Reopen(entry.Id));
            await ShowSnapshotAsync(snapshot);
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _snapshot = null;
            _editorIssue.Text = error.Message;
            RenderDetail(entry);
        }
    }

    private async Task ForgetAsync(ExternalEntry entry)
    {
        if (!await LinkUi.ConfirmAsync(XamlRoot, "Stop tracking this file?", "The original stays in place. A file with an unsaved recovery draft cannot be removed from this list until that draft is saved or reviewed.", "Stop tracking")) return;
        if (_snapshot?.Entry.Id == entry.Id && await CloseAsync() is { } failure)
        {
            _issue.Text = failure;
            return;
        }
        try
        {
            await Task.Run(() => _store.Forget(entry.Id));
            RenderDetail();
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _issue.Text = error.Message;
        }
        Reload();
    }

    // ---- Editing ----

    private async Task ShowSnapshotAsync(ExternalSnapshot snapshot)
    {
        // One editor per file (MacExternalLibrary keeps a single selected session).
        if (!ExternalEditorClaims.TryClaim(snapshot.Entry.Id, this, out var owner))
        {
            _snapshot = null;
            RenderDetail();
            _issue.Text = OpenElsewhere;
            owner?.FocusRequested?.Invoke();
            return;
        }
        _snapshot = snapshot;
        _editorIssue.Text = string.Empty;
        try
        {
            _draft = await Task.Run(() => _store.Draft(snapshot.Entry.Id));
        }
        catch (NoteOperationException error)
        {
            _draft = null;
            _editorIssue.Text = error.Message;
        }
        var folder = Path.GetDirectoryName(snapshot.Path)!;
        var session = NoteSession.ForExternal(folder, Path.GetFileName(snapshot.Path), snapshot.Content, WriteAsync, DispatcherQueue);
        // MacExternalSession.init: an unsaved recovery draft opens in the
        // editor; one written against bytes the file no longer has is a
        // conflict that blocks saving until it is exported or reloaded.
        var opening = ExternalEditing.Open(snapshot, _draft);
        if (opening.Recovered) session.LoadRecovered(opening.Text, opening.Failure);
        _recoveredAt = opening.Recovered && _draft is { } draft ? ExternalNotesReference + TimeSpan.FromSeconds(draft.Updated) : null;
        _session = session;
        session.StateChanged += (_, _) => UpdateStatus();
        session.ExternalEdited += (_, _) =>
        {
            if (!ReferenceEquals(session, _session)) return;
            _recoveredAt = null;
            _recovery.IsOpen = false;
            _draftTimer.Stop();
            _draftTimer.Start();
        };
        session.Project = await LoadProjectAsync(snapshot);
        _editor.Load(session);
        RenderProjectAccessory();
        RenderDetail(snapshot.Entry);
        UpdateStatus();
        _refreshTimer.Start();
    }

    public const string OpenElsewhere = "This file is open in another editor. Finish there first.";

    /// <summary>When the shown text came from a recovery draft (for the notice).</summary>
    private DateTimeOffset? _recoveredAt;

    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _refreshTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _draftTimer;
    private Task _draftChain = Task.CompletedTask;
    private bool _refreshing;

    /// <summary>Writes a recovery draft (one at a time, replacing the last one kept).</summary>
    private async Task KeepDraftAsync(ExternalDraft next)
    {
        // Writes run one after another (all on the UI thread), each replacing the last kept draft.
        var before = _draftChain;
        var done = new TaskCompletionSource();
        _draftChain = done.Task;
        try
        {
            await before;
            var previous = _draft;
            await Task.Run(() => _store.KeepDraft(next, previous));
            _draft = next;
        }
        finally
        {
            done.SetResult();
        }
    }

    /// <summary>An edit keeps the draft current (<c>changeContent</c> →
    /// <c>keepDraft</c>), also while saving is blocked by a conflict, whose
    /// draft keeps its original baseline.</summary>
    private async Task KeepEditedDraftAsync()
    {
        if (_session is not { } session || _snapshot is not { } snapshot) return;
        var content = session.Document.Serialize();
        if (_draft is { } kept && kept.NoteId == snapshot.Entry.Id && kept.Content == content) return;
        try
        {
            await KeepDraftAsync(ExternalDraft.Create(snapshot.Entry.Id, snapshot.Entry.Name, ExternalEditing.DraftBaseline(snapshot, _draft, session.State == SaveState.Conflict), content));
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            if (ReferenceEquals(session, _session)) _editorIssue.Text = "Recovery draft could not be saved: " + error.Message;
        }
    }

    /// <summary>
    /// MacExternalNotesView re-reads the open file every 8 seconds
    /// (<c>session.refresh</c>): a change made elsewhere is shown when
    /// nothing is unsaved, and is a conflict that keeps the draft and blocks
    /// saving otherwise.
    /// </summary>
    private async Task RefreshOpenAsync()
    {
        if (_refreshing || _session is not { } session || _snapshot is not { } shown || session.State == SaveState.Saving) return;
        _refreshing = true;
        try
        {
            ExternalSnapshot current;
            try
            {
                current = await Task.Run(() => _store.Refresh(shown));
            }
            catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
            {
                if (ReferenceEquals(session, _session)) _editorIssue.Text = error.Message;
                return;
            }
            if (!ReferenceEquals(session, _session) || !ReferenceEquals(shown, _snapshot) || session.State == SaveState.Saving) return;
            switch (ExternalEditing.Refresh(shown, current, session.ExternalDirty))
            {
                case ExternalRefresh.Reload:
                    _snapshot = current;
                    session.ResetExternal(current.Content);
                    _editor.Reload();
                    _editorIssue.Text = string.Empty;
                    UpdateStatus();
                    break;
                case ExternalRefresh.Conflict when session.State != SaveState.Conflict:
                    session.MarkExternalChange(ExternalEditing.ChangedElsewhere);
                    await KeepEditedDraftAsync();
                    break;
            }
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>UI tests: re-reads the open file now instead of after 8 seconds.</summary>
    internal Task RefreshNowAsync() => RefreshOpenAsync();

    /// <summary>The session's writer: keeps a recovery draft, then saves only
    /// when the file still has the bytes it was read as.</summary>
    private async Task WriteAsync(string content)
    {
        if (_snapshot is not { } snapshot) throw new NoteOperationException("This file is no longer open.");
        var pending = ExternalDraft.Create(snapshot.Entry.Id, snapshot.Entry.Name, snapshot.Bytes, content);
        await KeepDraftAsync(pending);
        var saved = await Task.Run(() => _store.Save(snapshot, content));
        _snapshot = saved;
        var clean = ExternalDraft.Create(saved.Entry.Id, saved.Entry.Name, saved.Bytes, content);
        try
        {
            await KeepDraftAsync(clean);
        }
        catch (NoteOperationException error)
        {
            App.Log(error);
        }
    }

    private void UpdateStatus()
    {
        if (_session is not { } session) return;
        _status.Text = session.State switch
        {
            SaveState.Saved => "Saved to the original",
            SaveState.Pending => "Edited",
            SaveState.Saving => "Saving…",
            SaveState.Conflict => "Not saved",
            _ => "Couldn't save – retrying",
        };
        _conflict.IsOpen = session.State == SaveState.Conflict;
        _conflict.Message = session.LastError ?? string.Empty;
    }

    private void RenderDetail(ExternalEntry? entry = null)
    {
        _detail.Children.Clear();
        _detail.RowDefinitions.Clear();
        if (EditorHost.Parent is Panel parent) parent.Children.Remove(EditorHost);
        if (_shownSession != _session) FindBar.Close();
        _shownSession = _session;
        if (entry is null)
        {
            var empty = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 8, MaxWidth = 420 };
            empty.Children.Add(new FontIcon { Glyph = "", FontSize = 40, Opacity = 0.5 });
            empty.Children.Add(new TextBlock { Text = "Your files, in place", HorizontalAlignment = HorizontalAlignment.Center, Style = LinkUi.Style("BodyStrongTextBlockStyle") });
            empty.Children.Add(LinkUi.Caption("Connect a Markdown file to edit its original. Connections and recovery drafts stay on this PC; your file stays where it is."));
            if (Standalone) empty.Children.Add(DoneButton());
            _detail.Children.Add(empty);
            return;
        }
        for (var row = 0; row < 5; row++) _detail.RowDefinitions.Add(new RowDefinition { Height = row == 4 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        var header = new Grid { Padding = new Thickness(16, 12, 12, 8), ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new StackPanel { Spacing = 2 };
        title.Children.Add(new TextBlock { Text = entry.Name, Style = LinkUi.Style("BodyStrongTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis });
        var path = new TextBlock { Text = entry.Path, Style = LinkUi.Style("CaptionTextBlockStyle"), Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis, IsTextSelectionEnabled = true };
        ToolTipService.SetToolTip(path, entry.Path);
        title.Children.Add(path);
        header.Children.Add(title);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Top };
        if (_session is not null)
        {
            var import = new DropDownButton { Content = "Import into vault" };
            var menu = new MenuFlyout();
            var vault = _vaultRoot() is not null;
            var pending = _pending.FirstOrDefault(record => record.SourceId == entry.Id);
            menu.Items.Add(LinkUi.MenuItem("Copy into vault…", "", () => LinkUi.Fire(TransferAsync(ExternalTransferMode.Copy)), vault));
            menu.Items.Add(pending is null
                ? LinkUi.MenuItem("Move into vault…", "", () => _ = TransferAsync(ExternalTransferMode.Move), vault)
                : LinkUi.MenuItem("Finish pending move…", "", () => LinkUi.Fire(ReviewPendingAsync(pending)), vault));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(LinkUi.MenuItem("Choose project folder…", "", () => LinkUi.Fire(ChooseProjectAsync())));
            import.Flyout = menu;
            buttons.Children.Add(import);
            buttons.Children.Add(LinkUi.Button("Reload original…", () => LinkUi.Fire(ReloadOriginalAsync())));
            buttons.Children.Add(LinkUi.Button("Save", () => LinkUi.Fire(_session?.SaveAsync())));
        }
        var more = LinkUi.IconButton("", "Actions for " + entry.Name, () => { });
        more.Flyout = EntryMenu(entry);
        var export = new MenuFlyoutItem { Text = "Export draft…", Icon = new FontIcon { Glyph = "" } };
        export.Click += (_, _) => LinkUi.Fire(ExportDraftAsync(entry));
        ((MenuFlyout)more.Flyout).Items.Insert(1, export);
        buttons.Children.Add(more);
        if (Standalone) buttons.Children.Add(DoneButton());
        Grid.SetColumn(buttons, 1);
        header.Children.Add(buttons);
        _detail.Children.Add(header);

        var statusRow = new Grid { Padding = new Thickness(16, 0, 16, 4) };
        LinkUi.AddTo(statusRow, _editorIssue);
        _status.HorizontalAlignment = HorizontalAlignment.Right;
        LinkUi.AddTo(statusRow, _status);
        Grid.SetRow(statusRow, 1);
        _detail.Children.Add(statusRow);

        // Recovery: a draft with unsaved changes from an earlier session.
        _recovery.Margin = new Thickness(16, 0, 16, 8);
        // The editor shows a recovered draft (MacExternalSession.init); a
        // conflicted one shows the conflict notice below instead.
        _recovery.IsOpen = _recoveredAt is not null && _session is { State: not SaveState.Conflict };
        if (_recovery.IsOpen && _recoveredAt is { } recovered)
        {
            _recovery.Message = $"The editor shows unsaved changes from {Models.DateDisplay.DayTime(recovered.ToLocalTime())}, kept on this PC. Save writes them to the original.";
            var restore = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 12) };
            restore.Children.Add(LinkUi.Button("Export draft…", () => LinkUi.Fire(ExportDraftAsync(entry))));
            restore.Children.Add(LinkUi.Button("Discard draft…", () => LinkUi.Fire(DiscardDraftAsync())));
            _recovery.Content = restore;
        }
        Grid.SetRow(_recovery, 2);
        LinkUi.AddTo(_detail, _recovery);

        _conflict.Margin = new Thickness(16, 0, 16, 8);
        var conflictActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 12) };
        conflictActions.Children.Add(LinkUi.Button("Export draft…", () => LinkUi.Fire(ExportDraftAsync(entry))));
        conflictActions.Children.Add(LinkUi.Button("Reload original…", () => LinkUi.Fire(ReloadOriginalAsync())));
        _conflict.Content = conflictActions;
        Grid.SetRow(_conflict, 3);
        LinkUi.AddTo(_detail, _conflict);

        if (_session is not null)
        {
            Grid.SetRow(EditorHost, 4);
            LinkUi.AddTo(_detail, EditorHost);
        }
        else
        {
            var unavailable = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
            unavailable.Children.Add(LinkUi.Caption("This file couldn't be opened. Locate it again, or review its recovery draft."));
            var locate = LinkUi.Button("Locate original…", () => LinkUi.Fire(ConnectAsync(entry)));
            unavailable.Children.Add(locate);
            Grid.SetRow(unavailable, 4);
            _detail.Children.Add(unavailable);
        }
    }

    private static readonly DateTimeOffset ExternalNotesReference = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Discard draft…: the recovered text leaves the editor and this
    /// PC (<c>reloadDiscardingDraft</c>), after the same review as Reload original….</summary>
    private Task DiscardDraftAsync() => ReloadOriginalAsync();

    /// <summary>
    /// Export draft… (<c>MacExternalDraftExport</c>): the exact bytes of the
    /// draft that is shown (the open editor's text, else the kept recovery
    /// draft, or <paramref name="shown"/> from the draft review), with the
    /// original's byte-order mark, to a separate file. The original, an alias
    /// of it and the private recovery folder are refused, and the copy is
    /// read back before it is reported.
    /// </summary>
    private async Task ExportDraftAsync(ExternalEntry entry, ExternalDraft? shown = null)
    {
        byte[]? bytes = null;
        if (shown is not null)
        {
            bytes = ExternalEditing.Encoded(shown);
        }
        else if (_snapshot is { } open && open.Entry.Id == entry.Id && _session is { } session)
        {
            bytes = open.Encoded(session.Document.Serialize());
        }
        else
        {
            try
            {
                if (await Task.Run(() => _store.Draft(entry.Id)) is { } kept) bytes = ExternalEditing.Encoded(kept);
            }
            catch (NoteOperationException error)
            {
                _editorIssue.Text = error.Message;
                return;
            }
        }
        if (bytes is null)
        {
            _editorIssue.Text = "This file has no recovery draft.";
            return;
        }
        var target = await LinkUi.PickSaveFileAsync(_window, Path.GetFileNameWithoutExtension(entry.Name) + " (draft).md", "Markdown", ".md");
        if (target is null) return;
        await ExportDraftToAsync(entry, bytes, target);
    }

    private async Task ExportDraftToAsync(ExternalEntry entry, byte[] bytes, string target)
    {
        try
        {
            var directory = _store.Directory;
            await Task.Run(() => ExternalDraftExport.Create(bytes, target, entry.Path, directory));
            _editorIssue.Text = string.Empty;
            _status.Text = "Exported draft verified: " + target;
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _editorIssue.Text = error.Message;
        }
    }

    /// <summary>UI tests: Export draft… of the open file to <paramref name="target"/> without a picker.</summary>
    internal Task ExportOpenDraftAsync(string target) =>
        _snapshot is { } open && _session is { } session
            ? ExportDraftToAsync(open.Entry, open.Encoded(session.Document.Serialize()), target)
            : Task.CompletedTask;

    private async Task ShowDraftAsync(ExternalEntry entry)
    {
        ExternalDraft? draft;
        try
        {
            draft = await Task.Run(() => _store.Draft(entry.Id));
        }
        catch (NoteOperationException error)
        {
            _issue.Text = error.Message;
            return;
        }
        var text = draft is null ? "No recovery draft is kept for this file." : draft.HasUnsavedChanges ? draft.Content : "The recovery draft matches the file as last saved.";
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Recovery draft – " + entry.Name,
            Content = new ScrollViewer { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }, MaxHeight = 420 },
            PrimaryButtonText = draft is { HasUnsavedChanges: true } ? "Export draft…" : string.Empty,
            CloseButtonText = "Close",
        };
        // The draft shown here is what is exported, not the open editor's text.
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && draft is not null) await ExportDraftAsync(entry, draft);
    }

    /// <summary>Reload original… / Discard draft… (<c>reloadDiscardingDraft</c>):
    /// after the review, reads the current file, replaces the recovery draft
    /// with a clean one first (a failure keeps the shown draft), then shows
    /// the file. Export the draft before this to keep it.</summary>
    private async Task ReloadOriginalAsync()
    {
        if (_snapshot is not { } snapshot || _session is not { } session) return;
        if (session.ExternalDirty
            && !await LinkUi.ConfirmAsync(XamlRoot, "Discard this draft and reload?", "The editor's unsaved text and its recovery draft on this PC are discarded, and the original is shown as it is now. Export the draft first to keep it.", "Reload original"))
        {
            return;
        }
        if (!ReferenceEquals(session, _session) || !ReferenceEquals(snapshot, _snapshot)) return;
        _draftTimer.Stop();
        try
        {
            var current = await Task.Run(() => _store.Refresh(snapshot));
            if (!ReferenceEquals(session, _session)) return;
            await KeepDraftAsync(ExternalDraft.Create(current.Entry.Id, current.Entry.Name, current.Bytes, current.Content));
            if (!ReferenceEquals(session, _session)) return;
            _snapshot = current;
            _recoveredAt = null;
            session.ResetExternal(current.Content);
            _editor.Reload();
            _editorIssue.Text = string.Empty;
            RenderDetail(current.Entry);
            UpdateStatus();
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _editorIssue.Text = error.Message;
        }
    }

    private async Task<ExternalProject?> LoadProjectAsync(ExternalSnapshot snapshot)
    {
        try
        {
            return await Task.Run(() => _store.Project(snapshot));
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The editor toolbar's external-file actions (MacExternalNotesView):
    /// the project folder that local images resolve through.</summary>
    private void RenderProjectAccessory()
    {
        if (_session is not { } session)
        {
            _editor.ToolbarAccessory = null;
            return;
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (session.Project is { } project)
        {
            var name = new TextBlock { Text = Path.GetFileName(project.Root), Style = LinkUi.Style("CaptionTextBlockStyle"), Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTipService.SetToolTip(name, project.Root);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(name, "Project folder " + project.Root);
            row.Children.Add(name);
        }
        var choose = LinkUi.Button(session.Project is null ? "Choose project folder…" : "Change project folder…", () => LinkUi.Fire(ChooseProjectAsync()));
        ToolTipService.SetToolTip(choose, "Local images and attachments resolve inside the project folder.");
        row.Children.Add(choose);
        _editor.ToolbarAccessory = row;
    }

    private async Task ChooseProjectAsync()
    {
        if (_snapshot is not { } snapshot) return;
        var folder = await LinkUi.PickFolderAsync(_window);
        if (folder is null) return;
        try
        {
            var project = await Task.Run(() => _store.MapProject(snapshot, folder));
            _status.Text = "Project folder: " + folder;
            if (_session is { } session && _snapshot?.Entry.Id == snapshot.Entry.Id)
            {
                session.Project = project;
                _editor.Reload();
                RenderProjectAccessory();
            }
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _editorIssue.Text = error.Message;
        }
    }

    // ---- Copy / move into the vault ----

    /// <summary>Copy / Move into vault (MacExternalTransferView): a folder
    /// or an optional new folder, the review with a Markdown preview, then
    /// the result with Open vault copy.</summary>
    private async Task TransferAsync(ExternalTransferMode mode)
    {
        if (_vaultRoot() is not { } root || _snapshot is null || _session is not { } session) return;
        await session.SaveAsync();
        if (session.State != SaveState.Saved || _snapshot is not { } snapshot)
        {
            _editorIssue.Text = "Save this file before importing it.";
            return;
        }
        var folder = new ComboBox { Header = "Folder", MinWidth = 300 };
        folder.Items.Add(new ComboBoxItem { Content = "Vault root", Tag = string.Empty });
        foreach (var path in _folders().Where(path => !path.Split('/').Any(part => part.StartsWith('.')) && path.Split('/')[0] != "assets").Order(StringComparer.CurrentCultureIgnoreCase))
        {
            folder.Items.Add(new ComboBoxItem { Content = path.Replace("/", " › ", StringComparison.Ordinal), Tag = path });
        }
        folder.SelectedIndex = 0;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(folder, "Destination folder");
        var newFolder = new TextBox { PlaceholderText = "New folder (optional, e.g. Projects/Research)", MinWidth = 300 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(newFolder, "New folder");
        var review = LinkUi.Caption(string.Empty, 0.9);
        review.IsTextSelectionEnabled = true;
        var markdown = new TextBlock
        {
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.Wrap,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(markdown, "Markdown preview");
        var preview = new Expander
        {
            Header = "Preview Markdown",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new ScrollViewer { Content = markdown, MaxHeight = 180 },
            Visibility = Visibility.Collapsed,
        };
        var panel = new StackPanel { Spacing = 10, MinWidth = 460, MaxWidth = 560 };
        panel.Children.Add(new TextBlock { Text = snapshot.Entry.Name, Style = LinkUi.Style("BodyStrongTextBlockStyle") });
        panel.Children.Add(LinkUi.Caption(mode == ExternalTransferMode.Copy
            ? "Create an independent note in the open vault, including its local images and linked files. Save changes to the original before preparing this copy."
            : "Move this Markdown file into the open vault. Review the destination and attachments before removing the original."));
        panel.Children.Add(folder);
        panel.Children.Add(newFolder);
        panel.Children.Add(review);
        panel.Children.Add(preview);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = mode == ExternalTransferMode.Copy ? "Copy into vault" : "Move into vault",
            Content = new ScrollViewer { Content = panel, MaxHeight = 560 },
            PrimaryButtonText = mode == ExternalTransferMode.Copy ? "Copy file" : "Move file",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        ExternalTransferReview? prepared = null;
        var generation = 0;
        string Destination()
        {
            var typed = newFolder.Text.Trim();
            return typed.Length > 0 ? typed : (folder.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;
        }
        async Task Prepare()
        {
            var request = ++generation;
            var target = Destination();
            folder.IsEnabled = newFolder.Text.Trim().Length == 0;
            try
            {
                var result = await Task.Run(() => ExternalTransfer.Prepare(root, snapshot, _store.Project(snapshot), target, mode));
                if (request != generation) return;
                prepared = result;
                var lines = new List<string>
                {
                    "Vault: " + Path.GetFileName(Path.TrimEndingDirectorySeparator(root)),
                    "New note: " + result.Path,
                    "Attachments: " + result.Assets.Count.ToString(System.Globalization.CultureInfo.CurrentCulture),
                    "Total size: " + LinkUi.Size(result.ByteCount),
                    mode == ExternalTransferMode.Copy
                        ? "The copy gets its own note identity. Local images and linked files are copied into the vault; originals stay in place."
                        : "After verifying the vault copy, Zerus removes the reviewed original Markdown file. Its note identity is preserved. Project images and linked files stay in place.",
                };
                lines.AddRange(result.Warnings);
                review.Text = string.Join("\n", lines);
                markdown.Text = result.Content;
                preview.Visibility = Visibility.Visible;
                dialog.IsPrimaryButtonEnabled = true;
            }
            catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
            {
                if (request != generation) return;
                prepared = null;
                review.Text = error.Message;
                preview.Visibility = Visibility.Collapsed;
                dialog.IsPrimaryButtonEnabled = false;
            }
        }
        folder.SelectionChanged += async (_, _) => await Prepare();
        newFolder.TextChanged += async (_, _) => await Prepare();
        await Prepare();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || prepared is not { } reviewed) return;
        await CommitAsync(root, reviewed, dialog.Title as string ?? string.Empty);
    }

    private async Task CommitAsync(string root, ExternalTransferReview review, string title)
    {
        ExternalTransferOutcome outcome;
        try
        {
            outcome = await Task.Run(() => ExternalTransfer.Commit(root, review, _store, _moves));
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            _editorIssue.Text = error.Message;
            return;
        }
        _vaultChanged();
        if (outcome.SourceRemoved || review.Mode == ExternalTransferMode.Move && !outcome.RecoveryPending)
        {
            DropSession();
            _snapshot = null;
            _draft = null;
            RenderDetail();
        }
        Reload();
        NotifyMovesChanged();
        if (await ShowTransferResultAsync(title, root, outcome))
        {
            _openVaultNote(outcome.Path);
        }
    }

    /// <summary>The transfer result (MacExternalTransferView outcome); true
    /// when Open vault copy was chosen.</summary>
    private async Task<bool> ShowTransferResultAsync(string title, string root, ExternalTransferOutcome outcome)
    {
        if (XamlRoot is null) return false;
        var panel = new StackPanel { Spacing = 8, MaxWidth = 520 };
        panel.Children.Add(new TextBlock { Text = "✓ " + (outcome.SourceRemoved ? "Moved into the vault" : "Vault copy saved"), Style = LinkUi.Style("BodyStrongTextBlockStyle") });
        panel.Children.Add(new TextBlock { Text = outcome.Path, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(LinkUi.Caption(outcome.SourceRemoved
            ? "The original Markdown file was removed. Project attachments stay in place."
            : "The original Markdown file and its project attachments stay in place."));
        if (outcome.Message is { } message)
        {
            var warning = LinkUi.Caption(message, 1);
            warning.IsTextSelectionEnabled = true;
            warning.Foreground = LinkUi.Brush("SystemFillColorCautionBrush");
            panel.Children.Add(warning);
        }
        if (outcome.RecoveryPending)
        {
            panel.Children.Add(LinkUi.Caption("Pending moves in External notes keeps the original recovery bytes and the steps still to finish."));
        }
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = panel,
            PrimaryButtonText = "Open vault copy",
            CloseButtonText = "Done",
            DefaultButton = ContentDialogButton.Primary,
        };
        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary) return false;
        // The copy opens only in its destination vault (the open vault may have changed).
        if (_vaultRoot() is not { } current || !string.Equals(FileMappings.CanonicalPath(current), FileMappings.CanonicalPath(root), StringComparison.OrdinalIgnoreCase))
        {
            _issue.Text = "Reopen this copy from its destination vault.";
            return false;
        }
        return true;
    }

    /// <summary>Opens a pending move's destination vault (set by the window).</summary>
    public Func<string, Task>? OpenVault { get; set; }

    private enum PendingChoice { None, Open, Review, Finish, Discard }

    /// <summary>The pending move sheet (MacExternalMoveRecoveryView): open the
    /// destination vault, review the original's removal, keep the vault copy
    /// and close the connection, save the retained original, view it, or
    /// discard the private recovery record.</summary>
    private async Task ReviewPendingAsync(ExternalMoveRecord record)
    {
        string? problem = null;
        while (XamlRoot is not null)
        {
            var choice = await ShowPendingAsync(record, problem);
            problem = null;
            try
            {
                switch (choice)
                {
                    case PendingChoice.Open:
                        if (OpenVault is null) throw new NoteOperationException("The destination vault could not be opened.");
                        await OpenVault(record.DestinationRoot);
                        if (_vaultRoot() is not { } opened || !string.Equals(FileMappings.CanonicalPath(opened), FileMappings.CanonicalPath(record.DestinationRoot), StringComparison.OrdinalIgnoreCase))
                        {
                            throw new NoteOperationException("The destination vault could not be opened.");
                        }
                        continue;
                    case PendingChoice.Review:
                    {
                        var root = _vaultRoot() ?? throw new NoteOperationException("Open this move’s destination vault before continuing.");
                        var source = await Task.Run(() => _store.Reopen(record.SourceId));
                        var review = await Task.Run(() => ExternalTransfer.PreparePendingMove(root, record, source));
                        if (_snapshot?.Entry.Id == record.SourceId) await CloseAsync();
                        await CommitAsync(root, review, "Finish move");
                        return;
                    }
                    case PendingChoice.Finish:
                    {
                        var root = _vaultRoot() ?? throw new NoteOperationException("Open this move’s destination vault before continuing.");
                        await Task.Run(() => ExternalTransfer.FinishPendingMove(root, record, _store, _moves));
                        if (_snapshot?.Entry.Id == record.SourceId) await CloseAsync();
                        RenderDetail();
                        Reload();
                        NotifyMovesChanged();
                        return;
                    }
                    case PendingChoice.Discard:
                        if (!await LinkUi.ConfirmAsync(XamlRoot, "Discard the retained original?", "This permanently removes the private move record and its retained original bytes. The original project files, saved connection and vault copy stay in place. Export the recovery copy first if needed.", "Discard recovery record")) continue;
                        await Task.Run(() => ExternalMoveRecovery.Discard(record, _moves));
                        Reload();
                        NotifyMovesChanged();
                        return;
                    default:
                        return;
                }
            }
            catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
            {
                problem = error.Message;
            }
        }
    }

    private async Task<PendingChoice> ShowPendingAsync(ExternalMoveRecord record, string? problem)
    {
        var choice = PendingChoice.None;
        var removed = record.Phase == ExternalMovePhase.Removed;
        var panel = new StackPanel { Spacing = 10, MaxWidth = 520 };
        panel.Children.Add(new TextBlock { Text = record.SourceName, Style = LinkUi.Style("BodyStrongTextBlockStyle") });
        panel.Children.Add(new TextBlock { Text = "Vault copy: " + record.DestinationPath, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(LinkUi.Caption(removed
            ? "The original was removed. Finish the saved connection after checking the vault copy."
            : "Original recovery bytes are kept on this PC. Review the current original before removing it, or keep both files and close the connection."));
        var issue = new TextBlock { Name = "PendingMoveStatus", Text = problem ?? string.Empty, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = LinkUi.Brush("SystemFillColorCriticalBrush"), Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible };
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "Pending move", Content = new ScrollViewer { Content = panel, MaxHeight = 560 }, CloseButtonText = "Done" };
        void Pick(PendingChoice value)
        {
            choice = value;
            dialog.Hide();
        }
        panel.Children.Add(LinkUi.Button("Open destination vault", () => Pick(PendingChoice.Open)));
        if (!removed && _entries.Any(entry => entry.Id == record.SourceId))
        {
            panel.Children.Add(LinkUi.Button("Review original removal…", () => Pick(PendingChoice.Review)));
        }
        panel.Children.Add(LinkUi.Button(removed ? "Finish saved connection" : "Keep vault copy and close connection", () => Pick(PendingChoice.Finish)));
        panel.Children.Add(LinkUi.Caption("The vault note and every copied attachment are checked before the connection is closed. Any remaining original file stays in place."));
        panel.Children.Add(LinkUi.Button("Save original recovery copy…", () => LinkUi.Fire(ExportPendingAsync())));
        var original = new TextBlock
        {
            Text = ExternalMoveRecovery.RetainedMarkdown(record),
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"),
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.Wrap,
        };
        panel.Children.Add(new Expander
        {
            Header = "Retained original Markdown",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new ScrollViewer { Content = original, MaxHeight = 160 },
        });
        var discard = LinkUi.Button("Discard recovery record…", () => Pick(PendingChoice.Discard));
        discard.Foreground = LinkUi.Brush("SystemFillColorCriticalBrush");
        panel.Children.Add(discard);
        panel.Children.Add(issue);

        async Task ExportPendingAsync()
        {
            // The save picker is not a dialog, so the sheet stays open.
            var target = await LinkUi.PickSaveFileAsync(_window, ExternalMoveRecovery.SuggestedName(record), "Markdown", ".md");
            if (target is null) return;
            try
            {
                await Task.Run(() => ExternalMoveRecovery.ExportOriginal(record, target, _store, _moves));
                issue.Text = "Recovery copy saved to " + target;
                issue.Foreground = LinkUi.Brush("TextFillColorSecondaryBrush");
            }
            catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
            {
                issue.Text = error.Message;
                issue.Foreground = LinkUi.Brush("SystemFillColorCriticalBrush");
            }
            issue.Visibility = Visibility.Visible;
        }

        await dialog.ShowAsync();
        return choice;
    }

    /// <summary>UI tests: connect a file without a picker.</summary>
    public Task ConnectPathAsync(string file) => OpenSelectedAsync(file, null);
}
