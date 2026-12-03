using System.Diagnostics;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;

namespace Zerus.Core.Search;

/// <summary>
/// PDF text for Search Everything (macOS <c>MacFileSearchIndex.read</c> with
/// PDFKit): every page's text joined with a blank line, at most
/// <see cref="MaxCharacters"/>, read within <see cref="Timeout"/>. Parsing is
/// managed code (PdfPig), so a malformed file can only fail, not run code.
/// </summary>
public static class PdfText
{
    /// <summary>2 MB of extracted text per file.</summary>
    public const int MaxCharacters = 2 * 1024 * 1024;

    /// <summary>12 s per file.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(12);

    /// <summary>A PDF by extension or by its <c>%PDF-</c> signature.</summary>
    public static bool IsPdf(string path)
    {
        if (path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> head = stackalloc byte[5];
            return stream.ReadAtLeast(head, 5, throwOnEndOfStream: false) == 5 && head.SequenceEqual("%PDF-"u8);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The text, or a <see cref="SearchFileException"/> whose message
    /// says why only the filename is searchable.</summary>
    public static string Extract(string path, CancellationToken cancellation = default)
    {
        var clock = Stopwatch.StartNew();
        var text = new StringBuilder();
        try
        {
            using var document = PdfDocument.Open(path, new ParsingOptions { UseLenientParsing = true, SkipMissingFonts = true });
            for (var number = 1; number <= document.NumberOfPages; number++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (clock.Elapsed > Timeout) throw new SearchFileException("reading the PDF took longer than 12 seconds.");
                var page = ContentOrderTextExtractor.GetText(document.GetPage(number));
                if (text.Length > 0 && page.Length > 0) text.Append("\n\n");
                text.Append(page);
                if (text.Length > MaxCharacters) throw new SearchFileException("extracted text exceeds 2 MB.");
            }
        }
        catch (PdfDocumentEncryptedException)
        {
            throw new SearchFileException("unlock the PDF to search its text.");
        }
        catch (Exception error) when (error is UglyToad.PdfPig.Core.PdfDocumentFormatException or UglyToad.PdfPig.Core.PdfDocumentStackDepthException or UglyToad.PdfPig.Fonts.InvalidFontFormatException or UglyToad.PdfPig.Fonts.CorruptCompressedDataException or InvalidOperationException or ArgumentException or IndexOutOfRangeException or NullReferenceException or InvalidCastException or KeyNotFoundException or FormatException or OverflowException or NotSupportedException or EndOfStreamException)
        {
            throw new SearchFileException("the PDF could not be opened.");
        }
        return text.ToString();
    }
}

/// <summary>Why a file's content is not searchable (the message follows "Filename only: ").</summary>
public sealed class SearchFileException(string message) : Exception(message);
