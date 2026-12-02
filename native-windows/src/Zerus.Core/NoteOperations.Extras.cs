using System.Text.RegularExpressions;

namespace Zerus.Core;

public static partial class NoteOperations
{
    /// <summary>The title the Apple apps show: the first body line starting
    /// with "# ", else the file name without its extension.</summary>
    public static string AppleTitle(string path, string content) => new AppleNote(path, content).Title;

    /// <summary>
    /// MacWorkspace.duplicate: a new note named "&lt;title&gt; copy" in the same
    /// folder, holding a fresh <c>zerus-id</c> header and the original's body
    /// (its other properties are not copied). Returns the new path.
    /// </summary>
    public static string DuplicateNote(string root, string path)
    {
        var note = new AppleNote(path, VaultFiles.ReadText(Full(root, path)));
        if (note.Trashed)
        {
            throw new NoteOperationException("Restore the note before duplicating it.");
        }
        var title = CleanTitle(note.Title + " copy") ?? throw new NoteOperationException("Use a title of up to 250 characters without line breaks.");
        var slash = path.LastIndexOf('/');
        var folder = slash >= 0 ? path[..slash] : string.Empty;
        var fileName = SuggestedFileName(title);
        var start = folder.Length == 0 ? fileName + ".md" : $"{folder}/{fileName}.md";
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var candidate = AvailablePath(root, start);
            var full = Full(root, candidate);
            try
            {
                using var stream = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                stream.Write(NoteEdit.Utf8.GetBytes($"---\nzerus-id: {Guid.NewGuid().ToString("D").ToLowerInvariant()}\n---\n{note.Body}"));
                return candidate;
            }
            catch (IOException) when (File.Exists(full))
            {
            }
        }
        throw new NoteOperationException("Could not find a free name for this note.");
    }

    /// <summary>Front matter properties in file order, as the inspector shows
    /// them: Zerus-managed <c>zerus-*</c> keys are hidden, and values the
    /// Apple parser cannot read (complex or duplicate YAML) are null.</summary>
    public static List<(string Key, string? Value, bool IsList)> VisibleProperties(string content) =>
        new AppleFrontmatter(content).Entries
            .Where(entry => !entry.Key.StartsWith("zerus-", StringComparison.OrdinalIgnoreCase))
            .Select(entry => (entry.Key, entry.Value?.Display, entry.Value?.Kind == AppleValueKind.List))
            .ToList();

    /// <summary>"Copy Note Link": <c>[[Title]]</c>, or a <c>#zerus-note:</c>
    /// fragment link when the title has characters a wikilink cannot hold
    /// (NoteReference.markdown).</summary>
    public static string NoteLink(string path, string content)
    {
        var title = AppleTitle(path, content);
        if (title.IndexOfAny(['[', ']', '|', '\\', '\r', '\n', '<', '>', '&']) >= 0)
        {
            var escaped = LinkLabelEscape().Replace(title, @"\$1");
            return "[" + escaped + "](" + new AppleReference(title, title, false).FragmentDestination(title) + ")";
        }
        return "[[" + title + "]]";
    }

    [GeneratedRegex(@"([\\\[\]*_`~<>&])")]
    private static partial Regex LinkLabelEscape();
}
