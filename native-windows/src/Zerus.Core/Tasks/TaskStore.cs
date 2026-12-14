using System.Text;
using System.Text.Json;

namespace Zerus.Core.Tasks;

/// <summary>
/// The contents of <c>.zerus/tasks.json</c> (<c>NativeTaskData</c>). The
/// whole JSON object is retained, so unknown top-level fields, unknown task
/// fields and records this port cannot open are written back unchanged.
/// </summary>
public sealed class TaskData
{
    public const string RelativePath = ".zerus/tasks.json";

    internal TaskData(Dictionary<string, object?> value, byte[]? bytes)
    {
        Object = value;
        Bytes = bytes;
        Records = Object.GetValueOrDefault("tasks") as List<object?> ?? [];
        var decoded = Records.Select(VaultTask.Decode).OfType<VaultTask>().ToList();
        var ids = decoded.GroupBy(task => task.Id, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        Tasks = decoded.Where(task => ids[task.Id] == 1).ToList();
        var lists = (Object.GetValueOrDefault("lists") as List<object?> ?? [])
            .Select(raw => raw is Dictionary<string, object?> value && value.GetValueOrDefault("id") is string { Length: > 0 } && value.GetValueOrDefault("name") is string { Length: > 0 } ? new TaskList(value) : null)
            .OfType<TaskList>().ToList();
        var listIds = lists.GroupBy(list => list.Id, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        Lists = lists.Where(list => listIds[list.Id] == 1).ToList();
        GeneralName = Object.GetValueOrDefault("generalListName") is string name && AppleText.TrimWhitespaceAndNewlines(name) is { Length: > 0 } trimmed ? trimmed : DefaultGeneralName;
        Categories = Unique(Strings(Object.GetValueOrDefault("categoryOptions")) ?? []);
        var unknown = Records.Count - Tasks.Count;
        Warning = unknown == 0 ? null : $"{unknown} tasks could not be opened. Their data is preserved; resolve them in the app that created them.";
    }

    /// <summary>The default list's name when none was chosen.</summary>
    public const string DefaultGeneralName = "General";

    /// <summary>The JSON object (a legacy top-level array is migrated in memory).</summary>
    internal Dictionary<string, object?> Object { get; }

    /// <summary>The file's bytes when read; null when there is no file.</summary>
    internal byte[]? Bytes { get; }

    internal List<object?> Records { get; }

    /// <summary>The tasks this port can open, in file order. Records with
    /// unsupported fields or duplicated ids are left out (see <see cref="Warning"/>).</summary>
    public IReadOnlyList<VaultTask> Tasks { get; }

    /// <summary>User lists, in file order (the default list is not included).</summary>
    public IReadOnlyList<TaskList> Lists { get; }

    /// <summary>Category options, trimmed and unique ignoring case.</summary>
    public IReadOnlyList<string> Categories { get; }

    /// <summary>The default list's display name.</summary>
    public string GeneralName { get; }

    public string? Warning { get; }

    internal static List<string>? Strings(object? value) =>
        value is List<object?> list && list.All(item => item is string) ? list.Cast<string>().ToList() : null;

    private static List<string> Unique(IEnumerable<string> values)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return values.Select(AppleText.TrimWhitespaceAndNewlines).Where(value => value.Length > 0 && seen.Add(value.ToLowerInvariant())).ToList();
    }

    /// <summary><c>NativeTaskData.init(_:)</c>.</summary>
    internal static TaskData Decode(byte[]? bytes)
    {
        if (bytes is null)
        {
            return new TaskData(new Dictionary<string, object?>(StringComparer.Ordinal) { ["tasks"] = new List<object?>() }, null);
        }
        object? value;
        try
        {
            value = AppleJson.Parse(bytes);
        }
        catch (JsonException)
        {
            throw new NoteOperationException("The tasks file is not valid JSON. Its contents were preserved.");
        }
        if (value is List<object?> array)
        {
            var categories = Unique(array.Select(VaultTask.Decode).OfType<VaultTask>().Select(task => task.Category));
            return new TaskData(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["tasks"] = array,
                ["lists"] = new List<object?>(),
                ["categoryOptions"] = categories.Cast<object?>().ToList(),
            }, bytes);
        }
        if (value is Dictionary<string, object?> map && map.GetValueOrDefault("tasks") is List<object?>)
        {
            return new TaskData(map, bytes);
        }
        throw new NoteOperationException("The tasks file uses an unsupported format. Its contents were preserved.");
    }
}

/// <summary>A change to the tasks file (<c>NativeTaskChange</c>).</summary>
public abstract record TaskChange
{
    private TaskChange()
    {
    }

    /// <summary>Saves a new task, merges an edited one into the current file
    /// (fields changed elsewhere are kept unless this edit changed the same
    /// field), or deletes one when <paramref name="Delete"/>.</summary>
    public sealed record Save(VaultTask Task, bool Delete = false) : TaskChange;

    public sealed record CreateList(string Id, string Name) : TaskChange;

    /// <summary>Renames <paramref name="List"/>, or the default list when null.
    /// <paramref name="OriginalName"/> is the name the user saw.</summary>
    public sealed record RenameList(TaskList? List, string OriginalName, string Name) : TaskChange;

    /// <summary>Deletes a list; its tasks move to the default list.
    /// <paramref name="Assigned"/> is the reviewed set of affected task ids.</summary>
    public sealed record DeleteList(TaskList List, IReadOnlySet<string> Assigned) : TaskChange;

    public sealed record AddCategory(string Name) : TaskChange;

    /// <summary>Renames a category and updates the reviewed tasks assigned to it.</summary>
    public sealed record RenameCategory(string OriginalName, string Name, IReadOnlySet<string> Assigned) : TaskChange;

    /// <summary>Removes a category and clears it from the reviewed tasks.</summary>
    public sealed record DeleteCategory(string Name, IReadOnlySet<string> Assigned) : TaskChange;
}

/// <summary>
/// Reads and writes <c>.zerus/tasks.json</c> like the Apple apps
/// (<c>VaultFiles.taskData</c>/<c>changeTasks</c> in
/// <c>native-ios/Sources/NativeTasks.swift</c>). Every change re-reads the
/// file, applies itself to the current contents, and writes
/// <c>JSONSerialization</c>'s <c>[.prettyPrinted, .sortedKeys,
/// .withoutEscapingSlashes]</c> output only if the file is still byte-for-byte
/// what was read. Refusals throw <see cref="NoteOperationException"/> and
/// write nothing.
/// </summary>
public static class TaskStore
{
    public static TaskData Load(string root) => TaskData.Decode(Read(root));

    /// <summary>Writes <paramref name="after"/> if it differs from
    /// <paramref name="before"/>, provided the file still holds the bytes
    /// <paramref name="before"/> was read from. Returns the saved data.</summary>
    public static TaskData Save(string root, TaskData before, TaskData after)
    {
        if (AppleJson.Same(after.Object, before.Object))
        {
            return before;
        }
        var bytes = Encode(after.Object);
        Replace(root, before.Bytes, bytes);
        return new TaskData(after.Object, bytes);
    }

    /// <summary>Applies <paramref name="change"/> to the current file.</summary>
    /// <param name="now">The <c>updatedAt</c>/<c>completedAt</c> time (default: now).</param>
    /// <param name="zone">The zone a task without a scheduled day falls back to (default: local).</param>
    public static TaskData Change(string root, TaskChange change, DateTimeOffset? now = null, TimeZoneInfo? zone = null)
    {
        var data = Load(root);
        var after = Apply(data, change, VaultTask.Timestamp(now ?? DateTimeOffset.UtcNow), zone ?? TimeZoneInfo.Local);
        return Save(root, data, after);
    }

    internal static TaskData Apply(TaskData data, TaskChange change, string now, TimeZoneInfo zone)
    {
        var value = VaultTask.Copy(data.Object);
        var records = ((List<object?>)AppleJson.Clone(data.Records)!);

        List<Dictionary<string, object?>> ListRecords()
        {
            var raw = value.GetValueOrDefault("lists");
            var lists = value.ContainsKey("lists") ? AppleJson.Objects(raw) : [];
            if (lists is null)
            {
                throw new NoteOperationException("The task lists use an unsupported format. Their data is preserved.");
            }
            if (lists.Count != data.Lists.Count)
            {
                throw new NoteOperationException("Resolve unsupported or duplicate task lists before changing the list collection.");
            }
            return lists;
        }

        HashSet<string> Affected(string key, Func<string, bool> matching)
        {
            var values = records.OfType<Dictionary<string, object?>>().Where(raw => raw.GetValueOrDefault(key) is string text && matching(text)).ToList();
            var ids = values.Select(raw => raw.GetValueOrDefault("id")).OfType<string>().ToHashSet(StringComparer.Ordinal);
            if (values.Count != ids.Count || !values.All(raw => data.Tasks.Any(task => task.Id == raw.GetValueOrDefault("id") as string)))
            {
                throw new NoteOperationException("Some affected tasks are unsupported or ambiguous. They were left unchanged.");
            }
            return ids;
        }

        void RequireCategories()
        {
            if (value.TryGetValue("categoryOptions", out var options) && TaskData.Strings(options) is null)
            {
                throw new NoteOperationException("The task categories use an unsupported format and are preserved.");
            }
        }

        switch (change)
        {
            case TaskChange.Save save:
                SaveTask(data, records, save.Task, save.Delete, now, zone);
                break;
            case TaskChange.CreateList create:
            {
                var lists = ListRecords();
                var name = Clean(create.Name);
                if (create.Id.Length == 0 || lists.Any(list => list.GetValueOrDefault("id") as string == create.Id || SameName(list, name)) || AppleText.EqualsIgnoringCase(data.GeneralName, name))
                {
                    throw new NoteOperationException("A task list already has that name.");
                }
                lists.Add(new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = create.Id, ["name"] = name });
                value["lists"] = lists.Cast<object?>().ToList();
                break;
            }
            case TaskChange.RenameList rename:
            {
                var name = Clean(rename.Name);
                var lists = ListRecords();
                if (lists.Any(list => list.GetValueOrDefault("id") as string != rename.List?.Id && SameName(list, name)) || rename.List is not null && AppleText.EqualsIgnoringCase(data.GeneralName, name))
                {
                    throw new NoteOperationException("A task list already has that name.");
                }
                if (rename.List is { } original)
                {
                    var index = lists.FindIndex(list => list.GetValueOrDefault("id") as string == original.Id);
                    if (index < 0 || (lists[index].GetValueOrDefault("name") is string current ? AppleText.TrimWhitespaceAndNewlines(current) : null) != rename.OriginalName)
                    {
                        throw new NoteOperationException("The list changed. Reload it before renaming.");
                    }
                    lists[index]["name"] = name;
                    value["lists"] = lists.Cast<object?>().ToList();
                }
                else
                {
                    if (data.GeneralName != rename.OriginalName || value.TryGetValue("generalListName", out var general) && general is not string)
                    {
                        throw new NoteOperationException("The default list name changed or uses an unsupported format.");
                    }
                    value["generalListName"] = name;
                }
                break;
            }
            case TaskChange.DeleteList delete:
            {
                var lists = ListRecords();
                var index = lists.FindIndex(list => list.GetValueOrDefault("id") as string == delete.List.Id);
                if (index < 0 || !AppleJson.Same(lists[index], delete.List.Raw) || !Affected("listId", id => id == delete.List.Id).SetEquals(delete.Assigned))
                {
                    throw new NoteOperationException("The list or its tasks changed after review. Review deletion again.");
                }
                lists.RemoveAt(index);
                value["lists"] = lists.Cast<object?>().ToList();
                foreach (var task in records.OfType<Dictionary<string, object?>>().Where(task => task.GetValueOrDefault("listId") as string == delete.List.Id))
                {
                    task["listId"] = null;
                    task["updatedAt"] = now;
                }
                break;
            }
            case TaskChange.AddCategory add:
            {
                RequireCategories();
                var name = Clean(add.Name);
                var categories = TaskData.Strings(value.GetValueOrDefault("categoryOptions")) ?? data.Categories.ToList();
                if (categories.Any(category => AppleText.EqualsIgnoringCase(category, name)))
                {
                    throw new NoteOperationException("That category already exists.");
                }
                categories.Add(name);
                value["categoryOptions"] = categories.Cast<object?>().ToList();
                break;
            }
            case TaskChange.RenameCategory rename:
            {
                RequireCategories();
                var oldKey = Key(rename.OriginalName);
                var nextName = Clean(rename.Name);
                var nextKey = Key(nextName);
                if (oldKey.Length == 0)
                {
                    throw new NoteOperationException("Choose a category to rename.");
                }
                var categories = TaskData.Strings(value.GetValueOrDefault("categoryOptions")) ?? data.Categories.ToList();
                var index = categories.FindIndex(category => Key(category) == oldKey);
                if (index < 0)
                {
                    throw new NoteOperationException("This category changed or was removed. Reload before renaming.");
                }
                if (categories.Where((_, i) => i != index).Any(category => Key(category) == nextKey))
                {
                    throw new NoteOperationException("That category already exists.");
                }
                if (!Affected("category", text => Key(text) == oldKey).SetEquals(rename.Assigned))
                {
                    throw new NoteOperationException("Tasks in this category changed. Review rename again.");
                }
                categories[index] = nextName;
                value["categoryOptions"] = categories.Cast<object?>().ToList();
                foreach (var task in records.OfType<Dictionary<string, object?>>().Where(task => task.GetValueOrDefault("category") is string text && Key(text) == oldKey))
                {
                    task["category"] = nextName;
                    task["updatedAt"] = now;
                }
                break;
            }
            case TaskChange.DeleteCategory remove:
            {
                RequireCategories();
                var key = Key(remove.Name);
                if (key.Length == 0)
                {
                    throw new NoteOperationException("Choose a category to remove.");
                }
                if (!Affected("category", text => Key(text) == key).SetEquals(remove.Assigned))
                {
                    throw new NoteOperationException("Tasks in this category changed. Review removal again.");
                }
                value["categoryOptions"] = (TaskData.Strings(value.GetValueOrDefault("categoryOptions")) ?? data.Categories.ToList())
                    .Where(category => Key(category) != key).Cast<object?>().ToList();
                foreach (var task in records.OfType<Dictionary<string, object?>>().Where(task => task.GetValueOrDefault("category") is string text && Key(text) == key))
                {
                    task["category"] = null;
                    task["updatedAt"] = now;
                }
                break;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(change));
        }
        value["tasks"] = records;
        return new TaskData(value, data.Bytes);
    }

    private static void SaveTask(TaskData data, List<object?> records, VaultTask task, bool delete, string now, TimeZoneInfo zone)
    {
        if (task.Raw.GetValueOrDefault("id") is not string { Length: > 0 } id)
        {
            throw new NoteOperationException("This task has no usable identity.");
        }
        var matches = Enumerable.Range(0, records.Count).Where(index => (records[index] as Dictionary<string, object?>)?.GetValueOrDefault("id") as string == id).ToList();
        if (matches.Count > 1)
        {
            throw new NoteOperationException("This task identity is duplicated. Its records are preserved.");
        }
        if (task.Baseline is { } baseline)
        {
            if (baseline.GetValueOrDefault("id") as string != id || matches.Count == 0 || records[matches[0]] is not Dictionary<string, object?> current)
            {
                throw new NoteOperationException("This task was removed or replaced in another editor. Keep your draft before reloading.");
            }
            if (!VaultTask.Supports(current) || !VaultTask.Supports(task.Raw) || !VaultTask.FieldEqual(current, baseline, "createdAt"))
            {
                throw new NoteOperationException("This task was replaced or has unsupported fields. Its shared data is preserved and your draft remains available.");
            }
            if (delete)
            {
                if (!AppleJson.Same(current, baseline))
                {
                    throw new NoteOperationException("The task changed after deletion was reviewed. Reopen it before deleting.");
                }
                records.RemoveAt(matches[0]);
                return;
            }
            // Swift iterates a Set; the order only decides which of several
            // refusals is reported, so use a stable one.
            var changed = task.Raw.Keys.Union(baseline.Keys)
                .Where(key => key is not ("updatedAt" or "completedAt") && !VaultTask.FieldEqual(task.Raw, baseline, key))
                .Order(StringComparer.Ordinal).ToList();
            foreach (var key in changed)
            {
                if (key == "createdAt" || !VaultTask.FieldEqual(current, baseline, key) && !VaultTask.FieldEqual(current, task.Raw, key))
                {
                    var field = key switch
                    {
                        "title" => "title",
                        "completed" => "completion",
                        "priority" => "priority",
                        "date" => "scheduled date",
                        "dueDate" => "due date",
                        "listId" => "list",
                        "category" => "category",
                        "linkedNoteIds" => "supporting notes",
                        _ => "details",
                    };
                    throw new NoteOperationException($"The task’s {field} changed in another editor. Your draft remains open; reload it before replacing that value.");
                }
                if (key == "listId" && task.ListId.Length > 0 && !data.Lists.Any(list => list.Id == task.ListId))
                {
                    throw new NoteOperationException("The selected task list is no longer available. Choose an existing list or the default list.");
                }
                if (key == "category" && task.Category.Length > 0 && !data.Categories.Any(category => AppleText.EqualsIgnoringCase(category, task.Category)))
                {
                    throw new NoteOperationException("The selected task category is no longer available. Choose another category or None.");
                }
                if (key == "title" && AppleText.TrimWhitespaceAndNewlines(task.Raw.GetValueOrDefault("title") as string ?? string.Empty).Length == 0)
                {
                    throw new NoteOperationException("Give the task a title.");
                }
                if (key == "priority" && !VaultTask.Priorities.Contains(task.Raw.GetValueOrDefault("priority") as string ?? string.Empty))
                {
                    throw new NoteOperationException("Choose a supported task priority.");
                }
                if (key is "date" or "dueDate" && task.Raw.GetValueOrDefault(key) is string { Length: > 0 } day && !VaultTask.IsValidDay(day))
                {
                    throw new NoteOperationException("Choose a valid calendar date.");
                }
                VaultTask.Assign(current, key, task.Raw);
            }
            if (changed.Contains("completed"))
            {
                current["completedAt"] = task.Completed ? current.GetValueOrDefault("completedAt") as string ?? now : null;
            }
            if (changed.Count > 0)
            {
                current["updatedAt"] = now;
            }
        }
        else if (!delete)
        {
            if (matches.Count > 0 || AppleText.TrimWhitespaceAndNewlines(task.Title).Length == 0)
            {
                throw new NoteOperationException("Give the new task a unique identity and a title.");
            }
            if (!VaultTask.Supports(task.Raw) || !VaultTask.Priorities.Contains(task.Priority) || !VaultTask.IsValidDay(task.ScheduledDay(zone))
                || task.DueDate.Length > 0 && !VaultTask.IsValidDay(task.DueDate))
            {
                throw new NoteOperationException("The new task contains unsupported fields, priority or dates. Correct its values before saving.");
            }
            if (task.ListId.Length > 0 && !data.Lists.Any(list => list.Id == task.ListId))
            {
                throw new NoteOperationException("The selected task list is no longer available. Choose an existing list or the default list.");
            }
            if (task.Category.Length > 0 && !data.Categories.Any(category => AppleText.EqualsIgnoringCase(category, task.Category)))
            {
                throw new NoteOperationException("The selected task category is no longer available. Choose another category or None.");
            }
            var raw = VaultTask.Copy(task.Raw);
            raw["updatedAt"] = now;
            records.Add(raw);
        }
    }

    private static string Clean(string value)
    {
        var name = AppleText.TrimWhitespaceAndNewlines(value);
        if (name.Length == 0 || name.Contains('\n', StringComparison.Ordinal) || name.Contains('\r', StringComparison.Ordinal))
        {
            throw new NoteOperationException("Enter a name on one line.");
        }
        return name;
    }

    private static bool SameName(Dictionary<string, object?> list, string name) =>
        list.GetValueOrDefault("name") is string current && AppleText.EqualsIgnoringCase(AppleText.TrimWhitespaceAndNewlines(current), name);

    private static string Key(string category) => AppleText.TrimWhitespaceAndNewlines(category).ToLowerInvariant();

    /// <summary>The exact bytes the Apple apps write.</summary>
    internal static byte[] Encode(Dictionary<string, object?> value)
    {
        try
        {
            return Encoding.UTF8.GetBytes(AppleJson.Write(value, pretty: true, emptyContainers: true, fractions: false));
        }
        catch (AppleJsonUnsupportedException error)
        {
            throw new NoteOperationException("The tasks file contains " + error.Message + ", which Zerus on Windows can’t yet write exactly like the Mac and iPhone apps. Nothing was changed; edit these tasks on the Mac or iPhone.");
        }
    }

    private static byte[]? Read(string root)
    {
        var full = Full(root);
        return File.Exists(full) ? File.ReadAllBytes(full) : null;
    }

    private static string Full(string root) =>
        Path.Combine(Path.GetFullPath(root), ".zerus", "tasks.json");

    /// <summary>Compare-and-replace: refuses unless the file still holds
    /// <paramref name="expected"/> (null: must not exist), then writes through
    /// a temporary sibling and an atomic rename.</summary>
    private static void Replace(string root, byte[]? expected, byte[] next)
    {
        var full = Full(root);
        var current = File.Exists(full) ? File.ReadAllBytes(full) : null;
        if (current is null ? expected is not null : expected is null || !current.AsSpan().SequenceEqual(expected))
        {
            throw new NoteOperationException("The tasks file changed outside Zerus. Nothing was saved; reload the tasks and try again.");
        }
        var parent = Path.GetDirectoryName(full)!;
        Directory.CreateDirectory(parent);
        var temporary = Path.Combine(parent, ".zerus-write-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllBytes(temporary, next);
            File.Move(temporary, full, overwrite: expected is not null);
        }
        catch
        {
            try
            {
                File.Delete(temporary);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            throw;
        }
    }
}
