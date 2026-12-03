using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;

namespace Zerus.Core.Search;

/// <summary>A match on a 1-based PDF page; <see cref="Start"/>/<see cref="Length"/>
/// are UTF-16 offsets into that page's extracted text.</summary>
public readonly record struct PdfMatch(int Page, int Start, int Length);

/// <summary>How <see cref="PdfFind.ReadPages"/> went.</summary>
public enum PdfPagesStatus { Ready, Locked, Unreadable }

/// <summary>Every page's text, or why there is none.</summary>
public sealed record PdfPages(PdfPagesStatus Status, IReadOnlyList<string> Texts);

/// <summary>
/// "Find in PDF" for the PDF reader (macOS <c>MacPDFReader.search</c>): the
/// query and each page are NFKD-normalized, folded to lower case unless Match
/// case is on, and runs of whitespace (the ECMAScript set) become one space,
/// so results match the desktop's search. Matches map back to the page's
/// original text. Page text comes from PdfPig (the Mac uses PDFKit's
/// <c>PDFPage.string</c>); encrypted PDFs need their password.
/// </summary>
public static class PdfFind
{
    /// <summary>12 s to read every page's text.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(12);

    public static bool IsWhitespace(int scalar) => scalar is (>= 0x09 and <= 0x0D) or 0x20 or 0xA0 or 0x1680 or (>= 0x2000 and <= 0x200A) or 0x2028 or 0x2029 or 0x202F or 0x205F or 0x3000 or 0xFEFF;

    public static string NormalizeQuery(string query, bool matchCase)
    {
        var decomposed = query.Normalize(NormalizationForm.FormKD);
        var folded = matchCase ? decomposed : decomposed.ToLowerInvariant();
        var result = new StringBuilder(folded.Length);
        var space = false;
        foreach (var rune in folded.EnumerateRunes())
        {
            if (IsWhitespace(rune.Value))
            {
                if (!space) result.Append(' ');
                space = true;
            }
            else
            {
                result.Append(rune.ToString());
                space = false;
            }
        }
        return result.ToString();
    }

    /// <summary>A query worth searching: something other than spaces.</summary>
    public static bool IsSearchable(string needle) => needle.Any(character => character != ' ');

    /// <summary>The ranges of <paramref name="text"/> that match a needle from <see cref="NormalizeQuery"/>.</summary>
    public static List<(int Start, int Length)> Matches(string text, string needle, bool matchCase, CancellationToken cancellation = default)
    {
        var result = new List<(int Start, int Length)>();
        if (!IsSearchable(needle)) return result;
        var normalized = new StringBuilder(text.Length);
        var starts = new List<int>(text.Length);
        var ends = new List<int>(text.Length);
        int offset = 0, processed = 0;
        var space = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (processed++ % 1024 == 0) cancellation.ThrowIfCancellationRequested();
            var end = offset + rune.Utf16SequenceLength;
            var decomposed = rune.ToString().Normalize(NormalizationForm.FormKD);
            var folded = matchCase ? decomposed : decomposed.ToLowerInvariant();
            foreach (var part in folded.EnumerateRunes())
            {
                var whitespace = IsWhitespace(part.Value);
                if (!whitespace || !space)
                {
                    var units = whitespace ? " " : part.ToString();
                    foreach (var unit in units)
                    {
                        normalized.Append(unit);
                        starts.Add(offset);
                        ends.Add(end);
                    }
                }
                space = whitespace;
            }
            offset = end;
        }
        var haystack = normalized.ToString();
        var cursor = 0;
        while (cursor < haystack.Length)
        {
            cancellation.ThrowIfCancellationRequested();
            var found = haystack.IndexOf(needle, cursor, StringComparison.Ordinal);
            if (found < 0) break;
            var start = starts[found];
            result.Add((start, ends[found + needle.Length - 1] - start));
            cursor = found + needle.Length;
        }
        return result;
    }

    /// <summary>Every match of <paramref name="query"/>, page by page.</summary>
    public static List<PdfMatch> Search(IReadOnlyList<string> pages, string query, bool matchCase, CancellationToken cancellation = default)
    {
        var needle = NormalizeQuery(query, matchCase);
        var result = new List<PdfMatch>();
        if (!IsSearchable(needle)) return result;
        for (var index = 0; index < pages.Count; index++)
        {
            foreach (var (start, length) in Matches(pages[index], needle, matchCase, cancellation))
            {
                result.Add(new PdfMatch(index + 1, start, length));
            }
        }
        return result;
    }

    /// <summary>The Mac's status line: "Searching… n matches", "No matches", "i of n" (empty without a query).</summary>
    public static string Status(bool searching, bool hasQuery, int count, int index)
    {
        if (searching) return $"Searching… {count} matches";
        if (!hasQuery) return string.Empty;
        return count == 0 ? "No matches" : $"{index + 1} of {count}";
    }

    /// <summary>The text of every page. An encrypted PDF whose (empty or given)
    /// password does not open it is <see cref="PdfPagesStatus.Locked"/>.</summary>
    public static PdfPages ReadPages(string path, string? password = null, CancellationToken cancellation = default)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var texts = new List<string>();
        try
        {
            var options = new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true };
            if (!string.IsNullOrEmpty(password)) options.Password = password;
            using var document = PdfDocument.Open(path, options);
            var characters = 0L;
            for (var number = 1; number <= document.NumberOfPages; number++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (clock.Elapsed > Timeout) return new PdfPages(PdfPagesStatus.Unreadable, []);
                var text = ContentOrderTextExtractor.GetText(document.GetPage(number));
                characters += text.Length;
                if (characters > 4L * PdfText.MaxCharacters) return new PdfPages(PdfPagesStatus.Unreadable, []);
                texts.Add(text);
            }
        }
        catch (PdfDocumentEncryptedException)
        {
            return new PdfPages(PdfPagesStatus.Locked, []);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or UglyToad.PdfPig.Core.PdfDocumentFormatException or UglyToad.PdfPig.Core.PdfDocumentStackDepthException or UglyToad.PdfPig.Fonts.InvalidFontFormatException or UglyToad.PdfPig.Fonts.CorruptCompressedDataException or InvalidOperationException or ArgumentException or IndexOutOfRangeException or NullReferenceException or InvalidCastException or KeyNotFoundException or FormatException or OverflowException or NotSupportedException or EndOfStreamException)
        {
            return new PdfPages(PdfPagesStatus.Unreadable, []);
        }
        return new PdfPages(PdfPagesStatus.Ready, texts);
    }
}
