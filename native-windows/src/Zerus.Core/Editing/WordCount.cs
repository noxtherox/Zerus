namespace Zerus.Core.Editing;

/// <summary>
/// MacWordCount: whitespace-separated words of the note's visible text.
/// Markdown syntax, images and HTML blocks are excluded; link labels, inline
/// code and code blocks count. Approximates swift-markdown's tree walk with
/// the editor's block and inline parsers.
/// </summary>
public static class WordCount
{
    public static int Count(BlockDocument document)
    {
        var count = 0;
        foreach (var block in document.Blocks)
        {
            switch (block.Kind)
            {
                case BlockKind.Blank or BlockKind.Rule:
                    break;
                case BlockKind.Code:
                    count += Words(block.Text);
                    break;
                case BlockKind.Table:
                    foreach (var line in block.Text.Split('\n'))
                    {
                        var trimmed = line.Trim();
                        // The delimiter row (|---|:--:|) is syntax.
                        if (trimmed.Trim('|', '-', ':', ' ', '\t').Length == 0) continue;
                        count += Inline(trimmed.Replace('|', ' '));
                    }
                    break;
                default:
                    if (block.Text.TrimStart().StartsWith('<') && block.Kind == BlockKind.Paragraph && block.Text.TrimEnd().EndsWith('>'))
                    {
                        break; // HTML block
                    }
                    count += Inline(block.Text);
                    break;
            }
        }
        return count;
    }

    private static int Inline(string text)
    {
        var visible = string.Concat(InlineMarkdown.Parse(text)
            .Where(run => !run.Style.HasFlag(InlineStyle.Image))
            .Select(run => run.Text));
        return Words(visible.Replace("<br>", " ", StringComparison.OrdinalIgnoreCase));
    }

    private static int Words(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
}
