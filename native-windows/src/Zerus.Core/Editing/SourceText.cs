using System.Text;
using System.Text.RegularExpressions;

namespace Zerus.Core.Editing;

/// <summary>An edit of source-mode text: replace <see cref="Length"/>
/// characters at <see cref="Start"/> with <see cref="Text"/>, then select
/// <see cref="SelectStart"/>..+<see cref="SelectLength"/>.</summary>
public readonly record struct SourceEdit(int Start, int Length, string Text, int SelectStart, int SelectLength);

/// <summary>
/// Whole-note source mode (MacMarkdown with <c>source</c> on). The Mac saves
/// the text view's string, so lines nobody edited keep their exact endings.
/// A Windows text box shows every line ending as one character, so the note's
/// text is kept separately and each edit of the box is mapped back onto it
/// (<see cref="Apply"/>). The commands work on the box's text ("box space":
/// one <c>\n</c> per line ending) like the Mac's source actions.
/// </summary>
public static partial class SourceText
{
    /// <summary>The text as the box shows it: each CRLF, LF or CR one <c>\n</c>.</summary>
    public static string Box(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    /// <summary>
    /// The note's text after the box changed to <paramref name="box"/>. Only
    /// the changed stretch (common prefix and suffix excluded) is replaced;
    /// line breaks inside it reuse, in order, the endings of the lines it
    /// replaced, and any extra line break gets <paramref name="newline"/>.
    /// Untouched lines keep their bytes.
    /// </summary>
    public static string Apply(string text, string box, string newline)
    {
        var before = Box(text);
        box = Box(box);
        if (string.Equals(before, box, StringComparison.Ordinal)) return text;
        var limit = Math.Min(before.Length, box.Length);
        var prefix = 0;
        while (prefix < limit && before[prefix] == box[prefix]) prefix++;
        var suffix = 0;
        while (suffix < limit - prefix && before[before.Length - 1 - suffix] == box[box.Length - 1 - suffix]) suffix++;
        var boxEnd = before.Length - suffix;
        // Walk the note's text and the box together to find the stretch.
        var endings = new List<string>();
        int real = 0, at = 0, realStart = -1, realEnd = text.Length;
        while (true)
        {
            if (at == prefix && realStart < 0) realStart = real;
            if (at == boxEnd)
            {
                realEnd = real;
                break;
            }
            if (real >= text.Length) break;
            var width = text[real] == '\r' && real + 1 < text.Length && text[real + 1] == '\n' ? 2 : 1;
            if (at >= prefix && text[real] is '\r' or '\n') endings.Add(text.Substring(real, width));
            real += width;
            at++;
        }
        if (realStart < 0) realStart = text.Length;
        var inserted = box.AsSpan(prefix, box.Length - suffix - prefix);
        var builder = new StringBuilder(text.Length + inserted.Length);
        builder.Append(text, 0, realStart);
        var reused = 0;
        foreach (var character in inserted)
        {
            if (character == '\n') builder.Append(reused < endings.Count ? endings[reused++] : newline);
            else builder.Append(character);
        }
        builder.Append(text, realEnd, text.Length - realEnd);
        return builder.ToString();
    }

    /// <summary>Source Bold / Italic / Code / Underline (MacMarkdown.action with
    /// source on): the selection wrapped, the caret after it.</summary>
    public static SourceEdit Wrap(string box, int start, int length, string open, string close)
    {
        var replacement = string.Concat(open, box.AsSpan(start, length), close);
        return new SourceEdit(start, length, replacement, start + replacement.Length, 0);
    }

    [GeneratedRegex(@"^(#{1,6} |[-*+] \[[ xX]\] |[-*+] |\d+[.)] |> )")]
    private static partial Regex LineMarker();

    /// <summary>The source prefix a paragraph, heading, quote or list command
    /// writes (MacMarkdown blockPrefix(for:)); empty for a plain paragraph.</summary>
    public static string BlockPrefix(string action) => action switch
    {
        ['h', var digit] when digit is >= '1' and <= '6' => new string('#', digit - '0') + " ",
        "quote" => "> ",
        "bullet" => "- ",
        "ordered" => "1. ",
        "checklist" => "- [ ] ",
        _ => string.Empty,
    };

    /// <summary>
    /// Source paragraph styles: every line the selection touches loses its
    /// heading, list, task or quote marker and gets <paramref name="prefix"/>
    /// (MacMarkdown.action, source branch). An empty last line without an
    /// ending is left alone. The caret goes after the lines.
    /// </summary>
    public static SourceEdit LinePrefix(string box, int start, int length, string prefix)
    {
        // A selection ending just after a line break doesn't take the next line.
        var end = length > 0 ? start + length - 1 : start;
        var from = start == 0 ? 0 : box.LastIndexOf('\n', Math.Min(start, box.Length) - 1) + 1;
        if (start > 0 && start <= box.Length && box[start - 1] == '\n') from = start;
        var lineEnd = end >= box.Length ? -1 : box.IndexOf('\n', Math.Max(end, from));
        var to = lineEnd < 0 ? box.Length : lineEnd + 1;
        var lines = box[from..to].Split('\n');
        var builder = new StringBuilder();
        for (var index = 0; index < lines.Length; index++)
        {
            var last = index == lines.Length - 1;
            // Split leaves an empty piece after a final line break; it is that break's end.
            if (last && (lines.Length > 1 || to < box.Length) && lines[index].Length == 0) break;
            builder.Append(prefix).Append(LineMarker().Replace(lines[index], string.Empty, 1));
            if (!last) builder.Append('\n');
        }
        var replacement = builder.ToString();
        return new SourceEdit(from, to - from, replacement, from + replacement.Length, 0);
    }

    /// <summary>Source Insert horizontal rule: <c>***</c> between blank lines at the selection.</summary>
    public static SourceEdit Rule(int start, int length) =>
        new(start, length, "\n\n***\n\n", start + 7, 0);

    /// <summary>
    /// Inserting a table or code block in source (MacMarkdown, source branch of
    /// the table and code sheets): at the selection, or after the table or
    /// code block the caret is in (<paramref name="blocks"/>, box ranges), with
    /// line breaks added so a blank line separates it from the text around it.
    /// The inserted block is selected.
    /// </summary>
    public static SourceEdit InsertBlock(string box, int start, int length, string markdown, IEnumerable<(int Start, int End)> blocks)
    {
        foreach (var (blockStart, blockEnd) in blocks)
        {
            if (start >= blockStart && start < blockEnd)
            {
                start = blockEnd;
                length = 0;
                break;
            }
        }
        markdown = Box(markdown);
        var before = box[..start];
        var after = box[(start + length)..];
        var leading = before.Length == 0 ? string.Empty : new string('\n', Math.Max(0, 2 - TrailingBreaks(before)));
        var trailing = after.Length == 0 ? "\n" : new string('\n', Math.Max(0, 2 - after.TakeWhile(c => c == '\n').Count()));
        var replacement = leading + markdown + trailing;
        return new SourceEdit(start, length, replacement, start, replacement.Length);

        static int TrailingBreaks(string text)
        {
            var count = 0;
            for (var index = text.Length - 1; index >= 0 && text[index] == '\n'; index--) count++;
            return count;
        }
    }

    /// <summary>The box ranges of a document's code blocks and tables (for
    /// <see cref="InsertBlock"/>), counting <paramref name="header"/> first;
    /// only code blocks with <paramref name="codeOnly"/>.</summary>
    public static List<(int Start, int End)> CardRanges(BlockDocument document, bool header, bool codeOnly = false)
    {
        var ranges = new List<(int, int)>();
        var offset = header ? Box(document.Header).Length : 0;
        foreach (var block in document.Blocks)
        {
            var length = Box(block.Source).Length;
            if (block.Kind == BlockKind.Code || (!codeOnly && block.Kind == BlockKind.Table)) ranges.Add((offset, offset + length));
            offset += length;
        }
        return ranges;
    }
}
