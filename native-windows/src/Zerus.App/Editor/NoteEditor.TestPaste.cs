namespace Zerus.App.Editor;

public sealed partial class NoteEditor
{
    /// <summary>Test hook (UI automation only): pastes the clipboard at the
    /// end of the last block, as Ctrl+V there would.</summary>
    internal Task PasteAtEndForTestAsync()
    {
        if (RowAt(_rows.Children.Count - 1) is not { } row) return Task.CompletedTask;
        return PasteAsync(row, row.Block.Text.Length, 0, matchStyle: false);
    }
}
