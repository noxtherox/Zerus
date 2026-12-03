using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Zerus.Core.LocalAI;

/// <summary>Produces embeddings for the semantic index (the Windows language
/// model's embedding vectors, or a fake in tests). Port of the Apple
/// <c>LocalAIEmbedding</c>.</summary>
public interface ILocalEmbedding
{
    /// <summary>Identifies the vector space; a different id rebuilds the index.</summary>
    string ModelId { get; }

    Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellation);
}

/// <summary>A note as the local AI sees it (Apple <c>LocalAINote</c>).</summary>
public sealed record LocalAINote(string Path, string Content)
{
    public (string Frontmatter, string Body) Parts => LocalAIMarkdownParts.Split(Content);

    /// <summary><c>title:</c> property, else the first <c># </c> heading, else the file name.</summary>
    public string Title
    {
        get
        {
            var (frontmatter, body) = Parts;
            foreach (var line in frontmatter.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!line.StartsWith("title:", StringComparison.Ordinal)) continue;
                var value = line[6..].Trim().Trim('"', '\'');
                if (value.Length > 0) return value;
            }
            foreach (var line in body.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(5))
            {
                if (line.StartsWith("# ", StringComparison.Ordinal)) return line[2..].Trim();
            }
            return System.IO.Path.GetFileNameWithoutExtension(Path.Replace('\\', '/').Split('/')[^1]);
        }
    }

    /// <summary>The properties as readable lines, without Zerus-managed keys.</summary>
    public string Properties
    {
        get
        {
            var lines = new List<string>();
            var skipping = false;
            foreach (var raw in Parts.Frontmatter.Split('\n'))
            {
                var trimmed = raw.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
                if ((raw.Length > 0 && char.IsWhiteSpace(raw[0])) || trimmed.StartsWith("- ", StringComparison.Ordinal))
                {
                    if (!skipping) lines.Add("  " + trimmed);
                    continue;
                }
                var key = trimmed.Split(':', 2)[0];
                skipping = key.StartsWith("zerus-", StringComparison.OrdinalIgnoreCase);
                if (!skipping) lines.Add(trimmed);
            }
            return string.Join('\n', lines);
        }
    }

    /// <summary>SHA-256 of the content; a note is re-embedded only when it changes.</summary>
    public string ContentHash => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Content)));
}

public static class LocalAIMarkdownParts
{
    /// <summary>Splits YAML frontmatter (without the fences) from the body.</summary>
    public static (string Frontmatter, string Body) Split(string raw)
    {
        var text = raw.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (!text.StartsWith("---\n", StringComparison.Ordinal)) return (string.Empty, text);
        var rest = text[4..];
        var end = rest.IndexOf("\n---\n", StringComparison.Ordinal);
        var fence = 5;
        if (end < 0 && rest.EndsWith("\n---", StringComparison.Ordinal))
        {
            end = rest.Length - 4;
            fence = 4;
        }
        if (end < 0) return (string.Empty, text);
        var body = rest[(end + fence)..];
        if (body.StartsWith('\n')) body = body[1..];
        return (rest[..end], body);
    }
}

/// <summary>A searchable passage of a note.</summary>
public sealed record LocalAIChunk(string Path, int Ordinal, string Title, string Text)
{
    public string EmbeddingText => LocalAIEmbeddingPrompt.Document(Title, Text);
}

public static class LocalAIEmbeddingPrompt
{
    public static string Query(string text) => "task: search result | query: " + text;

    public static string Document(string title, string text) => "title: " + (title.Length == 0 ? "none" : title) + " | text: " + text;
}

public static class LocalAIChunker
{
    /// <summary>Bumped whenever chunking changes, so indexes rebuild.</summary>
    public const int Version = 2;

    /// <summary>Heading sections, then paragraphs packed up to <paramref name="maxCharacters"/>; properties first.</summary>
    public static List<LocalAIChunk> Chunks(LocalAINote note, int maxCharacters = 900)
    {
        var title = note.Title;
        var sections = new List<string>();
        var current = new StringBuilder();
        foreach (var line in note.Parts.Body.Split('\n'))
        {
            if (line.StartsWith('#') && current.ToString().Trim().Length > 0)
            {
                sections.Add(current.ToString());
                current.Clear();
            }
            current.Append(line).Append('\n');
        }
        if (current.ToString().Trim().Length > 0) sections.Add(current.ToString());

        var texts = new List<string>();
        foreach (var section in sections)
        {
            var buffer = string.Empty;
            foreach (var paragraph in section.Split("\n\n"))
            {
                if (buffer.Length + paragraph.Length > maxCharacters && buffer.Length > 0)
                {
                    texts.Add(buffer);
                    buffer = string.Empty;
                }
                if (paragraph.Length > maxCharacters)
                {
                    for (var start = 0; start < paragraph.Length; start += maxCharacters)
                    {
                        texts.Add(paragraph.Substring(start, Math.Min(maxCharacters, paragraph.Length - start)));
                    }
                }
                else
                {
                    buffer += (buffer.Length == 0 ? string.Empty : "\n\n") + paragraph;
                }
            }
            if (buffer.Trim().Length > 0) texts.Add(buffer);
        }
        texts = texts.Select(text => text.Trim()).Where(text => text.Length > 0).ToList();
        var properties = note.Properties;
        if (properties.Length > 0) texts.Insert(0, "Properties:\n" + (properties.Length > maxCharacters ? properties[..maxCharacters] : properties));
        if (texts.Count == 0) texts.Add(title);
        return texts.Select((text, index) => new LocalAIChunk(note.Path, index, title, text)).ToList();
    }
}

public static class LocalAIText
{
    /// <summary>Case-, diacritic- and width-insensitive form used for matching.</summary>
    public static string Normalize(string s)
    {
        var decomposed = s.Normalize(NormalizationForm.FormKD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            builder.Append(c == ' ' ? ' ' : char.ToLowerInvariant(c));
        }
        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    public static bool IsCjk(char c) => c is (>= '぀' and <= 'ヿ') or (>= '㐀' and <= '䶿') or (>= '一' and <= '鿿') or (>= '가' and <= '힯') or (>= '豈' and <= '﫿');

    /// <summary>Lowercased, diacritic-folded word tokens; CJK runs become bigrams.</summary>
    public static List<string> Tokens(string s)
    {
        var tokens = new List<string>();
        var word = new StringBuilder();
        var cjk = new StringBuilder();
        void FlushWord()
        {
            if (word.Length > 1 || (word.Length == 1 && char.IsNumber(word[0]))) tokens.Add(word.ToString());
            word.Clear();
        }
        void FlushCjk()
        {
            if (cjk.Length == 1) tokens.Add(cjk.ToString());
            for (var i = 0; i < cjk.Length - 1; i++) tokens.Add(cjk.ToString(i, 2));
            cjk.Clear();
        }
        foreach (var c in Normalize(s))
        {
            if (IsCjk(c))
            {
                FlushWord();
                cjk.Append(c);
            }
            else if (char.IsLetterOrDigit(c) || char.IsNumber(c))
            {
                FlushCjk();
                word.Append(c);
            }
            else
            {
                FlushWord();
                FlushCjk();
            }
        }
        FlushWord();
        FlushCjk();
        return tokens;
    }
}

/// <summary>Okapi BM25 over chunk texts: ranking while the embedding index
/// builds or without embeddings.</summary>
public sealed class LocalAIBM25
{
    private readonly List<Dictionary<string, int>> _docs = [];
    private readonly List<int> _lengths = [];
    private readonly Dictionary<string, int> _df = new(StringComparer.Ordinal);
    private readonly double _averageLength;

    public LocalAIBM25(IEnumerable<string> texts)
    {
        foreach (var text in texts)
        {
            var tf = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var token in LocalAIText.Tokens(text)) tf[token] = tf.GetValueOrDefault(token) + 1;
            foreach (var key in tf.Keys) _df[key] = _df.GetValueOrDefault(key) + 1;
            _docs.Add(tf);
            _lengths.Add(tf.Values.Sum());
        }
        _averageLength = (double)_lengths.Sum() / Math.Max(1, _docs.Count);
    }

    public double[] Scores(string query, double k1 = 1.2, double b = 0.75)
    {
        var terms = LocalAIText.Tokens(query).ToHashSet(StringComparer.Ordinal);
        double n = _docs.Count;
        var scores = new double[_docs.Count];
        for (var i = 0; i < _docs.Count; i++)
        {
            foreach (var term in terms)
            {
                if (!_docs[i].TryGetValue(term, out var f)) continue;
                double d = _df.GetValueOrDefault(term);
                var idf = Math.Log(1 + ((n - d + 0.5) / (d + 0.5)));
                scores[i] += idf * f * (k1 + 1) / (f + (k1 * (1 - b + (b * _lengths[i] / Math.Max(1e-9, _averageLength)))));
            }
        }
        return scores;
    }
}

public sealed record LocalAISearchHit(string Path, string Title, double Score, string Passage, bool ExactMatch);

public readonly record struct LocalAIIndexStatus(int Notes, int IndexedNotes)
{
    public bool IsComplete => IndexedNotes >= Notes;
}

/// <summary>
/// The per-device semantic index for one vault (Apple
/// <c>LocalAISearchIndex</c>): chunk embeddings stored on this PC only
/// (never in the vault, never synced), incremental by content hash.
/// Embeddings rank notes once every note is indexed; BM25 while it builds or
/// without embeddings. Notes containing every quoted phrase or code/number of
/// the query move to the top. The Mac keeps it in SQLite; Windows keeps the
/// same data in one binary file, written atomically.
/// </summary>
public sealed class LocalAISearchIndex : IDisposable
{
    private const string Magic = "ZAIX";
    private const int FormatVersion = 1;

    private readonly string _file;
    private readonly string _identity;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, string> _indexedHashes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(LocalAIChunk Chunk, float[] Vector)>> _vectors = new(StringComparer.Ordinal);
    private Dictionary<string, LocalAINote> _notes = new(StringComparer.Ordinal);
    private Dictionary<string, string> _hashes = new(StringComparer.Ordinal);
    private Dictionary<string, string> _normalized = new(StringComparer.Ordinal);
    private List<LocalAIChunk> _chunks = [];
    private LocalAIBM25? _bm25;

    public LocalAISearchIndex(string file, string embeddingModelId)
    {
        _file = file;
        _identity = embeddingModelId + "#chunks-v" + LocalAIChunker.Version.ToString(CultureInfo.InvariantCulture);
        Load();
    }

    public void Dispose() => _gate.Dispose();

    /// <summary>Replaces the corpus with the vault's current notes (no embedding; keyword ranking works at once).</summary>
    public void SetNotes(IEnumerable<LocalAINote> current)
    {
        _gate.Wait();
        try
        {
            var notes = new Dictionary<string, LocalAINote>(StringComparer.Ordinal);
            foreach (var note in current) notes[note.Path] = note;
            _notes = notes;
            _hashes = notes.ToDictionary(pair => pair.Key, pair => pair.Value.ContentHash, StringComparer.Ordinal);
            _normalized = notes.ToDictionary(pair => pair.Key, pair => LocalAIText.Normalize(pair.Value.Content), StringComparer.Ordinal);
            _chunks = notes.Values.OrderBy(note => note.Path, StringComparer.Ordinal).SelectMany(note => LocalAIChunker.Chunks(note)).ToList();
            _bm25 = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public LocalAIIndexStatus Status()
    {
        _gate.Wait();
        try
        {
            return StatusLocked();
        }
        finally
        {
            _gate.Release();
        }
    }

    private LocalAIIndexStatus StatusLocked() =>
        new(_notes.Count, _hashes.Count(pair => _indexedHashes.TryGetValue(pair.Key, out var hash) && hash == pair.Value));

    /// <summary>Embeds new or changed notes and drops deleted ones. Cancellable;
    /// finished batches are kept. <paramref name="progress"/> gets (done, total) notes.</summary>
    public async Task UpdateAsync(ILocalEmbedding embedder, Action<int, int>? progress = null, int batchSize = 16, CancellationToken cancellation = default)
    {
        // The lock is held only to read and store, never while embedding, so
        // Ask and search keep working during a long build (the Mac's actor).
        List<LocalAINote> stale;
        Dictionary<string, string> hashes;
        var dirty = false;
        await _gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            foreach (var path in _indexedHashes.Keys.Where(path => !_notes.ContainsKey(path)).ToList())
            {
                _indexedHashes.Remove(path);
                _vectors.Remove(path);
                dirty = true;
            }
            hashes = new Dictionary<string, string>(_hashes, StringComparer.Ordinal);
            stale = _notes.Values
                .Where(note => !_indexedHashes.TryGetValue(note.Path, out var hash) || hash != hashes[note.Path])
                .OrderBy(note => note.Path, StringComparer.Ordinal)
                .ToList();
        }
        finally
        {
            _gate.Release();
        }
        var done = 0;
        progress?.Invoke(done, stale.Count);
        var lastSave = DateTime.UtcNow;
        try
        {
            for (var start = 0; start < stale.Count; start += batchSize)
            {
                cancellation.ThrowIfCancellationRequested();
                var batch = stale.Skip(start).Take(batchSize).ToList();
                var batchChunks = batch.Select(note => LocalAIChunker.Chunks(note)).ToList();
                var vectors = await embedder.EmbedAsync(batchChunks.SelectMany(chunks => chunks.Select(chunk => chunk.EmbeddingText)).ToList(), cancellation).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                await _gate.WaitAsync(cancellation).ConfigureAwait(false);
                try
                {
                    var offset = 0;
                    for (var i = 0; i < batch.Count; i++)
                    {
                        var stored = new List<(LocalAIChunk, float[])>();
                        foreach (var chunk in batchChunks[i]) stored.Add((chunk, Normalized(vectors[offset++])));
                        // Skip a note that changed or went away while it was embedded.
                        if (!_hashes.TryGetValue(batch[i].Path, out var current) || current != hashes[batch[i].Path]) continue;
                        _vectors[batch[i].Path] = stored;
                        _indexedHashes[batch[i].Path] = current;
                    }
                    dirty = true;
                    if (DateTime.UtcNow - lastSave > TimeSpan.FromSeconds(20))
                    {
                        Save();
                        dirty = false;
                        lastSave = DateTime.UtcNow;
                    }
                }
                finally
                {
                    _gate.Release();
                }
                done += batch.Count;
                progress?.Invoke(done, stale.Count);
            }
        }
        finally
        {
            if (dirty)
            {
                await _gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    Save();
                }
                finally
                {
                    _gate.Release();
                }
            }
        }
    }

    /// <summary>Removes every stored vector (Rebuild Index).</summary>
    public void Reset()
    {
        _gate.Wait();
        try
        {
            _indexedHashes.Clear();
            _vectors.Clear();
            Save();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<List<LocalAISearchHit>> SearchAsync(string query, ILocalEmbedding? embedder, int limit = 10, CancellationToken cancellation = default)
    {
        var trimmed = query.Trim();
        await _gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (trimmed.Length == 0 || _chunks.Count == 0) return [];
            var best = new Dictionary<string, (double Score, LocalAIChunk Chunk)>(StringComparer.Ordinal);
            if (embedder is not null && StatusLocked().IsComplete)
            {
                var q = Normalized((await embedder.EmbedAsync([LocalAIEmbeddingPrompt.Query(trimmed)], cancellation).ConfigureAwait(false))[0]);
                foreach (var (path, chunks) in _vectors)
                {
                    if (!_notes.ContainsKey(path)) continue;
                    foreach (var (chunk, vector) in chunks)
                    {
                        var score = Dot(q, vector);
                        if (!best.TryGetValue(path, out var current) || score > current.Score) best[path] = (score, chunk);
                    }
                }
            }
            else
            {
                _bm25 ??= new LocalAIBM25(_chunks.Select(chunk => chunk.Title + "\n" + chunk.Text));
                var scores = _bm25.Scores(trimmed);
                for (var i = 0; i < _chunks.Count; i++)
                {
                    if (scores[i] <= 0) continue;
                    var path = _chunks[i].Path;
                    if (!best.TryGetValue(path, out var current) || scores[i] > current.Score) best[path] = (scores[i], _chunks[i]);
                }
            }
            var exactTerms = ExactTerms(trimmed).Select(LocalAIText.Normalize).ToList();
            bool Exact(string path) => exactTerms.Count > 0 && _normalized.TryGetValue(path, out var content) && exactTerms.All(term => content.Contains(term, StringComparison.Ordinal));
            if (exactTerms.Count > 0)
            {
                foreach (var chunk in _chunks)
                {
                    if (!best.ContainsKey(chunk.Path) && Exact(chunk.Path)) best[chunk.Path] = (double.NegativeInfinity, chunk);
                }
            }
            return best
                .Select(pair => new LocalAISearchHit(pair.Key, pair.Value.Chunk.Title, pair.Value.Score, pair.Value.Chunk.Text, Exact(pair.Key)))
                .OrderByDescending(hit => hit.ExactMatch)
                .ThenByDescending(hit => hit.Score)
                .ThenBy(hit => hit.Path, StringComparer.Ordinal)
                .Take(limit)
                .ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Passages of <paramref name="path"/> ranked by relevance to <paramref name="query"/>, in note order (Ask context).</summary>
    public async Task<List<string>> PassagesAsync(string path, string query, ILocalEmbedding? embedder, int limit, CancellationToken cancellation = default)
    {
        await _gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var noteChunks = _chunks.Where(chunk => chunk.Path == path).ToList();
            if (noteChunks.Count <= limit) return noteChunks.Select(chunk => chunk.Text).ToList();
            if (embedder is not null && _indexedHashes.TryGetValue(path, out var hash) && _hashes.TryGetValue(path, out var currentHash) && hash == currentHash
                && _vectors.TryGetValue(path, out var vectors))
            {
                var q = Normalized((await embedder.EmbedAsync([LocalAIEmbeddingPrompt.Query(query)], cancellation).ConfigureAwait(false))[0]);
                return vectors.OrderByDescending(entry => Dot(q, entry.Vector)).Take(limit).OrderBy(entry => entry.Chunk.Ordinal).Select(entry => entry.Chunk.Text).ToList();
            }
            var scores = new LocalAIBM25(noteChunks.Select(chunk => chunk.Text)).Scores(query);
            return noteChunks.Select((chunk, index) => (chunk, score: scores[index]))
                .OrderByDescending(entry => entry.score).Take(limit).OrderBy(entry => entry.chunk.Ordinal).Select(entry => entry.chunk.Text).ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Quoted phrases plus tokens that look like codes or numbers ("INV-2291", "A7691B", "2026", "3.14").</summary>
    public static List<string> ExactTerms(string query)
    {
        var terms = new List<string>();
        var rest = query;
        foreach (var (open, close) in new[] { ("\"", "\""), ("“", "”"), ("«", "»"), ("「", "」") })
        {
            while (true)
            {
                var start = rest.IndexOf(open, StringComparison.Ordinal);
                if (start < 0) break;
                var end = rest.IndexOf(close, start + open.Length, StringComparison.Ordinal);
                if (end < 0) break;
                var phrase = rest[(start + open.Length)..end].Trim();
                if (phrase.Length > 0) terms.Add(phrase);
                rest = rest.Remove(start, end + close.Length - start);
            }
        }
        var separators = rest.Where(c => char.IsWhiteSpace(c) || ",;:!?()[]".Contains(c)).Distinct().ToArray();
        foreach (var raw in rest.Split(separators, StringSplitOptions.RemoveEmptyEntries))
        {
            var token = raw.Trim('.', '\'', '’');
            var digits = token.Count(char.IsNumber);
            var letters = token.Count(char.IsLetter);
            var codeLike = digits > 0 && (letters > 0 || token.Contains('-', StringComparison.Ordinal) || token.Contains('/', StringComparison.Ordinal));
            if ((digits >= 3 && letters == 0) || (codeLike && token.Length >= 3)) terms.Add(token);
        }
        return terms;
    }

    private static double Dot(float[] a, float[] b)
    {
        if (a.Length != b.Length) return 0;
        double sum = 0;
        for (var i = 0; i < a.Length; i++) sum += a[i] * b[i];
        return sum;
    }

    private static float[] Normalized(float[] vector)
    {
        double sum = 0;
        foreach (var value in vector) sum += value * value;
        if (sum <= 0) return vector;
        var scale = (float)(1 / Math.Sqrt(sum));
        return vector.Select(value => value * scale).ToArray();
    }

    // ---- Storage ----

    private void Load()
    {
        if (!File.Exists(_file)) return;
        try
        {
            using var reader = new BinaryReader(File.OpenRead(_file), Encoding.UTF8);
            if (reader.ReadString() != Magic || reader.ReadInt32() != FormatVersion || reader.ReadString() != _identity) return;
            var notes = reader.ReadInt32();
            var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 0; i < notes; i++) hashes[reader.ReadString()] = reader.ReadString();
            var chunks = reader.ReadInt32();
            var vectors = new Dictionary<string, List<(LocalAIChunk, float[])>>(StringComparer.Ordinal);
            for (var i = 0; i < chunks; i++)
            {
                var chunk = new LocalAIChunk(reader.ReadString(), reader.ReadInt32(), reader.ReadString(), reader.ReadString());
                var vector = new float[reader.ReadInt32()];
                for (var j = 0; j < vector.Length; j++) vector[j] = reader.ReadSingle();
                if (!vectors.TryGetValue(chunk.Path, out var list)) vectors[chunk.Path] = list = [];
                list.Add((chunk, vector));
            }
            foreach (var (path, hash) in hashes) _indexedHashes[path] = hash;
            foreach (var (path, list) in vectors) _vectors[path] = list;
        }
        catch (Exception error) when (error is IOException or EndOfStreamException or UnauthorizedAccessException or FormatException)
        {
            // A damaged index is rebuilt.
            _indexedHashes.Clear();
            _vectors.Clear();
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_file)!);
        var temporary = _file + ".tmp";
        using (var writer = new BinaryWriter(File.Create(temporary), Encoding.UTF8))
        {
            writer.Write(Magic);
            writer.Write(FormatVersion);
            writer.Write(_identity);
            writer.Write(_indexedHashes.Count);
            foreach (var (path, hash) in _indexedHashes)
            {
                writer.Write(path);
                writer.Write(hash);
            }
            var entries = _vectors.Where(pair => _indexedHashes.ContainsKey(pair.Key)).SelectMany(pair => pair.Value).ToList();
            writer.Write(entries.Count);
            foreach (var (chunk, vector) in entries)
            {
                writer.Write(chunk.Path);
                writer.Write(chunk.Ordinal);
                writer.Write(chunk.Title);
                writer.Write(chunk.Text);
                writer.Write(vector.Length);
                foreach (var value in vector) writer.Write(value);
            }
        }
        File.Move(temporary, _file, overwrite: true);
    }
}
