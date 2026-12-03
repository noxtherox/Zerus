namespace Zerus.Core.Tests;

/// <summary>Expected bytes follow native-ios/Tests/NativeMoveResourcesTests.swift,
/// NativeNoteRenameTests.swift and the Swift sources they exercise.</summary>
public sealed class NoteMovesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-moves-{Guid.CreateVersion7()}");
    private int _ids;

    public NoteMovesTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllBytes(Full(relative), NoteEdit.Utf8.GetBytes(text));
    }

    private void WriteBytes(string relative, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllBytes(Full(relative), bytes);
    }

    private string Read(string relative) => VaultFiles.ReadText(Full(relative));

    private string NextId() => $"new-id-{++_ids}";

    private MovePlan Move(string source, string destination) =>
        NoteMoves.PrepareMove(_root, Vault.Scan(_root), source, destination, NextId);

    private MovePlan Rename(string source, string title, bool renameFile = true) =>
        NoteMoves.PrepareRename(_root, Vault.Scan(_root), source, title, renameFile, NextId);

    private void MoveAndApply(string source, string destination) => NoteMoves.Apply(_root, Move(source, destination));

    [Fact]
    public void MovePreservesFileBindingsPortableLinksAndUntouchedBytes()
    {
        var body = string.Join("\n",
            "# Move me",
            "![Plot](./assets/local%2520.png \"Caption\")",
            "[PDF][report]",
            "",
            "[report]: <./files/report%20one.pdf?download=1#page=2> 'Report title'",
            "[Self](Note.MD#details) and [[Projects/Project.md|Project plan]].",
            "[Mixed **project**](#zerus-note:Projects%2FProject%2Emd%7CProject%20plan)",
            "|  Note   | Attachment |",
            "| :------ | ---------: |",
            "| [[Projects/Project.md\\|Table caption]] | ![Plot](./assets/local%2520.png) |",
            "<img src=\"./assets/local%2520.png\" alt=\"Original caption\">",
            "<img src=\"./assets/HTML%20&copy;.png\" width=\"192\" alt=\"Entity source\">",
            "<a href=\"./files/report%20one.pdf?download=1&amp;mode=print\">HTML PDF</a>",
            "`![Literal](./assets/local%2520.png)`",
            "\\[Escaped](./assets/local%2520.png)",
            "<!-- ![Comment](./assets/local%2520.png) -->",
            "> ```md",
            "> ![Code](./assets/local%2520.png)",
            "> ```",
            "",
            "    [Indented](./files/report%20one.pdf)",
            "").Replace("\n", "\r\n", StringComparison.Ordinal);
        var original = "---\r\nzerus-id: moved\r\nForeign:\r\n  keep: [one, two] # comment\r\n---\r\n" + body;
        var incoming = "# Incoming\r\n[Open](../Work/Note.MD?view=1#details \"Keep title\")\r\n[**Native** caption](#zerus-note:Work%2FNote%2EMD%7COld%20%5Bcaption%5D)\r\n|  Target  | Keep |\r\n| -------- | ---- |\r\n| [[Work/Note.MD\\|Old caption]] | same |\r\n";
        var deleted = "# Deleted\n[Open](../Work/Note.MD)\n";
        var project = "---\nzerus-id: project\n---\n# Project\nProject body.\n";
        Write("Work/Note.MD", original);
        Write("Inbox/Incoming.md", incoming);
        Write(".trash/Inbox/Deleted.md", deleted);
        Write("Projects/Project.md", project);
        byte[] image = [137, 80, 78, 71, 0, 255];
        WriteBytes("Work/assets/HTML ©.png", image);
        WriteBytes("Work/assets/local%20.png", image);
        Write("Work/files/report one.pdf", "%PDF-original\n");
        Write("assets/local%20.png", "Wrong file");

        var plan = Move("Work/Note.MD", "Archive/Done/Note.MD");
        Assert.Equal(original, Read("Work/Note.MD"));
        NoteMoves.Apply(_root, plan);

        var expected = original
            .Replace("![Plot](./assets/local%2520.png", "![Plot](../../Work/assets/local%2520.png", StringComparison.Ordinal)
            .Replace("<./files/report%20one.pdf?", "<../../Work/files/report%20one.pdf?", StringComparison.Ordinal)
            .Replace("(Note.MD#details)", "(./Note.MD#details)", StringComparison.Ordinal)
            .Replace("[[Projects/Project.md|Project plan]]", "[[zerus:project|Project plan]]", StringComparison.Ordinal)
            .Replace("#zerus-note:Projects%2FProject%2Emd%7CProject%20plan", "#zerus-note:zerus%3Aproject%7CProject%20plan", StringComparison.Ordinal)
            .Replace("[[Projects/Project.md\\|Table caption]]", "[[zerus:project\\|Table caption]]", StringComparison.Ordinal)
            .Replace("src=\"./assets/local%2520.png\"", "src=\"../../Work/assets/local%2520.png\"", StringComparison.Ordinal)
            .Replace("src=\"./assets/HTML%20&copy;.png\"", "src=\"../../Work/assets/HTML%20%C2%A9.png\"", StringComparison.Ordinal)
            .Replace("href=\"./files/report%20one.pdf?", "href=\"../../Work/files/report%20one.pdf?", StringComparison.Ordinal);
        Assert.Equal(expected, Read("Archive/Done/Note.MD"));
        Assert.Equal(
            incoming.Replace("../Work/Note.MD?", "../Archive/Done/Note.MD?", StringComparison.Ordinal)
                .Replace("[[Work/Note.MD\\|Old caption]]", "[[zerus:moved\\|Old caption]]", StringComparison.Ordinal)
                .Replace("#zerus-note:Work%2FNote%2EMD%7COld%20%5Bcaption%5D", "#zerus-note:zerus%3Amoved%7COld%20%5Bcaption%5D", StringComparison.Ordinal),
            Read("Inbox/Incoming.md"));
        Assert.Equal(deleted.Replace("../Work/Note.MD", "../Archive/Done/Note.MD", StringComparison.Ordinal), Read(".trash/Inbox/Deleted.md"));
        Assert.Equal(project, Read("Projects/Project.md"));
        Assert.False(File.Exists(Full("Work/Note.MD")));
        Assert.Equal("Wrong file", Read("assets/local%20.png"));
        Assert.Equal(image, File.ReadAllBytes(Full("Work/assets/HTML ©.png")));
    }

    [Fact]
    public void MoveProtectsUnresolvedAndAmbiguousTargetsAndKeepsLiteralHtmlAndImageLabels()
    {
        var missing = "# Literal owner\n![Plot](plot.png)\n";
        Write("Work/Owner.md", missing);
        var error = Assert.Throws<NoteOperationException>(() => Move("Work/Owner.md", "Archive/Owner.md"));
        Assert.Contains("unavailable", error.Message, StringComparison.Ordinal);
        Assert.Equal(missing, Read("Work/Owner.md"));

        Write("Work/plot.png", "Image");
        Write("Projects/Project.md", "---\nzerus-id: project\n---\n# Duplicated\n");
        Write("Other/Second.md", "# Duplicated\n");
        Write("Work/Owner.md", "# Literal owner\n[[Duplicated]]\n");
        error = Assert.Throws<NoteOperationException>(() => Move("Work/Owner.md", "Archive/Owner.md"));
        Assert.Equal("Work/Owner.md has an ambiguous note link ‘Duplicated’ on body line 2. Resolve its target before moving.", error.Message);

        var source = string.Join("\n",
            "# Literal owner 👩🏾\u200D💻",
            "[[Projects/Project.md|Chosen project]]",
            "<img data-src=\"wrong.png\" alt=\"src='wrong.png'\" src=\"plot.png\">",
            "![Image [[Duplicated]]][plot]",
            "",
            "[plot]: plot.png",
            "",
            "``example ` [[Duplicated]]``",
            "<pre><img src=\"wrong.png\">[[Duplicated]]</pre>",
            "<script>let image = \"![Plot](wrong.png)\";</script>",
            "");
        Write("Work/wrong.png", "Literal example only");
        Write("Work/Owner.md", source);
        MoveAndApply("Work/Owner.md", "Archive/Owner.md");
        var expected = source
            .Replace("[[Projects/Project.md|Chosen project]]", "[[zerus:project|Chosen project]]", StringComparison.Ordinal)
            .Replace("src=\"plot.png\"", "src=\"../Work/plot.png\"", StringComparison.Ordinal)
            .Replace("[plot]: plot.png", "[plot]: ../Work/plot.png", StringComparison.Ordinal);
        Assert.Equal(expected, Read("Archive/Owner.md"));
    }

    [Fact]
    public void IncomingWikiLinksBecomeStableAndTheTargetGainsAnId()
    {
        Write("Work/Note.md", "\uFEFF# Note\r\nBody\r\n");
        Write("Inbox/A.md", "# A\n[[Note]], [[Work/Note|Label]], [[note#Part]] and [[Work/Note.md#Part|Section]]\n");
        Write("Inbox/B.md", "---\ntitle: kept\n---\n# B\n[x](../Work/Note.md) ![img](../Work/Note.md)\n");
        Write("Inbox/C.md", "# C\n```\n[[Note]] [x](../Work/Note.md)\n```\n`[[Note]]` and [[zerus:other|Note]] and [[Missing]]\n");

        var plan = Move("Work/Note.md", "Archive/Note.md");
        Assert.Equal(["Archive/Note.md", "Inbox/A.md", "Inbox/B.md", "Work/Note.md"], plan.Changes.Select(change => change.Path));
        NoteMoves.Apply(_root, plan);

        Assert.Equal("\uFEFF---\r\nzerus-id: \"new-id-1\"\r\n---\r\n# Note\r\nBody\r\n", Read("Archive/Note.md"));
        Assert.Equal("# A\n[[zerus:new-id-1|Note]], [[zerus:new-id-1|Label]], [[zerus:new-id-1#Part|note#Part]] and [[zerus:new-id-1#Part|Section]]\n", Read("Inbox/A.md"));
        Assert.Equal("---\ntitle: kept\n---\n# B\n[x](../Archive/Note.md) ![img](../Archive/Note.md)\n", Read("Inbox/B.md"));
        Assert.Equal("# C\n```\n[[Note]] [x](../Work/Note.md)\n```\n`[[Note]]` and [[zerus:other|Note]] and [[Missing]]\n", Read("Inbox/C.md"));
        Assert.Contains("Update 6 note and attachment destinations. Labels, captions and attachment files are preserved.", plan.Summaries);
    }

    [Fact]
    public void RebasingMakesOutgoingLinksStableAndKeepsRootAssetsResolvable()
    {
        Write("Work/Note.md", string.Join("\n",
            "# Note",
            "![root](assets/root.png) ![local](assets/local.png) ![here](here.png)",
            "[Other](Other.md) [[Other]] [web](https://example.com/a.png) [anchor](#top)",
            ""));
        Write("Work/Other.md", "---\nfoo: bar # note\n---\n# Other\n");
        Write("assets/root.png", "root");
        Write("Work/assets/local.png", "local");
        Write("Work/here.png", "here");

        MoveAndApply("Work/Note.md", "Archive/Deep/Note.md");

        Assert.Equal(string.Join("\n",
            "# Note",
            "![root](assets/root.png) ![local](../../Work/assets/local.png) ![here](../../Work/here.png)",
            "[Other](../../Work/Other.md) [[zerus:new-id-1|Other]] [web](https://example.com/a.png) [anchor](#top)",
            ""), Read("Archive/Deep/Note.md"));
        Assert.Equal("---\nfoo: bar # note\nzerus-id: \"new-id-1\"\n---\n# Other\n", Read("Work/Other.md"));
    }

    [Fact]
    public void RenameReplacesTheTitleAndKeepsLinksConnected()
    {
        var source = "---\r\n# foreign comment\r\nzerus-id: renamed\r\nForeign:\r\n  nested: [one, two]\r\n---\r\n# Old\r\n\r\nKeep **body**. ![Plot](./assets/plot.png \"Caption\")\r\n[Self](Old.MD#details)\r\n";
        var incoming = "# Incoming\r\n[[Old|Keep caption]] [[Old#details|Section caption]] [Open](../Work/Old.MD?view=1#details \"Title\")\r\n`[[Old]]` and `../Work/Old.MD`\r\n";
        Write("Work/Old.MD", source);
        Write("Inbox/Incoming.md", incoming);
        Write("Work/assets/plot.png", "image");

        var plan = Rename("Work/Old.MD", "New title");
        Assert.Equal("Work/New title.MD", plan.Destination);
        Assert.Equal(source, Read("Work/Old.MD"));
        NoteMoves.Apply(_root, plan);

        Assert.Equal(source.Replace("# Old\r\n", "# New title\r\n", StringComparison.Ordinal).Replace("(Old.MD#details)", "(./New%20title.MD#details)", StringComparison.Ordinal), Read("Work/New title.MD"));
        Assert.False(File.Exists(Full("Work/Old.MD")));
        Assert.Equal(incoming
            .Replace("[[Old|Keep caption]]", "[[zerus:renamed|Keep caption]]", StringComparison.Ordinal)
            .Replace("[[Old#details|Section caption]]", "[[zerus:renamed#details|Section caption]]", StringComparison.Ordinal)
            .Replace("../Work/Old.MD?", "../Work/New%20title.MD?", StringComparison.Ordinal), Read("Inbox/Incoming.md"));
        Assert.Equal("Change the note title to “New title”. Existing link labels and local attachment files are kept.", plan.Summaries[^1]);
    }

    [Theory]
    [InlineData("# Old\r\n\r\nBody ![Missing](assets/missing.png)\r\n", "# New\r\n\r\nBody ![Missing](assets/missing.png)\r\n")]
    [InlineData("Old\n===\n\nBody.", "# New\n\nBody.")]
    [InlineData("```md\n# Example\n```\n\n# Actual\nBody.\n", "# New\n\n```md\n# Example\n```\n\n# Actual\nBody.\n")]
    [InlineData("<!-- # Example -->\n\n<script>\n# Literal\n</script>\nBody.", "# New\n\n<!-- # Example -->\n\n<script>\n# Literal\n</script>\nBody.")]
    [InlineData("Intro\n\n## Two\n#\tTabbed\n", "Intro\n\n## Two\n# New\n")]
    [InlineData("", "# New\n\n")]
    public void TitleOnlyRenamesMatchTheAppleRules(string body, string expected)
    {
        const string header = "---\nzerus-id: case\nForeign: keep\n---\n";
        Write("Case.md", header + body);
        NoteMoves.Apply(_root, Rename("Case.md", "New", renameFile: false));
        Assert.Equal(header + expected, Read("Case.md"));
    }

    [Fact]
    public void RenameInsertsAnIdAndUsesPortableFileNames()
    {
        Write("Notes/Draft.md", "\uFEFFBody only\r\n");
        var plan = Rename("Notes/Draft.md", "Plan: [draft]?*");
        Assert.Equal("Notes/Plan- -draft---.md", plan.Destination);
        NoteMoves.Apply(_root, plan);
        Assert.Equal("\uFEFF---\r\nzerus-id: \"new-id-1\"\r\n---\r\n# Plan: [draft]?*\r\n\r\nBody only\r\n", Read("Notes/Plan- -draft---.md"));

        Write("CON note.md", "# x\n");
        Assert.Equal("_CON.md", Rename("CON note.md", "CON").Destination);
        Assert.Equal("Untitled.md", Rename("CON note.md", "...").Destination);
        // A case-only rename keeps the existing spelling.
        Write("Notes/case.md", "---\nzerus-id: c\n---\n# case\n");
        var caseOnly = Rename("Notes/case.md", "CASE");
        Assert.Equal("Notes/case.md", caseOnly.Destination);
        Assert.Equal(["Notes/case.md"], caseOnly.Changes.Select(change => change.Path));
        Assert.Throws<NoteOperationException>(() => Rename("Notes/case.md", "Two\u2028lines"));
        var collision = Assert.Throws<NoteOperationException>(() => Rename("Notes/case.md", "Plan: [draft]?*"));
        Assert.Equal("A note already exists at the destination.", collision.Message);
    }

    [Fact]
    public void UncertainMarkdownIsRefusedOnlyWhenItWouldChange()
    {
        Write("Work/Note.md", "---\nzerus-id: n\n---\n# Note\n");
        // Inside a list, an indented block after a blank line may be code.
        Write("Inbox/List.md", "- item\n\n    [[Note]]\n");
        var error = Assert.Throws<NoteOperationException>(() => Move("Work/Note.md", "Archive/Note.md"));
        Assert.StartsWith("Inbox/List.md has a link on body line 3 whose Markdown Zerus on Windows can’t update safely yet.", error.Message, StringComparison.Ordinal);

        // The same structure without a link to the moved note is fine.
        Write("Inbox/List.md", "- item\n\n    [[Elsewhere]]\n");
        Write("Inbox/Plain.md", "Text\n    [[Note]]\n");
        MoveAndApply("Work/Note.md", "Archive/Note.md");
        Assert.Equal("Text\n    [[zerus:n|Note]]\n", Read("Inbox/Plain.md"));
        Assert.Equal("- item\n\n    [[Elsewhere]]\n", Read("Inbox/List.md"));
    }

    private const string PairedSchema = """{"Epics":[{"name":"Stories","type":"relation","relationTypeKey":"Stories","relationMultiple":true,"relationPairId":"p1"}],"Stories":[{"name":"Epic","type":"relation","relationTypeKey":"Epics","relationMultiple":false,"relationPairId":"p1"}]}""";

    [Fact]
    public void MovingOutOfARelationFolderCopiesTheDefinitionAndBroadensTheInverse()
    {
        Write(".zerus/properties.json", PairedSchema);
        const string story = "---\nzerus-id: s1\nEpic: \"zerus:e1|Epic One\"\n---\n# S1\n";
        const string epic = "---\nzerus-id: e1\nStories: [\"zerus:s1|S1\"]\n---\n# Epic One\n";
        Write("Stories/S1.md", story);
        Write("Epics/E1.md", epic);

        var plan = Move("Stories/S1.md", "Archive/S1.md");
        Assert.Equal(["Archive/S1.md", "Stories/S1.md", ".zerus/properties.json"], plan.Changes.Select(change => change.Path));
        Assert.Equal(["Keep Epic as a relation on Archive.", "Epics · Stories will accept any folder so these notes can be linked again."], plan.Summaries);
        NoteMoves.Apply(_root, plan);

        Assert.Equal(story, Read("Archive/S1.md"));
        Assert.Equal(epic, Read("Epics/E1.md"));
        Assert.Equal("""
            {
              "Archive" : [
                {
                  "name" : "Epic",
                  "relationMultiple" : false,
                  "relationPairId" : "p1",
                  "relationTypeKey" : "Epics",
                  "type" : "relation"
                }
              ],
              "Epics" : [
                {
                  "name" : "Stories",
                  "relationMultiple" : true,
                  "relationPairId" : "p1",
                  "relationTypeKey" : "",
                  "type" : "relation"
                }
              ],
              "Stories" : [
                {
                  "name" : "Epic",
                  "relationMultiple" : false,
                  "relationPairId" : "p1",
                  "relationTypeKey" : "Epics",
                  "type" : "relation"
                }
              ]
            }
            """, Read(".zerus/properties.json"));
    }

    [Fact]
    public void MovingIntoARelationFolderSynchronizesTheInverse()
    {
        Write(".zerus/properties.json", PairedSchema);
        Write("Stories/S1.md", "---\nzerus-id: s1\nEpic: \"zerus:e1|Epic One\"\n---\n# S1\n");
        Write("Epics/E1.md", "---\nzerus-id: e1\nStories: [\"zerus:s1|S1\"]\n---\n# Epic One\n");
        Write("Inbox/S2.md", "---\nzerus-id: s2\nEpic: Epic One # chosen\n---\n# S2\n");

        var plan = Move("Inbox/S2.md", "Stories/S2.md");
        Assert.Equal(["Stories/S2.md", "Epics/E1.md", "Inbox/S2.md"], plan.Changes.Select(change => change.Path));
        Assert.Empty(plan.Summaries);
        NoteMoves.Apply(_root, plan);

        Assert.Equal("---\nzerus-id: s2\nEpic: \"zerus:e1|Epic One\" # chosen\n---\n# S2\n", Read("Stories/S2.md"));
        Assert.Equal("---\nzerus-id: e1\nStories: [\"zerus:s1|S1\", \"zerus:s2|S2\"]\n---\n# Epic One\n", Read("Epics/E1.md"));
        Assert.Equal(PairedSchema, Read(".zerus/properties.json"));
    }

    [Fact]
    public void IncomingLegacyRelationsBecomeStableAndGainAPairedInverse()
    {
        Write(".zerus/properties.json", """{"Epics":[{"name":"Owner","type":"relation","relationMultiple":false}]}""");
        Write("Work/Note.md", "# Note\n");
        Write("Epics/E.md", "---\nOwner: Note\n---\n# E\n");

        var plan = Move("Work/Note.md", "Archive/Note.md");
        Assert.Equal(["Folder definitions are updated to keep both directions synchronized."], plan.Summaries);
        NoteMoves.Apply(_root, plan);

        Assert.Equal("---\nzerus-id: \"new-id-1\"\nEpics: [\"zerus:new-id-3|E\"]\n---\n# Note\n", Read("Archive/Note.md"));
        Assert.Equal("---\nOwner: \"zerus:new-id-1|Note\"\nzerus-id: \"new-id-3\"\n---\n# E\n", Read("Epics/E.md"));
        Assert.Equal("""
            {
              "Archive" : [
                {
                  "name" : "Epics",
                  "relationHidden" : false,
                  "relationMultiple" : true,
                  "relationPairId" : "new-id-2",
                  "relationTypeKey" : "Epics",
                  "type" : "relation"
                }
              ],
              "Epics" : [
                {
                  "name" : "Owner",
                  "relationMultiple" : false,
                  "relationPairId" : "new-id-2",
                  "type" : "relation"
                }
              ]
            }
            """, Read(".zerus/properties.json"));
    }

    [Fact]
    public void RenameUpdatesIncomingRelationsAndTaskLinks()
    {
        Write(".zerus/properties.json", PairedSchema);
        Write("Stories/S1.md", "---\nEpic: Epic One\n---\n# Story one\n");
        Write("Epics/E1.md", "---\nStories: [Story one]\n---\n# Epic One\n");
        Write(".zerus/tasks.json", """
            {
              "tasks": [
                { "id": "t1", "title": "Write it/now", "linkedNoteIds": ["Stories/S1.md", "other"], "done": false, "order": 3, "note": "line\nnext", "listId": null },
                { "id": "t2", "linkedNoteIds": [] }
              ],
              "lists": []
            }
            """);

        var plan = Rename("Stories/S1.md", "Story renamed");
        Assert.Equal("Stories/Story renamed.md", plan.Destination);
        Assert.Equal(["Stories/Story renamed.md", "Epics/E1.md", "Stories/S1.md", ".zerus/tasks.json"], plan.Changes.Select(change => change.Path));
        Assert.Equal(["Change the note title to “Story renamed”. Existing link labels and local attachment files are kept.", "Keep 1 task supporting-note links connected by stable note identity."], plan.Summaries);
        NoteMoves.Apply(_root, plan);

        Assert.Equal("---\nEpic: \"zerus:new-id-2|Epic One\"\nzerus-id: \"new-id-1\"\n---\n# Story renamed\n", Read("Stories/Story renamed.md"));
        Assert.Equal("---\nStories: [\"zerus:new-id-1|Story one\"]\nzerus-id: \"new-id-2\"\n---\n# Epic One\n", Read("Epics/E1.md"));
        Assert.Equal(PairedSchema, Read(".zerus/properties.json"));
        Assert.Equal("""{"lists":[],"tasks":[{"done":false,"id":"t1","linkedNoteIds":["new-id-1","other"],"listId":null,"note":"line\nnext","order":3,"title":"Write it/now"},{"id":"t2","linkedNoteIds":[]}]}""", Read(".zerus/tasks.json"));
    }

    [Fact]
    public void RelationAndTaskCasesThePortCannotWriteExactlyAreRefused()
    {
        Write("Work/Note.md", "---\nzerus-id: n\n---\n# Note\n");
        Write("Epics/E.md", "---\nOwner: Note\n---\n# E\n");
        Write("Other/Note.md", "# Note\n");
        Write(".zerus/properties.json", """{"Epics":[{"name":"Owner","type":"relation"}],"Misc":[{"name":"Tags","type":"list","listOptions":[]}]}""");
        Assert.Equal("Epics/E.md has an ambiguous incoming relation to this note. Resolve its target before moving.", Assert.Throws<NoteOperationException>(() => Move("Work/Note.md", "Archive/Note.md")).Message);

        // Pairing the relation rewrites properties.json, whose empty list
        // Foundation pretty-prints in a way this port does not reproduce.
        File.Delete(Full("Other/Note.md"));
        Assert.Contains("can’t yet write it exactly", Assert.Throws<NoteOperationException>(() => Move("Work/Note.md", "Archive/Note.md")).Message, StringComparison.Ordinal);
        Assert.Equal("---\nOwner: Note\n---\n# E\n", Read("Epics/E.md"));

        // A relation that cannot reference the note leaves everything alone.
        Write("Epics/E.md", "---\nOwner: Something else\n---\n# E\n");
        Assert.Equal(["Archive/Note.md", "Work/Note.md"], Move("Work/Note.md", "Archive/Note.md").Changes.Select(change => change.Path));

        Write(".zerus/properties.json", "[]");
        Assert.Equal("The property definitions are not a JSON object.", Assert.Throws<NoteOperationException>(() => Move("Work/Note.md", "Archive/Note.md")).Message);
        Write(".zerus/properties.json", """{"":[{"name":"Owner","type":"relation","relationMultiple":1}]}""");
        Assert.Equal("The Owner relation has unsupported settings and is preserved without changes.", Assert.Throws<NoteOperationException>(() => Move("Work/Note.md", "Archive/Note.md")).Message);
        File.Delete(Full(".zerus/properties.json"));

        Write(".zerus/tasks.json", """{"tasks":[{"id":"t","linkedNoteIds":["Work/Note.md"],"rank":0.1}]}""");
        Assert.Contains("the number 0.1", Assert.Throws<NoteOperationException>(() => Rename("Work/Note.md", "Renamed")).Message, StringComparison.Ordinal);
        Write(".zerus/tasks.json", """{"tasks":[{"id":"t","linkedNoteIds":"Work/Note.md"}]}""");
        Assert.StartsWith("A task has unsupported supporting-note links.", Assert.Throws<NoteOperationException>(() => Rename("Work/Note.md", "Renamed")).Message, StringComparison.Ordinal);
        // Title-only renames and moves leave tasks alone, as on Apple devices.
        Assert.Equal("Work/Note.md", Rename("Work/Note.md", "Renamed", renameFile: false).Destination);
        Assert.Equal("Archive/Note.md", Move("Work/Note.md", "Archive/Note.md").Destination);
    }

    [Fact]
    public void JsonOutputMatchesFoundation()
    {
        Assert.Equal(
            ["Customer Feedback", "Documents", "Documents/TLDraw", "Item 2", "Item 10", "People", "Products", "Work", "Work Items", "Work/Epics", "Work/User Stories"],
            AppleJson.SortedKeys(["Work/User Stories", "Work", "Products", "Item 10", "People", "Work/Epics", "Customer Feedback", "Work Items", "Documents/TLDraw", "Documents", "Item 2"]));
        // ICU root collation at secondary strength with numeric ordering (NSLocale.system).
        Assert.Equal(["a_b", "a-b"], AppleJson.SortedKeys(["a-b", "a_b"]));
        Assert.Equal(["Acao", "Ação", "Acapulco"], AppleJson.SortedKeys(["Ação", "Acapulco", "Acao"]));
        Assert.Equal(["a b", "ab", "Área", "Item 2", "item 10", "Zebra"], AppleJson.SortedKeys(["Zebra", "item 10", "Área", "ab", "Item 2", "a b"]));
        // Only forced ordering would separate these; emoji collation depends on the Unicode version.
        Assert.Throws<AppleJsonUnsupportedException>(() => AppleJson.SortedKeys(["work", "Work"]));
        Assert.Throws<AppleJsonUnsupportedException>(() => AppleJson.SortedKeys(["x1", "x01"]));
        Assert.Throws<AppleJsonUnsupportedException>(() => AppleJson.SortedKeys(["😀", "a"]));
        var value = AppleJson.Parse("""{"b":[1,true,null,"a/\"é\t"],"A":{"x":-2}}"""u8.ToArray());
        Assert.Equal("""{"A":{"x":-2},"b":[1,true,null,"a/\"é\t"]}""", AppleJson.Write(value, pretty: false));
        Assert.Equal("""
            {
              "A" : {
                "x" : -2
              },
              "b" : [
                1,
                true,
                null,
                "a/\"é\t"
              ]
            }
            """, AppleJson.Write(value, pretty: true));
        // JSONWriter.serializeString: \b and \f, other C0 controls as lowercase \u00xx, DEL as is.
        Assert.Equal("[\"\\b\\f\\u0001\\u001f\u007F\"]", AppleJson.Write(AppleJson.Parse("""["\b\f\u0001\u001F\u007f"]"""u8.ToArray()), pretty: false));
        Assert.Throws<AppleJsonUnsupportedException>(() => AppleJson.Write(new List<object?> { "a\ud800" }, pretty: false));
        // Fractions: written when the Double (%.17g) and NSDecimalNumber spellings agree.
        Assert.Equal("""[1.5,-0.25,1000,0.0001,817238154.24803197]""", AppleJson.Write(AppleJson.Parse("""[1.50,-2.5e-1,1e3,0.0001,817238154.24803197]"""u8.ToArray()), pretty: false));
        foreach (var raw in new[] { "0.1", "1e20", "0.00001", "-0.0", "817238154.248032" })
        {
            Assert.Throws<AppleJsonUnsupportedException>(() => AppleJson.Write(AppleJson.Parse(System.Text.Encoding.UTF8.GetBytes("[" + raw + "]")), pretty: false));
        }
        Assert.Equal("0.10000000000000001", AppleJson.PrintfG17(0.1));
        Assert.Equal("1e+20", AppleJson.PrintfG17(1e20));
        Assert.Equal("1.0000000000000001e-05", AppleJson.PrintfG17(0.00001));
        Assert.Equal("-0", AppleJson.PrintfG17(-0.0));
    }

    [Fact]
    public void TrashedNotesAreRefusedAndLinkEditsKeepTheIndex()
    {
        Write("Work/Note.md", "# Note\n");
        Write(".trash/Old.md", "# Old\n");
        Write(".zerus/links/abc.md", "---\nzerus-id: abc\nzerus-link-id: abc\n---\n# Link\n\n[[Note]]\n");
        // A saved link that links to the moved note is rewritten with .zerus/links.json as a dependency.
        var plan = Move("Work/Note.md", "Archive/Note.md");
        Assert.Contains(plan.Changes, change => change.Path == ".zerus/links/abc.md" && change.After!.Contains("[[zerus:", StringComparison.Ordinal));
        Assert.Contains(plan.Changes, change => change.Path == ".zerus/links.json" && change.Before is null && change.After is null);
        Write(".zerus/other/x.md", "# Other\n");
        Assert.Throws<NoteOperationException>(() => Rename(".zerus/other/x.md", "New"));
        Assert.Equal("Choose a regular note and another folder.", Assert.Throws<NoteOperationException>(() => Move(".trash/Old.md", "Old.md")).Message);
        Assert.Equal("Restore the note before renaming it.", Assert.Throws<NoteOperationException>(() => Rename(".trash/Old.md", "New")).Message);
        Assert.Throws<NoteOperationException>(() => Move("Work/Note.md", ".zerus/Note.md"));
        Assert.Throws<NoteOperationException>(() => Move("Work/Note.md", "Work/Note.md"));
        Assert.Throws<NoteOperationException>(() => Move("Work/Note.md", "../Note.md"));
    }

    /// <summary>NativeNoteRenameTests: a saved link (or file note) is renamed
    /// in place; its managed path, address, identity and the shared index
    /// stay as they were, and links to it become stable.</summary>
    [Fact]
    public void SavedLinksAndFileNotesAreRetitledInPlace()
    {
        const string header = "---\nzerus-id: abc\nzerus-link-id: abc\nzerus-link-url: https://example.com/path\n---\n";
        Write(".zerus/links/abc.md", header + "# Original link\n\n<https://example.com/path>\n");
        const string index = "[\n  \".zerus/links/abc.md\"\n]";
        Write(".zerus/links.json", index);
        Write("Work/Refers.md", "See [[Original link]].\n");
        Write(".zerus/files/report.md", "---\nzerus-id: rep\n---\n# Report\n\nNotes.\n");

        var plan = Rename(".zerus/links/abc.md", "A clearer link title");
        Assert.Equal(".zerus/links/abc.md", plan.Destination);
        Assert.Contains(plan.Changes, change => change.Path == ".zerus/links.json" && change.Before == index && change.After == index);
        NoteMoves.Apply(_root, plan);
        Assert.Equal(header + "# A clearer link title\n\n<https://example.com/path>\n", Read(".zerus/links/abc.md"));
        Assert.Equal("See [[zerus:abc|Original link]].\n", Read("Work/Refers.md"));
        Assert.Equal(index, Read(".zerus/links.json"));

        var file = Rename(".zerus/files/report.md", "Quarterly report", renameFile: true);
        Assert.Equal(".zerus/files/report.md", file.Destination);
        NoteMoves.Apply(_root, file);
        Assert.Equal("---\nzerus-id: rep\n---\n# Quarterly report\n\nNotes.\n", Read(".zerus/files/report.md"));
    }

    /// <summary>NativeNoteRename.content maps cmark's line numbers (which do
    /// not count U+2028) onto NSString lines (which do), so a separator before
    /// the title shifts the replaced line exactly as on the Mac.</summary>
    [Theory]
    [InlineData("Intro\u2028more\n# Old\nBody\n", "Intro\u2028# New\n# Old\nBody\n")]
    [InlineData("# Old\nA\u2028B\n", "# New\nA\u2028B\n")]
    [InlineData("A\u2029\n# Old\n", "A\u2029# New\n# Old\n")]
    public void TitleRenamesFollowTheAppleLineMappingAroundUnicodeSeparators(string body, string expected)
    {
        Assert.Equal(expected, NoteMoves.TitledContent(body, "New"));
    }

    [Fact]
    public void ApplyChecksEveryFileBeforeWritingAnything()
    {
        Write("Work/Note.md", "---\nzerus-id: n\n---\n# Note\n");
        Write("Inbox/A.md", "[[Note]]\n");
        var plan = Move("Work/Note.md", "Archive/Note.md");

        Write("Inbox/A.md", "[[Note]] edited\n");
        Assert.Contains("changed outside Zerus", Assert.Throws<NoteOperationException>(() => NoteMoves.Apply(_root, plan)).Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Full("Archive/Note.md")));
        Assert.True(File.Exists(Full("Work/Note.md")));

        Write("Inbox/A.md", "[[Note]]\n");
        Write("Archive/Note.md", "someone else");
        Assert.Equal("A note already exists at the destination.", Assert.Throws<NoteOperationException>(() => NoteMoves.Apply(_root, plan)).Message);
        Assert.Equal("[[Note]]\n", Read("Inbox/A.md"));

        File.Delete(Full("Archive/Note.md"));
        NoteMoves.Apply(_root, plan);
        Assert.Equal("[[zerus:n|Note]]\n", Read("Inbox/A.md"));
        Assert.Equal("---\nzerus-id: n\n---\n# Note\n", Read("Archive/Note.md"));
        Assert.False(File.Exists(Full("Work/Note.md")));
    }

    [Fact]
    public void ScannerToleratesMalformedMarkdown()
    {
        string[] pieces = ["[", "]", "![", "[[", "]]", "(", ")", "<", ">", "`", "```", "~~~", "\\", "\n", "\r\n", "\r", "    ", "> ", "- ", "1. ",
            "[a](", "[a](<b", "[x]: ", "<a href=\"", "<!--", "-->", "<pre>", "</pre>", "#", "# T", "===", "|", "| - |", "'", "\"", "&amp;", "%", "%2", "é", "\u2028"];
        var random = new Random(7);
        for (var round = 0; round < 3000; round++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(1, 14)).Select(_ => pieces[random.Next(pieces.Length)]));
            _ = MoveMarkdown.Links(text);
            try
            {
                _ = NoteMoves.TitledContent(text, "T");
            }
            catch (NoteOperationException)
            {
            }
        }
    }

    [Fact]
    public void HelpersMatchTheSwiftFormatting()
    {
        Assert.Equal("../Work/a.png", NoteMoves.RelativePath("Work/a.png", "Archive/Note.md"));
        Assert.Equal("./assets/a.png", NoteMoves.RelativePath("Work/assets/a.png", "Work/Note.md"));
        Assert.Equal("./Note.md", NoteMoves.RelativePath("Note.md", ".trash/Other.md"));
        Assert.Equal("../A%20b/%C3%A9.md?x=1#y", NoteMoves.EncodedPath("../A b/é.md", "x.md?x=1#y"));
        Assert.Equal("#zerus-note:zerus%3Aid%7CL%C3%A0bel%20%5Bx%5D".Replace("%C3%A0", "à", StringComparison.Ordinal), new AppleReference("zerus:id", "Làbel [x]", true).FragmentDestination("Làbel [x]"));
        Assert.Equal("Plan- -draft---.md", NoteOperations.SuggestedFileName("Plan: [draft]?*", "Old.md"));
        Assert.Null(NoteOperations.CleanTitle("a\u200Db"));
    }
}
