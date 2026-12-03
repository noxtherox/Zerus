using System.Text;
using Zerus.Core.Links.Files;

namespace Zerus.Core.Links.External;

/// <summary>
/// Recovery for a pending external move (MacExternalMoveRecovery): the
/// retained original Markdown, saved as a separate recovery copy, and
/// discarding the private record. Never writes over the original, the vault
/// copy or the private recovery folder.
/// </summary>
public static class ExternalMoveRecovery
{
    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The retained original as text ("Unreadable UTF-8" when it is not).</summary>
    public static string RetainedMarkdown(ExternalMoveRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        try
        {
            return Strict.GetString(record.SourceBytes);
        }
        catch (DecoderFallbackException)
        {
            return "Unreadable UTF-8";
        }
    }

    /// <summary>The suggested recovery file name ("Recovered …").</summary>
    public static string SuggestedName(ExternalMoveRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return "Recovered " + record.SourceName;
    }

    /// <summary><c>exportPendingOriginal</c>: writes the retained original
    /// bytes exactly to <paramref name="target"/> and verifies them, refusing
    /// the connected original, the vault copy and the private folders.</summary>
    public static void ExportOriginal(ExternalMoveRecord record, string target, ExternalNotes notes, ExternalMoveStore moves)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(notes);
        ArgumentNullException.ThrowIfNull(moves);
        ArgumentException.ThrowIfNullOrEmpty(target);
        if (!moves.Pending().Any(pending => pending.Same(record)))
        {
            throw new NoteOperationException("This pending move changed. Reload it before exporting.");
        }
        var path = FileMappings.CanonicalPath(Path.GetFullPath(target));
        if (notes.Entries().FirstOrDefault(entry => entry.Id == record.SourceId) is { } entry
            && string.Equals(path, FileMappings.CanonicalPath(entry.Path), StringComparison.OrdinalIgnoreCase))
        {
            throw new NoteOperationException("Export to a separate file to keep the original protected.");
        }
        var destination = FileMappings.CanonicalPath(Path.Combine(record.DestinationRoot, record.DestinationPath.Replace('/', Path.DirectorySeparatorChar)));
        if (string.Equals(path, destination, StringComparison.OrdinalIgnoreCase) || Inside(path, notes.Directory) || Inside(path, moves.Directory))
        {
            throw new NoteOperationException("Export to a separate Markdown file outside the original and private recovery folder.");
        }
        if (System.IO.Directory.Exists(path))
        {
            throw new NoteOperationException("Choose a Markdown file, not a folder, for the recovery copy.");
        }
        VaultTransaction.WriteAtomic(path, record.SourceBytes);
        var saved = new FileInfo(path);
        if (!saved.Exists || saved.Length != record.SourceBytes.Length || !File.ReadAllBytes(path).AsSpan().SequenceEqual(record.SourceBytes))
        {
            throw new NoteOperationException("The exported copy could not be verified. Keep this editor open and export the draft again.");
        }
    }

    /// <summary>"Discard recovery record": removes only the private move
    /// record and its retained bytes; files and the connection stay.</summary>
    public static void Discard(ExternalMoveRecord record, ExternalMoveStore moves)
    {
        ArgumentNullException.ThrowIfNull(moves);
        moves.Finish(record);
    }

    private static bool Inside(string path, string folder)
    {
        var root = FileMappings.CanonicalPath(Path.GetFullPath(folder));
        return string.Equals(path, root, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
