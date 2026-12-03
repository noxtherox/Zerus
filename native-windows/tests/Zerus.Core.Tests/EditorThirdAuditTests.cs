using Zerus.Core.Editing;

namespace Zerus.Core.Tests;

/// <summary>Find options, code-block stripping, table copy and multi-line
/// Paste and Match Style (third editor audit).</summary>
public sealed class EditorThirdAuditTests
{
    [Fact]
    public void FindHonoursIgnoreCaseAndMatchMode()
    {
        const string text = "Cat catalog bobcat cat. CAT_x cat";
        Assert.Equal([0, 4, 15, 19, 24, 30], TextFind.Matches(text, "cat", FindOptions.Default));
        Assert.Equal([4, 15, 19, 30], TextFind.Matches(text, "cat", new FindOptions(IgnoreCase: false)));
        Assert.Equal([0, 4, 19, 24, 30], TextFind.Matches(text, "cat", new FindOptions(Mode: FindMatchMode.StartsWith)));
        Assert.Equal([0, 19, 30], TextFind.Matches(text, "cat", new FindOptions(Mode: FindMatchMode.FullWord)));
        Assert.Empty(TextFind.Matches(text, "", FindOptions.Default));
        // A rejected position doesn't hide an overlapping later one.
        Assert.Equal([3], TextFind.Matches("xa a a", "a a", new FindOptions(Mode: FindMatchMode.FullWord)));
    }

    [Fact]
    public void PastedCodeBlocksBecomeLiteralProse()
    {
        Assert.Equal("Intro\n\nif \\(a\\) \\{  \n  b\\(\\)\\;  \n\\}\n\nEnd\n",
            CodeBlockPaste.WithoutCodeBlocks("Intro\n\n```js\nif (a) {\n  b();\n}\n```\n\nEnd\n"));
        // Indented code, quoted fences, and text without code are handled too.
        Assert.Equal("# T\n\nx \\= 1  \ny\n", CodeBlockPaste.WithoutCodeBlocks("# T\n\n    x = 1\n    y\n"));
        Assert.Equal("> a\\*b  \n> c\n", CodeBlockPaste.WithoutCodeBlocks("> ```\n> a*b\n> c\n> ```\n"));
        Assert.Equal("Plain *text*\n", CodeBlockPaste.WithoutCodeBlocks("Plain *text*\n"));
        var parsed = BlockDocument.Parse(CodeBlockPaste.WithoutCodeBlocks("```\n# not a heading\n- not a list\n```\n"));
        Assert.DoesNotContain(parsed.Blocks, block => block.Kind is BlockKind.Code or BlockKind.Heading or BlockKind.Bullet);
    }

    [Fact]
    public void TableCellsAndRowsCopyAsGrid()
    {
        var table = MarkdownTable.Parse("| A | B | C |\n|---|:-:|---|\n| 1 | 2 | 3 |\n| x\\|y | **b** | \"q\" |")!;
        // Starts: A0 B2 C4 | 1:6 2:8 3:10 | x\|y:12 **b**:17 "q":23; length 27.
        var cells = TableRange.Grid(table, 2, 5)!.Value;
        Assert.Equal("B\tC", cells.Tsv);
        Assert.Equal(2, cells.Table.Columns);
        Assert.Equal(TableAlignment.Center, cells.Table.Alignments[0]);
        Assert.Equal("1\t2\t3", TableRange.Grid(table, 6, 11)!.Value.Tsv);
        Assert.Equal("1\t2\t3\nx|y\tb\t\"\"\"q\"\"\"", TableRange.Grid(table, 6, 26)!.Value.Tsv);
        Assert.Equal(2, TableRange.Grid(table, 6, 26)!.Value.Table.Rows.Count);
        Assert.Same(table, TableRange.Grid(table, 0, 27)!.Value.Table);
        // Partial cells, one cell, and irregular cross-row ranges stay text copies.
        Assert.Null(TableRange.Grid(table, 7, 11));
        Assert.Null(TableRange.Grid(table, 2, 3));
        Assert.Null(TableRange.Grid(table, 2, 9));
    }

    [Fact]
    public void PasteAndMatchStyleKeepsLinesLiteralInTheBlockStyle()
    {
        var list = BlockDocument.Parse("- item\n");
        var markdown = PlainPaste.Markdown(list.Blocks[0], 4, "one\n# two\n3. three\n\n*four*");
        Assert.Equal("one\n- \\# two\n- 3\\. three\n\n- \\*four\\*", markdown);
        list.Paste(0, 4, 0, markdown);
        Assert.Equal("- itemone\n- \\# two\n- 3\\. three\n\n- \\*four\\*\n", list.Serialize());
        Assert.All(list.Blocks.Where(block => block.Kind != BlockKind.Blank && block.Text.Length > 0), block => Assert.Equal(BlockKind.Bullet, block.Kind));

        var ordered = BlockDocument.Parse("1. a\n");
        Assert.Equal("b\n2. c\n3. d", PlainPaste.Markdown(ordered.Blocks[0], 1, "b\nc\nd"));
        var quote = BlockDocument.Parse("> q\n");
        Assert.Equal("x\n> \\- y", PlainPaste.Markdown(quote.Blocks[0], 1, "x\n- y"));
        var heading = BlockDocument.Parse("# H\n");
        Assert.Equal("x\n\\> y", PlainPaste.Markdown(heading.Blocks[0], 1, "x\n> y"));
        // At the start of an empty paragraph, the first line can't become a marker either.
        var empty = BlockDocument.Parse("\n");
        Assert.Equal("\\- a\nb", PlainPaste.Markdown(empty.Blocks[0], 0, "- a\nb"));
    }

    [Fact]
    public void FindStepsWrapOnlyWithWrapAround()
    {
        Assert.Equal(0, TextFind.Step(2, 1, 3, wrapAround: true));
        Assert.Equal(2, TextFind.Step(0, -1, 3, wrapAround: true));
        Assert.Null(TextFind.Step(2, 1, 3, wrapAround: false));
        Assert.Null(TextFind.Step(0, -1, 3, wrapAround: false));
        Assert.Equal(1, TextFind.Step(0, 1, 3, wrapAround: false));
        Assert.Null(TextFind.Step(0, 1, 0, wrapAround: true));
    }
}
