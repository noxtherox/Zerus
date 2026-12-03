using Zerus.App.Editor;

namespace Zerus.App.Links;

internal sealed partial class ExternalNotesView
{
    /// <summary>Follows a clicked link like the main editor
    /// (MacExternalNotesView <c>onLink</c> → <c>workspace.follow</c>); set by
    /// the window. Without it only web links open.</summary>
    public Func<string, bool, NoteEditor, Task>? FollowLink { get; set; }
}
