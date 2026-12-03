namespace Zerus.Core.Export;

/// <summary>The rich forms of copied Markdown: an HTML fragment and RTF.</summary>
public sealed record RichClipboard(string Html, string Rtf);

/// <summary>
/// Rich copy (MacClipboard <c>item(_:rich:)</c>): alongside the Markdown, the
/// copied text as HTML (the export's markup, local images embedded as data
/// URIs) and RTF (local PNG/JPEG images embedded as pictures), so pasting into
/// Word, Outlook or Mail keeps headings, emphasis, links, lists, tables and
/// images. Remote images keep their caption; nothing is fetched.
/// </summary>
public static class ClipboardExport
{
    /// <summary>The Mac leaves the rich forms out above 50 MB.</summary>
    public const int Limit = 50 * 1024 * 1024;

    /// <summary>The rich forms of <paramref name="markdown"/> copied from the
    /// note at <paramref name="notePath"/> (its images resolve against it), or
    /// null when the selection is too large to carry them.</summary>
    public static RichClipboard? Render(string root, string notePath, string markdown, CancellationToken cancellation = default)
    {
        ExportDocument document;
        try
        {
            // A fragment has no front matter of its own: a leading "---" is a rule.
            document = NoteExport.Prepare(root, notePath, markdown.StartsWith("---", StringComparison.Ordinal) ? "\n" + markdown : markdown, includeProperties: false, cancellation);
        }
        catch (Exception error) when (error is VaultException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
        var html = HtmlExport.Fragment(document);
        var rtf = RtfExport.Render(document);
        return html.Length > Limit || rtf.Length > Limit ? null : new RichClipboard(html, rtf);
    }
}
