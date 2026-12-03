using Zerus.Core.Properties;

namespace Zerus.Core.Bulk;

/// <summary><c>NativeBulkIssue</c>.</summary>
public sealed record BulkIssue(string Path, string Reason);

/// <summary>A reviewed bulk change (<c>NativeBulkPlan</c>): every file with
/// its exact bytes before and after. Nothing is written until
/// <see cref="BulkActions.Apply"/>.</summary>
public sealed class BulkPlan
{
    internal BulkPlan(BulkSnapshot snapshot, string label, List<FileChange> changes, List<BulkIssue> issues, Dictionary<string, List<string>> changedFields)
    {
        Snapshot = snapshot;
        Label = label;
        Changes = changes;
        Issues = issues;
        ChangedFields = changedFields;
    }

    public BulkSnapshot Snapshot { get; }
    public string Label { get; }
    internal List<FileChange> Changes { get; }
    public IReadOnlyList<BulkIssue> Issues { get; }

    /// <summary>Display names of the changed fields per note path.</summary>
    public IReadOnlyDictionary<string, List<string>> ChangedFields { get; }

    public bool HasChanges => Changes.Any(change => change.Writes);

    public IReadOnlyList<string> ChangedNotes => Changes.Where(change => change.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && change.Writes).Select(change => change.Path).ToList();

    /// <summary>The note's text before and after (for a review), by path.</summary>
    public (string? Before, string? After) Text(string path) =>
        Changes.FirstOrDefault(change => change.Path == path) is { } change
            ? (change.Before is null ? null : NoteEdit.Utf8.GetString(change.Before), change.After is null ? null : NoteEdit.Utf8.GetString(change.After))
            : (null, null);
}

/// <summary>
/// The vault as the bulk planner reads it (<c>NativeBulkSnapshot</c>):
/// notes as the Apple apps scan them, <c>.zerus/properties.json</c> and the
/// bulk history.
/// </summary>
public sealed class BulkSnapshot
{
    internal BulkSnapshot(string root, List<AppleNote> notes, BulkSchema schema, byte[]? historyBytes, List<BulkRecord> records)
    {
        Root = root;
        Notes = notes;
        Schema = schema;
        HistoryBytes = historyBytes;
        Records = records;
    }

    public string Root { get; }
    internal List<AppleNote> Notes { get; }
    public BulkSchema Schema { get; }
    public byte[]? HistoryBytes { get; }
    public IReadOnlyList<BulkRecord> Records { get; }

    /// <summary><c>VaultFiles.bulkSnapshot</c>. Throws for an unsupported history file.</summary>
    public static BulkSnapshot Load(string root, IReadOnlyList<ScannedNote> scanned)
    {
        var schema = new BulkSchema(Optional(root, PropertyEditing.SchemaPath));
        var history = Optional(root, BulkHistory.Path);
        return new BulkSnapshot(root, NoteMoves.Snapshot(root, scanned), schema, history, BulkHistory.Read(history));
    }

    internal static byte[]? Optional(string root, string path)
    {
        var full = VaultTransaction.Full(root, path);
        return File.Exists(full) ? File.ReadAllBytes(full) : null;
    }

    public BulkPlan Plan(IReadOnlyList<string> paths, BulkMutation mutation) => Plan(paths, mutation, DateTimeOffset.UtcNow, () => Guid.NewGuid().ToString("D"));

    internal BulkPlan Plan(IReadOnlyList<string> paths, BulkMutation mutation, DateTimeOffset now, Func<string> newId) =>
        new BulkPlanner(this, now, newId).Apply(paths, mutation);

    public BulkPlan Transition(Guid id, bool undo) => Transition(id, undo, DateTimeOffset.UtcNow);

    internal BulkPlan Transition(Guid id, bool undo, DateTimeOffset now) => new BulkPlanner(this, now, () => Guid.NewGuid().ToString("D")).Transition(id, undo);

    /// <summary>Notes a bulk relation change can link (MacBulkEditor): live
    /// notes in the relation's target folder, the selected notes excluded,
    /// each with the <c>zerus:id|Title</c> (or <c>path|Title</c>) reference
    /// the picker writes.</summary>
    public List<(string Path, string Title, string Reference)> RelationCandidates(BulkDefinition field, IReadOnlyList<string> selected)
    {
        ArgumentNullException.ThrowIfNull(field);
        var excluded = selected.ToHashSet(StringComparer.Ordinal);
        return Notes
            .Where(note => !note.Trashed && !note.Path.StartsWith(".zerus/", StringComparison.Ordinal) && !excluded.Contains(note.Path)
                && (field.RelationTypeKey is not { Length: > 0 } key || AppleSchema.Owner(note) is var owner && (owner == key || owner.StartsWith(key + "/", StringComparison.Ordinal))))
            .OrderBy(note => note.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(note => (note.Path, note.Title, (note.StableId is { } id ? "zerus:" + id : note.Path) + "|" + note.Title))
            .ToList();
    }

    /// <summary>
    /// <c>commonProperties</c>: definitions every selected note shares (same
    /// type, multiplicity and relation settings; list choices intersected).
    /// Relations are included: their paired inverse fields change in the
    /// same transaction (<c>NativeRelationSnapshot</c> planner).
    /// </summary>
    public List<BulkDefinition> CommonProperties(IReadOnlyList<string> paths)
    {
        var resolved = paths.Select(path => Notes.FirstOrDefault(note => note.Path == path)).Where(note => note is { Trashed: false }).Cast<AppleNote>().ToList();
        if (resolved.Count != paths.Count || resolved.Count == 0)
        {
            return [];
        }
        var effective = resolved.Select(note => Schema.Effective(note.Path)).ToList();
        var result = new List<BulkDefinition>();
        foreach (var candidate in effective[0])
        {
            if (candidate.Hidden || candidate.Type is PropertyType.Unsupported || candidate.Id.StartsWith("zerus-", StringComparison.Ordinal))
            {
                continue;
            }
            var others = effective.Skip(1).Select(list => list.FirstOrDefault(other => other.Id == candidate.Id)).ToList();
            if (!others.All(other => other is not null && !other.Hidden && other.Type == candidate.Type && other.Multiple == candidate.Multiple
                && other.RelationMultiple == candidate.RelationMultiple && other.RelationTypeKey == candidate.RelationTypeKey))
            {
                continue;
            }
            result.Add(candidate.Type != PropertyType.List ? candidate : candidate with
            {
                Options = candidate.Options.Where(option => others.All(other => other!.Options.Any(choice => AppleText.EqualsIgnoringCase(choice, option)))).ToList(),
            });
        }
        return result;
    }
}

/// <summary>
/// Selection-mode bulk actions (<c>NativeBulkActions.swift</c>): Pin, Unpin,
/// Archive, Unarchive and property changes across notes, recorded in
/// <c>.zerus/native-bulk-history.json</c> for field-wise Undo and Redo in
/// Organization history. Plans are applied as one Apple-format
/// transaction. Relation fields go through the two-sided relation planner,
/// so each paired inverse (and any definition it needs) changes with them,
/// and their receipts undo and redo like the Apple apps'.
/// </summary>
public static class BulkActions
{
    /// <summary><c>VaultFiles.applyBulk</c>: one transaction that refuses
    /// any file changed since the review.</summary>
    public static void Apply(string root, BulkPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!string.Equals(Path.GetFullPath(root), Path.GetFullPath(plan.Snapshot.Root), StringComparison.OrdinalIgnoreCase))
        {
            throw new NoteOperationException("The vault changed. Review the change again.");
        }
        VaultTransaction.ApplyRecordingHistory(root, plan.Changes);
    }

    /// <summary>The label Organization history shows for a field.</summary>
    public static string Display(string name) => name == "zerus-pinned" ? "Pinned" : name == "zerus-archived" ? "Archived" : name;
}

internal sealed class BulkPlanner(BulkSnapshot snapshot, DateTimeOffset now, Func<string> newId)
{
    private List<AppleNote> _notes = [.. snapshot.Notes];
    private HashSet<string> _reads = new(StringComparer.Ordinal);
    // The definitions as the batch changes them (relation inverses can add or pair definitions).
    private string? _schemaText = snapshot.Schema.Bytes is { } bytes ? NoteEdit.Utf8.GetString(bytes) : null;
    private bool _schemaChanged;
    private BulkSchema? _schema;

    private BulkSchema Schema => _schema ??= _schemaChanged ? new BulkSchema(_schemaText is null ? null : NoteEdit.Utf8.GetBytes(_schemaText)) : snapshot.Schema;
    private readonly List<BulkIssue> _issues = [];
    private readonly Dictionary<string, List<string>> _changed = new(StringComparer.Ordinal);

    private AppleNote Note(AppleNote? selected, string path)
    {
        var found = _notes.Where(note => selected?.StableId is { } id ? note.StableId == id : note.Path == path).ToList();
        if (found.Count != 1 || found[0] is not { Trashed: false } note || !Eligible(note))
        {
            throw new NoteOperationException("This note is missing, ambiguous, deleted or managed by a collection.");
        }
        return note;
    }

    /// <summary>Not an unfiled saved link; other <c>.zerus</c> notes only as file notes.</summary>
    private static bool Eligible(AppleNote note) =>
        !note.Path.StartsWith(".zerus/", StringComparison.Ordinal) || (!note.Path.StartsWith(".zerus/links/", StringComparison.Ordinal) && note.Property("zerus-file-id") is not null);

    private void Set(string path, string name, BulkValue? value, bool relation, bool restoringUnresolved = false)
    {
        var index = _notes.FindIndex(note => note.Path == path);
        _reads.Add(path);
        if (!relation)
        {
            _notes[index] = _notes[index].WithContent(_notes[index].Frontmatter.Setting(name, value?.Apple));
            return;
        }
        // NativeBulkPlanner.set: the relation planner rewrites this field and
        // every paired inverse; definitions it creates or pairs are kept.
        var schemaObject = SchemaJson.Parse(_schemaText);
        var view = new NoteMoves.RelationView(_notes, schemaObject, path, name);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var unresolved = new HashSet<string>(StringComparer.Ordinal);
        var oldReferences = view.References();
        foreach (var reference in value?.Selections ?? [])
        {
            var matches = view.Matches(reference);
            if (matches.Count == 1 && !matches[0].Trashed && matches[0].Path != path) paths.Add(matches[0].Path);
            else if (restoringUnresolved || oldReferences.Contains(reference)) unresolved.Add(reference);
            else throw new NoteOperationException("A requested relation target is missing or ambiguous.");
        }
        var retained = unresolved.Intersect(view.Selection().Unresolved).ToHashSet(StringComparer.Ordinal);
        var planner = new NoteMoves.RelationPlanner(view, () => newId().ToLowerInvariant());
        planner.Plan(paths, retained, preserving: false);
        foreach (var changed in planner.Reads)
        {
            var at = _notes.FindIndex(note => note.Path == changed);
            if (at < 0) continue;
            _reads.Add(changed);
            _notes[at] = planner.Notes[changed];
        }
        if (planner.Reads.Count > 0)
        {
            var schema = schemaObject is null && planner.Schemas.Count == 0 ? null : planner.Schemas;
            var text = SchemaJson.Result(_schemaText, schema, dropEmptyWhenAbsent: true);
            if (!string.Equals(text, _schemaText, StringComparison.Ordinal))
            {
                _schemaText = text;
                _schemaChanged = true;
                _schema = null;
            }
        }
        // A receipt can bring back a dangling reference the picker cannot
        // create; it never creates a missing note or invents an inverse.
        var extra = (value?.Selections ?? []).Where(reference => unresolved.Contains(reference) && !retained.Contains(reference)).ToList();
        if (extra.Count > 0)
        {
            var definition = Schema.Effective(path).First(item => item.Id.Equals(name, StringComparison.OrdinalIgnoreCase));
            var references = AppleSchema.Values(_notes[index], name).Concat(extra).ToList();
            if (!definition.RelationMultiple && references.Count > 1)
            {
                throw new NoteOperationException("This relation now allows only one note; its previous references were not restored.");
            }
            _notes[index] = _notes[index].WithContent(_notes[index].Frontmatter.Setting(name, definition.RelationMultiple ? AppleValue.FromList(references) : AppleValue.FromText(references[0])));
        }
    }

    private static BulkValue? Value(AppleNote note, string name)
    {
        if (note.Frontmatter.Entry(name) is not { } entry)
        {
            return null;
        }
        return entry.Value is { } value ? BulkValue.From(value) : throw new NoteOperationException($"{name} has a complex or duplicate value and was left unchanged.");
    }

    /// <summary>A relation reference keys by the note it resolves to (stable
    /// id, else path); other values case-insensitively.</summary>
    private string Key(string reference, bool relation)
    {
        if (relation && _notes.Count > 0)
        {
            var matches = AppleSchema.Matches(reference, _notes);
            if (matches.Count == 1)
            {
                return matches[0].StableId is { } id ? "id:" + id : "path:" + matches[0].Path;
            }
        }
        return reference.ToLowerInvariant();
    }

    private bool Equivalent(BulkValue? left, BulkValue? right, bool relation)
    {
        if (!relation) return BulkValue.Same(left, right);
        return (left?.Selections ?? []).Select(item => Key(item, true)).ToHashSet(StringComparer.Ordinal)
            .SetEquals((right?.Selections ?? []).Select(item => Key(item, true)));
    }

    /// <summary>Relation references rewritten to stable <c>zerus:id|Title</c>
    /// links (the target gains an id when it has none).</summary>
    private BulkValue? Canonical(BulkValue? value)
    {
        if (value is null) return null;
        var references = value.Selections.Select(reference =>
        {
            var found = AppleSchema.Matches(reference, _notes);
            if (found.Count != 1) return reference;
            var target = found[0];
            var (identified, stable) = NoteMoves.RelationReference(target, _notes, () => newId().ToLowerInvariant());
            if (identified.Content != target.Content)
            {
                _notes[_notes.FindIndex(note => note.Path == target.Path)] = identified;
                _reads.Add(target.Path);
            }
            return stable;
        }).ToList();
        return value.Kind == BulkValueKind.List ? BulkValue.FromList(references) : BulkValue.FromText(references.FirstOrDefault() ?? string.Empty);
    }

    private (BulkValue? Value, List<string> Delta) Updated(BulkValue? before, BulkPropertyChange change, bool relation)
    {
        string Key(string reference) => this.Key(reference, relation);
        switch (change.Operation)
        {
            case BulkOperation.Clear:
                return (null, []);
            case BulkOperation.Set:
                return (change.Value, []);
            default:
                var existing = before?.Selections ?? [];
                var wanted = change.Value?.Selections ?? [];
                var wantedKeys = wanted.Select(Key).ToHashSet(StringComparer.Ordinal);
                var added = existing.Select(Key).ToHashSet(StringComparer.Ordinal);
                var delta = change.Operation == BulkOperation.Add
                    ? wanted.Where(item => added.Add(Key(item))).ToList()
                    : existing.Where(item => wantedKeys.Contains(Key(item))).ToList();
                return (BulkValue.FromList(change.Operation == BulkOperation.Add ? existing.Concat(delta) : existing.Where(item => !wantedKeys.Contains(Key(item)))), delta);
        }
    }

    private static void Validate(BulkPropertyChange change, BulkDefinition definition)
    {
        if (definition.Hidden || definition.Type == PropertyType.Unsupported)
        {
            throw new NoteOperationException("This property is hidden or unsupported.");
        }
        if (change.Operation is BulkOperation.Add or BulkOperation.Remove
            && !(definition.Type == PropertyType.List && definition.Multiple || definition.Type == PropertyType.Relation && definition.RelationMultiple))
        {
            throw new NoteOperationException("Add and Remove require a multiple-value list or relation.");
        }
        if (change.Operation == BulkOperation.Clear)
        {
            return;
        }
        if (change.Value is null)
        {
            throw new NoteOperationException($"Choose a value for {change.Name}.");
        }
        Collections.CollectionBoard.Validate(definition.Property, change.Value.Apple);
    }

    public BulkPlan Apply(IReadOnlyList<string> paths, BulkMutation mutation)
    {
        if (paths.Count == 0 || paths.Distinct(StringComparer.Ordinal).Count() != paths.Count)
        {
            throw new NoteOperationException("Select distinct notes first.");
        }
        if (mutation.Changes.Select(change => change.Id).Distinct(StringComparer.Ordinal).Count() != mutation.Changes.Count)
        {
            throw new NoteOperationException("A property can appear only once in a bulk change.");
        }
        var entries = new List<BulkEntry>();
        foreach (var path in paths)
        {
            var oldNotes = _notes.ToList();
            var oldReads = _reads.ToHashSet(StringComparer.Ordinal);
            var oldSchema = (_schemaText, _schemaChanged, _schema);
            try
            {
                var original = Note(snapshot.Notes.FirstOrDefault(note => note.Path == path), path);
                var fields = new List<BulkField>();
                foreach (var (name, enabled) in new[] { ("zerus-pinned", mutation.Pinned), ("zerus-archived", mutation.Archived) })
                {
                    if (enabled is not { } wanted)
                    {
                        continue;
                    }
                    var before = Value(original, name);
                    if (!(before is null || before is { Kind: BulkValueKind.Checkbox } || before is { Kind: BulkValueKind.Text, Text: "true" or "false" }))
                    {
                        throw new NoteOperationException("This note has an unsupported organization flag.");
                    }
                    if ((original.Property(name) == "true") != wanted)
                    {
                        fields.Add(new BulkField { Name = name, Before = before, After = BulkValue.FromCheckbox(wanted), Operation = BulkOperation.Set });
                    }
                }
                foreach (var change in mutation.Changes)
                {
                    if (change.Id.StartsWith("zerus-", StringComparison.Ordinal)
                        || Schema.Effective(original.Path).FirstOrDefault(definition => definition.Id == change.Id) is not { } definition)
                    {
                        throw new NoteOperationException($"{change.Name} is not defined for this note.");
                    }
                    Validate(change, definition);
                    var before = Value(original, definition.Name);
                    var relation = definition.Type == PropertyType.Relation;
                    var (after, delta) = Updated(before, change, relation);
                    if (!Equivalent(before, after, relation))
                    {
                        fields.Add(new BulkField { Name = definition.Name, Before = before, After = after, Operation = change.Operation, Delta = delta, Relation = relation, DefinitionKey = definition.Key() });
                    }
                }
                if (fields.Count == 0)
                {
                    _issues.Add(new BulkIssue(original.Path, "Already has the requested values."));
                    continue;
                }
                var (identified, _) = NoteMoves.StableReference(original, _notes, () => newId().ToLowerInvariant());
                _notes[_notes.FindIndex(note => note.Path == original.Path)] = identified;
                _reads.Add(original.Path);
                foreach (var field in fields)
                {
                    Set(original.Path, field.Name, field.After, field.Relation);
                }
                // A previous selected note can already have changed this note's
                // inverse: the receipt keeps the pre-batch value, so Undo
                // restores the original graph, not that intermediate state.
                var saved = _notes.First(note => note.Path == original.Path);
                var initial = snapshot.Notes.First(note => note.Path == original.Path);
                fields = fields.Select(field => new BulkField
                {
                    Name = field.Name,
                    Before = field.Relation ? Canonical(Value(initial, field.Name)) : Value(initial, field.Name),
                    After = Value(saved, field.Name),
                    Operation = field.Operation,
                    Delta = field.Relation ? Canonical(BulkValue.FromList(field.Delta))?.Selections.ToList() ?? [] : field.Delta,
                    Relation = field.Relation,
                    DefinitionKey = field.DefinitionKey,
                }).ToList();
                entries.Add(new BulkEntry { StableId = saved.StableId!, Title = original.Title, Fields = fields });
                _changed[original.Path] = fields.Select(field => BulkActions.Display(field.Name)).ToList();
            }
            catch (NoteOperationException error)
            {
                _notes = oldNotes;
                _reads = oldReads;
                (_schemaText, _schemaChanged, _schema) = oldSchema;
                _issues.Add(new BulkIssue(path, error.Message));
            }
        }
        // Later inverse updates can also change an earlier selected note:
        // record each field's final value after the whole batch is planned.
        entries = entries.Select(entry =>
        {
            var saved = _notes.First(note => note.StableId == entry.StableId);
            return new BulkEntry
            {
                StableId = entry.StableId,
                Title = entry.Title,
                Fields = entry.Fields.Select(field => new BulkField
                {
                    Name = field.Name, Before = field.Before, After = Value(saved, field.Name), Operation = field.Operation, Delta = field.Delta, Relation = field.Relation, DefinitionKey = field.DefinitionKey,
                }).ToList(),
            };
        }).ToList();
        var records = snapshot.Records.Select(record => record.Copy()).ToList();
        if (entries.Count > 0)
        {
            records.Insert(0, BulkHistory.NewRecord(now, mutation.Label, entries));
        }
        return Finish(mutation.Label, records);
    }

    public BulkPlan Transition(Guid id, bool undo)
    {
        var records = snapshot.Records.Select(record => record.Copy()).ToList();
        var record = records.FirstOrDefault(item => item.Id == id) ?? throw new NoteOperationException("This action is no longer in history.");
        foreach (var entry in record.Entries)
        {
            foreach (var field in entry.Fields)
            {
                if (field.Applied != undo)
                {
                    continue;
                }
                var oldNotes = _notes.ToList();
                var oldReads = _reads.ToHashSet(StringComparer.Ordinal);
                var oldSchema = (_schemaText, _schemaChanged, _schema);
                try
                {
                    var matches = _notes.Where(note => note.StableId == entry.StableId).ToList();
                    if (matches.Count != 1 || matches[0] is not { Trashed: false } note || !Eligible(note))
                    {
                        throw new NoteOperationException("The note is missing, deleted or has an ambiguous identity.");
                    }
                    var current = Value(note, field.Name);
                    var target = undo ? field.Before : field.After;
                    if (field.Operation is BulkOperation.Add or BulkOperation.Remove && field.Delta.Count > 0)
                    {
                        if (current is not (null or { Kind: BulkValueKind.Text or BulkValueKind.List }))
                        {
                            throw new NoteOperationException("This list changed to an unsupported value and was not overwritten.");
                        }
                        var shouldAdd = (field.Operation == BulkOperation.Add) != undo;
                        var values = current?.Selections ?? [];
                        var keys = field.Delta.Select(item => Key(item, field.Relation)).ToHashSet(StringComparer.Ordinal);
                        var next = shouldAdd
                            ? values.Concat(field.Delta.Where(value => !values.Any(existing => Key(existing, field.Relation) == Key(value, field.Relation)))).ToList()
                            : values.Where(value => !keys.Contains(Key(value, field.Relation))).ToList();
                        target = next.Count == 0 && target is null ? null : BulkValue.FromList(next);
                    }
                    else
                    {
                        var expected = undo ? field.After : field.Before;
                        var initial = snapshot.Notes.First(item => item.StableId == entry.StableId);
                        var observed = record.BoundaryVersion == 1 ? Value(initial, field.Name) : current;
                        if (!Equivalent(observed, expected, field.Relation) && !Equivalent(observed, target, field.Relation))
                        {
                            throw new NoteOperationException($"{BulkActions.Display(field.Name)} changed later and was not overwritten.");
                        }
                    }
                    if (!field.Name.StartsWith("zerus-", StringComparison.Ordinal))
                    {
                        if (Schema.Effective(note.Path).FirstOrDefault(definition => definition.Id.Equals(field.Name, StringComparison.OrdinalIgnoreCase)) is not { } definition
                            || (definition.Type == PropertyType.Relation) != field.Relation)
                        {
                            throw new NoteOperationException("The property definition changed. Review it before undoing this action.");
                        }
                        try
                        {
                            Validate(new BulkPropertyChange(field.Name, target is null ? BulkOperation.Clear : BulkOperation.Set, target), definition);
                        }
                        catch (NoteOperationException)
                        {
                            // Existing values may predate the current picker's
                            // normalization. Only Undo may restore that exact
                            // prior value under its unchanged definition.
                            if (!undo || field.Relation || field.Operation is not (BulkOperation.Set or BulkOperation.Clear) || definition.Hidden || definition.Type == PropertyType.Unsupported
                                || !BulkValue.Same(target, field.Before) || field.DefinitionKey is not { } key)
                            {
                                throw;
                            }
                            if (key != definition.Key())
                            {
                                throw new NoteOperationException("The property definition changed; its previous values were not restored.");
                            }
                            if (target is { Kind: BulkValueKind.Number } number
                                && !(double.TryParse(number.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed)))
                            {
                                throw new NoteOperationException("The receipt’s previous number is unsupported and was not restored.");
                            }
                        }
                    }
                    if (Equivalent(current, target, field.Relation))
                    {
                        _reads.Add(note.Path);
                    }
                    else
                    {
                        Set(note.Path, field.Name, target, field.Relation, restoringUnresolved: true);
                    }
                    field.Applied = !undo;
                    if (!_changed.TryGetValue(note.Path, out var list))
                    {
                        _changed[note.Path] = list = [];
                    }
                    list.Add(BulkActions.Display(field.Name));
                }
                catch (NoteOperationException error)
                {
                    _notes = oldNotes;
                    _reads = oldReads;
                    (_schemaText, _schemaChanged, _schema) = oldSchema;
                    _issues.Add(new BulkIssue(entry.Title, error.Message));
                }
            }
        }
        return Finish((undo ? "Undo “" : "Redo “") + record.Label + "”", records);
    }

    private BulkPlan Finish(string label, List<BulkRecord> records)
    {
        var changes = _reads.Order(RecordJson.Swift).Select(path => new FileChange(
            path,
            snapshot.Notes.FirstOrDefault(note => note.Path == path) is { } before ? NoteEdit.Utf8.GetBytes(before.Content) : null,
            _notes.FirstOrDefault(note => note.Path == path) is { } after ? NoteEdit.Utf8.GetBytes(after.Content) : null)).ToList();
        changes.Add(new FileChange(PropertyEditing.SchemaPath, snapshot.Schema.Bytes,
            _schemaChanged ? (_schemaText is null ? null : NoteEdit.Utf8.GetBytes(_schemaText)) : snapshot.Schema.Bytes));
        var cutoff = now.AddDays(-90);
        var retained = records.Where(record => record.Date >= cutoff).Take(10).ToList();
        if (_changed.Count > 0)
        {
            changes.Add(new FileChange(BulkHistory.Path, snapshot.HistoryBytes, BulkHistory.Encode(retained, snapshot.HistoryBytes)));
        }
        var seen = new HashSet<(string, string)>();
        return new BulkPlan(snapshot, label, changes, _issues.Where(issue => seen.Add((issue.Path, issue.Reason))).ToList(), _changed);
    }
}
