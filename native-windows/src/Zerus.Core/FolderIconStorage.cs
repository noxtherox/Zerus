using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Zerus.Core;

/// <summary>
/// <c>.zerus/type-icons.json</c> as read by the macOS app
/// (<c>MacFolderIconStorage.swift</c>, <c>MacFolderIconSnapshot</c>): a folder
/// path → <c>tabler:Name</c> or one emoji. Edits change only the folder's own
/// member, keeping every other byte (key order, spacing, unknown values)
/// exactly as it was; a new member is appended with the file's line ending
/// and Swift <c>JSONEncoder</c> string escaping (<c>/</c> becomes <c>\/</c>).
/// </summary>
public sealed partial class FolderIconSnapshot
{
    public const string FilePath = ".zerus/type-icons.json";
    private const string Unsupported = "The icon file has an unsupported format.";

    private sealed record Entry(string Key, int Start, int ValueStart, int ValueEnd, string? Text);

    private readonly byte[]? _original;
    private readonly byte[] _bytes;
    private readonly List<Entry> _entries = [];
    private readonly int _close;
    private readonly Dictionary<string, string> _icons = new(StringComparer.Ordinal);

    /// <summary>The file's bytes when read; null when it did not exist.</summary>
    public byte[]? Bytes => _original;

    /// <summary>Folder → icon value (string members only; the last duplicate wins).</summary>
    public IReadOnlyDictionary<string, string> Icons => _icons;

    public string? Icon(string folder) => _icons.GetValueOrDefault(folder);

    /// <summary>Whether the file has a member for <paramref name="folder"/>,
    /// whatever its value (<c>document.entries.contains</c>).</summary>
    public bool HasEntry(string folder) => _entries.Exists(entry => entry.Key == folder);

    /// <summary>Parses <paramref name="original"/> (null: no file yet).</summary>
    /// <exception cref="NoteOperationException">Not a JSON object this editor can keep intact.</exception>
    public FolderIconSnapshot(byte[]? original)
    {
        _original = original;
        var data = original ?? "{}"u8.ToArray();
        var bom = data.AsSpan().StartsWith((byte[])[0xEF, 0xBB, 0xBF]) ? 3 : 0;
        try
        {
            using var document = JsonDocument.Parse(data.AsMemory(bom));
            if (document.RootElement.ValueKind != JsonValueKind.Object) throw new NoteOperationException(Unsupported);
        }
        catch (JsonException)
        {
            throw new NoteOperationException(Unsupported);
        }
        var raw = data;
        var index = bom;
        void Whitespace()
        {
            while (index < raw.Length && raw[index] is 9 or 10 or 13 or 32) index++;
        }
        int StringEnd(int start)
        {
            var end = start + 1;
            while (end < raw.Length)
            {
                if (raw[end] == 34) return end + 1;
                end += raw[end] == 92 ? 2 : 1;
            }
            throw new NoteOperationException(Unsupported);
        }
        Whitespace();
        if (index >= raw.Length || raw[index] != 123) throw new NoteOperationException(Unsupported);
        index++;
        Whitespace();
        while (index < raw.Length && raw[index] != 125)
        {
            var start = index;
            var keyEnd = StringEnd(index);
            var key = DecodeString(raw, index, keyEnd);
            index = keyEnd;
            Whitespace();
            if (index >= raw.Length || raw[index] != 58) throw new NoteOperationException(Unsupported);
            index++;
            Whitespace();
            var valueStart = index;
            if (index >= raw.Length) throw new NoteOperationException(Unsupported);
            string? text = null;
            if (raw[index] == 34)
            {
                index = StringEnd(index);
                text = DecodeString(raw, valueStart, index);
            }
            else if (raw[index] is 123 or 91)
            {
                var depth = 0;
                do
                {
                    if (index >= raw.Length) throw new NoteOperationException(Unsupported);
                    if (raw[index] == 34)
                    {
                        index = StringEnd(index);
                        continue;
                    }
                    if (raw[index] is 123 or 91) depth++;
                    else if (raw[index] is 125 or 93) depth--;
                    index++;
                }
                while (depth > 0);
            }
            else
            {
                while (index < raw.Length && raw[index] is not (9 or 10 or 13 or 32 or 44 or 125)) index++;
            }
            _entries.Add(new Entry(key, start, valueStart, index, text));
            Whitespace();
            if (index >= raw.Length) throw new NoteOperationException(Unsupported);
            if (raw[index] == 44)
            {
                index++;
                Whitespace();
            }
            else if (raw[index] != 125)
            {
                throw new NoteOperationException(Unsupported);
            }
        }
        _bytes = data;
        _close = index;
        foreach (var entry in _entries)
        {
            if (entry.Text is { } value) _icons[entry.Key] = value;
        }
    }

    private static string DecodeString(byte[] raw, int start, int end)
    {
        var reader = new Utf8JsonReader(raw.AsSpan(start, end - start));
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.String) throw new NoteOperationException(Unsupported);
            return reader.GetString() ?? throw new NoteOperationException(Unsupported);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw new NoteOperationException(Unsupported);
        }
    }

    /// <summary>Reads the vault's icon file (null bytes when it is missing).</summary>
    public static FolderIconSnapshot Read(string root)
    {
        var path = Path.Combine(root, ".zerus", "type-icons.json");
        return new FolderIconSnapshot(File.Exists(path) ? File.ReadAllBytes(path) : null);
    }

    /// <summary>The file after giving <paramref name="folder"/> the icon
    /// <paramref name="value"/> (null removes it). Returns the original bytes
    /// (possibly null) when nothing changes.</summary>
    public byte[]? Setting(string folder, string? value)
    {
        var matches = _entries.Select((entry, index) => (entry, index)).Where(pair => pair.entry.Key == folder).ToList();
        if (matches.Count > 1)
        {
            throw new NoteOperationException("This folder’s icon key is duplicated. Its original file is preserved.");
        }
        var output = new List<byte>(_bytes);
        if (matches.Count == 1)
        {
            var (entry, index) = matches[0];
            if (entry.Text is not { } previous)
            {
                throw new NoteOperationException("This folder’s icon uses an unsupported format. Its original value is preserved.");
            }
            if (value is not null)
            {
                if (previous == value) return _original;
                output.RemoveRange(entry.ValueStart, entry.ValueEnd - entry.ValueStart);
                output.InsertRange(entry.ValueStart, Encoding.UTF8.GetBytes(RecordJson.String(value)));
            }
            else
            {
                int from, to;
                if (index + 1 < _entries.Count) (from, to) = (entry.Start, _entries[index + 1].Start);
                else if (index > 0) (from, to) = (_entries[index - 1].ValueEnd, entry.ValueEnd);
                else (from, to) = (entry.Start, entry.ValueEnd);
                output.RemoveRange(from, to - from);
            }
        }
        else if (value is not null)
        {
            var newline = Array.IndexOf(_bytes, (byte)10);
            var ending = newline > 0 && _bytes[newline - 1] == 13 ? "\r\n" : "\n";
            var member = RecordJson.String(folder) + ": " + RecordJson.String(value);
            var insertion = _entries.Count == 0 ? member : "," + ending + "  " + member;
            var position = _entries.Count > 0 ? _entries[^1].ValueEnd : _close;
            output.InsertRange(position, Encoding.UTF8.GetBytes(insertion));
        }
        else
        {
            return _original;
        }
        return [.. output];
    }

    /// <summary>Whether <paramref name="value"/> is a value the Mac accepts:
    /// <c>tabler:</c> plus a catalogue name, or exactly one emoji.</summary>
    public static bool IsValidValue(string value)
    {
        if (Encoding.UTF8.GetByteCount(value) > 128) return false;
        var tabler = value.StartsWith("tabler:", StringComparison.Ordinal) && TablerName().IsMatch(value[7..]);
        var emoji = new StringInfo(value).LengthInTextElements == 1 && value.Any(c => c > 127);
        return tabler || emoji;
    }

    /// <summary>
    /// <c>macSetFolderIcon</c>: writes the change through the vault journal,
    /// refusing when the file changed since <see cref="Read"/>, the folder is
    /// gone, or the value is not an icon or one emoji.
    /// </summary>
    public static void Set(string root, FolderIconSnapshot snapshot, string folder, string? value)
    {
        AppleSchema.ValidateOwner(folder);
        if (folder.Length == 0 || !Directory.Exists(Path.Combine(root, folder.Replace('/', Path.DirectorySeparatorChar))))
        {
            throw new NoteOperationException("This folder is no longer available.");
        }
        if (value is not null && !IsValidValue(value))
        {
            throw new NoteOperationException("Choose an icon or enter one emoji.");
        }
        var after = snapshot.Setting(folder, value);
        if (VaultTransaction.Same(snapshot.Bytes, after)) return;
        VaultTransaction.Apply(root, [new FileChange(FilePath, snapshot.Bytes, after)]);
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9]*$")]
    private static partial Regex TablerName();
}

/// <summary>
/// Automatic icons for newly created folders, as the Mac suggests them after
/// New folder and reviewed note moves (<c>MacWorkspace.suggestingFolderIcons</c>,
/// <c>MacFolderIconCatalog.suggestion</c>, <c>VaultFiles.macSuggestFolderIcons</c>).
/// Every new level of a destination whose name matches a catalogue keyword
/// gets <c>tabler:Name</c>; folders that already have a member (any value)
/// keep it. The change is one journaled write of <c>.zerus/type-icons.json</c>.
/// </summary>
public static partial class FolderIconSuggestions
{
    /// <summary>The <c>keywords</c> map of the bundled <c>catalog.json</c>
    /// (version 1 with uniquely named icons, as <c>MacFolderIconCatalog.load</c> checks).</summary>
    /// <exception cref="NoteOperationException">The catalogue is missing or unsupported.</exception>
    public static IReadOnlyDictionary<string, string> LoadKeywords(string catalogPath)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(catalogPath));
            var root = json.RootElement;
            var names = root.GetProperty("icons").EnumerateArray().Select(icon => icon.GetProperty("name").GetString()).ToList();
            if (root.GetProperty("version").GetInt32() != 1 || names.Count == 0 || names.Distinct(StringComparer.Ordinal).Count() != names.Count)
            {
                throw new NoteOperationException("The offline icon catalog has an unsupported format.");
            }
            var keywords = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in root.GetProperty("keywords").EnumerateObject())
            {
                keywords[pair.Name] = pair.Value.GetString() ?? throw new NoteOperationException("The offline icon catalog has an unsupported format.");
            }
            return keywords;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new NoteOperationException("The offline icon catalog is missing. Reinstall the app to restore it.");
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new NoteOperationException("The offline icon catalog has an unsupported format.");
        }
    }

    /// <summary><c>MacFolderIconCatalog.suggestion</c>: the icon for the first
    /// word of <paramref name="name"/> (ASCII letters and digits, lowercased),
    /// or one of its simple singulars, that is a catalogue keyword.</summary>
    public static string? Suggestion(string name, IReadOnlyDictionary<string, string> keywords)
    {
        var words = NonWord().Split(name.ToLowerInvariant()).Where(word => word.Length > 0);
        static IEnumerable<string> Singulars(string word)
        {
            if (word.Length > 3 && word.EndsWith("ies", StringComparison.Ordinal)) return [word[..^3] + "y", word[..^1]];
            if (word.Length > 3 && word.EndsWith("es", StringComparison.Ordinal)) return [word[..^1], word[..^2]];
            if (word.Length > 2 && word.EndsWith('s')) return [word[..^1]];
            return [];
        }
        foreach (var word in words.SelectMany(word => Singulars(word).Prepend(word)))
        {
            if (keywords.TryGetValue(word, out var icon)) return "tabler:" + icon;
        }
        return null;
    }

    /// <summary><c>suggestingFolderIcons</c>: each level of each destination
    /// folder that was not in <paramref name="previousFolders"/>, once, with
    /// its suggested icon.</summary>
    public static List<(string Folder, string Icon)> Plan(IEnumerable<string> destinations, IEnumerable<string> previousFolders, IReadOnlyDictionary<string, string> keywords)
    {
        var previous = previousFolders.ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var suggestions = new List<(string, string)>();
        foreach (var destination in destinations)
        {
            var parts = destination.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (var depth = 1; depth <= parts.Length; depth++)
            {
                var path = string.Join('/', parts.Take(depth));
                if (previous.Contains(path) || !seen.Add(path) || Suggestion(parts[depth - 1], keywords) is not { } icon) continue;
                suggestions.Add((path, icon));
            }
        }
        return suggestions;
    }

    /// <summary>The scan's folder list (<c>VaultSnapshot.folders</c>): every
    /// folder outside hidden folders and <c>assets</c>; links are skipped.</summary>
    public static List<string> Folders(string root)
    {
        var folders = new List<string>();
        void Visit(DirectoryInfo directory, string relative)
        {
            foreach (var child in directory.EnumerateDirectories())
            {
                if (child.Name.StartsWith('.') || (child.Attributes.HasFlag(FileAttributes.ReparsePoint) && child.LinkTarget is not null)) continue;
                var path = relative.Length == 0 ? child.Name : relative + "/" + child.Name;
                if (path != "assets" && !path.StartsWith("assets/", StringComparison.Ordinal)) folders.Add(path);
                Visit(child, path);
            }
        }
        Visit(new DirectoryInfo(root), string.Empty);
        folders.Sort(StringComparer.Ordinal);
        return folders;
    }

    /// <summary><c>macSuggestFolderIcons</c>: writes the suggestions for
    /// folders that are new since <paramref name="previousFolders"/>, still
    /// exist and have no member yet, in one journaled transaction.</summary>
    public static void Apply(string root, IEnumerable<(string Folder, string Icon)> suggestions, IEnumerable<string> previousFolders)
    {
        var existing = previousFolders.ToHashSet(StringComparer.Ordinal);
        var available = Folders(root).ToHashSet(StringComparer.Ordinal);
        var original = FolderIconSnapshot.Read(root);
        var after = original.Bytes;
        foreach (var (folder, icon) in suggestions)
        {
            if (existing.Contains(folder) || !available.Contains(folder)) continue;
            AppleSchema.ValidateOwner(folder);
            var document = new FolderIconSnapshot(after);
            // An existing value of any kind is an override, never replaced.
            if (document.HasEntry(folder)) continue;
            after = document.Setting(folder, icon);
        }
        if (!VaultTransaction.Same(original.Bytes, after))
        {
            VaultTransaction.Apply(root, [new FileChange(FolderIconSnapshot.FilePath, original.Bytes, after)]);
        }
    }

    /// <summary>
    /// Plans and applies the suggestions after the primary change already
    /// succeeded; returns the Mac's warning when they could not be saved.
    /// </summary>
    public static string? Suggest(string root, IEnumerable<string> destinations, IReadOnlyCollection<string> previousFolders, IReadOnlyDictionary<string, string> keywords)
    {
        var suggestions = Plan(destinations, previousFolders, keywords);
        if (suggestions.Count == 0) return null;
        try
        {
            Apply(root, suggestions, previousFolders);
            return null;
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException or VaultException)
        {
            return "Files were saved, but suggested folder icons could not be saved. " + error.Message;
        }
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonWord();
}
