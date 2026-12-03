using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Zerus.Core.Search;

// The PDF standard security handler (revision 3) is defined with MD5 and RC4;
// the test writes an encrypted fixture, it does not protect anything.
#pragma warning disable CA5351

namespace Zerus.Core.Tests;

public sealed class PdfFindTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-pdf-find-{Guid.CreateVersion7()}");

    public PdfFindTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void MatchCaseDistinguishesLetters()
    {
        var pages = new[] { "Zerus notes and zerus files", "ZERUS" };
        Assert.Equal(3, PdfFind.Search(pages, "zerus", matchCase: false).Count);
        var exact = PdfFind.Search(pages, "zerus", matchCase: true);
        Assert.Equal([new PdfMatch(1, 16, 5)], exact);
        Assert.Equal([new PdfMatch(2, 0, 5)], PdfFind.Search(pages, "ZERUS", matchCase: true));
    }

    [Fact]
    public void WhitespaceRunsAndCompatibilityFormsMatchLikeTheMac()
    {
        // A line break and a no-break space match one typed space; "ﬁ" (U+FB01) matches "fi".
        var text = "first\n  line ﬁle";
        var needle = PdfFind.NormalizeQuery("FIRST  line", matchCase: false);
        Assert.Equal("first line", needle);
        Assert.Equal([(0, 12)], PdfFind.Matches(text, needle, matchCase: false));
        var ligature = PdfFind.Matches(text, PdfFind.NormalizeQuery("file", false), matchCase: false);
        Assert.Equal([(13, 3)], ligature);
    }

    [Fact]
    public void RangesPointAtOriginalSurrogatePairsAndDecomposedLetters()
    {
        var text = "a😀b Café";
        Assert.Equal([(1, 3)], PdfFind.Matches(text, PdfFind.NormalizeQuery("😀b", true), true));
        // "é" decomposes to e + U+0301: matching "cafe" covers the whole letter.
        Assert.Equal([(5, 4)], PdfFind.Matches(text, PdfFind.NormalizeQuery("cafe", false), false));
    }

    [Fact]
    public void BlankQueriesFindNothingAndStatusMatchesTheMac()
    {
        Assert.Empty(PdfFind.Search(["  "], "   ", false));
        Assert.Empty(PdfFind.Search(["text"], string.Empty, false));
        Assert.Equal(string.Empty, PdfFind.Status(false, false, 0, -1));
        Assert.Equal("No matches", PdfFind.Status(false, true, 0, -1));
        Assert.Equal("2 of 5", PdfFind.Status(false, true, 5, 1));
        Assert.Equal("Searching… 3 matches", PdfFind.Status(true, true, 3, 0));
    }

    [Fact]
    public void ReadsPagesOfAPlainPdf()
    {
        var path = Write("Plain.pdf", Pdf(null, "Alpha page", "Beta page"));
        var pages = PdfFind.ReadPages(path);
        Assert.Equal(PdfPagesStatus.Ready, pages.Status);
        Assert.Equal(2, pages.Texts.Count);
        Assert.Equal([new PdfMatch(2, 0, 4)], PdfFind.Search(pages.Texts, "Beta", true));
    }

    [Fact]
    public void EncryptedPdfNeedsItsPassword()
    {
        var path = Write("Secret.pdf", Pdf("letmein", "Hidden Text"));
        Assert.Equal(PdfPagesStatus.Locked, PdfFind.ReadPages(path).Status);
        Assert.Equal(PdfPagesStatus.Locked, PdfFind.ReadPages(path, "wrong").Status);
        var unlocked = PdfFind.ReadPages(path, "letmein");
        Assert.Equal(PdfPagesStatus.Ready, unlocked.Status);
        Assert.Equal([new PdfMatch(1, 7, 4)], PdfFind.Search(unlocked.Texts, "Text", true));
        Assert.Empty(PdfFind.Search(unlocked.Texts, "text", true));
    }

    [Fact]
    public void CorruptPdfIsUnreadable() =>
        Assert.Equal(PdfPagesStatus.Unreadable, PdfFind.ReadPages(Write("Broken.pdf", Encoding.ASCII.GetBytes("%PDF-1.4\nnot a pdf"))).Status);

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static readonly byte[] Padding = Convert.FromHexString("28BF4E5E4E758A4164004E56FFFA01082E2E00B6D0683E802F0CA9FE6453697A");

    /// <summary>A minimal PDF, one Helvetica line per page; with a user password it
    /// is encrypted with the standard security handler (RC4, 128-bit, revision 3).</summary>
    internal static byte[] Pdf(string? password, params string[] pages)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [" + string.Join(" ", pages.Select((_, i) => $"{4 + i * 2} 0 R")) + $"] /Count {pages.Length} >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        var id = Enumerable.Range(1, 16).Select(value => (byte)value).ToArray();
        byte[]? key = null;
        string encrypt = string.Empty;
        const int permissions = -4;
        if (password is not null)
        {
            var owner = Pad("owner");
            var hash = MD5.HashData(owner);
            for (var i = 0; i < 50; i++) hash = MD5.HashData(hash);
            var o = Pad(password);
            for (var i = 0; i < 20; i++) o = Rc4(hash.Select(b => (byte)(b ^ i)).ToArray(), o);
            key = MD5.HashData([.. Pad(password), .. o, .. BitConverter.GetBytes(permissions), .. id]);
            for (var i = 0; i < 50; i++) key = MD5.HashData(key);
            var u = MD5.HashData([.. Padding, .. id]);
            for (var i = 0; i < 20; i++) u = Rc4(key.Select(b => (byte)(b ^ i)).ToArray(), u);
            u = [.. u, .. new byte[16]];
            encrypt = $" /Encrypt {3 + pages.Length * 2 + 1} 0 R";
            var pageObjects = new List<string>();
            foreach (var (text, i) in pages.Select((text, i) => (text, i)))
            {
                var stream = Encoding.Latin1.GetString(Rc4(ObjectKey(key, 5 + i * 2), Encoding.Latin1.GetBytes($"BT /F1 18 Tf 72 720 Td ({text}) Tj ET")));
                pageObjects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents {5 + i * 2} 0 R >>");
                pageObjects.Add($"<< /Length {stream.Length} >>\nstream\n{stream}\nendstream");
            }
            objects.AddRange(pageObjects);
            objects.Add($"<< /Filter /Standard /V 2 /R 3 /Length 128 /O <{Convert.ToHexString(o)}> /U <{Convert.ToHexString(u)}> /P {permissions} >>");
        }
        else
        {
            foreach (var (text, i) in pages.Select((text, i) => (text, i)))
            {
                var stream = $"BT /F1 18 Tf 72 720 Td ({text}) Tj ET";
                objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents {5 + i * 2} 0 R >>");
                objects.Add($"<< /Length {stream.Length} >>\nstream\n{stream}\nendstream");
            }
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
        var hexId = Convert.ToHexString(id);
        output.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R{encrypt} /ID [<{hexId}> <{hexId}>] >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(output.ToString());
    }

    private static byte[] Pad(string password)
    {
        var bytes = Encoding.Latin1.GetBytes(password);
        return [.. bytes.Take(32), .. Padding.Take(32 - Math.Min(32, bytes.Length))];
    }

    private static byte[] ObjectKey(byte[] key, int number) =>
        MD5.HashData([.. key, (byte)number, (byte)(number >> 8), (byte)(number >> 16), 0, 0]);

    private static byte[] Rc4(byte[] key, byte[] data)
    {
        var s = Enumerable.Range(0, 256).Select(value => (byte)value).ToArray();
        for (int i = 0, j = 0; i < 256; i++)
        {
            j = (j + s[i] + key[i % key.Length]) & 0xFF;
            (s[i], s[j]) = (s[j], s[i]);
        }
        var result = new byte[data.Length];
        for (int n = 0, i = 0, j = 0; n < data.Length; n++)
        {
            i = (i + 1) & 0xFF;
            j = (j + s[i]) & 0xFF;
            (s[i], s[j]) = (s[j], s[i]);
            result[n] = (byte)(data[n] ^ s[(s[i] + s[j]) & 0xFF]);
        }
        return result;
    }
}
