using Zerus.Core.Editing;

namespace Zerus.Core.Tests;

/// <summary>Range commands, nested and numbered lists, setext headings,
/// multi-line paragraphs, nested fences, inline HTML and replacing across
/// formatting (fourth editor audit). Untouched Markdown stays byte-identical.</summary>
public sealed class EditorFourthAuditTests
{
    private static void RoundTrips(string source)
    {
        Assert.Equal(source, BlockDocument.Parse(source).Serialize());
    }

    [Theory]
    [InlineData("Title\n===\n\nBody\n")]
    [InlineData("Sub title\r\n---  \r\n")]
    [InlineData("Two line\nheading\n=\n")]
    [InlineData("One\ntwo  \n   three\nfour\\\nfive")]
    [InlineData("- item\n\n    ```js\n    code\n\n      more\n    ```\n- next\n")]
    [InlineData("1. a\n   ```\n   x\n   ```\n")]
    [InlineData("- a\n\n    ```\n    open\nlazy\n")]
    [InlineData("Para <b>bold</b> <i>it</i> <s>gone</s> a<br>b <BR/> <u>u</u>\n")]
    [InlineData("text\n| a | b |\n| - | - |\n| 1 | 2 |\n")]
    [InlineData("para\n> quote\n- item\n# head\n***\n")]
    public void UntouchedMarkdownRoundTrips(string source) => RoundTrips(source);

    [Fact]
    public void SetextHeadingsAreHeadingsNotRules()
    {
        var document = BlockDocument.Parse("Title\n===\n\nSection\n---\n\npara\n\n---\n");
        Assert.Equal(BlockKind.Heading, document.Blocks[0].Kind);
        Assert.Equal(1, document.Blocks[0].HeadingLevel);
        Assert.Equal("Title", document.Blocks[0].Text);
        Assert.Equal(2, document.Blocks[2].HeadingLevel);
        Assert.Equal(BlockKind.Rule, document.Blocks[^2].Kind);
        var headings = HeadingLinks.Entries(document);
        Assert.Equal(["title", "section"], headings.Select(heading => heading.Id));
        Assert.Equal(0, headings[0].Offset);
        Assert.Equal("Title\n===\n\n".Length, headings[1].Offset);

        // Editing keeps the underline; a new level writes an ATX heading.
        document.SetText(0, "New title", out _);
        Assert.StartsWith("New title\n===\n\nSection\n---\n", document.Serialize(), StringComparison.Ordinal);
        document.Convert(2, BlockKind.Heading, 3);
        Assert.Contains("\n### Section\n", document.Serialize(), StringComparison.Ordinal);
        document.Convert(0, BlockKind.Paragraph);
        Assert.StartsWith("New title\n\n", document.Serialize(), StringComparison.Ordinal);
    }

    [Fact]
    public void WrappedParagraphsAreOneBlock()
    {
        const string source = "First line\n  second *line*\nthird\n\nNext\n";
        var document = BlockDocument.Parse(source);
        Assert.Equal(BlockKind.Paragraph, document.Blocks[0].Kind);
        Assert.Equal("First line\n  second *line*\nthird", document.Blocks[0].Text);
        Assert.Equal(BlockKind.Blank, document.Blocks[1].Kind);

        // Editing one line keeps the others exactly; CRLF notes keep CRLF.
        document.SetText(0, "First line!\n  second *line*\nthird", out _);
        Assert.Equal("First line!\n  second *line*\nthird\n\nNext\n", document.Serialize());
        var crlf = BlockDocument.Parse("a\r\nb\r\n");
        crlf.SetText(0, "a\nbc", out _);
        Assert.Equal("a\r\nbc\r\n", crlf.Serialize());

        // Find & replace and headings see the joined text.
        Assert.Equal("First line!\n  second line\nthird", string.Concat(InlineMarkdown.Parse(document.Blocks[0].Text).Select(run => run.Text)));
    }

    [Fact]
    public void ShiftEnterInsertsAHardLineBreak()
    {
        var document = BlockDocument.Parse("Hello world\n");
        var caret = document.LineBreak(0, 5, 0);
        Assert.Equal(new CaretTarget(0, 8), caret);
        Assert.Equal("Hello  \n world\n", document.Serialize());
        var crlf = BlockDocument.Parse("ab\r\n");
        crlf.LineBreak(0, 1, 0);
        Assert.Equal("a  \r\nb\r\n", crlf.Serialize());
        var list = BlockDocument.Parse("- item\n");
        Assert.NotNull(list.LineBreak(0, 2, 0));
        Assert.Equal("- it  \n  em\n", list.Serialize());
        Assert.Null(BlockDocument.Parse("# Heading\n").LineBreak(0, 2, 0));
        // Enter still splits the paragraph.
        var split = BlockDocument.Parse("one  \ntwo\n");
        split.Split(0, 5);
        Assert.Equal("one\n\ntwo\n", split.Serialize());
    }

    [Fact]
    public void IndentedFenceInAListItemIsCode()
    {
        var document = BlockDocument.Parse("- item\n\n    ```js\n    let a = 1;\n      b();\n    ```\n- next\n");
        var code = document.Blocks.Single(block => block.Kind == BlockKind.Code);
        Assert.Equal("let a = 1;\n  b();", code.Text);
        Assert.Equal("js", code.CodeLanguage);
        var index = document.Blocks.ToList().IndexOf(code);
        document.SetText(index, "let a = 2;\n\n  b();", out _);
        Assert.Equal("- item\n\n  ```js\n  let a = 2;\n  \n    b();\n  ```\n- next\n", document.Serialize());
        Assert.True(document.ReplaceCode(index, "x", "py"));
        Assert.Equal("- item\n\n  ```py\n  x\n  ```\n- next\n", document.Serialize());
        // Outside a list a four-space fence stays indented code.
        Assert.Equal(BlockKind.Code, BlockDocument.Parse("para\n\n    ```\n    x\n").Blocks[2].Kind);
        Assert.Null(BlockDocument.Parse("para\n\n    ```\n    x\n").Blocks[2].ContentIndent);
    }

    [Fact]
    public void InlineHtmlTagsFormatText()
    {
        var runs = InlineMarkdown.Parse("<b>B</b><strong>S</strong><i>I</i><em>E</em><s>X</s><del>D</del><u>U</u>a<br>b<i>open");
        Assert.Equal("BSIEXDUa\nb<i>open", string.Concat(runs.Select(run => run.Text)));
        Assert.Equal(InlineStyle.Bold, runs[0].Style);
        Assert.Equal(InlineStyle.Italic, runs[1].Style);
        Assert.Equal(InlineStyle.Strike, runs[2].Style);
        Assert.Equal(InlineStyle.Underline, runs[3].Style);
        // Cutting through a tag keeps it closed on each side.
        Assert.Equal("<b>ol</b>", InlineMarkdown.Slice("<b>bold</b>", 4, 6));
    }

    [Fact]
    public void EnterMidListRenumbersOnlyThatList()
    {
        var document = BlockDocument.Parse("1. a\n2. b\n3. c\n\nText\n\n1. x\n1. y\n");
        document.Split(0, 1);
        Assert.Equal("1. a\n2. \n2. b\n3. c\n\nText\n\n1. x\n1. y\n", document.Serialize());
        // Starting number kept; a marker growing a digit moves its children.
        var nine = BlockDocument.Parse("8. a\n9. b\n   child\n");
        nine.Split(0, 1);
        Assert.Equal("8. a\n9. \n9. b\n   child\n", nine.Serialize());
        // Removing an item closes the gap.
        var removed = BlockDocument.Parse("1. a\n2. b\n3. c\n");
        removed.DeleteRange(1, 1);
        Assert.Equal("1. a\n3. c\n", removed.Serialize());
        // Numbered tasks count too.
        var tasks = BlockDocument.Parse("1. [ ] a\n2. [x] b\n");
        tasks.Split(0, 1);
        Assert.Equal("1. [ ] a\n2. [ ] \n2. [x] b\n", tasks.Serialize());
    }

    [Fact]
    public void IndentAndOutdentCarryChildren()
    {
        var document = BlockDocument.Parse("- a\n- b\n  - c\n    more\n- d\n");
        Assert.True(document.Indent(1));
        Assert.Equal("- a\n  - b\n    - c\n      more\n- d\n", document.Serialize());
        Assert.True(document.Outdent(1));
        Assert.Equal("- a\n- b\n  - c\n    more\n- d\n", document.Serialize());

        var ordered = BlockDocument.Parse("1. a\n2. b\n3. c\n");
        Assert.True(ordered.Indent(1));
        Assert.Equal("1. a\n   1. b\n3. c\n", ordered.Serialize());
    }

    [Fact]
    public void BackspaceLiftsANestedItemOneLevel()
    {
        var document = BlockDocument.Parse("- a\n  - b\n    - c\n");
        Assert.Equal(new CaretTarget(1, 0), document.MergeBackward(1));
        Assert.Equal("- a\n- b\n  - c\n", document.Serialize());
        document.MergeBackward(1);
        Assert.Equal("- a\nb\n  - c\n", document.Serialize());
        Assert.Equal(BlockKind.Paragraph, document.Blocks[1].Kind);
    }

    [Fact]
    public void CommandsApplyToEveryBlockOfARange()
    {
        var document = BlockDocument.Parse("one\n\ntwo\n\n```\ncode\n```\nthree\n");
        Assert.True(document.ConvertRange(0, 7, BlockKind.Ordered));
        Assert.Equal("1. one\n\n1. two\n\n```\ncode\n```\n1. three\n", document.Serialize());
        // All already numbered: the command turns the list off.
        Assert.True(document.ConvertRange(0, 2, BlockKind.Ordered));
        Assert.Equal("one\n\ntwo\n\n```\ncode\n```\n1. three\n", document.Serialize());
        Assert.True(document.ConvertRange(0, 2, BlockKind.Heading, 2));
        Assert.Equal("## one\n\n## two\n\n", document.Serialize()[..16]);

        var lists = BlockDocument.Parse("- a\n- b\n- c\n");
        Assert.True(lists.IndentRange(1, 2, outdent: false));
        Assert.Equal("- a\n  - b\n  - c\n", lists.Serialize());
        Assert.True(lists.IndentRange(1, 2, outdent: true));
        Assert.Equal("- a\n- b\n- c\n", lists.Serialize());

        var text = BlockDocument.Parse("alpha beta\n\ngamma delta\n");
        Assert.Equal((8, 7), text.FormatRange(0, 6, 2, 5, "**", "**"));
        Assert.Equal("alpha **beta**\n\n**gamma** delta\n", text.Serialize());
        Assert.Equal((6, 5), text.FormatRange(0, 8, 2, 7, "**", "**"));
        Assert.Equal("alpha beta\n\ngamma delta\n", text.Serialize());
    }

    [Fact]
    public void ReplaceCrossesFormattingSafely()
    {
        // Plain matches are replaced in place.
        Assert.Equal("a X c", TextFind.ReplaceDisplayed("a b c", 2, 1, "X"));
        // Across bold: formatting the match cuts stays closed.
        Assert.Equal("aX**ld** c", TextFind.ReplaceDisplayed("a **bold** c", 1, 3, "X"));
        // Across a link label.
        Assert.Equal("see [si](https://x.y)X", TextFind.ReplaceDisplayed("see [site](https://x.y) now", 6, 6, "X"));
        // Wholly formatted text keeps its markers.
        Assert.Equal("*X* tail", TextFind.ReplaceDisplayed("*word* tail", 0, 4, "X"));
        // Images are not replaced.
        Assert.Null(TextFind.ReplaceDisplayed("![pic](a.png) x", 0, 3, "X"));
    }
}
