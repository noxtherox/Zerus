using Zerus.Core.Editing;

namespace Zerus.Core.Tests;

/// <summary>A text selection spanning blocks: copy, cut and delete keep the
/// untouched blocks' bytes and join the two partial ends.</summary>
public sealed class TextRangeTests
{
    private const string Note = "# Title here\n\nFirst paragraph text.\n\n- item one\n- item two\n\nLast words.\n";

    [Fact]
    public void CopiesThePartialEndsAndTheBlocksBetween()
    {
        var document = BlockDocument.Parse(Note);
        // Blocks: 0 heading, 1 blank, 2 paragraph, 3 blank, 4 item, 5 item, 6 blank, 7 paragraph.
        Assert.Equal("paragraph text.\n\n- item one\n- item", document.CopyText(2, 6, 5, 4));
        Assert.Equal("# Title here\n\nFirst", document.CopyText(0, 0, 2, 5));
        Assert.Equal("item", document.CopyText(4, 0, 4, 4));
    }

    [Fact]
    public void DeletingJoinsTheEndsAndKeepsOtherBytes()
    {
        var document = BlockDocument.Parse(Note);
        var caret = document.DeleteText(2, 6, 5, 5);
        Assert.Equal(new CaretTarget(2, 6), caret);
        Assert.Equal("# Title here\n\nFirst two\n\nLast words.\n", document.Serialize());
    }

    [Fact]
    public void DeletingWithinOneBlock()
    {
        var document = BlockDocument.Parse(Note);
        Assert.Equal(new CaretTarget(7, 0), document.DeleteText(7, 0, 7, 5));
        Assert.EndsWith("\n\nwords.\n", document.Serialize(), StringComparison.Ordinal);
    }

    [Fact]
    public void CodeAtAnEndKeepsItsUnselectedLinesAsCode()
    {
        var document = BlockDocument.Parse("Intro text\n\n```js\nlet a;\nlet b;\n```\nAfter\n");
        Assert.False(document.IsTextBlock(2));
        Assert.True(document.IsRangeEnd(2));
        Assert.Equal("text\n\n```js\nlet a;\nlet\n```", document.CopyText(0, 6, 2, 10));
        var caret = document.DeleteText(0, 6, 2, 10);
        Assert.Equal(new CaretTarget(0, 6), caret);
        Assert.Equal("Intro \n```js\n b;\n```\nAfter\n", document.Serialize());
    }

    [Fact]
    public void CodeAtTheStartAndTablesInside()
    {
        const string note = "```\none\ntwo\n```\n| a | b |\n|---|---|\n| 1 | 2 |\nEnd here\n";
        var document = BlockDocument.Parse(note);
        // A table is a range end (a cell position); here it is wholly inside.
        Assert.True(document.IsRangeEnd(1));
        Assert.Equal("```\ntwo\n```\n| a | b |\n|---|---|\n| 1 | 2 |\nEnd", document.CopyText(0, 4, 2, 3));
        document.DeleteText(0, 4, 2, 3);
        Assert.Equal("```\none\n```\n here\n", document.Serialize());
    }

    [Fact]
    public void CrlfNotesKeepTheirLineEndings()
    {
        var document = BlockDocument.Parse("One two\r\n\r\nThree four\r\n");
        Assert.Equal("two\r\n\r\nThree", document.CopyText(0, 4, 2, 5));
        document.DeleteText(0, 3, 2, 5);
        Assert.Equal("One four\r\n", document.Serialize());
    }
}
