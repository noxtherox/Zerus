using System.Text;
using Zerus.Core.Search;

namespace Zerus.Core.Tests;

public sealed class PdfHighlightsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-pdf-highlights-{Guid.CreateVersion7()}");

    public PdfHighlightsTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void AMatchIsBoxedWhereItsLettersSitOnThePage()
    {
        // Helvetica 18 pt at x 72, baseline 720 on a 612 × 792 page.
        var path = Write("Plain.pdf", PdfFindTests.Pdf(null, "Alpha page", "Beta page"));
        var pages = PdfFind.ReadPages(path);
        var matches = PdfFind.Search(pages.Texts, "page", matchCase: false);
        Assert.Equal(2, matches.Count);
        var boxes = PdfHighlights.Locate(path, null, pages.Texts, matches);
        Assert.NotNull(boxes);
        foreach (var match in boxes)
        {
            var box = Assert.Single(match);
            Assert.InRange(box.Left * 612, 110, 140);
            Assert.InRange((box.Left + box.Width) * 612, 140, 200);
            // The glyphs sit just above the baseline (792 − 720 = 72 pt from the top).
            Assert.InRange(box.Top * 792, 50, 72);
            Assert.InRange((box.Top + box.Height) * 792, 68, 80);
        }
        // "Alpha" starts at the left margin.
        var alpha = PdfHighlights.Locate(path, null, pages.Texts, PdfFind.Search(pages.Texts, "Alpha", true))!;
        Assert.InRange(Assert.Single(alpha[0]).Left * 612, 71, 74);
    }

    [Fact]
    public void RotatedPagesMapToTheDisplayedOrientation()
    {
        var bytes = Encoding.Latin1.GetString(PdfFindTests.Pdf(null, "Turned text"));
        var path = Write("Rotated.pdf", Encoding.Latin1.GetBytes(bytes.Replace("/MediaBox [0 0 612 792]", "/MediaBox [0 0 612 792] /Rotate 90", StringComparison.Ordinal)));
        var pages = PdfFind.ReadPages(path);
        var boxes = PdfHighlights.Locate(path, null, pages.Texts, PdfFind.Search(pages.Texts, "Turned", true))!;
        var box = Assert.Single(boxes[0]);
        // Rotated 90° clockwise: the line near the page's top now runs down its right side.
        Assert.True(box.Left > 0.85, box.ToString());
        Assert.InRange(box.Top, 0.1, 0.2);
        Assert.True(box.Height > box.Width, box.ToString());
    }

    [Fact]
    public void EncryptedPdfsNeedTheirPasswordAndChangedTextIsRefused()
    {
        var path = Write("Secret.pdf", PdfFindTests.Pdf("letmein", "Hidden Text"));
        var pages = PdfFind.ReadPages(path, "letmein");
        var matches = PdfFind.Search(pages.Texts, "Text", true);
        Assert.Null(PdfHighlights.Locate(path, null, pages.Texts, matches));
        Assert.Single(PdfHighlights.Locate(path, "letmein", pages.Texts, matches)![0]);
        Assert.Null(PdfHighlights.Locate(path, "letmein", ["Other text"], matches));
    }
}
