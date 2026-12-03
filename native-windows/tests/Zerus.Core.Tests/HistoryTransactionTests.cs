using System.Security.Cryptography;
using System.Text;
using Zerus.Core.History;

namespace Zerus.Core.Tests;

/// <summary>Automatic history is part of the journaled change, as in
/// <c>VaultFiles.applyTransaction</c> → <c>includingAutomaticHistory</c>
/// (native-ios/Sources/VaultTransaction.swift, NativeHistory.swift): records,
/// blobs, retention and restore copies commit or roll back with the note;
/// a replaced image is frozen with each side's bytes; file renames
/// (<c>prepareRename</c>, NativeNoteRename.swift) and revision edits
/// (<c>applyRevision</c>, NativeRevisions.swift) record their versions.</summary>
public sealed class HistoryTransactionTests : IDisposable
{
    private const string Origin = "origin-fixture";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-history-tx-{Guid.CreateVersion7()}");
    private int _ids;

    public HistoryTransactionTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string text) => WriteBytes(relative, NoteEdit.Utf8.GetBytes(text));

    private void WriteBytes(string relative, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllBytes(Full(relative), bytes);
    }

    private string Read(string relative) => VaultFiles.ReadText(Full(relative));

    private static byte[] Bytes(string text) => NoteEdit.Utf8.GetBytes(text);

    private static string Hash(string text) => Hash(Encoding.UTF8.GetBytes(text));

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string Quote(string text) => AppleFrontmatter.JsonQuote(text).Replace("\\/", "/", StringComparison.Ordinal);

    private (string Revision, HistorySaveResult History) Save(string path, string next) =>
        NoteHistory.SaveNote(_root, path, next, Metadata.ContentRevision(Read(path)), originId: Origin);

    private List<(byte[] Bytes, Dictionary<string, object?> Value)> Records(string noteId)
    {
        var folder = Full(".zerus/history/notes/" + noteId);
        return Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*.json").Select(path => File.ReadAllBytes(path)).Select(bytes => (bytes, (Dictionary<string, object?>)AppleJson.Parse(bytes)!)).ToList()
            : [];
    }

    private string[] Journals()
    {
        var folder = Full(VaultTransaction.JournalFolder);
        return Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
    }

    /// <summary>A reader without delete sharing makes the atomic replace of
    /// the note fail after the history files were already written.</summary>
    private FileStream Block(string relative) => new(Full(relative), FileMode.Open, FileAccess.Read, FileShare.Read);

    [Fact]
    public void ASaveRollsBackItsHistoryWhenTheNoteCannotBeWritten()
    {
        const string before = "---\nzerus-id: tx\n---\n# Note\nOne\n";
        Write("Note.md", before);
        using (Block("Note.md"))
        {
            Assert.ThrowsAny<SystemException>(() => Save("Note.md", before + "Two\n"));
        }
        Assert.Equal(before, Read("Note.md"));
        Assert.Empty(Records("tx"));
        Assert.Empty(Journals());

        Assert.Equal(new HistorySaveResult(2, 0, 0, null), Save("Note.md", before + "Two\n").History);
        Assert.Equal(before + "Two\n", Read("Note.md"));
        Assert.Equal(2, Records("tx").Count);
        Assert.Empty(Journals());
    }

    [Fact]
    public void ANoteWithoutAnIdIsStillSavedWithoutHistory()
    {
        Write("Plain.md", "# Plain\n");
        var (_, history) = Save("Plain.md", "# Plain\nMore\n");
        Assert.Equal("The note has no supported zerus-id.", history.Skipped);
        Assert.Equal("# Plain\nMore\n", Read("Plain.md"));
        Assert.False(Directory.Exists(Full(".zerus/history")));
    }

    [Fact]
    public void AChangeThatReplacesAnImageFreezesEachSidesBytes()
    {
        byte[] old = [137, 80, 78, 71, 1], replacement = [137, 80, 78, 71, 2];
        WriteBytes("assets/a.png", old);
        const string before = "---\nzerus-id: image\n---\n![A](assets/a.png)\nOne\n";
        const string after = "---\nzerus-id: image\n---\n![A](assets/a.png)\nTwo\n";
        Write("Note.md", before);
        var result = VaultTransaction.ApplyRecordingHistory(_root,
        [
            new FileChange("assets/a.png", old, replacement),
            new FileChange("Note.md", Bytes(before), Bytes(after)),
        ], originId: Origin);
        Assert.Equal(2, result.AddedVersions);
        var records = Records("image");
        var baseline = records.Single(record => record.Value["parentId"] is null);
        var next = records.Single(record => record.Value["parentId"] is not null);
        string Images(byte[] bytes) => "\"images\":[{\"extension\":\"png\",\"hash\":\"" + Hash(bytes) + "\",\"path\":\"assets/a.png\"}]";
        // The baseline shows the image as it was, not the bytes this change writes.
        Assert.Contains(Images(old), Encoding.UTF8.GetString(baseline.Bytes), StringComparison.Ordinal);
        Assert.Contains(Images(replacement), Encoding.UTF8.GetString(next.Bytes), StringComparison.Ordinal);
        Assert.Equal(old, File.ReadAllBytes(Full(".zerus/history/blobs/" + Hash(old))));
        Assert.Equal(replacement, File.ReadAllBytes(Full(".zerus/history/blobs/" + Hash(replacement))));
        Assert.Equal(replacement, File.ReadAllBytes(Full("assets/a.png")));
    }

    [Fact]
    public void RetentionAndBlobCleanupCommitWithTheNote()
    {
        HistoryMaintenance.Apply(_root, HistoryMaintenance.PrepareSettings(_root, true, 1));
        byte[] image = [137, 80, 78, 71, 9];
        WriteBytes("assets/a.png", image);
        const string head = "---\nzerus-id: prune\n---\n";
        Write("Note.md", head + "![A](assets/a.png)\nOne\n");
        Save("Note.md", head + "Two\n");
        Save("Note.md", head + "Two\nThree\n");
        var blob = ".zerus/history/blobs/" + Hash(image);
        Assert.True(File.Exists(Full(blob)));
        Assert.Equal(3, Records("prune").Count);

        // Depth 3 is a second checkpoint family; the first (with the image) is pruned.
        using (Block("Note.md"))
        {
            Assert.ThrowsAny<SystemException>(() => Save("Note.md", head + "Two\nThree\nFour\n"));
        }
        Assert.Equal(3, Records("prune").Count);
        Assert.True(File.Exists(Full(blob)));
        Assert.Empty(Journals());

        var (_, history) = Save("Note.md", head + "Two\nThree\nFour\n");
        Assert.Equal(new HistorySaveResult(1, 3, 1, null), history);
        var remaining = Records("prune").Single();
        Assert.Equal("checkpoint", remaining.Value["kind"]);
        Assert.Equal(head + "Two\nThree\nFour\n", remaining.Value["content"]);
        Assert.False(File.Exists(Full(blob)));
        Assert.True(File.Exists(Full("assets/a.png")));
    }

    [Fact]
    public void AnInterruptedRestoreLeavesNoRestoredCopies()
    {
        byte[] image = [137, 80, 78, 71, 5];
        WriteBytes("assets/a.png", image);
        const string head = "---\nzerus-id: restore\n---\n";
        Write("Note.md", head + "One\n");
        Save("Note.md", head + "![A](assets/a.png)\nTwo\n");
        Save("Note.md", head + "Three\n");
        var listing = NoteHistory.List(_root, "Note.md");
        var version = listing.Versions.Single(entry => entry.Content!.Contains("Two", StringComparison.Ordinal));
        var plan = NoteHistory.PrepareRestore(_root, "Note.md", version, Metadata.ContentRevision(Read("Note.md")));
        var copy = Assert.Single(plan.Files);
        using (Block("Note.md"))
        {
            Assert.ThrowsAny<SystemException>(() => NoteHistory.ApplyRestore(_root, plan, Origin));
        }
        Assert.Equal(["a.png"], Directory.GetFiles(Full("assets")).Select(Path.GetFileName));
        Assert.Equal(3, Records("restore").Count);
        Assert.Empty(Journals());

        NoteHistory.ApplyRestore(_root, plan, Origin);
        Assert.Equal(image, File.ReadAllBytes(Full(copy.Path)));
        Assert.Equal(head + "![A](" + copy.Path + ")\nTwo\n", Read("Note.md"));
        var records = Records("restore");
        Assert.Equal(4, records.Count);
        var restored = records.Single(record => (string)record.Value["source"]! == "restore");
        Assert.Contains("\"images\":[{\"extension\":\"png\",\"hash\":\"" + Hash(image) + "\",\"path\":\"" + copy.Path + "\"}]", Encoding.UTF8.GetString(restored.Bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void RenamingTheFileRecordsTheTitleChangeUnderTheSameIdentity()
    {
        const string before = "---\nzerus-id: n\n---\n# Note\n\nBody\n";
        const string after = "---\nzerus-id: n\n---\n# New title\n\nBody\n";
        Write("Work/Note.md", before);
        NoteMoves.Apply(_root, NoteMoves.PrepareRename(_root, Vault.Scan(_root), "Work/Note.md", "New title", true, () => $"id-{++_ids}"));
        Assert.False(File.Exists(Full("Work/Note.md")));
        Assert.Equal(after, Read("Work/New title.md"));
        Assert.Empty(Journals());

        var records = Records("n");
        Assert.Equal(2, records.Count);
        var baseline = records.Single(record => record.Value["parentId"] is null);
        var delta = records.Single(record => record.Value["parentId"] is not null);
        var (id0, t0, origin) = ((string)baseline.Value["id"]!, (string)baseline.Value["timestamp"]!, (string)baseline.Value["originId"]!);
        var (id1, t1) = ((string)delta.Value["id"]!, (string)delta.Value["timestamp"]!);
        Assert.Equal(HistoryOrigin.Id, origin);
        Assert.Equal(
            "{\"baseHash\":null,\"content\":" + Quote(before) + ",\"depth\":0,\"id\":\"" + id0 + "\",\"images\":[],\"kept\":false,\"kind\":\"checkpoint\","
            + "\"label\":\"History started\",\"noteId\":\"n\",\"originId\":\"" + origin + "\",\"parentId\":null,\"resultHash\":\"" + Hash(before)
            + "\",\"schema\":1,\"source\":\"desktop\",\"timestamp\":\"" + t0 + "\"}",
            Encoding.UTF8.GetString(baseline.Bytes));
        // "Note" → "New title": the UTF-16 delta keeps the shared "N" and "e".
        Assert.Equal(
            "{\"baseHash\":\"" + Hash(before) + "\",\"delta\":{\"inserted\":\"ew titl\",\"removed\":\"ot\",\"start\":" + "---\nzerus-id: n\n---\n# N".Length
            + "},\"depth\":1,\"id\":\"" + id1 + "\",\"images\":[],\"kept\":false,\"kind\":\"delta\",\"label\":null,\"noteId\":\"n\",\"originId\":\"" + origin + "\",\"parentId\":\""
            + id0 + "\",\"resultHash\":\"" + Hash(after) + "\",\"schema\":1,\"source\":\"desktop\",\"timestamp\":\"" + t1 + "\"}",
            Encoding.UTF8.GetString(delta.Bytes));
        Assert.Equal([after, before], NoteHistory.List(_root, "Work/New title.md").Versions.Select(version => version.Content));
    }

    [Fact]
    public void RenamingAPlainNoteGivesItAnIdentityAndRecordsTheChange()
    {
        Write("Plain.md", "# Plain\n");
        NoteMoves.Apply(_root, NoteMoves.PrepareRename(_root, Vault.Scan(_root), "Plain.md", "Better", true, () => $"plain-{++_ids}"));
        var renamed = Read("Better.md");
        var id = new AppleNote("Better.md", renamed).StableId!;
        Assert.Equal([renamed, "# Plain\n"], NoteHistory.List(_root, "Better.md").Versions.Select(version => version.Content));
        Assert.Equal(2, Records(id).Count);
    }

    [Fact]
    public void MakeCurrentAndMovingTheCurrentRevisionToTrashRecordHistory()
    {
        Write("Note.md", "---\nzerus-id: rev\n---\n# Note\nFirst\n");
        RevisionEditing.Apply(_root, RevisionEditing.Prepare(RevisionEditing.Snapshot(_root, "Note.md"), RevisionAction.Create));
        // Creating a revision changes only zerus-* keys: no version.
        Assert.Empty(Records("rev"));
        var second = Read("Note.md").Replace("First", "Second", StringComparison.Ordinal);
        Write("Note.md", second);

        var snapshot = RevisionEditing.Snapshot(_root, "Note.md");
        RevisionEditing.Apply(_root, RevisionEditing.Prepare(snapshot, new RevisionAction(RevisionActionKind.Promote, snapshot.Revisions[0].Id)));
        var promoted = Read("Note.md");
        Assert.Contains("First", promoted, StringComparison.Ordinal);
        Assert.Equal([promoted, second], NoteHistory.List(_root, "Note.md").Versions.Select(version => version.Content));

        snapshot = RevisionEditing.Snapshot(_root, "Note.md");
        RevisionEditing.Apply(_root, RevisionEditing.Prepare(snapshot, new RevisionAction(RevisionActionKind.Trash, snapshot.CurrentId)));
        var versions = NoteHistory.List(_root, "Note.md").Versions;
        Assert.Equal(3, versions.Count);
        Assert.Equal(Read("Note.md"), versions[0].Content);
        Assert.Contains("Second", versions[0].Content, StringComparison.Ordinal);
        Assert.All(versions, version => Assert.Equal("desktop", version.Source));
        Assert.Empty(Journals());
    }

    [Fact]
    public void SavedLinkAddressChangesRecordHistoryInTheirTransaction()
    {
        var link = Links.SavedLinks.Create(_root, "https://example.com/one", "Example");
        var id = new AppleNote(link.Path, link.Content).StableId!;
        var updated = Links.SavedLinks.UpdateAddress(_root, link.Path, link.Content, "https://example.com/two");
        Assert.Equal(updated, Read(link.Path));
        Assert.Equal([updated, link.Content], NoteHistory.List(_root, link.Path).Versions.Select(version => version.Content));
        Assert.Equal(2, Records(id).Count);
        Assert.Empty(Journals());
    }
}
