using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;

namespace Zerus.Core.Search;

/// <summary>A highlight on a displayed page, as fractions of the page's
/// width and height from its top-left corner (after /Rotate), so any
/// renderer's page size maps it.</summary>
public readonly record struct PdfBox(double Left, double Top, double Width, double Height);

/// <summary>
/// Where "Find in PDF" matches sit on their pages (the Mac's PDFKit
/// selections, highlighted by <c>MacPDFReader</c>). A match is a range of
/// the page text <see cref="PdfFind.ReadPages"/> extracted; the text is
/// aligned with the page's letters (the extractor adds only whitespace
/// between them) and each match becomes one box per line, in crop-box
/// fractions. Letters that can't be aligned are left out rather than
/// guessed, so a highlight never covers the wrong text.
/// </summary>
public static class PdfHighlights
{
    /// <summary>Boxes for each match, in the order of <paramref name="matches"/>
    /// (an empty list when a match couldn't be located). Null when the
    /// file can't be read or its text no longer matches <paramref name="texts"/>.</summary>
    public static List<List<PdfBox>>? Locate(string path, string? password, IReadOnlyList<string> texts, IReadOnlyList<PdfMatch> matches, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(texts);
        ArgumentNullException.ThrowIfNull(matches);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = matches.Select(_ => new List<PdfBox>()).ToList();
        try
        {
            var options = new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true };
            if (!string.IsNullOrEmpty(password)) options.Password = password;
            using var document = PdfDocument.Open(path, options);
            foreach (var group in matches.Select((match, index) => (match, index)).GroupBy(item => item.match.Page))
            {
                cancellation.ThrowIfCancellationRequested();
                if (clock.Elapsed > PdfFind.Timeout) return null;
                if (group.Key < 1 || group.Key > document.NumberOfPages || group.Key > texts.Count) continue;
                var page = document.GetPage(group.Key);
                var text = ContentOrderTextExtractor.GetText(page);
                if (!string.Equals(text, texts[group.Key - 1], StringComparison.Ordinal)) return null;
                var letters = page.Letters;
                var map = Align(text, letters);
                var frame = Frame(page);
                foreach (var (match, index) in group)
                {
                    result[index] = Boxes(letters, map, match, frame);
                }
            }
        }
        catch (PdfDocumentEncryptedException)
        {
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or UglyToad.PdfPig.Core.PdfDocumentFormatException or UglyToad.PdfPig.Core.PdfDocumentStackDepthException or UglyToad.PdfPig.Fonts.InvalidFontFormatException or UglyToad.PdfPig.Fonts.CorruptCompressedDataException or InvalidOperationException or ArgumentException or IndexOutOfRangeException or NullReferenceException or InvalidCastException or KeyNotFoundException or FormatException or OverflowException or NotSupportedException or EndOfStreamException)
        {
            return null;
        }
        return result;
    }

    /// <summary>For each UTF-16 unit of <paramref name="text"/>, the letter it
    /// came from (-1 for added whitespace or a unit that doesn't align).</summary>
    internal static int[] Align(string text, IReadOnlyList<Letter> letters)
    {
        var map = new int[text.Length];
        Array.Fill(map, -1);
        int letter = 0, unit = 0;
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (char.IsWhiteSpace(character)) continue;
            while (letter < letters.Count && (string.IsNullOrEmpty(letters[letter].Value) || unit >= letters[letter].Value.Length || string.IsNullOrWhiteSpace(letters[letter].Value)))
            {
                letter++;
                unit = 0;
            }
            if (letter >= letters.Count) break;
            if (letters[letter].Value[unit] != character)
            {
                // Resynchronise on a nearby letter that starts with this character.
                var next = -1;
                for (var ahead = letter + 1; ahead < Math.Min(letters.Count, letter + 9); ahead++)
                {
                    if (letters[ahead].Value is { Length: > 0 } value && value[0] == character)
                    {
                        next = ahead;
                        break;
                    }
                }
                if (next < 0) continue;
                letter = next;
                unit = 0;
            }
            map[index] = letter;
            unit++;
            if (unit >= letters[letter].Value.Length)
            {
                letter++;
                unit = 0;
            }
        }
        return map;
    }

    /// <summary>The displayed page: PdfPig already places letters after /Rotate,
    /// in a space as wide and tall as the displayed page (origin bottom-left);
    /// an unrotated page's crop box may start away from the origin.</summary>
    private readonly record struct PageFrame(double Left, double Bottom, double Width, double Height);

    private static PageFrame Frame(Page page)
    {
        var rotation = ((page.Rotation.Value % 360) + 360) % 360;
        if (rotation == 0)
        {
            var crop = page.CropBox.Bounds;
            return new PageFrame(crop.Left, crop.Bottom, Math.Max(1, crop.Width), Math.Max(1, crop.Height));
        }
        return new PageFrame(0, 0, Math.Max(1, page.Width), Math.Max(1, page.Height));
    }

    private static List<PdfBox> Boxes(IReadOnlyList<Letter> letters, int[] map, PdfMatch match, PageFrame frame)
    {
        var boxes = new List<PdfBox>();
        double left = 0, right = 0, bottom = 0, top = 0;
        var open = false;
        var seen = new HashSet<int>();
        for (var index = match.Start; index < Math.Min(map.Length, match.Start + match.Length); index++)
        {
            if (map[index] < 0 || !seen.Add(map[index])) continue;
            // Turned text has a rotated rectangle: bound all four corners.
            var glyph = letters[map[index]].BoundingBox;
            var xs = new[] { glyph.BottomLeft.X, glyph.BottomRight.X, glyph.TopLeft.X, glyph.TopRight.X };
            var ys = new[] { glyph.BottomLeft.Y, glyph.BottomRight.Y, glyph.TopLeft.Y, glyph.TopRight.Y };
            var (l, r, b, t) = (xs.Min(), xs.Max(), ys.Min(), ys.Max());
            if (r - l <= 0 || t - b <= 0) continue;
            // A letter continues the open box when it touches it (allowing a
            // word space); otherwise the match goes on in a new line or column.
            var slack = 0.6 * Math.Max(r - l, t - b);
            if (open && (l - slack > right || r + slack < left || b - slack > top || t + slack < bottom))
            {
                boxes.Add(Box(left, right, bottom, top, frame));
                open = false;
            }
            if (!open)
            {
                (left, right, bottom, top) = (l, r, b, t);
                open = true;
            }
            else
            {
                left = Math.Min(left, l);
                right = Math.Max(right, r);
                bottom = Math.Min(bottom, b);
                top = Math.Max(top, t);
            }
        }
        if (open) boxes.Add(Box(left, right, bottom, top, frame));
        return boxes;
    }

    /// <summary>Page-space rectangle → displayed-page fractions (top-left origin).</summary>
    private static PdfBox Box(double left, double right, double bottom, double top, PageFrame frame)
    {
        var x0 = Math.Clamp((left - frame.Left) / frame.Width, 0, 1);
        var x1 = Math.Clamp((right - frame.Left) / frame.Width, 0, 1);
        var y0 = Math.Clamp((frame.Bottom + frame.Height - top) / frame.Height, 0, 1);
        var y1 = Math.Clamp((frame.Bottom + frame.Height - bottom) / frame.Height, 0, 1);
        return new PdfBox(x0, y0, x1 - x0, y1 - y0);
    }
}
