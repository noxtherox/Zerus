using Windows.ApplicationModel.DataTransfer;
using Zerus.Core;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>
/// Insert or Edit Link… (Ctrl+K, the toolbar and the link context menu;
/// MacMarkdown.showLinkEditor/applyLink): edits the link at the caret or
/// selection, else links the selection. Remove link keeps the display text;
/// an unchanged label keeps its own formatting. One undo step.
/// </summary>
public sealed partial class NoteEditor
{
    internal async Task EditLinkAsync(BlockRow row, int start, int length)
    {
        if (_session is not { } session || !row.Block.IsEditable || row.Block.Kind is BlockKind.Code or BlockKind.Table) return;
        var text = row.Block.Text;
        start = Math.Clamp(start, 0, text.Length);
        length = Math.Clamp(length, 0, text.Length - start);
        var wasEditing = row.IsEditing;
        var notes = Completion.Notes?.Invoke() ?? [];
        var link = InlineLinks.At(text, start, length);
        var noteTarget = link is null ? null : InlineLinks.NoteTarget(link);
        var sourceLabel = link is null ? text.Substring(start, length) : link.IsAutolink ? link.Destination : link.SourceLabel(text);
        var plainLabel = link is { IsWiki: true } ? sourceLabel : InlineLinks.PlainLabel(sourceLabel);
        var current = noteTarget is null ? null : FindNote(notes, noteTarget);
        var copy = link is null ? null : noteTarget is not null ? text.Substring(link.Start, link.Length) : link.Destination;
        var choice = await LinkDialog.ShowAsync(this, notes, link?.Destination, noteTarget is not null, current, plainLabel, copy);
        if (!ReferenceEquals(session, _session) || IndexOf(row) < 0 || row.Block.Text != text)
        {
            if (choice is not null) ReportProblem("The note or selection changed. Reopen the link dialog; your current text is kept.");
            return;
        }
        if (choice is null)
        {
            if (wasEditing) Resume(row, start, length);
            return;
        }
        var (from, count) = link is null ? (start, length) : (link.Start, link.Length);
        var replacement = LinkReplacement(choice, link, sourceLabel, plainLabel);
        if (choice.Remove && link is null) return;
        ReplaceBlockText(row, text.Remove(from, count).Insert(from, replacement));
        if (wasEditing) Resume(row, from + replacement.Length, 0);
    }

    /// <summary>The Markdown a link dialog choice writes in place of the link (or selection).</summary>
    private static string LinkReplacement(LinkChoice choice, InlineLink? link, string sourceLabel, string plainLabel) => choice switch
    {
        { Remove: true } => link is { IsWiki: true } ? InlineLinks.EscapeLabel(sourceLabel) : sourceLabel,
        { Note: { } note } => NoteOperations.LinkMarkdown(note, choice.Label.Length > 0 ? choice.Label : null),
        _ => choice.Label == plainLabel && sourceLabel.Length > 0 && link is not { IsWiki: true }
            ? InlineLinks.WebMarkdown(link is { IsAutolink: true } ? choice.WebAddress! : sourceLabel, choice.WebAddress!, link?.Title, labelIsMarkdown: link is not { IsAutolink: true })
            : InlineLinks.WebMarkdown(choice.Label.Length > 0 ? choice.Label : choice.WebAddress!, choice.WebAddress!, link?.Title),
    };

    /// <summary>Remove link (context menu): the link becomes its display text.</summary>
    internal void RemoveLink(BlockRow row, int sourceOffset)
    {
        if (_session is null || !row.Block.IsEditable) return;
        var text = row.Block.Text;
        if (InlineLinks.At(text, sourceOffset, 0) is not { } link) return;
        var label = link.IsAutolink ? link.Destination : link.IsWiki ? InlineLinks.EscapeLabel(link.SourceLabel(text)) : link.SourceLabel(text);
        var wasEditing = row.IsEditing;
        ReplaceBlockText(row, text.Remove(link.Start, link.Length).Insert(link.Start, label));
        if (wasEditing) Resume(row, link.Start + label.Length, 0);
    }

    /// <summary>Copy link (MacMarkdown copyMenuLink): a note link's Markdown
    /// with its label, else the address.</summary>
    internal void CopyLink(BlockRow row, int sourceOffset)
    {
        if (_session is null) return;
        var text = row.Block.Text;
        if (InlineLinks.At(text, sourceOffset, 0) is not { } link) return;
        var package = new DataPackage();
        package.SetText(InlineLinks.NoteTarget(link) is null ? link.Destination : text.Substring(link.Start, link.Length));
        Clipboard.SetContent(package);
        Clipboard.Flush();
    }

    private static void Resume(BlockRow row, int start, int length)
    {
        row.BeginEdit(start);
        row.SelectRange(start, length);
    }

    /// <summary>The note a link target names: a stable id, a path or a title
    /// (exactly one note).</summary>
    private static ScannedNote? FindNote(IReadOnlyList<ScannedNote> notes, string target)
    {
        target = target.Split('#')[0].Trim().Replace('\\', '/');
        if (target.StartsWith("zerus:", StringComparison.Ordinal))
        {
            // NoteReference: the raw zerus-id, compared exactly (UUID or not).
            var id = target[6..];
            return notes.FirstOrDefault(note => note.StableId == id && !NoteOperations.IsTrashed(note.Path));
        }
        var path = target.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? target : target + ".md";
        var matches = notes.Where(note => !NoteOperations.IsTrashed(note.Path)
            && (note.Path.Equals(path, StringComparison.OrdinalIgnoreCase) || note.Title.Equals(target, StringComparison.OrdinalIgnoreCase))).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }
}
