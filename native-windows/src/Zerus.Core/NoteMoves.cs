using System.Text.RegularExpressions;

namespace Zerus.Core;

/// <summary>One file in a <see cref="MovePlan"/>. <see cref="Before"/> null
/// creates the file (it must not exist); <see cref="After"/> null deletes it.</summary>
public sealed record VaultFileChange(string Path, string? Before, string? After);

/// <summary>A reviewed note move or rename: every file it writes, with the
/// exact text each must still have when the plan is applied.</summary>
public sealed record MovePlan(string Source, string Destination, IReadOnlyList<VaultFileChange> Changes, IReadOnlyList<string> Summaries)
{
    /// <summary>A rename (<see cref="NoteMoves.PrepareRename(string, IReadOnlyList{ScannedNote}, string, string, bool)"/>):
    /// when it also renames the file, its title edit is recorded in the
    /// note's history (<c>prepareRename</c>).</summary>
    internal bool Renaming { get; init; }
}

/// <summary>
/// Moving and renaming notes the way the Apple apps do
/// (<c>VaultFiles.prepareMove</c> in native-ios/Sources/NativeMoveResources.swift
/// and <c>prepareRename</c> in NativeNoteRename.swift): links to the note in
/// every other note become stable <c>zerus:&lt;id&gt;</c> links (adding a
/// <c>zerus-id</c> to the target when it has none), relative destinations in
/// the moved note are rebased when its folder changes, and a rename replaces
/// or inserts the title heading. The written bytes match the Apple apps for
/// every case this port supports (new ids are random UUIDs in both).
/// Relation properties are maintained as <c>NativeRelationMaintenance</c>
/// does (see RelationMaintenance.cs), including <c>.zerus/properties.json</c>,
/// and a file rename updates <c>.zerus/tasks.json</c> supporting-note links.
/// <para>
/// Anything the port does not reproduce is refused with a
/// <see cref="NoteOperationException"/> instead: renaming saved links and
/// other <c>.zerus</c> notes (moving one out of <c>.zerus/links</c> or
/// <c>.zerus/files</c> files it, as on the Apple apps), JSON the port cannot
/// write byte-for-byte like Foundation (see <see cref="AppleJson"/>), and
/// links whose treatment depends on swift-markdown parsing details (see
/// <see cref="MoveMarkdown"/>). Like the Apple <c>includingSavedLinkIndex</c>,
/// a plan that writes a saved link includes <c>.zerus/links.json</c>.
/// <see cref="Apply"/> writes the plan as one journaled transaction and
/// records automatic history for every rewritten note, as the Apple apps do.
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
        return planner.Plan([], []);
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
        // Saved links and file notes keep their managed file name; only the
        // title changes (NativeNoteRename: renameFile && !source.hasPrefix(".zerus/")).
        if (source.StartsWith(".zerus/", StringComparison.Ordinal) && !Managed(source))
        {
            throw new NoteOperationException("Choose a regular note and another folder.");
        }
        var destination = source;
        if (renameFile && !source.StartsWith(".zerus/", StringComparison.Ordinal))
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
        var taskCount = 0;
        var tasks = source != destination ? TaskLinks(root, snapshot, source, renamed.StableId!, out taskCount) : null;
        List<string> summaries = [$"Change the note title to “{clean}”. Existing link labels and local attachment files are kept."];
        if (taskCount > 0)
        {
            summaries.Add($"Keep {taskCount} task supporting-note links connected by stable note identity.");
        }
        return planner.Plan(summaries, tasks is null ? [] : [tasks]) with { Renaming = true };
    }

    /// <summary>
    /// Applies a plan as one journaled <see cref="VaultTransaction"/>
    /// (<c>applyRelationMaintenance</c> → <c>applyTransaction</c> on the Mac):
    /// every <see cref="VaultFileChange.Before"/> is checked against the disk
    /// before anything is written, an interruption is rolled back from
    /// <c>.zerus/native-transactions</c>, and rewritten notes get automatic
    /// history. A moved or renamed note keeps its original creation date
    /// (<c>retainMacMoveCreationDate</c>). Returns warnings about creation
    /// dates that could not be kept; the move itself succeeded.
    /// </summary>
    public static IReadOnlyList<string> Apply(string root, MovePlan plan)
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
        var created = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        foreach (var change in plan.Changes.Where(change => change.Before is not null && Markdown(change.Path)))
        {
            if (VaultTransaction.CreationTime(Full(root, change.Path)) is { } date)
            {
                created[change.Path] = date;
            }
        }
        var changes = plan.Changes.Select(change => new FileChange(change.Path, Bytes(change.Before), Bytes(change.After))).ToList();
        if (plan.Renaming && plan.Source != plan.Destination
            && changes.Find(change => change.Path == plan.Source) is { Before: { } titled }
            && changes.Find(change => change.Path == plan.Destination) is { After: { } renamed })
        {
            // NativeNoteRename: capture the title edit under the existing note
            // identity while the journal moves its file. No intermediate
            // title write escapes.
            var (capture, _) = History.NoteHistory.IncludingAutomaticHistory(root, [new FileChange(plan.Source, titled, renamed)], History.NoteHistory.DesktopSource, History.HistoryOrigin.Id);
            try
            {
                History.NoteHistory.Merge(changes, capture.Where(change => change.Path != plan.Source));
            }
            catch (History.HistoryException)
            {
                throw new NoteOperationException("History dependencies changed. Reload Rename.");
            }
        }
        VaultTransaction.ApplyRecordingHistory(root, changes);
        var warnings = new List<string>();
        foreach (var change in changes.Where(change => change.Before is null && change.After is not null && Markdown(change.Path)))
        {
            var original = change.Path == plan.Destination ? plan.Source : change.Path;
            if (created.TryGetValue(original, out var date) && RetainCreation(root, change.Path, change.After!, date) is { } warning)
            {
                warnings.Add(warning);
            }
        }
        return warnings;
    }

    private static bool Markdown(string path) => path.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

    private static byte[]? Bytes(string? text) => text is null ? null : NoteEdit.Utf8.GetBytes(text);

    /// <summary><c>retainMacMoveCreationDate</c>: gives the moved file its
    /// original creation date unless it changed after the move.</summary>
    private static string? RetainCreation(string root, string path, byte[] expected, DateTime created)
    {
        try
        {
            var full = Full(root, path);
            if (!VaultTransaction.Same(VaultTransaction.Existing(full), expected))
            {
                throw new NoteOperationException("The moved file changed before its original creation date could be restored.");
            }
            File.SetCreationTimeUtc(full, created);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or ArgumentException)
        {
            return "The note moved, but its creation date could not be retained: " + error.Message;
        }
    }

    private static string NewId() => Guid.NewGuid().ToString("D");

    private static string? Text(byte[]? bytes) => bytes is null ? null : NoteEdit.Utf8.GetString(bytes);

    // ---- Snapshot (VaultFiles.scan) ----

    /// <summary>The notes the Apple apps would scan: <c>.md</c> files outside
    /// hidden folders (Trash included), plus saved links and file notes in
    /// <c>.zerus/links</c> and <c>.zerus/files</c>, read from disk.</summary>
    internal static List<AppleNote> Snapshot(string root, IReadOnlyList<ScannedNote> scanned)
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

    private static bool Managed(string source) =>
        source.StartsWith(Links.SavedLinks.Folder + "/", StringComparison.Ordinal) || source.StartsWith(".zerus/files/", StringComparison.Ordinal);

    private static void RefuseManaged(string source)
    {
        if (source.StartsWith(".zerus/", StringComparison.Ordinal))
        {
            throw new NoteOperationException("Saved links and other notes Zerus manages can’t be moved or renamed here yet. " + Elsewhere);
        }
    }

    /// <summary><c>NativeRelationSnapshot.stableReference</c>: the note's
    /// <c>zerus-id</c>, adding one when it has none.</summary>
    internal static (AppleNote Note, string Id) StableReference(AppleNote note, IReadOnlyCollection<AppleNote> notes, Func<string> newId)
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
        // cmark line numbers index NSString lines, as in the Swift original
        // (which also ends lines at U+0085, U+2028 and U+2029).
        var lines = MoveMarkdown.FoundationLines(body);
        if (MoveMarkdown.FirstTitleHeading(body) is var (first, cmarkLast) && first < lines.Count)
        {
            var last = Math.Min(cmarkLast, lines.Count - 1);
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
        private RelationMaintenance? _relations;

        public Dictionary<string, AppleNote> Notes { get; } = [];

        public void Run()
        {
            Full(root, destination);
            // Saved links and file notes can be filed into the vault (the
            // Apple prepareMove allows .zerus/links and .zerus/files sources).
            if (!Managed(source))
            {
                RefuseManaged(source);
            }
            var original = snapshot.Find(note => note.Path == source);
            var managedTitle = renaming && source == destination && source.StartsWith(".zerus/", StringComparison.Ordinal);
            if ((source == destination && !renaming) || original is null || original.Trashed
                || (destination.StartsWith(".zerus/", StringComparison.Ordinal) && !managedTitle) || destination.StartsWith(".trash/", StringComparison.Ordinal)
                || !destination.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                throw new NoteOperationException("Choose a regular note and another folder.");
            }
            if (snapshot.Any(note => note.Path != source && note.Path.Equals(destination, StringComparison.OrdinalIgnoreCase)))
            {
                throw new NoteOperationException("A note already exists at the destination.");
            }
            if (managedTitle)
            {
                // NativeRelationMaintenance.move: a managed note renamed in
                // place changes no relations (finish); links to it are still
                // made stable, as prepareMove rewrites every note's links.
                foreach (var note in snapshot)
                {
                    Notes[note.Path] = note;
                }
                RewriteLinks();
                return;
            }
            var owner = AppleText.Folder(destination);
            var segments = owner.Split('/');
            if (owner.Length > 0 && (segments.Length > 8 || segments.Any(part => part is "" or "." or ".." or ".zerus" or ".trash" || part.Contains('\\', StringComparison.Ordinal))))
            {
                throw new NoteOperationException("Choose a valid folder for this relation.");
            }
            _relations = new RelationMaintenance(root, snapshot, newId);
            _relations.Move(source, destination);
            foreach (var note in _relations.Notes)
            {
                Notes[note.Path] = note;
            }
            RewriteLinks();
        }

        public MovePlan Plan(IEnumerable<string> summaries, IEnumerable<VaultFileChange> files)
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
            if (_relations?.SchemaChange is { } schema)
            {
                changes.Add(schema);
            }
            changes.AddRange(files);
            // includingSavedLinkIndex: link writes keep .zerus/links.json in
            // the same plan (a read dependency when its paths are unchanged).
            if (Links.SavedLinks.IndexUpdate(root, changes.Select(change => (change.Path, change.Before != change.After, change.After, change.After is null))) is { } index)
            {
                changes.Add(new VaultFileChange(Links.SavedLinks.IndexPath, Text(index.Before), Text(index.After)));
            }
            var all = new List<string>(_relations?.Summaries ?? []);
            if (_rewrites > 0)
            {
                all.Add($"Update {_rewrites} note and attachment destinations. Labels, captions and attachment files are preserved.");
            }
            all.AddRange(summaries);
            if (source.StartsWith(Links.SavedLinks.Folder + "/", StringComparison.Ordinal))
            {
                all.Add("Keep this link in Saved links and update its shared index as it is filed into the vault.");
            }
            return new MovePlan(source, destination, changes, all);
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
