using System.Text;
using System.Text.RegularExpressions;

namespace Zerus.Core.History;

public enum HistoryMaintenanceKind
{
    /// <summary>Change <c>.zerus/history-settings.json</c>; a lower limit
    /// prunes every note at once.</summary>
    Settings,

    /// <summary>Remove image blobs nothing refers to.</summary>
    Cleanup,

    /// <summary>Delete every automatic version in the vault.</summary>
    ClearAll,

    /// <summary>Delete one note's automatic versions.</summary>
    ClearNote,
}

/// <summary>A reviewed, not yet applied history cleanup
/// (<c>NativeHistoryMaintenancePlan</c>). <see cref="HistoryMaintenance.Apply"/>
/// refuses it when anything it inspected changed meanwhile.</summary>
public sealed class HistoryMaintenancePlan
{
    public required HistoryMaintenanceKind Kind { get; init; }
    public required IReadOnlyList<string> RemovedRecords { get; init; }
    public required IReadOnlyList<string> RemovedBlobs { get; init; }
    public required IReadOnlyList<string> Warnings { get; init; }
    public HistorySettings? Settings { get; init; }

    /// <summary>Bytes the deletions free.</summary>
    public long BytesRemoved => Changes.Where(change => change.After is null).Sum(change => (long)(change.Before?.Length ?? 0));

    /// <summary>Kept versions among the deletions.</summary>
    public int KeptRemoved => Snapshot.Groups.SelectMany(group => group.Versions).Count(version => version.Kept && RemovedRecords.Contains(version.Path));

    /// <summary>Unsupported records among the deletions.</summary>
    public int UnrecognizedRemoved => RemovedRecords.Count - Snapshot.Groups.SelectMany(group => group.Versions).Count(version => RemovedRecords.Contains(version.Path));

    public bool HasChanges => Changes.Count > 0;

    internal HistoryMaintenance.Snapshot Snapshot { get; init; } = null!;
    internal List<(string Path, byte[]? Before, byte[]? After)> Changes { get; init; } = [];
}

/// <summary>
/// Port of <c>NativeHistoryMaintenance</c>
/// (native-ios/Sources/NativeHistoryMaintenance.swift): retention settings,
/// clearing a note's or the vault's history, and collecting image blobs that
/// no surviving record, note or metadata file refers to.
/// <para>
/// Windows cannot see the Mac's or iPhone's local recovery drafts, which the
/// Apple apps also count as blob references; like an iPhone (which cannot see
/// Mac drafts either) it collects blobs without them. Drafts on this PC
/// protect images in reviewed cleanups through <see cref="ProtectDrafts"/>.
/// </para>
/// </summary>
public static partial class HistoryMaintenance
{
    internal sealed record Inventory(SortedSet<string> Records, SortedSet<string> Blobs, SortedSet<string> Metadata, SortedSet<string> Unexpected)
    {
        public bool SameAs(Inventory other) =>
            Records.SetEquals(other.Records) && Blobs.SetEquals(other.Blobs) && Metadata.SetEquals(other.Metadata) && Unexpected.SetEquals(other.Unexpected);
    }

    internal sealed record Group(string Id, string Title, List<HistoryRecord> Versions, List<string> Problems);

    internal sealed class Snapshot
    {
        public required string Root { get; init; }
        public required Inventory Inventory { get; init; }
        public required Dictionary<string, byte[]> Notes { get; init; }
        public required Dictionary<string, byte[]> Records { get; init; }
        public required Dictionary<string, byte[]> Metadata { get; init; }
        public required List<Group> Groups { get; init; }
        public required HistoryConfiguration Configuration { get; init; }

        /// <summary>This PC's recovery drafts (<c>localDrafts</c>), read as
        /// references like metadata; empty when no folders are configured.</summary>
        public IReadOnlyDictionary<string, byte[]> LocalDrafts { get; init; } = new Dictionary<string, byte[]>();

        public IEnumerable<string> Problems =>
            Inventory.Unexpected.Select(path => "Linked or unrecognized metadata file preserved: " + path).Concat(Groups.SelectMany(group => group.Problems));
    }

    public static HistoryMaintenancePlan PrepareSettings(string root, bool enabled, int? checkpointLimit) =>
        Prepare(TakeSnapshot(root), HistoryMaintenanceKind.Settings, null, new HistorySettings(enabled, checkpointLimit is { } limit ? Math.Clamp(limit, 1, 100) : null));

    public static HistoryMaintenancePlan PrepareCleanup(string root) => Prepare(TakeSnapshot(root), HistoryMaintenanceKind.Cleanup, null, null);

    public static HistoryMaintenancePlan PrepareClearAll(string root) => Prepare(TakeSnapshot(root), HistoryMaintenanceKind.ClearAll, null, null);

    /// <summary>“Clear this note's history”: every record of the note's
    /// <c>zerus-id</c>, and the image blobs only they used.</summary>
    public static HistoryMaintenancePlan PrepareClearNote(string root, string notePath)
    {
        var text = HistoryFiles.Decode(HistoryFiles.Read(root, notePath) ?? throw new HistoryException("The note no longer exists."))
            ?? throw new HistoryException("The note is not UTF-8.");
        if (new AppleNote(notePath, text).StableId is not { } id || !HistoryText.Identity(id))
        {
            throw new HistoryException("This note has no automatic history.");
        }
        return Prepare(TakeSnapshot(root), HistoryMaintenanceKind.ClearNote, id, null);
    }

    /// <summary>Saves new settings directly (a review that removes nothing
    /// unless the limit drops). Returns the applied plan.</summary>
    public static HistoryMaintenancePlan WriteSettings(string root, HistorySettings settings)
    {
        var plan = PrepareSettings(root, settings.Enabled, settings.CheckpointLimit);
        Apply(root, plan);
        return plan;
    }

    public static void Apply(string root, HistoryMaintenancePlan plan)
    {
        if (!string.Equals(Path.GetFullPath(root), Path.GetFullPath(plan.Snapshot.Root), StringComparison.OrdinalIgnoreCase))
        {
            throw new HistoryException("The vault changed. Reload history settings.");
        }
        Validate(plan.Snapshot);
        // Settings, then records, then blobs: an interruption never leaves a
        // record pointing at a removed image.
        foreach (var change in plan.Changes.OrderBy(change => change.Path.StartsWith(HistoryText.BlobsFolder, StringComparison.Ordinal) ? 2 : change.After is null ? 1 : 0))
        {
            HistoryFiles.Replace(root, change.Path, change.Before, change.After);
        }
    }

    private static HistoryMaintenancePlan Prepare(Snapshot snapshot, HistoryMaintenanceKind kind, string? noteId, HistorySettings? settings)
    {
        var changes = new List<(string Path, byte[]? Before, byte[]? After)>();
        var removed = new SortedSet<string>(StringComparer.Ordinal);
        var warnings = snapshot.Problems.ToList();
        switch (kind)
        {
            case HistoryMaintenanceKind.Settings:
                var value = snapshot.Configuration.Bytes is { } bytes ? HistoryFiles.ParseObject(bytes) ?? [] : new Dictionary<string, object?>(StringComparer.Ordinal);
                value["enabled"] = settings!.Enabled;
                value["checkpointLimit"] = settings.CheckpointLimit is { } limit ? NoteHistory.Number(limit) : null;
                var next = HistoryFiles.Json(value);
                if (!HistoryFiles.Same(next, snapshot.Configuration.Bytes))
                {
                    changes.Add((HistoryText.SettingsPath, snapshot.Configuration.Bytes, next));
                }
                if (settings.Enabled && settings.CheckpointLimit is { } retained)
                {
                    foreach (var group in snapshot.Groups)
                    {
                        if (group.Problems.Count > 0 || group.Versions.Any(version => version.Incomplete))
                        {
                            warnings.Add(group.Title + ": incomplete or unsupported versions were preserved.");
                            continue;
                        }
                        removed.UnionWith(HistoryText.PrunedPaths(group.Versions, retained));
                    }
                }
                break;
            case HistoryMaintenanceKind.ClearAll:
                removed.UnionWith(snapshot.Records.Keys);
                warnings = snapshot.Inventory.Unexpected.Select(path => "Unrecognized file remains protected: " + path).ToList();
                break;
            case HistoryMaintenanceKind.ClearNote:
                removed.UnionWith(snapshot.Records.Keys.Where(path => path.StartsWith(HistoryText.NotesFolder + noteId + "/", StringComparison.Ordinal)));
                warnings = snapshot.Groups.Where(group => group.Id != noteId).SelectMany(group => group.Problems).ToList();
                break;
        }
        var recognized = snapshot.Groups.SelectMany(group => group.Versions).Select(version => version.Path).ToHashSet(StringComparer.Ordinal);
        var unknown = removed.Count(path => !recognized.Contains(path));
        if (unknown > 0)
        {
            warnings.Add(unknown + " unsupported version records are included in this deletion. Their saved bytes will be removed; their Keep status cannot be verified.");
        }
        foreach (var path in removed)
        {
            changes.Add((path, snapshot.Records[path], null));
        }
        var collect = kind != HistoryMaintenanceKind.Settings || removed.Count > 0;
        var (blobs, blobWarnings) = BlobCleanup(changes, snapshot, collect, null);
        foreach (var blob in blobs)
        {
            changes.Add((blob, File.ReadAllBytes(HistoryFiles.Full(snapshot.Root, blob)), null));
        }
        return new HistoryMaintenancePlan
        {
            Kind = kind, RemovedRecords = removed.ToList(), RemovedBlobs = blobs, Settings = settings,
            Warnings = warnings.Concat(blobWarnings).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(),
            Snapshot = snapshot, Changes = changes,
        };
    }

    /// <summary>The blob half of <c>applyTransaction</c>: when
    /// <paramref name="changes"/> removes history records (automatic
    /// retention), adds the deletion of the blobs only those records listed
    /// and nothing else will refer to after the change
    /// (<c>historyBlobCandidates</c> → <c>historyBlobCleanup</c>), with a
    /// check the journal runs before writing that nothing the cleanup
    /// inspected changed (<c>validateHistoryMaintenance</c>). Best-effort:
    /// when the cleanup cannot be prepared the change keeps every blob.</summary>
    internal static (List<FileChange> Changes, Action? Validate, int RemovedBlobs) IncludingRetentionCleanup(string root, List<FileChange> changes)
    {
        var removedRecords = changes.Where(change => change.Path.StartsWith(HistoryText.NotesFolder, StringComparison.Ordinal) && change.Before is not null && change.After is null).Select(change => change.Before!).ToList();
        if (removedRecords.Count == 0)
        {
            return (changes, null, 0);
        }
        try
        {
            var candidates = BlobCandidates(removedRecords);
            if (candidates is { Count: 0 })
            {
                return (changes, null, 0);
            }
            var snapshot = TakeSnapshot(root, includeVersions: false);
            var (blobs, _) = BlobCleanup(changes.Select(change => (change.Path, change.Before, change.After)).ToList(), snapshot, true, candidates);
            if (blobs.Count == 0)
            {
                return (changes, null, 0);
            }
            var result = changes.Concat(blobs.Select(blob => new FileChange(blob, File.ReadAllBytes(HistoryFiles.Full(root, blob)), null))).ToList();
            return (result, () =>
            {
                try
                {
                    Validate(snapshot);
                }
                catch (HistoryException error)
                {
                    throw new NoteOperationException(error.Message);
                }
            }, blobs.Count);
        }
        catch (Exception error) when (error is HistoryException or IOException or UnauthorizedAccessException)
        {
            return (changes, null, 0);
        }
    }

    /// <summary><c>historyBlobCandidates</c>: blobs listed by the removed
    /// records, or null when one cannot be read (consider every blob).</summary>
    internal static HashSet<string>? BlobCandidates(IEnumerable<byte[]> removed)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var bytes in removed)
        {
            if (HistoryFiles.ParseObject(bytes) is not { } value || AppleJson.Objects(value.GetValueOrDefault("images")) is not { } images)
            {
                return null;
            }
            foreach (var image in images)
            {
                if (image.GetValueOrDefault("hash") is not string hash) continue;
                if (!HistoryText.IsHash(hash)) return null;
                result.Add(HistoryText.BlobsFolder + hash);
            }
        }
        return result;
    }

    internal static Snapshot TakeSnapshot(string root, bool includeVersions = true)
    {
        var configuration = HistoryFiles.Configuration(root);
        var inventory = TakeInventory(root);
        var notes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        // notePathInventory: the Apple scan's notes (saved links and file notes included).
        foreach (var path in FolderOperations.NotePaths(root))
        {
            notes[path] = File.ReadAllBytes(HistoryFiles.Full(root, path));
        }
        var records = inventory.Records.ToDictionary(path => path, path => File.ReadAllBytes(HistoryFiles.Full(root, path)), StringComparer.Ordinal);
        var metadata = inventory.Metadata.ToDictionary(path => path, path => File.ReadAllBytes(HistoryFiles.Full(root, path)), StringComparer.Ordinal);
        var groups = new List<Group>();
        if (includeVersions)
        {
            var identities = notes.Select(pair => HistoryFiles.Decode(pair.Value) is { } text ? new AppleNote(pair.Key, text) : null).OfType<AppleNote>().ToList();
            foreach (var entries in records.Keys.GroupBy(path => path.Split('/')[3], StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal))
            {
                var id = entries.Key;
                var matching = identities.Where(note => note.StableId == id).ToList();
                var title = matching.Count == 1 ? matching[0].Title : "History · " + id;
                if (HistoryText.Identity(id) && entries.All(path => path.Split('/').Length == 5))
                {
                    var (versions, problems) = HistoryFiles.Versions(root, id, entries.ToDictionary(path => path, path => records[path], StringComparer.Ordinal));
                    var listed = problems.Select(problem => title + ": " + problem).ToList();
                    if (matching.Count > 1) listed.Add(title + ": duplicate live note identities; automatic pruning is suspended.");
                    groups.Add(new Group(id, title, versions, listed));
                }
                else
                {
                    groups.Add(new Group(id, title, [], [title + ": unrecognized record layout is preserved during retention changes."]));
                }
            }
        }
        return new Snapshot { Root = root, Inventory = inventory, Notes = notes, Records = records, Metadata = metadata, Groups = groups, Configuration = configuration, LocalDrafts = LocalRecoveryDrafts() };
    }

    /// <summary><c>historyMaintenanceInventory</c>: every file under
    /// <c>.zerus</c> classified as a history record, blob, metadata JSON or
    /// unexpected (links and unknown files, which protect all blobs).</summary>
    internal static Inventory TakeInventory(string root)
    {
        var result = new Inventory(new(StringComparer.Ordinal), new(StringComparer.Ordinal), new(StringComparer.Ordinal), new(StringComparer.Ordinal));
        var directories = new Stack<string>();
        directories.Push(".zerus");
        while (directories.TryPop(out var directory))
        {
            var folder = new DirectoryInfo(HistoryFiles.Full(root, directory));
            if (!folder.Exists) continue;
            if (HistoryFiles.IsLink(folder))
            {
                throw new HistoryException("A linked metadata folder cannot be cleaned safely. Its files are preserved.");
            }
            foreach (var child in folder.EnumerateFileSystemInfos())
            {
                var path = directory + "/" + child.Name;
                if (HistoryFiles.IsLink(child))
                {
                    result.Unexpected.Add(path);
                    continue;
                }
                if (child is DirectoryInfo)
                {
                    if (path is ".zerus/native-transactions" or ".zerus/files" || RevisionFiles().IsMatch(path)) continue;
                    if (path.StartsWith(HistoryText.BlobsFolder, StringComparison.Ordinal))
                    {
                        result.Unexpected.Add(path);
                        continue;
                    }
                    directories.Push(path);
                    continue;
                }
                var json = child.Extension == ".json" && child.Name.Length > 5;
                if (path.StartsWith(HistoryText.NotesFolder, StringComparison.Ordinal))
                {
                    if (json) result.Records.Add(path);
                    else if (!child.Name.StartsWith('.')) result.Unexpected.Add(path);
                }
                else if (path.StartsWith(HistoryText.BlobsFolder, StringComparison.Ordinal))
                {
                    if (HistoryText.IsHash(child.Name)) result.Blobs.Add(path);
                    else if (!child.Name.StartsWith('.')) result.Unexpected.Add(path);
                }
                else if (json)
                {
                    result.Metadata.Add(path);
                }
            }
        }
        return result;
    }

    private static void Validate(Snapshot snapshot)
    {
        var inventory = TakeInventory(snapshot.Root);
        if (!inventory.SameAs(snapshot.Inventory))
        {
            throw new HistoryException("History or metadata files were added, removed or moved. Reload the review before continuing.");
        }
        var notes = FolderOperations.NotePaths(snapshot.Root);
        if (notes.Count != snapshot.Notes.Count || notes.Any(path => !snapshot.Notes.ContainsKey(path)))
        {
            throw new HistoryException("Notes were added, moved or removed. Reload the history review before continuing.");
        }
        foreach (var (path, bytes) in snapshot.Notes.Concat(snapshot.Records).Concat(snapshot.Metadata))
        {
            if (!HistoryFiles.Same(HistoryFiles.Read(snapshot.Root, path), bytes))
            {
                throw new HistoryException(path + " changed. Reload the history review before continuing.");
            }
        }
        if (!HistoryFiles.Same(HistoryFiles.Read(snapshot.Root, HistoryText.SettingsPath), snapshot.Configuration.Bytes))
        {
            throw new HistoryException("History settings changed. Reload the history review before continuing.");
        }
        if (!SameDrafts(LocalRecoveryDrafts(), snapshot.LocalDrafts))
        {
            throw new HistoryException("Recovery drafts changed. Reload the history review before removing files.");
        }
    }

    /// <summary><c>historyBlobCleanup</c>: blobs among
    /// <paramref name="candidates"/> (all when null) that no surviving
    /// record, metadata file or note refers to after
    /// <paramref name="changes"/>.</summary>
    private static (List<string> Removed, List<string> Warnings) BlobCleanup(List<(string Path, byte[]? Before, byte[]? After)> changes, Snapshot snapshot, bool collect, HashSet<string>? candidates)
    {
        var futureRecords = new Dictionary<string, byte[]?>(snapshot.Records.ToDictionary(pair => pair.Key, pair => (byte[]?)pair.Value), StringComparer.Ordinal);
        var futureMetadata = new Dictionary<string, byte[]?>(snapshot.Metadata.ToDictionary(pair => pair.Key, pair => (byte[]?)pair.Value), StringComparer.Ordinal);
        var futureNotes = new Dictionary<string, byte[]?>(snapshot.Notes.ToDictionary(pair => pair.Key, pair => (byte[]?)pair.Value), StringComparer.Ordinal);
        foreach (var change in changes)
        {
            if (change.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                futureNotes[change.Path] = change.After;
            }
            if (change.Path.StartsWith(HistoryText.NotesFolder, StringComparison.Ordinal) && change.Path.EndsWith(".json", StringComparison.Ordinal))
            {
                futureRecords[change.Path] = change.After;
            }
            else if (snapshot.Metadata.ContainsKey(change.Path) || (change.Path.StartsWith(".zerus/", StringComparison.Ordinal) && change.Path.EndsWith(".json", StringComparison.Ordinal) && !change.Path.StartsWith(HistoryText.BlobsFolder, StringComparison.Ordinal)))
            {
                futureMetadata[change.Path] = change.After;
            }
        }
        var blobPaths = snapshot.Inventory.Blobs.Where(path => candidates is null || candidates.Contains(path)).ToList();
        var warnings = new List<string>();
        var removed = new List<string>();
        if (!collect || blobPaths.Count == 0)
        {
            return (removed, warnings);
        }
        var canClean = snapshot.Inventory.Unexpected.Count == 0;
        var references = new List<string>();
        foreach (var (path, data) in futureRecords)
        {
            if (data is null) continue;
            if (HistoryFiles.ParseObject(data) is not { } value || HistoryText.Integer(value.GetValueOrDefault("schema")) != 1 || AppleJson.Objects(value.GetValueOrDefault("images")) is null)
            {
                canClean = false;
                warnings.Add("Unsupported history keeps image files protected: " + path);
                continue;
            }
            if (!Retention(value, references))
            {
                canClean = false;
                warnings.Add("Deeply nested history metadata keeps image files protected.");
            }
        }
        // This PC's recovery drafts count like metadata: an unreadable one keeps every image.
        foreach (var data in futureMetadata.Values.Concat(snapshot.LocalDrafts.Values))
        {
            if (data is null) continue;
            object? value;
            try
            {
                value = AppleJson.Parse(data);
            }
            catch (System.Text.Json.JsonException)
            {
                canClean = false;
                warnings.Add("Unreadable metadata keeps history image files protected.");
                continue;
            }
            if (!Retention(value, references))
            {
                canClean = false;
                warnings.Add("Deeply nested metadata keeps history image files protected.");
            }
        }
        foreach (var data in futureNotes.Values)
        {
            if (data is null) continue;
            var text = HistoryFiles.Decode(data) ?? throw new HistoryException("A note is not UTF-8. No history files were removed.");
            Retention(text, references);
        }
        if (canClean)
        {
            var referenced = HexWindows(references);
            var touched = changes.Select(change => change.Path).ToHashSet(StringComparer.Ordinal);
            removed.AddRange(blobPaths.Order(StringComparer.Ordinal).Where(path => !referenced.Contains(path[(path.LastIndexOf('/') + 1)..]) && !touched.Contains(path)));
        }
        else
        {
            warnings.AddRange(snapshot.Inventory.Unexpected.Select(path => "Unrecognized file prevents image cleanup: " + path));
        }
        return (removed, warnings.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList());
    }

    /// <summary><c>retentionStrings</c>: every string a value could name a
    /// file with, including escaped-slash, percent-decoded, nested JSON,
    /// base64 and front-matter forms. False when nesting is too deep.</summary>
    internal static bool Retention(object? value, List<string> output, int depth = 0)
    {
        if (depth >= 64)
        {
            return false;
        }
        switch (value)
        {
            case Dictionary<string, object?> map:
                return map.Values.All(item => Retention(item, output, depth + 1));
            case List<object?> list:
                return list.All(item => Retention(item, output, depth + 1));
            case string text:
                output.Add(text);
                output.Add(text.Replace("\\/", "/", StringComparison.Ordinal));
                output.Add(AppleText.PercentDecode(text) ?? Uri.UnescapeDataString(text));
                var ok = true;
                var trimmed = text.TrimStart();
                if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
                {
                    try
                    {
                        ok &= Retention(AppleJson.Parse(Encoding.UTF8.GetBytes(text)), output, depth + 1);
                    }
                    catch (System.Text.Json.JsonException)
                    {
                    }
                }
                if (text.Length >= 8 && Base64().IsMatch(text))
                {
                    var buffer = new byte[text.Length];
                    if (Convert.TryFromBase64String(text, buffer, out var written) && HistoryFiles.Decode(buffer[..written]) is { } decoded && decoded != text)
                    {
                        ok &= Retention(decoded, output, depth + 1);
                    }
                }
                if (text.Contains("---", StringComparison.Ordinal))
                {
                    foreach (var entry in new AppleFrontmatter(text).Entries)
                    {
                        if (entry.Value is not { } property) continue;
                        IEnumerable<string> selections = property.Kind == AppleValueKind.List ? property.Items : property.Display.Length == 0 ? [] : [property.Display];
                        foreach (var item in selections) ok &= Retention(item, output, depth + 1);
                    }
                }
                return ok;
            default:
                return true;
        }
    }

    /// <summary><c>hexWindows</c>: every 64-character lowercase-hex window in
    /// the UTF-8 of each string.</summary>
    internal static HashSet<string> HexWindows(IEnumerable<string> strings)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var text in strings)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            var start = 0;
            while (start < bytes.Length)
            {
                if (!IsLowerHex(bytes[start]))
                {
                    start++;
                    continue;
                }
                var end = start;
                while (end < bytes.Length && IsLowerHex(bytes[end])) end++;
                for (var offset = start; offset <= end - 64; offset++)
                {
                    result.Add(Encoding.ASCII.GetString(bytes, offset, 64));
                }
                start = end;
            }
        }
        return result;
    }

    private static bool IsLowerHex(byte value) => value is (>= (byte)'0' and <= (byte)'9') or (>= (byte)'a' and <= (byte)'f');

    [GeneratedRegex(@"^\.zerus/revisions/notes/[^/]+/files$")]
    private static partial Regex RevisionFiles();

    [GeneratedRegex("^[A-Za-z0-9+/]+={0,2}$")]
    private static partial Regex Base64();
}
