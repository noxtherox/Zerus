using System.Text;

namespace Zerus.Core.Links;

/// <summary>
/// Text shown by a file preview (macOS <c>MacFilePreviewDraft.load</c>): a
/// leading UTF-8 byte-order mark is dropped and the rest must be valid UTF-8,
/// otherwise the preview says "Text preview unavailable" instead of showing
/// replacement characters. Windows reads at most <see cref="Limit"/> bytes
/// (the Mac reads the whole file); a UTF-8 sequence cut by that limit is not
/// counted as invalid.
/// </summary>
public static class TextPreview
{
    /// <summary>2 MB.</summary>
    public const int Limit = 2 * 1024 * 1024;

    public const string UnavailableTitle = "Text preview unavailable";
    public const string UnavailableDetail = "Open this file externally to view its encoding.";
    public const string TruncatedNote = "\n\n… (preview shows the first 2 MB)";

    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The text of <paramref name="bytes"/> (the file's first bytes),
    /// or null when they are not valid UTF-8.</summary>
    /// <param name="truncated">True when the file continues past <paramref name="bytes"/>.</param>
    public static string? Decode(ReadOnlySpan<byte> bytes, bool truncated = false)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) bytes = bytes[3..];
        if (truncated) bytes = bytes[..CompleteLength(bytes)];
        try
        {
            return Strict.GetString(bytes) + (truncated ? TruncatedNote : string.Empty);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>Reads up to <see cref="Limit"/> bytes of the file and decodes them.</summary>
    public static string? Read(string path)
    {
        using var stream = File.OpenRead(path);
        var length = stream.Length;
        var buffer = new byte[Math.Min(length, Limit)];
        var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return Decode(buffer.AsSpan(0, read), truncated: length > read);
    }

    /// <summary>The length without a trailing, incomplete UTF-8 sequence.</summary>
    private static int CompleteLength(ReadOnlySpan<byte> bytes)
    {
        // A sequence is at most 4 bytes: look back over up to 3 continuation bytes.
        var end = bytes.Length;
        for (var back = 1; back <= Math.Min(4, end); back++)
        {
            var lead = bytes[end - back];
            if ((lead & 0xC0) == 0x80) continue;
            var needed = lead >= 0xF0 ? 4 : lead >= 0xE0 ? 3 : lead >= 0xC0 ? 2 : 1;
            return needed > back ? end - back : end;
        }
        return end;
    }
}
