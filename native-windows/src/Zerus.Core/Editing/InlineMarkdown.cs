using System.Text;

namespace Zerus.Core.Editing;

[Flags]
public enum InlineStyle
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Code = 4,
    Strike = 8,
    Link = 16,
    WikiLink = 32,
    Image = 64,
    Underline = 128,
}

/// <summary>A run of displayed text. <see cref="SourceOffsets"/> holds, for
/// each displayed character, its index in the block's source text.</summary>
public sealed record InlineRun(string Text, InlineStyle Style, string? Target, int[] SourceOffsets);

/// <summary>A formatting construct in a block's source (InlineMarkdown.Constructs).</summary>
public sealed record InlineConstruct(int Start, int ContentStart, int ContentEnd, int End, InlineStyle Style, bool Atomic);

/// <summary>Formats a block's inline Markdown for display. A small, forgiving
/// scanner: anything it does not recognise, including unmatched markers, is
/// shown literally. It never changes the source.</summary>
public static class InlineMarkdown
{
    public static List<InlineRun> Parse(string source)
    {
        var runs = new List<InlineRun>();
        Scan(source, 0, source.Length, InlineStyle.None, runs);
        return Merge(runs);
    }

    /// <summary>The source index for a displayed character offset, so a click
    /// on formatted text places the caret on the same character.</summary>
    public static int SourceOffset(IReadOnlyList<InlineRun> runs, int displayOffset)
    {
        var remaining = displayOffset;
        foreach (var run in runs)
        {
            if (remaining < run.SourceOffsets.Length)
            {
                return run.SourceOffsets[Math.Max(remaining, 0)];
            }
            remaining -= run.SourceOffsets.Length;
        }
        var last = runs.Count > 0 ? runs[^1] : null;
        return last is null || last.SourceOffsets.Length == 0 ? 0 : last.SourceOffsets[^1] + 1;
    }

    private enum ConstructKind { Marked, BareWiki, Autolink, Atomic }

    /// <summary>A formatting construct in the source: its markers around
    /// <c>[ContentStart, ContentEnd)</c>.</summary>
    private sealed record Construct(int Start, int ContentStart, int ContentEnd, int End, ConstructKind Kind, string? Target, InlineStyle Style = InlineStyle.None)
    {
        public List<Construct> Children { get; } = [];
    }

    /// <summary>
    /// The Markdown for source characters <paramref name="start"/>..<paramref name="end"/>
    /// as the Mac copies a selection (MacMarkdown.markdown of the selected
    /// attributed text): formatting, links and code that the range cuts keep
    /// their markers around the selected part (<c>**ld**</c>,
    /// <c>[ite](https://…)</c>, <c>[[zerus:id|Pla]]</c>); constructs wholly
    /// inside keep their exact source; an image is all or nothing; syntax
    /// characters outside the selected text are dropped.
    /// </summary>
    public static string Slice(string source, int start, int end)
    {
        start = Math.Clamp(start, 0, source.Length);
        end = Math.Clamp(end, start, source.Length);
        if (start == end) return string.Empty;
        var found = new List<Construct>();
        Scan(source, 0, source.Length, InlineStyle.None, [], found);
        // Nest the constructs (each lies wholly inside or outside another).
        var roots = new List<Construct>();
        var open = new Stack<Construct>();
        foreach (var construct in found.OrderBy(item => item.Start).ThenByDescending(item => item.End))
        {
            while (open.Count > 0 && open.Peek().End <= construct.Start) open.Pop();
            (open.Count > 0 ? open.Peek().Children : roots).Add(construct);
            open.Push(construct);
        }
        return Emit(source, start, end, roots);
    }

    /// <summary>The formatting constructs in a block's source, outermost
    /// first: markers around <c>[ContentStart, ContentEnd)</c>. An atomic
    /// construct (an image, a <c>&lt;br&gt;</c>) has no editable content.</summary>
    public static List<InlineConstruct> Constructs(string source)
    {
        var found = new List<Construct>();
        Scan(source, 0, source.Length, InlineStyle.None, [], found);
        return found
            .OrderBy(item => item.Start).ThenByDescending(item => item.End)
            .Select(item => new InlineConstruct(item.Start, item.ContentStart, item.ContentEnd, item.End, item.Style, item.Kind == ConstructKind.Atomic))
            .ToList();
    }

    private static string Emit(string s, int a, int b, List<Construct> level)
    {
        var output = new StringBuilder();
        var position = a;
        foreach (var construct in level)
        {
            if (construct.End <= a || construct.Start >= b) continue;
            if (construct.Start >= a && construct.End <= b) continue; // whole: copied exactly below
            if (construct.Start > position) output.Append(s, position, construct.Start - position);
            if (construct.Kind == ConstructKind.Atomic)
            {
                // An image is one character: selected when the range starts at or before it.
                if (construct.Start >= a) output.Append(s, construct.Start, construct.End - construct.Start);
            }
            else
            {
                var from = Math.Max(a, construct.ContentStart);
                var to = Math.Min(b, construct.ContentEnd);
                if (from < to)
                {
                    var (opener, closer) = construct.Kind switch
                    {
                        ConstructKind.BareWiki => ("[[" + construct.Target + "|", "]]"),
                        ConstructKind.Autolink => ("[", "](" + construct.Target + ")"),
                        _ => (s[construct.Start..construct.ContentStart], s[construct.ContentEnd..construct.End]),
                    };
                    output.Append(opener).Append(Emit(s, from, to, construct.Children)).Append(closer);
                }
            }
            position = Math.Min(b, construct.End);
        }
        if (position < b) output.Append(s, position, b - position);
        return output.ToString();
    }

    private static void Scan(string s, int start, int end, InlineStyle style, List<InlineRun> runs, List<Construct>? found = null)
    {
        var text = new StringBuilder();
        var offsets = new List<int>();

        void Flush()
        {
            if (text.Length == 0) return;
            runs.Add(new InlineRun(text.ToString(), style, null, offsets.ToArray()));
            text.Clear();
            offsets.Clear();
        }

        void Literal(int index)
        {
            text.Append(s[index]);
            offsets.Add(index);
        }

        var i = start;
        while (i < end)
        {
            var c = s[i];

            if (c == '\\' && i + 1 < end && IsPunctuation(s[i + 1]))
            {
                text.Append(s[i + 1]);
                offsets.Add(i + 1);
                i += 2;
                continue;
            }

            if (c == '`')
            {
                var ticks = Run(s, i, end, '`');
                var close = FindRun(s, i + ticks, end, '`', ticks);
                if (close >= 0)
                {
                    Flush();
                    var contentStart = i + ticks;
                    found?.Add(new Construct(i, contentStart, close, close + ticks, ConstructKind.Marked, null, InlineStyle.Code));
                    runs.Add(new InlineRun(s[contentStart..close], style | InlineStyle.Code, null, Range(contentStart, close)));
                    i = close + ticks;
                    continue;
                }
                for (var k = 0; k < ticks; k++) Literal(i + k);
                i += ticks;
                continue;
            }

            if (c == '[' && i + 1 < end && s[i + 1] == '[')
            {
                var close = s.IndexOf("]]", i + 2, end - i - 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    Flush();
                    var inner = s[(i + 2)..close];
                    var pipe = inner.IndexOf('|', StringComparison.Ordinal);
                    var labelStart = pipe >= 0 ? i + 2 + pipe + 1 : i + 2;
                    var target = pipe >= 0 ? inner[..pipe] : inner;
                    found?.Add(new Construct(i, labelStart, close, close + 2, pipe >= 0 ? ConstructKind.Marked : ConstructKind.BareWiki, target, InlineStyle.WikiLink));
                    runs.Add(new InlineRun(s[labelStart..close], style | InlineStyle.WikiLink, target, Range(labelStart, close)));
                    i = close + 2;
                    continue;
                }
            }

            if ((c == '[' || (c == '!' && i + 1 < end && s[i + 1] == '[')) && TryLink(s, c == '!' ? i + 1 : i, end) is { } link)
            {
                Flush();
                if (c == '!')
                {
                    found?.Add(new Construct(i, i, i, link.End, ConstructKind.Atomic, null, InlineStyle.Image));
                    var label = link.LabelEnd > link.LabelStart ? s[link.LabelStart..link.LabelEnd] : "image";
                    runs.Add(new InlineRun("🖼 " + label, style | InlineStyle.Image, link.Url,
                        [i, i, i, .. (link.LabelEnd > link.LabelStart ? Range(link.LabelStart, link.LabelEnd) : Enumerable.Repeat(link.LabelStart, 5).ToArray())]));
                }
                else
                {
                    var before = runs.Count;
                    found?.Add(new Construct(i, link.LabelStart, link.LabelEnd, link.End, ConstructKind.Marked, null, InlineStyle.Link));
                    Scan(s, link.LabelStart, link.LabelEnd, style | InlineStyle.Link, runs, found);
                    for (var r = before; r < runs.Count; r++)
                    {
                        runs[r] = runs[r] with { Target = link.Url };
                    }
                }
                i = link.End;
                continue;
            }

            // Inline HTML the Apple apps write and read (NativeInlineHTML.paired):
            // <u>, <b>/<strong>, <i>/<em>, <s>/<del>/<strike> and <br>.
            if (c == '<' && HtmlTag(s, i, end) is { } tag)
            {
                if (tag.Style == InlineStyle.None)
                {
                    Flush();
                    found?.Add(new Construct(i, i, i, tag.OpenEnd, ConstructKind.Atomic, null));
                    runs.Add(new InlineRun("\n", style, null, [i]));
                    i = tag.OpenEnd;
                    continue;
                }
                var closing = "</" + tag.Name + ">";
                var close = s.IndexOf(closing, tag.OpenEnd, end - tag.OpenEnd, StringComparison.OrdinalIgnoreCase);
                if (close > tag.OpenEnd)
                {
                    Flush();
                    found?.Add(new Construct(i, tag.OpenEnd, close, close + closing.Length, ConstructKind.Marked, null, tag.Style));
                    Scan(s, tag.OpenEnd, close, style | tag.Style, runs, found);
                    i = close + closing.Length;
                    continue;
                }
            }

            // A sized image the Apple apps write as <img src alt width height>.
            if (c == '<' && i + 4 < end && string.Compare(s, i, "<img", 0, 4, StringComparison.OrdinalIgnoreCase) == 0)
            {
                var close = s.IndexOf('>', i, end - i);
                if (close > i && ImageMarkup.Parse(s[i..(close + 1)]) is { } image)
                {
                    Flush();
                    found?.Add(new Construct(i, i, i, close + 1, ConstructKind.Atomic, null, InlineStyle.Image));
                    var label = "🖼 " + (image.Caption.Length > 0 ? image.Caption : "image");
                    runs.Add(new InlineRun(label, style | InlineStyle.Image, image.Reference, Enumerable.Repeat(i, label.Length).ToArray()));
                    i = close + 1;
                    continue;
                }
            }

            if (c == '<' && TryAutolink(s, i, end) is { } autolinkEnd)
            {
                Flush();
                found?.Add(new Construct(i, i + 1, autolinkEnd - 1, autolinkEnd, ConstructKind.Autolink, s[(i + 1)..(autolinkEnd - 1)], InlineStyle.Link));
                runs.Add(new InlineRun(s[(i + 1)..(autolinkEnd - 1)], style | InlineStyle.Link, s[(i + 1)..(autolinkEnd - 1)], Range(i + 1, autolinkEnd - 1)));
                i = autolinkEnd;
                continue;
            }

            if (c is '*' or '_' or '~')
            {
                var count = Run(s, i, end, c);
                var width = c == '~' ? (count >= 2 ? 2 : 0) : Math.Min(count, 3);
                if (width > 0 && CanOpen(s, i, i + count, end, c))
                {
                    var close = FindClosing(s, i + width, end, c, width);
                    if (close >= 0)
                    {
                        Flush();
                        var add = c == '~' ? InlineStyle.Strike : width switch
                        {
                            1 => InlineStyle.Italic,
                            2 => InlineStyle.Bold,
                            _ => InlineStyle.Bold | InlineStyle.Italic,
                        };
                        found?.Add(new Construct(i, i + width, close, close + width, ConstructKind.Marked, null, add));
                        Scan(s, i + width, close, style | add, runs, found);
                        i = close + width;
                        continue;
                    }
                }
                for (var k = 0; k < count; k++) Literal(i + k);
                i += count;
                continue;
            }

            Literal(i);
            i++;
        }
        Flush();
    }

    private readonly record struct HtmlSpan(string Name, InlineStyle Style, int OpenEnd);

    /// <summary>An opening formatting tag or a <c>&lt;br&gt;</c> at
    /// <paramref name="open"/> (case-insensitive, no attributes); a line
    /// break has no style.</summary>
    private static HtmlSpan? HtmlTag(string s, int open, int end)
    {
        var limit = Math.Min(end, open + 9);
        if (limit <= open + 1) return null;
        var close = s.IndexOf('>', open + 1, limit - open - 1);
        if (close < 0) return null;
        var name = s[(open + 1)..close].ToLowerInvariant();
        if (name is "br" or "br/" or "br /") return new HtmlSpan("br", InlineStyle.None, close + 1);
        InlineStyle? style = name switch
        {
            "u" => InlineStyle.Underline,
            "b" or "strong" => InlineStyle.Bold,
            "i" or "em" => InlineStyle.Italic,
            "s" or "del" or "strike" => InlineStyle.Strike,
            _ => null,
        };
        return style is { } found ? new HtmlSpan(name, found, close + 1) : null;
    }

    private readonly record struct LinkSpan(int LabelStart, int LabelEnd, string Url, int End);

    private static LinkSpan? TryLink(string s, int open, int end)
    {
        var depth = 0;
        for (var i = open; i < end; i++)
        {
            if (s[i] == '\\') { i++; continue; }
            if (s[i] == '[') depth++;
            else if (s[i] == ']' && --depth == 0)
            {
                if (i + 1 >= end || s[i + 1] != '(') return null;
                var close = s.IndexOf(')', i + 2);
                if (close < 0 || close >= end) return null;
                var url = s[(i + 2)..close].Trim();
                var space = url.IndexOf(' ', StringComparison.Ordinal);
                if (space > 0) url = url[..space];
                return new LinkSpan(open + 1, i, url.Trim('<', '>'), close + 1);
            }
        }
        return null;
    }

    private static int? TryAutolink(string s, int open, int end)
    {
        var close = s.IndexOf('>', open + 1);
        if (close < 0 || close >= end) return null;
        var inner = s[(open + 1)..close];
        return (inner.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || inner.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || inner.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            && !inner.Contains(' ', StringComparison.Ordinal)
            ? close + 1
            : null;
    }

    /// <summary>Emphasis must hug its content; underscores must not sit inside words.</summary>
    private static bool CanOpen(string s, int start, int afterRun, int end, char marker)
    {
        if (afterRun >= end || char.IsWhiteSpace(s[afterRun])) return false;
        return marker != '_' || start == 0 || !char.IsLetterOrDigit(s[start - 1]);
    }

    private static int FindClosing(string s, int from, int end, char marker, int width)
    {
        for (var i = from; i < end; i++)
        {
            if (s[i] == '\\') { i++; continue; }
            if (s[i] == '`')
            {
                var ticks = Run(s, i, end, '`');
                var close = FindRun(s, i + ticks, end, '`', ticks);
                if (close >= 0) { i = close + ticks - 1; continue; }
            }
            if (s[i] != marker) continue;
            var count = Run(s, i, end, marker);
            if (count >= width && i > from && !char.IsWhiteSpace(s[i - 1])
                && (marker != '_' || i + count >= end || !char.IsLetterOrDigit(s[i + count])))
            {
                // For a longer closing run, close on its last characters.
                return i + count - width;
            }
            i += count - 1;
        }
        return -1;
    }

    private static int Run(string s, int i, int end, char c)
    {
        var count = 0;
        while (i + count < end && s[i + count] == c) count++;
        return count;
    }

    private static int FindRun(string s, int from, int end, char c, int length)
    {
        for (var i = from; i < end; i++)
        {
            if (s[i] != c) continue;
            var count = Run(s, i, end, c);
            if (count == length) return i;
            i += count - 1;
        }
        return -1;
    }

    private static int[] Range(int start, int end) => Enumerable.Range(start, Math.Max(end - start, 0)).ToArray();

    private static bool IsPunctuation(char c) => char.IsAsciiLetterOrDigit(c) is false && c is > ' ' and < (char)127;

    private static List<InlineRun> Merge(List<InlineRun> runs)
    {
        var merged = new List<InlineRun>();
        foreach (var run in runs.Where(run => run.Text.Length > 0))
        {
            if (merged.Count > 0 && merged[^1].Style == run.Style && merged[^1].Target == run.Target)
            {
                merged[^1] = merged[^1] with { Text = merged[^1].Text + run.Text, SourceOffsets = [.. merged[^1].SourceOffsets, .. run.SourceOffsets] };
            }
            else
            {
                merged.Add(run);
            }
        }
        return merged;
    }
}
