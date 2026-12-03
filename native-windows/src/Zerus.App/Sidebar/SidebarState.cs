using System.Text.Json.Serialization;
using Zerus.App.Models;
using Zerus.Core;

namespace Zerus.App.Sidebar;

/// <summary>Per-vault sidebar preferences on this PC: folder order, folders
/// kept open, and folders whose list hides notes in subfolders.</summary>
internal sealed class SidebarState
{
    public List<string> FolderOrder { get; set; } = [];
    public List<string> KeptFolders { get; set; } = [];
    public List<string> HideSubtypes { get; set; } = [];

    /// <summary>Whether the inspector is shown for this vault
    /// (MacNavigationState.inspector); null until first chosen.</summary>
    public bool? Inspector { get; set; }

    private static readonly Dictionary<string, SidebarState> Loaded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised after any window changes a vault's state (argument: vault root).</summary>
    public static event EventHandler<string>? Changed;

    private static string? FilePath(string root) => DeviceStore.PathFor("sidebar", DeviceStore.VaultKey(root) + ".json");

    public static SidebarState For(string root)
    {
        if (!Loaded.TryGetValue(root, out var state))
        {
            state = DeviceStore.Read(FilePath(root), SidebarJsonContext.Default.SidebarState) ?? new SidebarState();
            Loaded[root] = state;
        }
        return state;
    }

    public void Save(string root)
    {
        DeviceStore.Write(FilePath(root), this, SidebarJsonContext.Default.SidebarState);
        Changed?.Invoke(this, root);
    }

    /// <summary>Stores the state without asking other windows to rebuild
    /// their sidebars (for settings that don't change the sidebar).</summary>
    public void SaveQuietly(string root) => DeviceStore.Write(FilePath(root), this, SidebarJsonContext.Default.SidebarState);

    /// <summary>Follows a folder rename or move.</summary>
    public void Remap(string source, string destination)
    {
        static List<string> Map(List<string> paths, string source, string destination) =>
            paths.ConvertAll(path => FolderOrdering.Within(path, source) ? destination + path[source.Length..] : path);
        FolderOrder = Map(FolderOrder, source, destination);
        KeptFolders = Map(KeptFolders, source, destination);
        HideSubtypes = Map(HideSubtypes, source, destination);
    }

    /// <summary>Forgets a folder moved to the Trash.</summary>
    public void Forget(string folder)
    {
        FolderOrder.RemoveAll(path => FolderOrdering.Within(path, folder));
        KeptFolders.RemoveAll(path => FolderOrdering.Within(path, folder));
        HideSubtypes.RemoveAll(path => FolderOrdering.Within(path, folder));
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SidebarState))]
internal sealed partial class SidebarJsonContext : JsonSerializerContext;
