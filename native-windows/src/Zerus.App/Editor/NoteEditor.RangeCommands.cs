using Windows.System;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>
/// Commands on a selection spanning blocks (MacMarkdown.action,
/// MacListEditing.formatting/indent): paragraph styles, lists and quotes,
/// inline formatting and Tab/Shift+Tab apply to every block in the text range
/// or block selection, as one undo step. The selection stays.
/// </summary>
public sealed partial class NoteEditor
{
    /// <summary>The command for a shortcut while a range is selected, or null.</summary>
    private string? RangeShortcut(VirtualKey key, bool ctrl, bool shift)
    {
        if (_text is null && _selection is null) return null;
        var leftAlt = BlockRow.IsDown(VirtualKey.LeftMenu) && !BlockRow.IsDown(VirtualKey.RightMenu);
        return key switch
        {
            VirtualKey.Tab when !ctrl => shift ? "outdent" : "indent",
            VirtualKey.B when ctrl && !shift => "bold",
            VirtualKey.I when ctrl && !shift => "italic",
            VirtualKey.U when ctrl && !shift => "underline",
            VirtualKey.E when ctrl && !shift => "code",
            VirtualKey.Number0 when ctrl && leftAlt => "paragraph",
            >= VirtualKey.Number1 and <= VirtualKey.Number6 when ctrl && leftAlt => "h" + (char)('0' + (key - VirtualKey.Number0)),
            _ => null,
        };
    }

    /// <summary>Runs <paramref name="name"/> over the selected range; false
    /// when nothing spanning blocks is selected or the command isn't one of these.</summary>
    private bool RangeCommand(string name)
    {
        if (_session is null) return false;
        int from, fromOffset, to, toOffset;
        if (_text is not null)
        {
            var (start, end) = TextRange;
            (from, fromOffset, to, toOffset) = (start.Block, start.Offset, end.Block, end.Offset);
        }
        else if (_selection is not null)
        {
            (from, to) = Range;
            (fromOffset, toOffset) = (0, Document.RangeLength(to));
        }
        else
        {
            return false;
        }
        var caret = new CaretTarget(from, fromOffset);
        (BlockKind Kind, int Level)? style = name switch
        {
            "paragraph" => (BlockKind.Paragraph, 0),
            ['h', var digit] when digit is >= '1' and <= '6' => (BlockKind.Heading, digit - '0'),
            "bullet" => (BlockKind.Bullet, 0),
            "ordered" => (BlockKind.Ordered, 0),
            "checklist" => (BlockKind.Task, 0),
            "quote" => (BlockKind.Quote, 0),
            _ => null,
        };
        (string Open, string Close)? markers = name switch
        {
            "bold" => ("**", "**"),
            "italic" => ("*", "*"),
            "underline" => ("<u>", "</u>"),
            "code" => ("`", "`"),
            _ => null,
        };
        if (style is { } paragraphStyle)
        {
            Record(ChangeKind.Structure, caret);
            Document.ConvertRange(from, to, paragraphStyle.Kind, Math.Max(1, paragraphStyle.Level));
        }
        else if (name is "indent" or "outdent")
        {
            Record(ChangeKind.Structure, caret);
            Document.IndentRange(from, to, name == "outdent");
        }
        else if (markers is { } wrap)
        {
            Record(ChangeKind.Structure, caret);
            if (Document.FormatRange(from, fromOffset, to, toOffset, wrap.Open, wrap.Close) is { } offsets && _text is { } text)
            {
                // The range keeps covering the same text inside the markers.
                var startIsAnchor = text.Anchor.Block < text.Focus.Block || (text.Anchor.Block == text.Focus.Block && text.Anchor.Offset <= text.Focus.Offset);
                var start = new TextEnd(from, offsets.FromOffset);
                var end = new TextEnd(to, offsets.ToOffset);
                _text = startIsAnchor ? (start, end) : (end, start);
            }
        }
        else
        {
            return false;
        }
        _session.MarkChanged();
        Sync();
        RefreshStale();
        Paint();
        return true;
    }
}
