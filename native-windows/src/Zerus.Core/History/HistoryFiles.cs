using System.Text;

namespace Zerus.Core.History;

/// <summary>One decoded <c>.zerus/history/notes/&lt;note&gt;/&lt;id&gt;.json</c>
/// record (<c>NativeHistoryVersion</c>).</summary>
internal sealed class HistoryRecord
{
    public required string Path { get; init; }
    public required byte[] Bytes { get; init; }
    public required Dictionary<string, object?> Object { get; init; }
    public required string Id { get; init; }
    public string? ParentId { get; init; }
    public required string Timestamp { get; init; }
    public required string Source { get; init; }
    public bool Kept { get; init; }
    public string? Label { get; init; }
    public bool Checkpoint { get; init; }
    public int Depth { get; init; }
    public required string Hash { get; init; }
    public string? Content { get; set; }
    public bool Alternate { get; set; }
    public bool Incomplete { get; set; }

    public List<Dictionary<string, object?>> Images => AppleJson.Objects(Object.GetValueOrDefault("images")) ?? [];
}

/// <summary>Configuration read from <c>.zerus/history-settings.json</c>
/// (<c>NativeHistoryConfiguration</c>).</summary>
internal sealed record HistoryConfiguration(byte[]? Bytes, bool Enabled, int? Limit);

/// <summary>A note and its automatic history as read from disk
/// (<c>NativeHistorySnapshot</c>).</summary>
internal sealed class HistoryState
{
    public required string Root { get; init; }
    public required AppleNote Note { get; init; }
    public required byte[] NoteBytes { get; init; }
    public string? NoteId { get; init; }
    public required List<HistoryRecord> Versions { get; init; }
    public required Dictionary<string, byte[]> Records { get; init; }
    public required List<string> Problems { get; init; }
    public required HistoryConfiguration Configuration { get; init; }
    public required HashSet<string> Unreadable { get; init; }
}

/// <summary>File access confined to the vault, with the byte-exact
/// expectations the Apple journal checks.</summary>
internal static class HistoryFiles
{
    public static string Full(string root, string relative)
    {
        if (relative.Length == 0 || relative.StartsWith('/') || relative.Contains('\\', StringComparison.Ordinal)
            || relative.Split('/').Any(part => part is "" or "." or ".."))
        {
            throw new HistoryException("This path is outside the vault.");
        }
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var full = Path.GetFullPath(Path.Combine(fullRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new HistoryException("This path is outside the vault.");
        }
        return full;
    }

    public static byte[]? Read(string root, string relative)
    {
        var full = Full(root, relative);
        return File.Exists(full) ? File.ReadAllBytes(full) : null;
    }

    public static bool IsLink(FileSystemInfo info) => info.LinkTarget is not null;

    /// <summary>Swift <c>NativeHistory.unreadableFile</c>: an I/O failure
    /// rather than a validation failure.</summary>
    public static bool Unreadable(Exception error) => error is IOException or UnauthorizedAccessException;

    /// <summary><c>NoteDocument.decodeUTF8</c>: strict UTF-8; a BOM stays
    /// part of the text.</summary>
    public static string? Decode(byte[] bytes)
    {
        try
        {
            return NoteEdit.Utf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    public static Dictionary<string, object?>? ParseObject(byte[] bytes)
    {
        try
        {
            return AppleJson.Parse(bytes) as Dictionary<string, object?>;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    public static byte[] Json(Dictionary<string, object?> value)
    {
        try
        {
            return Encoding.UTF8.GetBytes(AppleJson.Write(value, pretty: false));
        }
        catch (AppleJsonUnsupportedException error)
        {
            throw new HistoryException("This version contains " + error.Message + ", which Zerus on Windows can’t write exactly like the Mac and iPhone apps yet. Its data is preserved.");
        }
    }

    /// <summary>Checks <paramref name="before"/> (null: must not exist), then
    /// writes <paramref name="after"/> through a temporary sibling, or
    /// deletes the file when it is null.</summary>
    public static void Replace(string root, string relative, byte[]? before, byte[]? after)
    {
        var full = Full(root, relative);
        var current = File.Exists(full) ? File.ReadAllBytes(full) : null;
        if (!Same(current, before))
        {
            throw new HistoryException(relative + " changed outside Zerus. No further history files were changed; reload and try again.");
        }
        if (Same(before, after))
        {
            return;
        }
        if (after is null)
        {
            File.Delete(full);
            return;
        }
        var parent = Path.GetDirectoryName(full)!;
        Directory.CreateDirectory(parent);
        // A dot-prefixed sibling is ignored by every history inventory.
        var temporary = Path.Combine(parent, ".zerus-write-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllBytes(temporary, after);
            File.Move(temporary, full, overwrite: before is not null);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    public static bool Same(byte[]? left, byte[]? right) =>
        left is null ? right is null : right is not null && left.AsSpan().SequenceEqual(right);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary><c>historyConfiguration()</c>. A missing file means enabled
    /// with ten checkpoint families.</summary>
    public static HistoryConfiguration Configuration(string root)
    {
        var bytes = Read(root, HistoryText.SettingsPath);
        if (bytes is null)
        {
            return new HistoryConfiguration(null, true, 10);
        }
        if (ParseObject(bytes) is not { } value || value.GetValueOrDefault("enabled") is not bool enabled
            || !value.TryGetValue("checkpointLimit", out var limit) || (limit is not null && HistoryText.Integer(limit) is null))
        {
            throw new HistoryException("History settings are unsupported. The original settings are preserved.");
        }
        return new HistoryConfiguration(bytes, enabled, limit is null ? null : Math.Clamp(HistoryText.Integer(limit)!.Value, 1, 100));
    }

    /// <summary><c>historyRecordPaths</c>: the note's <c>*.json</c> records.</summary>
    public static HashSet<string> RecordPaths(string root, string noteId)
    {
        if (!HistoryText.Identity(noteId))
        {
            throw new HistoryException("This note has an unsupported history identity.");
        }
        var prefix = HistoryText.NotesFolder + noteId;
        var folder = new DirectoryInfo(Full(root, prefix));
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (!folder.Exists)
        {
            return result;
        }
        foreach (var file in folder.EnumerateFileSystemInfos())
        {
            if (IsLink(file))
            {
                throw new HistoryException("History contains an unsupported linked file. Its data is preserved.");
            }
            if (file is FileInfo && file.Name.EndsWith(".json", StringComparison.Ordinal) && file.Name.Length > 5)
            {
                result.Add(prefix + "/" + file.Name);
            }
        }
        return result;
    }

    /// <summary><c>historySnapshot(notePath:identity:)</c>.</summary>
    public static HistoryState State(string root, string notePath, string? identity = null)
    {
        var noteBytes = Read(root, notePath) ?? throw new HistoryException("The note no longer exists.");
        var text = Decode(noteBytes) ?? throw new HistoryException("The note is not UTF-8.");
        var note = new AppleNote(notePath, text);
        var configuration = Configuration(root);
        var noteId = identity ?? note.StableId;
        var records = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var unreadable = new HashSet<string>(StringComparer.Ordinal);
        if (noteId is null)
        {
            return new HistoryState { Root = root, Note = note, NoteBytes = noteBytes, Versions = [], Records = records, Problems = [], Configuration = configuration, Unreadable = unreadable };
        }
        foreach (var path in RecordPaths(root, noteId))
        {
            try
            {
                records[path] = File.ReadAllBytes(Full(root, path));
            }
            catch (Exception error) when (Unreadable(error))
            {
                unreadable.Add(path);
            }
        }
        var (versions, problems) = Versions(root, noteId, records);
        problems.AddRange(unreadable.Order(StringComparer.Ordinal).Select(path => path[(path.LastIndexOf('/') + 1)..] + ": could not be read and may still be downloading. The file is untouched."));
        return new HistoryState { Root = root, Note = note, NoteBytes = noteBytes, NoteId = noteId, Versions = versions, Records = records, Problems = problems, Configuration = configuration, Unreadable = unreadable };
    }

    /// <summary><c>historyVersions(noteID:records:)</c>: validates every
    /// record, rebuilds delta chains, and marks alternate branches and
    /// versions with missing text or image data.</summary>
    public static (List<HistoryRecord> Versions, List<string> Problems) Versions(string root, string noteId, Dictionary<string, byte[]> records)
    {
        var versions = new List<HistoryRecord>();
        var problems = new List<string>();
        foreach (var (path, data) in records.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var o = ParseObject(data);
            if (o is null || HistoryText.Integer(o.GetValueOrDefault("schema")) != 1 || o.GetValueOrDefault("noteId") as string != noteId
                || o.GetValueOrDefault("id") is not string id || !HistoryText.Identity(id)
                || o.GetValueOrDefault("timestamp") is not string time || HistoryText.ParseDate(time) is null
                || o.GetValueOrDefault("source") is not string source || HistoryText.Integer(o.GetValueOrDefault("depth")) is not { } depth
                || o.GetValueOrDefault("resultHash") is not string hash || !HistoryText.IsHash(hash)
                || o.GetValueOrDefault("kind") is not ("checkpoint" or "delta")
                || !o.TryGetValue("parentId", out var parent) || parent is not (null or string)
                || o.GetValueOrDefault("kept") is not bool kept
                || !o.TryGetValue("label", out var label) || label is not (null or string)
                || AppleJson.Objects(o.GetValueOrDefault("images")) is null)
            {
                problems.Add(path[(path.LastIndexOf('/') + 1)..] + ": incomplete or unsupported record; its bytes are preserved.");
                continue;
            }
            versions.Add(new HistoryRecord
            {
                Path = path, Bytes = data, Object = o, Id = id, ParentId = parent as string, Timestamp = time, Source = source,
                Kept = kept, Label = label as string, Checkpoint = (string)o["kind"]! == "checkpoint", Depth = depth, Hash = hash,
            });
        }
        var grouped = versions.GroupBy(version => version.Id, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        var contents = new Dictionary<string, string>(StringComparer.Ordinal);
        var resolving = new HashSet<string>(StringComparer.Ordinal);
        string Resolve(string id, int depth)
        {
            if (contents.TryGetValue(id, out var known)) return known;
            if (depth >= 1024 || !grouped.TryGetValue(id, out var rows) || rows.Count != 1 || !resolving.Add(id))
            {
                throw new HistoryException("Missing, duplicate or circular history parent.");
            }
            try
            {
                var version = rows[0];
                string content;
                if (version.Checkpoint)
                {
                    content = version.Object.GetValueOrDefault("content") as string ?? throw new HistoryException("Missing checkpoint.");
                }
                else
                {
                    if (version.ParentId is not { } parentId || version.Object.GetValueOrDefault("delta") is not Dictionary<string, object?> delta)
                    {
                        throw new HistoryException("Missing parent or delta.");
                    }
                    var parent = Resolve(parentId, depth + 1);
                    if (version.Object.GetValueOrDefault("baseHash") as string != HistoryText.Hash(parent))
                    {
                        throw new HistoryException("History parent hash mismatch.");
                    }
                    content = HistoryText.Apply(delta, parent);
                }
                if (HistoryText.Hash(content) != version.Hash)
                {
                    throw new HistoryException("History content hash mismatch.");
                }
                contents[id] = content;
                return content;
            }
            finally
            {
                resolving.Remove(id);
            }
        }
        foreach (var version in versions)
        {
            try
            {
                Resolve(version.Id, 0);
            }
            catch (HistoryException)
            {
            }
        }
        var children = versions.Where(version => version.ParentId is not null).Select(version => version.ParentId!).ToHashSet(StringComparer.Ordinal);
        var tip = versions.Where(version => !children.Contains(version.Id)).OrderByDescending(version => version.Timestamp, StringComparer.Ordinal).FirstOrDefault();
        var ancestors = new HashSet<string>(StringComparer.Ordinal);
        var cursor = tip?.Id;
        while (cursor is not null && ancestors.Add(cursor))
        {
            cursor = grouped.TryGetValue(cursor, out var rows) ? rows[0].ParentId : null;
        }
        var blobValidity = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var version in versions)
        {
            version.Content = contents.GetValueOrDefault(version.Id);
            version.Alternate = !ancestors.Contains(version.Id);
            version.Incomplete = version.Content is null;
            if (version.Content is { } content)
            {
                var captured = version.Images.Select(image => image.GetValueOrDefault("path") as string).OfType<string>().ToHashSet(StringComparer.Ordinal);
                foreach (var link in HistoryText.ImageLinks(new AppleNote("Note.md", content).Body))
                {
                    if (!HistoryText.HasScheme(link.Value) && !captured.Contains(link.Value)) version.Incomplete = true;
                }
            }
            foreach (var image in version.Images)
            {
                if (image.GetValueOrDefault("hash") is not string hash || !HistoryText.IsHash(hash)
                    || image.GetValueOrDefault("path") is not string path || HistoryText.HasScheme(path))
                {
                    version.Incomplete = true;
                    continue;
                }
                if (!blobValidity.TryGetValue(hash, out var valid))
                {
                    try
                    {
                        valid = Read(root, HistoryText.BlobsFolder + hash) is { } bytes && HistoryText.Hash(bytes) == hash;
                    }
                    catch (Exception error) when (Unreadable(error))
                    {
                        valid = false;
                    }
                    blobValidity[hash] = valid;
                }
                if (!valid) version.Incomplete = true;
            }
        }
        if (grouped.Values.Any(rows => rows.Count > 1))
        {
            problems.Add("Duplicate history identities are preserved; affected versions cannot be restored.");
        }
        return (versions.OrderByDescending(version => version.Timestamp, StringComparer.Ordinal).ToList(), problems);
    }

    /// <summary>Stable identities of every note in the vault (including
    /// Trash), for the duplicate-identity checks.</summary>
    public static int NotesWithIdentity(string root, string noteId)
    {
        var count = 0;
        foreach (var path in FolderOperations.NotePaths(root))
        {
            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(Full(root, path));
            }
            catch (Exception error) when (Unreadable(error) || error is HistoryException)
            {
                continue;
            }
            if (Decode(bytes) is { } text && new AppleNote(path, text).StableId == noteId) count++;
        }
        return count;
    }
}
