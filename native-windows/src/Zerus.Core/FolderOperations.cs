using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Zerus.Core;

/// <summary>A folder's opaque contents: the SHA-256 of every file (relative
/// path → lowercase hex) and every directory, including the folder itself
/// as "" (<c>NativeFolderTree</c>). Directories are in Swift string order.</summary>
public sealed record FolderTree(IReadOnlyDictionary<string, string> Files, IReadOnlyList<string> Directories)
{
    public bool Same(FolderTree other) =>
        Files.Count == other.Files.Count
        && Files.All(pair => other.Files.TryGetValue(pair.Key, out var hash) && hash == pair.Value)
        && Directories.SequenceEqual(other.Directories, StringComparer.Ordinal);
}

/// <summary>What <see cref="FolderOperations.Recover"/> finished.</summary>
public sealed record FolderRecovery(int Transactions, IReadOnlyList<(string Source, string Destination)> Renames, int TrashOperations)
{
    public bool IsEmpty => Transactions == 0 && Renames.Count == 0 && TrashOperations == 0;
}

/// <summary>
/// Folder operations with the Apple apps' results (native-ios/Sources
/// <c>NativeFolders.swift</c>, <c>NativeFolderRename.swift</c>,
/// <c>NativeFolderTrash.swift</c>, using the macOS metadata editor
/// <c>MacFolderMetadata</c>): create, rename/move with link and settings
/// maintenance, folder Trash (restore, purge), and recovery of any of these
/// (or an Apple app's) after an interruption. Recovery records are the
/// Apple formats, so either platform finishes what the other started.
/// </summary>
public static partial class FolderOperations
{
    public const string RenameReceipts = ".zerus/native-folder-renames";
    public const string TrashArchives = ".zerus/native-folder-trash";
    public const string TrashPending = ".zerus/native-folder-trash-pending";
    internal const string Elsewhere = "Use Zerus on Mac or iPhone for this change for now.";

    // ---- Paths (NativeFolderPath) ----

    /// <summary><c>NativeFolderPath.clean</c>: up to eight ordinary folder
    /// names separated by <c>/</c>; no hidden folders, <c>assets</c>, empty
    /// names, colons, backslashes or control characters.</summary>
    public static string Clean(string input)
    {
        var path = AppleText.TrimWhitespaceAndNewlines(input);
        var parts = path.Split('/');
        if (path.Length == 0 || parts.Length > 8 || path == "assets" || path.StartsWith("assets/", StringComparison.Ordinal)
            || !parts.All(part => part.Length > 0 && !part.StartsWith('.') && NoteEdit.Utf8.GetByteCount(part) <= 240 && !part.Any(c => c is ':' or '\\' or < ' ')))
        {
            throw new NoteOperationException("Use up to eight ordinary folder names separated by /. Hidden folders, assets, empty names, colons and control characters are unavailable.");
        }
        return path;
    }

    /// <summary><see cref="Clean"/> plus the names Windows cannot store
    /// (<c>&lt;&gt;"|?*</c>, a trailing dot or space, device names), which
    /// the Apple apps allow but no Windows folder can have.</summary>
    public static string CleanForWindows(string input)
    {
        var path = Clean(input);
        foreach (var part in path.Split('/'))
        {
            if (part.IndexOfAny(['<', '>', '"', '|', '?', '*']) >= 0 || part.EndsWith('.') || part.EndsWith(' ') || DeviceName().IsMatch(part))
            {
                throw new NoteOperationException($"Windows can’t use “{part}” as a folder name. Avoid < > \" | ? *, a trailing dot or space, and device names such as CON or NUL.");
            }
        }
        return path;
    }

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])(\..*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex DeviceName();

    /// <summary><c>NativeFolderPath.remap</c>. Swift compares the prefix by
    /// canonical equivalence; a path that matches only that way (different
    /// Unicode normalization) is refused rather than handled differently.</summary>
    public static string Remap(string path, string source, string destination)
    {
        if (path == source)
        {
            return destination;
        }
        if (path.StartsWith(source + "/", StringComparison.Ordinal))
        {
            return destination + path[source.Length..];
        }
        if (!path.All(char.IsAscii) || !source.All(char.IsAscii))
        {
            var (p, s) = (Nfc(path), Nfc(source));
            if (p == s || p.StartsWith(s + "/", StringComparison.Ordinal))
            {
                throw new NoteOperationException($"{path} names this folder with a different Unicode spelling. Rename it so both use the same characters, or " + char.ToLowerInvariant(Elsewhere[0]) + Elsewhere[1..]);
            }
        }
        return path;
    }

    private static string Nfc(string value)
    {
        try
        {
            return value.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return value;
        }
    }

    /// <summary>Foundation <c>caseInsensitiveCompare == .orderedSame</c>,
    /// erring towards "same" (a false match only refuses a change).</summary>
    internal static bool SameIgnoringCase(string left, string right) =>
        left.Equals(right, StringComparison.OrdinalIgnoreCase)
        || Fold(left) == Fold(right);

    private static string Fold(string value) =>
        Nfc(value).Normalize(NormalizationForm.FormKD).ToUpperInvariant().ToLowerInvariant().Replace("ß", "ss", StringComparison.Ordinal);

    /// <summary><c>NativeFolderPath.location</c>: the absolute folder, refusing
    /// a path through a symbolic link or junction. Cloud placeholders (reparse
    /// points without a link target) are ordinary folders.</summary>
    internal static string Location(string root, string path)
    {
        var full = VaultTransaction.Full(root, path);
        var parts = path.Split('/');
        for (var count = 1; count <= parts.Length; count++)
        {
            var ancestor = VaultTransaction.Full(root, string.Join('/', parts.Take(count)));
            if (Linked(ancestor))
            {
                throw new NoteOperationException("Linked folders must be reconnected before renaming. Their files are unchanged.");
            }
        }
        return full;
    }

    private static bool Linked(string full)
    {
        try
        {
            FileSystemInfo info = Directory.Exists(full) ? new DirectoryInfo(full) : new FileInfo(full);
            return info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info.LinkTarget is not null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>True when <paramref name="path"/> is an existing folder whose
    /// every name has exactly this spelling (the Apple folder list is case-exact).</summary>
    internal static bool ExactFolder(string root, string path)
    {
        var current = Path.GetFullPath(root);
        foreach (var part in path.Split('/'))
        {
            var match = Directory.Exists(current) ? Directory.EnumerateDirectories(current).Select(Path.GetFileName).FirstOrDefault(name => name == part) : null;
            if (match is null)
            {
                return false;
            }
            current = Path.Combine(current, match);
        }
        return true;
    }

    // ---- Tree (NativeFolderTree.inspect) ----

    /// <summary>Hashes every file below <paramref name="folder"/>, refusing
    /// linked or special files. Hidden files are included.</summary>
    public static FolderTree Inspect(string root, string folder)
    {
        var start = Location(root, folder);
        if (!Directory.Exists(start))
        {
            throw new NoteOperationException("This folder is unavailable. Reconnect it in File Explorer and reload the review.");
        }
        var pending = new Stack<string>([string.Empty]);
        var directories = new List<string>();
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        while (pending.TryPop(out var relative))
        {
            directories.Add(relative);
            var directory = relative.Length == 0 ? start : Path.Combine(start, relative.Replace('/', Path.DirectorySeparatorChar));
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
            {
                var path = relative.Length == 0 ? entry.Name : relative + "/" + entry.Name;
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.LinkTarget is not null)
                {
                    throw new NoteOperationException($"{folder}/{path} is a linked file. Resolve its location before changing this folder.");
                }
                if (entry is DirectoryInfo)
                {
                    pending.Push(path);
                }
                else if (entry.Attributes.HasFlag(FileAttributes.Device))
                {
                    throw new NoteOperationException($"{folder}/{path} is not an ordinary file. Its contents are preserved.");
                }
                else
                {
                    using var stream = new FileStream(entry.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
                    files[path] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
                }
            }
        }
        directories.Sort(RecordJson.Swift);
        return new FolderTree(files, directories);
    }

    // ---- Create (VaultFiles.createFolder) ----

    /// <summary>Creates a folder (and its missing parents). Refuses an
    /// existing file or folder, a linked ancestor, and invalid names.</summary>
    public static void Create(string root, string path)
    {
        var folder = CleanForWindows(path);
        var location = VaultTransaction.Full(root, folder);
        var parts = folder.Split('/');
        for (var depth = 1; depth <= parts.Length; depth++)
        {
            if (Linked(VaultTransaction.Full(root, string.Join('/', parts.Take(depth)))))
            {
                throw new NoteOperationException("Choose a folder directly inside the vault instead of a linked folder.");
            }
        }
        if (VaultTransaction.Exists(location))
        {
            throw new NoteOperationException("A file or folder with this name already exists.");
        }
        Directory.CreateDirectory(location);
    }

    // ---- Notes as the Apple apps scan them ----

    private static readonly HashSet<string> VisibleHidden = [".trash", ".zerus", ".zerus/links", ".zerus/files", ".trash/.zerus", ".trash/.zerus/links", ".trash/.zerus/files"];

    /// <summary><c>notePathInventory</c>: every <c>.md</c> path the Apple scan
    /// reads (Trash, saved links and file notes included).</summary>
    internal static SortedSet<string> NotePaths(string root)
    {
        var paths = new SortedSet<string>(StringComparer.Ordinal);
        var directories = new Stack<string>([string.Empty]);
        var fullRoot = Path.GetFullPath(root);
        while (directories.TryPop(out var directory))
        {
            var folder = directory.Length == 0 ? fullRoot : Path.Combine(fullRoot, directory.Replace('/', Path.DirectorySeparatorChar));
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.LinkTarget is not null)
                {
                    continue;
                }
                var path = directory.Length == 0 ? entry.Name : directory + "/" + entry.Name;
                if (entry is DirectoryInfo)
                {
                    var allowed = VisibleHidden.Contains(path);
                    if ((entry.Name.StartsWith('.') && !allowed) || (directory is ".zerus" or ".trash/.zerus" && !allowed))
                    {
                        continue;
                    }
                    directories.Push(path);
                }
                else if (!entry.Name.StartsWith('.') && AppleText.PathExtension(entry.Name).Equals("md", StringComparison.OrdinalIgnoreCase))
                {
                    paths.Add(path);
                }
            }
        }
        return paths;
    }

    /// <summary>The Apple scan's notes, read from disk as strict UTF-8.</summary>
    internal static List<AppleNote> Notes(string root, IEnumerable<string> paths)
    {
        var notes = new List<AppleNote>();
        foreach (var path in paths)
        {
            try
            {
                notes.Add(new AppleNote(path, VaultFiles.ReadText(VaultTransaction.Full(root, path))));
            }
            catch (DecoderFallbackException)
            {
                throw new NoteOperationException($"{path} is not a UTF-8 Markdown file.");
            }
        }
        return notes;
    }

    // ---- Recovery (VaultFiles.recoverTransactions) ----

    /// <summary>
    /// Finishes or rolls back interrupted changes, in the Apple order:
    /// pending transactions, folder renames, then folder Trash operations.
    /// Call it when a vault opens and before writing; folder operations call
    /// it themselves. Throws <see cref="NoteOperationException"/> (keeping
    /// every record) when an outside edit makes recovery unsafe; the vault
    /// should then stay read-only until it is resolved.
    /// </summary>
    public static FolderRecovery Recover(string root)
    {
        var transactions = VaultTransaction.RecoverPending(root);
        var renames = FinishRenames(root);
        var trash = FinishTrash(root);
        return new FolderRecovery(transactions, renames, trash);
    }

    internal static byte[]? Read(string root, string path) => VaultTransaction.Existing(VaultTransaction.Full(root, path));

    internal static string Hex(byte[] data) => VaultTransaction.Sha256(data);

    [GeneratedRegex("^[a-f0-9]{64}$")]
    internal static partial Regex HashPattern();

    internal static void Move(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        Directory.Move(from, to);
    }

    internal static string Lower(Guid id) => id.ToString("D").ToLowerInvariant();

    internal static string Invariant(int value) => value.ToString(CultureInfo.InvariantCulture);
}
