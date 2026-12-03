using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Zerus.Core.Editing;

/// <summary>
/// SVG images for Insert image and previews (MacImagePixels.decode): an SVG
/// is recognised by its <c>&lt;svg</c> root (after an optional XML
/// declaration and comments) and sized from its width/height or viewBox,
/// within the same limits as other images (16,384 pixels per side, 40
/// megapixels, 50 MB). Nothing in the file is run or fetched.
/// </summary>
public static partial class SvgImage
{
    public const int MaxBytes = 50 * 1024 * 1024;

    [GeneratedRegex(@"^(?:<\?xml[^>]*>\s*)?(?:<!--.*?-->\s*)*(?:<!DOCTYPE[^>]*>\s*)?(?:<!--.*?-->\s*)*<svg\b", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Root();

    [GeneratedRegex(@"<svg\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Tag();

    [GeneratedRegex(@"\b(width|height|viewBox)\s*=\s*(""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase)]
    private static partial Regex Attribute();

    /// <summary>Whether the bytes are an SVG document.</summary>
    public static bool IsSvg(ReadOnlySpan<byte> bytes)
    {
        var prefix = Encoding.UTF8.GetString(bytes[..Math.Min(bytes.Length, 16_384)]).TrimStart('﻿', ' ', '\t', '\r', '\n');
        return Root().IsMatch(prefix);
    }

    /// <summary>The SVG's natural size in pixels, or null when it isn't an SVG,
    /// has no usable size, or exceeds the image limits. An SVG without a size
    /// defaults to 300×150, as browsers draw it.</summary>
    public static (double Width, double Height)? Size(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty || bytes.Length > MaxBytes || !IsSvg(bytes)) return null;
        var text = Encoding.UTF8.GetString(bytes[..Math.Min(bytes.Length, 65_536)]);
        if (Tag().Match(text) is not { Success: true } tag) return null;
        double? width = null, height = null;
        (double W, double H)? box = null;
        foreach (Match attribute in Attribute().Matches(tag.Value))
        {
            var value = attribute.Groups[3].Success ? attribute.Groups[3].Value : attribute.Groups[4].Value;
            switch (attribute.Groups[1].Value.ToLowerInvariant())
            {
                case "width": width = Length(value); break;
                case "height": height = Length(value); break;
                case "viewbox":
                    var parts = value.Split([' ', ',', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 4
                        && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var w)
                        && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var h)
                        && w > 0 && h > 0)
                    {
                        box = (w, h);
                    }
                    break;
            }
        }
        (double W, double H) size = (width, height, box) switch
        {
            ({ } w, { } h, _) => (w, h),
            ({ } w, null, { } b) => (w, w * b.H / b.W),
            (null, { } h, { } b) => (h * b.W / b.H, h),
            (null, null, { } b) => (b.W, b.H),
            _ => (300, 150),
        };
        if (!double.IsFinite(size.W) || !double.IsFinite(size.H) || size.W <= 0 || size.H <= 0
            || size.W > 16_384 || size.H > 16_384 || size.W * size.H > 40_000_000)
        {
            return null;
        }
        return (Math.Max(1, Math.Round(size.W)), Math.Max(1, Math.Round(size.H)));
    }

    /// <summary>An absolute length in pixels (px, pt, in, cm, mm or unitless); percentages and em have none.</summary>
    private static double? Length(string value)
    {
        value = value.Trim();
        var units = new (string Suffix, double Factor)[] { ("px", 1), ("pt", 96 / 72.0), ("in", 96), ("cm", 96 / 2.54), ("mm", 96 / 25.4) };
        var factor = 1.0;
        foreach (var (suffix, scale) in units)
        {
            if (value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                value = value[..^suffix.Length].Trim();
                factor = scale;
                break;
            }
        }
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number > 0 ? number * factor : null;
    }
}
