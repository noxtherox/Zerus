namespace Zerus.Core.Collections;

/// <summary>
/// <c>MacWorkspace.noteCount(in:)</c>: the sidebar's folder counts. Every
/// note outside the Trash and <c>.zerus/</c> counts once for each folder
/// above it, archived notes included.
/// </summary>
public static class FolderCounts
{
    public static Dictionary<string, int> Count(IEnumerable<ScannedNote> notes)
    {
        ArgumentNullException.ThrowIfNull(notes);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var note in notes)
        {
            if (CollectionText.Trashed(note.Path) || note.Path.StartsWith(".zerus/", StringComparison.Ordinal))
            {
                continue;
            }
            for (var index = note.Path.IndexOf('/', StringComparison.Ordinal); index >= 0; index = note.Path.IndexOf('/', index + 1))
            {
                var folder = note.Path[..index];
                counts[folder] = counts.GetValueOrDefault(folder) + 1;
            }
        }
        return counts;
    }
}
