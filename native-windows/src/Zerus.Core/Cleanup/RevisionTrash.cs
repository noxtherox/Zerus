using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Zerus.Core.Cleanup;

/// <summary>A discarded revision of a live note, or of a note whose file
/// is gone (<c>NativeTrashedRevision</c>).</summary>
public sealed record TrashedRevision(string NoteId, NoteRevision Revision, string? NotePath, string Title)
{
    public string Id => NoteId + ":" + Revision.Id;

    /// <summary>Restoring needs the note (the macOS button is disabled otherwise).</summary>
    public bool CanRestore => NotePath is not null;
}

/// <summary>“Recently deleted” (<c>NativeRevisionTrashSnapshot</c>): every
/// note, every revision index, and why permanent cleanup may be blocked.</summary>
public sealed class RevisionTrashSnapshot
{
    public required string Root { get; init; }

    /// <summary>Unsupported or still-syncing revision records. Permanent
    /// cleanup is refused while there are any.</summary>
    public required IReadOnlyList<string> Problems { get; init; }

    /// <summary>Interrupted web revisions (<c>pending.json</c>).</summary>
    public required IReadOnlyList<string> Pending { get; init; }

    /// <summary>Notes in Trash, in path order.</summary>
    public IReadOnlyList<string> TrashedNotes => Notes.Notes.Where(note => note.Trashed).Select(note => note.Path).ToList();

    /// <summary>Discarded revisions, newest deletion first. A trashed note
    /// carries its revisions as a group, so they are not listed here.</summary>
    public IReadOnlyList<TrashedRevision> Entries
    {
        get
        {
            var result = new List<TrashedRevision>();
            foreach (var index in Indexes.Values)
            {
                var matches = Notes.Notes.Where(note => note.StableId == index.NoteId).ToList();
                if (matches.Any(note => note.Trashed)) continue;
                var note = matches.Count == 1 ? matches[0] : null;
                foreach (var revision in index.Revisions.Where(revision => revision.DeletedAt is not null))
                {
                    var title = (note?.Title ?? new AppleNote("Note.md", revision.Content).Title) + " · Revision " + revision.Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    result.Add(new TrashedRevision(index.NoteId, revision, note?.Path, title));
                }
            }
            return result.OrderByDescending(entry => entry.Revision.DeletedAt ?? string.Empty, StringComparer.Ordinal).ToList();
        }
    }

    internal CleanupNotes Notes { get; init; } = null!;
    internal Dictionary<string, RevisionIndex> Indexes { get; init; } = null!;
}

/// <summary>A reviewed permanent deletion of every discarded revision
/// (<c>NativeRevisionTrashPlan</c>).</summary>
public sealed class RevisionTrashPlan
{
    public required IReadOnlyList<TrashedRevision> Deleted { get; init; }
    public required IReadOnlyList<string> RemovedFiles { get; init; }

    public long BytesRemoved => Changes.Where(change => change.After is null && change.Before is not null).Sum(change => (long)change.Before!.Length);

    /// <summary>The macOS confirmation text.</summary>
    public string Summary => $"Permanently remove {Deleted.Count} deleted revisions and {RemovedFiles.Count} unreferenced files. This cannot be undone.";

    internal RevisionTrashSnapshot Snapshot { get; init; } = null!;
    internal List<FileChange> Changes { get; init; } = null!;
    internal HashSet<string> IndexPaths { get; init; } = null!;
}

/// <summary>Restoring one discarded revision (<c>prepareRevision</c> with
/// <c>.restore</c>): the index row loses <c>deletedAt</c> and the note gets a
/// new <c>zerus-revision-transaction</c> token, as the Apple apps write it.</summary>
public sealed class RevisionRestorePlan
{
    public required TrashedRevision Entry { get; init; }
    public required string NotePath { get; init; }

    internal string Root { get; init; } = null!;
    internal string NoteId { get; init; } = null!;
    internal List<FileChange> Changes { get; init; } = null!;
}

/// <summary>
/// Port of native-ios/Sources/NativeRevisionTrash.swift (“Deleted folders
/// and revisions”: list, permanent purge) and the <c>.restore</c> action of
/// <c>prepareRevision</c> (NativeRevisions.swift) used by the macOS
/// Recently deleted window. An interrupted web revision (<c>pending.json</c>)
/// blocks a permanent purge, as on the Mac; restoring first recovers it by
/// the live note (<c>recoverWebRevision</c>), as <c>revisionSnapshot</c> does.
/// </summary>
public static partial class RevisionTrash
{
    public const string RevisionsFolder = ".zerus/revisions/notes";
    internal const string TokenKey = "zerus-revision-transaction";

    public static RevisionTrashSnapshot Snapshot(string root) => CleanupErrors.Run(() =>
    {
        var notes = CleanupNotes.Scan(root);
        var indexes = new Dictionary<string, RevisionIndex>(StringComparer.Ordinal);
        var problems = new List<string>();
        var pending = new List<string>();
        foreach (var directory in Directories(root))
        {
            var id = directory[(directory.LastIndexOf('/') + 1)..];
            if (!Identity().IsMatch(id))
            {
                problems.Add("An unsupported revision folder was preserved: " + directory);
                continue;
            }
            var indexPath = directory + "/index.json";
            var pendingPath = directory + "/pending.json";
            if (VaultTransaction.Exists(VaultTransaction.Full(root, pendingPath))) pending.Add(pendingPath);
            if (!VaultTransaction.Exists(VaultTransaction.Full(root, indexPath))) continue;
            try
            {
                var index = RevisionIndex.Parse(CleanupPaths.Read(root, indexPath)!, id);
                indexes[indexPath] = index;
                var matches = notes.Notes.Where(note => note.StableId == id).ToList();
                if (matches.Count > 1) problems.Add($"More than one note uses revision identity {id}. Resolve the duplicate before cleanup.");
                if (matches.FirstOrDefault() is { } note && index.Object.GetValueOrDefault("commitToken") is string token && token != note.Property(TokenKey))
                {
                    problems.Add($"{note.Title} and its revision index are still syncing. Wait for both files, then reload.");
                }
            }
            catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
            {
                problems.Add($"{indexPath}: {error.Message}");
            }
        }
        return new RevisionTrashSnapshot { Root = root, Notes = notes, Indexes = indexes, Problems = problems, Pending = pending };
    });

    /// <summary><c>prepareRevisionTrashPurge</c>: every discarded revision,
    /// and the revision files nothing else (notes, surviving revisions,
    /// unknown index fields) refers to.</summary>
    public static RevisionTrashPlan PreparePurge(string root, RevisionTrashSnapshot snapshot) => CleanupErrors.Run(() =>
    {
        if (!CleanupPaths.SameRoot(snapshot.Root, root)) throw new NoteOperationException("The vault changed. Reload Recently Deleted.");
        if (snapshot.Problems.Count > 0) throw new NoteOperationException("Some revision records are unsupported. Restore or repair them before permanent cleanup; every original file is kept.");
        if (snapshot.Pending.Count > 0) throw new NoteOperationException("An interrupted revision needs recovery. Open that note’s revisions before permanent cleanup.");
        var current = Snapshot(root);
        if (current.Problems.Count > 0 || current.Pending.Count > 0 || !current.Indexes.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(snapshot.Indexes.Keys)
            || !current.Notes.Bytes.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(snapshot.Notes.Bytes.Keys))
        {
            throw new NoteOperationException("The vault changed. Reload Recently Deleted before reviewing cleanup.");
        }
        var inventory = snapshot.Indexes.Keys.ToHashSet(StringComparer.Ordinal);
        if (!IndexInventory(root).SetEquals(inventory)) throw new NoteOperationException("Revision records changed. Reload Recently Deleted before cleanup.");
        var entries = snapshot.Entries;
        if (entries.Count == 0) throw new NoteOperationException("There are no discarded revisions to delete.");
        var discarded = entries.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
        var retained = snapshot.Notes.Notes.SelectMany(note => Retention.Strings(note.Content)).ToList();
        var candidates = new HashSet<string>(StringComparer.Ordinal);
        var changes = new List<FileChange>();
        foreach (var (path, index) in snapshot.Indexes.OrderBy(pair => pair.Key, RecordJson.Swift))
        {
            var value = index.Object;
            var rows = AppleJson.Objects(value["revisions"])!;
            var remaining = rows.Where(row => !discarded.Contains(index.NoteId + ":" + (string)row["id"]!)).ToList();
            value["revisions"] = remaining.Cast<object?>().ToList();
            byte[] after = index.Bytes;
            if (remaining.Count != rows.Count)
            {
                after = Encoding.UTF8.GetBytes(AppleJson.Write(value, pretty: false));
                RevisionIndex.Parse(after, index.NoteId);
            }
            // Unchanged manifests are also read dependencies.
            changes.Add(new FileChange(path, index.Bytes, after));
            if (value.GetValueOrDefault("ownedFiles") is List<object?> owned) candidates.UnionWith(owned.OfType<string>());
            candidates.UnionWith(RevisionFiles(root, path[..path.LastIndexOf('/')] + "/files", skipHidden: true));
            // Ownership bookkeeping is not a live reference. Unknown fields are
            // kept; an orphaned current version keeps its files for recovery.
            var references = new Dictionary<string, object?>(value, StringComparer.Ordinal);
            references.Remove("ownedFiles");
            var live = snapshot.Notes.Notes.Any(note => note.StableId == index.NoteId);
            references["revisions"] = remaining.Select(row =>
            {
                var copy = new Dictionary<string, object?>(row, StringComparer.Ordinal);
                if (live && row.GetValueOrDefault("id") as string == index.CurrentId) copy.Remove("content");
                return (object?)copy;
            }).ToList();
            retained.AddRange(Retention.Strings(references));
        }
        var linked = new HashSet<string>(StringComparer.Ordinal);
        foreach (var note in snapshot.Notes.Notes)
        {
            var bytes = snapshot.Notes.Bytes[note.Path];
            changes.Add(new FileChange(note.Path, bytes, bytes));
            foreach (var link in MoveMarkdown.Links(note.Body))
            {
                if (link.Kind == MoveLinkKind.Wiki) continue;
                if (CleanupPaths.Resolve(root, link.Value, note.Path) is { } file) linked.Add(file);
            }
        }
        var removed = new List<string>();
        foreach (var path in candidates.Order(RecordJson.Swift))
        {
            if (!CleanupPaths.Valid(path) || CleanupPaths.Markdown(path)) continue;
            var managedHidden = path.StartsWith(".zerus/files/", StringComparison.Ordinal) || OwnedRevisionFile().IsMatch(path);
            if (CleanupPaths.Hidden(path) && !managedHidden) continue;
            if (linked.Contains(path) || Retention.Mentions(retained, path)) continue;
            var full = VaultTransaction.Full(root, path);
            var file = new FileInfo(full);
            if (!file.Exists || file.LinkTarget is not null || CleanupPaths.Aliased(root, path)) continue;
            changes.Add(new FileChange(path, File.ReadAllBytes(full), null));
            removed.Add(path);
        }
        return new RevisionTrashPlan { Snapshot = snapshot, Changes = changes, Deleted = entries, RemovedFiles = removed, IndexPaths = inventory };
    });

    /// <summary><c>applyRevisionTrashPurge</c>: refuses when notes or
    /// revision records were added, moved or changed after the review.</summary>
    public static void ApplyPurge(string root, RevisionTrashPlan plan) => CleanupErrors.Run(() =>
    {
        if (!CleanupPaths.SameRoot(plan.Snapshot.Root, root)) throw new NoteOperationException("The vault changed. Reload Recently Deleted.");
        void Check()
        {
            if (!FolderOperations.NotePaths(root).SetEquals(plan.Snapshot.Notes.Bytes.Keys) || !IndexInventory(root).SetEquals(plan.IndexPaths))
            {
                throw new NoteOperationException("Notes or revisions were added or moved after this review. Reload it before deleting anything.");
            }
        }
        Check();
        VaultTransaction.Apply(root, plan.Changes, Check);
    });

    /// <summary>Reviews restoring <paramref name="entry"/> to its note's
    /// revision list.</summary>
    public static RevisionRestorePlan PrepareRestore(string root, TrashedRevision entry) => CleanupErrors.Run(() =>
    {
        if (entry.NotePath is not { } notePath) throw new NoteOperationException("The note of this revision is unavailable. Restore the note first.");
        if (notePath.StartsWith(".trash/", StringComparison.Ordinal)) throw new NoteOperationException("Restore this note from Trash before changing revisions.");
        var noteBytes = CleanupPaths.Read(root, notePath) ?? throw new NoteOperationException("The note no longer exists. Reload Recently Deleted.");
        var note = new AppleNote(notePath, History.HistoryFiles.Decode(noteBytes) ?? throw new NoteOperationException("The note is not UTF-8 Markdown."));
        var id = note.StableId;
        if (id != entry.NoteId || !Identity().IsMatch(id)) throw new NoteOperationException("The note or its revisions changed. Reload before trying again.");
        var directory = RevisionsFolder + "/" + id;
        if (CleanupPaths.Read(root, directory + "/pending.json") is not null)
        {
            // revisionSnapshot recovers an interrupted web commit by the live note first.
            VaultTransaction.RecoverPending(root);
            History.RevisionEditing.RecoverWebRevision(root, note, id);
        }
        var indexPath = directory + "/index.json";
        var indexBytes = CleanupPaths.Read(root, indexPath) ?? throw new NoteOperationException("This revision is no longer available.");
        var index = RevisionIndex.Parse(indexBytes, id);
        if (index.Object.GetValueOrDefault("commitToken") is string token && token != note.Property(TokenKey))
        {
            throw new NoteOperationException("The note and its revisions are still syncing. Wait for both files, then retry.");
        }
        if (CleanupNotes.Scan(root).Notes.Any(other => other.Path != notePath && other.StableId == id))
        {
            throw new NoteOperationException("More than one note has this identity. Resolve the duplicate before changing revisions.");
        }
        var value = index.Object;
        var rows = AppleJson.Objects(value["revisions"])!;
        var target = rows.FirstOrDefault(row => row.GetValueOrDefault("id") as string == entry.Revision.Id) ?? throw new NoteOperationException("This revision is no longer available.");
        if (!target.ContainsKey("deletedAt")) throw new NoteOperationException("This revision is not in Trash.");
        target.Remove("deletedAt");
        var content = note.Frontmatter.Setting("zerus-id", AppleValue.FromText(id));
        var owned = new HashSet<string>(index.OwnedFiles, StringComparer.Ordinal);
        if (note.Property("zerus-file-kind") == "vault" && note.Frontmatter.Entry("zerus-file-managed")?.Value is { Kind: AppleValueKind.Checkbox, Text: "true" }
            && note.Property("zerus-file-path") is { } managed && CleanupPaths.Valid(managed))
        {
            owned.Add(managed);
        }
        if (note.Frontmatter.Entry("zerus-attachments")?.Value is { Kind: AppleValueKind.List } attachments)
        {
            foreach (var item in attachments.Items)
            {
                if (Attachment(item) is { } attachment && attachment.GetValueOrDefault("kind") as string == "vault" && attachment.GetValueOrDefault("managed") is true
                    && attachment.GetValueOrDefault("path") is string path && CleanupPaths.Valid(path))
                {
                    owned.Add(path);
                }
            }
        }
        var commit = Guid.NewGuid().ToString("D");
        content = new AppleFrontmatter(content).Setting(TokenKey, AppleValue.FromText(commit));
        value["commitToken"] = commit;
        value["revisions"] = rows.Cast<object?>().ToList();
        value["ownedFiles"] = owned.Order(RecordJson.Swift).Cast<object?>().ToList();
        var next = Encoding.UTF8.GetBytes(AppleJson.Write(value, pretty: false));
        RevisionIndex.Parse(next, id);
        return new RevisionRestorePlan
        {
            Entry = entry, NotePath = notePath, Root = root, NoteId = id,
            Changes =
            [
                new FileChange(notePath, noteBytes, Encoding.UTF8.GetBytes(content)),
                new FileChange(indexPath, indexBytes, next),
                new FileChange(directory + "/pending.json", null, null),
            ],
        };
    });

    /// <summary><c>applyRevision</c> for a restore.</summary>
    public static void ApplyRestore(string root, RevisionRestorePlan plan) => CleanupErrors.Run(() =>
    {
        if (!CleanupPaths.SameRoot(plan.Root, root)) throw new NoteOperationException("The vault changed. Reopen revisions.");
        if (CleanupNotes.Scan(root).Notes.Any(note => note.Path != plan.NotePath && note.StableId == plan.NoteId))
        {
            throw new NoteOperationException("Another note now has this revision identity. Resolve the duplicate before continuing.");
        }
        VaultTransaction.Apply(root, plan.Changes);
    });

    // ---- Inventory ----

    private static List<string> Directories(string root)
    {
        var folder = new DirectoryInfo(VaultTransaction.Full(root, RevisionsFolder));
        if (!folder.Exists) return [];
        return folder.EnumerateDirectories().Where(child => child.LinkTarget is null).Select(child => RevisionsFolder + "/" + child.Name).Order(RecordJson.Swift).ToList();
    }

    /// <summary><c>revisionIndexInventory</c>: every index and pending record.</summary>
    private static HashSet<string> IndexInventory(string root)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var directory in Directories(root))
        {
            foreach (var name in new[] { "index.json", "pending.json" })
            {
                var path = directory + "/" + name;
                if (VaultTransaction.Exists(VaultTransaction.Full(root, path))) paths.Add(path);
            }
        }
        return paths;
    }

    /// <summary>Regular files under a note's revision <c>files</c> folder.
    /// With <paramref name="skipHidden"/> (the purge's enumerator) dot files
    /// and dot folders are skipped; links are never followed.</summary>
    internal static List<string> RevisionFiles(string root, string folder, bool skipHidden)
    {
        var result = new List<string>();
        var start = new DirectoryInfo(VaultTransaction.Full(root, folder));
        if (!start.Exists) return result;
        var pending = new Stack<(DirectoryInfo Folder, string Path)>([(start, folder)]);
        while (pending.TryPop(out var current))
        {
            foreach (var child in current.Folder.EnumerateFileSystemInfos())
            {
                if (skipHidden && child.Name.StartsWith('.')) continue;
                if (child.LinkTarget is not null) continue;
                var path = current.Path + "/" + child.Name;
                if (child is DirectoryInfo directory) pending.Push((directory, path));
                else result.Add(path);
            }
        }
        return result;
    }

    internal static Dictionary<string, object?>? Attachment(string row)
    {
        try
        {
            return AppleJson.Parse(Encoding.UTF8.GetBytes(row)) as Dictionary<string, object?>;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,128}$")]
    internal static partial Regex Identity();

    [GeneratedRegex(@"^\.zerus/revisions/notes/[A-Za-z0-9_-]{1,128}/files/.+")]
    private static partial Regex OwnedRevisionFile();
}
