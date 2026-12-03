using System.Text;
using Zerus.Core.Cleanup;
using Zerus.Core.History;
using Zerus.Core.Properties;
using Zerus.Core.Recovery;

namespace Zerus.Core.Tests;

/// <summary>
/// Retained recovery drafts protect what they name (native-ios
/// NativeNoteTrash/NativeImageLifecycle <c>localDrafts</c>, native-macos
/// MacRelationRepair and MacCLISetup <c>firstRetained</c>, MacWorkspace
/// <c>liveDraftOwners</c>/<c>removeDraft</c>).
/// </summary>
public sealed class DraftSafetyTests : IDisposable
{
    private const string WindowA = "6F9619FF-8B86-D011-B42D-00C04FC964FF";
    private const string WindowB = "7A9619FF-8B86-D011-B42D-00C04FC964FF";
    private static readonly byte[] Png = [137, 80, 78, 71, 1, 2, 3];
    private readonly string _base = Path.Combine(Path.GetTempPath(), $"zerus-draft-safety-{Guid.CreateVersion7()}");
    private readonly string _root;
    private readonly string _folder;
    private readonly string _origin = HistoryOrigin.StoragePath;

    public DraftSafetyTests()
    {
        _root = Path.Combine(_base, "Vault");
        _folder = Path.Combine(_base, "Drafts");
        Directory.CreateDirectory(_root);
        HistoryOrigin.StoragePath = Path.Combine(_base, "origin.json");
    }

    public void Dispose()
    {
        HistoryOrigin.StoragePath = _origin;
        Directory.Delete(_base, recursive: true);
    }

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Disk(string relative, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllBytes(Full(relative), bytes);
    }

    private void Text(string relative, string text) => Disk(relative, Encoding.UTF8.GetBytes(text));

    private void Draft(string name, string json)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, name), json);
    }

    /// <summary>A trashed note whose managed vault file nothing else names.</summary>
    private void TrashedFileNote() =>
        Text(".trash/Work/Note.md", "---\nzerus-id: doomed\nzerus-file-id: owned\nzerus-file-name: Original.txt\nzerus-file-kind: vault\nzerus-file-path: Work/files/original.txt\nzerus-file-managed: true\n---\n# Doomed\n");

    [Theory]
    [InlineData("none")]
    [InlineData("named")]
    [InlineData("unreadable")]
    public void PermanentNoteDeletionKeepsManagedFilesThatARecoveryDraftNames(string draft)
    {
        TrashedFileNote();
        Text("Work/files/original.txt", "Original file");
        if (draft == "named") Draft("note.json", "{\"body\":\"[Original](Work\\/files\\/original.txt)\"}");
        if (draft == "unreadable") Draft("note.json", "{");
        using (HistoryMaintenance.UseDraftFoldersForTest(_folder))
        {
            var plan = NoteTrash.Prepare(_root, RevisionTrash.Snapshot(_root), [".trash/Work/Note.md"]);
            Assert.Equal(draft == "none", plan.RemovedFiles.Contains("Work/files/original.txt"));
            Assert.Equal(draft != "none", plan.RetainedFiles.Contains("Work/files/original.txt"));
            NoteTrash.Apply(_root, plan);
        }
        Assert.False(File.Exists(Full(".trash/Work/Note.md")));
        Assert.Equal(draft != "none", File.Exists(Full("Work/files/original.txt")));
    }

    [Fact]
    public void ADraftWrittenAfterTheReviewRefusesPermanentDeletion()
    {
        TrashedFileNote();
        Text("Work/files/original.txt", "Original file");
        using (HistoryMaintenance.UseDraftFoldersForTest(_folder))
        {
            var plan = NoteTrash.Prepare(_root, RevisionTrash.Snapshot(_root), [".trash/Work/Note.md"]);
            Assert.Contains("Work/files/original.txt", plan.RemovedFiles);
            Draft("later.json", "{\"body\":\"[Original](Work\\/files\\/original.txt)\"}");
            var error = Assert.Throws<NoteOperationException>(() => NoteTrash.Apply(_root, plan));
            Assert.Equal("Recovery drafts changed. Reload the history review before removing files.", error.Message);
        }
        Assert.True(File.Exists(Full(".trash/Work/Note.md")));
        Assert.True(File.Exists(Full("Work/files/original.txt")));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("named")]
    [InlineData("unreadable")]
    public void ImageRemovalKeepsAFileThatARecoveryDraftNames(string draft)
    {
        Disk("assets/plot.png", Png);
        Text("Work/Note.md", "---\nzerus-id: image-note\n---\nBefore\n\n![Caption](../assets/plot.png)\n");
        if (draft == "named") Draft("note.json", "{\"body\":\"![Caption](..\\/assets\\/plot.png)\"}");
        if (draft == "unreadable") Draft("note.json", "{");
        using (HistoryMaintenance.UseDraftFoldersForTest(_folder))
        {
            var snapshot = ImageLifecycle.Snapshot(_root);
            var image = InlineImages.Occurrences(snapshot.NoteBody("Work/Note.md")!)[0];
            var plan = ImageLifecycle.PrepareRemove(_root, snapshot, "Work/Note.md", image);
            Assert.Equal(draft == "none", plan.Files.Count > 0);
            ImageLifecycle.Apply(_root, plan);
        }
        Assert.Equal(draft != "none", File.Exists(Full("assets/plot.png")));
        Assert.Equal(draft == "none", File.Exists(Full(".trash/assets/plot.png")));
    }

    [Fact]
    public void FolderPropertyChangesRefuseANoteWithARetainedDraft()
    {
        Text(".zerus/properties.json", "{\"Projects\":[{\"name\":\"Status\",\"type\":\"text\"}]}");
        Text("Projects/A.md", "---\nStatus: Open\n---\n# A\n");
        var before = File.ReadAllText(Full("Projects/A.md"));
        var review = SchemaMaintenance.Prepare(SchemaSnapshot.Load(_root), "Projects", "Status", null, () => Guid.NewGuid().ToString());
        Assert.Contains(review.NoteChanges, change => change.Path == "Projects/A.md");
        var drafts = new NoteDrafts(_folder);
        drafts.Checkpoint(_root, "Projects/A.md", before, "# A\nUnsaved\n", WindowA);
        var error = Assert.Throws<NoteOperationException>(() => SchemaMaintenance.Apply(review, drafts));
        Assert.Equal("A retained draft exists for Projects/A.md. Resolve or export it before changing folder definitions.", error.Message);
        Assert.Equal(before, File.ReadAllText(Full("Projects/A.md")));
        drafts.Remove(_root, "Projects/A.md", WindowA);
        SchemaMaintenance.Apply(review, drafts);
        Assert.DoesNotContain("Status", File.ReadAllText(Full("Projects/A.md")), StringComparison.Ordinal);
    }

    [Fact]
    public void CliMetadataRefusesANoteWithARetainedDraft()
    {
        Text("A.md", "# A\n");
        var review = CliMetadata.Prepare(_root);
        var paths = review.NoteChanges.Select(change => change.Path).ToList();
        Assert.Contains("A.md", paths);
        var drafts = new NoteDrafts(_folder);
        drafts.Checkpoint(_root, "A.md", "# A\n", "# A\nUnsaved\n", WindowA);
        var error = Assert.Throws<NoteOperationException>(() => CliMetadata.Apply(review, () => NoteDraftGuards.Refuse(drafts, _root, paths, NoteDraftGuards.CliMetadata)));
        Assert.Equal("A retained note draft exists for A.md. Save or resolve it before preparing CLI metadata.", error.Message);
        Assert.Equal("# A\n", File.ReadAllText(Full("A.md")));
    }

    [Fact]
    public void AWindowNeverAdoptsOrDeletesTheDraftOfAnotherLiveWindow()
    {
        var drafts = new NoteDrafts(_folder);
        const string saved = "# Plan\n";
        drafts.Checkpoint(_root, "Plan.md", saved, "# Plan\nFrom A\n", WindowA);
        // Window B opens the note while A is live: A's draft is not resumed.
        var live = new HashSet<string>(StringComparer.Ordinal) { WindowA };
        var recovery = drafts.Recover(_root, "Plan.md", saved, live);
        Assert.Null(recovery.Body);
        Assert.Empty(recovery.Adopted);
        // Once A has closed, B adopts it; if A came back before B saved, B's save keeps it.
        var adopted = drafts.Recover(_root, "Plan.md", saved, new HashSet<string>(StringComparer.Ordinal));
        Assert.Equal("# Plan\nFrom A\n", adopted.Body);
        drafts.Checkpoint(_root, "Plan.md", saved, "# Plan\nFrom B\n", WindowB);
        drafts.Remove(_root, "Plan.md", WindowB, adopted.Adopted, live);
        Assert.Equal(WindowA, Assert.Single(drafts.Snapshot(_root).Records).WindowId);
        drafts.Remove(_root, "Plan.md", WindowB, adopted.Adopted, new HashSet<string>(StringComparer.Ordinal));
        Assert.Empty(drafts.Snapshot(_root).Records);
    }
}
