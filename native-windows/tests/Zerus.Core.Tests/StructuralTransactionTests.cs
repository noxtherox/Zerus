using System.Text;
using Zerus.Core.Bulk;
using Zerus.Core.History;

namespace Zerus.Core.Tests;

/// <summary>Single-note moves and renames run as journaled transactions,
/// keep creation dates and record automatic history like the Mac
/// (MacWorkspace.move/rename/syncFileNameToTitle → applyTransaction →
/// includingAutomaticHistory; MacNoteMoves.retainMacMoveCreationDate;
/// MacAtomicFileWrite).</summary>
public sealed class StructuralTransactionTests : IDisposable
{
    private static readonly DateTime Old = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-structural-{Guid.CreateVersion7()}");
    private int _ids;

    public StructuralTransactionTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllBytes(Full(relative), NoteEdit.Utf8.GetBytes(text));
    }

    private string Read(string relative) => VaultFiles.ReadText(Full(relative));

    private string NextId() => $"new-id-{++_ids}";

    private string[] Records(string noteId)
    {
        var folder = Full(".zerus/history/notes/" + noteId);
        return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json") : [];
    }

    private string[] Journals()
    {
        var folder = Full(VaultTransaction.JournalFolder);
        return Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
    }

    [Fact]
    public void FailedMoveRollsBackEveryFileInsteadOfLeavingADuplicate()
    {
        Write("Work/Note.md", "---\nzerus-id: n\n---\n# Note\n");
        Write("Inbox/A.md", "[[Note]]\n");
        var plan = NoteMoves.PrepareMove(_root, Vault.Scan(_root), "Work/Note.md", "Archive/Note.md", NextId);
        // A reader without delete sharing blocks the atomic replace of A.md
        // after the destination was already created.
        using (new FileStream(Full("Inbox/A.md"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<SystemException>(() => NoteMoves.Apply(_root, plan));
        }
        Assert.False(File.Exists(Full("Archive/Note.md")));
        Assert.Equal("---\nzerus-id: n\n---\n# Note\n", Read("Work/Note.md"));
        Assert.Equal("[[Note]]\n", Read("Inbox/A.md"));
        Assert.Empty(Journals());

        NoteMoves.Apply(_root, plan);
        Assert.Equal("[[zerus:n|Note]]\n", Read("Inbox/A.md"));
        Assert.False(File.Exists(Full("Work/Note.md")));
        Assert.Empty(Journals());
    }

    [Fact]
    public void MoveAndRenameKeepTheOriginalCreationDate()
    {
        Write("Work/Note.md", "---\nzerus-id: n\n---\n# Note\n");
        File.SetCreationTimeUtc(Full("Work/Note.md"), Old);
        Assert.Empty(NoteMoves.Apply(_root, NoteMoves.PrepareMove(_root, Vault.Scan(_root), "Work/Note.md", "Archive/Note.md", NextId)));
        Assert.Equal(Old, File.GetCreationTimeUtc(Full("Archive/Note.md")));

        Assert.Empty(NoteMoves.Apply(_root, NoteMoves.PrepareRename(_root, Vault.Scan(_root), "Archive/Note.md", "Renamed", true, NextId)));
        Assert.Equal(Old, File.GetCreationTimeUtc(Full("Archive/Renamed.md")));
    }

    [Fact]
    public void MovesRecordHistoryForRewrittenNotesOnly()
    {
        Write("Work/Note.md", "---\nzerus-id: n\n---\n# Note\n");
        Write("Inbox/A.md", "---\nzerus-id: a\n---\n[[Note]]\n");
        Write("Inbox/Plain.md", "[[Note]]\n");
        NoteMoves.Apply(_root, NoteMoves.PrepareMove(_root, Vault.Scan(_root), "Work/Note.md", "Archive/Note.md", NextId));

        // The linking note: a "History started" baseline and the rewrite.
        var listing = NoteHistory.List(_root, "Inbox/A.md");
        Assert.Equal(2, listing.Versions.Count);
        Assert.Equal("---\nzerus-id: a\n---\n[[zerus:n|Note]]\n", listing.Versions[0].Content);
        Assert.Equal("desktop", listing.Versions[0].Source);
        Assert.Equal("---\nzerus-id: a\n---\n[[Note]]\n", listing.Versions[1].Content);
        Assert.Equal("History started", listing.Versions[1].Label);
        // The moved note was created and removed, not rewritten.
        Assert.Empty(Records("n"));
        // A note without a zerus-id has no history.
        Assert.Single(Directory.GetDirectories(Full(".zerus/history/notes")));
    }

    [Fact]
    public void RenameRecordsHistoryButMetadataOnlyChangesDoNot()
    {
        Write("Note.md", "---\nzerus-id: n\n---\n# Note\n\nBody\n");
        NoteMoves.Apply(_root, NoteMoves.PrepareRename(_root, Vault.Scan(_root), "Note.md", "New title", false, NextId));
        Assert.Equal(2, Records("n").Length);

        // Pinning changes only zerus-* keys: no new version (NativeHistory.stripped).
        var snapshot = BulkSnapshot.Load(_root, Vault.Scan(_root));
        BulkActions.Apply(_root, snapshot.Plan(["Note.md"], new BulkMutation(Pinned: true), DateTimeOffset.UtcNow, NextId));
        Assert.Contains("zerus-pinned: true", Read("Note.md"), StringComparison.Ordinal);
        Assert.Equal(2, Records("n").Length);
    }

    [Fact]
    public void HistoryOffStillAppliesTheChange()
    {
        Write(".zerus/history-settings.json", "{\"checkpointLimit\":null,\"enabled\":false}");
        Write("Note.md", "---\nzerus-id: n\n---\n# Note\n");
        NoteMoves.Apply(_root, NoteMoves.PrepareRename(_root, Vault.Scan(_root), "Note.md", "Other", false, NextId));
        Assert.Equal("---\nzerus-id: n\n---\n# Other\n", Read("Note.md"));
        Assert.Empty(Records("n"));
    }

    [Fact]
    public void AtomicWritesKeepTheCreationDate()
    {
        Write("Note.md", "one");
        File.SetCreationTimeUtc(Full("Note.md"), Old);
        NoteEdit.AtomicWrite(Full("Note.md"), "two", null);
        Assert.Equal("two", Read("Note.md"));
        Assert.Equal(Old, File.GetCreationTimeUtc(Full("Note.md")));

        VaultTransaction.Apply(_root, [new FileChange("Note.md", Encoding.UTF8.GetBytes("two"), Encoding.UTF8.GetBytes("three"))]);
        Assert.Equal("three", Read("Note.md"));
        Assert.Equal(Old, File.GetCreationTimeUtc(Full("Note.md")));

        // A new file gets a fresh date.
        VaultTransaction.Apply(_root, [new FileChange("New.md", null, Encoding.UTF8.GetBytes("new"))]);
        Assert.True(File.GetCreationTimeUtc(Full("New.md")) > Old.AddYears(10));
    }
}
