using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Zerus.Core.Export;

namespace Zerus.Core.Tests;

/// <summary>Note export: ports native-ios/Tests/NativeNoteExportTests.swift
/// and native-macos/Tests/MacSizedImageExportTests.swift (the HTML and Word
/// parts; PDF is printed from <see cref="NoteExport.PrintHtml"/> on Windows),
/// plus Markdown coverage of what <c>NativeExportParser</c> receives from
/// swift-markdown.</summary>
public sealed class ExportTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-export-{Guid.CreateVersion7()}");

    public ExportTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllBytes(Full(relative), bytes);
    }

    private void Write(string relative, string text) => Write(relative, Encoding.UTF8.GetBytes(text));

    // ---- helpers -----------------------------------------------------------

    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xEDB88320u : 0);
        }
        return crc ^ 0xFFFFFFFFu;
    }

    /// <summary>A real, decodable RGB PNG.</summary>
    private static byte[] Png(int width, int height, Func<int, int, (byte R, byte G, byte B)> color)
    {
        var raw = new MemoryStream();
        for (var y = 0; y < height; y++)
        {
            raw.WriteByte(0);
            for (var x = 0; x < width; x++)
            {
                var (r, g, b) = color(x, y);
                raw.WriteByte(r);
                raw.WriteByte(g);
                raw.WriteByte(b);
            }
        }
        var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(raw.ToArray());
        var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        void Chunk(string type, byte[] data)
        {
            var length = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
            output.Write(length);
            var body = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
            output.Write(body);
            var crc = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(crc, Crc(body));
            output.Write(crc);
        }
        var header = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header, width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 2;
        Chunk("IHDR", header);
        Chunk("IDAT", compressed.ToArray());
        Chunk("IEND", []);
        return output.ToArray();
    }

    /// <summary>The image used by the iOS test: 160×80, an orange block on white.</summary>
    private static byte[] Diagram() => Png(160, 80, (x, y) => x is >= 12 and < 102 && y is >= 15 and < 65 ? ((byte)255, (byte)140, (byte)0) : ((byte)255, (byte)255, (byte)255));

    /// <summary>The Mac test's 32×16 blue/orange checkerboard.</summary>
    private static byte[] Plot() => Png(32, 16, (x, y) => (x / 4 + y / 4) % 2 == 0 ? ((byte)0, (byte)0, (byte)255) : ((byte)255, (byte)128, (byte)0));

    /// <summary>Only the 24-byte header matters to the size check: the export
    /// must refuse these before anything would decode them.</summary>
    private static byte[] PngHeader(int width, int height) => [.. Png(1, 1, (_, _) => (0, 0, 0)).Take(16), .. BigEndian(width), .. BigEndian(height), .. Png(1, 1, (_, _) => (0, 0, 0)).Skip(24)];

    private static byte[] BigEndian(int value)
    {
        var bytes = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    private static XDocument Xml(string text)
    {
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
        return XDocument.Load(reader);
    }

    private static XDocument Xml(byte[] bytes) => Xml(Encoding.UTF8.GetString(bytes));

    private static IEnumerable<XElement> Nodes(XDocument document, string name) => document.Descendants().Where(element => element.Name.LocalName == name);

    private static string? Attribute(XElement element, string name) => element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == name)?.Value;

    private static Dictionary<string, byte[]> Unzip(byte[] bytes)
    {
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        foreach (var entry in archive.Entries)
        {
            using var stream = entry.Open();
            var output = new MemoryStream();
            stream.CopyTo(output);
            Assert.Equal(entry.Length, output.Length);
            entries.Add(entry.FullName, output.ToArray());
        }
        return entries;
    }

    private static int Count(string text, string value) => (text.Length - text.Replace(value, string.Empty, StringComparison.Ordinal).Length) / value.Length;

    private const string RichBody = """
        # Export record

        A **bold** and *italic* thought with ~~removed~~ text, `literal <tag>`, and [a useful link](https://example.com/report?a=1&b=2).

        [[zerus:other|Related thought]]

        3. First ordered item
        4. Second ordered item
           - Nested item

        - [x] Completed step
        - [ ] Open step

        1234567. Large starting number

        <!-- zerus-table-widths: 120,240 -->

        | Item | Quantity |
        | :--- | ---: |
        | Evidence | **Two** |
        | <strong>Native cell</strong><em>adjacent</em><s>strike</s> | Safe styles |

        > A quoted thought.

        ![Orange diagram](images/chart%20space.png)

        <img src="images/chart%20space.png" alt="Small diagram" title="Sized review" width="96" height="24" />

        ```swift
        let comparison = "<not markup>"
        ```

        ~~~text
        [[zerus:literal|Code alias]]
        ~~~

            [[zerus:indented|Indented alias]]

        <script>alert('never run')</script>

        Current unsaved draft.<!-- hidden-inline -->
        """;

    private const string RichHeader = "---\nzerus-id: export-note\nzerus-private: DO-NOT-EXPORT\nOwner: Tiago & team\nReady: true\n---\n";

    // ---- ported Apple tests ------------------------------------------------

    /// <summary>Printing a saved link whose body has blank lines (and
    /// zero-width paragraphs) after the title places the address once,
    /// after the blank lines, instead of failing.</summary>
    [Fact]
    public void Saved_link_address_follows_the_title_past_blank_lines()
    {
        const string url = "https://example.com/a?e=1";
        var body = "# CST Dashboard\n\n\n<" + url + ">\n\n​\n\n​\n";
        var result = NoteExport.WithSavedLink(body, url);
        Assert.Equal(1, result.Split(url).Length - 1);
        Assert.StartsWith("# CST Dashboard\n\n\n<" + url + ">\n\n", result, StringComparison.Ordinal);
        var html = NoteExport.PrintHtml(_root, ".zerus/links/a.md", "---\nzerus-link-url: \"" + url + "\"\n---\n" + body, includeProperties: false);
        Assert.Contains(url.Replace("&", "&amp;", StringComparison.Ordinal), html.Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Exported_files_contain_editable_structures_embedded_images_current_draft_and_only_visible_properties_without_changing_the_vault()
    {
        var original = RichHeader + "# Export record\n\nDisk baseline.\n";
        var image = Diagram();
        Write("Work/Record.md", original);
        Write("Work/images/chart space.png", image);
        var draft = RichHeader + RichBody;

        var html = NoteExport.Html(_root, "Work/Record.md", draft, includeProperties: true);
        Assert.Contains(html.Warnings, warning => warning.Contains("HTML", StringComparison.Ordinal));
        Assert.Contains(html.Warnings, warning => warning.Contains("Internal note", StringComparison.Ordinal));
        var xml = Xml(html.Content);
        var all = string.Concat(xml.DescendantNodes().OfType<XText>().Select(text => text.Value));
        Assert.Contains("Current unsaved draft.", all);
        Assert.Contains("Tiago & team", all);
        Assert.DoesNotContain("DO-NOT-EXPORT", all);
        Assert.DoesNotContain("zerus-table-widths", all);
        Assert.DoesNotContain("hidden-inline", all);
        Assert.Empty(Nodes(xml, "script"));
        Assert.Contains(Nodes(xml, "strong"), node => node.Value == "bold");
        Assert.Contains(Nodes(xml, "strong"), node => node.Value == "Native cell");
        Assert.Contains(Nodes(xml, "em"), node => node.Value == "adjacent");
        Assert.Contains(Nodes(xml, "s"), node => node.Value == "strike");
        Assert.Equal("3", Attribute(Nodes(xml, "ol").First(), "start"));
        Assert.Contains(Nodes(xml, "ol"), node => Attribute(node, "start") == "1234567");
        Assert.Equal("Orange diagram", Attribute(Nodes(xml, "img").First(), "alt"));
        var source = Attribute(Nodes(xml, "img").First(), "src")!;
        Assert.StartsWith("data:image/png;base64,", source, StringComparison.Ordinal);
        Assert.Equal(image, Convert.FromBase64String(source["data:image/png;base64,".Length..]));
        Assert.Contains(Nodes(xml, "td"), node => node.Value == "Evidence");
        Assert.Contains(Nodes(xml, "code"), node => node.Value.Contains("[[zerus:literal|Code alias]]", StringComparison.Ordinal));
        Assert.Contains(Nodes(xml, "code"), node => node.Value.Contains("[[zerus:indented|Indented alias]]", StringComparison.Ordinal));
        Assert.Contains(Nodes(xml, "code"), node => Attribute(node, "data-language") == "swift" && node.Value == "let comparison = \"<not markup>\"\n");
        Assert.Contains(Nodes(xml, "a"), node => Attribute(node, "href") == "https://example.com/report?a=1&b=2" && node.Value == "a useful link");
        Assert.Contains(Nodes(xml, "p"), node => node.Value == "Related thought");
        Assert.Contains(Nodes(xml, "code"), node => Attribute(node, "data-language") == "html" && node.Value.Contains("<script>", StringComparison.Ordinal));
        Assert.Contains(Nodes(xml, "span"), node => Attribute(node, "aria-label") == "Completed");
        Assert.Contains(Nodes(xml, "li"), node => node.Value.Contains("Nested item", StringComparison.Ordinal) && node.Parent?.Name.LocalName == "ul" && node.Parent.Parent?.Name.LocalName == "li");
        Assert.Contains(Nodes(xml, "img"), node => Attribute(node, "title") == "Sized review" && Attribute(node, "width") == "96" && Attribute(node, "height") == "24");
        Assert.Contains(Nodes(xml, "th"), node => Attribute(node, "style") == "text-align:right" && node.Value == "Quantity");

        var docx = NoteExport.Docx(_root, "Work/Record.md", draft, includeProperties: true);
        Assert.Contains(docx.Warnings, warning => warning.Contains("Internal note", StringComparison.Ordinal));
        var entries = Unzip(docx.Content);
        foreach (var part in (string[])["[Content_Types].xml", "_rels/.rels", "docProps/core.xml", "word/document.xml", "word/_rels/document.xml.rels", "word/styles.xml", "word/numbering.xml", "word/media/image1.png"])
        {
            Assert.True(entries.ContainsKey(part), part);
        }
        foreach (var (name, bytes) in entries.Where(entry => entry.Key.EndsWith(".xml", StringComparison.Ordinal) || entry.Key.EndsWith(".rels", StringComparison.Ordinal)))
        {
            _ = Xml(bytes);
        }
        var document = Xml(entries["word/document.xml"]);
        var text = string.Concat(Nodes(document, "t").Select(node => node.Value));
        Assert.Contains("Current unsaved draft.", text);
        Assert.Contains("Tiago & team", text);
        Assert.DoesNotContain("DO-NOT-EXPORT", text);
        Assert.DoesNotContain("zerus-table-widths", text);
        Assert.DoesNotContain("hidden-inline", text);
        Assert.DoesNotContain("<strong>", text);
        Assert.Contains("[[zerus:literal|Code alias]]", text);
        Assert.Contains("[[zerus:indented|Indented alias]]", text);
        Assert.Contains(Nodes(document, "pStyle"), node => Attribute(node, "val") == "Heading1");
        Assert.NotEmpty(Nodes(document, "numPr"));
        Assert.Equal(2, Nodes(document, "tbl").Count());
        Assert.Equal(2, Nodes(document, "inline").Count());
        Assert.Contains(Nodes(document, "extent"), node => Attribute(node, "cx") == "877824" && Attribute(node, "cy") == "219456");
        Assert.Contains(Nodes(document, "t"), node => node.Value.Contains('☑', StringComparison.Ordinal));
        Assert.True(Nodes(document, "b").Count() >= 2);
        foreach (var (value, style) in (ReadOnlySpan<(string, string)>)[("Native cell", "b"), ("adjacent", "i"), ("strike", "strike")])
        {
            Assert.Contains(Nodes(document, "r"), run => run.Value == value && run.Elements().First().Elements().Any(property => property.Name.LocalName == style));
        }
        var numbering = Xml(entries["word/numbering.xml"]);
        Assert.Contains(Nodes(numbering, "start"), node => Attribute(node, "val") == "3");
        Assert.Contains(Nodes(numbering, "start"), node => Attribute(node, "val") == "1234567");
        var relationships = Xml(entries["word/_rels/document.xml.rels"]);
        Assert.Contains(Nodes(relationships, "Relationship"), node => Attribute(node, "Target") == "https://example.com/report?a=1&b=2" && Attribute(node, "TargetMode") == "External");
        Assert.Equal(image, entries["word/media/image1.png"]);
        Assert.Contains("Extension=\"png\"", Encoding.UTF8.GetString(entries["[Content_Types].xml"]), StringComparison.Ordinal);

        var hidden = NoteExport.Html(_root, "Work/Record.md", draft, includeProperties: false);
        Assert.DoesNotContain("Tiago &amp; team", hidden.Content, StringComparison.Ordinal);
        Assert.Contains("Current unsaved draft.", hidden.Content, StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllText(Full("Work/Record.md")));
        Assert.Equal(image, File.ReadAllBytes(Full("Work/images/chart space.png")));
    }

    [Fact]
    public void Export_never_reads_outside_the_vault_or_fetches_remote_images()
    {
        var outside = Path.Combine(Path.GetTempPath(), $"zerus-outside-{Guid.CreateVersion7()}.png");
        File.WriteAllBytes(outside, Plot());
        try
        {
            var linked = true;
            try
            {
                File.CreateSymbolicLink(Full("escape.png"), outside);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Creating symbolic links needs Developer Mode or elevation on Windows.
                linked = false;
            }
            var content = "# Boundary / export:*? " + string.Concat(Enumerable.Repeat("🧑🏽‍💻", 40)) + "\n\n![Outside](escape.png) ![Missing](missing.png) ![Remote](https://invalid.example/no-network.png) ![Parent](../outside.png)\n\n[Unsafe](javascript:alert(1))\n";
            Write("Boundary.md", content);
            var html = NoteExport.Html(_root, "Boundary.md", content, includeProperties: true);
            var xml = Xml(html.Content);
            Assert.Empty(Nodes(xml, "img"));
            Assert.Empty(Nodes(xml, "a"));
            if (linked) Assert.Contains(html.Warnings, warning => warning.Contains("escape.png", StringComparison.Ordinal));
            Assert.Contains(html.Warnings, warning => warning.Contains("missing.png", StringComparison.Ordinal));
            Assert.Contains(html.Warnings, warning => warning.Contains("../outside.png", StringComparison.Ordinal));
            Assert.Contains(html.Warnings, warning => warning.Contains("no network", StringComparison.Ordinal));
            Assert.Contains(html.Warnings, warning => warning.Contains("local or unsupported link", StringComparison.Ordinal));
            Assert.Contains(Nodes(xml, "span"), node => Attribute(node, "class") == "missing-image" && node.Value == "[Missing]");
            Assert.DoesNotContain(outside, html.Content, StringComparison.OrdinalIgnoreCase);
            var stem = NoteExport.Stem("# Boundary / export:*? \n" + string.Concat(Enumerable.Repeat("🧑🏽‍💻", 40)));
            Assert.DoesNotContain(stem, c => "/:*?\n".Contains(c, StringComparison.Ordinal));
            Assert.False(stem.StartsWith('.'));
            Assert.True(Encoding.UTF8.GetByteCount(stem) <= 180);
            Assert.Throws<VaultException>(() => NoteExport.Html(_root, "../Elsewhere.md", content, includeProperties: false));
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Fact]
    public void Exports_embed_sized_occurrences_independently_and_keep_underlined_whitespace()
    {
        var plot = Plot();
        Write("assets/plot.png", plot);
        var evidence = string.Join("\n\n", Enumerable.Range(0, 25).Select(index => $"Paragraph-{index}-start " + string.Concat(Enumerable.Repeat("A complete paragraph stays readable around image and page boundaries. ", 8)) + $" Paragraph-{index}-end"));
        var source = "# Sized export\n\n<img src=\"assets/plot.png\" alt=\"Wide\" title=\"Review\" width=\"240\" height=\"90\" />\n\n<img src=\"assets/plot.png\" alt=\"Small\" width=\"80\" height=\"30\" />\n\n![Legacy|120](assets/plot.png)\n\nEND-SENTINEL\n\nA <u>underlined</u> phrase.\n\nWhitespace A<u>&#32;&#32;&#32;</u>B.\n\n<u>&#32;&#32;&#32;</u>\n\nWhitespace end.\n" + evidence + "\n";
        Write("Note.md", source);
        var document = NoteExport.Prepare(_root, "Note.md", source, includeProperties: false);
        Assert.Empty(document.Warnings);

        var html = NoteExport.Html(_root, "Note.md", source, includeProperties: false).Content;
        Assert.Equal(3, Count(html, "src=\"data:image/png;base64,"));
        foreach (var size in (string[])["width=\"240\" height=\"90\"", "width=\"80\" height=\"30\"", "width=\"120\" height=\"60\""]) Assert.Contains(size, html, StringComparison.Ordinal);
        Assert.Contains("<u>underlined</u>", html, StringComparison.Ordinal);
        Assert.Contains("A<u>   </u>B.", html, StringComparison.Ordinal);
        Assert.Contains("<p><u>   </u></p>", html, StringComparison.Ordinal);
        Assert.Contains("title=\"Review\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("&lt;img", html, StringComparison.Ordinal);

        var docx = Unzip(NoteExport.Docx(_root, "Note.md", source, includeProperties: false).Content);
        var xml = Encoding.UTF8.GetString(docx["word/document.xml"]);
        var underlined = xml.Split("<w:r>").FirstOrDefault(run => run.Contains(">underlined</w:t>", StringComparison.Ordinal));
        Assert.Contains("<w:u w:val=\"single\"/>", underlined, StringComparison.Ordinal);
        foreach (var size in (string[])["cx=\"2194560\" cy=\"822960\"", "cx=\"731520\" cy=\"274320\"", "cx=\"1097280\" cy=\"548640\""]) Assert.Contains(size, xml, StringComparison.Ordinal);
        Assert.Equal(3, Count(xml, "<wp:inline "));
        // One media part serves every occurrence of the same file.
        Assert.Single(docx.Keys, name => name.StartsWith("word/media/", StringComparison.Ordinal));

        var print = NoteExport.PrintHtml(_root, "Note.md", source + "\n![Unavailable](assets/missing.png)\n");
        Assert.Contains(print.Warnings, warning => warning.Contains("assets/missing.png", StringComparison.Ordinal));
        Assert.Equal(3, Count(print.Content, "src=\"data:image/png;base64,"));
        Assert.Contains("@page", print.Content, StringComparison.Ordinal);
        Assert.Contains("END-SENTINEL", print.Content, StringComparison.Ordinal);
        for (var index = 0; index < 25; index++) Assert.Equal(1, Count(print.Content, $"Paragraph-{index}-start "));
        Assert.Equal(source, File.ReadAllText(Full("Note.md")));
        Assert.Equal(plot, File.ReadAllBytes(Full("assets/plot.png")));
    }

    [Fact]
    public void Oversized_images_are_not_embedded_and_say_why()
    {
        Write("assets/plot.png", Plot());
        (string Name, int Width, int Height)[] dimensions = [("wide", 16_385, 1), ("tall", 1, 16_385), ("area", 6_401, 6_250), ("edge", 16_384, 1)];
        foreach (var (name, width, height) in dimensions) Write($"assets/{name}.png", PngHeader(width, height));
        var body = "![Ordinary](assets/plot.png)\n\n" + string.Join("\n\n", dimensions.Select(item => $"![Kept-{item.Name}](assets/{item.Name}.png)"));
        Write("Note.md", body);
        var document = NoteExport.Prepare(_root, "Note.md", body, includeProperties: false);
        Assert.True(document.Images.ContainsKey("assets/plot.png"));
        Assert.True(document.Images.ContainsKey("assets/edge.png"), "An image exactly at the side limit remains supported");
        foreach (var name in (string[])["wide", "tall", "area"])
        {
            Assert.False(document.Images.ContainsKey($"assets/{name}.png"));
            Assert.Contains(document.Warnings, warning => warning.Contains($"assets/{name}.png", StringComparison.Ordinal) && warning.Contains("40 megapixels", StringComparison.Ordinal));
        }
        var html = NoteExport.Html(_root, "Note.md", body, includeProperties: false).Content;
        Assert.Equal(2, Count(html, "src=\"data:image/png;base64,"));
        foreach (var name in (string[])["wide", "tall", "area"]) Assert.Contains($"[Kept-{name}]", html, StringComparison.Ordinal);
    }

    // ---- Windows-specific coverage ----------------------------------------

    [Fact]
    public void Markdown_structures_match_the_apple_export()
    {
        const string body = """
            Title
            =====

            Sub *title*
            -----------

            A line\
            broken, a soft
            wrap, ***both*** and __strong__ snake_case_word ~single~ <u>under</u>.

            > Quote one
            lazy continuation
            >
            > - inside

            - Parent
              1. Child one
              2. Child two

              Loose paragraph
            * Other marker list

            ---

            Visit https://example.org/path. or www.example.com, <https://auto.example> and [ref][r] and [Note](zerus-note://open?target=x) and [[Plain wiki]].

            [r]: https://ref.example "Ref title"

            | A | B | C |
            |:-:|---|--:|
            | `x \| y` | [[t\|Label]] |
            """;
        Write("Doc.md", body);
        var document = NoteExport.Prepare(_root, "Doc.md", body, includeProperties: false);
        var html = NoteExport.Html(_root, "Doc.md", body, includeProperties: false);
        var xml = Xml(html.Content);
        Assert.Equal("Title", Nodes(xml, "h1").Single().Value);
        Assert.Equal("Sub title", Nodes(xml, "h2").Single().Value);
        Assert.Contains(Nodes(xml, "em"), node => node.Value == "title" && node.Parent?.Name.LocalName == "h2");
        Assert.Contains("A line<br />broken, a soft wrap, <em><strong>both</strong></em> and <strong>strong</strong> snake_case_word <s>single</s> <u>under</u>.", html.Content, StringComparison.Ordinal);
        var quote = Nodes(xml, "blockquote").Single();
        Assert.Equal("Quote one lazy continuation", quote.Elements().First().Value);
        Assert.Contains(quote.Descendants(), node => node.Name.LocalName == "ul");
        var parent = Nodes(xml, "ul").First(list => list.Parent?.Name.LocalName == "body");
        Assert.Equal("1", Attribute(parent.Descendants().First(node => node.Name.LocalName == "ol"), "start"));
        Assert.Equal(2, parent.Descendants().Count(node => node.Name.LocalName == "li" && node.Parent?.Name.LocalName == "ol"));
        Assert.Contains(parent.Descendants(), node => node.Name.LocalName == "p" && node.Value == "Loose paragraph");
        Assert.Equal(2, Nodes(xml, "ul").Count(list => list.Parent?.Name.LocalName == "body"));
        Assert.Single(Nodes(xml, "hr"));
        var hrefs = Nodes(xml, "a").Select(node => (Attribute(node, "href"), node.Value)).ToList();
        Assert.Contains(("https://example.org/path", "https://example.org/path"), hrefs);
        Assert.Contains(("http://www.example.com", "www.example.com"), hrefs);
        Assert.Contains(("https://auto.example", "https://auto.example"), hrefs);
        Assert.Contains(("https://ref.example", "ref"), hrefs);
        Assert.DoesNotContain(hrefs, link => link.Item1!.StartsWith("zerus", StringComparison.Ordinal));
        Assert.Contains("and Note and Plain wiki.", string.Concat(Nodes(xml, "p").Select(node => node.Value)), StringComparison.Ordinal);
        Assert.Contains(html.Warnings, warning => warning.Contains("Internal note links", StringComparison.Ordinal));
        Assert.DoesNotContain("[r]:", html.Content, StringComparison.Ordinal);
        var table = document.Blocks.OfType<ExportTable>().Single();
        Assert.Equal(["center", "left", "right"], table.Alignments);
        Assert.Equal("x | y", table.Rows[1][0].Single().Text);
        Assert.Equal(ExportStyle.Code, table.Rows[1][0].Single().Style);
        Assert.Equal("Label", table.Rows[1][1].Single().Text);
        Assert.Empty(table.Rows[1][2]);
    }

    [Fact]
    public void Properties_saved_links_and_file_hubs_follow_the_apple_export()
    {
        var content = "---\nzerus-id: n1\nzerus-link-id: link-1\nzerus-link-url: https://Example.com\nTags:\n  - alpha\n  - \"zerus:abc|Related note\"\nDup: 1\nDup: 2\n---\n# Saved page\n\nMy notes.\n";
        Write("Saved.md", content);
        var document = NoteExport.Prepare(_root, "Saved.md", content, includeProperties: true);
        Assert.Equal("Saved page", document.Title);
        Assert.Contains(document.Properties, property => property is { Name: "Tags", Value: "alpha, Related note" });
        Assert.DoesNotContain(document.Properties, property => property.Name.StartsWith("zerus", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(document.Warnings, warning => warning == "Property ‘Dup’ has an unsupported value and was not included.");
        var html = NoteExport.Html(_root, "Saved.md", content, includeProperties: false).Content;
        Assert.Contains("<h1>Saved page</h1>\n<p><a href=\"https://example.com/\" rel=\"noreferrer\">https://example.com/</a></p>\n<p>My notes.</p>", html, StringComparison.Ordinal);

        var hub = "---\nzerus-id: f1\nzerus-file-id: file-1\nzerus-file-name: Report.pdf\nzerus-file-kind: vault\nzerus-file-path: .zerus/files/Report.pdf\n---\n# Report\n";
        Write(".zerus/files/Report.md", hub);
        var hubDocument = NoteExport.Prepare(_root, ".zerus/files/Report.md", hub, includeProperties: false);
        Assert.Equal("Document: Report.pdf", Assert.IsType<ExportParagraph>(hubDocument.Blocks[^1]).Runs.Single().Text);
        Assert.Contains(hubDocument.Warnings, warning => warning.Contains("linked document", StringComparison.Ordinal));
        Assert.Equal(hubDocument.Warnings.Order(StringComparer.Ordinal), hubDocument.Warnings);
    }

    [Fact]
    public void Print_html_has_page_rules_repeated_headers_and_no_links()
    {
        var body = "# Printed\n\n[Site](https://example.com) and text.\n\n| H1 | H2 |\n| --- | --- |\n| a | b |\n| c | d |\n";
        Write("Print.md", body);
        var print = NoteExport.PrintHtml(_root, "Print.md", body);
        var xml = Xml(print.Content);
        Assert.Empty(Nodes(xml, "a"));
        Assert.Contains(Nodes(xml, "span"), node => Attribute(node, "class") == "link" && node.Value == "Site");
        Assert.Single(Nodes(xml, "thead"));
        Assert.Equal(2, Nodes(xml, "tbody").Single().Elements().Count());
        Assert.Contains("@page{", print.Content, StringComparison.Ordinal);
        Assert.Contains("break-after:avoid", print.Content, StringComparison.Ordinal);
        Assert.Empty(print.Warnings);
        Assert.Contains("default-src 'none'", print.Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Jpeg_and_gif_images_keep_their_type_and_oriented_size()
    {
        // A minimal JPEG header: SOI, APP1 Exif with orientation 6 (rotated), SOF0 40×20.
        byte[] exif = [.. "Exif\0\0"u8, .. "MM\0\x2A"u8, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, 6, 0, 0, 0, 0, 0, 0];
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE1, 0, (byte)(exif.Length + 2), .. exif, 0xFF, 0xC0, 0, 11, 8, 0, 20, 0, 40, 1, 1, 0x11, 0, 0xFF, 0xD9];
        byte[] gif = [.. "GIF89a"u8, 30, 0, 10, 0, 0, 0, 0, 0x3B];
        Write("photo.jpg", jpeg);
        Write("anim.gif", gif);
        var body = "![Photo](photo.jpg)\n\n![Anim](anim.gif)\n";
        var document = NoteExport.Prepare(_root, "Note.md", body, includeProperties: false);
        Assert.Equal(("image/jpeg", 20.0, 40.0), (document.Images["photo.jpg"].MediaType, document.Images["photo.jpg"].Width, document.Images["photo.jpg"].Height));
        Assert.Equal("image/gif", document.Images["anim.gif"].MediaType);
        var html = NoteExport.Html(_root, "Note.md", body, includeProperties: false).Content;
        Assert.Contains("src=\"data:image/jpeg;base64,", html, StringComparison.Ordinal);
        Assert.Contains("width=\"20\" height=\"40\"", html, StringComparison.Ordinal);
        var entries = Unzip(NoteExport.Docx(_root, "Note.md", body, includeProperties: false).Content);
        Assert.True(entries.ContainsKey("word/media/image1.jpeg") && entries.ContainsKey("word/media/image2.gif"));
        var types = Encoding.UTF8.GetString(entries["[Content_Types].xml"]);
        Assert.Contains("Extension=\"jpeg\" ContentType=\"image/jpeg\"", types, StringComparison.Ordinal);
        Assert.Contains("Extension=\"gif\" ContentType=\"image/gif\"", types, StringComparison.Ordinal);
    }

    [Fact]
    public void Hostile_nesting_and_unmatched_markers_export_quickly_without_losing_text()
    {
        var body = new string('>', 20_000) + " deep quote\n\n" + string.Concat(Enumerable.Repeat("*a ", 20_000)) + "\n\n"
            + string.Concat(Enumerable.Repeat("![", 5_000)) + "x" + string.Concat(Enumerable.Repeat("](i.png)", 5_000)) + "\n\n"
            + string.Concat(Enumerable.Repeat("`` [[ a* ", 20_000)) + "END\n";
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var html = NoteExport.Html(_root, "Hostile.md", body, includeProperties: false).Content;
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), watch.Elapsed.ToString());
        Assert.Contains("deep quote", html, StringComparison.Ordinal);
        Assert.Contains("END", html, StringComparison.Ordinal);
        _ = Xml(html);
    }

    [Fact]
    public void Notes_over_ten_megabytes_are_refused()
    {
        var content = new string('a', 10 * 1024 * 1024 + 1);
        Assert.Throws<VaultException>(() => NoteExport.Prepare(_root, "Big.md", content, includeProperties: false));
    }
}
