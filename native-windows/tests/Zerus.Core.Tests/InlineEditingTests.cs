using Zerus.Core.Editing;

namespace Zerus.Core.Tests;

/// <summary>Editing a block's formatted text without its Markdown syntax
/// (the Windows editor's Mac-style rich editing).</summary>
public sealed class InlineEditingTests
{
    /// <summary>Types <paramref name="text"/> one character at a time at a shown caret.</summary>
    private static (string Source, int Caret) Type(string source, int caret, string text, (string, string)? wrap = null)
    {
        InlineEditing.Typing? typing = null;
        foreach (var c in text)
        {
            var result = InlineEditing.Replace(source, caret, caret, c.ToString(), typing, wrap);
            (source, caret, typing) = (result.Source, result.Caret, result.Typing);
            wrap = null;
        }
        return (source, caret);
    }

    [Fact]
    public void RendersWithoutSyntaxAndMapsOffsets()
    {
        var shown = InlineRendering.Of("a **bold** \\* [link](https://x.org) `c`");
        Assert.Equal("a bold * link c", shown.Display);
        Assert.Equal(InlineStyle.Bold, shown.Styles[2]);
        Assert.Equal(11, shown.Starts[7]); // the escape's backslash
        Assert.Equal(13, shown.Ends[7]);
        Assert.Equal(0, shown.CaretToSource(0));
        Assert.Equal(8, shown.CaretToSource(6)); // after "bold", inside the markers
        Assert.Equal(shown.Source.Length, shown.CaretToSource(shown.Length));
        Assert.Equal(4, shown.SelectionStartToSource(2));
        Assert.Equal(8, shown.SelectionEndToSource(6));
        Assert.Equal(6, shown.CaretToDisplay(8));
        Assert.Equal(2, shown.CaretToDisplay(4));
    }

    [Fact]
    public void TypingInsideAndAfterFormattingKeepsIt()
    {
        Assert.Equal(("**bxold**", 2), Type("**bold**", 1, "x"));
        Assert.Equal(("**boldly**", 6), Type("**bold**", 4, "ly"));
        Assert.Equal(("x**bold**", 1), Type("**bold**", 0, "x"));
    }

    [Fact]
    public void TypingAfterLinksAndCodeLeavesThem()
    {
        Assert.Equal("[a](u)b", Type("[a](u)", 1, "b").Source);
        Assert.Equal("`a`b", Type("`a`", 1, "b").Source);
        Assert.Equal("[[n|a]]b", Type("[[n|a]]", 1, "b").Source);
    }

    [Fact]
    public void SpaceAtTheEndOfFormattingContinuesItWhenTextFollows()
    {
        Assert.Equal(("**bold** ", 5), Type("**bold**", 4, " "));
        Assert.Equal(("**bold more**", 9), Type("**bold**", 4, " more"));
        Assert.Equal(("**bold**  x", 7), Type("**bold**", 4, "  x"));
    }

    [Fact]
    public void TypedSyntaxStaysTextUnlessItCompletesFormatting()
    {
        Assert.Equal(("**bold**", 4), Type("", 0, "**bold**"));
        Assert.Equal(("*it*", 2), Type("", 0, "*it*"));
        Assert.Equal(("`code`", 4), Type("", 0, "`code`"));
        Assert.Equal(("`code`!", 5), Type("", 0, "`code`!"));
        // Typing continues after the completed formatting.
        Assert.Equal(("**b** c", 3), Type("", 0, "**b** c"));
        // A marker that would reformat text after the caret stays a character.
        var shown = InlineRendering.Of(Type("a *b*", 0, "*").Source);
        Assert.Equal("*a b", shown.Display);
        Assert.Equal(InlineStyle.Italic, shown.Styles[3]);
    }

    [Fact]
    public void BoldWithNothingSelectedFormatsTypedText()
    {
        Assert.Equal(("a **bc**", 4), Type("a ", 2, "bc", ("**", "**")));
        Assert.Equal(("a **b c**", 5), Type("a ", 2, "b c", ("**", "**")));
    }

    [Fact]
    public void DeletingKeepsFormattingClosed()
    {
        Assert.Equal("**bld**", InlineEditing.Replace("**bold**", 1, 2, "").Source);
        Assert.Equal(string.Empty, InlineEditing.Replace("**bold**", 0, 4, "").Source);
        Assert.Equal("x", InlineEditing.Replace("**b**x", 0, 1, "").Source);
        Assert.Equal("**bo**xt", InlineEditing.Replace("**bold** text", 2, 7, "").Source);
        Assert.Equal("**abcd**", InlineEditing.Replace("**ab** **cd**", 2, 3, "").Source);
        Assert.Equal("ab", InlineEditing.Replace("a\\*b", 1, 2, "").Source);
    }

    [Fact]
    public void ImagesAndLineBreaksAreOneUnit()
    {
        var shown = InlineRendering.Of("a![cat](c.png)b");
        Assert.Equal("a🖼 catb", shown.Display);
        Assert.Equal("ab", InlineEditing.Replace(shown.Source, 3, 4, "").Source);
        Assert.Equal("a![cat](c.png)xb", Type(shown.Source, 6, "x").Source);
        Assert.Equal("ab", InlineEditing.Replace("a<br>b", 1, 2, "").Source);
        Assert.Equal("a<br>xb", Type("a<br>b", 2, "x").Source);
    }

    [Fact]
    public void ReplacingASelectionTypesOverIt()
    {
        Assert.Equal("**bXd**", InlineEditing.Replace("**bold**", 1, 3, "X").Source);
        Assert.Equal("a  c", InlineEditing.Replace("a **b** c", 2, 3, "").Source);
    }

    [Fact]
    public void SplittingAndJoiningBlocksKeepsFormattingClosed()
    {
        Assert.Equal(("**bo**", "**ld** x"), InlineEditing.Split("**bold** x", 4));
        Assert.Equal(("[we](u)", "[b](u)"), InlineEditing.Split("[web](u)", 3));
        Assert.Equal(("**abcd**", 4), InlineEditing.Concat("**ab**", "**cd**"));
        Assert.Equal(("**ab** cd", 6), InlineEditing.Concat("**ab**", " cd"));
    }

    [Fact]
    public void EnterInsideBoldSplitsTheBoldText()
    {
        var document = BlockDocument.Parse("A **bold** word\n");
        var target = document.Split(0, 6);
        Assert.Equal("A **bo**", document.Blocks[0].Text);
        Assert.Equal("**ld** word", document.Blocks[target.Block].Text);

        // Backspace at the start of the second item joins the bold text again.
        var list = BlockDocument.Parse("- A **bo**\n- **ld** word\n");
        list.MergeBackward(1); // the first Backspace removes the list marker
        var merged = list.MergeBackward(1);
        Assert.Equal("A **bold** word", list.Blocks[0].Text);
        Assert.Equal(new CaretTarget(0, 6), merged);
    }
}
