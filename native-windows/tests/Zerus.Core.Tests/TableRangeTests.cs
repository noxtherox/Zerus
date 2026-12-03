using Zerus.Core.Editing;

namespace Zerus.Core.Tests;

/// <summary>A text range ending inside a table selects part of its cells
/// (row-major, as the Mac's text view lays them out), and ranges cut through
/// formatting or links keep the Mac's markers.</summary>
public sealed class TableRangeTests
{
    // Blocks: 0 paragraph, 1 table (cells Name, Kind, Apple, **fruit**, Leek, veg), 2 paragraph.
    private const string Note = "Intro text\n| Name | Kind |\n| --- | --- |\n| Apple | **fruit** |\n| Leek | veg |\nAfter words\n";

    [Fact]
    public void TablePositionsAreLinearOverTheCells()
    {
        var document = BlockDocument.Parse(Note);
        Assert.True(document.IsRangeEnd(1));
        Assert.False(document.IsTextBlock(1));
        // Name(4)+1, Kind(4)+1, Apple(5)+1, **fruit**(9)+1, Leek(4)+1, veg(3)+1
        Assert.Equal(35, document.RangeLength(1));
        var table = MarkdownTable.Parse(document.Blocks[1].Text)!;
        Assert.Equal(10, TableRange.Position(table, 1, 0, 0));
        Assert.Equal(19, TableRange.Position(table, 1, 1, 3));
        Assert.Equal((3, 3), TableRange.Locate(TableRange.Cells(table), 19));
    }

    [Fact]
    public void ARangeEndingInATableCopiesTheSelectedCellsText()
    {
        var document = BlockDocument.Parse(Note);
        // From "text" to the middle of "fruit" (cell 3 offset 4: "**fr").
        Assert.Equal("text\nName\n\nKind\n\nApple\n\n**fr**", document.CopyText(0, 6, 1, 20));
        // Within the table: "ple" to "Le".
        Assert.Equal("ple\n\n**fruit**\n\nLe", document.CopyText(1, 12, 1, 28));
        // The whole table is still its Markdown.
        Assert.Equal("| Name | Kind |\n| --- | --- |\n| Apple | **fruit** |\n| Leek | veg |", document.CopyText(1, 0, 1, 35));
    }

    [Fact]
    public void ARangeStartingInATableCopiesTheRemainingCells()
    {
        var document = BlockDocument.Parse(Note);
        Assert.Equal("ek\n\nveg\nAfter", document.CopyText(1, 28, 2, 5));
    }

    [Fact]
    public void DeletingIntoATableKeepsTheGrid()
    {
        var document = BlockDocument.Parse(Note);
        var caret = document.DeleteText(0, 6, 1, 12);
        Assert.Equal(new CaretTarget(0, 6), caret);
        Assert.Equal("Intro \n| Name | Kind |\n| --- | --- |\n| ple | **fruit** |\n| Leek | veg |\nAfter words\n".Replace("| Name | Kind |", "|  |  |", StringComparison.Ordinal), document.Serialize());
    }

    [Fact]
    public void DeletingFromATableJoinsTheRestIntoTheCutCell()
    {
        var document = BlockDocument.Parse(Note);
        document.DeleteText(1, 28, 2, 6);
        Assert.Equal("Intro text\n| Name | Kind |\n| --- | --- |\n| Apple | **fruit** |\n| Lewords |  |\n", document.Serialize());
    }

    [Fact]
    public void DeletingWithinATableClearsCellText()
    {
        var document = BlockDocument.Parse(Note);
        document.DeleteText(1, 12, 1, 28);
        Assert.Equal("Intro text\n| Name | Kind |\n| --- | --- |\n| Ap |  |\n| ek | veg |\nAfter words\n", document.Serialize());
    }

    [Fact]
    public void SlicingKeepsCutFormattingAndLinksClosed()
    {
        const string text = "Some **bold** and [link](https://e.com) end";
        Assert.Equal("**ld** and [li](https://e.com)", InlineMarkdown.Slice(text, 9, 21));
        Assert.Equal(text, InlineMarkdown.Slice(text, 0, text.Length));
        Assert.Equal("Some ", InlineMarkdown.Slice(text, 0, 5));
        Assert.Equal("[[Plan|Pl]]", InlineMarkdown.Slice("See [[Plan]] now", 6, 8));
        Assert.Equal("[ple.com](https://example.com)", InlineMarkdown.Slice("Go <https://example.com>", 16, 23));
        Assert.Equal("`od`", InlineMarkdown.Slice("A `code` b", 4, 6));
    }

    [Fact]
    public void ImagesAreCopiedWholeOrNotAtAll()
    {
        const string text = "x ![pic](a.png) y";
        Assert.Equal("![pic](a.png) y", InlineMarkdown.Slice(text, 2, text.Length));
        Assert.Equal(" y", InlineMarkdown.Slice(text, 5, text.Length));
    }

    [Fact]
    public void CopyingFromInsideFormattingAcrossBlocks()
    {
        var document = BlockDocument.Parse("A *very* long\n\nNext [site](https://s.io) line\n");
        Assert.Equal("*ery* long\n\nNext [si](https://s.io)", document.CopyText(0, 4, 2, 8));
    }
}
