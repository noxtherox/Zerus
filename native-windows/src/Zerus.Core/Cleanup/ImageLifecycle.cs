using System.Globalization;
using System.Text;
using System.Text.Json;
using Zerus.Core.History;

namespace Zerus.Core.Cleanup;

/// <summary>A row of <c>.zerus/trashed-images.json</c> (<c>NativeTrashedImage</c>).</summary>
public sealed record TrashedImage(string Id, string Name, string OriginalPath, string TrashPath, string DeletedAt, string? NoteId, string? Markdown)
{
    public DateTimeOffset? Date => HistoryText.ParseDate(DeletedAt);

    /// <summary>The original vault path, percent escapes decoded.</summary>
    public string OriginalLocation => AppleText.PercentDecode(OriginalPath) ?? OriginalPath;
}

/// <summary>The validated deleted-image index (<c>NativeImageTrashIndex</c>).
/// Unknown rows and fields are kept on every rewrite.</summary>
public sealed class ImageTrashIndex
{
    public const string FilePath = ".zerus/trashed-images.json";

    public required IReadOnlyList<TrashedImage> Entries { get; init; }

    internal byte[]? Bytes { get; init; } = null!;
    internal List<Dictionary<string, object?>> Objects { get; init; } = null!;

    internal static ImageTrashIndex Parse(byte[]? bytes)
    {
        if (bytes is null)
        {
            return new ImageTrashIndex { Bytes = null, Objects = [], Entries = [] };
        }
        List<Dictionary<string, object?>>? rows;
        try
        {
            rows = AppleJson.Objects(AppleJson.Parse(bytes));
        }
        catch (JsonException)
        {
            rows = null;
        }
        if (rows is null) throw new NoteOperationException("The deleted-image index is unsupported. Its original data is preserved.");
        var entries = new List<TrashedImage>();
        var identities = new HashSet<string>(StringComparer.Ordinal);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.GetValueOrDefault("id") is not string id || id.Length == 0 || !identities.Add(id)
                || row.GetValueOrDefault("name") is not string name || row.GetValueOrDefault("originalPath") is not string original
                || row.GetValueOrDefault("trashPath") is not string path || !path.StartsWith(".trash/assets/", StringComparison.Ordinal) || !SafePath(path) || !paths.Add(path)
                || AppleText.PercentDecode(original) is not { } decoded || !SafePath(decoded) || CleanupPaths.Hidden(decoded)
                || row.GetValueOrDefault("deletedAt") is not string date || HistoryText.ParseDate(date) is null
                || (row.ContainsKey("noteId") && row["noteId"] is not string) || (row.ContainsKey("markdown") && row["markdown"] is not string))
            {
                throw new NoteOperationException("A deleted-image record has an unsafe or unsupported path or identity. The index and files are preserved.");
            }
            entries.Add(new TrashedImage(id, name, original, path, date, row.GetValueOrDefault("noteId") as string, row.GetValueOrDefault("markdown") as string));
        }
        return new ImageTrashIndex { Bytes = bytes, Objects = rows, Entries = entries };
    }

    /// <summary><c>NativeImageTrashIndex.safePath</c>.</summary>
    internal static bool SafePath(string path) =>
        CleanupPaths.Valid(path) && !path.Contains('\\', StringComparison.Ordinal) && !path.Contains(':', StringComparison.Ordinal)
        && !path.Contains('?', StringComparison.Ordinal) && !path.Contains('#', StringComparison.Ordinal)
        && !path.Any(char.IsControl) && !CleanupPaths.Markdown(path);

    /// <summary><c>JSONSerialization</c> with <c>.prettyPrinted</c>,
    /// <c>.sortedKeys</c> and <c>.withoutEscapingSlashes</c>.</summary>
    internal static byte[] Encode(List<Dictionary<string, object?>> rows) =>
        Encoding.UTF8.GetBytes(AppleJson.Write(rows.Cast<object?>().ToList(), pretty: true, emptyContainers: true, fractions: false));
}

/// <summary>Everything an image change depends on (<c>NativeImageSnapshot</c>):
/// every Markdown file (hidden saved Markdown included), every history
/// record and metadata file, and the deleted-image index.</summary>
public sealed class ImageSnapshot
{
    public required string Root { get; init; }
    public required ImageTrashIndex Index { get; init; }

    /// <summary>The saved text of a note, for locating occurrences to remove.</summary>
    public string? NoteBody(string notePath) =>
        Markdown.TryGetValue(notePath, out var bytes) && HistoryFiles.Decode(bytes) is { } text ? new AppleNote(notePath, text).Body : null;

    internal CleanupHistory History { get; init; } = null!;
    internal CleanupNotes Notes { get; init; } = null!;
    internal Dictionary<string, byte[]> Markdown { get; init; } = null!;
    internal HashSet<string> Linked { get; init; } = null!;
}

public enum ImageChangeKind
{
    Remove,
    Restore,
    Purge,
    Undo,
}

/// <summary>A reviewed image change (<c>NativeImagePlan</c>).</summary>
public sealed class ImagePlan
{
    public required ImageChangeKind Kind { get; init; }
    public required string Title { get; init; }
    public required string Explanation { get; init; }

    /// <summary>Vault files moved, restored or deleted.</summary>
    public required IReadOnlyList<string> Files { get; init; }

    /// <summary>Notes the change edits.</summary>
    public IReadOnlyList<string> NotesChanged => Changes.Select(change => change.Path).Where(CleanupPaths.Markdown).ToList();

    public bool Permanent => Kind == ImageChangeKind.Purge;

    internal ImageSnapshot Snapshot { get; init; } = null!;
    internal List<FileChange> Changes { get; init; } = null!;
}

/// <summary>
/// Port of native-ios/Sources/NativeImageLifecycle.swift (the Images
/// manager of native-macos MacImagesView.swift): remove one image occurrence
/// from a note, moving its file to <c>.trash/assets/</c> when nothing else
/// uses it and recording it in <c>.zerus/trashed-images.json</c>; restore
/// (optionally reattaching it to its note); undo the last removal; and
/// delete permanently. Every prepare call only reads; <see cref="Apply"/>
/// re-checks every file the review read.
/// <para>
/// Windows differences: the note's automatic history is recorded just before
/// the journaled change (the Apple apps record it inside the same
/// transaction), so the history images keep the removed picture; and
/// occurrences whose Apple parse is
/// uncertain (<see cref="InlineImage.Exact"/>) are refused.
/// </para>
/// </summary>
public static partial class ImageLifecycle
{
    private const long FileLimit = 50L * 1024 * 1024;
    private const long MarkdownLimit = 10L * 1024 * 1024;
    private const long TotalLimit = 128L * 1024 * 1024;

    /// <summary>The deleted-image list alone, for display.</summary>
    public static ImageTrashIndex TrashIndex(string root) => CleanupErrors.Run(() => ImageTrashIndex.Parse(CleanupPaths.Read(root, ImageTrashIndex.FilePath)));

    /// <summary><c>imageSnapshot()</c>: the vault-wide state a change is reviewed against.</summary>
    public static ImageSnapshot Snapshot(string root) => CleanupErrors.Run(() =>
    {
        var notes = CleanupNotes.Scan(root);
        var history = CleanupHistory.Take(root, notes, includeVersions: true);
        var (paths, linked) = MarkdownInventory(root);
        var markdown = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long total = 0;
        foreach (var path in paths)
        {
            var full = VaultTransaction.Full(root, path);
            var size = new FileInfo(full).Length;
            if (size > MarkdownLimit || total + size > TotalLimit)
            {
                throw new NoteOperationException("This vault has large saved Markdown files. Image file changes are unavailable until those files can be checked safely.");
            }
            var bytes = notes.Bytes.TryGetValue(path, out var scanned) ? scanned : File.ReadAllBytes(full);
            total += bytes.Length;
            if (bytes.Length > MarkdownLimit || total > TotalLimit) throw new NoteOperationException("Saved Markdown changed size. Reload Images.");
            markdown[path] = bytes;
        }
        var index = ImageTrashIndex.Parse(history.Metadata.GetValueOrDefault(ImageTrashIndex.FilePath));
        return new ImageSnapshot { Root = root, History = history, Notes = notes, Index = index, Markdown = markdown, Linked = linked };
    });

    public static ImagePlan PrepareRemove(string root, ImageSnapshot snapshot, string notePath, InlineImage occurrence) =>
        PrepareRemove(root, snapshot, notePath, occurrence, () => Guid.NewGuid().ToString("D"), DateTimeOffset.UtcNow);

    internal static ImagePlan PrepareRemove(string root, ImageSnapshot snapshot, string notePath, InlineImage occurrence, Func<string> newId, DateTimeOffset now) => CleanupErrors.Run(() =>
    {
        Same(root, snapshot);
        var rows = snapshot.Index.Objects.Select(row => (Dictionary<string, object?>)AppleJson.Clone(row)!).ToList();
        var changes = new List<FileChange>();
        var files = new List<string>();
        if (!snapshot.Markdown.TryGetValue(notePath, out var bytes) || HistoryFiles.Decode(bytes) is not { } text)
        {
            throw new NoteOperationException("The note is unavailable. Reopen it before removing an image.");
        }
        var note = new AppleNote(notePath, text);
        var actual = InlineImages.Occurrences(note.Body).FirstOrDefault(image => image.Id == occurrence.Id);
        if (actual is null || actual.Markdown != occurrence.Markdown || actual.Reference != occurrence.Reference)
        {
            throw new NoteOperationException("The image or note changed. Choose the image again.");
        }
        if (!actual.Exact)
        {
            throw new NoteOperationException($"This image’s Markdown may be read differently by Zerus on Mac and iPhone. {FolderOperations.Elsewhere}");
        }
        var content = note.ReplacingBody(note.Body.Remove(actual.Start, actual.Length));
        var explanation = "Only this image occurrence will be removed from the note. Its surrounding Markdown stays intact.";
        if (CleanupPaths.Resolve(root, actual.Reference, notePath) is { } path)
        {
            var updated = Encoding.UTF8.GetBytes(content);
            byte[]? asset = null;
            if (ImageTrashIndex.SafePath(path) && !CleanupPaths.Hidden(path)
                && !Referenced(root, path, snapshot, new() { [notePath] = updated }, [])
                && TryImageBytes(root, path) is { } found)
            {
                asset = found;
            }
            if (asset is not null)
            {
                var stable = note.StableId;
                var id = stable ?? newId().ToLowerInvariant();
                if (!HistoryText.Identity(id) || snapshot.Notes.Notes.Count(other => other.StableId == id) > 1)
                {
                    throw new NoteOperationException("The note has an invalid or duplicate identity. Resolve it before moving its image.");
                }
                if (stable is null) content = new AppleFrontmatter(content).Setting("zerus-id", AppleValue.FromText(id));
                var filename = path[(path.LastIndexOf('/') + 1)..];
                var stem = AppleText.DeletingPathExtension(filename);
                var extension = AppleText.PathExtension(filename);
                var destination = ".trash/assets/" + filename;
                for (var suffix = 2; VaultTransaction.Exists(VaultTransaction.Full(root, destination)) || snapshot.Index.Entries.Any(entry => entry.TrashPath == destination); suffix++)
                {
                    destination = ".trash/assets/" + stem + "-" + suffix.ToString(CultureInfo.InvariantCulture) + (extension.Length == 0 ? string.Empty : "." + extension);
                }
                var row = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = newId().ToLowerInvariant(),
                    ["name"] = filename,
                    ["originalPath"] = CleanupPaths.EncodeUri(path),
                    ["trashPath"] = destination,
                    ["deletedAt"] = now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                    ["noteId"] = id,
                    ["markdown"] = actual.Markdown,
                    ["nativeCaption"] = actual.Caption,
                };
                if (actual.Title is { } title) row["nativeTitle"] = title;
                rows.Add(row);
                changes.Add(new FileChange(path, asset, null));
                changes.Add(new FileChange(destination, null, asset));
                files.AddRange([path, destination]);
                explanation += " The unused local file will move to Recently Deleted, where it can be restored.";
            }
            else
            {
                explanation += " The file is shared, managed, linked, or unavailable and will stay in its current location.";
            }
        }
        else
        {
            explanation += " The remote or missing image file will stay unchanged.";
        }
        changes.Add(new FileChange(notePath, bytes, Encoding.UTF8.GetBytes(content)));
        return Finish(snapshot, ImageChangeKind.Remove, changes, rows, "Remove image?", explanation, files);
    });

    public static ImagePlan PrepareRestore(string root, ImageSnapshot snapshot, string id, bool reattach) => CleanupErrors.Run(() =>
    {
        Same(root, snapshot);
        var rows = snapshot.Index.Objects.Select(row => (Dictionary<string, object?>)AppleJson.Clone(row)!).ToList();
        var changes = new List<FileChange>();
        var entry = snapshot.Index.Entries.FirstOrDefault(entry => entry.Id == id);
        if (entry is null || AppleText.PercentDecode(entry.OriginalPath) is not { } target) throw new NoteOperationException("This deleted image changed. Reload Recently Deleted.");
        if (VaultTransaction.Exists(VaultTransaction.Full(root, target))) throw new NoteOperationException($"A file already exists at {target}. Rename or move it before restoring this image.");
        WithoutAliases(root, target);
        var bytes = ImageBytes(root, entry.TrashPath);
        changes.Add(new FileChange(target, null, bytes));
        if (!Referenced(root, entry.TrashPath, snapshot, [], [id])) changes.Add(new FileChange(entry.TrashPath, bytes, null));
        var explanation = $"Restore {entry.Name} to {target}.";
        if (reattach && entry.NoteId is { } noteId)
        {
            var matches = snapshot.Notes.Notes.Where(note => note.StableId == noteId).ToList();
            if (matches.Count > 1) throw new NoteOperationException("Multiple notes share this identity. Restore the file without reattaching, or resolve the note identity first.");
            if (matches.FirstOrDefault() is { } note)
            {
                var wanted = VaultTransaction.Full(root, target);
                var attached = InlineImages.Occurrences(note.Body).Any(image =>
                    VaultFiles.ResourceCandidates(image.Reference, note.Path, root).Any(candidate => string.Equals(candidate, wanted, StringComparison.OrdinalIgnoreCase)));
                if (!attached)
                {
                    var uri = CleanupPaths.EncodeUri(Relative(target, note.Path));
                    var row = rows.FirstOrDefault(row => row.GetValueOrDefault("id") as string == id) ?? [];
                    var caption = (row.GetValueOrDefault("nativeCaption") as string ?? entry.Name).Replace("\\", "\\\\", StringComparison.Ordinal).Replace("[", "\\[", StringComparison.Ordinal).Replace("]", "\\]", StringComparison.Ordinal);
                    var original = entry.Markdown ?? string.Empty;
                    var parsed = InlineImages.Occurrences(original);
                    var savedTitle = row.GetValueOrDefault("nativeTitle") is string title ? " \"" + title.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"" : string.Empty;
                    var markdown = "![" + caption + "](<" + uri + ">" + savedTitle + ")";
                    if (parsed.Count == 1)
                    {
                        // Rebase the original spelling when it is inline;
                        // reference-style images become self-contained.
                        var image = parsed[0];
                        var links = MoveMarkdown.Links(original).Where(link => link.Start >= image.ImageStart && link.Start + link.Length <= image.ImageStart + image.ImageLength).ToList();
                        if (!image.Exact || links.Any(link => link.Uncertain))
                        {
                            throw new NoteOperationException("The image’s original Markdown may be read differently by Zerus on Mac and iPhone. Restore it without reattaching, or restore it there.");
                        }
                        if (links.Count > 0) markdown = MoveMarkdown.Replacing(original, links.Select(link => (link, uri)));
                    }
                    var body = note.Body;
                    var separator = SwiftSuffix(body, "\n\n") ? string.Empty : SwiftSuffix(body, "\n") ? "\n" : "\n\n";
                    var before = snapshot.Notes.Bytes[note.Path];
                    changes.Add(new FileChange(note.Path, before, Encoding.UTF8.GetBytes(note.ReplacingBody(body + separator + markdown + "\n"))));
                    explanation += $" Reattach it to {note.Title}.";
                }
            }
            else
            {
                explanation += " The original note is unavailable; only the file will be restored.";
            }
        }
        rows.RemoveAll(row => row.GetValueOrDefault("id") as string == id);
        return Finish(snapshot, ImageChangeKind.Restore, changes, rows, "Restore image?", explanation, [target]);
    });

    public static ImagePlan PreparePurge(string root, ImageSnapshot snapshot, IReadOnlyCollection<string> ids) => CleanupErrors.Run(() =>
    {
        Same(root, snapshot);
        var selected = ids.ToHashSet(StringComparer.Ordinal);
        var entries = snapshot.Index.Entries.Where(entry => selected.Contains(entry.Id)).ToList();
        if (selected.Count == 0 || entries.Count != selected.Count) throw new NoteOperationException("The deleted images changed. Reload the review.");
        var changes = new List<FileChange>();
        var files = new List<string>();
        foreach (var entry in entries)
        {
            if (Referenced(root, entry.TrashPath, snapshot, [], selected))
            {
                throw new NoteOperationException($"{entry.Name} is still referenced by saved data or recovery metadata. Its file and deleted-image record are preserved.");
            }
            if (VaultTransaction.Exists(VaultTransaction.Full(root, entry.TrashPath)))
            {
                changes.Add(new FileChange(entry.TrashPath, ImageBytes(root, entry.TrashPath), null));
                files.Add(entry.TrashPath);
            }
        }
        var rows = snapshot.Index.Objects.Where(row => !(row.GetValueOrDefault("id") is string id && selected.Contains(id))).Select(row => (Dictionary<string, object?>)AppleJson.Clone(row)!).ToList();
        return Finish(snapshot, ImageChangeKind.Purge, changes, rows, "Delete images permanently?",
            $"Permanently delete {entries.Count} image file(s) from Recently Deleted. This cannot be undone. Notes and saved history remain unchanged.", files);
    });

    /// <summary><c>prepareImageUndo</c>: reverses a removal or restore when
    /// every file it wrote is still exactly as it left it.</summary>
    public static ImagePlan PrepareUndo(string root, ImagePlan original) => CleanupErrors.Run(() =>
    {
        if (!CleanupPaths.SameRoot(original.Snapshot.Root, root) || original.Permanent || original.Kind == ImageChangeKind.Undo)
        {
            throw new NoteOperationException("This image change cannot be undone here.");
        }
        var snapshot = Snapshot(root);
        foreach (var change in original.Changes)
        {
            if (!VaultTransaction.Same(CleanupPaths.Read(root, change.Path), change.After))
            {
                throw new NoteOperationException("The note or image changed after removal. Restore the image through Recently Deleted instead.");
            }
        }
        // A new reference to the Trash copy must survive Undo too.
        foreach (var change in original.Changes.Where(change => change.Before is null && change.After is not null && change.Path.StartsWith(".trash/assets/", StringComparison.Ordinal)))
        {
            var ids = snapshot.Index.Entries.Where(entry => entry.TrashPath == change.Path).Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
            if (Referenced(root, change.Path, snapshot, [], ids))
            {
                throw new NoteOperationException("Another saved item now uses the deleted copy. Restore it through Recently Deleted instead.");
            }
        }
        return new ImagePlan
        {
            Snapshot = snapshot, Kind = ImageChangeKind.Undo, Title = "Undo image removal", Explanation = "Restore the previous note and image bytes.",
            Files = original.Files, Changes = original.Changes.Select(change => new FileChange(change.Path, change.After, change.Before)).ToList(),
        };
    });

    /// <summary><c>applyImageChange</c>: every Markdown file, history record
    /// and metadata file of the review is a read dependency.</summary>
    public static void Apply(string root, ImagePlan plan) => CleanupErrors.Run(() =>
    {
        var snapshot = plan.Snapshot;
        if (!CleanupPaths.SameRoot(snapshot.Root, root)) throw new NoteOperationException("The vault changed. Reopen the image review.");
        var modified = plan.Changes.Select(change => change.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var dependencies = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
        foreach (var (path, bytes) in snapshot.Markdown.Concat(snapshot.History.Records).Concat(snapshot.History.Metadata))
        {
            dependencies.TryAdd(path, bytes);
        }
        dependencies[ImageTrashIndex.FilePath] = snapshot.Index.Bytes;
        void Inventories()
        {
            var (paths, linked) = MarkdownInventory(root);
            if (!paths.SetEquals(snapshot.Markdown.Keys) || !linked.SetEquals(snapshot.Linked))
            {
                throw new NoteOperationException("Saved Markdown or linked files changed. Reopen the image review.");
            }
            if (!FolderOperations.NotePaths(root).SetEquals(snapshot.Notes.Bytes.Keys))
            {
                throw new NoteOperationException("Notes were added, moved or removed. Reload the history review before continuing.");
            }
        }
        snapshot.History.Validate();
        Inventories();
        foreach (var (path, bytes) in dependencies)
        {
            if (!VaultTransaction.Same(CleanupPaths.Read(root, path), bytes)) throw new NoteOperationException($"{path} changed outside Zerus. No files were changed; reload and try again.");
        }
        foreach (var change in plan.Changes)
        {
            if (!VaultTransaction.Same(CleanupPaths.Read(root, change.Path), change.Before)) throw new NoteOperationException($"{change.Path} changed outside Zerus. No files were changed; reload and try again.");
        }
        // Automatic history first (as the Apple transaction does), while the
        // image is still where the earlier text points.
        foreach (var change in plan.Changes)
        {
            if (change.Before is { } before && change.After is { } after && change.Writes && AppleText.PathExtension(change.Path).Equals("md", StringComparison.OrdinalIgnoreCase)
                && HistoryFiles.Decode(before) is { } beforeText && HistoryFiles.Decode(after) is { } afterText)
            {
                NoteHistory.RecordSave(root, change.Path, beforeText, afterText);
            }
        }
        var changes = dependencies.Where(pair => !modified.Contains(pair.Key) && !pair.Key.StartsWith(".zerus/history/", StringComparison.Ordinal))
            .Select(pair => new FileChange(pair.Key, pair.Value, pair.Value)).ToList();
        changes.AddRange(plan.Changes);
        VaultTransaction.Apply(root, changes, Inventories);
    });

    // ---- Helpers ----

    private static void Same(string root, ImageSnapshot snapshot)
    {
        if (!CleanupPaths.SameRoot(snapshot.Root, root)) throw new NoteOperationException("The vault changed. Reopen Images.");
    }

    private static ImagePlan Finish(ImageSnapshot snapshot, ImageChangeKind kind, List<FileChange> changes, List<Dictionary<string, object?>> rows, string title, string explanation, List<string> files)
    {
        var same = rows.Count == snapshot.Index.Objects.Count && rows.Zip(snapshot.Index.Objects).All(pair => AppleJson.Same(pair.First, pair.Second));
        if (!same) changes.Add(new FileChange(ImageTrashIndex.FilePath, snapshot.Index.Bytes, ImageTrashIndex.Encode(rows)));
        if (changes.Sum(change => (long)(change.Before?.Length ?? 0) + (change.After?.Length ?? 0)) > TotalLimit)
        {
            throw new NoteOperationException("This image change is too large to save safely at once. Review fewer images.");
        }
        return new ImagePlan { Snapshot = snapshot, Kind = kind, Changes = changes, Title = title, Explanation = explanation, Files = files };
    }

    /// <summary><c>imageMarkdownInventory</c>: every <c>.md</c>/<c>.markdown</c>
    /// file (hidden ones included, except <c>.git</c>, the journal and history
    /// blobs) and every linked child, which is never traversed.</summary>
    private static (HashSet<string> Paths, HashSet<string> Linked) MarkdownInventory(string root)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var linked = new HashSet<string>(StringComparer.Ordinal);
        var directories = new Stack<string>([string.Empty]);
        var fullRoot = Path.GetFullPath(root);
        while (directories.TryPop(out var directory))
        {
            var folder = directory.Length == 0 ? fullRoot : VaultTransaction.Full(root, directory);
            foreach (var child in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                var path = directory.Length == 0 ? child.Name : directory + "/" + child.Name;
                if (child.LinkTarget is not null)
                {
                    linked.Add(path);
                    continue;
                }
                if (child is DirectoryInfo)
                {
                    if (path is ".git" or VaultTransaction.JournalFolder or ".zerus/history/blobs") continue;
                    directories.Push(path);
                }
                else if (Vault.RustExtension(child.Name) is { } extension && extension.ToLowerInvariant() is "md" or "markdown")
                {
                    paths.Add(path);
                }
            }
        }
        return (paths, linked);
    }

    private static void WithoutAliases(string root, string path)
    {
        if (!ImageTrashIndex.SafePath(path)) throw new NoteOperationException("This file path cannot be changed safely.");
        if (CleanupPaths.Aliased(root, path)) throw new NoteOperationException("Linked image files are preserved. Reconnect the original file before changing it.");
    }

    private static byte[] ImageBytes(string root, string path)
    {
        WithoutAliases(root, path);
        var file = new FileInfo(VaultTransaction.Full(root, path));
        if (!file.Exists || file.Length > FileLimit) throw new NoteOperationException("This image is unavailable or exceeds the 50 MB file limit. The original is preserved.");
        var bytes = File.ReadAllBytes(file.FullName);
        if (bytes.Length > FileLimit) throw new NoteOperationException("The image grew while reading. Reopen its review.");
        return bytes;
    }

    private static byte[]? TryImageBytes(string root, string path)
    {
        try
        {
            return ImageBytes(root, path);
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary><c>imageRelative</c>: <paramref name="target"/> relative to
    /// the note's logical folder, always starting with <c>./</c> or <c>../</c>.</summary>
    internal static string Relative(string target, string notePath)
    {
        var logical = notePath.StartsWith(".trash/", StringComparison.Ordinal) ? notePath[7..] : notePath;
        var folder = logical.Split('/', StringSplitOptions.RemoveEmptyEntries)[..^1];
        var parts = target.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var shared = 0;
        while (shared < Math.Min(folder.Length, parts.Length) && folder[shared] == parts[shared]) shared++;
        var relative = string.Join('/', Enumerable.Repeat("..", folder.Length - shared).Concat(parts[shared..]));
        return relative.StartsWith("../", StringComparison.Ordinal) ? relative : "./" + relative;
    }

    /// <summary>Swift <c>String.hasSuffix</c>, which compares characters:
    /// <c>"\r\n"</c> is one character, so it does not end with <c>"\n"</c>.</summary>
    internal static bool SwiftSuffix(string text, string suffix) =>
        text.EndsWith(suffix, StringComparison.Ordinal) && !(text.Length > suffix.Length && text[^(suffix.Length + 1)] == '\r' && suffix[0] == '\n');

    /// <summary><c>imageReferenced</c>: whether any note link, front matter,
    /// metadata file, history record field (other than image provenance),
    /// or deleted-image row still refers to <paramref name="path"/>.</summary>
    private static bool Referenced(string root, string path, ImageSnapshot snapshot, Dictionary<string, byte[]> replacing, HashSet<string> excludingEntries)
    {
        if (snapshot.Linked.Count > 0 || snapshot.History.Problems.Count > 0) return true;
        var wanted = VaultTransaction.Full(root, path);
        var filename = path[(path.LastIndexOf('/') + 1)..];
        var markdown = new Dictionary<string, byte[]>(snapshot.Markdown, StringComparer.Ordinal);
        foreach (var (key, value) in replacing) markdown[key] = value;
        foreach (var (notePath, bytes) in markdown)
        {
            if (HistoryFiles.Decode(bytes) is not { } text) return true;
            var note = new AppleNote(notePath, text);
            foreach (var link in MoveMarkdown.Links(note.Body))
            {
                if (link.Kind == MoveLinkKind.Wiki) continue;
                var location = VaultFiles.ResourceCandidates(link.Value, notePath, root).FirstOrDefault(candidate => File.Exists(candidate) || Directory.Exists(candidate));
                if (location is not null && string.Equals(location, wanted, StringComparison.OrdinalIgnoreCase)) return true;
            }
            if (Retention.Strings(note.Header).Any(value => value.Contains(path, StringComparison.Ordinal) || AppleText.PercentDecode(value)?.Contains(filename, StringComparison.Ordinal) == true)) return true;
        }
        var values = new List<string>();
        foreach (var (metadataPath, bytes) in snapshot.History.Metadata)
        {
            if (metadataPath == ImageTrashIndex.FilePath) continue;
            if (Retention.Json(bytes) is not { } strings) return true;
            values.AddRange(strings);
        }
        foreach (var bytes in snapshot.History.Records.Values)
        {
            // Image provenance in history is not a reference: the bytes live in
            // immutable blobs. Every other field stays a conservative reference.
            if (HistoryFiles.ParseObject(bytes) is not { } value || HistoryText.Integer(value.GetValueOrDefault("schema")) != 1) return true;
            if (AppleJson.Objects(value.GetValueOrDefault("images")) is not { } images) return true;
            foreach (var image in images)
            {
                var copy = new Dictionary<string, object?>(image, StringComparer.Ordinal);
                foreach (var key in new[] { "path", "hash", "extension" }) copy.Remove(key);
                values.AddRange(Retention.Strings(copy));
            }
            foreach (var key in new[] { "schema", "id", "noteId", "timestamp", "source", "originId", "parentId", "depth", "kind", "baseHash", "resultHash", "images", "kept", "label", "content", "delta" }) value.Remove(key);
            values.AddRange(Retention.Strings(value));
        }
        foreach (var bytes in snapshot.History.LocalDrafts.Values)
        {
            if (Retention.Json(bytes) is not { } strings) return true;
            values.AddRange(strings);
        }
        foreach (var row in snapshot.Index.Objects)
        {
            var copy = new Dictionary<string, object?>(row, StringComparer.Ordinal);
            var excluded = copy.GetValueOrDefault("id") is string id && excludingEntries.Contains(id);
            foreach (var key in new[] { "id", "name", "originalPath", "deletedAt", "noteId", "markdown", "nativeCaption", "nativeTitle" }) copy.Remove(key);
            if (excluded) copy.Remove("trashPath");
            values.AddRange(Retention.Strings(copy));
        }
        var encoded = CleanupPaths.EncodePath(path);
        // Basename matching covers relative references in unrecognized saved
        // metadata, where no originating note folder is known.
        return values.Any(value => value.Contains(path, StringComparison.Ordinal) || value.Contains(encoded, StringComparison.Ordinal)
            || AppleText.PercentDecode(value)?.Contains(filename, StringComparison.Ordinal) == true);
    }
}
