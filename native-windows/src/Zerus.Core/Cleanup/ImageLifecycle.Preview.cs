namespace Zerus.Core.Cleanup;

/// <summary>
/// The Images manager's Preview buttons (MacImagesView imageLease): a note's
/// local image or a recently deleted file, read inside the vault (no links,
/// at most 50 MB). Web and other addresses with a scheme are not previewed.
/// </summary>
public static partial class ImageLifecycle
{
    /// <summary>Whether a reference can be previewed (no URL scheme).</summary>
    public static bool CanPreview(string reference) =>
        reference.Length > 0 && !(Uri.TryCreate(reference, UriKind.Absolute, out var uri) && uri.Scheme.Length > 1);

    /// <summary>The bytes of a local image a note refers to.</summary>
    public static byte[] PreviewBytes(string root, string notePath, string reference) => CleanupErrors.Run(() =>
    {
        if (!CanPreview(reference)) throw new NoteOperationException("Only local vault images can be previewed here.");
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        foreach (var candidate in VaultFiles.ResourceCandidates(reference, notePath, root))
        {
            var relative = Path.GetRelativePath(fullRoot, Path.GetFullPath(candidate)).Replace(Path.DirectorySeparatorChar, '/');
            if (relative.StartsWith("../", StringComparison.Ordinal) || relative == ".." || Path.IsPathRooted(relative)) continue;
            if (File.Exists(candidate)) return ImageBytes(root, relative);
        }
        throw new NoteOperationException("This image is unavailable or exceeds the 50 MB file limit. The original is preserved.");
    });

    /// <summary>The bytes of a recently deleted image.</summary>
    public static byte[] PreviewTrashed(string root, TrashedImage entry) => CleanupErrors.Run(() =>
    {
        ArgumentNullException.ThrowIfNull(entry);
        return ImageBytes(root, entry.TrashPath);
    });
}
