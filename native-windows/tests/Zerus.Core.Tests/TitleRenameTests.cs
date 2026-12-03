namespace Zerus.Core.Tests;

/// <summary>
/// NativeNoteRename.content around block quotes and list items. Expected
/// title lines come from cmark-gfm with source positions (the parser
/// swift-markdown 0.9.0 wraps, through swift-cmark 0.9.0), with the Swift
/// end-column adjustment; the rewritten notes follow the Swift code exactly.
/// </summary>
public sealed class TitleRenameTests
{
    [Theory]
    // A heading inside a quote or list item is not a document child: the Mac
    // inserts a new title before the body.
    [InlineData("> # Quoted\n\nBody\n", "# New\n\n> # Quoted\n\nBody\n")]
    [InlineData("- # Listed\n- b\n", "# New\n\n- # Listed\n- b\n")]
    [InlineData("1. item\n\n   # In item\n", "# New\n\n1. item\n\n   # In item\n")]
    [InlineData("- a\n\t# Tab\n", "# New\n\n- a\n\t# Tab\n")]
    [InlineData("> Title\n> ===\n\nBody\n", "# New\n\n> Title\n> ===\n\nBody\n")]
    // A type 7 HTML block closes the quote and holds the heading.
    [InlineData("> a\n<custom>\n# T\n", "# New\n\n> a\n<custom>\n# T\n")]
    // Headings outside the containers are the title.
    [InlineData("- item\n  # Nested\n# Real\n", "- item\n  # Nested\n# New\n")]
    [InlineData("- item\n\n # Top\n", "- item\n\n# New\n")]
    [InlineData("> quote\n# After\n", "> quote\n# New\n")]
    [InlineData("> - a\n>\n>   # Deep\n# Out\n", "> - a\n>\n>   # Deep\n# New\n")]
    // An unmatched list item closes its fenced code block.
    [InlineData("- ```\n# Title\n```\n", "- ```\n# New\n```\n")]
    [InlineData("- a\r\n  # Nested\r\n# Real\r\n", "- a\r\n  # Nested\r\n# New\r\n")]
    public void TitlesInsideQuotesAndListItemsFollowTheMac(string body, string expected) =>
        Assert.Equal(expected, NoteMoves.TitledContent(body, "New"));

    [Theory]
    // cmark-gfm ends a setext heading on the line that closes it; the Swift
    // code steps back only when that line is empty, so a non-empty next line
    // is replaced with the title, as on the Mac.
    [InlineData("Title\n===\nNext\n", "# New\n")]
    [InlineData("Title\n===\n\nNext\n", "# New\n\nNext\n")]
    [InlineData("Title\n===", "# New")]
    public void SetextTitlesEndWhereSwiftMarkdownEndsThem(string body, string expected) =>
        Assert.Equal(expected, NoteMoves.TitledContent(body, "New"));

    [Theory]
    [InlineData("- item\n  # Nested\n# Real\n", 2, 2)]
    [InlineData("> - a\n>\n>   # Deep\n# Out\n", 3, 3)]
    [InlineData("Title\n===\nNext\n", 0, 2)]
    [InlineData("Title\n===\n\nNext\n", 0, 1)]
    public void TitleLinesMatchCmark(string body, int first, int last) =>
        Assert.Equal((first, last), MoveMarkdown.FirstTitleHeading(body));

    [Theory]
    [InlineData("> # Quoted\n")]
    [InlineData("- # Listed\n")]
    [InlineData("1. item\n\n   # In item\n")]
    public void HeadingsInContainersAreNotTitles(string body) => Assert.Null(MoveMarkdown.FirstTitleHeading(body));

    [Theory]
    // A GFM table under a paragraph before the title is not reproduced.
    [InlineData("Intro\n| a |\n|---|\nT\n===\n")]
    // Reference definitions are resolved before a setext underline.
    [InlineData("[a]: /u\nTitle\n===\n")]
    public void UnreproducedBlocksBeforeTheTitleAreRefused(string body) =>
        Assert.Throws<NoteOperationException>(() => NoteMoves.TitledContent(body, "New"));
}
