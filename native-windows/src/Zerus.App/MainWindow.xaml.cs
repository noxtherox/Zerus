using System.Globalization;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Editor;
using Zerus.App.Models;
using Zerus.Core;

namespace Zerus.App;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Windows are not disposable; the token source is disposed when replaced and when the window closes.")]
public sealed partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Current;
    private VaultLibrary? _library;
    private CancellationTokenSource? _loading;
    private NoteSession? _session;
    private int _noteVersion;
    private bool _closingAfterSave;
    private bool _rebuildingSidebar;
    private Dictionary<string, string>? _folderIcons;

    public MainWindow(string? vaultPath = null)
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Zerus.ico"));
        // AppWindow sizes are physical pixels: scale the logical size by the display scale.
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(1360 * scale), (int)(860 * scale)));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)(900 * scale);
            presenter.PreferredMinimumHeight = (int)(560 * scale);
        }

        Closed += (_, _) =>
        {
            _loading?.Dispose();
            _watcher?.Dispose();
        };
        // Coming back to the window is a good moment to look for outside changes.
        Activated += (_, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated)
            {
                _watcher?.Signal();
            }
        };
        AppWindow.Closing += AppWindow_Closing;
        Editor.LinkInvoked += Editor_LinkInvoked;
        Editor.Completion.Notes = () => _library?.All ?? [];
        Editor.Completion.Create = CreateLinkedNoteAsync;
        InitializeEditorChrome();
        InitializePreferences();
        AddFileShortcuts();
        AddTabShortcuts();
        AddFindShortcuts();
        InitializeInspector();
        AddSearchShortcuts();
        InitializeLocalAI();
        InitializeSidebar();
        InitializeLayout();
        InitializeVaults();
        InitializeBulk();

        if ((vaultPath is not null && Directory.Exists(vaultPath) ? Path.GetFullPath(vaultPath) : _settings.StartupVault()) is { } startup)
        {
            _ = OpenVaultAsync(startup);
        }
        else
        {
            ShowKnownVaults();
        }
    }

    /// <summary>Offers the CLI's known vaults on the welcome screen. Nothing
    /// opens until one is clicked.</summary>
    private void ShowKnownVaults()
    {
        ShowWelcomeRecents();
        KnownVaults.Children.Clear();
        var recents = RecentVaults.Stored();
        foreach (var (name, path) in AppSettings.KnownVaults())
        {
            if (recents.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
            var label = new StackPanel { Spacing = 2 };
            label.Children.Add(new TextBlock { Text = path, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextTrimming = TextTrimming.CharacterEllipsis });
            label.Children.Add(new TextBlock
            {
                Text = name,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            });
            var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(14, 10, 14, 10) };
            button.Click += async (_, _) => await OpenVaultAsync(path);
            KnownVaults.Children.Add(button);
        }
        if (KnownVaults.Children.Count > 0 && recents.Count > 0)
        {
            KnownVaults.Children.Insert(0, new TextBlock
            {
                Text = "Zerus CLI vaults",
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Opacity = 0.7,
                Margin = new Thickness(4, 0, 0, 0),
            });
        }
    }

    private async void OpenVault_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(AppWindow.Id);
        var result = await picker.PickSingleFolderAsync();
        if (result is not null)
        {
            await OpenVaultAsync(result.Path);
        }
    }

    private async Task OpenVaultAsync(string root)
    {
        if (_loading is { } previous)
        {
            await previous.CancelAsync();
            previous.Dispose();
        }
        var loading = _loading = new CancellationTokenSource();
        SetLoading(true);
        try
        {
            var recovered = await RecoverAsync(root);
            // Warm start: the cached scan now, reconciled with the disk right after (MainWindow.Startup.cs).
            var library = await LoadCachedLibraryAsync(root) ?? await VaultLibrary.LoadAsync(root, loading.Token);
            if (!ReferenceEquals(loading, _loading))
            {
                return;
            }
            _library = library;
            PruneTabSessions(all: true);
            _folderIcons = null;
            StartWatching(library);
            _settings.LastVaultPath = root;
            _settings.Save();
            ShowLibrary(library);
            VaultOpened(library);
            SelectTestCollection();
            RunTestSidebarAction();
            RunBulkTestHook();
            DrainDesktopFiles();
            if (App.Automation && Environment.GetEnvironmentVariable("ZERUS_TEST_SEARCH") is { Length: > 0 } query)
            {
                // UI tests: open Search Everything before the first layout pass.
                OpenSearch();
                SearchQuery.Text = query;
            }
            if (recovered is not null)
            {
                ShowStatus(InfoBarSeverity.Informational, "Interrupted changes", recovered);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            App.Log(error);
            ShowStatus(InfoBarSeverity.Error, "Couldn't open this vault", error.Message);
            if (_library is null)
            {
                SetLoading(false);
            }
        }
    }

    private void SetLoading(bool loading)
    {
        Loading.IsActive = loading;
        WelcomeOpen.IsEnabled = !loading;
        WelcomeNew.IsEnabled = !loading;
        if (loading && _library is null)
        {
            Welcome.Visibility = Visibility.Visible;
        }
    }

    private void ShowLibrary(VaultLibrary library)
    {
        SetLoading(false);
        Welcome.Visibility = Visibility.Collapsed;
        Workspace.Visibility = Visibility.Visible;
        VaultName.Text = library.Name;
        TitleVaultName.Text = library.Name;
        Title = $"{library.Name} – Zerus";
        LoadTabs(library);
        RefreshSidebar(selectKey: null);
        RefreshNotes(selectPath: RestoredNotePath());
        if (library.Unreadable.Count > 0)
        {
            ShowStatus(
                InfoBarSeverity.Warning,
                $"{library.Unreadable.Count} note(s) couldn't be read",
                (library.UnreadableAreAllInvalidText
                    ? "They aren't valid UTF-8 text and were left untouched: "
                    : $"Windows reported: {library.FirstUnreadableError?.Message} They were left untouched: ")
                + string.Join(", ", library.Unreadable.Take(3))
                + (library.Unreadable.Count > 3 ? "…" : string.Empty));
        }
        else
        {
            Status.IsOpen = false;
        }
    }

    /// <summary>Rebuilds the sidebar counts, keeping the selected collection
    /// (or selecting <paramref name="selectKey"/>) without reloading the list.</summary>
    private void RefreshSidebar(string? selectKey)
    {
        InvalidateSearch();
        if (_library is null)
        {
            return;
        }
        selectKey ??= (FolderList.SelectedItem as FolderItem)?.Key;
        var dark = AppSettings.Current.Appearance switch { "dark" => true, "light" => false, _ => SystemIsDark() };
        var palette = dark ? AppSettings.Current.DarkPalette : AppSettings.Current.LightPalette;
        var foreground = ThemePresets.Color(palette, "sidebarFg") ?? (dark ? Windows.UI.Color.FromArgb(255, 0xE4, 0xE4, 0xE7) : Windows.UI.Color.FromArgb(255, 0x26, 0x26, 0x26));
        _folderIcons ??= FolderIcons.Load(_library.Root);
        ApplySidebarPreferences(_library);
        try
        {
            _library.PendingTasks = Zerus.Core.Tasks.TaskStore.Load(_library.Root).Tasks.Count(task => !task.Completed);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
        {
            _library.PendingTasks = 0;
        }
        var folders = _library.BuildFolders(_folderIcons, foreground, _tabs.CollapsedFolders);
        // A collapsed parent stands in for a selected folder that is now hidden.
        if (selectKey is not null && selectKey.StartsWith("folder:", StringComparison.Ordinal) && folders.All(folder => folder.Key != selectKey))
        {
            var hidden = selectKey[7..];
            selectKey = _tabs.CollapsedFolders.Where(folder => hidden.StartsWith(folder + "/", StringComparison.Ordinal)).Select(folder => "folder:" + folder).FirstOrDefault() ?? selectKey;
        }
        var index = Math.Max(folders.FindIndex(folder => folder.Key == selectKey), 0);
        _rebuildingSidebar = true;
        // A fresh collection per change resets the list once instead of per item.
        FolderList.ItemsSource = new BindableItems(folders);
        FolderList.SelectedIndex = index;
        _rebuildingSidebar = false;
    }

    /// <summary>Refills the note list. Keeps <paramref name="selectPath"/>
    /// selected when it is still listed, else the row at
    /// <paramref name="fallbackIndex"/> (clamped).</summary>
    private void RefreshNotes(string? selectPath = null, int fallbackIndex = 0)
    {
        if (_library is null)
        {
            return;
        }
        var notes = new BindableItems(_library.Filter(FolderList.SelectedItem as FolderItem, SearchBox.Text, CollectionFiltersForList()));
        NoteList.ItemsSource = notes;
        NoteCount.Text = notes.Count == 1 ? "1 note" : string.Create(CultureInfo.CurrentCulture, $"{notes.Count} notes");
        ShowQueryResult(notes.Count);
        if (notes.Count > 0)
        {
            var match = selectPath is null ? null : notes.OfType<NoteItem>().FirstOrDefault(item => item.Note.Path == selectPath);
            if (match is not null)
            {
                NoteList.SelectedItem = match;
                NoteList.ScrollIntoView(match);
            }
            else
            {
                NoteList.SelectedIndex = Math.Clamp(fallbackIndex, 0, notes.Count - 1);
            }
        }
        else
        {
            _ = ShowNoteAsync(null);
        }
        RenderCollection();
    }

    private void FolderList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var tasks = FolderList.SelectedItem is FolderItem { Kind: CollectionKind.Tasks };
        var special = FolderList.SelectedItem is FolderItem { IsStandalone: true } item && !tasks ? item.Kind : (CollectionKind?)null;
        ShowTasks(tasks);
        ShowSpecialView(special);
        ApplyCollectionVisibility();
        CloseCompactSidebar();
        if (!_rebuildingSidebar)
        {
            TrackSidebarSelection();
        }
        if (!_rebuildingSidebar && !tasks && special is null)
        {
            RestoreQuery();
            RefreshNotes();
        }
    }

    private TasksView? _tasksView;

    /// <summary>Swaps the note list and editor for the Tasks view.</summary>
    private void ShowTasks(bool show)
    {
        if (_library is not { } library) return;
        if (show)
        {
            if (_tasksView is null || TasksHost.Tag as string != library.Root)
            {
                _tasksView = new TasksView(library.Root, () => library.All, path =>
                {
                    FolderList.SelectedIndex = 0;
                    ActivateNotePath(path);
                });
                TasksHost.Content = _tasksView;
                TasksHost.Tag = library.Root;
            }
            else
            {
                _tasksView.Reload();
            }
        }
        TasksHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ListPane.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        EditorPane.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        if (show) InspectorPane.Visibility = Visibility.Collapsed;
        else if (InspectorButton.IsChecked == true) InspectorPane.Visibility = Visibility.Visible;
    }

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            QueryTyped(sender.Text, submitted: false);
        }
    }

    private void NoteList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (BulkSelectionChanged())
        {
            return;
        }
        var note = (NoteList.SelectedItem as NoteItem)?.Note;
        // Re-selecting the open note after a list refresh keeps the editor as is.
        if (note is not null && _session is { } session && session.RelativePath == note.Path && !_reopenSelected)
        {
            return;
        }
        _reopenRequested = _reopenSelected;
        _reopenSelected = false;
        _ = ShowNoteAsync(note);
    }

    private bool _reopenSelected;

    /// <summary>The selection asked for the note fresh from disk (after an operation rewrote it).</summary>
    private bool _reopenRequested;

    /// <summary>Saves the open note, then opens <paramref name="note"/> fresh from disk.</summary>
    private async Task ShowNoteAsync(ScannedNote? note)
    {
        // Retained text stays open until it is exported (MacWorkspace prepareToLeave).
        if (_session is { DiskChange: not null } retained && !retained.RetainedExportReady && note?.Path != retained.RelativePath)
        {
            // The list shows the retained note again (re-selecting the open note is a no-op).
            if (NoteList.Items.OfType<NoteItem>().FirstOrDefault(item => item.Note.Path == retained.RelativePath) is { } item)
            {
                DispatcherQueue.TryEnqueue(() => NoteList.SelectedItem = item);
            }
            else
            {
                DispatcherQueue.TryEnqueue(() => NoteList.SelectedItem = null);
            }
            if (!_applyingOutsideChanges)
            {
                ShowStatus(InfoBarSeverity.Warning, "Export the retained text first", "This note's text was kept after an outside change. Use Export text… before opening another note.");
            }
            return;
        }
        var version = ++_noteVersion;
        // A note with a tab keeps its session (undo, scroll, caret) for when it comes back.
        var fresh = _reopenRequested;
        _reopenRequested = false;
        if (fresh) await CloseSessionAsync();
        else await LeaveSessionAsync();
        if (version != _noteVersion)
        {
            return;
        }
        NotePane.Visibility = note is null ? Visibility.Collapsed : Visibility.Visible;
        NoSelection.Visibility = note is null ? Visibility.Visible : Visibility.Collapsed;
        if (note is null || _library is null)
        {
            return;
        }
        NoteSession session;
        NoteEditor.ViewState? view = null;
        var kept = fresh ? null : TakeTabSession(note);
        try
        {
            if (kept is { } reuse)
            {
                (session, view) = reuse;
            }
            else
            {
                session = await NoteSession.OpenAsync(_library.Root, note.Path, DispatcherQueue);
                session.StateChanged += (_, _) =>
                {
                    if (!ReferenceEquals(session, _session)) return;
                    UpdateSaveStatus();
                    if (session.State == SaveState.Saved) RefreshInspector();
                };
                session.Saved += (_, saved) => NoteSaved(saved);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
        {
            NotePane.Visibility = Visibility.Collapsed;
            NoSelection.Visibility = Visibility.Visible;
            ShowStatus(InfoBarSeverity.Error, "Couldn't open this note", error.Message);
            return;
        }
        if (version != _noteVersion)
        {
            session.Dispose();
            return;
        }
        _session = session;
        _openedTitles.TryAdd(session.RelativePath, NoteOperations.AppleTitle(session.RelativePath, session.Document.Serialize()));
        CloseFind();
        NotePath.Text = note.Path;
        Editor.Load(session);
        if (view is { } restore) Editor.RestoreView(restore);
        RevealPendingHeading();
        TrackOpenedNote(note.Path);
        RefreshInspector();
        UpdateSaveStatus();
        if (session.RecoveryNotice is { } recovered) ShowStatus(session.RecoveryNeedsReview ? InfoBarSeverity.Warning : InfoBarSeverity.Informational, session.RecoveryNeedsReview ? "Retained drafts" : "Unsaved text restored", recovered);
    }

    private async Task CloseSessionAsync()
    {
        if (_session is not { } session)
        {
            return;
        }
        _session = null;
        Editor.Load(null);
        await session.SaveAsync();
        if (session.State == SaveState.Conflict || session.State == SaveState.Failed)
        {
            ShowStatus(InfoBarSeverity.Error, $"Changes to {session.RelativePath} were not saved", session.LastError ?? string.Empty);
        }
        else if (_openedTitles.Remove(session.RelativePath, out var opened))
        {
            _ = SyncFileNameToTitleAsync(session.RelativePath, opened);
        }
        session.Dispose();
    }

    private void UpdateSaveStatus()
    {
        if (_session is not { } session)
        {
            return;
        }
        var state = session.State switch
        {
            SaveState.Saved => "Saved",
            SaveState.Pending => "Edited",
            SaveState.Saving => "Saving…",
            SaveState.Conflict => "Not saved",
            _ => "Couldn't save – retrying",
        };
        var words = Zerus.Core.Editing.WordCount.Count(session.Document);
        SaveStatus.Text = string.Create(CultureInfo.CurrentCulture, $"{words:N0} {(words == 1 ? "word" : "words")}  ·  {state}");
        // The editor keeps the unsaved text (MacRetainedNoteBanner); Export text… saves a
        // copy, and only then can the saved version replace it. Nothing overwrites the file.
        ConflictBar.IsOpen = session.State is SaveState.Conflict or SaveState.Failed;
        if (session.DiskChange is { } change)
        {
            var ready = session.RetainedExportReady;
            ConflictBar.Title = session.DiskChangeMessage;
            ConflictBar.Message = ready ? "Your current text was exported." : "Export a copy before leaving this retained text.";
            UseSavedButton.Visibility = change == NoteDiskChange.Unavailable ? Visibility.Collapsed : Visibility.Visible;
            UseSavedButton.Content = change == NoteDiskChange.Missing ? "Close retained note" : "Use saved version";
            UseSavedButton.IsEnabled = ready;
            SaveStatus.Text = string.Create(CultureInfo.CurrentCulture, $"{words:N0} {(words == 1 ? "word" : "words")}  ·  {(change == NoteDiskChange.Unavailable ? "Original unavailable — text retained" : "Outside change — text retained")}");
        }
        else
        {
            ConflictBar.Title = session.State == SaveState.Failed ? "Couldn't save – your text is kept here" : "Changed outside Zerus – your text is kept here";
            ConflictBar.Message = session.LastError ?? string.Empty;
            UseSavedButton.Visibility = Visibility.Collapsed;
        }
    }

    private void NoteSaved(ScannedNote saved)
    {
        InvalidateSearch();
        _library?.Replace(saved);
        if (NoteList.ItemsSource is BindableItems items)
        {
            foreach (var item in items.OfType<NoteItem>().Where(item => item.Note.Path == saved.Path))
            {
                item.Update(saved);
            }
        }
    }

    /// <summary>MacRetainedNoteBanner "Use saved version" / "Close retained
    /// note": only after the retained text was exported (retainedExportReady).
    /// Drops the retained text and opens what is saved now: the same note
    /// re-read, the note at its new path, or nothing when it is gone.</summary>
    private async void UseSavedNote_Click(object sender, RoutedEventArgs e)
    {
        if (_session is not { DiskChange: { } change, RetainedExportReady: true } session || _library is not { } library) return;
        var path = session.RelativePath;
        var moved = session.MovedTo;
        session.DiscardRetained();
        if (change is NoteDiskChange.Modified or NoteDiskChange.Replaced && File.Exists(session.AbsolutePath))
        {
            try
            {
                await session.ReloadAsync();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
            {
                ShowStatus(InfoBarSeverity.Error, "Couldn't read the saved version", error.Message);
                return;
            }
            if (!ReferenceEquals(session, _session)) return;
            Editor.Reload();
            UpdateSaveStatus();
            NoteSaved(Vault.ReadNote(session.Root, session.RelativePath));
            return;
        }
        // Moved or removed: close the retained note without writing anything.
        _session = null;
        Editor.Load(null);
        session.Dispose();
        if (moved is not null && library.Find(moved) is not null)
        {
            RetargetTab(path, moved);
            ActivateNotePath(moved);
            return;
        }
        PruneTabs();
        RefreshNotes(selectPath: null, fallbackIndex: NoteList.SelectedIndex);
    }

    private async void Editor_LinkInvoked(object? sender, (string Target, bool IsWiki) link)
    {
        if (!link.IsWiki && TryPreviewLinkedDocument(link.Target)) return;
        if (!link.IsWiki && Uri.TryCreate(link.Target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto")
        {
            await Windows.System.Launcher.LaunchUriAsync(uri);
            return;
        }
        if (FollowHeading(link.Target, link.IsWiki)) return;
        var target = link.IsWiki ? link.Target : Uri.UnescapeDataString(link.Target);
        if (_library?.FindLinkTarget(target) is not { } note)
        {
            // MacWorkspace.openLink: a plain title that names no note offers to
            // create it (MacMissingNoteLinkView); anything else only reports.
            if (!target.StartsWith("zerus:", StringComparison.Ordinal) && target.IndexOfAny(['/', '\\', '#']) < 0
                && NoteOperations.CleanTitle(target) is not null && _library is not null)
            {
                await OfferMissingNoteAsync(target);
                return;
            }
            ShowStatus(InfoBarSeverity.Informational, "Note not found", $"No note matches “{target}”.");
            return;
        }
        if (note.Path == _session?.RelativePath)
        {
            RevealPendingHeading();
            return;
        }
        SearchBox.Text = string.Empty;
        FolderList.SelectedIndex = 0;
        RefreshNotes();
        if (NoteList.ItemsSource is BindableItems items
            && items.OfType<NoteItem>().FirstOrDefault(item => item.Note.Path == note.Path) is { } match)
        {
            NoteList.SelectedItem = match;
            NoteList.ScrollIntoView(match);
        }
    }

    private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closingAfterSave)
        {
            return;
        }
        // Closing the last main window quits Zerus (macOS applicationShouldTerminate):
        // active HTML downloads ask first, as do downloads this window's previews started.
        var quitting = App.OpenWindows.OfType<MainWindow>().All(window => ReferenceEquals(window, this));
        var downloads = Links.HtmlDownloads.Blocks(AppWindow.Id, quitting);
        if (_session is not { HasUnsavedChanges: true } && !downloads)
        {
            return;
        }
        args.Cancel = true;
        if (downloads && !await Links.HtmlDownloads.ConfirmCloseAsync(Content.XamlRoot, AppWindow.Id, quitting))
        {
            return;
        }
        _closingAfterSave = true;
        if (_session is { HasUnsavedChanges: true }) await CloseSessionAsync();
        Close();
    }

    private void ShowStatus(InfoBarSeverity severity, string title, string message)
    {
        Status.Severity = severity;
        Status.Title = title;
        Status.Message = message;
        Status.IsOpen = true;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
}
