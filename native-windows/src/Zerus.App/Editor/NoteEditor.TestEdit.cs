namespace Zerus.App.Editor;

public sealed partial class NoteEditor
{
    private static bool _editHookRan;

    /// <summary>UI tests (ZERUS_AUTOMATION=1, once per run):
    /// <c>ZERUS_TEST_EDIT=needle|text|enter</c> starts editing the first block
    /// containing <c>needle</c> with the caret at its end, then optionally
    /// inserts <c>text</c> there as typing would and presses Enter.</summary>
    private void RunEditTestHook()
    {
        if (_editHookRan || !App.Automation || _session is null) return;
        // ZERUS_TEST_CODE_LANGUAGE=1 opens the first code block's Language… dialog.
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
                    await ChangeCodeLanguageAsync(code);
                }
            };
            start.Start();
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
}
