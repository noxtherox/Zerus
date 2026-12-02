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

    /// <summary>The default folder saved in <c>.zerus/note-defaults.json</c>, if valid.</summary>
    public static string? StoredDefaultNoteFolder(string root)
    {
        var file = Full(root, NoteDefaultsPath);
        try
        {
            return File.Exists(file) && AppleJson.Parse(File.ReadAllBytes(file)) is Dictionary<string, object?> json
                && json.GetValueOrDefault("defaultFolder") is string value ? ValidFolder(value) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>NativeDefaultNoteFolder.updating: read-modify-write of
    /// <c>.zerus/note-defaults.json</c> keeping unknown keys, <c>version</c> 1,
    /// written pretty-printed with sorted keys like JSONSerialization; null
    /// removes the saved folder.</summary>
    public static void SetDefaultNoteFolder(string root, string? folder)
    {
        if (folder is not null && ValidFolder(folder) is null)
        {
            throw new NoteOperationException("Choose an ordinary folder for new notes.");
        }
        var file = Full(root, NoteDefaultsPath);
        var json = new Dictionary<string, object?>(StringComparer.Ordinal);
        string? before = null;
        if (File.Exists(file))
        {
            before = VaultFiles.ReadText(file);
            try
            {
                if (AppleJson.Parse(NoteEdit.Utf8.GetBytes(before)) is Dictionary<string, object?> existing) json = existing;
            }
            catch (System.Text.Json.JsonException)
            {
                // An unreadable file starts a new object, as on macOS.
            }
        }
        json["version"] = new AppleJsonNumber("1");
        if (folder is null) json.Remove("defaultFolder");
        else json["defaultFolder"] = folder;
        string text;
        try
        {
            text = AppleJson.Write(json, pretty: true);
        }
        catch (AppleJsonUnsupportedException error)
        {
            throw new NoteOperationException("The new-note settings file holds values Zerus on Windows can't rewrite exactly (" + error.Message + "). Change it on Mac or iPhone.");
        }
        NoteEdit.AtomicWrite(file, text, before is null ? null : Metadata.ContentRevision(before));
    }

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
