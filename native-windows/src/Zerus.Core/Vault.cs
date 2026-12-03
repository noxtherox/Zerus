using System.Text.Json;
using System.Text.Json.Serialization;

namespace Zerus.Core;

public sealed class VaultManifest
{
    [JsonPropertyOrder(0)] public required uint Version { get; init; }
    [JsonPropertyOrder(1)] public required Guid VaultId { get; init; }
    [JsonPropertyOrder(2)] public required uint MetadataVersion { get; init; }
    [JsonPropertyOrder(3)] public required bool IdsRequired { get; init; }
}

public sealed record ScannedNote(
    Guid? Id,
    string Path,
    string AbsolutePath,
    string Title,
    string Content,
    bool Pinned,
    bool Archived,
    string Revision,
    long UpdatedAtMs,
    SortedDictionary<string, PropertyValue> Properties)
{
    /// <summary>The vault-relative folder ("" for the vault root).</summary>
    public string Folder => Path.LastIndexOf('/') is var slash and >= 0 ? Path[..slash] : string.Empty;
}

/// <summary>The result of <see cref="Vault.Reconcile"/>. <see cref="Updated"/>
/// may include notes whose content is unchanged (only their time moved).</summary>
public sealed record VaultChanges(
    IReadOnlyList<ScannedNote> Updated,
    IReadOnlyList<string> Removed,
    IReadOnlyList<(string Path, Exception Error)> Unreadable)
{
    public bool IsEmpty => Updated.Count == 0 && Removed.Count == 0 && Unreadable.Count == 0;
}

public sealed record DiagnosticIssue(
    string Code,
    string Severity,
    string? Path,
    IReadOnlyList<string> RelatedPaths,
    string Message);

public sealed record DiagnosticReport(
    string VaultPath,
    int NotesScanned,
    int MissingIds,
    int DuplicateIds,
    IReadOnlyList<DiagnosticIssue> Issues,
    bool Healthy);

public sealed class VaultException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>File reads that match Rust <c>fs::read_to_string</c>: strict
/// UTF-8, with any byte-order mark kept as part of the content.</summary>
public static class VaultFiles
{
    public static string ReadText(string path) => NoteEdit.Utf8.GetString(File.ReadAllBytes(path));

    public static async Task<string> ReadTextAsync(string path, CancellationToken cancellation = default) =>
        NoteEdit.Utf8.GetString(await File.ReadAllBytesAsync(path, cancellation).ConfigureAwait(false));

    /// <summary>
    /// Where a resource a note references (an image or attachment) may live,
    /// most likely first. Mirrors <c>NoteDocument.resourceCandidates</c> in
    /// the Apple apps: the reference is a relative URL (percent escapes decoded
    /// once, query and fragment dropped) resolved against the note's folder,
    /// then the vault root, except that <c>assets/</c> and <c>.zerus/</c>
    /// references try the root first. A trashed note keeps its original
    /// folder. Returns no candidates for URLs with a scheme, absolute paths,
    /// backslashes, or anything that leaves the vault.
    /// </summary>
    public static IReadOnlyList<string> ResourceCandidates(string reference, string notePath, string root)
    {
        var cut = reference.IndexOfAny(['?', '#']);
        var path = cut >= 0 ? reference[..cut] : reference;
        var colon = path.IndexOf(':', StringComparison.Ordinal);
        if (colon > 0 && path[..colon].All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.') && char.IsAsciiLetter(path[0]))
        {
            return [];
        }
        string decoded;
        try
        {
            decoded = Uri.UnescapeDataString(path);
        }
        catch (UriFormatException)
        {
            return [];
        }
        if (decoded.Length == 0 || decoded.StartsWith('/') || decoded.Contains('\\', StringComparison.Ordinal) || decoded.Contains('\0', StringComparison.Ordinal))
        {
            return [];
        }
        var logical = notePath.StartsWith(".trash/", StringComparison.Ordinal) ? notePath[7..] : notePath;
        var fullRoot = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(root));
        var prefix = fullRoot + System.IO.Path.DirectorySeparatorChar;
        var noteFolder = System.IO.Path.GetDirectoryName(System.IO.Path.Combine(fullRoot, logical.Replace('/', System.IO.Path.DirectorySeparatorChar))) ?? fullRoot;
        var native = decoded.Replace('/', System.IO.Path.DirectorySeparatorChar);
        string? Resolve(string folder)
        {
            try
            {
                var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(folder, native));
                return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return null;
            }
        }
        if (!(noteFolder + System.IO.Path.DirectorySeparatorChar).StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && noteFolder != fullRoot)
        {
            return [];
        }
        var relative = Resolve(noteFolder);
        var absolute = Resolve(fullRoot);
        var rootFirst = decoded.StartsWith("assets/", StringComparison.Ordinal) || decoded.StartsWith(".zerus/", StringComparison.Ordinal);
        return (rootFirst ? new[] { absolute, relative } : [relative, absolute])
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

/// <summary>Port of <c>zerus-core/src/vault.rs</c>.</summary>
public static class Vault
{
    public const string ManifestPath = ".zerus/vault.json";

    public static VaultManifest? ReadManifest(string root)
    {
        var path = System.IO.Path.Combine(root, ManifestPath);
        if (!File.Exists(path))
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize(VaultFiles.ReadText(path), CoreJsonContext.Default.VaultManifest)
                ?? throw new VaultException("vault metadata is invalid: null manifest");
        }
        catch (JsonException error)
        {
            throw new VaultException($"vault metadata is invalid: {error.Message}", error);
        }
    }

    /// <summary>Writes the identity as the Mac does (<c>cliVaultManifest</c>:
    /// pretty-printed, sorted keys, <c>" : "</c>) through a journaled transaction.</summary>
    public static void WriteManifest(string root, VaultManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var full = VaultTransaction.Full(root, ManifestPath);
        var before = File.Exists(full) ? File.ReadAllBytes(full) : null;
        var value = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["version"] = new AppleJsonNumber(manifest.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ["vaultId"] = manifest.VaultId.ToString("D"),
            ["metadataVersion"] = new AppleJsonNumber(manifest.MetadataVersion.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ["idsRequired"] = manifest.IdsRequired,
        };
        VaultTransaction.Apply(root, [new FileChange(ManifestPath, before, NoteEdit.Utf8.GetBytes(AppleJson.Write(value, pretty: true)))]);
    }

    public static VaultManifest LoadOrCreateManifest(string root)
    {
        if (!Directory.Exists(root))
        {
            throw new VaultException($"vault path does not exist or is not a directory: {root}");
        }
        if (ReadManifest(root) is { } existing)
        {
            return existing;
        }
        // cliVaultManifest: a random (version 4) identity in the Mac format.
        CliMetadata.ApplyRegistrationManifest(root, CliMetadata.RegistrationManifest(root));
        return ReadManifest(root) ?? throw new VaultException("vault metadata is invalid: null manifest");
    }

    /// <summary>Returns vault-relative Markdown paths ("/"-separated) in the
    /// same order as Rust's component-wise <c>PathBuf</c> sort. Hidden folders
    /// other than <c>.trash</c> and symbolic links/junctions are skipped.</summary>
    public static List<string> ListMarkdownPaths(string root)
    {
        if (!Directory.Exists(root))
        {
            throw new VaultException($"vault path does not exist or is not a directory: {root}");
        }
        var output = new List<(string, FileInfo)>();
        Visit(new DirectoryInfo(root), string.Empty, output);
        var paths = output.ConvertAll(entry => entry.Item1);
        paths.Sort(ComparePathComponents);
        return paths;
    }

    /// <summary>Compares the vault on disk with <paramref name="known"/> notes
    /// (keyed by path): notes that are new or whose modification time changed
    /// are read again, and known paths no longer on disk are reported as
    /// removed. Used to follow changes made by other apps and sync clients.</summary>
    public static VaultChanges Reconcile(string root, IReadOnlyDictionary<string, ScannedNote> known, CancellationToken cancellation = default)
    {
        if (!Directory.Exists(root))
        {
            throw new VaultException($"vault path does not exist or is not a directory: {root}");
        }
        var files = new List<(string Path, FileInfo File)>();
        Visit(new DirectoryInfo(root), string.Empty, files);
        var updated = new List<ScannedNote>();
        var unreadable = new List<(string, Exception)>();
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, file) in files)
        {
            cancellation.ThrowIfCancellationRequested();
            present.Add(path);
            if (known.TryGetValue(path, out var note)
                && note.UpdatedAtMs == new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeMilliseconds())
            {
                continue;
            }
            try
            {
                updated.Add(ReadNote(root, path));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
            {
                unreadable.Add((path, error));
            }
        }
        var removed = known.Keys.Where(path => !present.Contains(path)).Order(StringComparer.Ordinal).ToList();
        return new VaultChanges(updated, removed, unreadable);
    }

    private static void Visit(DirectoryInfo directory, string relative, List<(string, FileInfo)> output)
    {
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            // Cloud placeholders (OneDrive, iCloud) are reparse points too, so
            // only skip entries that actually link somewhere else.
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.LinkTarget is not null)
            {
                continue;
            }
            var name = entry.Name;
            var child = relative.Length == 0 ? name : $"{relative}/{name}";
            if (entry is DirectoryInfo folder)
            {
                if (name.StartsWith('.') && name != ".trash")
                {
                    continue;
                }
                Visit(folder, child, output);
            }
            else if (entry is FileInfo file
                && RustExtension(name) is { } extension
                && RustText.AsciiLower(extension) is "md" or "markdown")
            {
                output.Add((child, file));
            }
        }
    }

    private static int ComparePathComponents(string left, string right)
    {
        var leftParts = left.Split('/');
        var rightParts = right.Split('/');
        for (var index = 0; index < Math.Min(leftParts.Length, rightParts.Length); index++)
        {
            var compared = ScalarOrdinalComparer.Instance.Compare(leftParts[index], rightParts[index]);
            if (compared != 0)
            {
                return compared;
            }
        }
        return leftParts.Length.CompareTo(rightParts.Length);
    }

    /// <summary>Rust <c>Path::extension</c>: none for dotfiles like <c>.md</c>.</summary>
    internal static string? RustExtension(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot <= 0 ? null : name[(dot + 1)..];
    }

    /// <summary>Rust <c>Path::file_stem</c>.</summary>
    internal static string RustFileStem(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot <= 0 ? name : name[..dot];
    }

    public static ScannedNote ReadNote(string root, string relativePath)
    {
        var absolute = System.IO.Path.Combine(root, relativePath.Replace('/', System.IO.Path.DirectorySeparatorChar));
        var content = VaultFiles.ReadText(absolute);
        var updated = File.GetLastWriteTimeUtc(absolute);
        return FromContent(root, relativePath, content, new DateTimeOffset(updated).ToUnixTimeMilliseconds());
    }

    /// <summary>A note as <see cref="ReadNote"/> would return it for this
    /// content and modification time (used by the app's startup cache).</summary>
    public static ScannedNote FromContent(string root, string relativePath, string content, long updatedAtMs)
    {
        var absolute = System.IO.Path.Combine(root, relativePath.Replace('/', System.IO.Path.DirectorySeparatorChar));
        var metadata = Metadata.ReadNoteMetadataOrDefault(content);
        var fileName = relativePath[(relativePath.LastIndexOf('/') + 1)..];
        return new ScannedNote(
            Id: metadata.Id,
            Path: relativePath,
            AbsolutePath: absolute,
            Title: Frontmatter.NoteTitle(content, RustFileStem(fileName)),
            Content: content,
            Pinned: metadata.Pinned,
            Archived: metadata.Archived,
            Revision: Metadata.ContentRevision(content),
            UpdatedAtMs: updatedAtMs,
            Properties: Frontmatter.NoteProperties(content));
    }

    /// <summary>Reads every note. Like the Rust core, an unreadable note fails
    /// the whole scan unless <paramref name="onUnreadable"/> is supplied, in
    /// which case that note is reported and skipped.</summary>
    public static List<ScannedNote> Scan(
        string root,
        Action<string, Exception>? onUnreadable = null,
        CancellationToken cancellation = default)
    {
        var notes = new List<ScannedNote>();
        foreach (var path in ListMarkdownPaths(root))
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                notes.Add(ReadNote(root, path));
            }
            catch (Exception error) when (onUnreadable is not null
                && error is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
            {
                onUnreadable(path, error);
            }
        }
        return notes;
    }

    public static DiagnosticReport Diagnose(string root)
    {
        var notes = Scan(root);
        var issues = new List<DiagnosticIssue>();
        var ids = new SortedDictionary<Guid, List<string>>();
        var missingIds = 0;
        foreach (var note in notes)
        {
            if (note.Id is { } id)
            {
                if (!ids.TryGetValue(id, out var paths))
                {
                    ids[id] = paths = [];
                }
                paths.Add(note.Path);
            }
            else
            {
                missingIds++;
                issues.Add(new DiagnosticIssue("missing_id", "warning", note.Path, [], "note does not have a Zerus ID"));
            }
            if (PortablePath.Validate(note.Path) is { } error)
            {
                issues.Add(new DiagnosticIssue("nonportable_path", "warning", note.Path, [], error.Message));
            }
        }
        var duplicateGroups = ids.Values.Where(paths => paths.Count > 1).ToList();
        foreach (var paths in duplicateGroups)
        {
            AddGroupIssues(issues, paths, "duplicate_id", "another note has the same Zerus ID");
        }
        foreach (var paths in PortablePath.FindCaseInsensitiveCollisions(notes.Select(note => note.Path)))
        {
            AddGroupIssues(issues, paths, "case_collision", "path collides on a case-insensitive filesystem");
        }
        var sorted = issues
            .OrderBy(issue => issue.Path is not null)
            .ThenBy(issue => issue.Path, ScalarOrdinalComparer.Instance)
            .ThenBy(issue => issue.Code, ScalarOrdinalComparer.Instance)
            .ToList();
        return new DiagnosticReport(
            VaultPath: root,
            NotesScanned: notes.Count,
            MissingIds: missingIds,
            DuplicateIds: duplicateGroups.Count,
            Issues: sorted,
            Healthy: !sorted.Any(issue => issue.Severity == "error"));
    }

    private static void AddGroupIssues(List<DiagnosticIssue> issues, List<string> paths, string code, string message)
    {
        foreach (var path in paths)
        {
            issues.Add(new DiagnosticIssue(code, "error", path, paths.Where(candidate => candidate != path).ToArray(), message));
        }
    }
}
