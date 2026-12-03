using System.Text.Json;
using System.Text.Json.Serialization;

namespace Zerus.App.Models;

/// <summary>A tab, as in the macOS <c>MacTab</c>: a note, a vault folder, or
/// a smart collection (All notes, Pinned, Archive, Trash).</summary>
public sealed record NavTab(string Kind, string Value)
{
    public const string NoteKind = "note";
    public const string FolderKind = "folder";
    public const string CollectionKind = "collection";

    public static NavTab Note(string path) => new(NoteKind, path);
    public static NavTab Folder(string path) => new(FolderKind, path);
    public static NavTab Collection(string name) => new(CollectionKind, name);
}

/// <summary>
/// Tabs, pinned tabs and back/forward history for one vault, following
/// MacWorkspace: opening replaces the active tab unless it is pinned (or a
/// new tab is asked for), and closing activates a neighbour. Stored on this
/// device only (never in the vault).
/// </summary>
public sealed class NavigationTabs
{
    private readonly List<NavTab> _history = [];
    private int _historyIndex = -1;

    public List<NavTab> Tabs { get; private set; } = [];
    public HashSet<NavTab> Pinned { get; private set; } = [];
    public NavTab? Active { get; private set; }

    /// <summary>Folders collapsed in the sidebar (device-local, like macOS collapsedFolders).</summary>
    public HashSet<string> CollapsedFolders { get; private set; } = new(StringComparer.Ordinal);

    /// <summary>Recently opened search results (SearchRecents ids), newest first.</summary>
    public List<string> SearchRecents { get; set; } = [];

    /// <summary>Makes <paramref name="tab"/> active, replacing the active
    /// unpinned tab unless <paramref name="newTab"/>.</summary>
    public void Open(NavTab tab, bool newTab = false, bool record = true)
    {
        if (!Tabs.Contains(tab))
        {
            var index = Active is { } current && !newTab && !Pinned.Contains(current) ? Tabs.IndexOf(current) : -1;
            if (index >= 0)
            {
                Tabs[index] = tab;
            }
            else
            {
                Tabs.Add(tab);
            }
        }
        Active = tab;
        if (record)
        {
            Record(tab);
        }
    }

    /// <summary>Closes a tab; returns the tab to activate next (or null).
    /// Pinned tabs are not closed.</summary>
    public NavTab? Close(NavTab tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0 || Pinned.Contains(tab))
        {
            return Active;
        }
        Tabs.RemoveAt(index);
        if (Active == tab)
        {
            Active = Tabs.Count == 0 ? null : Tabs[Math.Min(index, Tabs.Count - 1)];
        }
        return Active;
    }

    public void TogglePin(NavTab tab)
    {
        if (!Tabs.Contains(tab)) return;
        if (!Pinned.Remove(tab))
        {
            Pinned.Add(tab);
        }
    }

    public void Move(int from, int to)
    {
        if (from < 0 || from >= Tabs.Count || to < 0 || to >= Tabs.Count || from == to) return;
        var tab = Tabs[from];
        Tabs.RemoveAt(from);
        Tabs.Insert(to, tab);
    }

    /// <summary>Replaces a tab's target after a note moved or was renamed.</summary>
    public void Retarget(NavTab from, NavTab to)
    {
        var index = Tabs.IndexOf(from);
        if (index >= 0)
        {
            Tabs[index] = to;
            if (Pinned.Remove(from)) Pinned.Add(to);
        }
        if (Active == from) Active = to;
        for (var i = 0; i < _history.Count; i++)
        {
            if (_history[i] == from) _history[i] = to;
        }
    }

    public bool CanGo(int step) => _historyIndex + step >= 0 && _historyIndex + step < _history.Count;

    /// <summary>Back (-1) or forward (+1) through visited tabs.</summary>
    public NavTab? Go(int step)
    {
        if (!CanGo(step)) return null;
        _historyIndex += step;
        return _history[_historyIndex];
    }

    private void Record(NavTab tab)
    {
        if (_historyIndex >= 0 && _historyIndex < _history.Count && _history[_historyIndex] == tab) return;
        _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
        _history.Add(tab);
        if (_history.Count > 100) _history.RemoveAt(0);
        _historyIndex = _history.Count - 1;
    }

    // ---- Persistence (per vault, device-local) ----

    /// <summary>The per-vault state file in the device folder, or null during
    /// UI tests without <c>ZERUS_DEVICE_DIR</c>, so tests never touch real tab state.</summary>
    private static string? StatePath(string root)
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(root).ToUpperInvariant())))[..16];
        return DeviceStore.PathFor("navigation", hash + ".json");
    }

    public static NavigationTabs Load(string root)
    {
        var tabs = new NavigationTabs();
        try
        {
            var path = StatePath(root);
            if (path is not null && File.Exists(path) && JsonSerializer.Deserialize(File.ReadAllText(path), NavigationJsonContext.Default.NavigationState) is { } state)
            {
                tabs.Tabs = state.Tabs.Distinct().ToList();
                tabs.Pinned = state.Pinned.Where(tabs.Tabs.Contains).ToHashSet();
                tabs.Active = state.Active is { } active && tabs.Tabs.Contains(active) ? active : tabs.Tabs.FirstOrDefault();
                tabs.CollapsedFolders = (state.CollapsedFolders ?? []).ToHashSet(StringComparer.Ordinal);
                tabs.SearchRecents = state.SearchRecents ?? [];
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        return tabs;
    }

    public void Save(string root)
    {
        try
        {
            if (StatePath(root) is not { } path) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(new NavigationState(Tabs, [.. Pinned], Active, [.. CollapsedFolders], SearchRecents), NavigationJsonContext.Default.NavigationState));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }
}

public sealed record NavigationState(List<NavTab> Tabs, List<NavTab> Pinned, NavTab? Active, List<string>? CollapsedFolders = null, List<string>? SearchRecents = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(NavigationState))]
internal sealed partial class NavigationJsonContext : JsonSerializerContext;
