using Zerus.App.Editor;
using Zerus.Core;

namespace Zerus.App;

/// <summary>
/// Opening the Images manager (MacImagesView) for the open note, or without
/// one for the vault's deleted images (the Trash row's Deleted Images…).
/// MacWorkspace.imageSnapshot/applyImageChange: every review saves the open
/// note first and is refused while it keeps unsaved text, and a change never
/// reloads the note over writing typed meanwhile.
/// </summary>
public sealed partial class MainWindow
{
    // MacWorkspace.imageUndo: the last removal, kept while this vault is open.
    private readonly ImageUndoSlot _imageUndo = new();

    private void ShowImages(NoteSession? note)
    {
        if (_library is not { } library) return;
        var root = library.Root;
        var window = new ImagesWindow(root, note is { IsExternal: false } ? note.RelativePath : null, () => ImagesChangedAsync(root))
        {
            Busy = BeginBusy,
            Ready = () => ImagesReadyAsync(root),
            Undo = _imageUndo,
        };
        if (App.Automation) window.AppWindow.Show(activateWindow: false);
        else window.Activate();
    }

    /// <summary>Saves the open note; why images can't change now, or null.</summary>
    private async Task<string?> ImagesReadyAsync(string root)
    {
        const string refusal = "Save the note or reopen Images in its original vault.";
        if (_library?.Root != root) return refusal;
        if (_session is not { } session) return null;
        if (session.DiskChange is not null) return refusal;
        await session.SaveAsync();
        if (!ReferenceEquals(session, _session)) return _library?.Root == root ? null : refusal;
        return session.State is SaveState.Failed or SaveState.Conflict || session.HasUnsavedChanges ? refusal : null;
    }

    /// <summary>After an image change: reloads the open note, unless writing
    /// arrived meanwhile; then the note keeps it and the notice is returned.</summary>
    private async Task<string?> ImagesChangedAsync(string root)
    {
        if (_library?.Root != root || _session is not { IsExternal: false } session) return null;
        if (session.DiskChange is not null || session.HasUnsavedChanges || session.State is SaveState.Failed or SaveState.Conflict)
        {
            return "The image change was saved. Your newer note draft is kept; save or export it before reloading the note.";
        }
        await session.ReloadAsync();
        if (!ReferenceEquals(session, _session)) return null;
        Editor.Reload();
        UpdateSaveStatus();
        NoteSaved(await Task.Run(() => Vault.ReadNote(root, session.RelativePath)));
        return null;
    }
}
