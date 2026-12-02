namespace Zerus.App.Editor;

public sealed partial class NoteEditor
{
    private (NoteSession? Session, string Text) _aiSelection;

    /// <summary>Records the latest text selection in a block, so Rewrite
    /// Selection (on-device AI) still sees it after focus moves to the menu.</summary>
    internal void RememberSelection(string text) => _aiSelection = (_session, text);

    /// <summary>The text last selected in this note, or empty.</summary>
    public string LastSelectedText => ReferenceEquals(_aiSelection.Session, _session) ? _aiSelection.Text : string.Empty;
}
