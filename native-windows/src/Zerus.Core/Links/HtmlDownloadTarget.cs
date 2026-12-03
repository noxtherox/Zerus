using System.Security.Cryptography;

namespace Zerus.Core.Links;

/// <summary>
/// Port of <c>MacHTMLDownloadTarget</c>: an HTML preview download is staged
/// beside its user-chosen destination, and the destination's existing bytes
/// are replaced only after a complete transfer, once its folder and its
/// fingerprint (SHA-256 of the file, or its absence) are checked again. A
/// destination that appeared, changed or was removed meanwhile is preserved.
/// </summary>
public sealed class HtmlDownloadTarget
{
    private readonly string? _original;
    private readonly (string Path, DateTime Created) _parent;

    private HtmlDownloadTarget(string destination, string temporary, string? original, (string, DateTime) parent)
    {
        Destination = destination;
        Temporary = temporary;
        _original = original;
        _parent = parent;
    }

    public string Destination { get; }

    /// <summary>Where the transfer writes until <see cref="Commit"/>.</summary>
    public string Temporary { get; }

    /// <summary>Records the destination as it is now (refusing a folder or a link).</summary>
    public static HtmlDownloadTarget Prepare(string destination)
    {
        destination = Path.GetFullPath(destination);
        var parent = Path.GetDirectoryName(destination) ?? throw new NoteOperationException("Choose a regular destination file for this download.");
        var temporary = Path.Combine(parent, ".zerus-html-download-" + Guid.NewGuid().ToString("D").ToUpperInvariant());
        return new HtmlDownloadTarget(destination, temporary, Fingerprint(destination), Identity(parent));
    }

    /// <summary>Moves the finished transfer into place, or throws with the reason (the destination is unchanged).</summary>
    public void Commit()
    {
        try
        {
            if (Identity(Path.GetDirectoryName(Destination)!) != _parent)
            {
                throw new NoteOperationException("The download folder changed. Its current files were preserved.");
            }
            if (Fingerprint(Destination) != _original)
            {
                throw new NoteOperationException("The download destination changed while transferring. Its current file was preserved.");
            }
            var staged = new FileInfo(Temporary);
            if (!staged.Exists || staged.LinkTarget is not null)
            {
                throw new NoteOperationException("The downloaded file is unavailable.");
            }
            if (_original is null)
            {
                try
                {
                    File.Move(Temporary, Destination, overwrite: false);
                }
                catch (IOException) when (File.Exists(Destination) || Directory.Exists(Destination))
                {
                    throw new NoteOperationException("The download destination appeared or could not be saved. Its existing file was preserved.");
                }
            }
            else
            {
                File.Replace(Temporary, Destination, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
        }
        finally
        {
            Discard();
        }
    }

    /// <summary>Removes the staged transfer, if any.</summary>
    public void Discard()
    {
        try
        {
            if (File.Exists(Temporary)) File.Delete(Temporary);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static (string, DateTime) Identity(string folder)
    {
        var info = new DirectoryInfo(folder);
        if (!info.Exists || info.LinkTarget is not null)
        {
            throw new NoteOperationException("The download folder changed. Its current files were preserved.");
        }
        return (info.FullName, info.CreationTimeUtc);
    }

    private static string? Fingerprint(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return LinkOrNull(path);
        }
        var info = new FileInfo(path);
        if (Directory.Exists(path) || info.LinkTarget is not null)
        {
            throw new NoteOperationException("Choose a regular destination file for this download.");
        }
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>A dangling link still counts as an existing entry (it is refused).</summary>
    private static string? LinkOrNull(string path) =>
        new FileInfo(path).LinkTarget is not null ? throw new NoteOperationException("Choose a regular destination file for this download.") : null;
}
