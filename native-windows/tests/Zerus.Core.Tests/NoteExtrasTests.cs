using Zerus.Core.Editing;

namespace Zerus.Core.Tests;

public sealed class NoteExtrasTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-extras-{Guid.CreateVersion7()}");

    public NoteExtrasTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void DuplicateKeepsTheBodyWithAFreshIdAndCopyName()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Work"));
        File.WriteAllText(Path.Combine(_root, "Work", "Plan.md"), "---\nzerus-id: old\nstatus: active\n---\n# Plan\r\n\r\nBody.\r\n");
        var copy = NoteOperations.DuplicateNote(_root, "Work/Plan.md");
        var again = NoteOperations.DuplicateNote(_root, "Work/Plan.md");
        Assert.Equal("Work/Plan copy.md", copy);
        Assert.Equal("Work/Plan copy 2.md", again);
        Assert.Matches("^---\nzerus-id: [0-9a-f-]{36}\n---\n# Plan\r\n\r\nBody.\r\n$", File.ReadAllText(Path.Combine(_root, "Work", "Plan copy.md")));
    }

    [Fact]
    public void BacklinksResolveAcrossTheVault()
    {
        void Note(string path, string text)
        {
            var full = Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }
        Note("Work/Plan.md", "---\nzerus-id: abc\n---\n# Plan\n");
        Note("A.md", "See [[Plan]].\n");
        Note("B.md", "See [[zerus:abc|the plan]].\n");
        Note("C.md", "```\n[[Plan]]\n```\n");
        Note("D.md", "See [[Plan#Goals]].\n");
        Note("E.md", "[x](#zerus-note:Work%2FPlan.md%7Cx)\n");
        Note(".trash/F.md", "[[Plan]]\n");
        Note("G.md", "[[Other]]\n");
        var notes = Vault.Scan(_root);
        var found = new Backlinks().Find(notes, "Work/Plan.md").Select(note => note.Path).Order(StringComparer.Ordinal);
        Assert.Equal(["A.md", "B.md", "D.md", "E.md"], found);

        // A second note with the same title makes [[Plan]] ambiguous.
        Note("Other/Plan.md", "# Plan\n");
        Assert.Equal(["B.md", "E.md"], new Backlinks().Find(Vault.Scan(_root), "Work/Plan.md").Select(note => note.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void PropertyEditingFollowsTheSchema()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".zerus"));
        File.WriteAllText(Path.Combine(_root, ".zerus", "properties.json"), """
            {"": [{"name": "Status", "type": "list", "listOptions": ["Active", "Done"]}],
             "Work": [{"name": "Due", "type": "date"}, {"name": "status", "type": "list", "listOptions": ["Open", "Closed"], "listMultiple": true}]}
            """);
        var definitions = PropertyEditing.Definitions(_root, "Work/Plan.md");
        // Like NativePropertyDefinition.effective, the chain starts at the first folder (the root applies to root notes only).
        Assert.Equal(["Due", "status"], definitions.Select(definition => definition.Name));
        Assert.Equal(["Open", "Closed"], definitions[1].Options);

        var content = "---\nzerus-id: x\nowner: Ana # lead\n---\nBody\n";
        var fields = PropertyEditing.Fields(definitions, content);
        Assert.Equal(["Due", "status", "owner"], fields.Select(field => field.Name));
        Assert.False(fields[0].HasValue);

        var withDue = PropertyEditing.Set(content, "Due", new PropertyInput(PropertyType.Date, "2026-12-31"), definitions[0]);
        Assert.Equal("---\nzerus-id: x\nowner: Ana # lead\nDue: \"2026-12-31\"\n---\nBody\n", withDue);
        var withStatus = PropertyEditing.Set(withDue, "status", new PropertyInput(PropertyType.List, Items: ["Open", "Closed"]), definitions[1]);
        Assert.Contains("status: [\"Open\", \"Closed\"]\n", withStatus, StringComparison.Ordinal);
        Assert.Throws<NoteOperationException>(() => PropertyEditing.Set(withDue, "status", new PropertyInput(PropertyType.List, Items: ["Nope"]), definitions[1]));
        Assert.Throws<NoteOperationException>(() => PropertyEditing.Set(withDue, "Due", new PropertyInput(PropertyType.Date, "2026-02-30"), definitions[0]));
        Assert.Throws<NoteOperationException>(() => PropertyEditing.Set(withDue, "zerus-id", new PropertyInput(PropertyType.Text, "y"), null));
        var cleared = PropertyEditing.Set(withDue, "owner", null, null);
        Assert.Equal("---\nzerus-id: x\n# lead\nDue: \"2026-12-31\"\n---\nBody\n", cleared);
        Assert.Equal("31/12/2026", PropertyEditing.FormatDay("2026-12-31", "DD/MM/YYYY"));
        Assert.Equal("2026-12-31", PropertyEditing.ParseDay("12/31/2026", "MM/DD/YYYY"));
    }

    [Fact]
    public void DefaultNoteFolderIsSavedLikeJsonSerialization()
    {
        NoteOperations.SetDefaultNoteFolder(_root, "Work/Projects");
        var file = Path.Combine(_root, ".zerus", "note-defaults.json");
        Assert.Equal("{\n  \"defaultFolder\" : \"Work/Projects\",\n  \"version\" : 1\n}", File.ReadAllText(file));
        Assert.Equal("Work/Projects", NoteOperations.StoredDefaultNoteFolder(_root));
        Assert.Equal("Work/Projects", NoteOperations.DefaultNoteFolder(_root));
        File.WriteAllText(file, "{\"other\": \"kept\", \"defaultFolder\": \"X\", \"version\": 1}");
        NoteOperations.SetDefaultNoteFolder(_root, null);
        Assert.Equal("{\n  \"other\" : \"kept\",\n  \"version\" : 1\n}", File.ReadAllText(file));
        Assert.Throws<NoteOperationException>(() => NoteOperations.SetDefaultNoteFolder(_root, ".hidden"));
        // JSONSerialization pretty-prints empty containers with a blank line.
        File.WriteAllText(file, "{\"other\": [], \"more\": {}, \"version\": 1}");
        NoteOperations.SetDefaultNoteFolder(_root, "X");
        Assert.Equal("{\n  \"defaultFolder\" : \"X\",\n  \"more\" : {\n\n  },\n  \"other\" : [\n\n  ],\n  \"version\" : 1\n}", File.ReadAllText(file));
    }

    [Theory]
    [InlineData("Notes/Untitled.md", "Meeting notes", null, "Meeting notes")]
    [InlineData("Notes/Untitled 3.md", "Meeting notes", "Untitled", "Meeting notes")]
    [InlineData("Notes/Plan.md", "Plan v2", "Plan", "Plan v2")]
    [InlineData("Notes/Plan 2.md", "Plan v2", "Plan", "Plan v2")]
    [InlineData("Notes/My own name.md", "Plan v2", "Plan", null)]
    [InlineData("Notes/plan v2.md", "Plan v2", "Plan", null)]
    [InlineData(".trash/Untitled.md", "Title", null, null)]
    [InlineData("Notes/Untitled.md", "  ", null, null)]
    public void FileNameFollowsTitleLikeMacTitleFileSync(string path, string title, string? opened, string? expected) =>
        Assert.Equal(expected, NoteOperations.TitleFileSync(path, title, opened));

    [Fact]
    public void TablesRoundTripAndEditLikeTheMac()
    {
        var source = "| Name | Notes |\r\n|:--|--:|\r\n|Ana|a \\| b|\r\n";
        var table = MarkdownTable.Parse(source)!;
        Assert.Equal(["Name", "Notes"], table.Rows[0]);
        Assert.Equal("a | b", table.Rows[1][1]);
        Assert.Equal([TableAlignment.Left, TableAlignment.Right], table.Alignments);
        Assert.Equal("| Name | Notes |\r\n|:--|--:|\r\n|Ana|a \\| b|", table.Markdown);
        table.Rows[1][0] = "Rui";
        table.InsertColumn(1);
        table.Alignments[1] = TableAlignment.Center;
        table.InsertRow(2);
        Assert.Equal("| Name |  | Notes |\r\n| :--- | :---: | ---: |\r\n| Rui |  | a \\| b |\r\n|  |  |  |", table.Markdown);
        table.RemoveRow(0);
        Assert.Equal(["Rui", "", "a | b"], table.Rows[0]);
        Assert.Null(MarkdownTable.Parse("| a |\n| b |\n"));
        var sheet = MarkdownTable.Spreadsheet("A\tB\n1\t\"x\ty\"\n")!;
        Assert.Equal([["A", "B"], ["1", "x\ty"]], sheet.Rows);
        Assert.Null(MarkdownTable.Spreadsheet("Instructions\n\n# Prompt\n\tIndented step\nTranslate this.\n", requireTabbedRows: true));
        Assert.Null(MarkdownTable.Spreadsheet("A\t\"Unclosed\nB\tC", requireTabbedRows: true));
        Assert.NotNull(MarkdownTable.Spreadsheet("A\tB\n1\t2", requireTabbedRows: true));
    }

    [Fact]
    public void CodeHighlightTokenizesLikeTheMac()
    {
        var code = "let x = 42 // answer\nprint(\"hi\")";
        var tokens = CodeHighlight.Tokens(code, "swift").Select(token => (code.Substring(token.Start, token.Length), token.Token)).ToList();
        Assert.Equal([("let", CodeToken.Keyword), ("42", CodeToken.Number), ("// answer", CodeToken.Comment), ("\"hi\"", CodeToken.Text)], tokens);
        Assert.Empty(CodeHighlight.Tokens(code, "brainfuck"));
        Assert.Equal([("SELECT", CodeToken.Keyword)], CodeHighlight.Tokens("SELECT", "SQL").Select(token => ("SELECT", token.Token)));
        Assert.Equal("python", CodeHighlight.FenceLanguage("```python {.x}\n"));
        Assert.Equal("", CodeHighlight.FenceLanguage("```\n"));
    }

    [Fact]
    public void AttachmentsFollowTheMacNaming()
    {
        Assert.Equal("Report Q1.pdf", NoteOperations.ImportName("Report Q1.pdf"));
        Assert.Equal("a-b-c.png", NoteOperations.ImportName("a/b:c.png"));
        Assert.Equal("shot.png", NoteOperations.ImportName("0b2f1d4e-1111-4222-8333-944445555666-shot.png"));
        Assert.Equal("Attachment", NoteOperations.ImportName("..."));
        var path = NoteOperations.ImportAsset(_root, "My shot.png", [1, 2, 3]);
        Assert.Matches("^assets/[0-9a-f-]{36}-My shot.png$", path);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar))));
        Assert.Equal("![My shot.png](assets/x-My%20shot.png)", NoteOperations.AttachmentMarkdown("assets/x-My shot.png", "My shot.png"));
        Assert.Equal("[a\\[1\\].pdf](assets/a%5B1%5D.pdf)", NoteOperations.AttachmentMarkdown("assets/a[1].pdf", "a[1].pdf"));
        Assert.Equal("# T\r\n\r\n![x](y)\r\n", NoteOperations.AppendBlock("# T\r\n", "\n![x](y)\n"));
        Assert.Equal("# T\n\n![x](y)\n", NoteOperations.AppendBlock("# T", "![x](y)"));
    }

    [Theory]
    [InlineData("See @pla", 4, "pla")]
    [InlineData("@", 0, "")]
    [InlineData("(@Ana", 1, "Ana")]
    [InlineData("mail me@host", -1, null)]
    [InlineData("Link [[Road", 5, "Road")]
    [InlineData("first\nsecond [[x", 13, "x")]
    [InlineData("done [[a]] ok", -1, null)]
    public void LinkTriggersMatchMacOS(string before, int start, string? query)
    {
        var trigger = NoteOperations.LinkTrigger(before);
        Assert.Equal(start, trigger?.Start ?? -1);
        Assert.Equal(query, trigger?.Query);
    }

    [Fact]
    public void LinkCompletionRanksAndInserts()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Work"));
        File.WriteAllText(Path.Combine(_root, "Work", "Café plan.md"), "---\nzerus-id: c1\n---\n# Café plan\n");
        File.WriteAllText(Path.Combine(_root, "Plan.md"), "# Plan\n");
        File.WriteAllText(Path.Combine(_root, "Other.md"), "# Other\n");
        var notes = Vault.Scan(_root);
        Assert.Equal(["Plan.md", "Work/Café plan.md"], NoteOperations.LinkCandidates(notes, "plan").Select(note => note.Path));
        Assert.Equal(["Work/Café plan.md"], NoteOperations.LinkCandidates(notes, "cafe").Select(note => note.Path));
        Assert.Equal("[[zerus:c1|Café plan]]", NoteOperations.LinkMarkdown(notes.Single(note => note.Path == "Work/Café plan.md")));
        Assert.Equal("[[Plan|Plan]]", NoteOperations.LinkMarkdown(notes.Single(note => note.Path == "Plan.md")));
        Assert.Equal("Plan.md", NoteOperations.CreateLinkTarget(_root, notes, "plan", "Work"));
        var created = NoteOperations.CreateLinkTarget(_root, notes, "New idea", "Work");
        Assert.Equal("Work/New idea.md", created);
        Assert.Matches("^---\nzerus-id: [0-9a-f-]{36}\n---\n# New idea\n\n$", File.ReadAllText(Path.Combine(_root, "Work", "New idea.md")));
    }

    [Theory]
    [InlineData("Notes/Plan.md", "# Plan\n", "[[Plan]]")]
    [InlineData("Notes/Plan.md", "No heading\n", "[[Plan]]")]
    [InlineData("A.md", "# Q&A [draft]\n", "[Q\\&A \\[draft\\]](#zerus-note:Q%26A%20%5Bdraft%5D%7CQ%26A%20%5Bdraft%5D)")]
    public void NoteLinksMatchTheAppleFormat(string path, string content, string expected) =>
        Assert.Equal(expected, NoteOperations.NoteLink(path, content));

    [Theory]
    [InlineData("# Title\n\nTwo **bold** words and [a link](https://x.y).\n", 7)]
    [InlineData("- [ ] task one\n- item\n\n![image alt](a.png)\n", 3)]
    [InlineData("```\nlet x = 1\n```\n| A | B |\n|---|---|\n| c d | e |\n", 9)]
    [InlineData("See [[Note|the label]] here.\n", 4)]
    public void WordCountCountsVisibleWords(string markdown, int expected) =>
        Assert.Equal(expected, WordCount.Count(BlockDocument.Parse(markdown)));
}
