using System.Text;
using Zerus.Core.Bulk;
using Zerus.Core.Properties;

namespace Zerus.Core.Tests;

/// <summary>
/// Ports of NativeBulkRelationBatchTests and the relation half of
/// NativeBulkActionsTests: bulk relation changes go through the two-sided
/// relation planner, and their receipts undo and redo at the transaction
/// boundary rather than at intermediate inverse values.
/// </summary>
public sealed class BulkRelationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-bulk-relations-{Guid.CreateVersion7()}");
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private int _ids;

    public BulkRelationTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllBytes(Full(relative), Encoding.UTF8.GetBytes(text));
    }

    private BulkSnapshot Snapshot() => BulkSnapshot.Load(_root, Vault.Scan(_root));

    private BulkPlan Plan(string[] paths, BulkMutation mutation) => Snapshot().Plan(paths, mutation, Now, () => $"new-{++_ids}");

    private List<string> References(string path, string name = "Related")
    {
        var note = Snapshot().Notes.Single(item => item.Path == path);
        return AppleSchema.Values(note, name);
    }

    /// <summary>A, B, C and D in Work with a paired self-relation; A ↔ B linked.</summary>
    private void Fixture(bool applyBatch = true)
    {
        foreach (var letter in new[] { "A", "B", "C", "D" })
        {
            Write($"Work/{letter}.md", $"---\nzerus-id: {letter.ToLowerInvariant()}\n---\n# {letter}\n\nBody {letter}.\n");
        }
        Write(".zerus/properties.json", """{"Work":[{"name":"Related","type":"relation","relationTypeKey":"Work","relationMultiple":true,"relationInverseName":"Related","relationPairId":"paired"}]}""");
        RelationSession.Apply(RelationSession.Load(_root, "Work/A.md", "Related").Plan(["Work/B.md"], []));
        Assert.Equal(["zerus:b|B"], References("Work/A.md"));
        Assert.Equal(["zerus:a|A"], References("Work/B.md"));
        if (!applyBatch) return;
        var plan = Plan(["Work/A.md", "Work/B.md"], new BulkMutation(Properties: [new BulkPropertyChange("Related", BulkOperation.Set, BulkValue.FromList(["zerus:c|C"]))]));
        Assert.Empty(plan.Issues);
        BulkActions.Apply(_root, plan);
    }

    [Fact]
    public void RelationsAreOfferedInBulkAndSetKeepsEveryInverse()
    {
        Fixture(applyBatch: false);
        Assert.Contains(Snapshot().CommonProperties(["Work/A.md", "Work/B.md"]), definition => definition.Name == "Related" && definition.Type == PropertyType.Relation);
        var plan = Plan(["Work/A.md", "Work/B.md"], new BulkMutation(Properties: [new BulkPropertyChange("Related", BulkOperation.Set, BulkValue.FromList(["zerus:c|C"]))]));
        Assert.Empty(plan.Issues);
        Assert.Contains("Work/C.md", plan.ChangedNotes);
        BulkActions.Apply(_root, plan);
        Assert.Equal(["zerus:c|C"], References("Work/A.md"));
        Assert.Equal(["zerus:c|C"], References("Work/B.md"));
        Assert.Equal(["zerus:a|A", "zerus:b|B"], References("Work/C.md").Order(StringComparer.Ordinal));
        var record = Assert.Single(Snapshot().Records);
        Assert.All(record.Entries.SelectMany(entry => entry.Fields), field => Assert.True(field.Relation));
        // The receipt keeps each note's pre-batch value, not the intermediate one.
        Assert.Equal(["zerus:b|B"], record.Entries.Single(entry => entry.StableId == "a").Fields[0].Before!.Selections);
        Assert.Equal(["zerus:a|A"], record.Entries.Single(entry => entry.StableId == "b").Fields[0].Before!.Selections);
    }

    [Fact]
    public void UndoAndRedoRestoreBothInitiallyRelatedSelectedNotes()
    {
        Fixture();
        var receipt = Snapshot().Records[0];
        var undo = Snapshot().Transition(receipt.Id, undo: true, Now);
        Assert.Empty(undo.Issues);
        BulkActions.Apply(_root, undo);
        Assert.Equal(["zerus:b|B"], References("Work/A.md"));
        Assert.Equal(["zerus:a|A"], References("Work/B.md"));
        Assert.Empty(References("Work/C.md"));
        Assert.Equal(0, Snapshot().Records[0].AppliedCount);
        var redo = Snapshot().Transition(receipt.Id, undo: false, Now);
        Assert.Empty(redo.Issues);
        BulkActions.Apply(_root, redo);
        Assert.Equal(["zerus:c|C"], References("Work/A.md"));
        Assert.Equal(["zerus:c|C"], References("Work/B.md"));
        Assert.Equal(2, Snapshot().Records[0].AppliedCount);
    }

    [Fact]
    public void UndoRetainsALaterRelationEditWhileRestoringTheUnchangedPeer()
    {
        Fixture();
        var id = Snapshot().Records[0].Id;
        RelationSession.Apply(RelationSession.Load(_root, "Work/B.md", "Related").Plan(["Work/D.md"], []));
        var undo = Snapshot().Transition(id, undo: true, Now);
        Assert.Contains("changed later", Assert.Single(undo.Issues).Reason, StringComparison.Ordinal);
        BulkActions.Apply(_root, undo);
        Assert.Equal(["zerus:b|B"], References("Work/A.md"));
        var retained = References("Work/B.md");
        Assert.Contains("zerus:d|D", retained);
        Assert.Contains("zerus:a|A", retained);
        Assert.DoesNotContain("zerus:c|C", retained);
        Assert.Equal(1, Snapshot().Records[0].AppliedCount);
    }

    [Fact]
    public void AddAndRemoveChangeOnlyTheDeltaAndUndoReversesIt()
    {
        Fixture(applyBatch: false);
        var add = Plan(["Work/A.md", "Work/D.md"], new BulkMutation(Properties: [new BulkPropertyChange("Related", BulkOperation.Add, BulkValue.FromList(["zerus:c|C"]))]));
        Assert.Empty(add.Issues);
        BulkActions.Apply(_root, add);
        Assert.Equal(["zerus:b|B", "zerus:c|C"], References("Work/A.md"));
        Assert.Equal(["zerus:c|C"], References("Work/D.md"));
        Assert.Equal(["zerus:a|A", "zerus:d|D"], References("Work/C.md").Order(StringComparer.Ordinal));
        var added = Snapshot().Records[0];
        Assert.All(added.Entries.SelectMany(entry => entry.Fields), field => Assert.Equal(["zerus:c|C"], field.Delta));

        var remove = Plan(["Work/A.md", "Work/D.md"], new BulkMutation(Properties: [new BulkPropertyChange("Related", BulkOperation.Remove, BulkValue.FromList(["zerus:c|C"]))]));
        Assert.Empty(remove.Issues);
        BulkActions.Apply(_root, remove);
        Assert.Equal(["zerus:b|B"], References("Work/A.md"));
        Assert.Empty(References("Work/D.md"));
        Assert.Empty(References("Work/C.md"));

        var undo = Snapshot().Transition(Snapshot().Records[0].Id, undo: true, Now);
        Assert.Empty(undo.Issues);
        BulkActions.Apply(_root, undo);
        Assert.Equal(["zerus:b|B", "zerus:c|C"], References("Work/A.md"));
        Assert.Equal(["zerus:a|A", "zerus:d|D"], References("Work/C.md").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AMissingTargetIsRefusedAndTheInverseDefinitionIsCreatedInTheSameTransaction()
    {
        Write("Projects/Alpha.md", "---\nzerus-id: alpha\n---\n# Alpha\n");
        Write("People/Ana.md", "---\nzerus-id: ana\n---\n# Ana\n");
        Write(".zerus/properties.json", """{"Projects":[{"name":"Contacts","type":"relation","relationTypeKey":"People","relationMultiple":true}]}""");
        var missing = Plan(["Projects/Alpha.md"], new BulkMutation(Properties: [new BulkPropertyChange("Contacts", BulkOperation.Add, BulkValue.FromList(["Nobody"]))]));
        Assert.Equal("A requested relation target is missing or ambiguous.", Assert.Single(missing.Issues).Reason);
        Assert.False(missing.HasChanges);

        var plan = Plan(["Projects/Alpha.md"], new BulkMutation(Properties: [new BulkPropertyChange("Contacts", BulkOperation.Add, BulkValue.FromList(["Ana"]))]));
        Assert.Empty(plan.Issues);
        BulkActions.Apply(_root, plan);
        Assert.Equal(["zerus:ana|Ana"], References("Projects/Alpha.md", "Contacts"));
        var schema = File.ReadAllText(Full(".zerus/properties.json"));
        Assert.Contains("\"People\"", schema, StringComparison.Ordinal);
        Assert.Contains("relationPairId", schema, StringComparison.Ordinal);
        var inverse = Snapshot().Schema.Effective("People/Ana.md").Single(definition => definition.Type == PropertyType.Relation);
        Assert.Equal(["zerus:alpha|Alpha"], References("People/Ana.md", inverse.Name));

        var undo = Snapshot().Transition(Snapshot().Records[0].Id, undo: true, Now);
        Assert.Empty(undo.Issues);
        BulkActions.Apply(_root, undo);
        Assert.Empty(References("Projects/Alpha.md", "Contacts"));
        Assert.Empty(References("People/Ana.md", inverse.Name));
    }
}
