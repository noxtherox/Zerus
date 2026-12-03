using System.Diagnostics;
using Zerus.Core.Search;

namespace Zerus.Core.Tests;

/// <summary>Search Everything: ports NativeSearchTests / MacSearchTests
/// (engine-level assertions) and pins the ranking tiers of NativeSearch.score.</summary>
public sealed class SearchTests
{
    private static readonly long Now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static ScannedNote Note(string path, string content, long? modifiedMs = null)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        var metadata = Metadata.ReadNoteMetadataOrDefault(content);
        return new ScannedNote(
            metadata.Id, path, path, Frontmatter.NoteTitle(content, name), content,
            metadata.Pinned, metadata.Archived, Metadata.ContentRevision(content),
            modifiedMs ?? Now, Frontmatter.NoteProperties(content));
    }

    private const string CafePlan = "---\nzerus-id: cafe\nstatus: Ready\nscore: 42.00\nactive: true\ntags: [Swift, iOS]\n---\n# Café plan\n\nNebula discoveries [[Target|Readable alias]]. [**bold** `code` label](#zerus-note:zerus%3Aprivate-id%7Cbold%20code%20label) [website](https://example.com/a_(b)).\n";

    private static SearchEngine Fixture(out ScannedNote cafe)
    {
        cafe = Note("Research/Café plan.md", CafePlan);
        var engine = new SearchEngine();
        engine.Rebuild(
        [
            cafe,
            Note("Other/Cafe planning.md", "# Cafe planning\n\nSupporting research"),
            Note("Other/Body.md", "# Body\n\nCafe plan in prose."),
            Note("Other/Archived.md", "---\nzerus-archived: true\n---\n# Archived nebula"),
            Note(".trash/Hidden.md", "# Hidden nebula"),
            Note(".zerus/links/nebula.md", "---\nzerus-link-id: saved\nzerus-link-url: https://example.com/nebula\n---\n# Nebula reference\n\nhttps://example.com/nebula\n\nA saved page"),
        ]);
        engine.ReplaceTasks([new SearchTaskSource("task", "Review nebula", "", "", "high", "", "", true, Now - 5L * 365 * 86_400_000)]);
        engine.ReplaceFiles([new SearchFileSource("assets/nebula.pdf", Now)]);
        return engine;
    }

    private static List<string> Titles(SearchResult result) => [.. result.Hits.Select(hit => hit.Item.Title)];

    [Fact]
    public void VaultSearchRanksBodyAndAccentsFiltersPropertiesAndIncludesTasksFilesLinksAndDrafts()
    {
        var engine = Fixture(out var cafe);
        var ranked = engine.Search("cafe plan");
        Assert.Equal(["Café plan", "Cafe planning", "Body"], Titles(ranked).Take(3));
        Assert.Equal([600, 550, 300], ranked.Hits.Take(3).Select(hit => hit.Score));
        var first = ranked.Hits[0].Item;
        Assert.Equal("note-id:cafe", first.Id);
        Assert.Contains("Readable alias.", first.Preview, StringComparison.Ordinal);
        Assert.DoesNotContain("Readable aliasTarget", first.Preview, StringComparison.Ordinal);
        Assert.Contains("bold code label website.", first.Preview, StringComparison.Ordinal);
        Assert.DoesNotContain("#zerus-note:", first.Preview, StringComparison.Ordinal);
        // Readable excerpts must not remove original destinations from the index.
        Assert.Equal(["Café plan"], Titles(engine.Search("private-id")));
        Assert.Equal(["Café plan"], Titles(engine.Search("discovreies")));
        Assert.Empty(engine.Search("cfe").Hits); // Short words do not use fuzzy matching.

        engine.Update(cafe with { Content = cafe.Content + "\nUnsaved pulsar" }, draft: true);
        Assert.True(engine.Search("pulsar").Hits[0].Item.Draft);

        foreach (var (key, value) in new[] { ("status", "ready"), ("score", "42"), ("active", "true"), ("tags", "ios") })
        {
            var result = engine.Search("", new SearchFilters { Property = key, Value = value });
            Assert.Equal(["Café plan"], Titles(result));
        }

        var all = engine.Search("nebula");
        Assert.Equal(
            new HashSet<SearchKind> { SearchKind.Notes, SearchKind.Tasks, SearchKind.Links, SearchKind.Files },
            all.Hits.Select(hit => hit.Item.Kind).ToHashSet());
        Assert.DoesNotContain(all.Hits, hit => hit.Item.Title == "Hidden nebula" || hit.Item.Archived);

        var tasks = engine.Search("nebula", new SearchFilters { Kind = SearchKind.Tasks, Status = "completed", Priority = "high" });
        Assert.Equal(["task:task"], tasks.Hits.Select(hit => hit.Item.Id));

        Assert.Contains(engine.Search("nebula", new SearchFilters { IncludeArchived = true }).Hits, hit => hit.Item.Archived);
        Assert.Equal(["Café plan"], Titles(engine.Search("", new SearchFilters { Folder = "Research" })));
        Assert.Empty(engine.Search("nebula", new SearchFilters { Days = 1 }, now: DateTimeOffset.UtcNow.AddDays(3)).Hits);

        var recent = engine.Search("", recent: ["task:task", "note-id:cafe", "missing"], limit: 1);
        Assert.True(recent.BrowsingRecent);
        Assert.Equal(2, recent.Total);
        Assert.Equal(["task:task"], recent.Hits.Select(hit => hit.Item.Id));
        Assert.Equal("", recent.Hits[0].Snippet);
    }

    [Fact]
    public void FiltersOfferFoldersAndPropertiesAndPropertyFiltersAreCaseSensitiveOnKeys()
    {
        var engine = new SearchEngine();
        engine.Rebuild(
        [
            Note("Work/Café plan.md", "---\nzerus-id: cafe\nStatus: Draft\n---\n# Café plan\n\nNebula discoveries.\n"),
            Note("Work/Other.md", "# Other\n\nCafe plan in the body.\n"),
            Note("Root.md", "# Root\n"),
            Note(".zerus/links/Reference.md", "---\nzerus-link-id: link\nzerus-link-url: https://example.com/nebula\n---\n# Nebula reference\n"),
        ]);
        var result = engine.Search("");
        Assert.Equal(["Saved links", "Vault root", "Work"], result.Folders);
        Assert.Equal(["Status"], result.Properties);
        Assert.Equal(["Café plan"], Titles(engine.Search("", new SearchFilters { Kind = SearchKind.Notes, Property = "Status", Value = "draft" })));
        Assert.Empty(engine.Search("", new SearchFilters { Property = "status" }).Hits);
        Assert.Equal(["Saved links"], engine.Search("", new SearchFilters { Kind = SearchKind.Links }).Folders);
        var link = Assert.Single(engine.Search("reference").Hits);
        Assert.Equal(SearchKind.Links, link.Item.Kind);
        Assert.Equal("Saved links", link.Subtitle);
    }

    [Fact]
    public void ScoreTiersThenRecencyThenIdOrderResults()
    {
        var engine = new SearchEngine();
        engine.Rebuild(
        [
            Note("a/Exact.md", "# Moon rocket\n", Now - 1000),
            Note("b/Prefix.md", "# Moon rocket launch\n", Now - 1000),
            Note("c/Contains.md", "# The moon rocket\n", Now - 1000),
            Note("d/AllWords.md", "# Rocket to the moon\n", Now - 1000),
            Note("e/Mixed.md", "# Moon notes\n\nA rocket.\n", Now - 1000),
            Note("f/TitleTypo.md", "# Moen rockte\n", Now - 1000),
            Note("g/BodyTypo.md", "# Unrelated\n\nmoon rokcet\n", Now - 1000),
            Note("h/Newer.md", "# Other\n\nmoon rocket\n", Now),
            Note("i/Older.md", "# Other\n\nmoon rocket\n", Now - 5000),
            Note("j/Same.md", "# Other\n\nmoon rocket\n", Now - 5000),
            Note("k/None.md", "# Nothing here\n"),
        ]);
        var result = engine.Search("  MOON rocket ");
        Assert.Equal(
            ["a/Exact.md", "b/Prefix.md", "c/Contains.md", "d/AllWords.md", "h/Newer.md", "e/Mixed.md", "i/Older.md", "j/Same.md", "f/TitleTypo.md", "g/BodyTypo.md"],
            result.Hits.Select(hit => hit.Item.TargetId));
        Assert.Equal([600, 550, 500, 450, 300, 300, 300, 300, 150, 100], result.Hits.Select(hit => hit.Score));
        Assert.Equal(10, result.Total);
        Assert.Equal(3, engine.Search("moon rocket", limit: 3).Hits.Count);
        Assert.Equal(10, engine.Search("moon rocket", limit: 3).Total);
    }

    [Fact]
    public void NearAllowsOneEditOnWordsOfFourOrMoreCharacters()
    {
        Assert.True(SearchText.Near("plan", "plan"));
        Assert.True(SearchText.Near("plen", "plan"));      // substitution
        Assert.True(SearchText.Near("palns", "plans"));    // transposition
        Assert.True(SearchText.Near("plans", "plan"));     // extra character in the query
        Assert.True(SearchText.Near("plan", "plans"));     // missing character in the query
        Assert.True(SearchText.Near("discovreies", "discoveries"));
        Assert.False(SearchText.Near("cfe", "cafe"));      // too short
        Assert.True(SearchText.Near("plna", "plan"));      // transposition of the last two
        Assert.False(SearchText.Near("pxax", "plan"));     // two substitutions
        Assert.False(SearchText.Near("plan", "planet"));   // two insertions
    }

    [Fact]
    public void NormalizationFoldsCaseAndDiacriticsAndWordsSplitOnNonAlphanumerics()
    {
        Assert.Equal("cafe creme", SearchText.Fold("Café Crème"));
        Assert.Equal("cafe", SearchText.Fold("Café"));
        Assert.Equal("strasse", SearchText.Fold("Straße"));
        Assert.Equal("angstrom", SearchText.Fold("Ångström"));
        Assert.Equal("한국어", SearchText.Fold("한국어"));
        Assert.Equal(["cafe", "plan", "v2", "日本語", "x"], SearchText.Words("cafe-plan (v2) 日本語_x"));
        var engine = new SearchEngine();
        engine.Rebuild([Note("Crème.md", "# Crème brûlée\n")]);
        Assert.Equal(600, Assert.Single(engine.Search("CREME BRULEE").Hits).Score);
    }

    [Fact]
    public void ExcerptCentersOnTheFirstMatchedWordOrMatchingPropertyLines()
    {
        var filler = string.Concat(Enumerable.Repeat("lorem ipsum ", 20));
        var engine = new SearchEngine();
        engine.Rebuild(
        [
            Note("Long.md", "# Long\n\n" + filler + "the Nébula   appears\nhere " + filler),
            Note("Props.md", "---\nstatus:   In review\nowner: Ana\n---\n# Props\n\nBody text mentions review.\n"),
            Note("Short.md", "# Short\n\nNothing about it.\n"),
        ]);
        var hit = Assert.Single(engine.Search("nebula").Hits);
        Assert.StartsWith("…", hit.Snippet, StringComparison.Ordinal);
        Assert.Contains("the Nébula appears here", hit.Snippet, StringComparison.Ordinal);
        var at = hit.Snippet.IndexOf("Nébula", StringComparison.Ordinal);
        Assert.Equal([new TextRange(at, 6)], hit.SnippetHighlights);
        Assert.True(hit.Snippet.Length <= 241);
        Assert.Equal(hit.Snippet + " · Vault root", hit.Subtitle);

        var props = Assert.Single(engine.Search("review").Hits);
        Assert.Equal("status: In review", props.Snippet);

        // No match in the preview: the snippet starts at the beginning.
        var title = Assert.Single(engine.Search("short").Hits);
        Assert.Equal("Nothing about it.", title.Snippet);
        Assert.Equal([new TextRange(0, 5)], title.TitleHighlights);
    }

    [Fact]
    public void HighlightsMatchEveryTokenIgnoringCaseAndAccents()
    {
        Assert.Equal([new TextRange(0, 4), new TextRange(5, 4)], SearchText.Highlights("Café cafe plan", "CAFE"));
        Assert.Equal([new TextRange(0, 5), new TextRange(6, 4)], SearchText.Highlights("Café plan", "cafe plan"));
        Assert.Equal([new TextRange(0, 9)], SearchText.Highlights("planplans", "plan plans"));
        Assert.Empty(SearchText.Highlights("anything", "   "));
    }

    [Fact]
    public void PreviewDropsTitleSyntaxHtmlAndSavedLinkAddress()
    {
        var engine = new SearchEngine();
        engine.Rebuild(
        [
            Note("P.md", "---\na: b\n---\n# Title\n\n## Sub ##\n\n- [ ] task *one*\n> quote<br>two\n\n<div>\nhidden\n</div>\n\n```swift\nlet x = 1\n```\n\n| A | B |\n|---|---|\n| c | d |\n\n![alt text](i.png) ![](j.png) ---\n"),
        ]);
        var item = Assert.Single(engine.Search("p").Hits).Item;
        Assert.Equal("Sub task one quote two let x = 1 A B c d alt text ---", item.Preview);
    }

    [Fact]
    public void StableIdentityFollowsUniquenessAcrossUpdatesTrashAndRemoval()
    {
        var engine = new SearchEngine();
        engine.Rebuild([Note("A.md", "---\nzerus-id: same\n---\n# Alpha\n"), Note(".trash/B.md", "---\nzerus-id: same\n---\n# Beta\n")]);
        Assert.Equal("note-path:A.md", Assert.Single(engine.Search("alpha").Hits).Item.Id);
        Assert.Empty(engine.Search("beta").Hits);
        engine.Remove(".trash/B.md");
        var alpha = Assert.Single(engine.Search("alpha").Hits).Item;
        Assert.Equal("note-id:same", alpha.Id);
        Assert.Equal("same", alpha.StableId);
        engine.Update(Note("C.md", "---\nzerus-id: same\n---\n# Gamma\n"));
        Assert.Equal("note-path:A.md", Assert.Single(engine.Search("alpha").Hits).Item.Id);
        engine.Update(Note("C.md", "# Gamma\n"));
        Assert.Equal("note-id:same", Assert.Single(engine.Search("alpha").Hits).Item.Id);
        Assert.Equal(2, engine.Count);
    }

    [Fact]
    public void RecentsKeepTheLatestFiftyVisitsMostRecentFirst()
    {
        var recents = new SearchRecents(["b", "a"]);
        recents.Visited("a");
        Assert.Equal(["a", "b"], recents.Items);
        for (var index = 0; index < 60; index++) recents.Visited("n" + index);
        Assert.Equal(SearchRecents.Capacity, recents.Items.Count);
        Assert.Equal("n59", recents.Items[0]);
        recents.Clear();
        Assert.Empty(recents.Items);
    }

    [Fact]
    public void FilteredEmptyQueryListsEverythingByRecencyAndTasksFormatTheirPreview()
    {
        var engine = new SearchEngine();
        engine.Rebuild([Note("Old.md", "# Old\n", Now - 10_000), Note("New.md", "# New\n", Now)]);
        engine.ReplaceTasks([new SearchTaskSource("t", "Call Ana", "Work", "Inbox", "medium", "2026-12-01", "2026-12-03", false, Now - 20_000)]);
        var notes = engine.Search("", new SearchFilters { Kind = SearchKind.Notes });
        Assert.False(notes.BrowsingRecent);
        Assert.Equal(["New", "Old"], Titles(notes));
        var task = Assert.Single(engine.Search("call", new SearchFilters { Status = "open" }).Hits);
        Assert.Equal("Open · Medium priority · Scheduled 2026-12-01 · Due 2026-12-03", task.Item.Preview);
        Assert.Equal("Inbox · Work", task.Item.Location);
        Assert.Empty(engine.Search("call", new SearchFilters { Status = "completed" }).Hits);
        Assert.Empty(engine.Search("old", new SearchFilters { Status = "open" }).Hits);
    }

    [Fact]
    public void IndexesAndQueriesAVaultSizedCorpusQuickly()
    {
        var words = new[] { "orbit", "nebula", "garden", "planning", "rocket", "café", "journal", "meeting", "review", "budget", "travel", "recipe" };
        var notes = new List<ScannedNote>();
        for (var index = 0; index < 650; index++)
        {
            var body = string.Join(' ', Enumerable.Range(0, 600).Select(n => words[(index * 7 + n * 13) % words.Length] + (n % 17)));
            notes.Add(Note($"Folder{index % 20}/Note {index}.md", $"---\nstatus: s{index % 5}\n---\n# Note {index} {words[index % words.Length]}\n\n{body}\n- [ ] item [[Other {index}]]\n", Now - index));
        }
        var engine = new SearchEngine();
        var clock = Stopwatch.StartNew();
        engine.Rebuild(notes);
        var rebuild = clock.Elapsed;
        engine.Search("warmup");
        clock.Restart();
        foreach (var query in new[] { "nebula", "garden plan", "zzzz qqqq", "jurnal", "note 12", "cafe review" })
        {
            engine.Search(query);
        }
        var perQuery = clock.Elapsed / 6;
        // Generous bounds for loaded CI machines; typical numbers are far lower.
        Assert.True(rebuild < TimeSpan.FromSeconds(3), $"rebuild took {rebuild.TotalMilliseconds} ms");
        Assert.True(perQuery < TimeSpan.FromMilliseconds(250), $"query took {perQuery.TotalMilliseconds} ms");
    }
}
