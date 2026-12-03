using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Zerus.Core.History;

namespace Zerus.Core.Cleanup;

/// <summary>One deliberate revision of a note
/// (<c>NativeNoteRevision</c>).</summary>
public sealed record NoteRevision(string Id, int Number, string CreatedAt, string Content, string? DeletedAt)
{
    public DateTimeOffset? Date => HistoryText.ParseDate(CreatedAt);
}

/// <summary>
/// <c>NativeRevisionIndex</c> (native-ios/Sources/NativeRevisions.swift): a
/// validated <c>.zerus/revisions/notes/&lt;id&gt;/index.json</c>. Foreign
/// fields are kept in <see cref="Object"/> so a rewrite preserves them.
/// </summary>
internal sealed class RevisionIndex
{
    public required byte[] Bytes { get; init; }
    public required string NoteId { get; init; }
    public required string CurrentId { get; init; }
    public required int NextNumber { get; init; }
    public required IReadOnlyList<NoteRevision> Revisions { get; init; }

    /// <summary>A fresh, mutable copy of the parsed JSON.</summary>
    public Dictionary<string, object?> Object => (Dictionary<string, object?>)AppleJson.Parse(Bytes)!;

    public IReadOnlyList<string> OwnedFiles =>
        Object.GetValueOrDefault("ownedFiles") is List<object?> files ? files.OfType<string>().ToList() : [];

    public static RevisionIndex Parse(byte[] bytes, string noteId)
    {
        static NoteOperationException Invalid() => new("This note’s revision data is incomplete or unsupported. Its original files are preserved.");
        Dictionary<string, object?>? value;
        try
        {
            value = AppleJson.Parse(bytes) as Dictionary<string, object?>;
        }
        catch (JsonException)
        {
            throw Invalid();
        }
        // NSNumber schema/nextNumber: integers only (a boolean is not a number).
        if (value is null || Whole(value.GetValueOrDefault("schema")) != 1 || value.GetValueOrDefault("noteId") as string != noteId
            || value.GetValueOrDefault("currentId") is not string current
            || Whole(value.GetValueOrDefault("nextNumber")) is not { } next || next < 2 || next == int.MaxValue
            || AppleJson.Objects(value.GetValueOrDefault("revisions")) is not { } rows)
        {
            throw Invalid();
        }
        var revisions = new List<NoteRevision>();
        foreach (var row in rows)
        {
            if (row.GetValueOrDefault("id") is not string id || id.Length == 0
                || Whole(row.GetValueOrDefault("number")) is not { } number || number <= 0 || number >= next
                || row.GetValueOrDefault("createdAt") is not string created || HistoryText.ParseDate(created) is null
                || row.GetValueOrDefault("content") is not string content
                || (row.TryGetValue("deletedAt", out var deleted) && (deleted is not string deletedAt || HistoryText.ParseDate(deletedAt) is null)))
            {
                throw Invalid();
            }
            revisions.Add(new NoteRevision(id, number, created, content, deleted as string));
        }
        if (revisions.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count() != rows.Count
            || revisions.Select(row => row.Number).Distinct().Count() != rows.Count
            || !revisions.Any(row => row.Id == current && row.DeletedAt is null)
            || (value.TryGetValue("commitToken", out var token) && token is not string))
        {
            throw Invalid();
        }
        if (value.TryGetValue("ownedFiles", out var files)
            && (files is not List<object?> list || !list.All(item => item is string path && CleanupPaths.Valid(path))))
        {
            throw Invalid();
        }
        return new RevisionIndex { Bytes = bytes, NoteId = noteId, CurrentId = current, NextNumber = next, Revisions = revisions };
    }

    /// <summary>An <c>NSNumber</c> integer (<c>intValue</c> equal to
    /// <c>doubleValue</c>); negative values included.</summary>
    private static int? Whole(object? value)
    {
        if (value is not AppleJsonNumber number
            || !double.TryParse(number.Raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            || !double.IsFinite(parsed) || parsed != Math.Floor(parsed) || parsed > int.MaxValue || parsed < int.MinValue)
        {
            return null;
        }
        return (int)parsed;
    }
}

/// <summary>Path rules shared by the cleanup ports.</summary>
internal static partial class CleanupPaths
{
    /// <summary><c>NativeRevisionIndex.validPath</c>.</summary>
    public static bool Valid(string path) =>
        path.Length > 0 && !path.StartsWith('/') && !path.Contains('\\', StringComparison.Ordinal) && !path.Contains('\0', StringComparison.Ordinal)
        && !path.Split('/').Any(part => part is "" or "." or "..") && !Drive().IsMatch(path);

    public static bool Hidden(string path) => path.Split('/').Any(part => part.StartsWith('.'));

    public static bool Markdown(string path) => AppleText.PathExtension(path).ToLowerInvariant() is "md" or "markdown";

    /// <summary>The vault-relative path of <paramref name="full"/>, or null
    /// when it is not inside the vault.</summary>
    public static string? Relative(string root, string full)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        return full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) && full.Length > fullRoot.Length
            ? full[fullRoot.Length..].Replace(Path.DirectorySeparatorChar, '/')
            : null;
    }

    /// <summary><c>resolveResource</c>: the first candidate that exists,
    /// as a vault-relative path; null for remote, missing or outside files.
    /// Like the Apple apps, a candidate reached through a link is resolved by
    /// the file system; this port then reports the path as written.</summary>
    public static string? Resolve(string root, string reference, string notePath)
    {
        foreach (var candidate in VaultFiles.ResourceCandidates(reference, notePath, root))
        {
            if (File.Exists(candidate) || Directory.Exists(candidate))
            {
                return Relative(root, candidate);
            }
        }
        return null;
    }

    /// <summary>True when any component of <paramref name="path"/> is a
    /// symbolic link or junction.</summary>
    public static bool Aliased(string root, string path)
    {
        var current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        foreach (var part in path.Split('/'))
        {
            current = Path.Combine(current, part);
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (info.Exists && info.LinkTarget is not null)
            {
                return true;
            }
        }
        return false;
    }

    public static byte[]? Read(string root, string path) => VaultTransaction.Existing(VaultTransaction.Full(root, path));

    public static bool SameRoot(string left, string right) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)), StringComparison.OrdinalIgnoreCase);

    /// <summary><c>CharacterSet.urlPathAllowed</c>.</summary>
    public static bool UrlPathAllowed(Rune rune) =>
        rune.Value < 128 && (char.IsAsciiLetterOrDigit((char)rune.Value) || "!$&'()*+,-./:=@_~".Contains((char)rune.Value, StringComparison.Ordinal));

    /// <summary><c>urlPathAllowed</c> without <c>?</c>, <c>#</c> and <c>%</c>.</summary>
    public static string EncodeUri(string path) => AppleText.PercentEncode(path, UrlPathAllowed);

    /// <summary><c>addingPercentEncoding(withAllowedCharacters: .urlPathAllowed)</c>
    /// (which keeps <c>%</c>).</summary>
    public static string EncodePath(string path) => AppleText.PercentEncode(path, rune => rune.Value == '%' || UrlPathAllowed(rune));

    [GeneratedRegex("^[A-Za-z]:")]
    private static partial Regex Drive();
}

/// <summary>
/// <c>VaultFiles.retentionStrings</c>: every string a value could name a
/// file with. Throws <see cref="NoteOperationException"/> when nesting is too
/// deep (the Apple apps then keep the file).
/// </summary>
internal static class Retention
{
    public static List<string> Strings(object? value)
    {
        var output = new List<string>();
        if (!HistoryMaintenance.Retention(value, output))
        {
            throw new NoteOperationException("A revision record has deeply nested metadata. Its files are preserved; cleanup was canceled.");
        }
        return output;
    }

    /// <summary><c>try? JSONSerialization.jsonObject(with:)</c> then
    /// <see cref="Strings"/>; null when either fails.</summary>
    public static List<string>? Json(byte[] bytes)
    {
        object? value;
        try
        {
            value = AppleJson.Parse(bytes);
        }
        catch (JsonException)
        {
            return null;
        }
        var output = new List<string>();
        return HistoryMaintenance.Retention(value, output) ? output : null;
    }

    public static bool Mentions(IEnumerable<string> values, string path)
    {
        var encoded = CleanupPaths.EncodeUri(path);
        return values.Any(value => value.Contains(path, StringComparison.Ordinal) || value.Contains(encoded, StringComparison.Ordinal));
    }
}

/// <summary>
/// A <c>NativeHistoryMaintenanceSnapshot</c> over the Apple note scan
/// (Trash, saved links and file notes included): the <c>.zerus</c>
/// inventory, every history record and metadata JSON, the history
/// settings, and whether any history group has problems.
/// </summary>
internal sealed class CleanupHistory
{
    public required string Root { get; init; }
    public required HistoryMaintenance.Inventory Inventory { get; init; }
    public required Dictionary<string, byte[]> Notes { get; init; }
    public required Dictionary<string, byte[]> Records { get; init; }
    public required Dictionary<string, byte[]> Metadata { get; init; }
    public required byte[]? Settings { get; init; }
    public required IReadOnlyList<string> Problems { get; init; }

    /// <summary>This PC's recovery draft files when the snapshot was taken
    /// (<c>localDrafts</c>): they count as references, and a change to them
    /// refuses the reviewed cleanup.</summary>
    public IReadOnlyDictionary<string, byte[]> LocalDrafts { get; init; } = new Dictionary<string, byte[]>();

    /// <summary><c>historyMaintenanceSnapshot(includeVersions:)</c>.
    /// <paramref name="recordFilter"/> limits which records are read (the
    /// note-trash snapshot reads only the deleted notes' records).</summary>
    public static CleanupHistory Take(string root, CleanupNotes notes, bool includeVersions, Func<string, bool>? recordFilter = null, bool metadata = true)
    {
        try
        {
            var settings = HistoryFiles.Configuration(root).Bytes;
            var inventory = HistoryMaintenance.TakeInventory(root);
            var records = inventory.Records.Where(path => recordFilter?.Invoke(path) ?? true)
                .ToDictionary(path => path, path => File.ReadAllBytes(HistoryFiles.Full(root, path)), StringComparer.Ordinal);
            var meta = metadata
                ? inventory.Metadata.ToDictionary(path => path, path => File.ReadAllBytes(HistoryFiles.Full(root, path)), StringComparer.Ordinal)
                : new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var problems = inventory.Unexpected.Select(path => "Linked or unrecognized metadata file preserved: " + path).ToList();
            if (includeVersions)
            {
                foreach (var entries in records.Keys.GroupBy(path => path.Split('/')[3], StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal))
                {
                    var id = entries.Key;
                    var matching = notes.Notes.Where(note => note.StableId == id).ToList();
                    var title = matching.Count == 1 ? matching[0].Title : "History · " + id;
                    if (HistoryText.Identity(id) && entries.All(path => path.Split('/').Length == 5))
                    {
                        var (_, found) = HistoryFiles.Versions(root, id, entries.ToDictionary(path => path, path => records[path], StringComparer.Ordinal));
                        problems.AddRange(found.Select(problem => title + ": " + problem));
                        if (matching.Count > 1) problems.Add(title + ": duplicate live note identities; automatic pruning is suspended.");
                    }
                    else
                    {
                        problems.Add(title + ": unrecognized record layout is preserved during retention changes.");
                    }
                }
            }
            return new CleanupHistory { Root = root, Inventory = inventory, Notes = notes.Bytes, Records = records, Metadata = meta, Settings = settings, Problems = problems, LocalDrafts = HistoryMaintenance.LocalRecoveryDrafts() };
        }
        catch (HistoryException error)
        {
            throw new NoteOperationException(error.Message);
        }
    }

    /// <summary><c>validateHistoryMaintenance</c>.</summary>
    public void Validate()
    {
        HistoryMaintenance.Inventory current;
        try
        {
            if (!HistoryMaintenance.SameDrafts(HistoryMaintenance.LocalRecoveryDrafts(), LocalDrafts))
            {
                throw new NoteOperationException("Recovery drafts changed. Reload the history review before removing files.");
            }
            current = HistoryMaintenance.TakeInventory(Root);
        }
        catch (HistoryException error)
        {
            throw new NoteOperationException(error.Message);
        }
        if (!current.SameAs(Inventory))
        {
            throw new NoteOperationException("History or metadata files were added, removed or moved. Reload the review before continuing.");
        }
        if (!FolderOperations.NotePaths(Root).SetEquals(Notes.Keys))
        {
            throw new NoteOperationException("Notes were added, moved or removed. Reload the history review before continuing.");
        }
    }

    /// <summary>
    /// <c>historyBlobCleanup</c>: appends read dependencies for every record,
    /// metadata file, note and the settings, plus deletions of
    /// <paramref name="candidates"/> blobs (all when null) that nothing will
    /// refer to after <paramref name="original"/>.
    /// </summary>
    public (List<FileChange> Changes, List<string> Removed, List<string> Warnings) BlobCleanup(List<FileChange> original, HashSet<string>? candidates)
    {
        var changes = original.ToList();
        var known = new HashSet<string>(original.Select(change => change.Path), StringComparer.Ordinal);
        var references = new List<string>();
        var warnings = new List<string>();
        var futureRecords = Records.ToDictionary(pair => pair.Key, pair => (byte[]?)pair.Value, StringComparer.Ordinal);
        var futureMetadata = Metadata.ToDictionary(pair => pair.Key, pair => (byte[]?)pair.Value, StringComparer.Ordinal);
        var futureNotes = Notes.ToDictionary(pair => pair.Key, pair => (byte[]?)pair.Value, StringComparer.Ordinal);
        foreach (var change in original)
        {
            if (change.Path.StartsWith(HistoryText.NotesFolder, StringComparison.Ordinal) && change.Path.EndsWith(".json", StringComparison.Ordinal))
            {
                futureRecords[change.Path] = change.After;
            }
            else if (Metadata.ContainsKey(change.Path) || (change.Path.StartsWith(".zerus/", StringComparison.Ordinal) && change.Path.EndsWith(".json", StringComparison.Ordinal) && !change.Path.StartsWith(HistoryText.BlobsFolder, StringComparison.Ordinal)))
            {
                futureMetadata[change.Path] = change.After;
            }
            if (AppleText.PathExtension(change.Path).Equals("md", StringComparison.OrdinalIgnoreCase))
            {
                futureNotes[change.Path] = change.After;
            }
        }
        var blobs = Inventory.Blobs.Where(path => candidates is null || candidates.Contains(path)).ToList();
        var collect = blobs.Count > 0;
        var canClean = Inventory.Unexpected.Count == 0;
        if (collect)
        {
            foreach (var (path, data) in futureRecords)
            {
                if (data is null) continue;
                if (HistoryFiles.ParseObject(data) is not { } value || HistoryText.Integer(value.GetValueOrDefault("schema")) != 1 || AppleJson.Objects(value.GetValueOrDefault("images")) is null)
                {
                    canClean = false;
                    warnings.Add("Unsupported history keeps image files protected: " + path);
                    continue;
                }
                if (!HistoryMaintenance.Retention(value, references))
                {
                    canClean = false;
                    warnings.Add("Deeply nested history metadata keeps image files protected.");
                }
            }
            foreach (var data in futureMetadata.Values.Concat(LocalDrafts.Values))
            {
                if (data is null) continue;
                object? value;
                try
                {
                    value = AppleJson.Parse(data);
                }
                catch (JsonException)
                {
                    canClean = false;
                    warnings.Add("Unreadable metadata keeps history image files protected.");
                    continue;
                }
                if (!HistoryMaintenance.Retention(value, references))
                {
                    canClean = false;
                    warnings.Add("Deeply nested metadata keeps history image files protected.");
                }
            }
            foreach (var data in futureNotes.Values)
            {
                if (data is null) continue;
                var text = HistoryFiles.Decode(data) ?? throw new NoteOperationException("A note is not UTF-8. No history files were removed.");
                Retention.Strings(text).ForEach(references.Add);
            }
        }
        foreach (var (path, data) in Records.Concat(Metadata))
        {
            if (known.Add(path)) changes.Add(new FileChange(path, data, data));
        }
        foreach (var (path, data) in Notes)
        {
            if (known.Add(path)) changes.Add(new FileChange(path, data, data));
        }
        if (known.Add(HistoryText.SettingsPath))
        {
            changes.Add(new FileChange(HistoryText.SettingsPath, Settings, Settings));
        }
        var removed = new List<string>();
        if (collect && canClean)
        {
            var referenced = HistoryMaintenance.HexWindows(references);
            foreach (var path in blobs.Order(StringComparer.Ordinal))
            {
                if (referenced.Contains(path[(path.LastIndexOf('/') + 1)..]) || known.Contains(path)) continue;
                changes.Add(new FileChange(path, File.ReadAllBytes(HistoryFiles.Full(Root, path)), null));
                removed.Add(path);
            }
        }
        else if (collect)
        {
            warnings.AddRange(Inventory.Unexpected.Select(path => "Unrecognized file prevents image cleanup: " + path));
        }
        return (changes, removed, warnings.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList());
    }
}

/// <summary>The notes the Apple scan reads, with their exact bytes.</summary>
internal sealed class CleanupNotes
{
    public required Dictionary<string, byte[]> Bytes { get; init; }
    public required List<AppleNote> Notes { get; init; }

    public static CleanupNotes Scan(string root)
    {
        var bytes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var notes = new List<AppleNote>();
        foreach (var path in FolderOperations.NotePaths(root))
        {
            var data = File.ReadAllBytes(VaultTransaction.Full(root, path));
            var text = HistoryFiles.Decode(data) ?? throw new NoteOperationException($"{path} is not a UTF-8 Markdown file. Convert it before permanent cleanup.");
            bytes[path] = data;
            notes.Add(new AppleNote(path, text));
        }
        return new CleanupNotes { Bytes = bytes, Notes = notes };
    }

    public bool SameAs(CleanupNotes other) =>
        Bytes.Count == other.Bytes.Count && Bytes.All(pair => other.Bytes.TryGetValue(pair.Key, out var data) && VaultTransaction.Same(data, pair.Value));
}

/// <summary>Conversions between this port's internal failures and the
/// user-facing <see cref="NoteOperationException"/>.</summary>
internal static class CleanupErrors
{
    public static T Run<T>(Func<T> work)
    {
        try
        {
            return work();
        }
        catch (HistoryException error)
        {
            throw new NoteOperationException(error.Message);
        }
        catch (AppleJsonUnsupportedException error)
        {
            throw new NoteOperationException($"This change would write {error.Message} that Zerus on Mac and iPhone may save differently. {FolderOperations.Elsewhere}");
        }
        catch (DecoderFallbackException)
        {
            throw new NoteOperationException("A file is not valid UTF-8. Its bytes are preserved.");
        }
    }

    public static void Run(Action work) => Run(() =>
    {
        work();
        return 0;
    });
}
