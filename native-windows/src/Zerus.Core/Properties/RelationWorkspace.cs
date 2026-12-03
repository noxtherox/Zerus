namespace Zerus.Core.Properties;

/// <summary>
/// The in-memory workspace the Apple relation migrations compose changes in
/// (<c>NativeRelationDefinitionMigration</c> and <c>NativeRelationMaintenance</c>):
/// notes, the schema object and every path read. Each relation field is
/// re-planned with the ported <c>NativeRelationPlanner</c>
/// (<see cref="NoteMoves.RelationPlanner"/>) and its result consumed here.
/// Only the final reviewed batch reaches disk.
/// </summary>
internal sealed class RelationWorkspace
{
    private readonly Func<string> _newId;

    public RelationWorkspace(SchemaSnapshot snapshot, Func<string> newId)
    {
        Snapshot = snapshot;
        Notes = snapshot.Notes.ToList();
        Schema = snapshot.Object is null ? null : SchemaJson.Clone(snapshot.Object);
        _newId = newId;
    }

    public SchemaSnapshot Snapshot { get; }

    public List<AppleNote> Notes { get; }

    /// <summary>The current schema object; null while no file exists.</summary>
    public Dictionary<string, object?>? Schema { get; set; }

    public HashSet<string> Reads { get; } = new(StringComparer.Ordinal);

    /// <summary><c>object()</c>: a copy of the current schema to edit.</summary>
    public Dictionary<string, object?> Object() => SchemaJson.Clone(Schema);

    public void Store(Dictionary<string, object?> value) => Schema = value;

    public int IndexOf(string path) => Notes.FindIndex(note => note.Path == path);

    public AppleNote Note(string path) => Notes[IndexOf(path)];

    public void SetContent(string path, string content)
    {
        var index = IndexOf(path);
        Notes[index] = Notes[index].WithContent(content);
    }

    /// <summary><c>checkedEffective(notePath:)</c> against the current schema.</summary>
    public List<AppleDefinition> CheckedEffective(string path) => AppleSchema.CheckedEffective(path, Schema);

    /// <summary>Plans one relation field (<c>NativeRelationSnapshot.plan</c>)
    /// and consumes its notes and schema.</summary>
    public void Reconcile(string path, string name, bool clearing)
    {
        var view = new NoteMoves.RelationView(Notes.ToList(), Schema, path, name);
        var (paths, unresolved) = view.Selection();
        var planner = new NoteMoves.RelationPlanner(view, _newId);
        planner.Plan(
            clearing ? [] : paths,
            clearing ? [] : unresolved.ToHashSet(StringComparer.Ordinal),
            preserving: !clearing);
        // An empty field returns before reading anything; its schema is an unchanged copy.
        foreach (var read in planner.Reads)
        {
            SetContent(read, planner.Notes[read].Content);
            Reads.Add(read);
        }
        if (Schema is not null || planner.Schemas.Count > 0)
        {
            Schema = planner.Schemas;
        }
    }

    /// <summary>Exact note changes for every read path, sorted, with the
    /// snapshot's text before and the workspace's after.</summary>
    public List<VaultFileChange> NoteChanges(Func<string, bool>? include = null) =>
        Reads.Where(path => include?.Invoke(path) ?? true).Order(StringComparer.Ordinal).Select(path => new VaultFileChange(
            path,
            Snapshot.Notes.Find(note => note.Path == path)?.Content,
            Notes.Find(note => note.Path == path)?.Content)).ToList();
}
