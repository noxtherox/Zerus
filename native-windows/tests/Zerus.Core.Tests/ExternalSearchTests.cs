using System.Text;
using Zerus.Core.Links.External;
using Zerus.Core.Search;

namespace Zerus.Core.Tests;

public sealed class ExternalSearchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-external-search-{Guid.CreateVersion7()}");

    public ExternalSearchTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Projects"));
        Directory.CreateDirectory(Path.Combine(_root, "Device"));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Write(string content)
    {
        var path = Path.Combine(_root, "Projects", "Plan.md");
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }

    [Fact]
    public void ExternalNotesAreSearchableWithTheirKindAndLocation()
    {
        var store = new ExternalNotes(Path.Combine(_root, "Device"));
        var snapshot = store.Open(Write("---\nstatus: active\n---\n# Orbit plan\n\nLaunch the heliotrope probe.\n"));
        var engine = new SearchEngine();
        engine.ReplaceExternal([ExternalSearch.Read(store, snapshot.Entry)]);

        var hit = Assert.Single(engine.Search("heliotrope").Hits);
        Assert.Equal(SearchKind.External, hit.Item.Kind);
        Assert.Equal(SearchTarget.External, hit.Item.Target);
        Assert.Equal(snapshot.Entry.Id.ToString("D"), hit.Item.TargetId);
        Assert.Equal("Orbit plan", hit.Item.Title);
        Assert.Equal("External notes · Projects", hit.Item.Location);
        Assert.Equal("External notes", SearchKinds.DisplayName(SearchKind.External));
        Assert.Single(engine.Search("heliotrope", new SearchFilters { Kind = SearchKind.External }).Hits);
        Assert.Empty(engine.Search("heliotrope", new SearchFilters { Kind = SearchKind.Notes }).Hits);
        Assert.Single(engine.Search("", new SearchFilters { Property = "status", Value = "active" }).Hits);
    }

    [Fact]
    public void AKeptDraftIsSearchedAndAMissingOriginalSaysWhy()
    {
        var store = new ExternalNotes(Path.Combine(_root, "Device"));
        var snapshot = store.Open(Write("# Orbit plan\n\nOriginal words.\n"));
        store.KeepDraft(ExternalDraft.Create(snapshot.Entry.Id, snapshot.Entry.Name, snapshot.Bytes, "# Orbit plan\n\nDraft marmalade words.\n"), null);

        var record = ExternalSearch.Read(store, snapshot.Entry);
        Assert.True(record.Draft);
        Assert.Contains("marmalade", record.Content, StringComparison.Ordinal);
        Assert.Null(record.Issue);

        File.WriteAllText(snapshot.Path, "# Orbit plan\n\nChanged elsewhere.\n");
        Assert.Equal("The original changed; search is showing your kept draft.", ExternalSearch.Read(store, snapshot.Entry).Issue);

        File.Delete(snapshot.Path);
        var missing = ExternalSearch.Read(store, snapshot.Entry);
        Assert.True(missing.Draft);
        Assert.Equal("The original is unavailable. Locate it in External notes.", missing.Issue);

        var other = Path.Combine(_root, "Projects", "Other.md");
        File.WriteAllText(other, "# Other plan\n");
        var otherEntry = store.Open(other).Entry;
        File.Delete(other);
        var gone = ExternalSearch.Read(store, otherEntry);
        Assert.Null(gone.Content);
        var engine = new SearchEngine();
        engine.ReplaceExternal([gone]);
        Assert.Equal("The original is unavailable. Locate it in External notes.", Assert.Single(engine.Search("Other").Hits).Item.Preview);
    }

    [Fact]
    public void ModifiedFilterOffersTheMacRanges()
    {
        var engine = new SearchEngine();
        var now = DateTimeOffset.UtcNow;
        engine.ReplaceExternal([
            new SearchExternalSource(Guid.NewGuid(), "Recent.md", "Projects", "C:/Projects/Recent.md", "# Recent kiwi", now.AddDays(-3).ToUnixTimeMilliseconds(), false, null),
            new SearchExternalSource(Guid.NewGuid(), "Older.md", "Projects", "C:/Projects/Older.md", "# Older kiwi", now.AddDays(-200).ToUnixTimeMilliseconds(), false, null),
        ]);
        Assert.Equal(2, engine.Search("kiwi", new SearchFilters { Days = 365 }, now: now).Total);
        Assert.Equal(1, engine.Search("kiwi", new SearchFilters { Days = 30 }, now: now).Total);
        Assert.Equal(1, engine.Search("kiwi", new SearchFilters { Days = 7 }, now: now).Total);
    }
}
