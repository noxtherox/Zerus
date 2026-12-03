namespace Zerus.Core.Collections;

/// <summary>A named view of a folder (<c>MacSavedView</c>). The stored
/// record is remembered so a later action can refuse when the view changed
/// elsewhere in the meantime.</summary>
public sealed class SavedView
{
    internal SavedView(string id, string name, Dictionary<string, object?> record)
    {
        Id = id;
        Name = name;
        Record = record;
    }

    public string Id { get; }

    public string Name { get; }

    internal Dictionary<string, object?> Record { get; }

    /// <summary>The stored view mode.</summary>
    public ViewMode Mode => CollectionLayout.Mode(Config.GetValueOrDefault("mode") ?? "list");

    public CollectionLayout Layout => new(Config);

    public CollectionFilters Filters(NoteSort preferred) => SharedFilters.Decode(Config.GetValueOrDefault("filters"), preferred);

    private Dictionary<string, object?> Config => (Dictionary<string, object?>)Record["config"]!;
}

/// <summary>A read of <c>.zerus/saved-views.json</c> (<c>MacSavedViewSnapshot</c>).</summary>
public sealed class SavedViewsSnapshot
{
    internal SavedViewsSnapshot(byte[]? bytes, Dictionary<string, object?> root)
    {
        Bytes = bytes;
        Root = root;
    }

    public byte[]? Bytes { get; }

    internal Dictionary<string, object?> Root { get; }

    /// <summary>The folder's named views in stored order; records without an
    /// id, a name or a config object, and repeated ids, are skipped.</summary>
    public List<SavedView> Entries(string owner)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<SavedView>();
        foreach (var raw in AppleJson.Objects(Root.GetValueOrDefault(owner)) ?? [])
        {
            if (raw.GetValueOrDefault("id") is string { Length: > 0 } id && seen.Add(id)
                && raw.GetValueOrDefault("name") is string { Length: > 0 } name && raw.GetValueOrDefault("config") is Dictionary<string, object?>)
            {
                result.Add(new SavedView(id, name, (Dictionary<string, object?>)AppleJson.Clone(raw)!));
            }
        }
        return result;
    }

    /// <summary><c>checked(_:entry:)</c>: the entry's index, refusing when it is
    /// missing, repeated or no longer equal to what was read.</summary>
    internal (int Index, List<Dictionary<string, object?>> Records) Checked(string owner, SavedView entry)
    {
        if (AppleJson.Objects(Root.GetValueOrDefault(owner)) is not { } records)
        {
            throw new NoteOperationException("This folder’s saved views have changed. Reload them.");
        }
        var matches = Enumerable.Range(0, records.Count).Where(index => records[index].GetValueOrDefault("id") as string == entry.Id).ToList();
        if (matches.Count != 1 || !AppleJson.Same(records[matches[0]], entry.Record))
        {
            throw new NoteOperationException("This saved view changed elsewhere. Reload it before applying this action.");
        }
        return (matches[0], records.Select(record => (Dictionary<string, object?>)AppleJson.Clone(record)!).ToList());
    }
}

/// <summary>
/// Named views per folder in <c>.zerus/saved-views.json</c>, ported from
/// <c>MacSavedViews.swift</c>: save (or replace by name), rename, delete,
/// and apply (copying a view into <c>.zerus/views.json</c>). Files are
/// written in Apple's exact <c>JSONSerialization</c> format.
/// </summary>
public static class SavedViews
{
    public const string SavedViewsPath = ".zerus/saved-views.json";

    public static SavedViewsSnapshot Load(string root)
    {
        var bytes = CollectionViews.ReadOptional(root, SavedViewsPath);
        return new SavedViewsSnapshot(bytes, bytes is null ? new(StringComparer.Ordinal) : CollectionViews.ParseObject(bytes, "Named views have an unsupported format. They were left unchanged."));
    }

    /// <summary><c>macSavePreset</c>: saves the folder's current view under
    /// <paramref name="name"/>, replacing a view with the same name (ignoring
    /// case). The record starts from the folder's stored view in
    /// <c>views.json</c>, so keys of other clients travel with it.</summary>
    public static SavedViewsSnapshot Save(string root, string owner, string name, ViewMode mode, CollectionLayout layout, CollectionFilters filters) =>
        Save(root, owner, name, mode, layout, filters, () => Guid.NewGuid().ToString("D"));

    internal static SavedViewsSnapshot Save(string root, string owner, string name, ViewMode mode, CollectionLayout layout, CollectionFilters filters, Func<string> newId)
    {
        name = AppleText.TrimWhitespaceAndNewlines(name);
        if (name.Length == 0)
        {
            throw new NoteOperationException("Enter a view name.");
        }
        var snapshot = Load(root);
        var active = CollectionViews.Load(root);
        if (snapshot.Root.TryGetValue(owner, out var stored) && AppleJson.Objects(stored) is null)
        {
            throw new NoteOperationException("This folder’s named views have an unsupported format.");
        }
        var records = (AppleJson.Objects(snapshot.Root.GetValueOrDefault(owner)) ?? []).Select(record => (Dictionary<string, object?>)AppleJson.Clone(record)!).ToList();
        var matches = Enumerable.Range(0, records.Count)
            .Where(index => records[index].GetValueOrDefault("name") is string existing && AppleText.EqualsIgnoringCase(existing, name)).ToList();
        if (matches.Count > 1)
        {
            throw new NoteOperationException("Several saved views have this name. Choose another name.");
        }
        var record = matches.Count == 1 ? records[matches[0]] : new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = newId().ToLowerInvariant() };
        if (matches.Count == 1)
        {
            if (record.GetValueOrDefault("id") is not string { Length: > 0 } id || record.GetValueOrDefault("config") is not Dictionary<string, object?>
                || records.Count(other => other.GetValueOrDefault("id") as string == id) != 1)
            {
                throw new NoteOperationException("This saved view uses an unsupported or ambiguous format. Choose a new name.");
            }
        }
        record["name"] = name;
        var configuration = record.GetValueOrDefault("config") as Dictionary<string, object?> ?? new(StringComparer.Ordinal);
        var current = active.Root.GetValueOrDefault(owner) as Dictionary<string, object?> ?? new(StringComparer.Ordinal);
        var filterMetadata = configuration.GetValueOrDefault("filters") as Dictionary<string, object?> ?? new(StringComparer.Ordinal);
        foreach (var (key, value) in current.GetValueOrDefault("filters") as Dictionary<string, object?> ?? [])
        {
            filterMetadata[key] = AppleJson.Clone(value);
        }
        foreach (var (key, value) in current)
        {
            configuration[key] = AppleJson.Clone(value);
        }
        configuration["filters"] = filterMetadata;
        var config = layout.Patch(mode, configuration);
        config["filters"] = SharedFilters.Patch(filters, config.GetValueOrDefault("filters"));
        record["config"] = config;
        if (matches.Count == 1)
        {
            records[matches[0]] = record;
        }
        else
        {
            records.Add(record);
        }
        var next = (Dictionary<string, object?>)AppleJson.Clone(snapshot.Root)!;
        next[owner] = records.Select(item => (object?)item).ToList();
        return Write(root, snapshot, next);
    }

    /// <summary><c>macRenamePreset</c>.</summary>
    public static SavedViewsSnapshot Rename(string root, string owner, SavedView entry, string name)
    {
        name = AppleText.TrimWhitespaceAndNewlines(name);
        if (name.Length == 0)
        {
            throw new NoteOperationException("Enter a view name.");
        }
        var snapshot = Load(root);
        var (index, records) = snapshot.Checked(owner, entry);
        if (Enumerable.Range(0, records.Count).Any(other => other != index && records[other].GetValueOrDefault("name") is string existing && AppleText.EqualsIgnoringCase(existing, name)))
        {
            throw new NoteOperationException("A saved view already uses this name.");
        }
        records[index]["name"] = name;
        var next = (Dictionary<string, object?>)AppleJson.Clone(snapshot.Root)!;
        next[owner] = records.Select(item => (object?)item).ToList();
        return Write(root, snapshot, next);
    }

    /// <summary><c>macDeletePreset</c>: the folder's key goes when its last
    /// view is deleted.</summary>
    public static SavedViewsSnapshot Delete(string root, string owner, SavedView entry)
    {
        var snapshot = Load(root);
        var (index, records) = snapshot.Checked(owner, entry);
        records.RemoveAt(index);
        var next = (Dictionary<string, object?>)AppleJson.Clone(snapshot.Root)!;
        if (records.Count == 0) next.Remove(owner);
        else next[owner] = records.Select(item => (object?)item).ToList();
        return Write(root, snapshot, next);
    }

    /// <summary><c>macApplyPreset</c>: merges the saved view's config into the
    /// folder's entry in <c>views.json</c>, refusing if
    /// <c>saved-views.json</c> changes before the write.</summary>
    public static ViewsSnapshot Apply(string root, string owner, SavedView entry)
    {
        var saved = Load(root);
        var (index, records) = saved.Checked(owner, entry);
        if (records[index].GetValueOrDefault("config") is not Dictionary<string, object?> config)
        {
            throw new NoteOperationException("This view uses an unsupported format.");
        }
        var active = CollectionViews.Load(root);
        if (active.Root.TryGetValue(owner, out var current) && current is not Dictionary<string, object?>)
        {
            throw new NoteOperationException("This folder’s active view has an unsupported format.");
        }
        var next = (Dictionary<string, object?>)AppleJson.Clone(active.Root)!;
        var raw = next.GetValueOrDefault(owner) as Dictionary<string, object?> ?? new(StringComparer.Ordinal);
        foreach (var (key, value) in config)
        {
            raw[key] = AppleJson.Clone(value);
        }
        next[owner] = raw;
        var bytes = CollectionViews.Serialize(next, "the saved collection views");
        // Equal bytes make saved-views.json a read-only check in the transaction.
        VaultTransaction.Apply(root, [
            new FileChange(CollectionViews.ViewsPath, active.Bytes, bytes),
            new FileChange(SavedViewsPath, saved.Bytes, saved.Bytes),
        ]);
        return new ViewsSnapshot(bytes, next);
    }

    private static SavedViewsSnapshot Write(string root, SavedViewsSnapshot snapshot, Dictionary<string, object?> next)
    {
        var bytes = CollectionViews.Serialize(next, "the named views");
        VaultTransaction.Apply(root, [new FileChange(SavedViewsPath, snapshot.Bytes, bytes)]);
        return new SavedViewsSnapshot(bytes, next);
    }
}
