using System.Text;
using Zerus.Core.Links;

namespace Zerus.Core.Tests;

public sealed class TextPreviewTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-text-preview-{Guid.CreateVersion7()}");

    public TextPreviewTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void ValidUtf8IsShownAndTheBomIsDropped()
    {
        Assert.Equal("Olá 😀", TextPreview.Decode(Encoding.UTF8.GetBytes("Olá 😀")));
        Assert.Equal("Notes", TextPreview.Decode([0xEF, 0xBB, 0xBF, .. "Notes"u8]));
        Assert.Equal(string.Empty, TextPreview.Decode([]));
        Assert.Equal("a\0b", TextPreview.Decode("a\0b"u8));
    }

    [Fact]
    public void InvalidUtf8IsUnavailable()
    {
        // Latin-1 "Olá", a lone continuation byte, an overlong "/", a surrogate, UTF-16 with its BOM.
        Assert.Null(TextPreview.Decode([0x4F, 0x6C, 0xE1]));
        Assert.Null(TextPreview.Decode([0x41, 0x80]));
        Assert.Null(TextPreview.Decode([0xC0, 0xAF]));
        Assert.Null(TextPreview.Decode([0xED, 0xA0, 0x80]));
        Assert.Null(TextPreview.Decode([0xFF, 0xFE, 0x41, 0x00]));
        // Only a leading BOM is dropped; an incomplete final sequence of a whole file is invalid.
        Assert.Null(TextPreview.Decode([0xEF, 0xBB, 0xBF, 0xE2, 0x82]));
        Assert.Equal("Text preview unavailable", TextPreview.UnavailableTitle);
        Assert.Equal("Open this file externally to view its encoding.", TextPreview.UnavailableDetail);
    }

    [Fact]
    public void ASequenceCutByTheLimitIsNotInvalid()
    {
        byte[] euro = [0xE2, 0x82, 0xAC];
        Assert.Equal("ab" + TextPreview.TruncatedNote, TextPreview.Decode([.. "ab"u8, euro[0], euro[1]], truncated: true));
        Assert.Equal("ab€" + TextPreview.TruncatedNote, TextPreview.Decode([.. "ab"u8, .. euro], truncated: true));
        Assert.Equal("ab" + TextPreview.TruncatedNote, TextPreview.Decode([.. "ab"u8, 0xF0, 0x9F, 0x98], truncated: true));
        // Invalid bytes before the cut still make the preview unavailable.
        Assert.Null(TextPreview.Decode([0xE1, .. "ab"u8, euro[0]], truncated: true));
    }

    [Fact]
    public void ReadsAtMostTheLimit()
    {
        var small = Path.Combine(_root, "latin1.txt");
        File.WriteAllBytes(small, Encoding.Latin1.GetBytes("Café crème"));
        Assert.Null(TextPreview.Read(small));

        var large = Path.Combine(_root, "large.txt");
        var bytes = new byte[TextPreview.Limit + 10];
        bytes.AsSpan().Fill((byte)'x');
        // "€" straddles the 2 MB limit.
        bytes[TextPreview.Limit - 1] = 0xE2;
        bytes[TextPreview.Limit] = 0x82;
        bytes[TextPreview.Limit + 1] = 0xAC;
        File.WriteAllBytes(large, bytes);
        var text = TextPreview.Read(large);
        Assert.NotNull(text);
        Assert.EndsWith(TextPreview.TruncatedNote, text, StringComparison.Ordinal);
        Assert.Equal(TextPreview.Limit - 1, text.Length - TextPreview.TruncatedNote.Length);
    }
}
