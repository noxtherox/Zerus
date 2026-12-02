namespace Zerus.Core.Properties;

/// <summary>
/// Settings › Maintenance › Repair relations (MacRelationRepair.swift and
/// <c>NativeRelationMaintenance.repair</c> in
/// native-ios/Sources/NativeRelationMaintenance.swift): relation values left
/// behind in a folder without a definition (after a note moved, for example)
/// get the definition back when every definition with that name agrees, and
/// their pairs are synchronized. Anything ambiguous is listed as an issue and
/// left unchanged. Apply the review with <see cref="SchemaMaintenance.Apply(SchemaReview)"/>.
/// </summary>
public static class RelationRepair
{
    private static readonly HashSet<string> KnownKeys = new(StringComparer.Ordinal)
    {
        "name", "type", "relationTypeKey", "relationMultiple", "relationPairId", "relationHidden", "relationInverseHidden",
    };

    public static SchemaReview Prepare(SchemaSnapshot snapshot) => Prepare(snapshot, SchemaMaintenance.NewId);

    internal static SchemaReview Prepare(SchemaSnapshot snapshot, Func<string> newId)
    {
        var work = new RelationWorkspace(snapshot, newId);
        var summaries = new List<string>();
        var templates = new Dictionary<string, List<(AppleDefinition Definition, Dictionary<string, object?> Raw)>>(StringComparer.Ordinal);
        var invalidNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (owner, value) in work.Object())
        {
            if (AppleJson.Objects(value) is not { } owned) continue;
            foreach (var raw in owned)
            {
                AppleDefinition definition;
                try
                {
                    definition = AppleDefinition.Decoded(raw, owner);
                }
                catch (NoteOperationException)
                {
                    if (raw.GetValueOrDefault("name") is string name) invalidNames.Add(name.ToLowerInvariant());
                    continue;
                }
                if (!templates.TryGetValue(definition.Id, out var list)) templates[definition.Id] = list = [];
                list.Add((definition, raw));
            }
        }
        var candidates = new List<(string Path, string Name, string Owner)>();
        foreach (var note in work.Notes.Where(note => !note.Trashed && !note.Path.StartsWith(".zerus/", StringComparison.Ordinal)))
        {
            List<AppleDefinition> definitions;
            try
            {
                definitions = work.CheckedEffective(note.Path);
            }
            catch (NoteOperationException)
            {
                continue;
            }
            foreach (var entry in note.Frontmatter.Entries)
            {
                var id = entry.Key.ToLowerInvariant();
                if (!id.StartsWith("zerus-", StringComparison.Ordinal) && !definitions.Any(item => item.Id == id)
                    && templates.TryGetValue(id, out var found) && found.Any(item => item.Definition.IsRelation))
                {
                    candidates.Add((note.Path, entry.Key, AppleSchema.Owner(note)));
                }
            }
        }
        var issues = new List<RelationRepairIssue>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var ordered = candidates
            .OrderBy(item => item.Owner.Split('/', StringSplitOptions.RemoveEmptyEntries).Length)
            .ThenBy(item => item.Owner, StringComparer.Ordinal)
            .ThenBy(item => item.Name, StringComparer.Ordinal);
        foreach (var candidate in ordered)
        {
            var id = candidate.Name.ToLowerInvariant();
            if (!visited.Add(candidate.Owner + "\n" + id)) continue;
            if (work.CheckedEffective(candidate.Path).Any(item => item.Id == id)) continue;
            var choices = (templates.GetValueOrDefault(id) ?? []).OrderBy(item => item.Definition.Owner, StringComparer.Ordinal).ToList();
            if (invalidNames.Contains(id) || choices.Count == 0 || !choices.All(item => Agrees(item, choices[0])))
            {
                issues.Add(new RelationRepairIssue(candidate.Path, candidate.Name, "Definitions with this name disagree about the relation or its pair. Choose the intended relation in Folder properties."));
                continue;
            }
            var savedNotes = work.Notes.ToList();
            var savedSchema = work.Schema is null ? null : SchemaJson.Clone(work.Schema);
            var savedReads = work.Reads.ToList();
            var savedSummaries = summaries.Count;
            try
            {
                var raw = (Dictionary<string, object?>)AppleJson.Clone(choices[0].Raw)!;
                raw["name"] = candidate.Name;
                Add(work, raw, candidate.Owner);
                var targets = new List<string>();
                var populated = false;
                foreach (var note in work.Notes.Where(note => !note.Trashed && !note.Path.StartsWith(".zerus/", StringComparison.Ordinal)).ToList())
                {
                    var owner = AppleSchema.Owner(note);
                    if (!(candidate.Owner.Length == 0 ? owner.Length == 0 : owner == candidate.Owner || owner.StartsWith(candidate.Owner + "/", StringComparison.Ordinal))) continue;
                    if (work.CheckedEffective(note.Path).Find(item => item.Id == id) is not { } definition || definition.Owner != candidate.Owner) continue;
                    work.Reads.Add(note.Path);
                    if (note.Frontmatter.Entry(candidate.Name) is null) continue;
                    var resolver = new NoteMoves.RelationView(work.Notes.ToList(), work.Schema, note.Path, candidate.Name);
                    var values = resolver.References();
                    if (values.Count > 0) populated = true;
                    foreach (var reference in values)
                    {
                        var matches = resolver.Matches(reference);
                        if (matches.Count != 1 || matches[0].Path == note.Path || !AppleSchema.Eligible(matches[0], definition))
                        {
                            throw new NoteOperationException($"A value in {note.Path} is missing, ambiguous or outside the target folder. It was left unchanged.");
                        }
                    }
                    targets.Add(note.Path);
                }
                if (!populated)
                {
                    throw new NoteOperationException("No populated relation could be inferred from this folder’s values.");
                }
                foreach (var path in targets) work.Reconcile(path, candidate.Name, clearing: false);
                var pairs = AppleSchema.Definitions(candidate.Owner, work.Schema).Where(item => item.Id == id).Select(item => item.RelationPairId).OfType<string>().ToHashSet(StringComparer.Ordinal);
                Broaden(work, summaries, pairs, choices.Select(item => item.Definition.Owner).ToHashSet(StringComparer.Ordinal), candidate.Owner);
                summaries.Add($"Restore {candidate.Name} on {AppleSchema.Label(candidate.Owner)} and synchronize its paired links.");
            }
            catch (NoteOperationException error)
            {
                work.Notes.Clear();
                work.Notes.AddRange(savedNotes);
                work.Schema = savedSchema;
                work.Reads.Clear();
                work.Reads.UnionWith(savedReads);
                summaries.RemoveRange(savedSummaries, summaries.Count - savedSummaries);
                issues.Add(new RelationRepairIssue(candidate.Path, candidate.Name, error.Message));
            }
        }
        // finish(): unchanged definitions keep their original bytes.
        var after = SchemaJson.Result(snapshot.Text, work.Schema, dropEmptyWhenAbsent: true);
        var changes = work.NoteChanges();
        changes.Add(new VaultFileChange(SchemaJson.Path, snapshot.Text, after));
        if (after != snapshot.Text && summaries.Count == 0)
        {
            summaries.Add("Folder definitions are updated to keep both directions synchronized.");
        }
        return new SchemaReview(snapshot, changes, summaries, issues);
    }

    private static bool Agrees((AppleDefinition Definition, Dictionary<string, object?> Raw) item, (AppleDefinition Definition, Dictionary<string, object?> Raw) first) =>
        item.Definition.IsRelation
        && (item.Definition.RelationTypeKey ?? string.Empty) == (first.Definition.RelationTypeKey ?? string.Empty)
        && item.Definition.RelationMultiple == first.Definition.RelationMultiple
        && item.Definition.RelationPairId == first.Definition.RelationPairId
        && item.Definition.Hidden == first.Definition.Hidden
        && item.Definition.RelationInverseHidden == first.Definition.RelationInverseHidden
        && AppleJson.Same(OtherSettings(item.Raw), OtherSettings(first.Raw));

    private static Dictionary<string, object?> OtherSettings(Dictionary<string, object?> raw) =>
        raw.Where(pair => !KnownKeys.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

    /// <summary><c>add(_:owner:)</c>.</summary>
    private static void Add(RelationWorkspace work, Dictionary<string, object?> raw, string owner)
    {
        AppleSchema.ValidateOwner(owner);
        var schema = work.Object();
        if (schema.TryGetValue(owner, out var existing) && AppleJson.Objects(existing) is null)
        {
            throw new NoteOperationException($"{owner} has unsupported folder definitions.");
        }
        var owned = AppleJson.Objects(existing) ?? [];
        owned.Add(raw);
        schema[owner] = SchemaJson.Array(owned);
        work.Store(schema);
    }

    /// <summary><c>broaden(pairs:sourceOwners:destinationOwner:)</c>: widens a
    /// paired relation's target folder so the restored notes stay eligible.</summary>
    private static void Broaden(RelationWorkspace work, List<string> summaries, HashSet<string> pairs, HashSet<string> sourceOwners, string destinationOwner)
    {
        var schema = work.Object();
        foreach (var owner in schema.Keys.Order(StringComparer.Ordinal).ToList())
        {
            if (AppleJson.Objects(schema[owner]) is not { } owned) continue;
            foreach (var raw in owned)
            {
                if (raw.GetValueOrDefault("type") as string != "relation" || raw.GetValueOrDefault("relationPairId") is not string pair || !pairs.Contains(pair)
                    || raw.GetValueOrDefault("relationTypeKey") is not string { Length: > 0 } key
                    || !sourceOwners.Any(source => source == key || source.StartsWith(key + "/", StringComparison.Ordinal))
                    || destinationOwner == key || destinationOwner.StartsWith(key + "/", StringComparison.Ordinal))
                {
                    continue;
                }
                var common = string.Join('/', key.Split('/', StringSplitOptions.RemoveEmptyEntries)
                    .Zip(destinationOwner.Split('/', StringSplitOptions.RemoveEmptyEntries))
                    .TakeWhile(parts => parts.First == parts.Second).Select(parts => parts.First));
                raw["relationTypeKey"] = common;
                summaries.Add($"{AppleSchema.Label(owner)} · {raw.GetValueOrDefault("name") as string ?? "Relation"} will accept {(common.Length == 0 ? "any folder" : common)} so these notes can be linked again.");
            }
            schema[owner] = SchemaJson.Array(owned);
        }
        work.Store(schema);
    }
}
