using System.Globalization;
using System.Text.RegularExpressions;
using Zerus.Core.History;

namespace Zerus.Core.Tasks;

/// <summary>
/// One <c>.zerus/tasks.json</c> record: port of <c>NativeTask</c>
/// (<c>native-macos/Sources/MacTask.swift</c>). The record's JSON object is
/// kept whole, so fields this port does not know survive every edit.
/// <see cref="Baseline"/> is the record as it was loaded (null for a new
/// task); <see cref="TaskStore.Change"/> merges only the fields that differ
/// from it. Setters behave like the Swift ones: each also stamps
/// <c>updatedAt</c>, and <see cref="Completed"/> sets <c>completedAt</c>.
/// </summary>
public sealed partial class VaultTask
{
    /// <summary>The supported priorities, in picker order.</summary>
    public static readonly IReadOnlyList<string> Priorities = ["none", "low", "medium", "high"];

    /// <summary>Fields the task editor changes (<c>NativeTask.editableFields</c>).</summary>
    internal static readonly string[] EditableFields = ["title", "completed", "priority", "date", "dueDate", "listId", "category", "linkedNoteIds"];

    private static readonly string[] StringFields = ["priority", "date", "dueDate", "listId", "category", "createdAt", "updatedAt", "completedAt"];

    internal VaultTask(Dictionary<string, object?> raw, Dictionary<string, object?>? baseline)
    {
        Raw = raw;
        Baseline = baseline;
    }

    /// <summary>The JSON object; a key mapped to null is JSON <c>null</c>
    /// (<c>NSNull</c>), a missing key is absent.</summary>
    internal Dictionary<string, object?> Raw { get; private set; }

    internal Dictionary<string, object?>? Baseline { get; }

    /// <summary>True when the task is not yet in the vault.</summary>
    public bool IsNew => Baseline is null;

    public string Id => Raw.GetValueOrDefault("id") as string ?? string.Empty;

    public string Title
    {
        get => Raw.GetValueOrDefault("title") as string ?? string.Empty;
        set { Raw["title"] = value; Touch(); }
    }

    public bool Completed
    {
        get => Raw.GetValueOrDefault("completed") as bool? ?? false;
        set => SetCompleted(value, DateTimeOffset.UtcNow);
    }

    public string Priority
    {
        get => Raw.GetValueOrDefault("priority") as string ?? "none";
        set { Raw["priority"] = value; Touch(); }
    }

    /// <summary>The category, trimmed; empty for none.</summary>
    public string Category
    {
        get => AppleText.TrimWhitespaceAndNewlines(Raw.GetValueOrDefault("category") as string ?? string.Empty);
        set { Raw["category"] = value.Length == 0 ? null : value; Touch(); }
    }

    /// <summary>The list id; empty for the default ("general") list.</summary>
    public string ListId
    {
        get => Raw.GetValueOrDefault("listId") as string ?? string.Empty;
        set { Raw["listId"] = value.Length == 0 ? null : value; Touch(); }
    }

    /// <summary>Supporting notes: each a note's <c>zerus-id</c>, or its vault
    /// path when the note has no unique identity (see <see cref="TaskNotes"/>).
    /// A file rename rewrites path entries to stable ids
    /// (<see cref="NoteMoves"/>, <c>FolderOperations</c>).</summary>
    public IReadOnlyList<string> LinkedNoteIds
    {
        get => Raw.GetValueOrDefault("linkedNoteIds") is List<object?> list && list.All(item => item is string) ? list.Cast<string>().ToList() : [];
        set { Raw["linkedNoteIds"] = value.Cast<object?>().ToList(); Touch(); }
    }

    /// <summary>The due date (<c>yyyy-MM-dd</c>); empty for none.</summary>
    public string DueDate
    {
        get => Raw.GetValueOrDefault("dueDate") as string ?? string.Empty;
        set { Raw["dueDate"] = value.Length == 0 ? null : value; Touch(); }
    }

    /// <summary>The scheduled day (<c>yyyy-MM-dd</c>); defaults to the day the
    /// task was created, in the local time zone.</summary>
    public string Date
    {
        get => ScheduledDay(TimeZoneInfo.Local);
        set { Raw["date"] = value; Touch(); }
    }

    public DateTimeOffset CreatedAt => (Raw.GetValueOrDefault("createdAt") as string) is { } text && HistoryText.ParseDate(text) is { } date ? date : DateTimeOffset.UnixEpoch;

    public DateTimeOffset? CompletedAt => (Raw.GetValueOrDefault("completedAt") as string) is { } text ? HistoryText.ParseDate(text) : null;

    public DateTimeOffset? UpdatedAt => (Raw.GetValueOrDefault("updatedAt") as string) is { } text ? HistoryText.ParseDate(text) : null;

    /// <summary>The raw <c>completedAt</c> text, for display.</summary>
    public string? CompletedAtText => Raw.GetValueOrDefault("completedAt") as string;

    public string ScheduledDay(TimeZoneInfo zone) =>
        Raw.GetValueOrDefault("date") is string { Length: > 0 } day ? day : Day(CreatedAt, zone);

    public void SetCompleted(bool value, DateTimeOffset now)
    {
        Raw["completed"] = value;
        Raw["completedAt"] = value ? Timestamp(now) : null;
        Touch(now);
    }

    private void Touch() => Touch(DateTimeOffset.UtcNow);

    private void Touch(DateTimeOffset now) => Raw["updatedAt"] = Timestamp(now);

    /// <summary>An independent copy (Swift value semantics).</summary>
    public VaultTask Clone() => new(Copy(Raw), Baseline is null ? null : Copy(Baseline));

    /// <summary><c>NativeTask(title:)</c>: a new task scheduled today, in the
    /// default list, with a lowercase UUID identity.</summary>
    public static VaultTask Create(string title = "", string listId = "", DateTimeOffset? now = null, TimeZoneInfo? zone = null, string? id = null)
    {
        var at = now ?? DateTimeOffset.UtcNow;
        var task = new VaultTask(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = id ?? Guid.NewGuid().ToString("D"),
            ["title"] = title,
            ["completed"] = false,
            ["priority"] = "none",
            ["date"] = Day(at, zone ?? TimeZoneInfo.Local),
            ["createdAt"] = Timestamp(at),
            ["linkedNoteIds"] = new List<object?>(),
        }, null);
        if (listId.Length > 0)
        {
            task.Raw["listId"] = listId;
            task.Touch(at);
        }
        return task;
    }

    /// <summary><c>NativeTask.init?(_:)</c>: null for unsupported records.</summary>
    internal static VaultTask? Decode(object? value) =>
        value is Dictionary<string, object?> raw && Supports(raw) ? new VaultTask(raw, raw) : null;

    /// <summary><c>NativeTask.init?(restoring:baseline:)</c>.</summary>
    internal static VaultTask? Restore(Dictionary<string, object?> raw, Dictionary<string, object?>? baseline)
    {
        if (!Supports(raw) || baseline is not null && (!Supports(baseline) || baseline.GetValueOrDefault("id") as string != raw.GetValueOrDefault("id") as string || !FieldEqual(baseline, raw, "createdAt")))
        {
            return null;
        }
        return new VaultTask(raw, baseline);
    }

    /// <summary><c>NativeTask.supports</c>.</summary>
    internal static bool Supports(Dictionary<string, object?> raw)
    {
        if (raw.GetValueOrDefault("id") is not string id || AppleText.TrimWhitespaceAndNewlines(id).Length == 0 || raw.GetValueOrDefault("title") is not string)
        {
            return false;
        }
        foreach (var key in StringFields)
        {
            if (raw.TryGetValue(key, out var value) && value is not null && value is not string)
            {
                return false;
            }
        }
        if (raw.TryGetValue("completed", out var completed) && completed is not null && completed is not bool)
        {
            return false;
        }
        return !raw.TryGetValue("linkedNoteIds", out var links) || links is List<object?> list && list.All(item => item is string);
    }

    /// <summary><c>NativeTask.parseDay</c>: a valid Gregorian
    /// <c>yyyy-MM-dd</c> day, spelled exactly as it would be formatted.</summary>
    public static bool IsValidDay(string value) =>
        DayPattern().IsMatch(value) && DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    /// <summary><c>NativeTask.day</c>: the calendar day of an instant in a zone.</summary>
    public static string Day(DateTimeOffset date, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(date, zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary><c>ISO8601DateFormatter().string(from:)</c>: UTC, whole seconds.</summary>
    internal static string Timestamp(DateTimeOffset date) =>
        date.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    internal static Dictionary<string, object?> Copy(Dictionary<string, object?> value) =>
        (Dictionary<string, object?>)AppleJson.Clone(value)!;

    /// <summary><c>NativeTaskData.equal(a[key], b[key])</c>: a missing key
    /// differs from JSON null.</summary>
    internal static bool FieldEqual(Dictionary<string, object?> a, Dictionary<string, object?> b, string key)
    {
        var left = a.TryGetValue(key, out var x);
        var right = b.TryGetValue(key, out var y);
        return left == right && (!left || AppleJson.Same(x, y));
    }

    /// <summary>Assigns <paramref name="source"/>[key] to
    /// <paramref name="target"/>[key], removing it when absent (Swift
    /// <c>target[key] = source[key]</c>).</summary>
    internal static void Assign(Dictionary<string, object?> target, string key, Dictionary<string, object?> source)
    {
        if (source.TryGetValue(key, out var value))
        {
            target[key] = AppleJson.Clone(value);
        }
        else
        {
            target.Remove(key);
        }
    }

    [GeneratedRegex("^[0-9]{4}-[0-9]{2}-[0-9]{2}$")]
    private static partial Regex DayPattern();
}

/// <summary>A user task list (<c>NativeTaskList</c>).</summary>
public sealed class TaskList
{
    internal TaskList(Dictionary<string, object?> raw) => Raw = raw;

    internal Dictionary<string, object?> Raw { get; }

    public string Id => (string)Raw["id"]!;

    /// <summary>The name, trimmed.</summary>
    public string Name => AppleText.TrimWhitespaceAndNewlines((string)Raw["name"]!);
}
