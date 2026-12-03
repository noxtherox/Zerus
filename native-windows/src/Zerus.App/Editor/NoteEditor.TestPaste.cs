using Windows.ApplicationModel.DataTransfer;

namespace Zerus.App.Editor;

public sealed partial class NoteEditor
{
    // Test hook: holds a paste in preparation so the busy overlay can be checked.
    private TimeSpan _testPasteDelay;

    /// <summary>Test hook (UI automation only): pastes the clipboard at the
    /// end of the last block, as Ctrl+V there would.</summary>
    internal Task PasteAtEndForTestAsync()
    {
        if (RowAt(_rows.Children.Count - 1) is not { } row) return Task.CompletedTask;
        return PasteAsync(row, row.Block.Text.Length, 0, matchStyle: false);
    }

    /// <summary>Test hook (<c>slowpaste|cancel|text</c> or <c>slowpaste|finish|text</c>):
    /// a paste held for 3 s; reports the lock and overlay after 1 s, then
    /// cancels it as Esc would (or lets it finish) and reports whether the text arrived.</summary>
    private async Task SlowPasteForTestAsync(bool cancel, string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        _testPasteDelay = TimeSpan.FromSeconds(3);
        var paste = PasteAtEndForTestAsync();
        await Task.Delay(1000);
        Report($"slowpaste busy={Pasting} overlay={(_pasteLock.Visibility == Microsoft.UI.Xaml.Visibility.Visible && _pasteLock.Opacity > 0)}");
        if (cancel) CancelPaste();
        await paste;
        _testPasteDelay = TimeSpan.Zero;
        Report($"slowpaste done busy={Pasting} pasted={Document.Serialize().Contains(text, StringComparison.Ordinal)}");
    }
}
