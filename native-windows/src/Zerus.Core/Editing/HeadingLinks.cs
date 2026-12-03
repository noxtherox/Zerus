using System.Globalization;
using System.Text;

namespace Zerus.Core.Editing;

/// <summary>A heading of a note body: its block, level, displayed title and
/// link anchor (MacHeadings.entries).</summary>
public sealed record HeadingAnchor(int Block, int Level, string Title, string Id, int Offset);

/// <summary>
/// Heading links (<c>[[Note#Heading]]</c>, <c>[label](Note.md#heading)</c>,
/// <c>[[#Heading]]</c>) and linked-note previews, ported from
/// <c>MacHeadings.swift</c> and <c>MacNotePreview.swift</c>.
/// </summary>
public static class HeadingLinks
{
    /// <summary>The headings of a body in order, with GitHub-style anchors made
    /// unique by <c>-1</c>, <c>-2</c>… suffixes; an empty slug is "section".</summary>
    public static List<HeadingAnchor> Entries(BlockDocument document)
    {
        var result = new List<HeadingAnchor>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        var offset = 0;
        for (var index = 0; index < document.Blocks.Count; index++)
        {
            var block = document.Blocks[index];
            if (block.Kind == BlockKind.Heading)
            {
                var title = BlockDocument.OneLine(string.Concat(InlineMarkdown.Parse(block.Text).Select(run => run.Text))).Trim();
                var root = Slug(title) is { Length: > 0 } slug ? slug : "section";
                var id = root;
                for (var suffix = 1; used.Contains(id); suffix++) id = root + "-" + suffix.ToString(CultureInfo.InvariantCulture);
                used.Add(id);
                result.Add(new HeadingAnchor(index, block.HeadingLevel, title, id, offset));
            }
            offset += block.Source.Length;
        }
        return result;
    }

    /// <summary>MacHeadings.slug: lowercased words of letters, digits, marks,
    /// <c>_</c> and <c>-</c>, joined by hyphens.</summary>
    public static string Slug(string title)
    {
        var normalized = title.Normalize(NormalizationForm.FormC).ToLowerInvariant();
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (var rune in normalized.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune))
            {
                if (word.Length > 0) words.Add(word.ToString());
                word.Clear();
                continue;
            }
            var category = Rune.GetUnicodeCategory(rune);
            var keep = Rune.IsLetter(rune) || Rune.IsDigit(rune) || rune.Value is '_' or '-'
                || category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
            // Variation selectors are dropped like the Mac.
            if (keep && !(rune.Value is >= 0xFE00 and <= 0xFE0F) && !(rune.Value is >= 0xE0100 and <= 0xE01EF))
            {
                word.Append(rune.ToString());
            }
        }
        if (word.Length > 0) words.Add(word.ToString());
        return string.Join("-", words);
    }

    /// <summary>MacHeadings.target: the anchor equal to the fragment, else the
    /// first heading whose title matches it ignoring case.</summary>
    public static HeadingAnchor? Target(string fragment, IReadOnlyList<HeadingAnchor> headings)
    {
        var query = fragment.Normalize(NormalizationForm.FormC);
        var lowered = query.ToLowerInvariant();
        return headings.FirstOrDefault(heading => heading.Id == lowered)
            ?? headings.FirstOrDefault(heading => string.Equals(heading.Title.Normalize(NormalizationForm.FormC), query, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Splits a link target into note and heading: <c>Note#Heading</c>
    /// → ("Note", "Heading"); <c>#Heading</c> → ("", "Heading"). Percent
    /// escapes in a Markdown link fragment are decoded.</summary>
    public static (string Note, string? Heading) Split(string target)
    {
        var hash = target.IndexOf('#', StringComparison.Ordinal);
        if (hash < 0) return (target, null);
        var heading = target[(hash + 1)..];
        try
        {
            heading = Uri.UnescapeDataString(heading);
        }
        catch (UriFormatException)
        {
        }
        return (target[..hash], heading.Length == 0 ? null : heading);
    }

    /// <summary>MacNotePreviewSnapshot.excerpt: the body from the linked
    /// heading (or after a leading title heading), trimmed, at most 3,000
    /// characters.</summary>
    public static string Excerpt(string content, string title, string? heading)
    {
        var document = BlockDocument.Parse(content);
        var body = Frontmatter.NoteBody(content);
        var headings = Entries(document);
        var start = 0;
        if (heading is not null && Target(heading, headings) is { } target)
        {
            start = target.Offset;
        }
        else if (heading is null && headings.Count > 0 && headings[0].Offset == 0 && headings[0].Level == 1 && headings[0].Title == title)
        {
            start = document.Blocks[0].Source.Length;
        }
        start = Math.Min(start, body.Length);
        var text = body[start..].Trim();
        return text.Length <= 3000 ? text : text[..3000];
    }
}
