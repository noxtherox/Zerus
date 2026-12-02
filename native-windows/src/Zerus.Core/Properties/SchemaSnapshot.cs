namespace Zerus.Core.Properties;

/// <summary>
/// The folder property definitions and notes a reviewed change is planned
/// against (<c>NativeSchemaSnapshot</c> + <c>NativeRelationDefinitionSnapshot</c>,
/// native-ios/Sources/PropertySchema.swift and NativeRelationDefinitions.swift).
/// Nothing here writes; <see cref="SchemaMaintenance.Apply"/> checks every
/// reviewed file again before replacing it.
/// </summary>
public sealed class SchemaSnapshot
{
    private SchemaSnapshot(string root, string? text, List<AppleNote> notes)
    {
        Root = root;
        Text = text;
        Notes = notes;
        Object = SchemaJson.Parse(text);
        // Validate the JSON container before exposing edit actions.
        AppleSchema.Effective("note.md", Object);
    }

    public string Root { get; }

    /// <summary>The exact <c>.zerus/properties.json</c> text, or null when it does not exist.</summary>
    public string? Text { get; }

    internal Dictionary<string, object?>? Object { get; }

    internal List<AppleNote> Notes { get; }

    /// <summary>Reads the schema and every note the Apple apps would scan
    /// (Trash, saved links and file notes included).</summary>
    public static SchemaSnapshot Load(string root, IReadOnlyList<ScannedNote> scanned)
    {
        var file = Full(root, SchemaJson.Path);
        var text = File.Exists(file) ? VaultFiles.ReadText(file) : null;
        return new SchemaSnapshot(root, text, NoteMoves.Snapshot(root, scanned));
    }

    /// <summary>Scans the vault, then <see cref="Load(string, IReadOnlyList{ScannedNote})"/>.</summary>
    public static SchemaSnapshot Load(string root) => Load(root, Vault.Scan(root, (_, _) => { }));

    internal static SchemaSnapshot From(string root, string? text, List<AppleNote> notes) => new(root, text, notes);

    internal static string Full(string root, string relative) => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Folders with a definition list, sorted (<c>owners</c>).</summary>
    public IReadOnlyList<string> Owners => OwnersOf(Object);

    internal static List<string> OwnersOf(Dictionary<string, object?>? schema) =>
        schema is null ? [] : schema.Keys.Where(key => AppleJson.Objects(schema[key]) is not null).Order(StringComparer.Ordinal).ToList();

    /// <summary>The definitions a folder itself declares, in file order.</summary>
    public List<FolderProperty> Definitions(string owner) => DefinitionsOf(Object, owner);

    internal static List<FolderProperty> DefinitionsOf(Dictionary<string, object?>? schema, string owner)
    {
        if (schema is null || !schema.TryGetValue(owner, out var raw))
        {
            return [];
        }
        var values = AppleJson.Objects(raw) ?? throw new NoteOperationException("This folder’s definitions use an unsupported format.");
        return values.Select(value => FolderProperty.Decode(value, owner)).ToList();
    }

    /// <summary>Definitions that apply to a note: its folder chain from the
    /// root down, nearer folders overriding names (<c>effective(notePath:)</c>).</summary>
    public List<FolderProperty> Effective(string notePath) => EffectiveOf(Object, notePath);

    internal static List<FolderProperty> EffectiveOf(Dictionary<string, object?>? schema, string notePath)
    {
        var result = new List<FolderProperty>();
        if (schema is null)
        {
            return result;
        }
        var logical = notePath.StartsWith(".trash/", StringComparison.Ordinal) ? notePath[7..] : notePath;
        var owner = string.Join('/', logical.Split('/', StringSplitOptions.RemoveEmptyEntries).SkipLast(1).Take(8));
        foreach (var folder in AppleSchema.Chain(owner))
        {
            if (!schema.TryGetValue(folder, out var raw))
            {
                continue;
            }
            var definitions = AppleJson.Objects(raw) ?? throw new NoteOperationException($"The property definitions for {AppleSchema.Label(folder)} are invalid.");
            foreach (var definition in definitions)
            {
                var value = FolderProperty.Decode(definition, folder);
                var index = result.FindIndex(existing => existing.Id == value.Id);
                if (index >= 0) result[index] = value;
                else result.Add(value);
            }
        }
        return result;
    }

    /// <summary>Notes in this snapshot (path, title), live notes only.</summary>
    public IReadOnlyList<(string Path, string Title)> LiveNotes =>
        Notes.Where(note => !note.Trashed && !note.Path.StartsWith(".zerus/", StringComparison.Ordinal)).Select(note => (note.Path, note.Title)).ToList();
}
