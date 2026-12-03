using Zerus.Core.Search;

namespace Zerus.Core.Tests;

/// <summary>Search Everything's result groups and formatted preview
/// (MacSearchView groups / previewBody / MacSearchMarkdown).</summary>
public sealed class SearchMarkdownTests
{
    private static readonly long Now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static ScannedNote Note(string path, string content)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        var metadata = Metadata.ReadNoteMetadataOrDefault(content);
        return new ScannedNote(
            metadata.Id, path, path, Frontmatter.NoteTitle(content, name), content,
            metadata.Pinned, metadata.Archived, Metadata.ContentRevision(content),
            Now, Frontmatter.NoteProperties(content));
    }

    private static SearchEngine Engine()
    {
        var engine = new SearchEngine();
        engine.Rebuild(
        [
            Note("Nebula.md", "---\nstatus: Ready\n---\n# Nebula\n\nNebula body"),
            Note("Other.md", "# Other\n\nmentions nebula"),
            Note(".zerus/links/nebula.md", "---\nzerus-link-url: https://example.com/nebula\n---\n# Nebula link\n\nhttps://example.com/nebula"),
        ]);
        engine.ReplaceTasks([new SearchTaskSource("t1", "Nebula task", "", "Inbox", "high", "", "", false, Now)]);
        return engine;
    }

    [Fact]
    public void GroupsFollowBestRankedItemAndKeepRankWithinGroups()
    {
        var result = Engine().Search("nebula");
        var groups = SearchMarkdown.Groups(result);
        Assert.Equal(result.Hits.Count, groups.Sum(group => group.Hits.Count));
        var firstKinds = new List<SearchKind>();
        foreach (var hit in result.Hits)
        {
            if (!firstKinds.Contains(hit.Item.Kind)) firstKinds.Add(hit.Item.Kind);
        }
        Assert.Equal(firstKinds, groups.Select(group => group.Kind!.Value));
        Assert.Equal(firstKinds.Select(SearchKinds.DisplayName), groups.Select(group => group.Title));
        foreach (var group in groups)
        {
            Assert.Equal(result.Hits.Where(hit => hit.Item.Kind == group.Kind), group.Hits);
        }
        Assert.Contains(groups, group => group.Title == "Saved links");
        Assert.Contains(groups, group => group.Title == "Tasks");
    }

    [Fact]
    public void BrowsingRecentsIsOneRecentGroupOrNothing()
    {
        var engine = Engine();
        Assert.Empty(SearchMarkdown.Groups(engine.Search("")));
        var recent = SearchMarkdown.Groups(engine.Search("", recent: ["note-path:Other.md", "task:t1"]));
        var group = Assert.Single(recent);
        Assert.Equal("Recent", group.Title);
        Assert.Null(group.Kind);
        Assert.Equal(["Other", "Nebula task"], group.Hits.Select(hit => hit.Item.Title));
    }

    [Fact]
    public void ShowMorePagesByEighty()
    {
        var engine = new SearchEngine();
        engine.Rebuild([.. Enumerable.Range(0, 170).Select(index => Note($"N{index}.md", $"# Note {index}\n\nshared word"))]);
        var first = engine.Search("shared");
        Assert.Equal(SearchEngine.PageSize, first.Hits.Count);
        Assert.Equal(170, first.Total);
        var second = engine.Search("shared", limit: 2 * SearchEngine.PageSize);
        Assert.Equal(160, second.Hits.Count);
        Assert.Equal(170, engine.Search("shared", limit: 3 * SearchEngine.PageSize).Hits.Count);
    }

    [Fact]
    public void BodyDropsFrontmatterAndSearchOnlyLines()
    {
        var engine = Engine();
        var note = engine.Search("nebula").Hits.First(hit => hit.Item.TargetId == "Nebula.md").Item;
        Assert.Equal("# Nebula\n\nNebula body", SearchMarkdown.Body(note));
        Assert.Equal("Notes · Vault root", SearchMarkdown.Label(note));
        var task = engine.Search("nebula task").Hits.First(hit => hit.Item.Target == SearchTarget.Task).Item;
        Assert.Equal(task.Preview, SearchMarkdown.Body(task));

        engine.ReplaceExternal([new SearchExternalSource(Guid.NewGuid(), "Ext.md", "Docs", @"C:\Docs\Ext.md", "---\na: b\n---\n# Ext\n\nbody text", Now, false, null)]);
        var external = engine.Search("body text").Hits.First(hit => hit.Item.Target == SearchTarget.External).Item;
        Assert.Equal("# Ext\n\nbody text", SearchMarkdown.Body(external));
        Assert.Equal("External notes · External notes · Docs", SearchMarkdown.Label(external));
    }

    [Fact]
    public void BlocksPortMacSearchMarkdown()
    {
        const string source = "# Title\n\n## Section\nfirst line\nsecond line\n\n- item\n  - nested\n1. numbered\n- [ ] open\n- [x] done\n> quoted\n---\n```swift\nlet a = 1\n\nlet b = 2\n```\n# Title";
        var blocks = SearchMarkdown.Blocks(source, "Title");
        Assert.Equal(
        [
            new SearchPreviewBlock(SearchPreviewBlockKind.Heading, "Section", Level: 2),
            new SearchPreviewBlock(SearchPreviewBlockKind.Paragraph, "first line second line"),
            new SearchPreviewBlock(SearchPreviewBlockKind.Bullet, "item"),
            new SearchPreviewBlock(SearchPreviewBlockKind.Bullet, "nested", Depth: 1),
            new SearchPreviewBlock(SearchPreviewBlockKind.Bullet, "numbered"),
            new SearchPreviewBlock(SearchPreviewBlockKind.Check, "open"),
            new SearchPreviewBlock(SearchPreviewBlockKind.Check, "done", Done: true),
            new SearchPreviewBlock(SearchPreviewBlockKind.Quote, "quoted"),
            new SearchPreviewBlock(SearchPreviewBlockKind.Rule, ""),
            new SearchPreviewBlock(SearchPreviewBlockKind.Code, "let a = 1\n\nlet b = 2"),
            new SearchPreviewBlock(SearchPreviewBlockKind.Heading, "Title", Level: 1),
        ], blocks);
        Assert.Empty(SearchMarkdown.Blocks("# Title\r\n\r\n", "Title"));
        Assert.Equal([new SearchPreviewBlock(SearchPreviewBlockKind.Code, "open")], SearchMarkdown.Blocks("```\r\nopen", "x"));
    }

    [Fact]
    public void InlineStylesRuns()
    {
        Assert.Equal(
        [
            new SearchInlineRun("a ", SearchInlineStyle.None),
            new SearchInlineRun("bold", SearchInlineStyle.Bold),
            new SearchInlineRun(" ", SearchInlineStyle.None),
            new SearchInlineRun("it", SearchInlineStyle.Italic),
            new SearchInlineRun(" ", SearchInlineStyle.None),
            new SearchInlineRun("code *x*", SearchInlineStyle.Code),
            new SearchInlineRun(" ", SearchInlineStyle.None),
            new SearchInlineRun("gone", SearchInlineStyle.Strike),
            new SearchInlineRun(" ", SearchInlineStyle.None),
            new SearchInlineRun("site", SearchInlineStyle.Link),
            new SearchInlineRun(" ", SearchInlineStyle.None),
            new SearchInlineRun("both", SearchInlineStyle.Bold | SearchInlineStyle.Italic),
            new SearchInlineRun(" Target alt *lit* snake_case_name 2 * 3", SearchInlineStyle.None),
        ], SearchMarkdown.Inline("a **bold** _it_ `code *x*` ~~gone~~ [site](https://e.com/a_(b)) ***both*** [[Target|Alias]] ![alt](i.png) \\*lit\\* snake_case_name 2 * 3"));
        Assert.Equal([new SearchInlineRun("**open", SearchInlineStyle.None)], SearchMarkdown.Inline("**open"));
        Assert.Equal([new SearchInlineRun("https://x.org", SearchInlineStyle.Link)], SearchMarkdown.Inline("<https://x.org>"));
        Assert.Equal([new SearchInlineRun("bold", SearchInlineStyle.Bold | SearchInlineStyle.Link), new SearchInlineRun(" label", SearchInlineStyle.Link)], SearchMarkdown.Inline("[**bold** label](#x)"));
    }
}
