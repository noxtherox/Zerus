using System.Text.Json;
using System.Text.RegularExpressions;

namespace Zerus.Core;

/// <summary>One file in a <see cref="MovePlan"/>. <see cref="Before"/> null
/// creates the file (it must not exist); <see cref="After"/> null deletes it.</summary>
public sealed record VaultFileChange(string Path, string? Before, string? After);

/// <summary>A reviewed note move or rename: every file it writes, with the
/// exact text each must still have when the plan is applied.</summary>
public sealed record MovePlan(string Source, string Destination, IReadOnlyList<VaultFileChange> Changes, IReadOnlyList<string> Summaries);

/// <summary>
/// Moving and renaming notes the way the Apple apps do
/// (<c>VaultFiles.prepareMove</c> in native-ios/Sources/NativeMoveResources.swift
/// and <c>prepareRename</c> in NativeNoteRename.swift): links to the note in
/// every other note become stable <c>zerus:&lt;id&gt;</c> links (adding a
/// <c>zerus-id</c> to the target when it has none), relative destinations in
/// the moved note are rebased when its folder changes, and a rename replaces
/// or inserts the title heading. The written bytes match the Apple apps for
/// every case this port supports (new ids are random UUIDs in both).
/// <para>
/// Anything the port does not reproduce is refused with a
/// <see cref="NoteOperationException"/> instead: relation-property and task
/// maintenance, saved links and other <c>.zerus</c> notes, and links whose
/// treatment depends on swift-markdown parsing details (see
/// <see cref="MoveMarkdown"/>). The Apple apps also record automatic note
/// history, the move journal and the saved-link index in the same
/// transaction; this port writes none of those (history is optional
/// metadata, and the cases that would change the saved-link index are refused).
/// </para>
/// </summary>
public static partial class NoteMoves
{
    private const string Elsewhere = "Use Zerus on Mac or iPhone for this change for now.";

    public static MovePlan PrepareMove(string root, IReadOnlyList<ScannedNote> notes, string source, string destination) =>
        PrepareMove(root, notes, source, destination, NewId);

    internal static MovePlan PrepareMove(string root, IReadOnlyList<ScannedNote> notes, string source, string destination, Func<string> newId)
    {
        var planner = new Planner(root, Snapshot(root, notes), source, destination, renaming: false, newId);
        planner.Run();
        return planner.Plan([]);
    }

    public static MovePlan PrepareRename(string root, IReadOnlyList<ScannedNote> notes, string source, string title, bool renameFile = true) =>
        PrepareRename(root, notes, source, title, renameFile, NewId);

    internal static MovePlan PrepareRename(string root, IReadOnlyList<ScannedNote> notes, string source, string title, bool renameFile, Func<string> newId)
    {
        var clean = NoteOperations.CleanTitle(title) ?? throw new NoteOperationException("Enter a title on one line, up to 250 characters.");
        var snapshot = Snapshot(root, notes);
        if (snapshot.Find(note => note.Path == source) is not { Trashed: false })
        {
            throw new NoteOperationException("Restore the note before renaming it.");
        }
        RefuseManaged(source);
        var destination = source;
        if (renameFile)
        {
            var name = NoteOperations.SuggestedFileName(clean, source);
            var parent = AppleText.Folder(source);
            destination = parent.Length == 0 ? name : parent + "/" + name;
            // Case-insensitive file systems treat this as the existing file:
            // keep its spelling.
            if (destination.Equals(source, StringComparison.OrdinalIgnoreCase))
            {
                destination = source;
            }
        }
        var planner = new Planner(root, snapshot, source, destination, renaming: true, newId);
        planner.Run();
        var resulting = snapshot.Where(note => note.Path != source).Append(planner.Notes[destination]).ToList();
        var renamed = StableReference(planner.Notes[destination], resulting, newId).Note;
        planner.Notes[destination] = renamed.WithContent(TitledContent(renamed.Content, clean));
        if (source != destination)
        {
            CheckTasks(root, source);
        }
        return planner.Plan([$"Change the note title to “{clean}”. Existing link labels and local attachment files are kept."]);
    }

    /// <summary>
    /// Applies a plan after checking every <see cref="VaultFileChange.Before"/>
    /// against the disk. The destination is created first, then other notes
    /// are rewritten (each refusing a file that changed since it was read),
    /// and the source is deleted last after checking it again. A failure
    /// part-way can leave a duplicate of the moved note but never loses one.
    /// </summary>
    public static void Apply(string root, MovePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        foreach (var change in plan.Changes)
        {
            var full = Full(root, change.Path);
            if (change.Before is null)
            {
                if (File.Exists(full) || Directory.Exists(full))
                {
                    throw new NoteOperationException(change.Path == plan.Destination ? "A note already exists at the destination." : $"{change.Path} already exists. Prepare the change again.");
                }
            }
            else if (!File.Exists(full) || VaultFiles.ReadText(full) != change.Before)
            {
                throw new NoteOperationException($"{change.Path} changed outside Zerus. No files were changed; prepare the change again.");
            }
        }
        foreach (var change in plan.Changes.Where(change => change.Before is null && change.After is not null))
        {
            var full = Full(root, change.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            using var stream = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(NoteEdit.Utf8.GetBytes(change.After!));
        }
        foreach (var change in plan.Changes.Where(change => change.Before is not null && change.After is not null))
        {
            NoteEdit.AtomicWrite(Full(root, change.Path), change.After!, Metadata.ContentRevision(change.Before!));
        }
        foreach (var change in plan.Changes.Where(change => change.Before is not null && change.After is null))
        {
            var full = Full(root, change.Path);
            if (VaultFiles.ReadText(full) != change.Before)
            {
                throw new NoteOperationException($"{change.Path} changed while it was being moved. Both copies are kept; delete the one you don’t need.");
            }
            File.Delete(full);
        }
    }

    private static string NewId() => Guid.NewGuid().ToString("D");

    // ---- Snapshot (VaultFiles.scan) ----

    /// <summary>The notes the Apple apps would scan: <c>.md</c> files outside
    /// hidden folders (Trash included), plus saved links and file notes in
    /// <c>.zerus/links</c> and <c>.zerus/files</c>, read from disk.</summary>
    private static List<AppleNote> Snapshot(string root, IReadOnlyList<ScannedNote> scanned)
    {
        var notes = new List<AppleNote>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var note in scanned)
        {
            if (AppleVisible(note.Path) && seen.Add(note.Path))
            {
                notes.Add(new AppleNote(note.Path, note.Content));
            }
        }
        foreach (var folder in new[] { ".zerus/links", ".zerus/files", ".trash/.zerus/links", ".trash/.zerus/files" })
        {
            var full = Full(root, folder);
            if (Directory.Exists(full))
            {
                ReadManaged(new DirectoryInfo(full), folder, notes, seen);
            }
        }
        return notes;
    }

    private static bool AppleVisible(string path)
    {
        var parts = path.Split('/');
        return AppleText.PathExtension(path).Equals("md", StringComparison.OrdinalIgnoreCase)
            && parts.Select((part, index) => !part.StartsWith('.') || (index == 0 && part == NoteOperations.TrashFolder && parts.Length > 1)).All(ok => ok);
    }

    private static void ReadManaged(DirectoryInfo directory, string relative, List<AppleNote> notes, HashSet<string> seen)
    {
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            if ((entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.LinkTarget is not null) || entry.Name.StartsWith('.'))
            {
                continue;
            }
            var path = relative + "/" + entry.Name;
            if (entry is DirectoryInfo folder)
            {
                ReadManaged(folder, path, notes, seen);
            }
            else if (AppleText.PathExtension(entry.Name).Equals("md", StringComparison.OrdinalIgnoreCase) && seen.Add(path))
            {
                notes.Add(new AppleNote(path, VaultFiles.ReadText(entry.FullName)));
            }
        }
    }

    // ---- Shared helpers ----

    private static void RefuseManaged(string source)
    {
        if (source.StartsWith(".zerus/", StringComparison.Ordinal))
        {
            throw new NoteOperationException("Saved links and other notes Zerus manages can’t be moved or renamed here yet. " + Elsewhere);
        }
    }

    /// <summary><c>NativeRelationSnapshot.stableReference</c>: the note's
    /// <c>zerus-id</c>, adding one when it has none.</summary>
    private static (AppleNote Note, string Id) StableReference(AppleNote note, IReadOnlyCollection<AppleNote> notes, Func<string> newId)
    {
        if (note.Frontmatter.Entry("zerus-id") is { } entry)
        {
            if (entry.Value is not { Kind: AppleValueKind.Text } value || !StableIdPattern().IsMatch(value.Text))
            {
                throw new NoteOperationException($"{note.Path} has an unsupported note identifier. It was left unchanged.");
            }
            if (notes.Count(candidate => candidate.StableId == value.Text) != 1)
            {
                throw new NoteOperationException($"{note.Path} shares a note identifier with another note. Resolve the duplicate before linking it.");
            }
            return (note, value.Text);
        }
        var id = newId();
        return (note.WithContent(note.Frontmatter.InsertingText("zerus-id", id)), id);
    }

    /// <summary><c>NativeNoteRename.content</c>: replaces the first top-level
    /// level-1 heading with <c># title</c>, or inserts one before the body
    /// when there is none (or an earlier literal "# " line, such as one in a
    /// fenced example, comes before it).</summary>
    internal static string TitledContent(string original, string title)
    {
        var note = new AppleNote(string.Empty, original);
        var header = note.Header;
        var body = note.Body;
        var newline = body.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        if (MoveMarkdown.FirstTitleHeading(body) is var (first, last))
        {
            var lines = MoveMarkdown.Lines(body);
            var start = lines[first].Start;
            var legacy = lines.FindIndex(line => AppleText.HasGraphemePrefix(body[line.Start..line.End], "# "));
            if (legacy < 0 || lines[legacy].Start >= start)
            {
                var end = lines[last].End;
                var whole = body[start..end];
                var ending = whole.EndsWith("\r\n", StringComparison.Ordinal) ? "\r\n" : whole.EndsWith('\n') ? "\n" : string.Empty;
                return header + body[..start] + "# " + title + ending + body[end..];
            }
        }
        return header + "# " + title + newline + newline + body;
    }

    /// <summary>Renames update <c>.zerus/tasks.json</c> supporting-note links
    /// in the Apple apps. This port refuses when any task links the note by
    /// path, and reports a malformed file the same way.</summary>
    private static void CheckTasks(string root, string source)
    {
        var file = Full(root, ".zerus/tasks.json");
        if (!File.Exists(file))
        {
            return;
        }
        const string unsupported = "The tasks file uses an unsupported format. Keep the file name or resolve its format before renaming.";
        JsonDocument json;
        try
        {
            json = JsonDocument.Parse(File.ReadAllBytes(file));
        }
        catch (JsonException)
        {
            throw new NoteOperationException(unsupported);
        }
        using (json)
        {
            var rows = json.RootElement;
            if (rows.ValueKind == JsonValueKind.Object && rows.TryGetProperty("tasks", out var tasks))
            {
                rows = tasks;
            }
            if (rows.ValueKind != JsonValueKind.Array)
            {
                throw new NoteOperationException(unsupported);
            }
            foreach (var row in rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("linkedNoteIds", out var links))
                {
                    continue;
                }
                if (links.ValueKind != JsonValueKind.Array || links.EnumerateArray().Any(link => link.ValueKind != JsonValueKind.String))
                {
                    throw new NoteOperationException("A task has unsupported supporting-note links. Keep the file name or resolve those links first.");
                }
                if (links.EnumerateArray().Any(link => link.GetString() == source))
                {
                    throw new NoteOperationException("A task uses this note as a supporting note, and Zerus on Windows can’t update task links yet. Keep the file name, or " + char.ToLowerInvariant(Elsewhere[0]) + Elsewhere[1..]);
                }
            }
        }
    }

    private static string Full(string root, string relative)
    {
        if (relative.Length == 0 || relative.StartsWith('/') || relative.Contains('\\', StringComparison.Ordinal)
            || relative.Split('/').Any(part => part is "" or "." or ".."))
        {
            throw new NoteOperationException("This path is outside the vault.");
        }
        return Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,128}$")]
    private static partial Regex StableIdPattern();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.\-]*:")]
    private static partial Regex SchemePattern();

    // ---- prepareMove ----

    private sealed class Planner(string root, List<AppleNote> snapshot, string source, string destination, bool renaming, Func<string> newId)
    {
        private int _rewrites;

        public Dictionary<string, AppleNote> Notes { get; } = [];

        public void Run()
        {
            Full(root, destination);
            RefuseManaged(source);
            var original = snapshot.Find(note => note.Path == source);
            if ((source == destination && !renaming) || original is null || original.Trashed
                || destination.StartsWith(".zerus/", StringComparison.Ordinal) || destination.StartsWith(".trash/", StringComparison.Ordinal)
                || !destination.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                throw new NoteOperationException("Choose a regular note and another folder.");
            }
            if (snapshot.Any(note => note.Path != source && note.Path.Equals(destination, StringComparison.OrdinalIgnoreCase)))
            {
                throw new NoteOperationException("A note already exists at the destination.");
            }
            var owner = AppleText.Folder(destination);
            var segments = owner.Split('/');
            if (owner.Length > 0 && (segments.Length > 8 || segments.Any(part => part is "" or "." or ".." or ".zerus" or ".trash" || part.Contains('\\', StringComparison.Ordinal))))
            {
                throw new NoteOperationException("Choose a valid folder for this relation.");
            }
            CheckRelations();
            foreach (var note in snapshot)
            {
                Notes[note.Path] = note;
            }
            Notes.Remove(source);
            Notes[destination] = new AppleNote(destination, original.Content);
            RewriteLinks();
        }

        public MovePlan Plan(IEnumerable<string> summaries)
        {
            var changes = new List<VaultFileChange>();
            if (source != destination)
            {
                changes.Add(new VaultFileChange(destination, null, Notes[destination].Content));
            }
            foreach (var note in snapshot.OrderBy(note => note.Path, StringComparer.Ordinal))
            {
                var after = Notes.TryGetValue(note.Path, out var current) ? current.Content : null;
                if (after != note.Content)
                {
                    changes.Add(new VaultFileChange(note.Path, note.Content, after));
                }
            }
            if (changes.Any(change => change.Path.StartsWith(".zerus/links/", StringComparison.Ordinal)))
            {
                throw new NoteOperationException("This change would update a saved link, and Zerus on Windows can’t update the saved-link index yet. " + Elsewhere);
            }
            var all = new List<string>();
            if (_rewrites > 0)
            {
                all.Add($"Update {_rewrites} note and attachment destinations. Labels, captions and attachment files are preserved.");
            }
            all.AddRange(summaries);
            return new MovePlan(source, destination, changes, all);
        }

        /// <summary>The Apple apps keep relation properties pointing at a
        /// moved note (and reciprocal definitions) in sync. This port refuses
        /// whenever that maintenance could change anything.</summary>
        private void CheckRelations()
        {
            var file = Full(root, ".zerus/properties.json");
            if (!File.Exists(file))
            {
                return;
            }
            var relations = new HashSet<string>(StringComparer.Ordinal);
            JsonDocument json;
            try
            {
                json = JsonDocument.Parse(File.ReadAllBytes(file));
            }
            catch (JsonException)
            {
                throw new NoteOperationException("The property definitions are not a valid JSON object.");
            }
            using (json)
            {
                var schema = json.RootElement;
                if (schema.ValueKind != JsonValueKind.Object)
                {
                    throw new NoteOperationException("The property definitions are not a JSON object.");
                }
                foreach (var owner in Owners(source).Union(Owners(destination)))
                {
                    if (schema.TryGetProperty(owner, out var definitions))
                    {
                        ValidateDefinitions(owner, definitions);
                    }
                }
                foreach (var owned in schema.EnumerateObject())
                {
                    if (owned.Value.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }
                    foreach (var definition in owned.Value.EnumerateArray())
                    {
                        if (definition.ValueKind == JsonValueKind.Object
                            && definition.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "relation"
                            && definition.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                        {
                            relations.Add(name.GetString()!.ToLowerInvariant());
                        }
                    }
                }
            }
            if (relations.Count == 0)
            {
                return;
            }
            var verb = renaming ? "rename" : "move";
            var refusal = $"This note uses relation properties, and Zerus on Windows can’t update them yet. {char.ToUpperInvariant(verb[0])}{verb[1..]} it in Zerus on Mac or iPhone for now.";
            var moved = snapshot.Find(note => note.Path == source)!;
            if (moved.Frontmatter.Entries.Any(entry => relations.Contains(entry.Key.ToLowerInvariant())))
            {
                throw new NoteOperationException(refusal);
            }
            foreach (var note in snapshot)
            {
                if (note.Trashed || note.Path.StartsWith(".zerus/", StringComparison.Ordinal) || note.Path == source)
                {
                    continue;
                }
                foreach (var entry in note.Frontmatter.Entries.Where(entry => relations.Contains(entry.Key.ToLowerInvariant())))
                {
                    var values = entry.Value switch
                    {
                        { Kind: AppleValueKind.Text } text => [text.Text],
                        { Kind: AppleValueKind.List } list => list.Items,
                        _ => (IReadOnlyList<string>)[],
                    };
                    if (values.Where(value => AppleText.TrimWhitespaceAndNewlines(value).Length > 0).Any(ReferencesSource))
                    {
                        throw new NoteOperationException(refusal);
                    }
                }
            }
        }

        private static void ValidateDefinitions(string owner, JsonElement definitions)
        {
            var label = owner.Length == 0 ? "Vault root" : owner;
            if (definitions.ValueKind != JsonValueKind.Array || definitions.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.Object))
            {
                throw new NoteOperationException($"The property definitions for {label} are invalid.");
            }
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var definition in definitions.EnumerateArray())
            {
                if (!definition.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String
                    || !definition.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
                {
                    throw new NoteOperationException("A property definition is missing its name or type.");
                }
                if (type.GetString() == "relation")
                {
                    foreach (var property in definition.EnumerateObject())
                    {
                        var expected = property.Name switch
                        {
                            "relationTypeKey" or "relationPairId" => JsonValueKind.String,
                            "relationMultiple" or "relationHidden" or "relationInverseHidden" => JsonValueKind.True,
                            _ => JsonValueKind.Undefined,
                        };
                        var actual = property.Value.ValueKind == JsonValueKind.False ? JsonValueKind.True : property.Value.ValueKind;
                        if (expected != JsonValueKind.Undefined && actual != expected)
                        {
                            throw new NoteOperationException($"The {name.GetString()} relation has unsupported settings and is preserved without changes.");
                        }
                    }
                }
                if (!names.Add(name.GetString()!.ToLowerInvariant()))
                {
                    throw new NoteOperationException($"{label} has duplicate definitions. Resolve them before changing relations.");
                }
            }
        }

        private static List<string> Owners(string path)
        {
            var logical = path.StartsWith(".trash/", StringComparison.Ordinal) ? path[7..] : path;
            var parts = logical.Split('/', StringSplitOptions.RemoveEmptyEntries).SkipLast(1).Take(8).ToList();
            return parts.Count == 0 ? [string.Empty] : Enumerable.Range(1, parts.Count).Select(count => string.Join('/', parts.Take(count))).ToList();
        }

        /// <summary><c>NativeRelationSnapshot.matches</c> contains the source.</summary>
        private bool ReferencesSource(string reference)
        {
            if (AppleReference.FromWikilink("[[" + reference + "]]") is not { } link)
            {
                return false;
            }
            if (link.Target.StartsWith("zerus:", StringComparison.Ordinal))
            {
                var id = link.Target[6..];
                return snapshot.Any(note => note.Path == source && note.StableId == id);
            }
            var note = snapshot.Find(candidate => candidate.Path == source)!;
            return AppleText.EqualsIgnoringCase(note.Title, link.Target)
                || AppleText.EqualsIgnoringCase(note.Path, link.Target)
                || AppleText.EqualsIgnoringCase(AppleText.DeletingPathExtension(note.Path), link.Target);
        }

        private void RewriteLinks()
        {
            var rebasing = AppleText.Folder(source) != AppleText.Folder(destination);
            foreach (var original in snapshot)
            {
                var path = original.Path == source ? destination : original.Path;
                var moved = original.Path == source;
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
                        var matches = reference.Targets(snapshot);
                        if (!((rebasing && moved) || matches.Any(note => note.Path == source)))
                        {
                            continue;
                        }
                        if (matches.Count > 1)
                        {
                            throw link.Uncertain
                                ? Unsure(original, body, link)
                                : new NoteOperationException($"{original.Path} has an ambiguous note link ‘{reference.Target}’ on body line {Line(body, link)}. Resolve its target before moving.");
                        }
                        if (matches.Count == 0)
                        {
                            continue;
                        }
                        if (link.Uncertain)
                        {
                            throw Unsure(original, body, link);
                        }
                        var target = matches[0];
                        var targetPath = target.Path == source ? destination : target.Path;
                        if (!Notes.TryGetValue(targetPath, out var current))
                        {
                            throw new NoteOperationException("A linked note changed. Reload this move.");
                        }
                        var (updated, id) = StableReference(current, Notes.Values, newId);
                        Notes[targetPath] = updated;
                        var stable = "zerus:" + id + (reference.Heading(target) is { } heading ? "#" + heading : string.Empty);
                        edits.Add(link.Kind == MoveLinkKind.Wiki
                            ? (link, "[[" + stable + "|" + reference.Label + "]]")
                            : (link, new AppleReference(stable, reference.Label, true).FragmentDestination(reference.Label)));
                        continue;
                    }
                    if (link.Kind == MoveLinkKind.Wiki || SchemePattern().IsMatch(link.Value))
                    {
                        continue;
                    }
                    var cut = link.Value.IndexOfAny(['?', '#']);
                    var relative = AppleText.PercentDecode(cut < 0 ? link.Value : link.Value[..cut]) ?? string.Empty;
                    if (relative.Length == 0 || relative.StartsWith('/'))
                    {
                        continue;
                    }
                    // Only Markdown destinations can be incoming links to this note.
                    if (source == destination || !((rebasing && moved) || AppleText.PathExtension(relative).Equals("md", StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }
                    if (Resolve(link.Value, original.Path) is not { } location)
                    {
                        if (moved && rebasing)
                        {
                            throw link.Uncertain
                                ? Unsure(original, body, link)
                                : new NoteOperationException($"The linked file ‘{link.Value}’ is unavailable. Restore it or update its link before moving this note.");
                        }
                        continue;
                    }
                    var oldPath = location.Relative;
                    if (!moved && oldPath != source)
                    {
                        continue;
                    }
                    var targetFile = oldPath == source ? destination : oldPath;
                    // Leave a reference byte-identical when it still resolves
                    // to the same existing file from the new location.
                    if (oldPath != source && Resolve(link.Value, path) is { } after && after.Full == location.Full)
                    {
                        continue;
                    }
                    if (link.Uncertain)
                    {
                        throw Unsure(original, body, link);
                    }
                    edits.Add((link, EncodedPath(RelativePath(targetFile, path), link.Value)));
                }
                if (edits.Count > 0 && Notes.TryGetValue(path, out var note))
                {
                    Notes[path] = note.WithContent(note.ReplacingBody(MoveMarkdown.Replacing(body, edits)));
                    _rewrites += edits.Count;
                }
            }
        }

        private (string Full, string Relative)? Resolve(string reference, string notePath)
        {
            var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            foreach (var candidate in VaultFiles.ResourceCandidates(reference, notePath, root))
            {
                if (File.Exists(candidate) || Directory.Exists(candidate))
                {
                    return (candidate, candidate[(fullRoot.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/'));
                }
            }
            return null;
        }

        private static int Line(string body, MoveLink link) => body.AsSpan(0, link.Start).Count('\n') + 1;

        private static NoteOperationException Unsure(AppleNote note, string body, MoveLink link) =>
            new($"{note.Path} has a link on body line {Line(body, link)} whose Markdown Zerus on Windows can’t update safely yet. {Elsewhere}");
    }

    /// <summary><c>VaultFiles.relativePath</c>: always explicitly relative
    /// ("./" or "../"), which bypasses the root-first rule for <c>assets/</c>.</summary>
    internal static string RelativePath(string target, string notePath)
    {
        var logical = notePath.StartsWith(".trash/", StringComparison.Ordinal) ? notePath[7..] : notePath;
        var basePath = logical.Split('/', StringSplitOptions.RemoveEmptyEntries).SkipLast(1).ToList();
        var parts = target.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var shared = basePath.Zip(parts).TakeWhile(pair => pair.First == pair.Second).Count();
        var relative = string.Join('/', Enumerable.Repeat("..", basePath.Count - shared).Concat(parts.Skip(shared)));
        return relative.StartsWith("../", StringComparison.Ordinal) ? relative : "./" + relative;
    }

    /// <summary><c>MarkdownResources.encodedPath</c>: percent-encodes a path
    /// and keeps the reference's query and fragment.</summary>
    internal static string EncodedPath(string path, string reference)
    {
        var result = AppleText.PercentEncode(path, rune => rune.IsAscii && (char.IsAsciiLetterOrDigit((char)rune.Value) || "/-._~".Contains((char)rune.Value, StringComparison.Ordinal)));
        var hash = reference.IndexOf('#', StringComparison.Ordinal);
        var question = reference.IndexOf('?', StringComparison.Ordinal);
        if (question >= 0 && (hash < 0 || question < hash))
        {
            result += "?" + (hash < 0 ? reference[(question + 1)..] : reference[(question + 1)..hash]);
        }
        if (hash >= 0)
        {
            result += "#" + reference[(hash + 1)..];
        }
        return result;
    }
}
