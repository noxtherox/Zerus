using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Zerus.Core.Editing;

/// <summary>Clipboard HTML that can't be pasted with its structure; the
/// message says what to do instead (usually Paste and Match Style).</summary>
public sealed class HtmlClipboardException(string message) : Exception(message);

/// <summary>An image in pasted HTML: a placeholder reference in the Markdown
/// and where its bytes come from (embedded <c>data:</c> bytes or an http(s) URL).</summary>
public sealed record HtmlImage(string Reference, Uri? Url, byte[]? Bytes, string Alt);

public sealed record HtmlPaste(string Markdown, IReadOnlyList<HtmlImage> Images);

/// <summary>
/// Converts clipboard HTML (Windows CF_HTML) to Markdown, keeping headings,
/// lists, checklists, quotes, code, tables, links and inline formatting
/// (port of <c>NativeHTMLClipboard.swift</c>). The HTML is parsed as data and
/// never executed; only image sources may be fetched by the caller.
/// </summary>
public static partial class HtmlClipboard
{
    public const int SizeLimit = 10 * 1024 * 1024;

    /// <summary>CF_HTML: the fragment between the selection markers and the
    /// SourceURL used to resolve relative addresses.</summary>
    public static (string Html, Uri? Base) Fragment(string clipboard)
    {
        Uri? source = null;
        if (!clipboard.StartsWith("Version:", StringComparison.Ordinal)) return (clipboard, null);
        foreach (var line in clipboard.Split('\n'))
        {
            if (line.StartsWith("SourceURL:", StringComparison.Ordinal) && Uri.TryCreate(line[10..].Trim(), UriKind.Absolute, out var url)) source = url;
        }
        var start = clipboard.IndexOf("<!--StartFragment-->", StringComparison.Ordinal);
        var end = start < 0 ? -1 : clipboard.IndexOf("<!--EndFragment-->", start, StringComparison.Ordinal);
        if (start >= 0 && end > start) return (clipboard[(start + 20)..end], source);
        var first = clipboard.IndexOf('<', StringComparison.Ordinal);
        return (first >= 0 ? clipboard[first..] : string.Empty, source);
    }

    public static HtmlPaste Convert(string clipboard)
    {
        if (Encoding.UTF8.GetByteCount(clipboard) > SizeLimit) throw new HtmlClipboardException("Copy HTML smaller than 10 MB, or copy its images separately.");
        var (html, baseUrl) = Fragment(clipboard);
        var root = HtmlTree.Parse(html);
        var converter = new Converter(baseUrl);
        var markdown = converter.Content(root.Children, 0).Trim();
        if (markdown.Length == 0) throw new HtmlClipboardException("This HTML selection has no supported writing. Use Paste and Match Style or copy the image separately.");
        return new HtmlPaste(markdown + "\n", converter.Images);
    }

    // NativeHTMLClipboard's refusals. The Mac's "Paste plain text" is Windows'
    // Paste and Match Style, as in this file's other messages.
    public const string ImageNeedsSource = "A copied image needs access to its original app or file. Copy the image separately, or use Paste and Match Style.";
    public const string ImageUnreadable = "A copied image could not be read. Your writing is unchanged; copy the image separately or use Paste and Match Style.";
    public const string ImageDownloadFailed = "A copied image could not be downloaded. Your writing is unchanged; copy the image separately or use Paste and Match Style.";
    public const string ImageRedirected = "A copied image redirected to an unsupported address. Your note is unchanged.";
    public const string ImagesTooSlow = "The clipboard images took too long to load. Your writing is unchanged; retry or use Paste and Match Style.";
    public const string ImagesTooLarge = "The copied images exceed 50 MB. Copy a smaller selection.";

    /// <summary>The bytes left for downloading the web images
    /// (NativeHTMLImageBudget: 50 MB less the Markdown and the embedded
    /// <c>data:</c> images). Throws a <see cref="NoteOperationException"/>
    /// when an image has no readable source (a <c>file:</c> or <c>cid:</c>
    /// address, an undecodable <c>data:</c> image) or the embedded images
    /// alone exceed the limit.</summary>
    public static long DownloadBudget(HtmlPaste paste)
    {
        long budget = ClipboardFragment.Limit - Encoding.UTF8.GetByteCount(paste.Markdown);
        foreach (var image in paste.Images)
        {
            if (image.Bytes is null && image.Url is null) throw new NoteOperationException(ImageNeedsSource);
            if (image.Bytes is { } bytes && (budget -= bytes.Length) < 0) throw new NoteOperationException(ImagesTooLarge);
        }
        return budget;
    }

    /// <summary>NativeHTMLClipboard.fragment: the Markdown with every image as
    /// a resource named after its description (or address) and format, ready
    /// for <see cref="ClipboardFragment.Import"/> (a vault's <c>assets/</c>)
    /// or a project folder. An image that is missing or isn't a picture
    /// refuses the whole paste (<see cref="NoteOperationException"/>).</summary>
    public static ClipboardFragment Fragment(HtmlPaste paste, IReadOnlyDictionary<string, byte[]> fetched)
    {
        DownloadBudget(paste);
        var resources = new List<ClipboardFragment.Resource>();
        foreach (var image in paste.Images)
        {
            var bytes = image.Bytes ?? (fetched.TryGetValue(image.Reference, out var value) ? value : null) ?? throw new NoteOperationException(ImageDownloadFailed);
            var extension = ImageExtension(bytes) ?? throw new NoteOperationException(ImageUnreadable);
            resources.Add(new ClipboardFragment.Resource(image.Reference, null, ImageName(image) + "." + extension, bytes));
        }
        return new ClipboardFragment(paste.Markdown, null, resources);
    }

    /// <summary>The image format from its first bytes, named by its
    /// preferred extension (UTType.preferredFilenameExtension: <c>jpeg</c>,
    /// <c>tiff</c>, <c>heic</c>…); null when not a picture. The bytes are kept
    /// as they are, as on the Mac, which doesn't convert pasted images.</summary>
    public static string? ImageExtension(byte[] bytes)
    {
        static bool Starts(byte[] data, params byte[] magic) => data.Length >= magic.Length && data.AsSpan(0, magic.Length).SequenceEqual(magic);
        if (Starts(bytes, 0x89, 0x50, 0x4E, 0x47)) return "png";
        if (Starts(bytes, 0xFF, 0xD8, 0xFF)) return "jpeg";
        if (Starts(bytes, 0x47, 0x49, 0x46, 0x38)) return "gif";
        if (bytes.Length >= 12 && Starts(bytes, 0x52, 0x49, 0x46, 0x46) && bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50) return "webp";
        if (Starts(bytes, 0x42, 0x4D)) return "bmp";
        if (Starts(bytes, 0x49, 0x49, 0x2A, 0x00) || Starts(bytes, 0x4D, 0x4D, 0x00, 0x2A)) return "tiff";
        if (Starts(bytes, 0x00, 0x00, 0x01, 0x00)) return "ico";
        return IsoImageExtension(bytes);
    }

    /// <summary>HEIF-family files (an ISO <c>ftyp</c> box): HEIC, AVIF or
    /// plain HEIF, by the major and compatible brands.</summary>
    private static string? IsoImageExtension(byte[] bytes)
    {
        if (bytes.Length < 16 || bytes[4] != 'f' || bytes[5] != 't' || bytes[6] != 'y' || bytes[7] != 'p') return null;
        var size = (long)bytes[0] << 24 | (long)bytes[1] << 16 | (long)bytes[2] << 8 | bytes[3];
        var end = (int)Math.Min(bytes.Length, Math.Max(16, size));
        var brands = new List<string> { Encoding.ASCII.GetString(bytes, 8, 4) };
        for (var offset = 16; offset + 4 <= end; offset += 4) brands.Add(Encoding.ASCII.GetString(bytes, offset, 4));
        if (brands.Any(brand => brand is "heic" or "heix" or "heim" or "heis")) return "heic";
        if (brands.Any(brand => brand is "avif" or "avis")) return "avif";
        if (brands.Any(brand => brand is "mif1" or "msf1")) return "heif";
        return null;
    }

    /// <summary>The description (or the address's file name) with unsafe
    /// characters replaced, cut at 150 UTF-8 bytes of its decomposed form,
    /// whole characters only (NativeHTMLClipboard: APFS name limits).</summary>
    private static string ImageName(HtmlImage image)
    {
        var original = image.Alt.Length > 0 ? image.Alt : image.Url is { } url ? Uri.UnescapeDataString(Path.GetFileNameWithoutExtension(url.AbsolutePath)) : "Image";
        var clean = UnsafeNameCharacters().Replace(original, "-");
        var name = new StringBuilder();
        var elements = StringInfo.GetTextElementEnumerator(clean);
        while (elements.MoveNext())
        {
            var next = name + elements.GetTextElement();
            if (Encoding.UTF8.GetByteCount(next.Normalize(NormalizationForm.FormD)) > 150) break;
            name.Append(elements.GetTextElement());
        }
        var trimmed = name.ToString().Trim(' ', '.');
        return trimmed.Length == 0 ? "Image" : trimmed;
    }

    [GeneratedRegex(@"[/\\:\x00-\x1F<>""|?*]")]
    private static partial Regex UnsafeNameCharacters();

    [GeneratedRegex(@"[\t\r\n ]+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"([\\`*_\[\]<>~$])")]
    private static partial Regex MarkdownPunctuation();

    [GeneratedRegex(@"&(?=[A-Za-z0-9#]+;)")]
    private static partial Regex EntityLike();

    [GeneratedRegex(@"^[A-Za-z0-9_+.-]{1,32}$")]
    private static partial Regex LanguageName();

    private static string EscapeText(string text) =>
        MarkdownPunctuation().Replace(EntityLike().Replace(text, "&amp;"), @"\$1");

    private sealed class Converter(Uri? baseUrl)
    {
        private static readonly HashSet<string> Ignored = ["head", "script", "style", "link", "meta", "base", "iframe", "object", "embed", "template", "noscript", "svg", "canvas", "title", "button", "select", "textarea"];
        private static readonly HashSet<string> Blocks = ["p", "div", "section", "article", "main", "header", "footer", "nav", "aside", "figure", "figcaption", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "li", "blockquote", "pre", "table", "hr", "dl", "dt", "dd"];
        private readonly Dictionary<string, string> _sources = new(StringComparer.Ordinal);
        private int _visited;

        public List<HtmlImage> Images { get; } = [];

        private void Check(int depth)
        {
            _visited++;
            if (depth > 128 || _visited > 50_000) throw new HtmlClipboardException("This HTML selection is too complex. Copy a smaller passage or use Paste and Match Style.");
        }

        public string Content(List<HtmlNode> nodes, int depth)
        {
            var output = new List<string>();
            var pending = new StringBuilder();
            void Flush()
            {
                var value = pending.ToString().Trim();
                if (value.Length > 0)
                {
                    output.Add(string.Join("\n", value.Split('\n').Select(line => BlockDocument.PlainTextLine(line.Trim()))));
                }
                pending.Clear();
            }
            foreach (var node in nodes)
            {
                if (node.Tag is { } tag && Blocks.Contains(tag))
                {
                    Flush();
                    var value = Block(node, depth + 1);
                    if (value.Length > 0)
                    {
                        // A list nested in an item stays attached to it.
                        if (tag is "ul" or "ol" && node.Parent?.Tag == "li" && output.Count > 0) output[^1] += "\n" + value;
                        else output.Add(value);
                    }
                }
                else
                {
                    pending.Append(Inline(node, depth + 1));
                }
            }
            Flush();
            return string.Join("\n\n", output);
        }

        private string Block(HtmlNode element, int depth)
        {
            Check(depth);
            var tag = element.Tag!;
            if (Hidden(element)) return string.Empty;
            switch (tag)
            {
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                    return new string('#', tag[1] - '0') + " " + InlineChildren(element, depth).Replace('\n', ' ').Trim();
                case "ul" or "ol":
                {
                    var number = int.TryParse(element.Attribute("start"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var start) ? start : 1;
                    if (number is < 0 or > 999_999_999) throw new HtmlClipboardException("This copied list uses unsupported numbering. Use Paste and Match Style.");
                    var lines = new List<string>();
                    foreach (var item in element.Children.Where(child => child.Tag == "li"))
                    {
                        if (tag == "ol" && int.TryParse(item.Attribute("value"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var explicitNumber)) number = explicitNumber;
                        var checkbox = item.Descendants().FirstOrDefault(child => child.Tag == "input" && string.Equals(child.Attribute("type"), "checkbox", StringComparison.OrdinalIgnoreCase));
                        var aria = item.Attribute("aria-checked")?.Trim().ToLowerInvariant();
                        bool? checkedState = aria == "true" ? true : aria == "false" ? false : checkbox is null ? null : checkbox.Attribute("checked") is not null;
                        var marker = checkedState is { } done ? (done ? "- [x] " : "- [ ] ") : tag == "ol" ? number.ToString(CultureInfo.InvariantCulture) + ". " : "- ";
                        var padding = checkedState is null ? marker.Length : 2;
                        var parts = Content(item.Children, depth + 1).Split('\n');
                        lines.Add(marker + parts[0] + string.Concat(parts.Skip(1).Select(part => part.Length == 0 ? "\n" : "\n" + new string(' ', padding) + part)));
                        number++;
                    }
                    return string.Join("\n", lines);
                }
                case "blockquote":
                    return string.Join("\n", Content(element.Children, depth + 1).Split('\n').Select(line => line.Length == 0 ? ">" : "> " + line));
                case "pre":
                {
                    var text = RawText(element, depth).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
                    var fence = "```";
                    while (text.Contains(fence, StringComparison.Ordinal)) fence += "`";
                    var classes = element.Descendants().FirstOrDefault(child => child.Tag == "code")?.Attribute("class") ?? string.Empty;
                    var language = classes.Split(' ').FirstOrDefault(name => name.StartsWith("language-", StringComparison.Ordinal))?[9..] ?? string.Empty;
                    if (!LanguageName().IsMatch(language)) language = string.Empty;
                    return fence + language + "\n" + text + (text.EndsWith('\n') ? string.Empty : "\n") + fence;
                }
                case "table":
                    return Table(element, depth);
                case "hr":
                    return "***";
                default:
                    return Content(element.Children, depth + 1);
            }
        }

        private string InlineChildren(HtmlNode element, int depth) => string.Concat(element.Children.Select(child => Inline(child, depth + 1)));

        private string Inline(HtmlNode node, int depth)
        {
            Check(depth);
            if (node.Tag is null)
            {
                return EscapeText(Whitespace().Replace(node.Text, " "));
            }
            var tag = node.Tag;
            if (Ignored.Contains(tag) || Hidden(node)) return string.Empty;
            switch (tag)
            {
                case "br":
                    return "\n";
                case "input":
                    return string.Empty;
                case "img":
                    return Image(node);
                case "code":
                {
                    var text = RawText(node, depth).Replace('\n', ' ');
                    var fence = "`";
                    while (text.Contains(fence, StringComparison.Ordinal)) fence += "`";
                    var pad = text.StartsWith('`') || text.EndsWith('`') || (text.StartsWith(' ') && text.EndsWith(' ') && text.Trim().Length > 0);
                    return fence + (pad ? " " : string.Empty) + text + (pad ? " " : string.Empty) + fence;
                }
            }
            var value = InlineChildren(node, depth);
            var style = Style(node);
            var bold = tag is "strong" or "b" || (style.TryGetValue("font-weight", out var weight) && (weight == "bold" || (int.TryParse(weight, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) && number >= 600)));
            var italic = tag is "em" or "i" || (style.TryGetValue("font-style", out var fontStyle) && (fontStyle.StartsWith("italic", StringComparison.Ordinal) || fontStyle.StartsWith("oblique", StringComparison.Ordinal)));
            var decoration = (style.GetValueOrDefault("text-decoration") ?? string.Empty) + " " + (style.GetValueOrDefault("text-decoration-line") ?? string.Empty);
            var underline = tag == "u" || decoration.Contains("underline", StringComparison.Ordinal);
            var strike = tag is "s" or "strike" or "del" || decoration.Contains("line-through", StringComparison.Ordinal);
            if (value.Trim().Length == 0) return value;
            var leading = value[..(value.Length - value.TrimStart().Length)];
            var trailing = value[value.TrimEnd().Length..];
            value = value.Trim();
            if (bold) value = "**" + value + "**";
            if (italic) value = "*" + value + "*";
            if (strike) value = "~~" + value + "~~";
            if (underline) value = "<u>" + value + "</u>";
            if (tag == "a" && Address(node, "href", image: false) is { } address)
            {
                var escaped = address.AbsoluteUri.Replace("(", "%28", StringComparison.Ordinal).Replace(")", "%29", StringComparison.Ordinal).Replace("<", "%3C", StringComparison.Ordinal).Replace(">", "%3E", StringComparison.Ordinal);
                value = "[" + value + "](" + escaped + ")";
            }
            return leading + value + trailing;
        }

        private static Dictionary<string, string> Style(HtmlNode element)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in (element.Attribute("style") ?? string.Empty).ToLowerInvariant().Split(';'))
            {
                var colon = item.IndexOf(':', StringComparison.Ordinal);
                if (colon > 0) values[item[..colon].Trim()] = item[(colon + 1)..].Trim();
            }
            return values;
        }

        private static bool Hidden(HtmlNode element)
        {
            if (element.Attribute("hidden") is not null || element.Attribute("aria-hidden") == "true") return true;
            var style = (element.Attribute("style") ?? string.Empty).ToLowerInvariant().Replace(" ", string.Empty, StringComparison.Ordinal);
            return style.Contains("display:none", StringComparison.Ordinal) || style.Contains("visibility:hidden", StringComparison.Ordinal);
        }

        private Uri? Address(HtmlNode element, string attribute, bool image)
        {
            var raw = (element.Attribute(attribute) ?? string.Empty).Trim();
            if (raw.Length == 0 || raw.Any(char.IsControl)) return null;
            Uri? url;
            if (!Uri.TryCreate(raw, UriKind.Absolute, out url) && (baseUrl is null || !Uri.TryCreate(baseUrl, raw, out url))) return null;
            var scheme = url.Scheme.ToLowerInvariant();
            string[] allowed = image ? ["https", "http"] : ["https", "http", "mailto", "tel"];
            if (!allowed.Contains(scheme) || url.UserInfo.Length > 0) return null;
            if (scheme is "http" or "https" && url.Host.Length == 0) return null;
            return url;
        }

        private string Image(HtmlNode element)
        {
            var src = element.Attribute("src") ?? string.Empty;
            var alt = element.Attribute("alt") ?? string.Empty;
            var label = EscapeText(alt).Replace('\n', ' ');
            if (_sources.TryGetValue(src, out var known)) return "![" + label + "](" + known + ")";
            if (Images.Count >= 100) throw new HtmlClipboardException("Copy a selection with fewer than 100 images.");
            var reference = "assets/clipboard-" + Guid.NewGuid().ToString("D");
            byte[]? bytes = null;
            Uri? url = null;
            var comma = src.IndexOf(',', StringComparison.Ordinal);
            if (src.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) && comma > 0 && src[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    bytes = System.Convert.FromBase64String(Uri.UnescapeDataString(src[(comma + 1)..]).Replace("\n", string.Empty, StringComparison.Ordinal).Replace("\r", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal));
                }
                catch (FormatException)
                {
                }
            }
            else
            {
                url = Address(element, "src", image: true);
            }
            Images.Add(new HtmlImage(reference, url, bytes, alt));
            _sources[src] = reference;
            return "![" + label + "](" + reference + ")";
        }

        private string RawText(HtmlNode node, int depth)
        {
            Check(depth);
            if (node.Tag is null) return node.Text;
            if (node.Tag == "br") return "\n";
            return string.Concat(node.Children.Select(child => RawText(child, depth + 1)));
        }

        private string Table(HtmlNode element, int depth)
        {
            var records = new List<HtmlNode>();
            void Rows(HtmlNode node)
            {
                foreach (var child in node.Children)
                {
                    if (child.Tag == "tr") records.Add(child);
                    else if (child.Tag is "thead" or "tbody" or "tfoot") Rows(child);
                }
            }
            Rows(element);
            var values = new List<List<string>>();
            var alignments = new List<TableAlignment>();
            foreach (var row in records)
            {
                var cells = new List<string>();
                foreach (var cell in row.Children.Where(child => child.Tag is "td" or "th"))
                {
                    if ((cell.Attribute("colspan") is { } colspan && colspan.Trim() != "1") || (cell.Attribute("rowspan") is { } rowspan && rowspan.Trim() != "1") || cell.Descendants().Any(child => child.Tag == "table"))
                    {
                        throw new HtmlClipboardException("Merged or nested HTML tables need Paste and Match Style. Your note is unchanged.");
                    }
                    cells.Add(InlineChildren(cell, depth + 1).Replace('\n', ' ').Trim());
                    if (values.Count == 0)
                    {
                        var align = (cell.Attribute("align") ?? string.Empty).ToLowerInvariant();
                        var style = (cell.Attribute("style") ?? string.Empty).ToLowerInvariant();
                        alignments.Add(align == "right" || style.Contains("text-align: right", StringComparison.Ordinal) ? TableAlignment.Right
                            : align == "center" || style.Contains("text-align: center", StringComparison.Ordinal) ? TableAlignment.Center
                            : TableAlignment.Automatic);
                    }
                }
                if (cells.Count > 0) values.Add(cells);
            }
            if (values.Count == 0) return string.Empty;
            var columns = values.Max(row => row.Count);
            if (columns > 80 || values.Count > 1000 || values.Count * columns > 20_000) throw new HtmlClipboardException("Copy a smaller HTML table.");
            var caption = element.Children.FirstOrDefault(child => child.Tag == "caption") is { } node ? Content(node.Children, depth + 1) : string.Empty;
            var table = new MarkdownTable(values.Select(row => row.Concat(Enumerable.Repeat(string.Empty, columns - row.Count))), alignments);
            return (caption.Length == 0 ? string.Empty : caption + "\n\n") + table.Markdown;
        }
    }
}

/// <summary>An HTML element (<see cref="Tag"/> set) or text node.</summary>
internal sealed class HtmlNode
{
    public string? Tag { get; init; }
    public string Text { get; init; } = string.Empty;
    public Dictionary<string, string> Attributes { get; } = new(StringComparer.Ordinal);
    public List<HtmlNode> Children { get; } = [];
    public HtmlNode? Parent { get; set; }

    public string? Attribute(string name) => Attributes.TryGetValue(name, out var value) ? value : null;

    public IEnumerable<HtmlNode> Descendants()
    {
        foreach (var child in Children)
        {
            yield return child;
            foreach (var nested in child.Descendants()) yield return nested;
        }
    }
}

/// <summary>A forgiving HTML tree builder for clipboard fragments: void
/// elements, raw-text elements, implied end tags for p/li/td/tr/dt/dd and
/// entity decoding. Not a full HTML5 parser, which clipboard data doesn't need.</summary>
internal static partial class HtmlTree
{
    private static readonly HashSet<string> Void = ["area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr"];
    private static readonly HashSet<string> RawText = ["script", "style", "textarea", "title", "xmp"];
    private static readonly HashSet<string> ClosesParagraph = ["p", "div", "ul", "ol", "table", "h1", "h2", "h3", "h4", "h5", "h6", "pre", "blockquote", "hr", "section", "article", "header", "footer", "nav", "aside", "figure", "dl", "main"];

    [GeneratedRegex(@"\G([^\s""'>/=]+)(?:\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+)))?\s*")]
    private static partial Regex AttributePattern();

    public static HtmlNode Parse(string html)
    {
        var root = new HtmlNode { Tag = "#root" };
        var stack = new List<HtmlNode> { root };
        HtmlNode Current() => stack[^1];
        void Append(HtmlNode node)
        {
            node.Parent = Current();
            Current().Children.Add(node);
        }
        void Close(string tag)
        {
            for (var index = stack.Count - 1; index > 0; index--)
            {
                if (stack[index].Tag == tag)
                {
                    stack.RemoveRange(index, stack.Count - index);
                    return;
                }
            }
        }
        bool Open(string tag, params string[] boundaries)
        {
            for (var index = stack.Count - 1; index > 0; index--)
            {
                if (stack[index].Tag == tag) return true;
                if (boundaries.Contains(stack[index].Tag)) return false;
            }
            return false;
        }

        var position = 0;
        var text = new StringBuilder();
        void FlushText()
        {
            if (text.Length == 0) return;
            Append(new HtmlNode { Text = WebUtility.HtmlDecode(text.ToString()) });
            text.Clear();
        }
        while (position < html.Length)
        {
            var lt = html.IndexOf('<', position);
            if (lt < 0)
            {
                text.Append(html, position, html.Length - position);
                break;
            }
            text.Append(html, position, lt - position);
            if (html.AsSpan(lt).StartsWith("<!--"))
            {
                var end = html.IndexOf("-->", lt + 4, StringComparison.Ordinal);
                position = end < 0 ? html.Length : end + 3;
                continue;
            }
            if (lt + 1 < html.Length && html[lt + 1] is '!' or '?')
            {
                var end = html.IndexOf('>', lt);
                position = end < 0 ? html.Length : end + 1;
                continue;
            }
            var closing = lt + 1 < html.Length && html[lt + 1] == '/';
            var nameStart = lt + (closing ? 2 : 1);
            var nameEnd = nameStart;
            while (nameEnd < html.Length && (char.IsAsciiLetterOrDigit(html[nameEnd]) || html[nameEnd] is '-' or ':')) nameEnd++;
            if (nameEnd == nameStart || !char.IsAsciiLetter(html[nameStart]))
            {
                text.Append('<');
                position = lt + 1;
                continue;
            }
            var tag = html[nameStart..nameEnd].ToLowerInvariant();
            var close = html.IndexOf('>', nameEnd);
            if (close < 0) close = html.Length;
            FlushText();
            position = Math.Min(close + 1, html.Length);
            if (closing)
            {
                if (tag is "p" && !Open("p", "div", "li", "td", "th", "blockquote")) Append(new HtmlNode { Tag = "p" });
                else if (tag == "br") Append(new HtmlNode { Tag = "br" });
                else Close(tag);
                continue;
            }
            var element = new HtmlNode { Tag = tag };
            var attributes = html[nameEnd..close];
            var at = 0;
            while (at < attributes.Length)
            {
                if (char.IsWhiteSpace(attributes[at]) || attributes[at] == '/')
                {
                    at++;
                    continue;
                }
                var match = AttributePattern().Match(attributes, at);
                if (!match.Success || match.Length == 0) break;
                var name = match.Groups[1].Value.ToLowerInvariant();
                var value = match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Success ? match.Groups[3].Value : match.Groups[4].Success ? match.Groups[4].Value : string.Empty;
                element.Attributes.TryAdd(name, WebUtility.HtmlDecode(value));
                at += match.Length;
            }
            // Implied end tags.
            if (ClosesParagraph.Contains(tag) && Open("p", "div", "li", "td", "th", "blockquote")) Close("p");
            if (tag == "li" && Open("li", "ul", "ol")) Close("li");
            if (tag is "dt" or "dd")
            {
                if (Open("dt", "dl")) Close("dt");
                if (Open("dd", "dl")) Close("dd");
            }
            if (tag is "td" or "th")
            {
                if (Open("td", "tr", "table")) Close("td");
                if (Open("th", "tr", "table")) Close("th");
            }
            if (tag == "tr" && Open("tr", "table")) Close("tr");
            Append(element);
            if (Void.Contains(tag) || attributes.TrimEnd().EndsWith('/'))
            {
                continue;
            }
            if (RawText.Contains(tag))
            {
                var end = html.IndexOf("</" + tag, position, StringComparison.OrdinalIgnoreCase);
                var content = html[position..(end < 0 ? html.Length : end)];
                element.Children.Add(new HtmlNode { Text = content, Parent = element });
                var after = end < 0 ? html.Length : html.IndexOf('>', end);
                position = after < 0 ? html.Length : after + 1;
                continue;
            }
            stack.Add(element);
        }
        FlushText();
        return root;
    }
}
