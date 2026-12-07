using Zerus.Core.Editing;
namespace Zerus.App.Editor;

public sealed partial class NoteEditor
{
    private static bool _editHookRan;
    private static Microsoft.UI.Dispatching.DispatcherQueueTimer? _editorHookTimer;

    /// <summary>UI tests (ZERUS_AUTOMATION=1, once per run):
    /// <c>ZERUS_TEST_EDIT=needle|text|enter</c> starts editing the first block
    /// containing <c>needle</c> with the caret at its end, then optionally
    /// inserts <c>text</c> there as typing would and presses Enter.</summary>
    private void RunEditTestHook()
    {
        if (_editHookRan || !App.Automation || _session is null) return;
        // ZERUS_TEST_CODE_LANGUAGE=1 opens the first code block's code sheet (language and code).
        if (Environment.GetEnvironmentVariable("ZERUS_TEST_CODE_LANGUAGE") == "1" && Blocks.Any(block => block.Kind == Zerus.Core.Editing.BlockKind.Code))
        {
            _editHookRan = true;
            var start = DispatcherQueue.CreateTimer();
            start.Interval = TimeSpan.FromSeconds(1.5);
            start.IsRepeating = false;
            start.Tick += async (_, _) =>
            {
                if (_rows.Children.OfType<BlockRow>().FirstOrDefault(row => row.Block.Kind == Zerus.Core.Editing.BlockKind.Code) is { } code)
                {
                    await EditCodeAsync(code);
                }
            };
            start.Start();
            return;
        }
        // ZERUS_TEST_EDITOR_NOTE names the note (path) the action waits for.
        if (Environment.GetEnvironmentVariable("ZERUS_TEST_EDITOR") is { Length: > 0 } action
            && (Environment.GetEnvironmentVariable("ZERUS_TEST_EDITOR_NOTE") is not { Length: > 0 } note || _session.RelativePath == note))
        {
            _editHookRan = true;
            // Kept in a field: an unreferenced timer can be collected before it fires.
            var later = _editorHookTimer = DispatcherQueue.CreateTimer();
            // ZERUS_TEST_EDITOR_DELAY: seconds before the action (default 1.5).
            later.Interval = TimeSpan.FromSeconds(double.TryParse(Environment.GetEnvironmentVariable("ZERUS_TEST_EDITOR_DELAY"), System.Globalization.CultureInfo.InvariantCulture, out var delay) ? delay : 1.5);
            later.IsRepeating = false;
            later.Tick += async (_, _) =>
            {
                try
                {
                    await RunEditorActionAsync(action.Split('|'));
                }
                catch (Exception error)
                {
                    // A failing hook reports instead of ending the test run.
                    Report("hook error " + error);
                }
            };
            later.Start();
            return;
        }
        var value = Environment.GetEnvironmentVariable("ZERUS_TEST_EDIT");
        if (string.IsNullOrEmpty(value)) return;
        var parts = value.Split('|');
        if (!Blocks.Any(block => block.Text.Contains(parts[0], StringComparison.Ordinal))) return;
        _editHookRan = true;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1.5);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            if (_rows.Children.OfType<BlockRow>().FirstOrDefault(row => row.Block.Text.Contains(parts[0], StringComparison.Ordinal)) is not { } target) return;
            var end = target.Block.Text.Length;
            target.BeginEdit(end);
            if (parts.Length > 1 && parts[1].Length > 0) target.InsertAt(end, 0, parts[1]);
            if (parts.Length > 2 && parts[2] == "enter")
            {
                var later = DispatcherQueue.CreateTimer();
                later.Interval = TimeSpan.FromSeconds(0.5);
                later.IsRepeating = false;
                later.Tick += (_, _) => Split(target, target.Caret);
                later.Start();
            }
            // "select:start,length" places the selection; "copy:start,length" also copies it.
            if (parts.Length > 2 && parts[2].Split(':') is [var verb and ("select" or "copy"), var range]
                && range.Split(',') is [var from, var count] && int.TryParse(from, out var start) && int.TryParse(count, out var length))
            {
                target.SelectRange(start, length);
                if (verb == "copy") target.CopySelectionForTest();
            }
        };
        timer.Start();
    }

    /// <summary>Test hooks report through the status file (ZERUS_TEST_EDITOR_REPORT).</summary>
    private static void Report(string line)
    {
        if (Environment.GetEnvironmentVariable("ZERUS_TEST_EDITOR_REPORT") is { Length: > 0 } path) File.AppendAllText(path, line + Environment.NewLine);
    }

    /// <summary><c>ZERUS_TEST_EDITOR=verb|args</c>: linksheet|needle (Edit link at
    /// the needle), insertlink|needle (link the selected needle), linkmenu|needle,
    /// follow|target (a wiki link), followmd|destination (a Markdown link), imagemenu, imageedit, editimage, removeimage, and
    /// range|from|to[|copy|cut|delete|type:x] (a text range from the start of
    /// <c>from</c> to the end of <c>to</c>).</summary>
    private async Task RunEditorActionAsync(string[] parts)
    {
        BlockRow? RowWith(string needle) => _rows.Children.OfType<BlockRow>().FirstOrDefault(row => row.Block.Text.Contains(needle, StringComparison.Ordinal));
        BlockRow? ImageRow() => _rows.Children.OfType<BlockRow>().FirstOrDefault(row => ImageMarkup.Find(row.Block.Text).Count > 0);
        switch (parts)
        {
            case ["matchpaste", var needle, var pasted] when RowWith(needle) is { } target:
            {
                // Paste and Match Style of multi-line text (a literal \n in the argument) after the needle.
                var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                package.SetText(pasted.Replace("\\n", "\n", StringComparison.Ordinal));
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
                var after = target.Block.Text.IndexOf(needle, StringComparison.Ordinal) + needle.Length;
                target.BeginEdit(after);
                await PasteAsync(target, after, 0, matchStyle: true);
                Report("matchpaste kinds=" + string.Join(",", Blocks.Select(block => block.Kind)));
                break;
            }
            case ["slowpaste", var mode, ..]:
                await SlowPasteForTestAsync(mode == "cancel", parts.Length > 2 ? parts[2] : "PASTED TEXT");
                break;
            case ["linksheet", var needle] when RowWith(needle) is { } row:
                row.BeginEdit(row.Block.Text.IndexOf(needle, StringComparison.Ordinal) + 1);
                await EditLinkAsync(row, row.Caret, 0);
                break;
            case ["insertlink", var needle] when RowWith(needle) is { } row:
                var at = row.Block.Text.IndexOf(needle, StringComparison.Ordinal);
                row.BeginEdit(at);
                row.SelectRange(at, needle.Length);
                await EditLinkAsync(row, at, needle.Length);
                break;
            case ["linkmenu", var needle] when RowWith(needle) is { } row:
                row.ShowLinkMenuForTest(row.Block.Text.IndexOf(needle, StringComparison.Ordinal) + 1);
                break;
            case ["follow", var target]:
                FollowLink(target, isWiki: true);
                break;
            case ["followmd", var target]:
                // A Markdown link destination (relative paths, #fragments, zerus-attachment:, tel:…).
                FollowLink(target, isWiki: false);
                break;
            case ["frames", var needle, var steps] when RowWith(needle) is { } row:
            {
                // Runs steps (edit, split, next, prev, end, type:<text>) from the block
                // containing the needle, reporting every rendered frame whose rows
                // differ from the last: per row, which text shows (b box, d display,
                // ! a box drawn without its formatting), its baseline, top and height.
                var invariant = System.Globalization.CultureInfo.InvariantCulture;
                string Rows() => "scroll " + _scroller.VerticalOffset.ToString("0.0", invariant) + " :: " + string.Join(" | ", _rows.Children.OfType<BlockRow>().Select(other =>
                    other.FrameForTest(_rows).ToString(invariant)));
                var last = Rows();
                Report("start " + last);
                var frames = 0;
                void OnRendering(object? sender, object e)
                {
                    frames++;
                    var now = Rows();
                    if (now == last) return;
                    last = now;
                    Report("frame " + frames + " " + now);
                }
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnRendering;
                var current = row;
                foreach (var step in steps.Split(','))
                {
                    Report("step " + step + " at frame " + frames);
                    switch (step)
                    {
                        case "edit": current.BeginEdit(current.Block.Text.IndexOf(needle, StringComparison.Ordinal) + needle.Length); break;
                        case "split": Split(current, current.Caret); break;
                        case "next": FocusNext(current); break;
                        case "prev": FocusPrevious(current); break;
                        case "end": current.EndEdit(); break;
                        case "back": MergeBackward(current); break;
                        case "home": current.SelectRange(0, 0); break;
                        case "up": MoveLine(current, -1); break;
                        case "down": MoveLine(current, 1); break;
                        case "lines": Report("lines " + (current.IsEditing ? "box " : "display ") + current.LineTopsForTest()); break;
                        case "realign": current.RealignForTest(now: false); break;
                        case "realignnow": current.RealignForTest(now: true); break;
                        case "undo": Undo(current); break;
                        case "redo": Redo(current); break;
                        default:
                            if (step.StartsWith("scroll:", StringComparison.Ordinal))
                            {
                                // Scrolls so the needle's block straddles the bottom edge by this many pixels.
                                var straddle = double.Parse(step[7..], invariant);
                                var top = current.TransformToVisual(_rows).TransformPoint(default).Y + _column.Padding.Top;
                                _scroller.ChangeView(null, Math.Max(0, top + straddle - _scroller.ViewportHeight), null, disableAnimation: true);
                            }
                            else if (step.StartsWith("type:", StringComparison.Ordinal))
                            {
                                foreach (var key in step[5..])
                                {
                                    current.TypeForTest(key);
                                    await Task.Delay(40);
                                }
                            }
                            break;
                    }
                    current = EditingRow ?? current;
                    await Task.Delay(500);
                    if (current.IsEditing) Report("caret " + IndexOf(current) + ":" + current.Caret + " x " + (current.OffsetRect(current.Caret, _rows)?.X.ToString("0.0", invariant) ?? "-"));
                }
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnRendering;
                Report("end " + Rows());
                break;
            }
            case ["watch", var seconds]:
            {
                // For tests driven by real input: reports each row's bounds in window
                // DIPs (and the rasterization scale), then logs changed frames like
                // `frames` for the given seconds without driving anything.
                var invariant = System.Globalization.CultureInfo.InvariantCulture;
                var root = XamlRoot.Content;
                Report("scale " + XamlRoot.RasterizationScale.ToString(invariant));
                var index = 0;
                foreach (var other in _rows.Children.OfType<BlockRow>())
                {
                    var box = other.TransformToVisual(root).TransformBounds(new Windows.Foundation.Rect(0, 0, other.ActualWidth, other.ActualHeight));
                    Report(FormattableString.Invariant($"row {index++} {box.X:0.0} {box.Y:0.0} {box.Width:0.0} {box.Height:0.0} {other.Block.Text[..Math.Min(24, other.Block.Text.Length)]}"));
                }
                string Rows() => "scroll " + _scroller.VerticalOffset.ToString("0.0", invariant) + " :: " + string.Join(" | ", _rows.Children.OfType<BlockRow>().Select(other =>
                    other.FrameForTest(_rows).ToString(invariant)));
                var last = Rows();
                Report("start " + last);
                var frames = 0;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                void OnRendering(object? sender, object e)
                {
                    frames++;
                    var now = Rows();
                    if (now == last) return;
                    last = now;
                    Report("frame " + frames + " t" + clock.ElapsedMilliseconds + " " + now);
                }
                // Input as it arrives (handled or not), so frames line up with keys and clicks.
                var onKey = new Microsoft.UI.Xaml.Input.KeyEventHandler((_, e) => Report("key " + e.Key + " t" + clock.ElapsedMilliseconds + " focus " + Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot)?.GetType().Name));
                var onPress = new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) => Report("press t" + clock.ElapsedMilliseconds + " at " + e.GetCurrentPoint(root).Position.ToString(invariant)));
                root.AddHandler(KeyDownEvent, onKey, handledEventsToo: true);
                root.AddHandler(PointerPressedEvent, onPress, handledEventsToo: true);
                _scroller.ViewChanging += OnViewChanging;
                _rows.BringIntoViewRequested += OnBringIntoView;
                void OnBringIntoView(Microsoft.UI.Xaml.UIElement sender, Microsoft.UI.Xaml.BringIntoViewRequestedEventArgs e) =>
                    Report("bringintoview t" + clock.ElapsedMilliseconds + " target " + e.TargetElement?.GetType().Name + " rect " + e.TargetRect.ToString(invariant) + " anim " + e.AnimationDesired + " ratio " + e.VerticalAlignmentRatio.ToString(invariant));
                void OnViewChanging(object? sender, Microsoft.UI.Xaml.Controls.ScrollViewerViewChangingEventArgs e)
                {
                    if (e.IsInertial) return;
                    Report("viewchanging t" + clock.ElapsedMilliseconds + " to " + e.FinalView.VerticalOffset.ToString("0.0", invariant) + " focus " + Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot)?.GetType().Name);
                }
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnRendering;
                await Task.Delay(TimeSpan.FromSeconds(double.Parse(seconds, invariant)));
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnRendering;
                root.RemoveHandler(KeyDownEvent, onKey);
                root.RemoveHandler(PointerPressedEvent, onPress);
                _scroller.ViewChanging -= OnViewChanging;
                _rows.BringIntoViewRequested -= OnBringIntoView;
                Report("end " + Rows());
                break;
            }
            case ["edit", var needle] when RowWith(needle) is { } row:
                // Starts editing at the needle (the text must not move).
                row.BeginEdit(row.Block.Text.IndexOf(needle, StringComparison.Ordinal));
                await Task.Delay(500);
                Report("editing " + row.IsEditing + " caret " + row.Caret + " " + row.EditMetricsForTest);
                break;
            case ["type", var needle, var offset, var typed] when RowWith(needle) is { } row:
            {
                // Types into the text box as the keyboard would, at a source offset
                // from the needle's start ("<" is Backspace, "~" Ctrl+B), then reports
                // each step's source.
                row.BeginEdit(row.Block.Text.IndexOf(needle, StringComparison.Ordinal) + int.Parse(offset, System.Globalization.CultureInfo.InvariantCulture));
                await Task.Delay(300);
                foreach (var key in typed)
                {
                    row.TypeForTest(key);
                    await Task.Delay(50);
                    Report("typed " + key + " -> " + row.Block.Text + " caret " + row.Caret);
                }
                break;
            }
            case ["imagedoubleclick"] when ImageRow() is { } row:
                await row.DoubleClickImageForTest();
                break;
            case ["imageedit"] when ImageRow() is { } row:
                // Click into a text-and-image block and back out, twice: the
                // display must leave its detached image stack (a crash before).
                for (var round = 0; round < 2; round++)
                {
                    row.BeginEdit(0);
                    await Task.Delay(300);
                    row.EndEdit();
                    await Task.Delay(300);
                }
                Report("imageedit ok " + row.DisplayText);
                break;
            case ["expandimage"] when ImageRow() is { } row:
                row.ExpandImageForTest();
                break;
            case ["imagemenu"] when ImageRow() is { } row:
                row.ShowImageMenuForTest();
                break;
            case ["editimage"] when ImageRow() is { } row:
                await EditImageAsync(row, ImageMarkup.Find(row.Block.Text).First().Start);
                break;
            case ["removeimage"] when ImageRow() is { } row:
                await RemoveImageAsync(row, ImageMarkup.Find(row.Block.Text).First().Start);
                break;
            case ["lines", var needle, var direction, var count] when RowWith(needle) is { } row:
                // Shift+Up/Down from the needle's start: the edge step, then line steps.
                var dir = direction == "up" ? -1 : 1;
                row.BeginEdit(row.Block.Text.IndexOf(needle, StringComparison.Ordinal));
                await Task.Delay(300);
                if (!ExtendTextFrom(row, dir)) break;
                for (var step = 1; step < int.Parse(count, System.Globalization.CultureInfo.InvariantCulture); step++)
                {
                    await Task.Delay(300);
                    ShiftLine(dir);
                }
                if (_text is { } lines) Report($"range {lines.Anchor.Block}:{lines.Anchor.Offset} -> {lines.Focus.Block}:{lines.Focus.Offset}");
                break;
            case ["autoscroll", var needle] when RowWith(needle) is { } row:
                // A drag held below the editor: scrolls and extends the range.
                row.BeginEdit(row.Block.Text.IndexOf(needle, StringComparison.Ordinal));
                _drag = new TextEnd(IndexOf(row), row.Caret);
                var below = _scroller.TransformToVisual(_rows).TransformPoint(new Windows.Foundation.Point(60, _scroller.ActualHeight - 2));
                DragTo(below);
                _dragPoint = new Windows.Foundation.Point(60, _scroller.ActualHeight + 120);
                StartAutoscroll();
                await Task.Delay(2500);
                if (_text is { } scrolled) Report($"scrolled {_scroller.VerticalOffset:0} range {scrolled.Anchor.Block}:{scrolled.Anchor.Offset} -> {scrolled.Focus.Block}:{scrolled.Focus.Offset}");
                EndDrag();
                break;
            case ["tablerange", var from, var cellNeedle, ..] when RowWith(from) is { } first
                && _rows.Children.OfType<BlockRow>().FirstOrDefault(row => row.Block.Kind == Zerus.Core.Editing.BlockKind.Table) is { } table:
            {
                // A range from the start of "from" to a pointer position just inside
                // the end of the cell text "cellNeedle", resolved by hit-testing.
                var local = table.TableCellPointForTest(cellNeedle);
                var point = local is { } p ? table.TransformToVisual(_rows).TransformPoint(p) : new Windows.Foundation.Point(0, 0);
                var offset = local is null ? null : table.OffsetAtPoint(point, _rows, strict: false);
                var anchor = new TextEnd(IndexOf(first), first.Block.Text.IndexOf(from, StringComparison.Ordinal));
                var focus = new TextEnd(IndexOf(table), offset ?? Document.RangeLength(IndexOf(table)));
                Report("tablerange offset=" + (offset?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null (whole table)"));
                SelectText(anchor, focus);
                var (start, end) = TextRange;
                Report("tablerange copy=" + Document.CopyText(start.Block, start.Offset, end.Block, end.Offset).Replace("\n", "\\n", StringComparison.Ordinal));
                if (parts.Length > 3 && (parts[3] is "copy" or "cut"))
                {
                    await Task.Delay(800);
                    if (RangePackage() is { } rangePackage) Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(rangePackage);
                    // Rendered now, so the report survives the app closing.
                    Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
                    if (parts[3] == "cut") DeleteTextRange();
                }
                break;
            }
            case ["cellrange", var fromCell, var toCell, ..] when _rows.Children.OfType<BlockRow>().FirstOrDefault(row => row.Block.Kind == Zerus.Core.Editing.BlockKind.Table) is { } grid
                && Zerus.Core.Editing.MarkdownTable.Parse(grid.Block.Text) is { } parsed:
            {
                // Whole cells from the one containing fromCell to the one containing
                // toCell, copied as Ctrl+C would (MacTableClipboard.selection).
                var cells = Zerus.Core.Editing.TableRange.Cells(parsed);
                var a = cells.FindIndex(cell => cell.Contains(fromCell, StringComparison.Ordinal));
                var b = cells.FindIndex(cell => cell.Contains(toCell, StringComparison.Ordinal));
                if (a < 0 || b < 0) break;
                var index = IndexOf(grid);
                var startAt = cells.Take(a).Sum(cell => cell.Length + 1);
                var endAt = cells.Take(b).Sum(cell => cell.Length + 1) + cells[b].Length;
                SelectText(new TextEnd(index, startAt), new TextEnd(index, endAt));
                await Task.Delay(800);
                if (RangePackage() is { } rangePackage) Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(rangePackage);
                Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
                var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
                Report("cellrange text=" + (await content.GetTextAsync()).Replace("\t", "<TAB>", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal)
                    + " html=" + content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Html)
                    + " table=" + (content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Html) && (await content.GetHtmlFormatAsync()).Contains("<table", StringComparison.Ordinal)));
                break;
            }
            case ["range", var from, var to, ..] when RowWith(from) is { } first && RowWith(to) is { } last:
                SelectText(new TextEnd(IndexOf(first), first.Block.Text.IndexOf(from, StringComparison.Ordinal)),
                    new TextEnd(IndexOf(last), last.Block.Text.IndexOf(to, StringComparison.Ordinal) + to.Length));
                if (parts.Length > 3)
                {
                    await Task.Delay(800);
                    var (start, end) = TextRange;
                    switch (parts[3])
                    {
                        case "copy" or "cut":
                            var markdown = Document.CopyText(start.Block, start.Offset, end.Block, end.Offset);
                            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                            package.SetText(markdown);
                            AddFragment(package, markdown);
                            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
                            if (parts[3] == "cut") DeleteTextRange();
                            break;
                        case "delete":
                            DeleteTextRange();
                            break;
                        case var typed when typed.StartsWith("type:", StringComparison.Ordinal):
                            var caret = DeleteTextRange();
                            RowAt(caret.Block)?.InsertAt(caret.Offset, 0, typed[5..]);
                            break;
                        case var command when command.StartsWith("command:", StringComparison.Ordinal):
                            // Toolbar/menu commands on the range (NoteEditor.RangeCommands).
                            foreach (var name in command[8..].Split(','))
                            {
                                Command(name);
                                await Task.Delay(400);
                            }
                            Report("range body=" + Document.Body.Replace("\n", "\\n", StringComparison.Ordinal)
                                + (_text is { } kept ? $" range {kept.Anchor.Block}:{kept.Anchor.Offset} -> {kept.Focus.Block}:{kept.Focus.Offset}" : " no range"));
                            break;
                    }
                }
                break;
            case ["structure", var verb, var needle] when RowWith(needle) is { } row:
            {
                // Enter, Shift+Enter, Backspace at the start, Tab at the needle's end.
                var end = row.Block.Text.IndexOf(needle, StringComparison.Ordinal) + needle.Length;
                row.BeginEdit(verb == "lift" ? 0 : end);
                await Task.Delay(300);
                switch (verb)
                {
                    case "linebreak": LineBreak(row, end, 0); break;
                    case "enter": Split(row, end); break;
                    case "lift": MergeBackward(row); break;
                    case "indent": Indent(row, outdent: false, end); break;
                    case "outdent": Indent(row, outdent: true, end); break;
                }
                await Task.Delay(500);
                Report("structure " + verb + " body=" + Document.Body.Replace("\n", "\\n", StringComparison.Ordinal)
                    + " shown=" + string.Join("|", _rows.Children.OfType<BlockRow>().Select(each => each.ShownTextForTest).Where(text => text.Length > 0)).Replace("\n", "\\n", StringComparison.Ordinal));
                break;
            }
            case ["cell", var verb, var needle] when _rows.Children.OfType<BlockRow>().FirstOrDefault(row => row.Block.Kind == Zerus.Core.Editing.BlockKind.Table) is { } grid
                && Zerus.Core.Editing.MarkdownTable.Parse(grid.Block.Text) is { } cellTable:
            {
                if (verb == "link")
                {
                    var link = grid.CellLinkForTest(needle);
                    Report("cell link=" + (link?.Target ?? "none"));
                    break;
                }
                var position = Enumerable.Range(0, cellTable.Rows.Count).SelectMany(r => Enumerable.Range(0, cellTable.Columns).Select(c => (r, c)))
                    .FirstOrDefault(pair => cellTable.Rows[pair.r][pair.c].Contains(needle, StringComparison.Ordinal));
                grid.ReplaceTable(grid.Block.Text, position);
                await Task.Delay(1000);
                Command(verb);
                await Task.Delay(500);
                Report("cell editor=" + (grid.CellEditor?.Text ?? "none"));
                // Moving focus away commits the cell.
                Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
                await Task.Delay(800);
                Report("cell body=" + Document.Body.Replace("\n", "\\n", StringComparison.Ordinal));
                break;
            }
            default:
                // Source mode, typed shortcuts, Continue After, the link picker, the code sheet.
                await RunSourceActionAsync(parts);
                break;
        }
    }
}
