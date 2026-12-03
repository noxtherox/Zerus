using System.Globalization;
using System.Net;
using System.Text;

namespace Zerus.Core.Editing;

/// <summary>
/// RTF-only clipboards (WordPad, some mail and desktop apps) pasted as
/// Markdown, like the Mac converts <c>NSAttributedString</c> RTF through
/// <c>MacClipboard.rich</c>: each RTF paragraph becomes a Markdown paragraph,
/// with bold, italic, underline, strikethrough, links (<c>HYPERLINK</c>
/// fields), line breaks and bulleted/numbered list paragraphs. The RTF is
/// read as data: pictures, objects, font/colour/style tables and document
/// information are skipped, and nothing is executed. The result goes through
/// <see cref="HtmlClipboard"/> so Markdown escaping matches HTML paste.
/// </summary>
public static class RtfClipboard
{
    public const int SizeLimit = HtmlClipboard.SizeLimit;

    static RtfClipboard() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>The Markdown for <paramref name="rtf"/>; throws
    /// <see cref="HtmlClipboardException"/> when it has no supported writing.</summary>
    public static string Convert(string rtf)
    {
        ArgumentNullException.ThrowIfNull(rtf);
        if (Encoding.UTF8.GetByteCount(rtf) > SizeLimit) throw new HtmlClipboardException("Copy a smaller passage; this rich selection exceeds 10 MB.");
        if (!rtf.TrimStart().StartsWith(@"{\rtf", StringComparison.Ordinal)) throw new HtmlClipboardException("This rich text could not be read. Use Paste and Match Style.");
        var html = ToHtml(rtf);
        if (html.Length == 0) throw new HtmlClipboardException("This rich text selection has no supported writing. Use Paste and Match Style.");
        return HtmlClipboard.Convert(html).Markdown;
    }

    // ---- Parsing ----

    private enum ListKind { None, Bullet, Ordered }

    private sealed class Run
    {
        public string Text = string.Empty;
        public bool Bold, Italic, Underline, Strike, Break;
        public string? Link;
    }

    private sealed class Paragraph
    {
        public List<Run> Runs { get; } = [];
        public ListKind List;
    }

    private enum Destination { Normal, Skip, FontTable, FieldInstruction, ListText }

    private sealed class State
    {
        public bool Bold, Italic, Underline, Strike;
        public Destination Destination;
        public int Unicode = 1;
        public int Font = -1;
        public bool FieldResult;

        public State Clone() => (State)MemberwiseClone();
    }

    private static readonly HashSet<string> SkippedDestinations = new(StringComparer.Ordinal)
    {
        "colortbl", "stylesheet", "info", "pict", "object", "header", "headerl", "headerr", "headerf",
        "footer", "footerl", "footerr", "footerf", "footnote", "pn", "themedata", "colorschememapping",
        "latentstyles", "datastore", "xmlnstbl", "listtable", "listoverridetable", "rsidtbl", "generator",
        "mmathPr", "filetbl", "revtbl", "pgdsctbl", "bkmkstart", "bkmkend", "nonshppict", "shp", "fldtype",
    };

    private static string ToHtml(string rtf)
    {
        var paragraphs = Parse(rtf);
        var html = new StringBuilder();
        var index = 0;
        while (index < paragraphs.Count)
        {
            var paragraph = paragraphs[index];
            if (paragraph.List == ListKind.None)
            {
                html.Append("<p>").Append(Inline(paragraph)).Append("</p>");
                index++;
                continue;
            }
            var kind = paragraph.List;
            var tag = kind == ListKind.Ordered ? "ol" : "ul";
            html.Append('<').Append(tag).Append('>');
            while (index < paragraphs.Count && paragraphs[index].List == kind)
            {
                html.Append("<li>").Append(Inline(paragraphs[index])).Append("</li>");
                index++;
            }
            html.Append("</").Append(tag).Append('>');
        }
        return html.ToString();
    }

    private static string Inline(Paragraph paragraph)
    {
        var html = new StringBuilder();
        string? openLink = null;
        foreach (var run in paragraph.Runs)
        {
            if (run.Link != openLink)
            {
                if (openLink is not null) html.Append("</a>");
                if (run.Link is not null) html.Append("<a href=\"").Append(WebUtility.HtmlEncode(run.Link)).Append("\">");
                openLink = run.Link;
            }
            if (run.Break)
            {
                html.Append("<br>");
                continue;
            }
            var text = WebUtility.HtmlEncode(run.Text);
            if (run.Strike) text = "<s>" + text + "</s>";
            if (run.Underline && run.Link is null) text = "<u>" + text + "</u>";
            if (run.Italic) text = "<em>" + text + "</em>";
            if (run.Bold) text = "<strong>" + text + "</strong>";
            html.Append(text);
        }
        if (openLink is not null) html.Append("</a>");
        return html.ToString();
    }

    private static List<Paragraph> Parse(string rtf)
    {
        var paragraphs = new List<Paragraph>();
        var current = new Paragraph();
        var stack = new Stack<State>();
        var state = new State();
        var fonts = new Dictionary<int, int>();
        var defaultCodePage = 1252;
        var pendingBytes = new List<byte>();
        var listMarker = new StringBuilder();
        var instruction = new StringBuilder();
        string? link = null;
        var fieldDepth = -1;
        var skipChars = 0;
        var tableFont = -1;

        Encoding CodePage()
        {
            var page = state.Font >= 0 && fonts.TryGetValue(state.Font, out var font) ? font : defaultCodePage;
            try
            {
                return Encoding.GetEncoding(page);
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException)
            {
                return Encoding.GetEncoding(1252);
            }
        }

        void FlushBytes()
        {
            if (pendingBytes.Count == 0) return;
            var bytes = pendingBytes.ToArray();
            pendingBytes.Clear();
            Text(CodePage().GetString(bytes));
        }

        void Text(string text)
        {
            if (text.Length == 0) return;
            switch (state.Destination)
            {
                case Destination.Skip:
                case Destination.FontTable:
                    return;
                case Destination.FieldInstruction:
                    instruction.Append(text);
                    return;
                case Destination.ListText:
                    listMarker.Append(text);
                    return;
            }
            var last = current.Runs.Count > 0 ? current.Runs[^1] : null;
            var runLink = state.FieldResult ? link : null;
            if (last is { Break: false } && last.Bold == state.Bold && last.Italic == state.Italic && last.Underline == state.Underline && last.Strike == state.Strike && last.Link == runLink)
            {
                last.Text += text;
                return;
            }
            current.Runs.Add(new Run { Text = text, Bold = state.Bold, Italic = state.Italic, Underline = state.Underline, Strike = state.Strike, Link = runLink });
        }

        void EndParagraph()
        {
            FlushBytes();
            if (current.Runs.Any(run => run.Break || run.Text.Trim().Length > 0))
            {
                while (current.Runs.Count > 0 && current.Runs[^1].Break) current.Runs.RemoveAt(current.Runs.Count - 1);
                paragraphs.Add(current);
            }
            current = new Paragraph();
        }

        var i = 0;
        var depth = 0;
        while (i < rtf.Length)
        {
            var c = rtf[i];
            if (c == '{')
            {
                FlushBytes();
                stack.Push(state);
                state = state.Clone();
                depth++;
                i++;
                continue;
            }
            if (c == '}')
            {
                FlushBytes();
                var ending = state.Destination;
                var parent = stack.Count > 0 ? stack.Peek().Destination : Destination.Normal;
                if (ending == Destination.FieldInstruction && parent != Destination.FieldInstruction)
                {
                    link = Hyperlink(instruction.ToString());
                    instruction.Clear();
                }
                if (ending == Destination.ListText && parent != Destination.ListText)
                {
                    var marker = listMarker.ToString().Trim();
                    current.List = marker.Length > 0 && (char.IsDigit(marker[0]) || (marker.Length <= 4 && char.IsLetter(marker[0]) && marker.EndsWith('.'))) ? ListKind.Ordered : ListKind.Bullet;
                    listMarker.Clear();
                }
                if (ending == Destination.FontTable && tableFont >= 0) tableFont = -1;
                if (depth == fieldDepth)
                {
                    link = null;
                    fieldDepth = -1;
                }
                state = stack.Count > 0 ? stack.Pop() : new State();
                depth--;
                i++;
                continue;
            }
            if (c == '\\')
            {
                if (i + 1 >= rtf.Length) break;
                var next = rtf[i + 1];
                if (next == '\'')
                {
                    if (i + 3 < rtf.Length && byte.TryParse(rtf.AsSpan(i + 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
                    {
                        if (skipChars > 0) skipChars--;
                        else pendingBytes.Add(value);
                    }
                    i += 4;
                    continue;
                }
                if (!char.IsAsciiLetter(next))
                {
                    FlushBytes();
                    i += 2;
                    if (skipChars > 0 && next is not ('*' or '\r' or '\n'))
                    {
                        skipChars--;
                        continue;
                    }
                    switch (next)
                    {
                        case '\\' or '{' or '}': Text(next.ToString()); break;
                        case '~': Text(" "); break;
                        case '_': Text("‑"); break;
                        case '*':
                            // An ignorable destination: skipped unless it is one we read.
                            if (!IsDestinationAhead(rtf, i, "fldinst") && !IsDestinationAhead(rtf, i, "listtext")) state.Destination = Destination.Skip;
                            break;
                        case '\r' or '\n': EndParagraph(); break;
                    }
                    continue;
                }
                var start = i + 1;
                var end = start;
                while (end < rtf.Length && char.IsAsciiLetter(rtf[end])) end++;
                var word = rtf[start..end];
                int? parameter = null;
                var numberStart = end;
                if (end < rtf.Length && (rtf[end] == '-' || char.IsAsciiDigit(rtf[end])))
                {
                    end++;
                    while (end < rtf.Length && char.IsAsciiDigit(rtf[end])) end++;
                    if (int.TryParse(rtf.AsSpan(numberStart, end - numberStart), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)) parameter = number;
                }
                if (end < rtf.Length && rtf[end] == ' ') end++;
                i = end;
                if (word != "u") FlushBytes();
                switch (word)
                {
                    case "ansicpg" when parameter is { } page: defaultCodePage = page; break;
                    case "fonttbl": state.Destination = Destination.FontTable; break;
                    case "f" when parameter is { } font:
                        if (state.Destination == Destination.FontTable) tableFont = font;
                        else state.Font = font;
                        break;
                    case "fcharset" when parameter is { } charset && state.Destination == Destination.FontTable && tableFont >= 0:
                        if (CharsetCodePage(charset, defaultCodePage) is { } mapped) fonts[tableFont] = mapped;
                        break;
                    case "cpg" when parameter is { } codePage && state.Destination == Destination.FontTable && tableFont >= 0:
                        fonts[tableFont] = codePage;
                        break;
                    case "field": fieldDepth = depth; break;
                    case "fldinst": state.Destination = Destination.FieldInstruction; break;
                    case "fldrslt": state.FieldResult = true; break;
                    case "listtext" or "pntext": state.Destination = Destination.ListText; listMarker.Clear(); break;
                    case "par" or "sect" or "page": EndParagraph(); break;
                    case "line": FlushBytes(); if (state.Destination == Destination.Normal) current.Runs.Add(new Run { Break = true, Link = state.FieldResult ? link : null }); break;
                    case "tab": Text("\t"); break;
                    case "emdash": Text("—"); break;
                    case "endash": Text("–"); break;
                    case "bullet": Text("•"); break;
                    case "lquote": Text("‘"); break;
                    case "rquote": Text("’"); break;
                    case "ldblquote": Text("“"); break;
                    case "rdblquote": Text("”"); break;
                    case "b": state.Bold = parameter is not 0; break;
                    case "i": state.Italic = parameter is not 0; break;
                    case "ul": state.Underline = parameter is not 0; break;
                    case "ulnone": state.Underline = false; break;
                    case "strike" or "striked": state.Strike = parameter is not 0; break;
                    case "plain": state.Bold = state.Italic = state.Underline = state.Strike = false; break;
                    case "uc" when parameter is { } count: state.Unicode = Math.Max(0, count); break;
                    case "u" when parameter is { } code:
                        FlushBytes();
                        Text(((char)(code < 0 ? code + 65536 : code)).ToString());
                        skipChars = state.Unicode;
                        break;
                    case "bin" when parameter is { } length:
                        i = Math.Min(rtf.Length, i + Math.Max(0, length));
                        break;
                    default:
                        if (SkippedDestinations.Contains(word)) state.Destination = Destination.Skip;
                        break;
                }
                continue;
            }
            if (c is '\r' or '\n')
            {
                i++;
                continue;
            }
            if (skipChars > 0)
            {
                skipChars--;
                i++;
                continue;
            }
            // Plain characters: bytes in the current code page.
            if (c < 0x80) pendingBytes.Add((byte)c);
            else
            {
                FlushBytes();
                Text(c.ToString());
            }
            i++;
        }
        EndParagraph();
        return paragraphs;
    }

    private static bool IsDestinationAhead(string rtf, int index, string word)
    {
        while (index < rtf.Length && rtf[index] is ' ' or '\r' or '\n') index++;
        return string.CompareOrdinal(rtf, index, "\\" + word, 0, word.Length + 1) == 0
            && (index + word.Length + 1 >= rtf.Length || !char.IsAsciiLetter(rtf[index + word.Length + 1]));
    }

    /// <summary>The address of a <c>HYPERLINK "url"</c> field (with an
    /// optional <c>\l "anchor"</c>), when it is a web or mail address.</summary>
    private static string? Hyperlink(string instruction)
    {
        var text = instruction.Trim();
        if (!text.StartsWith("HYPERLINK", StringComparison.OrdinalIgnoreCase)) return null;
        text = text[9..].Trim();
        string? address = null;
        string? anchor = null;
        var parts = new List<string>();
        var index = 0;
        while (index < text.Length)
        {
            if (char.IsWhiteSpace(text[index]))
            {
                index++;
                continue;
            }
            if (text[index] == '"')
            {
                var close = text.IndexOf('"', index + 1);
                if (close < 0) close = text.Length;
                parts.Add(text[(index + 1)..close]);
                index = close + 1;
                continue;
            }
            var space = index;
            while (space < text.Length && !char.IsWhiteSpace(text[space])) space++;
            parts.Add(text[index..space]);
            index = space;
        }
        for (var part = 0; part < parts.Count; part++)
        {
            if (parts[part] == @"\l" && part + 1 < parts.Count) anchor = parts[++part];
            else if (parts[part].StartsWith('\\')) { if (part + 1 < parts.Count && parts[part] is @"\o" or @"\t") part++; }
            else address ??= parts[part];
        }
        if (address is null) return null;
        if (anchor is not null) address += "#" + anchor;
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" ? address : null;
    }

    private static int? CharsetCodePage(int charset, int ansi) => charset switch
    {
        0 => ansi,
        1 => null,
        2 => null,
        77 => 10000,
        128 => 932,
        129 => 949,
        130 => 1361,
        134 => 936,
        136 => 950,
        161 => 1253,
        162 => 1254,
        163 => 1258,
        177 => 1255,
        178 => 1256,
        186 => 1257,
        204 => 1251,
        222 => 874,
        238 => 1250,
        _ => null,
    };
}
