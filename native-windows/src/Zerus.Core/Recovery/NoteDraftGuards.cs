namespace Zerus.Core.Recovery;

/// <summary>
/// Refusals for vault changes that would rewrite a note whose unsaved text
/// is kept as a recovery draft on this PC (<c>MacNoteRecoveryStore.firstRetained</c>
/// in <c>applyMacSchemaMaintenance</c> and <c>applyCLIMetadata</c>).
/// </summary>
public static class NoteDraftGuards
{
    /// <summary><c>applyMacSchemaMaintenance</c> (folder properties and Repair relations).</summary>
    public static string FolderDefinitions(string path) =>
        $"A retained draft exists for {path}. Resolve or export it before changing folder definitions.";

    /// <summary><c>applyCLIMetadata</c>.</summary>
    public static string CliMetadata(string path) =>
        "A retained note draft exists for " + path + ". Save or resolve it before preparing CLI metadata.";

    /// <summary>Throws <paramref name="message"/> for the first of
    /// <paramref name="paths"/> with a retained draft. No store (no device
    /// folder) refuses nothing.</summary>
    public static void Refuse(NoteDrafts? drafts, string root, IEnumerable<string> paths, Func<string, string> message)
    {
        if (drafts?.FirstRetained(root, paths) is { } path) throw new NoteOperationException(message(path));
    }
}
