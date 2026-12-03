using System.Text.RegularExpressions;

namespace Zerus.Core;

/// <summary>A run of paragraph lines found by <see cref="MoveMarkdown.Paragraphs"/>.
/// <see cref="Start"/>/<see cref="End"/> are the first line's start and the
/// last line's content end. <see cref="TopLevel"/> is false for runs that
/// begin inside a list item or block quote (never document-level
/// paragraphs). <see cref="Uncertain"/> marks runs whose block structure
/// cmark could resolve differently.</summary>
internal readonly record struct ParagraphRun(int Start, int End, int FirstLine, int LastLine, bool TopLevel, bool Uncertain);

internal static partial class MoveMarkdown
{
    /// <summary>The paragraph-shaped line runs of <paramref name="body"/>
    /// (fenced/indented code, HTML blocks, headings, tables and thematic
    /// breaks excluded), with the line table they index.</summary>
    internal static (List<ParagraphRun> Runs, List<TextLine> Lines) Paragraphs(string body)
    {
        var scanner = new Scanner(body);
        return (scanner.ParagraphRuns(), Lines(body));
    }

    private sealed partial class Scanner
    {
        public List<ParagraphRun> ParagraphRuns()
        {
            var runs = new List<ParagraphRun>();
            var index = 0;
            while (index < _lines.Count)
            {
                if (_kinds[index] != LineKind.Text)
                {
                    index++;
                    continue;
                }
                var first = index;
                var last = index;
                while (last + 1 < _lines.Count && _kinds[last + 1] == LineKind.Text) last++;
                index = last + 1;
                var firstText = LineText(_text, _lines[first]);
                var topLevel = !ContainerMarker().IsMatch(firstText);
                // A following underline turns the run into a setext heading.
                if (last + 1 < _lines.Count && Underline().IsMatch(LineText(_text, _lines[last + 1])))
                {
                    continue;
                }
                var uncertain = HasUnicodeLineSeparators(_text)
                    || Enumerable.Range(first, last - first + 1).Any(line => _uncertainLine[line])
                    || (first > 0 && _kinds[first - 1] is LineKind.Table or LineKind.Uncertain)
                    || (_containerBefore[first] && Indentation(firstText) > 0)
                    || Enumerable.Range(first + 1, last - first).Any(line =>
                        ContainerMarker().IsMatch(LineText(_text, _lines[line])) || Underline().IsMatch(LineText(_text, _lines[line])));
                runs.Add(new ParagraphRun(_lines[first].Start, _lines[last].ContentEnd, first, last, topLevel, uncertain));
            }
            return runs;
        }
    }

    [GeneratedRegex(@"^ {0,3}(?:=+|-+)[ \t]*$")]
    private static partial Regex Underline();
}
