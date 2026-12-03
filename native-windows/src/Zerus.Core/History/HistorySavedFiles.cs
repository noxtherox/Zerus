using Zerus.Core.Links.Files;

namespace Zerus.Core.History;

/// <summary>A file a saved revision refers to: its name, and its vault path
/// (null for an external connection, which cannot be opened from history).</summary>
public sealed record HistorySavedFile(string Id, string Name, string? Path);

/// <summary>
/// The saved images and files a version shows (MacHistoryPreview and
/// MacRecoveryView savedFiles): automatic versions page their frozen image
/// snapshots eight at a time; revisions offer buttons for their frozen
/// file copies.
/// </summary>
public static class HistorySavedFiles
{
    /// <summary><c>MacHistoryPreview.pageSize</c>.</summary>
    public const int PageSize = 8;

    private const long MaxBytes = 50L * 1024 * 1024;

    /// <summary>The frozen image references (<c>.zerus/history/blobs/&lt;hash&gt;</c>)
    /// an automatic version's preview shows, in its saved order, each once.</summary>
    public static List<string> Images(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Kind != HistoryEntryKind.Automatic) return [];
        var preview = new AppleNote("Note.md", NoteHistory.Preview(entry));
        var references = HistoryText.ImageLinks(preview.Body).Select(link => link.Value).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var image in entry.Images)
        {
            if (image.GetValueOrDefault("hash") is string hash && HistoryText.IsHash(hash)
                && references.Contains(HistoryText.BlobsFolder + hash) && seen.Add(hash))
            {
                result.Add(HistoryText.BlobsFolder + hash);
            }
        }
        return result;
    }

    /// <summary>The number of image pages (at least one).</summary>
    public static int Pages(int imageCount) => Math.Max(1, (imageCount + PageSize - 1) / PageSize);

    /// <summary>The references shown on <paramref name="page"/> (clamped).</summary>
    public static List<string> Page(IReadOnlyList<string> images, int page)
    {
        ArgumentNullException.ThrowIfNull(images);
        var clamped = Math.Clamp(page, 0, Pages(images.Count) - 1);
        return images.Skip(clamped * PageSize).Take(PageSize).ToList();
    }

    /// <summary>A revision's saved files: its file connection, then its
    /// <c>zerus-attachments</c>, each once.</summary>
    public static List<HistorySavedFile> Files(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var result = new List<HistorySavedFile>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (FileHub.From(content) is { } hub && seen.Add(hub.Id))
        {
            result.Add(new HistorySavedFile(hub.Id, hub.Name, hub.Kind == FileHubKind.Vault ? hub.Path : null));
        }
        foreach (var attachment in FileAttachment.All(content))
        {
            if (seen.Add(attachment.Id)) result.Add(new HistorySavedFile(attachment.Id, attachment.Name, attachment.Path));
        }
        return result;
    }

    /// <summary>Reads a saved file inside the vault (no links, at most 50 MB).</summary>
    public static byte[] Read(string root, HistorySavedFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.Path is not { } path)
        {
            throw new HistoryException("This saved revision refers to an external connection.");
        }
        var full = HistoryFiles.Full(root, path);
        var info = new FileInfo(full);
        if (!info.Exists || HistoryFiles.IsLink(info) || info.Length > MaxBytes)
        {
            throw new HistoryException("This saved file is unavailable or larger than 50 MB.");
        }
        return File.ReadAllBytes(full);
    }
}
