namespace Zerus.Core.Properties;

/// <summary>A note that can be chosen for a relation (title, path, folder).</summary>
public sealed record RelationCandidate(string Path, string Title, string Folder);

/// <summary>One stored value of a relation field: the raw reference and the
/// note it resolves to (null when missing or ambiguous).</summary>
public sealed record RelationTarget(string Reference, string Title, string? Path, string? Folder);

/// <summary>A planned relation edit (<c>NativeRelationPlan</c>): both sides
/// and any definition the pair needs, applied together.</summary>
public sealed record RelationPlan(SchemaSnapshot Snapshot, IReadOnlyList<VaultFileChange> Changes)
{
    public IReadOnlyList<string> ChangedNotes =>
        Changes.Where(change => change.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && change.Before != change.After).Select(change => change.Path).ToList();

    public bool UpdatesDefinitions => Changes.Any(change => change.Path == SchemaJson.Path && change.Before != change.After);

    public bool HasChanges => Changes.Any(change => change.Before != change.After);
}

/// <summary>
/// One relation field of one note (<c>NativeRelationSnapshot</c>,
/// native-ios/Sources/NativeRelations.swift) for the inspector's relation
/// picker, removal and undo (MacRelationEditor, MacWorkspace
/// <c>prepareRelationRemoval</c>/<c>undoRelationRemoval</c>). Plans run the
/// ported two-sided planner: the inverse field on every added or removed
/// note changes in the same transaction, creating or pairing its definition.
/// </summary>
public sealed class RelationSession
{
    private readonly NoteMoves.RelationView _view;

    private RelationSession(SchemaSnapshot snapshot, string notePath, string name)
    {
        Snapshot = snapshot;
        _view = new NoteMoves.RelationView(snapshot.Notes, snapshot.Object, notePath, name);
        var definition = _view.Definition();
        Definition = snapshot.Effective(notePath).Find(item => item.Id == definition.Id)!;
        _ = _view.References();
    }

    public SchemaSnapshot Snapshot { get; }

    public FolderProperty Definition { get; }

    public string SourcePath => _view.SourcePath;

    public string Name => _view.Name;

    public string SourceTitle => _view.Source?.Title ?? SourcePath;

    /// <summary><c>relationSnapshot(notePath:name:)</c>.</summary>
    public static RelationSession Load(SchemaSnapshot snapshot, string notePath, string name) => new(snapshot, notePath, name);

    public static RelationSession Load(string root, string notePath, string name) => new(SchemaSnapshot.Load(root), notePath, name);

    /// <summary>The selected note paths and the unresolved references kept as written.</summary>
    public (IReadOnlySet<string> Paths, IReadOnlyList<string> Unresolved) Selection()
    {
        var (paths, unresolved) = _view.Selection();
        return (paths, unresolved);
    }

    /// <summary>Stored values in order, each resolved like <c>NoteReference.targets</c>.</summary>
    public IReadOnlyList<RelationTarget> Targets() => _view.References().Select(reference =>
    {
        var found = _view.Matches(reference);
        var link = AppleReference.FromWikilink("[[" + reference + "]]");
        var title = found.Count == 1 ? found[0].Title : link is { ExplicitLabel: true } ? link.Label : reference;
        return new RelationTarget(reference, title, found.Count == 1 ? found[0].Path : null, found.Count == 1 ? AppleText.Folder(found[0].Path) : null);
    }).ToList();

    /// <summary>Notes the picker lists: live notes in the relation's target
    /// folder (and those already selected), the source excluded.</summary>
    public IReadOnlyList<RelationCandidate> Candidates()
    {
        var definition = _view.Definition();
        var selected = _view.Selection().Paths;
        return Snapshot.Notes
            .Where(note => !note.Trashed && note.Path != SourcePath && (selected.Contains(note.Path) || AppleSchema.Eligible(note, definition)))
            .Select(note => new RelationCandidate(note.Path, note.Title, AppleText.Folder(note.Path)))
            .ToList();
    }

    /// <summary><c>plan(selected:unresolved:)</c>.</summary>
    public RelationPlan Plan(IEnumerable<string> selected, IEnumerable<string> unresolved) =>
        Plan(selected, unresolved, SchemaMaintenance.NewId);

    internal RelationPlan Plan(IEnumerable<string> selected, IEnumerable<string> unresolved, Func<string> newId)
    {
        var planner = new NoteMoves.RelationPlanner(_view, newId);
        var chosen = selected.ToHashSet(StringComparer.Ordinal);
        var retained = unresolved.ToHashSet(StringComparer.Ordinal);
        var references = _view.References();
        planner.Plan(chosen, retained, preserving: false);
        if (chosen.Count == 0 && retained.Count == 0 && references.Count == 0)
        {
            return new RelationPlan(Snapshot, []);
        }
        var changes = planner.Reads.Order(StringComparer.Ordinal).Select(path => new VaultFileChange(
            path, Snapshot.Notes.Find(note => note.Path == path)!.Content, planner.Notes[path].Content)).ToList();
        var schema = Snapshot.Object is null && planner.Schemas.Count == 0 ? null : planner.Schemas;
        changes.Add(new VaultFileChange(SchemaJson.Path, Snapshot.Text, SchemaJson.Result(Snapshot.Text, schema, dropEmptyWhenAbsent: true)));
        return new RelationPlan(Snapshot, changes);
    }

    /// <summary>Plans removing one stored value (MacWorkspace
    /// <c>prepareRelationRemoval</c>); <paramref name="removedPath"/> is the
    /// unlinked note, null for an unresolved reference.</summary>
    public RelationPlan PlanRemoval(string reference, out string? removedPath)
    {
        var (paths, unresolvedList) = _view.Selection();
        var selected = paths.ToHashSet(StringComparer.Ordinal);
        var unresolved = unresolvedList.ToHashSet(StringComparer.Ordinal);
        var found = _view.Matches(reference);
        removedPath = null;
        if (unresolved.Remove(reference))
        {
        }
        else if (found.Count == 1 && selected.Remove(found[0].Path))
        {
            removedPath = found[0].Path;
        }
        else
        {
            throw new NoteOperationException("This relation changed. Reload note information and try again.");
        }
        return Plan(selected, unresolved);
    }

    /// <summary>Links <paramref name="targetPath"/> again after the current
    /// notes (<c>undoRelationRemoval</c>).</summary>
    public RelationPlan PlanAdding(string targetPath, string title)
    {
        if (!Snapshot.Notes.Any(note => note.Path == targetPath && !note.Trashed))
        {
            throw new NoteOperationException($"“{title}” was moved, renamed or trashed. Link it again from {Name}.");
        }
        var (paths, unresolved) = _view.Selection();
        return Plan(paths.Append(targetPath), unresolved);
    }

    /// <summary><c>applyRelation</c>.</summary>
    public static void Apply(RelationPlan plan) => SchemaMaintenance.Apply(plan.Snapshot, plan.Changes);
}
