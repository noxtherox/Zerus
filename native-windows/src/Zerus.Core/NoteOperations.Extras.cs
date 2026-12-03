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
    /// (its other properties are not copied). Returns the new path. A trashed
    /// note's copy goes to the note's original folder (NoteDocument.folder is
    /// its path without <c>.trash/</c>), outside the Trash.
    /// </summary>
    public static string DuplicateNote(string root, string path)
    {
        var note = new AppleNote(path, VaultFiles.ReadText(Full(root, path)));
        var title = CleanTitle(note.Title + " copy") ?? throw new NoteOperationException("Use a title of up to 250 characters without line breaks.");
        var logical = note.Trashed && path.StartsWith(".trash/", StringComparison.Ordinal) ? path[7..] : path;
        var slash = logical.LastIndexOf('/');
        var folder = slash >= 0 ? logical[..slash] : string.Empty;
        // The original folder may have been removed since the note was trashed.
        if (folder.Length > 0) Directory.CreateDirectory(Full(root, folder));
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

    /// <summary><c>defaultNoteFolderOptions</c>: the vault's folders plus the
    /// effective default, ordinary ones only (<c>MacNewNotePreferences.ordinary</c>),
    /// in Finder order. There is no "automatic" choice: the effective folder is selected.</summary>
    public static List<string> DefaultNoteFolderOptions(IEnumerable<string> folders, string effective)
    {
        static bool Ordinary(string path)
        {
            var parts = path.Split('/');
            return path != "assets" && !path.StartsWith("assets/", StringComparison.Ordinal)
                && parts.All(part => part.Length > 0 && !part.StartsWith('.') && !part.Any(c => c is ':' or '\\' or < ' '));
        }
        return folders.Append(effective).Distinct(StringComparer.Ordinal).Where(Ordinary).Order(Collections.CollectionText.Standard).ToList();
    }

    /// <summary>NativeDefaultNoteFolder.clean: a typed folder path, trimmed;
    /// the folder need not exist yet (it is created when a note is first saved there).</summary>
    public static string CleanDefaultFolder(string input) =>
        ValidFolder(AppleText.TrimWhitespaceAndNewlines(input ?? string.Empty))
        ?? throw new NoteOperationException("Use a folder path such as Work/Projects, with up to eight folder names. Hidden folders, assets, empty names, colons and backslashes are unavailable.");

    /// <summary>
    /// <c>VaultFiles.setDefaultNoteFolder</c>: saves the vault-wide default
    /// folder (null removes it) through the vault journal. Nothing is written
    /// when the file already holds that folder, or when there is no file and
    /// nothing to remove. <c>NativeDefaultNoteFolder.updating</c> keeps
    /// unknown keys and sets <c>version</c> 1, pretty-printed with sorted keys.
    /// </summary>
    public static void SetDefaultNoteFolder(string root, string? folder)
    {
        if (folder is not null && ValidFolder(folder) is null)
        {
            throw new NoteOperationException("Choose an ordinary folder for new notes.");
        }
        var before = VaultTransaction.Existing(Full(root, NoteDefaultsPath));
        if ((before is null && folder is null) || (folder is not null && FolderOperations.StoredDefaultFolder(before) == folder))
        {
            return;
        }
        var after = FolderOperations.UpdatedDefaults(before, folder);
        if (VaultTransaction.Same(before, after))
        {
            return;
        }
        VaultTransaction.Apply(root, [new FileChange(NoteDefaultsPath, before, after)]);
    }

    /// <summary>MacTitleFileSync.title: the title to rename a note's file to
    /// after leaving it, or null when the file keeps its name. Only an
    /// "Untitled" file, or one named after the title the note had when it
    /// was opened, follows its title.</summary>
    public static string? TitleFileSync(string path, string title, string? openedTitle)
    {
        if (path.StartsWith(".zerus/", StringComparison.Ordinal) || IsTrashed(path)
            || !Path.GetExtension(path).Equals(".md", StringComparison.OrdinalIgnoreCase)
            || CleanTitle(title) is not { } clean)
        {
            return null;
        }
        var current = path[(path.LastIndexOf('/') + 1)..];
        if (string.Equals(SuggestedFileName(clean, path), current, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var stem = Unnumbered(current);
        var follows = stem.Equals("Untitled", StringComparison.OrdinalIgnoreCase)
            || (openedTitle is not null && CleanTitle(openedTitle) is { } opened
                && stem.Equals(Unnumbered(SuggestedFileName(opened, path)), StringComparison.OrdinalIgnoreCase));
        return follows ? clean : null;
    }

    private static string Unnumbered(string fileName) =>
        NumberSuffix().Replace(Path.GetFileNameWithoutExtension(fileName), string.Empty);

    [GeneratedRegex(@" \d+$")]
    private static partial Regex NumberSuffix();

    // ---- Attachments and pasted images (MacClipboard, attachFile) ----

    /// <summary>MacClipboard.importName: a safe file name for an imported
    /// file (separators and control characters replaced, a leading UUID
    /// prefix dropped, stem ≤160 and extension ≤24 UTF-8 bytes).</summary>
    public static string ImportName(string original)
    {
        var clean = new string(original.Select(c => c is '/' or '\\' or ':' || c < ' ' ? '-' : c).ToArray());
        var dot = clean.LastIndexOf('.');
        var (stem, extension) = dot > 0 ? (clean[..dot], clean[(dot + 1)..]) : (clean, string.Empty);
        stem = UuidPrefix().Replace(stem, string.Empty);
        static string Bounded(string text, int bytes)
        {
            var result = new System.Text.StringBuilder();
            foreach (var element in EnumerateElements(text))
            {
                if (NoteEdit.Utf8.GetByteCount((result + element).Normalize(System.Text.NormalizationForm.FormD)) > bytes) break;
                result.Append(element);
            }
            return result.ToString();
        }
        var stemBounded = Bounded(stem, 160).Trim(' ', '.');
        var suffix = Bounded(extension, 24);
        return (stemBounded.Length == 0 ? "Attachment" : stemBounded) + (suffix.Length == 0 ? string.Empty : "." + suffix);
    }

    private static IEnumerable<string> EnumerateElements(string text)
    {
        var elements = System.Globalization.StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext()) yield return elements.GetTextElement();
    }

    [GeneratedRegex("^(?:[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}-)+")]
    private static partial Regex UuidPrefix();

    /// <summary>Writes an imported file to <c>assets/&lt;uuid&gt;-&lt;name&gt;</c>
    /// and returns its vault path (never overwrites).</summary>
    public static string ImportAsset(string root, string name, byte[] bytes)
    {
        var path = "assets/" + Guid.NewGuid().ToString("D").ToLowerInvariant() + "-" + name;
        var full = Full(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        using var stream = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        return path;
    }

    /// <summary>MarkdownResources.encodedPath: percent-encodes everything but
    /// letters, digits and <c>/-._~</c>.</summary>
    public static string EncodedPath(string path)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var b in NoteEdit.Utf8.GetBytes(path))
        {
            var c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '.' or '_' or '~') builder.Append(c);
            else builder.Append('%').Append(b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
        }
        return builder.ToString();
    }

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase) { "png", "jpg", "jpeg", "gif", "heic", "webp" };

    /// <summary>The Markdown the Mac "Attach file" button adds: an image or
    /// file link to the imported copy, label escaped.</summary>
    public static string AttachmentMarkdown(string importedPath, string name)
    {
        var label = Regex.Replace(name, @"([\\\[\]])", @"\$1");
        var extension = Path.GetExtension(name).TrimStart('.');
        return (ImageExtensions.Contains(extension) ? "!" : string.Empty) + "[" + label + "](" + EncodedPath(importedPath) + ")";
    }

    /// <summary>Appends a block to a note body after a blank line, using the
    /// note's line ending (MacMarkdown.importAttachment).</summary>
    public static string AppendBlock(string content, string block)
    {
        var ending = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var boundary = content.Length == 0 || content.EndsWith(ending + ending, StringComparison.Ordinal) ? string.Empty
            : content.EndsWith(ending, StringComparison.Ordinal) ? ending : ending + ending;
        return content + boundary + block.Trim('\r', '\n').Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", ending, StringComparison.Ordinal) + ending;
    }

    // ---- Note link completion (MacNoteLinkCompletion) ----

    /// <summary>MacNoteLinkTrigger.match: "@query" after a line start, space
    /// or "(", or "[[query"; returns where the trigger starts in
    /// <paramref name="beforeCaret"/> and the query typed so far.</summary>
    public static (int Start, string Query)? LinkTrigger(string beforeCaret)
    {
        var line = beforeCaret[(beforeCaret.LastIndexOf('\n') + 1)..];
        var offset = beforeCaret.Length - line.Length;
        var match = LinkTriggerPattern().Match(line);
        if (!match.Success) return null;
        var group = match.Groups[1].Success ? 1 : 3;
        return (offset + match.Groups[group].Index, match.Groups[group + 1].Value);
    }

    [GeneratedRegex(@"(?:^|[\s(])(@([^@\[\]\n]{0,100}))$|(?:^|[^\[])(\[\[([^\[\]\n]{0,100}))$")]
    private static partial Regex LinkTriggerPattern();

    /// <summary>MacNoteLinkTrigger.candidates: up to eight non-trashed notes
    /// whose title or path contains the query (case and diacritics folded),
    /// exact title matches first, then by path.</summary>
    public static List<ScannedNote> LinkCandidates(IEnumerable<ScannedNote> notes, string query)
    {
        var folded = Fold(query.Trim(' ', '\t'));
        var titles = notes.Where(note => !IsTrashed(note.Path))
            .Select(note => (Note: note, Title: AppleTitle(note.Path, note.Content)))
            .Where(item => folded.Length == 0 || Fold(item.Title + " " + item.Note.Path).Contains(folded, StringComparison.Ordinal))
            .ToList();
        var compare = System.Globalization.CultureInfo.CurrentCulture.CompareInfo;
        return titles
            .OrderByDescending(item => compare.Compare(item.Title, query, System.Globalization.CompareOptions.IgnoreCase) == 0)
            .ThenBy(item => item.Note.Path, Comparer<string>.Create((a, b) => compare.Compare(a, b, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.NumericOrdering)))
            .Take(8)
            .Select(item => item.Note)
            .ToList();
    }

    private static string Fold(string text)
    {
        var decomposed = text.Normalize(System.Text.NormalizationForm.FormD);
        var builder = new System.Text.StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                builder.Append(c);
            }
        }
        return builder.ToString().ToLowerInvariant();
    }

    /// <summary>The link the editor inserts for a chosen note: a stable
    /// <c>[[zerus:id|Title]]</c> (or the path without ".md" when the note has
    /// no id), as NoteReference.markdown with an explicit label.</summary>
    public static string LinkMarkdown(ScannedNote note) => LinkMarkdown(note, null);

    /// <summary><see cref="LinkMarkdown(ScannedNote)"/> with other display
    /// text (the link sheet's "Display text"); empty uses the title.</summary>
    public static string LinkMarkdown(ScannedNote note, string? label)
    {
        var apple = new AppleNote(note.Path, note.Content);
        var target = apple.StableId is { } id ? "zerus:" + id : (note.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? note.Path[..^3] : note.Path);
        var title = string.IsNullOrEmpty(label) ? apple.Title : label;
        if (target.IndexOfAny(['[', ']', '|', '\\', '\r', '\n']) >= 0 || title.IndexOfAny(['[', ']', '|', '\\', '\r', '\n', '<', '>', '&']) >= 0)
        {
            return "[" + LinkLabelEscape().Replace(title, @"\$1") + "](" + new AppleReference(target, title, true).FragmentDestination(title) + ")";
        }
        return "[[" + target + "|" + title + "]]";
    }

    /// <summary>VaultFiles.createLinkTarget: an existing note with that title,
    /// or a new one in <paramref name="folder"/> (the default folder for the
    /// vault root or hidden folders). Returns its path.</summary>
    public static string CreateLinkTarget(string root, IReadOnlyList<ScannedNote> notes, string title, string folder)
    {
        title = CleanTitle(title) ?? throw new NoteOperationException("Enter a title on one line, up to 250 characters.");
        var matches = notes.Where(note => !IsTrashed(note.Path)
            && System.Globalization.CultureInfo.CurrentCulture.CompareInfo.Compare(AppleTitle(note.Path, note.Content), title, System.Globalization.CompareOptions.IgnoreCase) == 0).ToList();
        if (matches.Count == 1) return matches[0].Path;
        if (matches.Count > 1) throw new NoteOperationException("More than one note has this title. Choose a specific note from the suggestions.");
        var directory = folder.Length == 0 || folder.StartsWith('.') ? DefaultNoteFolder(root) : folder;
        var path = directory + "/" + SuggestedFileName(title) + ".md";
        if (notes.Any(note => note.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) || File.Exists(Full(root, path)))
        {
            throw new NoteOperationException("That filename already exists. Choose another title.");
        }
        var full = Full(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        using (var stream = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(NoteEdit.Utf8.GetBytes(NewNoteContent(title, Guid.NewGuid())));
        }
        return path;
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
