namespace Zerus.Core.Tests;

public sealed class NoteOperationsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-ops-{Guid.CreateVersion7()}");

    public NoteOperationsTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllText(Full(relative), text);
    }

    [Fact]
    public void NewNotesUseTheAppleTemplateAndNumberedNames()
    {
        var first = NoteOperations.CreateNote(_root, "Notes");
        var second = NoteOperations.CreateNote(_root, "Notes");
        var root = NoteOperations.CreateNote(_root, string.Empty, "A/B: c?");
        Assert.Equal("Notes/Untitled.md", first);
        Assert.Equal("Notes/Untitled 2.md", second);
        Assert.Equal("A-B- c-.md", root);
        var content = File.ReadAllText(Full(first));
        Assert.Matches("^---\nzerus-id: [0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[0-9a-f]{4}-[0-9a-f]{12}\n---\n#\n\n$", content);
        Assert.Equal("Untitled", Vault.ReadNote(_root, first).Title);
        Assert.Equal("# A/B: c?", File.ReadAllText(Full(root)).Split('\n')[3]);
        Assert.Throws<NoteOperationException>(() => NoteOperations.CreateNote(_root, "Notes", "  "));
    }

    [Fact]
    public void SuggestedFileNamesArePortable()
    {
        Assert.Equal("_CON", NoteOperations.SuggestedFileName("CON"));
        Assert.Equal("Untitled", NoteOperations.SuggestedFileName("..."));
        Assert.Equal("a-b", NoteOperations.SuggestedFileName(".a#b. "));
        var accented = NoteOperations.SuggestedFileName(new string('é', 200));
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(accented) <= 180);
        Assert.Equal(180, System.Text.Encoding.UTF8.GetByteCount(accented.Normalize(System.Text.NormalizationForm.FormD)));
    }

    [Fact]
    public void DefaultFolderPrefersSettingThenInboxThenNotes()
    {
        Assert.Equal("Notes", NoteOperations.DefaultNoteFolder(_root));
        Directory.CreateDirectory(Full("inbox"));
        Assert.Equal("inbox", NoteOperations.DefaultNoteFolder(_root));
        Write(".zerus/note-defaults.json", """{"version": 1, "defaultFolder": "Work/Projects"}""");
        Assert.Equal("Work/Projects", NoteOperations.DefaultNoteFolder(_root));
        Write(".zerus/note-defaults.json", """{"version": 1, "defaultFolder": ".hidden"}""");
        Assert.Equal("inbox", NoteOperations.DefaultNoteFolder(_root));
    }

    [Fact]
    public void TrashKeepsTheFolderAndRestoresWithSuffixes()
    {
        Write("Work/Note.md", "one");
        Write(".trash/Work/Note.md", "older");
        var trashed = NoteOperations.ToggleTrash(_root, "Work/Note.md", Metadata.ContentRevision("one"));
        Assert.Equal(".trash/Work/Note 2.md", trashed);
        Assert.False(File.Exists(Full("Work/Note.md")));
        Write("Work/Note 2.md", "taken");
        var restored = NoteOperations.ToggleTrash(_root, trashed, Metadata.ContentRevision("one"));
        Assert.Equal("Work/Note 2 2.md", restored);
        Assert.Equal("one", File.ReadAllText(Full(restored)));
        Assert.Throws<EditException>(() => NoteOperations.ToggleTrash(_root, restored, Metadata.ContentRevision("stale")));
    }

    [Theory]
    [InlineData("---\nzerus-id: x\n---\nBody", true, "---\nzerus-id: x\nzerus-pinned: true\n---\nBody")]
    [InlineData("---\r\nzerus-pinned: true # mine\r\ntitle: a\r\n---\r\n", false, "---\r\nzerus-pinned: false # mine\r\ntitle: a\r\n---\r\n")]
    [InlineData("---\nZerus-Pinned: \"false\"\n---\n", true, "---\nZerus-Pinned: true\n---\n")]
    [InlineData("---\nzerus-pinned: false\n---\n", false, "---\nzerus-pinned: false\n---\n")]
    [InlineData("---\ntitle: a\n---\n", false, "---\ntitle: a\n---\n")]
    [InlineData("﻿Body\r\nMore", true, "﻿---\r\nzerus-pinned: true\r\n---\r\nBody\r\nMore")]
    [InlineData("Body", false, "Body")]
    public void SetFlagMatchesTheAppleApps(string content, bool enabled, string expected) =>
        Assert.Equal(expected, NoteOperations.SetFlag(content, Metadata.ZerusPinnedKey, enabled));

    [Fact]
    public void SetFlagRefusesAmbiguousHeaders()
    {
        Assert.Throws<NoteOperationException>(() => NoteOperations.SetFlag("---\nzerus-pinned: true\nzerus-pinned: false\n---\n", Metadata.ZerusPinnedKey, false));
        Assert.Throws<NoteOperationException>(() => NoteOperations.SetFlag("---\nzerus-pinned: maybe\n---\n", Metadata.ZerusPinnedKey, true));
        Assert.Throws<EditException>(() => NoteOperations.SetFlag("---\ntitle: a\n", Metadata.ZerusPinnedKey, true));
        var archived = NoteOperations.SetFlag("---\nzerus-pinned: true\n---\n", Metadata.ZerusArchivedKey, true);
        Assert.Equal("---\nzerus-pinned: true\nzerus-archived: true\n---\n", archived);
        Assert.True(Metadata.ReadNoteMetadata(archived).Archived);
    }
}
