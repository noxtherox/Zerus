using Zerus.App.Editor;
using Zerus.Core.History;

namespace Zerus.App;

/// <summary>
/// Settings › Version history (MacWorkspace <c>historyManagementSnapshot</c>
/// and <c>checkHistoryManagement</c>): before a cleanup or clearing review
/// is prepared, every main window on the vault saves its open notes (editor,
/// kept tabs, Files/Links note panes); before and after preparing and
/// before applying, the review is refused while a note is unsaved, retained
/// or conflicted, or a window is busy. This PC's recovery drafts (note,
/// external note and task drafts) are captured for the review and must not
/// change before it is applied.
/// </summary>
public sealed partial class MainWindow
{
    internal const string HistorySaveRefusal = "Save the note or reopen history settings in its original vault.";
    internal const string HistoryChangedRefusal = "The note or vault changed, or another file change is saving. Reopen history settings.";

    /// <summary>Saves the vault's open notes in every window. Returns the
    /// Mac's refusal, or null when the review may be prepared.</summary>
    internal static async Task<string?> SaveForHistoryManagementAsync(string root)
    {
        if (HistoryManagementPeers(root).Any(peer => peer._closingAfterSave || peer._paneSaving)) return HistoryChangedRefusal;
        foreach (var session in HistoryManagementPeers(root).SelectMany(peer => peer.HistoryManagementSessions(root)).Distinct().ToList())
        {
            await session.SaveAsync();
            if (session.State is not SaveState.Saved || session.HasUnsavedChanges) return HistorySaveRefusal;
        }
        return HistoryManagementHeld(root);
    }

    /// <summary><c>checkHistoryManagement</c> without saving: null when every
    /// open note of the vault is saved and no window is busy.</summary>
    internal static string? HistoryManagementHeld(string root) =>
        HistoryManagementPeers(root).Any(peer => peer._closingAfterSave || peer._paneSaving
            || peer.HistoryManagementSessions(root).Any(session => session.State is not SaveState.Saved || session.HasUnsavedChanges))
            ? HistoryChangedRefusal
            : null;

    /// <summary><c>MacHistoryDrafts.capture</c>: this PC's note, external
    /// note and task recovery drafts, after queued draft writes finish.</summary>
    internal static async Task<IReadOnlyDictionary<string, byte[]>> CaptureHistoryDraftsAsync()
    {
        await Recovery.NoteDraftQueue.FlushAsync();
        var folders = HistoryDraftFolders();
        return await Task.Run(() => HistoryMaintenance.CaptureDrafts(folders));
    }

    /// <summary>This PC's note, external note and task recovery draft folders
    /// (also <see cref="HistoryMaintenance.DraftFolders"/>, for automatic retention).</summary>
    internal static List<string> HistoryDraftFolders()
    {
        var folders = new List<string> { Path.Combine(Links.LinkUi.ExternalDirectory, "Drafts") };
        if (Models.DeviceStore.PathFor("Drafts") is { } notes) folders.Add(notes);
        if (Models.DeviceStore.PathFor("TaskDrafts") is { } tasks) folders.Add(tasks);
        return folders;
    }

    private static List<MainWindow> HistoryManagementPeers(string root) =>
        App.OpenWindows.OfType<MainWindow>().Where(window => window._library is { } library && SameVault(library.Root, root)).ToList();

    /// <summary>The window's open notes in <paramref name="root"/>: the
    /// editor, kept tabs and the Files/Links note panes.</summary>
    private IEnumerable<NoteSession> HistoryManagementSessions(string root) =>
        OpenSessions().Concat(CliSetupSessions()).Where(session => !session.IsExternal && SameVault(session.Root, root));
}
