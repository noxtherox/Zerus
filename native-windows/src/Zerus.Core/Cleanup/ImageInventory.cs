using System.Globalization;
using Zerus.Core.History;

namespace Zerus.Core.Cleanup;

/// <summary>One image file in the vault and the notes whose links resolve to it.</summary>
public sealed record VaultImage(string Path, long Size, DateTimeOffset Modified, IReadOnlyList<string> Notes, bool Used)
{
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];

    /// <summary>Kept by history, front matter, metadata or recovery data rather than a note link.</summary>
    public bool KeptByOtherData => Used && Notes.Count == 0;
}

/// <summary>
/// The vault image files list in the Images manager: every visible image file
/// (hidden folders such as <c>.zerus</c> and <c>.trash</c> excluded, links
/// never followed), the notes that show it, and whether anything still
/// refers to it. Unused files can move to Recently Deleted through the same
/// reviewed, journaled change and <c>.zerus/trashed-images.json</c> rows the
/// Apple apps write for a removed image (no <c>noteId</c>, so a restore puts
/// back only the file). The Apple apps list only the images of one note.
/// </summary>
public static partial class ImageLifecycle
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "png", "jpg", "jpeg", "gif", "webp", "bmp", "tif", "tiff", "heic", "heif", "avif", "svg", "ico",
    };

    public static bool ImageFile(string path) => ImageExtensions.Contains(AppleText.PathExtension(path));

    /// <summary>Every visible image file of the vault, sorted by path.</summary>
    public static IReadOnlyList<VaultImage> VaultImages(string root, ImageSnapshot snapshot) => CleanupErrors.Run(() =>
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Same(root, snapshot);
        var users = new Dictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (notePath, bytes) in snapshot.Markdown)
        {
            if (CleanupPaths.Hidden(notePath) || HistoryFiles.Decode(bytes) is not { } text) continue;
            foreach (var link in MoveMarkdown.Links(new AppleNote(notePath, text).Body))
            {
                if (link.Kind == MoveLinkKind.Wiki) continue;
                if (CleanupPaths.Resolve(root, link.Value, notePath) is not { } target || !ImageFile(target)) continue;
                if (!users.TryGetValue(target, out var notes)) users[target] = notes = new SortedSet<string>(StringComparer.Ordinal);
                notes.Add(notePath);
            }
        }
        var result = new List<VaultImage>();
        foreach (var path in VisibleFiles(root).Where(ImageFile))
        {
            var info = new FileInfo(VaultTransaction.Full(root, path));
            var notes = users.TryGetValue(path, out var found) ? found.ToList() : [];
            var used = notes.Count > 0 || Referenced(root, path, snapshot, [], []);
            result.Add(new VaultImage(path, info.Length, new DateTimeOffset(info.LastWriteTimeUtc), notes, used));
        }
        result.Sort((left, right) => string.CompareOrdinal(left.Path, right.Path));
        return result;
    });

    /// <summary>Files outside hidden folders, never through links.</summary>
    private static List<string> VisibleFiles(string root)
    {
        var files = new List<string>();
        var directories = new Stack<string>([string.Empty]);
        var fullRoot = Path.GetFullPath(root);
        while (directories.TryPop(out var directory))
        {
            var folder = directory.Length == 0 ? fullRoot : VaultTransaction.Full(root, directory);
            foreach (var child in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                if (child.Name.StartsWith('.') || child.LinkTarget is not null) continue;
                var path = directory.Length == 0 ? child.Name : directory + "/" + child.Name;
                if (child is DirectoryInfo) directories.Push(path);
                else files.Add(path);
            }
        }
        return files;
    }

    public static ImagePlan PrepareTrashUnused(string root, ImageSnapshot snapshot, IReadOnlyCollection<string> paths) =>
        PrepareTrashUnused(root, snapshot, paths, () => Guid.NewGuid().ToString("D"), DateTimeOffset.UtcNow);

    /// <summary>Moves unused image files to <c>.trash/assets/</c> with a
    /// Recently Deleted row each; refuses any file something still refers to.</summary>
    internal static ImagePlan PrepareTrashUnused(string root, ImageSnapshot snapshot, IReadOnlyCollection<string> paths, Func<string> newId, DateTimeOffset now) => CleanupErrors.Run(() =>
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(paths);
        Same(root, snapshot);
        if (paths.Count == 0) throw new NoteOperationException("Choose unused images first.");
        var rows = snapshot.Index.Objects.Select(row => (Dictionary<string, object?>)AppleJson.Clone(row)!).ToList();
        var changes = new List<FileChange>();
        var files = new List<string>();
        var taken = new HashSet<string>(snapshot.Index.Entries.Select(entry => entry.TrashPath), StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (!ImageTrashIndex.SafePath(path) || CleanupPaths.Hidden(path) || !ImageFile(path))
            {
                throw new NoteOperationException($"{path} is not a vault image file that can move to Recently Deleted.");
            }
            WithoutAliases(root, path);
            if (Referenced(root, path, snapshot, [], []))
            {
                throw new NoteOperationException($"{path} is used by a note, history or recovery data. It stays in place.");
            }
            var bytes = ImageBytes(root, path);
            var filename = path[(path.LastIndexOf('/') + 1)..];
            var stem = AppleText.DeletingPathExtension(filename);
            var extension = AppleText.PathExtension(filename);
            var destination = ".trash/assets/" + filename;
            for (var suffix = 2; VaultTransaction.Exists(VaultTransaction.Full(root, destination)) || taken.Contains(destination); suffix++)
            {
                destination = ".trash/assets/" + stem + "-" + suffix.ToString(CultureInfo.InvariantCulture) + (extension.Length == 0 ? string.Empty : "." + extension);
            }
            taken.Add(destination);
            rows.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = newId().ToLowerInvariant(),
                ["name"] = filename,
                ["originalPath"] = CleanupPaths.EncodeUri(path),
                ["trashPath"] = destination,
                ["deletedAt"] = now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            });
            changes.Add(new FileChange(path, bytes, null));
            changes.Add(new FileChange(destination, null, bytes));
            files.AddRange([path, destination]);
        }
        var count = paths.Distinct(StringComparer.Ordinal).Count();
        return Finish(snapshot, ImageChangeKind.Remove, changes, rows, count == 1 ? "Move unused image to Recently Deleted?" : "Move unused images to Recently Deleted?",
            $"{(count == 1 ? "This image file is" : $"These {count} image files are")} not used by any note, history or recovery data. {(count == 1 ? "It moves" : "They move")} to Recently Deleted, where {(count == 1 ? "it" : "they")} can be restored. Notes stay unchanged.", files);
    });
}
