using System.Text;
using Zerus.Core.Collections;
using Zerus.Core.Editing;
using Zerus.Core.Links;
using Zerus.Core.Properties;
using Zerus.Core.Search;

namespace Zerus.Core.Tests;

/// <summary>
/// The vault model as the Mac reads it (native-ios NoteDocument, VaultFiles.scan,
/// NativeMarkdownPreview, MacFolderIcons, NativeDefaultNoteFolder,
/// MarkdownTable.splitRow, NativeRelations, MacPropertyEditor).
/// </summary>
public sealed class VaultModelParityTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-vault-model-{Guid.CreateVersion7()}");

    public VaultModelParityTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllBytes(Full(relative), Encoding.UTF8.GetBytes(text));
    }

    private string Read(string relative) => Encoding.UTF8.GetString(File.ReadAllBytes(Full(relative)));

    private static ScannedNote Note(string path, string content) => Vault.FromContent("C:/v", path, content, 0);

    // ---- 6. Which files are notes ----

    [Fact]
    public void ScanReadsOnlyMdFilesOutsideHiddenFoldersAndTheRootTrash()
    {
        Write("Plan.md", "# Plan\n");
        Write("Upper.MD", "# Upper\n");
        Write("Readme.markdown", "# Readme\n");
        Write(".hidden.md", "# Hidden\n");
        Write(".md", "# Dotfile\n");
        Write("Work/.draft.md", "# Draft\n");
        Write("Work/Task.md", "# Task\n");
        Write("Work/.trash/Nested.md", "# Nested trash\n");
        Write("Work/.git/Ignored.md", "# Ignored\n");
        Write(".trash/Old.md", "# Old\n");
        Write(".trash/Work/Older.md", "# Older\n");
        Write(".trash/.hidden/Gone.md", "# Gone\n");
        Write(".zerus/links/Link.md", "# Link\n");
        Write(".zerus/Other.md", "# Other\n");
        Write("assets/Notes.md", "# In assets\n");

        Assert.Equal([".trash/Old.md", ".trash/Work/Older.md", "Plan.md", "Upper.MD", "Work/Task.md", "assets/Notes.md"],
            Vault.Scan(_root).Select(note => note.Path).Order(StringComparer.Ordinal));
        // Reconcile walks the same inventory.
        Assert.Equal(6, Vault.Reconcile(_root, new Dictionary<string, ScannedNote>()).Updated.Count);
        // The CLI inventory (Rust visit_markdown, Mac cliNotes) keeps its own boundary.
        Assert.Contains("Readme.markdown", Vault.ListMarkdownPaths(_root));
        Assert.Contains("Work/.trash/Nested.md", Vault.ListMarkdownPaths(_root));
        Assert.Contains(".hidden.md", Vault.ListMarkdownPaths(_root));
    }

    [Fact]
    public void ReconcileRemovesNotesThatAreNoLongerNotes()
    {
        Write("Keep.md", "# Keep\n");
        var known = new Dictionary<string, ScannedNote>
        {
            ["Keep.md"] = Vault.ReadNote(_root, "Keep.md"),
            ["Old.markdown"] = Note("Old.markdown", "# Old\n"),
        };
        Write("Old.markdown", "# Old\n");
        Assert.Equal(["Old.markdown"], Vault.Reconcile(_root, known).Removed);
    }

    [Theory]
    [InlineData("Note.md", true)]
    [InlineData("Note.MD", true)]
    [InlineData("Note.markdown", false)]
    [InlineData(".Note.md", false)]
    [InlineData(".md", false)]
    [InlineData("Note.md.txt", false)]
    public void NoteFileNamesFollowTheMacScan(string name, bool note) => Assert.Equal(note, Vault.IsNoteFileName(name));

    // ---- 7. Titles and the list excerpt ----

    [Theory]
    [InlineData("# Title\n\nBody", "Title")]
    [InlineData("---\nzerus-id: a\n---\nIntro\n# Later heading\n", "Later heading")]
    [InlineData("Plain first line\n", "My note")]
    [InlineData("Setext title\n============\n\nBody\n", "Setext title")]
    [InlineData("```python\n# comment\n```\n# Real title\n", "Real title")]
    [InlineData("~~~\n# inside tilde\n~~~\n", "My note")]
    [InlineData("## Second level\n", "My note")]
    [InlineData("#NoSpace\n", "My note")]
    [InlineData("  # Indented\n", "My note")]
    [InlineData("###\n\nLater heading\n", "My note")]
    [InlineData("# \n", "")]
    [InlineData("#  Padded title \t\r\nBody", "Padded title")]
    [InlineData("", "My note")]
    public void TitlesAreTheFirstHashSpaceLineElseTheFileName(string content, string title) =>
        Assert.Equal(title, Note("Work/My note.md", content).Title);

    [Fact]
    public void TitleMatchesTheLinkResolversTitle()
    {
        var note = Note("Work/Plan.md", "Plan intro\n# Real title\n");
        Assert.Equal(NoteOperations.AppleTitle(note.Path, note.Content), note.Title);
        Assert.Same(note, NoteLinkResolver.Unique("Real title", [note]));
        Assert.Null(NoteLinkResolver.Unique("Plan intro", [note]));
    }

    [Fact]
    public void ExcerptLeavesOutSetextAndAtxTitles()
    {
        Assert.Equal("Body text continues.", NoteSnippet.Excerpt("A.md", "Setext title\n============\n\nBody text\ncontinues.\n"));
        Assert.Equal("Body text", NoteSnippet.Excerpt("A.md", "---\nzerus-id: a\n---\n# Title\n\nBody text\n"));
        Assert.Equal("Sub Body", NoteSnippet.Excerpt("A.md", "Sub\n---\nBody\n"));
        var longBody = new string('a', 600);
        var excerpt = NoteSnippet.Excerpt("A.md", "# T\n\n" + longBody + "\n");
        Assert.Equal(new string('a', 512) + "…", excerpt);
    }

    // ---- 18. zerus-* keys are read one by one ----

    [Fact]
    public void MalformedZerusKeysDoNotHideTheOthers()
    {
        var id = "0b8b5f4e-8f5c-4f0e-9a51-1d6a8a0e2a11";
        var note = Note("A.md", $"---\nzerus-id: {id}\nzerus-pinned: yes\nzerus-archived: TRUE\n---\n# A\n");
        Assert.Equal(Guid.Parse(id), note.Id);
        Assert.Equal(id, note.StableId);
        Assert.False(note.Pinned);
        Assert.True(note.Archived);

        var custom = Note("B.md", "---\nzerus-id: note-b\nzerus-pinned: true\n---\n# B\n");
        Assert.Null(custom.Id);
        Assert.Equal("note-b", custom.StableId);
        Assert.True(custom.Pinned);
        Assert.False(custom.Archived);

        var quoted = Note("C.md", "---\nzerus-pinned: \"True\"\nzerus-archived: 1\n---\n");
        Assert.True(quoted.Pinned);
        Assert.False(quoted.Archived);
    }

    [Fact]
    public void RelationTitlesResolveLikeTheMacCollectionCards()
    {
        var target = Note("Work/B.md", "---\nzerus-id: note-b\n---\n# Bee\n");
        var trashed = Note(".trash/Work/C.md", "---\nzerus-id: note-c\n---\n# Sea\n");
        List<ScannedNote> notes = [target, trashed];
        Assert.Equal("Bee", NoteLinkResolver.RelationTitle("zerus:note-b|Old label", notes));
        Assert.Equal("Bee", NoteLinkResolver.RelationTitle("zerus:note-b", notes));
        Assert.Equal("Bee", NoteLinkResolver.RelationTitle("work/b", notes));
        Assert.Equal("Old label", NoteLinkResolver.RelationTitle("zerus:note-c|Old label", notes));
        Assert.Equal("Unavailable note", NoteLinkResolver.RelationTitle("zerus:note-c", notes));
        Assert.Equal("Unavailable note", NoteLinkResolver.RelationTitle("Bee#Section", notes));
    }

    // ---- 19. Folder icon suggestions ----

    private static readonly Dictionary<string, string> Keywords = new(StringComparer.Ordinal)
    {
        ["work"] = "Briefcase", ["project"] = "FolderCode", ["recipe"] = "ToolsKitchen2", ["diary"] = "Notebook",
    };

    [Theory]
    [InlineData("Work", "tabler:Briefcase")]
    [InlineData("My Projects", "tabler:FolderCode")]
    [InlineData("recipes", "tabler:ToolsKitchen2")]
    [InlineData("Diaries", "tabler:Notebook")]
    [InlineData("Projectes", "tabler:FolderCode")]
    [InlineData("Café-Work", "tabler:Briefcase")]
    [InlineData("Misc", null)]
    public void SuggestionsMatchCatalogueKeywords(string name, string? icon) =>
        Assert.Equal(icon, FolderIconSuggestions.Suggestion(name, Keywords));

    [Fact]
    public void NewFoldersGetSuggestedIconsWrittenLikeTheMac()
    {
        Directory.CreateDirectory(Full("Archive"));
        var previous = FolderIconSuggestions.Folders(_root);
        FolderOperations.Create(_root, "Work/Projects/Misc");
        Assert.Null(FolderIconSuggestions.Suggest(_root, ["Work/Projects/Misc"], previous, Keywords));
        Assert.Equal("{\"Work\": \"tabler:Briefcase\",\n  \"Work\\/Projects\": \"tabler:FolderCode\"}", Read(".zerus/type-icons.json"));

        // An existing member of any kind is kept; existing folders are not decorated.
        Write(".zerus/type-icons.json", "{\r\n  \"Diary\" : 5\r\n}");
        previous = FolderIconSuggestions.Folders(_root);
        FolderOperations.Create(_root, "Diary");
        FolderOperations.Create(_root, "Recipes");
        Assert.Null(FolderIconSuggestions.Suggest(_root, ["Diary", "Recipes", "Work/Projects"], previous, Keywords));
        Assert.Equal("{\r\n  \"Diary\" : 5,\r\n  \"Recipes\": \"tabler:ToolsKitchen2\"\r\n}", Read(".zerus/type-icons.json"));
    }

    [Fact]
    public void SuggestionsAreSkippedForHiddenAssetsAndMissingFolders()
    {
        Directory.CreateDirectory(Full("assets/Work"));
        Assert.Null(FolderIconSuggestions.Suggest(_root, ["assets/Work", "Projects"], [], Keywords));
        Assert.False(File.Exists(Full(".zerus/type-icons.json")));
        Assert.Equal([("Work", "tabler:Briefcase")], FolderIconSuggestions.Plan(["Work", "Work"], ["Other"], Keywords));
    }

    [Fact]
    public void BundledCatalogueKeywordsLoad()
    {
        var directory = AppContext.BaseDirectory;
        while (directory is not null && !File.Exists(Path.Combine(directory, "native-windows", "src", "Zerus.App", "Assets", "FolderIcons", "catalog.json")))
        {
            directory = Path.GetDirectoryName(directory);
        }
        Assert.NotNull(directory);
        var keywords = FolderIconSuggestions.LoadKeywords(Path.Combine(directory, "native-windows", "src", "Zerus.App", "Assets", "FolderIcons", "catalog.json"));
        Assert.Equal("tabler:Briefcase", FolderIconSuggestions.Suggestion("Work", keywords));
    }

    // ---- 23. Default folder for new notes ----

    [Fact]
    public void DefaultFolderIsJournaledAndNotRewrittenWhenUnchanged()
    {
        NoteOperations.SetDefaultNoteFolder(_root, null);
        Assert.False(File.Exists(Full(NoteOperations.NoteDefaultsPath)));

        NoteOperations.SetDefaultNoteFolder(_root, "Work");
        Assert.Equal("{\n  \"defaultFolder\" : \"Work\",\n  \"version\" : 1\n}", Read(NoteOperations.NoteDefaultsPath));

        const string Foreign = "{\"version\":1,\"defaultFolder\":\"Work\",\"extra\":[]}";
        Write(NoteOperations.NoteDefaultsPath, Foreign);
        NoteOperations.SetDefaultNoteFolder(_root, "Work");
        Assert.Equal(Foreign, Read(NoteOperations.NoteDefaultsPath));

        NoteOperations.SetDefaultNoteFolder(_root, "Notes");
        Assert.Equal("{\n  \"defaultFolder\" : \"Notes\",\n  \"extra\" : [\n\n  ],\n  \"version\" : 1\n}", Read(NoteOperations.NoteDefaultsPath));
    }

    [Theory]
    [InlineData("Work\u200B")]
    [InlineData("\u2060Notes")]
    [InlineData("Work/\uFEFFSub")]
    [InlineData("Tab\tbed")]
    public void DefaultFolderRefusesInvisibleCharacters(string folder)
    {
        Assert.Null(NoteOperations.ValidFolder(folder));
        Assert.Throws<NoteOperationException>(() => NoteOperations.CleanDefaultFolder(folder));
    }

    [Fact]
    public void DefaultFolderOptionsAreOrdinaryFoldersPlusTheEffectiveOne()
    {
        Assert.Equal(["Inbox", "Notes", "Work", "Work/Item 2", "Work/Item 10"],
            NoteOperations.DefaultNoteFolderOptions(["Work/Item 10", "assets", "assets/x", "Work", ".hidden", "Inbox", "Work/Item 2"], "Notes"));
    }

    // ---- 24. Byte differences ----

    [Fact]
    public void TableCellsTrimNonBreakingSpaces()
    {
        Assert.Equal(["a", "b"], MarkdownTable.SplitRow("\u00A0| \u00A0a\u00A0 |\u2003b |\u00A0"));
    }

    [Fact]
    public void RelationTargetsSortByUnicodeScalars()
    {
        Write("Work/A.md", "---\nzerus-id: a\n---\n# A\n");
        Write("Work/X.md", "---\nzerus-id: x\n---\n# \uFF21 wide\n");
        Write("Work/Y.md", "---\nzerus-id: y\n---\n# \U0001F600 smile\n");
        Write(".zerus/properties.json", """{"Work":[{"name":"Related","type":"relation","relationTypeKey":"Work","relationMultiple":true}]}""");
        RelationSession.Apply(RelationSession.Load(_root, "Work/A.md", "Related").Plan(["Work/Y.md", "Work/X.md"], []));
        var note = new AppleNote("Work/A.md", Read("Work/A.md"));
        Assert.Equal(["zerus:x|\uFF21 wide", "zerus:y|\U0001F600 smile"], AppleSchema.Values(note, "Related"));
    }

    [Theory]
    [InlineData("5", 5.0)]
    [InlineData("-2.5e3", -2500.0)]
    [InlineData(".5", 0.5)]
    [InlineData("+7", 7.0)]
    [InlineData("0x1.8p1", 3.0)]
    [InlineData("0X10", 16.0)]
    [InlineData("inf", double.PositiveInfinity)]
    [InlineData("-Infinity", double.NegativeInfinity)]
    [InlineData(" 5", null)]
    [InlineData("5 ", null)]
    [InlineData("1,000", null)]
    [InlineData("∞", null)]
    [InlineData("0x", null)]
    [InlineData("5e", null)]
    public void NumbersParseLikeSwiftDouble(string text, double? expected) =>
        Assert.Equal(expected, CollectionText.SwiftDouble(text));

    [Fact]
    public void NumberPropertiesRefuseSurroundingSpaces()
    {
        Write("Work/A.md", "# A\n");
        var content = Read("Work/A.md");
        Assert.Throws<NoteOperationException>(() => PropertyEditing.Set(content, "Count", new PropertyInput(PropertyType.Number, " 5"), null));
        Assert.Contains("Count: 5\n", PropertyEditing.Set(content, "Count", new PropertyInput(PropertyType.Number, "5"), null), StringComparison.Ordinal);
    }
}
