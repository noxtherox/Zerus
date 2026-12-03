using System.Globalization;
using System.Text;

namespace Zerus.Core.Export;

/// <summary>
/// Rich text for the clipboard (MacClipboard <c>item(_:rich:)</c> writes RTF
/// and RTFD of the copied text): headings, emphasis, links, lists, quotes,
/// code, tables, rules, and local PNG/JPEG images embedded as pictures, so a
/// paste into Word or Mail keeps the formatting. Other image types keep
/// their caption.
/// </summary>
internal static class RtfExport
{
    private const int Twips = 15;

    public static string Render(ExportDocument document)
    {
        var rtf = new StringBuilder();
        rtf.Append(@"{\rtf1\ansi\ansicpg1252\deff0\uc1{\fonttbl{\f0\fswiss Segoe UI;}{\f1\fmodern Consolas;}}")
            .Append(@"{\colortbl;\red154\green69\blue38;\red85\green85\blue85;\red221\green215\blue210;}")
            .Append(@"\f0\fs22 ");
        Blocks(rtf, document, document.Blocks, 0, quote: false);
        rtf.Append('}');
        return rtf.ToString();
    }

    private static void Blocks(StringBuilder rtf, ExportDocument document, IEnumerable<ExportBlock> blocks, int indent, bool quote)
    {
        foreach (var block in blocks) Block(rtf, document, block, indent, quote, prefix: null);
    }

    private static void Block(StringBuilder rtf, ExportDocument document, ExportBlock block, int indent, bool quote, string? prefix)
    {
        var colour = quote ? @"\cf2" : string.Empty;
        switch (block)
        {
            case ExportParagraph paragraph:
            {
                var size = paragraph.Heading switch { 1 => 42, 2 => 32, 3 => 28, 4 => 24, > 4 => 22, _ => 22 };
                rtf.Append(@"{\pard\sa120").Append(Indent(indent, prefix is not null)).Append(colour)
                    .Append(@"\fs").Append(size.ToString(CultureInfo.InvariantCulture)).Append(paragraph.Heading > 0 ? @"\b\sb240 " : " ");
                if (prefix is not null) Text(rtf, prefix + "\t");
                Runs(rtf, document, paragraph.Runs);
                rtf.Append(@"\par}");
                break;
            }
            case ExportQuote nested:
                Blocks(rtf, document, nested.Children, indent + 360, quote: true);
                break;
            case ExportList list:
                var number = list.Start ?? 1;
                foreach (var item in list.Items)
                {
                    var marker = item.Checked switch
                    {
                        true => "☑",
                        false => "☐",
                        null => list.Start is null ? "•" : number.ToString(CultureInfo.InvariantCulture) + ".",
                    };
                    number++;
                    var first = true;
                    foreach (var child in item.Blocks)
                    {
                        if (first && child is ExportParagraph)
                        {
                            Block(rtf, document, child, indent + 360, quote, marker);
                        }
                        else
                        {
                            if (first) Block(rtf, document, new ExportParagraph([]), indent + 360, quote, marker);
                            Block(rtf, document, child, indent + 360, quote, prefix: null);
                        }
                        first = false;
                    }
                    if (first) Block(rtf, document, new ExportParagraph([]), indent + 360, quote, marker);
                }
                break;
            case ExportCode code:
                rtf.Append(@"{\pard\sa120").Append(Indent(indent, false)).Append(@"\f1\fs20 ");
                var lines = code.Text.TrimEnd('\n').Split('\n');
                for (var index = 0; index < lines.Length; index++)
                {
                    if (index > 0) rtf.Append(@"\line ");
                    Text(rtf, lines[index]);
                }
                rtf.Append(@"\par}");
                break;
            case ExportTable table:
                Table(rtf, document, table, indent);
                break;
            case ExportRule:
                rtf.Append(@"{\pard\sa120").Append(Indent(indent, false)).Append(@"\brdrb\brdrs\brdrw10\brdrcf3\brsp20 \par}");
                break;
        }
    }

    private static string Indent(int indent, bool hanging) => indent == 0 && !hanging
        ? string.Empty
        : string.Create(CultureInfo.InvariantCulture, $@"\li{indent}{(hanging ? @"\fi-360\tx" + indent : string.Empty)}");

    private static void Table(StringBuilder rtf, ExportDocument document, ExportTable table, int indent)
    {
        var columns = table.Rows.Count == 0 ? 0 : table.Rows.Max(row => row.Count);
        if (columns == 0) return;
        var width = Math.Max(720, (9360 - indent) / columns);
        for (var row = 0; row < table.Rows.Count; row++)
        {
            rtf.Append(@"\trowd\trgaph108").Append(string.Create(CultureInfo.InvariantCulture, $@"\trleft{indent}"));
            for (var column = 0; column < columns; column++)
            {
                rtf.Append(@"\clbrdrt\brdrs\brdrw10\brdrcf3\clbrdrl\brdrs\brdrw10\brdrcf3\clbrdrb\brdrs\brdrw10\brdrcf3\clbrdrr\brdrs\brdrw10\brdrcf3")
                    .Append(string.Create(CultureInfo.InvariantCulture, $@"\cellx{indent + width * (column + 1)}"));
            }
            for (var column = 0; column < columns; column++)
            {
                var align = column < table.Alignments.Count ? table.Alignments[column] switch { "center" => @"\qc", "right" => @"\qr", _ => @"\ql" } : @"\ql";
                rtf.Append(@"\pard\intbl").Append(align).Append(row == 0 ? @"{\b " : "{ ");
                if (column < table.Rows[row].Count) Runs(rtf, document, table.Rows[row][column]);
                rtf.Append(@"}\cell");
            }
            rtf.Append(@"\row");
        }
        rtf.Append(@"\pard\sa120\par");
    }

    private static void Runs(StringBuilder rtf, ExportDocument document, IEnumerable<ExportRun> runs)
    {
        foreach (var run in runs)
        {
            if (run.Image is { } key)
            {
                if (document.Images.TryGetValue(key, out var image) && Picture(run, image) is { } picture) rtf.Append(picture);
                else Text(rtf, "[" + run.Text + "]");
                continue;
            }
            var styles = new StringBuilder();
            if (run.Style.HasFlag(ExportStyle.Bold)) styles.Append(@"\b");
            if (run.Style.HasFlag(ExportStyle.Italic)) styles.Append(@"\i");
            if (run.Style.HasFlag(ExportStyle.Underline)) styles.Append(@"\ul");
            if (run.Style.HasFlag(ExportStyle.Strike)) styles.Append(@"\strike");
            if (run.Style.HasFlag(ExportStyle.Code)) styles.Append(@"\f1\fs20");
            if (run.Link is { } link)
            {
                rtf.Append(@"{\field{\*\fldinst{HYPERLINK """);
                Text(rtf, link.Replace("\"", "%22", StringComparison.Ordinal));
                rtf.Append(@"""}}{\fldrslt{\ul\cf1").Append(styles).Append(' ');
                Text(rtf, run.Text);
                rtf.Append("}}}");
                continue;
            }
            rtf.Append('{').Append(styles).Append(' ');
            Text(rtf, run.Text);
            rtf.Append('}');
        }
    }

    private static string? Picture(ExportRun run, ExportImage image)
    {
        var kind = image.MediaType switch { "image/png" => @"\pngblip", "image/jpeg" => @"\jpegblip", _ => null };
        if (kind is null) return null;
        var (width, height) = run.ImageSize(image);
        var factor = Math.Min(1, 720 / Math.Max(1, width));
        var w = Math.Max(1, (int)(width * factor));
        var h = Math.Max(1, (int)(height * factor));
        var picture = new StringBuilder(image.Bytes.Length * 2 + 128);
        picture.Append(@"{\pict").Append(kind).Append(string.Create(CultureInfo.InvariantCulture,
            $@"\picw{(int)image.Width}\pich{(int)image.Height}\picwgoal{w * Twips}\pichgoal{h * Twips} "));
        picture.Append(Convert.ToHexString(image.Bytes)).Append('}');
        return picture.ToString();
    }

    /// <summary>Escaped text: RTF control characters, line breaks, and
    /// non-ASCII as \u escapes (each UTF-16 unit, with a ? fallback).</summary>
    private static void Text(StringBuilder rtf, string text)
    {
        foreach (var c in text)
        {
            switch (c)
            {
                case '\\': rtf.Append(@"\\"); break;
                case '{': rtf.Append(@"\{"); break;
                case '}': rtf.Append(@"\}"); break;
                case '\n': rtf.Append(@"\line "); break;
                case '\r': break;
                case '\t': rtf.Append(@"\tab "); break;
                case < ' ': break;
                case > '~':
                    rtf.Append(@"\u").Append(((short)c).ToString(CultureInfo.InvariantCulture)).Append('?');
                    break;
                default: rtf.Append(c); break;
            }
        }
    }
}
