using System.Security.Cryptography;
using System.Text;
using Zerus.App.Links;
using Zerus.Core.LocalAI;

namespace Zerus.App.LocalAI;

/// <summary>Where one vault's semantic index stands (macOS <c>IndexProgress</c>).</summary>
internal sealed record LocalAIIndexProgress(int Indexed, int Total, bool Running, string? Issue);

/// <summary>
/// The per-vault semantic index on this PC (macOS NativeLocalAI index
/// section and MacLocalAIIndexing): the vault's notes are handed to
/// <see cref="LocalAISearchIndex"/> and new or changed notes are embedded in
/// the background. Stored only on this PC
/// (<c>%LOCALAPPDATA%\Zerus\WinUI\LocalAI\Index</c>, never synced). Gated
/// like the rest of on-device AI: nothing runs unless the model is ready.
/// </summary>
internal static class LocalAIIndexing
{
    private static readonly Dictionary<string, LocalAISearchIndex> Indexes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, LocalAIIndexProgress> States = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lock Sync_ = new();
    private static CancellationTokenSource? _running;
    private static ILocalEmbedding? _embedder;
    private static readonly Dictionary<string, IReadOnlyList<LocalAINote>> LastNotes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised (on any thread) when a vault's progress changes.</summary>
    public static event Action<string>? Changed;

    public static LocalAIIndexProgress Progress(string root)
    {
        lock (Sync_) return States.GetValueOrDefault(root) ?? new LocalAIIndexProgress(0, 0, false, null);
    }

    private static void Report(string root, LocalAIIndexProgress progress)
    {
        lock (Sync_) States[root] = progress;
        Changed?.Invoke(root);
    }

    private static string Key(string root) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(root).TrimEnd('\\', '/').ToUpperInvariant())))[..32];

    private static LocalAISearchIndex Index(string root, string modelId)
    {
        lock (Sync_)
        {
            var key = root + "|" + modelId;
            if (Indexes.TryGetValue(key, out var index)) return index;
            var file = Path.Combine(LinkUi.DeviceDirectory, "LocalAI", "Index", Key(root) + ".bin");
            return Indexes[key] = new LocalAISearchIndex(file, modelId);
        }
    }

    private static async Task<ILocalEmbedding> EmbedderAsync() => _embedder ??= await OnDeviceAI.EmbedderAsync();

    /// <summary>Hands the vault's notes to its index and embeds what changed (debounced by the caller).</summary>
    public static void Sync(string root, IReadOnlyList<LocalAINote> notes)
    {
        if (!OnDeviceAI.CanGenerate) return;
        lock (Sync_) LastNotes[root] = notes;
        _running?.Cancel();
        var cancellation = _running = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try
            {
                var embedder = await EmbedderAsync();
                var index = Index(root, embedder.ModelId);
                index.SetNotes(notes);
                var status = index.Status();
                Report(root, new LocalAIIndexProgress(status.IndexedNotes, status.Notes, false, null));
                if (status.IsComplete) return;
                Report(root, new LocalAIIndexProgress(status.IndexedNotes, status.Notes, true, null));
                await index.UpdateAsync(embedder, (done, total) =>
                    Report(root, new LocalAIIndexProgress(status.Notes - total + done, status.Notes, true, null)), cancellation: cancellation.Token);
                var final = index.Status();
                Report(root, new LocalAIIndexProgress(final.IndexedNotes, final.Notes, false, null));
            }
            catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException)
            {
                var current = Progress(root);
                Report(root, current with { Running = false });
            }
            catch (Exception error) when (error is LocalAIException or IOException or UnauthorizedAccessException)
            {
                var current = Progress(root);
                Report(root, current with { Running = false, Issue = error.Message });
            }
        });
    }

    /// <summary>Rebuild Index: drops this vault's vectors and indexes every note again.</summary>
    public static async Task RebuildAsync(string root)
    {
        IReadOnlyList<LocalAINote>? notes;
        lock (Sync_) notes = LastNotes.GetValueOrDefault(root);
        if (!OnDeviceAI.CanGenerate || notes is null) return;
        _running?.Cancel();
        try
        {
            var embedder = await EmbedderAsync();
            await Task.Run(() => Index(root, embedder.ModelId).Reset());
        }
        catch (Exception error) when (error is LocalAIException or IOException or UnauthorizedAccessException)
        {
            Report(root, Progress(root) with { Running = false, Issue = error.Message });
            return;
        }
        Sync(root, notes);
    }

    /// <summary>The folder with every vault's index on this PC.</summary>
    public static string IndexFolder => Path.Combine(LinkUi.DeviceDirectory, "LocalAI", "Index");

    /// <summary>Whether any index is stored on this PC (macOS diskUsage &gt; 0).</summary>
    public static bool HasStoredIndexes()
    {
        try
        {
            return Directory.Exists(IndexFolder) && Directory.EnumerateFileSystemEntries(IndexFolder).Any();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Delete (macOS deleteModels' index part): stops indexing, closes
    /// and removes every vault's index on this PC. Notes are not touched; an
    /// index is built again when its notes change or with Rebuild Index.</summary>
    public static async Task<string?> DeleteAllAsync()
    {
        _running?.Cancel();
        List<string> roots;
        lock (Sync_)
        {
            foreach (var index in Indexes.Values) index.Dispose();
            Indexes.Clear();
            roots = [.. States.Keys];
            States.Clear();
        }
        string? issue = null;
        await Task.Run(() =>
        {
            try
            {
                if (Directory.Exists(IndexFolder)) Directory.Delete(IndexFolder, recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                issue = "The search indexes couldn't be deleted: " + error.Message;
            }
        });
        foreach (var root in roots) Changed?.Invoke(root);
        return issue;
    }

    /// <summary>Notes for Ask (macOS askSources): the best hits with their
    /// properties and most relevant passages. Embeddings when the index is
    /// complete, keyword ranking (BM25) otherwise.</summary>
    public static async Task<List<LocalAIAskSource>> AskSourcesAsync(string root, IReadOnlyList<LocalAINote> notes, string question, int count = 4, int passages = 3, CancellationToken cancellation = default)
    {
        ILocalEmbedding? embedder = null;
        LocalAISearchIndex index;
        try
        {
            embedder = await EmbedderAsync();
            index = Index(root, embedder.ModelId);
        }
        catch (LocalAIException)
        {
            index = Index(root, "keyword-only");
        }
        index.SetNotes(notes);
        if (!index.Status().IsComplete) embedder = null;
        var hits = await index.SearchAsync(question, embedder, count, cancellation);
        var byPath = notes.ToDictionary(note => note.Path, StringComparer.Ordinal);
        var sources = new List<LocalAIAskSource>();
        foreach (var hit in hits)
        {
            var properties = byPath.TryGetValue(hit.Path, out var note) ? note.Properties : string.Empty;
            var parts = (await index.PassagesAsync(hit.Path, question, embedder, passages + 1, cancellation))
                .Where(part => !part.StartsWith("Properties:\n", StringComparison.Ordinal)).Take(passages);
            var header = "# " + hit.Title + "\n\n" + (properties.Length == 0 ? string.Empty : "Properties:\n" + properties + "\n\n");
            sources.Add(new LocalAIAskSource(hit.Title, hit.Path, header + string.Join("\n…\n", parts)));
        }
        return sources;
    }
}
