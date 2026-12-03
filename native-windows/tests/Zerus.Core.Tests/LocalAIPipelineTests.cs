using Zerus.Core.LocalAI;

namespace Zerus.Core.Tests;

public sealed class LocalAIPipelineTests
{
    /// <summary>Replies with the scripted answers in order and records the prompts.</summary>
    private sealed class ScriptedModel(params string[] replies) : ILocalLanguageModel
    {
        private readonly Queue<string> _replies = new(replies);

        public List<(string System, string User)> Prompts { get; } = [];

        public Task<string> GenerateAsync(string system, string user, string? schema, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            Prompts.Add((system, user));
            return Task.FromResult(_replies.Dequeue());
        }
    }

    [Fact]
    public async Task AskCitesGroundedNotesAndStatesTheSchema()
    {
        var model = new ScriptedModel("""Sure! ```json {"evidence":["Launch moved to 9 May"],"answer":"It moved to 9 May.","found":true,"sources":[]} ```""");
        var answer = await new LocalAIPipelines(model).AskAsync("When is the launch?", [
            new LocalAIAskSource("Plan", "Work/Plan.md", "# Plan\n\nLaunch moved to **9 May** after review."),
            new LocalAIAskSource("Plan", "Personal/Plan.md", "# Plan\n\nBuy groceries."),
        ]);
        Assert.True(answer.Found);
        Assert.True(answer.Verified);
        Assert.Equal(["Work/Plan.md"], answer.Sources);
        Assert.Equal("It moved to 9 May.", answer.Answer);
        Assert.Contains("<note id=\"Plan-2\">", model.Prompts[0].User, StringComparison.Ordinal);
        Assert.Contains("JSON schema", model.Prompts[0].System, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EditRetriesOnceWithTheReasonThenApplies()
    {
        var model = new ScriptedModel(
            """{"edits":[{"find":"- [ ] Book","replace":"- [x] Book"}]}""",
            """{"edits":[{"find":"- [ ] Book tickets","replace":"- [x] Book tickets"}]}""");
        var note = "# Trip\n\n- [ ] Book tickets\n- [ ] Book hotel\n";
        var result = await new LocalAIPipelines(model).EditAsync(note, "tick the tickets");
        Assert.Equal("# Trip\n\n- [x] Book tickets\n- [ ] Book hotel\n", result.Result);
        Assert.Contains("excerpt occurs 2 times", model.Prompts[1].User, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnusableOutputUsesTheMacMessages()
    {
        var error = await Assert.ThrowsAsync<LocalAIException>(() => new LocalAIPipelines(new ScriptedModel("no json here")).AppendAsync("# A", "add"));
        Assert.Equal("The on-device model returned an unusable answer. Try rephrasing.", error.Message);
        var empty = await Assert.ThrowsAsync<LocalAIException>(() => new LocalAIPipelines(new ScriptedModel("<think>hmm</think>")).SummarizeAsync("# A"));
        Assert.Equal("The on-device model returned nothing. Try rephrasing.", empty.Message);
        var edit = await Assert.ThrowsAsync<LocalAIException>(() => new LocalAIPipelines(new ScriptedModel(
            """{"edits":[{"find":"missing","replace":"x"}]}""", """{"edits":[{"find":"missing","replace":"x"}]}""")).EditAsync("# A", "change"));
        Assert.Equal("The change couldn't be applied safely (excerpt not found: missing). Try a more specific instruction.", edit.Message);
    }

    [Fact]
    public async Task PropertiesKeepListsAndWriteFrontmatter()
    {
        var note = "---\nzerus-id: 1\ntags: [a, b]\nstatus: draft\n---\n# Note\n";
        var current = LocalAIPipelines.Properties(note);
        Assert.True(current["tags"].IsList);
        Assert.False(current.ContainsKey("zerus-id"));
        var ops = await new LocalAIPipelines(new ScriptedModel(
            """{"ops":[{"op":"set","key":"tags","value":["a"]},{"op":"set","key":"status","value":["done"]},{"op":"remove","key":"missing","value":[]}]}""")).PropertiesAsync(current, "finish it");
        var applied = LocalAIPipelines.Properties(LocalAIPipelines.ApplyProperties(note, ops));
        Assert.Equal(["a"], applied["tags"].Values);
        Assert.True(applied["tags"].IsList);
        Assert.Equal("done", applied["status"].Display);
    }

    [Fact]
    public async Task CreateAppendAndRewriteReturnTheirText()
    {
        var pipelines = new LocalAIPipelines(new ScriptedModel(
            """{"title":"Packing list","body":"- Passport"}""", """{"text":"## Next steps\n\n- Call Ana"}""", """{"text":"Shorter."}"""));
        Assert.Equal(("Packing list", "- Passport"), await pipelines.CreateAsync("packing list"));
        var appended = LocalAIPipelines.Appending(await pipelines.AppendAsync("# A\nBody", "next steps"), "# A\nBody");
        Assert.Equal("# A\nBody\n\n## Next steps\n\n- Call Ana\n", appended);
        Assert.Equal("Shorter.", await pipelines.RewriteAsync("A long sentence.", "# A\nA long sentence.", "shorten"));
    }

    [Fact]
    public void GroundingIgnoresCaseAccentsAndMarkdown()
    {
        Assert.True(LocalAIGrounding.IsGrounded("Reunião em LISBOA", "A **reuniao** em _Lisboa_."));
        Assert.False(LocalAIGrounding.IsGrounded("Meeting in Porto", "Meeting in Lisbon."));
    }
}
