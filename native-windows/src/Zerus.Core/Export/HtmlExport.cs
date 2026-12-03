using System.Globalization;
using System.Text;

namespace Zerus.Core.Export;

/// <summary>Port of <c>NativeHTMLExport</c>: the same markup and styles, so
/// a Windows export opens like one from the Mac. The print variant adds page
/// rules and renders links as plain underlined text.</summary>
internal static class HtmlExport
{
    private const string Styles =
        ":root{color-scheme:light}*{box-sizing:border-box}body{max-width:800px;margin:0 auto;padding:48px 28px 72px;color:#252321;background:#fff;font:16px/1.65 -apple-system,BlinkMacSystemFont,\"Segoe UI\",Arial,sans-serif;overflow-wrap:anywhere}h1,h2,h3,h4,h5,h6{line-height:1.22;break-after:avoid;margin:1.5em 0 .6em}h1{font-size:2.1em}h2{font-size:1.6em}a{color:#9a4526}u{white-space:pre-wrap}img{display:block;max-width:100%;height:auto;margin:1em 0}blockquote{margin:1em 0;padding:0 1em;border-left:3px solid #bd6945;color:#555}code{font-family:ui-monospace,Consolas,monospace;background:#f4f1ef;padding:.1em .25em}pre{white-space:pre-wrap;overflow-wrap:anywhere;background:#f4f1ef;padding:1em;border-radius:8px}pre code{padding:0}table{width:100%;border-collapse:collapse;margin:1.2em 0}th,td{border:1px solid #ddd7d2;padding:.5em .65em;vertical-align:top;overflow-wrap:anywhere}th{background:#f6f3f1;text-align:left}.properties{font-size:.88em}.properties th{width:28%}.missing-image{color:#777;font-style:italic}li>p{margin:.3em 0}hr{border:0;border-top:1px solid #ddd;margin:2em 0}@media print{body{max-width:none;padding:0}thead{display:table-header-group}}";

    private const string PrintStyles =
        "@page{margin:18mm 16mm}html{-webkit-print-color-adjust:exact;print-color-adjust:exact}body{max-width:none;padding:0;font-size:11pt}.link{color:#9a4526;text-decoration:underline}h1,h2,h3,h4,h5,h6{break-after:avoid;page-break-after:avoid;break-inside:avoid}img,tr,.properties{break-inside:avoid;page-break-inside:avoid}p,li,blockquote{orphans:3;widows:3}thead{display:table-header-group}";

    public static string Render(ExportDocument document, bool print = false)
    {
        var properties = document.Properties.Count == 0
            ? string.Empty
            : "<table class=\"properties\" aria-label=\"Note properties\">" + string.Concat(document.Properties.Select(property => "<tr><th>" + E(property.Name) + "</th><td>" + E(property.Value) + "</td></tr>")) + "</table>";
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html>\n<html lang=\"en\"><head><meta charset=\"utf-8\" /><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\" />")
            .Append("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'\" />")
            .Append("<title>").Append(E(document.Title)).Append("</title><style>\n").Append(Styles);
        if (print) html.Append(PrintStyles);
        html.Append("\n</style></head><body>").Append(properties).Append(Blocks(document, document.Blocks, print)).Append("</body></html>");
        return html.ToString();
    }

    /// <summary>The body markup alone (the clipboard's HTML: ClipboardExport).</summary>
    public static string Fragment(ExportDocument document) => Blocks(document, document.Blocks, print: false);

    private static string E(string value) => NoteExport.Escape(value);

    private static string Inline(ExportDocument document, IEnumerable<ExportRun> runs, bool print) => string.Concat(runs.Select(run =>
    {
        if (run.Image is { } key)
        {
            if (!document.Images.TryGetValue(key, out var image)) return "<span class=\"missing-image\">[" + E(run.Text) + "]</span>";
            var (width, height) = run.ImageSize(image);
            var factor = Math.Min(1, 720 / Math.Max(1, width));
            var w = Math.Max(1, (int)(width * factor));
            var h = Math.Max(1, (int)(height * factor));
            var size = string.Create(CultureInfo.InvariantCulture, $" width=\"{w}\" height=\"{h}\" style=\"width:{w}px;height:{h}px;max-width:100%\" />");
            return "<img src=\"data:" + image.MediaType + ";base64," + Convert.ToBase64String(image.Bytes) + "\" alt=\"" + E(run.Text) + "\""
                + (run.ImageTitle is { } title ? " title=\"" + E(title) + "\"" : string.Empty) + size;
        }
        var value = E(run.Text).Replace("\n", "<br />", StringComparison.Ordinal);
        if (run.Style.HasFlag(ExportStyle.Code)) value = "<code>" + value + "</code>";
        if (run.Style.HasFlag(ExportStyle.Bold)) value = "<strong>" + value + "</strong>";
        if (run.Style.HasFlag(ExportStyle.Italic)) value = "<em>" + value + "</em>";
        if (run.Style.HasFlag(ExportStyle.Strike)) value = "<s>" + value + "</s>";
        if (run.Style.HasFlag(ExportStyle.Underline)) value = "<u>" + value + "</u>";
        if (run.Link is { } link) value = print ? "<span class=\"link\">" + value + "</span>" : "<a href=\"" + E(link) + "\" rel=\"noreferrer\">" + value + "</a>";
        return value;
    }));

    private static string Blocks(ExportDocument document, IEnumerable<ExportBlock> blocks, bool print) => string.Join("\n", blocks.Select(block => block switch
    {
        ExportParagraph paragraph => Tag(paragraph.Heading > 0 ? "h" + Math.Min(6, paragraph.Heading).ToString(CultureInfo.InvariantCulture) : "p", Inline(document, paragraph.Runs, print)),
        ExportQuote quote => "<blockquote>" + Blocks(document, quote.Children, print) + "</blockquote>",
        ExportList list => List(document, list, print),
        ExportCode code => "<pre><code" + (code.Language is { } language ? " data-language=\"" + E(language) + "\"" : string.Empty) + ">" + E(code.Text) + "</code></pre>",
        ExportTable table => Table(document, table, print),
        ExportRule => "<hr />",
        _ => string.Empty,
    }));

    private static string Tag(string name, string content) => "<" + name + ">" + content + "</" + name + ">";

    private static string List(ExportDocument document, ExportList list, bool print)
    {
        var tag = list.Start is null ? "ul" : "ol";
        var start = list.Start is { } number ? string.Create(CultureInfo.InvariantCulture, $" start=\"{number}\"") : string.Empty;
        return "<" + tag + start + ">" + string.Concat(list.Items.Select(item => "<li>"
            + (item.Checked switch
            {
                true => "<span aria-label=\"Completed\">☑ </span>",
                false => "<span aria-label=\"Not completed\">☐ </span>",
                null => string.Empty,
            })
            + Blocks(document, item.Blocks, print) + "</li>")) + "</" + tag + ">";
    }

    private static string Table(ExportDocument document, ExportTable table, bool print)
    {
        string Row(IReadOnlyList<IReadOnlyList<ExportRun>> cells, bool header) => "<tr>" + string.Concat(cells.Select((runs, column) =>
        {
            var tag = header ? "th" : "td";
            var align = column < table.Alignments.Count ? table.Alignments[column] : "left";
            return "<" + tag + " style=\"text-align:" + align + "\">" + Inline(document, runs, print) + "</" + tag + ">";
        })) + "</tr>";
        if (!print || table.Rows.Count == 0)
        {
            return "<table>" + string.Concat(table.Rows.Select((cells, row) => Row(cells, row == 0))) + "</table>";
        }
        // Printed pages repeat the header row above each continuation.
        return "<table><thead>" + Row(table.Rows[0], true) + "</thead><tbody>" + string.Concat(table.Rows.Skip(1).Select(cells => Row(cells, false))) + "</tbody></table>";
    }
}
