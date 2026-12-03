namespace Zerus.Core.Collections;

/// <summary>The view modes of a collection (macOS labels).</summary>
public enum ViewMode
{
    List,
    Table,
    Gallery,
    Kanban,
    Calendar,
}

/// <summary>
/// Port of <c>MacCollectionLayout</c> (native-macos/Sources/MacCollectionConfiguration.swift):
/// the layout fields of a folder view in the desktop <c>views.json</c> wire
/// format. Board column orders are keyed by the lowercased property name and
/// use <see cref="NoValue"/> for the "No value" column.
/// </summary>
public sealed class CollectionLayout
{
    public const string NoValue = "__no_value__";

    public CollectionLayout()
    {
    }

    internal CollectionLayout(Dictionary<string, object?> raw)
    {
        static string? Name(object? value) =>
            value is string text && AppleText.TrimWhitespaceAndNewlines(text) is { Length: > 0 } trimmed ? trimmed : null;
        GroupBy = Name(raw.GetValueOrDefault("groupBy"));
        DateProperty = Name(raw.GetValueOrDefault("dateProperty"));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in SharedFilters.Strings(raw.GetValueOrDefault("visibleProperties")) ?? [])
        {
            if (Name(value) is { } name && seen.Add(CollectionText.Lower(name)))
            {
                VisibleProperties.Add(name);
            }
        }
        if (raw.GetValueOrDefault("boardColumnOrder") is Dictionary<string, object?> order && order.Values.All(item => SharedFilters.Strings(item) is not null))
        {
            foreach (var (key, values) in order)
            {
                if (Name(key) is not { } name)
                {
                    continue;
                }
                var lowered = CollectionText.Lower(name);
                // Swift keeps whichever spelling its dictionary visits last,
                // which is not deterministic; such a layout is never rewritten.
                AmbiguousColumnOrder |= BoardColumnOrder.ContainsKey(lowered);
                var unique = new HashSet<string>(StringComparer.Ordinal);
                BoardColumnOrder[lowered] = SharedFilters.Strings(values)!.Where(unique.Add).ToList();
            }
        }
    }

    public string? GroupBy { get; set; }

    public string? DateProperty { get; set; }

    public List<string> VisibleProperties { get; set; } = [];

    public Dictionary<string, List<string>> BoardColumnOrder { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Two stored column orders differ only by case; saving is refused.</summary>
    public bool AmbiguousColumnOrder { get; private set; }

    public CollectionLayout Clone() => new()
    {
        GroupBy = GroupBy,
        DateProperty = DateProperty,
        VisibleProperties = [.. VisibleProperties],
        BoardColumnOrder = BoardColumnOrder.ToDictionary(pair => pair.Key, pair => pair.Value.ToList(), StringComparer.Ordinal),
        AmbiguousColumnOrder = AmbiguousColumnOrder,
    };

    internal static string WireMode(ViewMode mode) => mode switch
    {
        ViewMode.Gallery => "gallery",
        ViewMode.Kanban => "board",
        ViewMode.Table => "table",
        ViewMode.Calendar => "calendar",
        _ => "list",
    };

    internal static ViewMode Mode(object? wire) => wire switch
    {
        "gallery" => ViewMode.Gallery,
        "board" => ViewMode.Kanban,
        "table" => ViewMode.Table,
        "calendar" => ViewMode.Calendar,
        _ => ViewMode.List,
    };

    /// <summary><c>MacCollectionLayout.patch(mode:into:)</c>.</summary>
    internal Dictionary<string, object?> Patch(ViewMode mode, Dictionary<string, object?> raw)
    {
        if (AmbiguousColumnOrder)
        {
            throw new NoteOperationException("This view stores two board column orders whose names differ only by case. Change it on the Mac or iPhone first; it was left unchanged.");
        }
        var result = (Dictionary<string, object?>)AppleJson.Clone(raw)!;
        result["mode"] = WireMode(mode);
        result["groupBy"] = GroupBy;
        result["dateProperty"] = DateProperty;
        result["visibleProperties"] = VisibleProperties.Select(item => (object?)item).ToList();
        result["boardColumnOrder"] = BoardColumnOrder.ToDictionary(pair => pair.Key, pair => (object?)pair.Value.Select(item => (object?)item).ToList(), StringComparer.Ordinal);
        return result;
    }
}

/// <summary>A read of <c>.zerus/views.json</c> (<c>MacViewSnapshot</c>):
/// the shared view of each folder, keyed by its vault-relative path.</summary>
public sealed class ViewsSnapshot
{
    internal ViewsSnapshot(byte[]? bytes, Dictionary<string, object?> root)
    {
        Bytes = bytes;
        Root = root;
    }

    /// <summary>The file's bytes (null when it does not exist).</summary>
    public byte[]? Bytes { get; }

    internal Dictionary<string, object?> Root { get; }

    public IEnumerable<string> Owners => Root.Keys;

    /// <summary>The folder's layout, or null when it has no shared view.</summary>
    public CollectionLayout? Layout(string owner) => Root.GetValueOrDefault(owner) is Dictionary<string, object?> config ? new CollectionLayout(config) : null;

    /// <summary>The folder's view mode, or null when it has no shared view.</summary>
    public ViewMode? Mode(string owner) => Root.GetValueOrDefault(owner) is Dictionary<string, object?> config ? CollectionLayout.Mode(config.GetValueOrDefault("mode") ?? "list") : null;

    /// <summary>The folder's filters (defaults, with the favourite sort, for
    /// missing fields), or null when it has no shared view.</summary>
    public CollectionFilters? Filters(string owner, NoteSort preferred) =>
        Root.GetValueOrDefault(owner) is Dictionary<string, object?> config ? SharedFilters.Decode(config.GetValueOrDefault("filters"), preferred) : null;
}

/// <summary>
/// Reads and writes the shared folder views in <c>.zerus/views.json</c>
/// exactly as <c>VaultFiles.macSaveView</c>/<c>macSaveFilters</c> do:
/// <c>JSONSerialization</c> pretty-printed, sorted keys, unescaped slashes,
/// keeping every key this app does not own. Smart collections (All Notes,
/// Pinned…) are not stored in the vault; their state is device-local.
/// Each save re-reads the file and writes it through a
/// <see cref="VaultTransaction"/> that refuses if it changed meanwhile.
/// </summary>
public static class CollectionViews
{
    public const string ViewsPath = ".zerus/views.json";

    public static ViewsSnapshot Load(string root)
    {
        var bytes = ReadOptional(root, ViewsPath);
        return new ViewsSnapshot(bytes, bytes is null ? new(StringComparer.Ordinal) : ParseObject(bytes, "Saved collection views have an unsupported format. They were left unchanged."));
    }

    /// <summary>Stores the folder's mode and layout (<c>macSaveView</c>).</summary>
    public static ViewsSnapshot SaveView(string root, string owner, ViewMode mode, CollectionLayout layout)
    {
        var snapshot = Load(root);
        var raw = OwnedView(snapshot, owner);
        var next = (Dictionary<string, object?>)AppleJson.Clone(snapshot.Root)!;
        next[owner] = layout.Patch(mode, raw);
        return Write(root, snapshot.Bytes, next);
    }

    /// <summary>Stores the folder's filters (<c>macSaveFilters</c>). Filters
    /// that <see cref="SharedFilters.CanPersist"/> rejects are refused.</summary>
    public static ViewsSnapshot SaveFilters(string root, string owner, CollectionFilters filters)
    {
        if (!SharedFilters.CanPersist(filters))
        {
            throw new NoteOperationException("Finish the property filter before it can be saved.");
        }
        var snapshot = Load(root);
        var raw = OwnedView(snapshot, owner);
        raw["filters"] = SharedFilters.Patch(filters, raw.GetValueOrDefault("filters"));
        var next = (Dictionary<string, object?>)AppleJson.Clone(snapshot.Root)!;
        next[owner] = raw;
        return Write(root, snapshot.Bytes, next);
    }

    private static Dictionary<string, object?> OwnedView(ViewsSnapshot snapshot, string owner)
    {
        // A stored null is NSNull in Swift, not a missing key.
        var existing = snapshot.Root.GetValueOrDefault(owner);
        if (snapshot.Root.ContainsKey(owner) && existing is not Dictionary<string, object?>)
        {
            throw new NoteOperationException("This folder’s saved view has an unsupported format.");
        }
        return existing is Dictionary<string, object?> map ? (Dictionary<string, object?>)AppleJson.Clone(map)! : new(StringComparer.Ordinal);
    }

    private static ViewsSnapshot Write(string root, byte[]? before, Dictionary<string, object?> next)
    {
        var bytes = Serialize(next, "the saved collection views");
        VaultTransaction.Apply(root, [new FileChange(ViewsPath, before, bytes)]);
        return new ViewsSnapshot(bytes, next);
    }

    /// <summary><c>JSONSerialization.data(withJSONObject:options:
    /// [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes])</c>.</summary>
    internal static byte[] Serialize(object value, string what)
    {
        try
        {
            return NoteEdit.Utf8.GetBytes(AppleJson.Write(value, pretty: true, emptyContainers: true, fractions: false));
        }
        catch (AppleJsonUnsupportedException reason)
        {
            throw new NoteOperationException($"This change would rewrite {what}, and Zerus on Windows can’t yet write it exactly as Zerus on Mac or iPhone would ({reason.Message}). Make this change on your Mac or iPhone.");
        }
    }

    internal static byte[]? ReadOptional(string root, string relative)
    {
        var full = VaultTransaction.Full(root, relative);
        return File.Exists(full) ? File.ReadAllBytes(full) : null;
    }

    internal static Dictionary<string, object?> ParseObject(byte[] bytes, string message)
    {
        object? parsed;
        try
        {
            parsed = AppleJson.Parse(bytes);
        }
        catch (System.Text.Json.JsonException)
        {
            throw new NoteOperationException(message);
        }
        return parsed as Dictionary<string, object?> ?? throw new NoteOperationException(message);
    }
}
