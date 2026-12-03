using System.Text;
using Zerus.Core.Bulk;

namespace Zerus.Core.Tests;

/// <summary>Ports the non-relation parts of native-ios/Tests/NativeBulkActionsTests.swift
/// and native-macos/Tests/MacNoteMovesTests.swift. Expected history bytes
/// follow Mac-written <c>.zerus/native-bulk-history.json</c> files
/// (JSONSerialization, pretty-printed, sorted keys, <c>%.17g</c> dates).</summary>
public sealed class BulkTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-bulk-{Guid.CreateVersion7()}");
    private int _ids;

    public BulkTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllBytes(Full(relative), Encoding.UTF8.GetBytes(text));
    }

    private string Read(string relative) => Encoding.UTF8.GetString(File.ReadAllBytes(Full(relative)));

    private bool Exists(string relative) => File.Exists(Full(relative));

    private BulkSnapshot Snapshot() => BulkSnapshot.Load(_root, Vault.Scan(_root));

    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    private BulkPlan Plan(BulkSnapshot snapshot, string[] paths, BulkMutation mutation) => snapshot.Plan(paths, mutation, Now, () => $"NEW-ID-{++_ids}");

    [Fact]
    public void DefinitionKeyMatchesMacReceipts()
    {
        // From a Mac-written receipt for this definition.
        var schema = new BulkSchema(Encoding.UTF8.GetBytes("""{"Work/Epics":[{"name":"Status","type":"list","listOptions":["Backlog","In Progress","Rejected","Done"],"listMultiple":false}]}"""));
        var definition = Assert.Single(schema.Effective("Work/Epics/Story.md"));
        Assert.Equal("302e009027c9563b0ff098520fdb66b6b87cf4870087f30b7bc126e5ef185905", definition.Key());
    }

    [Fact]
    public void PinWritesTheMacHistoryFormatAndUndoRestores()
    {
        Write("One.md", "---\nzerus-id: one\n---\n# One\nOriginal.");
        var plan = Plan(Snapshot(), ["One.md"], new BulkMutation(Pinned: true));
        Assert.False(Exists(BulkHistory.Path), "Review must not write its receipt");
        Assert.Equal(["One.md"], plan.ChangedNotes);
        BulkActions.Apply(_root, plan);
        Assert.Equal("---\nzerus-id: one\nzerus-pinned: true\n---\n# One\nOriginal.", Read("One.md"));
        var record = Assert.Single(Snapshot().Records);
        var expected = "{\n  \"records\" : [\n    {\n      \"boundaryVersion\" : 1,\n      \"date\" : 817646400,\n      \"entries\" : [\n        {\n          \"fields\" : [\n            {\n"
            + "              \"after\" : {\n                \"checkbox\" : {\n                  \"_0\" : true\n                }\n              },\n"
            + "              \"applied\" : true,\n              \"delta\" : [\n\n              ],\n              \"name\" : \"zerus-pinned\",\n"
            + "              \"operation\" : \"Set\",\n              \"relation\" : false\n            }\n          ],\n          \"stableID\" : \"one\",\n          \"title\" : \"One\"\n        }\n      ],\n"
            + $"      \"id\" : \"{record.Id.ToString("D").ToUpperInvariant()}\",\n      \"label\" : \"Pin notes\"\n    }}\n  ],\n  \"version\" : 1\n}}";
        Assert.Equal(expected, Read(BulkHistory.Path));
        Assert.Equal("Applied", record.Status);

        var undo = Snapshot().Transition(record.Id, undo: true, Now);
        Assert.Empty(undo.Issues);
        Assert.Equal("Undo “Pin notes”", undo.Label);
        BulkActions.Apply(_root, undo);
        // The removed flag had no value before: the key is removed again.
        Assert.Equal("---\nzerus-id: one\n---\n# One\nOriginal.", Read("One.md"));
        Assert.Equal("Undone", Assert.Single(Snapshot().Records).Status);
        Assert.Contains("\"applied\" : false", Read(BulkHistory.Path), StringComparison.Ordinal);
    }

    [Fact]
    public void ReviewedBatchUpdatesPropertiesAndUndoesFieldWiseAfterLaterEdits()
    {
        var a = "---\r\nOwner: \"Keep me\" # foreign comment\r\nLabels: [Original]\r\nScore: 1\r\n---\r\n# Alpha\r\n\r\nOriginal body.\r\n";
        var b = "---\nLabels: [Original]\nScore: 2\n---\n# Beta\nKeep Beta.";
        var invalid = "---\nScore: 1\nScore: 2\n---\n# Invalid\nDo not change.";
        Write("Projects/A.md", a);
        Write("Projects/B.md", b);
        Write("Projects/Invalid.md", invalid);
        Write(".zerus/properties.json", """{"Projects":[{"name":"Score","type":"number"},{"name":"Labels","type":"list","listMultiple":true,"listOptions":["Original","Blue","Green"]}],"foreign":{"keep":true}}""");
        var selected = new[] { "Projects/A.md", "Projects/B.md", "Projects/Invalid.md" };
        var mutation = new BulkMutation(true, true, [new BulkPropertyChange("Score", Value: BulkValue.FromNumber("8")), new BulkPropertyChange("Labels", BulkOperation.Add, BulkValue.FromList(["Blue", "blue"]))]);
        var plan = Plan(Snapshot(), selected, mutation);
        var issue = Assert.Single(plan.Issues);
        Assert.Contains("duplicate", issue.Reason, StringComparison.Ordinal);
        Assert.True(plan.HasChanges);
        // Any touched-file change after review rejects the entire batch.
        Write("Projects/B.md", b + "\nOutside during review.");
        Assert.Throws<NoteOperationException>(() => BulkActions.Apply(_root, plan));
        Assert.Equal(a, Read("Projects/A.md"));
        Assert.False(Exists(BulkHistory.Path));

        BulkActions.Apply(_root, Plan(Snapshot(), selected, mutation));
        var saved = Snapshot();
        var record = Assert.Single(saved.Records);
        Assert.Equal(2, record.Entries.Count);
        Assert.Equal(8, record.AppliedCount);
        Assert.Equal(invalid, Read("Projects/Invalid.md"));
        var alpha = Read("Projects/A.md");
        Assert.Equal("---\r\nOwner: \"Keep me\" # foreign comment\r\nLabels: [\"Original\", \"Blue\"]\r\nScore: 8\r\nzerus-id: \"new-id-3\"\r\nzerus-pinned: true\r\nzerus-archived: true\r\n---\r\n# Alpha\r\n\r\nOriginal body.\r\n", alpha);
        Assert.Contains("Keep Beta.", Read("Projects/B.md"), StringComparison.Ordinal);
        var labels = record.Entries[0].Fields.Single(field => field.Name == "Labels");
        Assert.Equal(["Blue"], labels.Delta);
        Assert.Equal(64, labels.DefinitionKey!.Length);

        // A later edit to Labels and the body.
        Write("Projects/A.md", alpha.Replace("Labels: [\"Original\", \"Blue\"]", "Labels: [\"Original\", \"Blue\", \"Green\"]", StringComparison.Ordinal) + "A later body edit.\r\n");
        var undo = Snapshot().Transition(record.Id, undo: true, Now);
        Assert.Empty(undo.Issues);
        BulkActions.Apply(_root, undo);
        var undone = Read("Projects/A.md");
        Assert.Equal(0, Assert.Single(Snapshot().Records).AppliedCount);
        Assert.Equal("---\r\nOwner: \"Keep me\" # foreign comment\r\nLabels: [\"Original\", \"Green\"]\r\nScore: 1\r\nzerus-id: \"new-id-3\"\r\n---\r\n# Alpha\r\n\r\nOriginal body.\r\nA later body edit.\r\n", undone);

        BulkActions.Apply(_root, Snapshot().Transition(record.Id, undo: false, Now));
        var redone = Read("Projects/A.md");
        Assert.Contains("Labels: [\"Original\", \"Green\", \"Blue\"]", redone, StringComparison.Ordinal);
        Assert.Contains("zerus-pinned: true", redone, StringComparison.Ordinal);
        Assert.Equal(8, Assert.Single(Snapshot().Records).AppliedCount);

        Write("Projects/A.md", redone.Replace("Score: 8", "Score: 77", StringComparison.Ordinal));
        var partial = Snapshot().Transition(record.Id, undo: true, Now);
        Assert.Contains("changed later", Assert.Single(partial.Issues).Reason, StringComparison.Ordinal);
        BulkActions.Apply(_root, partial);
        Assert.Equal(1, Assert.Single(Snapshot().Records).AppliedCount);
        var last = Read("Projects/A.md");
        Assert.Contains("Score: 77", last, StringComparison.Ordinal);
        Assert.DoesNotContain("zerus-pinned: true", last, StringComparison.Ordinal);
        // The foreign schema key is untouched.
        Assert.Contains("\"foreign\"", Read(".zerus/properties.json"), StringComparison.Ordinal);
    }

    [Fact]
    public void AlreadyAppliedNotesAreSkippedAndRelationsAreOffered()
    {
        Write("P/A.md", "---\nzerus-id: a\nzerus-pinned: true\n---\n# A\n");
        Write(".zerus/properties.json", """{"P":[{"name":"Link","type":"relation","relationMultiple":true}]}""");
        var plan = Plan(Snapshot(), ["P/A.md"], new BulkMutation(Pinned: true));
        Assert.Equal("Already has the requested values.", Assert.Single(plan.Issues).Reason);
        Assert.False(plan.HasChanges);
        Assert.Equal("Link", Assert.Single(Snapshot().CommonProperties(["P/A.md"])).Name);
        var empty = Plan(Snapshot(), ["P/A.md"], new BulkMutation(Properties: [new BulkPropertyChange("Link", BulkOperation.Clear)]));
        Assert.Equal("Already has the requested values.", Assert.Single(empty.Issues).Reason);
    }

    [Fact]
    public void HistoryKeepsUnchangedRecordsAndForeignKeysVerbatimAndRefusesFutureFormats()
    {
        var original = "{\n  \"foreign\" : \"Keep\",\n  \"records\" : [\n    {\n      \"boundaryVersion\" : 1,\n      \"date\" : 817650711.38143301,\n      \"entries\" : [\n        {\n          \"fields\" : [\n            {\n"
            + "              \"after\" : {\n                \"text\" : {\n                  \"_0\" : \"Done\"\n                }\n              },\n              \"applied\" : true,\n"
            + "              \"before\" : {\n                \"list\" : {\n                  \"_0\" : [\n                    \"a/b\"\n                  ]\n                }\n              },\n"
            + "              \"definitionKey\" : \"302e009027c9563b0ff098520fdb66b6b87cf4870087f30b7bc126e5ef185905\",\n              \"delta\" : [\n\n              ],\n"
            + "              \"name\" : \"Status\",\n              \"operation\" : \"Set\",\n              \"relation\" : false\n            }\n          ],\n"
            + "          \"stableID\" : \"716a3f11-b885-4f6e-976e-ee1cb634e239\",\n          \"title\" : \"Story\"\n        }\n      ],\n      \"future\" : 2.5,\n"
            + "      \"id\" : \"59ABD1C0-D507-412B-9438-6EAE055BFF91\",\n      \"label\" : \"Update properties\"\n    }\n  ],\n  \"version\" : 1\n}";
        var bytes = Encoding.UTF8.GetBytes(original);
        var records = BulkHistory.Read(bytes);
        Assert.Equal(["a/b"], records[0].Entries[0].Fields[0].Before!.Items);
        Assert.Equal(bytes, BulkHistory.Encode(records, bytes));
        records[0].Entries[0].Fields[0].Applied = false;
        var changed = Encoding.UTF8.GetString(BulkHistory.Encode(records, bytes));
        Assert.Contains("\"future\" : 2.5", changed, StringComparison.Ordinal);
        Assert.Contains("\"applied\" : false", changed, StringComparison.Ordinal);
        Assert.Contains("\"foreign\" : \"Keep\"", changed, StringComparison.Ordinal);

        Assert.Throws<NoteOperationException>(() => BulkHistory.Read(Encoding.UTF8.GetBytes("""{"version":2,"records":[],"foreign":"Keep"}""")));
    }

    [Fact]
    public void HistoryKeepsTheNewestTenRecordsOfTheLast90Days()
    {
        Write("One.md", "---\nzerus-id: one\n---\n# One\n");
        for (var index = 0; index < 12; index++)
        {
            BulkActions.Apply(_root, Plan(Snapshot(), ["One.md"], new BulkMutation(Pinned: index % 2 == 0)));
        }
        Assert.Equal(10, Snapshot().Records.Count);
        var later = Snapshot().Plan(["One.md"], new BulkMutation(Archived: true), Now.AddDays(91), () => "x");
        BulkActions.Apply(_root, later);
        Assert.Single(Snapshot().Records);
    }

    // ---- Reviewed multi-note moves (MacNoteMovesTests) ----

    [Fact]
    public void BatchMovesNumberCollisionsRecordReceiptsAndUndoRedo()
    {
        Write("Inbox/Plan.md", "---\nzerus-id: plan-a\n---\n# Plan A\n");
        Write("Other/Plan.md", "---\nzerus-id: plan-b\n---\n# Plan B\nSee [[Inbox/Plan.md|Plan A]].\n");
        Write("Projects/Plan.md", "# Existing\n");
        Write("Projects/Here.md", "# Here\n");
        var review = NoteMoveBatch.Prepare(_root, ["Other/Plan.md", "Inbox/Plan.md", "Projects/Here.md", "Missing.md"], "Projects");
        Assert.Equal([new NoteMove("Inbox/Plan.md", "Projects/Plan 2.md", "Plan A"), new NoteMove("Other/Plan.md", "Projects/Plan 3.md", "Plan B")], review.Moves);
        Assert.Equal(["Missing.md", "Projects/Here.md"], review.Skipped.Select(issue => issue.Path).Order(StringComparer.Ordinal));
        Assert.False(Exists("Projects/Plan 2.md"));

        var result = NoteMoveBatch.Apply(review);
        Assert.Equal(2, result.Moved.Count);
        Assert.Empty(result.Failed);
        Assert.False(Exists("Inbox/Plan.md"));
        Assert.Contains("[[zerus:plan-a|Plan A]]", Read("Projects/Plan 3.md"), StringComparison.Ordinal);
        var record = result.UndoRecord!;
        Assert.True(Exists(record.Path));
        var listing = NoteMoveBatch.History(_root);
        Assert.Empty(listing.Issues);
        Assert.Equal(record.Id, Assert.Single(listing.Records).Id);
        Assert.Equal(2, listing.Records[0].Moves.Count);

        var undo = NoteMoveBatch.PrepareHistory(_root, record.Id, undo: true);
        Assert.Equal("Undo", undo.Action);
        Assert.Contains(undo.NoteChanges, change => change.Path == "Other/Plan.md");
        NoteMoveBatch.ApplyHistory(undo);
        Assert.Equal("---\nzerus-id: plan-a\n---\n# Plan A\n", Read("Inbox/Plan.md"));
        Assert.Equal("---\nzerus-id: plan-b\n---\n# Plan B\nSee [[Inbox/Plan.md|Plan A]].\n", Read("Other/Plan.md"));
        Assert.False(Exists("Projects/Plan 2.md"));
        Assert.True(NoteMoveBatch.History(_root).Records[0].Undone);
        Assert.Throws<NoteOperationException>(() => NoteMoveBatch.PrepareHistory(_root, record.Id, undo: true));

        // An unrelated new note does not block Redo; an edit to a moved note does.
        Write("Unrelated.md", "# Unrelated\n");
        var redo = NoteMoveBatch.PrepareHistory(_root, record.Id, undo: false);
        NoteMoveBatch.ApplyHistory(redo);
        Assert.True(Exists("Projects/Plan 2.md"));
        Write("Projects/Plan 2.md", Read("Projects/Plan 2.md") + "Later work.\n");
        var blocked = Assert.Throws<NoteOperationException>(() => NoteMoveBatch.PrepareHistory(_root, record.Id, undo: true));
        Assert.Contains("later work", blocked.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BatchMoveStopsWhenANoteChangesAfterReview()
    {
        Write("A.md", "# A\n");
        Write("B.md", "# B\n");
        var review = NoteMoveBatch.Prepare(_root, ["A.md", "B.md"], "Done", path => path == "Nope.md");
        Write("C.md", "# New after review\n");
        var result = NoteMoveBatch.Apply(review);
        Assert.Empty(result.Moved);
        Assert.Equal(2, result.Failed.Count);
        Assert.Contains("changed after review", result.Failed[0].Reason, StringComparison.Ordinal);
        Assert.StartsWith("Not attempted", result.Failed[1].Reason, StringComparison.Ordinal);
        Assert.Null(result.UndoRecord);
        Assert.True(Exists("A.md"));

        var drafted = NoteMoveBatch.Prepare(_root, ["A.md"], "Done", path => path == "A.md");
        Assert.Empty(drafted.Moves);
        Assert.Contains("recovery draft", Assert.Single(drafted.Skipped).Reason, StringComparison.Ordinal);
    }
}
