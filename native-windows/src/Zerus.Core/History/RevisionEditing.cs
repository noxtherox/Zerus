using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Zerus.Core.Cleanup;

namespace Zerus.Core.History;

/// <summary>A change to a note's deliberate revisions (<c>NativeRevisionAction</c>).</summary>
public enum RevisionActionKind
{
    /// <summary>Preserve the current text and files, then continue in a new revision.</summary>
    Create,
    /// <summary>Make a new current revision from the selected one ("Make current").</summary>
    Promote,
    /// <summary>Move a revision to Trash (the latest remaining one becomes current).</summary>
    Trash,
    /// <summary>Return a trashed revision to the list.</summary>
    Restore,
}

public sealed record RevisionAction(RevisionActionKind Kind, string? Target = null)
{
    public static RevisionAction Create { get; } = new(RevisionActionKind.Create);

    /// <summary>The Mac review title (<c>MacRecoveryReview.label</c>).</summary>
    public string Label => Kind switch
    {
        RevisionActionKind.Create => "Create revision",
        RevisionActionKind.Promote => "Make current",
        RevisionActionKind.Trash => "Move revision to Trash",
        _ => "Restore revision",
    };

    /// <summary><c>MacRecoveryReview.explanation</c>.</summary>
    public string Explanation => Kind switch
    {
        RevisionActionKind.Create => "Preserve the current text and files, then continue in a new revision.",
        RevisionActionKind.Promote => "Create a new current revision from the selected text and saved files. Today’s title and other properties stay in place.",
        RevisionActionKind.Trash => "Keep this revision in Trash. If it is current, the most recent remaining revision becomes current.",
        _ => "Return this revision to the list. The current revision stays selected.",
    };
}

/// <summary>How a revision treats a document linked from outside the vault
/// (<c>NativeRevisionExternalFiles</c>). Callers must choose explicitly; the
/// default refuses so nothing changes silently.</summary>
public abstract record RevisionExternalFiles
{
    private RevisionExternalFiles() { }

    /// <summary>Refuse with <see cref="RevisionExternalFileChoiceException"/> so the UI can ask.</summary>
    public sealed record AskOption : RevisionExternalFiles;

    /// <summary>Keep the external connection as-is; restoring returns to the live original.</summary>
    public sealed record KeepOriginalOption : RevisionExternalFiles;

    /// <summary>Snapshot these bytes into the vault; the note uses that vault copy going forward.</summary>
    public sealed record CopyOption(byte[] Bytes) : RevisionExternalFiles;

    public static RevisionExternalFiles Ask { get; } = new AskOption();
    public static RevisionExternalFiles KeepOriginal { get; } = new KeepOriginalOption();
    public static RevisionExternalFiles Copy(byte[] bytes) => new CopyOption(bytes);
}

/// <summary>The note links an external document and the caller has not chosen how a
/// revision should treat it (<c>NativeRevisionExternalFileChoice</c>).</summary>
public sealed class RevisionExternalFileChoiceException(string fileName)
    : NoteOperationException($"“{fileName}” is linked from outside the vault. Choose whether revisions keep its original location or copy it into the vault.")
{
    public string FileName { get; } = fileName;
}

/// <summary>A note and its revision index as read (<c>NativeRevisionSnapshot</c>).
/// A note without revisions gets the synthetic "initial" revision.</summary>
public sealed class RevisionSnapshot
{
    internal RevisionSnapshot(string root, string notePath, byte[] noteBytes, string content, RevisionIndex index, byte[]? indexBytes)
    {
        Root = root;
        NotePath = notePath;
        NoteBytes = noteBytes;
        Content = content;
        Index = index;
        IndexBytes = indexBytes;
    }

    public string Root { get; }
    public string NotePath { get; }
    public string Content { get; }
    internal byte[] NoteBytes { get; }
    internal RevisionIndex Index { get; }
    internal byte[]? IndexBytes { get; }
    public string NoteId => Index.NoteId;
    public string CurrentId => Index.CurrentId;
    public IReadOnlyList<NoteRevision> Revisions => Index.Revisions;
    public string IndexPath => RevisionTrash.RevisionsFolder + "/" + NoteId + "/index.json";
}

/// <summary>A reviewed revision change (<c>NativeRevisionPlan</c>): every
/// file it writes, applied as one Apple-journal transaction.</summary>
public sealed class RevisionPlan
{
    internal RevisionPlan(RevisionSnapshot snapshot, RevisionAction action, IReadOnlyList<FileChange> changes, byte[] next, string content, IReadOnlyList<(string NotePath, string Reference, string Resolved)> bindings)
    {
        Snapshot = snapshot;
        Action = action;
        Changes = changes;
        NextIndex = next;
        Content = content;
        Bindings = bindings;
    }

    public RevisionSnapshot Snapshot { get; }
    public RevisionAction Action { get; }
    /// <summary>The note's text after the change.</summary>
    public string Content { get; }
    internal byte[] NextIndex { get; }
    internal IReadOnlyList<FileChange> Changes { get; }
    internal IReadOnlyList<(string NotePath, string Reference, string Resolved)> Bindings { get; }

    /// <summary>New frozen file snapshots (<c>copiedFiles</c>).</summary>
    public int CopiedFiles => Changes.Count(change => change.Path.Contains("/files/", StringComparison.Ordinal) && change.Before is null && change.After is not null);

    /// <summary>The vault paths of the new frozen file snapshots.</summary>
    public IReadOnlyList<string> CopiedPaths => Changes.Where(change => change.Path.Contains("/files/", StringComparison.Ordinal) && change.Before is null && change.After is not null).Select(change => change.Path).ToList();
}

/// <summary>
/// Port of <c>revisionSnapshot</c>, <c>prepareRevision</c> and
/// <c>applyRevision</c> (native-ios/Sources/NativeRevisions.swift): create,
/// promote, trash and restore deliberate revisions in
/// <c>.zerus/revisions/notes/&lt;id&gt;/index.json</c>. Linked files are frozen
/// into <c>files/&lt;uuid&gt;/&lt;n&gt;-&lt;name&gt;</c> copies, the note and index share a
/// <c>zerus-revision-transaction</c>/<c>commitToken</c>, and everything is
/// written through the Apple journal after before-bytes checks.
/// </summary>
public static partial class RevisionEditing
{
    private const string TokenKey = RevisionTrash.TokenKey;
    private static readonly string[] FileKeys = ["zerus-file-id", "zerus-file-name", "zerus-file-kind", "zerus-file-location", "zerus-file-path", "zerus-file-managed", "zerus-attachments"];

    public static RevisionSnapshot Snapshot(string root, string notePath) => Run(() => Snapshot(root, notePath, NewId));

    internal static RevisionSnapshot Snapshot(string root, string notePath, Func<string> newId)
    {
        VaultTransaction.RecoverPending(root);
        var bytes = Read(root, notePath) ?? throw new NoteOperationException("The note no longer exists.");
        var content = HistoryFiles.Decode(bytes) ?? throw new NoteOperationException("The note is not UTF-8 Markdown.");
        var note = new AppleNote(notePath, content);
        var id = note.StableId ?? newId();
        if (!RevisionTrash.Identity().IsMatch(id)) throw new NoteOperationException("The note has an unsupported revision identity. Its original data is preserved.");
        if (note.StableId is not null && RecoverWebRevision(root, note, id))
        {
            return Snapshot(root, notePath, newId);
        }
        var indexPath = RevisionTrash.RevisionsFolder + "/" + id + "/index.json";
        var stored = Read(root, indexPath);
        RevisionIndex index;
        if (stored is not null)
        {
            index = RevisionIndex.Parse(stored, id);
            if (index.Object.GetValueOrDefault("commitToken") is string token && token != note.Property(TokenKey))
            {
                throw new NoteOperationException("The note and its revisions are still syncing. Wait for both files, then retry.");
            }
        }
        else
        {
            if (note.Property(TokenKey) is not null) throw new NoteOperationException("This note’s revision folder has not arrived. Sync or restore .zerus/revisions, then retry.");
            var modified = new DateTimeOffset(File.GetLastWriteTimeUtc(VaultTransaction.Full(root, notePath)), TimeSpan.Zero);
            var initial = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["schema"] = new AppleJsonNumber("1"), ["noteId"] = id, ["currentId"] = "initial", ["nextNumber"] = new AppleJsonNumber("2"),
                ["revisions"] = new List<object?>
                {
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["id"] = "initial", ["number"] = new AppleJsonNumber("1"), ["createdAt"] = HistoryText.Timestamp(modified), ["content"] = content,
                    },
                },
            };
            index = RevisionIndex.Parse(Encoding.UTF8.GetBytes(AppleJson.Write(initial, pretty: false)), id);
        }
        return new RevisionSnapshot(root, notePath, bytes, content, index, stored);
    }

    public static RevisionPlan Prepare(RevisionSnapshot snapshot, RevisionAction action, RevisionExternalFiles? externalFiles = null) =>
        Run(() => Prepare(snapshot, action, NewId, () => DateTimeOffset.UtcNow, externalFiles ?? RevisionExternalFiles.Ask));

    internal static RevisionPlan Prepare(RevisionSnapshot snapshot, RevisionAction action, Func<string> newId, Func<DateTimeOffset> now, RevisionExternalFiles? externalFiles = null)
    {
        var externalPolicy = externalFiles ?? RevisionExternalFiles.Ask;
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(action);
        var root = snapshot.Root;
        var notePath = snapshot.NotePath;
        if (notePath.StartsWith(".trash/", StringComparison.Ordinal)) throw new NoteOperationException("Restore this note from Trash before changing revisions.");
        var id = snapshot.NoteId;
        if (Notes(root).Any(note => note.Path != notePath && note.StableId == id))
        {
            throw new NoteOperationException("More than one note has this identity. Resolve the duplicate before changing revisions.");
        }
        if (!VaultTransaction.Same(Read(root, notePath), snapshot.NoteBytes) || !VaultTransaction.Same(Read(root, snapshot.IndexPath), snapshot.IndexBytes))
        {
            throw new NoteOperationException("The note or its revisions changed. Reload before trying again.");
        }
        var directory = RevisionTrash.RevisionsFolder + "/" + id;
        if (Read(root, directory + "/pending.json") is not null) throw new NoteOperationException("An interrupted revision needs recovery. Reload revisions first.");

        var note = new AppleNote(notePath, snapshot.Content);
        var value = snapshot.Index.Object;
        var rows = AppleJson.Objects(value["revisions"])!;
        var current = rows.FindIndex(row => row.GetValueOrDefault("id") as string == snapshot.CurrentId);
        var target = rows.FindIndex(row => row.GetValueOrDefault("id") as string == (action.Target ?? snapshot.CurrentId));
        if (target < 0) throw new NoteOperationException("This revision is no longer available.");
        var content = note.Frontmatter.Setting("zerus-id", AppleValue.FromText(id));
        var dependencies = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var copies = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var bindings = new List<(string NotePath, string Reference, string Resolved)>();
        var owned = new HashSet<string>(snapshot.Index.OwnedFiles, StringComparer.Ordinal);
        if (note.Property("zerus-file-kind") == "vault" && IsTrue(note.Frontmatter.Entry("zerus-file-managed")?.Value)
            && note.Property("zerus-file-path") is { } managed && CleanupPaths.Valid(managed))
        {
            owned.Add(managed);
        }
        if (note.Frontmatter.Entry("zerus-attachments")?.Value is { Kind: AppleValueKind.List } listed)
        {
            foreach (var item in listed.Items)
            {
                if (RevisionTrash.Attachment(item) is { } attachment && attachment.GetValueOrDefault("kind") as string == "vault" && attachment.GetValueOrDefault("managed") is true
                    && attachment.GetValueOrDefault("path") is string path && CleanupPaths.Valid(path))
                {
                    owned.Add(path);
                }
            }
        }

        string Freeze(string original)
        {
            var next = original;
            var copied = new Dictionary<string, string>(StringComparer.Ordinal);
            var folder = directory + "/files/" + newId();
            string Copy(string reference, bool metadata = false)
            {
                string source;
                if (metadata)
                {
                    if (!CleanupPaths.Valid(reference)) throw new NoteOperationException("A linked file is outside the vault.");
                    source = reference;
                }
                else if (RelativePath(reference) is { } staged && copies.ContainsKey(staged))
                {
                    source = staged;
                }
                else
                {
                    var location = VaultFiles.ResourceCandidates(reference, notePath, root).FirstOrDefault(File.Exists)
                        ?? throw new NoteOperationException($"Cannot preserve ‘{reference}’. Restore the linked file before creating this revision.");
                    source = CleanupPaths.Relative(root, location) ?? throw new NoteOperationException($"Cannot preserve ‘{reference}’. Restore the linked file before creating this revision.");
                    bindings.Add((notePath, reference, location));
                }
                if (copied.TryGetValue(source, out var existing)) return existing;
                if (!copies.TryGetValue(source, out var bytes))
                {
                    bytes = Read(root, source) ?? throw new NoteOperationException($"Cannot preserve ‘{reference}’. Restore the linked file before creating this revision.");
                    dependencies[source] = bytes;
                }
                var name = LeadingNumbers().Replace(source[(source.LastIndexOf('/') + 1)..], string.Empty);
                var destination = folder + "/" + copied.Count.ToString(CultureInfo.InvariantCulture) + "-" + Clean(name);
                copies[destination] = bytes;
                copied[source] = destination;
                return destination;
            }

            var props = new AppleFrontmatter(next);
            foreach (var key in FileKeys)
            {
                if (props.Entry(key) is { Value: null }) throw new NoteOperationException("The revision uses complex or duplicate file metadata. Its original data is preserved.");
            }
            if (props.Entry("zerus-file-kind")?.Value?.Display is { } kind)
            {
                if (kind == "vault")
                {
                    if (props.Entry("zerus-file-path")?.Value?.Display is not { } path)
                    {
                        throw new NoteOperationException("The linked vault file has no path. Its original data is preserved.");
                    }
                    if (IsTrue(props.Entry("zerus-file-managed")?.Value)) owned.Add(path);
                    next = new AppleFrontmatter(next).Setting("zerus-file-path", AppleValue.FromText(Copy(path, metadata: true)));
                    next = new AppleFrontmatter(next).Setting("zerus-file-managed", null);
                }
                else
                {
                    var name = props.Entry("zerus-file-name")?.Value?.Display ?? "The linked file";
                    switch (externalPolicy)
                    {
                        case RevisionExternalFiles.AskOption:
                            throw new RevisionExternalFileChoiceException(name);
                        case RevisionExternalFiles.KeepOriginalOption:
                            break;
                        case RevisionExternalFiles.CopyOption(var bytes):
                        {
                            var last = name.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
                            var clean = Clean(string.IsNullOrEmpty(last) ? "Document" : last);
                            var destination = folder + "/" + copied.Count.ToString(CultureInfo.InvariantCulture) + "-" + clean;
                            copies[destination] = bytes;
                            copied["external:" + destination] = destination;
                            next = new AppleFrontmatter(next).Setting("zerus-file-kind", AppleValue.FromText("vault"));
                            next = new AppleFrontmatter(next).Setting("zerus-file-location", null);
                            next = new AppleFrontmatter(next).Setting("zerus-file-path", AppleValue.FromText(destination));
                            next = new AppleFrontmatter(next).Setting("zerus-file-managed", null);
                            break;
                        }
                    }
                }
            }
            if (props.Entry("zerus-attachments") is { } entry)
            {
                if (entry.Value is not { Kind: AppleValueKind.List } values) throw new NoteOperationException("The attachment metadata is unsupported. Its original data is preserved.");
                var saved = new List<string>();
                foreach (var row in values.Items)
                {
                    if (RevisionTrash.Attachment(row) is not { } item || item.GetValueOrDefault("kind") as string != "vault" || item.GetValueOrDefault("path") is not string path
                        || item.GetValueOrDefault("id") is not string || item.GetValueOrDefault("name") is not string || item.GetValueOrDefault("managed") is not bool managedFlag)
                    {
                        throw new NoteOperationException("The attachment metadata is unsupported or refers to an external file. Copy external files into the vault before creating a revision.");
                    }
                    if (managedFlag) owned.Add(path);
                    item["path"] = Copy(path, metadata: true);
                    item["managed"] = false;
                    saved.Add(AppleJson.Write(item, pretty: false));
                }
                next = new AppleFrontmatter(next).Setting("zerus-attachments", saved.Count == 0 ? null : AppleValue.FromList(saved));
            }
            var frozen = new AppleNote(notePath, next);
            var body = frozen.Body;
            var edits = new List<(MoveLink Link, string Value)>();
            foreach (var link in MoveMarkdown.Links(body))
            {
                if (link.Kind == MoveLinkKind.Wiki) continue;
                if (SchemePattern().Match(link.Value) is { Success: true } scheme)
                {
                    if (scheme.Value.Equals("file:", StringComparison.OrdinalIgnoreCase) || DrivePattern().IsMatch(link.Value))
                    {
                        throw new NoteOperationException("Copy external files into the vault before creating a revision.");
                    }
                    continue;
                }
                if (link.Value.StartsWith("//", StringComparison.Ordinal) || link.Value.StartsWith('#')) continue;
                var relative = RelativePath(link.Value) ?? throw new NoteOperationException("An attachment link is invalid: " + link.Value);
                if (relative.StartsWith('/')) throw new NoteOperationException("Use a vault-relative attachment link before creating a revision.");
                if (AppleText.PathExtension(relative).ToLowerInvariant() is "md" or "markdown") continue;
                if (relative.Length == 0) continue;
                edits.Add((link, NoteMoves.EncodedPath(Copy(link.Value), link.Value)));
            }
            return frozen.ReplacingBody(MoveMarkdown.Replacing(body, edits));
        }

        var timestamp = HistoryText.Timestamp(now());
        switch (action.Kind)
        {
            case RevisionActionKind.Create:
            case RevisionActionKind.Promote:
            {
                if (rows[target].ContainsKey("deletedAt")) throw new NoteOperationException("Restore this revision from Trash first.");
                rows[current]["content"] = Freeze(content);
                var source = action.Target is null ? current : target;
                content = Freeze(HistoryRevisions.Content((string)rows[source]["content"]!, new AppleNote(notePath, content)));
                var newRevision = newId();
                rows.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = newRevision, ["number"] = Number(snapshot.Index.NextNumber), ["createdAt"] = timestamp, ["content"] = content,
                });
                value["nextNumber"] = Number(snapshot.Index.NextNumber + 1);
                value["currentId"] = newRevision;
                break;
            }
            case RevisionActionKind.Trash:
            {
                if (rows[target].ContainsKey("deletedAt")) throw new NoteOperationException("This revision is already in Trash.");
                var remaining = Enumerable.Range(0, rows.Count).Where(index => index != target && !rows[index].ContainsKey("deletedAt")).ToList();
                if (remaining.Count == 0) throw new NoteOperationException("This is the only revision. Move the whole note to Trash instead.");
                var latest = remaining.MaxBy(index => NumberOf(rows[index]));
                if (target == current)
                {
                    rows[current]["content"] = Freeze(content);
                    content = Freeze(HistoryRevisions.Content((string)rows[latest]["content"]!, new AppleNote(notePath, content)));
                    value["currentId"] = rows[latest]["id"];
                }
                rows[target]["deletedAt"] = timestamp;
                break;
            }
            default:
                if (!rows[target].ContainsKey("deletedAt")) throw new NoteOperationException("This revision is not in Trash.");
                rows[target].Remove("deletedAt");
                break;
        }
        var token = newId();
        content = new AppleFrontmatter(content).Setting(TokenKey, AppleValue.FromText(token));
        value["commitToken"] = token;
        value["revisions"] = rows.Cast<object?>().ToList();
        value["ownedFiles"] = owned.Order(RecordJson.Swift).Cast<object?>().ToList();
        var nextIndex = Encoding.UTF8.GetBytes(AppleJson.Write(value, pretty: false));
        RevisionIndex.Parse(nextIndex, id);
        // Frozen files are published before either live pointer refers to
        // them; the journal still owns the whole batch.
        var changes = new List<FileChange>();
        changes.AddRange(copies.OrderBy(pair => pair.Key, RecordJson.Swift).Select(pair => new FileChange(pair.Key, null, pair.Value)));
        changes.AddRange(dependencies.OrderBy(pair => pair.Key, RecordJson.Swift).Select(pair => new FileChange(pair.Key, pair.Value, pair.Value)));
        changes.Add(new FileChange(notePath, snapshot.NoteBytes, Encoding.UTF8.GetBytes(content)));
        changes.Add(new FileChange(snapshot.IndexPath, snapshot.IndexBytes, nextIndex));
        changes.Add(new FileChange(directory + "/pending.json", null, null));
        return new RevisionPlan(snapshot, action, changes, nextIndex, content, bindings);
    }

    /// <summary><c>applyRevision</c>: refuses a duplicate identity or a linked
    /// file that now resolves elsewhere; the journal checks every before-byte.</summary>
    public static void Apply(string root, RevisionPlan plan) => Run(() =>
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!CleanupPaths.SameRoot(plan.Snapshot.Root, root)) throw new NoteOperationException("The vault changed. Reopen revisions.");
        var id = plan.Snapshot.NoteId;
        if (Notes(root).Any(note => note.Path != plan.Snapshot.NotePath && note.StableId == id))
        {
            throw new NoteOperationException("Another note now has this revision identity. Resolve the duplicate before continuing.");
        }
        // applyTransaction records the note's automatic history in the same journal.
        VaultTransaction.ApplyRecordingHistory(root, plan.Changes, () =>
        {
            foreach (var (notePath, reference, resolved) in plan.Bindings)
            {
                if (!string.Equals(VaultFiles.ResourceCandidates(reference, notePath, root).FirstOrDefault(File.Exists), resolved, StringComparison.OrdinalIgnoreCase))
                {
                    throw new NoteOperationException("A linked file changed while this revision was being reviewed. Reload the revision before saving.");
                }
            }
        });
        return 0;
    });

    /// <summary><c>recoverWebRevision</c>: finishes or rolls back an
    /// interrupted web commit by the live note. True when it changed files.</summary>
    internal static bool RecoverWebRevision(string root, AppleNote note, string noteId)
    {
        var directory = RevisionTrash.RevisionsFolder + "/" + noteId;
        var pendingPath = directory + "/pending.json";
        var indexPath = directory + "/index.json";
        if (Read(root, pendingPath) is not { } pendingBytes) return false;
        static NoteOperationException Unsupported() => new("An unsupported interrupted revision was preserved. Resolve its pending.json before changing revisions.");
        Dictionary<string, object?>? pending;
        try
        {
            pending = AppleJson.Parse(pendingBytes) as Dictionary<string, object?>;
        }
        catch (JsonException)
        {
            throw Unsupported();
        }
        if (pending is null || pending.GetValueOrDefault("token") is not string { Length: > 0 } token
            || pending.GetValueOrDefault("before") is not string before || pending.GetValueOrDefault("after") is not string after
            || pending.GetValueOrDefault("previous") is not Dictionary<string, object?> previous || pending.GetValueOrDefault("next") is not Dictionary<string, object?> next)
        {
            throw Unsupported();
        }
        var previousBytes = Encoding.UTF8.GetBytes(AppleJson.Write(previous, pretty: false));
        var nextBytes = Encoding.UTF8.GetBytes(AppleJson.Write(next, pretty: false));
        RevisionIndex.Parse(previousBytes, noteId);
        var nextIndex = RevisionIndex.Parse(nextBytes, noteId);
        if (nextIndex.Object.GetValueOrDefault("commitToken") as string != token || new AppleNote(note.Path, after).Property(TokenKey) != token)
        {
            throw new NoteOperationException("The interrupted revision has mismatched commit identities. Its original files are preserved.");
        }
        byte[] intended;
        if (note.Property(TokenKey) == token) intended = nextBytes;
        else if (note.Content == before) intended = previousBytes;
        else throw new NoteOperationException("An interrupted revision conflicts with an outside edit. The note, index and pending record are kept unchanged.");
        var noteBytes = Read(root, note.Path);
        VaultTransaction.Apply(root,
        [
            new FileChange(note.Path, noteBytes, noteBytes),
            new FileChange(indexPath, Read(root, indexPath), intended),
            new FileChange(pendingPath, pendingBytes, null),
        ]);
        return true;
    }

    private static string NewId() => Guid.NewGuid().ToString("D");

    private static AppleJsonNumber Number(int value) => new(value.ToString(CultureInfo.InvariantCulture));

    private static int NumberOf(Dictionary<string, object?> row) =>
        row.GetValueOrDefault("number") is AppleJsonNumber number && int.TryParse(number.Raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;

    private static bool IsTrue(AppleValue? value) => value is { Kind: AppleValueKind.Checkbox, Text: "true" };

    /// <summary><c>URL.relativePath</c>: the percent-decoded path without
    /// query or fragment; null when it can't be decoded.</summary>
    private static string? RelativePath(string reference)
    {
        var cut = reference.IndexOfAny(['?', '#']);
        try
        {
            return Uri.UnescapeDataString(cut >= 0 ? reference[..cut] : reference);
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    /// <summary>Replaces each code point outside <c>[a-zA-Z0-9._-]</c> with
    /// <c>_</c> (an ICU regex over code points).</summary>
    private static string Clean(string name)
    {
        var builder = new StringBuilder(name.Length);
        foreach (var rune in name.EnumerateRunes())
        {
            builder.Append(rune.IsAscii && (char.IsAsciiLetterOrDigit((char)rune.Value) || rune.Value is '.' or '_' or '-') ? (char)rune.Value : '_');
        }
        return builder.ToString();
    }

    private static byte[]? Read(string root, string path)
    {
        var full = VaultTransaction.Full(root, path);
        return File.Exists(full) ? File.ReadAllBytes(full) : null;
    }

    private static List<AppleNote> Notes(string root) => CleanupNotes.Scan(root).Notes;

    private static T Run<T>(Func<T> work)
    {
        try
        {
            return work();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new NoteOperationException(error.Message);
        }
    }

    [GeneratedRegex(@"^(?:\d+-)+")]
    private static partial Regex LeadingNumbers();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.\-]*:")]
    private static partial Regex SchemePattern();

    [GeneratedRegex(@"^[A-Za-z]:[\\/]")]
    private static partial Regex DrivePattern();
}
