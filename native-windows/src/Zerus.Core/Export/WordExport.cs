using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Zerus.Core.Export;

/// <summary>Port of <c>NativeWordExport</c>: standard, editable OOXML written
/// directly. No Office installation or document library is involved.</summary>
internal sealed class WordExport
{
    private const string Ns = "http://schemas.openxmlformats.org/";
    private const string Header = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>";

    private readonly ExportDocument _document;
    private readonly List<(string Id, string Kind, string Target, bool External)> _relationships = [];
    private readonly List<(string Name, byte[] Bytes)> _media = [];
    private readonly Dictionary<string, string> _imageIds = new(StringComparer.Ordinal);
    private readonly List<(int Id, int? Start)> _numbering = [];
    private readonly List<string> _warnings = [];
    private int _drawingId;

    private WordExport(ExportDocument document) => _document = document;

    public static byte[] Render(ExportDocument document, out List<string> warnings)
    {
        var writer = new WordExport(document);
        var bytes = writer.Render();
        warnings = writer._warnings;
        return bytes;
    }

    private static string E(string value) => NoteExport.Escape(value);

    private static string I(long value) => value.ToString(CultureInfo.InvariantCulture);

    private string Relationship(string kind, string target, bool external = false)
    {
        var id = "rId" + I(_relationships.Count + 3);
        _relationships.Add((id, kind, target, external));
        return id;
    }

    private string Inline(IEnumerable<ExportRun> runs, double imageWidth = 600)
    {
        var output = new StringBuilder();
        foreach (var run in runs)
        {
            if (run.Image is { } reference && _document.Images.TryGetValue(reference, out var image))
            {
                if (image.Extension == "webp")
                {
                    // Word versions before Microsoft 365 cannot open WebP pictures.
                    _warnings.Add($"Could not include image ‘{NoteExport.Prefix(reference, 120)}’ in the Word document; its label is kept.");
                }
                else
                {
                    if (!_imageIds.TryGetValue(reference, out var binding))
                    {
                        var name = "image" + I(_media.Count + 1) + "." + image.Extension;
                        binding = Relationship("image", "media/" + name);
                        _media.Add(("word/media/" + name, image.Bytes));
                        _imageIds[reference] = binding;
                    }
                    _drawingId++;
                    var (width, height) = run.ImageSize(image);
                    var factor = Math.Min(1, Math.Min(imageWidth / Math.Max(1, width), 750 / Math.Max(1, height)));
                    var cx = I((long)(width * factor * 9144));
                    var cy = I((long)(height * factor * 9144));
                    var id = I(_drawingId);
                    output.Append("<w:r><w:drawing><wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\"><wp:extent cx=\"").Append(cx).Append("\" cy=\"").Append(cy)
                        .Append("\"/><wp:docPr id=\"").Append(id).Append("\" name=\"Image ").Append(id).Append("\" descr=\"").Append(E(run.Text))
                        .Append("\"/><a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:pic><pic:nvPicPr><pic:cNvPr id=\"").Append(id)
                        .Append("\" name=\"Image ").Append(id).Append("\"/><pic:cNvPicPr/></pic:nvPicPr><pic:blipFill><a:blip r:embed=\"").Append(binding)
                        .Append("\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill><pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"").Append(cx).Append("\" cy=\"").Append(cy)
                        .Append("\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r>");
                    continue;
                }
            }
            var text = run.Image is not null ? "[" + run.Text + "]" : run.Text;
            var family = run.Style.HasFlag(ExportStyle.Code) ? "Courier New" : "Arial";
            var properties = new StringBuilder("<w:rFonts w:ascii=\"" + family + "\" w:hAnsi=\"" + family + "\"/>");
            if (run.Style.HasFlag(ExportStyle.Bold)) properties.Append("<w:b/>");
            if (run.Style.HasFlag(ExportStyle.Italic)) properties.Append("<w:i/>");
            if (run.Style.HasFlag(ExportStyle.Strike)) properties.Append("<w:strike/>");
            if (run.Style.HasFlag(ExportStyle.Underline) || run.Link is not null) properties.Append("<w:u w:val=\"single\"/>");
            if (run.Link is not null) properties.Append("<w:color w:val=\"9A4526\"/>");
            if (run.Style.HasFlag(ExportStyle.Code)) properties.Append("<w:shd w:fill=\"F4F1EF\"/>");
            var pieces = string.Concat(text.Split('\n').Select((line, index) =>
                (index > 0 ? "<w:br/>" : string.Empty) + string.Concat(line.Split('\t').Select((segment, column) =>
                    (column > 0 ? "<w:tab/>" : string.Empty) + "<w:t xml:space=\"preserve\">" + E(segment) + "</w:t>"))));
            var value = "<w:r><w:rPr>" + properties + "</w:rPr>" + pieces + "</w:r>";
            if (run.Link is { } link)
            {
                output.Append("<w:hyperlink r:id=\"").Append(Relationship("hyperlink", link, external: true)).Append("\">").Append(value).Append("</w:hyperlink>");
            }
            else
            {
                output.Append(value);
            }
        }
        return output.ToString();
    }

    private string Paragraph(IEnumerable<ExportRun> runs, int heading = 0, int indent = 0, int? number = null, bool code = false, string? align = null, double imageWidth = 600)
    {
        var properties = new StringBuilder();
        if (heading > 0) properties.Append("<w:pStyle w:val=\"Heading").Append(I(Math.Min(6, heading))).Append("\"/><w:keepNext/>");
        if (number is { } num) properties.Append("<w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"").Append(I(num)).Append("\"/></w:numPr>");
        if (code) properties.Append("<w:shd w:fill=\"F4F1EF\"/>");
        properties.Append("<w:spacing w:after=\"160\" w:line=\"280\" w:lineRule=\"auto\"/>");
        if (indent > 0) properties.Append("<w:ind w:left=\"").Append(I(indent * 360)).Append("\"/>");
        if (align is not null) properties.Append("<w:jc w:val=\"").Append(align).Append("\"/>");
        return "<w:p><w:pPr>" + properties + "</w:pPr>" + Inline(runs, imageWidth) + "</w:p>";
    }

    private string Blocks(IEnumerable<ExportBlock> values, int indent = 0, bool propertyTable = false)
    {
        var result = new StringBuilder();
        foreach (var value in values)
        {
            switch (value)
            {
                case ExportParagraph paragraph:
                    result.Append(Paragraph(paragraph.Runs, paragraph.Heading, indent));
                    break;
                case ExportQuote quote:
                    result.Append(Blocks(quote.Children, indent + 1));
                    break;
                case ExportCode code:
                    result.Append(Paragraph([new ExportRun(code.Text, ExportStyle.Code)], indent: indent, code: true));
                    break;
                case ExportRule:
                    result.Append("<w:p><w:pPr><w:pBdr><w:bottom w:val=\"single\" w:sz=\"4\" w:color=\"DDD7D2\"/></w:pBdr></w:pPr></w:p>");
                    break;
                case ExportList list:
                    var number = _numbering.Count + 1;
                    _numbering.Add((number, list.Start));
                    foreach (var item in list.Items)
                    {
                        var first = true;
                        foreach (var block in item.Blocks)
                        {
                            if (block is ExportParagraph lead && first)
                            {
                                IEnumerable<ExportRun> prefix = item.Checked is { } done ? [new ExportRun(done ? "☑ " : "☐ ")] : [];
                                result.Append(Paragraph(prefix.Concat(lead.Runs), lead.Heading, indent + 1, item.Checked is null ? number : null));
                                first = false;
                            }
                            else
                            {
                                result.Append(Blocks([block], indent + 1));
                            }
                        }
                        if (first)
                        {
                            var mark = item.Checked is { } done ? (done ? "☑" : "☐") : string.Empty;
                            result.Append(Paragraph([new ExportRun(mark)], indent: indent + 1, number: item.Checked is null ? number : null));
                        }
                    }
                    break;
                case ExportTable table:
                    var columns = Math.Max(1, table.Rows.Count == 0 ? 1 : table.Rows.Max(row => row.Count));
                    var cellWidth = Math.Max(1, 9360 / columns);
                    result.Append("<w:tbl><w:tblPr><w:tblW w:w=\"9360\" w:type=\"dxa\"/><w:tblBorders>");
                    foreach (var side in (string[])["top", "left", "bottom", "right", "insideH", "insideV"])
                    {
                        result.Append("<w:").Append(side).Append(" w:val=\"single\" w:sz=\"4\" w:color=\"DDD7D2\"/>");
                    }
                    result.Append("</w:tblBorders><w:tblLayout w:type=\"fixed\"/></w:tblPr><w:tblGrid>");
                    for (var column = 0; column < columns; column++) result.Append("<w:gridCol w:w=\"").Append(I(cellWidth)).Append("\"/>");
                    result.Append("</w:tblGrid>");
                    for (var row = 0; row < table.Rows.Count; row++)
                    {
                        var cells = table.Rows[row];
                        var isHeader = row == 0 && !propertyTable;
                        result.Append("<w:tr>").Append(isHeader ? "<w:trPr><w:tblHeader/></w:trPr>" : string.Empty);
                        for (var column = 0; column < columns; column++)
                        {
                            var runs = column < cells.Count ? cells[column] : [];
                            result.Append("<w:tc><w:tcPr><w:tcW w:w=\"").Append(I(cellWidth)).Append("\" w:type=\"dxa\"/>").Append(isHeader ? "<w:shd w:fill=\"F6F3F1\"/>" : string.Empty).Append("</w:tcPr>")
                                .Append(Paragraph(runs.Select(run => isHeader ? run with { Style = run.Style | ExportStyle.Bold } : run),
                                    align: column < table.Alignments.Count ? table.Alignments[column] : "left", imageWidth: Math.Max(10, cellWidth / 15.0 - 12)))
                                .Append("</w:tc>");
                        }
                        result.Append("</w:tr>");
                    }
                    result.Append("</w:tbl>").Append(Paragraph([]));
                    break;
            }
        }
        return result.ToString();
    }

    private byte[] Render()
    {
        var body = new StringBuilder();
        if (_document.Properties.Count > 0)
        {
            var rows = _document.Properties.Select(property => (IReadOnlyList<IReadOnlyList<ExportRun>>)[[new ExportRun(property.Name, ExportStyle.Bold)], [new ExportRun(property.Value)]]).ToList();
            body.Append(Blocks([new ExportTable(rows, ["left", "left"])], propertyTable: true));
        }
        body.Append(Blocks(_document.Blocks));
        var xml = Header + "<w:document xmlns:w=\"" + Ns + "wordprocessingml/2006/main\" xmlns:r=\"" + Ns + "officeDocument/2006/relationships\" xmlns:wp=\"" + Ns
            + "drawingml/2006/wordprocessingDrawing\" xmlns:a=\"" + Ns + "drawingml/2006/main\" xmlns:pic=\"" + Ns + "drawingml/2006/picture\"><w:body>" + body
            + "<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"1080\" w:right=\"1080\" w:bottom=\"1080\" w:left=\"1080\"/></w:sectPr></w:body></w:document>";
        var types = new StringBuilder("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>");
        foreach (var image in _document.Images.Values.Where(image => image.Extension != "webp").DistinctBy(image => image.Extension).OrderBy(image => image.Extension, StringComparer.Ordinal))
        {
            types.Append("<Default Extension=\"").Append(image.Extension).Append("\" ContentType=\"").Append(image.MediaType).Append("\"/>");
        }
        foreach (var (part, kind) in (ReadOnlySpan<(string, string)>)[("document", "document.main"), ("styles", "styles"), ("numbering", "numbering")])
        {
            types.Append("<Override PartName=\"/word/").Append(part).Append(".xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.").Append(kind).Append("+xml\"/>");
        }
        types.Append("<Override PartName=\"/docProps/core.xml\" ContentType=\"application/vnd.openxmlformats-package.core-properties+xml\"/>");
        var relationships = string.Concat(_relationships.Select(relationship => "<Relationship Id=\"" + relationship.Id + "\" Type=\"" + Ns + "officeDocument/2006/relationships/" + relationship.Kind
            + "\" Target=\"" + E(relationship.Target) + "\"" + (relationship.External ? " TargetMode=\"External\"" : string.Empty) + "/>"));
        var documentRelationships = "<Relationships xmlns=\"" + Ns + "package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"" + Ns + "officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/><Relationship Id=\"rId2\" Type=\""
            + Ns + "officeDocument/2006/relationships/numbering\" Target=\"numbering.xml\"/>" + relationships + "</Relationships>";
        var definitions = string.Concat(_numbering.Select(entry => "<w:abstractNum w:abstractNumId=\"" + I(entry.Id) + "\"><w:multiLevelType w:val=\"singleLevel\"/><w:lvl w:ilvl=\"0\"><w:start w:val=\""
            + I(entry.Start ?? 1) + "\"/><w:numFmt w:val=\"" + (entry.Start is null ? "bullet" : "decimal") + "\"/><w:lvlText w:val=\"" + (entry.Start is null ? "•" : "%1.")
            + "\"/><w:lvlJc w:val=\"left\"/><w:pPr><w:tabs><w:tab w:val=\"num\" w:pos=\"360\"/></w:tabs><w:ind w:left=\"360\" w:hanging=\"240\"/></w:pPr></w:lvl></w:abstractNum>"));
        var instances = string.Concat(_numbering.Select(entry => "<w:num w:numId=\"" + I(entry.Id) + "\"><w:abstractNumId w:val=\"" + I(entry.Id) + "\"/></w:num>"));
        int[] sizes = [40, 32, 27, 24, 23, 22];
        var styles = "<w:styles xmlns:w=\"" + Ns + "wordprocessingml/2006/main\"><w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii=\"Calibri\" w:hAnsi=\"Calibri\"/><w:sz w:val=\"22\"/></w:rPr></w:rPrDefault></w:docDefaults><w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/></w:style>"
            + string.Concat(Enumerable.Range(1, 6).Select(level => "<w:style w:type=\"paragraph\" w:styleId=\"Heading" + I(level) + "\"><w:name w:val=\"heading " + I(level)
                + "\"/><w:basedOn w:val=\"Normal\"/><w:next w:val=\"Normal\"/><w:qFormat/><w:pPr><w:keepNext/><w:outlineLvl w:val=\"" + I(level - 1) + "\"/></w:pPr><w:rPr><w:b/><w:sz w:val=\""
                + I(sizes[level - 1]) + "\"/></w:rPr></w:style>"))
            + "</w:styles>";
        var entries = new List<(string Name, byte[] Bytes)>
        {
            ("[Content_Types].xml", Utf8(Header + "<Types xmlns=\"" + Ns + "package/2006/content-types\">" + types + "</Types>")),
            ("_rels/.rels", Utf8(Header + "<Relationships xmlns=\"" + Ns + "package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"" + Ns + "officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/><Relationship Id=\"rId2\" Type=\""
                + Ns + "package/2006/relationships/metadata/core-properties\" Target=\"docProps/core.xml\"/></Relationships>")),
            ("docProps/core.xml", Utf8(Header + "<cp:coreProperties xmlns:cp=\"" + Ns + "package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:title>" + E(_document.Title) + "</dc:title><dc:creator>Zerus</dc:creator></cp:coreProperties>")),
            ("word/document.xml", Utf8(xml)),
            ("word/_rels/document.xml.rels", Utf8(Header + documentRelationships)),
            ("word/styles.xml", Utf8(Header + styles)),
            ("word/numbering.xml", Utf8(Header + "<w:numbering xmlns:w=\"" + Ns + "wordprocessingml/2006/main\">" + definitions + instances + "</w:numbering>")),
        };
        entries.AddRange(_media);
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8))
        {
            foreach (var (name, bytes) in entries)
            {
                // Images are already compressed; XML parts deflate well.
                var entry = archive.CreateEntry(name, name.StartsWith("word/media/", StringComparison.Ordinal) ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var output = entry.Open();
                output.Write(bytes);
            }
        }
        return stream.ToArray();
    }

    private static byte[] Utf8(string value) => Encoding.UTF8.GetBytes(value);
}
