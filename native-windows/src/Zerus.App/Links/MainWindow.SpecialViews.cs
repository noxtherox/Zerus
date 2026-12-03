using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Editor;
using Zerus.App.Links;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.Search;

namespace Zerus.App;

/// <summary>
/// Saved links, file notes and external notes in the main window: the
/// External Notes view behind its sidebar row, the Links and Files
/// collections, Link Document… in the note menu, and Search Everything over
/// saved links, file notes and other vault files.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The External Notes view (Links and Files are note collections).</summary>
    private FrameworkElement CreateExternalView()
    {
        FrameworkElement view = new ExternalNotesView(AppWindow.Id, () => _library?.Root, () => _library?.FolderPaths() ?? [], OpenVaultNoteFromView, LinkVaultChanged) { OpenVault = OpenRecentVaultAsync };
        WireLinkFollowing(view);
        if (view is ExternalNotesView external) WireExternalFocus(external);
        return view;
    }

    /// <summary>A view changed vault files (saved link, file note, import):
    /// the watcher picks up visible notes; search must re-index.</summary>
    private void LinkVaultChanged()
    {
        InvalidateSearch();
        _watcher?.Signal();
    }

    /// <summary>Leaves a special view and opens a vault note in the editor.</summary>
    private void OpenVaultNoteFromView(string path)
    {
        if (_library is not { } library) return;
        var note = library.Find(path);
        if (note is null)
        {
            try
            {
                note = Vault.ReadNote(library.Root, path);
                library.Replace(note);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
            {
                ShowStatus(InfoBarSeverity.Error, "Couldn't open this note", error.Message);
                return;
            }
        }
        SearchBox.Text = string.Empty;
        RefreshSidebar(NoteOperations.IsTrashed(path) ? "Trash" : note.Archived ? "Archive" : "All");
        RefreshNotes(selectPath: path);
    }

    /// <summary>Opens a saved link or file note in the Links / Files
    /// collection (its folder when filed, All notes when that row is hidden).</summary>
    private async Task ShowInLinkViewAsync(CollectionKind kind, string path)
    {
        if (_library is not { } library) return;
        library.ReloadManaged();
        if (library.Find(path) is null)
        {
            try
            {
                library.Replace(await Task.Run(() => Vault.ReadNote(library.Root, path)));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
            {
                ShowStatus(InfoBarSeverity.Error, "Couldn't open this note", error.Message);
                return;
            }
        }
        SearchBox.Text = string.Empty;
        var listed = FolderList.ItemsSource is BindableItems folders && folders.OfType<FolderItem>().Any(item => item.Kind == kind);
        var note = library.Find(path)!;
        // Files lists filed file notes too; Links only unfiled saved links.
        var member = !NoteOperations.IsTrashed(path) && (kind == CollectionKind.Files || Zerus.Core.Links.ManagedNotes.Contains(path));
        RefreshSidebar(listed && member ? kind.ToString() : NoteCollectionKey(note));
        await SelectAndOpenAsync(path);
        if (_session?.RelativePath != path) ActivateNotePath(path);
    }

    // ---- Note menu: Link Document… ----

    /// <summary>Adds Link Document… (Replace Document… for a file note) to a
    /// note menu (MacWorkspaceView noteMenu: every note that isn't in the Trash).</summary>
    private void AddLinkDocument(MenuFlyout menu, ScannedNote note)
    {
        var isHub = Zerus.Core.Links.Files.FileHub.From(note.Content) is not null;
        var item = new MenuFlyoutItem { Text = isHub ? "Replace Document…" : "Link Document…", Icon = new FontIcon { Glyph = "" } };
        item.Click += async (_, _) => await LinkDocumentAsync(note);
        menu.Items.Add(item);
    }

    /// <summary>Link Document… for any note: the open one through its session,
    /// another straight from disk.</summary>
    private async Task LinkDocumentAsync(ScannedNote note)
    {
        if (_library is not { } library) return;
        using var busy = BeginBusy();
        if (_session is { } open && open.RelativePath == note.Path)
        {
            await LinkDocumentAsync(open);
            return;
        }
        string content;
        try
        {
            content = await Task.Run(() => VaultFiles.ReadText(note.AbsolutePath));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't link a document", error.Message);
            return;
        }
        var mappings = new Zerus.Core.Links.Files.FileMappings(LinkUi.DeviceDirectory, library.Root);
        var saved = await FileHubDialog.ShowAsync(Content.XamlRoot, AppWindow.Id, library.Root, mappings, note.Path, content, null, Zerus.Core.Links.Files.FileStorage.Copy, library.FolderPaths());
        if (saved is null || !ReferenceEquals(library, _library)) return;
        NoteSaved(await Task.Run(() => Vault.ReadNote(library.Root, note.Path)));
        RefreshNotes(selectPath: (NoteList.SelectedItem as NoteItem)?.Note.Path);
        ShowStatus(InfoBarSeverity.Success, "Document linked", "Its preview is shown above the note.");
    }

    private async Task LinkDocumentAsync(NoteSession session)
    {
        if (_library is not { } library) return;
        using var busy = BeginBusy();
        await session.SaveAsync();
        if (!ReferenceEquals(session, _session) || session.State != SaveState.Saved)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't link a document", "Save or reload your changes first. " + session.LastError);
            return;
        }
        string content;
        try
        {
            content = await Task.Run(() => VaultFiles.ReadText(session.AbsolutePath));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowStatus(InfoBarSeverity.Error, "Couldn't link a document", error.Message);
            return;
        }
        var mappings = new Zerus.Core.Links.Files.FileMappings(LinkUi.DeviceDirectory, library.Root);
        var saved = await FileHubDialog.ShowAsync(Content.XamlRoot, AppWindow.Id, library.Root, mappings, session.RelativePath, content, null, Zerus.Core.Links.Files.FileStorage.Copy, library.FolderPaths());
        if (saved is null || !ReferenceEquals(session, _session)) return;
        await session.ReloadAsync();
        Editor.Reload();
        UpdateSaveStatus();
        NoteSaved(await Task.Run(() => Vault.ReadNote(library.Root, session.RelativePath)));
        await ShowDocumentPaneAsync();
        ShowStatus(InfoBarSeverity.Success, "Document linked", "Its preview is shown above the note.");
    }

    // HTML, PDF and other vault-file links: MainWindow.LinkFollow.cs.

    // ---- Search Everything ----

    private CancellationTokenSource? _fileIndexing;

    /// <summary>Indexes saved links and file notes that the vault scan skips
    /// (<c>.zerus/links</c>, <c>.zerus/files</c>), and starts indexing other
    /// vault files (names, plus text of plain-text formats) in the background.</summary>
    private void IndexLinksAndFiles(VaultLibrary library)
    {
        foreach (var folder in new[] { ".zerus/links", ".zerus/files" })
        {
            var full = LinkUi.Full(library.Root, folder);
            if (!Directory.Exists(full)) continue;
            foreach (var file in Directory.EnumerateFiles(full, "*.md", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    _search.Update(Vault.ReadNote(library.Root, folder + "/" + Path.GetFileName(file)));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
                {
                    App.Log(error);
                }
            }
        }
        _fileIndexing?.Cancel();
        _fileIndexing?.Dispose();
        var cancellation = _fileIndexing = new CancellationTokenSource();
        var root = library.Root;
        ShowSearchIndexStatus("Indexing file contents…", null);
        _ = Task.Run(() => VaultFileSources(root, cancellation.Token), cancellation.Token).ContinueWith(task =>
        {
            if (task.IsCompletedSuccessfully && !cancellation.IsCancellationRequested)
            {
                _search.ReplaceFiles(task.Result);
                DispatcherQueue.TryEnqueue(() =>
                {
                    ReportFileIndex(task.Result);
                    RunSearch();
                });
            }
        }, TaskScheduler.Default);
    }

    private static readonly HashSet<string> TextFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".text", ".csv", ".tsv", ".json", ".jsonl", ".xml", ".html", ".htm", ".css", ".js", ".jsx", ".ts", ".tsx", ".swift", ".py", ".rs", ".go",
        ".java", ".c", ".h", ".cpp", ".hpp", ".m", ".mm", ".sql", ".sh", ".zsh", ".bash", ".yaml", ".yml", ".toml", ".ini", ".log", ".cs", ".ps1", ".markdown",
    };

    /// <summary>Non-Markdown vault files (<c>MacFileSearchIndex</c> limits:
    /// 20 MB per file read, 2 MB of text each, 32 MB in all; hidden folders
    /// skipped). PDFs (by extension or <c>%PDF-</c>) contribute their page text.</summary>
    private static List<SearchFileSource> VaultFileSources(string root, CancellationToken cancellation)
    {
        var files = new List<SearchFileSource>();
        long budget = 32 * 1024 * 1024;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0 && files.Count < 20_000)
        {
            cancellation.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(directory).EnumerateFileSystemInfos().ToList();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var entry in entries)
            {
                if (entry.Name.StartsWith('.') || entry.LinkTarget is not null) continue;
                if (entry is DirectoryInfo)
                {
                    pending.Push(entry.FullName);
                    continue;
                }
                // Only .md files are notes; .markdown files are vault files (VaultFiles.scan).
                if (Zerus.Core.Vault.IsNoteFileName(entry.Name)) continue;
                var relative = Path.GetRelativePath(root, entry.FullName).Replace(Path.DirectorySeparatorChar, '/');
                var info = (FileInfo)entry;
                var modified = new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds();
                string content = string.Empty;
                string? issue = null;
                var pdf = !TextFormats.Contains(info.Extension) && Zerus.Core.Search.PdfText.IsPdf(info.FullName);
                if (!TextFormats.Contains(info.Extension) && !pdf)
                {
                    issue = "Filename only: content search is not available for this format.";
                }
                else if (info.Length > 20 * 1024 * 1024)
                {
                    issue = "Filename only: the file exceeds the 20 MB search read limit.";
                }
                else if (budget <= 0)
                {
                    issue = "Filename only: the 32 MB search text budget was reached. Use the file’s own search.";
                }
                else if (pdf)
                {
                    try
                    {
                        var text = Zerus.Core.Search.PdfText.Extract(info.FullName, cancellation);
                        var after = new FileInfo(info.FullName);
                        if (!after.Exists || after.Length != info.Length || new DateTimeOffset(after.LastWriteTimeUtc).ToUnixTimeMilliseconds() != modified)
                        {
                            issue = "Filename only: the file changed while indexing. Refresh to retry.";
                        }
                        else
                        {
                            budget -= text.Length;
                            content = text;
                        }
                    }
                    catch (Exception error) when (error is Zerus.Core.Search.SearchFileException or IOException or UnauthorizedAccessException)
                    {
                        issue = "Filename only: " + error.Message;
                    }
                }
                else
                {
                    try
                    {
                        var bytes = File.ReadAllBytes(info.FullName);
                        var text = new System.Text.UTF8Encoding(false, false).GetString(bytes, 0, Math.Min(bytes.Length, 2 * 1024 * 1024));
                        if (info.Extension.ToLowerInvariant() is ".html" or ".htm") text = System.Text.RegularExpressions.Regex.Replace(text, "<[^>]*>", " ", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(2));
                        budget -= text.Length;
                        content = text;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.RegularExpressions.RegexMatchTimeoutException)
                    {
                        issue = "Filename only: " + error.Message;
                    }
                }
                files.Add(new SearchFileSource(relative, modified, content, issue));
            }
        }
        return files;
    }

    /// <summary>Opens a saved link or file note in its collection, and a
    /// vault file in the preview window. Returns false for other results.</summary>
    private bool TryOpenLinkHit(SearchHit hit)
    {
        if (_library is not { } library) return false;
        switch (hit.Item.Target)
        {
            case SearchTarget.Note when hit.Item.Kind == Zerus.Core.Search.SearchKind.Links:
                LinkUi.Fire(ShowInLinkViewAsync(CollectionKind.Links, hit.Item.TargetId));
                return true;
            case SearchTarget.Note when hit.Item.Kind == Zerus.Core.Search.SearchKind.Files:
                LinkUi.Fire(ShowInLinkViewAsync(CollectionKind.Files, hit.Item.TargetId));
                return true;
            case SearchTarget.File:
                // Any file previews (MacSearchView openedFile): the reader, a
                // Windows preview handler, or a card with Open externally.
                PreviewWindow.Show(LinkUi.Full(library.Root, hit.Item.TargetId), hit.Item.TargetId);
                return true;
            default:
                return false;
        }
    }
}
