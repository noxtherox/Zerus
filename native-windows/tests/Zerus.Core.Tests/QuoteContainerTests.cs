using Zerus.Core.Editing;

namespace Zerus.Core.Tests;

/// <summary>Lists, code and tables nested in block quotes (MacQuotedCards,
/// MacQuoteEditing): edited in place like their unquoted forms, written back
/// with the quote on every line, and untouched bytes kept.</summary>
public sealed class QuoteContainerTests
{
    [Theory]
    [InlineData("> - one\n> - two\n>   - nested\n")]
    [InlineData("> 1) one\r\n> 2. [x] done\r\n")]
    [InlineData("> ```js\n> let a = 1;\n>\n> ```\nafter\n")]
    [InlineData(">```\n>unterminated\nlazy\n")]
    [InlineData("> > ~~~\n> > deep\n> > ~~~")]
    [InlineData("> | a | b |\n> |---|:-:|\n> | 1 | 2 |\n>\n> text\n")]
    [InlineData("> ```\n")]
    [InlineData(">")]
    public void unedited_quoted_containers_keep_their_bytes(string content) =>
        Assert.Equal(content, BlockDocument.Parse(content).Serialize());

    [Fact]
    public void random_quoted_documents_round_trip_byte_for_byte()
    {
        string[] pieces =
        [
            "> - item", ">- tight", "> 1. one", "> > - deep", ">   - nested", "> - [x] done", "> ```", "> ```js", ">```", "> ~~~",
            "> code line", ">", "> | a | b |", "> |---|---|", ">| 1 | 2 |", "plain", "", "- root", "```", "> > ```", " > spaced",
        ];
        var random = new Random(20261203);
        for (var iteration = 0; iteration < 3000; iteration++)
        {
            var builder = new System.Text.StringBuilder();
            var lines = random.Next(0, 12);
            for (var line = 0; line < lines; line++)
            {
                builder.Append(pieces[random.Next(pieces.Length)]);
                if (line < lines - 1 || random.Next(2) == 0) builder.Append(random.Next(3) == 0 ? "\r\n" : "\n");
            }
            var content = builder.ToString();
            Assert.Equal(content, BlockDocument.Parse(content).Serialize());
        }
    }

    [Fact]
    public void quoted_lists_code_and_tables_are_their_own_blocks()
    {
        var blocks = BlockDocument.Parse("> - [ ] task\n> ```py\n> x = 1\n> ```\n> | a | b |\n> |---|---|\n> | 1 | 2 |\n> plain\n").Blocks;
        Assert.Equal((BlockKind.Task, "> ", "- [ ] ", "task"), (blocks[0].Kind, blocks[0].Quote, blocks[0].Prefix, blocks[0].Text));
        Assert.Equal((BlockKind.Code, "> ", "py", "x = 1"), (blocks[1].Kind, blocks[1].Quote, blocks[1].CodeLanguage, blocks[1].Text));
        Assert.Equal((BlockKind.Table, "| a | b |\n|---|---|\n| 1 | 2 |"), (blocks[2].Kind, blocks[2].Text));
        Assert.Equal((BlockKind.Quote, "> ", "plain"), (blocks[3].Kind, blocks[3].Prefix, blocks[3].Text));
    }

    [Fact]
    public void editing_quoted_code_writes_every_line_back_into_the_quote()
    {
        const string content = "Intro\n\n> ```js\n> let a = 1;\n> ```\n\nOutro\n";
        var document = BlockDocument.Parse(content);
        var code = document.Blocks.ToList().FindIndex(block => block.Kind == BlockKind.Code);
        document.SetText(code, "let a = 2;\n\nlet b = 3;", out _);
        Assert.Equal("Intro\n\n> ```js\n> let a = 2;\n> \n> let b = 3;\n> ```\n\nOutro\n", document.Serialize());
    }

    [Fact]
    public void editing_a_quoted_table_keeps_the_quote_and_line_endings()
    {
        const string content = "> | a | b |\r\n> |---|---|\r\n> | 1 | 2 |\r\nafter\r\n";
        var document = BlockDocument.Parse(content);
        document.SetText(0, "| a | b |\n|---|---|\n| 1 | 3 |", out _);
        Assert.Equal("> | a | b |\r\n> |---|---|\r\n> | 1 | 3 |\r\nafter\r\n", document.Serialize());
    }

    [Fact]
    public void enter_continues_a_quoted_list_and_an_empty_item_leaves_the_list()
    {
        var document = BlockDocument.Parse("> - one\n");
        var target = document.Split(0, 3);
        Assert.Equal(new CaretTarget(1, 0), target);
        document.SetText(1, "two", out _);
        Assert.Equal("> - one\n> - two\n", document.Serialize());

        document.Split(1, 3);
        Assert.Equal((BlockKind.Bullet, "> "), (document.Blocks[2].Kind, document.Blocks[2].Quote));
        document.Split(2, 0);
        Assert.Equal((BlockKind.Quote, "> ", string.Empty), (document.Blocks[2].Kind, document.Blocks[2].Prefix, document.Blocks[2].Quote));
        Assert.Equal("> - one\n> - two\n> \n", document.Serialize());
    }

    [Fact]
    public void typing_a_list_marker_in_quoted_text_starts_a_quoted_list()
    {
        var document = BlockDocument.Parse("> text\n");
        Assert.True(document.SetText(0, "- text", out var shift));
        Assert.Equal(-2, shift);
        Assert.Equal((BlockKind.Bullet, "> ", "text"), (document.Blocks[0].Kind, document.Blocks[0].Quote, document.Blocks[0].Text));
        Assert.Equal("> - text\n", document.Serialize());

        // Typed from an empty paragraph, one key at a time.
        document = BlockDocument.Parse(string.Empty);
        var box = string.Empty;
        foreach (var key in "> 1. first")
        {
            box += key;
            document.SetText(0, box, out _);
            box = document.Blocks[0].Text;
        }
        Assert.Equal("> 1. first", document.Serialize());
        Assert.Equal(BlockKind.Ordered, document.Blocks[0].Kind);
    }

    [Fact]
    public void backspace_and_toggles_change_one_layer_at_a_time()
    {
        var document = BlockDocument.Parse("> - item\n");
        document.MergeBackward(0);
        Assert.Equal("> item\n", document.Serialize());
        document.MergeBackward(0);
        Assert.Equal("item\n", document.Serialize());

        document = BlockDocument.Parse("> - item\n");
        document.Convert(0, BlockKind.Ordered);
        Assert.Equal("> 1. item\n", document.Serialize());
        document.Convert(0, BlockKind.Paragraph);
        Assert.Equal("> item\n", document.Serialize());
        document.Convert(0, BlockKind.Task);
        Assert.Equal("> - [ ] item\n", document.Serialize());
        document.Convert(0, BlockKind.Quote);
        Assert.Equal("- [ ] item\n", document.Serialize());
    }

    [Fact]
    public void tab_nests_only_under_items_of_the_same_quote()
    {
        var document = BlockDocument.Parse("> - one\n> - two\n");
        Assert.True(document.Indent(1));
        Assert.Equal("> - one\n>   - two\n", document.Serialize());
        Assert.True(document.Outdent(1));
        Assert.Equal("> - one\n> - two\n", document.Serialize());

        document = BlockDocument.Parse("- one\n> - two\n");
        Assert.False(document.Indent(1));
    }

    [Fact]
    public void fence_shortcut_in_a_quote_starts_quoted_code_and_code_to_text_stays_quoted()
    {
        var document = BlockDocument.Parse("> x\n");
        document.SetText(0, "```js", out _);
        document.Split(0, 5);
        Assert.Equal((BlockKind.Code, "> "), (document.Blocks[0].Kind, document.Blocks[0].Quote));
        document.SetText(0, "# not a heading\n\nline", out _);
        Assert.Equal("> ```js\n> # not a heading\n> \n> line\n> ```\n", document.Serialize());
        document.CodeToText(0);
        Assert.Equal("> \\# not a heading\n>\n> line\n", document.Serialize());
    }

    [Fact]
    public void the_code_language_is_set_on_the_opening_fence_only()
    {
        var document = BlockDocument.Parse("Intro\r\n  ~~~~ py\r\nx\r\n  ~~~~\r\n");
        Assert.True(document.SetCodeLanguage(1, " js "));
        Assert.Equal("Intro\r\n  ~~~~js\r\nx\r\n  ~~~~\r\n", document.Serialize());
        Assert.True(document.SetCodeLanguage(1, string.Empty));
        Assert.Equal("Intro\r\n  ~~~~\r\nx\r\n  ~~~~\r\n", document.Serialize());

        document = BlockDocument.Parse("> ```\n> a\n> ```\n");
        Assert.True(document.SetCodeLanguage(0, "cs"));
        Assert.Equal("> ```cs\n> a\n> ```\n", document.Serialize());
        Assert.True(document.SetCodeLanguage(0, "a`b"));
        Assert.Equal("> ~~~a`b\n> a\n> ~~~\n", document.Serialize());

        document = BlockDocument.Parse("# T\n\n    indented\n");
        Assert.True(document.SetCodeLanguage(2, "sh"));
        Assert.Equal("# T\n\n```sh\nindented\n```\n", document.Serialize());
    }
}
