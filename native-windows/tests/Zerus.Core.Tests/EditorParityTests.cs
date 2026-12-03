using System.Text;
using Zerus.Core.Editing;

namespace Zerus.Core.Tests;

public sealed class TableWidthTests
{
    [Fact]
    public void width_comments_stay_with_their_table_and_round_trip()
    {
        var note = "Intro\n\n<!-- zerus-table-widths: 120,200 -->\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\nafter\n";
        var document = BlockDocument.Parse(note);
        Assert.Equal(note, document.Serialize());
        var table = Assert.Single(document.Blocks, block => block.Kind == BlockKind.Table);
        Assert.StartsWith("<!-- zerus-table-widths", table.Text, StringComparison.Ordinal);
        var parsed = MarkdownTable.Parse(table.Text)!;
        Assert.Equal([120, 200], parsed.Widths!);
        Assert.Equal(table.Text, parsed.Markdown);
    }

    [Fact]
    public void editing_cells_keeps_the_marker_and_changing_a_width_rewrites_it()
    {
        var source = "<!-- zerus-table-widths: 120, 200 -->\r\n| a | b |\r\n|---|---|\r\n| 1 | 2 |";
        var table = MarkdownTable.Parse(source)!;
        table.Rows[1][0] = "x";
        Assert.Equal("<!-- zerus-table-widths: 120, 200 -->\r\n| a | b |\r\n| --- | --- |\r\n| x | 2 |", table.Markdown);
        table.SetWidth(1, 900);
        Assert.StartsWith("<!-- zerus-table-widths: 120,720 -->\r\n", table.Markdown, StringComparison.Ordinal);
        table.ResetWidths();
        Assert.StartsWith("| a | b |", table.Markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void invalid_or_mismatched_widths_are_ignored()
    {
        Assert.Null(MarkdownTable.WidthComment("<!-- zerus-table-widths: 50,200 -->"));
        Assert.Null(MarkdownTable.Parse("<!-- zerus-table-widths: 120 -->\n| a | b |\n|---|---|")!.Widths);
        var plain = MarkdownTable.Parse("| a | b |\n|---|---|")!;
        plain.SetWidth(0, 300);
        Assert.Equal("<!-- zerus-table-widths: 300,160 -->\n| a | b |\n| --- | --- |", plain.Markdown);
    }

    [Fact]
    public void columns_keep_their_widths_when_inserted_moved_or_removed()
    {
        var table = MarkdownTable.Parse("<!-- zerus-table-widths: 100,200 -->\n| a | b |\n|---|---|")!;
        table.InsertColumn(1);
        Assert.Equal([100, 160, 200], table.Widths!);
        table.MoveColumn(2, 0);
        Assert.Equal([200, 100, 160], table.Widths!);
        Assert.Equal(["b", "a", ""], table.Rows[0]);
        table.RemoveColumn(1);
        Assert.Equal([200, 160], table.Widths!);
    }

    [Fact]
    public void spreadsheet_paste_fills_cells_and_grows_the_table()
    {
        var table = MarkdownTable.Parse("| a | b |\n|---|---|\n| 1 | 2 |")!;
        var pasted = MarkdownTable.Spreadsheet("x\ty\tz\nu\tv\tw")!;
        Assert.True(table.PasteGrid(pasted, 1, 1));
        Assert.Equal(3, table.Rows.Count);
        Assert.Equal(4, table.Columns);
        Assert.Equal(["1", "x", "y", "z"], table.Rows[1]);
        Assert.Equal(["", "u", "v", "w"], table.Rows[2]);
        var huge = new MarkdownTable(Enumerable.Range(0, 101).Select(_ => Enumerable.Repeat("c", 100)));
        Assert.False(table.PasteGrid(huge, 0, 0));
    }
}

public sealed class CodeBlockTests
{
    [Theory]
    [InlineData("Text\n\n    code line\n      more\n\n    after blank\n\nend\n")]
    [InlineData("    first\r\n\tsecond\r\n")]
    [InlineData("# Title\n    code under heading\n")]
    public void indented_code_round_trips_and_is_one_code_block(string note)
    {
        var document = BlockDocument.Parse(note);
        Assert.Equal(note, document.Serialize());
        Assert.Contains(document.Blocks, block => block.Kind == BlockKind.Code && block.CodeIndent is not null);
    }

    [Fact]
    public void indented_lines_inside_lists_and_paragraphs_are_not_code()
    {
        var document = BlockDocument.Parse("- item\n\n    continuation\n\nPara\n    lazy\n");
        Assert.DoesNotContain(document.Blocks, block => block.Kind == BlockKind.Code);
    }

    [Fact]
    public void editing_indented_code_reindents_every_line_and_strips_four_columns()
    {
        var document = BlockDocument.Parse("Text\n\n    a\n      b\n\nend\n");
        var index = document.Blocks.ToList().FindIndex(block => block.Kind == BlockKind.Code);
        Assert.Equal("a\n  b", document.Blocks[index].Text);
        document.SetText(index, "a\n  c", out _);
        Assert.Equal("Text\n\n    a\n      c\n\nend\n", document.Serialize());
        document.SetText(index, "\nx", out _);
        Assert.Equal("Text\n\n```\n\nx\n```\n\nend\n", document.Serialize());
    }

    [Fact]
    public void code_blocks_setting_off_keeps_fences_as_text()
    {
        var document = BlockDocument.Parse("x");
        document.SetText(0, "```js", out _);
        document.CodeBlocksEnabled = false;
        document.Split(0, 5);
        Assert.DoesNotContain(document.Blocks, block => block.Kind == BlockKind.Code);
    }

    [Fact]
    public void turning_code_into_text_escapes_markdown_structure()
    {
        var document = BlockDocument.Parse("before\n\n```\n# not a heading\n- not a list\n2. nor this\n\nplain\n```\nafter\n");
        var index = document.Blocks.ToList().FindIndex(block => block.Kind == BlockKind.Code);
        Assert.NotNull(document.CodeToText(index));
        Assert.Equal("before\n\n\\# not a heading\n\\- not a list\n2\\. nor this\n\nplain\nafter\n", document.Serialize());
        Assert.DoesNotContain(document.Blocks, block => block.Kind is BlockKind.Code or BlockKind.Heading or BlockKind.Bullet or BlockKind.Ordered);
    }

    [Fact]
    public void inserting_blocks_separates_them_with_blank_lines()
    {
        var document = BlockDocument.Parse("one\n\ntwo\n");
        var target = document.InsertBlocks(0, "***");
        Assert.Equal("one\n\n***\n\ntwo\n", document.Serialize());
        Assert.Equal(BlockKind.Rule, document.Blocks[target.Block].Kind);

        var end = BlockDocument.Parse("- [ ] task\n");
        end.InsertBlocks(end.Blocks.Count - 1, "***");
        end.InsertBlocks(end.Blocks.Count - 1, "***");
        Assert.Equal("- [ ] task\n\n***\n\n***\n", end.Serialize());
        var unterminated = BlockDocument.Parse("last line");
        unterminated.InsertBlocks(0, "***");
        Assert.Equal("last line\n\n***\n", unterminated.Serialize());

        var empty = BlockDocument.Parse("# T\n\n");
        var table = empty.InsertBlocks(empty.Blocks.Count - 1, MarkdownTable.Empty().Markdown);
        Assert.Equal(BlockKind.Table, empty.Blocks[table.Block].Kind);
        Assert.Equal("# T\n\n| Column 1 | Column 2 |\n| --- | --- |\n|  |  |\n", empty.Serialize());
    }
}

public sealed class HeadingLinkTests
{
    [Theory]
    [InlineData("Hello World", "hello-world")]
    [InlineData("  Café — déjà vu!  ", "café-déjà-vu")]
    [InlineData("C# & .NET 10", "c-net-10")]
    [InlineData("snake_case-name", "snake_case-name")]
    [InlineData("!!!", "")]
    public void slugs_match_the_mac(string title, string slug) => Assert.Equal(slug, HeadingLinks.Slug(title));

    [Fact]
    public void duplicate_headings_get_numbered_anchors_and_targets_match_ids_or_titles()
    {
        var document = BlockDocument.Parse("# Plan\n\n## Steps\ntext\n## Steps\n## **Bold** title\n");
        var headings = HeadingLinks.Entries(document);
        Assert.Equal(["plan", "steps", "steps-1", "bold-title"], headings.Select(heading => heading.Id));
        Assert.Equal(4, HeadingLinks.Target("steps-1", headings)!.Block);
        Assert.Equal("Bold title", HeadingLinks.Target("bold TITLE", headings)!.Title);
        Assert.Null(HeadingLinks.Target("missing", headings));
    }

    [Fact]
    public void link_targets_split_into_note_and_heading()
    {
        Assert.Equal(("Note", "Part two"), HeadingLinks.Split("Note#Part two"));
        Assert.Equal(("Folder/Note.md", "part two"), HeadingLinks.Split("Folder/Note.md#part%20two"));
        Assert.Equal(("", "Top"), HeadingLinks.Split("#Top"));
        Assert.Equal(("Note", null), HeadingLinks.Split("Note"));
    }

    [Fact]
    public void preview_excerpts_skip_the_title_or_start_at_the_heading()
    {
        var content = "---\nzerus-id: x\n---\n# Trip\n\nIntro text\n\n## Day two\nHiking\n";
        Assert.Equal("Intro text\n\n## Day two\nHiking", HeadingLinks.Excerpt(content, "Trip", null));
        Assert.Equal("## Day two\nHiking", HeadingLinks.Excerpt(content, "Trip", "day-two"));
        Assert.Equal(3000, HeadingLinks.Excerpt(new string('a', 5000), "x", null).Length);
    }
}

public sealed class HtmlClipboardTests
{
    private static string Markdown(string html) => HtmlClipboard.Convert(html).Markdown;

    [Fact]
    public void structure_and_inline_formatting_become_markdown()
    {
        var html = "<h2>Title</h2><p>Some <b>bold</b>, <em>italic</em>, <u>under</u>, <s>gone</s> and <code>x()</code>.<br>Next line</p>"
            + "<ul><li>One</li><li>Two<ul><li>Nested</li></ul></li></ul><ol start=\"3\"><li>Three<li>Four</ol>"
            + "<blockquote><p>Quoted</p></blockquote><hr><pre><code class=\"language-js\">let a = 1;\n</code></pre>";
        Assert.Equal(
            "## Title\n\nSome **bold**, *italic*, <u>under</u>, ~~gone~~ and `x()`.\nNext line\n\n- One\n- Two\n  - Nested\n\n3. Three\n4. Four\n\n> Quoted\n\n***\n\n```js\nlet a = 1;\n```\n",
            Markdown(html));
    }

    [Fact]
    public void cf_html_fragments_links_checklists_and_escaping()
    {
        var clipboard = "Version:0.9\r\nStartHTML:0\r\nSourceURL:https://example.com/docs/page.html\r\n<html><body><!--StartFragment-->"
            + "<p><a href=\"/guide (1)\">Guide</a> &amp; *stars* <a href=\"javascript:alert(1)\">bad</a></p>"
            + "<ul><li><input type=\"checkbox\" checked> Done</li><li><input type=checkbox> Open</li></ul><script>alert(1)</script>"
            + "<!--EndFragment--></body></html>";
        Assert.Equal("[Guide](https://example.com/guide%20%281%29) & \\*stars\\* bad\n\n- [x] Done\n- [ ] Open\n", Markdown(clipboard));
    }

    [Fact]
    public void tables_convert_and_merged_cells_are_refused()
    {
        Assert.Equal("| A | B |\n| --- | ---: |\n| 1 | 2\\|3 |\n",
            Markdown("<table><tr><th>A</th><th align=right>B</th></tr><tr><td>1</td><td>2|3</td></tr></table>"));
        Assert.Throws<HtmlClipboardException>(() => Markdown("<table><tr><td colspan=2>x</td></tr></table>"));
    }

    [Fact]
    public void literal_block_markers_in_text_stay_text()
    {
        Assert.Equal("\\# not heading\n\n1\\. not list\n", Markdown("<p># not heading</p><p>1. not list</p>"));
    }

    [Fact]
    public void embedded_images_are_saved_to_assets_and_a_missing_one_refuses_the_paste()
    {
        var root = Directory.CreateTempSubdirectory("zerus-html").FullName;
        try
        {
            var png = Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3]);
            var paste = HtmlClipboard.Convert($"<p><img src=\"data:image/png;base64,{png}\" alt=\"Chart\"> and <img src=\"https://example.com/a.png\" alt=\"Remote\"></p>");
            Assert.Equal(2, paste.Images.Count);
            Assert.NotNull(paste.Images[0].Bytes);
            Assert.Equal("https://example.com/a.png", paste.Images[1].Url!.AbsoluteUri);
            // NativeHTMLClipboard: an image that can't be loaded refuses the whole paste, writing nothing.
            var refused = Assert.Throws<NoteOperationException>(() => HtmlClipboard.Fragment(paste, new Dictionary<string, byte[]>()));
            Assert.Equal(HtmlClipboard.ImageDownloadFailed, refused.Message);
            Assert.False(Directory.Exists(Path.Combine(root, "assets")));
            var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2 };
            var fetched = new Dictionary<string, byte[]> { [paste.Images[1].Reference] = jpeg };
            var markdown = HtmlClipboard.Fragment(paste, fetched).Import(root, "Note.md");
            Assert.Matches(@"^!\[Chart\]\(assets/[0-9a-f-]{36}-Chart\.png\) and !\[Remote\]\(assets/[0-9a-f-]{36}-Remote\.jpeg\)
$", markdown);
            Assert.Equal(2, Directory.GetFiles(Path.Combine(root, "assets")).Length);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

public sealed class ClipboardFragmentTests
{
    [Fact]
    public void copied_images_follow_the_markdown_into_another_vault()
    {
        var source = Directory.CreateTempSubdirectory("zerus-copy-a").FullName;
        var target = Directory.CreateTempSubdirectory("zerus-copy-b").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(source, "Notes", "pics"));
            File.WriteAllBytes(Path.Combine(source, "Notes", "pics", "a b.png"), [1, 2, 3]);
            Directory.CreateDirectory(Path.Combine(source, "assets"));
            File.WriteAllBytes(Path.Combine(source, "assets", "shared.png"), [4, 5]);
            var markdown = "![A](pics/a%20b.png) and ![S](assets/shared.png) [[Other]] [web](https://x.y/z.png)";
            var fragment = ClipboardFragment.Create(source, "Notes/Note.md", markdown);
            Assert.Equal(2, fragment.Resources.Count);
            var restored = ClipboardFragment.FromJson(fragment.ToJson())!;
            Assert.Equal(markdown, restored.Markdown);

            // Same vault, another folder: assets are reused, other files copied to assets/.
            var same = restored.Import(source, "Elsewhere/Deep/Note.md");
            Assert.Matches(@"^!\[A\]\(assets/[0-9a-f-]{36}-a%20b\.png\) and !\[S\]\(assets/shared\.png\) \[\[Other\]\] \[web\]\(https://x\.y/z\.png\)$", same);

            var other = restored.Import(target, "Note.md");
            Assert.Equal(2, Directory.GetFiles(Path.Combine(target, "assets")).Length);
            Assert.DoesNotContain("assets/shared.png", other, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(source, recursive: true);
            Directory.Delete(target, recursive: true);
        }
    }

    [Fact]
    public void invalid_fragments_are_rejected()
    {
        Assert.Null(ClipboardFragment.FromJson("{\"version\":2,\"markdown\":\"x\",\"resources\":[]}"));
        Assert.Null(ClipboardFragment.FromJson("not json"));
        Assert.Equal("x", ClipboardFragment.FromJson(Encoding.UTF8.GetString(Encoding.UTF8.GetBytes("{\"version\":1,\"markdown\":\"x\",\"resources\":[]}")))!.Markdown);
    }
}

public sealed class ImageMarkupTests
{
    [Fact]
    public void markdown_captions_titles_and_widths_parse()
    {
        var image = ImageMarkup.Parse("![Chart \\[1\\]|300](<assets/a b.png> \"Sales\")")!;
        Assert.Equal(("assets/a b.png", "Chart [1]", "Sales", (int?)300, (int?)null), (image.Reference, image.Caption, image.Title, image.Width, image.Height));
        Assert.Equal("<img src=\"assets/a b.png\" alt=\"Chart [1]\" title=\"Sales\" width=\"300\" />", image.Markdown);
        Assert.Equal("![x](<a.png>)", new ImageMarkup("a.png", "x").Markdown);
    }

    [Fact]
    public void html_images_parse_and_unknown_attributes_are_refused()
    {
        var image = ImageMarkup.Parse("<img src=\"a.png\" alt=\"A &amp; B\" width=\"120\" height='80' />")!;
        Assert.Equal(("a.png", "A & B", (int?)120, (int?)80), (image.Reference, image.Caption, image.Width, image.Height));
        Assert.Null(ImageMarkup.Parse("<img src=\"a.png\" onerror=\"x\">"));
        Assert.Null(ImageMarkup.Parse("<img src=\"a.png\" width=\"9000\">"));
        Assert.Equal((240.0, 120.0), new ImageMarkup("a", "", Width: 240).DisplaySize(1000, 500));
        Assert.NotNull(new ImageMarkup("ftp://x/y.png", "").Problem());
    }

    [Fact]
    public void html_images_display_as_images_and_literals_are_found()
    {
        var runs = InlineMarkdown.Parse("see <img src=\"a.png\" alt=\"A\" width=\"50\"> and ![B](b.png)");
        Assert.Contains(runs, run => run.Style.HasFlag(InlineStyle.Image) && run.Target == "a.png" && run.Text == "🖼 A");
        Assert.All(runs, run => Assert.Equal(run.Text.Length, run.SourceOffsets.Length));
        var closed = InlineMarkdown.Parse("<img src=\"assets/blue.png\" alt=\"Blue\" width=\"120\" />");
        Assert.Equal("assets/blue.png", Assert.Single(closed).Target);
        Assert.Equal(120, ImageMarkup.Find("<img src=\"assets/blue.png\" alt=\"Blue\" width=\"120\" />").Single().Image.Width);
        var found = ImageMarkup.Find("see <img src=\"a.png\" alt=\"A\" width=\"50\"> and ![B](b.png)");
        Assert.Equal(["a.png", "b.png"], found.Select(item => item.Image.Reference));
        Assert.Equal(4, found[0].Start);
    }
}
