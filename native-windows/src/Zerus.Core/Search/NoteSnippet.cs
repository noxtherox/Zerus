using System.Globalization;

namespace Zerus.Core.Search;

/// <summary>
/// <c>NoteDocument.snippet</c> (<c>NativeMarkdownPreview.text</c>) and the
/// note list's and collection cards' excerpt (<c>MacCollectionExcerpt</c>):
/// the body as one line of visible text, level-1 headings (ATX or setext)
/// left out, cut to 512 characters with "…".
/// </summary>
public static class NoteSnippet
{
    private const int ExcerptLength = 512;

    /// <summary>The note's whole plain-text preview.</summary>
    public static string Text(string path, string content)
    {
        var note = new AppleNote(path, content);
        return SearchPreview.Text(note.Body, SavedLinkAddress(note));
    }

    /// <summary><c>MacCollectionExcerptLoader.text</c>: the first 512
    /// characters (grapheme clusters) of <see cref="Text"/>, plus "…" when cut.</summary>
    public static string Excerpt(string path, string content)
    {
        var full = Text(path, content);
        var info = new StringInfo(full);
        return info.LengthInTextElements <= ExcerptLength ? full : info.SubstringByTextElements(0, ExcerptLength) + "…";
    }

    /// <summary><c>NativeSavedLink(note)?.address</c>, as the search index reads it.</summary>
    private static string? SavedLinkAddress(AppleNote note) =>
        Field(note, "zerus-link-id") is { } id && AppleText.TrimWhitespaceAndNewlines(id).Length > 0 ? Field(note, "zerus-link-url") : null;

    private static string? Field(AppleNote note, string key) =>
        note.Frontmatter.Entry(key)?.Value is { Kind: AppleValueKind.Text } value ? value.Text : null;
}
