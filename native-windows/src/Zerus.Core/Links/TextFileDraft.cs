namespace Zerus.Core.Links;

/// <summary>
/// An editable plain-text attachment (<c>MacFilePreviewDraft</c>,
/// native-macos/Sources/MacSupportingViews.swift): <c>.md</c>,
/// <c>.markdown</c> and <c>.txt</c> files open as text when they are valid
/// UTF-8 (a leading byte-order mark is kept aside). Saving keeps that mark,
/// refuses when the file changed on disk since it was read, and writes only
/// when the bytes differ, through an atomic replace.
/// </summary>
public sealed class TextFileDraft
{
    public const string InvalidText = "This file is not valid UTF-8. Its original bytes are preserved; use Open externally to view it.";
    public const string ChangedExternally = "This file changed externally. Your draft remains open.";
    public const string EditHint = "External file — edits stay at the original location";

    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];
    private static readonly System.Text.UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private TextFileDraft(string path, string text, byte[] original)
    {
        Path = path;
        Text = text;
        Original = original;
    }

    public string Path { get; }

    /// <summary>The text as read (without the byte-order mark).</summary>
    public string Text { get; }

    /// <summary>The file's bytes when read, or after the last save.</summary>
    public byte[] Original { get; private set; }

    /// <summary>Whether <paramref name="path"/> is a text attachment edited in place.</summary>
    public static bool Handles(string path) =>
        System.IO.Path.GetExtension(path).ToLowerInvariant() is ".md" or ".markdown" or ".txt";

    /// <summary>Reads the file; throws <see cref="NoteOperationException"/> when it is not valid UTF-8.</summary>
    public static TextFileDraft Load(string path)
    {
        var data = File.ReadAllBytes(path);
        var payload = data.AsSpan().StartsWith(Bom) ? data.AsSpan(3) : data.AsSpan();
        string text;
        try
        {
            text = Strict.GetString(payload);
        }
        catch (System.Text.DecoderFallbackException)
        {
            throw new NoteOperationException(InvalidText);
        }
        return new TextFileDraft(path, text, data);
    }

    /// <summary>The bytes <paramref name="text"/> saves as (the original's byte-order mark kept).</summary>
    public byte[] Encode(string text) =>
        [.. Original.AsSpan().StartsWith(Bom) ? Bom : [], .. NoteEdit.Utf8.GetBytes(text)];

    /// <summary>Saves <paramref name="text"/>. Throws <see cref="NoteOperationException"/>
    /// (<see cref="ChangedExternally"/>) when the file no longer has the bytes it was read with.</summary>
    public void Save(string text)
    {
        var data = Encode(text);
        byte[] current;
        try
        {
            current = File.ReadAllBytes(Path);
        }
        catch (FileNotFoundException)
        {
            throw new NoteOperationException(ChangedExternally);
        }
        catch (DirectoryNotFoundException)
        {
            throw new NoteOperationException(ChangedExternally);
        }
        if (!current.AsSpan().SequenceEqual(Original))
        {
            throw new NoteOperationException(ChangedExternally);
        }
        if (!data.AsSpan().SequenceEqual(Original))
        {
            VaultTransaction.WriteAtomic(Path, data);
        }
        Original = data;
    }
}
