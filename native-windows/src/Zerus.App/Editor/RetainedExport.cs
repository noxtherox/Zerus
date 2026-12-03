namespace Zerus.App.Editor;

/// <summary>
/// MacRetainedNoteBanner "Export text…": saves the editor's retained text
/// (which was not written to the note) to a Markdown file outside the vault
/// and outside the private drafts folder, verifies the written bytes, and
/// records the export so Use saved version / Close retained note unlock.
/// </summary>
internal static class RetainedExport
{
    /// <summary>Asks where to save and exports. Returns the exported path, or
    /// null when cancelled; throws <see cref="IOException"/> with a message to show.</summary>
    public static async Task<string?> ExportAsync(Microsoft.UI.WindowId window, NoteSession session, string vaultRoot)
    {
        var content = session.Document.Serialize();
        var title = Zerus.Core.NoteOperations.AppleTitle(session.RelativePath, content);
        string? path;
        if (App.Automation && Environment.GetEnvironmentVariable("ZERUS_TEST_SAVE_FILE") is { Length: > 0 } scripted)
        {
            // Scripted under UI automation (no file dialog).
            path = scripted;
        }
        else
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(window) { SuggestedFileName = (title.Length == 0 ? "Note" : title) + " retained" };
            picker.FileTypeChoices.Add("Markdown", [".md"]);
            path = (await picker.PickSaveFileAsync())?.Path;
        }
        if (path is null) return null;
        var full = Path.GetFullPath(path);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(vaultRoot)) + Path.DirectorySeparatorChar;
        if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("Export the retained text outside this vault so its saved files stay unchanged.");
        }
        var drafts = Recovery.NoteDraftQueue.Store;
        try
        {
            await Task.Run(() =>
            {
                // Refuses the private drafts folder too, and verifies the written bytes.
                if (drafts is not null) drafts.ExportText(vaultRoot, content, full);
                else Zerus.Core.NoteEdit.AtomicWrite(full, content, expectedRevision: null);
            });
        }
        catch (Exception error) when (error is UnauthorizedAccessException or Zerus.Core.EditException)
        {
            throw new IOException(error.Message, error);
        }
        session.RecordRetainedExport(full, content);
        return full;
    }
}
