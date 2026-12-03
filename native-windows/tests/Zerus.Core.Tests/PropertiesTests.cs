using Zerus.Core.Properties;

namespace Zerus.Core.Tests;

/// <summary>
/// Folder property schemas, paired relations, relation repair and the
/// properties pane layout. Cases and expected bytes follow
/// native-ios/Tests/NativeRelationTests.swift, NativeRelationDefinitionTests.swift,
/// native-macos/Tests/MacSchemaMaintenanceTests.swift, MacRelationRepairTests.swift
/// and MacWorkspaceTests (properties pane).
/// </summary>
public sealed class PropertiesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-properties-{Guid.CreateVersion7()}");
    private int _ids;

    public PropertiesTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllBytes(Full(relative), NoteEdit.Utf8.GetBytes(text));
    }

    private void WriteAll(params (string Path, string Text)[] files)
    {
        foreach (var (path, text) in files) Write(path, text);
    }

    private string Read(string relative) => VaultFiles.ReadText(Full(relative));

    private string NextId() => $"00000000-0000-4000-8000-{++_ids:D12}";

    private SchemaSnapshot Snapshot() => SchemaSnapshot.Load(_root);

    private RelationSession Relation(string path, string name) => RelationSession.Load(Snapshot(), path, name);

    private void ApplyRelation(string path, string name, string[] selected, string[] unresolved) =>
        RelationSession.Apply(Relation(path, name).Plan(selected, unresolved, NextId));

    private SchemaReview Review(string owner, string? original, FolderProperty? definition) =>
        SchemaMaintenance.Prepare(Snapshot(), owner, original, definition, NextId);

    private static Dictionary<string, object?> Json(string text) => (Dictionary<string, object?>)AppleJson.Parse(NoteEdit.Utf8.GetBytes(text))!;

    private static List<Dictionary<string, object?>> Owned(Dictionary<string, object?> schema, string owner) => AppleJson.Objects(schema[owner])!;

    private static List<string> Values(string content, string name) => AppleSchema.Values(new AppleNote("note.md", content), name);

    private static FolderProperty Form(FolderProperty definition) => FolderProperty.FromForm(definition.Owner, definition.Name, definition.Type,
        definition.Choices.Count > 0 ? definition.Choices : [""], definition.Type == PropertyType.Relation ? definition.RelationMultiple : definition.Multiple,
        definition.RelationTypeKey ?? string.Empty, definition.Hidden, definition.RelationInverseHidden);

    // ---- NativeRelationTests ----

    [Fact]
    public void LegacyRelationCreatesHiddenNonCollidingInverseAndUnlinksBothSides()
    {
        var schema = """{"futureMetadata":{"keep":7},"Unrelated":{"unsupported":true},"Work/Tasks":[{"name":"Epic","type":"relation","relationTypeKey":"Work/Epics","relationInverseHidden":true,"futureFlag":{"keep":true}}],"Work/Epics":[{"name":"Tasks","type":"relation","relationTypeKey":"Work/Other","relationMultiple":false},{"name":"Tasks 2","type":"text"}]}""";
        var a = "---\r\n# foreign comment\r\nzerus-id: task-a\r\nForeign:\r\n  nested: [one, two]\r\n---\r\n# Task A\r\n\r\nA **body** with a table.\r\n| A | B |\r\n| - | - |\r\n| α | β |\r\n";
        var b = "---\nzerus-id: epic-b\nTasks: 'zerus:other|Other task' # keep occupied inverse\nTasks 2: foreign value\n---\n# Epic B\n\nBody stays.\n";
        var c = "---\nzerus-id: epic-c\n---\n# Epic C\n\nChild folder body.\n";
        WriteAll((".zerus/properties.json", schema), ("Work/Tasks/A.md", a), ("Work/Epics/B.md", b), ("Work/Epics/Sub/C.md", c));
        ApplyRelation("Work/Tasks/A.md", "Epic", ["Work/Epics/B.md"], []);
        Assert.Equal(a.Replace("---\r\n# Task A", "Epic: \"zerus:epic-b|Epic B\"\r\n---\r\n# Task A"), Read("Work/Tasks/A.md"));
        Assert.Equal(b.Replace("---\n# Epic B", "Tasks 3: [\"zerus:task-a|Task A\"]\n---\n# Epic B"), Read("Work/Epics/B.md"));
        var schemaAfter = Read(".zerus/properties.json");
        var pair = NextIdAt(1);
        Assert.Equal(
            "{\n  \"futureMetadata\" : {\n    \"keep\" : 7\n  },\n  \"Unrelated\" : {\n    \"unsupported\" : true\n  },\n"
            + "  \"Work/Epics\" : [\n    {\n      \"name\" : \"Tasks\",\n      \"relationMultiple\" : false,\n      \"relationTypeKey\" : \"Work/Other\",\n      \"type\" : \"relation\"\n    },\n"
            + "    {\n      \"name\" : \"Tasks 2\",\n      \"type\" : \"text\"\n    },\n"
            + $"    {{\n      \"name\" : \"Tasks 3\",\n      \"relationHidden\" : true,\n      \"relationMultiple\" : true,\n      \"relationPairId\" : \"{pair}\",\n      \"relationTypeKey\" : \"Work/Tasks\",\n      \"type\" : \"relation\"\n    }}\n  ],\n"
            + $"  \"Work/Tasks\" : [\n    {{\n      \"futureFlag\" : {{\n        \"keep\" : true\n      }},\n      \"name\" : \"Epic\",\n      \"relationInverseHidden\" : true,\n      \"relationPairId\" : \"{pair}\",\n      \"relationTypeKey\" : \"Work/Epics\",\n      \"type\" : \"relation\"\n    }}\n  ]\n}}",
            schemaAfter);
        var modified = File.GetLastWriteTimeUtc(Full(".zerus/properties.json"));
        ApplyRelation("Work/Tasks/A.md", "Epic", ["Work/Epics/Sub/C.md"], []);
        Assert.Equal(b, Read("Work/Epics/B.md"));
        Assert.Equal(c.Replace("---\n# Epic C", "Tasks 3: [\"zerus:task-a|Task A\"]\n---\n# Epic C"), Read("Work/Epics/Sub/C.md"));
        Assert.Equal(schemaAfter, Read(".zerus/properties.json"));
        Assert.Equal(modified, File.GetLastWriteTimeUtc(Full(".zerus/properties.json")));
        ApplyRelation("Work/Tasks/A.md", "Epic", [], []);
        Assert.Equal(a, Read("Work/Tasks/A.md"));
        Assert.Equal(c, Read("Work/Epics/Sub/C.md"));
    }

    private static string NextIdAt(int index) => $"00000000-0000-4000-8000-{index:D12}";

    [Fact]
    public void PairedInverseRetainsOtherLinksAndRejectsStaleNotesAndSchemas()
    {
        var schema = """{"Tasks":[{"name":"Epic","type":"relation","relationTypeKey":"Epics","relationPairId":"shared-pair"}],"Epics":[{"name":"Tasks","type":"relation","relationTypeKey":"Tasks","relationPairId":"shared-pair","relationMultiple":false,"foreignSetting":42}]}""";
        var a = "---\nzerus-id: t1\n---\n# Task One\nBody one.\n";
        var b = "---\nzerus-id: e1\nTasks: [\"zerus:t2|Task Two\", \"zerus:t3|Task Three\"]\n---\n# Epic One\nBody epic.\n";
        WriteAll((".zerus/properties.json", schema), ("Tasks/A.md", a), ("Epics/B.md", b), ("Tasks/Other.md", "---\nzerus-id: t2\n---\n# Task Two\n"), ("Tasks/Third.md", "---\nzerus-id: t3\n---\n# Task Three\n"));
        var plan = Relation("Tasks/A.md", "Epic").Plan(["Epics/B.md"], [], NextId);
        Write("Epics/B.md", b + "An outside paragraph.\n");
        var error = Assert.Throws<NoteOperationException>(() => RelationSession.Apply(plan));
        Assert.Contains("changed outside", error.Message);
        Assert.Equal(a, Read("Tasks/A.md"));
        Assert.Equal(schema, Read(".zerus/properties.json"));
        Write("Epics/B.md", b);
        Write(".zerus/properties.json", schema + "\n");
        error = Assert.Throws<NoteOperationException>(() => RelationSession.Apply(plan));
        Assert.Contains("properties.json changed outside", error.Message);
        Assert.Equal(a, Read("Tasks/A.md"));
        Assert.Equal(b, Read("Epics/B.md"));
        ApplyRelation("Tasks/A.md", "Epic", ["Epics/B.md"], []);
        Assert.Contains("Tasks: [\"zerus:t2|Task Two\", \"zerus:t3|Task Three\", \"zerus:t1|Task One\"]\n", Read("Epics/B.md"));
        var promoted = Json(Read(".zerus/properties.json"));
        var definitions = Owned(promoted, "Epics");
        Assert.Equal(true, definitions[0]["relationMultiple"]);
        Assert.Equal(new AppleJsonNumber("42"), definitions[0]["foreignSetting"]);
        // Older clients may have kept multiple values on a single-note inverse.
        definitions[0]["relationMultiple"] = false;
        Write(".zerus/properties.json", AppleJson.Write(promoted, pretty: false));
        ApplyRelation("Tasks/A.md", "Epic", [], []);
        Assert.Equal(b, Read("Epics/B.md"));
    }

    [Fact]
    public void LegacyIdentifiersUnknownReferencesAndEligibilityStayProtected()
    {
        var schema = """{"Tasks":[{"name":"Related","type":"relation","relationTypeKey":"Epics","relationMultiple":true}],"Tasks/Child":[{"name":"Related","type":"relation","relationTypeKey":"Other","relationMultiple":false}]}""";
        WriteAll((".zerus/properties.json", schema), ("Tasks/A.md", "---\nRelated: [\"Missing note\"]\n---\n# Legacy task\n"), ("Epics/B.md", "# Legacy epic\n"),
            ("Other/X.md", "# Other\n"), ("Tasks/Child/C.md", "# Child task\n"), (".trash/Epics/Deleted.md", "# Deleted epic\n"));
        var session = Relation("Tasks/A.md", "Related");
        Assert.Equal(["Missing note"], session.Selection().Unresolved);
        Assert.DoesNotContain(session.Candidates(), candidate => candidate.Path is "Other/X.md" or "Tasks/A.md" or ".trash/Epics/Deleted.md");
        foreach (var path in new[] { "Other/X.md", "Tasks/A.md", ".trash/Epics/Deleted.md" })
        {
            Assert.Throws<NoteOperationException>(() => session.Plan([path], ["Missing note"], NextId));
        }
        RelationSession.Apply(session.Plan(["Epics/B.md"], ["Missing note"], NextId));
        var a = Read("Tasks/A.md");
        var b = Read("Epics/B.md");
        Assert.Equal($"---\nRelated: [\"zerus:{NextIdAt(3)}|Legacy epic\", \"Missing note\"]\nzerus-id: \"{NextIdAt(2)}\"\n---\n# Legacy task\n", a);
        Assert.Equal($"---\nzerus-id: \"{NextIdAt(3)}\"\nTasks: [\"zerus:{NextIdAt(2)}|Legacy task\"]\n---\n# Legacy epic\n", b);
        var child = Relation("Tasks/Child/C.md", "Related");
        Assert.Equal("Tasks/Child", child.Definition.Owner);
        Assert.Throws<NoteOperationException>(() => child.Plan(["Epics/B.md"], [], NextId));
        var identityPlan = Relation("Tasks/A.md", "Related").Plan(["Epics/B.md"], ["Missing note"], NextId);
        Write("Epics/Duplicate.md", $"---\nzerus-id: {NextIdAt(3)}\n---\n# Another epic\n");
        Assert.Throws<NoteOperationException>(() => Relation("Tasks/A.md", "Related").Plan(["Epics/B.md"], [], NextId));
        var error = Assert.Throws<NoteOperationException>(() => RelationSession.Apply(identityPlan));
        Assert.Contains("added, moved or renamed", error.Message);
    }

    [Fact]
    public void RemovalAndUndoRelinkBothSides()
    {
        var schema = """{"Tasks":[{"name":"Epic","type":"relation","relationTypeKey":"Epics","relationPairId":"pair"}],"Epics":[{"name":"Tasks","type":"relation","relationTypeKey":"Tasks","relationPairId":"pair","relationMultiple":true}]}""";
        var a = "---\nzerus-id: t1\n---\n# Task One\n";
        var b = "---\nzerus-id: e1\nTasks: [\"zerus:t9|Other\"]\n---\n# Epic One\n";
        WriteAll((".zerus/properties.json", schema), ("Tasks/A.md", a), ("Epics/B.md", b));
        ApplyRelation("Tasks/A.md", "Epic", ["Epics/B.md"], []);
        var linkedA = Read("Tasks/A.md");
        var linkedB = Read("Epics/B.md");
        Assert.Equal("---\nzerus-id: t1\nEpic: \"zerus:e1|Epic One\"\n---\n# Task One\n", linkedA);
        var session = Relation("Tasks/A.md", "Epic");
        var target = Assert.Single(session.Targets());
        Assert.Equal(("Epic One", "Epics/B.md"), (target.Title, target.Path));
        var removal = session.PlanRemoval(target.Reference, out var removed);
        Assert.Equal("Epics/B.md", removed);
        Assert.Equal(["Epics/B.md", "Tasks/A.md"], removal.ChangedNotes.Order(StringComparer.Ordinal));
        RelationSession.Apply(removal);
        Assert.Equal(a, Read("Tasks/A.md"));
        Assert.Equal(b, Read("Epics/B.md"));
        RelationSession.Apply(Relation("Tasks/A.md", "Epic").PlanAdding("Epics/B.md", "Epic One"));
        Assert.Equal(linkedA, Read("Tasks/A.md"));
        Assert.Equal(linkedB, Read("Epics/B.md"));
    }

    // ---- NativeRelationDefinitionTests ----

    [Fact]
    public void DefinitionRenameVisibilityAndConstraintsPreserveLinksAndChildOverrides()
    {
        var schema = """{"metadata":{"future":true},"Unrelated":{"futureFormat":true},"Tasks":[{"name":"Epics","type":"relation","relationMultiple":true,"relationTypeKey":"Epics","relationPairId":"pair-one","custom":42}],"Tasks/Child":[{"name":"Epics","type":"relation","relationPairId":"child-pair","relationTypeKey":"Epics"}],"Epics":[{"name":"Tasks","type":"relation","relationMultiple":true,"relationPairId":"pair-one","custom":"inverse"}]}""";
        var source = "---\r\n# Foreign header\r\nzerus-id: task\r\nEpics: [\"zerus:one|One\", \"zerus:two|Two\"] # preserve comment\r\nForeign:\r\n  nested: true\r\n---\r\n# Task\r\n\r\nA **body**.\r\n";
        var child = "---\nzerus-id: child\nEpics: zerus:one|One\n---\n# Child\n";
        var one = "---\nzerus-id: one\nTasks: [\"zerus:task|Task\", \"zerus:other|Other\"]\n---\n# One\n";
        var two = "---\nzerus-id: two\nTasks: [\"zerus:task|Task\"]\n---\n# Two\n";
        WriteAll((".zerus/properties.json", schema), ("Tasks/A.MD", source), ("Tasks/Child/C.md", child), ("Tasks/Other.md", "---\nzerus-id: other\n---\n# Other\n"),
            ("Epics/One.md", one), ("Epics/Two.md", two), ("Unrelated/X.md", "# Foreign format\n"));
        var definition = new FolderProperty("Initiatives", PropertyType.Relation, "Tasks", RelationTypeKey: "New folder", RelationMultiple: false, RelationPairId: "untrusted-form-value", RelationInverseHidden: true);
        var review = Review("Tasks", "Epics", definition);
        Assert.Equal(2, review.AffectedCount);
        Assert.Contains(review.NoteChanges, change => change.Path == "Tasks/A.MD");
        SchemaMaintenance.Apply(review);
        Assert.Equal(source.Replace("Epics:", "Initiatives:"), Read("Tasks/A.MD"));
        Assert.Equal(child, Read("Tasks/Child/C.md"));
        Assert.Equal(one, Read("Epics/One.md"));
        Assert.Equal(two, Read("Epics/Two.md"));
        var after = Snapshot();
        var definitions = after.Definitions("Tasks");
        Assert.Equal("pair-one", definitions[0].RelationPairId);
        Assert.False(definitions[0].RelationMultiple);
        Assert.Equal("New folder", definitions[0].RelationTypeKey);
        Assert.True(after.Definitions("Epics")[0].Hidden);
        var json = Json(Read(".zerus/properties.json"));
        Assert.Equal(true, ((Dictionary<string, object?>)json["metadata"]!)["future"]);
        Assert.Equal(new AppleJsonNumber("42"), Owned(json, "Tasks")[0]["custom"]);
        Assert.Equal("inverse", Owned(json, "Epics")[0]["custom"]);
        Assert.Equal(["Epics/One.md", "Epics/Two.md"], Relation("Tasks/A.MD", "Initiatives").Selection().Paths.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void CreateOverrideAndDeleteReconcileBothPairsAndInheritance()
    {
        var schema = """{"Tasks":[{"name":"Epic","type":"relation","relationTypeKey":"Epics","relationPairId":"parent-pair"}],"Tasks/Protected":[{"name":"Epic","type":"relation","relationTypeKey":"Epics","relationPairId":"parent-pair"}],"Epics":[{"name":"Tasks","type":"relation","relationMultiple":true,"relationPairId":"parent-pair"}]}""";
        var source = "---\nzerus-id: child\nEpic: zerus:one|One\n---\n# Child\nOriginal child body.\n";
        var target = "---\nzerus-id: one\nTasks: [\"zerus:child|Child\", \"zerus:other|Other\", \"zerus:protected|Protected\"]\n---\n# One\nOriginal epic body.\n";
        var @protected = "---\nzerus-id: protected\nEpic: zerus:one|One\n---\n# Protected\n";
        WriteAll((".zerus/properties.json", schema), ("Tasks/Child/A.md", source), ("Tasks/Protected/P.md", @protected),
            ("Tasks/Other.md", "---\nzerus-id: other\nEpic: zerus:one|One\n---\n# Other\n"), ("Epics/One.md", target));
        SchemaMaintenance.Apply(Review("Tasks/Child", null, new FolderProperty("Epic", PropertyType.Relation, "Tasks/Child", RelationTypeKey: "Epics", RelationInverseHidden: true)));
        var overridden = Snapshot();
        var childDefinition = overridden.Definitions("Tasks/Child")[0];
        Assert.NotEqual("parent-pair", childDefinition.RelationPairId);
        Assert.NotNull(childDefinition.RelationPairId);
        var inverse = overridden.Definitions("Epics").Single(item => item.RelationPairId == childDefinition.RelationPairId);
        Assert.True(inverse.Hidden);
        Assert.Equal(["zerus:other|Other", "zerus:protected|Protected"], Values(Read("Epics/One.md"), "Tasks"));
        Assert.Equal(["zerus:child|Child"], Values(Read("Epics/One.md"), inverse.Name));
        SchemaMaintenance.Apply(Review("Tasks/Child", "Epic", null));
        Assert.Equal(["zerus:child|Child", "zerus:other|Other", "zerus:protected|Protected"], Values(Read("Epics/One.md"), "Tasks").Order(StringComparer.Ordinal));
        Assert.Empty(Values(Read("Epics/One.md"), inverse.Name));
        var sourceAfter = Read("Tasks/Child/A.md");
        Assert.Equal("# Child\nOriginal child body.\n", new AppleNote("a.md", sourceAfter).Body);
        Assert.Equal(["zerus:one|One"], Values(sourceAfter, "Epic"));
        SchemaMaintenance.Apply(Review("Tasks", "Epic", null));
        var deleted = Read("Tasks/Child/A.md");
        Assert.Null(new AppleFrontmatter(deleted).Entry("Epic"));
        Assert.Equal("# Child\nOriginal child body.\n", new AppleNote("a.md", deleted).Body);
        Assert.Equal(["zerus:protected|Protected"], Values(Read("Epics/One.md"), "Tasks"));
        Assert.Equal(@protected, Read("Tasks/Protected/P.md"));
        Assert.Equal("# One\nOriginal epic body.\n", new AppleNote("a.md", Read("Epics/One.md")).Body);
        var reopened = Snapshot();
        Assert.Empty(reopened.Definitions("Tasks"));
        Assert.Equal(2, reopened.Definitions("Epics").Count);
    }

    [Fact]
    public void DefinitionReviewRejectsStaleFilesAndHiddenRenameCollisionsWithoutPartialWrites()
    {
        var schema = """{"Tasks":[{"name":"Epic","type":"relation","relationTypeKey":"Epics","relationPairId":"pair"}],"Tasks/Child":[{"name":"Initiative","type":"text"}],"Epics":[{"name":"Tasks","type":"relation","relationMultiple":true,"relationPairId":"pair"}]}""";
        var source = "---\nzerus-id: task\nEpic: zerus:one|One\n---\n# Task\n";
        var target = "---\nzerus-id: one\nTasks: [\"zerus:task|Task\"]\n---\n# One\n";
        WriteAll((".zerus/properties.json", schema), ("Tasks/Child/A.md", source), ("Epics/One.md", target));
        var error = Assert.Throws<NoteOperationException>(() => Review("Tasks", "Epic", new FolderProperty("Initiative", PropertyType.Relation, "Tasks")));
        Assert.Contains("overrides Initiative", error.Message);
        var plan = Review("Tasks", "Epic", new FolderProperty("Program", PropertyType.Relation, "Tasks", RelationTypeKey: "Epics"));
        Write("Epics/One.md", target + "Outside edit.\n");
        error = Assert.Throws<NoteOperationException>(() => SchemaMaintenance.Apply(plan));
        Assert.Contains("changed outside", error.Message);
        Assert.Equal(source, Read("Tasks/Child/A.md"));
        Assert.Equal(schema, Read(".zerus/properties.json"));
        Write("Epics/One.md", target);
        Write(".zerus/properties.json", schema + "\n");
        error = Assert.Throws<NoteOperationException>(() => SchemaMaintenance.Apply(plan));
        Assert.Contains("properties.json changed outside", error.Message);
        Assert.Equal(source, Read("Tasks/Child/A.md"));
    }

    [Fact]
    public void ConvertingRelationToOrdinaryPropertyPreservesValuesAndOverrides()
    {
        var schema = """{"metadata":{"future":true},"Work":[{"name":"Related","type":"relation","relationTypeKey":"Targets","relationMultiple":true,"relationPairId":"pair","relationHidden":true,"custom":42}],"Work/Child":[{"name":"Related","type":"relation","relationTypeKey":"Targets","relationPairId":"pair"}],"Targets":[{"name":"Work","type":"relation","relationMultiple":true,"relationPairId":"pair","custom":"inverse"}]}""";
        var source = "---\r\n# Foreign header\r\nzerus-id: work\r\nRelated: [\"zerus:target|Target\", \"Missing note\"] # keep this comment\r\nForeign:\r\n  nested: true\r\n---\r\n# Work\r\n\r\nOriginal **writing**.\r\n";
        var child = "---\nzerus-id: child\nRelated: zerus:target|Target\n---\n# Child\n";
        var target = "---\nzerus-id: target\nWork: [\"zerus:work|Work\", \"zerus:child|Child\"]\n---\n# Target\nUnchanged target writing.\n";
        WriteAll((".zerus/properties.json", schema), ("Work/A.MD", source), ("Work/Child/C.md", child), ("Targets/T.md", target));
        var converted = new FolderProperty("References", PropertyType.Text, "Work");
        var plan = Review("Work", "Related", converted);
        Assert.Equal(["Targets/T.md", "Work/A.MD"], plan.NoteChanges.Select(change => change.Path).Order(StringComparer.Ordinal));
        Assert.Equal(1, plan.AffectedCount);
        Assert.Equal(source, Read("Work/A.MD"));
        var outside = target + "Outside edit.\n";
        Write("Targets/T.md", outside);
        Assert.Throws<NoteOperationException>(() => SchemaMaintenance.Apply(plan));
        Assert.Equal(source, Read("Work/A.MD"));
        Assert.Equal(schema, Read(".zerus/properties.json"));
        SchemaMaintenance.Apply(Review("Work", "Related", converted));
        Assert.Equal(source.Replace("Related:", "References:"), Read("Work/A.MD"));
        Assert.Equal(child, Read("Work/Child/C.md"));
        Assert.Equal(["zerus:child|Child"], Values(Read("Targets/T.md"), "Work"));
        Assert.Equal("# Target\nUnchanged target writing.\nOutside edit.\n", new AppleNote("t.md", Read("Targets/T.md")).Body);
        var fresh = Snapshot();
        Assert.Equal((PropertyType.Text, "References"), (fresh.Definitions("Work")[0].Type, fresh.Definitions("Work")[0].Name));
        var raw = Owned(Json(Read(".zerus/properties.json")), "Work")[0];
        Assert.Equal(new AppleJsonNumber("42"), raw["custom"]);
        Assert.DoesNotContain(raw.Keys, key => key.StartsWith("relation", StringComparison.Ordinal));
        Assert.Equal(PropertyType.Relation, fresh.Definitions("Work/Child")[0].Type);
        var restored = new FolderProperty("References", PropertyType.Relation, "Work", RelationTypeKey: "Targets", RelationMultiple: true, RelationPairId: "pair");
        SchemaMaintenance.Apply(Review("Work", "References", restored));
        var again = Relation("Work/A.MD", "References").Selection();
        Assert.Equal(["Targets/T.md"], again.Paths);
        Assert.Equal(["Missing note"], again.Unresolved);
        var newDefinition = Snapshot().Definitions("Work")[0];
        Assert.NotNull(newDefinition.RelationPairId);
        Assert.NotEqual("pair", newDefinition.RelationPairId);
        var inverse = Snapshot().Definitions("Targets").Single(item => item.RelationPairId == newDefinition.RelationPairId);
        Assert.Equal(["zerus:work|Work"], Values(Read("Targets/T.md"), inverse.Name));
        Assert.Equal(["zerus:child|Child"], Values(Read("Targets/T.md"), "Work"));
        var list = new FolderProperty("References", PropertyType.List, "Work", ["zerus:target|Target", "Missing note"], Multiple: false);
        SchemaMaintenance.Apply(Review("Work", "References", list));
        var single = Read("Work/A.MD");
        Assert.True(new AppleFrontmatter(single).Entry("References")!.Value!.SameAs(AppleValue.FromText("zerus:target|Target")));
        Assert.Contains("# keep this comment\r\n", single);
        Assert.Equal(new AppleNote("a.md", source).Body, new AppleNote("a.md", single).Body);
        Assert.Equal(list.Choices, Snapshot().Definitions("Work")[0].Choices);
        SchemaMaintenance.Apply(Review("Work", "References", restored));
        var finalRaw = Owned(Json(Read(".zerus/properties.json")), "Work")[0];
        Assert.False(finalRaw.ContainsKey("listOptions"));
        Assert.False(finalRaw.ContainsKey("listMultiple"));
        Assert.Equal(child, Read("Work/Child/C.md"));
    }

    // ---- MacSchemaMaintenanceTests ----

    private void SchemaFixture() => WriteAll(
        (".zerus/properties.json", """{"metadata":{"keep":7},"Projects":[{"name":"Status","type":"list","listOptions":["Alpha,beta","Gamma"],"listMultiple":true,"futureChoiceSetting":7},{"name":"Owner","type":"relation","relationTypeKey":"Contacts","relationPairId":"owners","relationMultiple":false,"relationHidden":true,"relationInverseHidden":true,"futureRelationSetting":8}],"Projects/Child":[{"name":"Status","type":"text","futureChildSetting":9}],"Contacts":[{"name":"Projects","type":"relation","relationTypeKey":"Projects","relationPairId":"owners","relationMultiple":true,"relationHidden":true}]}"""),
        ("Projects/A.md", "---\nzerus-id: a\nStatus: [\"Alpha,beta\", \"Gamma\"]\nOwner: \"zerus:contact|Contact\"\nforeign: {keep: [1, 2]} # retained\n---\n# Project A\n\nOriginal project body.\n"),
        ("Projects/Empty.md", "# Empty\n\nUnchanged empty note.\n"),
        ("Projects/Child/C.md", "---\nStatus: Child override\n---\n# Child\n\nOriginal child body.\n"),
        ("Contacts/Contact.md", "---\nzerus-id: contact\nProjects: [\"zerus:a|Project A\"]\n---\n# Contact\n\nOriginal contact body.\n"));

    private FolderProperty Draft(string name) => Form(Snapshot().Definitions("Projects").Single(item => item.Name == name));

    [Fact]
    public void ChoiceRowsSupportLiteralCommasNoOpRenameSingleChoiceAndReviewedRemoval()
    {
        SchemaFixture();
        var before = Read(".zerus/properties.json");
        var child = Read("Projects/Child/C.md");
        var contact = Read("Contacts/Contact.md");
        var draft = Draft("Status");
        Assert.Equal(["Alpha,beta", "Gamma"], draft.Choices);
        var unchanged = Review("Projects", "Status", draft);
        Assert.False(unchanged.HasChanges);
        SchemaMaintenance.Apply(unchanged);
        Assert.Equal(before, Read(".zerus/properties.json"));
        var rename = Review("Projects", "Status", draft with { Name = "Stage" });
        Assert.Equal("Rename folder property", rename.Title);
        Assert.Contains(rename.NoteChanges, change => change.Path == "Projects/A.md");
        Assert.Contains("Add Projects · Stage: List · “Alpha,beta”, “Gamma” · multiple choices", rename.Summaries);
        SchemaMaintenance.Apply(rename);
        var renamed = Read("Projects/A.md");
        Assert.Equal(["Alpha,beta", "Gamma"], Values(renamed, "Stage"));
        Assert.Null(new AppleFrontmatter(renamed).Entry("Status"));
        Assert.Equal(
            "{\n  \"Contacts\" : [\n    {\n      \"name\" : \"Projects\",\n      \"relationHidden\" : true,\n      \"relationMultiple\" : true,\n      \"relationPairId\" : \"owners\",\n      \"relationTypeKey\" : \"Projects\",\n      \"type\" : \"relation\"\n    }\n  ],\n"
            + "  \"metadata\" : {\n    \"keep\" : 7\n  },\n"
            + "  \"Projects\" : [\n    {\n      \"futureChoiceSetting\" : 7,\n      \"listMultiple\" : true,\n      \"listOptions\" : [\n        \"Alpha,beta\",\n        \"Gamma\"\n      ],\n      \"name\" : \"Stage\",\n      \"type\" : \"list\"\n    },\n"
            + "    {\n      \"futureRelationSetting\" : 8,\n      \"name\" : \"Owner\",\n      \"relationHidden\" : true,\n      \"relationInverseHidden\" : true,\n      \"relationMultiple\" : false,\n      \"relationPairId\" : \"owners\",\n      \"relationTypeKey\" : \"Contacts\",\n      \"type\" : \"relation\"\n    }\n  ],\n"
            + "  \"Projects/Child\" : [\n    {\n      \"futureChildSetting\" : 9,\n      \"name\" : \"Status\",\n      \"type\" : \"text\"\n    }\n  ]\n}",
            Read(".zerus/properties.json"));
        SchemaMaintenance.Apply(Review("Projects", "Stage", Draft("Stage") with { Multiple = false }));
        Assert.Equal("Alpha,beta", new AppleNote("Projects/A.md", Read("Projects/A.md")).Property("Stage"));
        var remove = Review("Projects", "Stage", null);
        Assert.Equal("Remove folder property", remove.Title);
        Assert.Contains(remove.NoteChanges, change => change.Path == "Projects/A.md");
        SchemaMaintenance.Apply(remove);
        var removed = Read("Projects/A.md");
        Assert.Null(new AppleFrontmatter(removed).Entry("Stage"));
        Assert.Equal("# Project A\n\nOriginal project body.\n", new AppleNote("Projects/A.md", removed).Body);
        Assert.Contains("foreign: {keep: [1, 2]} # retained", removed);
        Assert.Equal(child, Read("Projects/Child/C.md"));
        Assert.Equal(contact, Read("Contacts/Contact.md"));
        var raw = Json(Read(".zerus/properties.json"));
        Assert.Equal(new AppleJsonNumber("7"), ((Dictionary<string, object?>)raw["metadata"]!)["keep"]);
        Assert.Equal(new AppleJsonNumber("8"), Owned(raw, "Projects")[0]["futureRelationSetting"]);
    }

    [Fact]
    public void RelationFormPreservesHiddenPairAndUnknownSettingsThroughRenameAndRemoval()
    {
        SchemaFixture();
        var draft = Draft("Owner");
        Assert.True(draft.Hidden);
        Assert.True(draft.RelationInverseHidden);
        SchemaMaintenance.Apply(Review("Projects", "Owner", draft with { Name = "Contact" }));
        var definition = Snapshot().Definitions("Projects").Single(item => item.Name == "Contact");
        Assert.True(definition.Hidden);
        Assert.True(definition.RelationInverseHidden);
        Assert.Equal("owners", definition.RelationPairId);
        Assert.True(Snapshot().Definitions("Contacts").Single(item => item.RelationPairId == "owners").Hidden);
        Assert.Equal(new AppleJsonNumber("8"), Owned(Json(Read(".zerus/properties.json")), "Projects").Single(raw => raw["name"] as string == "Contact")["futureRelationSetting"]);
        var removal = Review("Projects", "Contact", null);
        Assert.Equal(["Contacts/Contact.md", "Projects/A.md"], removal.NoteChanges.Select(change => change.Path).Order(StringComparer.Ordinal));
        SchemaMaintenance.Apply(removal);
        Assert.Null(new AppleFrontmatter(Read("Projects/A.md")).Entry("Contact"));
        Assert.Empty(Values(Read("Contacts/Contact.md"), "Projects"));
        Assert.Equal("# Project A\n\nOriginal project body.\n", new AppleNote("a.md", Read("Projects/A.md")).Body);
        Assert.Equal("# Contact\n\nOriginal contact body.\n", new AppleNote("c.md", Read("Contacts/Contact.md")).Body);
    }

    [Theory]
    [InlineData("schema")]
    [InlineData("empty-value")]
    [InlineData("new-note")]
    public void SchemaReviewRejectsOutsideSchemaAndNewValues(string hazard)
    {
        SchemaFixture();
        var expectedSchema = Read(".zerus/properties.json");
        var source = Read("Projects/A.md");
        var review = Review("Projects", "Status", null);
        Assert.True(review.HasChanges);
        switch (hazard)
        {
            case "schema":
                expectedSchema = expectedSchema.Replace("{\"metadata\"", "{\"outside\":true,\"metadata\"", StringComparison.Ordinal);
                Write(".zerus/properties.json", expectedSchema);
                break;
            case "empty-value":
                Write("Projects/Empty.md", "---\nStatus: Alpha,beta\n---\n# Empty\n\nUnchanged empty note.\n");
                break;
            default:
                Write("Projects/New.md", "# New\n");
                break;
        }
        Assert.Throws<NoteOperationException>(() => SchemaMaintenance.Apply(review));
        Assert.Equal(expectedSchema, Read(".zerus/properties.json"));
        Assert.Equal(source, Read("Projects/A.md"));
    }

    [Fact]
    public void OrdinaryDefinitionWritesExactSchemaAndRefusesInvalidForms()
    {
        Write("Notes/A.md", "# A\n");
        var add = Review("Notes", null, FolderProperty.FromForm("Notes", "Stage", PropertyType.List, [" Idea ", "idea", "Done", ""], false, "", false, false));
        Assert.Equal("Add folder property", add.Title);
        Assert.Equal(["Add Notes · Stage: List · “Idea”, “Done” · single choice"], add.Summaries);
        SchemaMaintenance.Apply(add);
        Assert.Equal("{\n  \"Notes\" : [\n    {\n      \"listMultiple\" : false,\n      \"listOptions\" : [\n        \"Idea\",\n        \"Done\"\n      ],\n      \"name\" : \"Stage\",\n      \"type\" : \"list\"\n    }\n  ]\n}", Read(".zerus/properties.json"));
        Assert.Equal("# A\n", Read("Notes/A.md"));
        SchemaMaintenance.Apply(Review("Notes", "Stage", null));
        Assert.Equal("{\n\n}", Read(".zerus/properties.json"));
        Assert.Throws<NoteOperationException>(() => FolderProperty.FromForm("Notes", "zerus-id", PropertyType.Text, [], false, "", false, false));
        Assert.Throws<NoteOperationException>(() => FolderProperty.FromForm("Notes", "Empty", PropertyType.List, [" "], false, "", false, false));
        Assert.Throws<NoteOperationException>(() => FolderProperty.FromForm("Notes", "Bad", PropertyType.Relation, [], false, "../x", false, false));
    }

    // ---- MacRelationRepairTests ----

    private void RepairFixture() => WriteAll(
        (".zerus/properties.json", """{"metadata":{"keep":7},"Tasks":[{"name":"Product","type":"relation","relationTypeKey":"Products","relationPairId":"product-pair","futureFlag":42}],"Products":[{"name":"Tasks","type":"relation","relationTypeKey":"Tasks","relationPairId":"product-pair","relationMultiple":true}]}"""),
        ("Clean/Good.md", "---\nzerus-id: feedback\nProduct: Fleet\nForeign:\n  nested: [keep]\n---\n# Feedback\n\nOriginal feedback body.\n"),
        ("Products/Fleet.md", "---\nzerus-id: fleet\n---\n# Fleet\n\nOriginal product body.\n"),
        ("Unsafe/Unknown.md", "---\nProduct: Missing\n---\n# Unresolved\n"));

    [Fact]
    public void RepairRestoresInferredDefinitionsAndPairedValues()
    {
        RepairFixture();
        var unsafeNote = Read("Unsafe/Unknown.md");
        var schema = Read(".zerus/properties.json");
        var plan = RelationRepair.Prepare(Snapshot(), NextId);
        Assert.True(plan.HasChanges);
        Assert.Contains(plan.Issues, issue => issue.Path == "Unsafe/Unknown.md");
        Assert.Contains("Restore Product on Clean and synchronize its paired links.", plan.Summaries);
        Assert.Contains("Products · Tasks will accept any folder so these notes can be linked again.", plan.Summaries);
        SchemaMaintenance.Apply(plan);
        Assert.Equal("---\nzerus-id: feedback\nProduct: \"zerus:fleet|Fleet\"\nForeign:\n  nested: [keep]\n---\n# Feedback\n\nOriginal feedback body.\n", Read("Clean/Good.md"));
        Assert.Equal("---\nzerus-id: fleet\nTasks: [\"zerus:feedback|Feedback\"]\n---\n# Fleet\n\nOriginal product body.\n", Read("Products/Fleet.md"));
        Assert.Equal("product-pair", Snapshot().Definitions("Clean").Single(item => item.Id == "product").RelationPairId);
        Assert.Equal(new AppleJsonNumber("42"), Owned(Json(Read(".zerus/properties.json")), "Clean")[0]["futureFlag"]);
        Assert.Equal(unsafeNote, Read("Unsafe/Unknown.md"));
        Assert.NotEqual(schema, Read(".zerus/properties.json"));
        Assert.Throws<NoteOperationException>(() => SchemaMaintenance.Apply(plan));
        Assert.False(RelationRepair.Prepare(Snapshot(), NextId).HasChanges);
    }

    [Fact]
    public void RepairRejectsOutsideEdits()
    {
        RepairFixture();
        var schema = Read(".zerus/properties.json");
        var original = Read("Clean/Good.md");
        var plan = RelationRepair.Prepare(Snapshot(), NextId);
        Write("Clean/Good.md", original + "Outside text.\n");
        Assert.Throws<NoteOperationException>(() => SchemaMaintenance.Apply(plan));
        Assert.Equal(original + "Outside text.\n", Read("Clean/Good.md"));
        Assert.Equal(schema, Read(".zerus/properties.json"));
    }

    // ---- Properties pane (MacPropertiesPane) ----

    [Fact]
    public void PropertiesPaneMergesSharedLayoutAndKeepsUnknownFields()
    {
        Write(".zerus/properties-pane.json", """{"order":["outline",42,"properties","outline","future"],"collapsed":["relations","future",false],"foreign":{"keep":true}}""");
        var layout = PropertiesPane.Read(_root);
        Assert.Equal([PaneSection.Outline, PaneSection.Properties, PaneSection.Revisions, PaneSection.Relations, PaneSection.Attachments], layout.Order);
        Assert.Equal([PaneSection.Relations], layout.Collapsed);
        layout = PropertiesPane.Change(_root, new PaneChange.MoveBy(PaneSection.Attachments, -1));
        Assert.Equal([PaneSection.Outline, PaneSection.Properties, PaneSection.Revisions, PaneSection.Attachments, PaneSection.Relations], layout.Order);
        layout = PropertiesPane.Change(_root, new PaneChange.Collapse(PaneSection.Outline, true));
        Assert.Equal([PaneSection.Relations, PaneSection.Outline], layout.Collapsed.Order());
        Assert.Equal(
            "{\n  \"collapsed\" : [\n    \"future\",\n    \"outline\",\n    \"relations\"\n  ],\n  \"foreign\" : {\n    \"keep\" : true\n  },\n  \"order\" : [\n    \"outline\",\n    \"properties\",\n    \"future\",\n    \"revisions\",\n    \"attachments\",\n    \"relations\"\n  ]\n}",
            Read(".zerus/properties-pane.json"));
        var value = Json(Read(".zerus/properties-pane.json"));
        value["collapsed"] = new List<object?> { "attachments", "future" };
        value["externalEdit"] = "retained";
        Write(".zerus/properties-pane.json", AppleJson.Write(value, pretty: false));
        layout = PropertiesPane.Change(_root, new PaneChange.Collapse(PaneSection.Revisions, true));
        Assert.Equal([PaneSection.Revisions, PaneSection.Attachments], layout.Collapsed.Order());
        layout = PropertiesPane.Change(_root, new PaneChange.Move(PaneSection.Attachments, PaneSection.Outline));
        Assert.Equal(PaneSection.Attachments, layout.Order[0]);
        layout = PropertiesPane.Change(_root, new PaneChange.Reset());
        Assert.True(layout.Equivalent(PaneLayout.Default));
        value = Json(Read(".zerus/properties-pane.json"));
        Assert.Equal("retained", value["externalEdit"]);
        Assert.Single((List<object?>)value["order"]!, id => id as string == "future");
        Assert.Equal(["future"], ((List<object?>)value["collapsed"]!).Cast<string>());
        Assert.True(PropertiesPane.Read(_root).Equivalent(layout));
    }

    [Fact]
    public void PropertiesPaneWritesTheMacFormatAndPreservesUnreadableFiles()
    {
        var layout = PropertiesPane.Change(_root, new PaneChange.Collapse(PaneSection.Revisions, true));
        layout = PropertiesPane.Change(_root, new PaneChange.Collapse(PaneSection.Outline, true));
        Assert.Equal([PaneSection.Revisions, PaneSection.Outline], layout.Order.Where(layout.Collapsed.Contains));
        // Byte-for-byte the file the Mac writes for this layout.
        Assert.Equal("{\n  \"collapsed\" : [\n    \"revisions\",\n    \"outline\"\n  ],\n  \"order\" : [\n    \"properties\",\n    \"revisions\",\n    \"relations\",\n    \"outline\",\n    \"attachments\"\n  ]\n}", Read(".zerus/properties-pane.json"));
        PropertiesPane.Change(_root, new PaneChange.Reset());
        Assert.Equal("{\n  \"collapsed\" : [\n\n  ],\n  \"order\" : [\n    \"properties\",\n    \"revisions\",\n    \"relations\",\n    \"outline\",\n    \"attachments\"\n  ]\n}", Read(".zerus/properties-pane.json"));
        Write(".zerus/properties-pane.json", "{broken");
        Assert.Throws<NoteOperationException>(() => PropertiesPane.Read(_root));
        Assert.Throws<NoteOperationException>(() => PropertiesPane.Change(_root, new PaneChange.Reset()));
        Assert.Equal("{broken", Read(".zerus/properties-pane.json"));
    }

    // ---- Inspector data ----

    [Fact]
    public void AttachmentsListLocalFilesAndFileNoteBackups()
    {
        var body = "# A\n\n![Plot](assets/plot%20one.png) [Report](files/report.pdf#page=2) [Note](Other.md) [Web](https://example.com/x.pdf)\n"
            + "<img src=\"assets/html.png\"> `![code](assets/no.png)` [[Wiki]]\n";
        Assert.Equal(["assets/html.png", "assets/plot%20one.png", "files/report.pdf#page=2"], InspectorData.LocalReferences(body));
        var attachments = InspectorData.Attachments("---\nzerus-attachments:\n  - \"{\\\"id\\\":\\\"b1\\\",\\\"kind\\\":\\\"vault\\\",\\\"name\\\":\\\"Backup.pdf\\\",\\\"path\\\":\\\".zerus/attachments/b1/Backup.pdf\\\"}\"\n---\n" + body);
        Assert.Equal(["html.png", "plot one.png", "report.pdf", "Backup.pdf"], attachments.Select(item => item.Name));
        Assert.True(attachments[^1].Backup);
    }
}
