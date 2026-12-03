using System.Text;
using Zerus.Core.Cleanup;
using Zerus.Core.History;

namespace Zerus.Core.Tests;

/// <summary>The Images manager's vault image files list and moving unused
/// files to Recently Deleted (Windows; the Apple apps list one note's images).</summary>
public sealed class ImageInventoryTests : IDisposable
{
    private static readonly byte[] Png = [137, 80, 78, 71, 1, 2, 3];
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-images-{Guid.CreateVersion7()}");
    private readonly string _origin = HistoryOrigin.StoragePath;

    public ImageInventoryTests()
    {
        Directory.CreateDirectory(_root);
        HistoryOrigin.StoragePath = Path.Combine(_root, "..", Path.GetFileName(_root) + "-origin.json");
    }

    public void Dispose()
    {
        HistoryOrigin.StoragePath = _origin;
        Directory.Delete(_root, recursive: true);
    }

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Disk(string relative, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllBytes(Full(relative), bytes);
    }

    private void Text(string relative, string text) => Disk(relative, Encoding.UTF8.GetBytes(text));

    [Fact]
    public void PreviewReadsLocalAndDeletedImagesInsideTheVaultOnly()
    {
        Text("Work/Plan.md", "# Plan\n![Chart](../assets/chart%20one.png)\n");
        Disk("assets/chart one.png", Png);
        Assert.True(ImageLifecycle.CanPreview("assets/x.png"));
        Assert.False(ImageLifecycle.CanPreview("https://example.com/x.png"));
        Assert.False(ImageLifecycle.CanPreview(""));
        Assert.Equal(Png, ImageLifecycle.PreviewBytes(_root, "Work/Plan.md", "../assets/chart%20one.png"));
        Assert.Throws<NoteOperationException>(() => ImageLifecycle.PreviewBytes(_root, "Work/Plan.md", "https://example.com/x.png"));
        Assert.Throws<NoteOperationException>(() => ImageLifecycle.PreviewBytes(_root, "Work/Plan.md", "missing.png"));
        // A file outside the vault is never read.
        var outside = Path.Combine(Path.GetDirectoryName(_root)!, Path.GetFileName(_root) + "-outside.png");
        File.WriteAllBytes(outside, Png);
        try
        {
            Assert.Throws<NoteOperationException>(() => ImageLifecycle.PreviewBytes(_root, "Plan.md", "../" + Path.GetFileName(outside)));
        }
        finally
        {
            File.Delete(outside);
        }
        Disk(".trash/assets/old.png", [9, 9]);
        var deleted = new TrashedImage("id", "old.png", "assets/old.png", ".trash/assets/old.png", "2026-01-01T00:00:00Z", null, null);
        Assert.Equal([9, 9], ImageLifecycle.PreviewTrashed(_root, deleted));
        Assert.Throws<NoteOperationException>(() => ImageLifecycle.PreviewTrashed(_root, deleted with { TrashPath = ".trash/assets/none.png" }));
    }

    [Fact]
    public void ListsVisibleImagesWithTheirNotesAndFlagsUnusedOnes()
    {
        Text("Work/Plan.md", "# Plan\n![Chart](../assets/chart.png)\n[Logo file](assets/logo%20one.png)\n");
        Text("Inbox.md", "# Inbox\n![Same chart](assets/chart.png)\n");
        Text("Props.md", "---\ncover: assets/cover.jpg\n---\n# Props\n");
        Disk("assets/chart.png", Png);
        Disk("Work/assets/logo one.png", Png);
        Disk("assets/cover.jpg", Png);
        Disk("assets/unused.webp", Png);
        Disk(".trash/assets/old.png", Png);
        Disk(".zerus/attachments/x.png", Png);
        Text("assets/readme.txt", "not an image");

        var snapshot = ImageLifecycle.Snapshot(_root);
        var images = ImageLifecycle.VaultImages(_root, snapshot);
        Assert.Equal(["Work/assets/logo one.png", "assets/chart.png", "assets/cover.jpg", "assets/unused.webp"], images.Select(image => image.Path));
        Assert.Equal(["Inbox.md", "Work/Plan.md"], images.Single(image => image.Path == "assets/chart.png").Notes);
        Assert.Equal(["Work/Plan.md"], images.Single(image => image.Path == "Work/assets/logo one.png").Notes);
        var cover = images.Single(image => image.Path == "assets/cover.jpg");
        Assert.True(cover.Used);
        Assert.True(cover.KeptByOtherData);
        var unused = images.Single(image => image.Path == "assets/unused.webp");
        Assert.False(unused.Used);
        Assert.Equal(Png.Length, unused.Size);
    }

    [Fact]
    public void UnusedFilesMoveToRecentlyDeletedAndRestoreWithoutANote()
    {
        Text("Inbox.md", "# Inbox\n![Chart](assets/chart.png)\n");
        Disk("assets/chart.png", Png);
        Disk("assets/unused.png", Png);
        Disk(".trash/assets/unused.png", [1]);
        var snapshot = ImageLifecycle.Snapshot(_root);

        Assert.Throws<NoteOperationException>(() => ImageLifecycle.PrepareTrashUnused(_root, snapshot, ["assets/chart.png"]));
        Assert.Throws<NoteOperationException>(() => ImageLifecycle.PrepareTrashUnused(_root, snapshot, ["Inbox.md"]));

        var plan = ImageLifecycle.PrepareTrashUnused(_root, snapshot, ["assets/unused.png"], () => "ABC-1", new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
        Assert.Equal(["assets/unused.png", ".trash/assets/unused-2.png"], plan.Files);
        Assert.Empty(plan.NotesChanged);
        ImageLifecycle.Apply(_root, plan);
        Assert.False(File.Exists(Full("assets/unused.png")));
        Assert.Equal(Png, File.ReadAllBytes(Full(".trash/assets/unused-2.png")));
        Assert.Equal("[\n  {\n    \"deletedAt\" : \"2026-12-02T10:00:00Z\",\n    \"id\" : \"abc-1\",\n    \"name\" : \"unused.png\",\n    \"originalPath\" : \"assets/unused.png\",\n    \"trashPath\" : \".trash/assets/unused-2.png\"\n  }\n]",
            File.ReadAllText(Full(ImageTrashIndex.FilePath)));

        var restored = ImageLifecycle.PrepareRestore(_root, ImageLifecycle.Snapshot(_root), "abc-1", reattach: true);
        Assert.Empty(restored.NotesChanged);
        ImageLifecycle.Apply(_root, restored);
        Assert.Equal(Png, File.ReadAllBytes(Full("assets/unused.png")));
        Assert.Empty(ImageLifecycle.TrashIndex(_root).Entries);

        // Undo of a move restores the file too.
        var again = ImageLifecycle.PrepareTrashUnused(_root, ImageLifecycle.Snapshot(_root), ["assets/unused.png"]);
        ImageLifecycle.Apply(_root, again);
        ImageLifecycle.Apply(_root, ImageLifecycle.PrepareUndo(_root, again));
        Assert.Equal(Png, File.ReadAllBytes(Full("assets/unused.png")));
    }
}
