using System.Text;
using System.Text.Json;

namespace Zerus.Core;

/// <summary>A folder in the folder Trash (<c>NativeFolderTrashEntry</c>).
/// <see cref="Notes"/> are relative to the folder.</summary>
public sealed record FolderTrashEntry(Guid Id, string Folder, DateTimeOffset DeletedAt, IReadOnlyList<string> Notes, int FileCount);

/// <summary>Restorable folders, newest first, and archives that could not be
/// read (they are kept untouched).</summary>
public sealed record FolderTrashList(IReadOnlyList<FolderTrashEntry> Entries, IReadOnlyList<string> Issues);

/// <summary>Port of <c>NativeFolderTrashRecord</c>.</summary>
internal sealed record FolderTrashRecord(int Version, Guid Id, string Folder, double DeletedAt, FolderTree Tree, IReadOnlyList<string> Notes, IReadOnlyList<FileChange> Metadata, string Phase)
{
    public const string MovingToTrash = "movingToTrash";
    public const string Trashed = "trashed";
    public const string Restoring = "restoring";
    public const string Purging = "purging";

    public string Directory => FolderOperations.TrashArchives + "/" + FolderOperations.Lower(Id);
    public string Path => Directory + "/record.json";
    public string PendingPath => FolderOperations.TrashPending + "/" + FolderOperations.Lower(Id) + ".json";
    public string Files => Directory + "/files";

    /// <summary><c>JSONEncoder</c> with <c>.sortedKeys</c>: dates as seconds
    /// since 2001, UUIDs in upper case, data as base64, slashes escaped.</summary>
    public byte[] Encode()
    {
        var metadata = string.Join(',', Metadata.Select(change =>
            "{" + (change.After is null ? string.Empty : "\"after\":\"" + Convert.ToBase64String(change.After) + "\",")
            + (change.Before is null ? string.Empty : "\"before\":\"" + Convert.ToBase64String(change.Before) + "\",")
            + "\"path\":" + RecordJson.String(change.Path) + "}"));
        var json = "{\"deletedAt\":" + RecordJson.Number(DeletedAt)
            + ",\"folder\":" + RecordJson.String(Folder)
            + ",\"id\":\"" + Id.ToString("D").ToUpperInvariant() + "\""
            + ",\"metadata\":[" + metadata + "]"
            + ",\"notes\":[" + string.Join(',', Notes.Select(note => RecordJson.String(note))) + "]"
            + ",\"phase\":" + RecordJson.String(Phase)
            + ",\"tree\":" + FolderOperations.TreeJson(Tree, sorted: true)
            + ",\"version\":" + FolderOperations.Invariant(Version) + "}";
        return Encoding.UTF8.GetBytes(json);
    }

    public static FolderTrashRecord Decode(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        var value = document.RootElement;
        var phase = value.GetProperty("phase").GetString()!;
        if (phase is not (MovingToTrash or Trashed or Restoring or Purging))
        {
            throw new FormatException("phase");
        }
        static byte[]? Data(JsonElement element, string name) =>
            element.TryGetProperty(name, out var data) && data.ValueKind != JsonValueKind.Null ? Convert.FromBase64String(data.GetString()!) : null;
        return new FolderTrashRecord(
            value.GetProperty("version").GetInt32(),
            Guid.Parse(value.GetProperty("id").GetString()!),
            value.GetProperty("folder").GetString()!,
            value.GetProperty("deletedAt").GetDouble(),
            FolderOperations.ParseTree(value.GetProperty("tree")),
            value.GetProperty("notes").EnumerateArray().Select(note => note.GetString()!).ToList(),
            value.GetProperty("metadata").EnumerateArray().Select(change => new FileChange(change.GetProperty("path").GetString()!, Data(change, "before"), Data(change, "after"))).ToList(),
            phase);
    }

    public static readonly DateTimeOffset ReferenceDate = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);
}

public static partial class FolderOperations
{
    /// <summary>
    /// <c>prepareFolderTrash</c> + <c>applyFolderTrash</c>: moves the folder,
    /// every byte and empty directory included, to
    /// <c>.zerus/native-folder-trash/&lt;id&gt;/files</c>, removes the settings it
    /// owns from <c>.zerus/*.json</c> (kept in <c>record.json</c> for restore),
    /// and clears a default note folder inside it. Notes elsewhere and
    /// <c>.trash</c> are untouched. Returns the archive id.
    /// </summary>
    public static Guid Trash(string root, string folder) => Trash(root, folder, Guid.NewGuid(), DateTimeOffset.UtcNow);

    internal static Guid Trash(string root, string folder, Guid id, DateTimeOffset now, bool finish = true)
    {
        Recover(root);
        if (Clean(folder) != folder || !ExactFolder(root, folder))
        {
            throw new NoteOperationException("Choose an existing folder in this vault.");
        }
        var tree = Inspect(root, folder);
        var metadata = new List<FileChange>();
        var changes = new List<FileChange>();
        foreach (var path in MetadataFiles)
        {
            var before = Read(root, path);
            var after = before is null ? null : new FolderMetadata(before).Removing(folder);
            var change = new FileChange(path, before, after);
            changes.Add(change);
            if (change.Writes)
            {
                metadata.Add(change);
            }
        }
        // macOS prepareFolderTrash: settings that a JSONSerialization round
        // trip would change need the version-2 receipt (restored exactly by
        // the Mac and Windows; iPhone, which reads only version 1, keeps it).
        var version = metadata.Any(change => new FolderMetadata(change.Before!).RequiresNewReceipt) ? 2 : 1;
        var notes = NotePaths(root).Where(path => path.StartsWith(folder + "/", StringComparison.Ordinal)).Select(path => path[(folder.Length + 1)..]).Order(RecordJson.Swift).ToList();
        var seconds = Math.Round((now - FolderTrashRecord.ReferenceDate).TotalSeconds, 3);
        var record = new FolderTrashRecord(version, id, folder, seconds, tree, notes, metadata, FolderTrashRecord.MovingToTrash);
        changes.Add(new FileChange(record.PendingPath, null, record.Encode()));
        var effective = NoteOperations.DefaultNoteFolder(root);
        VaultTransaction.Apply(root, changes, () =>
        {
            if (!Inspect(root, folder).Same(tree))
            {
                throw new NoteOperationException("Folder files changed since review. Nothing was changed; reload this review.");
            }
            if (VaultTransaction.Exists(Location(root, record.Files)))
            {
                throw new NoteOperationException("The destination is now occupied. Nothing was changed; reload this review.");
            }
        });
        if (!finish)
        {
            return id;
        }
        Recover(root);
        if (effective == folder || effective.StartsWith(folder + "/", StringComparison.Ordinal))
        {
            var stored = StoredDefaultFolder(Read(root, NoteOperations.NoteDefaultsPath));
            if (stored is not null && (stored == folder || stored.StartsWith(folder + "/", StringComparison.Ordinal)))
            {
                SetDefaultFolder(root, null);
            }
        }
        return id;
    }

    /// <summary><c>folderTrashSnapshot</c>: archives ready to restore, newest first.</summary>
    public static FolderTrashList ListTrashed(string root)
    {
        Recover(root);
        var directory = Location(root, TrashArchives);
        if (!Directory.Exists(directory))
        {
            return new FolderTrashList([], []);
        }
        var entries = new List<(FolderTrashRecord Record, FolderTrashEntry Entry)>();
        var issues = new List<string>();
        foreach (var child in Directory.EnumerateDirectories(directory).Select(Path.GetFileName).OfType<string>())
        {
            if (!Guid.TryParseExact(child, "D", out _))
            {
                continue;
            }
            var recordPath = TrashArchives + "/" + child + "/record.json";
            try
            {
                Location(root, recordPath);
                if (Read(root, recordPath) is not { } bytes)
                {
                    continue;
                }
                var record = CheckedTrash(bytes, recordPath);
                if (record.Phase != FolderTrashRecord.Trashed)
                {
                    throw new NoteOperationException("This folder archive needs recovery before it can be restored.");
                }
                entries.Add((record, Entry(record)));
            }
            catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
            {
                issues.Add("Folder archive " + child + ": " + error.Message);
            }
        }
        return new FolderTrashList(entries.OrderByDescending(entry => entry.Record.DeletedAt).Select(entry => entry.Entry).ToList(), issues.Order(RecordJson.Swift).ToList());
    }

    private static FolderTrashEntry Entry(FolderTrashRecord record) =>
        new(record.Id, record.Folder, FolderTrashRecord.ReferenceDate.AddSeconds(record.DeletedAt), record.Notes, record.Tree.Files.Count);

    /// <summary>Moves an archived folder back with its settings, refusing an
    /// occupied original location or conflicting current settings.</summary>
    public static void Restore(string root, Guid id) => Finish(root, id, purge: false);

    /// <summary>Permanently deletes an archived folder after checking its files are unchanged.</summary>
    public static void Purge(string root, Guid id) => Finish(root, id, purge: true);

    /// <summary><c>prepareFolderRestore</c> + <c>applyFolderTrash</c>.</summary>
    internal static void Finish(string root, Guid id, bool purge, bool finish = true)
    {
        Recover(root);
        var recordPath = TrashArchives + "/" + Lower(id) + "/record.json";
        var bytes = Read(root, recordPath) ?? throw new NoteOperationException("This deleted folder changed. Reload Recently Deleted.");
        var record = CheckedTrash(bytes, recordPath);
        if (record.Phase != FolderTrashRecord.Trashed)
        {
            throw new NoteOperationException("This deleted folder changed. Reload Recently Deleted.");
        }
        if (!Inspect(root, record.Files).Same(record.Tree))
        {
            throw new NoteOperationException("The deleted folder changed outside Zerus. Its current files are kept; reconnect the reviewed files before continuing.");
        }
        var changes = new List<FileChange>();
        if (!purge)
        {
            if (VaultTransaction.Exists(Location(root, record.Folder)))
            {
                throw new NoteOperationException($"A file or folder already exists at {record.Folder}. Rename it or move it in File Explorer before restoring; neither copy has been changed.");
            }
            foreach (var saved in record.Metadata)
            {
                var current = Read(root, saved.Path);
                var merged = new FolderMetadata(current ?? "{}"u8.ToArray()).Restoring(new FolderMetadata(saved.Before!), record.Folder);
                changes.Add(new FileChange(saved.Path, current, VaultTransaction.Same(current, saved.After) ? saved.Before : merged));
            }
        }
        var next = record with { Phase = purge ? FolderTrashRecord.Purging : FolderTrashRecord.Restoring };
        changes.Add(new FileChange(record.Path, bytes, bytes));
        changes.Add(new FileChange(record.PendingPath, null, next.Encode()));
        VaultTransaction.Apply(root, changes, () =>
        {
            if (!Inspect(root, record.Files).Same(record.Tree))
            {
                throw new NoteOperationException("Folder files changed since review. Nothing was changed; reload this review.");
            }
            if (!purge && VaultTransaction.Exists(Location(root, record.Folder)))
            {
                throw new NoteOperationException("The destination is now occupied. Nothing was changed; reload this review.");
            }
        });
        if (finish)
        {
            Recover(root);
        }
    }

    /// <summary><c>checkedFolderTrash</c> (macOS: versions 1 and 2).</summary>
    private static FolderTrashRecord CheckedTrash(byte[] bytes, string path)
    {
        var unsupported = new NoteOperationException("A folder Trash record uses an unsupported format. Its files and settings are preserved.");
        FolderTrashRecord value;
        try
        {
            value = FolderTrashRecord.Decode(bytes);
            if (value.Version is not (1 or 2) || value.Path != path || Clean(value.Folder) != value.Folder
                || !value.Tree.Directories.Contains(string.Empty) || !value.Tree.Files.Values.All(hash => HashPattern().IsMatch(hash))
                || !double.IsFinite(value.DeletedAt) || value.Metadata.Select(change => change.Path).Distinct(StringComparer.Ordinal).Count() != value.Metadata.Count
                || !value.Metadata.All(change => MetadataFiles.Contains(change.Path) && change.Before is not null && change.After is not null))
            {
                throw unsupported;
            }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException or NoteOperationException)
        {
            throw unsupported;
        }
        foreach (var change in value.Metadata)
        {
            var removed = new FolderMetadata(new FolderMetadata(change.Before!).Removing(value.Folder));
            if (!removed.Equivalent(new FolderMetadata(change.After!)))
            {
                throw new NoteOperationException("A folder Trash record contains unsupported settings changes and is preserved.");
            }
        }
        return value;
    }

    /// <summary>Re-encoding of a stored record, for comparing records by meaning.</summary>
    private static byte[] Normalized(byte[] bytes) => FolderTrashRecord.Decode(bytes).Encode();

    /// <summary><c>finishFolderTrash</c>: completes each pending move to the
    /// folder Trash, restore or permanent deletion when its files still match.</summary>
    private static int FinishTrash(string root)
    {
        var pendingDirectory = Location(root, TrashPending);
        if (!Directory.Exists(pendingDirectory))
        {
            return 0;
        }
        var count = 0;
        foreach (var file in Directory.EnumerateFiles(pendingDirectory).Where(file => Path.GetExtension(file) == ".json").Order(StringComparer.Ordinal))
        {
            if (!Guid.TryParse(Path.GetFileNameWithoutExtension(file), out var id))
            {
                continue;
            }
            var path = TrashArchives + "/" + Lower(id) + "/record.json";
            var pendingPath = TrashPending + "/" + Path.GetFileName(file);
            Location(root, pendingPath);
            var bytes = File.ReadAllBytes(file);
            var record = CheckedTrash(bytes, path);
            if (record.PendingPath != pendingPath || record.Phase == FolderTrashRecord.Trashed)
            {
                throw new NoteOperationException("An unsupported pending folder record is kept for recovery.");
            }
            var recordFile = Location(root, record.Path);
            var stored = Location(root, record.Files);
            var completedBytes = (record with { Phase = FolderTrashRecord.Trashed }).Encode();
            bool Unchanged() => VaultTransaction.Same(File.ReadAllBytes(file), bytes);
            byte[]? Archive()
            {
                var current = VaultTransaction.Existing(recordFile);
                if (current is null)
                {
                    return null;
                }
                byte[] normalized;
                try
                {
                    normalized = Normalized(current);
                }
                catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException)
                {
                    normalized = [];
                }
                return VaultTransaction.Same(normalized, completedBytes) ? current : throw new NoteOperationException("The folder archive record changed. Its files and pending operation are preserved.");
            }
            if (record.Phase == FolderTrashRecord.Purging)
            {
                if (!Unchanged())
                {
                    throw new NoteOperationException("The folder cleanup record changed. Reopen the vault before continuing.");
                }
                if (Archive() is null && Directory.Exists(stored))
                {
                    throw new NoteOperationException("The deleted folder record is missing. Its remaining files and pending cleanup are preserved.");
                }
                if (Directory.Exists(stored))
                {
                    var remaining = Inspect(root, record.Files);
                    if (!remaining.Files.All(pair => record.Tree.Files.TryGetValue(pair.Key, out var hash) && hash == pair.Value)
                        || !remaining.Directories.All(record.Tree.Directories.Contains))
                    {
                        throw new NoteOperationException("Files changed during folder cleanup. Remaining files and their record are kept; reconnect the reviewed files before retrying.");
                    }
                    DeleteTree(stored);
                }
                if (File.Exists(recordFile))
                {
                    File.Delete(recordFile);
                }
                File.Delete(file);
                count++;
                continue;
            }
            var original = Location(root, record.Folder);
            var restoring = record.Phase == FolderTrashRecord.Restoring;
            var (from, to) = restoring ? (stored, original) : (original, stored);
            if (!Unchanged())
            {
                throw new NoteOperationException("The folder recovery record changed. Reopen the vault before continuing.");
            }
            var archive = Archive();
            if (archive is not null && !restoring)
            {
                // The move and final record were committed before an
                // interruption; only the small pending receipt remains.
                File.Delete(file);
                count++;
                continue;
            }
            var sourceExists = VaultTransaction.Exists(from);
            var targetExists = VaultTransaction.Exists(to);
            if (sourceExists && !targetExists)
            {
                if (restoring && archive is null)
                {
                    throw new NoteOperationException("The folder archive record is missing. Its files and pending restoration are kept.");
                }
                if (!Inspect(root, restoring ? record.Files : record.Folder).Same(record.Tree))
                {
                    throw new NoteOperationException("The confirmed folder change is waiting because its reviewed files changed. All files and its record are kept. Restore the reviewed files in File Explorer, then reopen this vault.");
                }
                Move(from, to);
            }
            else if (!sourceExists && targetExists)
            {
                if (!Inspect(root, restoring ? record.Folder : record.Files).Same(record.Tree))
                {
                    throw new NoteOperationException("The moved folder changed before recovery finished. Its files and recovery record are kept.");
                }
            }
            else
            {
                throw new NoteOperationException("The folder change is waiting for its source or an available destination. Keep both locations in File Explorer and reopen this vault; its record is preserved.");
            }
            if (restoring)
            {
                if (archive is not null)
                {
                    File.Delete(recordFile);
                }
            }
            else
            {
                VaultTransaction.WriteAtomic(recordFile, completedBytes);
            }
            File.Delete(file);
            count++;
        }
        return count;
    }

    private static void DeleteTree(string directory)
    {
        foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReadOnly))
            {
                entry.Attributes &= ~FileAttributes.ReadOnly;
            }
        }
        Directory.Delete(directory, recursive: true);
    }
}
