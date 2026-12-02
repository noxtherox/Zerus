using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Zerus.Core;

/// <summary>A reviewed folder rename or move (<c>NativeFolderRenamePlan</c>).
/// <see cref="UpdatedNotes"/> are the notes' resulting paths whose text or
/// location changes; <see cref="RewrittenLinks"/> counts rewritten links.</summary>
public sealed class FolderRenamePlan
{
    internal FolderRenamePlan(string source, string destination, FolderTree tree, IReadOnlyList<FileChange> changes,
        IReadOnlyList<(string NotePath, string Reference, string Resolved)> bindings, SortedSet<string> notePaths,
        IReadOnlyList<string> updatedNotes, int rewrittenLinks)
    {
        Source = source;
        Destination = destination;
        Tree = tree;
        Changes = changes;
        Bindings = bindings;
        NotePaths = notePaths;
        UpdatedNotes = updatedNotes;
        RewrittenLinks = rewrittenLinks;
    }

    public string Source { get; }
    public string Destination { get; }
    public FolderTree Tree { get; }
    public IReadOnlyList<string> UpdatedNotes { get; }
    public int RewrittenLinks { get; }

    /// <summary>Vault files the rename rewrites (notes, settings, the receipt).</summary>
    public IReadOnlyList<string> ChangedFiles => Changes.Where(change => change.Writes).Select(change => change.Path).ToList();

    internal IReadOnlyList<FileChange> Changes { get; }
    internal IReadOnlyList<(string NotePath, string Reference, string Resolved)> Bindings { get; }
    internal SortedSet<string> NotePaths { get; }

    /// <summary><c>NativeFolderRenamePlan.notePath</c>: a note's path after the rename.</summary>
    public string NotePath(string path) => FolderOperations.RenamedNotePath(path, Source, Destination);
}

public static partial class FolderOperations
{
    private static readonly string[] MetadataFiles = [".zerus/properties.json", ".zerus/type-icons.json", ".zerus/views.json", ".zerus/saved-views.json"];

    internal static string RenamedNotePath(string path, string source, string destination) =>
        Remap(Remap(path, source, destination), ".trash/" + source, ".trash/" + destination);

    /// <summary>
    /// Port of <c>prepareFolderRename</c>. Every note moved with the folder
    /// (including its Trash notes in <c>.trash/&lt;folder&gt;</c>) gets a stable
    /// <c>zerus-id</c>; links and relation values naming them become
    /// <c>zerus:</c> references; relative links in moved notes and to moved
    /// files are rebased; vault file notes and attachments follow; folder keys
    /// in <c>.zerus/*.json</c>, task supporting-note links and the default note
    /// folder are re-keyed. Nothing is written until <see cref="ApplyRename"/>.
    /// </summary>
    public static FolderRenamePlan PrepareRename(string root, string source, string destination) =>
        PrepareRename(root, source, destination, () => Guid.NewGuid().ToString("D"), Guid.NewGuid());

    internal static FolderRenamePlan PrepareRename(string root, string source, string input, Func<string> newId, Guid receiptId)
    {
        Recover(root);
        if (Clean(source) != source || !ExactFolder(root, source))
        {
            throw new NoteOperationException("The vault changed. Reopen Rename folder.");
        }
        var destination = CleanForWindows(input);
        if (SameIgnoringCase(source, destination) || destination.ToLowerInvariant().StartsWith(source.ToLowerInvariant() + "/", StringComparison.Ordinal))
        {
            throw new NoteOperationException("Choose a different folder name or parent, outside this folder’s own subtree. Case-only changes keep the existing spelling.");
        }
        if (VaultTransaction.Exists(Location(root, destination)))
        {
            throw new NoteOperationException("A file or folder already exists at the destination. Choose another name.");
        }
        var tree = Inspect(root, source);
        var notePaths = NotePaths(root);
        var notes = Notes(root, notePaths);
        var schema = Schema(root);
        string Next(string path) => RenamedNotePath(path, source, destination);

        var content = notes.ToDictionary(note => note.Path, note => note.Content, StringComparer.Ordinal);
        var stable = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var note in notes.Where(note => Next(note.Path) != note.Path))
        {
            AppleSchema.ValidateOwner(AppleText.Folder(Next(note.Trashed ? note.Path[7..] : note.Path)));
            var (updated, id) = NoteMoves.StableReference(note, notes, newId);
            content[note.Path] = updated.Content;
            stable[note.Path] = id;
        }

        // Upgrade incoming legacy relation values before their paths change.
        foreach (var original in notes)
        {
            var text = content[original.Path];
            List<AppleDefinition> definitions;
            try
            {
                definitions = AppleSchema.CheckedEffective(original.Path, schema);
            }
            catch (NoteOperationException)
            {
                definitions = [];
            }
            foreach (var definition in definitions.Where(definition => definition.IsRelation))
            {
                if (new AppleFrontmatter(text).Entry(definition.Name) is null)
                {
                    continue;
                }
                var references = AppleSchema.Values(original, definition.Name);
                var values = references.ToList();
                for (var index = 0; index < references.Count; index++)
                {
                    var matches = AppleSchema.Matches(references[index], notes);
                    if (!matches.Any(match => stable.ContainsKey(match.Path)))
                    {
                        continue;
                    }
                    if (matches.Count != 1)
                    {
                        throw new NoteOperationException($"{original.Path} has an ambiguous relation into this folder. Resolve it before renaming.");
                    }
                    values[index] = "zerus:" + stable[matches[0].Path];
                }
                if (!values.SequenceEqual(references, StringComparer.Ordinal))
                {
                    var list = new AppleFrontmatter(text).Entry(definition.Name)?.Value?.Kind == AppleValueKind.List;
                    text = new AppleFrontmatter(text).Setting(definition.Name, list ? AppleValue.FromList(values) : AppleValue.FromText(values.FirstOrDefault() ?? string.Empty));
                }
            }
            content[original.Path] = text;
        }

        var bindings = new List<(string, string, string)>();
        var rewrites = 0;
        var movedNotePaths = notes.Where(note => Next(note.Path) != note.Path).ToDictionary(note => note.Path, note => Next(note.Path), StringComparer.Ordinal);
        var futureFiles = new HashSet<string>(tree.Files.Keys.Select(file => destination + "/" + file).Concat(movedNotePaths.Values), StringComparer.Ordinal);
        bool FutureExists(string file) =>
            futureFiles.Contains(file)
            || (!file.StartsWith(source + "/", StringComparison.Ordinal) && !movedNotePaths.ContainsKey(file) && VaultTransaction.Exists(VaultTransaction.Full(root, file)));
        foreach (var original in notes)
        {
            var document = new AppleNote(original.Path, content[original.Path]);
            var nextPath = Next(original.Path);
            var moved = nextPath != original.Path;
            var body = original.Body;
            var edits = new List<(MoveLink, string)>();
            foreach (var link in MoveMarkdown.Links(body))
            {
                var reference = link.Kind switch
                {
                    MoveLinkKind.Wiki => AppleReference.FromWikilink(link.Value),
                    MoveLinkKind.Destination => AppleReference.FromUrl(link.Value),
                    _ => null,
                };
                if (reference is not null)
                {
                    if (reference.Target.StartsWith("zerus:", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    var matches = reference.Targets(notes);
                    if (!matches.Any(match => stable.ContainsKey(match.Path)))
                    {
                        continue;
                    }
                    if (link.Uncertain)
                    {
                        throw Unsure(original, body, link);
                    }
                    if (matches.Count != 1)
                    {
                        throw new NoteOperationException($"{original.Path} contains an ambiguous note link into this folder. Resolve it before renaming.");
                    }
                    var target = "zerus:" + stable[matches[0].Path] + (reference.Heading(matches[0]) is { } heading ? "#" + heading : string.Empty);
                    edits.Add(link.Kind == MoveLinkKind.Wiki
                        ? (link, "[[" + target + "|" + reference.Label + "]]")
                        : (link, new AppleReference(target, reference.Label, true).FragmentDestination(reference.Label)));
                    continue;
                }
                if (link.Kind == MoveLinkKind.Wiki || SchemePattern().IsMatch(link.Value))
                {
                    continue;
                }
                var cut = link.Value.IndexOfAny(['?', '#']);
                var decoded = AppleText.PercentDecode(cut < 0 ? link.Value : link.Value[..cut]) ?? string.Empty;
                if (decoded.Length == 0 || decoded.StartsWith('/'))
                {
                    continue;
                }
                if (Resolve(root, link.Value, original.Path) is not { } resolved)
                {
                    if (moved)
                    {
                        throw link.Uncertain
                            ? Unsure(original, body, link)
                            : new NoteOperationException($"{original.Path} links to unavailable file ‘{link.Value}’. Reconnect it or update the link before renaming this folder.");
                    }
                    continue;
                }
                var previous = resolved.Relative;
                var next = movedNotePaths.TryGetValue(previous, out var movedTo) ? movedTo : Remap(previous, source, destination);
                if (!moved && previous == next)
                {
                    continue;
                }
                bindings.Add((original.Path, link.Value, resolved.Full));
                var untouched = VaultFiles.ResourceCandidates(link.Value, nextPath, root).Select(candidate => Relative(root, candidate)).FirstOrDefault(FutureExists);
                if (untouched != next)
                {
                    if (link.Uncertain)
                    {
                        throw Unsure(original, body, link);
                    }
                    edits.Add((link, NoteMoves.EncodedPath(NoteMoves.RelativePath(next, nextPath), link.Value)));
                }
            }
            var text = edits.Count > 0 ? document.ReplacingBody(MoveMarkdown.Replacing(body, edits)) : document.Content;
            rewrites += edits.Count;
            if (VaultFileHubPath(text) is { } hubPath)
            {
                var next = Remap(hubPath, source, destination);
                if (next != hubPath)
                {
                    text = new AppleFrontmatter(text).Setting("zerus-file-path", AppleValue.FromText(next));
                }
            }
            if (new AppleFrontmatter(text).Entry("zerus-attachments")?.Value is { Kind: AppleValueKind.List } rows)
            {
                var updated = rows.Items.ToList();
                for (var index = 0; index < updated.Count; index++)
                {
                    if (AttachmentObject(updated[index]) is not { } row
                        || row.GetValueOrDefault("kind") is not "vault" || row.GetValueOrDefault("path") is not string attached)
                    {
                        continue;
                    }
                    var next = Remap(attached, source, destination);
                    if (next != attached)
                    {
                        row["path"] = next;
                        updated[index] = Writable(() => AppleJson.Write(row, pretty: false), "a note’s attachment list");
                    }
                }
                if (!updated.SequenceEqual(rows.Items, StringComparer.Ordinal))
                {
                    text = new AppleFrontmatter(text).Setting("zerus-attachments", AppleValue.FromList(updated));
                }
            }
            content[original.Path] = text;
        }

        var changes = new List<FileChange>();
        var updatedNotes = new List<string>();
        foreach (var original in notes)
        {
            var next = content[original.Path];
            var nextPath = Next(original.Path);
            var before = NoteEdit.Utf8.GetBytes(original.Content);
            if (next != original.Content || nextPath != original.Path)
            {
                updatedNotes.Add(nextPath);
            }
            if (original.Trashed && nextPath != original.Path)
            {
                if (VaultTransaction.Exists(VaultTransaction.Full(root, nextPath)))
                {
                    throw new NoteOperationException($"A deleted note already exists at {nextPath}. Resolve that collision before renaming.");
                }
                changes.Add(new FileChange(nextPath, null, NoteEdit.Utf8.GetBytes(next)));
                changes.Add(new FileChange(original.Path, before, null));
            }
            else
            {
                changes.Add(new FileChange(original.Path, before, NoteEdit.Utf8.GetBytes(next)));
            }
        }
        if (changes.Any(change => change.Writes && (change.Path.StartsWith(".zerus/links/", StringComparison.Ordinal) || change.Path.StartsWith(".trash/.zerus/links/", StringComparison.Ordinal))))
        {
            throw new NoteOperationException("This rename would update a saved link, and Zerus on Windows can’t update the saved-link index yet. " + Elsewhere);
        }
        foreach (var path in MetadataFiles)
        {
            var before = Read(root, path);
            var after = before is null ? null : new FolderMetadata(before).Renaming(source, destination, relations: path == MetadataFiles[0]);
            changes.Add(new FileChange(path, before, after));
        }
        changes.Add(TaskChange(root, stable));
        var defaults = Read(root, NoteOperations.NoteDefaultsPath);
        if (StoredDefaultFolder(defaults) is { } stored && (stored == source || stored.StartsWith(source + "/", StringComparison.Ordinal)))
        {
            changes.Add(new FileChange(NoteOperations.NoteDefaultsPath, defaults, UpdatedDefaults(defaults, Remap(stored, source, destination))));
        }

        var files = new Dictionary<string, string>(tree.Files, StringComparer.Ordinal);
        foreach (var change in changes.Where(change => change.Path.StartsWith(source + "/", StringComparison.Ordinal) && change.After is not null))
        {
            files[change.Path[(source.Length + 1)..]] = Hex(change.After!);
        }
        var receipt = RenameReceipt(source, destination, new FolderTree(files, tree.Directories));
        changes.Add(new FileChange(RenameReceipts + "/" + Lower(receiptId) + ".json", null, receipt));
        updatedNotes.Sort(RecordJson.Swift);
        return new FolderRenamePlan(source, destination, tree, changes, bindings, notePaths, updatedNotes, rewrites);
    }

    /// <summary>
    /// <c>applyFolderRename</c>: checks that the folder, the destination, every
    /// rebased link target and the note inventory are unchanged, then writes
    /// the notes, settings and receipt as one journaled transaction and moves
    /// the folder (<see cref="Recover"/> finishes the move after an
    /// interruption, on Windows or on a Mac or iPhone). Afterwards, like the
    /// Apple apps, a default note folder that was only implied (Inbox/Notes)
    /// and is renamed is written to <c>.zerus/note-defaults.json</c>.
    /// </summary>
    public static void ApplyRename(string root, FolderRenamePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var effective = NoteOperations.DefaultNoteFolder(root);
        VaultTransaction.Apply(root, plan.Changes, () =>
        {
            if (!Inspect(root, plan.Source).Same(plan.Tree) || VaultTransaction.Exists(VaultTransaction.Full(root, plan.Destination)))
            {
                throw new NoteOperationException("The folder or destination changed since review. No files were changed; reload Rename folder.");
            }
            foreach (var (notePath, reference, resolved) in plan.Bindings)
            {
                if (Resolve(root, reference, notePath)?.Full != resolved)
                {
                    throw new NoteOperationException("A linked file changed since review. No files were changed; reload Rename folder.");
                }
            }
            if (!NotePaths(root).SetEquals(plan.NotePaths))
            {
                throw new NoteOperationException("Notes changed since review. No files were changed; reload Rename folder.");
            }
        });
        Recover(root);
        if (effective == plan.Source || effective.StartsWith(plan.Source + "/", StringComparison.Ordinal))
        {
            SetDefaultFolder(root, Remap(effective, plan.Source, plan.Destination));
        }
    }

    /// <summary><c>finishFolderRenames</c>: moves each receipt's folder when
    /// its files still match the receipt, then removes the receipt.</summary>
    private static List<(string, string)> FinishRenames(string root)
    {
        var finished = new List<(string, string)>();
        var directory = VaultTransaction.Full(root, RenameReceipts);
        if (!Directory.Exists(directory))
        {
            return finished;
        }
        foreach (var file in Directory.EnumerateFiles(directory).Where(file => Path.GetExtension(file) == ".json").Order(StringComparer.Ordinal))
        {
            var bytes = File.ReadAllBytes(file);
            var (source, destination, tree) = ParseRenameReceipt(bytes);
            var from = Location(root, source);
            var to = Location(root, destination);
            var sourceExists = VaultTransaction.Exists(from);
            var destinationExists = VaultTransaction.Exists(to);
            if (sourceExists && !destinationExists)
            {
                if (!Inspect(root, source).Same(tree))
                {
                    throw new NoteOperationException("The confirmed folder rename is waiting because its original files changed. Your files and rename record are kept. Restore the reviewed files in File Explorer, then reopen this vault to finish.");
                }
                if (!VaultTransaction.Same(File.ReadAllBytes(file), bytes))
                {
                    throw new NoteOperationException("The pending folder rename changed. Reopen the vault to retry.");
                }
                Move(from, to);
            }
            else if (!sourceExists && destinationExists)
            {
                if (!Inspect(root, destination).Same(tree))
                {
                    throw new NoteOperationException("The renamed folder changed before its rename record was cleared. Both the folder and record are preserved for recovery.");
                }
            }
            else
            {
                throw new NoteOperationException("The confirmed folder rename is waiting for its original or destination folder. Keep both locations in File Explorer and reopen this vault to retry; the rename record is preserved.");
            }
            File.Delete(file);
            finished.Add((source, destination));
        }
        return finished;
    }

    // ---- Receipt (NativeFolderRenameReceipt) ----

    /// <summary>Swift <c>JSONEncoder().encode(NativeFolderRenameReceipt)</c>:
    /// declaration order, escaped slashes. File keys are in Swift string
    /// order (Apple's own order there varies; it only decodes them).</summary>
    internal static byte[] RenameReceipt(string source, string destination, FolderTree tree) =>
        Encoding.UTF8.GetBytes("{\"version\":1,\"source\":" + RecordJson.String(source) + ",\"destination\":" + RecordJson.String(destination)
            + ",\"tree\":" + TreeJson(tree, sorted: false) + "}");

    internal static string TreeJson(FolderTree tree, bool sorted)
    {
        var files = string.Join(',', tree.Files.Keys.Order(RecordJson.Swift).Select(key => RecordJson.String(key) + ":" + RecordJson.String(tree.Files[key])));
        var directories = string.Join(',', tree.Directories.Select(directory => RecordJson.String(directory)));
        return sorted
            ? "{\"directories\":[" + directories + "],\"files\":{" + files + "}}"
            : "{\"files\":{" + files + "},\"directories\":[" + directories + "]}";
    }

    internal static FolderTree ParseTree(JsonElement element)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in element.GetProperty("files").EnumerateObject())
        {
            if (!files.TryAdd(property.Name, property.Value.GetString()!))
            {
                throw new FormatException("duplicate file");
            }
        }
        return new FolderTree(files, element.GetProperty("directories").EnumerateArray().Select(item => item.GetString()!).ToList());
    }

    private static (string Source, string Destination, FolderTree Tree) ParseRenameReceipt(byte[] bytes)
    {
        var unsupported = new NoteOperationException("An unsupported folder-rename record is preserved. Reconnect the original vault before continuing.");
        try
        {
            using var document = JsonDocument.Parse(bytes);
            var value = document.RootElement;
            var version = value.GetProperty("version").GetInt32();
            var source = value.GetProperty("source").GetString()!;
            var destination = value.GetProperty("destination").GetString()!;
            var tree = ParseTree(value.GetProperty("tree"));
            if (version != 1 || Clean(source) != source || Clean(destination) != destination || SameIgnoringCase(source, destination)
                || destination.ToLowerInvariant().StartsWith(source.ToLowerInvariant() + "/", StringComparison.Ordinal)
                || !tree.Directories.Contains(string.Empty) || !tree.Files.Values.All(hash => HashPattern().IsMatch(hash)))
            {
                throw unsupported;
            }
            return (source, destination, tree);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or NoteOperationException)
        {
            throw unsupported;
        }
    }

    // ---- Helpers ----

    private static Dictionary<string, object?>? Schema(string root)
    {
        if (Read(root, MetadataFiles[0]) is not { } bytes)
        {
            return null;
        }
        try
        {
            return AppleJson.Parse(bytes) as Dictionary<string, object?> ?? throw new NoteOperationException("The property definitions are not a JSON object.");
        }
        catch (JsonException)
        {
            throw new NoteOperationException("The property definitions are not a valid JSON object.");
        }
    }

    private static FileChange TaskChange(string root, Dictionary<string, string> stable)
    {
        const string path = ".zerus/tasks.json";
        var before = Read(root, path);
        if (before is null)
        {
            return new FileChange(path, null, null);
        }
        const string unsupported = "The tasks file uses an unsupported format. Its bytes are preserved; resolve it before renaming.";
        object? raw;
        try
        {
            raw = AppleJson.Parse(before);
        }
        catch (JsonException)
        {
            throw new NoteOperationException(unsupported);
        }
        var map = raw as Dictionary<string, object?>;
        var rowsValue = map is not null ? map.GetValueOrDefault("tasks") ?? raw : raw;
        if (rowsValue is not List<object?> rows || rows.Any(row => row is not Dictionary<string, object?>))
        {
            throw new NoteOperationException(unsupported);
        }
        var changed = false;
        foreach (var row in rows.Cast<Dictionary<string, object?>>())
        {
            if (!row.TryGetValue("linkedNoteIds", out var value))
            {
                continue;
            }
            if (value is not List<object?> links || links.Any(link => link is not string))
            {
                throw new NoteOperationException("A task has unsupported supporting-note links. Resolve it before renaming.");
            }
            for (var index = 0; index < links.Count; index++)
            {
                if (stable.TryGetValue((string)links[index]!, out var id))
                {
                    links[index] = id;
                    changed = true;
                }
            }
        }
        return new FileChange(path, before, changed ? Encoding.UTF8.GetBytes(Writable(() => AppleJson.Write(raw, pretty: false), "the tasks file")) : before);
    }

    /// <summary><c>NativeFileHub(note)</c> of kind <c>vault</c>: its path.</summary>
    private static string? VaultFileHubPath(string content)
    {
        var fields = new AppleFrontmatter(content);
        string? Text(string key) =>
            fields.Entry(key)?.Value is { Kind: AppleValueKind.Text } value && AppleText.TrimWhitespaceAndNewlines(value.Text) is { Length: > 0 } trimmed ? trimmed : null;
        if (Text("zerus-file-id") is null || Text("zerus-file-name") is null || Text("zerus-file-kind") is not "vault")
        {
            return null;
        }
        return Text("zerus-file-path") is { } raw ? HubRelative(raw) : null;
    }

    /// <summary><c>NativeFileHub.relative</c>.</summary>
    private static string? HubRelative(string value)
    {
        value = value.Replace('\\', '/');
        if (value.StartsWith("./", StringComparison.Ordinal))
        {
            value = value[2..];
        }
        if (value.Length == 0 || value.StartsWith('/') || DrivePattern().IsMatch(value)
            || value.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)
            || value.Split('/').Any(part => part is "" or "." or ".."))
        {
            return null;
        }
        return value;
    }

    private static Dictionary<string, object?>? AttachmentObject(string row)
    {
        try
        {
            using (JsonDocument.Parse(row))
            {
            }
        }
        catch (JsonException)
        {
            return null;
        }
        try
        {
            return AppleJson.Parse(Encoding.UTF8.GetBytes(row)) as Dictionary<string, object?>;
        }
        catch (JsonException)
        {
            throw new NoteOperationException("A note’s attachment entry repeats a field. " + Elsewhere);
        }
    }

    internal static string Writable(Func<string> write, string what)
    {
        try
        {
            return write();
        }
        catch (AppleJsonUnsupportedException reason)
        {
            throw new NoteOperationException($"This change would rewrite {what}, and Zerus on Windows can’t yet write it exactly as Zerus on Mac or iPhone would ({reason.Message}). {Elsewhere}");
        }
    }

    // ---- Default note folder (NativeDefaultNoteFolder) ----

    internal static string? StoredDefaultFolder(byte[]? bytes)
    {
        if (bytes is null)
        {
            return null;
        }
        try
        {
            return AppleJson.Parse(bytes) is Dictionary<string, object?> map && map.GetValueOrDefault("defaultFolder") is string value ? NoteOperations.ValidFolder(value) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary><c>NativeDefaultNoteFolder.updating</c>: keeps unknown keys,
    /// sets <c>version</c> 1, pretty-printed with sorted keys.</summary>
    internal static byte[] UpdatedDefaults(byte[]? bytes, string? folder)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (bytes is not null)
        {
            try
            {
                if (AppleJson.Parse(bytes) is Dictionary<string, object?> decoded)
                {
                    map = decoded;
                }
            }
            catch (JsonException)
            {
                using var check = TryParse(bytes);
                if (check is not null)
                {
                    throw new NoteOperationException("The note defaults file repeats a field. " + Elsewhere);
                }
            }
        }
        map["version"] = new AppleJsonNumber("1");
        if (folder is not null)
        {
            map["defaultFolder"] = NoteOperations.ValidFolder(folder) ?? throw new NoteOperationException("Choose an ordinary folder for new notes.");
        }
        else
        {
            map.Remove("defaultFolder");
        }
        return Encoding.UTF8.GetBytes(Writable(() => AppleJson.Write(map, pretty: true), "the note defaults file"));
    }

    private static JsonDocument? TryParse(byte[] bytes)
    {
        try
        {
            return JsonDocument.Parse(bytes);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary><c>setDefaultNoteFolder</c>, best effort: the folder operation
    /// itself already succeeded, as in the Apple apps.</summary>
    private static void SetDefaultFolder(string root, string? folder)
    {
        try
        {
            var before = Read(root, NoteOperations.NoteDefaultsPath);
            if ((before is null && folder is null) || (folder is not null && StoredDefaultFolder(before) == folder))
            {
                return;
            }
            var after = UpdatedDefaults(before, folder);
            if (!VaultTransaction.Same(before, after))
            {
                VaultTransaction.Apply(root, [new FileChange(NoteOperations.NoteDefaultsPath, before, after)]);
            }
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
        }
    }

    // ---- Links ----

    private static (string Full, string Relative)? Resolve(string root, string reference, string notePath)
    {
        foreach (var candidate in VaultFiles.ResourceCandidates(reference, notePath, root))
        {
            if (VaultTransaction.Exists(candidate))
            {
                return (candidate, Relative(root, candidate));
            }
        }
        return null;
    }

    private static string Relative(string root, string full) =>
        full[(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).Length + 1)..].Replace(Path.DirectorySeparatorChar, '/');

    private static NoteOperationException Unsure(AppleNote note, string body, MoveLink link) =>
        new($"{note.Path} has a link on body line {body.AsSpan(0, link.Start).Count('\n') + 1} whose Markdown Zerus on Windows can’t update safely yet. {Elsewhere}");

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.\-]*:")]
    private static partial Regex SchemePattern();

    [GeneratedRegex("^[A-Za-z]:/")]
    private static partial Regex DrivePattern();
}
