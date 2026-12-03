using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Zerus.App.Editor;

/// <summary>
/// A note in the Trash opens read-only (MacWorkspaceView
/// <c>editable: !note.trashed</c>): rows don't enter editing, the toolbar
/// and editing shortcuts are off, Markdown source is read-only, and the
/// session records no change. Reading, selecting, copying, Find and links
/// still work.
/// </summary>
public sealed partial class NoteEditor
{
    /// <summary>True while the open note is in the Trash.</summary>
    public bool ReadOnly => _session?.ReadOnly == true;

    private void ApplyReadOnly()
    {
        var locked = ReadOnly;
        _source.IsReadOnly = locked;
        // Source mode dims the toolbar too (SetSourceMode).
        _toolbar.IsHitTestVisible = !locked && !_sourceMode;
        _toolbar.Opacity = locked || _sourceMode ? 0.4 : 1;
    }

    /// <summary>Swallows keys that would change a read-only note; lets
    /// navigation, selection and copy through.</summary>
    private static bool RejectReadOnlyKey(KeyRoutedEventArgs e)
    {
        var ctrl = BlockRow.IsDown(VirtualKey.Control);
        var allowed = e.Key is VirtualKey.Up or VirtualKey.Down or VirtualKey.Left or VirtualKey.Right or VirtualKey.Home or VirtualKey.End
            or VirtualKey.PageUp or VirtualKey.PageDown or VirtualKey.Shift or VirtualKey.Control or VirtualKey.Menu or VirtualKey.Escape or VirtualKey.Tab
            or (>= VirtualKey.F1 and <= VirtualKey.F24)
            || (ctrl && e.Key is VirtualKey.C or VirtualKey.A or VirtualKey.F or VirtualKey.Insert);
        if (allowed) return false;
        e.Handled = true;
        return true;
    }
}
