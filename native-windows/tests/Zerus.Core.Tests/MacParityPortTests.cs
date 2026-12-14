using System.Text;
using Zerus.Core.Editing;
using Zerus.Core.History;
using Zerus.Core.Properties;
using Zerus.Core.Tasks;

namespace Zerus.Core.Tests;

/// <summary>Regression tests covering recent macOS PRs ported to WinUI
/// (PRs #50, #51, #55, #58, #59) plus smaller WinUI parity fixes.</summary>
public sealed class MacParityPortTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-mac-parity-{Guid.CreateVersion7()}");

    public MacParityPortTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllText(Full(relative), content, new UTF8Encoding(false));
    }

    // ---- PR #50: Revision external-file policy ----

    [Fact]
    public void RevisionsAskKeepOrCopyForExternalLinkedDocuments()
    {
        Write("Notes/Spec.md", """
            ---
            zerus-id: 11111111-1111-4111-8111-111111111111
            zerus-file-id: hub-1
            zerus-file-name: "Spec.pdf"
            zerus-file-kind: "local"
            ---
            # Spec

            Body
            """.Replace("\r\n", "\n"));

        var snapshot = RevisionEditing.Snapshot(_root, "Notes/Spec.md");

        // Default Ask throws RevisionExternalFileChoiceException naming the file.
        var ask = Assert.Throws<RevisionExternalFileChoiceException>(() =>
            RevisionEditing.Prepare(snapshot, RevisionAction.Create));
        Assert.Equal("Spec.pdf", ask.FileName);

        // KeepOriginal preserves the external metadata untouched.
        var keptPlan = RevisionEditing.Prepare(snapshot, RevisionAction.Create, RevisionExternalFiles.KeepOriginal);
        Assert.Contains("zerus-file-kind: \"local\"", keptPlan.Content);
        Assert.Equal(0, keptPlan.CopiedFiles);

        // Copy(bytes) snapshots into the revision's files/ folder and switches kind to vault.
        var pdfBytes = "%PDF-1.7\nhello\n"u8.ToArray();
        var copiedPlan = RevisionEditing.Prepare(snapshot, RevisionAction.Create, RevisionExternalFiles.Copy(pdfBytes));
        var copiedHub = Zerus.Core.Links.Files.FileHub.From(copiedPlan.Content);
        Assert.NotNull(copiedHub);
        Assert.Equal(Zerus.Core.Links.Files.FileHubKind.Vault, copiedHub!.Kind);
        Assert.StartsWith(".zerus/revisions/notes/11111111-1111-4111-8111-111111111111/files/", copiedHub.Path);
        Assert.True(copiedPlan.CopiedFiles >= 1);
        Assert.Contains(copiedPlan.CopiedPaths, path => path.StartsWith(".zerus/revisions/notes/11111111-1111-4111-8111-111111111111/files/", StringComparison.Ordinal));
        RevisionEditing.Apply(_root, copiedPlan);

        var disk = File.ReadAllText(Full("Notes/Spec.md"));
        Assert.Equal(Zerus.Core.Links.Files.FileHubKind.Vault, Zerus.Core.Links.Files.FileHub.From(disk)?.Kind);
    }

    // ---- PR #51: Title extraction outside fenced code & Setext H1 ----

    [Fact]
    public void TitlesSkipFencedCodeAndSupportSetextH1()
    {
        var fenced = Vault.FromContent(_root, "Notes/Code.md", "```bash\n# Not a title\n```\n\n# Actual title\n", 0);
        Assert.Equal("Actual title", fenced.Title);

        var fencedOnly = Vault.FromContent(_root, "Notes/OnlyCode.md", "~~~python\n# Comment\n~~~\n", 0);
        Assert.Equal("OnlyCode", fencedOnly.Title);

        var setext = Vault.FromContent(_root, "Notes/Setext.md", "First line\nSecond line\n=====\n\nBody\n", 0);
        Assert.Equal("First line Second line", setext.Title);
    }

    // ---- PR #55: Standalone image detection ----

    [Theory]
    [InlineData("![cat](assets/cat.png)", "assets/cat.png")]
    [InlineData("  ![cat](assets/cat.png) \n", "assets/cat.png")]
    [InlineData("<img src=\"assets/cat.png\" width=\"300\" />", "assets/cat.png")]
    public void SoleImageDetectsSingleImageWithWhitespace(string markdown, string expectedRef)
    {
        var image = ImageMarkup.SoleImage(markdown);
        Assert.NotNull(image);
        Assert.Equal(expectedRef, image!.Reference);
    }

    [Theory]
    [InlineData("See ![cat](assets/cat.png)")]
    [InlineData("![a](assets/a.png) ![b](assets/b.png)")]
    [InlineData("Plain text")]
    public void SoleImageRejectsMixedOrMultipleSelections(string markdown) =>
        Assert.Null(ImageMarkup.SoleImage(markdown));

    // ---- PR #58: Inspector "+ Add relation" ----

    [Fact]
    public void InspectorAddRelationDefinesScopedRelationAndGuardsConflicts()
    {
        Write("Projects/Alpha.md", "---\nzerus-id: 22222222-2222-4222-8222-222222222222\nOwner: Alice\n---\n# Alpha\n");
        Write("Projects/Beta.md", "---\nzerus-id: 33333333-3333-4333-8333-333333333333\nExisting: Ada\n---\n# Beta\n");
        Write("People/Ada.md", "---\nzerus-id: 44444444-4444-4444-8444-444444444444\n---\n# Ada\n");

        var snapshot = SchemaSnapshot.Load(_root);

        // Clean relation creation succeeds with "Add relation" review title.
        var review = SchemaMaintenance.PrepareInspectorRelation(snapshot, "Projects/Alpha.md", "Lead", "People", multiple: false, showInverse: true);
        Assert.Equal("Add relation", review.Title);
        Assert.Empty(review.NoteChanges);
        Assert.True(review.HasChanges);

        // Name already present in source note's frontmatter is refused.
        var sameNote = Assert.Throws<NoteOperationException>(() =>
            SchemaMaintenance.PrepareInspectorRelation(snapshot, "Projects/Alpha.md", "Owner", "People", multiple: false, showInverse: true));
        Assert.Contains("already has a property named", sameNote.Message);

        // Name used by another note in the same folder requiring conversion is refused.
        var otherNote = Assert.Throws<NoteOperationException>(() =>
            SchemaMaintenance.PrepareInspectorRelation(snapshot, "Projects/Alpha.md", "Existing", "People", multiple: false, showInverse: true));
        Assert.Contains("Other notes already use this name", otherNote.Message);

        SchemaMaintenance.Apply(review);
        var updated = SchemaSnapshot.Load(_root);
        Assert.Contains(updated.Definitions("Projects"), def => def.Name == "Lead" && def.Type == PropertyType.Relation && def.RelationTypeKey == "People" && !def.RelationInverseHidden);
        Assert.Contains(updated.Effective("Projects/Alpha.md"), def => def.Name == "Lead" && def.Type == PropertyType.Relation);
    }

    // ---- PR #59: Bare "#" new note placeholder ----

    [Fact]
    public void TypingIntoBareNewNoteHeadingAddsSpaceAfterHash()
    {
        var path = NoteOperations.CreateNote(_root, "Notes");
        var text = File.ReadAllText(Full(path));
        var doc = BlockDocument.Parse(text);
        Assert.Equal(BlockKind.Heading, doc.Blocks[0].Kind);
        Assert.Equal(1, doc.Blocks[0].HeadingLevel);
        Assert.Equal(string.Empty, doc.Blocks[0].Text);

        doc.SetText(0, "My Note", out _);
        Assert.Contains("\n# My Note\n\n", doc.Serialize());
    }

    // ---- Smaller fixes: Task category rename & Shift+Enter in list/quote ----

    [Fact]
    public void TaskCategoryRenameUpdatesOptionsAndAssignedTasks()
    {
        var added = TaskStore.Change(_root, new TaskChange.AddCategory("Work"));
        var task = VaultTask.Create("Ship fix");
        task.Category = "Work";
        var withTask = TaskStore.Change(_root, new TaskChange.Save(task));

        var (_, _, rename) = TaskViews.RenameCategoryReview(withTask, "Work", "Engineering");
        var renamed = TaskStore.Change(_root, rename);
        Assert.Contains("Engineering", renamed.Categories);
        Assert.DoesNotContain("Work", renamed.Categories);
        Assert.Equal("Engineering", Assert.Single(renamed.Tasks).Category);

        // Duplicate category name is rejected.
        var withSecond = TaskStore.Change(_root, new TaskChange.AddCategory("Personal"));
        var (_, _, duplicate) = TaskViews.RenameCategoryReview(withSecond, "Engineering", "Personal");
        Assert.Throws<NoteOperationException>(() => TaskStore.Change(_root, duplicate));
    }

    [Fact]
    public void LineBreakWorksInListItemsAndQuotes()
    {
        var list = BlockDocument.Parse("- First more\n");
        var caret = list.LineBreak(0, 5, 1);
        Assert.NotNull(caret);
        Assert.Equal("- First  \n  more\n", list.Serialize());

        var quote = BlockDocument.Parse("> Hello world\n");
        var quoteCaret = quote.LineBreak(0, 5, 1);
        Assert.NotNull(quoteCaret);
        Assert.Equal("> Hello  \n> world\n", quote.Serialize());
    }
}
