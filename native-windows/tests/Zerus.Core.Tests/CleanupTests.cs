using System.Text;
using Zerus.Core.Cleanup;
using Zerus.Core.History;

namespace Zerus.Core.Tests;

/// <summary>Ports native-ios/Tests/NativeNoteTrashTests.swift,
/// NativeRevisionTrashTests.swift and NativeImageLifecycleTests.swift.
/// Revision fixtures are written directly in the format
/// NativeRevisions.swift produces (the Windows port cannot create revisions
/// yet); expected JSON bytes follow JSONSerialization with the options each
/// Swift writer uses.</summary>
public sealed class CleanupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-cleanup-{Guid.CreateVersion7()}");
    private readonly string _origin = HistoryOrigin.StoragePath;

    public CleanupTests()
    {
        Directory.CreateDirectory(_root);
        HistoryOrigin.StoragePath = Path.Combine(_root, "..", Path.GetFileName(_root) + "-origin.json");
    }

    public void Dispose()
    {
        HistoryOrigin.StoragePath = _origin;
        foreach (var file in new DirectoryInfo(_root).EnumerateFiles("*", SearchOption.AllDirectories)) file.Attributes = FileAttributes.Normal;
        Directory.Delete(_root, recursive: true);
    }

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Disk(string relative, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllBytes(Full(relative), bytes);
    }

    private void Text(string relative, string text) => Disk(relative, Encoding.UTF8.GetBytes(text));

    private byte[] Data(string relative) => File.ReadAllBytes(Full(relative));

    private string Read(string relative) => Encoding.UTF8.GetString(Data(relative));

    private bool Exists(string relative) => File.Exists(Full(relative));

    private static void Refused(Action action) => Assert.Throws<NoteOperationException>(action);

    private static readonly byte[] Png = [137, 80, 78, 71, 1, 2, 3];

    // ---- Note trash (NativeNoteTrashTests) ----

    private const string Frozen = ".zerus/revisions/notes/doomed/files/f1";

    /// <summary>A trashed note with a managed file, a deliberate revision
    /// that froze copies of its file and image, and automatic history.</summary>
    private void DeletedDocument()
    {
        var content = "---\nzerus-id: doomed\nforeign: keep\nzerus-file-id: owned\nzerus-file-name: Original.txt\nzerus-file-kind: vault\nzerus-file-path: Work/files/original.txt\nzerus-file-managed: true\nzerus-revision-transaction: t1\n---\n# Doomed\n\n![Plot](assets/plot.png)\n";
        Text("Work/files/original.txt", "Original file");
        Disk("assets/plot.png", Png);
        Text(Frozen + "/0-original.txt", "Original file");
        Disk(Frozen + "/1-plot.png", Png);
        var frozen = "---\nzerus-id: doomed\nforeign: keep\nzerus-file-id: owned\nzerus-file-name: Original.txt\nzerus-file-kind: vault\nzerus-file-path: " + Frozen + "/0-original.txt\n---\n# Doomed\n\n![Plot](" + Frozen + "/1-plot.png)\n";
        Text(".zerus/revisions/notes/doomed/index.json", Index("doomed", "r2", 3, "t1", ["Work/files/original.txt"], [("r1", 1, frozen, null), ("r2", 2, content, null)]));
        Text("Work/Note.md", content);
        var later = content + "\nA later version.";
        NoteHistory.SaveNote(_root, "Work/Note.md", later, Metadata.ContentRevision(content));
        Directory.CreateDirectory(Full(".trash/Work"));
        File.Move(Full("Work/Note.md"), Full(".trash/Work/Note.md"));
    }

    /// <summary>A revision index as NativeRevisions.swift writes it
    /// (sorted keys, no escaped slashes, compact).</summary>
    private static string Index(string noteId, string current, int next, string? token, string[] owned, (string Id, int Number, string Content, string? Deleted)[] rows, string? foreign = null)
    {
        var revisions = rows.Select(row => (object?)new Dictionary<string, object?>
        {
            ["id"] = row.Id, ["number"] = new AppleJsonNumber(row.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ["createdAt"] = "2026-11-0" + row.Number + "T10:00:00.000Z", ["content"] = row.Content,
        }.Concat(row.Deleted is null ? [] : [new KeyValuePair<string, object?>("deletedAt", row.Deleted)]).ToDictionary(pair => pair.Key, pair => pair.Value)).ToList();
        var value = new Dictionary<string, object?>
        {
            ["schema"] = new AppleJsonNumber("1"), ["noteId"] = noteId, ["currentId"] = current,
            ["nextNumber"] = new AppleJsonNumber(next.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ["revisions"] = revisions, ["ownedFiles"] = owned.Cast<object?>().ToList(),
        };
        if (token is not null) value["commitToken"] = token;
        if (foreign is not null) value["foreign"] = AppleJson.Parse(Encoding.UTF8.GetBytes(foreign));
        return AppleJson.Write(value, pretty: false);
    }

    [Fact]
    public void ReviewedNoteDeletionRemovesItsVersionsAndOnlyItsUnusedManagedFilesWithoutChangingSurvivors()
    {
        DeletedDocument();
        var incoming = "---\nforeign: untouched\n---\n# Survivor\n[Shared original](files/original.txt)\n[Shared frozen image](../" + Frozen + "/1-plot.png)\n";
        Text("Work/Survivor.md", incoming);
        var orphan = ".zerus/history/blobs/" + new string('a', 64);
        Text(orphan, "Unrelated orphan");
        var before = Data(".trash/Work/Note.md");
        var snapshot = RevisionTrash.Snapshot(_root);
        Assert.Empty(snapshot.Problems);
        Assert.Equal([".trash/Work/Note.md"], snapshot.TrashedNotes);
        var plan = NoteTrash.Prepare(_root, snapshot, [".trash/Work/Note.md"]);
        Assert.Equal([".trash/Work/Note.md"], plan.DeletedNotes);
        Assert.Equal(2, plan.RemovedRevisions);
        Assert.True(plan.RemovedHistory > 0);
        Assert.Contains(plan.RemovedFiles, path => path.StartsWith(".zerus/history/blobs/", StringComparison.Ordinal));
        Assert.Contains(Frozen + "/0-original.txt", plan.RemovedFiles);
        Assert.Contains("Work/files/original.txt", plan.RetainedFiles);
        Assert.Contains(Frozen + "/1-plot.png", plan.RetainedFiles);
        Assert.DoesNotContain(orphan, plan.RemovedFiles);
        Assert.Equal(before, Data(".trash/Work/Note.md"));
        Assert.True(plan.BytesRemoved > 0);
        NoteTrash.Apply(_root, plan);
        Assert.False(Exists(".trash/Work/Note.md"));
        Assert.False(Exists(".zerus/revisions/notes/doomed/index.json"));
        Assert.False(Exists(Frozen + "/0-original.txt"));
        Assert.Equal(incoming, Read("Work/Survivor.md"));
        Assert.Equal("Original file", Read("Work/files/original.txt"));
        Assert.Equal("Unrelated orphan", Read(orphan));
        Assert.Equal(Png, Data(Frozen + "/1-plot.png"));
        Assert.Equal(Png, Data("assets/plot.png"));
        Assert.False(Directory.Exists(Full(".zerus/history/notes/doomed")) && Directory.EnumerateFiles(Full(".zerus/history/notes/doomed")).Any());
        Assert.Empty(Directory.EnumerateFiles(Full(VaultTransaction.JournalFolder)));
        Assert.Empty(RevisionTrash.Snapshot(_root).TrashedNotes);
    }

    [Fact]
    public void NewIncomingNotesMetadataAndRevisionFilesInvalidateDeletionBeforeAnyFileChanges()
    {
        DeletedDocument();
        const string note = ".trash/Work/Note.md";
        var expected = Data(note);
        foreach (var (path, text) in new[]
        {
            ("New incoming.md", "# New\n[Shared](Work/files/original.txt)"),
            (".zerus/recovery-copy.json", """{"content":"Work/files/original.txt"}"""),
            (".zerus/revisions/notes/doomed/files/new.txt", "Arrived after review"),
        })
        {
            var plan = NoteTrash.Prepare(_root, RevisionTrash.Snapshot(_root), [note]);
            Text(path, text);
            Refused(() => NoteTrash.Apply(_root, plan));
            Assert.Equal(expected, Data(note));
            Assert.Equal(text, Read(path));
            File.Delete(Full(path));
        }
        var stale = NoteTrash.Prepare(_root, RevisionTrash.Snapshot(_root), [note]);
        const string index = ".zerus/revisions/notes/doomed/index.json";
        Text(index, Read(index).Replace("\"schema\":1", "\"foreign\":\"outside edit\",\"schema\":1", StringComparison.Ordinal));
        Refused(() => NoteTrash.Apply(_root, stale));
        Assert.Equal(expected, Data(note));
        Assert.True(Exists(Frozen + "/0-original.txt"));
    }

    [Fact]
    public void CleanupPreservesExternalOriginalsAndRecoveryReferencedCopiesAndRejectsLiveOrDuplicateIdentities()
    {
        Text(".trash/Connected.md", "---\nzerus-id: external\nzerus-file-id: x\nzerus-file-name: Original.pdf\nzerus-file-kind: location\nzerus-file-location: folder\nzerus-file-path: original.pdf\n---\n# Connected\n");
        Text(".trash/Managed.md", "---\nzerus-id: managed\nzerus-file-id: x\nzerus-file-name: Copy.pdf\nzerus-file-kind: vault\nzerus-file-path: assets/copy.pdf\nzerus-file-managed: true\n---\n# Managed\n");
        Text("original.pdf", "External original remains");
        Text("assets/copy.pdf", "Recovery copy remains");
        var recovery = "{\"content\":\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes("![Kept](assets/copy.pdf)")) + "\"}";
        Text(".zerus/recovery-copy.json", recovery);
        Text("Live.md", "---\nzerus-id: managed\n---\n# Live duplicate\n");
        var snapshot = RevisionTrash.Snapshot(_root);
        Refused(() => NoteTrash.Prepare(_root, snapshot, ["Live.md"]));
        Refused(() => NoteTrash.Prepare(_root, snapshot, [".trash/Managed.md"]));
        File.Delete(Full("Live.md"));
        var plan = NoteTrash.Prepare(_root, RevisionTrash.Snapshot(_root), [".trash/Connected.md", ".trash/Managed.md"]);
        Assert.Equal(["assets/copy.pdf"], plan.RetainedFiles);
        Assert.Empty(plan.RemovedFiles);
        NoteTrash.Apply(_root, plan);
        Assert.Equal("External original remains", Read("original.pdf"));
        Assert.Equal("Recovery copy remains", Read("assets/copy.pdf"));
        Assert.Equal(recovery, Read(".zerus/recovery-copy.json"));
        // A note-only deletion never reads unrelated metadata: a locked
        // record outside its scope does not block it.
        var plain = "---\nzerus-id: plain\nforeign: kept\n---\n# Plain\nFirst version.";
        Text(".trash/Plain.md", plain);
        NoteHistory.SaveNote(_root, ".trash/Plain.md", plain + "\nSecond version.", Metadata.ContentRevision(plain));
        Text(".zerus/unrelated-record.json", "{\"foreign\":true}");
        using (new FileStream(Full(".zerus/unrelated-record.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var noteOnly = NoteTrash.Prepare(_root, RevisionTrash.Snapshot(_root), [".trash/Plain.md"]);
            Assert.Equal(2, noteOnly.RemovedHistory);
            Assert.Empty(noteOnly.RemovedFiles);
            NoteTrash.Apply(_root, noteOnly);
        }
        Assert.False(Exists(".trash/Plain.md"));
        Assert.Equal("{\"foreign\":true}", Read(".zerus/unrelated-record.json"));
        Assert.Null(NoteTrash.PrepareEmptyTrash(_root));
    }

    [Fact]
    public void EmptyTrashReviewsEveryTrashedNoteAndKeepsLiveNotes()
    {
        Text(".trash/A.md", "# A\n");
        Text(".trash/Folder/B.md", "# B\n");
        Text("Live.md", "# Live\n[A](.trash/A.md)\n");
        var plan = NoteTrash.PrepareEmptyTrash(_root)!;
        Assert.Equal([".trash/A.md", ".trash/Folder/B.md"], plan.DeletedNotes);
        Assert.Equal("Permanently remove 2 notes and their retained versions. This cannot be undone.", plan.Summary);
        Assert.Contains("External original files, ordinary inline attachments, and existing recovery or action history copies are kept.", plan.Warnings);
        NoteTrash.Apply(_root, plan);
        Assert.False(Exists(".trash/A.md"));
        Assert.False(Exists(".trash/Folder/B.md"));
        Assert.Equal("# Live\n[A](.trash/A.md)\n", Read("Live.md"));
        // An outside edit to the trashed note between review and apply refuses.
        Text(".trash/C.md", "# C\n");
        var stale = NoteTrash.PrepareEmptyTrash(_root)!;
        Text(".trash/C.md", "# C changed\n");
        Refused(() => NoteTrash.Apply(_root, stale));
        Assert.Equal("# C changed\n", Read(".trash/C.md"));
    }

    // ---- Revision trash (NativeRevisionTrashTests) ----

    private const string Old = ".zerus/revisions/notes/discarded/files/u1";
    private const string Now = ".zerus/revisions/notes/discarded/files/u2";
    private const string DiscardedIndex = ".zerus/revisions/notes/discarded/index.json";

    private static string Revision(string folder, string token) =>
        "---\nzerus-id: discarded\nzerus-file-id: doc\nzerus-file-name: Original.txt\nzerus-file-kind: vault\nzerus-file-path: " + folder + "/0-original.txt\n" + (token.Length > 0 ? "zerus-revision-transaction: " + token + "\n" : string.Empty)
        + "---\n# Discarded revision\n\n![Plot](" + folder + "/1-plot.png)\n";

    /// <summary>The state after NativeRevisionTrashTests' create + trash:
    /// revision 1 (frozen u1 copies) discarded, revision 2 (u2) current.</summary>
    private void DiscardedRevision(string[]? extraOwned = null, string? foreign = null)
    {
        Text("Work/files/original.txt", "Original text");
        Disk("assets/plot.png", Png);
        foreach (var folder in new[] { Old, Now })
        {
            Text(folder + "/0-original.txt", "Original text");
            Disk(folder + "/1-plot.png", Png);
        }
        Text("Work/Note.md", Revision(Now, "t2"));
        Text(DiscardedIndex, Index("discarded", "r2", 3, "t2", ["Work/files/original.txt", .. extraOwned ?? []],
            [("r1", 1, Revision(Old, string.Empty), "2026-11-03T10:00:00.000Z"), ("r2", 2, Revision(Now, string.Empty), null)], foreign));
    }

    [Fact]
    public void PurgeRemovesOnlyDiscardedVersionsAndUnreferencedFilesAcrossTheActualVault()
    {
        DiscardedRevision([".zerus/tasks.json", "Work/Incoming.md"], "{\"nested\":[1,2,3]}");
        var incoming = "# Incoming\n[Original](./files/original.txt)\n[Saved image](../" + Old + "/1-plot.png)\n";
        Text("Work/Incoming.md", incoming);
        Text(".zerus/tasks.json", "{\"tasks\":[],\"foreign\":true}");
        var snapshot = RevisionTrash.Snapshot(_root);
        var entry = Assert.Single(snapshot.Entries);
        Assert.Equal(1, entry.Revision.Number);
        Assert.Equal("Work/Note.md", entry.NotePath);
        Assert.Equal("Discarded revision · Revision 1", entry.Title);
        var reviewed = Data(DiscardedIndex);
        var plan = RevisionTrash.PreparePurge(_root, snapshot);
        Assert.Single(plan.Deleted);
        Assert.Equal([Old + "/0-original.txt"], plan.RemovedFiles);
        Assert.Equal(reviewed, Data(DiscardedIndex));
        RevisionTrash.ApplyPurge(_root, plan);
        // JSONSerialization(.sortedKeys, .withoutEscapingSlashes), foreign fields kept.
        Assert.Equal(Index("discarded", "r2", 3, "t2", ["Work/files/original.txt", ".zerus/tasks.json", "Work/Incoming.md"], [("r2", 2, Revision(Now, string.Empty), null)], "{\"nested\":[1,2,3]}"), Read(DiscardedIndex));
        Assert.Contains("\"foreign\":{\"nested\":[1,2,3]}", Read(DiscardedIndex), StringComparison.Ordinal);
        Assert.False(Exists(Old + "/0-original.txt"));
        foreach (var kept in new[] { Old + "/1-plot.png", Now + "/0-original.txt", Now + "/1-plot.png", "Work/files/original.txt" }) Assert.True(Exists(kept), kept);
        Assert.Equal("{\"tasks\":[],\"foreign\":true}", Read(".zerus/tasks.json"));
        Assert.Equal(incoming, Read("Work/Incoming.md"));
        Assert.Equal(Revision(Now, "t2"), Read("Work/Note.md"));
        Assert.Empty(RevisionTrash.Snapshot(_root).Entries);
    }

    [Fact]
    public void PurgeRejectsNewNotesChangedIndexesAndUnsupportedOrPendingRecordsWithoutDeletingFiles()
    {
        DiscardedRevision();
        var file = Old + "/0-original.txt";
        var plan = RevisionTrash.PreparePurge(_root, RevisionTrash.Snapshot(_root));
        Text("New incoming.md", "# Keep\n[File](" + file + ")\n");
        Refused(() => RevisionTrash.ApplyPurge(_root, plan));
        Assert.True(Exists(file));
        var indexPlan = RevisionTrash.PreparePurge(_root, RevisionTrash.Snapshot(_root));
        var changed = Read(DiscardedIndex).Replace("\"schema\":1", "\"outside\":true,\"schema\":1", StringComparison.Ordinal);
        Text(DiscardedIndex, changed);
        Refused(() => RevisionTrash.ApplyPurge(_root, indexPlan));
        Assert.Equal(changed, Read(DiscardedIndex));
        Assert.True(Exists(file));
        const string pendingPath = ".zerus/revisions/notes/discarded/pending.json";
        Text(pendingPath, "{\"future\":true}");
        var interrupted = RevisionTrash.Snapshot(_root);
        Assert.Equal([pendingPath], interrupted.Pending);
        Refused(() => RevisionTrash.PreparePurge(_root, interrupted));
        Refused(() => RevisionTrash.PrepareRestore(_root, interrupted.Entries[0]));
        Assert.Equal("{\"future\":true}", Read(pendingPath));
        File.Delete(Full(pendingPath));
        const string futurePath = ".zerus/revisions/notes/future/index.json";
        Text(futurePath, "{\"schema\":99,\"opaque\":true}");
        var unsupported = RevisionTrash.Snapshot(_root);
        Assert.NotEmpty(unsupported.Problems);
        Refused(() => RevisionTrash.PreparePurge(_root, unsupported));
        Refused(() => NoteTrash.Prepare(_root, unsupported, ["Work/Note.md"]));
        Assert.Equal("{\"schema\":99,\"opaque\":true}", Read(futurePath));
        Assert.True(Exists(file));
    }

    [Fact]
    public void WholeNoteTrashKeepsItsRevisionsGroupedAndAnOrphanKeepsItsSurvivingCurrentFiles()
    {
        DiscardedRevision();
        Directory.CreateDirectory(Full(".trash/Work"));
        File.Move(Full("Work/Note.md"), Full(".trash/Work/Note.md"));
        var grouped = RevisionTrash.Snapshot(_root);
        Assert.Empty(grouped.Entries);
        File.Delete(Full(".trash/Work/Note.md"));
        var orphan = RevisionTrash.Snapshot(_root);
        var entry = Assert.Single(orphan.Entries);
        Assert.Null(entry.NotePath);
        Assert.False(entry.CanRestore);
        var plan = RevisionTrash.PreparePurge(_root, orphan);
        Assert.Contains(Old + "/0-original.txt", plan.RemovedFiles);
        Assert.DoesNotContain(Now + "/0-original.txt", plan.RemovedFiles);
        RevisionTrash.ApplyPurge(_root, plan);
        Assert.Equal("Original text", Read(Now + "/0-original.txt"));
        Assert.Empty(RevisionTrash.Snapshot(_root).Entries);
    }

    [Fact]
    public void RestoringADiscardedRevisionWritesTheAppleIndexAndANewCommitToken()
    {
        DiscardedRevision();
        Text("Work/Note.md", Revision(Now, "t2").Replace("zerus-file-kind: vault\n", "zerus-file-kind: vault\nzerus-file-managed: true\n", StringComparison.Ordinal));
        var snapshot = RevisionTrash.Snapshot(_root);
        var plan = RevisionTrash.PrepareRestore(_root, snapshot.Entries[0]);
        RevisionTrash.ApplyRestore(_root, plan);
        var note = Read("Work/Note.md");
        var token = new AppleNote("Work/Note.md", note).Property("zerus-revision-transaction")!;
        Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", token);
        Assert.Equal(Revision(Now, "\"" + token + "\"").Replace("zerus-file-kind: vault\n", "zerus-file-kind: vault\nzerus-file-managed: true\n", StringComparison.Ordinal), note);
        // ownedFiles gains the managed file path, sorted (Swift string order).
        Assert.Equal(Index("discarded", "r2", 3, token, [Now + "/0-original.txt", "Work/files/original.txt"],
            [("r1", 1, Revision(Old, string.Empty), null), ("r2", 2, Revision(Now, string.Empty), null)]), Read(DiscardedIndex));
        Assert.Empty(RevisionTrash.Snapshot(_root).Entries);
        Assert.Empty(RevisionTrash.Snapshot(_root).Problems);
    }

    // ---- Images (NativeImageLifecycleTests) ----

    private const string ImageId = "1f0e5b4c-2d3a-4b5c-8d9e-0f1a2b3c4d5e";
    private static readonly DateTimeOffset Deleted = new(2026, 11, 6, 12, 0, 0, TimeSpan.Zero);

    private string Fixture(string body = "Before 😀\r\n\r\n![Caption](../assets/plot.png \"Title\")\r\n\r\nAfter.")
    {
        Disk("assets/plot.png", Png);
        var note = "---\r\nzerus-id: image-note\r\nforeign: 'Keep: this'\r\n---\r\n" + body;
        Text("Work/Note.md", note);
        return note;
    }

    private ImagePlan Removal()
    {
        var snapshot = ImageLifecycle.Snapshot(_root);
        var image = InlineImages.Occurrences(snapshot.NoteBody("Work/Note.md")!)[0];
        return ImageLifecycle.PrepareRemove(_root, snapshot, "Work/Note.md", image, () => ImageId.ToUpperInvariant(), Deleted);
    }

    [Fact]
    public void ReviewedRemovalUndoRestoreAndPurgePreserveBinaryBytesForeignFieldsAndSurroundingMarkdown()
    {
        var original = Fixture();
        var plan = Removal();
        Assert.Equal(["assets/plot.png", ".trash/assets/plot.png"], plan.Files);
        Assert.Equal(["Work/Note.md"], plan.NotesChanged);
        Assert.Equal(original, Read("Work/Note.md"));
        ImageLifecycle.Apply(_root, plan);
        Assert.Equal(original.Replace("![Caption](../assets/plot.png \"Title\")", string.Empty, StringComparison.Ordinal), Read("Work/Note.md"));
        Assert.Equal(Png, Data(".trash/assets/plot.png"));
        Assert.False(Exists("assets/plot.png"));
        // NativeImageTrashIndex.encode: pretty-printed, sorted keys, unescaped slashes.
        Assert.Equal("[\n  {\n    \"deletedAt\" : \"2026-11-06T12:00:00Z\",\n    \"id\" : \"" + ImageId + "\",\n    \"markdown\" : \"![Caption](..\\/assets\\/plot.png \\\"Title\\\")\",\n".Replace("\\/", "/", StringComparison.Ordinal)
            + "    \"name\" : \"plot.png\",\n    \"nativeCaption\" : \"Caption\",\n    \"nativeTitle\" : \"Title\",\n    \"noteId\" : \"image-note\",\n    \"originalPath\" : \"assets/plot.png\",\n    \"trashPath\" : \".trash/assets/plot.png\"\n  }\n]",
            Read(ImageTrashIndex.FilePath));
        // History keeps the removed picture in its blobs.
        var history = NoteHistory.List(_root, "Work/Note.md");
        Assert.NotEmpty(history.Versions);
        Assert.Contains(Directory.EnumerateFiles(Full(".zerus/history/blobs")), blob => File.ReadAllBytes(blob).AsSpan().SequenceEqual(Png));
        ImageLifecycle.Apply(_root, ImageLifecycle.PrepareUndo(_root, plan));
        Assert.Equal(original, Read("Work/Note.md"));
        Assert.Equal(Png, Data("assets/plot.png"));
        Assert.False(Exists(ImageTrashIndex.FilePath), "Undo restores the absent index");
        ImageLifecycle.Apply(_root, Removal());
        var snapshot = ImageLifecycle.Snapshot(_root);
        var entry = Assert.Single(snapshot.Index.Entries);
        // Another application's row and fields survive native edits.
        Disk(".trash/assets/other.png", [1, 2, 3]);
        var rows = AppleJson.Objects(AppleJson.Parse(Data(ImageTrashIndex.FilePath)))!;
        rows[0]["foreign"] = new Dictionary<string, object?> { ["value"] = "retained extension" };
        rows.Add(new Dictionary<string, object?>
        {
            ["id"] = "other-image", ["name"] = "other.png", ["originalPath"] = "assets/other.png", ["trashPath"] = ".trash/assets/other.png",
            ["deletedAt"] = "2026-11-06T12:00:00Z", ["foreign"] = new Dictionary<string, object?> { ["value"] = new AppleJsonNumber("42") },
        });
        Disk(ImageTrashIndex.FilePath, ImageTrashIndex.Encode(rows));
        var moved = Data("Work/Note.md");
        Directory.CreateDirectory(Full("Moved/Deeper"));
        File.Move(Full("Work/Note.md"), Full("Moved/Deeper/Note.md"));
        snapshot = ImageLifecycle.Snapshot(_root);
        Assert.Equal(2, snapshot.Index.Entries.Count);
        var restore = ImageLifecycle.PrepareRestore(_root, snapshot, entry.Id, reattach: true);
        Assert.Equal("Restore plot.png to assets/plot.png. Reattach it to Note.", restore.Explanation);
        ImageLifecycle.Apply(_root, restore);
        var text = Read("Moved/Deeper/Note.md");
        Assert.Equal(Encoding.UTF8.GetString(moved) + "\n\n![Caption](../../assets/plot.png \"Title\")\n", text);
        Assert.Contains("foreign: 'Keep: this'", text, StringComparison.Ordinal);
        Assert.Contains("Before 😀\r\n\r\n\r\n\r\nAfter.", text, StringComparison.Ordinal);
        Assert.Equal("[\n  {\n    \"deletedAt\" : \"2026-11-06T12:00:00Z\",\n    \"foreign\" : {\n      \"value\" : 42\n    },\n    \"id\" : \"other-image\",\n    \"name\" : \"other.png\",\n    \"originalPath\" : \"assets/other.png\",\n    \"trashPath\" : \".trash/assets/other.png\"\n  }\n]",
            Read(ImageTrashIndex.FilePath));
        var reopened = ImageLifecycle.Snapshot(_root);
        Assert.Equal(["other-image"], reopened.Index.Entries.Select(item => item.Id));
        var purge = ImageLifecycle.PreparePurge(_root, reopened, ["other-image"]);
        Assert.True(purge.Permanent);
        Refused(() => ImageLifecycle.PrepareUndo(_root, purge));
        ImageLifecycle.Apply(_root, purge);
        Assert.False(Exists(".trash/assets/other.png"));
        Assert.Equal(Png, Data("assets/plot.png"));
        Assert.Equal("[\n\n]", Read(ImageTrashIndex.FilePath));
    }

    [Theory]
    [InlineData("Work/Other.md", "![Other](../assets/plot.png)")]
    [InlineData(".trash/Other.md", "![Other](assets/plot.png)")]
    [InlineData(".zerus/private/saved.md", "[Original](../../assets/plot.png)")]
    [InlineData(".zerus/custom.json", """{"recovery":"assets/plot.png"}""")]
    public void SharedCurrentTrashedHiddenAndMetadataReferencesKeepTheOriginalFile(string path, string text)
    {
        Fixture();
        Text(path, text);
        var plan = Removal();
        Assert.Empty(plan.Files);
        ImageLifecycle.Apply(_root, plan);
        Assert.Equal(Png, Data("assets/plot.png"));
        Assert.Empty(ImageLifecycle.Snapshot(_root).Index.Entries);
        Assert.False(Exists(ImageTrashIndex.FilePath));
    }

    [Fact]
    public void RemovingOneOfTwoIdenticalImagesKeepsTheOtherAndTheFile()
    {
        Fixture("![One](../assets/plot.png)\n![Two](../assets/plot.png)");
        ImageLifecycle.Apply(_root, Removal());
        var note = Read("Work/Note.md");
        Assert.DoesNotContain("![One]", note, StringComparison.Ordinal);
        Assert.Contains("![Two]", note, StringComparison.Ordinal);
        Assert.Equal(Png, Data("assets/plot.png"));
    }

    [Theory]
    [InlineData("😀 ![One](a.png) and ![Two](a.png)\r\n`![literal](x.png)`", "![One](a.png)|![Two](a.png)")]
    [InlineData("[![Caption](a.png)](https://example.com)\n", "[![Caption](a.png)](https://example.com)")]
    [InlineData("[pic]: assets/plot.png \"Saved title\"\n\nBefore ![Caption][pic]\n", "![Caption][pic]")]
    [InlineData("| Image |\n| --- |\n| ![Cell](a.png) |\n\n```md\n![Code](x.png)\n```", "![Cell](a.png)")]
    [InlineData("😀 Before.\r\n\r\n<img src=\"assets/plot.png\" alt=\"Café &amp; notes\" width=\"240\" />\r\n<img src=\"assets/plot.png\" alt=\"Café &amp; notes\" width=\"240\" />\r\n", "<img src=\"assets/plot.png\" alt=\"Café &amp; notes\" width=\"240\" />|<img src=\"assets/plot.png\" alt=\"Café &amp; notes\" width=\"240\" />")]
    [InlineData("[<img src=\"assets/plot.png\" alt=\"Café &amp; notes\" width=\"240\" />](https://example.com)", "[<img src=\"assets/plot.png\" alt=\"Café &amp; notes\" width=\"240\" />](https://example.com)")]
    [InlineData("```html\n<img src=\"assets/plot.png\" alt=\"x\" />\n```\n\n`<img src=\"assets/plot.png\" alt=\"x\" />`\n\n<!-- <img src=\"assets/plot.png\" alt=\"x\" /> -->", "")]
    [InlineData("<script>const x = '<img src=\"assets/plot.png\" alt=\"x\" />';</script>", "")]
    public void ExactImageOccurrencesExcludeCodeAndKeepLinkedImagesTablesUnicodeAndReferenceDefinitions(string source, string expected)
    {
        var images = InlineImages.Occurrences(source);
        Assert.Equal(expected.Length == 0 ? [] : expected.Split('|'), images.Select(image => image.Markdown));
        foreach (var image in images) Assert.Equal(source.Substring(image.Start, image.Length), image.Markdown);
    }

    [Fact]
    public void OccurrencesReportCaptionsTitlesAndDecodedHtml()
    {
        var images = InlineImages.Occurrences("![A \\[b\\]](x%20y.png 'T') <img src=\"z.png\" alt=\"Café &amp; notes\" title=\"Hi\">");
        Assert.Equal(2, images.Count);
        Assert.Equal(("A [b]", "x%20y.png", "T", true), (images[0].Caption, images[0].Reference, images[0].Title, images[0].Exact));
        Assert.Equal(("Café & notes", "z.png", "Hi", true), (images[1].Caption, images[1].Reference, images[1].Title, images[1].Exact));
        Assert.False(InlineImages.Occurrences("[pic]: a.png\n\n![C][pic]")[0].Exact);
        Assert.False(InlineImages.Occurrences("![*em*](a.png)")[0].Exact);
    }

    [Fact]
    public void OutsideChangesCollisionsAndMalformedIndexesCancelWithoutPartialWrites()
    {
        var original = Fixture();
        var plan = Removal();
        Text("New.md", "![New](assets/plot.png)");
        Refused(() => ImageLifecycle.Apply(_root, plan));
        Assert.Equal(original, Read("Work/Note.md"));
        Assert.Equal(Png, Data("assets/plot.png"));
        File.Delete(Full("New.md"));
        ImageLifecycle.Apply(_root, Removal());
        var snapshot = ImageLifecycle.Snapshot(_root);
        var entry = Assert.Single(snapshot.Index.Entries);
        Text("assets/plot.png", "Other file");
        Refused(() => ImageLifecycle.PrepareRestore(_root, snapshot, entry.Id, reattach: true));
        Assert.Equal(Png, Data(entry.TrashPath));
        const string corrupted = """[{"id":"unsafe","name":"x","originalPath":"../outside.png","trashPath":".trash/assets/x.png","deletedAt":"2026-11-06T12:00:00Z"}]""";
        Text(ImageTrashIndex.FilePath, corrupted);
        Refused(() => ImageLifecycle.Snapshot(_root));
        Refused(() => ImageLifecycle.TrashIndex(_root));
        Assert.Equal(corrupted, Read(ImageTrashIndex.FilePath));
    }

    [Fact]
    public void NewReferencesProtectDeletedCopiesFromPurgeAndUndoWhileRestoreKeepsThemAvailable()
    {
        Fixture();
        var removal = Removal();
        ImageLifecycle.Apply(_root, removal);
        Text("Survivor.md", "![Keep](.trash/assets/plot.png)");
        var snapshot = ImageLifecycle.Snapshot(_root);
        var entry = Assert.Single(snapshot.Index.Entries);
        Refused(() => ImageLifecycle.PreparePurge(_root, snapshot, [entry.Id]));
        Refused(() => ImageLifecycle.PrepareUndo(_root, removal));
        ImageLifecycle.Apply(_root, ImageLifecycle.PrepareRestore(_root, snapshot, entry.Id, reattach: true));
        Assert.Equal(Png, Data("assets/plot.png"));
        Assert.Equal(Png, Data(".trash/assets/plot.png"));
        Assert.Equal("![Keep](.trash/assets/plot.png)", Read("Survivor.md"));
        Assert.Empty(ImageLifecycle.Snapshot(_root).Index.Entries);
    }

    [Fact]
    public void RemovalAddsAnIdentityToNotesWithoutOneAndPicksAFreeTrashName()
    {
        Disk("assets/plot.png", Png);
        Disk(".trash/assets/plot.png", [9]);
        Text("Plain.md", "# Plain\n\n![P](assets/plot.png)\n");
        var snapshot = ImageLifecycle.Snapshot(_root);
        var image = InlineImages.Occurrences(snapshot.NoteBody("Plain.md")!)[0];
        var ids = new Queue<string>(["Note-ID", ImageId]);
        var plan = ImageLifecycle.PrepareRemove(_root, snapshot, "Plain.md", image, ids.Dequeue, Deleted);
        Assert.Equal(["assets/plot.png", ".trash/assets/plot-2.png"], plan.Files);
        ImageLifecycle.Apply(_root, plan);
        Assert.Equal("---\nzerus-id: \"note-id\"\n---\n# Plain\n\n\n", Read("Plain.md"));
        Assert.Equal(Png, Data(".trash/assets/plot-2.png"));
        Assert.Equal([9], Data(".trash/assets/plot.png"));
        Assert.Equal("note-id", ImageLifecycle.TrashIndex(_root).Entries[0].NoteId);
    }

    [Fact]
    public void SwiftSuffixTreatsCarriageReturnLineFeedAsOneCharacter()
    {
        Assert.False(ImageLifecycle.SwiftSuffix("a\r\n", "\n"));
        Assert.True(ImageLifecycle.SwiftSuffix("a\n", "\n"));
        Assert.False(ImageLifecycle.SwiftSuffix("a\r\n\n", "\n\n"));
        Assert.True(ImageLifecycle.SwiftSuffix("a\n\n", "\n\n"));
        Assert.Equal("../../assets/plot.png", ImageLifecycle.Relative("assets/plot.png", "Moved/Deeper/Note.md"));
        Assert.Equal("./plot.png", ImageLifecycle.Relative("Work/plot.png", ".trash/Work/Note.md"));
    }
}
