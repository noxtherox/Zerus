using System.Text;
using Zerus.Core.Editing;

namespace Zerus.Core.Tests;

public sealed class BlockParsingTests
{
    [Theory]
    [InlineData("")]
    [InlineData("\n")]
    [InlineData("# Title")]
    [InlineData("# Title\n\nBody\n")]
    [InlineData("﻿---\r\nzerus-id: 019f7922-8fae-7733-8357-48b16a134c38\r\n---\r\n# Café\r\n\r\n- a\r\n  - b\r\n")]
    [InlineData("```js\nconst a = 1;\n\n```\nafter")]
    [InlineData("```\nunterminated\ncode")]
    [InlineData("~~~~\n```\nstill code\n~~~~\n")]
    [InlineData("| a | b |\n|---|:-:|\n| 1 | 2 |\n\ntext")]
    [InlineData("---\nnever closed\n")]
    [InlineData("1) one\n2) two\n10. ten\n")]
    [InlineData("> quote\n>> nested\n> - [x] done\n")]
    [InlineData("  indented paragraph\t\n\t\n***\n- - -\n")]
    public void unedited_documents_serialize_to_the_exact_original(string content) =>
        Assert.Equal(content, BlockDocument.Parse(content).Serialize());

    [Fact]
    public void random_documents_round_trip_byte_for_byte()
    {
        string[] pieces =
        [
            "# Heading", "###### Six", "#NoSpace", "Paragraph with **bold** and `code`", "", "   ", "\t",
            "- bullet", "* star", "+ plus", "-", "- [ ] task", "- [x] done", "1. one", "12) twelve",
            "> quote", "> > nested", "```", "```python", "~~~", "    indented code", "---", "***", "___",
            "| a | b |", "|---|---|", "| 1 | 2 |", "[link](https://example.com)", "<!-- comment -->",
            "Café ünïcødé 😀", "\\# escaped", "[[Wiki|Label]]",
        ];
        var random = new Random(20261202);
        for (var iteration = 0; iteration < 3000; iteration++)
        {
            var builder = new StringBuilder();
            if (random.Next(4) == 0) builder.Append('﻿');
            if (random.Next(3) == 0) builder.Append("---\nstatus: draft\n---\n");
            var newline = random.Next(2) == 0 ? "\n" : "\r\n";
            var lines = random.Next(0, 14);
            for (var line = 0; line < lines; line++)
            {
                builder.Append(pieces[random.Next(pieces.Length)]);
                if (line < lines - 1 || random.Next(2) == 0) builder.Append(random.Next(10) == 0 ? (newline == "\n" ? "\r\n" : "\n") : newline);
            }
            var content = builder.ToString();
            Assert.Equal(content, BlockDocument.Parse(content).Serialize());
        }
    }

    [Fact]
    public void frontmatter_is_kept_out_of_the_blocks()
    {
        var document = BlockDocument.Parse("---\nzerus-id: x\n---\n# Note\n");
        Assert.Equal("---\nzerus-id: x\n---\n", document.Header);
        Assert.Equal(BlockKind.Heading, document.Blocks[0].Kind);
        Assert.Equal("Note", document.Blocks[0].Text);
    }

    [Fact]
    public void lines_are_classified_with_their_markers_as_prefix()
    {
        var blocks = BlockDocument.Parse("## Two\n- [x] Done\n  3. Three\n> Quote\n```cs\nx\n```\n").Blocks;
        Assert.Equal((BlockKind.Heading, "## ", "Two"), (blocks[0].Kind, blocks[0].Prefix, blocks[0].Text));
        Assert.Equal(2, blocks[0].HeadingLevel);
        Assert.True(blocks[1].IsChecked);
        Assert.Equal((BlockKind.Ordered, 2, 3), (blocks[2].Kind, blocks[2].Indent, blocks[2].Number));
        Assert.Equal(BlockKind.Quote, blocks[3].Kind);
        Assert.Equal((BlockKind.Code, "cs", "x"), (blocks[4].Kind, blocks[4].CodeLanguage, blocks[4].Text));
    }
}

public sealed class BlockEditingTests
{
    private static BlockDocument Edit(string content, Action<BlockDocument> action)
    {
        var document = BlockDocument.Parse(content);
        action(document);
        return document;
    }

    [Fact]
    public void editing_one_block_leaves_every_other_byte_unchanged()
    {
        const string content = "﻿---\r\nzerus-pinned: true\r\n---\r\n# Title\r\n\r\nOld text  \r\n- keep *this*\r\n";
        var document = Edit(content, d => d.SetText(2, "New text", out _));
        Assert.Equal(content.Replace("Old text  ", "New text", StringComparison.Ordinal), document.Serialize());
    }

    [Fact]
    public void typing_a_marker_in_a_paragraph_converts_it()
    {
        var document = BlockDocument.Parse("text\n");
        Assert.True(document.SetText(0, "## Heading", out var shift));
        Assert.Equal(-3, shift);
        Assert.Equal((BlockKind.Heading, "Heading"), (document.Blocks[0].Kind, document.Blocks[0].Text));

        document = BlockDocument.Parse("x\n");
        document.SetText(0, "- [ ] buy milk", out _);
        Assert.Equal(BlockKind.Task, document.Blocks[0].Kind);
        Assert.Equal("- [ ] buy milk\n", document.Serialize());

        document = BlockDocument.Parse("- item\n");
        Assert.True(document.SetText(0, "[ ] item", out shift));
        Assert.Equal((BlockKind.Task, -4), (document.Blocks[0].Kind, shift));
        Assert.Equal("- [ ] item\n", document.Serialize());
    }

    [Theory]
    [InlineData("## Favourites", BlockKind.Heading, "## ", "Favourites")]
    [InlineData("- [ ] Buy milk", BlockKind.Task, "- [ ] ", "Buy milk")]
    [InlineData("12. Twelve", BlockKind.Ordered, "12. ", "Twelve")]
    [InlineData("> Quoted", BlockKind.Quote, "> ", "Quoted")]
    [InlineData("-not a list", BlockKind.Paragraph, "", "-not a list")]
    [InlineData("#hashtag", BlockKind.Paragraph, "", "#hashtag")]
    public void typing_shortcuts_one_key_at_a_time_converts_once_the_space_is_typed(string typed, BlockKind kind, string prefix, string text)
    {
        var document = BlockDocument.Parse("");
        var box = string.Empty;
        foreach (var key in typed)
        {
            // Mirror the text box: on conversion it shows the text without the marker.
            box += key;
            document.SetText(0, box, out _);
            box = document.Blocks[0].Text;
        }
        Assert.Equal((kind, prefix, text), (document.Blocks[0].Kind, document.Blocks[0].Prefix, document.Blocks[0].Text));
        Assert.Equal(typed, document.Serialize());
    }

    [Fact]
    public void enter_continues_lists_and_numbering()
    {
        var document = Edit("1. one\n", d => Assert.Equal(new CaretTarget(1, 0), d.Split(0, 3)));
        Assert.Equal("1. one\n2. \n", document.Serialize());

        document = Edit("- [x] done", d => d.Split(0, 2));
        Assert.Equal("- [x] do\n- [ ] ne", document.Serialize());

        document = Edit("9. nine\n", d => d.Split(0, 4));
        Assert.Equal("9. nine\n10. \n", document.Serialize());
    }

    [Fact]
    public void enter_on_an_empty_item_outdents_then_leaves_the_list()
    {
        var document = Edit("- a\n  - \n", d => d.Split(1, 0));
        Assert.Equal("- a\n- \n", document.Serialize());
        document.Split(1, 0);
        Assert.Equal("- a\n\n", document.Serialize());
        Assert.Equal(BlockKind.Paragraph, document.Blocks[1].Kind);
    }

    [Fact]
    public void enter_in_a_paragraph_starts_a_separate_paragraph()
    {
        var document = Edit("Hello world\n", d => Assert.Equal(new CaretTarget(2, 0), d.Split(0, 5)));
        Assert.Equal("Hello\n\n world\n", document.Serialize());

        document = Edit("# Title", d => d.Split(0, 7));
        Assert.Equal("# Title\n\n", document.Serialize());
        Assert.Equal(BlockKind.Paragraph, document.Blocks[2].Kind);
    }

    [Fact]
    public void enter_after_a_fence_opens_a_code_block()
    {
        var document = Edit("x\n", d =>
        {
            d.SetText(0, "```python", out _);
            Assert.Equal(BlockKind.Paragraph, d.Blocks[0].Kind);
            d.Split(0, 9);
        });
        Assert.Equal(BlockKind.Code, document.Blocks[0].Kind);
        Assert.Equal("python", document.Blocks[0].CodeLanguage);
        document.SetText(0, "print(1)\rprint(2)", out _);
        Assert.Equal("```python\nprint(1)\nprint(2)\n```\n", document.Serialize());
    }

    [Fact]
    public void editing_an_unterminated_fence_keeps_its_first_line()
    {
        var document = Edit("```python", d => d.SetText(0, "print(1)", out _));
        Assert.Equal("```python\nprint(1)", document.Serialize());
    }

    [Fact]
    public void backspace_unwraps_structure_then_joins_paragraphs()
    {
        var document = Edit("First\n\n- second\n", d => Assert.Equal(new CaretTarget(2, 0), d.MergeBackward(2)));
        Assert.Equal("First\n\nsecond\n", document.Serialize());
        Assert.Equal(new CaretTarget(0, 5), document.MergeBackward(2));
        Assert.Equal("Firstsecond\n", document.Serialize());
        Assert.Null(document.MergeBackward(0));
    }

    [Fact]
    public void joining_the_last_line_keeps_a_missing_final_newline()
    {
        var document = Edit("a\nb", d => d.MergeBackward(1));
        Assert.Equal("ab", document.Serialize());
    }

    [Fact]
    public void tab_nests_under_the_previous_item_and_shift_tab_undoes_it()
    {
        var document = Edit("1. one\n2. two\n", d => Assert.True(d.Indent(1)));
        Assert.Equal("1. one\n   2. two\n", document.Serialize());
        Assert.False(document.Indent(1));
        Assert.True(document.Outdent(1));
        Assert.Equal("1. one\n2. two\n", document.Serialize());
        Assert.False(BlockDocument.Parse("- first\n").Indent(0));
    }

    [Fact]
    public void toggling_a_task_only_changes_its_box()
    {
        var document = Edit("  * [ ] Call *Ana*\r\n", d => d.ToggleTask(0));
        Assert.Equal("  * [x] Call *Ana*\r\n", document.Serialize());
        document.ToggleTask(0);
        Assert.Equal("  * [ ] Call *Ana*\r\n", document.Serialize());
    }

    [Fact]
    public void new_lines_follow_the_note_line_endings()
    {
        var document = Edit("- a\r\n", d => d.Split(0, 3));
        Assert.Equal("- a\r\n- \r\n", document.Serialize());
    }

    [Fact]
    public void convert_changes_block_type_and_keeps_text()
    {
        var document = Edit("Plan\n", d => d.Convert(0, BlockKind.Heading, 2));
        Assert.Equal("## Plan\n", document.Serialize());
        document.Convert(0, BlockKind.Task);
        Assert.Equal("- [ ] Plan\n", document.Serialize());
        document.Convert(0, BlockKind.Paragraph);
        Assert.Equal("Plan\n", document.Serialize());
    }
}

public sealed class InlineMarkdownTests
{
    private static string Display(string source) => string.Concat(InlineMarkdown.Parse(source).Select(run => run.Text));

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("**bold** and *it* and ~~gone~~", "bold and it and gone")]
    [InlineData("`**not bold**`", "**not bold**")]
    [InlineData("[Zerus](https://zerus.app) site", "Zerus site")]
    [InlineData("[[Note Name|shown]] and [[Other]]", "shown and Other")]
    [InlineData("snake_case_name stays", "snake_case_name stays")]
    [InlineData("2 * 3 * 4", "2 * 3 * 4")]
    [InlineData("**unclosed", "**unclosed")]
    [InlineData("\\*literal\\*", "*literal*")]
    [InlineData("<https://example.com>", "https://example.com")]
    public void formats_inline_markdown_for_display(string source, string expected) =>
        Assert.Equal(expected, Display(source));

    [Fact]
    public void styles_and_targets_are_reported()
    {
        var runs = InlineMarkdown.Parse("a **b *c*** [d](u)");
        Assert.Contains(runs, run => run.Text == "b " && run.Style == InlineStyle.Bold);
        Assert.Contains(runs, run => run.Text == "c" && run.Style == (InlineStyle.Bold | InlineStyle.Italic));
        Assert.Contains(runs, run => run.Text == "d" && run.Style == InlineStyle.Link && run.Target == "u");
    }

    [Fact]
    public void display_offsets_map_back_to_source()
    {
        const string source = "a **bold** [link](u)";
        var runs = InlineMarkdown.Parse(source);
        var display = string.Concat(runs.Select(run => run.Text));
        for (var offset = 0; offset < display.Length; offset++)
        {
            Assert.Equal(display[offset], source[InlineMarkdown.SourceOffset(runs, offset)]);
        }
        Assert.Equal(source.Length - 4, InlineMarkdown.SourceOffset(runs, display.Length));
    }

    [Fact]
    public void every_run_has_one_offset_per_character()
    {
        foreach (var source in new[] { "![alt](x.png)", "![](x.png)", "`a` **b** [[c]] ~~d~~ <https://e>" })
        {
            Assert.All(InlineMarkdown.Parse(source), run => Assert.Equal(run.Text.Length, run.SourceOffsets.Length));
        }
    }
}
