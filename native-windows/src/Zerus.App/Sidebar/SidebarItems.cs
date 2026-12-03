using Zerus.App.Models;

namespace Zerus.App.Sidebar;

/// <summary>
/// The shortcuts at the top of the sidebar (macOS <c>MacSidebarItem</c>).
/// All notes is always shown; the others can be hidden on this PC and stay
/// reachable through their shortcuts, links and tabs. Stored in
/// <see cref="AppSettings.HiddenSidebarItems"/> in the Mac's format.
/// </summary>
internal static class SidebarItems
{
    public const string Search = "Search";

    /// <summary>Hideable items in macOS order: (stored name, row kind or null for Search).</summary>
    public static readonly (string Name, CollectionKind? Kind)[] Hideable =
    [
        (Search, null),
        ("Tasks", CollectionKind.Tasks),
        ("Links", CollectionKind.Links),
        ("Files", CollectionKind.Files),
        ("External Notes", CollectionKind.External),
    ];

    public static string? NameOf(CollectionKind kind) => Hideable.FirstOrDefault(item => item.Kind == kind).Name;

    /// <summary>Decodes the stored list, ignoring unknown and mandatory items.</summary>
    public static HashSet<string> Hidden(string stored) =>
        stored.Split(',').Where(name => Hideable.Any(item => item.Name == name)).ToHashSet(StringComparer.Ordinal);

    public static string Toggled(string name, bool visible, string stored)
    {
        var hidden = Hidden(stored);
        if (visible) hidden.Remove(name);
        else if (Hideable.Any(item => item.Name == name)) hidden.Add(name);
        return string.Join(",", Hideable.Select(item => item.Name).Where(hidden.Contains));
    }

    public static HashSet<CollectionKind> HiddenKinds(string stored)
    {
        var hidden = Hidden(stored);
        return Hideable.Where(item => item.Kind is not null && hidden.Contains(item.Name)).Select(item => item.Kind!.Value).ToHashSet();
    }

    /// <summary>Shows or hides an item for every window.</summary>
    public static void Set(string name, bool visible)
    {
        AppSettings.Current.HiddenSidebarItems = Toggled(name, visible, AppSettings.Current.HiddenSidebarItems);
        AppSettings.Current.Apply();
    }
}
