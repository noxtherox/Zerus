using System.Text;
using Zerus.Core.Editing;

namespace Zerus.Core.Links.External;

/// <summary>
/// Copy and paste for an external Markdown file (MacMarkdown copy/paste over
/// <c>NativeExternalProjectFiles.fragment</c>/<c>importFragment</c>): local
/// attachments travel only through the file's project folder. Without one,
/// a copy carries no files (so one that shows a local attachment is refused)
/// and a paste that brings files is refused with <see cref="ChooseProject"/>.
/// </summary>
public static class ExternalProjectClipboard
{
    public const string ChooseProject = "Choose this file’s project folder before adding images, or paste into a vault note. Your text is unchanged.";
    public const string MissingFiles = "The clipboard does not contain all attachment files. Paste Markdown source to keep its references unchanged.";

    /// <summary>The fragment copied from an external file: every local
    /// reference read from the project folder (an unreadable one fails the
    /// copy), identified by the project folder like a vault.</summary>
    public static ClipboardFragment Fragment(ExternalProject? project, string markdown)
    {
        if (project is null) return new ClipboardFragment(markdown, null, []);
        long size = Encoding.UTF8.GetByteCount(markdown);
        if (size > ClipboardFragment.Limit) throw new NoteOperationException("Copy a smaller selection.");
        var resources = new List<ClipboardFragment.Resource>();
        foreach (var reference in ClipboardFragment.LocalReferences(markdown, includeNoteFiles: false).Order(StringComparer.Ordinal))
        {
            var location = project.Location(reference);
            var bytes = project.Read(reference);
            size += bytes.Length;
            if (size > ClipboardFragment.Limit) throw new NoteOperationException("The copied attachments exceed 50 MB. Copy a smaller selection.");
            var path = Path.GetRelativePath(project.Root, location).Replace('\\', '/');
            resources.Add(new ClipboardFragment.Resource(reference, path, Path.GetFileName(location), bytes));
        }
        return new ClipboardFragment(markdown, ClipboardFragment.VaultId(project.Root), resources);
    }

    /// <summary>The Markdown to paste into the external file. Without
    /// resources it is the fragment's own Markdown. Otherwise, a file of the
    /// same project with identical bytes is referenced where it is, and any
    /// other is copied to the project's <c>assets/&lt;uuid&gt;-name</c>
    /// (MacClipboard.importName); references become relative to the file.
    /// Files this paste created are removed again when it fails.</summary>
    public static string Import(ExternalProject? project, ClipboardFragment fragment)
    {
        if (fragment.Resources.Count == 0) return fragment.Markdown;
        if (project is null) throw new NoteOperationException(ChooseProject);
        var references = fragment.Resources.Select(resource => resource.Reference).ToHashSet(StringComparer.Ordinal);
        if (!ClipboardFragment.LocalReferences(fragment.Markdown, includeNoteFiles: false).IsSubsetOf(references) || fragment.Resources.Any(resource => resource.Bytes is null))
        {
            throw new NoteOperationException(MissingFiles);
        }
        var sameProject = fragment.Vault == ClipboardFragment.VaultId(project.Root);
        var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
        var created = new List<(string Path, byte[] Bytes)>();
        try
        {
            foreach (var resource in fragment.Resources)
            {
                var bytes = resource.Bytes!;
                string? reused = null;
                if (sameProject && resource.Path is { Length: > 0 } path && !path.StartsWith('/') && !path.Contains('\\', StringComparison.Ordinal) && !path.Split('/').Any(part => part is "" or "." or ".."))
                {
                    try
                    {
                        // locationForProjectPath: the path is relative to the project folder.
                        var candidate = Path.GetFullPath(Path.Combine(project.Root, path.Replace('/', Path.DirectorySeparatorChar)));
                        if (candidate.StartsWith(project.Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                            && File.Exists(candidate) && File.ReadAllBytes(candidate).AsSpan().SequenceEqual(bytes)) reused = Relative(project, candidate);
                    }
                    catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                    {
                    }
                }
                var reference = reused ?? project.ImportAsset(NoteOperations.ImportName(resource.Name), bytes);
                if (reused is null) created.Add((project.Location(reference), bytes));
                var cut = resource.Reference.IndexOfAny(['?', '#']);
                replacements[resource.Reference] = reference + (cut >= 0 ? resource.Reference[cut..] : string.Empty);
            }
        }
        catch
        {
            // Only remove new files still equal to this paste's bytes.
            foreach (var (path, bytes) in created)
            {
                try
                {
                    if (File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) File.Delete(path);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                }
            }
            throw;
        }
        var markdown = fragment.Markdown;
        foreach (var link in MoveMarkdown.Links(markdown).Where(link => link.Kind != MoveLinkKind.Wiki).OrderByDescending(link => link.Start))
        {
            if (replacements.TryGetValue(link.Value, out var replacement)) markdown = markdown.Remove(link.Start, link.Length).Insert(link.Start, link.Replacement(replacement));
        }
        return markdown;
    }

    /// <summary>NativeExternalProjectFiles.relative: <c>./</c> or <c>../</c> from the file's folder, encoded.</summary>
    private static string Relative(ExternalProject project, string target)
    {
        var relative = Path.GetRelativePath(Path.GetDirectoryName(project.Source)!, target).Replace('\\', '/');
        return NoteOperations.EncodedPath(relative.StartsWith("../", StringComparison.Ordinal) ? relative : "./" + relative);
    }
}
