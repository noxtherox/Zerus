namespace Zerus.Core.Search;

/// <summary><c>NativeSearchCollection</c> without AI conversations (cloud
/// AI chat is disabled in shipping builds).</summary>
public enum SearchKind
{
    Notes,
    /// <summary>Markdown files outside the vault edited in place (<c>NativeExternalSearch</c>).</summary>
    External,
    Files,
    Links,
    Tasks,
}

/// <summary>What opening a result opens.</summary>
public enum SearchTarget
{
    /// <summary>A Markdown note (also saved links and file hubs) at <see cref="SearchItem.TargetId"/>.</summary>
    Note,
    /// <summary>A non-Markdown vault file at <see cref="SearchItem.TargetId"/>.</summary>
    File,
    /// <summary>A task with id <see cref="SearchItem.TargetId"/>.</summary>
    Task,
    /// <summary>An external note whose entry id is <see cref="SearchItem.TargetId"/>.</summary>
    External,
}

public static class SearchKinds
{
    /// <summary>The group and filter title (<c>NativeSearchCollection.rawValue</c>).</summary>
    public static string DisplayName(SearchKind kind) => kind switch
    {
        SearchKind.Notes => "Notes",
        SearchKind.External => "External notes",
        SearchKind.Files => "Files",
        SearchKind.Links => "Saved links",
        SearchKind.Tasks => "Tasks",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}

/// <summary><c>NativeSearchFilters</c>. <see cref="Status"/> is "completed"
/// or "open" and, like <see cref="Priority"/>, only matches tasks.</summary>
public sealed record SearchFilters
{
    public static SearchFilters None { get; } = new();

    public SearchKind? Kind { get; init; }
    /// <summary>Modified within this many days; 0 for any time.</summary>
    public int Days { get; init; }
    public bool IncludeArchived { get; init; }
    /// <summary>A folder label from <see cref="SearchResult.Folders"/> ("Vault root" for the root).</summary>
    public string Folder { get; init; } = string.Empty;
    public string Property { get; init; } = string.Empty;
    /// <summary>With <see cref="Property"/>: a value it must hold (normalized comparison); empty for any value.</summary>
    public string Value { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public string Priority { get; init; } = string.Empty;

    public bool IsEmpty => Equals(None);
}

/// <summary><c>NativeSearchTaskSource</c>: a task to index (tasks are not
/// yet ported to Windows; the engine already ranks them).</summary>
public sealed record SearchTaskSource(
    string Id,
    string Title,
    string Category,
    string List,
    string Priority,
    string Scheduled,
    string Due,
    bool Completed,
    long ModifiedMs);

/// <summary><c>NativeSearchFile</c>: a non-Markdown vault file. Leave
/// <see cref="Content"/> empty to index the file name and path only.</summary>
public sealed record SearchFileSource(string Path, long ModifiedMs, string Content = "", string? Issue = null);

/// <summary><c>NativeExternalSearchRecord</c>: an external note to index.
/// <see cref="Content"/> is null when neither the file nor a kept draft could
/// be read; <see cref="Issue"/> then says why.</summary>
public sealed record SearchExternalSource(Guid Id, string Name, string Parent, string Path, string? Content, long ModifiedMs, bool Draft, string? Issue);

/// <summary><c>NativeSearchItem</c>: one indexed document.</summary>
public sealed record SearchItem
{
    /// <summary>Stable result identity used for recents:
    /// <c>note-id:&lt;zerus-id&gt;</c> (unique ids only), <c>note-path:&lt;path&gt;</c>,
    /// <c>task:&lt;id&gt;</c> or <c>file:&lt;path&gt;</c>.</summary>
    public required string Id { get; init; }
    public required SearchKind Kind { get; init; }
    public required SearchTarget Target { get; init; }
    /// <summary>The note or file path, or the task id.</summary>
    public required string TargetId { get; init; }
    /// <summary>The note's unique <c>zerus-id</c>, when it has one.</summary>
    public string? StableId { get; init; }
    public required string Title { get; init; }
    /// <summary>The indexed text (for notes: the whole file plus its path).</summary>
    public required string Text { get; init; }
    public required string Location { get; init; }
    public string? Folder { get; init; }
    public required long ModifiedMs { get; init; }
    public bool Archived { get; init; }
    public bool Draft { get; init; }
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Properties { get; init; } = new Dictionary<string, IReadOnlyList<string>>();
    /// <summary>Whitespace-collapsed frontmatter lines (non-<c>zerus-</c> keys).</summary>
    public IReadOnlyList<string> PropertyExcerpts { get; init; } = [];
    public bool? Completed { get; init; }
    public string? Priority { get; init; }
    /// <summary>Plain-text body used for snippets.</summary>
    public required string Preview { get; init; }
    public string? Issue { get; init; }
}

/// <summary>A ranked result with display text for the result row.</summary>
/// <param name="Snippet"><c>NativeSearch.excerpt</c> (empty when browsing recents).</param>
/// <param name="Subtitle">The row's second line, as macOS shows it: snippet
/// and location joined by " · ", or the kind's name.</param>
public sealed record SearchHit(
    SearchItem Item,
    int Score,
    string Snippet,
    string Subtitle,
    IReadOnlyList<TextRange> TitleHighlights,
    IReadOnlyList<TextRange> SnippetHighlights,
    IReadOnlyList<TextRange> SubtitleHighlights);

/// <summary><c>NativeSearchResult</c>. <see cref="Total"/> counts every
/// match; <see cref="Hits"/> holds at most the requested limit.
/// <see cref="Folders"/> and <see cref="Properties"/> feed the filter pickers.</summary>
public sealed record SearchResult(
    IReadOnlyList<SearchHit> Hits,
    int Total,
    bool BrowsingRecent,
    IReadOnlyList<string> Folders,
    IReadOnlyList<string> Properties);
