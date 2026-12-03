using System.Text;
using Zerus.Core.History;

namespace Zerus.Core.Tests;

/// <summary>Ports native-ios/Tests/NativeRevisionTests.swift: creating,
/// promoting, trashing and restoring deliberate revisions in the Apple
/// format, with frozen file copies and the journal's before-bytes checks.</summary>
public sealed class RevisionEditingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-revisions-{Guid.CreateVersion7()}");

    public RevisionEditingTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Disk(string relative, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllBytes(Full(relative), bytes);
    }

    private void Text(string relative, string text) => Disk(relative, Encoding.UTF8.GetBytes(text));

    private byte[] Data(string relative) => File.ReadAllBytes(Full(relative));

    private bool Exists(string relative) => File.Exists(Full(relative));

    private RevisionSnapshot Snapshot(string path) => RevisionEditing.Snapshot(_root, path);

    private void Apply(RevisionSnapshot snapshot, RevisionAction action) => RevisionEditing.Apply(_root, RevisionEditing.Prepare(snapshot, action));

    private static string? Token(RevisionSnapshot snapshot) => new AppleNote(snapshot.NotePath, snapshot.Content).Property("zerus-revision-transaction");

    [Fact]
    public void CreateWritesTheAppleIndexBytes()
    {
        Text("Note.md", "# Note\nFirst body\n");
        File.SetLastWriteTimeUtc(Full("Note.md"), new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        var ids = new Queue<string>(["note1", "f1", "f2", "rev2", "tok"]);
        var snapshot = RevisionEditing.Snapshot(_root, "Note.md", ids.Dequeue);
        Assert.Equal("initial", snapshot.CurrentId);
        Assert.False(Exists(snapshot.IndexPath));
        var plan = RevisionEditing.Prepare(snapshot, RevisionAction.Create, ids.Dequeue, () => new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
        Assert.Equal(0, plan.CopiedFiles);
        RevisionEditing.Apply(_root, plan);
        const string frozen = "---\\nzerus-id: \\\"note1\\\"\\n---\\n# Note\\nFirst body\\n";
        Assert.Equal(
            "{\"commitToken\":\"tok\",\"currentId\":\"rev2\",\"nextNumber\":3,\"noteId\":\"note1\",\"ownedFiles\":[],\"revisions\":["
            + "{\"content\":\"" + frozen + "\",\"createdAt\":\"2026-01-02T03:04:05.000Z\",\"id\":\"initial\",\"number\":1},"
            + "{\"content\":\"" + frozen + "\",\"createdAt\":\"2026-12-02T10:00:00.000Z\",\"id\":\"rev2\",\"number\":2}],\"schema\":1}",
            Encoding.UTF8.GetString(Data(".zerus/revisions/notes/note1/index.json")));
        Assert.Equal("---\nzerus-id: \"note1\"\nzerus-revision-transaction: \"tok\"\n---\n# Note\nFirst body\n", Encoding.UTF8.GetString(Data("Note.md")));
        Assert.False(Exists(".zerus/revisions/notes/note1/pending.json"));
    }

    [Fact]
    public void RevisionsFreezeActualAssetBytesAndPromoteWithTodaysTitleAndProperties()
    {
        const string attachment = "{\"id\":\"sheet\",\"kind\":\"vault\",\"name\":\"Costs.xlsx\",\"path\":\"files/Costs.xlsx\",\"managed\":true,\"foreign\":\"keep\"}";
        var original = "---\r\nzerus-id: proposal\r\nForeign:\r\n  nested: [one, two] # keep\r\ntags: [draft]\r\nzerus-file-id: doc\r\nzerus-file-name: Proposal.pdf\r\nzerus-file-kind: vault\r\nzerus-file-path: files/Proposal.pdf\r\nzerus-file-managed: true\r\n---\r\n# Proposal\r\n\r\nFirst proposal\r\n![Chart](assets/chart.png \"Caption\")\r\n[PDF][report]\r\n\r\n[report]: <files/spec%20one.pdf?download=1#page=2>\r\n<img src=\"assets/chart.png\" alt=\"Keep caption\">\r\n[Other note](Other.md)\r\n`![literal](missing.png)`\r\n";
        original = new AppleFrontmatter(original).Setting("zerus-attachments", AppleValue.FromList([attachment]));
        Text("Work/Proposal.md", original);
        byte[] bytes = [0, 1, 2, 255, 7];
        foreach (var path in new[] { "assets/chart.png", "Work/files/spec one.pdf", "files/Costs.xlsx", "files/Proposal.pdf" }) Disk(path, bytes);

        var first = Snapshot("Work/Proposal.md");
        var plan = RevisionEditing.Prepare(first, RevisionAction.Create);
        Assert.Equal(Encoding.UTF8.GetBytes(original), Data("Work/Proposal.md"));
        Assert.Equal(8, plan.CopiedFiles);
        RevisionEditing.Apply(_root, plan);

        var second = Snapshot("Work/Proposal.md");
        Assert.Equal([1, 2], second.Revisions.Select(row => row.Number));
        Assert.Equal(second.Index.Object["commitToken"] as string, Token(second));
        Assert.Equal(["files/Costs.xlsx", "files/Proposal.pdf"], second.Index.OwnedFiles.Order(StringComparer.Ordinal));
        Assert.Contains("Foreign:\r\n  nested: [one, two] # keep\r\n", second.Content, StringComparison.Ordinal);
        Assert.Contains("[Other note](Other.md)\r\n`![literal](missing.png)`", second.Content, StringComparison.Ordinal);
        var old = second.Revisions[0];
        var oldFiles = SnapshotFiles(old.Content);
        var currentFiles = SnapshotFiles(second.Content);
        Assert.Equal(4, oldFiles.Count);
        Assert.Equal(4, currentFiles.Count);
        Assert.Empty(oldFiles.Intersect(currentFiles));
        foreach (var path in oldFiles) Assert.Equal(bytes, Data(path));
        foreach (var path in currentFiles) Disk(path, [9]);

        var edit = second.Content.Replace("# Proposal", "# Approved proposal", StringComparison.Ordinal).Replace("First proposal", "Second proposal", StringComparison.Ordinal);
        edit = new AppleFrontmatter(edit).Setting("tags", AppleValue.FromList(["approved"]));
        Text(second.NotePath, edit);
        second = Snapshot(second.NotePath);
        Apply(second, new RevisionAction(RevisionActionKind.Promote, old.Id));

        var third = Snapshot(second.NotePath);
        Assert.Equal([1, 2, 3], third.Revisions.Select(row => row.Number));
        Assert.StartsWith("# Approved proposal\r\n\r\nFirst proposal", new AppleNote(third.NotePath, third.Content).Body, StringComparison.Ordinal);
        Assert.Equal("[\"approved\"]", new AppleNote(third.NotePath, third.Content).Property("tags"));
        foreach (var path in SnapshotFiles(third.Content)) Assert.Equal(bytes, Data(path));
        var frozenSecond = third.Revisions.Single(row => row.Number == 2);
        Assert.Contains("Second proposal", frozenSecond.Content, StringComparison.Ordinal);
        foreach (var path in SnapshotFiles(frozenSecond.Content)) Assert.Equal([9], Data(path));
        var attachments = new AppleFrontmatter(third.Content).Entry("zerus-attachments")!.Value!.Items[0];
        Assert.Contains("\"foreign\":\"keep\"", attachments, StringComparison.Ordinal);
        Assert.Equal(third.CurrentId, Snapshot("Work/Proposal.md").CurrentId);
    }

    [Fact]
    public void TrashFallbackRestorationMonotonicNumbersAndForeignManifestFieldsSurvive()
    {
        const string path = "Note.md";
        Text(path, "# Note\nFirst body\n");
        var snapshot = Snapshot(path);
        Apply(snapshot, RevisionAction.Create);
        snapshot = Snapshot(path);
        Assert.NotNull(new AppleNote(path, snapshot.Content).StableId);
        var secondId = snapshot.CurrentId;
        Text(path, snapshot.Content.Replace("First body", "Second body", StringComparison.Ordinal));
        snapshot = Snapshot(path);
        Apply(snapshot, RevisionAction.Create);
        snapshot = Snapshot(path);
        var value = snapshot.Index.Object;
        value["foreign"] = new Dictionary<string, object?> { ["keep"] = new List<object?> { new AppleJsonNumber("1"), new AppleJsonNumber("2") } };
        var rows = AppleJson.Objects(value["revisions"])!;
        rows[0]["foreign"] = "retained";
        value["revisions"] = rows.Cast<object?>().ToList();
        Text(snapshot.IndexPath, AppleJson.Write(value, pretty: false));
        snapshot = Snapshot(path);
        var thirdId = snapshot.CurrentId;

        Apply(snapshot, new RevisionAction(RevisionActionKind.Trash, thirdId));
        snapshot = Snapshot(path);
        Assert.Equal(secondId, snapshot.CurrentId);
        Assert.Contains("Second body", snapshot.Content, StringComparison.Ordinal);
        Assert.NotNull(snapshot.Revisions.Single(row => row.Id == thirdId).DeletedAt);

        Apply(snapshot, new RevisionAction(RevisionActionKind.Restore, thirdId));
        snapshot = Snapshot(path);
        Assert.Equal(secondId, snapshot.CurrentId);
        Assert.Null(snapshot.Revisions.Single(row => row.Id == thirdId).DeletedAt);

        Apply(snapshot, RevisionAction.Create);
        snapshot = Snapshot(path);
        Assert.Equal([1, 2, 3, 4], snapshot.Revisions.Select(row => row.Number));
        Assert.True(snapshot.Index.Object.ContainsKey("foreign"));
        Assert.Equal("retained", AppleJson.Objects(snapshot.Index.Object["revisions"])![0]["foreign"]);
        foreach (var revision in snapshot.Revisions.Where(row => row.Id != snapshot.CurrentId).ToList())
        {
            Apply(snapshot, new RevisionAction(RevisionActionKind.Trash, revision.Id));
            snapshot = Snapshot(path);
        }
        var error = Assert.Throws<NoteOperationException>(() => RevisionEditing.Prepare(snapshot, new RevisionAction(RevisionActionKind.Trash, snapshot.CurrentId)));
        Assert.Contains("whole note", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void StaleAssetOrIndexReviewAndMissingFilesNeverPartiallyChangeTheNote()
    {
        const string path = "Note.md", body = "---\nzerus-id: safe\n---\n# Note\n![Image](assets/plot.png)\n";
        Text(path, body);
        var first = Snapshot(path);
        Assert.Throws<NoteOperationException>(() => RevisionEditing.Prepare(first, RevisionAction.Create));
        Assert.Equal(Encoding.UTF8.GetBytes(body), Data(path));
        Disk("assets/plot.png", [1, 2, 3]);
        var plan = RevisionEditing.Prepare(first, RevisionAction.Create);
        Disk("assets/plot.png", [4, 5]);
        Assert.ThrowsAny<Exception>(() => RevisionEditing.Apply(_root, plan));
        Assert.Equal(Encoding.UTF8.GetBytes(body), Data(path));
        Assert.False(Exists(first.IndexPath));
        foreach (var copy in plan.CopiedPaths) Assert.False(Exists(copy));

        RevisionEditing.Apply(_root, RevisionEditing.Prepare(first, RevisionAction.Create));
        var saved = Snapshot(path);
        var stale = RevisionEditing.Prepare(saved, RevisionAction.Create);
        var outside = Encoding.UTF8.GetBytes("{\"schema\":99,\"foreign\":true}");
        Disk(saved.IndexPath, outside);
        Assert.ThrowsAny<Exception>(() => RevisionEditing.Apply(_root, stale));
        Assert.Equal(outside, Data(saved.IndexPath));
        Assert.Equal(Encoding.UTF8.GetBytes(saved.Content), Data(path));
    }

    [Fact]
    public void InterruptedWebCommitRecoversAccordingToLiveNoteWithoutOverwritingOutsideEdits()
    {
        const string path = "Note.md", before = "---\nzerus-id: web-note\n---\n# Note\nBefore\n";
        Text(path, before);
        var initial = Snapshot(path);
        var next = initial.Index.Object;
        next["commitToken"] = "web-token";
        var after = new AppleFrontmatter(before.Replace("Before", "After", StringComparison.Ordinal)).Setting("zerus-revision-transaction", AppleValue.FromText("web-token"));
        var pending = Encoding.UTF8.GetBytes(AppleJson.Write(new Dictionary<string, object?>
        {
            ["token"] = "web-token", ["before"] = before, ["after"] = after, ["previous"] = initial.Index.Object, ["next"] = next,
        }, pretty: false));
        const string pendingPath = ".zerus/revisions/notes/web-note/pending.json";
        Disk(pendingPath, pending);
        Text(path, after);
        var recovered = Snapshot(path);
        Assert.Equal("web-token", recovered.Index.Object["commitToken"]);
        Assert.False(Exists(pendingPath));

        Disk(pendingPath, pending);
        Text(path, before);
        var rolledBack = Snapshot(path);
        Assert.Equal(before, rolledBack.Content);
        Assert.False(rolledBack.Index.Object.ContainsKey("commitToken"));
        Assert.False(Exists(pendingPath));

        Disk(pendingPath, pending);
        var external = Encoding.UTF8.GetBytes("---\nzerus-id: web-note\n---\n# Note\nOutside edit\n");
        Disk(path, external);
        Assert.Throws<NoteOperationException>(() => Snapshot(path));
        Assert.Equal(external, Data(path));
        Assert.Equal(pending, Data(pendingPath));
    }

    /// <summary>A web commit interrupted after writing the note: pending.json
    /// with the previous and next index (NativeRevisionTests).</summary>
    private (byte[] Pending, byte[] Next, string Before, string After) InterruptedWebCommit(string path, string noteId)
    {
        var before = Encoding.UTF8.GetString(Data(path));
        var initial = Snapshot(path);
        var next = initial.Index.Object;
        next["commitToken"] = "web-token";
        var after = new AppleFrontmatter(before.Replace("Before", "After", StringComparison.Ordinal)).Setting("zerus-revision-transaction", AppleValue.FromText("web-token"));
        var pending = Encoding.UTF8.GetBytes(AppleJson.Write(new Dictionary<string, object?>
        {
            ["token"] = "web-token", ["before"] = before, ["after"] = after, ["previous"] = initial.Index.Object, ["next"] = next,
        }, pretty: false));
        Disk(".zerus/revisions/notes/" + noteId + "/pending.json", pending);
        return (pending, Encoding.UTF8.GetBytes(AppleJson.Write(next, pretty: false)), before, after);
    }

    [Fact]
    public void VersionHistoryRecoversAnInterruptedWebCommitInsteadOfRefusing()
    {
        const string path = "Note.md";
        Text(path, "---\nzerus-id: web-note\n---\n# Note\nBefore\n");
        Apply(Snapshot(path), RevisionAction.Create);
        var (_, next, _, after) = InterruptedWebCommit(path, "web-note");
        Text(path, after);
        var listing = NoteHistory.List(_root, path);
        Assert.Null(listing.RevisionIssue);
        Assert.Equal(next, Data(".zerus/revisions/notes/web-note/index.json"));
        Assert.False(Exists(".zerus/revisions/notes/web-note/pending.json"));
        Assert.Equal(after, Encoding.UTF8.GetString(Data(path)));
        Assert.Contains(listing.Revisions, entry => entry.Current);

        // An outside edit keeps every file and reports the conflict.
        var (pending, _, _, _) = InterruptedWebCommit(path, "web-note");
        var external = Encoding.UTF8.GetBytes("---\nzerus-id: web-note\n---\n# Note\nOutside edit\n");
        Disk(path, external);
        var index = Data(".zerus/revisions/notes/web-note/index.json");
        var conflicted = NoteHistory.List(_root, path);
        Assert.Contains("outside edit", conflicted.RevisionIssue, StringComparison.Ordinal);
        Assert.Equal(external, Data(path));
        Assert.Equal(pending, Data(".zerus/revisions/notes/web-note/pending.json"));
        Assert.Equal(index, Data(".zerus/revisions/notes/web-note/index.json"));
    }

    [Fact]
    public void RestoringADeletedRevisionFirstRollsBackAnInterruptedWebCommit()
    {
        const string path = "Note.md";
        Text(path, "---\nzerus-id: web-note\n---\n# Note\nBefore\n");
        Apply(Snapshot(path), RevisionAction.Create);
        var snapshot = Snapshot(path);
        var older = snapshot.Revisions.First(revision => revision.Id != snapshot.CurrentId).Id;
        Apply(snapshot, new RevisionAction(RevisionActionKind.Trash, older));
        var live = Data(path);
        var (_, _, _, _) = InterruptedWebCommit(path, "web-note");
        var previous = Data(".zerus/revisions/notes/web-note/index.json");
        // The note still has its old text: the commit rolls back to "previous".
        var trashed = Assert.Single(Zerus.Core.Cleanup.RevisionTrash.Snapshot(_root).Entries);
        var plan = Zerus.Core.Cleanup.RevisionTrash.PrepareRestore(_root, trashed);
        Assert.False(Exists(".zerus/revisions/notes/web-note/pending.json"));
        Assert.Equal(previous, Data(".zerus/revisions/notes/web-note/index.json"));
        Assert.Equal(live, Data(path));
        Zerus.Core.Cleanup.RevisionTrash.ApplyRestore(_root, plan);
        Assert.Contains(Snapshot(path).Revisions, revision => revision.Id == older);
    }

    [Fact]
    public void OwnershipRequiresActualBooleansAndPreservesUnsupportedAttachmentValues()
    {
        const string attachment = "{\"id\":\"file\",\"name\":\"File.txt\",\"kind\":\"vault\",\"path\":\"file.txt\",\"managed\":1}";
        var content = new AppleFrontmatter("---\nzerus-id: malformed\n---\n# Note\nBody\n").Setting("zerus-attachments", AppleValue.FromList([attachment]));
        Text("Note.md", content);
        Text("file.txt", "Original file");
        var snapshot = Snapshot("Note.md");
        var error = Assert.Throws<NoteOperationException>(() => RevisionEditing.Prepare(snapshot, RevisionAction.Create));
        Assert.Contains("unsupported", error.Message, StringComparison.Ordinal);
        Assert.Equal(Encoding.UTF8.GetBytes(content), Data("Note.md"));
        Assert.False(Exists(snapshot.IndexPath));

        Text("File hub.md", "---\nzerus-id: quoted-ownership\nzerus-file-id: hub\nzerus-file-name: File.txt\nzerus-file-kind: vault\nzerus-file-path: file.txt\nzerus-file-managed: \"true\"\n---\n# File hub\n");
        var plan = RevisionEditing.Prepare(Snapshot("File hub.md"), RevisionAction.Create);
        Assert.DoesNotContain("file.txt", Encoding.UTF8.GetString(plan.NextIndex).Split("\"ownedFiles\":")[1].Split(']')[0], StringComparison.Ordinal);
    }

    [Fact]
    public void TrashedNotesAndExternalLinksAreRefused()
    {
        Text(".trash/Gone.md", "# Gone\n");
        Assert.Contains("Trash", Assert.Throws<NoteOperationException>(() => RevisionEditing.Prepare(Snapshot(".trash/Gone.md"), RevisionAction.Create)).Message, StringComparison.Ordinal);
        Text("Linked.md", "# Linked\n![x](file:///C:/x.png)\n");
        Assert.Contains("external", Assert.Throws<NoteOperationException>(() => RevisionEditing.Prepare(Snapshot("Linked.md"), RevisionAction.Create)).Message, StringComparison.Ordinal);
        Text("Rooted.md", "# Rooted\n![x](/x.png)\n");
        Assert.Contains("vault-relative", Assert.Throws<NoteOperationException>(() => RevisionEditing.Prepare(Snapshot("Rooted.md"), RevisionAction.Create)).Message, StringComparison.Ordinal);
    }

    /// <summary>The frozen copies a revision's text refers to.</summary>
    private static List<string> SnapshotFiles(string content)
    {
        var files = new SortedSet<string>(StringComparer.Ordinal);
        var props = new AppleFrontmatter(content);
        if (props.Entry("zerus-file-path")?.Value?.Display is { } path) files.Add(path);
        if (props.Entry("zerus-attachments")?.Value is { Kind: AppleValueKind.List } values)
        {
            foreach (var value in values.Items)
            {
                if (AppleJson.Parse(Encoding.UTF8.GetBytes(value)) is Dictionary<string, object?> item && item.GetValueOrDefault("path") is string itemPath) files.Add(itemPath);
            }
        }
        foreach (var link in MoveMarkdown.Links(new AppleNote("x.md", content).Body))
        {
            var relative = Uri.UnescapeDataString(link.Value.Split('?', '#')[0]);
            if (relative.StartsWith(".zerus/revisions/", StringComparison.Ordinal)) files.Add(relative);
        }
        return files.ToList();
    }
}
