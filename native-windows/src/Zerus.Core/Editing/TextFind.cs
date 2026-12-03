namespace Zerus.Core.Editing;

/// <summary>How a find query must sit in the text (the Mac find bar's
/// Contains / Starts With / Full Word).</summary>
public enum FindMatchMode
{
    Contains,
    StartsWith,
    FullWord,
}

/// <summary>Find options of the Mac find bar (NSTextFinder): Ignore Case,
/// Wrap Around and the match mode.</summary>
public sealed record FindOptions(bool IgnoreCase = true, bool WrapAround = true, FindMatchMode Mode = FindMatchMode.Contains)
{
    public static FindOptions Default { get; } = new();
}

/// <summary>Finds a query in text with <see cref="FindOptions"/>.</summary>
public static class TextFind
{
    /// <summary>Start offsets of non-overlapping matches of <paramref name="query"/>.</summary>
    public static List<int> Matches(string text, string query, FindOptions options)
    {
        var result = new List<int>();
        if (query.Length == 0 || text.Length < query.Length) return result;
        var comparison = options.IgnoreCase ? StringComparison.CurrentCultureIgnoreCase : StringComparison.CurrentCulture;
        var from = 0;
        while (from < text.Length && text.IndexOf(query, from, comparison) is var at and >= 0)
        {
            if (Fits(text, at, query.Length, options.Mode))
            {
                result.Add(at);
                from = at + query.Length;
            }
            else
            {
                // A rejected position may still overlap a valid later one.
                from = at + 1;
            }
        }
        return result;
    }

    /// <summary>The next match index from <paramref name="current"/> by
    /// <paramref name="step"/>, or null past either end without Wrap Around.</summary>
    public static int? Step(int current, int step, int count, bool wrapAround)
    {
        if (count == 0) return null;
        var next = current + step;
        if (next >= 0 && next < count) return next;
        return wrapAround ? (next % count + count) % count : null;
    }

    /// <summary>The source range <c>[Start, End)</c> of displayed characters
    /// <paramref name="displayStart"/>..+<paramref name="length"/> of a line
    /// block's Markdown, or null when the match touches an image (shown as a
    /// label, not as its source text).</summary>
    public static (int Start, int End)? SourceRange(string source, int displayStart, int length)
    {
        if (length <= 0) return null;
        var runs = InlineMarkdown.Parse(source);
        var at = 0;
        foreach (var run in runs)
        {
            if (run.Style.HasFlag(InlineStyle.Image) && displayStart < at + run.Text.Length && displayStart + length > at) return null;
            at += run.Text.Length;
        }
        if (displayStart + length > at) return null;
        var start = InlineMarkdown.SourceOffset(runs, displayStart);
        var end = InlineMarkdown.SourceOffset(runs, displayStart + length - 1) + 1;
        return end > start ? (start, Math.Min(end, source.Length)) : null;
    }

    /// <summary>
    /// Replaces a displayed match in a line block's Markdown (MacNoteFind
    /// replace on the attributed text). A match in plain text is replaced in
    /// place; one that crosses formatting replaces the displayed characters
    /// the way cutting them would (<see cref="InlineMarkdown.Slice"/>):
    /// formatting the match cuts stays closed on each side, so the Markdown
    /// stays balanced and the rest of the text keeps its look. Returns null
    /// when the match can't be replaced (it touches an image).
    /// </summary>
    public static string? ReplaceDisplayed(string source, int displayStart, int length, string replacement)
    {
        if (SourceRange(source, displayStart, length) is not var (start, end)) return null;
        var display = string.Concat(InlineMarkdown.Parse(source).Select(run => run.Text));
        if (end - start == length && string.CompareOrdinal(source, start, display, displayStart, length) == 0)
        {
            return source[..start] + replacement + source[end..];
        }
        return InlineMarkdown.Slice(source, 0, start) + replacement + InlineMarkdown.Slice(source, end, source.Length);
    }

    private static bool Fits(string text, int at, int length, FindMatchMode mode)
    {
        if (mode == FindMatchMode.Contains) return true;
        var startsWord = at == 0 || !IsWord(text[at - 1]);
        if (mode == FindMatchMode.StartsWith) return startsWord;
        var end = at + length;
        return startsWord && (end >= text.Length || !IsWord(text[end]));
    }

    private static bool IsWord(char character) => char.IsLetterOrDigit(character) || character == '_' || character == '\'';
}
