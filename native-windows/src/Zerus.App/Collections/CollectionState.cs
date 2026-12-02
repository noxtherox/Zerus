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
/// field for, are kept on this device (<see cref="CollectionPrefs"/>).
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

    /// <summary>Raised after filters, mode or layout change.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised when a change could not be stored: (title, message).</summary>
    public event EventHandler<(string Title, string Message)>? Failed;

    public static NoteSort Preferred => CollectionFilters.Preferred(AppSettings.Current.DefaultSort);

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
        if (Folder is { } owner)
        {
            try
            {
                var shared = CollectionViews.Load(Root);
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
        CollectionPrefs.Set(Root, Key, StoredFilters.From(next, Preferred));
        Draft = IsFolder && !SharedFilters.CanPersist(next);
        if (Folder is { } owner && !Draft)
        {
            Store(() => CollectionViews.SaveFilters(Root, owner, next), "Couldn't save the filters");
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
        if (Folder is { } owner && !Store(() => CollectionViews.SaveView(Root, owner, Mode, layout), "Couldn't save this view"))
        {
            Layout = previousLayout;
            Mode = previousMode;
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

/// <summary>Filters kept on this device. A null sort follows the default-sort setting.</summary>
internal sealed class StoredFilters
{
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
