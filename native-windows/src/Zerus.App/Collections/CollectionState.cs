using System.Text.Json;
using System.Text.Json.Serialization;
using Zerus.App.Models;
using Zerus.Core;
using Zerus.Core.Collections;

namespace Zerus.App.Collections;

/// <summary>
/// The sort, filters, view mode and layout of the collection shown in the
/// note list (macOS <c>MacWorkspace</c> collection state). Folder views are
/// shared through <c>.zerus/views.json</c> and named views through
/// <c>.zerus/saved-views.json</c>; smart collections (All notes, Pinned,
/// Archive, Trash) and the folder filter, which the shared format has no
/// field for, are kept on this device (<see cref="CollectionPrefs"/>), like
/// the Mac's per-collection navigation state, smart-collection layouts
/// included. <see cref="ReloadShared"/> adopts a views.json changed on disk
/// (<c>adoptSharedView</c>).
/// </summary>
internal sealed class CollectionController(string root)
{
    public string Root { get; } = root;

    /// <summary>"folder:&lt;path&gt;" or "view:&lt;collection&gt;".</summary>
    public string Key { get; private set; } = string.Empty;

    /// <summary>The folder that owns the view; null for smart collections.</summary>
    public string? Folder { get; private set; }

    public bool IsFolder => Folder is not null;

    public CollectionFilters Filters { get; private set; } = new(Preferred);

    public ViewMode Mode { get; private set; } = ViewMode.List;

    public CollectionLayout Layout { get; private set; } = new();

    public IReadOnlyList<SavedView> SavedViews { get; private set; } = [];

    /// <summary>The filters can't be stored yet (an unfinished property filter).</summary>
    public bool Draft { get; private set; }

    /// <summary>The views.json bytes last read or written here, so a change
    /// on disk is told apart from this window's own writes.</summary>
    private byte[]? _shared;
    private string _savedViewNames = string.Empty;

    /// <summary>Raised after filters, mode or layout change.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised when a change could not be stored: (title, message).</summary>
    public event EventHandler<(string Title, string Message)>? Failed;

    public static NoteSort Preferred => CollectionFilters.Preferred(AppSettings.Current.DefaultSort);

    /// <summary>The default sort changed (<c>MacWorkspace.adoptPreferredSort</c>):
    /// a smart collection showing the previous default switches to the new
    /// one. Folder views keep the sort saved in the vault. True when changed.</summary>
    public bool AdoptPreferredSort(NoteSort previous, NoteSort next)
    {
        if (IsFolder || previous == next || Filters.Sort != previous) return false;
        Filters.Sort = next;
        return true;
    }

    /// <summary>The quick filter text last used in this collection on this PC.</summary>
    public string Query => CollectionPrefs.Get(Root, Key)?.Query ?? string.Empty;

    /// <summary>Keeps the collection's quick filter text on this PC.</summary>
    public void SetQuery(string query)
    {
        var stored = CollectionPrefs.Get(Root, Key);
        var value = query.Length == 0 ? null : query;
        if (stored?.Query == value) return;
        // A folder's filters live in views.json; only its folder filter is local.
        stored ??= StoredFilters.From(Folder is null ? Filters : new CollectionFilters(Preferred) { Folders = Filters.Folders }, Preferred);
        stored.Query = value;
        CollectionPrefs.Set(Root, Key, stored);
    }

    /// <summary>Reads the stored state of a sidebar collection.</summary>
    public void Load(FolderItem? item)
    {
        Folder = item is { Kind: CollectionKind.Folder, Path: { } path } ? path : null;
        Key = Folder is { } folder ? "folder:" + folder : "view:" + (item?.Kind ?? CollectionKind.All);
        var local = CollectionPrefs.Get(Root, Key);
        Draft = false;
        Mode = ViewMode.List;
        Layout = new CollectionLayout();
        SavedViews = [];
        Filters = local?.Filters(Preferred) ?? new CollectionFilters(Preferred);
        _shared = null;
        _savedViewNames = string.Empty;
        if (Folder is null && local?.View is { } view)
        {
            Mode = view.ViewMode;
            Layout = view.Layout();
        }
        if (Folder is { } owner)
        {
            try
            {
                var shared = CollectionViews.Load(Root);
                _shared = shared.Bytes;
                if (shared.Filters(owner, Preferred) is { } filters)
                {
                    filters.Folders = Filters.Folders;
                    Filters = filters;
                }
                Mode = shared.Mode(owner) ?? ViewMode.List;
                Layout = shared.Layout(owner) ?? new CollectionLayout();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
            {
                Failed?.Invoke(this, ("Couldn't read this folder's view", error.Message));
            }
            ReloadSavedViews();
        }
    }

    private void ReloadSavedViews()
    {
        if (Folder is not { } owner)
        {
            SavedViews = [];
            return;
        }
        try
        {
            SavedViews = Core.Collections.SavedViews.Load(Root).Entries(owner);
            _savedViewNames = string.Join("\n", SavedViews.Select(view => view.Name));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
        {
            SavedViews = [];
            Failed?.Invoke(this, ("Couldn't read saved views", error.Message));
        }
    }

    /// <summary>Applies new filters at once; stores them in the folder's
    /// shared view when complete (<c>changeCollectionFilters</c>).</summary>
    public void SetFilters(CollectionFilters next)
    {
        Filters = next;
        var stored = StoredFilters.From(next, Preferred);
        stored.View = CollectionPrefs.Get(Root, Key)?.View;
        stored.Query = CollectionPrefs.Get(Root, Key)?.Query;
        CollectionPrefs.Set(Root, Key, stored);
        Draft = IsFolder && !SharedFilters.CanPersist(next);
        if (Folder is { } owner && !Draft)
        {
            Store(() => Shared(CollectionViews.SaveFilters(Root, owner, next)), "Couldn't save the filters");
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Switches the folder's layout (<c>updateCollectionLayout</c>).</summary>
    public void SetMode(ViewMode mode) => SetLayout(Layout, mode);

    public void SetLayout(CollectionLayout layout, ViewMode? mode = null)
    {
        var (previousLayout, previousMode) = (Layout, Mode);
        Layout = layout;
        Mode = mode ?? Mode;
        if (Folder is { } owner && !Store(() => Shared(CollectionViews.SaveView(Root, owner, Mode, layout)), "Couldn't save this view"))
        {
            Layout = previousLayout;
            Mode = previousMode;
        }
        else if (Folder is null)
        {
            // Smart collections keep their layout on this device.
            var stored = CollectionPrefs.Get(Root, Key) ?? StoredFilters.From(Filters, Preferred);
            stored.View = StoredView.From(Mode, layout);
            CollectionPrefs.Set(Root, Key, stored);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary><c>saveCurrentView</c>.</summary>
    public bool SaveView(string name)
    {
        if (Folder is not { } owner || !SharedFilters.CanPersist(Filters))
        {
            Failed?.Invoke(this, ("Couldn't save this view", "Complete the filter values before saving a folder view."));
            return false;
        }
        var saved = Store(() => Core.Collections.SavedViews.Save(Root, owner, name, Mode, Layout, Filters), "Couldn't save this view");
        ReloadSavedViews();
        return saved;
    }

    /// <summary><c>applySavedView</c>: copies the view into views.json and shows it.</summary>
    public void ApplyView(SavedView entry)
    {
        if (Folder is not { } owner)
        {
            return;
        }
        ViewsSnapshot? result = null;
        if (Store(() => result = Core.Collections.SavedViews.Apply(Root, owner, entry), "Couldn't apply this view") && result is not null)
        {
            _shared = result.Bytes;
            var folders = Filters.Folders;
            Filters = result.Filters(owner, Preferred) ?? Filters;
            Filters.Folders = folders;
            Mode = result.Mode(owner) ?? Mode;
            Layout = result.Layout(owner) ?? Layout;
            Draft = false;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool RenameView(SavedView entry, string name)
    {
        var done = Folder is { } owner && Store(() => Core.Collections.SavedViews.Rename(Root, owner, entry, name), "Couldn't rename this view");
        ReloadSavedViews();
        return done;
    }

    public bool DeleteView(SavedView entry)
    {
        var done = Folder is { } owner && Store(() => Core.Collections.SavedViews.Delete(Root, owner, entry), "Couldn't delete this view");
        ReloadSavedViews();
        return done;
    }

    private ViewsSnapshot Shared(ViewsSnapshot written)
    {
        _shared = written.Bytes;
        return written;
    }

    /// <summary>
    /// <c>adoptSharedView</c>: when <c>.zerus/views.json</c> changed on disk
    /// (another device, app or window), takes this folder's mode, layout
    /// and, unless a filter is being edited, filters from it; saved views are
    /// re-read too. True (and <see cref="Changed"/> raised) when anything
    /// shown changed.
    /// </summary>
    public bool ReloadShared()
    {
        if (Folder is not { } owner)
        {
            return false;
        }
        var names = _savedViewNames;
        ReloadSavedViews();
        var changed = names != _savedViewNames;
        try
        {
            var shared = CollectionViews.Load(Root);
            if (!(shared.Bytes ?? []).AsSpan().SequenceEqual(_shared ?? []))
            {
                _shared = shared.Bytes;
                changed = true;
                if (shared.Layout(owner) is { } layout) Layout = layout;
                if (shared.Mode(owner) is { } mode) Mode = mode;
                if (!Draft && shared.Filters(owner, Preferred) is { } filters)
                {
                    filters.Folders = Filters.Folders;
                    Filters = filters;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
        {
            // A half-synced file is read again on the next change.
            App.Log(error);
        }
        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        return changed;
    }

    private bool Store(Func<object> write, string title)
    {
        try
        {
            write();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException)
        {
            Failed?.Invoke(this, (title, error.Message));
            return false;
        }
    }

    public static string ModeLabel(ViewMode mode) => mode switch
    {
        ViewMode.Gallery => "Gallery",
        ViewMode.Kanban => "Kanban",
        ViewMode.Table => "Table",
        ViewMode.Calendar => "Calendar",
        _ => "List",
    };

    public static string ModeGlyph(ViewMode mode) => mode switch
    {
        ViewMode.Gallery => "",
        ViewMode.Kanban => "",
        ViewMode.Table => "",
        ViewMode.Calendar => "",
        _ => "",
    };

    /// <summary>The Mac menu order.</summary>
    public static readonly ViewMode[] Modes = [ViewMode.List, ViewMode.Gallery, ViewMode.Kanban, ViewMode.Table, ViewMode.Calendar];
}

/// <summary>A property filter kept on this device.</summary>
internal sealed class StoredProperty
{
    public string Name { get; set; } = string.Empty;
    /// <summary>"kind:value" ids; null means "has the property".</summary>
    public List<string>? Values { get; set; }
    public int? DateComparison { get; set; }
    public string Date { get; set; } = string.Empty;
    public string EndDate { get; set; } = string.Empty;
    public int? Condition { get; set; }
    public int NumberComparison { get; set; }
    public string Number { get; set; } = string.Empty;
    public string EndNumber { get; set; } = string.Empty;
    public int RelativeDate { get; set; }
}

/// <summary>A smart collection's layout kept on this device (the Mac keeps
/// it in its per-collection navigation state).</summary>
internal sealed class StoredView
{
    public string Mode { get; set; } = "List";
    public string? GroupBy { get; set; }
    public string? DateProperty { get; set; }
    public List<string> VisibleProperties { get; set; } = [];
    public Dictionary<string, List<string>> BoardColumnOrder { get; set; } = [];

    [JsonIgnore]
    public ViewMode ViewMode => CollectionController.Modes.FirstOrDefault(mode => CollectionController.ModeLabel(mode) == Mode);

    public static StoredView From(ViewMode mode, CollectionLayout layout) => new()
    {
        Mode = CollectionController.ModeLabel(mode),
        GroupBy = layout.GroupBy,
        DateProperty = layout.DateProperty,
        VisibleProperties = [.. layout.VisibleProperties],
        BoardColumnOrder = layout.BoardColumnOrder.ToDictionary(pair => pair.Key, pair => pair.Value.ToList(), StringComparer.Ordinal),
    };

    public CollectionLayout Layout() => new()
    {
        GroupBy = GroupBy,
        DateProperty = DateProperty,
        VisibleProperties = [.. VisibleProperties],
        BoardColumnOrder = BoardColumnOrder.ToDictionary(pair => pair.Key, pair => pair.Value.ToList(), StringComparer.Ordinal),
    };
}

/// <summary>Filters kept on this device. A null sort follows the default-sort setting.</summary>
internal sealed class StoredFilters
{
    /// <summary>A smart collection's layout (folders use views.json).</summary>
    public StoredView? View { get; set; }

    /// <summary>The quick filter text (device-local, like the Mac's navigation state).</summary>
    public string? Query { get; set; }

    public int? Sort { get; set; }
    public int Date { get; set; }
    public bool IncludeArchived { get; set; }
    public bool MatchAny { get; set; }
    public List<string> Folders { get; set; } = [];
    public List<StoredProperty> Properties { get; set; } = [];

    public static StoredFilters From(CollectionFilters filters, NoteSort preferred) => new()
    {
        Sort = filters.Sort == preferred ? null : (int)filters.Sort,
        Date = (int)filters.Date,
        IncludeArchived = filters.IncludeArchived,
        MatchAny = filters.MatchAnyProperty,
        Folders = [.. filters.Folders.Order(StringComparer.Ordinal)],
        Properties = filters.Properties.Select(property => new StoredProperty
        {
            Name = property.Name,
            Values = property.Values?.Select(value => value.Id).ToList(),
            DateComparison = (int?)property.DateComparison,
            Date = property.Date,
            EndDate = property.EndDate,
            Condition = (int?)property.Condition,
            NumberComparison = (int)property.NumberComparison,
            Number = property.Number,
            EndNumber = property.EndNumber,
            RelativeDate = (int)property.RelativeDate,
        }).ToList(),
    };

    /// <summary>Reads a <see cref="CollectionValue.Id"/> back.</summary>
    private static CollectionValue? ParseValue(string id)
    {
        var colon = id.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0) return null;
        CollectionValueKind? kind = id[..colon] switch
        {
            "text" => CollectionValueKind.Text,
            "number" => CollectionValueKind.Number,
            "checkbox" => CollectionValueKind.Checkbox,
            _ => null,
        };
        return kind is { } known ? new CollectionValue(known, id[(colon + 1)..]) : null;
    }

    public CollectionFilters Filters(NoteSort preferred)
    {
        static T? Known<T>(int? value) where T : struct, Enum => value is { } raw && Enum.IsDefined(typeof(T), raw) ? (T)(object)raw : null;
        var filters = new CollectionFilters(Known<NoteSort>(Sort) ?? preferred)
        {
            Date = Known<NoteDateRange>(Date) ?? NoteDateRange.Any,
            IncludeArchived = IncludeArchived,
            MatchAnyProperty = MatchAny,
            Folders = new HashSet<string>(Folders, StringComparer.Ordinal),
        };
        foreach (var stored in Properties.Where(property => property.Name.Length > 0))
        {
            filters.Properties.Add(new PropertyFilter(stored.Name)
            {
                Values = stored.Values?.Select(ParseValue).OfType<CollectionValue>().ToHashSet(),
                DateComparison = Known<PropertyDateComparison>(stored.DateComparison),
                Date = stored.Date,
                EndDate = stored.EndDate,
                Condition = Known<PropertyCondition>(stored.Condition),
                NumberComparison = Known<NumberComparison>(stored.NumberComparison) ?? NumberComparison.Equal,
                Number = stored.Number,
                EndNumber = stored.EndNumber,
                RelativeDate = Known<RelativeDate>(stored.RelativeDate) ?? RelativeDate.Today,
            });
        }
        return filters;
    }
}

/// <summary>
/// Device-local collection state per vault (macOS keeps it in
/// <c>UserDefaults</c>): <c>%LOCALAPPDATA%\Zerus\WinUI\collections.json</c>.
/// UI tests keep it next to their scratch settings file; otherwise
/// automation runs don't write it.
/// </summary>
internal static class CollectionPrefs
{
    private static Dictionary<string, Dictionary<string, StoredFilters>>? _state;

    private static string? FilePath
    {
        get
        {
            if (App.Automation)
            {
                return Environment.GetEnvironmentVariable("ZERUS_SETTINGS_PATH") is { Length: > 0 } settings ? settings + ".collections.json" : null;
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zerus", "WinUI", "collections.json");
        }
    }

    private static Dictionary<string, Dictionary<string, StoredFilters>> State
    {
        get
        {
            if (_state is null)
            {
                try
                {
                    _state = FilePath is { } path && File.Exists(path)
                        ? JsonSerializer.Deserialize(File.ReadAllText(path), CollectionJsonContext.Default.DictionaryStringDictionaryStringStoredFilters)
                        : null;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
                {
                    _state = null;
                }
                _state ??= new(StringComparer.OrdinalIgnoreCase);
            }
            return _state;
        }
    }

    public static StoredFilters? Get(string root, string key) =>
        State.TryGetValue(root, out var vault) && vault.TryGetValue(key, out var stored) ? stored : null;

    /// <summary><c>adoptPreferredSort</c>: smart collections ("view:" keys)
    /// stored with the previous default sort follow the default again.</summary>
    public static void AdoptPreferredSort(NoteSort previous)
    {
        var changed = false;
        foreach (var vault in State.Values)
        {
            foreach (var (key, stored) in vault)
            {
                if (key.StartsWith("view:", StringComparison.Ordinal) && stored.Sort == (int)previous)
                {
                    stored.Sort = null;
                    changed = true;
                }
            }
        }
        if (changed && FilePath is { } path)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                NoteEdit.AtomicWrite(path, JsonSerializer.Serialize(State, CollectionJsonContext.Default.DictionaryStringDictionaryStringStoredFilters), expectedRevision: null);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Device-local view state is a convenience.
            }
        }
    }

    /// <summary><c>MacNavigationState.remappedCollections</c>: remaps folder keys
    /// and folder filters in every stored collection for this vault when a folder
    /// moves or is renamed; the moved folder's view replaces any stale state at
    /// the destination.</summary>
    public static void RemapFolder(string root, string source, string destination)
    {
        if (string.Equals(source, destination, StringComparison.Ordinal) || !State.TryGetValue(root, out var vault) || vault.Count == 0)
        {
            return;
        }
        static bool Within(string path, string prefix) =>
            string.Equals(path, prefix, StringComparison.Ordinal) || path.StartsWith(prefix + "/", StringComparison.Ordinal);
        static string RemapPath(string path, string from, string to) =>
            string.Equals(path, from, StringComparison.Ordinal) ? to
            : path.StartsWith(from + "/", StringComparison.Ordinal) ? to + path[from.Length..]
            : path;

        var changed = false;
        var remapped = new Dictionary<string, StoredFilters>(StringComparer.Ordinal);
        void Copy(string key, StoredFilters stored)
        {
            if (stored.Folders.Count > 0)
            {
                var updated = stored.Folders.Select(folder => RemapPath(folder, source, destination)).Distinct(StringComparer.Ordinal).ToList();
                if (!updated.SequenceEqual(stored.Folders, StringComparer.Ordinal))
                {
                    stored.Folders = updated;
                    changed = true;
                }
            }
            remapped[key] = stored;
        }
        foreach (var (key, value) in vault)
        {
            if (!key.StartsWith("folder:", StringComparison.Ordinal) || !Within(key[7..], source)) Copy(key, value);
        }
        foreach (var (key, value) in vault)
        {
            if (key.StartsWith("folder:", StringComparison.Ordinal) && Within(key[7..], source))
            {
                var nextKey = "folder:" + RemapPath(key[7..], source, destination);
                if (!string.Equals(nextKey, key, StringComparison.Ordinal)) changed = true;
                Copy(nextKey, value);
            }
        }
        if (!changed) return;
        State[root] = remapped;
        if (FilePath is { } path)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                NoteEdit.AtomicWrite(path, JsonSerializer.Serialize(State, CollectionJsonContext.Default.DictionaryStringDictionaryStringStoredFilters), expectedRevision: null);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    public static void Set(string root, string key, StoredFilters filters)
    {
        if (!State.TryGetValue(root, out var vault))
        {
            State[root] = vault = new(StringComparer.Ordinal);
        }
        vault[key] = filters;
        if (FilePath is not { } path)
        {
            return;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            NoteEdit.AtomicWrite(path, JsonSerializer.Serialize(State, CollectionJsonContext.Default.DictionaryStringDictionaryStringStoredFilters), expectedRevision: null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Device-local view state is a convenience; failing to store it must not block filtering.
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(Dictionary<string, Dictionary<string, StoredFilters>>))]
internal sealed partial class CollectionJsonContext : JsonSerializerContext;
