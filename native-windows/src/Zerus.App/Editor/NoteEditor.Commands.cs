using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.Editing;

namespace Zerus.App.Editor;

/// <summary>Toolbar and menu commands (MacMarkdown action names), heading
/// links, structured paste and resource-aware copy.</summary>
public sealed partial class NoteEditor
{
    private readonly FrameworkElement _toolbar;
    private readonly NotePreview _preview;
    private (int Block, int Start, int Length)? _lastCaret;
    private bool _focusMode;

    /// <summary>The toolbar's paperclip (MainWindow attaches through its picker).</summary>
    public event EventHandler? AttachRequested;

    /// <summary>The toolbar's Find button.</summary>
    public event EventHandler? FindRequested;

    /// <summary>Focus mode was toggled (from the toolbar or <see cref="SetFocusMode"/>); true when on.</summary>
    public event EventHandler<bool>? FocusModeChanged;

    /// <summary>A paste or command couldn't complete; the message says why.</summary>
    public event EventHandler<string>? Problem;

    /// <summary>Finds the note a link target (without its #heading) points to.</summary>
    public Func<string, ScannedNote?>? ResolveNote { get; set; }

    /// <summary>Hides the formatting toolbar (e.g. for read-only uses).</summary>
    public bool ShowToolbar
    {
        get => _toolbar.Visibility == Visibility.Visible;
        set => _toolbar.Visibility = _accessory.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public bool FocusMode => _focusMode;

    internal NotePreview Preview => _preview;

    public void SetFocusMode(bool on)
    {
        if (_focusMode == on) return;
        _focusMode = on;
        FocusModeShown?.Invoke(this, on);
        FocusModeChanged?.Invoke(this, on);
    }

    /// <summary>For the toolbar's own button state.</summary>
    internal event EventHandler<bool>? FocusModeShown;

    /// <summary>Whether a window handles a chrome command (attach, find,
    /// focus); editors embedded elsewhere hide those buttons.</summary>
    internal bool Handles(string action) => action switch
    {
        "attach" => AttachRequested is not null,
        "find" => FindRequested is not null,
        "focus" => FocusModeChanged is not null,
        _ => true,
    };

    internal void RememberCaret(BlockRow row, int start, int length)
    {
        var index = IndexOf(row);
        if (index >= 0) _lastCaret = (index, start, length);
    }

    internal void ReportProblem(string message) => Problem?.Invoke(this, message);

    /// <summary>The row commands act on: the one being edited, else the last
    /// caret (restored, with its selection), else the last editable block.</summary>
    private BlockRow? CommandRow(bool edit = true)
    {
        if (EditingRow is { } editing) return editing;
        if (_session is null || Blocks.Count == 0) return null;
        var (block, start, length) = _lastCaret ?? (Blocks.Count - 1, int.MaxValue, 0);
        block = Math.Clamp(block, 0, Blocks.Count - 1);
        while (block > 0 && !Blocks[block].IsEditable) block--;
        if (RowAt(block) is not { } row || !Blocks[block].IsEditable) return null;
        if (edit)
        {
            row.BeginEdit(start);
            row.SelectRange(start, length);
        }
        return row;
    }

    private int CommandIndex() => EditingRow is { } editing ? IndexOf(editing) : Math.Clamp(_lastCaret?.Block ?? Blocks.Count - 1, 0, Blocks.Count - 1);

    /// <summary>Runs a toolbar or menu command by its Mac action name.</summary>
    public void Command(string name)
    {
        if (_session is null || (ReadOnly && name is not ("find" or "focus"))) return;
        // Source mode: the commands write Markdown syntax into the text (MacMarkdown.action, source).
        if (_sourceMode && name is not ("find" or "attach" or "focus"))
        {
            SourceCommand(name);
            return;
        }
        switch (name)
        {
            case "undo":
                Undo(EditingRow);
                return;
            case "redo":
                Redo(EditingRow);
                return;
            case "find":
                FindRequested?.Invoke(this, EventArgs.Empty);
                return;
            case "attach":
                AttachRequested?.Invoke(this, EventArgs.Empty);
                return;
            case "focus":
                SetFocusMode(!_focusMode);
                return;
            case "image":
                _ = InsertImageAsync();
                return;
            case "rule":
                InsertMarkdown("***");
                return;
            case "table":
                InsertMarkdown(MarkdownTable.Empty().Markdown, editTable: true);
                return;
            case "codeblock":
                // The Code block sheet with its Language field (MacBlockMenu "Insert code block").
                if (AppSettings.Current.CodeBlocks) _ = InsertCodeAsync();
                return;
            case "exitCode":
                ContinueAfter(null);
                return;
        }
        // A table cell being edited takes inline formatting (MacRichTable).
        if (name is "bold" or "italic" or "underline" or "code" or "link"
            && _rows.Children.OfType<BlockRow>().FirstOrDefault(each => each.CellEditor is not null)?.CellEditor is { } cell)
        {
            TableView.Format(cell, name);
            return;
        }
        // A selection spanning blocks: the command applies to each of them.
        if (RangeCommand(name)) return;
        if (CommandRow() is not { } row) return;
        var index = IndexOf(row);
        var block = Blocks[index];
        switch (name)
        {
            case "paragraph":
                SetParagraphStyle(row, 0, row.Caret);
                break;
            case ['h', var digit] when digit is >= '1' and <= '6':
                SetParagraphStyle(row, digit - '0', row.Caret);
                break;
            case "bullet":
                ToggleKind(row, BlockKind.Bullet);
                break;
            case "ordered":
                ToggleKind(row, BlockKind.Ordered);
                break;
            case "checklist":
                ToggleKind(row, BlockKind.Task);
                break;
            case "quote":
                ToggleKind(row, BlockKind.Quote);
                break;
            case "toggleChecklist":
                if (block.Kind == BlockKind.Task) ToggleTask(row);
                break;
            case "indent" or "outdent":
                if (block.IsListItem) Indent(row, name == "outdent", row.Caret);
                break;
            case "codeToText":
                if (block.Kind != BlockKind.Code)
                {
                    ReportProblem("Put the caret in a code block to turn it into text.");
                    break;
                }
                Record(ChangeKind.Structure, new CaretTarget(index, 0));
                if (Document.CodeToText(index) is { } target) AfterStructuralEdit(target);
                break;
            case "noteLink":
                row.Format(name);
                break;
            case "bold" or "italic" or "underline" or "code" or "link":
                row.Format(name);
                break;
        }
    }

    private void ToggleKind(BlockRow row, BlockKind kind)
    {
        var index = IndexOf(row);
        var block = Blocks[index];
        if (block.Kind is BlockKind.Code or BlockKind.Table) return;
        var caret = row.Caret;
        Record(ChangeKind.Structure, new CaretTarget(index, caret));
        Document.Convert(index, block.Kind == kind ? BlockKind.Paragraph : kind);
        _session!.MarkChanged();
        row.Refresh();
        RefreshStale(row);
        row.BeginEdit(caret);
    }

    /// <summary>Inserts blocks after the caret's block (or into an empty line).</summary>
    private void InsertMarkdown(string markdown, bool editTable = false)
    {
        if (Blocks.Count == 0) return;
        var index = CommandIndex();
        Record(ChangeKind.Structure, new CaretTarget(index, 0));
        var target = Document.InsertBlocks(index, markdown);
        AfterStructuralEdit(target);
        if (editTable && target.Block < Blocks.Count && Blocks[target.Block].Kind == BlockKind.Table && RowAt(target.Block) is { } table)
        {
            table.EndEdit();
            table.ReplaceTable(Blocks[target.Block].Text, (0, 0));
        }
    }

    /// <summary>Indexes of blocks of a kind, for the Tables and code menu.</summary>
    internal List<int> BlocksOfKind(BlockKind kind)
    {
        var result = new List<int>();
        if (_session is null) return result;
        for (var i = 0; i < Blocks.Count; i++) if (Blocks[i].Kind == kind) result.Add(i);
        return result;
    }

    internal string CodeLanguageAt(int index) => index < Blocks.Count ? CodeHighlight.FenceLanguage(Blocks[index].Prefix) : string.Empty;

    /// <summary>The whole info string, which the code sheet edits and writes back
    /// (<see cref="CodeLanguageAt"/> is only its first word, for labels and colours).</summary>
    internal string CodeInfoAt(int index) => index < Blocks.Count ? Blocks[index].CodeLanguage : string.Empty;

    /// <summary>Scrolls to a table or code block and starts editing it.</summary>
    internal void EditBlock(int index)
    {
        if (RowAt(index) is not { } row) return;
        RevealBlock(index);
        if (Blocks[index].Kind == BlockKind.Table) row.ReplaceTable(Blocks[index].Text, (0, 0));
        else if (Blocks[index].Kind == BlockKind.Code) _ = EditCodeAsync(row);
        else row.BeginEdit(0);
    }

    /// <summary>Scrolls to the heading a link fragment names; false when the note has no such heading.</summary>
    public bool RevealHeading(string fragment)
    {
        if (_session is null) return false;
        if (HeadingLinks.Target(fragment, HeadingLinks.Entries(Document)) is not { } heading) return false;
        // Rows may not be laid out yet right after a note opens.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => RevealBlock(heading.Block));
        return true;
    }

    // ---- Images ----

    /// <summary>Insert image's "Choose project folder…" for an external note (MacImageInsertView chooseProject).</summary>
    public Func<Task>? ChooseImageProject { get; set; }

    /// <summary>Marks the owning window busy (MainWindow.WindowClose) while an
    /// image is inserted, edited or removed.</summary>
    public Func<IDisposable>? BeginBusy { get; set; }

    /// <summary>Appends an attachment link as one undoable editor action
    /// (preserving prior undo history, matching MacMarkdown attach).</summary>
    public void InsertAttachment(string markdown)
    {
        if (_session is null || ReadOnly) return;
        if (_sourceMode)
        {
            var current = _source.Text;
            var separator = current.Length == 0 ? string.Empty
                : current.EndsWith("\r\n\r\n", StringComparison.Ordinal) || current.EndsWith("\n\n", StringComparison.Ordinal) ? string.Empty
                : current.EndsWith('\n') || current.EndsWith('\r') ? "\n" : "\n\n";
            _source.Text = current + separator + markdown + "\n";
            _source.SelectionStart = _source.Text.Length;
            _source.SelectionLength = 0;
            return;
        }
        var target = Math.Max(0, Blocks.Count - 1);
        Record(ChangeKind.Structure, new CaretTarget(target, Blocks.Count > 0 ? Blocks[target].Text.Length : 0));
        AfterStructuralEdit(Document.InsertBlocks(target, markdown));
    }

    private async Task InsertImageAsync()
    {
        if (_session is not { } session) return;
        using var busy = BeginBusy?.Invoke();
        var index = CommandIndex();
        var caret = _lastCaret;
        var image = await ImageDialog.ShowAsync(this, null, session, ChooseImageProject);
        if (image is null || !ReferenceEquals(session, _session)) return;
        if (caret is { } remembered) _lastCaret = remembered;
        if (CommandRow() is { } row && row.Block.Kind is not (BlockKind.Code or BlockKind.Table))
        {
            row.InsertAtSelection(image.Markdown);
        }
        else
        {
            Record(ChangeKind.Structure, new CaretTarget(index, 0));
            AfterStructuralEdit(Document.InsertBlocks(index, image.Markdown));
        }
    }

    /// <summary>Edits one image literal of a block (address, description, title, size).</summary>
    internal async Task EditImageAsync(BlockRow row, int sourceStart)
    {
        if (_session is not { } session) return;
        var literal = ImageMarkup.Find(row.Block.Text).FirstOrDefault(found => found.Start == sourceStart);
        if (literal.Image is null) return;
        var text = row.Block.Text;
        using var busy = BeginBusy?.Invoke();
        var edited = await ImageDialog.ShowAsync(this, literal.Image, session, ChooseImageProject);
        if (edited is null || !ReferenceEquals(session, _session) || row.Block.Text != text || IndexOf(row) < 0) return;
        ReplaceBlockText(row, text.Remove(literal.Start, literal.Length).Insert(literal.Start, edited.Markdown));
    }

    /// <summary>Remove image… (MacMarkdown imageAction "remove"): confirms,
    /// then removes the image's Markdown; the image file itself is kept.</summary>
    internal async Task RemoveImageAsync(BlockRow row, int sourceStart)
    {
        if (_session is not { } session || XamlRoot is null) return;
        using var busy = BeginBusy?.Invoke();
        var text = row.Block.Text;
        var literal = ImageMarkup.Find(text).FirstOrDefault(found => found.Start == sourceStart);
        if (literal.Image is null) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = EditorStyle.Dark ? ElementTheme.Dark : ElementTheme.Light,
            Title = "Remove image from note?",
            Content = new TextBlock { Text = "The original image file is kept. You can undo this change in the editor.", TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "Remove Image",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        if (!ReferenceEquals(session, _session) || row.Block.Text != text || IndexOf(row) < 0) return;
        ReplaceBlockText(row, text.Remove(literal.Start, literal.Length));
    }

    // ---- Clipboard ----

    /// <summary>Copies a single image from its context menu (PR #55
    /// <c>MacEditorTextView.copyMenuImage</c>): writes its Markdown, Zerus
    /// fragment, HTML/RTF and bitmap image bytes to the clipboard.</summary>
    internal void CopyImage(BlockRow row, int start)
    {
        if (_session is null) return;
        var found = ImageMarkup.Find(row.Block.Text).FirstOrDefault(item => item.Start == start);
        if (found.Image is null || found.Length <= 0) return;
        var markdown = row.Block.Text.Substring(found.Start, found.Length);
        var package = new DataPackage();
        package.SetText(markdown);
        if (!AddFragment(package, markdown)) return;
        try
        {
            Clipboard.SetContent(package);
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            App.Log(error);
        }
    }

    /// <summary>Adds the Zerus fragment (Markdown plus the local images it
    /// shows) so pasting into another note or vault brings the files along.</summary>
    /// <returns>False when the copy is refused (a selected attachment's file
    /// is missing, MacMarkdown copy): the clipboard must stay unchanged.</returns>
    internal bool AddFragment(DataPackage package, string markdown)
    {
        if (_session is not { } session) return true;
        ClipboardFragment? fragment = null;
        try
        {
            // Always the Zerus fragment (as the Mac writes its fragment type), so
            // pasting back into Zerus takes this Markdown, not the HTML below.
            // An external file's attachments come only from its project folder
            // (NativeExternalProjectFiles.fragment); without one, none travel.
            fragment = session.IsExternal
                ? Zerus.Core.Links.External.ExternalProjectClipboard.Fragment(session.Project, markdown)
                : ClipboardFragment.Create(session.Root, session.RelativePath, markdown);
            if (!fragment.IncludesLocalResources)
            {
                ReportProblem(ClipboardFragment.MissingAttachment);
                return false;
            }
            package.SetData(ClipboardFragment.Format, fragment.ToJson());
        }
        catch (NoteOperationException error)
        {
            // A stored attachment's record or a project file is unavailable: the Mac refuses the copy.
            ReportProblem(error.Message);
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ReportProblem(error.Message);
            return true;
        }
        // Rich forms (MacClipboard item(_:rich:)): HTML and RTF with images, so
        // a paste into Word or Mail keeps the formatting; Zerus pastes the Markdown.
        if (Zerus.Core.Export.ClipboardExport.Render(session.Root, session.RelativePath, markdown) is { } rich)
        {
            package.SetHtmlFormat(HtmlFormatHelper.CreateHtmlFormat(rich.Html));
            package.SetRtf(rich.Rtf);
        }
        // PR #55 (MacClipboard.soleImage / addImage): when the selection is a lone
        // image, also attach bitmap data so apps like Slack, Teams, Mail and Paint
        // paste the image directly.
        if (ImageMarkup.SoleImage(markdown) is { } sole && SoleImageBytes(session, sole, fragment) is { Length: > 0 and <= ClipboardFragment.Limit } bytes)
        {
            try
            {
                var stream = new InMemoryRandomAccessStream();
                stream.WriteAsync(bytes.AsBuffer()).AsTask().GetAwaiter().GetResult();
                stream.Seek(0);
                package.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
            }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or IOException)
            {
                App.Log(error);
            }
        }
        return true;
    }

    private static byte[]? SoleImageBytes(NoteSession session, ImageMarkup image, ClipboardFragment? fragment)
    {
        if (fragment is not null)
        {
            var matched = fragment.Resources.FirstOrDefault(resource => resource.Reference == image.Reference)
                ?? (fragment.Resources.Count == 1 ? fragment.Resources[0] : null);
            if (matched?.Bytes is { Length: > 0 } embedded) return embedded;
        }
        if (RemoteImages.IsRemote(image.Reference))
        {
            return RemoteImages.CachedBytes(image.Reference);
        }
        try
        {
            var path = session.IsExternal
                ? session.ExternalImagePath(image.Reference)
                : VaultFiles.ResourceCandidates(image.Reference, session.RelativePath, session.Root).FirstOrDefault(File.Exists);
            if (path is not null && File.Exists(path) && new FileInfo(path).Length <= ClipboardFragment.Limit)
            {
                return File.ReadAllBytes(path);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    /// <summary>
    /// Paste into a line block: a Zerus fragment (copying its images), HTML
    /// converted to Markdown (images saved to assets/), spreadsheet cells as a
    /// table, else plain text. Paste and Match Style (<paramref name="matchStyle"/>)
    /// uses only the plain text.
    /// </summary>
    internal async Task PasteAsync(BlockRow row, int start, int length, bool matchStyle)
    {
        if (_session is not { } session || BeginPaste() is not { } cancel) return;
        try
        {
            await PasteAsync(session, row, start, length, matchStyle, cancel);
        }
        catch (OperationCanceledException)
        {
            // Esc: the note is unchanged.
        }
        finally
        {
            EndPaste();
        }
    }

    private async Task PasteAsync(NoteSession session, BlockRow row, int start, int length, bool matchStyle, CancellationToken cancel)
    {
        if (_testPasteDelay > TimeSpan.Zero) await Task.Delay(_testPasteDelay, cancel);
        string? markdown = null;
        try
        {
            var content = Clipboard.GetContent();
            if (!matchStyle) markdown = await RichClipboardMarkdownAsync(content, session, source: false, cancel);
            if (markdown is null && content.Contains(StandardDataFormats.Text))
            {
                var text = await content.GetTextAsync();
                cancel.ThrowIfCancellationRequested();
                if (!matchStyle && text.Contains('\t', StringComparison.Ordinal) && MarkdownTable.Spreadsheet(text, requireTabbedRows: true) is { Columns: > 1 } table)
                {
                    if (!ReferenceEquals(session, _session) || IndexOf(row) < 0) return;
                    if ((long)table.Rows.Count * table.Columns > MarkdownTable.PasteCellLimit)
                    {
                        ReportProblem("Paste at most 10,000 spreadsheet cells at a time.");
                        return;
                    }
                    var index = IndexOf(row);
                    Record(ChangeKind.Structure, new CaretTarget(index, start));
                    AfterStructuralEdit(Document.InsertBlocks(index, table.Markdown));
                    return;
                }
                markdown = text;
            }
            if (markdown is null && !matchStyle && content.Contains(StandardDataFormats.Bitmap))
            {
                markdown = await BlockRow.PastedImageAsync(content, session);
                cancel.ThrowIfCancellationRequested();
            }
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException)
        {
            App.Log(error);
            ReportProblem("The clipboard couldn't be read. " + error.Message);
            return;
        }
        catch (NoteOperationException error)
        {
            // An external file without a project folder has nowhere to keep a pasted image.
            ReportProblem(error.Message);
            return;
        }
        if (markdown is null || !ReferenceEquals(session, _session) || IndexOf(row) < 0) return;
        // Code blocks off (MacClipboard.withoutCodeBlocks): pasted code (from HTML, RTF,
        // a Zerus copy or Markdown text) arrives as literal prose, not a code block.
        if (!matchStyle && !AppSettings.Current.CodeBlocks && row.Block.Kind != BlockKind.Code) markdown = CodeBlockPaste.WithoutCodeBlocks(markdown);
        markdown = markdown.TrimEnd('\r', '\n');
        if (markdown.IndexOfAny(['\r', '\n']) < 0)
        {
            row.InsertAt(start, length, markdown);
            return;
        }
        // Paste and Match Style: the lines stay literal text in the block's style
        // (a code block takes them as code).
        if (matchStyle && row.Block.Kind is not (BlockKind.Code or BlockKind.Table)) markdown = PlainPaste.Markdown(row.Block, start, markdown);
        Paste(row, start, length, markdown);
    }

    /// <summary>
    /// The clipboard's formatted content as Markdown: a Zerus fragment (its
    /// files copied into this vault), else HTML (images saved to assets/),
    /// else RTF; null when there is none. Outside <paramref name="source"/>
    /// a fragment whose attachments were not included is refused (MacMarkdown
    /// paste), by throwing a <see cref="NoteOperationException"/>.
    /// </summary>
    private async Task<string?> RichClipboardMarkdownAsync(DataPackageView content, NoteSession session, bool source, CancellationToken cancel)
    {
        if (content.Contains(ClipboardFragment.Format)
            && await content.GetDataAsync(ClipboardFragment.Format) is string json
            && ClipboardFragment.FromJson(json) is { } fragment)
        {
            if (!source && !fragment.IncludesLocalResources) throw new NoteOperationException(ClipboardFragment.MissingResources);
            var imported = await Task.Run(() => ImportFragment(session, fragment), cancel);
            cancel.ThrowIfCancellationRequested();
            return imported;
        }
        if (content.Contains(StandardDataFormats.Html))
        {
            try
            {
                var html = await content.GetHtmlFormatAsync();
                cancel.ThrowIfCancellationRequested();
                var paste = await Task.Run(() => HtmlClipboard.Convert(html), cancel);
                // An image that can't be loaded refuses the paste (NoteOperationException).
                var fetched = await EditorClipboard.FetchImagesAsync(paste, cancel);
                cancel.ThrowIfCancellationRequested();
                var imagesFragment = HtmlClipboard.Fragment(paste, fetched);
                var markdown = await Task.Run(() => ImportFragment(session, imagesFragment), cancel);
                cancel.ThrowIfCancellationRequested();
                return markdown;
            }
            catch (HtmlClipboardException error)
            {
                // Fall back to the plain text, and say why the formatting was dropped.
                ReportProblem(error.Message);
            }
        }
        // RTF without HTML (WordPad, some mail apps): converted like the Mac's attributed-string paste.
        if (content.Contains(StandardDataFormats.Rtf))
        {
            try
            {
                var rtf = await content.GetRtfAsync();
                cancel.ThrowIfCancellationRequested();
                var markdown = await Task.Run(() => RtfClipboard.Convert(rtf), cancel);
                cancel.ThrowIfCancellationRequested();
                return markdown;
            }
            catch (HtmlClipboardException error)
            {
                ReportProblem(error.Message);
            }
        }
        return null;
    }

    /// <summary>A pasted fragment's files go to the vault (<see cref="ClipboardFragment.Import"/>)
    /// or, for an external file, to its project folder; without a project
    /// folder a paste that brings files is refused (MacMarkdown paste).</summary>
    private static string ImportFragment(NoteSession session, ClipboardFragment fragment) =>
        session.IsExternal
            ? Zerus.Core.Links.External.ExternalProjectClipboard.Import(session.Project, fragment)
            : fragment.Import(session.Root, session.RelativePath);
}
