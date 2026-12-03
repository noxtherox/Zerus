namespace Zerus.Core.Links;

/// <summary>
/// Saved links and file notes kept under <c>.zerus/</c> (and their Trash
/// copies), which the ordinary vault scan skips with every hidden folder.
/// The Mac lists them in its note inventory so the Links, Files, Pinned,
/// Archive and Trash collections show them (<c>MacNoteCollection.filter</c>);
/// All Notes and the folder tree leave them out.
/// </summary>
public static class ManagedNotes
{
    /// <summary>The managed folders, as <c>NoteMoves.Snapshot</c> reads them.</summary>
    public static IReadOnlyList<string> Folders { get; } = [SavedLinks.Folder, Files.FileHubs.Folder, ".trash/" + SavedLinks.Folder, ".trash/" + Files.FileHubs.Folder];

    /// <summary>Whether <paramref name="path"/> lies in a managed folder.</summary>
    public static bool Contains(string path) =>
        Folders.Any(folder => path.StartsWith(folder + "/", StringComparison.Ordinal));

    /// <summary>Every Markdown note in the managed folders (subfolders
    /// included; hidden entries and links skipped). Unreadable notes are
    /// reported to <paramref name="onUnreadable"/> and left out.</summary>
    public static List<ScannedNote> Scan(string root, Action<string, Exception>? onUnreadable = null)
    {
        var notes = new List<ScannedNote>();
        foreach (var folder in Folders)
        {
            var full = Path.Combine(root, folder.Replace('/', Path.DirectorySeparatorChar));
            if (Directory.Exists(full))
            {
                Visit(root, new DirectoryInfo(full), folder, notes, onUnreadable);
            }
        }
        return notes;
    }

    private static void Visit(string root, DirectoryInfo directory, string relative, List<ScannedNote> notes, Action<string, Exception>? onUnreadable)
    {
        IEnumerable<FileSystemInfo> entries;
        try
        {
            entries = directory.EnumerateFileSystemInfos().OrderBy(entry => entry.Name, StringComparer.Ordinal).ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            onUnreadable?.Invoke(relative, error);
            return;
        }
        foreach (var entry in entries)
        {
            if (entry.Name.StartsWith('.') || entry.LinkTarget is not null)
            {
                continue;
            }
            var path = relative + "/" + entry.Name;
            if (entry is DirectoryInfo folder)
            {
                Visit(root, folder, path, notes, onUnreadable);
            }
            else if (AppleText.PathExtension(entry.Name).Equals("md", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    notes.Add(Vault.ReadNote(root, path));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
                {
                    onUnreadable?.Invoke(path, error);
                }
            }
        }
    }
}
