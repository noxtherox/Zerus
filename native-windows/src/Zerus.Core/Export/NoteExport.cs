using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Zerus.Core.Collections;

namespace Zerus.Core.Export;

/// <summary>
/// Note export, ported from <c>NativeNoteExport</c>, <c>NativeHTMLExport</c>
/// and <c>NativeWordExport</c> (native-ios/Sources, also compiled by the Mac
/// app). <see cref="Prepare"/> builds one semantic document with its warnings;
/// the writers render it as a self-contained web page, an editable Word
/// document, or print-oriented HTML for PDF and printing (WebView2
/// <c>PrintToPdfAsync</c> / <c>ShowPrintUI</c> on Windows, where the Apple
/// apps draw pages with Core Text).
/// A static export never runs note HTML, never fetches remote resources and
/// never writes to the vault.
/// </summary>
public static partial class NoteExport
{
    internal const int MaxNoteBytes = 10 * 1024 * 1024;
    internal const int MaxImageBytes = 50 * 1024 * 1024;

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.-]*:")]
    private static partial Regex Scheme();

    [GeneratedRegex(@"[<>:""/\\|?*\x00-\x1F\x7F]")]
    private static partial Regex UnsafeFileCharacters();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"^ {0,3}#{1,6}[ \t]+[^\r\n]*", RegexOptions.Multiline)]
    private static partial Regex FirstHeading();

    /// <summary>A self-contained web page (<c>NativeHTMLExport</c>) with local
    /// images embedded as data URIs.</summary>
    public static ExportOutput<string> Html(string root, string notePath, string content, bool includeProperties, CancellationToken cancellation = default)
    {
        var document = Prepare(root, notePath, content, includeProperties, cancellation);
        return new ExportOutput<string>(HtmlExport.Render(document), document.Warnings);
    }

    /// <summary>An editable Word document (<c>NativeWordExport</c>).</summary>
    public static ExportOutput<byte[]> Docx(string root, string notePath, string content, bool includeProperties, CancellationToken cancellation = default)
    {
        var document = Prepare(root, notePath, content, includeProperties, cancellation);
        var bytes = WordExport.Render(document, out var warnings);
        return new ExportOutput<byte[]>(bytes, Merge(document.Warnings, warnings));
    }

    /// <summary>
    /// The page to print or save as PDF: the HTML export's content and styles
    /// with print rules (page margins, no breaks after headings or inside
    /// images and table rows, repeated table headers) and no links. Like the
    /// Mac's Print… (<c>MacExport.preparePrint</c>) it leaves properties out
    /// unless asked; the Export… sheet's PDF passes its own choice.
    /// </summary>
    public static ExportOutput<string> PrintHtml(string root, string notePath, string content, bool includeProperties = false, CancellationToken cancellation = default)
    {
        var document = Prepare(root, notePath, content, includeProperties, cancellation);
        return new ExportOutput<string>(HtmlExport.Render(document, print: true), document.Warnings);
    }

    /// <summary><c>NativeNoteExport.stem</c>: a safe file name stem for the title.</summary>
    public static string Stem(string title)
    {
        var cleaned = Whitespace().Replace(UnsafeFileCharacters().Replace(title, "-"), " ");
        cleaned = AppleText.TrimWhitespaceAndNewlines(cleaned).Trim('.');
        cleaned = AppleText.TrimWhitespaceAndNewlines(cleaned).Trim('.');
        var result = Prefix(cleaned, 100);
        while (Encoding.UTF8.GetByteCount(result) > 180)
        {
            var elements = StringInfo.ParseCombiningCharacters(result);
            result = result[..elements[^1]];
        }
        return result.Length == 0 ? "Untitled note" : result;
    }

    /// <summary>The file extension of a format (without the dot).</summary>
    public static string Extension(ExportFormat format) => format switch
    {
        ExportFormat.Pdf => "pdf",
        ExportFormat.Docx => "docx",
        _ => "html",
    };

    /// <summary><c>NativeExportFormat.title</c>.</summary>
    public static string Title(ExportFormat format) => format switch
    {
        ExportFormat.Pdf => "PDF document",
        ExportFormat.Docx => "Word document",
        _ => "Web page",
    };

    /// <summary><c>NativeExportFormat.detail</c>.</summary>
    public static string Detail(ExportFormat format) => format switch
    {
        ExportFormat.Pdf => "A paginated document for printing and sharing.",
        ExportFormat.Docx => "An editable Word document with headings, lists, tables and images.",
        _ => "A self-contained web page with local images embedded.",
    };

    /// <summary>
    /// <c>VaultFiles.exportDocument</c>: parses the note (the caller's current
    /// text, saved or not), collects visible properties when asked, and reads
    /// every local image once. Remote, missing, linked-outside, unsupported or
    /// oversized images keep their caption and add a warning.
    /// </summary>
    public static ExportDocument Prepare(string root, string notePath, string content, bool includeProperties, CancellationToken cancellation = default)
    {
        CheckNotePath(root, notePath);
        if (Encoding.UTF8.GetByteCount(content) > MaxNoteBytes) throw new VaultException("Export a note smaller than 10 MB.");
        var note = new AppleNote(notePath, content);
        var body = note.Body;
        // Editor-hidden URL cards remain meaningful in a standalone export.
        if (SavedLinkAddress(note) is { } address) body = WithSavedLink(body, address);
        var markdown = MarkdownSyntax.Parse(body, out var definitions);
        var parser = new ExportParser(definitions);
        var blocks = markdown.SelectMany(parser.Blocks).ToList();
        var properties = new List<ExportProperty>();
        if (includeProperties)
        {
            foreach (var entry in note.Frontmatter.Entries.Where(entry => !entry.Key.ToLowerInvariant().StartsWith("zerus-", StringComparison.Ordinal)))
            {
                if (entry.Value is not { } value)
                {
                    parser.Warnings.Add($"Property ‘{entry.Key}’ has an unsupported value and was not included.");
                    continue;
                }
                IEnumerable<string> selections = value.Kind == AppleValueKind.List ? value.Items : value.Display.Length == 0 ? [] : [value.Display];
                properties.Add(new ExportProperty(entry.Key, string.Join(", ", selections.Select(item =>
                    item.StartsWith("zerus:", StringComparison.Ordinal) && item.IndexOf('|', StringComparison.Ordinal) is var split and >= 0 ? item[(split + 1)..] : item))));
            }
        }
        var document = new ExportDocument(note.Title, blocks, properties);
        document.Warnings.AddRange(parser.Warnings);
        if (FileHub.Name(content) is { } hub)
        {
            document.Blocks.Add(new ExportParagraph([new ExportRun("Document: " + hub, ExportStyle.Italic)]));
            document.Warnings.Add("The linked document is named in this export; share the document separately to include its original file.");
        }
        long total = 0;
        foreach (var reference in parser.ImageReferences)
        {
            cancellation.ThrowIfCancellationRequested();
            var label = Prefix(reference, 120);
            if (Scheme().IsMatch(reference))
            {
                document.Warnings.Add($"Remote or embedded image ‘{label}’ is included as a label; no network request was made.");
                continue;
            }
            if (ReadResource(root, notePath, reference) is not { } bytes)
            {
                document.Warnings.Add($"Could not include image ‘{label}’; its label is kept.");
                continue;
            }
            total += bytes.Length;
            if (total > MaxImageBytes) throw new VaultException("Export images totaling less than 50 MB.");
            // A small compressed file can still describe a huge bitmap: check
            // the header's size before anything decodes it.
            if (ImageProbe.Read(bytes) is not { } info)
            {
                document.Warnings.Add($"Could not include image ‘{label}’; its label is kept.");
                continue;
            }
            if (info.Width <= 0 || info.Height <= 0 || info.Width > 16_384 || info.Height > 16_384 || (long)info.Width * info.Height > 40_000_000)
            {
                document.Warnings.Add($"Could not include image ‘{label}’; supported dimensions are up to 16,384 pixels per side and 40 megapixels. Its label is kept.");
                continue;
            }
            document.Images[reference] = new ExportImage(bytes, info.MediaType, info.Extension, info.Width, info.Height);
        }
        var warnings = Merge(document.Warnings, []);
        document.Warnings.Clear();
        document.Warnings.AddRange(warnings);
        return document;
    }

    internal static List<string> Merge(IEnumerable<string> first, IEnumerable<string> second) =>
        first.Concat(second).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    /// <summary>The first <paramref name="count"/> user-perceived characters.</summary>
    internal static string Prefix(string value, int count)
    {
        if (value.Length <= count) return value;
        var starts = StringInfo.ParseCombiningCharacters(value);
        return starts.Length <= count ? value : value[..starts[count]];
    }

    /// <summary><c>NativeNoteExport.escape</c>: XML-safe text for HTML and OOXML.</summary>
    internal static string Escape(string value)
    {
        var output = new StringBuilder(value.Length + 16);
        foreach (var c in value)
        {
            switch (c)
            {
                case '&': output.Append("&amp;"); break;
                case '<': output.Append("&lt;"); break;
                case '>': output.Append("&gt;"); break;
                case '"': output.Append("&quot;"); break;
                case '\'': output.Append("&apos;"); break;
                case '\t' or '\n' or '\r': output.Append(c); break;
                case < ' ' or '￾' or '￿': break;
                default: output.Append(c); break;
            }
        }
        return output.ToString();
    }

    private static void CheckNotePath(string root, string notePath)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (notePath.Length == 0 || notePath.StartsWith('/') || notePath.Contains('\\', StringComparison.Ordinal) || notePath.Contains('\0', StringComparison.Ordinal)
            || notePath.Split('/').Any(part => part is "" or "." or ".."))
        {
            throw new VaultException("This note is outside the vault.");
        }
        var full = Path.GetFullPath(Path.Combine(fullRoot, notePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new VaultException("This note is outside the vault.");
    }

    /// <summary><c>VaultFiles.resourceData</c>: the first existing candidate,
    /// refusing files reached through a symbolic link or junction (which could
    /// lead outside the vault) and files over 50 MB.</summary>
    private static byte[]? ReadResource(string root, string notePath, string reference)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        foreach (var candidate in VaultFiles.ResourceCandidates(reference, notePath, root))
        {
            try
            {
                var file = new FileInfo(candidate);
                if (!file.Exists) continue;
                if (file.LinkTarget is not null) return null;
                for (var folder = file.Directory; folder is not null && folder.FullName.Length > fullRoot.Length; folder = folder.Parent)
                {
                    if (folder.LinkTarget is not null) return null;
                }
                if (file.Length > MaxImageBytes) return null;
                return File.ReadAllBytes(candidate);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
        return null;
    }

    private static string? Text(AppleNote note, string key) =>
        note.Frontmatter.Entry(key)?.Value is { Kind: AppleValueKind.Text } value ? value.Text : null;

    /// <summary><c>NativeSavedLink(note)?.address</c>.</summary>
    private static string? SavedLinkAddress(AppleNote note) =>
        Text(note, "zerus-link-id") is { } id && AppleText.TrimWhitespaceAndNewlines(id).Length > 0 ? Text(note, "zerus-link-url") : null;

    /// <summary><c>NativeSavedLink.normalizedAddress</c> (Foundation variant).</summary>
    internal static string? NormalizedAddress(string raw)
    {
        var value = AppleText.TrimWhitespaceAndNewlines(raw);
        if (value.StartsWith('<')) value = value[1..];
        if (value.EndsWith('>')) value = value[..^1];
        if (value.Length == 0 || value.Any(char.IsControl)) return null;
        if (!Scheme().IsMatch(value)) value = "https://" + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0) return null;
        return uri.AbsoluteUri;
    }

    /// <summary><c>NativeSavedLink.withURL</c>: the managed address as an
    /// autolink paragraph after the title (or first), replacing any copy of it
    /// that stands alone as a top-level paragraph.</summary>
    internal static string WithSavedLink(string body, string address)
    {
        if (NormalizedAddress(address) is not { } url) return body;
        var newline = body.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var cleaned = WithoutSavedLink(body, url);
        if (FirstHeading().Match(cleaned) is not { Success: true } first || cleaned[..first.Index].Trim().Length > 0)
        {
            return "<" + url + ">" + newline + newline + cleaned;
        }
        var insertion = first.Index + first.Length;
        if (insertion < cleaned.Length && cleaned[insertion] == '\r') insertion++;
        if (insertion < cleaned.Length && cleaned[insertion] == '\n') insertion++;
        if (insertion == cleaned.Length && !cleaned.EndsWith('\n')) return cleaned + newline + newline + "<" + url + ">";
        var after = insertion;
        foreach (var line in MoveMarkdown.Lines(cleaned[after..]))
        {
            // Line offsets are relative to the text after the title.
            if (cleaned.AsSpan(after + line.Start, line.ContentEnd - line.Start).Trim().Length > 0) break;
            insertion += line.End - line.Start;
            if (line.End == line.Start) break;
        }
        return cleaned.Insert(insertion, "<" + url + ">" + newline + newline);
    }

    private static string WithoutSavedLink(string body, string url)
    {
        var lines = MoveMarkdown.Lines(body);
        var output = new StringBuilder(body);
        for (var index = lines.Count - 1; index >= 0; index--)
        {
            var line = lines[index];
            var text = body[line.Start..line.ContentEnd];
            if (text.Length - text.TrimStart(' ').Length > 3) continue;
            text = text.Trim();
            bool BlankAt(int at) => at < 0 || at >= lines.Count || body[lines[at].Start..lines[at].ContentEnd].Trim().Length == 0;
            if (!BlankAt(index - 1) || !BlankAt(index + 1)) continue;
            var candidate = text.StartsWith('<') && text.EndsWith('>') ? text[1..^1]
                : text.StartsWith('[') && text.EndsWith(')') && text.IndexOf("](", StringComparison.Ordinal) is var split and > 0 ? text[(split + 2)..^1]
                : text;
            if (candidate.Length == 0 || NormalizedAddress(candidate) != url || !(text.StartsWith('<') || text.StartsWith('[') || Scheme().IsMatch(text))) continue;
            var end = line.End;
            if (index + 1 < lines.Count && BlankAt(index + 1)) end = lines[index + 1].End;
            output.Remove(line.Start, end - line.Start);
        }
        return output.ToString();
    }
}

/// <summary>Port of <c>NativeExportParser</c>: Markdown nodes to export
/// blocks and runs, collecting image references and warnings.</summary>
internal sealed class ExportParser(IReadOnlyDictionary<string, (string Destination, string Title)> definitions)
{
    public List<string> Warnings { get; } = [];

    public SortedSet<string> ImageReferences { get; } = new(StringComparer.Ordinal);

    private const string HtmlWarning = "Embedded HTML is included as text; active content is not run.";

    public IEnumerable<ExportBlock> Blocks(MdBlock block)
    {
        switch (block)
        {
            case MdHeading heading:
                return [new ExportParagraph(Inlines(heading.Text), heading.Level)];
            case MdParagraph paragraph:
                return [new ExportParagraph(Inlines(paragraph.Text))];
            case MdQuote quote:
                return [new ExportQuote(quote.Children.SelectMany(Blocks).ToList())];
            case MdList list:
                return [new ExportList(list.Start, list.Items.Select(item => new ExportListItem(item.Checked, item.Children.SelectMany(Blocks).ToList())).ToList())];
            case MdCode code:
                return [new ExportCode(code.Text, code.Language)];
            case MdTable table:
                return [new ExportTable(table.Rows.Select(row => (IReadOnlyList<IReadOnlyList<ExportRun>>)row.Select(cell => (IReadOnlyList<ExportRun>)Inlines(cell)).ToList()).ToList(), table.Alignments)];
            case MdRule:
                return [new ExportRule()];
            case MdHtml html:
                var literal = WithoutLeadingComments(html.Raw);
                if (literal.Trim().Length == 0) return [];
                var images = ImageMarkup.HtmlImages(literal);
                if (images.Count > 0) return [new ExportParagraph(images.Select(image => ImageRun(image)).ToList())];
                Warnings.Add(HtmlWarning);
                return [new ExportCode(literal, "html")];
            default:
                return [];
        }
    }

    private const int MaxInlineDepth = 64;

    private List<ExportRun> Inlines(string text) => Inlines(MarkdownInlines.Parse(text, definitions), ExportStyle.None, null, 0);

    /// <summary>Children of one node, with paired formatting tags such as
    /// <c>&lt;u&gt;…&lt;/u&gt;</c> applied as styles (<c>NativeInlineHTML.paired</c>).</summary>
    private List<ExportRun> Inlines(List<MdInline> children, ExportStyle style, string? link, int depth)
    {
        var tags = Paired(children);
        var current = style;
        var stack = new Stack<ExportStyle>();
        var output = new List<ExportRun>();
        for (var index = 0; index < children.Count; index++)
        {
            if (tags.TryGetValue(index, out var tag))
            {
                if (tag.Closing) current = stack.Pop();
                else
                {
                    stack.Push(current);
                    current |= tag.Flags;
                }
            }
            else
            {
                output.AddRange(Inline(children[index], current, link, depth));
            }
        }
        return output;
    }

    private List<ExportRun> Inline(MdInline node, ExportStyle style, string? link, int depth)
    {
        if (depth > MaxInlineDepth && node is MdContainer deep) return [new ExportRun(deep.PlainText, style, link)];
        switch (node)
        {
            case MdText text:
                return [new ExportRun(text.Text, style, link)];
            case MdCodeSpan code:
                return [new ExportRun(code.Code, style | ExportStyle.Code, link)];
            case MdSoftBreak:
                return [new ExportRun(" ", style, link)];
            case MdLineBreak:
                return [new ExportRun("\n", style, link)];
            case MdWikiLink wiki:
                Warnings.Add("Internal note links are included as labels.");
                return [new ExportRun(wiki.Label, style, link)];
            case MdInlineHtml html:
                var literal = WithoutLeadingComments(html.Raw);
                if (literal.Length == 0) return [];
                var images = ImageMarkup.HtmlImages(literal);
                if (images.Count > 0) return images.Select(image => ImageRun(image, style, link)).ToList();
                Warnings.Add(HtmlWarning);
                return [new ExportRun(literal, style, link)];
            case MdContainer { Kind: MdSpan.Image } image:
                return [ImageRun(ImageMarkup.FromMarkdown(image.Destination, image.PlainText, image.Title), style, link)];
            case MdContainer container:
                var nextStyle = style;
                var nextLink = link;
                switch (container.Kind)
                {
                    case MdSpan.Strong: nextStyle |= ExportStyle.Bold; break;
                    case MdSpan.Emphasis: nextStyle |= ExportStyle.Italic; break;
                    case MdSpan.Strikethrough: nextStyle |= ExportStyle.Strike; break;
                    case MdSpan.Link:
                        if (SafeLink(container.Destination) is { } safe) nextLink = safe;
                        else if (container.Destination.StartsWith("zerus-note:", StringComparison.Ordinal)) Warnings.Add("Internal note links are included as labels.");
                        else Warnings.Add("A local or unsupported link is included as text; its target is not bundled.");
                        break;
                }
                return Inlines(container.Children, nextStyle, nextLink, depth + 1);
            default:
                return [];
        }
    }

    private ExportRun ImageRun(ImageMarkup image, ExportStyle style = ExportStyle.None, string? link = null)
    {
        ImageReferences.Add(image.Reference);
        return new ExportRun(image.Caption.Length == 0 ? "Image" : image.Caption, style, link)
        {
            Image = image.Reference,
            ImageWidth = image.Width,
            ImageHeight = image.Height,
            ImageTitle = image.Title.Length == 0 ? null : image.Title,
        };
    }

    private readonly record struct Tag(string Name, ExportStyle Flags, bool Closing);

    private static Dictionary<int, Tag> Paired(List<MdInline> children)
    {
        var opened = new List<(int Index, Tag Tag)>();
        var pairs = new Dictionary<int, Tag>();
        for (var index = 0; index < children.Count; index++)
        {
            if (children[index] is not MdInlineHtml html) continue;
            var raw = html.Raw;
            var closing = raw.StartsWith("</", StringComparison.Ordinal);
            if (!raw.EndsWith('>')) continue;
            var name = raw[(closing ? 2 : 1)..^1];
            var flags = name switch
            {
                "strong" or "b" => ExportStyle.Bold,
                "em" or "i" => ExportStyle.Italic,
                "s" or "del" or "strike" => ExportStyle.Strike,
                "u" => ExportStyle.Underline,
                _ => ExportStyle.None,
            };
            if (flags == ExportStyle.None) continue;
            var tag = new Tag(name, flags, closing);
            if (!closing) opened.Add((index, tag));
            else if (opened.Count > 0 && opened[^1].Tag.Name == name)
            {
                pairs[opened[^1].Index] = opened[^1].Tag;
                pairs[index] = tag;
                opened.RemoveAt(opened.Count - 1);
            }
            else opened.Clear();
        }
        return pairs;
    }

    internal static string WithoutLeadingComments(string raw)
    {
        var value = raw;
        while (value.Trim().StartsWith("<!--", StringComparison.Ordinal))
        {
            var start = value.IndexOf("<!--", StringComparison.Ordinal);
            var end = value.IndexOf("-->", start + 4, StringComparison.Ordinal);
            if (end < 0) return string.Empty;
            value = value[(end + 3)..];
        }
        return value;
    }

    /// <summary><c>NativeExportParser.safeLink</c>: web, mail and phone links only.</summary>
    internal static string? SafeLink(string target)
    {
        if (target.Any(char.IsControl) || target.Any(char.IsWhiteSpace)) return null;
        var colon = target.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || !char.IsAsciiLetter(target[0]) || !target[..colon].All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.')) return null;
        return target[..colon].ToLowerInvariant() is "https" or "http" or "mailto" or "tel" ? target : null;
    }
}
