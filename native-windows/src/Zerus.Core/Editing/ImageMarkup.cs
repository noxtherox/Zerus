using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Zerus.Core.Editing;

/// <summary>
/// One image as written in a note: <c>![description](address "title")</c>,
/// the web editor's <c>![description|width](address)</c>, or a sized
/// <c>&lt;img&gt;</c> tag (port of <c>NativeImageMarkup.swift</c>). A sized
/// image is written as HTML, which every Zerus app reads.
/// </summary>
public sealed partial record ImageMarkup(string Reference, string Caption, string Title = "", int? Width = null, int? Height = null)
{
    [GeneratedRegex(@"^<img\b((?:[^>""']|""[^""]*""|'[^']*')*)>$", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlImage();

    [GeneratedRegex(@"\G\s*([A-Za-z-]+)\s*(?:=\s*(?:""([^""]*)""|'([^']*)'|([^\s""'>/]+)))?\s*/?")]
    private static partial Regex HtmlAttribute();

    [GeneratedRegex(@"^!\[((?:\\.|[^\]\\])*)\]\(\s*(<[^>\n]*>|[^\s)]+)(?:\s+(""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'))?\s*\)$")]
    private static partial Regex MarkdownImage();

    [GeneratedRegex(@"\|([0-9]+)$")]
    private static partial Regex CaptionWidth();

    /// <summary>The whole literal as one image, or null.</summary>
    public static ImageMarkup? Parse(string literal) => ParseExact(literal);

    /// <summary>MacClipboard.soleImage: returns the image when <paramref name="markdown"/>
    /// contains nothing else except optional whitespace around a single image literal.</summary>
    public static ImageMarkup? SoleImage(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return null;
        return ParseExact(markdown);
    }

    private static ImageMarkup? ParseExact(string literal)
    {
        literal = literal.Trim();
        if (HtmlImage().Match(literal) is { Success: true } html)
        {
            var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var text = html.Groups[1].Value;
            var at = 0;
            while (at < text.Length)
            {
                var match = HtmlAttribute().Match(text, at);
                if (!match.Success || match.Length == 0) break;
                var value = match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Success ? match.Groups[3].Value : match.Groups[4].Value;
                if (!attributes.TryAdd(match.Groups[1].Value, WebUtility.HtmlDecode(value))) return null;
                at += match.Length;
            }
            if (text[at..].Trim().Length > 0 || attributes.Keys.Any(key => key.ToLowerInvariant() is not ("src" or "alt" or "title" or "width" or "height"))) return null;
            if (!attributes.TryGetValue("src", out var source) || source.Length == 0) return null;
            int? Dimension(string name)
            {
                if (!attributes.TryGetValue(name, out var raw)) return null;
                return int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= 8192 ? number : -1;
            }
            var width = Dimension("width");
            var height = Dimension("height");
            if (width == -1 || height == -1) return null;
            return new ImageMarkup(source, attributes.GetValueOrDefault("alt") ?? string.Empty, attributes.GetValueOrDefault("title") ?? string.Empty, width, height);
        }
        if (MarkdownImage().Match(literal) is not { Success: true } image) return null;
        var caption = Unescape(image.Groups[1].Value);
        var reference = image.Groups[2].Value;
        if (reference.StartsWith('<')) reference = reference[1..^1];
        var title = image.Groups[3].Success ? Unescape(image.Groups[3].Value[1..^1]) : string.Empty;
        int? captionWidth = null;
        if (CaptionWidth().Match(caption) is { Success: true } sized && int.TryParse(sized.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= 8192)
        {
            captionWidth = number;
            caption = caption[..sized.Index];
        }
        return new ImageMarkup(reference, caption, title, captionWidth);
    }

    private static string Unescape(string text) => Regex.Replace(text, @"\\([!-/:-@\[-`{-~])", "$1");

    /// <summary>Checks the fields like NativeImageMarkup.validated; returns a message, or null when valid.</summary>
    public string? Problem()
    {
        if (Reference.Trim().Length == 0 || Reference.Length > 4096) return "Enter the image address.";
        if (new[] { Reference, Caption, Title }.Any(text => text.Any(c => c < ' '))) return "Remove line breaks from the image address, description and title.";
        if (Caption.Length > 2000 || Title.Length > 2000) return "Use a shorter description or title.";
        if (Uri.TryCreate(Reference, UriKind.Absolute, out var url) && url.Scheme.Length > 1 && url.Scheme is not ("http" or "https")) return "Use a web address (http or https) or a file in this vault.";
        if (new[] { Width, Height }.Any(size => size is < 1 or > 8192)) return "Enter a whole-number size from 1 to 8192, or leave it blank for automatic sizing.";
        return null;
    }

    public string Markdown
    {
        get
        {
            static string Html(string text) => text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal)
                .Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal).Replace("\n", "&#10;", StringComparison.Ordinal).Replace("\r", "&#13;", StringComparison.Ordinal);
            if (Width is not null || Height is not null)
            {
                return "<img src=\"" + Html(Reference) + "\" alt=\"" + Html(Caption) + "\"" + (Title.Length == 0 ? string.Empty : " title=\"" + Html(Title) + "\"")
                    + (Width is { } width ? " width=\"" + width.ToString(CultureInfo.InvariantCulture) + "\"" : string.Empty)
                    + (Height is { } height ? " height=\"" + height.ToString(CultureInfo.InvariantCulture) + "\"" : string.Empty) + " />";
            }
            var alt = Caption.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("[", "\\[", StringComparison.Ordinal).Replace("]", "\\]", StringComparison.Ordinal);
            var path = Reference.Replace("<", "%3C", StringComparison.Ordinal).Replace(">", "%3E", StringComparison.Ordinal);
            var title = Title.Length == 0 ? string.Empty : " \"" + Title.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
            return "![" + alt + "](<" + path + ">" + title + ")";
        }
    }

    /// <summary>Display size for a picture of the given natural size (NativeImageMarkup.displaySize).</summary>
    public (double Width, double Height) DisplaySize(double naturalWidth, double naturalHeight)
    {
        var ratio = Math.Max(0.001, naturalWidth) / Math.Max(0.001, naturalHeight);
        var width = Width ?? (Height is { } height ? height * ratio : naturalWidth);
        return (Math.Max(1, width), Math.Max(1, Height ?? width / ratio));
    }

    /// <summary>Image literals (Markdown or <c>&lt;img&gt;</c>) in a block's source with their ranges.</summary>
    public static List<(int Start, int Length, ImageMarkup Image)> Find(string source)
    {
        var result = new List<(int, int, ImageMarkup)>();
        foreach (Match match in ImageLiteral().Matches(source))
        {
            if (match.Index > 0 && source[match.Index - 1] == '\\') continue;
            if (Parse(match.Value) is { } image) result.Add((match.Index, match.Length, image));
        }
        return result;
    }

    [GeneratedRegex(@"<img\b(?:[^>""']|""[^""]*""|'[^']*')*>|!\[(?:\\.|[^\]\\])*\]\(\s*(?:<[^>\n]*>|[^\s)]+)(?:\s+(?:""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'))?\s*\)", RegexOptions.IgnoreCase)]
    private static partial Regex ImageLiteral();
}
