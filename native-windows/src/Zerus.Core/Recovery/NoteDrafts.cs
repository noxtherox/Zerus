using System.Text;
using System.Text.Json;

namespace Zerus.Core.Recovery;

/// <summary>One retained note draft (<c>MacNoteRecoveryRecord</c>): the text
/// the editor held for a note that was not, or could not be, saved.</summary>
public sealed class NoteDraftRecord
{
    internal NoteDraftRecord(string? windowId, string file, byte[] bytes, string vault, string path, string baseline, string body, DateTimeOffset modified)
    {
        WindowId = windowId;
        File = file;
        Bytes = bytes;
        Vault = vault;
        Path = path;
        Baseline = baseline;
        Body = body;
        Modified = modified;
    }

    public string? WindowId { get; }
    public string File { get; }
    internal byte[] Bytes { get; }
    public string Vault { get; }
    /// <summary>The note's vault-relative path when the draft was kept.</summary>
    public string Path { get; }
    /// <summary>The note's full text as last read or saved.</summary>
    public string Baseline { get; }
    /// <summary>The retained body (the text after the front matter).</summary>
    public string Body { get; }
    public DateTimeOffset Modified { get; }
    public string Id => System.IO.Path.GetFileName(File);
    /// <summary>The retained note: the baseline's front matter and the retained body.</summary>
    public string Content => new AppleNote(Path, Baseline).ReplacingBody(Body);
    public string Title => new AppleNote(Path, Baseline).Title;
}

public sealed class NoteDraftSnapshot
{
    public List<NoteDraftRecord> Records { get; } = [];
    public List<string> Warnings { get; } = [];
}

/// <summary>The outcome of looking for a draft to resume when a note opens.</summary>
public sealed record NoteDraftRecovery(string? Body, string? Issue, IReadOnlyList<NoteDraftRecord> Adopted);

/// <summary>
/// Port of <c>MacNoteRecoveryStore</c>: device-local recovery drafts, one JSON
/// file per note and window, named <c>&lt;sha256(vaultRoot + "/" + path)&gt;[-&lt;window&gt;].json</c>
/// with the keys <c>baseline</c>, <c>body</c>, <c>path</c>, <c>vaultRoot</c>
/// and <c>windowID</c>. The folder never lives inside a vault; moves refuse
/// notes that have a retained draft.
/// </summary>
public sealed class NoteDrafts(string directory)
{
    private const long MaximumSize = 32_000_000;
    private readonly object _lock = new();

    public string Directory { get; } = System.IO.Path.GetFullPath(directory);

    /// <summary>The vault folder as drafts identify it (full path, no trailing separator).</summary>
    public static string Canonical(string root)
    {
        var full = System.IO.Path.GetFullPath(root);
        var trimmed = System.IO.Path.TrimEndingDirectorySeparator(full);
        try
        {
            if (new DirectoryInfo(trimmed).ResolveLinkTarget(returnFinalTarget: true) is { } target)
            {
                return System.IO.Path.TrimEndingDirectorySeparator(target.FullName);
            }
        }
        catch (IOException)
        {
        }
        return trimmed;
    }

    /// <summary>The text after the front matter, as drafts record it.</summary>
    public static string BodyOf(string path, string content) => new AppleNote(path, content).Body;

    /// <summary><paramref name="content"/>'s front matter followed by <paramref name="body"/>.</summary>
    public static string ReplacingBody(string path, string content, string body) => new AppleNote(path, content).ReplacingBody(body);

    private static string Key(string canonical, string path) => History.HistoryText.Hash(canonical + "/" + path);

    public string Location(string root, string path, string? windowId) =>
        System.IO.Path.Combine(Directory, Key(Canonical(root), path) + (windowId is null ? string.Empty : "-" + windowId) + ".json");

    private static HashSet<string> Keys(string root, string path)
    {
        var plain = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(root));
        return new HashSet<string>(StringComparer.Ordinal) { Key(plain, path), Key(Canonical(root), path) };
    }

    private bool Present()
    {
        if (!System.IO.Directory.Exists(Directory)) return false;
        if (new DirectoryInfo(Directory).LinkTarget is not null) throw new IOException("The private drafts folder is a link.");
        return true;
    }

    /// <summary>Every draft file for the note, including unreadable ones, so
    /// moving a note fails closed.</summary>
    public IReadOnlyList<string> Locations(string root, string path)
    {
        lock (_lock)
        {
            if (!Present()) return Array.Empty<string>();
            var keys = Keys(root, path).ToList();
            return System.IO.Directory.EnumerateFiles(Directory, "*.json")
                .Where(file =>
                {
                    var name = System.IO.Path.GetFileName(file);
                    return keys.Any(key => name == key + ".json" || name.StartsWith(key + "-", StringComparison.Ordinal));
                })
                .ToList();
        }
    }

    public bool HasRetained(string root, string path) => Locations(root, path).Count > 0;

    /// <summary>The first of <paramref name="paths"/> with a retained draft.</summary>
    public string? FirstRetained(string root, IEnumerable<string> paths)
    {
        lock (_lock)
        {
            if (!Present()) return null;
            var present = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in System.IO.Directory.EnumerateFiles(Directory, "*.json"))
            {
                var stem = System.IO.Path.GetFileNameWithoutExtension(file);
                var dash = stem.IndexOf('-', StringComparison.Ordinal);
                present.Add(dash < 0 ? stem : stem[..dash]);
            }
            if (present.Count == 0) return null;
            return paths.FirstOrDefault(path => Keys(root, path).Any(present.Contains));
        }
    }

    /// <summary>Keeps the editor's text for a note (<c>writeCheckpoint</c>).</summary>
    public void Checkpoint(string root, string path, string baseline, string body, string windowId)
    {
        var canonical = Canonical(root);
        var bytes = Encode(baseline, body, path, canonical, windowId);
        lock (_lock)
        {
            System.IO.Directory.CreateDirectory(Directory);
            if (new DirectoryInfo(Directory).LinkTarget is not null) throw new IOException("The private drafts folder is a link.");
            var file = System.IO.Path.Combine(Directory, Key(canonical, path) + "-" + windowId + ".json");
            WriteVerified(file, bytes, "The recovery checkpoint could not be verified.");
        }
    }

    /// <summary>Compact JSON as <c>JSONSerialization.data(withJSONObject:)</c>
    /// writes it (slashes escaped); keys are sorted for stable bytes.</summary>
    internal static byte[] Encode(string baseline, string body, string path, string vaultRoot, string windowId) =>
        Encoding.UTF8.GetBytes(AppleJson.Write(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["baseline"] = baseline,
            ["body"] = body,
            ["path"] = path,
            ["vaultRoot"] = vaultRoot,
            ["windowID"] = windowId,
        }, pretty: false).Replace("/", "\\/", StringComparison.Ordinal)); // JSONSerialization escapes slashes

    /// <summary>Removes this window's draft for the note, and the adopted
    /// drafts of earlier sessions when they are unchanged (<c>removeDraft</c>):
    /// an adopted draft whose owner is now a live window (<paramref name="liveOwners"/>) stays.</summary>
    public void Remove(string root, string path, string windowId, IEnumerable<NoteDraftRecord>? adopted = null, ISet<string>? liveOwners = null)
    {
        lock (_lock)
        {
            try
            {
                File.Delete(System.IO.Path.Combine(Directory, Key(Canonical(root), path) + "-" + windowId + ".json"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
            foreach (var record in adopted ?? [])
            {
                if (record.WindowId is { } owner && liveOwners?.Contains(owner) == true) continue;
                Discard(record);
            }
        }
    }

    /// <summary>Sets this window's draft for the note aside under a new owner
    /// id, so it stays for review when the editor discards its text and later
    /// checkpoints cannot overwrite it.</summary>
    public void Retire(string root, string path, string windowId)
    {
        lock (_lock)
        {
            var canonical = Canonical(root);
            var file = System.IO.Path.Combine(Directory, Key(canonical, path) + "-" + windowId + ".json");
            if (!File.Exists(file)) return;
            if (AppleJson.Parse(File.ReadAllBytes(file)) is not Dictionary<string, object?> raw
                || raw.GetValueOrDefault("baseline") is not string baseline || raw.GetValueOrDefault("body") is not string body)
            {
                return;
            }
            var owner = Guid.NewGuid().ToString().ToUpperInvariant();
            WriteVerified(System.IO.Path.Combine(Directory, Key(canonical, path) + "-" + owner + ".json"), Encode(baseline, body, path, canonical, owner), "The recovery draft could not be verified.");
            File.Delete(file);
        }
    }

    /// <summary>Deletes one draft when its file still holds the reviewed bytes.</summary>
    public bool Discard(NoteDraftRecord record)
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(record.File) || !File.ReadAllBytes(record.File).AsSpan().SequenceEqual(record.Bytes)) return false;
                File.Delete(record.File);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>The readable drafts of this vault, newest first (all notes,
    /// or only <paramref name="notePath"/>). Unreadable files are reported and kept.</summary>
    public NoteDraftSnapshot Snapshot(string root, string? notePath = null)
    {
        var result = new NoteDraftSnapshot();
        lock (_lock)
        {
            if (!Present()) return result;
            var canonical = Canonical(root);
            var candidates = notePath is null ? System.IO.Directory.EnumerateFiles(Directory, "*.json").ToList() : Locations(root, notePath);
            foreach (var file in candidates)
            {
                try
                {
                    var info = new FileInfo(file);
                    if (info.LinkTarget is not null || info.Length > MaximumSize) throw new InvalidDataException("Unreadable draft");
                    var bytes = File.ReadAllBytes(file);
                    if (AppleJson.Parse(bytes) is not Dictionary<string, object?> raw || raw.Values.Any(value => value is not string)
                        || raw.GetValueOrDefault("path") is not string path || raw.GetValueOrDefault("baseline") is not string baseline
                        || raw.GetValueOrDefault("body") is not string body || !ValidPath(path))
                    {
                        throw new InvalidDataException("Unreadable draft");
                    }
                    if (notePath is not null && !string.Equals(path, notePath, StringComparison.Ordinal)) continue;
                    var owner = raw.GetValueOrDefault("vaultRoot") as string ?? canonical;
                    var window = raw.GetValueOrDefault("windowID") as string;
                    if (!string.Equals(Canonical(owner), canonical, StringComparison.OrdinalIgnoreCase)
                        || (window is not null && !Guid.TryParse(window, out _))
                        || !string.Equals(System.IO.Path.GetFileName(file), System.IO.Path.GetFileName(Location(owner, path, window)), StringComparison.Ordinal))
                    {
                        continue;
                    }
                    result.Records.Add(new NoteDraftRecord(window, file, bytes, canonical, path, baseline, body, new DateTimeOffset(info.LastWriteTimeUtc)));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
                {
                    result.Warnings.Add("A private note draft could not be read and was kept unchanged.");
                }
            }
        }
        result.Records.Sort((left, right) => right.Modified.CompareTo(left.Modified));
        var warnings = result.Warnings.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        result.Warnings.Clear();
        result.Warnings.AddRange(warnings);
        return result;
    }

    private static bool ValidPath(string path) =>
        path.Length > 0 && !path.StartsWith('/') && !path.Contains('\\', StringComparison.Ordinal)
        && !path.Split('/').Any(part => part.Length == 0 || part == "." || part == "..");

    /// <summary>
    /// The draft to resume when <paramref name="path"/> opens with
    /// <paramref name="current"/> (<c>recoverDraft</c>): drafts of other live
    /// windows are ignored; one unique body whose baseline is the current
    /// text is resumed; anything else is left for review.
    /// </summary>
    public NoteDraftRecovery Recover(string root, string path, string current, ISet<string> liveOwners)
    {
        var records = Snapshot(root, path).Records
            .Where(record => record.Path == path && (record.WindowId is null || !liveOwners.Contains(record.WindowId)))
            .ToList();
        var matching = records.Where(record => string.Equals(record.Baseline, current, StringComparison.Ordinal)).ToList();
        if (matching.Select(record => record.Body).Distinct(StringComparer.Ordinal).Count() != 1)
        {
            return new NoteDraftRecovery(null, records.Count > 0 ? "Retained drafts exist for this note. Review Note recovery drafts before choosing which text to keep." : null, Array.Empty<NoteDraftRecord>());
        }
        return new NoteDraftRecovery(matching[0].Body, null, matching);
    }

    /// <summary>Writes the retained text of <paramref name="record"/> to a
    /// file outside the vault and the drafts folder (<c>export</c>).</summary>
    public void Export(NoteDraftRecord record, string root, string destination)
    {
        lock (_lock)
        {
            if (!string.Equals(record.Vault, Canonical(root), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(System.IO.Path.GetDirectoryName(record.File), Directory, StringComparison.OrdinalIgnoreCase)
                || !File.Exists(record.File) || !File.ReadAllBytes(record.File).AsSpan().SequenceEqual(record.Bytes))
            {
                throw new IOException("This recovery draft or vault changed. Refresh before exporting; the saved draft is kept.");
            }
        }
        ExportText(root, record.Content, destination);
    }

    /// <summary>Writes <paramref name="content"/> outside the vault and the
    /// drafts folder and verifies it (Recovery text export).</summary>
    public void ExportText(string root, string content, string destination)
    {
        var target = System.IO.Path.GetFullPath(destination);
        if (Inside(target, Canonical(root)) || Inside(target, System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(root))) || Inside(target, Directory))
        {
            throw new IOException("Export outside the vault and private drafts folder so the original files stay unchanged.");
        }
        WriteVerified(target, Encoding.UTF8.GetBytes(content), "The exported text could not be verified. The private recovery draft is kept.");
    }

    private static bool Inside(string path, string folder) =>
        path.StartsWith(System.IO.Path.TrimEndingDirectorySeparator(folder) + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
        || string.Equals(path, folder, StringComparison.OrdinalIgnoreCase);

    private static void WriteVerified(string file, byte[] bytes, string failure)
    {
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, file, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
        if (!File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes)) throw new IOException(failure);
    }
}
