using Zerus.App.Models;

namespace Zerus.App.Sidebar;

/// <summary>
/// Applies an imported desktop export's vault preferences to this PC's
/// sidebar state for the vault open in the window (macOS
/// <c>MacWorkspace.applyImportedVaultPreferences</c>): folder order and
/// kept-open folders keep only folders that exist; Hide Subtype Notes applies
/// to every folder.
/// </summary>
internal static class SidebarImport
{
    public static string Apply(string root, DesktopSettingsImport.VaultPreferences preferences)
    {
        bool Exists(string folder) => Directory.Exists(Path.Combine(root, folder.Replace('/', Path.DirectorySeparatorChar)));
        var order = preferences.FolderOrder.Where(Exists).ToList();
        var kept = preferences.KeptOpenFolders.Where(Exists).ToList();
        var absent = preferences.FolderOrder.Concat(preferences.KeptOpenFolders).Where(folder => !Exists(folder)).Distinct(StringComparer.Ordinal).ToList();
        var state = SidebarState.For(root);
        state.FolderOrder = order;
        state.KeptFolders = kept;
        if (preferences.HideSubtypeNotes is { } hide)
        {
            state.HideSubtypes = hide ? VaultFolders.List(root) : [];
        }
        state.Save(root);
        var parts = new List<string>
        {
            order.Count == 0 ? "Folder order: none." : $"Folder order: {order.Count} folder{(order.Count == 1 ? "" : "s")}.",
            kept.Count == 0 ? "Keep open: none." : "Keep open: " + string.Join(", ", kept.Take(5)) + (kept.Count > 5 ? $" and {kept.Count - 5} more." : "."),
        };
        if (preferences.HideSubtypeNotes is { } hidden) parts.Add(hidden ? "Subtype notes hidden in every folder." : "Subtype notes shown in every folder.");
        if (absent.Count > 0) parts.Add("Absent folders are skipped for order and keep-open: " + string.Join(", ", absent.Take(5)) + (absent.Count > 5 ? $" and {absent.Count - 5} more." : "."));
        return string.Join(" ", parts);
    }
}
