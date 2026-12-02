using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Zerus.Core.Export;

/// <summary>Port of <c>NativeImageMarkup</c>
/// (packages/apple/Markdown/Sources/ZerusMarkdown/NativeImageMarkup.swift):
/// an image occurrence's reference, caption, title and optional size, from
/// Markdown <c>![caption|120](path)</c> or an image-only HTML fragment.</summary>
internal sealed partial record ImageMarkup(string Reference, string Caption, string Title = "", int? Width = null, int? Height = null)
{
    [GeneratedRegex(@"\|([0-9]+)$")]
    private static partial Regex WidthSuffix();

    [GeneratedRegex(@"<img\b(?:[^>""']|""[^""]*""|'[^']*')*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HtmlImage();

    [GeneratedRegex(@"\G[\s/]*(?:([^\s""'>/=]+)(?:\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s""'=<>`]+)))?)?", RegexOptions.Singleline)]
    private static partial Regex Attribute();

    /// <summary><c>init(_ image: Markdown.Image)</c>: a trailing <c>|120</c> in
    /// the caption is the legacy width syntax.</summary>
    public static ImageMarkup FromMarkdown(string source, string caption, string title)
    {
        var markup = new ImageMarkup(source, caption, title);
        if (WidthSuffix().Match(caption) is { Success: true } match
            && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value is >= 1 and <= 8192)
        {
            markup = markup with { Width = value, Caption = caption[..match.Index] };
        }
        return markup;
    }

    /// <summary><c>init?(html:)</c>: one <c>img</c> element with only
    /// src/alt/title/width/height attributes and whole-number sizes 1–8192.</summary>
    public static ImageMarkup? FromHtml(string html)
    {
        var trimmed = html.Trim();
        if (!trimmed.StartsWith("<img", StringComparison.OrdinalIgnoreCase) || HtmlImage().Match(trimmed) is not { Success: true, Index: 0 } tag || tag.Length != trimmed.Length)
        {
            return null;
        }
        var inner = trimmed[4..^1];
        if (inner.Length > 0 && !char.IsWhiteSpace(inner[0]) && inner[0] != '/') return null;
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        var position = 0;
        while (position < inner.Length)
        {
            var match = Attribute().Match(inner, position);
            if (!match.Success || match.Length == 0)
            {
                if (inner[position..].Trim().Trim('/').Length > 0) return null;
                break;
            }
            position += match.Length;
            if (!match.Groups[1].Success) continue;
            var name = match.Groups[1].Value.ToLowerInvariant();
            if (name is not ("src" or "alt" or "title" or "width" or "height")) return null;
            var value = match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Success ? match.Groups[3].Value : match.Groups[4].Value;
            attributes.TryAdd(name, WebUtility.HtmlDecode(value));
        }
        if (!attributes.TryGetValue("src", out var reference) || reference.Length == 0) return null;
        int? Dimension(string name)
        {
            if (!attributes.TryGetValue(name, out var text)) return null;
            return int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= 8192 ? number : -1;
        }
        var width = Dimension("width");
        var height = Dimension("height");
        if (width == -1 || height == -1) return null;
        return new ImageMarkup(reference, attributes.GetValueOrDefault("alt", string.Empty), attributes.GetValueOrDefault("title", string.Empty), width, height);
    }

    /// <summary><c>htmlImages(in:)</c>: the images of a fragment that holds
    /// nothing but images and whitespace; otherwise none.</summary>
    public static List<ImageMarkup> HtmlImages(string source)
    {
        var images = new List<ImageMarkup>();
        var cursor = 0;
        foreach (Match match in HtmlImage().Matches(source))
        {
            if (source[cursor..match.Index].Trim().Length > 0 || FromHtml(match.Value) is not { } image) return [];
            images.Add(image);
            cursor = match.Index + match.Length;
        }
        return source[cursor..].Trim().Length > 0 ? [] : images;
    }

    public static (double Width, double Height) DisplaySize(int? width, int? height, double naturalWidth, double naturalHeight)
    {
        var ratio = Math.Max(0.001, naturalWidth) / Math.Max(0.001, naturalHeight);
        var resolved = width.HasValue ? width.Value : height.HasValue ? height.Value * ratio : naturalWidth;
        return (Math.Max(1, resolved), Math.Max(1, height.HasValue ? height.Value : resolved / ratio));
    }
}

/// <summary>Reads an image's format and pixel size from its header, so an
/// export never decodes (or is fooled by) a huge bitmap. Stands in for the
/// ImageIO metadata check the Apple apps make before thumbnailing.</summary>
internal static class ImageProbe
{
    public sealed record Info(string MediaType, string Extension, int Width, int Height);

    public static Info? Read(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 24 && data[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) && data[12..16].SequenceEqual("IHDR"u8))
        {
            return new Info("image/png", "png", (int)Math.Min(BigEndian(data[16..20]), int.MaxValue), (int)Math.Min(BigEndian(data[20..24]), int.MaxValue));
        }
        if (data.Length >= 10 && (data[..6].SequenceEqual("GIF87a"u8) || data[..6].SequenceEqual("GIF89a"u8)))
        {
            return new Info("image/gif", "gif", data[6] | data[7] << 8, data[8] | data[9] << 8);
        }
        if (data.Length >= 26 && data[0] == 'B' && data[1] == 'M')
        {
            var width = BitConverter.ToInt32(data[18..22]);
            var height = BitConverter.ToInt32(data[22..26]);
            return new Info("image/bmp", "bmp", Math.Abs(width), Math.Abs(height));
        }
        if (data.Length >= 30 && data[..4].SequenceEqual("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8))
        {
            return WebP(data);
        }
        if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0xD8)
        {
            return Jpeg(data);
        }
        return null;
    }

    private static uint BigEndian(ReadOnlySpan<byte> bytes) => (uint)(bytes[0] << 24 | bytes[1] << 16 | bytes[2] << 8 | bytes[3]);

    private static Info? WebP(ReadOnlySpan<byte> data)
    {
        var chunk = data[12..16];
        if (chunk.SequenceEqual("VP8X"u8))
        {
            return new Info("image/webp", "webp", 1 + (data[24] | data[25] << 8 | data[26] << 16), 1 + (data[27] | data[28] << 8 | data[29] << 16));
        }
        if (chunk.SequenceEqual("VP8 "u8) && data[23] == 0x9D && data[24] == 0x01 && data[25] == 0x2A)
        {
            return new Info("image/webp", "webp", (data[26] | data[27] << 8) & 0x3FFF, (data[28] | data[29] << 8) & 0x3FFF);
        }
        if (chunk.SequenceEqual("VP8L"u8) && data[20] == 0x2F)
        {
            var bits = (uint)(data[21] | data[22] << 8 | data[23] << 16 | data[24] << 24);
            return new Info("image/webp", "webp", (int)(bits & 0x3FFF) + 1, (int)(bits >> 14 & 0x3FFF) + 1);
        }
        return null;
    }

    private static Info? Jpeg(ReadOnlySpan<byte> data)
    {
        var orientation = 1;
        var position = 2;
        while (position + 4 <= data.Length)
        {
            if (data[position] != 0xFF) return null;
            var marker = data[position + 1];
            if (marker == 0xFF) { position++; continue; }
            if (marker is 0xD8 or 0x01 or >= 0xD0 and <= 0xD7) { position += 2; continue; }
            if (marker is 0xD9 or 0xDA) return null;
            var length = data[position + 2] << 8 | data[position + 3];
            if (length < 2 || position + 2 + length > data.Length) return null;
            var segment = data.Slice(position + 4, length - 2);
            if (marker == 0xE1) orientation = ExifOrientation(segment) ?? orientation;
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC && segment.Length >= 5)
            {
                var height = segment[1] << 8 | segment[2];
                var width = segment[3] << 8 | segment[4];
                // Orientations 5–8 rotate a quarter turn: the displayed size swaps.
                return orientation >= 5 ? new Info("image/jpeg", "jpeg", height, width) : new Info("image/jpeg", "jpeg", width, height);
            }
            position += 2 + length;
        }
        return null;
    }

    private static int? ExifOrientation(ReadOnlySpan<byte> segment)
    {
        if (segment.Length < 14 || !segment[..6].SequenceEqual("Exif\0\0"u8)) return null;
        var tiff = segment[6..];
        var little = tiff[0] == 'I';
        int Read16(ReadOnlySpan<byte> s, int at) => little ? s[at] | s[at + 1] << 8 : s[at] << 8 | s[at + 1];
        int Read32(ReadOnlySpan<byte> s, int at) => little ? s[at] | s[at + 1] << 8 | s[at + 2] << 16 | s[at + 3] << 24 : s[at] << 24 | s[at + 1] << 16 | s[at + 2] << 8 | s[at + 3];
        var directory = Read32(tiff, 4);
        if (directory < 8 || directory + 2 > tiff.Length) return null;
        var count = Read16(tiff, directory);
        for (var index = 0; index < count; index++)
        {
            var entry = directory + 2 + index * 12;
            if (entry + 12 > tiff.Length) return null;
            if (Read16(tiff, entry) == 0x0112)
            {
                var value = Read16(tiff, entry + 8);
                return value is >= 1 and <= 8 ? value : null;
            }
        }
        return null;
    }
}
