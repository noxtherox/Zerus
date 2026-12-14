using System.Globalization;

namespace Zerus.Core.Tasks;

/// <summary>The Tasks view's segments (<c>NativeTaskView</c>).</summary>
public enum TaskView
{
    All,
    Today,
    Completed,
}

/// <summary>Task sort orders (<c>NativeTaskSort</c>).</summary>
public enum TaskSort
{
    Created,
    RecentlyCompleted,
    Title,
    ReverseTitle,
}

/// <summary>
/// The Mac Tasks view's filters and ordering (<c>NativeTaskQuery</c>).
/// <see cref="List"/>: null for all lists, empty for the default list.
/// </summary>
public sealed record TaskQuery
{
    public TaskView View { get; init; } = TaskView.All;
    public TaskSort Sort { get; init; } = TaskSort.Created;
    public string? List { get; init; }
    public string? Category { get; init; }
    public string? Priority { get; init; }
    public string Search { get; init; } = string.Empty;
    public bool ShowOlderCompleted { get; init; }

    public static string Label(TaskView view) => view switch
    {
        TaskView.Today => "Today",
        TaskView.Completed => "Completed",
        _ => "All",
    };

    public static string Label(TaskSort sort) => sort switch
    {
        TaskSort.RecentlyCompleted => "Recently completed",
        TaskSort.Title => "Title A–Z",
        TaskSort.ReverseTitle => "Title Z–A",
        _ => "Recently created",
    };

    /// <summary>The visible tasks: pending first, then completed. Completed
    /// tasks finished before the start of the day a week ago are hidden
    /// unless <see cref="ShowOlderCompleted"/>.</summary>
    public List<VaultTask> Results(IEnumerable<VaultTask> tasks, DateTimeOffset? now = null, TimeZoneInfo? zone = null, CultureInfo? culture = null)
    {
        var at = now ?? DateTimeOffset.UtcNow;
        var tz = zone ?? TimeZoneInfo.Local;
        var compare = (culture ?? CultureInfo.CurrentCulture).CompareInfo;
        var today = VaultTask.Day(at, tz);
        var cutoff = StartOfDay(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, tz).DateTime).AddDays(-7), tz);
        var search = AppleText.TrimWhitespaceAndNewlines(Search);
        var rows = new List<(VaultTask Task, int Offset, DateTimeOffset Created, DateTimeOffset? Completed)>();
        var offset = 0;
        foreach (var task in tasks)
        {
            var index = offset++;
            if (List is not null && task.ListId != List
                || Category is not null && !AppleText.EqualsIgnoringCase(task.Category, Category)
                || Priority is not null && task.Priority != Priority
                || search.Length > 0 && compare.IndexOf(task.Title, search, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreWidth) < 0
                || View == TaskView.Today && task.ScheduledDay(tz) != today
                || View == TaskView.Completed && !task.Completed)
            {
                continue;
            }
            var completedAt = task.CompletedAt;
            if (task.Completed && !ShowOlderCompleted && !(completedAt >= cutoff))
            {
                continue;
            }
            rows.Add((task, index, task.CreatedAt, completedAt));
        }
        rows.Sort((left, right) =>
        {
            if (left.Task.Completed != right.Task.Completed)
            {
                return left.Task.Completed ? 1 : -1;
            }
            if (Sort is TaskSort.Title or TaskSort.ReverseTitle)
            {
                var order = Math.Sign(compare.Compare(left.Task.Title, right.Task.Title, CompareOptions.IgnoreCase));
                if (order != 0)
                {
                    return Sort == TaskSort.Title ? order : -order;
                }
            }
            else
            {
                var a = Sort == TaskSort.RecentlyCompleted ? left.Completed ?? left.Created : left.Created;
                var b = Sort == TaskSort.RecentlyCompleted ? right.Completed ?? right.Created : right.Created;
                if (a != b)
                {
                    return b.CompareTo(a);
                }
            }
            return left.Created != right.Created ? right.Created.CompareTo(left.Created) : left.Offset.CompareTo(right.Offset);
        });
        return rows.Select(row => row.Task).ToList();
    }

    /// <summary>Keeps the selection valid after lists or categories change,
    /// like the Mac view: a removed list falls back to the default list and a
    /// removed category to all categories.</summary>
    public TaskQuery Reconciled(TaskData data) => this with
    {
        List = List is { Length: > 0 } id && !data.Lists.Any(list => list.Id == id) ? string.Empty : List,
        Category = Category is { } category && !data.Categories.Any(value => AppleText.EqualsIgnoringCase(value, category)) ? null : Category,
    };

    /// <summary><c>Calendar.startOfDay</c>: the first existing instant of
    /// <paramref name="day"/> in <paramref name="zone"/>.</summary>
    internal static DateTimeOffset StartOfDay(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(1);
        }
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset);
    }
}

/// <summary>Derived values the Mac Tasks views show.</summary>
public static class TaskViews
{
    /// <summary>Pending (incomplete) tasks per list id ("" for the default list).</summary>
    public static Dictionary<string, int> PendingCounts(IEnumerable<VaultTask> tasks) =>
        tasks.Where(task => !task.Completed).GroupBy(task => task.ListId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

    /// <summary>The list name a task shows (the default list's name for "" or
    /// an unavailable list id).</summary>
    public static string ListName(TaskData data, string listId) =>
        data.Lists.FirstOrDefault(list => list.Id == listId)?.Name ?? data.GeneralName;

    /// <summary>Ids of the tasks a list deletion moves to the default list.</summary>
    public static HashSet<string> AssignedToList(IEnumerable<VaultTask> tasks, TaskList list) =>
        tasks.Where(task => task.ListId == list.Id).Select(task => task.Id).ToHashSet(StringComparer.Ordinal);

    /// <summary>Ids of the tasks a category removal clears.</summary>
    public static HashSet<string> AssignedToCategory(IEnumerable<VaultTask> tasks, string category) =>
        tasks.Where(task => AppleText.EqualsIgnoringCase(task.Category, category)).Select(task => task.Id).ToHashSet(StringComparer.Ordinal);

    /// <summary>The reviewed deletion of a list, with the Mac confirmation text.</summary>
    public static (string Title, string Detail, TaskChange Change) DeleteListReview(TaskData data, TaskList list)
    {
        var assigned = AssignedToList(data.Tasks, list);
        return ($"Delete “{list.Name}”?", $"{assigned.Count} tasks move to {data.GeneralName}. Their supporting notes are kept.", new TaskChange.DeleteList(list, assigned));
    }

    /// <summary>The reviewed rename of a category, with confirmation text.</summary>
    public static (string Title, string Detail, TaskChange Change) RenameCategoryReview(TaskData data, string from, string to)
    {
        var assigned = AssignedToCategory(data.Tasks, from);
        return ($"Rename “{from}” to “{to}”?", $"Update this category on {assigned.Count} task{(assigned.Count == 1 ? "" : "s")}.", new TaskChange.RenameCategory(from, to, assigned));
    }

    /// <summary>The reviewed removal of a category, with the Mac confirmation text.</summary>
    public static (string Title, string Detail, TaskChange Change) DeleteCategoryReview(TaskData data, string category)
    {
        var assigned = AssignedToCategory(data.Tasks, category);
        return ($"Remove “{category}”?", $"Clear this category from {assigned.Count} tasks. The tasks and their supporting notes are kept.", new TaskChange.DeleteCategory(category, assigned));
    }

    /// <summary>All tasks (pending and completed) per list id, for Lists &amp;
    /// categories (MacTaskCollectionsView "N tasks").</summary>
    public static Dictionary<string, int> TaskCounts(IEnumerable<VaultTask> tasks) =>
        tasks.GroupBy(task => task.ListId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

    /// <summary>The folders the note picker offers: each folder holding a note
    /// outside Trash, and its parent folders, sorted (the root is "No folder").</summary>
    public static List<string> NoteFolders(IEnumerable<ScannedNote> notes)
    {
        var folders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var note in notes)
        {
            if (NoteOperations.IsTrashed(note.Path)) continue;
            var folder = note.Path.LastIndexOf('/') is var slash and >= 0 ? note.Path[..slash] : string.Empty;
            while (folder.Length > 0 && folders.Add(folder))
            {
                folder = folder.LastIndexOf('/') is var parent and >= 0 ? folder[..parent] : string.Empty;
            }
        }
        return folders.Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary><c>NativeVaultRoot.label</c> of a note's folder.</summary>
    public static string FolderLabel(string notePath) =>
        notePath.LastIndexOf('/') is var slash and > 0 ? notePath[..slash] : "Vault root";

    /// <summary>A new list's identity (<c>UUID().uuidString.lowercased()</c>).</summary>
    public static string NewListId() => Guid.NewGuid().ToString("D");
}

/// <summary>
/// Supporting-note links (<c>MacTaskNotes</c>): a task stores a note's
/// <c>zerus-id</c> when it identifies exactly one note outside Trash,
/// otherwise its vault path. A token resolves only when exactly one note
/// outside Trash has that id or path.
/// </summary>
public static class TaskNotes
{
    public static string? StableId(ScannedNote note) => new AppleNote(note.Path, note.Content).StableId;

    public static List<ScannedNote> Matches(string token, IEnumerable<ScannedNote> notes) =>
        notes.Where(note => !NoteOperations.IsTrashed(note.Path) && (note.Path == token || StableId(note) == token)).ToList();

    /// <summary>The note a token resolves to, or null when it is missing or ambiguous.</summary>
    public static ScannedNote? Resolve(string token, IEnumerable<ScannedNote> notes) =>
        Matches(token, notes) is [var only] ? only : null;

    /// <summary>The token to store when linking <paramref name="note"/>.</summary>
    public static string Token(ScannedNote note, IReadOnlyCollection<ScannedNote> notes) =>
        StableId(note) is { } id && Matches(id, notes).Count == 1 ? id : note.Path;

    public static bool IsLinked(ScannedNote note, IEnumerable<string> tokens, IReadOnlyCollection<ScannedNote> notes) =>
        tokens.Any(token => Resolve(token, notes)?.Path == note.Path);

    /// <summary>Links or unlinks a note, as the editor's picker does.</summary>
    public static List<string> Toggle(IReadOnlyList<string> tokens, ScannedNote note, bool linked, IReadOnlyCollection<ScannedNote> notes) =>
        linked
            ? [.. tokens, Token(note, notes)]
            : tokens.Where(token => Resolve(token, notes)?.Path != note.Path).ToList();

    /// <summary>The note picker: notes outside Trash in <paramref name="folder"/>
    /// (null: all folders, "": the vault root) whose title or content
    /// contains <paramref name="query"/>, ignoring case.</summary>
    public static List<ScannedNote> Candidates(IEnumerable<ScannedNote> notes, string query, string? folder, CultureInfo? culture = null)
    {
        var compare = (culture ?? CultureInfo.CurrentCulture).CompareInfo;
        bool Contains(string text) => compare.IndexOf(text, query, CompareOptions.IgnoreCase) >= 0;
        return notes.Where(note => !NoteOperations.IsTrashed(note.Path)
            && (folder is null || Folder(note.Path) == folder)
            && (query.Length == 0 || Contains(new AppleNote(note.Path, note.Content).Title) || Contains(note.Content))).ToList();
    }

    private static string Folder(string path) => path.LastIndexOf('/') is var slash and >= 0 ? path[..slash] : string.Empty;
}
