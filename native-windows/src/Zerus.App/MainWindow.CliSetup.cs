using Zerus.App.Editor;

namespace Zerus.App;

/// <summary>
/// Settings › CLI &amp; agents › Prepare note metadata (MacWorkspace
/// <c>cliSetupHeld</c>): before metadata is reviewed or applied, every main
/// window on the vault saves its open drafts, and setup is refused while a
/// window is busy or has an unresolved save conflict.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Saves the open notes of every main window on
    /// <paramref name="root"/> (the editor and the Files/Links note panes).
    /// Returns the Mac's refusal message, or null when setup may continue.</summary>
    internal static async Task<string?> SaveForCliSetupAsync(string root)
    {
        var peers = App.OpenWindows.OfType<MainWindow>().Where(window => window._library is { } library && SameVault(library.Root, root)).ToList();
        if (peers.Any(peer => peer.CliSetupBlocked))
        {
            return "Finish changes and resolve note conflicts in every vault window before CLI setup.";
        }
        foreach (var session in peers.SelectMany(peer => peer.CliSetupSessions()).ToList())
        {
            await session.SaveAsync();
            if (session.State is not SaveState.Saved || session.HasUnsavedChanges)
            {
                return "An open note could not be saved for CLI setup. Its draft is retained; resolve it before reviewing again.";
            }
        }
        if (peers.Any(peer => peer.CliSetupBlocked || peer.CliSetupSessions().Any(session => session.HasUnsavedChanges)))
        {
            return "Writing or a vault change arrived during CLI setup. Drafts are retained; review again.";
        }
        return null;
    }

    /// <summary>Closing, saving the properties pane layout, or a note with an
    /// unresolved save conflict (the Mac's busy flags and <c>noteDiskChange</c>).</summary>
    private bool CliSetupBlocked =>
        _closingAfterSave || _paneSaving
        || CliSetupSessions().Any(session => session.State is SaveState.Conflict);

    /// <summary>The window's open vault-note sessions.</summary>
    private IEnumerable<NoteSession> CliSetupSessions()
    {
        if (_session is { } session) yield return session;
        // Cached Files/Links views belong to the vault they were made for.
        if (_library is null || _specialRoot != _library.Root) yield break;
        foreach (var view in _specialViews.Values)
        {
            var pane = view switch
            {
                Links.FilesView files => files.NotePane,
                Links.LinksView links => links.NotePane,
                _ => null,
            };
            if (pane?.Session is { } paneSession) yield return paneSession;
        }
    }

    private static bool SameVault(string left, string right) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)), StringComparison.OrdinalIgnoreCase);
}
