using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Zerus.Core.Links.Files;

namespace Zerus.Core.Links.External;

public enum ExternalTransferMode
{
    /// <summary>An independent vault note with a new identity; the original stays.</summary>
    Copy,
    /// <summary>The vault note keeps the file's identity and the reviewed original is removed.</summary>
    Move,
}

/// <summary>A file a transfer copies into <c>assets/</c>.</summary>
public sealed record ExternalTransferAsset(string Reference, string SourcePath, byte[] Bytes, string Path);

/// <summary>A reviewed import (<c>NativeExternalTransferReview</c>): what
/// <see cref="ExternalTransfer.Commit"/> writes, checked again before writing.</summary>
public sealed class ExternalTransferReview
{
    internal ExternalTransferReview(Guid id, ExternalTransferMode mode, string root, ExternalSnapshot source, string path, string content, string noteId,
        List<ExternalTransferAsset> assets, SortedSet<string> inventory, List<string> warnings, ExternalMoveRecord? pending)
    {
        Id = id;
        Mode = mode;
        Root = root;
        Source = source;
        Path = path;
        Content = content;
        NoteId = noteId;
        Assets = assets;
        Inventory = inventory;
        Warnings = warnings;
        PendingMove = pending;
    }

    public Guid Id { get; }
    public ExternalTransferMode Mode { get; }

    /// <summary>The destination vault.</summary>
    public string Root { get; }
    public ExternalSnapshot Source { get; }

    /// <summary>The new note's vault path.</summary>
    public string Path { get; }
    public string Content { get; }
    public string NoteId { get; }
    public IReadOnlyList<ExternalTransferAsset> Assets { get; }
    public IReadOnlyList<string> Warnings { get; }

    /// <summary>Set when this review finishes an interrupted move.</summary>
    public ExternalMoveRecord? PendingMove { get; }

    public long ByteCount => NoteEdit.Utf8.GetByteCount(Content) + Assets.Sum(asset => (long)asset.Bytes.Length);

    internal SortedSet<string> Inventory { get; }

    internal List<FileChange> Changes =>
        [new FileChange(Path, null, NoteEdit.Utf8.GetBytes(Content)), .. Assets.Select(asset => new FileChange(asset.Path, null, asset.Bytes))];
}

/// <summary>The result of <see cref="ExternalTransfer.Commit"/>.</summary>
public sealed record ExternalTransferOutcome(string Path, string Content, bool SourceRemoved, bool RecoveryPending, string? Message);

/// <summary>
/// Copying or moving an external Markdown file into a vault
/// (<c>prepareExternalTransfer</c>/<c>commitExternalCopy</c> in
/// native-ios/Sources/NativeExternalTransfer.swift, the move journal in
/// NativeExternalMoveJournal.swift, and the macOS orchestration in
/// MacExternalTransfer.swift / MacExternalMoveRecovery.swift). Local images
/// and linked files from the file's project folder are copied to
/// <c>assets/&lt;uuid&gt;-name</c> and their references rebased; links to
/// other Markdown files keep their paths. A move journals the original bytes
/// and the copy's hashes (<see cref="ExternalMoveStore"/>) before removing
/// the original, so an interrupted move can be finished or abandoned later.
/// </summary>
public static partial class ExternalTransfer
{
    /// <summary><c>NativeExternalTransferFiles.safeName</c>.</summary>
    public static string SafeName(string name)
    {
        var cleaned = UnsafeName().Replace(name, "-");
        var result = new StringBuilder();
        var bytes = 0;
        var elements = StringInfo.GetTextElementEnumerator(cleaned);
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            var size = NoteEdit.Utf8.GetByteCount(element);
            if (bytes + size > 160) break;
            result.Append(element);
            bytes += size;
        }
        var text = result.ToString();
        return text.Length == 0 || text is "." or ".." ? "Untitled" : text;
    }

    /// <summary><c>assetName</c>: a safe stem plus an extension of at most 20 characters.</summary>
    public static string AssetName(string name)
    {
        var extension = AppleText.PathExtension(name);
        extension = extension[..Math.Min(20, extension.Length)];
        return SafeName(AppleText.DeletingPathExtension(name)) + (extension.Length == 0 ? string.Empty : "." + SafeName(extension));
    }

    /// <summary><c>localURL</c>: the decoded path of a relative or
    /// <c>file:</c> reference, or null for other URLs and empty paths.
    /// Throws for references whose URL parsing could differ on Apple devices.</summary>
    internal static string? LocalPath(string value)
    {
        var path = value;
        var cut = path.IndexOfAny(['?', '#']);
        if (cut >= 0) path = path[..cut];
        var scheme = SchemePattern().Match(path);
        var schemed = scheme.Success;
        if (schemed)
        {
            if (!scheme.Value.Equals("file:", StringComparison.OrdinalIgnoreCase)) return null;
            path = path[5..];
            if (path.StartsWith("//", StringComparison.Ordinal))
            {
                var slash = path.IndexOf('/', 2);
                var host = slash < 0 ? path[2..] : path[2..slash];
                if (host.Length > 0 && !host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return null;
                path = slash < 0 ? string.Empty : path[slash..];
            }
            if (path.Length > 3 && path[0] == '/' && path[2] == ':') path = path[1..];
        }
        // URL(string:) (apps linked on iOS 17/macOS 14 or later) percent-encodes
        // characters that are invalid in a URL, such as spaces, non-ASCII
        // letters and backslashes, and relativePath decodes them again, so
        // they read as written. Still refused: a '%' that starts no escape
        // (its encoding is not certain) and a colon in the first segment of
        // a relative path (RFC 3986 makes that string invalid).
        var firstSegment = path.Split('/')[0];
        if (LoneEscape().IsMatch(value) || (!schemed && firstSegment.Contains(':', StringComparison.Ordinal)))
        {
            throw new NoteOperationException("This file links a local file whose address Zerus on Windows can’t import safely yet. Use Zerus on Mac for this import for now.");
        }
        var decoded = AppleText.PercentDecode(path);
        return string.IsNullOrEmpty(decoded) ? null : decoded;
    }

    /// <summary>
    /// <c>prepareExternalTransfer</c>: reviews copying (<see cref="ExternalTransferMode.Copy"/>)
    /// or moving the file into <paramref name="folder"/> of the vault at
    /// <paramref name="root"/>, reading every attachment from
    /// <paramref name="project"/>. Nothing is written.
    /// </summary>
    public static ExternalTransferReview Prepare(string root, ExternalSnapshot source, ExternalProject? project, string folder, ExternalTransferMode mode) =>
        Prepare(root, source, project, folder, mode, LinkFiles.NewId);

    internal static ExternalTransferReview Prepare(string root, ExternalSnapshot source, ExternalProject? project, string folder, ExternalTransferMode mode, Func<string> newId)
    {
        ArgumentNullException.ThrowIfNull(source);
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!Directory.Exists(root))
        {
            throw new NoteOperationException("The destination vault moved or was replaced. Reopen it before importing this file.");
        }
        if (FileMappings.CanonicalPath(source.Path).StartsWith(FileMappings.CanonicalPath(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new NoteOperationException("This file already belongs to the destination vault. Open it from Notes to duplicate or move it.");
        }
        var notes = LinkFiles.Scan(root);
        var document = new AppleNote(source.Entry.Name, source.Content);
        if (FileHub.From(document.Content) is not null || FileAttachment.All(document.Content).Count > 0)
        {
            throw new NoteOperationException("This file contains a connected-file card or stored attachment records. Make those files portable through Library → Files before importing this Markdown.");
        }
        string parent;
        if (folder.Length == 0)
        {
            parent = string.Empty;
        }
        else
        {
            if (FileHub.Relative(folder) is null || folder.Split('/').Any(part => part.StartsWith('.')) || folder.Split('/')[0] == "assets")
            {
                throw new NoteOperationException("Choose a regular note folder in the destination vault.");
            }
            parent = folder + "/";
        }
        var stem = SafeName(AppleText.DeletingPathExtension(source.Entry.Name));
        var path = parent + stem + ".md";
        for (var index = 2; VaultTransaction.Exists(VaultTransaction.Full(root, path)); index++)
        {
            path = parent + stem + " " + index.ToString(CultureInfo.InvariantCulture) + ".md";
        }
        var originalId = document.StableId is { } stable && StableIdPattern().IsMatch(stable) ? stable : null;
        var noteId = mode == ExternalTransferMode.Move ? originalId ?? source.Entry.Id.ToString("D") : newId();
        if (notes.Any(note => note.StableId == noteId))
        {
            throw new NoteOperationException("A note with this identity already exists in the vault. Copy the file to give the new note its own identity.");
        }
        ValidateSource(source);
        var assets = new List<ExternalTransferAsset>();
        var byLocation = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var edits = new List<(MoveLink, string)>();
        var noteLinks = false;
        long size = source.Bytes.Length;
        var body = document.Body;
        foreach (var link in MoveMarkdown.Links(body))
        {
            if (link.Kind == MoveLinkKind.Wiki || LocalPath(link.Value) is not { } local)
            {
                continue;
            }
            if (AppleText.PathExtension(local).ToLowerInvariant() is "md" or "markdown")
            {
                noteLinks = true;
                continue;
            }
            if (project is null)
            {
                throw new NoteOperationException("Choose this file’s project folder before importing its local images or linked files.");
            }
            if (link.Uncertain)
            {
                throw new NoteOperationException($"{source.Entry.Name} has a link on body line {body.AsSpan(0, link.Start).Count('\n') + 1} whose Markdown Zerus on Windows can’t import safely yet. Use Zerus on Mac for this import for now.");
            }
            var location = project.Location(link.Value);
            if (!byLocation.TryGetValue(location, out var target))
            {
                var bytes = project.Read(link.Value);
                size += bytes.Length;
                if (size > FileHubs.CopyLimit || assets.Count >= 1000)
                {
                    throw new NoteOperationException("Import less than 50 MB of Markdown and attachments at a time.");
                }
                target = "assets/" + newId() + "-" + AssetName(Path.GetFileName(location));
                assets.Add(new ExternalTransferAsset(link.Value, location, bytes, target));
                byLocation[location] = target;
            }
            edits.Add((link, NoteMoves.EncodedPath(target, link.Value)));
        }
        var replaced = MoveMarkdown.Replacing(body, edits);
        var content = new AppleFrontmatter(document.ReplacingBody(replaced)).Setting("zerus-id", AppleValue.FromText(noteId));
        if (NoteEdit.Utf8.GetByteCount(content) > ExternalNotes.Limit || NoteEdit.Utf8.GetByteCount(content) + assets.Sum(asset => (long)asset.Bytes.Length) > FileHubs.CopyLimit)
        {
            throw new NoteOperationException("The imported note and attachments exceed 50 MB.");
        }
        var warnings = new List<string>();
        if (document.Frontmatter.Entry("zerus-archived")?.Value is { Kind: AppleValueKind.Checkbox, Text: "true" })
        {
            warnings.Add("The imported note retains its Archive setting.");
        }
        if (noteLinks)
        {
            warnings.Add("Links to other Markdown notes keep their source paths. Check those connections in the destination vault before moving the original.");
        }
        if (source.HasBom)
        {
            warnings.Add("The vault copy uses UTF-8 without a byte-order marker.");
        }
        return new ExternalTransferReview(Guid.NewGuid(), mode, root, source, path, content, noteId, assets, LinkFiles.Inventory(root), warnings, null);
    }

    /// <summary><c>validateSource</c>: the original still has the reviewed bytes.</summary>
    internal static void ValidateSource(ExternalSnapshot source)
    {
        byte[]? current = null;
        try
        {
            if (string.Equals(ExternalNotes.Access(source.Path), source.Path, StringComparison.OrdinalIgnoreCase))
            {
                current = ExternalNotes.ReadFile(source.Path).Bytes;
            }
        }
        catch (NoteOperationException)
        {
        }
        if (current is null || !current.AsSpan().SequenceEqual(source.Bytes))
        {
            throw new NoteOperationException("The original changed or was replaced after this review. No original was removed. Reload the file and review the import again.");
        }
    }

    /// <summary><c>commitExternalCopy</c>: writes the reviewed note and
    /// attachments in one vault transaction after checking the vault, the
    /// original and every attachment again.</summary>
    public static void CommitCopy(string root, ExternalTransferReview review)
    {
        ArgumentNullException.ThrowIfNull(review);
        if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), review.Root, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(review.Root))
        {
            throw new NoteOperationException("The destination vault changed. Review the import again.");
        }
        if (!LinkFiles.Inventory(root).SetEquals(review.Inventory))
        {
            throw new NoteOperationException("Notes were added or removed after this review. Prepare the import again.");
        }
        VaultTransaction.Apply(root, review.Changes, () =>
        {
            ValidateSource(review.Source);
            if (!LinkFiles.Inventory(root).SetEquals(review.Inventory))
            {
                throw new NoteOperationException("Notes changed while importing. Review the destination again.");
            }
            foreach (var path in review.Inventory)
            {
                if (LinkFiles.Decode(File.ReadAllBytes(VaultTransaction.Full(root, path))) is { } text && new AppleNote(path, text).StableId == review.NoteId)
                {
                    throw new NoteOperationException("A note with this identity was added after the review. No import was saved.");
                }
            }
            foreach (var asset in review.Assets)
            {
                if (!File.Exists(asset.SourcePath) || !File.ReadAllBytes(asset.SourcePath).AsSpan().SequenceEqual(asset.Bytes))
                {
                    throw new NoteOperationException("A source attachment changed after the review. No import was saved.");
                }
            }
        });
    }

    /// <summary>
    /// The macOS <c>commitExternalTransfer</c>: copies the reviewed file
    /// and, for a move, journals it, removes the unchanged original, forgets
    /// its saved connection and closes the journal. When anything after the
    /// copy fails, the copy is kept and the outcome reports the pending move
    /// (finish it with <see cref="FinishPendingMove"/> or a review from
    /// <see cref="PreparePendingMove"/>).
    /// </summary>
    public static ExternalTransferOutcome Commit(string root, ExternalTransferReview review, ExternalNotes notes, ExternalMoveStore moves)
    {
        ArgumentNullException.ThrowIfNull(review);
        ArgumentNullException.ThrowIfNull(notes);
        ArgumentNullException.ThrowIfNull(moves);
        var record = review.PendingMove;
        (string Path, string Content)? copied = null;
        var removed = false;
        try
        {
            if (review.Mode == ExternalTransferMode.Move && record is null)
            {
                var next = ExternalMoveRecord.For(review);
                moves.Save(next, null);
                record = next;
            }
            if (review.PendingMove is { } pending)
            {
                copied = PendingMoveNote(root, pending);
            }
            else
            {
                CommitCopy(root, review);
                copied = (review.Path, review.Content);
            }
            if (review.Mode == ExternalTransferMode.Move && record is not null)
            {
                var next = record;
                if (next.Phase == ExternalMovePhase.Prepared)
                {
                    next = record.With(ExternalMovePhase.Copied);
                    moves.Save(next, record);
                    record = next;
                }
                RemoveOriginal(review.Source, next);
                removed = true;
                next = record.With(ExternalMovePhase.Removed);
                moves.Save(next, record);
                record = next;
                notes.Forget(next.SourceId);
                moves.Finish(next);
            }
            return new ExternalTransferOutcome(copied.Value.Path, copied.Value.Content, removed, false, null);
        }
        catch (Exception error) when (copied is not null && error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            return new ExternalTransferOutcome(copied.Value.Path, copied.Value.Content, removed, record is not null,
                (removed ? "The original moved. Finish its saved connection in Pending moves. " : "The vault copy is kept. The original has not been removed. ") + error.Message);
        }
    }

    /// <summary><c>removeOriginal</c>: deletes the original only while it
    /// still has the journaled bytes and the vault copy still matches its
    /// journaled hashes.</summary>
    public static void RemoveOriginal(ExternalSnapshot source, ExternalMoveRecord record)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(record);
        if (source.Entry.Id != record.SourceId || !source.Bytes.AsSpan().SequenceEqual(record.SourceBytes))
        {
            throw new NoteOperationException("The original does not match this pending move. No original was removed.");
        }
        ValidateSource(source);
        VerifyDestination(record);
        File.Delete(source.Path);
    }

    /// <summary><c>verifyDestination</c>: the vault note and each copied
    /// attachment still have their journaled hashes and the note its identity.</summary>
    public static (string Path, string Content) VerifyDestination(ExternalMoveRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        record.Validate();
        if (!Directory.Exists(record.DestinationRoot))
        {
            throw new NoteOperationException("The destination vault moved or was replaced. Reopen it before importing this file.");
        }
        var changed = new NoteOperationException("The vault copy or an imported attachment changed. The original has not been removed; review the current files before continuing.");
        foreach (var (path, digest) in record.Hashes)
        {
            var full = VaultTransaction.Full(record.DestinationRoot, path);
            if (!File.Exists(full) || new FileInfo(full).Length > FileHubs.CopyLimit
                || !FileMappings.CanonicalPath(full).StartsWith(FileMappings.CanonicalPath(record.DestinationRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || VaultTransaction.Sha256(File.ReadAllBytes(full)) != digest)
            {
                throw changed;
            }
        }
        var bytes = File.ReadAllBytes(VaultTransaction.Full(record.DestinationRoot, record.DestinationPath));
        if (bytes.Length > ExternalNotes.Limit || LinkFiles.Decode(bytes) is not { } content)
        {
            throw new NoteOperationException("The imported note is unreadable. The original is kept.");
        }
        if (new AppleNote(record.DestinationPath, content).StableId != record.NoteId)
        {
            throw new NoteOperationException("The vault copy has a different identity. The original is kept.");
        }
        return (record.DestinationPath, content);
    }

    /// <summary><c>pendingExternalMoveNote</c>: recovers interrupted vault
    /// changes, then verifies the move's copy in the open vault.</summary>
    public static (string Path, string Content) PendingMoveNote(string root, ExternalMoveRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        FolderOperations.Recover(root);
        if (!string.Equals(FileMappings.CanonicalPath(root), FileMappings.CanonicalPath(record.DestinationRoot), StringComparison.OrdinalIgnoreCase))
        {
            throw new NoteOperationException("Open this move’s destination vault before continuing.");
        }
        return VerifyDestination(record);
    }

    /// <summary>The macOS <c>preparePendingExternalMove</c>: a review that
    /// only removes the unchanged original of an interrupted move.</summary>
    public static ExternalTransferReview PreparePendingMove(string root, ExternalMoveRecord record, ExternalSnapshot source)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(source);
        if (record.Phase == ExternalMovePhase.Removed)
        {
            throw new NoteOperationException("Open this move’s destination vault before reviewing its original.");
        }
        if (source.Entry.Id != record.SourceId || !source.Bytes.AsSpan().SequenceEqual(record.SourceBytes))
        {
            throw new NoteOperationException("The original changed after the copy was saved. Its current file and retained recovery bytes are preserved.");
        }
        var (path, content) = PendingMoveNote(root, record);
        return new ExternalTransferReview(record.Id, ExternalTransferMode.Move, record.DestinationRoot, source, path, content, record.NoteId, [], [],
            ["The verified vault copy already exists. Only the unchanged original Markdown file will be removed. Project attachments stay in place."], record);
    }

    /// <summary>The macOS <c>finishPendingExternalMove</c>: keeps the
    /// verified copy and closes the saved connection and journal, never
    /// removing an original (which may have been recreated).</summary>
    public static void FinishPendingMove(string root, ExternalMoveRecord record, ExternalNotes notes, ExternalMoveStore moves)
    {
        ArgumentNullException.ThrowIfNull(notes);
        ArgumentNullException.ThrowIfNull(moves);
        PendingMoveNote(root, record);
        notes.Forget(record.SourceId);
        moves.Finish(record);
    }

    [GeneratedRegex(@"[/\\:\x00-\x1F]")]
    private static partial Regex UnsafeName();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9+.-]*:")]
    private static partial Regex SchemePattern();

    [GeneratedRegex("%(?![0-9A-Fa-f]{2})")]
    private static partial Regex LoneEscape();

    [GeneratedRegex("^[A-Za-z0-9_-]{1,128}$")]
    internal static partial Regex StableIdPattern();
}

public enum ExternalMovePhase
{
    Prepared,
    Copied,
    Removed,
}

/// <summary>
/// A pending move (<c>NativeExternalMoveRecord</c>): the original's bytes and
/// the vault copy's SHA-256 hashes, kept until the original is removed and
/// its saved connection closed. Device-private; the destination vault is a
/// path rather than an Apple bookmark.
/// </summary>
public sealed partial class ExternalMoveRecord
{
    internal ExternalMoveRecord(int version, Guid id, Guid sourceId, string sourceName, byte[] sourceBytes, string destinationRoot, string destinationPath,
        string noteId, IReadOnlyDictionary<string, string> hashes, ExternalMovePhase phase, double created)
    {
        Version = version;
        Id = id;
        SourceId = sourceId;
        SourceName = sourceName;
        SourceBytes = sourceBytes;
        DestinationRoot = destinationRoot;
        DestinationPath = destinationPath;
        NoteId = noteId;
        Hashes = hashes;
        Phase = phase;
        Created = created;
    }

    public int Version { get; }
    public Guid Id { get; }
    public Guid SourceId { get; }
    public string SourceName { get; }
    public byte[] SourceBytes { get; }
    public string DestinationRoot { get; }
    public string DestinationPath { get; }
    public string NoteId { get; }
    public IReadOnlyDictionary<string, string> Hashes { get; }
    public ExternalMovePhase Phase { get; }

    /// <summary>Seconds since 2001-01-01 (Swift <c>Date</c>).</summary>
    public double Created { get; }

    internal static ExternalMoveRecord For(ExternalTransferReview review) => new(1, review.Id, review.Source.Entry.Id, review.Source.Entry.Name, review.Source.Bytes,
        review.Root, review.Path, review.NoteId, review.Changes.ToDictionary(change => change.Path, change => VaultTransaction.Sha256(change.After!), StringComparer.Ordinal),
        ExternalMovePhase.Prepared, (DateTimeOffset.UtcNow - ExternalNotes.ReferenceDate).TotalSeconds);

    internal ExternalMoveRecord With(ExternalMovePhase phase) =>
        new(Version, Id, SourceId, SourceName, SourceBytes, DestinationRoot, DestinationPath, NoteId, Hashes, phase, Created);

    /// <summary><c>validate</c>.</summary>
    public void Validate()
    {
        static bool Valid(string path) => FileHub.Relative(path) == path && !path.Contains('\\', StringComparison.Ordinal);
        if (Version != 1 || SourceBytes.Length > ExternalNotes.Limit || DestinationRoot.Length == 0
            || !Valid(DestinationPath) || !DestinationPath.EndsWith(".md", StringComparison.Ordinal)
            || DestinationPath.Split('/').Any(part => part.StartsWith('.'))
            || Hashes.Count > 1001 || !Hashes.ContainsKey(DestinationPath)
            || !Hashes.All(pair => Valid(pair.Key) && (pair.Key == DestinationPath || pair.Key.StartsWith("assets/", StringComparison.Ordinal)) && HashPattern().IsMatch(pair.Value))
            || !ExternalTransfer.StableIdPattern().IsMatch(NoteId))
        {
            throw new NoteOperationException("This pending move is unreadable or uses a newer format. Its recovery data has been preserved.");
        }
    }

    internal bool Same(ExternalMoveRecord? other) =>
        other is not null && other.Version == Version && other.Id == Id && other.SourceId == SourceId && other.SourceName == SourceName
        && other.SourceBytes.AsSpan().SequenceEqual(SourceBytes) && other.DestinationRoot == DestinationRoot && other.DestinationPath == DestinationPath
        && other.NoteId == NoteId && other.Phase == Phase && other.Created.Equals(Created)
        && other.Hashes.Count == Hashes.Count && Hashes.All(pair => other.Hashes.TryGetValue(pair.Key, out var value) && value == pair.Value);

    internal byte[] Bytes()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", Version);
            writer.WriteString("id", ExternalNotes.Upper(Id));
            writer.WriteString("sourceID", ExternalNotes.Upper(SourceId));
            writer.WriteString("sourceName", SourceName);
            writer.WriteBase64String("sourceBytes", SourceBytes);
            writer.WriteString("destinationRoot", DestinationRoot);
            writer.WriteString("destinationPath", DestinationPath);
            writer.WriteString("noteID", NoteId);
            writer.WriteStartObject("hashes");
            foreach (var pair in Hashes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                writer.WriteString(pair.Key, pair.Value);
            }
            writer.WriteEndObject();
            writer.WriteString("phase", Phase.ToString().ToLowerInvariant());
            writer.WriteNumber("created", Created);
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    internal static ExternalMoveRecord Parse(byte[] bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes);
            var value = document.RootElement;
            var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in value.GetProperty("hashes").EnumerateObject())
            {
                hashes.Add(property.Name, property.Value.GetString()!);
            }
            var phase = value.GetProperty("phase").GetString() switch
            {
                "prepared" => ExternalMovePhase.Prepared,
                "copied" => ExternalMovePhase.Copied,
                "removed" => ExternalMovePhase.Removed,
                _ => throw new FormatException(),
            };
            var record = new ExternalMoveRecord(value.GetProperty("version").GetInt32(), Guid.Parse(value.GetProperty("id").GetString()!),
                Guid.Parse(value.GetProperty("sourceID").GetString()!), value.GetProperty("sourceName").GetString()!, value.GetProperty("sourceBytes").GetBytesFromBase64(),
                value.GetProperty("destinationRoot").GetString()!, value.GetProperty("destinationPath").GetString()!, value.GetProperty("noteID").GetString()!,
                hashes, phase, value.GetProperty("created").GetDouble());
            record.Validate();
            return record;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException)
        {
            throw new NoteOperationException("This pending move is unreadable or uses a newer format. Its recovery data has been preserved.");
        }
    }

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex HashPattern();
}

/// <summary>Pending external moves (<c>NativeExternalMoveStore</c>):
/// <c>&lt;directory&gt;/&lt;UUID&gt;.json</c>, private to this device (the
/// WinUI app uses <c>…\ExternalNotes\Moves</c>).</summary>
public sealed class ExternalMoveStore(string directory)
{
    public string Directory { get; } = directory;

    private string File(Guid id) => System.IO.Path.Combine(Directory, ExternalNotes.Upper(id) + ".json");

    private static ExternalMoveRecord Read(string path)
    {
        var info = new FileInfo(path);
        if (info.LinkTarget is not null || info.Length > 16 * 1024 * 1024)
        {
            throw new NoteOperationException("A pending move record cannot be read. Its original recovery data is preserved.");
        }
        var record = ExternalMoveRecord.Parse(System.IO.File.ReadAllBytes(path));
        if (!string.Equals(System.IO.Path.GetFileName(path), ExternalNotes.Upper(record.Id) + ".json", StringComparison.OrdinalIgnoreCase))
        {
            throw new NoteOperationException("This pending move record has an unexpected identity.");
        }
        return record;
    }

    /// <summary>Every pending move, newest first.</summary>
    public IReadOnlyList<ExternalMoveRecord> Pending()
    {
        if (!System.IO.Directory.Exists(Directory))
        {
            return [];
        }
        return System.IO.Directory.EnumerateFiles(Directory, "*.json").Select(Read).OrderByDescending(record => record.Created).ToList();
    }

    /// <summary>Writes a record, refusing when another window changed it
    /// since <paramref name="previous"/>.</summary>
    public void Save(ExternalMoveRecord record, ExternalMoveRecord? previous)
    {
        ArgumentNullException.ThrowIfNull(record);
        record.Validate();
        using var held = DeviceLock.Acquire(Directory);
        var path = File(record.Id);
        var current = System.IO.File.Exists(path) ? Read(path) : null;
        if (current is null ? previous is not null : !current.Same(previous))
        {
            throw new NoteOperationException("Another window changed this pending move. Reload it before continuing.");
        }
        VaultTransaction.WriteAtomic(path, record.Bytes());
    }

    /// <summary>Closes a move (or discards its recovery record).</summary>
    public void Finish(ExternalMoveRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        using var held = DeviceLock.Acquire(Directory);
        var path = File(record.Id);
        if (!System.IO.File.Exists(path) || !Read(path).Same(record))
        {
            throw new NoteOperationException("This pending move changed. Reload it before finishing.");
        }
        System.IO.File.Delete(path);
    }
}
