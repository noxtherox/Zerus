using System.Text;
using System.Text.RegularExpressions;

namespace Zerus.Core.Search;

/// <summary>A preview block (<c>MacSearchMarkdown.Block</c>).</summary>
public enum SearchPreviewBlockKind
{
    Heading,
    Bullet,
    Check,
    Quote,
    Code,
    Rule,
    Paragraph,
}

/// <summary>One block of a result preview. <see cref="Level"/> is the
/// heading level (1-6); <see cref="Depth"/> the list nesting (indent / 2);
/// <see cref="Done"/> a checked task.</summary>
public sealed record SearchPreviewBlock(SearchPreviewBlockKind Kind, string Text, int Level = 0, int Depth = 0, bool Done = false);

/// <summary>Inline styles of a preview run.</summary>
[Flags]
public enum SearchInlineStyle
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Code = 4,
    Strike = 8,
    Link = 16,
}

/// <summary>A run of preview text in one style.</summary>
public sealed record SearchInlineRun(string Text, SearchInlineStyle Style);

/// <summary>A titled group of result rows (MacSearchView <c>groups</c>).</summary>
public sealed record SearchGroup(string Title, SearchKind? Kind, IReadOnlyList<SearchHit> Hits);

/// <summary>
/// Search Everything's result groups and read-only Markdown preview
/// (MacSearchView <c>groups</c>, <c>previewBody</c> and
/// <c>MacSearchMarkdown</c>): headings, bullets, checkboxes, quotes, code,
/// rules and inline bold, italic, code, strikethrough and links. The note's
/// own H1 title is omitted.
/// </summary>
public static partial class SearchMarkdown
{
    /// <summary>The longest body the preview renders (the Mac's prefix).</summary>
    public const int PreviewLimit = 16_000;

    /// <summary>
    /// Results grouped by kind, groups ordered by their best-ranked item; while
    /// browsing recents one "Recent" group (none when empty). The Mac's
    /// on-device "Best matches" group has no Windows counterpart yet.
    /// </summary>
    public static IReadOnlyList<SearchGroup> Groups(SearchResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.BrowsingRecent) return result.Hits.Count == 0 ? [] : [new SearchGroup("Recent", null, result.Hits)];
        var order = new List<SearchKind>();
        var buckets = new Dictionary<SearchKind, List<SearchHit>>();
        foreach (var hit in result.Hits)
        {
            if (!buckets.TryGetValue(hit.Item.Kind, out var bucket))
            {
                buckets[hit.Item.Kind] = bucket = [];
                order.Add(hit.Item.Kind);
            }
            bucket.Add(hit);
        }
        return [.. order.Select(kind => new SearchGroup(SearchKinds.DisplayName(kind), kind, buckets[kind]))];
    }

    /// <summary>The label above the preview title: kind, then location when it
    /// adds something.</summary>
    public static string Label(SearchItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var kind = SearchKinds.DisplayName(item.Kind);
        return item.Location.Length == 0 || item.Location == kind ? kind : kind + " · " + item.Location;
    }

    /// <summary><c>previewBody</c>: a note's text without its trailing
    /// search-only path line(s) and frontmatter; files and tasks show their preview.</summary>
    public static string Body(SearchItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var text = item.Text;
        switch (item.Target)
        {
            case SearchTarget.Note:
                var suffix = "\n" + item.TargetId;
                if (text.EndsWith(suffix, StringComparison.Ordinal)) text = text[..^suffix.Length];
                break;
            case SearchTarget.External:
                for (var index = 0; index < 2; index++)
                {
                    var cut = text.LastIndexOf('\n');
                    if (cut >= 0) text = text[..cut];
                }
                break;
            default:
                return Prefix(item.Preview);
        }
        var header = new AppleFrontmatter(text).HeaderLength;
        return Prefix(text[header..]);
    }

    private static string Prefix(string text) => text.Length > PreviewLimit ? text[..PreviewLimit] : text;

    [GeneratedRegex(@"^(#{1,6})\s+(.*)$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^(-{3,}|\*{3,}|_{3,})$")]
    private static partial Regex Rule();

    [GeneratedRegex(@"^[-*+]\s+\[([ xX])\]\s+(.*)$")]
    private static partial Regex Check();

    [GeneratedRegex(@"^(?:[-*+]|\d+[.)])\s+(.*)$")]
    private static partial Regex Bullet();

    [GeneratedRegex(@"\[\[([^\]|]+)\|?([^\]]*)\]\]")]
    private static partial Regex WikiLink();

    [GeneratedRegex(@"\r\n|\r|\n")]
    private static partial Regex Newline();

    /// <summary><c>MacSearchMarkdown.blocks</c>.</summary>
    public static IReadOnlyList<SearchPreviewBlock> Blocks(string source, string title)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(title);
        var blocks = new List<SearchPreviewBlock>();
        var paragraph = new List<string>();
        List<string>? code = null;
        var skippedTitle = false;
        void Flush()
        {
            if (paragraph.Count == 0) return;
            blocks.Add(new SearchPreviewBlock(SearchPreviewBlockKind.Paragraph, string.Join(' ', paragraph)));
            paragraph.Clear();
        }
        foreach (var raw in Newline().Split(source))
        {
            if (code is not null)
            {
                if (raw.Trim(' ', '\t').StartsWith("```", StringComparison.Ordinal))
                {
                    blocks.Add(new SearchPreviewBlock(SearchPreviewBlockKind.Code, string.Join('\n', code)));
                    code = null;
                }
                else
                {
                    code.Add(raw);
                }
                continue;
            }
            var line = raw.Trim(' ', '\t');
            var indent = 0;
            foreach (var c in raw)
            {
                if (c == ' ') indent += 1;
                else if (c == '\t') indent += 4;
                else break;
            }
            var depth = indent / 2;
            if (line.Length == 0)
            {
                Flush();
                continue;
            }
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                Flush();
                code = [];
                continue;
            }
            if (Heading().Match(line) is { Success: true } heading)
            {
                Flush();
                var level = heading.Groups[1].Length;
                var text = heading.Groups[2].Value;
                if (!skippedTitle && blocks.Count == 0 && level == 1 && text.Trim(' ', '\t') == title)
                {
                    skippedTitle = true;
                    continue;
                }
                blocks.Add(new SearchPreviewBlock(SearchPreviewBlockKind.Heading, text, Level: level));
                continue;
            }
            if (Rule().IsMatch(line))
            {
                Flush();
                blocks.Add(new SearchPreviewBlock(SearchPreviewBlockKind.Rule, string.Empty));
                continue;
            }
            if (Check().Match(line) is { Success: true } check)
            {
                Flush();
                blocks.Add(new SearchPreviewBlock(SearchPreviewBlockKind.Check, check.Groups[2].Value, Depth: depth, Done: check.Groups[1].Value != " "));
                continue;
            }
            if (Bullet().Match(line) is { Success: true } bullet)
            {
                Flush();
                blocks.Add(new SearchPreviewBlock(SearchPreviewBlockKind.Bullet, bullet.Groups[1].Value, Depth: depth));
                continue;
            }
            if (line.StartsWith('>'))
            {
                Flush();
                blocks.Add(new SearchPreviewBlock(SearchPreviewBlockKind.Quote, line.TrimStart('>', ' ')));
                continue;
            }
            paragraph.Add(line);
        }
        Flush();
        if (code is not null) blocks.Add(new SearchPreviewBlock(SearchPreviewBlockKind.Code, string.Join('\n', code)));
        return blocks;
    }

    /// <summary>
    /// <c>MacSearchMarkdown.inline</c>: wiki links read as plain titles, then
    /// inline Markdown (emphasis, strong, strikethrough, code spans, links,
    /// images as alt text, autolinks, backslash escapes) becomes styled runs.
    /// </summary>
    public static IReadOnlyList<SearchInlineRun> Inline(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var runs = new List<SearchInlineRun>();
        Parse(WikiLink().Replace(text, "$1"), SearchInlineStyle.None, runs);
        return runs;
    }

    private static void Parse(string text, SearchInlineStyle style, List<SearchInlineRun> runs)
    {
        var plain = new StringBuilder();
        void Emit()
        {
            if (plain.Length == 0) return;
            Add(runs, plain.ToString(), style);
            plain.Clear();
        }
        var index = 0;
        while (index < text.Length)
        {
            var c = text[index];
            if (c == '\\' && index + 1 < text.Length && char.IsAscii(text[index + 1]) && (char.IsPunctuation(text[index + 1]) || char.IsSymbol(text[index + 1])))
            {
                plain.Append(text[index + 1]);
                index += 2;
                continue;
            }
            if (c == '`')
            {
                var run = Count(text, index, '`');
                var close = text.IndexOf(new string('`', run), index + run, StringComparison.Ordinal);
                while (close >= 0 && Count(text, close, '`') != run) close = text.IndexOf(new string('`', run), close + Count(text, close, '`'), StringComparison.Ordinal);
                if (close >= 0)
                {
                    var content = text[(index + run)..close];
                    if (content.Length >= 2 && content[0] == ' ' && content[^1] == ' ' && content.Trim().Length > 0) content = content[1..^1];
                    Emit();
                    Add(runs, content, style | SearchInlineStyle.Code);
                    index = close + run;
                    continue;
                }
                plain.Append(text, index, run);
                index += run;
                continue;
            }
            if (c is '[' || (c == '!' && index + 1 < text.Length && text[index + 1] == '['))
            {
                var open = c == '!' ? index + 1 : index;
                if (LinkEnd(text, open) is { } link)
                {
                    Emit();
                    var label = text[(open + 1)..link.LabelEnd];
                    if (c == '!') Add(runs, label, style);
                    else Parse(label, style | SearchInlineStyle.Link, runs);
                    index = link.End;
                    continue;
                }
            }
            if (c == '<')
            {
                var close = text.IndexOf('>', index + 1);
                if (close > index + 1)
                {
                    var inner = text[(index + 1)..close];
                    if (!inner.Contains(' ', StringComparison.Ordinal) && (inner.Contains("://", StringComparison.Ordinal) || (inner.Contains('@', StringComparison.Ordinal) && inner.Contains('.', StringComparison.Ordinal))))
                    {
                        Emit();
                        Add(runs, inner, style | SearchInlineStyle.Link);
                        index = close + 1;
                        continue;
                    }
                }
            }
            if (c is '*' or '_' or '~')
            {
                var run = Count(text, index, c);
                var width = c == '~' ? (run >= 2 ? 2 : 0) : Math.Min(run, 2);
                if (width > 0 && Delimited(text, index, c, width) is { } close)
                {
                    Emit();
                    var added = c == '~' ? SearchInlineStyle.Strike : width == 2 ? SearchInlineStyle.Bold : SearchInlineStyle.Italic;
                    Parse(text[(index + width)..close], style | added, runs);
                    index = close + width;
                    continue;
                }
                plain.Append(text, index, run);
                index += run;
                continue;
            }
            plain.Append(c);
            index++;
        }
        Emit();
    }

    /// <summary>The closing delimiter for an opener of <paramref name="width"/>
    /// at <paramref name="start"/>, or null. Openers must be followed, and
    /// closers preceded, by non-whitespace; underscores must not be intraword.</summary>
    private static int? Delimited(string text, int start, char c, int width)
    {
        var after = start + width;
        if (after >= text.Length || char.IsWhiteSpace(text[after])) return null;
        if (c == '_' && start > 0 && char.IsLetterOrDigit(text[start - 1])) return null;
        var search = after + 1;
        while (search <= text.Length - width)
        {
            var found = text.IndexOf(new string(c, width), search, StringComparison.Ordinal);
            if (found < 0) return null;
            var run = Count(text, found, c);
            var end = found + run;
            var valid = !char.IsWhiteSpace(text[found - 1])
                && (c != '_' || end >= text.Length || !char.IsLetterOrDigit(text[end]))
                && (run == width || (width == 1 && run >= 3) || (width == 2 && run >= 2));
            if (valid)
            {
                // With a longer closing run, the innermost delimiter closes last.
                return found + run - width;
            }
            search = end;
        }
        return null;
    }

    /// <summary><c>[label](destination)</c> starting at <paramref name="open"/>.</summary>
    private static (int LabelEnd, int End)? LinkEnd(string text, int open)
    {
        var depth = 0;
        for (var index = open; index < text.Length; index++)
        {
            switch (text[index])
            {
                case '\\':
                    index++;
                    break;
                case '[':
                    depth++;
                    break;
                case ']':
                    depth--;
                    if (depth > 0) break;
                    if (index + 1 >= text.Length || text[index + 1] != '(') return null;
                    var parens = 0;
                    for (var end = index + 1; end < text.Length; end++)
                    {
                        if (text[end] == '(') parens++;
                        else if (text[end] == ')' && --parens == 0) return (index, end + 1);
                    }
                    return null;
            }
        }
        return null;
    }

    private static int Count(string text, int index, char c)
    {
        var end = index;
        while (end < text.Length && text[end] == c) end++;
        return end - index;
    }

    private static void Add(List<SearchInlineRun> runs, string text, SearchInlineStyle style)
    {
        if (text.Length == 0) return;
        if (runs.Count > 0 && runs[^1].Style == style) runs[^1] = runs[^1] with { Text = runs[^1].Text + text };
        else runs.Add(new SearchInlineRun(text, style));
    }
}
