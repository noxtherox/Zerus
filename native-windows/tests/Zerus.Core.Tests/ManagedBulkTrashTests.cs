using System.Text;
using Zerus.Core.Bulk;
using Zerus.Core.Cleanup;
using Zerus.Core.Links;

namespace Zerus.Core.Tests;

/// <summary>
/// Selection-mode Move and Edit properties, and Empty Trash, on saved links
/// and file notes (the managed notes under <c>.zerus/links</c> and
/// <c>.zerus/files</c>, as NativeBulkActions and NativeNoteTrash treat them).
/// </summary>
public sealed class ManagedBulkTrashTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-managed-bulk-{Guid.CreateVersion7()}");
    private int _ids;

    public ManagedBulkTrashTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllBytes(Full(relative), Encoding.UTF8.GetBytes(text));
    }

    private string Read(string relative) => Encoding.UTF8.GetString(File.ReadAllBytes(Full(relative)));

    private bool Exists(string relative) => File.Exists(Full(relative));

    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private const string FileNote = "---\nzerus-id: doc-note\nzerus-file-id: doc\nzerus-file-name: Report.pdf\nzerus-file-kind: vault\nzerus-file-path: .zerus/attachments/doc/Report.pdf\nzerus-file-managed: true\n---\n# Report notes\n\nReading notes.\n";

    private const string LinkNote = "---\nzerus-id: link-a\nzerus-link-id: link-a\nzerus-link-url: \"https:\\/\\/example.com\\/a\"\n---\n# Example A\n\n<https://example.com/a>\n";

    private void Managed()
    {
        Write(".zerus/links/link-a.md", LinkNote);
        Write(SavedLinks.IndexPath, "[\n  \".zerus\\/links\\/link-a.md\"\n]");
        Write(".zerus/files/report.md", FileNote);
        Write(".zerus/attachments/doc/Report.pdf", "%PDF-1.4 report");
        Write("Projects/Plan.md", "---\nzerus-id: plan\n---\n# Plan\n");
    }

    private BulkSnapshot Snapshot() => BulkSnapshot.Load(_root, Vault.Scan(_root));

    [Fact]
    public void BulkMoveFilesSavedLinksAndFileNotesAndDropsTheIndexEntry()
    {
        Managed();
        var review = NoteMoveBatch.Prepare(_root, [".zerus/links/link-a.md", ".zerus/files/report.md"], "Projects");
        Assert.Empty(review.Skipped);
        // Moves keep the file name (Apple prepareMove).
        Assert.Equal(["Projects/link-a.md", "Projects/report.md"], review.Moves.Select(move => move.Destination).Order(StringComparer.Ordinal));
        var result = NoteMoveBatch.Apply(review);
        Assert.Empty(result.Failed);
        Assert.False(Exists(".zerus/links/link-a.md"));
        Assert.False(Exists(".zerus/files/report.md"));
        // The link keeps its ID (still in Links) and leaves the unfiled index.
        Assert.Equal(LinkNote, Read("Projects/link-a.md"));
        Assert.Empty(SavedLinks.ReadIndex(_root));
        // The file note keeps its connection; the managed copy stays put.
        Assert.Equal(FileNote, Read("Projects/report.md"));
        Assert.Equal("%PDF-1.4 report", Read(".zerus/attachments/doc/Report.pdf"));

        // Undo puts both back, and the link back in the index.
        NoteMoveBatch.ApplyHistory(NoteMoveBatch.PrepareHistory(_root, result.UndoRecord!.Id, undo: true));
        Assert.Equal(LinkNote, Read(".zerus/links/link-a.md"));
        Assert.Equal(FileNote, Read(".zerus/files/report.md"));
        Assert.Equal([".zerus/links/link-a.md"], SavedLinks.ReadIndex(_root));
        Assert.False(Exists("Projects/link-a.md"));
    }

    [Fact]
    public void BulkPropertiesEditFileNotesAndFiledLinksButNotUnfiledLinks()
    {
        Managed();
        Write("Projects/Filed link.md", LinkNote.Replace("link-a", "link-b", StringComparison.Ordinal));
        // Definitions apply by folder (NativePropertyDefinition.effective): file notes use .zerus/files.
        Write(".zerus/properties.json", """{".zerus/files":[{"name":"Status","type":"text"}],"Projects":[{"name":"Status","type":"text"}]}""");
        var mutation = new BulkMutation(Properties: [new BulkPropertyChange("Status", Value: BulkValue.FromText("Read"))]);
        var plan = Snapshot().Plan([".zerus/files/report.md", "Projects/Filed link.md", ".zerus/links/link-a.md"], mutation, Now, () => $"NEW-{++_ids}");
        var issue = Assert.Single(plan.Issues);
        Assert.Equal(".zerus/links/link-a.md", issue.Path);
        Assert.Equal([".zerus/files/report.md", "Projects/Filed link.md"], plan.ChangedNotes.Order(StringComparer.Ordinal));
        BulkActions.Apply(_root, plan);
        var file = Read(".zerus/files/report.md");
        Assert.Matches("\nStatus: \"?Read\"?\n", file);
        Assert.Contains("zerus-file-path: .zerus/attachments/doc/Report.pdf\n", file, StringComparison.Ordinal);
        Assert.Matches("\nStatus: \"?Read\"?\n", Read("Projects/Filed link.md"));
        Assert.Equal(LinkNote, Read(".zerus/links/link-a.md"));
        // Pin and Archive reach them too; the index is never rewritten.
        var index = Read(SavedLinks.IndexPath);
        BulkActions.Apply(_root, Snapshot().Plan([".zerus/files/report.md"], new BulkMutation(Pinned: true), Now, () => $"NEW-{++_ids}"));
        Assert.Contains("zerus-pinned: true", Read(".zerus/files/report.md"), StringComparison.Ordinal);
        Assert.Equal(index, Read(SavedLinks.IndexPath));

        var record = Snapshot().Records.Single(item => item.Label == "Update properties");
        BulkActions.Apply(_root, Snapshot().Transition(record.Id, undo: true, Now));
        Assert.DoesNotContain("Status:", Read(".zerus/files/report.md"), StringComparison.Ordinal);
        Assert.DoesNotContain("Status:", Read("Projects/Filed link.md"), StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyTrashDeletesTrashedLinksAndFileNotes()
    {
        Managed();
        // Trash both the way the app does.
        SavedLinks.Trash(_root, ".zerus/links/link-a.md", LinkNote);
        NoteOperations.ToggleTrash(_root, ".zerus/files/report.md", Metadata.ContentRevision(FileNote));
        Assert.True(Exists(".trash/.zerus/links/link-a.md"));
        Assert.True(Exists(".trash/.zerus/files/report.md"));
        Assert.Empty(SavedLinks.ReadIndex(_root));

        var plan = NoteTrash.PrepareEmptyTrash(_root)!;
        Assert.Equal([".trash/.zerus/files/report.md", ".trash/.zerus/links/link-a.md"], plan.DeletedNotes);
        // NativeNoteTrash collects hidden managed files only under .zerus/files:
        // a file note's .zerus/attachments copy is kept, as on iPhone and Mac.
        Assert.Empty(plan.RemovedFiles);
        NoteTrash.Apply(_root, plan);
        Assert.False(Exists(".trash/.zerus/links/link-a.md"));
        Assert.False(Exists(".trash/.zerus/files/report.md"));
        Assert.Equal("%PDF-1.4 report", Read(".zerus/attachments/doc/Report.pdf"));
        Assert.Equal("[\n\n]", Read(SavedLinks.IndexPath));
        Assert.True(Exists("Projects/Plan.md"));
        Assert.Null(NoteTrash.PrepareEmptyTrash(_root));
    }

    [Fact]
    public void EmptyTrashRemovesAnUnusedVaultFileUnderFilesButKeepsAUsedOne()
    {
        Managed();
        // A vault-file connection whose managed file lives in .zerus/files is collected.
        var unused = "---\nzerus-id: unused\nzerus-file-id: u\nzerus-file-name: Unused.txt\nzerus-file-kind: vault\nzerus-file-path: .zerus/files/Unused.txt\nzerus-file-managed: true\n---\n# Unused\n";
        var used = unused.Replace("unused", "used", StringComparison.Ordinal).Replace("Unused", "Used", StringComparison.Ordinal);
        Write(".zerus/files/unused.md", unused);
        Write(".zerus/files/Unused.txt", "unused bytes");
        Write(".zerus/files/used.md", used);
        Write(".zerus/files/Used.txt", "used bytes");
        Write("Projects/Reader.md", "# Reader\nSee [Used](../.zerus/files/Used.txt).\n");
        NoteOperations.ToggleTrash(_root, ".zerus/files/unused.md", Metadata.ContentRevision(unused));
        NoteOperations.ToggleTrash(_root, ".zerus/files/used.md", Metadata.ContentRevision(used));
        var plan = NoteTrash.PrepareEmptyTrash(_root)!;
        Assert.Equal([".trash/.zerus/files/unused.md", ".trash/.zerus/files/used.md"], plan.DeletedNotes);
        Assert.Equal([".zerus/files/Unused.txt"], plan.RemovedFiles);
        Assert.Equal([".zerus/files/Used.txt"], plan.RetainedFiles);
        NoteTrash.Apply(_root, plan);
        Assert.False(Exists(".zerus/files/Unused.txt"));
        Assert.Equal("used bytes", Read(".zerus/files/Used.txt"));
    }
}
