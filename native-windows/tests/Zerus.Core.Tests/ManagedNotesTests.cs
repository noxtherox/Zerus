using System.Text;
using Zerus.Core.Collections;
using Zerus.Core.Links;
using Zerus.Core.Properties;

namespace Zerus.Core.Tests;

/// <summary>
/// Saved links and file notes as ordinary collection members
/// (MacNoteCollection.filter over the Mac's inventory, which includes
/// <c>.zerus/links</c> and <c>.zerus/files</c>), the sidebar's folder counts
/// (MacWorkspace.noteCount) and the inspector's history issue.
/// </summary>
public sealed class ManagedNotesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-managed-{Guid.CreateVersion7()}");

    public ManagedNotesTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string relative, string text)
    {
        var full = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, Encoding.UTF8.GetBytes(text));
    }

    private const string Link = "---\nzerus-id: 00000000-0000-4000-8000-000000000001\nzerus-link-id: 00000000-0000-4000-8000-000000000001\nzerus-link-url: https://example.com/\n---\n# Example\n\n<https://example.com/>\n";
    private const string Hub = "---\nzerus-file-id: 00000000-0000-4000-8000-000000000002\nzerus-file-kind: vault\nzerus-file-path: assets/a.pdf\nzerus-file-name: a.pdf\n---\n# A\n";

    [Fact]
    public void ScanReadsManagedFoldersOnly()
    {
        Write("Notes/plain.md", "# Plain\n");
        Write(".zerus/links/a.md", Link);
        Write(".zerus/files/nested/b.md", "# B\n");
        Write(".trash/.zerus/links/c.md", Link.Replace("Example", "Trashed", StringComparison.Ordinal));
        Write(".zerus/links/.hidden.md", "# Hidden\n");
        Write(".zerus/links/readme.txt", "not a note");
        Write(".zerus/views.json", "{}");
        File.WriteAllBytes(Path.Combine(_root, ".zerus", "links", "bad.md"), [0xFF, 0xFE, 0x00]);

        var unreadable = new List<string>();
        var notes = ManagedNotes.Scan(_root, (path, _) => unreadable.Add(path));

        Assert.Equal([".zerus/links/a.md", ".zerus/files/nested/b.md", ".trash/.zerus/links/c.md"], notes.Select(note => note.Path));
        Assert.Equal([".zerus/links/bad.md"], unreadable);
        Assert.True(ManagedNotes.Contains(".trash/.zerus/files/x.md"));
        Assert.False(ManagedNotes.Contains(".zerus/views.json/x.md"));
        Assert.False(ManagedNotes.Contains("Notes/plain.md"));
    }

    [Fact]
    public void LinksFilesAndTrashListManagedNotesLikeTheMac()
    {
        Write("Notes/plain.md", "# Plain\n");
        Write("Notes/filed-hub.md", Hub);
        Write(".zerus/links/a.md", Link);
        Write(".zerus/files/b.md", Hub);
        Write(".trash/.zerus/links/c.md", Link);
        var all = Vault.Scan(_root).Concat(ManagedNotes.Scan(_root)).ToList();
        var filters = new CollectionFilters();

        List<string> Paths(string destination) => CollectionMembership.Select(all, destination, folderCollection: false, filters).Select(note => note.Path).Order(StringComparer.Ordinal).ToList();

        Assert.Equal([".zerus/links/a.md"], Paths(CollectionMembership.Links));
        Assert.Equal([".zerus/files/b.md", "Notes/filed-hub.md"], Paths(CollectionMembership.Files));
        Assert.Equal([".trash/.zerus/links/c.md"], Paths(CollectionMembership.Trash));
        Assert.Equal(["Notes/filed-hub.md", "Notes/plain.md"], Paths(CollectionMembership.AllNotes));
    }

    [Fact]
    public void FolderCountsIncludeArchivedNotesButNotTrashOrManagedNotes()
    {
        Write("Work/a.md", "# A\n");
        Write("Work/Projects/b.md", "---\nzerus-archived: true\n---\n# B\n");
        Write(".trash/Work/c.md", "# C\n");
        Write("root.md", "# Root\n");
        Write(".zerus/links/a.md", Link);
        var notes = Vault.Scan(_root).Concat(ManagedNotes.Scan(_root));

        var counts = FolderCounts.Count(notes);

        Assert.Equal(2, counts["Work"]);
        Assert.Equal(1, counts["Work/Projects"]);
        Assert.False(counts.ContainsKey(".trash"));
        Assert.False(counts.ContainsKey(".zerus"));
        Assert.False(counts.ContainsKey(""));
    }

    [Fact]
    public void HistoryIssueReportsUnreadableHistoryOnly()
    {
        Write("Notes/a.md", "---\nzerus-id: 00000000-0000-4000-8000-000000000003\n---\n# A\n");
        Write("Notes/plain.md", "# Plain\n");
        Assert.Null(InspectorData.HistoryIssue(_root, "Notes/a.md"));
        Assert.Null(InspectorData.HistoryIssue(_root, "Notes/plain.md"));

        Write(".zerus/history-settings.json", "{\"enabled\": \"yes\"}");
        Assert.Equal("History settings are unsupported. The original settings are preserved.", InspectorData.HistoryIssue(_root, "Notes/a.md"));
        Assert.Equal("The note no longer exists.", InspectorData.HistoryIssue(_root, "Notes/missing.md"));
    }
}
