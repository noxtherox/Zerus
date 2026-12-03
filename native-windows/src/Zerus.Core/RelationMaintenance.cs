using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Zerus.Core;

/// <summary>Port of <c>NativePropertyDefinition</c> (native-ios/Sources/NoteProperties.swift).</summary>
internal sealed record AppleDefinition(string Name, string Type, string Owner, bool Hidden, string? RelationTypeKey, bool RelationMultiple, string? RelationPairId, bool RelationInverseHidden)
{
    private static readonly HashSet<string> Types = ["text", "url", "number", "date", "checkbox", "list", "relation"];
    private static readonly string[] TextSettings = ["relationTypeKey", "relationPairId"];
    private static readonly string[] FlagSettings = ["relationMultiple", "relationHidden", "relationInverseHidden"];

    public string Id => Name.ToLowerInvariant();

    public bool IsRelation => Type == "relation";

    /// <summary><c>decoded(_:owner:)</c>. Swift also reads the numbers 0 and 1
    /// as booleans; this port refuses them with the same message instead.</summary>
    public static AppleDefinition Decoded(Dictionary<string, object?> raw, string owner)
    {
        if (raw.GetValueOrDefault("name") is not string name || raw.GetValueOrDefault("type") is not string type)
        {
            throw new NoteOperationException("A property definition is missing its name or type.");
        }
        if (type == "relation"
            && (TextSettings.Any(key => raw.TryGetValue(key, out var value) && value is not string)
                || FlagSettings.Any(key => raw.TryGetValue(key, out var value) && value is not bool)))
        {
            throw new NoteOperationException($"The {name} relation has unsupported settings and is preserved without changes.");
        }
        return new AppleDefinition(
            name,
            Types.Contains(type) ? type : "unsupported",
            owner,
            raw.GetValueOrDefault("relationHidden") as bool? ?? false,
            raw.GetValueOrDefault("relationTypeKey") as string,
            raw.GetValueOrDefault("relationMultiple") as bool? ?? false,
            raw.GetValueOrDefault("relationPairId") is string { Length: > 0 } pair ? pair : null,
            raw.GetValueOrDefault("relationInverseHidden") as bool? ?? false);
    }
}

/// <summary>
/// Folder property definitions (<c>NativeSchemaSnapshot</c>) and relation
/// values (<c>NativeRelationSnapshot</c>) as the Apple apps read them. The
/// schema is the parsed <c>.zerus/properties.json</c> object, or null when
/// the file does not exist.
/// </summary>
internal static class AppleSchema
{
    public static string Label(string owner) => owner.Length == 0 ? "Vault root" : owner;

    public static void ValidateOwner(string owner)
    {
        var segments = owner.Split('/');
        if (owner.Length > 0 && (segments.Length > 8 || segments.Any(part => part is "" or "." or ".." or ".zerus" or ".trash" || part.Contains('\\', StringComparison.Ordinal))))
        {
            throw new NoteOperationException("Choose a valid folder for this relation.");
        }
    }

    private static string[] Parts(string path)
    {
        var logical = path.StartsWith(".trash/", StringComparison.Ordinal) ? path[7..] : path;
        return logical.Split('/', StringSplitOptions.RemoveEmptyEntries).SkipLast(1).Take(8).ToArray();
    }

    /// <summary>The folder whose definitions apply to a note (Trash keeps the original folder).</summary>
    public static string Owner(AppleNote note) => string.Join('/', Parts(note.Path));

    /// <summary>Every folder from the top down to <paramref name="owner"/>, or the root alone.</summary>
    public static List<string> Chain(string owner)
    {
        var parts = owner.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? [string.Empty] : Enumerable.Range(1, parts.Length).Select(count => string.Join('/', parts.Take(count))).ToList();
    }

    /// <summary><c>NativePropertyDefinition.effective(path:data:)</c>: nearer
    /// folders override definitions with the same name.</summary>
    public static List<AppleDefinition> Effective(string notePath, Dictionary<string, object?>? schema)
    {
        var result = new List<AppleDefinition>();
        if (schema is null)
        {
            return result;
        }
        foreach (var owner in Chain(string.Join('/', Parts(notePath))))
        {
            if (!schema.TryGetValue(owner, out var raw))
            {
                continue;
            }
            var definitions = AppleJson.Objects(raw) ?? throw new NoteOperationException($"The property definitions for {Label(owner)} are invalid.");
            foreach (var definition in definitions)
            {
                var value = AppleDefinition.Decoded(definition, owner);
                var index = result.FindIndex(existing => existing.Id == value.Id);
                if (index >= 0) result[index] = value;
                else result.Add(value);
            }
        }
        return result;
    }

    public static List<AppleDefinition> Definitions(string owner, Dictionary<string, object?>? schema)
    {
        if (schema is null || !schema.TryGetValue(owner, out var raw))
        {
            return [];
        }
        var values = AppleJson.Objects(raw) ?? throw new NoteOperationException("This folder’s definitions use an unsupported format.");
        return values.Select(value => AppleDefinition.Decoded(value, owner)).ToList();
    }

    /// <summary><c>checkedEffective(notePath:)</c>: refuses duplicate names in any applicable folder.</summary>
    public static List<AppleDefinition> CheckedEffective(string notePath, Dictionary<string, object?>? schema)
    {
        foreach (var owner in Chain(string.Join('/', Parts(notePath))))
        {
            var values = Definitions(owner, schema);
            if (values.Select(value => value.Id).Distinct(StringComparer.Ordinal).Count() != values.Count)
            {
                throw new NoteOperationException($"{Label(owner)} has duplicate definitions. Resolve them before changing relations.");
            }
        }
        return Effective(notePath, schema);
    }

    /// <summary><c>NativeRelationSnapshot.values</c>: the non-blank references of a relation field.</summary>
    public static List<string> Values(AppleNote note, string name)
    {
        if (note.Frontmatter.Entry(name) is not { } entry)
        {
            return [];
        }
        return entry.Value switch
        {
            { Kind: AppleValueKind.Text } text => AppleText.TrimWhitespaceAndNewlines(text.Text).Length == 0 ? [] : [text.Text],
            { Kind: AppleValueKind.List } list => list.Items.Where(item => AppleText.TrimWhitespaceAndNewlines(item).Length > 0).ToList(),
            _ => throw new NoteOperationException($"{note.Path} has a complex or duplicate {name} value. It was left unchanged."),
        };
    }

    /// <summary><c>NativeRelationSnapshot.matches</c>: by stable id, or by title or path (Trash included).</summary>
    public static List<AppleNote> Matches(string reference, IEnumerable<AppleNote> notes)
    {
        if (AppleReference.FromWikilink("[[" + reference + "]]") is not { } link)
        {
            return [];
        }
        if (link.Target.StartsWith("zerus:", StringComparison.Ordinal))
        {
            var id = link.Target[6..];
            return notes.Where(note => note.StableId == id).ToList();
        }
        return notes.Where(note => AppleText.EqualsIgnoringCase(note.Title, link.Target)
            || AppleText.EqualsIgnoringCase(note.Path, link.Target)
            || AppleText.EqualsIgnoringCase(AppleText.DeletingPathExtension(note.Path), link.Target)).ToList();
    }

    public static bool Eligible(AppleNote note, AppleDefinition definition)
    {
        if (note.Trashed || note.Path.StartsWith(".zerus/", StringComparison.Ordinal))
        {
            return false;
        }
        if (definition.RelationTypeKey is not { Length: > 0 } key)
        {
            return true;
        }
        var owner = Owner(note);
        return owner == key || owner.StartsWith(key + "/", StringComparison.Ordinal);
    }
}

public static partial class NoteMoves
{
    private const string PropertiesFile = ".zerus/properties.json";

    /// <summary>The note's <c>zerus:&lt;id&gt;|Title</c> relation reference
    /// (<c>NativeRelationSnapshot.stableReference</c>).</summary>
    internal static (AppleNote Note, string Reference) RelationReference(AppleNote note, IReadOnlyCollection<AppleNote> notes, Func<string> newId)
    {
        var (updated, id) = StableReference(note, notes, newId);
        return (updated, "zerus:" + id + "|" + RelationLabelPattern().Replace(note.Title, " "));
    }

    [GeneratedRegex(@"[\[\]\r\n]")]
    private static partial Regex RelationLabelPattern();

    [GeneratedRegex("[^A-Za-z0-9_ .-]")]
    private static partial Regex InverseNamePattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpacesPattern();

    private static NoteOperationException Unwritable(string what, AppleJsonUnsupportedException reason) =>
        new($"This change would rewrite {what}, and Zerus on Windows can’t yet write it exactly as Zerus on Mac or iPhone would ({reason.Message}). {Elsewhere}");

    /// <summary>
    /// Port of <c>NativeRelationMaintenance.move</c>
    /// (native-ios/Sources/NativeRelationMaintenance.swift): before a note
    /// moves, relation values elsewhere that name it by title or path become
    /// stable <c>zerus:</c> references; its own relations are reconciled with
    /// their reciprocal fields; definitions it needs are copied to (or
    /// broadened for) its destination folder; and every affected pair is
    /// synchronized again afterwards. All of it happens in memory; the plan
    /// carries the resulting notes and <c>.zerus/properties.json</c>.
    /// </summary>
    private sealed class RelationMaintenance
    {
        private readonly string? _originalText;
        private readonly Dictionary<string, object?>? _original;
        private readonly Func<string> _newId;
        private readonly HashSet<string> _reads = new(StringComparer.Ordinal);

        public RelationMaintenance(string root, IEnumerable<AppleNote> notes, Func<string> newId)
        {
            Notes = notes.ToList();
            _newId = newId;
            var file = Full(root, PropertiesFile);
            if (File.Exists(file))
            {
                _originalText = VaultFiles.ReadText(file);
                object? parsed;
                try
                {
                    parsed = AppleJson.Parse(File.ReadAllBytes(file));
                }
                catch (JsonException)
                {
                    throw new NoteOperationException("The property definitions are not a valid JSON object.");
                }
                _original = parsed as Dictionary<string, object?> ?? throw new NoteOperationException("The property definitions are not a JSON object.");
                Tree = (Dictionary<string, object?>)AppleJson.Clone(_original)!;
                // The Apple apps validate the root definitions before any change.
                AppleSchema.Effective("note.md", Tree);
            }
        }

        public List<AppleNote> Notes { get; }

        public Dictionary<string, object?>? Tree { get; private set; }

        public List<string> Summaries { get; } = [];

        /// <summary>The <c>.zerus/properties.json</c> change, or null when the
        /// definitions are unchanged.</summary>
        public VaultFileChange? SchemaChange { get; private set; }

        private int IndexOf(string path) => Notes.FindIndex(note => note.Path == path);

        private AppleNote Find(string path) => Notes.Find(note => note.Path == path)!;

        public void Move(string source, string destination)
        {
            var destinationOwner = AppleText.Folder(destination);
            AppleSchema.ValidateOwner(destinationOwner);
            var sourceOwner = AppleSchema.Owner(Find(source));
            var incomingFields = new List<(string Path, string Name)>();
            // Upgrade incoming legacy path/title references before changing the path.
            foreach (var note in Notes.ToList())
            {
                if (note.Trashed || note.Path.StartsWith(".zerus/", StringComparison.Ordinal) || note.Path == source)
                {
                    continue;
                }
                List<AppleDefinition> definitions;
                try
                {
                    definitions = AppleSchema.CheckedEffective(note.Path, Tree);
                }
                catch (NoteOperationException)
                {
                    continue;
                }
                foreach (var definition in definitions.Where(definition => definition.IsRelation))
                {
                    List<string> references;
                    try
                    {
                        references = AppleSchema.Values(note, definition.Name);
                    }
                    catch (NoteOperationException)
                    {
                        continue;
                    }
                    var incoming = false;
                    var after = new List<string>();
                    foreach (var reference in references)
                    {
                        var matches = AppleSchema.Matches(reference, Notes);
                        if (!matches.Any(match => match.Path == source))
                        {
                            after.Add(reference);
                            continue;
                        }
                        if (matches.Count != 1)
                        {
                            throw new NoteOperationException($"{note.Path} has an ambiguous incoming relation to this note. Resolve its target before moving.");
                        }
                        incoming = true;
                        var moved = IndexOf(source);
                        var (updated, stable) = RelationReference(Notes[moved], Notes, _newId);
                        Notes[moved] = updated;
                        _reads.Add(source);
                        after.Add(stable);
                    }
                    if (incoming)
                    {
                        var index = IndexOf(note.Path);
                        var current = Notes[index];
                        var value = current.Frontmatter.Entry(definition.Name)?.Value?.Kind == AppleValueKind.List || after.Count > 1
                            ? AppleValue.FromList(after)
                            : AppleValue.FromText(after[0]);
                        Notes[index] = current.WithContent(current.Frontmatter.Setting(definition.Name, value));
                        _reads.Add(note.Path);
                        incomingFields.Add((note.Path, definition.Name));
                    }
                }
            }
            // A saved link or file note filed from .zerus/ has no folder definitions.
            var managed = source.StartsWith(".zerus/", StringComparison.Ordinal);
            var sourceDefinitions = managed ? [] : AppleSchema.CheckedEffective(source, Tree);
            foreach (var definition in sourceDefinitions.Where(definition => definition.IsRelation && Find(source).Frontmatter.Entry(definition.Name) is not null))
            {
                Reconcile(source, definition.Name);
            }
            sourceDefinitions = managed ? [] : AppleSchema.CheckedEffective(source, Tree);
            var destinationDefinitions = AppleSchema.CheckedEffective(destination, Tree);
            var restores = new List<(string Name, AppleValue? Value)>();
            foreach (var definition in sourceDefinitions.Where(definition => definition.IsRelation))
            {
                if (Find(source).Frontmatter.Entry(definition.Name) is not { } entry)
                {
                    continue;
                }
                if (destinationDefinitions.Find(target => target.Id == definition.Id) is { } target)
                {
                    if (!target.IsRelation || target.RelationPairId is null || target.RelationPairId != definition.RelationPairId)
                    {
                        restores.Add((definition.Name, entry.Value));
                        Reconcile(source, definition.Name, clearing: true);
                        Summaries.Add($"{definition.Name} uses the destination’s {target.Type} definition; previous paired links are removed and relation values are synchronized under the destination pair when applicable.");
                    }
                }
                else
                {
                    Add(Raw(definition), destinationOwner);
                    Summaries.Add($"Keep {definition.Name} as a relation on {AppleSchema.Label(destinationOwner)}.");
                }
            }
            var position = IndexOf(source);
            foreach (var (name, value) in restores)
            {
                Notes[position] = Notes[position].WithContent(Notes[position].Frontmatter.Setting(name, value));
            }
            Notes[position] = new AppleNote(destination, Notes[position].Content);
            _reads.Add(source);
            var carried = Notes[position];
            foreach (var definition in AppleSchema.CheckedEffective(destination, Tree).Where(definition => definition.IsRelation && carried.Frontmatter.Entry(definition.Name) is not null).ToList())
            {
                Reconcile(destination, definition.Name);
            }
            foreach (var (path, name) in incomingFields)
            {
                Reconcile(path, name);
            }
            var pairs = AppleSchema.CheckedEffective(destination, Tree)
                .Where(definition => definition.IsRelation && Find(destination).Frontmatter.Entry(definition.Name) is not null)
                .Select(definition => definition.RelationPairId).OfType<string>().ToHashSet(StringComparer.Ordinal);
            Broaden(pairs, [sourceOwner], destinationOwner);
            Finish();
        }

        private void Reconcile(string path, string name, bool clearing = false)
        {
            var view = new RelationView(Notes.ToList(), Tree, path, name);
            var (paths, unresolved) = view.Selection();
            var planner = new RelationPlanner(view, _newId);
            planner.Plan(
                clearing ? [] : paths,
                clearing ? [] : unresolved.ToHashSet(StringComparer.Ordinal),
                preserving: !clearing);
            foreach (var read in planner.Reads)
            {
                Notes[IndexOf(read)] = planner.Notes[read];
                _reads.Add(read);
            }
            if (Tree is not null || planner.Schemas.Count > 0)
            {
                Tree = planner.Schemas;
            }
        }

        private Dictionary<string, object?> Raw(AppleDefinition definition)
        {
            var owned = AppleJson.Objects(Tree?.GetValueOrDefault(definition.Owner)) ?? throw new NoteOperationException("This relation’s folder definition is unavailable.");
            var matches = owned.Where(raw => (raw.GetValueOrDefault("name") as string)?.ToLowerInvariant() == definition.Id).ToList();
            if (matches.Count != 1)
            {
                throw new NoteOperationException("This relation has duplicate definitions. Reload folder properties.");
            }
            return (Dictionary<string, object?>)AppleJson.Clone(matches[0])!;
        }

        private void Add(Dictionary<string, object?> raw, string owner)
        {
            AppleSchema.ValidateOwner(owner);
            Tree ??= new Dictionary<string, object?>(StringComparer.Ordinal);
            if (Tree.TryGetValue(owner, out var existing) && AppleJson.Objects(existing) is null)
            {
                throw new NoteOperationException($"{owner} has unsupported folder definitions.");
            }
            var owned = existing as List<object?> ?? [];
            owned.Add(raw);
            Tree[owner] = owned;
        }

        /// <summary>Widens a reciprocal relation's target folder so the moved
        /// note stays eligible for links it carries.</summary>
        private void Broaden(HashSet<string> pairs, HashSet<string> sourceOwners, string destinationOwner)
        {
            if (Tree is null)
            {
                return;
            }
            foreach (var owner in Tree.Keys.Order(StringComparer.Ordinal).ToList())
            {
                if (AppleJson.Objects(Tree[owner]) is not { } owned)
                {
                    continue;
                }
                foreach (var raw in owned)
                {
                    if (raw.GetValueOrDefault("type") as string != "relation" || raw.GetValueOrDefault("relationPairId") is not string pair || !pairs.Contains(pair)
                        || raw.GetValueOrDefault("relationTypeKey") is not string { Length: > 0 } key
                        || !sourceOwners.Any(owner => owner == key || owner.StartsWith(key + "/", StringComparison.Ordinal))
                        || destinationOwner == key || destinationOwner.StartsWith(key + "/", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    var common = string.Join('/', key.Split('/', StringSplitOptions.RemoveEmptyEntries)
                        .Zip(destinationOwner.Split('/', StringSplitOptions.RemoveEmptyEntries))
                        .TakeWhile(pair => pair.First == pair.Second).Select(pair => pair.First));
                    raw["relationTypeKey"] = common;
                    Summaries.Add($"{AppleSchema.Label(owner)} · {raw.GetValueOrDefault("name") as string ?? "Relation"} will accept {(common.Length == 0 ? "any folder" : common)} so these notes can be linked again.");
                }
            }
        }

        private void Finish()
        {
            var unchanged = _original is not null
                ? AppleJson.Same(Tree, _original)
                : Tree is null || Tree.Count == 0;
            if (unchanged)
            {
                return;
            }
            string after;
            try
            {
                after = AppleJson.Write(Tree, pretty: true);
            }
            catch (AppleJsonUnsupportedException error)
            {
                throw Unwritable("the folder property definitions", error);
            }
            SchemaChange = new VaultFileChange(PropertiesFile, _originalText, after);
            if (Summaries.Count == 0)
            {
                Summaries.Add("Folder definitions are updated to keep both directions synchronized.");
            }
        }
    }

    /// <summary>Port of <c>NativeRelationSnapshot</c>: one relation field of
    /// one note against a fixed set of notes and definitions.</summary>
    internal sealed class RelationView(List<AppleNote> notes, Dictionary<string, object?>? schema, string sourcePath, string name)
    {
        public List<AppleNote> Notes { get; } = notes;
        public Dictionary<string, object?>? Schema { get; } = schema;
        public string SourcePath { get; } = sourcePath;
        public string Name { get; } = name;
        public AppleNote? Source => Notes.Find(note => note.Path == SourcePath);

        public AppleDefinition Definition()
        {
            if (Source is not { Trashed: false } source || source.Path.StartsWith(".zerus/", StringComparison.Ordinal)
                || AppleSchema.Effective(SourcePath, Schema).Find(definition => definition.Name.Equals(Name, StringComparison.OrdinalIgnoreCase)) is not { IsRelation: true } definition
                || definition.Name.StartsWith("zerus-", StringComparison.OrdinalIgnoreCase))
            {
                throw new NoteOperationException("This relation changed or is unavailable. Reload note information.");
            }
            return definition;
        }

        public List<string> References() =>
            AppleSchema.Values(Source ?? throw new NoteOperationException("The source note is unavailable."), Name);

        public List<AppleNote> Matches(string reference) => AppleSchema.Matches(reference, Notes);

        public (HashSet<string> Paths, List<string> Unresolved) Selection()
        {
            var paths = new HashSet<string>(StringComparer.Ordinal);
            var unresolved = new List<string>();
            foreach (var reference in References())
            {
                var found = Matches(reference);
                if (found.Count == 1 && found[0].Path != SourcePath) paths.Add(found[0].Path);
                else if (!unresolved.Contains(reference)) unresolved.Add(reference);
            }
            return (paths, unresolved);
        }
    }

    /// <summary>Port of <c>NativeRelationPlanner</c>: rewrites one relation
    /// field and every reciprocal field it implies, creating or pairing
    /// inverse definitions as needed.</summary>
    internal sealed class RelationPlanner
    {
        private readonly RelationView _view;
        private readonly Func<string> _newId;

        public RelationPlanner(RelationView view, Func<string> newId)
        {
            _view = view;
            _newId = newId;
            Notes = view.Notes.ToDictionary(note => note.Path, StringComparer.Ordinal);
            Schemas = view.Schema is null ? new Dictionary<string, object?>(StringComparer.Ordinal) : (Dictionary<string, object?>)AppleJson.Clone(view.Schema)!;
        }

        public Dictionary<string, AppleNote> Notes { get; }
        public Dictionary<string, object?> Schemas { get; }
        public HashSet<string> Reads { get; } = new(StringComparer.Ordinal);

        private List<AppleDefinition> Definitions(string path)
        {
            foreach (var owner in AppleSchema.Chain(AppleSchema.Owner(Notes[path])))
            {
                if (AppleJson.Objects(Schemas.GetValueOrDefault(owner)) is not { } owned)
                {
                    continue;
                }
                var names = owned.Select(raw => (raw.GetValueOrDefault("name") as string)?.ToLowerInvariant()).OfType<string>().ToList();
                if (names.Distinct(StringComparer.Ordinal).Count() != names.Count)
                {
                    throw new NoteOperationException($"{AppleSchema.Label(owner)} has duplicate property definitions. Resolve them before changing relations.");
                }
            }
            return AppleSchema.Effective(path, Schemas);
        }

        private AppleDefinition Replace(AppleDefinition definition, params (string Key, object? Value)[] fields)
        {
            var owned = AppleJson.Objects(Schemas.GetValueOrDefault(definition.Owner)) ?? throw new NoteOperationException("The relation’s owner definition is unavailable.");
            var matches = owned.Where(raw => (raw.GetValueOrDefault("name") as string)?.ToLowerInvariant() == definition.Id).ToList();
            if (matches.Count != 1)
            {
                throw new NoteOperationException("This relation has duplicate definitions. Resolve them before changing its values.");
            }
            foreach (var (key, value) in fields)
            {
                matches[0][key] = value;
            }
            return AppleDefinition.Decoded(matches[0], definition.Owner);
        }

        private List<string> Values(string path, AppleDefinition definition)
        {
            if (!Notes.TryGetValue(path, out var note))
            {
                throw new NoteOperationException("A related note is unavailable.");
            }
            Reads.Add(path);
            return AppleSchema.Values(note, definition.Name);
        }

        private void Set(string path, AppleDefinition definition, List<string> references)
        {
            if (!Notes.TryGetValue(path, out var note))
            {
                throw new NoteOperationException("A related note is unavailable.");
            }
            if (!definition.RelationMultiple && references.Count > 1)
            {
                throw new NoteOperationException("This inverse needs multiple-note support to retain its existing links.");
            }
            Reads.Add(path);
            var value = references.Count == 0 ? null : definition.RelationMultiple ? AppleValue.FromList(references) : AppleValue.FromText(references[0]);
            Notes[path] = note.WithContent(note.Frontmatter.Setting(definition.Name, value));
        }

        private string StableReference(string path)
        {
            if (!Notes.TryGetValue(path, out var note))
            {
                throw new NoteOperationException("A related note is unavailable.");
            }
            var (updated, reference) = RelationReference(note, Notes.Values, _newId);
            Notes[path] = updated;
            Reads.Add(path);
            return reference;
        }

        private bool ReferencesSource(string reference)
        {
            var matches = _view.Matches(reference);
            if (!matches.Any(match => match.Path == _view.SourcePath))
            {
                return false;
            }
            if (matches.Count != 1)
            {
                throw new NoteOperationException("A legacy inverse link has an ambiguous title. Resolve it to a stable note link before changing this relation.");
            }
            return true;
        }

        private AppleDefinition? Reverse(string target, AppleDefinition source, bool create)
        {
            Reads.Add(target);
            var definitions = Definitions(target);
            var pair = source.RelationPairId!;
            var paired = definitions.Where(definition => definition.IsRelation && definition.RelationPairId == pair).ToList();
            if (paired.Count > 1)
            {
                throw new NoteOperationException($"{target} has more than one inverse for this relation. No files were changed.");
            }
            if (paired.Count == 1)
            {
                return paired[0];
            }
            var legacy = new List<AppleDefinition>();
            foreach (var definition in definitions.Where(definition => definition.IsRelation && definition.RelationPairId is null))
            {
                List<string> references;
                try
                {
                    references = Values(target, definition);
                }
                catch (NoteOperationException)
                {
                    continue;
                }
                if (references.Any(ReferencesSource))
                {
                    legacy.Add(definition);
                }
            }
            if (legacy.Count > 1)
            {
                throw new NoteOperationException($"{target} has several unpaired inverse fields. Resolve the intended pair before changing this relation.");
            }
            if (legacy.Count == 1)
            {
                return Replace(legacy[0], ("relationPairId", pair), ("relationHidden", source.RelationInverseHidden));
            }
            if (!create)
            {
                return null;
            }
            var sourceKey = AppleSchema.Owner(_view.Source!);
            var candidates = new List<AppleDefinition>();
            foreach (var definition in definitions.Where(definition => definition.IsRelation && (definition.RelationPairId is null || definition.RelationPairId == pair)))
            {
                var key = definition.RelationTypeKey ?? string.Empty;
                if (!(key.Length == 0 || sourceKey == key || sourceKey.StartsWith(key + "/", StringComparison.Ordinal)))
                {
                    continue;
                }
                List<string> existing;
                try
                {
                    existing = Values(target, definition);
                }
                catch (NoteOperationException)
                {
                    continue;
                }
                if (definition.RelationMultiple || existing.Count == 0)
                {
                    candidates.Add(definition);
                }
            }
            // The most specific target folder wins; ties keep definition order.
            var chosen = candidates.Select((definition, offset) => (definition, offset))
                .OrderByDescending(item => new StringInfo(item.definition.RelationTypeKey ?? string.Empty).LengthInTextElements)
                .ThenBy(item => item.offset)
                .Select(item => item.definition).FirstOrDefault();
            if (chosen is not null)
            {
                return Replace(chosen, ("relationPairId", pair), ("relationHidden", source.RelationInverseHidden));
            }
            var occupied = definitions.Select(definition => definition.Id)
                .Concat(Notes[target].Frontmatter.Entries.Select(entry => entry.Key.ToLowerInvariant()))
                .ToHashSet(StringComparer.Ordinal);
            var last = sourceKey.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "Related notes";
            var stem = SpacesPattern().Replace(InverseNamePattern().Replace(last, string.Empty), " ").Trim(' ', '.', '-');
            if (stem.Length == 0) stem = "Related notes";
            if (stem.Length > 60) stem = stem[..60];
            var name = stem;
            for (var suffix = 2; occupied.Contains(name.ToLowerInvariant()); suffix++)
            {
                var ending = " " + suffix.ToString(CultureInfo.InvariantCulture);
                name = stem[..Math.Min(stem.Length, 60 - ending.Length)] + ending;
            }
            var owner = AppleSchema.Owner(Notes[target]);
            if (Schemas.TryGetValue(owner, out var existingRaw) && AppleJson.Objects(existingRaw) is null)
            {
                throw new NoteOperationException("The related folder’s definitions use an unsupported format.");
            }
            var raw = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["name"] = name,
                ["type"] = "relation",
                ["relationMultiple"] = true,
                ["relationPairId"] = pair,
                ["relationHidden"] = source.RelationInverseHidden,
            };
            if (sourceKey.Length > 0)
            {
                raw["relationTypeKey"] = sourceKey;
            }
            var list = existingRaw as List<object?> ?? [];
            list.Add(raw);
            Schemas[owner] = list;
            return AppleDefinition.Decoded(raw, owner);
        }

        public void Plan(HashSet<string> selected, HashSet<string> retained, bool preserving)
        {
            var source = _view.SourcePath;
            var definition = _view.Definition();
            var initial = _view.Selection();
            var oldReferences = _view.References();
            if (selected.Count == 0 && retained.Count == 0 && oldReferences.Count == 0)
            {
                return;
            }
            if (!retained.All(initial.Unresolved.Contains))
            {
                throw new NoteOperationException("An unresolved relation changed. Reload it before saving.");
            }
            foreach (var path in selected)
            {
                if (!Notes.TryGetValue(path, out var target) || path == source || !(initial.Paths.Contains(path) || AppleSchema.Eligible(target, definition)))
                {
                    throw new NoteOperationException("Choose a note from this relation’s folder.");
                }
            }
            var preserves = preserving && selected.SetEquals(initial.Paths) && retained.SetEquals(initial.Unresolved);
            if (!definition.RelationMultiple && selected.Count + retained.Count > 1 && !preserves)
            {
                throw new NoteOperationException("This relation allows one note. Remove the other selections before saving.");
            }
            definition = Replace(definition, ("relationPairId", definition.RelationPairId ?? _newId()));
            var sourceReference = StableReference(source);
            var before = new HashSet<string>(StringComparer.Ordinal);
            var ordered = new List<string>();
            foreach (var reference in oldReferences)
            {
                var found = _view.Matches(reference);
                if (!retained.Contains(reference))
                {
                    before.UnionWith(found.Select(note => note.Path));
                }
                if (found.Count == 1 && selected.Contains(found[0].Path) && !ordered.Contains(found[0].Path))
                {
                    ordered.Add(found[0].Path);
                }
            }
            // Swift (title, path) tuple order: String comparison by NFC scalars.
            ordered.AddRange(selected.Except(ordered).OrderBy(path => Notes[path].Title, RecordJson.Swift).ThenBy(path => path, RecordJson.Swift).ToList());
            var after = ordered.Select(StableReference).ToList();
            after.AddRange(initial.Unresolved.Where(retained.Contains));
            foreach (var path in before.Except(selected).Order(RecordJson.Swift).Where(path => path != source).ToList())
            {
                if (Reverse(path, definition, create: false) is not { } inverse)
                {
                    continue;
                }
                var remaining = Values(path, inverse).Where(reference => !ReferencesSource(reference)).ToList();
                if (remaining.Count > 1 && !inverse.RelationMultiple)
                {
                    inverse = Replace(inverse, ("relationMultiple", true));
                }
                Set(path, inverse, remaining);
            }
            foreach (var path in ordered)
            {
                if (Reverse(path, definition, create: true) is not { } inverse)
                {
                    continue;
                }
                var references = new List<string>();
                var included = false;
                foreach (var reference in Values(path, inverse))
                {
                    if (!ReferencesSource(reference))
                    {
                        references.Add(reference);
                    }
                    else if (!included)
                    {
                        references.Add(sourceReference);
                        included = true;
                    }
                }
                if (!included)
                {
                    references.Add(sourceReference);
                }
                if (references.Count > 1 && !inverse.RelationMultiple)
                {
                    inverse = Replace(inverse, ("relationMultiple", true));
                }
                Set(path, inverse, references);
            }
            // A shared inverse may have promoted a same-folder single relation.
            if (Definitions(source).Find(current => current.Id == definition.Id) is { } current)
            {
                definition = current;
            }
            if (preserves && after.Count > 1)
            {
                definition = definition with { RelationMultiple = true };
            }
            Set(source, definition, after);
        }
    }

    /// <summary>Port of the task part of <c>prepareRename</c>: supporting-note
    /// links that name the note by path switch to its stable id.</summary>
    private static VaultFileChange? TaskLinks(string root, List<AppleNote> snapshot, string source, string id, out int count)
    {
        count = 0;
        var file = Full(root, ".zerus/tasks.json");
        if (!File.Exists(file))
        {
            return null;
        }
        const string unsupported = "The tasks file uses an unsupported format. Keep the file name or resolve its format before renaming.";
        object? value;
        try
        {
            value = AppleJson.Parse(File.ReadAllBytes(file));
        }
        catch (JsonException)
        {
            throw new NoteOperationException(unsupported);
        }
        var map = value as Dictionary<string, object?>;
        if ((map is not null && map.TryGetValue("tasks", out var tasks) ? tasks : value) is not List<object?> rows)
        {
            throw new NoteOperationException(unsupported);
        }
        foreach (var row in rows)
        {
            if (row is not Dictionary<string, object?> task || !task.TryGetValue("linkedNoteIds", out var raw))
            {
                continue;
            }
            if (raw is not List<object?> links || !links.All(link => link is string))
            {
                throw new NoteOperationException("A task has unsupported supporting-note links. Keep the file name or resolve those links first.");
            }
            for (var index = 0; index < links.Count; index++)
            {
                if ((string)links[index]! != source)
                {
                    continue;
                }
                if (snapshot.Count(note => !note.Trashed && (note.Path == source || note.StableId == source)) != 1)
                {
                    throw new NoteOperationException("A task’s supporting-note target is ambiguous. Resolve it before renaming the file.");
                }
                links[index] = id;
                count++;
            }
        }
        if (count == 0)
        {
            return null;
        }
        try
        {
            return new VaultFileChange(".zerus/tasks.json", VaultFiles.ReadText(file), AppleJson.Write(value, pretty: false));
        }
        catch (AppleJsonUnsupportedException error)
        {
            throw Unwritable("the tasks file", error);
        }
    }
}
