namespace Zerus.Core.Properties;

/// <summary>A reviewed folder property change (<c>MacSchemaReview</c>,
/// native-macos/Sources/MacSchemaMaintenance.swift) or relation repair
/// (<c>NativeRelationMaintenancePlan</c>): the exact files to write and
/// the summaries shown before applying.</summary>
public sealed record SchemaReview(
    SchemaSnapshot Snapshot,
    IReadOnlyList<VaultFileChange> Changes,
    IReadOnlyList<string> Summaries,
    IReadOnlyList<RelationRepairIssue> Issues,
    string Owner = "",
    string? OriginalName = null,
    FolderProperty? Definition = null,
    int AffectedCount = 0)
{
    public bool HasChanges => Changes.Any(change => change.Before != change.After);

    /// <summary>Changed notes (<c>.md</c>, any case), in review order.</summary>
    public IReadOnlyList<VaultFileChange> NoteChanges =>
        Changes.Where(change => change.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && change.Before != change.After).ToList();

    public bool Removing => Definition is null;

    public string Title => Definition is null ? "Remove folder property"
        : OriginalName is null ? (Definition.Type == PropertyType.Relation ? "Add relation" : "Add folder property")
        : OriginalName != Definition.Name ? "Rename folder property"
        : "Update folder property";
}

/// <summary>A relation the repair could not restore safely (<c>NativeRelationRepairIssue</c>).</summary>
public sealed record RelationRepairIssue(string Path, string Name, string Reason);

/// <summary>
/// Folder property schema maintenance, ported from the Apple apps:
/// <c>NativeSchemaSnapshot.changes</c> (ordinary definitions),
/// <c>NativeRelationDefinitionMigration</c> (relations, conversions to and
/// from relations), <c>prepareMacSchemaReview</c> (review summaries and the
/// frozen values of the folder) and <c>applyRelationChanges</c>.
/// <c>.zerus/properties.json</c> is written like
/// <c>JSONSerialization</c> (pretty, sorted keys, unescaped slashes), and
/// fields Zerus doesn't know are kept.
/// </summary>
public static class SchemaMaintenance
{
    internal static string NewId() => Guid.NewGuid().ToString("D");

    /// <summary><c>MacAddRelationRequest.review</c>: prepares a folder-scoped
    /// relation definition from the note inspector, refusing names already used
    /// on this note or requiring conversion of existing values on other notes.</summary>
    public static SchemaReview PrepareInspectorRelation(SchemaSnapshot snapshot, string notePath, string name, string targetFolder, bool multiple, bool showInverse) =>
        PrepareInspectorRelation(snapshot, notePath, name, targetFolder, multiple, showInverse, NewId);

    internal static SchemaReview PrepareInspectorRelation(SchemaSnapshot snapshot, string notePath, string name, string targetFolder, bool multiple, bool showInverse, Func<string> newId)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (string.IsNullOrEmpty(notePath) || notePath.StartsWith(".trash/", StringComparison.Ordinal) || notePath.StartsWith(".zerus/", StringComparison.Ordinal))
        {
            throw new NoteOperationException("The note moved or is unavailable. Reopen Add relation.");
        }
        var owner = AppleText.Folder(notePath);
        var definition = new FolderProperty(
            AppleText.TrimWhitespaceAndNewlines(name ?? string.Empty),
            PropertyType.Relation,
            Owner: owner,
            RelationTypeKey: targetFolder ?? string.Empty,
            RelationMultiple: multiple,
            RelationInverseHidden: !showInverse).ValidatedRelation();
        var source = snapshot.Notes.FirstOrDefault(note => note.Path == notePath)
            ?? throw new NoteOperationException("The note moved or is unavailable. Reopen Add relation.");
        if (new AppleFrontmatter(source.Content).Entry(definition.Name) is not null
            || snapshot.Effective(notePath).Any(existing => existing.Id == definition.Id))
        {
            throw new NoteOperationException($"This note already has a property named “{definition.Name}”. Choose another name.");
        }
        var review = Prepare(snapshot, owner, null, definition, newId);
        // Converting existing values belongs in Folder properties.
        if (review.NoteChanges.Count > 0)
        {
            throw new NoteOperationException("Other notes already use this name. Choose another name or convert those values in Folder properties.");
        }
        return review;
    }

    /// <summary><c>prepareMacSchemaReview</c>: plans adding (no
    /// <paramref name="originalName"/>), changing or removing (no
    /// <paramref name="definition"/>) one definition of <paramref name="owner"/>.</summary>
    public static SchemaReview Prepare(SchemaSnapshot snapshot, string owner, string? originalName, FolderProperty? definition) =>
        Prepare(snapshot, owner, originalName, definition, NewId);

    internal static SchemaReview Prepare(SchemaSnapshot snapshot, string owner, string? originalName, FolderProperty? definition, Func<string> newId)
    {
        var owned = snapshot.Definitions(owner);
        if (owned.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != owned.Count)
        {
            throw new NoteOperationException("This folder has duplicate definition names. Resolve them before editing properties.");
        }
        var original = owned.Find(item => item.Name.Equals(originalName ?? string.Empty, StringComparison.OrdinalIgnoreCase));
        List<VaultFileChange> changes;
        var affected = 0;
        if (original?.Type == PropertyType.Relation || definition?.Type == PropertyType.Relation)
        {
            (changes, affected) = RelationDefinitionPlan(snapshot, owner, originalName, definition, newId);
        }
        else
        {
            var unchanged = original is not null && definition is not null && original.Name == definition.Name && original.Type == definition.Type
                && (definition.Type != PropertyType.List || (original.Choices.SequenceEqual(definition.Choices, StringComparer.Ordinal) && original.Multiple == definition.Multiple));
            changes = unchanged
                ? [new VaultFileChange(SchemaJson.Path, snapshot.Text, snapshot.Text)]
                : OrdinaryChanges(snapshot, owner, originalName, definition);
            var covered = changes.Select(change => change.Path).ToHashSet(StringComparer.Ordinal);
            // Keep currently empty values in the reviewed folder frozen too:
            // a later value must not silently escape a removal or conversion.
            foreach (var note in snapshot.Notes)
            {
                if (!note.Trashed && !note.Path.StartsWith(".zerus/", StringComparison.Ordinal) && !covered.Contains(note.Path)
                    && (owner.Length == 0 ? !note.Path.Contains('/', StringComparison.Ordinal) : note.Path.StartsWith(owner + "/", StringComparison.Ordinal)))
                {
                    changes.Add(new VaultFileChange(note.Path, note.Content, note.Content));
                }
            }
        }
        var after = changes.Find(change => change.Path == SchemaJson.Path) is { } schemaChange ? schemaChange.After : snapshot.Text;
        var updated = SchemaJson.Parse(after);
        var summaries = new List<string>();
        foreach (var folder in snapshot.Owners.Concat(SchemaSnapshot.OwnersOf(updated)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var before = snapshot.Definitions(folder);
            var next = SchemaSnapshot.DefinitionsOf(updated, folder);
            var location = AppleSchema.Label(folder);
            foreach (var id in before.Select(item => item.Id).Concat(next.Select(item => item.Id)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                var old = before.Find(item => item.Id == id);
                var @new = next.Find(item => item.Id == id);
                if (old is not null && @new is null) summaries.Add($"Remove {location} · {old.Name} ({old.Detail})");
                else if (@new is not null && old is null) summaries.Add($"Add {location} · {@new.Name}: {@new.Detail}");
                else if (old is not null && @new is not null && (old.Name != @new.Name || old.Detail != @new.Detail || old.RelationPairId != @new.RelationPairId))
                    summaries.Add($"Update {location} · {@new.Name}: {old.Detail} → {@new.Detail}");
            }
        }
        return new SchemaReview(snapshot, changes, summaries, [], owner, originalName, definition, affected);
    }

    /// <summary><c>NativeSchemaSnapshot.changes</c>: an ordinary definition and
    /// the note values it renames, narrows to one choice or removes.</summary>
    internal static List<VaultFileChange> OrdinaryChanges(SchemaSnapshot snapshot, string owner, string? originalName, FolderProperty? definition)
    {
        var segments = owner.Split('/');
        if (owner.Length > 0 && (segments.Length > 8 || segments.Any(part => part is "" or "." or ".." || part.Contains('\\', StringComparison.Ordinal))))
        {
            throw new NoteOperationException("Choose a valid folder for this property.");
        }
        var schema = SchemaJson.Clone(snapshot.Object);
        if (schema.TryGetValue(owner, out var existing) && AppleJson.Objects(existing) is null)
        {
            throw new NoteOperationException("This folder’s definitions use an unsupported format.");
        }
        var owned = AppleJson.Objects(schema.GetValueOrDefault(owner)) ?? [];
        var matches = Enumerable.Range(0, owned.Count).Where(i => (owned[i].GetValueOrDefault("name") as string)?.Equals(originalName ?? string.Empty, StringComparison.OrdinalIgnoreCase) == true).ToList();
        if (originalName is not null && matches.Count != 1)
        {
            throw new NoteOperationException("This definition changed or has duplicate names. Reload folder properties before editing it.");
        }
        int? index = matches.Count > 0 ? matches[0] : null;
        var original = index is { } at ? FolderProperty.Decode(owned[at], owner) : null;
        if (original is { Type: PropertyType.Relation or PropertyType.Unsupported })
        {
            throw new NoteOperationException("This definition needs its dedicated editor and is preserved without changes.");
        }
        var next = definition?.Validated();
        if (next is not null)
        {
            if (Enumerable.Range(0, owned.Count).Any(i => i != index && (owned[i].GetValueOrDefault("name") as string)?.Equals(next.Name, StringComparison.OrdinalIgnoreCase) == true))
            {
                throw new NoteOperationException($"This folder already defines {next.Name}.");
            }
            // Retain fields introduced by other clients or future versions.
            var raw = index is { } position ? owned[position] : new Dictionary<string, object?>(StringComparer.Ordinal);
            raw["name"] = next.Name;
            raw["type"] = FolderProperty.RawType(next.Type);
            if (next.Type == PropertyType.List)
            {
                raw["listOptions"] = next.Choices.Cast<object?>().ToList();
                raw["listMultiple"] = next.Multiple;
            }
            else
            {
                raw.Remove("listOptions");
                raw.Remove("listMultiple");
            }
            if (index is null) owned.Add(raw);
        }
        else if (index is { } removed)
        {
            owned.RemoveAt(removed);
        }
        else
        {
            throw new NoteOperationException("Choose a definition to remove.");
        }
        if (owned.Count == 0) schema.Remove(owner);
        else schema[owner] = SchemaJson.Array(owned);
        var data = SchemaJson.Write(schema, "the folder property definitions");
        var changes = new List<VaultFileChange>();
        if (original is not null)
        {
            foreach (var note in snapshot.Notes)
            {
                if (note.Trashed || note.Path.StartsWith(".zerus/", StringComparison.Ordinal)) continue;
                if (!(owner.Length == 0 ? !note.Path.Contains('/', StringComparison.Ordinal) : note.Path.StartsWith(owner + "/", StringComparison.Ordinal))) continue;
                if (snapshot.Effective(note.Path).Find(item => item.Id == original.Id)?.Owner != owner) continue;
                var content = note.Content;
                if (next is not null)
                {
                    if (next.Type == PropertyType.List && !next.Multiple && new AppleFrontmatter(content).Entry(original.Name) is { } entry)
                    {
                        var value = entry.Value ?? throw new NoteOperationException($"{note.Path} has a complex or duplicate {original.Name} value. Resolve it before changing this list to a single choice.");
                        content = new AppleFrontmatter(content).Setting(original.Name, FirstSelection(value));
                    }
                    if (original.Name != next.Name)
                    {
                        content = Renaming(content, original.Name, next.Name);
                    }
                }
                else if (SchemaSnapshot.EffectiveOf(schema, note.Path).Find(item => item.Id == original.Id) is null)
                {
                    content = new AppleFrontmatter(content).Setting(original.Name, null);
                }
                if (content != note.Content)
                {
                    changes.Add(new VaultFileChange(note.Path, note.Content, content));
                }
            }
        }
        if (data != snapshot.Text)
        {
            changes.Add(new VaultFileChange(SchemaJson.Path, snapshot.Text, data));
        }
        return changes;
    }

    /// <summary><c>NativePropertyValue.selections</c>.</summary>
    internal static IReadOnlyList<string> Selections(AppleValue value) =>
        value.Kind == AppleValueKind.List ? value.Items : value.Display.Length == 0 ? [] : [value.Display];

    private static AppleValue? FirstSelection(AppleValue value) => Selections(value) is { Count: > 0 } items ? AppleValue.FromText(items[0]) : null;

    /// <summary><c>NativeFrontmatter.renaming(_:to:)</c>: renames the key in
    /// place, keeping its value, comment and position.</summary>
    internal static string Renaming(string content, string key, string name)
    {
        var frontmatter = new AppleFrontmatter(content);
        if (frontmatter.Entry(key) is not { } entry)
        {
            return content;
        }
        var id = entry.Key.ToLowerInvariant();
        if (frontmatter.Entries.Count(other => other.Key.Equals(id, StringComparison.OrdinalIgnoreCase)) != 1)
        {
            throw new NoteOperationException($"The property {key} has duplicate YAML keys and cannot be renamed safely.");
        }
        if (frontmatter.Entry(name) is { } target && (target.Start != entry.Start || target.Length != entry.Length))
        {
            throw new NoteOperationException($"The note already has a separate {name} value. Rename it before changing this definition.");
        }
        return content[..entry.Start] + name + content[(entry.Start + entry.Key.Length)..];
    }

    private static bool SameValue(AppleValue? left, AppleValue? right) => left is null ? right is null : left.SameAs(right);

    /// <summary><c>NativeRelationDefinitionMigration.plan</c>.</summary>
    internal static (List<VaultFileChange> Changes, int Affected) RelationDefinitionPlan(SchemaSnapshot snapshot, string owner, string? originalName, FolderProperty? definition, Func<string> newId)
    {
        var work = new RelationWorkspace(snapshot, newId);
        AppleSchema.ValidateOwner(owner);
        var next = definition is null ? null : definition.Type == PropertyType.Relation ? definition.ValidatedRelation() : definition.Validated();
        if (next is not null && next.Owner != owner)
        {
            throw new NoteOperationException("The relation’s folder changed. Reopen its definition.");
        }
        var schema = work.Object();
        if (schema.TryGetValue(owner, out var existingRaw) && AppleJson.Objects(existingRaw) is null)
        {
            throw new NoteOperationException("This folder’s definitions use an unsupported format.");
        }
        var owned = AppleJson.Objects(schema.GetValueOrDefault(owner)) ?? [];
        if (owned.Select(raw => (raw.GetValueOrDefault("name") as string)?.ToLowerInvariant()).OfType<string>().Distinct(StringComparer.Ordinal).Count() != owned.Count)
        {
            throw new NoteOperationException("This folder has invalid or duplicate definitions. Resolve them before editing relations.");
        }
        bool Named(Dictionary<string, object?> raw) => (raw.GetValueOrDefault("name") as string)?.Equals(originalName ?? string.Empty, StringComparison.OrdinalIgnoreCase) == true;
        var index = owned.FindIndex(Named);
        if (originalName is not null && index < 0)
        {
            throw new NoteOperationException("This definition changed. Reload folder properties.");
        }
        var original = index >= 0 ? FolderProperty.Decode(owned[index], owner) : null;
        if (original?.Type != PropertyType.Relation && next?.Type != PropertyType.Relation)
        {
            throw new NoteOperationException("Choose a relation or convert a property to a relation.");
        }
        if (original?.Type == PropertyType.Unsupported)
        {
            throw new NoteOperationException("This property uses an unsupported type and is preserved without changes.");
        }
        if (next is null && original is null)
        {
            throw new NoteOperationException("Choose a definition to remove.");
        }
        if (next is not null && Enumerable.Range(0, owned.Count).Any(i => i != index && (owned[i].GetValueOrDefault("name") as string)?.Equals(next.Name, StringComparison.OrdinalIgnoreCase) == true))
        {
            throw new NoteOperationException($"This folder already defines {next.Name}.");
        }
        List<Dictionary<string, object?>> UpdatedOwned(List<Dictionary<string, object?>> current)
        {
            var result = current.Select(raw => (Dictionary<string, object?>)AppleJson.Clone(raw)!).ToList();
            var position = result.FindIndex(Named);
            if (next is not null)
            {
                var raw = position >= 0 ? result[position] : new Dictionary<string, object?>(StringComparer.Ordinal);
                raw["name"] = next.Name;
                raw["type"] = FolderProperty.RawType(next.Type);
                if (next.Type == PropertyType.Relation)
                {
                    raw["relationTypeKey"] = next.RelationTypeKey ?? string.Empty;
                    raw["relationMultiple"] = next.RelationMultiple;
                    raw["relationHidden"] = next.Hidden;
                    raw["relationInverseHidden"] = next.RelationInverseHidden;
                    // A converted ordinary field starts a new pair. Pair identity
                    // is persisted by the migration, never accepted from a form.
                    if (original?.Type != PropertyType.Relation) raw.Remove("relationPairId");
                    raw.Remove("listOptions");
                    raw.Remove("listMultiple");
                }
                else
                {
                    foreach (var key in new[] { "relationTypeKey", "relationMultiple", "relationHidden", "relationInverseHidden", "relationPairId" }) raw.Remove(key);
                    if (next.Type == PropertyType.List)
                    {
                        raw["listOptions"] = next.Choices.Cast<object?>().ToList();
                        raw["listMultiple"] = next.Multiple;
                    }
                    else
                    {
                        raw.Remove("listOptions");
                        raw.Remove("listMultiple");
                    }
                }
                if (position < 0) result.Add(raw);
            }
            else if (position >= 0)
            {
                result.RemoveAt(position);
            }
            return result;
        }
        var proposed = UpdatedOwned(owned);
        if (proposed.Count == 0) schema.Remove(owner);
        else schema[owner] = SchemaJson.Array(proposed);
        var proposedSchema = schema;
        var live = snapshot.Notes.Where(note => !note.Trashed && !note.Path.StartsWith(".zerus/", StringComparison.Ordinal)).ToList();
        var affected = new List<string>();
        var retainedValues = new List<(string Path, string Name, string Original)>();
        var lookup = original?.Id ?? next!.Id;
        var replacementId = next?.Id ?? original!.Id;
        foreach (var note in live)
        {
            var noteOwner = AppleSchema.Owner(note);
            if (!(owner.Length == 0 ? noteOwner.Length == 0 : noteOwner == owner || noteOwner.StartsWith(owner + "/", StringComparison.Ordinal)))
            {
                continue;
            }
            var before = AppleSchema.CheckedEffective(note.Path, snapshot.Object);
            var after = AppleSchema.CheckedEffective(note.Path, proposedSchema);
            var previous = before.Find(item => item.Id == lookup);
            var replacement = after.Find(item => item.Id == replacementId);
            var applies = original is not null ? previous?.Owner == owner : replacement?.Owner == owner;
            if (!applies)
            {
                continue;
            }
            affected.Add(note.Path);
            work.Reads.Add(note.Path);
            if (next is not null && original is not null && replacement?.Owner != owner)
            {
                throw new NoteOperationException($"{note.Path} overrides {next.Name}. Choose another name so the renamed relation remains accessible.");
            }
            var retiring = previous is { IsRelation: true }
                && (next is null || original is null || next.Type != PropertyType.Relation)
                && (replacement is not { IsRelation: true } || previous.RelationPairId is null || previous.RelationPairId != replacement.RelationPairId);
            if (retiring)
            {
                _ = AppleSchema.Values(note, previous!.Name);
                if (replacement is not null) retainedValues.Add((note.Path, previous.Name, note.Content));
                work.Reconcile(note.Path, previous.Name, clearing: true);
            }
        }
        // A note can be both a converted source and another source's inverse.
        // Restore every frozen value only after the entire old graph is retired.
        foreach (var (path, name, originalContent) in retainedValues)
        {
            if (work.IndexOf(path) < 0) continue;
            var old = new AppleFrontmatter(originalContent);
            var updatedNote = new AppleFrontmatter(work.Note(path).Content);
            if (originalContent[old.HeaderLength..] != updatedNote.Content[updatedNote.HeaderLength..])
            {
                throw new NoteOperationException("The relation migration changed the note body. Reload folder properties.");
            }
            var retained = originalContent;
            var keys = old.Entries.Select(entry => entry.Key.ToLowerInvariant()).Concat(updatedNote.Entries.Select(entry => entry.Key.ToLowerInvariant()))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            foreach (var key in keys.Where(key => !key.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                var previousEntry = old.Entry(key);
                var nextEntry = updatedNote.Entry(key);
                if (SameValue(previousEntry?.Value, nextEntry?.Value)) continue;
                if (nextEntry is not null && nextEntry.Value is null)
                {
                    throw new NoteOperationException("A related field uses unsupported YAML and cannot be converted safely.");
                }
                retained = new AppleFrontmatter(retained).Setting(nextEntry?.Key ?? previousEntry!.Key, nextEntry?.Value);
            }
            work.SetContent(path, retained);
        }
        // Clear old pairs before replacing their definition; retain any inverse
        // definitions created during legacy pairing and all unrelated metadata.
        schema = work.Object();
        var result = UpdatedOwned(AppleJson.Objects(schema.GetValueOrDefault(owner)) ?? []);
        if (result.Count == 0) schema.Remove(owner);
        else schema[owner] = SchemaJson.Array(result);
        work.Store(schema);
        if (original is not null && next is not null && original.Name != next.Name)
        {
            foreach (var path in affected)
            {
                work.SetContent(path, Renaming(work.Note(path).Content, original.Name, next.Name));
            }
        }
        if (next is null && original is not null)
        {
            foreach (var path in affected.Where(path => AppleSchema.Effective(path, work.Schema).Find(item => item.Id == original.Id) is null))
            {
                work.SetContent(path, new AppleFrontmatter(work.Note(path).Content).Setting(original.Name, null));
            }
        }
        if (next is { Type: PropertyType.List, Multiple: false })
        {
            foreach (var path in affected)
            {
                if (new AppleFrontmatter(work.Note(path).Content).Entry(next.Name) is { } entry)
                {
                    var value = entry.Value ?? throw new NoteOperationException($"{path} has an unsupported {next.Name} value. Resolve it before converting to a single choice.");
                    work.SetContent(path, new AppleFrontmatter(work.Note(path).Content).Setting(next.Name, FirstSelection(value)));
                }
            }
        }
        // Reconcile populated fields under the resulting definition. Narrowing
        // constraints preserves existing links, including legacy multiple values.
        foreach (var path in affected)
        {
            if (work.CheckedEffective(path).Find(item => item.Id == replacementId) is { IsRelation: true } relation)
            {
                work.Reconcile(path, relation.Name, clearing: false);
            }
        }
        if (next is { Type: PropertyType.Relation }
            && SchemaSnapshot.DefinitionsOf(work.Schema, owner).Find(item => item.Id == next.Id) is { RelationPairId: { } pair })
        {
            schema = work.Object();
            foreach (var key in schema.Keys.ToList())
            {
                if (AppleJson.Objects(schema[key]) is not { } definitions) continue;
                foreach (var raw in definitions)
                {
                    if (raw.GetValueOrDefault("type") as string == "relation" && raw.GetValueOrDefault("relationPairId") as string == pair
                        && !(key == owner && string.Equals(raw.GetValueOrDefault("name") as string, next.Id, StringComparison.OrdinalIgnoreCase)))
                    {
                        raw["relationHidden"] = next.RelationInverseHidden;
                    }
                }
                schema[key] = SchemaJson.Array(definitions);
            }
            // A same-folder inverse may share this definition. Keep the user's
            // chosen visibility and constraint while retaining all existing values.
            if (AppleJson.Objects(schema.GetValueOrDefault(owner)) is { } ownedNow
                && ownedNow.Find(raw => (raw.GetValueOrDefault("name") as string)?.ToLowerInvariant() == next.Id) is { } own)
            {
                own["relationHidden"] = next.Hidden;
                own["relationMultiple"] = next.RelationMultiple;
            }
            work.Store(schema);
        }
        var changes = work.NoteChanges();
        changes.Add(new VaultFileChange(SchemaJson.Path, snapshot.Text, SchemaJson.Result(snapshot.Text, work.Schema, dropEmptyWhenAbsent: false)));
        return (changes, affected.Count);
    }

    /// <summary><c>applyRelationChanges</c>: refuses when notes were added,
    /// moved or renamed since the review, then writes every reviewed file in
    /// one <see cref="VaultTransaction"/> (each compared with its reviewed
    /// bytes first; unchanged entries are only checked). With
    /// <paramref name="drafts"/>, a note it rewrites that has a retained
    /// recovery draft refuses the change (<c>applyMacSchemaMaintenance</c>).</summary>
    public static void Apply(SchemaReview review, Recovery.NoteDrafts? drafts = null) => Apply(review.Snapshot, review.Changes, drafts);

    public static void Apply(SchemaSnapshot snapshot, IReadOnlyList<VaultFileChange> changes, Recovery.NoteDrafts? drafts = null)
    {
        var notePaths = changes.Where(change => change.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)).Select(change => change.Path).ToList();
        void Retained() => Recovery.NoteDraftGuards.Refuse(drafts, snapshot.Root, notePaths, Recovery.NoteDraftGuards.FolderDefinitions);
        Retained();
        var current = NoteMoves.Snapshot(snapshot.Root, Vault.Scan(snapshot.Root, (_, _) => { }));
        static HashSet<(string, string, string?)> Identities(IEnumerable<AppleNote> notes) =>
            notes.Select(note => (note.Path, note.Title, note.StableId)).ToHashSet();
        if (!Identities(snapshot.Notes).SetEquals(Identities(current)))
        {
            throw new NoteOperationException("Notes were added, moved or renamed while this relation was being reviewed. Reload it to use the latest targets.");
        }
        VaultTransaction.ApplyRecordingHistory(snapshot.Root, changes.Select(change => new FileChange(
            change.Path,
            change.Before is null ? null : NoteEdit.Utf8.GetBytes(change.Before),
            change.After is null ? null : NoteEdit.Utf8.GetBytes(change.After))).ToList(), Retained);
    }
}
