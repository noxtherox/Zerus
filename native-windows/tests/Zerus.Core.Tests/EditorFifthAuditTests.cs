using Zerus.Core.Editing;

namespace Zerus.Core.Tests;

/// <summary>Source mode edits and commands, headings inside quotes and list
/// items, typed rule and style shortcuts, Continue After Code or Table,
/// clipboard resources and duplicating trashed notes (fifth editor audit).</summary>
public sealed class EditorFifthAuditTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-fifth-{Guid.CreateVersion7()}");

    public EditorFifthAuditTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // ---- Source mode: line endings ----

    [Fact]
    public void SourceEditsKeepUntouchedLineEndings()
    {
        const string text = "one\r\ntwo\nthree\r\nfour\n";
        var box = SourceText.Box(text);
        Assert.Equal("one\ntwo\nthree\nfour\n", box);
        // Typing in the middle line changes only that line.
        Assert.Equal("one\r\ntwo!\nthree\r\nfour\n", SourceText.Apply(text, box.Replace("two", "two!", StringComparison.Ordinal), "\r\n"));
        // A new line break gets the note's newline; the replaced ending is reused first.
        Assert.Equal("one\r\ntw\r\no\nthree\r\nfour\n", SourceText.Apply(text, box.Replace("two", "tw\no", StringComparison.Ordinal), "\r\n"));
        // Joining two lines drops one ending, the others stay.
        Assert.Equal("one\r\ntwothree\r\nfour\n", SourceText.Apply(text, box.Replace("two\nthree", "twothree", StringComparison.Ordinal), "\r\n"));
        // A lone CR line ending survives an edit elsewhere.
        Assert.Equal("a\rb!\n", SourceText.Apply("a\rb\n", "a\nb!\n", "\n"));
        // Unchanged text returns the original bytes.
        Assert.Same(text, SourceText.Apply(text, box.Replace('\n', '\r'), "\n"));
    }

    // ---- Source mode: commands ----

    [Fact]
    public void SourceInlineStylesWrapTheSelection()
    {
        var edit = SourceText.Wrap("say hello", 4, 5, "**", "**");
        Assert.Equal(new SourceEdit(4, 5, "**hello**", 13, 0), edit);
        Assert.Equal("<u></u>", SourceText.Wrap("x", 1, 0, "<u>", "</u>").Text);
    }

    [Fact]
    public void SourceParagraphStylesReplaceLineMarkers()
    {
        const string box = "# Title\n- item\n1. one\n> quote\n- [x] done\nplain\n";
        var all = SourceText.LinePrefix(box, 0, box.Length, "## ");
        Assert.Equal(0, all.Start);
        Assert.Equal(box.Length, all.Length);
        Assert.Equal("## Title\n## item\n## one\n## quote\n## done\n## plain\n", all.Text);
        // The caret's line only.
        var one = SourceText.LinePrefix(box, 10, 0, "1. ");
        Assert.Equal("1. item\n", one.Text);
        Assert.Equal(8, one.Start);
        Assert.Equal("plain\n", SourceText.LinePrefix(box, box.Length - 3, 0, string.Empty).Text);
        Assert.Equal("- [ ] ", SourceText.BlockPrefix("checklist"));
        Assert.Equal("###### ", SourceText.BlockPrefix("h6"));
        Assert.Equal(string.Empty, SourceText.BlockPrefix("paragraph"));
    }

    [Fact]
    public void SourceRuleAndBlocksArePaddedWithBlankLines()
    {
        Assert.Equal(new SourceEdit(3, 0, "\n\n***\n\n", 10, 0), SourceText.Rule(3, 0));
        var table = SourceText.InsertBlock("text", 4, 0, "| a |\n| - |", []);
        Assert.Equal("\n\n| a |\n| - |\n", table.Text);
        Assert.Equal((4, table.Text.Length), (table.SelectStart, table.SelectLength));
        // Inside a code block, the block goes after it.
        var document = BlockDocument.Parse("```\ncode\n```\nafter\n");
        var ranges = SourceText.CardRanges(document, header: false);
        Assert.Equal([(0, 13)], ranges);
        var code = SourceText.InsertBlock(SourceText.Box(document.Body), 5, 0, CodeFence.Markdown("x", "cs"), ranges);
        Assert.Equal(13, code.Start);
        Assert.Equal("\n```cs\nx\n```\n\n", code.Text);
    }

    [Fact]
    public void CodeFencesOutgrowTheirContent()
    {
        Assert.Equal("```js\nlet a\n```", CodeFence.Markdown("let a", "js"));
        Assert.Equal("````\n```\n````", CodeFence.Markdown("```", string.Empty));
        Assert.Equal("~~~a`b\n~~~", CodeFence.Markdown(string.Empty, "a`b"));
    }

    // ---- Headings inside quotes and list items ----

    [Theory]
    [InlineData("> ## Quoted\n> text\n")]
    [InlineData("- ## Item heading\n- plain\n")]
    [InlineData("1. # One\r\n2. two\r\n")]
    [InlineData("- [ ] ### Task heading\n")]
    [InlineData("> ***\n> after\n")]
    [InlineData("> text\n> ---\n")]
    public void NestedHeadingsRoundTrip(string source) =>
        Assert.Equal(source, BlockDocument.Parse(source).Serialize());

    [Fact]
    public void NestedHeadingsAreHeadingsAndAnchors()
    {
        var document = BlockDocument.Parse("# Top\n> ## Quoted\n- ### Item\n- plain\n## Top\n");
        Assert.Equal(BlockKind.Heading, document.Blocks[1].Kind);
        Assert.Equal("> ", document.Blocks[1].Quote);
        Assert.Equal(2, document.Blocks[1].HeadingLevel);
        Assert.Equal("Quoted", document.Blocks[1].Text);
        Assert.Equal(BlockKind.Bullet, document.Blocks[2].Kind);
        Assert.Equal(3, document.Blocks[2].HeadingLevel);
        Assert.Equal("Item", document.Blocks[2].Text);
        Assert.Equal(0, document.Blocks[3].HeadingLevel);
        var anchors = HeadingLinks.Entries(document);
        Assert.Equal(["top", "quoted", "item", "top-1"], anchors.Select(anchor => anchor.Id));
        // Editing the item's text keeps its heading marker.
        document.SetText(2, "Renamed", out _);
        Assert.Equal("# Top\n> ## Quoted\n- ### Renamed\n- plain\n## Top\n", document.Serialize());
    }

    [Fact]
    public void QuotedRuleIsARule()
    {
        var document = BlockDocument.Parse("> a\n>\n> ***\n");
        Assert.Contains(document.Blocks, block => block is { Kind: BlockKind.Rule, Quote: "> " });
        // A setext underline under quoted text is not a rule.
        Assert.DoesNotContain(BlockDocument.Parse("> a\n> ---\n").Blocks, block => block.Kind == BlockKind.Rule);
    }

    // ---- Typed shortcuts ----

    [Fact]
    public void HashTypedInAQuoteMakesAQuotedHeading()
    {
        var document = BlockDocument.Parse("> \n");
        Assert.Equal(BlockKind.Quote, document.Blocks[0].Kind);
        document.SetText(0, "## ", out _, 3);
        Assert.Equal(BlockKind.Heading, document.Blocks[0].Kind);
        Assert.Equal("> ", document.Blocks[0].Quote);
        Assert.Equal(2, document.Blocks[0].HeadingLevel);
        document.SetText(0, "Title", out _, 5);
        Assert.Equal("> ## Title\n", document.Serialize());
    }

    [Fact]
    public void ListMarkerTypedAtTheStartOfAHeadingMakesAListItem()
    {
        var document = BlockDocument.Parse("## Title\n");
        // Typed one key at a time: "-", then the space restyles the line (the
        // Mac's current.heading case: the list marker replaces the heading's).
        Assert.False(document.SetText(0, "-Title", out _, 1));
        Assert.True(document.SetText(0, "- Title", out var shift, 2));
        Assert.Equal(-2, shift);
        Assert.Equal(BlockKind.Bullet, document.Blocks[0].Kind);
        Assert.Equal("Title", document.Blocks[0].Text);
        Assert.Equal("- Title\n", document.Serialize());
        // Text pasted at the start is not a shortcut.
        var pasted = BlockDocument.Parse("## Title\n");
        Assert.False(pasted.SetText(0, "- Title", out _, 2));
    }

    [Fact]
    public void TaskMarkerInANumberedItemMakesANumberedTask()
    {
        var document = BlockDocument.Parse("1. \n");
        document.SetText(0, "[ ] ", out _, 4);
        Assert.Equal(BlockKind.Task, document.Blocks[0].Kind);
        document.SetText(0, "Do", out _, 2);
        Assert.StartsWith("1. [ ] Do", document.Serialize(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--- ")]
    [InlineData("*** ")]
    [InlineData("___ ")]
    public void TypedRuleMarkersInsertARule(string typed)
    {
        var document = BlockDocument.Parse("before\n\nafter\n");
        document.SetText(1, string.Empty, out _);
        var index = 1;
        Assert.True(document.IsRuleShortcut(index, typed, typed.Length));
        Assert.False(document.IsRuleShortcut(index, typed, typed.Length - 1));
        var caret = document.RuleShortcut(index, typed);
        Assert.Equal(BlockKind.Rule, document.Blocks[index].Kind);
        Assert.Equal(new CaretTarget(index + 1, 0), caret);
        Assert.Equal("before\n" + typed.TrimEnd() + "\n\nafter\n", document.Serialize());
        Assert.False(BlockDocument.Parse("text\n").IsRuleShortcut(0, "text--- ", 8));
    }

    // ---- Continue After Code or Table ----

    [Fact]
    public void ContinueAfterClosesAnOpenFence()
    {
        var document = BlockDocument.Parse("```js\nlet a\n");
        Assert.True(document.ContinueAfterEdits(0));
        var target = document.ContinueAfter(0);
        Assert.NotNull(target);
        Assert.Equal(1, target.Value.Block);
        Assert.StartsWith("```js\nlet a\n```\n", document.Serialize(), StringComparison.Ordinal);
    }

    [Fact]
    public void ContinueAfterInsertsAParagraphBeforeAnotherCard()
    {
        var document = BlockDocument.Parse("```\na\n```\n- item\n");
        Assert.True(document.ContinueAfterEdits(0));
        Assert.Equal(new CaretTarget(1, 0), document.ContinueAfter(0));
        Assert.Equal(BlockKind.Paragraph, document.Blocks[1].Kind);
        Assert.Equal("```\na\n```\n\n- item\n", document.Serialize());

        // Prose after the block: only the caret moves.
        var prose = BlockDocument.Parse("| a |\n| - |\n\ntext\n");
        Assert.False(prose.ContinueAfterEdits(0));
        var target = prose.ContinueAfter(0);
        Assert.Equal(BlockKind.Paragraph, prose.Blocks[target!.Value.Block].Kind);
        Assert.Equal("| a |\n| - |\n\ntext\n", prose.Serialize());

        Assert.Null(BlockDocument.Parse("text\n").ContinueAfter(0));
    }

    // ---- Clipboard resources ----

    [Fact]
    public void CopyWithAMissingAttachmentIsRefused()
    {
        Directory.CreateDirectory(Path.Combine(_root, "assets"));
        File.WriteAllBytes(Path.Combine(_root, "assets", "here.png"), [1, 2, 3]);
        Assert.True(ClipboardFragment.Create(_root, "Note.md", "![x](assets/here.png) [web](https://example.com)").IncludesLocalResources);
        var missing = ClipboardFragment.Create(_root, "Note.md", "![x](assets/gone.png)");
        Assert.False(missing.IncludesLocalResources);
        Assert.False(ClipboardFragment.Create(_root, "Note.md", "[file](docs/gone.pdf)").IncludesLocalResources);
        // Note links and wiki links are not attachments.
        Assert.True(ClipboardFragment.Create(_root, "Note.md", "[other](Other.md) [[Wiki]]").IncludesLocalResources);
        // A fragment from elsewhere that dropped its files is refused outside source.
        Assert.False(new ClipboardFragment("![x](assets/a.png)", null, []).IncludesLocalResources);
        Assert.StartsWith("A selected attachment is unavailable.", ClipboardFragment.MissingAttachment, StringComparison.Ordinal);
    }

    // ---- Duplicate a trashed note ----

    [Fact]
    public void DuplicatingATrashedNoteCopiesItToItsOriginalFolder()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".trash", "Work"));
        File.WriteAllText(Path.Combine(_root, ".trash", "Work", "Plan.md"), "---\nzerus-id: old\nzerus-trashed-at: 2026-01-01T00:00:00Z\n---\n# Plan\n\nBody.\n");
        var copy = NoteOperations.DuplicateNote(_root, ".trash/Work/Plan.md");
        Assert.Equal("Work/Plan copy.md", copy);
        Assert.EndsWith("# Plan\n\nBody.\n", File.ReadAllText(Path.Combine(_root, "Work", "Plan copy.md")), StringComparison.Ordinal);
    }
}
