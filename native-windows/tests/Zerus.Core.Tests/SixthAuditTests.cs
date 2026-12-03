using Zerus.Core.Editing;
using Zerus.Core.Links;
using Zerus.Core.LocalAI;
using Zerus.Core.Search;

namespace Zerus.Core.Tests;

/// <summary>Sixth-audit parity gaps: on-device AI on the note body and typed
/// properties, Ask follow-ups, New Note with AI, dates, file search formats,
/// HTML download staging and CLI metadata flags.</summary>
public sealed class SixthAuditTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-sixth-{Guid.NewGuid()}");

    public SixthAuditTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class ScriptedModel(params string[] replies) : ILocalLanguageModel
    {
        private int _next;

        public List<string> Users { get; } = [];

        public Task<string> GenerateAsync(string system, string user, string? schema, CancellationToken cancellation)
        {
            Users.Add(user);
            return Task.FromResult(replies[_next++]);
        }
    }

    // ---- On-device AI works on the body; front matter is kept byte for byte ----

    [Fact]
    public async Task EditSeesOnlyTheBodyAndKeepsFrontMatterBytes()
    {
        const string note = "---\r\nzerus-id: 6f1c\r\ntags: [a, \"b\"]  # keep\r\n---\r\n# Plan\r\n- [ ] Book tickets\r\n";
        var body = LocalAIActions.Body(note);
        Assert.Equal("# Plan\r\n- [ ] Book tickets\r\n", body);
        var model = new ScriptedModel("""{"edits":[{"find":"- [ ] Book tickets","replace":"- [x] Book tickets"}]}""");
        var edited = await new LocalAIPipelines(model).EditAsync(body, "tick it");
        Assert.DoesNotContain("zerus-id", model.Users[0], StringComparison.Ordinal);
        var result = LocalAIActions.WithBody(note, edited.Result);
        Assert.Equal("---\r\nzerus-id: 6f1c\r\ntags: [a, \"b\"]  # keep\r\n---\r\n# Plan\r\n- [x] Book tickets\r\n", result);
    }

    [Fact]
    public void RewriteAndAppendPlaceTextInTheBody()
    {
        const string body = "One.\nTwo.\n";
        Assert.Equal("Select the text to rewrite first.", LocalAIActions.RewriteIssue("  ", body));
        // A selection found twice can't be placed.
        Assert.NotNull(LocalAIActions.RewriteIssue(".", body));
        Assert.Null(LocalAIActions.RewriteIssue("Two.\n", body));
        Assert.Equal("One.\n2.\n", LocalAIActions.Rewritten(body, "Two.\n", "2."));
        Assert.Equal("One.\nTwo.\n\nAdded\n", LocalAIPipelines.Appending("Added", body));
        Assert.Equal("---\nk: v\n---\nNew\n", LocalAIActions.WithBody("---\nk: v\n---\nOld\n", "New\n"));
        Assert.Equal("New", LocalAIActions.WithBody("Old", "New"));
    }

    [Fact]
    public void AskFollowUpsCarryTheLastTwoAnswers()
    {
        var previous = LocalAIActions.AskPrevious([("Q1", "A1"), ("Q2", null), ("Q3", "A3"), ("Q4", "A4")]);
        Assert.Equal(["Q: Q3\nA: A3", "Q: Q4\nA: A4"], previous);
        Assert.Equal("Next", LocalAIActions.AskQuestion("Next", []));
        Assert.Equal("Earlier in this conversation:\nQ: Q3\nA: A3\nQ: Q4\nA: A4\n\nQuestion: Next", LocalAIActions.AskQuestion("Next", previous));
        var retrieval = LocalAIActions.AskRetrieval("Next", ["Q: x\nA: " + new string('y', 400)]);
        Assert.Equal("Next\n" + ("Q: x\nA: " + new string('y', 400))[..300], retrieval);
        Assert.Equal(6, LocalAIActions.MaxAskTurns);
    }

    [Fact]
    public void NewNoteBodyDropsARepeatedTitleHeading()
    {
        Assert.Equal("- Passport", LocalAIActions.BodyWithoutTitle("\n# packing list \n\n- Passport\n", "Packing list"));
        Assert.Equal("# Other\n- Passport", LocalAIActions.BodyWithoutTitle("# Other\n- Passport", "Packing list"));
        Assert.Equal("---\nzerus-id: x\n---\n# Packing list\n\n- Passport\n",
            LocalAIActions.NewNoteContent("---\nzerus-id: x\n---\n# Packing list\n\n", "# Packing list\n- Passport", "Packing list"));
        Assert.Equal("---\nzerus-id: x\n---\n# T\n\n\n", LocalAIActions.NewNoteContent("---\nzerus-id: x\n---\n# T\n\n", "", "T"));
    }

    // ---- Change Properties writes typed values ----

    private static PropertyDefinition Definition(string name, PropertyType type, params string[] options) =>
        new(name, type, string.Empty, options, Multiple: false, Hidden: false);

    private static LocalAIPropertyOperation Set(string key, params string[] values) => new(LocalAIPropertyKind.Set, key, values);

    [Fact]
    public void PropertiesAreTypedByTheirDefinitions()
    {
        const string note = "---\nzerus-id: x\n---\nBody\n";
        PropertyDefinition[] definitions = [Definition("Done", PropertyType.Checkbox), Definition("Score", PropertyType.Number), Definition("Status", PropertyType.List, "open", "closed"), Definition("Due", PropertyType.Date)];
        var result = LocalAIPipelines.ApplyProperties(note, [Set("done", "Yes"), Set("Score", "4.5"), Set("Status", "open"), Set("Due", "2026-12-31"), Set("topic", "AI")], definitions);
        Assert.Equal("---\nzerus-id: x\ndone: true\nScore: 4.5\nStatus: [\"open\"]\nDue: \"2026-12-31\"\ntopic: \"AI\"\n---\nBody\n", result);
        // Without definitions, a single value is text.
        Assert.Equal("---\nzerus-id: x\ndone: \"Yes\"\n---\nBody\n", LocalAIPipelines.ApplyProperties(note, [Set("done", "Yes")]));
    }

    [Fact]
    public void PropertiesRefuseRelationsAndInvalidValues()
    {
        const string note = "---\nzerus-id: x\n---\nBody\n";
        var relation = Assert.Throws<NoteOperationException>(() => LocalAIPipelines.ApplyProperties(note, [Set("Project", "A")], [Definition("Project", PropertyType.Relation)]));
        Assert.Equal("Relations need their dedicated editor; Project was left unchanged.", relation.Message);
        Assert.Throws<NoteOperationException>(() => LocalAIPipelines.ApplyProperties(note, [Set("Due", "2026-02-30")], [Definition("Due", PropertyType.Date)]));
        Assert.Throws<NoteOperationException>(() => LocalAIPipelines.ApplyProperties(note, [Set("Score", "many")], [Definition("Score", PropertyType.Number)]));
        Assert.Throws<NoteOperationException>(() => LocalAIPipelines.ApplyProperties(note, [Set("Status", "maybe")], [Definition("Status", PropertyType.List, "open")]));
    }

    [Fact]
    public void ComplexPropertiesAreHiddenFromTheModel()
    {
        var properties = LocalAIPipelines.Properties("---\nzerus-id: x\nnested:\n  a: 1\ntags: [a]\ndone: true\n---\n");
        Assert.Equal(["done", "tags"], properties.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("true", properties["done"].Display);
    }

    // ---- Dates ----

    [Fact]
    public void DatesDisplayOnlyRealDaysAndTimestamps()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("Plus2", TimeSpan.FromHours(2), "Plus2", "Plus2");
        Assert.False(NumericDateFormat.IsDay("2026-02-30"));
        Assert.True(NumericDateFormat.IsDay("2024-02-29"));
        Assert.False(NumericDateFormat.IsDay("2100-02-29"));
        Assert.Equal("2026-02-30", NumericDateFormat.Display("2026-02-30", "DD/MM/YYYY"));
        Assert.Equal("2026-02-30", PropertyEditing.FormatDay("2026-02-30", "DD/MM/YYYY"));
        Assert.Equal("31.12.2026", NumericDateFormat.Display("2026-12-31", "DD.MM.YYYY"));
        Assert.Equal("01/01/2027", NumericDateFormat.Display("2026-12-31T23:30:00Z", "DD/MM/YYYY", zone));
        Assert.Equal("01/01/2027", NumericDateFormat.Display("2026-12-31T23:30Z", "DD/MM/YYYY", zone));
        Assert.Equal("01/01/2027", NumericDateFormat.Display("2026-12-31T23:30:00.250+00:00", "DD/MM/YYYY", zone));
        Assert.Equal("31/12/2026", NumericDateFormat.Display("2026-12-31T23:30", "DD/MM/YYYY", zone));
        Assert.Equal("2026-12-31T25:00", NumericDateFormat.Display("2026-12-31T25:00", "DD/MM/YYYY", zone));
        Assert.Equal("next week", NumericDateFormat.Display("next week", "DD/MM/YYYY"));
        Assert.Equal("31/12/2026", NumericDateFormat.Display("2026-12-31", "unknown"));
    }

    [Fact]
    public void TypedDatesFollowTheChosenFormat()
    {
        Assert.Equal("2026-03-04", NumericDateFormat.Parse(" 4/3/2026 ", "DD/MM/YYYY"));
        Assert.Equal("2026-03-04", NumericDateFormat.Parse("3/4/2026", "MM/DD/YYYY"));
        Assert.Equal("2026-03-04", NumericDateFormat.Parse("4.3.2026", "DD.MM.YYYY"));
        Assert.Equal("2026-03-04", NumericDateFormat.Parse("2026-3-4", "YYYY-MM-DD"));
        Assert.Null(NumericDateFormat.Parse("2026-03-04", "DD/MM/YYYY"));
        Assert.Null(NumericDateFormat.Parse("30/02/2026", "DD/MM/YYYY"));
        Assert.Null(NumericDateFormat.Parse("1/1/26", "DD/MM/YYYY"));
        Assert.Null(NumericDateFormat.Parse("001/1/2026", "DD/MM/YYYY"));
        Assert.Equal(string.Empty, NumericDateFormat.Parse("  ", "DD/MM/YYYY"));
        Assert.Null(PropertyEditing.ParseDay("  ", "DD/MM/YYYY"));
        Assert.Equal("2026-12-31", NumericDateFormat.LocalDay("2026-12-31"));
        Assert.Null(NumericDateFormat.LocalDay("2026-02-30"));
    }

    // ---- File search formats ----

    [Fact]
    public void FileSearchIndexesTheMacFormats()
    {
        foreach (var name in new[] { "paper.tex", "Guide.RST", "data.jsonl", "notes.markdown", "a.md", "x.PDF", "script.zsh" })
        {
            Assert.Null(FileSearchFormats.FilenameOnly(name));
        }
        Assert.Equal("Filename only: rich text document extraction is not available yet.", FileSearchFormats.FilenameOnly("letter.rtf"));
        foreach (var name in new[] { "Program.cs", "setup.ps1", "photo.png", "README", ".bashrc", "folder/file." })
        {
            Assert.Equal("Filename only: content search is not available for this format.", FileSearchFormats.FilenameOnly(name));
        }
        Assert.True(FileSearchFormats.IsPdf("docs/Report.Pdf"));
        Assert.False(FileSearchFormats.IsPdf("report.bin"));
    }

    // ---- HTML downloads ----

    private string Full(string name) => Path.Combine(_root, name);

    [Fact]
    public void DownloadsCommitOnlyOverAnUnchangedDestination()
    {
        var fresh = HtmlDownloadTarget.Prepare(Full("new.bin"));
        File.WriteAllText(fresh.Temporary, "downloaded");
        fresh.Commit();
        Assert.Equal("downloaded", File.ReadAllText(Full("new.bin")));
        Assert.False(File.Exists(fresh.Temporary));

        File.WriteAllText(Full("same.bin"), "old");
        var replace = HtmlDownloadTarget.Prepare(Full("same.bin"));
        File.WriteAllText(replace.Temporary, "new");
        replace.Commit();
        Assert.Equal("new", File.ReadAllText(Full("same.bin")));

        File.WriteAllText(Full("changed.bin"), "old");
        var changed = HtmlDownloadTarget.Prepare(Full("changed.bin"));
        File.WriteAllText(changed.Temporary, "new");
        File.WriteAllText(Full("changed.bin"), "edited meanwhile");
        var error = Assert.Throws<NoteOperationException>(changed.Commit);
        Assert.Equal("The download destination changed while transferring. Its current file was preserved.", error.Message);
        Assert.Equal("edited meanwhile", File.ReadAllText(Full("changed.bin")));
        Assert.False(File.Exists(changed.Temporary));

        var appeared = HtmlDownloadTarget.Prepare(Full("appeared.bin"));
        File.WriteAllText(appeared.Temporary, "new");
        File.WriteAllText(Full("appeared.bin"), "someone else");
        Assert.Throws<NoteOperationException>(appeared.Commit);
        Assert.Equal("someone else", File.ReadAllText(Full("appeared.bin")));

        File.WriteAllText(Full("removed.bin"), "old");
        var removed = HtmlDownloadTarget.Prepare(Full("removed.bin"));
        File.WriteAllText(removed.Temporary, "new");
        File.Delete(Full("removed.bin"));
        Assert.Throws<NoteOperationException>(removed.Commit);
        Assert.False(File.Exists(Full("removed.bin")));

        Directory.CreateDirectory(Full("folder"));
        Assert.Throws<NoteOperationException>(() => HtmlDownloadTarget.Prepare(Full("folder")));
    }

    // ---- Code sheet ----

    [Fact]
    public void CodeOnlyEditsKeepTheWholeInfoStringAndOpeningFence()
    {
        var document = BlockDocument.Parse("``` python title=\"a.py\"\nx = 1\n```\n\n~~~{r}\ny\n~~~\n");
        Assert.Equal("python title=\"a.py\"", document.Blocks[0].CodeLanguage);
        Assert.Equal("{r}", document.Blocks[2].CodeLanguage);
        // Saving the sheet untouched rewrites nothing.
        Assert.True(document.ReplaceCode(0, "x = 1", "python title=\"a.py\""));
        Assert.Equal("``` python title=\"a.py\"\nx = 1\n```\n\n~~~{r}\ny\n~~~\n", document.Serialize());
        // Only the code changes: the opening line keeps its spacing and info string.
        Assert.True(document.ReplaceCode(0, "x = 2", "python title=\"a.py\""));
        Assert.True(document.ReplaceCode(2, "z", "{r}"));
        Assert.Equal("``` python title=\"a.py\"\nx = 2\n```\n\n~~~{r}\nz\n~~~\n", document.Serialize());
        // A new info string is written straight after the fence.
        Assert.True(document.ReplaceCode(0, "x = 2", "py"));
        Assert.StartsWith("```py\nx = 2\n```\n", document.Serialize(), StringComparison.Ordinal);
    }

    [Fact]
    public void FencesGrowAndSwitchToTildesLikeTheMac()
    {
        // A code line starting with the fence's character lengthens the fence, whatever follows it.
        var document = BlockDocument.Parse("```js\na\n```\n");
        Assert.True(document.ReplaceCode(0, "  ```` not a fence", "js"));
        Assert.Equal("`````js\n  ```` not a fence\n`````\n", document.Serialize());
        // A backtick in the info string: tildes, at least as long as the old fence.
        document = BlockDocument.Parse("````js\na\n````\n");
        Assert.True(document.ReplaceCode(0, "a", "a`b"));
        Assert.Equal("~~~~a`b\na\n~~~~\n", document.Serialize());
        Assert.Equal("a`b", document.Blocks[0].CodeLanguage);
        // An unclosed fence is closed by an edit; CRLF is kept.
        document = BlockDocument.Parse("```js\r\na\r\n");
        Assert.True(document.ReplaceCode(0, "b", "js"));
        Assert.Equal("```js\r\nb\r\n```\r\n", document.Serialize());
    }

    // ---- CLI metadata ----

    [Fact]
    public void CliSetupTidiesFlagsAndAddsRandomIds()
    {
        File.WriteAllText(Full("A.md"), "---\nzerus-pinned: \"TRUE\"\nzerus-archived: False # kept\n---\n# A\n");
        File.WriteAllText(Full("B.md"), "---\nzerus-id: 0190f0d1-2c3a-7b4e-8f00-0123456789ab\nzerus-pinned: true\n---\n# B\n");
        File.WriteAllText(Full("C.md"), "---\nzerus-archived: maybe\n---\n# C\n");

        var review = CliMetadata.Prepare(_root);

        // As on the Mac, an unquoted False already reads as a checkbox and keeps its spelling.
        var a = review.NoteChanges.Single(change => change.Path == "A.md").After;
        Assert.Matches("^---\nzerus-pinned: true\nzerus-archived: False # kept\nzerus-id: [0-9a-f-]{36}\n---\n# A\n$", a);
        var id = Guid.Parse(a.Split("zerus-id: ")[1][..36]);
        Assert.Equal(4, id.Version);
        Assert.DoesNotContain(review.NoteChanges, change => change.Path == "B.md");
        Assert.Contains(review.Issues, issue => issue.StartsWith("C.md: ", StringComparison.Ordinal));
    }

    [Fact]
    public void NewNoteIdsAreVersionFour()
    {
        var (content, id) = NoteEdit.EnsureNoteId("# A\n");
        Assert.Equal(4, id.Version);
        Assert.Contains(id.ToString("D"), content, StringComparison.Ordinal);
    }

    [Fact]
    public void EnterAfterAZeroOrMaximumNumberContinuesLikeTheMac()
    {
        // MacBlockPrefix.next: 0 continues as 1; the nine-digit limit repeats its marker.
        var zero = BlockDocument.Parse("0. zero\n");
        zero.Split(0, 4);
        Assert.Equal("0. zero\n1. \n", zero.Serialize());
        var max = BlockDocument.Parse("999999999. x\n");
        max.Split(0, 1);
        Assert.Equal("999999999. x\n999999999. \n", max.Serialize());
    }
}
