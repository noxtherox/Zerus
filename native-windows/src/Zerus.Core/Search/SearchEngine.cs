using System.Globalization;

namespace Zerus.Core.Search;

/// <summary>
/// Port of <c>NativeSearchEngine</c> / <c>NativeSearch</c>
/// (native-ios/Sources/NativeSearch.swift), the engine behind macOS
/// "Search Everything" (⌘F, <c>MacSearchModel</c>). Notes are indexed from
/// <see cref="ScannedNote"/>s; tasks and non-Markdown files can be supplied
/// with <see cref="ReplaceTasks"/> and <see cref="ReplaceFiles"/>.
/// All members are thread-safe.
/// </summary>
public sealed class SearchEngine
{
    /// <summary>The page size macOS requests (and adds on "more").</summary>
    public const int PageSize = 80;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, NoteEntry> _notes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _stableCounts = new(StringComparer.Ordinal);
    private List<Indexed> _tasks = [];
    private List<Indexed> _files = [];
    private List<Indexed> _external = [];
    private bool _identitiesChanged;

    /// <summary>The number of indexed (non-Trash) items.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _notes.Values.Count(entry => entry.Index is not null) + _tasks.Count + _files.Count + _external.Count;
            }
        }
    }

    /// <summary>Replaces every note. <paramref name="drafts"/> lists the
    /// paths whose content is an unsaved editor draft.</summary>
    public void Rebuild(IReadOnlyList<ScannedNote> notes, IReadOnlyCollection<string>? drafts = null)
    {
        ArgumentNullException.ThrowIfNull(notes);
        var draftSet = drafts is null ? null : new HashSet<string>(drafts, StringComparer.Ordinal);
        var entries = new NoteEntry[notes.Count];
        Parallel.For(0, notes.Count, index =>
        {
            var note = notes[index];
            entries[index] = NoteEntry.Create(note.Path, note.Content, note.UpdatedAtMs, draftSet?.Contains(note.Path) == true);
        });
        lock (_gate)
        {
            _notes.Clear();
            _stableCounts.Clear();
            foreach (var entry in entries)
            {
                if (_notes.Remove(entry.Path, out var previous)) RemoveIdentity(previous);
                _notes[entry.Path] = entry;
                AddIdentity(entry);
            }
            _identitiesChanged = true;
        }
    }

    /// <summary>Adds or replaces one note (after a save, an outside change or
    /// while editing, with <paramref name="draft"/> set).</summary>
    public void Update(ScannedNote note, bool draft = false)
    {
        ArgumentNullException.ThrowIfNull(note);
        var entry = NoteEntry.Create(note.Path, note.Content, note.UpdatedAtMs, draft);
        lock (_gate)
        {
            if (_notes.Remove(note.Path, out var previous)) RemoveIdentity(previous);
            _notes[note.Path] = entry;
            AddIdentity(entry);
            _identitiesChanged = true;
        }
    }

    public void Remove(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        lock (_gate)
        {
            if (_notes.Remove(path, out var previous))
            {
                RemoveIdentity(previous);
                _identitiesChanged = true;
            }
        }
    }

    /// <summary>Replaces the indexed tasks (<c>NativeSearch.items</c> task rows).</summary>
    public void ReplaceTasks(IReadOnlyList<SearchTaskSource> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var next = tasks.Select(task => new Indexed(TaskItem(task))).ToList();
        lock (_gate)
        {
            _tasks = next;
        }
    }

    /// <summary>Replaces the indexed non-Markdown files (<c>replaceFiles</c>).</summary>
    public void ReplaceFiles(IReadOnlyList<SearchFileSource> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var next = files.Select(file => new Indexed(FileItem(file))).ToList();
        lock (_gate)
        {
            _files = next;
        }
    }

    /// <summary>Replaces the indexed external notes (<c>replaceExternal</c>).</summary>
    public void ReplaceExternal(IReadOnlyList<SearchExternalSource> notes)
    {
        ArgumentNullException.ThrowIfNull(notes);
        var next = notes.Select(note => new Indexed(ExternalItem(note))).ToList();
        lock (_gate)
        {
            _external = next;
        }
    }

    /// <summary>
    /// <c>NativeSearchEngine.search</c>. With an empty query and no filters it
    /// lists <paramref name="recent"/> visits (most recent first) instead of
    /// every item; otherwise matches are ordered by score, then most recently
    /// modified, then id.
    /// </summary>
    public SearchResult Search(string query, SearchFilters? filters = null, IReadOnlyList<string>? recent = null, int limit = PageSize, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        filters ??= SearchFilters.None;
        var cutoff = (now ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds() - (long)filters.Days * 86_400_000L;
        var prepared = new PreparedQuery(query);
        var browsingRecent = prepared.Trimmed.Length == 0 && filters.IsEmpty;
        var normalizedValue = filters.Value.Length == 0 ? string.Empty : SearchText.Fold(filters.Value);
        var matches = new List<(SearchItem Item, int Score)>();
        var folders = new HashSet<string>(StringComparer.Ordinal);
        var properties = new HashSet<string>(StringComparer.Ordinal);
        lock (_gate)
        {
            RefreshIdentities();
            foreach (var indexed in All())
            {
                var item = indexed.Item;
                if (filters.Kind is null || item.Kind == filters.Kind)
                {
                    if (item.Folder is not null) folders.Add(item.Folder);
                    foreach (var key in item.Properties.Keys) properties.Add(key);
                }
                if (!Passes(item, filters, cutoff, normalizedValue)) continue;
                var score = Score(indexed, prepared);
                if (score > 0) matches.Add((item, score));
            }
        }
        if (browsingRecent)
        {
            var order = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var index = 0; index < (recent?.Count ?? 0); index++)
            {
                order.TryAdd(recent![index], index);
            }
            matches = [.. matches.Where(match => order.ContainsKey(match.Item.Id)).OrderBy(match => order[match.Item.Id])];
        }
        else
        {
            matches.Sort((left, right) =>
                left.Score != right.Score ? right.Score.CompareTo(left.Score)
                : left.Item.ModifiedMs != right.Item.ModifiedMs ? right.Item.ModifiedMs.CompareTo(left.Item.ModifiedMs)
                : string.CompareOrdinal(left.Item.Id, right.Item.Id));
        }
        // The row shows no excerpt or highlights while browsing recents.
        var display = browsingRecent ? string.Empty : query;
        var hits = matches.Take(Math.Max(0, limit)).Select(match => Hit(match.Item, match.Score, display)).ToList();
        return new SearchResult(
            hits,
            matches.Count,
            browsingRecent,
            [.. folders.Order(StringComparer.Ordinal)],
            [.. properties.Order(StringComparer.Ordinal)]);
    }

    private IEnumerable<Indexed> All()
    {
        foreach (var entry in _notes.Values)
        {
            if (entry.Index is not null) yield return entry.Index;
        }
        foreach (var task in _tasks) yield return task;
        foreach (var file in _files) yield return file;
        foreach (var note in _external) yield return note;
    }

    private static bool Passes(SearchItem item, SearchFilters filters, long cutoff, string normalizedValue)
    {
        if (filters.Kind is { } kind && item.Kind != kind) return false;
        if (item.Archived && !filters.IncludeArchived) return false;
        if (filters.Days != 0 && item.ModifiedMs < cutoff) return false;
        if (filters.Folder.Length > 0 && item.Folder != filters.Folder) return false;
        if (filters.Property.Length > 0)
        {
            if (!item.Properties.TryGetValue(filters.Property, out var values)) return false;
            if (normalizedValue.Length > 0 && !values.Any(value => SearchText.Fold(value) == normalizedValue)) return false;
        }
        if (filters.Status.Length > 0 && item.Completed != (filters.Status == "completed")) return false;
        if (filters.Priority.Length > 0 && item.Priority != filters.Priority) return false;
        return true;
    }

    /// <summary><c>NativeSearch.score</c>: 600 exact title, 550 title prefix,
    /// 500 title contains the query, 450 title contains every word, 300 title
    /// or text contains every word, 150 every word is inside or one edit from
    /// a title word, 100 the same against any word; 0 is no match.</summary>
    internal static int Score(Indexed item, PreparedQuery query)
    {
        var q = query.Normalized;
        if (q.Length == 0) return 1;
        var title = item.Title;
        if (title == q) return 600;
        if (title.StartsWith(q, StringComparison.Ordinal)) return 550;
        if (title.Contains(q, StringComparison.Ordinal)) return 500;
        var tokens = query.Tokens;
        if (tokens.All(token => title.Contains(token, StringComparison.Ordinal))) return 450;
        if (tokens.All(token => title.Contains(token, StringComparison.Ordinal) || item.Text.Contains(token, StringComparison.Ordinal))) return 300;
        if (tokens.All(token => AnyWord(item.TitleWords, token))) return 150;
        return tokens.All(token => AnyWord(item.Words, token)) ? 100 : 0;

        static bool AnyWord(string[] words, string token)
        {
            foreach (var word in words)
            {
                if (word.Contains(token, StringComparison.Ordinal) || SearchText.Near(token, word)) return true;
            }
            return false;
        }
    }

    /// <summary><c>NativeSearch.excerpt</c>: matching frontmatter lines, or
    /// up to 240 characters of the preview starting 60 before the first
    /// query word found.</summary>
    public static string Excerpt(SearchItem item, string query)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(query);
        var tokens = SearchText.Tokens(query);
        var folded = tokens.Select(SearchText.Fold).Where(token => token.Length > 0).ToArray();
        var metadata = item.PropertyExcerpts.Where(line =>
        {
            var normalized = SearchText.Fold(line);
            return folded.Any(token => normalized.Contains(token, StringComparison.Ordinal));
        }).ToList();
        if (metadata.Count > 0)
        {
            return Prefix(string.Join(" · ", metadata), 240);
        }
        var text = item.Preview;
        var offset = 0;
        if (tokens.Length > 0 && text.Length > 0)
        {
            var matcher = new SearchText.Matcher(text);
            foreach (var token in tokens)
            {
                if (matcher.Find(token) is { } range)
                {
                    offset = range.Start;
                    break;
                }
            }
        }
        var start = Math.Max(0, offset - 60);
        if (start > 0 && start < text.Length && char.IsLowSurrogate(text[start])) start--;
        var excerpt = SearchText.Collapse(Prefix(text[start..], 240));
        return (start > 0 ? "…" : string.Empty) + excerpt;
    }

    private static string Prefix(string text, int length)
    {
        if (text.Length <= length) return text;
        if (char.IsHighSurrogate(text[length - 1])) length--;
        return text[..length];
    }

    private static SearchHit Hit(SearchItem item, int score, string query)
    {
        var snippet = query.Length == 0 ? string.Empty : Excerpt(item, query);
        var kindName = SearchKinds.DisplayName(item.Kind);
        var location = item.Location.Length == 0 || item.Location == kindName ? string.Empty : item.Location;
        var subtitle = string.Join(" · ", new[] { snippet, location }.Where(part => part.Length > 0));
        if (subtitle.Length == 0) subtitle = kindName;
        return new SearchHit(
            item,
            score,
            snippet,
            subtitle,
            SearchText.Highlights(item.Title, query),
            SearchText.Highlights(snippet, query),
            SearchText.Highlights(subtitle, query));
    }

    // MARK: Note identities

    private void AddIdentity(NoteEntry entry)
    {
        if (entry.StableId is { } id) _stableCounts[id] = _stableCounts.GetValueOrDefault(id) + 1;
    }

    private void RemoveIdentity(NoteEntry entry)
    {
        if (entry.StableId is not { } id) return;
        var count = _stableCounts.GetValueOrDefault(id) - 1;
        if (count <= 0) _stableCounts.Remove(id);
        else _stableCounts[id] = count;
    }

    /// <summary>A note is keyed by its <c>zerus-id</c> only while no other
    /// note (Trash included) shares it; otherwise by its path.</summary>
    private void RefreshIdentities()
    {
        if (!_identitiesChanged) return;
        _identitiesChanged = false;
        foreach (var entry in _notes.Values)
        {
            if (entry.Index is not { } index) continue;
            var stable = entry.StableId is { } id && _stableCounts.GetValueOrDefault(id) == 1 ? id : null;
            var key = stable is null ? "note-path:" + entry.Path : "note-id:" + stable;
            if (index.Item.Id != key || index.Item.StableId != stable)
            {
                index.Item = index.Item with { Id = key, StableId = stable };
            }
        }
    }

    // MARK: Item construction (NativeSearch.items / fileItems)

    internal static string FolderLabel(string folder) => folder.Length == 0 ? "Vault root" : folder;

    private static SearchItem TaskItem(SearchTaskSource task)
    {
        var location = string.Join(" · ", new[] { task.List, task.Category }.Where(part => part.Length > 0));
        var text = string.Join("\n", new[] { task.Title, task.Category, task.Priority, task.Scheduled, task.Due, task.Completed ? "Completed" : "Open" }.Where(part => part.Length > 0));
        var preview = string.Join(" · ", new[]
        {
            task.Completed ? "Completed" : "Open",
            task.Priority == "none" ? string.Empty : Capitalized(task.Priority) + " priority",
            task.Scheduled.Length == 0 ? string.Empty : "Scheduled " + task.Scheduled,
            task.Due.Length == 0 ? string.Empty : "Due " + task.Due,
        }.Where(part => part.Length > 0));
        return new SearchItem
        {
            Id = "task:" + task.Id,
            Kind = SearchKind.Tasks,
            Target = SearchTarget.Task,
            TargetId = task.Id,
            Title = task.Title,
            Text = text,
            Location = location,
            ModifiedMs = task.ModifiedMs,
            Completed = task.Completed,
            Priority = task.Priority,
            Preview = preview,
        };
    }

    /// <summary>Foundation <c>capitalized</c>: each word's first letter upper, the rest lower.</summary>
    private static string Capitalized(string value)
    {
        var chars = value.ToLowerInvariant().ToCharArray();
        for (var index = 0; index < chars.Length; index++)
        {
            if (char.IsLetterOrDigit(chars[index]) && (index == 0 || !char.IsLetterOrDigit(chars[index - 1])))
            {
                chars[index] = char.ToUpperInvariant(chars[index]);
            }
        }
        return new string(chars);
    }

    /// <summary><c>NativeSearch.externalItems</c>.</summary>
    private static SearchItem ExternalItem(SearchExternalSource source)
    {
        var note = new AppleNote(source.Name, source.Content ?? string.Empty);
        var (properties, excerpts) = NoteEntry.Fields(note);
        return new SearchItem
        {
            Id = "external:" + source.Id.ToString("D").ToUpperInvariant(),
            Kind = SearchKind.External,
            Target = SearchTarget.External,
            TargetId = source.Id.ToString("D"),
            Title = note.Title,
            Text = (source.Content ?? string.Empty) + "\n" + source.Name + "\n" + source.Path,
            Location = "External notes · " + source.Parent,
            Folder = source.Parent,
            ModifiedMs = source.ModifiedMs,
            Archived = string.Equals(note.Property("zerus-archived")?.ToLowerInvariant(), "true", StringComparison.Ordinal),
            Draft = source.Draft,
            Properties = properties,
            PropertyExcerpts = excerpts,
            Preview = source.Content is null ? source.Issue ?? "Checking the selected file…" : SearchPreview.Text(note.Body, null),
            Issue = source.Issue,
        };
    }

    private static SearchItem FileItem(SearchFileSource file)
    {
        var slash = file.Path.LastIndexOf('/');
        var folder = FolderLabel(slash < 0 ? string.Empty : file.Path[..slash]);
        return new SearchItem
        {
            Id = "file:" + file.Path,
            Kind = SearchKind.Files,
            Target = SearchTarget.File,
            TargetId = file.Path,
            Title = file.Path[(slash + 1)..],
            Text = file.Content.Length == 0 ? file.Path : file.Path + "\n\n" + file.Content,
            Location = folder,
            Folder = folder,
            ModifiedMs = file.ModifiedMs,
            Preview = file.Content.Length == 0 ? file.Path : file.Content,
            Issue = file.Issue,
        };
    }

    /// <summary>A note as indexed: its raw stable id (counted for uniqueness,
    /// Trash included) and its searchable item (null in Trash).</summary>
    private sealed class NoteEntry
    {
        private NoteEntry(string path, string? stableId, Indexed? index)
        {
            Path = path;
            StableId = stableId;
            Index = index;
        }

        public string Path { get; }
        public string? StableId { get; }
        public Indexed? Index { get; }

        public static NoteEntry Create(string path, string content, long modifiedMs, bool draft)
        {
            var note = new AppleNote(path, content);
            var stableId = note.StableId;
            if (note.Trashed)
            {
                return new NoteEntry(path, stableId, null);
            }
            var (properties, excerpts) = Fields(note);
            var savedLink = SavedLinkAddress(note);
            var kind = IsFileHub(note) || path.StartsWith(".zerus/files/", StringComparison.Ordinal) ? SearchKind.Files
                : savedLink is not null || path.StartsWith(".zerus/links/", StringComparison.Ordinal) ? SearchKind.Links
                : SearchKind.Notes;
            var folder = FolderLabel(NoteFolder(path));
            var item = new SearchItem
            {
                Id = "note-path:" + path,
                Kind = kind,
                Target = SearchTarget.Note,
                TargetId = path,
                Title = note.Title,
                Text = content + "\n" + path,
                Location = folder,
                Folder = folder,
                ModifiedMs = modifiedMs,
                Archived = string.Equals(note.Property("zerus-archived")?.ToLowerInvariant(), "true", StringComparison.Ordinal),
                Draft = draft,
                Properties = properties,
                PropertyExcerpts = excerpts,
                Preview = SearchPreview.Text(note.Body, savedLink),
            };
            return new NoteEntry(path, stableId, new Indexed(item));
        }

        /// <summary><c>NoteDocument.folder</c>.</summary>
        private static string NoteFolder(string path)
        {
            if (path.StartsWith(".zerus/links/", StringComparison.Ordinal)) return "Saved links";
            if (path.StartsWith(".zerus/files/", StringComparison.Ordinal)) return "Files";
            var slash = path.LastIndexOf('/');
            return slash < 0 ? string.Empty : path[..slash];
        }

        /// <summary><c>NativeSearch.fields</c>.</summary>
        internal static (Dictionary<string, IReadOnlyList<string>>, List<string>) Fields(AppleNote note)
        {
            var properties = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            var excerpts = new List<string>();
            foreach (var entry in note.Frontmatter.Entries)
            {
                if (entry.Key.ToLowerInvariant().StartsWith("zerus-", StringComparison.Ordinal)) continue;
                if (entry.Value is { Kind: AppleValueKind.Number } number
                    && double.TryParse(number.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                {
                    properties[entry.Key] = [NumberString(parsed)];
                }
                else
                {
                    properties[entry.Key] = entry.Value is null ? []
                        : entry.Value.Kind == AppleValueKind.List ? entry.Value.Items
                        : entry.Value.Display.Length == 0 ? [] : [entry.Value.Display];
                }
                excerpts.Add(SearchText.Collapse(note.Content.Substring(entry.Start, entry.Length)));
            }
            return (properties, excerpts);
        }

        /// <summary><c>NSNumber(value: Double).stringValue</c>: "42" for 42.00.</summary>
        private static string NumberString(double value) =>
            value.ToString("R", CultureInfo.InvariantCulture).Replace("E+", "e+", StringComparison.Ordinal).Replace("E-", "e-", StringComparison.Ordinal);

        private static string? Text(AppleNote note, string key) =>
            note.Frontmatter.Entry(key)?.Value is { Kind: AppleValueKind.Text } value ? value.Text : null;

        /// <summary><c>NativeSavedLink(note)</c>: its address, when it is one.</summary>
        private static string? SavedLinkAddress(AppleNote note) =>
            Text(note, "zerus-link-id") is { } id && AppleText.TrimWhitespaceAndNewlines(id).Length > 0 ? Text(note, "zerus-link-url") : null;

        /// <summary><c>NativeFileHub(note) != nil</c>.</summary>
        private static bool IsFileHub(AppleNote note)
        {
            string? Field(string key) => Text(note, key) is { } raw && AppleText.TrimWhitespaceAndNewlines(raw) is { Length: > 0 } value ? value : null;
            if (Field("zerus-file-id") is null || Field("zerus-file-name") is null) return false;
            var kind = Field("zerus-file-kind");
            if (kind is not ("vault" or "location" or "local")) return false;
            return (kind == "local" || Field("zerus-file-path") is not null) && (kind != "location" || Field("zerus-file-location") is not null);
        }
    }
}

/// <summary>A query folded once for scoring every item.</summary>
internal sealed class PreparedQuery
{
    public PreparedQuery(string query)
    {
        Trimmed = AppleText.TrimWhitespaceAndNewlines(query);
        Normalized = SearchText.Fold(Trimmed);
        Tokens = SearchText.Tokens(Normalized);
    }

    public string Trimmed { get; }
    public string Normalized { get; }
    public string[] Tokens { get; }
}

/// <summary>An item with its folded title and text and their words
/// (<c>normalizedTitle</c>, <c>normalizedText</c>, <c>titleWords</c>, <c>words</c>).</summary>
internal sealed class Indexed
{
    private string[]? _words;

    public Indexed(SearchItem item)
    {
        Item = item;
        Title = SearchText.Fold(item.Title);
        Text = SearchText.Fold(item.Text + "\n" + item.Location);
        TitleWords = SearchText.DistinctWords(Title);
    }

    public SearchItem Item { get; set; }
    public string Title { get; }
    public string Text { get; }
    public string[] TitleWords { get; }

    /// <summary>Built on first typo-tolerant lookup (always under the engine lock).</summary>
    public string[] Words => _words ??= SearchText.DistinctWords(Title + "\n" + Text);
}
