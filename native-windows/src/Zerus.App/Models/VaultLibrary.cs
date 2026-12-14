using System.Globalization;
using System.Text;
using Zerus.Core;

namespace Zerus.App.Models;

/// <summary>A note row in the list. Partial so CsWinRT can marshal it under Native AOT.</summary>
public sealed partial class NoteItem(ScannedNote note, bool fileRow = false) : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public ScannedNote Note { get; private set; } = note;
    public string Title => Note.Title;
    private string? _excerpt;
    private Zerus.Core.Links.Files.FileHubRow? _file;
    private bool _fileRead;

    /// <summary>The Files collection's document row (NativeFilesView): the
    /// linked file's name and its connection, instead of the excerpt.</summary>
    private Zerus.Core.Links.Files.FileHubRow? File
    {
        get
        {
            if (!fileRow) return null;
            if (!_fileRead)
            {
                _file = Zerus.Core.Links.Files.FileHubRows.Describe(Note.Path, Note.Content);
                _fileRead = true;
            }
            return _file;
        }
    }

    public Microsoft.UI.Xaml.Visibility FileVisibility => File is null ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;

    /// <summary>A document icon for the linked file's type (the file card's glyphs).</summary>
    public string FileGlyph => File is { Preserved: false } row ? Zerus.App.Links.FileHubCard.Glyph(row.Name) : "";

    public string FileName => File?.Name ?? string.Empty;

    /// <summary>Built when its row is first shown: the list virtualizes rows,
    /// so a refresh costs no more than the rows on screen (the Mac's
    /// progressive note list pages 40 rows for the same reason).</summary>
    public string Excerpt => _excerpt ??= BuildExcerpt(Note);

    /// <summary>Shows a saved revision of the same note without rebuilding the list.</summary>
    public void Update(ScannedNote note)
    {
        Note = note;
        _excerpt = null;
        _fileRead = false;
        foreach (var name in new[] { nameof(Title), nameof(Excerpt), nameof(ExcerptVisibility), nameof(Meta), nameof(FileVisibility), nameof(FileGlyph), nameof(FileName) })
        {
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
        }
    }
    public Microsoft.UI.Xaml.Visibility ExcerptVisibility =>
        File is not null || Excerpt.Length == 0 ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
    public string Folder => Note.Folder.Length == 0 ? "Vault root" : Note.Folder;
    public string Updated => FormatRelative(DateTimeOffset.FromUnixTimeMilliseconds(Note.UpdatedAtMs).ToLocalTime());

    /// <summary>The note's folder and age; a document row shows its connection and location.</summary>
    public string Meta => File is { } row ? $"{row.Connection} · {row.Location} · {Updated}" : $"{Folder} · {Updated}";

    /// <summary>The Mac note row's excerpt (<c>MacCollectionExcerpt</c>, from
    /// <c>NoteDocument.snippet</c>): the body as plain text without level-1
    /// headings, so a setext title's <c>===</c> never shows.</summary>
    private static string BuildExcerpt(ScannedNote note) => Zerus.Core.Search.NoteSnippet.Excerpt(note.Path, note.Content);

    public override string ToString() => Title;

    internal static string FormatRelative(DateTimeOffset time)
    {
        var today = DateTimeOffset.Now.Date;
        var day = time.Date;
        if (day == today) return time.ToString("t", CultureInfo.CurrentCulture);
        if (day == today.AddDays(-1)) return "Yesterday";
        if (day > today.AddDays(-7)) return time.ToString("dddd", CultureInfo.CurrentCulture);
        return DateDisplay.Day(time);
    }
}

public enum CollectionKind
{
    All,
    Pinned,
    Folder,
    Archive,
    Trash,
    Tasks,
    /// <summary>Sidebar shortcuts with views of their own (MainWindow.Shortcuts.cs).</summary>
    Links,
    Files,
    External,
}

/// <summary>A sidebar row: a smart collection or a vault folder.</summary>
public sealed partial class FolderItem(string label, string? path, int depth, int count, string glyph, CollectionKind kind = CollectionKind.Folder)
{
    public string Label { get; } = label;
    /// <summary>Vault-relative folder; null for the smart collections.</summary>
    public string? Path { get; } = path;
    public CollectionKind Kind { get; } = kind;
    public bool IsPinnedCollection => Kind == CollectionKind.Pinned;
    public int Depth { get; } = depth;
    /// <summary>Empty for rows without a count (negative <c>count</c>).</summary>
    public string Count { get; } = count < 0 ? string.Empty : count.ToString(CultureInfo.CurrentCulture);

    /// <summary>Rows that replace the list and editor with a view of their own.
    /// Links and Files are note collections (MacWorkspaceView collectionView).</summary>
    public bool IsStandalone => Kind is CollectionKind.Tasks or CollectionKind.External;

    /// <summary>Kept open in the sidebar (shown even under a collapsed parent).</summary>
    public bool IsKept { get; set; }
    public Microsoft.UI.Xaml.Visibility KeptVisibility => IsKept ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public string Glyph { get; } = glyph;

    /// <summary>The row's icon (folder icon from type-icons.json, emoji, or glyph).</summary>
    public Microsoft.UI.Xaml.FrameworkElement IconElement { get; set; } = new Microsoft.UI.Xaml.Controls.FontIcon { Glyph = glyph, FontSize = 14 };
    public Microsoft.UI.Xaml.Thickness Indent => new(4 + Depth * 14, 0, 0, 0);

    /// <summary>Starts a sidebar group (the vault folders, then Archive and
    /// Trash), shown with a divider above it (Sidebar/SidebarDivider.cs).</summary>
    public bool DividerAbove { get; init; }

    public bool HasChildren { get; set; }
    public bool Collapsed { get; set; }
    public Microsoft.UI.Xaml.Visibility ChevronVisibility => HasChildren ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public string ChevronGlyph => Collapsed ? "" : "";
    public string ChevronName => (Collapsed ? "Expand " : "Collapse ") + Label;

    public override string ToString() => Label;

    /// <summary>Identifies the row across rebuilds, to keep the selection.</summary>
    public string Key => Kind == CollectionKind.Folder ? "folder:" + Path : Kind.ToString();

    public const string AllGlyph = "";
    public const string PinGlyph = "";
    public const string FolderGlyph = "";
    public const string ArchiveGlyph = "";
    public const string TasksGlyph = "";
    public const string TrashGlyph = "";
    public const string LinksGlyph = "";
    public const string FilesGlyph = "";
    public const string ExternalGlyph = "";
}

/// <summary>An opened vault: the scanned notes plus the derived sidebar tree.</summary>
public sealed class VaultLibrary
{
    private readonly List<ScannedNote> _all;

    private VaultLibrary(string root, List<ScannedNote> notes, IReadOnlyList<string> unreadable)
    {
        Root = root;
        Name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(root));
        _all = notes;
        Unreadable = unreadable;
    }

    public string Root { get; }
    public string Name { get; }

    /// <summary>Shown from the startup cache; not yet reconciled with the disk.</summary>
    public bool FromCache { get; set; }

    /// <summary>A library built from <see cref="StartupCache"/> (warm start).</summary>
    public static VaultLibrary Cached(string root, List<ScannedNote> notes, List<string> folders) =>
        new(root, notes, []) { FromCache = true, _diskFolders = folders };

    /// <summary>The folders read from disk by <see cref="RefreshFolders"/>.</summary>
    public IReadOnlyList<string> DiskFolders => _diskFolders;

    /// <summary>Sidebar preferences applied by <see cref="BuildFolders"/>:
    /// folder order and kept-open folders (this PC), hidden shortcut rows.</summary>
    public IReadOnlyList<string> FolderOrder { get; set; } = [];
    public IReadOnlySet<string> KeptFolders { get; set; } = new HashSet<string>();
    public IReadOnlySet<CollectionKind> HiddenShortcuts { get; set; } = new HashSet<CollectionKind>();

    /// <summary>Folders whose list leaves out notes in subfolders ("Hide subtype notes").</summary>
    public IReadOnlySet<string> HideSubtypes { get; set; } = new HashSet<string>();

    /// <summary>Notes shown in "All notes" and folders: not archived, not in the Trash.</summary>
    public IEnumerable<ScannedNote> Notes => _all.Where(IsActive);

    private static bool IsActive(ScannedNote note) => !note.Archived && !NoteOperations.IsTrashed(note.Path);

    /// <summary>Swaps in a note's newly saved revision (same path), or adds it.</summary>
    public void Replace(ScannedNote note)
    {
        var list = Zerus.Core.Links.ManagedNotes.Contains(note.Path) ? Managed : _all;
        var index = list.FindIndex(existing => existing.Path == note.Path);
        if (index >= 0)
        {
            list[index] = note;
        }
        else
        {
            list.Add(note);
        }
    }

    /// <summary>Records that a note moved (Trash/restore) or was deleted.</summary>
    public void Remove(string path) => (Zerus.Core.Links.ManagedNotes.Contains(path) ? Managed : _all).RemoveAll(note => note.Path == path);

    public ScannedNote? Find(string path) => Zerus.Core.Links.ManagedNotes.Contains(path) ? Managed.Find(note => note.Path == path) : _all.Find(note => note.Path == path);

    private List<ScannedNote>? _managed;

    /// <summary>Saved links and file notes under <c>.zerus/</c> (and their
    /// Trash copies), which <see cref="Vault.Scan"/> skips. The Links, Files,
    /// Pinned, Archive and Trash collections list them like the Mac's
    /// inventory; <see cref="All"/>, All notes and the folder tree don't.
    /// Read on first use and by <see cref="ReloadManaged"/>.</summary>
    private List<ScannedNote> Managed => _managed ??= ScanManaged();

    /// <summary>Reads the managed notes from disk (safe off the UI thread).</summary>
    public List<ScannedNote> ScanManaged() => Zerus.Core.Links.ManagedNotes.Scan(Root, (path, error) => App.Log(new IOException($"Couldn't read note {path}", error)));

    /// <summary>Re-reads the managed notes (or takes <paramref name="scanned"/>
    /// from <see cref="ScanManaged"/>); true when any changed.</summary>
    public bool ReloadManaged(List<ScannedNote>? scanned = null)
    {
        var before = _managed;
        _managed = scanned;
        var after = Managed;
        return before is null || before.Count != after.Count
            || !before.Select(note => (note.Path, note.Revision)).Order().SequenceEqual(after.Select(note => (note.Path, note.Revision)).Order());
    }

    /// <summary>Every note a collection can list: <see cref="All"/> plus the managed notes.</summary>
    private IEnumerable<ScannedNote> Inventory => _all.Concat(Managed);

    /// <summary>Whether Trash holds any note (Empty Trash).</summary>
    public bool HasTrashed => Inventory.Any(note => NoteOperations.IsTrashed(note.Path));

    private List<string> _diskFolders = [];

    /// <summary>Open tasks, shown as the Tasks row count (set by the window).</summary>
    public int PendingTasks { get; set; }

    /// <summary>Re-reads the vault's folder tree from disk (hidden folders,
    /// symbolic links and the top-level assets folder are skipped).</summary>
    public void RefreshFolders()
    {
        var folders = new List<string>();
        void Visit(DirectoryInfo directory, string relative, int depth)
        {
            if (depth > 8) return;
            IEnumerable<DirectoryInfo> children;
            try
            {
                children = directory.EnumerateDirectories().ToList();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return;
            }
            foreach (var child in children)
            {
                if (child.Name.StartsWith('.') || (relative.Length == 0 && child.Name.Equals("assets", StringComparison.OrdinalIgnoreCase))
                    || (child.Attributes.HasFlag(FileAttributes.ReparsePoint) && child.LinkTarget is not null))
                {
                    continue;
                }
                var path = relative.Length == 0 ? child.Name : relative + "/" + child.Name;
                folders.Add(path);
                Visit(child, path, depth + 1);
            }
        }
        Visit(new DirectoryInfo(Root), string.Empty, 1);
        _diskFolders = folders;
    }

    /// <summary>Every scanned note, including archived and trashed ones.</summary>
    public IReadOnlyList<ScannedNote> All => _all;

    /// <summary>Every folder that holds notes (outside the Trash), sorted.</summary>
    public List<string> FolderPaths()
    {
        var folders = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var note in _all.Where(note => !NoteOperations.IsTrashed(note.Path)))
        {
            for (var folder = note.Folder; folder.Length > 0; folder = folder.LastIndexOf('/') is var slash and >= 0 ? folder[..slash] : string.Empty)
            {
                folders.Add(folder);
            }
        }
        folders.UnionWith(_diskFolders);
        return [.. folders];
    }

    /// <summary>A copy of the notes keyed by path, for <see cref="Vault.Reconcile"/>.</summary>
    public Dictionary<string, ScannedNote> Snapshot() => _all.ToDictionary(note => note.Path, StringComparer.Ordinal);

    /// <summary>Applies changes found on disk. Returns false when nothing a
    /// reader can see changed (only modification times moved).</summary>
    public bool Apply(VaultChanges changes)
    {
        var visible = changes.Removed.Count > 0;
        foreach (var path in changes.Removed)
        {
            Remove(path);
        }
        foreach (var note in changes.Updated)
        {
            visible |= Find(note.Path)?.Revision != note.Revision;
            Replace(note);
        }
        return visible;
    }

    /// <summary>Resolves a [[wiki link]] target like following it
    /// (NoteReference.targets): a stable id, a vault-relative path (with or
    /// without ".md") or a note title, case-insensitive, over every note
    /// outside the Trash (archived notes included). Null when none or more
    /// than one note matches.</summary>
    public ScannedNote? FindLinkTarget(string target) => Zerus.Core.Links.NoteLinkResolver.Unique(target, LinkCandidates);

    /// <summary>The notes a link can name (the Mac's whole inventory, managed
    /// saved links and file notes included; Trash is skipped by the resolver).</summary>
    public IReadOnlyList<ScannedNote> LinkCandidates => Inventory.ToList();

    public IReadOnlyList<string> Unreadable { get; }

    /// <summary>Why the first unreadable note failed, for the status message.</summary>
    public Exception? FirstUnreadableError { get; private init; }

    /// <summary>True when every unreadable note failed UTF-8 decoding (as
    /// opposed to an I/O error such as a cloud file that didn't download).</summary>
    public bool UnreadableAreAllInvalidText { get; private init; }

    /// <summary>Scans on a background thread. Unreadable notes are skipped and
    /// reported. Notes that failed with an I/O error are retried: iCloud and
    /// OneDrive placeholders can fail on first access while they download.</summary>
    public static Task<VaultLibrary> LoadAsync(string root, CancellationToken cancellation = default) =>
        Task.Run(async () =>
        {
            var failures = new List<(string Path, Exception Error)>();
            var notes = Vault.Scan(root, (path, error) => failures.Add((path, error)), cancellation);
            for (var attempt = 0; attempt < 3 && failures.Any(failure => failure.Error is not DecoderFallbackException); attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(1 + attempt), cancellation).ConfigureAwait(false);
                var retry = failures;
                failures = [];
                foreach (var (path, previous) in retry)
                {
                    if (previous is DecoderFallbackException)
                    {
                        failures.Add((path, previous));
                        continue;
                    }
                    try
                    {
                        notes.Add(Vault.ReadNote(root, path));
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException)
                    {
                        failures.Add((path, error));
                    }
                }
            }
            foreach (var (path, error) in failures)
            {
                App.Log(new IOException($"Couldn't read note {path}", error));
            }
            var library = new VaultLibrary(root, notes, failures.ConvertAll(failure => failure.Path))
            {
                FirstUnreadableError = failures.FirstOrDefault().Error,
                UnreadableAreAllInvalidText = failures.TrueForAll(failure => failure.Error is DecoderFallbackException),
            };
            library.RefreshFolders();
            return library;
        }, cancellation);

    public IEnumerable<NoteItem> Filter(FolderItem? folder, string query, Zerus.Core.Collections.CollectionFilters? filters = null) =>
        Collection(folder, query, filters).Select(note => new NoteItem(note, folder?.Kind == CollectionKind.Files));

    /// <summary>The notes of a sidebar collection through
    /// <see cref="Zerus.Core.Collections.CollectionMembership"/> (Mac
    /// <c>MacNoteCollection.filter</c>): pinned first, then the view's sort
    /// (the default-sort setting when no view filters are given), then path.
    /// "Newest" and "Oldest" use the file creation time.</summary>
    public List<ScannedNote> Collection(FolderItem? folder, string query, Zerus.Core.Collections.CollectionFilters? filters = null)
    {
        filters ??= new Zerus.Core.Collections.CollectionFilters(Zerus.Core.Collections.CollectionFilters.Preferred(AppSettings.Current.DefaultSort));
        var (destination, isFolder) = folder?.Kind switch
        {
            CollectionKind.Pinned => (Zerus.Core.Collections.CollectionMembership.Pinned, false),
            CollectionKind.Archive => (Zerus.Core.Collections.CollectionMembership.Archive, false),
            CollectionKind.Trash => (Zerus.Core.Collections.CollectionMembership.Trash, false),
            CollectionKind.Links => (Zerus.Core.Collections.CollectionMembership.Links, false),
            CollectionKind.Files => (Zerus.Core.Collections.CollectionMembership.Files, false),
            CollectionKind.Folder when folder.Path is { } path => (path, true),
            _ => (Zerus.Core.Collections.CollectionMembership.AllNotes, false),
        };
        return Zerus.Core.Collections.CollectionMembership.Select(Inventory.ToList(), destination, isFolder, filters, query.Trim(), hideSubtypes: isFolder && HideSubtypes.Contains(destination), created: note => Created(note));
    }

    private readonly Dictionary<string, (long Updated, long Created)> _created = new(StringComparer.Ordinal);

    /// <summary>The file's creation time (falling back to its modification
    /// time), cached until the note changes.</summary>
    private long Created(ScannedNote note)
    {
        if (_created.TryGetValue(note.Path, out var cached) && cached.Updated == note.UpdatedAtMs)
        {
            return cached.Created;
        }
        long created;
        try
        {
            var time = File.GetCreationTimeUtc(note.AbsolutePath);
            created = time.Year > 1601 ? new DateTimeOffset(time).ToUnixTimeMilliseconds() : note.UpdatedAtMs;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            created = note.UpdatedAtMs;
        }
        _created[note.Path] = (note.UpdatedAtMs, created);
        return created;
    }

    /// <summary>The sidebar: smart collections, then the folder tree.</summary>
    public List<FolderItem> BuildFolders(Dictionary<string, string>? icons = null, Windows.UI.Color? foreground = null, IReadOnlySet<string>? collapsed = null)
    {
        var items = BuildFolderItems();
        // Mark parents, then hide the descendants of collapsed folders
        // (MacWorkspace.visibleFolders: a kept-open folder stays visible).
        foreach (var item in items.Where(item => item.Kind == CollectionKind.Folder))
        {
            item.HasChildren = items.Any(other => other.Kind == CollectionKind.Folder && other.Path!.StartsWith(item.Path + "/", StringComparison.Ordinal));
            item.Collapsed = item.HasChildren && collapsed?.Contains(item.Path!) == true;
            item.IsKept = KeptFolders.Contains(item.Path!);
        }
        if (collapsed is { Count: > 0 })
        {
            items = items.Where(item => item.Kind != CollectionKind.Folder || item.IsKept
                || !collapsed.Any(folder => item.Path!.StartsWith(folder + "/", StringComparison.Ordinal))).ToList();
        }
        if (icons is not null && foreground is { } colour)
        {
            foreach (var item in items.Where(item => item.Kind == CollectionKind.Folder && item.Path is not null))
            {
                item.IconElement = FolderIcons.Element(icons.GetValueOrDefault(item.Path!), FolderItem.FolderGlyph, colour);
            }
        }
        return items;
    }

    private List<FolderItem> BuildFolderItems()
    {
        var notes = Notes.ToList();
        // Archived notes count in their folders (MacWorkspace.noteCount).
        var counts = new SortedDictionary<string, int>(Zerus.Core.Collections.FolderCounts.Count(_all), StringComparer.CurrentCultureIgnoreCase);
        // Folders without notes are listed too, as on macOS.
        foreach (var folder in _diskFolders)
        {
            counts.TryAdd(folder, 0);
        }
        var items = new List<FolderItem>
        {
            new("All notes", null, 0, notes.Count, FolderItem.AllGlyph, CollectionKind.All),
        };
        var pinned = notes.Count(note => note.Pinned);
        if (pinned > 0)
        {
            items.Add(new FolderItem("Pinned", null, 0, pinned, FolderItem.PinGlyph, CollectionKind.Pinned));
        }
        // Shortcut rows (MacSidebarItem.navigation), each hideable in Settings › Appearance.
        foreach (var (label, glyph, kind, count) in new[]
        {
            ("Tasks", FolderItem.TasksGlyph, CollectionKind.Tasks, PendingTasks),
            ("Links", FolderItem.LinksGlyph, CollectionKind.Links, -1),
            ("Files", FolderItem.FilesGlyph, CollectionKind.Files, -1),
            ("External Notes", FolderItem.ExternalGlyph, CollectionKind.External, -1),
        })
        {
            if (!HiddenShortcuts.Contains(kind)) items.Add(new FolderItem(label, null, 0, count, glyph, kind));
        }
        // Children follow their parent, siblings in this PC's folder order (MacFolderOrdering).
        foreach (var path in new Zerus.Core.FolderOrdering(counts.Keys, FolderOrder).Ordered)
        {
            var count = counts[path];
            var depth = path.Count(character => character == '/');
            var label = path[(path.LastIndexOf('/') + 1)..];
            items.Add(new FolderItem(label, path, depth, count, FolderItem.FolderGlyph) { DividerAbove = items[^1].Kind != CollectionKind.Folder });
        }
        // Archive and Trash are always listed (MacWorkspaceView sidebar), so
        // the Trash menu's Deleted Folders and Revisions stay reachable.
        var archived = Inventory.Count(note => note.Archived && !NoteOperations.IsTrashed(note.Path));
        items.Add(new FolderItem("Archive", null, 0, archived, FolderItem.ArchiveGlyph, CollectionKind.Archive) { DividerAbove = true });
        var trashed = Inventory.Count(note => NoteOperations.IsTrashed(note.Path));
        items.Add(new FolderItem("Trash", null, 0, trashed, FolderItem.TrashGlyph, CollectionKind.Trash));
        return items;
    }
}
