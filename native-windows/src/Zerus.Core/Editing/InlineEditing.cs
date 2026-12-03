namespace Zerus.Core.Editing;

/// <summary>
/// A block's inline Markdown as the editor shows it while editing
/// (MacRichEditor): the formatted text without its syntax, with each shown
/// character's source range. Escapes take their backslash, and an image or
/// a <c>&lt;br&gt;</c> is one unit: every character it shows covers its whole
/// markup.
/// </summary>
public sealed class InlineRendering
{
    private InlineRendering(string source, string display, InlineStyle[] styles, string?[] targets, int[] starts, int[] ends)
    {
        Source = source;
        Display = display;
        Styles = styles;
        Targets = targets;
        Starts = starts;
        Ends = ends;
    }

    public string Source { get; }

    /// <summary>The shown text (a <c>&lt;br&gt;</c> shows as <c>\n</c>).</summary>
    public string Display { get; }

    public IReadOnlyList<InlineStyle> Styles { get; }

    /// <summary>Each shown character's link or image target, if any.</summary>
    public IReadOnlyList<string?> Targets { get; }

    /// <summary>Source start of each shown character.</summary>
    public IReadOnlyList<int> Starts { get; }

    /// <summary>Source end (exclusive) of each shown character.</summary>
    public IReadOnlyList<int> Ends { get; }

    public int Length => Display.Length;

    /// <summary>The source shown unchanged (code blocks): every offset maps to itself.</summary>
    public static InlineRendering Plain(string source)
    {
        var starts = Enumerable.Range(0, source.Length).ToArray();
        return new InlineRendering(source, source, new InlineStyle[source.Length], new string?[source.Length], starts, starts.Select(start => start + 1).ToArray());
    }

    public static InlineRendering Of(string source)
    {
        var runs = InlineMarkdown.Parse(source);
        var atomic = InlineMarkdown.Constructs(source).Where(construct => construct.Atomic).ToList();
        var length = runs.Sum(run => run.Text.Length);
        var styles = new InlineStyle[length];
        var targets = new string?[length];
        var starts = new int[length];
        var ends = new int[length];
        var shown = new HashSet<int>();
        foreach (var run in runs) shown.UnionWith(run.SourceOffsets);
        var index = 0;
        foreach (var run in runs)
        {
            for (var k = 0; k < run.Text.Length; k++, index++)
            {
                var offset = k < run.SourceOffsets.Length ? run.SourceOffsets[k] : run.SourceOffsets.LastOrDefault();
                styles[index] = run.Style;
                targets[index] = run.Target;
                if (atomic.FirstOrDefault(unit => offset >= unit.Start && offset < unit.End) is { } unit)
                {
                    starts[index] = unit.Start;
                    ends[index] = unit.End;
                    continue;
                }
                // An escaped character takes its backslash with it.
                starts[index] = offset > 0 && source[offset - 1] == '\\' && !shown.Contains(offset - 1) ? offset - 1 : offset;
                ends[index] = offset + 1;
            }
        }
        return new InlineRendering(source, string.Concat(runs.Select(run => run.Text)), styles, targets, starts, ends);
    }

    /// <summary>The source offset of a caret between shown characters: the
    /// start and end are the source's; elsewhere right after the previous
    /// character (inside its formatting).</summary>
    public int CaretToSource(int display)
    {
        if (display <= 0) return 0;
        if (display >= Length) return Source.Length;
        return Ends[display - 1];
    }

    /// <summary>Source start of a selection starting before shown character <paramref name="display"/>.</summary>
    public int SelectionStartToSource(int display) => display >= Length ? Source.Length : Starts[Math.Max(display, 0)];

    /// <summary>Source end of a selection ending after shown character <paramref name="display"/> − 1.</summary>
    public int SelectionEndToSource(int display) => display <= 0 ? 0 : Ends[Math.Min(display, Length) - 1];

    /// <summary>The shown caret position for a source offset: after every
    /// character that ends at or before it.</summary>
    public int CaretToDisplay(int source)
    {
        var count = 0;
        while (count < Length && Ends[count] <= source) count++;
        return count;
    }

    /// <summary>The shown end of a source selection ending at <paramref name="source"/>.</summary>
    public int SelectionEndToDisplay(int source)
    {
        var count = 0;
        while (count < Length && Starts[count] < source) count++;
        return count;
    }
}

/// <summary>
/// Turns an edit of the shown text (InlineRendering) into an edit of the
/// block's Markdown, keeping the formatting of the text around it as the
/// Mac's text view does: typed text takes the formatting before it (not a
/// link's or code's), deleting text that a formatting run cuts closes the
/// run on each side, and Markdown syntax typed as text stays text unless it
/// completes emphasis, code or a link at the caret (MacMarkdown
/// applyInlineShortcut).
/// </summary>
public static class InlineEditing
{
    /// <summary>Characters that finish an inline construct when typed (MacMarkdown applyInlineShortcut).</summary>
    private const string Shortcuts = "*_`)>";

    /// <summary>Characters escaped when typed text would otherwise turn into syntax.</summary>
    private const string Syntax = "\\*_~`[]<>!()";

    private static readonly (string Close, string Open)[] Joins =
    [
        ("***", "***"), ("**", "**"), ("*", "*"), ("___", "___"), ("__", "__"), ("_", "_"), ("~~", "~~"),
        ("</u>", "<u>"), ("</b>", "<b>"), ("</strong>", "<strong>"), ("</i>", "<i>"), ("</em>", "<em>"),
        ("</s>", "<s>"), ("</del>", "<del>"), ("</strike>", "<strike>"),
    ];

    /// <summary>Where the next typed text goes in the source while the caret
    /// stays put: after a completed shortcut, outside it; after a space typed
    /// at the end of formatting (which can't end with one), outside it until
    /// more text follows, which then joins the formatting
    /// (<paramref name="Reopen"/> is where its closing markers start).</summary>
    public sealed record Typing(int Source, int Reopen = -1);

    public readonly record struct Result(string Source, int Caret, Typing? Typing);

    /// <summary>
    /// Replaces shown characters <paramref name="start"/>..<paramref name="end"/>
    /// with <paramref name="inserted"/>. <paramref name="typing"/> (from the
    /// previous edit) places typed text; <paramref name="wrap"/> wraps it in
    /// markers (Bold with nothing selected formats what is typed next).
    /// Returns the new source and the shown caret after the edit.
    /// </summary>
    public static Result Replace(string source, int start, int end, string inserted, Typing? typing = null, (string Open, string Close)? wrap = null)
    {
        var shown = InlineRendering.Of(source);
        start = Math.Clamp(start, 0, shown.Length);
        end = Math.Clamp(end, start, shown.Length);
        if (start < end)
        {
            source = Delete(shown, start, end);
            typing = null;
            shown = InlineRendering.Of(source);
        }
        if (inserted.Length == 0) return new Result(source, Math.Min(start, shown.Length), null);
        return Insert(shown, start, inserted, typing, wrap);
    }

    private static string Delete(InlineRendering shown, int start, int end)
    {
        var source = shown.Source;
        var from = int.MaxValue;
        var to = 0;
        for (var index = start; index < end; index++)
        {
            from = Math.Min(from, shown.Starts[index]);
            to = Math.Max(to, shown.Ends[index]);
        }
        var expected = shown.Display[..start] + shown.Display[end..];
        bool Keeps(string candidate) => Matches(candidate, expected, shown, start, end, start);
        var raw = source.Remove(from, to - from);
        if (Keeps(raw)) return raw;
        var left = InlineMarkdown.Slice(source, 0, from);
        var right = InlineMarkdown.Slice(source, to, source.Length);
        var sliced = left + right;
        if (Keeps(sliced)) return sliced;
        var joined = Join(left, right).Text;
        if (Keeps(joined)) return joined;
        var rawJoined = Join(source[..from], source[to..]).Text;
        return Keeps(rawJoined) ? rawJoined : joined;
    }

    private static Result Insert(InlineRendering shown, int at, string inserted, Typing? typing, (string Open, string Close)? wrap)
    {
        var source = shown.Source;
        var held = typing is { } given && given.Source >= 0 && given.Source <= source.Length && shown.CaretToDisplay(given.Source) == at ? given : null;
        var position = held?.Source ?? TypingPosition(shown, at);
        var (open, close) = wrap ?? (string.Empty, string.Empty);
        var expected = shown.Display[..at] + inserted + shown.Display[at..];
        var caret = at + inserted.Length;
        bool Keeps(string candidate) => Matches(candidate, expected, shown, at, at, caret);

        // Text after a space typed at the end of formatting joins the formatting.
        if (held is { Reopen: >= 0 } reopen && wrap is null && !char.IsWhiteSpace(inserted[0]))
        {
            var closed = Outside(source, reopen.Reopen, _ => true);
            if (closed <= position && source.AsSpan(closed, position - closed).Trim().IsEmpty)
            {
                var spaces = source[closed..position];
                var joined = source[..reopen.Reopen] + spaces + inserted + source[reopen.Reopen..closed] + source[position..];
                if (Matches(joined, expected, shown, Math.Max(0, at - spaces.Length), at, caret)) return new Result(joined, caret, null);
            }
        }

        var raw = source.Insert(position, open + inserted + close);
        if (Keeps(raw)) return new Result(raw, caret, null);

        // A typed closing marker that completes emphasis, code or a link at
        // the caret formats it; typing then continues after it.
        if (wrap is null && inserted.Length == 1 && Shortcuts.Contains(inserted[0], StringComparison.Ordinal) && Completed(shown, raw, at, position + 1) is { } after)
        {
            return new Result(raw, after, new Typing(position + 1));
        }

        // Formatting can't end with a space: it goes after the formatting
        // until more text follows.
        var outside = Outside(source, position, _ => true);
        if (outside != position)
        {
            var plain = source.Insert(outside, open + inserted + close);
            var end = outside + open.Length + inserted.Length + close.Length;
            if (Keeps(plain)) return new Result(plain, caret, new Typing(end, held?.Reopen >= 0 ? held.Reopen : position));
        }

        foreach (var spot in outside == position ? [position] : new[] { position, outside })
        {
            var escaped = source.Insert(spot, open + Escape(inserted) + close);
            if (Keeps(escaped)) return new Result(escaped, caret, null);
        }
        return new Result(raw, Math.Min(caret, InlineRendering.Of(raw).Length), null);
    }

    /// <summary>Where text typed at a shown position goes: inside the
    /// formatting before it, but after a link, a note link, code or an image.</summary>
    private static int TypingPosition(InlineRendering shown, int at) =>
        at <= 0 ? 0 : Outside(shown.Source, shown.Ends[at - 1], style => (style & (InlineStyle.Link | InlineStyle.WikiLink | InlineStyle.Code | InlineStyle.Image)) != 0);

    /// <summary>Moves <paramref name="position"/> past the closing markers of
    /// the chosen constructs whose content ends there.</summary>
    private static int Outside(string source, int position, Func<InlineStyle, bool> leave)
    {
        var constructs = InlineMarkdown.Constructs(source);
        var moved = true;
        while (moved)
        {
            moved = false;
            foreach (var construct in constructs)
            {
                if (construct.ContentEnd == position && construct.End > position && !construct.Atomic && leave(construct.Style))
                {
                    position = construct.End;
                    moved = true;
                }
            }
        }
        return position;
    }

    /// <summary>The shown caret after a construct the typed character
    /// completed, if typing it only turned the syntax before the caret
    /// into formatting.</summary>
    private static int? Completed(InlineRendering before, string candidate, int at, int typedEnd)
    {
        if (!InlineMarkdown.Constructs(candidate).Any(construct => construct.End == typedEnd && !construct.Atomic && construct.Start < typedEnd - 1)) return null;
        var after = InlineRendering.Of(candidate);
        var tail = before.Length - at;
        var head = after.Length - tail;
        if (head < 0 || head >= at + 1) return null;
        for (var k = 0; k < tail; k++)
        {
            if (after.Display[head + k] != before.Display[at + k] || after.Styles[head + k] != before.Styles[at + k]) return null;
        }
        // Only syntax characters went away.
        var typed = before.Display[..at] + candidate[typedEnd - 1];
        var j = 0;
        for (var k = 0; k < typed.Length && j < head; k++)
        {
            if (typed[k] == after.Display[j]) j++;
        }
        return j == head ? head : null;
    }

    /// <summary>Whether <paramref name="candidate"/> shows
    /// <paramref name="expected"/> with the text outside the edit formatted as before.</summary>
    private static bool Matches(string candidate, string expected, InlineRendering before, int start, int end, int insertedEnd)
    {
        var after = InlineRendering.Of(candidate);
        if (after.Display != expected) return false;
        for (var k = 0; k < start; k++)
        {
            if (after.Styles[k] != before.Styles[k] || after.Targets[k] != before.Targets[k]) return false;
        }
        for (var k = end; k < before.Length; k++)
        {
            var shifted = k - end + insertedEnd;
            if (after.Styles[shifted] != before.Styles[k] || after.Targets[shifted] != before.Targets[k]) return false;
        }
        return true;
    }

    /// <summary>
    /// Two blocks' Markdown joined into one (Backspace at the start of a
    /// block), shown as the two texts were: formatting that ends where the
    /// same formatting starts becomes one run (<c>**ab**</c> + <c>**cd**</c>
    /// is <c>**abcd**</c>). <see cref="Caret"/> is where the second text starts.
    /// </summary>
    public static (string Text, int Caret) Concat(string left, string right)
    {
        var raw = left + right;
        var first = InlineRendering.Of(left);
        var second = InlineRendering.Of(right);
        bool Shows(string candidate)
        {
            var after = InlineRendering.Of(candidate);
            if (after.Display != first.Display + second.Display) return false;
            for (var k = 0; k < after.Length; k++)
            {
                var (style, target) = k < first.Length ? (first.Styles[k], first.Targets[k]) : (second.Styles[k - first.Length], second.Targets[k - first.Length]);
                if (after.Styles[k] != style || after.Targets[k] != target) return false;
            }
            return true;
        }
        if (Shows(raw)) return (raw, left.Length);
        var joined = Join(left, right);
        return Shows(joined.Text) ? joined : (raw, left.Length);
    }

    /// <summary>Splits a block's Markdown at a source offset (Enter),
    /// closing formatting the split cuts on each side.</summary>
    public static (string Left, string Right) Split(string source, int offset)
    {
        offset = Math.Clamp(offset, 0, source.Length);
        return (InlineMarkdown.Slice(source, 0, offset), InlineMarkdown.Slice(source, offset, source.Length));
    }

    /// <summary>Joins two parts, dropping a closing marker that meets the same
    /// opening marker; <c>Caret</c> is where the right part starts.</summary>
    private static (string Text, int Caret) Join(string left, string right)
    {
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var (close, open) in Joins)
            {
                if (left.EndsWith(close, StringComparison.OrdinalIgnoreCase) && right.StartsWith(open, StringComparison.OrdinalIgnoreCase))
                {
                    left = left[..^close.Length];
                    right = right[open.Length..];
                    changed = true;
                    break;
                }
            }
        }
        return (left + right, left.Length);
    }

    private static string Escape(string text)
    {
        var output = new System.Text.StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (Syntax.Contains(c, StringComparison.Ordinal)) output.Append('\\');
            output.Append(c);
        }
        return output.ToString();
    }
}
