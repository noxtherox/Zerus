using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>
/// Editing commands in whole-note source mode (MacMarkdown.action with
/// <c>source</c> on): inline styles wrap the selection in Markdown syntax,
/// paragraph, heading, list and quote styles rewrite the line markers, Insert
/// rule writes <c>***</c>, tables and code blocks are inserted as Markdown,
/// links and images through their sheets, and Find searches the source.
/// Every edit goes through the text box (its own undo) and is mapped back onto
/// the note by <see cref="SourceText.Apply"/>, so untouched lines keep their
/// line endings.
/// </summary>
public sealed partial class NoteEditor
{
    private void InitializeSourceCommands()
    {
        _source.SelectionHighlightColorWhenNotFocused = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0x60, 0x3B, 0x82, 0xF6));
        _source.PreviewKeyDown += OnSourceKeyDown;
        _source.Paste += OnSourcePaste;
    }

    /// <summary>The source as the commands see it: one <c>\n</c> per line.</summary>
    private string SourceBox => SourceText.Box(_source.Text);

    /// <summary>Replaces a stretch of the source box and selects the result.</summary>
    private void ApplySourceEdit(SourceEdit edit)
    {
        var length = _source.Text.Length;
        var start = Math.Clamp(edit.Start, 0, length);
        _source.Select(start, Math.Clamp(edit.Length, 0, length - start));
        _source.SelectedText = edit.Text.Replace('\n', '\r');
        var total = _source.Text.Length;
        var selectStart = Math.Clamp(edit.SelectStart, 0, total);
        _source.Select(selectStart, Math.Clamp(edit.SelectLength, 0, total - selectStart));
        OnSourceChanged();
    }

    private void OnSourceKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_session is null || ReadOnly || Pasting) return;
        var ctrl = BlockRow.IsDown(VirtualKey.Control);
        if (!ctrl) return;
        var shift = BlockRow.IsDown(VirtualKey.Shift);
        var leftAlt = BlockRow.IsDown(VirtualKey.LeftMenu) && !BlockRow.IsDown(VirtualKey.RightMenu);
        var alt = BlockRow.IsDown(VirtualKey.Menu);
        // Left Alt only for styles: AltGr (Ctrl+Alt) types characters on many layouts.
        var name = e.Key switch
        {
            VirtualKey.B when !shift && !alt => "bold",
            VirtualKey.I when !shift && !alt => "italic",
            VirtualKey.U when !shift && !alt => "underline",
            VirtualKey.E when !shift && !alt => "code",
            VirtualKey.K when !shift && !alt => "link",
            VirtualKey.Number0 when leftAlt => "paragraph",
            >= VirtualKey.Number1 and <= VirtualKey.Number6 when leftAlt => "h" + (char)('0' + (e.Key - VirtualKey.Number0)),
            _ => null,
        };
        if (name is null) return;
        e.Handled = true;
        SourceCommand(name);
    }

    /// <summary>A toolbar, menu or shortcut command in source mode.</summary>
    private void SourceCommand(string name)
    {
        if (_session is null || ReadOnly) return;
        var box = SourceBox;
        var start = Math.Clamp(_source.SelectionStart, 0, box.Length);
        var length = Math.Clamp(_source.SelectionLength, 0, box.Length - start);
        switch (name)
        {
            case "undo":
                if (_source.CanUndo) _source.Undo();
                OnSourceChanged();
                return;
            case "redo":
                if (_source.CanRedo) _source.Redo();
                OnSourceChanged();
                return;
            case "bold":
                ApplySourceEdit(SourceText.Wrap(box, start, length, "**", "**"));
                break;
            case "italic":
                ApplySourceEdit(SourceText.Wrap(box, start, length, "*", "*"));
                break;
            case "code":
                ApplySourceEdit(SourceText.Wrap(box, start, length, "`", "`"));
                break;
            case "underline":
                ApplySourceEdit(SourceText.Wrap(box, start, length, "<u>", "</u>"));
                break;
            case "paragraph" or "quote" or "bullet" or "ordered" or "checklist" or ['h', >= '1' and <= '6']:
                ApplySourceEdit(SourceText.LinePrefix(box, start, length, SourceText.BlockPrefix(name)));
                break;
            case "rule":
                ApplySourceEdit(SourceText.Rule(start, length));
                break;
            case "table":
                ApplySourceEdit(SourceText.InsertBlock(box, start, length, MarkdownTable.Empty().Markdown, SourceText.CardRanges(Document, FullSource)));
                break;
            case "codeblock":
                if (AppSettings.Current.CodeBlocks) _ = InsertCodeAsync();
                return;
            case "image":
                _ = InsertSourceImageAsync(start, length);
                return;
            case "link":
                _ = EditSourceLinkAsync(box, start, length);
                return;
            case "noteLink":
                ShowSourceNoteLinks(start, length);
                return;
            default:
                // Indent, checklist toggles, code to text and exitCode act on rich blocks only.
                return;
        }
        _source.Focus(FocusState.Programmatic);
    }

    private async Task InsertSourceImageAsync(int start, int length)
    {
        if (_session is not { } session) return;
        using var busy = BeginBusy?.Invoke();
        var image = await ImageDialog.ShowAsync(this, null, session, ChooseImageProject);
        if (image is null || !ReferenceEquals(session, _session) || !_sourceMode) return;
        var box = SourceBox;
        start = Math.Min(start, box.Length);
        length = Math.Min(length, box.Length - start);
        ApplySourceEdit(new SourceEdit(start, length, image.Markdown, start + SourceText.Box(image.Markdown).Length, 0));
        _source.Focus(FocusState.Programmatic);
    }

    /// <summary>Insert or Edit Link… in source: the link at the caret or the
    /// selection on one line, outside code (MacMarkdown showLinkEditor, source).</summary>
    private async Task EditSourceLinkAsync(string box, int start, int length)
    {
        if (_session is not { } session) return;
        if (box.AsSpan(start, length).Contains('\n'))
        {
            ReportProblem("Select inline text in Source to edit one link.");
            return;
        }
        foreach (var (codeStart, codeEnd) in SourceText.CardRanges(Document, FullSource, codeOnly: true))
        {
            if (start < codeEnd && Math.Max(start + length, start + 1) > codeStart)
            {
                ReportProblem("Code keeps its literal text. Select prose to insert a link.");
                return;
            }
        }
        var lineStart = start == 0 ? 0 : box.LastIndexOf('\n', start - 1) + 1;
        var lineEnd = box.IndexOf('\n', start + length);
        var line = box[lineStart..(lineEnd < 0 ? box.Length : lineEnd)];
        var offset = start - lineStart;
        var notes = Completion.Notes?.Invoke() ?? [];
        var link = InlineLinks.At(line, offset, length);
        var noteTarget = link is null ? null : InlineLinks.NoteTarget(link);
        var sourceLabel = link is null ? line.Substring(offset, length) : link.IsAutolink ? link.Destination : link.SourceLabel(line);
        var plainLabel = link is { IsWiki: true } ? sourceLabel : InlineLinks.PlainLabel(sourceLabel);
        var current = noteTarget is null ? null : FindNote(notes, noteTarget);
        var copy = link is null ? null : noteTarget is not null ? line.Substring(link.Start, link.Length) : link.Destination;
        var choice = await LinkDialog.ShowAsync(this, notes, link?.Destination, noteTarget is not null, current, plainLabel, copy);
        if (!ReferenceEquals(session, _session) || !_sourceMode) return;
        if (!string.Equals(SourceBox, box, StringComparison.Ordinal))
        {
            if (choice is not null) ReportProblem("The note or selection changed. Reopen the link dialog; your current text is kept.");
            return;
        }
        if (choice is null || (choice.Remove && link is null))
        {
            _source.Focus(FocusState.Programmatic);
            return;
        }
        var replacement = LinkReplacement(choice, link, sourceLabel, plainLabel);
        var (from, count) = link is null ? (start, length) : (lineStart + link.Start, link.Length);
        ApplySourceEdit(new SourceEdit(from, count, replacement, from + replacement.Length, 0));
        _source.Focus(FocusState.Programmatic);
    }

    /// <summary>Note link suggestions in source: the picker for the selection;
    /// the chosen link replaces it.</summary>
    private void ShowSourceNoteLinks(int start, int length)
    {
        var box = SourceBox;
        var query = box.Substring(start, length);
        if (query.Contains('\n')) query = string.Empty;
        var rect = _source.GetRectFromCharacterIndex(Math.Max(0, Math.Min(start + length, _source.Text.Length) - 1), trailingEdge: true);
        Completion.ShowManual(_source, rect, query,
            link =>
            {
                if (!_sourceMode || !string.Equals(SourceBox, box, StringComparison.Ordinal)) return;
                ApplySourceEdit(new SourceEdit(start, length, link, start + link.Length, 0));
                _source.Focus(FocusState.Programmatic);
            },
            () =>
            {
                if (!_sourceMode) return;
                _source.Focus(FocusState.Programmatic);
                if (string.Equals(SourceBox, box, StringComparison.Ordinal)) _source.Select(start, length);
            });
    }

    /// <summary>Paste in source: plain text pastes itself; without plain text,
    /// HTML or RTF arrives as Markdown and a Zerus fragment brings its files
    /// (MacMarkdown paste, source on), else a pasted image is saved.</summary>
    private void OnSourcePaste(object sender, TextControlPasteEventArgs e)
    {
        if (_session is not { } session || ReadOnly) return;
        DataPackageView content;
        try
        {
            content = Clipboard.GetContent();
            if (content.Contains(StandardDataFormats.Text)) return;
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException)
        {
            return;
        }
        e.Handled = true;
        _ = PasteSourceAsync(session, content, _source.SelectionStart, _source.SelectionLength);
    }

    private async Task PasteSourceAsync(NoteSession session, DataPackageView content, int start, int length)
    {
        if (BeginPaste() is not { } cancel) return;
        var box = SourceBox;
        string? markdown;
        try
        {
            markdown = await RichClipboardMarkdownAsync(content, session, source: true, cancel);
            if (markdown is null && content.Contains(StandardDataFormats.Bitmap))
            {
                markdown = await BlockRow.PastedImageAsync(content, session);
                cancel.ThrowIfCancellationRequested();
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException or NoteOperationException)
        {
            ReportProblem(error is NoteOperationException ? error.Message : "The clipboard couldn't be read. " + error.Message);
            return;
        }
        finally
        {
            EndPaste();
        }
        if (markdown is null || !ReferenceEquals(session, _session) || !_sourceMode || !string.Equals(SourceBox, box, StringComparison.Ordinal)) return;
        ApplySourceEdit(SourceTextPaste(start, length, markdown));
        _source.Focus(FocusState.Programmatic);
    }

    private static SourceEdit SourceTextPaste(int start, int length, string markdown)
    {
        var text = SourceText.Box(markdown);
        return new SourceEdit(start, length, text, start + text.Length, 0);
    }

    // ---- Find in source (MacNoteFind searches the text view's string) ----

    private List<FindMatch> SourceFind(string query, FindOptions? options)
    {
        var matches = new List<FindMatch>();
        foreach (var at in TextFind.Matches(SourceBox, query, options ?? FindOptions.Default)) matches.Add(new FindMatch(-1, at));
        return matches;
    }

    private (int StartBlock, int StartOffset, int EndBlock, int EndOffset)? SourceSelectionScope() =>
        _source.SelectionLength > 0 ? (-1, _source.SelectionStart, -1, _source.SelectionStart + _source.SelectionLength) : null;

    private void ShowSourceMatches(List<FindMatch> matches, int current, int length)
    {
        if (current < 0 || current >= matches.Count) return;
        var start = Math.Min(matches[current].Start, _source.Text.Length);
        _source.Select(start, Math.Min(length, _source.Text.Length - start));
    }

    private int SourceReplace(List<FindMatch> matches, int length, string replacement, int? only, (int StartBlock, int StartOffset, int EndBlock, int EndOffset)? scope)
    {
        var box = SourceBox;
        var starts = new List<int>();
        for (var i = 0; i < matches.Count; i++)
        {
            if (only is { } single && single != i) continue;
            var at = matches[i].Start;
            if (matches[i].Block != -1 || at + length > box.Length) continue;
            if (scope is { } within && (at < within.StartOffset || at + length > within.EndOffset)) continue;
            starts.Add(at);
        }
        if (starts.Count == 0) return 0;
        var from = starts.Min();
        var to = starts.Max() + length;
        var text = box[from..to];
        foreach (var at in starts.OrderByDescending(at => at)) text = text.Remove(at - from, length).Insert(at - from, replacement);
        var select = starts.Count == 1 ? from + text.Length : from;
        ApplySourceEdit(new SourceEdit(from, to - from, SourceText.Box(text), select, 0));
        return starts.Count;
    }
}
