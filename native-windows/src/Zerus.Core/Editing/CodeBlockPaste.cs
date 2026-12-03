using System.Text;
using System.Text.RegularExpressions;

namespace Zerus.Core.Editing;

/// <summary>
/// MacClipboard.withoutCodeBlocks: with the Code blocks setting off, pasted
/// fenced or indented code becomes literal prose instead of a code block.
/// Only the pasted fragment changes; the note's own blocks are untouched.
/// Each code line becomes a line of the paragraph (joined by Markdown hard
/// breaks), its Markdown punctuation backslash-escaped so it stays literal,
/// and its leading indentation kept as no-break spaces (the editor shows
/// them; ordinary leading spaces would be dropped by Markdown).
/// </summary>
public static partial class CodeBlockPaste
{
    public static string WithoutCodeBlocks(string markdown)
    {
        if (markdown.Length == 0) return markdown;
        var blocks = MarkdownBlocks.Parse(markdown);
        if (!blocks.Any(block => block.Kind == BlockKind.Code)) return markdown;
        var result = new StringBuilder(markdown.Length + 64);
        foreach (var block in blocks)
        {
            if (block.Kind != BlockKind.Code)
            {
                result.Append(block.Source);
                continue;
            }
            // A fence indented under a list item keeps that indentation (and quote markers).
            var lead = block.Quote + (block.CodeIndent is null ? Block.LeadingWhitespace(block.Prefix) : string.Empty);
            var newline = block.InnerNewline;
            var lines = block.Text.Length == 0 ? [] : block.Text.Split('\n').Select(Prose).ToList();
            result.Append(lead).Append(string.Join("  " + newline + lead, lines)).Append(block.Ending);
        }
        return result.ToString();
    }

    private static string Prose(string line)
    {
        var indentation = line.Length - line.TrimStart(' ', '\t').Length;
        var prefix = string.Concat(line[..indentation].Select(c => c == '\t' ? "    " : " "));
        return prefix + Punctuation().Replace(line[indentation..], @"\$1");
    }

    [GeneratedRegex(@"([\x21-\x2F\x3A-\x40\x5B-\x60\x7B-\x7E])")]
    private static partial Regex Punctuation();
}
