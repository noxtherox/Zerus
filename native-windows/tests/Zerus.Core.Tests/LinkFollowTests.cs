using Zerus.Core.Links;
using Zerus.Core.Search;

namespace Zerus.Core.Tests;

/// <summary>Following links (MacWorkspace.follow), reopening search results
/// (openSearchNote), saved-link editing (editorBody/changedEditor) and
/// editable text attachments (MacFilePreviewDraft).</summary>
public sealed class LinkFollowTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-link-follow-{Guid.CreateVersion7()}");

    public LinkFollowTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private ScannedNote Note(string path, string content, bool archived = false)
    {
        var full = Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return new ScannedNote(null, path, full, Path.GetFileNameWithoutExtension(path), content, false, archived, "r", 0, new());
    }

    private void File_(string path, string text = "x")
    {
        var full = Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    [Fact]
    public void ArchivedNotesResolveAndAreNeverOfferedAgain()
    {
        var current = Note("Work/Today.md", "# Today\n");
        var archived = Note("Old/Plan.md", "---\nzerus-archived: true\n---\n# Plan\n", archived: true);
        Note(".trash/Gone.md", "# Gone\n");
        List<ScannedNote> notes = [current, archived, Note(".trash/Plan copy.md", "# Plan\n")];

        var plan = NoteLinkResolver.Resolve("Plan", true, current.Path, current.Content, _root, notes);
        Assert.Equal(NoteLinkAction.Note, plan.Action);
        Assert.Same(archived, plan.Note);
        Assert.Same(archived, NoteLinkResolver.Unique("Plan", notes));
        // Only a Trash copy: the title is free, so it is offered (the Trash never resolves).
        var gone = NoteLinkResolver.Resolve("Gone", true, current.Path, current.Content, _root, [current, Note(".trash/Gone.md", "# Gone\n")]);
        Assert.Equal(new NoteLinkResult(NoteLinkAction.OfferCreate, "Gone"), gone);
        // Creating it would find the archived note instead of writing a duplicate.
        Assert.Equal("Old/Plan.md", NoteOperations.CreateLinkTarget(_root, notes, "Plan", "Work"));
    }

    [Fact]
    public void AmbiguousAndMissingLinksMatchTheMacMessages()
    {
        var current = Note("Today.md", "# Today\n");
        List<ScannedNote> notes = [current, Note("A/Plan.md", "# Plan\n"), Note("B/Plan.md", "# Plan\n", archived: true)];
        Assert.Equal(new NoteLinkResult(NoteLinkAction.Problem, "This note link matches more than one note. Use a stable note link."), NoteLinkResolver.Resolve("Plan", true, current.Path, current.Content, _root, notes));
        Assert.Null(NoteLinkResolver.Unique("Plan", notes));
        // Paths and stable ids are not offered as new titles.
        Assert.Equal(new NoteLinkResult(NoteLinkAction.Problem, "This note link could not be found in the current vault."), NoteLinkResolver.Resolve("Nowhere/Plan", true, current.Path, current.Content, _root, notes));
        Assert.Equal(NoteLinkAction.Problem, NoteLinkResolver.Resolve("zerus:missing", true, current.Path, current.Content, _root, notes).Action);
        Assert.Equal(new NoteLinkResult(NoteLinkAction.OfferCreate, "Ideas"), NoteLinkResolver.Resolve("Ideas", true, current.Path, current.Content, _root, notes));
        // A path match wins over a title, and a heading fragment is split off.
        var exact = NoteLinkResolver.Resolve("A/Plan#Next steps", true, current.Path, current.Content, _root, notes);
        Assert.Equal("A/Plan.md", exact.Note!.Path);
        Assert.Equal("Next steps", exact.Heading);
    }

    [Fact]
    public void RelativeMarkdownLinksResolveFromTheCurrentNoteFirst()
    {
        var current = Note("Work/Today.md", "# Today\n");
        var sibling = Note("Folder/Note.md", "# Shared\n");
        var other = Note("Work/Folder/Note.md", "# Shared\n");
        List<ScannedNote> notes = [current, sibling, other];

        var up = NoteLinkResolver.Resolve("../Folder/Note.md#Next%20steps", false, current.Path, current.Content, _root, notes);
        Assert.Equal(NoteLinkAction.Note, up.Action);
        Assert.Same(sibling, up.Note);
        Assert.Equal("Next steps", up.Heading);
        // Relative to the note first, then the vault root.
        Assert.Same(other, NoteLinkResolver.Resolve("Folder/Note.md", false, current.Path, current.Content, _root, notes).Note);
        Assert.Same(sibling, NoteLinkResolver.Resolve("Folder/Note.md", false, "Today.md", "", _root, notes).Note);
        // A title shared by two notes is refused when no relative path names one.
        Assert.Equal(NoteLinkResolver.AmbiguousMessage, NoteLinkResolver.Resolve("Shared", true, current.Path, current.Content, _root, notes).Value);
    }

    [Fact]
    public void LocalFilesAttachmentsWebAndHeadings()
    {
        File_("Work/assets/report.pdf");
        File_("assets/photo.png");
        File_("Work/data.csv");
        var content = "---\nzerus-attachments: ['{\"id\":\"backup\",\"name\":\"Report\",\"kind\":\"vault\",\"path\":\"Work/assets/report.pdf\"}']\n---\n# Today\n";
        var current = Note("Work/Today.md", content);
        List<ScannedNote> notes = [current];

        var csv = NoteLinkResolver.Resolve("data.csv", false, current.Path, content, _root, notes);
        Assert.Equal(NoteLinkAction.File, csv.Action);
        Assert.Equal(Path.Combine(_root, "Work", "data.csv"), csv.Value);
        Assert.Equal(Path.Combine(_root, "assets", "photo.png"), NoteLinkResolver.Resolve("assets/photo.png", false, current.Path, content, _root, notes).Value);
        Assert.Equal(new NoteLinkResult(NoteLinkAction.Attachment, "Work/assets/report.pdf"), NoteLinkResolver.Resolve("zerus-attachment:backup", false, current.Path, content, _root, notes));
        Assert.NotEqual(NoteLinkAction.Attachment, NoteLinkResolver.Resolve("zerus-attachment:other", false, current.Path, content, _root, notes).Action);
        foreach (var web in new[] { "https://example.com", "HTTP://example.com", "mailto:a@b.c", "tel:+351123" })
        {
            Assert.Equal(new NoteLinkResult(NoteLinkAction.Web, web), NoteLinkResolver.Resolve(web, false, current.Path, content, _root, notes));
        }
        Assert.Equal(new NoteLinkResult(NoteLinkAction.Heading, "Next steps"), NoteLinkResolver.Resolve("#Next%20steps", false, current.Path, content, _root, notes));
        Assert.Equal(new NoteLinkResult(NoteLinkAction.Heading, "Next"), NoteLinkResolver.Resolve("#Next", true, current.Path, content, _root, notes));
        // A Markdown file that isn't a note is not previewed; a fragment note link resolves by title.
        File_("Work/loose.md");
        Assert.NotEqual(NoteLinkAction.File, NoteLinkResolver.Resolve("loose.md", false, current.Path, content, _root, notes).Action);
        var fragment = NoteLinkResolver.Resolve("#zerus-note:" + Uri.EscapeDataString("Today|label"), false, current.Path, content, _root, notes);
        Assert.Same(current, fragment.Note);
    }

    [Fact]
    public void StableLinksAndSearchResultsFollowTheStableId()
    {
        var moved = Note("New/Renamed.md", "---\nzerus-id: \"abc\"\n---\n# Renamed\n");
        List<ScannedNote> notes = [moved, Note("Other.md", "# Other\n")];
        Assert.Same(moved, NoteLinkResolver.Resolve("zerus:abc", true, null, null, _root, notes).Note);
        Assert.Same(moved, SearchNoteOpen.Resolve(notes, "Old/Plan.md", "abc"));
        Assert.Equal("Other.md", SearchNoteOpen.Resolve(notes, "Other.md", null)!.Path);
        Assert.Null(SearchNoteOpen.Resolve(notes, "Gone.md", null));
        // Two notes with the id, or only a Trash copy: the result changed.
        Assert.Null(SearchNoteOpen.Resolve([moved, Note("Copy.md", moved.Content)], "New/Renamed.md", "abc"));
        Assert.Null(SearchNoteOpen.Resolve([Note(".trash/Renamed.md", moved.Content)], "New/Renamed.md", "abc"));
        Assert.Equal("This result changed. Refresh search before opening it.", SearchNoteOpen.ChangedMessage);
    }

    [Fact]
    public void SavedLinkEditingHidesTheUrlParagraphAndWritesTheMacBytes()
    {
        const string header = "---\nzerus-id: \"l1\"\nzerus-link-id: \"l1\"\nzerus-link-url: \"https:\\/\\/example.com\\/read\"\n---\n";
        var content = header + "# Read later\n\n<https://example.com/read>\n\nMy notes\n";
        var (editing, editor) = SavedLinkEditing.For(".zerus/links/l1.md", content)!.Value;
        Assert.Equal(header + "# Read later\n\nMy notes\n", editor);
        // Unedited text writes back the same bytes.
        Assert.Equal(content, editing.ToDisk(".zerus/links/l1.md", editor));
        // An edit gets the managed card back after the title (NativeSavedLink.withURL).
        Assert.Equal(header + "# Read later\n\n<https://example.com/read>\n\nMy notes, edited\n", editing.ToDisk(".zerus/links/l1.md", header + "# Read later\n\nMy notes, edited\n"));
        // Ordinary notes are not saved links.
        Assert.Null(SavedLinkEditing.For("Note.md", "# Note\n\n<https://example.com/read>\n"));
    }

    [Fact]
    public void TextAttachmentsKeepTheirBomAndRefuseOutsideChanges()
    {
        var path = Path.Combine(_root, "notes.txt");
        File.WriteAllBytes(path, [0xEF, 0xBB, 0xBF, .. "Olá\r\nworld"u8]);
        Assert.True(TextFileDraft.Handles(path));
        Assert.True(TextFileDraft.Handles("a.MARKDOWN"));
        Assert.False(TextFileDraft.Handles("a.csv"));
        var draft = TextFileDraft.Load(path);
        Assert.Equal("Olá\r\nworld", draft.Text);
        var written = File.GetLastWriteTimeUtc(path);
        draft.Save(draft.Text);
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
        draft.Save("Olá\r\nworld!");
        Assert.Equal([0xEF, 0xBB, 0xBF, .. "Olá\r\nworld!"u8], File.ReadAllBytes(path));
        // Changed on disk since read: the draft stays, the file is untouched.
        File.WriteAllText(path, "outside");
        var error = Assert.Throws<NoteOperationException>(() => draft.Save("mine"));
        Assert.Equal("This file changed externally. Your draft remains open.", error.Message);
        Assert.Equal("outside", File.ReadAllText(path));
        // Without a BOM none is added; invalid UTF-8 is refused.
        var plain = TextFileDraft.Load(path);
        plain.Save("new");
        Assert.Equal("new"u8.ToArray(), File.ReadAllBytes(path));
        File.WriteAllBytes(path, [0x4F, 0x6C, 0xE1]);
        Assert.Equal(TextFileDraft.InvalidText, Assert.Throws<NoteOperationException>(() => TextFileDraft.Load(path)).Message);
    }
}
