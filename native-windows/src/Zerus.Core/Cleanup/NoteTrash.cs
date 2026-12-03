using Zerus.Core.History;

namespace Zerus.Core.Cleanup;

/// <summary>A reviewed permanent deletion of notes in Trash
/// (<c>NativeNoteTrashPlan</c>). Nothing is written until
/// <see cref="NoteTrash.Apply"/>.</summary>
public sealed class NoteTrashPlan
{
    /// <summary>The deleted notes' paths, in order.</summary>
    public required IReadOnlyList<string> DeletedNotes { get; init; }

    /// <summary>Deliberate revisions removed with their indexes.</summary>
    public required int RemovedRevisions { get; init; }

    /// <summary>Automatic history versions removed.</summary>
    public required int RemovedHistory { get; init; }

    /// <summary>Managed files, revision copies and history images removed.</summary>
    public required IReadOnlyList<string> RemovedFiles { get; init; }

    /// <summary>Managed files kept because something still refers to them.</summary>
    public required IReadOnlyList<string> RetainedFiles { get; init; }

    public required IReadOnlyList<string> Warnings { get; init; }

    public long BytesRemoved => Changes.Where(change => change.After is null).Sum(change => (long)(change.Before?.Length ?? 0));

    /// <summary>The macOS confirmation text.</summary>
    public string Summary => $"Permanently remove {DeletedNotes.Count} notes and their retained versions. This cannot be undone.";

    internal RevisionTrashSnapshot Snapshot { get; init; } = null!;
    internal CleanupHistory History { get; init; } = null!;
    internal List<FileChange> Changes { get; init; } = null!;
    internal HashSet<string> Identities { get; init; } = null!;
    internal HashSet<string> RevisionFiles { get; init; } = null!;
}

/// <summary>
/// Port of native-ios/Sources/NativeNoteTrash.swift: permanently deletes
/// notes in Trash together with their deliberate revision indexes and
/// copies, their automatic history records, the history images only they
/// used, and the managed files (vault file notes, managed attachments,
/// revision-owned files) nothing else refers to. Every surviving note,
/// history record and metadata file is a read dependency of the deletion.
/// <para>
/// This PC's note, external note and task recovery drafts count as
/// references (<see cref="HistoryMaintenance.DraftFolders"/>). Windows
/// difference: the Mac-only external history cache is not cleared.
/// </para>
/// </summary>
public static class NoteTrash
{
    /// <summary>“Empty Trash”: reviews every note in Trash. Null when Trash is empty.</summary>
    public static NoteTrashPlan? PrepareEmptyTrash(string root)
    {
        var snapshot = RevisionTrash.Snapshot(root);
        var paths = snapshot.TrashedNotes;
        return paths.Count == 0 ? null : Prepare(root, snapshot, paths);
    }

    /// <summary><c>prepareNoteTrashPurge</c> for the given trashed notes.</summary>
    public static NoteTrashPlan Prepare(string root, RevisionTrashSnapshot snapshot, IReadOnlyCollection<string> paths) => CleanupErrors.Run(() =>
    {
        var selected = paths.ToHashSet(StringComparer.Ordinal);
        if (!CleanupPaths.SameRoot(snapshot.Root, root) || selected.Count == 0) throw new NoteOperationException("Choose deleted notes to review.");
        if (snapshot.Problems.Count > 0 || snapshot.Pending.Count > 0)
        {
            throw new NoteOperationException("Revision records need recovery or repair before permanent note cleanup. Their files are preserved.");
        }
        var current = RevisionTrash.Snapshot(root);
        if (!current.Notes.SameAs(snapshot.Notes) || current.Problems.Count > 0 || current.Pending.Count > 0
            || current.Indexes.Count != snapshot.Indexes.Count
            || current.Indexes.Any(pair => !snapshot.Indexes.TryGetValue(pair.Key, out var index) || !VaultTransaction.Same(index.Bytes, pair.Value.Bytes)))
        {
            throw new NoteOperationException("Notes or revisions changed. Reload Recently Deleted before reviewing cleanup.");
        }
        var notes = snapshot.Notes;
        var deleted = notes.Notes.Where(note => selected.Contains(note.Path)).OrderBy(note => note.Path, RecordJson.Swift).ToList();
        if (deleted.Count != selected.Count || !deleted.All(note => note.Trashed))
        {
            throw new NoteOperationException("Only notes in Recently Deleted can be permanently removed.");
        }
        var identities = deleted.Select(note => note.StableId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (!identities.All(HistoryText.Identity) || notes.Notes.Any(note => !selected.Contains(note.Path) && note.StableId is { } id && identities.Contains(id)))
        {
            throw new NoteOperationException("A note identity is invalid or shared with another note. Resolve it before deleting its revisions or history.");
        }
        var changes = notes.Notes.Select(note =>
        {
            var bytes = notes.Bytes[note.Path];
            return new FileChange(note.Path, bytes, selected.Contains(note.Path) ? null : bytes);
        }).ToList();
        var revisionFiles = RevisionFileSet(root, identities);
        var candidates = new HashSet<string>(revisionFiles, StringComparer.Ordinal);
        var removedRevisions = 0;
        foreach (var note in deleted)
        {
            if (VaultFileHub(note) is { } hub) candidates.Add(hub);
            if (note.Frontmatter.Entry("zerus-attachments")?.Value is { Kind: AppleValueKind.List } rows)
            {
                foreach (var row in rows.Items)
                {
                    if (RevisionTrash.Attachment(row) is { } value && value.GetValueOrDefault("kind") as string == "vault" && value.GetValueOrDefault("managed") is true
                        && value.GetValueOrDefault("path") is string path && CleanupPaths.Valid(path))
                    {
                        candidates.Add(path);
                    }
                }
            }
        }
        foreach (var (path, index) in snapshot.Indexes)
        {
            if (!identities.Contains(index.NoteId)) continue;
            changes.Add(new FileChange(path, index.Bytes, null));
            candidates.UnionWith(index.OwnedFiles);
            removedRevisions += index.Revisions.Count;
        }
        bool Owned(string record) => identities.Contains(record.Split('/')[3]);
        var history = CleanupHistory.Take(root, notes, includeVersions: false, Owned, metadata: false);
        // Deleting notes and versions needs no unrelated file contents; the
        // wider vault is read only when shared resources might be removed.
        if (candidates.Count > 0 || HistoryImages(history, identities).Count > 0)
        {
            var fresh = CleanupNotes.Scan(root);
            if (!fresh.SameAs(notes)) throw new NoteOperationException("Notes changed. Reload the cleanup review.");
            history = CleanupHistory.Take(root, notes, includeVersions: false);
        }
        var records = history.Records.Keys.Where(Owned).Order(StringComparer.Ordinal).ToList();
        foreach (var path in records) changes.Add(new FileChange(path, history.Records[path], null));
        var known = changes.Where(change => change.After is null).Select(change => change.Path).ToHashSet(StringComparer.Ordinal);
        var references = new List<string>();
        var linked = new HashSet<string>(StringComparer.Ordinal);
        var canCollect = history.Inventory.Unexpected.Count == 0;
        var warnings = new List<string>();
        if (candidates.Count > 0)
        {
            foreach (var (path, bytes) in history.Records.Concat(history.Metadata))
            {
                if (known.Contains(path)) continue;
                if (Retention.Json(bytes) is { } values) references.AddRange(values);
                else canCollect = false;
            }
            // This PC's recovery drafts keep the files their text names.
            foreach (var bytes in history.LocalDrafts.Values)
            {
                if (Retention.Json(bytes) is { } values) references.AddRange(values);
                else canCollect = false;
            }
            foreach (var note in notes.Notes.Where(note => !selected.Contains(note.Path)))
            {
                references.AddRange(Retention.Strings(note.Content));
                foreach (var link in MoveMarkdown.Links(note.Body))
                {
                    if (link.Kind == MoveLinkKind.Wiki) continue;
                    if (CleanupPaths.Resolve(root, link.Value, note.Path) is { } file) linked.Add(file);
                }
            }
        }
        var removed = new List<string>();
        var retained = new List<string>();
        foreach (var path in candidates.Order(RecordJson.Swift))
        {
            if (!CleanupPaths.Valid(path) || notes.Bytes.ContainsKey(path)) continue;
            if (CleanupPaths.Hidden(path) && !path.StartsWith(".zerus/files/", StringComparison.Ordinal) && !revisionFiles.Contains(path)) continue;
            var full = VaultTransaction.Full(root, path);
            if (!VaultTransaction.Exists(full)) continue;
            var file = new FileInfo(full);
            if (!file.Exists || file.LinkTarget is not null || CleanupPaths.Aliased(root, path) || !canCollect || linked.Contains(path) || Retention.Mentions(references, path))
            {
                retained.Add(path);
                continue;
            }
            changes.Add(new FileChange(path, File.ReadAllBytes(full), null));
            removed.Add(path);
        }
        if (!canCollect) warnings.Add("Unrecognized metadata keeps managed files protected. Note files and their listed versions can still be deleted.");
        var cleanup = history.BlobCleanup(changes, HistoryImages(history, identities));
        warnings.AddRange(cleanup.Warnings);
        warnings.Add("External original files, ordinary inline attachments, and existing recovery or action history copies are kept.");
        return new NoteTrashPlan
        {
            Snapshot = snapshot, History = history, Identities = identities, RevisionFiles = revisionFiles, Changes = cleanup.Changes,
            DeletedNotes = deleted.Select(note => note.Path).ToList(), RemovedRevisions = removedRevisions, RemovedHistory = records.Count,
            RemovedFiles = removed.Concat(cleanup.Removed).Order(RecordJson.Swift).ToList(), RetainedFiles = retained,
            Warnings = warnings.Distinct(StringComparer.Ordinal).Order(RecordJson.Swift).ToList(),
        };
    });

    /// <summary><c>applyNoteTrashPurge</c>: refuses when any note, history
    /// record, metadata file or revision file changed, appeared or moved
    /// since the review.</summary>
    public static void Apply(string root, NoteTrashPlan plan) => CleanupErrors.Run(() =>
    {
        if (!CleanupPaths.SameRoot(plan.Snapshot.Root, root)) throw new NoteOperationException("The vault changed. Reload the note cleanup.");
        void Check()
        {
            plan.History.Validate();
            if (!RevisionFileSet(root, plan.Identities).SetEquals(plan.RevisionFiles))
            {
                throw new NoteOperationException("Revision files changed after this review. Reload it before deleting anything.");
            }
        }
        Check();
        VaultTransaction.Apply(root, plan.Changes, Check);
    });

    /// <summary><c>noteTrashRevisionFiles</c>: every regular file under the
    /// identities' revision <c>files</c> folders; links refuse.</summary>
    internal static HashSet<string> RevisionFileSet(string root, IEnumerable<string> identities)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in identities)
        {
            var folder = RevisionTrash.RevisionsFolder + "/" + id + "/files";
            var pending = new Stack<string>([folder]);
            while (pending.TryPop(out var directory))
            {
                var info = new DirectoryInfo(VaultTransaction.Full(root, directory));
                if (!info.Exists) continue;
                if (info.LinkTarget is not null) throw new NoteOperationException("A linked revision folder must be reconnected before deleting its note.");
                foreach (var child in info.EnumerateFileSystemInfos())
                {
                    var path = directory + "/" + child.Name;
                    if (child.LinkTarget is not null) throw new NoteOperationException("A linked revision file must be reconnected before deleting its note.");
                    if (child is DirectoryInfo) pending.Push(path);
                    else result.Add(path);
                }
            }
        }
        return result;
    }

    /// <summary>History blobs listed by the selected notes' records.</summary>
    private static HashSet<string> HistoryImages(CleanupHistory history, HashSet<string> identities)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, data) in history.Records)
        {
            if (!identities.Contains(path.Split('/')[3]) || HistoryFiles.ParseObject(data) is not { } value || AppleJson.Objects(value.GetValueOrDefault("images")) is not { } images) continue;
            foreach (var image in images)
            {
                if (image.GetValueOrDefault("hash") is string hash && HistoryText.IsHash(hash)) result.Add(HistoryText.BlobsFolder + hash);
            }
        }
        return result;
    }

    /// <summary><c>note.fileHub</c> of kind vault, managed: its path.</summary>
    private static string? VaultFileHub(AppleNote note)
    {
        var fields = note.Frontmatter;
        string? Text(string key) =>
            fields.Entry(key)?.Value is { Kind: AppleValueKind.Text } value && AppleText.TrimWhitespaceAndNewlines(value.Text) is { Length: > 0 } text ? text : null;
        if (Text("zerus-file-id") is null || Text("zerus-file-name") is null || Text("zerus-file-kind") != "vault"
            || fields.Entry("zerus-file-managed")?.Value is not { Kind: AppleValueKind.Checkbox, Text: "true" })
        {
            return null;
        }
        if (Text("zerus-file-path") is not { } raw) return null;
        var value = raw.Replace('\\', '/');
        if (value.StartsWith("./", StringComparison.Ordinal)) value = value[2..];
        return value.Length == 0 || value.StartsWith('/') || (value.Length > 2 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] == '/')
            || value.Any(char.IsControl) || value.Split('/').Any(part => part is "" or "." or "..")
            ? null
            : value;
    }
}
