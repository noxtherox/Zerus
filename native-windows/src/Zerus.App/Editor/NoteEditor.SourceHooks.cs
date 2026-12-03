using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>
/// UI test hooks (ZERUS_AUTOMATION=1, through <c>ZERUS_TEST_EDITOR</c>) for
/// source mode commands and Find, typed shortcuts, Continue After Code or
/// Table, the note link picker and the code sheet. Reports go to
/// <c>ZERUS_TEST_EDITOR_REPORT</c> with CR and LF written as <c>\r</c>/<c>\n</c>.
/// None of them touch the clipboard.
/// </summary>
public sealed partial class NoteEditor
{
    private static string Escaped(string text) =>
        text.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);

    private string FileForTest() => Escaped(Document.Serialize());

    private async Task<bool> RunSourceActionAsync(string[] parts)
    {
        if (!App.Automation) return false;
        Problem += (_, message) => Report("problem " + message);
        BlockRow? RowWith(string needle) => _rows.Children.OfType<BlockRow>().FirstOrDefault(row => row.Block.Text.Contains(needle, StringComparison.Ordinal));
        async Task SourceAt(string needle, bool select)
        {
            SourceMode = true;
            await Task.Delay(300);
            var at = Math.Max(0, SourceBox.IndexOf(needle, StringComparison.Ordinal));
            _source.Select(select ? at : at + needle.Length, select ? needle.Length : 0);
        }
        switch (parts)
        {
            case ["source", var commands, var needle, ..]:
                // source|bold,h2|needle[|caret]: commands on the selected needle (or the caret after it).
                await SourceAt(needle, parts.Length < 4 || parts[3] != "caret");
                foreach (var name in commands.Split(','))
                {
                    Command(name);
                    await Task.Delay(400);
                }
                Report($"source file={FileForTest()} selection={_source.SelectionStart},{_source.SelectionLength}");
                return true;
            case ["sourcetype", var needle, var typed]:
                // Text typed into the source box after the needle (\n is a line break).
                await SourceAt(needle, select: false);
                _source.SelectedText = typed.Replace("\\n", "\r", StringComparison.Ordinal);
                await Task.Delay(400);
                Report("sourcetype file=" + FileForTest());
                return true;
            case ["sourcefind", var query, ..]:
                // Find (and with a third part, Replace All) in source.
                await SourceAt(string.Empty, select: false);
                var matches = Find(query);
                ShowMatches(matches, matches.Count > 0 ? 0 : -1, query.Length);
                Report($"sourcefind count={matches.Count} selection={_source.SelectionStart},{_source.SelectionLength} selected={Escaped(_source.SelectedText)}");
                if (parts.Length > 2)
                {
                    var replaced = Replace(matches, query.Length, parts[2]);
                    await Task.Delay(300);
                    Report($"sourcefind replaced={replaced} file={FileForTest()} again={Find(query).Count}");
                }
                return true;
            case ["typed", var needle, var typed] when RowWith(needle.TrimStart('^')) is { } row:
                // Typing one character at a time after the needle, or at the
                // start of its block with a leading "^" (as the box's own edits).
                row.BeginEdit(needle.StartsWith('^') ? 0 : row.Block.Text.IndexOf(needle, StringComparison.Ordinal) + needle.Length);
                await Task.Delay(300);
                // "\n" in the text is Enter.
                foreach (var character in typed.Replace("\\n", "\n", StringComparison.Ordinal))
                {
                    if (EditingRow is not { } editing) break;
                    if (character == '\n') Split(editing, editing.Caret);
                    else editing.InsertAt(editing.Caret, 0, character.ToString());
                    await Task.Delay(250);
                }
                Report($"typed file={FileForTest()} kinds={string.Join(",", Blocks.Select(block => block.Kind + (block.HeadingLevel > 0 ? block.HeadingLevel.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty)))}"
                    + $" editing={(EditingRow is { } now ? IndexOf(now) + ":" + now.Caret : "none")}");
                return true;
            case ["continue", var needle] when RowWith(needle) is { } row:
                // Ctrl+Enter in a code block or table: Continue After Code or Table.
                if (row.Block.Kind == BlockKind.Code) row.BeginEdit(0);
                await Task.Delay(300);
                ContinueAfter(row);
                await Task.Delay(400);
                Report($"continue file={FileForTest()} editing={(EditingRow is { } edited ? IndexOf(edited) + ":" + edited.Block.Kind : "none")}");
                return true;
            case ["notelink", var needle, ..]:
                // The note link picker for the selected needle (in source with a third part "source").
                if (parts.Length > 2 && parts[2] == "source")
                {
                    await SourceAt(needle, select: true);
                }
                else if (RowWith(needle) is { } linkRow)
                {
                    var start = linkRow.Block.Text.IndexOf(needle, StringComparison.Ordinal);
                    linkRow.BeginEdit(start);
                    linkRow.SelectRange(start, needle.Length);
                }
                await Task.Delay(300);
                Command("noteLink");
                await Task.Delay(600);
                Report("notelink open=" + Completion.IsOpen + " " + Completion.Describe());
                Completion.SearchForTest("zz no such note zz");
                await Task.Delay(400);
                Report("notelink none " + Completion.Describe());
                Completion.SearchForTest(needle);
                await Task.Delay(400);
                Report("notelink again " + Completion.Describe());
                return true;
            case ["codesheet", ..]:
                // Insert code block: the sheet opens (fill and save it through UI
                // Automation); the note is reported once it closes.
                if (parts.Length > 1 && parts[1] == "source") await SourceAt(parts.Length > 2 ? parts[2] : string.Empty, select: false);
                else if (parts.Length > 1 && RowWith(parts[1]) is { } codeRow) codeRow.BeginEdit(codeRow.Block.Text.Length);
                var insert = InsertCodeAsync();
                await Task.Delay(800);
                Report("codesheet open=" + (_codeSheet is not null) + " title=" + _codeSheet?.Title);
                await insert;
                Report("codesheet file=" + FileForTest());
                return true;
        }
        return false;
    }
}
