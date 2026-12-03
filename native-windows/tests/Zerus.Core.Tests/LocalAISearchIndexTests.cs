using Zerus.Core.Editing;
using Zerus.Core.LocalAI;

namespace Zerus.Core.Tests;

public sealed class LocalAISearchIndexTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-ai-index-{Guid.CreateVersion7()}");

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    /// <summary>Bag-of-words vectors: notes sharing words with the query score higher.</summary>
    private sealed class WordEmbedding(string id = "test-words") : ILocalEmbedding
    {
        public string ModelId => id;

        public int Calls { get; private set; }

        public Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellation)
        {
            Calls += texts.Count;
            return Task.FromResult(texts.Select(text =>
            {
                var vector = new float[64];
                foreach (var token in LocalAIText.Tokens(text.Split("text: ", 2)[^1].Split("query: ", 2)[^1]))
                {
                    vector[(int)((uint)StringComparer.Ordinal.GetHashCode(token) % 64)] += 1;
                }
                return vector;
            }).ToArray());
        }
    }

    private static readonly LocalAINote[] Notes =
    [
        new("Work/Launch.md", "---\nstatus: active\nzerus-id: 1\n---\n# Launch\n\nThe launch moved to May after the review.\n"),
        new("Personal/Garden.md", "# Garden\n\nPlant tomatoes and basil in spring.\n"),
        new("Work/Invoices.md", "# Invoices\n\nInvoice INV-2291 is paid.\n"),
    ];

    [Fact]
    public void ChunksPutPropertiesFirstWithoutZerusKeys()
    {
        var chunks = LocalAIChunker.Chunks(Notes[0]);
        Assert.Equal("Properties:\nstatus: active", chunks[0].Text);
        Assert.Equal("Launch", chunks[0].Title);
        Assert.Contains(chunks, chunk => chunk.Text.Contains("moved to May", StringComparison.Ordinal));
    }

    [Fact]
    public void ExactTermsFindQuotesAndCodes()
    {
        Assert.Equal(["exact phrase", "INV-2291", "2026"], LocalAISearchIndex.ExactTerms("find \"exact phrase\" INV-2291 in 2026, please"));
    }

    [Fact]
    public async Task KeywordRankingWhileBuildingThenEmbeddings()
    {
        var index = new LocalAISearchIndex(Path.Combine(_root, "vault.bin"), "test-words");
        index.SetNotes(Notes);
        var embedder = new WordEmbedding();
        Assert.Equal(new LocalAIIndexStatus(3, 0), index.Status());

        // Not complete yet: BM25 even with an embedder.
        var keyword = await index.SearchAsync("tomatoes", embedder, limit: 2);
        Assert.Equal("Personal/Garden.md", keyword[0].Path);
        Assert.Equal(0, embedder.Calls);

        var progress = new List<(int, int)>();
        await index.UpdateAsync(embedder, (done, total) => progress.Add((done, total)));
        Assert.Equal(new LocalAIIndexStatus(3, 3), index.Status());
        Assert.Equal((3, 3), progress[^1]);

        var semantic = await index.SearchAsync("launch review", embedder, limit: 3);
        Assert.Equal("Work/Launch.md", semantic[0].Path);

        // A code in the query moves the exact match to the top.
        var exact = await index.SearchAsync("garden INV-2291", embedder, limit: 3);
        Assert.Equal("Work/Invoices.md", exact[0].Path);
        Assert.True(exact[0].ExactMatch);
    }

    [Fact]
    public async Task StoredVectorsSurviveReloadAndOnlyChangesAreEmbedded()
    {
        var file = Path.Combine(_root, "vault.bin");
        var first = new LocalAISearchIndex(file, "test-words");
        first.SetNotes(Notes);
        await first.UpdateAsync(new WordEmbedding());

        var reopened = new LocalAISearchIndex(file, "test-words");
        var changed = Notes.Select(note => note.Path == "Personal/Garden.md" ? note with { Content = note.Content + "\nAlso peppers.\n" } : note).Where(note => note.Path != "Work/Invoices.md").ToList();
        reopened.SetNotes(changed);
        Assert.Equal(new LocalAIIndexStatus(2, 1), reopened.Status());
        var embedder = new WordEmbedding();
        await reopened.UpdateAsync(embedder);
        Assert.Equal(LocalAIChunker.Chunks(changed[1]).Count, embedder.Calls);
        Assert.Equal(new LocalAIIndexStatus(2, 2), reopened.Status());

        // A different embedding model starts over; Reset clears everything.
        var otherModel = new LocalAISearchIndex(file, "other-model");
        otherModel.SetNotes(changed);
        Assert.Equal(0, otherModel.Status().IndexedNotes);
        reopened.Reset();
        Assert.Equal(0, SetAndCount(new LocalAISearchIndex(file, "test-words"), changed));
    }

    private static int SetAndCount(LocalAISearchIndex index, IEnumerable<LocalAINote> notes)
    {
        index.SetNotes(notes);
        return index.Status().IndexedNotes;
    }

    [Fact]
    public async Task PassagesPreferRelevantChunksInNoteOrder()
    {
        var sections = string.Join("\n", Enumerable.Range(1, 6).Select(i => $"## Part {i}\n\n" + (i == 4 ? "The budget is twelve thousand." : $"Filler text number {i}.") + "\n"));
        var note = new LocalAINote("Long.md", "# Long\n\n" + sections);
        var index = new LocalAISearchIndex(Path.Combine(_root, "long.bin"), "test-words");
        index.SetNotes([note]);
        var passages = await index.PassagesAsync("Long.md", "budget twelve", null, limit: 2);
        Assert.Equal(2, passages.Count);
        Assert.Contains(passages, passage => passage.Contains("budget", StringComparison.Ordinal));
    }

    [Fact]
    public void ReplaceBodyIsOneUndoStepAndKeepsTheHeader()
    {
        var document = BlockDocument.Parse("---\nstatus: active\n---\n# Title\n\nOld text.\n");
        document.ReplaceBody("# Title\n\nNew text.\n", new CaretTarget(0, 0));
        Assert.Equal("---\nstatus: active\n---\n# Title\n\nNew text.\n", document.Serialize());
        Assert.NotNull(document.Undo(new CaretTarget(0, 0)));
        Assert.Equal("---\nstatus: active\n---\n# Title\n\nOld text.\n", document.Serialize());
        Assert.NotNull(document.Redo(new CaretTarget(0, 0)));
        Assert.Contains("New text.", document.Serialize(), StringComparison.Ordinal);
    }
}
