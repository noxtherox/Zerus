using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Zerus.Core;

/// <summary>A refused or failed vault operation; its message is shown to the user.</summary>
public class NoteOperationException(string message) : Exception(message);

/// <summary>
/// Note-level file operations with the same on-disk results as the Apple
/// apps (<c>native-ios/Sources</c>, shared by macOS): creating notes, the
/// vault Trash, and the pinned/archived flags. Paths are vault-relative with
/// forward slashes.
/// </summary>
public static partial class NoteOperations
{
    public const string TrashFolder = ".trash";
    public const string NoteDefaultsPath = ".zerus/note-defaults.json";
    public const string DefaultTitle = "Untitled";
    private const string FallbackFolder = "Notes";
    private const string LegacyFolder = "Inbox";

    // ---- New notes (MacWorkspace.createNote, NativeDefaultNoteFolder) ----

    /// <summary>The folder for new notes when no folder is selected:
    /// <c>defaultFolder</c> in <c>.zerus/note-defaults.json</c>, else an
    /// existing top-level "Inbox" folder (any case), else "Notes".</summary>
    public static string DefaultNoteFolder(string root)
    {
        try
        {
            var file = Full(root, NoteDefaultsPath);
            if (File.Exists(file))
            {
                using var json = JsonDocument.Parse(File.ReadAllBytes(file));
                if (json.RootElement.ValueKind == JsonValueKind.Object
                    && json.RootElement.TryGetProperty("defaultFolder", out var value)
                    && value.ValueKind == JsonValueKind.String
                    && ValidFolder(value.GetString()!) is { } stored)
                {
                    return stored;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        try
        {
            var inbox = Directory.EnumerateDirectories(root)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(name => name.Equals(LegacyFolder, StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal)
                .FirstOrDefault();
            if (inbox is not null)
            {
                return inbox;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
        return FallbackFolder;
    }

    /// <summary>NativeDefaultNoteFolder.validated: up to eight ordinary folder
    /// names; no hidden folders, <c>assets</c>, colons or backslashes.</summary>
    public static string? ValidFolder(string value)
    {
        var parts = value.Split('/');
        if (value.Length == 0 || parts.Length > 8 || value == "assets" || value.StartsWith("assets/", StringComparison.Ordinal))
        {
            return null;
        }
        return parts.All(part => part.Length > 0 && !part.StartsWith('.') && NoteEdit.Utf8.GetByteCount(part) <= 100
                && !part.Contains('\\', StringComparison.Ordinal) && !part.Contains(':', StringComparison.Ordinal)
                // CharacterSet.controlCharacters: categories Cc and Cf, so
                // invisible format characters (such as U+200B) are refused too.
                && !part.EnumerateRunes().Any(rune => Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format))
            ? value
            : null;
    }

    /// <summary>The initial text of a new note: an id header and either an H1
    /// with <paramref name="title"/> or a bare <c>#</c> (PR #59: keeps the title
    /// editable with a visual placeholder while the list and tab fall back to the
    /// filename), with LF line endings.</summary>
    public static string NewNoteContent(string? title, Guid id)
    {
        var heading = title is null ? "#" : "# " + title;
        return $"---\nzerus-id: {id.ToString("D").ToLowerInvariant()}\n---\n{heading}\n\n";
    }

    /// <summary>Creates <c>folder/title.md</c> (with " 2", " 3"… when taken)
    /// and returns its vault-relative path. Never overwrites a file. Passing
    /// <c>null</c> creates an unnamed note (<c>Untitled.md</c> with a bare
    /// <c>#</c> heading so the editor draws its title placeholder).</summary>
    public static string CreateNote(string root, string folder, string? title = null)
    {
        string? cleaned = null;
        if (title is not null)
        {
            cleaned = CleanTitle(title) ?? throw new NoteOperationException("Use a title of up to 250 characters without line breaks.");
        }
        var fileName = SuggestedFileName(cleaned ?? DefaultTitle);
        var start = folder.Length == 0 ? fileName + ".md" : $"{folder}/{fileName}.md";
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var path = AvailablePath(root, start);
            var full = Full(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            try
            {
                using var stream = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                stream.Write(NoteEdit.Utf8.GetBytes(NewNoteContent(cleaned, Guid.NewGuid())));
                return path;
            }
            catch (IOException) when (File.Exists(full))
            {
                // Another app created the same name between the check and the write.
            }
        }
        throw new NoteOperationException("Could not find a free name for this note.");
    }

    /// <summary>NativeNoteRename.cleanTitle: trimmed, 1–250 characters
    /// (grapheme clusters), with no control or format characters (Cc, Cf)
    /// and no line separators.</summary>
    public static string? CleanTitle(string title)
    {
        var trimmed = AppleText.TrimWhitespaceAndNewlines(title);
        var length = new System.Globalization.StringInfo(trimmed).LengthInTextElements;
        var invalid = trimmed.EnumerateRunes().Any(rune => AppleText.IsNewline((char)Math.Min(rune.Value, char.MaxValue))
            || Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format);
        return length is > 0 and <= 250 && !invalid ? trimmed : null;
    }

    /// <summary>NativeNoteRename.suggestedFilename: a portable file name for
    /// a title, keeping the extension of <paramref name="path"/>.</summary>
    public static string SuggestedFileName(string title, string path) =>
        SuggestedFileName(title) + "." + AppleText.PathExtension(path);

    /// <summary>NativeNoteRename.suggestedFilename without the extension:
    /// a portable file stem for a title.</summary>
    public static string SuggestedFileName(string title)
    {
        var replaced = AppleText.TrimWhitespaceAndNewlines(new string(title.Select(c => c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' or '#' or '[' or ']' or < ' ' ? '-' : c).ToArray()));
        // Swift removes whole characters: a dot that carries a combining mark stays.
        while (replaced.StartsWith('.') && System.Globalization.StringInfo.GetNextTextElementLength(replaced) == 1)
        {
            replaced = replaced[1..];
        }
        while (Math.Max(NoteEdit.Utf8.GetByteCount(replaced), NoteEdit.Utf8.GetByteCount(replaced.Normalize(NormalizationForm.FormD))) > 180)
        {
            var elements = System.Globalization.StringInfo.ParseCombiningCharacters(replaced);
            replaced = replaced[..elements[^1]];
        }
        replaced = replaced.TrimEnd('.', ' ');
        if (ReservedName().IsMatch(replaced))
        {
            replaced = "_" + replaced;
        }
        return replaced.Length == 0 ? DefaultTitle : replaced;
    }

    [GeneratedRegex("^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\\..*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReservedName();

    // ---- Trash (NoteDocument.trash / availablePath) ----

    public static bool IsTrashed(string path) => path.StartsWith(TrashFolder + "/", StringComparison.Ordinal);

    /// <summary>The first free path at or after <paramref name="path"/>:
    /// <c>Note.md</c>, then <c>Note 2.md</c>, <c>Note 3.md</c>…</summary>
    public static string AvailablePath(string root, string path)
    {
        var slash = path.LastIndexOf('/');
        var directory = slash >= 0 ? path[..slash] : string.Empty;
        var name = path[(slash + 1)..];
        var dot = name.LastIndexOf('.');
        var (stem, extension) = dot > 0 ? (name[..dot], name[dot..]) : (name, string.Empty);
        for (var index = 1; index <= 10_000; index++)
        {
            var file = index == 1 ? name : $"{stem} {index}{extension}";
            var candidate = directory.Length == 0 ? file : $"{directory}/{file}";
            if (!File.Exists(Full(root, candidate)) && !Directory.Exists(Full(root, candidate)))
            {
                return candidate;
            }
        }
        throw new NoteOperationException("Could not find a free name for this note.");
    }

    /// <summary>Moves a note into the vault Trash, keeping its folder
    /// (<c>.trash/Work/Note.md</c>), or restores a trashed note to its
    /// original folder. Nothing is written into the note. Refuses when the
    /// file changed since <paramref name="expectedRevision"/>. Returns the
    /// new vault-relative path.</summary>
    public static string ToggleTrash(string root, string path, string expectedRevision)
    {
        var destination = AvailablePath(root, IsTrashed(path) ? path[(TrashFolder.Length + 1)..] : $"{TrashFolder}/{path}");
        var source = Full(root, path);
        var actual = Metadata.ContentRevision(VaultFiles.ReadText(source));
        if (actual != expectedRevision)
        {
            throw new EditException(EditErrorKind.Conflict, expected: expectedRevision, actual: actual);
        }
        var target = Full(root, destination);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(source, target, overwrite: false);
        return destination;
    }

    // ---- Pinned / archived (NativeBulkActions + NativeNoteProperties) ----

    /// <summary>
    /// Sets <c>zerus-pinned</c> or <c>zerus-archived</c> the way the Apple
    /// apps do: an existing line is replaced in place (keeping the key's
    /// spelling and any comment), a new one goes just before the closing
    /// <c>---</c>, and clearing writes <c>false</c> rather than removing the
    /// key. A flag that is absent stays absent when cleared. Returns the
    /// content unchanged when nothing needs writing.
    /// </summary>
    public static string SetFlag(string content, string key, bool enabled)
    {
        var bom = Frontmatter.BomPrefixLength(content);
        var logical = content[bom..];
        var newline = logical.StartsWith("---\r\n", StringComparison.Ordinal)
            || (!logical.StartsWith("---\n", StringComparison.Ordinal) && logical.Contains("\r\n", StringComparison.Ordinal))
            ? "\r\n"
            : "\n";
        var opening = "---" + newline;
        var line = $"{key}: {(enabled ? "true" : "false")}{newline}";
        if (!logical.StartsWith(opening, StringComparison.Ordinal))
        {
            return enabled ? content[..bom] + opening + line + "---" + newline + logical : content;
        }

        var lines = new List<(string Text, int Start, int Length)>();
        var offset = bom + opening.Length;
        int? closing = null;
        while (offset < content.Length)
        {
            var end = content.IndexOf('\n', offset);
            var length = end < 0 ? content.Length - offset : end + 1 - offset;
            var raw = content.Substring(offset, length).TrimEnd('\r', '\n');
            if (raw.Trim(' ', '\t') is "---" or "..." && !raw.StartsWith(' ') && !raw.StartsWith('\t'))
            {
                closing = offset;
                break;
            }
            lines.Add((raw, offset, length));
            offset += length;
        }
        if (closing is null)
        {
            throw new EditException(EditErrorKind.UnterminatedFrontmatter);
        }

        var matches = new List<int>();
        for (var index = 0; index < lines.Count; index++)
        {
            var match = KeyLine().Match(lines[index].Text);
            if (match.Success && match.Groups[1].Value.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(index);
            }
        }
        if (matches.Count > 1)
        {
            throw new NoteOperationException($"The note has duplicate {key} lines; edit them in a text editor first.");
        }
        if (matches.Count == 0)
        {
            return enabled ? content.Insert(closing.Value, line) : content;
        }

        var at = matches[0];
        var next = at + 1 < lines.Count ? lines[at + 1].Text : null;
        if (next is not null && (next.StartsWith(' ') || next.StartsWith('\t') || next.StartsWith("- ", StringComparison.Ordinal)))
        {
            throw new NoteOperationException($"This note has an unsupported {key} value.");
        }
        var existing = KeyLine().Match(lines[at].Text);
        var (scalar, comment) = StripComment(existing.Groups[2].Value);
        var current = Frontmatter.Unquote(scalar.Trim());
        if (current is not ("true" or "false" or ""))
        {
            throw new NoteOperationException($"This note has an unsupported {key} value.");
        }
        if ((current == "true") == enabled)
        {
            return content;
        }
        var replacement = $"{existing.Groups[1].Value}: {(enabled ? "true" : "false")}{comment}{newline}";
        return content.Remove(lines[at].Start, lines[at].Length).Insert(lines[at].Start, replacement);
    }

    [GeneratedRegex(@"^([A-Za-z0-9_][A-Za-z0-9_ .-]*?)[ \t]*:(?:[ \t]+(.*)|)$")]
    private static partial Regex KeyLine();

    /// <summary>Splits <c>value # comment</c>, ignoring '#' inside quotes.
    /// The comment keeps its leading whitespace.</summary>
    private static (string Scalar, string Comment) StripComment(string raw)
    {
        char? quote = null;
        for (var index = 0; index < raw.Length; index++)
        {
            var c = raw[index];
            if (quote is not null)
            {
                if (c == quote) quote = null;
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '#' && index > 0 && raw[index - 1] is ' ' or '\t')
            {
                var start = index;
                while (start > 0 && raw[start - 1] is ' ' or '\t') start--;
                return (raw[..start], raw[start..]);
            }
        }
        return (raw, string.Empty);
    }

    private static string Full(string root, string relative) =>
        Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
}
