namespace Zerus.App.Links;

/// <summary>
/// What the file card (<see cref="FileHubCard"/>) and the saved-link bar
/// (<see cref="SavedLinkBar"/>) need from the editor that shows the note
/// below them (macOS <c>MacFileHubPane</c> / <c>MacSavedLinkPane</c> wrap the
/// main editor's writing area).
/// </summary>
internal sealed class DocumentPaneHost
{
    public required string Root { get; init; }
    public required Microsoft.UI.WindowId Window { get; init; }

    /// <summary>The vault's folders (Link Document… destination choices).</summary>
    public required Func<IReadOnlyList<string>> Folders { get; init; }

    /// <summary>Saves the open note; false when it couldn't be saved.</summary>
    public required Func<Task<bool>> SaveNote { get; init; }

    /// <summary>Re-reads the open note after an operation rewrote it.</summary>
    public required Func<Task> ReloadNote { get; init; }

    /// <summary>Shows a problem (null clears it).</summary>
    public required Action<string?> Report { get; init; }

    /// <summary>Vault files changed: re-read them and show <c>path</c> (null keeps the open note).</summary>
    public required Func<string?, Task> Changed { get; init; }

    /// <summary>Moves the note to Trash or restores it (the note menu's command).</summary>
    public required Func<Task> ToggleTrash { get; init; }

    /// <summary>The pane's layout changed (preview shown, hidden or expanded).</summary>
    public Action? Relayout { get; init; }
}
