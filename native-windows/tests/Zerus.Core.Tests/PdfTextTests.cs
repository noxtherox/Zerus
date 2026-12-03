using System.Globalization;
using System.Text;
using Zerus.Core.Search;

namespace Zerus.Core.Tests;

public sealed class PdfTextTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-pdf-text-{Guid.CreateVersion7()}");

    public PdfTextTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>A minimal PDF with one Helvetica text line per page and a correct xref.</summary>
    private static byte[] Pdf(params string[] pages)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [" + string.Join(" ", pages.Select((_, i) => $"{4 + i * 2} 0 R")) + $"] /Count {pages.Length} >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        foreach (var (text, i) in pages.Select((text, i) => (text, i)))
        {
            var stream = $"BT /F1 18 Tf 72 720 Td ({text}) Tj ET";
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents {5 + i * 2} 0 R >>");
            objects.Add($"<< /Length {stream.Length} >>\nstream\n{stream}\nendstream");
        }
        var output = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(output.Length);
            output.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = output.Length;
        output.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) output.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        output.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(output.ToString());
    }

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void ExtractsEveryPageInOrder()
    {
        var text = PdfText.Extract(Write("Report.pdf", Pdf("Zerus PDF page one", "Second page searchable")));
        Assert.Contains("Zerus PDF page one", text, StringComparison.Ordinal);
        Assert.Contains("Second page searchable", text, StringComparison.Ordinal);
        Assert.True(text.IndexOf("page one", StringComparison.Ordinal) < text.IndexOf("Second page", StringComparison.Ordinal));
    }

    [Fact]
    public void RecognisesPdfBySignatureWithoutExtension()
    {
        Assert.True(PdfText.IsPdf(Write("scan", Pdf("Hidden"))));
        Assert.False(PdfText.IsPdf(Write("notes.bin", Encoding.ASCII.GetBytes("plain text"))));
    }

    [Fact]
    public void CorruptFileIsFilenameOnly()
    {
        var error = Assert.Throws<SearchFileException>(() => PdfText.Extract(Write("Broken.pdf", Encoding.ASCII.GetBytes("%PDF-1.4\nthis is not a pdf"))));
        Assert.Equal("the PDF could not be opened.", error.Message);
    }

    [Fact]
    public void HonoursCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => PdfText.Extract(Write("Report.pdf", Pdf("One")), cancellation.Token));
    }
}
