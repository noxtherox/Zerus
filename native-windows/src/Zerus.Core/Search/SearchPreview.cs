using System.Text;
using System.Text.RegularExpressions;
using Zerus.Core.Editing;

namespace Zerus.Core.Search;

/// <summary>
/// <c>NativeMarkdownPreview.text</c>: a note body as one line of visible
/// text for search snippets. Level-1 headings, HTML blocks, inline tags and
/// Markdown syntax are dropped; wiki links show their label, links their
/// text, images their alt text, and code its literal content. swift-markdown's
/// tree walk is approximated with the editor's block and inline parsers.
/// </summary>
internal static partial class SearchPreview
{
    [GeneratedRegex(@"^<br(?=[\s/>])", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreakTag();

    [GeneratedRegex(@"</?[A-Za-z][A-Za-z0-9-]*(?:\s[^<>]*)?/?>")]
    private static partial Regex InlineTag();

    [GeneratedRegex(@"[ \t]+#+[ \t]*$")]
    private static partial Regex ClosingHashes();

    /// <summary>CommonMark HTML block starts: comments, declarations,
    /// raw/block-level tags (types 1-6), or a line holding one complete tag (type 7).</summary>
    [GeneratedRegex(@"^ {0,3}(?:<!--|<\?|<![A-Za-z]|<!\[CDATA\[|</?(?:script|pre|style|textarea|address|article|aside|base|basefont|blockquote|body|caption|center|col|colgroup|dd|details|dialog|dir|div|dl|dt|fieldset|figcaption|figure|footer|form|frame|frameset|h[1-6]|head|header|hr|html|iframe|legend|li|link|main|menu|menuitem|nav|noframes|ol|optgroup|option|p|param|search|section|summary|table|tbody|td|tfoot|th|thead|title|tr|track|ul)(?:[\s/>]|$)|</?[A-Za-z][A-Za-z0-9-]*(?:\s[^<>]*)?/?>[ \t]*$)", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlBlockStart();

    public static string Text(string body, string? savedLinkAddress)
    {
        var output = new StringBuilder(body.Length);
        var address = savedLinkAddress is null ? null : AppleText.TrimWhitespaceAndNewlines(savedLinkAddress).TrimEnd('/');
        var inHtml = false;
        foreach (var block in MarkdownBlocks.Parse(body))
        {
            // An HTML block runs to the next blank line.
            if (inHtml)
            {
                if (block.Kind != BlockKind.Blank) continue;
                inHtml = false;
            }
            if (block.Kind == BlockKind.Paragraph && HtmlBlockStart().IsMatch(block.Prefix + block.Text))
            {
                inHtml = true;
                continue;
            }
            switch (block.Kind)
            {
                case BlockKind.Blank or BlockKind.Rule:
                    continue;
                case BlockKind.Heading when block.HeadingLevel == 1:
                    continue;
                case BlockKind.Heading:
                    Inline(ClosingHashes().Replace(block.Text, string.Empty), output);
                    break;
                case BlockKind.Code:
                    output.Append(block.Text);
                    break;
                case BlockKind.Table:
                    foreach (var line in block.Text.Split('\n'))
                    {
                        var trimmed = line.Trim();
                        if (trimmed.Trim('|', '-', ':', ' ', '\t').Length == 0) continue;
                        Inline(trimmed.Replace('|', ' '), output);
                        output.Append(' ');
                    }
                    break;
                case BlockKind.Paragraph:
                    var text = block.Text.Trim();
                    if (address is { Length: > 0 } && text.TrimEnd('/') == address)
                    {
                        continue; // A saved link's own address line.
                    }
                    Inline(block.Text, output);
                    break;
                default:
                    Inline(block.Text, output);
                    break;
            }
            output.Append(' ');
        }
        return SearchText.Collapse(output.ToString());
    }

    private static void Inline(string source, StringBuilder output)
    {
        // The editor's scanner ends a link destination at its first ")";
        // CommonMark balances parentheses, so drop the ")" it leaves behind.
        var unclosed = 0;
        string? lastTarget = null;
        foreach (var run in InlineMarkdown.Parse(source))
        {
            var text = run.Text;
            if (run.Style.HasFlag(InlineStyle.Link) && !run.Style.HasFlag(InlineStyle.Image))
            {
                if (!ReferenceEquals(run.Target, lastTarget) && run.Target is { } target)
                {
                    unclosed = Math.Max(0, target.Count(c => c == '(') - target.Count(c => c == ')'));
                }
                lastTarget = run.Target;
            }
            else
            {
                var skip = 0;
                while (skip < unclosed && skip < text.Length && text[skip] == ')') skip++;
                text = text[skip..];
                unclosed = 0;
                lastTarget = null;
            }
            if (run.Style.HasFlag(InlineStyle.Image))
            {
                // "🖼 label"; an empty alt text renders as "image".
                var label = text.StartsWith("🖼 ", StringComparison.Ordinal) ? text[3..] : text;
                var empty = label == "image" && run.SourceOffsets.Length > 4 && run.SourceOffsets[3] == run.SourceOffsets[4];
                if (!empty) output.Append(label);
                continue;
            }
            if (run.Style.HasFlag(InlineStyle.Code))
            {
                output.Append(text);
                continue;
            }
            output.Append(InlineTag().Replace(text, tag => LineBreakTag().IsMatch(tag.Value) ? " " : string.Empty));
        }
    }
}
