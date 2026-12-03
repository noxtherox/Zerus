using System.Text;
using System.Text.RegularExpressions;

namespace Zerus.Core.Editing;

/// <summary>
/// Paste and Match Style with several lines into a line block (the Mac
/// pastes the plain string with the current paragraph's typing attributes):
/// every line stays literal text — Markdown markers and inline syntax are
/// escaped — and the lines after the first continue the block's style: more
/// items of the same list (numbered on, unchecked tasks), more lines of the
/// same quote, or paragraphs after a paragraph or heading. Blank lines stay
/// blank. The result is the text to splice into the block at the caret
/// (<see cref="BlockDocument.Paste"/>).
/// </summary>
public static partial class PlainPaste
{
    public static string Markdown(Block block, int start, string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var result = new StringBuilder();
        // The first line joins the block's text; at the block's start it must not become a marker.
        result.Append(start == 0 && block.Kind is BlockKind.Paragraph or BlockKind.Blank && block.Prefix.Trim().Length == 0 ? Line(lines[0]) : Inline(lines[0]));
        for (var i = 1; i < lines.Length; i++)
        {
            result.Append('\n');
            if (lines[i].Trim(' ', '\t').Length == 0) continue;
            result.Append(block.Quote).Append(Continuation(block, i)).Append(Line(lines[i]));
        }
        return result.ToString();
    }

    /// <summary>The prefix of the <paramref name="offset"/>-th following line in the block's style.</summary>
    private static string Continuation(Block block, int offset)
    {
        var lead = Block.LeadingWhitespace(block.Prefix);
        return block.Kind switch
        {
            BlockKind.Bullet => lead + block.ListMarker + " ",
            BlockKind.Task when block.Number > 0 => lead + (block.Number + offset) + block.ListMarker[^1] + " [ ] ",
            BlockKind.Task => lead + block.ListMarker + " [ ] ",
            BlockKind.Ordered => lead + (block.Number + offset) + block.ListMarker[^1] + " ",
            BlockKind.Quote => block.Prefix,
            BlockKind.Heading => string.Empty,
            _ => lead,
        };
    }

    /// <summary>A whole pasted line as literal text: inline syntax escaped and
    /// a leading block marker (heading, list, quote, rule, fence) neutralised.</summary>
    private static string Line(string line)
    {
        var text = Inline(line.TrimStart(' ', '\t'));
        if (text.Length == 0) return text;
        if (OrderedMarker().Match(text) is { Success: true } ordered) return text.Insert(ordered.Groups[1].Length, "\\");
        return MarkdownBlocks.ClassifyLine(text).Kind is BlockKind.Paragraph or BlockKind.Blank ? text : "\\" + text;
    }

    /// <summary>Inline Markdown syntax as literal characters.</summary>
    private static string Inline(string text) => InlineSyntax().Replace(text, @"\$1");

    [GeneratedRegex(@"([\\`*_\[\]<>~|])")]
    private static partial Regex InlineSyntax();

    [GeneratedRegex(@"^(\d{1,9})[.)]")]
    private static partial Regex OrderedMarker();
}
