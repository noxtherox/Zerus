using Zerus.Core.Editing;

namespace Zerus.Core.Tests;

/// <summary>The Insert/Edit link sheet's source links (MacLinkEditRequest
/// sourceLinks, MacMarkdown.applyLink).</summary>
public sealed class InlineLinksTests
{
    [Fact]
    public void FindsMarkdownWikiAndAutolinks()
    {
        const string text = "See [the **site**](https://example.com \"Home\") and [[zerus:a1|Plan]] or <https://x.org>.";
        var links = InlineLinks.Find(text);
        Assert.Equal(3, links.Count);

        Assert.Equal("[the **site**](https://example.com \"Home\")", text.Substring(links[0].Start, links[0].Length));
        Assert.Equal("the **site**", links[0].SourceLabel(text));
        Assert.Equal("https://example.com", links[0].Destination);
        Assert.Equal("Home", links[0].Title);
        Assert.False(links[0].IsWiki);
        Assert.Null(InlineLinks.NoteTarget(links[0]));
        Assert.Equal("the site", InlineLinks.PlainLabel(links[0].SourceLabel(text)));

        Assert.True(links[1].IsWiki);
        Assert.Equal("zerus:a1", links[1].Destination);
        Assert.Equal("Plan", links[1].SourceLabel(text));
        Assert.Equal("zerus:a1", InlineLinks.NoteTarget(links[1]));

        Assert.True(links[2].IsAutolink);
        Assert.Equal("https://x.org", links[2].Destination);
    }

    [Theory]
    [InlineData("![alt](pic.png)")]
    [InlineData("`[code](https://example.com)`")]
    [InlineData("\\[not](https://example.com)")]
    [InlineData("[no destination]")]
    public void IgnoresImagesCodeAndEscapes(string text) => Assert.Empty(InlineLinks.Find(text));

    [Fact]
    public void ReadsAngleDestinationsAndNoteFragments()
    {
        var angle = InlineLinks.Find("[a](<https://example.com/a b>)").Single();
        Assert.Equal("https://example.com/a b", angle.Destination);
        var fragment = InlineLinks.Find("[Q&A](#zerus-note:Q%26A%7CQ%26A)").Single();
        Assert.Equal("Q&A", InlineLinks.NoteTarget(fragment));
        Assert.Equal("Plan", InlineLinks.NoteTarget(InlineLinks.Find("[[Plan]]").Single()));
    }

    [Theory]
    [InlineData(5, 0, true)]   // caret inside the label
    [InlineData(4, 0, true)]   // caret at the link's start
    [InlineData(31, 0, false)] // caret just after the link
    [InlineData(0, 6, true)]   // a selection overlapping it
    [InlineData(0, 3, false)]
    public void FindsTheLinkAtTheCaretOrSelection(int start, int length, bool found)
    {
        const string text = "See [site](https://example.com) now";
        Assert.Equal(found, InlineLinks.At(text, start, length) is not null);
    }

    [Fact]
    public void WritesWebLinksThatStayWhole()
    {
        Assert.Equal("[a\\*b \\[c\\]](https://e.com/x%20y%28z%29)", InlineLinks.WebMarkdown("a*b [c]", "https://e.com/x y(z)", null));
        Assert.Equal("[**kept**](https://e.com \"Say \\\"hi\\\"\")", InlineLinks.WebMarkdown("**kept**", "https://e.com", "Say \"hi\"", labelIsMarkdown: true));
        var parsed = InlineLinks.Find(InlineLinks.WebMarkdown("a*b [c]", "https://e.com/x y(z)", "T")).Single();
        Assert.Equal("a*b [c]", InlineLinks.PlainLabel(parsed.SourceLabel(InlineLinks.WebMarkdown("a*b [c]", "https://e.com/x y(z)", "T"))));
        Assert.Equal("https://e.com/x%20y%28z%29", parsed.Destination);
        Assert.Equal("T", parsed.Title);
    }

    [Fact]
    public void NoteLinksTakeDisplayText()
    {
        var note = new ScannedNote(null, "Work/Plan.md", "C:/v/Work/Plan.md", "Plan", "---\nzerus-id: c1\n---\n# Plan\n", false, false, "r", 0, new());
        Assert.Equal("[[zerus:c1|Plan]]", NoteOperations.LinkMarkdown(note, null));
        Assert.Equal("[[zerus:c1|the plan]]", NoteOperations.LinkMarkdown(note, "the plan"));
        Assert.StartsWith("[a \\[b\\]](#zerus-note:", NoteOperations.LinkMarkdown(note, "a [b]"), StringComparison.Ordinal);
    }
}
